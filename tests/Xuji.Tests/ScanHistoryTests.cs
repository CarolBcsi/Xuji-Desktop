using System.Text.Json;
using Xuji.Core;

static class ScanHistoryTests {
    public static async Task Run(string temp,Action<bool,string> check){
        string root=Directory.CreateDirectory(Path.Combine(temp,"rounds-"+Guid.NewGuid().ToString("N"))).FullName;
        var path=Path.Combine(root,"history.db");
        var clock=DateTimeOffset.FromUnixTimeMilliseconds(DateTimeOffset.UtcNow.AddSeconds(2).ToUnixTimeMilliseconds());
        DateTimeOffset T(int minutes)=>clock.AddMinutes(minutes);
        var weekday=((int)clock.ToOffset(TimeSpan.FromHours(8)).DayOfWeek+6)%7+1;
        SiteDetail row=new("DemoA","演练",1,"日本",weekday,"ok",[1,2,3],[1],[],[],[]);
        SiteScan At(int minutes,params SiteDetail[] entries)=>new("Lab","main",T(minutes),[1,2,3,4,5,6,7],entries);
        using var db=new Store(path);
        ScanRound Latest()=>db.ScanHistory(T(20),"Lab","main").First();
        void Test(bool ok,string message)=>check(ok,"02-11.01 合成快照 "+message);
        Test(db.ScanHistory(T(0)).Count==0,"旧库无轮次不报无更新");
        db.RecordScan(At(0,row,row),T(0));
        Test(Latest() is {Outcome:"首次完整",Ratio:"1/1"},"完全重复番季归一，首次完整不作无更新");
        db.ConfirmDiscovery("Lab",row.Id,1,T(0));
        db.SetPermission(row.Id,"tracking",true);db.SetPermission(row.Id,"download",true);db.StartDrill();
        db.RecordScan(At(1,row with{Episodes=[3,1,2]}),T(1));
        Test(Latest().Outcome=="正常无更新"&&db.DiscoveryQueue(T(1)).Count==2,"同一集号集合乱序不算更新");
        db.RecordScan(At(2,row with{Episodes=[1,2,3,4]}),T(2));
        Test(Latest().Outcome=="内容有变化"&&db.DiscoveryQueue(T(2)).Count==3,"新增一集与无更新分开");
        db.RecordScan(At(3,row) with{Days=[1,2,4,6,7]},T(3));
        Test(Latest() is {Coverage:"缺日 3、5",Ratio:"0/1",Outcome:"周表不全"}&&!db.DiscoveryQueue(T(3)).Any(),"周表缺日禁止沿用旧缺口");
        db.RecordScan(At(4),T(4));
        Test(Latest().Outcome.Contains("空目录")&&Latest().Ratio=="0/0"&&!db.DiscoveryQueue(T(4)).Any(),"空目录结果未知而非无更新");
        var many=Enumerable.Range(0,59).Select(i=>row with{Id=i==0?row.Id:"EP"+i}).ToArray();
        string catalog=Path.Combine(root,"catalog.json");
        await File.WriteAllTextAsync(catalog,JsonSerializer.Serialize(At(5,many)));
        var scan=new LocalCatalog().Load(root,false,default);
        var failure=db.RecordScan(scan,T(5));
        Test(failure.Summary.Contains("可信 0/59")&&Latest() is {Ratio:"0/59",DetailFailed:3,Failed:3,Skipped:56,Unchecked:0}
            &&Latest().Outcome=="详情失败、熔断跳过","目录文件实际缺三份详情触发熔断，三失败五十六跳过等于 0/59");
        using(var reopened=new Store(path)){
            var last=reopened.ScanHistory(T(5),"Lab","main").First();
            Test(last==Latest()&&!reopened.DiscoveryQueue(T(5)).Any()&&reopened.Discoveries(T(5)).Single(x=>x.Id==row.Id) is {LastGood:var old,Tail:"2,3,4",Eligible:0}&&old==T(2),
                "重开保留最近可信时间与原集号，失败轮次不得执行");
        }
        db.RecordScan(At(6,row with{Status="unchecked"}),T(6));
        Test(Latest() is {Unchecked:1,Skipped:0,Failed:0,Outcome:"未检查"},"读取预算不足与失败、跳过分账");
        db.RecordScan(At(7,row,row with{Title="歧义"}),T(7));
        Test(Latest() is {Conflicts:1,DetailFailed:0,Failed:1,Ratio:"0/1"}&&!db.DiscoveryQueue(T(7)).Any(),"同一身份不同资料记冲突一次");
        db.RecordScan(At(8,row),T(8));
        db.RecordScan(At(8,row with{Episodes=[99]}),T(8));
        Test(Latest().Conflicts==1&&db.DiscoveryQueue(T(8)).Count==0,"同刻冲突不放行");
        db.RecordScan(At(9,row),T(9));
        db.RecordScan(At(9),T(9));
        Test(db.DiscoveryQueue(T(9)).Count==0&&Latest().Outcome.Contains("空目录"),"同刻空目录也停止旧证据");
        db.RecordScan(At(10,row),T(10));
        db.RecordScan(At(9,row),T(11));
        Test(Latest() is {Outcome:"较早快照",Unchecked:1}&&db.DiscoveryQueue(T(11)).Count==2,"迟到轮次只留记录，不覆盖更新证据");
        var fast=At(0,row) with{Site="Other",Lane="today",Days=[weekday]};
        db.RecordScan(fast,T(0));
        Test(db.ScanHistory(T(0),"Other","today").Single().Outcome=="首次完整"&&db.ScanHistory(T(0),"Lab","today").Count==0,"分站分通道查询不串账");
        var count=db.ScanHistory(T(11)).Count;
        try{db.RecordScan(At(12,row),T(12),new CancellationToken(true));}catch(OperationCanceledException){}
        Test(db.ScanHistory(T(12)).Count==count,"取消不写虚假轮次");
        db.RecordScan(At(12,row),T(58));
        Test(db.ScanHistory(T(58),"Lab").First() is {Outcome:"证据过期",Freshness:"已过期",Valid:0}&&db.DiscoveryQueue(T(58)).Count==0,
            "过期采集不延长可信时间");
        db.RecordScan(At(59,row with{Status="skipped"}) with{BlockReason="limited",RetryAt=T(80)},T(59));
        Test(Latest().Outcome=="站点暂停、暂停跳过"&&Latest().Detail.Contains("限速")&&!db.DiscoveryQueue(T(59)).Any(),"站点暂停独立于熔断");
        db.Stop();

        using var watch=new Store(Path.Combine(root,"watch.db"));
        watch.StartDrill();
        watch.WatchCatalog(root,"Lab",10);
        await File.WriteAllTextAsync(catalog,JsonSerializer.Serialize(At(0,row)));
        await File.WriteAllTextAsync(Path.Combine(root,"detail-DemoA-1.json"),JsonSerializer.Serialize(row));
        bool Poll(int sec)=>watch.PollCatalogAt(clock.AddSeconds(sec),CatalogProbe.Read);
        Test(Poll(0),"真实本机目录首次轮次");
        var events=watch.Events().Count;
        Test(Poll(11)&&watch.ScanHistory(T(1),"Lab","main").First().Outcome=="正常无更新"&&watch.Events().Count==events&&
            watch.CatalogWatches().Single().LastGood==clock,"同指纹巡检记录无变化，不重复事件也不延长证据");
        await File.WriteAllTextAsync(catalog,"{");
        Test(Poll(22)&&watch.ScanHistory(T(1)).First() is {Outcome:"读取失败",Ratio:"—",Captured:null},"索引损坏不虚构采集时钟和分母");
        watch.Stop();
    }
}
