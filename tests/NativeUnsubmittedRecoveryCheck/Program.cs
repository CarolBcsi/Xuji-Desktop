using System.Net;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Xuji.Core;

if(!Path.GetFullPath(Path.GetTempPath()).StartsWith(@"E:\",StringComparison.OrdinalIgnoreCase))
    throw new InvalidOperationException("请设置 E 盘隔离临时目录。");
var root=Directory.CreateTempSubdirectory("Xuji-Unsubmitted-").FullName;
RuntimePaths.TestDirectory=root;
var path=RuntimePaths.Database;
void Check(bool ok,string name){
    if(!ok)throw new Exception(name);
    Console.WriteLine("PASS "+name);
}
const long user=99;
static string Title(int ep)=>$"第{ep}话『星港』【简中字幕】";
static NativePost Claim(Store db,int ep,long uid=user){
    var post=new NativePost(uid,72,ep,Title(ep),ep.ToString("X64"),0,"","传输中",DateTimeOffset.UtcNow);
    db.ClaimPost(post);
    return post;
}
static NativePost Multi(Store db,int head,bool split=false){
    CreatorQueueItem Origin(int ep){
        var item=new CreatorQueueItem(ep,"72","星港",ep,Title(ep),Path.Combine(RuntimePaths.Data,ep+".mp4"),
            "done","pending",false,false,false,false,null,true);
        return item with{Fresh=new(RuntimePaths.Database,"90312",100,1,0,0,ep.ToString("X64"),item,"简中")};
    }
    var a=Origin(head);
    var b=Origin(head+1);
    EpisodePart[] parts=split?
        [new(1,"第一段",a.File,(head+100).ToString("X64"),0,10),new(2,"第二段",b.File,(head+101).ToString("X64"),10,10)]:
        [new(1,$"第 {head} 话",a.File,a.FreshSha256!,0,0),new(2,$"第 {head+1} 话",b.File,b.FreshSha256!,0,0)];
    var item=a with{Fresh=null,Title=split?a.Title:a.Title+"【合辑 · 共2P】",Parts=parts,PartOrigins=split?[a]:[a,b]};
    var post=new NativePost(user,72,head,item.Title,parts[0].Sha256,0,"","传输中",DateTimeOffset.UtcNow);
    db.ClaimPost(post,multipart:item);
    return post;
}
try{
    NativePost first;
    using(var seed=new Store(path)){
        seed.UpsertLibraryShow("90312","星港","星港",[],"72");
        seed.SaveBangumiCalendar([new(100,"星港","星港",3,2026)]);
        seed.BindBangumi("90312",100);
        foreach(var flag in new[]{"tracking","download","upload"})seed.SetPermission("90312",flag,true);
        first=seed.AdvancePost(Claim(seed,12),"未提交，待复核");
        seed.AdvancePost(Claim(seed,12,100),"未提交，待复核");
        Claim(seed,13);
        seed.AdvancePost(Claim(seed,14),"提交待核");
        seed.AdvancePost(Claim(seed,15),"已受理",15,"BV0000000015");
        seed.AdvancePost(Claim(seed,16),"未提交，待复核",16,"BV0000000016");
    }
    SqliteConnection.ClearAllPools();
    using var fixture=new DirectoryFixture();
    using var active=new NativeCreator(fixture,fixture);
    typeof(NativeCreator).GetProperty(nameof(NativeCreator.Account))!.SetValue(active,new NativeIdentity(user,"本地测试"));
    var snapshot=await active.Sync(null,default);
    using var db=new Store(path);
    db.ObserveReviews(user,snapshot);
    int Recover(CreatorDirectory data,long uid=user,NativeAutoSlot? slot=null){
        typeof(NativeCreator).GetProperty(nameof(NativeCreator.Directory))!.SetValue(active,data);
        return db.RecoverUnsubmitted(active,uid,data,slot);
    }
    int Events()=>db.Events().Count(x=>x.Kind=="NATIVE_TRANSFER_RECOVERED");
    var before=db.NativePosts(user);
    Check(Recover(snapshot,100)==0&&db.NativePosts(100).Length==1,"当前登录与占位账号不同，保留该账号回执");
    Check(db.RecoverUnsubmitted(active,user,snapshot with{})==0,"相同内容的旧快照不替代当前同步对象");
    Check(Recover(snapshot with{Captured=first.Updated})==0&&
        Recover(snapshot with{Captured=DateTimeOffset.UtcNow.AddMinutes(-41)})==0,"采集早于失败或已过期时保留");
    var season=snapshot.Seasons.Single();
    Check(Recover(snapshot with{Pages=2})==0&&Recover(snapshot with{Seasons=[season with{Complete=false}]})==0&&
        Recover(snapshot with{Seasons=[season with{Members=[2]}]})==0,"缺页、缺成员或合集未核实时保留");
    Check(Recover(snapshot with{Seasons=[season with{Title="星港第二季"}]})==0&&
        Recover(snapshot with{Seasons=[season with{State=-1}]})==0,"合集改名或不可用时保留");
    CreatorDirectory Duplicate(int ep,int state)=>snapshot with{
        Videos=[..snapshot.Videos,new(2,"BV0000000002",$"第 {ep} 集【星港】【繁中字幕】",state,"")]};
    Check(new[]{0,-2,-4,-30,-60}.All(state=>Recover(Duplicate(12,state))==0),
        "合集外同番同集即使标题不同、未公开或已退回也不释放");
    var grant=NativeAutoSlot.Arm(db,user,null,true,DateTimeOffset.UtcNow);
    db.SetPermission("90312","upload",false);
    Check(Recover(snapshot)==0&&Recover(snapshot,user,grant)==0,"关闭上传或授权范围变化时保留");
    db.SetPermission("90312","upload",true);
    grant.Cancel();
    Check(Recover(snapshot,user,grant)==0&&db.NativePosts(user).SequenceEqual(before)&&Events()==0,
        "本次授权已取消时不释放，不写恢复事件");
    var ready=NativeAutoSlot.Arm(db,user,null,true,DateTimeOffset.UtcNow);
    Check(Recover(snapshot,user,ready)==1&&!db.NativePosts(user).Contains(first)&&Events()==1,
        "重启后完整复核无重复，释放未发起最终提交的首投占位");
    Check(db.NativePosts(user).SequenceEqual(before.Where(p=>p!=first))&&db.NativePosts(100).Length==1,
        "保留传输中、提交待核、已受理、异常含稿号及其他账号占位");
    Check(Recover(snapshot)==0&&Events()==1,"重复核对不再释放或记事件");
    var retry=Claim(db,12);
    Check(db.NativePosts(user).Contains(retry),"原成片能够重新领取");
    var grouped=db.AdvancePost(Multi(db,20),"未提交，待复核");
    var uncertain=db.AdvancePost(Multi(db,22),"提交待核");
    Check(Recover(snapshot)==0&&db.PartCoverage(user).Contains((72L,21)),"读取目录后发生的中断留到下一次同步");
    snapshot=await active.Sync(null,default);
    Check(Recover(Duplicate(21,-30))==0&&db.NativePosts(user).Contains(grouped)&&
        db.PartCoverage(user).Contains((72L,21)),"合辑非首集有同集候选，整组保留");
    Check(Recover(snapshot)==1&&!db.NativePosts(user).Contains(grouped)&&db.PostedParts(grouped).Count==0&&
        !db.PartCoverage(user).Contains((72L,21)),"合辑每一集均核实无冲突后同时释放首集和非首集");
    Check(db.NativePosts(user).Contains(uncertain)&&db.PartCoverage(user).Contains((72L,23)),
        "最终提交结果未知的另一组仍完整防重");
    var split=db.AdvancePost(Multi(db,30,true),"未提交，待复核");
    snapshot=await active.Sync(null,default);
    Check(Recover(snapshot)==1&&!db.NativePosts(user).Contains(split)&&db.PostedParts(split).Count==0,
        "单集分段只检查本集并释放分段清单");
    using var scratch=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Pooling=false}.ToString());
    scratch.Open();
    void Sql(string text){
        using var command=scratch.CreateCommand();
        command.CommandText=text;
        command.ExecuteNonQuery();
    }
    var interrupted=db.AdvancePost(Multi(db,40),"未提交，待复核");
    var foreign=db.AdvancePost(Claim(db,50),"未提交，待复核");
    var held=db.AdvancePost(Claim(db,51),"未提交，待复核");
    var conflict=db.AdvancePost(Claim(db,52),"未提交，待复核");
    snapshot=await active.Sync(null,default);
    Sql("""
        UPDATE native_posts SET title='第50话【海岸】' WHERE ep=50;
        UPDATE native_part_manifest SET episodes='[40]' WHERE head=40;
        INSERT INTO review_blocks VALUES('90312','星港',1,51,'本集停投','2026-01-01T00:00:00.0000000+00:00');
        INSERT INTO native_reviews(uid,season,ep,aid,record) VALUES(99,72,52,52,
            '{"Uid":99,"Collection":72,"Episode":52,"Aid":52,"Bvid":"BV0000000052","Title":"第52话【星港】","Attempt":0,"Passed":false,"Action":"本集停投","Reason":""}');
        """);
    Check(Recover(snapshot)==0&&db.NativePosts(user).Contains(interrupted)&&
        db.NativePosts(user).Any(x=>x.Episode==foreign.Episode)&&db.NativePosts(user).Contains(held)&&
        db.NativePosts(user).Contains(conflict),"番名不符、合辑集号不全、本地复核或已有停投记录一律保留");
    Sql("""
        UPDATE native_part_manifest SET episodes='[40,41]' WHERE head=40;
        CREATE TRIGGER stop_recovery BEFORE INSERT ON events WHEN NEW.kind='NATIVE_TRANSFER_RECOVERED'
        BEGIN SELECT RAISE(ABORT,'synthetic failure'); END;
        """);
    try{Recover(snapshot);throw new Exception("恢复事件未尝试写入");}
    catch(SqliteException ex)when(ex.SqliteErrorCode==19){
        Check(db.NativePosts(user).Contains(interrupted)&&db.PartCoverage(user).Contains((72L,41)),
            "记录恢复事件失败时回滚首集和所有分 P 占位");
    }
    Sql("DROP TRIGGER stop_recovery");
    var outcomes=await Task.WhenAll(Enumerable.Range(0,3).Select(_=>Task.Run(()=>{
        using var other=new Store(path);
        return other.RecoverUnsubmitted(active,user,snapshot);
    })));
    Check(outcomes.Sum()==1&&outcomes.Count(n=>n==1)==1&&!db.NativePosts(user).Contains(interrupted)&&
        !db.PartCoverage(user).Contains((72L,41)),"并发核对只释放同一条一次");
}finally{
    SqliteConnection.ClearAllPools();
    foreach(var suffix in new[]{"","-wal","-shm"})File.Delete(path+suffix);
    if(!Directory.EnumerateFileSystemEntries(root).Any())Directory.Delete(root);
}

sealed class DirectoryFixture:HttpMessageHandler {
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct){
        if(request.Method!=HttpMethod.Get)throw new Exception("回执核查不得发起写请求。");
        var season=new{id=72,mid=99,title="全12集【星港】【简中字幕】周三更新",epCount=1,state=0};
        var section=new{id=73,mid=99,seasonId=72,epCount=1,state=0};
        var episodes=new[]{new{aid=1}};
        object data=request.RequestUri!.AbsolutePath switch{
            "/x/web-interface/nav"=>new{isLogin=true,mid=99,uname="本地测试"},
            "/x/web/archives"=>new{page=new{count=1},arc_audits=new[]{new{Archive=new{
                aid=1,bvid="BV0000000001",mid=99,title="第1话『星港』【简中字幕】",state=0}}}},
            "/x2/creative/web/seasons"=>new{total=1,seasons=new[]{new{season}}},
            "/x2/creative/web/season"=>new{season,sections=new[]{new{section,episodes}}},
            _=>throw new Exception("意外请求")
        };
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){
            Content=new StringContent(JsonSerializer.Serialize(new{code=0,data}))});
    }
}
