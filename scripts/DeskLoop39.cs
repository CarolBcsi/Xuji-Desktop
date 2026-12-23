using System.Text.Json;
using Xuji.Core;

if(args is not [var version,var worker,var ffmpeg]||version!=Store.InstalledVersion)
    throw new InvalidOperationException("Unexpected test runtime");
var work=Directory.CreateTempSubdirectory("desk-proof-").FullName;
var fixture=Path.GetFullPath($"artifacts/setup-{version}/联搜演练");
void Check(bool ok,string message){
    if(!ok)throw new InvalidDataException(message);
    Console.WriteLine("PASS "+message);
}
Console.WriteLine($"Season proof MSI {version}; generated local files and local archive only");
await SweepMediaTests.Run(work,fixture,worker,ffmpeg,(ok,message)=>{
    if(!ok)throw new InvalidDataException(message);
});
var location=Directory.GetDirectories(work,"sweep-media-*").Single();
var path=Path.Combine(location,"queue","offline.db");
DeskReport Read(){
    using var db=new Store(path);
    return db.ReadDesk("Sweep38",1);
}
var before=Read();
Check(before.Intent=="stopped"&&before.Filter("成片记录").Select(x=>x.Episode).SequenceEqual([3,5])&&
    before.Metrics.Single(m=>m.Name=="本地库存") is {Count:5,Highest:5}&&
    before.Metrics.Single(m=>m.Name=="档案公开").Count==0,
    "同季联验 · 独立后台接收拼接后仅两集成片，库存五集，不推断已公开");
DeskReceipt39.Run(path,Check);
var captured=Read();
using(var db=new Store(path)){
    var stale=Path.Combine(work,"stale.json");
    bool declined=false;
    try{db.ExportDesk(before,stale);}catch(InvalidOperationException){declined=true;}
    Check(declined&&!File.Exists(stale),"同季联验 · 不得导出档案更新前的旧预览");
    var file=Path.Combine(work,"summary.json");
    db.ExportDesk(captured,file);
    using var summary=JsonDocument.Parse(File.ReadAllText(file));
    var rows=summary.RootElement.GetProperty("rows").EnumerateArray().ToArray();
    Check(rows.Length==5&&rows.Where(x=>x.GetProperty("simulatedReadback").GetBoolean())
        .Select(x=>x.GetProperty("episode").GetInt32()).SequenceEqual([3,5])&&
        rows.Count(x=>x.GetProperty("inCollection").GetBoolean())==captured.Metrics.Single(m=>m.Name=="已入集").Count&&
        rows.All(x=>!x.GetProperty("canReceive").GetBoolean()),
        "同季联验 · 脱敏导出和数据库按集核对，模拟回读、入集与授权分别统计");
}
await DeskRestore39.Run(path,Check);
await DeskDamage39.Run(path,Check);
var last=Read();
Check(last.Revision==captured.Revision&&last.Rows.SequenceEqual(captured.Rows)&&last.Metrics.SequenceEqual(captured.Metrics),
    "同季联验 · 双库恢复与受控反例后重开，源测试库报告逐集逐项一致");
using(var db=new Store(path)){
    foreach(var row in last.Filter("成片记录")){
        using var clip=await db.VerifyDeskClip(last.Show,last.Season,row.Episode,row.IntakeId,true);
        Check(clip.Sha256==db.Deliveries().Single(x=>x.RenderId==row.RenderId).Hash,
            $"同季联验 · 第 {row.Episode} 集重开后可核验，成片和模拟投递指纹一致");
    }
}
#if WEEK40
var weekly=Path.GetFullPath($"artifacts/setup-{version}/整周演练");
WeekRestore40.Run(work,weekly,Check);
await WeekDelivery40.Run(work,weekly,worker,ffmpeg,Path.Combine(location,"synthetic"),Check);
#endif
Console.WriteLine("NOT RUN: online downloads, account actions, registered installation and real archive acceptance.");
