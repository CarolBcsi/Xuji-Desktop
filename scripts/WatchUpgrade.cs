using Xuji.Core;
using System.Diagnostics;

if(args is not [var version,var worker,var key,var action]||Store.InstalledVersion!=version||
   !Guid.TryParseExact(key,"N",out _)||action is not ("prepare" or "upgrade" or "restore"))
    throw new InvalidDataException("隔离版本或流程标识不符");
string root=Path.Combine(Path.GetTempPath(),"xuji-update-"+key);
if(action=="prepare"){
    if(Directory.Exists(root))throw new IOException("不覆盖已有演练");
    Directory.CreateDirectory(root);
    File.WriteAllText(Path.Combine(root,"case.txt"),key);
}
if(File.ReadAllText(Path.Combine(root,"case.txt"))!=key)throw new InvalidDataException();
void Verify(bool success,string name){
    if(!success)throw new InvalidDataException(name);
    Console.WriteLine($"PASS 隔离版本 {version} {action} · {name}");
}
var path=Path.Combine(root,action=="restore"?"rollback.db":"offline.db");
const string show="Canary41";
if(action=="prepare"){
    using var old=new Store(path);
    old.ActivateRelease(version);
    old.UpsertLibraryShow(show,"云海","云海",["水雾"],"");
    old.SetPermission(show,"tracking",true);
    old.SaveBangumiCalendar([new(4001,"Umi","云海",3,2026)]);
    old.BindBangumi(show,4001);
    old.ImportSourcePage("FSDM",show,1,"""[{"title":"云海","link":"https://example.invalid/work/1"}]""");
    old.BindSource(old.SourceCandidates(show,1).Single(),true);
    old.ImportSourceEpisodes(old.SourceCandidates(show,1).Single(),
        """<h1>云海</h1><a href="/vodplay/Canary41-1-1.html">第1集</a>""",false);
    old.PinSource(show,1,"FSDM");old.EnableSource("AniCh",false);
    old.SetTransferOnly(true);
    old.StartOffline(old.Control().Generation,true);
    Verify(old.SourceRoutes(show,1).Length==1&&old.Jobs().Count==3&&old.Control().Intent=="simulation","上一版本生成可核对的追踪映射、独立设置及在途状态夹具");
    File.WriteAllText(Path.Combine(root,"prior-generation"),old.Control().Generation.ToString());
    var pre=OfflineBackup.Create(path,Path.Combine(root,"before"));
    var copy=OfflineBackup.Restore(pre.Directory,Path.Combine(root,"restored"));
    Verify((await BackupCompare.Compare(pre.Directory,copy.Directory,true)).Matched,"升级前备份可还原，业务内容一致且还原分支默认停止");
    File.Copy(Path.Combine(copy.Directory,"offline.db"),Path.Combine(root,"rollback.db"));
    return;
}
if(!File.Exists(path))throw new InvalidDataException("没有隔离测试数据库");
long generation=long.Parse(File.ReadAllText(Path.Combine(root,"prior-generation")));
var psi=new ProcessStartInfo(Path.GetFullPath(worker)){CreateNoWindow=true,UseShellExecute=false};
psi.ArgumentList.Add("--db");psi.ArgumentList.Add(path);
using var child=Process.Start(psi)??throw new IOException();
try{
    await RuntimePaths.Send(path,"status");
    using var db=new Store(path);
    Verify(!child.HasExited&&db.Control()==("stopped",generation+1)&&!db.ActivateRelease(version),
        "独立 Worker 处理版本标记后仍停止，代次准确递增一次");
    Verify(db.BangumiFor(show)==4001&&db.BangumiEntries().Single().Weekday==3&&db.SourceCandidates(show,1).Single().Bound&&
        db.SourceRoutes(show,1).Single() is {Source:"FSDM",Episode:1}&&db.PinnedSource(show,1)=="FSDM"&&
        !db.SourceProviders().Single(x=>x.Id=="AniCh").Enabled,"日历、失效开关、固定来源、分集与绑定保留");
    Verify(db.IsTransferOnly()&&db.Shows().Single() is {Tracking:true,Download:false,Upload:false}&&
        db.Jobs().Count==3&&db.Jobs().All(x=>x.State=="paused"&&x.Stage=="发现")&&db.Submissions().Count==0,
        "设置与三份暂停任务保持不变，未自动提升权限或提交");
    await RuntimePaths.Send(path,"shutdown");
    Verify(child.WaitForExit(6000)&&child.ExitCode==0&&db.Control().Intent=="stopped","停机后独立进程退出");
}finally{
    if(!child.HasExited){
        try{await RuntimePaths.Send(path,"shutdown");}catch(IOException){}catch(OperationCanceledException){}
        if(!child.WaitForExit(5000)){child.Kill();child.WaitForExit(5000);}
    }
}
