using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Xuji.Core;

static class WatchContentionChecks {
    static IOException Sharing(int code=32)=>new("private path",unchecked((int)0x80070000)|code);
    internal static async Task Run(string parent,Action<bool,string> check){
        var old=RuntimePaths.TestDirectory;
        try{
            var root=RuntimePaths.TestDirectory=Directory.CreateDirectory(Path.Combine(parent,"本地占用")).FullName;
            await CheckOpen(root,check);
            using var db=new Store(RuntimePaths.Database);
            db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));
            db.StartDrill();
            var original=db.Control();
            int calls=0,waits=0;
            Task<bool> Scope(Func<(string Intent,long Generation)> read,Action wait,CancellationToken ct=default)=>
                OnlineWatchLoop.CheckPreparationAsync(original.Generation,read,()=>db.Dispatch().Mode,wait,TimeSpan.Zero,ct);
            foreach(var error in new Exception[]{Sharing(),Sharing(33),new SqliteException("busy",5),new SqliteException("locked",6)}){
                calls=waits=0;
                check(await Scope(()=>++calls==1?throw error:db.Control(),()=>waits++)&&calls==2&&waits==1&&
                    !WatchNetworkRecovery.Temporary(error),"本地读取竞争只复核原准备代次，不计网络故障 "+error.GetType().Name);
            }
            foreach(var error in new Exception[]{Sharing(5),Sharing(112),new IOException("普通读错"),new IOException("外层异常",Sharing()),
                new InvalidDataException("配置损坏"),new UnauthorizedAccessException(),new SqliteException("full",13)}){
                try{
                    await Scope(()=>throw error,()=>throw new Exception("不应重试"));
                    throw new Exception("故障被吞");
                }catch(Exception ex)when(ReferenceEquals(ex,error)){
                    check(true,"非竞争故障保留原处理 "+error.GetType().Name);
                }
            }
            using(var stop=new CancellationTokenSource()){
                calls=0;
                try{
                    await OnlineWatchLoop.CheckPreparationAsync(original.Generation,()=>{calls++;throw Sharing();},
                        ()=>WorkMode.Prepare,stop.Cancel,TimeSpan.FromMinutes(1),stop.Token);
                    throw new Exception("已取消仍在等待");
                }catch(OperationCanceledException)when(stop.IsCancellationRequested){
                    check(calls==1,"竞争等待立即响应手停，不再次读取");
                }
            }
            calls=0;
            check(!await Scope(()=>++calls==1?throw Sharing():db.Control(),()=>{db.Stop();db.StartDrill();})&&calls==2,
                "等待期间停止再启动，旧查集和接收不能接管新代次");
            var current=db.Control();
            check(!await OnlineWatchLoop.CheckPreparationAsync(current.Generation,db.Control,()=>WorkMode.Render,
                ()=>throw new Exception("模式失效不能等待"),TimeSpan.Zero,default),"离开准备模式不能继续");
            db.Stop();
            await Candidate(root,db,check);
        }finally{RuntimePaths.TestDirectory=old;}
    }

    sealed class Notice(Action<string> report):IProgress<string>{
        public void Report(string message)=>report(message);
    }
    static async Task CheckOpen(string root,Action<bool,string> check){
        var path=Path.Combine(root,"watch-opening.db");
        long expected;
        using(var prep=new Store(path,false)){
            prep.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));
            prep.StartDrill();
            expected=prep.Control().Generation;
        }
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(5));
        int waits=0;
        var note=new Notice(message=>{
            if(!message.Contains("占用"))throw new Exception("未进入原代次等待");
            waits++;
            try{
                using var second=File.Open(path+".public-watch.lock",FileMode.Open,FileAccess.ReadWrite,FileShare.None);
                throw new Exception("等待期间丢失查集互斥锁");
            }catch(IOException error)when(LocalReadContention.IsTemporary(error)){stop.Cancel();}
        });
        using(var locked=File.Open(path,FileMode.Open,FileAccess.ReadWrite,FileShare.None)){
            try{
                await OnlineWatchLoop.RunIntegratedAsync(path,note,stop.Token,expected);
                throw new Exception("查集打开失败时丢失原授权");
            }catch(OperationCanceledException)when(stop.IsCancellationRequested){
                check(waits==1,"原代次打开资料库受阻时保留查集互斥锁，手停立即释放");
            }
        }
        using(var prep=new Store(path,false)){prep.Stop();prep.StartDrill();}
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await OnlineWatchLoop.RunIntegratedAsync(path,note,timeout.Token,expected);
        check(waits==1,"解锁后旧代次退出，不自动启动新查集或触发站点读取");
    }

    // One exact source. The player injects an error after the cooldown has
    // been reserved. No media, external transport, encoder or desktop is used.
    static async Task Candidate(string root,Store db,Action<bool,string> check){
        var config=Path.Combine(RuntimePaths.Data,"media-folders.json");
        var folders=new MediaFolders(Directory.CreateDirectory(Path.Combine(root,"下载")).FullName,
            Directory.CreateDirectory(Path.Combine(root,"出片")).FullName);
        File.WriteAllText(config,JsonSerializer.Serialize(folders));
        var entry=new BangumiEntry(345100,"星港假期","星港假期",1,2026);
        db.SaveBangumiCalendar([entry]);
        var show=db.TrackBangumi(entry);
        db.SetPermission(show,"download",true);
        db.SetSourceDownload("FSDM",true);
        var encoder=Path.Combine(root,"ffmpeg.exe");
        File.WriteAllBytes(encoder,[]);
        File.WriteAllBytes(Path.Combine(root,"ffprobe.exe"),[]);
        db.ConfigureEncoder(encoder);
        var search=JsonSerializer.Serialize(new[]{new{title=entry.Name,link="https://www.fsdm03.com/voddetail/Order345100.html"}});
        db.ImportSourcePage("FSDM",show,1,search);
        db.BindSource(db.SourceCandidates(show,1).Single(x=>x.Source=="FSDM"&&x.Verdict=="精确"),true);
        db.StartDrill();
        var before=db.Control();
        var hit=db.SourceCandidates(show,1).Single(x=>x.Source=="FSDM"&&x.Verdict=="精确"&&x.Bound);
        var html=$"""<html><body><h1>{entry.Name}</h1><a href="/vodplay/Order345100-1-12.html">第12话</a></body></html>""";
        await db.RefreshOnlineEpisodesCoreAsync(hit,true,new Detail(html),default,before.Generation);
        var route=db.SourceOptions(show,1).Single();
        db.SaveProof(db.Shows().Single(x=>x.Id==show),1,entry.Id,[new(12,12,"2025-01-01")],
            [new SourceCheck(route.Provider,"匹配","完成",1){Numbers=[12],Selected=[12],ExactTitle=route.Title,Line=route.Line}]);
        var inFlight=new SqliteException("写入结果不明",5);
        int probes=0;
        Task<PlayMedia> Resolve(PlayPageRequest request,CancellationToken ct){probes++;throw inFlight;}
        Task<string> Tick(long generation,CancellationToken ct=default)=>db.WatchDownloadCore("",Resolve,ct,
            ()=>throw new Exception("意外媒体访问"),(_,_)=>Task.FromResult(html),expectedGeneration:generation);
        using(var busy=File.Open(config,FileMode.Open,FileAccess.ReadWrite,FileShare.None)){
            var notice=await Tick(before.Generation);
            check(notice.Contains("占用")&&!notice.Contains(root)&&probes==0&&!db.WatchReceivedThisPass&&
                db.Control()==before&&db.Intakes().Count==0,"媒体目录配置被独占，延后接收，未领取、未泄露路径、未改代次");
            using var stop=new CancellationTokenSource();
            stop.Cancel();
            try{await Tick(before.Generation,stop.Token);throw new Exception("主动停止未生效");}
            catch(OperationCanceledException){check(probes==0,"目录仍被占用时手停优先");}
        }
        File.WriteAllText(config,"{");
        try{await Tick(before.Generation);throw new Exception("无效配置被重试");}
        catch(InvalidDataException){check(probes==0,"损坏的目录设置仍需处理");}
        File.WriteAllText(config,JsonSerializer.Serialize(folders));
        using(var lease=File.Open(RuntimePaths.Database+".auto-feed.lock",FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None)){
            check((await Tick(before.Generation)).Contains("锁")&&probes==0,"原接收互斥锁仍有效");
        }
        await Tick(before.Generation-1);
        check(probes==0,"不接受上一代的下载请求");
        try{await Tick(before.Generation);throw new Exception("首次取片未进入预期模拟故障");}
        catch(SqliteException e)when(ReferenceEquals(e,inFlight)){
            check(probes==1&&!db.WatchReceivedThisPass,"解锁后原代次正常领取，进入取片的数据库错误不作读竞争重试");
        }
        await Tick(before.Generation);
        check(probes==1&&db.Control()==before&&db.Intakes().Count==0,"取片故障后冷却有效，不重试不明写入");
    }

    sealed class Detail(string body):HttpMessageHandler {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)=>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){
                RequestMessage=request,Content=new StringContent(body,Encoding.UTF8,"text/html")
            });
    }
}
