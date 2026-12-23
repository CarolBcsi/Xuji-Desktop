using Microsoft.Data.Sqlite;
using Xuji.Core;

public static class EpisodeEvidenceTests {
    public static void Run(string temp,Action<bool,string> check){
        var home=Directory.CreateDirectory(Path.Combine(temp,"episode-"+Guid.NewGuid().ToString("N"))).FullName;
        var path=Path.Combine(home,"offline.db");
        var now=DateTimeOffset.FromUnixTimeMilliseconds(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        const string site="alpha",id="show1";
        var good=new SiteDetail(id,"样片",1,"日本",3,"ok",[1,2,3,4,6,8,12,15,20,25,27,30,36],[1],[2],[3],[4]);
        var other=good with{Title="另一站",Episodes=[90,91],Local=[90],Rendered=[],Published=[],Review=[]};
        using var store=new Store(path);
        EpisodeEvidence Read()=>store.ReadEpisodeEvidence(site,id,1,now);
        static bool Refused(Action read){try{read();return false;}catch(InvalidOperationException){return true;}}
        check(Refused(()=>Read())&&store.Control().Intent=="stopped","03-19 empty database has no trusted episode history");
        void Scan(string source,int minutes,params SiteDetail[] entries)=>
            store.RecordScan(new SiteScan(source,"main",now.AddMinutes(minutes),[1,2,3,4,5,6,7],entries),now);
        Scan(site,-5,good,other with{Season=2,Title="另一季"},good with{Id="failed",Status="failed"});
        Scan("beta",-5,other);
        check(Refused(()=>store.ReadEpisodeEvidence(site,"failed",1,now))&&
            Refused(()=>store.ReadEpisodeEvidence("unknown",id,1,now))&&Refused(()=>store.ReadEpisodeEvidence(site,id,3,now)),
            "03-19 missing trusted detail never falls back across show, season or site");
        var unbound=Read();
        check(!unbound.Bound&&unbound.LastGood==now.AddMinutes(-5)&&unbound.Status=="待核准"&&unbound.Requested.Length==0,
            "03-19 pending identity provides history but no executable episode");
        store.ConfirmDiscovery(site,id,1,now);
        store.SetPermission(id,"tracking",true);store.SetPermission(id,"download",true);
        store.SetPermission(id,"upload",true);
        check(Read() is {Status:"暂停或停止",Bound:true,Requested.Length:0},"03-19 stopped view does not grant receive rights");
        store.StartDrill();
        var gaps=store.DiscoveryQueue(now);
        check(Read().Requested.SequenceEqual(gaps.Select(x=>x.Episode))&&Read().Requested.SequenceEqual([6,8,12,15,20,25,27,30,36]),
            "03-19 only real noncontiguous discovery gaps, never fabricated intermediate episodes");

        // This private fixture has no real media, no actual encoder and no external platform.
        using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Pooling=false}.ToString());
        db.Open();
        void Inject(string sql){
            using var command=db.CreateCommand();command.CommandText=sql;command.ExecuteNonQuery();
        }
        _=store.Inbox();_=store.RenderJobs();_=store.Deliveries();
        Inject("""
            INSERT INTO local_inbox(site,show_id,season,episode,kind,first_seen,folder,tail,tail_hash,bind,generation,state,note)
            SELECT 'alpha','show1',1,6,'缺口',1,'test','tail','hash',0,generation,'等待','' FROM control;
            INSERT INTO local_intake(site,show_id,season,episode,source,tail,local_file,output,encoder,digest,tail_hash,size,bind,state,first_seen,render_id)
            VALUES ('alpha','show1',1,8,'a','t','s8','o8','tools','h8','h',1,0,'queued',1,0),
                   ('alpha','show1',1,12,'a','t','s12','o12','tools','h12','h',1,0,'ready',1,12),
                   ('alpha','show1',1,15,'a','t','s15','o15','tools','h15','h',1,0,'ready',1,15),
                   ('beta','show1',1,91,'a','t','s91','o91','tools','h91','h',1,0,'ready',1,91);
            INSERT INTO render_jobs(id,show_id,source,tail,output,ffmpeg,ffprobe,source_hash,tail_hash,state,generation)
            VALUES (12,'show1','s12','t','o12','tools','tools','h12','h','running',1),
                   (15,'show1','s15','t','o15','tools','tools','h15','h','completed',1),
                   (20,'show1','s20','t','o20','tools','tools','h20','h','completed',1),
                   (91,'show1','s91','t','o91','tools','tools','h91','h','completed',1);
            INSERT INTO sample_delivery(render_id,show_id,season,episode,digest) VALUES(20,'show1',1,20,'d20');
            INSERT INTO review_blocks VALUES('show1','样片',1,27,'fixture','2026-01-01T00:00:00Z');
            """);
        var attempt=store.BeginOfflineSubmission("xuji-offline-media",id,1,25,"fixture",store.Control().Generation);
        store.AcceptOfflineReceipt(attempt.Attempt,25,"BV0000000025",now);
        var events=store.Events().Count;
        var current=Read();
        check(current.Detail.Local.SequenceEqual([1,12,15])&&current.Detail.Rendered.SequenceEqual([2,15,20])&&
            current.Detail.Published.SequenceEqual([3])&&current.Detail.Review.SequenceEqual([4]),
            "03-19 merge ready and completed only; receipt does not imply public");
        check(current.Occupied.SequenceEqual([6,8,12,15,20])&&current.Requested.SequenceEqual([30,36]),
            "03-19 active inbox, intake, manual binding, review and accepted receipt suppress duplicate requests");
        var beta=store.ReadEpisodeEvidence("beta",id,1,now);
        var season=store.ReadEpisodeEvidence(site,id,2,now);
        check(beta.Detail.Local.SequenceEqual([90,91])&&beta.Detail.Rendered.SequenceEqual([91])&&beta.Occupied.SequenceEqual([91])&&
            season.Detail.Local.SequenceEqual([90])&&season.Detail.Rendered.Length==0&&season.Occupied.Length==0,
            "03-19 same show ID cannot leak evidence between sites or seasons");
        store.ReadHome(()=>check(Read().Requested.SequenceEqual([30,36]),"03-19 nested read savepoint without BEGIN conflict"));
        check(events==store.Events().Count&&store.Control().Intent=="simulation"&&
            store.Inbox().Single().Status=="等待"&&store.Intakes().Single(x=>x.Episode==8).State=="queued"&&
            !File.Exists(path+".simulated-platform.db"),"03-19 projection neither schedules nor opens simulated archive");
        Inject("UPDATE render_jobs SET state='completed' WHERE id=12");
        check(Read().Detail.Rendered.SequenceEqual([2,12,15,20]),"03-19 new completion appears without reopening");
        var expired=store.ReadEpisodeEvidence(site,id,1,now.AddHours(1));
        check(expired.Status=="证据过期"&&expired.Requested.Length==0&&expired.Detail.Episodes.SequenceEqual(good.Episodes),
            "03-19 stale history is visible but non-executable");
        store.SetPermission(id,"download",false);
        check(Read() is {Status:"未授权下载",Requested.Length:0},"03-19 revoked download removes requests immediately");
        store.SetPermission(id,"download",true);
        store.Stop();store.SetDispatch(new(WorkMode.Stock,PriorityMode.Normal));store.StartDrill();
        check(Read().Requested.Length==0&&!Read().Occupied.Contains(6),"03-19 stock-only mode and expired inbox generation respected");
        store.Stop();
        Scan(site,-1,good with{Status="failed",Episodes=[999],Local=[999]});
        var history=Read();
        var row=store.Discoveries(now).Single(x=>x.Site==site&&x.Id==id&&x.Season==1);
        check((history.Status,history.LastGood,history.Bound)==(row.Status,row.LastGood,row.Bound)&&
            history.Status=="详情失败"&&history.Detail.Episodes.SequenceEqual(good.Episodes)&&history.Requested.Length==0,
            "03-19 failed observation retains trusted history and exact discovery status");
        Inject("UPDATE discovery SET trusted=(SELECT trusted FROM discovery WHERE site='alpha' AND id='show1' AND season=2) WHERE site='alpha' AND id='show1' AND season=1");
        check(Refused(()=>Read()),"03-19 mismatched stored identity rejected");
    }
}
