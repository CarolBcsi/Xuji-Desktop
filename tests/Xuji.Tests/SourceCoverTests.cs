using Microsoft.Data.Sqlite;
using Xuji.Core;

public static class SourceCoverTests {
    public static async Task Run(string temp,string ffmpeg,Action<bool,string> check){
        var home=Directory.CreateDirectory(Path.Combine(temp,"source-cover-"+Guid.NewGuid().ToString("N"))).FullName;
        var input=Directory.CreateDirectory(Path.Combine(home,"合成样片")).FullName;
        var main=Path.Combine(input,"正片 红色.mp4");var tail=Path.Combine(input,"尾段 蓝色.mp4");
        var dbPath=Path.Combine(home,"cover.db");
        var probe=Path.Combine(Path.GetDirectoryName(ffmpeg)!,"ffprobe.exe");
        async Task Sample(string output,string color){
            await MediaEngine.Run(ffmpeg,["-nostdin","-v","error","-n","-f","lavfi","-i",$"color=c={color}:s=1920x1080:r=24",
                "-f","lavfi","-i","sine=frequency=490:sample_rate=48000","-t","1","-c:v","libx264","-pix_fmt","yuv420p","-c:a","aac",output]);
        }
        await Sample(main,"red");await Sample(tail,"blue");
        var original=MediaEngine.Hash(main);var ending=MediaEngine.Hash(tail);
        using var db=new Store(dbPath);
        var now=DateTimeOffset.UtcNow.AddSeconds(-4);
        var detail=new SiteDetail("sample","候选封面演练",2,"日本",2,"ok",[3],[],[],[],[]);
        db.RecordScan(new SiteScan("offline","main",now,[1,2,3,4,5,6,7],[detail]),now);
        db.ConfirmDiscovery("offline","sample",2,now);
        db.SetPermission("sample","tracking",true);db.SetPermission("sample","download",true);
        db.ConfigureEncoder(ffmpeg);db.StartDrill();
        db.AddIntake(db.DiscoveryQueue(now).Single(),main,tail,false);
        check(await db.ProcessIntake(default)&&db.Intakes().Single().State=="ready","05-28 样片接收与来源证据建立");
        var item=db.Intakes().Single();
        var id=item.RenderId;
        static async Task<bool> Reject(Task<string> operation){
            try{await operation;return false;}
            catch(Exception ex)when(ex is InvalidOperationException or InvalidDataException or IOException or ArgumentException or OperationCanceledException){return true;}
        }
        check(await Reject(db.CreateSourceCover(id,2,3)),"05-28 未完成渲染时不能抽帧");
        check(await RenderQueueRunner.RunOne(dbPath,default)&&db.RenderJobs().Single().State=="completed","05-28 接收副本实际完成出片");
        check(await Reject(db.CreateSourceCover(id,1,3))&&await Reject(db.CreateSourceCover(id,2,4))&&
            await Reject(db.CreateSourceCover(id+100,2,3)),"05-28 任务、季号和集号必须匹配");
        check(await Reject(db.CreateSourceCover(id,2,3,new CancellationToken(true))),"05-28 取消不生成封面");
        db.ConfigureEncoder(null);
        check(await Reject(db.CreateSourceCover(id,2,3)),"05-28 未指定可信工具对时拒绝");
        db.ConfigureEncoder(ffmpeg);
        void Change(string sql){
            using var test=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=dbPath,Pooling=false}.ToString());
            test.Open();
            using var cmd=test.CreateCommand();cmd.CommandText=sql;cmd.ExecuteNonQuery();
        }
        Change("UPDATE local_intake SET site='other'");
        check(await Reject(db.CreateSourceCover(id,2,3)),"05-28 站点绑定不符时拒绝");
        Change("UPDATE local_intake SET site='offline',state='review'");
        check(await Reject(db.CreateSourceCover(id,2,3)),"05-28 待核实接收不可作封面");
        Change("UPDATE local_intake SET state='ready',render_id=0");
        check(await Reject(db.CreateSourceCover(id,2,3)),"05-28 不凭相同文件名认领接收记录");
        Change("""
            UPDATE local_intake SET render_id=(SELECT id FROM render_jobs);
            INSERT INTO local_intake(site,show_id,season,episode,source,tail,local_file,output,encoder,digest,tail_hash,size,bind,state,first_seen,render_id)
            SELECT 'other',show_id,season,episode,source,tail,local_file,output,encoder,digest,tail_hash,size,bind,state,first_seen,render_id FROM local_intake;
            """);
        check(await Reject(db.CreateSourceCover(id,2,3)),"05-28 同一渲染关联多份接收时拒绝");
        Change("DELETE FROM local_intake WHERE site='other'");
        var local=File.ReadAllBytes(item.Local);
        var altered=local.ToArray();altered[^1]^=1;
        File.WriteAllBytes(item.Local,altered);
        check(await Reject(db.CreateSourceCover(id,2,3)),"05-28 接收正片等长篡改仍由 SHA 拦截");
        File.WriteAllBytes(item.Local,local);
        var cut=File.ReadAllBytes(item.Output);
        File.WriteAllBytes(item.Output,[0,1,2]);
        check(await Reject(db.CreateSourceCover(id,2,3)),"05-28 成片发生变化时拒绝");
        File.WriteAllBytes(item.Output,cut);
        using(var stop=new Store(dbPath)){
            var pending=db.CreateSourceCover(id,2,3);
            stop.Stop();
            check(await Reject(pending)&&!db.Events().Any(e=>e.Kind=="SOURCE_COVER"),"05-28 抽帧期间运行代次改变不发布候选");
        }
        var jpg=await db.CreateSourceCover(id,2,3);
        var digest=await PostCover.Verify(jpg,ffmpeg);
        var size=await MediaEngine.Run(probe,["-v","error","-protocol_whitelist","file","-count_frames","-select_streams","v:0",
            "-show_entries","stream=width,height,nb_read_frames","-of","csv=p=0",jpg]);
        check(size.Trim()=="1280,720,1"&&digest==MediaEngine.Hash(jpg)&&
            Path.GetDirectoryName(jpg)==Path.Combine(home,"source-cover-candidates"),"05-28 候选目录中恰为一帧 1280×720 JPG，投稿封面解码通过");
        var pixels=Path.Combine(home,"中心像素.rgb");
        await MediaEngine.Run(ffmpeg,["-nostdin","-v","error","-n","-protocol_whitelist","file","-i",jpg,
            "-vf","crop=8:8:636:356","-frames:v","1","-pix_fmt","rgb24","-f","rawvideo",pixels]);
        var rgb=File.ReadAllBytes(pixels);
        check(rgb.Length==8*8*3&&rgb[0]>210&&rgb[1]<40&&rgb[2]<40,"05-28 中心像素来自红色正片，不是蓝色尾段");
        var accepted=await db.PrepareSeasonCover(id,2,3);
        var template=SeasonRepair.DreamFixture(DateTimeOffset.UtcNow);
        var plan=template with{Site="候选封面演练",Episode=3,Media=accepted.Media,Snapshot=template.Snapshot with{Show="sample",Season=2}};
        var saved=db.ApplySeasonRepair(plan,()=>plan);
        check(saved.Changed&&saved.Cover.SequenceEqual(File.ReadAllBytes(jpg))&&accepted.Path==jpg,"05-28 本番单帧替换演练帧，模拟合集封面逐字节回读一致");
        check(!db.ApplySeasonRepair(plan,()=>plan).Changed&&!(accepted.Media with{Episode=1}).Valid&&!(accepted.Media with{Show="other"}).Valid,
            "05-28 原合集幂等，已核实单帧不可转作他番他集");
        var written=File.GetLastWriteTimeUtc(jpg);
        using(var retry=new Store(dbPath)){
            check(await retry.CreateSourceCover(id,2,3)==jpg&&File.GetLastWriteTimeUtc(jpg)==written&&
                retry.Events().Count(e=>e.Kind=="SOURCE_COVER")==1,"05-28 重开重试复用同一封面，不覆盖或重复登记");
        }
        check(MediaEngine.Hash(main)==original&&MediaEngine.Hash(tail)==ending&&MediaEngine.Hash(item.Local)==original&&
            db.Control().Intent=="stopped"&&db.Submissions().Count==0,"05-28 未修改原片、尾段或接收副本，未启动投稿");
        File.WriteAllBytes(jpg,[0,1,2,3]);
        check(await Reject(db.CreateSourceCover(id,2,3))&&File.ReadAllBytes(jpg).SequenceEqual(new byte[]{0,1,2,3}),
            "05-28 已有候选被替换时阻断，不覆盖文件");
        File.Move(item.Local,item.Local+".missing");
        check(await Reject(db.CreateSourceCover(id,2,3)),"05-28 本机副本缺失时不回退读取原始素材");
    }
}
