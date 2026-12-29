using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Xuji.Core;

public sealed partial class Store {
    internal bool PendingSubmissionCurrent(NativePost post){
        using var check=Cmd("""
            SELECT 1 FROM native_posts WHERE uid=$0 AND season=$1 AND ep=$2 AND title=$3 AND digest=$4
                AND updated=$5 AND stage='提交待核' AND aid=$6 AND bvid=$7
            """,post.Uid,post.Collection,post.Episode,post.Title,post.Sha256,post.Updated.ToString("O"),post.Aid,post.Bvid);
        return check.ExecuteScalar()!=null;
    }
    // A frequency response to a preflight or an edit says nothing about the
    // final add request. Bind only an explicit add refusal to the exact claim.
    internal void RecordSubmissionFrequencyRefusal(NativePost pending,Exception refusal,NativeReview? prior=null){
        if(pending is not {Stage:"提交待核",Aid:0,Bvid:"",Uid:>0}||!NativeCreator.SubmissionFrequencyRestricted(refusal)||
           NativeCreator.ResponseEndpoint(refusal)!="/x/vu/web/add/v3")return;
        var now=DateTimeOffset.UtcNow;
        if(prior!=null){
            RestoreRefusedReservation(pending,prior,refusal,now,frequencyRevision:true);
            return;
        }
        if(!MigrationTable("native_posts")||!NativePosts(pending.Uid).Contains(pending))return;
        StartSubmissionFrequencyHold(pending.Uid,now);
        Atomic(()=>{
            Exec("""
                CREATE TABLE IF NOT EXISTS native_frequency_refusals(
                    uid INTEGER NOT NULL,season INTEGER NOT NULL,ep INTEGER NOT NULL,
                    title TEXT NOT NULL,digest TEXT NOT NULL,updated TEXT NOT NULL,refused TEXT NOT NULL,
                    PRIMARY KEY(uid,season,ep))
                """);
            Exec("""
                INSERT OR REPLACE INTO native_frequency_refusals
                SELECT uid,season,ep,title,digest,updated,$6 FROM native_posts
                WHERE uid=$0 AND season=$1 AND ep=$2 AND title=$3 AND digest=$4 AND updated=$5
                  AND stage='提交待核' AND aid=0 AND bvid=''
                """,pending.Uid,pending.Collection,pending.Episode,pending.Title,pending.Sha256,
                pending.Updated.ToString("O"),now.ToString("O"));
            return true;
        });
    }

    static bool ParseReceiptTime(string value,out DateTimeOffset time)=>
        DateTimeOffset.TryParseExact(value,"O",CultureInfo.InvariantCulture,DateTimeStyles.None,out time);

    // Legacy releases had no structured refusal row. Require the exact account
    // reservation, durable add boundary, and its adjacent typed refusal. Older
    // versions omitted the route. No other request occurs after this boundary.
    DateTimeOffset? LegacyFrequencyRefusal(NativePost post,int subject){
        string episode=$"{post.Collection} E{post.Episode}";
        using var state=Cmd("""
            SELECT id,at FROM events WHERE kind='NATIVE_STATE' AND detail=$0 ORDER BY id DESC LIMIT 1
            """,episode+" · 提交待核");
        long id;
        DateTimeOffset at;
        using(var row=state.ExecuteReader()){
            if(!row.Read()||!ParseReceiptTime(row.GetString(1),out at)||at<post.Updated||
               at-post.Updated>TimeSpan.FromSeconds(1))return null;
            id=row.GetInt64(0);
        }
        using var claim=Cmd("SELECT at,detail FROM events WHERE kind='NATIVE_RESERVED' AND id<$0 ORDER BY id DESC LIMIT 1",id);
        using(var row=claim.ExecuteReader()){
            if(!row.Read()||row.GetString(1)!=$"{post.Uid} · {episode}"||!ParseReceiptTime(row.GetString(0),out var reserved)||
               reserved>post.Updated||post.Updated-reserved>TimeSpan.FromHours(24))return null;
        }
        using var next=Cmd("SELECT id,at,kind,detail FROM events WHERE id>$0 ORDER BY id LIMIT 3",id);
        using var events=next.ExecuteReader();
        bool Read()=>events.Read()&&events.GetInt64(0)==++id;
        if(!Read())return null;
        // The original pause path recorded a local STOP + dispatch reset first.
        if(events.GetString(2)=="STOP"&&(!Read()||events.GetString(2)!="DISPATCH_SETTING"||!Read()))return null;
        if(events.GetString(2) is not ("CREATOR_PAUSE" or "CREATOR_DEFERRED")||
           !ParseReceiptTime(events.GetString(1),out var when)||when<at||when-at>TimeSpan.FromSeconds(10))return null;
        string prefix=$"传输与平台提交，先查回执 · Bangumi {subject} · 第 {post.Episode} 集 · ";
        const string suffix="平台返回 137022 · InvalidDataException · NativeCreator.Data";
        var issue=events.GetString(3);
        return issue==prefix+suffix||issue==prefix+"API /x/vu/web/add/v3 · "+suffix?when:null;
    }

    bool ConfirmedFrequencyRefusal(NativePost post,int subject,DateTimeOffset captured,bool structured){
        if(PostingHoldActive(post.Uid,DateTimeOffset.UtcNow))return false;
        DateTimeOffset? refusal=null;
        if(structured){
            using var proof=Cmd("""
                SELECT refused FROM native_frequency_refusals WHERE uid=$0 AND season=$1 AND ep=$2
                  AND title=$3 AND digest=$4 AND updated=$5
                """,post.Uid,post.Collection,post.Episode,post.Title,post.Sha256,post.Updated.ToString("O"));
            if(proof.ExecuteScalar() is string value){
                if(!ParseReceiptTime(value,out var when))return false;
                refusal=when;
            }
        }
        refusal??=LegacyFrequencyRefusal(post,subject);
        return refusal is {} time&&time>=post.Updated&&captured-time>=TimeSpan.FromHours(24);
    }

    // Shared identity and duplicate checks. Scheduling can retain a place
    // while a known refusal cools down, never release it. The only writer
    // still requires the exact fresh full read and the elapsed deadline.
    IEnumerable<(NativePost Post,bool Single,bool Series,bool Refused,ShowRow Owner,int Subject,int[] Episodes)>
        UnsubmittedMatches(long uid,CreatorDirectory directory,NativeAutoSlot? grant,NativePost[] posts,
            bool structured,Func<NativePost,bool> consider){
        var scope=NativeAutoSlot.Preview(this,uid);
        var singles=grant is {Continuous:true}?FreshSplitRows(uid).Where(grant.TracksFresh)
            .ToDictionary(s=>(s.Hold.Collection,s.Raw.Episode)):new Dictionary<(long,int),FreshSingleSplit>();
        HashSet<(long,int)> claimedSingles=[];
        if(MigrationTable("native_held_episode_split")){
            using var query=Cmd("SELECT season,ep FROM native_held_episode_split WHERE uid=$0 AND claimed<>''",uid);
            using var rows=query.ExecuteReader();
            while(rows.Read())claimedSingles.Add((rows.GetInt64(0),rows.GetInt32(1)));
        }
        var shows=Shows().ToDictionary(s=>s.Id);
        // Recovery must use the same verified bilingual aliases as the
        // original claim. A local-only alias index loses older translated
        // collection names after a pre-submit interruption.
        var aliases=NativeAlias.Index(this,directory);
        var blocked=ReviewBlocks();
        var history=PreviousForCleanup(uid);
        var reviews=NativeReviews(uid);
        foreach(var post in posts){
            if(post is not {Stage:"未提交，待复核" or "提交待核",Aid:0,Bvid:""}||post.Updated==default||
               !consider(post)||!ValidRevisionDigest(post.Sha256)||
               grant!=null&&!grant.CoversEpisode(post.Collection,post.Episode))continue;
            string key=post.Collection.ToString(CultureInfo.InvariantCulture);
            // The stored single-split choice already matches the pending
            // digest. It can only release this exact, one-episode claim.
            bool single=singles.TryGetValue((post.Collection,post.Episode),out var selected);
            if(!single&&claimedSingles.Contains((post.Collection,post.Episode)))continue;
            // A read-only login must not consume a series reservation as
            // ordinary work before the new continuous grant is armed.
            if(!single&&grant is not {Continuous:true}&&HasSeriesReservation(post))continue;
            var owner=single?(Show:selected!.Hold.Show,Subject:selected.Hold.Subject,Collection:key):
                scope.SingleOrDefault(s=>s.Collection==key);
            if(owner.Show==null||!aliases.TryGetValue(key,out var names)||!single&&SeriesUploadHeld(owner.Show)||
               directory.Seasons.FirstOrDefault(s=>s.Id==post.Collection&&s.State==0) is not {} bound)continue;
            bool refused=post.Stage=="提交待核";
            bool series=!single&&grant is {Continuous:true}&&SeriesPartPurpose(post)!=null;
            if(refused&&!ConfirmedFrequencyRefusal(post,owner.Subject,directory.Captured,structured))continue;
            if(UnsubmittedEpisodes(post,selected?.Digest) is not {} episodes||single&&(episodes.Length!=1||episodes[0]!=post.Episode)||
               blocked.Any(h=>h.Show==owner.Show&&episodes.Contains(h.Episode))||
               history.Any(p=>p.Sha256==post.Sha256)||
               posts.Any(p=>p!=post&&p.Collection==post.Collection&&episodes.Contains(p.Episode)))continue;
            var old=history.Where(p=>p.Collection==post.Collection&&episodes.Contains(p.Episode)).ToArray();
            var archived=reviews.Where(r=>r.Collection==post.Collection&&episodes.Contains(r.Episode)).ToArray();
            if((old.Length!=0||archived.Length!=0)&&(!series||episodes.Length!=1||
                 !SeriesHistoryRetired(post,directory,old,archived)))continue;
            var title=post.Title.Normalize(NormalizationForm.FormKC);
            var show=shows[owner.Show].Site;
            var alias=new NativeAlias.Names(show,names);
            var baseTitle=title;
            if(episodes.Length>1){
                string suffix=$"【合辑 · 共{episodes.Length}P】";
                if(!title.EndsWith(suffix,StringComparison.Ordinal))continue;
                baseTitle=title[..^suffix.Length];
            }
            if(!alias.Usable||!alias.Exact(bound.Title))continue;
            if(!alias.Exact(NativeOrder.Labels.Replace(baseTitle,""))){
                if(single&&!refused&&SelectedSplitAlias(names,aliases,directory,bound,baseTitle,post.Episode) is {} confirmed)
                    names=[..names,confirmed];
                else if(OmittedTerminalPeriod(shows[owner.Show],shows.Values,directory,bound,baseTitle))
                    names=[..names,show[..^1]];
                else continue;
            }
            var candidate=new CreatorQueueItem(0,key,show,post.Episode,title,
                "receipt","done","pending",false,false,false,false,null,true);
            bool Clear(int ep){
                var item=ep==post.Episode?candidate:candidate with{
                    Episode=ep,Title=NativeOrder.Labels.Replace(title,$"第{ep}话",1)};
                if(single&&!refused)return CheckSelectedSplit(directory,item,aliases,selected!).Action=="已匹配";
                return CreatorDirectoryPlan.Evaluate(directory,item,aliases:names).Action=="已匹配";
            }
            if(!episodes.All(Clear))continue;
            yield return(post,single,series,refused,shows[owner.Show],owner.Subject,episodes);
        }
    }

    internal Dictionary<NativePost,DateTimeOffset> PriorityPreuploadRechecks(long uid,CreatorDirectory directory,
        NativeAutoSlot grant,UploadPriorityOrder order){
        Dictionary<NativePost,DateTimeOffset> result=[];
        if(uid<=0||!order.Any||!grant.Continuous||!NativeRepairPlan.Complete(directory)||
           !MigrationTable("native_part_refusal")||!grant.SameScope(this,uid,DateTimeOffset.UtcNow))return result;
        var posts=NativePosts(uid);
        var removed=ManualUploadQueue(uid).Where(x=>x.Removed).Select(x=>(x.Collection,x.Episode)).ToHashSet();
        Dictionary<NativePost,DateTimeOffset> waiting=[];
        foreach(var post in posts){
            if(post is not {Stage:"未提交，待复核",Aid:0,Bvid:"",Episode:>0}||
               order.Rank(post.Collection,post.Episode)==int.MaxValue||
               removed.Contains((post.Collection.ToString(CultureInfo.InvariantCulture),post.Episode))||
               ReceiptPartRefusalUntil(post) is not {} due||due<=directory.Captured||due<=post.Updated)continue;
            waiting[post]=due;
        }
        var ready=PriorityWaitingMatches(uid,directory,grant,order,posts,waiting);
        foreach(var (post,due) in waiting)
            if(SplitPredecessor(post) is {} saved&&grant.AllowsReview(saved.Row)&&!grant.IsClaiming(post.Collection,post.Episode))
                ready[post]=due;
        return ready;
    }
    Dictionary<NativePost,DateTimeOffset> PriorityWaitingMatches(long uid,CreatorDirectory directory,
        NativeAutoSlot grant,UploadPriorityOrder order,NativePost[] posts,Dictionary<NativePost,DateTimeOffset> waiting){
        Dictionary<NativePost,DateTimeOffset> result=[];
        if(waiting.Count==0)return result;
        var calendar=BangumiEntries().ToDictionary(x=>x.Id);
        bool catalog=MigrationTable("source_page")&&MigrationTable("source_pin");
        foreach(var (post,single,series,_,owner,subject,episodes) in
            UnsubmittedMatches(uid,directory,grant,posts,false,waiting.ContainsKey)){
            int rank=order.Rank(post.Collection,post.Episode);
            if(episodes.Length!=1||order.Targets[rank].Show!=owner.Id||order.Targets[rank].Subject!=subject||
               !calendar.TryGetValue(subject,out var entry)||!single&&HasSeriesStop(uid,post.Collection))continue;
            var season=ReadWatchSeason(owner,entry,catalog);
            if(season<=0||IsReviewBlocked(owner.Id,season,post.Episode)||
               !ReceptionRule(owner.Id,season).Includes(post.Episode))continue;
            var manifest=PartMembershipManifest(post);
            if(manifest==""||manifest==null&&(single||HasSeriesReservation(post))||
               manifest!=null&&single==series||
               !single&&!series&&EffectiveEpisodeSplit(uid,owner.Id,subject,season,post.Collection,post.Episode)!=null)continue;
            result[post]=waiting[post];
        }
        return result;
    }

    // A short transport retry is separate from an HTTP 406 refusal. Keep its
    // priority only for the current grant, before the original deadline and
    // on both sides of an exact, independently confirmed reservation release.
    internal Dictionary<NativePost,DateTimeOffset> PriorityInterruptedTransfers(long uid,CreatorDirectory directory,
        NativeAutoSlot grant,UploadPriorityOrder order,NativeQueuePlan? plan){
        var now=DateTimeOffset.UtcNow;
        var waits=grant.InterruptedTransfers(uid,now);
        if(waits.Length==0||!order.Any||!NativeRepairPlan.Complete(directory)||!grant.SameScope(this,uid,now))return [];
        var removed=ManualUploadQueue(uid).Where(x=>x.Removed).Select(x=>(x.Collection,x.Episode)).ToHashSet();
        var posts=NativePosts(uid);
        Dictionary<NativePost,DateTimeOffset> pending=[],ready=[];
        Dictionary<string,string[]>? aliases=null;
        foreach(var wait in waits){
            var post=wait.Post;
            var source=wait.Original;
            var proof=source.Fresh!;
            int rank=order.Rank(post.Collection,post.Episode);
            if(rank==int.MaxValue||order.Targets[rank].Show!=proof.ShowId||order.Targets[rank].Subject!=proof.Subject||
               !grant.CoversEpisode(post.Collection,post.Episode)||removed.Contains((source.Collection,post.Episode))||
               !grant.OriginReady(proof.Subject,now)||!grant.SynopsisReady(source.Collection,post.Episode,now)||
               ReceiptPartRefusalUntil(post)!=null)continue;
            if(wait.Cleared is not {} cleared){
                if(posts.Contains(post))pending[post]=wait.Until;
                continue;
            }
            if(cleared>directory.Captured||plan==null||
               posts.Any(p=>p.Collection==post.Collection&&p.Episode==post.Episode||p.Title==post.Title||
                   p.Sha256==post.Sha256||p.Sha256==proof.Digest)||
               plan.Holds.Any(h=>h.Collection==source.Collection&&h.Episode==post.Episode)||
               plan.Snapshot.Queue.Items.Where(x=>x.Collection==source.Collection&&x.Episode==post.Episode||
                   x.Title==post.Title||x.File==source.File).ToArray() is not [var item]||
               item is not {Enabled:true,Review:false,Replacement:false,HasReceipt:false,Throttled:false,
                   Render:"done",Upload:"pending",Revision:null,Fresh:{} fresh}||
               item.RetryAt>now||item.CollectionEpisodes?.Contains(post.Episode)==true||
               item.Episode!=post.Episode||item.Collection!=source.Collection||item.Title!=source.Title||
               item.File!=source.File||!fresh.Matches(item)||proof with{Item=fresh.Item}!=fresh||
               !ReceptionRule(proof.ShowId,proof.Season).Includes(post.Episode)||
               IsReviewBlocked(proof.ShowId,proof.Season,post.Episode)||PartCoverage(uid).Contains((post.Collection,post.Episode)))
                continue;
            aliases??=NativeAlias.Index(this,directory);
            if(!aliases.TryGetValue(item.Collection,out var names))continue;
            if(fresh.Local?.HeldSplit is {} single){
                if(!grant.TracksFresh(single)||CheckSelectedSplit(directory,item,aliases,single).Action!="已匹配")continue;
            }else if(!grant.HasCollection(post.Collection)||HasSeriesStop(uid,post.Collection)||SeriesUploadHeld(proof.ShowId)||
                EffectiveEpisodeSplit(uid,proof.ShowId,proof.Subject,proof.Season,post.Collection,post.Episode)?.Token!=wait.Token||
                CreatorDirectoryPlan.Evaluate(directory,item,aliases:names).Action!="已匹配")continue;
            ready[post]=wait.Until;
        }
        foreach(var pair in PriorityWaitingMatches(uid,directory,grant,order,posts,pending))ready[pair.Key]=pair.Value;
        return ready;
    }

    // Both recovery paths have already proved eligibility in their own
    // transaction. Never release a manifest unless the exact receipt moved.
    bool ReleaseVerifiedReservation(NativePost post,bool single,bool series,bool refused,bool structured,
        bool purgeExpired=true){
        using var remove=Cmd("""
            DELETE FROM native_posts WHERE uid=$0 AND season=$1 AND ep=$2 AND title=$3 AND digest=$4
              AND updated=$5 AND stage=$6 AND aid=0 AND bvid=''
            """,post.Uid,post.Collection,post.Episode,post.Title,post.Sha256,post.Updated.ToString("O"),post.Stage);
        if(remove.ExecuteNonQuery()!=1)return false;
        if(structured&&refused)
            Exec("DELETE FROM native_frequency_refusals WHERE uid=$0 AND season=$1 AND ep=$2 AND updated=$3",
                post.Uid,post.Collection,post.Episode,post.Updated.ToString("O"));
        if((single||series)&&!refused){
            if(series)KeepSeriesManifest(post,purgeExpired);
            AuthorizeMergedPrefix(post);
        }
        ReleaseParts(post);
        string reason=refused?"平台明确拒绝投稿，频率等待已结束":"传输中断，未发起投稿";
        Event("NATIVE_TRANSFER_RECOVERED",$"{post.Collection} E{post.Episode} · {reason}，完整核对无同集，已释放占位");
        return true;
    }
    // A missing AID or a timeout alone can never release a final POST claim.
    // Only a known pre-POST interruption or a proven refusal after its hold
    // can qualify, and both still require a complete new account readback.
    internal int RecoverUnsubmitted(NativeCreator active,long uid,CreatorDirectory directory,NativeAutoSlot? grant=null){
        bool Current()=>uid>0&&active.Account?.Uid==uid&&ReferenceEquals(active.Directory,directory)&&
            active.MemberChecks is {Reused:0} checks&&checks.Read==directory.Seasons.Length;
        if(!Current()||!MigrationTable("native_posts"))return 0;
        using(var any=Cmd("SELECT 1 FROM native_posts WHERE uid=$0 AND stage IN ('未提交，待复核','提交待核') AND aid=0 AND bvid='' LIMIT 1",uid))
            if(any.ExecuteScalar()==null)return 0;
        if(!NativeRepairPlan.Complete(directory))return 0;
        List<NativePost>? recoveredRefusals=null,recoveredInterruptions=null;
        int count=Atomic(()=>{
            if(!Current()||grant!=null&&!grant.SameScope(this,uid,DateTimeOffset.UtcNow))return 0;
            bool structured=MigrationTable("native_frequency_refusals");
            int released=0;
            var posts=NativePosts(uid);
            bool Due(NativePost post)=>post.Updated<directory.Captured&&
                (post.Stage=="提交待核"||PartRefusalUntil(post) is not {} after||
                    after<=DateTimeOffset.UtcNow&&after<=directory.Captured);
            if(grant is {Continuous:true}&&MigrationTable("native_split_claim")){
                foreach(var split in posts.Where(p=>p.Stage=="未提交，待复核"&&Due(p))){
                    if(!Current()||!grant.ValidAt(DateTimeOffset.UtcNow))break;
                    if(!RecoverSplitInterruption(split,grant,directory))continue;
                    (recoveredInterruptions??=[]).Add(split);
                    released++;
                }
                if(released!=0)posts=NativePosts(uid);
            }
            foreach(var (post,single,series,refused,_,_,_) in
                UnsubmittedMatches(uid,directory,grant,posts,structured,Due)){
                if(!Current()||grant!=null&&!grant.ValidAt(DateTimeOffset.UtcNow))break;
                if(!ReleaseVerifiedReservation(post,single,series,refused,structured))continue;
                if(refused&&grant!=null)(recoveredRefusals??=[]).Add(post);
                if(!refused&&grant!=null)(recoveredInterruptions??=[]).Add(post);
                released++;
            }
            return released;
        });
        // No in-memory release on rollback, including a failed COMMIT.
        if(recoveredRefusals!=null)grant!.RecoveredFrequencyRefusals(recoveredRefusals);
        if(recoveredInterruptions!=null)grant!.ClearedInterruptedTransfers(recoveredInterruptions,directory.Captured);
        return count;
    }

    // Only a confirmed, episode-scoped selection may trigger this second
    // duplicate check. Never promote a failed plan or mutate the alias index.
    internal CreatorDirectoryPlan CheckSelectedSplit(CreatorDirectory directory,CreatorQueueItem item,
        Dictionary<string,string[]> index,FreshSingleSplit choice){
        var names=index.GetValueOrDefault(item.Collection)??[];
        var baseline=CreatorDirectoryPlan.Evaluate(directory,item,aliases:names);
        if(baseline.Action!="已匹配")return baseline;
        if(item.Collection!=choice.Collection||item.Episode!=choice.Raw.Episode||item.Show!=choice.Hold.Title||
           choice.Token==Guid.Empty||choice.Raw.Show!=choice.Hold.Show||!NativeRepairPlan.Complete(directory)||
           directory.Seasons.FirstOrDefault(s=>s.Id==choice.Hold.Collection&&s.State==0) is not {} bound||
           !new NativeAlias.Names(item.Show,names).Exact(bound.Title))
            return new("需复核","单集分 P 归属或合集未核实。",item.Collection,"");
        var title=item.Title.Normalize(NormalizationForm.FormKC);
        // New titles may omit the punctuation retained by an older member.
        // Match the same complete template before considering this spelling.
        var end=title.IndexOf("』第",StringComparison.Ordinal);
        if(end<=1||!title.StartsWith('『'))return baseline;
        bool decorated=title[end-1]=='!';
        if(!decorated)title=title.Insert(end,"!");
        var extra=SelectedSplitAlias(names,index,directory,bound,title,item.Episode);
        if(extra==null){
            if(decorated&&!new NativeAlias.Names(item.Show,names).Exact(NativeOrder.Labels.Replace(title,"")))
                return new("需复核","单集分 P 旧标题缺少独立公开成员或存在其他归属。",item.Collection,bound.Title);
            return baseline;
        }
        return CreatorDirectoryPlan.Evaluate(directory,item,aliases:[..names,extra]);
    }

    // FormatFreshTitle specializes the historic generic caption tag. Use
    // the same evidence for a selected unsent claim and its duplicate veto.
    // Never change the recorded title or accept a different language tag.
    internal string? SelectedSplitAlias(string[] names,Dictionary<string,string[]> index,
        CreatorDirectory directory,DirectorySeason bound,string title,int episode){
        var exact=VerifiedSplitTemplate(names,index,directory,bound,title,episode);
        if(exact!=null||!(title.EndsWith("【简中字幕】",StringComparison.Ordinal)||
                          title.EndsWith("【繁中字幕】",StringComparison.Ordinal)))return exact;
        return VerifiedSplitTemplate(names,index,directory,bound,title[..^"【简中字幕】".Length]+"【中文字幕】",episode);
    }

    // Some existing members use a terminal exclamation mark omitted from
    // the collection name. Only the independently selected, unsent split
    // may use this proof. Keep the additional alias for duplicate checks.
    internal string? VerifiedSplitTemplate(string[] names,Dictionary<string,string[]> index,
        CreatorDirectory directory,DirectorySeason bound,string title,int episode){
        var labels=NativeOrder.Labels.Matches(title);
        if(labels.Count!=1||!NativeOrder.TryNumber(labels[0],out int number)||number!=episode)return null;
        var label=labels[0];
        var candidates=names.Select(n=>n.Normalize(NormalizationForm.FormKC).Trim()).Distinct()
            .Where(n=>n.Length>1&&!n.EndsWith('!')&&title.StartsWith($"『{n}!』第",StringComparison.Ordinal)&&
                NativeAlias.Parse(n)==NativeAlias.Parse(bound.Title)).ToArray();
        if(candidates is not [var alias])return null;
        var extra=alias+"!";
        var parsed=NativeAlias.Parse(extra);
        if(index.Any(p=>p.Key!=bound.Id.ToString(CultureInfo.InvariantCulture)&&p.Value.Any(n=>NativeAlias.Parse(n)==parsed))||
           directory.Seasons.Any(s=>s.Id!=bound.Id&&NativeAlias.Parse(s.Title)==parsed))return null;
        var calendar=BangumiEntries().ToDictionary(x=>x.Id);
        var bindings=BoundSubjects();
        bool Conflict(string n)=>NativeAlias.Parse(n)==parsed;
        if(Shows().Any(s=>s.Season!=bound.Id.ToString(CultureInfo.InvariantCulture)&&
            (Conflict(s.Site)||Conflict(s.Local)||AliasNames(s.Aliases,"aliases").Any(Conflict)||
             AliasNames(s.Aliases,"localAliases").Any(Conflict)||bindings.TryGetValue(s.Id,out var subject)&&
             calendar.TryGetValue(subject,out var entry)&&(Conflict(entry.Name)||Conflict(entry.Chinese)))))return null;
        foreach(var v in directory.Videos){
            if(v.State!=0||!bound.Members.Contains(v.Aid))continue;
            var member=v.Title.Normalize(NormalizationForm.FormKC);
            var hits=NativeOrder.Labels.Matches(member);
            if(hits.Count==1&&NativeOrder.TryNumber(hits[0],out int ep)&&ep!=episode&&
                title[..label.Index]+hits[0].Value+title[(label.Index+label.Length)..]==member)return extra;
        }
        return null;
    }

    // Historical templates dropped a single final Chinese full stop.
    // Do not globally loosen identity matching: require independent public
    // members with that exact template and no competing name anywhere.
    bool OmittedTerminalPeriod(ShowRow owner,IEnumerable<ShowRow> shows,CreatorDirectory directory,
        DirectorySeason bound,string title){
        if(!owner.Site.EndsWith('。')||bound.Members.Length<2)return false;
        var trimmed=new NativeAlias.Names(owner.Site[..^1],null);
        if(!trimmed.Usable||!trimmed.Exact(NativeOrder.Labels.Replace(title,""))||
           directory.Seasons.Any(s=>s.Id!=bound.Id&&trimmed.Exact(s.Title)))return false;
        var entries=BangumiEntries().ToDictionary(x=>x.Id);
        var bindings=BoundSubjects();
        if(shows.Any(s=>s.Id!=owner.Id&&(trimmed.Exact(s.Site)||trimmed.Exact(s.Local)||
            AliasNames(s.Aliases,"aliases").Any(trimmed.Exact)||AliasNames(s.Aliases,"localAliases").Any(trimmed.Exact)||
            bindings.TryGetValue(s.Id,out int subject)&&entries.TryGetValue(subject,out var entry)&&
            (trimmed.Exact(entry.Name)||trimmed.Exact(entry.Chinese)))))return false;
        var members=bound.Members.ToHashSet();
        var episodes=new HashSet<int>();
        foreach(var video in directory.Videos){
            if(video.State!=0||!members.Contains(video.Aid))continue;
            var member=video.Title.Normalize(NormalizationForm.FormKC);
            var hits=NativeOrder.Labels.Matches(member);
            if(hits.Count==1&&NativeOrder.TryNumber(hits[0],out int ep)&&
               NativeOrder.Labels.Replace(title,hits[0].Value,1)==member&&episodes.Add(ep)&&episodes.Count>=2)return true;
        }
        return false;
    }

    // One receipt may cover a single split episode or several different
    // episodes. Never free the rest of a group on the strength of its head.
    int[]? UnsubmittedEpisodes(NativePost post,string? expectedOriginal=null){
        if(!MigrationTable("native_part_manifest"))return expectedOriginal==null?[post.Episode]:null;
        using var query=Cmd("""
            SELECT episodes,parts,original FROM native_part_manifest
            WHERE uid=$0 AND season=$1 AND head=$2 AND digest=$3
            """,post.Uid,post.Collection,post.Episode,post.Sha256);
        using var row=query.ExecuteReader();
        if(!row.Read())return expectedOriginal==null?[post.Episode]:null;
        try{
            if(JsonSerializer.Deserialize<int[]>(row.GetString(0)) is not [var head,..] episodes||
               head!=post.Episode||episodes.Any(ep=>ep is <1 or >99999)||episodes.Distinct().Count()!=episodes.Length||
               JsonSerializer.Deserialize<EpisodePart[]>(row.GetString(1)) is not [{ } first,..] parts||
               first.Sha256!=post.Sha256||parts.Where((p,i)=>p==null||p.Number!=i+1||!ValidRevisionDigest(p.Sha256)).Any()||
               !ValidRevisionDigest(row.GetString(2))||expectedOriginal!=null&&
                   (episodes.Length!=1||row.GetString(2)!=expectedOriginal)||
               episodes.Length>1&&(parts.Length!=episodes.Length||row.GetString(2)!=post.Sha256))return null;
            return episodes;
        }catch(JsonException){return null;}
    }
}
