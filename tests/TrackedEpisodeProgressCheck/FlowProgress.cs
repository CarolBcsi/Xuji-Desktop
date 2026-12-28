using System.Net;
using System.Text;
using Microsoft.Data.Sqlite;
using Xuji.Core;

static class FlowProgress {
    // Optional live probe reads only public title/episode metadata in a new isolated test store.
    internal static async Task Public(Store db){
        var entry=new BangumiEntry(400602,"葬送のフリーレン","葬送的芙莉莲",0,2023);
        db.SaveBangumiCalendar([entry]);
        var show=db.TrackBangumi(entry);
        foreach(string name in new[]{"AGE动漫","七色动漫","girigiri愛動漫"}){
            using var budget=new CancellationTokenSource(TimeSpan.FromSeconds(20));
            try{
                var provider=db.SourceProviders().Single(p=>p.Name==name);
                var probe=(await db.InspectSourcesCore(show,1,()=>new SocketsHttpHandler{
                    UseCookies=false,AllowAutoRedirect=false,Credentials=null,ConnectTimeout=TimeSpan.FromSeconds(5),
                    AutomaticDecompression=DecompressionMethods.All
                },null,budget.Token,[],onlySource:provider.Id)).Single();
                Console.WriteLine($"{name}: {probe.Search} · 季内正片 {probe.Selected.Length} · 最高 {probe.Selected.DefaultIfEmpty().Max()} · {probe.Detail[..Math.Min(90,probe.Detail.Length)]}");
            }catch(Exception e)when(e is TimeoutException or IOException or InvalidDataException or OperationCanceledException or HttpRequestException){
                Console.WriteLine($"{name}: {e.GetType().Name}");
            }
        }
        if(db.SourceCandidates(show,1).Any()||db.Shows().Any(s=>s.Download||s.Upload))throw new Exception("只读查询修改了登记");
    }

    internal static async Task Verify(Store db,Action<bool,string> check){
        const string title="深海回廊";
        var entry=new BangumiEntry(211326,title,title,0,2026);
        db.SaveBangumiCalendar([entry]);
        var show=db.TrackBangumi(entry);
        db.SetPermission(show,"download",true);
        db.RefreshAnimeFlowDirectory(AnimeFlowUpstreamTracker.BundledSources());
        var age=Store.FlowId("AGE动漫");
        var seven=Store.FlowId("七色动漫");
        db.EnableSource(seven,false);
        var ids=new[]{Store.FlowId("次元城"),Store.FlowId("milimili")};
        foreach(var id in ids)db.EnableSource(id,true);
        var providers=db.SupplementaryCatalogs(show,1);
        check(providers.Count(p=>ids.Contains(p.Id))==1&&providers.All(p=>p.Id!=seven&&!p.DownloadAllowed),
            "同一上游目录只查一个，跳过停用和已由收片循环查询的站点");
        db.PinSource(show,1,age);
        check(db.SupplementaryCatalogs(show,1).Single().Id==age,"本季固定来源优先于其他候选");
        var row=db.Shows().Single(r=>r.Id==show);
        const string search="""<div id="cata_video_list"><div><div><div><div>海报</div><div><h5><a href="/voddetail/41.html">深海回廊</a></h5></div></div></div></div></div>""";
        const string detail="""<html><head><title>深海回廊 - AGE动漫</title></head><body><h1>深海回廊</h1><ul class="nav nav-pills"><li><button>简中</button></li></ul><div class="tab-content"><div><ul><li><a href="/play/41/8/31">01</a></li><li><a href="/play/41/8/32">02</a></li><li><a href="/play/41/8/33">03</a></li><li><a href="/play/41/8/34">04</a></li></ul></div></div></body></html>""";
        var calls=new List<string>();
        bool ambiguous=false,denied=false;
        HttpMessageHandler Transport()=>new Handler(request=>{
            string path=request.RequestUri!.AbsolutePath;
            calls.Add(path);
            if(request.RequestUri.IdnHost!="www.agedm.io"||request.Headers.Contains("Cookie"))
                throw new Exception("来源或授权越界");
            if(denied)return new(HttpStatusCode.Forbidden);
            var result=path switch{
                "/search"=>ambiguous?search.Replace(title,title+" 第二季"):search,
                "/voddetail/41.html"=>detail,
                _=>throw new Exception("不允许访问播放页")
            };
            return new(HttpStatusCode.OK){Content=new StringContent(result,Encoding.UTF8,"text/html")};
        });
        CalendarEpisode[] air=[new(1,1,"2020-01-01"),new(2,2,"2020-01-08"),new(3,3,""),new(4,4,"2099-01-01")];
        SourceCheck Current(int[] seen)=>new("现有渠道","已绑定","正片"){Selected=seen,Numbers=seen};
        Task<SourceCheck?> Run(CalendarEpisode[] calendar,int[] seen)=>db.CheckCatalogGap(row,entry.Id,1,calendar,
            [Current(seen)],()=>{},null,default,Transport);
        db.StartDrill();
        check(await Run(air,[1,2])==null&&await Run([new(1,1,"2099-01-01")],[])==null&&calls.Count==0,
            "已经齐集或尚未首播不发额外请求");
        ambiguous=true;
        var bad=await Run(air,[1,3]);
        check(bad is {Selected.Length:0}&&calls.SequenceEqual(["/search"]),"同名不同季不请求分集，不向播放端传递");
        ambiguous=false;
        calls.Clear();
        var ahead=await Run([],[1,2]);
        check(ahead is {Selected.Length:4}&&calls.SequenceEqual(["/search","/voddetail/41.html"]),
            "日历没有总集数和后续排期时，连续到第 2 集仍可核实其他来源的第 4 集");
        calls.Clear();
        var full=await db.InspectSourcesCore(show,1,Transport,null,default,air);
        var exact=full.Single(s=>s.Provider=="AGE动漫");
        db.SaveProof(row,1,entry.Id,air,full);
        check(exact.CatalogSource==age&&db.WatchCounts()[show] is {SourceLatest:3,UpdatedThrough:3,TotalEpisodes:3,TotalEstimated:true}
            &&db.SourceOptions(show,1).Length==0,"全来源只读检查返回同季正片，可更新进度但不生成下载线路");
        db.SaveProof(row,1,entry.Id,air,[]);
        calls.Clear();
        check((await Run(air,[1,3]))?.ObservedAt==exact.ObservedAt&&calls.Count==0,
            "中间轮次未取得分集时沿用上次目录时间，半小时内不重复联网");
        db.SaveProof(row,1,entry.Id,air,[exact with{ObservedAt=DateTimeOffset.UtcNow.AddMinutes(-31)}]);
        var match=await Run([],[1,3]);
        check(match is {Selected.Length:4}&&calls.SequenceEqual(["/search","/voddetail/41.html"]),
            "没有日历但只缺第 2 集时，定点补查一个有效来源，仅读公开目录");
        db.SaveProof(row,1,entry.Id,air,[match!]);
        check(db.WatchCounts()[show] is {UpdatedThrough:3,SourceLatest:3,TotalEpisodes:3,TotalEstimated:true}&&
            !db.SourceDownloadAllowed(age)&&db.SourceCandidates(show,1).Length==0&&db.SourceOptions(show,1).Length==0,
            "临时目录可确认进度，不写绑定、不授下载权限、排除未播集");
        check((await Run(air,[1,3]))?.ObservedAt==match!.ObservedAt&&calls.Count==2,"短期同一缺集不重复查站");
        db.Stop();
        db.EnableSource(age,false);
        check(db.WatchCounts()[show] is {SourceLatest:null,UpdatedThrough:2},"停用来源立即撤回临时目录的贡献");
        db.EnableSource(age,true);
        db.SaveProof(row,1,entry.Id,air,[match with{ObservedAt=DateTimeOffset.UtcNow.AddMinutes(-31)}]);
        denied=true;
        db.StartDrill();
        var refused=await Run(air,[1,3]);
        check(refused!=null&&WatchOutcome.CatalogSummary(refused,0)=="AGE动漫 站点拒绝待复核",
            "补充目录明确拒绝时显示站点状态，不误称没有分集");
        check(await Run(air,[1,3])==null&&calls.Count==3&&db.OnlineWatchHolds().Contains("www.agedm.io"),
            "拒绝后保留暂停，绝不反复请求");
        db.Stop();
        CheckSourceChanges(db,row,entry.Id,check);
    }

    static void CheckSourceChanges(Store db,ShowRow row,int subject,Action<bool,string> check){
        _=db.WatchStatuses();
        using var fixture=new SqliteConnection(new SqliteConnectionStringBuilder{
            DataSource=RuntimePaths.Database,Mode=SqliteOpenMode.ReadWrite,Pooling=false}.ToString());
        fixture.Open();
        long due=DateTimeOffset.UtcNow.AddHours(12).ToUnixTimeSeconds();
        void Seed(string status){
            using var cmd=fixture.CreateCommand();
            cmd.CommandText="INSERT OR REPLACE INTO online_watch VALUES($show,$subject,1,$due,$status,7)";
            cmd.Parameters.AddWithValue("$show",row.Id);
            cmd.Parameters.AddWithValue("$subject",subject);
            cmd.Parameters.AddWithValue("$due",due);
            cmd.Parameters.AddWithValue("$status",status);
            cmd.ExecuteNonQuery();
        }
        OnlineWatchStatus Current()=>db.WatchStatuses().Single(w=>w.Show==row.Id);
        db.PinSource(row.Id,1,"AniCh");
        db.EnableSource("AniCh",false);
        Seed("无唯一精确分集来源");
        check(db.FixedWatchSourceNotice(row.Id,1).Contains("已停用")&&db.PinnedSource(row.Id,1)=="AniCh",
            "手动固定的来源被停用时明确显示原因，不擅自改用别的来源");
        db.SetSourceDownload("AniCh",false);
        db.EnableSource("AniCh",true);
        check(db.FixedWatchSourceNotice(row.Id,1).Contains("未授权")&&Current().Due.ToUnixTimeSeconds()==due,
            "仅启用但不授权时不提前查询收片线路");
        db.SetSourceDownload("AniCh",true);
        var next=Current();
        check(next.Due<DateTimeOffset.UtcNow.AddMinutes(11)&&next.Due>DateTimeOffset.UtcNow.AddMinutes(8)&&
            next.Failures==7&&db.FixedWatchSourceNotice(row.Id,1)=="","重新授权仅提前复核，保留十分钟间隔和原失败计数");
        Seed("原来源暂不可用");
        db.EnableSource("FSDM",false);
        db.EnableSource("FSDM",true);
        check(Current().Due.ToUnixTimeSeconds()==due,"切换其他站点不会影响固定 AniCh 的等待状态");
        db.PinSource(row.Id,1,"");
        check(Current().Due.ToUnixTimeSeconds()<due&&db.PinnedSource(row.Id,1)=="","解除固定后恢复按偏好查集，不等待旧的十二小时退避");
        Seed("查询中或上次中断，限频等待");
        db.PinSource(row.Id,1,"FSDM");
        check(Current().Due.ToUnixTimeSeconds()==due,"来源调整不应绕过查询中断留下的限频等待");
        Seed("原来源暂不可用");
        db.SetSourceDownload(Store.FlowId("AGE动漫"),true);
        db.PinSource(row.Id,1,Store.FlowId("AGE动漫"));
        check(Current().Due.ToUnixTimeSeconds()==due&&db.FixedWatchSourceNotice(row.Id,1).Contains("暂停")&&
            db.OnlineWatchHolds().Contains("www.agedm.io"),"固定到已拒绝访问的站点仍保留暂停，禁止提前请求");
        check(db.Control().Intent=="stopped"&&db.SourceCandidates(row.Id,1).Length==0,"来源设置变更不启动队列或创建媒体绑定");
    }
}
