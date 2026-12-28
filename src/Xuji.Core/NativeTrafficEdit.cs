namespace Xuji.Core;

// The first revision stays on the original AID. The second is a single
// explicitly linked submission. A timeout is never evidence of rejection.
internal sealed record NativeTrafficEdit(long Owner,long Aid,string Bvid,long Collection,int Episode,
    string FirstDigest,long BeforeCid,long OriginalSeconds,long ExpectedSeconds,
    string Phase,DateTimeOffset Started,DateTimeOffset? Accepted=null,DateTimeOffset? Checked=null){
    internal const string Editing="换源待核",Waiting="等待复查",Alternate="第二档待投",
        Held="需核对",Restored="已恢复",Linked="限流修订",OriginalOnly="仅可编辑原稿";
    internal static readonly TimeSpan Delay=TimeSpan.FromMinutes(30);
    internal bool Monitoring=>Phase is Editing or Waiting or Held;
    internal string Label=>Phase switch{
        Waiting=>$"已换源 · {Accepted?.Add(Delay).ToLocalTime():MM-dd HH:mm} 复查",
        Editing=>"换源回执待核 · 不重发",
        Held=>"稿件管理待核 · 不重发",
        Restored=>"流量状态正常 · 保留原稿",
        Alternate=>"原稿仍限流 · 第二档修订",
        OriginalOnly=>"原稿仍限流 · 保留未选择的版权类型，不按自制另投",
        _=>"状态待核"
    };
    internal bool Matches(NativeReview row)=>Owner>0&&Owner==row.Uid&&Aid==row.Aid&&Bvid==row.Bvid&&
        Collection==row.Collection&&Episode==row.Episode&&BeforeCid>0&&OriginalSeconds>0&&
        FirstDigest.Length==64&&FirstDigest.All(char.IsAsciiHexDigit)&&ExpectedSeconds>OriginalSeconds+60;
    internal static bool Normal(DirectoryVideo video)=>video.State==0&&
        video.Reason.Trim().TrimEnd('。') is "开放浏览" or "已开放浏览";
    internal static bool Allowed(DirectoryVideo v)=>NativeReview.TrafficAffected(v.State,v.Reason)&&
        !new[]{"版权","投诉","侵权","色情","封禁","不可修改","禁止","不可投稿","著作权","未授权","资格","申诉","验证","违规"}
            .Any(v.Reason.Contains);
    static readonly string[] Restrictions=["版权","投诉","申诉","著作权","未授权","禁止","不可投稿","资质","违规","限流","投稿频率"];
    static readonly string[] Processing=["待审核","审核中","复审中","转码中","处理中"];
    internal static bool RestrictedReason(string reason)=>NativeReview.SubmissionForbidden(reason)||Restrictions.Any(reason.Contains);
    internal static bool StillProcessing(string reason)=>Processing.Any(reason.Contains);
    internal static bool ReturnLabel(int state,string text){
        var label=text.Split(" · ",2,StringSplitOptions.TrimEntries)[0].TrimEnd('。','.');
        return state switch{
            -2=>label is "退回仅自见" or "退回" or "被退回" or "已退回" or "已被退回" or "稿件退回" or
                "稿件已退回" or "审核退回" or "审核未通过",
            -4=>label is "已锁定" or "锁定" or "被锁定" or "已被锁定" or "稿件已锁定" or "稿件锁定" or
                "稿件被锁定" or "稿件已被锁定",
            _=>false
        };
    }

    internal NativeTrafficEdit Outcome(NativeEditOutcome outcome,DateTimeOffset now){
        if(Phase!=Editing||Accepted!=null||now<Started)throw new InvalidDataException("换源回执已经变化。");
        return outcome switch{
            NativeEditOutcome.Submitted=>this with{Phase=Waiting,Accepted=now},
            NativeEditOutcome.Unavailable=>this with{Phase=Alternate,Checked=now},
            NativeEditOutcome.NeedsAttention=>this with{Phase=Held,Checked=now},
            _=>this
        };
    }

    internal NativeTrafficEdit Observe(DirectoryVideo video,NativeArchiveReadback detail,DateTimeOffset captured,DateTimeOffset now){
        if(Phase is not (Waiting or Editing)||captured<Started||captured>now||now-captured>TimeSpan.FromMinutes(40)||
           detail.Uid!=Owner||detail.Aid!=Aid||detail.Bvid!=Bvid||video.Bvid!=Bvid||video.Aid!=Aid||
           detail.Title!=video.Title||detail.State!=0||detail.Pending||detail.Parts!=1||detail.Cid is not >0||detail.Cid==BeforeCid||
           detail.Duration is not long length||Math.Abs((double)length-ExpectedSeconds)>4||
           video.State!=0||!detail.Normal&&!detail.Affected)return this;
        // If the UI response was lost, establish a new observation interval from
        // the first time this exact previously unseen duration is confirmed.
        if(Accepted==null)return this with{Phase=Waiting,Accepted=now};
        if(captured<Accepted.Value+Delay||now<Accepted.Value+Delay)return this;
        if(Normal(video)&&detail.Normal)return this with{Phase=Restored,Checked=now};
        if(Allowed(video))return this with{Phase=Alternate,Checked=now};
        return this;
    }
}
