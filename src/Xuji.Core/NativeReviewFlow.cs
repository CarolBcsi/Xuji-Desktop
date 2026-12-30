using System.Text.Json;
using System.Text.Json.Serialization;

namespace Xuji.Core;

internal sealed record NativeRevisionInput(string File,int Width,int Height,string? Digest=null);
// This is the old *submission* receipt, not evidence of the original local
// video. A newly supplied file is pinned separately by NativeRevisionInput.
internal sealed record RemovedSourceReceipt(string Show,int Subject,int Season,string SubmittedDigest);

public sealed record NativeReview(long Uid,long Collection,int Episode,long Aid,string Bvid,string Title,
    int Attempt,bool Passed,string Action,string Reason,string Output="",string Digest=""){
    [JsonInclude,JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    internal NativeRevisionInput? Input {get;init;}
    // Title identifies the exact existing archive. Only an output bound to
    // a verified source may propose a different subtitle badge.
    [JsonInclude,JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    internal string? OutputCaption {get;init;}
    // Older splits inherited OutputCaption from the stopped render but always
    // submitted Title. Only a scan tied to this split can change its title.
    [JsonInclude,JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    internal string? SplitCaption {get;init;}
    internal string SubmittedTitle {
        get {
            var caption=Split==null?OutputCaption:PartList!=null?SplitCaption:null;
            return caption is "简中" or "繁中" or "简繁"&&Input?.Digest is {Length:64}&&
                Digest.Length==64&&Output.Length>0?CreatorFreshProof.FormatTitle(Title,caption):Title;
        }
    }
    [JsonInclude,JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    internal NativeReplacementOrigin? Replaces {get;init;}
    [JsonInclude,JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    internal NativeTrafficEdit? Edit {get;init;}
    [JsonInclude,JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    internal long RestartAid {get;init;}
    [JsonInclude,JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public EpisodeSplit? Split {get;init;}
    [JsonInclude,JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    internal bool SeriesChoice {get;init;}
    [JsonInclude,JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    internal Guid? SeriesToken {get;init;}
    [JsonInclude,JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    internal EpisodePostingChoice? AutoSplit {get;init;}
    [JsonInclude,JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    internal NativeSeriesRound? SeriesRound {get;init;}
    [JsonInclude,JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    internal ManualSeriesSource? ManualSource {get;init;}
    [JsonInclude,JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    internal ReviewedSource? Reviewed {get;init;}
    internal bool ReviewedRestart=>Reviewed is {Accepted:null};
    // The old receipt, not the number of proposed files, determines the route.
    // A first conversion of a single video still uses its own editing policy.
    internal bool NewSplitSubmission=>SeriesRound!=null&&Split!=null&&Action==ReplacedAction&&
        Attempt==-1&&Aid>0&&RestartAid==Aid&&SingleSplit==null&&RemovedSource==null&&
        PendingEdit==null&&Edit==null&&WebOrigin==null&&CanSubmitRevision;
    [JsonInclude,JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    internal SingleSplitGrant? SingleSplit {get;init;}
    [JsonInclude,JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    internal string? PartList {get;init;}
    [JsonInclude,JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    internal NativeReview? BeforeRestart {get;init;}
    [JsonInclude,JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    internal RemovedSourceReceipt? RemovedSource {get;init;}
    [JsonInclude,JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    internal NativeEditReceipt? PendingEdit {get;init;}
    [JsonInclude,JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    internal NativeWebOrigin? WebOrigin {get;init;}
    // Passed belongs to this exact review cycle. Preserve the earlier
    // public receipt separately when the short repair starts a fresh cycle.
    [JsonInclude,JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    internal bool PreviouslyPublic {get;init;}
    internal bool HadPublicReceipt=>Passed||PreviouslyPublic;
    // Local to this AID and its accepted CID list. Never inherit this field
    // when recording the next acceptance (PreviouslyPublic spans the chain).
    [JsonInclude,JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    internal bool SplitPublished {get;init;}
    internal bool RestartPublishedSplit=>SplitPublished&&PreviouslyPublic&&ManualSource==null&&
        !ReviewedRestart&&SeriesRound!=null&&Split!=null&&Action==ReplacedAction&&Attempt==-1&&RestartAid==Aid;
    internal NativeSeriesRound? ProposedRound=>RestartPublishedSplit?SeriesRound!.WithoutEndings():SeriesRound;
    // A returned longest version can start a short repair without the
    // current version ever having passed. Only acceptance consumes a turn.
    internal bool StartsBaseRound=>Action==Repair&&HadPublicReceipt;
    internal int NextAttempt=>(ManualSource!=null||ReviewedRestart)&&Split!=null&&Attempt==-1&&Action==ReplacedAction?
        NativeSeriesRound.Start(Split):SeriesRound is {} series&&Attempt==-1&&Action==ReplacedAction?
        (RestartPublishedSplit?0:series.NextLevel(HadPublicReceipt)):Passed||StartsBaseRound?0:Attempt+1;
    public const string Repair="公开后补档",First="第一次加长",Second="第二次加长",Final="最长版最后一次投稿",Stop="本集停投",Public="已通过";
    public const string SexualHold="涉色情单集停投",ReplacedAction="已恢复待出片";
    internal const string ConfirmedRemoval="用户确认退回后已移除";
    internal bool RemovedOriginal=>Reason==ConfirmedRemoval&&Attempt==0&&RestartAid==0&&BeforeRestart==null&&
        RemovedSource==null&&Replaces==null&&Edit==null&&PendingEdit==null&&Input==null&&Split==null&&
        Output==""&&Digest==""&&((Action==First&&!Passed)||(Action==Repair&&Passed));
    internal bool RestoredRemoval=>Action==ReplacedAction&&Attempt==-1&&CanEdit&&Reason==ConfirmedRemoval&&
        RemovedSource is {Show.Length:>0,Subject:>0,Season:>0,SubmittedDigest.Length:64}&&
        Input?.Digest is {Length:64}&&BeforeRestart is {RemovedOriginal:true} original&&
        (original.Uid,original.Aid,original.Bvid,original.Title,original.Collection,original.Episode)==
        (Uid,Aid,Bvid,Title,Collection,Episode);
    internal const string Unclear="退回原因待核";
    // Legacy records can describe a fourth submission. They remain evidence,
    // but cannot be selected to create a new upload.
    public bool FinalSubmission=>Action==Final;
    public bool CanEdit=>PendingEdit==null&&(Action==ReplacedAction?Attempt==-1&&!Passed&&Edit==null&&Aid>0&&RestartAid==Aid&&
        (!PlatformHold(Reason)||ManualSource is {HeldState:-4} approval&&approval.Matches(this)||
            Reviewed is {Accepted:null,State:-4} reviewed&&reviewed.Matches(this)):
        Action is First or Second or Repair&&!(Restricted&&
        (Replaces?.Kind==NativeTrafficEdit.Linked||Edit is {Phase:not NativeTrafficEdit.Alternate})));
    public bool Restricted=>Passed&&Action is First or Second;
    public bool CanSubmitRevision=>CanEdit&&!Restricted&&!SubmissionForbidden(Reason);
    internal bool LegacyFinalReceipt=>FinalSubmission&&!Passed&&Attempt==2&&Edit==null&&
        Replaces is {Kind:null}&&Output.Length>0&&Digest.Length==64&&Input?.Digest is {Length:64}&&NormalReturn(Reason);
    internal bool CanSubmitLinked=>WebOrigin==null&&Restricted&&Action==Second&&CanEdit&&Edit is {Phase:NativeTrafficEdit.Alternate} edit&&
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
    internal bool PendingEpisodeSplit=>Action==Stop&&Attempt==2&&!HadPublicReceipt&&Edit==null&&PendingEdit==null&&
        SeriesRound==null&&!SeriesChoice&&Split==null&&SingleSplit==null&&BeforeRestart==null&&RestartAid==0&&
        AutoSplit is {Automatic:true} choice&&choice.OriginalAid==Aid&&Store.ValidRevisionDigest(choice.OriginalDigest)&&
        choice.Matches(Uid,choice.Show,choice.Subject,choice.Season,Collection,Episode)&&
        choice.Recipe==EpisodeSplit.DefaultSeries&&Store.CorrectableEpisodeReturn(Reason);
    public string Summary=>PendingEdit==null&&Action!=SexualHold&&SubmissionForbidden(Reason)?
        (RightsComplaint(Reason)?"权利投诉":Reason==OriginalCopyrightRestriction?"版权限制":"投稿受限")+" · 保留原稿":
        PendingEpisodeSplit?"待转分 P · 核对原片和编辑权限":
        SeriesRound!=null&&Action==ReplacedAction&&Split!=null?
        (RestartPublishedSplit?"分 P 通过后退回 · ":"分 P · ")+NativeSeriesRound.LevelName(NextAttempt)+" · "+(PendingEdit!=null?"编辑待核":NewSplitSubmission?
            Output.Length>0?"新稿待核":"新稿待出片":Output.Length>0?"成片待核":"待出片"):
        Restricted&&Replaces?.Kind==NativeTrafficEdit.Linked?"修订后仍限流 · 停止追加":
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
    // For a never-approved submission, the platform's "露点" wording is
    // treated as the sexual-content stop class as well. Once the same episode
    // has a prior public receipt, only an explicit "色情" decision is terminal;
    // ordinary wording such as "露点" follows the normal repair path.
    static readonly string[] SexualReasons=["色情","露点","淫秽","淫穢","涉黄","涉黃","性交易","性行为","性行為","黄色内容","成人影片","成人视频"];
    static readonly string[] BlockedReasons=["锁定","鎖定","账号限制","账号受限","账号异常","账号冻结","帐号限制","帐号受限","账户限制",
        "账户受限","封禁","封号","禁言","禁投","验证","驗證","安全检查","风险控制","风控","操作受限","限制操作","平台限制",
        "平台受限","平台异常","系统异常","无权限","权限不足","权限受限","没有权限","无权投稿","禁止投稿","禁止上传","禁止重投",
        "限制投稿","限制上传","暂不可投稿","暂停投稿","不可重投","不得重投","投稿限制","投稿受限","身份核实","登录失效",
        "账号安全","版权限制","版权受限","版权争议","未经授权","未获授权","侵犯版权","版权待确认","侵权","取消投稿资格"];
    // A lock on an individual draft is distinct from a prohibition on publishing.
    internal const string OriginalCopyrightRestriction="原稿详情已确认版权限制";
    internal const string OriginalPublicationRestriction="原稿详情已确认投稿受限";
    internal static bool RightsComplaint(string? reason)=>!string.IsNullOrWhiteSpace(reason)&&
        (reason.Contains("权利人")&&reason.Contains("投诉")||reason.Contains("侵权投诉")||
         reason.Contains("版权投诉")||reason.Contains("著作权投诉")||reason.Contains("权利投诉"));
    internal static bool SubmissionForbidden(string? reason)=>!string.IsNullOrWhiteSpace(reason)&&
        (BlockedReasons.Any(word=>word is not ("锁定" or "鎖定")&&reason.Contains(word))||RightsComplaint(reason));
    internal static bool PlatformHold(string? reason)=>!string.IsNullOrEmpty(reason)&&BlockedReasons.Any(reason.Contains);
    // An explicit "色情" decision is terminal regardless of prior history.
    // Broader wording such as "露点" only enters the sexual hold when this
    // episode has never had a public receipt; a previously public episode uses
    // the ordinary short repair path for that wording.
    internal static bool SexualReason(string? reason,bool previouslyPassed=false){
        if(string.IsNullOrWhiteSpace(reason))return false;
        if(reason.Contains("色情",StringComparison.OrdinalIgnoreCase))return true;
        return !previouslyPassed&&SexualReasons.Any(reason.Contains);
    }
    internal static bool NormalReturn(string? reason,bool previouslyPassed=false)=>
        !SexualReason(reason,previouslyPassed)&&!PlatformHold(reason);
    // Some older owner reads persisted only this local classification. It
    // can identify the held episode, never the live reason or edit rights.
    internal const string OwnerSexualHold="原稿详情触发涉色情单集停投";
    internal bool HeldSeriesSource=>Action==SexualHold&&SeriesRound!=null;
    internal bool MayCheckLockedSource=>Action==SexualHold&&MatchesSourceDetail(-4,Reason);
    internal bool MatchesSourceDetail(int state,string reason){
        if(Action!=SexualHold||!NativeTrafficEdit.ReturnLabel(state,reason)||
           !SexualReason(reason,HadPublicReceipt)||NativeTrafficEdit.RestrictedReason(reason)||
           NativeTrafficEdit.StillProcessing(reason)||new[]{"不予","不得","禁止","不可再次","不可重新",
               "不允许","请勿","需授权","需要授权","提供授权","限制发布","投稿资格"}.Any(reason.Contains))return false;
        return Reason==OwnerSexualHold||Reason==reason;
    }
    // Only a matching list placeholder may stand in for the detailed
    // rejection during preparation. Editing still needs the owner's detail.
    internal bool SameHeldReturn(int state,string reason){
        if(ManualSource is {} grant&&grant.HeldState!=state||
           Reviewed is {Accepted:null} proof&&(proof.State!=state||!proof.Matches(this)))return false;
        var prior=ManualSource==null&&!ReviewedRestart?this:BeforeRestart;
        if(prior is {Action:SexualHold}&&(prior.HeldSeriesSource||prior.Reason==OwnerSexualHold||ReviewedRestart||state==-4)){
            if(prior.MatchesSourceDetail(state,reason))return true;
            if(prior.Reason!=OwnerSexualHold&&!prior.MatchesSourceDetail(state,prior.Reason))return false;
            return state==-2&&reason=="退回仅自见 · 稿件中发现问题。"||
                   state==-4&&NativeTrafficEdit.ReturnLabel(state,reason)&&
                   reason.Split(" · ",2,StringSplitOptions.TrimEntries) is [_] or [_,"稿件中发现问题。"];
        }
        return state==-2&&(reason==Reason||reason=="退回仅自见 · 稿件中发现问题。"&&
            Action==SexualHold&&NativeTrafficEdit.ReturnLabel(-2,Reason)&&SexualReason(Reason,HadPublicReceipt)&&
            !PlatformHold(Reason)&&!NativeTrafficEdit.RestrictedReason(Reason));
    }
    internal static bool NeedsFocusedRecheck(NativePost post,NativeReview? review,DirectoryVideo video)=>
        review is {Action:Final,Passed:false,Attempt:>=2}&&post.Aid==review.Aid&&post.Bvid==review.Bvid&&
        post.Title==review.Title&&post.Collection==review.Collection&&post.Episode==review.Episode&&
        video.Aid==post.Aid&&video.Bvid==post.Bvid&&video.Title==post.Title&&video.State==-2&&NormalReturn(video.Reason);
    internal NativeReview Observe(int state,string reason){
        // Only a read of the exact new CID can consume this reservation.
        if(PendingEdit!=null)return this;
        if((ManualSource!=null||ReviewedRestart)&&Action==ReplacedAction&&CanEdit&&SameHeldReturn(state,reason))return this;
        NativeReview Hold(string action)=>this with{Action=action,Reason=reason,Output="",Digest="",Input=null,Edit=null};
        // An explicit restart is a local intention, not a new platform receipt.
        // If the original becomes public before a new AID exists, its original
        // source and chain still own any later repair.
        if((state!= -2||Reason!=reason||!CanEdit||RemovedSource!=null)&&Attempt==-1&&RestartAid==Aid&&BeforeRestart is {BeforeRestart:null} prior&&
           (prior.Action is Stop or SexualHold||prior.RemovedOriginal||Split!=null&&
               (prior.Action is First or Second||SeriesChoice&&prior.Action==Repair&&prior.HadPublicReceipt))&&
           prior.Uid==Uid&&prior.Collection==Collection&&prior.Episode==Episode&&
           prior.Aid==Aid&&prior.Bvid==Bvid&&prior.Title==Title)
            return prior.Observe(state,reason);
        if(Action==SexualHold&&state!=0)return state==-2&&SexualReason(reason,HadPublicReceipt)?this with{Reason=reason}:this;
        if(state==-2&&Action==ReplacedAction&&CanEdit&&Reason==reason)return this;
        if(state is -2 or -4&&SexualReason(reason,HadPublicReceipt))return Hold(SexualHold);
        // The list can reduce a detailed owner-side complaint to a generic
        // "locked". Never treat that loss of detail as lifted restrictions.
        if((Reason is OriginalCopyrightRestriction or OriginalPublicationRestriction||RightsComplaint(Reason))&&!RightsComplaint(reason)&&(state!=0||TrafficAffected(state,reason)))return this;
        // A public web edit can remain traffic-limited after its first check.
        // A later return reopens *observation*, never a new submission. Restore
        // the exact waiting tuple so the archived CID and web declaration can
        // be independently matched in ObserveTrafficReturn before any repair.
        if(Edit is {Phase:NativeTrafficEdit.OriginalOnly} original&&state is -2 or -4){
            if(NativeTrafficEdit.RestrictedReason(reason))return this with{Reason=reason};
            if(WebOrigin is not {Valid:true}||!Restricted||Action!=First||!original.Matches(this)||
               original.Accepted is not {} sent||original.Checked is not {} checkedAt||sent<original.Started||checkedAt<sent||
               Digest!=original.FirstDigest||NativeTrafficEdit.RestrictedReason(Reason)||
               !NativeTrafficEdit.ReturnLabel(state,reason)||NativeTrafficEdit.StillProcessing(reason))return this;
            return this with{Reason=reason,Edit=original with{Phase=NativeTrafficEdit.Waiting,Checked=null}};
        }
        if(Edit?.Monitoring==true&&Edit.Matches(this)){
            // A generic list status cannot erase a specific restriction read
            // from the owner detail. Only a normal public result can clear it.
            if((state!=0||TrafficAffected(state,reason))&&NativeTrafficEdit.RestrictedReason(Reason)&&
               !NativeTrafficEdit.RestrictedReason(reason))return this;
            return this with{Reason=reason};
        }
        if(TrafficAffected(state,reason)){
            // Older builds incorrectly promoted a still-public traffic draft
            // to Repair. Reuse the verified long output only for its original
            // edit route. Never treat a public post as a missing one.
            if(Restricted)return this with{Reason=reason};
            if(Action==Repair&&TrafficAffected(0,Reason)&&Reason==reason&&Output.Length>0&&
               Path.GetFileName(Output).StartsWith($"{Aid}-{First}-",StringComparison.Ordinal))
                return this with{Passed=true,Action=First};
            return this with{Passed=true,Action=First,Reason=reason,Output="",Digest="",Input=null};
        }
        if(state==0)return this with{Passed=true,Action=Public,Reason=reason,Output="",Digest="",Input=null,
            Edit=Edit is null?null:Edit with{Phase=NativeTrafficEdit.Restored}};
        if(state is not (-2 or -4))return CanEdit||FinalSubmission?
            this with{Action="状态待核",Reason=reason,Output="",Digest="",Input=null}:this;
        // Re-reading the same terminal receipt must not detach a finished
        // render. A different action invalidates the old recipe instead.
        bool cycle=PreviouslyPublic&&Attempt is 2 or 3&&Split==null&&SingleSplit==null&&Edit==null;
        if(cycle&&(SubmissionForbidden(reason)||SubmissionForbidden(Reason)))
            return Hold("平台限制待核") with{Reason=SubmissionForbidden(reason)?reason:Reason};
        string next=Passed||cycle?Repair:Action is Stop or Final?Stop:Attempt switch{
            0 when PreviouslyPublic||RestartAid==0&&(Replaces==null||Reviewed is {Accepted:not null} active&&active.Binds(this))||
                RestartAid>0&&RestartAid==Replaces?.OriginalAid=>First,
            1=>Second,2 or 3=>Stop,_=>"修订回执待核"};
        return this with{Action=next,Reason=reason,Output=next==Action?Output:"",Digest=next==Action?Digest:"",Input=next==Action?Input:null,
            Edit=next==Repair&&Edit?.Phase==NativeTrafficEdit.Restored?null:Edit};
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
    void WriteReview(NativeReview value){
        SeriesHoldTable();
        Exec($"""
            INSERT INTO native_reviews(seq,uid,season,ep,aid,record) VALUES({NextReviewSequence},$0,$1,$2,$3,$4)
            ON CONFLICT(uid,aid) DO UPDATE SET record=excluded.record
            """,value.Uid,value.Collection,value.Episode,value.Aid,JsonSerializer.Serialize(value));
    }

    // Count only each episode's current round. Other episodes finishing
    // out of order, pending or public never erase a completed failure.
    static bool TerminalAttempt(NativeReview row)=>row.SeriesRound is {} round?
        row.Attempt==3&&round.Level==3:!row.SeriesChoice&&row.Attempt is 2 or 3;
    internal static int[] StoppedEpisodes(IEnumerable<NativeReview> newestFirst)=>
        newestFirst.GroupBy(r=>(r.Uid,r.Collection,r.Episode))
            .Where(g=>!g.Any(r=>r.HadPublicReceipt)).Select(g=>g.First())
            .Where(r=>r.Action==NativeReview.Stop&&TerminalAttempt(r)&&r.Episode>0&&r.PendingEdit==null)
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

    // Older builds did not propagate PreviouslyPublic past every edit.
    // Follow confirmed CIDs or an explicit AID link, never title alone.
    internal bool VerifiedPublicHistory(NativeReview row,NativePost post,NativeReview[] records,NativePost[] previous)=>
        TracePublicHistory(row,post,records,previous)==true;
    // Unknown lineage must neither grant a public repair nor establish a
    // never-public terminal failure. Each intermediate series edit stores
    // Attempt=-1 for its proposal, and Level for its accepted predecessor.
    bool? TracePublicHistory(NativeReview row,NativePost post,NativeReview[] records,NativePost[] previous){
        if(!ReceiptIdentityMatches(post,row))return null;
        if(row.HadPublicReceipt||post.Stage is "已公开入集并核序" or "等待排序" or "排序待核" or "入集待核")return true;
        if(post.Stage!="已受理"||OriginalEdits(row) is not {} edits)return null;
        var history=previous.Where(p=>p.Uid==row.Uid&&p.Collection==row.Collection&&p.Episode==row.Episode)
            .ToDictionary(p=>p.Aid);
        NativeReplacementOrigin? binding=null;
        while(true){
            if(row.Replaces==null&&!edits.Any(e=>e.Review.Aid==row.Aid)){
                if(row.SeriesRound is {} root&&(root.Base==null||root.Level!=NativeSeriesRound.Start(root.Base)||
                   root.Digest!=post.Sha256))return null;
                return PublicBeforeRemoval(post);
            }
            if(PreviousRevision(post,row.Replaces,edits,records,history) is not (var prior,var old)||
               !ReceiptIdentityMatches(old,prior)||prior.PendingEdit!=null||
               old.Stage is not ("已受理" or "已公开入集并核序" or "等待排序" or "排序待核" or "入集待核"))return null;
            if(row.SeriesRound is {} accepted){
                if(!SeriesHistoryStep(accepted,post,prior,old))return null;
            }else if(prior.NextAttempt!=row.Attempt)return null;
            if(prior.Aid!=row.Aid){
                if(row.Replaces is not {Kind:null,Subject:>0,Season:>0} link||string.IsNullOrWhiteSpace(link.ShowId)||
                   !RefersTo(link,prior)||binding!=null&&!SameBinding(binding,link)||
                   row.SeriesRound is {} series&&(link.Subject!=series.Subject||link.Season!=series.Season||
                       link.ShowId!=series.Show))return null;
                binding=link;
            }
            if(prior.HadPublicReceipt||old.Stage!="已受理")return true;
            if(prior.ReviewedRestart&&(prior.Reviewed?.Matches(prior)!=true||!prior.Reviewed.Binds(prior,old)))return null;
            row=(prior.SeriesChoice||prior.ManualSource!=null||prior.ReviewedRestart)&&prior.BeforeRestart!=null?prior.BeforeRestart:prior;
            if(!ReceiptIdentityMatches(old,row))return null;
            if(row.HadPublicReceipt)return true;
            post=old;
        }
    }

    internal void ObserveReviews(long uid,CreatorDirectory directory,NativePost? confirmed=null,bool previouslyPublic=false,
        IReadOnlySet<long>? checkedAids=null,IReadOnlyList<NativePost>? transferTargets=null,NativeCreator? reader=null,
        NativeDirectoryPrefetch? transferRead=null){
        if(uid<=0||directory.Pages!=Math.Max(1,(directory.Videos.Length+49)/50)||
            directory.Captured>DateTimeOffset.UtcNow||directory.Captured<DateTimeOffset.UtcNow.AddMinutes(-40))
            throw new InvalidDataException("请刷新账号目录后再核对审核状态。");
        var videos=directory.Videos.ToDictionary(x=>x.Aid);
        bool wakeCleanup=false;
        Atomic(()=>{
            var posts=NativePosts(uid).Where(x=>x.Aid>0).OrderBy(x=>x.Updated).ToArray();
            if(transferTargets!=null&&(confirmed!=null||checkedAids==null||!NativeRepairPlan.Complete(directory)||
                transferRead==null||!transferRead.Recent||!transferRead.MatchesResult(directory)||
                !checkedAids.SetEquals(transferTargets.Select(p=>p.Aid))||
                transferTargets.Any(p=>!posts.Contains(p)||p.Stage!="已受理"||
                    !videos.TryGetValue(p.Aid,out var v)||v.Bvid!=p.Bvid||v.Title!=p.Title||v.State is not (-2 or -4))))
                throw new ArchiveRefreshRequiredException(context:"同番末次审核对应的稿件发生变化");
            if(confirmed!=null&&(!posts.Contains(confirmed)||RemovedCopyrightProtected(confirmed)||PartMembershipManifest(confirmed)!=null||
               videos.ContainsKey(confirmed.Aid)||
               directory.Videos.Any(x=>x.Bvid==confirmed.Bvid)||directory.Seasons.Any(s=>s.Members.Contains(confirmed.Aid))||
               confirmed.Updated>=directory.Captured))throw new InvalidDataException("请核实已移除的稿件和回执。");
            var old=NativeReviews(uid);
            NativePost[]? history=null;
            var changed=new HashSet<long>();
            foreach(var p in posts){
                // A partial refresh proves nothing about an unrelated or not-yet-visible receipt.
                if(checkedAids!=null&&!checkedAids.Contains(p.Aid))continue;
                var before=old.SingleOrDefault(x=>x.Aid==p.Aid);
                if(transferTargets!=null&&(before==null||transferRead!.Started<=p.Updated||
                   !transferRead.ReturnDetails.TryGetValue(p.Aid,out var readback)||!MatchesReturnedFile(p,before,readback)))
                    throw new ArchiveRefreshRequiredException(context:"同番末次稿件已有新回执");
                // The transfer slice has just verified this exact receipt.
                // Its other rows still carry the original catalogue time.
                var checkedAt=transferTargets==null?directory.Captured:transferRead!.Started;
                var current=before??new NativeReview(uid,p.Collection,p.Episode,p.Aid,p.Bvid,p.Title,0,
                    p.Stage is "已公开入集并核序" or "等待排序" or "排序待核" or "入集待核","待回查","");
                if(current.Bvid!=p.Bvid||current.Title!=p.Title||current.Collection!=p.Collection||current.Episode!=p.Episode)continue;
                if(current.PendingEdit!=null)continue;
                // The same AID, BV and title survive a CID replacement. A cached
                // rejection from before that edit must not retire the new file.
                // A focused read advances only the verified AID, never the age
                // of the entire directory. A caller's ID list is not evidence.
                if(p.Updated>checkedAt&&(current.Action=="编辑已受理"||RevisionEditSequence(current)>0)&&
                   (checkedAids==null||reader?.Account?.Uid!=uid||
                    !reader.VerifiedSince(directory,p.Aid,p.Updated,p.Collection)))continue;
                if(current is {Action:"编辑已受理",SeriesRound:null,Split:null,Edit:null}&&
                   videos.TryGetValue(p.Aid,out var pending)&&pending.Bvid==p.Bvid&&pending.Title==p.Title&&
                   pending.State is 0 or -2 or -4&&NativeTrafficEdit.StillProcessing(pending.Reason)&&
                   !NativeReview.SexualReason(pending.Reason,current.HadPublicReceipt)&&
                   !NativeReview.SubmissionForbidden(pending.Reason))continue;
                if(!current.HadPublicReceipt&&p.Stage=="已受理"&&
                   (current.Replaces!=null||current.Attempt>0||current.Action=="编辑已受理")&&
                   VerifiedPublicHistory(current,p,old,history??=PreviousForCleanup(uid)))
                    current=current with{PreviouslyPublic=true};
                if(!current.Passed&&!current.RestoredRemoval&&current.BeforeRestart?.HadPublicReceipt!=true&&
                   !(current.SeriesRound!=null&&current.PreviouslyPublic)&&
                   p.Stage is "已公开入集并核序" or "等待排序" or "排序待核" or "入集待核"){
                    // Membership proves prior publication, not a fresh approval.
                    // Do not erase a completed repair between two observations
                    // of the same returned draft. The actual read still follows.
                    if(current is {Action:NativeReview.Repair,HadPublicReceipt:true,Edit:null,Split:null,
                            Output.Length:>0,Digest.Length:64,Input.Digest.Length:64}&&
                       videos.TryGetValue(p.Aid,out var priorRead)&&priorRead.State is -2 or -4&&
                       priorRead.Title==p.Title&&priorRead.Bvid==p.Bvid&&current.Observe(priorRead.State,priorRead.Reason)==current)
                        current=current with{Passed=true};
                    else current=current.Observe(0,"已有公开回执");
                }
                if(videos.TryGetValue(p.Aid,out var v)&&v.Title==p.Title&&v.Bvid==p.Bvid){
                    var previous=current;
                    current=current.Observe(v.State,v.Reason);
                    var coverage=v.State is -2 or -4?PostedParts(p):default;
                    if(ObserveSeriesRound(p,previous,current,v,directory,checkedAt) is {} series)
                        current=series;
                    else if(coverage.Count>1&&current.Action!=NativeReview.SexualHold)
                        current=current with{Action="多集稿退回待核",Output="",Digest="",Input=null};
                    else if(coverage.Count==1&&before!=null&&current.Action!=NativeReview.SexualHold&&
                        (ConfirmedSplitEdit(before,p)!=null||before.RestartAid>0&&before.RestartAid!=before.Aid&&
                            old.Any(r=>r.Aid==before.RestartAid&&r.SingleSplit!=null&&r.Digest==p.Sha256&&
                                r.Collection==p.Collection&&r.Episode==p.Episode&&r.SubmittedTitle==p.Title&&r.Split!=null&&
                                before.Replaces is {} origin&&RefersTo(origin,r))))
                        // The user approved exactly one split experiment. An
                        // edited AID has attempt zero and no new link to itself.
                        // Never reinterpret that as permission for an extension.
                        current=current with{Action=NativeReview.Stop,Passed=false,PreviouslyPublic=current.HadPublicReceipt,
                            Output="",Digest="",Input=null,Edit=null};
                    else if(coverage.Count==1&&!current.Passed&&current.Action is NativeReview.First or NativeReview.Second&&
                        before?.Action!=NativeReview.ReplacedAction&&NativeReview.NormalReturn(v.Reason))
                        current=current with{Action=NativeReview.Stop,Output="",Digest="",Input=null};
                    else if(!current.Passed&&current.Action is NativeReview.First or NativeReview.Second or NativeReview.Stop or NativeReview.ReplacedAction or NativeReview.Repair&&
                       (before?.Action!=NativeReview.Stop||current.StartsBaseRound)){
                        bool preservedPublic=(current.SeriesChoice||current.ReviewedRestart)&&current is {Action:NativeReview.ReplacedAction,
                            BeforeRestart.HadPublicReceipt:true}&&ReceiptIdentityMatches(p,current)&&
                            p.Stage is "已公开入集并核序" or "等待排序" or "排序待核" or "入集待核";
                        if(p.Stage!="已受理"&&!preservedPublic||directory.Videos.Count(x=>x.Bvid==p.Bvid)!=1||
                           directory.Seasons.Any(s=>s.Members.Contains(p.Aid)&&(s.Id!=p.Collection||!s.Complete||
                               s.Count!=s.Members.Length||s.Members.Count(a=>a==p.Aid)!=1))||
                           directory.Seasons.Count(s=>s.Members.Contains(p.Aid))>1)
                            current=current with{Action="修订回执待核",Output="",Digest="",Input=null};
                        else if((current.Action==NativeReview.Stop||current.StartsBaseRound)&&
                                !ConsistentFinalDirectory(current,p,old,directory))
                            current=current with{Action="同集历史稿件待核",Output="",Digest="",Input=null};
                        else if(current.Action==NativeReview.Stop&&!StopReceiptsConfirmed(current,p,old,history??=PreviousForCleanup(uid)))
                            current=current with{Action="末次投稿回执待核"};
                    }
                }
                else if(current.Edit?.Monitoring==true&&current.Edit.Matches(current))continue;
                else if(v!=null||directory.Videos.Any(other=>other.Bvid==p.Bvid))
                    current=current with{Action="身份待核",Reason="原稿编号、标题与回执不符",Output="",Digest="",Input=null};
                else if(p==confirmed){
                    if(current.SeriesRound!=null||current.CanSubmitRevision||current.Action is NativeReview.Stop or NativeReview.SexualHold||current.Attempt>1||current.Attempt<0)
                        throw new InvalidDataException("此稿已登记或需要有效的原始审核回执。");
                    current=(current with{Passed=current.Passed||previouslyPublic}).Observe(-2,NativeReview.ConfirmedRemoval);
                }
                // The list may briefly lose an archive during deletion or
                // pagination. Retain the exact proposal and any finished media.
                // Only a separate, positive deletion proof can reopen dispatch.
                else if(current.NewSplitSubmission&&PriorSeriesParts(p,current)!=null)continue;
                else if(current.FinalSubmission||current.Action==NativeReview.ReplacedAction&&!current.RestoredRemoval)
                    current=current with{Action="末次投稿待核",Output="",Digest="",Input=null};
                if(v!=null&&v.Aid==p.Aid&&v.Bvid==p.Bvid&&v.Title==p.Title&&ExplicitCopyrightReturn(v.State,v.Reason)){
                    SaveCopyrightReturn(p,current,directory,v,checkedAt);
                    // Keep the exact restriction even if the next list only
                    // reports a generic failed review or a missing article.
                    if(current.Action!=NativeReview.SexualHold&&current.PendingEdit==null&&
                        !NativeReview.RightsComplaint(v.Reason)&&!NativeReview.SubmissionForbidden(current.Reason))
                        current=current with{Reason=NativeReview.OriginalCopyrightRestriction};
                }
                current=WithEpisodeSplitFallback(p,before,current,directory,checkedAt);
                if(current!=before){
                    if(before?.SeriesRound!=null&&(!current.NewSplitSubmission||current.Reason!=before.Reason||
                       current.SeriesRound!=before.SeriesRound))ForgetSplitDecision(before);
                    WriteReview(current);
                }
                if(!current.HadPublicReceipt&&current.Action==NativeReview.Stop&&current is {Attempt:3,SeriesRound.Level:3}&&
                    (before?.Action!=NativeReview.Stop||checkedAids==null||transferTargets!=null))changed.Add(p.Collection);
            }
            foreach(var season in changed)wakeCleanup|=TryHoldSeries(uid,season,posts,directory,transferTargets==null?null:transferRead);
            if(checkedAids==null&&confirmed==null)ReconcilePublicSeriesHolds(uid,posts,directory);
            return true;
        });
        if(wakeCleanup&&RuntimePaths.TestDirectory==null)WakeTrackingCleanup();
    }
    internal IntakeJob? ReviewSource(NativeReview row){
        if(!row.CanEdit||row.Output.Length!=0||!NativeReviews(row.Uid).Contains(row))return null;
        var current=NativePosts(row.Uid).SingleOrDefault(p=>p.Aid==row.Aid);
        bool Same(NativePost p)=>p.Uid==row.Uid&&p.Collection==row.Collection&&p.Episode==row.Episode&&p.Title==row.Title;
        if(current==null||current.Bvid!=row.Bvid||!Same(current))return null;
        var owners=Shows().Where(s=>s.Season==row.Collection.ToString()).ToArray();
        if(owners is not [{Tracking:true,Download:true,Upload:true} owner]||MigrationExcluded(owner.Id)||IsShowRemoved(owner.Id)||
           Pauses().Any(p=>p.Paused&&(p.Scope=="preparation"||p.Scope=="show"&&p.Key==owner.Id)))return null;
        var jobs=Intakes().Where(j=>j.Show==owner.Id&&j.Episode==row.Episode).ToArray();
        if(jobs is not [{State:"ready",Bind:false,Error:""} job]||IsReviewBlocked(owner.Id,job.Season,row.Episode))return null;
        var digest=DeskClipIdentity(job.Show,job.Season,job.Episode,job.Id,true).Hash;
        if(digest==current.Sha256)return job;
        if(OriginalEdits(row) is not {} edits)return null;
        if(edits.Count>0||row.Replaces is {Kind:null}&&NativeReviews(row.Uid).Any(r=>
            r.Collection==row.Collection&&r.Episode==row.Episode&&r.SubmittedTitle!=r.Title))
            return ReviewMatchesLocal(row,current,job.Local,job.Digest,digest)?job:null;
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
    internal void SaveRevision(NativeReview prior,CutResult file,string? sourceDigest=null,string? caption=null,
        RevisionRecipe? recipe=null,string? stagedOutput=null)=>Atomic(()=>{
        // Rendering can take several minutes while the focused receipt watcher
        // refreshes the same post.  The object captured at render start is then
        // stale even though the AID and post identity are still valid.  Binding
        // against that stale record orphaned every completed revision, leaving
        // the queue in "锁定待核" and causing the same episode to render again.
        // Re-read the current record and preserve only its latest classification.
        var current=NativeReviews(prior.Uid).SingleOrDefault(x=>x.Aid==prior.Aid);
        var post=NativePosts(prior.Uid).SingleOrDefault(x=>x.Aid==prior.Aid);
        if(current is null||post is null||!current.CanEdit||
            post.Bvid!=current.Bvid||post.Title!=current.Title||post.Collection!=current.Collection||
            post.Episode!=current.Episode||prior.Uid!=current.Uid||prior.Aid!=current.Aid||
            prior.Collection!=current.Collection||prior.Episode!=current.Episode||prior.Title!=current.Title||
            prior.Bvid!=current.Bvid||prior.Attempt!=current.Attempt||prior.Action!=current.Action||
            prior.RestartAid!=current.RestartAid||prior.Split!=current.Split||prior.Passed!=current.Passed||
            prior.Reviewed!=current.Reviewed||current.Reviewed is {} reviewed&&
            (!reviewed.Binds(current,post)||file.Source!=reviewed.File||sourceDigest!=reviewed.Hash||
             current.ReviewedRestart&&ReviewedRestartScope(current,true)!=true))
            throw new InvalidDataException("回执或审核状态已变化，未关联新成片。");
        var observedCaption=ProgrammeAdGuard.ScreenCaption(sourceDigest);
        if(ProgrammeAdGuard.NoSubtitles(caption)||ProgrammeAdGuard.NoSubtitles(observedCaption))
            throw new InvalidDataException("明确没有中文字幕的正片不能关联投稿。");
        if(current.Output.Length!=0||current.Digest.Length!=0){
            if(current.Output==file.Output&&current.Digest==file.Sha256)return true;
            throw new InvalidDataException("本集已登记其他成片，保留原有凭据。");
        }
        caption=observedCaption??caption;
        if(stagedOutput!=null)ArchiveRevisionBoundary(current,file,stagedOutput,recipe==null);
        if(recipe!=null)RememberRevisionRender(current,post,file,recipe);
        WriteReview(current with{Output=file.Output,Digest=file.Sha256,OutputCaption=caption is "简中" or "繁中" or "简繁"?caption:null,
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
        if(prior.WebOrigin!=null||!(prior.CanSubmitRevision||allowLinked)||prior.Uid!=next.Uid||prior.Collection!=next.Collection||prior.Episode!=next.Episode||
           old==null||old.Aid!=prior.Aid||old.Bvid!=prior.Bvid||old.Title!=prior.Title||next.Title!=prior.SubmittedTitle||next.Title.Length>80||
           prior.Digest!=next.Sha256||!records.Contains(prior)||
           old.Sha256==next.Sha256&&!(prior.NewSplitSubmission&&prior.RestartPublishedSplit)&&!FromEarlierRun(old)&&
              !(linked?.ConfirmedRepair(prior,old,next)==true&&linked.SameScope(this,next.Uid,DateTimeOffset.UtcNow)))
            throw new InvalidDataException("修订回执或成片不符。");
        var history=PreviousForCleanup(old.Uid);
        if(old.Sha256==next.Sha256&&prior.NewSplitSubmission&&
            !RetainRepeatedSplit(prior,old,next,old,linked,records,history))
            throw new InvalidDataException("同一份分 P 成片缺少本稿公开后退回和完整分段依据。");
        foreach(var archived in history.Where(p=>p.Sha256==next.Sha256)){
            if(!FromEarlierRun(archived)&&!SamePublicRoundOutput(prior,old,next,archived,linked,records,history)&&
               !RetainRepeatedSplit(prior,old,next,archived,linked,records,history))
                throw new InvalidDataException("与历史投稿成片相同，不重复提交。");
        }
        Exec("INSERT INTO native_previous VALUES($0,$1,$2)",old.Uid,old.Aid,JsonSerializer.Serialize(old));
        Exec("DELETE FROM native_posts WHERE uid=$0 AND aid=$1",old.Uid,old.Aid);
    }
    // Deterministic renders can reproduce a previous round's file. Only an
    // actively claimed, explicitly uneditable replacement may reuse that hash.
    // Trace each archived AID back to the actual render and source, including
    // any intervening confirmed edits of that AID.
    bool SamePublicRoundOutput(NativeReview row,NativePost live,NativePost next,NativePost archived,
        NativeAutoSlot? grant,NativeReview[] records,NativePost[] history){
        static bool Eligible(NativeReview r)=>r.HadPublicReceipt&&r.CanSubmitRevision&&
            r.Action is NativeReview.Repair or NativeReview.First or NativeReview.Second&&
            r.Edit==null&&r.WebOrigin==null&&r.Split==null&&r.SingleSplit==null&&
            !NativeReview.SubmissionForbidden(r.Reason)&&!NativeReview.SexualReason(r.Reason,true);
        if(!Eligible(row)||!ValidRevisionDigest(row.Input?.Digest)||!ValidRevisionDigest(row.Digest)||
           next is not {Stage:"传输中",Aid:0,Bvid:""}||!FinalReceipt(live,row)||archived.Stage!="已受理"||
           archived.Uid!=row.Uid||archived.Collection!=row.Collection||archived.Episode!=row.Episode||
           archived.Title!=row.Title||archived.Aid==live.Aid||archived.Bvid==live.Bvid||
           grant==null||!grant.IsClaiming(row.Collection,row.Episode)||!grant.IsEditUnavailable(row)||
           !grant.SameScope(this,row.Uid,DateTimeOffset.UtcNow)||OriginalEdits(row) is not {} edits)return false;
        var previous=history.ToDictionary(p=>p.Aid);
        NativeReplacementOrigin? binding=null;
        var step=row;
        while(step.Replaces!=null||edits.Any(e=>e.Review.Aid==live.Aid)){
            if(PreviousRevision(live,step.Replaces,edits,records,previous) is not (var parent,var old)||
               !Eligible(parent)||parent.Input!=row.Input||parent.RestartAid!=row.RestartAid||
               parent.NextAttempt!=step.Attempt||!ReceiptIdentityMatches(old,parent)||
               old.Stage is not ("已受理" or "已公开入集并核序" or "等待排序" or "排序待核" or "入集待核"))return false;
            if(parent.Aid!=step.Aid){
                if(step.Replaces is not {Kind:null,Subject:>0,Season:>0} link||string.IsNullOrWhiteSpace(link.ShowId)||
                   !RefersTo(link,parent)||binding!=null&&!SameBinding(binding,link))return false;
                binding=link;
            }
            if(live==archived)return parent.Digest==row.Digest&&parent.Action==row.Action;
            step=parent;live=old;
        }
        return false;
    }
    internal void CancelRevisionTransfer(NativePost pending,NativeReview prior)=>Atomic(()=>{
        if(pending.Stage!="传输中"||pending.Aid!=0||!NativePosts(pending.Uid).Contains(pending))
            throw new InvalidDataException("投稿阶段已变化，保留待核状态。");
        using var query=Cmd("SELECT receipt FROM native_previous WHERE uid=$0 AND aid=$1",pending.Uid,prior.Aid);
        var old=JsonSerializer.Deserialize<NativePost>((string)query.ExecuteScalar()!)!;
        if(old.Collection!=pending.Collection||old.Episode!=pending.Episode||old.Bvid!=prior.Bvid||
           old.Uid!=prior.Uid||old.Aid!=prior.Aid||old.Title!=prior.Title||
           pending.Title!=prior.SubmittedTitle||pending.Sha256!=prior.Digest)
            throw new InvalidDataException("原回执与修订任务不符。");
        ReleaseParts(pending);
        Exec("UPDATE native_posts SET digest=$0,aid=$1,bvid=$2,stage=$3,updated=$4,title=$8 WHERE uid=$5 AND season=$6 AND ep=$7",
            old.Sha256,old.Aid,old.Bvid,old.Stage,old.Updated.ToString("O"),old.Uid,old.Collection,old.Episode,old.Title);
        Exec("DELETE FROM native_previous WHERE uid=$0 AND aid=$1",old.Uid,old.Aid);
        Event("NATIVE_REVISION_CANCELLED",old.Bvid+" 修订未提交，保留原回执");
        return true;
    });
    internal CreatorDirectory RevisionDirectory(long uid,CreatorDirectory directory,long season,NativeReview? target=null){
        var records=NativeReviews(uid);
        var previous=records.Where(x=>x.Collection==season&&x.CanSubmitRevision).ToDictionary(x=>x.Aid);
        var members=directory.Seasons.SelectMany(s=>s.Members).ToHashSet();
        // Project only the proven predecessor out of the duplicate check.
        // Never mutate the account snapshot or hide a foreign/public copy.
        var exact=target!=null&&target.Uid==uid&&target.Collection==season&&
            previous.GetValueOrDefault(target.Aid)==target&&AutomaticReview(target,directory)&&
            !NativeReview.SubmissionForbidden(target.Reason)&&
            directory.Seasons.All(g=>g.Complete&&g.Members.Length==g.Count)&&
            directory.Seasons.Sum(g=>g.Members.Count(a=>a==target.Aid))<=1&&
            directory.Seasons.All(g=>g.Id==season||!g.Members.Contains(target.Aid));
        var omit=exact?target!.Aid:0;
        var earlierMember=exact?PendingSplitMember(target!,directory):0;
        // Old releases could submit the second extension twice. That earlier
        // AID cannot be posted again, but is still duplicate evidence after
        // the operator explicitly restarts its *fourth* rejected successor.
        // Omit it only from this duplicate check, with the whole chain proven.
        var legacy=new Dictionary<long,NativeReview>();
        NativePost[]? history=null,live=null;
        foreach(var current in records.Where(r=>r.Collection==season&&(target==null||exact&&target==r)&&
                    r.BeforeRestart is {Action:NativeReview.Stop,Attempt:3})){
            var restart=current;
            NativePost? edited=null;
            if(current.Action!=NativeReview.ReplacedAction){
                if(target!=null||current.Action!=NativeReview.Public||!current.Passed)continue;
                live??=NativePosts(uid);
                if(live.Where(p=>p.Aid==current.Aid).ToArray() is not [var submitted]||
                   ConfirmedSplitEdit(current,submitted) is not {} accepted)continue;
                restart=accepted.Review;
                edited=submitted with{Title=restart.Title,Sha256=accepted.Prior,Stage="已受理"};
            }
            var stopped=restart.BeforeRestart!;
            if(stopped.Aid!=restart.Aid||stopped.Bvid!=restart.Bvid||stopped.Title!=restart.Title||
               stopped.Uid!=uid||stopped.Collection!=season||stopped.Episode!=restart.Episode||
               stopped.Reason!=restart.Reason||stopped.Replaces is not {Kind:null} link||restart.Replaces!=link||
               members.Contains(stopped.Aid)||members.Contains(link.OriginalAid)||
               NativeReview.SubmissionForbidden(stopped.Reason)||!NativeReview.NormalReturn(stopped.Reason,stopped.HadPublicReceipt)||
               records.Where(r=>r.Uid==uid&&RefersTo(link,r)&&r.LegacyFinalReceipt).ToArray() is not [var prior]||
               NativeReview.SubmissionForbidden(prior.Reason))continue;
            history??=PreviousForCleanup(uid);
            live??=NativePosts(uid);
            var priorReceipt=edited??live.Concat(history).SingleOrDefault(p=>FinalReceipt(p,stopped));
            if(priorReceipt is {} receipt&&
               StopReceiptsConfirmed(stopped,receipt,records,history))legacy[prior.Aid]=prior;
        }
        // Only suppress an older locked version after a proven replacement
        // linked to that exact archived AID. Never hide a live duplicate.
        var predecessors=new HashSet<long>();
        if(exact&&target!.Replaces!=null){
            var archived=(history??PreviousForCleanup(uid)).ToDictionary(p=>p.Aid);
            var child=target;
            while(child.Replaces is {Kind:null} link&&link.Collection==season&&link.Episode==target.Episode&&
                  previous.TryGetValue(link.OriginalAid,out var parent)&&parent.Episode==target.Episode&&
                  parent.SubmittedTitle==child.Title&&link.OriginalBvid==parent.Bvid&&
                  archived.TryGetValue(parent.Aid,out var receipt)&&receipt.Bvid==parent.Bvid&&
                  receipt.Title==parent.Title&&receipt.Collection==season&&receipt.Episode==parent.Episode&&
                  !members.Contains(parent.Aid)&&!NativeReview.SubmissionForbidden(parent.Reason)&&
                  (!NativeReview.SexualReason(parent.Reason,parent.HadPublicReceipt)||
                   link.EditUnavailable&&parent.Reviewed is {Accepted:null} source&&source.Matches(parent)&&
                   source.Binds(parent,receipt)&&source.Show==link.ShowId&&source.Subject==link.Subject&&
                   source.Season==link.Season&&child.Reviewed is {Accepted:not null} replacement&&
                   replacement.Binds(child)&&(replacement with{Accepted=null})==source&&
                   directory.Videos.Any(v=>v.Aid==parent.Aid&&v.State==source.State&&v.Reason==parent.Reason))&&
                  directory.Videos.Count(v=>v.Aid==parent.Aid||v.Bvid==parent.Bvid)==1&&
                  predecessors.Add(parent.Aid))child=parent;
        }
        var manual=exact?HistoricalPredecessors(uid,directory,review:target):[];
        var videos=directory.Videos.Where(v=>{
            if(manual.Contains(v.Aid)||v.Aid==earlierMember)return false;
            if(omit>0&&v.Aid==omit&&v.State is -2 or -4)return false;
            if(v.State==-2&&legacy.TryGetValue(v.Aid,out var earlier)&&earlier.Bvid==v.Bvid&&
                earlier.Title==v.Title&&earlier.Reason==v.Reason)return false;
            if(v.State==-4&&predecessors.Contains(v.Aid)&&previous.TryGetValue(v.Aid,out var prior)&&
                prior.Bvid==v.Bvid&&prior.Title==v.Title&&prior.Reason==v.Reason)return false;
            return !(v.State==-2&&!members.Contains(v.Aid)&&previous.TryGetValue(v.Aid,out var r)&&
                r.Bvid==v.Bvid&&r.Title==v.Title&&!NativeReview.SubmissionForbidden(v.Reason)&&(target==null||r.Episode==target.Episode)&&
                (r.Action==NativeReview.ReplacedAction?r.Reason==v.Reason&&(!r.ReviewedRestart||predecessors.Contains(v.Aid)):
                    NativeReview.NormalReturn(v.Reason,r.HadPublicReceipt)));
        }).ToArray();
        var groups=omit==0?directory.Seasons:directory.Seasons.Select(g=>
            g.Id==season&&g.Members.Any(a=>a==omit||a==earlierMember)?g with{
                Members=g.Members.Where(a=>a!=omit&&a!=earlierMember).ToArray(),
                Count=g.Count-g.Members.Count(a=>a==omit||a==earlierMember)}:g).ToArray();
        return directory with{Videos=videos,Seasons=groups};
    }
}
