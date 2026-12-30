using System.Reflection;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Xuji.Core;

internal static partial class DeletedReceiptChecks {
    // A fake owner endpoint, a private fixture DB and synthetic CID sequences.
    // No files are opened, and Probe fails on every non-GET request.
    static async Task DeletedCopyright(string path,Action<bool,string> check){
        if(string.IsNullOrEmpty(RuntimePaths.TestDirectory)||Path.GetDirectoryName(Path.GetFullPath(path))!=RuntimePaths.TestDirectory||
           File.Exists(path))throw new InvalidOperationException("仅限隔离资料库");
        using var db=new Store(path);
        const string show="90312",generic="退回仅自见 · 稿件中发现问题。";
        db.UpsertLibraryShow(show,"星港","星港",[],"72");
        db.SaveBangumiCalendar([new(100,"星港","星港",3,2026)]);
        db.BindBangumi(show,100);
        foreach(var key in new[]{"tracking","download","upload"})db.SetPermission(show,key,true);
        db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));
        var now=DateTimeOffset.UtcNow;
        var directory=new CreatorDirectory(now.AddMinutes(-9),[new(1,Code(1),Title(1),0,"开放浏览")],
            [new(72,"全12集【星港】【简中字幕】周三更新",0,1,[1],true)],1);
        void Sql(string text,params object[] values){
            using var sql=new SqliteConnection("Data Source="+path);
            sql.Open();
            using var cmd=sql.CreateCommand();
            cmd.CommandText=text;
            for(int i=0;i<values.Length;i++)cmd.Parameters.AddWithValue("$"+i,values[i]);
            cmd.ExecuteNonQuery();
        }
        NativePost Post(int ep)=>db.NativePosts(Uid).Single(p=>p.Aid==ep);
        NativeReview Review(int ep)=>db.NativeReviews(Uid).Single(r=>r.Aid==ep);
        void Save(NativeReview row)=>Sql("UPDATE native_reviews SET record=$1 WHERE aid=$0",row.Aid,JsonSerializer.Serialize(row));
        foreach(int ep in new[]{2,3,4,5,6,7,9,10,11}){
            var claim=new NativePost(Uid,72,ep,Title(ep),ep.ToString("X64"),0,"","传输中",now.AddMinutes(-30));
            db.ClaimPost(claim);
            db.AdvancePost(claim,"已受理",ep,Code(ep));
            Sql("UPDATE native_posts SET updated=$0 WHERE aid=$1",now.AddMinutes(-24).ToString("O"),ep);
            Save(Review(ep) with{Action=NativeReview.First,Reason=ep==3?"退回仅自见 · 版权原因":generic});
        }
        var live=directory with{Captured=now.AddMinutes(-12),Videos=[..directory.Videos,
            ..new[]{4,5,6}.Select(ep=>new DirectoryVideo(ep,Code(ep),Title(ep),-2,generic))]};
        foreach(int ep in new[]{4,5,6}){
            var listed=live.Videos.Single(v=>v.Aid==ep);
            var detail=new NativeArchiveReadback(Uid,ep,Code(ep),Title(ep),-2,"退回仅自见","版权原因",1,1200,331,27,1,true,false)
                {OwnerConfirmed=true};
            db.ObserveCopyrightDetail(Post(ep),Review(ep),live,listed,detail);
            db.ObserveCopyrightDetail(Post(ep),Review(ep),live,listed,detail);
        }
        check(db.CopyrightEpisodes(Uid,show,100,1,72).SequenceEqual([4,5,6])&&db.SeriesSplitSettings(Uid).Length==1&&
            db.MissingReceiptDiagnostics(Uid).Count(x=>x.Code=="Copyright")==3,"本人明确退回只计不同集，三次转分 P 仍保护原稿");
        db.SetSeriesSplit(Uid,show,100,72,directory,null);
        db.SetSeriesSplit(Uid,show,100,72,directory,EpisodeSplit.DefaultSeries);
        var token=db.SeriesSplitSettings(Uid).Single().Token;
        check(db.CopyrightEpisodes(Uid,show,100,1,72).Length==0&&db.RemovedCopyrightProtected(Post(4))&&
            !db.RemovedCopyrightProtected(Post(4) with{Sha256=new string('E',64)})&&
            !db.RemovedCopyrightProtected(Post(4) with{Title=Title(6)})&&!db.RemovedCopyrightProtected(Post(4) with{Uid=Uid+1}),
            "手动换模式仅重置计数，限制绑定原账号、稿件、标题和文件");
        var expected=new Dictionary<int,NativeReview>();
        foreach(int ep in new[]{7,9,10,11}){
            var post=Post(ep);
            long[] ids=Enumerable.Range(1,12).Select(i=>ep*100L+i).ToArray();
            var parts=ids.Select((cid,i)=>new EpisodePart(i+1,"分段","private-file"+i,
                i==0?post.Sha256:cid.ToString("X64"),120*i,120){UploadedCid=cid}).ToArray();
            var accepted=new NativeSeriesRound(token,show,100,1,"private-original",new string('A',64),EpisodeSplit.DefaultSeries,
                1,post.Sha256,JsonSerializer.Serialize(ids));
            if(ep==10)parts[2]=parts[2] with{UploadedCid=ids[1]};
            typeof(Store).GetMethod("WritePartManifest",BindingFlags.Instance|BindingFlags.NonPublic)!
                .Invoke(db,[post,new[]{ep},parts,accepted.SourceHash]);
            expected[ep]=Review(ep) with{Attempt=-1,Action=NativeReview.ReplacedAction,RestartAid=ep,
                SeriesChoice=true,SeriesToken=token,SeriesRound=accepted,Split=accepted.Recipe(2)};
            Save(expected[ep]);
        }
        db.StartDrill();
        using var host=new Probe();
        using var client=new NativeCreator(host,host);
        void Assign(string property,object value)=>typeof(NativeCreator).GetProperty(property,
            BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public)!.SetValue(client,value);
        Assign("Account",new NativeIdentity(Uid,"测试"));
        Assign("MemberChecks",(1,0));
        var grant=NativeAutoSlot.Arm(db,Uid,null,true,DateTimeOffset.UtcNow,true);
        Task<RemovedReceiptReport> Read(int minutes){
            var data=directory with{Captured=now.AddMinutes(-minutes)};
            Assign("Directory",data);
            return db.RecoverDeletedReceiptsAsync(client,Uid,data,grant,default);
        }
        object Detail(int ep,string reason)=>new{code=0,data=new{
            archive=new{mid=Uid,aid=ep,bvid=Code(ep),title=Title(ep),state=-100,state_desc="已删除",reject_reason=reason}}};
        host.Answer=ep=>ep switch{
            2=>Detail(ep,"版权原因"),
            7=>Detail(ep,"建议您获取版权方授权，或更换题材 private-token"),
            9=>Detail(ep,""),
            11=>new{code=-404,message="稿件不存在"},
            _=>throw new Exception("不得复查已知限制或损坏的分 P 回执")};
        var first=await Read(9);
        var results=db.MissingReceiptDiagnostics(Uid);
        check(first is {Read:4,Released:0,Continued:0,Remaining:0,Waiting:1}&&host.Reads.Order().SequenceEqual([2,7,9,11])&&
            (await Read(9)).Read==0,$"已明确版权的稿件和 CID 不一致的稿件不回读，同一快照不重读 {first} 已查 {string.Join(',',host.Reads)}");
        check(new[]{2,3,4,5,6,7}.All(ep=>db.RemovedCopyrightProtected(Post(ep))&&
            results.Single(r=>r.Aid==ep) is {Code:"Copyright",Result:"Protected",ConfirmedRights:true} record&&record.Message.Contains("不自动重投"))&&
            results.Single(r=>r.Aid==7).Evidence is {Deleted:true}&&db.CopyrightEpisodes(Uid,show,100,1,72).Length==0&&
            !JsonSerializer.Serialize(results).Contains("private-"),"被删除的版权原稿仍保留明确提示，重复观察不造新计票或输出原始文本");
        var blank=results.Single(r=>r.Aid==9);
        check(blank is {Result:"Protected",Evidence:{Deleted:true},ConfirmedRights:false}&&blank.Message.Contains("短片尾")&&blank.Message.Contains("12 段")&&
            !db.RemovedCopyrightProtected(Post(9))&&results.Single(r=>r.Aid==11).Evidence is {Deleted:false}&&
            results.All(r=>r.Aid!=10),"本人删除无理由只保留原档与分段，不猜版权，孤立 -404 不能确认删除，损坏的 CID 不显示为完整");
        Sql("UPDATE native_missing_receipts SET checked=$0 WHERE aid=11",now.AddMinutes(-5).ToString("O"));
        check((await Read(5)) is {Read:1,Released:0,Continued:0,Remaining:0}&&(await Read(2)).Read==0&&
            db.MissingReceiptDiagnostics(Uid).Single(r=>r.Aid==11) is {Result:"Protected",Evidence:{Deleted:false}},
            "分 P 两次独立 -404 仍保留旧稿和未知原因，不伪造平台删除");
        using var reopened=new Store(path);
        check(expected.All(x=>reopened.NativeReviews(Uid).Single(r=>r.Aid==x.Key)==x.Value)&&
            new[]{7,9,11}.All(ep=>reopened.PriorSeriesParts(Post(ep),Review(ep))?.Length==12)&&
            reopened.RemovedCopyrightProtected(Post(2))&&reopened.RemovedCopyrightProtected(Post(7))&&
            reopened.NativePosts(Uid).Length==9,"重开仍保留已受理档、待出片档、原回执和完整 CID 向量，未改写为普通稿");
        // Older releases persisted both rights complaints and explicit returns
        // as CopyrightReturn. The original, matching review disambiguates them.
        var disputed=Review(3) with{Reason="原稿详情已确认权利投诉 · private-review"};
        Save(disputed);
        var reason=db.MissingReceiptDiagnostics(Uid).Single(r=>r.Aid==3);
        check(reason is {Result:"Protected",ConfirmedRights:true}&&reason.Message.Contains("权利投诉")&&
            !reason.Message.Contains("曾因版权退回")&&!reason.Message.Contains("private-")&&
            db.RemovedCopyrightProtected(Post(3)),"旧版版权标记按同稿回执恢复投诉原因，不重投、不泄露原文");
        Save(disputed with{Title="不同稿件"});
        check(!db.MissingReceiptDiagnostics(Uid).Any(d=>d.Aid==3&&d.Message.Contains("权利投诉")),
            "同号但标题变化的旧审核记录不提供投诉说明");
        check(!Store.RemovedCopyrightReason("请填写版权类型")&&!Store.RemovedCopyrightReason("没有版权问题")&&
            !Store.RemovedCopyrightReason("版权说明")&&Store.RemovedCopyrightReason("版\u200B权 原因"),
            "版权类型、普通声明和否定语句不触发明确退回，规范化真实退回说明");
    }
}
