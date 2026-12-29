using System.Net;
using System.Reflection;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Xuji.Core;

// No server, real media or encoder. Exercise the ordinary edit preflight,
// including an approved replacement of a held single-video submission.
internal static class ReviewedSourceChecks {
    internal static async Task Run(string file,string digest){
        static void Check(bool value,string label){
            if(!value)throw new InvalidOperationException(label);
            Console.WriteLine("PASS "+label);
        }
        var original=new DirectoryVideo(17,"BV0000000017","第1话『星港』【简中字幕】",-2,"退回仅自见 · 涉嫌色情");
        var post=new NativePost(99,73,1,original.Title,new string('1',64),17,original.Bvid,"已受理",DateTimeOffset.UtcNow);
        var held=new NativeReview(99,73,1,17,original.Bvid,original.Title,2,false,NativeReview.SexualHold,original.Reason);
        var approved=new ReviewedSource(post,"test",123,1,-2,original.Reason,Path.Combine(Path.GetDirectoryName(file)!,"原片.mp4"),
            new string('2',64),new string('3',64),file+".backup",new string('4',64),null,null,null);
        var row=held with{Action=NativeReview.ReplacedAction,RestartAid=17,Attempt=-1,BeforeRestart=held,
            Input=new(approved.File,1920,1080,approved.Hash),Output=file,Digest=digest,Reviewed=approved};
        row=JsonSerializer.Deserialize<NativeReview>(JsonSerializer.Serialize(row))!;
        Check(row.Reviewed==approved&&row.ReviewedRestart&&approved.Matches(row)&&row.NextAttempt==0&&
            row.Tail=="快速上传.mp4"&&row.Split==null,"审阅通过后重开沿用核准新原片，从普通基础版开始");
        Check(!approved.Matches(row with{Input=row.Input! with{Digest=approved.Previous}})&&
            !approved.Matches(row with{Uid=100})&&!approved.Matches(row with{Episode=2})&&
            !approved.Matches(row with{BeforeRestart=held with{Reason="退回仅自见 · 版权限制"}}),
            "换回旧原片、换号、错集或旧回执改变不能承接审阅授权");
        var generic="退回仅自见 · 稿件中发现问题。";
        Check(row.Observe(-2,generic)==row&&row.Observe(-2,"退回仅自见 · 另有版权限制")!=row&&
            row.Observe(0,"开放浏览").Action==NativeReview.Public,"列表占位保留已核换片，限制改变和原稿恢复公开停止重试");
        var accepted=post with{Aid=18,Bvid="BV0000000018",Sha256=digest,Updated=DateTimeOffset.UtcNow};
        var retry=new NativeReview(99,73,1,18,accepted.Bvid,accepted.Title,0,false,"待回查",""){
            Replaces=new("test",123,1,73,1,17,post.Bvid),Reviewed=approved.BindAccepted(row,accepted)};
        Check(retry.Observe(-2,"退回仅自见").Action==NativeReview.First&&
            (retry with{Reviewed=null}).Observe(-2,"退回仅自见").Action!=NativeReview.First&&
            retry.Reviewed.Binds(retry,accepted)&&!retry.Reviewed.Binds(retry,accepted with{Sha256=post.Sha256}),
            "换片另稿受理后只凭本次完备回执进入普通第一档");
        var isolated=Directory.CreateTempSubdirectory("xuji-reviewed-");
        RuntimePaths.TestDirectory=isolated.FullName;
        try{
            var path=Path.Combine(isolated.FullName,"reviewed.db");
            using var db=new Store(path);
            db.UpsertLibraryShow("test","星港","星港",[],"73");
            db.SaveBangumiCalendar([new(123,"星港","星港",3,2026)]);
            db.BindBangumi("test",123);
            foreach(var key in new[]{"tracking","download","upload"})db.SetPermission("test",key,true);
            var claim=post with{Aid=0,Bvid="",Stage="传输中"};
            db.ClaimPost(claim);
            var live=db.AdvancePost(db.AdvancePost(claim,"提交待核"),"已受理",post.Aid,post.Bvid);
            CreatorDirectory DirectoryFor(DirectoryVideo video)=>new(DateTimeOffset.UtcNow,[video],[new(73,"星港",0,0,[],true)],1);
            db.ObserveReviews(99,DirectoryFor(original));
            var hold=db.PostingHolds(99).Single();
            var view=DirectoryFor(original with{Reason=generic});
            var plan=db.MosaicPlan(99,hold,view);
            Check(plan is {Recipe:null,Selection:null,Cids:null,State:-2,KeepRound:false}&&plan.Mode=="普通投稿",
                "当前无分 P 选择，普通原稿的审阅窗显示普通基础版");
            var pinned=approved with{Held=live,Season=plan.Season};
            var ready=row with{BeforeRestart=hold.Review,Reviewed=pinned};
            typeof(Store).GetMethod("WriteReview",BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(db,[ready]);
            db.ObserveReviews(99,view);
            Check(db.NativeReviews(99).Single()==ready&&db.CurrentRevisionMode(ready)&&
                !db.CurrentRevisionMode(ready with{Reviewed=pinned with{Season=plan.Season+1}}),
                "审核目录刷新保留已审阅换片，季号不同不能承接");
            var sent=db.BeginOriginalEdit(live,ready,22,11);
            using var reopened=new Store(path);
            var pending=reopened.NativeReviews(99).Single();
            var read=new NativeArchiveReadback(99,17,live.Bvid,live.Title,-30,"审核中","",1,600,22,1,1,false,true){OwnerConfirmed=true};
            Check(pending==sent&&!reopened.MatchOriginalEdit(live,pending,read with{Cid=11})&&
                !reopened.MatchOriginalEdit(live,pending,read with{Uid=100})&&reopened.MatchOriginalEdit(live,pending,read),
                "重开后仅核销同一账号、原稿和新 CID，旧 CID 不算新片");
            var edited=reopened.NativePosts(99).Single();
            var current=reopened.NativeReviews(99).Single();
            Check(edited.Aid==post.Aid&&edited.Sha256==digest&&current is {Attempt:0,RestartAid:0,BeforeRestart:null,
                Reviewed:{Accepted:not null} active}&&active.Binds(current,edited)&&active.Hash==approved.Hash,
                "同 AID 编辑受理后保留打码源摘要，普通档位归零");
            reopened.ObserveReviews(99,DirectoryFor(original with{Reason="退回仅自见"}));
            var returned=reopened.NativeReviews(99).Single();
            Check(returned.Action==NativeReview.First&&returned.CanEdit&&returned.Reviewed==current.Reviewed,
                "同稿换片再退回接普通第一档，不继承旧稿退回次数");
            var longer=new CutResult(file+".long",new string('6',64),null!){
                Source=approved.File,SourceWidth=1920,SourceHeight=1080};
            bool rejected=false;
            try{reopened.SaveRevision(returned,longer,approved.Previous);}
            catch(InvalidDataException){rejected=true;}
            Check(rejected&&reopened.NativeReviews(99).Single()==returned,"旧原片的延迟出片不得覆盖审阅结果");
            reopened.SaveRevision(returned,longer,approved.Hash);
            Check(reopened.NativeReviews(99).Single().Input?.Digest==approved.Hash,"再次加长只绑定已审阅的新原片");
            reopened.ObserveReviews(99,DirectoryFor(original));
            var secondHold=reopened.PostingHolds(99).Single();
            var prior=secondHold.Review!;
            var priorSource=prior.Reviewed!;
            var again=reopened.MosaicPlan(99,secondHold,DirectoryFor(original));
            string latestHash=new('8',64),confirmation=new('9',64);
            ReviewedSource Replace(string sha,string version,bool changed=true)=>
                priorSource.ConfirmChangedFile(prior,edited,again,(priorSource.File,sha,changed),version,null);
            foreach(var invalid in new[]{(approved.Hash,confirmation,true),(approved.Previous,confirmation,true),
                (latestHash,priorSource.Inspection,true),(latestHash,"",true),(latestHash,confirmation,false)}){
                bool refused=false;
                try{Replace(invalid.Item1,invalid.Item2,invalid.Item3);}
                catch(InvalidDataException){refused=true;}
                Check(refused&&reopened.PostingHolds(99).Single()==secondHold,"仅手动换文件、旧摘要或过期核准均不解禁");
            }
            var manual=Replace(latestHash,confirmation);
            var restored=prior with{Attempt=-1,Action=NativeReview.ReplacedAction,BeforeRestart=prior,RestartAid=edited.Aid,
                Input=new(priorSource.File,0,0,latestHash),Reviewed=manual};
            var persisted=JsonSerializer.Deserialize<NativeReview>(JsonSerializer.Serialize(restored))!;
            Check(persisted==restored&&manual.Matches(persisted)&&reopened.CurrentRevisionMode(persisted)&&
                manual.ManualConfirmation&&manual.Hash==latestHash&&manual.Previous==approved.Hash&&
                manual.Earlier.Contains(approved.Previous)&&manual.Earlier.Contains(approved.Hash)&&
                manual.Backup==approved.Backup&&manual.GenerationLog.Contains(approved.Inspection)&&
                !manual.Matches(restored with{BeforeRestart=prior with{Reviewed=null}}),
                "单集二次手动核准保留原备份、历次摘要和本次新原片，不能越过前代凭据");
        }finally{
            RuntimePaths.TestDirectory=null;
            SqliteConnection.ClearAllPools();
            try{isolated.Delete(true);}
            catch(Exception e)when(e is IOException or UnauthorizedAccessException){
                Console.Error.WriteLine($"审阅隔离库清理失败，保留原异常 · {e.GetType().Name}");
            }
        }
        foreach(var scenario in new[]{"ok","locked","notEditable","changedCid","wrongAccount","badReceipt","timeout"}){
            using var fixture=new EditorFixture(scenario,original);
            using var client=new NativeCreator(fixture,fixture);
            typeof(NativeCreator).GetProperty("Account")!.SetValue(client,new NativeIdentity(99,"隔离测试"));
            var directory=new CreatorDirectory(DateTimeOffset.UtcNow,[original with{Reason=generic}],[new(73,"星港",0,0,[],true)],1);
            typeof(NativeCreator).GetProperty("Directory")!.SetValue(client,directory);
            var jar=(CookieContainer)typeof(NativeCreator).GetField("jar",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(client)!;
            jar.Add(new Uri("https://member.bilibili.com"),new Cookie("bili_jct","test-only"));
            try{
                var (outcome,cid)=await client.EditOriginalAsync(post,row,()=>{},new Progress<NativeProgress>(),default,
                    (next,before)=>{
                        if(next!=22||before!=11||fixture.Reserved)throw new Exception("登记的 CID 不匹配");
                        fixture.Reserved=true;
                    });
                var expected=scenario switch{
                    "ok"=>NativeEditOutcome.Submitted,"notEditable"=>NativeEditOutcome.Unavailable,
                    "timeout" or "badReceipt"=>NativeEditOutcome.Unconfirmed,_=>NativeEditOutcome.NeedsAttention};
                bool wrote=expected is NativeEditOutcome.Submitted or NativeEditOutcome.Unconfirmed;
                Check(expected==outcome&&fixture.Reserved==wrote&&fixture.Writes==(wrote?1:0)&&
                    cid==(wrote?22:0)&&scenario!="wrongAccount","已审阅普通换片原稿优先 · "+scenario);
            }catch(Exception ex)when(scenario=="wrongAccount"&&NativeCreator.NeedsLogin(ex)){
                Check(fixture.Transfers==0&&fixture.Writes==0,"审阅换片复核身份变化不传输");
            }
        }
    }
}
