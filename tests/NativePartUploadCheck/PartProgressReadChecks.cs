using System.Text.Json;
using Microsoft.Data.Sqlite;
using Xuji.Core;

internal static class PartProgressReadChecks {
    sealed class Capture:IProgress<NativeProgress>{
        internal NativeProgress Latest=new("");
        public void Report(NativeProgress value)=>Latest=value;
    }
    static void Check(bool valid,string label){
        if(!valid)throw new InvalidOperationException(label);
        Console.WriteLine("PASS "+label);
    }
    internal static void Run(string sandbox){
        if(!Path.GetFullPath(sandbox).StartsWith(@"E:\",StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("需要 E 盘隔离目录。");
        var root=Path.Combine(Path.GetFullPath(sandbox),"progress-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        MediaEngine.RejectLinks(root);
        RuntimePaths.TestDirectory=root;
        using var db=new Store(RuntimePaths.Database);
        using var writer=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=RuntimePaths.Database,Pooling=false}.ToString());
        writer.Open();
        void Write(string sql,params object[] values){
            using var command=writer.CreateCommand();command.CommandText=sql;
            for(int i=0;i<values.Length;i++)command.Parameters.AddWithValue("$"+i,values[i]);
            command.ExecuteNonQuery();
        }
        long Count(string sql){
            using var command=writer.CreateCommand();command.CommandText=sql;
            return (long)command.ExecuteScalar()!;
        }
        const long reused=1L<<30;
        var sink=new Capture();
        var meter=new NativePartUpload.PartProgress(sink,reused*2,reused,2,3,reused);
        meter.Report(new("准备"));
        Check(sink.Latest.Bytes==reused&&sink.Latest.NewBytes==0,"恢复前缀不产生本次网速");
        meter.Report(new("分片",8L<<20));
        Check(sink.Latest.NewBytes==8L<<20&&sink.Latest.ReusedBytes==reused&&sink.Latest.Bytes==reused+(8L<<20)&&
            new NativeProgress("普通稿",23,45).NewBytes==23,"总进度包含接续分段，实传字节只算本次");
        var parts=Enumerable.Range(1,3).Select(i=>new EpisodePart(i,"SENSITIVE-"+i,
            Path.Combine(root,"SENSITIVE-"+i+".mp4"),new string((char)('A'+i),64),i-1,1)).ToArray();
        var post=new NativePost(771,72,2,"SENSITIVE",parts[0].Sha256,0,"","传输中",DateTimeOffset.UtcNow.AddMinutes(-1));
        long schema=Count("PRAGMA schema_version");
        Check(db.ReadPartProgress(post)==null&&Count("PRAGMA schema_version")==schema,"空库读取不建表");
        var missing=Path.Combine(root,"missing.db");
        bool absent=false,cancelled=false;
        try{Store.PreviewPartProgress(missing,post,CancellationToken.None);}
        catch(Exception ex)when(ex is IOException or SqliteException){absent=true;}
        try{Store.PreviewPartProgress(RuntimePaths.Database,post,new CancellationToken(true));}
        catch(OperationCanceledException){cancelled=true;}
        Check(absent&&!File.Exists(missing)&&cancelled,"后台预览取消即退出，缺库不创建");
        CreatorQueueItem origin=new(1,"72","星港",2,post.Title,parts[0].File,"done","pending",false,false,false,false,null,true);
        db.ClaimPost(post,multipart:origin with{Parts=parts,PartOrigins=[origin]});
        Check(db.ReadPartProgress(post) is {Total:3,MergedCount:0,PendingCount:0,Checkpoint:"none"},"仅有清单不报成功");
        var journal=new NativePartJournal(db,post,parts);
        journal.Merge(0,11,"SENSITIVE-REMOTE",false);
        Check(db.ReadPartProgress(post) is {PendingCount:1,MergedCount:0,Parts:[{State:"mergePending"},..]},
            "请求合并但未获确认时只显示待核");
        journal.Merge(0,11,"SENSITIVE-REMOTE",true);
        var read=db.ReadPartProgress(post);
        Check(read is {MergedCount:1,PendingCount:0,Parts:[{State:"merged",Started:not null,Merged:not null},{State:"unknown"},..]}&&
            !JsonSerializer.Serialize(read).Contains("SENSITIVE"),"已合并前缀只返回段号、状态和时间");
        Check(db.ReadPartProgressPage([post,post with{Title="不符"},post with{Updated=post.Updated.AddTicks(1)}]).Count==1&&
            db.ReadPartProgress(post with{Uid=772})==null&&db.ReadPartProgress(post with{Sha256=parts[1].Sha256})==null,
            "拒绝跨账号、标题、领取时间或摘要不一致的回执");
        bool Rejected(NativePost[] rows){
            try{db.ReadPartProgressPage(rows);return false;}catch(ArgumentException){return true;}
        }
        Check(Rejected([post,post with{Uid=772}])&&Rejected(Enumerable.Repeat(post,51).ToArray())&&
            db.ReadPartProgressPage(Enumerable.Range(0,50).Select(i=>post with{Episode=post.Episode+i}).ToArray()).Count==1,
            "一页只允许同一账号最多五十条");
        Write("""
            CREATE TABLE native_part_checkpoint(uid INTEGER,season INTEGER,ep INTEGER,origin TEXT,slot TEXT,expires INTEGER,data BLOB,
                PRIMARY KEY(uid,season,ep));
            INSERT INTO native_part_checkpoint VALUES(771,72,2,$0,'held',$1,zeroblob(128));
            CREATE TABLE native_held_episode_split(uid INTEGER,season INTEGER,ep INTEGER,record TEXT,claimed TEXT,PRIMARY KEY(uid,season,ep));
            INSERT INTO native_held_episode_split VALUES(771,72,2,'SENSITIVE',$2);
            """,post.Updated.ToString("O"),DateTimeOffset.UtcNow.AddHours(1).UtcTicks,post.Sha256);
        var due=DateTimeOffset.UtcNow.AddMinutes(50);
        db.RememberPartRefusal(post,2,3,due);
        var interrupted=db.AdvancePost(post,"未提交，待复核");
        var writes=Count("PRAGMA data_version");
        var pending=db.ReadPartProgress(interrupted);
        var preview=Store.PreviewPartProgress(RuntimePaths.Database,interrupted,CancellationToken.None);
        Check(preview is {Checkpoint:"pending",MergedCount:1}&&preview.RecheckAt==due&&
            Store.PreviewPartProgress(RuntimePaths.Database,post,CancellationToken.None)==null&&Count("PRAGMA data_version")==writes,
            "独立只读预览与共享快照一致，不返回旧领取数据、不写库");
        Check(pending is {Checkpoint:"pending",Expires:not null,MergedCount:1}&&pending.RecheckAt==due&&
            db.ReceiptPartRefusalUntil(interrupted)==due&&db.ReadPartProgress(post)==null&&Count("PRAGMA data_version")==writes,
            "提交前中断只按原领取时间匹配，读取不消费断点");
        Write("ALTER TABLE native_part_receipt_origin RENAME TO saved_receipt_origin");
        schema=Count("PRAGMA schema_version");
        Check(db.ReadPartProgress(interrupted) is {Checkpoint:"pending",MergedCount:1}&&
            db.ReceiptPartRefusalUntil(interrupted)==due&&Count("PRAGMA schema_version")==schema,
            "旧库沿用精确的待核断点读取，不迁移表");
        Write("UPDATE native_part_checkpoint SET slot='ready'");
        Check(db.ReadPartProgress(interrupted) is {Checkpoint:"none",MergedCount:0,RecheckAt:null},
            "旧库无本次领取指针时不拼接同集其他记录");
        Write("ALTER TABLE saved_receipt_origin RENAME TO native_part_receipt_origin; UPDATE native_part_checkpoint SET slot=$0",
            "pending:"+interrupted.Updated.ToString("O"));
        var control=db.Control();
        db.ReadHome(()=>{
            var page=db.ReadPartProgressPage([post,interrupted]);
            Check(page.Count==1&&page[interrupted].Checkpoint=="pending"&&db.Control()==control,
                "共享外层只读快照，排除已变化的占位");
        });
        Write("""
            INSERT INTO native_part_transfers
              SELECT uid,season,ep,claimed,head_digest,2,$0,12,$1,merged,NULL
              FROM native_part_transfers WHERE part=1
            """,parts[1].Sha256,new string('F',64));
        Check(db.ReadPartProgress(interrupted) is {MergedCount:1,PendingCount:1,Checkpoint:"unverified",Expires:null},
            "下一段合并结果未知时，首段仍属已合并，但不提示断点可用");
        Write("UPDATE native_part_transfers SET digest=$0 WHERE part=2",parts[2].Sha256);
        Check(db.ReadPartProgress(interrupted) is {MergedCount:0,PendingCount:0,Checkpoint:"unverified"},
            "合并记录与分段摘要冲突时不采用这次领取的合并记录");
        Write("DELETE FROM native_part_transfers WHERE part=2");
        Write("UPDATE native_part_checkpoint SET expires=$0",DateTimeOffset.UtcNow.AddSeconds(-1).UtcTicks);
        Check(db.ReadPartProgress(interrupted) is {Checkpoint:"expired",Expires:null,MergedCount:1},"断点过期保留合并事实");
        Write("UPDATE native_part_checkpoint SET expires=$0",DateTimeOffset.UtcNow.AddHours(3).UtcTicks);
        Check(db.ReadPartProgress(interrupted) is {Checkpoint:"unverified",Expires:null},"超出两小时的断点时限不采信");
        Write("UPDATE native_part_checkpoint SET expires=$0; DELETE FROM native_held_episode_split",
            DateTimeOffset.UtcNow.AddMinutes(30).UtcTicks);
        Check(db.ReadPartProgress(interrupted) is {Checkpoint:"unverified",Expires:null},"无有效的分 P 绑定不显示接续时限");
        Write("""
            CREATE TABLE native_series_part_claim(uid INTEGER,season INTEGER,ep INTEGER,digest TEXT,token TEXT,origin TEXT,
                PRIMARY KEY(uid,season,ep));
            CREATE TABLE native_series_split_policy(uid INTEGER,season INTEGER,show_id TEXT,subject INTEGER,
                enabled INTEGER,recipe TEXT,token TEXT,PRIMARY KEY(uid,season));
            UPDATE native_part_manifest SET original=$0;
            INSERT INTO native_series_part_claim VALUES(771,72,2,$1,$2,$0);
            INSERT INTO native_series_split_policy VALUES(771,72,'SENSITIVE',17,1,'{}',$2);
            """,new string('D',64),post.Sha256,Guid.NewGuid().ToString("N"));
        Check(db.ReadPartProgress(interrupted) is {Checkpoint:"pending",Expires:not null,MergedCount:1},
            "整部分 P 的领取与当前方案、来源相符时仅显示断点待核");
        Write("UPDATE native_series_split_policy SET token=$0",Guid.NewGuid().ToString("N"));
        Check(db.ReadPartProgress(interrupted) is {Checkpoint:"unverified",Expires:null,MergedCount:1},
            "整部方案变更不沿用旧授权，保留已发生的合并事实");
        Write("UPDATE native_part_checkpoint SET slot='ready'");
        Check(db.ReadPartProgress(interrupted) is {Checkpoint:"none",MergedCount:1},"其他领取的断点不能替换本轮已合并记录");
        Write("DELETE FROM native_part_checkpoint");
        Check(db.ReadPartProgress(interrupted) is {Checkpoint:"none",MergedCount:1},"断点回收不清除本轮合并事实");
        Write("UPDATE native_part_manifest SET parts=$0",JsonSerializer.Serialize(parts.Select((p,i)=>p with{UploadedCid=21+i})));
        var submitted=db.AdvancePost(interrupted,"提交待核");
        Check(db.ReadPartProgress(submitted) is {MergedCount:3,PendingCount:0,Checkpoint:"none",RecheckAt:null},
            "完整媒体清单只能证明已合并，提交待核不报告可续");
        Write("UPDATE native_part_manifest SET parts=$0",JsonSerializer.Serialize(parts.Select(p=>p with{UploadedCid=21})));
        Check(db.ReadPartProgress(submitted)==null,"重复媒体编号不能证明已合并");
        Write("UPDATE native_part_manifest SET parts=$0",JsonSerializer.Serialize(parts.Select((p,i)=>p with{UploadedCid=i})));
        Check(db.ReadPartProgress(submitted)==null,"部分写入媒体编号不能证明已合并");
        Write("UPDATE native_part_manifest SET parts='broken'");
        Check(db.ReadPartProgress(submitted)==null,"损坏的清单不推断任何分段进度");

        // A plain manual split never has a resumable ticket. Its interrupted
        // receipt still owns the merge request, even when P1 had no response.
        var manual=post with{Uid=772,Updated=DateTimeOffset.UtcNow.AddMinutes(-3)};
        var item=origin with{Parts=parts,PartOrigins=[origin]};
        db.ClaimPost(manual,multipart:item);
        var first=new NativePartJournal(db,manual,parts);
        first.Merge(0,31,"UNCONFIRMED",false);
        var stopped=db.AdvancePost(manual,"未提交，待复核");
        Check(db.ReadPartProgress(stopped) is {Checkpoint:"none",MergedCount:0,PendingCount:1,
            Parts:[{State:"mergePending"},..]}&&db.ReadPartProgress(manual)==null,
            "首 P 合并无响应后仍待核，不从其他账号继承已合并段");
        Check(OfflineBackup.Inspect(RuntimePaths.Database).Tables["native_part_receipt_origin"]>=1,
            "普通表保存本轮指针，离线备份完整性检查通过");
        Write("UPDATE native_part_receipt_origin SET receipt=$0 WHERE uid=772",stopped.Updated.AddTicks(1).ToString("O"));
        Check(db.ReadPartProgress(stopped) is {MergedCount:0,PendingCount:0},"另一轮的指针不归入当前回执");
        Write("UPDATE native_part_receipt_origin SET receipt=$0 WHERE uid=772",stopped.Updated.ToString("O"));
        db.ReleaseParts(stopped);
        Check(Count("SELECT count(*) FROM native_part_receipt_origin WHERE uid=772")==0&&
            Count("SELECT count(*) FROM native_part_transfers WHERE uid=772")==1,
            "释放占位只清理对应指针，原始传输日志保留");
        Write("DELETE FROM native_posts WHERE uid=772");
        var retry=manual with{Updated=DateTimeOffset.UtcNow};
        db.ClaimPost(retry,multipart:item);
        var second=new NativePartJournal(db,retry,parts);
        second.Merge(0,41,"SECOND",false);
        second.Merge(0,41,"SECOND",true);
        second.Refused(1,null);
        Check(db.PartRefusalUntil(retry)!=null&&db.ReceiptPartRefusalUntil(stopped)==null,
            "新一轮传输尚未结束时，旧界面不能套用新一轮的 406");
        var stoppedAgain=db.AdvancePost(retry,"未提交，待复核");
        Write("""
            INSERT OR REPLACE INTO native_part_refusal(uid,season,ep,digest,failures,observed,due)
            VALUES(772,72,2,$0,1,$1,$2)
            """,retry.Sha256,retry.Updated.AddMinutes(-30).UtcTicks,retry.Updated.AddMinutes(-20).UtcTicks);
        Check(db.ReadPartProgress(stoppedAgain) is {Checkpoint:"none",MergedCount:1,PendingCount:0,RecheckAt:null}&&
            db.ReceiptPartRefusalUntil(stoppedAgain)==null&&db.PartRefusalUntil(stoppedAgain)!=null&&
            db.ReadPartProgress(stopped)==null,"同集相同摘要新一轮保留本轮合并，不引用上轮待核和 406，退避原始记录不变");
    }
}
