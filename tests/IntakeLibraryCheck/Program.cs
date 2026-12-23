using Microsoft.Data.Sqlite;
using Xuji.Core;

static void Check(bool ok,string label){
    if(!ok)throw new Exception(label);
    Console.WriteLine("PASS "+label);
}
string root=Directory.CreateDirectory(Path.Combine(@"E:\","xuji-intake-"+Guid.NewGuid().ToString("N"))).FullName;
RuntimePaths.TestDirectory=Directory.CreateDirectory(Path.Combine(root,"库")).FullName;
string ff=Path.GetFullPath(args.Single()),path=RuntimePaths.Database;
var a=new MediaFolders(Path.Combine(root,"原片"),Path.Combine(root,"出片 A"));
var b=new MediaFolders(Path.Combine(root,"原片 B"),Path.Combine(root,"出片 B"));
const string show="LocalSample";
const string title="春日 物语";
string Expected(MediaFolders folders,int ep)=>Path.Combine(folders.Output,title,$"《{title}》第{ep}集.mp4");
using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(2));
var ct=timeout.Token;
async Task<string> Sample(string name,string color,string size){
    var file=Path.Combine(Directory.CreateDirectory(Path.Combine(root,"输入")).FullName,name+".mp4");
    await MediaEngine.Run(ff,["-v","error","-n","-nostdin","-f","lavfi","-i",$"color=c={color}:s={size}:r=24",
        "-f","lavfi","-i","sine=frequency=490:sample_rate=48000","-t","1.5","-threads","1","-c:v","libx264","-pix_fmt","yuv420p","-c:a","aac",file],ct);
    return file;
}
try{
    string source=await Sample("本机样片","red","1920x1080"),tail=await Sample("片尾","blue","320x240");
    long oldId,newId,reusedId;
    var original=MediaLibraryPaths.EpisodePath(a.Download,title,5);
    using(var db=new Store(path)){
        var now=DateTimeOffset.UtcNow.AddSeconds(-4);
        var detail=new SiteDetail(show,title,1,"日本",2,"ok",[1,2,3,4,5,6],[],[],[],[]);
        db.RecordScan(new SiteScan("offline","main",now,[1,2,3,4,5,6,7],[detail]),now);
        db.ConfirmDiscovery("offline",show,1,now);
        db.SetPermission(show,"tracking",true);
        db.SetPermission(show,"download",true);
        db.ConfigureEncoder(ff);
        db.SetRenderPreferences(new(false,26){Route=RenderRoute.Standard});
        db.StartDrill();
        var gaps=db.DiscoveryQueue(now).ToDictionary(x=>x.Episode);
        oldId=db.AddIntake(gaps[1],source,tail,false);
        db.Stop();
        MediaLibraryPaths.Save(db,MediaLibraryPaths.Read(),a);
        db.StartDrill();
        newId=db.AddIntake(gaps[2],source,tail,false);
        var old=db.Intakes().Single(x=>x.Id==oldId);
        var job=db.Intakes().Single(x=>x.Id==newId);
        Check(old.Local.StartsWith(Path.Combine(RuntimePaths.Data,"offline-intake"))&&old.Output.EndsWith("result.mp4"),"既有接收保留旧格式");
        Check(job.Local.StartsWith(Path.Combine(a.Output,".序集工作区","offline-intake"))&&job.Output==Expected(a,2),"冻结工作区及人读成片 "+job.Output);
        Check(await db.ProcessIntake(ct)&&db.Intakes().Single(x=>x.Id==oldId).State=="ready","启用新目录后旧任务继续");
        Directory.CreateDirectory(Path.GetDirectoryName(original)!);
        File.Copy(source,original);
        reusedId=db.AddIntake(gaps[5],original,tail,false);
        db.Stop();
        MediaLibraryPaths.Save(db,a,b);
        db.ConfigureChunkPlan(true,1);
        db.StartDrill();
        Check(db.AddIntake(gaps[2],source,tail,false)==newId,"切换后重入仍返回原接收");
        var collision=Expected(b,4);
        Directory.CreateDirectory(Path.GetDirectoryName(collision)!);
        File.WriteAllText(collision,"保留");
        try{db.AddIntake(gaps[4],source,tail,false);throw new Exception("覆盖");}
        catch(IOException){Check(File.ReadAllText(collision)=="保留"&&db.Intakes().Count==3,"已存在目标拒绝入队");}
        db.AddIntake(gaps[3],source,tail,false);
        Check(db.Intakes().Single(j=>j.Episode==3).Output==Expected(b,3),"新任务使用新目录");
        try{
            db.EnqueueRender(show,source,tail,job.Output,ff,Path.Combine(Path.GetDirectoryName(ff)!,"ffprobe.exe"));
            throw new Exception("手动队列占用接收任务的输出");
        }catch(InvalidOperationException ex)when(ex.Message.Contains("预留")){Check(true,"防止手动渲染抢用已登记路径");}
        Directory.CreateDirectory(Path.GetDirectoryName(job.Local)!);
        File.WriteAllBytes(job.Local+".part",File.ReadAllBytes(source)[..100]);
    }
    using(var db=new Store(path)){
        var gen=db.Control().Generation;
        Check(!await db.ProcessIntake(ct,gen-1),"拒绝过时代次");
        Check(await db.ProcessIntake(ct,gen),"重开并处理断点");
        var job=db.Intakes().Single(x=>x.Id==newId);
        Check(job.State=="ready"&&job.Resumed==100&&job.Output==Expected(a,2),"切换后冻结旧工作区断点续传 "+job.Error);
        Check(db.ChunkEntries().Single().Path.StartsWith(Path.Combine(a.Output,".序集工作区")),"可选分片缓存按任务冻结");
        Check(await db.ProcessIntake(ct,gen),"新任务接收");
        Check(!await RenderQueueRunner.RunOne(path,ct,gen-1),"过时代次不出片");
        for(int i=0;i<2;i++)Check(await RenderQueueRunner.RunOne(path,ct,gen),"隔离样片渲染");
        Check(db.RenderJobs().Count(j=>j.State=="completed")==2&&File.Exists(job.Output),"旧路径和新目录成片均完成 "+string.Join(",",db.RenderJobs().Select(x=>x.Error)));
        var busy=Expected(b,3);
        File.WriteAllText(busy,"禁止覆盖");
        await RenderQueueRunner.RunOne(path,ct,gen);
        Check(File.ReadAllText(busy)=="禁止覆盖"&&db.RenderJobs().Single(x=>x.Output==busy).State=="needs_review","渲染前目标被占用，保护原件");
        using(var clip=await db.VerifyDeskClip(show,1,2,newId,true,ct))
            Check(clip.File==Expected(a,2),"跨目录成片预览校验");
        Check(File.Exists(await db.CreateSourceCover(job.RenderId,1,2,ct)),"跨目录封面来源验证");
        var audit=await db.AuditMaterials(show,ct);
        Check(audit.Lines.Any(x=>x.Episode==2&&x.Path==job.Local&&x.Added),"素材审计追溯原工作区");
        Check(db.RecycleChunks(DateTimeOffset.UtcNow.AddMinutes(2),ct,gen)&&db.ChunkEntries().Any(x=>x.Intake==newId&&x.Result=="已回收"),"验证已冻结工作区分片后回收 "+db.ChunkEntries().Single(x=>x.Intake==newId).Reason);
        var copies=Directory.GetFiles(root,"source.mp4*",SearchOption.AllDirectories).Order().ToArray();
        Check(await db.ProcessIntake(ct,gen),"改目录并重启后继续接收已归档原片");
        var direct=db.Intakes().Single(x=>x.Id==reusedId);
        Check(direct.State=="ready"&&direct.Local==original&&direct.Source==original&&direct.Output==Expected(a,5)&&
            db.RenderJobs().Single(x=>x.Id==direct.RenderId).Source==original,"复用原片与最初的出片目录 "+direct.Error);
        using(var clip=await db.VerifyDeskClip(show,1,5,reusedId,false,ct))
            Check(clip.File==original,"预览复核原片");
        Check(await RenderQueueRunner.RunOne(path,ct,gen)&&db.RenderJobs().Single(x=>x.Id==direct.RenderId).State=="completed","直接读取原片出片");
        using(var clip=await db.VerifyDeskClip(show,1,5,reusedId,true,ct))
            Check(clip.File==Expected(a,5),"复用原片出片后可预览");
        Check(File.Exists(await db.CreateSourceCover(direct.RenderId,1,5,ct))&&
            File.ReadAllBytes(original).SequenceEqual(File.ReadAllBytes(source)),"提取封面不改动原片");
        Check(!db.ChunkEntries().Any(x=>x.Intake==reusedId)&&!File.Exists(original+".part")&&
            copies.SequenceEqual(Directory.GetFiles(root,"source.mp4*",SearchOption.AllDirectories).Order()),"不新增正片副本、分片或断点");
        var edited=MediaLibraryPaths.EpisodePath(b.Download,title,6);
        Directory.CreateDirectory(Path.GetDirectoryName(edited)!);
        File.Copy(source,edited);
        var rejected=db.AddIntake(db.DiscoveryQueue(DateTimeOffset.UtcNow).Single(x=>x.Episode==6),edited,tail,false);
        var bytes=File.ReadAllBytes(edited);bytes[^1]^=1;File.WriteAllBytes(edited,bytes);
        Check(await db.ProcessIntake(ct,gen)&&db.Intakes().Single(x=>x.Id==rejected) is {State:"review",RenderId:0}&&
            File.ReadAllBytes(edited).SequenceEqual(bytes),"同长度原片被替换后停止交接，保留现场");
        using var commandDb=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Pooling=false}.ToString());
        commandDb.Open();
        using var change=commandDb.CreateCommand();
        change.CommandText="UPDATE intake_library SET folder=$root WHERE job=$id";
        change.Parameters.AddWithValue("$root",b.Output);
        change.Parameters.AddWithValue("$id",newId);
        change.ExecuteNonQuery();
        try{using var denied=await db.VerifyDeskClip(show,1,2,newId,true,ct);throw new Exception("篡改冻结目录仍通过");}
        catch(InvalidDataException){Check(db.ChunkEntries().Single(x=>x.Intake==newId).Path=="","归属不一致禁止预览与回收");}
        change.CommandText="UPDATE intake_original SET folder=$root WHERE job=$id";
        change.Parameters["$root"].Value=b.Download;
        change.Parameters["$id"].Value=reusedId;
        change.ExecuteNonQuery();
        try{using var denied=await db.VerifyDeskClip(show,1,5,reusedId,false,ct);throw new Exception("篡改原片目录仍通过");}
        catch(InvalidDataException){Check(File.Exists(original)&&File.Exists(direct.Output),"冻结原片目录异常时拒绝预览，保留原片与成片");}
        db.Stop();
    }
}finally{
    SqliteConnection.ClearAllPools();
    Directory.Delete(root,true);
}
