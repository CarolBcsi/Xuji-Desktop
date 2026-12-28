using System.Text.Json;
using System.Globalization;

namespace Xuji.Core;

public sealed partial class NativeCreator {
    // One small cache per signed-in native client. A detail lookup can reuse
    // only a page which established this exact part in this account snapshot.
    sealed class ProcessingPage(NativeIdentity owner,DateTimeOffset snapshot,DirectoryVideo target,ProcessingReport report){
        internal NativeIdentity Owner=>owner;
        internal DateTimeOffset Snapshot=>snapshot;
        internal DirectoryVideo Target=>target;
        internal ProcessingReport Report=>report;
        internal Dictionary<long,(ProcessingDetail Data,DateTimeOffset At)> Details{get;}=[];
    }
    readonly SemaphoreSlim processingGate=new(1,1);
    readonly List<ProcessingPage> processingPages=[];
    DateTimeOffset processingAfter;
    DateTimeOffset nextProcessingRead;
    internal TimeProvider ProcessingTime{get;init;}=TimeProvider.System;
    internal static readonly TimeSpan ProcessingLifetime=TimeSpan.FromSeconds(25);
    internal static DirectoryVideo ProcessingTarget(CreatorDirectory? data,long aid,DateTimeOffset now){
        if(aid is <=0 or >ProcessingData.MaxId||data==null||data.Captured>now||now-data.Captured>TimeSpan.FromMinutes(40)||
           !NativeRepairPlan.Complete(data)||data.Videos.Where(v=>v.Aid==aid).Take(2).ToArray() is not [var target]||
           string.IsNullOrWhiteSpace(target.Title)||target.Bvid is not {Length:12} bv||
           !bv.StartsWith("BV",StringComparison.Ordinal)||!bv.All(char.IsAsciiLetterOrDigit)||
           data.Videos.Any(v=>v.Bvid==bv&&v.Aid!=aid))
            throw new InvalidDataException("账号目录中没有唯一且有效的稿件身份。");
        return target;
    }

    async Task<JsonElement> ReadProcessingData(string route,CancellationToken ct){
        using var request=new HttpRequestMessage(HttpMethod.Get,Member+route);
        request.Headers.Referrer=new Uri(Member+"/");
        using var response=await site.SendAsync(request,ct).ConfigureAwait(false);
        if(response.RequestMessage?.RequestUri is {} current&&current!=request.RequestUri)
            throw new InvalidDataException("处理进度地址变化，已停止。");
        if((int)response.StatusCode is 403 or 412 or 429||response.Headers.NonValidated.Contains("Retry-After")){
            var after=WatchCatalogBackoff.Measure(response,request.RequestUri!,false).RetryAt;
            var error=PlatformPause();
            if(after!=null)error.Data[processingWait]=after.Value;
            throw error;
        }
        if(response.StatusCode==System.Net.HttpStatusCode.Unauthorized)throw Expired();
        if(response.StatusCode!=System.Net.HttpStatusCode.OK)throw new InvalidDataException("暂时无法读取稿件处理状态。");
        await response.Content.LoadIntoBufferAsync(2*1024*1024,ct).ConfigureAwait(false);
        using var document=JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false),
            new JsonDocumentOptions{AllowDuplicateProperties=false,MaxDepth=48});
        return Data(document.RootElement,route).Clone();
    }

    static readonly object processingWait=new();
    async Task<ProcessingAudit?> ReadProcessingAudit(string query,DirectoryVideo video,long uid,CancellationToken ct){
        try{
            var data=await ReadProcessingData("/x/web/detail/audit?"+query,ct).ConfigureAwait(false);
            return ProcessingData.Audit(data,video,uid);
        }catch(Exception error)when(!ct.IsCancellationRequested&&!RequiresPause(error)&&!NeedsLogin(error)&&
            error is InvalidDataException or IOException or HttpRequestException or JsonException or TimeoutException){
            return null;
        }
    }
    internal async Task<ProcessingReport> InspectProcessingAsync(long aid,int page,long? cid,CancellationToken ct,
        NativeArchiveReadback? verified=null){
        if(page is <1 or >ProcessingData.MaxPage||cid is <=0 or >ProcessingData.MaxId)throw new ArgumentException();
        if(Account is not {Uid:>0} owner)throw Expired();
        var now=ProcessingTime.GetUtcNow();
        var snapshot=ObservedDirectory;
        var target=ProcessingTarget(snapshot,aid,now);
        if(verified!=null&&(!verified.OwnerConfirmed||verified.Uid!=owner.Uid||verified.Aid!=aid||
            verified.Bvid!=target.Bvid||verified.Title!=target.Title||page!=1))
            throw new InvalidDataException("不能复用其他稿件的查询结果。");
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        var token=timeout.Token;
        void Verify(){
            token.ThrowIfCancellationRequested();
            if(!ReferenceEquals(Account,owner)||ObservedDirectory is not {} current||current.Captured!=snapshot!.Captured||
               ProcessingTime.GetUtcNow()-current.Captured>TimeSpan.FromMinutes(40)||
               !ReferenceEquals(current,snapshot)&&ProcessingTarget(current,aid,ProcessingTime.GetUtcNow())!=target)
                throw new InvalidDataException("当前账号或目标稿件已变化。");
        }
        async Task Pace(){
            var delay=nextProcessingRead-ProcessingTime.GetUtcNow();
            if(delay>TimeSpan.Zero)await Task.Delay(delay,token).ConfigureAwait(false);
            Verify();
            nextProcessingRead=ProcessingTime.GetUtcNow().AddMilliseconds(800);
        }
        await processingGate.WaitAsync(token).ConfigureAwait(false);
        try{
            Verify();
            now=ProcessingTime.GetUtcNow();
            if(now<processingAfter)throw PlatformPause();
            processingPages.RemoveAll(x=>!ReferenceEquals(owner,x.Owner)||x.Snapshot!=snapshot!.Captured||
                now<x.Report.ObservedAt||now-x.Report.ObservedAt>=ProcessingLifetime||
                x.Target.Aid==aid&&(x.Target!=target||verified!=null&&
                    (x.Report.ArchiveCid!=verified.Cid||x.Report.ArchiveState!=verified.State)));
            var entry=processingPages.Find(x=>x.Target==target&&x.Report.Page==page);
            bool cached=entry!=null;
            string query="bvid="+Escape(target.Bvid)+"&web_location=0.0";
            if(entry==null){
                await Pace().ConfigureAwait(false);
                var (state,archiveCid)=verified!=null?(verified.State,verified.Cid):
                    ProcessingData.Owner(await ReadProcessingData("/x/vupre/web/archive/view?bvid="+Escape(target.Bvid),token)
                        .ConfigureAwait(false),target,owner.Uid);
                Verify();
                var parts=ReadProcessingData("/x/web/detail/videos?"+query+"&mode=0&ps=20&pn="+
                    page.ToString(CultureInfo.InvariantCulture),token);
                var audit=ReadProcessingAudit(query,target,owner.Uid,token);
                try{await Task.WhenAll(parts,audit).ConfigureAwait(false);}
                catch{
                    var stop=new Task[]{parts,audit}.Where(t=>t.IsFaulted)
                        .SelectMany(t=>t.Exception!.InnerExceptions).Where(e=>RequiresPause(e)||NeedsLogin(e))
                        .OrderByDescending(e=>e.Data[processingWait] as DateTimeOffset?)
                        .ThenByDescending(RequiresPause).FirstOrDefault();
                    if(stop!=null)throw stop;
                    throw;
                }
                Verify();
                var (total,rows)=ProcessingData.Parts(await parts.ConfigureAwait(false),target,owner.Uid,page);
                var report=new ProcessingReport(aid,target.Bvid,state,archiveCid,page,total,rows,
                    await audit.ConfigureAwait(false),ProcessingTime.GetUtcNow());
                if(processingPages.Any(x=>x.Target==target&&(x.Report.Total!=total||
                    x.Report.Parts.Any(part=>rows.Any(row=>row.Cid==part.Cid))))){
                    processingPages.RemoveAll(x=>x.Target==target);
                    throw new InvalidDataException("分 P 快照发生变化，请从第一页重新读取。");
                }
                entry=new(owner,snapshot!.Captured,target,report);
                if(processingPages.Count>=12)processingPages.RemoveAt(0);
                processingPages.Add(entry);
            }
            var result=entry.Report with{Cached=cached};
            if(cid is not long selected)return result;
            if(!result.Parts.Any(p=>p.Cid==selected)){
                if(verified!=null)return result;
                throw new ArgumentException("该 CID 不在本页分 P 中。");
            }
            if(entry.Details.TryGetValue(selected,out var prior))
                return result with{Detail=prior.Data,DetailAt=prior.At,DetailCached=true};
            try{
                if(cached)await Pace().ConfigureAwait(false);
                Verify();
                var data=await ReadProcessingData("/x/web/detail/xcode?"+query+"&cid="+selected.ToString(CultureInfo.InvariantCulture),
                    token).ConfigureAwait(false);
                Verify();
                var detail=ProcessingData.Detail(data,target,owner.Uid,selected);
                var observed=ProcessingTime.GetUtcNow();
                entry.Details[selected]=(detail,observed);
                return result with{Detail=detail,DetailAt=observed};
            }catch(Exception error)when(!token.IsCancellationRequested&&!RequiresPause(error)&&!NeedsLogin(error)&&
                error is InvalidDataException or IOException or HttpRequestException or JsonException or TimeoutException){
                Verify();
                return result with{DetailIssue="本次未核实该分 P 的清晰度进度，保留已核实的列表。"};
            }
        }catch(Exception error)when(RequiresPause(error)){
            var pause=ProcessingTime.GetUtcNow().AddMinutes(30);
            processingAfter=error.Data[processingWait] is DateTimeOffset until&&until>pause?until:pause;
            throw;
        }finally{processingGate.Release();}
    }
}
