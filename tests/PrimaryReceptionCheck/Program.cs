using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Xuji.Core;

if(args is ["--resume-rice",var ff,var lab,var link,var network])return await LiveResume.Run(ff,lab,link,network);
if(args is not [var ffmpeg,var fFile,var rFolder,var fixedRice,..var options])return 2;
bool library=options.SequenceEqual(["--library"]);
if(!library&&options.Length>0)return 2;
const string title="冷淡的佐藤同学只对我撒娇";
const string tag="BrsJJJJk";
static void Check(bool ok,string message){if(!ok)throw new Exception(message);}
var root=library?Path.Combine(@"E:\Snow Output",".xuji-primary-replay-"+Guid.NewGuid().ToString("N")):
    Directory.CreateTempSubdirectory("xuji-primary-replay-").FullName;
if(library){MediaEngine.RejectLinks(root);Check(!Path.Exists(root),"isolation");Directory.CreateDirectory(root);}
var app=Directory.CreateDirectory(Path.Combine(root,"app")).FullName+Path.DirectorySeparatorChar;
AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY",app);
RuntimePaths.TestDirectory=app;
Check(TrackedLocalFiles.Locate()==null,"isolated files");
var probe=Path.Combine(Path.GetDirectoryName(ffmpeg)!,"ffprobe.exe");
var parts=Directory.EnumerateFiles(rFolder,"??????.bin",SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToArray();
Check(parts.Length==142&&parts.Select((file,i)=>Path.GetFileName(file)==$"{i:D6}.bin").All(x=>x),"incomplete archive");
Check(new FileInfo(fFile).Length==426577527&&new FileInfo(fixedRice).Length==455892238,"wrong reference input");
Check(Store.WatchHostPaused(["api.xifanacg.com"],"next.xifanacg.com")&&
      Store.WatchHostPaused(["NEXT.XIFANACG.COM"],"api.xifanacg.com")&&
      !Store.WatchHostPaused(["api.xifanacg.com"],"www.fsdm03.com"),"service boundary");
using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(6));
var ct=timeout.Token;
Console.WriteLine("离线回放 · 合成目录和页面响应，真实番薯 MP4、稀饭 TS 分片，未连接站点或账号。");
var playlist="";
static async Task<bool> EqualFiles(string a,string b,CancellationToken ct){
    await using var first=File.OpenRead(a);
    await using var second=File.OpenRead(b);
    if(first.Length!=second.Length)return false;
    var x=new byte[131072];var y=new byte[x.Length];
    while(first.Position<first.Length){
        int n=(int)Math.Min(x.Length,first.Length-first.Position);
        await first.ReadExactlyAsync(x.AsMemory(0,n),ct);
        await second.ReadExactlyAsync(y.AsMemory(0,n),ct);
        if(!x.AsSpan(0,n).SequenceEqual(y.AsSpan(0,n)))return false;
    }
    return true;
}
async Task MakePlaylist(){
    var times=new double[parts.Length];
    await Parallel.ForEachAsync(Enumerable.Range(0,times.Length),new ParallelOptions{MaxDegreeOfParallelism=2,CancellationToken=ct},async(i,t)=>{
        string value=await MediaEngine.Run(probe,["-v","error","-protocol_whitelist","file","-select_streams","v:0","-show_entries",
            "stream=start_time","-of","csv=p=0",parts[i]],t);
        times[i]=double.Parse(value.Split('\n')[0],CultureInfo.InvariantCulture);
    });
    var text=new StringBuilder("#EXTM3U\n#EXT-X-TARGETDURATION:12\n");
    for(int i=0;i<times.Length;i++){
        double span=(i==times.Length-1?times[0]+1420:times[i+1])-times[i];
        Check(span>0&&span<=12,"invalid cut");
        text.Append(CultureInfo.InvariantCulture,$"#EXTINF:{span:F8},\n{i:D6}.ts\n");
    }
    playlist=text.Append("#EXT-X-ENDLIST\n").ToString();
    Console.WriteLine("按 142 个旧分片视频时间戳重建本机测试清单，末片按历史 1420.0 秒收尾。");
}
async Task Trial(string mode){
    RuntimePaths.TestDirectory=Directory.CreateDirectory(Path.Combine(root,mode)).FullName;
    using var db=new Store(RuntimePaths.Database);
    db.RefreshAnimeFlowDirectory(AnimeFlowUpstreamTracker.BundledSources());
    var entry=new BangumiEntry(634708,title,title,1,2026);
    db.SaveBangumiCalendar([entry]);
    string show=db.TrackBangumi(entry);
    db.ConfigureEncoder(ffmpeg);
    db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));
    db.SetPermission(show,"download",true);
    var folders=new MediaFolders(Path.Combine(RuntimePaths.TestDirectory,"正片目录"),Path.Combine(RuntimePaths.TestDirectory,"独立出片"));
    if(library){
        MediaLibraryPaths.Save(db,MediaLibraryPaths.ReadForEdit(),folders);
        Check(MediaLibraryPaths.Read()==folders&&TrackedLocalFiles.Locate()==folders.Download,"custom library");
    }
    var rice=db.SourceProviders().Single(p=>p.Name=="xfdmnext").Id;
    Check(db.SourceProviders().Where(p=>p.Enabled&&p.DownloadAllowed).Select(p=>p.Id).SequenceEqual(["FSDM",rice]),"default order");
    Check(!db.Shows().Single().Upload,"upload on");
    db.StartDrill();
    var week=string.Concat(Enumerable.Repeat($"""<div class="module-main tab-list"><a href="/voddetail/{tag}.html" title="{title}">{title}</a></div>""",7));
    var found=JsonSerializer.Serialize(new[]{new{title,id=35}});
    var fPage=$"""<html><body><h1>{title}</h1><a href="/vodplay/{tag}-2-8.html">第1话</a><a href="/vodplay/{tag}-3-9.html">第1话</a></body></html>""";
    var rPage=JsonSerializer.Serialize(new{id=35,title,sources=new[]{
        new{name="稀饭主线",code="main",episodes=new[]{new{title="第1话",id=58}}},
        new{name="备用1",code="backup",episodes=new[]{new{title="第1话",id=59}}}}});
    int requests=0,full=0,segments=0,mediaCalls=0,ranged=0;
    bool playerMode=mode is "番薯播放器时长" or "番薯媒体403";
    var calls=new List<string>();
    static HttpResponseMessage Body(string text)=>new(HttpStatusCode.OK){Content=new StringContent(text,Encoding.UTF8,text.StartsWith('<')?"text/html":"application/json")};
    HttpMessageHandler Lookup(string id)=>new Local(req=>{
        requests++;
        bool f=id=="FSDM";
        Check(f||id==rice,"unexpected search");
        Check(f?req.Method==HttpMethod.Get&&req.RequestUri!.AbsolutePath=="/label/week.html":
            req.Method==HttpMethod.Post&&req.RequestUri!.AbsolutePath=="/rest/v1/rpc/search_animes","incorrect search request");
        if(mode=="双站验证")return f?Body("<script src='/_guard/html.js'></script>slider_html"):new(HttpStatusCode.Forbidden);
        return Body(f?week:found);
    });
    await db.BindWatchSources(show,1,ct.ThrowIfCancellationRequested,new Log(),ct,Lookup);
    var hits=db.SourceCandidates(show,1).Where(x=>x.Bound&&x.Verdict=="精确").ToArray();
    if(mode=="双站验证"){
        Check(hits.Length==0&&requests==2,"unexpected search replay");
        var msg=await db.WatchDownloadCore("",(_,_)=>throw new Exception("no player"),ct);
        Check(msg.Contains("番薯、稀饭")&&msg.Contains("待复核"),msg);
        using(var again=new Store(RuntimePaths.Database)){
            await again.BindWatchSources(show,1,ct.ThrowIfCancellationRequested,null,ct,Lookup);
            Check(requests==2&&again.OnlineWatchHolds().Length==2&&again.Intakes().Count==0&&again.Shows().Single().Download,"lost queue");
        }
        db.Stop();
        Console.WriteLine("PASS 双站验证 · 重开后未再发出请求，无文件、无假收件，保留追踪和下载开关。");return;
    }
    Check(hits.Length==2&&requests==2,"search");
    foreach(var hit in hits){
        bool f=hit.Source=="FSDM";
        await db.RefreshOnlineEpisodesCoreAsync(hit,true,new Local(req=>{
            Check(f?req.Method==HttpMethod.Get&&req.RequestUri!.AbsolutePath=="/voddetail/"+tag+".html":
                req.Method==HttpMethod.Post&&req.RequestUri!.AbsolutePath=="/rest/v1/rpc/get_anime_detail","incorrect detail request");
            return Body(f?fPage:rPage);
        }),ct,db.Control().Generation);
    }
    var routes=db.SourceOptions(show,1);
    Check(routes.Count()==2&&routes.All(r=>r.Episode==1),"mapped episode");
    db.SaveProof(db.Shows().Single(),1,entry.Id,[new(1,1,"2026-01-01")],
        routes.Select(r=>new SourceCheck(r.Provider,"匹配","完成",1){Numbers=[1],Selected=[1],ExactTitle=r.Title,Line=r.Line}).ToArray());
    Task<PlayMedia> Resolve(PlayPageRequest req,CancellationToken token){
        token.ThrowIfCancellationRequested();
        var page=req.Page;
        Check(req.Episode==1&&req.Show==show&&req.Season==1,"wrong episode");
        if(req.Source=="FSDM"){
            if(page.AbsolutePath==$"/vodplay/{tag}-2-8.html"){
                calls.Add("番薯2");
                if(mode=="番薯验证")throw new InvalidDataException("站点要求滑块验证");
                throw PlayerPageLink.NoMedia(45);
            }
            Check(page.AbsolutePath==$"/vodplay/{tag}-3-9.html"&&mode!="番薯验证","wrong or blocked slot");
            calls.Add("番薯3");
            if(playerMode){
                var active=new PlayMedia(new Uri("https://replay.example.org/stream"),"GET",Page:page){RangedMp4Bytes=426577527};
                return Task.FromResult(PlayerPageLink.WithTiming(active,
                    ["""[{"src":"https://replay.example.org/stream","seconds":1420.084911}]"""]));
            }
            return Task.FromResult(new PlayMedia(new Uri("https://replay.example.org/real.mp4"),"GET",Page:page));
        }
        Check(req.Source==rice,"unexpected provider");
        if(page.AbsolutePath=="/anime/35/play/58"){
            Check(page.Query=="","unexpected default source");
            calls.Add("稀饭主线");
            throw PlayerPageLink.NoMedia(45);
        }
        Check(page.AbsolutePath=="/anime/35/play/59"&&page.Query=="?source=backup","wrong backup");
        calls.Add("稀饭备用1");
        return Task.FromResult(new PlayMedia(new Uri("https://replay.example.org/video.m3u8"),"POST",playlist,page));
    }
    HttpMessageHandler Transport()=>new Local(req=>{
        Interlocked.Increment(ref mediaCalls);
        Check(req.Method==HttpMethod.Get&&req.RequestUri!.Host=="replay.example.org"&&!req.Headers.Contains("Cookie")&&req.Headers.Authorization==null,"unexpected transport");
        if(req.RequestUri!.AbsolutePath=="/stream"){
            Check(playerMode&&Interlocked.Increment(ref ranged)==1&&req.Headers.Range?.Ranges.Single() is {From:0,To:426577526},
                "播放器时长已可用，不应另发测时长请求或重复请求被拒媒体");
            if(mode=="番薯媒体403")return new HttpResponseMessage(HttpStatusCode.Forbidden);
            Interlocked.Increment(ref full);
            var video=new HttpResponseMessage(HttpStatusCode.PartialContent){Content=new StreamContent(File.OpenRead(fFile))};
            video.Content.Headers.ContentRange=new(0,426577526,426577527);
            video.Content.Headers.ContentType=new("video/mp4");
            video.Content.Headers.ContentLength=426577527;
            return video;
        }
        if(req.RequestUri!.AbsolutePath=="/real.mp4"){
            Check(mode=="番薯切线","held FSDM");
            if(req.Headers.Range?.Ranges.Single() is {} range){
                using var input=File.OpenRead(fFile);
                long a=range.From!.Value,b=Math.Min(range.To!.Value,input.Length-1);
                var bytes=new byte[checked((int)(b-a+1))];
                input.Position=a;input.ReadExactly(bytes);
                var result=new HttpResponseMessage(HttpStatusCode.PartialContent){Content=new ByteArrayContent(bytes)};
                result.Content.Headers.ContentRange=new(a,b,input.Length);
                return result;
            }
            Interlocked.Increment(ref full);
            var resp=new HttpResponseMessage(HttpStatusCode.OK){Content=new StreamContent(File.OpenRead(fFile))};
            resp.Content.Headers.ContentType=new("video/mp4");
            return resp;
        }
        Check(mode is "番薯验证" or "番薯媒体403","unexpected fallback transfer");
        int i=int.Parse(Path.GetFileNameWithoutExtension(req.RequestUri.AbsolutePath),CultureInfo.InvariantCulture);
        Check(i>=0&&i<parts.Length&&req.RequestUri.AbsolutePath==$"/{i:D6}.ts","unknown segment");
        Interlocked.Increment(ref segments);
        return new(HttpStatusCode.OK){Content=new ByteArrayContent(File.ReadAllBytes(parts[i]))};
    });
    Task<string> Read(Uri url,CancellationToken _)=>Task.FromResult(url.Host switch{
        "www.fsdm03.com"=>fPage,"api.xifanacg.com"=>rPage,_=>throw new Exception("unknown host")});
    var summary=await db.WatchDownloadCore("",Resolve,ct,Transport,Read,new Log());
    bool primary=mode is "番薯切线" or "番薯播放器时长";
    Console.WriteLine(summary+" · "+string.Join(" → ",calls));
    Check(mode!="番薯验证"?calls.SequenceEqual(["番薯2","番薯3","稀饭主线","稀饭备用1"]):calls.SequenceEqual(["番薯2","稀饭主线","稀饭备用1"]),"wrong route");
    Check(ranged==(playerMode?1:0),"unexpected player metadata request");
    Check(primary?full==1&&segments==0:full==0&&segments==142&&db.OnlineWatchHolds().Contains("www.fsdm03.com"),"transfer");
    Check(db.WatchCounts()[show].Received==1&&db.Intakes().Count==0,"one receipt");
    string file=library?Path.Combine(folders.Download,title,$"《{title}》第1集.mp4"):
        Directory.EnumerateFiles(Path.Combine(RuntimePaths.TestDirectory,"watch-downloads"),"source.mp4",SearchOption.AllDirectories).Single();
    if(library){
        Check(File.Exists(file)&&!Directory.Exists(Path.Combine(RuntimePaths.TestDirectory,"watch-downloads"))&&
            Directory.Exists(Path.Combine(folders.Download,".序集工作区","watch-downloads"))&&
            TrackedLocalFiles.Scan(folders.Download,db.Shows(),ct)[show].SequenceEqual([1]),"incorrect media path");
        Check(Directory.EnumerateFiles(folders.Download,"*.mp4",SearchOption.AllDirectories).Single()==file,"unexpected duplicate");
        Console.WriteLine($"PASS E 盘归档 · {Path.GetRelativePath(folders.Download,file)} · 缓存与资料库分离");
    }
    Check(await EqualFiles(file,primary?fFile:fixedRice,ct),"content mismatch");
    var info=await new MediaEngine(ffmpeg,probe).Probe(file,ct);
    Check(info.Width==1920&&info.Height==1080&&info.Audio&&Math.Abs(info.Duration-1420)<0.15,"invalid film");
    int before=mediaCalls;
    using(var again=new Store(RuntimePaths.Database)){
        await again.WatchDownloadCore("",(_,_)=>throw new Exception("duplicate"),ct,Transport,Read);
        Check(before==mediaCalls&&again.WatchCounts()[show].Received==1&&again.Intakes().Count==0,"duplicate after reopen");
    }
    db.Stop();
    if(library){
        var other=folders with{Download=Path.Combine(RuntimePaths.TestDirectory,"换盘后原片")};
        MediaLibraryPaths.Save(db,folders,other);
        db.StartDrill();
        await db.WatchDownloadCore("",(_,_)=>throw new Exception("duplicate after path change"),ct,Transport,Read);
        Check(before==mediaCalls&&db.WatchCounts()[show].Received==1&&File.Exists(file)&&
            !Directory.EnumerateFileSystemEntries(other.Download).Any(),"frozen receipt after path change");
        db.Stop();
        Console.WriteLine("PASS 更换原片目录不改变已收件记录，不移走旧片，不重新下载。");
    }
    Console.WriteLine($"PASS {mode} · {segments} 片 · MP4 整体请求 {full} 次 · {info.Duration:F6} 秒 · {new FileInfo(file).Length} 字节全部一致 · 重开无重收，未出片未发布。");
}
try{
    await Trial("双站验证");
    await MakePlaylist();
    await Trial("番薯切线");
    await Trial("番薯验证");
    await Trial("番薯播放器时长");
    await Trial("番薯媒体403");
}finally{
    SqliteConnection.ClearAllPools();
    Directory.Delete(root,true);
}
return 0;

sealed class Local(Func<HttpRequestMessage,HttpResponseMessage> action):HttpMessageHandler{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        var reply=action(req);reply.RequestMessage=req;
        return Task.FromResult(reply);
    }
}
sealed class Log:IProgress<string>{
    public void Report(string message){
        if(message.Contains("://"))throw new Exception("unexpected URL in status");
        if(!message.Contains("SHA")&&message.Length<110)Console.WriteLine(message);
    }
}
