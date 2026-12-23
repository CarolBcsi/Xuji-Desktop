using System.Diagnostics;
using System.Text.RegularExpressions;
using Xuji.Core;

// Exercise the guide carried alongside the extracted release.
if(args is not [var version,var worker,var ffmpeg]||Store.InstalledVersion!=version)throw new InvalidDataException("版本不符");
var temp=Directory.CreateTempSubdirectory("xuji-week-manual-").FullName;
var release=Path.GetFullPath($"artifacts/setup-{version}");
var guide=File.ReadAllText(Path.Combine(release,"整周收件.md"));
void Test(bool ok,string name){
    if(!ok)throw new InvalidDataException(name);
    Console.WriteLine("PASS 指南演练 · "+name);
}
string Folder(string name)=>Directory.CreateDirectory(Path.Combine(temp,name)).FullName;
string Sample(string name)=>Path.Combine(release,"批量镜像演练","合成样片",name+".mp4");
string catalog=Folder("catalog"),drop=Folder("drop"),tail=Path.Combine(Folder("tail"),"tail.mp4");
File.Copy(Sample("片尾"),tail);
using var demo=new WeekSandbox(temp,Path.Combine(release,"整周演练"));
var db=demo.Db;
Test(db.ApplyWeek(demo.Preview())==6&&db.Discoveries(DateTimeOffset.UtcNow).Count==0,
    "先联搜两番六路，不提前生成缺集");
var now=DateTimeOffset.UtcNow;
var blocks=Regex.Matches(guide,@"\x60{3}json\s+([^\x60]+)\x60{3}");
var files=new[]{"catalog.json","detail-WeekA40-1.json","detail-WeekB40-1.json"};
if(blocks.Count!=files.Length)throw new InvalidDataException("指南示例数量");
for(int i=0;i<files.Length;i++)File.WriteAllText(Path.Combine(catalog,files[i]),
    blocks[i].Groups[1].Value.Replace("本次合成快照时间",now.ToString("O")));
var loader=new LocalCatalog();
var captured=loader.Load(catalog,false,default);
var scan=db.RecordScan(captured,DateTimeOffset.UtcNow);
var rows=db.Discoveries(DateTimeOffset.UtcNow);
Test(loader.Reads==2&&scan is {Valid:2,Failed:0}&&rows.Count==2&&rows.All(r=>r.Status=="待核准"),
    "包内说明三段 JSON 由主线目录读取器读回，逐番待核准");
foreach(var r in rows){
    db.ConfirmDiscovery(r.Site,r.Id,r.Season,DateTimeOffset.UtcNow,r);
    db.SetPermission(r.Id,"download",true);
}
db.ConfigureEncoder(ffmpeg);
db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));
var start=new ProcessStartInfo(Path.GetFullPath(worker)){UseShellExecute=false,CreateNoWindow=true};
start.ArgumentList.Add("--db");start.ArgumentList.Add(demo.Database);
using var child=Process.Start(start)??throw new IOException();
try{
    await RuntimePaths.Send(demo.Database,"status");
    await RuntimePaths.Send(demo.Database,"run-queue");
    var sheet=demo.Board();
    var board=db.ReadWeekReceiving(sheet,sheet.Rows);
    var selected=board.Filter("可投递","第3集");
    Test(board.Rows.Length==9&&selected.Length==2&&selected.All(r=>!r.CanBind&&guide.Contains(r.FileName))&&
        selected.Single(r=>r.Show=="WeekA40").Provider.Contains("FSDM")&&selected.Single(r=>r.Show=="WeekB40").Provider=="xfdmnext",
        "仅准备模式两种来源和指南文件名一致，无模拟投稿授权");
    var list=Path.Combine(Folder("list"),"receipt.csv");
    Store.ExportWeekReceipt(list,selected);
    var names=File.ReadLines(list).Skip(1).Select(line=>line.Split(',')[0]).ToArray();
    var p=db.PreviewWeekEnrollment(board,selected,drop,tail);
    Test(names.SequenceEqual(p.Items.Select(i=>i.Row.FileName))&&p.Items.All(x=>!x.Present)&&db.EnrollWeek(p,[]).Length==2,
        "按导出的两行清单登记同号分集，待投递状态一致");
    using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(100));
    async Task Until(Func<bool> done){
        while(!done()){
            if(child.HasExited||db.Inbox().Any(x=>x.Status is "待核实" or "已关闭"))throw new InvalidOperationException("合成件未交接");
            await Task.Delay(250,timeout.Token);
        }
    }
    foreach(var row in selected.OrderBy(r=>r.Show)){
        var source=Sample(row.Show=="WeekA40"?"Batch36-S01E03-FSDM":"Batch36-S01E05-AniCh");
        var partial=Path.Combine(drop,"staging.part");
        File.Copy(source,partial);
        File.Move(partial,Path.Combine(drop,row.FileName));
        await Until(()=>db.Intakes().Any(i=>i.Show==row.Show));
        var job=db.Intakes().Single(i=>i.Show==row.Show);
        Test(job.Digest==MediaEngine.Hash(source)&&db.WeekIntakeHistory().Single().Pending==(row.Show=="WeekA40"?1:0),
            row.Show+" 仅复制包内合成片，完整更名后独立交接且余数正确");
    }
    await Until(()=>db.RenderJobs().Count(x=>x.State=="completed")==2);
    foreach(var job in db.Intakes()){
        using var verified=await db.VerifyDeskClip(job.Show,1,3,job.Id,true);
        Test(verified.Bytes>0&&job.TailHash==MediaEngine.Hash(tail),job.Show+" 拼接后按季工作台核对成片与测试尾段");
    }
    await RuntimePaths.Send(demo.Database,"shutdown");
    Test(child.WaitForExit(8000)&&child.ExitCode==0&&db.Control().Intent=="stopped"&&!db.Submissions().Any()&&
        !db.Deliveries().Any()&&!db.Transfers().Any()&&db.WeekIntakeHistory().Single().Handed==2,
        "后台正常停机，两份成片未传输、未受理、未上报");
}finally{
    if(!child.HasExited){
        try{await RuntimePaths.Send(demo.Database,"shutdown");}catch(IOException){}catch(OperationCanceledException){}
        if(!child.WaitForExit(6000))child.Kill();
    }
}
Console.WriteLine("NOT RUN: account login, online services, registry installation or manual Windows desktop validation.");
