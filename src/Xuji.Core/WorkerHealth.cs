using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;

namespace Xuji.Core;

// The supervisor watches only this installation's Worker. An unknown process,
// stale pipe or even an expired heartbeat is never an instruction to kill.
public sealed record WorkerIdentity(int Pid,long StartTicks,string Executable){
    public static WorkerIdentity Current(){
        using var p=Process.GetCurrentProcess();
        return new(p.Id,p.StartTime.ToUniversalTime().Ticks,Environment.ProcessPath??throw new IOException("无法确定后台路径"));
    }
    public static WorkerIdentity? Find(int pid){
        try{
            using var p=Process.GetProcessById(pid);
            if(p.HasExited)return null;
            return new(p.Id,p.StartTime.ToUniversalTime().Ticks,p.MainModule?.FileName??"");
        }catch(ArgumentException){return null;}
        catch(Exception ex)when(ex is InvalidOperationException or Win32Exception or NotSupportedException){
            return new(pid,0,""); // access denied is not proof of death
        }
    }
}

public sealed record WorkerBeat(long Generation,WorkerIdentity Owner,string Fingerprint,long Stamp,int Attempts,long Due,string Ticket);
public sealed record RecoveryDecision(string State,string Message,long DelaySeconds=0){
    public static RecoveryDecision Decide(WorkerBeat beat,long generation,string expected,WorkerIdentity? live,long now,
        bool busy,bool online){
        if(beat.Generation!=generation||beat.Owner.Pid<=0||beat.Owner.StartTicks<=0||beat.Stamp<=0||
           beat.Attempts is <0 or >3||beat.Due<0||beat.Fingerprint.Length!=64||
           !expected.Equals(beat.Owner.Executable,StringComparison.OrdinalIgnoreCase))
            return new("identity","后台身份、安装位置或运行代次不一致，须人工确认");
        if(now<beat.Stamp)return new("clock","时钟回拨，等待核实心跳");
        var fresh=now-beat.Stamp<10_000;
        if(live!=null){
            if(beat.Owner.Pid!=live.Pid||beat.Owner.StartTicks!=live.StartTicks||
               !live.Executable.Equals(expected,StringComparison.OrdinalIgnoreCase))
                return new("identity","进程身份已变化或无法读取，未操作该进程");
            if(fresh)return new("running",$"后台在线 · PID {live.Pid} · 本轮已恢复 {beat.Attempts}/3");
            return busy?new("busy","任务仍有租约或传输进展，不干预"):new("stale","进程仍在，心跳延迟，未重启");
        }
        if(fresh)return new("grace","等待心跳宽限期结束");
        if(busy)return new("busy","等待租约和传输心跳到期");
        if(!online)return new("offline","本机网络未就绪，等待系统报告恢复");
        if(beat.Due>now)return new("waiting","等待恢复复核",(beat.Due-now+999)/1000);
        if(beat.Attempts>=3)return new("limit","本轮恢复达到 3 次上限，请检查日志，全部停止后手动启动");
        if(beat.Due==0)return new("schedule","后台失联，准备复核",3);
        return new("launch","已发起恢复，等待新进程心跳");
    }
}

public sealed record WorkerLaunch(string Database,long? Generation=null,string Ticket=""){
    public static WorkerLaunch? Parse(string[] args){
        if(args.Length==0)return new(RuntimePaths.Database);
        if(args is ["--db",var file])return new(Path.GetFullPath(file));
        if(args is ["--resume",var db,var gen,var ticket]&&long.TryParse(gen,out var g)&&g>=0&&
           Guid.TryParseExact(ticket,"N",out _)&&Path.IsPathFullyQualified(db)&&File.Exists(db))
            return new(Path.GetFullPath(db),g,ticket);
        return null;
    }
    public bool Authorize(Store startup)=>Generation==null||startup.ConsumeWorkerTicket(this);
}

public static class WorkerHealth {
    static readonly Lazy<WorkerIdentity> Owner=new(WorkerIdentity.Current);
    static readonly Lazy<string> Build=new(()=>Fingerprint(Owner.Value.Executable));
    internal static string Fingerprint(string exe){
        var dir=Path.GetDirectoryName(exe)!;
        string[] files=[exe,Path.Combine(dir,"Xuji.Worker.dll"),Path.Combine(dir,"Xuji.Core.dll")];
        using var digest=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach(var path in files){
            MediaEngine.RejectLinks(path);
            using var f=File.OpenRead(path);digest.AppendData(SHA256.HashData(f));
        }
        return Convert.ToHexString(digest.GetHashAndReset());
    }
    public static string FingerprintOf(string exe)=>Fingerprint(exe);
    public static async Task Pulse(string database,CancellationToken token){
        try{
            using var poll=new Store.WorkerPoll(database);
            while(!token.IsCancellationRequested){
                try{
                    if(File.Exists(database+".write-hold"))return;
                    var store=poll.Next(out var state);
                    if(state.Intent=="simulation"&&!token.IsCancellationRequested)
                        store.RecordWorkerBeat(state.Generation,Owner.Value,Build.Value);
                }catch(Exception ex)when(ex is Microsoft.Data.Sqlite.SqliteException or IOException or UnauthorizedAccessException){
                    poll.Reset();
                    Trace.TraceWarning("Worker heartbeat unavailable: {0}",ex.GetType().Name);
                }
                await Task.Delay(2000,token);
            }
        }catch(OperationCanceledException)when(token.IsCancellationRequested){}
    }
}

public sealed partial class Store {
    internal void RecordWorkerBeat(long generation,WorkerIdentity owner,string build)=>Atomic(()=>{
        if(Control()!=("simulation",generation))return false;
        Exec("""
            CREATE TABLE IF NOT EXISTS worker_health(
                id INTEGER PRIMARY KEY CHECK(id=1),generation INTEGER NOT NULL,pid INTEGER NOT NULL,
                started INTEGER NOT NULL,exe TEXT NOT NULL,fingerprint TEXT NOT NULL,stamp INTEGER NOT NULL,
                attempts INTEGER NOT NULL,due INTEGER NOT NULL,ticket TEXT NOT NULL);
            """);
        Exec("""
            INSERT INTO worker_health VALUES(1,$0,$1,$2,$3,$4,$5,0,0,'')
            ON CONFLICT(id) DO UPDATE SET generation=$0,pid=$1,started=$2,exe=$3,fingerprint=$4,stamp=$5,
              attempts=CASE WHEN generation=$0 THEN attempts ELSE 0 END,due=0,ticket=''
            """,generation,owner.Pid,owner.StartTicks,owner.Executable,build,DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        return true;
    });

    public WorkerBeat? ReadWorkerBeat(){
        if(!MigrationTable("worker_health"))return null;
        using var q=Cmd("SELECT generation,pid,started,exe,fingerprint,stamp,attempts,due,ticket FROM worker_health WHERE id=1");
        using var r=q.ExecuteReader();
        return r.Read()?new(r.GetInt64(0),new(r.GetInt32(1),r.GetInt64(2),r.GetString(3)),r.GetString(4),
            r.GetInt64(5),r.GetInt32(6),r.GetInt64(7),r.GetString(8)):null;
    }
    internal void InvalidateWorkerBeat(){
        if(!MigrationTable("worker_health"))return;
        Exec("UPDATE worker_health SET pid=0,started=0,exe='',fingerprint='',stamp=0,attempts=0,due=0,ticket='' WHERE id=1");
    }
    bool WorkerBusy(long generation,long now){
        if(MigrationTable("leases")){
            using var q=Cmd("SELECT 1 FROM leases WHERE generation=$0 AND expires>$1 LIMIT 1",generation,now);
            if(q.ExecuteScalar()!=null)return true;
        }
        if(MigrationTable("sample_transfer")){
            using var q=Cmd("SELECT 1 FROM sample_transfer WHERE state='传输中' AND updated>$0 LIMIT 1",now-60_000);
            if(q.ExecuteScalar()!=null)return true;
        }
        return false;
    }

    internal bool ConsumeWorkerTicket(WorkerLaunch launch){
        var current=WorkerIdentity.Current();
        var build=WorkerHealth.Fingerprint(current.Executable);
        return Atomic(()=>{
            var now=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            if(launch.Generation is not {} g||Control()!=("simulation",g)||ReadWorkerBeat() is not {} beat||
               beat.Generation!=g||beat.Ticket==""||beat.Ticket!=launch.Ticket||beat.Due<=now||beat.Stamp>now||
               !string.Equals(db.DataSource,launch.Database,StringComparison.OrdinalIgnoreCase)||
               !current.Executable.Equals(beat.Owner.Executable,StringComparison.OrdinalIgnoreCase)||
               build!=beat.Fingerprint||WorkerBusy(g,now)||WorkerIdentity.Find(beat.Owner.Pid)!=null)return false;
            Exec("UPDATE worker_health SET ticket='' WHERE id=1");
            Event("WORKER_RECOVERED",$"代次 {g} · 第 {beat.Attempts} 次 · PID {current.Pid}，先回账后领取");
            return true;
        });
    }

    public RecoveryDecision SuperviseWorker(string expected,bool online,CancellationToken stop=default){
        if(File.Exists(db.DataSource+".write-hold"))return new("storage","存储异常，停止恢复");
        var state=Control();
        if(state.Intent!="simulation"||stop.IsCancellationRequested)return new("stopped","已停止，不执行恢复");
        if(ReadWorkerBeat() is not {} beat)return new("unknown","等待后台首次心跳，不自动启动");
        RecoveryDecision Evaluate(long now){
            var live=beat.Owner.Pid>0?WorkerIdentity.Find(beat.Owner.Pid):null;
            return RecoveryDecision.Decide(beat,state.Generation,expected,live,now,
                now-beat.Stamp>=10_000&&WorkerBusy(state.Generation,now),online);
        }
        var result=Evaluate(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        if(result.State is not ("launch" or "schedule"))return result;
        if(!Path.IsPathFullyQualified(expected)||!string.Equals(Path.GetFileName(expected),"Xuji.Worker.exe",StringComparison.OrdinalIgnoreCase)||
           !File.Exists(expected)||WorkerHealth.Fingerprint(expected)!=beat.Fingerprint)
            return new("build","后台安装文件缺失或已变更，禁止自动恢复");
        return Atomic<RecoveryDecision>(()=>{
            if(stop.IsCancellationRequested||File.Exists(db.DataSource+".write-hold")||Control()!=state||ReadWorkerBeat()!=beat)return new("changed","运行状态已变，取消恢复");
            var now=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var next=Evaluate(now);
            if(next.State=="schedule"){
                long seconds=beat.Attempts switch{0=>3,1=>10,_=>30};
                Exec("UPDATE worker_health SET due=$0 WHERE id=1",now+1000*seconds);
                Event("WORKER_RECOVERY_WAIT",$"代次 {state.Generation} · 第 {beat.Attempts+1} 次 · {seconds} 秒后复核");
                return next with{DelaySeconds=seconds};
            }
            if(next.State!="launch"||stop.IsCancellationRequested)return next;
            var token=Guid.NewGuid().ToString("N");
            var attempt=beat.Attempts+1;
            var delay=attempt==1?10_000:30_000;
            Exec("UPDATE worker_health SET attempts=$0,due=$1,ticket=$2 WHERE id=1",attempt,now+delay,token);
            var info=new ProcessStartInfo(expected){UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden};
            info.ArgumentList.Add("--resume");info.ArgumentList.Add(Path.GetFullPath(db.DataSource));
            info.ArgumentList.Add(state.Generation.ToString());info.ArgumentList.Add(token);
            Event("WORKER_RECOVERY_ATTEMPT",$"第 {attempt} 次 · 代次 {state.Generation}");
            try{
                using var child=Process.Start(info);
                if(child!=null)return next;
            }catch(Exception ex)when(ex is Win32Exception or IOException or InvalidOperationException){}
            Exec("UPDATE worker_health SET ticket='' WHERE id=1");
            Event("WORKER_RECOVERY_FAILED",$"第 {attempt} 次 · 无法启动");
            return new("failed","恢复启动失败，请检查安装和事件记录");
        });
    }
}
