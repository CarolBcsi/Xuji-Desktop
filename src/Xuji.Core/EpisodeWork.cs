namespace Xuji.Core;

public sealed record EpisodeTarget(string Site,string Id,int Season,string Account="");
public sealed record EpisodeStamp(EpisodeTarget Target,DateTimeOffset LastGood,long Generation,string? Batch,long Revision){
    public long SubscriptionRevision{get;internal init;}
    public string? FullRevision{get;internal init;}
}
public sealed record EpisodeWork(EpisodeStamp Stamp,string Title,string Status,EpisodeSheet Sheet,int[] Candidates,int[] Occupied,
    IReadOnlyDictionary<int,string> FullPlan,bool Full,DateTimeOffset? OldestArchive);
public sealed record EpisodePick(EpisodeStamp Stamp,int[] Episodes){
    public bool IsFull{get;internal init;}
}

public sealed partial class Store {
    // A missing account means site-only preview, not an empty or verified account.
    CaptureView? EpisodeArchive(EpisodeTarget target){
        if(target.Account=="")return null;
        var view=CaptureOverview(target.Account);
        if(!view.Assessment.Complete)throw new InvalidOperationException(view.Assessment.Message);
        if(view.Changes.Any(x=>x.Manual&&x.SiteId==target.Id&&x.Season==target.Season))
            throw new InvalidOperationException("跨轮稿件身份冲突或缺失，请先在档案汇总人工核对，不能作为缺集接收。");
        if(!view.Session.Collections.Any(c=>c.SiteId==target.Id&&c.Season==target.Season))
            throw new InvalidOperationException("本轮档案缺少该番季的合集归属，不能合并。");
        return view;
    }
    public EpisodeWork ReadEpisodeWork(EpisodeTarget target){
        var now=DateTimeOffset.UtcNow;
        var control=Control();
        var evidence=ReadEpisodeEvidence(target.Site,target.Id,target.Season,now);
        if(evidence.LastGood==null)throw new InvalidOperationException("无可信详情。");
        var detail=evidence.Detail;
        if(!evidence.Bound&&target.Account!="")throw new InvalidOperationException("先在发现与差集核准该番季，再对照账号。");
        var view=EpisodeArchive(target);
        var session=view?.Session;
        var archive=view?.Rows.Where(x=>x.SiteId==target.Id&&x.Season==target.Season).ToArray();
        var sheet=EpisodeMatrix.Build(detail,archive);
        var recorded=(archive??[]).Select(x=>x.Episode).ToHashSet();
        var candidates=evidence.Requested.Except(evidence.Occupied).Except(recorded)
            .Except(detail.Local).Except(detail.Rendered).Except(detail.Published).Except(detail.Review)
            .Intersect(detail.Episodes).Order().ToArray();
        var stamp=new EpisodeStamp(target,evidence.LastGood.Value,control.Generation,session?.Id,session?.Revision??0){SubscriptionRevision=SubscriptionRevision(target.Id,target.Season)};
        bool full=evidence.Bound&&FullCompletion(target.Id)&&!IsShowRemoved(target.Id);
        var plan=new Dictionary<int,string>();
        if(full){
            stamp=stamp with{FullRevision=FullRevision(target.Id)};
            var rule=ReceptionRule(target.Id,target.Season);
            var allowed=candidates.ToHashSet();
            var busy=evidence.Occupied.ToHashSet();
            var rend=detail.Rendered.ToHashSet();
            var observed=detail.Review.Concat(detail.Published).ToHashSet();
            bool fresh=evidence.LastGood<=now&&now-evidence.LastGood<=TimeSpan.FromMinutes(45)&&
                evidence.Status is "可信" or "暂停或停止" or "未授权下载";
            if(fresh){
                foreach(var entry in PlanFull(target.Id,detail.Episodes.Max(),detail.Episodes,detail.Local,target.Season)){
                    int n=entry.Episode;
                    plan[n]=entry.Action is "审核剔除" or "本地复用"?entry.Action:
                        rend.Contains(n)?"已有成片":recorded.Contains(n)||observed.Contains(n)?"先核实稿件":
                        busy.Contains(n)?"已安排":!rule.Includes(n)?"未订阅":entry.Action=="待下载"?(allowed.Contains(n)?"可选收件":"暂不接收"):entry.Action;
                }
            }
        }
        if(Control()!=control)throw new InvalidOperationException("运行代次变化，请刷新。");
        return new(stamp,detail.Title,evidence.Status,sheet,candidates,evidence.Occupied,plan,full,
            session?.Pages.Select(p=>p.Captured).Concat(session.Collections.Select(c=>c.Captured)).Min());
    }
    public EpisodePick PrepareEpisodePick(EpisodeStamp stamp,IEnumerable<int> episodes){
        var list=episodes.ToArray();
        if(list.Length is <1 or >200||list.Distinct().Count()!=list.Length)
            throw new InvalidOperationException("请一次选择 1 到 200 个不同的可收件集。");
        var current=ReadEpisodeWork(stamp.Target);
        if(current.Stamp!=stamp||list.Except(current.Candidates).Any())
            throw new InvalidOperationException("所选集已占用、已有稿件或证据变化，请刷新后重选。");
        return new(stamp,list);
    }
    // Also run inside WatchInbox's existing transaction after the user confirms the file dialogs.
    DateTimeOffset? ValidateEpisodePick(EpisodePick pick,DiscoveryRow current,DiscoveryEpisode[] selected,bool bind,long generation){
        var stamp=pick.Stamp;var target=stamp.Target;
        if(bind||generation!=stamp.Generation||stamp.SubscriptionRevision!=SubscriptionRevision(target.Id,target.Season)||current.LastGood!=stamp.LastGood||!current.Bound||
            (current.Site,current.Id,current.Season)!=(target.Site,target.Id,target.Season)||
            !selected.Select(x=>x.Episode).Order().SequenceEqual(pick.Episodes.Order()))
            throw new InvalidOperationException("交接内容变化，逐集收件仅可准备原选集，请重新选择。");
        if(pick.IsFull&&!PrepareFullIntake(stamp).Episodes.SequenceEqual(pick.Episodes))
            throw new InvalidOperationException("整部补全的可收件集已变化，请返回「快照分集明细」重新预选。");
        var view=EpisodeArchive(target);
        if(view?.Session.Id!=stamp.Batch||(view?.Session.Revision??0)!=stamp.Revision||
            view?.Rows.Any(x=>x.SiteId==target.Id&&x.Season==target.Season&&pick.Episodes.Contains(x.Episode))==true)
            throw new InvalidOperationException("最新档案已变化或已有稿件，未安排收件。");
        return view?.Session.Pages.Select(x=>x.Captured).Concat(view.Session.Collections.Select(x=>x.Captured)).Min();
    }
}
