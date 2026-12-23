using System.Globalization;
using Microsoft.Data.Sqlite;
using Xuji.Core;

public static class ProofReceiptTests {
    public static async Task Run(ProofSandbox box,Action<bool,string> check){
        var db=box.Db;
        var sub=box.Submission;
        var events=db.Events();
        var progress=db.Transfers().Single();
        var original=ProofPlatform.Read(box.Database,sub.Account,sub.Attempt).Single();
        void Test(bool ok,string name)=>check(ok,"交付回执 · "+name);
        static SqliteConnection Open(string path){
            var connection=new SqliteConnection(new SqliteConnectionStringBuilder{
                DataSource=path,Mode=SqliteOpenMode.ReadWrite,Pooling=false
            }.ToString());
            connection.Open();
            return connection;
        }
        static long Version(SqliteConnection connection){
            using var q=connection.CreateCommand();
            q.CommandText="PRAGMA data_version";
            return (long)q.ExecuteScalar()!;
        }
        using var local=Open(box.Database);
        using var platform=Open(box.Platform);
        if(db.Control().Intent!="stopped"||progress.Percent!=100||db.Submissions().Single()!=sub)
            throw new InvalidDataException("交付回执需停机且已有唯一受理和完整传输。");
        async Task<ProofRow> Verify(){
            long first=Version(local),second=Version(platform);
            var sheet=await db.VerifyDeliveryProof(db.ReadDeliveryProof(sub.Show,sub.Season,[sub.Episode]));
            if(!sheet.Verified||Version(local)!=first||Version(platform)!=second||
                !db.Events().SequenceEqual(events)||db.Transfers().Single()!=progress)
                throw new InvalidDataException("只读回查期间出现意外写入或核验未完成。");
            return sheet.Rows.Single();
        }
        // Keep the fixture connections distinct from the two readers. Every edit
        // must be visible to them, and must be reversed even on assertion failure.
        async Task Change(SqliteConnection connection,string table,string field,object replacement,Func<Task> inspect){
            using var q=connection.CreateCommand();
            q.CommandText=$"SELECT {field} FROM {table}";
            var saved=q.ExecuteScalar()??throw new InvalidDataException("缺少原始回执行。");
            q.CommandText=$"SELECT count(*) FROM {table}";
            if((long)q.ExecuteScalar()! !=1||saved.Equals(replacement))
                throw new InvalidDataException("回执夹具范围异常或未改变。");
            q.CommandText=$"UPDATE {table} SET {field}=$value";
            var value=q.Parameters.AddWithValue("$value",replacement);
            if(q.ExecuteNonQuery()!=1)throw new InvalidDataException("未能写入受控差异。");
            try{await inspect();}
            finally{
                value.Value=saved;
                if(q.ExecuteNonQuery()!=1)throw new InvalidDataException("未能还原原始回执。");
            }
        }
        static bool Withheld(ProofRow r)=>r is {Confirmed:false,Aid:0,Bvid:"",Day:""};
        async Task Conflict(string name){
            var r=await Verify();
            Test(Withheld(r)&&r is {State:"需核对",Review:true}&&r.Digest==sub.Version&&r.Bytes==progress.Total&&
                r.Lines.Any(l=>l.Stage=="独立模拟回查"&&l.State=="不一致"),name);
        }
        Task Remote(string field,object replacement,string name)=>
            Change(platform,"fixture_receipts",field,replacement,()=>Conflict(name));
        Task Local(string field,object replacement,string name)=>
            Change(local,"offline_submissions",field,replacement,()=>Conflict(name));

        await Remote("attempt",Guid.NewGuid().ToString("N"),"独立平台只有其他尝试，不凭本机已受理记录推断原尝试命中");
        await Remote("account",sub.Account+"-other","同一尝试仅在另一模拟身份下存在，不跨身份补账");
        await Remote("completed",original.Completed.AddTicks(-1).ToString("O",CultureInfo.InvariantCulture),
            "独立回执时刻即使只差一个时钟单位也不确认");
        await Local("aid",sub.Aid+1,"仅本机模拟 AID 冲突不能显示双编号");
        string wrong=sub.Bvid[..^1]+(sub.Bvid[^1]=='0'?'1':'0');
        await Local("bvid",wrong,"仅本机模拟 BVID 冲突不能显示双编号");
        await Local("accepted_day",original.Completed.ToOffset(TimeSpan.FromHours(8)).AddDays(-1)
            .ToString("yyyy-MM-dd",CultureInfo.InvariantCulture),"受理时刻一致但上海完成日不同仍须人工核实");
        await Local("accepted_at",original.Completed.ToUniversalTime().AddSeconds(-1).ToString("O",CultureInfo.InvariantCulture),
            "本机受理时刻与独立平台不符不补写");

        await Change(local,"sample_delivery","result","",async ()=>{
            var pending=await Verify();
            Test(Withheld(pending)&&pending.State=="待回查"&&pending.Bytes==progress.Total&&
                ProofPlatform.Read(box.Database,sub.Account,sub.Attempt).Single()==original,
                "独立平台唯一受理而本机未完成回读，只提示待回查，不代写结果");
            await Change(local,"offline_submissions","state","retry_ready",async ()=>{
                var transferred=await Verify();
                Test(Withheld(transferred)&&transferred.State=="待回查"&&transferred.Digest==sub.Version&&
                    transferred.Lines.Any(l=>l.Stage=="传输分块"&&l.State=="一致")&&db.Transfers().Single().Percent==100,
                    "传完百分之百且分块匹配也不能把未受理尝试认作成功");
            });
        });
        var restored=await Verify();
        Test(restored.Confirmed&&restored.Aid==sub.Aid&&restored.Bvid==sub.Bvid&&restored.Day==sub.AcceptedDay&&
            db.Submissions().Single()==sub&&ProofPlatform.Read(box.Database,sub.Account,sub.Attempt).Single()==original,
            "还原差异后重新核验仅原受理匹配，双库无补写和额外事件");
    }
}
