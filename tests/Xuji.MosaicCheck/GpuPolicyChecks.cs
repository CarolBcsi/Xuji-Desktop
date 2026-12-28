using Xuji.Mosaic;

static class GpuPolicyChecks {
    // One named graph per process. Use synthetic data, never account material.
    internal static void Probe(string probe,string models){
        long before=MosaicGpu.FreeMiB();
        Console.WriteLine($"NVIDIA free {before} MiB");
        if(probe=="memory"){Console.WriteLine(MosaicGpu.ReadTemperature());return;}
        if(!MosaicGpu.Ready(before,probe=="detail"?960:512))throw new InvalidOperationException("Low VRAM");
        using IDisposable detector=probe switch{
            "primary"=>new AnimeDetector(Path.Combine(models,"model.onnx"),true),
            "secondary"=>new AnimeDetector(Path.Combine(models,"640m.onnx"),true,true),
            "candidate"=>new AnimeDetector(Path.Combine(models,"review_v010s.onnx"),true),
            "face"=>new AnimeDetector(Path.Combine(models,"face_v14s.onnx"),true,AnimeDetector.Head.Face),
            "detail"=>new HighResolutionDetector(Path.Combine(models,"nsfw-anime-xl-x1280.onnx"),true),
            "independent"=>new IndependentDetector(Path.Combine(models,"nevermore-v2-1024x576.onnx"),true),
            _=>throw new ArgumentException("Unknown model")
        };
        // The constructor runs one blank frame with a prebound output.
        Console.WriteLine($"PASS {probe} DirectML, free {MosaicGpu.FreeMiB()} MiB");
    }
    internal static void Run(){
        static void Verify(bool valid,string note){
            if(!valid)throw new Exception(note);
            Console.WriteLine("PASS "+note);
        }
        Verify(MosaicGpu.Select([(0x10de,1),(0x10de,2),(0x1414,3)],2)==1,"pick CUDA LUID even if virtual display copies NVIDIA vendor ID");
        Verify(MosaicGpu.Select([(0x1414,1)],1)<0&&MosaicGpu.Select([(0x10de,2),(0x10de,2)],2)<0,"refuse missing or ambiguous hardware");
        Verify(MosaicGpu.Ready(1548,960)&&MosaicGpu.Ready(600,320)&&!MosaicGpu.Ready(600,960),"capacity depends on the next graph");
        long free=700;
        int waits=0;
        bool evicted=false;
        var pool=new ModelPool(()=>free,_=>{},_=>{if(++waits>1)throw new Exception("stuck");free=1380;});
        pool.Prepare(()=>{evicted=true;free+=300;},320);
        pool.Prepare(()=>{},960);
        Verify(evicted&&waits==1,"unload cold model before waiting, then resume the same work");
        Verify(MosaicGpu.NoFallbackKey=="session.disable_cpu_ep_fallback"&&MosaicGpu.NoFallbackValue=="1",
            "unsupported inference nodes may not fall back to CPU");
        Verify(MosaicGpu.Encode.Contains("h264_nvenc")&&!MosaicGpu.Encode.Contains("libx264"),"preview encoder is NVENC");
        Verify(MosaicGpu.Decode.Contains("cuda"),"video input requests GPU decoding");
        bool refused=false;
        try{MosaicGpu.RequireGpu(false);}catch(InvalidDataException){refused=true;}
        Verify(refused,"no CPU detector construction");
        var readings=new Queue<GpuReading>([new(74,12),new(72,14),new(67,18),new(69,17)]);
        long now=0;
        var thermal=new MosaicThermalGuard(readings.Dequeue,ms=>now+=ms,()=>now,_=>{});
        int dispatches=0;
        thermal.Infer(true,()=>{dispatches++;now+=20;});
        Verify(dispatches==1&&now>=2000+20+80,"cool before dispatch, pace XL even on a cool GPU");
        Verify(MosaicThermalGuard.Gap(12,false,72)>MosaicThermalGuard.Gap(12,false,60),
            "decrease dispatch rate as GPU heats up");
        foreach(var sample in new GpuReading[]{new(80,8),new(69,3),new(-1,15),new(90,-4)}){
            var guard=new MosaicThermalGuard(()=>sample,ms=>now+=ms,()=>now,_=>{});
            try{guard.Infer(true,()=>dispatches++);throw new Exception("unsafe dispatch");}
            catch(MosaicGpuException){Verify(dispatches==1,$"do not start at {sample}");}
        }
        var neverCool=new MosaicThermalGuard(()=>new(76,11),ms=>now+=ms,()=>now,_=>{});
        try{neverCool.Check();throw new Exception("unbounded heat wait");}
        catch(MosaicGpuException){Verify(dispatches==1,"bounded cooling for persistent heat");}
        var spike=new Queue<GpuReading>([new(71,16),new(87,0)]);
        var xl=new MosaicThermalGuard(spike.Dequeue,ms=>now+=ms,()=>now,_=>{});
        int attempts=0;
        try{
            xl.Infer(true,()=>attempts++);
            xl.Infer(true,()=>attempts++);
            throw new Exception("unprotected XL spike");
        }catch(MosaicGpuException){Verify(attempts==1&&spike.Count==0,"check after each XL call and prevent the next dispatch on a spike");}
        var memory=new Queue<long>([1800,120,600]);
        int released=0;
        var adjusted=new ModelPool(memory.Dequeue,_=>{},ms=>throw new Exception("unnecessary wait"));
        adjusted.Prepare(()=>released++,320);
        adjusted.Prepare(()=>{},320);
        Verify(released==1&&memory.Count==0,"free a cold model and proceed immediately if the next one fits");
        OffsetChecks.Run(Verify);
        var defaultReview=MosaicOptions.Parse([]);
        Verify(!defaultReview.FullReview,"balanced review by default");
        Verify(MosaicThermalGuard.Gap(10,true,66,4)>MosaicThermalGuard.Gap(10,true,66,0)
            &&MosaicThermalGuard.Gap(10,true,68)>MosaicThermalGuard.Gap(10,true,62),
            "slow down before reaching temperature limits or during a fast rise");
    }
}
