using System.Text.Json;
using Xuji.Core;

public static class CatalogWatchTests {
    static void Cadence(string temp,Action<bool,string> check){
        var dir=Directory.CreateDirectory(Path.Combine(temp,"cadence-"+Guid.NewGuid().ToString("N"))).FullName;
        var database=Path.Combine(dir,"cadence.db");
        using var db=new Store(database);
        var day=DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).Date.AddDays(1);
        var start=new DateTimeOffset(day,TimeSpan.FromHours(8)).AddSeconds(-65);
        int weekday=((int)start.DayOfWeek+6)%7+1;
        var weekend=new SiteDetail("Old","上日",1,"日本",weekday,"ok",[1,2],[1],[],[],[]);
        var next=weekend with{Id="Now",Title="新日",Weekday=weekday%7+1};
        void Put(int offset,int before,int after){
            var list=new[]{weekend with{Episodes=[1,before]},next with{Episodes=[1,after]}};
            foreach(var detail in list)File.WriteAllText(Path.Combine(dir,"detail-"+detail.Id+"-1.json"),JsonSerializer.Serialize(detail));
            var scan=new SiteScan("Week","main",start.AddSeconds(offset),[1,2,3,4,5,6,7],list);
            File.WriteAllText(Path.Combine(dir,"catalog.json"),JsonSerializer.Serialize(scan));
        }
        db.StartDrill();
        db.WatchCatalog(dir,"Week",300);
        bool Tick(int offset)=>db.PollCatalogAt(start.AddSeconds(offset),CatalogProbe.Read);
        DiscoveryRow Get(string id)=>db.Discoveries(start.AddMinutes(6)).Single(x=>x.Id==id);
        Put(0,2,2);
        check(Tick(0)&&Get("Old").Tail=="2"&&Get("Now").Tail=="2","02-10.01 full weekly setup");
        Put(117,3,5);
        check(!Tick(119)&&Tick(120)&&Get("Old").Tail=="2"&&Get("Now").Tail=="5","02-10.01 China midnight switches fast lane without rewriting previous day");
        using(var other=new Store(database)){
            check(other.CatalogWatches().Single().Due==start.AddSeconds(240),"02-10.01 different connection sees durable fast cadence");
        }
        Put(236,4,6);
        check(Tick(240)&&Get("Old").Tail=="2"&&Get("Now").Tail=="6"&&db.CatalogWatches().Single().Due==start.AddSeconds(300),"02-10.01 fast updates do not postpone main deadline");
        check(Tick(300)&&Get("Old").Tail=="4"&&Get("Now").Tail=="6","02-10.01 main catches up untouched day");
        Put(10,9,9);
        check(Tick(420)&&Get("Now").Tail=="6"&&Get("Old").Tail=="4","02-10.01 replayed pre-midnight clock cannot regress either lane");
        db.Stop();
    }
    public static void Run(string temp,Action<bool,string> check){
        Cadence(temp,check);
        var dir=Directory.CreateDirectory(Path.Combine(temp,"watch-"+Guid.NewGuid().ToString("N"))).FullName;
        string Local(string name)=>Path.Combine(dir,name);
        var dbPath=Local("watch.db");
        var time=DateTimeOffset.FromUnixTimeMilliseconds(DateTimeOffset.UtcNow.AddSeconds(2).ToUnixTimeMilliseconds());
        var day=((int)time.ToOffset(TimeSpan.FromHours(8)).DayOfWeek+6)%7+1;
        const string site="Star",id="DemoS";
        var entry=new SiteDetail(id,"星光",1,"日本",day,"ok",[1,2,3,4,5],[1,2,4],[],[],[]);
        void Write(int sec,SiteDetail data,int[]? days=null,string? block=null){
            var scan=new SiteScan(site,"main",time.AddSeconds(sec),days??[1,2,3,4,5,6,7],[data],block,block==null?null:time.AddHours(1));
            File.WriteAllText(Local("detail-DemoS-1.json"),JsonSerializer.Serialize(data));
            File.WriteAllText(Local("catalog.json"),JsonSerializer.Serialize(scan));
        }
        static bool Refused(Action a){
            try{a();return false;}catch(Exception e)when(e is InvalidDataException or InvalidOperationException or ArgumentException){return true;}
        }
        using var db=new Store(dbPath);
        CatalogWatch Head()=>db.CatalogWatches().First();
        bool Poll(int sec)=>db.PollCatalogAt(time.AddSeconds(sec),CatalogProbe.Read);
        DiscoveryRow Current(int sec)=>db.Discoveries(time.AddSeconds(sec)).Single(x=>x.Id==id);
        check(Refused(()=>db.WatchCatalog(dir,site,10)),"watch stopped must not register");
        db.StartDrill();
        check(Refused(()=>db.WatchCatalog(dir,site,9))&&Refused(()=>db.WatchCatalog(dir,site,3601))&&
            Refused(()=>db.WatchCatalog(dir,"x/y",10))&&Refused(()=>db.WatchCatalog(dir,site,10,db.Control().Generation-1)),"watch validates identity, interval and stale UI generation");
        var reg=db.WatchCatalog(dir,site,10);
        check(Refused(()=>db.WatchCatalog(dir,site,10))&&Refused(()=>db.WatchCatalog(dir,"alternate",10)),"watch prevents duplicate folder and site");
        Write(0,entry);
        check(Poll(0)&&Head() is {State:"已更新",Failures:0}&&Head().LastGood==time,"watch first full scan records source clock");
        check(Current(0) is {Status:"待核准",Gaps:"3",Tail:"5"}&&!db.Shows().Any()&&!db.Intakes().Any(),"watch no auto enroll or receipt");
        db.ConfirmDiscovery(site,id,1,time);
        db.SetPermission(id,"tracking",true);db.SetPermission(id,"download",true);
        var first=db.DiscoveryQueue(time);
        check(first.Count==2&&first.Select(x=>x.Episode).Distinct().Count()==2,"watch main and fast lane one gap each");
        int history=db.Events().Count;
        check(!Poll(9)&&Poll(10)&&Head().State=="无变化"&&Head().LastGood==time&&db.Events().Count==history,"watch dedup neither repeats events nor refreshes old clock");
        db.SetScopePaused("preparation","",true);
        Write(15,entry with{Episodes=[1,2,3,4,5,6]});
        check(!Poll(21)&&Head().LastGood==time,"watch respects preparation pause");
        db.SetScopePaused("preparation","",false);
        check(Poll(22)&&Current(22).Tail=="5,6"&&db.DiscoveryQueue(time.AddSeconds(22)).Single(x=>x.Episode==3).FirstSeen==first.Single(x=>x.Episode==3).FirstSeen,"watch new tail preserves first gap wait");
        using(var restart=new Store(dbPath)){
            check(restart.CatalogWatches().Single().LastGood==time.AddSeconds(15),"watch survives worker/store reopen");
        }
        File.WriteAllText(Local("catalog.json"),"{");
        check(Poll(32)&&Head().State=="退避"&&Head().Due==time.AddSeconds(52)&&Current(32).LastGood==time.AddSeconds(15)&&
            db.DiscoveryQueue(time.AddSeconds(32)).Count==0,"watch unreadable catalog retains evidence but freezes eligibility");
        check(!Poll(51)&&Poll(52)&&Head().Failures==2&&Head().Due==time.AddSeconds(92),"watch doubles delay");
        check(Poll(92)&&Head() is {State:"已暂停",Due:null,Failures:3}&&!Poll(999),"watch third failure requires manual retry");
        Write(93,entry,[1,2,3]);
        check(db.RetryCatalog(reg.Id)&&Poll(94)&&Head().State=="部分失败"&&Current(94).Status=="周表不全","watch partial week cannot refresh trusted evidence");
        Write(95,entry);
        check(db.RetryCatalog(reg.Id)&&Poll(96)&&Head() is {State:"已更新",Failures:0}&&Current(96).LastGood==time.AddSeconds(95),"watch corrected evidence resumes");
        Write(85,entry);
        check(Poll(107)&&Current(107).LastGood==time.AddSeconds(95)&&Head().State=="退避","watch stale snapshot cannot overwrite newer source");
        Write(108,entry,block:"limited");
        check(db.RetryCatalog(reg.Id)&&Poll(109)&&Head().State=="已暂停"&&!db.RetryCatalog(reg.Id)&&Current(109).Status.Contains("限速"),"watch manual retry never clears site cooldown early");
        check(db.StopCatalog(reg.Id)&&!db.StopCatalog(reg.Id)&&!Poll(110)&&Head().State=="已停止","watch stop idempotent");
        var retry=db.WatchCatalog(dir,site,10);
        Write(111,entry);
        using var peer=new Store(dbPath);
        bool competed=false;
        bool landed=db.PollCatalogAt(time.AddSeconds(112),(path,key,when,ct)=>{
            competed=peer.PollCatalogAt(when,CatalogProbe.Read);
            peer.StopCatalog(retry.Id);
            return CatalogProbe.Read(path,key,when,ct);
        });
        check(!competed&&!landed&&Head().State=="已停止"&&Current(112).LastGood==time.AddSeconds(95),"watch stop during read fences result and second worker");
        db.WatchCatalog(dir,site,10);
        using(var cts=new CancellationTokenSource()){
            bool cancelled=false;
            try{db.PollCatalogAt(time.AddSeconds(114),(path,key,when,ct)=>{cts.Cancel();ct.ThrowIfCancellationRequested();return null!;},cts.Token);}
            catch(OperationCanceledException){cancelled=true;}
            check(cancelled&&Head() is {State:"等待",Failures:0},"watch cancellation returns lease without failure");
        }
        bool interrupted=db.PollCatalogAt(time.AddSeconds(130),(path,key,when,ct)=>{
            peer.Stop();peer.StartDrill();return CatalogProbe.Read(path,key,when,ct);
        });
        check(!interrupted&&!Head().Active&&Head().State=="已失效"&&!Poll(200),"watch stop and resume cannot revive old generation");
        db.Stop();db.SetDispatch(new(WorkMode.Stock,PriorityMode.Normal));db.StartDrill();
        check(Refused(()=>db.WatchCatalog(dir,site,10)),"watch stock mode cannot claim preparation");
        db.Stop();
    }
}