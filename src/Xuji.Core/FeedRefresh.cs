using System.Net;
using System.Text;
using System.Xml;

namespace Xuji.Core;

public sealed partial class Store {
    // Single user-authorized operation. No scheduler, credential store, cookies or automatic retries.
    public Task<FeedReport> RefreshFeedAsync(string source,string show,int season,Uri url,bool authorized,CancellationToken token=default){
        token.ThrowIfCancellationRequested();
        if(!string.Equals(Path.GetFullPath(db.DataSource),Path.GetFullPath(RuntimePaths.Database),StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("仅限本机序集预览库。");
        return RefreshWatchedFeedCore(source,show,season,url,authorized,FeedTransport(),token);
    }

    public Task<FeedReport> RefreshDetailAsync(string source,string show,int season,Uri url,bool authorized,CancellationToken token=default){
        token.ThrowIfCancellationRequested();
        if(!string.Equals(Path.GetFullPath(db.DataSource),Path.GetFullPath(RuntimePaths.Database),StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("仅限本机序集预览库。");
        return RefreshWatchedFeedCore(source,show,season,url,authorized,FeedTransport(),token,detail:true);
    }

    // Stateless transport/parser seam used by the existing malformed-response tests.
    internal Task<FeedReport> RefreshFeedCore(string source,string show,int season,Uri url,bool authorized,
        HttpMessageHandler transport,CancellationToken token=default,TimeSpan? timeout=null,bool detail=false)=>
        ReadFeedResponse(source,show,season,url,authorized,transport,token,timeout,detail,null);

    internal Task<FeedReport> RefreshWatchedFeedCore(string source,string show,int season,Uri url,bool authorized,
        HttpMessageHandler transport,CancellationToken token=default,bool detail=false,TimeProvider? clock=null)=>
        ReadFeedResponse(source,show,season,url,authorized,transport,token,null,detail,clock??TimeProvider.System);

    static void ValidateFeedAddress(string source,string show,int season,Uri url){
        if(string.IsNullOrWhiteSpace(source)||source.Length>64||source.Any(c=>!char.IsAsciiLetterOrDigit(c)&&c!='-'&&c!='_')||
            string.IsNullOrWhiteSpace(show)||show.Length>64||!show.All(char.IsAsciiLetterOrDigit)||season is <1 or >9999)
            throw new ArgumentException("来源代号、番剧 ID 或季号无效。");
        if(url==null||!url.IsAbsoluteUri||url.Scheme!=Uri.UriSchemeHttps||!url.IsDefaultPort||url.UserInfo!=""||
           url.HostNameType!=UriHostNameType.Dns||!url.Host.Contains('.')||url.Host.EndsWith('.')||url.IsLoopback||
           url.OriginalString.Length>2048||url.OriginalString.IndexOfAny(['@','?','#','\\'])>=0||
           url.OriginalString.Any(c=>char.IsControl(c)||char.IsWhiteSpace(c))||
           new[]{".localhost",".internal",".local",".lan",".home.arpa"}.Any(s=>url.Host.EndsWith(s,StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("订阅仅接受公开 HTTPS 域名、标准端口、无凭据且无查询参数的网址。");
    }
    async Task<FeedReport> ReadFeedResponse(string source,string show,int season,Uri url,bool authorized,
        HttpMessageHandler transport,CancellationToken token,TimeSpan? timeout,bool detail,TimeProvider? clock,
        Action? verify=null,Func<FeedReport,CancellationToken,FeedReport>? save=null){
        using var http=new HttpClient(transport){Timeout=Timeout.InfiniteTimeSpan};
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(timeout??TimeSpan.FromSeconds(25));
        var ct=budget.Token;
        ct.ThrowIfCancellationRequested();
        if(!authorized)throw new InvalidOperationException("需要明确授权本次订阅读取。");
        ValidateFeedAddress(source,show,season,url);

        var control=Control();
        void Guard(){
            ct.ThrowIfCancellationRequested();
            verify?.Invoke();
            if(control.Intent!="simulation"||Control()!=control||!Dispatch().Receive||!CanRunScope("preparation",show)||
                !Shows().Any(x=>x.Id==show&&x.Tracking))
                throw new InvalidOperationException("队列非运行态、代次变化、准备范围暂停或未开启追踪。");
        }
        Guard();
        var host=url.IdnHost.ToLowerInvariant();
        var scope=FeedKey(new{source,show,season,detail,url=url.AbsoluteUri});
        string? ticket=null;
        if(clock!=null){
            var visit=BeginFeedVisit(host,scope,clock,Guard);
            if(visit.Refused!=null)return visit.Refused;
            ticket=visit.Ticket;
        }
        Guard();
        using var request=new HttpRequestMessage(HttpMethod.Get,url);
        request.Headers.Accept.ParseAdd(detail?"text/html":"application/rss+xml, application/atom+xml, application/xml, text/xml");
        using var response=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct).ConfigureAwait(false);
        Guard();
        if(response.RequestMessage?.RequestUri is Uri actual&&actual!=url||(int)response.StatusCode is >=300 and <400)
            throw new InvalidDataException("订阅重定向未跟随，请核对最终地址。");
        FeedReport Pause(string reason){
            var now=clock!.GetUtcNow();
            var due=now.AddMinutes(reason.Contains("限流")?30:15);
            var retry=response.Headers.RetryAfter;
            if(retry?.Date is {} date&&date>due)due=date;
            if(retry?.Delta is {} delay&&delay>due-now)
                due=delay>=DateTimeOffset.MaxValue-now?DateTimeOffset.MaxValue:now+delay;
            return SuspendFeed(host,source,scope,reason,now,due,Guard);
        }
        if(clock!=null){
            var code=(int)response.StatusCode;
            string? failure=code switch{
                401=>"登录失效或需要登录",403=>"拒绝访问",429 or 456=>"站点限流",
                503 when response.Headers.RetryAfter!=null=>"服务暂不可用",_=>null};
            if(failure!=null)return Pause($"HTTP {code} · {failure}");
        }
        if((int)response.StatusCode is 401 or 403 or 429 or 456)
            return new("blocked",(int)response.StatusCode is 429 or 456?"站点限流，已停止。":"订阅要求登录或拒绝访问，已停止。","",0,[]);
        if(response.StatusCode!=HttpStatusCode.OK)throw new InvalidDataException($"订阅未返回完整内容（HTTP {(int)response.StatusCode}）。");
        var headers=response.Content.Headers;
        const int limit=4*1024*1024;
        if(headers.ContentLength is <=0 or >limit||headers.ContentRange!=null||headers.ContentEncoding.Count!=0)
            throw new InvalidDataException("只接受未压缩、不分段、不超过 4 MiB 的订阅。");
        var possibleChallenge=clock!=null&&!detail&&string.Equals(headers.ContentType?.MediaType,"text/html",StringComparison.OrdinalIgnoreCase);
        if(!possibleChallenge&&(detail?!string.Equals(headers.ContentType?.MediaType,"text/html",StringComparison.OrdinalIgnoreCase):
            headers.ContentType?.MediaType?.ToLowerInvariant() is not ("application/rss+xml" or "application/atom+xml" or "text/xml" or "application/xml")))
            throw new InvalidDataException("响应格式与请求的页面或订阅类型不符。");
        if(headers.ContentType?.CharSet is string charset&&!charset.Trim('"').Equals("utf-8",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("仅接受 UTF-8 订阅。");
        await using var stream=await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var bytes=new MemoryStream();
        byte[] buffer=new byte[32768];
        while(true){
            ct.ThrowIfCancellationRequested();
            int got=await stream.ReadAsync(buffer.AsMemory(),ct).ConfigureAwait(false);
            if(got==0)break;
            if(bytes.Length+got>limit)throw new InvalidDataException("订阅正文超过 4 MiB，已中止。");
            bytes.Write(buffer,0,got);
        }
        if(bytes.Length==0||headers.ContentLength is long size&&bytes.Length!=size)
            throw new InvalidDataException("订阅内容为空或传输不完整。");
        string content;
        try{content=new UTF8Encoding(false,true).GetString(bytes.GetBuffer(),0,(int)bytes.Length).TrimStart('\uFEFF');}
        catch(DecoderFallbackException){throw new InvalidDataException("订阅不是有效 UTF-8。");}
        FeedReport Record(){
            Guard();
            if(clock!=null){
                if(!FeedVisitCurrent(host,ticket))return HoldNotice("复核期间分站状态变化，请刷新。");
                var parsed=FeedMonitor.Parse(source,show,season,content,!detail,ct);
                if(parsed.Status=="blocked"){
                    if(!parsed.Reason.Contains("订阅未确认授权"))return Pause(parsed.Reason);
                    return parsed;
                }
                if(ticket!=null&&(parsed.Status!="ok"||parsed.Entries.Length==0))
                    return HoldNotice("原始响应不完整，分站继续暂停。"+parsed.Reason);
                if(save!=null){
                    if(ticket!=null)throw new InvalidOperationException("自动刷新不处理人工复核。");
                    return save(parsed,ct);
                }
                return CommitFeedVisit(host,ticket,source,show,season,parsed,Guard,ct);
            }
            return ImportFeedSnapshot(source,show,season,content,!detail,ct);
        }
        if(detail)return Record();
        if(clock!=null&&(possibleChallenge||content.TrimStart().StartsWith("<html",StringComparison.OrdinalIgnoreCase))){
            var notice=FeedMonitor.Parse(source,show,season,content,false,ct);
            if(notice.Status=="blocked"&&!notice.Reason.Contains("订阅未确认授权"))return Pause(notice.Reason);
            if(content.Contains("请登录"))return Pause("页面要求登录");
            throw new InvalidDataException("响应不是可用的订阅。");
        }
        // Never treat an HTML sign-in page as an authorized XML feed.
        try{
            using var xml=XmlReader.Create(new StringReader(content),new XmlReaderSettings{
                DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=limit
            });
            if(xml.Read()&&xml.NodeType==XmlNodeType.XmlDeclaration&&xml.GetAttribute("encoding") is string encoding&&
                !encoding.Equals("utf-8",StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("订阅 XML 编码声明不是 UTF-8。");
            if(xml.MoveToContent()!=XmlNodeType.Element||
                !(xml.LocalName=="rss"&&xml.NamespaceURI==""||xml.LocalName=="feed"&&xml.NamespaceURI=="http://www.w3.org/2005/Atom"))
                throw new InvalidDataException("响应根节点不是 RSS / Atom。");
        }catch(XmlException){throw new InvalidDataException("订阅头部不完整，或包含禁止的 DTD。");}
        return Record();
    }
}
