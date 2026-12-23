using System.Net;
using System.Text;
using Xuji.Core;

public static class HlsFlowTests {
    sealed class Fake(Dictionary<string,byte[]> files,Dictionary<string,HttpStatusCode> status,Uri? expectedReferer=null):HttpMessageHandler {
        public int Requests;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token){
            Requests++;
            if(expectedReferer!=null&&request.Headers.Referrer!=expectedReferer)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden){RequestMessage=request});
            var url=request.RequestUri!.AbsoluteUri;
            if(url.EndsWith("/jump")||url.EndsWith("/jump.m3u8")||url.EndsWith("/loop")||url.EndsWith("/local")){
                var target=url.EndsWith("/loop")?"/loop":url.EndsWith("/local")?"https://127.0.0.1/x":"/a/1.m3u8";
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Found){RequestMessage=request,Headers={Location=new Uri(target,UriKind.RelativeOrAbsolute)}});
            }
            if(status.TryGetValue(url,out var code))return Task.FromResult(new HttpResponseMessage(code));
            if(!files.TryGetValue(url,out var body))return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            var response=new HttpResponseMessage(HttpStatusCode.OK){Content=new ByteArrayContent(body),RequestMessage=request};
            if(url.EndsWith(".m3u8"))response.Content.Headers.ContentType=new("application/vnd.apple.mpegurl");
            response.Content.Headers.ContentLength=body.Length;
            return Task.FromResult(response);
        }
    }
    sealed class Capture(List<string> rows):IProgress<string>{public void Report(string value)=>rows.Add(value);}
    public static async Task Run(string encoder,Action<bool,string> check){
        void Test(bool ok,string label)=>check(ok,"播放接收 · "+label);
        var reports=new List<string>();
        var receive=new SegmentTransfer.Reception(21,21*1048576,new Capture(reports));
        for(int i=1;i<=21;i++)receive.Received(1048576,i<3?i*100:2100+i);
        Test(reports.SequenceEqual(["接收 1/21 · 1 MiB","接收 3/21 · 3 MiB","接收 20/21 · 20 MiB","接收 21/21 · 21 MiB"]),
            "首片、慢速进度、二十片和末片按完成顺序更新");
        try{receive.Received(1);throw new Exception("未拦截超限内容");}
        catch(InvalidDataException){Test(reports.Count==4,"超过总大小限制时不报成功进度");}
        reports.Clear();
        var parallel=new SegmentTransfer.Reception(100,100*1048576,new Capture(reports));
        Parallel.For(0,100,_=>parallel.Received(1048576,100));
        Test(reports.SequenceEqual(new[]{1,20,40,60,80,100}.Select(i=>$"接收 {i}/100 · {i} MiB")),"并发接收不倒退或漏报末片");
        var root=Directory.CreateTempSubdirectory("xuji-hls-").FullName;
        var work=Directory.CreateDirectory(Path.Combine(root,"parts")).FullName;
        string Seg(int n){
            var file=Path.Combine(work,$"seg{n}.ts");
            MediaEngine.Run(encoder,["-nostdin","-v","error","-y","-f","lavfi","-i","testsrc=size=320x180:rate=10",
                "-f","lavfi","-i","sine=frequency=440","-t","2","-c:v","libx264","-pix_fmt","yuv420p","-c:a","aac",
                "-f","mpegts",file]).GetAwaiter().GetResult();
            return file;
        }
        var seg0=await File.ReadAllBytesAsync(Seg(0));
        var seg1=await File.ReadAllBytesAsync(Seg(1));
        const string origin="https://cdn.example.com/a/";
        string Text(string body)=>body;
        var media=Text("#EXTM3U\n#EXT-X-TARGETDURATION:3\n#EXTINF:2.0,\n0.ts\n#EXTINF:2.0,\n1.ts\n#EXT-X-ENDLIST\n");
        var master=Text("#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=100000\nv.m3u8\n#EXT-X-ENDLIST\n");
        var files=new Dictionary<string,byte[]>{
            [origin+"1.m3u8"]=Encoding.UTF8.GetBytes(master),
            [origin+"v.m3u8"]=Encoding.UTF8.GetBytes(media),
            [origin+"0.ts"]=seg0,[origin+"1.ts"]=seg1
        };
        foreach(var entry in new[]{"jump","jump.m3u8"}){
            var saved=await DirectMedia.DownloadAsync(new Uri("https://cdn.example.com/"+entry),Path.Combine(root,entry),encoder,null,default,transport:()=>new Fake(files,[]));
            Test(File.Exists(saved),"302 后按最终清单目录解析相对地址 "+entry);
        }
        var page=new Uri("https://source.example.com/watch/1");
        var withReferer=await DirectMedia.DownloadAsync(new Uri("https://cdn.example.com/jump.m3u8"),
            Path.Combine(root,"referer"),encoder,null,default,transport:()=>new Fake(files,[],page),referer:page);
        Test(File.Exists(withReferer),"来源地址随跳转、清单和分片请求保留");
        foreach(var entry in new[]{"loop","local"}){
            var denied=false;
            try{await DirectMedia.DownloadAsync(new Uri("https://cdn.example.com/"+entry),Path.Combine(root,entry),encoder,null,default,transport:()=>new Fake(files,[]));}
            catch(InvalidDataException){denied=true;}
            Test(denied,"拒绝非法跳转 "+entry);
        }
        var handler=new Fake(files,[]);
        var output=await HlsDownload.DownloadCore(new Uri(origin+"1.m3u8"),null,handler,Path.Combine(root,"out"),encoder,null,default);
        var info=await new MediaEngine(encoder,Path.Combine(Path.GetDirectoryName(encoder)!,"ffprobe.exe")).Probe(output);
        Test(File.Exists(output)&&info.Audio&&info.Width==320&&Math.Abs(info.Duration-4)<0.5,"清晰度跳转、分片下载、封装与探测");
        Test(File.Exists(output+".sha256")||File.Exists(Path.Combine(Path.GetDirectoryName(output)!,"source.sha256")),"写入成片摘要");
        static int Parts(string path)=>Directory.EnumerateFiles(path,"*",SearchOption.AllDirectories)
            .Count(p=>Path.GetFileName(p).Length>=7&&char.IsAsciiDigit(Path.GetFileName(p)[0])&&Path.GetExtension(p) is ".bin" or ".sha256");
        Test(Parts(Path.GetDirectoryName(output)!)==0,"成功写入原片与回执后清理已合流分片");
        var interrupted=Path.Combine(root,"interrupted");
        void StopPublish(){
            if(Directory.Exists(interrupted)&&Directory.EnumerateFiles(interrupted,"source.sha256",SearchOption.AllDirectories).Any())
                throw new OperationCanceledException();
        }
        bool stopped=false;
        try{await HlsDownload.DownloadCore(new Uri(origin+"v.m3u8"),media,new Fake(files,[]),interrupted,encoder,null,default,StopPublish);}
        catch(OperationCanceledException){stopped=true;}
        Test(stopped&&Parts(interrupted)==4,"入库前中断保留两片和续传凭据");
        var savedDir=Path.GetDirectoryName(Directory.EnumerateFiles(interrupted,"source.sha256",SearchOption.AllDirectories).Single())!;
        var stranger=Path.Combine(savedDir,"009999.bin");
        File.WriteAllText(stranger,"unrelated");
        var resume=new Fake([],[]);
        var resumed=await HlsDownload.DownloadCore(new Uri(origin+"v.m3u8"),media,resume,interrupted,encoder,null,default);
        Test(resume.Requests==0&&File.Exists(resumed)&&Parts(interrupted)==1&&File.ReadAllText(stranger)=="unrelated",
            "续传无需重复请求，清理只触及本清单已验证的分片");
        string Vod(string name)=>Path.Combine(work,name);
        string proof=new('A',64);
        foreach(string n in new[]{"00000","00001"}){
            File.WriteAllBytes(Vod(n+".ts"),seg0);
            File.WriteAllText(Vod(n+".sha256"),proof);
        }
        SegmentTransfer.ReleaseParts(Vod,[proof,new string('B',64)],hls:false);
        Test(!File.Exists(Vod("00000.ts"))&&!File.Exists(Vod("00000.sha256"))&&
            File.Exists(Vod("00001.ts"))&&File.Exists(Vod("00001.sha256")),"只清理凭据一致的公开 VOD 分片");
        try{await SegmentTransfer.Publish(Vod("00001.ts"),seg1,new CancellationToken(true));}
        catch(OperationCanceledException){}
        Test(!Directory.EnumerateFiles(work,"*.tmp").Any()&&File.ReadAllBytes(Vod("00001.ts")).SequenceEqual(seg0),
            "取消发布清理临时文件，原分片保持完整");
        int before=handler.Requests;
        var again=await HlsDownload.DownloadCore(new Uri(origin+"1.m3u8"),null,handler,Path.Combine(root,"out"),encoder,null,default);
        Test(again==output&&handler.Requests-before==2,"已完成的同一清单只复核清单，不再下载分片");
        var missing=await HlsDownload.DownloadCore(new Uri(origin+"v.m3u8"),null,new Fake(files,new(){[origin+"1.ts"]=HttpStatusCode.NotFound}),
            Path.Combine(root,"out2"),encoder,null,default).ContinueWith(t=>t.IsFaulted);
        Test(missing&&!Directory.EnumerateFiles(Path.Combine(root,"out2"),"source.mp4",SearchOption.AllDirectories).Any(),"分片缺失时不留下成片");
        var redirect=await HlsDownload.DownloadCore(new Uri(origin+"1.m3u8"),null,new Fake(files,new(){[origin+"1.m3u8"]=HttpStatusCode.Found}),
            Path.Combine(root,"out3"),encoder,null,default).ContinueWith(t=>t.IsFaulted);
        Test(redirect,"拒绝未提供目标的跳转");
        var captured=await DirectMedia.DownloadAsync(new PlayMedia(new Uri(origin+"v.m3u8"),"POST",media,new Uri(origin)),
            Path.Combine(root,"captured"),encoder,null,default,transport:()=>new Fake(files,[]));
        Test(File.Exists(captured),"POST 返回的 M3U8 正文可直接下载分片并封装");
        var plain=await HlsDownload.DownloadCore(new Uri(origin+"v.m3u8"),media,new Fake(files,[]),Path.Combine(root,"out4"),encoder,null,default);
        Test(File.Exists(plain),"已取得清单正文时不再请求清单");
        try{Directory.Delete(root,true);}catch(IOException){}
    }
}



