using System.Text;
using System.Text.RegularExpressions;

namespace Xuji.Core;

// A candidate, not a download receipt. No attachment is persisted by this reader.
public sealed record FsdmDirect(int Episode,int Line,int Slot,string Mp4);

public sealed partial class Store {
    // Only this specific outcome may advance to a separately authorized feed.
    // Verification pages, conflicting links and connection errors are not a miss.
    static readonly object FsdmNoDirect=new();
    const string FsdmOrigin="https://www.fsdm03.com";
    const string FsdmHoldNotice="番薯自动追踪已暂停。暂停满一小时后，停止队列，在 Bangumi 的「暂停站点」中选中本站，核实后点「复核后恢复」。";
    const string FsdmInterrupted="番薯页面传输中断，已保留原记录。请在连接恢复后重查，无需更改来源。";
    const string FsdmHeading="番薯详情页缺少唯一的作品标题，可能是页面不完整或版式变化。已保留原记录，无需更改来源。";
    static async Task<string> ReadFsdmLookupAsync(HttpClient client,Uri page,CancellationToken token){
        try{
            return await SendLookupAsync(client,new HttpRequestMessage(HttpMethod.Get,page),false,token).ConfigureAwait(false);
        }catch(HttpRequestException e)when(!token.IsCancellationRequested&&e.HttpRequestError==HttpRequestError.ResponseEnded){
            throw new InvalidDataException(FsdmInterrupted,e);
        }catch(IOException e)when(!token.IsCancellationRequested){
            throw new InvalidDataException(FsdmInterrupted,e);
        }
    }

    // Search and watch use the wording to identify a challenge. Neither a
    // partial week nor a missing heading is evidence of a verification page.
    static void CheckFsdmResponse(Uri page,string html){
        bool script=html.Contains("_guard/html.js",StringComparison.OrdinalIgnoreCase);
        bool slider=html.Contains("slider_html",StringComparison.OrdinalIgnoreCase);
        if(script||slider||Regex.IsMatch(html,@"验证码|人机验证|搜索验证|正在验证浏览器|系统安全验证|訪問受限|访问受限|cf-chl-|captcha-delivery|<title>\s*(Just a moment|Access Denied)",
            RegexOptions.IgnoreCase|RegexOptions.NonBacktracking)){
            string reason=script&&slider?"站点要求滑块验证":"站点要求验证或限制访问";
            string next=page.AbsolutePath=="/label/week.html"?
                "周表恢复后可在「验证并重查所选来源」中点「完成验证并读取当前搜索结果」。":
                "页面恢复后请重新读取该集或详情。";
            throw new InvalidDataException(reason+"，番薯已停止本次读取并保留原记录。"+next+"若已暂停，请先复核后恢复。");
        }
        if(page.AbsolutePath.StartsWith("/voddetail/",StringComparison.Ordinal)&&
           AnimeFlowProfiles.HtmlTree(html).Descendants("h1").Take(2).Count()!=1)
            throw new InvalidDataException(FsdmHeading);
    }

    Uri? LegacyFsdmDetail(string show){
        // Only an old monitor_map row identifies an FSDM work. A fresh Bangumi
        // show ID or a Bilibili collection ID is not a website identifier.
        if(show.Length is <1 or >64||!show.All(char.IsAsciiLetterOrDigit)||
           !MigrationTable("migration_semantics"))return null;
        using var q=Cmd("SELECT 1 FROM migration_semantics WHERE category='权限依据' AND key=$0",show);
        return q.ExecuteScalar()!=null?new Uri($"{FsdmOrigin}/voddetail/{show}.html"):null;
    }

    static AnimeSearchHit[] LegacyFsdmHits(string body,ShowRow row,Uri page,string[] names,int season,int year){
        var headings=AnimeFlowProfiles.HtmlTree(body).Descendants("h1").Take(2).ToArray();
        if(headings.Length!=1)throw new InvalidDataException(FsdmHeading);
        var title=headings[0].Value.Trim();
        if(title.Length is <1 or >512||title.Any(char.IsControl)||
           SourceMatching.Classify(title,names,season,year)!="精确")
            throw new InvalidDataException("原站旧编号与番名或季年不符，保留旧记录");
        _=ParsePublicDetail(new(row.Id,season,"FSDM","原站 FSDM",title,page.AbsoluteUri,"精确",false),body,null);
        return [new(title,page.AbsoluteUri)];
    }

    static void RejectVerificationPage(string html){
        if(Regex.IsMatch(html,@"验证码|人机验证|訪問受限|访问受限|cf-chl-|captcha-delivery|<title>\s*(Just a moment|Access Denied)",
            RegexOptions.IgnoreCase|RegexOptions.NonBacktracking))
            throw new InvalidDataException("站点需要验证，未解析附件。");
    }

    internal static string FsdmPublicMp4(string html,string title,int episode){
        if(string.IsNullOrWhiteSpace(html)||Encoding.UTF8.GetByteCount(html)>4*1024*1024)
            throw new InvalidDataException("原站播放页为空或过大。");
        RejectVerificationPage(html);
        var root=AnimeFlowProfiles.HtmlTree(html,keepPageTitle:true);
        var names=root.Descendants("h1").Concat(root.Descendants("title")).Select(n=>n.Value.Trim()
            .Normalize(NormalizationForm.FormKC)).ToArray();
        string expected=title.Normalize(NormalizationForm.FormKC);
        bool verified=false;
        foreach(var name in names){
            if(name.Length>1024||Regex.IsMatch(name,@"预告|預告|花絮|特典|番外|先导片|片段|(?:^|\W)(?:PV|OP|ED|OVA|OAD|SP)(?:\W|$)",RegexOptions.IgnoreCase))
                throw new InvalidDataException("播放页包含非正片或异常标题。");
            var labels=Regex.Matches(name,@"第\s*([0-9]{1,5})\s*[集话話]",RegexOptions.NonBacktracking);
            if(labels.Count==0)continue;
            if(labels.Count!=1||int.Parse(labels[0].Groups[1].Value)!=episode||
               !(name.Contains("《"+expected+"》",StringComparison.Ordinal)||
                 name.Replace(labels[0].Value,"").Trim(' ','-','_','·')==expected))
                throw new InvalidDataException("播放页与所选作品、集号不一致。");
            verified=true;
        }
        if(!verified)throw new InvalidDataException("番薯播放页缺少对应的正片标题与集号，已停止读取。");
        // No player scripts, iframes, redirects, signed queries or alternate hosts.
        // Only literal media URLs supplied by an explicit HTML element are candidates.
        var paths=root.Descendants("video").Select(v=>(string?)v.Attribute("src"))
            .Concat(root.Descendants("video").SelectMany(v=>v.Elements("source")).Select(v=>(string?)v.Attribute("src")))
            .Concat(root.Descendants("a").Where(a=>a.Attribute("download")!=null).Select(a=>(string?)a.Attribute("href")))
            .Where(x=>!string.IsNullOrWhiteSpace(x))
            .Select(x=>x!.StartsWith('/')&&!x.StartsWith("//")?FsdmOrigin+x:x)
            .Where(x=>x.StartsWith(FsdmOrigin+"/",StringComparison.Ordinal)&&FeedMonitor.IsDirectMp4(x)&&
                !x.Contains("/../")&&!x.Contains("/./")&&!x.Contains("%2e",StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.Ordinal).Take(2).ToArray();
        if(paths.Length==0)throw new InvalidDataException("原站正片页未列出同站公开 MP4。"){Data={[FsdmNoDirect]=true}};
        if(paths.Length!=1)throw new InvalidDataException("同站公开 MP4 不唯一，未生成附件。");
        return paths[0];
    }

    public Task<FsdmDirect> ResolveFsdmDirectAsync(SourceCandidate hit,int line,int episode,bool authorized,CancellationToken token=default)
        =>ResolveFsdmCoreAsync(hit,line,episode,authorized,null,token);

    internal async Task<FsdmDirect> ResolveFsdmCoreAsync(SourceCandidate hit,int line,int episode,bool authorized,
        HttpMessageHandler? transport,CancellationToken token=default){
        token.ThrowIfCancellationRequested();
        if(!authorized||hit.Source!="FSDM"||!hit.Bound||hit.Verdict!="精确"||line is <1 or >99999||episode is <1 or >99999)
            throw new InvalidOperationException("请核实原站、绑定、集号及解析授权。");
        var (url,work)=PublicDetail(hit);
        if(LegacyFsdmDetail(hit.Show) is {} prior&&prior!=url)
            throw new InvalidOperationException("原站绑定与旧名单编号冲突。");
        var state=Control();
        var epoch=SourcePolicyEpoch();
        var subject=BangumiFor(hit.Show);
        void Guard(){
            token.ThrowIfCancellationRequested();
            CurrentChoice(hit);
            var row=ShelfShow(hit.Show,hit.Season);
            var pin=PinnedSource(hit.Show,hit.Season);
            if(subject==null||BangumiFor(row.Id)!=subject||!WatchAllowed(row,subject.Value,hit.Season)||
               !row.Download||!Provider("FSDM").Enabled||pin!=""&&pin!="FSDM"||
               Control()!=state||SourcePolicyEpoch()!=epoch||IsReviewBlocked(row.Id,hit.Season,episode)||
               state.Intent!="stopped"&&(state.Intent!="simulation"||Dispatch().Mode!=WorkMode.Prepare||!CanRunScope("preparation",hit.Show))||
               FeedPauses().Any(p=>p.Host.Equals(url.Host,StringComparison.OrdinalIgnoreCase))||
               OnlineWatchHolds().Contains(url.Host,StringComparer.OrdinalIgnoreCase))
                throw new InvalidOperationException("原站暂停、下载权限不足或绑定状态变化。");
        }
        Guard();
        using var client=new HttpClient(transport??new WatchHandler(this,Guard)){Timeout=Timeout.InfiniteTimeSpan};
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        try{
            var detail=await ReadLookupAsync(client,url,false,limit.Token).ConfigureAwait(false);
            Guard();
            RejectVerificationPage(detail);
            var index=new Dictionary<(int Line,int Episode),int>();
            _=ReadPublicEpisodes(hit,detail,index);
            if(!index.TryGetValue((line,episode),out int slot))
                throw new InvalidDataException("原站未明确列出本集，未推算播放地址。");
            var page=new Uri($"{FsdmOrigin}/vodplay/{work}-{line}-{slot}.html");
            var html=await ReadLookupAsync(client,page,false,limit.Token).ConfigureAwait(false);
            var mp4=FsdmPublicMp4(html,hit.Title,episode);
            Guard();
            return new(episode,line,slot,mp4);
        }catch(InvalidDataException ex)when(transport==null&&(ex.Message.Contains("需要验证")||
            ex.Message.StartsWith("站点要求验证",StringComparison.Ordinal)||ex.Message.StartsWith("站点要求滑块验证",StringComparison.Ordinal))){
            PauseWatchHost(url.IdnHost);
            throw;
        }catch(OperationCanceledException)when(!token.IsCancellationRequested){
            throw new TimeoutException("原站详情或播放页超时，未生成附件。");
        }
    }
}
