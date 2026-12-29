using System.Globalization;
using System.Text.Json;

namespace Xuji.Core;

public sealed record SeriesSplitSetting(string Show,int Subject,long Collection,EpisodeSplit Recipe){
    internal Guid Token {get;init;}
}

public sealed partial class Store {
    // Pre-list releases pinned only the selected backlog. Never silently extend
    // that authorization. A new, explicit series choice supersedes the snapshot.
    SeriesSplitSetting[] ReadSeriesSplitSettings(long uid,bool activeOnly,long collection=0){
        if(uid<=0||!MigrationTable("native_series_split_policy"))return [];
        using var query=Cmd("""
            SELECT show_id,subject,season,recipe,token FROM native_series_split_policy
            WHERE uid=$0 AND (enabled=1 OR $1=0) AND ($2=0 OR season=$2)
            ORDER BY season
            """,uid,activeOnly?1:0,collection);
        using var rows=query.ExecuteReader();
        var settings=new List<SeriesSplitSetting>();
        while(rows.Read()){
            var recipe=JsonSerializer.Deserialize<EpisodeSplit>(rows.GetString(3));
            if(recipe==null||!Guid.TryParse(rows.GetString(4),out var token)||token==Guid.Empty)
                throw new InvalidDataException("分 P 名单记录不完整，请重新核对。");
            settings.Add(new(rows.GetString(0),rows.GetInt32(1),rows.GetInt64(2),recipe){Token=token});
        }
        return settings.ToArray();
    }
    public SeriesSplitSetting[] SeriesSplitSettings(long uid)=>[..ReadSeriesSplitSettings(uid,true),..PendingSeriesSettings(uid,true)];
    public EpisodeSplit? LastSeriesSplit(long uid,string show,int subject,long collection)=>
        (collection==0?PendingSeriesSettings(uid,false):ReadSeriesSplitSettings(uid,false,collection))
            .SingleOrDefault(x=>x.Show==show&&x.Subject==subject&&x.Collection==collection)?.Recipe;
    internal SeriesSplitSetting? ActiveSeriesSplit(long uid,string show,int subject,long collection){
        if(collection<=0)return null;
        var saved=ReadSeriesSplitSettings(uid,true,collection).SingleOrDefault();
        if(saved!=null&&(saved.Show!=show||saved.Subject!=subject))
            throw new InvalidDataException("分 P 名单与当前番剧或合集绑定不一致，暂缓该集投稿。");
        saved?.Recipe.Validate();
        return saved;
    }
    void SaveSeriesSplit(long uid,long collection,string show,int subject,EpisodeSplit? split)=>
        WriteSeriesSplit(uid,collection,show,subject,split,automatic:false);

    void WriteSeriesSplit(long uid,long collection,string show,int subject,EpisodeSplit? split,bool automatic){
        split?.Validate();
        if(MigrationTable("native_series_split"))
            Exec("DELETE FROM native_series_split WHERE uid=$0 AND season=$1 AND show_id=$2 AND subject=$3",uid,collection,show,subject);
        if(split==null&&!MigrationTable("native_series_split_policy"))return;
        Exec("""
            CREATE TABLE IF NOT EXISTS native_series_split_policy(
              uid INTEGER NOT NULL,season INTEGER NOT NULL,show_id TEXT NOT NULL,
              subject INTEGER NOT NULL,enabled INTEGER NOT NULL,recipe TEXT NOT NULL,token TEXT NOT NULL,
              PRIMARY KEY(uid,season))
            """);
        var prior=ReadSeriesSplitSettings(uid,true,collection).SingleOrDefault();
        if(prior!=null&&(prior.Show!=show||prior.Subject!=subject))
            throw new InvalidOperationException("原分 P 名单绑定已变化，请先核对原条目。");
        if(!automatic&&split==null&&prior!=null)ClearCopyrightCount(uid,show,subject,collection);
        if(prior?.Recipe==split)return;
        Exec("""
            CREATE TABLE IF NOT EXISTS native_series_split_backlog(
                uid INTEGER NOT NULL,season INTEGER NOT NULL,ep INTEGER NOT NULL,
                aid INTEGER NOT NULL,receipt TEXT NOT NULL,review TEXT NOT NULL,
                PRIMARY KEY(uid,season,ep))
            """);
        if(split==null||prior==null)
            Exec("DELETE FROM native_series_split_backlog WHERE uid=$0 AND season=$1",uid,collection);
        if(split!=null&&prior==null&&!automatic){
            // Pin the specific, already returned AIDs. A later stop, a changed
            // source, or the failure of a new split never inherits this grant.
            var records=NativeReviews(uid);
            BeginSeriesSplitRound(uid,collection,show);
            var history=PreviousForCleanup(uid);
            foreach(var post in NativePosts(uid).Where(p=>p.Collection==collection&&p.Aid>0)){
                if(records.SingleOrDefault(r=>r.Aid==post.Aid) is not {} row||
                   !SeriesReturnEligible(post,row,records,history)||PostedParts(post).Count!=0)continue;
                Exec("INSERT INTO native_series_split_backlog VALUES($0,$1,$2,$3,$4,$5)",
                    uid,collection,post.Episode,post.Aid,JsonSerializer.Serialize(post),JsonSerializer.Serialize(row));
            }
        }
        if(split==null)
            Exec("UPDATE native_series_split_policy SET enabled=0 WHERE uid=$0 AND season=$1",uid,collection);
        else Exec("INSERT OR REPLACE INTO native_series_split_policy VALUES($0,$1,$2,$3,1,$4,$5)",
            uid,collection,show,subject,JsonSerializer.Serialize(split),Guid.NewGuid().ToString("N"));
        if(prior!=null)UpdateSeriesRestarts(uid,prior,split);
        else if(split!=null)ReplanEpisodeFallbacks(uid,collection,show,subject);
    }
    bool SeriesReturnEligible(NativePost post,NativeReview row,NativeReview[] records,NativePost[] history){
        if(!FinalReceipt(post,row)||row is not {HadPublicReceipt:false,Edit:null,PendingEdit:null,WebOrigin:null,
            SingleSplit:null,Split:null,BeforeRestart:null,RestartAid:0,Restricted:false}||
           !NativeReview.NormalReturn(row.Reason)||NativeReview.SubmissionForbidden(row.Reason)||
           VerifiedPublicHistory(row,post,records,history))return false;
        return row.Action switch{
            NativeReview.Stop=>StopReceiptsConfirmed(row,post,records,history),
            NativeReview.First=>row.Attempt==0&&row.Replaces==null,
            NativeReview.Second=>row.Attempt==1,
            _=>false
        };
    }
    bool SeriesBacklogMatches(NativePost post,NativeReview row,SeriesSplitSetting setting){
        if(post.Collection!=setting.Collection||!MigrationTable("native_series_split_backlog"))return false;
        using var cmd=Cmd("""
            SELECT receipt,review FROM native_series_split_backlog
            WHERE uid=$0 AND season=$1 AND ep=$2 AND aid=$3
            """,post.Uid,post.Collection,post.Episode,post.Aid);
        using var read=cmd.ExecuteReader();
        return read.Read()&&JsonSerializer.Deserialize<NativePost>(read.GetString(0))==post&&
            JsonSerializer.Deserialize<NativeReview>(read.GetString(1))==row;
    }
    // A receipt already queued for its first P also leaves the manual
    // trial list. A later episode hold always takes precedence.
    internal bool SupersededBySeries(NativePost post,NativeReview row){
        if(row is not {Action:NativeReview.Stop,SeriesRound:null,PendingEdit:null,SingleSplit:null,
            Split:null,Restricted:false,BeforeRestart:null}||row.RemovedOriginal||row.HadPublicReceipt||
            !ReceiptIdentityMatches(post,row)||!SafeSeriesReturn(row.Reason,false))return false;
        if(row.AutoSplit is {} pending&&FallbackReceipt(row,post,pending)&&
           SeriesReceiptOwner(row,pending.Show,pending.Subject,pending.Season)&&
           Shows().Any(s=>s.Id==pending.Show&&s.Upload&&s.Tracking&&s.Download)&&
           !HasSeriesStop(row.Uid,row.Collection))return true;
        if(ReadSeriesSplitSettings(post.Uid,true,post.Collection) is not [var policy]||
            ActiveSeriesSplit(post.Uid,policy.Show,policy.Subject,post.Collection)!=policy||
            !Shows().Any(s=>s.Id==policy.Show&&s.Upload&&s.Tracking&&s.Download&&s.Season==post.Collection.ToString())||
            NativeSubjectsFor(post.Uid).GetValueOrDefault(policy.Show)!=policy.Subject)return false;
        return SeriesBacklogMatches(post,row,policy);
    }

    public string SetSeriesSplit(long uid,string show,int subject,long collection,CreatorDirectory directory,
        EpisodeSplit? recipe,Action? recheck=null)=>Atomic(()=>{
        recheck?.Invoke();
        if(uid<=0||collection<0||subject<=0||string.IsNullOrWhiteSpace(show))
            throw new InvalidDataException("请选择当前账号中已绑定的番剧和合集。");
        if(collection==0){
            var pending=PendingSeriesSettings(uid,true).SingleOrDefault(x=>x.Show==show&&x.Subject==subject);
            if(recipe==null&&pending==null)throw new InvalidOperationException("分 P 名单已变化，请刷新。");
            if(recipe!=null&&(!NativeRepairPlan.Complete(directory)||!UnboundSeasons().Any(c=>c.Show==show&&c.Subject==subject)||
               !Shows().Any(s=>s.Id==show&&s.Tracking&&s.Download&&s.Upload&&s.Season=="")||
               SeriesUploadHeld(show)||MigrationExcluded(show)||NativeSubjectsFor(uid).GetValueOrDefault(show)!=subject))
                throw new InvalidDataException("当前账号或番剧绑定已变化，请重新核对。");
            recheck?.Invoke();
            SavePendingSeries(uid,show,subject,recipe);
            return recipe==null?"已移出分 P 名单，首次绑定后使用普通投稿。":"已保存分 P，首次绑定合集后自动沿用。";
        }
        var prior=ReadSeriesSplitSettings(uid,true,collection).SingleOrDefault();
        if(recipe==null){
            if(prior==null||prior.Show!=show||prior.Subject!=subject)
                throw new InvalidOperationException("该条目已变化，请刷新分 P 名单。");
        }else{
            string key=collection.ToString(CultureInfo.InvariantCulture);
            if(!NativeRepairPlan.Complete(directory)||directory.Seasons.SingleOrDefault(s=>s.Id==collection) is not {State:0} group||
               Shows().Where(s=>s.Season==key).ToArray() is not [{Tracking:true,Download:true,Upload:true} owner]||
               owner.Id!=show||NativeSubjectsFor(uid).GetValueOrDefault(show)!=subject||SeriesUploadHeld(show)||
               IsShowRemoved(show)||IsReviewBlocked(show)||MigrationExcluded(show))
                throw new InvalidDataException("请同步账号并核对追踪、下载、投稿和合集绑定。整部停投请先在停投与恢复中选择恢复方式。");
            var names=new NativeAlias.Names(owner.Site,NativeAlias.For(this,key,directory));
            if(!names.Usable||!names.Exact(group.Title)||directory.Seasons.Count(s=>names.Exact(s.Title)||names.Compatible(s.Title))!=1)
                throw new InvalidDataException("番名或合集不唯一，未更改分 P 名单。");
        }
        recheck?.Invoke();
        SaveSeriesSplit(uid,collection,show,subject,recipe);
        var message=recipe==null?"已移出整部分 P 名单，单集指定不变，其余按普通规则投稿。":
            $"已加入分 P 名单，现有待投和后续各集均单独成稿，每 P {recipe.TargetSeconds} 秒，浮动 ±{recipe.JitterSeconds} 秒。";
        Event("NATIVE_SERIES_SPLIT",collection+" · "+message);
        return message+"已提交和待核稿件保持原状。";
    });
    void UpdateSeriesRestarts(long uid,SeriesSplitSetting prior,EpisodeSplit? split){
        var token=split==null?null:ActiveSeriesSplit(uid,prior.Show,prior.Subject,prior.Collection)?.Token;
        var current=NativePosts(uid).Where(p=>p.Collection==prior.Collection&&p.Aid>0).ToDictionary(p=>p.Aid);
        foreach(var row in NativeReviews(uid)){
            if(row.Collection!=prior.Collection||row is not {SeriesChoice:true,Action:NativeReview.ReplacedAction,
                Attempt:-1,PendingEdit:null,Edit:null,SingleSplit:null,BeforeRestart:{} before}||
               row.SeriesToken!=prior.Token||row.Aid!=row.RestartAid||row.Split!=prior.Recipe||!current.TryGetValue(row.Aid,out var post)||
               !FinalReceipt(post,row)&&!(before.HadPublicReceipt&&ReceiptIdentityMatches(post,row)&&
                   post.Stage is "已公开入集并核序" or "等待排序" or "排序待核" or "入集待核"))continue;
            WriteReview(split==null&&(before.Action is NativeReview.First or NativeReview.Second or NativeReview.Repair||
                before.AutoSplit!=null)?before:
                row with{Split=split,SeriesChoice=split!=null,SeriesToken=token,Output="",Digest="",PartList=null,SplitCaption=null});
        }
    }
    internal EpisodeSplit? SeriesSplitFor(long uid,CreatorQueueItem item){
        if(uid<=0||item.Fresh is not {} proof||item.Revision!=null||item.Episode<=0||
           !long.TryParse(item.Collection,out var collection))return null;
        if(proof.Local is {HeldSplit:{} choice} local){
            if(choice.Hold.Uid!=uid||choice.Hold.Collection!=collection||item.Episode!=choice.Raw.Episode||
               !choice.Matches(local)||!proof.Matches(item)||!FreshSplitRows(uid).Contains(choice)||
               local.Raw.Path!=local.Output||item.File!=local.Raw.Path||proof.Digest!=choice.Digest)
                throw new InvalidDataException("仅授权本集分 P，原片、成片或授权已变化，未改投其他版本。");
            choice.Recipe.Validate();
            return choice.Recipe;
        }
        if(EffectiveEpisodeSplit(uid,proof.ShowId,proof.Subject,proof.Season,collection,item.Episode) is {} policy)return policy.Recipe;
        if(!MigrationTable("native_series_split"))return null;
        using var query=Cmd("""
            SELECT recipe FROM native_series_split
            WHERE uid=$0 AND season=$1 AND show_id=$2 AND subject=$3 AND ep=$4
            """,uid,collection,proof.ShowId,proof.Subject,item.Episode);
        if(query.ExecuteScalar() is not string saved)return null;
        var split=JsonSerializer.Deserialize<EpisodeSplit>(saved)??throw new InvalidDataException("分 P 设置不完整，请重新核对。");
        split.Validate();
        return split;
    }

    sealed record SeriesParts(int Season,int[] Fresh,PostingHold[] Returned,int TotalHolds);
    SeriesParts SeriesPartScope(NativeSeriesHold hold,CreatorDirectory directory,CancellationToken ct,PostingHold? selected=null){
        ct.ThrowIfCancellationRequested();
        long uid=hold.Uid;
        var key=hold.Collection.ToString(CultureInfo.InvariantCulture);
        if(!NativeRepairPlan.Complete(directory)||
           directory.Seasons.SingleOrDefault(s=>s.Id==hold.Collection) is not {State:0} group||
           Shows().Where(s=>s.Season==key).ToArray() is not [{Tracking:true,Download:true,Upload:false} show]||
           show.Id!=hold.Show||show.Site!=hold.Title||BangumiEntries().SingleOrDefault(e=>e.Id==hold.Subject) is not {} entry||
           NativeSubjectsFor(uid).GetValueOrDefault(show.Id)!=hold.Subject||LocalOrdinal(show,entry) is not (>0 and var ordinal)||
           IsReviewBlocked(show.Id)||MigrationExcluded(show.Id)||IsShowRemoved(show.Id))
            throw new InvalidDataException("整部停投的账号、追踪、合集或季号未核实。");
        var names=new NativeAlias.Names(show.Site,NativeAlias.For(this,key,directory));
        bool Matches(string title)=>names.Exact(title)||names.Compatible(title);
        if(!names.Usable||!Matches(group.Title)||directory.Seasons.Count(s=>Matches(s.Title))!=1)
            throw new InvalidDataException("番名或合集不唯一，未更改分 P 设置。");
        var posts=NativePosts(uid).Where(p=>p.Collection==hold.Collection).ToArray();
        var holds=PostingHolds(uid).Where(x=>x.Collection==hold.Collection&&x.Episode>0).ToArray();
        var protectedAids=ProtectedForCleanup(uid);
        var excluded=ManualSeasonExclusions(uid);
        var blocked=ManualUploadQueue(uid).Where(m=>m.Collection==key&&m.Removed).Select(m=>m.Episode).ToHashSet();
        blocked.UnionWith(ReviewBlocks().Where(b=>b.Show==show.Id&&b.Season==ordinal).Select(b=>b.Episode));
        blocked.UnionWith(PartCoverage(uid).Where(p=>p.Collection==hold.Collection).Select(p=>p.Episode));
        blocked.UnionWith(PendingHistoricalEdits(uid).Select(x=>x.Target).Concat(PendingHistoricalReposts(uid).Select(x=>x.Target))
            .Where(t=>t.Collection==hold.Collection).Select(t=>t.Episode));
        var members=group.Members.ToHashSet();
        var listed=new HashSet<int>();
        foreach(var video in directory.Videos){
            int ep=ExistingOrder.Episode(video.Title);
            if(ep<=0||!members.Contains(video.Aid)&&!Matches(ExistingOrder.Stem(video.Title)))continue;
            listed.Add(ep);
            if(members.Contains(video.Aid)||video.State!=-2||NativeReview.SubmissionForbidden(video.Reason)||
               protectedAids.Contains(video.Aid)||excluded.Contains((hold.Collection,video.Aid)))blocked.Add(ep);
        }
        var now=DateTimeOffset.UtcNow;
        var today=DateOnly.FromDateTime(now.ToOffset(TimeSpan.FromHours(8)).DateTime);
        var window=new EpisodeWindow(PriorSchedule(show.Id,hold.Subject,ordinal),today,
            EffectiveEpisodeTotal(show.Id,hold.Subject,ordinal));
        var progress=EpisodeProgress(show,ordinal,hold.Subject,Proof(show.Id),now);
        var rule=ReceptionRule(hold.Show,ordinal);
        bool Eligible(int n)=>window.Allows(n)&&rule.Includes(n)&&!blocked.Contains(n);
        var episodes=Intakes().Where(j=>j.Show==hold.Show&&j.Season==ordinal).Select(j=>j.Episode).ToHashSet();
        if(selected==null&&MediaLibraryPaths.Enabled){
            var files=LocalEpisodeIndex.Read(MediaLibraryPaths.Read().Download,Shows(),ct);
            episodes.UnionWith(files.Where(f=>f.Show==hold.Show).Select(f=>f.Episode));
        }
        episodes.UnionWith(progress.Aired);
        episodes.UnionWith(progress.Available);
        episodes.ExceptWith(posts.Select(p=>p.Episode));
        episodes.ExceptWith(listed);
        var reviews=NativeReviews(uid);
        var history=PreviousForCleanup(uid);
        var returned=new List<PostingHold>();
        var candidates=holds.ToList();
        if(selected==null)
            foreach(var post in posts){
                if(reviews.SingleOrDefault(r=>r.Aid==post.Aid) is not {Action:NativeReview.First or NativeReview.Second} row||
                   !SeriesReturnEligible(post,row,reviews,history)||PostedParts(post).Count!=0)continue;
                candidates.Add(new(hold.Show,hold.Title,hold.Collection,row.Episode,row.Aid,row.Reason){Subject=hold.Subject,Review=row});
            }
        foreach(var item in candidates.OrderBy(x=>x.Episode)){
            ct.ThrowIfCancellationRequested();
            if(selected!=null&&item!=selected)continue;
            bool replacement=selected!=null&&item.Review?.Action==NativeReview.SexualHold;
            if(!Eligible(item.Episode)||item.NeedsNewSource&&!replacement||item.ShowId!=show.Id||item.Subject!=hold.Subject||
               item.Review is not {Passed:false,Edit:null,PendingEdit:null,WebOrigin:null} row||
               !replacement&&!NativeReview.NormalReturn(row.Reason,row.HadPublicReceipt)||
               NativeReview.SubmissionForbidden(row.Reason)||
               protectedAids.Contains(row.Aid)||excluded.Contains((hold.Collection,row.Aid))||
               posts.Where(p=>p.Episode==row.Episode).ToArray() is not [var post]||
               !FinalReceipt(post,row)||!replacement&&(!ConsistentFinalDirectory(row,post,reviews,directory)||
               !SeriesReturnEligible(post,row,reviews,history)))continue;
            if(row.Action is NativeReview.First or NativeReview.Second){
                if(directory.Videos.SingleOrDefault(v=>v.Aid==row.Aid) is not {State:-2} live||
                   live.Bvid!=row.Bvid||live.Title!=row.Title||live.Reason!=row.Reason||!AutomaticReview(row,directory))continue;
            }else{
                try{RequirePostingHold(uid,item,directory);}
                catch(InvalidDataException){continue;}
            }
            returned.Add(item);
        }
        return new(ordinal,episodes.Where(Eligible).Order().ToArray(),returned.ToArray(),candidates.Count);
    }

    // Hashing and probing the originals can take time. Keep it outside the
    // write transaction, then re-read the exact authorized set before saving.
    async Task<(int Fresh,int Resumed,int Remaining)> ResumeSeriesSplitAsync(long uid,PostingHold item,
        CreatorDirectory directory,EpisodeSplit split,CancellationToken ct,Action? recheck){
        var hold=item.Series??throw new InvalidDataException("请选择整部停投。");
        var control=Control();
        var scope=SeriesPartScope(hold,directory,ct);
        var ready=new List<NativeReview>();
        foreach(var target in scope.Returned){
            ct.ThrowIfCancellationRequested();
            var row=target.Review!;
            try{
                var source=await ChangedEpisodeSourceAsync(row,ct,series:true).ConfigureAwait(false);
                ready.Add(RestartPosting(row,directory,source,split) with{SeriesChoice=true});
            }catch(InvalidDataException){
                // Keep the exact stop and receipt if this episode is missing,
                // has ambiguous provenance, or requires individual handling.
            }
        }
        // A series can have no work today. A fresh directory and the exact
        // binding are still required to enable its future episodes.
        return Atomic(()=>{
            ct.ThrowIfCancellationRequested();
            recheck?.Invoke();
            RequirePostingHold(uid,item,directory);
            var current=SeriesPartScope(hold,directory,ct);
            if(Control()!=control||current.Season!=scope.Season||current.TotalHolds!=scope.TotalHolds||
               !current.Fresh.SequenceEqual(scope.Fresh)||!current.Returned.SequenceEqual(scope.Returned))
                throw new InvalidOperationException("核对期间原片、回执或可投范围已变化，尚未恢复。");
            ResumeSeriesUploadInside(uid,hold,split,scope.Fresh,ready.Count);
            var token=ActiveSeriesSplit(uid,hold.Show,hold.Subject,hold.Collection)?.Token??
                throw new InvalidOperationException("分 P 名单授权已变化，请重新核对。");
            foreach(var row in ready){
                ct.ThrowIfCancellationRequested();
                WriteReview(row with{SeriesToken=token});
                Event("NATIVE_EPISODE_RESUMED",$"{row.Collection} E{row.Episode} · 用户选择整部分 P，已核对本集终局回执与原片");
            }
            return (scope.Fresh.Length,ready.Count,scope.TotalHolds-ready.Count);
        });
    }
}
