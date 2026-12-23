using Xuji.Core;
using Microsoft.Data.Sqlite;

if(args is not [var version,var worker,var ffmpeg]||Store.InstalledVersion!=version)throw new InvalidDataException("MSI 标记不符");
var root=Directory.CreateTempSubdirectory("xuji-package-watch-").FullName;
void Check(bool ok,string name){
    if(!ok)throw new InvalidDataException(name);
    Console.WriteLine($"PASS {name}");
}
Console.WriteLine($"MSI {version} · extracted binaries, isolated SQLite pair; no external requests or registration");
#if SWEEP38
var examples38=Path.GetFullPath($"artifacts/setup-{version}/联搜演练");
await SweepManifestTests.Run(root,Check);
await SweepRouteTests.Run(root,examples38,Check);
await SweepGuardTests.Run(root,examples38,Check);
await SweepIdentityTests.Run(root,examples38,Check);
await SweepWorkerTests.Run(root,examples38,worker,Check);
await SweepMediaTests.Run(root,examples38,worker,ffmpeg,Check);
#endif
#if DESK39
DeskJournalTests.Run(root,Check);
await DeskMediaTests.Run(root,Check);
DeskGuardsTests.Run(root,examples38,Check);
DeskExportTests.Run(root,Check);
DeskArchiveTests.Run(root,Check);
DeskWaitTests.Run(root,Check);
await DeskMediaWorkflow.Run(root,examples38,worker,ffmpeg,Check);
#endif
#if WEEK40
var examples40=Path.GetFullPath($"artifacts/setup-{version}/整周演练");
WeekMatchesTests.Run(root,Check);
WeekBoardTests.Run(root,Check);
WeekRouteTests.Run(root,examples40,Check);
WeekFaultTests.Run(root,examples40,Check);
WeekGuardTests.Run(root,examples40,Check);
WeekCalendarTests.Run(root,examples40,Check);
await WeekWorkerTests.Run(root,examples40,worker,Check);
#if HEALTH41
HealthFlowTests.Run(root,examples40,Check);
HealthGuardTests.Run(root,examples40,Check);
HealthExportTests.Run(root,examples40,Check);
HealthRestoreTests.Run(root,examples40,Check);
HealthLegacyTests.Run(root,examples40,Check);
await HealthWorkerTests.Run(root,examples40,worker,Check);
#if RECEIVE42
ReceiveFlowTests.Run(root,examples40,ffmpeg,Check);
ReceiveGuardTests.Run(root,examples40,ffmpeg,Check);
ReceiveFaultTests.Run(root,examples40,ffmpeg,Check);
ReceiveExportTests.Run(root,examples40,ffmpeg,Check);
ReceiveRestoreTests.Run(root,examples40,ffmpeg,Check);
await ReceiveHandoffTests.Run(root,examples40,ffmpeg,Check);
await ReceiveDuplicateTests.Run(root,examples40,ffmpeg,Check);
await ReceiveWorkerTests.Run(root,examples40,worker,ffmpeg,Check);
#if EDITION47
EditionTagTests.Run(Check);
EditionFlowTests.Run(root,examples40,ffmpeg,Check);
EditionGuardTests.Run(root,examples40,ffmpeg,Check);
EditionFaultTests.Run(root,examples40,ffmpeg,Check);
EditionRestoreTests.Run(root,examples40,ffmpeg,Check);
EditionSweepTests.Run(root,examples40,ffmpeg,Check);
EditionMirrorTests.Run(root,examples40,ffmpeg,Check);
EditionWeekTests.Run(root,examples40,ffmpeg,Check);
await EditionWorkerTests.Run(root,examples40,worker,ffmpeg,Check);
#endif
#if PROOF46
using(var proof46=await ProofSandbox.Create(root,examples40,worker,ffmpeg)){
await ProofFlowTests.Run(proof46,Check);
await ProofGuardTests.Run(proof46,Check);
await ProofExportTests.Run(proof46,Check);
await ProofPlatformTests.Run(proof46,Check);
await ProofPathTests.Run(proof46,Check);
await ProofBlockTests.Run(proof46,Check);
await ProofReceiptTests.Run(proof46,Check);
await ProofMediaTests.Run(proof46,Check);
}
#endif
#if SUB45
SubParseTests.Run(root,examples40,ffmpeg,Check);
SubGuardTests.Run(root,examples40,ffmpeg,Check);
SubFaultTests.Run(root,examples40,ffmpeg,Check);
SubFlowTests.Run(root,examples40,ffmpeg,Check);
SubFullTests.Run(root,examples40,ffmpeg,Check);
SubMirrorTests.Run(root,examples40,ffmpeg,Check);
SubRestoreTests.Run(root,examples40,ffmpeg,Check);
SubSweepTests.Run(root,examples40,ffmpeg,Check);
await SubWorkerTests.Run(root,examples40,worker,ffmpeg,Check);
#endif
#if ROUTE44
RouteExportTests.Run(root,examples40,ffmpeg,Check);
RouteOrderGuardTests.Run(root,examples40,ffmpeg,Check);
RouteFaultTests.Run(root,examples40,ffmpeg,Check);
RouteSweepTests.Run(root,examples40,ffmpeg,Check);
RouteRestoreTests.Run(root,examples40,ffmpeg,Check);
RouteMirrorTests.Run(root,examples40,ffmpeg,Check);
RouteHealthTests.Run(root,examples40,ffmpeg,Check);
await RouteWorkerTests.Run(root,examples40,worker,ffmpeg,Check);
#endif
#if LAB43
WeekLabAssetsTests.Run(root,Check);
WeekLabReportTests.Run(root,Check);
await WeekLabExitTests.Run(worker,Check);
await WeekLabCancelTests.Run(worker,ffmpeg,Check);
await WeekLabGuardTests.Run(root,worker,ffmpeg,Check);
await WeekLabFlowTests.Run(worker,ffmpeg,Check);
await WeekLabRestoreTests.Run(root,worker,ffmpeg,Check);
#endif
#endif
#endif
#endif
await ShelfScheduleTests.Run(root,Check);
await ShelfPauseTests.Run(root,Check);
await RouteGuardTests.Run(root,ffmpeg,Check);
await WatchWorkerTests.Run(root,worker,ffmpeg,Check);
#if MIRROR
await NativeShelfTests.Run(root,Check);
await MirrorQueueTests.Run(root,ffmpeg,Check);
await MirrorCrashTests.Run(root,ffmpeg,Check);
await MirrorWorkerTests.Run(root,worker,ffmpeg,Check);
var mirrorPath=Directory.GetFiles(root,"offline.db",SearchOption.AllDirectories)
    .Single(p=>Path.GetFileName(Path.GetDirectoryName(p))=="queue"&&Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(p)))!.StartsWith("mirror-"));
var mirrorSnapshot=OfflineBackup.Create(mirrorPath,Path.Combine(root,"mirror-before"));
var mirrorCopy=OfflineBackup.Restore(mirrorSnapshot.Directory,Path.Combine(root,"mirror-restore"));
var mirrorCompare=await BackupCompare.Compare(mirrorSnapshot.Directory,mirrorCopy.Directory,true);
Check(mirrorCompare.Matched&&mirrorCopy.Files.Length==2&&new[]{"mirror_queue","feed_receipt","shelf_receipt","local_intake","arrival_guard"}
    .All(t=>mirrorCopy.Files.Single(f=>f.Name=="offline.db").Tables.GetValueOrDefault(t)==1),
    "镜像包 · 双库还原、唯一交接及附件凭据表逐项核对");
var recoveredMirror=Directory.CreateDirectory(Path.Combine(root,"mirror-reopen")).FullName;
foreach(var file in mirrorCopy.Files)File.Copy(Path.Combine(mirrorCopy.Directory,file.Name),Path.Combine(recoveredMirror,file.Name));
using(var db=new Store(Path.Combine(recoveredMirror,"offline.db"))){
    var m=db.MirrorJobs().Single();
    var a=db.Intakes().Single();
    var s=db.Submissions().Single();
    var proof=await new DurableOfflinePlatform(Path.Combine(recoveredMirror,"offline.db.simulated-platform.db")).Find(s.Account,s.Attempt,CancellationToken.None);
    Check(m.State=="已交接"&&m.IntakeId==a.Id&&m.Offer.Digest==a.Digest&&m.Offer.TailDigest==a.TailHash&&
          proof.Length==1&&proof[0].Aid==s.Aid&&db.Control().Intent=="stopped"&&!await db.ProcessMirror(CancellationToken.None,db.Control().Generation),
          "镜像包 · 还原后停止，原附件指纹与模拟平台回执关联不丢且不重放");
}
#endif
#if !PRE_BATCH36
await BatchManifestTests.Run(root,Check);
await BatchAuthorTests.Run(root,Check);
await BatchAuditTests.Run(root,Check);
await BatchGuardTests.Run(root,ffmpeg,Check);
await FullBatchTests.Run(root,ffmpeg,Check);
await BatchWorkerTests.Run(root,worker,ffmpeg,Check);
var dual=Directory.GetDirectories(root,"batch-worker-*").Single();
var sourceDb=Path.Combine(dual,"queue","offline.db");
var backup36=OfflineBackup.Create(sourceDb,Path.Combine(root,"before36"));
var restore36=OfflineBackup.Restore(backup36.Directory,Path.Combine(root,"restore36"));
var verified36=await BackupCompare.Compare(backup36.Directory,restore36.Directory,true);
var table36=restore36.Files.Single(f=>f.Name=="offline.db").Tables;
Check(verified36.Matched&&restore36.Files.Length==2&&table36["mirror_batch"]==1&&
   new[]{"mirror_member","mirror_queue","local_intake","shelf_receipt","feed_receipt"}.All(x=>table36[x]==2),
   "批次还原 · 双库一致，一批两集唯一交接和附件凭据全部保留");
#if DRILL37
var p37=RestoreDrill.Inspect(backup36.Directory);
var branch37=await RestoreDrill.Run(p37,Directory.CreateDirectory(Path.Combine(root,"release37")).FullName);
Check(await RestoreDrill.Verify(branch37.Directory)==branch37&&
    p37.Inventory.Any(x=>x.Kind=="离线镜像"&&x.State=="已交接"&&x.Count==2)&&
    p37.Receipts.Any(x=>x.Code=="双库一致"&&x.Count==2)&&
    branch37.TrialGeneration==p37.Generation+1,"恢复演练 · 两集多源与两份模拟受理均可回查，同版打开不升级");
await RestoreInventoryTests.Run(root,Check);
await RestoreReceiptsTests.Run(root,Check);
await DrillTests.Run(root,Check);
await DrillDamageTests.Run(root,Check);
await DrillExportTests.Run(root,Check);
await DrillUpgradeTests.Run(root,Check);
await DrillMirrorTests.Run(root,ffmpeg,Check);
await WorkerFaultTests.Run(root,worker,ffmpeg,Check);
#endif
var branch36=Directory.CreateDirectory(Path.Combine(root,"branch36")).FullName;
foreach(var file in restore36.Files)File.Copy(Path.Combine(restore36.Directory,file.Name),Path.Combine(branch36,file.Name));
using(var db=new Store(Path.Combine(branch36,"offline.db"))){
    var batch=db.BatchHistoryRows().Single();
    Check(db.Control().Intent=="stopped"&&db.CancelBatch(batch.Id)==0&&batch.Jobs.Length==2&&
        batch.Jobs.All(x=>x.State=="已交接"&&db.Intakes().Single(i=>i.Id==x.IntakeId).Digest==x.Offer.Digest)&&
        !await db.ProcessMirror(CancellationToken.None,db.Control().Generation),
        "批次还原 · 隔离库重开保持停止，两集输入可追溯，交接不重放");
    var export=Path.Combine(branch36,"核对.csv");
    BatchAudit.SaveNew(export,batch);
    var text=File.ReadAllLines(export);
    Check(text.Length==3&&batch.Jobs.All(x=>text.Any(s=>s.Contains(x.Offer.Digest)))&&
        text.All(x=>!x.Contains(dual)&&!x.Contains("://")),"批次还原 · 还原副本可导出两集指纹，不写入路径和地址");
}
#endif
var folder=Directory.GetDirectories(root,"watch-*").Single();
var path=Path.Combine(folder,"queue","offline.db");
var backup=OfflineBackup.Create(path,Path.Combine(root,"before"));
var restored=OfflineBackup.Restore(backup.Directory,Path.Combine(root,"after"));
var report=await BackupCompare.Compare(backup.Directory,restored.Directory,true);
Check(backup.Files.Length==2&&report.Matched&&new[]{"shelf_schedule","shelf_receipt","shelf_map","arrival_guard","local_inbox","local_intake"}
    .All(t=>backup.Files.Single(f=>f.Name=="offline.db").Tables.GetValueOrDefault(t)==1&&
        restored.Files.Single(f=>f.Name=="offline.db").Tables.GetValueOrDefault(t)==1),"多源包 · 备份还原后双库一致，保留映射、路线凭据及收件链");
string live=Path.Combine(Directory.CreateDirectory(Path.Combine(root,"reopen")).FullName,"offline.db");
foreach(var file in restored.Files)File.Copy(Path.Combine(restored.Directory,file.Name),Path.Combine(Path.GetDirectoryName(live)!,file.Name));
using(var db=new Store(live)){
    Check(!db.ActivateRelease(version)&&db.Control().Intent=="stopped"&&db.ShelfSchedules().Single().State=="已失效"&&
        db.SourceRoutes("Orbit41",1).Single() is {Original:13,Episode:3,Line:"简中"},"多源包 · 还原后同版本重开停止且不重放旧授权");
    bool refused=false;
    try{db.ActivateRelease("0.33.0");}catch(InvalidOperationException){refused=true;}
    var row=db.Submissions().Single();
    var remote=await new DurableOfflinePlatform(live+".simulated-platform.db").Find(row.Account,row.Attempt,CancellationToken.None);
    Check(refused&&remote.Length==1&&remote[0].Aid==row.Aid&&remote[0].Bvid==row.Bvid&&db.Control().Intent=="stopped",
        "多源包 · 版本标记拒绝降级，隔离还原保留模拟平台唯一回执");
}
using(var other=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=live,Pooling=false}.ToString())){
    other.Open();
    using var q=other.CreateCommand();
    q.CommandText="DROP TRIGGER shelf_tracking_revoked; CREATE TRIGGER shelf_tracking_revoked AFTER UPDATE OF tracking ON shows BEGIN SELECT 1; END";
    q.ExecuteNonQuery();
}
bool rejected=false;
try{OfflineBackup.Create(live,Path.Combine(root,"invalid"));}
catch(InvalidDataException ex){rejected=ex.Message.Contains("非标准触发器");}
Check(rejected,"多源包 · 同名非标准追踪触发器不得进入备份");
Console.WriteLine("NOT RUN: MSI registration or uninstall, online monitoring, transfer to a real platform.");
