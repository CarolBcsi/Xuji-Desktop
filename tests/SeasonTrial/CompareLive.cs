using Xuji.Core;
using Xuji.Desktop;

internal static partial class Trial {
    // One real reception in a fresh, download-only store. No account or credential input.
    static async Task CompareLive(int id,int episode,string encoder,string[] sources,CancellationToken ct){
        Require(EnvironmentCheck.Pair(encoder),"媒体工具不可用");
        var home=Directory.CreateTempSubdirectory("Xuji-WatchLive-").FullName;
        RuntimePaths.TestDirectory=home;
        Require(TrackedLocalFiles.Locate()==null,"请从独立测试目录启动，以免读取用户的素材目录");
        Log($"隔离测试 {home} · Bangumi {id} · E{episode}");
        var verified=await JapanSeason.VerifyAsync(id,ct);
        Require(verified.IsJapan&&verified.Entry.Id==id,"日本出品未核实");
        using var db=new Store(RuntimePaths.Database);
        db.SaveBangumiCalendar([verified.Entry]);
        var show=db.TrackBangumi(verified.Entry);
        var owner=db.Shows().Single();
        if(owner.Upload)db.SetPermission(show,"upload",false);
        if(!owner.Download)db.SetPermission(show,"download",true);
        Require(db.Shows().Single() is {Upload:false,Download:true},"只允许接收");
        var season=Math.Max(1,SourceMatching.Parse(verified.Entry.Chinese).Season);
        Log($"{verified.Entry.Chinese} · {verified.Country} · S{season} · {SourceNetwork.Mode}");
        db.ConfigureEncoder(encoder);
        db.RefreshAnimeFlowDirectory(AnimeFlowUpstreamTracker.BundledSources());
        db.ApplyPreferredSourceOrder();
        foreach(var source in db.SourceProviders()){
            bool requested=sources.Length==0?source.Id=="FSDM"||source.Name is "xfdmnext" or "girigiri愛動漫" or "AGE动漫" or "七色动漫":
                sources.Contains(source.Name);
            if(requested&&!source.Enabled)db.EnableSource(source.Id,true);
            if(source.DownloadAllowed!=requested)db.SetSourceDownload(source.Id,requested);
        }
        var sheet=db.ReadSubscription(show,season,ct);
        db.ApplySubscription(db.PreviewSubscription(sheet,"只追",episode.ToString(),ct),ct);
        db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));
        db.StartDrill();
        try{
            using var cycle=CancellationTokenSource.CreateLinkedTokenSource(ct);
            cycle.CancelAfter(TimeSpan.FromMinutes(4));
            var status=new Status(s=>{Log(s);if(s.Contains("下次"))cycle.Cancel();});
            try{await OnlineWatchLoop.RunAsync(RuntimePaths.Database,status,cycle.Token,true);}
            catch(OperationCanceledException)when(!ct.IsCancellationRequested&&cycle.IsCancellationRequested){}
            var rows=db.SourceOptions(show,season).Where(r=>r.Episode==episode).ToArray();
            foreach(var row in rows){
                var mark=Store.AutomaticEdition(row.Source,EditionTags.Classify(row.Title,row.Line));
                Log($"第 {episode} 话 · {row.Provider} · {row.Line} · {mark.Language}");
            }
            Require(rows.Length>0,"没有同集已映射来源");
            var result=await db.WatchDownloadAsync("",(request,token)=>WebViewPlayResolver.ResolveAsync(request,60,token),ct,new Status(Log));
            Log(result);
            Require(db.WatchCounts()[show].Received==1&&db.Intakes().Count==0,"未接收到完整正片");
            string folder=Path.Combine(home,"watch-downloads",$"BGM{id}-S{season}-E{episode}");
            var files=Directory.EnumerateFiles(folder,"*.mp4",SearchOption.AllDirectories).ToArray();
            Require(files.Length==1,"请按接收凭据核对本集文件");
            var engine=new MediaEngine(encoder,Path.Combine(Path.GetDirectoryName(encoder)!,"ffprobe.exe"));
            var info=await engine.Probe(files[0],ct);
            Require(info.Audio&&info.Duration>20&&info.Height>=480,"媒体轨道或时长不完整");
            Log($"PASS {info.Width}×{info.Height} · {info.Duration:F3} 秒 · {new FileInfo(files[0]).Length} 字节 · 没有出片或投稿");
        }finally{db.Stop();}
    }
}
