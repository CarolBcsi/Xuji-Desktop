using System.Text.Json;

namespace Xuji.Core;

// This describes existing settings, not a media receipt. Source is the
// subscription id. Provider, Name and its switches describe the local adapter.
public sealed record AnimekoPeer(string Source,string Provider,string Name,bool Enabled,
    bool DownloadAllowed,bool Held,bool Eligible,string Status);

public sealed partial class Store {
    static string PeerLayout(AnimekoRule r)=>r.Key switch{
        "xifan-dongman-next"=>"xfdmnext",
        "girigiri-ai-dongman"=>"girigiri愛動漫",
        "qisefan"=>"七色动漫",
        "dida-yingshi"=>"嘀嗒影视",
        "2k-dongman"=>"mutefun",
        "lumanman"=>"路慢慢动漫",
        _=>""
    };

    // Only explicit pairs of shipped adapters are trusted. Similar names,
    // subdomains and user-imported mirrors never authorize an association.
    internal static bool AnimekoPair(SourceProvider entry,SourceProvider source){
        if(!entry.IsAnimekoRule||entry.Subscription is not {Ready:true} rule||rule.Id!=entry.Id||
           PeerLayout(rule)!=source.Name||source.Name==""||source.Id!=FlowId(source.Name)||
           source.Family!="AnimeFlow"||source.Profile==null||source.Profile!=AnimeFlowProfiles.OfflineLayout(source.Name)||
           !WatchSupported(source.Id)||!SupportsPublicEpisodes(source.Name)||
           rule.SearchUrl("test") is not {} search||LookupAddress(source,"test") is not {} other||
           !AnimekoRule.Allowed(search,rule.Host)||!AnimekoRule.Allowed(other,rule.Host))return false;
        return rule.Key switch{
            "xifan-dongman-next"=>rule is {Type:"json-api",Version:1}&&search==other,
            "qisefan" or "dida-yingshi"=>rule is {Type:"web-selector",Version:2}&&search==other,
            "girigiri-ai-dongman"=>rule is {Type:"web-selector",Version:2}&&
                search.AbsolutePath=="/api.php/Vod/get_list"&&search.AbsolutePath==other.AbsolutePath,
            "2k-dongman"=>rule is {Type:"web-selector",Version:2}&&
                search.AbsolutePath=="/index.php/ajax/suggest"&&other.AbsolutePath=="/vodsearch/-------------.html",
            "lumanman"=>rule is {Type:"web-selector",Version:2}&&
                search.AbsolutePath=="/index.php/ajax/suggest.html"&&other.AbsolutePath=="/vod/search.html",
            _=>false
        };
    }
    public IReadOnlyDictionary<string,AnimekoPeer> AnimekoPeers()=>PeerDirectory(SourceProviders());
    internal Dictionary<string,AnimekoPeer> PeerDirectory(SourceProvider[] providers,IReadOnlyCollection<string>? heldHosts=null,
        IReadOnlyCollection<FeedPause>? feedPauses=null){
        var result=new Dictionary<string,AnimekoPeer>(StringComparer.Ordinal);
        if(!providers.Any(p=>p.IsAnimekoRule))return result;
        var byId=providers.ToDictionary(x=>x.Id,StringComparer.Ordinal);
        var holds=heldHosts??OnlineWatchHolds();
        var pauses=feedPauses??FeedPauses();
        foreach(var entry in providers.Where(p=>p.IsAnimekoRule)){
            var r=entry.Subscription;
            string name=r==null?"":PeerLayout(r);
            if(r==null||name==""||!byId.TryGetValue(FlowId(name),out var flow)||!AnimekoPair(entry,flow)){
                string reason=!entry.CanLookup?entry.SubscriptionState:name==""?"仅查集 · 暂无对应正片源":"正片源规则待核对";
                result.Add(entry.Id,new(entry.Id,"","",false,false,false,false,reason));
                continue;
            }
            bool Paused(string host)=>WatchHostPaused(holds,host)||pauses.Any(x=>WatchHostPaused([x.Host],host));
            bool held=Paused(r.Host)||Paused(r.DetailHost)||Paused(new Uri(flow.Profile!.BaseUrl).IdnHost)||
                pauses.Any(x=>x.Source==entry.Id||x.Source==flow.Id);
            bool eligible=entry.Enabled&&flow.Enabled&&flow.DownloadAllowed&&!held;
            string status=!entry.Enabled?"订阅未启用":!flow.Enabled?"对应正片源未启用":
                !flow.DownloadAllowed?"对应正片源未授权下载":held?"对应站点已暂停":"可核对同站正片 · 按集核验线路";
            result.Add(entry.Id,new(entry.Id,flow.Id,flow.Name,flow.Enabled,flow.DownloadAllowed,held,eligible,status));
        }
        return result;
    }

    // A different service having any episode in the same series cannot
    // suppress an independent check. Require evidence for this exact binding
    // and at least one line still selected under today's source policy.
    bool PeerAlreadyObserved(AnimekoPeer peer,ShowRow row,int subject,int season,DateTimeOffset now){
        if(!row.Download||!peer.Eligible||Proof(row.Id) is not {} proof||proof.Subject!=subject||
           proof.Title!=row.Site||proof.Season!=season)return false;
        var sites=RecentCatalogs(proof,now).Where(s=>s.CatalogSource==""&&s.Provider==peer.Name&&
            s.ObservedAt>=now.AddHours(-6)).ToArray();
        if(sites.Length==0)return false;
        var matches=SourceCandidates(row.Id,season).Where(h=>h.Source==peer.Provider&&h.Bound&&h.Verdict=="精确").ToArray();
        if(matches is not [var hit])return false;
        var pack=CurrentPack(hit);
        if(PackLine(pack.Revision) is not {} binding||binding.Work!=hit.Link)return false;
        var verified=sites.Where(s=>s.ExactTitle==hit.Title&&s.Shift==binding.Shift&&
            (s.CatalogWork==""||s.CatalogWork==CatalogWorkKey(hit.Link))&&
            (s.Work==0||s.Work.ToString(System.Globalization.CultureInfo.InvariantCulture)==hit.Link)).ToArray();
        if(verified.Length==0)return false;
        var current=proof with{Sites=verified};
        return SourceOptions(row.Id,season).Any(route=>route.Source==peer.Provider&&!route.Attachment&&
            route.Revision==pack.Revision&&!PlaybackLineBlocklist.Listed(route.Source,route.Line)&&
            ProofHasRoute(current,route));
    }
}
