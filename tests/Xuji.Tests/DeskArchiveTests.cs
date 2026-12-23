using Xuji.Core;

public static class DeskArchiveTests {
    public static void Run(string temp,Action<bool,string> check){
        const string show="DeskArchive39",uid="39001";
        void Test(bool ok,string name)=>check(ok,"按季档案 · "+name);
        using var db=new Store(Path.Combine(temp,"desk-archive-"+Guid.NewGuid().ToString("N")+".db"));
        if(Store.InstalledVersion is string version)db.ActivateRelease(version);
        var now=DateTimeOffset.UtcNow.AddMinutes(-3);
        var detail=new SiteDetail(show,"银帆",1,"日本",2,"ok",[1,2,3,4,5,7],[1,2],[],[1],[2]);
        db.RecordScan(new("FSDM","main",now,[1,2,3,4,5,6,7],[detail]),now);
        db.ConfirmDiscovery("FSDM",show,1,now);
        foreach(var permission in new[]{"tracking","download"})db.SetPermission(show,permission,true);
        db.ImportSourcePage("FSDM",show,1,"""[{"title":"银帆","link":"https://fixture.invalid/watch/39"}]""");
        db.BindSource(db.SourceCandidates(show,1).Single(),true);
        var source=db.ImportSourceEpisodes(db.SourceCandidates(show,1).Single(),"""
            <rss version="2.0"><channel><title>银帆</title>
             <item><title>第3话</title><enclosure type="video/mp4" url="https://fixture.invalid/3.mp4"/></item>
             <item><title>第4话</title><enclosure type="video/mp4" url="https://fixture.invalid/4.mp4"/></item>
             <item><title>第5话</title><enclosure type="video/mp4" url="https://fixture.invalid/5.mp4"/></item>
             <item><title>第7话</title><enclosure type="video/mp4" url="https://fixture.invalid/7.mp4"/></item>
            </channel></rss>
            """,true);
        if(source.Status!="ok"||!db.StartOffline(db.Control().Generation,false))
            throw new InvalidOperationException("按季档案夹具未启动。");
        DeskReport Read()=>db.ReadDesk(show,1);
        bool Blocked(DeskReport report,int n){
            try{db.DeskSelection(report,[n],true);return false;}
            catch(InvalidOperationException){return true;}
        }
        var before=Read();
        Test(before.Rows.Select(r=>r.Episode).SequenceEqual([1,2,3,4,5,7])&&
            before.Filter("可镜像").Select(r=>r.Episode).SequenceEqual([3,4,5,7])&&
            before.Metrics.Single(m=>m.Name=="档案公开").Count==0,
            "实有集号不补造第六集，站点标注不替代档案");
        CaptureSession Page(string account,int offset,DateTimeOffset at){
            CaptureVideo Video(int n,string state)=>new(offset+n,$"BV{offset+n:0000000000}",show,1,n,"55",state);
            var session=db.BeginCapture(account,1);
            return db.SaveCapturePage(session,new(account,at,1,1,5,
                [Video(1,"public"),Video(2,"review"),Video(3,"public"),Video(4,"review"),Video(5,"public")]));
        }
        var stamp=now.AddSeconds(20);
        var page=Page(uid,100,stamp);
        var partial=Read();
        Test(partial.Rows.All(r=>r.Review&&!r.CanReceive&&!r.CanMirror)&&Blocked(before,7),
            "未读全合集前阻断原先可选集及旧快照");
        var first=db.SaveCaptureCollection(page,new(uid,stamp,"55",show,1,2,[103,101]));
        var complete=Read();
        DeskRow Episode(int n)=>complete.Rows.Single(r=>r.Episode==n);
        Test(Episode(1) is {Archive:"公开",Membership:"位置不符",Position:"2 → 1"}&&
            Episode(3) is {Archive:"公开",Membership:"位置不符",Position:"1 → 2",CanReceive:false},
            "按同番季档案合并原位置及建议位置，不移动真实成员");
        Test(Episode(4) is {Archive:"在审",Membership:"不适用",Position:"—",CanReceive:false}&&
            Episode(5) is {Archive:"公开",Membership:"公开未入集",Position:"未入 → 3",CanMirror:false}&&
            Blocked(complete,4)&&Blocked(complete,5),
            "在审与公开未入集都不当作可重投缺集");
        Test(complete.Metrics.Single(m=>m.Name=="档案公开") is {Count:3,Highest:5}&&
            complete.Metrics.Single(m=>m.Name=="已入集") is {Count:2,Highest:3}&&
            complete.Filter("可投递").Single().Episode==7&&db.DeskSelection(complete,[7],true).Single().Episode==7,
            "分列公开与已入集统计，保留无稿件的可信新增集");
        db.SaveCaptureCollection(first,new(uid,stamp.AddSeconds(4),"55",show,1,3,[101,103,105]),true);
        var aligned=Read();
        Test(aligned.Filter("全部",5).Single() is {Membership:"顺序一致",Position:"3 → 3"}&&
            aligned.Filter("可镜像").Single().Episode==7&&Blocked(complete,7),
            "合集修订后原选集失效，刷新位置再选");
        db.BeginCapture(uid,1);
        var empty=Read();
        Test(empty.Rows.All(r=>r.Archive=="待核对"&&!r.CanReceive)&&Blocked(aligned,7),
            "另开采集轮次不借用前轮归属和已入集记录");
        var otherTime=stamp.AddSeconds(12);
        var other=Page("39002",200,otherTime);
        db.SaveCaptureCollection(other,new("39002",otherTime,"55",show,1,3,[201,203,205]));
        var ambiguous=Read();
        Test(ambiguous.Rows.All(r=>r.Review&&!r.CanReceive&&!r.CanMirror)&&Blocked(ambiguous,7)&&
            db.CaptureOverview("39002").Assessment.Complete,
            "同番季多账号归属有冲突，不自动采用唯一完整的另一份档案");
        db.Stop();
        Test(!db.Inbox().Any()&&!db.MirrorJobs().Any()&&!db.Intakes().Any()&&!db.Submissions().Any(),
            "只读对照与预选从未登记业务任务");
    }
}
