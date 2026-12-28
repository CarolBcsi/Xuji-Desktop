using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;

[assembly:System.Runtime.CompilerServices.InternalsVisibleTo("Xuji.Tests")]
namespace Xuji.Core;

public sealed record FeedDownloadRequest(string Show,int Season,int Episode,Uri Url,bool Authorized,long Generation,
    string? Sha256=null,long? Length=null);
public sealed record FeedDownloadResult(string Path,long Bytes,string Sha256,long Resumed,MediaInfo Media);

public sealed partial class Store {
    const long MaxFeedBytes=16L*1024*1024*1024;
    sealed record FeedCheckpoint(string Tag,long Total,string Prefix);
    static string FeedKey(object value)=>Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));

    // Use only globally routed IPv4 addresses. Connect directly to the address
    // already checked here; SocketsHttpHandler still handles TLS + DNS-name verification.
    internal static bool PublicFeedAddress(IPAddress address){
        var b=address.GetAddressBytes();
        if(b.Length!=4||b[0] is 0 or 10 or 127 or >=224)return false;
        return !(b[0]==100&&b[1] is >=64 and <=127||
            b[0]==169&&b[1]==254||b[0]==172&&b[1] is >=16 and <=31||
            b[0]==192&&(b[1] is 0 or 168||b[1]==88&&b[2]==99)||
            b[0]==198&&(b[1] is 18 or 19||b[1]==51&&b[2]==100)||
            b[0]==203&&b[1]==0&&b[2]==113);
    }
    internal static SocketsHttpHandler FeedTransport()=>new(){
        AllowAutoRedirect=false,UseCookies=false,UseProxy=false,Credentials=null,
        AutomaticDecompression=DecompressionMethods.None,ConnectTimeout=TimeSpan.FromSeconds(15),
        MaxResponseHeadersLength=32,
        ConnectCallback=async(ctx,ct)=>{
            var addresses=await Dns.GetHostAddressesAsync(ctx.DnsEndPoint.Host,AddressFamily.InterNetwork,ct);
            if(ctx.DnsEndPoint.Port!=443||addresses.Length==0||!addresses.All(PublicFeedAddress))
                throw new HttpRequestException("下载地址不是公开 IPv4 端点");
            var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
            try{
                await socket.ConnectAsync(addresses,443,ct);
                return new NetworkStream(socket,true);
            }catch{socket.Dispose();throw;}
        }
    };
    public Task<FeedDownloadResult> DownloadFeedAsync(FeedDownloadRequest request,CancellationToken cancellationToken=default,
        IProgress<long>? progress=null)=>DownloadVerifiedFeed(request,cancellationToken,progress,null);
    internal Task<FeedDownloadResult> DownloadVerifiedFeed(FeedDownloadRequest request,CancellationToken cancellationToken,
        IProgress<long>? progress,HttpMessageHandler? transport){
        if(!string.Equals(Path.GetFullPath(db.DataSource),Path.GetFullPath(RuntimePaths.Database),StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("仅限本机序集预览库");
        cancellationToken.ThrowIfCancellationRequested();
        if(!request.Authorized||!FeedObservations().Any(x=>x.Show==request.Show&&x.Season==request.Season&&x.Episode==request.Episode&&
            FeedMonitor.IsDirectMp4(x.Mp4)&&new Uri(x.Mp4)==request.Url))
            throw new InvalidOperationException("授权附件与已有监测证据不匹配");
        var targets=DiscoveryQueue(DateTimeOffset.UtcNow).Where(g=>g.Id==request.Show&&g.Season==request.Season&&g.Episode==request.Episode).ToArray();
        if(targets.Length!=1||!FeedObservations().Any(x=>x.Source==targets[0].Site&&x.Show==request.Show&&x.Season==request.Season&&x.Episode==request.Episode&&x.Mp4==request.Url.AbsoluteUri))
            throw new InvalidOperationException("缺少唯一的已授权缺集或订阅来源不匹配。");
        void ConfirmSource(){
            var site=targets[0].Site;
            if(!AllowedMediaHost(site,request.Url))throw new InvalidOperationException("未勾选该来源或域名不符。");
            var item=FeedObservations().Single(x=>x.Source==site&&x.Show==request.Show&&x.Season==request.Season&&x.Episode==request.Episode);
            if(item.Mp4!=request.Url.AbsoluteUri||!AutomaticEligible(request.Show,request.Season,
                AutomaticEdition(site,EditionTags.ForAttachment("",item.Title,item.Mp4))))
                throw new InvalidOperationException("附件已变化或不符合本季字幕要求。");
        }
        ConfirmSource();
        CheckArrival(targets[0]);
        var encoder=ConfiguredEncoder();
        if(encoder==null||!EnvironmentCheck.Pair(encoder))throw new InvalidOperationException("请先配置本机 FFmpeg 和 ffprobe");
        var tools=new MediaEngine(encoder,Path.Combine(Path.GetDirectoryName(encoder)!,"ffprobe.exe"));
        return DownloadFeedCore(request,transport??FeedTransport(),tools.Probe,cancellationToken,progress,confirm:ConfirmSource,programme:true);
    }
    internal async Task<FeedDownloadResult> DownloadFeedCore(FeedDownloadRequest request,HttpMessageHandler transport,
        Func<string,CancellationToken,Task<MediaInfo>> probe,CancellationToken cancellationToken=default,IProgress<long>? progress=null,
        MirrorOffer? mirror=null,Action? confirm=null,bool programme=false){
        using var http=new HttpClient(transport){Timeout=TimeSpan.FromSeconds(30)};
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromHours(2));
        var ct=timeout.Token;
        var url=request.Url;
        if(mirror!=null&&(transport is not MirrorTransport||confirm==null||request.Sha256!=mirror.Digest||request.Length!=mirror.Bytes))
            throw new InvalidOperationException("镜像仅限已授权的本机附件。");
        if(!request.Authorized||string.IsNullOrWhiteSpace(request.Show)||request.Season<1||request.Episode<1)
            throw new InvalidOperationException("未授权，或未绑定番剧及季集");
        if(url==null||!url.IsAbsoluteUri||!FeedMonitor.IsDirectMp4(url.OriginalString))
            throw new ArgumentException("仅接受无凭据、无查询参数的公开 HTTPS MP4 直链");
        if(request.Length is <=0 or >MaxFeedBytes||request.Sha256 is string sha&&(sha.Length!=64||!sha.All(Uri.IsHexDigit)))
            throw new ArgumentException("预期长度或 SHA-256 无效");
        var epoch=ReviewEpoch(request.Show,request.Season,request.Episode);
        var boundAccount=ArrivalAccount(request.Show,request.Season);
        string? stamp=null;
        DateTimeOffset? earliest=null;
        if(boundAccount!=""){
            var view=EpisodeArchive(new("",request.Show,request.Season,boundAccount))!;
            if(view.Rows.Any(x=>x.SiteId==request.Show&&x.Season==request.Season&&x.Episode==request.Episode))
                throw new InvalidOperationException("本轮档案已有稿件，禁止重复下载。");
            stamp=view.Stamp;
            earliest=view.Session.Pages.Select(x=>x.Captured).Concat(view.Session.Collections.Select(x=>x.Captured)).Min();
        }
        void Guard(){
            ct.ThrowIfCancellationRequested();
            if(mirror==null&&CurrentEdition(request.Show,request.Season).Active)
                throw new InvalidOperationException("本季设置了版本偏好，请通过已核验的选源凭据接收。");
            if(mirror==null&&MirrorPending(request.Show,request.Season,request.Episode))
                throw new InvalidOperationException("本集已有离线镜像任务。");
            confirm?.Invoke();
            if(PriorArrival(request.Show,request.Season,request.Episode) is {} reason)throw new InvalidOperationException(reason);
            if(Intakes().Any(x=>x.Show==request.Show&&x.Season==request.Season&&x.Episode==request.Episode)||
                Inbox().Any(x=>x.Gap.Id==request.Show&&x.Gap.Season==request.Season&&x.Gap.Episode==request.Episode&&x.Status is "等待" or "复检"))
                throw new InvalidOperationException("本集已有接收或等待记录。");
            if(ArrivalAccount(request.Show,request.Season)!=boundAccount||stamp!=null&&CaptureStamp(boundAccount)!=stamp||
                earliest is {} at&&(at>DateTimeOffset.UtcNow||DateTimeOffset.UtcNow-at>TimeSpan.FromMinutes(40)))
                throw new InvalidOperationException("下载期间档案已变化。");
            var state=Control();
            if(state.Intent!="simulation"||state.Generation!=request.Generation||!Dispatch().Receive||
               epoch!=ReviewEpoch(request.Show,request.Season,request.Episode)||
               !CanRunScope("preparation",request.Show)||IsReviewBlocked(request.Show,request.Season,request.Episode)||
               !Shows().Any(s=>s.Id==request.Show&&s.Tracking&&s.Download))
                throw new InvalidOperationException("已停止、代次失效、范围暂停或未开启追踪及下载");
        }
        Guard();
        var data=Path.GetDirectoryName(Path.GetFullPath(db.DataSource))!;
        if(data.StartsWith(@"\\")||new DriveInfo(Path.GetPathRoot(data)!).DriveType!=DriveType.Fixed)
            throw new IOException("下载目录须位于本机固定磁盘");
        var receiptKey=mirror==null?EpisodeKey(request):"mirror-"+FeedKey(new{mirror.Route,mirror.Digest,mirror.Bytes});
        if(mirror==null&&MainLibrary&&MediaLibraryPaths.Enabled&&confirm==null)
            throw new InvalidOperationException("正式订阅下载缺少来源核验。");
        var files=Atomic(()=>{
            Guard();
            return LocateFeed(receiptKey,request.Show,request.Season,request.Episode,reserve:true);
        });
        void ConfirmFiles(){
            Guard();
            if(LocateFeed(receiptKey,request.Show,request.Season,request.Episode)!=files)
                throw new InvalidOperationException("订阅路径登记已变化。");
        }
        var folder=files.Cache;
        MediaEngine.RejectLinks(folder);
        Directory.CreateDirectory(folder);
        string Local(string name){
            var file=Path.Combine(folder,name);MediaEngine.RejectLinks(file);return file;
        }
        using var exclusive=new FileStream(Local("download.guard"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        var final=files.Final;
        MediaEngine.RejectLinks(final);
        Directory.CreateDirectory(Path.GetDirectoryName(final)!);
        MediaEngine.RejectLinks(final);
        if(mirror!=null&&await RecoverMirrorFile(mirror,request,folder,receiptKey,probe,ConfirmFiles,ct) is {} recovered)return recovered;
        if(File.Exists(final)||Directory.Exists(final))throw new IOException("已存在同季集目标，禁止覆盖");
        if(MigrationTable("feed_receipt")){
            using var receipt=Cmd("SELECT 1 FROM feed_receipt WHERE episode_key=$0",receiptKey);
            if(receipt.ExecuteScalar()!=null)throw new InvalidOperationException("已登记完整下载凭据但目标缺失，请先对账。");
        }
        var key=AttachmentKey(request);
        if(mirror==null&&Directory.EnumerateFileSystemEntries(folder).Select(Path.GetFileName)
            .Any(n=>n!=null&&(n.EndsWith(".part",StringComparison.OrdinalIgnoreCase)||n.EndsWith(".resume",StringComparison.OrdinalIgnoreCase))
                &&!n.StartsWith(key+".",StringComparison.Ordinal)))
            throw new InvalidOperationException("本集已有其他附件的续传现场，未切换来源。");
        var part=Local(key+".part");
        var offset=File.Exists(part)?new FileInfo(part).Length:0;
        string Marker(long n)=>Local(key+"."+n+".resume");
        FeedCheckpoint? previous=null;
        if(offset>0){
            var marker=Marker(offset);
            if(!File.Exists(marker)||new FileInfo(marker).Length>4096)throw new InvalidDataException("未找到可信断点，请保留临时件并核对来源");
            previous=JsonSerializer.Deserialize<FeedCheckpoint>(File.ReadAllBytes(marker));
            if(previous==null||previous.Total<=offset||previous.Total>MaxFeedBytes||
                !EntityTagHeaderValue.TryParse(previous.Tag,out var tag)||tag.IsWeak||tag.Tag=="*")
                throw new InvalidDataException("断点不完整或验证器无效");
        }
        using var req=new HttpRequestMessage(HttpMethod.Get,url);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("video/mp4"));
        req.Headers.AcceptEncoding.ParseAdd("identity");
        if(previous!=null){
            req.Headers.Range=new RangeHeaderValue(offset,null);
            req.Headers.IfRange=new RangeConditionHeaderValue(EntityTagHeaderValue.Parse(previous.Tag));
        }
        using var digest=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer=new byte[256*1024];
        string actual;
        long total;
        using(var file=new FileStream(part,File.Exists(part)?FileMode.Open:FileMode.CreateNew,FileAccess.ReadWrite,
            FileShare.Read,65536,FileOptions.Asynchronous|FileOptions.SequentialScan)){
            if(file.Length!=offset)throw new IOException("下载断点已变化");
            if(previous!=null){
                while(file.Position<offset){
                    var n=await file.ReadAsync(buffer,ct);
                    if(n==0)throw new EndOfStreamException();
                    digest.AppendData(buffer,0,n);
                }
                if(previous.Prefix!=Convert.ToHexString(digest.GetCurrentHash()))throw new InvalidDataException("断点内容已变化");
            }
            ConfirmFiles();
            using var response=await http.SendAsync(req,HttpCompletionOption.ResponseHeadersRead,ct);
            Guard();
            var h=response.Content.Headers;
            var etag=response.Headers.ETag;
            var range=h.ContentRange;
            if(response.StatusCode!=(previous==null?HttpStatusCode.OK:HttpStatusCode.PartialContent)||
                h.ContentEncoding.Any(x=>!x.Equals("identity",StringComparison.OrdinalIgnoreCase))||
                !string.Equals(h.ContentType?.MediaType,"video/mp4",StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("响应状态、编码或类型不符合 MP4 直链要求");
            if(previous==null){
                if(range!=null)throw new InvalidDataException("非预期分段响应");
                total=h.ContentLength??request.Length??throw new InvalidDataException("缺少可信长度");
            }else{
                total=previous.Total;
                if(etag?.ToString()!=previous.Tag||range?.Unit!="bytes"||range.From!=offset||range.To!=total-1||range.Length!=total)
                    throw new InvalidDataException("ETag 或分段边界变化，原断点保留");
            }
            if(total<=offset||total>MaxFeedBytes||request.Length.HasValue&&request.Length!=total||
                h.ContentLength.HasValue&&h.ContentLength!=total-offset)
                throw new InvalidDataException("响应长度超限或不匹配");
            if(new DriveInfo(Path.GetPathRoot(folder)!).AvailableFreeSpace<total-offset+16*1024*1024)
                throw new IOException("下载磁盘空间不足");
            await using var body=await response.Content.ReadAsStreamAsync(ct);
            try{
                long lastCheck=0;
                while(true){
                    using var idle=CancellationTokenSource.CreateLinkedTokenSource(ct);
                    idle.CancelAfter(TimeSpan.FromSeconds(30));
                    int n=await body.ReadAsync(buffer,idle.Token);
                    if(n==0)break;
                    if(Environment.TickCount64-lastCheck>=250){Guard();lastCheck=Environment.TickCount64;}
                    if(n>total-file.Position)throw new InvalidDataException("响应实际长度超出声明");
                    await file.WriteAsync(buffer.AsMemory(0,n),ct);
                    digest.AppendData(buffer,0,n);
                    progress?.Report(file.Position);
                }
                if(file.Position!=total)throw new EndOfStreamException("响应提前结束");
                file.Flush(true);
            }catch{
                // Never trust a raw partial file: only a flushed prefix bound to
                // this request and a strong ETag is eligible for a future Range.
                file.Flush(true);
                if(file.Position>offset&&file.Position<total&&etag is {IsWeak:false}&&etag.Tag!="*"&&etag.Tag.Length<512){
                    using var mark=new FileStream(Marker(file.Position),FileMode.CreateNew,FileAccess.Write,FileShare.None);
                    JsonSerializer.Serialize(mark,new FeedCheckpoint(etag.ToString(),total,Convert.ToHexString(digest.GetCurrentHash())));
                    mark.Flush(true);
                }
                throw;
            }
            actual=Convert.ToHexString(digest.GetCurrentHash());
            if(request.Sha256!=null&&!actual.Equals(request.Sha256,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("成片 SHA-256 不匹配");
            file.Position=0;
            var header=new byte[12];
            await file.ReadExactlyAsync(header,ct);
            if(!header.AsSpan(4,4).SequenceEqual("ftyp"u8))throw new InvalidDataException("非 MP4 文件头");
        }
        Guard();
        using var probeTime=CancellationTokenSource.CreateLinkedTokenSource(ct);
        probeTime.CancelAfter(TimeSpan.FromSeconds(45));
        var media=await probe(part,probeTime.Token);
        if(!double.IsFinite(media.Duration)||media.Duration<=0||media.Width<2||media.Height<2||!media.Audio)
            throw new InvalidDataException("下载内容轨道或时长异常");
        MediaEngine.RejectLinks(part);
        using(var recheck=File.OpenRead(part)){
            if(recheck.Length!=total||Convert.ToHexString(await SHA256.HashDataAsync(recheck,ct))!=actual)
                throw new IOException("探测期间临时文件已变化");
        }
        if(programme&&!ProgrammeQuality.MeetsMinimum(media.Width,media.Height)){
            // This complete, verified transfer cannot be resumed as a higher resolution.
            // Do not strand it as a full-size .part that blocks a different rendition.
            ConfirmFiles();
            MediaEngine.RejectLinks(part);
            File.Delete(part);
            if(previous!=null)File.Delete(Marker(offset));
            ProgrammeQuality.Require(media.Width,media.Height);
        }
        InitFeedReceipts();
        // Persist a digest before rename. Recovery still requires a matching final file.
        Atomic(()=>{
            ConfirmFiles();
            if(Path.Exists(final))throw new IOException("同名原件已存在，禁止覆盖。");
            Exec("INSERT INTO feed_receipt VALUES($0,$1,$2,$3) ON CONFLICT(episode_key) DO UPDATE SET request_key=excluded.request_key,digest=excluded.digest,bytes=excluded.bytes",
                receiptKey,key,actual,total);
            return true;
        });
        Atomic(()=>{
            ConfirmFiles();
            MediaEngine.RejectLinks(part);MediaEngine.RejectLinks(final);
            File.Move(part,final,false);
            return true;
        });
        return new(final,total,actual,offset,media);
    }
}
