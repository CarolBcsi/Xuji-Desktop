using System.Text.Json;
using Xuji.Core;

static class TrafficReturnTests {
    internal static void Run(Store db,string database,DirectoryVideo publicVideo,NativeArchiveReadback old,
        NativeArchiveReadback replacement,Action<bool,string> check){
        const string title="光影实验室";
        CreatorDirectory Snapshot(DirectoryVideo video,bool member=true)=>new(DateTimeOffset.UtcNow,[video],
            [new(71,title,0,member?1:0,member?[video.Aid]:[],true)],1);
        long uid=130;
        foreach(string scenario in new[]{"return","lock","ordinary","complaint","appeal","account-ban","sexual","missing-proof","manual"}){
            uid++;
            var grant=NativeAutoSlot.Arm(db,uid,null,true,DateTimeOffset.UtcNow,true);
            if(scenario=="manual")db.SetManualUploadQueueItem(uid,"71",2,true,0);
            var orig=new NativePost(uid,71,2,publicVideo.Title,new string('A',64),0,"","传输中",DateTimeOffset.UtcNow);
            db.ClaimPost(orig);
            var post=db.AdvancePost(db.AdvancePost(orig,"已受理",publicVideo.Aid,publicVideo.Bvid),"已公开入集并核序");
            var view=Snapshot(publicVideo);
            db.ObserveReviews(uid,view);
            var path=Path.Combine(MediaLibraryPaths.PrepareFolder(NativeReviewMedia.OutputFolder(uid)),"first.mp4");
            File.WriteAllText(path,"fixture-only");
            db.SaveRevision(db.NativeReviews(uid).Single(),new(path,new string('B',64),null!){
                Source="原片.mp4",SourceWidth=1920,SourceHeight=1080},new string('D',64));
            var draft=db.NativeReviews(uid).Single();
            var staged=db.ReserveTrafficEdit(draft,old with{Uid=uid},replacement.Duration!.Value,view,grant);
            int state=scenario=="return"?-2:-4;
            string status=state==-2?"退回仅自见":"已锁定";
            string extra=scenario=="ordinary"?"露点":"";
            var negative=publicVideo with{State=state,Reason=status+" · "+(extra==""?"稿件中发现问题。":extra)};
            NativeArchiveReadback Read(object auditing,string explanation="")=>NativeCreator.ParseOwnArchive(
                JsonSerializer.SerializeToElement(new{
                    archive=new{mid=uid,aid=post.Aid,bvid=post.Bvid,title=post.Title,state,state_desc=status,
                        is_auditing=auditing,is_review=0,copyright=1,reject_reason=explanation,duration=replacement.Duration},
                    videos=new[]{new{cid=replacement.Cid}}
                }),uid,post);
            var terminal=Read(0,extra);
            if(scenario=="missing-proof"){
                var noProof=db.RecordTrafficOutcome(staged,NativeEditOutcome.Submitted);
                check(db.CheckTrafficEdit(noProof,Snapshot(negative),terminal)==noProof&&!noProof.CanEdit,
                    "仅受理时间和时长不构成已核实的编辑历史");
                continue;
            }
            var sent=db.BeginOriginalEdit(post,staged,replacement.Cid!.Value,old.Cid);
            var pending=db.FinishOriginalEdit(sent,NativeEditOutcome.Submitted);
            check(terminal.Pending&&!terminal.ReviewPending&&Read(1).ReviewPending&&Read("1").ReviewPending&&
                !db.MatchOriginalEdit(post,pending,Read(1))&&!db.MatchOriginalEdit(post,pending,terminal with{Cid=old.Cid}),
                scenario+" · 非公开和明确在审可区分，旧 CID 不释放占位");
            check(db.MatchOriginalEdit(post,pending,scenario=="lock"?terminal:replacement with{Uid=uid}),
                scenario+" · 精确核实同稿新 CID");
            var returned=Snapshot(negative,scenario!="lock");
            db.ObserveReviews(uid,returned);
            var row=db.NativeReviews(uid).Single();
            check(row.Edit is {Phase:NativeTrafficEdit.Waiting}&&!row.CanEdit&&Store.TrafficReturnCandidate(row,returned,DateTimeOffset.UtcNow)&&
                !Store.TrafficDirectoryMatches(row,returned,DateTimeOffset.UtcNow,true),scenario+" · 仅允许定点读取，不开放原公开稿件通道");
            using var reopened=new Store(database);
            if(scenario=="return"){
                var outcome=reopened.NativeReviews(uid).Single();
                foreach(var bad in new[]{Read(1),Read("未知"),terminal with{State=-30},terminal with{Status="未知状态"},
                    terminal with{Uid=uid+1},terminal with{Aid=77},terminal with{Bvid="BV0000000001"},
                    terminal with{Title="另一集"},terminal with{Cid=old.Cid},terminal with{Cid=0},
                    terminal with{Cid=1900},terminal with{Parts=2},terminal with{Duration=old.Duration},
                    terminal with{Explanation="审核中"},terminal with{Explanation="与当前目录不符"}})
                    check(reopened.CheckTrafficEdit(outcome,returned,bad)==row&&!row.CanSubmitRevision,"错误单稿或待审保留占位");
                var duplicate=negative with{Aid=99,Bvid="BV0000000099"};
                var foreign=new DirectoryVideo(97,"BV0000000097","第2话【光影实验室】",0,"开放浏览");
                foreach(var bad in new[]{Snapshot(negative with{State=-30}),Snapshot(negative with{Reason="未知"}),
                    Snapshot(negative with{Reason="退回仅自见 · 权利人投诉"}),Snapshot(negative with{Reason="退回仅自见 · 色情"}),
                    returned with{Captured=row.Edit!.Started.AddMinutes(-1)},returned with{Videos=[negative,duplicate]},
                    returned with{Seasons=[new(72,title,0,1,[post.Aid],true)]},
                    returned with{Videos=[negative,foreign],Seasons=[new(71,title,0,2,[post.Aid,97],true)]}})
                    check(!Store.TrafficReturnCandidate(row,bad,DateTimeOffset.UtcNow),"无效、冲突或受限目录不启动补档");
                db.SetPermission("test","upload",false);
                check(reopened.CheckTrafficEdit(row,returned,terminal)==row,"用户关闭投稿授权不重排");
                db.SetPermission("test","upload",true);
            }
            if(scenario=="manual"){
                check(reopened.CheckTrafficEdit(row,returned,terminal)==row,"已手动移出不重排");
                continue;
            }
            var detail=scenario switch{
                "complaint"=>Read(0,"权利人投诉"),"appeal"=>Read(0,"权利人申诉"),
                "account-ban"=>Read(0,"账号限制投稿"),"sexual"=>Read(0,"涉及色情"),_=>terminal
            };
            var next=reopened.CheckTrafficEdit(row,returned,detail);
            reopened.ObserveReviews(uid,returned);
            var after=reopened.NativeReviews(uid).Single();
            if(scenario is "complaint" or "appeal" or "account-ban" or "sexual"){
                check(!next.CanEdit&&!after.CanEdit&&!Store.TrafficReturnCandidate(after,returned,DateTimeOffset.UtcNow)&&
                    (scenario=="sexual"?after.Action==NativeReview.SexualHold:after.Reason.Contains(detail.Explanation)),
                    scenario+" · 单稿明确限制不会被目录简写冲掉");
            }else{
                check(next==after&&after.Action==NativeReview.Repair&&after.Edit==null&&after.PendingEdit==null&&
                    after.Passed&&after.CanSubmitRevision&&after.Output==""&&after.Digest==""&&after.Input==null&&
                    after.Attempt==0&&after.Tail=="快速上传.mp4"&&reopened.NativePosts(uid).Single()==post&&
                    Store.AutomaticReview(after,returned)&&reopened.ReviewScope(uid,grant,returned,false).Contains((71L,2)),
                    scenario+" · 新 CID 退回回到短版补档，不重复计次或覆盖原始摘要");
                reopened.CheckTrafficEdit(row,returned,detail);
                check(reopened.NativeReviews(uid).Single()==after,"旧回读不能再次触发或覆盖补档");
            }
        }
    }
}
