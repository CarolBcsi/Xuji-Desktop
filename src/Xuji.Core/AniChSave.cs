namespace Xuji.Core;

public static partial class AniChLineCheck {
    // Explicit, one-off save from the selected line. Never enroll a show or change automatic policy.
    public static bool IsPolicyMessage(string message)=>
        message is Store.AniChGrantNeeded or Store.AniChGrantChanged or PlaybackLineBlocklist.Rejected;
    public static void RequireDownload(AniChLine line){
        using var db=new Store(RuntimePaths.Database);
        _=db.AniChTransferGuard(line,default);
    }
    public static Task<string> SaveAsync(AniChLine line,string folder,CancellationToken token)=>
        SaveCheckedAsync(line,folder,token,Store.AniChTransport);
    internal static Task<string> SaveSelectedAsync(long id,AniChLine line,string folder,CancellationToken token)=>
        SaveCheckedAsync(line,folder,token,Store.AniChTransport,workId:id);
    internal static Task<string> SaveCoreAsync(AniChLine line,string folder,string encoder,CancellationToken token){
        if(RuntimePaths.TestDirectory==null)throw new InvalidOperationException("仅限隔离演练。");
        return SaveCheckedAsync(line,folder,token,Store.AniChTransport,encoder);
    }
    internal static async Task<string> SaveCheckedAsync(AniChLine line,string folder,CancellationToken token,
        Func<HttpMessageHandler> transport,string? expectedEncoder=null,long workId=0){
        using var db=new Store(RuntimePaths.Database);
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(TimeSpan.FromMinutes(60));
        var encoder=db.ConfiguredEncoder();
        var guard=db.AniChTransferGuard(line,budget.Token,encoder);
        if(encoder==null||!EnvironmentCheck.Pair(encoder)||expectedEncoder!=null&&expectedEncoder!=encoder)
            throw new InvalidDataException("请先配置 FFmpeg 和 ffprobe。");
        if(line.Episode is <1 or >99999)throw new InvalidDataException("分集编号无效。");
        if(line.Media is not {} media)throw new InvalidDataException("该线路缺少可用的 HTTPS 地址。");
        HlsDownload.CheckAddress(media);
        if(db.ManualFolders(folder) is {} folders){
            if(string.IsNullOrWhiteSpace(line.WorkTitle))throw new InvalidDataException("请先选定 AniCh 作品。");
            string show=workId>0?"anich-"+workId.ToString(System.Globalization.CultureInfo.InvariantCulture):"anich-name-"+line.WorkTitle;
            var plan=new PublicVodShelf.Plan(folders,show,0,1,(int)line.Episode,db.AniChName(line.WorkTitle),
                Store.AniChBinding(line.WorkTitle,line));
            return await plan.Acquire(cache=>DirectMedia.DownloadAsync(media,cache,encoder,null,budget.Token,guard,transport,programme:true),
                guard,budget.Token,encoder,p=>db.InspectManualPlayback(p,encoder,"AniCh",line.StableAdLine,line.WorkTitle,(int)line.Episode,budget.Token)).ConfigureAwait(false);
        }
        var parent=ShelfFiles.Folder(folder);
        string sub=Path.Combine(parent,"AniCh-E"+line.Episode.ToString("D3"));
        MediaEngine.RejectLinks(sub);
        var file=await DirectMedia.DownloadAsync(media,sub,encoder,null,budget.Token,guard,transport,programme:true).ConfigureAwait(false);
        guard();
        await db.InspectManualPlayback(file,encoder,"AniCh",line.StableAdLine,line.WorkTitle,(int)line.Episode,budget.Token).ConfigureAwait(false);
        guard();
        if(line.WorkTitle=="")return file;
        var season=SourceMatching.Parse(line.WorkTitle).Season;
        return EpisodeFile.Publish(file,parent,EpisodeFile.Name(line.WorkTitle,season,line.Episode,"AniCh",
            line.Source+" #"+line.LineIndex,line.Caption+" "+line.Type));
    }
}
