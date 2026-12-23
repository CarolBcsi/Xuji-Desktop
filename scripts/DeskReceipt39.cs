using Xuji.Core;

// Run only on the disposable, stopped SweepMediaTests fixture. Both archive
// states and member lists are synthetic observations, never platform writes.
public static class DeskReceipt39 {
    public static void Run(string path,Action<bool,string> check){
        const string show="Sweep38",uid="390039",collection="39003901";
        var file=new FileInfo(path);
        var sandbox=file.Directory?.Parent;
        var root=Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar;
        if(!file.Exists||!file.FullName.StartsWith(root,StringComparison.OrdinalIgnoreCase)||
           file.Name!="offline.db"||file.Directory?.Name!="queue"||sandbox==null||
           !sandbox.Name.StartsWith("sweep-media-",StringComparison.Ordinal)||
           !Guid.TryParseExact(sandbox.Name["sweep-media-".Length..],"N",out _))
            throw new InvalidDataException("只接受独立联搜媒体演练库。");
        for(var dir=file.Directory;dir!=null;dir=dir.Parent)
            if(dir.Attributes.HasFlag(FileAttributes.ReparsePoint))throw new InvalidDataException("演练目录不可重定向。");
        var remote=new FileInfo(file.FullName+".simulated-platform.db");
        if(!remote.Exists||remote.Attributes.HasFlag(FileAttributes.ReparsePoint)||file.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException("缺少独立模拟平台副本或包含链接。");
        void Test(bool ok,string name){
            check(ok,"按季回执 · "+name);
            if(!ok)throw new InvalidDataException(name);
        }
        static DeskRow Row(DeskReport report,int episode)=>report.Rows.Single(r=>r.Episode==episode);
        static bool Count(DeskReport report,string name,int count,int highest)=>
            report.Metrics.Single(m=>m.Name==name)==new DeskMetric(name,count,highest);
        using var db=new Store(file.FullName);
        var control=db.Control();
        var receipts=db.Submissions().OrderBy(s=>s.Episode).ToArray();
        Test(control.Intent=="stopped"&&receipts.Select(r=>r.Episode).SequenceEqual([3,5])&&
            receipts.All(r=>r is {Show:show,Season:1,Account:"xuji-offline-media",State:"accepted"})&&
            db.CurrentCapture(uid)==null,"独立演练库已停机，两集仅有本机模拟受理，不推定公开");
        var before=db.ReadDesk(show,1);
        var deliveries=db.Deliveries().ToArray();
        using(var backend=new Store(remote.FullName)){
            foreach(var r in receipts){
                var durable=backend.FindFixtureReceipt(r.Account,r.Attempt);
                var row=Row(before,r.Episode);
                var delivery=deliveries.Single(d=>d.RenderId==row.RenderId);
                Test(durable!=null&&durable.Code==0&&durable.Aid==r.Aid&&durable.Bvid==r.Bvid&&
                    row is {Completed:true,Submission:"模拟回读一致",Archive:"未核实"}&&
                    delivery.Hash==r.Version&&delivery.Attempt==r.Attempt&&delivery.Aid==r.Aid,
                    $"第 {r.Episode} 集受管成片版本、投递、独立模拟平台和本机回执双编号一致");
            }
        }
        // The offline account name is not a public numeric UID. Map only
        // episode identities into a separately labelled synthetic archive.
        var a=receipts[0].Aid;
        var b=receipts[1].Aid;
        bool isolated=true;
        CaptureView Capture(string state3,string state5,params long[] members){
            var session=db.BeginCapture(uid,1);
            var videos=receipts.Select(r=>new CaptureVideo(r.Aid,r.Bvid,show,1,r.Episode,collection,
                r.Episode==3?state3:state5)).ToArray();
            session=db.SaveCapturePage(session,new(uid,DateTimeOffset.UtcNow,1,1,2,videos));
            var partial=db.ReadDesk(show,1);
            if(partial.Rows.Any(r=>r.Archive!="待核对"||r.CanReceive||r.CanMirror))
                throw new InvalidDataException("不完整档案不应借用上轮成员。");
            isolated&=Count(partial,"已入集",0,0)&&Count(partial,"档案公开",0,0)&&
                receipts.All(r=>Row(partial,r.Episode) is {Next:"补齐档案并核对归属",Review:true,Active:false,Position:"—"});
            db.SaveCaptureCollection(session,new(uid,DateTimeOffset.UtcNow,collection,show,1,members.Length,members));
            var view=db.CaptureOverview(uid);
            if(!view.Assessment.Complete||view.Changes.Any(x=>x.Manual)||view.Rows.Length!=2||
               !receipts.All(r=>view.Rows.Count(v=>v.Episode==r.Episode&&v.SiteId==show&&v.Season==1&&
                    v.Aid==r.Aid&&v.Bvid==r.Bvid&&v.Collection==collection)==1))
                throw new InvalidDataException("合成档案未能与回执逐集唯一对应。");
            return view;
        }
        Capture("public","review",a);
        var first=db.ReadDesk(show,1);
        Test(Row(first,3) is {Archive:"公开",Membership:"顺序一致",Position:"1 → 1"}&&
            Row(first,5) is {Archive:"在审",Membership:"不适用",Position:"—"}&&
            Count(first,"档案公开",1,3)&&Count(first,"档案在审",1,5)&&Count(first,"已入集",1,3),
            "独立合成 UID 沿用回执双编号，第 3 集公开入集，第 5 集在审不排序");
        Test(Row(first,5) is {Submission:"模拟回读一致",Next:"等待状态回查，不重投",Review:true,Active:false},
            "在审提示优先于旧回读，不能显示正在处理或建议重投");
        var release=Capture("public","public",a);
        var missing=db.ReadDesk(show,1);
        Test(release.Changes.Any(c=>c.Aid==b&&c.Kind=="状态变化")&&
            Row(missing,5) is {Archive:"公开",Membership:"公开未入集",Position:"未入 → 2",Review:true}&&
            Count(missing,"档案公开",2,5)&&Count(missing,"已入集",1,3),
            "合成次轮在审转公开，不继承未采集成员，不把公开等同入集");
        Test(Row(missing,5).Next=="核对合集成员，不重传","公开未入集时优先提示核对成员");
        var reverse=Capture("public","public",b,a);
        var wrong=db.ReadDesk(show,1);
        Test(reverse.Changes.Any(c=>c.Aid==b&&c.Kind=="加入合集")&&
            Row(wrong,3).Position=="2 → 1"&&Row(wrong,5).Position=="1 → 2"&&
            db.CurrentCapture(uid)!.Collections.Single().Members.SequenceEqual([b,a]),
            "合成逆序保留观察顺序，工作台只给建议位置");
        Test(Row(wrong,3).Next=="当前第 2 位，应为第 1 位，请核实"&&
            Row(wrong,5).Next=="当前第 1 位，应为第 2 位，请核实","逆序提示逐集保留实际与建议位置");
        var corrected=Capture("public","public",a,b);
        Test(corrected.Changes.Count(c=>c.Kind=="顺序变化")==2&&
            corrected.Rows.All(r=>r.Current!=null&&r.Current==r.Proposed),
            "后续合成档案逐项回读两处顺序变化，未执行线上排序");
        var locked=Capture("locked","public",b);
        var attention=db.ReadDesk(show,1);
        Test(locked.Changes.Any(c=>c.Aid==a&&c.Kind=="移出合集")&&
            Row(attention,3) is {Archive:"锁定",Review:true,Submission:"模拟回读一致"}&&
            Count(attention,"档案公开",1,5)&&Count(attention,"已入集",1,5),
            "合成公开后锁定，保留受理历史并转待核对，不冒充删除");
        Test(Row(attention,3) is {Next:"核实原稿和具体原因，转人工复核",Active:false},
            "锁定时优先提示原稿与原因核对，回执成功不覆盖异常");
        Capture("public","public",a,b);
        using var reopened=new Store(file.FullName);
        var final=reopened.ReadDesk(show,1);
        Test(isolated&&receipts.All(r=>Row(final,r.Episode) is {Review:false,Active:false,Next:"模拟回读完成，不代表线上公开"}),
            "各轮未读全前不继承旧位置或成功提示，复核一致后撤回异常建议");
        Test(Count(final,"站点",5,5)&&Count(final,"本地库存",5,5)&&
            new[]{"本机副本","成片记录","模拟回读","档案公开","已入集"}.All(n=>Count(final,n,2,5))&&
            receipts.All(r=>Row(final,r.Episode).Membership=="顺序一致")&&
            final.Rows.All(r=>!r.CanReceive&&!r.CanMirror),
            "新连接核对同季实际数量和最高集，五集库存与两集成片、回执、合成档案分别统计");
        Test(reopened.Control()==control&&reopened.Submissions().OrderBy(s=>s.Episode).SequenceEqual(receipts)&&
            reopened.Deliveries().SequenceEqual(deliveries)&&reopened.Intakes().Count==2&&
            reopened.RenderJobs().Count==2&&reopened.Inbox().Count==2&&
            receipts.All(r=>reopened.SubmissionTrace(r).Steps.Count(s=>s.Stage=="准备提交")==1),
            "全程停机，重开原受理、成片和收件数量不变，无重复提交");
        // Use a separate test DB: the finished receipt pair above must remain stopped.
        var scopeRoot=Directory.CreateTempSubdirectory("xuji-desk-scope-").FullName;
        using var queue=new Store(Path.Combine(scopeRoot,"scope.db"));
        if(Store.InstalledVersion is string version)queue.ActivateRelease(version);
        queue.ConfigureEncoder(db.ConfiguredEncoder()??throw new InvalidDataException("未配置合成媒体工具"));
        var now=DateTimeOffset.UtcNow.AddMinutes(-1);
        var detail=new SiteDetail(show,"星港",1,"日本",3,"ok",[1,2,3],[1,2],[],[],[]);
        queue.RecordScan(new("FSDM","main",now,[1,2,3,4,5,6,7],[detail]),now);
        queue.ConfirmDiscovery("FSDM",show,1,now);
        foreach(var flag in new[]{"tracking","download"})queue.SetPermission(show,flag,true);
        queue.StartOffline(null,false);
        try{
            var tail=Path.Combine(Directory.CreateDirectory(Path.Combine(scopeRoot,"fixtures")).FullName,"waiting.mp4");
            File.WriteAllText(tail,"not decoded: inbox reservation only");
            queue.WatchInbox([queue.DiscoveryQueue(DateTimeOffset.UtcNow).Single()],
                Directory.CreateDirectory(Path.Combine(scopeRoot,"empty")).FullName,tail,false,queue.Control().Generation);
            DeskRow Current()=>Row(queue.ReadDesk(show,1),3);
            var initial=Current();
            queue.SetScopePaused("preparation","",true);
            var paused=Current();
            queue.SetScopePaused("preparation","",false);
            var resumed=Current();
            queue.SetScopePaused("show",show,true);
            var single=Current();
            Test(initial.Active&&!paused.Active&&resumed.Active&&!single.Active&&
                paused.Next=="核对暂停、模式与权限"&&single.Next==paused.Next&&queue.Inbox().Count==1,
                "全局准备暂停和单番暂停均退出处理中，恢复只沿用原收件");
            queue.SetScopePaused("show",show,false);
            var draft=queue.BeginCapture(uid,1);
            queue.SaveCapturePage(draft,new(uid,DateTimeOffset.UtcNow,1,1,1,
                [new CaptureVideo(a,receipts[0].Bvid,show,1,3,collection,"review")]));
            Test(Current() is {Active:false,Review:true,Next:"补齐档案并核对归属"}&&queue.Inbox().Count==1,
                "在途收件发现未完成档案时退出处理中，不自动取消原记录");
        }finally{queue.Stop();}
    }
}
