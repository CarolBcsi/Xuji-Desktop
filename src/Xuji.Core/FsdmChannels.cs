namespace Xuji.Core;

public sealed partial class Store {
    // A template is supplied by the site owner, not inferred from a playback page.
    // One verified legacy ID per channel; no cross-season reuse or replacement.
    public static string FsdmChannelAddress(FsdmFeedTarget target,string template){
        const string marker="{id}";
        if(template.Length>1900||!template.StartsWith(FsdmOrigin+"/",StringComparison.Ordinal)||
            template.Split(marker,StringSplitOptions.None).Length!=2||
            template.Replace(marker,"").IndexOfAny(['{','}','%'])>=0||
            template.Contains("/../")||template.Contains("/./"))
            throw new ArgumentException($"需要 {FsdmOrigin}/ 下的公开订阅路径，且仅含一个 {marker} 站点编号占位符。");
        string text=template.Replace(marker,target.Hit.Show);
        if(!Uri.TryCreate(text,UriKind.Absolute,out var uri)||uri.IdnHost!=FsdmHost||
            uri.AbsolutePath.StartsWith("/vod",StringComparison.OrdinalIgnoreCase)||
            uri.AbsolutePath.EndsWith(".mp4",StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("需提供频道路径，而非播放、详情或视频地址。");
        ValidateFeedAddress("FSDM",target.Hit.Show,target.Hit.Season,uri);
        return uri.AbsoluteUri;
    }
    public void SaveFsdmChannels(FsdmFeedTarget[] selected,string template,bool approve,bool downloads)=>Atomic(()=>{
        ShelfStopped();
        if(!approve||selected.Length is <1 or >120||selected.DistinctBy(x=>x.Hit.Show).Count()!=selected.Length||
           selected.DistinctBy(x=>x.Subject).Count()!=selected.Length)
            throw new InvalidOperationException("请核定 1 至 120 部不重复的原站与 Bangumi 对应关系。");
        var existing=AutoFeeds().Where(x=>x.Source=="FSDM").ToArray();
        var keys=existing.Select(x=>(x.Show,x.Season)).ToHashSet();
        // Canonical URI host is already normalized. IDs in the path are case-sensitive.
        var addresses=existing.Select(x=>x.Url).ToHashSet(StringComparer.Ordinal);
        foreach(var target in selected){
            var hit=target.Hit;
            var url=FsdmChannelAddress(target,template);
            if(LegacyFsdmDetail(hit.Show)?.AbsoluteUri!=hit.Link||!keys.Add((hit.Show,hit.Season))||!addresses.Add(url))
                throw new InvalidOperationException($"《{hit.Title}》编号冲突、已订阅或曾撤销，请使用单部入口核实。");
            SaveFsdmInTransaction(target,url,true,downloads&&target.CanDownload,false,true);
        }
        return true;
    });
}
