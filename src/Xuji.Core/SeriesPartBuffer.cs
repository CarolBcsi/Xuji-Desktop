using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Xuji.Core;

// The request is local work only. The live queue row and the active policy
// must both be obtained again before reserving a submission.
internal sealed record SeriesPartRequest(long Uid,long Collection,Guid Token,EpisodeSplit Recipe,CreatorQueueItem Item){
    internal static SeriesPartRequest? For(Store db,long uid,CreatorQueueItem item){
        if(uid<=0||item.Fresh is not {} proof||proof.Local?.HeldSplit!=null||item.Revision!=null||
            item.BatchGate!=null||item.Parts!=null||item.PartOrigins!=null||item.HistoricalCandidate!=null||
            !long.TryParse(item.Collection,out long collection)||collection<=0||db.AlreadyPublic(uid,item)||
            db.EffectiveEpisodeSplit(uid,proof.ShowId,proof.Subject,proof.Season,collection,item.Episode) is not {} setting)return null;
        if(setting.Token==Guid.Empty||!proof.Matches(item)||db.SeriesSplitFor(uid,item) is not {} recipe)
            throw new InvalidDataException("整部名单或新集原片凭据已变化。");
        return new(uid,collection,setting.Token,recipe,item);
    }
    // Index, queue position and collection inventory change on each re-rank.
    internal bool Same(SeriesPartRequest other)=>Uid==other.Uid&&Collection==other.Collection&&Token==other.Token&&
        Recipe==other.Recipe&&Item.Episode==other.Item.Episode&&Item.Title==other.Item.Title&&Item.File==other.Item.File&&
        Item.Fresh is {} a&&other.Item.Fresh is {} b&&a with{Item=b.Item}==b;
    internal bool Allowed(Store db,NativeAutoSlot permit){
        var proof=Item.Fresh!;
        return permit.Continuous&&permit.Includes(Item)&&permit.SameWorkflow(db,Uid,DateTimeOffset.UtcNow)&&
            !permit.IsClaiming(Collection,Item.Episode)&&!db.HasSeriesStop(Uid,Collection)&&
            !db.IsReviewBlocked(proof.ShowId,proof.Season,Item.Episode)&&
            !db.ManualUploadQueue(Uid).Any(x=>x.Collection==Item.Collection&&x.Episode==Item.Episode&&x.Removed)&&
            !db.PendingHistoricalEdits(Uid).Any(x=>x.Target.Collection==Collection&&x.Target.Episode==Item.Episode)&&
            !db.PendingHistoricalReposts(Uid).Any(x=>x.Target.Collection==Collection&&x.Target.Episode==Item.Episode)&&
            !db.NativePosts(Uid).Any(p=>p.Collection==Collection&&p.Episode==Item.Episode||p.Title==Item.Title||p.Sha256==proof.Digest)&&
            !db.PartCoverage(Uid).Contains((Collection,Item.Episode))&&For(db,Uid,Item) is {} current&&Same(current);
    }
}

// One verified, unclaimed episode per live grant. No JSON or prior session
// can manufacture a prepared batch, and no upload CIDs are stored here.
internal sealed class SeriesPartBuffer:IDisposable {
    readonly object gate=new();
    readonly HashSet<(long Collection,int Episode,string Origin)> yielded=[];
    PreparedSeriesParts? ready;
    bool closed;
    internal bool Empty{get{lock(gate)return !closed&&ready==null;}}
    internal bool Has(SeriesPartRequest request){
        lock(gate)return ready!=null&&ready.Request.Same(request);
    }
    internal EpisodePart[]? BorrowedParts(SeriesPartRequest request){
        lock(gate)return ready is {Borrowed:true,Complete:true}&&ready.Request.Same(request)?ready.Parts:null;
    }
    internal bool Offer(PreparedSeriesParts batch){
        lock(gate){
            if(closed||ready!=null||!batch.AvailableFor(this))return false;
            ready=batch;
            return true;
        }
    }
    internal PreparedSeriesParts? Take(SeriesPartRequest request){
        lock(gate){
            if(ready==null||!ready.Request.Same(request))return null;
            var result=ready;
            ready=null;
            return result;
        }
    }
    internal bool YieldToEarlierResume(SeriesPartRequest later,SeriesPartRequest earlier,string origin){
        PreparedSeriesParts old;
        lock(gate){
            if(closed||ready==null||!ready.Request.Same(later)||ready.Borrowed||later.Uid!=earlier.Uid||
               later.Collection==earlier.Collection&&later.Item.Episode==earlier.Item.Episode||
               !yielded.Add((earlier.Collection,earlier.Item.Episode,origin)))return false;
            old=ready;
            ready=null;
        }
        old.Dispose();
        return true;
    }
    internal void Retain(IEnumerable<SeriesPartRequest> current){
        PreparedSeriesParts? old;
        lock(gate){
            old=ready;
            if(old==null||current.Any(old.Request.Same))return;
            ready=null;
        }
        old.Dispose();
    }
    public void Dispose(){
        lock(gate)closed=true;
        Retain([]);
    }
}

internal sealed partial class PreparedSeriesParts(SeriesPartRequest request,SeriesPartBuffer owner):IDisposable {
    internal SeriesPartRequest Request{get;}=request;
    readonly List<FileStream> pins=[];
    EpisodePart[] parts=[];
    string source="",sourceDigest="",directory="",encoder="";
    Dictionary<string,string> tails=[];
    string? version;
    RenderPreferences? settings;
    bool handedOff,borrowed;
    internal bool Borrowed=>borrowed;
    internal bool Complete=>parts.Length>0&&pins.Count==parts.Length;
    internal bool AvailableFor(SeriesPartBuffer buffer)=>ReferenceEquals(buffer,owner)&&!handedOff&&Complete;
    internal EpisodePart[] Parts=>Complete?[..parts]:throw new InvalidOperationException("预制分 P 不完整。");
    internal void HandOff()=>handedOff=true;

    internal static bool Fits(long sourceBytes,long endings,long available)=>
        sourceBytes>0&&endings>=0&&available>RunTailBuffer.Reserve&&
        (decimal)sourceBytes*2+endings*2m<=available-RunTailBuffer.Reserve;
    static long Free(string path)=>new DriveInfo(Path.GetPathRoot(path)!).AvailableFreeSpace;
    internal void CheckSpace(string path,long bytes,IEnumerable<string?> endings){
        long extra=endings.Sum(file=>file==null?0L:new FileInfo(file).Length);
        if(!Fits(bytes,extra,Free(path)))throw new IOException("输出盘空间不足，暂缓整集分 P 预制。");
    }
    internal void CheckReserve(string path){
        if(Free(path)<RunTailBuffer.Reserve)throw new IOException("输出盘空间不足，暂停分 P 预制。");
    }
    // Called inside NativePartRender, while all verified files remain pinned.
    internal void Capture(string folder,EpisodePart[] output,string raw,string digest,Dictionary<string,string> endings,
        string? tailVersion,string tool,RenderPreferences preferences,bool reuse=false){
        if(!reuse)CheckReserve(folder);
        const string prefix="0-分P-";
        string name=Path.GetFileName(folder);
        if(parts.Length!=0||!name.StartsWith(prefix,StringComparison.Ordinal)||!Guid.TryParseExact(name[prefix.Length..],"N",out _)||
           !Store.PartFolder(folder,Request.Uid,0,Request.Item.Episode)||
           output.Length==0||output.Where((p,i)=>p.File!=Path.Combine(folder,$"P{i+1:D3}.mp4")||
           p.UploadedCid!=0||p.EncodedSeconds<=0).Any())
            throw new InvalidDataException("预制分 P 目录或分段异常。");
        try{
            foreach(var p in output){
                var pin=File.OpenRead(p.File);
                pins.Add(pin);
                if(!Store.PartIsLocal(pin))throw new InvalidDataException("预制分 P 并非独立的本机文件。");
            }
            directory=folder;source=raw;sourceDigest=digest;tails=endings;
            version=tailVersion;encoder=tool;settings=preferences;
            borrowed=reuse;
            parts=[..output];
        }catch{
            foreach(var pin in pins)pin.Dispose();
            pins.Clear();
            throw;
        }
    }
    internal bool Current(Store db)=>Complete&&
        (Path.GetDirectoryName(directory)==db.PartDestination(Request.Uid,Request.Collection,Request.Item.Episode).Root||
         borrowed&&Path.GetDirectoryName(directory)==NativeReviewMedia.OutputFolder(Request.Uid))&&
        db.ConfiguredEncoder()==encoder&&LocalEpisodeRender.ForAutomatic(db.GetRenderPreferences())==settings&&
        (version==null||AutoTailSettings.Read().Version==version);
    internal async Task<bool> VerifyAsync(Store db,SeriesPartRequest live,CancellationToken ct){
        if(!Request.Same(live)||!Current(db)||!live.Item.Fresh!.Verify(ct))return false;
        if(live.Item.Fresh.Local is {} local){
            if(local.Raw.Path!=source||LocalEpisodeRender.Read(local,out _)?.SourceHash!=sourceDigest)return false;
        }else{
            var p=live.Item.Fresh;
            using var raw=await db.VerifyDeskClip(p.ShowId,p.Season,live.Item.Episode,p.Intake,false,ct).ConfigureAwait(false);
            if(raw.File!=source||raw.Sha256!=sourceDigest)return false;
        }
        foreach(var (file,hash) in tails){
            using var tail=File.OpenRead(NativeReviewMedia.SourceFile(file));
            if(await Store.RevisionSourceDigestAsync(tail,ct).ConfigureAwait(false)!=hash)return false;
        }
        return Current(db);
    }
    // Unclaimed files belong to this render alone. Compare the exact NTFS
    // file ID across the reopen, then delete by handle, never a path glob.
    [DllImport("kernel32.dll",EntryPoint="CreateFileW",CharSet=CharSet.Unicode)]
    static extern SafeFileHandle OpenPart(string path,uint access,uint share,IntPtr security,uint mode,uint flags,IntPtr template);
    [DllImport("kernel32.dll")]
    static extern bool GetFileInformationByHandle(SafeFileHandle handle,[Out] uint[] data);
    [DllImport("kernel32.dll")]
    static extern bool SetFileInformationByHandle(SafeFileHandle handle,int kind,byte[] data,int size);
    static void RemoveOwned(FileStream pin){
        using(pin){
            if(!OperatingSystem.IsWindows())return;
            var before=new uint[13];
            string path=pin.Name;
            if(!GetFileInformationByHandle(pin.SafeFileHandle,before)||before[10]!=1)return;
            pin.Dispose();
            MediaEngine.RejectLinks(path);
            using var handle=OpenPart(path,0x10080,0,IntPtr.Zero,3,0x00200000,IntPtr.Zero);
            var after=new uint[13];
            if(handle.IsInvalid||!GetFileInformationByHandle(handle,after)||(after[0]&0x410)!=0||
               !before.AsSpan(5).SequenceEqual(after.AsSpan(5)))return;
            SetFileInformationByHandle(handle,4,[1,0,0,0],4);
        }
    }
    public void Dispose(){
        if(pins.Count==0)return;
        foreach(var pin in pins)try{
            if(handedOff||borrowed)pin.Dispose();else RemoveOwned(pin);
        }catch(Exception ex)when(CreatorFreshProof.Rejected(ex)){pin.Dispose();}
        pins.Clear();
        if(!handedOff&&!borrowed)try{MediaEngine.RejectLinks(directory);Directory.Delete(directory,false);}
        catch(Exception ex)when(CreatorFreshProof.Rejected(ex)){}
    }
}
