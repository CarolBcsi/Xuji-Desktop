namespace Xuji.Core;

// A snapshot for guidance only. No subscription, source binding, gap or permission
// may be created from this projection. Only AutoFeedTickAsync can admit an item.
public sealed record DownloadReadiness(int Tracked,int Downloads,int Uploads,int Bound,int ExactPrimary,
    int DirectSources,int GrantedFeeds,int VerifiedFeeds,int EligibleGaps,bool Encoder,bool PrepareMode,
    bool Running,bool Paused,bool HasTailHistory,bool PrimaryHeld){
    public int Unbound=>Downloads-Bound;
    public string Next(bool sharedTail,bool receiving,bool watching){
        string stopped=Running?"先停止主队列，再":"";
        if(Tracked==0)return stopped+"在「Bangumi 名单」选择要追踪的番剧。";
        if(Downloads==0)return stopped+"为已追踪番剧打开下载；投稿不是下载条件。";
        if(Bound==0&&GrantedFeeds==0)return stopped+"到「Bangumi 名单」核对关联，或在「我的追番」展开批量选项并点「关联唯一匹配项」。";
        if(Paused)return "准备已暂停，请用「恢复准备」继续。";
        if(DirectSources==0&&GrantedFeeds==0){
            if(PrimaryHeld)return "番薯动漫已暂停，先核实站点状态，或核对已授权的备用订阅。";
            if(ExactPrimary>0)return stopped+"核对原站季号、固定来源及「自动订阅」授权；不自动恢复已撤销的订阅。";
            if(watching&&!Running)return "正在查集，等待唯一精确来源；未匹配的条目可在「来源与分集」核对。";
            return stopped+"点「启动自动查集」匹配原站，或在「来源与分集」选定作品并配置授权订阅。";
        }
        if(!Encoder)return stopped+"在「环境与路径」核对并采用同目录 FFmpeg 和 ffprobe。";
        if(!sharedTail&&!HasTailHistory)return "打开「自动拼接素材」，为快速版添加本机 MP4 并保存。";
        if(!PrepareMode)return stopped+"到「本地队列设置」选择并保存「仅准备」。此模式只在本机处理，不投稿。";
        if(!Running)return "在「本地队列设置」点「启动已保存的离线队列」，再回到「我的追番」开启附件接收。此操作不投稿。";
        if(!receiving)return "点击「允许自动下载已授权附件」，开始查集与接收；不会自动投稿。";
        if(EligibleGaps==0)return "暂未发现可接收缺集，请在「快照缺集对照」核对独立清单及有效期。";
        return "正在等待同集授权附件、片尾与版本校验；缺集数不是已下载数。";
    }
}

public sealed partial class Store {
    public DownloadReadiness DownloadSummary(CancellationToken token=default){
        token.ThrowIfCancellationRequested();
        DownloadReadiness? result=null;
        string? encoder=null;
        ReadHome(()=>{
            var now=DateTimeOffset.UtcNow;
            var flags=LibraryFlags();
            var tracked=Shows().Where(s=>s.Tracking&&!IsOfflineSample(s)&&!flags.GetValueOrDefault(s.Id).Removed).ToArray();
            var active=tracked.Where(s=>s.Download).ToDictionary(s=>s.Id);
            var subjects=BangumiEntries().ToDictionary(x=>x.Id);
            var bound=BangumiOwners().Where(x=>subjects.ContainsKey(x.Key)&&active.ContainsKey(x.Value))
                .ToDictionary(x=>x.Value,x=>subjects[x.Key]);
            var grants=AutoFeeds().ToDictionary(x=>(x.Show,x.Season,x.Source));
            var pauses=FeedPauses();
            var holds=OnlineWatchHolds().Concat(pauses.Select(x=>x.Host)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var blocked=pauses.Select(f=>f.Source).ToHashSet();
            var primary=new HashSet<string>();
            var direct=new HashSet<string>();
            int authorized=0,verified=0;
            // Inspect only seasons with a saved choice; do not scan providers for unbound shows.
            var selected=new List<(string Show,int Season)>();
            if(MigrationTable("source_page")){
                using var cmd=Cmd("SELECT DISTINCT show,season FROM source_page WHERE chosen<>''");
                using var reader=cmd.ExecuteReader();
                while(reader.Read())if(active.ContainsKey(reader.GetString(0)))selected.Add((reader.GetString(0),reader.GetInt32(1)));
            }
            foreach(var (show,season) in selected){
                token.ThrowIfCancellationRequested();
                if(IsShowRemoved(show)||IsReviewBlocked(show,season))continue;
                var pin=PinnedSource(show,season);
                foreach(var hit in SourceCandidates(show,season).Where(c=>c.Bound&&c.Verdict=="精确")){
                    if(!SourceDownloadAllowed(hit.Source))continue;
                    if(hit.Source=="FSDM")primary.Add(show);
                    if(pin!=""&&hit.Source!=pin||blocked.Contains(hit.Source))continue;
                    if(!grants.TryGetValue((show,season,hit.Source),out var grant)){
                        if(hit.Source=="FSDM"&&bound.TryGetValue(show,out var entry)){
                            try{
                                if(WatchSeason(active[show],entry)==season&&FsdmAvailable(hit))direct.Add(show);
                            }catch(InvalidDataException){} // An imported non-public page is not a direct adapter.
                        }
                        continue;
                    }
                    if(!grant.Download||!Uri.TryCreate(grant.Url,UriKind.Absolute,out var uri)||
                       uri.Scheme!=Uri.UriSchemeHttps||holds.Contains(uri.IdnHost)||grant.Binding!=AutoBinding(hit))continue;
                    authorized++;
                    if(grant.Revision!=""&&grant.Revision==CurrentPack(hit).Revision&&grant.Visited<=now.UtcTicks&&
                       grant.Due>now.UtcTicks&&grant.Failures==0)verified++;
                }
            }
            token.ThrowIfCancellationRequested();
            var running=Control().Intent=="simulation";
            var preparing=Dispatch().Mode==WorkMode.Prepare;
            var paused=Pauses().Any(p=>p.Paused&&p.Scope=="preparation");
            var gaps=running&&preparing&&!paused&&MigrationTable("discovery_gap")
                ?CurrentGaps(now).Count(g=>active.ContainsKey(g.Id)):0;
            var history=Intakes().Any(j=>j.State=="ready"&&active.ContainsKey(j.Show)&&j.Tail!=""&&j.TailHash!="");
            encoder=ConfiguredEncoder();
            result=new(tracked.Length,active.Count,active.Values.Count(x=>x.Upload),bound.Count,primary.Count,
                direct.Count,authorized,verified,gaps,false,preparing,running,paused,history,holds.Contains(FsdmHost));
        });
        // No disk checks while the snapshot is open; never launch a tool.
        token.ThrowIfCancellationRequested();
        return result! with{Encoder=encoder!=null&&Path.GetDirectoryName(encoder) is {} directory&&
            DetectPairs([directory]).Any(x=>string.Equals(x.Encoder,encoder,StringComparison.OrdinalIgnoreCase))};
    }
}
