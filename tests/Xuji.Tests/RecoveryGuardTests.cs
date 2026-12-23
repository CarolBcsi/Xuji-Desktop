using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Xuji.Core;
public static class RecoveryGuardTests {
    public static void Run(string temp,Action<bool,string> check){
        void Test(bool ok,string msg)=>check(ok,"01-06.01 "+msg);
        var self=WorkerIdentity.Current();
        Test(WorkerIdentity.Find(self.Pid)==self,"按本机进程路径、启动时间与 PID 核对身份");
        var beat=new WorkerBeat(1,self,new string('A',64),1_000_000,0,0,"");
        RecoveryDecision Pick(WorkerIdentity? live,long age=10000,bool busy=false,bool online=true,WorkerBeat? source=null)=>
            RecoveryDecision.Decide(source??beat,1,self.Executable,live,beat.Stamp+age,busy,online);
        Test(Pick(self,500).State=="running","进程与新鲜心跳吻合不重复启动");
        Test(Pick(self with{StartTicks=self.StartTicks+1}).State=="identity","PID 复用不当作原进程");
        Test(Pick(self with{Executable=self.Executable+".other"}).State=="identity","进程路径不符不干预");
        Test(Pick(self with{StartTicks=0,Executable=""}).State=="identity","身份不可读不当作已退出");
        Test(Pick(self).State=="stale","心跳过期而进程仍在不重启");
        Test(Pick(self,busy:true).State=="busy","长传有续租时不重启");
        Test(Pick(null,9999).State=="grace","进程消失后保留十秒宽限期");
        Test(Pick(null,-1).State=="clock","时钟回拨不触发恢复");
        Test(Pick(null,busy:true).State=="busy","已退出仍等待在途工作租约过期");
        Test(Pick(null,online:false).State=="offline"&&Pick(null).State=="schedule","模拟断网和恢复只改变复核资格");
        Test(Pick(null,source:beat with{Generation=9}).State=="identity","旧代次心跳不可复用");
        Test(Pick(null,source:beat with{Attempts=3}).State=="limit","本轮最多三次恢复");
        Test(Pick(null,source:beat with{Due=beat.Stamp+10001}).State=="waiting","退避未到期不得抢跑");
        Test(WorkerLaunch.Parse(["--resume",Path.Combine(temp,"absent.db"),"1",Guid.NewGuid().ToString("N")])==null&&
            WorkerLaunch.Parse(["--resume","bad"])==null,"非法恢复参数不回退到默认工作库");
        using var s=new Store(Path.Combine(temp,"recovery-policy.db"));
        Test(s.SuperviseWorker(self.Executable,true).State=="stopped","持久停止不发起恢复");
        s.StartDrill();
        Test(s.SuperviseWorker(self.Executable,true).State=="unknown","无身份凭据不拉起后台");
        s.Stop();
    }

    public static async Task ProcessRun(string temp,string worker,Action<bool,string> check){
        void Test(bool ok,string msg)=>check(ok,"01-06.01 "+msg);
        var file=Path.Combine(temp,"guard-"+Guid.NewGuid().ToString("N")+".db");
        worker=Path.GetFullPath(worker);
        using var store=new Store(file);
        void Edit(string text){
            using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=file}.ToString());
            db.Open();using var q=db.CreateCommand();q.CommandText=text;q.ExecuteNonQuery();
        }
        RecoveryDecision Tick()=>store.SuperviseWorker(worker,true);
        var info=new ProcessStartInfo(worker){UseShellExecute=false,CreateNoWindow=true};
        info.ArgumentList.Add("--db");info.ArgumentList.Add(file);
        using var child=Process.Start(info)!;
        try{
            await RuntimePaths.Send(file,"drill");
            for(int i=0;i<80&&store.ReadWorkerBeat()==null;i++)await Task.Delay(100);
            var original=store.ReadWorkerBeat()!;
            Test(original!=null&&original.Owner.Pid==child.Id&&Tick().State=="running","独立 Worker 心跳与进程身份一致");
            if(original==null)throw new InvalidOperationException();
            // This handle is the disposable test child, never a PID from the database.
            child.Kill();if(!child.WaitForExit(6000))throw new TimeoutException();
            Edit("UPDATE worker_health SET stamp=stamp-60000");
            var now=DateTimeOffset.UtcNow;
            var token=store.TryAcquireLease("transfer:fixture","isolated",now,TimeSpan.FromMinutes(1))!;
            Test(Tick().State=="busy","实际传输租约阻止恢复");
            store.ReleaseLease(token);
            _=store.Transfers();
            Edit($"INSERT INTO sample_transfer VALUES(123,'传输中',5,100,1,0,{now.ToUnixTimeMilliseconds()})");
            Test(Tick().State=="busy","租约释放后最新传输进展仍保护长传");
            Edit("UPDATE sample_transfer SET updated=updated-120000");
            Test(Tick() is {State:"schedule",DelaySeconds:3}&&Tick().State=="waiting","租约和进展均失效后持久化首次退避");
            foreach(var (n,d) in new[]{(1,10),(2,30)}){
                Edit($"UPDATE worker_health SET attempts={n},due=0");
                Test(Tick().DelaySeconds==d,$"第 {n+1} 次恢复延长到 {d} 秒");
            }
            Edit("UPDATE worker_health SET attempts=3,due=0");
            Test(Tick().State=="limit","达到上限后不创建新进程");
            Edit("UPDATE worker_health SET attempts=0,due=1");
            var canceled=new CancellationToken(true);
            Test(store.SuperviseWorker(worker,true,canceled).State=="stopped","调用方取消阻断迟到的恢复");
            Test(Tick().State=="launch","到期后仅启动指定隔离 Worker");
            for(int i=0;i<80&&store.ReadWorkerBeat()?.Owner.Pid==child.Id;i++)await Task.Delay(100);
            var next=store.ReadWorkerBeat()!;
            Test(next.Owner.Pid!=child.Id&&next.Generation==original.Generation&&next.Attempts==1&&next.Ticket==""&&
                store.Events().Count(x=>x.Kind=="WORKER_RECOVERED")==1&&Tick().State=="running","恢复后消耗一次性凭据、保留运行代次并更新身份");
            Test(store.Jobs().Count==3,"恢复不重复播种已存在的任务");
            await RuntimePaths.Send(file,"shutdown");
            for(int i=0;i<50&&WorkerIdentity.Find(next.Owner.Pid)!=null;i++)await Task.Delay(100);
            Edit("UPDATE worker_health SET stamp=stamp-60000,due=1");
            Test(Tick().State=="stopped"&&WorkerIdentity.Find(next.Owner.Pid)==null,"停止后即使心跳失效且退避到期也不自启");
        }finally{
            store.Stop();
            if(!child.HasExited){child.Kill();child.WaitForExit(5000);}
            if(store.ReadWorkerBeat() is {} last&&last.Owner.Pid!=child.Id&&WorkerIdentity.Find(last.Owner.Pid)==last.Owner){
                try{await RuntimePaths.Send(file,"shutdown");}catch(Exception){}
            }
        }
    }
}
