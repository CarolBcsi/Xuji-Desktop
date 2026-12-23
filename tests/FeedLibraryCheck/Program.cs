using System.Net;
using Microsoft.Data.Sqlite;
using Xuji.Core;
static void Check(bool ok,string label){
    if(!ok)throw new Exception(label);
    Console.WriteLine("PASS "+label);
}
string root=Directory.CreateDirectory(Path.Combine(@"E:\","xuji-feed-"+Guid.NewGuid().ToString("N"))).FullName;
RuntimePaths.TestDirectory=Directory.CreateDirectory(Path.Combine(root,"库")).FullName;
string ff=Path.GetFullPath(args.Single()),path=RuntimePaths.Database;
var a=new MediaFolders(Path.Combine(root,"下载 A"),Path.Combine(root,"出片"));
var b=a with{Download=Path.Combine(root,"下载 B")};
const string show="LocalSample",site="FSDM",title="春日 物语";
string Expected(MediaFolders folders,int ep)=>Path.Combine(folders.Download,title,$"《{title}》第{ep}集.mp4");
using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(2));
var ct=timeout.Token;
async Task<string> Sample(string name,string color,string size="320x240"){
    var file=Path.Combine(Directory.CreateDirectory(Path.Combine(root,"输入")).FullName,name+".mp4");
    await MediaEngine.Run(ff,["-v","error","-n","-nostdin","-f","lavfi","-i",$"color=c={color}:s={size}:r=24",
        "-f","lavfi","-i","sine=frequency=490:sample_rate=48000","-t","1.5","-threads","1","-c:v","libx264","-pix_fmt","yuv420p","-c:a","aac",file],ct);
    return file;
}
try{
    var bytes=File.ReadAllBytes(await Sample("本机样片","red","1920x1080"));
    var narrow=File.ReadAllBytes(await Sample("宽度不足","yellow","1918x1080"));
    var shortFrame=File.ReadAllBytes(await Sample("高度不足","green","1920x1078"));
    string tail=await Sample("片尾","blue");
    var xml="<rss version='2.0'><channel><title>春日 物语</title>"+string.Concat(Enumerable.Range(1,5).Select(i=>
        $"<item><title>春日 物语 S1E0{i} [简中]</title><enclosure type='video/mp4' url='https://www.fsdm03.com/episode0{i}.mp4'/></item>"))+"</channel></rss>";
    FeedDownloadRequest Request(Store db,int ep)=>new(show,1,ep,new Uri($"https://www.fsdm03.com/episode0{ep}.mp4"),true,db.Control().Generation);
    Task<FeedDownloadResult> Fetch(Store db,int ep,Handler handler)=>db.DownloadVerifiedFeed(Request(db,ep),ct,null,handler);
    var denied=new Handler(bytes);
    string oldFile;
    using(var db=new Store(path)){
        var now=DateTimeOffset.UtcNow.AddMinutes(-1);
        var detail=new SiteDetail(show,title,1,"日本",2,"ok",[1,2,3,4,5],[],[],[],[]);
        db.RecordScan(new SiteScan(site,"main",now,[1,2,3,4,5,6,7],[detail]),now);
        db.ConfirmDiscovery(site,show,1,now);
        db.SetPermission(show,"tracking",true);
        db.SetPermission(show,"download",true);
        db.ConfigureEncoder(ff);
        db.SetRenderPreferences(new(false,26){Route=RenderRoute.Standard});
        db.StartDrill();
        var report=db.ImportFeedSnapshot(site,show,1,xml,true);
        Check(report.Status=="ok"&&report.Entries.Length==5,"本地 RSS 导入");
        async Task Reject(Func<Task> action,string label){
            try{await action();throw new Exception("低清误通过 "+label);}
            catch(InvalidDataException e)when(e.Message.Contains("1080p")){Check(true,label+" · "+e.Message);}
        }
        await Reject(()=>Fetch(db,1,new Handler(narrow)),"未启用新目录时旧业务下载也拒绝宽度不足");
        oldFile=(await Fetch(db,1,new Handler(bytes))).Path;
        Check(oldFile.StartsWith(Path.Combine(RuntimePaths.Data,"feed-downloads"))&&File.Exists(oldFile),"传统原片路径");
        // Simulate a perfectly matching pre-upgrade low-resolution receipt.
        void ReplacePrior(byte[] sample){
            File.WriteAllBytes(oldFile,sample);
            using var sql=new SqliteConnection("Data Source="+path);
            sql.Open();
            using var q=sql.CreateCommand();
            q.CommandText="UPDATE feed_receipt SET digest=$digest,bytes=$bytes";
            q.Parameters.AddWithValue("$digest",MediaEngine.Hash(oldFile));q.Parameters.AddWithValue("$bytes",sample.LongLength);
            if(q.ExecuteNonQuery()!=1)throw new Exception("预期仅有一条隔离凭据");
        }
        ReplacePrior(narrow);
        var oldGap=db.DiscoveryQueue(DateTimeOffset.UtcNow).Single(g=>g.Episode==1);
        await Reject(()=>db.PrepareFeedEpisode(report,oldGap,tail,true,(_,_)=>throw new Exception("unexpected transfer"),ct),
            "旧凭据摘要及长度匹配仍复测正片分辨率");
        Check(db.Intakes().Count==0&&File.ReadAllBytes(oldFile).SequenceEqual(narrow),"旧低清文件不删除、不进入接收队列");
        ReplacePrior(bytes);
        db.Stop();
        MediaLibraryPaths.Save(db,MediaLibraryPaths.Read(),a);
        db.SetSourceDownload(site,false);
        db.StartDrill();
        try{await Fetch(db,2,denied);throw new Exception("accepted disabled source");}
        catch(InvalidOperationException){Check(denied.Count==0,"禁用下载时不触发请求");}
        db.Stop();db.SetSourceDownload(site,true);db.StartDrill();
        try{await db.DownloadVerifiedFeed(Request(db,2) with{Authorized=false},ct,null,denied);throw new Exception("accepted without consent");}
        catch(InvalidOperationException){Check(denied.Count==0,"单次未许可不触发请求");}
        await Reject(()=>Fetch(db,2,new Handler(shortFrame)),"新目录拒绝高度不足");
        Check(!File.Exists(Expected(a,2))&&!Directory.EnumerateFiles(a.Download,"*.part",SearchOption.AllDirectories).Any(),
            "低清下载不登记、不占用目标，允许重新接收高清");
        try{await Fetch(db,2,new Handler(bytes,truncate:true));throw new Exception("accepted truncated");}
        catch(EndOfStreamException){
            string dir=Path.Combine(a.Download,".序集工作区","feed-downloads");
            Check(Directory.GetFiles(dir,"*.resume",SearchOption.AllDirectories).Length==1&&
                !File.Exists(Expected(a,2)),"中断仅保留 E 盘工作区断点");
        }
        db.Stop();
        MediaLibraryPaths.Save(db,a,b);
    }
    using(var db=new Store(path)){
        db.StartDrill();
        var report=db.ImportFeedSnapshot(site,show,1,xml,true);
        var requests=new Handler(bytes);
        var resumed=await Fetch(db,2,requests);
        Check(requests.Count==1&&resumed.Resumed==bytes.Length/2&&resumed.Path==Expected(a,2)&&
            File.ReadAllBytes(resumed.Path).SequenceEqual(bytes),"重启、改目录、Range 续传完成并保留冻结路径");
        var fresh=await Fetch(db,3,new Handler(bytes));
        Check(fresh.Path==Expected(b,3)&&File.ReadAllBytes(fresh.Path).SequenceEqual(bytes),"新任务采用新目录");
        File.WriteAllText(Expected(b,4),"保留");
        try{await Fetch(db,4,denied);throw new Exception("overwrote original");}
        catch(IOException){Check(denied.Count==0&&File.ReadAllText(Expected(b,4))=="保留","同名原件零请求、无覆盖");}
        var gaps=db.DiscoveryQueue(DateTimeOffset.UtcNow).ToDictionary(x=>x.Episode);
        Task<FeedDownloadResult> Never(FeedDownloadRequest request,CancellationToken token)=>throw new Exception("unexpected network");
        foreach(var ep in new[]{1,2,3}){
            var id=await db.PrepareFeedEpisode(report,gaps[ep],tail,true,Never,ct);
            string original=ep switch{1=>oldFile,2=>resumed.Path,_=>fresh.Path};
            Check(id!=null&&db.Intakes().Single(x=>x.Id==id).Source==original,"凭据复核复用 E"+ep);
        }
        var audit=await db.AuditMaterials(show,ct);
        Check(audit.Lines.Count(x=>x.Kind=="新下载"&&x.Added)==3,"素材审计区分原件、缓存和旧记录");
        var job=await db.PrepareFeedEpisode(report,gaps[5],tail,true,(r,t)=>db.DownloadVerifiedFeed(r,t,null,new Handler(bytes)),ct);
        Check(job!=null&&db.Intakes().Single(x=>x.Id==job).Source==Expected(b,5),"订阅自动下载直接交接");
        db.ConfigureChunkPlan(true,1);
        for(int i=0;i<4;i++)Check(await db.ProcessIntake(ct,db.Control().Generation),"订阅收件");
        var intakes=db.Intakes();
        var legacy=intakes.Single(x=>x.Episode==1);
        Check(intakes.All(x=>x.State=="ready")&&legacy.Local!=oldFile&&intakes.Where(x=>x.Episode!=1).All(x=>x.Local==x.Source),
            "续传与新下载直接复用已核实原片，传统订阅保留接收副本");
        Check(db.ChunkEntries().Single().Intake==legacy.Id&&
            Directory.EnumerateFiles(b.Output,"source.mp4",SearchOption.AllDirectories).Single()==legacy.Local,
            "仅传统路径写接收副本和分片");
        var verified=await db.AuditMaterials(show,ct);
        Check(verified.Lines.Count(x=>x.Kind=="新下载"&&x.Added)==4&&verified.Lines.Count(x=>x.Kind=="受管副本")==1,
            "素材审计不重复计算已归档原片");
        Check(!Directory.EnumerateDirectories(Path.Combine(RuntimePaths.Data,"feed-downloads")).Skip(1).Any(),"新任务未再写旧缓存");
        db.Stop();
    }
}finally{
    SqliteConnection.ClearAllPools();
    Directory.Delete(root,true);
}

sealed class Handler(byte[] bytes,bool truncate=false):HttpMessageHandler{
    public int Count;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken token){
        if(++Count!=1||req.RequestUri!.IdnHost!="www.fsdm03.com"||req.Method!=HttpMethod.Get||req.Headers.Contains("Cookie"))
            throw new Exception("unexpected fixture request");
        int from=(int)(req.Headers.Range?.Ranges.Single().From??0);
        int length=truncate?bytes.Length/2:bytes.Length-from;
        if(from!=0&&req.Headers.IfRange?.EntityTag?.Tag!="\"test\"")throw new Exception("missing If-Range");
        var result=new HttpResponseMessage(from==0?HttpStatusCode.OK:HttpStatusCode.PartialContent){
            Content=new ByteArrayContent(bytes,from,length)};
        result.Content.Headers.ContentType=new("video/mp4");
        result.Content.Headers.ContentLength=bytes.Length-from;
        if(from!=0)result.Content.Headers.ContentRange=new(from,bytes.Length-1,bytes.Length);
        result.Headers.ETag=new("\"test\"");
        return Task.FromResult(result);
    }
}
