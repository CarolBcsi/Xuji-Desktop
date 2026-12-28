using System.Text.Json;

namespace Xuji.Core;

public sealed partial class Store {
    sealed class LockedGroup:IDisposable {
        internal readonly List<FileStream> Pins=[];
        internal long Bytes=>Pins.Sum(p=>p.Length);
        internal bool HashesMatch(EpisodePart[] parts,CancellationToken ct)=>
            Pins.Count==parts.Length&&Pins.Zip(parts).All(pair=>
                ReviewCacheDigest(pair.First,ct).Equals(pair.Second.Sha256,StringComparison.OrdinalIgnoreCase));
        internal bool Valid(EpisodePart[] parts,long created=long.MaxValue){
            var folder=Path.GetDirectoryName(parts[0].File)!;
            MediaEngine.RejectLinks(folder);
            string token=Path.GetFileName(folder).Split('-')[^1];
            var config=AutoTailSettings.Read();
            return Pins.Count==parts.Length&&!config.Quick.Concat(config.First).Concat(config.Second)
                .Any(x=>x.Contains(token,StringComparison.OrdinalIgnoreCase))&&
                parts.Select(p=>p.File).ToHashSet(StringComparer.Ordinal).SetEquals(Directory.EnumerateFileSystemEntries(folder))&&
                Pins.Zip(parts).All(pair=>ReviewCacheHandleMatches(pair.First.SafeFileHandle,pair.Second.File)&&
                   pair.First.Length>0&&File.GetCreationTimeUtc(pair.First.SafeFileHandle).Ticks<=created&&
                   File.GetLastWriteTimeUtc(pair.First.SafeFileHandle).Ticks<=created);
        }
        internal void Release(Store store,Func<bool> current,CancellationToken ct){
            int marked=0;
            try{
                store.Atomic(()=>{
                    ct.ThrowIfCancellationRequested();
                    if(!current())throw new InvalidDataException();
                    ct.ThrowIfCancellationRequested();
                    foreach(var pin in Pins){
                        if(!DisposeReviewCacheFile(pin.SafeFileHandle,4,[1,0,0,0],4))throw new IOException();
                        marked++;
                    }
                    return true;
                });
            }catch{
                for(int i=0;i<marked;i++)
                    if(!DisposeReviewCacheFile(Pins[i].SafeFileHandle,4,[0,0,0,0],4))
                        System.Diagnostics.Trace.TraceWarning("分 P 缓存释放标记撤回失败，需核对本地文件。");
                throw;
            }
        }
        public void Dispose(){foreach(var pin in Pins)pin.Dispose();Pins.Clear();}
    }
    static LockedGroup PinPartGroup(EpisodePart[] parts,bool retiring,long created=long.MaxValue){
        var group=new LockedGroup();
        try{
            foreach(var part in parts){
                MediaEngine.RejectLinks(part.File);
                var handle=OpenReviewCacheFile(part.File,retiring?0x80010000u:0x80000000u,0,IntPtr.Zero,3,0x00200000,IntPtr.Zero);
                if(handle.IsInvalid){handle.Dispose();throw new IOException();}
                try{group.Pins.Add(new FileStream(handle,FileAccess.Read));}
                catch{handle.Dispose();throw;}
            }
            if(!group.Valid(parts,created))throw new InvalidDataException();
            return group;
        }catch{group.Dispose();throw;}
    }

    void ArchivePartGroup(ApprovedParts item,PartRegistration dest,string approval,LockedGroup locked,
        Func<bool> allowed,CancellationToken ct){
        static uint[] Identity(FileStream file){
            var info=new uint[13];
            if(!MirrorFileInfo(file.SafeFileHandle,info)||info[10]!=1)throw new InvalidDataException();
            return info[5..];
        }
        var files=RegisteredFiles(dest);
        if(files.Any(p=>p.File.Length>248))throw new InvalidDataException();
        var ids=locked.Pins.Select(Identity).ToArray();
        MediaLibraryPaths.PrepareFolder(dest.Location.Root);
        Atomic(()=>{
            ct.ThrowIfCancellationRequested();
            if(!allowed()||!locked.Valid(JsonSerializer.Deserialize<EpisodePart[]>(item.Manifest)!)||
               Path.Exists(dest.Folder))throw new InvalidDataException();
            MediaEngine.RejectLinks(dest.Folder);
            locked.Dispose();
            Directory.Move(item.Folder,dest.Folder);
            // A crash here leaves a complete formal group. A later scan can
            // verify it against the original manifest and finish registration.
            using var archived=PinPartGroup(files,false);
            if(!ids.Zip(archived.Pins).All(p=>p.First.SequenceEqual(Identity(p.Second))))throw new InvalidDataException();
            RecordPartGroup(dest,approval);
            Event("NATIVE_PART_ARCHIVE",$"{dest.Location.Show} 第 {dest.Location.Episode} 集 · 完整归档 {files.Length} P，未计为释放空间。");
            return true;
        });
    }

    // Only remove an earlier formal group after the same AID's replacement
    // CIDs are confirmed, approved, verified and pinned in the formal folder.
    bool ReplacedParts(ApprovedParts current,SavedGroup old){
        var post=current.Post;
        var entry=old.Entry;
        if(JsonSerializer.Deserialize<PartApproval>(old.Approval,WatchJson) is not {} prior||
           prior.Aid!=post.Aid||prior.Bvid!=post.Bvid||prior.Digest==post.Sha256||
           !ValidRevisionDigest(prior.Digest)||entry.Hash!=current.Review.SeriesRound!.SourceHash||
           entry.Source!=current.Review.SeriesRound.Source||!StoredParts(entry.Location).Contains(old))return false;
        int invalid=0;
        var history=EditProofs(post.Uid,post.Aid,post.Collection,DateTimeOffset.UtcNow,ref invalid);
        var last=history.FirstOrDefault();
        if(invalid!=0||last?.Prior!=prior.Digest||last.Receipt.BeforePartCids!=prior.Cids||
           last.Receipt.PartCids!=current.Review.SeriesRound.Cids)return false;
        var earlier=post with{Sha256=prior.Digest};
        if(SeriesManifest(earlier) is not {} proof||SeriesCids(proof)!=prior.Cids||
           !LocatedParts(proof,entry.Folder).SequenceEqual(RegisteredFiles(entry)))return false;
        var oldToken=Path.GetFileName(entry.Folder).Split('-')[^1];
        return !NeedsPartCache(current with{Post=earlier,Token=oldToken});
    }
}
