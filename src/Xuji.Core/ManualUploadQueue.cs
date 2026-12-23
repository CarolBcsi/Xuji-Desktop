namespace Xuji.Core;

public sealed record ManualUploadQueueEntry(string Collection,int Episode,bool Removed,int Position);

public sealed partial class Store {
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
            if(NativePosts(uid).Any(p=>p.Collection.ToString()==collection&&p.Episode==episode))
                throw new InvalidOperationException("本集已领取、已提交或待核，不能移出或恢复；其他未开始项目可以编辑。");
            ManualUploadQueueTable();
            Exec("""
                INSERT INTO manual_upload_queue(uid,collection,episode,removed,position) VALUES($0,$1,$2,$3,$4)
                ON CONFLICT(uid,collection,episode) DO UPDATE SET removed=excluded.removed,position=excluded.position
                """,uid,collection,episode,removed,position);
            Event("MANUAL_UPLOAD_QUEUE",$"账号 {uid} · 合集 {id} 第 {episode} 集 · "+(removed?"移出自动上传名单":"恢复到自动上传名单"));
            return true;
        });
    }
    public void ReorderManualUploadQueue(long uid,IReadOnlyList<(string Collection,int Episode)> ordered){
        ReorderManualUploadQueue(uid,ordered,ordered);
    }
    public void ReorderManualUploadQueue(long uid,IReadOnlyList<(string Collection,int Episode)> ordered,
        IReadOnlyList<(string Collection,int Episode)> expectedCurrentOrder){
        if(uid<=0||ordered==null||ordered.Any(x=>!long.TryParse(x.Collection,out var id)||id<=0||x.Episode<=0)||
           ordered.Distinct().Count()!=ordered.Count||expectedCurrentOrder==null||
           expectedCurrentOrder.Any(x=>!long.TryParse(x.Collection,out var id)||id<=0||x.Episode<=0)||
           expectedCurrentOrder.Distinct().Count()!=expectedCurrentOrder.Count||
           !ordered.ToHashSet().SetEquals(expectedCurrentOrder))throw new ArgumentException("上传顺序包含重复或无效项目。");
        Atomic(()=>{
            var before=expectedCurrentOrder.Select((item,index)=>(item,index)).ToDictionary(x=>x.item,x=>x.index);
            var after=ordered.Select((item,index)=>(item,index)).ToDictionary(x=>x.item,x=>x.index);
            foreach(var post in NativePosts(uid)){
                var key=(post.Collection.ToString(),post.Episode);
                if(before.TryGetValue(key,out var oldPosition)&&after.TryGetValue(key,out var newPosition)&&oldPosition!=newPosition)
                    throw new InvalidOperationException("本集已领取、已提交或待核；不能移动当前项目，只能调整其他未开始项目。");
            }
            ManualUploadQueueTable();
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
        string collection,int episode,bool removed){
        if(uid<=0||activeOrder==null||!long.TryParse(collection,out var id)||id<=0||episode<=0||
           activeOrder.Any(x=>!long.TryParse(x.Collection,out var group)||group<=0||x.Episode<=0)||
           activeOrder.Distinct().Count()!=activeOrder.Count||
           (removed?activeOrder.Contains((collection,episode)):!activeOrder.Contains((collection,episode))))
            throw new ArgumentException("上传顺序包含重复或无效项目。");
        Atomic(()=>{
            if(NativePosts(uid).Any(p=>p.Collection.ToString()==collection&&p.Episode==episode))
                throw new InvalidOperationException("本集已领取、已提交或待核，不能移出或恢复；其他未开始项目可以编辑。");
            ManualUploadQueueTable();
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
