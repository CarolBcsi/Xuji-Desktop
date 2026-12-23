using System.Text.Json;
using Microsoft.Data.Sqlite;
using Xuji.Core;

// Fault injection on the disposable synthetic SweepMediaTests fixture only.
// No media reads, writes, worker launches or queue operations.
public static class DeskDamage39 {
    public static async Task Run(string path,Action<bool,string> check){
        const string show="Sweep38";
        string temp=Path.GetFullPath(Path.GetTempPath());
        var parts=Path.GetRelativePath(temp,path).Split(Path.DirectorySeparatorChar);
        if(!Path.IsPathFullyQualified(path)||Path.GetFullPath(path)!=path||parts.Length<4||
            parts.Any(s=>s is "." or ".."||s.Contains(':'))||
            !parts[^4].StartsWith("desk-proof-",StringComparison.Ordinal)||
            !parts[^3].StartsWith("sweep-media-",StringComparison.Ordinal)||
            !Guid.TryParseExact(parts[^3]["sweep-media-".Length..],"N",out _)||
            parts[^2]!="queue"||parts[^1]!="offline.db")
            throw new InvalidDataException("仅允许独立演练目录内的临时收件库。");
        var probe=temp;
        foreach(var part in parts){
            probe=Path.Combine(probe,part);
            if((File.GetAttributes(probe)&(FileAttributes.ReparsePoint|FileAttributes.Offline))!=0)
                throw new InvalidDataException("演练路径不得为链接或离线文件。");
        }
        using var db=new Store(path);
        var before=db.ReadDesk(show,1);
        var control=db.Control();
        var events=db.Events().ToArray();
        var receipts=db.Submissions().ToArray();
        var target=before.Rows.Single(r=>r.Episode==3);
        var other=before.Rows.Single(r=>r.Episode==5);
        if(control.Intent!="stopped"||receipts.Length!=2||db.Intakes().Count!=2||
            !receipts.All(s=>s.Show==show&&s.Season==1&&s.State=="accepted")||
            !new[]{target,other}.All(r=>r.Completed&&r.Received&&r.Submission=="模拟回读一致"&&r.IntakeId>0&&r.RenderId>0))
            throw new InvalidDataException("需要停止后的两集合成回读库。");
        using var sql=new SqliteConnection(new SqliteConnectionStringBuilder{
            DataSource=path,Mode=SqliteOpenMode.ReadWrite,Pooling=false
        }.ToString());
        await sql.OpenAsync();
        void Test(bool ok,string label)=>check(ok,"按季单点故障 · "+label);
        async Task Case(string label,string table,string column,string key,object id,Func<string,string> change){
            // Table, column and key below are fixed literals. Use exact-value guards
            // in both directions rather than overwriting any concurrent change.
            using var read=sql.CreateCommand();
            read.CommandText=$"SELECT {column} FROM {table} WHERE {key}=$id";
            read.Parameters.AddWithValue("$id",id);
            var original=(string)(await read.ExecuteScalarAsync()??throw new InvalidDataException(label));
            var altered=change(original);
            if(altered==original)throw new InvalidDataException("无效反例："+label);
            async Task Replace(string oldValue,string newValue){
                using var update=sql.CreateCommand();
                update.CommandText=$"UPDATE {table} SET {column}=$new WHERE {key}=$id AND {column}=$old AND EXISTS(SELECT 1 FROM control WHERE id=1 AND intent='stopped' AND generation=$gen)";
                update.Parameters.AddWithValue("$id",id);
                update.Parameters.AddWithValue("$old",oldValue);
                update.Parameters.AddWithValue("$new",newValue);
                update.Parameters.AddWithValue("$gen",control.Generation);
                if(await update.ExecuteNonQueryAsync()!=1)throw new InvalidDataException("夹具或代次已变化："+label);
            }
            await Replace(original,altered);
            try{
                var projected=db.ReadDesk(show,1);
                var row=projected.Rows.Single(x=>x.Episode==3);
                Test(projected.Revision!=before.Revision&&
                    row is {Review:true,Active:false,Completed:false,Received:false,CanReceive:false,CanMirror:false,
                        Render:"待核对",Submission:"模拟证据冲突"}&&
                    projected.Rows.Single(x=>x.Episode==5)==other&&
                    new[]{"本机副本","成片记录","模拟回读"}.All(name=>
                        projected.Metrics.Single(m=>m.Name==name) is {Count:1,Highest:5}),
                    label+"：第3集转核对且不再计成功，第5集证据保持一致");
            }finally{
                await Replace(altered,original);
            }
            var restored=db.ReadDesk(show,1);
            if(restored.Revision!=before.Revision||!restored.Rows.SequenceEqual(before.Rows)||
                !restored.Metrics.SequenceEqual(before.Metrics)||(string?)await read.ExecuteScalarAsync()!=original)
                throw new InvalidDataException("演练后未精确恢复："+label);
        }
        await Case("交接凭据串集","shelf_receipt","route","intake",target.IntakeId,json=>{
            var route=JsonSerializer.Deserialize<SourceRoute>(json)??throw new InvalidDataException("无交接凭据");
            return JsonSerializer.Serialize(route with{Episode=5});
        });
        await Case("成片配方签章不符","render_completion","stamp","job",target.RenderId,s=>(s[0]=='A'?"B":"A")+s[1..]);
        await Case("受理状态与回读冲突","offline_submissions","state","attempt",
            receipts.Single(s=>s.Episode==3).Attempt,_=>"unknown");
        await Case("接收与渲染编码器不符","local_intake","encoder","id",target.IntakeId,s=>s+".mismatch");
        Test(db.Control()==control&&db.Events().SequenceEqual(events)&&db.Submissions().SequenceEqual(receipts),
            "逐次恢复原字段、修订、分集和汇总，未改变运行代次、事件或回执");
    }
}
