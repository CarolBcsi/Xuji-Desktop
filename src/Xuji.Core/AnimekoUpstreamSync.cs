using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Xuji.Core;

public sealed record AnimekoSyncResult(string State,string Message,DateTimeOffset? AttemptedAt=null,
    DateTimeOffset? LastSuccessAt=null,DateTimeOffset? NextCheckAt=null,DateTimeOffset? RetryAfter=null,
    int Total=0,int Ready=0,int Web=0,int Api=0,int Rss=0,int Added=0,int Updated=0,int Retired=0) {
    public bool Ok=>State is "synced" or "cached";
}

// The subscription only describes how to observe the public episode catalogue.
// A new, changed or retired adapter never grants itself access to media.
public static class AnimekoUpstreamSync {
    static readonly SemaphoreSlim Gate=new(1,1);
    public static bool IsRunning=>Gate.CurrentCount==0;
    public static Task<AnimekoSyncResult> RunAsync(CancellationToken ct)=>RunAsync(false,ct);
    internal static Task<AnimekoSyncResult> RunAsync(bool force,CancellationToken ct,HttpMessageHandler? transport=null)=>
        Task.Run(async()=>{
            if(!await Gate.WaitAsync(0,ct).ConfigureAwait(false))return new AnimekoSyncResult("busy","正在核对 Animeko 两份订阅。");
            try{return await Sync(force,ct,transport).ConfigureAwait(false);}
            finally{Gate.Release();}
        },ct);
    static async Task<AnimekoSyncResult> Sync(bool force,CancellationToken ct,HttpMessageHandler? transport){
        var now=DateTimeOffset.UtcNow;
        using var db=new Store(RuntimePaths.Database);
        var control=db.Control();
        var previous=db.AnimekoSyncStatus();
        if(previous.RetryAfter>now||!force&&previous.NextCheckAt>now&&previous.AttemptedAt<=now)
            return previous.Ok?previous with{State="cached",Message="Animeko 订阅仍在 12 小时有效期内。"}:previous;
        if(transport==null&&RuntimePaths.TestDirectory!=null)
            return new("isolated","隔离环境未提供订阅，未请求网络。");
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(22));
        var token=deadline.Token;
        var result=new List<AnimekoRule>();
        var tags=new Dictionary<string,string>();
        DateTimeOffset? retry=null;
        string reason="网络请求失败";
        try{
            using var client=new HttpClient(transport??new SourceNetwork(true)){Timeout=Timeout.InfiniteTimeSpan};
            var prior=db.ReadAnimekoRules();
            foreach(string group in AnimekoRule.Groups){
                var uri=AnimekoRule.Origin(group);
                using var request=new HttpRequestMessage(HttpMethod.Get,uri);
                request.Headers.Accept.ParseAdd("application/json");
                request.Headers.UserAgent.ParseAdd("Xuji/1.0");
                var cached=prior.Values.Where(x=>x.State!="上游已移除"&&(x.Type=="rss")== (group==AnimekoRule.Feeds)).ToArray();
                if(cached.Length>0&&EntityTagHeaderValue.TryParse(db.AnimekoTag(group),out var etag)&&etag.Tag!="*")
                    request.Headers.IfNoneMatch.Add(etag);
                using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,token).ConfigureAwait(false);
                if(response.RequestMessage?.RequestUri is {} actual&&actual!=uri)
                    throw new InvalidDataException("订阅地址变更。");
                if(response.StatusCode==HttpStatusCode.NotModified&&request.Headers.IfNoneMatch.Count==1){
                    result.AddRange(cached);
                    tags[group]=request.Headers.IfNoneMatch.Single().ToString();
                    continue;
                }
                if(response.StatusCode!=HttpStatusCode.OK){
                    reason="HTTP "+(int)response.StatusCode;
                    var wait=response.Headers.RetryAfter;
                    var due=wait?.Date??(wait?.Delta is {} dt&&dt<=DateTimeOffset.MaxValue-now?now+dt:now);
                    if(response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests or HttpStatusCode.Unauthorized||due>now)
                        retry=due>now.AddHours(1)?due:now.AddHours(1);
                    throw new HttpRequestException();
                }
                var h=response.Content.Headers;
                if(h.ContentLength is <=0 or >1048576||h.ContentRange!=null||h.ContentEncoding.Count!=0||
                   !string.Equals(h.ContentType?.MediaType,"application/json",StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("订阅格式异常。");
                await response.Content.LoadIntoBufferAsync(1048576,token).ConfigureAwait(false);
                var bytes=await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false);
                if(h.ContentLength is long len&&len!=bytes.Length)throw new InvalidDataException("订阅数据不完整。");
                result.AddRange(AnimekoRule.Parse(group,bytes));
                tags[group]=response.Headers.ETag?.ToString() is {Length:<=128} tag?tag:"";
            }
            token.ThrowIfCancellationRequested();
            if(result.Select(r=>r.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=result.Count)
                throw new InvalidDataException("Animeko 两份订阅的来源重名。");
            return db.SaveAnimekoSync(control,result.ToArray(),tags,now,ct);
        }catch(OperationCanceledException)when(!ct.IsCancellationRequested){reason="请求超时";}
        catch(HttpRequestException){}
        catch(Exception ex)when(ex is JsonException or IOException or InvalidDataException or ArgumentException or InvalidOperationException or FormatException){
            reason="订阅结构或数据不完整";
        }
        ct.ThrowIfCancellationRequested();
        return db.FailAnimekoSync(control,previous with{State="failed",AttemptedAt=now,NextCheckAt=retry??now.AddHours(1),
            RetryAfter=retry,Message=$"Animeko {reason}，保留上次可用的两份目录。",Added=0,Updated=0,Retired=0});
    }
}

public sealed partial class Store {
    public AnimekoSyncResult AnimekoSyncStatus(){
        if(MigrationTable("animeko_sync")){
            using var cmd=Cmd("SELECT value FROM animeko_sync WHERE key='state'");
            if(cmd.ExecuteScalar() is string {Length:>0 and <8192} s){
                try{if(JsonSerializer.Deserialize<AnimekoSyncResult>(s) is {} status)return status;}
                catch(JsonException){}
            }
        }
        return new("pending","尚未核对 Animeko 默认订阅。");
    }
    internal string AnimekoTag(string group){
        if(!MigrationTable("animeko_sync"))return "";
        using var cmd=Cmd("SELECT value FROM animeko_sync WHERE key=$0",group);
        return cmd.ExecuteScalar() as string??"";
    }
    internal Dictionary<string,AnimekoRule> ReadAnimekoRules(){
        var all=new Dictionary<string,AnimekoRule>(StringComparer.Ordinal);
        if(!MigrationTable("animeko_rule"))return all;
        using var cmd=Cmd("SELECT slug,name,type,version,tier,state,pattern,config FROM animeko_rule");
        using var rows=cmd.ExecuteReader();
        while(rows.Read()){
            var rule=new AnimekoRule(rows.GetString(0),rows.GetString(1),rows.GetString(2),rows.GetInt32(3),
                rows.GetInt32(4),rows.GetString(5),rows.GetString(6),rows.GetString(7));
            all[rule.Id]=rule;
        }
        return all;
    }
    static AnimekoSyncResult ChangedAnimeko()=>new("deferred","运行代次已更新，下一轮再同步 Animeko。");
    AnimekoSyncResult WriteAnimekoResult(AnimekoSyncResult status){
        Exec("CREATE TABLE IF NOT EXISTS animeko_sync(key TEXT PRIMARY KEY,value TEXT NOT NULL)");
        Exec("INSERT OR REPLACE INTO animeko_sync VALUES('state',$0)",JsonSerializer.Serialize(status));
        Event("ANIMEKO_SYNC",status.Message);
        return status;
    }
    internal AnimekoSyncResult FailAnimekoSync((string,long) control,AnimekoSyncResult status)=>Atomic(()=>
        Control()!=control?ChangedAnimeko():WriteAnimekoResult(status));
    internal AnimekoSyncResult SaveAnimekoSync((string Intent,long Generation) control,AnimekoRule[] current,
        Dictionary<string,string> tags,DateTimeOffset now,CancellationToken ct)=>Atomic(()=>{
        ct.ThrowIfCancellationRequested();
        if(Control()!=control||control.Intent!="stopped"&&(control.Intent!="simulation"||Dispatch().Mode!=WorkMode.Prepare))
            return ChangedAnimeko();
        var old=ReadAnimekoRules();
        var existing=SourceProviders().ToDictionary(p=>p.Id);
        var ids=current.Select(r=>r.Id).ToHashSet();
        int added=current.Count(r=>!existing.ContainsKey(r.Id));
        if(existing.Count+added>160||ids.Count!=current.Length||current.Length is 0 or >128)
            throw new InvalidDataException("来源重名或数量超限。");
        Exec("""
            CREATE TABLE IF NOT EXISTS animeko_rule(
                id TEXT PRIMARY KEY,slug TEXT NOT NULL,name TEXT NOT NULL,type TEXT NOT NULL,
                version INTEGER NOT NULL,tier INTEGER NOT NULL,state TEXT NOT NULL,pattern TEXT NOT NULL,config TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS animeko_observation(
                provider TEXT NOT NULL,show TEXT NOT NULL,season INTEGER NOT NULL,subject INTEGER NOT NULL,
                title TEXT NOT NULL,episodes TEXT NOT NULL,observed INTEGER NOT NULL,due INTEGER NOT NULL,
                result TEXT NOT NULL,PRIMARY KEY(provider,show,season,subject));
            """);
        int changed=0,retired=0;
        bool poolActive=SourcePoolActive();
        var removed=old.Values.Where(x=>!ids.Contains(x.Id)&&x.State!="上游已移除")
            .Select(x=>x with{State="上游已移除",Pattern="",Config=""});
        foreach(var rule in current.OrderBy(r=>r.Tier).Concat(removed)){
            ct.ThrowIfCancellationRequested();
            var name=rule.Name+" · Animeko";
            if(!existing.TryGetValue(rule.Id,out var provider)){
                Exec("INSERT INTO source_list SELECT $0,$1,'Animeko',COALESCE(MAX(rank),0)+1,0,'' FROM source_list",rule.Id,name);
            }else if(provider.Family!="Animeko")throw new InvalidDataException("来源标识冲突。");
            else if(provider.Name!=name)Exec("UPDATE source_list SET name=$0 WHERE id=$1",name,rule.Id);
            if(old.GetValueOrDefault(rule.Id)==rule)continue;
            if(!rule.Ready){
                if(poolActive&&provider is {Enabled:true})RememberPoolSuspension(provider);
                Exec("UPDATE source_list SET enabled=0 WHERE id=$0",rule.Id);
            }
            if(rule.State=="上游已移除")retired++;
            else if(provider!=null)changed++;
            Exec("DELETE FROM animeko_observation WHERE provider=$0",rule.Id);
            Exec("INSERT OR REPLACE INTO animeko_rule VALUES($0,$1,$2,$3,$4,$5,$6,$7,$8)",
                rule.Id,rule.Key,rule.Name,rule.Type,rule.Version,rule.Tier,rule.State,rule.Pattern,rule.Config);
        }
        int ready=current.Count(r=>r.Ready);
        var status=WriteAnimekoResult(new("synced",$"Animeko 已核对 {current.Length} 个来源，{ready} 个可查集。新增 {added}，更新 {changed}，移除 {retired}。"+
            UpdateSourcePoolAfterSync(),
            now,now,now.AddHours(12),null,current.Length,ready,current.Count(r=>r.Type=="web-selector"),
            current.Count(r=>r.Type=="json-api"),current.Count(r=>r.Type=="rss"),added,changed,retired));
        foreach(var tag in tags)Exec("INSERT OR REPLACE INTO animeko_sync VALUES($0,$1)",tag.Key,tag.Value);
        ct.ThrowIfCancellationRequested();
        return status;
    });
}
