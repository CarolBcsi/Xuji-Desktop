namespace Xuji.Core;

public sealed partial class Store {
    internal void GuardSeasonPermission(SeasonCandidate candidate){
        var all=Shows();
        var owner=all.Single(x=>x.Id==candidate.Show);
        if(!owner.Tracking||!owner.Download||!owner.Upload||owner.Season!=""||MigrationExcluded(owner.Id)||
           IsShowRemoved(owner.Id)||IsReviewBlocked(owner.Id)||BangumiFor(owner.Id)!=candidate.Subject||
           Pauses().Any(x=>x.Paused&&(x.Scope=="upload"||x.Scope=="show"&&x.Key==owner.Id)))
            throw new InvalidDataException("追踪、下载、上传、条目关联或复核状态不允许自动建集。");
        // NativeAlias.Index will require a unique owner immediately after binding.
        // Check before creating the remote object so ambiguous local titles cannot strand it.
        var identity=new NativeAlias.Names(owner.Site,null);
        using var aliases=Cmd("""
            SELECT c.name,c.cn FROM bangumi_binding b
            JOIN bangumi_calendar c ON b.subject=c.subject
            WHERE b.show_id<>$0
            """,owner.Id);
        using var names=aliases.ExecuteReader();
        while(names.Read())if(identity.Exact(names.GetString(0))||identity.Exact(names.GetString(1)))
            throw new InvalidDataException("同一名称已关联其他 Bangumi 条目，先核对番季。");
        if(!identity.Usable||all.Where(x=>x.Id!=owner.Id).Any(row=>
           identity.Exact(row.Site)||identity.Exact(row.Local)||AliasNames(row.Aliases).Any(identity.Exact)||
           AliasNames(row.Aliases,"localAliases").Any(identity.Exact)))
            throw new InvalidDataException("本机存在同名或同别名番剧，先核对归属。");
    }

    internal void CheckSeasonAttempt(long uid,SeasonCandidate candidate){
        if(!MigrationTable("native_season_attempt"))return;
        using var command=Cmd("SELECT 1 FROM native_season_attempt WHERE uid=$0 AND subject=$1",uid,candidate.Subject);
        if(command.ExecuteScalar()!=null)throw new InvalidDataException("上次建集尚未核准，先回查线上合集，禁止重复创建。");
    }

    // Persist *before* the irreversible request. Losing the response never permits a blind retry.
    internal void ReserveSeason(long uid,SeasonCandidate candidate,bool automatic)=>Atomic(()=>{
        GuardSeason(candidate);
        if(automatic)GuardSeasonPermission(candidate);
        Exec("""
            CREATE TABLE IF NOT EXISTS native_season_attempt(
                uid INTEGER NOT NULL,subject INTEGER NOT NULL,show_id TEXT NOT NULL,title TEXT NOT NULL,
                started TEXT NOT NULL,PRIMARY KEY(uid,subject))
            """);
        CheckSeasonAttempt(uid,candidate);
        Exec("INSERT INTO native_season_attempt VALUES($0,$1,$2,$3,$4)",
            uid,candidate.Subject,candidate.Show,candidate.Title,DateTimeOffset.UtcNow.ToString("O"));
        Event("SEASON_PENDING",$"{uid} · {candidate.Show} · {candidate.Title}");
        return true;
    });
}

public sealed partial class NativeCreator {
    internal static DirectorySeason? FirstSeasonTarget(CreatorDirectory directory,SeasonCandidate candidate,CreatorQueueItem item){
        if(directory.Pages!=Math.Max(1,(directory.Videos.Length+49)/50)||
           item.Collection!=""||item.Fresh is not {} proof||proof.ShowId!=candidate.Show||proof.Subject!=candidate.Subject||
           !proof.Matches(item)||proof.Caption is not ("简中" or "繁中" or "简繁")||
           item.Title!=CreatorFreshProof.FormatTitle(item.Title,proof.Caption)||
           !item.Title.Contains(proof.Caption=="繁中"?"【繁中字幕】":"【简中字幕】"))
            throw new InvalidDataException("首集成片、字幕或目录证据不足。");
        var names=new NativeAlias.Names(item.Show,candidate.Names);
        if(!names.Usable||!names.Exact(candidate.Title))
            throw new InvalidDataException("合集名与授权番季不符。");
        var plan=CreatorDirectoryPlan.Evaluate(directory,item,aliases:candidate.Names);
        if(plan.Action=="新建候选"){
            candidate.CheckDirectory(directory);
            return null;
        }
        var hit=directory.Seasons.SingleOrDefault(s=>s.Id.ToString()==plan.Collection);
        if(plan.Action!="核实重绑"||hit is not {Complete:true,Count:0,Members.Length:0}||
            hit.State is <0||!names.Exact(hit.Title))
            throw new InvalidDataException("新番合集待核对。"+plan.Message);
        candidate.CheckDirectory(directory with{Seasons=directory.Seasons.Where(s=>s.Id!=hit.Id).ToArray()});
        return hit;
    }

    internal async Task<(string Show,long Collection)?> EnsureFirstSeasonAsync(string database,long uid,
        IReadOnlySet<string> allowedShowIds,Action guard,Func<Store,string,long,CancellationToken,CreatorQueueItem?> first,
        Func<int,CancellationToken,Task<byte[]>> cover,CancellationToken ct){
        if(allowedShowIds.Count==0)return null;
        ct.ThrowIfCancellationRequested();
        guard();
        if(uid<=0||Account?.Uid!=uid||Directory is not {} prior||!File.Exists(database))
            throw new InvalidDataException("缺少建集所需的当前账号或目录。");
        using var db=new Store(database);
        foreach(var candidate in db.UnboundSeasons().Where(x=>allowedShowIds.Contains(x.Show)).OrderBy(x=>x.Show,StringComparer.Ordinal)){
            ct.ThrowIfCancellationRequested();
            guard();
            var item=await Task.Run(()=>first(db,candidate.Show,uid,ct),ct);
            if(item==null)continue;
            db.GuardSeasonPermission(candidate);
            var expected=FirstSeasonTarget(prior,candidate,item);
            if(expected==null)db.CheckSeasonAttempt(uid,candidate);
            var jpeg=expected==null?await cover(candidate.Subject,ct):null;
            guard();
            var current=await Sync(null,ct);
            var target=FirstSeasonTarget(current,candidate,item);
            if(target?.Id!=expected?.Id)throw new InvalidDataException("合集在复核时变化，请重新同步。");
            using var clip=new FileStream(item.File,FileMode.Open,FileAccess.Read,FileShare.Read);
            var next=await Task.Run(()=>first(db,candidate.Show,uid,ct),ct);
            if(next?.Fresh?.Digest!=item.Fresh!.Digest||next?.Title!=item.Title||
               next.FreshRenderId!=item.FreshRenderId||next.File!=item.File)
                throw new InvalidDataException("可投稿成片已变化，不创建合集。");
            void Check(){
                ct.ThrowIfCancellationRequested();
                guard();
                if(Account?.Uid!=uid||Directory!=current||!allowedShowIds.Contains(candidate.Show)||clip.Length<=1024*1024)
                    throw new InvalidDataException("批次、成片或账号已变化。");
                db.GuardSeason(candidate);
                db.GuardSeasonPermission(candidate);
            }
            Check();
            if(target==null){
                var id=await CreateCheckedSeason(db,uid,candidate,jpeg!,current,Check,ct);
                return (candidate.Show,id);
            }
            if(db.PendingSeasonResult(uid,candidate) is {} pending){
                if(target.Id!=pending.Id)throw new InvalidDataException("线上同名合集与已创建编号不符，停止自动绑定。");
                await ConfirmCreatedAsync(pending,Check,ct);
            }
            var latest=await ReadMembers(target.Id,ct);
            if(latest.Title!=target.Title||latest.OnlySection==null||latest.Members is not [])
                throw new InvalidDataException("现有合集非唯一空小节，不自动绑定。");
            Check();
            db.BindNewSeason(candidate,target.Id,uid,true);
            return (candidate.Show,target.Id);
        }
        return null;
    }
}
