using Microsoft.Data.Sqlite;
using Xuji.Core;

public static class FullIntakeTests {
    public static async Task Run(string temp,string ffmpeg,Action<bool,string> check){
        var home=Directory.CreateDirectory(Path.Combine(temp,"full-intake-"+Guid.NewGuid().ToString("N"))).FullName;
        var folder=Directory.CreateDirectory(Path.Combine(home,"收件")).FullName;
        var dbPath=Path.Combine(home,"synthetic.db");
        var tail=Path.Combine(folder,"蓝色尾段.mp4");
        const string id="Series";
        var target=new EpisodeTarget("local",id,2);
        using var db=new Store(dbPath);
        void Sql(string s){
            using var con=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=dbPath}.ToString());
            con.Open();using var cmd=con.CreateCommand();cmd.CommandText=s;cmd.ExecuteNonQuery();
        }
        static bool Refused(Action a){try{a();return false;}catch(InvalidOperationException){return true;}}
        var detail=new SiteDetail(id,"合成测试",2,"日本",2,"ok",[1,2,3,4,5,7,8,9],[1],[2],[4],[5]);
        var now=DateTimeOffset.UtcNow;
        void Scan(int minute)=>db.RecordScan(new SiteScan("local","main",now.AddMinutes(minute),[1,2,3,4,5,6,7],[detail]),now);
        Scan(-5);db.ConfirmDiscovery(target.Site,id,2,now);
        db.SetPermission(id,"tracking",true);db.SetPermission(id,"download",true);
        db.ConfigureEncoder(ffmpeg);db.StartDrill();
        EpisodeWork View()=>db.ReadEpisodeWork(target);
        EpisodePick Pick()=>db.PrepareFullIntake(View().Stamp);
        check(Refused(()=>Pick()),"03-17 只有追踪下载权限不等于整部授权");
        Sql("INSERT INTO library_flags(id,full_completion) VALUES('Series',1) ON CONFLICT(id) DO UPDATE SET full_completion=1");
        check(View().Full&&Refused(()=>Pick()),"03-17 旧名单可查看但未在本机手动加入不能整部收件");
        db.SetFullCompletion(id,true);
        var plan=View().FullPlan;
        check(plan.Keys.SequenceEqual(Enumerable.Range(1,9))&&plan[1]=="本地复用"&&plan[2]=="已有成片"
            &&plan[4]=="先核实稿件"&&plan[5]=="先核实稿件"&&plan[6]=="缺少来源","03-17 从一至最新，复用、已有、需回查和无源分列");
        var stale=Pick();
        check(stale.IsFull&&stale.Episodes.SequenceEqual([3,7,8,9])&&db.Inbox().Count==0,"03-17 仅预选缺集，不自动收件");
        db.RecordScan(new SiteScan("local","main",now.AddMinutes(-4),[1,2,3,4,5,6,7],
            [detail with{Status="failed",Episodes=[1,2,99]}]),now);
        check(Refused(()=>Pick())&&View().FullPlan.Count==0&&db.FullCompletion(id)&&db.Inbox().Count==0,
            "03-17 详情失败不扩大整部范围，不以旧证据接收，保留手动名单");
        Scan(-3);
        check(Refused(()=>db.PrepareFullIntake(stale.Stamp)),"03-17 站点证据有变化须重新预选");
        db.SetPermission(id,"download",false);
        check(Refused(()=>Pick()),"03-17 下载关闭不接收");
        db.SetPermission(id,"download",true);
        async Task Sample(string path,string color)=>await MediaEngine.Run(ffmpeg,["-nostdin","-v","error","-n","-f","lavfi","-i",$"color=c={color}:s=1920x1080:r=24",
            "-f","lavfi","-i","sine=frequency=490:sample_rate=48000","-t","1","-c:v","libx264","-pix_fmt","yuv420p","-c:a","aac",path]);
        await Sample(tail,"blue");
        var gaps=db.DiscoveryQueue(DateTimeOffset.UtcNow).ToDictionary(x=>x.Episode);
        long[] Watch(EpisodePick p)=>db.WatchInbox(p.Episodes.Select(e=>gaps[e]).ToArray(),folder,tail,false,p.Stamp.Generation,p);
        var ordinary=Watch(db.PrepareEpisodePick(View().Stamp,[9])).Single();
        var full=Pick();
        check(full.Episodes.SequenceEqual([3,7,8])&&View().FullPlan[9]=="已安排","03-17 跳过普通收件已占用集");
        check(Refused(()=>Watch(full with{Episodes=[3,7]}))&&db.Inbox().Count==1,"03-17 登记事务重新核对预选范围，不接受篡改");
        var ids=Watch(full);
        InboxItem Row(long key)=>db.Inbox().Single(x=>x.Id==key);
        check(ids.Length==3&&ids.All(k=>Row(k).Status=="等待"&&!Row(k).Bind)&&Refused(()=>Watch(full)),"03-17 整部批量登记不绑定投稿、不能重复");
        var main=Row(ids[0]).ExpectedPath;
        await Sample(main,"red");
        var hash=MediaEngine.Hash(main);
        File.Copy(main,Row(ids[1]).ExpectedPath);
        for(int n=0;n<7&&Row(ids[0]).Status!="已交接";n++){
            Sql("UPDATE local_inbox SET due=0 WHERE state='复检' AND episode=3");
            await db.PollInbox(default);
        }
        for(int n=0;n<4&&Row(ids[1]).Status=="等待";n++)await db.PollInbox(default);
        check(Row(ids[0]).Status=="已交接"&&Row(ids[1]).Status=="复检"&&Row(ids[2]).Status=="等待","03-17 分别进入已交接、复检、尚未到件");
        using(var another=new Store(dbPath)){
            check(another.IsFullIntakeCurrent(full),"03-17 手动授权跨连接保持");
            another.SetFullCompletion(id,false);
        }
        check(Row(ids[0]).Status=="已交接"&&ids.Skip(1).All(k=>Row(k).Status=="已取消")&&Row(ordinary).Status=="等待",
            "03-17 移除只撤销未交接整部单，不波及普通单与已接收件");
        File.Copy(main,Row(ids[2]).ExpectedPath);
        check(Refused(()=>Watch(full))&&!db.IsFullIntakeCurrent(full),"03-17 移除后禁止旧单登记");
        db.SetFullCompletion(id,true);
        check(!db.IsFullIntakeCurrent(full)&&Refused(()=>db.PrepareFullIntake(full.Stamp))&&Refused(()=>Watch(full)),"03-17 再加入后旧单凭据仍失效");
        await db.PollInbox(default);
        check(db.Intakes().Single().Episode==3&&ids.Skip(1).All(k=>Row(k).Status=="已取消"),"03-17 迟到文件不能复活旧单");
        check(await db.ProcessIntake(default)&&db.Intakes().Single().State=="ready"&&await RenderQueueRunner.RunOne(dbPath,default)
            &&db.RenderJobs().Single().State=="completed"&&db.Submissions().Count==0,"03-17 已交接合成样片实际接收和出片，无投稿");
        var fresh=Pick();
        var more=Watch(fresh);
        db.RecordScan(new SiteScan("local","main",now.AddMinutes(-2),[1,2,3,4,5,6,7],
            [detail with{Episodes=Enumerable.Range(1,225).ToArray()}]),now);
        var batch=Pick();
        check(batch.Episodes.Length==200&&batch.Episodes.SequenceEqual(View().Candidates.Order().Take(200))
            &&batch.Episodes.Last()<225,"03-17 超过 200 个缺集仅按集号预选首批，不吞掉剩余缺集");
        db.RemoveLibraryShow(id);
        check(fresh.Episodes.SequenceEqual([7,8])&&more.All(k=>Row(k).Status=="已取消")&&!db.IsFullIntakeCurrent(fresh)
            &&MediaEngine.Hash(main)==hash,"03-17 重新确认只选剩余缺集；移出追番撤销待收，原件不变");
        db.Stop();
    }
}
