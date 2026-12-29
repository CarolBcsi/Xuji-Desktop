using System.Runtime.CompilerServices;

namespace Xuji.Core;

// Read-only, bound to the exact directory returned after account verification.
// A copied snapshot, a changed member or an old report has no title evidence.
internal static class NativeMemberTitles {
    internal sealed record Label(string Display,string? ArchiveTitle,string? ArchiveBvid,string? MemberBvid,long Section,long Id,long Cid);
    sealed record Source(long Uid,Dictionary<long,Label> Labels);
    sealed record Entry(DirectorySeason Group,DirectoryVideo Video,Label Label);
    sealed record Report(long Uid,Dictionary<long,Entry> Entries);
    static readonly ConditionalWeakTable<NativeMembers,Source> Sources=new();
    static readonly ConditionalWeakTable<CreatorDirectory,Report> Reports=new();
    internal static void Remember(NativeMembers members,long uid,Dictionary<long,Label> labels)=>
        Sources.Add(members,new(uid,labels));
    internal static NativeMembers CopyForPrefetch(NativeMembers members){
        var copy=members with{Members=[..members.Members!]};
        if(Sources.TryGetValue(members,out var source))Sources.Add(copy,source);
        ExistingPartOutline.CopyMemberEvidence(members,copy);
        return copy;
    }
    internal static void BindUnchanged(CreatorDirectory source,CreatorDirectory view,long uid,IReadOnlySet<long> unchanged){
        if(!Reports.TryGetValue(source,out var report)||report.Uid!=uid)return;
        var entries=report.Entries.Where(p=>unchanged.Contains(p.Value.Group.Id)).ToDictionary(p=>p.Key,p=>p.Value);
        if(entries.Count>0)Reports.Add(view,new(uid,entries));
    }
    internal static bool Matches(NativeMembers group,long uid,DirectoryVideo video,string expected,long id,long cid)=>
        Sources.TryGetValue(group,out var source)&&source.Uid==uid&&source.Labels.TryGetValue(video.Aid,out var label)&&
        label.Id==id&&label.Cid==cid&&label.Display==expected&&(label.ArchiveTitle==null||label.ArchiveTitle==video.Title)&&
        (label.ArchiveBvid==null||label.ArchiveBvid==video.Bvid)&&(label.MemberBvid==null||label.MemberBvid==video.Bvid);
    internal static Label? MemberLabel(NativeMembers group,long uid,long aid)=>
        Sources.TryGetValue(group,out var source)&&source.Uid==uid?source.Labels.GetValueOrDefault(aid):null;
    internal static void Bind(CreatorDirectory directory,long uid,Dictionary<long,NativeMembers> members,
        Dictionary<long,DirectoryVideo?> videos,CreatorDirectory? previous,NativeDirectoryPrefetch? read){
        if(uid<=0)return;
        var entries=new Dictionary<long,Entry>();
        Report? prior=null;
        if(previous!=null&&Reports.TryGetValue(previous,out var stored)&&stored.Uid==uid)prior=stored;
        foreach(var group in directory.Seasons){
            if(!group.Complete||group.Count!=group.Members.Length||
               !members.TryGetValue(group.Id,out var raw)||raw.Id!=group.Id||raw.Title!=group.Title||
               raw.Count!=group.Count||raw.Members==null||!raw.Members.SequenceEqual(group.Members)||
               !Sources.TryGetValue(raw,out var source)||source.Uid!=uid)continue;
            foreach(var aid in group.Members){
                if(videos.GetValueOrDefault(aid) is not {} video||!source.Labels.TryGetValue(aid,out var label))continue;
                if(read!=null&&!read.CheckedGroup(group.Id)&&(prior==null||!prior.Entries.TryGetValue(aid,out var old)||
                    !ReferenceEquals(label,old.Label)||old.Group.Id!=group.Id||old.Group.Title!=group.Title||
                    old.Video.Bvid!=video.Bvid||old.Video.Title!=video.Title))continue;
                if(label.ArchiveBvid!=null&&label.ArchiveBvid!=video.Bvid||
                   label.MemberBvid!=null&&label.MemberBvid!=video.Bvid||
                   label.ArchiveTitle!=null&&label.ArchiveTitle!=video.Title)continue;
                entries.Add(aid,new(group,video,label));
            }
        }
        if(entries.Count>0)Reports.Add(directory,new(uid,entries));
    }
    internal static bool BoundToDifferentAccount(CreatorDirectory directory,long uid)=>
        Reports.TryGetValue(directory,out var report)&&report.Uid!=uid;
    internal static Label? Evidence(CreatorDirectory directory,DirectorySeason group,DirectoryVideo? video,long? uid)=>
        video!=null&&Reports.TryGetValue(directory,out var report)&&(uid==null||report.Uid==uid)&&
        report.Entries.TryGetValue(video.Aid,out var entry)&&ReferenceEquals(entry.Group,group)&&
        ReferenceEquals(entry.Video,video)?entry.Label:null;
    internal static string? Read(CreatorDirectory directory,DirectorySeason group,DirectoryVideo? video,long? uid=null)=>
        Evidence(directory,group,video,uid)?.Display;
}
