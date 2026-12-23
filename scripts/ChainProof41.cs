using System.Diagnostics;
using Xuji.Core;
var passed=new HashSet<string>();
void Check(bool ok,string text){
    passed.Add(text);
    if(!ok)throw new InvalidDataException(text);
    Console.WriteLine("PASS "+text);
}
Check(Store.InstalledVersion==args[0],"MSI Core embedded version");
var temp=Directory.CreateTempSubdirectory("xuji-payload41-").FullName;

var encoder=Path.GetFullPath(args[2]);
var probe=Path.Combine(Path.GetDirectoryName(encoder)!,"ffprobe.exe");
var input=Directory.CreateDirectory(Path.Combine(temp,"input")).FullName;
var source=Path.Combine(input,"short.mp4");
await MediaEngine.Run(encoder,["-nostdin","-v","error","-n","-f","lavfi","-i","testsrc2=size=320x180:rate=24","-f","lavfi","-i","sine=frequency=440:sample_rate=48000","-t","1","-c:v","libx264","-pix_fmt","yuv420p","-c:a","aac",source]);
var tail=Path.Combine(input,"tail.mp4");
File.Copy(source,tail);
await ResolveBridgeTests.Run(temp,encoder,probe,source,tail,Check);
await MediaFallbackTests.Run(temp,encoder,probe,source,tail,Check);
Check(passed.Contains("04-25.02 按需桥 授权任务执行完整持久队列")
    &&passed.Contains("04-25 回退 实测非标画幅音轨和 8 位 4:2:0")
    &&passed.Contains("04-25 回退 适配器异常改软解，保留手调质量")
    &&passed.Contains("04-25 回退 回退后停机阻断正式文件发布")
    &&MediaEngine.Hash(source)==MediaEngine.Hash(tail),"04-25.02 MSI 接通单次授权与持久队列；非标和故障回落、双轨规格及不误发布均通过");
