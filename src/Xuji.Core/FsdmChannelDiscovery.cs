using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Xuji.Core;

public sealed partial class Store {
    // Exactly one public work page. Never follow a discovered address during discovery.
    public Task<Uri> DiscoverFsdmChannelAsync(FsdmFeedTarget target,CancellationToken token=default)=>
        DiscoverFsdmChannelCore(target,PublicCatalogTransport(),token);

    internal async Task<Uri> DiscoverFsdmChannelCore(FsdmFeedTarget target,HttpMessageHandler transport,CancellationToken token=default){
        using var client=new HttpClient(transport){Timeout=Timeout.InfiniteTimeSpan};
        var control=Control();
        void ValidateTarget(){
            token.ThrowIfCancellationRequested();
            if(Control()!=control||FsdmSubscriptionTarget(target.Hit.Show,target.Subject)!=target)
                throw new InvalidOperationException("名单、授权或绑定已变化，请重新打开原站订阅。");
        }
        ValidateTarget();
        var (page,_)=PublicDetail(target.Hit);
        using var cts=CancellationTokenSource.CreateLinkedTokenSource(token);
        cts.CancelAfter(TimeSpan.FromSeconds(12));
        try{
            // Marshal store access back to the owning dialog; its Closed event cancels the
            // request before that connection can be disposed. Only parse inert text off-thread.
            var html=await ReadLookupAsync(client,page,false,cts.Token);
            ValidateTarget();
            var result=await Task.Run(()=>ReadFsdmChannel(target.Hit,html),cts.Token);
            ValidateTarget();
            return result;
        }catch(OperationCanceledException)when(!token.IsCancellationRequested){
            throw new TimeoutException("读取作品页超时，未重试。");
        }
    }

    internal static Uri ReadFsdmChannel(SourceCandidate hit,string html){
        var (page,work)=PublicDetail(hit);
        if(hit.Source!="FSDM"||page.IdnHost!=FsdmHost||hit.Verdict!="精确"||
            string.IsNullOrWhiteSpace(html)||Encoding.UTF8.GetByteCount(html)>4*1024*1024)
            throw new InvalidDataException("缺少有效的原站作品页。");
        RejectVerificationPage(html);
        var tree=AnimeFlowProfiles.HtmlTree(html);
        var heads=tree.Descendants("head").Take(2).ToArray();
        var headings=tree.Descendants("h1").Take(2).ToArray();
        static string Text(string text)=>text.Trim().Normalize(NormalizationForm.FormKC);
        static string Attr(XElement node,string name)=>(string?)node.Attribute(name)??"";
        static bool Rel(XElement node,string name)=>Attr(node,"rel").Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries)
            .Contains(name,StringComparer.OrdinalIgnoreCase);
        if(heads.Length!=1||heads[0].Ancestors().Any(a=>a.Name.LocalName is not ("document" or "html"))||
           headings.Length!=1||headings[0].Ancestors().Any(a=>a.Name.LocalName is "head" or "template" or "noscript" or "svg")||
           Text(headings[0].Value)!=Text(hit.Title))
            throw new InvalidDataException("作品页缺少唯一匹配的标题，可能只返回脚本。未执行脚本或猜测频道。");
        if(tree.Descendants("base").Any()||tree.Descendants("meta").Any(m=>Attr(m,"http-equiv").Trim().Equals("refresh",StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("作品页声明了基础地址或跳转，未跟随。");
        // The shared inert HTML reader keeps the first copy of each attribute. A duplicate
        // href/type/rel/title on a link cannot be used as unambiguous discovery evidence.
        foreach(Match raw in Regex.Matches(html,@"<link\b[^>]*>",RegexOptions.IgnoreCase|RegexOptions.NonBacktracking)){
            var attributes=Regex.Matches(raw.Value,@"\s+(href|type|rel|title)\s*=",RegexOptions.IgnoreCase|RegexOptions.NonBacktracking);
            if(attributes.Select(a=>a.Groups[1].Value).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=attributes.Count)
                throw new InvalidDataException("作品页含重复的链接属性，无法确认订阅地址。");
        }
        var links=heads[0].Elements("link").ToArray();
        var canonical=links.Where(l=>Rel(l,"canonical")).ToArray();
        if(canonical.Length>1||canonical.Length==1&&(!Uri.TryCreate(page,Attr(canonical[0],"href"),out var id)||
           id.AbsoluteUri!=page.AbsoluteUri||string.IsNullOrWhiteSpace(Attr(canonical[0],"href"))))
            throw new InvalidDataException("作品页标准地址与已选编号不一致。");
        Uri? found=null;
        string? format=null;
        foreach(var node in links.Where(l=>Rel(l,"alternate"))){
            var type=Attr(node,"type").Trim().ToLowerInvariant();
            if(type is not ("application/rss+xml" or "application/atom+xml"))continue;
            var href=Attr(node,"href");
            if(href.Length is 0 or >2048||href.Any(c=>char.IsWhiteSpace(c)||char.IsControl(c))||
               href.IndexOfAny(['%','?','#','@','\\'])>=0||href.StartsWith("//",StringComparison.Ordinal)||
               href.Split('/').Contains("..")||!Uri.TryCreate(page,href,out var channel)||
               channel.IdnHost!=page.IdnHost||channel.Scheme!=Uri.UriSchemeHttps||!channel.IsDefaultPort||
               !Regex.IsMatch(channel.AbsolutePath,@"\A/[A-Za-z0-9/_.~-]+\z",RegexOptions.NonBacktracking))
                throw new InvalidDataException("订阅声明不是原站公开 HTTPS 地址，未跟随。");
            ValidateFeedAddress("FSDM",hit.Show,hit.Season,channel);
            // An ID must be its own segment or the entire file stem, not a substring.
            var path=channel.AbsolutePath.TrimEnd('/').Split('/');
            string stem=Path.GetFileNameWithoutExtension(path[^1]);
            var tied=path[^1]==work||stem==work||path.Length>2&&path[^2]==work&&
                stem.ToLowerInvariant() is "rss" or "atom" or "feed" or "index";
            if(!tied||
               path.Any(p=>p.Equals("voddetail",StringComparison.OrdinalIgnoreCase)||p.Equals("vodplay",StringComparison.OrdinalIgnoreCase))||
               Path.GetExtension(path[^1]).ToLowerInvariant() is not ("" or ".rss" or ".atom" or ".xml"))
                throw new InvalidDataException("频道未明确对应本作品编号，不能采用全站或其他作品的频道。");
            var label=Text(Attr(node,"title"));
            if(label!=""&&label!=Text(hit.Title))
                throw new InvalidDataException("频道声明的标题与本作品不一致。");
            if(found!=null&&(found!=channel||format!=type))
                throw new InvalidDataException("作品页声明了多个不同频道，未自动选择。");
            found=channel;format=type;
        }
        return found??throw new InvalidDataException("作品页未声明可核实的 RSS / Atom 频道。可手动填写站点提供的公开地址。");
    }
}
