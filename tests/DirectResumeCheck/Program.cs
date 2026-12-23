using System.Net;
using System.Net.Http.Headers;
using Xuji.Core;

static class Program {
    static readonly Uri Begin=new("https://media.example.com/jump.mp4"),Final=new("https://cdn.example.org/video.mp4");
    static readonly Uri Page=new("https://site.example.com/episode");
    static readonly EntityTagHeaderValue Version=new("\"version-1\"");
    static int passed;
    static void Require(bool ok,string name){
        if(!ok)throw new Exception(name);
    }
    static void Pass(string name)=>Console.WriteLine($"PASS {++passed} {name}");
    sealed class Sink(Action<string> callback):IProgress<string>{
        public void Report(string value)=>callback(value);
    }
    sealed class Handler(Func<HttpRequestMessage,HttpResponseMessage> reply):HttpMessageHandler {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken ct){
            ct.ThrowIfCancellationRequested();
            Require(req.Method==HttpMethod.Get&&req.Content==null&&req.Headers.Referrer==Page&&
                !req.Headers.Contains("Cookie")&&req.Headers.Authorization==null&&req.Headers.ProxyAuthorization==null,
                "unexpected method, cookie or credentials");
            var response=reply(req);
            response.RequestMessage??=req;
            return Task.FromResult(response);
        }
    }
    sealed class NoHeaders:HttpMessageHandler{
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken ct){
            await Task.Delay(Timeout.Infinite,ct);
            throw new Exception("unexpected response");
        }
    }
    sealed class IdleFile(string path,bool first):FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read){
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer,CancellationToken ct=default){
            if(!first&&Position==0)return await base.ReadAsync(buffer[..32],ct);
            await Task.Delay(Timeout.Infinite,ct);return 0;
        }
    }
    sealed class BrokenFile(string path,long stop,bool eof):FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read){
        public override ValueTask<int> ReadAsync(Memory<byte> buffer,CancellationToken ct=default){
            ct.ThrowIfCancellationRequested();
            if(Position>=stop){
                if(eof)return ValueTask.FromResult(0);
                throw new HttpIOException(HttpRequestError.ResponseEnded,"simulated network response ended");
            }
            return base.ReadAsync(buffer[..(int)Math.Min(buffer.Length,stop-Position)],ct);
        }
    }
    static HttpResponseMessage Body(string file,long start=0,long? end=null,bool eof=false){
        var size=new FileInfo(file).Length;
        FileStream stream=end==null?File.OpenRead(file):new BrokenFile(file,end.Value,eof);
        stream.Position=start;
        var r=new HttpResponseMessage(start==0?HttpStatusCode.OK:HttpStatusCode.PartialContent){Content=new StreamContent(stream)};
        r.Headers.ETag=Version;r.Headers.AcceptRanges.Add("bytes");
        r.Content.Headers.ContentType=new("video/mp4");r.Content.Headers.ContentLength=size-start;
        if(start>0)r.Content.Headers.ContentRange=new(start,size-1,size);
        return r;
    }
    static void Range(HttpRequestMessage req,long pos,long total){
        var r=req.Headers.Range?.Ranges.SingleOrDefault();
        Require(req.RequestUri==Final&&r?.From==pos&&r.To==total-1&&req.Headers.IfRange?.EntityTag?.Equals(Version)==true,
            "incorrect Range, If-Range or final URL");
    }
    static void Identical(string file,string result){
        using var x=File.OpenRead(file);
        using var y=File.OpenRead(result);
        Require(x.Length==y.Length&&x.Name!=y.Name,"different size or same file");
        var a=new byte[131072];var b=new byte[a.Length];
        while(x.Position<x.Length){
            int n=x.Read(a);y.ReadExactly(b.AsSpan(0,n));
            Require(n>0&&a.AsSpan(0,n).SequenceEqual(b.AsSpan(0,n)),"different output");
        }
    }
    static async Task Main(string[] args){
        var ffmpeg=Path.GetFullPath(args[0]);
        var file=Path.GetFullPath(args[1]);
        var sample=Path.GetFullPath(args[2]);
        using var pin=File.OpenRead(file);
        var total=pin.Length;
        Require(total==426577527,"requires historical FSDM S1E1 line 3 reference");
        string root=RuntimePaths.TestDirectory=Directory.CreateTempSubdirectory("Xuji-DirectResume-").FullName;
        Console.WriteLine(root);
        string Folder(string test)=>Path.Combine(root,test);
        long small=new FileInfo(sample).Length;
        Require(small>200000&&small<10000000,"small MP4 expected");
        var noExtension=new PlayMedia(new Uri("https://cdn.example.org/stream"),"GET",Page:Page){RangedMp4Bytes=total};
        Require(PlayerPageLink.Mp4Size(206,"video/mp4; charset=binary",$"bytes 0-65535/{total}")==total&&
            PlayerPageLink.Mp4Size(206,"video/mp4","bytes 0-5/*")==null&&
            PlayerPageLink.Mp4Size(200,"video/mp4",$"bytes 0-65535/{total}")==null&&
            PlayerPageLink.Mp4Size(206,"application/json",$"bytes 0-65535/{total}")==null&&
            PlayerPageLink.Mp4Size(206,"video/mp4","bytes 0-3000000/2000000")==null,"206 player content classification");
        Pass("仅采纳有明确总长度的 206 MP4 视频响应");
        foreach(var variant in new[]{"full","partial","denied","changed","wrong-start","wrong-type","missing-range"}){
            int calls=0;
            HttpMessageHandler Server()=>new Handler(req=>{
                calls++;
                var range=req.Headers.Range?.Ranges.SingleOrDefault();
                Require(req.RequestUri==noExtension.Url&&range?.From==0&&range.To==total-1,"应请求已观察到的完整文件范围");
                if(variant=="denied")return new HttpResponseMessage(HttpStatusCode.Forbidden);
                var r=Body(file);
                r.StatusCode=HttpStatusCode.PartialContent;
                if(variant!="missing-range")r.Content.Headers.ContentRange=new(
                    variant=="wrong-start"?1:0,variant=="partial"?total-2:total-1,variant=="changed"?total+1:total);
                if(variant=="wrong-type")r.Content.Headers.ContentType=new("text/html");
                return r;
            });
            string folder=Folder("range-"+variant);
            try{
                var target=await DirectMedia.DownloadAsync(noExtension,folder,ffmpeg,null,default,transport:Server);
                Require(variant=="full"&&calls==1,"发生未经验证的完整保存");
                Identical(file,target);
                Pass("无扩展名 206 的番薯原片 426577527 字节逐字节一致");
            }catch(InvalidDataException)when(variant!="full"){
                Require(calls==1&&!Directory.EnumerateFiles(folder,"*",SearchOption.AllDirectories).Any(),"错误后多次请求或留下结果");
                Pass("拒绝 "+variant+" 一次即停，未保存");
            }
        }
        async Task Stalled(string kind){
            var messages=new List<string>();
            var path=Folder("timeout-"+kind);
            HttpMessageHandler Create(){
                if(kind=="响应头")return new NoHeaders();
                return new Handler(req=>{
                    var response=new HttpResponseMessage(HttpStatusCode.OK){Content=new StreamContent(new IdleFile(sample,kind=="首包"))};
                    response.Content.Headers.ContentType=new("video/mp4");response.Content.Headers.ContentLength=small;
                    return response;
                });
            }
            using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(24));
            try{
                await DirectMedia.DownloadAsync(Final,path,ffmpeg,new Sink(messages.Add),stop.Token,transport:Create,referer:Page);
                throw new Exception("unexpected completion");
            }catch(TimeoutException ex){
                Require(ex.Message.Contains(kind=="停滞"?"没有收到":kind)&&!stop.IsCancellationRequested,kind+ex.Message);
                Require(!Directory.EnumerateFiles(path,"*",SearchOption.AllDirectories).Any(),kind+" 留下残片");
                if(kind=="停滞")Require(messages.Any(x=>x.Contains("首包已到")),"首包进度提示缺失");
            }
        }
        await Task.WhenAll(new[]{"响应头","首包","停滞"}.Select(Stalled));
        Pass("响应头、首包、正文停滞分别 15 秒终止，可换线，未遗留残片");
        Require(DirectMedia.TooSlow(20000,100000,10000000)&&!DirectMedia.TooSlow(19999,1000,10000000)&&
            !DirectMedia.TooSlow(20000,1000,100000)&&!DirectMedia.TooSlow(20000,5242880,10000000),"slow boundary");
        Pass("20 秒低速检测边界、短时慢速和接近完成保护");
        int requests=0;
        const long cut=70001;
        HttpResponseMessage Real(HttpRequestMessage req){
            switch(++requests){
                case 1:
                    Require(req.RequestUri==Begin,"first URL");
                    return new(HttpStatusCode.Found){Headers={Location=Final}};
                case 2:
                    Require(req.RequestUri==Final&&req.Headers.Range==null,"redirect target");
                    return Body(file,end:23123456);
                case 3:Range(req,23123456,total);return Body(file,23123456,333333333,true);
                case 4:Range(req,333333333,total);return Body(file,333333333);
                default:throw new Exception("excess request");
            }
        }
        string dest=await DirectMedia.DownloadAsync(Begin,Folder("real"),ffmpeg,null,default,transport:()=>new Handler(Real),referer:Page);
        Identical(file,dest);
        Require(requests==4,"two ranges");
        Pass($"番薯线路 3 本地样本 {total} 字节，跨域 302，ResponseEnded 和静默 EOF 后两次续传，逐字节完全一致");
        string cached=await DirectMedia.DownloadAsync(Begin,Folder("real"),ffmpeg,null,default,
            transport:()=>throw new Exception("unexpected network"),referer:Page);
        Require(dest==cached,"cache");
        Pass("完整缓存不重复接收");
        foreach(string mode in new[]{"weak","missing-tag","no-ranges","ignored"}){
            int count=0;
            var result=await DirectMedia.DownloadAsync(Final,Folder(mode),ffmpeg,null,default,transport:()=>new Handler(req=>{
                if(++count==1){
                    var first=Body(file,end:cut);
                    if(mode=="weak")first.Headers.ETag=new(Version.Tag,true);
                    if(mode=="missing-tag")first.Headers.ETag=null;
                    if(mode=="no-ranges")first.Headers.AcceptRanges.Clear();
                    return first;
                }
                Require(count==2,"unexpected fallback");
                if(mode=="ignored")Range(req,cut,total);
                else Require(req.Headers.Range==null&&req.Headers.IfRange==null,"unsafe restart");
                var changed=Body(sample);
                changed.Headers.ETag=new("\"version-2\"");
                return changed;
            }),referer:Page);
            Identical(sample,result);
            Pass(mode+" 从零重收，旧内容未混入");
        }
        async Task Reject(string mode,Func<int,HttpRequestMessage,HttpResponseMessage> respond,int expected,
            Action<string>? report=null,Action? guard=null,CancellationToken ct=default){
            int count=0;
            string path=Folder(mode);
            try{
                await DirectMedia.DownloadAsync(Final,path,ffmpeg,report==null?null:new Sink(report),ct,guard,
                    ()=>new Handler(req=>respond(++count,req)),Page);
                throw new Exception("unexpected success "+mode);
            }catch(Exception ex)when(ex is InvalidDataException or InvalidOperationException or IOException or OperationCanceledException){
                Require(count==expected&&(!Directory.Exists(path)||!Directory.EnumerateFiles(path,"*",SearchOption.AllDirectories).Any()),
                    mode+" requests="+count+" error="+ex.GetType().Name);
                if(ct.IsCancellationRequested)Require(ex is OperationCanceledException,mode);
            }
            Pass(mode+" 拒收且未留下文件");
        }
        foreach(int status in new[]{401,403,407,412,429,451,503})
            await Reject("http"+status,(_,_)=>new((HttpStatusCode)status),1);
        await Reject("verification",(_,_)=>new(HttpStatusCode.OK){Content=new StringContent("<html/>",null,"text/html")},1);
        await Reject("retry-after",(_,_)=>new(HttpStatusCode.ServiceUnavailable){Headers={RetryAfter=new(TimeSpan.FromMinutes(1))}},1);
        await Reject("excess",(_,_)=>{var r=Body(sample);r.Content.Headers.ContentLength=small-1;return r;},1);
        await Reject("disguised-html",(_,_)=>{
            var r=new HttpResponseMessage(HttpStatusCode.OK){Content=new ByteArrayContent("<html/>"u8.ToArray())};
            r.Content.Headers.ContentType=new("application/octet-stream");r.Content.Headers.ContentLength=small;
            return r;
        },1);
        await Reject("duplicate-size",(_,_)=>{
            var r=Body(sample);r.Content.Headers.TryAddWithoutValidation("Content-Length","12345");return r;
        },1);
        await Reject("oversize",(_,_)=>{
            var r=Body(sample);r.Content.Headers.ContentLength=16L*1024*1024*1024+1;return r;
        },1);
        foreach(string mode in new[]{"etag","no-etag","weak-resume","duplicate-tag","duplicate-range","offset","last","total","length","unit","missing-range","encoding","redirect","foreign","403","429","html","truncated"}){
            await Reject(mode,(attempt,req)=>{
                if(attempt==1)return Body(sample,end:cut);
                long start=(attempt-1)*cut;
                Range(req,start,small);
                var r=Body(sample,start,mode=="truncated"?start+cut:null);
                var h=r.Content.Headers;
                switch(mode){
                    case "etag":r.Headers.ETag=new("\"different\"");break;
                    case "no-etag":r.Headers.ETag=null;break;
                    case "weak-resume":r.Headers.ETag=new(Version.Tag,true);break;
                    case "duplicate-tag":r.Headers.TryAddWithoutValidation("ETag","\"other\"");break;
                    case "duplicate-range":h.TryAddWithoutValidation("Content-Range","bytes 0-9/10");break;
                    case "offset":h.ContentRange=new(start+1,small-1,small);break;
                    case "last":h.ContentRange=new(start,small-2,small);break;
                    case "total":h.ContentRange=new(start,small-1,small+1);break;
                    case "length":h.ContentLength=small-start-1;break;
                    case "unit":h.ContentRange!.Unit="items";break;
                    case "missing-range":h.ContentRange=null;break;
                    case "encoding":h.ContentEncoding.Add("gzip");break;
                    case "redirect":r.StatusCode=HttpStatusCode.Found;r.Headers.Location=Begin;break;
                    case "foreign":r.RequestMessage=new(HttpMethod.Get,Begin);break;
                    case "403":r.StatusCode=HttpStatusCode.Forbidden;break;
                    case "429":r.StatusCode=HttpStatusCode.TooManyRequests;break;
                    case "html":h.ContentType=new("text/html");break;
                }
                return r;
            },mode=="truncated"?3:2);
        }
        using var cts=new CancellationTokenSource();
        await Reject("cancel",(_,_)=>Body(sample,end:cut),1,msg=>{if(msg.Contains("中断"))cts.Cancel();},ct:cts.Token);
        bool revoked=false;
        await Reject("revoked",(_,_)=>Body(sample,end:cut),1,msg=>{if(msg.Contains("中断"))revoked=true;},()=>{
            if(revoked)throw new InvalidOperationException("revoked");
        });
    }
}
