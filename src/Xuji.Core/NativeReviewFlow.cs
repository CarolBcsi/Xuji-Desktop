using System.Text.Json;
using System.Text.Json.Serialization;

namespace Xuji.Core;

internal sealed record NativeRevisionInput(string File,int Width,int Height,string? Digest=null);

public sealed record NativeReview(long Uid,long Collection,int Episode,long Aid,string Bvid,string Title,
    int Attempt,bool Passed,string Action,string Reason,string Output="",string Digest=""){
    [JsonInclude,JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    internal NativeRevisionInput? Input {get;init;}
    [JsonInclude,JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    internal NativeReplacementOrigin? Replaces {get;init;}
    [JsonInclude,JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    internal NativeTrafficEdit? Edit {get;init;}
    [JsonInclude,JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    internal long RestartAid {get;init;}
    [JsonInclude,JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public EpisodeSplit? Split {get;init;}
    [JsonInclude,JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    internal string? PartList {get;init;}
    [JsonInclude,JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    internal NativeReview? BeforeRestart {get;init;}
    public const string Repair="公开后补档",First="第一次加长",Second="第二次加长",Final="最长版最后一次投稿",Stop="本集停投",Public="已通过";
    public const string SexualHold="涉色情单集停投",ReplacedAction="已恢复待出片";
    internal const string Unclear="退回原因待核";
    // Legacy records can describe a fourth submission. They remain evidence,
    // but cannot be selected to create a new upload.
    public bool FinalSubmission=>Action==Final;
    public bool CanEdit=>Action==ReplacedAction?Attempt==-1&&!Passed&&Edit==null&&Aid>0&&RestartAid==Aid&&!PlatformHold(Reason):
        Action is First or Second or Repair&&!(Restricted&&
        (Replaces?.Kind==NativeTrafficEdit.Linked||Edit is {Phase:not NativeTrafficEdit.Alternate}));
    public bool Restricted=>Passed&&Action is First or Second;
    public bool CanSubmitRevision=>CanEdit&&!Restricted;
    internal bool LegacyFinalReceipt=>FinalSubmission&&!Passed&&Attempt==2&&Edit==null&&
        Replaces is {Kind:null}&&Output.Length>0&&Digest.Length==64&&Input?.Digest is {Length:64}&&NormalReturn(Reason);
    internal bool CanSubmitLinked=>Restricted&&Action==Second&&CanEdit&&Edit is {Phase:NativeTrafficEdit.Alternate} edit&&
        edit.Matches(this)&&Output!=""&&Digest.Length==64&&Digest!=edit.FirstDigest&&Input?.Digest is {Length:64};
    // ProjectVideos joins the platform status with a separate explanation.
    // Only the exact first field identifies a public traffic restriction.
    public static bool TrafficAffected(int state,string reason){
        if(state!=0||string.IsNullOrWhiteSpace(reason))return false;
        var fields=reason.Split(" · ",2,StringSplitOptions.TrimEntries);
        return fields[0].TrimEnd('。') is "稿件流量受影响" or "稿件流量受到影响"&&
            (fields.Length==1||!fields[1].Contains("解除")&&!fields[1].Contains("已恢复"));
    }
    public string Tail=>Split!=null&&Action==ReplacedAction?AutoTailSettings.DefaultName(Split.Tail):
        Action switch{First=>"审核.mp4",Second=>"新长审核.mp4",Repair or ReplacedAction=>"快速上传.mp4",_=>""};
    public string Summary=>Restricted&&Replaces?.Kind==NativeTrafficEdit.Linked?"修订后仍限流 · 停止追加":
        Edit?.Label??((Restricted?"公开限流 · ":"")+(Output.Length>0&&CanEdit?"成片待核 · ":"")+Action);
    internal static string OutputFolder(string source,string tail){
        var directory=new DirectoryInfo(Path.GetDirectoryName(Path.GetFullPath(source))!);
        var ending=Path.GetDirectoryName(Path.GetFullPath(tail))!;
        while(directory.Parent!=null){
            var folder=Path.Combine(directory.Parent.FullName,"序集修订");
            if(!Path.GetFullPath(source).StartsWith(folder+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)&&
               !folder.Equals(ending,StringComparison.OrdinalIgnoreCase)&&
               !folder.StartsWith(ending+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))return folder;
            directory=directory.Parent;
        }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),"序集修订");
    }
    // State -2 identifies a return even when the platform omits its explanation.
    // Explicit restrictions remain distinct from ordinary review feedback.
    static readonly string[] SexualReasons=["色情","淫秽","淫穢","涉黄","涉黃","性交易","性行为","性行為","黄色内容","成人影片","成人视频"];
    static readonly string[] BlockedReasons=["锁定","鎖定","账号限制","账号受限","账号异常","账号冻结","帐号限制","帐号受限","账户限制",
        "账户受限","封禁","封号","禁言","禁投","验证","驗證","安全检查","风险控制","风控","操作受限","限制操作","平台限制",
        "平台受限","平台异常","系统异常","无权限","权限不足","权限受限","没有权限","无权投稿","禁止投稿","禁止上传","禁止重投",
        "限制投稿","限制上传","暂不可投稿","暂停投稿","不可重投","不得重投","投稿限制","投稿受限","身份核实","登录失效",
        "账号安全","版权限制","版权受限","版权争议","未经授权","未获授权","侵犯版权","版权待确认","侵权","取消投稿资格"];
    internal static bool PlatformHold(string? reason)=>!string.IsNullOrEmpty(reason)&&BlockedReasons.Any(reason.Contains);
    internal static bool SexualReason(string? reason)=>!string.IsNullOrEmpty(reason)&&SexualReasons.Any(reason.Contains);
    internal static bool NormalReturn(string? reason)=>!SexualReason(reason)&&!PlatformHold(reason);
    internal static bool NeedsFocusedRecheck(NativePost post,NativeReview? review,DirectoryVideo video)=>
        review is {Action:Final,Passed:false,Attempt:>=2}&&post.Aid==review.Aid&&post.Bvid==review.Bvid&&
        post.Title==review.Title&&post.Collection==review.Collection&&post.Episode==review.Episode&&
        video.Aid==post.Aid&&video.Bvid==post.Bvid&&video.Title==post.Title&&video.State==-2&&NormalReturn(video.Reason);
    internal NativeReview Observe(int state,string reason){
        NativeReview Hold(string action)=>this with{Action=action,Reason=reason,Output="",Digest="",Input=null,Edit=null};
        // An explicit restart is a local intention, not a new platform receipt.
        // If the original becomes public before a new AID exists, its original
        // source and chain still own any later repair.
        if((state!= -2||Reason!=reason||!CanEdit)&&Attempt==-1&&RestartAid==Aid&&BeforeRestart is {BeforeRestart:null} prior&&
           (prior.Action is Stop or SexualHold||Split!=null&&prior.Action is First or Second)&&
           prior.Uid==Uid&&prior.Collection==Collection&&prior.Episode==Episode&&
           prior.Aid==Aid&&prior.Bvid==Bvid&&prior.Title==Title)
            return prior.Observe(state,reason);
        if(Action==SexualHold&&state!=0)return state==-2&&SexualReason(reason)?this with{Reason=reason}:this;
        if(state==-2&&Action==ReplacedAction&&CanEdit&&Reason==reason)return this;
        if(state==-2&&SexualReason(reason))return Hold(SexualHold);
        if(state==-4)return Hold("锁定待核");
        if(state==-2&&PlatformHold(reason))return Hold(Unclear);
        if(Edit?.Monitoring==true&&Edit.Matches(this))return this with{Reason=reason};
        if(TrafficAffected(state,reason)){
            if(Restricted)return this with{Reason=reason};
            return this with{Passed=true,Action=First,Reason=reason,Output="",Digest="",Input=null};
        }
        if(state==0)return this with{Passed=true,Action=Public,Reason=reason,Output="",Digest="",Input=null,
            Edit=Edit is null?null:Edit with{Phase=NativeTrafficEdit.Restored}};
        if(state is not (-2 or -4))return CanEdit||FinalSubmission?
            this with{Action="状态待核",Reason=reason,Output="",Digest="",Input=null}:this;
        string next=Passed?Repair:Action==Stop?Stop:Attempt switch{
            0 when RestartAid==0&&Replaces==null||RestartAid>0&&RestartAid==Replaces?.OriginalAid=>First,
            1=>Second,2 or 3=>Stop,_=>"修订回执待核"};
        return this with{Action=next,Reason=reason,Output=next==Action?Output:"",Digest=next==Action?Digest:"",Input=next==Action?Input:null};
    }
}

public sealed partial class Store {
    void ReviewTables()=>Exec("""
        CREATE TABLE IF NOT EXISTS native_reviews(
        seq INTEGER PRIMARY KEY,uid INTEGER NOT NULL,season INTEGER NOT NULL,ep INTEGER NOT NULL,
        aid INTEGER NOT NULL,record TEXT NOT NULL, UNIQUE(uid,aid));
        CREATE TABLE IF NOT EXISTS native_previous(
        uid INTEGER NOT NULL,aid INTEGER NOT NULL,receipt TEXT NOT NULL,PRIMARY KEY(uid,aid));
        """);
    public NativeReview[] NativeReviews(long uid){
        ReviewTables();
        using var q=Cmd("SELECT record FROM native_reviews WHERE uid=$0 ORDER BY seq DESC",uid);
        using var reader=q.ExecuteReader();
        var result=new List<NativeReview>();
        while(reader.Read())result.Add(JsonSerializer.Deserialize<NativeReview>(reader.GetString(0))!);
        return result.ToArray();
    }
    void WriteReview(NativeReview value)=>Exec("""
        INSERT INTO native_reviews(uid,season,ep,aid,record) VALUES($0,$1,$2,$3,$4)
        ON CONFLICT(uid,aid) DO UPDATE SET record=excluded.record
        """,value.Uid,value.Collection,value.Episode,value.Aid,JsonSerializer.Serialize(value));

    // Count only each episode's current round. Other episodes finishing
    // out of order, pending or public never erase a completed failure.
    internal static int[] StoppedEpisodes(IEnumerable<NativeReview> newestFirst)=>
        newestFirst.DistinctBy(r=>(r.Uid,r.Collection,r.Episode))
            .Where(r=>!r.Passed&&r.Action==NativeReview.Stop&&r.Attempt is 2 or 3&&r.Episode>0)
            .GroupBy(r=>(r.Uid,r.Collection)).Select(g=>g.Take(3).Select(r=>r.Episode).Order().ToArray())
            .FirstOrDefault(episodes=>episodes.Length==3)??[];
    internal static bool StopUpload(IEnumerable<NativeReview> newestFirst)=>StoppedEpisodes(newestFirst).Length==3;

    internal NativeReview[] ReviewCandidates(long uid,IReadOnlySet<(long Collection,int Episode)> allowed){
        if(uid<=0||allowed.Count==0)return [];
        var active=NativePosts(uid).Where(p=>p.Aid>0&&allowed.Contains((p.Collection,p.Episode)))
            .Select(p=>(p.Collection,p.Episode,p.Aid,p.Bvid,p.Title)).ToHashSet();
        return NativeReviews(uid).Where(r=>r.Uid==uid&&r.CanEdit&&r.Output.Length==0&&r.Digest.Length==0&&
            active.Contains((r.Collection,r.Episode,r.Aid,r.Bvid,r.Title)))
            .OrderBy(r=>r.Restricted).ToArray();
    }

    internal void ObserveReviews(long uid,CreatorDirectory directory,NativePost? confirmed=null,bool previouslyPublic=false,
        IReadOnlySet<long>? checkedAids=null){
        if(uid<=0||directory.Pages!=Math.Max(1,(directory.Videos.Length+49)/50)||
            directory.Captured>DateTimeOffset.UtcNow||directory.Captured<DateTimeOffset.UtcNow.AddMinutes(-40))
            throw new InvalidDataException("请刷新账号目录后再核对审核状态。");
        var videos=directory.Videos.ToDictionary(x=>x.Aid);
        Atomic(()=>{
            var posts=NativePosts(uid).Where(x=>x.Aid>0).OrderBy(x=>x.Updated).ToArray();
            if(confirmed!=null&&(!posts.Contains(confirmed)||videos.ContainsKey(confirmed.Aid)||
               directory.Videos.Any(x=>x.Bvid==confirmed.Bvid)||directory.Seasons.Any(s=>s.Members.Contains(confirmed.Aid))||
               confirmed.Updated>=directory.Captured))throw new InvalidDataException("请核实已移除的稿件和回执。");
            var old=NativeReviews(uid);
            NativePost[]? history=null;
            var changed=new HashSet<long>();
            foreach(var p in posts){
                // A partial refresh proves nothing about an unrelated or not-yet-visible receipt.
                if(checkedAids!=null&&!checkedAids.Contains(p.Aid))continue;
                var before=old.SingleOrDefault(x=>x.Aid==p.Aid);
                var current=before??new NativeReview(uid,p.Collection,p.Episode,p.Aid,p.Bvid,p.Title,0,
                    p.Stage is "已公开入集并核序" or "等待排序" or "排序待核" or "入集待核","待回查","");
                if(current.Bvid!=p.Bvid||current.Title!=p.Title||current.Collection!=p.Collection||current.Episode!=p.Episode)continue;
                if(!current.Passed&&p.Stage is "已公开入集并核序" or "等待排序" or "排序待核" or "入集待核")
                    current=current.Observe(0,"已有公开回执");
                if(videos.TryGetValue(p.Aid,out var v)&&v.Title==p.Title&&v.Bvid==p.Bvid){
                    current=current.Observe(v.State,v.Reason);
                    var coverage=v.State==-2?PostedParts(p):default;
                    if(coverage.Count>1&&current.Action!=NativeReview.SexualHold)
                        current=current with{Action="多集稿退回待核",Output="",Digest="",Input=null};
                    else if(coverage.Count==1&&!current.Passed&&current.Action is NativeReview.First or NativeReview.Second&&
                        before?.Action!=NativeReview.ReplacedAction&&NativeReview.NormalReturn(v.Reason))
                        current=current with{Action=NativeReview.Stop,Output="",Digest="",Input=null};
                    else if(!current.Passed&&current.Action is NativeReview.First or NativeReview.Second or NativeReview.Stop or NativeReview.ReplacedAction&&
                       before?.Action!=NativeReview.Stop){
                        if(before==null||p.Stage!="已受理"||directory.Videos.Count(x=>x.Bvid==p.Bvid)!=1||
                           directory.Seasons.Any(s=>s.Members.Contains(p.Aid)))
                            current=current with{Action="修订回执待核",Output="",Digest="",Input=null};
                        else if(current.Action==NativeReview.Stop&&
                                !ConsistentFinalDirectory(current,p,old,directory))
                            current=current with{Action="同集历史稿件待核",Output="",Digest="",Input=null};
                        else if(current.Action==NativeReview.Stop&&!StopReceiptsConfirmed(current,p,old,history??=PreviousForCleanup(uid)))
                            current=current with{Action="末次投稿回执待核"};
                    }
                }
                else if(v!=null||directory.Videos.Any(other=>other.Bvid==p.Bvid))
                    current=current with{Action="身份待核",Reason="原稿编号、标题与回执不符",Output="",Digest="",Input=null};
                else if(p==confirmed){
                    if(current.CanSubmitRevision||current.Action is NativeReview.Stop or NativeReview.SexualHold||current.Attempt>1||current.Attempt<0)
                        throw new InvalidDataException("此稿已登记或需要有效的原始审核回执。");
                    current=(current with{Passed=current.Passed||previouslyPublic}).Observe(-2,"用户确认退回后已移除");
                }
                else if(current.FinalSubmission||current.Action==NativeReview.ReplacedAction)
                    current=current with{Action="末次投稿待核",Output="",Digest="",Input=null};
                if(current!=before)WriteReview(current);
                if(current.Action==NativeReview.Stop&&current.Attempt>=2&&
                    (before?.Action!=NativeReview.Stop||checkedAids==null))changed.Add(p.Collection);
            }
            foreach(var season in changed)TryHoldSeries(uid,season,posts);
            return true;
        });
    }
    internal IntakeJob? ReviewSource(NativeReview row){
        if(!row.CanEdit||row.Output.Length!=0||!NativeReviews(row.Uid).Contains(row))return null;
        var current=NativePosts(row.Uid).SingleOrDefault(p=>p.Aid==row.Aid);
        bool Same(NativePost p)=>p.Uid==row.Uid&&p.Collection==row.Collection&&p.Episode==row.Episode&&p.Title==row.Title;
        if(current==null||current.Bvid!=row.Bvid||!Same(current))return null;
        var owners=Shows().Where(s=>s.Season==row.Collection.ToString()).ToArray();
        if(owners is not [{Tracking:true,Download:true,Upload:true} owner]||MigrationExcluded(owner.Id)||IsShowRemoved(owner.Id)||
           Pauses().Any(p=>p.Paused&&(p.Scope=="upload"||p.Scope=="show"&&p.Key==owner.Id)))return null;
        var jobs=Intakes().Where(j=>j.Show==owner.Id&&j.Episode==row.Episode).ToArray();
        if(jobs is not [{State:"ready",Bind:false,Error:""} job]||IsReviewBlocked(owner.Id,job.Season,row.Episode))return null;
        var digest=DeskClipIdentity(job.Show,job.Season,job.Episode,job.Id,true).Hash;
        if(digest==current.Sha256)return job;
        using var history=Cmd("SELECT receipt FROM native_previous WHERE uid=$0",row.Uid);
        using var reader=history.ExecuteReader();
        while(reader.Read()){
            var previous=JsonSerializer.Deserialize<NativePost>(reader.GetString(0));
            if(previous!=null&&Same(previous)&&previous.Sha256==digest)return job;
        }
        return null;
    }
    internal void NextRestrictedDraft(NativeReview prior,CreatorDirectory directory)=>Atomic(()=>{
        if(!prior.Restricted||!prior.CanEdit||prior.Edit!=null||prior.Action!=NativeReview.First||prior.Output.Length==0||prior.Digest.Length==0||
           directory.Captured<DateTimeOffset.UtcNow.AddMinutes(-40)||directory.Captured>DateTimeOffset.UtcNow||
           directory.Pages!=Math.Max(1,(directory.Videos.Length+49)/50)||
           !NativeReviews(prior.Uid).Contains(prior)||!NativePosts(prior.Uid).Any(p=>p.Aid==prior.Aid&&p.Bvid==prior.Bvid&&
               p.Title==prior.Title&&p.Collection==prior.Collection&&p.Episode==prior.Episode)||
           !directory.Videos.Any(v=>v.Aid==prior.Aid&&v.Bvid==prior.Bvid&&v.Title==prior.Title&&NativeReview.TrafficAffected(v.State,v.Reason)))
            throw new InvalidDataException("请同步并核对原稿和第一档成片。");
        WriteReview(prior with{Action=NativeReview.Second,Output="",Digest="",Input=null});
        return true;
    });
    internal void SaveRevision(NativeReview prior,CutResult file,string? sourceDigest=null)=>Atomic(()=>{
        if(!prior.CanEdit||!NativeReviews(prior.Uid).Contains(prior)||!NativePosts(prior.Uid).Any(p=>p.Aid==prior.Aid))
            throw new InvalidDataException("回执或审核状态已变化，未关联新成片。");
        WriteReview(prior with{Output=file.Output,Digest=file.Sha256,
            Input=file.Source is {} path?new(path,file.SourceWidth,file.SourceHeight,sourceDigest):null});
        return true;
    });
    internal void ArchivePrevious(NativeReview prior,NativePost next,NativeAutoSlot? linked=null){
        var old=NativePosts(next.Uid).SingleOrDefault(p=>p.Collection==next.Collection&&p.Episode==next.Episode);
        var records=NativeReviews(next.Uid);
        // An explicit restart may reproduce an older render for this very
        // episode. Never accept a digest from another episode or the same run.
        bool FromEarlierRun(NativePost candidate){
            if(prior.RestartAid<=0||candidate.Uid!=next.Uid||candidate.Collection!=next.Collection||
               candidate.Episode!=next.Episode||candidate.Title!=next.Title||candidate.Stage!="已受理")return false;
            var chain=records.Where(r=>r.Collection==next.Collection&&r.Episode==next.Episode).ToArray();
            int start=Array.FindIndex(chain,r=>r.Aid==prior.RestartAid);
            if(start!=prior.Attempt+1||start<0||chain[0]!=prior||
               chain[start] is not {Action:NativeReview.ReplacedAction,CanEdit:true} restart||
               restart.BeforeRestart is not {Action:NativeReview.Stop} previous||previous.Aid!=restart.Aid||
               previous.Bvid!=restart.Bvid||previous.Uid!=next.Uid||previous.Collection!=next.Collection||
               previous.Episode!=next.Episode||previous.Title!=next.Title||previous.Reason!=restart.Reason||
               !NativeReview.NormalReturn(restart.Reason)||restart.Input!=prior.Input||!ValidRevisionDigest(restart.Input?.Digest))return false;
            for(int index=0;index<start;index++){
                var current=chain[index];
                if(!SameRevisionRun(prior,current)||current.Attempt!=prior.Attempt-index||
                   current.Replaces is not {} link||!RefersTo(link,chain[index+1]))return false;
            }
            return chain.Skip(start).Any(r=>FinalReceipt(candidate,r));
        }
        bool allowLinked=prior.CanSubmitLinked&&linked is {Continuous:true}&&linked.HasCollection(prior.Collection)&&
            linked.SameScope(this,next.Uid,DateTimeOffset.UtcNow);
        if(!(prior.CanSubmitRevision||allowLinked)||prior.Uid!=next.Uid||prior.Collection!=next.Collection||prior.Episode!=next.Episode||
           old==null||old.Aid!=prior.Aid||old.Bvid!=prior.Bvid||old.Title!=next.Title||next.Title!=prior.Title||
           prior.Digest!=next.Sha256||!records.Contains(prior)||
           old.Sha256==next.Sha256&&!FromEarlierRun(old))
            throw new InvalidDataException("修订回执或成片不符。");
        using(var history=Cmd("SELECT receipt FROM native_previous WHERE uid=$0",old.Uid))
        using(var reader=history.ExecuteReader())
            while(reader.Read())if(JsonSerializer.Deserialize<NativePost>(reader.GetString(0)) is {} archived&&
                archived.Sha256==next.Sha256&&!FromEarlierRun(archived))
                throw new InvalidDataException("与历史投稿成片相同，不重复提交。");
        Exec("INSERT INTO native_previous VALUES($0,$1,$2)",old.Uid,old.Aid,JsonSerializer.Serialize(old));
        Exec("DELETE FROM native_posts WHERE uid=$0 AND aid=$1",old.Uid,old.Aid);
    }
    internal void CancelRevisionTransfer(NativePost pending,NativeReview prior)=>Atomic(()=>{
        if(pending.Stage!="传输中"||pending.Aid!=0||!NativePosts(pending.Uid).Contains(pending))
            throw new InvalidDataException("投稿阶段已变化，保留待核状态。");
        using var query=Cmd("SELECT receipt FROM native_previous WHERE uid=$0 AND aid=$1",pending.Uid,prior.Aid);
        var old=JsonSerializer.Deserialize<NativePost>((string)query.ExecuteScalar()!)!;
        if(old.Collection!=pending.Collection||old.Episode!=pending.Episode||old.Bvid!=prior.Bvid)
            throw new InvalidDataException("原回执与修订任务不符。");
        ReleaseParts(pending);
        Exec("UPDATE native_posts SET digest=$0,aid=$1,bvid=$2,stage=$3,updated=$4 WHERE uid=$5 AND season=$6 AND ep=$7",
            old.Sha256,old.Aid,old.Bvid,old.Stage,old.Updated.ToString("O"),old.Uid,old.Collection,old.Episode);
        Exec("DELETE FROM native_previous WHERE uid=$0 AND aid=$1",old.Uid,old.Aid);
        Event("NATIVE_REVISION_CANCELLED",old.Bvid+" 修订未提交，保留原回执");
        return true;
    });
    internal CreatorDirectory RevisionDirectory(long uid,CreatorDirectory directory,long season){
        var previous=NativeReviews(uid).Where(x=>x.Collection==season&&x.CanSubmitRevision).ToDictionary(x=>x.Aid);
        var members=directory.Seasons.SelectMany(s=>s.Members).ToHashSet();
        return directory with{Videos=directory.Videos.Where(v=>!(v.State==-2&&!members.Contains(v.Aid)&&
            previous.TryGetValue(v.Aid,out var r)&&r.Bvid==v.Bvid&&r.Title==v.Title&&
            (r.Action==NativeReview.ReplacedAction?r.Reason==v.Reason:NativeReview.NormalReturn(v.Reason)))).ToArray()};
    }
}
