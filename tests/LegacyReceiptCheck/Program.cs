using System.Text.Json;
using Microsoft.Data.Sqlite;
using Xuji.Core;

static void Check(bool condition,string name){
    if(!condition)throw new Exception(name);
}
if(args is ["--project",var source,var target]){
    using var input=File.OpenRead(source);
    using var copy=new MemoryStream();
    LegacyReceipts.Project(input,copy);
    copy.Position=0;
    using(var file=new FileStream(target,FileMode.CreateNew,FileAccess.Write,FileShare.None))copy.CopyTo(file);
    Console.WriteLine($"Projected {LegacyReceipts.Read(target).Length}");
    return;
}
if(args is ["--compare",var projection,var report,var database,var root,var output]){
    var old=LegacyReceipts.Read(projection);
    using var json=JsonDocument.Parse(File.ReadAllBytes(report));
    var directory=json.RootElement.GetProperty("Snapshot").Deserialize<CreatorDirectory>()!;
    var rows=new List<ShowRow>();
    System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(Store).TypeHandle);
    using(var connection=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=database,Mode=SqliteOpenMode.ReadOnly}.ToString())){
        connection.Open();using var q=connection.CreateCommand();
        q.CommandText="SELECT id,site,local,aliases,season FROM shows";
        using var r=q.ExecuteReader();
        while(r.Read())rows.Add(new(r.GetString(0),r.GetString(1),r.GetString(2),false,false,false,r.GetString(3),r.GetString(4)));
    }
    var inventory=LegacyLocalMedia.Scan(Path.GetFullPath(root));
    var compare=LegacyReceipts.Compare(directory,rows.ToArray(),old,inventory);
    var limited=compare.Where(x=>x.Status=="公开限流").ToArray();
    Console.WriteLine(inventory.Summary);
    Console.WriteLine($"Report {directory.Captured:u} · {directory.Videos.Length} records, {old.Length} receipts, exact {compare.Count(x=>x.Matched)}, verified {compare.Count(x=>x.Verified)}");
    Console.WriteLine($"Limited {limited.Length}, exact {limited.Count(x=>x.Matched)}, verified {limited.Count(x=>x.Verified)}, candidates {limited.Count(x=>x.Candidates.Length>0)}");
    foreach(var g in compare.GroupBy(x=>x.Check))Console.WriteLine($"{g.Key} {g.Count()}");
    foreach(var x in limited)Console.WriteLine($"{x.Title} {x.Check} {x.Render} {string.Join(" | ",x.Candidates)}");
    using var result=new FileStream(output,FileMode.CreateNew,FileAccess.Write,FileShare.None);
    LegacyReceipts.Export(result,directory.Captured,compare);
    return;
}
var title="第3话【星港 第二季】【简中字幕】";
var row=new LegacyReceipt(71,"BV1234567890",title,"星港 第二季",3,83,"a","");
var video=new DirectoryVideo(row.Aid,row.Bvid,title,0,"稿件流量受影响 · 稿件中发现问题。");
var group=new DirectorySeason(83,"星港 第二季 周二更新",0,1,[71],true);
var owner=new ShowRow("a","星港 第二季","星港 第二季",true,true,false,"{}","83");
var data=new CreatorDirectory(DateTimeOffset.UtcNow,[video],[group],1);
var rootDir=Directory.CreateTempSubdirectory("LegacyReceiptCheck-").FullName;
var temp=Directory.CreateDirectory(Path.Combine(rootDir,"素材",".待移出_已上传B站","星港")).FullName;
foreach(var stem in new[]{"《星港 第二季》第三话","《星港 第三季》第三话","《星港 第二季》第三话.part","《星港 第二季》第2话"})
    using(var fs=File.Create(Path.Combine(temp,stem+".mp4")))fs.SetLength(1048577);
var local=LegacyLocalMedia.Scan(rootDir);
LegacyReceiptRow Match(CreatorDirectory d,LegacyReceipt r)=>LegacyReceipts.Compare(d,[owner],[r],local).Single(v=>v.Aid==r.Aid&&v.Check!="无旧回执");
var hit=Match(data,row);
Check(hit.Verified&&hit.Status=="公开限流"&&hit.Candidates.Length==1&&hit.Matches("公开限流","BV123"),"exact");
Check(!Match(data,row with{Episode=2}).Verified,"episode");
Check(!Match(data,row with{Site="b"}).Verified,"site");
Check(!Match(data,row with{Title="renamed"}).Matched,"title");
Check(!Match(data,row with{Bvid="BV1234567891"}).Matched,"bvid");
Check(!Match(data,row with{Aid=72}).Matched,"aid");
Check(!Match(data with{Seasons=[group with{Complete=false}]},row).Verified,"incomplete");
Check(!Match(data with{Seasons=[group with{State=-100}]},row).Verified,"recycled");
Check(!Match(data with{Seasons=[group with{Title="星港 第三季"}]},row).Verified,"season");
Check(Match(data with{Videos=[video with{State=-2}]},row).Status=="退回","state");
Check(LegacyReceipts.Compare(data,[owner],[],local).Single().Check=="无旧回执","missing");
Console.WriteLine("PASS receipt identity, season, membership, state, source and search");

