using System.Net;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Xuji.Core;

public static partial class TrackingCalendar {
    internal static async Task<int?> ReadDeclared(int subject,CancellationToken token,HttpClient? transport=null){
        int? count=null;
        await ReadSubject(transport??Client,subject,[],false,n=>count=n,token).ConfigureAwait(false);
        return count;
    }
}

// Runs only while the integrated watcher owns the public-watch lease. The
// foreground watch and upload queues never await a metadata network request.
public sealed partial class Store {
    internal static Task RunCatalogCompanion(string path,long generation,CancellationToken ct)=>
        Task.WhenAll(RunLane(path,"ANIMEFLOW_CHECK",async()=>{
            await AnimeFlowUpstreamSync.RunAsync(ct).ConfigureAwait(false);
        },TimeSpan.FromHours(1),ct),RunLane(path,"ANIMEKO_CHECK",async()=>{
            await AnimekoUpstreamSync.RunAsync(ct).ConfigureAwait(false);
        },TimeSpan.FromHours(1),ct),RunLane(path,"ANIMEKO_PROGRESS",async()=>{
            using var db=new Store(path);
            await db.RunAnimekoCatalogBatch(generation,ct).ConfigureAwait(false);
        },TimeSpan.FromMinutes(10),ct),RunLane(path,"ANICH_UPDATES",async()=>{
            if(!WatchNetworkState.Available())return;
            using var db=new Store(path);
            await db.ReviewAniChLatest(generation,ct).ConfigureAwait(false);
        },TimeSpan.FromMinutes(30),ct),RunLane(path,"METADATA_CHECK",async()=>{
            if(!WatchNetworkState.Available())return;
            using var db=new Store(path);
            if(db.Control()!=("simulation",generation)||db.Dispatch().Mode!=WorkMode.Prepare)return;
            var list=db.CatalogTargets(DateTimeOffset.UtcNow);
            if(list.Length==0)return;
            using var client=new CatalogClient(Store.PublicCatalogTransport()){Timeout=TimeSpan.FromSeconds(10)};
            bool siteReady=true;
            int observed=0;
            foreach(var entry in list){
                ct.ThrowIfCancellationRequested();
                if(db.Control()!=("simulation",generation)||!WatchNetworkState.Available())break;
                if(entry.NeedTitle)await db.LoadDeclared(entry,generation,ct).ConfigureAwait(false);
                if(!siteReady&&!entry.NeedTitle)continue;
                if(entry.NeedMikan&&siteReady){
                    var outcome=await db.CheckMikan(entry,generation,client,ct).ConfigureAwait(false);
                    if(outcome=="observed")observed++;
                    if(outcome=="pause")siteReady=false;
                }
                await Task.Delay(TimeSpan.FromSeconds(8),ct).ConfigureAwait(false);
            }
            if(observed>0)db.Event("MIKAN_CATALOG",$"按 Bangumi 编号核实 {observed} 部分集目录");
        },TimeSpan.FromMinutes(15),ct));
    static async Task RunLane(string path,string stage,Func<Task> work,TimeSpan interval,CancellationToken ct){
        while(!ct.IsCancellationRequested){
            try{await work().ConfigureAwait(false);}
            catch(OperationCanceledException)when(ct.IsCancellationRequested){return;}
            catch(Exception ex)when(ex is not OutOfMemoryException){
                try{using var db=new Store(path);db.Event(stage,"保留上次目录 · "+ex.GetType().Name);}
                catch(Exception io)when(io is IOException or SqliteException or UnauthorizedAccessException){}
            }
            try{await Task.Delay(interval,ct).ConfigureAwait(false);}
            catch(OperationCanceledException)when(ct.IsCancellationRequested){return;}
        }
    }
    internal async Task LoadDeclared(CatalogTarget target,long generation,CancellationToken token,HttpClient? transport=null){
        if(!target.NeedTitle||!CurrentCatalog(target,generation,false)||!EpisodeMetadataDue(target.Subject))return;
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(TimeSpan.FromSeconds(8));
        try{
            CheckSubjectSearch();
            int? count=await TrackingCalendar.ReadDeclared(target.Subject,budget.Token,transport).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            Atomic(()=>{
                if(!CurrentCatalog(target,generation,false)||!EpisodeMetadataDue(target.Subject))return false;
                RecordEpisodeMetadata(target.Subject,count);
                return true;
            });
        }catch(OperationCanceledException)when(!token.IsCancellationRequested){}
        catch(InvalidOperationException){}
        catch(Exception e)when(e is IOException or HttpRequestException or TimeoutException or JsonException or InvalidDataException){
            if(e.Message.Contains("403")||e.Message.Contains("429")||e.Message.Contains("401")){
                InitOnlineWatch();PauseWatchHost("api.bgm.tv",e);
            }
        }
    }

    internal async Task<string> CheckMikan(CatalogTarget target,long generation,HttpClient client,CancellationToken token){
        if(!target.NeedMikan||!CurrentCatalog(target,generation,true))return "skipped";
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(TimeSpan.FromSeconds(16));
        MikanCatalog.Result? data=null;
        bool pause=false;
        try{
            data=await MikanCatalog.ReadAsync(client,target.Subject,target.Season,target.Show.Site,
                target.Previous,DateTimeOffset.UtcNow,budget.Token).ConfigureAwait(false);
        }catch(OperationCanceledException)when(!token.IsCancellationRequested){pause=true;}
        catch(Exception e)when(e is IOException or HttpRequestException or TimeoutException or InvalidDataException or
            System.Xml.XmlException or System.Text.RegularExpressions.RegexMatchTimeoutException or ArgumentException){
            pause=e is HttpRequestException or TimeoutException or IOException||
                e.Message.Contains("403")||e.Message.Contains("429")||e.Message.Contains("验证")||e.Message.Contains("跳转");
        }
        token.ThrowIfCancellationRequested();
        bool saved=SaveMikanCatalog(target,generation,data,DateTimeOffset.UtcNow);
        if(pause)Event("MIKAN_DEFERRED","站点暂不可用，保留原记录，本轮停止查集");
        return pause?"pause":saved?"observed":"empty";
    }
}
