using System.Security.Cryptography;

namespace Xuji.Core;

public sealed partial class Store {
    // One aggregator line chosen by the user for one episode. Not an automatic reception.
    public Task<string> ReceiveAniChAsync(long id,string title,long episode,AniChLine line,
        IProgress<string>? progress,CancellationToken token)=>
        ReceiveAniChCoreAsync(id,title,episode,line,progress,token,null);
    internal async Task<string> ReceiveAniChCoreAsync(long id,string title,long episode,AniChLine line,
        IProgress<string>? progress,CancellationToken token,Func<HttpMessageHandler>? transport){
        ShelfStopped();
        if(!SourceDownloadAllowed("AniCh"))throw new InvalidOperationException("请先在来源与分集勾选 AniCh 的「允许下载」。");
        if(id<=0||episode is <1 or >99999||line.Episode!=0&&line.Episode!=episode||
            string.IsNullOrWhiteSpace(title)||title.Length>512||line.WorkTitle!=""&&line.WorkTitle!=title)
            throw new InvalidOperationException("作品或分集信息无效。");
        var encoder=ConfiguredEncoder();
        var guard=AniChTransferGuard(line,token,encoder);
        if(encoder==null||!EnvironmentCheck.Pair(encoder))throw new InvalidOperationException("请先配置媒体工具。");
        if(line.Media is not {} media)throw new InvalidDataException("该线路没有可用的 HTTPS 播放地址。");
        string show="anich-"+id.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var plan=new PublicVodShelf.Plan(ManualFolders(),show,0,1,(int)episode,AniChName(title),AniChBinding(title,line));
        plan.PrepareOutput();
        string dest=plan.Output;
        progress?.Report($"正在下载 {title} 第 {episode} 话 · {line.Source} · {media.Host}");
        var source=await plan.Acquire(cache=>DirectMedia.DownloadAsync(media,cache,encoder,progress,token,guard,transport,programme:true),
            guard,token,encoder,p=>InspectManualPlayback(p,encoder,"AniCh",line.StableAdLine,title,(int)episode,token,progress)).ConfigureAwait(false);
        guard();
        var tails=Intakes().Where(x=>x.State=="ready").Select(x=>(x.Tail,x.TailHash)).Distinct().Take(2).ToArray();
        var chosen=await AutomaticTail.SelectAsync("",tails,encoder,token).ConfigureAwait(false);
        progress?.Report($"已核验正片，正在拼接 {title} 第 {episode} 话…");
        guard();
        var rendered=await plan.Stage(source,encoder,token,chosen).ConfigureAwait(false);
        guard();
        string digest;
        using(var stream=File.OpenRead(rendered))digest=Convert.ToHexString(await SHA256.HashDataAsync(stream,token));
        guard();
        plan.Publish(rendered,new(null,"AniCh",show,0,1,(int)episode,title,new FileInfo(rendered).Length,digest));
        Event("ANICH_RENDER",$"{show} E{episode} · {line.Source} · {digest}");
        return dest;
    }
    internal static object AniChBinding(string title,AniChLine line)=>new{title,line.Source,line.LineIndex,line.Caption,line.Type,line.Sort};
}
