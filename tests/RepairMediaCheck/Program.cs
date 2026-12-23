using Xuji.Core;
using Xuji.Desktop;
using System.Windows;
using System.Text.Json;

internal static partial class RepairCheck {
    static void Log(string s){
        if(!s.Contains("://")&&s.Length<=280)Console.WriteLine($"{DateTime.Now:HH:mm:ss} {s}");
    }
    sealed class Feedback:IProgress<string>{
        public void Report(string message)=>Log(message);
    }
    static void Require(bool ok,string message){
        if(!ok)throw new InvalidDataException(message);
    }
    static string Short(Exception e)=>e is InvalidDataException or InvalidOperationException or IOException&&!e.Message.Contains("://")?
        e.Message:e.GetType().Name;
    [STAThread]
    static int Main(string[] args){
        if(!RuntimePaths.IsInstalled||!File.Exists(RuntimePaths.Database)||Path.GetFileName(RuntimePaths.Data)!="Studio")return 2;
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        app.Startup+=async(_,_)=>{
            int status=1;
            try{status=await Task.Run(()=>Execute(args));}
            catch(Exception ex){Log("停止 · "+Short(ex));}
            finally{app.Shutdown(status);}
        };
        return app.Run();
    }
    static async Task<int> Execute(string[] args){
        using var stop=new CancellationTokenSource(TimeSpan.FromMinutes(50));
        var ct=stop.Token;
        if(args is ["--render-traffic",var capture])return await TrafficDraft(capture,ct);
        if(args is ["--optimize-traffic",var optimize])return await TrafficDraft(optimize,ct,true);
        if(args is ["--season-languages",var directory])return await SeasonLanguages(directory,ct);
        if(args is ["--correct-season-languages",var pathToAccount])return await SeasonLanguages(pathToAccount,ct,true);
        if(args is ["--post-missing" or "--follow" or "--sync-follow" or "--verify-archive",var accountPath,var name,var n]&&int.TryParse(n,out int numberToPost))
            return await Deliver(args[0],accountPath,name,numberToPost,ct);
        using var db=new Store(RuntimePaths.Database);
        var state=db.Control();
        var folders=MediaLibraryPaths.Read();
        Require(state.Intent=="stopped"&&folders.Download==@"E:\Snow Output\下载"&&folders.Output==@"E:\Snow Output\出片","路径或运行状态不符");
        void Guard(){
            ct.ThrowIfCancellationRequested();
            if(db.Control()!=state||MediaLibraryPaths.Read()!=folders)throw new InvalidOperationException("运行状态或保存目录变化");
        }
        if(args is ["--check-lines"]){
            foreach(var (show,season,episode) in new[]{("3rsJJJJk",1,12),("ersJJJJk",3,8),("ersJJJJk",3,9),("ersJJJJk",3,10),("ersJJJJk",3,11)}){
                Guard();
                var route=db.SourceOptions(show,season).Single(x=>x.Episode==episode&&x.Source=="AniCh");
                Log($"《{route.Title}》S{season} E{episode} · 上游集号 {route.Original}");
                var result=await db.AniChWatchLinesAsync(route,Guard,ct,progress:new Feedback());
                Log($"可用简中 {result.Length} 条");
            }
            return 0;
        }
        if(args is ["--normalize-first-batch"]){
            foreach(var (episode,segments,seconds) in new[]{(3,296,1484.066),(6,287,1482.314),(7,290,1486.110)}){
                Guard();
                bool updated=await db.NormalizeReceiptTiming("3rsJJJJk",1,episode,segments,seconds,new Feedback(),ct);
                Log($"第 {episode} 集 · "+(updated?"PASS 原片和接收记录已同步更新":"无需处理或未识别到可修正的边界"));
            }
            return 0;
        }
        if(args is ["--catalog"] or ["--catalog",_]){
            Guard();
            var changed=db.UsePrimaryAndAniChDownloads(db.SourceProviders());
            var grants=db.SourceProviders().Where(x=>x.Enabled&&x.DownloadAllowed).ToArray();
            Require(grants.Select(x=>x.Name).SequenceEqual(["原站 FSDM","xfdmnext","AniCh 备选"]),"三源授权未通过");
            Log($"三源配置已{(changed?"保存":"回读")} · "+string.Join(" → ",grants.Select(x=>x.Name)));
            foreach(var (show,subject,season) in new[]{("3rsJJJJk",636023,1),("ersJJJJk",530104,3)}){
                if(args.Length>1&&args[1]!=show)continue;
                Guard();
                try{
                    var owner=db.Shows().Single(x=>x.Id==show);
                    if(db.BangumiFor(show)==null&&subject==530104){
                        var verified=await JapanSeason.VerifyAsync(subject,ct);
                        Log($"Bangumi {verified.Id} · {verified.Title} · {verified.Entry.Name} · {verified.Status} · {verified.Date}");
                        var air=await TrackingCalendar.FetchAsync(subject,ct);
                        Guard();
                        Require(verified.IsJapan&&verified.Title==owner.Site&&verified.Entry.Year==2026&&
                            verified.Entry.Name.Contains("鑑定")&&verified.Id==subject&&
                            !db.BoundSubjects().Values.Contains(subject)&&
                            air.Where(a=>a.Episode>=1&&a.Episode<=12).Select(a=>(a.Episode,a.Sort)).Order()
                                .SequenceEqual(Enumerable.Range(1,12).Select(ep=>(ep,ep+24))),"第三季缺少唯一季号校验");
                        db.SaveBangumiCalendar([verified.Entry]);
                        db.BindBangumi(show,subject);
                        Log("PASS 第三季第 1–12 话对应总序 25–36，已关联现有名单");
                    }
                    Require(db.BangumiFor(show)==subject,"Bangumi 关联不符");
                    Log($"核对《{owner.Site}》 · Bangumi {subject} · S{season}");
                    var schedule=await db.RefreshRepairCatalog(show,subject,season,Guard,new Feedback(),ct);
                    var sources=db.SourceOptions(show,season);
                    Log($"排期 {schedule.Length} 条 · 可选 {sources.Length} 项");
                }catch(Exception e)when(!ct.IsCancellationRequested){Guard();Log(show+" · 暂缓 · "+Short(e));}
            }
            Guard();
            return 0;
        }
        if(args is ["--receive",var path,var showId,var episodeList]){
            using var doc=JsonDocument.Parse(File.ReadAllBytes(path));
            var uid=doc.RootElement.GetProperty("Uid").GetInt64();
            var data=doc.RootElement.GetProperty("Snapshot").Deserialize<CreatorDirectory>()!;
            var owner=db.Shows().Single(x=>x.Id==showId);
            var subject=db.BangumiFor(showId)??0;
            var season=db.LocalOrdinal(owner,db.BangumiEntries().Single(x=>x.Id==subject));
            var group=data.Seasons.Single(g=>g.Id.ToString()==owner.Season);
            Require(uid>0&&group.Complete&&group.State==0&&db.NativePosts(uid).Any(p=>p.Bvid=="BV1TmUpzJEGq"),"目录或账号变化");
            var session=new object();
            db.IndexPublished(session,uid,data);
            var plan=NativeRepairPlan.Build(db,uid,data,ct);
            db.IndexRepairPlan(session,uid,data,plan);
            foreach(var r in plan.Where(x=>x.ShowId is "3rsJJJJk" or "ersJJJJk" or "g3sJJJJk"||x.Original.Title.Contains("战车椅子")||x.Original.Title.Contains("鉴定技能")))
                Log($"{r.Original.Title} · {r.Reason} · {r.Evidence} · {(r.Ready?"原片待核":r.Blocked)}");
            int downloaded=0;
            foreach(var ep in episodeList.Split(',').Select(int.Parse).Distinct()){
                Guard();
                if(DateTimeOffset.UtcNow-data.Captured>=TimeSpan.FromMinutes(40)){Log("账号目录已过期，停止接收下一集。");break;}
                if(showId!="3rsJJJJk"&&showId!="ersJJJJk"||ep<1||ep>12)throw new InvalidDataException("未在确认的接收范围内。");
                var held=plan.Where(x=>x.ShowId==showId&&x.Episode==ep).ToArray();
                if(held.Length>0&&held is not [{Ready:true}]){Log($"第 {ep} 集待核，不下载");continue;}
                try{
                    Log($"核对《{owner.Site}》 · E{ep} · {(held.Length==1?"补档备片":"缺集备片")}");
                    var result=await db.AcquireRepairRawAsync(showId,subject,season,ep,
                        (request,token)=>Application.Current.Dispatcher.InvokeAsync(()=>WebViewPlayResolver.ResolveAsync(request,23,token)).Task.Unwrap(),
                        Guard,new Feedback(),ct);
                    Log(result);
                    if(result.Contains("已保存补档原片"))downloaded++;
                }catch(Exception e)when(!ct.IsCancellationRequested){Guard();Log($"第 {ep} 集未取得 · {Short(e)}");}
            }
            Store.ClearPublished(session);
            Guard();
            Log($"结束 · 本轮新增正片 {downloaded} 集 · 未启动自动投稿");
            return downloaded>0?0:6;
        }
        if(args is ["--stage",var directoryPath,var target,var number]&&int.TryParse(number,out int selected)){
            using var doc=JsonDocument.Parse(File.ReadAllBytes(directoryPath));
            var uid=doc.RootElement.GetProperty("Uid").GetInt64();
            var data=doc.RootElement.GetProperty("Snapshot").Deserialize<CreatorDirectory>()!;
            Require(uid>0&&db.NativePosts(uid).Any(p=>p.Bvid=="BV1TmUpzJEGq"),"账号未确认");
            var plan=NativeLibraryQueue.Build(db,data,uid,ct);
            var task=plan.Pending.SingleOrDefault(x=>x.Raw.Show==target&&x.Raw.Episode==selected);
            if(task==null)task=plan.Snapshot.Queue.Items.SingleOrDefault(i=>i.Episode==selected&&i.Fresh?.Local?.Raw.Show==target)?.Fresh?.Local;
            if(task==null){
                foreach(var line in plan.Notes.Where(x=>x.Contains("Keroro")||x.Contains("战车椅子")||x.Contains("鉴定")))Log(line);
                Log("本集无可用的待出片项");return 6;
            }
            var match=await JapanSeason.VerifyAsync(task.Subject,ct);
            var air=await TrackingCalendar.FetchAsync(task.Subject,ct);
            Require(match.IsJapan&&match.Id==task.Subject&&match.Type is 2 or 6&&
                air.Count(x=>x.Episode==selected&&DateOnly.TryParse(x.Airdate,out var day)&&day<=DateOnly.FromDateTime(DateTime.Now))==1,
                "未确认已播出的日本正片");
            Require(task.Caption=="简中","字幕证据不足，未出片");
            var encoder=db.ConfiguredEncoder()!;
            void Confirm(){
                Guard();
                Require(db.BangumiFor(target)==task.Subject&&db.ConfiguredEncoder()==encoder&&
                    NativeAutoSlot.Preview(db).Contains((target,task.Subject,task.Collection.ToString()))&&
                    !db.IsReviewBlocked(target,task.Season,selected)&&db.ReceptionRule(target,task.Season).Includes(selected)&&
                    !db.NativePosts(uid).Any(x=>x.Collection==task.Collection&&x.Episode==selected),"出片权限或排片变化");
            }
            Confirm();
            Log($"开始 {task.Title} · {task.Caption} · 合集 {task.Collection} · GPU");
            var produced=await LocalEpisodeRender.PrepareAsync(task.Raw.Path,task.Output,encoder,"",new Feedback(),ct,Confirm);
            Confirm();
            var next=NativeLibraryQueue.Build(db,data,uid,ct).Snapshot.Queue.Items.Single(i=>i.Collection==task.Collection.ToString()&&i.Episode==selected);
            Require(produced.Route==RenderRoute.Nvenc&&next.Fresh?.Local==task&&next.FreshSha256==produced.OutputHash&&next.Fresh.Verify(ct),"出片凭据不一致");
            Log($"PASS GPU 出片 · {produced.Media.Width}x{produced.Media.Height} · {produced.Media.Duration:F3} 秒 · {task.Output}");
            var ffprobe=Path.Combine(Path.GetDirectoryName(encoder)!,"ffprobe.exe");
            var raw=await new MediaEngine(encoder,ffprobe).Probe(task.Raw.Path,ct);
            var covers=await VideoCoverFrames.SampleAsync(encoder,task.Output,ct,raw.Duration);
            Require(covers.Length>0&&covers.All(x=>x.Seconds>0&&x.Seconds<raw.Duration),"候选封面范围变化");
            var temp=Path.Combine(Path.GetTempPath(),"成片封面",target,"E"+selected);
            Directory.CreateDirectory(temp);
            foreach(var (frame,i) in covers.Select((f,i)=>(f,i+1))){
                await File.WriteAllBytesAsync(Path.Combine(temp,i+".jpg"),frame.Jpeg,ct);
                Log($"封面 {i} · 正片 {frame.Seconds:F2} 秒");
            }
            Log($"PASS {covers.Length} 张封面 · 仅出片未发布");
            return 0;
        }
        return 2;
    }
}
