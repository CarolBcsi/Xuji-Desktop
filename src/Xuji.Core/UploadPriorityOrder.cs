using System.Globalization;

namespace Xuji.Core;

// The order changes no authorization. Tie each preference to the original
// account, local show, subject and collection. A rebind must not inherit it.
internal sealed record UploadPriorityTarget(string Collection,int Episode,string Show,int Subject){
    internal bool ReadyOnly {get;init;}
    internal bool WholeSeries=>Episode==0&&!ReadyOnly;
}
internal sealed partial class UploadPriorityOrder {
    internal const int Limit=256;
    internal static readonly UploadPriorityOrder Empty=new([]);
    internal IReadOnlyList<UploadPriorityTarget> Targets {get;}
    readonly Dictionary<(string,int),int> positions=new();
    internal UploadPriorityOrder(IEnumerable<UploadPriorityTarget> rows){
        Targets=rows.ToArray();
        for(int i=0;i<Targets.Count;i++){
            var x=Targets[i];
            if(i>=Limit||!ArchiveCapture.Id(x.Collection)||x.Episode is <0 or >100000||
               string.IsNullOrWhiteSpace(x.Show)||x.Subject<=0||!positions.TryAdd((x.Collection,x.Episode),i))
                throw new InvalidDataException("本机优先排片数据不完整，请重新核对。");
        }
        firstWhole=firstWaiting=FindWhole(_=>true);
    }
    internal bool Any=>Targets.Count>0;
    internal bool Contains(string collection,int episode)=>positions.ContainsKey((collection,episode));
    internal int Rank(string collection,int episode){
        if(!Any)return int.MaxValue;
        return Math.Min(positions.GetValueOrDefault((collection,episode),int.MaxValue),
            positions.GetValueOrDefault((collection,0),int.MaxValue));
    }
    internal int Rank(long collection,int episode)=>!Any?int.MaxValue:Rank(collection.ToString(CultureInfo.InvariantCulture),episode);
    internal int Rank(CreatorQueueItem row)=>Rank(row.Collection,row.Episode);
    internal UploadPriorityOrder Change(string collection,int episode,UploadPriorityTarget? first){
        if(collection==""){
            if(episode!=0||first!=null)throw new ArgumentException("只可清空全部优先顺序。");
            return Empty;
        }
        if(!ArchiveCapture.Id(collection)||episode is <0 or >100000||
           first!=null&&(first.Collection!=collection||first.Episode!=episode))
            throw new ArgumentException("合集或集号无效。");
        var others=Targets.Where(t=>t.Collection!=collection||t.Episode!=episode).ToArray();
        if(first==null)return new(others);
        if(others.Length>=Limit)throw new InvalidOperationException("优先列表已满，请先取消部分优先项。");
        return new(others.Prepend(first));
    }
}

// A queue pass tells us which rows can run. It can never establish that a
// whole series is finished. All upload lanes share the same directory proof.
internal sealed record UploadPriorityTurn(UploadPriorityOrder Order,int Candidate){
    internal static readonly UploadPriorityTurn None=new(UploadPriorityOrder.Empty,int.MaxValue);
    internal int First=>Math.Min(Candidate,Order.RequiredRank);
    internal bool Active=>First<int.MaxValue;
    internal bool Allows(string collection,int episode)=>!Active||Order.Rank(collection,episode)<=First;
    internal bool Allows(long collection,int episode)=>!Active||Order.Rank(collection,episode)<=First;
    internal bool Allows(CreatorQueueItem row)=>Allows(row.Collection,row.Episode);
    internal static UploadPriorityTurn For(UploadPriorityOrder order,IEnumerable<CreatorQueueItem> choices,
        IEnumerable<(long Collection,int Episode)> other){
        if(!order.Any)return None;
        int best=int.MaxValue;
        foreach(var row in choices)best=Math.Min(best,order.Rank(row));
        foreach(var key in other)best=Math.Min(best,order.Rank(key.Collection,key.Episode));
        return new(order,best);
    }
}

internal sealed partial class NativeAutoSlot {
    internal IEnumerable<(long,int)> CurrentPriorityClaims(){
        if(Volatile.Read(ref parallelSeries) is {} transfer)yield return(transfer.Request.Collection,transfer.Item.Episode);
        if(Volatile.Read(ref claiming) is {} row&&long.TryParse(row.Collection,out var id))yield return(id,row.Episode);
    }
    UploadPriorityTurn priorityTurn=UploadPriorityTurn.None;
    internal UploadPriorityTurn PriorityTurn {
        get=>Volatile.Read(ref priorityTurn);
        set=>Volatile.Write(ref priorityTurn,value);
    }
}

public sealed partial class Store {
    internal UploadPriorityOrder UploadPriorities(long uid){
        if(uid<=0||!MigrationTable("native_upload_priority"))return UploadPriorityOrder.Empty;
        var saved=new List<UploadPriorityTarget>();
        string mode=HasPriorityMode()?"ready_only":"0";
        using(var query=Cmd($"SELECT season,ep,show_id,subject,{mode} FROM native_upload_priority WHERE uid=$0 ORDER BY position",uid))
        using(var rows=query.ExecuteReader()){
            while(rows.Read()){
                if(saved.Count>=UploadPriorityOrder.Limit)throw new InvalidDataException("优先列表超过上限。");
                saved.Add(new(rows.GetString(0),rows.GetInt32(1),rows.GetString(2),rows.GetInt32(3)){
                    ReadyOnly=rows.GetInt32(1)==0&&rows[4] is long value&&value==1
                });
            }
        }
        if(saved.Count==0)return UploadPriorityOrder.Empty;
        var shows=Shows().ToLookup(s=>s.Season);
        var subjects=NativeSubjectsFor(uid);
        return new(saved.Where(x=>shows[x.Collection].Count()==1&&shows[x.Collection].Single().Id==x.Show&&
            subjects.GetValueOrDefault(x.Show)==x.Subject));
    }
    bool HasPriorityMode(){
        using var query=Cmd("PRAGMA table_info(native_upload_priority)");
        using var rows=query.ExecuteReader();
        while(rows.Read())if(rows.GetString(1)=="ready_only")return true;
        return false;
    }
    internal UploadPriorityOrder ChangeUploadPriority(long uid,UploadPriorityOrder expected,string collection,int episode,
        bool clear,NativeAutoSlot? permit,CreatorDirectory directory,bool? readyOnly=null){
        if(uid<=0)throw new InvalidOperationException("请先登录投稿账号。");
        return Atomic(()=>{
            if(!NativeRepairPlan.CurrentTimestamp(directory.Captured,DateTimeOffset.UtcNow))
                throw new InvalidOperationException("账号目录已过期，请先同步。");
            var current=UploadPriorities(uid);
            if(!current.Targets.SequenceEqual(expected.Targets))throw new InvalidOperationException("优先列表已变化，请先刷新。");
            if(readyOnly!=null&&(clear||episode!=0||!current.Contains(collection,0)))
                throw new InvalidOperationException("仅能调整当前整部优先的放行方式。");
            UploadPriorityTarget? target=null;
            if(!clear&&readyOnly==null){
                if(!ArchiveCapture.Id(collection)||!long.TryParse(collection,out long id)||
                    directory.Seasons.Count(x=>x.Id==id&&x.State==0)!=1)
                    throw new InvalidOperationException("请先核对本账号的有效合集。");
                var owners=NativeAutoSlot.Preview(this,uid).Where(x=>x.Collection==collection)
                    .Concat(NativeAutoSlot.PreviewSingleSplits(this,uid).Where(x=>x.Collection==collection&&
                        episode>0&&x.Episode==episode).Select(x=>(x.Show,x.Subject,x.Collection))).Distinct().ToArray();
                if(owners.Length!=1||permit!=null&&(!permit.Continuous||!permit.SameScope(this,uid,DateTimeOffset.UtcNow)||
                   !(episode==0?permit.HasCollection(id):permit.CoversEpisode(id,episode))))
                    throw new InvalidOperationException("请核对合集绑定、投稿开关和本轮允许的范围。");
                if(episode>0&&(permit?.IsClaiming(id,episode)==true||ManualUploadQueue(uid).Any(x=>
                   x.Collection==collection&&x.Episode==episode&&x.Removed)))
                    throw new InvalidOperationException("在途或已移出的集不能优先。");
                target=new(collection,episode,owners[0].Show,owners[0].Subject){
                    ReadyOnly=episode==0&&current.Targets.Any(t=>t.Collection==collection&&t.Episode==0&&t.ReadyOnly)
                };
            }
            var result=readyOnly is {} only?new UploadPriorityOrder(current.Targets.Select(x=>
                x.Collection==collection&&x.Episode==0?x with{ReadyOnly=only}:x)):current.Change(collection,episode,target);
            Exec("""
                CREATE TABLE IF NOT EXISTS native_upload_priority(
                    uid INTEGER NOT NULL, season TEXT NOT NULL, ep INTEGER NOT NULL CHECK(ep>=0),
                    show_id TEXT NOT NULL, subject INTEGER NOT NULL, position INTEGER NOT NULL,
                    ready_only INTEGER NOT NULL DEFAULT 0 CHECK(ready_only IN (0,1)),
                    PRIMARY KEY(uid,season,ep), UNIQUE(uid,position))
                """);
            if(!HasPriorityMode())Exec("ALTER TABLE native_upload_priority ADD COLUMN ready_only INTEGER NOT NULL DEFAULT 0 CHECK(ready_only IN (0,1))");
            Exec("DELETE FROM native_upload_priority WHERE uid=$0",uid);
            int index=0;
            foreach(var x in result.Targets)
                Exec("INSERT INTO native_upload_priority(uid,season,ep,show_id,subject,position,ready_only) VALUES($0,$1,$2,$3,$4,$5,$6)",
                    uid,x.Collection,x.Episode,x.Show,x.Subject,index++,x.ReadyOnly?1:0);
            return result;
        });
    }
}
