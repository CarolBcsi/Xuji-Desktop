namespace Xuji.Core;

// Scoped to a single read. Nothing here is an authorization, claim, or saved
// route. Collect the reasons in the same branches that evaluate the queue.
internal sealed class EpisodeSourceProbe(int episode){
    internal int Episode=>episode;
    internal Dictionary<string,string> Conditions {get;}=new(StringComparer.Ordinal);
    internal Dictionary<string,int> Ranks {get;}=new(StringComparer.Ordinal);
    internal Dictionary<string,string> HeldHosts {get;}=new(StringComparer.Ordinal);
    internal string? Preferred {get;set;}
}

internal sealed record EpisodeSourceDecision(RouteChoice[] Choices,int Eligible,string Candidate,string? PreferredSource,
    string Reason,string Next,DateTimeOffset? RetryAt,bool WaitingSimplified);

public sealed partial class Store {
    internal EpisodeSourceDecision ExplainEpisodeSources(RouteReview report,int episode,CancellationToken token=default){
        EpisodeSourceDecision result=null!;
        ReadHome(()=>{
            var current=FreshRoute(report,token);
            var probe=new EpisodeSourceProbe(episode);
            var choices=ReadRouteChoices(current,episode,token,probe);
            var owner=ShelfShow(current.Show,current.Season);
            int? subject=BangumiFor(current.Show);
            var entry=subject is >0?BangumiEntries().FirstOrDefault(x=>x.Id==subject):null;
            string scope=!owner.Tracking?"未开启追踪":!owner.Download?"本番未开下载":
                IsOfflineSample(owner)?"离线样片":entry==null?"待关联 Bangumi":
                WatchSeason(owner,entry)!=current.Season?"季号待核对":"";
            var state=ReadQueueSourceState();
            var preview=scope==""?QueueDownloadPreview(owner,subject!.Value,current.Season,state,probe)
                .GetValueOrDefault(episode):null;
            token.ThrowIfCancellationRequested();
            bool wait=preview?.WaitingSimplified==true;
            string preferred=wait?"":preview?.Candidate??"";
            int eligible=probe.Ranks.Count;
            var active=choices.FirstOrDefault(c=>c.Winner);
            string? first=active==null?null:probe.Conditions.GetValueOrDefault(active.Source);
            string reason=scope!=""?scope:wait?preview!.Status:
                preferred!=""?first is {Length:>0}?"检索首选受限 · "+first:
                    active?.Source!=probe.Preferred?"按字幕优先级改选":current.Pin!=""?"使用本季固定来源":"按字幕优先级和来源顺序选择":
                preview?.RefreshRequired==true?"需更新分集":first is {Length:>0}?first:
                probe.Conditions.Count>0?probe.Conditions.Values.First():
                choices.Any(c=>c.Reason.StartsWith("版本已排除",StringComparison.Ordinal))?"版本已排除":
                current.Pin!=""?"固定来源本集不可用":"没有可用分集";
            WatchHostStatus[] statuses=probe.HeldHosts.Count==0?[]:WatchHostStatuses();
            for(int index=0;index<choices.Length;index++){
                var choice=choices[index];
                string automatic;
                if(probe.Conditions.TryGetValue(choice.Source,out var blocked)){
                    automatic=blocked!=""?blocked:wait?"等待简中":choice.Source==probe.Preferred?"优先候选":
                        probe.Preferred is {} pick&&probe.Ranks[choice.Source]>probe.Ranks[pick]?"备选 · 字幕优先级低":"备选 · 来源顺序靠后";
                    if(probe.HeldHosts.TryGetValue(choice.Source,out var host)&&
                        statuses.FirstOrDefault(h=>h.Held&&WatchHostPaused([h.Host],host)) is {} held)
                        automatic+=" · "+held.ReviewLabel(state.Now);
                }else if(scope!=""&&(choice.Winner||choice.Reason.StartsWith("备选",StringComparison.Ordinal)))automatic=scope;
                else automatic=choice.Reason.StartsWith("版本已排除",StringComparison.Ordinal)?"版本已排除":choice.Reason;
                choices[index]=choice with{Automatic=automatic};
            }
            var retry=scope==""&&state.Retries.TryGetValue((owner.Id,current.Season,episode),out var at)?at:(DateTimeOffset?)null;
            string next=wait?"等简中查找结束，再核对繁中候补":preferred!=""?
                retry!=null?"到期后重新核对，仍需查重与验片":"候选仍需查重，验片时核对字幕、画质与时长":
                reason switch{
                    "本番未开下载" or "未开启追踪" or "本番已暂停"=>"在「我的追番」核对追踪和下载开关",
                    "仅搜索" or "已停用" or "线路已屏蔽" or "附件线路已屏蔽"=>"在「来源顺序」核对权限和线路黑名单",
                    "未适配自动下载"=>"在「来源顺序」查看可参与下载的来源",
                    "站点暂停待复核" or "播放线路暂停" or "附件站点暂停"=>"在「我的追番」查看受限原因与复查时间",
                    "固定来源本集不可用"=>"在「调整顺序」核对固定来源",
                    "待关联 Bangumi" or "季号待核对" or "匹配待确认"=>"核实作品关联与季号",
                    "需更新分集" or "待联网读集"=>"在「搜索与核对」更新所选分集",
                    "本集已跳过"=>"在「分集订阅」核对接收范围",
                    "排期待核" or "超过同季核实集数"=>"核对本季集数和播出日期",
                    "字幕待核对" or "字幕版本不符" or "版本已排除"=>"查看「字幕与版本」",
                    "走附件队列" or "离线样片"=>"在「按季工作台」核对本机接收",
                    "本集待复核"=>"先核对本集审核记录",
                    _=>"在「搜索与核对」核对作品与分集"
                };
            result=new(choices,eligible,preferred,probe.Preferred,reason,next,retry,wait);
        });
        return result;
    }
}
