using System.Text.Json;

namespace Xuji.Core;

// A local adapter, a published plugin and permission to use a source are
// independent. Expose each separately and never issue probes while displaying.
public sealed record AnimeFlowAdapter(bool Directory,bool Application,string Origin,string BundledVersion,
    string RetainedVersion,bool Search,bool Episodes,bool AutoReceive,string ApplicationVersion,bool? ApplicationCompatible);

public sealed record AnimeFlowCoverage(int Directory,int Application,int Shared,int Distinct,int Retained,
    int Search,int Episodes,int AutoReceive,int Enabled,int Granted){
    public static AnimeFlowCoverage Read(IEnumerable<SourceProvider> providers){
        var all=providers.Where(p=>p.Family=="AnimeFlow").Select(p=>(Row:p,Source:p.AnimeFlowAdapter!)).ToArray();
        var current=all.Where(x=>x.Source.Directory||x.Source.Application).ToArray();
        return new(current.Count(x=>x.Source.Directory),current.Count(x=>x.Source.Application),
            current.Count(x=>x.Source.Directory&&x.Source.Application),current.Length,
            all.Count(x=>x.Source.Origin=="retained"),current.Count(x=>x.Source.Search),current.Count(x=>x.Source.Episodes),
            current.Count(x=>x.Source.AutoReceive),current.Count(x=>x.Row.Enabled),current.Count(x=>x.Row.Enabled&&x.Row.DownloadAllowed));
    }
    internal string Summary=>$"AnimeFlow 目录 {Directory} 项，应用内置 {Application} 项，去重 {Distinct} 项"+
        (Retained>0?$"，另保留历史来源 {Retained} 项":"")+$"。已适配搜索 {Search}、查集 {Episodes}、自动接收 {AutoReceive}。";
}

public sealed partial record SourceProvider {
    internal string RetainedUpstreamVersion{get;init;}="";
    internal string? AppSourceVersion{get;init;}
    internal bool? AppSourceCompatible{get;init;}
    public AnimeFlowAdapter? AnimeFlowAdapter{
        get{
            if(Family!="AnimeFlow")return null;
            var local=AnimeFlowSearchMap.BundledVersion(Name);
            var appVersion=AppSourceVersion??(AnimeFlowProfiles.KnownNames.Contains(Name,StringComparer.Ordinal)?local:"");
            bool directory=UpstreamVersion.Length>0,app=appVersion.Length>0;
            string origin=directory?app?"shared":"directory":app?"application":RetainedUpstreamVersion.Length>0?"retained":"local";
            bool search=Store.LookupAddress(this,"")!=null;
            bool episodes=search&&Store.SupportsPublicEpisodes(Name);
            return new(directory,app,origin,local,RetainedUpstreamVersion,
                search,episodes,episodes&&Store.WatchSupported(Id),appVersion,AppSourceCompatible);
        }
    }
    string AnimeFlowFormat{
        get{
            var source=AnimeFlowAdapter!;
            string origin=source.Origin switch{
                "shared"=>source.ApplicationVersion==UpstreamVersion?$"目录及应用 v{UpstreamVersion}":$"目录 v{UpstreamVersion} · 应用 v{source.ApplicationVersion}",
                "directory"=>$"目录 v{UpstreamVersion}",
                "application"=>$"应用内置 v{source.ApplicationVersion}",
                "retained"=>$"历史来源 v{source.RetainedVersion}",
                _=>"本地规则"
            };
            if(Profile==null)return origin+" · 待适配/验证";
            if(!source.Search)return origin+" · 本地导入";
            string kind=Profile.IsApi?Profile.Method+" JSON":"XPath";
            return origin+" · "+kind+(SearchMap!=null?$" · 映射 v{ActiveSearchVersion}":
                source.Directory&&source.BundledVersion!=UpstreamVersion||source.Application&&
                (source.BundledVersion!=source.ApplicationVersion||source.ApplicationCompatible==false)?$" · 本机 v{source.BundledVersion}":"");
        }
    }
}

public sealed partial class Store {
    // source_list and animeflow_source_directory are intentionally append-only.
    // Track the exact latest membership separately. Never delete preferences,
    // grants, bindings, rules or candidates when a plugin leaves the directory.
    void SaveAnimeFlowMembership(AnimeFlowUpstreamItem[] items){
        Exec("CREATE TABLE IF NOT EXISTS animeflow_membership(id INTEGER PRIMARY KEY CHECK(id=1),ids TEXT NOT NULL)");
        var ids=items.Select(x=>FlowId(x.Name)).Order(StringComparer.Ordinal).ToArray();
        Exec("""
            INSERT INTO animeflow_membership VALUES(1,$0)
            ON CONFLICT(id) DO UPDATE SET ids=excluded.ids WHERE animeflow_membership.ids<>excluded.ids
            """,JsonSerializer.Serialize(ids));
    }

    Dictionary<string,(string Version,string Api,bool Current)> ReadAnimeFlowDirectory(){
        var result=new Dictionary<string,(string Version,string Api,bool Current)>(StringComparer.Ordinal);
        if(!MigrationTable("animeflow_source_directory"))return result;
        HashSet<string>? active=null;
        if(MigrationTable("animeflow_membership")){
            using var q=Cmd("SELECT ids FROM animeflow_membership WHERE id=1");
            if(q.ExecuteScalar() is string {Length:>0 and <2048} raw)
                active=JsonSerializer.Deserialize<HashSet<string>>(raw);
        }else if(AnimeFlowSyncStatus() is {LastSuccessAt:not null} last){
            // Earlier versions persisted only the hash. A matching bundle is
            // precise evidence without scanning any snapshot files on redraw.
            var bundle=AnimeFlowUpstreamTracker.BundledSnapshot.Value;
            if(last.SnapshotId==bundle.SnapshotId)
                active=bundle.Sources.Select(x=>FlowId(x.Name)).ToHashSet(StringComparer.Ordinal);
        }
        using var directory=Cmd("SELECT id,version,api FROM animeflow_source_directory");
        using var scan=directory.ExecuteReader();
        while(scan.Read()){
            string id=scan.GetString(0);
            result[id]=(scan.GetString(1),scan.GetString(2),active?.Contains(id)??true);
        }
        return result;
    }
}
