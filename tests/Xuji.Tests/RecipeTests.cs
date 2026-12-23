using System.Text.Json;
using Xuji.Core;

static class RecipeTests {
    public static async Task Run(string temp,string ffmpeg,string ffprobe,string sample,string ending,Action<bool,string> check){
        void Test(bool ok,string name)=>check(ok,"04-25 时间线 "+name);
        static async Task<bool> Denied(Func<Task> run){
            try{await run();return false;}
            catch(Exception e) when(e is IOException or InvalidOperationException or InvalidDataException or OperationCanceledException){return true;}
        }
        var root=Directory.CreateDirectory(Path.Combine(temp,"时间线-"+Guid.NewGuid().ToString("N"))).FullName;
        var input=Directory.CreateDirectory(Path.Combine(root,"来源")).FullName;
        var output=Directory.CreateDirectory(Path.Combine(root,"输出")).FullName;
        var movie=Path.Combine(input,"蓝海 S02E03.mp4");
        var tail=Path.Combine(input,"快速上传.mp4");
        var extended=Path.Combine(input,"授权长尾段.mp4");
        File.Copy(sample,movie);File.Copy(ending,tail);
        await MediaEngine.Run(ffmpeg,["-nostdin","-v","error","-n","-f","lavfi","-i","color=c=red:s=176x144:r=25",
            "-f","lavfi","-i","sine=frequency=600:sample_rate=44100","-t","2.5","-c:v","libx264","-pix_fmt","yuv420p","-c:a","aac",extended]);
        var originals=new[]{movie,tail,extended}.ToDictionary(x=>x,MediaEngine.Hash);
        var database=Path.Combine(root,"recipes.db");
        var recipes=Enum.GetValues<TimelineRecipe>();
        var tasks=new Dictionary<long,TimelineRecipe>();
        using(var s=new Store(database)){
            s.ConfigureEncoder(ffmpeg);
            s.SetRenderPreferences(new(false,26));
            Task<ShortBatchPlan> Plan(TimelineRecipe kind,string dest)=>s.PreviewShortBatch([movie],
                kind is TimelineRecipe.Short or TimelineRecipe.HistoryShort?tail:extended,dest,"",timeline:kind);
            Test(await Denied(()=>Plan((TimelineRecipe)99,output)),"未定义配方不执行");
            Test(await Denied(()=>Task.Run(()=>s.SetRenderPreferences(new(){Timeline=TimelineRecipe.Long}))),"不允许把长版设为默认");
            Test(await Denied(()=>Plan(TimelineRecipe.Long,input)),"长版不能输出至原目录");
            Test(await Denied(()=>Plan(TimelineRecipe.HistoryMax,Path.Combine(output,"..","来源"))),"历史补档拒绝归一化后指向原目录的别名");
            var alternate=await Plan(TimelineRecipe.Long,output);
            Test(await Denied(()=>s.QueueShortBatch(alternate,true)),"勾选素材授权不等于明确选择长版");
            Test(await Denied(()=>s.QueueShortBatch(alternate,true,confirmed:TimelineRecipe.HistoryMax))&&s.RenderJobs().Count==0,
                "预览后档位不符无建单");
            foreach(var kind in recipes){
                var plan=await Plan(kind,output);
                var id=(await s.QueueShortBatch(plan,true,confirmed:kind)).Single();
                tasks.Add(id,kind);
            }
            Test(s.RenderJobs().Select(x=>x.Output).Distinct().Count()==recipes.Length,"同一原片的五条时间线各有独立输出");
            Test(tasks.Keys.Select(s.BatchFingerprint).Where(x=>x?.Length==64).Distinct().Count()==recipes.Length,
                "相同正片和尾段在不同配方下仍有独立任务指纹");
            Test(s.GetRenderPreferences()==new RenderPreferences(false,26)&&s.Control().Intent=="stopped","切换配方保留手调 26 和停机状态");
            s.SetRenderPreferences(new(true,19));
        }
        using var db=new Store(database);
        Test(tasks.All(x=>db.PreferencesForRender(x.Key)==new RenderPreferences(false,26){Timeline=x.Value}),"重启仍用各自冻结的配方和 CRF");
        void Inject(string sql){
            using var other=new Microsoft.Data.Sqlite.SqliteConnection(
                new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder{DataSource=database}.ToString());
            other.Open();using var command=other.CreateCommand();command.CommandText=sql;command.ExecuteNonQuery();
        }
        var longId=tasks.Single(x=>x.Value==TimelineRecipe.Long).Key;
        db.StartDrill();
        Inject($"UPDATE render_job_preferences SET factor=20 WHERE job_id={longId}");
        Test(db.PreviewDispatch(db.Dispatch()).Any(x=>x.Stage=="渲染"&&x.TaskId==longId&&x.Reason.Contains("配方变化")),
            "排队后更改冻结参数会拦截执行");
        Inject($"UPDATE render_job_preferences SET factor=26 WHERE job_id={longId}");
        var engine=new MediaEngine(ffmpeg,ffprobe);
        for(int i=0;i<tasks.Count;i++)await RenderQueueRunner.RunOne(database,default);
        db.Stop();db.SetRenderPreferences(new(false,26));
        foreach(var job in db.RenderJobs()){
            var kind=tasks[job.Id];
            Test(job.State=="completed"&&File.Exists(job.Output),kind.Name()+" 实际出片");
            var evidence=JsonSerializer.Deserialize<RenderEvidence>(job.Evidence)!;
            var m=await engine.Probe(job.Output);
            var expected=kind is TimelineRecipe.Short or TimelineRecipe.HistoryShort?2:3.5;
            Test(evidence.Timeline==kind&&evidence.Factor==26&&m is {Audio:true,VideoCodec:"h264",PixelFormat:"yuv420p"}&&
                Math.Abs(m.Duration-expected)<0.25&&evidence.OutputHash==MediaEngine.Hash(job.Output),kind.Name()+" 原片加一次指定尾段，无循环补时");
            await db.VerifyRenderReuse(job);
        }
        var firstLong=db.RenderJobs().Single(x=>tasks[x.Id]==TimelineRecipe.Long);
        Test(await Denied(()=>Task.Run(()=>db.EnqueueRender(firstLong.Show,movie,extended,firstLong.Output,ffmpeg,ffprobe))),
            "普通入队不能复用长版");
        Test(await Denied(()=>db.PreviewShortBatch([movie],extended,output,"",timeline:TimelineRecipe.Long)),
            "二次出片不覆盖已有同名成片");
        Inject($"UPDATE batch_timelines SET version='obsolete' WHERE render_id={longId}");
        Test(await Denied(()=>db.VerifyRenderReuse(firstLong)),"过期的长版配方不复用");
        var settings=new RenderPreferences(){Timeline=TimelineRecipe.Long};
        var target=Path.Combine(output,"测试 [显式长版].mp4");
        Test(await Denied(()=>engine.Render(movie,extended,Path.Combine(output,Path.GetFileName(movie)),settings:settings)),
            "显式长版不能冒用原片名");
        Test(await Denied(()=>engine.Render(movie,extended,Path.Combine(root,"SOURCE~1","测试 [显式长版].mp4"),settings:settings)),
            "短路径别名拒绝写入");
        Test(await Denied(()=>engine.Render(movie,extended,target,allowPublish:()=>false,settings:settings))&&!File.Exists(target),
            "发布前撤销不产生正式成片");
        var duplicate=Path.Combine(input,Path.GetFileName(target));
        File.Copy(sample,duplicate);
        Test(await Denied(()=>engine.Render(duplicate,extended,target,settings:settings))&&!File.Exists(target),
            "独立目录也不允许长版碰撞同名源文件");
        var invalid=Path.Combine(input,"异常尾段.mp4");
        File.WriteAllText(invalid,"invalid");
        Test(await Denied(()=>engine.Render(movie,invalid,target,settings:settings))&&!File.Exists(target),"探测失败不产生正式成片");
        Test(await Denied(()=>engine.Render(movie,extended,target,allowPublish:()=>{
            File.WriteAllText(target,"existing");return true;
        },settings:settings))&&File.ReadAllText(target)=="existing","发布前新出现同名文件也不覆盖");
        Test(originals.All(x=>MediaEngine.Hash(x.Key)==x.Value)&&db.Deliveries().Count==0,"成功、中断、失败均未更改原件或发起投稿");
    }
}
