using Microsoft.Data.Sqlite;
using Xuji.Core;

public static class ProofGuardTests {
    sealed class Inline(Action<ProofProgress> callback):IProgress<ProofProgress> {
        public void Report(ProofProgress value)=>callback(value);
    }
    static bool Released(string path){
        try{
            using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.None);
            return file.Length>0;
        }catch(IOException){return false;}
    }
    static async Task<bool> Denied(Func<Task> operation){
        try{await operation();return false;}
        catch(Exception e)when(e is InvalidOperationException or InvalidDataException or ArgumentException){return true;}
    }
    static async Task<bool> Cancelled(Func<Task> operation){
        try{await operation();return false;}
        catch(OperationCanceledException){return true;}
    }

    public static async Task Run(ProofSandbox box,Action<bool,string> check){
        const string a="WeekA40",b="WeekB40";
        var db=box.Db;
        void Test(bool valid,string label)=>check(valid,"交付保护 · "+label);
        bool Unlocked()=>Released(box.Input)&&Released(box.Output);
        var events=db.Events();
        var control=db.Control();
        bool RejectSelection(int[] ids){
            try{db.ReadDeliveryProof(a,1,ids);return false;}
            catch(Exception e)when(e is ArgumentException or InvalidOperationException){return true;}
        }
        Test(RejectSelection([])&&RejectSelection([0])&&RejectSelection([100000])&&RejectSelection([3,3])&&
            RejectSelection(Enumerable.Range(1,51).ToArray())&&RejectSelection([3,99999]),
            "空选、重复、越界、超批及混入不存在集号均不产生部分清单");
        int[] selection=[4,3,2];
        var preview=db.ReadDeliveryProof(a,1,selection);
        selection[0]=1;
        Test(preview.Rows.Select(r=>r.Episode).SequenceEqual([2,3,4])&&!preview.Verified,
            "逆序选集按集号核对，调用方变更原选择不改变快照");
        Task<bool> Reject(ProofSheet sheet)=>Denied(()=>db.VerifyDeliveryProof(sheet));
        Test(await Reject(preview with{Show=b})&&await Reject(preview with{Generation=preview.Generation+1})&&
            await Reject(preview with{Season=2})&&await Reject(preview with{Stamp=""}),
            "不允许换番、换季、改代次或移除核对凭据");
        var forged=preview.Rows[1] with{Confirmed=true,Aid=box.Submission.Aid,Bvid=box.Submission.Bvid};
        Test(await Reject(preview with{Rows=[preview.Rows[0],forged,preview.Rows[2]]})&&
            await Reject(preview with{Rows=preview.Rows[1..]})&&await Reject(preview with{Verified=true})&&
            await Reject(preview with{Captured=preview.Captured.AddMinutes(1)}),
            "预填真实双号、删行、伪造完成标志或改核验时间均被拒绝");

        // Clone the main ledger via a read-only source connection. No copy of the
        // independent simulator or access to its bytes is needed for this test.
        var copy=Path.Combine(Directory.CreateTempSubdirectory("xuji-proof-copy-").FullName,"copy.db");
        static SqliteConnection Open(string path,SqliteOpenMode mode){
            var connection=new SqliteConnection(new SqliteConnectionStringBuilder{
                DataSource=path,Mode=mode,Pooling=false
            }.ToString());
            connection.Open();
            return connection;
        }
        using(var source=Open(box.Database,SqliteOpenMode.ReadOnly))
        using(var target=Open(copy,SqliteOpenMode.ReadWriteCreate))source.BackupDatabase(target);
        using(var other=new Store(copy)){
            var clone=other.ReadDeliveryProof(a,1,[2,3,4]);
            int reported=0;
            Test(clone.Generation==preview.Generation&&clone.Rows.Select(x=>x.Episode).SequenceEqual([2,3,4])&&
                await Denied(()=>other.VerifyDeliveryProof(preview,new Inline(_=>reported++)))&&
                reported==0&&!File.Exists(copy+".simulated-platform.db"),
                "同代次同集号的独立库拒绝原清单，不启动实核或新建模拟平台库");
        }
        var cancelled=new CancellationToken(true);
        bool readCancelled=false;
        try{db.ReadDeliveryProof(a,1,[3],cancelled);}catch(OperationCanceledException){readCancelled=true;}
        var log=new List<ProofProgress>();
        Test(readCancelled&&await Cancelled(()=>db.VerifyDeliveryProof(preview,new Inline(log.Add),cancelled))&&
            log.Count==0&&Unlocked(),"预先取消的读取和实核没有进度或残留媒体锁");
        using(var stop=new CancellationTokenSource()){
            var progress=new Inline(p=>{
                log.Add(p);
                if(p.Episode==3&&p.Stage=="传输分块")stop.Cancel();
            });
            Test(await Cancelled(()=>db.VerifyDeliveryProof(preview,progress,stop.Token))&&stop.IsCancellationRequested&&
                log[^1].Episode==3&&log.All(x=>x.Episode!=4)&&Unlocked(),
                "媒体实核后在分块阶段取消，双文件解锁且不继续下一集");
        }
        using(var stop=new CancellationTokenSource()){
            var progress=new Inline(p=>{if(p.Done==p.Total)stop.Cancel();});
            Test(await Cancelled(()=>db.VerifyDeliveryProof(preview,progress,stop.Token))&&stop.IsCancellationRequested&&
                Unlocked(),"最后一集进度回调取消仍不交付结果，接收副本及成片均解锁");
        }
        var changed=db.ReadDeliveryProof(a,1,[3]);
        bool modified=false;
        var edit=new Inline(p=>{
            if(p.Done!=p.Total)return;
            var lines=changed.Rows[0].Lines;
            lines[0]=lines[0] with{Detail="changed"};
            modified=true;
        });
        Test(await Denied(()=>db.VerifyDeliveryProof(changed,edit))&&modified&&Unlocked(),
            "核验过程中改动调用方明细，返回前复核拒绝过期输入且释放文件");
        log.Clear();
        var result=await db.VerifyDeliveryProof(preview,new Inline(log.Add));
        Test(log.All(x=>x.Total==3&&x.Done>=0&&x.Done<=3&&x.Stage.Length>0)&&
            log.Select(p=>p.Done).Distinct().SequenceEqual([0,1,2,3])&&
            log.Select(p=>p.Done).SequenceEqual(log.Select(p=>p.Done).Order())&&
            log.Select(p=>p.Episode).Distinct().SequenceEqual([2,3,4])&&log[^1].Done==3&&
            result.Verified&&result.Rows.Single(x=>x.Confirmed).Episode==3&&Unlocked(),
            "取消后重新实核，进度从零递增到选择总数，只有第三集命中并正常解锁");
        Test(db.Control()==control&&db.Events().SequenceEqual(events)&&db.Submissions().Single()==box.Submission,
            "失败、取消与重新核对不改变停机代次、操作记录或原模拟受理");
    }
}
