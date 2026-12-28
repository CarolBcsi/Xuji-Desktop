using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Xuji.Mosaic;

[assembly:System.Runtime.CompilerServices.InternalsVisibleTo("Xuji.MosaicCheck")]
Console.OutputEncoding=new UTF8Encoding(false);
CultureInfo.CurrentCulture=CultureInfo.InvariantCulture;
try{
    if(args is not [var encoder,var source,var target,var width,var height,var rate,var length,..var extra])
        throw new InvalidDataException("缺少本地视频参数。");
    var options=MosaicOptions.Parse(extra);
    var model=Path.Combine(AppContext.BaseDirectory,"model.onnx");
    using var pin=File.OpenRead(model);
    if(Convert.ToHexString(SHA256.HashData(pin))!="2C2524824D7D320C5619A0A73702A2E2186F619067C823D211E94F7CFE489CBA")
        throw new InvalidDataException("模型文件校验失败，请修复安装。");
    using var secondaryPin=options.Secondary==null?null:File.OpenRead(options.Secondary);
    if(secondaryPin!=null&&Convert.ToHexString(SHA256.HashData(secondaryPin))!=
        "04FE3D77980780C1F8297DC6D7F942FD5B3ABE6942A188F742A85241E4F634EB")
        throw new InvalidDataException("辅助检测模型校验失败，请修复安装。");
    var pool=new ModelPool(MosaicGpu.FreeMiB,Console.WriteLine,Thread.Sleep);
    pool.Prepare(null,224);
    using var detector=new OnDemand<AnimeDetector>(pool,320,()=>new AnimeDetector(model,true));
    using var secondary=options.Secondary==null?null:new OnDemand<AnimeDetector>(pool,512,()=>new AnimeDetector(options.Secondary,true,true));
    using var review=secondary!=null&&options.Precision?new CrossDetector(AppContext.BaseDirectory,true,pool):null;
    using var high=options.Detail==null?null:new OnDemand<HighResolutionDetector>(pool,960,()=>new HighResolutionDetector(options.Detail,true));
    bool wide=int.Parse(width)*9L==int.Parse(height)*16L;
    using var independent=options.Independent!=null&&wide?new OnDemand<IndependentDetector>(pool,352,()=>new IndependentDetector(options.Independent,true)):null;
    Console.WriteLine("逐帧检查 · DirectML"+(options.Enhanced?" · 分块放大":"")+
        (secondary==null?"":" · 辅助模型")+(options.Sticker==null?"":" · 贴纸遮挡"));
    var work=new MosaicVideo(encoder,source,target,int.Parse(width),int.Parse(height),rate,double.Parse(length));
    // Diagnostics contain geometry and scores only. No frames, titles or
    // account identifiers. Never read these back as an approval signal.
    List<MosaicVideo.Hit> clues=[];
    void Audit(int w,int h,List<MosaicVideo.Hit> raw,List<MosaicVideo.Hit> masks){
        if(Path.GetFileName(target)!="处理中.mp4")return;
        using var file=new FileStream(Path.Combine(Path.GetDirectoryName(target)!,"区域记录.csv"),FileMode.CreateNew,FileAccess.Write,FileShare.None);
        using var output=new StreamWriter(file,new UTF8Encoding(false));
        output.WriteLine("stage,frame,scene,model,score,x,y,right,bottom,width,height");
        void Rows(int stage,List<MosaicVideo.Hit> rows){
            foreach(var r in rows){
                var b=r.Area;
                output.WriteLine($"{stage},{r.Frame},{r.Scene},{(int)r.Source},{r.Score:F5},{b.X},{b.Y},{b.Right},{b.Bottom},{w},{h}");
            }
        }
        Rows(0,raw);
        Rows(1,masks);
        Rows(2,clues);
    }
    var report=work.ProcessVideo(frame=>detector.Value.Detect(frame,640,640),Console.WriteLine,
        options.Sticker,options.Enhanced,secondary==null?null:frame=>secondary.Value.Detect(frame,640,640),
        precision:options.Precision,reuseIdentical:true,audit:Audit,trace:options.Trace,
        opinion:review==null?null:review.DetectCandidate,face:review==null?null:review.DetectFace,
        highResolution:high==null?null:rgb=>high.Value.Detect(rgb),recordClues:rows=>clues=rows,savedDigest:options.SavedDigest,
        independent:independent==null?null:rgb=>independent.Value.DetectLabelled(rgb),
        preciseDetail:high==null?null:rgb=>high.Value.DetectLabelled(rgb),
        fullReview:options.FullReview,afterIndependent:()=>independent?.Dispose(),
        afterScan:()=>{detector.Dispose();secondary?.Dispose();review?.ReleaseCandidate();},
        beforeEncode:()=>{review?.Dispose();high?.Dispose();independent?.Dispose();pool.Prepare(null,384);});
    var version=typeof(MosaicVideo).Assembly.GetName().Version?.ToString(3);
    report=report with{DetectorNote=$"{version} · 仅显卡推理 · {report.DetectorNote}"+
        (options.Independent!=null&&!wide?" · 非 16:9，未独立抽查":"")};
    Console.WriteLine("RESULT "+JsonSerializer.Serialize(report));
    return 0;
}catch(MosaicGpuException ex){
    Console.Error.WriteLine(ex.Message);
    return 78;
}catch(Exception ex)when(ex is Microsoft.ML.OnnxRuntime.OnnxRuntimeException or System.Runtime.InteropServices.COMException
    or DllNotFoundException or EntryPointNotFoundException){
    Console.Error.WriteLine("显卡推理或监测组件发生异常，已停止本次打码，未回退 CPU。");
    return 78;
}catch(Exception ex){
    Console.Error.WriteLine(ex is InvalidDataException ? ex.Message : "本地处理失败，请检查模型、磁盘、显卡驱动和 FFmpeg。"+ex.GetType().Name);
    return 1;
}
