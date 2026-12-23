using Xuji.Core;

public static class EpisodeWorkTests {
    public static void Run(string temp,Action<bool,string> check){
        using var db=new Store(Path.Combine(temp,"episode-work-"+Guid.NewGuid().ToString("N")+".db"));
        const string uid="456",id="work9";
        var target=new EpisodeTarget("Sample",id,2);
        var linked=target with{Account=uid};
        var now=DateTimeOffset.UtcNow;
        var good=new SiteDetail(id,"核对用",2,"日本",2,"ok",[1,2,3,4,5,7],[1,2,4],[1],[1],[2]);
        void Scan(int min)=>db.RecordScan(new("Sample","main",now.AddMinutes(min),[1,2,3,4,5,6,7],[good]),now);
        static bool Refused(Action action){try{action();return false;}catch(InvalidOperationException){return true;}}
        Scan(-5);
        check(Refused(()=>db.ReadEpisodeWork(linked)),"episode work unbound never attaches archive by ID");
        db.ConfirmDiscovery("Sample",id,2,now);
        db.SetPermission(id,"tracking",true);db.SetPermission(id,"download",true);
        var held=db.ReadEpisodeWork(target);
        check(!held.Full&&held.Candidates.Length==0&&held.Sheet.Rows.Length==7,"episode work stopped, no auto full enrollment");
        db.SetFullCompletion(id,true);
        db.StartDrill();
        var active=db.ReadEpisodeWork(target);
        check(active.Candidates.SequenceEqual([3,5,7])&&active.FullPlan[6]=="缺少来源"&&active.FullPlan[4]=="本地复用","episode work local reuse, hole and missing source");
        check(Refused(()=>db.ReadEpisodeWork(linked)),"episode work invalid account cannot silently fall back");
        var a=db.BeginCapture(uid,1);
        var at=now.AddMinutes(-1);
        CaptureVideo Video(int n,string state)=>new(100+n,$"BV{100+n:0000000000}",id,2,n,"55",state);
        a=db.SaveCapturePage(a,new(uid,at,1,1,4,[Video(1,"public"),Video(2,"review"),Video(3,"public"),Video(7,"-2")]));
        check(Refused(()=>db.ReadEpisodeWork(linked)),"episode work incomplete archive never substitutes empty data");
        a=db.SaveCaptureCollection(a,new(uid,at,"55",id,2,1,[101]));
        var ready=db.ReadEpisodeWork(linked);
        check(ready.Candidates.SequenceEqual([5])&&ready.FullPlan[3]=="先核实稿件"&&ready.FullPlan[7]=="先核实稿件","episode work excludes unlinked public and rejected material");
        check(ready.Sheet.Rows[2].Membership=="公开未入集"&&ready.Sheet.Rows[5].Kind=="无源","episode work complete archive to matrix");
        var picked=db.PrepareEpisodePick(ready.Stamp,[5]);
        check(picked.Episodes.SequenceEqual([5])&&db.Inbox().Count==0,"episode work handoff only preselects");
        check(Refused(()=>db.PrepareEpisodePick(ready.Stamp,[3]))&&Refused(()=>db.PrepareEpisodePick(ready.Stamp,[5,5])),"episode work blocks duplicate and unsafe selections");
        Scan(-3);
        check(Refused(()=>db.PrepareEpisodePick(ready.Stamp,[5])),"episode work updated source invalidates pick");
        var newer=db.ReadEpisodeWork(linked);
        db.SaveCaptureCollection(a,new(uid,at,"55",id,2,2,[101,103]),true);
        check(Refused(()=>db.PrepareEpisodePick(newer.Stamp,[5])),"episode work changed archive invalidates pick");
        db.SetFullCompletion(id,false);
        check(db.ReadEpisodeWork(linked).FullPlan.Count==0,"episode work removal clears completion plan");
        var last=db.ReadEpisodeWork(linked);
        db.Stop();db.StartDrill();
        check(Refused(()=>db.PrepareEpisodePick(last.Stamp,[5])),"episode work changed generation invalidates pick");
        var reduced=db.BeginCapture(uid,1);
        reduced=db.SaveCapturePage(reduced,new(uid,now,1,1,1,[Video(1,"public")]));
        db.SaveCaptureCollection(reduced,new(uid,now,"55",id,2,1,[101]));
        check(Refused(()=>db.ReadEpisodeWork(linked)),"episode work missing archive across rounds must not be treated as a new gap");
        db.Stop();
        check(!db.Inbox().Any()&&!db.Intakes().Any()&&!db.Submissions().Any(),"episode work previews never enqueue");
    }
}