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
    Console.WriteLine("正在准备本机动漫检测模型…");
    using var detector=new AnimeDetector(model,true);
    using var secondary=options.Secondary==null?null:new AnimeDetector(options.Secondary,true,true);
    Console.WriteLine("逐帧检查 · "+detector.Device+(options.Enhanced?" · 分块放大":"")+
        (secondary==null?"":" · 辅助模型 "+secondary.Device)+(options.Sticker==null?"":" · 贴纸遮挡"));
    var work=new MosaicVideo(encoder,source,target,int.Parse(width),int.Parse(height),rate,double.Parse(length));
    var report=work.ProcessVideo(frame=>detector.Detect(frame,640,640),Console.WriteLine,
        options.Sticker,options.Enhanced,secondary==null?null:frame=>secondary.Detect(frame,640,640));
    Console.WriteLine("RESULT "+JsonSerializer.Serialize(report));
    return 0;
}catch(Exception ex){
    Console.Error.WriteLine(ex is InvalidDataException ? ex.Message : "本地处理失败，请检查模型、磁盘、显卡驱动和 FFmpeg。"+ex.GetType().Name);
    return 1;
}
