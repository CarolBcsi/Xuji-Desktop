using System.Reflection;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Xuji.Core;

if(!Path.GetFullPath(Path.GetTempPath()).StartsWith(@"E:\",StringComparison.OrdinalIgnoreCase))
    throw new InvalidOperationException("请设置 E 盘隔离临时目录。");
int count=0;
void Check(bool pass,string label){
    if(!pass)throw new Exception(label);
    Console.WriteLine($"PASS {++count} {label}");
}
var parse=typeof(NativeCreator).GetMethod("Data",BindingFlags.Static|BindingFlags.NonPublic)!
    .CreateDelegate<Func<JsonElement,string,JsonElement>>();
JsonElement Parse(JsonElement row)=>parse(row,"isolated quota test");
Exception Failure(int code,string text,bool alt=false){
    var row=alt?JsonSerializer.SerializeToElement(new{code,msg=text}):JsonSerializer.SerializeToElement(new{code,message=text});
    try{Parse(row);}catch(InvalidDataException ex){return ex;}
    throw new Exception("预期平台拒绝");
}
foreach(var text in new[]{"今日投稿次数已达上限","您的上传数量超过当日上限","每日投稿额度已用完","24 小时内投稿数量已满","您今天投稿次数已经达到上限"}){
    var ex=Failure(-400,text,text.StartsWith("24"));
    Check(NativeCreator.DailyQuotaReached(ex)&&NativeCreator.RequiresPause(ex)&&!NativeCreator.NeedsLogin(ex),text);
}
foreach(int code in new[]{-412,-429,429,-352,-509,-702}){
    var ex=Failure(code,"今日投稿次数已达上限");
    Check(!NativeCreator.DailyQuotaReached(ex)&&NativeCreator.RequiresPause(ex),$"风控码 {code} 优先");
}
foreach(var text in new[]{"投稿频率受限","上传频率限制，请稍后再试","操作过于频繁","当前投稿频率达到上限"}){
    var ex=Failure(-400,text);
    Check(NativeCreator.SubmissionFrequencyRestricted(ex)&&NativeCreator.RequiresPause(ex)&&!NativeCreator.DailyQuotaReached(ex),
        "按明确文案识别投稿频率限制："+text);
}
foreach(var text in new[]{"请先完成账号验证","今日上传素材大小已达上限","稿件流量受到影响","账号权限不足"})
    Check(!NativeCreator.SubmissionFrequencyRestricted(Failure(-400,text)),"不误判非频率限制："+text);
var expired=Failure(-101,"今日投稿次数已达上限");
Check(!NativeCreator.DailyQuotaReached(expired)&&NativeCreator.NeedsLogin(expired),"登录失效优先");
foreach(var text in new[]{"今日投稿需验证，次数已达上限","今日投稿频率达到上限","该稿件今日上传次数已满","稿件流量受到影响",
    "今日投稿修改次数已达上限","今日上传文件大小已达到上限","每日投稿权限不足","今日额度已满",
    "每日投稿次数未达到上限","今日投稿上限为 5 次","今日投稿失败，请检查后重试","投稿次数已达上限","今日创建合集已达上限"})
    Check(!NativeCreator.DailyQuotaReached(Failure(-400,text)),text);
Check(!NativeCreator.DailyQuotaReached(new InvalidDataException("今日投稿次数已达上限")),"异常文本不能伪造类型");
Check(Parse(JsonSerializer.SerializeToElement(new{code=0,message="今日投稿次数已达上限",data=true})).GetBoolean(),"成功响应不误判");
var root=Directory.CreateTempSubdirectory("Xuji-Quota-").FullName;
RuntimePaths.TestDirectory=root;
var path=Path.Combine(root,"mock.db");
var now=new DateTimeOffset(2026,12,31,23,59,55,TimeSpan.FromHours(8)).AddTicks(1123);
var due=now.ToUniversalTime().AddDays(1);
var january=new DateTimeOffset(2027,1,1,8,30,0,TimeSpan.FromHours(8)).ToUniversalTime();
foreach(var phrase in new[]{"明日 08:30 后再试。","明天8点30分恢复投稿","次日北京时间08：30起可上传",
    "2027年1月1日8时30分再试","北京时间 2027-01-01 08:30:00 后重试","2027/1/1 08:30 投稿额度重置"}){
    var retry=NativeCreator.DailyRetryAt("今日投稿次数已达上限，请于"+phrase,now);
    Check(retry==january&&retry.Value.Offset==TimeSpan.Zero,"明确时刻按北京时间跨年 "+phrase);
}
Check(NativeCreator.DailyRetryAt("每日投稿次数已达上限，明天0点恢复",now)==january.AddHours(-8.5)&&
    NativeCreator.DailyRetryAt("每日投稿次数已达上限，明天8:30:17再试",now)==january.AddSeconds(17),
    "明确午夜与精确秒均保留，不依赖本机时区");
foreach(var phrase in new[]{"明天再试","08:00后再试","今日20:00再试","明天24:00再试","明天08:60再试",
    "明天8点到明天12点再试","明天8点后不可上传","预计明日9点恢复","UTC 明天08:00后再试","2027-02-30 09:00后再试",
    "明天8:00之前","今日10:00或明天11点后重试","请明天8点核对账号","明天10点继续验证"})
    Check(NativeCreator.DailyRetryAt("今日投稿次数已达上限，"+phrase,now)==null,"不推断不确定时间 "+phrase);
var live=DateTimeOffset.UtcNow;
var local=live.ToOffset(TimeSpan.FromHours(8));
var exact=new DateTimeOffset(local.Year,local.Month,local.Day,local.Hour,local.Minute,0,local.Offset).AddHours(2);
Exception Timed(DateTimeOffset instant,int code=-400)=>Failure(code,
    FormattableString.Invariant($"今日投稿次数已达上限，请于北京时间 {instant:yyyy-MM-dd HH:mm:ss} 后再试。"),true);
var shortWait=Timed(exact);
Check(NativeCreator.QuotaDeadline(shortWait)==exact&&NativeCreator.QuotaDeadline(Timed(exact,137022))==null&&
    NativeCreator.QuotaDeadline(Timed(exact,-101))==null&&NativeCreator.QuotaDeadline(Timed(exact,-412))==null&&
    NativeCreator.QuotaDeadline(new IOException(shortWait.Message))==null,"只从平台真实日限分类提取时刻");
try{
    using(var db=new Store(path)){
        using var observer=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Pooling=false}.ToString());
        observer.Open();
        long Number(string sql){
            using var cmd=observer.CreateCommand();cmd.CommandText=sql;
            return (long)cmd.ExecuteScalar()!;
        }
        var baseline=Number("PRAGMA data_version");
        Check(db.UploadQuotaUntil(11,now)==null&&Number("PRAGMA data_version")==baseline,"新库只读轮询不建表或写入");
        foreach(long bad in new[]{0L,-1L}){
            try{db.StartUploadQuota(bad,now);throw new Exception();}
            catch(ArgumentOutOfRangeException){Check(true,"无效账号不能写入");}
        }
        var control=db.Control();
        var result=db.StartUploadQuota(11,now);
        Check(result==due&&result.Offset==TimeSpan.Zero,"按 UTC 持久记录完整 24 小时");
        var version=Number("PRAGMA data_version");
        Check(Enumerable.Range(0,120).All(i=>db.StartUploadQuota(11,now.AddMinutes(i))==due)&&
            Number("PRAGMA data_version")==version,"重复回报不写入、不延长");
        Check(db.UploadQuotaUntil(12,now)==null&&db.StartUploadQuota(12,now.AddHours(3))==due.AddHours(3),"跨账号隔离");
        Check(db.Control()==control,"不改队列运行权限或代次");
        Check(db.StartUploadQuota(45,live,shortWait)==exact&&db.StartUploadQuota(45,live)==exact&&
            db.StartUploadQuota(45,live,Timed(exact.AddHours(-1)))==exact&&db.SubmissionFrequencyUntil(45,live)==null,
            "明确时刻优先于固定退避，重复回报和较早时刻不覆盖");
        Check(db.StartUploadQuota(46,live)==live.AddDays(1)&&
            db.StartUploadQuota(46,live,Timed(exact.AddDays(1)))==exact.AddDays(1),"更晚明确时刻延长已有退避");
    }
    SqliteConnection.ClearAllPools();
    using(var db=new Store(path)){
        Check(db.UploadQuotaUntil(11,due.AddTicks(-1))==due,"重开后到期前一刻仍阻止");
        Check(db.UploadQuotaUntil(45,exact.AddTicks(-1))==exact&&db.UploadQuotaUntil(45,exact)==null&&
            db.UploadQuotaUntil(46,exact)==exact.AddDays(1),"重启后定点到期且不同账号互不影响");
        Check(db.UploadQuotaUntil(11,due)==null&&db.UploadQuotaUntil(12,due)==due.AddHours(3),"准时到期且不影响其他账号");
        Check(db.StartUploadQuota(11,due)==due.AddHours(24),"到期后再次收到明确拒绝才开始新一轮");
    }
    var concurrent=await Task.WhenAll(Enumerable.Range(0,6).Select(i=>Task.Run(()=>{
        using var db=new Store(path);return db.StartUploadQuota(13,now.AddSeconds(i));
    })));
    Check(concurrent.Distinct().Count()==1&&concurrent[0]>=due&&concurrent[0]<=due.AddSeconds(5),"并发回报只保留一个起点");
    using(var db=new Store(path)){
        var frequencyDue=db.StartSubmissionFrequencyHold(23,now);
        Check(frequencyDue==due&&db.UploadQuotaUntil(23,now)==null,"投稿频率窗口独立于每日额度门控");
        Check(Enumerable.Range(0,30).All(i=>db.StartSubmissionFrequencyHold(23,now.AddMinutes(i))==frequencyDue),
            "重复频率拒绝不写入、不顺延 24 小时");
        Check(db.SubmissionFrequencyUntil(24,now)==null&&db.PostingHoldActive(23,now)&&!db.PostingHoldActive(24,now),
            "投稿门控按账号隔离");
        Check(!Store.SubmissionPollBlocksPreparation(now.AddMinutes(5),now,true)&&
            Store.SubmissionPollBlocksPreparation(now.AddMinutes(5),now,false)&&
            !Store.SubmissionPollBlocksPreparation(now.AddTicks(-1),now,true),
            "等待投稿复查时不阻断准备队列，普通回执等待仍生效");
    }
    SqliteConnection.ClearAllPools();
    using(var db=new Store(path)){
        Check(db.SubmissionFrequencyUntil(23,due.AddTicks(-1))==due&&db.UploadQuotaUntil(23,due.AddTicks(-1))==null,
            "频率窗口重启保留且不污染每日额度");
        Check(db.SubmissionFrequencyUntil(23,due)==null&&db.StartSubmissionFrequencyHold(23,due)==due.AddHours(24),
            "频率窗口到期后允许重新核对并启动新窗口");
    }
    using(var db=new Store(path)){
        var full=Failure(-400,"今日投稿数量已达上限");
        var time=DateTimeOffset.UtcNow;
        Exception FrequencyRefusal(){
            var response=JsonSerializer.SerializeToElement(new{code=137022,message="投稿过于频繁，请稍后再试",data=(object?)null});
            try{Parse(response);}
            catch(InvalidDataException ex){return ex;}
            throw new Exception("预期平台投稿频率拒绝");
        }
        var frequency=FrequencyRefusal();
        Check(NativeCreator.RequiresPause(frequency)&&!NativeCreator.DailyQuotaReached(frequency)&&
            NativeCreator.ResponseCode(frequency)==137022&&db.UploadQuotaUntil(22,time)==null,
            "137022 频率拒绝只暂停并保留待核，不创建每日额度冷却");
        NativePost New(int ep)=>new(20,72,ep,$"测试第{ep}话",new string((char)('a'+ep),64),0,"","传输中",time);
        int QuotaEvents()=>db.Events().Count(e=>e.Kind=="NATIVE_UPLOAD_QUOTA");
        void Keep(NativePost claim,NativeReview? prior,Exception error,string label){
            var events=QuotaEvents();
            var before=db.NativePosts(20);
            var history=db.PreviousForCleanup(20);
            try{db.ReleaseQuotaReservation(claim,prior,error,time.AddHours(1));throw new Exception("错误释放 "+label);}
            catch(InvalidDataException){
                Check(before.SequenceEqual(db.NativePosts(20))&&QuotaEvents()==events&&
                    history.SequenceEqual(db.PreviousForCleanup(20)),label);
            }
        }
        var first=New(1);
        db.ClaimPost(first);
        Keep(first,null,new TimeoutException(),"无响应不释放");
        Keep(first,null,Failure(-412,"今日投稿数量已达上限"),"验证拦截不释放");
        Keep(first,null,new InvalidDataException("今日投稿数量已达上限"),"同文案普通错误不释放");
        Keep(first with{Uid=21},null,full,"跨账号不释放");
        Keep(first with{Title="其他"},null,full,"标题不符不释放");
        Keep(first with{Updated=first.Updated.AddTicks(1)},null,full,"旧版本回调不释放");
        Keep(first with{Sha256="其他"},null,full,"成片不符不释放");
        Check(db.UploadQuotaUntil(20,time)==null&&db.UploadQuotaUntil(21,time)==null,"非本次明确拒绝不影响账号");
        var until=db.ReleaseQuotaReservation(first,null,full,time);
        Check(until==time.AddDays(1)&&QuotaEvents()==1&&db.NativePosts(20).Length==0,"明确拒绝释放首投传输占位并记录一次事件");
        Keep(first,null,full,"重复回调不会删除或再次写事件");
        var second=New(2);
        db.ClaimPost(second);
        var submitting=db.AdvancePost(second,"提交待核");
        Keep(second,null,full,"阶段已变化不释放");
        Keep(submitting,null,new IOException(),"提交后失去响应保持待核");
        Check(db.ReleaseQuotaReservation(submitting,null,full,time.AddHours(1))==until&&
            db.NativePosts(20).Length==0&&QuotaEvents()==2,"明确拒绝可释放本次提交占位且不顺延");
        var unknown=New(3);
        db.ClaimPost(unknown);
        unknown=db.AdvancePost(unknown,"未提交，待复核");
        Keep(unknown,null,full,"其他待核状态不释放");
        var old=New(4);
        db.ClaimPost(old);
        var awaiting=db.AdvancePost(old,"提交待核");
        old=db.AdvancePost(awaiting,"已受理",9101,"BV0000009101");
        Keep(old,null,full,"已受理不可移除");
        Keep(awaiting,null,full,"已受理的迟到拒绝不能移除");
        var directory=new CreatorDirectory(DateTimeOffset.UtcNow,[],[new(72,"样例",0,0,[],true)],1);
        if(directory.Captured<=old.Updated){await Task.Delay(20);directory=directory with{Captured=DateTimeOffset.UtcNow};}
        db.ObserveReviews(20,directory,old);
        var prior=db.NativeReviews(20).Single();
        string digest=new('f',64);
        db.SaveRevision(prior,new CutResult("revision.mp4",digest,null!));
        prior=db.NativeReviews(20).Single();
        var revision=New(4) with{Sha256=digest,Updated=DateTimeOffset.UtcNow};
        db.ClaimPost(revision,prior);
        Keep(revision,null,full,"未传原审核记录时修订不能当首投删除");
        Keep(revision,prior with{Reason="已变化"},full,"审核原因变化不释放");
        Keep(revision,prior with{Aid=123},full,"原稿编号变化不释放");
        Keep(revision,prior with{Attempt=2},full,"修订次数变化不释放");
        Check(db.ReleaseQuotaReservation(revision,prior,full,time.AddHours(2))==until&&
            db.NativePosts(20).Contains(old)&&db.NativeReviews(20).Contains(prior)&&db.PreviousForCleanup(20).Length==0&&
            db.NativePosts(20).Contains(unknown)&&QuotaEvents()==3,"还原精确原稿且不消耗修订次数，不碰其他待核");
        Keep(revision,prior,full,"重复修订回调不能影响原稿");
        db.ClaimPost(revision,prior);
        revision=db.AdvancePost(revision,"提交待核");
        Keep(revision,prior,new IOException(),"修订提交结果不明保留历史链");
        using(var scratch=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Pooling=false}.ToString())){
            scratch.Open();
            void Fixture(string sql,string value=""){
                using var cmd=scratch.CreateCommand();
                cmd.CommandText=sql;
                if(value!="")cmd.Parameters.AddWithValue("$value",value);
                cmd.ExecuteNonQuery();
            }
            const string update="UPDATE native_previous SET receipt=$value WHERE uid=20 AND aid=9101";
            Fixture(update,JsonSerializer.Serialize(old with{Episode=2}));
            Keep(revision,prior,full,"历史回执错集保留待核");
            Fixture(update,JsonSerializer.Serialize(old));
            const string review="UPDATE native_reviews SET record=$value WHERE uid=20 AND aid=9101";
            Fixture(review,JsonSerializer.Serialize(prior with{Reason="状态有变"}));
            Keep(revision,prior,full,"持久化审核记录变化不能释放");
            Fixture(review,JsonSerializer.Serialize(prior));
            Fixture("""
                CREATE TRIGGER refuse_event BEFORE INSERT ON events WHEN NEW.kind='NATIVE_UPLOAD_QUOTA'
                BEGIN SELECT RAISE(ABORT,'synthetic failure'); END;
                """);
            try{db.ReleaseQuotaReservation(revision,prior,full,time.AddHours(3));throw new Exception("测试失败");}
            catch(SqliteException ex)when(ex.SqliteErrorCode==19){
                Check(db.NativePosts(20).Contains(revision)&&db.PreviousForCleanup(20).Contains(old)&&QuotaEvents()==3&&
                    db.UploadQuotaUntil(20,time.AddHours(3))==until,"事件写入失败回滚回执和历史链，保留冷却");
            }
            Fixture("DROP TRIGGER refuse_event");
        }
        Check(db.ReleaseQuotaReservation(revision,prior,full,time.AddHours(3))==until&&
            db.NativePosts(20).Contains(old)&&db.NativeReviews(20).Contains(prior)&&QuotaEvents()==4,
            "明确拒绝恢复提交待核修订的原稿");
    }
}finally{
    SqliteConnection.ClearAllPools();
    foreach(var suffix in new[]{"","-wal","-shm"})File.Delete(path+suffix);
    if(!Directory.EnumerateFileSystemEntries(root).Any())Directory.Delete(root);
}
