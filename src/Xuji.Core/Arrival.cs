using System.Globalization;
using System.Text.Json;

namespace Xuji.Core;

// A local absence is never a platform authorization. Preserve the confirmed gap
// and archive revision across inbox, download, intake, restart and render.
public sealed record ArrivalTicket(DiscoveryEpisode Gap,string Account,string Batch,long Revision,long Oldest,long Generation);
public sealed partial class Store {
    void InitArrivalGuards()=>Exec("""
        CREATE TABLE IF NOT EXISTS arrival_guard(
            intake INTEGER PRIMARY KEY, ticket TEXT NOT NULL);
        CREATE TABLE IF NOT EXISTS arrival_watch(
            inbox INTEGER PRIMARY KEY, ticket TEXT NOT NULL);
        """);
    void RememberArrivalScopes(string account,CapturePage? page,CaptureCollection? collection){
        var keys=page!=null?page.Videos.Select(x=>(x.SiteId,x.Season)).Distinct():[(collection!.SiteId,collection.Season)];
        foreach(var (show,season) in keys)
            Exec("INSERT OR IGNORE INTO arrival_scope VALUES($0,$1,$2)",show,season,account);
    }
    // Historical ownership is a reason to require a fresh round, never to
    // borrow a member from an older snapshot. Backfill pre-upgrade databases once.
    void InitArrivalScopes(){
        if(MigrationTable("arrival_scope"))return;
        Exec("SAVEPOINT arrival_scope_upgrade");
        try{
            Exec("CREATE TABLE IF NOT EXISTS arrival_scope(show_id TEXT,season INTEGER,account TEXT,PRIMARY KEY(show_id,season,account))");
            if(MigrationTable("capture_parts")){
                using var q=Cmd("SELECT a.account,p.kind,p.payload FROM capture_parts p JOIN capture_rounds a ON a.id=p.round_id");
                using var r=q.ExecuteReader();
                while(r.Read()){
                    if(r.GetString(1)=="page")
                        RememberArrivalScopes(r.GetString(0),JsonSerializer.Deserialize<CapturePage>(r.GetString(2))??throw new InvalidDataException(),null);
                    else RememberArrivalScopes(r.GetString(0),null,JsonSerializer.Deserialize<CaptureCollection>(r.GetString(2))??throw new InvalidDataException());
                }
            }
            Exec("RELEASE arrival_scope_upgrade");
        }catch{
            Exec("ROLLBACK TO arrival_scope_upgrade; RELEASE arrival_scope_upgrade");throw;
        }
    }
    string ArrivalAccount(string show,int season,string requested=""){
        if(requested!="")return requested;
        if(!MigrationTable("capture_rounds"))return "";
        InitArrivalScopes();
        using var q=Cmd("SELECT account FROM arrival_scope WHERE show_id=$0 AND season=$1 LIMIT 2",show,season);
        using var r=q.ExecuteReader();
        if(!r.Read())return "";
        var account=r.GetString(0);
        if(r.Read())throw new InvalidOperationException("该番季有多份账号档案，请从逐集进度选定公开 UID 再收件。");
        return account;
    }
    static bool PossiblySame(MigrationEntry row,string show,int episode)=>
        row.State=="待核实"&&(row.ShowId==show||row.ShowId=="")&&
        (!decimal.TryParse(row.Episode,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out var n)||n==episode);
    string? PriorArrival(string show,int season,int episode,long ownRender=0,bool localRepair=false){
        if(!localRepair&&MigrationHistory().Any(x=>PossiblySame(x,show,episode)))return "同集存在旧回执疑账，请先人工核实。";
        if(IntakeSubmissionGuards().Any(x=>x.Show==show&&x.Season==season&&x.Episode==episode&&x.State is "accepted" or "intent" or "unknown"))
            return "该集已有受理或未决投稿，禁止重复接收。";
        if(MigrationTable("sample_delivery")){
            using var q=Cmd("SELECT 1 FROM sample_delivery WHERE show_id=$0 AND season=$1 AND episode=$2 AND render_id<>$3",show,season,episode,ownRender);
            if(q.ExecuteScalar()!=null)return "该集已有绑定成片，请先核实。";
        }
        return null;
    }
    public ArrivalTicket CheckArrival(DiscoveryEpisode gap,string account=""){
        if(!Subscription(gap.Id,gap.Season).Includes(gap.Episode))
            throw new InvalidOperationException("本集不在本季订阅范围，仅保留观察，不能登记新收件。");
        return VerifyArrival(gap,account);
    }
    ArrivalTicket VerifyArrival(DiscoveryEpisode gap,string account){
        var start=Control();
        if(start.Intent!="simulation"||!Dispatch().Receive||!KnownArrivalGap(gap)||
            !GapStillOpen(gap.Site,gap.Id,gap.Season,gap.Episode,receipt:gap))
            throw new InvalidOperationException("接收目标、缺集依据、权限或运行状态已变。");
        if(PriorArrival(gap.Id,gap.Season,gap.Episode) is {} why)throw new InvalidOperationException(why);
        var uid=ArrivalAccount(gap.Id,gap.Season,account);
        var archive=EpisodeArchive(new(gap.Site,gap.Id,gap.Season,uid));
        if(archive==null)return new(gap,"","",0,0,start.Generation);
        if(archive.Rows.Any(x=>x.SiteId==gap.Id&&x.Season==gap.Season&&x.Episode==gap.Episode))
            throw new InvalidOperationException("本轮档案已有同集稿件，不能当作缺集。");
        var round=archive.Session;
        var oldest=round.Pages.Select(x=>x.Captured).Concat(round.Collections.Select(x=>x.Captured)).Min();
        return new(gap,uid,round.Id,round.Revision,oldest.UtcTicks,start.Generation);
    }
    bool ArrivalFresh(ArrivalTicket t){
        if(t.Account=="")return ArrivalAccount(t.Gap.Id,t.Gap.Season)=="";
        var now=DateTimeOffset.UtcNow.UtcTicks;
        return t.Oldest<=now&&now-t.Oldest<=TimeSpan.FromMinutes(40).Ticks&&CaptureStamp(t.Account)==$"{t.Batch}:{t.Revision}:0";
    }
    ArrivalTicket? ReadArrival(long id,bool watch=false){
        if(!MigrationTable(watch?"arrival_watch":"arrival_guard"))return null;
        using var cmd=Cmd(watch?"SELECT ticket FROM arrival_watch WHERE inbox=$0":"SELECT ticket FROM arrival_guard WHERE intake=$0",id);
        return cmd.ExecuteScalar() is string value?JsonSerializer.Deserialize<ArrivalTicket>(value)??throw new InvalidOperationException("接收凭证异常。"):null;
    }
    string? ArrivalHold(IntakeJob job){
        if(OriginHold(job) is {} block)return block;
        if(PriorArrival(job.Show,job.Season,job.Episode,job.RenderId) is {} why)return why;
        try{
            var t=ReadArrival(job.Id);
            if(t==null)return ArrivalAccount(job.Show,job.Season)==""?null:"旧接收任务缺少档案凭证，请重新核实。";
            var g=t.Gap;
            if((g.Site,g.Id,g.Season,g.Episode,g.FirstSeen)!=(job.Site,job.Show,job.Season,job.Episode,job.FirstSeen))
                return "任务与接收凭证不符。";
            if(!ArrivalFresh(t))return "档案已换轮、过期或不完整，请重新核实。";
            if(!KnownArrivalGap(g))return "缺集身份已变化，请重新核实。";
        }catch(Exception e)when(e is InvalidOperationException or JsonException or InvalidDataException){return "接收档案异常，请人工核实。";}
        return null;
    }
    public string IntakeReason(long id){
        var job=Intakes().Single(x=>x.Id==id);
        return ArrivalHold(job)??(IntakeCurrent(job)?"当前接收证据一致":"暂停、未授权或缺集证据待核。");
    }
    public void RecheckArrival(long id){
        InitArrivalGuards();
        Atomic(()=>{
            var job=Intakes().Single(x=>x.Id==id);
            if(job.State is not ("queued" or "retry" or "review" or "ready"))throw new InvalidOperationException("任务正在执行，暂不能更换凭证。");
            var prior=ReadArrival(id);
            var gap=prior?.Gap.Kind==WatchKind&&KnownArrivalGap(prior.Gap)?prior.Gap:
                ReadGaps().SingleOrDefault(g=>g.Id==job.Show&&g.Site==job.Site&&g.Season==job.Season&&g.Episode==job.Episode&&g.FirstSeen==job.FirstSeen)
                ??throw new InvalidOperationException("原缺集依据已失效，请核实旧任务。");
            if(prior!=null&&(prior.Gap.Id!=gap.Id||prior.Gap.Site!=gap.Site||prior.Gap.Season!=gap.Season||prior.Gap.Episode!=gap.Episode||
                prior.Gap.FirstSeen!=gap.FirstSeen))throw new InvalidOperationException("原任务身份不一致，不能重新认领。");
            var fresh=VerifyArrival(gap,prior?.Account??"");
            Exec("INSERT OR REPLACE INTO arrival_guard VALUES($0,$1)",id,JsonSerializer.Serialize(fresh));
            Event("ARRIVAL_REVIEW",$"接收任务 {id} 复核；未新增接收或投稿。");
            return true;
        });
    }
}
