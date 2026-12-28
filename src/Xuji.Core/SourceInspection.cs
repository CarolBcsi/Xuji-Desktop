namespace Xuji.Core;

public sealed record SourceCheck(string Provider,string Search,string Detail,int Episodes=0){
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? ProgrammeTotal {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public bool? ProgrammeComplete {get;init;}
    internal bool NeedsVerification=>Search.Contains("验证")||Detail.Contains("需要验证")||
        Detail.StartsWith("站点要求验证",StringComparison.Ordinal)||
        Detail.StartsWith("站点要求滑块验证",StringComparison.Ordinal)||Detail.StartsWith("HTTP 456，站点要求验证",StringComparison.Ordinal);
    public int[] Numbers {get;init;}=[];
    public int[] Selected {get;init;}=[];
    public string Line {get;init;}="";
    public Dictionary<int,string> Lines {get;init;}=[];
    public int Work {get;init;}
    public string ExactTitle {get;init;}="";
    public int Shift {get;init;}
    public int[] Simplified {get;init;}=[];
    // A read-only public catalogue check has no authority over media or bindings.
    public string CatalogSource {get;init;}="";
    public string CatalogWork {get;init;}="";
    public DateTimeOffset? ObservedAt {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public DateTimeOffset? AniChMatchAt {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public long? AniChGeneration {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool AniChScreened {get;init;}
}
internal sealed class SourceInspection {
    internal readonly Dictionary<string,SourceCandidate> Hits=new();
    internal string? LegacyPage;
    internal readonly Dictionary<string,AnimekoObservation> Subscriptions=new();
}
public sealed partial class Store {
    public static bool SupportsPublicEpisodes(string name)=>SupportsFlowPage(name)||AnimeFlowProfiles.HasApiChapters(name)||
        name is "原站 FSDM" or "七色动漫" or "AGE动漫" or "girigiri愛動漫";
    public async Task<SourceCheck[]> InspectSourcesAsync(string show,int season,IProgress<string>? progress=null,CancellationToken token=default,bool includeSignedIn=false){
        ShelfStopped();
        var item=ShelfShow(show,season);
        int id=BangumiFor(show)??0;
        var air=SourceMatching.Cour(item.Site)>=2?await LoadAir(show,id,token).ConfigureAwait(false):[];
        if((BangumiFor(show)??0)!=id||ShelfShow(show,season)!=item)throw new InvalidOperationException("所选作品已变化。");
        return await InspectSourcesCore(show,season,PublicCatalogTransport,progress,token,air,includeSignedIn).ConfigureAwait(false);
    }

    internal async Task<SourceCheck[]> InspectSourcesCore(string show,int season,Func<HttpMessageHandler> create,
        IProgress<string>? progress=null,CancellationToken token=default,CalendarEpisode[]? air=null,bool includeSignedIn=false,
        string? onlySource=null){
        token.ThrowIfCancellationRequested();
        CheckInspectionMode(show);
        var order=SeasonProviders(show,season);
        var control=Control();
        var epoch=SourcePolicyEpoch();
        var pin=PinnedSource(show,season);
        var owner=ShelfShow(show,season);
        var prior=SourceCandidates(show,season);
        var subject=BangumiFor(show);
        var probe=new SourceInspection();
        void Guard(){
            token.ThrowIfCancellationRequested();
            if(Control()!=control||epoch!=SourcePolicyEpoch()||ShelfShow(show,season)!=owner||
               PinnedSource(show,season)!=pin||subject!=BangumiFor(show)||!prior.SequenceEqual(SourceCandidates(show,season))||
               !order.SequenceEqual(SeasonProviders(show,season)))
                throw new InvalidOperationException("来源、绑定或名单已变，请重新检测。");
        }
        var selected=onlySource==null?order:order.Where(p=>p.Id==onlySource).ToArray();
        OnlineSourceResult[] results=selected.Any(x=>x.Enabled&&(pin==""||pin==x.Id))?
            await SearchOnlineCoreAsync(show,season,create(),progress,token,probe,onlySource).ConfigureAwait(false):[];
        var rows=new List<SourceCheck>();
        foreach(var p in selected){
            Guard();
            string local=$"本机候选 {prior.Count(h=>h.Source==p.Id)} 条，已绑定 {prior.Count(h=>h.Source==p.Id&&h.Bound)} 条。";
            var result=results.SingleOrDefault(x=>x.Source==p.Id);
            if(result==null){
                rows.Add(new(p.Name,p.Enabled?"本季已固定其他来源":"已停用","未发起请求。"+local));continue;
            }
            if(p.IsAnimekoRule){
                var sight=probe.Subscriptions.GetValueOrDefault(p.Id);
                var episodes=sight?.Episodes??[];
                rows.Add(new(p.Name,result.Status,episodes.Length==0?"此目录没有可用的正片集数。":
                    "订阅仅用于核对进度，不授予下载权限。",episodes.Length){Numbers=episodes,ObservedAt=sight?.ObservedAt});
                continue;
            }
            if(includeSignedIn&&p.Id=="AniCh"&&result.Status=="仅本地导入"){
                if(AniChCatalogPause() is {Length:>0} pause){
                    rows.Add(new(p.Name,"站点暂停待复核",pause+local));continue;
                }
                progress?.Report($"正在核对 {p.Name} 搜索与分集…");
                try{
                    if(AniChAccount() is not {} account){rows.Add(new(p.Name,"请先登录 AniCh",local));continue;}
                    var hits=await ReadManualAniChMetadata(()=>AniChClient.SearchAsync(owner.Site,account.Token,token),
                        account.Token,token,Guard).ConfigureAwait(false);
                    Guard();
                    var exact=hits.Where(x=>x.Title==owner.Site&&x.Id>0).DistinctBy(x=>x.Id).ToArray();
                    if(exact.Length!=1){rows.Add(new(p.Name,"未唯一匹配",$"找到 {hits.Length} 条候选，请在 AniCh 窗口核对番名和季号。"));continue;}
                    var work=exact[0];
                    if(prior.Any(x=>x.Source==p.Id&&x.Bound&&x.Link!="AniCh-"+work.Id)){
                        rows.Add(new(p.Name,"原绑定冲突",local));continue;
                    }
                    if(AniChAccount()?.Token!=account.Token)throw new InvalidDataException();
                    var episodes=await ReadManualAniChMetadata(()=>AniChClient.EpisodesAsync(work.Id,account.Token,token),
                        account.Token,token,Guard).ConfigureAwait(false);
                    if(AniChAccount()?.Token!=account.Token)throw new InvalidDataException();
                    var catalog=AniChEpisode.Index(episodes,DateTimeOffset.UtcNow);
                    var numbers=catalog.Numbers;
                    var detail=numbers.Length==0?"暂无可核对的正片。":$"可查线路 {numbers.Length} 集，最高第 {numbers[^1]} 集。";
                    rows.Add(new(p.Name,"同名作品，季号待核",detail+catalog.Summary,numbers.Length){
                        Numbers=numbers,ExactTitle=work.Title});
                }catch(OperationCanceledException)when(!token.IsCancellationRequested){rows.Add(new(p.Name,"超时",local));}
                catch(Exception ex)when(ex is IOException or InvalidDataException or HttpRequestException){
                    if(AniChCatalogPause() is {Length:>0} why)rows.Add(new(p.Name,"站点暂停待复核",why+local));
                    else rows.Add(new(p.Name,"请核对 AniCh 登录与连接",local));
                }
                continue;
            }
            if(!probe.Hits.TryGetValue(p.Id,out var hit)){
                rows.Add(new(p.Name,result.Status,(result.Status=="仅本地导入"?"没有在线适配器。":"未取得唯一匹配。")+local));continue;
            }
            if(!SupportsPublicEpisodes(p.Name)){
                rows.Add(new(p.Name,result.Status,"仅可在线搜索，分集需导入。"+local));continue;
            }
            try{
                var (uri,_)=PublicDetail(hit);
                if(OnlineWatchHolds().Contains(uri.IdnHost,StringComparer.OrdinalIgnoreCase)||
                   FeedPauses().Any(x=>x.Source==p.Id||x.Host.Equals(uri.IdnHost,StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidDataException("站点暂停，未请求分集。");
                progress?.Report($"正在核对 {p.Name} 的公开分集…");
                var page=p.Id=="FSDM"?probe.LegacyPage:null;
                if(page==null){
                    using var client=new HttpClient(create()){Timeout=Timeout.InfiniteTimeSpan};
                    using var budget=CancellationTokenSource.CreateLinkedTokenSource(token);
                    budget.CancelAfter(TimeSpan.FromSeconds(12));
                    page=await ReadDetailAsync(client,hit,p.Profile,budget.Token).ConfigureAwait(false);
                }
                Guard();
                // Dry-run exactly the same in-memory parser as a selection would.
                // The hypothetical selection never escapes, even as a candidate.
                var pack=ReadPublicEpisodes(hit with{Bound=true},page);
                int shift=CalendarShift(hit.Title,pack.Lines.SelectMany(x=>x.Episodes),air??[]);
                if(shift!=0)pack=pack with{Lines=pack.Lines.Select(l=>l with{Episodes=l.Episodes.Select(n=>n+shift).ToArray()}).ToArray()};
                var eps=pack.Lines.SelectMany(x=>x.Episodes).Distinct().Order().ToArray();
                string lines=string.Join("；",pack.Lines.Take(4).Select(x=>{
                    var mark=PlaybackMark(hit,x.Name);
                    var label=mark.Language is "简中" or "繁中" or "简繁"?" · "+mark.Language:"";
                    return $"{x.Name}{label}：{x.Episodes.Length} 集（最高 {x.Episodes.Max()}）";
                }));
                string choice;
                EpisodeLine? pick=null;
                Dictionary<int,string> selectedLines=[];
                try{
                    var rule=CurrentEdition(show,season);
                    pick=ChooseWatchLine(hit,pack,rule);
                    choice="若新选线："+pick.Name;
                    if(WatchSupported(hit.Source)){
                        var preview=SelectOnlineEpisodes(hit with{Bound=true},pack,pick.Name,0,"",rule);
                        selectedLines=preview.Lines;
                        if(selectedLines.Values.Distinct().Skip(1).Any())
                            choice="按集选线 · "+string.Join("、",selectedLines.Values.GroupBy(x=>x).Select(g=>$"{g.Key} {g.Count()} 集"));
                    }
                }
                catch(InvalidDataException ex){choice=ex.Message;}
                if(shift!=0)choice+=$"；已按 Bangumi 普通集映射（{shift:+0;-0}）";
                // A successful search without an existing matching binding is
                // catalogue evidence only, even when checking every source.
                bool bound=prior.Any(c=>c.Source==p.Id&&c.Bound&&c.Verdict=="精确"&&c.Link==hit.Link&&c.Title==hit.Title);
                var heading=ProgrammeHeading(page,hit.Title,shift);
                rows.Add(new(p.Name,result.Status,$"去重 {eps.Length} 集，最高第 {eps[^1]} 集。共 {pack.Lines.Length} 条线路：{lines}。{choice}。仅分集信息。",eps.Length){
                    Numbers=eps,Selected=selectedLines.Count==0?pick?.Episodes.ToArray()??[]:selectedLines.Keys.Order().ToArray(),
                    Line=pick?.Name??"",Lines=selectedLines,
                    CatalogSource=onlySource==null&&bound?"":p.Id,CatalogWork=CatalogWorkKey(hit.Link),ObservedAt=DateTimeOffset.UtcNow,
                    Work=hit.Provider=="girigiri愛動漫"&&int.TryParse(hit.Link,out int work)?work:0,
                    ExactTitle=hit.Title,Shift=shift,
                    ProgrammeTotal=heading.Total,ProgrammeComplete=heading.Complete,
                    Simplified=pack.Lines.Where(l=>WatchRank(PlaybackMark(hit,l.Name))==0)
                        .SelectMany(l=>l.Episodes).Distinct().Order().ToArray()
                });
            }catch(OperationCanceledException)when(!token.IsCancellationRequested){rows.Add(new(p.Name,result.Status,"分集读取超时。"));}
            catch(InvalidDataException ex){rows.Add(new(p.Name,result.Status,ex.Message));}
            catch(Exception e)when(e is HttpRequestException or IOException or ArgumentException or InvalidOperationException or System.Text.RegularExpressions.RegexMatchTimeoutException){
                Guard();rows.Add(new(p.Name,result.Status,"分集请求失败或格式不受支持。"));
            }
        }
        Guard();
        return rows.ToArray();
    }
    void CheckInspectionMode(string show){
        if(Control().Intent=="simulation"&&Dispatch().Mode==WorkMode.Prepare&&CanRunScope("preparation",show))return;
        ShelfStopped();
    }
}
