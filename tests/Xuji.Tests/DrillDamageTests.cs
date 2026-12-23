using Xuji.Core;

public static class DrillDamageTests {
    // Synchronous so the interruption lands before the stage is published.
    sealed class Checkpoint(Action tick):IProgress<string> {
        public void Report(string value)=>tick();
    }

    public static async Task Run(string temp,Action<bool,string> check){
        var home=Directory.CreateDirectory(Path.Combine(temp,"damage-"+Guid.NewGuid().ToString("N"))).FullName;
        string Folder(string name)=>Directory.CreateDirectory(Path.Combine(home,name)).FullName;
        var root=Folder("history");
        var input=Folder("snapshots");
        var db=Path.Combine(home,"live.db");
        using var live=new Store(db);
        live.StartDrill();
        live.SeedDrill();
        var source=OfflineBackup.Create(db,input).Directory;
        var preview=RestoreDrill.Inspect(source);
        var sourceFile=Path.Combine(source,"offline.db");
        var hash=MediaEngine.Hash(sourceFile);
        void Test(bool ok,string name)=>check(ok,"恢复防损 · "+name);
        static async Task<bool> Rejected(Func<Task> operation){
            try{await operation();return false;}
            catch(Exception e)when(e is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException){return true;}
        }

        var lengthy=Folder(new string('z',Math.Max(1,155-home.Length)));
        Test(await Rejected(()=>RestoreDrill.Run(preview,lengthy))&&!Directory.EnumerateFileSystemEntries(lengthy).Any(),
            "超长根目录提前提示，不生成半套历史");
        var nested=Directory.CreateDirectory(Path.Combine(source,"nested")).FullName;
        foreach(var path in new[]{input,source,nested})
            Test(await Rejected(()=>RestoreDrill.Run(preview,path))&&!Directory.EnumerateDirectories(path,"drill-*").Any(),
                "不在快照"+(path==input?"上级":path==source?"本身":"下级")+"写入演练");

        foreach(var ext in new[]{"-wal","-journal",".simulated-platform.db-shm"}){
            var extra=sourceFile+ext;
            File.WriteAllText(extra,"test sidecar");
            Test(await Rejected(()=>RestoreDrill.Run(preview,root))&&File.ReadAllText(extra)=="test sidecar"&&
                !Directory.EnumerateFileSystemEntries(root).Any(),"预检后出现 "+ext+" 时中止，不接管旁路文件");
            File.Move(extra,Path.Combine(home,"retained"+ext));
        }

        // Pause after both snapshots exist but before publication. A second
        // user action must not disturb the first run or publish its staging tree.
        string? Pending(string dir)=>Directory.EnumerateDirectories(dir,"drill-*.partial")
            .FirstOrDefault(p=>File.Exists(Path.Combine(p,"drill.json")));
        using(var stop=new CancellationTokenSource()){
            var ready=new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var resume=new ManualResetEventSlim();
            var first=RestoreDrill.Run(preview,root,stop.Token,new Checkpoint(()=>{
                if(Pending(root) is not string staged||!ready.TrySetResult(staged))return;
                if(!resume.Wait(TimeSpan.FromSeconds(30)))throw new TimeoutException("恢复演练重入测试未释放");
            }));
            string partial;
            try{
                if(await Task.WhenAny(first,ready.Task)!=ready.Task){
                    await first;
                    throw new InvalidOperationException("未观察到待发布演练");
                }
                partial=await ready.Task;
                Test(await Rejected(()=>Task.Run(()=>RestoreDrill.Inspect(Path.Combine(partial,"baseline")))),
                    "取消前不能把临时目录内部基线用作完整快照");
                Test(await Rejected(()=>RestoreDrill.Run(preview,root))&&
                    Directory.EnumerateDirectories(root).Single()==partial&&RestoreDrill.List(root).Length==0,
                    "同目录并发进入被拒，已写完凭据的临时分支仍不可见");
            }finally{stop.Cancel();resume.Set();}
            var cancelled=false;
            try{await first;}catch(OperationCanceledException){cancelled=true;}
            Test(cancelled&&Directory.Exists(partial)&&await Rejected(()=>RestoreDrill.Verify(partial))&&
                RestoreDrill.List(root).Length==0,"最终复核前取消，保留中间件但不得按历史复核");
        }

        var interrupted=Folder("interrupted");
        bool damaged=false;
        var rejected=await Rejected(()=>RestoreDrill.Run(preview,interrupted,progress:new Checkpoint(()=>{
            if(damaged||Pending(interrupted) is not string stage)return;
            File.AppendAllText(Path.Combine(stage,"drill.json")," ");
            damaged=true;
        })));
        Test(damaged&&rejected&&Pending(interrupted)!=null&&RestoreDrill.List(interrupted).Length==0,
            "发布前凭据字节变化即阻断，不只验内存副本");

        var a=await RestoreDrill.Run(preview,root);
        Test(await RestoreDrill.Verify(a.Directory)==a&&RestoreDrill.List(root).SequenceEqual([a.Directory]),
            "取消释放互斥后可重试，不登记残留临时件");
        var proof=Path.Combine(a.Directory,"drill.json");
        File.Move(proof,proof+".saved");
        Test(await Rejected(()=>RestoreDrill.Verify(a.Directory))&&RestoreDrill.List(root).Length==0,
            "凭据缺失不复核、不展示");
        File.WriteAllText(proof,File.ReadAllText(proof+".saved")+" ");
        Test(await Rejected(()=>RestoreDrill.Verify(a.Directory))&&RestoreDrill.List(root).Length==0,
            "语义相同而字节改变的凭据不可冒用原目录标识");
        File.Move(proof,proof+".broken");
        File.Move(proof+".saved",proof);

        live.Stop();
        var other=RestoreDrill.Inspect(OfflineBackup.Create(db,input).Directory);
        var b=await RestoreDrill.Run(other,root);
        foreach(var (target,replacement) in new[]{(a.Baseline,b.Baseline),(a.Trial,b.Trial)}){
            var held=Path.Combine(home,"held");
            Directory.Move(target,held);
            Directory.Move(replacement,target);
            try{
                OfflineBackup.Verify(target);
                Test(await Rejected(()=>RestoreDrill.Verify(a.Directory)),
                    (target==a.Baseline?"停机基线":"试开分支")+"被另一完整有效快照替换仍拒收");
            }finally{
                Directory.Move(target,replacement);
                Directory.Move(held,target);
            }
        }
        Test(await RestoreDrill.Verify(a.Directory)==a&&await RestoreDrill.Verify(b.Directory)==b&&
            MediaEngine.Hash(sourceFile)==hash,"两套原配分支恢复可核验，故障未写回输入");
        File.AppendAllText(Path.Combine(a.Trial,"offline.db"),"damage");
        Test(await Rejected(()=>RestoreDrill.Verify(a.Directory))&&await RestoreDrill.Verify(b.Directory)==b,
            "试开库尾部损坏仅阻断受影响演练，不污染其他历史");
    }
}
