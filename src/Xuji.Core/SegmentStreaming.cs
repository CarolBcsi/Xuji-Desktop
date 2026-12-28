using System.Buffers;
using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace Xuji.Core;

internal static partial class SegmentTransfer {
    internal enum Packets{None,Header,All}
    internal readonly record struct VerifiedSegment(string Digest,int Size);

    // The network, digest and local spool share one small buffer per active
    // transfer. No full-size byte array or second copy of a segment is kept.
    static async Task<VerifiedSegment> Copy(Stream input,Stream? output,int limit,Packets ts,CancellationToken token){
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        const int block=65536;
        byte[] buffer=ArrayPool<byte>.Shared.Rent(block);
        int count=0;
        try{
            while(true){
                token.ThrowIfCancellationRequested();
                int n=await input.ReadAsync(buffer.AsMemory(0,block),token).ConfigureAwait(false);
                if(n==0)break;
                if(n>limit-count)throw new InvalidDataException("分片超过接收上限。");
                if(ts!=Packets.None){
                    int max=ts==Packets.All?n:Math.Min(n,3*188-count);
                    for(int i=(188-count%188)%188;i<max;i+=188)
                        if(buffer[i]!=71)throw new InvalidDataException("分片不是完整的 TS。");
                }
                hash.AppendData(buffer,0,n);
                if(output!=null)await output.WriteAsync(buffer.AsMemory(0,n),token).ConfigureAwait(false);
                count+=n;
            }
            if(count==0||ts!=Packets.None&&(count<188*3||count%188!=0))
                throw new InvalidDataException("分片为空或 TS 数据不完整。");
            return new(Convert.ToHexString(hash.GetHashAndReset()),count);
        }finally{ArrayPool<byte>.Shared.Return(buffer);}
    }

    internal static async Task<VerifiedSegment> Local(string path,Stream? destination,int limit,Packets ts,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        MediaEngine.RejectLinks(path);
        await using var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,1,
            FileOptions.Asynchronous|FileOptions.SequentialScan);
        if(input.Length>limit)throw new InvalidDataException("分片超过接收上限。");
        return await Copy(input,destination,limit,ts,ct).ConfigureAwait(false);
    }

    internal static async Task<VerifiedSegment> Receive(string target,string receipt,int limit,Packets ts,
        Func<CancellationToken,Task<HttpResponseMessage>> get,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        MediaEngine.RejectLinks(target);MediaEngine.RejectLinks(receipt);
        string? prior=null;
        if(File.Exists(receipt)){
            if(new FileInfo(receipt).Length!=64)throw new InvalidDataException("分片回执不完整。");
            prior=await File.ReadAllTextAsync(receipt,ct).ConfigureAwait(false);
            if(prior.Length!=64||!prior.All(char.IsAsciiHexDigit))throw new InvalidDataException("分片回执内容不符。");
            if(File.Exists(target)){
                var cached=await Local(target,null,limit,ts,ct).ConfigureAwait(false);
                if(cached.Digest!=prior)throw new InvalidDataException("分片校验失败。");
                return cached;
            }
        }
        async Task<VerifiedSegment> Once(){
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(60));
            var token=timeout.Token;
            using var response=await get(token).ConfigureAwait(false);
            if(response.StatusCode!=HttpStatusCode.OK||response.Headers.Location!=null)
                throw new InvalidDataException($"媒体返回 HTTP {(int)response.StatusCode}，已停止接收。");
            var h=response.Content.Headers;
            if(h.ContentLength is <=0||h.ContentLength>limit||h.ContentRange!=null||h.ContentEncoding.Count!=0)
                throw new InvalidDataException("分片大小、范围或编码异常。");
            await using var input=await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            string tmp=target+"."+Guid.NewGuid().ToString("N")+".tmp";
            bool owned=false;
            try{
                VerifiedSegment part;
                await using(var output=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None,1,FileOptions.Asynchronous)){
                    owned=true;
                    part=await Copy(input,output,limit,ts,token).ConfigureAwait(false);
                }
                token.ThrowIfCancellationRequested();
                if(h.ContentLength is long size&&part.Size!=size)throw new InvalidDataException("分片长度与响应不一致。");
                if(prior!=null&&part.Digest!=prior)throw new InvalidDataException("下载内容与既有分片回执不符。");
                MediaEngine.RejectLinks(target);
                if(File.Exists(target)){
                    if(await Local(target,null,limit,ts,token).ConfigureAwait(false)!=part)throw new InvalidDataException("中断文件冲突。");
                }else{
                    File.Move(tmp,target,false);
                    owned=false;
                }
                return part;
            }finally{
                if(owned){MediaEngine.RejectLinks(tmp);File.Delete(tmp);}
            }
        }
        async Task<VerifiedSegment> Timed(){
            try{return await Once().ConfigureAwait(false);}
            catch(OperationCanceledException e)when(!ct.IsCancellationRequested&&e.CancellationToken.IsCancellationRequested){
                throw new TaskCanceledException("接收分片超时。",e);
            }
        }
        var verified=await Retry(Timed,ct).ConfigureAwait(false);
        if(prior==null)await Publish(receipt,Encoding.ASCII.GetBytes(verified.Digest),ct).ConfigureAwait(false);
        return verified;
    }
}
