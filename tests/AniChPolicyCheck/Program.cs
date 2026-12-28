using System.Net;
using System.Text;
using Xuji.Core;
using Policy=Xuji.Core.PlaybackLineBlocklist;

var root=Directory.CreateTempSubdirectory("Xuji-AniCh-").FullName;
RuntimePaths.TestDirectory=Directory.CreateDirectory(Path.Combine(root,"Data")).FullName;
var folder=Directory.CreateDirectory(Path.Combine(root,"save")).FullName;
using var db=new Store(RuntimePaths.Database);
using var edit=new Store(RuntimePaths.Database);
const string site="AniCh";
const string url="https://media.example.org/episode.m3u8";
static string Wire(string address)=>Convert.ToBase64String(Encoding.UTF8.GetBytes(address)).Insert(3,"x");
var line=new AniChLine("简中高清",Wire(url),"测试子源",1){LineIndex=2,WorkTitle="星港"};
int passed=0;
void Check(bool ok,string name){
    if(!ok)throw new Exception(name);
    Console.WriteLine($"PASS {++passed} {name}");
}
MetadataCases.Run(Check);
{
    var initialPolicy=Policy.Read();
    var bad=line with{Caption="线路1 简中",Sort=1};
    var same=bad with{Caption="线路1 繁中",Url=Wire(url+"?sign=fresh"),Sort=67,LineIndex=67};
    var other=bad with{Caption="线路2 简中",Sort=2};
    var anonymous=bad with{Source="",Caption="简中",Url=Wire(url+"?token=secret")};
    var evidence=new ProgrammeAdReport(ProgrammeAdState.Detected,"命中",88,[new(97,"广告","私密信息")],TimeSpan.Zero);
    Check(bad.StableAdLine==same.StableAdLine&&bad.StableAdLine!=other.StableAdLine,"同源不同线路不混淆，同线路不同排序仍绑定");
    Check(!Policy.BlockDetected(site,bad.StableAdLine,evidence with{Hits=[]})&&!Policy.BlockDetected(site,bad.StableAdLine,evidence with{State=ProgrammeAdState.Suspected}),"疑似与空命中不写黑名单");
    Check(Policy.BlockDetected(site,bad.StableAdLine,evidence)&&!Policy.BlockDetected(site,same.StableAdLine,evidence),"已证实的线路只追加一次");
    var batch=Enumerable.Range(1,70).Select(i=>i==67?same:other with{Source="测试站"+i,Sort=i}).ToArray();
    Check(AniChLine.ForEpisode(batch,1).Length==69&&AniChLine.ForEpisode([same,other],1) is [{LineIndex:1}],"70 条仅剔除已命中线路，子源未整站屏蔽");
    Check(anonymous.StableAdLine==(anonymous with{Url=Wire(url+"?token=another")}).StableAdLine&&
        anonymous.StableAdLine!=(anonymous with{Url=Wire("https://media.example.org/other.m3u8")}).StableAdLine&&
        !anonymous.StableAdLine.Contains("secret")&&!anonymous.StableAdLine.Contains("example"),"匿名线路不因签名变化丢失，不记录地址，不封锁共享主机");
    Check(!Policy.Read().Last().Reason.Contains("私密"),"检测备注不保存不可信内容");
    try{Policy.Save(initialPolicy,initialPolicy);throw new Exception("过期规则覆盖了自动屏蔽");}catch(InvalidOperationException){}
    Policy.Save(Policy.Read(),initialPolicy);
    Check(AniChLine.ForEpisode([same,other],1).Length==2,"人工恢复线路立即生效");
}
async Task Denied(Func<Task> call,string text,string label){
    try{await call();}
    catch(Exception e)when(e is InvalidOperationException or InvalidDataException && e.Message.Contains(text)){
        Check(true,label);return;
    }
    throw new Exception(label+" 未拒绝");
}
HttpMessageHandler Never()=>throw new Exception("不应创建传输");
Task Save(AniChLine item,Func<HttpMessageHandler>? create=null)=>
    AniChLineCheck.SaveCheckedAsync(item,folder,default,create??Never);
Task Receive(AniChLine item,Func<HttpMessageHandler>? create=null)=>
    db.ReceiveAniChCoreAsync(100,"星港",1,item,null,default,create??Never);
async Task BlockBoth(string text,string reason,AniChLine? item=null){
    await Denied(()=>Save(item??line),text,"仅保存 · "+reason);
    await Denied(()=>Receive(item??line),text,"接收 · "+reason);
    var probe=new Fake(()=>throw new Exception("不应请求媒体"));
    var result=await AniChLineCheck.CheckCoreAsync(item??line,probe,default);
    Check(probe.Calls==0&&result.Contains(text),"首段检查 · "+reason);
}
Check(!db.SourceDownloadAllowed(site)&&line.Media?.AbsoluteUri==url,"新库默认不授权且线路夹具有效");
await Denied(()=>db.AniChWatchLinesAsync(101,"星港",1,()=>{},default,Never),"允许下载","自动选线无授权时不读取账号或媒体");
var options=new[]{
    line with{Caption="高清",Sort=0},line with{Caption="繁中",Sort=1},line with{Caption="简繁",Sort=2},
    line with{Caption="简中",Sort=3},line with{Caption="CHS",Sort=4,Episode=0},
    line with{Caption="简中",Sort=-1,Episode=2}
};
var ranked=AniChLine.ForEpisode(options,1);
Check(ranked.Select(x=>x.LineIndex).SequenceEqual([4,5,3,2,1]),"简中、简繁、繁中、未知按标注排序，原始编号稳定且跳过其他集");
Check(ranked[0].SubtitleLabel()=="简中字幕"&&ranked[^1].SubtitleLabel()=="字幕待核","无明示字幕的聚合线路不会被推定简繁");
Check(!db.SourceDownloadAllowed(site),"线路展示与排序不授予下载");
var measured=new List<AniChTiming.Result>();
int reads=0;
await AniChTiming.ReadAsync([line,options[2],line with{Url=Wire("https://two.example.org/1.m3u8")},
    line with{Url=Wire("https://two.example.org/2.m3u8")},line with{Url=Wire("https://three.example.org/3.m3u8")},
    line with{Url=Wire("https://four.example.org/4.m3u8")},line with{Url=Wire("https://four.example.org/5.m3u8")},
    line with{Url=""}],measured.Add,default,(media,ct)=>{
    if(media.Method!="GET"||media.Page!=null||media.Body!=null)throw new Exception("探测应只使用公开地址");
    Interlocked.Increment(ref reads);
    return media.Url.Host switch{
        "two.example.org"=>throw new InvalidDataException("测试拒绝"),
        "three.example.org"=>Task.FromResult<double?>(double.NaN),
        "four.example.org"=>throw new PlayRateLimitedException(TimeSpan.FromMinutes(1)),
        _=>Task.FromResult<double?>(1420.044)
    };
});
var resultRows=measured.OrderBy(r=>r.Index).ToArray();
Check(resultRows.Length==8&&reads==4&&resultRows.Take(2).All(r=>r.Seconds==1420.044),"仅查时长无须下载授权，同地址去重并保留行号");
Check(resultRows[2].Status.Contains("拒绝")&&resultRows[3].Status=="同站暂停"&&
    resultRows[5].Status.Contains("限流")&&resultRows[6].Status=="同站暂停","拒绝和限流暂停同一域名，其他站继续");
Check(resultRows[4].Seconds==null&&resultRows[7].Status.Contains("没有")&&!db.SourceDownloadAllowed(site),"非法时长和无地址不误报成功，未改下载授权");
using(var canceled=new CancellationTokenSource()){
    try{
        await AniChTiming.ReadAsync([line,line],_=>throw new Exception("取消后不应发布时长"),canceled.Token,(_,_)=>{
            canceled.Cancel();return Task.FromResult<double?>(1420);
        });
        throw new Exception("未停止时长检查");
    }catch(OperationCanceledException){Check(true,"停止检查后不继续请求或覆盖界面");}
}
await BlockBoth("允许下载","未授权");
await Denied(()=>{AniChLineCheck.RequireDownload(line);return Task.CompletedTask;},"允许下载","桌面保存前检查");
string encoder=Path.Combine(root,"ffmpeg.exe");
File.WriteAllBytes(encoder,[]);
File.WriteAllBytes(Path.Combine(root,"ffprobe.exe"),[]);
db.ConfigureEncoder(encoder);
await Denied(()=>AniChLineCheck.SaveCoreAsync(line,folder,encoder,default),"允许下载","旧隔离入口也执行来源授权");
edit.SetSourceDownload(site,true);
AniChLineCheck.RequireDownload(line);
edit.EnableSource(site,false);
await BlockBoth("允许下载","已勾选但来源停用");
edit.EnableSource(site,true);
await Denied(()=>db.AniChWatchLinesAsync(101,"星港",1,()=>{},default,Never),"登录","未登录不请求 AniCh 或媒体站");
await Denied(()=>Receive(line with{Episode=2}),"分集","拒绝集号不符");
await Denied(()=>Receive(line with{WorkTitle="另一番"}),"作品","拒绝作品不符");
var original=Policy.Read();
void Block(string label)=>Policy.Save(original,[..original,new(site,label,"测试")]);
void Reset()=>Policy.Save(Policy.Read(),original);
Block("简中 高清");
measured.Clear();
await AniChTiming.ReadAsync([line],measured.Add,default,(_,_)=>throw new Exception("不能请求已被屏蔽的线路"));
Check(measured is [{Status:"已屏蔽"}],"仅测时长也执行线路黑名单");
Check(AniChLine.ForEpisode([line,options[0]],1) is [{LineIndex:2}],"过滤黑名单再展示，不重写原线路号");
await BlockBoth("黑名单","按线路名排除");
Reset();
Block(line.Source);
await BlockBoth("黑名单","按聚合子源排除");
Reset();
await BlockBoth("黑名单","已知禁用播放地址",line with{Url=Wire("https://www.880nnn.com/play/20340-3-1/")});
void Revoke(){
    edit.SetSourceDownload(site,false);
    edit.SetSourceDownload(site,true);
}
async Task Interrupt(Action change,string reason,string text="已变化"){
    foreach(bool receive in new[]{false,true}){
        var handler=new Fake(change);
        await Denied(()=>receive?Receive(line,()=>handler):Save(line,()=>handler),text,(receive?"接收":"仅保存")+"传输中 · "+reason);
        Check(handler.Calls==1,"仅请求模拟清单一次，未触发分片请求");
        if(text=="黑名单")Reset();
    }
}
await Interrupt(Revoke,"撤权后立即恢复");
await Interrupt(()=>{edit.EnableSource(site,false);edit.EnableSource(site,true);},"停用后重新启用");
await Interrupt(()=>Block(line.Caption),"新增禁用线路","黑名单");
var probeDenied=new Fake(Revoke);
var result=await AniChLineCheck.CheckCoreAsync(line,probeDenied,default);
Check(probeDenied.Calls==1&&result.Contains("已变化"),"首段传输中撤权后恢复仍停止");
var probeOk=new Fake(()=>{},mp4:true);
Check((await AniChLineCheck.CheckCoreAsync(line with{Url=Wire("https://media.example.org/test.mp4")},probeOk,default)).StartsWith("可读")&&probeOk.Calls==1,
    "已授权可读合成 MP4 文件头");
var guard=db.AniChTransferGuard(line,default,encoder);
edit.SetSourceDownload("FSDM",false);
guard();
Check(true,"其他来源变更不影响本请求");
Parallel.For(0,8,_=>guard());
Check(true,"并行分片复核同一临时数据库");
edit.ConfigureEncoder(null);
await Denied(()=>{guard();return Task.CompletedTask;},"已变化","落盘前媒体工具变更停下");
edit.ConfigureEncoder(encoder);
var finalGuard=db.AniChTransferGuard(line,default,encoder);
Revoke();
await Denied(()=>{finalGuard();return Task.CompletedTask;},"已变化","落盘前撤权后恢复仍拒绝旧请求");
Check(!Directory.EnumerateFiles(root,"*.mp4",SearchOption.AllDirectories).Any()&&
      !Directory.EnumerateFiles(root,"E*.json",SearchOption.AllDirectories).Any()&&!db.Events().Any(x=>x.Kind=="ANICH_RENDER"),
      "未发布媒体、接收回执或出片事件");
var entry=new BangumiEntry(700001,"星港 第二季","星港 第二季",1,2026);
const string longName="转生贵族凭鉴定技能扭转人生";
var third=new BangumiEntry(530104,longName+" 第三季",longName+" 第三季",1,2026);
db.SaveBangumiCalendar([entry,third]);
string thirdShow=db.TrackBangumi(third);
db.SetPermission(thirdShow,"download",true);
var pages=new List<(string Query,long Cursor)>();
Task<AniChWatchWork> ThirdSeason(Func<long,AniChItem[]> fixture)=>db.AniChWatchWorkCoreAsync(thirdShow,3,()=>{},default,
    (query,cursor)=>{pages.Add((query,cursor));return Task.FromResult(fixture(cursor));},
    id=>id==303?Task.FromResult<AniChEpisode[]>([new(1,0,"")]):throw new Exception("不应读取其他作品分集"));
var thirdWork=await ThirdSeason(cursor=>cursor switch{
    0=>[new(301,longName,0),new(302,longName+" 第二季",0)],
    302=>[new(303,longName+" 第三季",0),new(302,longName+" 第二季",0)],
    _=>throw new Exception("回显末项后不应继续翻页")
});
Check(thirdWork.Id==303&&pages.SequenceEqual([(longName,0L),(longName,302L)]),
    "长剧名按主标题检索，末页重复游标时仍纳入新条目并严格核对季号");
await Denied(()=>ThirdSeason(cursor=>cursor==0?[new(303,longName+" 第三季",0)]:
    [new(304,longName+" S3",0),new(303,longName+" 第三季",0)]),"多个","回显游标页有第二个同季候选仍暂停");
await Denied(()=>ThirdSeason(cursor=>cursor==0?[new(303,longName+" 第三季",0)]:
    [new(303,longName+" 第二季",0)]),"不同标题","游标回显时仍检查同编号异名");
await Denied(()=>ThirdSeason(cursor=>cursor==0?[new(301,longName,0),new(302,longName+" 第二季",0),
    new(305,longName+"外传 第三季",0)]:[]),"未找到","主标题检索不接受漏季、错季或错题");
string show=db.TrackBangumi(entry);
db.SetPermission(show,"download",true);
int episodeReads=0;
Task<AniChWatchWork> Find(Func<long,AniChItem[]> page)=>db.AniChWatchWorkCoreAsync(show,2,()=>{},default,
    (title,cursor)=>title=="星港 第二季"?Task.FromResult(page(cursor)):throw new Exception("错误搜索词"),id=>{
        episodeReads++;
        if(id!=101)throw new Exception("作品编号不一致");
        return Task.FromResult<AniChEpisode[]>([
            new(5,0,"第五集"){HasResource=true,Overview="船长邀请小队出发，夜空亮起一颗星。"},
            new(2,0,""){Overview="未解析的说明 https://example.org"},new(2,0,""){Overview="未解析的说明 https://example.org"},
            new(6,0,"未播"){HasResource=true,AirDate=DateTimeOffset.UtcNow.AddDays(1),Overview="明天才会播出。"},
            new(7,0,"暂无"){HasResource=false,Overview="这里没有资源。"},new(8,0,"总集"){Special=true},
            new(9,0,"冲突"),new(9,0,"不同标题"),new(0,0,""),new(100000,0,"")]);
    });
await Denied(()=>Find(cursor=>cursor==0?[new(1,"星港",0),new(2,"星港 第三季",0)]:[]),"未找到","缺少季号或季号不符不关联");
await Denied(()=>Find(cursor=>cursor==0?[new(101,"星港 第二季",0)]:[new(102,"星港 S2",0)]),"多个","跨页出现同季多候选时暂停");
Check(episodeReads==0,"匹配不唯一不查分集");
var work=await Find(cursor=>cursor switch{0=>[new(66,"星港 第三季",0)],_=>[new(101,"星港 第二季",20)]});
Check(episodeReads==1&&work.Link=="AniCh-101"&&work.Title=="星港 第二季"&&work.Episodes.SequenceEqual([2,5]),
    "到重复末页后停止，唯一匹配后沿用上游作品和原集号，不用更新数补造连续集");
var hit=db.BindAniChCatalog(show,2,work,()=>{});
var stored=db.SaveAniChCatalog(hit,work,[],()=>{});
var mapped=db.SourceOptions(show,2).Where(x=>x.Source==site).OrderBy(x=>x.Episode).ToArray();
var actualRows=new[]{line with{Episode=8,Caption="简中"},line with{Episode=8,Caption="繁中"}};
var normalized=Store.MatchAniChEpisode(actualRows,32,8);
Check(normalized.Length==2&&normalized.All(x=>x.Episode==32)&&actualRows.All(x=>x.Episode==8)&&
    normalized[0].Caption=="简中"&&normalized[1].Caption=="繁中","AniCh 请求连号 32 回传季内集 8 时保留全部原始字幕和线路信息");
Check(Store.MatchAniChEpisode(actualRows,32,null)==actualRows&&Store.MatchAniChEpisode(actualRows,32,9)==actualRows,
    "没有日历对照或错集时不转换");
var inconsistent=new[]{actualRows[0],actualRows[1] with{Episode=9}};
Check(Store.MatchAniChEpisode(inconsistent,32,8)==inconsistent,"混合集号不可放宽匹配");
Check(stored.Status=="ok"&&mapped.Select(x=>x.Original).SequenceEqual([2,5])&&mapped.All(x=>x.Title==work.Title&&!x.Attachment),
    "确认作品后接入来源映射，保留站点原集号");
await Denied(()=>db.AniChWatchLinesAsync(mapped[0] with{Original=4},()=>{},default,Never),"变化","拒绝篡改的来源映射");
await Denied(()=>db.AniChWatchLinesAsync(mapped[0],()=>{},default,Never),"登录","来源映射有效时仍要求已有登录");
await Denied(()=>Find(cursor=>cursor==0?[new(202,"星港 第二季",0)]:[]),"原绑定","不替换已确认的同名作品");
Check(episodeReads==1,"原绑定冲突时不读取另一作品分集");
db.SaveAniChAccount(Guid.NewGuid().ToString("N"),"fixture");
Check(db.SaveAniChCatalog(hit,work,[],()=>{}).Status=="ok","登录后重新确认目录并保存单集简介");
db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));
db.StartDrill();
var verifiedRow=db.Shows().Single(s=>s.Id==show);
var onlineCheck=new SourceCheck(hit.Provider,"已绑定","已核对",2){ExactTitle=work.Title,Numbers=work.Episodes,
    Selected=work.Episodes,Line=Store.AniChCatalogLine};
var identity=Store.MarkAniChCheck(onlineCheck,work,db.Control().Generation);
db.SaveProof(verifiedRow,2,entry.Id,[],[identity]);
var now=DateTimeOffset.UtcNow;
var memo=db.RecentAniChCatalog(show,2,now);
Check(db.AniChCatalogStatus() is {Works:1,Available:2,Upcoming:1,Unavailable:1,Ambiguous:1,Extra:1,ChineseDescriptions:1},
    "目录诊断汇总可查与筛除集数，不返回简介或媒体地址");
Check(db.AniChOverview(entry.Id,5,now)=="船长邀请小队出发，夜空亮起一颗星。"&&
    db.AniChOverview(third.Id,5,now)==""&&db.AniChOverview(entry.Id,2,now)==""&&
    db.AniChOverview(entry.Id,6,now)==""&&db.AniChOverview(entry.Id,5,now.AddHours(9))=="",
    "只读同一作品同一季且未过期的中文资料，忽略链接、未播及其他作品");
Check(memo!=null&&memo.Id==101&&memo.IncludesFresh(5,now)&&!memo.IncludesFresh(4,now)&&
    !memo.IncludesFresh(5,now.AddMinutes(11)),"同一轮核实后只复用实际查到的原集号，十分钟后重查目录");
var refreshed=await Find(_=>throw new Exception("相同来源和作品不应重新搜索"));
Check(episodeReads==2&&refreshed.MatchedAt==work.MatchedAt,"定期更新分集时复用唯一绑定，保留最初的核实时间");
Check(db.RecentAniChCatalog(show,2,now.AddHours(9))==null,"八小时后重新精确匹配作品");
foreach(var changed in new[]{identity with{Selected=[2]},identity with{CatalogWork="bad"},
    identity with{Shift=2},identity with{ExactTitle="星港 第三季"},identity with{AniChGeneration=-1},identity with{AniChScreened=false}}){
    db.SaveProof(verifiedRow,2,entry.Id,[],[changed]);
    Check(db.RecentAniChCatalog(show,2,DateTimeOffset.UtcNow)==null,"分集、编号、偏移、标题或运行代次变化不复用目录");
    Check(db.AniChOverview(entry.Id,5,DateTimeOffset.UtcNow)=="","目录凭据变化后不复用简介");
}
db.SaveProof(verifiedRow,2,entry.Id,[],[identity]);
await LatestCases.Verify(db,show,entry,work,Check);
db.Stop();
db.StartDrill();
Check(db.RecentAniChCatalog(show,2,DateTimeOffset.UtcNow)==null,"停止后重开不复用上次凭证");
db.Stop();
db.ClearAniChAccount();
Check(db.AniChCatalogStatus()==null,"退出账号后清除本地 AniCh 简介快照");
var schedule=new AniChCatalogSchedule(TimeSpan.FromMilliseconds(60));
var requests=new List<long>();
Task<long> ReadClock()=>schedule.Read(()=>{requests.Add(Environment.TickCount64);return Task.FromResult(requests[^1]);},
    ()=>{},_=>{},default);
await Task.WhenAll(ReadClock(),ReadClock(),ReadClock());
Check(requests.Count==3&&requests[1]-requests[0]>=40&&requests[2]-requests[1]>=40,"跨任务元数据请求共享最短间隔");
var throttle=new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
bool held=false;
var gate=new AniChCatalogSchedule(TimeSpan.Zero);
Task<int> Enter(Func<Task<int>> send)=>gate.Read(send,()=>{if(held)throw new InvalidOperationException("已暂停");},_=>held=true,default);
var pending=Enter(()=>throttle.Task);
var queued=Enter(()=>throw new Exception("已暂停的请求不应发送"));
throttle.SetException(new InvalidDataException("HTTP 429"));
await Denied(()=>pending,"HTTP 429","站点拒绝后保存暂停");
await Denied(()=>queued,"已暂停","下一条排队请求在发送前重新检查并遵守站点暂停");
var trace=new List<string>();
var notes=new Notes();
Task<AniChWatchLine[]> Select(AniChLine[] rows,Action? guard=null,CancellationToken ct=default)=>
    db.AniChWatchCandidatesAsync(rows,"星港",1,guard??(()=>{}),ct,()=>new TimingFixture(trace),notes);
AniChLine Route(string path,string caption="简中",int order=0,long ep=1)=>line with{
    Url=Wire("https://"+path+".example.org/episode.m3u8?fixture=private"),Episode=ep,Caption=caption,Sort=order};
var tiered=await Select([Route("first","繁中"),Route("second","简繁"),Route("third","简中")]);
Check(tiered.Select(x=>Store.AniChMark(x.Origin).Language).SequenceEqual(["简繁","简中","繁中"])&&
    tiered.All(x=>x.Line.EndsWith(Store.AniChMark(x.Origin).Language)),"简中和简繁优先，繁中候补，保留真实标识");
trace.Clear();
Check((await Select([Route("other","无简中"),Route("other","高清"),
    Route("other","简中预告片"),Route("other",ep:2),Route("other",ep:0),Route("other") with{WorkTitle="另一作品"},
    Route("other") with{Url=Wire("https://127.0.0.1/test.mp4")},Route("other") with{Type="繁中"}])).Length==0&&trace.Count==0,
    "自动接力只取可确认的中文正片，排除混合集号中的无集号线路、异集、特典、冲突、未知和私网");
Block("屏蔽子源");
var chosen=await Select([Route("second","CHS",7),Route("first","简中",5),Route("first","简中",6),
    Route("removed","简中",2) with{Source="屏蔽子源"},Route("unknown","未知",1),Route("third","zh-Hans",8,0)]);
Reset();
Check(trace.SequenceEqual(["first","second","third"])&&chosen.Select(x=>x.Origin.LineIndex).SequenceEqual([3,5,6])&&
    chosen.All(x=>x.Origin.Episode==1&&x.Seconds==42.5&&x.Media is {Method:"GET",Body:null,Page:null}),
    "按上游原始编号自动选线，先过滤黑名单，同一地址只选首条，单集响应允许缺省集号");
Check(notes.Messages.All(x=>!x.Contains("private")&&!x.Contains("://"))&&chosen.All(x=>x.ToString()==x.Line&&!x.Line.Contains("://")),
    "进度与线路标识不包含媒体地址");
trace.Clear();
var survivors=await Select([Route("first"),Route("denied"),Route("denied") with{Url=Wire("https://denied.example.org/next.m3u8")},
    Route("slow"),Route("rate"),Route("missing"),Route("second")]);
Check(trace.SequenceEqual(["first","denied","slow","rate","missing","second"])&&
    survivors.Select(x=>x.Media.Url.Host).SequenceEqual(["first.example.org","second.example.org"]),
    "拒绝、限流、超时和 404 不影响独立线路，缺时长不下载");
Check(db.OnlineWatchHolds().Order().SequenceEqual(["denied.example.org","rate.example.org"])&&
    !db.OnlineWatchHolds().Contains(Store.AniChWatchHost),"仅暂停拒绝或限流的媒体域，不误停 AniCh 接口");
trace.Clear();
var audit=new AniChCandidateAudit();
var filtered=await db.AniChWatchCandidatesAsync([Route("denied"),Route("other","无字幕"),Route("other",ep:7),
    Route("other",ep:0),Route("other") with{WorkTitle="不应出现在日志"},Route("slow"),Route("slow"),Route("missing")],
    "星港",1,()=>{},default,()=>new TimingFixture(trace),notes,audit);
Check(filtered.Length==0&&trace.SequenceEqual(["slow","missing"])&&audit.Returned==8&&audit.WrongEpisode==2&&audit.TimedOut==1&&
    audit.MediaHeld==1&&audit.WrongWork==1&&audit.Conflict==1&&audit.Unlabelled==0&&audit.Subtitle==0&&audit.Failed==1&&audit.Duplicate==1,
    "无可核时长时保留分集、字幕、作品、暂停、读取和去重各自的排除数量 · "+audit.Summary());
Check(audit.Summary().Contains("媒体站暂停 1")&&!audit.Summary().Contains("private")&&
    !audit.Summary().Contains("不应出现")&&!audit.Summary().Contains("example.org"),
    "排除原因不含原始作品名、凭据或媒体地址");
Check(WatchOutcome.Classify("季内集号与连号无法唯一对应，未登记为缺集。",true)=="分集编号无法唯一对应"&&
    WatchOutcome.Classify("AniCh 当前作品未列出该集。",true)=="该作未列出此集","季号冲突和确实未列出某集分开记录");
trace.Clear();
await Denied(()=>Select([Route("first"),Route("second")],()=>{if(trace.Count!=0)throw new InvalidOperationException("授权已变化");}),
    "变化","测量后授权变化立即停止");
Check(trace.SequenceEqual(["first"]),"授权变化不再探测下一条");
trace.Clear();
using(var stop=new CancellationTokenSource()){
    try{
        await Select([Route("first"),Route("second")],()=>{if(trace.Count>0)stop.Cancel();},stop.Token);
        throw new Exception("取消后仍交付线路");
    }catch(OperationCanceledException){Check(trace.SequenceEqual(["first"]),"取消后不交付结果或请求其他线路");}
}
{
    db.UseAllAdaptedSources();
    var binding=new SourceRoute(show,1,1,"AniCh","AniCh","星港","r1",3,false){Original=1,Line="AniCh"};
    var bad=Route("missing","未知");
    var backup=Route("second","未知");
    var cold=new AniChCandidateAudit();
    trace.Clear();
    var received=await db.AniChWatchCandidatesAsync([Route("third","繁中"),Route("denied","未知"),Route("rate","未知"),
        Route("fourth","未知") with{WorkTitle="另一作品"},bad,bad,backup,Route("other","未知"),Route("first","简中")],
        "星港",1,()=>{},default,()=>new TimingFixture(trace),notes,cold,binding);
    Check(received.Length==4&&received[0].Line.Contains("简中")&&received[^1].Line.Contains("繁中")&&
        received[1..3].All(x=>x.Line.Contains("未知"))&&trace[0]=="first"&&trace[^1]=="third"&&
        !trace.Contains("denied")&&!trace.Contains("rate")&&!trace.Contains("fourth")&&
        cold.MediaHeld==2&&cold.Duplicate==1&&cold.WrongWork==1,"简中优先，排除错番、暂停和重复地址后再分配两个未标字幕名额，最后繁中");
    trace.Clear();
    var firstMissing=await db.AniChWatchCandidatesAsync([bad,backup],"星港",1,()=>{},default,
        ()=>new TimingFixture(trace),notes,new AniChCandidateAudit(),binding);
    Check(firstMissing.Length==1&&firstMissing[0].Media.Url.Host=="second.example.org","未标线路 HTTP 404 不影响后续备线");
    var missingMedia=new PlayMedia(bad.Media!,"GET");
    var stamp=DateTimeOffset.UtcNow;
    using var reopened=new Store(RuntimePaths.Database);
    Check(reopened.WatchMediaCooling(binding,bad.StableAdLine,missingMedia,stamp)&&
        !reopened.WatchMediaCooling(binding with{Episode=2},bad.StableAdLine,missingMedia,stamp)&&
        !reopened.WatchMediaCooling(binding,bad.StableAdLine,missingMedia,stamp.AddHours(1).AddSeconds(1)),
        "404 退避跨重启，仅命中同集且一小时后到期");
    var cached=new AniChCandidateAudit();
    trace.Clear();
    var next=await reopened.AniChWatchCandidatesAsync([bad,backup,Route("other","未知")],"星港",1,()=>{},default,
        ()=>new TimingFixture(trace),notes,cached,binding);
    Check(next.Length==2&&trace.Count==2&&!trace.Contains("missing")&&cached.Cooling==1&&
        cached.Summary().Contains("失败地址暂缓 1")&&!cached.Summary().Contains("private"),"已退避地址不占字幕名额，不再发出探测");
    reopened.RememberMissingMedia(binding,bad.StableAdLine,missingMedia,stamp.AddHours(1).AddSeconds(1));
    reopened.RememberMissingMedia(binding,bad.StableAdLine,missingMedia,stamp.AddHours(1).AddSeconds(2));
    Check(reopened.WatchMediaCooling(binding,bad.StableAdLine,missingMedia,stamp.AddHours(4))&&
        !reopened.WatchMediaCooling(binding,bad.StableAdLine,missingMedia,stamp.AddHours(5).AddSeconds(3)),
        "到期再失败退避四小时，同轮重复记录不额外延长");
    Check(!Store.MissingWatchMedia(new InvalidDataException("稿件 404"))&&
        !Store.MissingWatchMedia(new HttpRequestException("HTTP 404",null,HttpStatusCode.Forbidden))&&
        !Store.MissingWatchMedia(new InvalidDataException("媒体返回 HTTP 404，已停止接收。",new InvalidDataException("验证"))),
        "不从标题、权限错误或验证误判普通 404");
}
Console.WriteLine($"PASS {passed} 项，隔离临时库，模拟 HTTP，未使用外网、真实账户或媒体工具。");

sealed class Notes:IProgress<string>{
    public List<string> Messages {get;}=[];
    public void Report(string value)=>Messages.Add(value);
}
sealed class TimingFixture(List<string> trace):HttpMessageHandler{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token){
        if(request.Method!=HttpMethod.Get||request.Headers.Referrer!=null||request.Headers.Authorization!=null||
           request.Headers.Contains("Cookie")||request.Headers.Contains("_")||request.RequestUri is not {} uri||
           !uri.Host.EndsWith(".example.org",StringComparison.Ordinal)||uri.AbsolutePath!="/episode.m3u8")
            throw new Exception("仅允许无凭据的合成清单请求");
        var key=uri.Host.Split('.')[0];
        trace.Add(key);
        var status=key switch{
            "denied"=>HttpStatusCode.Forbidden,"rate"=>HttpStatusCode.TooManyRequests,
            "missing"=>HttpStatusCode.NotFound,"slow"=>throw new TimeoutException(),_=>HttpStatusCode.OK};
        return Task.FromResult(new HttpResponseMessage(status){
            RequestMessage=request,Content=new StringContent("#EXTM3U\n#EXTINF:42.5,\na.ts\n#EXT-X-ENDLIST\n")});
    }
}

sealed class Fake(Action change,bool mp4=false):HttpMessageHandler{
    public int Calls;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token){
        if(++Calls!=1||request.Method!=HttpMethod.Get||request.RequestUri?.Host!="media.example.org"||
            request.RequestUri.AbsolutePath!=(mp4?"/test.mp4":"/episode.m3u8"))throw new Exception("禁止额外请求");
        change();
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){
            RequestMessage=request,Content=mp4?new ByteArrayContent("0000ftyp00000000"u8.ToArray()):
                new StringContent("#EXTM3U\n#EXTINF:5,\na.ts\n#EXT-X-ENDLIST\n")});
    }
}
