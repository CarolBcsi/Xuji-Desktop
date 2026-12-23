using System.Diagnostics;
using Xuji.Core;

// Prepare both sides of a lost response in an isolated profile, then launch the actual Worker.
public static class WorkerReadbackTests {
    public static async Task Run(string worker){
        var temp=Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),"xuji-readback-"+Guid.NewGuid().ToString("N"))).FullName;
        var db=Path.Combine(temp,"sandbox.db");
        var backend=db+".simulated-platform.db";
        var root=Directory.CreateDirectory(Path.Combine(temp,"input")).FullName;
        string a=Path.Combine(root,"a.fixture"),b=Path.Combine(root,"b.fixture"),c=Path.Combine(temp,"result.fixture");
        File.WriteAllText(a,"A");File.WriteAllText(b,"B");File.WriteAllText(c,"synthetic file");
        void Check(bool ok,string label){if(!ok)throw new Exception(label);Console.WriteLine("PASS "+label);}
        const string account="xuji-offline-media";
        using var s=new Store(db);
        var show=s.EnsureMediaFixture();s.SetPermission(show,"upload",true);s.StartDrill();
        var render=s.EnqueueRender(show,a,b,Path.Combine(temp,"new.fixture"),a,b);
        var job=s.ClaimRender()!;
        File.Move(c,job.Output);
        string digest=MediaEngine.Hash(job.Output);
        s.FinishRender(job,new RenderEvidence(job.Output,job.SourceHash,job.TailHash,digest,new MediaInfo(1,2,2,true,"fixture")),"");
        s.BindDelivery(render,1,1);
        var attempt=s.BeginOfflineSubmission(account,show,1,1,digest,s.Control().Generation).Attempt;
        using var p=new Store(backend);
        var receipt=p.CreateFixtureReceipt(account,attempt);
        s.AcceptOfflineReceipt(attempt,receipt.Aid,receipt.Bvid,receipt.Completed);
        var lost=s.BeginOfflineSubmission(account,show,1,2,"other",s.Control().Generation).Attempt;
        p.CreateFixtureReceipt(account,lost);s.MarkSubmissionUnknown(lost);
        // This sandbox models a missing local file, authorization revoked and a transiently inaccessible archive.
        File.Move(job.Output,job.Output+".archived");
        s.SetPermission(show,"upload",false);s.Stop();
        void ChangeTime(DateTimeOffset time){
            using var con=new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder{DataSource=backend}.ToString());
            con.Open();using var cmd=con.CreateCommand();
            cmd.CommandText="UPDATE fixture_receipts SET completed=$time WHERE attempt=$id";
            cmd.Parameters.AddWithValue("$time",time.ToUniversalTime().ToString("O"));cmd.Parameters.AddWithValue("$id",attempt);
            Check(cmd.ExecuteNonQuery()==1,"isolated evidence change affects exactly one fixture");
        }
        ChangeTime(receipt.Completed.AddTicks(1));
        async Task Stage(bool restored){
            var si=new ProcessStartInfo(Path.GetFullPath(worker)){UseShellExecute=false,CreateNoWindow=true};
            si.ArgumentList.Add("--db");si.ArgumentList.Add(db);
            using var child=Process.Start(si)!;
            async Task Until(Func<bool> test){
                var limit=DateTime.UtcNow.AddSeconds(15);
                while(!test()&&!child.HasExited&&DateTime.UtcNow<limit)await Task.Delay(100);
                if(!test())throw new Exception("worker verification timed out");
            }
            try{
                await RuntimePaths.Send(db,"status");
                Check(s.Control().Intent=="stopped"&&s.SeasonAudits().Count==0,"worker reopen stays stopped with no premature season audit");
                await RuntimePaths.Send(db,"run-queue");
                if(!restored){
                    await Until(()=>s.PendingReceipts().Any(x=>x.Attempt==attempt&&x.Reason=="MISMATCH")&&s.Submissions().All(x=>x.State=="accepted"));
                    Check(s.SeasonAudits().Count==0&&s.Deliveries().Single().State=="回读退避","completion mismatch isolated; independent lost response recovered");
                }else{
                    var pending=s.PendingReceipts().Single();
                    Check(pending.Attempt==attempt&&s.RequestReceiptCheck(pending,s.Control().Generation),"manual lookup resumes persisted backoff");
                    await Until(()=>s.Deliveries().Single().State=="回读一致");
                    Check(s.PendingReceipts().Count==0&&s.SeasonAudits().Count==1&&s.Submissions().Count==2&&s.Transfers().Count==0,
                        "exact accepted receipt schedules audit without retransmitting or posting");
                }
                await RuntimePaths.Send(db,"shutdown");
                Check(child.WaitForExit(7000)&&child.ExitCode==0&&s.Control().Intent=="stopped","worker exits with persisted stop");
            }finally{
                if(!child.HasExited){try{await RuntimePaths.Send(db,"shutdown");}catch(IOException){}if(!child.WaitForExit(5000))child.Kill();}
            }
        }
        await Stage(false);
        ChangeTime(receipt.Completed);
        await Stage(true);
    }
}
