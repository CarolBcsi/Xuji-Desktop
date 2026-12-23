using System.Text.Json;
using Xuji.Core;

static class ShortBatchTests {
    public static async Task Run(string temp,string ffmpeg,string ffprobe,string sample,string ending,Action<bool,string> check){
        void Test(bool ok,string name)=>check(ok,"04-24 短版批量 "+name);
        static async Task<bool> Refused(Func<Task> run){
            try{await run();return false;}
            catch(Exception e) when(e is InvalidOperationException or IOException or InvalidDataException or OperationCanceledException){return true;}
        }
        var root=Directory.CreateDirectory(Path.Combine(temp,"短版 "+Guid.NewGuid().ToString("N"))).FullName;
        var input=Directory.CreateDirectory(Path.Combine(root,"授权样片")).FullName;
        var output=Directory.CreateDirectory(Path.Combine(root,"成片")).FullName;
        var db=Path.Combine(root,"short.db");
        var a=Path.Combine(input,"影之实力者 S01E01.mp4");
        var b=Path.Combine(input,"影之实力者 S1 第02集.mp4");
        var foreign=Path.Combine(input,"白昼 S1 第03集.mp4");
        var tail=Path.Combine(input,"快速上传.mp4");
        File.Copy(sample,a);File.Copy(ending,tail);File.Copy(sample,foreign);
        await MediaEngine.Run(ffmpeg,["-nostdin","-v","error","-n","-i",sample,"-c:v","mpeg4","-c:a","copy",b]);
        var original=new[]{a,b,tail}.ToDictionary(x=>x,MediaEngine.Hash);
        long[] ids;
        using(var s=new Store(db)){
            s.ConfigureEncoder(ffmpeg);
            s.SetRenderPreferences(new(){Route=RenderRoute.Standard});
            Task<ShortBatchPlan> Plan()=>s.PreviewShortBatch([b,a],tail,output,"独立标题");
            var plan=await Plan();
            Test(s.Shows().Count==0&&s.RenderJobs().Count==0&&!Directory.EnumerateFiles(output).Any(),"只预览无建单");
            Test(plan.Lines.Select(x=>x.Info.Episode).SequenceEqual([1,2])&&plan.Lines[0].FileName=="影之实力者 S1 第01集.mp4","按季集命名与排序");
            Test(plan.Lines[0].Info.Title=="独立标题 第1季 第1集"&&plan.Lines[0].Media is {Audio:true,FrameRate:"24/1"},"标题不改片名，预览读取帧率与音轨");
            Test(await Refused(()=>s.PreviewShortBatch([a,foreign],tail,output,"")),"混番不入队");
            Test(await Refused(()=>s.PreviewShortBatch([a,a],tail,output,"")),"拒绝重复文件");
            Test(await Refused(()=>s.PreviewShortBatch([a,b],a,output,"")),"尾段不得兼作正片");
            Test(await Refused(()=>s.PreviewShortBatch([a],tail,input,"")),"输出不得进入源目录");
            Test(await Refused(()=>s.QueueShortBatch(plan,false)),"不确认不入队");
            Test(await Refused(()=>s.QueueShortBatch(plan,true,new CancellationToken(true))),"取消无写入");
            var late=plan.Lines[1].Output;
            File.WriteAllText(late,"occupied");
            Test(await Refused(()=>s.QueueShortBatch(plan,true))&&s.RenderJobs().Count==0&&s.Shows().Count==0&&File.ReadAllText(late)=="occupied","第二项碰撞整批回滚，保留已有文件");
            File.Move(late,Path.Combine(root,"old.bin"));
            File.AppendAllText(tail,"changed");
            Test(await Refused(()=>s.QueueShortBatch(plan,true))&&s.RenderJobs().Count==0,"尾段变化整批拒绝");
            File.Copy(ending,tail,true);
            s.SetRenderPreferences(new(true,24));
            Test(await Refused(()=>s.QueueShortBatch(plan,true)),"预览后改配方失效");
            s.SetRenderPreferences(new(true,26));s.Stop();
            Test(await Refused(()=>s.QueueShortBatch(plan,true)),"停机代次淘汰旧预览");
            plan=await Plan();
            ids=await s.QueueShortBatch(plan,true);
            Test(ids.Length==2&&s.Control().Intent=="stopped"&&s.RenderJobs().All(x=>x.State=="queued")&&!s.Shows().Single().Upload,"确认后全批入队，保持停机和关闭投稿");
            Test(s.Shows().Single().Id.Length<=64&&s.Shows().Single().Id.All(char.IsAsciiLetterOrDigit),"身份符合档案核对格式");
            Test(await Refused(()=>s.QueueShortBatch(plan,true))&&s.RenderJobs().Count==2,"重复确认不重复建单");
        }
        using var reopened=new Store(db);
        Test(reopened.ShortBatchItem(ids[1])==new ShortBatchInfo("影之实力者",1,2,"独立标题 第1季 第2集"),"重开保留独立标题和季集");
        reopened.StartDrill();
        foreach(var id in ids){
            await RenderQueueRunner.RunOne(db,default);
            var job=reopened.RenderJobs().Single(x=>x.Id==id);
            Test(job.State=="completed"&&File.Exists(job.Output),"实际渲染第 "+id+" 项");
            var evidence=JsonSerializer.Deserialize<RenderEvidence>(job.Evidence)!;
            var m=await new MediaEngine(ffmpeg,ffprobe).Probe(job.Output);
            Test(m is {Width:1920,Height:1080,Audio:true,VideoCodec:"h264",AudioCodec:"aac",PixelFormat:"yuv420p"}&&
                m.FrameRate!=""&&Math.Abs(m.Duration-2)<0.25&&evidence.OutputHash==MediaEngine.Hash(job.Output),"音画、时长、帧率和成片指纹第 "+id+" 项");
            Test(evidence.Factor==26&&(id==ids[0]?evidence.Recipe.Contains("流拷贝"):evidence.Recipe.Contains("软编")),
                id==ids[0]?"兼容源只适配尾段并复用正片流":"不兼容源自动软编");
        }
        Test(original.All(x=>MediaEngine.Hash(x.Key)==x.Value)&&!reopened.Deliveries().Any(),"正片和尾段字节未变，不绑定投稿");
        Test(await Refused(()=>Task.Run(()=>reopened.BindDelivery(ids[1],1,1)))&&!reopened.Deliveries().Any(),"拒绝把第二集绑定到第一集");
        reopened.Stop();
    }
}
