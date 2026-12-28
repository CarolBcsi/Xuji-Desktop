namespace Xuji.Core;

public sealed record ManualUploadQueueEntry(string Collection,int Episode,bool Removed,int Position);

public sealed partial class Store {
    // A previous receipt normally locks a slot. An unsent revision is a
    // different operation: require the exact, still-executable review that
    // was displayed, inside the same transaction as the order change.
    void RequireQueueEdits(long uid,IEnumerable<(string Collection,int Episode)> changed,
        IReadOnlyList<CreatorQueueItem> displayed,NativeAutoSlot? scope,CreatorDirectory? directory){
        var keys=changed.ToHashSet();
        if(PendingHistoricalEdits(uid).Select(p=>p.Target).Concat(PendingHistoricalReposts(uid).Select(p=>p.Target))
            .Any(p=>keys.Contains((p.Collection.ToString(),p.Episode))))
            throw new InvalidOperationException("历史原稿已登记编辑，待回查期间不可调整。");
        var posts=NativePosts(uid).Where(p=>keys.Contains((p.Collection.ToString(),p.Episode)))
            .ToDictionary(p=>(p.Collection.ToString(),p.Episode));
        var revisions=displayed.Where(i=>i.Revision!=null&&keys.Contains((i.Collection,i.Episode)))
            .ToDictionary(i=>(i.Collection,i.Episode));
        if(posts.Keys.Any(k=>!revisions.ContainsKey(k)))
            throw new InvalidOperationException("本集已领取、已提交或待核；请调整其他未开始项目。");
        if(revisions.Count==0)return;
        if(scope is not {Continuous:true}||directory==null||!scope.SameScope(this,uid,DateTimeOffset.UtcNow))
            throw new InvalidOperationException("自动投稿范围已变化，请重新读取队列。");
        var aids=revisions.Values.Where(i=>i.HistoricalCandidate==null).Select(i=>i.Revision!.Aid).ToHashSet();
        var eligible=aids.Count==0?[]:ManagedRevisions(uid,scope,directory,onlyAids:aids);
        var historical=revisions.Values.Any(i=>i.HistoricalCandidate!=null)?
            HistoricalRepairTargets(uid,directory,includeParked:true):[];
        foreach(var (key,item) in revisions){
            var post=posts.GetValueOrDefault(key);
            if(item.HistoricalCandidate is {} source){
                if(post!=null||!historical.Contains(source.Target)||item!=source.QueueItem(item.Index-850000000)||
                    !scope.Includes(item)||source.Inspection is not {Code:"edit_attempt" or "repost_allowed",Cid:>0}||
                    HistoricalEvidence(source.Target)!=source.Inspection||
                    LocalEpisodeRender.Read(source.Local,out _)!=source.Render)
                    throw new InvalidOperationException("历史原稿身份、编辑依据或修订成片已变化，请重新读取队列。");
                continue;
            }
            if(post is not {Aid:>0,Stage:"已受理" or "已公开入集并核序" or "入集待核" or "等待排序" or "排序待核"}||
               !ValidRevisionDigest(post.Sha256)||item.Revision is not {CanSubmitRevision:true} prior||
               !ValidRevisionDigest(prior.Digest)||!ValidRevisionDigest(prior.Input?.Digest)||
               !eligible.Any(i=>i.Revision==prior&&i.Title==item.Title&&
                   i.Collection==item.Collection&&i.Episode==item.Episode&&i.File==item.File&&
                   (i.Parts??[]).SequenceEqual(item.Parts??[])))
                throw new InvalidOperationException("原稿、修订凭据或投稿状态已变化，请重新读取队列。");
        }
    }

    void ManualUploadQueueTable()=>Exec("""
        CREATE TABLE IF NOT EXISTS manual_upload_queue(
            uid INTEGER NOT NULL,collection TEXT NOT NULL,episode INTEGER NOT NULL CHECK(episode>0),
            removed INTEGER NOT NULL CHECK(removed IN (0,1)),position INTEGER NOT NULL,
            PRIMARY KEY(uid,collection,episode));
        """);

    public ManualUploadQueueEntry[] ManualUploadQueue(long uid){
        if(uid<=0)return [];
        ManualUploadQueueTable();
        using var query=Cmd("SELECT collection,episode,removed,position FROM manual_upload_queue WHERE uid=$0",uid);
        using var reader=query.ExecuteReader();
        var rows=new List<ManualUploadQueueEntry>();
        while(reader.Read()){
            var collection=reader.GetString(0);var episode=reader.GetInt32(1);
            if(!long.TryParse(collection,out var id)||id<=0||episode<=0)throw new InvalidDataException("本地上传顺序记录异常。");
            rows.Add(new(collection,episode,reader.GetInt32(2)==1,reader.GetInt32(3)));
        }
        return rows.OrderBy(x=>x.Position).ThenBy(x=>x.Collection,StringComparer.Ordinal).ThenBy(x=>x.Episode).ToArray();
    }

    public void SetManualUploadQueueItem(long uid,string collection,int episode,bool removed,int position){
        if(uid<=0||!long.TryParse(collection,out var id)||id<=0||episode<=0||position<0)
            throw new ArgumentException("上传队列项目身份无效。");
        Atomic(()=>{
            RequireQueueEdits(uid,[(collection,episode)],[],null,null);
            ManualUploadQueueTable();
            Exec("""
                INSERT INTO manual_upload_queue(uid,collection,episode,removed,position) VALUES($0,$1,$2,$3,$4)
                ON CONFLICT(uid,collection,episode) DO UPDATE SET removed=excluded.removed,position=excluded.position
                """,uid,collection,episode,removed,position);
            Event("MANUAL_UPLOAD_QUEUE",$"账号 {uid} · 合集 {id} 第 {episode} 集 · "+(removed?"移出自动上传名单":"恢复到自动上传名单"));
            return true;
        });
    }
    public void ReorderManualUploadQueue(long uid,IReadOnlyList<(string Collection,int Episode)> ordered)=>
        WriteQueueOrder(uid,ordered,null,[],null,null);
    public void ReorderManualUploadQueue(long uid,IReadOnlyList<(string Collection,int Episode)> ordered,
        IReadOnlyList<(string Collection,int Episode)> expectedCurrentOrder)=>
        WriteQueueOrder(uid,ordered,expectedCurrentOrder??throw new ArgumentNullException(nameof(expectedCurrentOrder)),[],null,null);
    internal void ReorderManualUploadQueue(long uid,IReadOnlyList<(string Collection,int Episode)> ordered,
        IReadOnlyList<CreatorQueueItem> displayed,NativeAutoSlot? scope,CreatorDirectory? directory)=>
        WriteQueueOrder(uid,ordered,displayed.Select(i=>(i.Collection,i.Episode)).ToArray(),displayed,scope,directory);
    void WriteQueueOrder(long uid,IReadOnlyList<(string Collection,int Episode)> ordered,
        IReadOnlyList<(string Collection,int Episode)>? expectedCurrentOrder,IReadOnlyList<CreatorQueueItem> displayed,
        NativeAutoSlot? scope,CreatorDirectory? directory){
        if(uid<=0||ordered==null||ordered.Any(x=>!long.TryParse(x.Collection,out var id)||id<=0||x.Episode<=0)||
           ordered.Distinct().Count()!=ordered.Count||expectedCurrentOrder!=null&&
           (expectedCurrentOrder.Count!=ordered.Count||!ordered.ToHashSet().SetEquals(expectedCurrentOrder)))
            throw new ArgumentException("上传顺序包含重复或无效项目。");
        Atomic(()=>{
            var changed=ordered.Where((item,n)=>expectedCurrentOrder==null||item!=expectedCurrentOrder[n]);
            RequireQueueEdits(uid,changed,displayed,scope,directory);
            if(ManualUploadQueue(uid).Any(i=>i.Removed&&ordered.Contains((i.Collection,i.Episode))))
                throw new InvalidOperationException("已移出项目发生变化，请重新读取队列。");
            for(int i=0;i<ordered.Count;i++){
                var item=ordered[i];
                Exec("""
                    INSERT INTO manual_upload_queue(uid,collection,episode,removed,position) VALUES($0,$1,$2,0,$3)
                    ON CONFLICT(uid,collection,episode) DO UPDATE SET position=excluded.position
                    """,uid,item.Collection,item.Episode,i);
            }
            Event("MANUAL_UPLOAD_QUEUE_ORDER",$"账号 {uid} · 已调整 {ordered.Count} 个待上传项目的顺序");
            return true;
        });
    }
    public void SaveManualUploadQueueState(long uid,IReadOnlyList<(string Collection,int Episode)> activeOrder,
        string collection,int episode,bool removed)=>
        SaveManualUploadQueueState(uid,activeOrder,collection,episode,removed,null,null,null);
    internal void SaveManualUploadQueueState(long uid,IReadOnlyList<(string Collection,int Episode)> activeOrder,
        string collection,int episode,bool removed,CreatorQueueItem? displayed,NativeAutoSlot? scope,CreatorDirectory? directory){
        if(uid<=0||activeOrder==null||!long.TryParse(collection,out var id)||id<=0||episode<=0||
           activeOrder.Any(x=>!long.TryParse(x.Collection,out var group)||group<=0||x.Episode<=0)||
           activeOrder.Distinct().Count()!=activeOrder.Count||
           (removed?activeOrder.Contains((collection,episode)):!activeOrder.Contains((collection,episode))))
            throw new ArgumentException("上传顺序包含重复或无效项目。");
        Atomic(()=>{
            RequireQueueEdits(uid,[(collection,episode)],displayed==null?[]:[displayed],scope,directory);
            var parked=ManualUploadQueue(uid).Where(i=>i.Removed).Select(i=>(i.Collection,i.Episode)).ToHashSet();
            if(activeOrder.Any(i=>i!=(collection,episode)&&parked.Contains(i)))
                throw new InvalidOperationException("已移出项目发生变化，请重新读取队列。");
            for(int position=0;position<activeOrder.Count;position++){
                var item=activeOrder[position];
                Exec("""
                    INSERT INTO manual_upload_queue(uid,collection,episode,removed,position) VALUES($0,$1,$2,0,$3)
                    ON CONFLICT(uid,collection,episode) DO UPDATE SET removed=0,position=excluded.position
                    """,uid,item.Collection,item.Episode,position);
            }
            if(removed){
                int position=activeOrder.Count;
                Exec("""
                    INSERT INTO manual_upload_queue(uid,collection,episode,removed,position) VALUES($0,$1,$2,1,$3)
                    ON CONFLICT(uid,collection,episode) DO UPDATE SET removed=1,position=excluded.position
                    """,uid,collection,episode,position);
            }
            Event("MANUAL_UPLOAD_QUEUE",$"账号 {uid} · 合集 {id} 第 {episode} 集 · "+(removed?"移出自动上传名单":"恢复到自动上传名单"));
            return true;
        });
    }
}
