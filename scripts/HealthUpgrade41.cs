using Xuji.Core;
using Microsoft.Data.Sqlite;
using System.Diagnostics;

// Synthetic schedule database made by the previous MSI's own Core. No registry operation.
if(args is not [var version,var worker,var key,var action]||Store.InstalledVersion!=version||
   !Guid.TryParseExact(key,"N",out _)||action is not ("prepare" or "upgrade" or "restore"))
    throw new InvalidDataException("演练参数不符");
var root=Path.Combine(Path.GetTempPath(),"xuji-health-pair-"+key);
var day=new DateTimeOffset(2026,4,1,19,35,0,TimeSpan.FromHours(8));
void Test(bool ok,string label){
    if(!ok)throw new InvalidDataException(label);
    Console.WriteLine($"PASS 日报试升 {version} {action} · {label}");
}
long Entries(string file){
    using var sql=new SqliteConnection(new SqliteConnectionStringBuilder{
        DataSource=file,Mode=SqliteOpenMode.ReadOnly,Pooling=false}.ToString());
    sql.Open();
    using var q=sql.CreateCommand();
    q.CommandText="SELECT count(*) FROM sqlite_master WHERE type='table' AND name='shelf_health'";
    if((long)q.ExecuteScalar()! ==0)return -1;
    q.CommandText="SELECT count(*) FROM shelf_health";
    return (long)q.ExecuteScalar()!;
}
long Arm(Store db,string show,string path){
    var hit=db.SourceCandidates(show,1).Single(x=>x.Source=="FSDM"&&x.Bound);
    return db.ArmShelf(hit,path,"主线",0,0,19,35,db.Control().Generation,Store.PackDigest(db.PreviewPack(hit,path,"主线",0)));
}
if(action=="prepare"){
    if(Directory.Exists(root))throw new IOException();
    Directory.CreateDirectory(root);
    using var w=new WeekSandbox(root,Path.GetFullPath($"artifacts/setup-{version}/整周演练"));
    var s=w.Db;
    s.ApplyWeek(w.Preview());s.StartDrill();
    var generation=s.Control().Generation;
    var a=w.FileFor("400001-fsdm-detail.json");var b=w.FileFor("400002-fsdm-detail.json");
    Arm(s,"WeekA40",a);Arm(s,"WeekB40",b);
    File.WriteAllText(a,"{");
    File.Copy(w.FileFor("400002-fsdm-update.json"),b,true);
    Test(s.PollShelf(day,generation)&&s.PollShelf(day,generation)&&!s.PollShelf(day,generation)&&
        Entries(w.Database)==-1&&s.ShelfSchedules().Count(p=>p.State=="待复核")==1&&
        s.SourceRoutes("WeekB40",1).Any(r=>r.Episode==5),"旧版双番一条异常一条更新，原库无日报表");
    var snapshot=OfflineBackup.Create(w.Database,Path.Combine(root,"backups"));
    var branch=OfflineBackup.Restore(snapshot.Directory,Path.Combine(root,"recovery"));
    Test((await BackupCompare.Compare(snapshot.Directory,branch.Directory,true)).Matched&&
        branch.Files[0].Intent=="stopped"&&Entries(w.Database)==-1,"升级前独立封存与还原副本逐表匹配，回退分支已停机");
    File.Copy(Path.Combine(branch.Directory,"offline.db"),Path.Combine(root,"rollback.db"));
    File.WriteAllLines(Path.Combine(root,"handoff"),[key,generation.ToString(),Path.GetFileName(Path.GetDirectoryName(w.Folder)!)]);
    return;
}
var info=File.ReadAllLines(Path.Combine(root,"handoff"));
if(info is not [_,_,_]||info[0]!=key||!info[2].StartsWith("week-")||!Guid.TryParseExact(info[2][5..],"N",out _))
    throw new InvalidDataException("演练目录不符");
var home=Path.Combine(root,info[2]);
var database=action=="upgrade"?Path.Combine(home,"queue","offline.db"):Path.Combine(root,"rollback.db");
if(!File.Exists(database)||Entries(database)!=-1)throw new InvalidDataException("分支已有日报数据");
var psi=new ProcessStartInfo(Path.GetFullPath(worker)){UseShellExecute=false,CreateNoWindow=true};
psi.ArgumentList.Add("--db");psi.ArgumentList.Add(database);
using var process=Process.Start(psi)??throw new IOException();
try{
    await RuntimePaths.Send(database,"status");
    using var db=new Store(database);
    Test(!process.HasExited&&db.Control()==("stopped",long.Parse(info[1])+1)&&!db.ActivateRelease(version)&&
        db.ShelfSchedules().Count(x=>x.State=="已失效")==1&&db.ShelfSchedules().Count(x=>x.State=="待复核")==1&&
        db.SourceOptions("WeekA40",1).All(x=>x.Source!="FSDM")&&db.SourceRoutes("WeekB40",1).Any(x=>x.Episode==5),
        "独立 Worker 启动保持停止，代次仅加一，旧故障和另一部映射正确");
    await RuntimePaths.Send(database,"shutdown");
    Test(process.WaitForExit(7000)&&process.ExitCode==0&&Entries(database)==-1,"独立进程正常退出且未提前创建日报表");
}finally{
    if(!process.HasExited){
        try{await RuntimePaths.Send(database,"shutdown");}catch(IOException){}catch(OperationCanceledException){}
        if(!process.WaitForExit(6000))process.Kill();
    }
}
using var reopened=new Store(database);
#if HEALTH41
if(action!="upgrade")throw new InvalidDataException();
var rows=reopened.ReadHealth().Rows;
Test(rows.Length==2&&rows.All(x=>x.Trusted==null&&!x.CanRepair&&x.Current=="未知")&&
    rows.Single(x=>x.Show=="WeekA40").Result=="待复核"&&Entries(database)==-1,
    "只读兼容旧计划，历史失败不能盲修，不补造可信时间");
reopened.StartDrill();
var detail=Path.Combine(home,"weekly","400002-fsdm-detail.json");
long id=Arm(reopened,"WeekB40",detail);
Test(Entries(database)==1&&reopened.PollShelf(day.AddDays(1),reopened.Control().Generation)&&
    reopened.ReadHealth().Rows.Single(x=>x.Id==id) is {Result:"无新增",Current:"3"}&&
    reopened.ShelfSchedules().Count(x=>x.State=="等待")==1,"另行登记才建表，新观察不复用旧计划也不重复计算新增");
reopened.Stop();
var backup=OfflineBackup.Create(database,Path.Combine(root,"after"));
Test(backup.Files[0].Tables["shelf_health"]==1&&backup.Files[0].Tables["shelf_schedule"]==3&&
    RestoreInventory.Read(backup.Directory).Single(x=>x.Kind=="观察日报") is {Count:1,Review:false},
    "新端再封存只含一条日报、三条计划，清单可核对");
#else
if(action!="restore")throw new InvalidDataException();
Test(reopened.ShelfSchedules().Length==2&&Entries(database)==-1&&reopened.Shows().All(s=>s.Tracking&&!s.Download&&!s.Upload),
    "旧版只打开独立恢复副本，不继承试升新增的表、计划或权限");
#endif
Test(reopened.Control().Intent=="stopped"&&reopened.Inbox().Count==0&&reopened.Jobs().Count==0&&
    reopened.Intakes().Count==0&&reopened.RenderJobs().Count==0&&reopened.Submissions().Count==0,
    "停止且无收件、接收、渲染或模拟投稿");
