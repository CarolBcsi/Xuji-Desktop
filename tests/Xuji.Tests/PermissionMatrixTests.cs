using Microsoft.Data.Sqlite;
using System.Text.Json;
using Xuji.Core;

public static class PermissionMatrixTests {
    const string Account="xuji-offline-media";
    static readonly int[] Bits=Enumerable.Range(0,8).ToArray();
    static string Label(int bits)=>Convert.ToString(bits,2).PadLeft(3,'0');
    static bool Matches(ShowRow r,int n)=>(r.Tracking,r.Download,r.Upload)==((n&4)!=0,(n&2)!=0,n==7);
    static bool Denied(Action attempt){
        try{attempt();return false;}catch(InvalidOperationException){return true;}
    }
    static void Enable(Store store,string id){
        foreach(var key in new[]{"tracking","download","upload"})store.SetPermission(id,key,true);
    }
    static string Fixture(string root,string name){
        var folder=Directory.CreateDirectory(Path.Combine(root,"inputs")).FullName;
        var path=Path.Combine(folder,name);
        File.WriteAllText(path,"non-executable synthetic fixture: "+name);
        return path;
    }
    // Synthetic render evidence only. Never start an encoder or use real media.
    static long Enqueue(Store store,string root,string show,string suffix){
        var input=Fixture(root,suffix+".bin");
        return store.EnqueueRender(show,input,input,Path.Combine(root,suffix+".fixture"),input,input);
    }
    static RenderEvidence Output(RenderJob job){
        File.WriteAllText(job.Output,"synthetic output "+job.Show+"-"+job.Id);
        return new(job.Output,job.SourceHash,job.TailHash,MediaEngine.Hash(job.Output),new(1,2,2,true,"fixture"));
    }
    static long Completed(Store store,string root,string show){
        var id=Enqueue(store,root,show,"done-"+show);
        var job=store.ClaimRender()??throw new Exception("Missing authorized render claim");
        if(job.Id!=id)throw new Exception("Claimed wrong render");
        store.FinishRender(job,Output(job),"");
        return id;
    }
    static void Deliver(Store store,IOfflinePlatform platform)=>store.ProcessDelivery(platform,default).GetAwaiter().GetResult();

    public static void Run(string temp,Action<bool,string> check){
        var home=Directory.CreateDirectory(Path.Combine(temp,"permissions-"+Guid.NewGuid().ToString("N"))).FullName;
        EntryPoints(Path.Combine(home,"entries"),check);
        WorkerMatrix(Path.Combine(home,"worker"),check);
        PauseTrace(Path.Combine(home,"pauses"),check);
        RenderWithdrawal(Path.Combine(home,"withdrawal"),check);
    }
    static void EntryPoints(string root,Action<bool,string> check){
        using var s=new Store(Path.Combine(root,"entries.db"));
        var batch=new List<string>();
        foreach(int n in Bits){
            var id="single"+n;
            s.UpsertLibraryShow(id,id,id,[],"");
            s.SetPermission(id,"tracking",(n&4)!=0);
            bool downloadDenied=Denied(()=>s.SetPermission(id,"download",(n&2)!=0));
            bool refused=Denied(()=>s.SetPermission(id,"upload",(n&1)!=0));
            check(downloadDenied==((n&6)==2)&&refused==((n&1)!=0&&n!=7)&&
                Matches(s.Shows().Single(x=>x.Id==id),n<4?0:n),
                $"02-09.01 individual tracking/download/upload {Label(n)}");
            var b="batch"+n;batch.Add(b);
            s.UpsertLibraryShow(b,b,b,[],"");
        }
        var keys=new[]{"upload","download","tracking"};
        for(int bit=2;bit>=0;bit--){
            var selected=Bits.Where(n=>(n&(1<<bit))!=0).Select(n=>batch[n]).ToArray();
            var result=s.BatchPermission(selected.Append(selected[0]),keys[bit],true);
            check(result.Count==selected.Length&&result.All(x=>x.Success==(bit switch{
                2=>true,1=>x.Id is "batch6" or "batch7",_=>x.Id=="batch7"})),
                "02-09.01 per-item batch outcomes and deduplication "+keys[bit]);
        }
        var input=Path.Combine(root,"map.json");
        var items=Bits.Select(n=>new{id="import"+n,site="sample"+n,local="sample"+n,
            enabled=(n&4)!=0,downloadEnabled=(n&2)!=0,uploadEnabled=(n&1)!=0}).ToArray();
        File.WriteAllText(input,JsonSerializer.Serialize(new{items}));
        check(s.Import(input).Added==8&&s.Import(input).Added==0,"02-09.01 import is idempotent");
        var monitor=Directory.CreateDirectory(Path.Combine(root,"02-追番监控")).FullName;
        Directory.CreateDirectory(Path.Combine(root,"01-B站投稿流水线"));
        var migrated=items.Select(x=>x with{id="migration"+x.id[^1]}).Append(
            new{id="skip",site="Excluded",local="Excluded",enabled=true,downloadEnabled=true,uploadEnabled=true}).ToArray();
        File.WriteAllText(Path.Combine(monitor,"monitor_map.json"),JsonSerializer.Serialize(new{items=migrated}));
        File.WriteAllText(Path.Combine(monitor,"下载名单.json"),JsonSerializer.Serialize(new{
            items=migrated.Where(x=>x.enabled&&x.downloadEnabled).Select(x=>new{x.id,enabled=true})
        }));
        File.WriteAllText(Path.Combine(monitor,"upload_rules.json"),"""{"skip":["excluded"]}""");
        using var target=new Store(Path.Combine(root,"migration.db"));
        target.CommitMigration(root,target.PreviewMigration(root).Fingerprint);
        var migratedRows=target.Shows().ToDictionary(x=>x.Id);
        check(migratedRows["skip"] is {Tracking:true,Download:true,Upload:false},
            "02-09.01 migration exclusion outranks source 111");
        using(var again=new Store(Path.Combine(root,"migration.db"))){
            again.CommitMigration(root,again.PreviewMigration(root).Fingerprint);
            again.StartDrill();
            check(Denied(()=>again.SetPermission("skip","upload",true))&&
                Denied(()=>again.BeginOfflineSubmission(Account,"skip",1,1,"fixture",again.Control().Generation))&&
                !again.Submissions().Any(),"02-09.01 imported skip denies intent after reopen and repeated merge");
            again.Stop();
        }
        s.StartDrill();
        foreach(int n in Bits){
            check(Matches(migratedRows["migration"+n],n),$"02-09.01 migration matrix {Label(n)}");
            foreach(var prefix in new[]{"single","batch","import"}){
                var id=prefix+n;
                var row=s.Shows().Single(x=>x.Id==id);
                s.SetFullCompletion(id,true);
                bool canDownload=s.PlanFull(id,1,[1],[],1).Single().Action=="待下载";
                bool refused=Denied(()=>s.BeginOfflineSubmission("entry",id,1,1,"fixture",s.Control().Generation));
                // Import preserves dormant preferences; new edits require tracking first.
                check(Matches(row,prefix!="import"&&n<4?0:n)&&canDownload==((n&6)==6)&&refused==(n!=7),
                    $"02-09.01 {prefix} persisted switches, download and upload gate {Label(n)}");
            }
        }
        s.SetPermission("single7","tracking",false);
        s.BatchPermission(["batch7","import7"],"download",false);
        check(s.Shows().Where(x=>x.Id.EndsWith('7')).All(x=>!x.Upload)&&
            s.Import(input).Conflicts.Any(x=>x.Id=="import7"),"02-09.01 prerequisite withdrawal immediate; reimport cannot elevate");
        s.SetPermission("single7","tracking",true);
        s.BatchPermission(["batch7","import7"],"download",true);
        check(s.Shows().Where(x=>x.Id.EndsWith('7')).All(x=>x.Tracking&&x.Download&&!x.Upload),
            "02-09.01 reopening prerequisites never implicitly restores upload");
        s.RemoveLibraryShow("batch7");
        var mixed=s.BatchPermission(["batch7","single7","missing"],"upload",true);
        check(mixed.Count==3&&mixed.Single(x=>x.Success).Id=="single7"&&
            Denied(()=>s.BeginOfflineSubmission("entry","batch7",1,2,"fixture",s.Control().Generation)),
            "02-09.01 batch isolates removed, missing and valid shows");
        s.RestoreLibraryShow("batch7");
        check(Matches(s.Shows().Single(x=>x.Id=="batch7"),0),"02-09.01 restoration starts without elevated rights");
        s.Stop();
        s.SaveBangumiCalendar([new(3301,"星港","星港",2,2025)]);
        s.BindBangumi("single4",3301);
        var selectedWatch=s.BangumiWatchlist().Single(x=>x.Subject==3301);
        using var peer=new Store(Path.Combine(root,"entries.db"));
        peer.SetPermission("single4","tracking",false);
        check(Denied(()=>s.SetWatchPermission(selectedWatch,"download",true)),
            "02-09.01 calendar cannot enable download after tracking withdrawal");
        peer.SetPermission("single4","tracking",true);
        peer.UnbindBangumi("single4");
        check(Denied(()=>s.SetWatchPermission(selectedWatch,"download",true)),
            "02-09.01 calendar cannot edit a show after subject binding changed");
        peer.BindBangumi("single4",3301);
        s.SetWatchPermission(selectedWatch,"download",true);
        check(Denied(()=>s.SetWatchPermission(selectedWatch,"upload",true))&&
            Matches(s.Shows().Single(x=>x.Id=="single4"),6),
            "02-09.01 stale calendar cannot escalate a newly enabled download to submission");
    }
    static void WorkerMatrix(string root,Action<bool,string> check){
        var file=Path.Combine(root,"worker.db");
        using var s=new Store(file);
        var now=DateTimeOffset.UtcNow;
        var episodes=Bits.Select(n=>new SiteDetail("worker"+n,"show"+n,1,"日本",1,"ok",[1,2,3],[],[],[],[])).ToArray();
        s.RecordScan(new("fixture","main",now,[1,2,3,4,5,6,7],episodes),now);
        foreach(var ep in episodes){
            s.ConfirmDiscovery("fixture",ep.Id,1,now);Enable(s,ep.Id);
        }
        s.StartDrill();
        var completed=episodes.Select(x=>Completed(s,root,x.Id)).ToArray();
        foreach(var id in completed)s.BindDelivery(id,1,1);
        var encoder=Fixture(root,"ffmpeg.exe");Fixture(root,"ffprobe.exe");s.ConfigureEncoder(encoder);
        var source=Fixture(root,"local.mp4");var tail=Fixture(root,"tail.mp4");
        foreach(var gap in s.DiscoveryQueue(now).Where(x=>x.Episode==2))s.AddIntake(gap,source,tail,false);
        // Deliberately persist raw, including contradictory, switches in this
        // private fixture so worker checks cannot rely on UI normalization.
        using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=file,Pooling=false}.ToString());
        db.Open();
        foreach(int n in Bits){
            using var cmd=db.CreateCommand();
            cmd.CommandText="UPDATE shows SET tracking=$t,download=$d,upload=$u WHERE id=$id";
            cmd.Parameters.AddWithValue("$id","worker"+n);
            cmd.Parameters.AddWithValue("$t",(n&4)!=0);
            cmd.Parameters.AddWithValue("$d",(n&2)!=0);
            cmd.Parameters.AddWithValue("$u",(n&1)!=0);
            if(cmd.ExecuteNonQuery()!=1)throw new Exception("Missing matrix fixture");
        }
        using var worker=new Store(file);
        var planned=worker.PreviewDispatch(worker.Dispatch());
        var gaps=worker.DiscoveryQueue(DateTimeOffset.UtcNow);
        foreach(int n in Bits){
            string show="worker"+n;
            bool receive=planned.Single(x=>x.Show==show&&x.Stage=="接收").Reason=="可领取";
            bool submit=planned.Single(x=>x.Show==show&&x.Stage=="模拟投稿").Reason=="待模拟提交";
            check(receive==((n&6)==6)&&gaps.Any(x=>x.Id==show&&x.Episode==3)==receive&&submit==(n==7),
                $"02-09.01 independent worker claim preview with raw persisted switches {Label(n)}");
        }
        s.SetScopePaused("show","worker6",true);s.SetScopePaused("show","worker7",true);
        check(!worker.ProcessIntake(default).GetAwaiter().GetResult()&&worker.Intakes().All(x=>x.State=="queued"),
            "02-09.01 worker cannot claim an unauthorized queued intake");
        s.SetScopePaused("show","worker6",false);s.SetScopePaused("show","worker7",false);
        var platform=new MemoryPlatform();
        s.SetPermission("worker7","download",false);
        Deliver(worker,platform);
        check(platform.SubmitCalls==0&&s.Transfers().Count==0&&s.Submissions().Count==0,
            "02-09.01 revoke after planning blocks transfer and submission");
        s.SetPermission("worker7","download",true);
        Deliver(worker,platform);
        check(platform.SubmitCalls==0&&s.Transfers().Count==0,"02-09.01 re-enable download not upload");
        s.SetPermission("worker7","upload",true);
        using(var cmd=db.CreateCommand()){
            cmd.CommandText="INSERT INTO review_blocks VALUES('worker7','show7',1,1,'fixture','2026-01-01T00:00:00Z')";
            cmd.ExecuteNonQuery();
        }
        Deliver(worker,platform);
        check(platform.SubmitCalls==0&&s.Transfers().Count==0&&s.Deliveries().Single(x=>x.Show=="worker7").State=="审核剔除",
            "02-09.01 111 cannot override episode exclusion");
        s.RestoreReview("worker7");Enable(s,"worker7");
        Deliver(worker,platform);Deliver(worker,platform);
        check(platform.SubmitCalls==1&&s.Submissions().Single().Show=="worker7"&&s.Transfers().Single().RenderId==completed[7],
            "02-09.01 only reauthorized 111 transfers and submits once");
        s.Stop();
    }
    sealed class PauseOnReceipt(Store ui):IOfflinePlatform {
        readonly MemoryPlatform platform=new();
        public int Calls=>platform.SubmitCalls;
        public async Task<OfflineReceipt> Submit(string account,string attempt,CancellationToken token){
            var receipt=await platform.Submit(account,attempt,token);
            // Deterministic pause after acceptance but before the worker receives the result.
            if(Calls==1)ui.SetScopePaused("upload","",true);
            return receipt;
        }
        public Task<OfflineReceipt[]> Find(string account,string attempt,CancellationToken token)=>platform.Find(account,attempt,token);
    }
    static void PauseTrace(string root,Action<bool,string> check){
        var file=Path.Combine(root,"pause.db");
        using var ui=new Store(file);
        foreach(var id in new[]{"alpha","beta"}){
            ui.UpsertLibraryShow(id,id,id,[],"");Enable(ui,id);
        }
        ui.StartDrill();
        using var worker=new Store(file);
        var a=Completed(worker,root,"alpha");var b=Completed(worker,root,"beta");
        var activeId=Enqueue(worker,root,"alpha","active");
        var active=worker.ClaimRender()!;
        var next=Enqueue(worker,root,"beta","next");
        worker.BindDelivery(a,1,1);worker.BindDelivery(b,1,1);
        var initial=worker.Control();
        ui.SetScopePaused("show","alpha",true);
        check(active.Id==activeId&&!worker.RenderStillAllowed(active)&&!worker.CanRunScope("upload","alpha")&&
            worker.CanRunScope("upload","beta")&&worker.CanRunScope("preparation","beta"),
            "01-05.01 pause alpha fences its active render and delivery but not beta");
        ui.SetScopePaused("preparation","",true);
        var platform=new PauseOnReceipt(ui);
        Deliver(worker,platform);
        check(platform.Calls==1&&worker.Submissions().Single() is {Show:"beta",State:"accepted"}&&
            !worker.CanRunScope("preparation","beta")&&!worker.CanRunScope("upload","beta"),
            "01-05.01 preparation pause permits beta submission; in-flight receipt survives upload pause");
        ui.SetScopePaused("show","alpha",false);
        Deliver(worker,platform);
        check(!worker.RenderStillAllowed(active)&&!worker.CanRunScope("upload","alpha")&&platform.Calls==1,
            "01-05.01 show resume cannot override two paused stages");
        ui.SetScopePaused("preparation","",false);
        check(worker.RenderStillAllowed(active)&&worker.CanRunScope("preparation","beta")&&
            !worker.CanRunScope("upload","beta")&&worker.Control()==initial,
            "01-05.01 preparation resumes active job without resetting queue generation");
        worker.FinishRender(active,Output(active),"");
        var late=worker.ClaimRender()!;
        check(late.Id==next&&worker.RenderJobs().Single(x=>x.Id==activeId).State=="completed",
            "01-05.01 upload-only pause leaves next preparation eligible");
        ui.SetScopePaused("show","alpha",true);
        ui.SetScopePaused("upload","",false);
        Deliver(worker,platform);
        check(platform.Calls==1&&worker.RenderStillAllowed(late)&&!worker.CanRunScope("upload","alpha"),
            "01-05.01 global upload resume cannot release a per-show hold");
        ui.SetScopePaused("show","alpha",false);
        Deliver(worker,platform);Deliver(worker,platform);
        check(platform.Calls==2&&worker.Submissions().Select(x=>x.Show).Order().SequenceEqual(["alpha","beta"])&&
            worker.Deliveries().All(x=>x.State=="回读一致"),"01-05.01 resumed shows retain receipts without duplicate submission");
        ui.SetScopePaused("preparation","",true);ui.SetScopePaused("upload","",true);ui.SetScopePaused("show","beta",true);
        ui.Stop();
        ui.SetScopePaused("preparation","",false);ui.SetScopePaused("upload","",false);ui.SetScopePaused("show","beta",false);
        check(worker.Control().Intent=="stopped"&&!worker.RenderStillAllowed(late)&&!worker.CanRunScope("upload","beta")&&
            Denied(()=>worker.BeginOfflineSubmission(Account,"beta",1,2,"next",worker.Control().Generation)),
            "01-05.01 all-stop outranks every local resume and fresh submission");
        ui.StartDrill();
        worker.FinishRender(late,Output(late),"");
        check(worker.Control().Generation!=initial.Generation&&worker.RenderJobs().Single(x=>x.Id==late.Id).State=="needs_review"&&
            Denied(()=>worker.BeginOfflineSubmission(Account,"beta",1,2,"next",initial.Generation)),
            "01-05.01 restarted queue rejects old-generation render completion and old upload intent");
        ui.Stop();
    }
    static void RenderWithdrawal(string root,Action<bool,string> check){
        foreach(var key in new[]{"tracking","download"}){
            var home=Path.Combine(root,key);
            var path=Path.Combine(home,"revoked.db");
            using var ui=new Store(path);
            var show=ui.EnsureMediaFixture();
            Enable(ui,show);ui.StartDrill();
            using var worker=new Store(path);
            var running=Enqueue(worker,home,show,"running");
            var job=worker.ClaimRender()!;
            var queued=Enqueue(worker,home,show,"queued");
            ui.SetPermission(show,key,false);
            check(job.Id==running&&!worker.RenderStillAllowed(job),"02-09.01 "+key+" withdrawal fences active manual render");
            worker.FinishRender(job,Output(job),"");
            check(worker.RenderJobs().Single(x=>x.Id==running).State=="needs_review"&&
                worker.ClaimRender()==null&&worker.RenderJobs().Single(x=>x.Id==queued).State=="queued",
                "02-09.01 "+key+" withdrawal blocks both publication and next manual render claim");
            ui.SetPermission(show,key,true);
            check(worker.ClaimRender()?.Id==queued&&!worker.Shows().Single().Upload,
                "02-09.01 "+key+" restoration permits preparation without restoring upload");
            ui.Stop();
        }
    }
}
