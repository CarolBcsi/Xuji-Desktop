using Microsoft.Data.Sqlite;
using System.Windows.Controls;
using Xuji.Core;
using Xuji.Desktop;

static partial class Program {
    static void ScheduleSources(Store db,string id,int subject,CreatorDirectory directory,
        Func<CreatorDirectory,NativeQueuePlan> build,Func<NativeQueuePlan,CreatorQueueWorkflowSnapshot> view,AutoQueuePanel panel){
        if(RuntimePaths.TestDirectory==null)throw new InvalidOperationException("仅在隔离资料库运行");
        var owner=db.Shows().Single(x=>x.Id==id);
        var route=db.SourceOptions(id,1).First(r=>r.Source=="AniCh");
        var air=new CalendarEpisode[]{new(4,4,"2023-01-08"),new(5,5,""),new(6,6,"2099-01-01")};
        var proof=new SourceCheck(route.Provider,"已绑定","精确",2){
            ExactTitle=route.Title,Line=route.Line,Selected=[4,5],Numbers=[4,5,99]};
        void Write(string sql){
            using var connection=new SqliteConnection(new SqliteConnectionStringBuilder{
                DataSource=RuntimePaths.Database,Mode=SqliteOpenMode.ReadWrite}.ToString());
            connection.Open();
            using var statement=connection.CreateCommand();
            statement.CommandText=sql;
            statement.Parameters.AddWithValue("$host",Store.AniChWatchHost);
            statement.ExecuteNonQuery();
        }
        NativePlannedEpisode Row(NativeQueuePlan plan,int n)=>plan.Schedule.Single(x=>x.Episode==n);
        var current=db.Control();
        db.SaveProof(owner,1,subject,air,[proof]);
        var fresh=build(directory);
        Check(Row(fresh,4) is {State:"waitingDownload",Stage:"待下载"} known&&known.Reason.Contains("AniCh")&&
            Row(fresh,5).Reason.Contains("日期")&&fresh.Schedule.Length==8&&fresh.Snapshot.Queue.Items.Length==0,
            "本地缺片但精确授权线路可复查，无日期保留说明，不将未选中的集号补入清单");
        db.SaveProof(owner,1,subject,air,[]);
        var stale=build(directory);
        Check(Row(stale,4).Stage=="来源待刷新"&&Row(stale,5).Stage=="来源待刷新",
            "只有上次成功记录时不得当作本轮可下载");
        db.SaveProof(owner,1,subject,air,[proof with{Line="另一条线路"}]);
        Check(Row(build(directory),4).Stage=="来源待刷新","旧集号不能替代本次精确线路证据");
        db.SaveProof(owner,1,subject,air,[proof]);
        Write("UPDATE tracking_proof SET payload=json_set(payload,'$.At','2022-01-01T00:00:00+00:00')");
        Check(Row(build(directory),4).Stage=="来源待刷新","超过八小时的来源不能当作当前可下载");
        Write("INSERT INTO online_watch_hold(host,since) VALUES($host,unixepoch()-7200)");
        var held=build(directory);
        var shown=view(held);
        object VisibleRow(int n)=>Read<DataGrid>(panel,"planRows").Items.Cast<object>()
            .Single(r=>Cell<int>(r,"Episode")==n);
        Check(Row(held,4) is {State:"waitingDownload",Stage:"来源暂停",Review:false} pending&&
            pending.Reason.Contains("AniCh")&&Row(held,5).Reason.Contains("日期")&&
            Row(held,6).Stage=="等待播出"&&Row(held,1).Stage=="已公开入集"&&Row(held,3).Stage=="审核中",
            "站点已暂停时明确标名，过期仍须复核，保留未播、历史公开和在审结论");
        Check(shown is {ExecutableCount:0,WaitingDownloadCount:2,MetadataWaitCount:3}&&
            shown.Items.Single(r=>r.Episode==4) is {Stage:"来源暂停",ControlKey:null,Enabled:false} visible&&
            visible.BlockingReason.Contains("AniCh")&&Cell<string>(VisibleRow(4),"DisplayState")==visible.Stage&&
            db.OnlineWatchHolds().Contains(Store.AniChWatchHost)&&db.Control()==current,
            "桌面和 MCP 的站点说明一致，不自动解除冷却、启动下载或赋予投稿权限");
        Write("DELETE FROM online_watch_hold WHERE host=$host");
        db.SaveProof(owner,1,subject,air,[proof]);
        Check(Row(build(directory),4).Stage=="待下载","解除暂停后下一次排片重新读取状态");
        Write("""
            INSERT INTO online_watch_hold(host,since) VALUES('v-cdn.emmmm.eu.org',unixepoch());
            CREATE TABLE IF NOT EXISTS watch_retry(show TEXT,season INTEGER,episode INTEGER,due INTEGER,
                PRIMARY KEY(show,season,episode));
            """);
        Write($"INSERT INTO watch_retry VALUES('scheduletest',1,4,{DateTimeOffset.UtcNow.AddMinutes(5).UtcTicks})");
        var retry=build(directory);
        Check(Row(retry,4).Stage=="下载待复查"&&Row(retry,5).Stage=="待下载",
            "单集冷却不影响相邻集，单独媒体主机暂停不代表整站目录不可用");
        Write("DELETE FROM watch_retry WHERE show='scheduletest'");
        var index=new NativeLibraryQueue.ScheduleIndex(directory,[],
            [new(owner.Id,4,"fixture.mp4",5555000,DateTime.UtcNow)]);
        var local=index.Observe(db,991,owner,subject,1,83001,new(owner.Site,[owner.Site]),
            new(4,"","","",true,false,false,false,false,false,""),
            new(air,new DateOnly(2026,12,26)),8,null,false);
        Check(local is {Stage:"原片已在库",State:"blocked"},"已有唯一原片但尚未排入可执行计划不再误报待下载");
        db.Stop();
        db.SetSourceDownload("AniCh",false);
        db.StartDrill();
        var disabled=build(directory);
        Check(Row(disabled,4).Stage=="仅查集"&&!db.SourceDownloadAllowed("AniCh")&&disabled.Snapshot.Queue.Items.Length==0,
            "可检索但未获下载授权，不得选择为接收线路或自行开启权限");
        db.Stop();db.SetSourceDownload("AniCh",true);db.SetSourceDownload("FSDM",true);
        db.ImportSourcePage("FSDM",id,1,"""[{"title":"星港假期","link":"https://www.fsdm03.com/voddetail/Guard36.html"}]""");
        db.BindSource(db.SourceCandidates(id,1).Single(c=>c.Source=="FSDM"),true);
        Write("""
            INSERT INTO shelf_map(revision,work,line,shift)
                SELECT 'map:offline-regular',chosen,'简中',0 FROM source_page WHERE provider='FSDM';
            UPDATE source_page SET revision='map:offline-regular',episodes='[4,5]' WHERE provider='FSDM';
            INSERT INTO online_watch_hold(host,since) VALUES('www.fsdm03.com',unixepoch());
            """);
        db.StartDrill();
        var primary=db.SourceOptions(id,1).First(r=>r.Source=="FSDM");
        db.SaveProof(owner,1,subject,air,[proof,proof with{Provider=primary.Provider,Line=primary.Line}]);
        var alternative=Row(build(directory),4);
        Check(alternative.Stage=="待下载"&&alternative.Reason.Contains("AniCh"),
            "首选来源暂停时展示同集获准且已核实的备选来源");
        Write("INSERT INTO online_watch_hold(host,since) VALUES($host,unixepoch())");
        var both=Row(build(directory),4);
        Check(both.Stage=="来源暂停"&&both.Reason.Contains("番薯")&&both.Reason.Contains("AniCh"),
            "多站同集暂停列明各个目录，不暗示可以下载");
    }
}
