using Microsoft.Data.Sqlite;
using Xuji.Core;

public static class ProofBlockTests {
    public static async Task Run(ProofSandbox box,Action<bool,string> check){
        var db=box.Db;
        var submission=box.Submission;
        var digest=submission.Version;
        var transfer=db.Transfers().Single();
        var events=db.Events().ToArray();
        var blocks=ProofPlatform.Blocks(box.Database,digest);
        var receipt=ProofPlatform.Read(box.Database,submission.Account,submission.Attempt).Single();
        var head=blocks.Single(b=>b.Offset==0);
        var wrong=(head.Sha[0]=='0'?"1":"0")+head.Sha[1..];
        void Test(bool ok,string name)=>check(ok,"交付分块 · "+name);
        Task<ProofSheet> Verify()=>db.VerifyDeliveryProof(db.ReadDeliveryProof("WeekA40",1,[3]));
        bool Intact()=>db.Submissions().Single()==submission&&db.Events().SequenceEqual(events)&&
            ProofPlatform.Read(box.Database,submission.Account,submission.Attempt).Single()==receipt;
        bool Held(ProofSheet report,string stage){
            var row=report.Rows.Single();
            return report.Verified&&row is {State:"需核对",Review:true,Confirmed:false,Aid:0,Bvid:"",Day:""}&&
                row.Digest==digest&&row.Bytes==transfer.Total&&row.Lines.Any(l=>l.Stage==stage&&l.State=="不一致")&&Intact();
        }
        static SqliteConnection Open(string path){
            var c=new SqliteConnection(new SqliteConnectionStringBuilder{
                DataSource=path,Mode=SqliteOpenMode.ReadWrite,Pooling=false
            }.ToString());
            c.Open();
            return c;
        }

        // An independent reader must see each committed fault. Restore the exact original
        // row (including rowid) before reusing this isolated pair for the next check.
        using(var platform=Open(box.Platform)){
            using var cmd=platform.CreateCommand();
            cmd.Parameters.AddWithValue("$digest",digest);
            cmd.CommandText="SELECT rowid FROM fixture_blocks WHERE digest=$digest AND offset_bytes=0";
            long id=(long)cmd.ExecuteScalar()!;
            cmd.Parameters.Clear();
            async Task Fault(string sql,string label){
                cmd.CommandText=sql;
                cmd.Parameters.AddWithValue("$id",id);
                if(sql.Contains("$wrong"))cmd.Parameters.AddWithValue("$wrong",wrong);
                if(cmd.ExecuteNonQuery()!=1)throw new InvalidDataException("未准确注入单块故障。");
                try{
                    var report=await Verify();
                    Test(Held(report,"传输分块")&&db.Transfers().Single()==transfer&&
                        !ProofPlatform.Blocks(box.Database,digest).SequenceEqual(blocks),label);
                }finally{
                    cmd.Parameters.Clear();
                    if(sql.StartsWith("INSERT",StringComparison.Ordinal)){
                        cmd.CommandText="DELETE FROM fixture_blocks WHERE digest=$digest AND offset_bytes=0 AND sha=$sha";
                        cmd.Parameters.AddWithValue("$sha",wrong);
                    }else{
                        cmd.CommandText="INSERT OR REPLACE INTO fixture_blocks(rowid,digest,offset_bytes,length,sha) VALUES($id,$digest,0,$length,$sha)";
                        cmd.Parameters.AddWithValue("$id",id);
                        cmd.Parameters.AddWithValue("$length",head.Length);
                        cmd.Parameters.AddWithValue("$sha",head.Sha);
                    }
                    cmd.Parameters.AddWithValue("$digest",digest);
                    if(cmd.ExecuteNonQuery()!=1||!ProofPlatform.Blocks(box.Database,digest).SequenceEqual(blocks))
                        throw new InvalidDataException("分块夹具未还原。");
                    cmd.Parameters.Clear();
                }
            }
            await Fault("DELETE FROM fixture_blocks WHERE rowid=$id","平台缺少首块，传完标记与原受理双号不能代替分块证据");
            await Fault("UPDATE fixture_blocks SET offset_bytes=1 WHERE rowid=$id","首块偏移一字节，拒绝确认有缺口的传输");
            await Fault("UPDATE fixture_blocks SET length=length+1 WHERE rowid=$id","块长多一字节，不能只凭总长和受理回执放行");
            await Fault("UPDATE fixture_blocks SET sha=$wrong WHERE rowid=$id","偏移和长度正确但摘要不同，实际成片字节核对失败");
            await Fault("INSERT INTO fixture_blocks SELECT digest,offset_bytes,length,$wrong FROM fixture_blocks WHERE rowid=$id",
                "同偏移多条冲突凭据，即使原块仍在也不能任选一条确认");
        }
        using(var primary=Open(box.Database)){
            using var cmd=primary.CreateCommand();
            cmd.Parameters.AddWithValue("$id",transfer.RenderId);
            async Task Fault(string change,string label){
                cmd.CommandText="UPDATE sample_transfer SET "+change+" WHERE render_id=$id";
                if(cmd.ExecuteNonQuery()!=1)throw new InvalidDataException("未准确注入传输量故障。");
                try{
                    var report=await Verify();
                    Test(Held(report,"传输")&&ProofPlatform.Blocks(box.Database,digest).SequenceEqual(blocks),label);
                }finally{
                    cmd.CommandText="UPDATE sample_transfer SET bytes=$bytes,total=$total,reused=$reused,updated=$updated,speed=$speed WHERE render_id=$id";
                    cmd.Parameters.AddWithValue("$bytes",transfer.Bytes);
                    cmd.Parameters.AddWithValue("$total",transfer.Total);
                    cmd.Parameters.AddWithValue("$reused",transfer.Reused);
                    cmd.Parameters.AddWithValue("$updated",transfer.Updated.ToUnixTimeMilliseconds());
                    cmd.Parameters.AddWithValue("$speed",transfer.Speed);
                    if(cmd.ExecuteNonQuery()!=1||db.Transfers().Single()!=transfer)throw new InvalidDataException("传输夹具未还原。");
                    cmd.Parameters.Clear();
                    cmd.Parameters.AddWithValue("$id",transfer.RenderId);
                }
            }
            await Fault("bytes=bytes-1","已传字节不足，即使显示已传完也不能确认受理");
            await Fault("bytes=bytes+1,total=total+1","已传与总长同时变大，进度百分百仍不匹配真实成片");
            await Fault("reused=total+1","复用量超出整片长度时阻断确认");
            await Fault("speed=10","已传完却仍有即时速度时不确认");
            await Fault("updated=updated+86400000","传完时间晚于提交意图时阻断确认");
            await Fault("reused=1","复用量无法由完整分块和尾块组成时拒绝确认");
            await Fault("reused=-1","负复用量不能计入已传输证据");
        }
        var restored=await Verify();
        Test(restored.Verified&&restored.Rows.Single() is {Confirmed:true,State:"模拟回查一致"}&&
            db.Transfers().Single()==transfer&&ProofPlatform.Blocks(box.Database,digest).SequenceEqual(blocks)&&
            Intact()&&MediaEngine.Hash(box.Output)==digest,"还原后原尝试重新核验一致，未改媒体、事件或模拟受理记录");
    }
}
