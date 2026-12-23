using Microsoft.Data.Sqlite;
using Xuji.Core;
public static class OutputHoldTests {
    public static async Task Run(string temp,string ffmpeg,string ffprobe,Action<bool,string> check){
        var root=Directory.CreateDirectory(Path.Combine(temp,"xuji-hold-"+Guid.NewGuid().ToString("N"))).FullName;
        var db=Path.Combine(root,"offline.db");
        var platform=db+".simulated-platform.db";
        using var s=new Store(db);
        void Test(bool ok,string message)=>check(ok,"08-46.01 "+message);
        void Sql(string file,string statement,params string[] values){
            using var link=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=file}.ToString());
            link.Open();using var q=link.CreateCommand();q.CommandText=statement;
            for(int i=0;i<values.Length;i++)q.Parameters.AddWithValue("$"+i,values[i]);q.ExecuteNonQuery();
        }
        bool Denied(CleanupItem row,bool restore=false){
            try{s.MoveGeneratedOutput(row,restore);return false;}
            catch(Exception e)when(e is InvalidOperationException or IOException or System.ComponentModel.Win32Exception){return true;}
        }
        CleanupItem Read()=>s.GeneratedOutputs().Single();
        Test(s.GeneratedOutputs().Length==0&&!File.Exists(platform),"空库不扫描用户文件、不建模拟平台");
        var id=await s.GenerateFixtureOutput(ffmpeg,ffprobe);
        Test(!Read().CanHold,"待渲染不可隔离");
        s.StartDrill();await RenderQueueRunner.RunOne(db,default);
        var job=s.RenderJobs().Single();
        var file=job.Output;var digest=MediaEngine.Hash(file);
        var source=MediaEngine.Hash(job.Source);var tail=MediaEngine.Hash(job.Tail);
        Test(!Read().CanHold&&job.State=="completed","真实出片无回执仍保留");
        s.SetPermission(job.Show,"upload",true);
        s.BindDelivery(id,1,1);
        var transport=new DurableOfflinePlatform(platform);
        await s.ProcessDelivery(transport,default);
        Test(!Read().CanHold&&s.Deliveries().Single().State=="回读一致","独立回读成功但在审仍保留");
        s.PublishSample(id);
        Test(!Read().CanHold,"已公开未入集不隔离");
        s.ApplySampleOrder(id,s.SampleSnapshot(id));
        Test(!Read().CanHold,"已排序未完成全季复核不放行");
        void Audit(){s.RequestSeasonAudit(id);s.AuditNextSeason(DateTimeOffset.UtcNow);}
        Audit();
        var row=Read();
        if(!row.CanHold)throw new Exception(row.Reason);
        Test(row.Bytes==new FileInfo(file).Length&&row.Hash==digest&&row.Reason.Contains("全序复核"),"唯一公开、排序及全季复核后展示路径、大小、依据");
        Test(Denied(row with{Path=job.Source})&&File.Exists(job.Source),"伪造路径不能移动原素材");
        Sql(db,"UPDATE render_jobs SET output=$0",job.Tail);
        Test(!Read().CanHold,"任务被改指尾段时保护");
        Sql(db,"UPDATE render_jobs SET output=$0",file);
        s.SetRenderLock(job,true);Test(!Read().CanHold,"人工锁定优先于成片回收");s.SetRenderLock(job,false);
        var token=s.TryAcquireLease("transfer:output","fixture",DateTimeOffset.UtcNow,TimeSpan.FromMinutes(1))!;
        Test(!Read().CanHold,"活跃传输租约保护成片");s.ReleaseLease(token);
        var original=File.ReadAllBytes(file);
        original[^1]^=1;File.WriteAllBytes(file,original);
        Test(!Read().CanHold,"同长度成片改写禁止隔离");
        original[^1]^=1;File.WriteAllBytes(file,original);
        Sql(db,"UPDATE season_audit SET last_check=last_check-3000000");
        Test(!Read().CanHold,"过期巡检不能授权隔离");
        Audit();row=Read();
        Sql(platform,"UPDATE sample_public SET position=NULL");
        Test(Denied(row)&&File.Exists(file),"确认前独立平台成员发生变化立即阻断");
        Sql(platform,"UPDATE sample_public SET position=1");
        Test(Denied(row),"失败后的旧预览不可重复执行");
        var held=s.MoveGeneratedOutput(Read(),false);
        Test(held.CanRestore&&!held.CanHold&&held.ReleasedBytes==0&&!File.Exists(file)&&MediaEngine.Hash(held.Path)==digest,"实际成片按句柄移入同卷隔离，不报告磁盘释放");
        using(var other=new Store(db))Test(other.GeneratedOutputs().Single().CanRestore,"重开从持久记录找到已隔离件");
        original[^1]^=1;File.WriteAllBytes(held.Path,original);
        Test(!Read().CanRestore&&Denied(held,true),"隔离件等长改写后不允许还原");
        original[^1]^=1;File.WriteAllBytes(held.Path,original);
        File.WriteAllText(file,"protect me");
        Test(!Read().CanRestore&&Denied(held,true)&&File.ReadAllText(file)=="protect me","恢复时不覆盖同名文件");
        File.Move(file,file+".collision");
        Sql(db,"UPDATE fixture_output_moves SET result='待复核' WHERE result='已隔离'");
        Test(Read().CanRestore,"改名后中断可凭原始存根再次核对");
        Sql(platform,"UPDATE sample_public SET position=NULL");
        var restored=s.MoveGeneratedOutput(Read(),true);
        Test(restored.Path==file&&MediaEngine.Hash(file)==digest&&!File.Exists(held.Path),"恢复不依赖平台状态，成片原位字节一致");
        Test(MediaEngine.Hash(job.Source)==source&&MediaEngine.Hash(job.Tail)==tail&&transport.SubmitCalls==1,"源片尾段未改、全过程不重复提交");
        Test(s.Events().Count(x=>x.Kind=="FIXTURE_OUTPUT_MOVE")==2&&s.RenderJobs().Single()==job,"每次完成动作留证，任务记录未重置");
        Sql(platform,"UPDATE sample_public SET position=1");
        var accepted=s.Submissions().Single();
        var review=new ReviewEvidence(accepted,-2,"标题错误","离线样片",Terminal:true);
        s.RecordReview(review);
        Test(!Read().CanHold&&s.CorrectionCandidates("标题").Count==1,"已退回的可修正稿保留补档材料");
        s.RecordReview(review with{State=0,Reason="已公开"});
        Test(Read().CanHold,"重新核实公开且无修订依赖后方可隔离");
        s.EnqueueRender(job.Show,file,job.Tail,Path.Combine(root,"next","output.mp4"),ffmpeg,ffprobe);
        Test(!Read().CanHold&&s.GeneratedOutputs().Length==1,"其他任务引用成片作为源时保护，普通入队不取得隔离资格");
        s.Stop();
    }
}
