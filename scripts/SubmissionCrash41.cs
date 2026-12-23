using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using Microsoft.Data.Sqlite;
using Xuji.Core;

// A test-only adapter backed by an independent SQLite file. Deliberately no
// uniqueness on calls: two sends would produce two valid receipts and fail.
const string account="crash-fixture",version="synthetic-v1";
string[] phases=["ready","sent","uncommitted"];
string[] labels=["意图已落盘未发送","已受理未返回","回执返回但本地事务未提交"];
string phase="";
void Assert(bool ok,string description){
    if(!ok)throw new InvalidDataException(phase+" "+description);
}
void Pass(bool ok,string description){
    Assert(ok,description);
    Console.WriteLine($"PASS 06-35.03 {labels[Array.IndexOf(phases,phase)]} {description}");
}
SqliteConnection Connection(Store db)=>(SqliteConnection)typeof(Store)
    .GetField("db",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(db)!;

if(args is [var mode,var childScenario,var childKey,var stamp]&&mode is "start" or "recover" or "repeat"){
    if(!Guid.TryParseExact(childKey,"N",out _)||!phases.Contains(childScenario))throw new ArgumentException();
    phase=childScenario;
    var dir=Path.Combine(Path.GetTempPath(),"xuji-submit41-"+childKey);
    if(!Directory.Exists(dir)||File.ReadAllText(Path.Combine(dir,"fixture"))!=phase)throw new InvalidDataException();
    var completion=DateTimeOffset.ParseExact(stamp,"O",CultureInfo.InvariantCulture);
    var clock=new FixtureClock();
    using var store=new Store(Path.Combine(dir,"queue.db"));
    var generation=store.Control().Generation;
    var show=store.Shows().Single().Id;
    void Barrier(string attempt){
        if(mode!="start")throw new InvalidOperationException("A restart must never submit");
        File.WriteAllText(Path.Combine(dir,"barrier"),attempt);
        Thread.Sleep(TimeSpan.FromSeconds(45));
        throw new TimeoutException("parent did not interrupt fixture");
    }
    using var adapter=new FixtureAdapter(dir,completion,clock,phase,Barrier);
    if(mode=="start"&&phase=="uncommitted"){
        // Break *inside* SQLite after changing the row but before its transaction
        // commits. Trigger and managed function belong only to this process.
        var sql=Connection(store);
        sql.CreateFunction<string,int>("barrier",attempt=>{Barrier(attempt);return 0;});
        using var trigger=sql.CreateCommand();
        trigger.CommandText="""
            CREATE TEMP TRIGGER accepted_before_commit AFTER UPDATE OF state ON main.offline_submissions
            WHEN NEW.state='accepted' AND NEW.aid>0 AND NEW.bvid<>''
            BEGIN SELECT barrier(NEW.attempt); END;
            """;
        trigger.ExecuteNonQuery();
    }
    clock.Now=completion.AddMinutes(mode=="start"?-2:mode=="recover"?7:9);
    var coordinator=new SubmissionCoordinator(store,adapter,clock);
    var result=await coordinator.Execute(account,show,1,4,version,generation);
    Assert(mode!="start"&&result.Attempt==File.ReadAllText(Path.Combine(dir,"barrier")),"restarted attempt identity");
    Assert(result.State==(phase=="ready"?"unknown":"accepted"),"restarted state");
    return;
}
if(args is not [var expected])throw new ArgumentException();
if(expected=="source"?Store.InstalledVersion!=null:Store.InstalledVersion!=expected)
    throw new InvalidDataException("unexpected build marker");
Console.WriteLine("SOURCE "+expected+" · temporary databases, simulated adapter + clock, actual child process termination");
foreach(var scenario in phases){
    phase=scenario;
    var key=Guid.NewGuid().ToString("N");
    var dir=Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),"xuji-submit41-"+key)).FullName;
    File.WriteAllText(Path.Combine(dir,"fixture"),phase);
    var database=Path.Combine(dir,"queue.db");
    using(var db=new Store(database)){
        string show=db.EnsureMediaFixture();
        db.SetPermission(show,"upload",true);
        db.StartDrill();
        Assert(db.Submissions().Count==0,"fresh DB");
    }
    SqliteConnection.ClearAllPools();
    var shanghai=TimeSpan.FromHours(8);
    var local=DateTimeOffset.UtcNow.ToOffset(shanghai);
    var completion=new DateTimeOffset(local.Date.AddDays(local.Hour==23&&local.Minute>=58?2:1).AddMinutes(1),shanghai);
    var marker=Path.Combine(dir,"barrier");

    async Task Run(string action){
        var info=new ProcessStartInfo(Environment.ProcessPath!){UseShellExecute=false,CreateNoWindow=true};
        foreach(var arg in new[]{action,phase,key,completion.ToString("O",CultureInfo.InvariantCulture)})info.ArgumentList.Add(arg);
        using var child=Process.Start(info)??throw new IOException("child launch failed");
        try{
            if(action=="start"){
                var timer=Stopwatch.StartNew();
                while(!child.HasExited&&timer.Elapsed<TimeSpan.FromSeconds(20)&&
                    (!File.Exists(marker)||new FileInfo(marker).Length!=32))await Task.Delay(20);
                Assert(!child.HasExited&&File.Exists(marker)&&new FileInfo(marker).Length==32,"child failed to reach checkpoint");
                child.Kill();
                Assert(child.WaitForExit(8000)&&child.ExitCode!=0,"abnormal termination expected");
                Console.WriteLine($"CHECKPOINT {phase} · terminated own fixture PID {child.Id}");
            }else Assert(child.WaitForExit(20000)&&child.ExitCode==0,"recovery failed: "+action);
        }finally{
            if(!child.HasExited){child.Kill();child.WaitForExit(8000);}
        }
    }
    await Run("start");
    var attempt=File.ReadAllText(marker);
    int expectedCount=phase=="ready"?0:1;
    using(var db=new Store(database)){
        var row=db.Submissions().Single();
        var events=db.Events();
        var sent=db.SubmissionIntentAt(attempt);
        Assert(sent.HasValue&&ReceiptSummary.ShanghaiDay(sent.Value)!=ReceiptSummary.ShanghaiDay(completion),"completion spans Shanghai midnight");
        Pass(row.Attempt==attempt&&row is {State:"intent",Aid:0,Bvid:"",AcceptedDay:""}&&
            events.Count(x=>x.Kind=="OFFLINE_SUBMISSION_INTENT"&&x.Detail==attempt)==1&&
            !events.Any(x=>x.Kind=="OFFLINE_SUBMISSION_ACCEPTED"),"真实中断后仅见一笔持久意图，未误记受理");
        using var remote=new FixtureAdapter(dir,completion,new FixtureClock(),phase,_=>throw new InvalidOperationException());
        Pass(remote.Count("submit")==expectedCount&&remote.Count("find")==0&&
            events.Count(x=>x.Kind=="SUBMISSION_SEND_BOUNDARY"&&x.Detail==attempt)==1&&
            events.Count(x=>x.Kind=="SUBMISSION_RESPONSE"&&x.Detail==attempt)==(phase=="uncommitted"?1:0),
            "独立替身落账与本机请求、响应边界一致");
        Pass(db.TryAcquireLease("offline-upload:"+account,"competing",completion,TimeSpan.FromMinutes(1))==null,
            "未过期上传租约阻止并行接管");
    }
    await Run("recover");
    await Run("repeat");
    using(var db=new Store(database)){
        using var remote=new FixtureAdapter(dir,completion,new FixtureClock(),phase,_=>throw new InvalidOperationException());
        var row=db.Submissions().Single();
        var events=db.Events();
        var expectedReads=phase=="ready"?2:1;
        Pass(row.Attempt==attempt&&remote.AllMatch(account,attempt)&&remote.Count("submit")==expectedCount&&remote.Count("find")==expectedReads&&
            events.Count(x=>x.Kind=="SUBMISSION_LOOKUP"&&x.Detail==attempt)==expectedReads&&
            events.Count(x=>x.Kind=="OFFLINE_SUBMISSION_INTENT")==1,"模拟时钟越过租约及上海午夜，两次新进程只查原尝试，不重发");
        var summary=db.SummarizeReceipts(completion.AddMinutes(10));
        Console.WriteLine($"AUDIT {phase} clock={completion.AddMinutes(-2):O} fixtureCompletionClock={completion:O} recovery={completion.AddMinutes(7):O} submit={remote.Count("submit")} lookup={remote.Count("find")} accepted={summary.Total.Accepted} published={summary.Total.Published}");
        Pass(summary.Total.Accepted==expectedCount&&summary.Total.Published==0&&
            events.Count(x=>x.Kind=="OFFLINE_SUBMISSION_ACCEPTED")==expectedCount&&
            (phase=="ready"?row is {State:"unknown",Aid:0,Bvid:"",AcceptedDay:""}:
                row is {State:"accepted",Aid:1000001,Bvid:"BV0001000001"}&&row.AcceptedDay==completion.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture)
                    &&summary.Days.Single().Day==row.AcceptedDay),
            phase=="ready"?"无远端凭据保持待核实，完成日与受理均为空":"只按上海完成日计一笔双 ID，不推断公开");
        using var check=Connection(db).CreateCommand();check.CommandText="PRAGMA integrity_check";
        Pass((string?)check.ExecuteScalar()=="ok"&&remote.Valid(),"本机和替身两库完整性通过");
        db.Stop();
    }
}
Console.WriteLine("NOT RUN: real account, network, platform acceptance, changing system time or OS reboot.");

sealed class FixtureClock:TimeProvider {
    public DateTimeOffset? Now;
    public override DateTimeOffset GetUtcNow()=>Now?.ToUniversalTime()??DateTimeOffset.UtcNow;
}
sealed class FixtureAdapter:ISubmissionAdapter,IDisposable {
    readonly SqliteConnection sql;
    readonly DateTimeOffset completed;
    readonly FixtureClock clock;
    readonly string phase;
    readonly Action<string> checkpoint;
    public FixtureAdapter(string dir,DateTimeOffset completed,FixtureClock clock,string phase,Action<string> checkpoint){
        this.completed=completed;this.clock=clock;this.phase=phase;this.checkpoint=checkpoint;
        sql=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=Path.Combine(dir,"adapter.db"),Pooling=false}.ToString());
        sql.Open();
        using var init=sql.CreateCommand();
        init.CommandText="""
            PRAGMA synchronous=FULL;
            CREATE TABLE IF NOT EXISTS calls(action TEXT, account TEXT, attempt TEXT, completed TEXT);
            """;
        init.ExecuteNonQuery();
    }
    object? Query(string text,params string[] values){
        using var c=sql.CreateCommand();
        c.CommandText=text;
        for(int i=0;i<values.Length;i++)c.Parameters.AddWithValue("$"+i,values[i]);
        return c.ExecuteScalar();
    }
    public bool Valid()=>Query("PRAGMA integrity_check") as string=="ok";
    public long Count(string action)=>(long)Query("SELECT count(*) FROM calls WHERE action=$0",action)!;
    public bool AllMatch(string account,string attempt)=>(long)Query("SELECT count(*) FROM calls WHERE account<>$0 OR attempt<>$1",account,attempt)! ==0;
    static OfflineReceipt Receipt(string account,string attempt,DateTimeOffset stamp)=>new(account,attempt,0,1000001,"BV0001000001",stamp);
    public Task<OfflineReceipt> Submit(string account,string attempt,CancellationToken token){
        token.ThrowIfCancellationRequested();
        if(phase=="ready")checkpoint(attempt);
        Query("INSERT INTO calls VALUES('submit',$0,$1,$2)",account,attempt,completed.ToString("O",CultureInfo.InvariantCulture));
        if(phase=="sent")checkpoint(attempt);
        clock.Now=completed.AddSeconds(1);
        return Task.FromResult(Receipt(account,attempt,completed));
    }
    public Task<OfflineReceipt[]> Find(string account,string attempt,CancellationToken token){
        token.ThrowIfCancellationRequested();
        Query("INSERT INTO calls VALUES('find',$0,$1,'')",account,attempt);
        var stamp=Query("SELECT completed FROM calls WHERE action='submit' AND account=$0 AND attempt=$1",account,attempt) as string;
        return Task.FromResult(stamp==null?Array.Empty<OfflineReceipt>():new[]{Receipt(account,attempt,DateTimeOffset.ParseExact(stamp,"O",CultureInfo.InvariantCulture))});
    }
    public void Dispose()=>sql.Dispose();
}

