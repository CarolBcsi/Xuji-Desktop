using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Xuji.Core;

// Only the three inert selectors decoded by AnimeFlowProfiles can cross this
// boundary. All transport, headers, endpoints, verification and media policies
// still come from the reviewed application resources.
internal sealed record AnimeFlowSearchMap(string Version,string ListPath,string NamePath,string LinkPath){
    sealed record Layout(string File,string Api,string Fingerprint,AnimeProfile Original,long Timestamp,string Version);
    static readonly Lazy<Dictionary<string,Layout>> Layouts=new(Load);
    static Dictionary<string,Layout> Load(){
        var assembly=typeof(AnimeFlowProfiles).Assembly;
        var bundled=AnimeFlowUpstreamTracker.BundledSources().ToDictionary(x=>x.Name,StringComparer.Ordinal);
        var layouts=new Dictionary<string,Layout>(StringComparer.Ordinal);
        foreach(var resource in assembly.GetManifestResourceNames().Where(x=>x.StartsWith("Xuji.Flow.",StringComparison.Ordinal)&&x.EndsWith(".json",StringComparison.Ordinal))){
            using var input=assembly.GetManifestResourceStream(resource)!;
            using var reader=new StreamReader(input);
            string json=reader.ReadToEnd();
            using var doc=JsonDocument.Parse(json);
            var profile=AnimeFlowProfiles.Parse(json).Single();
            string api=doc.RootElement.GetProperty("api").ToString();
            layouts[profile.Name]=new(resource["Xuji.Flow.".Length..],api,Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json))),
                profile,bundled.GetValueOrDefault(profile.Name)?.UpdateTime??0,doc.RootElement.GetProperty("version").ToString());
        }
        return layouts;
    }
    internal static string? Fingerprint(string name)=>Layouts.Value.GetValueOrDefault(name)?.Fingerprint;
    internal static string BundledVersion(string name)=>Layouts.Value.GetValueOrDefault(name)?.Version??"";
    internal static bool MatchesApplication(AnimeFlowUpstreamItem item,byte[] bytes)=>
        Layouts.Value.TryGetValue(item.Name,out var layout)&&
        TryMap(item with{UpdateTime=layout.Timestamp},bytes,out var change)&&change==null;

    internal static bool TryMap(AnimeFlowUpstreamItem item,byte[] bytes,out AnimeFlowSearchMap? map){
        map=null;
        if(!Layouts.Value.TryGetValue(item.Name,out var layout)||layout.File!=item.Path||layout.Api!=item.Api||
           item.UpdateTime<layout.Timestamp||AnimeFlowProfiles.OfflineLayout(item.Name) is not {} approved)return false;
        try{
            var json=new UTF8Encoding(false,true).GetString(bytes);
            using var doc=JsonDocument.Parse(json,new JsonDocumentOptions{AllowDuplicateProperties=false,MaxDepth=24});
            var root=doc.RootElement;
            if(root.ValueKind!=JsonValueKind.Object||!root.TryGetProperty("api",out var api)||api.ToString()!=item.Api||
               !root.TryGetProperty("version",out var version)||version.ToString()!=item.Version)return false;
            var candidate=AnimeFlowProfiles.Parse(json).Single();
            var original=layout.Original;
            // Reject any change outside the three fields. This includes a new
            // subdomain, HTTP method, request body, headers or challenge policy.
            if((candidate with{ListPath=original.ListPath,NamePath=original.NamePath,LinkPath=original.LinkPath})!=original)return false;
            if(candidate==original)return true;
            // Preserve local compatibility fixes, e.g. the wider bundled
            // selector for older 7sefun pages. Do not accept a stale MX origin.
            if(candidate.BaseUrl!=approved.BaseUrl||candidate.Search!=approved.Search)return false;
            map=new(item.Version,candidate.ListPath==original.ListPath?approved.ListPath:candidate.ListPath,
                candidate.NamePath==original.NamePath?approved.NamePath:candidate.NamePath,
                candidate.LinkPath==original.LinkPath?approved.LinkPath:candidate.LinkPath);
            return true;
        }catch(Exception error)when(error is InvalidDataException or ArgumentException or JsonException or InvalidOperationException or FormatException){
            return false;
        }
    }
}

public sealed partial class Store {
    Dictionary<string,AnimeFlowSearchMap>? ReadAnimeFlowSearchMaps(){
        if(!MigrationTable("animeflow_search_map"))return null;
        using var query=Cmd("""
            SELECT m.id,m.version,m.list_path,m.name_path,m.link_path,s.name,m.bundle FROM animeflow_search_map m
            JOIN source_list s ON s.id=m.id AND s.family='AnimeFlow' AND s.profile=''
            """);
        using var rows=query.ExecuteReader();
        var result=new Dictionary<string,AnimeFlowSearchMap>(StringComparer.Ordinal);
        while(rows.Read())if(AnimeFlowSearchMap.Fingerprint(rows.GetString(5))==rows.GetString(6))
            result[rows.GetString(0)]=new(rows.GetString(1),rows.GetString(2),rows.GetString(3),rows.GetString(4));
        return result;
    }

    static AnimeSearchHit[] ReadAnimeFlowResults(SourceProvider provider,string content){
        var profile=provider.Profile??throw new InvalidOperationException("请先导入这一源的搜索规则");
        if(provider.SearchMap is {} change&&profile==AnimeFlowProfiles.OfflineLayout(provider.Name)&&provider.Id==FlowId(provider.Name)){
            // Both parsers revalidate the constrained selector language on use.
            var mapped=profile with{ListPath=change.ListPath,NamePath=change.NamePath,LinkPath=change.LinkPath};
            var rows=AnimeFlowProfiles.ReadResults(mapped,content);
            // During a mixed rollout an old page can still be served. Parse
            // that same non-API response locally. Never retry on exceptions.
            if(rows.Length>0||profile.IsApi)return rows;
        }
        return AnimeFlowProfiles.ReadResults(profile,content);
    }
}
