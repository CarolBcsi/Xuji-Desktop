using System.Globalization;
using System.Text;

namespace Xuji.Core;

// A queue entry, a render, and even an accepted submission are not proof of
// publication. Only this account's complete directory can release a series.
internal sealed record UploadSeriesAudit(int? Total,int Count,int Skipped,string Hold,
    IReadOnlyDictionary<int,string> Pending){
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
    internal string Detail {
        get{
            if(Pending.Count==0)return Summary;
            return Summary+"。"+string.Join("。",Pending.OrderBy(p=>p.Key).GroupBy(p=>p.Value)
                .Select(g=>g.Key+" "+string.Join("、",g.Take(24).Select(p=>p.Key))+(g.Count()>24?" 等":"")+" 集"));
        }
    }
    internal static UploadSeriesAudit Unknown(string hold)=>new(null,0,0,hold,new Dictionary<int,string>());

    // Respect explicit future dates. A single high source number cannot
    // introduce holes, or certify the entire series. Previously observed
    // account work still has to be settled, including unresolved submissions.
    internal static int[] Scope(int? reliable,EpisodeCoverage evidence,CalendarEpisode[] air,
        IEnumerable<int> observed,DateTimeOffset now,out bool upcoming){
        var today=DateOnly.FromDateTime(now.ToOffset(TimeSpan.FromHours(8)).DateTime);
        int future=air.Where(x=>x is {Episode:>0 and <=99999}&&
            DateOnly.TryParseExact(x.Airdate,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var date)&&date>today)
            .Select(x=>x.Episode).DefaultIfEmpty(100000).Min();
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
        ILookup<SourceMatching.Parts,Entry> byTitle,Dictionary<int,string> needs,out Dictionary<int,Entry> published){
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
            if(published.ContainsKey(entry.Number)){
                if(entry.Video.State!=-100)needs[entry.Number]="同集多稿待核";
                continue;
            }
            needs.TryAdd(entry.Number,status!=""?status:"尚未入集");
        }
        return "";
    }
}
