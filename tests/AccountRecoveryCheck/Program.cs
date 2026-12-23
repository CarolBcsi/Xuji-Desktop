using System.Text.Json;
using Xuji.Core;
using Xuji.Desktop;

if(args is not [var mode,var snapshot]||mode is not ("--inspect" or "--restore-approved" or "--restore-approved-single")&&mode!="--restore-approved-second")return 2;
if(!RuntimePaths.IsInstalled||!CreatorProfile.Exists||CreatorProfile.Paused||
   !File.Exists(RuntimePaths.Database)||Path.GetFileName(RuntimePaths.Data)!="Studio")return 3;
using var file=JsonDocument.Parse(File.ReadAllBytes(snapshot));
long uid=file.RootElement.GetProperty("Uid").GetInt64();
using var db=new Store(RuntimePaths.Database);
var state=db.Control();
if(uid<=0||state.Intent!="stopped")return 4;
using var profile=new CreatorProfile();
using var client=new NativeCreator();
using var deadline=new CancellationTokenSource(TimeSpan.FromMinutes(7));
var ct=deadline.Token;
void Guard(){
    ct.ThrowIfCancellationRequested();
    if(client.Account?.Uid!=uid||CreatorProfile.Paused||db.Control()!=state)
        throw new InvalidDataException("账号或运行状态变化，停止。");
}
void Log(string s)=>Console.WriteLine($"{DateTime.Now:HH:mm:ss} {s}");
try{
    await client.RestoreRemembered(profile,ct);
    Guard();
    var live=await client.Sync(null,ct);
    Guard();
    if(live.Seasons.Any(x=>!x.Complete||x.Members.Length!=x.Count))throw new InvalidDataException("目录未完整。");
    Log($"核验 {live.Pages} 页，{live.Videos.Length} 稿，{live.Seasons.Length} 个完整合集");
    var preview=MissingSeasons.Preview(db,uid,live);
    if(mode!="--inspect"){
        var old=file.RootElement.GetProperty("Snapshot").Deserialize<CreatorDirectory>()!;
        var expected=new Dictionary<long,(int subject,int[] episodes)>{
            [9427075]=(636023,[5,11]),[9426320]=(617273,[3,11])};
        var confirmed=MissingSeasons.Preview(db,uid,old);
        foreach(var (id,scope) in expected){
            if(mode=="--restore-approved-single"&&id!=9427075||mode=="--restore-approved-second"&&id!=9426320)continue;
            Guard();
            var before=confirmed.SingleOrDefault(x=>x.OldId==id);
            var plan=MissingSeasons.Preview(db,uid,client.Directory!).SingleOrDefault(x=>x.OldId==id);
            if(plan==null||before==null||!plan.Ready||!before.Ready||!before.Matches(plan)||
                plan.Subject!=scope.subject||!plan.Members.Select(m=>m.Episode).SequenceEqual(scope.episodes)){
                Log($"略过 {id} · 实时核验已变化或已恢复");continue;
            }
            var original=await client.ReadSeasonInfoAsync(id,ct);
            if(original.State!=-100||original.Title!=""&&original.Title!=plan.Title||
                client.Directory!.Seasons.Any(s=>s.Id==id)){
                Log($"略过 {id} · 原编号状态或名称变化 {original.State}");continue;
            }
            Log($"核对原编号 {id} 状态 {original.State}，现行目录无此合集，按确认清单重建《{plan.Title}》，仅限公开集号 {string.Join("、",scope.episodes)}");
            var request=new HashSet<(string,int,string)>{(plan.Show,plan.Subject,plan.CurrentId.ToString())};
            string? result=await client.RestoreMissingAsync(RuntimePaths.Database,uid,request,Guard,
                (_,from,to)=>Log($"创建回读通过且已更新绑定 {from} → {to}"),
                MissingSeasonWindow.CoverAsync,ct,plan);
            Guard();
            Log(result??"平台归属或公开状态未通过，停止本合集");
            if(result==null||!result.Contains("已核实新合集"))continue;
            var current=db.Shows().Single(s=>s.Id==plan.Show);
            var info=await client.ReadSeasonInfoAsync(long.Parse(current.Season),ct);
            if(info.Title!=plan.Title||info.State!=0||info.MemberCount!=plan.Count)
                throw new InvalidDataException("回读详情尚未一致，不重发。");
            Log($"PASS {info.Id} {info.Title} · 公开 · {info.MemberCount} 稿 · 封面 {(info.Cover.Length>0?"已返回":"待核")} · 简介 {info.Description.Length} 字");
        }
        Guard();
        return 0;
    }
    foreach(var plan in preview){
        Guard();
        Log($"{plan.Label} · Bangumi {plan.Subject}");
        foreach(var m in plan.Members)Log($"公开待回填 第 {m.Episode} 话 {m.Bvid} {m.Title}");
        foreach(var h in plan.Held)Log("暂缓 "+h);
        try{
            var detail=await client.ReadSeasonInfoAsync(plan.OldId,ct);
            Log($"原合集 {plan.OldId} 仍有平台记录 · 状态 {detail.State} · 数量 {detail.Count} · 不重建");
        }catch(InvalidDataException ex)when(!NativeCreator.NeedsLogin(ex)&&!NativeCreator.RequiresPause(ex)){
            Log($"原合集 {plan.OldId} 详情 · {ex.Message}");
        }
    }
    Guard();
    Log("PASS 只读核对完成");
    return 0;
}catch(Exception ex){
    if(NativeCreator.RequiresPause(ex))profile.Pause();
    Log(NativeCreator.RequiresPause(ex)?"平台要求暂停":NativeCreator.NeedsLogin(ex)?"需要重新登录":
        ex is InvalidDataException?ex.Message:$"未确认 {ex.GetType().Name} {ex.InnerException?.GetType().Name}");
    return 5;
}
