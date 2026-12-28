using System.Text.Json;
using Microsoft.Data.Sqlite;
using Xuji.Core;

var root=Directory.CreateTempSubdirectory("xuji-gap-order-");
RuntimePaths.TestDirectory=root.FullName;
AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY",root.CreateSubdirectory("app").FullName+Path.DirectorySeparatorChar);
root.CreateSubdirectory("番剧_拼接");
var folder=root.CreateSubdirectory("下载");
var path=RuntimePaths.Database;
using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(45));
var token=timeout.Token;
void Check(bool ok,string note){
    if(!ok)throw new Exception(note);
    Console.WriteLine("PASS "+note);
}
void Sql(string command,params object[] args){
    using var cx=new SqliteConnection("Data Source="+path);
    cx.Open();
    using var q=cx.CreateCommand();
    q.CommandText=command;
    for(int i=0;i<args.Length;i++)q.Parameters.AddWithValue("$"+i,args[i]);
    q.ExecuteNonQuery();
}
var body=new Dictionary<string,string>();
string extra="";
async Task Tick(string? expected,string label){
    using var db=new Store(path);
    var observed=new List<string>();
    Task<PlayMedia> Resolve(PlayPageRequest request,CancellationToken ct){
        Check(request.Episode==12&&request.Season==1,"只探测当季第 12 集");
        observed.Add(request.Show);
        throw new TimeoutException("模拟线路超时");
    }
    var result=await db.WatchDownloadCore("",Resolve,token,()=>throw new Exception("意外媒体请求"),
        (url,ct)=>Task.FromResult(url.Host=="www.fsdm03.com"?body[url.AbsolutePath]:extra));
    Check((expected==null?observed.Count==0:observed.Distinct().SequenceEqual([expected]))&&
        !db.WatchReceivedThisPass&&db.Intakes().Count==0,label+" · "+result);
}
try{
    var titles=new[]{"星港漫游","银河游记","晨光航线","星海学生会"};
    var entries=titles.Select((name,i)=>new BangumiEntry(554779+i,name,name,1,2026)).ToArray();
    var now=DateTimeOffset.UtcNow;
    var files=Enumerable.Range(1,11).ToArray();
    ShowRow first,last;
    TrackProof proof;
    using(var db=new Store(path)){
        var encoder=Path.Combine(root.FullName,"ffmpeg.exe");
        File.WriteAllBytes(encoder,[]);
        File.WriteAllBytes(Path.Combine(root.FullName,"ffprobe.exe"),[]);
        db.ConfigureEncoder(encoder);
        db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));
        db.SetSourceDownload("FSDM",true);
        var rice=db.SourceProviders().Single(p=>p.Name=="xfdmnext").Id;
        db.SetSourceDownload(rice,true);
        db.SaveBangumiCalendar(entries);
        foreach(var entry in entries){
            var key=db.TrackBangumi(entry);
            db.SetPermission(key,"download",true);
            db.SetPermission(key,"upload",true);
            string tag="Order"+entry.Id;
            string link="https://www.fsdm03.com/voddetail/"+tag+".html";
            db.ImportSourcePage("FSDM",key,1,JsonSerializer.Serialize(new[]{new{title=entry.Name,link}}));
            db.BindSource(db.SourceCandidates(key,1).Single(h=>h.Source=="FSDM"),true);
            body[new Uri(link).AbsolutePath]=$"<html><h1>{entry.Name}</h1><a href='/vodplay/{tag}-1-12.html'>第12话</a></html>";
        }
        first=db.Shows().First();
        last=db.Shows().Last();
        db.ImportSourcePage(rice,last.Id,1,JsonSerializer.Serialize(new[]{new{title=last.Site,id=35}}));
        db.BindSource(db.SourceCandidates(last.Id,1).Single(h=>h.Source==rice),true);
        extra=JsonSerializer.Serialize(new{id=35,title=last.Site,sources=new[]{new{name="简中",episodes=new[]{new{title="第12话",id=62}}}}});
        foreach(int ep in files){
            using var file=File.Create(Path.Combine(folder.FullName,$"《{last.Site}》第{ep}话.mp4"));
            file.SetLength(1048576);
        }
        Check(TrackedLocalFiles.Locate()==folder.FullName&&
            TrackedLocalFiles.Scan(folder.FullName,db.Shows())[last.Id].SequenceEqual(files),"隔离素材目录 1–11，不伪造接收回执");
        db.StartDrill();
        foreach(var owner in db.Shows()){
            foreach(var hit in db.SourceCandidates(owner.Id,1).Where(x=>x.Bound)){
                var data=hit.Source==rice?new Detail(extra,"application/json"):new Detail(body[new Uri(hit.Link).AbsolutePath]);
                await db.RefreshOnlineEpisodesCoreAsync(hit,true,data,token,db.Control().Generation);
            }
            var checks=db.SourceOptions(owner.Id,1).Select(r=>new SourceCheck(r.Provider,"匹配","已读",1){
                Numbers=[12],Selected=[12],ExactTitle=r.Title,Line=r.Line}).ToArray();
            db.SaveProof(owner,1,db.BangumiFor(owner.Id)!.Value,[new(12,12,"2025-01-01")],checks);
        }
        proof=new(now,last.Site,1,db.BangumiFor(last.Id)!.Value,[],db.SourceOptions(last.Id,1)
            .Select(r=>new SourceCheck(r.Provider,"匹配","已读",1){Selected=[12],ExactTitle=r.Title,Line=r.Line}).ToArray());
        int Gap(TrackProof p,int? total=12)=>Store.MappedLibraryGap(last,p.Subject,1,files,p,total,now,_=>true);
        Check(Gap(proof)==12&&Gap(proof with{Sites=[proof.Sites[0],proof.Sites[0]]})==0&&Gap(proof,11)==0,
            "多站属实才提前，同站多线或超上限不提前");
        Check(Gap(proof with{Air=[new(12,12,"2099-01-01")]})==0&&Gap(proof with{Season=3})==0&&
            Store.MappedLibraryGap(last with{Upload=false},proof.Subject,1,files,proof,12,now,_=>true)==0,
            "不提前未播、错季或未开启投稿项");
        Check(db.WatchCounts()[last.Id].Received==0,"磁盘旧文件不作为已接收回执");
    }
    await Tick(last.Id,"后排多站缺集可提前");
    await Tick(first.Id,"进程重开后普通首部保留原顺序");
    Sql("DELETE FROM watch_retry WHERE show=$0; UPDATE tracking_proof SET payload=$1 WHERE show_id=$0",
        last.Id,JsonSerializer.Serialize(proof with{At=now.AddHours(-10)}));
    using(var db=new Store(path)){
        foreach(var owner in db.Shows().Where(x=>x.Id!=last.Id))db.SetPermission(owner.Id,"download",false);
        db.WatchStatuses();
    }
    await Tick(null,"过期凭据只能安排查集，不能访问媒体");
    // The scan hint was persisted by the preceding tick. Read it at the
    // current clock, not the earlier instant used to manufacture old proof.
    now=DateTimeOffset.UtcNow;
    var waiting=new OnlineWatchStatus(last.Id,proof.Subject,1,now.AddHours(1),"等待",0);
    var eligible=waiting with{Due=now.AddMinutes(-1)};
    using(var db=new Store(path)){
        Check(db.DueGapScan([waiting],now)==null&&db.DueGapScan([eligible],now)==eligible,
            "不抢未到期任务，原查集时间到后才能提早处理");
        db.ReserveGapScan(eligible,now,true);
        Check(db.WatchStatuses().Single().Due>now.AddMinutes(9),"发请求前持久保留查集冷却");
    }
    using(var db=new Store(path)){
        Sql("INSERT OR REPLACE INTO watch_gap_scan VALUES($0,$1,1,$2)",last.Id,proof.Subject,now.UtcTicks);
        Check(db.DueGapScan([eligible],now)==null,"重开后保留普通番轮次，不连续加速");
    }
}finally{
    RuntimePaths.TestDirectory=null;
    SqliteConnection.ClearAllPools();
    if(root.Name.StartsWith("xuji-gap-order-",StringComparison.Ordinal)&&!root.Attributes.HasFlag(FileAttributes.ReparsePoint))
        root.Delete(true);
}

sealed class Detail(string page,string mime="text/html"):HttpMessageHandler{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)=>
        Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK){RequestMessage=request,
            Content=new StringContent(page,System.Text.Encoding.UTF8,mime)});
}
