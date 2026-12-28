using System.Net;
using System.Text.Json;
using Xuji.Core;

static class UploadRehearsal {
    sealed class Endpoint(Func<HttpRequestMessage,Task<object>> reply):HttpMessageHandler {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token){
            token.ThrowIfCancellationRequested();
            return new(HttpStatusCode.OK){Content=new StringContent(JsonSerializer.Serialize(await reply(request)))};
        }
    }
    public static async Task Run(string file){
        const string title="冷淡的佐藤同学只对我撒娇";
        var item=new CreatorQueueItem(1,"72",title,1,$"第1话【{title}】",file,"done","pending",false,false,false,false,null,true);
        var videos=Enumerable.Range(1,51).Select(n=>new DirectoryVideo(n,$"BV{n:D10}","其他作品"+n,0,"")).ToArray();
        var directory=new CreatorDirectory(DateTimeOffset.UtcNow,videos,[new(72,title,0,0,[],true)],2);
        var plan=CreatorDirectoryPlan.Evaluate(directory,item);
        const string image="https://archive.biliimg.com/bfs/archive/fixture.jpg";
        var category=new NativeCategory(27,"动画","综合动画",127);
        var payload=NativeCreator.BuildSubmission(item,category,false,"https://example.org/show", "sample",image,"fixture");
        if((int?)payload["tid"]!=27||(int?)payload["human_type2"]!=127||(int?)payload["copyright"]!=2||
            (string?)payload["source"]!="https://example.org/show"||(string?)payload["cover"]!=image||
            (string?)payload["title"]!=item.Title||(string?)payload["videos"]?[0]?["title"]!=item.Title||
            (int?)payload["is_only_self"]!=0||string.IsNullOrEmpty((string?)payload["tag"]))
            throw new Exception("分区、转载、封面或投稿属性错误");
        Console.WriteLine("PASS 投稿标题、分区、转载来源、视频封面与公开属性");
        if(plan.Action!="已匹配")throw new Exception(plan.Message);
        var changed=videos.ToArray();
        foreach(int state in new[]{0,-30,-2,-4,-50}){
            changed[50]=videos[50] with{Title=title+" 第01集",State=state};
            if(CreatorDirectoryPlan.Evaluate(directory with{Videos=changed},item).Action=="已匹配")
                throw new Exception("未拦截同集 "+state);
        }
        Task<string> Page(int page,DirectoryVideo[] data)=>Task.FromResult(JsonSerializer.Serialize(new{
            code=0,total=data.Length,rows=data.Skip((page-1)*50).Take(50).Select(v=>new{aid=v.Aid,bvid=v.Bvid,title=v.Title,state=v.State})
        }));
        await NativeCreator.RecheckArchives(directory,n=>Page(n,videos),()=>{});
        try{
            await NativeCreator.RecheckArchives(directory,n=>Page(n,changed),()=>{});
            throw new Exception("漏检第二页变化");
        }catch(InvalidDataException e)when(e.Message.Contains("第 2 页")){}
        Console.WriteLine("PASS 第51条同集异名，公开、审核中、退回、锁定、仅自见均阻止重投；传输后第二页变化阻止提交");
        using var stream=File.OpenRead(file);
        using var expected=File.OpenRead(file);
        int chunks=0;
        bool merged=false;
        using var service=new Endpoint(r=>{
            if(r.Method!=HttpMethod.Get||r.RequestUri!.AbsolutePath!="/preupload")throw new Exception("不允许投稿");
            return Task.FromResult<object>(new{endpoint="//fixture.bilivideo.com",upos_uri="upos://test/sample.mp4",auth="fixture",chunk_size=4194304,biz_id=1});
        });
        var buffer=new byte[4194304];
        using var sink=new Endpoint(async r=>{
            if(r.RequestUri!.Host!="fixture.bilivideo.com")throw new Exception("非模拟上传目标");
            var query=System.Web.HttpUtility.ParseQueryString(r.RequestUri.Query);
            if(r.Method==HttpMethod.Put){
                var bytes=await r.Content!.ReadAsByteArrayAsync();
                if(long.Parse(query["start"]!)!=expected.Position||long.Parse(query["end"]!)!=expected.Position+bytes.Length||
                   int.Parse(query["partNumber"]!)!=chunks+1)throw new Exception("分片顺序或偏移异常");
                await expected.ReadExactlyAsync(buffer.AsMemory(0,bytes.Length));
                if(!bytes.AsSpan().SequenceEqual(buffer.AsSpan(0,bytes.Length)))throw new Exception("分片内容不符");
                chunks++;
                return new{};
            }
            if(r.RequestUri.Query.StartsWith("?uploads=&output=json&"))return new{upload_id="fixture"};
            using var manifest=JsonDocument.Parse(await r.Content!.ReadAsStringAsync());
            merged=manifest.RootElement.GetProperty("parts").GetArrayLength()==chunks;
            return new{OK=merged?1:0};
        });
        using var creator=new NativeCreator(service,sink);
        var result=await creator.Transfer(stream,()=>{},new Progress<NativeProgress>(),default);
        if(!merged||result!="sample"||expected.Position!=stream.Length)throw new Exception("模拟上传内容不一致");
        Console.WriteLine($"PASS 隔离接收 {chunks} 片，{expected.Position} 字节，逐字节核对通过，未联网");
    }
}
