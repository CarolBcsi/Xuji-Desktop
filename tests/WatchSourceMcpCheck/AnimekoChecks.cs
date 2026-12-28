using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Xuji.Core;
using Xuji.Desktop;

static partial class Program{
    sealed class AkReply:HttpMessageHandler{
        public int Count;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct){
            ct.ThrowIfCancellationRequested();Count++;
            if(request.RequestUri is not {Scheme:"https",IsDefaultPort:true} uri||request.Method!=HttpMethod.Get||
               request.Headers.Authorization!=null||request.Headers.Contains("Cookie"))throw new Exception();
            var (data,type)=uri.IdnHost switch{
                "sub.creamycake.org" when uri.AbsolutePath=="/v1/css1.json"=>("""
                    {"schemaVersion":2,"mediaSources":[{"id":"unadapted","factoryId":"web-selector","version":2,
                        "arguments":{"name":"未适配","searchConfig":{"searchUrl":"https://invalid.example/{keyword}"}}}]}
                    ""","application/json"),
                "sub.creamycake.org" when uri.AbsolutePath=="/v1/bt1.json"=>("""
                    {"schemaVersion":2,"mediaSources":[{"id":"nyaa-land","factoryId":"rss","version":1,
                        "arguments":{"name":"测试订阅","searchConfig":{"searchUrl":"https://nyaa.land/?page=rss&q={keyword}&c=0_0&f=0","headers":{"token":"do_not_echo"}}}}]}
                    ""","application/json"),
                "nyaa.land"=>("<rss><channel><item><title>星港假期 - 04 [1080p]</title></item></channel></rss>","application/rss+xml"),
                _=>throw new Exception("意外查询")
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(data,Encoding.UTF8,type)});
        }
    }
    static void VerifyAnimeko(Store db,CreatorWorkspace pane){
        static void Test(bool ok,string message){
            if(!ok)throw new Exception("FAIL "+message);
            Console.WriteLine("PASS "+message);
        }
        var transport=new AkReply();
        CreatorReply Send(string name,object args)=>Complete(pane.AnimekoSourceCommand(new(name,JsonSerializer.SerializeToElement(args)),transport));
        var empty=JsonSerializer.SerializeToElement(new{});
        CreatorReply? Local(string name,object args)=>pane.HandleMcpSourceControl(new(name,JsonSerializer.SerializeToElement(args)));
        Test(SourceNetwork.SegmentParallelism==4&&Local("set_download_parallelism",new{parallel_segments=2}) is {Ok:true}&&
            SourceNetwork.SegmentParallelism==2,"分片并行度缺省 4 路，允许使用 2 路");
        Test(Local("set_download_parallelism",new{parallel_segments=0}) is {Ok:false}&&
            Local("set_download_parallelism",new{parallel_segments=5}) is {Ok:false}&&SourceNetwork.SegmentParallelism==2,"拒绝无效并发数");
        Test(Local("set_source_network",new{mode="直连"}) is {Ok:true}&&SourceNetwork.Mode=="直连"&&
            Local("set_source_network",new{mode="任意"}) is {Ok:false},"仅修改隔离目录的来源网络设置");
        var invalid=Send("refresh_animeko_sources",new{url="https://example.invalid/"});
        Test(!invalid.Ok&&transport.Count==0,"MCP 禁止任意地址");
        var refresh=Send("refresh_animeko_sources",new{});
        Test(refresh.Ok&&transport.Count==2,"MCP 导入两份公开目录");
        var list=pane.HandleMcpSourceControl(new("list_sources",empty));
        var snapshot=JsonSerializer.SerializeToElement(list!.Snapshot,JsonSerializerOptions.Web);
        Test(snapshot.GetProperty("animekoSync").GetProperty("ready").GetInt32()==1&&!snapshot.GetRawText().Contains("do_not_echo"),"来源列表区分已适配和未适配，未回显订阅内容");
        const string id="AK-nyaa-land";
        var show=db.TrackManualSubject(new(new(402913,"星港假期","星港假期",0,2026),2,"","TV","中国","",JapanOrigin.Other));
        var check=new{show,season=1,source_id=id};
        Test(!Send("inspect_animeko_catalog",check).Ok&&transport.Count==2,"禁用来源不查询");
        Test(pane.HandleMcpSourceControl(new("set_source_enabled",JsonSerializer.SerializeToElement(new{source_id=id,enabled=true}))) is {Ok:true},"使用已有 MCP 来源开关启用查集");
        var result=Send("inspect_animeko_catalog",check);
        Test(result.Ok&&result.Snapshot is AnimekoObservation {Episodes:[4]}&&transport.Count==3,"指定作品和来源，回读核实集数");
        Test(Send("inspect_animeko_catalog",check).Ok&&transport.Count==3,"同一来源缓存避免重复查询");
        Test(db.Control().Intent=="stopped"&&!db.SourceDownloadAllowed(id)&&!db.Shows().Single().Upload,"没有改动授权或启动全流程");
    }
}
