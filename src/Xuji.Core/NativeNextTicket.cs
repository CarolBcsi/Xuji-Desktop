using System.Diagnostics;
using System.Text.Json;

namespace Xuji.Core;

public sealed partial class Store {
    internal void CheckTicketUse(long uid){
        var now=DateTimeOffset.UtcNow;
        NativePreuploadGate.Check(this,uid);
        if(UploadQuotaUntil(uid,now) is {} day)throw new UploadQuotaWaitException(uid,day);
        if(SubmissionFrequencyUntil(uid,now) is {} due)throw NativeCreator.LocalFrequencyWait(due);
        if(ManualUploadPaused())throw new InvalidDataException("投稿已暂停，未使用预取地址。");
    }
    // The ticket reader is asynchronous. It must never run a SQLite command
    // on the connection that records the preceding PUT and merge.
    internal Store OpenTicketStore(){
        var path=db.DataSource;
        if(!Path.IsPathFullyQualified(path)||!File.Exists(path))
            throw new InvalidDataException("上传资料库已变化。");
        return new Store(path);
    }
    internal void RecordPartTimings(long collection,int episode,int part,int total,string steps){
        try{Event("NATIVE_PART_TIMING",$"{collection} E{episode} · P{part}/{total} · {steps}");}
        catch(Exception ex)when(ex is Microsoft.Data.Sqlite.SqliteException or InvalidOperationException or IOException){}
    }
}

internal sealed class NativePartTiming {
    long start=Stopwatch.GetTimestamp(),asked,ready,merge;
    bool ahead;
    internal void Requested()=>asked=Stopwatch.GetTimestamp();
    internal void Received(bool prepared){ready=Stopwatch.GetTimestamp();ahead=prepared;}
    internal void Merging()=>merge=Stopwatch.GetTimestamp();
    internal string Summary(){
        var stop=Stopwatch.GetTimestamp();
        long Ms(long first,long last)=>(long)Stopwatch.GetElapsedTime(first,last).TotalMilliseconds;
        return $"本地等待 {(asked==0?0:Ms(start,asked))} ms · {(ahead?"接续预取":"取址")} {Ms(asked==0?start:asked,ready)} ms · 传输 {Ms(ready,merge)} ms · 合并 {Ms(merge,stop)} ms";
    }
}

// Only the next GET is allowed to overlap the final PUT. The file is already
// open and verified. No storage session is created until every preceding
// merge has been independently acknowledged. No ticket is ever serialized.
internal sealed class NativeNextTicket : IAsyncDisposable {
    readonly FileStream file;
    readonly NativeIdentity user;
    readonly long size;
    readonly DateTime modified;
    readonly long started;
    readonly NativePartCadence stamp;
    readonly CancellationTokenSource lifetime;
    readonly Task<JsonElement> response;
    int used;
    internal NativeNextTicket(NativeCreator creator,NativeIdentity identity,FileStream next,Store db,
        Action guard,NativePartCadence future,IProgress<NativeProgress> progress,CancellationToken token){
        file=next;
        user=identity;
        stamp=future;
        size=file.Length;
        modified=File.GetLastWriteTimeUtc(file.SafeFileHandle);
        started=Stopwatch.GetTimestamp();
        lifetime=CancellationTokenSource.CreateLinkedTokenSource(token);
        response=creator.ReadAhead(user,file,db,guard,stamp,progress,lifetime.Token);
    }
    internal async Task<JsonElement?> Take(FileStream stream,NativeIdentity? identity,
        NativePartCadence? cadence,Action verify,CancellationToken token){
        if(Interlocked.Exchange(ref used,1)!=0)throw new InvalidDataException("下一段地址已取用。");
        JsonElement ticket;
        try{ticket=await response.ConfigureAwait(false);}
        catch(NativePreuploadSchedule.NotReady){return null;}
        token.ThrowIfCancellationRequested();
        verify();
        if(!ReferenceEquals(user,identity)||!ReferenceEquals(stream,file)||file.CanWrite||stream.Position!=0||
           size!=stream.Length||modified!=File.GetLastWriteTimeUtc(stream.SafeFileHandle)||
           cadence==null||!cadence.Adopt(stamp))
            throw new InvalidDataException("本次取址的账号、文件或顺序变化，未建立传输。");
        // A stale address can never be handed to storage. A fresh request
        // goes through the complete account and receipt checks once again.
        return Stopwatch.GetElapsedTime(started)>TimeSpan.FromMinutes(2)?null:ticket;
    }
    public async ValueTask DisposeAsync(){
        try{
            if(!response.IsCompleted)await lifetime.CancelAsync().ConfigureAwait(false);
            try{await response.ConfigureAwait(false);}
            catch(Exception ex)when(ex is not OutOfMemoryException){
                // Take propagates the real reply. An abandoned read must not
                // mask the active file's transfer or a pending merge failure.
            }
        }finally{lifetime.Dispose();}
    }
}

public sealed partial class NativeCreator {
    Task<JsonElement> RequestFileTicket(string name,long total,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        var request=new HttpRequestMessage(HttpMethod.Get,
            Member+$"/preupload?r=upos&profile={Escape(UploadProfile)}&ssl=0&name={name}&size={total}&version={UploadClientVersion}&build={UploadClientBuild}");
        request.Headers.Referrer=new Uri(Member+"/");
        request.Headers.TryAddWithoutValidation("Origin",Member);
        request.Headers.Accept.ParseAdd("application/json, text/plain, */*");
        return TransferReply(site,request,NativeTransferFailure.PreuploadNotConfirmed,ct);
    }

    internal async Task<JsonElement> ReadAhead(NativeIdentity identity,FileStream file,Store db,
        Action guard,NativePartCadence stamp,IProgress<NativeProgress> progress,CancellationToken token){
        var clock=(transport.InjectedPeers?FixtureSchedule:null)??NativePreuploadSchedule.Shared;
        using var side=db.OpenTicketStore();
        void Verify(){
            token.ThrowIfCancellationRequested();
            if(!ReferenceEquals(Account,identity)||file.CanWrite||file.Position!=0||file.Length<=0)
                throw new InvalidDataException("下一段文件或账号已变更。");
            guard();
        }
        return await clock.Request(side,identity.Uid,Verify,()=>
            RequestFileTicket(Escape(Path.GetFileName(file.Name)),file.Length,token),
            progress,token,true,stamp,ifReady:true).ConfigureAwait(false);
    }
}
