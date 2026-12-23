using Microsoft.Data.Sqlite;
using Xuji.Core;

public static class RouteHealthTests {
    public static void Run(string temp,string fixture,string ffmpeg,Action<bool,string> check){
        const string show="WeekA40";
        void Test(bool ok,string label)=>check(ok,"选源时效 · "+label);
        static bool Refused(Action operation){
            try{operation();return false;}
            catch(InvalidOperationException){return true;}
        }
        static RouteEpisode At(RouteReview sheet,int n)=>sheet.Rows.Single(r=>r.Episode==n);
        static bool Closed(RouteReview sheet)=>sheet.Rows.All(x=>!x.CanReceive&&!x.CanMirror);
        using var s=new RouteSandbox(temp,fixture,ffmpeg);
        var db=s.Db;
        // Inject only a clock and a synthetic pause notice into this disposable fixture.
        // The real Store recomputes the desk, permission checks and source availability.
        using var peer=new SqliteConnection(new SqliteConnectionStringBuilder{
            DataSource=s.Database,Mode=SqliteOpenMode.ReadWrite,Pooling=false
        }.ToString());
        peer.Open();
        void SetClock(DateTimeOffset time){
            using var cmd=peer.CreateCommand();
            cmd.CommandText="UPDATE discovery SET good_at=$time WHERE site='FSDM' AND id=$id AND season=1 AND bound=1";
            cmd.Parameters.AddWithValue("$time",time.ToUnixTimeMilliseconds());
            cmd.Parameters.AddWithValue("$id",show);
            if(cmd.ExecuteNonQuery()!=1)throw new InvalidDataException("缺少隔离的星港详情。");
        }
        s.Start();
        var fresh=s.Report();
        var ready=db.ReadDesk(show,1);
        Test(fresh.Trusted.HasValue&&fresh.Expires==fresh.Trusted.Value.AddMinutes(45)&&
            fresh.Filter("可投递").Single().Episode==3&&db.DeskSelection(ready,[3],false).Single().Source=="FSDM",
            "可信详情显示四十五分钟有效期，只有缺口第三集可从工作台收件");
        SetClock(DateTimeOffset.UtcNow.AddMinutes(-46));
        var expired=s.Report();
        Test(expired.Expires<DateTimeOffset.UtcNow&&expired.Catalog.Contains("证据过期")&&Closed(expired)&&
            At(expired,3).Source=="FSDM"&&db.ReadRouteReview("WeekB40",1).Filter("可投递").Single().Episode==3,
            "过期详情只保留选源，不可收件，不影响另一番的可信缺集");
        Test(Refused(()=>db.DeskSelection(ready,[3],false))&&Refused(()=>db.DeskSelection(db.ReadDesk(show,1),[3],false))&&
            Refused(()=>db.ExplainRoute(fresh,3)),"过期后旧工作台、刷新后的工作台及先前解释均不能沿用原资格");
        SetClock(DateTimeOffset.UtcNow.AddMinutes(5));
        var future=s.Report();
        Test(future.Trusted>DateTimeOffset.UtcNow&&Closed(future),"未来时钟不能延长详情有效期");
        SetClock(fresh.Trusted!.Value);
        db.SetScopePaused("show",show,true);
        Test(Closed(s.Report())&&At(db.ReadRouteReview("WeekB40",1),3).CanReceive,
            "单番暂停只冻结本番收件，保留另一番投递资格");
        db.SetScopePaused("show",show,false);
        var allowed=s.Report();
        db.SetPermission(show,"download",false);
        var denied=s.Report();
        Test(At(allowed,3).CanReceive&&denied is {Tracking:true,Download:false,Upload:false}&&
            At(denied,3).Source=="FSDM"&&Closed(denied)&&Refused(()=>db.ExplainRoute(allowed,3)),
            "撤销下载保留观察，撤回投递与上传，不沿用授权时的报告");
        db.SetPermission(show,"download",true);
        var resumed=s.Report();
        Test(!resumed.Upload&&At(resumed,3).CanReceive,"重新允许下载不恢复投稿授权");

        if(db.FeedPauses().Count!=0)throw new InvalidDataException("夹具意外存在来源暂停。");
        using(var cmd=peer.CreateCommand()){
            var now=DateTimeOffset.UtcNow;
            cmd.CommandText="""
                INSERT INTO feed_pause(host,source,reason,since,until,revision,reviewed_generation,scope)
                VALUES('route44.invalid',$source,'离线暂停夹具',$start,$end,'pause44',-1,'fixture')
                """;
            cmd.Parameters.AddWithValue("$source",s.FlowId);
            cmd.Parameters.AddWithValue("$start",now.AddMinutes(-20).UtcTicks);
            cmd.Parameters.AddWithValue("$end",now.AddMinutes(-1).UtcTicks);
            cmd.ExecuteNonQuery();
        }
        var paused=s.Report();
        var choices=db.ExplainRoute(paused,2);
        Test(At(resumed,2).Source==s.FlowId&&At(paused,2) is {Source:"FSDM",Alternative:true}&&
            paused.Sources.Single(x=>x.Id==s.FlowId) is {Paused:true,Options:0}&&
            choices.Single(x=>x.Winner).Source=="FSDM"&&choices.Single(x=>x.Source==s.FlowId).Reason=="来源暂停",
            "优选来源冷却已满仍需复核，重叠集按序回落至原站并列明原因");
        Test(At(paused,1) is {Source:"",Review:true}&&At(paused,5).Source=="AniCh"&&
            Refused(()=>db.ExplainRoute(resumed,2)),"无备份的分集待核对，独立备选不受影响，旧解释失效");
        db.ReviewFeedPause(db.FeedPauses().Single());
        Test(At(s.Report(),2).Source=="FSDM"&&db.SourceOptions(show,1).All(r=>r.Source!=s.FlowId),
            "仅确认暂停通知不能恢复未重新核验的线路");
        db.Stop();
        db.ApplyRouteOrder(db.PreviewRouteOrder(s.Report(),[],s.FlowId));
        s.Start();
        var fixedSource=s.Report();
        Test(fixedSource.Pin==s.FlowId&&Closed(fixedSource)&&fixedSource.Rows.All(r=>r.Source==""&&!r.Alternative)&&
            db.ExplainRoute(fixedSource,2).All(x=>!x.Winner&&!x.Mirror),
            "固定暂停来源后不允许自动切到有同集的原站");
        db.Stop();
        db.ApplyRouteOrder(db.PreviewRouteOrder(s.Report(),[],""));
        db.SetPermission(show,"tracking",false);
        s.Start();
        var off=s.Report();
        Test(!off.Tracking&&Closed(off)&&off.Rows.All(x=>x.Source=="")&&db.SourceRoutes(show,1).Length==0&&
            db.Inbox().Count==0&&db.Intakes().Count==0&&db.RenderJobs().Count==0&&db.Submissions().Count==0,
            "解除固定并关闭追踪后全部线路停用，全程未登记收件、拼接或投稿");
        db.Stop();
    }
}
