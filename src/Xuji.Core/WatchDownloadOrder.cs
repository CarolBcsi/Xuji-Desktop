namespace Xuji.Core;

public sealed partial class Store {
    sealed record WatchGroup(List<SourceRoute> Routes,WatchReceipt? Missing,bool RepairTier,WatchOriginal? Original,
        bool Accelerated=false);

    IEnumerable<(ShowRow Owner,int Gap,bool Accelerated,bool RepairTier)> RotateWatchOwners(ShowRow[] owners,HashSet<string> repairShows,
        Dictionary<string,int> gaps){
        // Preserve Shows() order for the first pass. A show with a large
        // backlog gets one fresh turn before its peers, even across restarts.
        foreach(bool repair in new[]{true,false}){
            // An owner can have both repair and ordinary episodes. Keep its
            // ordinary cursor position even when one episode needs repair.
            var tier=owners.Where(x=>x.Tracking&&x.Download&&(!repair||repairShows.Contains(x.Id))).ToArray();
            if(tier.Length==0)continue;
            using var query=Cmd("SELECT last_show FROM watch_download_cursor WHERE repair=$0",repair?1:0);
            var last=query.ExecuteScalar() as string;
            int start=Array.FindIndex(tier,x=>x.Id==last)+1;
            bool fast=gaps.Count>0&&GapTurnAvailable(repair?1:0);
            if(fast){
                for(int i=0;i<tier.Length;i++){
                    var owner=tier[(i+start)%tier.Length];
                    if(gaps.TryGetValue(owner.Id,out int episode))yield return (owner,episode,i>0,repair);
                }
            }
            // A rejected gap cannot promote an unrelated episode. The owner
            // keeps its ordinary place for the rest of its eligible backlog.
            for(int i=0;i<tier.Length;i++)yield return (tier[(i+start)%tier.Length],0,false,repair);
        }
    }

    // Called under the existing auto-feed file lease. A slow probe can take
    // longer than the retry window. Alternate new episodes with the oldest
    // eligible retry across ticks, including after a process restart.
    async Task<WatchGroup?> NextWatchGroup(Action<string> waiting,CancellationToken ct){
        Exec("""
            CREATE TABLE IF NOT EXISTS watch_download_turn(
                id INTEGER PRIMARY KEY CHECK(id=1),prefer_retry INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS watch_download_cursor(
                repair INTEGER PRIMARY KEY CHECK(repair IN (0,1)), last_show TEXT NOT NULL);
            """);
        InitGapTurns();
        var now=DateTimeOffset.UtcNow;
        var clock=new HashSet<(string,int,int)>();
        var retries=new Dictionary<(string,int,int),long>();
        using(var query=Cmd("SELECT show,season,episode,due FROM watch_retry"))
        using(var rows=query.ExecuteReader())while(rows.Read()){
            var key=(rows.GetString(0),rows.GetInt32(1),rows.GetInt32(2));
            long due=rows.GetInt64(3);
            if(due>now.UtcTicks)clock.Add(key);
            else retries[key]=due;
        }
        bool preferRetry;
        using(var query=Cmd("SELECT prefer_retry FROM watch_download_turn WHERE id=1"))
            preferRetry=retries.Count>0&&query.ExecuteScalar() is 1L;
        long oldest=retries.Count>0?retries.Values.Min():long.MaxValue;
        WatchGroup? fresh=null,retry=null;
        long best=long.MaxValue;
        bool Complete()=>preferRetry?retry!=null&&best==oldest:fresh!=null;
        bool Needed(string show,int season,int episode)=>fresh==null||
            retries.TryGetValue((show,season,episode),out var deadline)&&deadline<best;
        // Only WatchPlan can nominate routes. Keep all matching sources in
        // their original order for duration, subtitle and fallback checks.
        await foreach(var (route,missing,repairTier,original,accelerated) in WatchPlan(waiting,now,clock,
            retries.Keys,Complete,Needed,ct).ConfigureAwait(false)){
            var key=(route.Show,route.Season,route.Episode);
            bool tried=retries.TryGetValue(key,out long due);
            var group=tried?retry:fresh;
            if(group!=null){
                var first=group.Routes[0];
                if((first.Show,first.Season,first.Episode)==key&&group.Missing==missing&&group.Original==original){
                    group.Routes.Add(route);
                    continue;
                }
            }
            if(preferRetry?best==oldest:fresh!=null)break;
            if(!tried)fresh??=new([route],missing,repairTier,original,accelerated);
            else if(due<best){
                best=due;
                retry=new([route],missing,repairTier,original);
            }
        }
        var chosen=preferRetry?retry??fresh:fresh??retry;
        if(chosen==null)return null;
        ct.ThrowIfCancellationRequested();
        var head=chosen.Routes[0];
        Atomic(()=>{
            Exec("INSERT OR REPLACE INTO watch_retry VALUES($0,$1,$2,$3)",
                head.Show,head.Season,head.Episode,DateTimeOffset.UtcNow.AddMinutes(10).UtcTicks);
            // A first attempt which itself ran past ten minutes must not
            // instantly overtake the next show when no retry was waiting.
            Exec("INSERT OR REPLACE INTO watch_download_turn VALUES(1,$0)",retries.Count>0&&ReferenceEquals(chosen,fresh)?1:0);
            if(ReferenceEquals(chosen,fresh)){
                int lane=chosen.RepairTier?1:0;
                RecordGapTurn(lane,chosen.Accelerated);
                if(!chosen.Accelerated)Exec("INSERT OR REPLACE INTO watch_download_cursor VALUES($0,$1)",lane,head.Show);
            }
            return true;
        });
        return chosen;
    }
}
