using System.Runtime.CompilerServices;

namespace Xuji.Core;

internal sealed partial record ExistingPartOutline {
    internal sealed record Observation(int Count,string State,int[] Episodes);
    sealed record Source(long Uid,Dictionary<long,long> Cids);
    sealed record Result(long Uid,Dictionary<long,Observation> Rows,NativeDetail[] Details);
    static readonly ConditionalWeakTable<NativeMembers,Source> Sources=new();
    static readonly ConditionalWeakTable<CreatorDirectory,Result> Reports=new();
    static readonly IReadOnlyDictionary<long,Observation> Empty=new Dictionary<long,Observation>();
    internal static void RememberMembers(NativeMembers members,long uid,Dictionary<long,long> cids)=>
        Sources.Add(members,new(uid,cids));
    internal static void Bind(CreatorDirectory directory,long uid,Dictionary<long,NativeDetail> details,Dictionary<long,NativeMembers> members){
        NativeMemberTitles.Bind(directory,uid,members);
        var rows=new Dictionary<long,Observation>();
        var videos=directory.Videos.ToLookup(x=>x.Aid);
        var related=new List<NativeDetail>();
        foreach(var group in directory.Seasons){
            if(group.State!=0||!group.Complete||group.Count!=group.Members.Length||
                !members.TryGetValue(group.Id,out var raw)||raw.Title!=group.Title||raw.Id!=group.Id||
                raw.Members==null||!raw.Members.SequenceEqual(group.Members))continue;
            Sources.TryGetValue(raw,out var source);
            foreach(long aid in group.Members){
                if(!details.TryGetValue(aid,out var d)||!Seen.TryGetValue(d,out var proof)||proof.Uid!=uid||
                    proof.Collection!=group.Id||d.Aid!=aid||videos[aid].Count()!=1)continue;
                var v=videos[aid].First();
                if(v.State!=0||v.Title!=d.Title||v.Bvid!=d.Bvid)continue;
                var state=source==null||source.Uid!=uid||!source.Cids.TryGetValue(aid,out var cid)?"missing_cid":
                    cid==proof.FirstCid?"first_cid_match":"different_cid";
                rows[aid]=new(proof.Count,state,proof.Episodes);
                related.Add(d);
            }
        }
        if(rows.Count>0)Reports.Add(directory,new(uid,rows,related.ToArray()));
    }
    internal static IReadOnlyDictionary<long,Observation> For(CreatorDirectory directory,long uid,DirectorySeason group){
        if(!Reports.TryGetValue(directory,out var report)||uid!=report.Uid||
            !directory.Seasons.Any(g=>ReferenceEquals(g,group)))return Empty;
        return group.Members.Where(report.Rows.ContainsKey).Distinct().ToDictionary(a=>a,a=>report.Rows[a]);
    }
    internal static string? GroupState(CreatorDirectory d,long uid,DirectorySeason g){
        if(!g.Title.Contains('全')||!d.Seasons.Any(s=>ReferenceEquals(s,g)))return null;
        var rows=ExistingOrder.Audit(d).Where(r=>r.Id==g.Id).ToArray();
        ExistingDuplicate[] dup=[];
        var details=Reports.TryGetValue(d,out var r)&&r.Uid==uid?r.Details:[];
        if(Project(d,uid,details,rows,ref dup)==0)return null;
        return rows[0].Status=="分 P 重叠"?"part_overlap":"part_coverage_pending";
    }
}
