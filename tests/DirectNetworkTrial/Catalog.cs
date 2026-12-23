using System.Diagnostics;
using System.Text;
using Xuji.Core;
using Xuji.Desktop;

static partial class DirectTrial {
    static readonly Stopwatch Elapsed=new();
    static readonly Dictionary<string,Row> Table=new();
    static readonly SemaphoreSlim CatalogGate=new(6);
    static readonly SemaphoreSlim PlayerGate=new(1);
    static bool proxy;
    static string Label(SourceProvider p)=>p.Id=="FSDM"?"番薯":p.Name=="xfdmnext"?"稀饭":p.Name;
    sealed class Row(SourceProvider p){
        public string Name=Label(p),Search="待查",Detail="—",Play="—",Status="等待",Last="";
        public bool Done;
        public void Set(string status,string? search=null,string? detail=null,string? play=null,bool done=false){
            lock(Gate){
                if(Done||phase.StartsWith("测试结束"))return;
                Search=Safe(search??Search);Detail=Safe(detail??Detail);Play=Safe(play??Play);
                Status=Safe(status);Done=done;
                Last=DateTime.Now.ToString("HH:mm:ss");
                Save();
                Log(Name+" · "+(search??"")+" "+(detail??"")+" "+(play??"")+" "+Status);
            }
        }
    }
    static string Safe(string text)=>text.Contains("://")||text.Length>300?"未确认":text.Replace('\r',' ').Replace('\n',' ');
    static string ReadShared(string path){
        using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
        using var reader=new StreamReader(file);
        return reader.ReadToEnd();
    }
    static string Summary(){
        if(Table.Count==0)return "";
        var rows=Table.Values.ToArray();
        string Mark(Row r)=>!r.Done?"进行中":r.Status.Contains("整集通过")?"整集通过":
            r.Status=="仅测试"&&r.Play.Contains("取得媒体")?"仅探测":"未通过";
        var ani=Path.Combine(Home,"AniCh线路时长.csv");
        int checkedLines=Paired&&File.Exists(ani)?Math.Max(0,ReadShared(ani).Count(c=>c=='\n')-1):0;
        string progress=Paired?$"\r\nAniCh 已核对 {checkedLines} 条线路 · "+
            (File.Exists(Path.Combine(Home,"AniCh检查结束.txt"))?"核验已停止或完成":"请保持网络，等待完成"):"";
        return $"{(proxy?"系统代理":"本机直连")} · 公开来源 {rows.Count(x=>x.Done)}/{rows.Length} · 搜索精确匹配 {rows.Count(x=>x.Search=="精确匹配")} · 取得分集 {rows.Count(x=>x.Detail.Contains("集 /"))} · 整集通过 {rows.Count(x=>x.Status.Contains("整集通过"))}"+progress+"\r\n"+
            string.Join("\r\n",rows.Select(r=>$"[{Mark(r)}] {r.Name}　{r.Search}　{r.Detail}　{r.Play}　{r.Status}"));
    }
    static void Save(){
        static string Cell(string value)=>"\""+value.Replace("\"","\"\"")+"\"";
        var file=Path.Combine(Home,"全源结果.csv");
        File.WriteAllLines(file+".tmp",new[]{"更新时间,来源,搜索,分集及线路,播放,进度或结果,结束"}.Concat(Table.Values.Select(r=>
            string.Join(",",new[]{r.Last,r.Name,r.Search,r.Detail,r.Play,r.Status,r.Done?"是":"否"}.Select(Cell)))),Encoding.UTF8);
        try{File.Move(file+".tmp",file,true);}catch(IOException){}
    }
    static async Task<int> DryRun(){
        try{
            RuntimePaths.TestDirectory=Directory.CreateDirectory(Path.Combine(Home,"隔离自查-"+Guid.NewGuid().ToString("N"))).FullName;
            using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(25));
            await Collect(true,stop.Token);
            return Table.Count>=23&&Table.Values.All(x=>x.Done)?0:3;
        }catch(Exception e){Log(Short(e));return 4;}
    }
    static async Task Collect(bool dry,CancellationToken ct){
        using var db=new Store(RuntimePaths.Database);
        var cache=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Xuji","Studio","AnimeFlowUpstream");
        var catalog=AnimeFlowUpstreamTracker.DisplaySources(cache);
        db.RefreshAnimeFlowDirectory(catalog);
        var entry=new BangumiEntry(634708,Title,Title,1,2026);
        db.SaveBangumiCalendar([entry]);
        var show=db.TrackBangumi(entry);
        foreach(var p in db.SourceProviders().Where(p=>!p.Enabled&&p.Profile!=null))db.EnableSource(p.Id,true);
        var all=db.SourceProviders();
        if(!all.Where(x=>x.DownloadAllowed).Select(p=>p.Name).SequenceEqual(["原站 FSDM","xfdmnext"]))throw new InvalidDataException("下载范围不符");
        if(VodOnly)all=[all.Single(p=>p.Name=="girigiri愛動漫"&&!p.DownloadAllowed)];
        if(Focus)all=all.Where(p=>p.Id=="FSDM"||p.Name is "xfdmnext" or "girigiri愛動漫" or "AGE动漫" or "量子资源网").ToArray();
        lock(Gate){
            foreach(var p in all)Table.Add(p.Id,new(p));Save();
        }
        Log(VodOnly?"仅补查 girigiri 公开详情与播放清单，不下载视频。":$"共 {all.Length} 个来源，最多 6 个并行查目录，番薯和稀饭独立验片。");
        await Task.WhenAll(all.Select(p=>Task.Run(()=>One(p,show,dry,ct),ct)));
        if(db.Control().Intent!="stopped"||db.Intakes().Any()||db.SourceCandidates(show,1).Any())throw new InvalidOperationException("隔离检查异常");
    }
    static bool OnNetwork(){var now=State();return proxy?(now.Internet&&(now.Proxy||now.Tunnel)):now.Ready;}
    static async Task One(SourceProvider p,string show,bool dry,CancellationToken ct){
        var row=Table[p.Id];string step="搜索";
        if(p.Id=="AniCh"){row.Set("未使用账号","独立登录入口",done:true);return;}
        if(p.Id!="FSDM"&&p.Profile==null){row.Set("无内置规则","未启动",done:true);return;}
        try{
            SourceCandidate hit;
            string body;
            EpisodeLine[] lines;
            var slots=new Dictionary<(int Line,int Episode),int>();
            await CatalogGate.WaitAsync(ct);
            try{
                using var db=new Store(RuntimePaths.Database);
                using var budget=CancellationTokenSource.CreateLinkedTokenSource(ct);
                budget.CancelAfter(TimeSpan.FromSeconds(23));
                row.Set("搜索中");
                if(dry){
                    var local=db.SourceProviders().Single(x=>x.Id==p.Id);
                    if(!local.Enabled||local.DownloadAllowed!=p.DownloadAllowed)throw new InvalidOperationException("配置异常");
                    await Task.Delay(40,ct);
                    row.Set("离线并发检查通过","未联网",done:true);return;
                }
                if(!OnNetwork())throw new OperationCanceledException(ct);
                var inspect=new SourceInspection();
                var found=(await db.SearchOnlineCoreAsync(show,1,Store.PublicCatalogTransport(),null,budget.Token,inspect,p.Id)).Single();
                if(!inspect.Hits.TryGetValue(p.Id,out var raw)||found.ExactLink!=raw.Link){
                    row.Set("未取分集",found.Status,done:true);return;
                }
                hit=raw with{Bound=true};
                if(hit.Title!=Title){row.Set("标题待核，不读播放页",found.Status,done:true);return;}
                step="详情";row.Set("读取详情",found.Status);
                using var client=new HttpClient(Store.PublicCatalogTransport()){Timeout=TimeSpan.FromSeconds(11)};
                body=await Store.ReadDetailAsync(client,hit,p.Profile,budget.Token);
                var pack=Store.ReadPublicEpisodes(hit,body,slots);
                lines=pack.Lines.Where(l=>l.Episodes.Contains(1)&&!PlaybackLineBlocklist.Listed(p.Id,l.Name)).ToArray();
                var count=pack.Lines.SelectMany(x=>x.Episodes).Distinct().Count();
                row.Set(lines.Length>0?"待查播放":"无可用第 1 话",detail:$"{count} 集 / {pack.Lines.Length} 线 · E1 可用 {lines.Length}",done:lines.Length==0);
                if(lines.Length==0)return;
            }finally{CatalogGate.Release();}
            ct.ThrowIfCancellationRequested();
            if(!OnNetwork())throw new OperationCanceledException(ct);
            step="播放";
            if(p.DownloadAllowed){
                row.Set("正在解析",play:"播放页");
                var result=await Primary(p,hit,body,lines,slots,msg=>{
                    if(msg.Contains("已获得媒体")){step="下载";row.Set(msg,play:"取得媒体");}
                    else row.Set(msg);
                },ct);
                row.Set(result,done:true);
            }else{
                await PlayerGate.WaitAsync(ct);
                try{
                    using var player=CancellationTokenSource.CreateLinkedTokenSource(ct);
                    player.CancelAfter(TimeSpan.FromSeconds(26));
                    row.Set("核对一条公开线路",play:"解析中");
                    var info=await Secondary(p,hit,body,lines,player.Token).WaitAsync(player.Token);
                    row.Set("仅测试",play:info,done:true);
                }finally{PlayerGate.Release();}
            }
        }catch(OperationCanceledException)when(ct.IsCancellationRequested){row.Set("网络切换或已停止",done:true);}
        catch(Exception ex){
            var reason=ex is OperationCanceledException?"超时":Short(ex);
            row.Set(step+" · "+reason,search:step=="搜索"?reason:null,play:step=="播放"?"未取得":null,done:true);
        }
    }
}
