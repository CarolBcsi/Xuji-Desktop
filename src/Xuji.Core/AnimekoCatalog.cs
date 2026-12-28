using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;

namespace Xuji.Core;

public sealed record AnimekoObservation(string Source,string Provider,int[] Episodes,DateTimeOffset? ObservedAt,
    DateTimeOffset? NextCheckAt,string Status){
    internal bool Fresh(DateTimeOffset now)=>ObservedAt is {} at&&at<=now&&now-at<=TimeSpan.FromHours(8);
    internal bool Deferred{get;init;}
    internal bool ServiceFailure{get;init;}
}
public sealed partial class Store {
    static async Task<string> ReadAnimekoFeed(HttpClient client,Uri url,CancellationToken ct){
        using var request=new HttpRequestMessage(HttpMethod.Get,url);
        request.Headers.UserAgent.ParseAdd("Xuji/1.0");
        request.Headers.Accept.ParseAdd("application/rss+xml, application/xml, text/xml");
        using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct).ConfigureAwait(false);
        if(response.RequestMessage?.RequestUri is {} actual&&actual!=url||(int)response.StatusCode is >=300 and <400)
            throw new InvalidDataException("跳转未跟随，RSS 地址不符。");
        if(response.StatusCode!=HttpStatusCode.OK)
            throw new InvalidDataException($"HTTP {(int)response.StatusCode} RSS 未成功返回。");
        var h=response.Content.Headers;
        if(h.ContentLength is <=0 or >2097152||h.ContentRange!=null||h.ContentEncoding.Count>0||
            h.ContentType?.MediaType?.ToLowerInvariant() is not ("application/rss+xml" or "application/xml" or "text/xml"))
            throw new InvalidDataException("页面类型不符，预期 RSS 目录。");
        await response.Content.LoadIntoBufferAsync(2097152,ct).ConfigureAwait(false);
        var bytes=await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
        if(h.ContentLength is long length&&bytes.Length!=length)throw new InvalidDataException("RSS 长度不符。");
        return new UTF8Encoding(false,true).GetString(bytes).TrimStart('\uFEFF');
    }

    // Some catalogues append the Japanese title and the year to the Chinese
    // title. Only join two independently known, same-season aliases. A prefix,
    // substring or fuzzy score can never select a download or an episode here.
    internal static string[] AnimekoNames(string[] names,int season,int year){
        var aliases=names.Where(n=>n.Length is >0 and <=180&&SourceMatching.Classify(n,names,season,year)=="精确")
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(8).ToArray();
        if(aliases.Length<2)return names;
        var pairs=from first in aliases from second in aliases
            where first!=second&&SourceMatching.Parse(first) is {Year:0,Invalid:false}&&
                SourceMatching.Parse(second) is {Year:0,Invalid:false}&&
                SourceMatching.Normalize(first)!=SourceMatching.Normalize(second)
            select first+" "+second;
        return names.Concat(pairs).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    internal static async Task<int[]> FetchAnimekoEpisodes(HttpClient client,AnimekoRule rule,string keyword,
        string[] names,int season,int year,Action guard,CancellationToken ct,PeerEvidence? evidence=null){
        if(!rule.Ready||rule.SearchUrl(keyword) is not {} search||season<=0||names.Length==0||string.IsNullOrWhiteSpace(keyword))
            return [];
        guard();
        if(rule.Type=="rss"){
            var aliases=names.Where(n=>SourceMatching.Classify(n,names,season,year)=="精确").ToArray();
            if(aliases.Length==0||season>1&&!aliases.Any(n=>SourceMatching.Parse(n).Season==season))return [];
            var xml=await ReadAnimekoFeed(client,search,ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();guard();
            return AnimekoFeeds.Parse(xml,aliases,season,year);
        }
        using var config=rule.Type=="web-selector"?JsonDocument.Parse(rule.Config):null;
        bool json=config==null||config.RootElement.GetProperty("subjectFormatId").GetString()=="json-path-indexed";
        var rice=AnimekoApi.RiceApi(rule)?AnimeFlowProfiles.OfflineLayout("xfdmnext"):null;
        if(AnimekoApi.RiceApi(rule)&&rice==null)throw new InvalidDataException("稀饭目录规则尚未连接。");
        var body=rice!=null?await ReadSearchAsync(client,rice,keyword,ct).ConfigureAwait(false)
            :await ReadLookupAsync(client,search,json,ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();guard();
        var hits=config==null?AnimekoApi.Search(rule,body):AnimekoSelectors.Search(config.RootElement,search,body);
        if(hits.Length is 0 or >512)return [];
        var aliasesForSite=rule.Key=="aniwatch"?AnimekoNames(names,season,year):names;
        var labels=SourceMatching.ClassifyAll(hits.Select(h=>h.Title).ToArray(),aliasesForSite,season,year);
        int exact=Array.IndexOf(labels,"精确");
        if(exact<0)return [];
        var match=hits[exact];
        if(hits.Any(h=>h.Link==match.Link&&h.Title!=match.Title)||
           !Uri.TryCreate(match.Link,UriKind.Absolute,out var page)||!AnimekoRule.Allowed(page,rule.DetailHost))return [];
        var detail=config!=null?page:AnimekoApi.Detail(rule,page);
        if(detail==null)return [];
        string content;
        if(rice!=null){
            var hit=new SourceCandidate("",season,RiceFlowId,rice.Name,match.Title,page.AbsolutePath[7..],"精确",false);
            content=await ReadDetailAsync(client,hit,rice,ct).ConfigureAwait(false);
        }else content=await ReadLookupAsync(client,detail,config==null,ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();guard();
        var lines=config==null?AnimekoApi.Episodes(rule,content):AnimekoSelectors.Episodes(config.RootElement,detail,content,
            evidence==null?null:evidence.Note);
        var accepted=lines.Where(l=>!PlaybackLineBlocklist.Listed(rule.Id,l.Name)&&!EditionTags.Classify(match.Title,l.Name).Extra)
            .ToArray();
        var ep=accepted.SelectMany(l=>l.Episodes).Where(n=>n is >0 and <=99999).Distinct().Order().ToArray();
        if(evidence!=null&&ep.Length is >0 and <=2048)evidence.Set(match,search,detail,body,content,accepted);
        return ep.Length<=2048?ep:[];
    }
    bool AnimekoHeld(SourceProvider p,IReadOnlyCollection<string>? holds=null,IReadOnlyCollection<FeedPause>? pauses=null){
        if(p.Subscription is not {Ready:true} rule)return true;
        var held=holds??OnlineWatchHolds();
        return WatchHostPaused(held,rule.Host)||WatchHostPaused(held,rule.DetailHost)||
            (pauses??FeedPauses()).Any(x=>x.Source==p.Id||WatchHostPaused([x.Host],rule.Host)||WatchHostPaused([x.Host],rule.DetailHost));
    }
    static bool AnimekoCooling(SourceProvider p){
        if(p.Subscription is not {Ready:true} rule||rule.SearchUrl("test") is not {} url)return true;
        return CatalogRequestPolicy.Shared.Remaining(url)>0||rule.DetailHost!=rule.Host&&
            CatalogRequestPolicy.Shared.Remaining(new Uri("https://"+rule.DetailHost+"/"))>0;
    }
    static string AnimekoFailure(Exception error){
        // Do not persist raw exception text, URLs, response content or headers.
        var code=Regex.Match(error.Message,@"\AHTTP ([1-5][0-9]{2})\b",RegexOptions.CultureInvariant);
        if(code.Success)return "目录返回 "+code.Value;
        if(error is JsonException or XmlException)return "目录数据格式不符";
        if(error.Message.StartsWith("跳转未跟随",StringComparison.Ordinal))return "目录地址发生跳转，已停止";
        if(error.Message.StartsWith("页面类型不符",StringComparison.Ordinal))return "目录响应类型不符";
        if(error.Message.Contains("验证",StringComparison.Ordinal))return "目录需要站点验证";
        return "目录结构或站点响应未核实";
    }
    internal async Task<AnimekoObservation> CheckAnimeko(ShowRow row,int subject,int season,SourceProvider provider,
        Action guard,HttpClient client,CancellationToken token,bool linkPeer=false){
        AnimekoObservation Result(string status,int[] numbers,int minutes){
            var now=DateTimeOffset.UtcNow;
            return new(provider.Id,provider.Name,numbers,numbers.Length==0?null:now,now.AddMinutes(minutes),status);
        }
        if(!provider.Enabled||provider.Subscription is not {Ready:true} rule||subject<=0||AnimekoHeld(provider))
            return Result("未启用、未关联或站点暂停",[],60) with{Deferred=true};
        if(AnimekoCooling(provider))return Result("目录暂缓请求，未查询",[],1) with{Deferred=true};
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(TimeSpan.FromSeconds(18));
        try{
            var (names,year)=CandidateNames(row.Id,season);
            var entry=BangumiEntries().SingleOrDefault(x=>x.Id==subject);
            var words=SearchSpellings(row,entry,season);
            if(words.Length==0)return Result("缺少可核对的标题",[],360) with{Deferred=true};
            var evidence=linkPeer?StartPeerCheck(row,subject,season,provider):null;
            var episodes=await FetchAnimekoEpisodes(client,rule,words[0],names,season,year,guard,budget.Token,evidence).ConfigureAwait(false);
            budget.Token.ThrowIfCancellationRequested();guard();
            var today=DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).DateTime);
            var window=new EpisodeWindow(PriorSchedule(row.Id,subject,season),today);
            episodes=episodes.Where(window.Allows).ToArray();
            if(episodes.Length==0)return Result("未找到唯一匹配的已播正片",[],180);
            string note=evidence==null?"":await ConfirmPeer(evidence,provider,row,subject,season,words[0],episodes,guard,client,budget.Token)
                .ConfigureAwait(false);
            token.ThrowIfCancellationRequested();guard();
            return Result($"已见 {episodes.Length} 集，最高第 {episodes[^1]} 集"+note,episodes,360);
        }catch(OperationCanceledException)when(!token.IsCancellationRequested){return Result("来源超时",[],30) with{ServiceFailure=true};}
        catch(Exception ex)when(ex is HttpRequestException or IOException or TimeoutException){
            return Result("目录暂时不可达",[],30) with{ServiceFailure=true};
        }catch(Exception ex)when(ex is ArgumentException or InvalidDataException or XmlException or JsonException or RegexMatchTimeoutException){
            if(ex is InvalidDataException&&ex.Message.StartsWith("来源暂缓请求",StringComparison.Ordinal))
                return Result("目录暂缓请求，未完成查询",[],1) with{Deferred=true};
            return Result(AnimekoHeld(provider)?"来源暂停":AnimekoFailure(ex),[],60) with{ServiceFailure=true};
        }
    }
}
