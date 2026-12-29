using System.Text.Json;
using Microsoft.Data.Sqlite;
using Xuji.Core;

var root=Directory.CreateTempSubdirectory("xuji-gap-order-");
RuntimePaths.TestDirectory=root.FullName;
AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY",root.CreateSubdirectory("app").FullName+Path.DirectorySeparatorChar);
root.CreateSubdirectory("番剧_拼接");
var folder=root.CreateSubdirectory("下载");
var path=RuntimePaths.Database;
using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(90));
var token=timeout.Token;
void Check(bool ok,string note){
    if(!ok)throw new Exception(note);
    Console.WriteLine("PASS "+note);
}
void Sql(string command,params object[] args)=>SqlAt(path,command,args);
void SqlAt(string database,string command,params object[] args){
    using var cx=new SqliteConnection("Data Source="+database);
    cx.Open();
    using var q=cx.CreateCommand();
    q.CommandText=command;
    for(int i=0;i<args.Length;i++)q.Parameters.AddWithValue("$"+i,args[i]);
    q.ExecuteNonQuery();
}
var body=new Dictionary<string,string>();
string extra="";
async Task Tick(string? expected,string label,int episode=12){
    using var db=new Store(path);
    var observed=new List<string>();
    Task<PlayMedia> Resolve(PlayPageRequest request,CancellationToken ct){
        Check(request.Episode==episode&&request.Season==1,
            $"{label} · 应探测当季第 {episode} 集，实际第 {request.Episode} 集");
        observed.Add(request.Show);
        throw new TimeoutException("模拟线路超时");
    }
    var result=await db.WatchDownloadCore("",Resolve,token,()=>throw new Exception("意外媒体请求"),
        (url,ct)=>Task.FromResult(url.Host=="www.fsdm03.com"?body[url.AbsolutePath]:extra));
    Check((expected==null?observed.Count==0:observed.Distinct().SequenceEqual([expected]))&&
        !db.WatchReceivedThisPass&&db.Intakes().Count==0,label+" · "+result);
}
try{
    var titles=new[]{"星港漫游","银河游记","晨光航线","星海学生会"};
    var entries=titles.Select((name,i)=>new BangumiEntry(554779+i,name,name,1,2026)).ToArray();
    var now=DateTimeOffset.UtcNow;
    var files=Enumerable.Range(1,11).ToArray();
    ShowRow first,last,gapOwner;
    int gapSubject;
    TrackProof proof;
    using(var db=new Store(path)){
        var encoder=Path.Combine(root.FullName,"ffmpeg.exe");
        File.WriteAllBytes(encoder,[]);
        File.WriteAllBytes(Path.Combine(root.FullName,"ffprobe.exe"),[]);
        db.ConfigureEncoder(encoder);
        db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));
        db.SetSourceDownload("FSDM",true);
        var rice=db.SourceProviders().Single(p=>p.Name=="xfdmnext").Id;
        db.SetSourceDownload(rice,true);
        db.SaveBangumiCalendar(entries);
        foreach(var entry in entries){
            var key=db.TrackBangumi(entry);
            db.SetPermission(key,"download",true);
            db.SetPermission(key,"upload",true);
            string tag="Order"+entry.Id;
            string link="https://www.fsdm03.com/voddetail/"+tag+".html";
            db.ImportSourcePage("FSDM",key,1,JsonSerializer.Serialize(new[]{new{title=entry.Name,link}}));
            db.BindSource(db.SourceCandidates(key,1).Single(h=>h.Source=="FSDM"),true);
            body[new Uri(link).AbsolutePath]=$"<html><h1>{entry.Name}</h1><a href='/vodplay/{tag}-1-12.html'>第12话</a></html>";
        }
        first=db.Shows().First();
        last=db.Shows().Last();
        var second=db.Shows()[1];
        db.UpsertLibraryShow(second.Id,second.Site,second.Site,[],"72");
        gapOwner=db.Shows().Single(s=>s.Id==second.Id);
        gapSubject=db.BangumiFor(gapOwner.Id)!.Value;
        db.ImportSourcePage(rice,gapOwner.Id,1,JsonSerializer.Serialize(new[]{new{title=gapOwner.Site,id=36}}));
        db.BindSource(db.SourceCandidates(gapOwner.Id,1).Single(h=>h.Source==rice),true);
        db.ImportSourcePage(rice,last.Id,1,JsonSerializer.Serialize(new[]{new{title=last.Site,id=35}}));
        db.BindSource(db.SourceCandidates(last.Id,1).Single(h=>h.Source==rice),true);
        extra=JsonSerializer.Serialize(new{id=35,title=last.Site,sources=new[]{new{name="简中",episodes=new[]{new{title="第12话",id=62}}}}});
        foreach(int ep in files){
            using var file=File.Create(Path.Combine(folder.FullName,$"《{last.Site}》第{ep}话.mp4"));
            file.SetLength(1048576);
        }
        Check(TrackedLocalFiles.Locate()==folder.FullName&&
            TrackedLocalFiles.Scan(folder.FullName,db.Shows())[last.Id].SequenceEqual(files),"隔离素材目录 1–11，不伪造接收回执");
        db.StartDrill();
        foreach(var owner in db.Shows().Where(s=>s.Id!=gapOwner.Id)){
            foreach(var hit in db.SourceCandidates(owner.Id,1).Where(x=>x.Bound)){
                var data=hit.Source==rice?new Detail(extra,"application/json"):new Detail(body[new Uri(hit.Link).AbsolutePath]);
                await db.RefreshOnlineEpisodesCoreAsync(hit,true,data,token,db.Control().Generation);
            }
            var checks=db.SourceOptions(owner.Id,1).Select(r=>new SourceCheck(r.Provider,"匹配","已读",1){
                Numbers=[12],Selected=[12],ExactTitle=r.Title,Line=r.Line}).ToArray();
            db.SaveProof(owner,1,db.BangumiFor(owner.Id)!.Value,[new(12,12,"2025-01-01")],checks);
        }
        proof=new(now,last.Site,1,db.BangumiFor(last.Id)!.Value,[],db.SourceOptions(last.Id,1)
            .Select(r=>new SourceCheck(r.Provider,"匹配","已读",1){Selected=[12],ExactTitle=r.Title,Line=r.Line}).ToArray());
        int Gap(TrackProof p,int? total=12)=>Store.MappedLibraryGap(last,p.Subject,1,files,p,total,now,_=>true);
        Check(Gap(proof)==12&&Gap(proof with{Sites=[proof.Sites[0],proof.Sites[0]]})==0&&Gap(proof,11)==0,
            "多站属实才提前，同站多线或超上限不提前");
        Check(Gap(proof with{Air=[new(12,12,"2099-01-01")]})==0&&Gap(proof with{Season=3})==0&&
            Store.MappedLibraryGap(last with{Upload=false},proof.Subject,1,files,proof,12,now,_=>true)==0,
            "不提前未播、错季或未开启投稿项");
        Check(db.WatchCounts()[last.Id].Received==0,"磁盘旧文件不作为已接收回执");
    }
    await Tick(last.Id,"后排多站缺集可提前");
    await Tick(first.Id,"进程重开后普通首部保留原顺序");
    Sql("DELETE FROM watch_retry WHERE show=$0; UPDATE tracking_proof SET payload=$1 WHERE show_id=$0",
        last.Id,JsonSerializer.Serialize(proof with{At=now.AddHours(-10)}));
    using(var db=new Store(path)){
        foreach(var owner in db.Shows().Where(x=>x.Id!=last.Id))db.SetPermission(owner.Id,"download",false);
        db.WatchStatuses();
    }
    await Tick(null,"过期凭据只能安排查集，不能访问媒体");
    // The scan hint was persisted by the preceding tick. Read it at the
    // current clock, not the earlier instant used to manufacture old proof.
    now=DateTimeOffset.UtcNow;
    var waiting=new OnlineWatchStatus(last.Id,proof.Subject,1,now.AddHours(1),"等待",0);
    var eligible=waiting with{Due=now.AddMinutes(-1)};
    using(var db=new Store(path)){
        Check(db.DueGapScan([waiting],now)==null&&db.DueGapScan([eligible],now)==eligible,
            "不抢未到期任务，原查集时间到后才能提早处理");
        db.ReserveGapScan(eligible,now,true);
        Check(db.WatchStatuses().Single().Due>now.AddMinutes(9),"发请求前持久保留查集冷却");
    }
    using(var db=new Store(path)){
        Sql("INSERT OR REPLACE INTO watch_gap_scan VALUES($0,$1,1,$2)",last.Id,proof.Subject,now.UtcTicks);
        Check(db.DueGapScan([eligible],now)==null,"重开后保留普通番轮次，不连续加速");
    }
    // Only E3 is adjacent to the fake local files. E7 is newer, available
    // from both providers, but is not the episode that earned the fast turn.
    foreach(int ep in new[]{1,2,4}){
        using var file=File.Create(Path.Combine(folder.FullName,$"《{gapOwner.Site}》第{ep}话.mp4"));
        file.SetLength(1048576);
    }
    using(var db=new Store(path)){
        db.SetPermission(last.Id,"download",false);
        db.SetPermission(first.Id,"download",true);
        db.SetPermission(gapOwner.Id,"download",true);
        db.SetPermission(gapOwner.Id,"upload",true);
        string tag="Order"+gapSubject;
        extra=JsonSerializer.Serialize(new{id=36,title=gapOwner.Site,sources=new[]{new{name="简中",
            episodes=new[]{new{title="第3话",id=53},new{title="第7话",id=57}}}}});
        foreach(var hit in db.SourceCandidates(gapOwner.Id,1).Where(x=>x.Bound)){
            var page=hit.Source=="FSDM"?new Detail(body[new Uri(hit.Link).AbsolutePath]=
                $"<html><h1>{gapOwner.Site}</h1><a href='/vodplay/{tag}-1-3.html'>第3话</a><a href='/vodplay/{tag}-1-7.html'>第7话</a></html>"):
                new Detail(extra,"application/json");
            await db.RefreshOnlineEpisodesCoreAsync(hit,true,page,token,db.Control().Generation);
        }
        var routes=db.SourceOptions(gapOwner.Id,1).Where(r=>r.Episode is 3 or 7).ToArray();
        Check(routes.Length==4&&routes.GroupBy(r=>r.Source).Count()==2,"同番第 3、7 集均有两站可用");
        var checks=routes.Where(r=>r.Episode==3).Select(r=>new SourceCheck(r.Provider,"匹配","已读",2){
            Numbers=[3,7],Selected=[3,7],ExactTitle=r.Title,Line=r.Line}).ToArray();
        db.SaveProof(gapOwner,1,gapSubject,[new(3,3,"2025-01-01"),new(7,7,"2025-01-02")],checks);
    }
    void ResetTurns()=>Sql("DELETE FROM watch_retry; DELETE FROM watch_download_cursor; DELETE FROM watch_download_turn; DELETE FROM watch_gap_turn");
    WatchDownloadPriority Request(int ep,string? expected=null){
        using var db=new Store(path);
        return db.SetWatchPriority(gapOwner.Id,gapSubject,1,ep,expected);
    }
    void ExpectPriority(WatchDownloadPriority? expected,string label){
        using var db=new Store(path);
        Check(db.GetWatchPriority()==expected,label);
    }
    bool Stale(Action request){
        try{request();return false;}
        catch(InvalidOperationException){return true;}
    }
    await WatchUploadChecks.Run(path,gapOwner,first,ResetTurns,Sql,Tick,Check);
    ResetTurns();
    using(var db=new Store(path)){
        db.SetPermission(gapOwner.Id,"upload",false);
        var state=db.CheckWatchPriority(gapOwner.Id,gapSubject,1,3);
        Check(state is {CanRequest:true,Selected:false,Pending:null},"只开追踪和下载也能优先一集 · "+state.Reason);
        Check(!db.CheckWatchPriority(gapOwner.Id,gapSubject,2,3).CanRequest&&
            !db.CheckWatchPriority(gapOwner.Id,gapSubject+1,1,3).CanRequest&&
            !db.CheckWatchPriority(gapOwner.Id,gapSubject,1,4).CanRequest&&
            !db.CheckWatchPriority(gapOwner.Id,gapSubject,1,99).CanRequest&&
            Stale(()=>db.SetWatchPriority(gapOwner.Id,gapSubject+1,1,3)),"错季、错条目、本地已有、无同集来源均不能抢位");
        using var cx=new SqliteConnection("Data Source="+path);
        cx.Open();
        using var read=cx.CreateCommand();
        read.CommandText="SELECT COUNT(*) FROM sqlite_master WHERE name LIKE 'watch_priority%' OR name='watch_download_priority'";
        Check((long)read.ExecuteScalar()! ==0,"仅查看或无效点击不会创建优先表和触发器");
    }
    var earlier=Request(3);
    Check(Request(3)==earlier,"同一请求重复点击幂等，重开仍保留原令牌");
    Check(Stale(()=>Request(7)),"另有请求时不能无确认覆盖");
    var latest=Request(7,earlier.Token);
    using(var db=new Store(path)){
        Check(!db.CancelWatchPriority(earlier)&&!db.CancelWatchPriority(latest with{Episode=3})&&
            Stale(()=>Request(3,earlier.Token))&&db.GetWatchPriority()==latest,"旧窗口取消、错集取消和过期替换均不能误清新请求");
        Check(db.CheckWatchPriority(gapOwner.Id,gapSubject,1,7).Selected&&
            db.CancelWatchPriority(latest)&&!db.CancelWatchPriority(latest),"选中集可主动取消，仅一次有效");
    }
    // A single optional scheduling hint must not take down the normal
    // download worker, even if that hint was corrupted while it was offline.
    var broken=Request(3);
    Sql("UPDATE watch_download_priority SET requested=-1");
    ExpectPriority(null,"异常的优先时间不能让普通下载轮中断");
    await Tick(first.Id,"损坏的单集优先记录不占用正常轮转");
    ResetTurns();
    var rewritten=Request(7);
    Sql("UPDATE watch_download_priority SET token=''");
    using(var db=new Store(path))
        Check(db.GetWatchPriority()==null&&!db.CancelWatchPriority(broken)&&!db.CancelWatchPriority(rewritten),
            "损坏的令牌不能授予优先或取消权，旧请求也不能误领");
    var queued=Request(3);
    var snapshot=OfflineBackup.Create(path,Path.Combine(root.FullName,"备份"));
    var copy=Path.Combine(snapshot.Directory,"offline.db");
    using(var backup=new Store(copy))Check(backup.GetWatchPriority()==queued,"真实离线备份保留优先请求及精确撤销规则");
    SqlAt(copy,"DROP TRIGGER watch_priority_permission; CREATE TRIGGER watch_priority_permission AFTER UPDATE ON shows BEGIN SELECT 1; END");
    bool tamperRefused=false;
    try{OfflineBackup.Create(copy,Path.Combine(root.FullName,"篡改检查"));}
    catch(InvalidDataException ex){tamperRefused=ex.Message.Contains("触发器");}
    Check(tamperRefused,"同名触发器被改写后仍拒绝备份");
    await Tick(gapOwner.Id,"精确优先第 3 集，纯下载不强制开启投稿，也不让同番第 7 集抢位",3);
    ExpectPriority(null,"仅在实际领取后消费一次性优先");
    var nextPriority=Request(7);
    await Tick(first.Id,"连续设置优先不能跳过普通轮");
    ExpectPriority(nextPriority,"等待普通轮期间保留新请求");
    await Tick(gapOwner.Id,"普通轮后下一次可用加速轮才处理第 7 集",7);
    ExpectPriority(null,"二次请求领取后也清除");
    ResetTurns();
    var cooling=Request(3);
    var retryAt=DateTimeOffset.UtcNow.AddMinutes(8);
    Sql("INSERT INTO watch_retry VALUES($0,1,3,$1)",gapOwner.Id,retryAt.UtcTicks);
    using(var db=new Store(path))
        Check(db.CheckWatchPriority(gapOwner.Id,gapSubject,1,3).RefreshAfter==retryAt,
            "优先检查提示按本集重试到期时间重新核对");
    await Tick(first.Id,"优先请求尊重本集冷却，不提升该番的其余集");
    ExpectPriority(cooling,"优先请求暂时冷却时保留");
    Sql("UPDATE watch_retry SET due=$0 WHERE show=$1",DateTimeOffset.UtcNow.AddMinutes(-1).UtcTicks,gapOwner.Id);
    using(var db=new Store(path))
        Check(db.CheckWatchPriority(gapOwner.Id,gapSubject,1,3) is {RefreshAfter:null,Selected:true},
            "冷却到期后不沿用旧倒计时，正常重试仍保留该集的优先令牌");
    await Tick(gapOwner.Id,"优先集冷却结束先保留正常新集轮次",7);
    await Tick(gapOwner.Id,"优先集冷却结束仍走已有到期重试轮",3);
    ExpectPriority(null,"正常重试实际领取同集时也消费令牌");
    ResetTurns();
    var declined=Request(3);
    using(var db=new Store(path)){
        db.SetPermission(gapOwner.Id,"download",false);
        db.SetPermission(gapOwner.Id,"download",true);
        Check(db.GetWatchPriority()==null&&!db.CancelWatchPriority(declined),"关闭下载后立即再开不复活旧请求");
        Request(3);
        db.SetPermission(gapOwner.Id,"tracking",false);
        db.SetPermission(gapOwner.Id,"tracking",true);
        db.SetPermission(gapOwner.Id,"download",true);
        Check(db.GetWatchPriority()==null,"取消追踪后立即重开不复活旧请求");
        Request(3);
        Sql("INSERT INTO review_blocks VALUES($0,'本集',1,7,'核对','');DELETE FROM review_blocks WHERE show_id=$0",gapOwner.Id);
        Check(db.GetWatchPriority()?.Episode==3,"其他集的审核不影响本集优先");
        Sql("INSERT INTO review_blocks VALUES($0,'本集',1,3,'核对','');DELETE FROM review_blocks WHERE show_id=$0",gapOwner.Id);
        Check(db.GetWatchPriority()==null,"单集被拦截并恢复后不会复活旧请求");
        Request(3);
        Sql("UPDATE bangumi_binding SET subject=$0 WHERE show_id=$1;UPDATE bangumi_binding SET subject=$2 WHERE show_id=$1",
            999999,gapOwner.Id,gapSubject);
        Check(db.GetWatchPriority()==null,"更换并恢复条目后不会复活旧请求");
        Request(3);
        Sql("INSERT INTO source_pin VALUES($0,2,'FSDM');DELETE FROM source_pin WHERE show=$0 AND season=2",gapOwner.Id);
        Check(db.GetWatchPriority()==null,"暂时出现另一个已绑定季后原请求失效");
        Check(!db.Shows().Single(x=>x.Id==gapOwner.Id).Upload,"优先操作不改变投稿开关");
        db.SetPermission(gapOwner.Id,"upload",true);
    }
    ResetTurns();
    var afterRetry=Request(7);
    Sql("INSERT INTO watch_retry VALUES($0,1,12,$1); INSERT INTO watch_download_turn VALUES(1,1)",
        first.Id,DateTimeOffset.UtcNow.AddMinutes(-5).UtcTicks);
    await Tick(first.Id,"最老到期重试的轮次不被手动请求夺走");
    ExpectPriority(afterRetry,"只枚举未领取不能提前消费令牌");
    await Tick(gapOwner.Id,"到期重试后优先请求排在同轮自动缺口前",7);
    ExpectPriority(null,"实际接手后清除请求");
    ResetTurns();
    await Tick(gapOwner.Id,"加速轮只提前真正的中间缺集，不被同番更高集号抢走",3);
    Sql("DELETE FROM watch_retry WHERE show=$0 AND season=1 AND episode=3",gapOwner.Id);
    await Tick(first.Id,"即便缺口可再次提前，重开后仍轮到普通首部");
    await Tick(gapOwner.Id,"普通轮完成后，本就排在首位的番也能精确补缺",3);
    ResetTurns();
    Sql("INSERT INTO watch_gap_turn VALUES(0,1); INSERT INTO watch_download_cursor VALUES(0,$0)",first.Id);
    await Tick(gapOwner.Id,"普通轮仍按最新集号优先",7);
    ResetTurns();
    Sql("INSERT INTO watch_retry VALUES($0,1,3,$1)",gapOwner.Id,DateTimeOffset.UtcNow.AddMinutes(10).UtcTicks);
    await Tick(first.Id,"冷却中的缺口不提前，也不让同番第 7 集抢位");
    ResetTurns();
    Sql("INSERT INTO watch_retry VALUES($0,1,12,$1); INSERT INTO watch_download_turn VALUES(1,1)",
        first.Id,DateTimeOffset.UtcNow.AddMinutes(-5).UtcTicks);
    await Tick(first.Id,"到期重试轮不被新缺口抢走");
    var session=new object();
    void Repair(int ep,string blocked){
        using var db=new Store(path);
        var old=new DirectoryVideo(39,"BVlocked",$"《{gapOwner.Site}》第{ep}集",-4,"标题不符");
        var directory=new CreatorDirectory(DateTimeOffset.UtcNow,[old],[],1);
        db.IndexPublished(session,17,directory);
        db.IndexRepairPlan(session,17,directory,[new(17,gapOwner.Id,gapSubject,1,72,ep,old,72,"测试回执","标题不符",blocked)]);
        Check(db.ReadRepair(gapOwner.Id,1,ep)?.Ready==(blocked==""),"隔离补档资格符合预期");
    }
    try{
        ResetTurns();
        var afterRepair=Request(3);
        Repair(7,"");
        await Tick(gapOwner.Id,"明确补档仍排在手动优先之前",7);
        ExpectPriority(afterRepair,"补档领取不清除另一集的手动请求");
        await Tick(gapOwner.Id,"补档之后再处理手动优先集",3);
        ExpectPriority(null,"手动优先未改变补档权限或普通游标");
        ResetTurns();Repair(7,"");
        await Tick(gapOwner.Id,"明确补档仍排在普通缺口之前",7);
        ResetTurns();Repair(3,"");
        Sql("INSERT INTO watch_retry VALUES($0,1,3,$1)",gapOwner.Id,DateTimeOffset.UtcNow.AddMinutes(10).UtcTicks);
        await Tick(first.Id,"补档集冷却时不能将同番非补档集提升到普通首部前面");
        await Tick(gapOwner.Id,"补档集冷却不阻断本番其他集的正常轮次",7);
        ResetTurns();Repair(3,"");
        Sql("INSERT INTO watch_retry VALUES($0,1,3,$1)",gapOwner.Id,DateTimeOffset.UtcNow.AddMinutes(-5).UtcTicks);
        await Tick(first.Id,"已有到期补档时，普通新集轮仍由首部领取");
        await Tick(gapOwner.Id,"到期重试轮只领取该番确需补档的第 3 集",3);
        await Tick(gapOwner.Id,"补档重试不推进普通游标，该番第 7 集仍在原顺位",7);
        ResetTurns();Repair(3,"待复核");
        await Tick(first.Id,"缺口未通过最终资格时，普通首部仍先领取");
        await Tick(gapOwner.Id,"未获加速的同番第 7 集在正常轮次仍可领取",7);
    }finally{Store.ClearPublished(session);}
    await Tick(gapOwner.Id,"解除复核后能立即检查第 3 集，未合格的缺口没有被预扣冷却",3);
    // Both 3 and 7 are adjacent to local files and appear on both providers.
    // A conflicting higher episode must not hide the valid lower gap.
    using(var file=File.Create(Path.Combine(folder.FullName,$"《{gapOwner.Site}》第6话.mp4")))file.SetLength(1048576);
    Sql("""
        CREATE TABLE IF NOT EXISTS bangumi_episode_meta(
            subject INTEGER PRIMARY KEY,total INTEGER,checked INTEGER NOT NULL);
        INSERT OR REPLACE INTO bangumi_episode_meta VALUES($0,6,$1);
        """,gapSubject,DateTimeOffset.UtcNow.ToUnixTimeSeconds());
    ResetTurns();
    using(var db=new Store(path)){
        Check(db.ProgrammeTotal(gapOwner.Id,gapSubject,1).Total==6&&
            TrackedLocalFiles.Scan(folder.FullName,db.Shows())[gapOwner.Id].SequenceEqual([1,2,4,6]),
            "同季总集数 6，原片相邻的第 7 话越界，第 3 话在范围内");
    }
    await Tick(gapOwner.Id,"较高缺口越界时仍提前领取较低的有效缺口",3);
    await Tick(first.Id,"回落到有效缺口只用一次加速轮，后续普通轮不丢失");
    Sql("UPDATE bangumi_episode_meta SET total=7 WHERE subject=$0",gapSubject);
    try{
        ResetTurns();Repair(7,"待复核");
        await Tick(gapOwner.Id,"较高缺口的补档资格待复核时仍能提前处理较低缺口",3);
    }finally{Store.ClearPublished(session);}
    // Now both episodes are in range, but episode 7 lost one of its two
    // confirmed lines after the catalogue changed. Episode 3 still has both.
    ResetTurns();
    using(var db=new Store(path)){
        var partial=db.SourceOptions(gapOwner.Id,1).Where(x=>x.Episode==3).Select(r=>
            new SourceCheck(r.Provider,"匹配","已读",2){
                Numbers=[3,7],Selected=[3,7],ExactTitle=r.Title,Line=r.Line,
                Lines=new(){[7]=r.Source=="FSDM"?"上次已失效的线路":r.Line}
            }).ToArray();
        db.SaveProof(gapOwner,1,gapSubject,[new(3,3,"2025-01-01"),new(7,7,"2025-01-02")],partial);
    }
    await Tick(gapOwner.Id,"较高缺口的一个来源已换线时继续核对较低缺口的两站证据",3);
    ResetTurns();
    using(var db=new Store(path)){
        var bound=db.SourceCandidates(gapOwner.Id,1).Single(h=>h.Source=="FSDM"&&h.Bound);
        Sql("UPDATE source_page SET hits=$0 WHERE provider='FSDM' AND show=$1 AND season=1",
            JsonSerializer.Serialize(new AnimeSearchHit[]{new(bound.Title,bound.Link),
                new(bound.Title,"https://www.fsdm03.com/voddetail/Other.html")}),gapOwner.Id);
        Check(db.SourceCandidates(gapOwner.Id,1).Single(h=>h.Source=="FSDM"&&h.Bound).Verdict=="待确认"&&
            db.SourceOptions(gapOwner.Id,1).Any(r=>r.Source=="FSDM"&&r.Episode==3),
            "同名重复项在人工候选中保留已有绑定，等待确认");
    }
    await Tick(first.Id,"待确认站不充当第二份精确缺口证据，普通首部顺序保持");
}catch(Exception error){
    Console.Error.WriteLine(error);
    Environment.ExitCode=1;
}finally{
    RuntimePaths.TestDirectory=null;
    SqliteConnection.ClearAllPools();
    if(root.Name.StartsWith("xuji-gap-order-",StringComparison.Ordinal)&&!root.Attributes.HasFlag(FileAttributes.ReparsePoint))
        root.Delete(true);
}

sealed class Detail(string page,string mime="text/html"):HttpMessageHandler{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)=>
        Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK){RequestMessage=request,
            Content=new StringContent(page,System.Text.Encoding.UTF8,mime)});
}
