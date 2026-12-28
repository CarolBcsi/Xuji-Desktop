using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Xuji.Core;

// The player page a site itself serves for one episode, and the media address its player requested.
public sealed record PlayPageRequest(string Source,string Show,int Season,int Episode,Uri Page);
public sealed record PlayMedia(Uri Url,string Method,string? Body=null,Uri? Page=null){
    // Set only for a matching 206 video/mp4 response with a complete resource length.
    // File extensions are often absent on CDN playback URLs.
    internal long? RangedMp4Bytes{get;init;}
    internal double? PlayerSeconds{get;init;}
}
public sealed class PlayRateLimitedException:InvalidOperationException {
    public TimeSpan RetryAfter{get;}
    public PlayRateLimitedException(TimeSpan retryAfter):this(retryAfter,429){}
    PlayRateLimitedException(TimeSpan delay,int status):base(
        (status==429?"播放接口限流，HTTP 429。":$"服务器要求暂停，HTTP {status}。")+
        (delay>TimeSpan.Zero?$"至少等待 {Math.Ceiling(delay.TotalSeconds)} 秒后再试。":"未提供有效等待时间，本轮停止。")){
        RetryAfter=delay;
    }
    internal static PlayRateLimitedException FromHeader(int status,string? header,DateTimeOffset now){
        if(string.IsNullOrWhiteSpace(header)||!System.Net.Http.Headers.RetryConditionHeaderValue.TryParse(header,out var value))
            return new(TimeSpan.Zero,status);
        var wait=value.Delta??value.Date-now??TimeSpan.Zero;
        return new(wait>TimeSpan.Zero?wait:TimeSpan.Zero,status);
    }
}
public interface IPlayResolver {
    Task<PlayMedia> ResolveAsync(PlayPageRequest request,CancellationToken token);
}

public sealed partial class Store {
    static readonly Regex PlayLine=new(@"\A(?:原站|七色)线路 ([1-9][0-9]{0,4})\z",RegexOptions.NonBacktracking);
    public static bool SupportsPlayPage(string source)=>source=="FSDM"||source==FlowId("七色动漫")||
        AnimeFlowProfiles.UpstreamLayouts.Keys.Any(name=>(SupportsFlowPage(name)||AnimeFlowProfiles.HasEpisodePages(name))&&source==FlowId(name));
    internal static PlayMedia? DirectCatalogMedia(PlayPageRequest request){
        if(request.Source!=FlowId("量子资源网"))return null;
        var address=request.Page;
        HlsDownload.CheckAddress(address);
        if(address.Fragment!=""||address.HostNameType!=UriHostNameType.Dns)
            throw new InvalidDataException("分集媒体地址格式不支持。");
        string extension=Path.GetExtension(address.AbsolutePath).ToLowerInvariant();
        // This provider exposes both share pages and complete HLS addresses.
        return extension is ".mp4" or ".m3u8"?new PlayMedia(address,"GET"):null;
    }

    public static Uri PlayOrigin(SourceRoute route){
        if(route.Source=="FSDM")return new Uri("https://www.fsdm03.com/");
        if(route.Source!=FlowId(route.Provider)||!SupportsPlayPage(route.Source))
            throw new InvalidDataException("分集来源与站点不符。");
        return new Uri(AnimeFlowProfiles.UpstreamLayouts[route.Provider].BaseUrl);
    }

    // Keep the exact manual selection. A different revision, even with the same
    // label and episode, must be resolved afresh. HLS may call us on four workers.
    Action ManualTransferGuard(SourceRoute route,PlayMedia media,string encoder,int? subject,bool receive,CancellationToken token){
        var control=Control();
        var policy=SourcePolicyEpoch();
        long PermissionStamp(){
            using var q=Cmd("""
                SELECT coalesce(max(id),0) FROM events WHERE kind='PERMISSION'
                AND (substr(detail,1,length($0))=$0 OR substr(detail,1,length($1))=$1)
                """,route.Show+" download=",route.Show+" tracking=");
            return (long)q.ExecuteScalar()!;
        }
        var permission=PermissionStamp();
        var gate=new object();
        void Guard(){
            lock(gate){
                token.ThrowIfCancellationRequested();
                PlaybackLineBlocklist.Check(route.Source,route.Line);
                PlaybackLineBlocklist.Check(media.Page);
                PlaybackLineBlocklist.Check(media.Url);
                if(control.Intent!="stopped"||Control()!=control||SourcePolicyEpoch()!=policy||PermissionStamp()!=permission||
                   !SourceDownloadAllowed(route.Source)||ShelfShow(route.Show,route.Season) is not {Tracking:true,Download:true}||
                   BangumiFor(route.Show)!=subject||ConfiguredEncoder()!=encoder||
                   !SourceRoutes(route.Show,route.Season).Contains(route))
                    throw new InvalidOperationException("下载授权、来源、线路映射或运行状态已变化，请重新解析。");
                if(receive&&(!CanWatch(PlaybackMark(route))||!CurrentEdition(route.Show,route.Season).Accepts(PlaybackMark(route))||
                   Intakes().Any(j=>j.Show==route.Show&&j.Season==route.Season&&j.Episode==route.Episode)))
                    throw new InvalidOperationException("字幕版本或接收任务已变化，请重新核对。");
            }
        }
        Guard();
        return Guard;
    }
    public Task<string> SavePlayAsync(SourceRoute route,PlayMedia media,string folder,IProgress<string>? progress,CancellationToken token)=>
        SavePlayCoreAsync(route,media,folder,progress,token,null);
    internal async Task<string> SavePlayCoreAsync(SourceRoute route,PlayMedia media,string folder,IProgress<string>? progress,CancellationToken token,
        Func<HttpMessageHandler>? transport){
        PlaybackLineBlocklist.Check(route.Source,route.Line);
        ShelfStopped();
        if(!SourceDownloadAllowed(route.Source)||!SupportsPlayPage(route.Source)||route.Attachment||
           media.Method!="GET"&&media.Body==null)
            throw new InvalidOperationException("请确认已启用来源并允许下载，且选择的是有效播放线路。");
        if(ShelfShow(route.Show,route.Season) is not {Tracking:true,Download:true})
            throw new InvalidOperationException("此番尚未开启追踪与下载。");
        if(!SourceRoutes(route.Show,route.Season).Contains(route))
            throw new InvalidOperationException("线路已变化，请重新解析。");
        var encoder=ConfiguredEncoder()??throw new InvalidOperationException("请配置 FFmpeg 和 ffprobe。");
        var subject=BangumiFor(route.Show);
        var guard=ManualTransferGuard(route,media,encoder,subject,false,token);
        if(ManualFolders(folder) is {} folders){
            var plan=new PublicVodShelf.Plan(folders,route.Show,subject??0,route.Season,route.Episode,
                ManualName(ShelfShow(route.Show,route.Season)),route);
            return await plan.Acquire(cache=>DirectMedia.DownloadAsync(media,cache,encoder,progress,token,guard,transport,programme:true),
                guard,token,encoder,p=>InspectManualPlayback(p,encoder,route.Source,route.Line,route.Title,route.Episode,token,progress)).ConfigureAwait(false);
        }
        var root=Path.Combine(ShelfFiles.Folder(folder),$"{route.Source}-S{route.Season:D2}E{route.Episode:D3}");
        var file=await DirectMedia.DownloadAsync(media,root,encoder,progress,token,guard,transport,programme:true).ConfigureAwait(false);
        guard();
        await InspectManualPlayback(file,encoder,route.Source,route.Line,route.Title,route.Episode,token,progress).ConfigureAwait(false);
        guard();
        return EpisodeFile.Publish(file,folder,EpisodeFile.Name(route.Title,route.Season,route.Episode,route.Provider,route.Line));
    }

    public async Task<Uri> ResolvePlayPageAsync(SourceRoute route,CancellationToken token=default,
        Func<Uri,CancellationToken,Task<string>>? reader=null){
        ShelfStopped();
        return await ResolveBoundPage(route,token,reader).ConfigureAwait(false);
    }
    async Task<Uri> ResolveBoundPage(SourceRoute route,CancellationToken token,
        Func<Uri,CancellationToken,Task<string>>? reader,List<(string Line,Uri Page)>? alternatives=null,bool timingOnly=false){
        PlaybackLineBlocklist.Check(route.Source,route.Line);
        if(!SupportsPlayPage(route.Source)||route.Attachment||route.Episode is <1 or >99999)
            throw new InvalidOperationException("此来源不通过播放页解析，或所选记录不是分集线路。");
        var match=PlayLine.Match(route.Line);
        if(!SupportsFlowPage(route.Provider)&&!AnimeFlowProfiles.HasEpisodePages(route.Provider)&&!match.Success)throw new InvalidOperationException("所选线路不是原站或七色的编号线路。");
        int line=match.Success?int.Parse(match.Groups[1].Value):0;
        var hit=AutoBindingChoice(route.Show,route.Season,route.Source);
        if(hit.Provider!=route.Provider||hit.Title!=route.Title)throw new InvalidDataException("所选作品已变化，请刷新。");
        if(UsesBangumiCatalog(hit.Provider)&&BangumiFor(route.Show) is int subject&&
           hit.Link!=subject.ToString(System.Globalization.CultureInfo.InvariantCulture))
            throw new InvalidDataException("所选作品和 Bangumi 编号不一致。");
        var (detail,work)=PublicDetail(hit);
        try{
            string body;
            var apiProfile=AnimeFlowProfiles.UpstreamLayouts.GetValueOrDefault(hit.Provider);
            if(alternatives!=null&&reader!=null)body=await reader(detail,token).ConfigureAwait(false);
            else if(apiProfile?.ChapterUrl.Length>0){
                using var client=new HttpClient(new WatchHandler(this,()=>token.ThrowIfCancellationRequested())){Timeout=Timeout.InfiniteTimeSpan};
                using var limit=CancellationTokenSource.CreateLinkedTokenSource(token);
                limit.CancelAfter(TimeSpan.FromSeconds(30));
                body=await ReadDetailAsync(client,hit,apiProfile,limit.Token).ConfigureAwait(false);
            }else if(reader!=null)body=await reader(detail,token).ConfigureAwait(false);
            else{
                using var client=new HttpClient(new WatchHandler(this,()=>token.ThrowIfCancellationRequested())){Timeout=Timeout.InfiniteTimeSpan};
                using var limit=CancellationTokenSource.CreateLinkedTokenSource(token);
                limit.CancelAfter(TimeSpan.FromSeconds(30));
                body=await ReadLookupAsync(client,detail,false,limit.Token).ConfigureAwait(false);
            }
            if(alternatives!=null){
                var slotsByNumber=new Dictionary<(int Line,int Episode),int>();
                var pack=ReadPublicEpisodes(hit,body,slotsByNumber);
                var pages=new Dictionary<(string Line,int Episode),string>();
                var selectedPages=new Dictionary<(string Line,int Episode),string>();
                if(AnimeFlowProfiles.HasEpisodePages(hit.Provider))
                    _=AnimeFlowProfiles.ReadChapters(AnimeFlowProfiles.UpstreamLayouts[hit.Provider],hit,body,pages);
                if(hit.Provider=="xfdmnext")
                    _=AnimeFlowProfiles.ReadChapters(AnimeFlowProfiles.UpstreamLayouts[hit.Provider],hit,body,selectedPages,explicitLine:true);
                int ep=route.Original>0?route.Original:route.Episode;
                var rule=CurrentEdition(route.Show,route.Season);
                foreach(var candidate in pack.Lines.Where(x=>x.Episodes.Contains(ep))
                    .OrderBy(x=>InspectionRank(PlaybackMark(hit,x.Name))).ThenByDescending(x=>x.Name==route.Line)){
                    if(PlaybackLineBlocklist.Listed(route.Source,candidate.Name))continue;
                    var mark=PlaybackMark(hit,candidate.Name);
                    if(!rule.Accepts(mark)||(timingOnly?!TimingReference(route.Source,mark):!CanStageLine(route.Source,mark)))continue;
                    Uri? targetPage=null;
                    if(candidate.Name!=route.Line&&selectedPages.TryGetValue((candidate.Name,ep),out var chosen))Uri.TryCreate(chosen,UriKind.Absolute,out targetPage);
                    else if(pages.TryGetValue((candidate.Name,ep),out var link))Uri.TryCreate(link,UriKind.Absolute,out targetPage);
                    else if(SupportsFlowPage(hit.Provider))targetPage=ResolveFlowPage(hit,body,route with{Line=candidate.Name});
                    else if(PlayLine.Match(candidate.Name) is {Success:true} part&&int.TryParse(part.Groups[1].Value,out int index)&&
                            slotsByNumber.TryGetValue((index,ep),out int position))
                        targetPage=new Uri(detail,$"/vodplay/{work}-{index}-{position}.html");
                    if(targetPage is {Scheme:"https",UserInfo:"",IsDefaultPort:true}&&!alternatives.Any(x=>x.Page==targetPage))
                        alternatives.Add((candidate.Name,targetPage));
                }
                if(alternatives.Count==0)throw new InvalidDataException("没有本集可用的已核实线路。");
                return alternatives[0].Page;
            }
            if(AnimeFlowProfiles.HasEpisodePages(hit.Provider)){
                var links=new Dictionary<(string Line,int Episode),string>();
                _=AnimeFlowProfiles.ReadChapters(AnimeFlowProfiles.UpstreamLayouts[hit.Provider],hit,body,links,explicitLine:true);
                var number=route.Original>0?route.Original:route.Episode;
                if(!links.TryGetValue((route.Line,number),out var target)||!Uri.TryCreate(target,UriKind.Absolute,out var apiPage)||
                   apiPage.Scheme!="https"||apiPage.UserInfo!="")throw new InvalidDataException("未找到所选线路及集号对应的播放页。");
                return apiPage;
            }
            if(SupportsFlowPage(hit.Provider))return ResolveFlowPage(hit,body,route);
            var slots=new Dictionary<(int Line,int Episode),int>();
            _=ReadPublicEpisodes(hit,body,slots);
            if(!slots.TryGetValue((line,route.Original>0?route.Original:route.Episode),out int slot))
                throw new InvalidDataException("作品页没有该线路和可见集号，未推算播放地址。");
            var page=new Uri(detail,$"/vodplay/{work}-{line}-{slot}.html");
            if(!DetailChapter.IsMatch(page.AbsolutePath))throw new InvalidDataException("播放地址不在允许范围内。");
            return page;
        }catch(OperationCanceledException)when(!token.IsCancellationRequested){
            throw new TimeoutException("作品页读取超时，未重试。");
        }
    }

    public Task<string> ReceivePlayAsync(SourceRoute route,PlayMedia media,IProgress<string>? progress,CancellationToken token)=>
        ReceivePlayCoreAsync(route,media,progress,token,null);
    internal async Task<string> ReceivePlayCoreAsync(SourceRoute route,PlayMedia media,IProgress<string>? progress,CancellationToken token,
        Func<HttpMessageHandler>? transport){
        PlaybackLineBlocklist.Check(route.Source,route.Line);
        ShelfStopped();
        if(!SourceDownloadAllowed(route.Source))throw new InvalidOperationException("请先在来源与分集勾选该来源的「允许下载」。");
        if(!SupportsPlayPage(route.Source)||route.Attachment)throw new InvalidOperationException("此来源不通过播放页接收。");
        if(media.Method!="GET"&&media.Body==null)throw new InvalidDataException("POST 播放清单缺少已捕获的正文。");
        if(!SourceRoutes(route.Show,route.Season).Contains(route))
            throw new InvalidOperationException("线路已变化，请重新解析。");
        if(!CanWatch(PlaybackMark(route))||!CurrentEdition(route.Show,route.Season).Accepts(PlaybackMark(route)))
            throw new InvalidOperationException("该线路未确认字幕版本或不符合本季要求，未接收。");
        var owner=ShelfShow(route.Show,route.Season);
        if(!owner.Tracking||!owner.Download)throw new InvalidOperationException("此番尚未同时开启追踪与下载。");
        if(Intakes().Any(j=>j.Show==route.Show&&j.Season==route.Season&&j.Episode==route.Episode))
            throw new InvalidOperationException("本集已有接收任务。");
        var binding=BangumiFor(route.Show);
        int subject=binding??0;
        var plan=new PublicVodShelf.Plan(ManualFolders(),route.Show,subject,route.Season,route.Episode,ManualName(owner),route);
        plan.PrepareOutput();
        string dest=plan.Output;
        var encoder=ConfiguredEncoder();
        if(encoder==null||!EnvironmentCheck.Pair(encoder))throw new InvalidOperationException("请先配置媒体工具。");
        var guard=ManualTransferGuard(route,media,encoder,binding,true,token);
        progress?.Report($"正在下载 {route.Title} 第 {route.Episode} 话 · {media.Url.Host}");
        var source=await plan.Acquire(cache=>DirectMedia.DownloadAsync(media,cache,encoder,progress,token,guard,transport,programme:true),
            guard,token,encoder,p=>InspectManualPlayback(p,encoder,route.Source,route.Line,route.Title,route.Episode,token,progress)).ConfigureAwait(false);
        guard();
        var tails=Intakes().Where(x=>x.Show==route.Show&&x.Season==route.Season&&x.State=="ready")
            .Select(x=>(x.Tail,x.TailHash)).Distinct().Take(2).ToArray();
        var chosen=await AutomaticTail.SelectAsync("",tails,encoder,token).ConfigureAwait(false);
        guard();
        progress?.Report($"已核验正片，正在拼接 {route.Title} 第 {route.Episode} 话…");
        var rendered=await plan.Stage(source,encoder,token,chosen).ConfigureAwait(false);
        guard();
        string digest;
        using(var stream=File.OpenRead(rendered))digest=Convert.ToHexString(await SHA256.HashDataAsync(stream,token));
        if(PublicVodShelf.LocalEpisodes(route.Show,subject,route.Season,token).Contains(route.Episode))
            throw new IOException("同集已存在，未覆盖。");
        guard();
        plan.Publish(rendered,new(null,route.Source,route.Show,subject,route.Season,route.Episode,route.Title,new FileInfo(rendered).Length,digest));
        Event("PLAY_RENDER",$"{route.Show} S{route.Season} E{route.Episode} · {route.Provider} · {digest}");
        return dest;
    }
}


