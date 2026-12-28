using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Xuji.Core;

public sealed record AnimeFlowApplicationStatus(string State,DateTimeOffset? LastSuccessAt,int SourceCount,
    int Added,int Changed,int Removed,int Compatible,DateTimeOffset? RetryAfter=null,int? HttpStatus=null){
    public string Message=>State=="synced"?$" 应用内置 {SourceCount} 项，新增 {Added}、变更 {Changed}、移除 {Removed}。":
        $" 应用内置目录{(State=="limited"?"访问受限":State=="timeout"?"超时":"未核实")}"+
        (HttpStatus is {} code?$"（HTTP {code}）":"")+"，保留本机记录。"+
        (RetryAfter is {} retry?$"{retry.ToLocalTime():MM-dd HH:mm} 后可复查。":"");
}
internal sealed record AnimeFlowApplicationItem(string Name,string Version,string Path,string GitId,bool Compatible);
internal sealed record AnimeFlowApplicationCheck(AnimeFlowApplicationStatus Status,AnimeFlowApplicationItem[]? Items);

public static partial class AnimeFlowUpstreamTracker {
    const string AppRoot="https://api.github.com/repos/openAnimeFlow/AnimeFlow/";
    const string ApplicationIndex=AppRoot+"contents/assets/plugins?ref=main",BlobRoot=AppRoot+"git/blobs/";
    static readonly Regex BlobId=new(@"\A[0-9a-f]{40}\z",RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);

    // A separate five-second budget for the app repository. Only inspect
    // literal JSON files from its plugins directory, never follow JSON URLs.
    internal static async Task<AnimeFlowApplicationCheck> CheckApplicationAsync(HttpMessageHandler transport,
        AnimeFlowApplicationItem[] prior,AnimeFlowApplicationStatus? previous,CancellationToken token){
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(TimeSpan.FromSeconds(5));
        var ct=budget.Token;
        using var client=new HttpClient(transport,false);
        try{
            var bytes=await Fetch(client,new Uri(ApplicationIndex),IndexLimit,ct).ConfigureAwait(false);
            using var doc=JsonDocument.Parse(bytes,new JsonDocumentOptions{AllowDuplicateProperties=false,MaxDepth=16});
            var root=doc.RootElement;
            if(root.ValueKind!=JsonValueKind.Array||root.GetArrayLength()>128)throw new InvalidDataException();
            var rows=new List<AnimeFlowApplicationItem>();
            var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var paths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int total=0;
            foreach(var file in root.EnumerateArray()){
                ct.ThrowIfCancellationRequested();
                var path=Field(file,"name");
                if(path.Length==0)throw new InvalidDataException();
                if(!path.EndsWith(".json",StringComparison.OrdinalIgnoreCase))continue;
                var objectId=Field(file,"sha");
                if(!SafeFile(path)||!paths.Add(path)||!BlobId.IsMatch(objectId)||Field(file,"type")!="file"||
                    Field(file,"path")!="assets/plugins/"+path||file.TryGetProperty("target",out _)||
                    !file.TryGetProperty("size",out var s)||!s.TryGetInt32(out int size)||size is <=0 or >RuleLimit||
                    (total+=size)>TotalLimit||rows.Count>=MaxSources)throw new InvalidDataException();
                var row=prior.FirstOrDefault(x=>x.Path==path&&x.GitId==objectId);
                if(row==null){
                    var raw=await Fetch(client,new Uri(BlobRoot+objectId),size,ct).ConfigureAwait(false);
                    if(raw.Length!=size)throw new InvalidDataException();
                    using var plugin=JsonDocument.Parse(raw,new JsonDocumentOptions{AllowDuplicateProperties=false,MaxDepth=24});
                    var name=Field(plugin.RootElement,"name");
                    var version=Field(plugin.RootElement,"version");
                    var api=Field(plugin.RootElement,"api");
                    if(name.Length is 0 or >96||name.Any(char.IsControl)||version.Length is 0 or >32||
                        version.Any(char.IsControl)||!DirectoryApi(api))throw new InvalidDataException();
                    // No update time is published by this repository. Compare
                    // the local adapter, but never activate a remote profile.
                    var rule=new AnimeFlowUpstreamItem(name,version,path,0,api,"");
                    row=new(name,version,path,objectId,AnimeFlowSearchMap.MatchesApplication(rule,raw));
                }
                if(!names.Add(row.Name))throw new InvalidDataException();
                rows.Add(row);
            }
            if(rows.Count==0)throw new InvalidDataException();
            var old=prior.ToDictionary(x=>x.Name,StringComparer.OrdinalIgnoreCase);
            int added=rows.Count(x=>!old.ContainsKey(x.Name));
            int changed=rows.Count(x=>old.TryGetValue(x.Name,out var was)&&
                (x.Version!=was.Version||was.GitId.Length!=0&&(x.GitId!=was.GitId||x.Path!=was.Path)));
            int removed=old.Keys.Count(x=>!names.Contains(x));
            return new(new("synced",DateTimeOffset.UtcNow,rows.Count,added,changed,removed,rows.Count(x=>x.Compatible)),rows.ToArray());
        }catch(Exception e)when(e is IOException or HttpRequestException or InvalidDataException or OperationCanceledException or
            JsonException or InvalidOperationException or ArgumentException or FormatException){
            token.ThrowIfCancellationRequested();
            var http=e as AnimeFlowRequestException;
            var retry=http?.RetryAt;
            if(http?.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized or HttpStatusCode.TooManyRequests){
                var min=DateTimeOffset.UtcNow.AddHours(1);
                if(retry==null||retry<min)retry=min;
            }
            string state=retry>DateTimeOffset.UtcNow?"limited":e is OperationCanceledException?"timeout":"failed";
            return new(new(state,previous?.LastSuccessAt,prior.Length,0,0,0,prior.Count(x=>x.Compatible),retry,(int?)http?.StatusCode),null);
        }
    }
}

public sealed partial class Store {
    Dictionary<string,(string Version,bool Compatible,bool Current)>? ReadAnimeFlowApplicationVersions(){
        if(!MigrationTable("animeflow_application"))return null;
        var result=new Dictionary<string,(string Version,bool Compatible,bool Current)>(StringComparer.Ordinal);
        using var q=Cmd("SELECT id,version,compatible,active FROM animeflow_application");
        using var r=q.ExecuteReader();
        while(r.Read())result[r.GetString(0)]=(r.GetString(1),r.GetBoolean(2),r.GetBoolean(3));
        return result;
    }
    internal AnimeFlowApplicationItem[] AnimeFlowApplicationItems(){
        if(!MigrationTable("animeflow_application"))
            return AnimeFlowProfiles.KnownNames.Select(name=>new AnimeFlowApplicationItem(name,AnimeFlowSearchMap.BundledVersion(name),"","",true)).ToArray();
        using var q=Cmd("SELECT name,version,path,git_id,compatible FROM animeflow_application WHERE active=1");
        using var r=q.ExecuteReader();
        var rows=new List<AnimeFlowApplicationItem>();
        while(r.Read())rows.Add(new(r.GetString(0),r.GetString(1),r.GetString(2),r.GetString(3),r.GetBoolean(4)));
        return rows.ToArray();
    }
    void SaveAnimeFlowApplication(AnimeFlowApplicationItem[] rows){
        bool fresh=!MigrationTable("animeflow_application");
        Exec("""
            CREATE TABLE IF NOT EXISTS animeflow_application(id TEXT PRIMARY KEY,name TEXT NOT NULL,version TEXT NOT NULL,
                path TEXT NOT NULL,git_id TEXT NOT NULL,compatible INTEGER NOT NULL,active INTEGER NOT NULL)
            """);
        if(fresh){
            foreach(var name in AnimeFlowProfiles.KnownNames)
                Exec("INSERT INTO animeflow_application VALUES($0,$1,$2,'','',1,0)",FlowId(name),name,AnimeFlowSearchMap.BundledVersion(name));
        }
        Exec("UPDATE animeflow_application SET active=0 WHERE active=1 AND id NOT IN (SELECT value FROM json_each($0))",
            JsonSerializer.Serialize(rows.Select(x=>FlowId(x.Name))));
        foreach(var x in rows){
            Exec("""
                INSERT INTO animeflow_application VALUES($0,$1,$2,$3,$4,$5,1)
                ON CONFLICT(id) DO UPDATE SET name=excluded.name,version=excluded.version,path=excluded.path,
                    git_id=excluded.git_id,compatible=excluded.compatible,active=1
                WHERE active=0 OR git_id<>excluded.git_id OR path<>excluded.path OR compatible<>excluded.compatible
                """,FlowId(x.Name),x.Name,x.Version,x.Path,x.GitId,x.Compatible?1:0);
        }
    }
}
