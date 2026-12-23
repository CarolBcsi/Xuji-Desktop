using System.Globalization;
using System.Text.Json;
using Xuji.Core;
using Xuji.Desktop;

internal static partial class Trial {
    internal static void Require(bool value,string label){
        if(!value)throw new InvalidDataException(label);
    }
    static void Log(string message)=>Console.WriteLine($"{DateTime.Now:HH:mm:ss} {message}");
    [STAThread]
    static int Main(string[] args){
        var app=new System.Windows.Application{ShutdownMode=System.Windows.ShutdownMode.OnExplicitShutdown};
        int result=2;
        app.Startup+=async (_,_)=>{
            try{result=await Run(args);}
            finally{app.Shutdown();}
        };
        app.Run();
        return result;
    }
    static async Task<int> Run(string[] args){
        try{
            if(args is ["--screen-durations",var probeTool]){
                using var deadline=new CancellationTokenSource(TimeSpan.FromMinutes(9));
                await ScreenFlow("大米星球",Path.GetFullPath(probeTool),null,deadline.Token);
                return 0;
            }
            if(args is ["--screen-flow",var source,var tool,var output]){
                using var deadline=new CancellationTokenSource(TimeSpan.FromMinutes(12));
                await ScreenFlow(source,Path.GetFullPath(tool),Path.GetFullPath(output),deadline.Token);
                return 0;
            }
            if(args is ["--watch-live",var bgm,var ep,var encoder,.. var sources]&&int.TryParse(bgm,out int show)&&
                int.TryParse(ep,out int episode)&&show>0&&episode>0){
                using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(25));
                await CompareLive(show,episode,Path.GetFullPath(encoder),sources,timeout.Token);
                return 0;
            }
            if(args.Length<4||!int.TryParse(args[1],out var subject)||subject<=0)return 2;
            var folder=Path.GetFullPath(Path.Combine(MediaLibraryPaths.TrialsOnMediaDisk,"BGM"+subject));
            MediaEngine.RejectLinks(folder);
            Directory.CreateDirectory(folder);
            using var lease=new FileStream(Path.Combine(folder,"trial.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
            var path=Path.Combine(folder,"offline.db");
            MediaEngine.RejectLinks(path);
            var ffmpeg=Path.GetFullPath(args[2]);
            Require(EnvironmentCheck.Pair(ffmpeg),"工具路径不正确");
            using var doc=JsonDocument.Parse(File.ReadAllBytes(args[3]));
            long uid=doc.RootElement.GetProperty("Uid").GetInt64();
            var previous=doc.RootElement.GetProperty("Snapshot").Deserialize<CreatorDirectory>()!;
            Require(uid>0&&previous.Pages==Math.Max(1,(previous.Videos.Length+49)/50)&&previous.Seasons.All(s=>s.Complete),"账号不完整");
            using var limit=new CancellationTokenSource(TimeSpan.FromMinutes(90));
            Console.CancelKeyPress+=(_,e)=>{limit.Cancel();e.Cancel=true;};
            Log($"Bangumi {subject} · {folder}");
            if(args[0]=="--prepare"&&args.Length is 5 or 8){
                RuntimePaths.TestDirectory=folder;
                await Prepare(subject,ffmpeg,uid,previous,args[4],limit.Token,args[5..]);
                return 0;
            }
#if STUDIO
            if(!File.Exists(path))return 2;
            if(args is ["--inspect" or "--verify-result",_,_,_]&&subject==638081){
                await InspectCreated(folder,uid,limit.Token,args[0]=="--verify-result");
                return 0;
            }
            if(args is ["--preview",_,_,_]){
                await Preview(folder,path,subject,uid,ffmpeg,previous,limit.Token);
                return 0;
            }
            if(args is [var operation,_,_,_,var grant] &&
                operation is "--publish-2" or "--publish-1" or "--follow" &&
                grant==$"--confirm-public-BGM{subject}-{operation[2..]}"){
                await Live(operation,folder,path,subject,uid,previous,limit.Token);
                return 0;
            }
#endif
            return 2;
        }catch(Exception ex){
            string safe=ex is InvalidOperationException or InvalidDataException or GpuRenderException or MediaIntegrityException?ex.Message:"";
            if(safe.Contains("://")||safe.Length>220)safe="请在本机核对相应步骤。";
            Log("STOP "+ex.GetType().Name+" "+ex.InnerException?.GetType().Name+" "+safe);
            Console.WriteLine(ex.StackTrace?.Split('\n').FirstOrDefault(s=>s.Contains("Trial."))?.Trim());
            return 1;
        }
    }
    sealed class Status(Action<string> write):IProgress<string>{
        public void Report(string value){if(!value.Contains("://"))write(value);}
    }
    static async Task Prepare(int subject,string ffmpeg,long uid,CreatorDirectory previous,string provider,CancellationToken ct,string[] caption){
        var path=RuntimePaths.Database;
        using var db=new Store(path);
        if(db.Control().Intent!="stopped")db.Stop();
        var today=DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).DateTime);
        var found=await JapanSeason.VerifyAsync(subject,ct);
        Require(found.IsJapan,"非日本或产地未确认");
        Log($"产地 {found.Country} · {found.Format} · {found.Evidence}");
        Require(found.Entry.Id==subject&&DateOnly.TryParseExact(found.Date,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var first)&&
            first.Year==today.Year&&(first.Month-1)/3==(today.Month-1)/3&&first<=today,"未核实当季首播时间");
        var title=found.Entry.Chinese;
        var dates=await TrackingCalendar.FetchAsync(subject,ct);
        Require(Enumerable.Range(1,2).All(n=>dates.Count(x=>x.Episode==n&&DateOnly.TryParse(x.Airdate,out var a)&&a<=today)==1),"前两集播出日期不明确");
        Log($"[{found.Date}] {title} · {found.Entry.Name} · 第 1、2 话均已播出");
        string show;
        if(db.Shows().Count==0){
            db.SaveBangumiCalendar([found.Entry]);
            show=db.TrackBangumi(found.Entry);
        }else show=db.Shows().Single().Id;
        Require(db.BangumiFor(show)==subject&&db.Shows().Single().Season==""&&db.NativePosts(uid).Length==0,"只允许未投新番");
        var candidate=db.UnboundSeasons().Single();
        candidate.CheckDirectory(previous);
        Log($"PASS 账号原目录没有同名合集或相关稿件 · {candidate.Title}");
        if(db.ConfiguredEncoder()!=ffmpeg)db.ConfigureEncoder(ffmpeg);
        var owner=db.Shows().Single();
        if(!owner.Download)db.SetPermission(show,"download",true);
        if(!owner.Upload)db.SetPermission(show,"upload",true);
        int season=new[]{SourceMatching.Parse(found.Entry.Name).Season,SourceMatching.Parse(found.Entry.Chinese).Season,1}.Max();
        if(!db.SourceProviders().Any(x=>x.Name==provider))db.RefreshAnimeFlowDirectory(AnimeFlowUpstreamTracker.BundledSources());
        var source=db.SourceProviders().Single(x=>x.Name==provider);
        if(!source.Enabled)db.EnableSource(source.Id,true);
        if(!source.DownloadAllowed)db.SetSourceDownload(source.Id,true);
        db.PinSource(show,season,source.Id);
        if(caption is [var detail,var line,var language]){
            using var client=new HttpClient(Store.PublicCatalogTransport());
            var body=await Store.ReadSearchAsync(client,source.Profile!,title,ct);
            var exact=Store.ReadSourceHits(source,body).Single(x=>x.Title==title);
            Require(exact.Link==detail,"搜索作品与已核实的详情地址不一致");
            db.ImportSourcePage(source.Id,show,season,body);
            var choice=db.SourceCandidates(show,season).Single(x=>x.Source==source.Id&&x.Link==detail&&x.Verdict=="精确");
            if(!choice.Bound)db.BindSource(choice,true);
            choice=db.SourceCandidates(show,season).Single(x=>x.Source==source.Id&&x.Bound);
            await db.SetPlaybackCaptionAsync(choice,line,language,ct);
            Log($"核实本季具体版本 {choice.Provider} · {line} · {language}");
        }
        var sheet=db.ReadSubscription(show,season,ct);
        if(sheet.Rule!=EpisodeRule.Parse("只追","1-2"))db.ApplySubscription(db.PreviewSubscription(sheet,"只追","1-2",ct),ct);
        Require(db.Subscription(show,season).Includes(1)&&db.Subscription(show,season).Includes(2)&&!db.Subscription(show,season).Includes(3),"范围错误");
        if(db.Dispatch().Mode!=WorkMode.Prepare)db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));
        Require(db.GetRenderPreferences().Route==RenderRoute.Nvenc,"只允许显卡出片");
        db.StartDrill();
        try{
            var generation=db.Control().Generation;
            using var cycle=CancellationTokenSource.CreateLinkedTokenSource(ct);
            cycle.CancelAfter(TimeSpan.FromMinutes(3));
            var log=new Status(s=>{Log(s);if(s.Contains("下次"))cycle.Cancel();});
            try{await OnlineWatchLoop.RunAsync(path,log,cycle.Token,true);}
            catch(OperationCanceledException)when(!ct.IsCancellationRequested&&cycle.IsCancellationRequested){}
            var routes=db.SourceRoutes(show,season);
            Log($"来源 {provider} · 分集总数 {routes.Length}");
            foreach(var hit in db.SourceCandidates(show,season))Log($"{hit.Provider} {hit.Title} {hit.Binding} {hit.Verdict}");
            foreach(var route in routes.Where(r=>r.Episode is 1 or 2))Log($"第 {route.Episode} 话 · {route.Line} · {route.Title}");
            Require(Enumerable.Range(1,2).All(n=>routes.Any(x=>x.Episode==n&&x.Source==source.Id)),"需要同一来源的两集");
            var status=new Status(Log);
            for(int i=0;i<2&&db.Intakes().Count<2;i++){
                var before=db.Intakes().Count;
                var why=await db.WatchDownloadAsync("",(request,token)=>WebViewPlayResolver.ResolveAsync(request,60,token),ct,status);
                Log(why);
                Require(db.Intakes().Count==before+1,"该集未取得可接力的完整正片");
            }
            var jobs=db.Intakes().OrderByDescending(j=>j.Episode).ToArray();
            Require(jobs.Select(j=>j.Episode).SequenceEqual([2,1])&&jobs.All(j=>!j.Bind&&j.Show==show&&j.Season==season),"仅匹配第 1、2 话");
            for(int i=0;i<2&&db.Intakes().Any(j=>j.State!="ready");i++)
                Require(await db.ProcessIntake(ct,generation),"接收未完成");
            foreach(var job in db.Intakes()){
                var media=await new MediaEngine(ffmpeg,Path.Combine(Path.GetDirectoryName(ffmpeg)!,"ffprobe.exe")).Probe(job.Local,ct);
                Require(media.Audio&&media.Height>=480&&media.Duration>45&&job.State=="ready","音视频或接收未通过");
                Log($"原件 第 {job.Episode} 话 · {media.Width}×{media.Height} · {media.Duration:F3}s · {new FileInfo(job.Local).Length} 字节 · {job.Local}");
            }
            for(int i=0;i<2&&db.RenderJobs().Any(j=>j.State=="queued");i++){
                Require(db.RenderJobs().All(j=>db.PreferencesForRender(j.Id).Route==RenderRoute.Nvenc),"未使用显卡");
                Require(await RenderQueueRunner.RunOne(path,ct,generation),"出片未完成");
                foreach(var r in db.RenderJobs())Log($"#{r.Id} {r.State} {r.Error}");
            }
            foreach(var r in db.RenderJobs()){
                Require(r.State=="completed","出片未通过 "+r.Error);
                var proof=JsonSerializer.Deserialize<RenderEvidence>(r.Evidence)!;
                Require(proof.Route==RenderRoute.Nvenc&&proof.RouteDetail.Contains("NVENC"),"显卡凭据不符");
                Log($"成片 {proof.Output} · {proof.Media.Duration:F3}s · {proof.RouteDetail} · {proof.Integrity}");
            }
            Require(db.FirstSeasonItem(show,uid,ct)?.Episode==2&&db.FirstSeasonItem(show,uid,ct,true)?.Episode==1,"首集顺序不符");
            Log("PASS 两集原片、显卡成片、首投凭据与倒序排序。没有调用投稿或建集。");
        }finally{db.Stop();}
    }
}
