using Xuji.Core;
using Xuji.Desktop;

internal static partial class Trial {
    // QA only. Isolated network profile, a single fixed episode and no creator credentials.
    static async Task ScreenFlow(string source,string ffmpeg,string? output,CancellationToken ct){
        const string title="冷淡的佐藤同学只对我撒娇";
        Require(source is "量子资源网" or "大米星球" or "次元城" or "milimili","来源不在本次测试范围");
        Require(EnvironmentCheck.Pair(ffmpeg),"无法探测媒体");
        RuntimePaths.TestDirectory=Directory.CreateTempSubdirectory("xuji-screen-").FullName;
        using var db=new Store(RuntimePaths.Database);
        Require(db.Control().Intent=="stopped","测试库未停止");
        db.RefreshAnimeFlowDirectory(AnimeFlowUpstreamTracker.BundledSources());
        var p=db.SourceProviders().Single(s=>s.Name==source);
        Require(!db.SourceDownloadAllowed(p.Id),"非双源不应默认获权");
        using var client=new HttpClient(Store.PublicCatalogTransport()){Timeout=TimeSpan.FromSeconds(30)};
        Log($"{p.Name} · {title} 第 1 话 · 隔离验片 · 未启用正式下载");
        var body=await Store.ReadSearchAsync(client,p.Profile!,title,ct);
        var exact=Store.ReadSourceHits(p,body).Single(x=>x.Title==title&&(!Store.UsesBangumiCatalog(p.Name)||x.Link=="634708"));
        var hit=new SourceCandidate("TestShow",1,p.Id,p.Name,title,exact.Link,"精确",true);
        var detail=await Store.ReadDetailAsync(client,hit,p.Profile!,ct);
        var pack=Store.ReadPublicEpisodes(hit,detail);
        var links=new Dictionary<(string Line,int Episode),string>();
        if(AnimeFlowProfiles.HasEpisodePages(p.Name))_=AnimeFlowProfiles.ReadChapters(p.Profile!,hit,detail,links);
        var reference=EpisodeDurationConsensus.Evaluate([new("FSDM",1420.084911),new("xfdmnext",1420.044578)]);
        if(output==null){
            Require(source=="大米星球","仅核对余下大米线路");
            var seen=new HashSet<Uri>();
            foreach(var other in pack.Lines.Where(l=>l.Name!="极速蓝光-R"&&l.Episodes.Contains(1))){
                PlaybackLineBlocklist.Check(p.Id,other.Name);
                var request=new SourceRoute(hit.Show,1,1,p.Id,p.Name,title,"",0,false){Line=other.Name};
                var url=Store.ResolveFlowPage(hit,detail,request);
                if(!seen.Add(url))continue;
                try{
                    Log($"查看 {p.Name} · {other.Name} · 只比时长");
                    var resolved=await WebViewPlayResolver.ResolveAsync(new(p.Id,hit.Show,1,1,url),25,ct);
                    PlaybackLineBlocklist.CheckCapture(url,resolved);
                    var len=await MediaDurationProbe.GetAsync(resolved,ct);
                    Log(len is {} measured?$"{other.Name} · {measured:F3} 秒 · "+(reference.Outlier(measured)?"时长异常，排除":"接近参考，广告待核"):$"{other.Name} · 无可靠时长");
                }catch(TimeoutException){Log(other.Name+" · 普通超时");}
                catch(InvalidOperationException ex)when(ex.Message.Contains("HTTP 404")||ex.Message.Contains("HTTP 500")){
                    Log(other.Name+" · 页面或媒体不可用");
                }
                await Task.Delay(1300,ct);
            }
            Require(db.Control().Intent=="stopped"&&!db.SourceDownloadAllowed(p.Id),"权限变化");
            Log("完成其它线路时长检查，无媒体文件落盘，未授权下载。");
            return;
        }
        var line=pack.Lines.Where(l=>l.Episodes.Contains(1))
            .OrderByDescending(l=>l.Name is "lzm3u8" or "极速蓝光-s").First();
        PlaybackLineBlocklist.Check(p.Id,line.Name);
        var route=new SourceRoute(hit.Show,1,1,p.Id,p.Name,title,"",0,false){Line=line.Name};
        var page=links.TryGetValue((line.Name,1),out var uri)?new Uri(uri):Store.ResolveFlowPage(hit,detail,route);
        Log($"{p.Name} · 同名唯一 · {pack.Lines.Length} 线 · 核对 {line.Name} · {page.Host}");
        var media=await WebViewPlayResolver.ResolveAsync(new(p.Id,hit.Show,1,1,page),45,ct);
        PlaybackLineBlocklist.CheckCapture(page,media);
        Log($"{p.Name} · 播放器返回 {media.Method} · 有清单正文 {media.Body!=null}");
        var seconds=await MediaDurationProbe.GetAsync(media,ct);
        Require(seconds.HasValue,"无法测得时长，跳过本条");
        Log($"{p.Name} · {line.Name} · {seconds:F3} 秒 · 双源基准 {reference.Reference:F3} 秒");
        Require(!reference.Outlier(seconds!.Value),"偏离同集参考，跳过本条。不凭时长认定广告。");
        var folder=Path.Combine(output,p.Id);
        MediaEngine.RejectLinks(folder);
        Require(!Directory.Exists(folder),"已存在测试样片目录");
        Directory.CreateDirectory(folder);
        var file=await DirectMedia.DownloadAsync(media,folder,ffmpeg,new Status(Log),ct);
        var info=await new MediaEngine(ffmpeg,Path.Combine(Path.GetDirectoryName(ffmpeg)!,"ffprobe.exe")).Probe(file,ct);
        Require(info.Audio&&info.Height>=480&&!reference.Outlier(info.Duration)&&info.Duration>0,"样片轨道或时长不合格");
        Require(db.Control().Intent=="stopped"&&!db.SourceDownloadAllowed(p.Id),"不应修改下载许可");
        Log($"SAMPLE {p.Name} · {line.Name} · {info.Width}×{info.Height} · {info.Duration:F3} 秒 · {new FileInfo(file).Length} 字节 · 未出片、未投稿");
    }
}
