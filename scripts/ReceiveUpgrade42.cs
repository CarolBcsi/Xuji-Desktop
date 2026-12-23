using Xuji.Core;
using Microsoft.Data.Sqlite;
using System.Diagnostics;

// Only the previous extracted Core opens the pre-upgrade recovery copy.
if(args is not [var version,var worker,var key,var action,var encoder]||Store.InstalledVersion!=version||
    !Guid.TryParseExact(key,"N",out _)||action is not ("prepare" or "upgrade" or "restore"))
    throw new InvalidDataException("演练参数不符");
var root=Path.Combine(Path.GetTempPath(),"xuji-receive-pair-"+key);
var marker=Path.Combine(root,"handoff");
var folder=Path.Combine(root,"drop");
var tail=Path.Combine(root,"ending","tail.mp4");
const string a="WeekA40",b="WeekB40";
void Test(bool ok,string label){
    if(!ok)throw new InvalidDataException(label);
    Console.WriteLine($"PASS 收件试升 {version} {action} · {label}");
}
long Tables(string file){
    using var sql=new SqliteConnection(new SqliteConnectionStringBuilder{
        DataSource=file,Mode=SqliteOpenMode.ReadOnly,Pooling=false}.ToString());
    sql.Open();
    using var q=sql.CreateCommand();
    q.CommandText="SELECT count(*) FROM sqlite_master WHERE type='table' AND name IN ('week_intake','week_intake_member')";
    return (long)q.ExecuteScalar()!;
}
if(action=="prepare"){
    if(Directory.Exists(root))throw new IOException();
    Directory.CreateDirectory(folder);Directory.CreateDirectory(Path.GetDirectoryName(tail)!);
    File.WriteAllText(tail,"receipt test placeholder");
    using var w=new WeekSandbox(root,Path.GetFullPath($"artifacts/setup-{version}/整周演练"));
    var s=w.Db;
    s.ConfigureEncoder(encoder);
    var now=DateTimeOffset.UtcNow.AddMinutes(-2);
    s.RecordScan(new("FSDM","main",now,[1,2,3,4,5,6,7],[
        new(a,"星港",1,"日本",3,"ok",[1,2,3,4,5],[1,2,4,5],[],[],[]),
        new(b,"云帆",1,"日本",7,"ok",[1,2,3,4],[1,2,4],[],[],[])]),now);
    foreach(var id in new[]{a,b}){s.ConfirmDiscovery("FSDM",id,1,now);s.SetPermission(id,"download",true);}
    s.SetPermission(a,"upload",true);
    s.ApplyWeek(w.Preview());s.StartOffline(s.Control().Generation,false);
    var generation=s.Control().Generation;
    var prior=s.WatchSourceInbox([s.SourceRoutes(a,1).Single(r=>r.Episode==3)],folder,tail,true,generation).Single();
    Test(s.Inbox().Single() is {Bind:true,Status:"等待"}&&Tables(w.Database)==0,"旧版单集等待已绑定，库中没有周批次表");
    var snap=OfflineBackup.Create(w.Database,Path.Combine(root,"before"));
    var restored=OfflineBackup.Restore(snap.Directory,Path.Combine(root,"branch"));
    Test((await BackupCompare.Compare(snap.Directory,restored.Directory,true)).Matched&&restored.Files[0].Intent=="stopped",
         "独立回退分支逐表匹配，旧库授权未触发交接");
    File.Copy(Path.Combine(restored.Directory,"offline.db"),Path.Combine(root,"rollback.db"));
    File.WriteAllLines(marker,[key,generation.ToString(),Path.GetFileName(Path.GetDirectoryName(w.Folder)!),prior.ToString()]);
    return;
}
var info=File.ReadAllLines(marker);
if(info is not [_,_,_,_]||info[0]!=key||!info[2].StartsWith("week-")||!Guid.TryParseExact(info[2][5..],"N",out _))
    throw new InvalidDataException("演练目录不符");
var database=action=="upgrade"?Path.Combine(root,info[2],"queue","offline.db"):Path.Combine(root,"rollback.db");
if(!File.Exists(database)||Tables(database)!=0)throw new InvalidDataException("分支不符");
var psi=new ProcessStartInfo(Path.GetFullPath(worker)){UseShellExecute=false,CreateNoWindow=true};
psi.ArgumentList.Add("--db");psi.ArgumentList.Add(database);
using var child=Process.Start(psi)??throw new IOException();
try{
    await RuntimePaths.Send(database,"status");
    using var db=new Store(database);
    Test(!child.HasExited&&db.Control()==("stopped",long.Parse(info[1])+1)&&!db.ActivateRelease(version)&&
        db.Inbox().Single() is {Status:"已失效",Bind:true}&&db.Inbox().Single().Id==long.Parse(info[3])&&Tables(database)==0,
        "独立后台保持停机，旧等待失效，保留原号而不重投");
    await RuntimePaths.Send(database,"shutdown");
    Test(child.WaitForExit(8000)&&child.ExitCode==0&&!db.Intakes().Any(),"独立后台正常退出且未交接");
}finally{
    if(!child.HasExited){
        try{await RuntimePaths.Send(database,"shutdown");}catch(IOException){}catch(OperationCanceledException){}
        if(!child.WaitForExit(6000))child.Kill();
    }
}
using var reopened=new Store(database);
#if RECEIVE42
if(action!="upgrade")throw new InvalidDataException();
Test(!reopened.WeekIntakeHistory().Any()&&Tables(database)==0,"查询旧库不虚构批次，不提前写新表");
reopened.StartOffline(reopened.Control().Generation,false);
var sheet=reopened.ReadWeek(1);
var board=reopened.ReadWeekReceiving(sheet,sheet.Rows);
var p=reopened.PreviewWeekEnrollment(board,board.Filter("可投递",""),folder,tail);
Test(p.Items.Length==2&&p.Items.All(i=>!i.Present)&&Tables(database)==0,"重新选择两部并预检，旧等待不阻塞新登记");
var keys=reopened.EnrollWeek(p,[]);
Test(keys.Length==2&&!keys.Contains(long.Parse(info[3]))&&Tables(database)==2&&
    reopened.WeekIntakeHistory().Single() is {Pending:2,Bound:0}&&reopened.Inbox().Count==3,
    "确认后首次创建周批次，不继承原模拟投稿授权且旧记录仍可见");
reopened.Stop();
var after=OfflineBackup.Create(database,Path.Combine(root,"after"));
Test(after.Files[0].Tables["week_intake"]==1&&after.Files[0].Tables["week_intake_member"]==2&&
    after.Files[0].Tables["local_inbox"]==3&&reopened.WeekIntakeHistory().Single().Pending==0,
    "新版封存三条本地记录，只有两条新成员，停机后无有效等待");
#else
if(action!="restore")throw new InvalidDataException();
Test(Tables(database)==0&&reopened.Inbox().Count==1&&reopened.Inbox().Single().Gap.Id==a,
    "旧版只打开独立回退分支，无新增表和等待，不访问已升级库");
#endif
Test(reopened.Control().Intent=="stopped"&&!reopened.Jobs().Any()&&!reopened.RenderJobs().Any()&&
    !reopened.Submissions().Any()&&!reopened.Intakes().Any()&&!Directory.EnumerateFiles(folder).Any(),
    "停止且无文件交接、成片、任务或模拟投稿");
