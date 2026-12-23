using Xuji.Core;

public static class ReviewTests {
    public static void Run(string folder,Action<bool,string> check){
        var file=Path.Combine(folder,"review-"+Guid.NewGuid()+".db");
        using var s=new Store(file);
        const string id="review1";
        s.UpsertLibraryShow(id,"测试番","",[],"");
        foreach(var flag in new[]{"tracking","download","upload"})s.SetPermission(id,flag,true);
        s.StartDrill();
        long aid=900;
        SubmissionRow Receipt(int episode){
            aid++;
            var attempt=s.BeginOfflineSubmission("xuji-offline-media",id,1,episode,"v"+aid,s.Control().Generation).Attempt;
            s.AcceptOfflineReceipt(attempt,aid,"BV"+aid.ToString("D10"),DateTimeOffset.UtcNow);
            return s.Submissions().Single(x=>x.Attempt==attempt);
        }
        bool Denied(ReviewEvidence item){
            try{s.RecordReview(item);return false;}catch(InvalidOperationException){return true;}
        }
        var first=new ReviewEvidence(Receipt(10),-2,"标题不符","初版",true,true);
        check(Denied(first with{Receipt=first.Receipt with{Aid=2}}),"07-39 receipt identity");
        foreach(var reason in new[]{"","色情","版权争议","网络异常","额度不足","审核中","未说明原因","标题不符，涉及权利争议","内容不明","标题不符，违规"})
            check(!s.PreviewReview(first with{Reason=reason}).Candidate,"07-39 manual "+reason);
        check(!s.PreviewReview(first with{SourceReady=false}).Candidate&&s.ReviewHistory().Count==0,"07-39 missing source; preview is read-only");
        check(!s.PreviewReview(first with{State=-4}).Candidate,"07-40 unverified lock");
        s.RecordReview(first with{State=0,Reason="公开"});
        check(s.RecordReview(first with{State=-4}).Result.Contains("短版"),"07-40 previously public");
        var other=new ReviewEvidence(Receipt(10),0,"公开","修正",true,true);
        s.RecordReview(other);
        check(!s.RecordReview(first with{State=-4,Reason="标题已变"}).Candidate,"07-40 existing public copy");
        var traffic=new ReviewEvidence(Receipt(9),0,"稿件流量受影响","初版",true,true);
        check(!s.PreviewReview(traffic with{Reason="稿件流量受影响，版权争议"}).Candidate&&
            !s.PreviewReview(traffic with{Reason="稿件流量受影响已解除"}).Candidate&&
            !s.PreviewReview(traffic with{State=-2}).Candidate,"07-41 disputed, resolved or nonpublic");
        check(s.RecordReview(traffic).Traffic&&s.ReviewQueue().Single().Traffic,"07-41 visible separate queue");
        check(!ReviewPolicy.TrafficReady(1,1,false)&&!ReviewPolicy.TrafficReady(0,null,false)&&!ReviewPolicy.TrafficReady(0,1,true)&&ReviewPolicy.TrafficReady(0,1,false),"07-41 priority and known quota");
        for(int i=1;i<=2;i++){
            var next=traffic with{Receipt=Receipt(9),RevisionOf=traffic.Receipt.Attempt};
            var decision=s.RecordReview(next);
            check(decision.Failures==0&&decision.TrafficAttempts==i&&decision.Candidate==(i==1),"07-41 separate cap "+i);
            traffic=next;
        }
        for(int n=1;n<=3;n++){
            var item=new ReviewEvidence(Receipt(n),-50,"简介不符","初版",true,true);
            s.RecordReview(item);
            check(s.ReviewQueue().Any(x=>x.Episode==n&&!x.Traffic),"07-39 candidate "+n);
            var i=0;
            foreach(var recipe in new[]{"短版","历史约一小时","历史最长"}){
                var next=item with{Receipt=Receipt(n),Recipe=recipe,RevisionOf=item.Receipt.Attempt};
                check(s.RecordReview(next with{State=null,Terminal=false}).Failures==i,"07-42 pending does not count");
                check(s.RecordReview(next).Failures==++i,"07-42 actual attempt "+i);
                if(i<3){
                    var count=s.ReviewHistory().Count;
                    check(s.RecordReview(next).Failures==i&&s.ReviewHistory().Count==count,"07-42 idempotent");
                }
                item=next;
            }
            check(s.IsReviewBlocked(id,1,n)&&s.IsReviewBlocked(id)==(n==3),"07-43 different episodes "+n);
        }
        using var reopened=new Store(file);
        check(reopened.ReviewBlocks().Count==4&&reopened.Shows().Single() is {Tracking:false,Download:false,Upload:false},"07-43 persisted show and episode blocks");
        reopened.RestoreReview(id);
        check(s.ReviewHistory().All(x=>x.Archived)&&s.ReviewBlocks().Count==0&&Denied(first)&&
            s.Shows().Single() is {Tracking:true,Download:false,Upload:false},"07-44 restore tracking only; stale receipts retired");
        var a=first.Receipt;var b=other.Receipt;
        check(ReviewPolicy.Cleanup(a,b,a,b,true,true,true).StartsWith("可")&&
            ReviewPolicy.Cleanup(a,b,null,b,true,true,true,true)=="回查通过","07-45 matched pair and readback");
        check(ReviewPolicy.Cleanup(a,b,a,b,true,false,true).StartsWith("跳过")&&
            ReviewPolicy.Cleanup(a,b,a,b,true,true,false).StartsWith("跳过")&&
            ReviewPolicy.Cleanup(a,b,a,b with{Aid=8},true,true,true).StartsWith("跳过")&&
            ReviewPolicy.Cleanup(a,b,a,b,true,true,true,deleteFirst:true).StartsWith("先删例外"),"07-45 reject mismatches and delete-first");
    }
}
