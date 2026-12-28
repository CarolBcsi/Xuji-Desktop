namespace Xuji.Core;

public sealed partial class Store {
    // Only the separately enabled, authorized online preparation loop calls this.
    // A dry-run worker, a calendar match and an observed chapter are not grants.
    public async Task<string> AutoFeedTickAsync(string defaultTail,CancellationToken token=default){
        token.ThrowIfCancellationRequested();
        var start=Control();
        if(start.Intent!="simulation"||Dispatch().Mode!=WorkMode.Prepare)
            return "准备接收未运行，未发起下载。";
        if(!string.Equals(Path.GetFullPath(db.DataSource),Path.GetFullPath(RuntimePaths.Database),StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("自动接收仅支持本机当前资料库。");

        // Serialize across processes without holding a database transaction over I/O.
        string path=Path.GetFullPath(db.DataSource)+".auto-feed.lock";
        MediaEngine.RejectLinks(path);
        FileStream lease;
        try{lease=File.Open(path,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);}
        catch(IOException){return "自动接收正在运行或资料库锁不可用。";}
        using var owned=lease;
        token.ThrowIfCancellationRequested();
        if(Control()!=start)return "已切换运行代次，未接收。";
        var refreshed=await PollAutoFeed(start,FeedTransport,token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if(Control()!=start)return "已切换运行代次，未接收。";
        Exec("""
            CREATE TABLE IF NOT EXISTS auto_feed_clock(
                show TEXT NOT NULL,season INTEGER NOT NULL,visited INTEGER NOT NULL,
                due INTEGER NOT NULL,failures INTEGER NOT NULL,PRIMARY KEY(show,season))
            """);
        var clock=new Dictionary<(string,int),(long Visited,long Due,int Failures)>();
        using(var cmd=Cmd("SELECT show,season,visited,due,failures FROM auto_feed_clock"))
        using(var r=cmd.ExecuteReader())
            while(r.Read())clock.Add((r.GetString(0),r.GetInt32(1)),(r.GetInt64(2),r.GetInt64(3),r.GetInt32(4)));

        var now=DateTimeOffset.UtcNow;
        var allowed=Shows().Where(x=>x.Tracking&&x.Download&&BangumiFor(x.Id) is >0).Select(x=>x.Id).ToHashSet();
        var attachments=FeedObservations().Where(e=>e.Mp4!="")
            .Select(e=>(e.Show,e.Season,e.Episode,e.Source)).ToHashSet();
        var tasks=DiscoveryQueue(now)
            .Where(g=>allowed.Contains(g.Id)&&(g.Site=="FSDM"||attachments.Contains((g.Id,g.Season,g.Episode,g.Site))))
            .Select(g=>(g.Id,g.Season)).Distinct()
            .Where(k=>clock.GetValueOrDefault(k).Due<=now.UtcTicks)
            .OrderBy(k=>clock.GetValueOrDefault(k).Visited)
            .ThenBy(k=>k.Id,StringComparer.Ordinal).ThenBy(k=>k.Season).ToArray();
        var held=OnlineWatchHolds().ToHashSet(StringComparer.OrdinalIgnoreCase);
        string? skipped=null;
        foreach(var key in tasks){
            token.ThrowIfCancellationRequested();
            if(Control()!=start||!Dispatch().Receive)return "已停止或切换模式，未继续接收。";
            string label=$"{key.Id} S{key.Season}";
            void Save(int delay,int failures){
                var at=DateTimeOffset.UtcNow;
                Exec("INSERT OR REPLACE INTO auto_feed_clock VALUES($0,$1,$2,$3,$4)",
                    key.Id,key.Season,at.UtcTicks,at.AddSeconds(delay).UtcTicks,failures);
            }
            int prior=Math.Clamp(clock.GetValueOrDefault(key).Failures,0,7);
            AutoFeedRoute? route;
            FsdmPlan? page;
            string host;
            try{
                (route,page)=ReadFeedPlan(key.Id,key.Season,true);
                host=route?.Host??FsdmHost;
                if(held.Contains(host))throw new InvalidOperationException("下载站点等待复核。");
            }catch(Exception e)when(e is InvalidOperationException or InvalidDataException or ArgumentException){
                skipped??=label+" · 缺集或来源未满足接收条件。";
                Save(60,prior);
                continue;
            }
            label+=$" E{(route?.Route??page!.Route).Episode} · {host}";
            bool started=false,resolving=false;
            long id;
            try{
                var tails=Intakes().Where(x=>x.Show==key.Id&&x.Season==key.Season&&x.State=="ready")
                    .Select(x=>(x.Tail,x.TailHash)).Distinct().Take(2).ToArray();
                var chosen=await AutomaticTail.SelectAsync(defaultTail,tails,ConfiguredEncoder(),token).ConfigureAwait(false);
                string tail=CheckedShelfFile(chosen.Path);
                using var pin=File.OpenRead(tail);
                if(!AutoTailSettings.AllowedSize(pin)||
                   chosen.Digest!=null&&await MirrorHash(pin,token).ConfigureAwait(false)!=chosen.Digest)
                    throw new InvalidDataException("片尾不可用或内容已变化。");
                token.ThrowIfCancellationRequested();
                if(Control()!=start||(route?.Ticket??page!.Ticket).Generation!=start.Generation||OnlineWatchHolds().Contains(host))
                    return "代次或来源状态已变化，未继续接收。";
                // Reserve cooldown before sending; a crash does not immediately retry.
                Save(300,prior);
                if(route==null){
                    resolving=true;
                    try{route=await ResolveFsdmArrival(page!,token).ConfigureAwait(false);}
                    catch(InvalidDataException ex)when(ex.Data.Contains(FsdmNoDirect)){
                        token.ThrowIfCancellationRequested();
                        route=ReadAlternate(page!);
                        if(route==null)throw;
                        host=route.Host;
                        label+=$" → {route.Route.Provider} · {host}";
                        Event("AUTO_FEED_ALTERNATE",label+" · 原站无直接附件，按本季顺序选用已授权订阅");
                    }
                    resolving=false;
                }
                Event("AUTO_FEED_START",label);
                started=true;
                var progress=new FeedBatchProgress(bytes=>Event("AUTO_FEED_PROGRESS",$"{label} · {bytes/1048576} MiB"));
                id=await PrepareAutoFeedAsync(route,tail,true,token,progress).ConfigureAwait(false);
            }catch(OperationCanceledException)when(token.IsCancellationRequested){
                Save(60,prior);
                Event("AUTO_FEED_STOP",label);
                throw;
            }catch(Exception ex)when(ex is IOException or HttpRequestException or InvalidOperationException or
                UnauthorizedAccessException or InvalidDataException or ArgumentException or OperationCanceledException or TimeoutException){
                int seconds=Math.Min(3600,(resolving?300:60)*(1<<prior));
                Save(seconds,Math.Min(7,prior+1));
                bool review=started&&ex is InvalidDataException;
                if(review)PauseWatchHost(host);
                var why=resolving?(OnlineWatchHolds().Contains(host)?"原站暂停待复核":
                    $"未确认唯一的同站正片或授权变化，{seconds/60} 分钟后再检查"):
                    !started?"未找到唯一可用片尾，检查默认片尾或历史指纹":
                    review?"响应或文件校验失败，站点暂停待复核":
                    $"接收暂缓，{seconds/60} 分钟后再检查";
                Event("AUTO_FEED_DEFER",label+" · "+why);
                if(started||resolving)return label+" · "+why;
                skipped??=label+" · "+why;
                continue;
            }
            // Intake + route proof have already committed; never count this as publication.
            Save(30,0);
            return $"{label} 已交给接收队列 #{id}，等待拼接。";
        }
        if(defaultTail==""&&TrackedLocalFiles.Locate() is {} folder&&
           await ReceiveVod(folder,null,token,true).ConfigureAwait(false) is {} vod)return vod;
        return refreshed??skipped??"等待已授权来源的正片、可信缺集或下次检查。优先简中，繁中候补，遵循本季字幕设置。";
    }

    // Progress<T> can queue callbacks after Store.Dispose; report synchronously here.
    sealed class FeedBatchProgress(Action<long> write):IProgress<long>{
        long last=Environment.TickCount64;
        public void Report(long value){
            long now=Environment.TickCount64;
            if(now-last<30000)return;
            last=now;
            write(value);
        }
    }
}
