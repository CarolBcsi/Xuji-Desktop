using System.Text.Json;
using Xuji.Core;

static class MediaFallbackTests {
    sealed class FaultAdapter(Func<ResolveRenderRequest,CancellationToken,Task> render):IResolveRenderAdapter {
        public int Calls;
        public Task RenderAsync(ResolveRenderRequest request,CancellationToken token){
            Calls++;return render(request,token);
        }
    }
    public static async Task Run(string temp,string ffmpeg,string ffprobe,string sample,string ending,Action<bool,string> check){
        void Test(bool ok,string name)=>check(ok,"04-25 回退 "+name);
        static async Task<bool> Refused(Func<Task> run){
            try{await run();return false;}catch(Exception e)when(e is InvalidOperationException or IOException or InvalidDataException){return true;}
        }
        static async Task<bool> Cancelled(Func<Task> run){
            try{await run();return false;}catch(OperationCanceledException){return true;}
        }
        var root=Directory.CreateDirectory(Path.Combine(temp,"route-"+Guid.NewGuid().ToString("N"))).FullName;
        var source=Directory.CreateDirectory(Path.Combine(root,"input")).FullName;
        var unusual=Path.Combine(source,"非标.mp4");
        await MediaEngine.Run(ffmpeg,["-nostdin","-v","error","-n","-f","lavfi","-i","testsrc2=size=320x182:rate=24",
            "-f","lavfi","-i","sine=frequency=440:sample_rate=48000","-t","1","-c:v","libx264","-pix_fmt","yuv420p","-c:a","aac",unusual]);
        var original=new[]{unusual,sample,ending}.ToDictionary(x=>x,MediaEngine.Hash);
        string Out(string name)=>Path.Combine(root,"outputs",name+".mp4");
        var selected=new RenderPreferences(true,26){Route=RenderRoute.Resolve};
        var hardware=selected with{Route=RenderRoute.Vulkan};
        bool requestOk=false;
        var adapter=new FaultAdapter((request,_)=>{
            requestOk=request.Source==sample&&request.Tail==ending&&request.Settings==selected&&
                request.SourceHash==original[sample]&&request.TailHash==original[ending]&&request.Destination.EndsWith(".resolve.mp4");
            throw new IOException("模拟适配器未启动");
        });
        bool hardwareArgs=false,hardwareFailed=false;
        var engine=new MediaEngine(ffmpeg,ffprobe){ResolveAdapter=adapter,VulkanExecutor=async (args,token)=>{
            var pos=Array.IndexOf(args,"-hwaccel");
            hardwareArgs=pos>=0&&args[pos+1]=="vulkan"&&args.Any(x=>x.Contains("hwdownload"))&&args[^1].EndsWith(".vulkan.mp4");
            // Fail at argument parsing, never select a real GPU in an offline test.
            args[pos+1]="xuji_unavailable_device";
            try{await MediaEngine.Run(ffmpeg,args,token);}catch(IOException){hardwareFailed=true;throw;}
        }};
        var normal=await engine.Render(sample,ending,Out("默认"),settings:new(){Route=RenderRoute.Standard});
        Test(adapter.Calls==0&&!hardwareArgs&&normal.Recipe.Contains("流拷贝"),"标准兼容源保留快速拼接，不咨询外部适配器");
        var odd=await engine.Render(unusual,ending,Out("非标"),settings:selected);
        Test(odd.RouteDetail.Contains("非标高度 182")&&adapter.Calls==0&&!hardwareArgs,"非标高度跳过可选适配器及快速拼接");
        Test(odd.Media is {Height:182,Width:320,VideoCodec:"h264",AudioCodec:"aac",PixelFormat:"yuv420p"}&&
            Math.Abs(odd.Media.Duration-2)<0.25,"实测非标画幅音轨和 8 位 4:2:0");
        var recovered=await engine.Render(sample,ending,Out("适配故障"),settings:selected);
        Test(requestOk&&adapter.Calls==1,"仅按需调用一次，传递冻结参数及双指纹和独立临时目标");
        Test(recovered.Route==RenderRoute.Resolve&&recovered.RouteDetail.Contains("失败")&&recovered.Recipe=="标准化软编"&&recovered.Factor==26,
            "适配器异常改软解，保留手调质量");
        var bad=new FaultAdapter((request,_)=>{
            File.Copy(sample,request.Destination);
            return Task.CompletedTask;
        });
        var retried=await new MediaEngine(ffmpeg,ffprobe){ResolveAdapter=bad}.Render(sample,ending,Out("错误时长"),settings:selected);
        Test(retried.RouteDetail.Contains("失败")&&retried.Media.Duration>1.8&&MediaEngine.Hash(retried.Output)!=original[sample],
            "适配器漏拼尾段不发布短文件，改走完整软编");
        var success=await engine.Render(sample,ending,Out("硬解故障"),settings:hardware);
        Test(hardwareArgs&&hardwareFailed,"优先 Vulkan 解码，使用无效硬件名称注入真实 FFmpeg 失败");
        Test(success.Route==RenderRoute.Vulkan&&success.RouteDetail.Contains("回退")&&success.Factor==26&&
            success.Media is {VideoCodec:"h264",PixelFormat:"yuv420p",AudioCodec:"aac"},"硬解故障回退 H.264/AAC 与选定 CRF");
        var abort=new FaultAdapter((_,_)=>throw new OperationCanceledException());
        Test(await Cancelled(()=>new MediaEngine(ffmpeg,ffprobe){ResolveAdapter=abort}.Render(sample,ending,Out("取消"),settings:selected))
            &&!File.Exists(Out("取消")),"适配器取消不触发二次处理");
        Test(await Refused(()=>engine.Render(sample,ending,Out("非法"),settings:selected with{Route=(RenderRoute)99}))&&
            !File.Exists(Out("非法")),"非法处理方式不发布");
        Test(await Cancelled(()=>engine.Render(sample,ending,Out("终止"),allowPublish:()=>false,settings:selected))
            &&!File.Exists(Out("终止")),"回退后停机阻断正式文件发布");
        var database=Path.Combine(root,"settings.db");
        using(MediaWorkScope.Enter(database)){
            var stop=new FaultAdapter((_,_)=>{
                MediaWorkScope.Interrupt(database);
                throw new IOException("停机");
            });
            Test(await Cancelled(()=>new MediaEngine(ffmpeg,ffprobe){ResolveAdapter=stop}.Render(sample,ending,Out("切代"),settings:selected))
                &&!File.Exists(Out("切代")),"停机代次中断适配器后不启动回退进程");
            Test(await Cancelled(()=>MediaEngine.Run(ffmpeg,["-version"])),"退役作用域不能再打开媒体工具");
        }
        long id;
        using(var store=new Store(database)){
            store.SetRenderPreferences(selected);
            var show=store.EnsureMediaFixture();
            id=store.EnqueueRender(show,sample,ending,Out("持久任务"),ffmpeg,ffprobe);
            store.SetRenderPreferences(hardware);
            store.CancelRenderJob(id);store.RetryRenderJob(id);
            Test(store.PreferencesForRender(id)==selected,"排队和取消重试保留首选方式");
        }
        using var db=new Store(database);
        Test(db.GetRenderPreferences()==hardware&&db.PreferencesForRender(id)==selected,"个人偏好与旧任务重开仍隔离");
        var stale=db.Control().Generation;
        db.StartDrill();
        Test(!await RenderQueueRunner.RunOne(database,default,stale)&&db.RenderJobs().Single().State=="queued",
            "迟到领取被新代次拒绝");
        Test(await RenderQueueRunner.RunOne(database,default,db.Control().Generation),"当前代次实际执行持久任务");
        var job=db.RenderJobs().Single();
        var proof=JsonSerializer.Deserialize<RenderEvidence>(job.Evidence)!;
        Test(job.State=="completed"&&proof.RouteDetail.Contains("未连接")&&proof.Recipe=="标准化软编"&&proof.Route==RenderRoute.Resolve,
            "离线 Worker 不冒充 Resolve，持久化缺失回退路径");
        Test(await Refused(()=>db.VerifyRenderReuse(job)),"不同首选处理方式不得复用旧任务");
        db.Stop();db.SetRenderPreferences(selected);
        await db.VerifyRenderReuse(job);
        Test(MediaEngine.Hash(job.Output)==proof.OutputHash&&original.All(x=>MediaEngine.Hash(x.Key)==x.Value),"同配方复验成片内容及源文件原样保留");
    }
}
