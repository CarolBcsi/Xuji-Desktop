# scripts/SubmissionCrash41.cs

- FixtureClock · class · L144-L147 — sealed class FixtureClock:TimeProvider
- GetUtcNow · method · L146-L146 — public override DateTimeOffset GetUtcNow()=>Now?.ToUniversalTime()??DateTimeOffset.UtcNow;
- FixtureAdapter · class · L148-L190 — sealed class FixtureAdapter:ISubmissionAdapter,IDisposable
- FixtureAdapter · method · L154-L164 — public FixtureAdapter(string dir,DateTimeOffset completed,FixtureClock clock,string phase,Action<string> checkpoint)
- Query · method · L165-L170 — object? Query(string text,params string[] values)
- Valid · method · L171-L171 — public bool Valid()=>Query("PRAGMA integrity_check") as string=="ok";
- Count · method · L172-L172 — public long Count(string action)=>(long)Query("SELECT count(*) FROM calls WHERE action=$0",action)!;
- AllMatch · method · L173-L173 — public bool AllMatch(string account,string attempt)=>(long)Query("SELECT count(*) FROM calls WHERE account<>$0 OR attempt<>$1",account,attempt)! ==0;
- Receipt · method · L174-L174 — static OfflineReceipt Receipt(string account,string attempt,DateTimeOffset stamp)=>new(account,attempt,0,1000001,"BV0001000001",stamp);
- Submit · method · L175-L182 — public Task<OfflineReceipt> Submit(string account,string attempt,CancellationToken token)
- Find · method · L183-L188 — public Task<OfflineReceipt[]> Find(string account,string attempt,CancellationToken token)
- Dispose · method · L189-L189 — public void Dispose()=>sql.Dispose();
