using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Xuji.Mosaic;

[assembly:System.Runtime.CompilerServices.InternalsVisibleTo("Xuji.MosaicCheck")]
Console.OutputEncoding=new UTF8Encoding(false);
CultureInfo.CurrentCulture=CultureInfo.InvariantCulture;
try{
    if(args is not [var encoder,var source,var target,var width,var height,var rate,var length])
        throw new InvalidDataException("缺少本地视频参数。");
    var model=Path.Combine(AppContext.BaseDirectory,"model.onnx");
    using var pin=File.OpenRead(model);
    if(Convert.ToHexString(SHA256.HashData(pin))!="2C2524824D7D320C5619A0A73702A2E2186F619067C823D211E94F7CFE489CBA")
        throw new InvalidDataException("模型文件校验失败，请修复安装。");
    Console.WriteLine("正在准备本机动漫检测模型…");
    using var detector=new AnimeDetector(model,true);
    Console.WriteLine("逐帧检查 · "+detector.Device);
    var work=new MosaicVideo(encoder,source,target,int.Parse(width),int.Parse(height),rate,double.Parse(length));
    var report=work.ProcessVideo(frame=>detector.Detect(frame,640,640),Console.WriteLine);
    Console.WriteLine("RESULT "+JsonSerializer.Serialize(report));
    return 0;
}catch(Exception ex){
    Console.Error.WriteLine(ex is InvalidDataException ? ex.Message : "本地处理失败，请检查模型、磁盘、显卡驱动和 FFmpeg。"+ex.GetType().Name);
    return 1;
}
