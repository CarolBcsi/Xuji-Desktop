using System.Text.Json;
using System.Text.RegularExpressions;

namespace Xuji.Core;

public sealed partial class Store {
    // Kept only for one public catalogue call. Never serialize response bodies,
    // player links, request headers or remote configuration to the database.
    internal sealed class PeerEvidence(SourceProvider flow,(string Intent,long Generation) control,long epoch){
        internal readonly SourceProvider Flow=flow;
        internal readonly (string Intent,long Generation) Control=control;
        internal readonly long Epoch=epoch;
        internal AnimeSearchHit? Hit;
        internal Uri? Search,Detail;
        internal string SearchBody="",DetailBody="";
        internal EpisodeLine[] Lines=[];
        internal readonly Dictionary<(string,int),Uri?> Pages=[];
        internal void Note(string line,int number,Uri page){
            var key=(line,number);
            if(Pages.Count>=4096&&!Pages.ContainsKey(key))return;
            if(!Pages.TryAdd(key,page)&&Pages[key]!=page)Pages[key]=null;
        }
        internal void Set(AnimeSearchHit hit,Uri search,Uri detail,string searchBody,string detailBody,EpisodeLine[] lines){
            Hit=hit;Search=search;Detail=detail;SearchBody=searchBody;DetailBody=detailBody;Lines=lines;
        }
    }

    PeerEvidence? StartPeerCheck(ShowRow row,int subject,int season,SourceProvider entry){
        var control=Control();
        if(!row.Download||control.Intent!="simulation"||Dispatch().Mode!=WorkMode.Prepare||
           entry.Subscription is not {} rule||PeerLayout(rule)==""||!WatchAllowed(row,subject,season)||
           PinnedSource(row.Id,season)!=""||WatchSeason(row,BangumiEntries().Single(e=>e.Id==subject))!=season)return null;
        var providers=SourceProviders();
        if(PeerDirectory(providers).GetValueOrDefault(entry.Id) is not {Eligible:true} peer||
           providers.Single(p=>p.Id==entry.Id)!=entry)return null;
        // A prior selection, including a manual unbind, belongs to the normal
        // watcher. Never replace it or issue another search while it refreshes.
        using var prior=Cmd("SELECT 1 FROM source_page WHERE provider=$0 AND show=$1 AND season=$2",peer.Provider,row.Id,season);
        if(prior.ExecuteScalar()!=null)return null;
        return new(providers.Single(p=>p.Id==peer.Provider),control,SourcePolicyEpoch());
    }

    internal static string? PeerWork(AnimekoRule rule,Uri page){
        if(!AnimekoRule.Allowed(page,rule.DetailHost)||page.Query!=""||page.OriginalString.Contains('%')||
           page.OriginalString.Contains('\\')||page.OriginalString.Contains("..",StringComparison.Ordinal))return null;
        const string num=@"([1-9][0-9]{0,17})";
        var form=rule.Key switch{
            "xifan-dongman-next"=>"/anime/"+num,
            "girigiri-ai-dongman"=>"/GV"+num+"/",
            "qisefan" or "2k-dongman" or "dida-yingshi"=>"/voddetail/"+num+@"\.html",
            "lumanman"=>"/index.php/vod/detail/id/"+num+@"\.html",
            _=>""
        };
        if(form==""||Regex.Match(page.AbsolutePath,@"\A"+form+@"\z",RegexOptions.NonBacktracking) is not {Success:true} match)
            return null;
        return rule.Key is "xifan-dongman-next" or "girigiri-ai-dongman"?match.Groups[1].Value:page.AbsoluteUri;
    }

    static bool SameGiriSearch(AnimekoRule rule,Uri search,Uri native,string word){
        if(rule.Key!="girigiri-ai-dongman"||rule.Version!=2)return false;
        string[] expected=["limit=24","offset=0","vod_name="+Uri.EscapeDataString(word)];
        bool Catalogue(Uri uri)=>AnimekoRule.Allowed(uri,rule.Host)&&uri.AbsolutePath=="/api.php/Vod/get_list"&&
            uri.Query.Length>1&&uri.Query[1..].Split('&').Order(StringComparer.Ordinal).SequenceEqual(expected);
        return Catalogue(search)&&Catalogue(native);
    }

    // Giri uses a language code in the API and the corresponding label in
    // the page tabs. Require both catalogues to reference the same physical
    // slots (including skipped extras). Never follow a page or a media URL.
    static bool GiriPeerMatches(PeerEvidence evidence,AnimekoRule rule,SourceCandidate hit,string body,string line,int number){
        if(rule.Version!=2||hit.Verdict!="精确"||hit.Source!=evidence.Flow.Id||
           evidence.Detail is not {} detail||PeerWork(rule,detail)!=hit.Link||evidence.Hit?.Title!=hit.Title||
           body.Length is 0 or >4194304||line is not ("cht" or "chs"))return false;
        static string Code(string label)=>label switch{
            "繁中" or "cht" or "CHT"=>"cht","简中" or "簡中" or "chs" or "CHS"=>"chs",_=>""
        };
        if(evidence.Lines.Where(l=>Code(l.Name)==line).ToArray() is not [var web]||!web.Episodes.Contains(number)||
           PlaybackLineBlocklist.Listed(hit.Source,line)||PlaybackLineBlocklist.Listed(hit.Source,web.Name)||
           PlaybackLineBlocklist.Listed(rule.Id,line)||PlaybackLineBlocklist.Listed(rule.Id,web.Name))return false;
        using var doc=JsonDocument.Parse(body.TrimStart('\uFEFF'),new JsonDocumentOptions{AllowDuplicateProperties=false,MaxDepth=28});
        if(!AnimeFlowProfiles.SameGiriWork(doc.RootElement,hit))return false;
        var info=doc.RootElement.GetProperty("info");
        if(!info.TryGetProperty("vod_play_from",out var from)||from.ValueKind!=JsonValueKind.String||
           !info.TryGetProperty("vod_play_url",out var urls)||urls.ValueKind!=JsonValueKind.String)return false;
        var names=from.GetString()!.Split("$$$",129);
        var lists=urls.GetString()!.Split("$$$",129);
        int index=Array.IndexOf(names,line);
        if(names.Length>128||names.Length!=lists.Length||index<0||names.Count(name=>Code(name)==line)!=1)return false;
        var entries=lists[index].Split('#',100001);
        if(entries.Length>100000)return false;
        var seen=new HashSet<int>();
        for(int i=0;i<entries.Length;i++){
            int separator=entries[i].IndexOf('$');
            if(separator<=0||separator==entries[i].Length-1)return false;
            int n=AnimeFlowProfiles.GiriNumber(entries[i].AsSpan(0,separator));
            if(n==0)continue;
            if(!seen.Add(n)||evidence.Pages.GetValueOrDefault((web.Name,n)) is not {} page||
               !AnimekoRule.Allowed(page,rule.DetailHost)||PlaybackLineBlocklist.Listed(page)||
               page.OriginalString!=$"https://bg.girigirilove.com/playGV{hit.Link}-{index+1}-{i+1}/")return false;
        }
        return seen.SetEquals(web.Episodes);
    }

    internal static bool PeerPageMatches(PeerEvidence evidence,AnimekoRule rule,SourceCandidate hit,
        Dictionary<(int Line,int Episode),int> slots,string body,string line,int number){
        if(rule.Key=="xifan-dongman-next")return evidence.Lines.Any(l=>l.Name=="正片"&&l.Episodes.Contains(number));
        if(rule.Key=="girigiri-ai-dongman")return GiriPeerMatches(evidence,rule,hit,body,line,number);
        if(rule.Key=="qisefan"){
            if(!line.StartsWith("七色线路 ",StringComparison.Ordinal)||!int.TryParse(line["七色线路 ".Length..],out int id)||
               !slots.TryGetValue((id,number),out var slot))return false;
            var work=PublicDetail(hit).Work;
            return evidence.Lines.Count(l=>l.Episodes.Contains(number)&&evidence.Pages.GetValueOrDefault((l.Name,number))
                ?.AbsolutePath==$"/vodplay/{work}-{id}-{slot}.html")==1;
        }
        if(!evidence.Lines.Any(l=>l.Name==line&&l.Episodes.Contains(number))||
           evidence.Pages.GetValueOrDefault((line,number)) is not {} page)return false;
        var route=new SourceRoute(hit.Show,hit.Season,number,hit.Source,hit.Provider,hit.Title,"",0,false){Line=line,Original=number};
        // ResolveFlowPage validates a bound snapshot. Preview the exact candidate
        // in memory only. The real binding is written after the final guard.
        return hit.Verdict=="精确"&&ResolveFlowPage(hit with{Bound=true},body,route)==page;
    }

    // A catalogue observation may help the normal workflow bind an existing
    // authorized adapter. Only that adapter can create the actual media route.
    async Task<string> ConfirmPeer(PeerEvidence evidence,SourceProvider entry,ShowRow row,int subject,int season,
        string word,int[] numbers,Action guard,HttpClient client,CancellationToken token){
        const string unverified=" · 对应正片源待核实";
        var rule=entry.Subscription!;
        var flow=evidence.Flow;
        if(evidence.Hit is not {} observed||evidence.Detail==null||evidence.Search==null||
           !Uri.TryCreate(observed.Link,UriKind.Absolute,out var detail)||PeerWork(rule,detail) is not {} key||
           LookupAddress(flow,word) is not {} query)return unverified;
        bool Current(){
            token.ThrowIfCancellationRequested();guard();
            if(Control()!=evidence.Control||SourcePolicyEpoch()!=evidence.Epoch||ShelfShow(row.Id,season)!=row)return false;
            return StartPeerCheck(row,subject,season,entry)?.Flow==flow;
        }
        static bool Challenge(string body)=>Regex.IsMatch(body,
            @"验证码|人机验证|搜索验证|正在验证浏览器|系统安全验证|訪問受限|访问受限|cf-chl-|captcha-delivery|_guard/html\.js|slider_html|<title>\s*(Just a moment|Access Denied)",
            RegexOptions.IgnoreCase|RegexOptions.NonBacktracking,TimeSpan.FromMilliseconds(200));
        try{
            if(!Current()||Challenge(evidence.SearchBody)||Challenge(evidence.DetailBody))return unverified;
            // Different suggest endpoints never substitute for a native search.
            string body=query==evidence.Search||SameGiriSearch(rule,evidence.Search,query,word)?evidence.SearchBody:
                await ReadSearchAsync(client,flow.Profile!,word,token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();guard();
            if(Challenge(body)||AnimeFlowProfiles.CaptchaDetected(flow.Profile!,body))return unverified;
            var (names,year)=CandidateNames(row.Id,season);
            var hits=ReadSourceHits(flow,body);
            var exact=Array.IndexOf(SourceMatching.ClassifyAll(hits.Select(x=>x.Title).ToArray(),names,season,year),"精确");
            if(exact<0||hits[exact].Link!=key||hits[exact].Title!=observed.Title||
               hits.Any(x=>x.Link==key&&x.Title!=observed.Title))return unverified;
            var hit=new SourceCandidate(row.Id,season,flow.Id,flow.Name,observed.Title,key,"精确",false);
            var native=PublicDetail(hit);
            if(!Current())return unverified;
            var content=rule.Key=="xifan-dongman-next"||native.Url==evidence.Detail?evidence.DetailBody:
                await ReadDetailAsync(client,hit,flow.Profile,token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();guard();
            if(Challenge(content))return unverified;
            var slots=new Dictionary<(int Line,int Episode),int>();
            var pack=PlaybackLineBlocklist.Filter(ParsePublicDetail(hit,content,slots));
            if(pack.Source!=flow.Id||pack.Work!=key||pack.Title!=hit.Title||pack.Season!=season)return unverified;
            var edition=CurrentEdition(row.Id,season);
            string anchor=ChooseWatchLine(hit,pack,edition).Name;
            int shift=SourceMatching.Cour(hit.Title)>=2?
                CalendarShift(hit.Title,pack.Lines.SelectMany(l=>l.Episodes),PriorSchedule(row.Id,subject,season)):0;
            var lines=SelectOnlineEpisodes(hit with{Bound=true},pack,anchor,shift,"",edition).Lines;
            var wanted=numbers.ToHashSet();
            var choice=lines.Where(pair=>wanted.Contains(pair.Key-shift)&&ReceptionRule(row.Id,season).Includes(pair.Key)&&
                !IsReviewBlocked(row.Id,season,pair.Key)&&!PlaybackLineBlocklist.Listed(flow.Id,pair.Value)&&
                AutoLine(flow.Id,PlaybackMark(hit,pair.Value))).OrderByDescending(e=>e.Key).FirstOrDefault();
            if(choice.Key==0||!PeerPageMatches(evidence,rule,hit,slots,content,choice.Value,choice.Key-shift))
                return " · 对应正片线路未核实";
            bool linked=Atomic(()=>{
                if(!Current()||CurrentEdition(row.Id,season)!=edition||IsReviewBlocked(row.Id,season,choice.Key)||
                   !ReceptionRule(row.Id,season).Includes(choice.Key)||PlaybackLineBlocklist.Listed(flow.Id,choice.Value))return false;
                SaveSourceHits(flow.Id,row.Id,season,[hits[exact]]);
                if(!SourceCandidates(row.Id,season).Contains(hit))throw new InvalidOperationException("本机候选已变化。");
                Exec("UPDATE source_page SET chosen=$0 WHERE provider=$1 AND show=$2 AND season=$3 AND chosen=''",
                    hit.Link,flow.Id,row.Id,season);
                WakeChangedSource(flow.Id,row.Id,season);
                Event("SOURCE_BIND",$"{row.Id} S{season} · {flow.Name} · 订阅与本机目录同作品、同线路");
                token.ThrowIfCancellationRequested();
                return true;
            });
            return linked?" · 已关联 "+flow.Name+"，等待正片查集":unverified;
        }catch(Exception e)when(e is OperationCanceledException or InvalidOperationException or InvalidDataException or
            ArgumentException or JsonException or IOException or HttpRequestException or TimeoutException or RegexMatchTimeoutException){
            return unverified;
        }
    }
}
