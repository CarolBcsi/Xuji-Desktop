using System.Text.Json;
using Xuji.Core;

public static class ShelfPauseTests {
    public static Task Run(string temp,Action<bool,string> check){
        var root=Directory.CreateDirectory(Path.Combine(temp,"shelf-pause-"+Guid.NewGuid().ToString("N"))).FullName;
        var path=Path.Combine(root,"offline.db");
        using var db=new Store(path);
        const string line="简中";
        var tomorrow=DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).AddDays(1);
        var at=new DateTimeOffset(tomorrow.Year,tomorrow.Month,tomorrow.Day,11,30,0,tomorrow.Offset);
        void Test(bool ok,string label)=>check(ok,"多源暂停 · "+label);
        string FileFor(SourceCandidate hit)=>Path.Combine(root,hit.Show+".json");
        void Write(SourceCandidate hit,params int[] episodes)=>File.WriteAllText(FileFor(hit),JsonSerializer.Serialize(new{
            source=hit.Source,work=hit.Link,title=hit.Title,season=hit.Season,lines=new[]{new{name=line,episodes}}
        }));
        string Preview(SourceCandidate hit)=>Store.PackDigest(db.PreviewPack(hit,FileFor(hit),line,0));
        SourceCandidate Seed(string show,string title){
            db.UpsertLibraryShow(show,title,title,[],"");
            db.SetPermission(show,"tracking",true);
            db.ImportSourcePage("FSDM",show,1,JsonSerializer.Serialize(new[]{new{title,link="https://example.invalid/detail/"+show}}));
            db.BindSource(db.SourceCandidates(show,1).Single(),true);
            var hit=db.SourceCandidates(show,1).Single();
            Write(hit,1);
            db.ApplyPack(hit,FileFor(hit),line,0,Preview(hit));
            return hit;
        }
        var a=Seed("PlanA","星河");
        var b=Seed("PlanB","月海");
        var original=db.SourceRoutes(a.Show,1).Single();
        db.StartOffline(db.Control().Generation,false);
        var generation=db.Control().Generation;
        long Arm(SourceCandidate hit)=>db.ArmShelf(hit,FileFor(hit),line,0,0,11,30,generation,Preview(hit));
        var first=Arm(a);
        var second=Arm(b);
        ShelfSchedule Plan(long id)=>db.ShelfSchedules().Single(x=>x.Id==id);
        int[] Episodes(SourceCandidate hit)=>db.SourceRoutes(hit.Show,1).Select(r=>r.Episode).ToArray();
        Write(a,1,2);
        Write(b,1,2);
        // A paused plan must not consume its slot or interpret an unreadable file as changed evidence.
        using(File.Open(FileFor(a),FileMode.Open,FileAccess.Read,FileShare.None)){
            db.SetScopePaused("preparation","",true);
            Test(!db.PollShelf(at,generation)&&Plan(first).Last==null&&Plan(second).Last==null&&
                Episodes(b).SequenceEqual([1]),"准备暂停时两个计划都保留当天执行点");
            db.SetScopePaused("show",a.Show,true);
            db.SetScopePaused("preparation","",false);
            Test(db.PollShelf(at,generation)&&Plan(second).Last==at&&Episodes(b).SequenceEqual([1,2]),
                "队首单番暂停不阻塞同一时刻的另一番");
            Test(!db.PollShelf(at.AddMinutes(1),generation)&&Plan(first) is {State:"等待",Last:null}&&
                db.SourceRoutes(a.Show,1).Single()==original,"独占中的快照不触发复核，暂停计划保留原线路");
        }
        db.SetScopePaused("show",a.Show,false);
        Test(db.PollShelf(at.AddHours(1),generation)&&Plan(first).Last==at&&Episodes(a).SequenceEqual([1,2])&&
            db.SourceRoutes(a.Show,1).First()==original,"同日解除后执行原时段并保留已核准集");
        Write(a,1,2,3);
        Test(!db.PollShelf(at.AddHours(2),generation)&&Episodes(a).SequenceEqual([1,2]),"同日不能再次读取新文件");
        db.SetScopePaused("preparation","",true);
        Test(!db.PollShelf(at.AddDays(1),generation),"暂停跨日不执行");
        db.SetScopePaused("preparation","",false);
        Test(!db.PollShelf(at.AddDays(2).AddMinutes(-1),generation)&&Plan(first).Last==at,
            "隔日解除不补读昨天");
        using(var other=new Store(path)){
            other.SetPermission(a.Show,"tracking",false);
            Test(Plan(first).State=="已失效"&&Plan(second).State=="等待","撤销追踪立即失效且不影响另一番");
            other.SetPermission(a.Show,"tracking",true);
        }
        Test(Plan(first).State=="已失效"&&db.PollShelf(at.AddDays(2),generation)&&Plan(second).Last==at.AddDays(2)&&
            !db.PollShelf(at.AddDays(2),generation)&&Episodes(a).SequenceEqual([1,2]),
            "同代次重新启用追踪不复活已撤销的文件观察授权");
        var fresh=Arm(a);
        Test(fresh!=first&&db.PollShelf(at.AddDays(2),generation)&&Episodes(a).SequenceEqual([1,2,3])&&
            Plan(first).State=="已失效"&&db.Inbox().Count==0&&db.Intakes().Count==0&&db.Submissions().Count==0,
            "须重新预览确认新计划才能更新且不触发收件和投稿");
        db.Stop();
        return Task.CompletedTask;
    }
}
