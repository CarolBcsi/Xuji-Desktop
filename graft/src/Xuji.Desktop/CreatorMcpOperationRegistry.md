# src/Xuji.Desktop/CreatorMcpOperationRegistry.cs

- CreatorMcpOperationRegistry · class · L6-L89 — internal sealed class CreatorMcpOperationRegistry
- Start · method · L13-L33 — internal string? Start(string operation,string dedupeKey,Func<Task<object?>> work)
- Read · method · L35-L40 — internal Snapshot Read(string? taskId)
- CompleteAsync · method · L42-L57 — async Task CompleteAsync(Entry entry,string dedupeKey,Func<Task<object?>> work)
- Prune · method · L59-L72 — void Prune(DateTimeOffset now)
- Unknown · method · L74-L75 — static Snapshot Unknown(string taskId)=>new(taskId,"","unknown",DateTimeOffset.MinValue,DateTimeOffset.MinValue,
- Entry · class · L77-L85 — sealed class Entry(Snapshot initial)
- Read · method · L79-L79 — internal Snapshot Read()=>Volatile.Read(ref value);
- Update · method · L80-L84 — internal void Update(Func<Snapshot,Snapshot> update)
- Snapshot · class · L87-L88 — internal sealed record Snapshot(string TaskId,string Operation,string State,DateTimeOffset StartedAt,
