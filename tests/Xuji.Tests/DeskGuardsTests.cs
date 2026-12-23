using Xuji.Core;

public static class DeskGuardsTests {
    public static void Run(string temp,string fixture,Action<bool,string> check){
        const string show="Sweep38";
        void Test(bool ok,string label)=>check(ok,"按季批选 · "+label);
        var root=Directory.CreateDirectory(Path.Combine(temp,"desk-guards-"+Guid.NewGuid().ToString("N"))).FullName;
        var files=Directory.CreateDirectory(Path.Combine(root,"metadata")).FullName;
        foreach(var file in Directory.GetFiles(fixture,"*.json"))
            File.Copy(file,Path.Combine(files,Path.GetFileName(file)));
        var path=Path.Combine(root,"offline.db");
        using var db=new Store(path);
        if(Store.InstalledVersion is string version)db.ActivateRelease(version);
        var now=DateTimeOffset.UtcNow.AddMinutes(-1);
        var detail=new SiteDetail(show,"星港",1,"日本",2,"ok",[1,2,3,4,5],[1,2,4],[],[],[]);
        db.RecordScan(new("FSDM","main",now,[1,2,3,4,5,6,7],[detail]),now);
        db.ConfirmDiscovery("FSDM",show,1,now);
        foreach(var key in new[]{"tracking","download","upload"})db.SetPermission(show,key,true);
        db.SaveBangumiCalendar(BangumiCalendar.Parse(File.ReadAllText(Path.Combine(files,"calendar.json"))));
        db.BindBangumi(show,380001);
        var preview=db.PreviewSweep(show,1,Path.Combine(files,"sweep.json"),default);
        if(!preview.CanApply||db.ApplySweep(preview,default)!=3)throw new InvalidOperationException("联搜前置失败。");
        DeskReport Read()=>db.ReadDesk(show,1);
        DeskReport Start(){
            if(!db.StartOffline(db.Control().Generation,false))throw new InvalidOperationException("离线启动失败。");
            return Read();
        }
        bool Denied(DeskReport desk,int[] episodes,bool mirror=false){
            try{db.DeskSelection(desk,episodes,mirror);return false;}
            catch(InvalidOperationException){return true;}
        }
        var stopped=Read();
        Test(stopped.Intent=="stopped"&&stopped.Rows.Length==5&&stopped.Rows.All(r=>!r.CanReceive&&!r.CanMirror)&&
             Denied(stopped,[3,5]),"停机可查联搜结果但不可登记");
        var live=Start();
        var events=db.Events();
        var selected=db.DeskSelection(live,[5,3],false);
        Test(live.Filter("缺口").Single().Episode==3&&live.Filter("新增").Single().Episode==5&&
             live.Filter("可投递").Select(r=>r.Episode).SequenceEqual(new[]{3,5})&&
             selected.SequenceEqual(db.SourceRoutes(show,1).Where(r=>r.Episode is 3 or 5))&&
             selected[0].Source=="FSDM"&&selected[1].Source=="AniCh","只选缺口及新增，按集号返回各自的首选来源");
        Test(live.Filter("可镜像").Length==0&&Denied(live,[3,5],true)&&
             live.Filter("全部",2).Single() is {Options:2,CanReceive:false},"多条观察不代表有附件，也不覆盖已有库存");
        Test(Denied(live,[])&&Denied(live,[3,3])&&Denied(live,[3,2])&&Denied(live,[3,99])&&
             Denied(live,Enumerable.Range(1,201).ToArray()),"空选、重复、混入已有或未知集、超量均整批阻断");
        var forged=live with{Rows=live.Rows.Select(r=>r.Episode==5?r with{Route=r.Route! with{Source="FSDM"}}:r).ToArray()};
        Test(Denied(forged,[3,5])&&Denied(live with{Revision="old"},[3])&&Denied(live with{Generation=0},[3]),
             "拒绝替换末集来源、伪造修订和代次");
        Test(db.Events().SequenceEqual(events)&&db.Inbox().Count==0&&db.MirrorJobs().Length==0&&
             db.Intakes().Count==0&&db.Jobs().Count==0,"反复预检不登记任务、不写事件");
        db.Stop();
        var restarted=Start();
        Test(restarted.Generation!=live.Generation&&Denied(live,[3,5])&&db.DeskSelection(restarted,[3,5],false).Length==2,
             "停止再运行即使线路相同仍须重新选择");
        db.SetPermission(show,"download",false);
        Test(Read().Rows.All(r=>!r.CanReceive&&!r.CanMirror)&&Denied(restarted,[3,5]),"撤销下载后旧选择不可用");
        db.Stop();
        db.SetPermission(show,"download",true);
        db.SetPermission(show,"upload",true);
        db.PinSource(show,1,"FSDM");
        var pinned=Start();
        Test(pinned.Filter("可投递").Single().Episode==3&&pinned.Filter("全部",5).Single().Route==null&&
             Denied(pinned,[3,5]),"固定原站时不偷偷换备用来源，末集无线路整批阻断");
        db.Stop();
        db.PinSource(show,1,"");
        var hit=db.SourceCandidates(show,1).Single(h=>h.Source=="AniCh"&&h.Bound);
        var rss=db.ImportSourceEpisodes(hit,"""
            <rss version="2.0"><channel><title>星港</title>
              <item><title>第5话</title><enclosure type="video/mp4" url="https://fixture.invalid/desk5.mp4"/></item>
            </channel></rss>
            """,true);
        var mirror=Start();
        Test(rss.Status=="ok"&&mirror.Filter("可镜像").Single().Episode==5&&
             db.DeskSelection(mirror,[5],true).Single() is {Source:"AniCh",Attachment:true}&&
             Denied(mirror,[5,3],true)&&db.DeskSelection(mirror,[5,3],false).Length==2,
             "本机附件清单与观察混批仅能投递，单选有附件集才可进镜像预检");
        using(var other=new Store(path)){
            var attempt=other.BeginOfflineSubmission("desk-test",show,1,5,"sample-5",mirror.Generation);
            other.MarkSubmissionUnknown(attempt.Attempt);
        }
        var occupied=Read();
        Test(Denied(mirror,[3,5])&&Denied(occupied,[3,5])&&Denied(occupied,[5],true)&&
             occupied.Filter("待核对",5).Single() is {CanReceive:false,CanMirror:false}&&
             db.DeskSelection(occupied,[3],false).Single().Episode==3,
             "另一连接写入未决回执，旧预览和新混批都拒绝，未占用集仍可单选");
        Test(db.Submissions().Single().State=="unknown"&&db.Inbox().Count==0&&db.MirrorJobs().Length==0&&
             db.Intakes().Count==0&&db.Deliveries().Count==0,"未决回执原样保留，未残留部分任务");
        db.Stop();
    }
}
