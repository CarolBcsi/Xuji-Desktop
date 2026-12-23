using Xuji.Core;

static class MediaIntegrityTests {
    sealed class ReturnFile(string path):IResolveRenderAdapter {
        public Task RenderAsync(ResolveRenderRequest request,CancellationToken cancellation){
            cancellation.ThrowIfCancellationRequested();
            File.Copy(path,request.Destination,false);
            return Task.CompletedTask;
        }
    }

    public static async Task Run(string temp,string ffmpeg,string ffprobe,string source,string tail,Action<bool,string> check){
        void Test(bool ok,string name)=>check(ok,"04-25 验片 "+name);
        var engine=new MediaEngine(ffmpeg,ffprobe);
        var dir=Directory.CreateDirectory(Path.Combine(temp,"integrity-"+Guid.NewGuid().ToString("N"))).FullName;
        var raw=Directory.CreateDirectory(Path.Combine(dir,"素材")).FullName;
        string FileAt(string name)=>Path.Combine(dir,name+".mp4");
        var before=new[]{source,tail}.ToDictionary(x=>x,MediaEngine.Hash);
        var generated=await engine.Render(source,tail,FileAt("标准"),settings:new(false));
        Test(generated.Integrity.Contains("双轨全片解码"),"正式发布前有双轨解码证据");
        var selected=new RenderPreferences(false){Route=RenderRoute.Resolve};
        Task<RenderEvidence> Simulate(string input,string name)=>new MediaEngine(ffmpeg,ffprobe){
            ResolveAdapter=new ReturnFile(input)
        }.Render(source,tail,FileAt(name),settings:selected);
        var accepted=await Simulate(generated.Output,"可信样片");
        Test(accepted.OutputHash==generated.OutputHash&&accepted.Recipe=="Resolve 适配器出片"&&accepted.Integrity.Contains("抽样"),
            "注入返回已知样片，复验通过才接纳（未启动真实适配器）");

        async Task<string> Clip(string name,string pattern,int hz){
            var file=Path.Combine(raw,name+".mp4");
            await MediaEngine.Run(ffmpeg,["-nostdin","-v","error","-n","-f","lavfi","-i",pattern,
                "-f","lavfi","-i",$"sine=frequency={hz}:sample_rate=48000","-t","1","-c:v","libx264","-pix_fmt","yuv420p","-c:a","aac",file]);
            return file;
        }
        var red=await Clip("红","color=red:size=1920x1080:rate=24",440);
        var changedSound=await Clip("异音","testsrc2=size=1920x1080:rate=24",1320);
        var wrongEnd=await engine.Render(source,red,FileAt("异尾"),settings:new(false));
        var recovered=await Simulate(wrongEnd.Output,"尾段校正");
        Test(wrongEnd.Media.Duration==generated.Media.Duration&&recovered.RouteDetail.Contains("尾段画面")&&
            recovered.OutputHash!=wrongEnd.OutputHash&&recovered.Recipe=="标准化软编","同时间同规格错尾段被拒绝并回退软编");
        var wrongMain=await engine.Render(red,tail,FileAt("异正片"),settings:new(false));
        var hardware=await new MediaEngine(ffmpeg,ffprobe){VulkanExecutor=(args,token)=>{
            File.Copy(wrongMain.Output,args[^1]);return Task.CompletedTask;
        }}.Render(source,tail,FileAt("正片校正"),settings:new(false){Route=RenderRoute.Vulkan});
        Test(hardware.RouteDetail.Contains("正片画面")&&hardware.Recipe=="标准化软编","硬解返回同规格错误正片不发布");
        var sound=await engine.Render(source,changedSound,FileAt("错音"),settings:new(false));
        var corrected=await Simulate(sound.Output,"尾音校正");
        Test(corrected.RouteDetail.Contains("尾段音频")&&corrected.Recipe=="标准化软编","画面一致但尾段音频频率差异显著时回退");

        async Task<bool> Refused(string file,string reason){
            try{await engine.Inspect(source,tail,file);return false;}
            catch(MediaIntegrityException e){return e.Message.Contains(reason);}
        }
        async Task<string> Alter(string name,params string[] options){
            var path=FileAt(name);
            await MediaEngine.Run(ffmpeg,["-nostdin","-v","error","-n","-i",generated.Output,..options,path]);
            return path;
        }
        var silent=await Alter("无音轨","-an","-c:v","copy");
        Test(await Refused(silent,"缺少音轨"),"缺音轨拒绝");
        Test(await Refused(await Alter("短音轨","-af","atrim=duration=1.1","-c:v","copy","-c:a","aac"),"音轨时长"),
            "总长正确但音轨提前结束拒绝");
        Test(await Refused(await Alter("缩短","-t","1.62","-c:v","libx264","-c:a","aac"),"视频时长"),"缺少部分尾段拒绝");
        Test(await Refused(await Alter("改宽","-vf","scale=240:180","-c:v","libx264","-c:a","copy"),"画幅"),"同长错误画幅拒绝");
        Test(await Refused(await Alter("额外流","-map","0","-map","0:a:0","-c","copy"),"单路"),"多余音轨拒绝");
        var bytes=await File.ReadAllBytesAsync(generated.Output);
        var bad=FileAt("截断");
        await File.WriteAllBytesAsync(bad,bytes[..(bytes.Length*3/4)]);
        Test((await engine.Probe(bad)).Duration==generated.Media.Duration&&await Refused(bad,"解码"),"头部可读、报告时长正确但媒体截断，实际解码拒绝");
        Array.Clear(bytes,bytes.Length/2,bytes.Length/5);
        await File.WriteAllBytesAsync(bad,bytes);
        Test(await Refused(bad,"解码"),"等长损坏拒绝");
        bool held=false;
        await engine.Render(source,tail,Path.Combine(dir,"pin","锁定输出.mp4"),allowPublish:()=>{
            try{using var writer=File.OpenWrite(Directory.GetFiles(Path.Combine(dir,"pin"),".xuji-render-*.mp4").Single());}
            catch(IOException){held=true;}
            return true;
        },settings:new(false));
        Test(held,"解码后至发布前的候选文件保持不可写");
        var database=Path.Combine(dir,"验片.db");
        using var store=new Store(database);
        var show=store.EnsureMediaFixture();
        store.SetRenderPreferences(new(){Route=RenderRoute.Standard});
        store.EnqueueRender(show,source,red,FileAt("队列"),ffmpeg,ffprobe);
        store.StartDrill();
        await RenderQueueRunner.RunOne(database,default);
        var job=store.RenderJobs().Single();
        Test((await store.InspectRender(job,ffmpeg)).Contains("抽样"),"持久任务中的真实快速拼接成片可深度验片");
        var cancel=new CancellationToken(true);
        try{await store.InspectRender(job,ffmpeg,cancel);Test(false,"取消");}
        catch(OperationCanceledException){Test(true,"验片支持取消");}
        var noSound=Path.Combine(raw,"输入无音轨.mp4");File.Copy(silent,noSound);
        store.EnqueueRender(show,noSound,tail,FileAt("缺输入音轨"),ffmpeg,ffprobe);
        await RenderQueueRunner.RunOne(database,default);
        var rejected=store.RenderJobs().Last();
        Test(rejected.State=="needs_review"&&rejected.Error.Contains("缺少音轨")&&!File.Exists(rejected.Output),"输入无音轨待核实，持久化可见诊断");
        Test(before.All(x=>MediaEngine.Hash(x.Key)==x.Value),"输入样片字节未变");
    }
}


