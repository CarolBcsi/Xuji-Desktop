using System.Text.Json;

namespace Xuji.Core;

public sealed partial class Store {
    // Repair only an unconsumed, machine-received original. The receipt and the
    // original are rolled back together if the local library transaction fails.
    internal async Task<bool> NormalizeReceiptTiming(string show,int season,int episode,int segments,double seconds,
        IProgress<string>? progress,CancellationToken ct){
        ShelfStopped();
        var prior=ReadWatch(show,season,episode)??throw new InvalidDataException("本集没有下载凭据。");
        var owner=ShelfShow(show,season);
        var folders=MediaLibraryPaths.Read();
        var title=string.IsNullOrWhiteSpace(owner.Local)?owner.Site:owner.Local;
        var raw=MediaLibraryPaths.EpisodePath(folders.Download,title,episode);
        var output=MediaLibraryPaths.EpisodePath(folders.Output,title,episode);
        var encoder=ConfiguredEncoder()??throw new InvalidOperationException("请先设置媒体工具。");
        var control=Control();
        void Guard(){
            ct.ThrowIfCancellationRequested();
            if(Control()!=control||MediaLibraryPaths.Read()!=folders||prior.Route.Show!=show||prior.Route.Season!=season||
               prior.Route.Episode!=episode||prior.Source!=raw||prior.Subject!=BangumiFor(show)||prior.Route.Source!="AniCh"||
               prior.Gap.Site!="AniCh"||ReadWatch(show,season,episode)!=prior||ShelfShow(show,season)!=owner||
               Intakes().Any(x=>x.Show==show&&x.Season==season&&x.Episode==episode)||LocalEpisodeRender.Occupied(raw,output))
                throw new InvalidDataException("来源、接收状态或成片已变化，保留原文件。");
        }
        Guard();
        using var original=new FileStream(raw,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
        if(original.Length!=prior.Size||await MirrorHash(original,ct).ConfigureAwait(false)!=prior.Digest)
            throw new InvalidDataException("正片已变化，保留原文件。");
        string basename=Path.Combine(MediaLibraryPaths.PrepareFolder(Path.Combine(folders.Download,".序集工作区","时间校准")),Guid.NewGuid().ToString("N"));
        string stage=basename+".mp4",old=basename+".previous";
        bool moved=false;
        try{
            if(!await HlsTimestampRepair.NormalizeAsync(encoder,raw,stage,seconds,segments,progress,ct).ConfigureAwait(false))
                return false;
            WatchReceipt next;
            // ReplaceFile needs write access to the replacement file on Windows.
            using(var pinned=File.OpenRead(stage))
                next=prior with{Size=pinned.Length,Digest=await MirrorHash(pinned,ct).ConfigureAwait(false)};
            Atomic(()=>{
                Guard();
                using var update=Cmd("UPDATE watch_play SET receipt=$0 WHERE show=$1 AND season=$2 AND episode=$3 AND intake IS NULL",
                    JsonSerializer.Serialize(next),show,season,episode);
                if(update.ExecuteNonQuery()!=1)throw new InvalidOperationException("凭据已被使用。");
                Event("WATCH_TIMING",$"{title} · E{episode} · {segments} 片 · 保留压缩音画，修正拼接时间戳");
                MediaEngine.RejectLinks(raw);
                File.Replace(stage,raw,old,true);
                moved=true;
                return true;
            });
            moved=false;
            File.Delete(old);
            return true;
        }catch{
            if(moved){original.Dispose();File.Replace(old,raw,null,true);}
            throw;
        }finally{if(File.Exists(stage))File.Delete(stage);}
    }
}
