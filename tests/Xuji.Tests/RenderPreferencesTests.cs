using Microsoft.Data.Sqlite;
using Xuji.Core;

public static class RenderPreferencesTests {
    public static void Run(string temp,Action<bool,string> check){
        var root=Directory.CreateDirectory(Path.Combine(temp,"render-pref-"+Guid.NewGuid().ToString("N"))).FullName;
        var database=Path.Combine(root,"prefs.db");
        var inputs=Directory.CreateDirectory(Path.Combine(root,"inputs")).FullName;
        var outputs=Directory.CreateDirectory(Path.Combine(root,"outputs")).FullName;
        string Fixture(string name){
            var path=Path.Combine(inputs,name);
            File.WriteAllText(path,"synthetic only: "+name);
            return path;
        }
        // Tests stop at enqueue. No executable is invoked and no real media is read.
        var source=Fixture("source.mp4");var tail=Fixture("tail.mp4");
        var ffmpeg=Fixture("ffmpeg.exe");var ffprobe=Fixture("ffprobe.exe");
        static bool Reject<T>(Action action) where T:Exception{
            try{action();return false;}catch(T){return true;}
        }
        long first,second,legacy,quick,detail;
        var p3=RenderPreferences.Default with{Speed=RenderSpeed.Fast,Factor=29};
        var p5=RenderPreferences.Default with{Speed=RenderSpeed.Quality,Factor=31};
        using(var db=new Store(database)){
            var show=db.EnsureMediaFixture();
            long Queue(string name)=>db.EnqueueRender(show,source,tail,Path.Combine(outputs,name),ffmpeg,ffprobe);
            check(db.GetRenderPreferences() is {Route:RenderRoute.Nvenc,PreferCopy:true,Factor:26}&&
                RenderRoutes.NvencLabel(26)=="自动 CQ 24–26"&&RenderRoutes.NvencCq(1)==1&&RenderRoutes.NvencCq(51)==46&&
                RenderRoutes.NvencCq(60)==51,"出片偏好：初装优先流拷贝与显卡，自动 CQ 24–26");
            var sample=new MediaInfo(120,1920,1080,true,"yuv420p"){FrameRate="24000/1001",VideoCodec="h264",VideoBitRate=2_000_000};
            check(RenderRoutes.SelectCq(26,sample)==26&&RenderRoutes.SelectCq(26,sample with{VideoBitRate=3_000_000})==25&&
                RenderRoutes.SelectCq(26,sample with{VideoBitRate=6_000_000})==24&&RenderRoutes.SelectCq(26,sample with{VideoBitRate=0})==25,
                "出片偏好：低中高码率分档，未知码率回到 CQ 25");
            check(RenderRoutes.SelectCq(26,sample with{VideoCodec="hevc"})==25&&
                RenderRoutes.SelectCq(26,sample with{FrameRate="0/0",NominalFrameRate="24/1"})==26&&
                RenderRoutes.SelectCq(26,sample with{Width=1280,Height=720,VideoBitRate=3_000_000})==24&&
                RenderRoutes.SelectCq(26,sample,sample with{VideoBitRate=6_000_000})==24&&
                RenderRoutes.SelectCq(29,sample)==24,"出片偏好：编码、帧率、画幅、尾段及固定档位均生效");
            check((int)RenderRoute.Standard==0&&(int)RenderRoute.Vulkan==1&&(int)RenderRoute.Resolve==2&&(int)RenderRoute.Nvenc==3&&
                System.Text.Json.JsonSerializer.Deserialize<RenderPreferences>("{}")!.Route==RenderRoute.Standard,
                "出片偏好：历史枚举、缺路由快照保持原意");
            first=Queue("a.mp4");
            var oldSnapshot=System.Text.Json.JsonSerializer.Serialize(RenderPreferences.Default);
            check(!oldSnapshot.Contains("Speed")&&System.Text.Json.JsonSerializer.Deserialize<RenderPreferences>(oldSnapshot)!.Speed==RenderSpeed.Balanced&&
                System.Text.Json.JsonSerializer.Deserialize<RenderPreferences>(System.Text.Json.JsonSerializer.Serialize(p3))==p3&&
                p3.Description().Contains("快速 P3")&&p5.Description().Contains("精细 P5"),"旧快照省略速度仍为均衡，新速度随配方保留");
            check(Reject<InvalidDataException>(()=>db.SetRenderPreferences(p3 with{Speed=(RenderSpeed)99}))&&
                db.GetRenderPreferences()==RenderPreferences.Default,"拒绝无效显卡速度，不改默认任务");
            check(db.PreferencesForRender(first)==RenderPreferences.Default,"出片偏好：默认值随入队冻结");
            check(Reject<ArgumentOutOfRangeException>(()=>db.SetRenderPreferences(new(true,0)))&&
                Reject<ArgumentOutOfRangeException>(()=>db.SetRenderPreferences(new(false,52)))&&
                db.GetRenderPreferences()==RenderPreferences.Default,"出片偏好：拒绝越界质量参数，原设置不变");
            db.SetRenderPreferences(new(false,1));
            db.SetRenderPreferences(new(false,1));
            check(db.GetRenderPreferences()==new RenderPreferences(false,1)&&
                db.Events().Count(x=>x.Kind=="RENDER_PREFERENCES")==1,"出片偏好：下界可用，相同设置不重复审计");
            second=Queue("b.mp4");
            check(first==Queue("a.mp4")&&db.PreferencesForRender(first)==RenderPreferences.Default&&
                db.PreferencesForRender(second)==new RenderPreferences(false,1),"出片偏好：新旧任务互不影响，重复入队不重置");
            db.StartDrill();
            check(Reject<InvalidOperationException>(()=>db.SetRenderPreferences(new(true,51)))&&
                db.GetRenderPreferences()==new RenderPreferences(false,1)&&db.Events().Count(x=>x.Kind=="RENDER_PREFERENCES")==1,
                "出片偏好：队列运行时禁止修改，无误写审计");
            db.Stop();
            db.SetRenderPreferences(new(true,51));
            db.CancelRenderJob(second);db.RetryRenderJob(second);
            check(db.PreferencesForRender(second)==new RenderPreferences(false,1),"出片偏好：取消重试仍沿用原始参数");
            db.SetRenderPreferences(p3);
            quick=Queue("fast.mp4");
            db.SetRenderPreferences(p5);
            detail=Queue("quality.mp4");
            db.CancelRenderJob(quick);db.RetryRenderJob(quick);
            check(db.PreferencesForRender(quick)==p3&&db.PreferencesForRender(detail)==p5&&db.GetRenderPreferences()==p5&&
                db.PreferencesForRender(first)==RenderPreferences.Default,"均衡、快速、精细任务独立冻结，重试不继承新速度");
            using(var reopenedP5=new Store(database)){
                check(reopenedP5.GetRenderPreferences()==p5&&reopenedP5.PreferencesForRender(quick)==p3,
                    "重开仍读回个人显卡速度与原任务速度");
            }
            db.SetRenderPreferences(new(true,51));
            using var fixture=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=database,Pooling=false}.ToString());
            fixture.Open();
            using var cmd=fixture.CreateCommand();
            cmd.CommandText="""
                INSERT INTO render_jobs(show_id,source,tail,output,ffmpeg,ffprobe,source_hash,tail_hash,state,generation)
                SELECT show_id,source,tail,$output,ffmpeg,ffprobe,source_hash,tail_hash,'queued',0 FROM render_jobs WHERE id=$id

                """;
            cmd.Parameters.AddWithValue("$id",first);
            cmd.Parameters.AddWithValue("$output",Path.Combine(outputs,"legacy.mp4"));
            cmd.ExecuteNonQuery();
            cmd.CommandText="SELECT last_insert_rowid()";cmd.Parameters.Clear();
            legacy=Convert.ToInt64(cmd.ExecuteScalar());
        }
        using var reopened=new Store(database);
        check(reopened.GetRenderPreferences()==new RenderPreferences(true,51)&&
            reopened.PreferencesForRender(first)==RenderPreferences.Default&&
            reopened.PreferencesForRender(second)==new RenderPreferences(false,1),"出片偏好：上界、冻结参数和个人设置重开持久化");
        check(reopened.PreferencesForRender(legacy)==new RenderPreferences(false,26),"出片偏好：无冻结记录的老任务保持软编 CRF 26");
        foreach(var old in new[]{RenderRoute.Standard,RenderRoute.Resolve,RenderRoute.Vulkan}){
            var path=Path.Combine(root,$"upgrade-{old}.db");
            using(var seed=new Store(path)){
                using var connection=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Pooling=false}.ToString());
                connection.Open();
                using var sql=connection.CreateCommand();
                sql.CommandText="""
                    CREATE TABLE render_routes(job_id INTEGER PRIMARY KEY CHECK(job_id>=0),route INTEGER NOT NULL CHECK(route BETWEEN 0 AND 2));
                    INSERT INTO render_routes VALUES(0,$route),(1,0),(2,1),(3,2);
                    CREATE TABLE render_preferences(id INTEGER PRIMARY KEY,prefer_copy INTEGER,factor INTEGER);
                    INSERT INTO render_preferences VALUES(1,0,23);
                    CREATE TABLE render_job_preferences(job_id INTEGER PRIMARY KEY,prefer_copy INTEGER,factor INTEGER);
                    INSERT INTO render_job_preferences VALUES(1,1,25),(2,1,24),(3,1,22),(4,1,20);
                    """;
                sql.Parameters.AddWithValue("$route",(int)old);
                sql.ExecuteNonQuery();
            }
            using(var upgrade=new Store(path)){
                var expected=old==RenderRoute.Standard?RenderRoute.Nvenc:old;
                check(upgrade.GetRenderPreferences()==new RenderPreferences(false,23){Route=expected}&&
                    upgrade.PreferencesForRender(1)==new RenderPreferences(true,25)&&
                    upgrade.PreferencesForRender(2).Route==RenderRoute.Vulkan&&
                    upgrade.PreferencesForRender(3).Route==RenderRoute.Resolve&&
                    upgrade.PreferencesForRender(4)==new RenderPreferences(true,20),
                    $"出片偏好：升级 {old} 全局路线，原有任务和缺路由快照不变");
                upgrade.SetRenderPreferences(new(){Route=RenderRoute.Standard});
                if(old==RenderRoute.Standard)
                    check(upgrade.Events().Single(e=>e.Kind=="RENDER_PREFERENCES").Detail.Contains("CQ 18"),"出片偏好：切换日志写明原显卡 CQ");
                upgrade.SetRenderPreferences(p3);
                check(upgrade.GetRenderPreferences()==p3&&upgrade.PreferencesForRender(1).Speed==RenderSpeed.Balanced&&
                    upgrade.PreferencesForRender(2).Speed==RenderSpeed.Balanced,"升级旧库后全局快速不影响缺速度记录的任务");
                upgrade.SetRenderPreferences(new(){Route=RenderRoute.Standard});
            }
            using var again=new Store(path);
            check(again.GetRenderPreferences()==new RenderPreferences()&&again.PreferencesForRender(1).Route==RenderRoute.Standard,
                $"出片偏好：从 {old} 升级后主动手选 CPU，重开仍保留");
        }
    }
}

