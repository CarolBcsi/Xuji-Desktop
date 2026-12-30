using System.Reflection;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Xuji.Core;

internal static class EditHistoryTests {
    static void Check(bool condition,string failure){
        if(!condition)throw new Exception(failure);
    }
    internal static void Run(){
        var folder=Directory.CreateTempSubdirectory("xuji-edit-history-");
        RuntimePaths.TestDirectory=folder.FullName;
        try{
            foreach(string pattern in new[]{"EE","EN","NE","NN","EEE","EEN","ENE","ENN","NEE","NEN","NNE","NNN",
                "EEEEEE","NNNNNN","ENENENENE"})
                RunPattern(folder.FullName,pattern);
            RunSeries(folder.FullName);
            StopDuringTransfer(folder.FullName);
            LegacySeries(folder.FullName,false);
            LegacySeries(folder.FullName,true);
            CaptionChain(folder.FullName);
        }finally{
            RuntimePaths.TestDirectory=null;
            SqliteConnection.ClearAllPools();
            folder.Delete(true);
        }
    }

    static void CaptionChain(string folder){
        const string title="『测试』第1话【中文字幕】";
        string source=Path.Combine(folder,"caption.mp4"),sourceHash=new('A',64),originalHash=new('1',64);
        var path=Path.Combine(folder,"caption.db");
        using var db=new Store(path);
        NativePost Submit(string hash,long aid,NativeReview? prior=null){
            var post=new NativePost(14,72,1,prior?.SubmittedTitle??title,hash,0,"","传输中",DateTimeOffset.UtcNow);
            db.ClaimPost(post,prior);
            return db.AdvancePost(db.AdvancePost(post,"提交待核"),"已受理",aid,"BV"+aid.ToString("D10"),prior,
                prior==null?null:new NativeReplacementOrigin("test",345,1,72,1,prior.Aid,prior.Bvid));
        }
        NativeReview Prepare(NativePost post,string hash,string caption){
            db.ObserveReviews(14,new(DateTimeOffset.UtcNow,[new(post.Aid,post.Bvid,post.Title,-2,"审核退回")],[new(72,"测试",0,0,[],true)],1));
            var row=db.NativeReviews(14).Single(r=>r.Aid==post.Aid);
            db.SaveRevision(row,new CutResult(Path.Combine(folder,caption+".mp4"),hash,null!){
                Source=source,SourceWidth=1920,SourceHeight=1080},sourceHash,caption);
            return db.NativeReviews(14).Single(r=>r.Aid==post.Aid);
        }
        var first=Submit(originalHash,12);
        var current=Prepare(first,new string('2',64),"繁中");
        var sent=db.BeginOriginalEdit(first,current,22,11);
        using var reopened=new Store(path);
        var pending=reopened.NativeReviews(14).Single();
        var read=new NativeArchiveReadback(14,12,first.Bvid,"『测试』第1话【繁中字幕】",-30,"审核中","",1,600,22,1,1,false,true){OwnerConfirmed=true};
        Check(pending==sent&&pending.Title==title&&pending.SubmittedTitle==read.Title&&
            !reopened.MatchOriginalEdit(first,pending,read with{Title=title})&&
            !reopened.MatchOriginalEdit(first,pending,read with{Cid=11})&&
            reopened.MatchOriginalEdit(first,pending,read),"改字幕后只允许精确新题和目标 CID 完成原稿回读");
        var edited=db.NativePosts(14).Single();
        Check(edited.Title==read.Title&&edited.Aid==first.Aid,"回读后原稿身份更新不符");
        var next=Prepare(edited,new string('3',64),"简中");
        var retry=new NativePost(14,72,1,next.SubmittedTitle,next.Digest,0,"","传输中",DateTimeOffset.UtcNow);
        db.ClaimPost(retry,next);
        db.CancelRevisionTransfer(retry,next);
        Check(db.NativePosts(14).Single()==edited,"新稿未提交时未还原原稿标题");
        var replacement=Submit(next.Digest,13,next);
        Check(replacement.Title=="『测试』第1话【简中字幕】"&&db.ReviewMatchesLocal(db.NativeReviews(14).Single(r=>r.Aid==13),
            replacement,source,sourceHash,originalHash),"同稿字幕修正后另投，未能精确追溯到原片");
        Console.WriteLine("PASS 同稿与换稿的字幕标题、重启回读、传输撤销、原片追溯");
    }

    static void RunSeries(string folder){
        var database=Path.Combine(folder,"series.db");
        using var db=new Store(database);
        db.UpsertLibraryShow("test","测试","测试",[],"71");
        db.SaveBangumiCalendar([new(345,"测试","测试",3,2026)]);
        db.BindBangumi("test",345);
        foreach(var permission in new[]{"tracking","download","upload"})db.SetPermission("test",permission,true);
        RunPattern(folder,"EE",2,database);
        RunPattern(folder,"NE",8,database);
        RunPattern(folder,"ENENEN",5,database);
        Check(db.Shows().Single().Upload&&db.NativeSeriesHolds(13).Length==0,"两集终局不能停整部");
        RunPattern(folder,"EN",11,database);
        Check(db.Shows().Single().Upload&&db.NativeSeriesHolds(13).Length==0,"三次普通末档退回不能退出整部");
        var hold=LegacyHold(database,db);
        Check(db.Shows().Single() is {Tracking:true,Download:true,Upload:false}&&hold.Reason.Contains("2、8、11"),
            "旧版整部记录仅关闭上传，曾公开稿不在三集中");
        db.ResumeSeriesUpload(13,hold);
        // Simulate the tail of the review table disappearing after authorized
        // deletion. A new rowid below the old release cutoff would never count.
        using(var c=new SqliteConnection("Data Source="+database)){
            c.Open();
            using var command=c.CreateCommand();
            command.CommandText="DELETE FROM native_reviews WHERE uid=13; DELETE FROM native_posts WHERE uid=13; DELETE FROM native_previous WHERE uid=13;";
            command.ExecuteNonQuery();
        }
        RunPattern(folder,"EE",3,database,multipart:true);
        Check(db.Shows().Single().Upload&&db.NativeSeriesHolds(13).Length==0,"恢复后不累计旧的三集");
        RunPattern(folder,"EN",6,database,multipart:true);
        Check(db.Shows().Single() is {Tracking:true,Download:true,Upload:true}&&db.NativeSeriesHolds(13).Length==0,
            "两集分 P 全部退回仍不影响整部权限");
        RunPattern(folder,"EE",9,database,true,multipart:true);
        var fresh=db.NativeSeriesHolds(13).Single();
        Check(fresh.Final&&fresh.ThroughSeq>hold.ThroughSeq&&fresh.Reason.Contains("3、6、9")&&
            db.Shows().Single() is {Tracking:false,Download:false,Upload:false}&&db.FinalSeriesBlocked(13,"test",345,71),
            "删除后新稿与原稿编辑越过旧序号，三个不同集全部分 P 终局退出追踪、下载及投稿");
        try{db.ResumeSeriesUpload(13,fresh);throw new Exception("最终名单不可从旧版恢复入口解除");}
        catch(InvalidOperationException){}
        Check(db.NativeSeriesHolds(13).Contains(fresh)&&db.Shows().Single() is {Tracking:false,Download:false,Upload:false},
            "旧版恢复操作不得误解最终停投");
        CheckFinalRelease(db,database,fresh);
        RunPattern(folder,"EE",4,database,multipart:true);
        RunPattern(folder,"EE",7,database,multipart:true);
        RunPattern(folder,"EE",12,database,true,multipart:true);
        Check(db.NativeSeriesHolds(13).Single() is {Final:true} next&&next.ThroughSeq>fresh.ThroughSeq&&
            next.Reason.Contains("4、7、12")&&!next.Reason.Contains("3、6、9"),
            "单独解除后仅累计本次新授权的三个不同集终局");
        Console.WriteLine("PASS 旧版整部恢复后只累计新的完整分 P 终局，最终名单独立保护");
    }

    static void CheckFinalRelease(Store db,string database,NativeSeriesHold hold){
        var rows=db.PostingHolds(13);
        var item=rows.Single(r=>r.FinalStop);
        var videos=db.NativePosts(13).Where(p=>p.Collection==71&&p.Aid>0)
            .Select(p=>new DirectoryVideo(p.Aid,p.Bvid,p.Title,-2,"审核退回")).ToArray();
        var directory=new CreatorDirectory(DateTimeOffset.UtcNow,videos,[new(71,"测试",0,0,[],true)],1);
        Check(item.Series==hold&&item.Reason.Contains("3、6、9")&&item.CheckBlock.Length>0&&
            rows.Count(r=>r.Episode>0&&r.CheckBlock.Contains("最终停投"))==3,"最终名单显示原因，未开放单集快捷恢复");
        void Blocked(Action run,string error){
            try{run();throw new Exception(error);}
            catch(Exception ex)when(ex is InvalidDataException or InvalidOperationException){}
            Check(db.NativeSeriesHolds(13).Contains(hold)&&db.Shows().Single() is {Tracking:false,Download:false,Upload:false},error);
        }
        Blocked(()=>db.SetPermission("test","tracking",true),"追番开关不得直接解除最终停投");
        // The separate offline review screen can also restore the full
        // series from one unrelated episode block. It must not turn on
        // tracking behind the online account's final hold.
        using(var fixture=new SqliteConnection("Data Source="+database)){
            fixture.Open();
            using var old=fixture.CreateCommand();
            old.CommandText="INSERT INTO review_blocks VALUES('test','测试',1,8,'离线单集复核',$at)";
            old.Parameters.AddWithValue("$at",DateTimeOffset.UtcNow.ToString("O"));
            Check(old.ExecuteNonQuery()==1,"模拟同番兼有旧版单集剔除");
        }
        Blocked(()=>db.RestoreReview("test",db.ReviewBlocks()),"旧离线整番恢复不得越过最终停投重开追踪");
        Check(db.IsReviewBlocked("test",1,8),"拦截旧恢复后保留整部之外的离线单集保护");
        foreach(var recipe in new EpisodeSplit?[]{null,EpisodeSplit.DefaultSeries}){
            Blocked(()=>db.ResumePostingHoldAsync(13,item,directory,default,recipe).GetAwaiter().GetResult(),
                "旧普通和分 P 恢复均不能绕过最终停投");
        }
        var proof=db.InspectFinalHold(13,item,directory);
        Blocked(()=>db.ReleaseFinalHold(14,proof,directory,()=>{}),"账号变更不得解除");
        Blocked(()=>db.ReleaseFinalHold(13,proof,directory with{},()=>{}),"目录切换必须重选");
        Blocked(()=>db.InspectFinalHold(13,item with{Series=hold with{ThroughSeq=hold.ThroughSeq+1}},directory),"不同终局记录不得通过");
        Blocked(()=>db.InspectFinalHold(13,item,directory with{Seasons=[new(71,"其他作品",0,0,[],true)]}),"当前合集绑定不符不得解除");
        Blocked(()=>db.ReleaseFinalHold(13,proof,directory,()=>throw new InvalidDataException("模拟登录已变化")),"提交前即时复核失败须回滚");
        int reads=0;
        Blocked(()=>db.ReleaseFinalHold(13,proof,directory,()=>{
            if(++reads==2)throw new InvalidDataException("模拟写入后切换账号");
        }),"解除事务写入后账号变化应回滚停投和序号边界");
        Check(reads==2,"必须在提交解除事务前再次复核账号");
        using(var connection=new SqliteConnection("Data Source="+database)){
            connection.Open();
            using var newer=connection.CreateCommand();
            newer.CommandText="UPDATE native_reviews SET seq=$n WHERE uid=13 AND season=71 AND ep=9 AND seq=$before";
            newer.Parameters.AddWithValue("$n",hold.ThroughSeq+1);
            newer.Parameters.AddWithValue("$before",hold.ThroughSeq);
            Check(newer.ExecuteNonQuery()==1,"确认期间模拟另一条同集新回执");
        }
        Blocked(()=>db.ReleaseFinalHold(13,proof,directory,()=>{}),"确认期间新回执必须重新核对");
        proof=db.InspectFinalHold(13,item,directory);
        var protectedRows=JsonSerializer.Serialize(db.NativeReviews(13));
        using(var other=new Store(database))other.ReleaseFinalHold(13,proof,directory,()=>{});
        Check(!db.FinalSeriesBlocked(13,"test",345,71)&&db.NativeSeriesHolds(13).Length==0&&
            db.Shows().Single() is {Tracking:false,Download:false,Upload:false}&&
            JsonSerializer.Serialize(db.NativeReviews(13))==protectedRows&&db.PostingHolds(13).Count(r=>r.Episode>0)==3&&
            db.SeriesSplitSettings(13).Length==0&&db.EpisodePostingModes(13).Length==0&&db.IsReviewBlocked("test",1,8),
            "仅解除整部最终名单，不开开关、不清单集保护、不授权重投");
        try{db.ReleaseFinalHold(13,proof,directory,()=>{});throw new Exception("旧确认不能消费两次");}
        catch(Exception ex)when(ex is InvalidDataException or InvalidOperationException){}
        foreach(var permission in new[]{"tracking","download","upload"})db.SetPermission("test",permission,true);
        db.ObserveReviews(13,directory with{Captured=DateTimeOffset.UtcNow});
        db.ObserveReviews(13,directory with{Captured=DateTimeOffset.UtcNow});
        Check(db.Shows().Single() is {Tracking:true,Download:true,Upload:true}&&db.NativeSeriesHolds(13).Length==0,
            "用户另行开启后重读旧三集终局不会马上再次退出");
    }

    static NativeSeriesHold LegacyHold(string database,Store db){
        // The old automatic stop is not produced by a .64 review. Rebuild
        // its exact persisted record and event over three real ordinary chains.
        var active=db.NativePosts(13).Where(p=>p.Collection==71).Select(p=>p.Aid).ToHashSet();
        var old=db.NativeReviews(13).Where(r=>active.Contains(r.Aid)&&r is
            {Action:NativeReview.Stop,Attempt:2,HadPublicReceipt:false,SeriesRound:null,AutoSplit:null});
        Check(old.Select(r=>r.Episode).Order().SequenceEqual([2,8,11])&&db.NativeSeriesHolds(13).Length==0,
            "旧版夹具需要三条未经公开的真实普通终局，不得触发新整部停投");
        using var connection=new SqliteConnection("Data Source="+database);
        connection.Open();
        using var cmd=connection.CreateCommand();
        cmd.CommandText="SELECT MAX(seq) FROM native_reviews WHERE uid=13 AND season=71";
        long through=Convert.ToInt64(cmd.ExecuteScalar());
        var hold=new NativeSeriesHold(13,71,"test",345,"测试","第 2、8、11 集各退回至少三次，累计三集停投",
            DateTimeOffset.UtcNow,through);
        cmd.CommandText="""
            INSERT INTO native_series_holds(uid,season,show_id,active,resume_seq,record) VALUES(13,71,'test',1,0,$record);
            UPDATE shows SET upload=0 WHERE id='test';
            INSERT INTO events(at,kind,detail) VALUES($at,'NATIVE_UPLOAD_STOP',$detail);
            """;
        cmd.Parameters.AddWithValue("$record",JsonSerializer.Serialize(hold));
        cmd.Parameters.AddWithValue("$at",hold.Created.ToString("O"));
        cmd.Parameters.AddWithValue("$detail",hold.Title+" · "+hold.Reason+"，仅关闭投稿");
        cmd.ExecuteNonQuery();
        Check(db.NativeSeriesHolds(13).Single()==hold,"未读取旧版整部停投凭据");
        return hold;
    }

    static void LegacySeries(string folder,bool manual){
        var database=Path.Combine(folder,manual?"legacy-manual.db":"legacy-auto.db");
        using var db=new Store(database);
        db.UpsertLibraryShow("test","测试","测试",[],"71");
        db.SaveBangumiCalendar([new(345,"测试","测试",3,2026)]);
        db.BindBangumi("test",345);
        foreach(var key in new[]{"tracking","download","upload"})db.SetPermission("test",key,true);
        RunPattern(folder,"EE",2,database);
        RunPattern(folder,"EE",8,database);
        RunPattern(folder,"EE",11,database);
        var hold=LegacyHold(database,db);
        Check(!db.Shows().Single().Upload,"待纠正场景必须有完整旧版自动停投记录");
        // Simulate an older build that counted a prior public receipt as a terminal failure.
        var legacy=db.NativeReviews(13).Single(r=>r.Episode==8) with{PreviouslyPublic=true};
        using(var fixture=new SqliteConnection("Data Source="+database)){
            fixture.Open();
            using var update=fixture.CreateCommand();
            update.CommandText="UPDATE native_reviews SET record=$r WHERE uid=13 AND aid=$a";
            update.Parameters.AddWithValue("$r",JsonSerializer.Serialize(legacy));
            update.Parameters.AddWithValue("$a",legacy.Aid);
            Check(update.ExecuteNonQuery()==1,"未写入旧版停投夹具");
        }
        if(manual)db.SetPermission("test","upload",false);
        var videos=db.NativePosts(13).Select(p=>new DirectoryVideo(p.Aid,p.Bvid,p.Title,-2,"审核退回")).ToArray();
        var directory=new CreatorDirectory(DateTimeOffset.UtcNow,videos,[new(71,"测试",0,0,[],true)],1);
        using var reopened=new Store(database);
        reopened.ObserveReviews(13,directory,checkedAids:new HashSet<long>{legacy.Aid});
        Check(!reopened.Shows().Single().Upload&&reopened.NativeSeriesHolds(13).Contains(hold),
            "定点回执不能代替全量核对去解除整部停投");
        reopened.ObserveReviews(13,directory);
        reopened.ObserveReviews(13,directory);
        var owner=reopened.Shows().Single();
        Check(owner.Tracking&&owner.Download&&owner.Upload==!manual&&
            (manual?reopened.NativeSeriesHolds(13).Contains(hold):reopened.NativeSeriesHolds(13).Length==0)&&
            reopened.NativeReviews(13).Count(r=>r.Action==NativeReview.Stop&&!r.HadPublicReceipt)==2,
            manual?"人工关闭上传必须优先于旧版自动停投纠正":"旧版误计的曾公开集须排除，仅两集终局时解除自动停投");
        Console.WriteLine(manual?"PASS 旧版停投修复保留后续人工关闭":"PASS 仅完整回读纠正旧版曾公开集误计，重复读取稳定");
    }

    static void StopDuringTransfer(string folder){
        var path=Path.Combine(folder,"transfer-stop.db");
        using var setup=new Store(path);
        setup.SaveBangumiCalendar([new(345,"测试","测试",3,2026),new(346,"别番","别番",3,2026)]);
        foreach(var (show,title,subject,season) in new[]{("test","测试",345,"71"),("other","别番",346,"72")}){
            setup.UpsertLibraryShow(show,title,title,[],season);
            setup.BindBangumi(show,subject);
            foreach(var key in new[]{"tracking","download","upload"})setup.SetPermission(show,key,true);
        }
        RunPattern(folder,"EE",1,path,multipart:true);
        RunPattern(folder,"EE",3,path,multipart:true);
        RunPattern(folder,"EE",6,path,multipart:true,duringFinal:(db,last)=>{
            Check(db.SeriesCommitTargets(13,71,8).SequenceEqual([last])&&
                db.SeriesCommitTargets(13,72,8).Length==0,"只需回查同番末次待审的不同话");
            db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));
            db.StartDrill();
            var category=new NativeCategory(1,"动画","动画综合");
            var now=DateTimeOffset.UtcNow;
            var grant=NativeAutoSlot.Arm(db,13,category,true,now,true);
            CreatorQueueItem Fresh(int ep,string collection,string show,int subject){
                var item=new CreatorQueueItem(ep,collection,show,ep,$"『{show}』第{ep}话【简中字幕】",$"{ep}.mp4",
                    "done","pending",false,false,false,false,null,true);
                return item with{Fresh=new(path,show,subject,1,ep,ep,ep.ToString("X64"),item,"简中")};
            }
            NativePost Reserve(CreatorQueueItem item){
                var post=new NativePost(13,71,item.Episode,item.Title,item.FreshSha256!,0,"","传输中",DateTimeOffset.UtcNow);
                db.ClaimPost(post);return post;
            }
            var eight=Fresh(8,"71","test",345);
            grant.Take(db,13,eight,category,now);
            var transferring=Reserve(eight);
            var pending=db.AdvancePost(Reserve(Fresh(9,"71","test",345)),"提交待核");
            var user=new NativeIdentity(13,"隔离检查");
            var videos=db.NativePosts(13).Where(p=>p.Aid>0).Select(p=>new DirectoryVideo(p.Aid,p.Bvid,p.Title,
                p==last?-30:-2,p==last?"审核中":"审核退回")).ToArray();
            // The last edit was accepted after the full catalogue read. Only
            // an exact targeted read may advance the third episode's clock.
            var baseline=new CreatorDirectory(last.Updated,videos,[new(71,"测试",0,0,[],true)],1);
            var updated=baseline with{Videos=videos.Select(v=>v.Aid==last.Aid?v with{State=-2,Reason="审核退回"}:v).ToArray()};
            using var mock=new EditorFixture("ok",videos.Single(v=>v.Aid==last.Aid));
            using var client=new NativeCreator(mock,mock);
            typeof(NativeCreator).GetProperty("Account")!.SetValue(client,user);
            typeof(NativeCreator).GetProperty("Directory")!.SetValue(client,baseline);
            var key=typeof(NativeCreator).GetField("prefetchOwner",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(client)!;
            var original=db.NativeReviews(13).Single(r=>r.Aid==last.Aid);
            long firstCid=700000L+last.Episode*100+31;
            var returned=NativeCreator.ParseOwnArchive(JsonSerializer.SerializeToElement(new{
                archive=new{mid=13,aid=last.Aid,bvid=last.Bvid,title=last.Title,state=-2,state_desc="审核退回",
                    is_auditing=0,tid=27,copyright=1,season_id=71},
                videos=new[]{firstCid,firstCid+1}.Select((cid,i)=>new{cid,page=i+1,mid=13,aid=last.Aid})
            }),13,last);
            Check(returned is {Uid:13,OwnerConfirmed:true,ReviewPending:false,Parts:2,Cid:null}&&
                returned.PartCids==original.SeriesRound!.Cids&&db.MatchesReturnedFile(last,original,returned),
                "第三集的私有明细和已受理全 P 序列相符，不借用单 CID");
            NativeDirectoryPrefetch Read(CreatorDirectory result,object owner,string status="审核退回",
                NativeArchiveReadback? detail=null,bool missing=false)=>
                new(owner,user,baseline,NativeDirectoryPrefetch.Copy(baseline),result,DateTimeOffset.UtcNow,default,
                    new(){[last.Aid]=(new(last.Aid,last.Bvid,last.Title,-2,status,"",null,"",null,null,null,null,null,1,null,null,""),71,0)},
                    new(){[71]=new(71,"测试",0,[],1)},[],"",returns:missing?null:new(){[last.Aid]=detail??returned});
            Check(!client.ApplySeriesReturns(db,user,baseline,Read(updated,new object()),[last],default)&&
                !client.ApplySeriesReturns(db,user,baseline,Read(updated with{Pages=2},key),[last],default)&&
                !client.ApplySeriesReturns(db,user,baseline,Read(updated,key,"审核中"),[last],default)&&
                !db.HasSeriesStop(13,71),"错会话、目录不完整或审核中均不能形成第三话停投");
            bool StillOpen()=>!db.HasSeriesStop(13,71)&&db.Shows().Single(s=>s.Id=="test") is {Tracking:true,Download:true,Upload:true}&&
                db.NativeReviews(13).Contains(original);
            Check(!client.ApplySeriesReturns(db,user,baseline,Read(updated,key,missing:true),[last],default)&&StillOpen(),
                "仅有清单退回、缺少原稿详情不关闭三个开关");
            foreach(var wrong in new[]{
                returned with{Uid=14},returned with{Aid=last.Aid+1},returned with{OwnerConfirmed=false},
                returned with{Auditing=true},returned with{Parts=1},returned with{Cid=firstCid},
                returned with{PartCids=null},returned with{PartCids=JsonSerializer.Serialize(new[]{firstCid+1,firstCid})},
                returned with{PartCids=JsonSerializer.Serialize(new[]{firstCid,firstCid+2})}})
                Check(!client.ApplySeriesReturns(db,user,baseline,Read(updated,key,detail:wrong),[last],default)&&StillOpen(),
                    "错账号、错稿、审核中、单 CID、部分缺失或乱序均不得累计终局");
            var stale=Read(updated,key);
            var write=typeof(Store).GetMethod("WriteReview",BindingFlags.NonPublic|BindingFlags.Instance)!;
            var replaced=original with{SeriesRound=original.SeriesRound! with{
                Cids=JsonSerializer.Serialize(new[]{firstCid+10,firstCid+11})}};
            write.Invoke(db,[replaced]);
            Check(!client.ApplySeriesReturns(db,user,baseline,stale,[last],default),"同 AID 已有新一轮全 P，旧详情不能覆盖");
            try{
                db.ObserveReviews(13,stale.Directory,checkedAids:new HashSet<long>{last.Aid},
                    transferTargets:[last],transferRead:stale);
                throw new Exception("提交前读到的旧退回不可越过事务内的回执核对");
            }catch(ArchiveRefreshRequiredException){}
            Check(!db.HasSeriesStop(13,71)&&db.NativeReviews(13).Contains(replaced)&&
                db.Shows().Single(s=>s.Id=="test") is {Tracking:true,Download:true,Upload:true},
                "新一轮回执不回滚，追踪、下载和投稿全部保持开启");
            write.Invoke(db,[original]);
            Check(client.ApplySeriesReturns(db,user,baseline,Read(updated,key),[last],default)&&
                ReferenceEquals(client.Directory,baseline)&&db.NativeSeriesHolds(13).Single() is {Final:true} stopRecord&&
                stopRecord.Reason.Contains("1、3、6")&&db.Shows().Single(s=>s.Id=="test") is {Tracking:false,Download:false,Upload:false},
                "上传中第三话经私有回读即时停投，不修改上传持有的目录");
            try{
                db.AdvancePost(transferring,"提交待核",beforeAdvance:()=>db.RequireSeriesOpen(13,71));
                throw new Exception("整部已停投却越过提交边界");
            }catch(SeriesPostingStopped stop){
                var unsent=db.AdvancePost(transferring,"未提交，待复核");
                Check(!grant.ReleaseStoppedClaim(db,13,eight with{},stop)&&grant.ReleaseStoppedClaim(db,13,eight,stop),
                    "仅归还同一领取对象");
                grant.DropStoppedShows(db,13,DateTimeOffset.UtcNow);
                using var reopened=new Store(path);
                Check(reopened.NativePosts(13).Contains(unsent)&&reopened.NativePosts(13).Contains(pending)&&
                    !grant.Includes(eight)&&grant.Count==1,"第八话未发留证，第九话提交待核不回退");
                grant.Take(reopened,13,Fresh(10,"72","other",346),category,DateTimeOffset.UtcNow);
                grant.Cancel();
            }
            Console.WriteLine("PASS 不连续三话停投即时拦截已传输稿，保留待核，其他番继续");
        });
    }

    static void RunPattern(string folder,string pattern,int episode=9,string? shared=null,bool held=false,
        Action<Store,NativePost>? duringFinal=null,bool multipart=false){
        var database=shared??Path.Combine(folder,pattern+".db");
        using var db=new Store(database);
        const long uid=13,season=71;
        string title=$"第{episode}话『测试』【简中字幕】";
        string source=Path.Combine(folder,$"source-{episode}.mp4");
        var sourceDigest=(123456+episode).ToString("X64");
        int basis=episode*100;
        var rawDigest=basis.ToString("X64");
        long aid=basis,cid=1000;
        bool publicHistory=pattern.Length>=3;
        NativePost Add(string digest,NativeReview? revision=null){
            var transfer=new NativePost(uid,season,episode,title,digest,0,"","传输中",DateTimeOffset.UtcNow);
            db.ClaimPost(transfer,revision);
            var ready=db.AdvancePost(transfer,"提交待核");
            aid++;
            return db.AdvancePost(ready,"已受理",aid,"BV"+aid.ToString("D10"),revision,revision==null?null:
                new NativeReplacementOrigin("test",345,1,season,episode,revision.Aid,revision.Bvid));
        }
        NativeReview Observe(NativePost current,int state){
            bool remainsMember=publicHistory&&current.Aid==basis+1;
            string reason=state==0?"开放浏览":publicHistory?"露点":
                multipart&&state==-2?"审核退回 · 请调整画面后重新提交":"审核退回";
            if(state==-2&&pattern is "EEE" or "NEE"){state=-4;reason="已锁定 · 露点";}
            var snapshot=new CreatorDirectory(DateTimeOffset.UtcNow,
                [new(current.Aid,current.Bvid,current.Title,state,reason)],
                [new(season,"测试",0,remainsMember?1:0,remainsMember?[current.Aid]:[],true)],1);
            db.ObserveReviews(uid,snapshot);
            db.ObserveReviews(uid,snapshot);
            return db.NativeReviews(uid).Single(r=>r.Aid==current.Aid);
        }
        var post=Add(rawDigest);
        if(publicHistory){
            Check(Observe(post,0).Passed,"公开历史丢失");
            post=db.AdvancePost(post,"已公开入集并核序");
        }
        int step=0;
        foreach(char mode in pattern){
            var row=Observe(post,-2);
            int attempt=publicHistory?step%3-1:step;
            string expected=attempt switch{-1=>NativeReview.Repair,0=>NativeReview.First,_=>NativeReview.Second};
            int submitted=attempt<0?(step==0?0:2):attempt;
            string tail=attempt switch{-1=>"快速上传.mp4",0=>"审核.mp4",_=>"新长审核.mp4"};
            Check(row.Action==expected&&row.Attempt==submitted&&row.Tail==tail&&row.CanSubmitRevision&&
                  row.HadPublicReceipt==publicHistory&&row.Output==""&&row.Digest==""&&row.Input==null,
                $"{pattern} {step}: {row.Action}/{row.Attempt}/{row.Tail}");
            var digest=(basis+1+step).ToString("X64");
            db.SaveRevision(row,new CutResult(Path.Combine(folder,$"{step}.mp4"),digest,null!){
                Source=source,SourceWidth=1920,SourceHeight=1080},sourceDigest);
            row=db.NativeReviews(uid).Single(r=>r.Aid==row.Aid);
            if(mode=='N')post=Add(digest,row);
            else{
                if(step==0)CheckFences(db,post,row,database);
                var sent=db.BeginOriginalEdit(post,row,--cid,cid+1);
                if(shared==null&&pattern=="EE"){
                    Evidence(database,sent,"registered",null,null);
                    var receipt=sent.PendingEdit!;
                    db.NoteOriginalDecision(sent with{PendingEdit=receipt with{Sent=receipt.Sent.AddTicks(1)}},"edit_response_999");
                    db.NoteOriginalDecision(sent with{PendingEdit=receipt with{BeforeCid=991}},"edit_response_999");
                    db.NoteOriginalDecision(sent with{PendingEdit=receipt with{Cid=991}},"edit_response_999");
                    db.NoteOriginalDecision(sent,"edit_response_123_private_secret");
                    db.NoteOriginalDecision(sent,"edit_reply_private_secret");
                    Evidence(database,sent,"registered",null,null);
                    db.NoteOriginalDecision(sent,step==0?"edit_response_n403":"accepted_without_ids");
                    db.NoteOriginalDecision(sent,"edit_response_21001");
                    Evidence(database,sent,"registered",step==0?"platform_response":"accepted_without_ids",step==0?-403:0);
                    Check(db.NativeReviews(uid).Contains(sent)&&!sent.CanSubmitRevision&&
                        !db.Events().Any(e=>e.Detail.Contains("private_secret")),"观察回调改变原凭据或泄漏未知文本");
                }
                if(shared==null&&step==0&&pattern=="EN")
                    db.NoteOriginalDecision(sent,"edit_reply_TimeoutException");
                if(shared==null&&step==0&&pattern=="ENE"){
                    db.RecordInterruptedEdit(sent,new OperationCanceledException("private_secret"));
                    Evidence(database,sent,"unconfirmed","cancelled",null);
                    Check(db.NativeReviews(uid).Contains(sent)&&!sent.CanSubmitRevision,"取消后不得释放已登记编辑");
                    db.NoteOriginalDecision(sent,"edit_response_21001");
                }
                if(shared==null&&step==1&&pattern=="EEN"){
                    using var connection=new SqliteConnection("Data Source="+database);
                    connection.Open();
                    using var failure=connection.CreateCommand();
                    failure.CommandText="""
                        CREATE TRIGGER reject_observation BEFORE UPDATE ON native_edit_attempts
                        BEGIN SELECT RAISE(ABORT,'test observation fault'); END;
                        CREATE TRIGGER reject_journal BEFORE INSERT ON events WHEN NEW.kind='NATIVE_EDIT_RESULT'
                        BEGIN SELECT RAISE(ABORT,'test journal fault'); END;
                        """;
                    failure.ExecuteNonQuery();
                    db.NoteOriginalDecision(sent,"accepted_without_ids");
                }
                if(shared==null&&step==1&&pattern=="NEE"){
                    using var connection=new SqliteConnection("Data Source="+database);
                    connection.Open();
                    using var rollback=connection.CreateCommand();
                    rollback.CommandText="""
                        CREATE TRIGGER rollback_attempt BEFORE UPDATE ON native_edit_attempts
                        BEGIN SELECT RAISE(ROLLBACK,'test transaction fault'); END;
                        """;
                    rollback.ExecuteNonQuery();
                    try{
                        db.FinishOriginalEdit(sent,NativeEditOutcome.Submitted);
                        throw new Exception("主事务回滚时不能伪造已保存的受理状态");
                    }catch(SqliteException e)when(e.SqliteErrorCode==19){}
                    Check(db.NativeReviews(uid).Contains(sent)&&!sent.CanSubmitRevision,"提交回滚丢失原编辑防重发保护");
                    rollback.CommandText="DROP TRIGGER rollback_attempt";
                    rollback.ExecuteNonQuery();
                }
                var pending=db.FinishOriginalEdit(sent,step==0?NativeEditOutcome.Unconfirmed:NativeEditOutcome.Submitted);
                if(shared==null&&step==0&&pattern=="EN")Evidence(database,sent,"unconfirmed","timeout",null);
                if(shared==null&&step==0&&pattern=="ENE")Evidence(database,sent,"unconfirmed","cancelled",null);
                if(shared==null&&step==0&&pattern=="EEE")Evidence(database,sent,"unconfirmed","receipt_unknown",null);
                if(shared==null&&pattern=="EE"){
                    db.NoteOriginalDecision(sent,"edit_response_999");
                    Evidence(database,sent,step==0?"unconfirmed":"submitted",
                        step==0?"platform_response":"accepted_without_ids",step==0?-403:0);
                }
                var read=new NativeArchiveReadback(uid,post.Aid,post.Bvid,post.Title,-30,"审核中","",1,600,cid,1,1,false,true){OwnerConfirmed=true};
                Check(pending.PendingEdit?.BeforeCid==cid+1&&pending.PendingEdit.Accepted==(step!=0)&&
                    !pending.CanSubmitRevision,"编辑受理不得解除待回读保留或允许重发");
                int Reads(Store source)=>source.Events().Count(x=>x.Kind=="NATIVE_EDIT_READBACK");
                int before=Reads(db);
                Check(!db.MatchOriginalEdit(post,pending,read with{Cid=cid+1})&&Reads(db)==before+1&&
                    db.Events()[0].Detail.Contains("仍为原视频"),"未记录原视频仍在显示");
                using(var other=new Store(database)){
                    Check(!other.MatchOriginalEdit(post,pending,read with{Cid=cid+1})&&Reads(other)==before+1,
                        "重启后重复的原视频回查刷屏");
                    Check(!other.MatchOriginalEdit(post,pending,read with{Cid=cid+2000})&&Reads(other)==before+2&&
                        other.Events()[0].Detail.Contains("其他视频"),"陌生 CID 未区分");
                    Check(!other.MatchOriginalEdit(post,pending,read with{State=0,Pending=true})&&Reads(other)==before+3&&
                        other.Events()[0].Detail.Contains("仍在审核"),"审核中短暂状态不得确认");
                }
                Check(!db.MatchOriginalEdit(post,pending,read with{Cid=cid+1})&&
                      !db.MatchOriginalEdit(post,pending,read with{Uid=uid+1})&&
                      !db.MatchOriginalEdit(post,pending,read with{Aid=post.Aid+1}),"不能消费旧视频或其他账号的回执");
                Check(Observe(post,-2)==pending,"重复回查覆盖了待确认编辑");
                Check(!db.MatchOriginalEdit(post,pending,read with{OwnerConfirmed=false})&&
                      !db.MatchOriginalEdit(post,pending,read with{OwnerConfirmed=false,OwnerOmitted=true}),
                    "仅有目标 CID，未核实账号或同稿归属时不得消费编辑回执");
                Check(db.MatchOriginalEdit(post,pending,read)&&!db.MatchOriginalEdit(post,pending,read),"回执只能消费一次");
                if(pattern=="EE"&&shared==null&&step==0)
                    Evidence(database,sent,"unconfirmed","platform_response",-403);
                before=Reads(db);
                Check(!db.MatchOriginalEdit(post,pending,read with{Cid=cid+1})&&Reads(db)==before,"过时的回查不能污染已确认回执");
                post=db.NativePosts(uid).Single(p=>p.Episode==episode);
                Check(post.Aid==row.Aid&&post.Sha256==digest,"同稿更新失败");
            }
            using var reopened=new Store(database);
            var accepted=reopened.NativeReviews(uid).Single(r=>r.Aid==post.Aid);
            Check(accepted.Attempt==attempt+1&&accepted.PendingEdit==null,"接受后的计次错误");
            Check(!accepted.Passed&&accepted.HadPublicReceipt==publicHistory&&
                  accepted.Observe(-2,"色情").Action==NativeReview.SexualHold,"曾公开证据或色情停投不符");
            var history=reopened.PreviousForCleanup(uid);
            var records=reopened.NativeReviews(uid);
            var legacy=accepted with{PreviouslyPublic=false};
            Check(reopened.VerifiedPublicHistory(legacy,post,records,history)==publicHistory&&
                !reopened.VerifiedPublicHistory(legacy,post with{Bvid="BV0000000000"},records,history)&&
                !reopened.VerifiedPublicHistory(legacy,post with{Sha256=new string('F',64)},records,history),
                $"{pattern} {step} 旧记录只能从同账号、同稿和精确摘要的历史链恢复公开依据");
            Check(reopened.ReviewMatchesLocal(accepted,post,source,sourceDigest,rawDigest)&&
                  !reopened.ReviewMatchesLocal(accepted,post,source,digest,rawDigest)&&
                  !reopened.ReviewMatchesLocal(accepted,post,source,sourceDigest,sourceDigest)&&
                  !reopened.ReviewMatchesLocal(accepted,post with{Uid=uid+1},source,sourceDigest,rawDigest),"原片追溯错误");
            step++;
        }
        Check(Observe(post,-30).Action!=NativeReview.Stop,"审核中提前停投");
        if(pattern=="EE"&&shared==null){
            using var connection=new SqliteConnection("Data Source="+database);
            connection.Open();
            using var change=connection.CreateCommand();
            change.CommandText="UPDATE native_edit_history SET cid=9001 WHERE cid=999";
            Check(change.ExecuteNonQuery()==1&&Observe(post,-2).Action!=NativeReview.Stop,"错误的 CID 也被计次");
            change.CommandText="UPDATE native_edit_history SET cid=999 WHERE cid=9001";
            Check(change.ExecuteNonQuery()==1,"测试回执恢复失败");
        }
        var stopped=Observe(post,-2);
        if(publicHistory){
            Check(stopped is {Action:NativeReview.Repair,Attempt:2,Passed:false,PreviouslyPublic:true,
                    Tail:"快速上传.mp4",CanSubmitRevision:true,Output:"",Digest:"",Input:null}&&
                !db.PostingHolds(uid).Any(h=>h.Episode==episode)&&!Store.StopUpload(db.NativeReviews(uid)),
                $"{pattern} 最长版退回未切回基础版 {stopped.Action}/{stopped.Attempt}");
            Check(stopped.Observe(-2,"色情").Action==NativeReview.SexualHold&&
                stopped.Observe(-4,"已锁定 · 涉嫌色情").Action==NativeReview.SexualHold,
                "公开历史不能解除明确色情停投");
            var oldStop=stopped with{Action=NativeReview.Stop,Attempt=3};
            Check(oldStop.Observe(-2,"普通退回") is {Action:NativeReview.Repair,NextAttempt:0}&&
                (oldStop with{Split=new EpisodeSplit(2,AutoTailKind.Quick)}).Observe(-2,"普通退回").Action==NativeReview.Stop,
                "旧版曾公开终局可回基础版，用户限定的分 P 不自动轮转");
            foreach(var reason in new[]{"禁止投稿","权利人投诉","账号受限","版权限制","请完成验证"}){
                var restricted=stopped.Observe(-2,reason);
                var directory=new CreatorDirectory(DateTimeOffset.UtcNow,[new(post.Aid,post.Bvid,post.Title,-2,reason)],
                    [new(season,"测试",0,0,[],true)],1);
                Check(!Store.AutomaticReview(restricted,directory),$"{pattern} 不得自动处理 {reason}");
            }
            Console.WriteLine($"PASS {pattern} · 曾公开稿完成 {pattern.Length/3} 轮，最长退回再回基础版，原片追溯和保护有效");
            return;
        }
        Check(stopped.Action==NativeReview.Stop&&stopped.Attempt==2&&
              !stopped.CanEdit&&!stopped.CanSubmitRevision&&stopped.Tail==""&&!stopped.HadPublicReceipt&&
              stopped.Observe(-2,"审核退回").Action==NativeReview.Stop&&
              stopped.Observe(-2,"露点").Action==NativeReview.SexualHold&&
              (shared==null?!Store.StopUpload(db.NativeReviews(uid)):db.NativeSeriesHolds(uid).Length==0)&&
              (multipart?stopped.AutoSplit is {Automatic:true}:stopped.AutoSplit==null),
              $"{pattern} 普通末档计次或分 P 准入错误 {stopped.Action}/{stopped.Attempt}");
        if(multipart)FinishSplit(folder,db,post,stopped,source,sourceDigest,cid,held,duringFinal);
        else Check(!held&&duringFinal==null,"普通末档不触发分 P 最终退出");
        Console.WriteLine($"PASS {pattern} · 同稿/新稿三次审核，原片追溯，重复回查，重启恢复");
    }

    static void FinishSplit(string folder,Store db,NativePost post,NativeReview stopped,string source,
        string sourceHash,long beforeCid,bool held,Action<Store,NativePost>? duringFinal){
        // Only the renderer is replaced with a deterministic manifest. The
        // edit receipts, CID readbacks and terminal observations are real.
        var selection=stopped.AutoSplit!;
        var proposal=stopped with{Action=NativeReview.ReplacedAction,Attempt=-1,BeforeRestart=stopped,RestartAid=post.Aid,
            Input=new(source,1920,1080,sourceHash),Split=selection.Recipe,SeriesChoice=true,SeriesToken=selection.Token};
        var write=typeof(Store).GetMethod("WriteReview",BindingFlags.NonPublic|BindingFlags.Instance)!;
        long[]? prior=null;
        NativeReview Current()=>db.NativeReviews(13).Single(r=>r.Aid==post.Aid);
        for(int level=0;level<=3;level++){
            Check(db.CurrentRevisionMode(proposal)&&proposal.NextAttempt==level,"未核实分 P 轮次 "+level);
            long id=700000L+post.Episode*100+level*10;
            long[] ids=[id+1,id+2];
            var parts=ids.Select((n,i)=>new EpisodePart(i+1,"第"+(i+1)+"段",Path.Combine(folder,$"part-{n}.mp4"),
                n.ToString("X64"),120*i,120){EncodedSeconds=120+level*60}).ToArray();
            var ready=proposal with{Output=parts[0].File,Digest=parts[0].Sha256,PartList=JsonSerializer.Serialize(parts)};
            write.Invoke(db,[ready]);
            var edit=db.BeginOriginalEdit(post,ready,ids[0],prior?[0]??beforeCid,ids,prior);
            var sent=db.FinishOriginalEdit(edit,NativeEditOutcome.Submitted);
            var read=NativeCreator.ParseOwnArchive(JsonSerializer.SerializeToElement(new{
                archive=new{mid=13,aid=post.Aid,bvid=post.Bvid,title=ready.SubmittedTitle,state=-1,state_desc="审核中",
                    tid=27,copyright=1,season_id=post.Collection},
                videos=ids.Select((cid,i)=>new{cid,page=i+1,mid=13,aid=post.Aid})
            }),13,post with{Title=ready.SubmittedTitle});
            Check(db.MatchOriginalEdit(post,sent,read)&&Current().SeriesRound is {} round&&
                round.Level==level&&round.AutoSplit==selection&&round.Token==selection.Token,
                $"第 {post.Episode} 集分 P {level} 档同稿全 CID 未受理");
            post=db.NativePosts(13).Single(p=>p.Aid==sent.Aid);
            prior=ids;
            Check(!db.HasSeriesStop(13,71),"仅受理未退回，不应提前停投");
            if(level==3&&duringFinal!=null){duringFinal(db,post);return;}
            var videos=db.NativePosts(13).Where(p=>p.Aid>0&&p.Collection==71)
                .Select(p=>new DirectoryVideo(p.Aid,p.Bvid,p.Title,-2,"审核退回")).ToArray();
            var directory=new CreatorDirectory(DateTimeOffset.UtcNow,videos,[new(71,"测试",0,0,[],true)],1);
            db.ObserveReviews(13,directory);
            db.ObserveReviews(13,directory);
            proposal=Current();
            Check(level<3?proposal.NextAttempt==level+1&&db.AuthorizedSeriesRevision(proposal)&&!db.HasSeriesStop(13,71):
                proposal is {Action:NativeReview.Stop,Attempt:3,HadPublicReceipt:false,SeriesRound.Level:3}&&
                db.HasSeriesStop(13,71)==held,$"第 {post.Episode} 集分 P {level} 档退回计次错误 · {proposal.Action}");
        }
    }

    internal static async Task CheckReplies(string file,string digest){
        var folder=Directory.CreateTempSubdirectory("xuji-edit-replies-");
        RuntimePaths.TestDirectory=folder.FullName;
        try{
            (string Scenario,string Outcome,string Observation,long? Code)[] cases=[
                ("ok","submitted","acknowledged",0),("nullData","submitted","accepted_without_ids",0),
                ("wrongCid","unconfirmed","receipt_ids_mismatch",0),("missingCode","unconfirmed","invalid_response",null),
                ("parameters","unconfirmed","platform_response",21001),("deniedAuth","unconfirmed","platform_response",-403),
                ("timeout","unconfirmed","transport_unknown",null),("afterCancel","unconfirmed","cancelled",null),
                ("explicitDenial","unavailable","platform_response",10000),("auth","unconfirmed","platform_pause",null),
                ("http412","unconfirmed","platform_pause",null),("http429","unconfirmed","platform_pause",null),
                ("challenge","unconfirmed","platform_pause",null),
                ("limit","rejected","frequency",99999),("quota","rejected","quota",22222)
            ];
            foreach(var (scenario,outcome,observation,code) in cases){
                string path=Path.Combine(folder.FullName,scenario+".db");
                using var store=new Store(path);
                var video=new DirectoryVideo(17,"BV0000000017","第1话【测试】",-2,"退回仅自见");
                var pending=new NativePost(99,73,1,video.Title,new string('1',64),0,"","传输中",DateTimeOffset.UtcNow);
                store.ClaimPost(pending);
                var post=store.AdvancePost(store.AdvancePost(pending,"提交待核"),"已受理",video.Aid,video.Bvid);
                var row=new NativeReview(99,73,1,17,video.Bvid,video.Title,0,false,NativeReview.First,video.Reason,file,digest){
                    Input=new(file,1920,1080,digest)};
                typeof(Store).GetMethod("WriteReview",BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(store,[row]);
                using var mock=new EditorFixture(scenario,video);
                using var client=new NativeCreator(mock,mock);
                typeof(NativeCreator).GetProperty("Account")!.SetValue(client,new NativeIdentity(99,"测试"));
                typeof(NativeCreator).GetProperty("Directory")!.SetValue(client,
                    new CreatorDirectory(DateTimeOffset.UtcNow,[video],[new(73,"测试",0,1,[17],true)],1));
                var jar=(System.Net.CookieContainer)typeof(NativeCreator).GetField("jar",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(client)!;
                jar.Add(new Uri("https://member.bilibili.com"),new System.Net.Cookie("bili_jct","test-only"));
                NativeReview? sent=null;
                try{
                    var reply=await client.EditOriginalAsync(post,row,()=>{},new Progress<NativeProgress>(),CancellationToken.None,
                        (target,before)=>sent=store.BeginOriginalEdit(post,row,target,before),
                        tag=>store.NoteOriginalDecision(sent??row,tag));
                    store.FinishOriginalEdit(sent!,reply.Outcome);
                }catch(Exception e)when(sent!=null&&NativeCreator.RequiresPause(e)){
                    if(!store.CancelRejectedOriginalEdit(sent,e))store.RecordInterruptedEdit(sent,e);
                }
                Check(sent!=null&&mock.Writes==1&&mock.Transfers==1&&
                      !store.Events().Any(e=>e.Detail.Contains("private_secret")),scenario+" 请求重放或详情泄漏");
                Evidence(path,sent!,outcome,observation,code);
                using var reopened=new Store(path);
                var saved=reopened.NativeReviews(99).Single();
                Check((saved.PendingEdit!=null)==(outcome is "submitted" or "unconfirmed")&&
                     (saved.PendingEdit==null||!saved.CanSubmitRevision),scenario+" 重启后丢失防重发状态");
            }
            Console.WriteLine($"PASS {cases.Length} 种模拟接口回复与数据库回执逐笔匹配，均只发送一次");
        }finally{
            RuntimePaths.TestDirectory=null;
            SqliteConnection.ClearAllPools();
            folder.Delete(true);
        }
    }
    static void Evidence(string database,NativeReview row,string outcome,string? observation,long? code){
        using var connection=new SqliteConnection("Data Source="+database);
        connection.Open();
        var receipt=row.PendingEdit!;
        using var cmd=connection.CreateCommand();
        cmd.CommandText="""
            SELECT outcome,observation,response_code FROM native_edit_attempts
            WHERE uid=$u AND aid=$a AND season=$s AND ep=$e AND before_cid IS $b AND target_cid=$c
              AND sent=$t AND payload_revision=$p
            """;
        cmd.Parameters.AddWithValue("$u",row.Uid);
        cmd.Parameters.AddWithValue("$a",row.Aid);
        cmd.Parameters.AddWithValue("$s",row.Collection);
        cmd.Parameters.AddWithValue("$e",row.Episode);
        cmd.Parameters.AddWithValue("$b",(object?)receipt.BeforeCid??DBNull.Value);
        cmd.Parameters.AddWithValue("$c",receipt.Cid);
        cmd.Parameters.AddWithValue("$t",receipt.Sent.ToString("O"));
        cmd.Parameters.AddWithValue("$p",receipt.PayloadRevision);
        using var r=cmd.ExecuteReader();
        Check(r.Read()&&r.GetString(0)==outcome&&(r.IsDBNull(1)?null:r.GetString(1))==observation&&
            (r.IsDBNull(2)?(long?)null:r.GetInt64(2))==code&&!r.Read(),"未持久记录唯一编辑凭据 "+outcome+" / "+observation);
    }
    static void CheckFences(Store db,NativePost post,NativeReview row,string database){
        var parse=typeof(NativeCreator).GetMethod("Data",BindingFlags.Static|BindingFlags.NonPublic)!
            .CreateDelegate<Func<JsonElement,string,JsonElement>>();
        var attempts=new List<(NativeReview Sent,string Label,long? Code)>();
        foreach(string response in new[]{"""{"code":137022,"message":"投稿过于频繁"}""",
                """{"code":123456,"message":"今日投稿数量已达到上限"}""","""{"code":-101}"""}){
            using var json=JsonDocument.Parse(response);
            var sent=db.BeginOriginalEdit(post,row,4444);
            Check(!db.CancelRejectedOriginalEdit(sent,new TimeoutException()),"网络失败不能解除预留");
            try{parse(json.RootElement,"/x/vu/web/edit");throw new Exception("明确拒绝未抛错");}
            catch(InvalidDataException rejection){
                Check(db.CancelRejectedOriginalEdit(sent,rejection)&&!db.CancelRejectedOriginalEdit(sent,rejection)&&
                    db.NativeReviews(row.Uid).Contains(row),"平台明确拒绝未回滚本次编辑预留 "+response);
                var code=json.RootElement.GetProperty("code").GetInt64();
                attempts.Add((sent,code switch{137022=>"frequency",123456=>"quota",_=>"login_required"},code==-101?null:code));
            }
        }
        // The same reserved target on a later attempt must not replace the earlier evidence.
        foreach(var (sent,label,code) in attempts)Evidence(database,sent,"rejected",label,code);
    }
}
