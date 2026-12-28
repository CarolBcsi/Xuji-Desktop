using System.Text.Json;
using System.Security.Cryptography;

namespace Xuji.Core;

// An independent connection and scheduler, never queued behind season scans,
// transfer or rendering. An unavailable store cannot produce a healthy sample.
public static class ContinuitySampler {
    public static async Task Run(string database,CancellationToken token){
        try{
            using var poll=new Store.WorkerPoll(database);
            while(!token.IsCancellationRequested){
                try{
                    var store=poll.Next(out var state);
                    if(state.Intent=="simulation"&&!token.IsCancellationRequested)
                        store.SampleContinuity(DateTimeOffset.UtcNow,state.Generation);
                }catch(Exception ex)when(ex is Microsoft.Data.Sqlite.SqliteException or IOException or UnauthorizedAccessException or InvalidDataException){
                    // Never insert a synthetic success for missed samples.
                    poll.Reset();
                    System.Diagnostics.Trace.TraceWarning("Continuity unavailable: {0}",ex.GetType().Name);
                }
                await Task.Delay(800,token);
            }
        }catch(OperationCanceledException)when(token.IsCancellationRequested){}
    }
}

public sealed record HandoffEntry(long Id,long At,long Revision,long FromEvent,long ThroughEvent,long FromSample,long ThroughSample,
    string Summary,string Digest);

public sealed partial class Store {
    void InitHandoff(){
        InitContinuity();
        Exec("""
          CREATE TABLE IF NOT EXISTS continuity_handoffs(
            id INTEGER PRIMARY KEY AUTOINCREMENT,at INTEGER NOT NULL,revision INTEGER NOT NULL,
            from_event INTEGER NOT NULL,through_event INTEGER NOT NULL,from_sample INTEGER NOT NULL,through_sample INTEGER NOT NULL,
            summary TEXT NOT NULL,digest TEXT NOT NULL)
          """);
    }

    public IReadOnlyList<HandoffEntry> HandoffHistory(long before=long.MaxValue,int size=100){
        if(size is <1 or >500)throw new ArgumentOutOfRangeException(nameof(size));
        InitHandoff();
        var records=new List<HandoffEntry>();
        using var q=Cmd("SELECT * FROM continuity_handoffs WHERE id<$0 ORDER BY id DESC LIMIT $1",before,size);
        using var r=q.ExecuteReader();
        while(r.Read())records.Add(new(r.GetInt64(0),r.GetInt64(1),r.GetInt64(2),r.GetInt64(3),r.GetInt64(4),r.GetInt64(5),r.GetInt64(6),r.GetString(7),r.GetString(8)));
        return records;
    }

    static string HandoffDigest(ContinuityPage page)=>Convert.ToHexString(SHA256.HashData(
        JsonSerializer.SerializeToUtf8Bytes(new{page.Revision,page.After,page.Events,page.SampleAfter,page.Samples})));

    public ContinuityPage ContinuityHandoff(int size=150){
        if(size is <1 or >500)throw new ArgumentOutOfRangeException(nameof(size));
        InitHandoff();
        return Atomic(()=>{
            long version=ContinuityRevision();
            var prior=HandoffHistory(size:1).SingleOrDefault();
            var after=ContinuityNumber("SELECT cursor FROM continuity_meta");
            bool changed=prior!=null&&(prior.Revision!=version||prior.ThroughEvent!=after);
            var sampleAfter=changed?0:prior?.ThroughSample??0;
            if(changed)after=0;
            var events=HandoffEvents(after,long.MaxValue,size+1);
            var more=events.Count>size;
            if(more)events.RemoveAt(size);
            var through=events.LastOrDefault()?.Id??after;
            var samples=HandoffSamples(sampleAfter,long.MaxValue,size+1);
            if(samples.Count>size){more=true;samples.RemoveAt(size);}
            // Do not acknowledge a sample until every event it covers has been seen.
            if(more&&events.Count>0)samples=samples.TakeWhile(x=>x.Through<=through||x.Revision!=version).ToList();
            var last=samples.LastOrDefault()?.Id??sampleAfter;
            bool gap=changed||through-after!=events.Count||last-sampleAfter!=samples.Count||samples.Any(x=>x.Through>through||x.Revision!=version);
            return new ContinuityPage(after,through,events,more){
                SampleAfter=sampleAfter,SampleThrough=last,Samples=samples,Revision=version,
                PriorId=prior?.Id??0,Gap=gap
            };
        });
    }
    List<EventRow> HandoffEvents(long after,long through,int size){
        var result=new List<EventRow>();
        using var q=Cmd("SELECT id,at,kind,detail FROM events WHERE id>$0 AND id<=$1 ORDER BY id LIMIT $2",after,through,size);
        using var r=q.ExecuteReader();
        while(r.Read())result.Add(new(r.GetInt64(0),r.GetString(1),r.GetString(2),r.GetString(3)));
        return result;
    }
    List<ContinuitySample> HandoffSamples(long after,long through,int size){
        using var q=Cmd("SELECT * FROM continuity_sample WHERE id>$0 AND id<=$1 ORDER BY id LIMIT $2",after,through,size);
        using var r=q.ExecuteReader();
        var result=new List<ContinuitySample>();
        while(r.Read())result.Add(SampleRow(r));
        return result;
    }
    public void ConfirmContinuityPage(ContinuityPage page){
        InitHandoff();
        Atomic(()=>{
            var prior=HandoffHistory(size:1).SingleOrDefault();
            var cursor=ContinuityNumber("SELECT cursor FROM continuity_meta");
            var changed=prior!=null&&(prior.Revision!=page.Revision||prior.ThroughEvent!=cursor);
            if(page.Revision!=ContinuityRevision()||page.PriorId!=(prior?.Id??0)||
                page.After!=(changed?0:cursor)||page.SampleAfter!=(changed?0:prior?.ThroughSample??0)||
                page.Events.Count>500||page.Samples.Count>500||page.Events.Count+page.Samples.Count==0||
                page.Through!=(page.Events.LastOrDefault()?.Id??page.After)||
                page.SampleThrough!=(page.Samples.LastOrDefault()?.Id??page.SampleAfter)||
                !page.Events.SequenceEqual(HandoffEvents(page.After,page.Through,501))||
                !page.Samples.SequenceEqual(HandoffSamples(page.SampleAfter,page.SampleThrough,501))||
                page.Samples.Any(x=>x.Through>page.Through&&x.Revision==page.Revision))
                throw new InvalidOperationException("交接页或原始证据已变化，请重新核对。");
            var now=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var report=SummarizeContinuity(now);
            // Mark the status at confirmation separately from the exact bounded
            // ranges acknowledged. Later arrivals are not advanced by this write.
            var summary=(changed||page.Through-page.After!=page.Events.Count||page.SampleThrough-page.SampleAfter!=page.Samples.Count||
                page.Samples.Any(x=>x.Revision!=page.Revision)?"历史缺口或改写，不拼接。":"")+
                $"确认时全库状态 · 最近样本 #{report.Latest?.Id??0} · {report.Brief}";
            Exec("""
              INSERT INTO continuity_handoffs(at,revision,from_event,through_event,from_sample,through_sample,summary,digest)
              VALUES($0,$1,$2,$3,$4,$5,$6,$7)
              """,now,page.Revision,page.After,page.Through,page.SampleAfter,page.SampleThrough,summary,HandoffDigest(page));
            Exec("UPDATE continuity_meta SET cursor=$0",page.Through);
            return true;
        });
    }
}
