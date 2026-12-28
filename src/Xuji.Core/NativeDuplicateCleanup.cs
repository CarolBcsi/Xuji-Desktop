namespace Xuji.Core;

public sealed partial class Store {
    sealed record CacheFile(string File,long Aid,string Action,string Digest,long Length,DateTime Modified);
    // The automatic renderer has a separate file name on every invocation.
    // A collision in the index is only a reason to compare the actual bytes.
    CacheFile? IndexedRender(string folder,string file){
        if(Path.GetDirectoryName(file)!=folder||!AutomaticReviewFile(file,out var aid,out var action))return null;
        MediaEngine.RejectLinks(file);
        var info=new FileInfo(file);
        if(!info.Exists||info.Length<=0)return null;
        using var command=Cmd("SELECT digest,seconds FROM video_cover_boundaries WHERE output=$0",file);
        using var row=command.ExecuteReader();
        if(!row.Read()||!ValidRevisionDigest(row.GetString(0))||!double.IsFinite(row.GetDouble(1))||row.GetDouble(1)<=0)return null;
        var proof=new CacheFile(file,aid,action,row.GetString(0),info.Length,info.LastWriteTimeUtc);
        return row.Read()?null:proof;
    }

    // Do not depend on the original still being downloadable. The verified
    // surviving copy is pinned through the disposition of every redundant one.
    public ReviewCacheSweep SweepDuplicateCache(long uid,bool apply,CancellationToken ct,int limit=12,IProgress<string>? progress=null){
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(uid);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        ct.ThrowIfCancellationRequested();
        if(!OperatingSystem.IsWindows()||!MainLibrary||!MediaLibraryPaths.Enabled||
           !MigrationTable("video_cover_boundaries")||!MigrationTable("native_reviews"))return new(0,0,0,0);
        var folder=NativeReviewMedia.OutputFolder(uid);
        MediaEngine.RejectLinks(folder);
        if(!Directory.Exists(folder))return new(0,0,0,0);
        var index=ReviewCacheEvidence(uid);
        if(!index.Ready)return new(0,0,0,0);
        var ids=NativeReviews(uid).Select(r=>r.Aid).ToHashSet();
        var files=new List<CacheFile>();
        foreach(string file in ManagedRenderFiles(uid)){
            ct.ThrowIfCancellationRequested();
            try{if(IndexedRender(Path.GetDirectoryName(file)!,file) is {} proof&&ids.Contains(proof.Aid))files.Add(proof);}
            catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or InvalidDataException){}
        }
        int count=0;
        long bytes=0;
        bool Protected(ReviewCacheIndex evidence,string path)=>!evidence.Ready||evidence.Keep.Contains(path)||
            evidence.Completed.ContainsKey(path)||IsReviewTail(path);
        foreach(var group in files.GroupBy(x=>(x.Aid,x.Action,x.Digest,x.Length)).Where(g=>g.Count()>1)){
            if(count>=limit)break;
            ct.ThrowIfCancellationRequested();
            var gate=Path.Combine(folder,$"{group.Key.Aid}.lock");
            try{
                MediaEngine.RejectLinks(gate);
                if(File.Exists(gate))continue;
                // Prefer the current queue's copy. A proved approved output is
                // handled separately and may be the last file to retire.
                var list=group.OrderByDescending(x=>Protected(index,x.File)).ThenByDescending(x=>x.Modified).ToArray();
                var survivor=list[0];
                var redundant=list.Skip(1).Where(x=>!Protected(index,x.File)&&!CacheTokenUsed(uid,x.File)).ToArray();
                if(redundant.Length==0)continue;
                using var guard=apply?new FileStream(gate,FileMode.CreateNew,FileAccess.Write,FileShare.None,1,FileOptions.DeleteOnClose):null;
                using var pin=OpenReviewCacheFile(survivor.File,0x80000000,1,IntPtr.Zero,3,0x00200000,IntPtr.Zero);
                if(pin.IsInvalid||!ReviewCacheHandleMatches(pin,survivor.File))continue;
                using var retained=new FileStream(pin,FileAccess.Read);
                if(retained.Length!=survivor.Length||apply&&ReviewCacheDigest(retained,ct)!=survivor.Digest)continue;
                foreach(var extra in redundant){
                    if(count>=limit)break;
                    ct.ThrowIfCancellationRequested();
                    using var handle=OpenReviewCacheFile(extra.File,0x80010000,0,IntPtr.Zero,3,0x00200000,IntPtr.Zero);
                    if(handle.IsInvalid||!ReviewCacheHandleMatches(handle,extra.File))continue;
                    using var copy=new FileStream(handle,FileAccess.Read);
                    if(copy.Length!=retained.Length)continue;
                    if(apply){
                        progress?.Report($"核对重复出片 · 本轮已回收 {count} 份");
                        if(ReviewCacheDigest(copy,ct)!=survivor.Digest)continue;
                        if(!Atomic(()=>{
                            ct.ThrowIfCancellationRequested();
                            if(!MainLibrary||NativeReviewMedia.OutputFolder(uid)!=folder||CacheTokenUsed(uid,extra.File)||
                               !NativeReviews(uid).Any(r=>r.Aid==extra.Aid)||Protected(ReviewCacheEvidence(uid),extra.File)||
                               !ReviewCacheHandleMatches(pin,survivor.File)||!ReviewCacheHandleMatches(handle,extra.File)||
                               !RevisionFolders(uid).Contains(Path.GetDirectoryName(extra.File))||
                               !RevisionFolders(uid).Contains(Path.GetDirectoryName(survivor.File))||
                               IndexedRender(Path.GetDirectoryName(extra.File)!,extra.File)!=extra||IndexedRender(Path.GetDirectoryName(survivor.File)!,survivor.File)!=survivor)return false;
                            ct.ThrowIfCancellationRequested();
                            return DisposeReviewCacheFile(handle,4,[1,0,0,0],4);
                        }))continue;
                    }
                    count++;bytes+=extra.Length;
                }
            }catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or InvalidDataException){}
        }
        return new(count,bytes,0,0);
    }
    internal void NoteCacheSweep(string summary)=>Event("CACHE_SWEEP",summary);
}
