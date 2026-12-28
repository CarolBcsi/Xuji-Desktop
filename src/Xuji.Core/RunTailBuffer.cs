using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Xuji.Core;

// A run owns only private, verified NVENC intermediates. The retained files are
// immutable, DeleteOnClose handles; a short-lived NTFS name gives FFmpeg a
// seekable input without duplicating the bytes or buffering a movie in memory.
internal sealed class RunTailBuffer : IDisposable {
    internal const long Limit=3L*1024*1024*1024;
    internal const long Reserve=8L*1024*1024*1024;
    const int Slots=3;
    readonly object sync=new();
    bool closed;
    readonly Dictionary<Key,Turn> turns=new();
    readonly LinkedList<Entry> recent=new();
    (string Path,Stamp Stamp,string Hash)? lastEncoder;

    internal sealed record Key(string Digest,string Encoder,string EncoderHash,
        int Width,int Height,string VideoCodec,string PixelFormat,string FrameRate,int TimeScale,
        string AudioCodec,string AudioRate,int Channels,string Layout,string Profile,RenderSpeed Speed,int Cq);
    sealed record Entry(Key Key,FileStream Pin);
    internal sealed class Turn {
        public int Count;
        public readonly SemaphoreSlim Ready=new(1,1);
    }

    [DllImport("kernel32.dll",ExactSpelling=true)]
    static extern bool GetFileInformationByHandle(SafeFileHandle file,[Out] uint[] info);
    [DllImport("kernel32.dll",ExactSpelling=true)]
    static extern bool GetFileInformationByHandleEx(SafeFileHandle file,int kind,[Out] byte[] info,uint bytes);
    [DllImport("kernel32.dll",ExactSpelling=true,CharSet=CharSet.Unicode)]
    static extern bool CreateHardLinkW(string path,string existing,IntPtr attributes);
    readonly record struct Identity(uint Volume,uint High,uint Low);
    readonly record struct Stamp(Identity File,long Size,long Change,long Write);
    static Identity Identify(FileStream file,int links){
        var info=new uint[13];
        if(!GetFileInformationByHandle(file.SafeFileHandle,info)||(info[0]&0xe10)!=0||
           links!=0&&info[10]!=links||info[11]==0&&info[12]==0)
            throw new IOException("片尾文件身份或链接关系有变化。");
        return new(info[7],info[11],info[12]);
    }
    // A replacement or a write with a restored mtime still changes the file
    // ID or NTFS ChangeTime. Never rely on a filename and a timestamp alone.
    static Stamp? Version(FileStream file){
        var data=new byte[40];
        if(!GetFileInformationByHandleEx(file.SafeFileHandle,0,data,40)||BitConverter.ToInt64(data,24)<=0)return null;
        return new(Identify(file,0),file.Length,BitConverter.ToInt64(data,24),BitConverter.ToInt64(data,16));
    }
    async Task<string> EncoderHash(FileStream file,CancellationToken ct){
        var stamp=Version(file);
        lock(sync)if(stamp!=null&&lastEncoder is {} known&&known.Path==file.Name&&known.Stamp==stamp)return known.Hash;
        var hash=Convert.ToHexString(await SHA256.HashDataAsync(file,ct).ConfigureAwait(false));
        if(stamp.HasValue)lock(sync)if(!closed)lastEncoder=(file.Name,stamp.Value,hash);
        return hash;
    }
    static bool Optional(Exception ex)=>ex is IOException or UnauthorizedAccessException or NotSupportedException;
    internal static bool Fits(long bytes,long free)=>bytes>0&&bytes<=Limit&&free>=Reserve;
    static bool Available(string root,long bytes){
        if(!OperatingSystem.IsWindows()||!Path.IsPathFullyQualified(root)||root.StartsWith(@"\\")||
           Path.GetPathRoot(root)!.Equals(Path.GetPathRoot(Environment.SystemDirectory),StringComparison.OrdinalIgnoreCase))return false;
        MediaEngine.RejectLinks(root);
        if(!Directory.Exists(root))return false;
        var disk=new DriveInfo(Path.GetPathRoot(root)!);
        return disk.DriveType==DriveType.Fixed&&disk.DriveFormat=="NTFS"&&Fits(bytes,disk.AvailableFreeSpace);
    }

    // Serialize only identical recipes. Different shows/tails do not hold a
    // global lock during encode, validation or waiting on another task.
    internal async Task<Lease?> AcquireAsync(string digest,string encoder,MediaInfo left,RenderSpeed speed,
        int cq,string root,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        lock(sync)if(closed)return null;
        FileStream? pin=null;
        try{
            if(digest.Length!=64||!digest.All(char.IsAsciiHexDigit)||!Available(root,1))return null;
            MediaEngine.RejectLinks(encoder);
            pin=File.OpenRead(encoder);
            var hash=await EncoderHash(pin,ct).ConfigureAwait(false);
            var key=new Key(digest,pin.Name,hash,left.Width,left.Height,left.VideoCodec,left.PixelFormat,
                left.NominalFrameRate,left.TimeScale,left.AudioCodec,left.AudioRate,left.Channels,
                left.AudioLayout,left.AudioProfile,speed,cq);
            Turn turn;
            lock(sync){
                if(closed)return null;
                if(!turns.TryGetValue(key,out turn!))turns[key]=turn=new();
                turn.Count++;
            }
            bool acquired=false,claimed=false;
            try{
                await turn.Ready.WaitAsync(ct).ConfigureAwait(false);
                acquired=true;
                ct.ThrowIfCancellationRequested();
                lock(sync)if(closed)return null;
                var lease=new Lease(this,turn,key,pin,root);
                claimed=true;
                pin=null;
                return lease;
            }finally{if(!claimed)Release(key,turn,acquired);}
        }catch(Exception e)when(Optional(e)){ct.ThrowIfCancellationRequested();return null;}
        finally{pin?.Dispose();}
    }
    void Release(Key key,Turn turn,bool acquired){
        lock(sync){
            if(acquired)turn.Ready.Release();
            if(--turn.Count==0){turns.Remove(key);turn.Ready.Dispose();}
        }
    }
    void Evict(Entry entry){
        recent.Remove(entry);
        try{entry.Pin.Dispose();}catch(IOException){}
    }
    public void Dispose(){
        lock(sync){
            closed=true;
            while(recent.Last!=null)Evict(recent.Last.Value);
            lastEncoder=null;
        }
    }
    static void RemovePrivate(string path){
        try{MediaEngine.RejectLinks(path);File.Delete(path);}
        catch(Exception e)when(Optional(e)){System.Diagnostics.Trace.TraceWarning("本轮片尾的临时文件仍被占用。");}
    }
    internal sealed class Lease(RunTailBuffer owner,Turn turn,Key key,FileStream encoder,string root) : IDisposable {
        bool disposed;
        FileStream? held;
        Identity identity;
        string? alias;
        internal Key Recipe=>key;
        internal bool TryReuse(string path){
            lock(owner.sync){
                if(disposed||held!=null||owner.closed)return false;
                var entry=owner.recent.FirstOrDefault(x=>x.Key==key);
                if(entry==null)return false;
                try{
                    MediaEngine.RejectLinks(path);
                    MediaEngine.RejectLinks(entry.Pin.Name);
                    var before=Identify(entry.Pin,1);
                    if(!CreateHardLinkW(path,entry.Pin.Name,IntPtr.Zero))return false;
                    alias=path;
                    held=File.OpenRead(path);
                    if(Identify(held,2)!=before)throw new IOException("片尾已变化。");
                    owner.recent.Remove(entry);
                    owner.recent.AddFirst(entry);
                    return true;
                }catch(Exception e)when(Optional(e)){
                    ReleaseInput();
                    owner.Evict(entry);
                    return false;
                }
            }
        }
        internal void ReleaseInput(){
            held?.Dispose();
            held=null;
            if(alias!=null){RemovePrivate(alias);alias=null;}
        }
        internal void PinNew(string path){
            if(disposed||held!=null)return;
            try{
                MediaEngine.RejectLinks(path);
                held=File.OpenRead(path);
                identity=Identify(held,1);
            }catch(Exception e)when(Optional(e)){ReleaseInput();}
        }
        internal void Forget(){
            lock(owner.sync){
                var entry=owner.recent.FirstOrDefault(x=>x.Key==key);
                if(entry!=null)owner.Evict(entry);
            }
        }
        // Called only after a successful full decode and audio validation.
        internal void Remember(){
            if(disposed||held==null||alias!=null)return;
            lock(owner.sync){
                if(owner.closed)return;
                try{
                    long bytes=held.Length;
                    string part=held.Name;
                    if(!Path.GetPathRoot(root)!.Equals(Path.GetPathRoot(part),StringComparison.OrdinalIgnoreCase)||
                       !Available(root,bytes)||Identify(held,1)!=identity)return;
                    MediaEngine.RejectLinks(part);
                    string dest=Path.Combine(root,".xuji-tail-"+Guid.NewGuid().ToString("N")+".tmp");
                    ReleaseInput();
                    File.Move(part,dest,false);
                    FileStream? pin=null;
                    bool retained=false;
                    try{
                        pin=new FileStream(dest,FileMode.Open,FileAccess.Read,FileShare.Read,1,FileOptions.DeleteOnClose);
                        if(Identify(pin,1)!=identity||pin.Length!=bytes)return;
                        while(owner.recent.Count>=Slots||owner.recent.Sum(x=>x.Pin.Length)+bytes>Limit)
                            owner.Evict(owner.recent.Last!.Value);
                        owner.recent.AddFirst(new Entry(key,pin));
                        retained=true;
                    }finally{if(!retained){pin?.Dispose();RemovePrivate(dest);}}
                }catch(Exception ex)when(Optional(ex)){
                    System.Diagnostics.Trace.TraceInformation("本次不复用片尾，下一集将正常编码。");
                }
            }
        }
        public void Dispose(){
            if(disposed)return;
            disposed=true;
            try{ReleaseInput();encoder.Dispose();}
            finally{owner.Release(key,turn,true);}
        }
    }
}
