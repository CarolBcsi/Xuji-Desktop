using System.Text.Json;
using Xuji.Core;

public static class RouteGuardTests {
    public static async Task Run(string temp,string ffmpeg,Action<bool,string> check){
        const string show="Guard41",title="云海",provider="AniCh",work="https://fixture.invalid/detail/41",line="简中";
        const int offset=-12;
        var root=Directory.CreateDirectory(Path.Combine(temp,"route-guard-"+Guid.NewGuid().ToString("N"))).FullName;
        string Dir(string name)=>Directory.CreateDirectory(Path.Combine(root,name)).FullName;
        var path=Path.Combine(Dir("data"),"offline.db");
        var folder=Dir("inbox");
        var pack=Path.Combine(Dir("snapshot"),"分集.json");
        var tail=Path.Combine(Dir("ending"),"尾段.mp4");
        using var deadline=new CancellationTokenSource(TimeSpan.FromMinutes(1));
        var ct=deadline.Token;
        void Test(bool ok,string label)=>check(ok,"多源投递 · "+label);
        static bool Denied(Action operation){
            try{operation();return false;}
            catch(Exception e)when(e is InvalidOperationException or ArgumentException or InvalidDataException){return true;}
        }
        void Write(int[] episodes)=>File.WriteAllText(pack,JsonSerializer.Serialize(new{
            source=provider,work,title,season=1,lines=new[]{new{name=line,episodes}}
        }));
        async Task Clip(string file,string color)=>await MediaEngine.Run(ffmpeg,[
            "-nostdin","-v","error","-n","-f","lavfi","-i",$"color=c={color}:s=1920x1080:r=24",
            "-f","lavfi","-i","sine=frequency=440:sample_rate=48000","-t","1","-c:v","libx264",
            "-pix_fmt","yuv420p","-c:a","aac",file],ct);
        await Clip(tail,"blue");
        var tailHash=MediaEngine.Hash(tail);
        using var db=new Store(path);
        var observed=DateTimeOffset.UtcNow.AddMinutes(-1);
        var detail=new SiteDetail(show,title,1,"日本",2,"ok",[1,2,3,4],[1],[],[],[]);
        db.RecordScan(new("FSDM","main",observed,[1,2,3,4,5,6,7],[detail]),observed);
        db.ConfirmDiscovery("FSDM",show,1,observed);
        db.ConfigureEncoder(ffmpeg);
        db.SetPermission(show,"tracking",true);
        db.ImportSourcePage(provider,show,1,JsonSerializer.Serialize(new[]{new{title,link=work}}));
        db.BindSource(db.SourceCandidates(show,1).Single(),true);
        var hit=db.SourceCandidates(show,1).Single();
        Write([13,14,15,16]);
        var digest=Store.PackDigest(db.PreviewPack(hit,pack,line,offset));
        db.ApplyPack(hit,pack,line,offset,digest);
        var routes=db.SourceRoutes(show,1);
        SourceRoute Ep(int n)=>routes.Single(r=>r.Episode==n);
        var pair=new[]{Ep(2),Ep(3)};
        long Start(){
            if(!db.StartOffline(db.Control().Generation,false))throw new InvalidOperationException("无法启动隔离队列");
            return db.Control().Generation;
        }
        long generation=db.Control().Generation;
        long[] Watch(SourceRoute[] selected,bool bind=false)=>db.WatchSourceInbox(selected,folder,tail,bind,generation);
        void Reject(SourceRoute[] selected,string why,bool bind=false){
            var before=db.Inbox();
            Test(Denied(()=>Watch(selected,bind))&&before.SequenceEqual(db.Inbox()),why);
        }
        Reject(pair,"未启动离线接收不得登记");
        generation=Start();
        Reject(pair,"观察线路不授予下载权限");
        db.SetPermission(show,"download",true);
        Reject([Ep(2),Ep(1)],"夹带已有库存集时整批拒绝");
        Reject([Ep(2),Ep(3) with{Revision="stale"}],"同批第二条凭据过期不遗留第一条");
        Reject([Ep(2),Ep(3) with{Season=2}],"跨季不得登记");
        Reject([Ep(2),Ep(2)],"重复选集不得登记");
        Reject([Ep(2),Ep(3) with{Original=18}],"来源原集号与确认映射不同不得登记");
        Reject(pair,"未授予模拟投稿不得整批绑定",true);
        var ids=Watch(pair);
        var rows=db.Inbox().OrderBy(x=>x.Gap.Episode).ToArray();
        Test(ids.Length==2&&rows.Length==2&&ids.ToHashSet().SetEquals(rows.Select(i=>i.Id))&&
            rows.All(i=>i.Generation==generation&&i.Status=="等待"&&!i.Bind&&i.Gap.Site=="FSDM")&&
            rows.Select(i=>i.Filename).SequenceEqual(["Guard41-S01E02.mp4","Guard41-S01E03.mp4"]),
            "单季双集按本地集号登记，保留独立缺集来源和只准备权限");
        Reject(pair,"重复点击不产生第二批");
        Reject([Ep(4),Ep(3)],"新增集和已占用集混选不产生部分登记");
        Test(db.CancelInbox(rows[0].Id)&&!db.CancelInbox(rows[0].Id)&&
            db.Inbox().Single(i=>i.Id==rows[1].Id).Status=="等待","单集撤销幂等且不影响同批其他集");
        var old=generation;
        db.Stop();
        generation=Start();
        Test(!await db.PollInbox(ct,old)&&db.Inbox().Single(i=>i.Id==rows[1].Id).Status=="已失效"&&
            Denied(()=>db.WatchSourceInbox(pair,folder,tail,false,old)),"重启后旧等待和旧预览代次均失效");

        // Let the same local upload survive the first stability poll, then invalidate the mapped source.
        var schedule=db.ArmShelf(hit,pack,line,offset,0,0,0,generation,digest);
        var current=Watch([Ep(3)]).Single();
        InboxItem Item()=>db.Inbox().Single(x=>x.Id==current);
        var file=Item().ExpectedPath;
        await Clip(file,"red");
        var sourceHash=MediaEngine.Hash(file);
        Test(await db.PollInbox(ct,generation)&&Item().Status=="复检"&&db.Intakes().Count==0,
            "重新确认后首见合成样片仅进入稳定性复检");
        Write([13,14,16]);
        Test(db.PollShelf(DateTimeOffset.UtcNow.AddDays(1),generation,ct)&&
            db.ShelfSchedules().Single(x=>x.Id==schedule).State=="待复核"&&db.SourceRoutes(show,1).Length==0,
            "快照缺少所选集后计划暂停，撤回本源可用映射");
        var due=Item().Due-DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if(due>0)await Task.Delay(TimeSpan.FromMilliseconds(due+75),ct);
        using(var reopened=new Store(path))await reopened.PollInbox(ct,generation);
        Test(Item().Status is "待核实" or "已关闭" or "已失效"&&Item().IntakeId==0&&db.Intakes().Count==0,
            "换连接复检时原线路失效，即使合成文件完整也不得交接");
        Test(db.RenderJobs().Count==0&&db.Deliveries().Count==0&&db.Submissions().Count==0&&
            MediaEngine.Hash(tail)==tailHash&&MediaEngine.Hash(file)==sourceHash,
            "拒收不出片、不投稿、不改变正片与尾段");
        db.Stop();
    }
}
