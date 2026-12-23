namespace Xuji.Core;
public sealed record SubscriptionRow(int Episode,string Provider,string Gap,string Origin,bool Included,bool Before,bool Changed,bool Received,bool Review,bool CanReceive,string Next);
public sealed record SubscriptionSheet(string Show,int Season,string Title,string Intent,long Generation,EpisodeRule Rule,SubscriptionRow[] Rows,string Stamp);
public sealed record SubscriptionPlan(SubscriptionSheet Previous,SubscriptionSheet Proposed,string Stamp);

public sealed partial class Store {
    static readonly EpisodeRule AllEpisodes=new("全季","");
    static readonly EpisodeRule NoEpisodes=new("跳过","1+");
    public EpisodeRule Subscription(string show,int season){
        if(!MigrationTable("episode_subscription"))return AllEpisodes;
        using var q=Cmd("SELECT mode,expression FROM episode_subscription WHERE show=$0 AND season=$1",show,season);
        using var r=q.ExecuteReader();
        if(!r.Read())return AllEpisodes;
        if(r.GetValue(0) is string mode&&r.GetValue(1) is string expression){
            try{
                var rule=EpisodeRule.Parse(mode,expression);
                if(mode!="全季"&&rule.Expression==expression)return rule;
            }catch(ArgumentException){}
        }
        throw new InvalidDataException("本季订阅记录异常，新收件已关闭，请核对资料库。");
    }
    // Damage to one season must not make another season unavailable. In a
    // combined queue a malformed entry has no new intake rights, never full.
    internal EpisodeRule ReceptionRule(string show,int season){
        try{return Subscription(show,season);}
        catch(InvalidDataException){return NoEpisodes;}
    }
    Func<string,int,int,bool> SubscribedEpisodes(){
        if(!MigrationTable("episode_subscription"))return (_,_,n)=>AllEpisodes.Includes(n);
        var cache=new Dictionary<(string,int),EpisodeRule>();
        return (id,season,episode)=>{
            if(!cache.TryGetValue((id,season),out var rule))
                cache[(id,season)]=rule=ReceptionRule(id,season);
            return rule.Includes(episode);
        };
    }
    long SubscriptionRevision(string show,int season){
        if(!MigrationTable("episode_subscription"))return 0;
        using var q=Cmd("SELECT coalesce(max(id),0) FROM events WHERE kind='EPISODE_SUBSCRIPTION' AND substr(detail,1,length($0))=$0",
            show+" S"+season+" · ");
        return (long)q.ExecuteScalar()!;
    }
    public SubscriptionSheet ReadSubscription(string show,int season,CancellationToken token=default){
        SubscriptionSheet? sheet=null;
        ReadHome(()=>{
            token.ThrowIfCancellationRequested();
            var rule=Subscription(show,season);
            var received=new HashSet<int>();
            var review=RouteSnapshot(show,season,token,received);
            var rows=review.Rows.Select(r=>{
                token.ThrowIfCancellationRequested();
                bool included=rule.Includes(r.Episode);
                return new SubscriptionRow(r.Episode,r.Provider,r.Gap,r.Origin,included,included,false,received.Contains(r.Episode),
                    r.Review,r.CanReceive,r.Next);
            }).ToArray();
            var stamp=SweepHash(new{review.Stamp,rule,rows});
            sheet=new(show,season,review.Title,review.Intent,review.Generation,rule,rows,stamp);
        });
        return sheet!;
    }
    public SubscriptionPlan PreviewSubscription(SubscriptionSheet report,string mode,string expression,CancellationToken token=default){
        var proposed=EpisodeRule.Parse(mode,expression);
        var current=ReadSubscription(report.Show,report.Season,token);
        if(current.Intent!="stopped")throw new InvalidOperationException("请先全部停止，再调整分集订阅。");
        if(SweepHash(current)!=SweepHash(report))throw new InvalidOperationException("订阅或来源已变化，请刷新重选。");
        var rows=current.Rows.Select(r=>{
            token.ThrowIfCancellationRequested();
            bool included=proposed.Includes(r.Episode);
            if(included==r.Included)return r;
            return r with{Included=included,Changed=true,CanReceive=false,
                Next=r.Review?r.Next:r.Received?"保留已接收副本":included?"加入范围，仍须核对缺集和权限":"仅观察，不再新收件"};
        }).ToArray();
        var stamp=SweepHash(new{current.Stamp,proposed,rows});
        return new(current,current with{Rule=proposed,Rows=rows,Stamp="draft:"+stamp},stamp);
    }
    public void ApplySubscription(SubscriptionPlan plan,CancellationToken token=default)=>Atomic(()=>{
        var requested=plan.Proposed.Rule;
        var expected=PreviewSubscription(plan.Previous,requested.Mode,requested.Expression,token);
        if(SweepHash(expected)!=SweepHash(plan))throw new InvalidOperationException("预览内容已变化，请刷新重选。");
        var old=expected.Previous;
        var rule=expected.Proposed.Rule;
        if(old.Rule==rule)throw new InvalidOperationException("订阅范围未变化。");
        token.ThrowIfCancellationRequested();
        Exec("""
            CREATE TABLE IF NOT EXISTS episode_subscription(
                show TEXT NOT NULL,season INTEGER NOT NULL,mode TEXT NOT NULL,expression TEXT NOT NULL,
                PRIMARY KEY(show,season))
            """);
        if(rule.Mode=="全季")Exec("DELETE FROM episode_subscription WHERE show=$0 AND season=$1",old.Show,old.Season);
        else Exec("INSERT OR REPLACE INTO episode_subscription VALUES($0,$1,$2,$3)",old.Show,old.Season,rule.Mode,rule.Expression);
        Event("EPISODE_SUBSCRIPTION",$"{old.Show} S{old.Season} · {rule.Mode} · 当前清单变更 {expected.Proposed.Rows.Count(x=>x.Changed)} 集");
        token.ThrowIfCancellationRequested();
        return true;
    });
}
