using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Xuji.Core;

public sealed partial class Store {
    internal static bool UsesBangumiCatalog(string provider)=>provider is "次元城" or "milimili";
    // The work identifier is the only part taken from the bound result. Do not resolve
    // any links on the returned page, and never turn a chapter label into media.
    internal static (Uri Url,string Work) PublicDetail(SourceCandidate hit){
        if(AnimeFlowProfiles.HasApiChapters(hit.Provider)){
            if(hit.Source!=FlowId(hit.Provider)||!AnimeFlowProfiles.UpstreamLayouts.TryGetValue(hit.Provider,out var api))
                throw new InvalidDataException("来源与详情接口不符。");
            if((UsesBangumiCatalog(hit.Provider)||hit.Provider=="量子资源网")&&
               !Regex.IsMatch(hit.Link,@"\A[1-9][0-9]{0,17}\z",RegexOptions.NonBacktracking))
                throw new InvalidDataException("作品编号格式不支持。");
            return (new Uri(AnimeFlowProfiles.DetailUrl(api,hit.Link)),hit.Link);
        }
        if(hit.Source==FlowId("girigiri愛動漫")&&hit.Provider=="girigiri愛動漫"){
            if(!Regex.IsMatch(hit.Link,@"\A[1-9][0-9]{0,17}\z",RegexOptions.NonBacktracking))
                throw new InvalidDataException("girigiri 作品编号格式不支持。");
            return (new Uri("https://m3u8.girigirilove.com/api.php/Vod/get_detail?vod_id="+hit.Link),hit.Link);
        }
        if(SupportsFlowPage(hit.Provider))return FlowDetailUri(hit);
        string root=hit.Source switch{
            "FSDM"=>"https://www.fsdm03.com/voddetail/",
            _ when hit.Source==FlowId("七色动漫")&&hit.Provider=="七色动漫"=>"https://www.7sefun.top/voddetail/",
            _ when hit.Source==FlowId("AGE动漫")&&hit.Provider=="AGE动漫"=>"https://www.agedm.io/voddetail/",
            _=>throw new InvalidOperationException("此来源暂无公开分集适配，请使用快照。")
        };
        if(!hit.Link.StartsWith(root,StringComparison.Ordinal)||!hit.Link.EndsWith(".html",StringComparison.Ordinal)||
            hit.Link.Length<=root.Length+5||hit.Link.Length>root.Length+69)
            throw new InvalidDataException("作品详情地址不在允许范围内。");
        var work=hit.Link[root.Length..^5];
        if(!work.All(char.IsAsciiLetterOrDigit)||hit.Source!="FSDM"&&!work.All(char.IsAsciiDigit))
            throw new InvalidDataException("作品编号格式不支持。");
        return (new Uri(root+work+".html"),work);
    }

    static readonly Regex DetailChapter=new(@"\A/vodplay/([A-Za-z0-9]{1,64})-([1-9][0-9]{0,4})-([1-9][0-9]{0,4})\.html\z",
        RegexOptions.NonBacktracking);
    static int DetailNumber(string label){
        if(label.Length>64)return 0;
        var match=Regex.Match(label.Normalize(NormalizationForm.FormKC).Trim(),
            @"\A(?:([0-9]{1,5})|(?:第\s*)?([0-9]{1,5})\s*[集话話])\z",RegexOptions.NonBacktracking);
        return match.Success?int.Parse(match.Groups[1].Success?match.Groups[1].Value:match.Groups[2].Value):0;
    }
    internal static EpisodePack ReadPublicEpisodes(SourceCandidate hit,string html,
        Dictionary<(int Line,int Episode),int>? slotsByEpisode=null){
        var pack=PlaybackLineBlocklist.Filter(ParsePublicDetail(hit,html,slotsByEpisode));
        _=pack.Select(hit,pack.Lines[0].Name,0);
        return pack;
    }

    static EpisodePack ReadGiriEpisodes(SourceCandidate hit,string body){
        RejectVerificationPage(body);
        try{
            using var doc=JsonDocument.Parse(body,new JsonDocumentOptions{AllowDuplicateProperties=false,MaxDepth=28});
            var root=doc.RootElement;
            if(root.ValueKind!=JsonValueKind.Object||!root.TryGetProperty("code",out var code)||
               code.ValueKind!=JsonValueKind.Number||!code.TryGetInt32(out int status)||status!=1||
               !root.TryGetProperty("info",out var info)||info.ValueKind!=JsonValueKind.Object||
               !info.TryGetProperty("vod_id",out var id)||id.ValueKind is not (JsonValueKind.Number or JsonValueKind.String)||
               id.ToString()!=hit.Link||!info.TryGetProperty("vod_name",out var name)||
               name.ValueKind!=JsonValueKind.String||name.GetString()!=hit.Title)
                throw new InvalidDataException("girigiri 详情不完整或与已选编号、标题不符。");
            // Reuse the existing chapter parser. It takes only the first field
            // (episode label), never treats a player link as a download grant.
            var snapshot=JsonSerializer.Serialize(new{work=hit.Link,title=hit.Title,season=hit.Season,payload=new{info}});
            return FlowDetails.Parse(hit,snapshot);
        }catch(JsonException){throw new InvalidDataException("girigiri 分集 JSON 异常或字段重复。");}
    }

    // A migrated ID lookup has not been bound yet. Only parse the catalog;
    // no selectable route or feed may be produced until binding is verified.
    static EpisodePack ParsePublicDetail(SourceCandidate hit,string html,
        Dictionary<(int Line,int Episode),int>? slotsByEpisode){
        var (_,work)=PublicDetail(hit);
        if(AnimeFlowProfiles.HasApiChapters(hit.Provider)){
            var api=AnimeFlowProfiles.UpstreamLayouts[hit.Provider];
            var parsed=AnimeFlowProfiles.ReadChapters(api,hit,html,null);
            if(parsed.Length is 0 or >128)throw new InvalidDataException("详情线路数量异常。");
            return new(hit.Source,hit.Link,hit.Title,hit.Season,parsed);
        }
        if(string.IsNullOrWhiteSpace(html)||Encoding.UTF8.GetByteCount(html)>4*1024*1024)
            throw new InvalidDataException("作品详情为空或过大。");
        if(System.Text.RegularExpressions.Regex.IsMatch(html,@"_guard/html\.js|slider_html",System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            throw new InvalidDataException("站点要求滑块验证，请在浏览器通过后使用该站订阅或直链入口。");
        if(hit.Source==FlowId("girigiri愛動漫"))return ReadGiriEpisodes(hit,html);
        if(hit.Source==FlowId("AGE动漫"))return ReadAgeEpisodes(hit,html);
        if(SupportsFlowPage(hit.Provider)){
            var parsed=FlowChapters(hit,html);
            if(parsed.Length is 0 or >128)throw new InvalidDataException("详情线路数量异常。");
            return new(hit.Source,hit.Link,hit.Title,hit.Season,parsed);
        }
        var tree=AnimeFlowProfiles.HtmlTree(html,keepPageTitle:true);
        bool seven=hit.Source!="FSDM";
        var headings=tree.Descendants(seven?"title":"h1").Take(2).ToArray();
        if(headings.Length!=1)throw new InvalidDataException("作品标题不唯一，页面可能需要验证。");
        string title=headings[0].Value.Trim();
        if(seven){
            var m=Regex.Match(title,@"\A《(.{1,512})》简介\s*-\s*七色番动漫视频网",RegexOptions.CultureInvariant);
            if(!m.Success)throw new InvalidDataException("七色作品标题格式未知。");
            title=m.Groups[1].Value;
        }
        if(title.Normalize(NormalizationForm.FormKC)!=hit.Title.Normalize(NormalizationForm.FormKC))
            throw new InvalidDataException("详情标题与已选作品不符。");
        // Slot is not the episode number. Only the displayed, explicit chapter label counts.
        var slots=new Dictionary<(int Line,int Slot),int>();
        var lines=new SortedDictionary<int,SortedSet<int>>();
        foreach(var a in tree.Descendants("a")){
            var path=(string?)a.Attribute("href")??"";
            if(!path.StartsWith("/vodplay/"+work+"-",StringComparison.Ordinal))continue;
            var chapter=DetailChapter.Match(path);
            if(!chapter.Success)throw new InvalidDataException("分集标识变化，无法核对线路。");
            int line=int.Parse(chapter.Groups[2].Value),slot=int.Parse(chapter.Groups[3].Value);
            var label=a.Value.Trim();
            int hint=DetailNumber((string?)a.Attribute("title")??"");
            int number=label==""?hint:DetailNumber(label);
            if(number==0)continue;
            if(hint!=0&&hint!=number)throw new InvalidDataException("分集标题与显示集号冲突。");
            if(slots.TryGetValue((line,slot),out int prior)){
                if(prior!=number)throw new InvalidDataException("同一线路位置出现多个集号。");
                continue;
            }
            slots.Add((line,slot),number);
            if(!lines.TryGetValue(line,out var set))lines.Add(line,set=new());
            if(!set.Add(number))throw new InvalidDataException("同一线路有多条相同集号。");
        }
        if(lines.Count==0)throw new InvalidDataException("未发现可核实的同作品正片集号。");
        string prefix=seven?"七色":"原站";
        var pack=new EpisodePack(hit.Source,hit.Link,hit.Title,hit.Season,lines.Select(pair=>
            new EpisodeLine($"{prefix}线路 {pair.Key}",pair.Value.ToArray())).ToArray());
        if(slotsByEpisode!=null)
            foreach(var (position,number) in slots)slotsByEpisode.Add((position.Line,number),position.Slot);
        return pack;
    }

    static EpisodePack ReadAgeEpisodes(SourceCandidate hit,string html){
        var tree=AnimeFlowProfiles.HtmlTree(html,keepPageTitle:true);
        string expected=hit.Title.Normalize(NormalizationForm.FormKC);
        var headings=tree.Descendants().Where(x=>x.Name.LocalName is "title" or "h1")
            .Select(x=>x.Value.Trim().Normalize(NormalizationForm.FormKC))
            .Where(x=>x.Length>0).Take(3).ToArray();
        if(headings.Length==0||!headings.Any(x=>x==expected||
            x.StartsWith(expected+" - AGE动漫",StringComparison.Ordinal)||
            x.StartsWith(expected+" | AGE动漫",StringComparison.Ordinal)))
            throw new InvalidDataException("AGE 详情标题与已选作品不符，未读取线路。");
        var snapshot=JsonSerializer.Serialize(new{work=hit.Link,title=hit.Title,season=hit.Season,payload=html});
        return FlowDetails.Parse(hit,snapshot);
    }

    public async Task<FeedReport> RefreshOnlineEpisodesAsync(SourceCandidate hit,bool authorized,CancellationToken token=default){
        if(!authorized)throw new InvalidOperationException("尚未同意联网读取作品详情。");
        ShelfStopped();CurrentChoice(hit);
        var id=BangumiFor(hit.Show);
        var air=SourceMatching.Cour(hit.Title)>=2?await LoadAir(hit.Show,id??0,token).ConfigureAwait(false):[];
        if(id!=BangumiFor(hit.Show))throw new InvalidOperationException("Bangumi 关联已变化。");
        return await RefreshOnlineEpisodesCoreAsync(hit,true,PublicCatalogTransport(),token,null,air).ConfigureAwait(false);
    }

    internal async Task<FeedReport> RefreshOnlineEpisodesCoreAsync(SourceCandidate hit,bool authorized,
        HttpMessageHandler transport,CancellationToken token=default,long? preparationGeneration=null,CalendarEpisode[]? air=null){
        using var client=new CatalogClient(transport){Timeout=Timeout.InfiniteTimeSpan};
        if(!authorized)throw new InvalidOperationException("尚未同意联网读取作品详情。");
        var (url,_)=PublicDetail(hit);
        var control=Control();
        var epoch=SourcePolicyEpoch();
        var subject=BangumiFor(hit.Show);
        var provider=Provider(hit.Source);
        if(UsesBangumiCatalog(hit.Provider)&&subject is >0&&hit.Link!=subject.Value.ToString(System.Globalization.CultureInfo.InvariantCulture))
            throw new InvalidDataException("作品编号与 Bangumi 绑定不符，未请求分集。");
        void Guard(){
            token.ThrowIfCancellationRequested();
            if(preparationGeneration is {} generation){
                if(control!=("simulation",generation)||Dispatch().Mode!=WorkMode.Prepare||
                   !CanRunScope("preparation",hit.Show)||hit.Verdict!="精确"||!hit.Bound)
                    throw new InvalidOperationException("准备代次已变或没有核准的作品。");
            }else ShelfStopped();
            CurrentChoice(hit);
            var pin=PinnedSource(hit.Show,hit.Season);
            if(Control()!=control||SourcePolicyEpoch()!=epoch||BangumiFor(hit.Show)!=subject||
               !ShelfShow(hit.Show,hit.Season).Tracking||pin!=""&&pin!=hit.Source||
               Provider(hit.Source)!=provider||!provider.Enabled||LookupAddress(provider,"")==null||
               OnlineWatchHolds().Contains(url.IdnHost,StringComparer.OrdinalIgnoreCase)||
               FeedPauses().Any(p=>p.Source==hit.Source||p.Host.Equals(url.Host,StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("请检查追踪开关、固定来源、暂停策略和当前绑定。");
        }
        Guard();
        var original=CurrentPack(hit);
        var rule=CurrentEdition(hit.Show,hit.Season);
        var mapping=PackLine(original.Revision);
        if(original.Revision!=""&&mapping==null)
            throw new InvalidOperationException("已有订阅附件或其他来源记录，不以网页观察结果覆盖。");
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        string html;
        try{html=await ReadDetailAsync(client,hit,provider.Profile,timeout.Token).ConfigureAwait(false);}
        catch(OperationCanceledException)when(!token.IsCancellationRequested){throw new TimeoutException("分集详情超时，已保留原记录。");}
        token.ThrowIfCancellationRequested();
        var pack=ReadPublicEpisodes(hit,html);
        // Keep the work and offset stable. A scheduled refresh can still choose
        // different releases of that same work for different episodes.
        var prior=mapping is {} priorMap&&PlaybackLineBlocklist.Listed(hit.Source,priorMap.Line)?null:mapping?.Line;
        var line=prior??(preparationGeneration.HasValue?ChooseWatchLine(hit,pack,rule):ChoosePublicLine(pack,rule)).Name;
        int offset=mapping?.Shift??0;
        if(SourceMatching.Cour(hit.Title)>=2){
            var shift=CalendarShift(hit.Title,pack.Lines.SelectMany(x=>x.Episodes),air??[]);
            if(mapping!=null&&shift!=offset)throw new InvalidDataException("本季已选偏移与最新排期不符，保留原记录。");
            offset=shift;
        }
        bool useLines=WatchSupported(hit.Source)&&(preparationGeneration.HasValue||EpisodeLines(original.Revision).Count!=0);
        var (report,lines)=useLines?SelectOnlineEpisodes(hit,pack,line,offset,original.Revision,rule)
            :(pack.Select(hit,line,offset),new Dictionary<int,string>());
        return Atomic(()=>{
            Guard();
            if(CurrentEdition(hit.Show,hit.Season)!=rule)throw new InvalidOperationException("版本规则已变化，请重新核对。");
            var current=CurrentPack(hit);
            if(current.Revision!=original.Revision||!current.Episodes.SequenceEqual(original.Episodes))
                throw new InvalidOperationException("查询期间分集已更新，请刷新。");
            InitShelfWatch();
            var saved=SavePack(hit,line,offset,report,true);
            if(useLines)SaveEpisodeLines(CurrentPack(hit).Revision,line,lines);
            // Local snapshots may deliberately reuse an online provider id.
            // Only catalog reads can establish a provider's default caption.
            if(hit.Source=="FSDM"||hit.Source==RiceFlowId){
                Exec("CREATE TABLE IF NOT EXISTS online_caption_map(revision TEXT PRIMARY KEY,provider TEXT NOT NULL,work TEXT NOT NULL)");
                Exec("INSERT OR REPLACE INTO online_caption_map VALUES($0,$1,$2)",CurrentPack(hit).Revision,hit.Source,hit.Link);
            }
            token.ThrowIfCancellationRequested();
            var heading=ProgrammeHeading(html,hit.Title,offset);
            return saved with{ProgrammeTotal=heading.Total,ProgrammeComplete=heading.Complete};
        });
    }

    EpisodeLine ChooseWatchLine(SourceCandidate hit,EpisodePack pack,EditionRule rule){
        var eligible=PlaybackLineBlocklist.Filter(pack).Lines.Select(line=>(line,mark:PlaybackMark(hit,line.Name)))
            .Where(x=>rule.Accepts(x.mark)&&CanStageLine(hit.Source,x.mark)).GroupBy(x=>InspectionRank(x.mark))
            .OrderBy(g=>g.Key).FirstOrDefault();
        // Overlapping releases need not publish on the same day. The per-episode
        // selection below reconciles their exact numbers, so no full set is required.
        return eligible==null?ChoosePublicLine(pack,rule):eligible.OrderByDescending(x=>x.line.Episodes.Length).First().line;
    }
    internal static EpisodeLine ChoosePublicLine(EpisodePack pack,EditionRule rule){
        pack=PlaybackLineBlocklist.Filter(pack);
        var ranked=pack.Lines.Select(l=>(Line:l,Mark:EditionTags.Classify(pack.Title,l.Name)))
            .Where(x=>rule.Accepts(x.Mark)).GroupBy(x=>rule.Priority(x.Mark)).OrderBy(g=>g.Key).FirstOrDefault();
        if(ranked==null)throw new InvalidDataException("没有符合当前字幕版本条件的分集线路，保留原记录。");
        var preferred=ranked.Select(x=>x.Line).OrderByDescending(l=>l.Episodes.Length)
            .ThenByDescending(l=>EditionRule.HasHans(EditionTags.Classify("",l.Name))).First();
        if(ranked.Any(x=>x.Line.Episodes.Except(preferred.Episodes).Any()))
            throw new InvalidDataException("同优先级的线路集号不一致，未自动选线。");
        return preferred;
    }
}
