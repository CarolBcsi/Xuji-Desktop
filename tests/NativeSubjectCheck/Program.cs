using Microsoft.Data.Sqlite;
using Xuji.Core;

if(!Path.GetTempPath().StartsWith(@"E:\",StringComparison.OrdinalIgnoreCase))
    throw new InvalidOperationException("请指定 E 盘隔离测试目录。");
var root=Directory.CreateTempSubdirectory("Xuji-Subject-");
RuntimePaths.TestDirectory=root.FullName;
int checks=0;
void Check(bool ok,string name){
    if(!ok)throw new Exception(name);
    Console.WriteLine($"PASS {++checks} {name}");
}
try{
    var a=new BangumiEntry(401,"星港","星港",3,2026);
    var b=new BangumiEntry(402,"星港第二季","星港第二季",5,2026);
    var c=new BangumiEntry(403,"夏日假期","夏日假期",6,2026);
    var d=new BangumiEntry(404,"冬日旅行","冬日旅行",1,2026);
    string first,other;
    NativePost accepted;
    using(var db=new Store(RuntimePaths.Database)){
        db.SaveBangumiCalendar([a,b,c,d]);
        string Track(BangumiEntry entry,string id){
            var show=db.TrackBangumi(entry);
            db.UpsertLibraryShow(show,entry.Name,entry.Name,[],id);
            db.SetPermission(show,"download",true);
            db.SetPermission(show,"upload",true);
            return show;
        }
        first=Track(a,"721");
        other=Track(c,"722");
        var unposted=Track(d,"723");
        db.UnbindBangumi(unposted);
        db.BindBangumi(unposted,404);
        Check(db.NativeSubjectsFor(99).Count==3,"未投稿作品解绑重绑不依赖任何回执表");
        NativePost Fixture(long uid,long season,string title,long aid,char key){
            var receipt=new NativePost(uid,season,1,title,new string(key,64),0,"","传输中",DateTimeOffset.UtcNow);
            db.ClaimPost(receipt);
            return db.AdvancePost(receipt,"已受理",aid,$"BV{aid:D10}");
        }
        accepted=Fixture(99,721,"第1话【星港】",11,'a');
        var stillCurrent=Fixture(99,722,"第1话【夏日假期】",12,'b');
        Fixture(100,721,"第1话【星港】",13,'a');
        Check(db.NativeSubjectsFor(99)[first]==401&&db.NativeSubjectsFor(100)[first]==401,
            "未改绑的原有回执及跨账号相同摘要均有效");
        var now=DateTimeOffset.UtcNow;
        var old=NativeAutoSlot.Arm(db,99,null,true,now);
        db.UnbindBangumi(first);
        db.BindBangumi(first,402);
        Check(db.BangumiFor(first)==402&&db.BoundSubjects()[first]==402,"追番仍使用用户新选的条目");
        Check(!db.NativeSubjectsFor(99).ContainsKey(first)&&!db.NativeSubjectsFor(100).ContainsKey(first),
            "新旧作品同集号不混用，两个有既往回执的账号分别阻断");
        Check(db.NativeSubjectsFor(101)[first]==402&&db.NativeSubjectsFor(0).Count==0,
            "未关联历史回执的账号独立，未登录不映射");
        Check(!old.SameScope(db,99,now),"过期授权不能在改绑后继续使用");
        var grant=NativeAutoSlot.Arm(db,99,null,true,now);
        Check(NativeAutoSlot.Preview(db,99).SetEquals(grant.Approved)&&NativeAutoSlot.Preview(db,101).Any(x=>x.Show==first),
            "全流程预览与授权按相同账号核对，不影响其他账号");
        Check(!grant.HasCollection(721)&&grant.HasCollection(722)&&grant.HasCollection(723)&&grant.SameScope(db,99,now),
            "只隔离冲突合集，其他作品与账号可照常排队");
        Check(db.NativePosts(99).Contains(accepted)&&db.NativePosts(99).Contains(stillCurrent)&&
            db.Shows().Single(s=>s.Id==first).Upload,"不删除历史稿、不改权限和回执");
    }
    using(var db=new Store(RuntimePaths.Database)){
        Check(!db.NativeSubjectsFor(99).ContainsKey(first)&&db.NativeSubjectsFor(99)[other]==403,
            "重新打开工作区仍保留原投稿归属");
        db.UnbindBangumi(first);
        db.BindBangumi(first,402);
        Check(!db.NativeSubjectsFor(99).ContainsKey(first),"重复绑定错误条目不覆盖原证据");
        db.UnbindBangumi(first);
        db.BindBangumi(first,401);
        Check(db.NativeSubjectsFor(99)[first]==401&&db.NativeSubjectsFor(100)[first]==401&&db.NativePosts(99).Contains(accepted),
            "恢复原绑定自动恢复正确的同集关联");
        db.UnbindBangumi(first);
        db.BindBangumi(first,402);
        db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));
        db.StartDrill();
        var now=DateTimeOffset.UtcNow;
        var flow=NativeAutoSlot.Arm(db,99,null,true,now,continuous:true);
        Check(flow.SameScope(db,99,now)&&!flow.HasCollection(721)&&flow.HasCollection(722),
            "连续流程也只排当前账号无冲突的作品");
        try{db.UnbindBangumi(other);throw new Exception("运行中改绑");}
        catch(InvalidOperationException){Check(db.BangumiFor(other)==403&&flow.SameScope(db,99,now),
            "运行中解绑被拒，既有授权和映射无变化");}
        flow.Cancel();
    }
}finally{
    SqliteConnection.ClearAllPools();
    root.Delete(true);
}
