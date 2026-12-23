using System.Diagnostics;
using Xuji.Core;
void Check(bool ok,string text){
    if(!ok)throw new InvalidDataException(text);
    Console.WriteLine("PASS "+text);
}
Check(Store.InstalledVersion==args[0],"MSI Core embedded version");
var temp=Directory.CreateTempSubdirectory("xuji-payload38-").FullName;
var database=Path.Combine(temp,"proof.db");
var encoder=Path.GetFullPath(args[2]);
var probe=Path.Combine(Path.GetDirectoryName(encoder)!,"ffprobe.exe");
var input=Directory.CreateDirectory(Path.Combine(temp,"input")).FullName;
var source=Path.Combine(input,"short.mp4");
await MediaEngine.Run(encoder,["-nostdin","-v","error","-n","-f","lavfi","-i","testsrc2=size=320x180:rate=24","-f","lavfi","-i","sine=frequency=440:sample_rate=48000","-t","1","-c:v","libx264","-pix_fmt","yuv420p","-c:a","aac",source]);
var tail=Path.Combine(input,"tail.mp4");
File.Copy(source,tail);
await StopBoundaryTests.Run(temp,Check);
await StopBoundaryTests.Media(temp,encoder,Check);
MigrationSemanticsTests.Run(temp,Check);
await MediaFallbackTests.Run(temp,encoder,probe,source,tail,Check);
await ChunkRecycleTests.Run(temp,encoder,probe,Check);
await IntakeTests.Run(["--intake-worker",args[1],encoder,probe],temp,Check);
await LargeTransfer.Run(temp,Check);
