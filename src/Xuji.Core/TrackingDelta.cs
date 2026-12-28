using System.Text.Json;
using System.Globalization;
namespace Xuji.Core;

public sealed record WatchDifference(string Id,string Name,int Season,int Subject,string Permission,
    string Calendar,string Local,string Sites,string Missing,string PlanOnly,string Status,string Detail,string Checked){
    public int? UpdatedThrough {get;init;}
    public int? TotalEpisodes {get;init;}
    public bool TotalEstimated {get;init;}
    public int? SourceLatest {get;init;}
    public bool FreshLocal {get;init;}
    public string SubjectLabel=>Subject>0?Subject.ToString():"待关联";
}
internal sealed record TrackProof(DateTimeOffset At,string Title,int Season,int Subject,CalendarEpisode[] Air,SourceCheck[] Sites){
    // The last good catalogue survives a partial scan for display only.
    // Media acquisition uses current Sites exclusively.
    public SourceCheck[] Recent {get;init;}=[];
}

public sealed partial class Store {
    void InitComparison()=>Exec("""
        CREATE TABLE IF NOT EXISTS tracking_proof(
            show_id TEXT PRIMARY KEY, payload TEXT NOT NULL
        )
        """);
    TrackProof? Proof(string show){
        if(!MigrationTable("tracking_proof"))return null;
        using var q=Cmd("SELECT payload FROM tracking_proof WHERE show_id=$0",show);
        return q.ExecuteScalar() is string raw?JsonSerializer.Deserialize<TrackProof>(raw):null;
    }
    int Ordinal(ShowRow show,BangumiEntry? entry){
        if(entry!=null)return WatchSeason(show,entry);
        var parsed=SourceMatching.Parse(show.Site);
        return parsed.Invalid?0:Math.Max(1,parsed.Season);
    }
    internal static int CalendarShift(string title,IEnumerable<int> episodes,CalendarEpisode[] calendar){
        if(SourceMatching.Cour(title)<2)return 0;
        // Bangumi can legitimately omit the episode schedule for a newly
        // linked or incomplete subject. In that case the verified source
        // catalogue is the episode authority; its numbers are already in the
        // season coordinate system, so do not reject the refresh as an
        // ambiguous offset.
        if(calendar.Length==0)return 0;
        return MappedSeasonOffset(episodes,calendar);
    }
    internal static int MappedSeasonOffset(IEnumerable<int> episodes,CalendarEpisode[] calendar){
        var nums=episodes.Distinct().ToArray();
        if(calendar.Length==0||nums.Length==0||calendar.GroupBy(x=>x.Episode).Any(g=>g.Count()>1)||
           calendar.GroupBy(x=>x.Sort).Any(g=>g.Count()>1))throw new InvalidDataException("分部需要完整且唯一的 Bangumi 季内集号。");
        var season=calendar.Select(x=>x.Episode).ToHashSet();
        var mapped=calendar.ToDictionary(x=>x.Sort,x=>x.Episode);
        bool direct=nums.All(season.Contains);
        bool total=nums.All(mapped.ContainsKey);
        if(direct&&!total)return 0;
        if(total){
            var shifts=nums.Select(n=>mapped[n]-n).Distinct().ToArray();
            if(shifts.Length==1&&(!direct||shifts[0]==0)&&shifts[0] is >=-10000 and <=10000)return shifts[0];
        }
        throw new InvalidDataException("季内集号与连号无法唯一对应，未登记为缺集。");
    }

    Task<CalendarEpisode[]> LoadAir(string show,int subject,CancellationToken token)=>
        LoadTrackedAir(show,subject,token);
    internal async Task<CalendarEpisode[]> LoadTrackedAir(string show,int subject,CancellationToken token,HttpClient? transport=null){
        if(subject<=0)return [];
        void NoteFailure(Exception e){
            const string host="api.bgm.tv";
            watchOutcome?.Note(host,e,true);
            if(e.Message.Contains("403")||e.Message.Contains("429")||e.Message.Contains("401")){
                InitOnlineWatch();PauseWatchHost(host,e);
            }else WatchConnectionIssue(host,e);
        }
        try{
            CheckSubjectSearch();
            Action<int?>? observe=EpisodeMetadataDue(subject)?count=>{
                token.ThrowIfCancellationRequested();
                if(BangumiFor(show)==subject)RecordEpisodeMetadata(subject,count);
            }:null;
            var air=await TrackingCalendar.ReadTracked(subject,token,observe,NoteFailure,transport).ConfigureAwait(false);
            if(air.Length>0)return air;
        }catch(Exception e)when(e is InvalidDataException or IOException or HttpRequestException or TimeoutException or InvalidOperationException or JsonException){
            NoteFailure(e);
        }
        return PriorSchedule(show,subject);
    }

    internal void SaveProof(ShowRow show,int season,int subject,CalendarEpisode[] air,SourceCheck[] sources){
        if(Shows().SingleOrDefault(s=>s.Id==show.Id)!=show||!show.Tracking||IsShowRemoved(show.Id)||
           (BangumiFor(show.Id)??0)!=subject)return;
        InitComparison();
        if(air.Length==0)air=PriorSchedule(show.Id,subject,season);
        TrackProof? old;
        try{old=Proof(show.Id);}catch(JsonException){old=null;}
        var now=DateTimeOffset.UtcNow;
        var current=sources.Where(s=>s.Selected.Length>0).Select(s=>s.Provider).ToHashSet();
        var prior=old!=null&&old.Title==show.Site&&old.Season==season&&old.Subject==subject?
            RecentCatalogs(old,now).Where(s=>!current.Contains(s.Provider)).DistinctBy(s=>s.Provider).ToArray():[];
        Exec("INSERT OR REPLACE INTO tracking_proof VALUES($0,$1)",show.Id,
            JsonSerializer.Serialize(new TrackProof(now,show.Site,season,subject,air,sources){Recent=prior}));
    }
    internal static WatchDifference Difference(ShowRow s,int season,int subject,TrackProof? proof,int[]? local,DateTimeOffset now,
        EpisodeCoverage? coverage=null){
        var p=proof!=null&&proof.Title==s.Site&&proof.Subject==subject&&proof.Season==season?proof:null;
        var air=p?.Air??[];
        var sites=p?.Sites??[];
        var today=DateOnly.FromDateTime(now.ToOffset(TimeSpan.FromHours(8)).DateTime);
        var due=coverage?.Aired??new EpisodeWindow(air,today).Aired;
        var available=coverage?.Available??[];
        int[] missing=local==null?[]:available.Except(local).ToArray();
        int[] unconfirmed=local==null?[]:due.Except(local).Except(available).ToArray();
        var simplified=sites.Where(s=>s.CatalogSource=="").SelectMany(x=>x.Simplified).Intersect(missing).Order().ToArray();
        static string Format(int[] list)=>list.Length==0?"—":string.Join("、",list.Take(18))+(list.Length>18?" 等 "+list.Length+" 集":"");
        static string High(int[] nums)=>nums.Length==0?"—":nums.Max().ToString();
        string status=season==0?"季号待核":local==null?"未盘点素材":p==null?"尚未查站":
            p.At>now||now-p.At>TimeSpan.FromHours(8)?"上次记录，待刷新":
            !s.Download?"只追踪":missing.Length>0?(simplified.Length>0?"已见简中 · 待验附件":
                sites.Any(x=>x.CatalogSource!=""&&x.Selected.Intersect(missing).Any())?"公开目录已见 · 待核授权线路":"已见新集 · 等简中"):
            available.Length==0?"未找到可核分集":unconfirmed.Length>0?"仅排期领先":"可核来源未见缺集";
        var detail=string.Join("\n",sites.Select(x=>x.Provider+" · "+x.Search+" · "+x.Detail));
        if(coverage?.Animeko is {Length:>0} observations){
            foreach(var sight in observations)detail+="\n"+sight.Provider+" · 已见正片 "+Format(sight.Episodes)+"（仅观察）";
            if(s.Download&&simplified.Length==0&&observations.Any(sight=>sight.Episodes.Intersect(missing).Any()))
                status="订阅目录已见 · 待核授权线路";
        }
        if(coverage?.Mikan is {Length:>0} episodes){
            detail+="\n蜜柑目录 · 已见正片 "+Format(episodes)+"（仅观察）";
            if(s.Download&&simplified.Length==0&&episodes.Intersect(missing).Any())status="蜜柑目录已见 · 待核授权线路";
        }
        return new(s.Id,s.Site,season,subject,s.Download&&s.Upload?"追踪 / 下载 / 投稿":s.Download?"追踪 / 下载":"只追踪",
            subject==0?"未关联":air.Length==0?"未取得":High(due),local==null?"未盘点":High(local),High(available),
            Format(missing),Format(unconfirmed),status,
            $"本机已有：{(local==null?"未盘点":Format(local))}　站点已列：{Format(available)}　缺集含简中标记：{Format(simplified)}\n"+detail,
            p?.At.ToLocalTime().ToString("MM-dd HH:mm")??"—"){
            UpdatedThrough=coverage?.UpdatedThrough,SourceLatest=coverage?.SourceLatest,TotalEpisodes=coverage?.TotalEpisodes,
            TotalEstimated=coverage?.TotalEstimated==true
        };
    }
    public WatchDifference[] TrackingComparison(string? folder,CancellationToken token=default){
        InitShelf();
        var owners=Shows().Where(x=>!IsOfflineSample(x)).ToArray();
        // A packaged report is display-only. It is never a trusted discovery, an
        // input to a current calendar lookup or a way to grant source permissions.
        var saved=ReportPreview();
        var files=folder==null?null:TrackedLocalFiles.Scan(folder,owners,token);
        var calendar=BangumiEntries().ToDictionary(x=>x.Id);
        var jobs=Intakes().Where(j=>j.State=="ready"&&File.Exists(j.Source)).ToLookup(j=>(j.Show,j.Season));
        var downloads=new List<WatchReceipt>();
        if(MigrationTable("watch_play")){
            using var q=Cmd("SELECT receipt FROM watch_play");
            using var r=q.ExecuteReader();
            while(r.Read()){
                if(JsonSerializer.Deserialize<WatchReceipt>(r.GetString(0)) is {} receipt&&File.Exists(receipt.Source))downloads.Add(receipt);
            }
        }
        var now=DateTimeOffset.UtcNow;
        var result=new List<WatchDifference>();
        foreach(var s in owners.Where(s=>s.Tracking&&!IsShowRemoved(s.Id))){
            token.ThrowIfCancellationRequested();
            int id=BangumiFor(s.Id)??0;
            int season=Ordinal(s,calendar.GetValueOrDefault(id));
            var local=files?.GetValueOrDefault(s.Id)?.Union(jobs[(s.Id,season)].Select(j=>j.Episode))
                .Union(downloads.Where(x=>x.Subject==id&&x.Gap.Id==s.Id&&x.Gap.Season==season).Select(x=>x.Gap.Episode))
                .Union(PublicVodShelf.LocalEpisodes(s.Id,id,season,token)).Order().ToArray();
            var current=Proof(s.Id);
            var prior=current??saved.GetValueOrDefault(s.Id);
            var label=calendar.GetValueOrDefault(id) is {Chinese.Length:>0} entry?entry.Chinese:
                string.IsNullOrWhiteSpace(s.Local)?s.Site:s.Local;
            var diff=Difference(s,season,id,prior,local,now,EpisodeProgress(s,season,id,current,now)) with{Name=label};
            if(current!=null&&current.Subject==id&&current.Title==s.Site&&current.Season==season&&
               current.At<=now&&now-current.At<=TimeSpan.FromHours(8))diff=diff with{FreshLocal=true};
            result.Add(current==null&&prior!=null&&diff.Checked!="—"?diff with{
                Detail="随包核对记录 · 不是本次联网结果。\n"+diff.Detail,Checked="随包 "+diff.Checked
            }:diff);
        }
        return result.OrderByDescending(r=>r.Missing!="—").ThenByDescending(r=>r.PlanOnly!="—").ThenBy(r=>r.Name).ToArray();
    }
    static Dictionary<string,TrackProof> ReportPreview(){
        try{
            string path=Path.Combine(AppContext.BaseDirectory,"tracking-report.json");
            if(!File.Exists(path))return new();
            MediaEngine.RejectLinks(path);
            using var f=File.OpenRead(path);
            if(f.Length is <=0 or >4194304)return new();
            var rows=JsonSerializer.Deserialize<Dictionary<string,TrackProof>>(f,new JsonSerializerOptions{AllowDuplicateProperties=false,MaxDepth=12});
            if(rows==null||rows.Values.Any(p=>p?.Sites==null||p.Air==null||p.Air.Any(a=>a==null)||
                p.Sites.Any(s=>s?.Numbers==null||s.Simplified==null)))return new();
            return rows;
        }catch(Exception e)when(e is JsonException or IOException or UnauthorizedAccessException or InvalidDataException){return new();}
    }
    public async Task InspectTrackedAsync(IProgress<string>? progress,CancellationToken token){
        ShelfStopped();
        InitShelf();InitOnlineWatch();
        var start=Control();
        var lockFile=Path.GetFullPath(db.DataSource)+".public-watch.lock";
        MediaEngine.RejectLinks(lockFile);
        using var lease=new FileStream(lockFile,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        var list=Shows().Where(s=>s.Tracking&&!IsOfflineSample(s)&&!IsShowRemoved(s.Id)).ToArray();
        int visited=0;
        foreach(var item in list){
            token.ThrowIfCancellationRequested();
            if(Control()!=start)throw new InvalidOperationException("队列模式已变，停止核对。");
            if(!Shows().Contains(item)||IsShowRemoved(item.Id))continue;
            int id=BangumiFor(item.Id)??0;
            int season=Ordinal(item,BangumiEntries().FirstOrDefault(x=>x.Id==id));
            progress?.Report($"核对 {++visited}/{list.Length} · {item.Site}");
            if(season==0||IsReviewBlocked(item.Id,season)||Pauses().Any(p=>p.Paused&&
                (p.Scope=="preparation"||p.Scope=="show"&&p.Key==item.Id)))continue;
            void Guard(){
                token.ThrowIfCancellationRequested();
                if(Control()!=start||!Shows().Contains(item)||IsShowRemoved(item.Id)||(BangumiFor(item.Id)??0)!=id)
                    throw new InvalidOperationException("名单或运行状态已变。");
            }
            try{
                var air=await LoadAir(item.Id,id,token).ConfigureAwait(false);
                Guard();
                var checks=await InspectSourcesCore(item.Id,season,()=>new WatchHandler(this,Guard,catalogRequest:true),null,token,air).ConfigureAwait(false);
                Guard();
                foreach(var c in checks.Where(c=>c.NeedsVerification)){
                    var p=SourceProviders().FirstOrDefault(x=>x.Name==c.Provider);
                    if(p!=null&&LookupAddress(p,"") is {} u){InitOnlineWatch();PauseWatchHost(u.IdnHost,c.Search+" "+c.Detail);}
                }
                SaveProof(item,season,id,air,checks);
            }catch(Exception ex)when(ex is InvalidDataException or ArgumentException or InvalidOperationException or HttpRequestException or IOException){
                if(Control()!=start)throw;
                SaveProof(item,season,id,[],[new("查询","本次未完成","请检查标题、季号或来源配置。")]);
            }
        }
    }
}
