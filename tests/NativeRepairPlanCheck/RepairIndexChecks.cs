using Microsoft.Data.Sqlite;
using System.Text.Json;
using Xuji.Core;

internal static class RepairIndexChecks {
    internal static void Run(Store db,CreatorDirectory current,NativeRepairItem plan,Action<bool,string> check){
        object session=new(),otherSession=new();
        var uid=plan.Uid;
        var original=plan.Original;
        var group=current.Seasons.Single();
        NativeRepairItem? Read(Store store)=>store.ReadRepair(plan.ShowId,plan.Season,plan.Episode);
        void Load(CreatorDirectory directory,params NativeRepairItem[] items){
            db.IndexPublished(session,uid,directory);
            db.IndexRepairPlan(session,uid,directory,items);
        }
        try{
            db.IndexRepairPlan(session,uid,current,[plan]);
            check(Read(db)==null,"无当前账号目录不挂接备片");
            db.IndexPublished(session,uid,current);
            db.IndexRepairPlan(otherSession,uid,current,[plan]);
            check(Read(db)==null,"另一会话的回调不写入当前索引");
            db.IndexRepairPlan(session,uid+1,current,[plan]);
            check(Read(db)==null,"不同账号的回调不写入当前索引");
            db.IndexRepairPlan(session,uid,current,[plan with{Uid=uid+1}]);
            check(Read(db)==null,"异账号备片记录不能写入索引");
            db.IndexRepairPlan(session,uid,current with{Captured=current.Captured.AddMinutes(-1)},[plan]);
            check(Read(db)==null,"旧目录备片结果不能覆盖当前同步");
            var changed=current with{Seasons=[group with{State=-1}]};
            db.IndexRepairPlan(session,uid,changed,[plan]);
            check(Read(db)==null,"采集时刻相同的不同目录不能共用原稿计划");
            Load(current,plan);
            check(Read(db)==plan&&!db.ReadVerifiedPublished(plan.ShowId,plan.Season,plan.Episode),
                "当前账号与本次目录可读取锁定稿备片，原稿不算当前公开");
            check(db.ReadRepair(plan.ShowId,2,plan.Episode)==null&&db.ReadRepair(plan.ShowId,1,4)==null&&
                db.ReadRepair("other",1,plan.Episode)==null,"同季、同番、同集精确匹配");
            using(var second=new Store(RuntimePaths.Database)){
                check(Read(second)==plan,"同库新连接可读取当前会话计划");
            }
            using(var other=new Store(Path.Combine(RuntimePaths.Data,"isolated.db"))){
                check(Read(other)==null,"另一数据库隔离当前索引");
                other.IndexRepairPlan(session,uid,current,[]);
                check(Read(db)==plan,"另一数据库不能清空或覆盖当前计划");
            }
            Load(current,plan with{Original=original with{Bvid="BV0000000055"}});
            check(Read(db)==null,"同 AID 的原稿身份变化后不复用计划");
            Load(current with{Captured=DateTimeOffset.UtcNow.AddMinutes(-41)},plan);
            check(Read(db)==null,"已超过 40 分钟的索引不能领取");
            Load(current with{Captured=DateTimeOffset.UtcNow.AddMinutes(2)},plan);
            check(Read(db)==null,"未来时间的索引不能领取");
            Load(current,plan);
            db.IndexPublished(session,uid,current with{Pages=2});
            check(Read(db)==null,"本次同步缺页清空同会话旧索引");
            Load(current,plan);
            db.IndexPublished(session,uid+1,current);
            db.IndexRepairPlan(session,uid,current,[plan]);
            check(Read(db)==null,"切换账号后不能恢复上个账号的计划");
            db.IndexPublished(otherSession,uid,current);
            db.IndexRepairPlan(otherSession,uid,current,[plan]);
            Store.ClearPublished(session);
            check(Read(db)==plan,"关闭旧会话不影响同账号的新会话");
            Store.ClearPublished(otherSession);
            check(Read(db)==null,"关闭索引所属会话即失效");

            var secondOriginal=original with{Aid=4,Bvid="BV0000000004",State=-2,Reason="已退回"};
            var duplicates=current with{Videos=[original,secondOriginal]};
            var competing=NativeRepairPlan.Build(db,uid,duplicates);
            check(competing.Length==2&&competing.All(x=>!x.Ready),"两条原稿的真实计划均阻断");
            Load(duplicates,plan,plan with{Original=secondOriginal});
            check(Read(db) is {Ready:false,Blocked:var why}&&why.Contains("多个原稿"),"同集多条计划不能选第一条直接领取");
            var visible=secondOriginal with{State=0,Reason="公开"};
            var published=current with{Videos=[original,visible],Seasons=[group with{Count=2,Members=[3,4]}]};
            Load(published,plan);
            check(db.ReadVerifiedPublished(plan.ShowId,1,3)&&Read(db)==null,"已有同集公开稿优先于锁定稿备片");
            var external=current with{Videos=[original,visible]};
            Load(external,NativeRepairPlan.Build(db,uid,external));
            check(Read(db) is {Ready:false}&&!db.ReadVerifiedPublished(plan.ShowId,1,3),
                "未入集的公开同集线索也阻断备片");
            Load(current,plan);
            db.UnbindBangumi(plan.ShowId);
            check(Read(db) is {Ready:false},"取消 Bangumi 关联立即停止领取");
            db.BindBangumi(plan.ShowId,plan.Subject);
            db.SetPermission(plan.ShowId,"download",false);
            check(Read(db) is {Ready:false},"关闭下载许可立即停止领取");
            db.SetPermission(plan.ShowId,"download",true);
            db.SetPermission(plan.ShowId,"tracking",false);
            check(Read(db) is {Ready:false},"关闭追踪许可立即停止领取");
            foreach(var permission in new[]{"tracking","download","upload"})db.SetPermission(plan.ShowId,permission,true);
            Load(current,plan);
            check(Read(db)==plan,"重新同步后按现有绑定读取有效备片");
            CheckArrival(db,current,plan,session,check);
        }finally{
            Store.ClearPublished(session);
            Store.ClearPublished(otherSession);
        }
    }

    static void CheckArrival(Store db,CreatorDirectory current,NativeRepairItem plan,object session,Action<bool,string> check){
        var root=RuntimePaths.TestDirectory??throw new InvalidOperationException("缺少隔离测试目录");
        var folders=new MediaFolders(Path.Combine(root,"下载"),Path.Combine(root,"出片"));
        MediaLibraryPaths.Commit(MediaLibraryPaths.ReadForEdit(),folders);
        var show=db.Shows().Single(x=>x.Id==plan.ShowId);
        db.SaveProof(show,plan.Season,plan.Subject,[new(3,3,"2020-01-01")],[]);
        check(db.SourceOptions(show.Id,plan.Season).Length==0,"离线测试的来源清单为空");
        var state=db.Control();
        using var connection=new SqliteConnection(new SqliteConnectionStringBuilder{
            DataSource=Path.Combine(root,"offline.db"),Mode=SqliteOpenMode.ReadWrite,Pooling=false
        }.ToString());
        connection.Open();
        void Sql(string text,string value=""){
            using var command=connection.CreateCommand();
            command.CommandText=text;
            if(text.Contains("$value"))command.Parameters.AddWithValue("$value",value);
            command.ExecuteNonQuery();
        }
        Sql("""
            CREATE TABLE migration_history(idx INTEGER PRIMARY KEY,show_id TEXT NOT NULL,episode TEXT NOT NULL,
                render TEXT NOT NULL,upload TEXT NOT NULL,state TEXT NOT NULL);
            INSERT INTO migration_history VALUES(230,'test','3','done','submitted','待核实');
            """);
        var history=db.MigrationHistory();
        string Receive(){
            try{
                return db.AcquireRepairRawAsync(show.Id,plan.Subject,plan.Season,plan.Episode,
                    (_,_)=>throw new Exception("离线测试不应解析播放页"),()=>{},null,default,
                    ()=>throw new Exception("离线测试不应建立网络连接"),
                    (_,_)=>throw new Exception("离线测试不应请求页面")).GetAwaiter().GetResult();
            }catch(InvalidDataException ex){return ex.Message;}
            catch(InvalidOperationException ex){return ex.Message;}
        }
        void Update(NativeRepairItem[] items){
            db.IndexPublished(session,plan.Uid,current);
            db.IndexRepairPlan(session,plan.Uid,current,items);
        }
        Update([]);
        check(Receive().Contains("旧回执疑账"),"普通接收仍拦截同集旧回执疑账");
        Update([plan with{Blocked="同集待人工复核"}]);
        check(Receive().Contains("原稿状态不支持"),"待核的计划不能放宽历史防重");
        Update([plan]);
        string allowed=Receive();
        check(allowed.Contains("可用来源均无本集"),"仅已核实的本地备片可越过旧账进入来源核对");
        Store.ClearPublished(session);
        check(Receive().Contains("旧回执疑账"),"会话失效后恢复普通接收的旧账保护");
        Update([plan]);
        foreach(var status in new[]{"intent","unknown","accepted"}){
            Sql("""
                INSERT INTO offline_submissions(attempt,account,show_id,season,episode,version,state,generation)
                VALUES('fixture','test-account','test',1,3,'v1',$value,1)
                ON CONFLICT(attempt) DO UPDATE SET state=excluded.state
                """,status);
            check(Receive().Contains("受理或未决投稿"),"备片仍保留现有投稿防重 "+status);
        }
        Sql("DELETE FROM offline_submissions WHERE attempt='fixture'");
        Sql("""
            CREATE TABLE IF NOT EXISTS sample_delivery(render_id INTEGER PRIMARY KEY,show_id TEXT NOT NULL,season INTEGER NOT NULL,
                episode INTEGER NOT NULL,digest TEXT NOT NULL UNIQUE,result TEXT NOT NULL DEFAULT '',UNIQUE(show_id,season,episode));
            INSERT INTO sample_delivery(render_id,show_id,season,episode,digest) VALUES(7,'test',1,3,'fixture');
            """);
        check(Receive().Contains("已有绑定成片"),"备片仍拦截已绑定成片");
        Sql("DELETE FROM sample_delivery WHERE render_id=7");
        Sql("""
            INSERT INTO local_intake(id,site,show_id,season,episode,source,tail,local_file,output,encoder,
                digest,tail_hash,size,bind,state,first_seen)
            VALUES(1,'test','test',1,3,'missing','','','','','fixture','fixture',1,0,'queued',0)
            """);
        check(Receive().Contains("队列记录"),"同集仍在队列不能再次接收");
        Sql("DELETE FROM local_intake WHERE id=1");
        var file=MediaLibraryPaths.EpisodePath(folders.Download,show.Local,plan.Episode);
        var watch=JsonSerializer.Serialize(new{
            Gap=new DiscoveryEpisode("FSDM",show.Id,1,3,"日历接力",DateTimeOffset.UtcNow),
            plan.Subject,Route=new SourceRoute(show.Id,1,3,"FSDM","番薯",show.Site,"1",0,false),
            Source=file,Digest="fixture",Size=1048576,Line="线路1",RepairOf=plan.Original.Bvid
        });
        Sql("INSERT INTO watch_play(show,season,episode,receipt) VALUES('test',1,3,$value)",watch);
        check(Receive().Contains("接收凭据")&&!File.Exists(file),"有凭据但原片缺失应明确核对路径，不能误报已保存");
        Sql("UPDATE watch_play SET receipt='{' WHERE show='test' AND season=1 AND episode=3");
        check(Receive().Contains("记录损坏"),"接收凭据损坏时不放行");
        Sql("DELETE FROM watch_play WHERE show='test' AND season=1 AND episode=3");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        using(var stream=new FileStream(file,FileMode.CreateNew,FileAccess.Write))stream.SetLength(1048576);
        check(Receive().Contains("下载目录已有本集原片"),"本地已有原片不能重复下载");
        check(db.Control()==state&&db.MigrationHistory().SequenceEqual(history)&&db.Intakes().Count==0&&
            db.NativePosts(plan.Uid).Length==0,"前置核对不修改旧账、不启动任务、不产生收件与投稿");
    }
}
