using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace Xuji.Core;

// The media address a site's own player requested. VOD playlists only, no encryption.
public sealed record HlsVariant(Uri Uri,long Bandwidth){
    internal int Width{get;init;}
    internal int Height{get;init;}
}
public sealed record HlsSegment(Uri Uri,double Seconds);
public sealed record HlsManifest(HlsVariant[] Variants,HlsSegment[] Segments,double Seconds,Uri? Map){
    internal HlsVariant BestVariant(bool programme)=>
        programme?Variants.Where(v=>v.Width==0||ProgrammeQuality.MeetsMinimum(v.Width,v.Height))
            .OrderByDescending(v=>v.Height).ThenByDescending(v=>v.Bandwidth).FirstOrDefault()
            ??throw new InvalidDataException("清单中的所有清晰度均低于 1080p，自动换线。")
            :Variants.MaxBy(v=>v.Bandwidth)!;
    internal bool Discontinuous {get;init;}
    static readonly string[] Known=["EXT-X-VERSION","EXT-X-TARGETDURATION","EXT-X-MEDIA-SEQUENCE","EXT-X-PLAYLIST-TYPE",
        "EXT-X-DISCONTINUITY","EXT-X-DISCONTINUITY-SEQUENCE","EXT-X-INDEPENDENT-SEGMENTS","EXT-X-PROGRAM-DATE-TIME"];
    public static HlsManifest Parse(Uri manifest,string text){
        HlsDownload.CheckAddress(manifest);
        if(string.IsNullOrWhiteSpace(text)||text.Length>4*1024*1024)
            throw new InvalidDataException("播放清单为空或过大。");
        var variants=new List<HlsVariant>();
        var segments=new List<HlsSegment>();
        var seen=new HashSet<string>(StringComparer.Ordinal);
        Uri? map=null;
        bool header=false,ended=false,pendingVariant=false,pendingMap=false,discontinuous=false;
        long bandwidth=0;
        int width=0,height=0;
        double pending=0,total=0;
        foreach(var raw in text.AsSpan().EnumerateLines()){
            if(raw.Length>1024)throw new InvalidDataException("播放清单行过长。");
            var line=raw.ToString().Trim();
            if(!header){
                if(line!="#EXTM3U")throw new InvalidDataException("未识别播放清单头。");
                header=true;continue;
            }
            if(line.Length==0)continue;
            if(ended)throw new InvalidDataException("播放清单结束后仍有内容。");
            if(!line.StartsWith('#')){
                if(line.Length>2048||line.Any(char.IsWhiteSpace)||line.Any(char.IsControl))
                    throw new InvalidDataException("播放清单地址行格式无效。");
                var uri=new Uri(manifest,line);
                HlsDownload.CheckAddress(uri);
                if(pendingVariant){
                    if(variants.Count>=64)throw new InvalidDataException("清晰度列表过多。");
                    variants.Add(new(uri,bandwidth){Width=width,Height=height});pendingVariant=false;continue;
                }
                if(pendingMap){map=uri;pendingMap=false;continue;}
                if(pending<=0)throw new InvalidDataException("播放清单出现无时长的地址行。");
                if(segments.Count>=20000||!seen.Add(uri.AbsoluteUri))throw new InvalidDataException("分片数量超限或重复。");
                segments.Add(new(uri,pending));
                total+=pending;pending=0;
                if(total>21600)throw new InvalidDataException("播放总时长超过上限。");
                continue;
            }
            if(pending>0||pendingVariant||pendingMap)throw new InvalidDataException("播放清单标签顺序无效。");
            if(line=="#EXT-X-ENDLIST"){ended=true;continue;}
            if(line=="#EXT-X-DISCONTINUITY"){discontinuous=true;continue;}
            if(line.StartsWith("#EXTINF:",StringComparison.Ordinal)){
                var value=line[8..].Split(',')[0];
                if(!double.TryParse(value,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out pending)||
                   !double.IsFinite(pending)||pending<=0||pending>600)
                    throw new InvalidDataException("分片时长无效。");
                continue;
            }
            if(line.StartsWith("#EXT-X-STREAM-INF:",StringComparison.Ordinal)){
                var declared=Attribute(line,"BANDWIDTH");
                if(declared==null||!long.TryParse(declared,NumberStyles.None,CultureInfo.InvariantCulture,out long rate)||rate<=0)
                    throw new InvalidDataException("清晰度声明缺少有效带宽。");
                width=height=0;
                if(Attribute(line,"RESOLUTION") is {} resolution){
                    var dimensions=resolution.Split('x','X');
                    if(dimensions.Length!=2||!int.TryParse(dimensions[0],NumberStyles.None,CultureInfo.InvariantCulture,out width)||
                       !int.TryParse(dimensions[1],NumberStyles.None,CultureInfo.InvariantCulture,out height)||width<=0||height<=0)
                        throw new InvalidDataException("清单分辨率声明无效。");
                }
                pendingVariant=true;bandwidth=rate;
                continue;
            }
            if(line.StartsWith("#EXT-X-MAP:",StringComparison.Ordinal)){
                var uri=Attribute(line,"URI");
                if(uri==null||map!=null||Attribute(line,"BYTERANGE")!=null)
                    throw new InvalidDataException("初始化片段声明无效或重复。");
                map=new Uri(manifest,uri);
                HlsDownload.CheckAddress(map);
                continue;
            }
            if(line.StartsWith("#EXT-X-KEY:",StringComparison.Ordinal)){
                if(Attribute(line,"METHOD")!="NONE")throw new InvalidDataException("加密播放流不支持。");
                continue;
            }
            if(!line.StartsWith("#EXT",StringComparison.Ordinal))continue;
            var tag=line.Split(':',2)[0][1..];
            if(Array.IndexOf(Known,tag)<0)throw new InvalidDataException("播放清单含不支持的标签 "+tag+"。");
        }
        if(variants.Count>0&&(segments.Count>0||map!=null))throw new InvalidDataException("不支持混合清晰度与分片清单。");
        if(!header||(!ended&&variants.Count==0))throw new InvalidDataException("只接收已结束的完整播放列表。");
        if(pending>0||pendingVariant||pendingMap)throw new InvalidDataException("播放清单末尾声明不完整。");
        if(segments.Count==0&&variants.Count==0)throw new InvalidDataException("播放清单没有分片。");
        return new(variants.ToArray(),segments.ToArray(),total,map){Discontinuous=discontinuous};
    }
    static string? Attribute(string line,string name){
        foreach(var part in line[(line.IndexOf(':')+1)..].Split(',')){
            int equal=part.IndexOf('=');
            if(equal>0&&part[..equal].Trim().Equals(name,StringComparison.Ordinal))
                return part[(equal+1)..].Trim().Trim('"');
        }
        return null;
    }
}

public static class HlsDownload {
    static readonly HttpClient Http=new(new SocketsHttpHandler{AllowAutoRedirect=false,UseCookies=false,
        MaxConnectionsPerServer=4,PooledConnectionLifetime=TimeSpan.FromMinutes(10)}){
        Timeout=TimeSpan.FromSeconds(60),MaxResponseContentBufferSize=64*1024*1024};
    internal static void CheckAddress(Uri u){
        PlaybackLineBlocklist.Check(u);
        if(!u.IsAbsoluteUri||u.Scheme!="https"||!u.IsDefaultPort||u.UserInfo!=""||u.OriginalString.Length>2048||
           u.OriginalString.Any(char.IsWhiteSpace)||u.OriginalString.Any(char.IsControl))
            throw new InvalidDataException("只接受无凭据的标准 HTTPS 媒体地址。");
        var host=u.IdnHost;
        if(IPAddress.TryParse(host,out var ip)){
            if(ip.AddressFamily!=System.Net.Sockets.AddressFamily.InterNetwork||!Store.PublicFeedAddress(ip))
                throw new InvalidDataException("媒体地址不是公开 IPv4 端点。");
        }else if(host.Length>253||!host.Contains('.')||host=="localhost"||
                 host.EndsWith(".local",StringComparison.OrdinalIgnoreCase)||host.EndsWith(".internal",StringComparison.OrdinalIgnoreCase)||
                 host.Any(c=>!char.IsAsciiLetterOrDigit(c)&&c!='.'&&c!='-'))
            throw new InvalidDataException("媒体地址主机名无效。");
    }
    static bool TransportStream(ReadOnlySpan<byte> b)=>b.Length>=188*3&&b.Length%188==0&&b[0]==71&&b[188]==71&&b[376]==71;
    // FFmpeg's concat demuxer estimates each file's duration separately. On continuous
    // HLS this repeats the initial audio/video offset at every cut. Feed the original
    // packet stream to one TS demuxer only when successive video clocks agree.
    internal static long? VideoClock(ReadOnlySpan<byte> bytes){
        for(int start=0;start+188<=bytes.Length&&start<188*512;start+=188){
            var packet=bytes.Slice(start,188);
            if(packet[0]!=0x47)return null;
            if((packet[1]&0xc0)!=0x40||(packet[3]&0xd0)!=0x10)continue;
            int offset=(packet[3]&0x20)!=0?5+packet[4]:4;
            if(offset+14>188)continue;
            var pes=packet[offset..];
            if(pes[0]!=0||pes[1]!=0||pes[2]!=1||(pes[3]&0xf0)!=0xe0||
               (pes[6]&0xc0)!=0x80||(pes[7]&0x80)==0||pes[8]<5)continue;
            var p=pes[9..];
            if((p[0]&1)==0||(p[2]&1)==0||(p[4]&1)==0)continue;
            return ((long)(p[0]&14)<<29)|((long)p[1]<<22)|((long)(p[2]&254)<<14)|((long)p[3]<<7)|(long)(p[4]>>1);
        }
        return null;
    }
    internal static bool ContinuousClock(long previous,long current,double seconds){
        var ticks=(current-previous)&((1L<<33)-1);
        return ticks>0&&Math.Abs(ticks/90000d-seconds)<=Math.Max(0.5,seconds*0.05);
    }
    internal sealed class TsBoundary {
        sealed class Channel {
            public int Counter,Stream,Remaining;
            public bool Padded;
            public long? Prior,Last;
        }
        Dictionary<int,Channel> last=[];
        static long? DecodeClock(ReadOnlySpan<byte> pes){
            if(pes.Length<14||(pes[7]&0x80)==0)return null;
            int pos=(pes[7]&0x40)!=0?14:9;
            if(pes.Length<pos+5||pes[8]<pos-4)return null;
            var p=pes[pos..];
            if((p[0]&p[2]&p[4]&1)==0)return null;
            return ((long)(p[0]&14)<<29)|((long)p[1]<<22)|((long)(p[2]&254)<<14)|((long)p[3]<<7)|(long)(p[4]>>1);
        }
        // Independent muxers sometimes restart continuity counters at a cut. Signal
        // only a proven reset with an adaptation-only packet. Never alter a source
        // packet, its timestamp or the contents of a PES, or mask an in-file loss.
        internal byte[] Inspect(ReadOnlySpan<byte> data,int index){
            InvalidDataException Bad()=>new($"TS 分片 {index+1} 包损坏或边界未核实。");
            if(data.Length%188!=0)throw Bad();
            var channels=new Dictionary<int,Channel>();
            using var markers=new MemoryStream();
            bool exactVideo=false;
            for(int i=0;i<data.Length;i+=188){
                var p=data.Slice(i,188);
                if(p[0]!=71||(p[1]&128)!=0||(p[3]&0xc0)!=0||(p[3]&48)==0)throw Bad();
                int pid=((p[1]&31)<<8)|p[2],cc=p[3]&15;
                if(pid==8191)continue;
                bool payload=(p[3]&16)!=0,adapt=(p[3]&32)!=0,start=(p[1]&64)!=0;
                int offset=adapt?5+p[4]:4;
                if(payload?offset>=188:offset!=188)throw Bad();
                bool reset=adapt&&p[4]>0&&(p[5]&128)!=0;
                var body=p[offset..];
                bool pes=start&&body.Length>=9&&body[0]==0&&body[1]==0&&body[2]==1;
                int stream=pes?body[3]:0;
                if(!channels.TryGetValue(pid,out var channel)){
                    channels.Add(pid,channel=new());
                    if(last.TryGetValue(pid,out var prior)){
                        bool video=(stream&0xf0)==0xe0&&prior.Stream==stream;
                        if(video&&prior.Last is long end&&prior.Prior is long before&&DecodeClock(body) is long next){
                            const long mask=(1L<<33)-1;
                            long step=(end-before)&mask;
                            exactVideo=step is >0 and <9000&&Math.Abs(((next-end)&mask)-step)<=2;
                        }
                        if(!reset&&cc!=((prior.Counter+(payload?1:0))&15)){
                            bool table=body.Length>=4&&body[0]==0&&body[1] is 0 or 2 or 0x42&&(body[2]&128)!=0;
                            bool audio=(stream&0xe0)==0xc0&&prior.Stream==stream&&prior.Remaining==0;
                            if(!start||!payload||!(table||audio||video&&prior.Padded&&exactVideo))throw Bad();
                            var marker=new byte[188];
                            Array.Fill(marker,(byte)255);
                            marker[0]=71;marker[1]=(byte)(pid>>8);marker[2]=(byte)pid;
                            marker[3]=(byte)(32|((cc-1)&15));marker[4]=183;marker[5]=128;
                            markers.Write(marker);
                        }
                    }
                }else if(!reset&&cc!=((channel.Counter+(payload?1:0))&15))throw Bad();
                channel.Counter=cc;
                if(!payload)continue;
                channel.Padded=adapt&&p[4]>0;
                if(start){
                    channel.Stream=stream;
                    channel.Prior=channel.Last;
                    channel.Last=pes?DecodeClock(body):null;
                    channel.Remaining=pes?6+(body[4]<<8)+body[5]:0;
                }
                channel.Remaining-=body.Length;
            }
            if(markers.Length>0&&!exactVideo)throw Bad();
            last=channels;
            return markers.ToArray();
        }
    }
    static string Hash(ReadOnlySpan<byte> b)=>Convert.ToHexString(SHA256.HashData(b));
    const int PartLimit=64*1024*1024;
    // Only the sequential TS boundary check needs packet bytes. Scope its scratch space
    // to this pass and expose exactly the current packet range, never a prior part's tail.
    internal sealed class PacketBuffer {
        byte[] data=[];
        public ReadOnlySpan<byte> Bytes=>data.AsSpan(0,length);
        int length;
        public async Task<string> Read(FileStream file,int count,CancellationToken ct){
            length=0;
            if(data.Length<count){
                const int step=256*1024;
                data=GC.AllocateUninitializedArray<byte>(((count+step-1)/step)*step);
            }
            await file.ReadExactlyAsync(data.AsMemory(0,count),ct).ConfigureAwait(false);
            length=count;
            return Hash(Bytes);
        }
    }
    internal static async Task<(string Digest,int Size)> CheckPartAsync(string path,CancellationToken ct,PacketBuffer? packets=null){
        ct.ThrowIfCancellationRequested();
        // Coalesce the hash reader's small reads. The packet path already reads one whole part.
        await using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,packets==null?64*1024:1,
            FileOptions.Asynchronous|FileOptions.SequentialScan);
        long size=file.Length;
        if(size>PartLimit)throw new InvalidDataException("分片超过接收上限。");
        int count=(int)size;
        var digest=packets==null
            ?Convert.ToHexString(await SHA256.HashDataAsync(file,ct).ConfigureAwait(false))
            :await packets.Read(file,count,ct).ConfigureAwait(false);
        return (digest,count);
    }
    static Task Publish(string path,byte[] data,CancellationToken token)=>SegmentTransfer.Publish(path,data,token);
    public static Task<string> DownloadAsync(Uri manifest,string root,string encoder,IProgress<string>? progress,
        CancellationToken token,Action? guard=null){
        if(!EnvironmentCheck.Pair(encoder))throw new InvalidOperationException("请配置本机 FFmpeg 和 ffprobe。");
        return DownloadCore(manifest,null,new SourceNetwork(),root,encoder,progress,token,guard);
    }
    internal static async Task<string> DownloadCore(Uri manifest,string? body,HttpMessageHandler transport,string root,
        string encoder,IProgress<string>? progress,CancellationToken token,Action? guard=null,Uri? referer=null,bool programme=false){
        using var client=new HttpClient(new MediaRedirects(transport)){Timeout=TimeSpan.FromSeconds(60),MaxResponseContentBufferSize=PartLimit};
        async Task<byte[]> Read(Uri url,bool playlist=false){
            CheckAddress(url);
            guard?.Invoke();
            using var request=new HttpRequestMessage(HttpMethod.Get,url);
            request.Headers.UserAgent.ParseAdd("Xuji/0.52");
            if(referer!=null)request.Headers.Referrer=referer;
            var cookie=SiteCookieStore.Header(url);
            if(cookie.Length>0)request.Headers.TryAddWithoutValidation("Cookie",cookie);
            using var response=await client.SendAsync(request,token).ConfigureAwait(false);
            if(response.StatusCode!=HttpStatusCode.OK||response.Headers.Location!=null)
                throw new InvalidDataException($"媒体返回 HTTP {(int)response.StatusCode}，已停止接收。");
            if(playlist)manifest=response.RequestMessage!.RequestUri!;
            return await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false);
        }
        static string Text(byte[] b)=>new UTF8Encoding(false,true).GetString(b).TrimStart('\uFEFF');
        byte[] first=body!=null?Encoding.UTF8.GetBytes(body):await SegmentTransfer.Read(()=>Read(manifest,true),token).ConfigureAwait(false);
        guard?.Invoke();
        var list=HlsManifest.Parse(manifest,Text(first));
        if(list.Variants.Length>0){
            var best=list.BestVariant(programme);
            manifest=best.Uri;
            first=await SegmentTransfer.Read(()=>Read(manifest,true),token).ConfigureAwait(false);
            guard?.Invoke();
            list=HlsManifest.Parse(manifest,Text(first));
            if(list.Variants.Length>0)throw new InvalidDataException("多级清晰度列表不支持。");
        }
        string stamp=Hash(Encoding.UTF8.GetBytes(manifest.AbsoluteUri+"\n"+Hash(first)));
        string dir=Path.GetFullPath(Path.Combine(root,"hls",stamp));
        MediaEngine.RejectLinks(dir);
        Directory.CreateDirectory(dir);
        string At(string name){var path=Path.Combine(dir,name);MediaEngine.RejectLinks(path);return path;}
        using var lease=File.Open(At("receive.lock"),FileMode.OpenOrCreate,FileAccess.Write,FileShare.None);
        string dest=At("source.mp4"),receipt=At("source.sha256");
        if(File.Exists(dest)){
            using var src=File.OpenRead(dest);
            if(File.Exists(receipt)&&Convert.ToHexString(await SHA256.HashDataAsync(src,token))==await File.ReadAllTextAsync(receipt,token)){
                if(programme)await ProgrammeQuality.RequireFileAsync(dest,encoder,token).ConfigureAwait(false);
                return dest;
            }
            throw new InvalidDataException("已有同集文件摘要不符，未覆盖。");
        }
        int cached=Directory.EnumerateFiles(dir,"??????.sha256").Count();
        if(cached>0)progress?.Report($"发现同一清单的 {cached} 份分片摘要，逐片校验后续传。");
        progress?.Report($"清单 {list.Segments.Length} 片 · {list.Seconds:F1} 秒");
        var items=new Uri[list.Segments.Length+(list.Map!=null?1:0)];
        if(list.Map!=null)items[0]=list.Map;
        for(int i=0;i<list.Segments.Length;i++)items[i+(list.Map!=null?1:0)]=list.Segments[i].Uri;
        var checks=new string[items.Length];
        var reception=new SegmentTransfer.Reception(items.Length,12L*1024*1024*1024,progress);
        var sync=new object();
        long nextCheck=0;
        async ValueTask Transfer(int i,CancellationToken ct){
            string part=At($"{i:D6}.bin"),digest=At($"{i:D6}.sha256");
            string hash;
            int size;
            if(File.Exists(part)&&File.Exists(digest)&&new FileInfo(part).Length<=PartLimit){
                (hash,size)=await CheckPartAsync(part,ct).ConfigureAwait(false);
                if(hash!=await File.ReadAllTextAsync(digest,ct))throw new InvalidDataException($"分片 {i+1} 校验失败。");
            }else{
                lock(sync){
                    if(Environment.TickCount64>=nextCheck){guard?.Invoke();nextCheck=Environment.TickCount64+750;}
                }
                var b=await SegmentTransfer.Read(()=>Read(items[i]),ct).ConfigureAwait(false);
                if(items[i].AbsolutePath.EndsWith(".ts",StringComparison.OrdinalIgnoreCase)&&!TransportStream(b))
                    throw new InvalidDataException($"分片 {i+1} 不是完整的 TS。");
                hash=Hash(b);
                size=b.Length;
                if(File.Exists(part)){
                    if(new FileInfo(part).Length!=size||await CheckPartAsync(part,ct).ConfigureAwait(false)!=(hash,size))
                        throw new InvalidDataException("中断文件冲突。");
                }else await Publish(part,b,ct);
                await Publish(digest,Encoding.ASCII.GetBytes(hash),ct);
            }
            checks[i]=hash;
            reception.Received(size);
        }
        int offset=0;
        if(programme&&list.Map==null){
            await Transfer(0,token).ConfigureAwait(false);
            offset=1;
            MediaInfo? head=null;
            try{
                var initial=new MediaEngine(encoder,Path.Combine(Path.GetDirectoryName(encoder)!,"ffprobe.exe"));
                head=await initial.Probe(At("000000.bin"),token).ConfigureAwait(false);
            }catch(Exception ex)when(ex is InvalidDataException or InvalidOperationException or IOException){
                token.ThrowIfCancellationRequested();
                progress?.Report("首段不能独立读取尺寸，将在封装后复核。");
            }
            if(head is {Width:>0,Height:>0}){
                progress?.Report($"首段实测 {head.Width}×{head.Height} · 最低 1080p");
                if(!ProgrammeQuality.MeetsMinimum(head.Width,head.Height)){
                    SegmentTransfer.ReleaseParts(At,[checks[0]],hls:true);
                    ProgrammeQuality.Require(head.Width,head.Height);
                }
            }
        }
        await Parallel.ForEachAsync(Enumerable.Range(offset,items.Length-offset),new ParallelOptions{
            MaxDegreeOfParallelism=4,CancellationToken=token},Transfer).ConfigureAwait(false);
        string batch=Guid.NewGuid().ToString("N");
        string listFile=At(batch+".ffconcat"),mp4=At(batch+".mp4");
        var markers=new List<string>();
        try{
            bool continuous=list.Map==null&&!list.Discontinuous&&items.Length>1;
            long previous=0;
            var paths=new string[items.Length];
            var boundary=new TsBoundary();
            PacketBuffer? packets=continuous?new():null;
            var joined=new List<string>();
            static string FileEntry(string path)=>"'file:"+path.Replace('\\','/').Replace("'","'\\''")+"'";
            for(int i=0;i<items.Length;i++){
                var part=At($"{i:D6}.bin");
                var proof=await CheckPartAsync(part,token,packets).ConfigureAwait(false);
                if(proof.Digest!=checks[i])throw new InvalidDataException("拼接前分片内容已变化。");
                if(packets!=null){
                    var clock=TransportStream(packets.Bytes)?VideoClock(packets.Bytes):null;
                    continuous=clock.HasValue&&(i==0||ContinuousClock(previous,clock.Value,list.Segments[i-1].Seconds));
                    previous=clock.GetValueOrDefault();
                    if(!continuous)packets=null;
                    else if(boundary.Inspect(packets.Bytes,i) is {Length:>0} signal){
                        var name=At($"{batch}-{i}.ts");
                        markers.Add(name);
                        await File.WriteAllBytesAsync(name,signal,token).ConfigureAwait(false);
                        joined.Add(FileEntry(name));
                    }
                }
                if(part.IndexOfAny(['\n','\r'])>=0)throw new InvalidDataException("路径含换行");
                paths[i]=FileEntry(part);
                if(continuous)joined.Add(paths[i]);
            }
            packets=null;
            var text=continuous?string.Join("\n",joined)+"\n":"ffconcat version 1.0\nfile "+string.Join("\nfile ",paths)+"\n";
            await File.WriteAllTextAsync(listFile,text,token);
            guard?.Invoke();
            if(continuous&&markers.Count>0)progress?.Report($"已核实 {markers.Count} 处分片边界计数重启，保留原始时间戳与载荷。");
            progress?.Report(continuous?"按原始 TS 时间戳无损封装。":"按独立分片封装。");
            string[] input=continuous?["-protocol_whitelist","file,concatf","-f","mpegts","-i","concatf:file:"+listFile]:
                ["-protocol_whitelist","file","-f","concat","-safe","0","-i",listFile];
            await MediaEngine.Run(encoder,["-nostdin","-v","error","-xerror","-n",..input,
                "-map","0:v:0","-map","0:a:0","-c","copy","-movflags","+faststart",mp4],token).ConfigureAwait(false);
            var engine=new MediaEngine(encoder,Path.Combine(Path.GetDirectoryName(encoder)!,"ffprobe.exe"));
            var info=await engine.Probe(mp4,token).ConfigureAwait(false);
            if(!continuous&&list.Map==null&&info.Duration-list.Seconds>=.25){
                var normalized=At(batch+"-timed.mp4");
                if(await HlsTimestampRepair.NormalizeAsync(encoder,mp4,normalized,list.Seconds,list.Segments.Length,progress,token).ConfigureAwait(false)){
                    try{
                        guard?.Invoke();
                        info=await engine.Probe(normalized,token).ConfigureAwait(false);
                        File.Move(normalized,mp4,true);
                    }finally{File.Delete(normalized);}
                }
            }
            if(programme&&!ProgrammeQuality.MeetsMinimum(info.Width,info.Height)){
                SegmentTransfer.ReleaseParts(At,checks,hls:true);
                ProgrammeQuality.Require(info.Width,info.Height);
            }
            if(!info.Audio||info.Width<320||info.Height<180||Math.Abs(info.Duration-list.Seconds)>Math.Min(8,Math.Max(3,list.Seconds*0.02)))
                throw new InvalidDataException("封装后音视频或时长不符。");
            string hash;
            using(var pin=File.OpenRead(mp4))hash=Convert.ToHexString(await SHA256.HashDataAsync(pin,token));
            if(!File.Exists(receipt))await Publish(receipt,Encoding.ASCII.GetBytes(hash),token);
            if(await File.ReadAllTextAsync(receipt,token)!=hash)throw new InvalidDataException("成片摘要冲突。");
            guard?.Invoke();
            File.Move(mp4,dest,false);
            SegmentTransfer.ReleaseParts(At,checks,hls:true);
            progress?.Report($"已核验 {info.Width}×{info.Height} · {info.Duration:F3} 秒 · {hash}");
            return dest;
        }finally{File.Delete(listFile);File.Delete(mp4);foreach(var marker in markers)File.Delete(marker);}
    }
}






