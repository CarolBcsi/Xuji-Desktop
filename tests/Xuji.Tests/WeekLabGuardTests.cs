using Xuji.Core;

public static class WeekLabGuardTests {
    sealed class Inline(Action<WeekLabStep> notify):IProgress<WeekLabStep>{
        public void Report(WeekLabStep step)=>notify(step);
    }

    public static async Task Run(string temp,string worker,string ffmpeg,Action<bool,string> check){
        void Test(bool ok,string label)=>check(ok,"实训保护 · "+label);
        worker=Path.GetFullPath(worker);
        ffmpeg=Path.GetFullPath(ffmpeg);
        var tools=Directory.CreateDirectory(Path.Combine(temp,"lab-tools-"+Guid.NewGuid().ToString("N"))).FullName;
        var other=Path.Combine(tools,"Xuji.Worker.exe");
        var unpaired=Path.Combine(tools,"ffmpeg.exe");
        async Task<bool> Rejected(string host,string encoder,string reason){
            int calls=0;
            try{await WeekLab.RunAsync(host,encoder,false,new Inline(_=>calls++),default);}
            catch(InvalidOperationException e)when(e.Message.Contains(reason)){return calls==0;}
            return false;
        }
        Test(await Rejected(other,ffmpeg,"缺少独立后台"),"后台缺失时在创建实训数据前中止");
        // Deliberately non-executable placeholders. Neither is used by a real lab run.
        File.WriteAllText(unpaired,"missing probe");
        Test(await Rejected(worker,unpaired,"FFprobe"),"缺少同目录探测工具时不启动演练");
        File.WriteAllText(other,"not an executable");
        File.WriteAllText(Path.Combine(tools,"Xuji.Core.dll"),"different build");
        Test(await Rejected(other,ffmpeg,"同一构建"),"独立后台组件摘要不符时不启动进程");

        static string Database(string root)=>Path.Combine(root,"queue","offline.db");
        static string Target(string root)=>Path.Combine(root,"drop","WeekA40-S01E03.mp4");
        static bool Live(string root){
            if(!Mutex.TryOpenExisting("Local\\"+RuntimePaths.Pipe(Database(root)),out var owner))return false;
            owner.Dispose();
            return true;
        }
        static bool Locked(string path){
            // Probe write access without truncating or writing even if a pin regresses.
            try{using var file=File.Open(path,FileMode.Open,FileAccess.Write,FileShare.ReadWrite|FileShare.Delete);return false;}
            catch(IOException e)when((e.HResult&0xffff)==32){return true;}
        }
        static bool Released(string path){
            using var file=File.Open(path,FileMode.Open,FileAccess.ReadWrite,FileShare.None);
            return file.Length>0;
        }
        static bool Stopped(Store db)=>db.Control().Intent=="stopped"&&!db.Submissions().Any()&&
            !db.Deliveries().Any()&&!db.Transfers().Any();
        string collision="";
        byte[] marker="reserved drop slot"u8.ToArray();
        bool inserted=false,blocked=false;
        var conflict=new Inline(step=>{
            if(step.Stage=="准备")collision=step.Detail;
            if(step.Stage!="登记")return;
            using(var file=File.Open(Target(collision),FileMode.CreateNew,FileAccess.Write,FileShare.None))
                file.Write(marker);
            inserted=true;
        });
        try{await WeekLab.RunAsync(worker,ffmpeg,false,conflict,default);}
        catch(Exception e)when(inserted&&e is IOException or InvalidOperationException or InvalidDataException){blocked=true;}
        Test(blocked&&File.ReadAllBytes(Target(collision)).SequenceEqual(marker),
            "登记后同名文件抢先到达时不覆盖、不继续交接");
        using(var db=new Store(Database(collision))){
            Test(!Live(collision)&&Stopped(db)&&!db.Intakes().Any()&&db.WeekIntakeHistory().Single().Pending==0,
                "投递冲突后独立后台释放实例锁，重开无有效等待或受理");
        }

        string root="";
        string[] originals=[];
        bool sourceLock=false,dropLock=false,active=false,cancelled=false;
        using var stop=new CancellationTokenSource();
        var probe=new Inline(step=>{
            if(step.Stage=="准备"){
                root=step.Detail;
                originals=[Path.Combine(root,"input","WeekA40.mp4"),Path.Combine(root,"input","WeekB40.mp4"),
                    Path.Combine(root,"tail","tail.mp4")];
                sourceLock=originals.All(Locked);
            }
            if(step.Stage!="交接"||step.Show!="WeekA40")return;
            active=Live(root);
            dropLock=Locked(Target(root))&&originals.All(Locked);
            stop.Cancel();
        });
        try{await WeekLab.RunAsync(worker,ffmpeg,false,probe,stop.Token);}
        catch(OperationCanceledException)when(stop.IsCancellationRequested){cancelled=true;}
        Test(sourceLock&&root!=collision,"新库准备时两份合成输入及共用尾段拒绝并发写入");
        Test(active&&dropLock,"首集交接时后台仍运行，投递副本和三份输入持续锁定");
        Test(cancelled&&!Live(root)&&originals.All(Released)&&Released(Target(root)),
            "同步取消返回前后台已退出，合成件、尾段和投递副本可独占打开");
        using var stopped=new Store(Database(root));
        Test(Stopped(stopped)&&stopped.Intakes().Single().Digest==MediaEngine.Hash(Target(root))&&
            MediaEngine.Hash(originals[0])==MediaEngine.Hash(Target(root))&&stopped.WeekIntakeHistory().Single().Handed==1,
            "取消后重开只有一份原样交接，无模拟投递或回执");
    }
}
