using Microsoft.Data.Sqlite;
using Xuji.Core;
static class CollectionWorkTests {
    const string account="xuji-offline-media";
    static void Make(string path,Store db){
        db.UpsertLibraryShow("series37","模拟番37","",[],"");
        foreach(var p in new[]{"tracking","download","upload"})db.SetPermission("series37",p,true);
        var key=db.BeginOfflineSubmission(account,"series37",1,2,"sample-version",db.Control().Generation).Attempt;
        using(var platform=new Store(path+".simulated-platform.db")){
            var receipt=platform.CreateFixtureReceipt(account,key);
            db.AcceptOfflineReceipt(key,receipt.Aid,receipt.Bvid,receipt.Completed);
        }
        db.Deliveries();
        using var seed=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Pooling=false}.ToString());
        seed.Open();using var cmd=seed.CreateCommand();
        cmd.CommandText="INSERT INTO sample_delivery VALUES(17,'series37',1,2,'sample-version','回读一致')";
        cmd.ExecuteNonQuery();
        db.PublishSample(17);
    }
    public static void Run(string temp,Action<bool,string> check){
        void Test(bool ok,string label)=>check(ok,"05-32 页面 "+label);
        bool Busy(Action action){
            try{action();return false;}catch(CollectionPageBusyException){return true;}
        }
        string path=Path.Combine(temp,"order-"+Guid.NewGuid()+".db");
        using var a=new Store(path);using var b=new Store(path);
        a.StartDrill();
        var generation=a.Control().Generation;
        Make(path,a);
        var preview=a.SampleSnapshot(17);
        a.WithCollectionPage("100",()=>{
            Test(Busy(()=>b.BeginCapture("100",1))&&b.CurrentCapture("100")==null,"同账号采集独占且不残留空轮次");
            Test(b.BeginCapture("200",1).Account=="200","另一账号可独立采集");
            return true;
        });
        var page=b.BeginCapture("100",1);
        a.WithCollectionPage("100",()=>{
            Test(Busy(()=>b.ImportCaptureFiles(page,["absent"],true,false))&&b.CaptureOverview("100").Blocked==0,"占用时不读取导入路径或改页状态");
            return true;
        });
        b.RequestSeasonAudit(17);b.RequestSeasonAudit(17);
        Test(b.Events().Count(x=>x.Kind=="SEASON_CHECK_REQUEST")==1,"同轮手工刷新合并");
        var job=b.QueueSampleOrder(17,preview,generation);
        Test(job==b.QueueSampleOrder(17,preview,generation)&&b.PendingOrders().Count==1,"重复确认只产生一条待处理任务");
        var stamp=DateTimeOffset.UtcNow;
        a.WithCollectionPage(account,()=>{
            Test(Busy(()=>b.SampleSnapshot(17))&&Busy(()=>b.ApplySampleOrder(17,preview)),"核对与排序共享互斥页");
            Test(b.AuditNextSeason(stamp)&&b.SeasonAudits().Single() is {Status:"页面忙，等待复核",Checked:null,Published:null},"核对遇忙清空旧结果，不报成功");
            var retry=b.SeasonAudits().Single().Due;
            b.RequestSeasonAudit(17);
            Test(b.SeasonAudits().Single().Due==retry&&!b.AuditNextSeason(retry.AddMilliseconds(-1)),"人工刷新不打断延期");
            Test(b.ProcessSampleOrder(stamp,generation)&&b.PendingOrders().Single() is {Status:"等待页面",Attempts:1},"持久排序忙时延期");
            return true;
        });
        using var next=new Store(path);
        var due=next.PendingOrders().Single().Due;
        Test(!next.ProcessSampleOrder(due.AddMilliseconds(-1),generation)&&next.SampleSnapshot(17).Members.Length==0,"到期前不落库、不改平台成员");
        Test(next.AuditNextSeason(due)&&next.SeasonAudits().Single() is {Published:1,Members:0,Failures:0},"到期重开页并清除失败");
        Test(next.ProcessSampleOrder(due,generation)&&next.PendingOrders().Single().Status=="回读一致"&&
            next.SampleSnapshot(17).Members.SequenceEqual(preview.Archives.Select(x=>x.Aid)),"重新打开库后按确认顺序处理并回读");
        Test(!next.ProcessSampleOrder(due,generation)&&!next.CancelSampleOrder(job),"已完成任务不会重复或被取消");
        var reconcile=next.QueueSampleOrder(17,preview,generation);
        next.ProcessSampleOrder(DateTimeOffset.UtcNow,generation);
        Test(next.PendingOrders().Single(x=>x.Id==reconcile).Note.Contains("未重复写入"),"重放提交后未回账的任务只做回读");
        var cancelled=next.QueueSampleOrder(17,preview,generation);
        Test(next.CancelSampleOrder(cancelled)&&!next.ProcessSampleOrder(DateTimeOffset.UtcNow,generation),"手动取消撤销授权");
        var blocked=next.QueueSampleOrder(17,preview,generation);
        next.SetPermission("series37","upload",false);
        next.ProcessSampleOrder(DateTimeOffset.UtcNow,generation);
        Test(next.PendingOrders().Single(x=>x.Id==blocked).Status=="待核实","撤销上传权限阻止后台保存");
        next.SetPermission("series37","upload",true);
        var stale=next.QueueSampleOrder(17,preview,generation);
        next.Stop();next.StartDrill();
        Test(!next.ProcessSampleOrder(DateTimeOffset.UtcNow,next.Control().Generation)&&next.PendingOrders().Single(x=>x.Id==stale).Status=="已失效","停止再启动不复活旧确认");
        try{next.QueueSampleOrder(17,preview,generation);Test(false,"拒绝迟到确认");}
        catch(InvalidOperationException){Test(true,"确认前发生停机则拒绝迟到点击");}
        var current=next.Control().Generation;
        var held=next.QueueSampleOrder(17,preview,current);
        a.WithCollectionPage(account,()=>{
            var now=DateTimeOffset.UtcNow;
            for(int i=0;i<=10;i++){
                if(!b.ProcessSampleOrder(now,current))throw new Exception("retry lost");
                var row=b.PendingOrders().Single(x=>x.Id==held);
                if((row.Due-now).TotalSeconds>60)throw new Exception("backoff exceeded");
                now=row.Due;
            }
            Test(b.PendingOrders().Single(x=>x.Id==held) is {Status:"待核实",Attempts:10},"延期最长 60 秒，连续占用达上限转人工");
            return true;
        });
        Test(next.Submissions().Count==1&&next.SampleSnapshot(17).Members.Length==1,"无额外受理，不移出已公开成员");
    }

    public static async Task Worker(string path,Action<bool,string> check){
        void Test(bool ok,string label)=>check(ok,"05-32 进程 "+label);
        using var db=new Store(path);
        Make(path,db);
        var preview=db.SampleSnapshot(17);
        using var other=new Store(path);
        other.WithCollectionPage(account,()=>{
            db.QueueSampleOrder(17,preview,db.Control().Generation);
            var end=DateTime.UtcNow.AddSeconds(8);
            while(db.PendingOrders().Single().Status=="待处理"&&DateTime.UtcNow<end)Thread.Sleep(100);
            Test(db.PendingOrders().Single().Status=="等待页面","真实 Worker 遇桌面持页不误报完成");
            return true;
        });
        var dream=SeasonRepair.DreamFixture(DateTimeOffset.UtcNow);
        db.QueueSeasonRepair(dream,()=>SeasonRepair.DreamFixture(DateTimeOffset.UtcNow));
        var until=DateTime.UtcNow.AddSeconds(22);
        while((db.SeasonRepairs().Single().State!="回读一致"||db.PendingOrders().Single().Status!="回读一致")&&DateTime.UtcNow<until)await Task.Delay(150);
        Test(db.PendingOrders().Single().Status=="回读一致"&&db.SampleSnapshot(17).MemberCount==1,"后台到期消费排序任务，模拟库有序成员回读");
        Test(db.SeasonRepairs().Single() is {State:"回读一致",Verified:4,Total:4},"后台完成修复队列与四集终核");
        using var platform=new Store(path+".simulated-platform.db");
        var steps=platform.Events().Where(x=>x.Kind=="DREAM_ORDER_COMMIT").OrderBy(x=>x.Id).ToList();
        Test(steps.Count==4&&steps[2].Detail.EndsWith("7001,7002,7003")&&steps[3].Detail.EndsWith("7001,7002,7003,7004"),"独立模拟平台先回填 1–3 再补第 4 集");
    }
}
