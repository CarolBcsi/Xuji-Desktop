using System.Diagnostics;
using Xuji.Core;

public static class WeekLabExitTests {
    public static async Task Run(string worker,Action<bool,string> check){
        void Test(bool ok,string text)=>check(ok,"实训退出 · "+text);
        string root=Path.Combine(Path.GetTempPath(),"xuji-week-lab-"+Guid.NewGuid().ToString("N"));
        string file=Path.Combine(Directory.CreateDirectory(Path.Combine(root,"queue")).FullName,"offline.db");
        static Store Open(string path){
            var store=new Store(path);
            if(Store.InstalledVersion is string version)store.ActivateRelease(version);
            return store;
        }
        async Task Host(string mode,string path,Func<Process,Task> exercise){
            var start=new ProcessStartInfo(Path.GetFullPath(worker)){
                UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden,
                RedirectStandardInput=true
            };
            start.ArgumentList.Add(mode);start.ArgumentList.Add(path);
            using var child=Process.Start(start)??throw new IOException("启动隔离退出测试失败");
            try{await exercise(child);}
            finally{
                if(!child.HasExited){
                    try{child.StandardInput.Close();}catch(IOException){}
                    try{await RuntimePaths.Send(path,"shutdown");}catch(IOException){}catch(OperationCanceledException){}
                    if(!child.WaitForExit(5000)){child.Kill(entireProcessTree:true);child.WaitForExit(5000);}
                }
            }
        }
        // No pre-existing store and no exact queue layout are both refusal cases.
        await Host("--week-lab",file,p=>{
            Test(p.WaitForExit(6000)&&p.ExitCode==0&&!File.Exists(file),"未预建演练库时拒绝启动，不创建空库");
            return Task.CompletedTask;
        });
        string other=Path.Combine(Directory.CreateDirectory(Path.Combine(root,"wrong")).FullName,"offline.db");
        using(var invalid=Open(other)){
            var state=invalid.Control();
            var events=invalid.Events().ToArray();
            await Host("--week-lab",other,p=>{
                Test(p.WaitForExit(6000)&&p.ExitCode==0&&invalid.Control()==state&&invalid.Events().SequenceEqual(events),
                    "临时根内错误子目录即使已有库也不能启动实训后台");
                return Task.CompletedTask;
            });
        }
        using var db=Open(file);
        var initial=db.Control().Generation;
        await Host("--week-lab",file,async p=>{
            await RuntimePaths.Send(file,"status");
            await RuntimePaths.Send(file,"run-queue");
            Test(!p.HasExited&&db.Control()==("simulation",initial+1)&&!db.Jobs().Any(),
                "实训后台只运行空白离线队列，不生成演示任务");
            // No shutdown request: loss of the owner's pipe is the only stop signal.
            p.StandardInput.Close();
            Test(p.WaitForExit(10000)&&p.ExitCode==0&&db.Control()==("stopped",initial+2),
                "关闭父端输入管道后后台自行退出并持久化停机");
        });
        using(var reopened=Open(file))
            Test(reopened.Control()==("stopped",initial+2)&&!reopened.StartOffline(initial+1,false)&&
                reopened.Events().Count(e=>e.Kind=="STOP")==1&&!reopened.Submissions().Any(),
                "重开保持停止，旧代次失效且仅记录一次停机");

        // Use the identical test database so only the launch mode changes.
        await Host("--db",file,async p=>{
            await RuntimePaths.Send(file,"status");
            await RuntimePaths.Send(file,"run-queue");
            p.StandardInput.Close();
            await Task.Delay(750);
            Test(!p.HasExited&&db.Control()==("simulation",initial+3)&&
                (await RuntimePaths.Send(file,"status")).Contains("simulation"),
                "普通后台不会因父端输入关闭停机，仍能接回");
            await RuntimePaths.Send(file,"shutdown");
            Test(p.WaitForExit(10000)&&p.ExitCode==0&&db.Control()==("stopped",initial+4),
                "普通后台收到明确退出后才停机，未遗留测试进程");
        });
    }
}
