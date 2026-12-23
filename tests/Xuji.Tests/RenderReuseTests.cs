using Microsoft.Data.Sqlite;
using Xuji.Core;

public static class RenderReuseTests {
    public static async Task Run(string ffmpeg,string ffprobe,Action<bool,string> check){
        void Assert(bool ok,string label)=>check(ok,"04-23 "+label);
        var folder=Directory.CreateTempSubdirectory("xuji-reuse-").FullName;
        var db=Path.Combine(folder,"test.db");
        using var s=new Store(db);
        var show=s.EnsureMediaFixture();
        s.SetRenderPreferences(new(){Route=RenderRoute.Standard});
        var input=Directory.CreateDirectory(Path.Combine(folder,"raw")).FullName;
        var src=Path.Combine(input,"source.mp4");var tail=Path.Combine(input,"tail.mp4");
        async Task Clip(string path,string color)=>await MediaEngine.Run(ffmpeg,[
            "-nostdin","-v","error","-n","-f","lavfi","-i",$"color={color}:size=1920x1080:rate=24:duration=1",
            "-f","lavfi","-i","sine=frequency=880:duration=1","-c:v","libx264","-pix_fmt","yuv420p","-c:a","aac",path]);
        await Clip(src,"blue");await Clip(tail,"green");
        var output=Path.Combine(folder,"done.mp4");
        long Queue()=>s.EnqueueRender(show,src,tail,output,ffmpeg,ffprobe);
        void Sql(string text){
            using var other=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=db}.ToString());
            other.Open();using var q=other.CreateCommand();q.CommandText=text;q.ExecuteNonQuery();
        }
        bool Reject(Action a){
            try{a();return false;}catch(Exception e)when(e is InvalidOperationException or IOException){return true;}
        }
        long id=Queue();
        var queued=s.RenderJobs().Single();
        s.SetRenderLock(queued,true);s.SetRenderLock(queued,true);
        using(var reader=new Store(db))Assert(reader.RenderLocked(id)&&reader.Events().Count(x=>x.Kind=="RENDER_LOCK")==1,"手动锁跨连接持久，重复确认不重复记账");
        s.StartDrill();
        Assert(s.ClaimRender()==null&&!File.Exists(output),"锁定任务不领取");
        s.SetRenderLock(queued,false);
        var running=s.ClaimRender()!;
        Assert(running!=null&&Reject(()=>s.SetRenderLock(queued,true)),"旧详情不能锁定状态已变的任务");
        if(running==null)throw new InvalidOperationException();
        s.SetRenderLock(running,true);
        Assert(!s.RenderStillAllowed(running),"执行中锁定关闭成片发布门");
        s.FinishRender(running,null,"CANCELLED");
        Assert(Reject(()=>s.RetryRenderJob(id)),"锁定期间重试被阻止");
        s.SetRenderLock(s.RenderJobs().Single(),false);
        Assert(s.ClaimRender()==null,"解锁不自动复活已取消任务");
        s.RetryRenderJob(id);
        Assert(await RenderQueueRunner.RunOne(db,default)&&File.Exists(output),"显式重试通过真实 FFmpeg 生成成片");
        var job=s.RenderJobs().Single();
        var written=File.GetLastWriteTimeUtc(output);
        await s.VerifyRenderReuse(job);
        Assert(Queue()==id&&s.RenderJobs().Count==1&&s.ClaimRender()==null&&File.GetLastWriteTimeUtc(output)==written,"相同版本配方与内容复用原成片，不重复渲染");
        var alternate=Path.Combine(input,"alternate.mp4");File.Copy(src,alternate);
        Assert(Reject(()=>s.EnqueueRender(show,alternate,tail,output,ffmpeg,ffprobe)),"同字节不同来源路径不能冒用原任务");
        foreach(var (path,name) in new[]{(src,"源文件"),(tail,"尾段"),(output,"正式成片")}){
            var data=File.ReadAllBytes(path);
            data[^1]^=1;File.WriteAllBytes(path,data);
            Assert(Reject(()=>Queue()),name+"等长篡改阻止复用");
            data[^1]^=1;File.WriteAllBytes(path,data);
        }
        File.Move(output,output+".partial");
        Assert(Reject(()=>Queue())&&s.ClaimRender()==null,"仅临时文件存在时不复用、不重渲染");
        File.Move(output+".partial",output);
        s.Stop();s.SetRenderPreferences(new(false,23));
        Assert(Reject(()=>Queue()),"新配方不复用旧版成片");
        s.SetRenderPreferences(new());
        Sql("UPDATE render_completion SET version='obsolete'");
        Assert(Reject(()=>Queue()),"旧渲染版本阻止复用");
        Sql($"UPDATE render_completion SET version='{Store.ShortRecipeVersion}'");
        Assert(Queue()==id,"恢复一致证据后只读复核通过");
        s.BindDelivery(id,1,1);
        Sql("UPDATE render_jobs SET state='queued'; DELETE FROM render_completion");
        s.StartDrill();
        Assert(s.ClaimRender()==null,"交付绑定阻止异常回退排队状态的任务再渲染");
        Sql("UPDATE render_jobs SET state='completed'");
        Assert(Reject(()=>Queue()),"缺失版本证据的历史成片不能直接复用");
        s.Stop();
    }
}
