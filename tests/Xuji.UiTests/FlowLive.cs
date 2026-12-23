using System.IO;
using System.Net.Http;
using System.Windows;
using Xuji.Core;
using Xuji.Desktop;

partial class Program {
    static void FlowLive(string title){
        Console.OutputEncoding=System.Text.Encoding.UTF8;
        var home=Directory.CreateTempSubdirectory("xuji-live-").FullName;
        RuntimePaths.TestDirectory=home;
        if(Environment.GetEnvironmentVariable("XUJI_FLOW_NETWORK") is {} mode)SourceNetwork.Mode=mode;
        int episode=1;
        if(Environment.GetEnvironmentVariable("XUJI_FLOW_EPISODE") is {} requested&&
            (!int.TryParse(requested,out episode)||episode is <1 or >9999))throw new ArgumentException("无效集号");
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        app.Startup+=async (_,_)=>{
            try{
                using var db=new Store(RuntimePaths.Database);
                db.RefreshAnimeFlowDirectory(AnimeFlowUpstreamTracker.BundledSources());
                var ordered=Environment.GetEnvironmentVariable("XUJI_ORDERED")=="1";
                if(ordered)db.ApplyPreferredSourceOrder();
                var sources=db.SourceProviders().Where(p=>ordered||p.UpstreamVersion!=""||p.Name==Environment.GetEnvironmentVariable("XUJI_FLOW_ONLY")).ToArray();
                bool complete=false;
                async Task Test(SourceProvider p){
                    var output=Environment.GetEnvironmentVariable("XUJI_FLOW_TEST_OUTPUT");
                    if(Environment.GetEnvironmentVariable("XUJI_FLOW_ONLY") is {} only&&p.Name!=only)return;
                    string phase="搜索";
                    try{
                        using var client=new HttpClient(Store.PublicCatalogTransport());
                        if(ordered)Console.WriteLine($"尝试 {p.Rank} {p.Name}");
                        SourceCandidate hit;
                        if(p.Id=="FSDM"){
                            if(title!="冷淡的佐藤同学只对我撒娇")throw new InvalidDataException("缺少原站绑定");
                            hit=new("TestShow",1,p.Id,p.Name,title,"https://www.fsdm03.com/voddetail/BrsJJJJk.html","精确",true);
                        }else{
                            if(p.Profile==null||Store.LookupAddress(p,title)==null)throw new InvalidDataException("独立账号入口");
                            using var searchLimit=new CancellationTokenSource(TimeSpan.FromSeconds(35));
                            var body=await Store.ReadSearchAsync(client,p.Profile,title,searchLimit.Token);
                            var hits=Store.ReadSourceHits(p,body);
                            if(Environment.GetEnvironmentVariable("XUJI_FLOW_LIST")=="1"){
                                Console.WriteLine($"{p.Name} {hits.Length} 个搜索结果");
                                foreach(var h in hits.Take(20))Console.WriteLine($"{h.Title}  {h.Link.Split('?')[0]}");
                                return;
                            }
                            var exact=hits.SingleOrDefault(x=>x.Title==title);
                            if(exact==null){Console.WriteLine($"{p.Name} 候选 {hits.Length} 无唯一同名");return;}
                            hit=new("TestShow",1,p.Id,p.Name,title,exact.Link,"精确",true);
                        }
                        if(Environment.GetEnvironmentVariable("XUJI_FLOW_DETAIL") is {} targetLink&&hit.Link!=targetLink)
                            throw new InvalidDataException("与指定作品链接不匹配，已停止");
                        phase="详情";
                        using var detailLimit=new CancellationTokenSource(TimeSpan.FromSeconds(35));
                        var detailBody=await Store.ReadDetailAsync(client,hit,p.Profile,detailLimit.Token);
                        var slots=new Dictionary<(int,int),int>();
                        var pack=Store.ReadPublicEpisodes(hit,detailBody,slots);
                        var links=new Dictionary<(string Line,int Episode),string>();
                        if(AnimeFlowProfiles.HasEpisodePages(p.Name))
                            _=AnimeFlowProfiles.ReadChapters(p.Profile!,hit,detailBody,links);
                        Console.WriteLine($"{p.Name} {p.Id} 精确匹配 {pack.Lines.Length} 线路");
                        if(Environment.GetEnvironmentVariable("XUJI_FLOW_LINES")=="1"){
                            foreach(var road in pack.Lines)Console.WriteLine($"{road.Name} {string.Join(",",road.Episodes.Take(14))}");
                            return;
                        }
                        foreach(var line in pack.Lines.Where(l=>l.Episodes.Contains(episode))){
                            phase=line.Name;
                            if(ordered&&!Store.AutomaticEligible(Store.AutomaticEdition(p.Id,EditionTags.Classify(title,line.Name)))){
                                Console.WriteLine($"{p.Name} {phase} 非明确简中，跳过");continue;
                            }
                            try{
                                if(p.Name=="girigiri愛動漫"){
                                    if(episode!=1)throw new InvalidDataException("该专用样本仅支持第 1 话");
                                    var work=int.Parse(hit.Link);
                                    var target=new PublicVodTarget("BrsJJJJk",634708,work,title,1,1,line.Name);
                                    var link=await PublicVodIndex.ResolveAsync(target,detailLimit.Token);
                                    Console.WriteLine($"{p.Name} {phase} E1 {link.Host}");
                                    if(output!=null&&line.Name=="chs"){
                                        using var wait=new CancellationTokenSource(TimeSpan.FromMinutes(15));
                                        var saved=await PublicVodDownload.DownloadAsync(target,Path.Combine(output,p.Id),Environment.GetEnvironmentVariable("XUJI_FFMPEG")!,null,wait.Token,wait.Token.ThrowIfCancellationRequested);
                                        complete=true;Console.WriteLine($"{p.Name} {phase} saved {new FileInfo(saved).Length}");break;
                                    }
                                    continue;
                                }
                                Uri page;
                                if(links.TryGetValue((line.Name,episode),out var apiPage))page=new Uri(apiPage);
                                else if(Store.SupportsFlowPage(p.Name)){
                                    var route=new SourceRoute(hit.Show,1,episode,p.Id,p.Name,title,"",0,false){Line=line.Name};
                                    page=Store.ResolveFlowPage(hit,detailBody,route);
                                }else{
                                    var (detail,work)=Store.PublicDetail(hit);
                                    var number=int.Parse(line.Name.Split(' ').Last());
                                    page=new Uri(detail,$"/vodplay/{work}-{number}-{slots[(number,episode)]}.html");
                                }
                                if(Environment.GetEnvironmentVariable("XUJI_FLOW_PLAY_PATH") is {} wanted&&page.AbsolutePath!=wanted)continue;
                                Console.WriteLine($"{p.Name} {phase} E{episode} {page.Host}{page.AbsolutePath}");
                                using var budget=new CancellationTokenSource(TimeSpan.FromMinutes(12));
                                var media=await WebViewPlayResolver.ResolveAsync(new(p.Id,hit.Show,1,episode,page),60,budget.Token);
                                Console.WriteLine($"{p.Name} {phase} 媒体 {media.Method} {media.Url.Host} {Path.GetExtension(media.Url.AbsolutePath)} body={(media.Body!=null)}");
                                if(output!=null){
                                    var path=await DirectMedia.DownloadAsync(media,Path.Combine(output,p.Id),Environment.GetEnvironmentVariable("XUJI_FFMPEG")!,
                                        new Progress<string>(message=>Console.WriteLine(p.Name+" "+message)),budget.Token);
                                    complete=true;Console.WriteLine($"{p.Name} {phase} saved {new FileInfo(path).Length}");break;
                                }
                            }catch(PlayRateLimitedException ex){
                                Console.WriteLine($"{p.Name} {phase} {ex.Message}");break;
                            }catch(Exception ex){
                                Console.WriteLine($"{p.Name} {phase} {ex.Message.Split('?')[0]}");
                                if(new[]{"验证","限流","HTTP 401","HTTP 403","HTTP 429"}.Any(ex.Message.Contains))break;
                            }
                        }
                    }catch(Exception ex){
                        Console.WriteLine($"{p.Name} {phase} · {SourceNetwork.Mode} · {ex.GetType().Name} · {ex.GetBaseException().GetType().Name} · {ex.Message.Split('?')[0]}");
                    }
                }
                if(ordered){
                    Console.WriteLine(string.Join(" → ",sources.Select(p=>p.Name)));
                    foreach(var provider in sources){await Test(provider);if(complete)break;}
                    if(!complete)Environment.ExitCode=1;
                }else{
                    await Task.WhenAll(sources.Select(Test));
                    if(!complete&&Environment.GetEnvironmentVariable("XUJI_FLOW_EPISODE")!=null&&
                       Environment.GetEnvironmentVariable("XUJI_FLOW_TEST_OUTPUT")!=null)Environment.ExitCode=1;
                }
            }finally{app.Shutdown();}
        };
        app.Run();
    }
}
