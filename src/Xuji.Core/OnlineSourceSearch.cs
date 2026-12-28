using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Xuji.Core;

public sealed record OnlineSourceResult(string Source,string Name,int Count,string Status,string ExactLink="");

public sealed partial class Store {
    // Resolve locally in all known languages, but never send a folder name, localAliases
    // or an arbitrary URL as a search term. Simplified/traditional are deliberately
    // distinct search spellings; SourceMatching still compares their normalized keys.
    internal static string[] SearchSpellings(ShowRow row,BangumiEntry? entry,int season){
        bool Safe(string value){
            if(value.Length is 0 or >180||value.Any(char.IsControl)||value.IndexOfAny(['\\','@','=','&','%'])>=0||
               value.Contains('/')&&!Regex.IsMatch(value,@"\A[^/:]*[\p{L}] *[0-9]{1,3}/[0-9]{1,3}(?:\s.*)?\z",RegexOptions.NonBacktracking)||
               value.Count(x=>x=='/')>1||
               value.Contains("://")||value.Contains(".."))return false;
            var p=SourceMatching.Parse(value);
            return !p.Invalid&&p.Key!=""&&(p.Season==0||p.Season==season)&&
                (p.Year==0||entry==null||entry.Year==0||entry.Year==p.Year);
        }
        var primary=row.Site.Trim();
        if(!Safe(primary))throw new InvalidDataException("站点名或季年不符，未发送查询。");
        return new[]{primary,SourceMatching.PartSpelling(primary),entry?.Chinese??"",entry?.Name??""}.Concat(AliasNames(row.Aliases))
            .Select(n=>n.Trim()).Where(Safe).Distinct(StringComparer.OrdinalIgnoreCase).Take(4).ToArray();
    }
    public SourceCandidate FollowExactResult(string show,int season,OnlineSourceResult result)=>Atomic(()=>{
        ShelfStopped();
        if(!ShelfShow(show,season).Tracking||BangumiFor(show)==null||string.IsNullOrEmpty(result.ExactLink))
            throw new InvalidOperationException("必须先关联日历、开启追踪并获得唯一精确结果。");
        var pin=PinnedSource(show,season);
        var rows=SourceCandidates(show,season).Where(x=>x.Source==result.Source).ToArray();
        var exact=rows.Where(x=>x.Verdict=="精确").ToArray();
        if(pin!=""&&pin!=result.Source||exact.Length!=1||exact[0].Link!=result.ExactLink||
           exact[0].Provider!=result.Name||rows.Any(x=>x.Bound&&x!=exact[0]))
            throw new InvalidOperationException("来源已变化、冲突或需确认，保留原绑定。");
        var hit=exact[0];
        if(!hit.Bound){
            Exec("UPDATE source_page SET chosen=$0,episodes='[]',revision='' WHERE provider=$1 AND show=$2 AND season=$3 AND chosen=''",
                hit.Link,hit.Source,show,season);
            Event("SOURCE_BIND",$"{show} S{season} · {hit.Provider} · 追踪精确命中");
        }
        return SourceCandidates(show,season).Single(x=>x.Source==hit.Source&&x.Link==hit.Link&&x.Bound);
    });
    // Fixed public metadata hosts only. Use the machine's normal HTTPS settings
    // (as for Bangumi), never this client for imported URLs or media transfers.
    internal static HttpMessageHandler PublicCatalogTransport()=>new CatalogTransport(new SourceNetwork(true),CatalogRequestPolicy.Shared);
    // Only public title lookups. Imported profiles, cookies, API keys and media URLs
    // are never used to build requests. A custom profile remains local-only.
    internal static Uri? LookupAddress(SourceProvider p,string query){
        if(p.Id=="FSDM")return new("https://www.fsdm03.com/label/week.html");
        if(p.Family!="AnimeFlow"||p.Id!=FlowId(p.Name)||
           !AnimeFlowProfiles.UpstreamLayouts.TryGetValue(p.Name,out var layout)||
           p.Profile==null||p.Profile!=layout)return null;
        // Watch and detail checks request the host without sending a query.
        return new Uri(AnimeFlowProfiles.SearchUrl(layout,query.Length==0?"test":query));
    }

    static AnimeSearchHit[] WeekTitles(string html,string[] names,int season,int year){
        var days=AnimeFlowProfiles.HtmlTree(html).Descendants().Where(x=>{
            var classes=((string?)x.Attribute("class")??"").Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
            return classes.Contains("module-main")&&classes.Contains("tab-list");
        }).ToArray();
        if(days.Length!=7)throw new InvalidDataException($"番薯周表应有 7 个日期分组，实际识别到 {days.Length} 个。页面可能不完整或已改版，已保留原记录，无需更改来源。");
        var rows=new Dictionary<string,string>();
        foreach(var a in days.SelectMany(d=>d.Descendants("a"))){
            var url=(string?)a.Attribute("href")??"";
            var name=((string?)a.Attribute("title")??"").Trim();
            if(!Regex.IsMatch(url,@"\A/voddetail/[a-zA-Z0-9]{1,64}\.html\z")||name.Length is 0 or >512)continue;
            if(rows.TryGetValue(url,out var prior)&&prior!=name)throw new InvalidDataException("原站同一作品标题冲突");
            rows[url]=name;
            if(rows.Count>2000)throw new InvalidDataException("原站周表过大");
        }
        if(rows.Count==0)throw new InvalidDataException("番薯周表有 7 个日期分组，但未识别到作品链接。已保留原记录，无需更改来源。");
        return rows.Where(x=>SourceMatching.Classify(x.Value,names,season,year)!="不匹配")
            .Select(x=>new AnimeSearchHit(x.Value,"https://www.fsdm03.com"+x.Key)).ToArray();
    }

    internal static Task<string> ReadLookupAsync(HttpClient client,Uri url,bool json,CancellationToken token)=>
        !json&&url.IdnHost==FsdmHost?ReadFsdmLookupAsync(client,url,token):
        SendLookupAsync(client,new HttpRequestMessage(HttpMethod.Get,url),json,token);

    internal static Task<string> ReadSearchAsync(HttpClient client,AnimeProfile profile,string keyword,CancellationToken token){
        var url=new Uri(AnimeFlowProfiles.SearchUrl(profile,keyword));
        var body=AnimeFlowProfiles.SearchBody(profile,keyword);
        return SendLookupAsync(client,BuildRequest(profile.Method,url,body,profile.BodyType,AnimeFlowProfiles.SearchHeaders(profile),profile.BaseUrl),profile.IsApi,token,profile);
    }

    internal static Task<string> ReadDetailAsync(HttpClient client,SourceCandidate hit,AnimeProfile? profile,CancellationToken token){
        var (url,_)=PublicDetail(hit);
        if(profile==null||profile.ChapterUrl.Length==0)
            return ReadLookupAsync(client,url,profile?.IsApi==true&&hit.Provider!=AnimeFlowProfiles.NeoSekai,token);
        return SendLookupAsync(client,BuildRequest(profile.ChapterMethod,url,AnimeFlowProfiles.DetailBody(profile,hit.Link),
            profile.ChapterBodyType,AnimeFlowProfiles.DetailHeaders(profile,hit.Link),profile.BaseUrl),profile.IsApi,token,profile);
    }

    static HttpRequestMessage BuildRequest(string method,Uri url,string body,string bodyType,
        IReadOnlyDictionary<string,string> headers,string baseUrl){
        var request=new HttpRequestMessage(new HttpMethod(method),url);
        foreach(var header in headers){
            if(header.Key.Equals("content-type",StringComparison.OrdinalIgnoreCase))continue;
            if(header.Key.Equals("referer",StringComparison.OrdinalIgnoreCase))request.Headers.Referrer=new Uri(baseUrl);
            else if(!request.Headers.TryAddWithoutValidation(header.Key,header.Value))throw new InvalidDataException("无法设置 API 请求头");
        }
        if(request.Headers.Referrer==null)request.Headers.Referrer=new Uri(baseUrl);
        var cookie=SiteCookieStore.Header(url);
        if(cookie.Length>0)request.Headers.TryAddWithoutValidation("Cookie",cookie);
        if(method=="POST"&&bodyType!="none"){
            if(bodyType=="json")request.Content=new StringContent(body,new UTF8Encoding(false),"application/json");
            else{
                using var doc=JsonDocument.Parse(body);
                request.Content=new FormUrlEncodedContent(doc.RootElement.EnumerateObject().Select(x=>
                    new KeyValuePair<string,string>(x.Name,x.Value.ValueKind==JsonValueKind.String?x.Value.GetString()??"":x.Value.ToString())));
            }
        }
        return request;
    }

    static async Task<string> SendLookupAsync(HttpClient client,HttpRequestMessage request,bool json,CancellationToken token,AnimeProfile? profile=null){
        using(request){
            Task<string> Fetch()=>FetchLookupAsync(client,request,json,token,profile);
            if(client is CatalogClient {Policy:{} policy}&&!client.DefaultRequestHeaders.Any())
                return await policy.Read(request,json,profile?.Name??"",Fetch,token).ConfigureAwait(false);
            return await Fetch().ConfigureAwait(false);
        }
    }
    static async Task<string> FetchLookupAsync(HttpClient client,HttpRequestMessage request,bool json,CancellationToken token,AnimeProfile? profile){
            request.Headers.UserAgent.ParseAdd("Xuji/0.51");
            var mime=json?"application/json":"text/html";
            request.Headers.Accept.ParseAdd(mime);
            using var response=profile?.Name=="xfdmnext"
                ?await SendXfdmHeaders(client,request,profile,token).ConfigureAwait(false)
                :await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,token).ConfigureAwait(false);
            var url=request.RequestUri!;
            if(response.RequestMessage?.RequestUri is {} actual&&actual!=url||(int)response.StatusCode is >=300 and <400)
                throw new InvalidDataException("跳转未跟随");
            if((int)response.StatusCode==456&&url.Host=="dmghg1.com")throw new InvalidDataException("HTTP 456，站点要求验证，未重试");
            if((int)response.StatusCode==522)throw new InvalidDataException("HTTP 522，站点源服务器连接超时。");
            if(response.StatusCode==HttpStatusCode.Forbidden)throw new InvalidDataException("HTTP 403，站点拒绝访问，未重试。");
            if(response.StatusCode==HttpStatusCode.TooManyRequests)throw new InvalidDataException("HTTP 429，站点限流，未重试。");
            if(response.StatusCode!=HttpStatusCode.OK)throw new InvalidDataException($"HTTP {(int)response.StatusCode}，未重试");
            const int limit=4*1024*1024;
            var h=response.Content.Headers;
            if(h.ContentLength is <=0 or >limit)throw new InvalidDataException("页面长度为空或超过上限。");
            if(h.ContentRange!=null||h.ContentEncoding.Count!=0)throw new InvalidDataException("页面含分段或未解压编码。");
            if(!string.Equals(h.ContentType?.MediaType,mime,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"页面类型不符，预期 {mime}，实际 {h.ContentType?.MediaType??"无"}。");
            if(h.ContentType?.CharSet is string charset&&!charset.Trim('"').Equals("utf-8",StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"页面字符集不符，实际 {charset}。");
            await using var stream=await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            using var output=new MemoryStream();
            byte[] buffer=new byte[32768];
            while(true){
                int n=await stream.ReadAsync(buffer.AsMemory(),token).ConfigureAwait(false);
                if(n==0)break;
                if(output.Length+n>limit)throw new InvalidDataException("正文超过 4 MiB");
                output.Write(buffer,0,n);
            }
            if(output.Length==0||h.ContentLength is long length&&length!=output.Length)
                throw new InvalidDataException(url.IdnHost==FsdmHost?FsdmInterrupted:"正文为空或传输不完整");
            var text=new UTF8Encoding(false,true).GetString(output.GetBuffer(),0,(int)output.Length).TrimStart('\uFEFF');
            try{
                if(!json&&url.IdnHost==FsdmHost)CheckFsdmResponse(url,text);
                if(!json&&Regex.IsMatch(text,@"_guard/html\.js|slider_html",RegexOptions.IgnoreCase))
                    throw new InvalidDataException("站点要求滑块验证，请在浏览器通过后使用该站订阅或直链入口。");
                if(!json&&Regex.IsMatch(text,@"正在验证浏览器|搜索验证|人机验证|系统安全验证|<title>\s*(Just a moment|Access Denied)|需要验证码|请输入验证码",RegexOptions.IgnoreCase))
                    throw new InvalidDataException("站点要求验证，未将验证页视为无结果。");
                if(profile!=null&&AnimeFlowProfiles.CaptchaDetected(profile,text))
                    throw new InvalidDataException("站点要求验证，请在验证窗口通过后重试。");
                if(request.Options.TryGetValue(CatalogChallenge,out _))RejectVerificationPage(text);
            }catch(InvalidDataException e)when(request.Options.TryGetValue(CatalogChallenge,out var record)&&
                WatchOutcome.HoldReason(e.Message) is "站点要求滑块验证" or "站点要求验证"){
                record(WatchOutcome.HoldReason(e.Message));
                throw new InvalidDataException("站点拒绝，自动追踪待复核");
            }
            return text;
    }

    internal Uri ManualSearchPage(string show,int season,string source){
        ShelfStopped();
        var p=SeasonProviders(show,season).Single(x=>x.Id==source);
        var pin=PinnedSource(show,season);
        if(!p.Enabled||pin!=""&&pin!=source)throw new InvalidOperationException("来源停用或本季已指定其他来源。");
        var url=(source=="FSDM"?LegacyFsdmDetail(show):null)??(p.Profile!=null&&p.Profile.CaptchaPageUrl.Length>0
            ?new Uri(AnimeFlowProfiles.VerificationUrl(p.Profile,ShelfShow(show,season).Site.Trim()))
            :LookupAddress(p,ShelfShow(show,season).Site.Trim()));
        if(url==null||url.Scheme!="https")throw new InvalidOperationException("此来源没有内置网页搜索入口。");
        if(source=="FSDM"&&OnlineWatchHolds().Contains(FsdmHost,StringComparer.OrdinalIgnoreCase))
            throw new InvalidOperationException(FsdmHoldNotice);
        if(OnlineWatchHolds().Contains(url.IdnHost,StringComparer.OrdinalIgnoreCase)||FeedPauses().Any(x=>x.Source==source||x.Host.Equals(url.Host,StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("该站已暂停，请先复核暂停原因。");
        return url;
    }

    public Task<OnlineSourceResult[]> SearchOnlineAsync(string show,int season,IProgress<string>? progress=null,CancellationToken token=default)
        =>SearchOnlineCoreAsync(show,season,PublicCatalogTransport(),progress,token);

    internal async Task<OnlineSourceResult[]> SearchOnlineCoreAsync(string show,int season,HttpMessageHandler transport,
        IProgress<string>? progress=null,CancellationToken token=default,SourceInspection? inspection=null,string? onlySource=null,bool watchSpellings=false){
        using var client=new CatalogClient(transport){Timeout=Timeout.InfiniteTimeSpan};
        token.ThrowIfCancellationRequested();
        if(inspection==null)ShelfStopped();else CheckInspectionMode(show);
        var control=Control();
        var subject=BangumiFor(show);
        var work=ShelfShow(show,season);
        var query=work.Site.Trim();
        if(query.Length is 0 or >180||query.Any(char.IsControl))throw new InvalidDataException("请核对番库站点名。");
        var (names,year)=CandidateNames(show,season);
        var calendar=BangumiEntries().SingleOrDefault(e=>e.Id==subject);
        var words=SearchSpellings(work,calendar,season);
        var pin=PinnedSource(show,season);
        var order=SeasonProviders(show,season);
        var chosen=order.Where(x=>(onlySource==null||x.Id==onlySource)&&x.Enabled&&(pin==""||pin==x.Id)).ToArray();
        if(chosen.Length==0)throw new InvalidOperationException("未启用任何可用来源，或本季固定来源已停用。");
        var epoch=SourcePolicyEpoch();
        var prior=SourceCandidates(show,season);
        void Guard(){
            token.ThrowIfCancellationRequested();
            if(Control()!=control||SourcePolicyEpoch()!=epoch||BangumiFor(show)!=subject||ShelfShow(show,season)!=work||
               BangumiEntries().SingleOrDefault(e=>e.Id==subject)!=calendar||
               PinnedSource(show,season)!=pin||!order.SequenceEqual(SeasonProviders(show,season)))
                throw new InvalidOperationException("运行状态、关联或顺序已变，本次搜索未保存。");
        }
        var results=new List<OnlineSourceResult>();
        var writes=new Dictionary<string,AnimeSearchHit[]>();
        foreach(var p in chosen){
            Guard();
            void Skip(string why)=>results.Add(new(p.Id,p.Name,0,why));
            if(p.IsAnimekoRule){
                if(subject is not >0||!work.Tracking){Skip("需关联 Bangumi 并开启追踪");continue;}
                var previous=AnimekoObservations(work,season,subject.Value,DateTimeOffset.UtcNow).FirstOrDefault(x=>x.Source==p.Id);
                // Background inspection reads the companion's observations. A
                // foreground diagnosis may read only the selected public source.
                if(control.Intent=="stopped"&&!(previous?.NextCheckAt>DateTimeOffset.UtcNow)){
                    progress?.Report("正在核对 "+p.Name+" 分集…");
                    previous=await CheckAnimeko(work,subject.Value,season,p,Guard,client,token).ConfigureAwait(false);
                }
                if(previous!=null&&inspection!=null)inspection.Subscriptions[p.Id]=previous;
                results.Add(new(p.Id,p.Name,previous?.Episodes.Length??0,previous?.Status??"订阅待查集"));
                continue;
            }
            if(p.Id==MikanId){Skip("按 Bangumi 编号自动核对目录");continue;}
            var legacy=p.Id=="FSDM"?LegacyFsdmDetail(show):null;
            var url=legacy??LookupAddress(p,query);
            if(url==null){Skip("仅本地导入");continue;}
            if(p.Id=="FSDM"&&OnlineWatchHolds().Contains(FsdmHost,StringComparer.OrdinalIgnoreCase)){
                Skip(FsdmHoldNotice);continue;
            }
            if(OnlineWatchHolds().Contains(url.IdnHost,StringComparer.OrdinalIgnoreCase)||
               FeedPauses().Any(x=>x.Source==p.Id||x.Host.Equals(url.Host,StringComparison.OrdinalIgnoreCase))){
                Skip("站点已暂停");continue;
            }
            using var limit=CancellationTokenSource.CreateLinkedTokenSource(token);
            limit.CancelAfter(TimeSpan.FromSeconds(10));
            try{
                var merged=new Dictionary<string,AnimeSearchHit>(StringComparer.Ordinal);
                foreach(var word in onlySource==null||watchSpellings?words:new[]{query}){
                    if(word!=query)await Task.Delay(450,limit.Token).ConfigureAwait(false);
                    Guard();
                    if(OnlineWatchHolds().Contains(url.IdnHost,StringComparer.OrdinalIgnoreCase)||
                       FeedPauses().Any(x=>x.Source==p.Id||x.Host.Equals(url.Host,StringComparison.OrdinalIgnoreCase)))
                        throw new InvalidDataException("站点已暂停");
                    progress?.Report($"正在查找「{word}」 · {p.Name}（{results.Count+1}/{chosen.Length}）");
                    var body=p.Id=="FSDM"?await ReadLookupAsync(client,url,false,limit.Token).ConfigureAwait(false):
                        await ReadSearchAsync(client,p.Profile!,word,limit.Token).ConfigureAwait(false);
                    if(inspection!=null&&legacy!=null)inspection.LegacyPage=body;
                    if(Regex.IsMatch(body,@"验证码|人机验证|搜索验证|正在验证浏览器|系统安全验证|訪問受限|访问受限|cf-chl-|captcha-delivery|<title>\s*(Just a moment|Access Denied)",RegexOptions.IgnoreCase))
                        throw new InvalidDataException("站点需要验证，未尝试其他名称");
                    var page=legacy!=null?LegacyFsdmHits(body,work,legacy,names,season,year):
                        p.Id=="FSDM"?WeekTitles(body,names,season,year):ReadSourceHits(p,body);
                    limit.Token.ThrowIfCancellationRequested();
                    foreach(var hit in page){
                        if(subject is >0&&UsesBangumiCatalog(p.Name)&&hit.Link!=subject.Value.ToString(System.Globalization.CultureInfo.InvariantCulture))continue;
                        if(!merged.TryAdd(hit.Link,hit)&&merged[hit.Link].Title!=hit.Title)
                            throw new InvalidDataException("同一详情标识返回不同名称，未更新");
                        if(merged.Count>500)throw new InvalidDataException("候选结果过多");
                    }
                    // Only try another spelling after a valid miss. Ambiguous exact
                    // hits are never disambiguated by retrying, nor are refusals.
                    if(p.Id=="FSDM"||page.Any(x=>SourceMatching.Classify(x.Title,names,season,year)=="精确")||
                       page.Length==0&&p.Profile?.IsApi!=true&&!Regex.IsMatch(body,@"未找到|没有找到|没有搜到|未搜索到|沒有找到|暂无数据"))break;
                }
                var hits=merged.Values.ToArray();
                if(hits.Length==0){Skip("无可识别候选");continue;}
                if(hits.Length>500||hits.Any(x=>x.Title.Any(char.IsControl)||
                   p.Profile?.IsApi!=true&&x.Link.IndexOfAny(['?','#','@'])>=0))
                    throw new InvalidDataException("候选数量或详情标识不符");
                var bound=prior.SingleOrDefault(x=>x.Source==p.Id&&x.Bound);
                if(bound!=null&&!hits.Contains(new(bound.Title,bound.Link))){Skip("原绑定未匹配，保留旧记录");continue;}
                var labels=SourceMatching.ClassifyAll(hits.Select(h=>h.Title).ToArray(),names,season,year);
                int exact=Array.IndexOf(labels,"精确");
                if(bound!=null&&exact>=0&&hits[exact].Link!=bound.Link){Skip("原绑定与新候选冲突");continue;}
                if(inspection!=null&&exact>=0)inspection.Hits[p.Id]=new(show,season,p.Id,p.Name,hits[exact].Title,hits[exact].Link,"精确",false);
                writes[p.Id]=hits;
                results.Add(new(p.Id,p.Name,hits.Length,exact>=0?"精确匹配":"待核对",exact>=0?hits[exact].Link:""));
            }catch(OperationCanceledException)when(!token.IsCancellationRequested){Skip(p.Id=="FSDM"?"番薯页面读取超时，已保留原记录。请稍后重查，无需更改来源。":"超时");}
            catch(InvalidDataException e){Skip(e.Message);}
            catch(HttpRequestException e){Skip("连接失败 · "+e.HttpRequestError);}
            catch(IOException){Skip("连接失败");}
            catch(Exception e)when(e is ArgumentException or RegexMatchTimeoutException or System.Xml.XmlException){Skip("无法识别页面");}
        }
        // Cancel and policy changes discard the entire batch. No DB lock during I/O.
        if(inspection!=null){Guard();return results.ToArray();}
        return Atomic(()=>{
            Guard();
            if(!prior.SequenceEqual(SourceCandidates(show,season)))throw new InvalidOperationException("候选或绑定已更改，请刷新。");
            foreach(var (id,hits) in writes)SaveSourceHits(id,show,season,hits);
            token.ThrowIfCancellationRequested();
            Event("ONLINE_SEARCH",$"{show} S{season} · 更新 {writes.Count} 个来源，保留其他来源原记录");
            return results.ToArray();
        });
    }
}

