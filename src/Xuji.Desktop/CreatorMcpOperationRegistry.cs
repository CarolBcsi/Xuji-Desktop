using System.Collections.Concurrent;

namespace Xuji.Desktop;

/// <summary>Tracks confirmation-gated MCP operations without blocking the stdio request loop.</summary>
internal sealed class CreatorMcpOperationRegistry {
    const int MaxEntries=128;
    static readonly TimeSpan Retention=TimeSpan.FromHours(24);
    readonly ConcurrentDictionary<string,Entry> entries=new(StringComparer.Ordinal);
    readonly object gate=new();
    readonly Dictionary<string,string> activeKeys=new(StringComparer.Ordinal);

    internal string? Start(string operation,string dedupeKey,Func<Task<object?>> work){
        ArgumentException.ThrowIfNullOrWhiteSpace(operation);
        ArgumentException.ThrowIfNullOrWhiteSpace(dedupeKey);
        ArgumentNullException.ThrowIfNull(work);
        Entry entry;
        string id;
        lock(gate){
            if(activeKeys.TryGetValue(dedupeKey,out string? activeId)&&entries.TryGetValue(activeId,out var active)&&
                active.Read().State=="running")return activeId;
            activeKeys.Remove(dedupeKey);
            Prune(DateTimeOffset.UtcNow);
            if(entries.Count>=MaxEntries)return null;

            id=Guid.NewGuid().ToString("N");
            entry=new Entry(new Snapshot(id,operation,"running",DateTimeOffset.UtcNow,DateTimeOffset.UtcNow,null,null,true,false));
            if(!entries.TryAdd(id,entry))return null;
            activeKeys[dedupeKey]=id;
        }
        _=Task.Run(()=>CompleteAsync(entry,dedupeKey,work));
        return id;
    }

    internal Snapshot Read(string? taskId){
        if(taskId is null||taskId.Length!=32||!Guid.TryParseExact(taskId,"N",out _))
            return Unknown(taskId??"");
        string canonical=Guid.ParseExact(taskId,"N").ToString("N");
        return entries.TryGetValue(canonical,out var entry)?entry.Read():Unknown(canonical);
    }

    async Task CompleteAsync(Entry entry,string dedupeKey,Func<Task<object?>> work){
        try{
            object? result=await work().ConfigureAwait(false);
            entry.Update(current=>current with{State="completed",UpdatedAt=DateTimeOffset.UtcNow,Result=result});
        }catch(Exception ex){
            // The desktop may have completed an action before its reply was lost.
            // Never turn a transport failure into a safe-to-retry signal.
            entry.Update(current=>current with{State="needs_recheck",UpdatedAt=DateTimeOffset.UtcNow,
                ErrorType=ex.GetType().Name,NeedsRecheck=true});
        }finally{
            lock(gate){
                if(activeKeys.TryGetValue(dedupeKey,out string? activeId)&&activeId==entry.Read().TaskId)
                    activeKeys.Remove(dedupeKey);
            }
        }
    }

    void Prune(DateTimeOffset now){
        DateTimeOffset cutoff=now-Retention;
        foreach(var pair in entries){
            var current=pair.Value.Read();
            if(current.State!="running"&&current.UpdatedAt<cutoff)entries.TryRemove(pair.Key,out _);
        }
        if(entries.Count<MaxEntries)return;
        foreach(var pair in entries.Select(x=>(x.Key,Snapshot:x.Value.Read()))
            .Where(x=>x.Snapshot.State!="running")
            .OrderBy(x=>x.Snapshot.UpdatedAt)){
            entries.TryRemove(pair.Key,out _);
            if(entries.Count<MaxEntries)break;
        }
    }

    static Snapshot Unknown(string taskId)=>new(taskId,"","unknown",DateTimeOffset.MinValue,DateTimeOffset.MinValue,
        null,null,false,true);

    sealed class Entry(Snapshot initial){
        Snapshot value=initial;
        internal Snapshot Read()=>Volatile.Read(ref value);
        internal void Update(Func<Snapshot,Snapshot> update){
            Snapshot current,next;
            do{current=Volatile.Read(ref value);next=update(current);}
            while(!ReferenceEquals(Interlocked.CompareExchange(ref value,next,current),current));
        }
    }

    internal sealed record Snapshot(string TaskId,string Operation,string State,DateTimeOffset StartedAt,
        DateTimeOffset UpdatedAt,object? Result,string? ErrorType,bool Known,bool NeedsRecheck);
}
