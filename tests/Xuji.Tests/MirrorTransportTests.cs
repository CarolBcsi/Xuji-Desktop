using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using Xuji.Core;

public static class MirrorTransportTests {
    public static async Task Run(string temp,Action<bool,string> check){
        var folder=Directory.CreateDirectory(Path.Combine(temp,"镜像-"+Guid.NewGuid().ToString("N"))).FullName;
        var file=Path.Combine(folder,"本机样片.mp4");
        var data=Enumerable.Range(0,513).Select(i=>(byte)(i%251)).ToArray();
        await File.WriteAllBytesAsync(file,data);
        var digest=Convert.ToHexString(SHA256.HashData(data));
        var tag="\""+digest+"\"";
        var uri=new Uri("https://mirror.invalid/a.mp4");
        using var client=new HttpClient(new MirrorTransport(uri,file,digest.ToLowerInvariant(),data.Length));
        using(var full=await client.GetAsync(uri,HttpCompletionOption.ResponseHeadersRead)){
            var h=full.Content.Headers;
            check(full.StatusCode==HttpStatusCode.OK&&h.ContentType?.MediaType=="video/mp4"&&
                h.ContentLength==data.Length&&h.ContentRange==null&&full.Headers.ETag?.ToString()==tag&&
                full.Headers.AcceptRanges.Contains("bytes"),"镜像首次响应：长度、类型和强标签");
            check((await full.Content.ReadAsByteArrayAsync()).SequenceEqual(data),"镜像完整读取");
        }
        using(var req=new HttpRequestMessage(HttpMethod.Get,uri)){
            req.Headers.Range=new RangeHeaderValue(127,null);
            req.Headers.IfRange=new RangeConditionHeaderValue(EntityTagHeaderValue.Parse(tag));
            using var part=await client.SendAsync(req,HttpCompletionOption.ResponseHeadersRead);
            var h=part.Content.Headers;
            check(part.StatusCode==HttpStatusCode.PartialContent&&h.ContentLength==386&&
                h.ContentRange is {Unit:"bytes",From:127,To:512,Length:513}&&part.Headers.ETag?.ToString()==tag,
                "镜像续传边界和标签");
            await using var body=await part.Content.ReadAsStreamAsync();
            using var remaining=new MemoryStream();
            await body.CopyToAsync(remaining);
            check(remaining.ToArray().SequenceEqual(data[127..]),"镜像只返回断点后字节");
        }
        void Released(){
            using var reopened=File.Open(file,FileMode.Open,FileAccess.ReadWrite,FileShare.None);
            check(reopened.Length==data.Length,"镜像响应或异常释放文件锁");
        }
        Released();

        async Task Reject(string why,string? range=null,string? condition=null,Uri? target=null,HttpMethod? method=null,
                          Uri? source=null,string? path=null,string? hash=null,long? length=null){
            using var test=new HttpClient(new MirrorTransport(source??uri,path??file,hash??digest,length??data.Length));
            using var req=new HttpRequestMessage(method??HttpMethod.Get,target??source??uri);
            if(range!=null)req.Headers.TryAddWithoutValidation("Range",range);
            if(condition!=null)req.Headers.TryAddWithoutValidation("If-Range",condition);
            bool rejected=false;
            try{using var response=await test.SendAsync(req,HttpCompletionOption.ResponseHeadersRead);}
            catch(InvalidDataException){rejected=true;}
            check(rejected,"镜像拒绝"+why);
        }
        await Reject("其他路径",target:new Uri(uri,"b.mp4"));
        await Reject("额外片段",target:new Uri(uri,"#x"));
        await Reject("非 GET",method:HttpMethod.Head);
        await Reject("明文地址",source:new Uri("http://mirror.invalid/a.mp4"));
        await Reject("非 MP4 地址",source:new Uri(uri,"a.ts"));
        await Reject("非 MP4 文件",path:Path.ChangeExtension(file,".txt"));
        await Reject("无效摘要",hash:new string('G',64));
        await Reject("长度变化",length:data.Length+1);
        Released();
        await Reject("无条件续传","bytes=1-");
        await Reject("缺少范围",condition:tag);
        await Reject("弱标签","bytes=1-","W/"+tag);
        await Reject("不同标签","bytes=1-","\"other\"");
        foreach(var bad in new[]{"oops","bytes=-7","bytes=1-5","bytes=1-3,6-","bytes=513-","items=7-","bytes=+1-"})
            await Reject(bad,bad,tag);
        bool cancelled=false;
        try{using var response=await client.GetAsync(uri,new CancellationToken(true));}
        catch(OperationCanceledException){cancelled=true;}
        check(cancelled,"镜像请求响应取消");
        Released();
    }
}
