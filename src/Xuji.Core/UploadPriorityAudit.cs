using System.Globalization;
using System.Text;

namespace Xuji.Core;

// A queue entry, a render, and even an accepted submission are not proof of
// publication. Only this account's complete directory can release a series.
internal sealed record UploadSeriesAudit(int? Total,int Count,int Skipped,string Hold,
    IReadOnlyDictionary<int,string> Pending){
    internal CalendarEpisode? NextAir {get;init;}
    internal bool Waiting=>Hold!=""||Pending.Count!=0;
    internal string Summary {
        get{
            string scope=Total==Count?"全 "+Count+" 集":Count==0?"当前排期":"已确认 "+Count+" 集";
            string omit=Skipped==0?"":$" · 已排除 {Skipped} 集";
            string result=Hold!=""?Hold:Pending.Count>0?$"待处理 {Pending.Count} 集":
                Count==0?"尚未开播":Count==Skipped?"当前范围已排除":Total==Count&&Skipped==0?"已公开入集并核序":"当前范围已核对";
            return scope+" · "+result+omit;
        }
    }
    // Counts only. The overview is also exported by the desktop monitor.
    // Keep private review text and episode identities in the local detail.
    internal string WaitBreakdown {
        get{
            if(Hold!=""||Pending.Count==0)return Summary;
            int rights=0,stopped=0,limited=0,review=0,preparing=0,other=0;
            foreach(var label in Pending.Values){
                switch(label){
                    case "权利限制" or "版权限制" or "原稿已删，版权待处理":rights++;break;
                    case "单集停投" or "涉色情待处理":stopped++;break;
                    case "公开限流待处理":limited++;break;
                    case "审核中" or "转码中" or "处理中" or "修改审核中":review++;break;
                    case "缺原片待下载" or "补档待下载" or "待出片" or "修订待出片":preparing++;break;
                    default:other++;break;
                }
            }
            var groups=new List<string>(6);
            void Counted(string name,int count){if(count>0)groups.Add($"{name} {count}");}
            Counted("权利限制",rights);
            Counted("单集停投",stopped);
            Counted("公开限流",limited);
            Counted("平台处理中",review);
            Counted("待备片",preparing);
            Counted("其他待办",other);
            return string.Join(" · ",groups);
        }
    }
    internal string Detail {
        get{
            var text=new StringBuilder(Summary);
            if(Hold!="")text.Append("。").Append(NextStep(Hold));
            foreach(var group in Pending.OrderBy(p=>p.Key).GroupBy(p=>p.Value))
                text.AppendLine().Append(group.Key).Append(' ').Append(Episodes(group.Select(p=>p.Key).ToArray()))
                    .Append(" · ").Append(NextStep(group.Key));
            if(NextAir is {} air)
                text.AppendLine().Append($"第 {air.Episode} 集排期 {air.Airdate}（北京时间）。未播不算缺集，播出后再核对。");
            return text.ToString();
        }
    }
    // Keep typical seasons complete, including long contiguous runs. Bound
    // pathological lists of alternating statuses in the compact desktop card.
    static string Episodes(int[] numbers){
        var ranges=new List<string>();
        for(int i=0;i<numbers.Length;i++){
            if(ranges.Count>=24)return string.Join("、",ranges)+$" 集，另有 {numbers.Length-i} 集见完整计划";
            int start=numbers[i];
            while(i+1<numbers.Length&&numbers[i+1]==numbers[i]+1)i++;
            ranges.Add(start==numbers[i]?start.ToString():$"{start}–{numbers[i]}");
        }
        return string.Join("、",ranges)+" 集";
    }
    internal static string NextStep(string status)=>status switch{
        "已移出追番" or "追踪已关闭" or "下载已关闭" or "投稿已关闭" or "名单已关闭"=>
            "到「我的追番」核对开关。保留关闭时，可选「仅优先可投」。",
        "整部停投，需处理" or "整部停投" or "单集停投"=>"到「停投与恢复」核对原因，优先顺序不会解除停投。",
        "涉色情待处理"=>"本集停投。到「打码审阅」检查整集，核对处理后的素材再决定是否恢复。",
        "版权限制" or "权利限制"=>"到「回执与核序」核对版权要求，未解决前不重投。",
        "原稿已删，版权待处理"=>"已保留删除前的审核原因。到「回执与核序」核对版权要求，未解决前不重投。",
        "换片已出片，待核稿"=>"已使用审阅确认的副本。到「上传顺序」查看进度，投稿前还要核对本人稿件。",
        "分 P 原稿已删，准备新稿"=>"先核实退回原因和全部分段。本稿通过后再退回，用无片尾版另投。首审退回按下一档另投。",
        "公开限流待处理"=>"稿件仍然公开。到「审核与修订」查看限流说明，等待回查，不按退回重投。",
        "原稿已删，编辑待核"=>"已发出的编辑仍需回查。保留目标视频编号和档位，避免重复投稿。",
        "平台限制" or "原稿不可编辑" or "原稿暂缓" or "已锁定"=>"到「回执与核序」核对原稿权限，不凭锁定另投。",
        "审核中" or "修改审核中" or "转码中" or "处理中"=>"等待平台结果，到「回执与核序」查看进度。",
        "受理待核" or "提交待核" or "编辑待核" or "回执冲突" or "未提交待复核" or "已删待核" or
            "回执或目录待核" or "等待定点回查" or "补档回读"=>"先在「回执与核序」核对同集稿件，避免重复投稿。",
        "尚未入集" or "入集待核" or "排序待核" or "合集顺序待核"=>"到「回执与核序」核对合集成员和顺序。",
        "缺原片待下载" or "补档待下载" or "待补查来源" or "仅查集" or "简中待查" or "来源暂停" or "来源待刷新" or "下载待复查"=>
            "等待可用原片。到「我的追番」的本番进度查看选源和下载条件。",
        "待出片" or "修订待出片"=>"等待出片完成，可在「完整计划」查看进度。",
        "待投稿" or "传输中"=>"在「上传顺序」查看排片和传输进度。",
        "作品、季或合集绑定待核" or "集数或身份资料待核" or "总集数和已播范围待核" or "排期待核" or "集数待核"=>
            "到「我的追番」核对作品、季度和已播集数。",
        "合集身份或状态待核" or "账号目录或合集成员待核" or "合集成员或集号待核" or "同集多稿待核"=>
            "同步账号目录，再核对合集和同集稿件。",
        _=>"到「完整计划」查看当前状态和处理条件。"
    };
    internal static UploadSeriesAudit Unknown(string hold)=>new(null,0,0,hold,new Dictionary<int,string>());

    // Respect explicit future dates. A single high source number cannot
    // introduce holes, or certify the entire series. Previously observed
    // account work still has to be settled, including unresolved submissions.
    internal static int[] Scope(int? reliable,EpisodeCoverage evidence,CalendarEpisode[] air,
        IEnumerable<int> observed,DateTimeOffset now,out bool upcoming)=>
        ScopeAndDate(reliable,evidence,air,observed,now,out upcoming,out _);
    internal static int[] ScopeAndDate(int? reliable,EpisodeCoverage evidence,CalendarEpisode[] air,
        IEnumerable<int> observed,DateTimeOffset now,out bool upcoming,out CalendarEpisode? nextAir){
        var today=DateOnly.FromDateTime(now.ToOffset(TimeSpan.FromHours(8)).DateTime);
        var first=air.Where(x=>x is {Episode:>0 and <=99999}&&
            DateOnly.TryParseExact(x.Airdate,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var date)&&date>today)
            .MinBy(x=>x.Episode);
        int future=first?.Episode??100000;
        nextAir=first!=null&&future<=(reliable??99999)&&
            !air.Any(x=>x!=null&&x.Episode==future&&x.Airdate!=first.Airdate)?first:null;
        upcoming=future==1;
        var seen=evidence.Aired.Concat(evidence.Available).Where(x=>x>0&&x<future&&x<=99999&&x<=(reliable??99999)).ToHashSet();
        var known=observed.Where(x=>x>0&&x<=99999&&x<future&&x<=(reliable??99999)).ToHashSet();
        if(reliable is >0 and <=99999){
            int end=Math.Min(reliable.Value,future-1);
            // A partial catalogue can lag the same season's already verified
            // work. Bridge gaps only within the trusted total and airing window.
            if(future==100000&&seen.Count>0)end=Math.Max(seen.Max(),known.DefaultIfEmpty(0).Max());
            if(end>0)seen.UnionWith(Enumerable.Range(1,end));
        }
        // Without a reliable total, keep only exact observations.
        seen.UnionWith(known);
        return seen.Order().ToArray();
    }
}

internal sealed partial class UploadPriorityOrder {
    readonly int firstWhole;
    readonly int firstWaiting;
    readonly long verifiedOwner;
    readonly CreatorDirectory? verifiedDirectory;
    readonly Dictionary<string,UploadSeriesAudit>? reports;
    readonly HashSet<(string Collection,int Episode)>? excluded;
    internal UploadPriorityOrder(UploadPriorityOrder original,long uid,CreatorDirectory directory,
        Dictionary<string,UploadSeriesAudit> records,ManualUploadQueueEntry[] manual):this(original.Targets){
        verifiedOwner=uid;
        verifiedDirectory=directory;
        reports=records;
        excluded=Removed(manual);
        firstWaiting=FindWhole(t=>!records.TryGetValue(t.Collection,out var report)||report.Waiting);
    }
    int FindWhole(Func<UploadPriorityTarget,bool> accepts){
        for(int i=0;i<Targets.Count;i++)if(Targets[i].WholeSeries&&accepts(Targets[i]))return i;
        return int.MaxValue;
    }
    HashSet<(string,int)> Removed(ManualUploadQueueEntry[] manual)=>manual.Where(x=>x.Removed&&Contains(x.Collection,0))
        .Select(x=>(x.Collection,x.Episode)).ToHashSet();
    internal bool HasWhole=>firstWhole!=int.MaxValue;
    bool Recent=>verifiedDirectory!=null&&NativeRepairPlan.CurrentTimestamp(verifiedDirectory.Captured,DateTimeOffset.UtcNow);
    internal int RequiredRank=>!HasWhole||!Recent?firstWhole:firstWaiting;
    internal int RequiredFor(long uid,CreatorDirectory? directory)=>verifiedOwner==uid&&ReferenceEquals(directory,verifiedDirectory)?
        RequiredRank:firstWhole;
    internal UploadSeriesAudit? Report(string collection)=>reports==null||!Recent?null:reports.GetValueOrDefault(collection);
    internal UploadPriorityOrder ForDirectory(long uid,CreatorDirectory? directory,ManualUploadQueueEntry[] manual)=>
        !HasWhole||reports==null||verifiedOwner==uid&&ReferenceEquals(directory,verifiedDirectory)&&
            excluded!.SetEquals(Removed(manual))?this:new(Targets);
    internal bool AppliesTo(long uid)=>!HasWhole||reports==null||verifiedOwner==uid;
    internal bool ReadyOnly(long collection,int episode){
        int rank=Rank(collection,episode);
        return rank!=int.MaxValue&&Targets[rank] is {Episode:0,ReadyOnly:true};
    }
}

internal sealed class PrioritySelectionChangedException():InvalidOperationException("请先核对整部优先，未领取其他作品。");

internal sealed partial class NativeAutoSlot {
    internal bool AllowsNewUpload(long owner,CreatorDirectory? directory,long collection,int episode){
        var turn=PriorityTurn;
        return owner==uid&&turn.Allows(collection,episode)&&
            turn.Order.Rank(collection,episode)<=turn.Order.RequiredFor(owner,directory);
    }
    internal bool AllowsNewUpload(long owner,CreatorDirectory? directory,CreatorQueueItem item)=>
        long.TryParse(item.Collection,out long collection)&&AllowsNewUpload(owner,directory,collection,item.Episode);
    internal void RequirePriorityClaim(long owner,CreatorQueueItem item){
        var turn=PriorityTurn;
        if(Continuous&&turn.Order.Any&&(!turn.Order.AppliesTo(owner)||!turn.Allows(item)))
            throw new PrioritySelectionChangedException();
    }
}

internal static class UploadPriorityDirectory {
    internal sealed record Entry(DirectoryVideo Video,int Number,SourceMatching.Parts Name);
    internal static Entry Parse(DirectoryVideo video){
        string title=video.Title.Normalize(NormalizationForm.FormKC);
        var labels=NativeOrder.Labels.Matches(title);
        int number=labels.Count==1&&NativeOrder.TryNumber(labels[0],out var ep)?ep:0;
        return new(video,number,NativeAlias.Parse(NativeOrder.Labels.Replace(title,"").Trim()));
    }
    internal static string Restriction(string? reason)=>NativeReview.SexualReason(reason)?"涉色情待处理":
        NativeReview.RightsComplaint(reason)||reason?.Contains("版权")==true||reason?.Contains("著作权")==true?"版权限制":
        NativeReview.SubmissionForbidden(reason)?"平台限制":"";
    internal static string Online(DirectoryVideo video){
        var limit=Restriction(video.Reason);
        if(limit!="")return limit;
        return video.State switch{
            0=>NativeReview.TrafficAffected(0,video.Reason)?"公开限流待处理":"",
            -30 or -1=>"审核中",-60=>"转码中",-6=>"处理中",-100=>"已删待核",
            -4=>"已锁定",-2=>"退回待处理",-50=>"仅自见",_=>"状态待核"
        };
    }
    internal static string Check(DirectorySeason season,NativeAlias.Names names,Dictionary<long,Entry> byAid,
        ILookup<SourceMatching.Parts,Entry> byTitle,Dictionary<int,string> needs,out Dictionary<int,Entry> published,
        Func<Entry,Entry,bool>? predecessor=null){
        published=[];
        if(!names.Usable||!names.Exact(season.Title)||season.State!=0)return "合集身份或状态待核";
        int previous=0;
        foreach(long aid in season.Members){
            if(!byAid.TryGetValue(aid,out var row)||row.Number<=0||!names.Exact(row.Name))return "合集成员或集号待核";
            if(row.Number<=previous)return row.Number==previous?"同集多稿待核":"合集顺序待核";
            previous=row.Number;
            var status=Online(row.Video);
            if(status!="")needs[row.Number]=status;
            else published[row.Number]=row;
        }
        var members=season.Members.ToHashSet();
        foreach(var entry in names.Identities.SelectMany(key=>byTitle[key])){
            if(members.Contains(entry.Video.Aid)||entry.Number<=0)continue;
            var status=Online(entry.Video);
            if(published.TryGetValue(entry.Number,out var member)){
                if(entry.Video.State!=-100&&!(entry.Video.State is -2 or -4&&predecessor?.Invoke(member,entry)==true))
                    needs[entry.Number]="同集多稿待核";
                continue;
            }
            needs.TryAdd(entry.Number,status!=""?status:"尚未入集");
        }
        return "";
    }
}
