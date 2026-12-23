using Xuji.Core;
using Xuji.Desktop;

static partial class DirectTrial {
    static async Task<string> Secondary(SourceProvider provider,SourceCandidate hit,string body,EpisodeLine[] lines,CancellationToken ct){
        if(!Store.WatchSupported(provider.Id))return "支持目录，未接播放";
        var line=lines.OrderBy(x=>Store.WatchRank(EditionTags.Classify(hit.Title,x.Name)))
            .ThenByDescending(x=>x.Name=="lzm3u8").First();
        PlaybackLineBlocklist.Check(provider.Id,line.Name);
        if(provider.Id==Store.FlowId("girigiri愛動漫")){
            if(!int.TryParse(hit.Link,out int vod)||vod<=0||!OnNetwork())return "作品编号或网络待核";
            var target=new PublicVodTarget(hit.Show,634708,vod,hit.Title,1,1,line.Name);
            var manifest=PublicVodIndex.Parse(target,System.Text.Encoding.UTF8.GetBytes(body));
            var duration=await MediaDurationProbe.GetAsync(new PlayMedia(manifest,"GET"),ct);
            return line.Name+" · 已取得媒体"+(duration is double seconds?$" · {seconds:F3} 秒":" · 时长未知");
        }
        Uri page;
        if(AnimeFlowProfiles.HasEpisodePages(provider.Name)){
            var links=new Dictionary<(string,int),string>();
            AnimeFlowProfiles.ReadChapters(provider.Profile!,hit,body,links);
            if(!links.TryGetValue((line.Name,1),out var link))return "缺分集页";
            page=new Uri(link);
        }else if(Store.SupportsFlowPage(provider.Name)){
            page=Store.ResolveFlowPage(hit,body,new SourceRoute(hit.Show,1,1,hit.Source,hit.Provider,hit.Title,"",0,false){Line=line.Name});
        }else if(provider.Name=="七色动漫"){
            var slots=new Dictionary<(int,int),int>();
            Store.ReadPublicEpisodes(hit,body,slots);
            int n=int.Parse(line.Name.Split(' ').Last());
            var (detail,work)=Store.PublicDetail(hit);
            page=new Uri(detail,$"/vodplay/{work}-{n}-{slots[(n,1)]}.html");
        }else return "分集页需核对";
        if(page is not {Scheme:"https",UserInfo:"",IsDefaultPort:true}||!OnNetwork())return "未请求";
        var media=await WebViewPlayResolver.ResolveAsync(new(hit.Source,hit.Show,1,1,page),12,ct);
        PlaybackLineBlocklist.CheckCapture(page,media);
        var secs=await MediaDurationProbe.GetAsync(media,ct);
        return line.Name+" · 已取得媒体"+(secs is double s?$" · {s:F3} 秒":" · 时长未知");
    }
}
