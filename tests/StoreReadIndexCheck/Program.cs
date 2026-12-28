using System.Text.Json;
using Microsoft.Data.Sqlite;
using Xuji.Core;

if(args.Length!=0||!Path.GetFullPath(Path.GetTempPath()).StartsWith(@"E:\",StringComparison.OrdinalIgnoreCase))
    throw new ArgumentException("仅限 E 盘隔离临时目录，无参数。");
var root=Directory.CreateTempSubdirectory("Xuji-ReadIndex-").FullName;
MediaEngine.RejectLinks(root);
RuntimePaths.TestDirectory=root;
string path=RuntimePaths.Database;
using var db=new Store(path);
using var sql=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Pooling=false}.ToString());
sql.Open();
void Check(bool ok,string label){
    if(!ok)throw new Exception(label);
    Console.WriteLine("PASS "+label);
}
void Exec(string text,params object[] values){
    using var cmd=sql.CreateCommand();
    cmd.CommandText=text;
    for(int i=0;i<values.Length;i++)cmd.Parameters.AddWithValue("$"+i,values[i]);
    cmd.ExecuteNonQuery();
}
string[] Read(string text,int column=0){
    using var cmd=sql.CreateCommand();
    cmd.CommandText=text;
    using var result=cmd.ExecuteReader();
    var rows=new List<string>();
    while(result.Read())rows.Add(result.GetValue(column).ToString()!);
    return rows.ToArray();
}
bool Has(string name)=>Read($"SELECT name FROM sqlite_master WHERE name='{name}'").Length==1;
void Explain(string statement,string expected){
    var plan=Read("EXPLAIN QUERY PLAN "+statement,3);
    Console.WriteLine(string.Join(Environment.NewLine,plan));
    Check(plan.Any(line=>line.Contains("SEARCH")&&line.Contains(expected)),"查询命中 "+expected);
}
Check(Has("events_by_kind")&&!Has("animeko_observation"),"新库事件索引不依赖可选来源表");
Exec("DROP INDEX events_by_kind");
db.InitializeReadIndexes();
Check(Has("events_by_kind")&&!Has("animeko_observation"),"升级无来源表的旧库，未引入来源数据");
Exec("""
    DROP INDEX events_by_kind;
    CREATE TABLE animeko_observation(provider TEXT,show TEXT,season INTEGER,subject INTEGER,title TEXT,
        episodes TEXT,observed INTEGER,due INTEGER,result TEXT,PRIMARY KEY(provider,show,season,subject));
    WITH RECURSIVE numbers(n) AS (SELECT 1 UNION ALL SELECT n+1 FROM numbers WHERE n<8700)
    INSERT INTO animeko_observation SELECT 'site'||((n-1)/87),'show'||(1+(n-1)%87),1,1+(n-1)%87,
        'fixture','[1,2]',1,2,'ok' FROM numbers;
    WITH RECURSIVE numbers(n) AS (SELECT 1 UNION ALL SELECT n+1 FROM numbers WHERE n<50000)
    INSERT INTO events(id,at,kind,detail) SELECT n,'time'||n,
        CASE WHEN n%401=0 THEN 'EDITION_RULE' ELSE 'HISTORY' END,'entry'||n FROM numbers;
    CREATE TRIGGER abort_start BEFORE UPDATE ON control BEGIN SELECT RAISE(ABORT,'fixture stop'); END;
    """);
const string history="SELECT id||'/'||at||'/'||kind||'/'||detail FROM events ORDER BY id";
const string last="SELECT id FROM events WHERE kind='EDITION_RULE' AND substr(detail,1,5)='entry' ORDER BY id DESC LIMIT 1";
const string observations="SELECT provider FROM animeko_observation WHERE show='show13' AND season=1 AND subject=13 ORDER BY provider";
var original=Read(history);
var previous=Read(last);
var sites=Read(observations);
var control=db.Control();
using(var opened=new Store(path)){
    _=opened.ReadEditJournal(99,null,null,null,_=>default,DateTimeOffset.UtcNow);
    Check(!Has("events_by_kind")&&!Has("animeko_by_show"),"单纯打开和查询日志均不迁移旧库");
}
Check(!db.StartOffline(control.Generation+1,false)&&!Has("events_by_kind"),"失效的启动请求不写索引");
try{db.StartOffline(control.Generation,false);throw new Exception("未触发回滚");}
catch(SqliteException e)when(e.SqliteErrorCode==19&&e.Message.Contains("fixture stop")){
    Check(!Has("events_by_kind")&&!Has("animeko_by_show")&&control==db.Control()&&Read(history).SequenceEqual(original),
        "启动事务失败，两个索引、启动状态和所有历史一起回滚");
}
Exec("DROP TRIGGER abort_start");
Check(db.StartOffline(control.Generation,false)&&Has("events_by_kind")&&Has("animeko_by_show"),"有效启动补建索引");
var schema=Read("PRAGMA schema_version");
db.InitializeReadIndexes();
Check(Read("PRAGMA schema_version").SequenceEqual(schema)&&Read(history).Length==original.Length+1&&
    Read(history).Take(original.Length).SequenceEqual(original)&&Read(last).SequenceEqual(previous)&&
    sites.Length==100&&Read(observations).SequenceEqual(sites),"重复初始化幂等，历史逐行保持不变，仅追加启动事件");
Explain(last,"events_by_kind");
Explain(observations,"animeko_by_show");

// Same confirmation timestamp and descending insertion order, with a
// smaller second CID. SQL filtering must not change proof chronology.
Exec("""
    CREATE TABLE native_edit_history(uid INTEGER,aid INTEGER,cid INTEGER,season INTEGER,ep INTEGER,
        prior TEXT,record TEXT,at TEXT,PRIMARY KEY(uid,aid,cid));
    """);
var at=DateTimeOffset.UtcNow.AddMinutes(-1);
void Proof(long uid,long aid,long season,long cid,bool invalid=false){
    var row=new NativeReview(uid,season,1,aid,"BV"+aid.ToString("D10"),"第1话【星港】",0,false,
        NativeReview.First,"审核退回","fixture.mp4",new string('C',64)){
            Input=new("fixture-input.mp4",1920,1080,new string('B',64)),
            PendingEdit=new(cid,at.AddSeconds(-1),true,100)};
    Exec("INSERT INTO native_edit_history VALUES($0,$1,$2,$3,1,$4,$5,$6)",uid,aid,cid,season,new string('A',64),
        invalid?"{}":JsonSerializer.Serialize(row),at.ToString("O"));
}
Proof(99,22,72,801);Proof(99,22,72,702);Proof(99,33,73,903);Proof(99,44,73,904,true);Proof(111,22,72,999);
NativeEditJournal ReadJournal(long? aid=null,long? season=null,CreatorDirectory? directory=null)=>
    db.ReadEditJournal(99,aid,season,directory,_=>default,DateTimeOffset.UtcNow);
var all=ReadJournal();
Check(all.UnverifiedRecords==1&&all.Rows.Select(x=>x.ConfirmedCid).SequenceEqual(new long?[]{702,801,903}),
    "同时间戳保留后登记优先，旧 CID 全部保留，隔离其他账号和无效回执");
Check(ReadJournal(22).Rows.SequenceEqual(all.Rows.Take(2))&&ReadJournal(null,72).Rows.SequenceEqual(all.Rows.Take(2))&&
    ReadJournal(22,72).Rows.SequenceEqual(all.Rows.Take(2))&&ReadJournal(22,73).Rows.Length==0&&
    ReadJournal(22).UnverifiedRecords==0&&ReadJournal(null,73).UnverifiedRecords==1,
    "单独或组合筛选 AID 与合集，保持历史顺序及无效回执计数");
Explain("SELECT record FROM native_edit_history WHERE uid=99 AND aid=22 ORDER BY rowid DESC","sqlite_autoindex_native_edit_history");

var transfer=new NativePost(99,75,3,"第3话【星港】",new string('E',64),0,"","传输中",DateTimeOffset.UtcNow);
db.ClaimPost(transfer);
var post=db.AdvancePost(db.AdvancePost(transfer,"提交待核"),"已受理",55,"BV0000000055");
var video=new DirectoryVideo(post.Aid,post.Bvid,post.Title,-2,"退回仅自见 · 涉嫌色情");
CreatorDirectory Snapshot(params DirectoryVideo[] videos)=>new(DateTimeOffset.UtcNow,videos,
    [new(75,"星港",0,0,[],true)],1);
db.ObserveReviews(99,Snapshot(video));
string Status(params DirectoryVideo[] videos)=>ReadJournal(post.Aid,post.Collection,Snapshot(videos)).Rows.Single().OriginalStatus;
var other=video with{Aid=66,Bvid="BV0000000066",Title="其他稿件"};
Check(Status(video)=="matched"&&Status(other)=="missing"&&Status(other with{Title=post.Title})=="conflict"&&
    Status(video with{Title="改名"})=="conflict"&&Status(other with{Bvid=post.Bvid})=="conflict"&&
    Status(video with{Bvid="BV0000000077"},other with{Bvid=post.Bvid})=="conflict"&&
    Status(video,other with{Bvid=post.Bvid})=="unverified","目录索引区分命中、缺失、同名、交叉身份及重复 BV");
