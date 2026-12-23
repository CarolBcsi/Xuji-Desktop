using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Xuji.Core;

public static class RetirementTests {
    public static async Task Run(string temp,string worker,string ffmpeg,Action<bool,string> check){
        void Assert(bool ok,string label)=>check(ok,"07-43 清退 "+label);
        static bool Denied(Action a){try{a();return false;}catch(InvalidOperationException){return true;}}
        const string account="xuji-offline-media",show="Alpha",other="Zulu";
        string folder=Directory.CreateDirectory(Path.Combine(temp,"retire-"+Guid.NewGuid().ToString("N"))).FullName;
        string file=Path.Combine(folder,"store.db");
        string input=Directory.CreateDirectory(Path.Combine(folder,"originals")).FullName;
        string src=Path.Combine(input,"sample.mp4"),tail=Path.Combine(input,"ending.mp4");
        string Output(string name)=>Path.Combine(folder,"out",name+".mp4");
        string probe=Path.Combine(Path.GetDirectoryName(Path.GetFullPath(ffmpeg))!,"ffprobe.exe");
        foreach(var path in new[]{src,tail})
            await MediaEngine.Run(ffmpeg,["-nostdin","-v","error","-n","-f","lavfi","-i","testsrc2=size=1920x1080:rate=24","-f","lavfi","-i","sine=frequency=440:sample_rate=48000","-t",path==src?"6":"1","-c:v","libx264","-pix_fmt","yuv420p","-c:a","aac",path]);
        var hash=MediaEngine.Hash(src);
        using var s=new Store(file);
        s.ConfigureEncoder(Path.GetFullPath(ffmpeg));
        var now=DateTimeOffset.UtcNow;
        SiteDetail d=new(show,"追番清退",2,"日本",2,"ok",[1,2,3,4,5,6,7,8,9],[],[],[],[]);
        s.RecordScan(new("site","main",now,[1,2,3,4,5,6,7],[d]),now);
        s.ConfirmDiscovery("site",show,2,now);
        s.UpsertLibraryShow(other,"保留番","",[],"");
        foreach(var id in new[]{show,other})foreach(var k in new[]{"tracking","download","upload"})s.SetPermission(id,k,true);
        s.SetFullCompletion(show,true);s.StartDrill();
        var gen=s.Control().Generation;
        var gaps=s.DiscoveryQueue(now).ToDictionary(g=>g.Episode);
        var drop=Directory.CreateDirectory(Path.Combine(folder,"drop")).FullName;
        s.WatchInbox([gaps[1],gaps[7]],drop,tail,true,gen);
        var copy=s.AddIntake(gaps[8],src,tail,true,gen);
        using(var conn=new SqliteConnection("Data Source="+file)){
            conn.Open();
            using var cmd=conn.CreateCommand();
            cmd.CommandText="UPDATE local_intake SET state='retry',due=4000000000000 WHERE episode=8";
            cmd.ExecuteNonQuery();
        }
        long aid=9000;
        ReviewEvidence Row(int ep, string previous=""){
            long n=++aid;
            var a=s.BeginOfflineSubmission(account,show,2,ep,"v"+n,gen).Attempt;
            s.AcceptOfflineReceipt(a,n,"BV"+n.ToString("D10"),DateTimeOffset.UtcNow);
            return new(s.Submissions().Single(x=>x.Attempt==a),-2,"标题不符","版本"+n,true,true,previous);
        }
        ReviewEvidence Last(int ep){
            string previous="";
            for(int i=0;i<3;i++){
                var row=Row(ep,previous);s.RecordReview(row);previous=row.Receipt.Attempt;
            }
            return Row(ep,previous);
        }
        var first=Last(1);
        s.RecordReview(first);s.RecordReview(first);
        Assert(s.ReviewBlocks().Count==1&&!s.IsReviewBlocked(show),"同集多次回执仅计一集");
        Assert(s.Inbox().Single(x=>x.Gap.Episode==1).Status=="已取消"&&s.Inbox().Single(x=>x.Gap.Episode==7).Status=="等待","单集停止不影响同番其他集");
        Assert(Denied(()=>s.CheckArrival(gaps[1]))&&Denied(()=>s.WatchInbox([gaps[1]],drop,tail,true,gen)),"单件和批量入口不再接收剔除集");
        Assert(Denied(()=>s.BeginOfflineSubmission(account,show,2,1,"again",gen)),"旧集禁止新增模拟投递");
        s.RecordReview(Last(2));
        var third=Last(3);
        foreach(var e in new[]{third with{Reason="标题不符，限额"},third with{Reason="标题不符，网络异常"},third with{State=null,Terminal=false}})
            Assert(!s.RecordReview(e).Block&&!s.IsReviewBlocked(show),"非终局不触发三关 "+(e.State==null?"在审":e.Reason));
        s.RecordReview(Row(4) with{State=0,Reason="稿件流量受影响"});
        Assert(!s.IsReviewBlocked(show)&&s.ReviewQueue().Any(x=>x.Traffic),"流量受影响仍公开，不视为弃集");
        var platform=new MemoryPlatform{LoseNextResponse=true};
        var flow=new OfflineSubmissionFlow(s,platform);
        var lost=await flow.Execute(account,show,2,5,"lost",gen);
        var quota=s.BeginOfflineSubmission(account,show,2,6,"quota",gen);
        s.RecordOfflineRefusal(quota.Attempt,-702);
        s.CheckQuota(account,s.QuotaFor(account)!.Due,()=>0);
        Assert(lost.State=="unknown"&&s.Submissions().Single(x=>x.Attempt==quota.Attempt).State=="retry_ready","保留未决回执与独立限额重试");
        long Enqueue(string id,string name)=>s.EnqueueRender(id,src,tail,Output(name),ffmpeg,probe);
        long running=Enqueue(show,"running"),queued=Enqueue(show,"queued"),unrelated=Enqueue(other,"other");
        var late=s.BeginOfflineSubmission(account,show,2,9,"late",gen);
        s.SetScopePaused("upload","",true);
        var start=new ProcessStartInfo(Path.GetFullPath(worker)){UseShellExecute=false,CreateNoWindow=true};
        start.ArgumentList.Add("--db");start.ArgumentList.Add(file);
        using var child=Process.Start(start)!;
        try{
            await RuntimePaths.Send(file,"status");
            var watch=Stopwatch.StartNew();
            while(s.RenderJobs().Single(x=>x.Id==running).State=="queued"&&watch.Elapsed.TotalSeconds<20)await Task.Delay(10);
            var claimed=s.RenderJobs().Single(x=>x.Id==running);
            Assert(claimed.State=="running"&&!child.HasExited,"独立 Worker 已领取实际媒体任务");
            var blocked=s.RecordReview(third);
            var blocks=s.ReviewBlocks();
            var whole=blocks.Single(x=>x.Season==0);
            Assert(blocked.Block&&blocks.Count==4&&s.Shows().Single(x=>x.Id==show) is {Tracking:false,Download:false,Upload:false},"第三个不同集触发整番三关");
            Assert(blocks.Where(x=>x.Season>0).Select(x=>x.Episode).Order().SequenceEqual([1,2,3])&&blocks.All(x=>x.Name=="追番清退"&&x.Reason!=""&&x.Label.Contains(x.At[..10])),"剔除名单保留名称、原因、日期、季集");
            Assert(s.ReviewStopSummary(whole).Contains("渲染 2")&&s.Events().Count(x=>x.Kind=="REVIEW_RETIRE")==3,"清退台账按范围留痕");
            Assert(!s.RenderStillAllowed(claimed)&&s.RenderJobs().Where(x=>x.Show==show).All(x=>x.State=="cancelled"&&x.Error=="审核剔除"),"跨进程撤销运行中和排队中的渲染");
            Assert(s.Intakes().Single(x=>x.Id==copy) is {State:"review",Bind:false} retry&&retry.Due==DateTimeOffset.UnixEpoch&&Denied(()=>s.RetryIntake(copy)),"撤销重试时钟和自动绑定，手工重试受限");
            Assert(s.Inbox().All(x=>x.Status=="已取消")&&!s.FullCompletion(show)&&Denied(()=>s.SetFullCompletion(show,true)),"撤销全部收件与整部补全资格");
            Assert(Denied(()=>s.RetryRenderJob(queued))&&Denied(()=>Enqueue(show,"extra")),"人工重渲染与直接新建受限");
            Assert(!s.BatchPermission([show],"tracking",true).Single().Success&&!s.DiscoveryQueue(DateTimeOffset.UtcNow).Any(),"批量开关和差集扫描不能恢复被剔除番");
            Assert(s.Submissions().Single(x=>x.Attempt==quota.Attempt).State=="rejected"&&s.ReviewQueue().Count==0,"剔除撤销限额重试与流量复核");
            watch.Restart();
            while(s.RenderJobs().Single(x=>x.Id==unrelated).State!="completed"&&watch.Elapsed.TotalSeconds<30&&!child.HasExited)await Task.Delay(80);
            Assert(!child.HasExited&&s.Control()==("simulation",gen)&&File.Exists(Output("other")),"无全局停机，其他番正常出片");
            Assert(!File.Exists(Output("running"))&&!File.Exists(Output("queued"))&&MediaEngine.Hash(src)==hash,"迟到回调不发布且源指纹不变");
        }finally{
            if(!child.HasExited)await RuntimePaths.Send(file,"shutdown");
            if(!child.WaitForExit(8000))throw new TimeoutException("隔离 Worker 未停止。");
        }
        s.StartDrill();
        Assert(s.Submissions().Single(x=>x.Attempt==late.Attempt).State=="unknown","在途提交转待核，重启只读回账");
        s.RecordOfflineRefusal(late.Attempt,-702);
        s.CheckQuota(account,s.QuotaFor(account)!.Due,()=>0);
        Assert(s.Submissions().Single(x=>x.Attempt==late.Attempt).State=="rejected","迟到限额仅保留拒绝证据，解除额度不复活提交");
        var recovered=await flow.Execute(account,show,2,5,"lost",s.Control().Generation);
        Assert(recovered.State=="accepted"&&platform.SubmitCalls==1,"整番剔除仍允许只读回账，不重投");
        s.Stop();
        using var reopened=new Store(file);
        Assert(reopened.IsReviewBlocked(show)&&reopened.Control().Intent=="stopped"&&reopened.ReviewStopSummary(reopened.ReviewBlocks().Single(b=>b.Season==0))!="","重开仍阻断且台账可追溯");
    }
    public static async Task Cleanup(string temp,string ffmpeg,string source,Action<bool,string> check){
        void Verify(bool value,string title)=>check(value,"07-45 旧稿 "+title);
        static bool Denied(Action action){
            try{action();return false;}
            catch(Exception e)when(e is InvalidOperationException or InvalidDataException){return true;}
        }
        const string show="ReplaceShow",account="xuji-offline-media";
        var folder=Directory.CreateDirectory(Path.Combine(temp,"旧稿演练-"+Guid.NewGuid().ToString("N"))).FullName;
        var path=Path.Combine(folder,"store.db");
        var partner=path+".simulated-platform.db";
        var hash=MediaEngine.Hash(source);
        using var s=new Store(path);
        s.ConfigureEncoder(ffmpeg);
        s.UpsertLibraryShow(show,"修订样本","",[],"");
        foreach(var key in new[]{"tracking","download","upload"})s.SetPermission(show,key,true);
        var platform=new DurableOfflinePlatform(partner);
        var flow=new OfflineSubmissionFlow(s,platform);
        s.StartDrill();
        for(var n=1;n<=3;n++){
            var old=await flow.Execute(account,show,1,n,"v"+n,s.Control().Generation);
            s.RecordReview(new(old,-2,"简介错误","初稿",true,true));
        }
        s.Stop();
        List<RevisionProof> proofs=[];
        foreach(var candidate in s.CorrectionCandidates("")){
            var input=Path.Combine(folder,$"合成 S1 第{candidate.Old.Episode:00}集.mp4");
            File.Copy(source,input);
            proofs.Add(await s.InspectRevision(new(candidate,input,"修正简介"+candidate.Old.Episode)));
        }
        await s.ConfirmRevisions(proofs,true);
        s.StartDrill();
        for(int i=0;i<10&&s.RevisionRows().Count(x=>x.State=="回读一致")<3;i++)await s.ProcessDelivery(platform,default);
        var rows=s.RevisionRows().Where(x=>x.State=="回读一致").OrderBy(x=>x.Target.Old.Episode).ToArray();
        Verify(rows.Length==3&&s.Submissions().Count==6,"三组新旧稿均有独立受理和修订证据");
        var row=rows[0];
        Verify(Denied(()=>s.StageCleanupDemo(row,"旧标题","新标题")),"未核实公开不建立演练样本");
        foreach(var entry in rows){
            var evidence=s.ReviewHistory().Last(x=>x.Evidence.Receipt.Attempt==entry.Attempt).Evidence;
            s.RecordReview(evidence with{State=0,Reason="公开",Terminal=true});
        }
        Verify(Denied(()=>s.PreviewCleanup(row))&&s.Events().Any(x=>x.Kind=="CLEANUP_SKIPPED"),"缺少独立档案跳过并留证");
        s.StageCleanupDemo(row,"原稿一","修订一");
        s.StageCleanupDemo(rows[1],"原稿二","修订二");
        s.StageCleanupDemo(rows[2],"标题 S1","标题 Ｓ１");
        Verify(Denied(()=>s.PreviewCleanup(rows[2])),"归一化同名不按标题猜测");
        var quote=s.PreviewCleanup(row);
        Verify(quote.New.Position==1&&quote.Old.Receipt.Attempt!=quote.New.Receipt.Attempt&&s.CleanupTasks().Count==0,"预览显示两组身份及顺序，不生成处置意图");
        Verify(Denied(()=>s.ApplyCleanup(quote,false))&&!s.CleanupTasks().Any(),"一般投稿权限不是逐稿授权");
        Verify(Denied(()=>s.ApplyCleanup(quote,true,true))&&!s.CleanupTasks().Any(),"先删特例单列且不执行");
        using var fixture=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=partner,Pooling=false}.ToString());
        fixture.Open();
        void Replace(RevisionListing item,bool present=true){
            using var c=fixture.CreateCommand();
            c.CommandText=present?"INSERT OR REPLACE INTO fixture_repair_listing VALUES($a,$b)":"DELETE FROM fixture_repair_listing WHERE attempt=$a";
            c.Parameters.AddWithValue("$a",item.Receipt.Attempt);
            if(present)c.Parameters.AddWithValue("$b",System.Text.Json.JsonSerializer.Serialize(item));
            c.ExecuteNonQuery();
        }
        long Count(string table){
            using var c=fixture.CreateCommand();c.CommandText="SELECT count(*) FROM "+table;return (long)c.ExecuteScalar()!;
        }
        void Skip(RevisionCleanupQuote changed,string name){
            Verify(s.ApplyCleanup(changed,true).State=="已跳过"&&Count("fixture_repair_action")==0,name);
        }
        Replace(quote.Old,false);
        Skip(quote,"确认时缺旧稿不冒充处置成功");
        Replace(quote.Old);
        Replace(quote.New with{Position=3});Skip(quote,"确认前排序变化跳过");
        Replace(quote.New with{Public=false,Position=null});Skip(quote,"新稿撤下不再保护旧稿处置");
        Replace(quote.New with{Receipt=quote.New.Receipt with{Episode=7}});Skip(quote,"新稿集号变化不执行");
        Replace(quote.New with{Receipt=quote.New.Receipt with{Aid=66}});Skip(quote,"新稿 AID 变化不执行");
        Replace(quote.New);
        Replace(quote.Old with{Receipt=quote.Old.Receipt with{Bvid="BV0000000999"}});Skip(quote,"旧稿 BVID 变化不执行");
        Replace(quote.Old);
        var sibling=s.PreviewCleanup(rows[1]).New;
        Replace(sibling with{Title="确认前改名"});Skip(quote,"同季其他成员预览后改变，旧确认失效");Replace(sibling);
        Skip(quote with{New=quote.New with{Receipt=quote.New.Receipt with{Attempt="stale"}}},"尝试关联不匹配跳过");
        Skip(quote with{Seen=quote.Seen.AddHours(-1)},"过期预览不得放行");
        s.SetPermission(show,"upload",false);Skip(quote,"确认后收回权限不执行");
        s.SetPermission(show,"upload",true);
        s.Stop();s.StartDrill();Skip(quote,"停止后重启不沿用旧授权");
        quote=s.PreviewCleanup(row);
        var task=s.ApplyCleanup(quote,true);
        Verify(task.State=="待回查"&&Count("fixture_repair_action")==1&&Count("fixture_repair_listing")==5,"模拟平台仅处置指定旧稿并原子留存操作回执");
        s.Stop();
        using(var reopen=new Store(path)){
            Verify(reopen.CleanupTasks().First().Ticket==task.Ticket&&Denied(()=>reopen.ApplyCleanup(quote,true)),"模拟响应后中断重开不重发");
            Replace(quote.Old with{Receipt=quote.Old.Receipt with{Show="Moved"}});
            Verify(reopen.RecheckCleanup(task.Ticket).State=="待核实","旧 ID 漂移到其他番并非真正消失");
            Replace(quote.Old,false);
            using(var update=fixture.CreateCommand()){
                update.CommandText="UPDATE fixture_repair_action SET ticket='uncertain'";
                update.ExecuteNonQuery();
                Verify(reopen.RecheckCleanup(task.Ticket).State=="待核实","旧稿不见但操作凭证缺失不算通过");
                update.CommandText="UPDATE fixture_repair_action SET ticket=$t";
                update.Parameters.AddWithValue("$t",task.Ticket);
                update.ExecuteNonQuery();
            }
            Replace(quote.New with{Position=null});
            Verify(reopen.RecheckCleanup(task.Ticket).State=="待核实"&&Count("fixture_repair_action")==1,"回查新稿顺序不符转人工、不补删");
            Replace(quote.New);
            Verify(reopen.RecheckCleanup(task.Ticket).State=="回查通过"&&reopen.Control().Intent=="stopped","停机下只读回查旧稿消失、新稿仍公开且顺序正确");
            Verify(reopen.RecheckCleanup(task.Ticket).State=="回查通过"&&Count("fixture_repair_action")==1,"重复回查幂等");
        }
        Verify(Count("fixture_receipts")==6&&s.Submissions().Count==6&&MediaEngine.Hash(source)==hash&&proofs.All(x=>MediaEngine.Hash(x.File)==hash),"原始文件与新旧受理回执全部保留");
    }
}
