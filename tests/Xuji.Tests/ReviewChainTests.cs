using Xuji.Core;

public static class ReviewChainTests {
    public static void Run(Action<bool,string> check){
        var file=Path.Combine(Path.GetTempPath(),"xuji-review-chain-"+Guid.NewGuid().ToString("N"),"store.db");
        using var db=new Store(file);
        const string show="ChainShow",account="xuji-offline-media";
        var clock=DateTimeOffset.UtcNow.AddMinutes(-1);
        void Scan(DateTimeOffset at){
            SiteDetail d=new(show,"轮信息",2,"日本",3,"ok",[1,2,3,4,5,6,7],[],[],[],[]);
            db.RecordScan(new("site","main",at,[1,2,3,4,5,6,7],[d]),at);
        }
        Scan(clock);db.ConfirmDiscovery("site",show,2,clock);
        foreach(var k in new[]{"tracking","download","upload"})db.SetPermission(show,k,true);
        db.StartDrill();
        static bool Refused(Action work){
            try{work();return false;}catch(InvalidOperationException){return true;}
        }
        long aid=4000;
        ReviewEvidence New(int ep,string recipe="初稿",ReviewEvidence? prior=null){
            var attempt=db.BeginOfflineSubmission(account,show,2,ep,"v"+(++aid),db.Control().Generation).Attempt;
            db.AcceptOfflineReceipt(attempt,aid,"BV"+aid.ToString("D10"),clock);
            return new(db.Submissions().Single(x=>x.Attempt==attempt),-2,"标题不符",recipe,true,true,prior?.Receipt.Attempt??"");
        }
        ReviewEvidence Exhaust(int ep){
            var item=New(ep);db.RecordReview(item);
            foreach(var recipe in new[]{"短版","历史约一小时","历史最长档"}){
                item=New(ep,recipe,item);
                db.RecordReview(item);
            }
            return item;
        }
        void Chain(bool ok,string label)=>check(ok,"07-42 链 "+label);
        void Restore(bool ok,string label)=>check(ok,"07-44 恢复 "+label);
        var initial=New(1);
        Chain(db.RecordReview(initial).Failures==0,"初稿不占修订次数");
        var first=New(1,"短版",initial);
        Chain(!db.ReviewQueue().Any(),"已有更新回执未核对，不复活上一版");
        Chain(Refused(()=>db.RecordReview(first with{RevisionOf=""})),"不能借重选初稿绕开修订链");
        Chain(db.RecordReview(first).Failures==1,"短版明确终局计一次");
        Chain(Refused(()=>db.RecordReview(first with{Recipe="历史最长档"})),"同次尝试不改配方");
        var hour=New(1,"历史约一小时",first);
        Chain(Refused(()=>db.RecordReview(hour with{RevisionOf=initial.Receipt.Attempt})),"跳过上一版的分叉不入账");
        Chain(db.RecordReview(hour with{Terminal=false}).Failures==1,"仅受理、未确认终局不计");
        Chain(db.RecordReview(hour with{Reason="标题不符，网络异常"}).Failures==1,"网络异常不计");
        Chain(db.RecordReview(hour).Failures==2,"同一回执澄清后仅计一次");
        var longest=New(1,"历史最长档",hour);
        Chain(db.RecordReview(longest with{State=null,Terminal=false}).Failures==2,"最长档在审不剔除");
        Chain(!db.RecordReview(hour with{State=null,Terminal=false}).Candidate&&
              db.RecordReview(longest).Failures==0,"前序终局改为未知，旧链失去证明");
        Chain(!db.RecordReview(hour).Block&&!db.IsReviewBlocked(show,2,1),"迟到的上一版不触发弃投");
        Chain(db.RecordReview(longest) is {Failures:3,Block:true}&&db.IsReviewBlocked(show,2,1),"同集连续三次终局仅弃本集");
        int n=db.ReviewHistory().Count;
        Chain(db.RecordReview(longest).Failures==3&&db.ReviewHistory().Count==n&&db.ReviewBlocks().Count==1,"终局重复通知不追加弃投记录");
        var other=Exhaust(2);
        var target=db.ReviewBlocks().Single(x=>x.Episode==1);
        Restore(Refused(()=>db.RestoreReviewEpisode(target with{At="changed"})),"过期单集确认不生效");
        db.SetPermission(show,"upload",false);
        var permissions=db.Shows().Single();
        db.RestoreReviewEpisode(target);
        Restore(db.Shows().Single()==permissions&&!db.IsReviewBlocked(show,2,1)&&db.IsReviewBlocked(show,2,2),"只解除所选集，不改任何权限");
        Restore(db.ReviewHistory().All(x=>x.Archived==(x.Evidence.Receipt.Episode==1))&&db.ReviewReceipts().Contains(other.Receipt),"其他集回执及历史保持");
        Restore(Refused(()=>db.RecordReview(longest))&&Refused(()=>db.RestoreReviewEpisode(target)),"旧回执和过期恢复按钮均失效");
        Restore(!db.DiscoveryQueue(DateTimeOffset.UtcNow).Any(x=>x.Episode==1),"恢复前的差集证据不能直接领取");
        using(var again=new Store(file))Restore(again.ReviewRestores().Single().Contains("S2E1")&&again.ReviewHistory().Count>n,"重开保留原始历史和人工恢复记录");
        System.Threading.Thread.Sleep(10);
        Scan(DateTimeOffset.UtcNow);
        var gap=db.DiscoveryQueue(DateTimeOffset.UtcNow).Single(x=>x.Episode==1);
        Restore(db.CheckArrival(gap).Gap==gap,"重新盘点后允许已授权缺集重新收件");
        db.SetPermission(show,"upload",true);
        var fresh=New(1);
        Restore(Refused(()=>db.RecordReview(fresh with{RevisionOf=longest.Receipt.Attempt}))&&db.RecordReview(fresh).Failures==0,"新轮不承接已归档次数");
        var published=New(4) with{State=0,Reason="公开"};
        db.RecordReview(published);
        var pending=New(5) with{State=null,Terminal=false};
        db.RecordReview(pending);
        var intent=db.BeginOfflineSubmission(account,show,2,6,"待回查",db.Control().Generation);
        db.MarkSubmissionUnknown(intent.Attempt);
        var expected=db.ReviewBlocks();
        Exhaust(3);
        Restore(Refused(()=>db.RestoreReview(show,expected)),"整番确认范围已变化，旧确认不得清空新记录");
        Exhaust(7);
        Restore(Refused(()=>db.RestoreReviewEpisode(db.ReviewBlocks().First(x=>x.Episode==3)))&&db.IsReviewBlocked(show),"单集操作不绕过整番停用");
        db.RestoreReview(show,db.ReviewBlocks());
        Restore(db.Shows().Single() is {Tracking:true,Download:false,Upload:false}&&db.DiscoveryQueue(DateTimeOffset.UtcNow).Count==0,"整番恢复只开追踪");
        db.SetPermission(show,"download",true);
        System.Threading.Thread.Sleep(10);
        Scan(DateTimeOffset.UtcNow);
        Restore(db.DiscoveryQueue(DateTimeOffset.UtcNow).Select(x=>x.Episode).Order().SequenceEqual([2,3,7]),"仅释放弃集；初稿、公开、在审与未决继续保护");
        db.Stop();
    }
}

