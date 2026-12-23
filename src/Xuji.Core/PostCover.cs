using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Xuji.Core;

// Offline resource bounds, not a statement about any platform's upload limits.
public static class PostCover {
    const int MaxBytes=10*1024*1024,MaxPixels=16_777_216;
    static readonly uint[] CrcTable=Enumerable.Range(0,256).Select(index=>{
        var x=(uint)index;
        for(int bit=0;bit<8;bit++)x=(x>>1)^((x&1)==1?0xedb88320u:0u);
        return x;
    }).ToArray();
    static string Local(string path){
        if(string.IsNullOrWhiteSpace(path)||!Path.IsPathFullyQualified(path)||path.StartsWith('\\')||
           path.StartsWith('/')||path.AsSpan(2).Contains(':'))
            throw new InvalidDataException("封面须为本机磁盘上的绝对路径，不接受网络、设备路径或备用数据流。");
        var full=Path.GetFullPath(path);
        if(new DriveInfo(Path.GetPathRoot(full)!).DriveType is not (DriveType.Fixed or DriveType.Removable))
            throw new InvalidDataException("封面只能来自本机固定磁盘或可移动磁盘。");
        var dirs=new Stack<string>();
        for(string? p=full;p!=null;p=Path.GetDirectoryName(p))dirs.Push(p);
        foreach(var dir in dirs){
            if((File.GetAttributes(dir)&FileAttributes.ReparsePoint)!=0)
                throw new InvalidDataException("封面文件及其上级目录不能是链接或重解析点。");
        }
        return full;
    }
    static void Dimensions(uint width,uint height){
        if(width is 0 or >8192||height is 0 or >8192||width*height>MaxPixels)
            throw new InvalidDataException("封面尺寸无效：单边须在 1 到 8192 之间且不超过 16,777,216 像素。");
    }
    static void Png(ReadOnlySpan<byte> data){
        ReadOnlySpan<byte> sig=[137,80,78,71,13,10,26,10];
        if(data.Length<45||!data.StartsWith(sig)||!data.Slice(12,4).SequenceEqual("IHDR"u8)||
           BinaryPrimitives.ReadUInt32BigEndian(data[8..])!=13)
            throw new InvalidDataException("封面不是有效 PNG，文件头与扩展名不符。");
        Dimensions(BinaryPrimitives.ReadUInt32BigEndian(data[16..]),BinaryPrimitives.ReadUInt32BigEndian(data[20..]));
        bool pixels=false,ended=false;
        for(int pos=8;pos<=data.Length-12;){
            uint size=BinaryPrimitives.ReadUInt32BigEndian(data[pos..]);
            if(size>data.Length-pos-12)break;
            var type=data.Slice(pos+4,4);
            uint crc=uint.MaxValue;
            foreach(var b in data.Slice(pos+4,4+(int)size))crc=(crc>>8)^CrcTable[(crc^b)&255];
            if(~crc!=BinaryPrimitives.ReadUInt32BigEndian(data[(pos+8+(int)size)..]))
                throw new InvalidDataException("PNG 封面数据校验失败，文件可能已损坏。");
            if(type.SequenceEqual("acTL"u8))throw new InvalidDataException("封面只接受静态 PNG，不接受动画。");
            if(pos>8&&type.SequenceEqual("IHDR"u8))break;
            if(type.SequenceEqual("IDAT"u8)){
                if(ended)break;
                pixels|=size>0;
            }else if(pixels)ended=true;
            if(type.SequenceEqual("IEND"u8)){
                if(pixels&&size==0&&pos==data.Length-12)return;
                break;
            }
            pos+=12+(int)size;
        }
        throw new InvalidDataException("PNG 封面缺少图像数据、文件不完整或存在多余数据。");
    }
    static void Jpeg(ReadOnlySpan<byte> data){
        if(data.Length<12||data[0]!=255||data[1]!=216||data[^2]!=255||data[^1]!=217)
            throw new InvalidDataException("封面不是完整 JPEG，文件内容与扩展名不符。");
        bool frame=false,scan=false;
        for(int pos=2;pos<data.Length&&data[pos]==255;){
            while(pos<data.Length&&data[pos]==255)pos++;
            if(pos>=data.Length)break;
            var marker=data[pos++];
            if(marker==0xd9&&pos==data.Length&&scan)return;
            if(marker is 0xd9 or 0xd8||pos>data.Length-2)break;
            int size=BinaryPrimitives.ReadUInt16BigEndian(data[pos..]);
            if(size<2||size>data.Length-pos)break;
            if(marker is 0xc0 or 0xc1 or 0xc2){
                if(frame||size<8)break;
                Dimensions(BinaryPrimitives.ReadUInt16BigEndian(data[(pos+5)..]),BinaryPrimitives.ReadUInt16BigEndian(data[(pos+3)..]));
                frame=true;
            }
            pos+=size;
            if(marker!=0xda)continue;
            if(!frame||size<8)break;
            int start=pos;
            while(pos<data.Length-1){
                if(data[pos]!=255){pos++;continue;}
                if(data[pos+1] is 0 or >=0xd0 and <=0xd7){pos+=2;continue;}
                break;
            }
            if(pos==start)break;
            scan=true;
        }
        throw new InvalidDataException("JPEG 封面缺少有效画幅或扫描数据，或包含多张图片。");
    }
    public static Task<string> Verify(string path,string ffmpeg,CancellationToken token=default)=>Task.Run(async ()=>{
        token.ThrowIfCancellationRequested();
        try{
            var file=Local(path);
            var codec=Path.GetExtension(file).ToLowerInvariant() switch{
                ".png"=>"png",".jpg" or ".jpeg"=>"mjpeg",
                _=>throw new InvalidDataException("封面只支持 JPG、JPEG 或 PNG 文件。")
            };
            await using var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read,65536,
                FileOptions.Asynchronous|FileOptions.SequentialScan);
            if(stream.Length is <=0 or >MaxBytes)throw new InvalidDataException("封面不能为空或超过 10 MiB。");
            var content=new byte[(int)stream.Length];
            await stream.ReadExactlyAsync(content,token);
            if(codec=="png")Png(content);else Jpeg(content);
            token.ThrowIfCancellationRequested();
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            try{
                // The open read handle denies writers and replacement through the entire check.
                // image2pipe treats the path as one input, never as a numbered sequence or playlist.
                var decoded=await MediaEngine.Run(ffmpeg,["-nostdin","-v","error","-xerror","-abort_on","empty_output",
                    "-protocol_whitelist","file","-f","image2pipe","-c:v",codec,"-err_detect","crccheck+explode",
                    "-max_pixels",MaxPixels.ToString(System.Globalization.CultureInfo.InvariantCulture),"-i",file,
                    "-map","0:v:0","-frames:v","1","-c:v","rawvideo","-threads","1","-f","framehash","-hash","SHA256","-"],timeout.Token);
                var frames=decoded.Split('\n',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries)
                    .Where(x=>!x.StartsWith('#')).ToArray();
                if(frames.Length!=1||frames[0].Split(',',StringSplitOptions.TrimEntries) is not ["0",_,_,_,var bytes,var hash]||
                   !int.TryParse(bytes,out var count)||count<=0||hash.Length!=64||!hash.All(Uri.IsHexDigit))
                    throw new InvalidDataException("FFmpeg 未返回可核实的封面解码帧。");
            }catch(OperationCanceledException)when(!token.IsCancellationRequested){
                throw new IOException("封面解码超时，请核对文件和 FFmpeg。");
            }catch(IOException e){throw new InvalidDataException("FFmpeg 未能完整解码封面，请更换有效的静态图片。",e);}
            token.ThrowIfCancellationRequested();
            return Convert.ToHexString(SHA256.HashData(content));
        }catch(FileNotFoundException e){throw new IOException("找不到所选封面文件。",e);}
        catch(DirectoryNotFoundException e){throw new IOException("封面所在目录不存在。",e);}
        catch(System.ComponentModel.Win32Exception e){throw new IOException("无法启动 FFmpeg，请检查已配置的媒体工具。",e);}
        catch(UnauthorizedAccessException e){throw new IOException("没有读取封面文件的权限。",e);}
        catch(Exception e)when(e is ArgumentException or NotSupportedException or InvalidOperationException){
            throw new InvalidDataException("封面路径或媒体工具配置无效。",e);
        }catch(IOException e){throw new IOException("封面读取或验证失败："+e.Message,e);}
    },token);
}
