using System.Text.Json;
using Xuji.Core;

if(args is not [var backup,var resources,var report])throw new ArgumentException("FlowAuditCheck <offline copy> <review resources> <private snapshot>");
static void Test(bool ok,string name){
    if(!ok)throw new Exception(name);
    Console.WriteLine("PASS "+name);
}
var folder=Directory.CreateTempSubdirectory("Xuji-FlowAudit-").FullName;
RuntimePaths.TestDirectory=folder;
// Never open the source as a write-capable Store. The caller passes a clean backup.
var original=Path.GetFullPath(backup);
if(File.Exists(original+"-wal")||File.Exists(original+"-journal"))throw new InvalidDataException("必须使用已完成的离线备份");
File.Copy(original,RuntimePaths.Database,false);
using var db=new Store(RuntimePaths.Database);
var state=db.Control();
var before=db.Shows();
Test(state.Intent=="stopped"&&before.Count==87,"基线 87 部、队列已停止");
var old=db.BoundSubjects();
var approved=NativeAutoSlot.Preview(db);
Console.WriteLine($"基线绑定 {old.Count} · 满足连续流程前置条件 {approved.Count} · 其中待建 {approved.Count(r=>r.Collection=="")}");
var pending=db.PendingBangumi(resources);
foreach(var row in pending)Console.WriteLine($"{row.Owner.Id} → {row.Subject?.Id} · {row.Basis} · {row.Numbers}");
var selected=pending.Where(p=>p.CanSelect).ToArray();
Test(selected.Length==9,"9 部核对候选均可查看");
Test(db.BoundSubjects().Count==old.Count,"仅预览时不改变绑定");
try{db.AcceptBangumi([selected.First(),selected.First()],resources);throw new Exception("duplicate accepted");}
catch(InvalidOperationException){}
Test(db.BoundSubjects().Count==old.Count,"重复项整批拒绝");
try{db.AcceptBangumi([selected.First(),selected.Last() with{Numbers="已变更"}],resources);throw new Exception("stale proposal accepted");}
catch(InvalidOperationException){}
Test(db.BoundSubjects().Count==old.Count,"过期项不允许部分写入");
db.StartDrill();
try{db.AcceptBangumi(selected,resources);throw new Exception("running import");}
catch(InvalidOperationException){}
Test(db.BoundSubjects().Count==old.Count,"运行中禁止关联");
db.Stop();
var stopped=db.Control();
Test(db.AcceptBangumi(selected,resources)==9,"停止时一次关联九部");
var linked=db.BoundSubjects();
Test(old.All(x=>linked[x.Key]==x.Value)&&linked.Count==old.Count+9,"旧关联及唯一性保留");
Test(db.Shows().SequenceEqual(before)&&db.Control()==stopped,"原开关、合集和停机状态未动");
Test(db.PendingBangumi(resources).All(p=>!p.CanSelect),"已经关联不再推荐");
try{db.AcceptBangumi(selected,resources);throw new Exception("applied twice");}
catch(InvalidOperationException){}
Test(db.BoundSubjects().Count==linked.Count,"重复点击不重复绑定");
var after=NativeAutoSlot.Preview(db);
Console.WriteLine($"副本绑定 {linked.Count} · 满足连续流程前置条件 {after.Count} · 其中待建 {after.Count(r=>r.Collection=="")}");
using var json=JsonDocument.Parse(File.ReadAllBytes(report));
var captured=json.RootElement.GetProperty("Snapshot").Deserialize<CreatorDirectory>()!;
var account=json.RootElement.GetProperty("Uid").GetInt64();
var rows=NativeArchive.Directory(captured).Videos;
int restricted=rows.Count(v=>v.Matches("公开限流",""));
var visible=rows.Count(v=>v.Matches("公开",""));
Console.WriteLine($"快照 {captured.Captured:O} · {rows.Length} 稿 · {captured.Seasons.Length} 合集 · 公开 {visible} · 限流 {restricted}");
Test(restricted==captured.Videos.Count(x=>x.State==0&&x.Reason.StartsWith("稿件流量受影响")),"按主状态识别真实限流文本");
Test(rows.Where(r=>r.Matches("公开限流","")).All(r=>r.Matches("公开","")),"限流仍属于公开，不计缺口");
var ticket=new object();
var stale=captured with{Captured=DateTimeOffset.UtcNow.AddMinutes(-45)};
db.IndexPublished(ticket,account,stale);
Test(!db.ReadVerifiedPublished("missing",1,1),"过期快照不能推断最近发布");
Store.ClearPublished(ticket);
Test(db.Control()==stopped&&db.Shows().SequenceEqual(before),"目录回放没有恢复队列或修改开关");
