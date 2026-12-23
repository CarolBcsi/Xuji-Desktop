using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace Xuji.Core;

public sealed partial class Store {
    [DllImport("kernel32.dll",EntryPoint="GetFileInformationByHandle",ExactSpelling=true)]
    static extern bool MirrorFileInfo(SafeFileHandle handle,[Out] uint[] info);

    // The caller holds download.guard, and has pinned the authorized local original.
    // This repair path must never apply to a network download.
    async Task<FeedDownloadResult?> RecoverMirrorFile(MirrorOffer mirror,FeedDownloadRequest request,
        string folder,string receiptKey,Func<string,CancellationToken,Task<MediaInfo>> probe,Action guard,CancellationToken ct){
        var key=AttachmentKey(request);
        var final=Path.Combine(folder,"source.mp4");
        var part=Path.Combine(folder,key+".part");
        static bool Present(string path){
            MediaEngine.RejectLinks(path);
            FileAttributes flags;
            try{flags=File.GetAttributes(path);}
            catch(FileNotFoundException){return false;}
            if((flags&(FileAttributes.Directory|FileAttributes.ReparsePoint|FileAttributes.Device|
                       FileAttributes.Offline|(FileAttributes)0x440000))!=0)
                throw new InvalidDataException("镜像恢复仅允许本机普通文件。");
            return true;
        }
        var published=Present(final);
        var staged=Present(part);
        if(!published&&!staged)return null;
        if(published&&staged)throw new InvalidDataException("镜像目标与临时件同时存在，请人工核对。");
        InitFeedReceipts();
        bool HasReceipt(){
            using var cmd=Cmd("SELECT request_key,digest,bytes FROM feed_receipt WHERE episode_key=$0",receiptKey);
            using var row=cmd.ExecuteReader();
            if(!row.Read())return false;
            if(row.GetString(0)!=key||row.GetString(1)!=mirror.Digest||row.GetInt64(2)!=mirror.Bytes)
                throw new InvalidDataException("镜像凭据与授权附件不一致，请核实。");
            return true;
        }
        var recorded=HasReceipt();
        if(published&&!recorded)throw new InvalidDataException("已有目标缺少镜像下载凭据，不接收也不覆盖。");
        var path=published?final:part;
        MediaInfo media;
        using(var copy=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,65536,
                                       FileOptions.Asynchronous|FileOptions.SequentialScan)){
            var info=new uint[13];
            if(OperatingSystem.IsWindows()&&(!MirrorFileInfo(copy.SafeFileHandle,info)||info[10]!=1))
                throw new InvalidDataException("镜像件包含硬链接或无法核对身份。");
            if(copy.Length>mirror.Bytes||copy.Length!=mirror.Bytes&&(published||recorded))
                throw new InvalidDataException("镜像件长度与凭据不一致。");
            if(copy.Length<mirror.Bytes){
                if(copy.Length==0)return null;
                var marker=Path.Combine(folder,key+"."+copy.Length+".resume");
                // Normal checkpoints are validated by DownloadFeedCore. Never overwrite one.
                if(Present(marker))return null;
                var original=CheckedShelfFile(mirror.File);
                using var source=File.OpenRead(original);
                if(source.Length!=mirror.Bytes)throw new InvalidDataException("镜像原件长度变化。");
                var left=new byte[256*1024];
                var right=new byte[left.Length];
                using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var lastCheck=Environment.TickCount64;
                while(copy.Position<copy.Length){
                    int n=(int)Math.Min(left.Length,copy.Length-copy.Position);
                    await copy.ReadExactlyAsync(left.AsMemory(0,n),ct);
                    await source.ReadExactlyAsync(right.AsMemory(0,n),ct);
                    if(!left.AsSpan(0,n).SequenceEqual(right.AsSpan(0,n)))
                        throw new InvalidDataException("无断点临时件与授权镜像前缀不同，保留待核。");
                    hash.AppendData(left,0,n);
                    if(Environment.TickCount64-lastCheck>=500){guard();lastCheck=Environment.TickCount64;}
                }
                var tag="\""+mirror.Digest.ToUpperInvariant()+"\"";
                var checkpoint=new FeedCheckpoint(tag,mirror.Bytes,Convert.ToHexString(hash.GetHashAndReset()));
                var temp=marker+"."+Guid.NewGuid().ToString("N")+".tmp";
                guard();
                using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                    JsonSerializer.Serialize(stream,checkpoint);
                    stream.Flush(true);
                }
                MediaEngine.RejectLinks(marker);
                File.Move(temp,marker,false);
                return null;
            }
            var header=new byte[12];
            if(copy.Length<header.Length)throw new InvalidDataException("镜像文件过短。");
            await copy.ReadExactlyAsync(header,ct);
            copy.Position=0;
            if(!header.AsSpan(4,4).SequenceEqual("ftyp"u8)||
               Convert.ToHexString(await SHA256.HashDataAsync(copy,ct))!=mirror.Digest)
                throw new InvalidDataException("完整镜像的 MP4 头或 SHA-256 不匹配。");
            guard();
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(45));
            media=await probe(path,timeout.Token);
            if(!double.IsFinite(media.Duration)||media.Duration<=0||media.Width<2||media.Height<2||!media.Audio)
                throw new InvalidDataException("恢复镜像的轨道或时长异常。");
            Atomic(()=>{
                guard();
                if(!HasReceipt()){
                    if(published||recorded)throw new InvalidDataException("恢复期间镜像凭据已变化。");
                    Exec("INSERT INTO feed_receipt VALUES($0,$1,$2,$3)",receiptKey,key,mirror.Digest,mirror.Bytes);
                }
                return true;
            });
        }
        if(!published)Atomic(()=>{
            guard();
            if(!HasReceipt()||!Present(part)||Present(final))throw new InvalidDataException("镜像目标已变化。");
            File.Move(part,final,false);
            return true;
        });
        return new(final,mirror.Bytes,mirror.Digest,mirror.Bytes,media);
    }
}
