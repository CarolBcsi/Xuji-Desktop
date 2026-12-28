namespace Xuji.Core;
internal static partial class SegmentTransfer {
    // Report real, verified progress. A slow line may need minutes to receive 20 segments.
    internal sealed class Reception(int parts,long limit,IProgress<string>? progress){
        readonly object gate=new();
        int count;
        long total,lastAt;

        internal void Received(int size)=>Received(size,Environment.TickCount64);
        internal void Received(int size,long now){
            lock(gate){
                total+=size;
                if(total>limit)throw new InvalidDataException("分片总大小超限。");
                int n=++count;
                if(n==1||n==parts||n%20==0||now-lastAt>=2000){
                    lastAt=now;
                    progress?.Report($"接收 {n}/{parts} · {total/1048576} MiB");
                }
            }
        }
    }

    // Called under receive.lock, after verification and the atomic move to source.mp4.
    // Keep interrupted downloads and anything outside the exact verified manifest intact.
    internal static void ReleaseParts(Func<string,string> at,string[] checks,bool hls){
        for(int i=0;i<checks.Length;i++){
            try{
                string stem=i.ToString(hls?"D6":"D5",System.Globalization.CultureInfo.InvariantCulture);
                var data=at(stem+(hls?".bin":".ts"));
                var receipt=at(stem+".sha256");
                if(!File.Exists(receipt)||new FileInfo(receipt).Length!=64||File.ReadAllText(receipt)!=checks[i])continue;
                File.Delete(data);
                File.Delete(receipt);
            }catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or InvalidDataException){
                System.Diagnostics.Trace.TraceWarning("已保留无法清理的下载分片 {0}",i);
            }
        }
    }

    internal static async Task Publish(string path,byte[] data,CancellationToken token){
        string tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        bool owned=false;
        try{
            await using(var file=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,true)){
                owned=true;
                await file.WriteAsync(data,token).ConfigureAwait(false);
            }
            File.Move(tmp,path,false);
            owned=false;
        }finally{
            if(owned){MediaEngine.RejectLinks(tmp);File.Delete(tmp);}
        }
    }
    // Retry a reset during the handshake, never bypass certificate validation.
    internal static bool ResetDuringHandshake(HttpRequestException error){
        if(error.HttpRequestError!=HttpRequestError.SecureConnectionError)return false;
        var cause=error.GetBaseException();
        return cause is System.Net.Sockets.SocketException socket&&socket.SocketErrorCode is
            System.Net.Sockets.SocketError.ConnectionReset or System.Net.Sockets.SocketError.ConnectionAborted or System.Net.Sockets.SocketError.TimedOut
            ||cause is EndOfStreamException||cause is IOException&&cause.Message.Contains("EOF",StringComparison.OrdinalIgnoreCase);
    }
    internal static Task<byte[]> Read(Func<Task<byte[]>> attempt,CancellationToken token)=>Retry(attempt,token);
    static async Task<T> Retry<T>(Func<Task<T>> attempt,CancellationToken token){
        for(int i=0;;i++){
            token.ThrowIfCancellationRequested();
            try{return await attempt().ConfigureAwait(false);}
            catch(HttpRequestException e) when(i<3&&e.StatusCode==null&&(ResetDuringHandshake(e)||
                e.HttpRequestError is HttpRequestError.ConnectionError or HttpRequestError.ResponseEnded or HttpRequestError.Unknown or HttpRequestError.HttpProtocolError)){}
            // ResponseHeadersRead may report a broken body as HttpIOException.
            // Never retry file I/O, rejected responses or user cancellation.
            catch(HttpIOException e) when(i<3&&e.HttpRequestError is HttpRequestError.ResponseEnded or
                HttpRequestError.ConnectionError or HttpRequestError.HttpProtocolError){}
            catch(TaskCanceledException) when(i<2&&!token.IsCancellationRequested){}
            await Task.Delay(500<<i,token).ConfigureAwait(false);
        }
    }
}
