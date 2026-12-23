using System.Diagnostics;
using Xuji.Core;

// Test only. Take two different synthetic clips produced in this very run.
// They represent the same ordinal for two different season records in a fresh store.
public static class WeekDelivery40 {
    public static async Task Run(string temp,string fixture,string worker,string ffmpeg,string synthetic,Action<bool,string> check){
        void Test(bool ok,string label)=>check(ok,"整周交接 · "+label);
        const string a="WeekA40",b="WeekB40";
        var root=Directory.CreateDirectory(Path.Combine(temp,"two-"+Guid.NewGuid().ToString("N"))).FullName;
        using var sandbox=new WeekSandbox(root,fixture);
        var db=sandbox.Db;
        var path=sandbox.Database;
        var drop=Directory.CreateDirectory(Path.Combine(root,"drop")).FullName;
        var files=new Dictionary<string,string>{{a,"原站 第3集.mp4"},{b,"备源 第5集.mp4"}};
        var tail=Path.Combine(Directory.CreateDirectory(Path.Combine(root,"endings")).FullName,"tail.mp4");
        File.Copy(ShelfFiles.Sample(synthetic,"共同尾段.mp4"),tail);
        var hashes=files.ToDictionary(x=>x.Key,x=>MediaEngine.Hash(ShelfFiles.Sample(synthetic,x.Value)));
        db.ConfigureEncoder(ffmpeg);
        var now=DateTimeOffset.UtcNow.AddMinutes(-2);
        db.RecordScan(new("FSDM","main",now,[1,2,3,4,5,6,7],[
            new(a,"星港",1,"日本",3,"ok",[1,2,3,4,5],[1,2,4,5],[],[],[]),
            new(b,"云帆",1,"日本",7,"ok",[1,2,3,4],[1,2,4],[],[],[])]),now);
        foreach(var id in files.Keys){
            db.ConfirmDiscovery("FSDM",id,1,now);
            db.SetPermission(id,"download",true);
        }
        db.SetPermission(a,"upload",true);
        Test(db.ApplyWeek(sandbox.Preview())==6&&db.StartOffline(db.Control().Generation,false),
            "整周两番同一集号各缺一集，仅第一部有额外模拟投递授权");
        var reports=files.Keys.ToDictionary(id=>id,id=>db.ReadDesk(id,1));
        var routes=reports.ToDictionary(x=>x.Key,x=>db.DeskSelection(x.Value,[3],false).Single());
        Test(routes[a].Source=="FSDM"&&routes[b].Provider=="xfdmnext"&&reports.Values.All(r=>
            r.Filter("可投递").Single().Episode==3&&r.Filter("可镜像").Length==0),
            "独立可信缺口均为第三集，按番季选择原站及简中源，不将观察视为附件");
        var generation=db.Control().Generation;
        bool refused=false;
        try{db.WatchSourceInbox([routes[a],routes[b]],drop,tail,false,generation);}
        catch(InvalidOperationException){refused=true;}
        Test(refused&&db.Inbox().Count==0,"跨番混投不共用二次授权");
#if LAYOUT401
        var invalid=Path.Combine(root,"tail.mp4");
        File.Copy(tail,invalid);
        bool Conflict(string folder,string ending,string why){
            try{db.WatchSourceInbox([routes[a]],folder,ending,false,generation);}
            catch(InvalidOperationException ex){return ex.Message.Contains(why)&&db.Inbox().Count==0;}
            return false;
        }
        Test(Conflict(root,tail,"收件目录与受管输出"),"拒绝覆盖受管输出的收件目录，未登记");
        Test(Conflict(drop,invalid,"尾段所在目录"),"拒绝库上层尾段，不再无限等待");
        var queue=Path.GetDirectoryName(path)!;
        Test(Store.InboxLayoutIssue(path,Path.Combine(queue,"OFFLINE-INTAKE","in"),tail)!=null&&
            Store.InboxLayoutIssue(path,Path.Combine(queue,"offline-intake-next"),tail)==null,
            "路径比较忽略大小写且按目录分隔，不误伤同前缀兄弟目录");
        var oldId=db.WatchSourceInbox([routes[a]],drop,tail,false,generation).Single();
        using(var setup=new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder{DataSource=path,Pooling=false}.ToString())){
            setup.Open();
            using var cmd=setup.CreateCommand();
            cmd.CommandText="UPDATE local_inbox SET tail=$file WHERE id=$id";
            cmd.Parameters.AddWithValue("$file",invalid);
            cmd.Parameters.AddWithValue("$id",oldId);
            if(cmd.ExecuteNonQuery()!=1)throw new InvalidOperationException("构造旧版路径失败");
        }
        Test(await db.PollInbox(default,generation)&&db.Inbox().Single() is {Status:"待核实",Due:0} item&&
             item.Note.Contains("尾段所在目录")&&!await db.PollInbox(default,generation)&&db.Intakes().Count==0,
             "旧登记冲突一次转待核实，不重复轮询或接收");
#endif
        foreach(var id in files.Keys)db.WatchSourceInbox([routes[id]],drop,tail,id==a,generation);
        var watchers=db.Inbox().Where(x=>x.Status=="等待").ToDictionary(x=>x.Gap.Id);
        Test(watchers[a].ExpectedPath!=watchers[b].ExpectedPath&&watchers[a].Bind&&!watchers[b].Bind,
            "共用投递目录按番分离文件名，第二部仅允许出片");
        foreach(var (id,name) in files)File.Copy(ShelfFiles.Sample(synthetic,name),watchers[id].ExpectedPath);
        var start=new ProcessStartInfo(Path.GetFullPath(worker)){UseShellExecute=false,CreateNoWindow=true};
        start.ArgumentList.Add("--db");start.ArgumentList.Add(path);
        using var child=Process.Start(start)??throw new InvalidOperationException("无法启动独立后台");
        try{
            await RuntimePaths.Send(path,"status");
            var clock=Stopwatch.StartNew();
            while(db.RenderJobs().Count(j=>j.State=="completed")<2||!db.Deliveries().Any(d=>d.State=="回读一致")){
                if(child.HasExited||clock.Elapsed.TotalSeconds>110)throw new TimeoutException("双番交接未完成");
                await Task.Delay(350);
            }
            await RuntimePaths.Send(path,"shutdown");
            Test(child.WaitForExit(8000)&&child.ExitCode==0&&db.Control().Intent=="stopped","单个后台完成两部真实拼接，正常停止");
        }finally{
            if(!child.HasExited){
                try{await RuntimePaths.Send(path,"shutdown");}catch(IOException){}catch(OperationCanceledException){}
                if(!child.WaitForExit(6000))child.Kill();
            }
        }
        using var read=new Store(path);
        var copies=read.Intakes().ToDictionary(x=>x.Show);
        foreach(var id in files.Keys){
            var row=read.ReadDesk(id,1).Filter("成片记录").Single();
            using var clip=await read.VerifyDeskClip(id,1,3,row.IntakeId,true);
            Test(row.Episode==3&&row.Origin==routes[id].Provider&&row.IntakeId==copies[id].Id&&
                hashes[id]==copies[id].Digest&&hashes[id]==MediaEngine.Hash(watchers[id].ExpectedPath)&&
                row.Submission==(id==a?"模拟回读一致":"—")&&clip.Bytes>0,
                $"{id} S1E3 接收指纹、来源、授权与成片逐件对应，投递副本未改动");
        }
        Test(read.RenderJobs().Count==2&&read.Deliveries().Single().Show==a&&
            read.Submissions().Single() is {Show:a,Episode:3,State:"accepted"}&&read.Jobs().Count==0,
            "重开后两份成片仅一笔指定番模拟受理，无跨番误投或标签任务");
    }
}
