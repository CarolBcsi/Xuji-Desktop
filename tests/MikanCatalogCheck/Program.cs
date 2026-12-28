using Xuji.Core;
using System.Text;
using Microsoft.Data.Sqlite;
using System.Xml;
using System.Net;
int checks=0;
void Check(bool ok,string text){
    if(!ok)throw new Exception(text);
    Console.WriteLine($"PASS {++checks} {text}");
}
var now=DateTimeOffset.UtcNow;
if(args is ["--public"]){
    using var client=new CatalogClient(Store.PublicCatalogTransport()){Timeout=TimeSpan.FromSeconds(12)};
    using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(35));
    var response=await MikanCatalog.ReadAsync(client,486456,2,"佐佐木与文鸟小哔 第二季",0,now,stop.Token);
    Console.WriteLine($"Bangumi 486456 -> Mikan {response.SiteId} S2 {string.Join(",",response.Episodes)}");
    Check(response.SiteId==4072&&response.Episodes.SequenceEqual(Enumerable.Range(1,12)),"公开目录编号与 12 集正片一致");
    return;
}
const string title="星港假期";
const int subject=323456;
var folder=Directory.CreateTempSubdirectory("Xuji-Mikan-");
RuntimePaths.TestDirectory=folder.FullName;
try{
    using var db=new Store(RuntimePaths.Database);
    var owner=db.TrackManualSubject(new(new(subject,title,title,0,2026),2,"","TV","中国","",JapanOrigin.Other));
    var row=db.Shows().Single();
    db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));
    var providers=db.SourceProviders();
    Check(providers[0].Id=="FSDM"&&providers[1].Name=="xfdmnext"&&providers[2].Id=="AniCh","新增只读目录不改变默认媒体顺序");
    var source=providers.Single(p=>p.Id=="Mikan");
    Check(source is {Enabled:true,DownloadAllowed:false,SupportsDownload:false},"只读目录无媒体下载授权");
    try{db.SetSourceDownload(source.Id,true);throw new Exception("错误授权");}catch(InvalidOperationException){}
    Check(MikanCatalog.Episode("星港 S02E09 [1080p]",2)==9&&MikanCatalog.Episode("星港 S02E09",1)==0&&
        MikanCatalog.Episode("星港 第６話",1)==6&&MikanCatalog.Episode("星港 - 17 [1080p]",1)==17&&
        MikanCatalog.Episode("星港 Season 2 - 12 [1080p]",2)==12,"中日英编号与季度核验");
    foreach(var invalid in new[]{"星港 02-12","预告 第12话","SP [17]","第10话 [11]","[2025]","0.5","第13.5话","星港 第 2 话 OVA","第0话"})
        Check(MikanCatalog.Episode(invalid,1)==0,"排除 "+invalid);
    Check(MikanCatalog.Subject(Feed.Page+Feed.Page.Replace("323456","323457"))==0,"含多个不一致的条目链接无法确认");
    var episodes=MikanCatalog.Episodes(Feed.Xml,4011,1,now);
    Check(episodes.SequenceEqual([1,2,5]),"分集去重，不含未来条目、特典及预告");
    try{MikanCatalog.Episodes(Feed.Xml,61,1,now);throw new Exception("错误订阅");}catch(InvalidDataException){}
    try{MikanCatalog.Episodes("<!DOCTYPE a><rss/>",61,1,now);throw new Exception("未拒绝 DTD");}catch(XmlException){}
    db.StartDrill();
    long generation=db.Control().Generation;
    var target=db.CatalogTargets(now).Single();
    using var transport=new Feed();
    using var client=new HttpClient(transport);
    Check(await db.CheckMikan(target,generation,client,default)=="observed"&&transport.Calls==3,
        "查集依次核对搜索、站内自带 Bangumi 编号与 RSS，未请求附件");
    Check(db.ReadMikanCatalog(row,1,subject,now.AddMinutes(1)).SequenceEqual([1,2,5])&&
        db.ReadMikanCatalog(row,2,subject,now.AddMinutes(1)).Length==0&&
        db.ReadMikanCatalog(row,1,subject+1,now.AddMinutes(1)).Length==0,"同一作品同一季可用，错季错编号不可用");
    Check(!db.CatalogTargets(now.AddMinutes(20)).Any(x=>x.NeedMikan)&&db.CatalogTargets(now.AddHours(7)).Single().Previous==4011,
        "成功后缓存并复用作品编号");
    Check(!db.SaveMikanCatalog(target,generation+1,new(4011,[7]),now),"过期任务代次不可改写集数");
    Check(!db.SaveMikanCatalog(target,generation,null,now.AddHours(6))&&
        db.ReadMikanCatalog(row,1,subject,now.AddHours(7)).SequenceEqual([1,2,5])&&
        db.ReadMikanCatalog(row,1,subject,now.AddHours(9)).Length==0,"失败保留上次记录，未续期过期的证据");
    Check(db.SourceOptions(owner,1).Length==0&&db.SourceCandidates(owner,1).Length==0&&!row.Download&&!row.Upload,
        "仅查集没有引入下载地址、资源绑定或上传授权");
    var changed=await MikanCatalog.ReadAsync(client,subject+1,1,title,4011,now,default);
    Check(changed.SiteId==0&&changed.Episodes.Length==0&&transport.Calls==4,"缓存编号已指向不同作品，拒绝访问订阅");
    using var canceled=new CancellationTokenSource();
    canceled.Cancel();
    try{await db.CheckMikan(target,generation,client,canceled.Token);throw new Exception("未响应停止");}catch(OperationCanceledException){}
    Check(transport.Calls==4,"取消后未发出额外请求");
    Console.WriteLine($"PASS {checks} checks");
}finally{
    SqliteConnection.ClearAllPools();
    if(folder.Parent?.FullName.Equals(Path.TrimEndingDirectorySeparator(Path.GetTempPath()),StringComparison.OrdinalIgnoreCase)==true&&
       folder.Name.StartsWith("Xuji-Mikan-",StringComparison.Ordinal)&&folder.LinkTarget==null)folder.Delete(true);
}

sealed class Feed:HttpMessageHandler {
    internal int Calls;
    const string Search="""<html><a href="/Home/Bangumi/4011"><div class="an-info">星港假期</div></a></html>""";
    internal const string Page="""<div class="bangumi-info">Bangumi <a href="https://bgm.tv/subject/323456">条目</a></div>""";
    internal const string Xml="""
        <rss xmlns:mikan="https://mikanani.me/0.1/"><channel>
         <link>http://mikanani.me/RSS/Bangumi?bangumiId=4011</link>
         <item><title>星港 第1话</title><mikan:torrent><mikan:pubDate>2024-02-01T18:00:00</mikan:pubDate></mikan:torrent></item>
         <item><title>[02] 星港</title><pubDate>2024-02-08</pubDate></item>
         <item><title>星港 第2话</title><pubDate>2024-02-08</pubDate></item>
         <item><title>星港 - 05 [1080p]</title><pubDate>2024-03-07</pubDate></item>
         <item><title>星港 第6话</title><pubDate>2099-03-07</pubDate></item>
         <item><title>星港 第9话 预告</title><pubDate>2024-03-07</pubDate></item>
        </channel></rss>
        """;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        var uri=request.RequestUri!;
        if(uri.Scheme!="https"||uri.Host!="mikanani.me"||request.Headers.Authorization!=null||request.Headers.Contains("Cookie")||
           request.Method!=HttpMethod.Get)throw new Exception("非公开目录请求");
        Calls++;
        var body=uri.AbsolutePath switch{
            "/Home/Search"=>Search,"/Home/Bangumi/4011"=>Page,"/RSS/Bangumi" when uri.Query=="?bangumiId=4011"=>Xml,
            _=>throw new Exception("未知地址"+uri)
        };
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){
            Content=new StringContent(body,Encoding.UTF8,body==Xml?"application/xml":"text/html"),RequestMessage=request});
    }
}
