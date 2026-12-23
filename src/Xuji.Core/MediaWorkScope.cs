namespace Xuji.Core;

// Cancellation follows the current profile. A stop retires only work that
// existed before it; the user can still explicitly inspect a local file later.
public static class MediaWorkScope {
    static readonly object sync=new();
    static readonly Dictionary<string,CancellationTokenSource> epochs=new(StringComparer.OrdinalIgnoreCase);
    static readonly AsyncLocal<Binding?> ambient=new();
    sealed class Binding(string path,CancellationToken token,Binding? parent):IDisposable {
        internal readonly string Path=path;
        internal readonly CancellationToken Token=token;
        public void Dispose(){if(ambient.Value==this)ambient.Value=parent;}
    }
    public static IDisposable Enter(string database){
        var path=Path.GetFullPath(database);
        lock(sync){
            var current=ambient.Value;
            return ambient.Value=new Binding(path,current?.Path==path?current.Token:Epoch(path),current);
        }
    }
    static CancellationToken Epoch(string path){
        if(!epochs.TryGetValue(path,out var value))epochs[path]=value=new CancellationTokenSource();
        return value.Token;
    }
    public static CancellationTokenSource Link(CancellationToken external=default){
        lock(sync){
            var token=ambient.Value?.Token??Epoch(Path.GetFullPath(RuntimePaths.Database));
            return CancellationTokenSource.CreateLinkedTokenSource(external,token);
        }
    }
    public static void Interrupt(string database){
        CancellationTokenSource? previous;
        lock(sync)epochs.Remove(Path.GetFullPath(database),out previous);
        // A registered callback may open a Store; never invoke it under a
        // SQLite transaction, or while holding the dictionary lock.
        try{previous?.Cancel();}
        catch(AggregateException e){System.Diagnostics.Trace.TraceWarning("停止回调失败：{0}",e.InnerExceptions.Count);}
        // Captured tasks can still link to this cancelled token. GC collects
        // the retired epoch when all such continuations have drained.
    }
}

public sealed partial class Store {
    internal void FencePendingSubmissions(){
        if(!MigrationTable("offline_submissions"))return;
        using var update=Cmd("UPDATE offline_submissions SET state='unknown' WHERE state='intent'");
        var count=update.ExecuteNonQuery();
        if(count!=0)Event("STOP_PENDING",$"提交临界区 {count} 条转待核实，恢复时只回查");
    }
    public void Stop(){
        try{
            Atomic(()=>{
                Exec("UPDATE control SET intent='stopped',generation=generation+1 WHERE id=1");
                Exec("UPDATE jobs SET state='paused' WHERE state='ready'");
                FencePendingSubmissions();
                if(MigrationTable("worker_health"))Exec("UPDATE worker_health SET ticket='',due=0 WHERE id=1");
                if(MigrationTable("sample_transfer"))Exec("UPDATE sample_transfer SET state='已中断',speed=0 WHERE state='传输中'");
                Event("STOP","已停止离线演练；旧回调代次失效");
                return true;
            });
        }finally{MediaWorkScope.Interrupt(db.DataSource);}
    }
}
