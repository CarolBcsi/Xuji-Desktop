using Xuji.Core;

internal static class NativeReviewTests {
    internal static void Run(){
        ScopeRevocationRegression();
        var folder=Directory.CreateDirectory(Path.Combine(Path.GetTempPath().StartsWith(@"E:\",StringComparison.OrdinalIgnoreCase)?
            Path.GetTempPath():@"E:\","xuji-review-test-"+Guid.NewGuid().ToString("N"))).FullName;
        RuntimePaths.TestDirectory=folder;
        var data=Path.Combine(folder,"test.db");
        using var db=new Store(data);
        const string show="星港",id="90312";
        db.UpsertLibraryShow(id,show,show,[],"72");
        db.SaveBangumiCalendar([new(100,show,show,3,2026)]);
        db.BindBangumi(id,100);
        foreach(var permission in new[]{"tracking","download","upload"})db.SetPermission(id,permission,true);
        var revisionFolder=Directory.CreateDirectory(NativeReviewMedia.OutputFolder(1)).FullName;
        int number=10;
        void Assert(bool ok,string text){if(!ok)throw new Exception(text);Console.WriteLine("PASS "+text);}
        static bool Blocked(Action act){
            try{act();return false;}catch(Exception e) when(e is InvalidOperationException or InvalidDataException){return true;}
        }
        NativeReview RestoreFixture(NativeReview row){
            // Emulate the result of a separately authorized source check in the
            // isolated database. No platform, file picker or real media involved.
            var restored=row with{Attempt=-1,Passed=false,Action=NativeReview.ReplacedAction,RestartAid=row.Aid,
                Output="",Digest="",Input=null,Edit=null,BeforeRestart=row};
            SetReviewFixture(restored);
            return restored;
        }
        void SetReviewFixture(NativeReview row){
            using var conn=new Microsoft.Data.Sqlite.SqliteConnection("Data Source="+data);
            conn.Open();
            using var update=conn.CreateCommand();
            update.CommandText="UPDATE native_reviews SET record=$r WHERE uid=1 AND aid=$a";
            update.Parameters.AddWithValue("$r",System.Text.Json.JsonSerializer.Serialize(row));
            update.Parameters.AddWithValue("$a",row.Aid);
            if(update.ExecuteNonQuery()!=1)throw new InvalidOperationException();
        }
        NativePost Accept(int episode,NativeReview? previous=null){
            number++;
            var digest=number.ToString("X64");
            if(previous!=null){
                if(previous.RestartAid>0&&!NativeReview.SexualReason(previous.Reason)&&episode==3){
                    var earlier=db.NativeReviews(1).Select(r=>r.BeforeRestart??r)
                        .Single(r=>r.Episode==episode&&r.RestartAid==0&&r.Attempt==previous.Attempt+1);
                    digest=db.PreviousForCleanup(1).Single(p=>p.Aid==earlier.Aid).Sha256;
                }
                string path=Path.Combine(revisionFolder,$"{previous.Aid}-{previous.Action}-{Guid.NewGuid():N}.mp4");
                string raw=Path.Combine(folder,$"original-{episode}.mp4");
                File.WriteAllText(path,"offline output "+number);
                File.WriteAllText(raw,"offline source "+episode);
                db.SaveRevision(previous,new CutResult(path,digest,null!){Source=raw,SourceWidth=1920,SourceHeight=1080},episode.ToString("X64"));
                previous=db.NativeReviews(1).Single(r=>r.Aid==previous.Aid);
            }
            var p=new NativePost(1,72,episode,$"第{episode}话『星港』【简中字幕】",digest,0,"","传输中",DateTimeOffset.UtcNow);
            var link=previous==null?null:db.ReplacementOrigin(previous,db.Shows().Single(),100);
            db.ClaimPost(p,previous);
            var claimed=db.AdvancePost(p,"提交待核");
            return db.AdvancePost(claimed,"已受理",number,"BV"+number.ToString("D10"),previous,link);
        }
        CreatorDirectory Snapshot(NativePost p,int state,string reason="审核退回")=>new(DateTimeOffset.UtcNow,
            [new DirectoryVideo(p.Aid,p.Bvid,p.Title,state,reason)],[new(72,"星港",0,0,[],true)],1);
        NativeReview Observe(NativePost p,int state,string reason="审核退回"){
            var directory=Snapshot(p,state,reason);
            db.ObserveReviews(1,directory);
            db.ObserveReviews(1,directory);
            return db.NativeReviews(1).Single(x=>x.Aid==p.Aid);
        }
        NativeReview Fail(int ep,NativeReview? restart=null){
            var p=Accept(ep,restart);
            var a=Observe(p,-2);
            if(restart!=null)Assert(a.RestartAid==restart.Aid&&a.Attempt==0&&a.Replaces?.OriginalAid==restart.Aid,
                "恢复后从新一轮初审重新计次，保留原稿关联");
            Assert(a.Action==NativeReview.First&&a.Tail=="审核.mp4","第"+ep+"集初审未过，仅一次加长");
            var b=Observe(Accept(ep,a),-2);
            Assert(b.Action==NativeReview.Second&&b.Tail=="新长审核.mp4","第二档");
            var second=Accept(ep,b);
            const string ordinary="退回仅自见 · 稿件中发现问题。";
            Assert(Observe(second,-30).Action=="待回查","第三份已受理不等于退回");
            if(ep==2){
                using var reopen=new Store(data);
                var current=Snapshot(second,-2,ordinary);
                foreach(int otherState in new[]{0,-4,-30}){
                    var clash=current with{Videos=[..current.Videos,new(p.Aid,p.Bvid,p.Title,otherState,ordinary)]};
                    reopen.ObserveReviews(1,clash);
                    var conflicted=reopen.NativeReviews(1).Single(x=>x.Aid==second.Aid);
                    Assert(!conflicted.CanSubmitRevision&&conflicted.Action!=NativeReview.Stop,"历史稿公开、锁定或审核中均不得停投或重投");
                }
                var unknown=current with{Videos=[..current.Videos,new(999,"BV0000000999",p.Title,-2,ordinary)]};
                reopen.ObserveReviews(1,unknown);
                Assert(reopen.NativeReviews(1).Single(x=>x.Aid==second.Aid).Action!="本集停投","同名未知回执不能推断为历史版本");
                foreach(string reason in new[]{"审核退回 · 账号受限","版权争议","请验证","平台异常","禁止投稿","账号安全异常",
                    "权限不足","退回仅自见 · 稿件中发现问题。 账号受限"}){
                    var blocked=Observe(second,-2,reason);
                    Assert(!blocked.CanEdit&&!blocked.CanSubmitRevision&&blocked.Action!=NativeReview.Stop,"不明或限制退回不追加、不计停投");
                }
                var previous=reopen.NativeReviews(1).Single(x=>x.Aid==b.Aid);
                File.Move(previous.Output,previous.Output+".absent");
                var prior=reopen.NativeReviews(1).Single(x=>x.Aid==second.Aid);
                var legacy=prior with{Action=NativeReview.Final,Reason=ordinary,Output=previous.Output,
                    Digest=previous.Digest,Input=previous.Input};
                SetReviewFixture(legacy);
                var permit=NativeAutoSlot.Arm(reopen,1,null,false,DateTimeOffset.UtcNow);
                Assert(!legacy.CanSubmitRevision&&reopen.ManagedRevision(1,permit,current)==null,
                    "旧版最长稿待投不能自动产生第 4 次投稿");
                var pending=second with{Aid=0,Bvid="",Stage="传输中",Updated=DateTimeOffset.UtcNow};
                Assert(Blocked(()=>db.ClaimPost(pending,legacy))&&db.NativePosts(1).Contains(second),
                    "旧队列待投记录也不能直接占用第 4 次传输位置");
                reopen.ObserveReviews(1,current with{Videos=[..current.Videos,new(a.Aid,a.Bvid,a.Title,-2,a.Reason),
                    new(b.Aid,b.Bvid,b.Title,-2,b.Reason)]});
                Assert(reopen.NativeReviews(1).Single(x=>x.Aid==second.Aid).Action==NativeReview.Stop,
                    "旧版已退回三次的最长稿按回执停投，成片被移动不改变次数");
                // Keep the synthetic legacy receipt local to this assertion. The
                // next observation must start from the actual prior review row.
                SetReviewFixture(prior);
                File.Move(previous.Output+".absent",previous.Output);
            }
            if(ep==6)Accept(11);
            var stopped=Observe(second,-2,ep==2?ordinary:"审核退回");
            Assert(stopped.Action==NativeReview.Stop&&stopped.Attempt==2&&!stopped.CanEdit&&!stopped.CanSubmitRevision&&
                stopped.Tail==""&&stopped.Output==""&&stopped.Digest==""&&db.NativePosts(1).Contains(second),
                "同一集累计三次真实退回后停投，重复回查不新增回执");
            return stopped;
        }
        var first=Fail(2);
        var neverApproved=first with{Passed=false,Action=NativeReview.First,Reason="露点",Output="",Digest="",Input=null,Edit=null};
        Assert(NativeReview.SexualReason("露点",false),"未通过稿件的露点原因归入色情停投");
        Assert(!NativeReview.SexualReason("露点",true),"已有通过记录的露点原因不直接停投");
        Assert(NativeReview.SexualReason("色情",true),"明确色情原因始终进入涉色情停投");
        Assert(neverApproved.Observe(-2,"露点").Action==NativeReview.SexualHold,"未通过稿件露点回执进入涉色情停投");
        var publicAfterLock=neverApproved with{Passed=true,Action=NativeReview.Public,Reason="已公开"};
        Assert(publicAfterLock.Observe(-4,"露点").Action==NativeReview.Repair,"已通过稿件露点锁定走短版补档");
        var finalReceipt=first with{Action=NativeReview.Final,Reason="退回仅自见 · 稿件中发现问题。"};
        var finalVideo=new DirectoryVideo(finalReceipt.Aid,finalReceipt.Bvid,finalReceipt.Title,-2,finalReceipt.Reason);
        var finalPost=db.NativePosts(1).Single(p=>p.Aid==finalReceipt.Aid);
        Assert(NativeReview.NeedsFocusedRecheck(finalPost,finalReceipt,finalVideo),
            "终次稿已在目录退回时仍进入定点回查，允许及时落入单集停投");
        Assert(!NativeReview.NeedsFocusedRecheck(finalPost,first,finalVideo)&&
            !NativeReview.NeedsFocusedRecheck(finalPost,finalReceipt,finalVideo with{State=-30})&&
            !NativeReview.NeedsFocusedRecheck(finalPost with{Bvid="BV0000000000"},finalReceipt,finalVideo),
            "常规修订、待审核状态及身份不符不会触发终次退回定点回查");
        SetReviewFixture(finalReceipt);
        db.ObserveReviews(1,Snapshot(finalPost,-2,finalReceipt.Reason),checkedAids:new HashSet<long>{finalReceipt.Aid});
        Assert(db.NativeReviews(1).Single(x=>x.Aid==finalReceipt.Aid) is {Action:NativeReview.Stop,Attempt:2,CanSubmitRevision:false},
            "定点回查匹配终次退回并核实历史链后立即停投该集");
        Assert(!Store.StopUpload([first,first,first]),"重复集不累加");
        var oldThird=Fail(3);
        var passed=Accept(5);
        Assert(Observe(passed,-30).Action=="待回查","审核中不计退回");
        Assert(Observe(passed,0).Passed&&Observe(passed,-2).Action==NativeReview.Repair,"通过后退回，短版补档");
        var publicLocked=Observe(passed,0,"已公开");
        publicLocked=Observe(passed,-4,"已锁定");
        Assert(!Store.AutomaticReview(publicLocked with{Reason="账号受限"},Snapshot(passed,-4,"账号受限")),
            "账号受限与单稿锁定分开处理");
        var savedLocked=publicLocked with{Output="saved.mp4",Digest=new string('A',64),Input=new("source",1920,1080,new string('B',64))};
        Assert(savedLocked.Observe(-4,"已锁定")==savedLocked,"同一锁定状态回读不丢失修订成片");
        Assert((savedLocked with{Passed=false,PreviouslyPublic=true,Attempt=0}).Observe(-2,"露点").Action==NativeReview.First,
            "原先公开的短版补档再次退回按新的计次进入第一次加长");
        Assert(publicLocked.Action==NativeReview.Repair&&publicLocked.CanEdit&&publicLocked.Tail=="快速上传.mp4"&&
            Store.AutomaticReview(publicLocked,Snapshot(passed,-4,"已锁定")),
            "已通过历史遇到无权限时仍走短版补档并进入受管修订");
        var passedRow=db.NativeReviews(1).Single(x=>x.Aid==passed.Aid);
        var failedLocked=passedRow with{Passed=false,Action=NativeReview.First,Attempt=0,Reason="已锁定",
            Output="",Digest="",Input=null,Edit=null};
        Assert(failedLocked.Observe(-4,"已锁定") is {Action:NativeReview.First,CanEdit:true,Tail:"审核.mp4"}&&
            Store.AutomaticReview(failedLocked,Snapshot(passed,-4,"已锁定")),
            "未通过历史遇到无权限时保留当前加长档并进入受管修订");
        Assert(db.Shows().Single().Upload&&db.PostingHolds(1).Length==2,"仅两个不同集停投时整部继续投稿");
        db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));
        db.StartDrill();
        var running=NativeAutoSlot.Arm(db,1,null,true,DateTimeOffset.UtcNow,true);
        var sixth=Fail(6);
        Assert(!running.SameScope(db,1,DateTimeOffset.UtcNow),"整部停投使旧投递授权立即失效");
        running.DropStoppedShows(db,1,DateTimeOffset.UtcNow);
        Assert(!running.HasCollection(72)&&!running.SameScope(db,1,DateTimeOffset.UtcNow),"整部停投移除最后授权作品后旧授权永久失效");
        Assert(db.Shows().Single() is {Tracking:true,Download:true,Upload:false},"累计三个不同集停投，中间公开、待审不重置，仅关闭上传");
        Assert(db.NativePosts(1).Count()==5&&db.NativeReviews(1).Length==11&&db.NativeReviews(2).Length==0,"保留不同版本，隔离账号");
        Assert(!Store.StopUpload([sixth with{Attempt=0},oldThird,first])&&
               !Store.StopUpload([sixth with{Uid=2},oldThird,first])&&
               !Store.StopUpload([sixth with{Collection=73},oldThird,first]),"分 P 单次退回、其他账号、其他合集不计入三集");
        Assert(!Store.StopUpload([sixth with{PreviouslyPublic=true},oldThird,first])&&
            !Store.StopUpload([sixth,oldThird,first,first with{Passed=true,Action=NativeReview.Public}])&&
            Store.StopUpload([sixth,oldThird,first,first with{Uid=2,Passed=true,Action=NativeReview.Public}]),
            "本集任一历史稿曾公开均排除末次失败，不借用另一账号的通过证据");
        Assert(!Store.StopUpload([sixth with{Action="待回查"},sixth,oldThird,first]),"同集只认当前回执，不复用旧轮失败");
        using(var reopen=new Store(data)){
            var hold=reopen.NativeSeriesHolds(1).Single();
            Assert(hold.Show==id&&hold.Collection==72&&hold.Subject==100&&hold.Reason.Contains("2、3、6")&&
                reopen.NativeSeriesHolds(2).Length==0&&db.SeriesUploadHeld(id),"整部停投可跨重启读取，账号隔离并标明具体集数");
            var holds=reopen.PostingHolds(1);
            Assert(holds.Length==4&&holds.Count(h=>h.Episode==0)==1&&holds.All(h=>!h.SeriesEnabled),"整部停投下仍保留三条单集停投");
            Assert(Blocked(()=>db.ResumeSeriesUpload(2,hold))&&Blocked(()=>db.ResumeSeriesUpload(1,hold with{ThroughSeq=1}))&&
                Blocked(()=>db.SetPermission(id,"upload",true))&&
                !db.Shows().Single().Upload,"拒绝跨账号及过期的整部恢复请求");
            db.SetPermission(id,"download",false);
            Assert(Blocked(()=>db.ResumeSeriesUpload(1,hold))&&db.Shows().Single() is {Upload:false,Download:false},
                "整部恢复不能代开下载权限");
            db.SetPermission(id,"download",true);
            db.ResumeSeriesUpload(1,hold);
            foreach(var post in db.NativePosts(1).Where(p=>p.Episode is 2 or 3 or 6))
                reopen.ObserveReviews(1,Snapshot(post,-2,post.Episode==2?"退回仅自见 · 稿件中发现问题。":"审核退回"));
            Assert(reopen.NativeSeriesHolds(1).Length==0&&!db.SeriesUploadHeld(id)&&reopen.Shows().Single().Upload&&
                Blocked(()=>db.ResumeSeriesUpload(1,hold))&&reopen.NativeReviews(1).Contains(oldThird),
                "整部恢复仅恢复上传，单集停投保留且重复操作失效");
        }
        var again=RestoreFixture(oldThird);
        Assert(again.CanEdit&&again.Tail=="快速上传.mp4"&&Store.AutomaticReview(again,Snapshot(db.NativePosts(1).Single(p=>p.Episode==3),-2))&&
            !again.Observe(-2,"新的退回原因").CanEdit&&!again.Observe(-4,again.Reason).CanEdit,"显式恢复仅保留同状态同原因，变更须复核");
        var publicOriginal=again.Observe(0,"公开");
        Assert(publicOriginal==oldThird.Observe(0,"公开")&&publicOriginal.Observe(-2,"").Action==NativeReview.Repair&&
            publicOriginal.BeforeRestart==null,"新稿尚未提交而原稿转公开，后续补档仍使用旧稿原始证据");
        foreach(var action in new[]{NativeReview.First,NativeReview.Second}){
            var oldReview=oldThird with{Attempt=action==NativeReview.First?0:1,Action=action};
            var split=again with{Split=new(5,AutoTailKind.Quick),BeforeRestart=oldReview};
            Assert(split.Observe(0,"公开")==oldReview.Observe(0,"公开")&&split.Observe(-4,"锁定")==oldReview.Observe(-4,"锁定")&&
                split.Observe(-2,split.Reason)==split,"整部恢复为分 P，在原稿状态改变时还原"+action+"的回执");
        }
        var wrongHash=db.PreviousForCleanup(1).First(x=>x.Episode==2).Sha256;
        var beforeWrongHash=again;
        db.SaveRevision(again,new CutResult("wrong",wrongHash,null!){Source=Path.Combine(folder,"original-3.mp4"),
            SourceWidth=1920,SourceHeight=1080},3.ToString("X64"));
        again=db.NativeReviews(1).Single(x=>x.Aid==again.Aid);
        var wrong=new NativePost(1,72,3,again.Title,wrongHash,0,"","传输中",DateTimeOffset.UtcNow);
        Assert(Blocked(()=>db.ClaimPost(wrong,again))&&db.NativePosts(1).Any(r=>r.Aid==again.Aid),
            "恢复后不允许借用其他集的成片指纹");
        // Reset only the deliberately corrupt output used in the previous
        // assertion. A real render must never overwrite an occupied slot.
        Assert(Blocked(()=>db.SaveRevision(beforeWrongHash,new CutResult("other",3.ToString("X64"),null!))),
            "过期出片回调不能覆盖已绑定成片");
        SetReviewFixture(beforeWrongHash);
        Fail(3,beforeWrongHash);
        Assert(db.Shows().Single().Upload&&db.NativeSeriesHolds(1).Length==0,"同集旧轮摘要可复用，恢复前的失败不再计入新一轮");
        Fail(12);
        Assert(db.Shows().Single().Upload,"恢复后仅有两个不同集达到终次失败");
        var adult=Accept(13);
        var single=Observe(adult,-2,"含有淫秽色情内容");
        Assert(single.Action==NativeReview.SexualHold&&!single.CanEdit&&!single.CanSubmitRevision&&
            !Store.AutomaticReview(single,Snapshot(adult,-2,single.Reason))&&!Store.StopUpload([single,oldThird,first])&&
            db.Shows().Single().Upload,"明确色情只停本集，不进入整部失败计数");
        Assert(Observe(adult,-2,"").Action==NativeReview.SexualHold&&Observe(adult,0,"已公开").Passed,
            "空文案不解除色情停投，后续真实公开按通过更新");
        var previouslyPublic=Observe(adult,0,"已公开");
        Assert(previouslyPublic.Observe(-2,"露点内容").Action!=NativeReview.SexualHold&&
            previouslyPublic.Observe(-2,"露点内容").Action==NativeReview.Repair,
            "历史已通过稿件遇到露点文案不按色情停投，按短版补档");
        var newSource=RestoreFixture(Observe(adult,-2,"淫秽色情"));
        Assert(Store.AutomaticReview(newSource,Snapshot(adult,-2,newSource.Reason))&&
            !Store.AutomaticReview(newSource,Snapshot(adult,-2,newSource.Reason+" · 账号受限"))&&
            !Store.AutomaticReview(newSource,Snapshot(adult,-2,newSource.Reason) with{Videos=[]}),
            "换片须再次核实平台原稿，不可越过新增限制或缺失回执");
        Fail(13,newSource);
        Assert(!db.Shows().Single().Upload&&db.NativeSeriesHolds(1).Single().Reason.Contains("3、12、13"),
            "恢复后新的三集末次失败可以再次停投");
        var removed=Accept(10);
        var empty=new CreatorDirectory(DateTimeOffset.UtcNow,[],[new(72,"测试",0,0,[],true)],1);
        db.ObserveReviews(1,empty);
        Assert(!db.NativeReviews(1).Single(x=>x.Aid==removed.Aid).CanEdit,"缺失不判退回");
        db.ObserveReviews(1,empty,removed);
        Assert(db.NativeReviews(1).Single(x=>x.Aid==removed.Aid).Action==NativeReview.First,"已删稿补登记");
        var prior=db.NativeReviews(1).Single(x=>x.Aid==removed.Aid);
        db.SaveRevision(prior,new CutResult("sample","changed",null!));
        prior=db.NativeReviews(1).Single(x=>x.Aid==removed.Aid);
        var pending=removed with{Sha256="changed",Aid=0,Bvid="",Stage="传输中"};
        db.ClaimPost(pending,prior);
        db.CancelRevisionTransfer(pending,prior);
        Assert(db.NativePosts(1).Contains(removed)&&db.NativeReviews(1).Contains(prior),"传输中断恢复原回执，不消耗修订次数");
        db.ResumeSeriesUpload(1,db.NativeSeriesHolds(1).Single());
        var third=Fail(15);
        var previous=db.NativeReviews(1).Single(r=>r.Episode==15&&r.Attempt==1);
        var oldFinal=third with{Action=NativeReview.Final,Output=previous.Output,Digest=previous.Digest,Input=previous.Input};
        SetReviewFixture(oldFinal);
        var legacyPost=db.NativePosts(1).Single(p=>p.Episode==15);
        // Rebuild an old, already transmitted fourth version without authorizing
        // another upload or relying on the new application's claim path.
        using(var connection=new Microsoft.Data.Sqlite.SqliteConnection("Data Source="+data)){
            connection.Open();
            using var update=connection.CreateCommand();
            update.CommandText="""
                INSERT INTO native_previous VALUES(1,$aid,$receipt);
                UPDATE native_posts SET aid=0,bvid='',stage='提交待核' WHERE uid=1 AND aid=$aid;
                """;
            update.Parameters.AddWithValue("$aid",legacyPost.Aid);
            update.Parameters.AddWithValue("$receipt",System.Text.Json.JsonSerializer.Serialize(legacyPost));
            update.ExecuteNonQuery();
        }
        var lastLink=third.Replaces! with{OriginalAid=third.Aid,OriginalBvid=third.Bvid};
        var fourth=db.AdvancePost(legacyPost with{Aid=0,Bvid="",Stage="提交待核"},"已受理",999,"BV0000000999",oldFinal,lastLink);
        Assert(Observe(fourth,-1).Action=="待回查"&&Observe(fourth,-2) is {Attempt:3,Action:NativeReview.Stop}&&
            db.Shows().Single().Upload,"兼容旧版已经受理的第 4 稿，退回后仅计一集");
    }

    static void ScopeRevocationRegression(){
        var folder=Directory.CreateDirectory(Path.Combine(Path.GetTempPath().StartsWith(@"E:\",StringComparison.OrdinalIgnoreCase)?
            Path.GetTempPath():@"E:\","xuji-scope-test-"+Guid.NewGuid().ToString("N"))).FullName;
        RuntimePaths.TestDirectory=folder;
        using var db=new Store(Path.Combine(folder,"scope.db"));
        foreach(var (show,subject,collection) in new[]{("scopea",100,"72"),("scopeb",101,"73")}){
            db.UpsertLibraryShow(show,show,show,[],collection);
            db.SaveBangumiCalendar([new(subject,show,show,1,2026)]);
            db.BindBangumi(show,subject);
            foreach(var permission in new[]{"tracking","download","upload"})db.SetPermission(show,permission,true);
        }
        db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));
        db.StartDrill();
        var grant=NativeAutoSlot.Arm(db,1,null,true,DateTimeOffset.UtcNow,true);
        if(!grant.SameScope(db,1,DateTimeOffset.UtcNow))throw new Exception("初始双作品授权无效");
        db.SetPermission("scopea","upload",false);
        if(!grant.SameScope(db,1,DateTimeOffset.UtcNow)||grant.HasCollection(72))
            throw new Exception("撤销一部作品错误地终止了其他授权");
        db.SetPermission("scopeb","upload",false);
        if(grant.SameScope(db,1,DateTimeOffset.UtcNow)||grant.SameScope(db,1,DateTimeOffset.UtcNow))
            throw new Exception("撤销最后一部作品后旧授权仍可恢复");
        Console.WriteLine("PASS 部分撤权继续运行，最后一项撤权永久失效");
    }
}
