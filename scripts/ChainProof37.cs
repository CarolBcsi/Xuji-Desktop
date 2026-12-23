using System.Diagnostics;
using Xuji.Core;
void Check(bool ok,string text){
    if(!ok)throw new InvalidDataException(text);
    Console.WriteLine("PASS "+text);
}
Check(Store.InstalledVersion==args[0],"MSI Core embedded version");
var temp=Directory.CreateTempSubdirectory("xuji-payload37-").FullName;
var database=Path.Combine(temp,"proof.db");
var encoder=Path.GetFullPath(args[2]);
var probe=Path.Combine(Path.GetDirectoryName(encoder)!,"ffprobe.exe");
var source=Path.Combine(temp,"short.mp4");
await MediaEngine.Run(encoder,["-nostdin","-v","error","-n","-f","lavfi","-i","testsrc2=size=320x180:rate=24","-f","lavfi","-i","sine=frequency=440:sample_rate=48000","-t","1","-c:v","libx264","-pix_fmt","yuv420p","-c:a","aac",source]);
SeasonQueueTests.Run(temp,Check);
CollectionWorkTests.Run(temp,Check);
await RetirementTests.Cleanup(temp,encoder,source,Check);
await OutputHoldTests.Run(temp,encoder,probe,Check);
using(var store=new Store(database)){
    store.ActivateRelease(args[0]);store.StartDrill();
}
var start=new ProcessStartInfo(args[1]){UseShellExecute=false,CreateNoWindow=true};
start.ArgumentList.Add("--db");start.ArgumentList.Add(database);
using var worker=Process.Start(start)!;
try{
    await RuntimePaths.Send(database,"status");
    await CollectionWorkTests.Worker(database,Check);
}finally{
    if(!worker.HasExited){
        try{await RuntimePaths.Send(database,"shutdown");}
        finally{if(!worker.WaitForExit(10000)){worker.Kill();throw new TimeoutException();}}
    }
}
using var final=new Store(database);
Check(final.Control().Intent=="stopped"&&final.SeasonRepairs().Single().State=="回读一致"&&
    final.PendingOrders().Single().Status=="回读一致","MSI reopens stopped with both confirmations");
