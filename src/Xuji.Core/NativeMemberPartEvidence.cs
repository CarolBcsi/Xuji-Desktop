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
    internal static void CopyMemberEvidence(NativeMembers members,NativeMembers copy){
        if(Sources.TryGetValue(members,out var source))Sources.Add(copy,source);
    }
    internal static void BindPrefetch(CreatorDirectory source,CreatorDirectory next,long uid,
        Dictionary<long,NativeDetail> details,Dictionary<long,NativeMembers> members,NativeDirectoryPrefetch read){
        if(source.Captured!=next.Captured||source.Seasons.Length!=next.Seasons.Length)return;
        // A cached archive may still be present after membership was withdrawn.
        // Carry only details actually proven in the preceding snapshot.
        var verified=new Dictionary<long,NativeDetail>();
        if(Reports.TryGetValue(source,out var report)&&report.Uid==uid){
            var unchanged=new HashSet<long>();
            for(int i=0;i<source.Seasons.Length;i++){
                var old=source.Seasons[i];
                var group=next.Seasons[i];
                if(old.Id==group.Id&&old.Title==group.Title&&old.State==group.State&&old.Complete&&
                    old.Count==group.Count&&old.Members.SequenceEqual(group.Members))unchanged.Add(group.Id);
            }
            foreach(var detail in report.Details){
                if(!ReferenceEquals(details.GetValueOrDefault(detail.Aid),detail)||
                    !Seen.TryGetValue(detail,out var proof)||!unchanged.Contains(proof.Collection))continue;
                if(read.CheckedGroup(proof.Collection)&&(!members.TryGetValue(proof.Collection,out var member)||
                    !Sources.TryGetValue(member,out var refreshed)||refreshed.Uid!=uid||!refreshed.Cids.ContainsKey(detail.Aid)))continue;
                verified.Add(detail.Aid,detail);
            }
        }
        Bind(next,uid,verified,members,source,read);
    }
    // The readback contains AIDs, not titles or part CIDs. Keep evidence only
    // for complete, untouched groups on this session's original directory.
    internal static void BindUnchanged(CreatorDirectory source,CreatorDirectory view,long uid){
        if(uid<=0||source.Captured!=view.Captured||source.Seasons.Length!=view.Seasons.Length)return;
        // Receipt views can prepend a new video or replace one in place.
        int offset=view.Videos.Length-source.Videos.Length;
        if(offset<0)return;
        var edited=new HashSet<long>();
        for(int i=0;i<source.Videos.Length;i++){
            var video=source.Videos[i];
            if(!ReferenceEquals(video,view.Videos[i+offset]))edited.Add(video.Aid);
        }
        var unchanged=new HashSet<long>();
        for(int i=0;i<source.Seasons.Length;i++){
            var group=source.Seasons[i];
            if(ReferenceEquals(group,view.Seasons[i])&&group.Complete&&group.Count==group.Members.Length&&
                (edited.Count==0||!group.Members.Any(edited.Contains)))
                unchanged.Add(group.Id);
        }
        if(unchanged.Count==0)return;
        NativeMemberTitles.BindUnchanged(source,view,uid,unchanged);
        if(!Reports.TryGetValue(source,out var report)||report.Uid!=uid)return;
        var details=report.Details.Where(d=>Seen.TryGetValue(d,out var proof)&&unchanged.Contains(proof.Collection)).ToArray();
        if(details.Length>0)Reports.Add(view,new(uid,details.ToDictionary(d=>d.Aid,d=>report.Rows[d.Aid]),details));
    }
    internal static void Bind(CreatorDirectory directory,long uid,Dictionary<long,NativeDetail> details,Dictionary<long,NativeMembers> members,
        CreatorDirectory? previous=null,NativeDirectoryPrefetch? read=null){
        if(uid<=0||members.Count==0)return;
        // Both reports require exactly one archive and one owning group.
        // Share one index instead of allocating a grouping per video per report.
        var videos=new Dictionary<long,DirectoryVideo?>(directory.Videos.Length);
        foreach(var video in directory.Videos)
            if(!videos.TryAdd(video.Aid,video))videos[video.Aid]=null;
        var owned=new HashSet<long>();
        foreach(var group in directory.Seasons)
            foreach(long aid in group.Members)
                if(!owned.Add(aid))videos.Remove(aid);
        NativeMemberTitles.Bind(directory,uid,members,videos,previous,read);
        if(details.Count==0)return;
        var rows=new Dictionary<long,Observation>();
        var related=new List<NativeDetail>();
        foreach(var group in directory.Seasons){
            if(group.State!=0||!group.Complete||group.Count!=group.Members.Length||
                !members.TryGetValue(group.Id,out var raw)||raw.Title!=group.Title||raw.Id!=group.Id||
                raw.Count!=group.Count||raw.Members==null||!raw.Members.SequenceEqual(group.Members))continue;
            Sources.TryGetValue(raw,out var source);
            foreach(long aid in group.Members){
                if(!details.TryGetValue(aid,out var d)||!Seen.TryGetValue(d,out var proof)||proof.Uid!=uid||
                    proof.Collection!=group.Id||d.Aid!=aid||videos.GetValueOrDefault(aid) is not {} v||
                    v.State!=0||v.Title!=d.Title||v.Bvid!=d.Bvid)continue;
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
