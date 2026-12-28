using System.Net;
using System.Text;

namespace Xuji.Core;

// One desktop selection. The catalogue and its playlist may be inspected
// without granting video transfer or changing the stored episode mapping.
internal sealed record GiriPlayback(SourceRoute Route,PublicVodTarget Target,Uri Manifest,string Language,
    double Seconds,bool CanSave,long Generation,long Policy);

public sealed partial class Store {
    internal static bool IsGiriEpisode(SourceRoute route)=>route.Source==PublicIndexSource&&
        route is {Provider:"girigiri愛動漫",Attachment:false,Episode:>0 and <=99999,Original:>0 and <=99999};

    void CheckGiriSelection(SourceRoute route,PublicVodTarget target,long generation,long policy){
        PlaybackLineBlocklist.Check(route.Source,target.Line);
        var owner=ShelfShow(route.Show,route.Season);
        if(!IsGiriEpisode(route)||Control()!=("stopped",generation)||SourcePolicyEpoch()!=policy||
            !WatchAllowed(owner,target.Subject,route.Season)||IsReviewBlocked(route.Show,route.Season,route.Episode)||
            Provider(route.Source).Profile!=AnimeFlowProfiles.OfflineLayout(route.Provider)||
            !SourceRoutes(route.Show,route.Season).Contains(route)||
            (WatchTarget(route,target.Subject) with{Line=target.Line})!=target||
            FeedPauses().Any(p=>p.Source==route.Source||p.Host is "m3u8.girigirilove.com" or "akua.girigirilove.com"))
            throw new InvalidOperationException("来源暂停，或所选作品、分集、线路与运行状态已变化，请重新核对。");
    }

    internal async Task<GiriPlayback> ResolveGiriPlaybackAsync(SourceRoute route,CancellationToken ct,
        HttpMessageHandler? transport=null){
        using var client=new HttpClient(transport??new SourceNetwork()){Timeout=TimeSpan.FromSeconds(16)};
        ct.ThrowIfCancellationRequested();
        ShelfStopped();
        if(!IsGiriEpisode(route)||BangumiFor(route.Show) is not int subject||subject<=0)
            throw new InvalidOperationException("请选择已关联 Bangumi 的 girigiri 正片分集。");
        var generation=Control().Generation;
        var policy=SourcePolicyEpoch();
        var target=WatchTarget(route,subject);
        var hit=AutoBindingChoice(route.Show,route.Season,route.Source);
        var (detail,_)=PublicDetail(hit);
        void Guard(){
            ct.ThrowIfCancellationRequested();
            CheckGiriSelection(route,target,generation,policy);
        }
        // PublicVodIndex applies the exact work, title, episode and manifest
        // checks. Use the same response for ranking, without a second lookup.
        async Task<byte[]> Read(Uri address,int limit){
            Guard();
            using var request=new HttpRequestMessage(HttpMethod.Get,address);
            request.Headers.UserAgent.ParseAdd("Xuji/0.52");
            if(address==detail)request.Headers.Accept.ParseAdd("application/json");
            using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct).ConfigureAwait(false);
            if(response.StatusCode!=HttpStatusCode.OK||response.RequestMessage?.RequestUri!=address||
                response.Headers.Location!=null||response.Headers.Contains("Set-Cookie")||
                response.Content.Headers.ContentRange!=null||response.Content.Headers.ContentEncoding.Count!=0||
                response.Content.Headers.ContentType?.MediaType=="text/html")
                throw new InvalidDataException($"girigiri 公开接口不可用（HTTP {(int)response.StatusCode}），已停止解析。");
            await response.Content.LoadIntoBufferAsync(limit,ct).ConfigureAwait(false);
            var bytes=await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            Guard();
            return bytes;
        }
        var utf8=new UTF8Encoding(false,true);
        var body=await Read(detail,4*1024*1024).ConfigureAwait(false);
        var pack=PlaybackLineBlocklist.Filter(ReadGiriEpisodes(hit,utf8.GetString(body).TrimStart('\uFEFF')));
        var rule=CurrentEdition(route.Show,route.Season);
        var chosen=pack.Lines.Where(l=>l.Episodes.Contains(route.Original))
            .Select(l=>(l.Name,Mark:PlaybackMark(hit,l.Name)))
            .Where(x=>CanWatch(x.Mark)&&rule.Accepts(x.Mark))
            .OrderBy(x=>WatchRank(x.Mark)).ThenByDescending(x=>x.Name.Equals("chs",StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(x=>x.Name==route.Line).FirstOrDefault();
        if(chosen.Mark==null)throw new InvalidDataException("本集没有符合字幕要求的可用线路。");
        target=target with{Line=chosen.Name};
        var manifest=PublicVodIndex.Parse(target,body);
        var playlist=await Read(manifest,1024*1024).ConfigureAwait(false);
        var list=PublicVodPlaylist.Parse(manifest,utf8.GetString(playlist).TrimStart('\uFEFF'));
        Guard();
        if(rule!=CurrentEdition(route.Show,route.Season)||PlaybackMark(hit,target.Line)!=chosen.Mark)
            throw new InvalidOperationException("字幕版本已变化，请重新解析。");
        bool allowed=SourceDownloadAllowed(route.Source)&&ShelfShow(route.Show,route.Season).Download&&
            CanWatch(EditionTags.Classify(target.Title,target.Line));
        return new(route,target,manifest,chosen.Mark.Language,list.Seconds,allowed,generation,policy);
    }

    internal async Task<string> SaveGiriEpisodeAsync(GiriPlayback selection,string folder,
        IProgress<string>? progress,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        var route=selection.Route;
        var target=selection.Target;
        if(!selection.CanSave||!SourceDownloadAllowed(route.Source))
            throw new InvalidOperationException("该来源或番剧未允许下载，本次仅核对播放清单。");
        void Validate(){
            CheckGiriSelection(route,target,selection.Generation,selection.Policy);
            var mark=PlaybackMark(route,target.Line);
            if(!CanWatch(mark)||mark.Language!=selection.Language||!CurrentEdition(route.Show,route.Season).Accepts(mark))
                throw new InvalidOperationException("字幕版本已变化，请重新解析。");
        }
        Validate();
        if(ConfiguredEncoder() is not {} encoder||!EnvironmentCheck.Pair(encoder))
            throw new InvalidOperationException("请先配置 FFmpeg 和 ffprobe。");
        var transfer=ManualTransferGuard(route,new(selection.Manifest,"GET"),encoder,target.Subject,false,ct);
        var gate=new object();
        void Guard(){
            lock(gate){
                transfer();
                Validate();
            }
        }
        // Re-resolve on the dedicated download path, never trust a desktop-supplied URI.
        Task<string> Download(string cache)=>PublicVodDownload.DownloadAsync(target,cache,encoder,progress,ct,Guard);
        if(ManualFolders(folder) is {} folders){
            var owner=ShelfShow(route.Show,route.Season);
            var plan=new PublicVodShelf.Plan(folders,route.Show,target.Subject,route.Season,route.Episode,ManualName(owner),target);
            return await plan.Acquire(Download,Guard,ct,encoder,p=>InspectManualPlayback(p,encoder,route.Source,target.Line,route.Title,route.Episode,ct,progress)).ConfigureAwait(false);
        }
        string parent=ShelfFiles.Folder(folder);
        string path=await Download(Path.Combine(parent,$"{route.Source}-S{route.Season:D2}E{route.Episode:D3}")).ConfigureAwait(false);
        Guard();
        await InspectManualPlayback(path,encoder,route.Source,target.Line,route.Title,route.Episode,ct,progress).ConfigureAwait(false);
        Guard();
        return EpisodeFile.Publish(path,parent,EpisodeFile.Name(route.Title,route.Season,route.Episode,route.Provider,target.Line));
    }
}
