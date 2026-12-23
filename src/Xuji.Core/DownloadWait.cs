namespace Xuji.Core;

public sealed record DownloadWaitRow(
    string Site,string Show,string Title,int Season,int Episode,string Kind,string State,
    DateTimeOffset FirstSeen,TimeSpan Waiting,int Failures,string Reason,DateTimeOffset? RetryAt){
    public string Part=>$"S{Season} · 第 {Episode} 集";
    public string First=>FirstSeen.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
    public string Duration=>Waiting.TotalDays>=1?$"{Waiting.Days} 天 {Waiting.Hours} 时 {Waiting.Minutes} 分":
        Waiting.TotalHours>=1?$"{Waiting.Hours} 时 {Waiting.Minutes} 分":$"{Waiting.Minutes} 分 {Waiting.Seconds} 秒";
    public string Retry=>RetryAt?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss")??"—";
}
public sealed record DownloadWaitReport(DownloadWaitRow[] Rows,IReadOnlyDictionary<string,int> Excluded);

public sealed partial class Store {
    // A projection only: never claim, retry, seed, or reset the source clocks.
    public DownloadWaitReport DownloadWaitStatus(DateTimeOffset now){
        if(now==default)throw new ArgumentOutOfRangeException(nameof(now));
        var excluded=new Dictionary<string,int>();
        using(var query=Cmd("SELECT 1 FROM sqlite_master WHERE type='table' AND name='discovery_gap'"))
            if(query.ExecuteScalar()==null)return new([],excluded);
        return Atomic(()=>WaitSnapshot(now,excluded));
    }
    DownloadWaitReport WaitSnapshot(DateTimeOffset now,Dictionary<string,int> excluded){
            var rows=new List<DownloadWaitRow>();
            var gaps=ReadGaps();
            if(gaps.Count==0)return new DownloadWaitReport([],excluded);
            var allowed=Dispatch().Receive;
            var discovery=Discoveries(now).ToDictionary(d=>(d.Site,d.Id,d.Season));
            var assignments=Intakes().ToDictionary(j=>(j.Site,j.Show,j.Season,j.Episode));
            var blocked=IneligibleEpisodes();
            var watches=Inbox().Where(i=>i.Status is "等待" or "复检").ToDictionary(i=>i.Gap);
            var mirrors=MirrorJobs().GroupBy(x=>x.Offer.Gap).Select(x=>x.First())
                .Where(x=>x.State is "等待" or "退避" or "传输中" or "待复核").ToDictionary(x=>x.Offer.Gap);
            var delivered=new HashSet<(string,int,int)>();
            using(var present=Cmd("SELECT 1 FROM sqlite_master WHERE type='table' AND name='sample_delivery'"))
            if(present.ExecuteScalar()!=null){
                using var delivery=Cmd("SELECT show_id,season,episode FROM sample_delivery");
                using var reader=delivery.ExecuteReader();
                while(reader.Read())delivered.Add((reader.GetString(0),reader.GetInt32(1),reader.GetInt32(2)));
            }
            void Exclude(string reason)=>excluded[reason]=excluded.GetValueOrDefault(reason)+1;
            var subscribed=SubscribedEpisodes();
            foreach(var gap in gaps){
                var key=(gap.Site,gap.Id,gap.Season);
                var part=(gap.Id,gap.Season,gap.Episode);
                if(!discovery.TryGetValue(key,out var row)){Exclude("没有详情证据");continue;}
                if(row.Status!="可信"){Exclude(row.Status);continue;}
                if(!allowed){Exclude("当前模式不接收");continue;}
                if(blocked.Contains(part)){Exclude("审核剔除或已有投稿记录");continue;}
                if(delivered.Contains(part)){Exclude("已绑定成片");continue;}
                var job=assignments.GetValueOrDefault((gap.Site,gap.Id,gap.Season,gap.Episode));
                if(job?.State=="ready"){Exclude("已接收");continue;}
                var first=job!=null&&job.FirstSeen<gap.FirstSeen?job.FirstSeen:gap.FirstSeen;
                if(first>now||first<=DateTimeOffset.UnixEpoch){Exclude("等待时间异常");continue;}
                var watch=watches.GetValueOrDefault(gap);
                if(job==null&&watch==null&&mirrors.TryGetValue(gap,out var mirror)){
                    rows.Add(new(gap.Site,gap.Id,row.Title,gap.Season,gap.Episode,gap.Kind,"镜像"+mirror.State,first,now-first,
                        mirror.Failures,mirror.Note,mirror.Retry));
                    continue;
                }
                if(job==null&&watch==null&&!subscribed(gap.Id,gap.Season,gap.Episode)){Exclude("未订阅");continue;}
                var state=job?.State switch{
                    null=>watch==null?"待接收":"收件"+watch.Status,"queued"=>"已排队","copying"=>"接收中",
                    "retry" when job.Due>now=>"退避等待","retry"=>"已到重试时间",
                    "review"=>"待人工核对",_=>null
                };
                if(state==null){Exclude("接收状态未知");continue;}
                var reason=job?.Error switch{
                    null or ""=>watch?.Note??"—","IOException"=>"读写异常","FileNotFoundException"=>"文件不存在",
                    "UnauthorizedAccessException"=>"没有文件访问权限","DirectoryNotFoundException"=>"目录不存在",
                    "Win32Exception"=>"媒体工具启动失败",var text=>text
                };
                rows.Add(new(gap.Site,gap.Id,row.Title,gap.Season,gap.Episode,gap.Kind,state,first,now-first,
                    job?.Failures??0,reason,job?.State=="retry"&&job.Due>DateTimeOffset.UnixEpoch?job.Due:job==null&&watch?.Due>0?DateTimeOffset.FromUnixTimeMilliseconds(watch.Due):null));
            }
            return new DownloadWaitReport(rows.OrderBy(x=>x.FirstSeen).ThenBy(x=>x.Site,StringComparer.Ordinal)
                .ThenBy(x=>x.Show,StringComparer.Ordinal).ThenBy(x=>x.Season).ThenBy(x=>x.Episode).ToArray(),excluded);
    }
}

