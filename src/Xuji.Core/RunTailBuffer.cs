namespace Xuji.Core;

// One verified, adapted tail per active run. Only the file handle lives in the
// process. DeleteOnClose also releases the file if the process is terminated.
internal sealed class RunTailBuffer : IDisposable {
    internal sealed record Key(string Digest,string Encoder,long EncoderBytes,long Written,int Width,int Height,
        string FrameRate,int TimeScale,string AudioRate,int Channels,RenderSpeed Speed,int Cq);
    const long Limit=192L*1024*1024;
    readonly object sync=new();
    bool closed;
    bool copying;
    Key? key;
    FileStream? stream;
    internal static Key? Identify(string digest,string encoder,MediaInfo left,RenderSpeed speed,int cq){
        try{
            var file=new FileInfo(encoder);
            return new(digest,file.FullName,file.Length,file.LastWriteTimeUtc.Ticks,left.Width,left.Height,
                left.NominalFrameRate,left.TimeScale,left.AudioRate,left.Channels,speed,cq);
        }catch(Exception e)when(e is IOException or UnauthorizedAccessException or ArgumentException){return null;}
    }
    void Evict(){
        key=null;
        var file=stream;stream=null;
        try{file?.Dispose();}catch(IOException){ /* an optional cache cannot veto publication */ }
    }
    public void Dispose(){
        lock(sync){
            closed=true;
            if(!copying)Evict();
        }
    }
    internal async Task<bool> TryReadAsync(Key? match,string path,CancellationToken ct){
        FileStream source;
        lock(sync){
            if(closed||copying||stream==null||match==null||match!=key)return false;
            source=stream;
            copying=true;
        }
        bool success=false,created=false;
        try{
            ct.ThrowIfCancellationRequested();
            source.Position=0;
            await using(var writer=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,true)){
                created=true;
                await source.CopyToAsync(writer,65536,ct).ConfigureAwait(false);
                if(writer.Position!=source.Length)throw new IOException("片尾临时副本不完整。");
            }
            return success=true;
        }catch(Exception ex)when(created&&ex is IOException or UnauthorizedAccessException){
            ct.ThrowIfCancellationRequested();
            return false;
        }finally{
            lock(sync){
                copying=false;
                if(!success||closed)Evict();
            }
            if(!success&&created){MediaEngine.RejectLinks(path);File.Delete(path);}
        }
    }
    // Called only after a complete verified output. The source path is a
    // private temporary file, never a user-selected input.
    internal void Remember(Key? value,string verifiedPart,string root){
        if(value==null)return;
        lock(sync){
            if(closed||copying||value==key)return;
            try{
                var info=new FileInfo(verifiedPart);
                if(info.Length<=0||info.Length>Limit||!Path.IsPathFullyQualified(root)||
                    !string.Equals(Path.GetPathRoot(root),Path.GetPathRoot(info.FullName),StringComparison.OrdinalIgnoreCase)||
                    Path.GetPathRoot(root)!.Equals(@"C:\",StringComparison.OrdinalIgnoreCase))return;
                MediaEngine.RejectLinks(root);
                MediaEngine.RejectLinks(verifiedPart);
                string dest=Path.Combine(root,".xuji-tail-"+Guid.NewGuid().ToString("N")+".tmp");
                Evict();
                File.Move(verifiedPart,dest,false);
                try{
                    stream=new FileStream(dest,FileMode.Open,FileAccess.Read,FileShare.None,65536,
                        FileOptions.DeleteOnClose|FileOptions.Asynchronous|FileOptions.SequentialScan);
                    key=value;
                }finally{if(stream==null)File.Delete(dest);}
            }catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){
                System.Diagnostics.Trace.TraceInformation("本次不复用片尾，下一集将正常编码。");
            }
        }
    }
}
