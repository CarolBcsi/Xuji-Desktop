using System.Text.Json;
using System.Reflection;
using Xuji.Core;
if(args is ["--frequency-refusal"]){
    var parse=typeof(NativeCreator).GetMethod("Data",BindingFlags.Static|BindingFlags.NonPublic)!
        .CreateDelegate<Func<JsonElement,string,JsonElement>>();
    using var document=JsonDocument.Parse("""{"code":137022,"message":"投稿过于频繁，请稍后再试","data":null}""");
    InvalidDataException? failure=null;
    try{parse(document.RootElement,"/x/vu/web/add/v3");}catch(InvalidDataException ex){failure=ex;}
    if(failure==null||!NativeCreator.RequiresPause(failure)||NativeCreator.DailyQuotaReached(failure)||
       NativeCreator.ResponseCode(failure)!=137022||!failure.Message.Contains("投稿过于频繁")||
       !failure.Message.Contains("保留待核回执"))throw new Exception("137022 必须停止投稿、保留待核，且不能冒充每日额度");
    Console.WriteLine("投稿频率拒绝分类通过：保留待核回执，不释放每日额度占位，不自动重投");return;
}
if(args is ["--native-review"]){NativeReviewTests.Run();return;}
if(args is ["--manual-upload-queue"]){ManualUploadQueueTests.Run(Directory.CreateTempSubdirectory("xuji-upload-order-").FullName);return;}
if(args is ["--review-media",var ffmpegReview,var reviewPath]){
    var reviewFiles=Path.GetFullPath(reviewPath);
    var originalReview=new NativeReview(1,1,1,1,"BV1234567890","第1话",0,false,"待回查","");
    foreach(var (review,expected) in new[]{(originalReview.Observe(-2,"退回"),5d),
            ((originalReview with {Attempt=1}).Observe(-2,"退回"),7d),
            (originalReview.Observe(0,"通过").Observe(-2,"退回"),4d)}){
        var main21=Path.Combine(reviewFiles,"source.mp4");
        var tail21=Path.Combine(reviewFiles,review.Tail);
        var output21=Directory.CreateDirectory(NativeReview.OutputFolder(main21,tail21));
        var clip=await CreatorCut.Render(new(main21,tail21,
            Path.Combine(output21.FullName,Guid.NewGuid()+"-"+review.Action+".mp4"),0,null,20),ffmpegReview);
        if(Math.Abs(clip.Media.Duration-expected)>.25||!clip.Media.Audio)throw new Exception("修订时长或音频不符");
        Console.WriteLine($"PASS {review.Action} {review.Tail} {clip.Media.Duration:F3}s");
    }
    return;
}
if(args is ["--archive-removal",var reportFile]){
    using var report=JsonDocument.Parse(File.ReadAllText(reportFile));
    var directory=report.RootElement.GetProperty("Snapshot").Deserialize<CreatorDirectory>()!;
    var owner=report.RootElement.GetProperty("Uid").GetInt64();
    var rows=NativeArchive.Directory(directory).Videos;
    foreach(var row in rows){
        if(!new ArchiveRemoval(owner,row).Matches(owner,directory))throw new Exception("快照无法定位");
    }
    var selected=rows.First(x=>x.State==-2);
    var plan=new ArchiveRemoval(owner,selected);
    var selectedVideo=directory.Videos.Single(v=>v.Aid==selected.Aid);
    CreatorDirectory Sample(params DirectoryVideo[] list)=>new(directory.Captured,list,[],1);
    var other=selectedVideo with {Aid=1,Bvid="BV1234567890"};
    if(plan.Matches(owner+1,directory)||plan.Matches(owner,null)||
       plan.Matches(owner,Sample(other))||plan.Matches(owner,Sample(selectedVideo,selectedVideo))||
       plan.Matches(owner,Sample(selectedVideo with {State=0}))||plan.Matches(owner,Sample(selectedVideo with {Title="其他"}))||
       plan.Matches(owner,Sample(selectedVideo with {Reason="其他"}))||!plan.Matches(owner,Sample(selectedVideo,other)))
        throw new Exception("误选稿件");
    var start=directory.Captured;
    if(!plan.Review(owner,directory,start).Contains("仍有")||
       !plan.Review(owner,Sample(other),start).Contains("均未找到")||
       !plan.Review(owner,Sample(other with {Bvid=selectedVideo.Bvid}),start).Contains("仍有")||
       !plan.Review(owner,Sample(other) with {Pages=2},start).Contains("待核")||
       !plan.Review(owner,Sample(other),start.AddSeconds(1)).Contains("待核")||
       !plan.Review(owner+1,Sample(other),start).Contains("待核")||
       !plan.Review(owner,Sample(other) with {Seasons=[new DirectorySeason(1,"测试",0,1,[selectedVideo.Aid],true)]},start).Contains("合集归属"))
       throw new Exception("回查误判");
    Console.WriteLine($"PASS {rows.Length} 条快照逐条定位，跨账号、同名、重复、信息变化及回查保护通过");return;
}
if(args is ["--upload-rehearsal",var renderedFile]){
    await UploadRehearsal.Run(renderedFile);return;
}
if(args is ["--captcha-check"]){
    var primary=new SourceProvider("FSDM","原站 FSDM","",1,true,null){DownloadAllowed=true};
    var independent=new SourceProvider("rss","独立订阅","",2,true,null){DownloadAllowed=true};
    SourceProvider[] order=[primary,independent];
    if(!Store.ActiveCatalogPriority(order,["www.fsdm03.com"]).SetEquals(["rss"])||
       !Store.ActiveCatalogPriority(order,[]).SetEquals(["FSDM","rss"]))throw new Exception("暂停站点优先级隔离");
    if(!new SourceCheck(primary.Name,"已绑定","站点要求滑块验证，请在浏览器通过").NeedsVerification||
       !new SourceCheck("橘子动漫","站点要求验证","").NeedsVerification||
       new SourceCheck("正常站点","精确匹配","分集读取超时。").NeedsVerification)throw new Exception("搜索或详情验证分类");
    var lmm=AnimeFlowProfiles.Parse(File.ReadAllText("src/Xuji.Core/FlowRules/lmm.json")).Single();
    var orange=AnimeFlowProfiles.Parse(File.ReadAllText("src/Xuji.Core/FlowRules/mgnacg.json")).Single();
    var seven=AnimeFlowProfiles.Parse(File.ReadAllText("src/Xuji.Core/FlowRules/7sefun.json")).Single();
    if(!AnimeFlowProfiles.CaptchaDetected(lmm,File.ReadAllText("artifacts/probe-lmm.json.html")))throw new Exception("文本验证页");
    if(!AnimeFlowProfiles.CaptchaDetected(lmm,"<title>身份验证</title>"))throw new Exception("上游配置验证页");
    if(AnimeFlowProfiles.CaptchaDetected(lmm,"<title>路漫漫在线动漫</title>"))throw new Exception("路慢慢正常页面误判");
    if(!AnimeFlowProfiles.CaptchaDetected(orange,File.ReadAllText("artifacts/probe-mgnacg.json.html")))throw new Exception("XPath 验证页");
    if(AnimeFlowProfiles.CaptchaDetected(seven,File.ReadAllText("artifacts/probe-7sefun.json.html")))throw new Exception("正常页面误判");
    Console.WriteLine("上游验证页检测通过：文本、XPath 与正常页面");return;
}
if(args is ["--cookie-check"]){
    RuntimePaths.TestDirectory=Directory.CreateTempSubdirectory("xuji-cookie").FullName;
    SiteCookieStore.Save("www.example.com",[
        new("a","1","www.example.com","/a",null,true,true),
        new("wide","2",".example.com","/",DateTimeOffset.UtcNow.AddHours(1),true,false),
        new("old","3","www.example.com","/",DateTimeOffset.UtcNow.AddMinutes(-1),true,false),
        new("other","4","www.example.com","/b",null,true,false),
        new("a","5","www.example.com","/",null,true,false)]);
    var header=SiteCookieStore.Header(new Uri("https://www.example.com/a/b"));
    if(!header.Contains("a=1")||!header.Contains("wide=2")||!header.Contains("a=5")||header.Contains("old=")||header.Contains("other="))throw new Exception("Cookie 范围");
    var insecure=SiteCookieStore.Header(new Uri("http://www.example.com/a"));var subdomain=SiteCookieStore.Header(new Uri("https://sub.example.com/a"));
    Console.WriteLine($"insecure=[{insecure}] subdomain=[{subdomain}]");
    if(insecure!=""||subdomain!="wide=2")throw new Exception("Cookie 安全范围");
    var rejected=false;try{SiteCookieStore.Save("www.example.com",[new("bad","x;y","www.example.com","/",null,true,false)]);}catch(InvalidDataException){rejected=true;}
    if(!rejected)throw new Exception("非法 Cookie 未拒绝");
    Console.WriteLine("站点 Cookie 范围与过期检查通过");return;
}
if(args is ["--animeflow-api-check"]){
    var x=AnimeFlowProfiles.Parse(File.ReadAllText("src/Xuji.Core/FlowRules/xfdmnext.json")).Single();
    var search=AnimeFlowProfiles.ReadResults(x,File.ReadAllText("artifacts/xfdm-search-1649.json"));
    if(search.Length!=1||search[0].Title!="冷淡的佐藤同学只对我撒娇"||search[0].Link!="3454")throw new Exception("xfdm 搜索");
    if(AnimeFlowProfiles.SearchUrl(x,"佐藤")!="https://api.xifanacg.com/rest/v1/rpc/search_animes")throw new Exception("xfdm 搜索地址");
    using(var searchBody=JsonDocument.Parse(AnimeFlowProfiles.SearchBody(x,"佐藤")))
        if(searchBody.RootElement.GetProperty("search_term").GetString()!="佐藤"||searchBody.RootElement.GetProperty("page_number").GetInt32()!=1||
           searchBody.RootElement.GetProperty("items_per_page").GetInt32()!=24)throw new Exception("xfdm 搜索正文");
    using(var detailBody=JsonDocument.Parse(AnimeFlowProfiles.DetailBody(x,"3454")))
        if(detailBody.RootElement.GetProperty("p_id").GetString()!="3454")throw new Exception("xfdm 详情正文");
    if(!AnimeFlowProfiles.SearchHeaders(x).TryGetValue("apikey",out var key)||key.Length<20)throw new Exception("xfdm 请求头");
    var hit=new SourceCandidate("TestShow",1,"AF"+Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("XFDMNEXT")))[..16],"xfdmnext",search[0].Title,search[0].Link,"精确",true);
    var links=new Dictionary<(string Line,int Episode),string>();
    var lines=AnimeFlowProfiles.ReadChapters(x,hit,File.ReadAllText("artifacts/xfdm-detail-1649.json"),links);
    if(lines.Length!=3||lines[0].Name!="稀饭新番主线-1"||lines[0].Episodes.Length!=10||lines[1].Episodes.Length!=11)throw new Exception("xfdm 线路");
    if(links[("稀饭新番主线-1",1)]!="https://next.xifanacg.com/anime/3454/play/204020")throw new Exception("xfdm 默认播放页应遵循上游模板");
    links.Clear();
    _=AnimeFlowProfiles.ReadChapters(x,hit,File.ReadAllText("artifacts/xfdm-detail-1649.json"),links,explicitLine:true);
    if(links[("稀饭新番主线-1",1)]!="https://next.xifanacg.com/anime/3454/play/204020?source=xfxf1"||
       links[("稀饭新番主线-2",1)]!="https://next.xifanacg.com/anime/3454/play/204020?source=AL"||
       links[("稀饭备用-1",1)]!="https://next.xifanacg.com/anime/3454/play/204020?source=CS")throw new Exception("xfdm 播放页");
    var g=AnimeFlowProfiles.Parse(File.ReadAllText("src/Xuji.Core/FlowRules/girigiri.json")).Single();
    var h=AnimeFlowProfiles.Parse(File.ReadAllText("src/Xuji.Core/FlowRules/huazidm.json")).Single();
    if(g.ChapterFormat!="delimited"||g.ChapterUrl==""||h.ChapterFormat!="nested"||h.EpisodePageUrl=="")throw new Exception("API v2 规则");
    Console.WriteLine($"AnimeFlow API v2 通过：xfdm {lines.Length} 线路 / {lines.Sum(l=>l.Episodes.Length)} 分集映射，girigiri 与花子规则已解析");return;
}
if(args is ["--player-link-check"]){
    var page=new Uri("https://www.moonci.com/anime/2790/play/1-1.html");
    var html=File.ReadAllText("artifacts/moonplay1606.html");
    if(!PlayerPageLink.TryRead(html,page,out var target)||target.AbsoluteUri!="https://next.xifanacg.com/anime/1021/play/15730?source=xfy2")throw new Exception("月之祠播放器地址");
    if(PlayerPageLink.TryRead("""<script>var player_aaaa={"url":"https://evil.example/x"}</script>""",page,out _))throw new Exception("跨站地址未拒绝");
    var sameOk=PlayerPageLink.TryRead("""<script>var player_aaaa={"url":"Tuzimi-1"}</script>""",new Uri("https://www.dmmiku.com/p"),out var same);
    Console.WriteLine($"sameOk={sameOk} same={same}");
    if(!sameOk||same.IdnHost!="www.dmmiku.com")throw new Exception("同站地址");
    var fsdm=new PlayPageRequest("FSDM","test",1,1,new("https://www.fsdm03.com/vodplay/BrsJJJJk-3-1.html"));
    foreach(var key in new[]{"ab1234","short-token","Tuzimi-1"}){
        var text="<script>var player_aaaa={\"url\":\""+key+"\"}</script>";
        if(!PlayerPageLink.TryRead(text,fsdm.Page,out _)||PlayerPageLink.TryFallback(fsdm,text,null,out _))
            throw new Exception("番薯把播放器编号当作了相对地址");
    }
    var otherPage=new PlayPageRequest("moon","test",1,1,page);
    if(!PlayerPageLink.TryFallback(otherPage,html,null,out _)||
        PlayerPageLink.TryFallback(otherPage,html,new PlayMedia(new("https://example.com/movie.mp4"),"GET"),out _))
        throw new Exception("兜底跳转不能覆盖已获取的媒体");
    Console.WriteLine("番薯播放器编号保留原页面，已捕获媒体不被覆盖，独立站点仍可使用播放器页");
    var candidates=new Uri[]{new("https://media.example.com:9001/main.m3u8"),
        new("https://media.example.com/list.m3u8?"+new string('x',2050)),new("https://127.0.0.1/video.mp4"),
        new("https://media.example.com/release.m3u8")};
    if(candidates.First(x=>PlayerPageLink.MediaProblem(x)==null)!=candidates[3]||
        !PlayerPageLink.MediaProblem(candidates[0])!.Contains("端口")||
        !PlayerPageLink.MediaProblem(candidates[1])!.Contains("2048")||
        candidates.Take(3).Any(x=>PlayerPageLink.MediaProblem(x)!.Contains("://")))throw new Exception("媒体候选筛选或诊断出错");
    Console.WriteLine("无效候选不抢占后续的正常播放响应，诊断不含媒体地址");
    var ricePage=otherPage with{Page=new Uri("https://next.xifanacg.com/anime/1/play/2")};
    if(PlayerPageLink.EndUnsupported(ricePage,1000,3999,true,null)||
        PlayerPageLink.EndUnsupported(ricePage,1000,7000,false,null)||
        PlayerPageLink.EndUnsupported(ricePage,1000,7000,true,new PlayMedia(candidates[3],"GET"))||
        PlayerPageLink.EndUnsupported(fsdm,1000,7000,true,null)||
        PlayerPageLink.EndUnsupported(ricePage,null,7000,true,null)||
        !PlayerPageLink.EndUnsupported(ricePage,1000,4000,true,null))
        throw new Exception("稀饭当前播放器不支持的端口未能安全结束");
    Console.WriteLine("稀饭仅在确认不支持的 MP4、完成页面检查且未获得可用地址时提前结束该线路");
    Console.WriteLine("播放器地址解析通过");return;
}
if(args is ["--resume-check",var cacheRoot,var samples]){await ResumeCheck.Run(cacheRoot,samples);return;}
if(args is ["--network-check",var ageSample]){await NetworkChecks.Run(ageSample);return;}
if(args is ["--segment-check"]){
    int attempts=0;
    var result=await SegmentTransfer.Read(()=>++attempts==1?Task.FromException<byte[]>(new HttpRequestException("interrupted")):Task.FromResult(new byte[]{42}),default);
    if(attempts!=2||result[0]!=42)throw new Exception("恢复失败");
    attempts=0;
    try{await SegmentTransfer.Read(()=>{attempts++;throw new InvalidDataException("HTTP 403");},default);throw new Exception("未拒绝");}catch(InvalidDataException){}
    if(attempts!=1)throw new Exception("拒绝访问不得重试");
    var reset=new HttpRequestException(HttpRequestError.SecureConnectionError,"handshake",new EndOfStreamException());
    var certificate=new HttpRequestException(HttpRequestError.SecureConnectionError,"handshake",new System.Security.Authentication.AuthenticationException("certificate"));
    if(!SegmentTransfer.ResetDuringHandshake(reset)||SegmentTransfer.ResetDuringHandshake(certificate))throw new Exception("TLS 分类错误");
    attempts=0;
    await SegmentTransfer.Read(()=>++attempts==1?Task.FromException<byte[]>(reset):Task.FromResult(new byte[]{7}),default);
    if(attempts!=2)throw new Exception("TLS 中断重试失败");
    int passes=0;
    void AssertSegment(bool ok,string label){if(!ok)throw new Exception(label);passes++;}
    HlsDownloadTests.Run(AssertSegment);
    await HlsFlowTests.Run(Environment.GetEnvironmentVariable("XUJI_FFMPEG")!,AssertSegment);
    Console.WriteLine($"重试与拒绝测试通过，HLS 检查 {passes} 项通过");return;
}
if(args is ["--audit-episodes",var auditDb,var mediaRoot,var calendarFiles,var auditReport]){
    RuntimePaths.TestDirectory=Path.GetDirectoryName(Path.GetFullPath(auditDb));
    using var auditStore=new Store(auditDb);
    var rows=auditStore.AuditEpisodesCore(Path.Combine(mediaRoot,"素材"),Path.Combine(mediaRoot,"番剧_拼接"),Path.Combine(mediaRoot,"工具","02-追番监控"),
        id=>JsonSerializer.Deserialize<CalendarEpisode[]>(File.ReadAllText(Path.Combine(calendarFiles,id+".json")))!,default);
    File.WriteAllText(auditReport,JsonSerializer.Serialize(rows,new JsonSerializerOptions{WriteIndented=true}));
    Console.WriteLine($"rows={rows.Length} bound={rows.Count(r=>r.Subject>0)} candidates={rows.Sum(r=>r.Candidates.Length)}");
    return;
}
if(args is ["--check-calendar",var listPath,var calendarDir]){
    Directory.CreateDirectory(calendarDir);
    foreach(var id in File.ReadAllLines(listPath).Select(int.Parse).Distinct()){
        var path=Path.Combine(calendarDir,id+".json");
        if(File.Exists(path))continue;
        try{
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(16));
            var eps=await TrackingCalendar.FetchAsync(id,timeout.Token);
            File.WriteAllText(path,JsonSerializer.Serialize(eps));
            Console.WriteLine($"{id} {eps.Length}");
        }catch(Exception e){Console.WriteLine($"{id} {e.GetType().Name} {e.Message}");}
    }
    return;
}
if(args is ["--verify-render",var sourceFile,var renderFolder]){
    Console.WriteLine(await PublicVodRender.RenderAsync(sourceFile,renderFolder,CancellationToken.None));return;
}
if(args is ["--animeflow-upstream",var upstreamRoot]){
    var sync=await AnimeFlowUpstreamTracker.SyncAsync(Path.GetFullPath(upstreamRoot));
    Console.WriteLine($"AnimeFlow upstream: {sync.SourceCount} sources; changed {sync.ChangedSources.Length}; snapshot {sync.SnapshotId}; {string.Join(",",sync.ChangedSources)}");
    return;
}
if(args is ["--animeflow-profile-audit",var profileRoot]){
    var sources=AnimeFlowUpstreamTracker.ReadLatestSources(Path.GetFullPath(profileRoot));
    var pointer=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(profileRoot,"latest.json"))).RootElement.GetProperty("SnapshotId").GetString()!;
    int compatible=0;
    foreach(var entry in sources){
        var path=Path.Combine(profileRoot,"snapshots",pointer,entry.Path);
        try{
            var profile=AnimeFlowProfiles.Parse(File.ReadAllText(path)).Single();
            Console.WriteLine($"PROFILE OK · {entry.Name} · {(profile.IsApi?profile.Method+" JSON":"XPath")}");
            compatible++;
        }catch(Exception error) when(error is InvalidDataException or IOException or JsonException){
            Console.WriteLine($"PROFILE BLOCKED · {entry.Name} · {error.GetType().Name}: {error.Message}");
        }
    }
    Console.WriteLine($"Search profile coverage {compatible}/{sources.Length}; no site requests or media downloads performed.");
    return;
}
if(args is ["--animeflow-directory-test"]){
    var focusTemp=Directory.CreateTempSubdirectory("xuji-animeflow-directory-").FullName;var focusCount=0;
    void FocusCheck(bool ok,string name){if(!ok)throw new Exception(name);Console.WriteLine("PASS "+name);focusCount++;}
    await AnimeFlowUpstreamTests.Run(focusTemp,FocusCheck);
    AnimeFlowDirectoryTests.Run(focusTemp,FocusCheck);
    Console.WriteLine($"AnimeFlow focused checks: {focusCount} passed");return;
}
if(args is ["--migration-rehearsal",var inputCopy,var outputFolder]){
    LegacyRehearsal.Run(inputCopy,outputFolder);
    return;
}
if(args is ["--legacy-audit",var snapshotPath]){
    var ledger=ArchiveReconcile.ReadLegacy(snapshotPath);
    Console.WriteLine(ledger.Summary);
    var overview=ReceiptSummary.FromHistory(ledger);
    Console.WriteLine($"上海受理日 {overview.Days.Length} · 历史受理 {overview.Total.Accepted} · 待核 {overview.Total.Issues} · 可证明公开 {overview.Total.Published}");
    return;
}
if(args is ["--readback-worker",var readbackWorker]){
    await WorkerReadbackTests.Run(readbackWorker);return;
}
var count = 0;
if(args is ["--feed-source-gates"]){await FeedFlowTests.CheckSourceGate(Path.GetTempPath(),Check);return;}
if(args is ["--render-preferences"]){RenderPreferencesTests.Run(Path.GetTempPath(),Check);return;}
void Check(bool ok, string name) { if (!ok) throw new Exception(name); Console.WriteLine("PASS " + name); count++; }
if(args is ["--lab43-flow" or "--lab43-cancel",var labWorker43,var labFfmpeg43]){
    Console.WriteLine("Lab43 runtime: "+(Store.InstalledVersion??"development"));
    if(args[0]=="--lab43-flow")await WeekLabFlowTests.Run(Path.GetFullPath(labWorker43),labFfmpeg43,Check);
    else await WeekLabCancelTests.Run(Path.GetFullPath(labWorker43),labFfmpeg43,Check);
    return;
}
if(args is ["--lab43-guard" or "--lab43-restore",var guardWorker43,var guardEncoder43]){
    Console.WriteLine("Lab43 runtime: "+(Store.InstalledVersion??"development"));
    var temp43=Directory.CreateTempSubdirectory("xuji-lab-guard-").FullName;
    if(args[0]=="--lab43-guard")await WeekLabGuardTests.Run(temp43,guardWorker43,guardEncoder43,Check);
    else await WeekLabRestoreTests.Run(temp43,guardWorker43,guardEncoder43,Check);
    return;
}
if(args is ["--edition47",var fixture47,var worker47,var encoder47]){
    Console.WriteLine("Edition47 runtime: "+(Store.InstalledVersion??"development"));
    var temp47=Directory.CreateTempSubdirectory("xuji-ed-").FullName;
    var examples47=Path.GetFullPath(fixture47);
    EditionTagTests.Run(Check);
    EditionFlowTests.Run(temp47,examples47,encoder47,Check);
    EditionGuardTests.Run(temp47,examples47,encoder47,Check);
    EditionFaultTests.Run(temp47,examples47,encoder47,Check);
    EditionRestoreTests.Run(temp47,examples47,encoder47,Check);
    EditionSweepTests.Run(temp47,examples47,encoder47,Check);
    EditionMirrorTests.Run(temp47,examples47,encoder47,Check);
    EditionWeekTests.Run(temp47,examples47,encoder47,Check);
    await EditionWorkerTests.Run(temp47,examples47,Path.GetFullPath(worker47),encoder47,Check);
    return;
}
if(args is ["--proof46",var fixture46,var worker46,var encoder46]){
    Console.WriteLine("Proof46 runtime: "+(Store.InstalledVersion??"development"));
    var temp46=Directory.CreateTempSubdirectory("xuji-proof-").FullName;
    using var proof46=await ProofSandbox.Create(temp46,Path.GetFullPath(fixture46),Path.GetFullPath(worker46),encoder46);
    await ProofFlowTests.Run(proof46,Check);
    await ProofGuardTests.Run(proof46,Check);
    await ProofExportTests.Run(proof46,Check);
    await ProofPlatformTests.Run(proof46,Check);
    await ProofPathTests.Run(proof46,Check);
    await ProofBlockTests.Run(proof46,Check);
    await ProofReceiptTests.Run(proof46,Check);
    await ProofMediaTests.Run(proof46,Check);
    return;
}
if(args is ["--sub45",_,_] or ["--sub45-worker",_,_,_]){
    Console.WriteLine("Sub45 runtime: "+(Store.InstalledVersion??"development"));
    var temp45=Directory.CreateTempSubdirectory("xuji-sub-").FullName;
    var folder45=Path.GetFullPath(args[1]);
    if(args[0]=="--sub45-worker")await SubWorkerTests.Run(temp45,folder45,Path.GetFullPath(args[2]),args[3],Check);
    else{
        SubParseTests.Run(temp45,folder45,args[2],Check);
        SubGuardTests.Run(temp45,folder45,args[2],Check);
        SubFaultTests.Run(temp45,folder45,args[2],Check);
        SubFlowTests.Run(temp45,folder45,args[2],Check);
        SubFullTests.Run(temp45,folder45,args[2],Check);
        SubMirrorTests.Run(temp45,folder45,args[2],Check);
        SubRestoreTests.Run(temp45,folder45,args[2],Check);
        SubSweepTests.Run(temp45,folder45,args[2],Check);
    }
    return;
}
if(args is ["--route44",_,_] or ["--route44-worker",_,_,_]){
    Console.WriteLine("Route44 runtime: "+(Store.InstalledVersion??"development"));
    var temp44=Directory.CreateTempSubdirectory("xuji-route-").FullName;
    var folder44=Path.GetFullPath(args[1]);
    if(args[0]=="--route44-worker")await RouteWorkerTests.Run(temp44,folder44,Path.GetFullPath(args[2]),args[3],Check);
    else{
        RouteExportTests.Run(temp44,folder44,args[2],Check);
        RouteOrderGuardTests.Run(temp44,folder44,args[2],Check);
        RouteFaultTests.Run(temp44,folder44,args[2],Check);
        RouteSweepTests.Run(temp44,folder44,args[2],Check);
        RouteRestoreTests.Run(temp44,folder44,args[2],Check);
        RouteMirrorTests.Run(temp44,folder44,args[2],Check);
        RouteHealthTests.Run(temp44,folder44,args[2],Check);
    }
    return;
}
if(args is ["--lab43"]){
    Console.WriteLine("Lab43 runtime: "+(Store.InstalledVersion??"development"));
    var temp43=Directory.CreateTempSubdirectory("xuji-lab-check-").FullName;
    WeekLabAssetsTests.Run(temp43,Check);
    WeekLabReportTests.Run(temp43,Check);
    return;
}
if(args is ["--lab43-exit",var labHost43]){
    Console.WriteLine("Lab43 runtime: "+(Store.InstalledVersion??"development"));
    await WeekLabExitTests.Run(Path.GetFullPath(labHost43),Check);
    return;
}
if(args is ["--receive42",_,_] or ["--receive42-worker",_,_,_]){
    Console.WriteLine("Receive42 runtime: "+(Store.InstalledVersion??"development"));
    var suite=Directory.CreateTempSubdirectory("xuji-receive-").FullName;
    var fixture=Path.GetFullPath(args[1]);
    if(args.Length==4){
        await ReceiveWorkerTests.Run(suite,fixture,args[2],args[3],Check);
        return;
    }
    ReceiveFlowTests.Run(suite,fixture,args[2],Check);
    ReceiveGuardTests.Run(suite,fixture,args[2],Check);
    ReceiveFaultTests.Run(suite,fixture,args[2],Check);
    ReceiveExportTests.Run(suite,fixture,args[2],Check);
    ReceiveRestoreTests.Run(suite,fixture,args[2],Check);
    await ReceiveHandoffTests.Run(suite,fixture,args[2],Check);
    await ReceiveDuplicateTests.Run(suite,fixture,args[2],Check);
    return;
}
if(args is ["--health41-worker",var workerFixtures,var healthWorker]){
    Console.WriteLine("Health41 runtime: "+(Store.InstalledVersion??"development"));
    await HealthWorkerTests.Run(Directory.CreateTempSubdirectory("xuji-health-worker-").FullName,Path.GetFullPath(workerFixtures),healthWorker,Check);
    return;
}
if(args is ["--health41",var healthExamples]){
    Console.WriteLine("Health41 runtime: "+(Store.InstalledVersion??"development"));
    var suite=Directory.CreateTempSubdirectory("xuji-health-").FullName;
    var fixture=Path.GetFullPath(healthExamples);
    HealthFlowTests.Run(suite,fixture,Check);
    HealthGuardTests.Run(suite,fixture,Check);
    HealthExportTests.Run(suite,fixture,Check);
    HealthRestoreTests.Run(suite,fixture,Check);
    HealthLegacyTests.Run(suite,fixture,Check);
    return;
}
if(args is ["--week40-worker",var example40,var worker40]){
    Console.WriteLine("Week40 runtime: "+(Store.InstalledVersion??"development"));
    await WeekWorkerTests.Run(Directory.CreateTempSubdirectory("xuji-week-worker-").FullName,
        Path.GetFullPath(example40),worker40,Check);
    return;
}
if(args is ["--week40",var folder40]){
    Console.WriteLine("Week40 runtime: "+(Store.InstalledVersion??"development"));
    var suite=Directory.CreateTempSubdirectory("xuji-week-").FullName;
    var fixture=Path.GetFullPath(folder40);
    WeekMatchesTests.Run(suite,Check);
    WeekBoardTests.Run(suite,Check);
    WeekRouteTests.Run(suite,fixture,Check);
    WeekFaultTests.Run(suite,fixture,Check);
    WeekGuardTests.Run(suite,fixture,Check);
    WeekCalendarTests.Run(suite,fixture,Check);
    return;
}
if(args is ["--desk39-worker",var fixture39,var worker39,var ffmpeg39]){
    Console.WriteLine("Desk39 runtime: "+(Store.InstalledVersion??"development"));
    await DeskMediaWorkflow.Run(Directory.CreateTempSubdirectory("xuji-desk-worker-").FullName,
        Path.GetFullPath(fixture39),worker39,ffmpeg39,Check);
    return;
}
if(args is ["--desk39",var folder39]){
    var suite=Directory.CreateTempSubdirectory("xuji-desk-").FullName;
    Console.WriteLine("Desk39 runtime: "+(Store.InstalledVersion??"development"));
    var examples39=Path.GetFullPath(folder39);
    DeskJournalTests.Run(suite,Check);
    await DeskMediaTests.Run(suite,Check);
    DeskGuardsTests.Run(suite,examples39,Check);
    DeskExportTests.Run(suite,Check);
    DeskArchiveTests.Run(suite,Check);
    DeskWaitTests.Run(suite,Check);
    return;
}
if(args is ["--sweep38-worker",var exampleFolder38,var worker38,var encoder38]){
    var suite=Directory.CreateTempSubdirectory("xuji-sweep-").FullName;
    var example=Path.GetFullPath(exampleFolder38);
    await SweepWorkerTests.Run(suite,example,worker38,Check);
    await SweepMediaTests.Run(suite,example,worker38,encoder38,Check);
    return;
}
if(args is ["--sweep38",var fixtures38]){
    var suite=Directory.CreateTempSubdirectory("xuji-search-").FullName;
    var example=Path.GetFullPath(fixtures38);
    await SweepManifestTests.Run(suite,Check);
    await SweepRouteTests.Run(suite,example,Check);
    await SweepGuardTests.Run(suite,example,Check);
    await SweepIdentityTests.Run(suite,example,Check);
    return;
}
if(args is ["--drill37-tests"]){
    var suite=Directory.CreateTempSubdirectory("xuji-drill37-").FullName;
    await RestoreInventoryTests.Run(suite,Check);
    await RestoreReceiptsTests.Run(suite,Check);
    await DrillTests.Run(suite,Check);
    await DrillExportTests.Run(suite,Check);
    await DrillDamageTests.Run(suite,Check);
    await DrillUpgradeTests.Run(suite,Check);
    return;
}
if(args is ["--drill37-worker",var w37,var f37]){
    await DrillMirrorTests.Run(Directory.CreateTempSubdirectory("xuji-restore-mirror-").FullName,f37,Check);
    await WorkerFaultTests.Run(Directory.CreateTempSubdirectory("xuji-fault37-").FullName,w37,f37,Check);return;
}
if(args is ["--mirror-examples",var mirrorFolder]){
    static void Examples35(string mirrorFolder,Action<bool,string> Check){
        var temp=Directory.CreateTempSubdirectory("xuji-mirror-example-").FullName;
        using var db=new Store(Path.Combine(temp,"test.db"));
        var scan=new LocalCatalog().Load(mirrorFolder,false,default);
        var now=DateTimeOffset.UtcNow.AddMinutes(-1);
        var item=scan.Entries.Single();
        Check(item.Status=="ok"&&item.Episodes.Except(item.Local).SequenceEqual([3])&&scan.Captured.Year==2000,"镜像样例 · 目录与明细一致，原始样例时间刻意过期");
        db.RecordScan(scan with{Captured=now},now);db.ConfirmDiscovery(scan.Site,item.Id,1,now);
        db.SetPermission(item.Id,"tracking",true);
        string ReadTest(string name)=>File.ReadAllText(Path.Combine(mirrorFolder,name));
        foreach(var source in new[]{"xfdmnext","AniCh"}){
            var id=db.SourceProviders().Single(x=>x.Name==source||x.Id==source).Id;
            var key=source.ToLowerInvariant();
            db.ImportSourcePage(id,item.Id,1,ReadTest(key+"-search.json"));
            SourceCandidate Hit()=>db.SourceCandidates(item.Id,1).Single(x=>x.Source==id);
            db.BindSource(Hit(),true);
            var file=Path.Combine(mirrorFolder,key+(source=="AniCh"?"-current":"-details")+".json");
            var local=Path.Combine(temp,Path.GetFileName(file));
            File.Copy(file,local);
            var report=db.PreviewPack(Hit(),local,source=="AniCh"?"更新集":"原声",0);
            Check(report.Status=="ok"&&report.Entries.Last().Episode==3&&report.Entries.All(x=>x.Mp4==""),"镜像样例 · "+source+" 观察不产生媒体地址");
            if(source=="AniCh")db.ImportSourceEpisodes(Hit(),ReadTest("independent.xml"),true);
        }
        Check(db.SourceRoutes(item.Id,1).Single(x=>x.Episode==3).Attachment&&db.MirrorJobs().Length==0,"镜像样例 · 独立授权 RSS 确认附件但不自动传输");
    }
    Examples35(mirrorFolder,Check);
    return;
}
if(args is ["--batch36-guards",var fg36]){
    var suite=Directory.CreateTempSubdirectory("xuji-batch-guards-").FullName;
    await BatchGuardTests.Run(suite,fg36,Check);
    await FullBatchTests.Run(suite,fg36,Check);
    return;
}
if(args is ["--batch36-examples",var workerEx36,var encoderEx36,var docEx36]){
    var suite=Directory.CreateTempSubdirectory("xuji-guide36-").FullName;
    await BatchWorkerTests.Run(suite,workerEx36,encoderEx36,Check,docEx36);
    Console.WriteLine("SYNTHETIC="+Path.Combine(Directory.GetDirectories(suite,"batch-worker-*").Single(),"fixture"));
    return;
}
if(args is ["--batch36-worker",var worker36,var encoder36]){
    await BatchWorkerTests.Run(Directory.CreateTempSubdirectory("xuji-batch-worker-").FullName,worker36,encoder36,Check);return;
}
if(args is ["--batch36-files"]){
    var suite=Directory.CreateTempSubdirectory("xuji-batch-files-").FullName;
    await BatchManifestTests.Run(suite,Check);
    await BatchAuthorTests.Run(suite,Check);
    await BatchAuditTests.Run(suite,Check);
    return;
}
if(args is ["--mirror-worker",var mirrorExe,var mirrorFfmpeg]){
    await MirrorWorkerTests.Run(Directory.CreateTempSubdirectory("xuji-mirror-worker-").FullName,mirrorExe,mirrorFfmpeg,Check);return;
}
if(args is ["--mirror-tests"]){
    var suite=Directory.CreateTempSubdirectory("xuji-mirror-tests-").FullName;
    await MirrorTransportTests.Run(suite,Check);
    await AniChSnapshotsTests.Run(suite,Check);
    await FlowDetailsTests.Run(suite,Check);
    await NativeShelfTests.Run(suite,Check);
    return;
}
if(args is ["--mirror-guards",var guardFF]){
    var suite=Directory.CreateTempSubdirectory("xuji-mirror-guards-").FullName;
    await MirrorQueueTests.Run(suite,guardFF,Check);
    await MirrorCrashTests.Run(suite,guardFF,Check);
    return;
}
if(args is ["--watch-worker",var watchExe,var watchFfmpeg]){
    await WatchWorkerTests.Run(Directory.CreateTempSubdirectory("xuji-watch-worker-").FullName,watchExe,watchFfmpeg,Check);return;
}
if(args is ["--watch-guard",var guardFfmpeg]){
    await RouteGuardTests.Run(Directory.CreateTempSubdirectory("xuji-watch-guard-").FullName,guardFfmpeg,Check);return;
}
if(args is ["--watch-tests"]){
    string suite=Directory.CreateTempSubdirectory("xuji-watch-tests-").FullName;
    await UpdateWindowTests.Run(suite,Check);
    await EpisodePackTests.Run(suite,Check);
    await ShelfFilesTests.Run(suite,Check);
    await ShelfScheduleTests.Run(suite,Check);
    await ShelfPauseTests.Run(suite,Check);
    return;
}
if(args is ["--shelf-examples",var samples41]){
    SourceOrderTests.Examples(samples41,Check);return;
}
if(args is ["--shelf-media",var encoder41]){
    await ShelfMediaTests.Run(Directory.CreateTempSubdirectory("xuji-media41-").FullName,encoder41,Check);
    return;
}
for (var bits=0; bits<8; bits++) {
 var p = new Permissions((bits&4)!=0,(bits&2)!=0,(bits&1)!=0);
 Check(p.CanUpload == (bits==7), $"02-09 upload {bits}");
 Check(! (p with { Excluded=true }).CanUpload, $"02-09 excluded {bits}");
}
var cleared = new Permissions(true,true,true).SetTracking(false).SetTracking(true);
Check(!cleared.Upload, "02-09 reopening tracking does not enable upload");
var gap = EpisodeDiff.Compare([1,2,3,4,5],[1,2,4],true);
Check(gap.Missing.SequenceEqual([3,5]), "03-15 actual set gaps");
Check(!EpisodeDiff.Compare([1,2,3],[],false).Executable, "03-15 incomplete evidence is unknown");
Console.WriteLine($"{count} checks passed; NOT full scenario acceptance");
var temp=Path.Combine(Path.GetTempPath(),"xuji-test-"+Guid.NewGuid());Directory.CreateDirectory(temp);
var source=Path.Combine(temp,"map.json");
File.WriteAllText(source,"""{"items":[{"id":"a","site":"测试番","local":"测试番","enabled":true,"downloadEnabled":true,"uploadEnabled":true}]}""");
var original=File.ReadAllBytes(source);
var db=Path.Combine(temp,"test.db");
var diagnosticDir=Directory.CreateDirectory(Path.Combine(temp,"health-fixture")).FullName;
var encoder=Path.Combine(diagnosticDir,"ffmpeg.exe");
File.WriteAllText(encoder,"non executable fixture");
using(var s=new Store(Path.Combine(temp,"health.db"))){
 bool denied=false;try{s.ConfigureEncoder(encoder);}catch(InvalidOperationException){denied=true;}
 Check(denied&&s.ConfiguredEncoder()==null,"missing probe prevents saving incomplete tool pair");
 File.WriteAllText(Path.Combine(diagnosticDir,"ffprobe.exe"),"non executable fixture");
 s.ConfigureEncoder(encoder);
 var checks=EnvironmentCheck.Read(diagnosticDir,encoder,temp);
 Check(checks.Single(x=>x.Name=="FFmpeg").Found&&checks.Single(x=>x.Name=="ffprobe").Found,"inventory reads paths without executing binaries");
 Check(!checks.Single(x=>x.Name=="旧根目录").Found&&checks.Single(x=>x.Name=="数据盘").Found,"unrelated folder not accepted as legacy root");
 foreach(var folder in new[]{"01-B站投稿流水线","02-追番监控","重构交接"})Directory.CreateDirectory(Path.Combine(diagnosticDir,folder));
 Check(EnvironmentCheck.Read(diagnosticDir,encoder,temp).Single(x=>x.Name=="旧根目录").Found,"legacy directory check uses read-only structure");
}
using(var reopened=new Store(Path.Combine(temp,"health.db"))){
 Check(reopened.ConfiguredEncoder()==encoder&&reopened.Control().Intent=="stopped","settings persist without starting worker");
 reopened.ConfigureEncoder(null);Check(reopened.ConfiguredEncoder()==null,"manual tool selection can be cleared");
}
var releaseDb=Path.Combine(temp,"install-fixture","offline.db");
using(var s=new Store(releaseDb)){
 Check(s.ActivateRelease("0.10.0")&&s.Control().Intent=="stopped","fresh installed release defaults to stopped");
 s.Import(source);s.StartDrill();s.SetTransferOnly(true);
 var old=s.Control();
 Check(!s.ActivateRelease("0.10.0")&&s.Control()==old,"same release UI reopen preserves running intent");
 Check(s.ActivateRelease("0.11.0")&&s.Control().Generation>old.Generation&&s.Control().Intent=="stopped","upgrade atomically fences prior generation");
 Check(s.IsTransferOnly()&&s.Shows().Single().Id=="a","upgrade preserves holds and library");
 bool blocked=false;try{s.ActivateRelease("0.9.0");}catch(InvalidOperationException){blocked=true;}
 Check(blocked&&s.Control().Intent=="stopped","downgrade refuses newer database without deleting it");
}
using(var reopened=new Store(releaseDb)){
 Check(!reopened.ActivateRelease("0.11.0")&&reopened.Shows().Count==1,"restart verifies release and persistent data");
}

using(var store=new Store(db)){
 Check(store.Control().Intent=="stopped","01-01 default stopped");
 Check(store.Import(source).Added==1,"import first pass");
 Check(store.Import(source).Added==0 && store.Shows().Count==1,"import idempotency");
 Check(original.SequenceEqual(File.ReadAllBytes(source)),"import source unchanged");
 store.SetPermission("a","tracking",false);store.SetPermission("a","tracking",true);
 Check(!store.Shows()[0].Upload,"02-09 persisted cascade");
 store.SeedDrill();store.SeedDrill();Check(store.Jobs().Count==3,"01-02 drill dedup");
 store.StartDrill();var generation=store.Control().Generation;store.StartDrill();Check(store.Control().Generation==generation,"01-02 repeat start idempotent");
 Check(store.Tick(generation),"simulation progresses");store.Stop();Check(!store.Tick(generation),"01-04 late callback fenced");
}
using(var store=new Store(db)){
 Check(store.Control().Intent=="stopped","01-04 stopped after reopen");
 store.StartDrill();var generation=store.Control().Generation;while(store.Tick(generation)){}
 Check(store.Jobs().All(x=>x.State=="done"),"simulation terminal states");store.Stop();
 File.WriteAllText(source,"""{"items":[{"id":"b"},{"id":"b"}]}""");
 bool rejected=false;try{store.Import(source);}catch(InvalidDataException){rejected=true;}
 Check(rejected&&store.Shows().Count==1,"duplicate source rejects whole import");
}
Console.WriteLine($"TOTAL {count} checks passed; isolated database at {temp}");
if(args.Length==2&&args[0]=="--worker"||args.Length==3&&args[0]=="--installed-worker"){
 var worker=Path.GetFullPath(args[1]);var workerDb=Path.Combine(temp,"worker.db");
 if(args[0]=="--worker")await RecoveryGuardTests.ProcessRun(temp,worker,Check);
 if(args[0]=="--installed-worker"){
  using var previous=new Store(workerDb);
  var snapshot=Path.Combine(temp,"upgrade-seed.json");File.WriteAllBytes(snapshot,original);previous.ActivateRelease("0.0.1");previous.Import(snapshot);previous.StartDrill();
  previous.SetTransferOnly(true);
 }
 var start=new System.Diagnostics.ProcessStartInfo(worker){UseShellExecute=false,CreateNoWindow=true};start.ArgumentList.Add("--db");start.ArgumentList.Add(workerDb);
 using var process=System.Diagnostics.Process.Start(start)!;
 try{
  await RuntimePaths.Send(workerDb,"status");
  using(var s=new Store(workerDb))Check(s.Control().Intent=="stopped","worker boot remains stopped");
  if(args[0]=="--installed-worker"){
   using var migrated=new Store(workerDb);
   Check(migrated.Events().Any(x=>x.Kind=="RELEASE_STOP"&&x.Detail.Contains("0.0.1 → "+args[2]+"；")),"MSI Worker detects embedded version and fences prior running intent");
   Check(migrated.IsTransferOnly()&&migrated.Shows().Single().Id=="a","MSI upgrade preserves fixture data");
  }
  if(args[0]=="--worker"){
   long prior;
   using(var initial=new Store(workerDb))prior=initial.Control().Generation;
   await RuntimePaths.Send(workerDb,"stop");
   var stale=await RuntimePaths.Send(workerDb,"drill:"+prior);
   using var stopped=new Store(workerDb);
   Check(stale.Contains("失效")&&stopped.Control().Intent=="stopped"&&stopped.Jobs().Count==0,"stop fences pending startup and seed");
   var generation=stopped.Control().Generation;
   await RuntimePaths.Send(workerDb,"drill:"+generation);
   await RuntimePaths.Send(workerDb,"drill:"+generation);
   Check(stopped.Control().Intent=="simulation"&&stopped.Control().Generation==generation+1&&stopped.Jobs().Count==3,"versioned start accepted once");
  }else await RuntimePaths.Send(workerDb,"drill");
  var firstTick=System.Diagnostics.Stopwatch.StartNew();
  using(var s=new Store(workerDb)){
   while(!process.HasExited&&firstTick.Elapsed<TimeSpan.FromSeconds(12)){
    if(s.Jobs().Any(x=>x.Stage!="发现")&&s.Continuity(DateTimeOffset.UtcNow).Count>0)break;
    await Task.Delay(100);
   }
   Console.WriteLine($"Worker first progress and sample wait: {firstTick.ElapsedMilliseconds} ms");
   Check(!process.HasExited&&s.Jobs().Any(x=>x.Stage!="发现"),"independent worker advances without UI");
  }
  using(var sampled=new Store(workerDb)){
   var report=sampled.Continuity(DateTimeOffset.UtcNow);
   Check(report.Count==1&&report.Latest?.Generation==sampled.Control().Generation&&!report.ProductionAccepted,"independent Worker collects first offline sample once");
  }
  if(args[0]=="--worker")await CollectionWorkTests.Worker(workerDb,Check);
  using var duplicate=System.Diagnostics.Process.Start(start)!;
  Check(duplicate.WaitForExit(5000),"worker singleton rejects duplicate");
  if(args[0]=="--worker"){
   using var live=new Store(workerDb);var active=live.Control();
   var stale=await RuntimePaths.Send(workerDb,"shutdown:"+(active.Generation-1));
   Check(stale.Contains("失效")&&live.Control()==active&&!process.HasExited,"01-04 停机 过期退出指令不影响新队列");
  }
  await RuntimePaths.Send(workerDb,"stop");
  string snapshot;using(var s=new Store(workerDb))snapshot=System.Text.Json.JsonSerializer.Serialize(s.Jobs());
  await Task.Delay(1800);
  using(var s=new Store(workerDb))Check(snapshot==System.Text.Json.JsonSerializer.Serialize(s.Jobs()),"worker no progress after stop");
  await RuntimePaths.Send(workerDb,"shutdown");Check(process.WaitForExit(5000),"worker shutdown exits process");
 }finally{if(!process.HasExited){try{await RuntimePaths.Send(workerDb,"shutdown");}catch{}if(!process.WaitForExit(5000))process.Kill();}}
 Console.WriteLine($"TOTAL with worker {count} checks passed");
}
if(args.Length==3&&args[0]=="--media"){
 var engine=new MediaEngine(args[1],args[2]);var inputDir=Path.Combine(temp,"source");var outputDir=Path.Combine(temp,"output");Directory.CreateDirectory(inputDir);Directory.CreateDirectory(outputDir);
 var sourceVideo=Path.Combine(inputDir,"正片.mp4");var tailVideo=Path.Combine(inputDir,"尾段.mp4");
 foreach(var target in new[]{sourceVideo,tailVideo})await MediaEngine.Run(args[1],["-nostdin","-v","error","-n","-f","lavfi","-i","testsrc2=size=1920x1080:rate=24","-f","lavfi","-i","sine=frequency=440:sample_rate=48000","-t","1","-c:v","libx264","-pix_fmt","yuv420p","-c:a","aac",target]);
 var unicodeFixture=Path.Combine(inputDir,"核对 样片 逐集","尾段.mp4");
 Directory.CreateDirectory(Path.GetDirectoryName(unicodeFixture)!);File.Copy(tailVideo,unicodeFixture);
 var previousEncoding=Console.OutputEncoding;
 try{
  System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
  Console.OutputEncoding=System.Text.Encoding.GetEncoding(936);
  var rawProbe=await MediaEngine.Run(args[2],["-v","error","-show_format","-of","json",unicodeFixture]);
  using var parsedProbe=System.Text.Json.JsonDocument.Parse(rawProbe);
  Check(parsedProbe.RootElement.GetProperty("format").GetProperty("filename").GetString()==unicodeFixture,"04-24 headless codepage 936 preserves UTF8 probe filename");
 }finally{Console.OutputEncoding=previousEncoding;}
 var before=MediaEngine.Hash(sourceVideo);var output=Path.Combine(outputDir,"测试番 S1 第01集.mp4");
 var result=await engine.Render(sourceVideo,tailVideo,output,settings:new(){Route=RenderRoute.Standard});
 Check(File.Exists(output)&&result.Media.Audio&&result.Media.Duration>1.8,"04-24 actual playable concatenated output");
 Check(result.Recipe.StartsWith("快速拼接")&&result.Factor==26&&result.Media.VideoCodec=="h264"&&result.Media.AudioCodec=="aac","04-24 compatible MP4 follows stream copy route");
 async Task<string[]> Frames(string input){
  var data=await MediaEngine.Run(args[1],["-v","error","-i",input,"-map","0:v:0","-f","framemd5","-"]);
  return data.Split('\n').Where(x=>x.Contains(',')&&!x.StartsWith('#')).Select(x=>x.Split(',').Last().Trim()).ToArray();
 }
 var originalFrames=await Frames(sourceVideo);var outputFrames=await Frames(output);
 Check(originalFrames.Length==24&&outputFrames.Length>=47&&originalFrames.SequenceEqual(outputFrames.Take(24)),"04-24 decoded main frames preserved, tail present");
 var standard=await engine.Render(sourceVideo,tailVideo,Path.Combine(outputDir,"forced.mp4"),settings:new(false,22));
 Check(standard.Recipe=="标准化软编"&&standard.Factor==22&&standard.Media.AudioRate=="48000","04-25 forced software CRF respected");
 var altered=Path.Combine(inputDir,"尾段'2.mp4");
 await MediaEngine.Run(args[1],["-nostdin","-v","error","-n","-f","lavfi","-i","color=c=blue:s=176x144:r=25","-f","lavfi","-i","sine=frequency=500:sample_rate=44100","-t","1","-c:v","libx264","-pix_fmt","yuv420p","-c:a","aac",altered]);
 var mixed=await engine.Render(sourceVideo,altered,Path.Combine(outputDir,"mixed.mp4"),settings:new(true,19));
 Check(mixed.Media.Width==1920&&mixed.Media.Height==1080&&mixed.Recipe.StartsWith("快速拼接")&&mixed.Factor==19&&mixed.Media.AudioRate=="48000","04-24 unequal size, audio rate and frame rate adapt tail only");
 await PostCoverTests.Run(temp,args[1],Check);
 await SourceCoverTests.Run(temp,args[1],Check);
 await AmbiguousInputTests.Run(temp,args[1],Check);
 await FullIntakeTests.Run(temp,args[1],Check);
 await ArrivalTests.Run(temp,args[1],sourceVideo,tailVideo,Check);
 await RenderReuseTests.Run(args[1],args[2],Check);
 await ShortBatchTests.Run(temp,args[1],args[2],sourceVideo,tailVideo,Check);
 await RevisionTests.Run(temp,args[1],sourceVideo,Check);
 await RetirementTests.Cleanup(temp,args[1],sourceVideo,Check);
 await OutputHoldTests.Run(temp,args[1],args[2],Check);
await ChunkRecycleTests.Run(temp,args[1],args[2],Check);
await MediaFallbackTests.Run(temp,args[1],args[2],sourceVideo,tailVideo,Check);
await ResolveBridgeTests.Run(temp,args[1],args[2],sourceVideo,tailVideo,Check);
await MediaIntegrityTests.Run(temp,args[1],args[2],sourceVideo,tailVideo,Check);
await ToolCheckTests.Run(temp,args[1],args[2],Check);
await StopBoundaryTests.Media(temp,args[1],Check);
 await RecipeTests.Run(temp,args[1],args[2],sourceVideo,tailVideo,Check);
 await ShelfMediaTests.Run(temp,args[1],Check);
 await FeedFlowTests.Run(temp,args[1],args[2],sourceVideo,tailVideo,Check);
 await PostCheckTests.Run(temp,args[1],args[2],sourceVideo,tailVideo,Check);
 Check(before==MediaEngine.Hash(sourceVideo),"04-24 original source bytes preserved");
 bool collision=false;try{await engine.Render(sourceVideo,tailVideo,sourceVideo);}catch(IOException){collision=true;}Check(collision,"04-25 source overwrite rejected");
 bool nested=false;try{MediaEngine.ValidateOutput(sourceVideo,tailVideo,Path.Combine(inputDir,"nested","out.mp4"));}catch(IOException){nested=true;}Check(nested,"04-25 output under source rejected");
 using var cts=new CancellationTokenSource();cts.Cancel();var cancelled=false;try{await engine.Render(sourceVideo,tailVideo,Path.Combine(outputDir,"cancelled.mp4"),cts.Token);}catch(OperationCanceledException){cancelled=true;}Check(cancelled&&!File.Exists(Path.Combine(outputDir,"cancelled.mp4")),"render cancellation does not publish");
 File.WriteAllText(Path.Combine(temp,"render-evidence.json"),System.Text.Json.JsonSerializer.Serialize(result,new System.Text.Json.JsonSerializerOptions{WriteIndented=true}));
 Console.WriteLine($"TOTAL with actual media {count} checks passed; evidence {temp}");
}
using(var store=new Store(db)){
 File.WriteAllText(source,"""{"items":[{"id":"a","site":"新站名","local":"测试番","enabled":true,"downloadEnabled":true,"uploadEnabled":true}]}""");
 var report=store.Import(source);
 Check(report.Conflicts.Length==1 && report.Conflicts[0].Fields.Contains("Site"),"import changed identity fields reported");
 Check(store.Shows()[0].Site=="测试番"&&!store.Shows()[0].Upload,"import conflict preserves local decisions");
 Check(store.LastImportReport()!.Hash==report.Hash,"import report persisted atomically");
 File.WriteAllText(source,"""{"items":[{"id":"c","enabled":"yes"}]}""");
 bool invalid=false;try{store.Import(source);}catch(InvalidDataException){invalid=true;}
 Check(invalid&&store.Shows().Count==1,"malformed permission rejects without mutation");
}
Console.WriteLine($"FINAL {count} checks passed");
using(var s=new Store(db)){
 s.SetPermission("a","upload",true);s.StartDrill();var gen=s.Control().Generation;
 var first=s.BeginOfflineSubmission("account-a","a",1,1,"v1",gen);
 var again=s.BeginOfflineSubmission("account-a","a",1,1,"v1",gen);
 Check(first.Created&&!again.Created&&first.Attempt==again.Attempt,"06-35 durable intent unique per content");
 s.MarkSubmissionUnknown(first.Attempt);
 Check(!s.BeginOfflineSubmission("account-a","a",1,1,"v1",gen).Created,"06-35 unknown never blindly replayed");
 s.Stop();s.AcceptOfflineReceipt(first.Attempt,123,"BV1TestAB123",DateTimeOffset.Parse("2026-12-15T16:01:00Z"));
 Check(s.Control().Intent=="stopped","late receipt never resumes stopped scheduler");
 Check(s.Submissions().Single().AcceptedDay=="2026-12-16","06-36 Shanghai completion day");
 s.AcceptOfflineReceipt(first.Attempt,123,"BV1TestAB123",DateTimeOffset.Parse("2026-12-15T16:01:00Z"));
 Check(s.Submissions().Count==1,"06-36 duplicate receipt idempotent");
 bool conflict=false;try{s.AcceptOfflineReceipt(first.Attempt,124,"BV1Other1234",DateTimeOffset.UtcNow);}catch(InvalidOperationException){conflict=true;}
 Check(conflict,"06-35 conflicting receipt blocked");
 bool stopped=false;try{s.BeginOfflineSubmission("account-a","a",1,2,"v1",gen);}catch(InvalidOperationException){stopped=true;}
 Check(stopped,"submission creation blocked by stop generation");
}
using(var s=new Store(db))Check(s.Submissions().Single().State=="accepted","06-35 receipt survives reopen");
Console.WriteLine($"SUBMISSION TOTAL {count} checks passed");

using(var s=new Store(db)){
 s.StartDrill();var gen=s.Control().Generation;
 var platform=new MemoryPlatform();var flow=new OfflineSubmissionFlow(s,platform);
 platform.LoseNextResponse=true;
 var lost=await flow.Execute("account-a","a",1,2,"v1",gen);
 Check(lost.State=="unknown"&&platform.SubmitCalls==1,"platform accepted response lost -> unknown");
 var reconciled=await flow.Execute("account-a","a",1,2,"v1",gen);
 Check(reconciled.State=="accepted"&&platform.SubmitCalls==1,"exact lookup reconciles without resubmit");
 platform.LoseBeforeAccept=true;
 var missing=await flow.Execute("account-a","a",1,3,"v1",gen);
 Check(missing.State=="unknown","uncertain network failure retained");
 await flow.Execute("account-a","a",1,3,"v1",gen);
 Check(platform.SubmitCalls==2,"empty lookup does not authorize blind retry");
 platform.LoseBeforeAccept=false;platform.NextCode=-702;
 var limited=await flow.Execute("account-a","a",1,4,"v1",gen);
 Check(limited.State=="throttled","platform -702 classified separately");
 await flow.Execute("account-a","a",1,4,"v1",gen);
 Check(platform.SubmitCalls==3,"throttled item not immediately resubmitted");
 var gate=s.QuotaFor("account-a")!;
 bool held=false;try{await flow.Execute("account-a","a",1,5,"v1",gen);}catch(InvalidOperationException){held=true;}
 Check(held&&platform.SubmitCalls==3&&!s.Submissions().Any(x=>x.Account=="account-a"&&x.Episode==5),"account cooldown blocks new intents");
 Check((await flow.Execute("account-a","a",1,2,"v1",gen)).State=="accepted","cooldown allows readback");
 Check(!s.CheckQuota("account-a",gate.Due.AddMilliseconds(-1),()=>0),"early quota wake ignored");
 Check(s.CheckQuota("account-a",gate.Due,()=>137022)&&s.QuotaFor("account-a")!.Failures==2,"second refusal escalates cooldown");
 var next=s.QuotaFor("account-a")!;
 s.Stop();
 Check(!s.CheckQuota("account-a",next.Due.AddDays(1),()=>0),"stop overrides midnight recovery");
 s.StartDrill();gen=s.Control().Generation;
 using(var reopened=new Store(db)){
  Check(reopened.QuotaFor("account-a")==next,"quota survives reopen");
  Check(reopened.CheckQuota("account-a",next.Due.AddDays(1),()=>null)&&reopened.QuotaFor("account-a")!.Failures==3,"midnight without positive evidence stays blocked");
 }
 var due=s.QuotaFor("account-a")!.Due;
 Check(!s.CheckQuota("account-a",due,()=>{s.Stop();return 0;})&&s.QuotaFor("account-a")!=null,"late positive probe cannot override manual stop");
 s.StartDrill();gen=s.Control().Generation;
 Check(s.CheckQuota("account-a",due,()=>0)&&!s.CheckQuota("account-a",due,()=>0),"positive probe consumed only once");
 platform.NextCode=0;
 var resumed=await flow.Execute("account-a","a",1,5,"v1",gen);
 Check(resumed.State=="accepted"&&platform.SubmitCalls==4,"next queued episode resumes after probe");
 Check((await flow.Execute("account-a","a",1,5,"v1",gen)).Attempt==resumed.Attempt&&platform.SubmitCalls==4,"duplicate resume does not resubmit");
 s.Stop();
}
Console.WriteLine($"FLOW TOTAL {count} checks passed");
using(var s=new Store(db)){
 s.StartDrill();var clock=DateTimeOffset.Parse("2026-12-15T00:00:00Z");
 var lease=s.TryAcquireLease("collection:account-a","worker-a",clock,TimeSpan.FromSeconds(30));
 Check(lease!=null,"05-32 first collection lease acquired");
 using(var competing=new Store(db))Check(competing.TryAcquireLease("collection:account-a","worker-b",clock,TimeSpan.FromSeconds(30))==null,"05-32 shared page concurrent lease blocked");
 var replacement=s.TryAcquireLease("collection:account-a","worker-b",clock.AddSeconds(31),TimeSpan.FromSeconds(30));
 Check(replacement!=null&&replacement.Fence>lease!.Fence,"lease expiry increments fencing token");
 Check(!s.ReleaseLease(lease!),"stale owner cannot release replacement lease");
 Check(!s.RenewLease(lease!,clock.AddSeconds(32),TimeSpan.FromSeconds(30)),"stale owner cannot renew replacement lease");
 Check(s.RenewLease(replacement!,clock.AddSeconds(32),TimeSpan.FromSeconds(30)),"current owner renews lease");
 s.Stop();Check(!s.RenewLease(replacement!,clock.AddSeconds(33),TimeSpan.FromSeconds(30)),"stop generation invalidates heartbeat");
 Check(s.TryAcquireLease("other","worker-c",clock,TimeSpan.FromSeconds(30))==null,"stopped scheduler cannot acquire lease");
}
Console.WriteLine($"LEASE TOTAL {count} checks passed");
using(var s=new Store(db)){
 s.StartDrill();var generation=s.Control().Generation;var platformDb=Path.Combine(temp,"platform.db");
 var firstPlatform=new DurableOfflinePlatform(platformDb){LoseNextResponse=true};
 var first=await new OfflineSubmissionFlow(s,firstPlatform).Execute("restart-account","a",1,9,"v1",generation);
 Check(first.State=="unknown","durable platform lost response retained as unknown");
 var reopenedPlatform=new DurableOfflinePlatform(platformDb);
 var recovered=await new OfflineSubmissionFlow(s,reopenedPlatform).Execute("restart-account","a",1,9,"v1",generation);
 Check(recovered.State=="accepted"&&reopenedPlatform.SubmitCalls==0,"platform restart lookup recovers without submit");
 var found=await reopenedPlatform.Find("restart-account",first.Attempt,default);
 Check(found.Length==1&&found[0].Aid==recovered.Aid,"separate platform database retains exact receipt");
 Check((await reopenedPlatform.Find("different-account",first.Attempt,default)).Length==0,"platform account namespace isolated");
 s.Stop();
}
Console.WriteLine($"DURABLE TOTAL {count} checks passed");
using(var s=new Store(db)){
 s.StartDrill();var g=s.Control().Generation;var now=DateTimeOffset.Parse("2026-12-15T01:00:00Z");
 var pending=s.BeginOfflineSubmission("retry-account","a",1,20,"v1",g);s.MarkSubmissionUnknown(pending.Attempt);
 s.DeferRecovery(pending.Attempt,now,"NO_EXACT_RECEIPT");
 Check(!s.RecoveryCandidates(now).Any(x=>x.Attempt==pending.Attempt),"recovery cooldown prevents busy polling");
 Check(s.RecoveryCandidates(now.AddSeconds(31)).Any(x=>x.Attempt==pending.Attempt),"recovery becomes eligible at persisted deadline");
 var before=s.RecoveryStatus(pending.Attempt)!;s.DeferRecovery(pending.Attempt,now.AddSeconds(31),"NO_EXACT_RECEIPT");
 var after=s.RecoveryStatus(pending.Attempt)!;Check(after.Failures==2&&after.NextCheck>before.NextCheck,"recovery backoff increments persistently");
 s.Stop();Check(s.RecoveryCandidates(now.AddHours(1)).Count==0,"stop gates recovery candidates");
}
Console.WriteLine($"RECOVERY TOTAL {count} checks passed");
if(args.Length==2&&args[0]=="--recovery-worker"){
 var recoveryDb=Path.Combine(temp,"recovery-worker.db");var fixture=Path.Combine(temp,"worker-fixture.json");File.WriteAllBytes(fixture,original);
 string missingId,acceptedId;
 using(var s=new Store(recoveryDb)){
  s.Import(fixture);s.StartDrill();var g=s.Control().Generation;
  missingId=s.BeginOfflineSubmission("recovery-test","a",1,1,"v1",g).Attempt;s.MarkSubmissionUnknown(missingId);
  acceptedId=s.BeginOfflineSubmission("recovery-test","a",1,2,"v1",g).Attempt;s.MarkSubmissionUnknown(acceptedId);
 }
 await new DurableOfflinePlatform(recoveryDb+".simulated-platform.db").Submit("recovery-test",acceptedId,default);
 var start=new System.Diagnostics.ProcessStartInfo(Path.GetFullPath(args[1])){UseShellExecute=false,CreateNoWindow=true};start.ArgumentList.Add("--db");start.ArgumentList.Add(recoveryDb);
 using var process=System.Diagnostics.Process.Start(start)!;
 try{
  await RuntimePaths.Send(recoveryDb,"status");bool recovered=false;
  for(int poll=0;poll<20;poll++){using var s=new Store(recoveryDb);recovered=s.Submissions().Single(x=>x.Attempt==acceptedId).State=="accepted";if(recovered&&s.RecoveryStatus(missingId)!=null)break;await Task.Delay(250);}
  using(var s=new Store(recoveryDb)){
   Check(recovered,"worker process recovers persisted external success");
   Check(s.Submissions().Single(x=>x.Attempt==missingId).State=="unknown","worker preserves unresolved unknown");
   Check(s.RecoveryStatus(missingId)?.Failures==1,"unresolved attempt backed off without starving next item");
  }
  await RuntimePaths.Send(recoveryDb,"shutdown");Check(process.WaitForExit(5000),"recovery worker clean shutdown");
 }finally{if(!process.HasExited){try{await RuntimePaths.Send(recoveryDb,"shutdown");}catch{}if(!process.WaitForExit(5000))process.Kill();}}
 Console.WriteLine($"RECOVERY PROCESS TOTAL {count} checks passed");
}
using(var s=new Store(db)){
 s.StartDrill();s.SetScopePaused("upload","",true);
 Check(!s.CanRunScope("upload","a")&&s.CanRunScope("preparation","a"),"01-05 upload pause does not freeze preparation");
 bool blocked=false;try{s.BeginOfflineSubmission("pause-account","a",1,30,"v1",s.Control().Generation);}catch(InvalidOperationException){blocked=true;}Check(blocked,"01-05 paused upload blocks new submission");
 s.SetScopePaused("upload","",false);s.SetScopePaused("show","a",true);
 Check(!s.CanRunScope("upload","a")&&s.CanRunScope("upload","other"),"01-05 per-show pause isolation");
}
using(var s=new Store(db)){
 Check(!s.CanRunScope("preparation","a"),"01-05 show pause survives database reopen");s.Stop();s.SetScopePaused("show","a",false);
 Check(!s.CanRunScope("upload","a")&&s.Control().Intent=="stopped","01-05 scope resume never clears global stop");
}
Console.WriteLine($"PAUSE TOTAL {count} checks passed");
if(args.Length==3&&args[0]=="--media"){
 using var s=new Store(db);s.StartDrill();
 var input=Path.Combine(temp,"source");var target=Path.Combine(temp,"queued-output","queued.mp4");
 var queued=s.EnqueueRender("a",Path.Combine(input,"正片.mp4"),Path.Combine(input,"尾段.mp4"),target,args[1],args[2]);
 Check(s.EnqueueRender("a",Path.Combine(input,"正片.mp4"),Path.Combine(input,"尾段.mp4"),target,args[1],args[2])==queued,"render enqueue idempotent by output and fingerprint");
 s.SetScopePaused("preparation","",true);Check(s.ClaimRender()==null,"render queue respects preparation pause");s.SetScopePaused("preparation","",false);
 Check(await RenderQueueRunner.RunOne(db,default),"persistent render queue executes actual media");
 Check(s.RenderJobs().Single().State=="completed"&&File.Exists(target),"render completed only after validated file and evidence");
 s.EnqueueRender("a",Path.Combine(input,"正片.mp4"),Path.Combine(input,"尾段.mp4"),Path.Combine(temp,"queued-output","interrupted.mp4"),args[1],args[2]);
 Check(s.ClaimRender()!=null,"second render claimed");s.RecoverInterruptedRenders();
 Check(s.RenderJobs().Any(x=>x.State=="needs_review"),"interrupted rendering not blindly restarted");
 s.SetPermission("a","tracking",true);s.SetPermission("a","download",true);s.SetPermission("a","upload",true);
 s.BindDelivery(queued,3,91);
 File.AppendAllText(target,"changed");
 var offline=new MemoryPlatform();
 await s.ProcessDelivery(offline,default);
 Check(s.Deliveries().Single().State=="成片证据不符"&&offline.SubmitCalls==0,"tampered synthetic output blocked before submission");
 Check(s.Transfers().Single().State=="校验失败","transfer rejects digest mismatch");
 var review=s.RenderJobs().Single(x=>x.State=="needs_review");s.RetryRenderJob(review.Id);s.CancelRenderJob(review.Id);Check(s.RenderJobs().Single(x=>x.Id==review.Id).State=="cancelled","queued render cancels without touching files");s.RetryRenderJob(review.Id);var active=s.ClaimRender()!;s.CancelRenderJob(active.Id);Check(!s.RenderStillAllowed(active),"active render cancellation closes publication gate");s.FinishRender(active,null,"CANCELLED");Check(s.RenderJobs().Single(x=>x.Id==active.Id).State=="cancelled","cancelled render terminal state persisted");bool deny=false;try{s.RetryRenderJob(queued);}catch(InvalidOperationException){deny=true;}Check(deny,"completed render cannot blindly requeue");s.Stop();
}
Console.WriteLine($"QUEUE TOTAL {count} checks passed");

if(args.Length==4&&args[0]=="--media-worker"){
 var workerDb=Path.Combine(temp,"media-worker.db");var fixtures=Path.Combine(temp,"worker-media-source");Directory.CreateDirectory(fixtures);var left=Path.Combine(fixtures,"source.mp4");var right=Path.Combine(fixtures,"tail.mp4");
 foreach(var target in new[]{left,right})await MediaEngine.Run(args[2],["-nostdin","-v","error","-n","-f","lavfi","-i","testsrc2=size=1920x1080:rate=24","-f","lavfi","-i","sine=frequency=440:sample_rate=48000","-t","1","-c:v","libx264","-pix_fmt","yuv420p","-c:a","aac",target]);
 await StartFenceTests.Run(temp,args[1],args[2],left,right,Check);
 await RetirementTests.Run(temp,args[1],args[2],Check);
 await RevisionTests.Run(temp,args[2],left,Check,args[1]);
 var output=Path.Combine(temp,"worker-media-output","episode.mp4");var hash=MediaEngine.Hash(left);long jobId;
 using(var s=new Store(workerDb))jobId=s.EnqueueRender(s.EnsureMediaFixture(),left,right,output,args[2],args[3]);
 var start=new System.Diagnostics.ProcessStartInfo(Path.GetFullPath(args[1])){UseShellExecute=false,CreateNoWindow=true};start.ArgumentList.Add("--db");start.ArgumentList.Add(workerDb);
 using var process=System.Diagnostics.Process.Start(start)!;
 try{
  await RuntimePaths.Send(workerDb,"status");await Task.Delay(600);
  using(var s=new Store(workerDb))Check(s.RenderJobs().Single().State=="queued"&&!File.Exists(output),"worker startup does not auto-run queued renders");
  await RuntimePaths.Send(workerDb,"run-queue");bool finished=false;
  for(int poll=0;poll<100;poll++){using var s=new Store(workerDb);var state=s.RenderJobs().Single().State;finished=state=="completed";if(finished||state=="needs_review")break;await Task.Delay(200);}
  Check(finished&&File.Exists(output),"independent worker produces real media without UI");
  Check(MediaEngine.Hash(left)==hash,"worker render preserves original fixture hash");
  using(var s=new Store(workerDb))Check(s.RenderJobs().Single().Evidence.Contains("OutputHash"),"worker stores render evidence in database");
  using(var s=new Store(workerDb)){
   var show=s.EnsureMediaFixture();
   s.SetTransferOnly(true);s.BindDelivery(jobId,2,7);s.BindDelivery(jobId,2,7);
   Check(s.Deliveries().Single().State=="等待授权","delivery binding idempotent, no permission escalation");
   bool blocked=false;try{s.BindDelivery(jobId,2,8);}catch(InvalidOperationException){blocked=true;}
   Check(blocked,"cannot reuse same render for another episode");
   s.SetScopePaused("upload","",true);s.SetPermission(show,"upload",true);
   Check(s.Deliveries().Single().State=="已暂停","delivery respects upload pause");
  }
  await Task.Delay(1200);
  using(var s=new Store(workerDb)){Check(!s.Submissions().Any(),"paused worker creates no attempt");s.SetScopePaused("upload","",false);}
  for(int i=0;i<60;i++){using var s=new Store(workerDb);if(s.Transfers().SingleOrDefault()?.State=="已传完")break;await Task.Delay(200);}
  using(var s=new Store(workerDb)){
   var t=s.Transfers().Single();
   Check(t.Bytes==new FileInfo(output).Length&&t.Percent==100&&t.State=="已传完","worker streams actual output and persists progress");
   Check(!s.Submissions().Any()&&s.IsTransferOnly(),"transfer complete does not create submission intent");
   s.SetTransferOnly(false);
  }
  for(int i=0;i<60;i++){using var s=new Store(workerDb);if(s.Deliveries().Single().State=="回读一致")break;await Task.Delay(200);}
  using(var s=new Store(workerDb)){
   var row=s.Submissions().Single();
   Check(row.State=="accepted"&&row.Version==MediaEngine.Hash(output)&&row.Season==2&&row.Episode==7,"worker binds actual artifact to simulated receipt");
   Check(s.Deliveries().Single().State=="回读一致","independent fixture database confirms exact receipt");
   var firstAudit=s.SeasonAudits().Single();
   Check(firstAudit.Phase==0&&firstAudit.Due>DateTimeOffset.UtcNow.AddMinutes(4),"verified receipt schedules five minute audit");
   s.RequestSeasonAudit(jobId);
   for(int i=0;i<50&&s.SeasonAudits().Single().Checked==null;i++)await Task.Delay(150);
   Check(s.SeasonAudits().Single() is {Pending:1,Published:0,Members:0},"worker counts review separately from published");
   var review=s.SampleSnapshot(jobId);
   Check(review.Archives.Single().State=="review"&&review.Members.Length==0,"acceptance is not public or attached");
   bool Denied(Action action){try{action();return false;}catch(InvalidOperationException){return true;}}
   Check(Denied(()=>s.ApplySampleOrder(jobId,review)),"review-only collection cannot be saved");
   s.SetScopePaused("upload","",true);
   Check(Denied(()=>s.PublishSample(jobId)),"simulated approval blocked by pause");
   s.SetScopePaused("upload","",false);
   s.PublishSample(jobId);s.PublishSample(jobId);
   Check(Denied(()=>s.ApplySampleOrder(jobId,review)),"changed archive invalidates preview");
   var preview=s.SampleSnapshot(jobId);
   Check(preview.Archives.Single().State=="public"&&preview.Members.Length==0,"explicit simulated approval does not imply membership");
   Check(Denied(()=>s.ApplySampleOrder(jobId,preview with{Show="wrong"})),"cross-show order blocked");
   Check(Denied(()=>s.ApplySampleOrder(jobId,preview with{Captured=DateTimeOffset.UtcNow.AddHours(-2)})),"expired order blocked");
   s.SetPermission(row.Show,"upload",false);
   Check(Denied(()=>s.ApplySampleOrder(jobId,preview)),"revocation blocks membership update");
   s.SetPermission(row.Show,"upload",true);
   var after=s.ApplySampleOrder(jobId,preview);
   Check(CollectionReview.Confirm(preview,after,DateTimeOffset.UtcNow)&&after.Members.SequenceEqual([row.Aid]),"simulated membership persisted and independently read back");
   Check(Denied(()=>s.ApplySampleOrder(jobId,preview)),"stale membership cannot overwrite fresh state");
   Check(s.Submissions().Count==1,"membership never resubmits");
   var extra=Path.Combine(fixtures,"extra.mp4");
   await MediaEngine.Run(args[2],["-nostdin","-v","error","-n","-f","lavfi","-i","testsrc2=size=1920x1080:rate=24","-f","lavfi","-i","sine=frequency=880:sample_rate=48000","-t","1","-c:v","libx264","-pix_fmt","yuv420p","-c:a","aac",extra]);
   var extraId=s.EnqueueRender(row.Show,extra,right,Path.Combine(temp,"worker-media-output","earlier.mp4"),args[2],args[3]);
   for(int i=0;i<100&&s.RenderJobs().Single(x=>x.Id==extraId).State!="completed";i++)await Task.Delay(200);
   s.SetSampleQuotaResponse(-702);
   s.BindDelivery(extraId,2,3);
   for(int i=0;i<60&&s.QuotaFor(row.Account)==null;i++)await Task.Delay(200);
   Check(s.QuotaFor(row.Account)?.Code==-702&&s.Submissions().Single(x=>x.Episode==3).State=="throttled","worker records simulated quota refusal");
   s.SetSampleQuotaResponse(0);
   s.RequestSampleQuotaCheck();
   for(int i=0;i<60&&s.QuotaFor(row.Account)!=null;i++)await Task.Delay(200);
   Check(s.QuotaFor(row.Account)==null,"worker probes independent fixture before resume");
   for(int i=0;i<60&&s.Deliveries().Single(x=>x.RenderId==extraId).State!="回读一致";i++)await Task.Delay(200);
   Check(s.Transfers().Single(x=>x.RenderId==extraId).Reused>0,"quota retry reuses simulated transfer blocks");
   var mixed=s.SampleSnapshot(extraId);
   Check(mixed.MemberCount==1&&mixed.Archives.Count(x=>x.State=="review")==1,"new review does not displace published member");
   s.PublishSample(extraId);
   Check(s.SeasonAudits().Single().Checked==null,"same season coalesced and stale counts invalidated");
   s.RequestSeasonAudit(extraId);
   for(int i=0;i<50&&s.SeasonAudits().Single().Checked==null;i++)await Task.Delay(150);
   Check(s.SeasonAudits().Single() is {Published:2,Members:1,Status:"待排序或补入"},"worker detects membership drift without modifying order");
   var expanded=s.SampleSnapshot(jobId);
   var earlier=expanded.Archives.Single(x=>x.Episode==3).Aid;
   Check(s.ApplySampleOrder(jobId,expanded).Members.SequenceEqual([earlier,row.Aid]),"late episode 3 inserted before episode 7 without filling gaps");
  }
  await RuntimePaths.Send(workerDb,"shutdown");Check(process.WaitForExit(5000),"media worker exits on shutdown");
 }finally{if(!process.HasExited){try{await RuntimePaths.Send(workerDb,"shutdown");}catch{}if(!process.WaitForExit(5000))process.Kill();}}
 using(var s=new Store(workerDb))Check(s.RenderJobs().Count(x=>x.State=="completed")==2&&s.Control().Intent=="stopped","render result retained after worker shutdown");
 using(var s=new Store(workerDb))Check(s.Deliveries().Count(x=>x.State=="回读一致")==2&&s.Submissions().Count==2,"verified delivery persists after shutdown");
 using(var s=new Store(workerDb))Check(s.SampleSnapshot(jobId).MemberCount==2,"membership survives worker shutdown");
 using(var s=new Store(workerDb)){
  s.BackfillSeasonAudits();
  var due=s.SeasonAudits().Single().Due;
  Check(!s.AuditNextSeason(due),"stop overrides overdue audit");
  s.StartDrill();s.SetScopePaused("upload","",true);
  Check(!s.AuditNextSeason(due),"paused scope keeps audit pending");
  s.SetScopePaused("upload","",false);
  Check(!s.AuditNextSeason(due.AddMilliseconds(-1))&&s.AuditNextSeason(due),"audit fires exactly once at first boundary");
  var second=s.SeasonAudits().Single();
  Check(second.Phase==1&&second.Due==due.AddMinutes(10)&&second.Members==2&&second.Status=="全序一致","second check anchored at 15 minutes");
  Check(!s.AuditNextSeason(due)&&s.AuditNextSeason(second.Due),"duplicate wake cannot advance phase");
  s.Stop();
 }
 using(var s=new Store(workerDb)){
  var third=s.SeasonAudits().Single();
  Check(third.Phase==2&&third.Due==third.Checked!.Value.AddMinutes(15),"30 minute fallback survives reopen");
  s.StartDrill();Check(s.AuditNextSeason(third.Due)&&s.SeasonAudits().Single().Due==third.Due.AddMinutes(30),"recurring full-season fallback");
  using var fixtureDb=new Microsoft.Data.Sqlite.SqliteConnection("Data Source="+workerDb+".simulated-platform.db");
  fixtureDb.Open();
  using var change=fixtureDb.CreateCommand();
  change.CommandText="UPDATE sample_public SET position=9 WHERE position=2";
  Check(change.ExecuteNonQuery()==1,"isolated fixture injects broken member position");
  var next=s.SeasonAudits().Single().Due;
  s.AuditNextSeason(next);
  var failed=s.SeasonAudits().Single();
  Check(failed.Status=="待重试"&&failed.Failures==1&&failed.Members==null&&failed.Due==next.AddSeconds(15),"bad snapshot clears stale success and backs off");
  Check(!s.AuditNextSeason(next.AddSeconds(14))&&s.AuditNextSeason(failed.Due)&&s.SeasonAudits().Single().Due==failed.Due.AddSeconds(30),"retry backoff increases without busy loop");
  change.CommandText="UPDATE sample_public SET position=2 WHERE position=9";change.ExecuteNonQuery();
  Check(s.AuditNextSeason(failed.Due.AddSeconds(30))&&s.SeasonAudits().Single() is {Failures:0,Status:"全序一致"},"healthy readback clears failure counter");
  s.Stop();
 }
 Console.WriteLine($"MEDIA WORKER TOTAL {count} checks passed");
}
using(var s=new Store(db)){
 s.UpsertLibraryShow("newshow","新番","本地新番",["旧译名"],"321");var row=s.Shows().Single(x=>x.Id=="newshow");
 Check(!row.Tracking&&!row.Download&&!row.Upload,"02-08 new library item defaults three off");
 s.UpsertLibraryShow("newshow","更名新番","本地新番",["别名"],"321");
 Check(s.Shows().Single(x=>x.Id=="newshow").Aliases.Contains("新番"),"02-13 rename preserves historical site name");
 bool binding=false;try{s.UpsertLibraryShow("collision","其他","其他",[],"321");}catch(InvalidOperationException){binding=true;}Check(binding&&!s.Shows().Any(x=>x.Id=="collision"),"duplicate season binding rejects atomically");
 s.SetFullCompletion("newshow",true);Check(s.FullCompletion("newshow"),"03-17 explicit full completion persists");
 s.RemoveLibraryShow("newshow");Check(s.IsShowRemoved("newshow")&&!s.FullCompletion("newshow"),"library removal archives identity and closes completion");
 bool removed=false;try{s.SetPermission("newshow","tracking",true);}catch(InvalidOperationException){removed=true;}Check(removed,"archived show cannot be enabled without restore");
 s.RestoreLibraryShow("newshow");Check(!s.IsShowRemoved("newshow")&&!s.Shows().Single(x=>x.Id=="newshow").Upload,"restore does not auto-enable upload");
 var batch=s.BatchPermission(["newshow","notfound"],"tracking",true);Check(batch.Count==2&&batch.Count(x=>x.Success)==1,"batch permission reports each item separately");
}
Console.WriteLine($"LIBRARY TOTAL {count} checks passed");
using(var s=new Store(db)){
 s.StartDrill();s.SetPermission("newshow","download",true);
 Check(s.PlanFull("newshow",5,[1,2,3,4,5],[1,4]).Count==0,"ordinary gaps do not auto-enable full completion");
 s.SetFullCompletion("newshow",true);
 var plan=s.PlanFull("newshow",5,[1,2,4,5],[1,4]);
 Check(plan.Select(x=>x.Action).SequenceEqual(["本地复用","待下载","缺少来源","本地复用","待下载"]),"03-17 explicit per-episode full plan");
 s.SetScopePaused("show","newshow",true);
 Check(!s.PlanFull("newshow",5,[2,5],[]).Any(x=>x.Action=="待下载"),"scope pause prevents full completion execution");
 bool unknown=false;try{s.PlanFull("newshow",null,[],[]);}catch(InvalidOperationException){unknown=true;}
 Check(unknown&&s.FullCompletion("newshow"),"unknown site state retains explicit completion request");
 s.RemoveLibraryShow("newshow");Check(!s.CanRunScope("preparation","newshow"),"removed identity excluded from render scheduling");s.Stop();
}
Console.WriteLine($"FULL PLAN TOTAL {count} checks passed");
{
 var folder=Directory.CreateDirectory(Path.Combine(temp,"素材预览")).FullName;
 void Sample(string name,string content="abc")=>File.WriteAllText(Path.Combine(folder,name),content);
 Sample("暗机 S２ 第十二话 iq.mp4"); Sample("暗机 S2 第12集 iq (1).mp4");
 Sample("暗机 S2 第12集 cr.mp4");Sample("暗机 S1 第12集 iq.mp4");
 Sample("暗机 S2 第12集 iq.mkv");Sample("暗机 S2 第12集 iq.part.mp4");
 Sample("《暗机》 第01集.mp4");Sample("《暗机》 第01集(1).mp4","xyz");
 Sample("暗机 第3集 第4集.mp4");Sample("暗机 第1集 预告.mp4");Sample("第十集【番名】.mp4");
 var files=await Inventory.Scan(folder,default);
 Check(files.Count(x=>x.Status=="重复副本")==1,"03-20 exact hash and version duplicate");
 Check(files.Count(x=>x.Status=="内容冲突")==2,"03-20 unequal same-size copies protected");
 Check(files.Count(x=>x.Status=="身份待核")==1,"03-16 ambiguous episode blocked");
 Check(files.Count(x=>x.Status=="非正片")==1 && files.Count(x=>x.Status=="临时文件")==1,"03-16 trailer and transfer excluded");
 Check(files.Single(x=>x.Name.Contains("十二")).Target=="暗机 S2 第12集 IQ.mp4","03-16 full-width season and Chinese episode");
 Check(files.Any(x=>x.Target=="番名 第10集.mp4"),"legacy bracket title parsed");
 Check(Directory.GetFiles(folder).Length==11,"inventory does not mutate files");
 bool cancelled=false;try{await Inventory.Scan(folder,new CancellationToken(true));}catch(OperationCanceledException){cancelled=true;}
 Check(cancelled,"inventory cancellation respected");
}
Console.WriteLine($"INVENTORY TOTAL {count} checks passed");
{
 var stamp=DateTimeOffset.Parse("2026-12-15T01:00:00Z");
 ArchiveItem Item(int ep)=>new(1000+ep,"BV"+ep.ToString("D10"),ep,"public");
 var sample=new CollectionSnapshot("demo","show1",2,"123",stamp,2,[2,1],7,true,5,
    [Item(1),Item(2),Item(3),Item(4),Item(7),Item(8),Item(6) with{State="review"}],[1008,1001,1004,1007,1002]);
 var plan=CollectionReview.Analyze(sample,stamp);
 Check(plan.Rows.Single(x=>x.Episode==3).Status=="公开未入集","05-30 public missing membership is not reupload");
 Check(plan.Rows.Single(x=>x.Episode==6).Status=="审核中","05-31 pending review separate");
 Check(plan.Rows.Single(x=>x.Episode==5).Status=="未见稿件","03-15 interior gap preserved");
 Check(plan.Order.SequenceEqual([1001L,1002,1003,1004,1007,1008]),"05-31 sorted full order with gaps");
 Check(!CollectionReview.Analyze(sample with{Pages=[1]},stamp).Verified,"05-27 incomplete page set blocked");
 Check(!CollectionReview.Analyze(sample with{MemberCount=50},stamp).Verified,"05-27 count mismatch blocked");
 Check(!CollectionReview.Analyze(sample with{Members=[1001,1001,1002,1003,1004]},stamp).Verified,"05-30 duplicate member blocked");
 Check(!CollectionReview.Analyze(sample with{Members=[9999,1001,1002,1003,1004]},stamp).Verified,"05-30 foreign member requires review");
 Check(!CollectionReview.Analyze(sample,stamp.AddHours(2)).Verified,"stale snapshot cannot prove absence");
 Check(!CollectionReview.Analyze(sample with{ArchiveCount=8,Archives=[..sample.Archives,Item(3) with{Aid=2010,Bvid="BV0000002010"}]},stamp).Verified,"05-30 multiple public versions require review");
 var updated=sample with{Members=plan.Order,MemberCount=6,Captured=stamp.AddMinutes(5)};
 Check(CollectionReview.Confirm(sample,updated,stamp.AddMinutes(6)),"05-31 fresh independent readback confirms exact order");
 Check(!CollectionReview.Confirm(sample,updated with{Account="other"},stamp.AddMinutes(6)),"05-31 wrong account readback rejected");
 Check(!CollectionReview.Confirm(sample,updated with{Captured=stamp},stamp.AddMinutes(6)),"05-31 old snapshot cannot serve as readback");
}
Console.WriteLine($"COLLECTION TOTAL {count} checks passed");

if(args.SequenceEqual(["--large-transfer"]))await LargeTransfer.Run(temp,Check);

DiscoveryTests.Run(temp,Check);
FeedMonitorTests.Run(temp,Check);
FeedRefreshTests.Run(temp,Check);
FeedDownloadTests.Run(temp,Check);
ArchiveReconcileTests.Run(temp,Check);
DownloadWaitTests.Run(temp,Check);
ReceiptSummaryTests.Run(temp,Check);
if(args.Length==4&&args[0]=="--intake-worker"){
 await IntakeTests.Run(args,temp,Check);
 await InboxTests.Run(args,temp,Check);
}
await DispatchTests.Run(temp,Check);
if(args.Length==0){
    DeliveryProofTests.Run(temp,Check);
    await ScanHistoryTests.Run(temp,Check);
    await BangumiCalendarTests.Run(temp,Check);
    await AnimeFlowProfilesTests.Run(temp,Check);
    await AnimeFlowUpstreamTests.Run(temp,Check);
    await SourceMatchingTests.Run(temp,Check);
    await SourcePageTests.Run(temp,Check);
    await SourceOrderTests.Run(temp,Check);
    await FeedPauseTests.Run(temp,Check);
    await SubmissionTraceTests.Run(temp,Check);
    await ReceiptFaultTests.Run(temp,Check);
    await RecheckTests.Run(temp,Check);
    ArchiveGateTests.Run(temp,Check);
    ArchiveCaptureTests.Run(temp,Check);
    CaptureImportTests.Run(temp,Check);
    CaptureStoreTests.Run(temp,Check);
    CaptureDeskTests.Run(temp,Check);
    CatalogProbeTests.Run(temp,Check);
    CatalogWatchTests.Run(temp,Check);
    TitleLearningTests.Run(temp,Check);
    PermissionMatrixTests.Run(temp,Check);
    EpisodeMatrixTests.Run(temp,Check);
    EpisodeEvidenceTests.Run(temp,Check);
    EpisodeExportTests.Run(temp,Check);
    EpisodeWorkTests.Run(temp,Check);
    PreviewBoundaryTests.Run(temp,Check);
    CaptureDeltaTests.Run(temp,Check);
    DraftStoreTests.Run(temp,Check);
    await InventoryNamesTests.Run(temp,Check);
    await AssetWorkspaceTests.Run(temp,Check);
    await AssetReportTests.Run(temp,Check);
    await InstallAuditTests.Run(temp,Check);
    await BackupCompareTests.Run(temp,Check);
    await MigrationAuditTests.Run(temp,Check);
    MigrationReviewTests.Run(temp,Check);
    await MaterialAuditTests.Run(temp,Check);
    await FeedFlowTests.CheckSourceGate(temp,Check);
    RenderPreferencesTests.Run(temp,Check);
    BackupTests.Run(temp,Check);
    MigrationTests.Run(temp,Check);
    ReviewTests.Run(temp,Check);
    ReviewChainTests.Run(Check);
    await DispatchReviewTests.Run(temp,Check);
    SeasonRepairTests.Run(temp,Check);
    CleanupTests.Run(temp,Check);
    ContinuityTests.Run(temp,Check);
    HandoffTests.Run(temp,Check);
    CollectionWorkTests.Run(temp,Check);
    SeasonQueueTests.Run(temp,Check);
    RecoveryGuardTests.Run(temp,Check);
    StorageGateTests.Run(temp,Check);
    LedgerMigrationTests.Run(temp,Check);
    MigrationSemanticsTests.Run(temp,Check);
    await StopBoundaryTests.Run(temp,Check);
    HlsDownloadTests.Run(Check);
    AniChTests.Run(Check);
    AniChLoginTests.Run(Check);
    if(Environment.GetEnvironmentVariable("XUJI_FFMPEG") is {} hlsEncoder&&EnvironmentCheck.Pair(hlsEncoder))
        await HlsFlowTests.Run(hlsEncoder,Check);
}










