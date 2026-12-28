using System.Buffers.Binary;
using System.Text.Json;

namespace Xuji.Core;

// A latest entry is a hint to read the bound episode list sooner. It never
// creates a binding, source episode, gap, media route, or upload task.
internal sealed record AniChLatest(long Id,string Title,int Episode,bool Available,DateTimeOffset? AirDate);
internal sealed record AniChLatestReport(DateTimeOffset CheckedAt,DateTimeOffset? ReceivedAt,int? Advanced);

public static partial class AniChClient {
    internal static async Task<AniChLatest[]> LatestAsync(string token,CancellationToken ct,HttpMessageHandler? transport=null){
        if(string.IsNullOrWhiteSpace(token))throw new InvalidOperationException("请先登录 AniCh。");
        var (status,body,_)=await Send(HttpMethod.Get,"/bangumi/latest",token,null,ct,transport,catalog:true).ConfigureAwait(false);
        RequireSuccess(status,"更新目录");
        return ReadLatest(body);
    }
    internal static AniChLatest[] ReadLatest(byte[] body){
        var rows=new List<AniChLatest>();
        void Add(long id,string title,long episode,bool available,double date){
            if(rows.Count>=1000)throw BadMetadata();
            if(id>0&&episode is >=1 and <=99999&&title.Length is >0 and <=512&&!title.Any(char.IsControl))
                rows.Add(new(id,title,(int)episode,available,Air(date)));
        }
        if(QueryJson(body,out var root)){
            var list=root.ValueKind==JsonValueKind.Array?root:root.TryGetProperty("data",out var data)?data:default;
            if(list.ValueKind!=JsonValueKind.Array||list.GetArrayLength()>1000)throw BadMetadata();
            foreach(var item in list.EnumerateArray()){
                if(item.ValueKind!=JsonValueKind.Object)throw BadMetadata();
                double date=0;
                if(item.TryGetProperty("airdate",out var at)&&at.ValueKind!=JsonValueKind.Null&&
                    (at.ValueKind!=JsonValueKind.Number||!at.TryGetDouble(out date)))throw BadMetadata();
                Add(Count(item,"id"),Str(item,"title"),Count(item,"ep","episode"),
                    item.TryGetProperty("status",out var status)&&status.ValueKind==JsonValueKind.True,date);
            }
            return rows.ToArray();
        }
        RejectHtml(body);
        foreach(var (field,wire,_,bytes) in Proto.Read(body,strict:true)){
            if(field!=1||wire!=2)continue;
            int seen=0;long id=0,ep=0;double date=0;string title="";bool active=false;
            foreach(var (key,kind,n,b) in Proto.Read(bytes,strict:true)){
                if(key is not (1 or 2 or 3 or 4 or 7))continue;
                if((seen&(1<<key))!=0)throw BadMetadata();
                seen|=1<<key;
                switch(key,kind){
                    case (1,0) when n<=1:active=n==1;break;
                    case (2,0):id=n;break;
                    case (3,0):ep=n;break;
                    case (4,1):date=BinaryPrimitives.ReadDoubleLittleEndian(b);break;
                    case (7,2):title=Proto.Text(b);break;
                    default:throw BadMetadata();
                }
            }
            Add(id,title,ep,active,date);
        }
        return rows.ToArray();
    }
}

public sealed partial class Store {
    internal static bool AniChUpdateSeen(AniChWatchWork work,int shift,EpisodeWindow window,
        AniChLatest[] recent,DateTimeOffset now){
        if(shift is < -10000 or >10000||work.Episodes.Length==0)return false;
        var matches=recent.Where(r=>r.Id==work.Id).ToArray();
        if(matches.Any(r=>r.Title!=work.Title))return false;
        return matches.GroupBy(x=>x.Episode).Any(g=>!work.Episodes.Contains(g.Key)&&
            window.Allows(g.Key+shift)&&g.All(r=>r.Available&&r.AirDate<=now&&r.AirDate>=now.AddDays(-7)));
    }

    internal AniChLatestReport? AniChLastUpdate(){
        if(!MigrationTable("anich_latest_check"))return null;
        using var q=Cmd("SELECT checked,observed,advanced FROM anich_latest_check WHERE id=1");
        using var r=q.ExecuteReader();
        return r.Read()?new(DateTimeOffset.FromUnixTimeSeconds(r.GetInt64(0)),
            r.IsDBNull(1)?null:DateTimeOffset.FromUnixTimeSeconds(r.GetInt64(1)),r.IsDBNull(2)?null:r.GetInt32(2)):null;
    }

    internal async Task<int> ReviewAniChLatest(long generation,CancellationToken ct,HttpMessageHandler? transport=null){
        ct.ThrowIfCancellationRequested();
        bool Active()=>Control()==("simulation",generation)&&Dispatch().Mode==WorkMode.Prepare&&
            SourceDownloadAllowed("AniCh")&&AniChCatalogPause()==""&&!Pauses().Any(p=>p.Paused&&p.Scope=="preparation");
        if(!Active()||!MigrationTable("anich_episode_notes")||AniChAccount()==null)return 0;
        var epoch=SourcePolicyEpoch();
        var now=DateTimeOffset.UtcNow;
        bool Due()=>AniChLastUpdate() is not {} last||now>=last.CheckedAt.AddMinutes(30);
        if(!Due())return 0;
        // Skip active reads, failure backoff, pending changes and shows already
        // due. Resolve IDs only for recent, authorised, exact local bindings.
        var plans=WatchStatuses().Where(s=>s.Failures==0&&s.Season>0&&s.Due>now.AddMinutes(10)&&
            s.Status.StartsWith("读集 ",StringComparison.Ordinal)).ToArray();
        if(plans.Length==0)return 0;
        var bindings=new Dictionary<OnlineWatchStatus,AniChWatchWork>();
        var activeShows=Shows().Where(s=>s.Tracking&&s.Download).Select(s=>s.Id).ToHashSet();
        foreach(var state in plans){
            ct.ThrowIfCancellationRequested();
            if(activeShows.Contains(state.Show)&&BangumiFor(state.Show)==state.Subject&&
                RecentAniChCatalog(state.Show,state.Season,now) is {} work)bindings.Add(state,work);
        }
        if(bindings.Count==0)return 0;
        void Check(){
            ct.ThrowIfCancellationRequested();
            if(!Active()||SourcePolicyEpoch()!=epoch)throw new InvalidOperationException("AniCh 授权或追踪条件已变化。");
        }
        if(!Atomic(()=>{
            Check();
            if(!Due())return false;
            Exec("""
                CREATE TABLE IF NOT EXISTS anich_latest_check(
                    id INTEGER PRIMARY KEY CHECK(id=1),checked INTEGER,observed INTEGER,advanced INTEGER)
                """);
            Exec("INSERT OR REPLACE INTO anich_latest_check VALUES(1,$0,NULL,NULL)",now.ToUnixTimeSeconds());
            return true;
        }))return 0;
        var rows=await AniChWatchQuery(Check,ct,(login,guard)=>
            ReadAniChMetadata(()=>AniChClient.LatestAsync(login,ct,transport),guard,ct)).ConfigureAwait(false);
        Check();
        var at=DateTimeOffset.UtcNow;
        var today=DateOnly.FromDateTime(at.ToOffset(TimeSpan.FromHours(8)).DateTime);
        var ids=rows.Select(x=>x.Id).ToHashSet();
        return Atomic(()=>{
            Check();
            var plansNow=WatchStatuses().ToHashSet();
            int count=0;
            foreach(var (state,before) in bindings.Where(x=>ids.Contains(x.Value.Id))){
                if(!plansNow.Contains(state)||state.Due<=at||BangumiFor(state.Show)!=state.Subject||
                    RecentAniChCatalog(state.Show,state.Season,at) is not {ObservedAt:{} seen} work||
                    work.Id!=before.Id||work.Title!=before.Title||work.ObservedAt!=before.ObservedAt||
                    Proof(state.Show) is not {} proof||
                    proof.Sites.Where(s=>s.AniChScreened&&s.CatalogWork==CatalogWorkKey(work.Link)).ToArray() is not [var source]||
                    !AniChUpdateSeen(work,source.Shift,new EpisodeWindow(proof.Air,today),rows,at))continue;
                var due=at.AddSeconds(5*count);
                if(seen.AddMinutes(10)>due)due=seen.AddMinutes(10);
                if(due>=state.Due)continue;
                WatchSave(state with{Due=DateTimeOffset.FromUnixTimeSeconds(WatchCatalogBackoff.Deadline(due)),
                    Status="AniCh 有分集更新，等待核对本季目录"});
                count++;
            }
            Exec("UPDATE anich_latest_check SET observed=$0,advanced=$1 WHERE id=1 AND checked=$2",
                at.ToUnixTimeSeconds(),count,now.ToUnixTimeSeconds());
            if(count>0)Event("ANICH_LATEST",$"发现 {count} 部已追踪作品有新分集，已提前复查计划。");
            return count;
        });
    }
}
