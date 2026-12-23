using Xuji.Core;

public static class CaptureDeltaTests {
    public static void Run(string temp,Action<bool,string> check){
        var dir=Directory.CreateDirectory(Path.Combine(temp,"delta-"+Guid.NewGuid().ToString("N"))).FullName;
        var path=Path.Combine(dir,"captures.db");
        using var db=new Store(path);
        using var late=new Store(path);
        const string uid="301",other="302",pending="跨轮待核实";
        var stamp=DateTimeOffset.UtcNow.AddMinutes(-2);
        static CaptureVideo Video(int n)=>new(n,$"BV{n:D10}","site1",1,n,"71","public");
        var one=Video(1);var two=Video(2);var three=Video(3);var four=Video(4);
        static bool Blocked(Action act){
            try{act();return false;}catch(InvalidOperationException){return true;}
        }
        CaptureSession Pages(string account,params CaptureVideo[] videos){
            stamp=stamp.AddSeconds(1);
            return db.SaveCapturePage(db.BeginCapture(account,1),new(account,stamp,1,1,videos.Length,videos));
        }
        CaptureSession Finish(CaptureSession session,params long[] members){
            var v=session.Pages.Single().Videos.First();
            return db.SaveCaptureCollection(session,new(session.Account,stamp,v.Collection,v.SiteId,v.Season,members.Length,members));
        }
        string Verdict(string account,CaptureVideo v)=>db.CheckCapturedDraft(account,v.SiteId,v.Collection,v.Season,v.Episode).Verdict;
        static bool Match(CaptureDelta d,CaptureVideo v,string kind,bool manual)=>
            d.Kind==kind&&d.Manual==manual&&d.SiteId==v.SiteId&&d.Season==v.Season&&
            d.Episode==v.Episode&&d.Aid==v.Aid&&d.Bvid==v.Bvid;

        var first=Finish(Pages(uid,one,two,three),3,1,2);
        var foreign=Video(90) with{Episode=1};
        Finish(Pages(other,foreign),90);
        check(db.CaptureOverview(uid).Changes.Length==0&&db.CaptureOverview(other).Changes.Length==0&&
            Verdict(other,foreign)=="已有公开稿","05-27 first rounds do not compare across UIDs");

        var second=Pages(uid,three,one,four);
        var partial=db.CaptureOverview(uid);
        check(!partial.Assessment.Complete&&partial.Changes.Length==0&&partial.Rows.Length==0&&
            Blocked(()=>Verdict(uid,two)),"05-27 new pages cannot borrow prior members or establish missing videos");
        check(Blocked(()=>late.SaveCaptureCollection(first,first.Collections.Single(),true))&&
            Blocked(()=>late.SaveCapturePage(first,first.Pages.Single(),true))&&
            db.CaptureOverview(uid).Session.Revision==second.Revision,
            "05-27 late old page and member callbacks cannot affect this comparison");
        Finish(second,3);
        var view=db.CaptureOverview(uid);
        check(view.Assessment.Complete&&view.Changes.Length==3&&
            view.Changes.Any(x=>Match(x,one,"移出合集",false))&&view.Changes.Any(x=>Match(x,two,"稿件缺失",true))&&
            view.Changes.Any(x=>Match(x,four,"新增稿件",false)),
            "05-27 separate removal, missing video and new video; unchanged identity never listed");
        check(view.Rows.Single(r=>r.Aid==1) is {Current:null,Action:"公开未入集"}&&
            view.Rows.Single(r=>r.Aid==3).Current==1&&view.Rows.All(r=>r.Aid!=2)&&
            Verdict(uid,one)=="已有公开稿"&&Verdict(uid,two)==pending&&Verdict(uid,three)=="已有公开稿",
            "05-27 current membership only; missing video requires verification, never inferred deletion");
        using(var reopened=new Store(path)){
            var again=reopened.CaptureOverview(uid);
            check(again.Changes.Length==3&&again.Changes.All(d=>view.Changes.Contains(d))&&
                reopened.CheckCapturedDraft(uid,"site1","71",1,2).Verdict==pending,
                "05-27 restart retains exact comparison and unresolved draft guard");
        }
        Finish(Pages(other,foreign),90);
        check(db.CaptureOverview(other).Changes.Length==0&&Verdict(other,foreign)=="已有公开稿"&&
            db.CaptureOverview(uid).Changes.Length==3,"05-27 interleaved accounts use their own preceding rounds");
        Finish(Pages(uid,one,three,four),3,1);
        var restored=db.CaptureOverview(uid);
        check(restored.Changes.Length==1&&Match(restored.Changes[0],one,"加入合集",false)&&
            restored.Rows.Single(x=>x.Aid==1).Current==2,"05-27 rejoining is not a new video or replay of older differences");
        Finish(Pages(uid,four,three,one),3,1);
        check(db.CaptureOverview(uid).Changes.Length==0,"05-27 reshuffled page order alone is not a difference");

        Finish(Pages(uid,one,three,four),1,3);
        var reordered=db.CaptureOverview(uid).Changes;
        check(reordered.Length==2&&reordered.Any(d=>Match(d,one,"顺序变化",false))&&
            reordered.Any(d=>Match(d,three,"顺序变化",false)),"05-27 membership order distinguished from removal");
        Finish(Pages(uid,one,three,four with{State="review"}),1,3);
        var state=db.CaptureOverview(uid).Changes;
        check(state.Length==1&&Match(state[0],four,"状态变化",false)&&Verdict(uid,four)=="已有处理中稿件",
            "05-27 state-only change is not identity drift");

        // Test one identity change per account so unrelated incident rows cannot satisfy the assertions.
        void Conflict(string account,CaptureVideo changed,string message){
            Finish(Pages(account,one),1);
            Finish(Pages(account,changed),changed.Aid);
            var now=db.CaptureOverview(account);
            // Collection-only conflicts share the exact same displayed identity.
            int count=changed==(one with{Collection=changed.Collection})?1:2;
            check(now.Assessment.Complete&&now.Changes.Length==count&&
                now.Changes.Any(d=>Match(d,one,"身份冲突",true))&&now.Changes.Any(d=>Match(d,changed,"身份冲突",true))&&
                Verdict(account,one)==pending&&Verdict(account,changed)==pending,"05-27 "+message);
        }
        Conflict("311",Video(11) with{Episode=1},"same episode, both identifiers replaced");
        Conflict("312",one with{Bvid=Video(12).Bvid},"same AID, changed BVID");
        Conflict("313",one with{Aid=13},"same BVID, changed AID");
        Conflict("314",one with{Episode=4},"same video moved to another episode blocks both episodes");
        Conflict("315",one with{Season=2,Collection="72"},"same video moved to another season blocks both seasons");

        Conflict("316",one with{SiteId="site2",Collection="73"},"same video moved to another site");
        Conflict("317",one with{Collection="74"},"same video moved to another collection");
        Finish(Pages("318",one,two),1,2);
        stamp=stamp.AddSeconds(-3);
        Finish(Pages("318",one),1);
        var reversed=db.CaptureOverview("318");
        check(reversed.Assessment.Complete&&reversed.Changes.Length==0,
            "05-27 reverse chronology cannot establish loss from later observations");

        Pages(uid,one,three);
        Finish(Pages(uid,one),1);
        var gap=db.CaptureOverview(uid);
        check(gap.Assessment.Complete&&gap.Changes.Length==0,
            "05-27 comparison never bridges an incomplete immediate predecessor");
        var completed=Finish(Pages(uid,one,two),1,2);
        var bad=Path.Combine(dir,"invalid.csv");
        File.WriteAllText(bad,"invalid fixture");
        var failed=db.ImportCaptureFiles(completed,[bad],false,true).View;
        check(!failed.Assessment.Complete&&failed.Blocked==1&&failed.Changes.Length==0&&Blocked(()=>Verdict(uid,one)),
            "05-27 failed replacement blocks comparisons even when all old rows remain");
        Finish(Pages(uid,one),1);
        check(db.CaptureOverview(uid).Changes.Length==0,"05-27 unresolved import cannot supply previous-round evidence");
        check(db.Control().Intent=="stopped"&&!db.Submissions().Any()&&!db.Transfers().Any(),
            "05-27 comparison never starts a queue or submits a video");
    }
}
