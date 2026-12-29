using Microsoft.Data.Sqlite;
using System.Text.Json;
using System.Security.Cryptography;
namespace Xuji.Core;
public sealed record ShowRow(string Id,string Site,string Local,bool Tracking,bool Download,bool Upload,string Aliases,string Season){
 [System.Text.Json.Serialization.JsonIgnore] public bool Full {get;init;}
 [System.Text.Json.Serialization.JsonIgnore] public string DisplayAliases=>Store.AliasLabel(Aliases);
}
public sealed record JobRow(long Id,string Content,string Stage,string State,long Generation);
public sealed record EventRow(long Id,string At,string Kind,string Detail);
public sealed record ImportConflict(string Id,string[] Fields,ShowRow Current,ShowRow Incoming) { public string FieldsText => string.Join(", ",Fields); }
public sealed record ImportReport(int Source,int Added,int Existing,string Hash) { public ImportConflict[] Conflicts {get;init;}=[]; public string[] DestinationOnly {get;init;}=[]; }
public sealed partial class Store : IDisposable {
 static Store(){SQLitePCL.raw.SetProvider(new SQLitePCL.SQLite3Provider_winsqlite3());}
 readonly SqliteConnection db;
 const string EventReadIndex="CREATE INDEX IF NOT EXISTS events_by_kind ON events(kind);";
 const string InitialSchema="CREATE TABLE IF NOT EXISTS control(id INTEGER PRIMARY KEY CHECK(id=1), intent TEXT NOT NULL, generation INTEGER NOT NULL); INSERT OR IGNORE INTO control VALUES(1,'stopped',0); CREATE TABLE IF NOT EXISTS shows(id TEXT PRIMARY KEY, site TEXT NOT NULL, local TEXT NOT NULL, tracking INTEGER NOT NULL, download INTEGER NOT NULL, upload INTEGER NOT NULL, aliases TEXT NOT NULL, season TEXT NOT NULL); CREATE TABLE IF NOT EXISTS jobs(id INTEGER PRIMARY KEY, content TEXT UNIQUE NOT NULL, stage TEXT NOT NULL, state TEXT NOT NULL, generation INTEGER NOT NULL); CREATE TABLE IF NOT EXISTS events(id INTEGER PRIMARY KEY, at TEXT NOT NULL, kind TEXT NOT NULL, detail TEXT NOT NULL); CREATE TABLE IF NOT EXISTS imports(hash TEXT PRIMARY KEY, count INTEGER NOT NULL); CREATE TABLE IF NOT EXISTS import_reports(id INTEGER PRIMARY KEY, payload TEXT NOT NULL);"+EventReadIndex;
 public Store(string path){db=OpenStore(path);}
 StoreCommand Cmd(string sql,params object[] values) {
  var c=db.CreateCommand();c.CommandText=sql;
  for(int i=0;i<values.Length;i++)c.Parameters.AddWithValue("$"+i,values[i]);
  return new StoreCommand(db,c);
 }
 void Exec(string sql,params object[] values){using var c=Cmd(sql,values);c.ExecuteNonQuery();}
 public void Dispose()=>db.Dispose();
 public (string Intent,long Generation) Control(){using var c=Cmd("SELECT intent,generation FROM control");using var r=c.ExecuteReader();r.Read();return(r.GetString(0),r.GetInt64(1));}
 void Event(string kind,string detail)=>Exec("INSERT INTO events(at,kind,detail) VALUES($0,$1,$2)",DateTimeOffset.UtcNow.ToString("O"),kind,detail);
 T Atomic<T>(Func<T> action){Exec("BEGIN IMMEDIATE");try{var v=action();Exec("COMMIT");return v;}catch{
  // SQLITE_FULL or a failed COMMIT may already have ended the transaction.
  if(SQLitePCL.raw.sqlite3_get_autocommit(db.Handle!)==0)Exec("ROLLBACK");
  throw;
 }}
 public void StartDrill()=>StartOffline(null,false);
 // Schema writes belong to an explicit writable startup, never an ordinary
 // Store open or a read-only journal. The INTEGER PRIMARY KEY supplies the
 // final ordered rowid for each event kind, including reverse scans.
 internal void InitializeReadIndexes()=>Atomic(()=>{EnsureReadIndexesInside();return true;});
 void EnsureReadIndexesInside(){
  Exec(EventReadIndex);
  if(MigrationTable("animeko_observation"))
   Exec("CREATE INDEX IF NOT EXISTS animeko_by_show ON animeko_observation(show,season,subject)");
 }
 public bool StartOffline(long? expected,bool seed)=>Atomic(()=>{
  var s=Control();
  if(expected!=null&&s.Generation!=expected)return false;
  if(seed&&Dispatch().Mode!=WorkMode.Auto)return false;
  EnsureReadIndexesInside();
  if(s.Intent=="simulation")return true;
  if(seed)SeedInsideTransaction();
  Exec("UPDATE control SET intent='simulation',generation=generation+1");
  Exec("UPDATE jobs SET state='ready',generation=(SELECT generation FROM control) WHERE state='paused'");
  Event("SIMULATION_START","离线队列已启动，仅处理本机任务");return true;
 });
 public void SeedDrill()=>Atomic(()=>{SeedInsideTransaction();return true;});
 void SeedInsideTransaction(){
  for(int i=1;i<=3;i++)Exec("INSERT OR IGNORE INTO jobs(content,stage,state,generation) VALUES($0,'发现','ready',(SELECT generation FROM control))","模拟番 S1 第"+i+"集");
  Event("SIMULATION_SEED","添加三个幂等模拟任务");
 }
 public bool Tick(long expected)=>Atomic(()=>{var s=Control();if(s.Intent!="simulation"||s.Generation!=expected||Dispatch().Mode!=WorkMode.Auto)return false;var job=Jobs().FirstOrDefault(x=>x.State=="ready" && CanRunScope(x.Stage is "发现" or "权限核对" or "下载（模拟）" ? "preparation" : "upload",""));if(job is null)return false;string[] stages=["发现","权限核对","下载（模拟）","出片（模拟）","受理（模拟）","公开回查（模拟）","入集排序（模拟）","完成（模拟）"];var index=Array.IndexOf(stages,job.Stage)+1;var next=stages[Math.Min(index,stages.Length-1)];Exec("UPDATE jobs SET stage=$0,state=$1,generation=$2 WHERE id=$3",next,index==stages.Length-1?"done":"ready",expected,job.Id);Event("SIMULATION_STEP",job.Content+" → "+next);return true;});
 public List<ShowRow> Shows(){var list=new List<ShowRow>();using var c=Cmd("SELECT * FROM shows ORDER BY site,id");using var r=c.ExecuteReader();while(r.Read())list.Add(new(r.GetString(0),r.GetString(1),r.GetString(2),r.GetBoolean(3),r.GetBoolean(4),r.GetBoolean(5),r.GetString(6),r.GetString(7)));return list;}
 public List<JobRow> Jobs(){var list=new List<JobRow>();using var c=Cmd("SELECT * FROM jobs ORDER BY id");using var r=c.ExecuteReader();while(r.Read())list.Add(new(r.GetInt64(0),r.GetString(1),r.GetString(2),r.GetString(3),r.GetInt64(4)));return list;}
 public List<EventRow> Events()=>RecentEvents(500);
 public List<EventRow> RecentEvents(int count){
  if(count is <1 or >500)throw new ArgumentOutOfRangeException(nameof(count));
  var list=new List<EventRow>(Math.Min(16,count));
  using var c=Cmd("SELECT id,at,kind,detail FROM events ORDER BY id DESC LIMIT $0",count);
  using var r=c.ExecuteReader();
  while(r.Read())list.Add(new(r.GetInt64(0),r.GetString(1),r.GetString(2),r.GetString(3)));
  return list;
 }
 public void SetPermission(string id,string key,bool value)=>ApplyPermission(id,key,value,null);
 public void SetWatchPermission(BangumiWatchRow expected,string key,bool value)=>
    ApplyPermission(expected.Show,key,value,expected);
 void ApplyPermission(string id,string key,bool value,BangumiWatchRow? expected){
  bool wake=Atomic(()=>{
  bool excluded=MigrationExcluded(id);
  if(value&&FinalTrackingBlocked(id))throw new InvalidOperationException("该番已最终停投，请先在停投与恢复核对。");
  if(key=="upload"&&value&&SeriesUploadHeld(id))throw new InvalidOperationException("该作已自动停投，请在「审核与修订 → 停投与恢复」核对后恢复整部上传。");
  if(key=="upload"&&value&&excluded)throw new InvalidOperationException("原名单明确排除了上传，须先单独复核迁移排除。");
  if(value&&IsReviewBlocked(id))throw new InvalidOperationException("请先在审核中心恢复该番");
  if(IsShowRemoved(id))throw new InvalidOperationException("已移出，请先恢复");
  var row=Shows().SingleOrDefault(x=>x.Id==id)??throw new InvalidOperationException("找不到番剧");
  // A calendar click must still refer to the same subject and switch snapshot
  // inside BEGIN IMMEDIATE, not just when the desktop rendered the row.
  if(expected!=null && ((BangumiFor(id)??0)!=expected.Subject ||
     (row.Tracking,row.Download,row.Upload)!=(expected.Tracking,expected.Download,expected.Upload)))
      throw new InvalidOperationException("番剧关联或开关已变化，请刷新后再设置。");
  var prior=new Permissions(row.Tracking,row.Download,row.Upload&&!excluded);
  var next=key switch{
    "tracking"=>prior.SetTracking(value),
    "download"=>prior.SetDownload(value),
    "upload"=>prior.SetUpload(value),
    _=>throw new ArgumentException("未知权限")
  };
  Exec("UPDATE shows SET tracking=$0,download=$1,upload=$2 WHERE id=$3",next.Tracking,next.Download,next.Upload,id);
  if(prior.CanDownload&&!next.CanDownload)RevokeMirrors(id);
  else if(row.Upload&&!next.Upload)RevokeMirrors(id,true);
  Event("PERMISSION",id+" "+key+"="+value);
  return key=="tracking"&&row.Tracking!=next.Tracking&&
      TrackCleanupIntent(row with{Tracking=next.Tracking,Upload=next.Upload});
  });
  if(wake&&RuntimePaths.TestDirectory==null)WakeTrackingCleanup();
 }
 public ImportReport Import(string file){
  var bytes=File.ReadAllBytes(file);var hash=Convert.ToHexString(SHA256.HashData(bytes));using var doc=JsonDocument.Parse(bytes);
  var rows=doc.RootElement.GetProperty("items").EnumerateArray().Select(x=>{
   string Text(string key)=>x.TryGetProperty(key,out var v)?v.ToString():"";
   bool Bool(string key){if(!x.TryGetProperty(key,out var v))return false;if(v.ValueKind is not (JsonValueKind.True or JsonValueKind.False))throw new InvalidDataException(key+"必须为布尔值");return v.GetBoolean();}
   foreach(var k in new[]{"aliases","localAliases"})if(x.TryGetProperty(k,out var arr)&& (arr.ValueKind!=JsonValueKind.Array||arr.EnumerateArray().Any(v=>v.ValueKind!=JsonValueKind.String)))throw new InvalidDataException("别名必须为文字数组");var id=Text("id");if(string.IsNullOrWhiteSpace(id))throw new InvalidDataException("缺少稳定ID，未导入");
   return new ShowRow(id,Text("site"),Text("local"),Bool("enabled"),Bool("downloadEnabled"),Bool("uploadEnabled")&&Bool("enabled")&&Bool("downloadEnabled"),JsonSerializer.Serialize(new{aliases=Text("aliases"),localAliases=Text("localAliases")}),Text("seasonId"));
  }).ToArray();
  if(rows.Select(x=>x.Id).Distinct().Count()!=rows.Length)throw new InvalidDataException("源ID重复，未导入");
  return Atomic(()=>{
   var current=Shows().ToDictionary(x=>x.Id);var conflicts=new List<ImportConflict>();int added=0;
   foreach(var x in rows){
    if(current.TryGetValue(x.Id,out var existing)){
     var fields=new List<string>();
     if(existing.Site!=x.Site)fields.Add(nameof(ShowRow.Site));if(existing.Local!=x.Local)fields.Add(nameof(ShowRow.Local));
     if(existing.Tracking!=x.Tracking)fields.Add(nameof(ShowRow.Tracking));if(existing.Download!=x.Download)fields.Add(nameof(ShowRow.Download));if(existing.Upload!=x.Upload)fields.Add(nameof(ShowRow.Upload));
     if(existing.Aliases!=x.Aliases)fields.Add(nameof(ShowRow.Aliases));if(existing.Season!=x.Season)fields.Add(nameof(ShowRow.Season));
     if(fields.Count>0)conflicts.Add(new(x.Id,fields.ToArray(),existing,x));
    }else{using var c=Cmd("INSERT INTO shows VALUES($0,$1,$2,$3,$4,$5,$6,$7)",x.Id,x.Site,x.Local,x.Tracking,x.Download,x.Upload,x.Aliases,x.Season);added+=c.ExecuteNonQuery();}
   }
   var report=new ImportReport(rows.Length,added,rows.Length-added,hash){Conflicts=conflicts.ToArray(),DestinationOnly=current.Keys.Except(rows.Select(x=>x.Id)).Order().ToArray()};
   Exec("INSERT OR IGNORE INTO imports VALUES($0,$1)",hash,rows.Length);Exec("INSERT INTO import_reports(payload) VALUES($0)",JsonSerializer.Serialize(report));
   Event("IMPORT",$"源{rows.Length} 新增{added} 已有{rows.Length-added} 冲突{conflicts.Count} 目标独有{report.DestinationOnly.Length} SHA256={hash}");return report;
  });
 }
 public ImportReport? LastImportReport(){using var c=Cmd("SELECT payload FROM import_reports ORDER BY id DESC LIMIT 1");var json=c.ExecuteScalar() as string;return json==null?null:JsonSerializer.Deserialize<ImportReport>(json);}
}







