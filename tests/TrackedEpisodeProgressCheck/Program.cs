using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Xuji.Core;

var root=Directory.CreateTempSubdirectory("Xuji-TrackedEpisodeProgress-");
RuntimePaths.TestDirectory=root.FullName;
int checks=0;
void Check(bool ok,string description){
    if(!ok)throw new Exception(description);
    Console.WriteLine($"PASS {++checks} {description}");
}
try{
    using var db=new Store(RuntimePaths.Database);
    if(args is ["--public"]){
        await FlowProgress.Public(db);
        return;
    }
    if(args.Length>0)throw new ArgumentException();
    const int id=203951;
    const string title="星港假期";
    var owner=db.TrackManualSubject(new(new(id,title,title,0,2026),2,"","TV","中国","",JapanOrigin.Other));
    var secondary=db.TrackManualSubject(new(new(id+1,"星河假日","星河假日",0,2026),6,"","TV","","",JapanOrigin.Unknown));
    Check(db.Shows().All(s=>s.Tracking&&!s.Download&&!s.Upload),"手动添加的非日和产地未知条目均可追踪，未擅自开启下载或投稿");
    db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));
    foreach(var item in new[]{owner,secondary})db.SetPermission(item,"download",true);
    db.SetSourceDownload("AniCh",true);
    db.SetSourceDownload("FSDM",true);
    var work=new AniChWatchWork(711,title,[1,3,6,7,8]);
    var hit=db.BindAniChCatalog(owner,1,work,()=>{});
    db.SaveAniChCatalog(hit,work,[],()=>{});
    var other=new AniChWatchWork(712,"星河假日",[1,2]);
    db.SaveAniChCatalog(db.BindAniChCatalog(secondary,1,other,()=>{}),other,[],()=>{});
    db.ImportSourcePage("FSDM",owner,1,"""[{"title":"星港假期","link":"https://www.fsdm03.com/voddetail/Guard36.html"}]""");
    db.BindSource(db.SourceCandidates(owner,1).Single(c=>c.Source=="FSDM"),true);
    db.StartDrill();
    var page="""<html><body><h1>星港假期</h1><a href="/vodplay/Guard36-1-1.html">第1话</a><a href="/vodplay/Guard36-1-4.html">第4话</a></body></html>""";
    await db.RefreshOnlineEpisodesCoreAsync(db.SourceCandidates(owner,1).Single(c=>c.Source=="FSDM"),true,
        new Handler(_=>new(HttpStatusCode.OK){Content=new StringContent(page,Encoding.UTF8,"text/html")}),default,db.Control().Generation);
    SourceCheck Evidence(string key,string source){
        var routes=db.SourceOptions(key,1).Where(r=>r.Source==source).ToArray();
        var one=routes.First();
        return new(one.Provider,"已绑定","已核对",routes.Length){
            ExactTitle=one.Title,Line=one.Line,Selected=routes.Select(r=>r.Episode).ToArray(),
            Numbers=routes.Select(r=>r.Episode).Append(99).ToArray()
        };
    }
    var primary=Evidence(owner,"FSDM");
    var alternate=Evidence(owner,"AniCh");
    var secondaryOwner=db.Shows().Single(x=>x.Id==secondary);
    db.SaveProof(secondaryOwner,1,id+1,[],[Evidence(secondary,"AniCh")]);
    Check(db.WatchCounts()[secondary] is {UpdatedThrough:2,TotalEpisodes:null},"产地未知的手动追踪作品使用已授权的精确来源");
    var row=db.Shows().Single(x=>x.Id==owner);
    CalendarEpisode[] air=[new(1,1,"2022-01-01"),new(2,2,"2022-01-08"),new(3,3,""),new(7,7,"2099-01-02")];
    db.SaveProof(row,1,id,air,[primary,alternate]);
    Check(db.WatchCounts()[owner] is {UpdatedThrough:6,SourceLatest:6,TotalEpisodes:null},"多来源取最高已更新正片，未播、其后无日期条目和特别篇均不计入，未知总集数保持空白");
    LiveEpisodeShow Current()=>db.ReadLiveEpisodes(0,null,default).Shows.Single(x=>x.Key==owner);
    var view=Current();
    Check(view is {UpdatedThrough:6,SourceLatest:6,TotalEpisodes:null}&&view.Rows.All(x=>x.Episode!=99),"逐集页不使用未选线路中的额外集号");
    Check(view.Rows.Single(x=>x.Episode==6) is {SourceSeen:true,Aired:false}&&
        view.Rows.Single(x=>x.Episode==2) is {SourceSeen:false,Aired:true}&&
        view.Rows.Single(x=>x.Episode==7) is {SourceSeen:false,Aired:false,MissingOriginal:false,Gap:false}&&
        view.Rows.All(x=>x.Episode<=7),"逐集区分已到排期和已见来源，未播及其后来源不报缺口");
    var diff=db.TrackingComparison(null).Single(s=>s.Id==owner);
    Check(diff is {UpdatedThrough:6,SourceLatest:6,TotalEpisodes:null,Sites:"6",Calendar:"2"},"追踪对比、逐集和名单共享相同进度");
    Check(!Store.WatchEpisodeDue(air,8,new(2026,1,1))&&Store.WatchEpisodeDue(air,6,new(2026,1,1)),"来源未标日期时，不能越过较早的未播正片");
    var existing=new EpisodeWindow([],new(2026,12,26),28);
    Check(Enumerable.Range(1,39).Where(existing.Allows).Max()==28&&!existing.Allows(36),
        "同名来源列出 39 集、数据库章节数 36 时仍以官方第一季标称 28 集为上限");
    db.SaveProof(row,1,id,air,[primary]);
    Check(db.WatchCounts()[owner].SourceLatest==6,"一站刷新不抹掉其他站点近期核实的有效正片");
    db.SaveProof(row,1,id,air,[primary,alternate with{ObservedAt=DateTimeOffset.UtcNow.AddHours(-9)}]);
    Check(db.WatchCounts()[owner].SourceLatest==4,"旧观察不会因为其他站点刷新被错误续期");
    Check(Current().Rows.All(x=>x.Episode!=6),"逐集页不恢复过期观察中的集号");
    db.SaveProof(row,1,id,air,[primary,alternate with{ExactTitle="星港假期 第二季"}]);
    Check(db.WatchCounts()[owner].SourceLatest==4,"错误季号的旧证据无效");
    Check(Current().Rows.All(x=>x.Episode!=6),"同名其他季的线路不生成逐集记录");
    db.SaveProof(row,1,id,air,[primary,alternate with{Line="预告"}]);
    Check(db.WatchCounts()[owner].SourceLatest==4,"错误线路不得冒用精确匹配");
    db.SaveProof(row,1,id,air,[primary,alternate]);
    db.Stop();
    db.PinSource(owner,1,"FSDM");
    Check(db.WatchCounts()[owner].UpdatedThrough==4,"切换固定来源后立即重算");
    Check(Current().Rows.All(x=>x.Episode!=6),"逐集页立即剔除固定范围外的旧线路");
    db.PinSource(owner,1,"");
    db.SetSourceDownload("AniCh",false);
    Check(db.WatchCounts()[owner].UpdatedThrough==6&&!db.SourceDownloadAllowed("AniCh"),"下载授权独立于目录观察");
    db.EnableSource("AniCh",false);
    Check(db.WatchCounts()[owner].UpdatedThrough==4,"停用后立即排除原来源");
    Check(Current().Rows.All(x=>x.Episode!=6),"停用来源不得继续显示为来源已见");
    db.EnableSource("AniCh",true);
    db.SetSourceDownload("AniCh",true);
    int calls=0;
    HttpClient Client(int eps)=>new(new Handler(request=>{
        calls++;
        string path=request.RequestUri!.AbsolutePath;
        string json=path switch{
            "/v0/episodes"=>JsonSerializer.Serialize(new{total=1,offset=0,data=new[]{new{subject_id=id,type=0,ep=1,sort=1,airdate="2022-01-01"}}}),
            "/v0/subjects/203951"=>JsonSerializer.Serialize(new{id,type=2,eps,total_episodes=31,platform="TV"}),
            _=>throw new Exception(path)
        };
        return new(HttpStatusCode.OK){Content=new StringContent(json,Encoding.UTF8,"application/json")};
    }));
    using(var client=Client(0)){
        await db.LoadTrackedAir(owner,id,default,client);
        Check(db.WatchCounts()[owner] is {UpdatedThrough:6,TotalEpisodes:null}&&calls==2,"Bangumi 章节记录数不是标称总集数");
        await db.LoadTrackedAir(owner,id,default,client);
        Check(calls==3,"同一天不重复查未标集数的条目资料");
    }
    void Sql(string stmt){
        using var c=new SqliteConnection($"Data Source={RuntimePaths.Database};Pooling=False");
        c.Open();
        using var cmd=c.CreateCommand();
        cmd.CommandText=stmt;
        cmd.ExecuteNonQuery();
    }
    Sql("UPDATE bangumi_episode_meta SET checked=0");
    using(var client=Client(12))await db.LoadTrackedAir(owner,id,default,client);
    Check(db.WatchCounts()[owner] is {UpdatedThrough:6,TotalEpisodes:12},"仅采用明确的正片总集数，且总集数不代表已更新");
    Sql("UPDATE tracking_proof SET payload=json_set(payload,'$.At','2022-01-01T00:00:00+00:00')");
    Check(db.WatchCounts()[owner] is {SourceLatest:null,UpdatedThrough:2,TotalEpisodes:12},"过期观察不冒充实时来源，保留已播日历");
    db.SaveProof(row,1,id,air,[primary,alternate]);
    db.SaveProof(row,1,id,[],[alternate]);
    Check(db.WatchCounts()[owner].UpdatedThrough==6,"空日历刷新不得清除之前的未播边界");
    Check(db.Shows().All(s=>!s.Upload)&&db.Control().Intent=="stopped","复核和读取不改变投稿权限及流程状态");
    await FlowProgress.Verify(db,Check);
}finally{
    SqliteConnection.ClearAllPools();
    if(root.Parent?.FullName==Path.TrimEndingDirectorySeparator(Path.GetTempPath())&&
       root.Name.StartsWith("Xuji-TrackedEpisodeProgress-",StringComparison.Ordinal)&&root.LinkTarget==null)root.Delete(true);
}
sealed class Handler(Func<HttpRequestMessage,HttpResponseMessage> answer):HttpMessageHandler {
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token){
        token.ThrowIfCancellationRequested();return Task.FromResult(answer(request));
    }
}
