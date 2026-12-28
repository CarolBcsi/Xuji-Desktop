using System.Buffers.Binary;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Xuji.Core;

if(args.Length!=1)throw new ArgumentException("请传入测试用 ffmpeg.exe 路径（同目录 ffprobe.exe）。");
string tool=Path.GetFullPath(args[0]);
var root=Directory.CreateTempSubdirectory("xuji-watch-duration-").FullName;
// TrackedLocalFiles walks the application ancestors. Keep that walk in the test tree too.
var app=Directory.CreateDirectory(Path.Combine(root,"app")).FullName;
AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY",app+Path.DirectorySeparatorChar);
if(AppContext.BaseDirectory!=app+Path.DirectorySeparatorChar||TrackedLocalFiles.Locate()!=null)throw new Exception("not isolated");
using var cts=new CancellationTokenSource(TimeSpan.FromMinutes(4));
var token=cts.Token;
static void Require(bool ok,string reason){
    if(!ok)throw new Exception(reason);
}
async Task<byte[]> Sample(string name,string duration){
    var file=Path.Combine(root,name+".mp4");
    await MediaEngine.Run(tool,["-nostdin","-v","error","-n","-f","lavfi","-i","color=c=teal:s=1920x1080:r=2",
        "-f","lavfi","-i","anullsrc=cl=mono:r=16000","-t",duration,"-threads","1","-c:v","libx264",
        "-preset","ultrafast","-pix_fmt","yuv420p","-c:a","aac","-movflags","+faststart",file],token);
    return File.ReadAllBytes(file);
}
var good=await Sample("regular","100");
var wrong=await Sample("extended","118.5");

async Task Trial(string name,Dictionary<string,double> seconds,string order,string transfers,string? success,
    string traditional="",string offline="",string rejected="",string stale="",string same="",string rate="",string unknown="",bool dispute=false,int skips=0,string unlabelled="",bool repair=false,bool recover=false,ProgrammeAdState? firstAd=null,string? verified=null,
    string missingProbe="",bool restart404=false,bool firstTraditional=false,bool waitForHans=false){
    int scans=0;
    using var inspection=ProgrammeAdGuard.WithScanner((file,enc,info,ct,digest,progress)=>{
        var state=scans++==0?firstAd??ProgrammeAdState.NoEvidence:ProgrammeAdState.NoEvidence;
        return Task.FromResult(new ProgrammeAdReport(state,"模拟", (int)Math.Ceiling(info.Duration/3),
            state is ProgrammeAdState.Detected or ProgrammeAdState.Suspected?[new(32,"画面","测试广告")]:[],TimeSpan.Zero){
                Caption=firstTraditional&&scans==1?"繁中":verified??"未知"});
    });
    RuntimePaths.TestDirectory=Directory.CreateDirectory(Path.Combine(root,name)).FullName;
    string path=RuntimePaths.Database;
    var trace=new List<string>();
    var messages=new List<string>();
    using var db=new Store(path);
    bool initialReceipt=recover;
    string signature="first";
    if(recover){
        var folders=MediaLibraryPaths.ReadForEdit();
        Require(folders.Download.StartsWith(RuntimePaths.TestDirectory),"isolated download");
        MediaLibraryPaths.Save(db,folders,folders);
    }
    var entry=new BangumiEntry(123456,"星港假期","星港假期",1,2026);
    db.SaveBangumiCalendar([entry]);
    var show=db.TrackBangumi(entry);
    if(repair)db.UpsertLibraryShow(show,entry.Name,entry.Name,[],"72");
    db.ConfigureEncoder(tool);
    db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));
    db.SetPermission(show,"download",true);
    Require(!db.Shows().Single().Upload,"posting must stay disabled");
    var session=new object();
    if(repair){
        var original=new DirectoryVideo(39,"BVlocked","《星港假期》第2集",-4,"标题不符");
        var directory=new CreatorDirectory(DateTimeOffset.UtcNow,[original],[],1);
        db.IndexPublished(session,17,directory);
        db.IndexRepairPlan(session,17,directory,[new(17,show,entry.Id,1,72,2,original,72,"测试回执","标题不符","")]);
        Require(db.ReadRepair(show,1,2) is {Ready:true},"synthetic repair index");
    }
    var rice=db.SourceProviders().Single(p=>p.Name=="xfdmnext").Id;
    var age=db.SourceProviders().Single(p=>p.Name=="AGE动漫").Id;
    var sources=new Dictionary<string,string>{{"F","FSDM"},{"X","FSDM"},{"R",rice},{"A",age}};
    var search=new Dictionary<string,string>{
        ["F"]="""[{"title":"星港假期","link":"https://www.fsdm03.com/voddetail/Guard36.html"}]""",
        ["R"]="""[{"title":"星港假期","id":35}]""",
        ["A"]="""<div id="cata_video_list"><div><div><div><div>海报</div><div><h5><a href="/voddetail/41.html">星港假期</a></h5></div></div></div></div></div>"""
    };
    string Caption(string key)=>unlabelled.Contains(key)?"北斗":traditional.Contains(key)?"繁中":"简中";
    var detail=new Dictionary<string,string>{
        ["F"]="""<html><body><h1>星港假期</h1><a href="/vodplay/Guard36-1-9.html">第2话</a>"""+
            (seconds.ContainsKey("X")?"""<a href="/vodplay/Guard36-2-7.html">第2话</a>""":"")+"</body></html>",
        ["R"]=JsonSerializer.Serialize(new{id=35,title="星港假期",sources=new[]{new{name=Caption("R"),episodes=new[]{new{title="第2话",id=58}}}}}),
        ["A"]=$"""<html><head><title>星港假期 - AGE动漫</title></head><body><h1>星港假期</h1><ul class="nav nav-pills"><li><button>{Caption("A")}</button></li></ul><div class="tab-content"><div><ul><li><a href="/play/41/8/33">02</a></li></ul></div></div></body></html>"""
    };
    var pages=new Dictionary<string,string>{
        ["/vodplay/Guard36-1-9.html"]="F",["/vodplay/Guard36-2-7.html"]="X",["/anime/35/play/58"]="R",["/play/41/8/33"]="A"
    };
    if(seconds.ContainsKey("B")){
        sources["B"]=age;
        pages["/play/41/9/43"]="B";
        detail["A"]=detail["A"].Replace("</button></li></ul>","</button></li><li><button>南斗</button></li></ul>")
            .Replace("</div></div></body>","</div><div><ul><li><a href=\"/play/41/9/43\">02</a></li></ul></div></div></body>");
    }
    var live=search.Keys.Where(seconds.ContainsKey).ToArray();
    if(waitForHans)db.UseAllAdaptedSources();
    else if(verified!=null){
        db.UseAllAdaptedSources();
        foreach(var origin in db.SourceProviders().Where(p=>p.DownloadAllowed&&!live.Any(key=>sources[key]==p.Id)))
            db.SetSourceDownload(origin.Id,false);
    }
    foreach(var id in live){
        var source=sources[id];
        db.SetSourceDownload(source,true);
        Require(db.ImportSourcePage(source,show,1,search[id])==1,id+" search");
        var candidate=db.SourceCandidates(show,1).Single(x=>x.Source==source);
        Require(candidate.Verdict=="精确",id+" candidate");
        db.BindSource(candidate,true);
    }
    db.StartDrill();
    foreach(var id in live){
        var hit=db.SourceCandidates(show,1).Single(x=>x.Source==sources[id]);
        await db.RefreshOnlineEpisodesCoreAsync(hit,true,new Handler(req=>{
            Require((id=="R")== (req.Method==HttpMethod.Post),id+" detail verb");
            var text=new StringContent(detail[id],Encoding.UTF8,id=="R"?"application/json":"text/html");
            return new(HttpStatusCode.OK){Content=text};
        }),token,db.Control().Generation);
    }
    var routes=db.SourceOptions(show,1);
    Require(routes.Length==live.Length&&routes.All(r=>r.Episode==2&&r.Show==show&&r.Season==1),"same episode");
    void Date(string day)=>db.SaveProof(db.Shows().Single(),1,entry.Id,[new(2,2,day)],
        routes.Select(x=>new SourceCheck(x.Provider,"匹配","完成",1){Numbers=[2],Selected=[2],ExactTitle=x.Title,Line=x.Line}).ToArray());
    var actualPages=new Dictionary<string,Uri>();
    Task<PlayMedia> Resolve(PlayPageRequest req,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        var id=pages[req.Page.AbsolutePath];
        Require(req.Source==sources[id]&&req.Episode==2&&req.Season==1&&req.Show==show,"identity");
        trace.Add("resolve"+id);
        if(offline.Contains(id))throw PlayerPageLink.NoMedia(45);
        actualPages[id]=req.Page;
        string origin=same.Contains(id)?"mirror":id;
        return Task.FromResult(new PlayMedia(new Uri($"https://media.example.org/{origin}.mp4?sig={signature}&opaque={id}"),"GET",Page:req.Page));
    }
    HttpMessageHandler Transport()=>new Handler(req=>{
        var id=req.RequestUri!.Query[^1].ToString();
        Require(req.RequestUri.Host=="media.example.org"&&req.Headers.Referrer==actualPages[id]&&
            req.Method==HttpMethod.Get&&!req.Headers.Contains("Cookie"),"unexpected request");
        if(req.Headers.Range!=null){
            trace.Add("probe"+id);
            if(missingProbe.Contains(id))return new(HttpStatusCode.NotFound){Content=new StringContent("not found",Encoding.UTF8,"text/html")};
            if(unknown.Contains(id))return new(HttpStatusCode.OK){Content=new ByteArrayContent([])};
            if(rate.Contains(id))return new(HttpStatusCode.TooManyRequests);
            var range=req.Headers.Range.Ranges.Single();
            Require(range.From==0&&range.To==65535,"only head");
            var header=good[..Math.Min(good.Length,65536)];
            int mvhd=header.AsSpan().IndexOf("mvhd"u8);
            Require(mvhd>=0&&header[mvhd+4]==0,"faststart");
            var scale=BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(mvhd+16));
            BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(mvhd+20),checked((uint)Math.Round(seconds[id]*scale)));
            var result=new HttpResponseMessage(HttpStatusCode.PartialContent){Content=new ByteArrayContent(header)};
            result.Content.Headers.ContentRange=new(0,header.Length-1,good.Length);
            return result;
        }
        trace.Add("get"+id);
        Require(initialReceipt?id=="F":transfers.Contains(id),"unexpected full transfer "+id);
        if(!initialReceipt&&rejected.Contains(id))return new(HttpStatusCode.NotFound){Content=new StringContent("not found",Encoding.UTF8,"text/html")};
        var film=new ByteArrayContent(stale.Contains(id)?wrong:good);
        film.Headers.ContentType=new("video/mp4");
        return new(HttpStatusCode.OK){Content=film};
    });
    Task<string> Read(Uri url,CancellationToken ct)=>Task.FromResult(detail[url.Host switch{
        "www.fsdm03.com"=>"F","api.xifanacg.com"=>"R","www.agedm.io"=>"A",_=>throw new Exception("unexpected detail host")}]);
    Task<string> Tick()=>db.WatchDownloadCore("",Resolve,token,Transport,Read,new Log(messages));
    Date("2099-01-01");
    await Tick();
    Require(trace.Count==0,"future episode");
    Date("2025-01-01");
    if(waitForHans){
        var owner=db.Shows().Single();
        db.ScheduleDiscoveries(owner,entry.Id,1,["not-visited"],null);
        Require(db.PendingSimplifiedSearch(owner,entry.Id,1)>0,"隔离来源池尚有未查目录");
        string? Scalar(string sql){
            using var connection=new SqliteConnection($"Data Source={path};Pooling=False");
            connection.Open();
            using var command=connection.CreateCommand();
            command.CommandText=sql;
            return command.ExecuteScalar()?.ToString();
        }
        Require(db.PreviewDownloads(show,1) is [{WaitingSimplified:true,Candidate:""}]&&
            Scalar("SELECT count(*) FROM sqlite_master WHERE name='watch_caption_wait'")=="0",
            "预览繁中候补不启动等待时钟");
        var waiting=await Tick();
        Require(trace.Count==0&&waiting.Contains("待查简中")&&Scalar("SELECT count(*) FROM watch_retry")=="0",
            "未查完的简中目录先等候，不按下载失败退避");
        var started=Scalar("SELECT started FROM watch_caption_wait");
        await Tick();
        Require(started!=null&&Scalar("SELECT started FROM watch_caption_wait")==started,"多次检查不重置等候时间");
        Scalar($"UPDATE watch_caption_wait SET started={DateTimeOffset.UtcNow.AddMinutes(-Store.CaptionWaitMinutes-1).UtcTicks}");
        using var reopened=new Store(path);
        Require(reopened.PreviewDownloads(show,1) is [{WaitingSimplified:false,Candidate.Length:>0}],
            "独立重开后繁中候补按期可用");
    }
    if(recover){
        await Tick();
        string file=MediaLibraryPaths.EpisodePath(MediaLibraryPaths.Read().Download,entry.Name,2);
        Require(File.Exists(file)&&trace.Contains("getF"),"initial receipt missing");
        File.Move(file,Path.Combine(RuntimePaths.TestDirectory!,"original.fixture"));
        initialReceipt=false;
        trace.Clear();
    }
    string report=await Tick();
    if(firstTraditional)Require(scans==2&&messages.Any(m=>m.Contains("实片为繁中")),
        "首站验出繁中后应续查简中，或在其他线路失败后重新核验候补 "+report);
    if(firstAd!=null){
        var results=db.PlaybackInspections();
        Require(results.Count==2&&scans==2,"没有逐线检测 "+report+" "+string.Join("|",messages));
        Require(PlaybackLineBlocklist.Listed("FSDM","原站线路 1")==(firstAd==ProgrammeAdState.Detected)&&
            !PlaybackLineBlocklist.Listed("FSDM","原站线路 2")&&!db.OnlineWatchHolds().Contains("www.fsdm03.com"),"线路污染了整站");
        Require(results[0].Result=="抽检未见广告"&&results[1].Blocked==(firstAd==ProgrammeAdState.Detected),"检测记录与黑名单不符");
    }
    var expected=order.SelectMany(c=>offline.Contains(c)?new[]{"resolve"+c}:new[]{"resolve"+c,"probe"+c})
        .Concat(transfers.Select(c=>"get"+c)).ToArray();
    if(!trace.SequenceEqual(expected))throw new Exception(name+" "+string.Join(",",trace)+" / "+report+" / "+string.Join("|",messages));
    var events=db.Events();
    Require(events.Count(e=>e.Kind=="WATCH_DURATION")== (recover?2:1)&&events.Count(e=>e.Kind=="WATCH_DURATION_SKIP")==skips,"evidence");
    Require(events.All(e=>!e.Detail.Contains("opaque="))&&messages.All(row=>!row.Contains("opaque="))&&!report.Contains("opaque="),"no signed URL in events");
    if(dispute)Require(events.Any(e=>e.Kind=="WATCH_DURATION"&&e.Detail.Contains("分歧")),"missing dispute");
    if(rate!="")Require(db.OnlineWatchHolds().Contains("www.fsdm03.com"),"rate hold");
    Require(db.WatchCounts()[show].Received==(success==null?0:1)&&db.RenderJobs().Count==0&&db.Intakes().Count==0,"receipt or permissions");
    using(var connection=new SqliteConnection($"Data Source={path};Mode=ReadOnly;Pooling=False")){
        connection.Open();
        using var command=connection.CreateCommand();
        command.CommandText="SELECT receipt FROM watch_play";
        var receipt=command.ExecuteScalar() as string;
        if(success==null)Require(receipt==null,"unexpected receipt");
        else{
            using var doc=JsonDocument.Parse(receipt!);
            var saved=doc.RootElement;
            if(verified!=null)Require(saved.GetProperty("InspectedCaption").GetString()==verified,"未保存实片识别的字幕");
            if(repair)Require(saved.GetProperty("RepairOf").GetString()=="BVlocked","repair lost original identity");
            Require(saved.GetProperty("Route").GetProperty("Source").GetString()==sources[success]&&
                saved.GetProperty("Subject").GetInt32()==entry.Id&&saved.GetProperty("Gap").GetProperty("Episode").GetInt32()==2&&
                File.ReadAllBytes(saved.GetProperty("Source").GetString()!).SequenceEqual(good),"wrong media");
            string line=saved.GetProperty("Line").GetString()!;
            Require(line==(success switch{"F"=>"原站线路 1","X"=>"原站线路 2",_=>Caption(success)}),"line "+line);
        }
    }
    var count=trace.Count;
    using(var again=new Store(path))await again.WatchDownloadCore("",Resolve,token,Transport,Read);
    Require(trace.Count==count,"retry hold or duplicate");
    if(missingProbe!=""||rejected!=""){
        Require(!db.OnlineWatchHolds().Any(),"404 must not mark an entire host held");
        Require(events.Any(e=>e.Kind=="WATCH_MEDIA_404"),"missing address not recorded");
    }
    if(restart404){
        Require(success==null,"fixture expected only missing objects");
        void NextRound(){
            using var connection=new SqliteConnection($"Data Source={path};Pooling=False");
            connection.Open();
            using var command=connection.CreateCommand();
            command.CommandText="SELECT COUNT(*) FROM watch_media_retry WHERE length(fingerprint)=64 AND failures=1 AND due-last=36000000000";
            Require((long)command.ExecuteScalar()! ==2,"opaque hour-long 404 holds");
            command.CommandText="DELETE FROM watch_retry";
            command.ExecuteNonQuery();
        }
        NextRound();
        signature="rotated";
        using(var reopened=new Store(path))await reopened.WatchDownloadCore("",Resolve,token,Transport,Read);
        Require(trace.Skip(count).SequenceEqual(["resolveF","resolveR"]),"re-probed a held media object after a signature change");
        NextRound();
        count=trace.Count;
        signature="rotated&mirror=backup";
        rejected="";
        missingProbe="";
        using(var reopened=new Store(path))await reopened.WatchDownloadCore("",Resolve,token,Transport,Read);
        Require(trace.Skip(count).SequenceEqual(["resolveF","probeF","resolveR","probeR","getF"])&&
                db.WatchCounts()[show].Received==1,"same endpoint with a new mirror must remain eligible");
    }
    Store.ClearPublished(session);
    db.Stop();
    Console.WriteLine($"PASS {name} · {string.Join(" ",trace)} · {report}");
}

async Task CaptionTrial(string first){
    string name=first+"旧映射→已确认简中→繁中新集→简中补齐不重复";
    RuntimePaths.TestDirectory=Directory.CreateDirectory(Path.Combine(root,name)).FullName;
    string path=RuntimePaths.Database;
    var trace=new List<string>();
    using var db=new Store(path);
    var entry=new BangumiEntry(789110,"星港假期","星港假期",1,2026);
    db.SaveBangumiCalendar([entry]);
    var show=db.TrackBangumi(entry);
    db.ConfigureEncoder(tool);
    db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));
    db.SetPermission(show,"download",true);
    var age=db.SourceProviders().Single(p=>p.Name=="AGE动漫").Id;
    db.SetSourceDownload(age,true);
    string search="""<div id="cata_video_list"><div><div><div><div>海报</div><div><h5><a href="/voddetail/41.html">星港假期</a></h5></div></div></div></div></div>""";
    Require(db.ImportSourcePage(age,show,1,search)==1,"AGE search");
    db.BindSource(db.SourceCandidates(show,1).Single(),true);
    var hit=db.SourceCandidates(show,1).Single();
    const string second="南斗";
    int stage=0;
    string Body(){
        var earlier=stage>=1?"""<li><a href="/play/41/8/34">03</a></li>""":"";
        var later=stage>=2?"""<li><a href="/play/41/9/88">03</a></li>""":"";
        return $"""
        <html><head><title>星港假期 - AGE动漫</title></head><body><h1>星港假期</h1>
        <ul class="nav nav-pills"><li><button>{first}</button></li><li><button>{second}</button></li></ul>
        <div class="tab-content"><div><ul><li><a href="/play/41/8/33">02</a></li>{earlier}</ul></div>
        <div><ul><li><a href="/play/41/9/87">02</a></li>{later}</ul></div></div></body></html>
        """;
    }
    Handler Detail()=>new(req=>{
        Require(req.Method==HttpMethod.Get&&req.RequestUri!.Host=="www.agedm.io","catalog request");
        return new(HttpStatusCode.OK){Content=new StringContent(Body(),Encoding.UTF8,"text/html")};
    });
    await db.RefreshOnlineEpisodesCoreAsync(hit,true,Detail(),token);
    Require(db.SourceOptions(show,1).Single().Line==first,"original mapping "+first);
    await db.SetPlaybackCaptionCoreAsync(hit,second,"简中",token,Detail());
    async Task Refresh(Store target){
        var report=await target.RefreshOnlineEpisodesCoreAsync(hit,true,Detail(),token,target.Control().Generation);
        var routes=target.SourceOptions(show,1);
        var numbers=report.Entries.Select(x=>x.Episode).Order().ToArray();
        Require(numbers.SequenceEqual(stage==0?new[]{2}:new[]{2,3})&&routes.Select(x=>x.Episode).Order().SequenceEqual(numbers),"episode coverage "+stage);
        var lines=routes.ToDictionary(r=>r.Episode,r=>r.Line);
        Require(lines[2]==second&&(stage==0||lines[3]==first),"episode-specific mapping "+JsonSerializer.Serialize(lines));
        var row=new SourceCheck(hit.Provider,"已绑定",report.Reason,numbers.Length){
            Numbers=numbers,Selected=numbers,ExactTitle=hit.Title,Line=routes[0].Line,Lines=lines
        };
        void Prove(SourceCheck present)=>target.SaveProof(target.Shows().Single(),1,entry.Id,
            numbers.Select(n=>new CalendarEpisode(n,n,"2025-01-01")).ToArray(),[present]);
        if(stage==1){
            // A legacy default label must not override an explicit, conflicting episode row.
            Prove(row with{Line=first,Lines=new Dictionary<int,string>(lines){[3]=second}});
            await Tick(target);
            Require(trace.Count==2,"accepted stale episode-level proof");
        }
        Prove(row);
    }
    Task<PlayMedia> Resolve(PlayPageRequest req,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        var page=req.Page.AbsolutePath;
        trace.Add("resolve"+page);
        Require(req.Source==age&&req.Show==show&&req.Season==1&&req.Episode==stage+2&&
            page==(stage==0?"/play/41/9/87":"/play/41/8/34"),"unexpected playback "+page);
        return Task.FromResult(new PlayMedia(new Uri($"https://media.example.org/{req.Episode}.mp4"),"GET",Page:req.Page));
    }
    HttpMessageHandler Film()=>new Handler(req=>{
        Require(req.Method==HttpMethod.Get&&req.RequestUri!.Host=="media.example.org"&&req.Headers.Range==null,"unexpected transfer");
        trace.Add("get"+req.RequestUri!.AbsolutePath);
        var film=new ByteArrayContent(good);
        film.Headers.ContentType=new("video/mp4");
        return new(HttpStatusCode.OK){Content=film};
    });
    Task<string> Tick(Store target)=>target.WatchDownloadCore("",Resolve,token,Film,(uri,ct)=>{
        Require(uri.Host=="www.agedm.io","catalog host");
        return Task.FromResult(Body());
    });
    db.StartDrill();
    await Refresh(db);
    var report=await Tick(db);
    Require(trace.SequenceEqual(["resolve/play/41/9/87","get/2.mp4"])&&db.WatchCounts()[show].Received==1,
        first+" 映射 "+db.SourceOptions(show,1).Single().Line+" "+report);
    db.Stop();
    if(first=="北斗")await db.SetPlaybackCaptionCoreAsync(hit,first,"繁中",token,Detail());
    stage=1;
    db.StartDrill();
    await Refresh(db);
    report=await Tick(db);
    Require(trace.Skip(2).SequenceEqual(["resolve/play/41/8/34","get/3.mp4"])&&db.WatchCounts()[show].Received==2,first+" 繁中缺集 "+report);
    stage=2;
    using(var again=new Store(path)){
        await Refresh(again);
        await Tick(again);
        Require(trace.Count==4&&again.WatchCounts()[show].Received==2&&again.Intakes().Count==0&&again.RenderJobs().Count==0,"repeat download after refresh");
        again.Stop();
    }
    using var connection=new SqliteConnection($"Data Source={path};Mode=ReadOnly;Pooling=False");
    connection.Open();
    using var q=connection.CreateCommand();
    q.CommandText="SELECT episode,receipt FROM watch_play ORDER BY episode";
    using var r=q.ExecuteReader();
    foreach(var (ep,line) in new[]{(2,second),(3,first)}){
        Require(r.Read()&&r.GetInt32(0)==ep,"episode receipt");
        using var receipt=JsonDocument.Parse(r.GetString(1));
        var saved=receipt.RootElement;
        Require(saved.GetProperty("Line").GetString()==line&&saved.GetProperty("Subject").GetInt32()==entry.Id&&
            File.ReadAllBytes(saved.GetProperty("Source").GetString()!).SequenceEqual(good),"changed receipt "+ep);
    }
    Require(!r.Read(),"duplicate receipt");
    Console.WriteLine($"PASS {name} · {string.Join(" ",trace)}");
}
await CaptionTrial("北斗");
await CaptionTrial("繁中");
Require(PlayerPageLink.Challenge("<script src='/_guard/html.js'></script>slider_html")&&
    PlayerPageLink.Challenge("<title>Just a moment...</title>")&&
    !PlayerPageLink.Challenge("<title>星港假期</title><video></video>"),"challenge classification");
Require(PlayerPageLink.StopForHttp(429,45) is PlayRateLimitedException{RetryAfter.TotalSeconds:45}&&
    new[]{401,403,407,412,451,456}.All(s=>PlayerPageLink.StopForHttp(s) is InvalidDataException)&&
    new[]{200,206,404,500,502}.All(s=>PlayerPageLink.StopForHttp(s)==null),"HTTP playback classification");
Console.WriteLine("PASS 验证页面、HTTP 拒绝、限流与普通线路错误分开处理");
await Trial("时长探测返回404后同站换线不再接收原地址",new(){{"F",100},{"X",100},{"R",101}},"FXR","X","X",missingProbe:"F");
await Trial("正式接收返回404后同站换线",new(){{"F",100},{"X",100},{"R",101}},"FXR","FX","X",rejected:"F");
await Trial("重启且签名变化保留地址退避而新镜像仍接收",new(){{"F",100},{"R",100}},"FR","F",null,rejected:"F",missingProbe:"R",restart404:true);
await Trial("全源：只有实片确认的未标字幕才接收",new(){{"R",100},{"A",100}},"RA","RA","A",rejected:"R",unlabelled:"A",verified:"简中");
await Trial("全源：实片无充分对白不假定简中",new(){{"R",100},{"A",100}},"RA","RA",null,rejected:"R",unlabelled:"A",verified:"未知");
await Trial("全源：已确认简中失效可查实片繁中",new(){{"R",100},{"A",100}},"RA","RA","A",rejected:"R",unlabelled:"A",verified:"繁中");
await Trial("全源：首站标简实繁继续查后站简中",new(){{"F",100},{"R",100}},"FR","FR","R",verified:"简中",firstTraditional:true);
await Trial("全源：首站实繁继续查未标实简",new(){{"F",100},{"A",100}},"FA","FA","A",unlabelled:"A",verified:"简中",firstTraditional:true);
await Trial("全源：后站失败复验暂存繁中不重新下载",new(){{"F",100},{"R",100}},"FR","FR","F",rejected:"R",verified:"繁中",firstTraditional:true);
await Trial("补档：首站实繁仍选前三站外简中",new(){{"F",100},{"A",100}},"FA","FA","A",verified:"简中",firstTraditional:true,repair:true);
await Trial("确认广告排除当前线路转本站下一条",new(){{"F",100},{"X",100},{"R",100}},"FXR","FX","X",firstAd:ProgrammeAdState.Detected);
await Trial("疑似广告换线但不永久封锁",new(){{"F",100},{"X",100},{"R",100}},"FXR","FX","X",firstAd:ProgrammeAdState.Suspected);
await Trial("检测未完成跳过本次且不误封",new(){{"F",100},{"X",100},{"R",100}},"FXR","FX","X",firstAd:ProgrammeAdState.Unknown);
await Trial("番薯主线路普通超时仍尝试本站下一条",new(){{"F",100},{"X",100},{"R",100}},"FXR","X","X",offline:"F",unlabelled:"R");
await Trial("两站均无字幕标签时优先番薯",new(){{"F",100},{"R",100}},"FR","F","F",unlabelled:"R");
await Trial("两站均无字幕标签且番薯超时转稀饭",new(){{"F",100},{"R",100}},"FR","R","R",offline:"F",unlabelled:"R");

await Trial("多数跳过异常最高优先简中",new(){{"F",118.5},{"R",100},{"A",101}},"FRA","R","R",skips:1);
await Trial("两站一致优先简中",new(){{"R",100},{"A",101}},"AR","A","A",traditional:"R");
await Trial("简中解析均失效转繁中",new(){{"F",100},{"R",100},{"A",101}},"FRA","A","A",traditional:"A",offline:"FR");
await Trial("待查简中有上限，繁中仍经时长和实片核验",new(){{"R",100},{"A",101}},"RA","R","R",traditional:"RA",waitForHans:true);
await Trial("简中传输均失效转繁中",new(){{"F",100},{"R",100},{"A",101}},"FRA","FRA","A",traditional:"A",rejected:"FR");
await Trial("补档简中全部失败才回落至其他站繁中",new(){{"F",100},{"R",100},{"A",101}},"FRA","FRA","A",traditional:"A",rejected:"FR",repair:true);
await Trial("补档可选前三站之外的简中",new(){{"F",100},{"R",100},{"A",101}},"FRA","FRA","A",rejected:"FR",repair:true);
await Trial("补档按偏好换线并保留原稿关联",new(){{"F",100},{"R",100},{"A",101}},"FRA","FR","R",rejected:"F",repair:true);
await Trial("缺失原片从所有合格来源恢复简中",new(){{"F",100},{"R",100},{"A",101}},"FRA","R","R",recover:true);
await Trial("补档优先较后来源的简中而非前站繁中",new(){{"F",100},{"R",100},{"A",101}},"FAR","FA","A",traditional:"R",rejected:"F",repair:true);
await Trial("补档主站繁中也可候补",new(){{"F",100},{"R",100},{"A",101}},"FAR","FAR","R",traditional:"R",rejected:"FA",repair:true);
await Trial("缺失原片前站均失败时用其他站繁中",new(){{"F",100},{"R",100},{"A",101}},"FRA","RFA","A",traditional:"A",rejected:"FR",recover:true);
await Trial("同站多线路不能构成多数",new(){{"F",118.5},{"X",118.5},{"R",100}},"FXR","",null,dispute:true);
await Trial("两站强冲突不下载",new(){{"F",118.5},{"R",100}},"FR","",null,dispute:true);
await Trial("共享签名地址只算一站",new(){{"F",118.5},{"R",118.5},{"A",100}},"FRA","",null,same:"FR",dispute:true);
await Trial("同站备用线获得独立支持",new(){{"F",118.5},{"X",100},{"R",101}},"FXR","X","X",skips:1);
await Trial("首站限流不试同站备线",new(){{"F",100},{"X",100},{"R",101},{"A",100}},"FRA","R","R",rate:"F");
await Trial("实片变长不登记再换线",new(){{"F",100},{"R",101}},"FR","FR","R",stale:"F");

await Trial("相同字幕同等证据时保留来源顺序",new(){{"F",118.5},{"X",118.5},{"R",100},{"A",101}},"FXRA","R","R",traditional:"RA",skips:2);
await Trial("未取得时长的同级线路放后",new(){{"F",100},{"R",100},{"A",101}},"FRA","R","R",unknown:"F");
await Trial("两站冲突第三站无时长",new(){{"F",118.5},{"R",100},{"A",101}},"FRA","",null,unknown:"A",dispute:true);
await Trial("未标字幕仅作时长参考",new(){{"F",118.5},{"R",100},{"A",101}},"FRA","R","R",unlabelled:"A",skips:1);
await Trial("未标字幕不补位下载",new(){{"R",100},{"A",101}},"RA","R",null,rejected:"R",unlabelled:"A");
await Trial("唯一未标字幕与简中冲突不收片",new(){{"R",118.5},{"A",101}},"RA","",null,dispute:true,unlabelled:"A");
await Trial("参考站首线无时长时只探测第二线",new(){{"F",118.5},{"R",100},{"A",90},{"B",101}},"FRAB","R","R",unknown:"A",skips:1,unlabelled:"A");
await Trial("同一参考站首线有效不再请求其他线路",new(){{"R",100},{"A",101},{"B",118.5}},"RA","R","R",unlabelled:"A");

SqliteConnection.ClearAllPools();
Directory.Delete(root,true);

sealed class Log(List<string> rows):IProgress<string>{
    public void Report(string value)=>rows.Add(value);
}
sealed class Handler(Func<HttpRequestMessage,HttpResponseMessage> respond):HttpMessageHandler {
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token){
        token.ThrowIfCancellationRequested();
        var response=respond(request);
        response.RequestMessage=request;
        return Task.FromResult(response);
    }
}
