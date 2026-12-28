using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Xuji.Core;

// Read-only subset of Animeko's web-selector format. Network access, title
// selection and permission checks belong to the caller. No dynamic regex,
// script, headers, base tags, media URL or playback parameters are evaluated.
internal static class AnimekoSelectors {
    const int MaxBody=4*1024*1024,MaxHits=512,MaxChannels=128,MaxEpisodes=10000;
    const RegexOptions Safe=RegexOptions.NonBacktracking|RegexOptions.CultureInvariant;
    sealed record Step(string Tag,string Id,string[] Classes,bool First,bool Child,string? Href,string Op);
    sealed record Plan(Uri Search,Uri Detail,Step[] Names,Step[] Links,bool Shorter,string[]? JsonList,
        string JsonName,string JsonLink,string Template,Step[] Channels,Step[] Lists,Step[] EpisodeNames,
        Step[] EpisodeLinks,string Channel,bool FirstTabOnly,bool DiliGroups);
    static readonly Regex Token=new("""
        \A(?<tag>[A-Za-z][\w-]{0,62})?(?<fields>(?:[.#][A-Za-z0-9_-]+)*)(?<first>:first-child)?(?:\[href(?:(?<op>[*^])=(?<value>['"]?[A-Za-z0-9_./#-]+['"]?))?\])?\z
        """,Safe);
    static readonly Regex Path=new(@"\A/[a-zA-Z0-9_~./-]{1,512}\z",Safe);
    static readonly Regex Value=new(@"\A[a-zA-Z0-9_-]{1,96}\z",Safe);
    static readonly Regex Spacing=new(@"\s+",Safe);
    static readonly Regex LabelSuffix=new(@"\A(?:第\s*([0-9]{1,5})\s*[集话話]|(?:EP(?:ISODE)?\.?\s*|#)([0-9]{1,5}))(?:\z|[\s:：·-])",Safe|RegexOptions.IgnoreCase);
    static readonly Regex Work=new(@"\A/(?:voddetail/|detail/|anime/|vod-detail/|index\.php/vod/detail/id/)([0-9]{1,18})(?:/|\.html)?\z",Safe);
    static readonly Regex Player=new(@"\A/(?:vodplay/|play/|index\.php/vod/play/id/|anime/)([0-9]{1,18})(?:-|/)",Safe);
    static InvalidDataException Invalid()=>new("Animeko 订阅格式、站点或选择器不受支持。");
    static string Field(JsonElement obj,string field,int max=512){
        if(obj.ValueKind!=JsonValueKind.Object)throw Invalid();
        if(!obj.TryGetProperty(field,out var value)||value.ValueKind==JsonValueKind.Null)return "";
        if(value.ValueKind!=JsonValueKind.String||value.GetString() is not {} text||
            text.Length>max||text.Any(char.IsControl))throw Invalid();
        return text.Trim();
    }
    static JsonElement Child(JsonElement obj,string field)=>obj.ValueKind==JsonValueKind.Object&&
        obj.TryGetProperty(field,out var value)&&value.ValueKind==JsonValueKind.Object?value:throw Invalid();
    static bool Web(Uri? uri)=>uri is {IsAbsoluteUri:true,Scheme:"https",IsDefaultPort:true,IsLoopback:false,HostNameType:UriHostNameType.Dns,
        UserInfo:"",Fragment:""}&&uri.IdnHost.Contains('.')&&!uri.IdnHost.EndsWith('.')&&
        !uri.IdnHost.EndsWith(".localhost",StringComparison.Ordinal)&&!uri.IdnHost.EndsWith(".local",StringComparison.Ordinal)&&
        !uri.IdnHost.EndsWith(".internal",StringComparison.Ordinal)&&!uri.IdnHost.EndsWith(".lan",StringComparison.Ordinal)&&
        !uri.OriginalString.Contains('\\')&&!uri.OriginalString.Any(char.IsControl);
    static bool Origin(Uri expected,Uri actual)=>Web(actual)&&expected.IdnHost==actual.IdnHost;
    static bool SafePath(Uri uri)=>uri.Query==""&&Path.IsMatch(uri.AbsolutePath)&&!uri.AbsolutePath.Contains("//",StringComparison.Ordinal);
    static Uri? Page(Uri basis,string? raw){
        if(string.IsNullOrWhiteSpace(raw)||raw.Length>1024||raw.StartsWith("//",StringComparison.Ordinal)||
            raw.Contains("..",StringComparison.Ordinal)||raw.IndexOfAny(['%','?','#','\\'])>=0||raw.Any(char.IsControl)||
            !Uri.TryCreate(basis,raw.Trim(),out var target)||!Origin(basis,target)||!SafePath(target))return null;
        return target;
    }
    static Step[] Css(string text){
        if(text.Length==0)throw Invalid();
        var steps=new List<Step>();
        for(int i=0;i<text.Length;){
            if(steps.Count>=16)throw Invalid();
            bool child=text[i]=='>';
            if(child){
                if(steps.Count==0)throw Invalid();
                i++;while(i<text.Length&&char.IsWhiteSpace(text[i]))i++;
            }
            int start=i;
            while(i<text.Length&&text[i]!='>'&&!char.IsWhiteSpace(text[i]))i++;
            if(start==i)throw Invalid();
            var atom=text[start..i];
            var match=Token.Match(atom);
            if(!match.Success)throw Invalid();
            string id="";
            var classes=new List<string>();
            foreach(Match field in Regex.Matches(match.Groups["fields"].Value,@"[.#][a-zA-Z0-9_-]+",Safe)){
                string token=field.Value[1..];
                if(field.Value[0]=='.')classes.Add(token);
                else if(id=="")id=token;
                else throw Invalid();
            }
            if(classes.Count>8)throw Invalid();
            string? href=atom.Contains("[href",StringComparison.Ordinal)?match.Groups["value"].Value:null;
            if(href is {Length:>0}&&(href[0] is '\'' or '"'||href[^1] is '\'' or '"')){
                if(href[0]!=href[^1])throw Invalid();
                href=href[1..^1];
            }
            steps.Add(new(match.Groups["tag"].Value.ToLowerInvariant(),id,classes.ToArray(),match.Groups["first"].Success,
                child,href,match.Groups["op"].Value));
            while(i<text.Length&&char.IsWhiteSpace(text[i]))i++;
        }
        return steps.ToArray();
    }
    static bool Matches(XElement e,Step step){
        if(step.Tag!=""&&e.Name.LocalName!=step.Tag||step.Id!=""&&(string?)e.Attribute("id")!=step.Id||
            step.First&&e.Parent?.Elements().FirstOrDefault()!=e)return false;
        if(step.Href!=null){
            var href=(string?)e.Attribute("href");
            if(href==null||step.Op=="^"&&!href.StartsWith(step.Href,StringComparison.Ordinal)||
                step.Op=="*"&&!href.Contains(step.Href,StringComparison.Ordinal))return false;
        }
        if(step.Classes.Length==0)return true;
        if(e.Attribute("class")?.Value is not {Length:>0 and <=2048} raw)return false;
        var classes=raw.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
        return step.Classes.All(c=>classes.Contains(c,StringComparer.Ordinal));
    }
    // Track matched selector prefixes on the current branch. Repeated
    // ancestors never trigger recursive backtracking over the same subtree.
    sealed class Reader {
        int remaining=550000;
        internal XElement[] Select(XElement scope,Step[] steps,int limit){
            var result=new List<XElement>();
            void Walk(XElement e,int parent,int ancestors){
                if(--remaining<0)throw Invalid();
                int own=0;
                for(int i=0;i<steps.Length;i++){
                    var step=steps[i];
                    if(i!=0&&((step.Child?parent:ancestors)&(1<<(i-1)))==0)continue;
                    if(Matches(e,step))own|=1<<i;
                }
                if((own&(1<<(steps.Length-1)))!=0){
                    if(result.Count>=limit)throw Invalid();
                    result.Add(e);
                }
                foreach(var next in e.Elements())Walk(next,own,ancestors|own);
            }
            Walk(scope,0,0);
            return result.ToArray();
        }
    }
    static (string[] List,string Name,string Link) JsonFields(string names,string links)=>(names,links) switch{
        ("$.list[*].name","$.list[*].id") or ("$.list[*]['name']","$.list[*]['id']")=>(["list"],"name","id"),
        ("$.info.rows[*].vod_name","$.info.rows[*].vod_id")=>(["info","rows"],"vod_name","vod_id"),
        _=>throw Invalid()
    };
    static Plan Parse(JsonElement config){
        string template=Field(config,"searchUrl",2048);
        if(template.Split("{keyword}").Length!=2||
            !Uri.TryCreate(template.Replace("{keyword}","xuji"),UriKind.Absolute,out var search)||!Web(search))throw Invalid();
        var root=new Uri(search.GetLeftPart(UriPartial.Authority)+"/");
        var raw=Field(config,"rawBaseUrl",2048);
        if(raw!=""&&(!Uri.TryCreate(raw,UriKind.Absolute,out root)||!Web(root)||root.AbsolutePath!="/"||root.Query!=""||
            !Origin(search,root)&&!(search.IdnHost=="m3u8.girigirilove.com"&&root.IdnHost=="bg.girigirilove.com")))throw Invalid();
        string type=Field(config,"subjectFormatId");
        var subject=Child(config,type switch{
            "a"=>"selectorSubjectFormatA","indexed"=>"selectorSubjectFormatIndexed",
            "json-path-indexed"=>"selectorSubjectFormatJsonPathIndexed",_=>throw Invalid()});
        bool shorter=subject.TryGetProperty("preferShorterName",out var prefer)&&prefer.ValueKind==JsonValueKind.True;
        Step[] names=[],links=[];
        string[]? list=null;
        string name="",link="",format="";
        if(type=="json-path-indexed"){
            (list,name,link)=JsonFields(Field(subject,"selectNames"),Field(subject,"selectLinks"));
            format=Field(subject,"linkTemplate");
            if(!format.StartsWith('/')||format.Split("{value}").Length!=2||Page(root,format.Replace("{value}","1"))==null)throw Invalid();
        }else{
            names=Css(Field(subject,type=="a"?"selectLists":"selectNames"));
            if(type=="indexed")links=Css(Field(subject,"selectLinks"));
        }
        bool grouped=Field(config,"channelFormatId") switch{"index-grouped"=>true,"no-channel"=>false,_=>throw Invalid()};
        var channel=Child(config,grouped?"selectorChannelFormatFlattened":"selectorChannelFormatNoChannel");
        var epLinks=Field(channel,grouped?"selectEpisodeLinksFromList":"selectEpisodeLinks");
        string channels=grouped?Field(channel,"selectChannelNames"):"",lists=grouped?Field(channel,"selectEpisodeLists"):"";
        return new(search,root,names,links,shorter,list,name,link,format,
            grouped?Css(channels):[],grouped?Css(lists):[],
            Css(Field(channel,grouped?"selectEpisodesFromList":"selectEpisodes")),epLinks==""?[]:Css(epLinks),
            Field(channel,"matchChannelName"),
            root.IdnHost=="www.mutefun.tv"&&channels=="#y-playList .module-tab-item:first-child span"&&lists==".module-play-list-content",
            root.IdnHost=="dilidili.io"&&channels=="span.pk_time"&&lists=="ul.clear");
    }
    internal static bool Supported(JsonElement config){
        try{_ = Parse(config);return true;}
        catch(Exception ex)when(ex is InvalidDataException or ArgumentException or FormatException or JsonException or InvalidOperationException){return false;}
    }
    static void CheckBody(string response){
        if(string.IsNullOrWhiteSpace(response)||response.Length>MaxBody||Encoding.UTF8.GetByteCount(response)>MaxBody)throw Invalid();
    }
    static string Clean(string? label,int max=512){
        if(string.IsNullOrWhiteSpace(label)||label.Length>max*3)return "";
        var text=Spacing.Replace(label," ").Trim();
        return text.Length>max||text.Any(c=>char.IsControl(c)||char.GetUnicodeCategory(c)==System.Globalization.UnicodeCategory.Format)?"":text;
    }
    static string Name(XElement e,bool shorter){
        string value=Clean(e.Value),title=Clean((string?)e.Attribute("title"));
        if(value==""||value is "详情" or "立即播放" or "播放")return title;
        return shorter&&title.Length>0&&title.Length<value.Length&&value.Contains(title,StringComparison.Ordinal)?title:value;
    }
    internal static AnimeSearchHit[] Search(JsonElement config,Uri searchUrl,string response){
        var plan=Parse(config);
        if(!Origin(plan.Search,searchUrl))throw Invalid();
        CheckBody(response);
        var hits=new List<AnimeSearchHit>();
        void Add(string title,string? raw){
            if(title!=""&&Page(plan.Detail,raw) is {} page&&page!=searchUrl)
                hits.Add(new(title,page.AbsoluteUri));
        }
        if(plan.JsonList!=null){
            try{
                using var doc=JsonDocument.Parse(response.TrimStart('\uFEFF'),new JsonDocumentOptions{MaxDepth=32,AllowDuplicateProperties=false});
                var rows=doc.RootElement;
                foreach(var step in plan.JsonList)
                    if(rows.ValueKind!=JsonValueKind.Object||!rows.TryGetProperty(step,out rows))return [];
                if(rows.ValueKind!=JsonValueKind.Array||rows.GetArrayLength()>MaxHits)throw Invalid();
                foreach(var row in rows.EnumerateArray()){
                    // Pull title and identifier from the same object. Missing
                    // fields must never shift a link onto a neighbouring title.
                    if(row.ValueKind!=JsonValueKind.Object||!row.TryGetProperty(plan.JsonName,out var label)||label.ValueKind!=JsonValueKind.String||
                        !row.TryGetProperty(plan.JsonLink,out var id)||id.ValueKind is not (JsonValueKind.String or JsonValueKind.Number))continue;
                    if(id.ValueKind==JsonValueKind.Number&&(!id.TryGetInt64(out var n)||n<1))continue;
                    string value=id.ToString();
                    if(Value.IsMatch(value)&&value!="0"&&value[0]!='-')Add(Clean(label.GetString()),plan.Template.Replace("{value}",value));
                }
            }catch(JsonException){throw Invalid();}
        }else{
            var tree=AnimeFlowProfiles.HtmlTree(response);
            var reader=new Reader();
            var names=reader.Select(tree,plan.Names,MaxHits);
            var links=plan.Links.Length==0?names:reader.Select(tree,plan.Links,MaxHits);
            if(names.Length!=links.Length)throw Invalid();
            for(int i=0;i<names.Length;i++)Add(Name(names[i],plan.Shorter),(string?)links[i].Attribute("href"));
        }
        return hits.Distinct().GroupBy(x=>x.Link,StringComparer.Ordinal).Where(group=>group.Count()==1).Select(group=>group.First()).ToArray();
    }
    static int Episode(XElement e){
        int found=0;
        foreach(string? raw in new[]{e.Value,(string?)e.Attribute("title"),(string?)e.Attribute("aria-label"),
            string.Concat(e.Nodes().OfType<XText>().Select(x=>x.Value))}){
            if(raw==null||raw.Length>256)continue;
            string text=raw.Trim().Normalize(NormalizationForm.FormKC);
            int n=FlowDetails.Number(text);
            if(n==0&&text.StartsWith('第'))n=FlowDetails.Number(text[1..].Trim());
            if(n==0&&LabelSuffix.Match(text) is {Success:true} match)
                int.TryParse(match.Groups[1].Success?match.Groups[1].Value:match.Groups[2].Value,out n);
            if(n<=0)continue;
            if(found!=0&&found!=n)throw Invalid();
            found=n;
        }
        return found;
    }
    static string Channel(XElement e,string hint,int count){
        string text=Clean(e.Value,96).TrimStart('\ue62f').Trim();
        if(text=="")text=Clean((string?)e.Attribute("title"),64);
        // Only these two literal channel filters are used by the subscription.
        // Never feed a downloaded expression to a regex or a scripting engine.
        if(hint=="(.*蓝光.*)"&&!text.Contains("蓝光")||hint=="(.*超清.*)"&&!text.Contains("超清"))return "";
        string suffix=count.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if(hint.Contains(@"\d",StringComparison.Ordinal)&&text.Length>suffix.Length&&text.EndsWith(suffix,StringComparison.Ordinal)&&
            !char.IsDigit(text[^(suffix.Length+1)])&&!text.StartsWith("线路",StringComparison.Ordinal))
            text=text[..^suffix.Length].Trim();
        return Clean(text,64);
    }
    // Reuse the user's existing per-provider line exclusions, including
    // canonical host changes. Do not register any new playback association.
    static string[] LineOwners(Uri page){
        string host=page.IdnHost switch{
            "bg.girigirilove.com"=>"ani.girigirilove.com",
            "www.dcc3.com" or "dcc3.com"=>"www.880nnn.com",
            _=>page.IdnHost
        };
        static string Bare(string name)=>name.StartsWith("www.",StringComparison.Ordinal)?name[4..]:name;
        return AnimeFlowProfiles.UpstreamLayouts.Values.Where(x=>Uri.TryCreate(x.BaseUrl,UriKind.Absolute,out var baseUrl)&&
            Bare(baseUrl.IdnHost)==Bare(host)).Select(x=>Store.FlowId(x.Name)).ToArray();
    }
    static XElement[] EpisodeGroups(Plan plan,XElement tree,Reader reader,XElement[] channels){
        if(plan.Lists.Length==0)return [tree];
        var groups=reader.Select(tree,plan.Lists,MaxChannels);
        // The Dili carousel shares the broad "clear" class with the episode
        // list. It is not a channel, even when only the carousel is present.
        if(plan.DiliGroups)groups=groups.Where(g=>!((string?)g.Attribute("class")??"")
            .Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries).Contains("m_pic",StringComparer.Ordinal)).ToArray();
        if(!plan.FirstTabOnly||channels.Length==0&&groups.Length==0)
            return channels.Length==groups.Length?groups:throw Invalid();
        // The 2k subscription chooses the first tab only while the lists include
        // the app tab too. Require a complete one-to-one set of sibling tabs
        // before selecting its first list. Never pair arbitrary unequal lists.
        if(channels.Length==1&&groups.Length>0){
            var steps=plan.Channels.ToArray();
            steps[1]=steps[1] with{First=false};
            var labels=reader.Select(tree,steps,MaxChannels);
            if(labels.Length!=groups.Length||labels[0]!=channels[0])throw Invalid();
            if(groups.Length==1)return groups;
            if(labels[0].Parent?.Parent is {} tabs&&(string?)tabs.Attribute("id")=="y-playList"&&
               labels.All(e=>e.Parent?.Parent==tabs)&&labels.Select(e=>e.Parent).Distinct().Count()==labels.Length&&
               groups[0].Parent?.Parent?.Parent is {} section&&tabs.Ancestors().Contains(section)&&
               groups.All(e=>e.Parent?.Parent?.Parent==section))return [groups[0]];
        }
        throw Invalid();
    }
    static bool SameDiliEpisode(Uri detail,Uri page,int number){
        var path=detail.AbsolutePath.TrimEnd('/');
        if(!path.StartsWith("/anime/",StringComparison.Ordinal))return false;
        var name=path[7..];
        if(name.Length==0||name.Contains('/'))return false;
        var prefix="/watch/"+name+"-ep";
        var player=page.AbsolutePath.TrimEnd('/');
        if(!player.StartsWith(prefix,StringComparison.Ordinal))return false;
        var suffix=player[prefix.Length..];
        return suffix.Length is >0 and <=5&&suffix.All(char.IsAsciiDigit)&&int.TryParse(suffix,out int ep)&&ep==number;
    }
    internal static EpisodeLine[] Episodes(JsonElement config,Uri detailUrl,string response,
        Action<string,int,Uri>? matchedPage=null){
        var plan=Parse(config);
        if(!Origin(plan.Detail,detailUrl)||!SafePath(detailUrl))throw Invalid();
        CheckBody(response);
        var tree=AnimeFlowProfiles.HtmlTree(response);
        var reader=new Reader();
        var channels=plan.Channels.Length==0?[]:reader.Select(tree,plan.Channels,MaxChannels);
        var groups=EpisodeGroups(plan,tree,reader,channels);
        var result=new List<EpisodeLine>();
        var owners=LineOwners(detailUrl);
        var work=Work.Match(detailUrl.AbsolutePath);
        for(int i=0;i<groups.Length;i++){
            var names=reader.Select(groups[i],plan.EpisodeNames,MaxEpisodes);
            var links=plan.EpisodeLinks.Length==0?names:reader.Select(groups[i],plan.EpisodeLinks,MaxEpisodes);
            if(links.Length!=names.Length)throw Invalid();
            string line=channels.Length==0?"默认线路":Channel(channels[i],plan.Channel,names.Length);
            if(line.Length==0||owners.Any(id=>PlaybackLineBlocklist.Listed(id,line)))continue;
            var entries=new Dictionary<Uri,int>();
            for(int j=0;j<names.Length;j++){
                if(Page(detailUrl,(string?)links[j].Attribute("href")) is not {} page||page==detailUrl)continue;
                if(work.Success&&Player.Match(page.AbsolutePath) is {Success:true} play&&play.Groups[1].Value!=work.Groups[1].Value)continue;
                if(PlaybackLineBlocklist.Listed(page))continue;
                int number=Episode(names[j]);
                if(number==0||plan.DiliGroups&&!SameDiliEpisode(detailUrl,page,number))continue;
                if(entries.TryGetValue(page,out int old)&&old!=number)throw Invalid();
                entries[page]=number;
                matchedPage?.Invoke(line,number,page);
            }
            int[] numbers=entries.Values.Distinct().Order().ToArray();
            if(numbers.Length==0)continue;
            if(result.Any(x=>x.Name.Equals(line,StringComparison.OrdinalIgnoreCase)))throw Invalid();
            result.Add(new(line,numbers));
        }
        return result.ToArray();
    }
}
