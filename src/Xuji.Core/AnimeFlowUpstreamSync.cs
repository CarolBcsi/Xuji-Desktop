using System.Net;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Xuji.Core;

public sealed record AnimeFlowSyncResult(string State,string Message,DateTimeOffset? AttemptedAt=null,
    DateTimeOffset? LastSuccessAt=null,DateTimeOffset? NextCheckAt=null,string SnapshotId="",int SourceCount=0,int Added=0,
    int Compatible=0,int Applied=0,int Preserved=0,int Unsupported=0,DateTimeOffset? RetryAfter=null){
    public bool Ok=>State is "synced" or "cached";
    public AnimeFlowApplicationStatus? Application{get;init;}
}

/// Shared by automatic preparation, the source board and native desktop commands.
/// No Store, UI thread or transaction is held while waiting for upstream I/O.
public static class AnimeFlowUpstreamSync {
    static readonly SemaphoreSlim Gate=new(1,1);
    static string Folder=>Path.Combine(RuntimePaths.Data,"AnimeFlowUpstream");
    public static bool IsRunning=>Gate.CurrentCount==0;
    public static Task<AnimeFlowSyncResult> RunAsync(CancellationToken ct)=>RunAsync(false,ct);
    internal static Task<AnimeFlowSyncResult> RunAsync(bool force,CancellationToken ct,HttpMessageHandler? transport=null)=>
        Task.Run(async()=>{
            if(!await Gate.WaitAsync(0,ct).ConfigureAwait(false))
                return new AnimeFlowSyncResult("busy","AnimeFlow 正在同步，未重复请求。");
            try{return await Sync(force,ct,transport).ConfigureAwait(false);}
            finally{Gate.Release();}
        },ct);

    static async Task<AnimeFlowSyncResult> Sync(bool force,CancellationToken ct,HttpMessageHandler? transport){
        var now=DateTimeOffset.UtcNow;
        string path=RuntimePaths.Database,folder=Folder;
        (string Intent,long Generation) control;
        AnimeFlowSyncResult previous;
        using(var db=new Store(path)){
            control=db.Control();
            previous=db.AnimeFlowSyncStatus();
        }
        // A previous run can publish an immutable cache and then be cancelled
        // before the database transaction. Finish that work on the next run.
        // A failed app lookup gets its own retry slot. Keep a valid dynamic
        // directory and reuse it locally without issuing a second index GET.
        bool retryApp=previous.Ok&&previous.Application is {State:not "synced"} priorApp&&
            (priorApp.RetryAfter??previous.AttemptedAt?.AddHours(1))<=now;
        if(previous.RetryAfter>now||!force&&!retryApp&&previous.NextCheckAt>now&&previous.AttemptedAt<=now&&
            (!previous.Ok||AnimeFlowUpstreamTracker.Published(folder,previous.SnapshotId,previous.LastSuccessAt))){
            return previous.Ok?previous with{State="cached",Message="已核对过 AnimeFlow，沿用 12 小时内的来源目录。"}:previous;
        }
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(35));
        var token=deadline.Token;
        try{
            bool check=force||previous.State=="failed"||AnimeFlowUpstreamTracker.NeedsCheck(folder,now);
            // Automated UI tests never issue a real lookup implicitly.
            if((check||retryApp)&&transport==null&&RuntimePaths.TestDirectory!=null)
                return new AnimeFlowSyncResult("isolated","隔离运行未提供上游数据，未请求网络。");
            using var network=check||retryApp?transport??new SourceNetwork(true):null;
            if(check){
                await AnimeFlowUpstreamTracker.SyncAsync(folder,network!,token,
                    reuseUnchanged:!force,disposeHandler:false).ConfigureAwait(false);
            }
            token.ThrowIfCancellationRequested();
            var maps=new Dictionary<string,AnimeFlowSearchMap?>(StringComparer.Ordinal);
            var items=AnimeFlowUpstreamTracker.ReadVerified(folder,(item,bytes)=>{
                token.ThrowIfCancellationRequested();
                if(AnimeFlowSearchMap.TryMap(item,bytes,out var map))maps[item.Name]=map;
            },out var snapshot,out var checkedAt);
            if(items.Length==0||checkedAt>DateTimeOffset.UtcNow)throw new InvalidDataException("目录快照不可用。");
            AnimeFlowApplicationCheck? app=null;
            if(network!=null&&!(previous.Application?.RetryAfter>DateTimeOffset.UtcNow)&&DateTimeOffset.UtcNow-now<TimeSpan.FromSeconds(28)){
                AnimeFlowApplicationItem[] prior;
                using(var cache=new Store(path))prior=cache.AnimeFlowApplicationItems();
                app=await AnimeFlowUpstreamTracker.CheckApplicationAsync(network,prior,previous.Application,token).ConfigureAwait(false);
            }
            token.ThrowIfCancellationRequested();
            using var db=new Store(path);
            return db.ApplyAnimeFlowSync(control,items,maps,snapshot,checkedAt,token,app,previous.Application);
        }catch(OperationCanceledException)when(ct.IsCancellationRequested){throw;}
        catch(Exception error)when(error is HttpRequestException or IOException or JsonException or InvalidDataException or
            UnauthorizedAccessException or OperationCanceledException or SqliteException or InvalidOperationException or ArgumentException){
            ct.ThrowIfCancellationRequested();
            var current=DateTimeOffset.UtcNow;
            var http=error as AnimeFlowRequestException;
            DateTimeOffset? retry=http?.RetryAt;
            if(http?.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized or HttpStatusCode.TooManyRequests)
                if(retry==null||retry<current.AddHours(1))retry=current.AddHours(1);
            string reason=error switch{
                AnimeFlowRequestException x=>"上游 HTTP "+(int)x.StatusCode!,
                OperationCanceledException=>"上游读取超时",HttpRequestException=>"上游网络不可用",
                SqliteException=>"本机来源资料忙",_=>"目录或规则校验失败"
            };
            var failure=previous with{State="failed",Message=$"AnimeFlow {reason}，保留原有适配和授权。",
                AttemptedAt=current,NextCheckAt=retry>current.AddMinutes(15)?retry:current.AddMinutes(15),RetryAfter=retry,Added=0};
            using var db=new Store(path);
            return db.SaveAnimeFlowFailure(control,failure);
        }
    }
}

public sealed partial class Store {
    public AnimeFlowSyncResult AnimeFlowSyncStatus(){
        if(MigrationTable("animeflow_sync_state")){
            using var q=Cmd("SELECT payload FROM animeflow_sync_state WHERE id=1");
            if(q.ExecuteScalar() is string {Length:>0 and <8192} json){
                try{if(JsonSerializer.Deserialize<AnimeFlowSyncResult>(json) is {} result)return result;}
                catch(JsonException){}
            }
        }
        return new("pending","尚未同步 AnimeFlow。");
    }
    void SaveAnimeFlowStatus(AnimeFlowSyncResult result){
        Exec("CREATE TABLE IF NOT EXISTS animeflow_sync_state(id INTEGER PRIMARY KEY CHECK(id=1),payload TEXT NOT NULL)");
        Exec("INSERT OR REPLACE INTO animeflow_sync_state VALUES(1,$0)",JsonSerializer.Serialize(result));
    }
    static AnimeFlowSyncResult ChangedFlow()=>new("deferred","运行代次已变化，保留当前设置，下一轮重新核对。");
    internal AnimeFlowSyncResult SaveAnimeFlowFailure((string,long) control,AnimeFlowSyncResult result)=>Atomic(()=>{
        if(Control()!=control)return ChangedFlow();
        SaveAnimeFlowStatus(result);
        Event("ANIMEFLOW_SYNC",result.Message);
        return result;
    });
    internal AnimeFlowSyncResult ApplyAnimeFlowSync((string Intent,long Generation) control,AnimeFlowUpstreamItem[] items,
        Dictionary<string,AnimeFlowSearchMap?> maps,string snapshot,DateTimeOffset checkedAt,CancellationToken ct,
        AnimeFlowApplicationCheck? app,AnimeFlowApplicationStatus? previousApplication)=>Atomic(()=>{
        ct.ThrowIfCancellationRequested();
        if(Control()!=control||control.Intent!="stopped"&&(control.Intent!="simulation"||Dispatch().Mode!=WorkMode.Prepare))
            return ChangedFlow();
        // Append new, disabled sources after the existing effective order.
        // No grant, binding or local override is changed here.
        int added=RegisterAnimeFlowDirectory(items,appendOnly:true,application:app?.Items);
        Exec("""
            CREATE TABLE IF NOT EXISTS animeflow_search_map(id TEXT PRIMARY KEY,version TEXT NOT NULL,updated INTEGER NOT NULL,
                list_path TEXT NOT NULL,name_path TEXT NOT NULL,link_path TEXT NOT NULL,bundle TEXT NOT NULL);
            """);
        var current=ReadAnimeFlowSearchMaps()!;
        int preserved=0,changed=0,applied=0;
        foreach(var item in items){
            ct.ThrowIfCancellationRequested();
            if(!maps.TryGetValue(item.Name,out var map))continue;
            string id=FlowId(item.Name);
            using var allowed=Cmd("""
                SELECT 1 FROM source_list WHERE id=$0 AND name=$1 AND family='AnimeFlow' AND profile=''
                AND NOT EXISTS(SELECT 1 FROM animeflow_search_map WHERE id=$0 AND updated>$2)
                """,id,item.Name,item.UpdateTime);
            if(allowed.ExecuteScalar()==null){preserved++;continue;}
            if(map!=null)applied++;
            if(map==current.GetValueOrDefault(id))continue;
            if(map==null)Exec("DELETE FROM animeflow_search_map WHERE id=$0",id);
            else Exec("INSERT OR REPLACE INTO animeflow_search_map VALUES($0,$1,$2,$3,$4,$5,$6)",
                id,map.Version,item.UpdateTime,map.ListPath,map.NamePath,map.LinkPath,AnimeFlowSearchMap.Fingerprint(item.Name)!);
            changed++;
        }
        if(changed>0)Event("SOURCE_RULES",$"AnimeFlow 更新 {changed} 个来源的搜索字段，不更改请求地址、用户设置或下载授权。");
        string pool=UpdateSourcePoolAfterSync();
        string message=$"AnimeFlow 动态目录 {items.Length} 项。两份目录合计新增 {added} 项。动态目录兼容 {maps.Count} 项，采用上游搜索映射 {applied} 项，保留既有配置 {preserved} 项，未适配 {items.Length-maps.Count} 项。"+
            (pool==""?"新增来源默认停用。":pool);
        var application=app?.Status??previousApplication;
        var result=new AnimeFlowSyncResult("synced",message+(application?.Message??""),DateTimeOffset.UtcNow,checkedAt,checkedAt.AddHours(12),
            snapshot,items.Length,added,maps.Count,applied,preserved,items.Length-maps.Count){Application=application};
        SaveAnimeFlowStatus(result);
        if(AnimeFlowSyncStatus().SnapshotId!=snapshot)throw new IOException("来源同步状态回读失败。");
        ct.ThrowIfCancellationRequested();
        return result;
    });
}
