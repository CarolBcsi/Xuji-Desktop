using Xuji.Core;

if(args is not [var version,var samples]||version!=Store.InstalledVersion)throw new InvalidDataException("安装包标记不匹配");
var home=Directory.CreateTempSubdirectory("xuji-six-").FullName;
string Dir(string leaf)=>Directory.CreateDirectory(Path.Combine(home,leaf)).FullName;
const string show="Sweep38";
var inputs=Dir("inputs");
var source=Path.Combine(Dir("queue"),"offline.db");
var manifest=Path.Combine(inputs,"six.json");
var files=Directory.GetFiles(ShelfFiles.Folder(samples)).ToDictionary(f=>f,MediaEngine.Hash);
foreach(var f in files.Keys)File.Copy(f,Path.Combine(inputs,Path.GetFileName(f)),false);
void Test(bool ok,string label){
    if(!ok)throw new InvalidDataException(label);
    Console.WriteLine("PASS 六源联搜 · "+label);
}
using var db=new Store(source);
db.ActivateRelease(version);
db.UpsertLibraryShow(show,"星港","星港",[],"");
db.SetPermission(show,"tracking",true);
db.SaveBangumiCalendar(BangumiCalendar.Parse(ShelfFiles.ReadSnapshot(inputs,"calendar.json")));
db.BindBangumi(show,380001);
SweepPreview Read()=>db.PreviewSweep(show,1,manifest);
var p=Read();
foreach(var row in p.Rows)Console.WriteLine($"{row.Provider} {row.Status} {row.Note} · 集数 {row.Episodes.Length}");
string[] names=["七色动漫","AGE动漫","girigiri愛動漫","xfdmnext","原站 FSDM","AniCh 备选"];
Test(p.CanApply&&p.Rows.Length==6&&p.Rows.All(r=>r.Write&&r.Work!=""&&r.DetailFile!=""&&r.SearchFile!="")&&
    p.Rows.Sum(x=>x.Added)==9&&p.Routes.Select(x=>x.Provider).SequenceEqual(names)&&
    p.Routes.Select(x=>x.Alternatives).SequenceEqual([1,1,1,0,0,0]),"四份内置格式、原站及备选同时联搜，九条映射六集，三集有备选");
Test(db.ApplySweep(p)==6&&!Read().CanApply&&db.SourceRoutes(show,1).Select(x=>x.Provider).SequenceEqual(names),
    "整批写入后候选、集号与默认顺序一致，无重复写入");
var first=p.Routes[0].Source;
db.EnableSource(first,false);
Test(Read().Routes[0].Provider=="xfdmnext"&&db.SourceRoutes(show,1).First().Line=="简中","停用首选只改变受影响集");
db.EnableSource(first,true);
foreach(var row in p.Rows){
    db.PinSource(show,1,row.Source);
    var only=Read();
    Test(only.Rows.Count(x=>x.Status=="非固定源")==5&&only.Routes.Select(x=>x.Episode).SequenceEqual(row.Episodes)&&
        db.SourceRoutes(show,1).All(r=>r.Source==row.Source),"指定 "+row.Provider+" 后无跨源回退");
}
db.PinSource(show,1,"");
db.StartDrill();
var ready=Read();
var ids=db.ArmSweep(ready,3,20,15);
Test(ids.Distinct().Count()==6&&db.ShelfSchedules().All(x=>x is {Weekday:3,Hour:20,Minute:15})&&!Read().CanArm,
    "按周三上海时刻一次登记六条独立观察，不授予接收和投稿权限");
var snap=OfflineBackup.Create(source,Dir("snap"));
db.Stop();
var check=RestoreDrill.Inspect(snap.Directory);
var restored=await RestoreDrill.Run(check,Dir("trial"));
Test(check.Inventory.Any(x=>x.Kind=="追番计划"&&x.State=="等待"&&x.Count==6)&&
    RestoreInventory.Read(restored.Trial).Any(x=>x.Kind=="追番计划"&&x.State=="已失效"&&x.Count==6)&&
    restored==await RestoreDrill.Verify(restored.Directory),"运行态备份经隔离试开，六份原代次计划全部失效");
var branch=Path.Combine(Dir("isolated"),"offline.db");
File.Copy(Path.Combine(restored.Trial,"offline.db"),branch,false);
using var isolated=new Store(branch);
Test(isolated.Control().Intent=="stopped"&&isolated.SweepHistory(show,1).SequenceEqual(db.SweepHistory(show,1))&&
    isolated.SourceRoutes(show,1).SequenceEqual(db.SourceRoutes(show,1))&&
    !isolated.PollShelf(DateTimeOffset.UtcNow,isolated.Control().Generation)&&isolated.Shows().Single() is {Download:false,Upload:false},
    "历史、指定线路和按集顺序在试开后逐项一致，停机分支不观察");
Test(files.All(kv=>MediaEngine.Hash(kv.Key)==kv.Value)&&!db.Jobs().Any()&&!db.Intakes().Any()&&!db.Submissions().Any(),
    "所有原始夹具及权限不变，不含真实站点、接收或投稿");
