using Microsoft.Data.Sqlite;
using Xuji.Core;

public static class DownloadWaitTests {
    public static void Run(string temp,Action<bool,string> check){
        var home=Directory.CreateDirectory(Path.Combine(temp,"download-wait-"+Guid.NewGuid().ToString("N"))).FullName;
        var file=Path.Combine(home,"wait.db");
        var start=DateTimeOffset.FromUnixTimeMilliseconds(DateTimeOffset.UtcNow.AddMinutes(-8).ToUnixTimeMilliseconds());
        var now=start.AddMinutes(8);
        const string site="fixture";
        var titles=new Dictionary<string,string>{{"night","夜樱家的大作战"},{"blue","青之箱"}};
        void Scan(Store db,int minutes,string state="ok",bool complete=false){
            var at=start.AddMinutes(minutes);
            var entries=titles.Select(p=>new SiteDetail(p.Key,p.Value,1,"日本",2,state,
                Enumerable.Range(1,10).ToArray(),Enumerable.Range(1,complete?10:9).ToArray(),[],[],[])).ToArray();
            db.RecordScan(new SiteScan(site,"main",at,[1,2,3,4,5,6,7],entries),now);
        }
        string Fixture(string filename){
            var path=Path.Combine(home,"fixtures",filename);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path,"not executed: "+filename);
            return path;
        }
        // Inject retry and interruption evidence only in this test's private database.
        void SetStatus(string state,DateTimeOffset due,string reason,int failures){
            using var fixture=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=file,Pooling=false}.ToString());
            fixture.Open();
            using var command=fixture.CreateCommand();
            command.CommandText="UPDATE local_intake SET state=$state,due=$due,error=$error,failures=$failures WHERE show_id='night' AND episode=10";
            command.Parameters.AddWithValue("$state",state);command.Parameters.AddWithValue("$due",due.ToUnixTimeMilliseconds());
            command.Parameters.AddWithValue("$error",reason);command.Parameters.AddWithValue("$failures",failures);
            if(command.ExecuteNonQuery()!=1)throw new InvalidOperationException("合成接收任务未创建");
        }
        var first=start.AddMinutes(1);
        using(var db=new Store(file)){
            check(db.DownloadWaitStatus(now).Rows.Length==0,"03-18 空库不生成等待");
            db.StartDrill();
            Scan(db,0,"unchecked");
            check(db.DownloadWaitStatus(now).Rows.Length==0,"03-18 夜樱、青之箱第10集：未知 0");
            Scan(db,1);
            foreach(var id in titles.Keys){
                db.ConfirmDiscovery(site,id,1,now);
                db.SetPermission(id,"tracking",true);
                db.SetPermission(id,"download",true);
            }
            var confirmed=db.DownloadWaitStatus(now).Rows;
            check(confirmed.Length==2&&confirmed.All(x=>x.Episode==10&&x.FirstSeen==first&&x.Waiting==TimeSpan.FromMinutes(7))&&
                confirmed.Select(x=>x.Title).ToHashSet().SetEquals(titles.Values),"03-18 夜樱、青之箱第10集：确认 2，等待 7 分钟");
            Scan(db,2,"failed");
            check(db.DownloadWaitStatus(now).Rows.Length==0,"03-18 详情失败不沿用旧证据计数");
            Scan(db,3);
            check(db.DownloadWaitStatus(now).Rows.All(x=>x.FirstSeen==first)&&db.DownloadWaitStatus(now.AddHours(1)).Rows.Length==0,
                "03-18 重扫不重置，过期不计入");
            foreach(var id in titles.Keys)db.SetPermission(id,"download",false);
            check(db.DownloadWaitStatus(now).Rows.Length==0,"03-18 夜樱、青之箱第10集：关闭 0");
            foreach(var id in titles.Keys)db.SetPermission(id,"download",true);
            db.SetScopePaused("show","night",true);
            check(db.DownloadWaitStatus(now).Rows.Single().Show=="blue","03-18 单番暂停互不干扰");
            db.SetScopePaused("show","night",false);db.SetScopePaused("preparation","",true);
            check(db.DownloadWaitStatus(now).Rows.Length==0,"03-18 准备阶段暂停时不计入");
            db.SetScopePaused("preparation","",false);db.Stop();
            check(db.DownloadWaitStatus(now).Rows.Length==0,"03-18 停机不计入");
            db.StartDrill();
            var encoder=Fixture("ffmpeg.exe");Fixture("ffprobe.exe");
            db.ConfigureEncoder(encoder);
            var gap=db.DiscoveryQueue(now).Single(x=>x.Id=="night");
            db.AddIntake(gap,Fixture("source.mp4"),Fixture("tail.mp4"),false);
            SetStatus("retry",now.AddMinutes(1),"IOException",2);
            var waiting=db.DownloadWaitStatus(now);
            check(waiting.Rows.Length==2&&waiting.Rows.Single(x=>x.Show=="night") is {State:"退避等待",Failures:2,Reason:"读写异常"},
                "03-18 同集只计一次，显示失败次数和原因");
        }
        using(var db=new Store(file)){
            var events=db.Events().Count;
            var after=db.DownloadWaitStatus(now).Rows;
            check(after.Length==2&&after.All(x=>x.FirstSeen==first)&&after.Single(x=>x.Show=="night").RetryAt==now.AddMinutes(1),
                "03-18 重开后首次等待和重试截止均不重置");
            check(db.DownloadWaitStatus(now.AddMinutes(2)).Rows.Single(x=>x.Show=="night").State=="已到重试时间"&&
                db.Intakes().Single().State=="retry"&&db.Events().Count==events,"03-18 只读查询到期不触发任务或日志");
            SetStatus("review",now.AddMinutes(1),"完整指纹不符",3);
            check(db.DownloadWaitStatus(now).Rows.Single(x=>x.Show=="night") is {State:"待人工核对",RetryAt:null,Failures:3},
                "03-18 待人工核对不伪造自动重试");
            SetStatus("copying",now,"",2);
            db.RecoverIntakes();
            check(db.DownloadWaitStatus(now).Rows.Single(x=>x.Show=="night") is {State:"已排队",Reason:"进程中断，待核对断点"} interrupted&&interrupted.FirstSeen==first,
                "03-18 进程中断恢复，保留首次等待及原因");
            SetStatus("ready",now,"",2);
            check(db.DownloadWaitStatus(now).Rows.Single().Show=="blue","03-18 已转正集不再等待");
            Scan(db,4,complete:true);
            check(db.DownloadWaitStatus(now).Rows.Length==0,"03-18 夜樱、青之箱第10集：本地齐 0");
            db.Stop();
        }
    }
}
