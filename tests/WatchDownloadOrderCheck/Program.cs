using System.Net;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Xuji.Core;

var root=Directory.CreateTempSubdirectory("xuji-order-");
RuntimePaths.TestDirectory=root.FullName;
var app=root.CreateSubdirectory("app").FullName+Path.DirectorySeparatorChar;
AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY",app);
using var session=new CancellationTokenSource(TimeSpan.FromSeconds(40));
var token=session.Token;
void Check(bool ok,string message){
    if(!ok)throw new Exception(message);
    Console.WriteLine("PASS "+message);
}
Check(AppContext.BaseDirectory==app&&TrackedLocalFiles.Locate()==null,"临时库隔离");
Check(Store.EpisodeMode(12,[new("KIKU",13),new("KIKU",13),new("FSDM",12),new("AniCh",12)],false)
    is {Total:12,Providers:3,Estimated:false},"同站多线只计一次，孤立第 13 集不能推翻众数 12");
Check(Store.EpisodeMode(12,[new("KIKU",13),new("KIKU",13)],false).Total==12&&
    Store.EpisodeMode(null,[new("KIKU",13),new("FSDM",12)],false) is {Total:12,Estimated:true},
    "并列优先 Bangumi，无标称时取并列较小数并标注推定");
Check(Store.EpisodeMode(12,[new("A",14),new("B",14),new("C",15)],false) is {Total:14,Estimated:true}&&
    Store.EpisodeMode(14,[new("A",12),new("B",12)],false).Total==12,"同季多源可上调或下调总数，绝不以最大数替代众数");
Check(Store.EpisodeMode(24,[new("A",7),new("B",7)],true).Total==24&&
    Store.EpisodeMode(24,[new("A",12,true),new("B",12,true)],true).Total==12&&
    Store.EpisodeMode(null,[new("A",0),new("B",-1)],false).Total==null,"仍在播时更新进度不会截断总数，明确总数参与表决，无票未知");
Check(Store.ProgrammeTitleTotal("<title>《星港》全13集</title>","星港",0)==13&&
    Store.ProgrammeTitleTotal("<title>星港 更新至13集</title>","星港",0)==null&&
    Store.ProgrammeHeading("<title>星港 更新至13集</title>","星港",0).Complete==false&&
    Store.ProgrammeHeading("<title>星港 已完结</title>","星港",0).Complete==true&&
    Store.ProgrammeTitleTotal("<title>星港 第二季 全13集</title>","星港",0)==null,"只读当前作品明确总数，排除更新数和错季标题");
string path=RuntimePaths.Database;
var entries=new[]{"星港假期","脑洞学生会！","银河远征","风铃物语","月面车站"}
    .Select((title,i)=>new BangumiEntry(345100+i,title,title,1,2026)).ToArray();
var pages=new Dictionary<string,string>();
var subjects=new Dictionary<string,int>();
string[] shows;
void Proof(Store db,string show,bool future=false){
    var owner=db.Shows().Single(s=>s.Id==show);
    var route=db.SourceOptions(show,1).Single();
    db.SaveProof(owner,1,subjects[show],[new(12,12,future?"2099-01-01":"2025-01-01")],
        [new SourceCheck(route.Provider,"匹配","完成",1){Numbers=[12],Selected=[12],ExactTitle=route.Title,Line=route.Line}]);
}
void Sql(string sql,string show="",long due=0){
    using var connection=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path}.ToString());
    connection.Open();
    using var cmd=connection.CreateCommand();
    cmd.CommandText=sql;
    cmd.Parameters.AddWithValue("$show",show);
    cmd.Parameters.AddWithValue("$due",due);
    if(cmd.ExecuteNonQuery()==0)throw new Exception("缺少预期的重试记录");
}
void Expire(string show,int minutes)=>Sql("UPDATE watch_retry SET due=$due WHERE show=$show AND season=1 AND episode=12",
    show,DateTimeOffset.UtcNow.AddMinutes(-minutes).UtcTicks);
async Task Tick(string? expected,string note){
    // Each pass opens a new Store. The injected player fails before any
    // media, encoder or network operation. No timer or desktop is involved.
    using var db=new Store(path);
    var calls=new List<string>();
    Task<PlayMedia> Resolve(PlayPageRequest request,CancellationToken ct){
        if(request.Episode!=12||request.Season!=1||!pages.ContainsKey(request.Show))throw new Exception("跨集调用");
        calls.Add(request.Show);
        throw new TimeoutException("隔离模拟超时");
    }
    var message=await db.WatchDownloadCore("",Resolve,token,()=>throw new Exception("意外媒体访问"),
        (url,ct)=>Task.FromResult(pages.Single(pair=>url.AbsolutePath.Contains("Order"+subjects[pair.Key]+".html")).Value));
    Check((expected==null?calls.Count==0:calls.SequenceEqual([expected]))&&db.Intakes().Count==0&&!db.WatchReceivedThisPass,
        note+$" · {string.Join(",",calls)} · {message}");
}
try{
    using(var db=new Store(path)){
        db.SaveBangumiCalendar(entries);
        var encoder=Path.Combine(root.FullName,"ffmpeg.exe");
        File.WriteAllBytes(encoder,[]);
        File.WriteAllBytes(Path.Combine(root.FullName,"ffprobe.exe"),[]);
        db.ConfigureEncoder(encoder);
        db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));
        db.SetSourceDownload("FSDM",true);
        foreach(var entry in entries){
            var show=db.TrackBangumi(entry);
            subjects[show]=entry.Id;
            db.SetPermission(show,"download",true);
            string tag="Order"+entry.Id;
            var search=JsonSerializer.Serialize(new[]{new{title=entry.Name,link=$"https://www.fsdm03.com/voddetail/{tag}.html"}});
            if(db.ImportSourcePage("FSDM",show,1,search)!=1)throw new Exception("精确来源未识别");
            var hit=db.SourceCandidates(show,1).Single(s=>s.Source=="FSDM"&&s.Verdict=="精确");
            db.BindSource(hit,true);
            pages.Add(show,$"""<html><body><h1>{entry.Name}</h1><a href="/vodplay/{tag}-1-12.html">第12话</a></body></html>""");
        }
        db.StartDrill();
        shows=db.Shows().Select(s=>s.Id).ToArray();
        foreach(var show in shows){
            var hit=db.SourceCandidates(show,1).Single(s=>s.Source=="FSDM");
            await db.RefreshOnlineEpisodesCoreAsync(hit,true,new Detail(pages[show]),token,db.Control().Generation);
            Proof(db,show,show==shows[1]);
        }
        Check(shows.Length==5&&shows.All(show=>db.SourceOptions(show,1).Single().Episode==12),"五部同季同集精确映射");
    }
    await Tick(shows[0],"首次按原顺序");
    Expire(shows[0],30);
    await Tick(shows[2],"首剧超时超过冷却期，重开仍让后续新集先行，跳过未来集");
    Expire(shows[2],20);
    await Tick(shows[0],"有新集时仍重查最早到期的旧集");
    Expire(shows[0],10);
    await Tick(shows[3],"持续超时中仍轮到未尝试剧集");
    await Tick(shows[2],"重开后按到期时间选旧集，不因名称排序固定在首剧");
    await Tick(shows[4],"末尾剧集不会被重试积压挡住");
    await Tick(shows[0],"只剩已到期组时直接补位");
    await Tick(null,"未到期及未来集不抢跑");
    using(var db=new Store(path))Proof(db,shows[1]);
    Sql("INSERT INTO online_watch_hold(host,since) VALUES('www.fsdm03.com',1)");
    await Tick(null,"站点暂停时不因轮转获得下载权限");
    Sql("DELETE FROM online_watch_hold WHERE host='www.fsdm03.com'");
    await Tick(shows[1],"模拟站点复核且排期可用后接续");
    // Simulate newly available work at the head while a restored title near
    // the end of the list is also eligible. Each Tick reopens the database.
    Sql("DELETE FROM watch_retry WHERE show=$show",shows[0]);
    Sql("DELETE FROM watch_retry WHERE show=$show",shows[4]);
    await Tick(shows[4],"首部再有新候选时，恢复的后排番仍能先取得本轮机会");
    await Tick(shows[0],"后排领取后回到首部，不改变普通番权限");
    Sql("DELETE FROM watch_retry WHERE show=$show",shows[0]);
    Sql($"""
        CREATE TABLE IF NOT EXISTS bangumi_episode_meta(subject INTEGER PRIMARY KEY,total INTEGER,checked INTEGER NOT NULL);
        INSERT OR REPLACE INTO bangumi_episode_meta VALUES({subjects[shows[0]]},11,unixepoch())
        """);
    await Tick(null,"超过登记数且仅有旧映射不能发起下载");
    using(var db=new Store(path)){
        var show=shows[0];
        var row=db.Shows().Single(x=>x.Id==show);
        var route=db.SourceOptions(show,1).Single();
        var bound=db.SourceCandidates(show,1).Single(h=>h.Source=="FSDM"&&h.Bound);
        var now=DateTimeOffset.UtcNow;
        var status=new OnlineWatchStatus(show,subjects[show],1,now.AddHours(4),"已读",0);
        db.WatchStatuses();
        Check(!db.ScheduleProgrammeCheck(row,status with{Failures=1},now)&&
            db.ScheduleProgrammeCheck(row,status,now)&&!db.ScheduleProgrammeCheck(row,status,now),
            "已有超登记数映射仅提前复查一次，失败退避保留");
        var work=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(bound.Link)));
        var evidence=new SourceCheck(route.Provider,"匹配","完成",1){Numbers=[12,13],Selected=[12],ExactTitle=route.Title,
            Line=route.Line,ObservedAt=now,CatalogWork=work};
        void Record(SourceCheck source,string day="2025-01-01")=>
            db.SaveProof(row,1,subjects[show],[new(12,12,day)],[source]);
        bool Eligible()=>db.ProgrammeEpisodeAllowed(show,subjects[show],1,12);
        Record(evidence with{CatalogWork=new string('0',64)});
        Check(!Eligible(),"同名错作品标识不能证明更高集");
        Record(evidence with{ObservedAt=now.AddHours(-9)});
        Check(!Eligible(),"过期来源不能证明更高集");
        Record(evidence with{Line="简中 花絮"});
        Check(!Eligible()&&FlowDetails.Number("第13集预告")==0&&FlowDetails.Number("花絮13")==0,"花絮、预告不作正片");
        Record(evidence,"2099-01-01");
        Check(!Eligible(),"更高映射仍尊重未来排期");
        Record(evidence);
        Check(!Eligible()&&!db.ProgrammeEpisodeAllowed(show,subjects[show],1,13)&&
            db.WatchCounts()[show] is {TotalEpisodes:11,SourceLatest:null}&&
            db.PreviewDownloads(show,1).Single().Candidate=="","单个超登记集映射与未选集不改变总数和预览");
    }
    await Tick(null,"单站异常不调起下载");
    Sql($"UPDATE bangumi_episode_meta SET total=12 WHERE subject={subjects[shows[0]]}");
    await Tick(shows[0],"总集数重新核实后按正常顺序领取，没有写入虚假重试");
    Check(!Store.WatchEpisodeDue([],13,new(2026,12,28),12)&&Store.WatchEpisodeDue([],13,new(2026,12,28)),
        "无来源证据时不能推断高集，缺少总数时不推断越界");
    using(var db=new Store(path)){
        db.Stop();
        var a=new BangumiEntry(554779,"星海学生会","星海学生会",1,2026);
        var b=new BangumiEntry(530104,"晨光航线 第三季","晨光航线 第三季",1,2026);
        db.SaveBangumiCalendar([a,b]);
        foreach(var (key,item) in new[]{("ErsJJJJk",a),("ersJJJJk",b)}){
            db.UpsertLibraryShow(key,item.Name,item.Name,[],"");
            db.BindBangumi(key,item.Id);
            db.SetPermission(key,"tracking",true);
            db.SetPermission(key,"download",true);
        }
        Sql("INSERT OR REPLACE INTO bangumi_episode_meta VALUES(554779,12,unixepoch()),(530104,12,unixepoch())");
        string link="https://www.fsdm03.com/voddetail/ErsJJJJk.html";
        db.ImportSourcePage("FSDM","ErsJJJJk",1,JsonSerializer.Serialize(new[]{new{title=a.Name,link}}));
        var hit=db.SourceCandidates("ErsJJJJk",1).Single(h=>h.Source=="FSDM");
        db.BindSource(hit,true);
        var rice=db.SourceProviders().Single(p=>p.Name=="xfdmnext").Id;
        db.SetSourceDownload(rice,true);
        db.ImportSourcePage(rice,"ErsJJJJk",1,JsonSerializer.Serialize(new[]{new{title=a.Name,id=35}}));
        var second=db.SourceCandidates("ErsJJJJk",1).Single(h=>h.Source==rice);
        db.BindSource(second,true);
        db.StartDrill();
        var numbers=Enumerable.Range(1,13).ToArray();
        var html=$"<html><body><h1>{a.Name}</h1>"+string.Concat(numbers.Select(n=>
            $"<a href=\"/vodplay/ErsJJJJk-1-{n}.html\">第{n}话</a>"))+"</body></html>";
        await db.RefreshOnlineEpisodesCoreAsync(hit with{Bound=true},true,new Detail(html),token,db.Control().Generation);
        var route=db.SourceOptions("ErsJJJJk",1).Single(r=>r.Episode==13);
        var proof=new SourceCheck(route.Provider,"匹配","完成",13){Numbers=numbers,Selected=numbers,Line=route.Line,ExactTitle=a.Name,
            CatalogWork=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(link))),
            ObservedAt=DateTimeOffset.UtcNow};
        db.SaveProof(db.Shows().Single(s=>s.Id=="ErsJJJJk"),1,a.Id,[],[proof]);
        Check(db.ProgrammeEpisodeAllowed("ErsJJJJk",554779,1,12)&&!db.ProgrammeEpisodeAllowed("ErsJJJJk",554779,1,13)&&
            db.EffectiveEpisodeTotal("ErsJJJJk",554779,1)==12&&db.EffectiveEpisodeTotal("ersJJJJk",530104,3)==12&&
            db.EffectiveEpisodeTotal("ErsJJJJk",554779,3)==null&&db.EffectiveEpisodeTotal("ersJJJJk",554779,1)==null&&
            db.WatchCounts()["ersJJJJk"].SourceLatest==null,"大小写相近的作品 ID 和不同季度的来源证据互不串用");
        Sql("DELETE FROM bangumi_episode_meta WHERE subject=554779");
        Check(db.WatchCounts()["ErsJJJJk"] is {TotalEpisodes:13,TotalEstimated:true,SourceLatest:13}&&
            db.EffectiveEpisodeTotal("ersJJJJk",530104,3)==12,"无标称时同季完整目录参与滚动推定，不漏到大小写相近的另一部");
        Sql("INSERT OR REPLACE INTO bangumi_episode_meta VALUES(554779,12,unixepoch())");
        var body=JsonSerializer.Serialize(new{id=35,title=a.Name,sources=new[]{new{name="简中",
            episodes=numbers.Select(n=>new{title=$"第{n}话",id=50+n}).ToArray()}}});
        await db.RefreshOnlineEpisodesCoreAsync(second with{Bound=true},true,new Detail(body,"application/json"),token,db.Control().Generation);
        var other=db.SourceOptions("ErsJJJJk",1).Single(r=>r.Source==rice&&r.Episode==13);
        var otherProof=proof with{Provider=other.Provider,Line=other.Line,
            CatalogWork=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(second.Link)))};
        void Sources(params SourceCheck[] sites)=>db.SaveProof(db.Shows().Single(s=>s.Id=="ErsJJJJk"),1,a.Id,[],sites);
        Sources(proof,otherProof);
        Check(db.ProgrammeEpisodeAllowed("ErsJJJJk",a.Id,1,13)&&
            db.WatchCounts()["ErsJJJJk"] is {TotalEpisodes:13,TotalEstimated:true,SourceLatest:13}&&
            db.PreviewDownloads("ErsJJJJk",1).Single(p=>p.Visible.Episode==13).Candidate!="",
            "两个独立同季完整来源胜过单票登记数，下载预览一致");
        Sources(proof,otherProof with{ObservedAt=DateTimeOffset.UtcNow.AddHours(-9)});
        Check(!db.ProgrammeEpisodeAllowed("ErsJJJJk",a.Id,1,13),"过期第二源不补票");
        Sources(proof,otherProof with{ExactTitle=a.Name+" 第二季"});
        Check(!db.ProgrammeEpisodeAllowed("ErsJJJJk",a.Id,1,13),"串季第二源不补票");
        Sources(proof,otherProof with{Lines=new(){{13,"花絮"}}});
        Check(!db.ProgrammeEpisodeAllowed("ErsJJJJk",a.Id,1,13),"线路与正片映射不一致不补票");
        Sql("UPDATE bangumi_episode_meta SET total=24 WHERE subject=554779");
        Sources(proof with{ProgrammeComplete=false},otherProof with{ProgrammeComplete=false});
        Check(db.EffectiveEpisodeTotal("ErsJJJJk",a.Id,1)==24,"多站更新至 13 不能截断在播标称 24");
        Sources(proof with{ProgrammeComplete=true},otherProof with{ProgrammeComplete=true});
        Check(db.EffectiveEpisodeTotal("ErsJJJJk",a.Id,1)==13&&!db.ProgrammeEpisodeAllowed("ErsJJJJk",a.Id,1,14),
            "同季两站已完结一致下调登记数，后续集不能排片");
    }
}finally{
    SqliteConnection.ClearAllPools();
    root.Delete(true);
}

sealed class Detail(string page,string type="text/html"):HttpMessageHandler {
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)=>
        Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){RequestMessage=request,Content=new StringContent(page,System.Text.Encoding.UTF8,type)});
}
