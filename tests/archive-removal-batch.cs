#:project ../src/Xuji.Core/Xuji.Core.csproj
#:property PublishAot=false
using Xuji.Core;
var now=DateTimeOffset.UtcNow;
var a=new DirectoryVideo(1,"BV1234567890","同名",-2,"退回");
var b=new DirectoryVideo(2,"BV1234567891","同名",-4,"锁定");
var data=new CreatorDirectory(now,[a,b],[],1);
var targets=NativeArchive.Directory(data).Videos.Select(r=>new ArchiveRemoval(42,r)).ToArray();
if(!ArchiveRemoval.MatchesBatch(targets,42,data)||
    ArchiveRemoval.MatchesBatch(targets,43,data)||
    ArchiveRemoval.MatchesBatch([],42,data)||
    ArchiveRemoval.MatchesBatch([targets[0],targets[0]],42,data)||
    ArchiveRemoval.MatchesBatch(targets,42,data with {Pages=2})||
    ArchiveRemoval.MatchesBatch(targets,42,data with {Videos=[a,b with {State=0}]})||
    ArchiveRemoval.MatchesBatch(targets,42,data with {Videos=[a,b with {Bvid=a.Bvid}]})||
    ArchiveRemoval.MatchesBatch(targets,42,data with {Videos=[b]}))
    throw new Exception("批量核对失败");
var partial=data with {Videos=[b]};
if(!targets[0].Review(42,partial,now).Contains("均未找到")||!targets[1].Review(42,partial,now).Contains("仍有"))
    throw new Exception("混合回查失败");
Console.WriteLine("PASS batch selection and mixed review");
