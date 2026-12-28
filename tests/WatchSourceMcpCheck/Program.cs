using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Data.Sqlite;
using Xuji.Core;
using Xuji.Desktop;

static partial class Program{
    sealed class CatalogReply(string host,string body,HttpStatusCode status=HttpStatusCode.OK,Action? beforeReply=null,
        int retrySeconds=0):HttpMessageHandler{
        internal int Calls;
        internal bool Matched;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct){
            Calls++;ct.ThrowIfCancellationRequested();
            Matched=request.RequestUri is {Scheme:"https",UserInfo.Length:0} uri&&uri.Host==host&&(host switch{
                "www.fsdm03.com"=>uri.AbsolutePath=="/label/week.html"&&request.Method==HttpMethod.Get,
                "api.xifanacg.com"=>uri.AbsolutePath=="/rest/v1/rpc/search_animes"&&request.Method==HttpMethod.Post,
                "ani.emmmm.eu.org"=>uri.AbsolutePath=="/bangumi/search"&&request.Method==HttpMethod.Get,
                _=>false});
            beforeReply?.Invoke();
            var response=new HttpResponseMessage(status){RequestMessage=request,
                Content=new StringContent(body,Encoding.UTF8,host=="www.fsdm03.com"?"text/html":"application/json")};
            if(retrySeconds>0)response.Headers.RetryAfter=new(TimeSpan.FromSeconds(retrySeconds));
            return Task.FromResult(response);
        }
    }
    static T Complete<T>(Task<T> task){
        if(!task.IsCompleted){
            var ui=Dispatcher.CurrentDispatcher;
            var frame=new DispatcherFrame();
            task.ContinueWith(_=>ui.BeginInvoke(new Action(()=>frame.Continue=false)),TaskScheduler.Default);
            Dispatcher.PushFrame(frame);
        }
        return task.GetAwaiter().GetResult();
    }
    [STAThread] static void Main(string[] arguments){
        if(!Path.GetTempPath().StartsWith(@"E:\",StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("请设置 E 盘临时目录。");
        RuntimePaths.TestDirectory=Directory.CreateTempSubdirectory("Xuji-Sources-").FullName;
        using var db=new Store(RuntimePaths.Database);
        db.SourceProviders();
        db.OnlineWatchHolds();
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
        var pane=new CreatorWorkspace();
        if(arguments is ["--line-history"]){
            try{VerifyLineHistory(db,pane);}
            finally{app.Shutdown();}
            return;
        }
        if(arguments is ["--source-pool",var folder]){
            try{VerifySourcePool(db,pane,folder);}
            finally{app.Shutdown();}
            return;
        }
        if(arguments is ["--anich"]){
            try{VerifyAniCh(db,pane);}
            finally{app.Shutdown();}
            return;
        }
        if(arguments is ["--animeko"]){
            try{VerifyAnimeko(db,pane);}
            finally{app.Shutdown();}
            return;
        }
        if(arguments is ["--animeflow"] or ["--animeflow-live"] or ["--animeflow-live-auto"]){
            try{VerifyUpstream(db,pane,arguments[0]!="--animeflow",arguments[0]=="--animeflow-live-auto");}
            finally{app.Shutdown();}
            return;
        }
        var args=JsonSerializer.SerializeToElement(new{});
        JsonElement Read(){
            var result=pane.HandleMcpSourceControl(new("list_sources",args));
            if(result is not {Ok:true})throw new Exception("来源查询失败");
            return JsonSerializer.SerializeToElement(result.Snapshot,JsonSerializerOptions.Web);
        }
        static JsonElement Source(JsonElement snapshot,string id)=>snapshot.GetProperty("sources").EnumerateArray()
            .Single(s=>s.GetProperty("id").GetString()==id);
        static void Check(bool ok,string name){
            if(!ok)throw new InvalidOperationException(name);
            Console.WriteLine("PASS "+name);
        }
        var empty=Read();
        Check(empty.GetProperty("otherHostHolds").GetArrayLength()==0&&
            Source(empty,"FSDM").GetProperty("catalogDiagnostics").GetArrayLength()==0,"无记录时不伪造恢复或暂停状态");
        var now=DateTimeOffset.UtcNow.AddMinutes(-5);
        using var cx=new SqliteConnection("Data Source="+RuntimePaths.Database);
        cx.Open();
        using var sql=cx.CreateCommand();
        sql.CommandText="""
            INSERT INTO online_watch_hold VALUES('www.fsdm03.com',$since),('next.xifanacg.com',$since),
              ('ani.emmmm.eu.org',$since),('v-cdn.emmmm.eu.org',$since),('https://invalid.host/?privateToken',$since);
            INSERT INTO events(at,kind,detail) VALUES
              ($at,'ONLINE_WATCH_HOLD','www.fsdm03.com · 站点要求滑块验证'),
              ($at,'ONLINE_WATCH_HOLD','ani.emmmm.eu.org · https://invalid.host/?privateToken'),
              ($old,'ONLINE_WATCH_RECHECK','www.fsdm03.com · 公开周表可读');
            """;
        sql.Parameters.AddWithValue("$since",now.ToUnixTimeSeconds());
        sql.Parameters.AddWithValue("$at",now.ToString("O"));
        sql.Parameters.AddWithValue("$old",now.AddDays(-1).ToString("O"));
        sql.ExecuteNonQuery();
        var before=db.Control();
        var events=db.Events().Count;
        var snapshot=Read();
        var fs=Source(snapshot,"FSDM");
        var fsHost=fs.GetProperty("catalogDiagnostics")[0];
        Check(fs.GetProperty("catalogHeld").GetBoolean()&&fs.GetProperty("downloadAllowed").GetBoolean()&&
            fsHost.GetProperty("heldSince").GetDateTimeOffset().ToUnixTimeSeconds()==now.ToUnixTimeSeconds()&&
            fsHost.GetProperty("reason").GetString()=="站点要求滑块验证"&&!fsHost.TryGetProperty("checkResult",out _),
            "已授权与暂停分开，带时间和脱敏原因，不复用暂停前的成功结果");
        var rice=Source(snapshot,Store.FlowId("xfdmnext"));
        Check(rice.GetProperty("catalogHeld").GetBoolean()&&!rice.GetProperty("catalogDiagnostics")[0].TryGetProperty("reason",out _),
            "稀饭站点别名共用暂停，旧记录不推断历史原因");
        var ani=Source(snapshot,"AniCh");
        var extra=snapshot.GetProperty("otherHostHolds");
        Check(!ani.GetProperty("downloadAllowed").GetBoolean()&&ani.GetProperty("catalogHeld").GetBoolean()&&
            extra.GetArrayLength()==1&&extra[0].GetProperty("host").GetString()=="v-cdn.emmmm.eu.org"&&
            !snapshot.GetRawText().Contains("privateToken"),"无授权状态保留，独立媒体主机不强绑来源，不回传敏感地址");
        sql.CommandText="INSERT INTO events(at,kind,detail) VALUES($at,'ONLINE_WATCH_RECHECK','www.fsdm03.com · 站点暂停')";
        sql.ExecuteNonQuery();
        var recheck=Source(Read(),"FSDM").GetProperty("catalogDiagnostics")[0];
        Check(recheck.GetProperty("checkResult").GetString()=="站点暂停"&&recheck.GetProperty("checkedAt").GetDateTimeOffset()==now,
            "有实际复查记录才返回复查时间和结果");
        Check(db.Control()==before&&db.Events().Count==events+1&&db.OnlineWatchHolds().Length==5,
            "重复查询不改授权、主队列、站点暂停或事件记录");
        const string site="www.fsdm03.com",api="api.xifanacg.com",aniHost="ani.emmmm.eu.org";
        string riceId=Store.FlowId("xfdmnext");
        var entry=new BangumiEntry(11111,"星港","星港",2,2026);
        db.SaveBangumiCalendar([entry]);
        string show=db.TrackBangumi(entry);
        db.SetPermission(show,"download",true);
        db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));
        CreatorReply Review(string source,string host,long since,CatalogReply page)=>Complete(pane.ReviewSourceHold(
            new("review_source_hold",JsonSerializer.SerializeToElement(new{source_id=source,host,expected_held_since=since})),page));
        long original=fsHost.GetProperty("heldSinceUnix").GetInt64();
        long expired=original-3601;
        string day="""<div class="module-main tab-list"><a href="/voddetail/Test.html" title="星港">星港</a></div>""";
        string week="<html>"+string.Concat(Enumerable.Repeat(day,7))+"</html>";
        var fixture=new CatalogReply(site,week);
        Check(!Review("FSDM",site,original,fixture).Ok&&fixture.Calls==0,"复核未满一小时不发送网络请求");
        void Seed(string host,long since){
            using var insert=cx.CreateCommand();
            insert.CommandText="INSERT OR REPLACE INTO online_watch_hold VALUES($host,$since)";
            insert.Parameters.AddWithValue("$host",host);insert.Parameters.AddWithValue("$since",since);
            insert.ExecuteNonQuery();
        }
        Seed(site,expired);
        Check(!Review("FSDM",site,original,fixture).Ok&&!Review("FSDM","https://invalid.host/",expired,fixture).Ok&&
            !Review("FSDM","v-cdn.emmmm.eu.org",original,fixture).Ok&&!Review(riceId,site,expired,fixture).Ok&&fixture.Calls==0,
            "过期快照、任意网址、媒体 CDN 或来源不符都不能发起探测");
        var gate=new CatalogReply(site,week+"<script src='/_guard/html.js?slider_html'></script>");
        Check(!Review("FSDM",site,expired,gate).Ok&&gate.Calls==1&&gate.Matched&&db.OnlineWatchHolds().Contains(site)&&
            !Review("FSDM",site,expired,fixture).Ok&&fixture.Calls==0,"200 验证页面不解除，拒绝重复请求");
        Seed(site,--expired);
        var limited=new CatalogReply(site,week,HttpStatusCode.TooManyRequests,retrySeconds:7200);
        Check(!Review("FSDM",site,expired,limited).Ok&&limited.Calls==1&&
            db.WatchHostStatuses().Single(x=>x.Host==site).ReviewAfter>DateTimeOffset.UtcNow.AddMinutes(119),"429 遵守 Retry-After");
        Check(db.WatchHostStatuses().Single(x=>x.Host==site) is {CheckResult:"站点暂停",CheckReason:"HTTP 429"},
            "定点复核保留公开原因及本次复核的状态码");
        Seed(site,--expired);
        var changed=new CatalogReply(site,week,beforeReply:()=>Seed(site,original));
        Check(!Review("FSDM",site,expired,changed).Ok&&changed.Calls==1&&
            db.WatchHostStatuses().Single(x=>x.Host==site).HeldSinceUnix==original,"等待响应时后来暂停不能被旧响应清除");
        Seed(site,--expired);
        var switched=new CatalogReply(site,week,beforeReply:()=>{db.StartDrill();db.Stop();});
        Check(!Review("FSDM",site,expired,switched).Ok&&switched.Calls==1&&db.OnlineWatchHolds().Contains(site),
            "准备代次变化丢弃旧回复");
        Seed(site,--expired);
        sql.CommandText="""
            INSERT INTO online_watch VALUES($show,11111,1,$later,'当前没有可用的精确匹配 · 番薯 暂停待复核、稀饭 暂停待复核',7);
            """;
        sql.Parameters.AddWithValue("$show",show);sql.Parameters.AddWithValue("$later",DateTimeOffset.UtcNow.AddHours(12).ToUnixTimeSeconds());
        sql.ExecuteNonQuery();
        var settings=db.SourceProviders();
        db.StartDrill();
        try{
            var active=db.Control();
            var result=Review("FSDM",site,expired,fixture);
            Check(result.Ok&&result.Snapshot is SourceHoldReview{Scheduled:1}&&fixture is {Calls:1,Matched:true}&&db.Control()==active&&
                !db.OnlineWatchHolds().Contains(site)&&db.WatchStatuses().Single() is {Failures:0} state&&state.Due<=DateTimeOffset.UtcNow&&
                db.SourceProviders().SequenceEqual(settings),"同一 Prepare 代复核只恢复本目录、唤醒对应番剧，权限和运行状态不变");
        }finally{db.Stop();}
        sql.CommandText="DELETE FROM online_watch_hold WHERE host='next.xifanacg.com'";sql.ExecuteNonQuery();
        Seed(api,--expired);
        var wrong=new CatalogReply(api,"""[{"title":"别的作品","id":"99"}]""");
        Check(!Review(riceId,api,expired,wrong).Ok&&wrong is {Calls:1,Matched:true}&&db.OnlineWatchHolds().Contains(api),
            "稀饭必须核实作品，不能仅凭请求成功恢复");
        Seed(api,--expired);
        var found=new CatalogReply(api,"""[{"title":"星港","id":"99"}]""");
        Check(Review(riceId,api,expired,found).Ok&&found is {Calls:1,Matched:true}&&!db.OnlineWatchHolds().Contains(api),
            "稀饭使用内置的只读查找，核实作品才恢复");
        Seed(aniHost,--expired);
        var account=new CatalogReply(aniHost,"""[{"title":"星港","id":99}]""");
        Check(!Review("AniCh",aniHost,expired,account).Ok&&account.Calls==0,"AniCh 未授权不触发复核");
        db.SetSourceDownload("AniCh",true);
        Check(!Review("AniCh",aniHost,expired,account).Ok&&account.Calls==0,"AniCh 缺少登录不请求网络");
        db.SaveAniChAccount("isolated-fixture-session","fixture");
        Check(Review("AniCh",aniHost,expired,account).Ok&&account is {Calls:1,Matched:true}&&
            db.OnlineWatchHolds().Contains("v-cdn.emmmm.eu.org")&&!Read().GetRawText().Contains("isolated-fixture-session"),
            "AniCh 使用当前授权核实作品，保留独立媒体暂停且响应无登录信息");
        app.Shutdown();
    }
}
