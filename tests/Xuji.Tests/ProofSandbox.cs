using System.Diagnostics;
using System.IO;
using Xuji.Core;

// Shared by the core and WPF checks. The process writes its own receipt; no
// delivery, transfer, or platform record is seeded by the fixture.
public sealed class ProofSandbox:IDisposable {
    const string A="WeekA40",B="WeekB40";
    readonly ReceiveSandbox sandbox;
    public Store Db=>sandbox.Db;
    public string Database=>sandbox.Database;
    public string Platform=>Database+".simulated-platform.db";
    public string Output {get;}
    public string Input {get;}
    public string Tail=>sandbox.Tail;
    public SubmissionRow Submission {get;}

    ProofSandbox(ReceiveSandbox receive){
        sandbox=receive;
        var intake=Db.Intakes().Single(x=>x.Show==A);
        Input=intake.Local;
        Output=intake.Output;
        Submission=Db.Submissions().Single();
        var delivery=Db.Deliveries().Single();
        var transfer=Db.Transfers().Single();
        if(Db.Control().Intent!="stopped"||Db.WeekIntakeHistory().Single() is not {Pending:0,Handed:2,Bound:1}||
            Db.Intakes().Count!=2||Db.RenderJobs().Count!=2||Db.Jobs().Count!=0||
            !Db.RenderJobs().Any(x=>x.Show==B&&x.State=="completed")||
            Submission is not {Show:A,Season:1,Episode:3,State:"accepted"}||!File.Exists(Platform)||
            delivery.State!="回读一致"||delivery.RenderId!=intake.RenderId||delivery.Hash!=Submission.Version||
            delivery.Attempt!=Submission.Attempt||delivery.Aid!=Submission.Aid||
            transfer.RenderId!=intake.RenderId||transfer.Percent!=100||transfer.Total!=new FileInfo(Output).Length||
            MediaEngine.Hash(Input)!=intake.Digest||MediaEngine.Hash(Output)!=Submission.Version)
            throw new InvalidDataException("交付核验夹具必须停机、两番各出一片且仅星港完成模拟回读。");
    }

    public static async Task<ProofSandbox> Create(string temp,string fixture,string worker,string ffmpeg){
        // A synchronous STA caller may be waiting for this fixture before pumping WPF.
        return await Task.Run(async ()=>{
            using var budget=new CancellationTokenSource(TimeSpan.FromMinutes(3));
            var ct=budget.Token;
            var root=Directory.CreateDirectory(Path.Combine(temp,"proof-"+Guid.NewGuid().ToString("N"))).FullName;
            await WeekLabAssets.PrepareRenderAsync(root,DateTimeOffset.UtcNow,ffmpeg,ct);
            var receive=new ReceiveSandbox(temp,fixture,ffmpeg);
            var db=receive.Db;
            try{
                File.Copy(Path.Combine(root,"tail","tail.mp4"),receive.Tail,true);
                var enrollment=receive.Preview();
                if(enrollment.Items.Length!=2||enrollment.Items.Any(x=>x.Present||x.Row.Episode!=3)||
                    db.EnrollWeek(enrollment,[A],ct).Length!=2)
                    throw new InvalidOperationException("交付核验未能登记两部番的第三集。");
                foreach(var id in new[]{A,B}){
                    var item=db.Inbox().Single(x=>x.Gap.Id==id);
                    File.Copy(Path.Combine(root,"input",id+".mp4"),item.ExpectedPath);
                }
                await RunWorker(receive,worker,ct);
                return new ProofSandbox(receive);
            }catch{
                try{if(db.Control().Intent!="stopped")db.Stop();}
                finally{receive.Dispose();}
                throw;
            }
        }).ConfigureAwait(false);
    }

    static async Task RunWorker(ReceiveSandbox receive,string worker,CancellationToken ct){
        var path=receive.Database;
        var db=receive.Db;
        var start=new ProcessStartInfo(Path.GetFullPath(worker)){
            UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden
        };
        start.ArgumentList.Add("--db");
        start.ArgumentList.Add(path);
        using var child=Process.Start(start)??throw new IOException("无法启动交付核验后台。");
        try{
            await RuntimePaths.Send(path,"status").WaitAsync(ct);
            while(db.RenderJobs().Count(x=>x.State=="completed")!=2||!db.Deliveries().Any(x=>x.State=="回读一致")){
                if(db.RenderJobs().FirstOrDefault(x=>x.State=="needs_review") is {} issue)
                    throw new InvalidOperationException("交付核验需要复核："+issue.Error);
                if(db.Deliveries().Any(x=>x.State.StartsWith("需核实",StringComparison.Ordinal)))
                    throw new InvalidOperationException("模拟传输进入待核实，请检查独立库和成片凭据。");
                if(child.HasExited||db.Control().Intent!="simulation"||db.RenderJobs().Any(x=>x.State=="failed")||
                    db.Inbox().Any(x=>x.Status is "待核实" or "已关闭" or "已失效"))
                    throw new InvalidOperationException("交付核验后台未能完成合成件交接、出片或回读。");
                await Task.Delay(250,ct);
            }
            await RuntimePaths.Send(path,"shutdown").WaitAsync(ct);
            if(!child.WaitForExit(10000)||child.ExitCode!=0)throw new IOException("交付核验后台未正常停机。");
        }finally{
            if(!child.HasExited){
                try{await RuntimePaths.Send(path,"shutdown");}catch(IOException){}catch(OperationCanceledException){}
                if(!child.WaitForExit(5000)&&!child.HasExited){child.Kill(entireProcessTree:true);child.WaitForExit(5000);}
            }
        }
    }

    public void Dispose()=>sandbox.Dispose();
}
