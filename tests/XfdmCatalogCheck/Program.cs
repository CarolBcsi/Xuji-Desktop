using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Xuji.Core;

static void Check(bool value,string text){
    if(!value)throw new Exception(text);
}
static HttpResponseMessage Json(string raw)=>new(HttpStatusCode.OK){Content=new StringContent(raw,Encoding.UTF8,"application/json")};
static HttpResponseMessage Ended()=>throw new HttpRequestException(HttpRequestError.ResponseEnded,"https://invalid.example/private");
var root=Directory.CreateTempSubdirectory("xuji-rice-").FullName;
RuntimePaths.TestDirectory=root;
try{
    using var db=new Store(RuntimePaths.Database);
    var entry=new BangumiEntry(123458,"港の休日","星港假期",1,2026);
    db.SaveBangumiCalendar([entry]);
    var show=db.TrackBangumi(entry);
    var provider=db.SourceProviders().Single(p=>p.Name=="xfdmnext");
    const string results="""[{"title":"星港假期","id":35}]""";
    const string chapters="""{"id":35,"title":"星港假期","sources":[{"name":"简中","episodes":[{"title":"第2话","id":58}]}]}""";
    Check(db.ImportSourcePage(provider.Id,show,1,results)==1,"initial candidate");
    db.BindSource(db.SourceCandidates(show,1).Single(),true);
    var hit=db.SourceCandidates(show,1).Single();
    await db.RefreshOnlineEpisodesCoreAsync(hit,true,new Handler(false,()=>Json(chapters)));
    var initial=db.SourceOptions(show,1).Single();
    Check(initial.Episode==2&&initial.Source==provider.Id,"initial episode");
    void Intact(){
        Check(db.SourceCandidates(show,1).Single()==hit&&db.SourceOptions(show,1).Single()==initial,"binding changed");
        Check(!db.OnlineWatchHolds().Contains("api.xifanacg.com"),"disconnect permanently paused host");
    }
    async Task<OnlineSourceResult> Search(Func<HttpResponseMessage> reply){
        var handler=new Handler(true,reply);
        var rows=await db.SearchOnlineCoreAsync(show,1,handler,onlySource:provider.Id,watchSpellings:true);
        Check(handler.Calls==1,"unexpected POST replay or alias retry");
        return rows.Single();
    }
    var failed=await Search(Ended);
    Check(failed.Status.Contains("稀饭搜索")&&failed.Status.Contains("ResponseEnded")&&!failed.Status.Contains("private")&&failed.ExactLink=="","search stage "+failed.Status);
    Intact();
    Console.WriteLine("PASS 搜索断开仅一次 POST，未继续别名，无地址泄漏，保留绑定");
    var cut=new Handler(false,Ended);
    try{
        await db.RefreshOnlineEpisodesCoreAsync(hit,true,cut);
        throw new Exception("accepted broken response");
    }catch(InvalidDataException ex)when(ex.Message.Contains("稀饭详情")&&ex.Message.Contains("ResponseEnded")&&!ex.Message.Contains("private")){}
    Check(cut.Calls==1,"retried interrupted request");
    Intact();
    Console.WriteLine("PASS 详情断开仅一次 POST，旧线路集数不变");
    foreach(var status in new[]{HttpStatusCode.Forbidden,HttpStatusCode.TooManyRequests}){
        var result=await Search(()=>new(status));
        Check(result.Status.Contains("HTTP "+(int)status)&&!result.Status.Contains("ResponseEnded"),"wrong HTTP status");
        Intact();
    }
    Console.WriteLine("PASS 403 和 429 按原策略停止");
    var ok=await Search(()=>Json(results));
    Check(ok.ExactLink=="35","later search blocked");
    await db.RefreshOnlineEpisodesCoreAsync(hit,true,new Handler(false,()=>Json(chapters)));
    Intact();
    Console.WriteLine("PASS 后续正常响应可重新查找及更新");
    using var client=new HttpClient(new Handler(true,Ended));
    try{
        await Store.ReadSearchAsync(client,provider.Profile! with{ListPath="$.other"},"星港假期",default);
        throw new Exception("accepted foreign rule");
    }catch(HttpRequestException e)when(e.HttpRequestError==HttpRequestError.ResponseEnded){}
    Console.WriteLine("PASS 非内置规则保留原错误类型");
    using var cts=new CancellationTokenSource();
    using var cancelled=new HttpClient(new Handler(true,()=>{cts.Cancel();return Ended();}));
    try{
        await Store.ReadSearchAsync(cancelled,provider.Profile!,"星港假期",cts.Token);
        throw new Exception("accepted cancellation");
    }catch(OperationCanceledException)when(cts.IsCancellationRequested){}
    Console.WriteLine("PASS 用户取消优先");
}finally{
    SqliteConnection.ClearAllPools();
    Directory.Delete(root,true);
}

sealed class Handler(bool search,Func<HttpResponseMessage> reply):HttpMessageHandler{
    public int Calls;
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token){
        var rpc=search?"search_animes":"get_anime_detail";
        if(++Calls!=1||request.Method!=HttpMethod.Post||request.RequestUri!.AbsoluteUri!="https://api.xifanacg.com/rest/v1/rpc/"+rpc||
           request.Headers.Contains("Cookie")||request.Content?.Headers.ContentType?.MediaType!="application/json")
            throw new Exception("unexpected request");
        using var doc=JsonDocument.Parse(await request.Content.ReadAsStringAsync(token));
        if(search?doc.RootElement.GetProperty("search_term").GetString()!="星港假期":doc.RootElement.GetProperty("p_id").GetString()!="35")
            throw new Exception("incorrect query");
        return reply();
    }
}
