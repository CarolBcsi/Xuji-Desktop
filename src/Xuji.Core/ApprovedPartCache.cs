using System.Text.Json;

namespace Xuji.Core;

public sealed partial class Store {
    sealed record PartApproval(long Aid,string Bvid,string Digest,string Cids);
    sealed record SavedGroup(PartRegistration Entry,string Approval,long Created);
    List<SavedGroup> StoredParts(PartLocation loc){
        var list=new List<SavedGroup>();
        if(!MigrationTable("native_part_library"))return list;
        using var q=Cmd("""
            SELECT folder,registration,approved,created FROM native_part_library
            WHERE uid=$0 AND season=$1 AND ep=$2 AND show_id=$3
            """,loc.Uid,loc.Collection,loc.Episode,loc.Show);
        using var r=q.ExecuteReader();
        while(r.Read()){
            var entry=JsonSerializer.Deserialize<PartRegistration>(r.GetString(1),WatchJson);
            if(entry==null||entry.Location!=loc||entry.Folder!=r.GetString(0)||
               Path.GetDirectoryName(entry.Folder)!=loc.Root||!ValidRevisionDigest(entry.Hash))throw new InvalidDataException();
            list.Add(new(entry,r.GetString(2),r.GetInt64(3)));
        }
        return list;
    }
    static EpisodePart[] RegisteredFiles(PartRegistration item){
        var loc=item.Location;
        var name=Path.GetFileName(item.Folder);
        var fields=name.Split('-');
        if(fields.Length!=3||!long.TryParse(fields[0],out var aid)||aid<0||
           Path.GetDirectoryName(item.Folder)!=loc.Root||!PartFolder(item.Folder,loc.Uid,aid,loc.Episode)||
           JsonSerializer.Deserialize<EpisodePart[]>(item.Parts,WatchJson) is not {Length:>0 and <=10000} parts||
           parts.Where((p,i)=>p==null||p.Number!=i+1||p.UploadedCid!=0||!ValidRevisionDigest(p.Sha256)||
             p.Sha256==item.Hash||p.File!=Path.Combine(item.Folder,$"P{i+1:D3}.mp4")).Any()||
           parts.DistinctBy(p=>p.Sha256,StringComparer.OrdinalIgnoreCase).Count()!=parts.Length)throw new InvalidDataException();
        return parts;
    }
    public ReviewCacheSweep SweepApprovedPartCache(long uid,bool apply,CancellationToken ct,int limit=300){
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(uid);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        ct.ThrowIfCancellationRequested();
        if(!OperatingSystem.IsWindows()||!MainLibrary||!MediaLibraryPaths.Enabled||
           !MigrationTable("native_posts")||!MigrationTable("native_reviews")||!MigrationTable("native_part_manifest"))
            return new(0,0,0,0);
        var root=NativeReviewMedia.OutputFolder(uid);
        MediaEngine.RejectLinks(root);
        int files=0,changed=0,migrated=0;
        long bytes=0,changedBytes=0;
        foreach(var post in NativePosts(uid)){
            ct.ThrowIfCancellationRequested();
            if(limit-files-migrated<2)break;
            if(post.Aid<=0||PartMembershipManifest(post) is not {Length:>0})continue;
            try{
                ApprovedParts? group;
                Exec("BEGIN");
                try{group=ApprovedPartEvidence(post,root);}
                finally{Exec("ROLLBACK");}
                if(group==null)continue;
                var parts=JsonSerializer.Deserialize<EpisodePart[]>(group.Manifest,WatchJson)!;
                if(parts.Length>limit-files-migrated)continue;
                var loc=PartDestination(uid,post.Collection,post.Episode);
                var target=Path.Combine(loc.Root,Path.GetFileName(group.Folder));
                var round=group.Review.SeriesRound!;
                var registration=new PartRegistration(loc,target,round.Source,round.SourceHash,
                    JsonSerializer.Serialize(LocatedParts(parts,target)),round.Recipe(round.Level)!);
                var approval=JsonSerializer.Serialize(new PartApproval(post.Aid,post.Bvid,post.Sha256,round.Cids));
                var saved=StoredParts(loc);
                bool archived=saved.Any(s=>s.Entry==registration&&s.Approval==approval);
                var old=saved.Where(s=>s.Approval!=""&&s.Entry.Folder!=target&&
                    File.Exists(Path.Combine(s.Entry.Folder,"P001.mp4"))).ToArray();
                bool temporary=group.Folder!=target&&Directory.Exists(group.Folder);
                if(archived&&!temporary&&old.Length==0)continue;
                bool move=temporary&&!Directory.Exists(target);
                if(!move&&!Directory.Exists(target))continue;
                var current=move?parts:RegisteredFiles(registration);
                using var locked=PinPartGroup(current,false);
                using var source=File.OpenRead(round.Source);
                if(!ReviewCacheHandleMatches(source.SafeFileHandle,round.Source)||source.Length<=0)continue;
                if(apply&&(!locked.HashesMatch(current,ct)||!ReviewCacheDigest(source,ct).Equals(round.SourceHash,StringComparison.OrdinalIgnoreCase))){
                    changed+=parts.Length;changedBytes+=locked.Bytes;continue;
                }
                bool Allowed()=>NativeReviewMedia.OutputFolder(uid)==root&&ApprovedPartEvidence(post,root)==group&&
                    !Path.Exists(Path.Combine(root,$"{post.Aid}.lock"))&&PartDestination(uid,post.Collection,post.Episode)==loc&&
                    ReviewCacheHandleMatches(source.SafeFileHandle,round.Source);
                if(move){
                    // A same-volume archive is a rename, never a space saving.
                    if(apply)ArchivePartGroup(group,registration,approval,locked,Allowed,ct);
                    migrated+=parts.Length;
                    continue;
                }
                if(apply&&!archived)Atomic(()=>{
                    if(!Allowed()||!locked.Valid(current))throw new InvalidDataException();
                    RecordPartGroup(registration,approval);
                    return true;
                });
                void Retire(EpisodePart[] previous,Func<bool> authorized,long created){
                    if(previous.Length>limit-files-migrated||!authorized())return;
                    using var prior=PinPartGroup(previous,true,created);
                    if(apply&&!prior.HashesMatch(previous,ct)){
                        changed+=previous.Length;changedBytes+=prior.Bytes;return;
                    }
                    if(apply)prior.Release(this,()=>Allowed()&&locked.Valid(current)&&authorized()&&
                        StoredParts(loc).Any(s=>s.Entry==registration&&s.Approval==approval)&&prior.Valid(previous,created),ct);
                    files+=previous.Length;bytes+=prior.Bytes;
                }
                if(temporary)Retire(parts,()=>true,post.Updated.UtcTicks);
                foreach(var prior in old)
                    Retire(RegisteredFiles(prior.Entry),()=>ReplacedParts(group,prior),prior.Created);
            }catch(Exception e)when(e is InvalidDataException or IOException or UnauthorizedAccessException or
                JsonException or ArgumentException or FormatException or InvalidOperationException or OverflowException){
                // Missing, modified, shared or busy groups stay intact.
            }
        }
        return new(files,bytes,changed,changedBytes){Archived=migrated};
    }
}
