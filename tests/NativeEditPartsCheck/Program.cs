using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Xuji.Core;

int passed=0;
void Check(bool test,string label){
    if(!test)throw new Exception(label);
    Console.WriteLine($"PASS {++passed} {label}");
}
var root=Directory.CreateTempSubdirectory("xuji-edit-parts-");
RuntimePaths.TestDirectory=root.FullName;
using var sql=new SqliteConnection($"Data Source={RuntimePaths.Database};Pooling=False");
using var db=new Store(RuntimePaths.Database);
sql.Open();
void Command(string statement,string? value=null){
    using var query=sql.CreateCommand();
    query.CommandText=statement;
    if(value!=null)query.Parameters.AddWithValue("$v",value);
    query.ExecuteNonQuery();
}
const long uid=71, collection=72, original=7001;
const string title="第8话『星港』", bvid="BV1000007001";
const int episode=8;
string FileName(string name)=>Path.Combine(root.FullName,name+".mp4");
static string Hash(int id)=>id.ToString("X64");
var pending=new NativePost(uid,collection,episode,title,Hash(100),0,"","传输中",DateTimeOffset.UtcNow);
db.ClaimPost(pending,null);
var post=db.AdvancePost(db.AdvancePost(pending,"提交待核"),"已受理",original,bvid);
var directory=new CreatorDirectory(DateTimeOffset.UtcNow,[new(original,bvid,title,-2,"审核退回")],
    [new(collection,"星港",0,1,[original],true)],1);
db.ObserveReviews(uid,directory);
db.ObserveReviews(uid,directory);
var prior=db.NativeReviews(uid).Single() with{Action=NativeReview.Stop,Attempt=2,Reason="审核退回"};
var grant=new SingleSplitGrant(new(uid,collection,"show",88,"星港","测试",DateTimeOffset.UtcNow,5),Guid.NewGuid());
var parts=Enumerable.Range(1,3).Select(i=>new EpisodePart(i,"第"+i+"段",FileName("part"+i),Hash(i),300*(i-1),300){EncodedSeconds=300}).ToArray();
var row=prior with{Action=NativeReview.ReplacedAction,Attempt=-1,Passed=false,RestartAid=prior.Aid,BeforeRestart=prior,
    Split=new(5,AutoTailKind.Quick){NoTail=true},SingleSplit=grant,Input=new(FileName("input"),1920,1080,Hash(40)),
    Output=parts[0].File,Digest=parts[0].Sha256,PartList=JsonSerializer.Serialize(parts)};
void Set(NativeReview item)=>Command("UPDATE native_reviews SET record=$v",JsonSerializer.Serialize(item));
Set(row);
Check(row.CanSubmitRevision&&db.NativeReviews(uid).Single()==row&&grant.Matches(row),"隔离库原稿及单集分 P 授权匹配");
var legacy=JsonSerializer.Deserialize<NativeEditReceipt>("""{"Cid":701,"Sent":"2026-01-02T03:04:05Z","Accepted":false}""")!;
Check(legacy.PartCids==null&&legacy.TargetCids() is [701]&&!JsonSerializer.Serialize(legacy).Contains("PartCids"),
    "历史单稿旧编辑回执不要求新字段");
long[] ids=[901,877,902];
foreach(var bad in new long[]?[]{null,[901],[901,877],[901,0,902],[901,877,877],[901,900,902],[877,901,902],[901,877,9007199254740992]}){
    try{db.BeginOriginalEdit(post,row,901,900,bad);throw new Exception("accepted invalid IDs");}
    catch(InvalidDataException){}
}
Check(db.NativeReviews(uid).Single()==row,"缺分片、首项错误、原 CID、重复、零和超界一律拒绝");
var wrong=row with{PartList=JsonSerializer.Serialize(parts.Reverse())};
Set(wrong);
try{db.BeginOriginalEdit(post,wrong,901,900,ids);throw new Exception("invalid part order");}
catch(InvalidDataException){}
Set(row);
var sent=db.BeginOriginalEdit(post,row,901,900,ids);
var receipt=db.FinishOriginalEdit(sent,NativeEditOutcome.Submitted);
ids[1]=1;
var expected=receipt.PendingEdit!;
Check(receipt!=row&&receipt.PendingEdit is {Accepted:true,PartCids:"[901,877,902]"}&&!receipt.CanSubmitRevision,
    "分 P 发送前冻结清单，受理未确认期间不能重发");
using var check=new Store(RuntimePaths.Database);
Check(check.NativeReviews(uid).Single()==receipt&&check.NativePosts(uid).Single()==post,
    "跨连接读回记录相等，未提前替换原稿");
var remote=new FakeRemote(uid,bvid);
using var creator=new NativeCreator(remote,remote);
typeof(NativeCreator).GetProperty("Account")!.SetValue(creator,new NativeIdentity(uid,"模拟账号"));
typeof(NativeCreator).GetProperty("Directory")!.SetValue(creator,directory);
async Task<NativeArchiveReadback> Read(long[] cids,int state=-30,bool omit=false,bool conflicting=false,
    bool reorder=false,bool auditing=false,bool wrongSeason=false){
    var archive=new Dictionary<string,object>{
        ["aid"]=original,["bvid"]=bvid,["title"]=title,["state"]=state,
        ["season_id"]=wrongSeason?collection+1:collection,["is_auditing"]=auditing?1:0
    };
    if(!omit)archive["mid"]=uid;
    remote.Data=new{archive,videos=cids.Select((cid,index)=>new{
        cid,aid=original,mid=conflicting&&index==1?uid+1:uid,index=reorder&&index==2?1:index+1
    }).ToArray()};
    return await creator.ReadPendingArchiveAsync(post,expected,default);
}
foreach(var test in new[]{await Read([901]),await Read([901,877]),await Read([901,902,877]),await Read([901,877,903]),
    await Read([901,877,877]),await Read([901,877,0]),await Read([901,877,900]),await Read([901,877,902,903]),
    await Read([901,877,902],conflicting:true),await Read([901,877,902],reorder:true),await Read([901,877,902],state:333),
    await Read([901,877,902],state:0,auditing:true),await Read([901,877,902],state:-2,auditing:true),
    await Read([901,877,902],wrongSeason:true),await Read([901,902,877],omit:true),await Read([901,877,902],omit:true,conflicting:true)}){
    if(check.MatchOriginalEdit(post,receipt,test))throw new Exception("错误回执不得核实");
}
Check(remote.OwnerReads==0&&check.NativeReviews(uid).Single()==receipt&&check.NativePosts(uid).Single()==post&&
    check.PartMembershipManifest(post with{Sha256=row.Digest})==null,
    "拒绝只匹配首 P、增删调序、错账号、错误合集、未知状态和审核冲突，不补证、不改库");
var complete=await Read([901,877,902]);
var corroborated=await Read([901,877,902],omit:true);
Check(complete.OwnerConfirmed&&complete.Cid==null&&complete.PartCids=="[901,877,902]"&&
    corroborated.OwnerOmitted&&corroborated.CorroboratedEdit==expected&&remote.OwnerReads==1,
    "全部分片顺序一致才为缺省归属单独核实账号，不能把头 P 当单视频");
Check(!check.MatchOriginalEdit(post,receipt,corroborated with{CorroboratedEdit=expected with{PartCids="[901,877,999]"}}),
    "其他编辑的身份佐证不能使用");
Command("CREATE TRIGGER block_digest BEFORE UPDATE ON native_posts BEGIN SELECT RAISE(ABORT,'forced rollback'); END");
try{check.MatchOriginalEdit(post,receipt,complete);throw new Exception("测试触发器未生效");}
catch(SqliteException e)when(e.SqliteErrorCode==19){}
Command("DROP TRIGGER block_digest");
Check(db.NativeReviews(uid).Single()==receipt&&db.NativePosts(uid).Single()==post&&
    check.PartMembershipManifest(post with{Sha256=row.Digest})==null,"回执更新失败时历史、清单和原稿一并回滚");
Check(check.MatchOriginalEdit(post,receipt,corroborated)&&!db.MatchOriginalEdit(post,receipt,complete),
    "独立回读全量分 P 后只消费一次，确认过程不依赖本地文件继续存在");
var revised=db.NativePosts(uid).Single();
var final=db.NativeReviews(uid).Single();
var stored=JsonSerializer.Deserialize<EpisodePart[]>(db.PartMembershipManifest(revised)!)!;
Check(revised.Aid==original&&revised.Bvid==bvid&&revised.Uid==uid&&revised.Stage=="已受理"&&revised.Sha256==row.Digest&&
    final.PendingEdit==null&&!final.CanSubmitRevision&&final.SingleSplit==grant&&final.Split==row.Split&&
    final.BeforeRestart==prior&&final.RestartAid==original&&final.PartList==row.PartList,
    "原 AID 和账号不变，分 P 授权及重启来源完整保留");
Check(stored.Select(p=>p.UploadedCid).SequenceEqual([901L,877,902])&&
    stored.Select(p=>p with{UploadedCid=0}).SequenceEqual(parts),"入集依据为这次实发的逐 P 媒体编号、成片指纹及顺序");
var journal=db.ReadEditJournal(uid,original,null,directory,_=>default,DateTimeOffset.UtcNow);
Check(journal.UnverifiedRecords==0&&journal.Rows.Any(r=>r.ConfirmedCid==901&&r.SubmittedRevision=="split"&&!r.Executable),
    "编辑回执日志匹配本次分 P，无重复可执行项");
Console.WriteLine($"PASS {passed} 项，隔离数据库、模拟只读 HTTP，无真实账号请求。");

sealed class FakeRemote(long uid,string bvid):HttpMessageHandler {
    public object Data=new{};
    public int OwnerReads;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        if(request.Method!=HttpMethod.Get)throw new Exception("禁止写入");
        object data;
        if(request.RequestUri?.AbsoluteUri=="https://member.bilibili.com/x/vupre/web/archive/view?bvid="+bvid)data=Data;
        else if(request.RequestUri?.AbsoluteUri=="https://api.bilibili.com/x/web-interface/nav"){
            OwnerReads++;
            data=new{isLogin=true,mid=uid,uname="模拟账号"};
        }else throw new Exception("禁止访问无关接口");
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){RequestMessage=request,
            Content=new StringContent(JsonSerializer.Serialize(new{code=0,data}),Encoding.UTF8,"application/json")});
    }
}
