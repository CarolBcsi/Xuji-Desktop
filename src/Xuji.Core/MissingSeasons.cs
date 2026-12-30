using System.Text;
using System.Text.Json;

namespace Xuji.Core;

internal sealed record ReturnMember(long Aid,string Bvid,string Title,int Episode,bool Legacy=false);
internal sealed record MissingSeasonPlan(string Show,int Subject,string Title,long OldId,long CurrentId,
    ReturnMember[] Members,string Reason,string[] Held){
    public int Count=>Members.Length;
    public int Receipts=>Members.Count(m=>m.Legacy);
    // A watch contains only formerly public members confirmed in this account.
    // No members are authorised for creation until a new plan passes all gates.
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ReturnMember[]? Watched {get;init;}
    internal bool WaitingForPublic=>Watched is {Length:>0}&&Count==0&&Reason==MissingSeasons.NoPublic;
    internal bool CanResume(MissingSeasonPlan row){
        if(!WaitingForPublic)return Matches(row);
        return row.Ready&&Show==row.Show&&Subject==row.Subject&&OldId==row.OldId&&OldId==CurrentId&&
            CurrentId==row.CurrentId&&Title==row.Title&&row.Members.All(m=>!m.Legacy&&Watched!.Contains(m))&&
            row.Members.DistinctBy(m=>m.Episode).Count()==row.Count&&row.Members.DistinctBy(m=>m.Aid).Count()==row.Count;
    }
    public bool Ready=>Reason==""&&Count>0;
    public string Label=>$"{OldId} · {Title} · "+(Ready?$"历史成员 {Count-Receipts} 条，同番回执 {Receipts} 条，待核 {Held.Length} 条":Reason);
    internal bool Matches(MissingSeasonPlan row)=>Show==row.Show&&Subject==row.Subject&&OldId==row.OldId&&
        Title==row.Title&&CurrentId==row.CurrentId&&Members.SequenceEqual(row.Members)&&row.Ready;
}
internal sealed record ReturnState(MissingSeasonPlan Plan,long Target,string Cover,string Summary,long Pending,bool Sorted,bool Done,
    long[]? Confirmed=null){
    // Prepared is written before dissolution and cleared before the creation POST.
    // Older serialized rows must keep the same representation for compare-and-swap.
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool Prepared {get;init;}
}

internal static class MissingSeasons {
    internal const string NoPublic="无可确认的公开原稿";
    static string Root=>RuntimePaths.TestDirectory is {} lab?Path.Combine(lab,"CreatorReports"):
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Xuji","CreatorReports");

    static Dictionary<long,NativeArchiveGroup> History(long uid,DateTimeOffset before,HashSet<long> missing){
        var found=new Dictionary<long,NativeArchiveGroup>();
        if(missing.Count==0||!Directory.Exists(Root))return found;
        var times=new Dictionary<long,DateTimeOffset>();
        try{
            var folder=ShelfFiles.Folder(Root);
            foreach(var file in Directory.EnumerateFiles(folder,uid+"-*.json")){
                string name=Path.GetFileName(file);
                if(!Guid.TryParseExact(Path.GetFileNameWithoutExtension(name).Split('-').Last(),"N",out _))continue;
                using var stream=File.OpenRead(ShelfFiles.Manifest(folder,name));
                var report=NativeArchiveHistory.Read(stream,uid);
                if(report.Captured>=before)continue;
                bool complete=report.View.Groups.All(s=>s.Complete&&s.Count==s.Members.Length);
                foreach(var s in report.View.Groups.Where(s=>missing.Contains(s.Id))){
                    if(times.TryGetValue(s.Id,out var seen)&&seen>report.Captured)continue;
                    if(seen==report.Captured||!complete)found.Remove(s.Id);
                    else found[s.Id]=s;
                    times[s.Id]=report.Captured;
                }
            }
        }catch(Exception e)when(e is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or ArgumentException){
            return [];
        }
        return found;
    }

    static bool Complete(CreatorDirectory current){
        var ids=current.Videos.Select(v=>v.Aid).ToHashSet();
        var now=DateTimeOffset.UtcNow;
        return current.Captured<=now&&now-current.Captured<TimeSpan.FromMinutes(40)&&
            current.Pages==Math.Max(1,(current.Videos.Length+49)/50)&&
            ids.Count==current.Videos.Length&&current.Videos.Select(v=>v.Bvid).Distinct().Count()==ids.Count&&
            current.Seasons.Select(g=>g.Id).Distinct().Count()==current.Seasons.Length&&
            current.Seasons.All(g=>g.Complete&&g.Count==g.Members.Length&&g.Members.All(ids.Remove));
    }

    static LegacyReceipt[] Receipts(){
        string path=Path.Combine(RuntimePaths.TestDirectory??AppContext.BaseDirectory,LegacyReceipts.Name);
        try{return File.Exists(path)?LegacyReceipts.Read(path):[];}
        catch(Exception ex)when(ex is IOException or InvalidDataException or JsonException or UnauthorizedAccessException){return [];}
    }
    static int Number(NativeAlias.Names names,string title){
        string clean=title.Normalize(NormalizationForm.FormKC);
        var labels=NativeOrder.Labels.Matches(clean);
        return labels.Count==1&&NativeOrder.TryNumber(labels[0],out int ep)&&names.Exact(NativeOrder.Labels.Replace(clean,""))?ep:0;
    }

    internal static MissingSeasonPlan PreviewRebuild(Store db,long uid,CreatorDirectory current,long id){
        if(uid<=0||!Complete(current))throw new InvalidDataException("账号目录缺页、过期或成员归属不完整。");
        var group=current.Seasons.SingleOrDefault(s=>s.Id==id);
        if(group==null||group.State!=0||group.Members.Length==0)throw new InvalidDataException("仅支持正常且非空的合集。");
        if(db.ManualSeasonEdits(uid).Any(x=>x.Collection==id))throw new InvalidDataException("该合集有待核手动操作。");
        var original=NativeArchive.Directory(current).Groups.Single(s=>s.Id==id);
        var simulated=current with{Seasons=current.Seasons.Where(s=>s.Id!=id).ToArray()};
        var plans=PreviewCore(db,uid,simulated,original);
        if(plans is not [var plan]||plan.OldId!=id||plan.CurrentId!=id||db.ReadReturn(uid,plan.Show)!=null)
            throw new InvalidDataException("未找到唯一的有效追番绑定，或此合集有待核重建请求。");
        if(!plan.Ready)throw new InvalidDataException(plan.Reason);
        if(plan.Held.Length!=0||plan.Receipts!=0||plan.Count!=group.Members.Length||
           !group.Members.ToHashSet().SetEquals(plan.Members.Select(x=>x.Aid)))
            throw new InvalidDataException("无法仅按原稿完整恢复，存在待核稿件、旧回执、重复集号或被排除成员。");
        var names=new NativeAlias.Names(plan.Title,NativeAlias.Index(db).GetValueOrDefault(id.ToString())??[]);
        var eps=plan.Members.Select(m=>m.Episode).ToHashSet();
        var series=group.Members.ToHashSet();
        if(current.Videos.Any(v=>series.Contains(v.Aid)?v.State!=0||NativeReview.TrafficAffected(v.State,v.Reason):eps.Contains(Number(names,v.Title))))
            throw new InvalidDataException("存在状态异常的原稿或账号中另有同集稿件。");
        if(db.NativePosts(uid).Any(p=>p.Collection==id||series.Contains(p.Aid)||plan.Members.Any(m=>m.Bvid==p.Bvid||m.Title==p.Title))||
            db.NativeReviews(uid).Any(r=>r.Collection==id||series.Contains(r.Aid)))
            throw new InvalidDataException("本机已有相关投稿或审核回执，为保留原关联暂不解散。");
        db.CheckSeasonAttempt(uid,new(plan.Show,plan.Subject,plan.Title,[]));
        return plan;
    }

    internal static MissingSeasonPlan[] Preview(Store db,long uid,CreatorDirectory current)=>PreviewCore(db,uid,current,null);
    static MissingSeasonPlan[] PreviewCore(Store db,long uid,CreatorDirectory current,NativeArchiveGroup? simulate){
        if(uid<=0)return [];
        var owners=db.Shows();
        var allowed=NativeAutoSlot.Preview(db,uid);
        var aliases=NativeAlias.Index(db);
        var excluded=db.ManualSeasonExclusions(uid);
        var manuallyDissolved=db.ManualSeasonEdits(uid).Where(e=>e.Aid==0).Select(e=>e.Collection).ToHashSet();
        var subjects=db.NativeSubjectsFor(uid);
        var calendar=db.BangumiEntries().ToDictionary(x=>x.Id);
        var present=current.Seasons.Select(g=>g.Id).ToHashSet();
        var lost=owners.Where(o=>long.TryParse(o.Season,out long id)&&id>0&&!present.Contains(id))
            .Select(o=>long.Parse(o.Season)).ToHashSet();
        bool complete=Complete(current);
        var history=simulate!=null?new Dictionary<long,NativeArchiveGroup>{{simulate.Id,simulate}}:
            complete?History(uid,current.Captured,lost):[];
        var receipts=new Lazy<LegacyReceipt[]>(Receipts);
        var rows=new List<MissingSeasonPlan>();
        foreach(var owner in owners.Where(o=>ArchiveCapture.Id(o.Season))){
            long id=long.Parse(owner.Season);
            if(simulate!=null&&id!=simulate.Id)continue;
            var saved=db.ReadReturn(uid,owner.Id);
            if(saved==null&&present.Contains(id)){
                if(current.Seasons.Any(g=>g.Id==id&&g.State<0))
                    rows.Add(new(owner.Id,0,owner.Site,id,id,[],"平台仍返回原合集，状态异常，不重建",[]));
                continue;
            }
            int subject=subjects.GetValueOrDefault(owner.Id);
            long old=saved?.Plan.OldId??id;
            var group=history.GetValueOrDefault(old);
            string title=saved?.Plan.Title??group?.Title??owner.Site;
            var names=new NativeAlias.Names(owner.Site,aliases.GetValueOrDefault(owner.Season)??[]);
            var held=new List<string>();
            var candidates=new List<ReturnMember>();
            var waiting=new List<ReturnMember>();
            string Evaluate(){
                if(manuallyDissolved.Contains(id)||manuallyDissolved.Contains(old))
                    return "本人已手动解散或正在核对，暂停自动重建。可在管理合集重新启用。";
                if(!complete)return "本次目录缺页、过期或成员待核";
                if(present.Contains(old))return "原合集重新出现，停止重建";
                if(!allowed.Contains((owner.Id,subject,owner.Season))||!calendar.TryGetValue(subject,out var entry)||
                   subjects.Count(x=>x.Value==subject)!=1||owner.Season!=id.ToString())return "关联或授权待核";
                if(!names.Usable||!names.Exact(title)||!names.Exact(entry.Name)&&!names.Exact(entry.Chinese)||
                    title.Length>50||title.Any(char.IsControl))return "番名、Bangumi 身份或季别待核";
                int season=db.WatchSeasonForReturn(owner,entry);
                if(season<=0)return "番季或分部待核";
                if(current.Seasons.Any(x=>x.Id!=saved?.Target&&(names.Exact(x.Title)||names.Hint(x.Title)>=.82)))
                    return "已有同名或相近合集，禁止重建";
                if(saved is {Prepared:true}){
                    if(saved.Target!=0||saved.Plan.Subject!=subject||saved.Plan.Show!=owner.Id||saved.Plan.OldId!=id||
                       saved.Plan.CurrentId!=id||!saved.Plan.Ready||saved.Plan.Held.Length!=0||saved.Plan.Receipts!=0||
                       saved.Plan.Members.Any(m=>m.Episode<=0||Number(names,m.Title)!=m.Episode))
                        return "解散前的成员证据或绑定不一致。";
                    candidates.AddRange(saved.Plan.Members);
                }else if(saved!=null){
                    if(saved.Plan.Subject!=subject||saved.Plan.Show!=owner.Id||saved.Target==0)
                        return "上次请求未取得可靠回执，禁止重复创建";
                    var target=current.Seasons.SingleOrDefault(x=>x.Id==saved.Target);
                    if(id!=old&&id!=saved.Target||target==null||target.State!=0||target.Title!=title||
                        target.Members.Except(saved.Plan.Members.Select(m=>m.Aid)).Any()||
                        id==old&&target.Members.Length!=0)return "新合集归属、状态或成员已变化";
                    if(saved.Pending>0&&!target.Members.Contains(saved.Pending))return "入集结果未明，等待回读";
                    if(saved.Confirmed?.Except(target.Members).Any()==true)return "原已核实的成员被移出，停止补回";
                    if(saved.Sorted&&!target.Members.SequenceEqual(saved.Plan.Members.Select(m=>m.Aid)))return "排序结果未明，等待回读";
                    held.AddRange(saved.Plan.Held);
                    candidates.AddRange(saved.Plan.Members);
                }else{
                    if(group==null||group.State!=0||group.Members.Length==0)return "缺少同账号完整、有效的原合集报告";
                    foreach(var m in group.Members){
                        if(excluded.Contains((old,m.Aid))){
                            held.Add(m.Bvid+" · 已手动移出，不补回");continue;
                        }
                        int ep=Number(names,m.Title);
                        if(ep<=0){
                            held.Add(m.Bvid+" · 标题或集号待核");continue;
                        }
                        candidates.Add(new(m.Aid,m.Bvid,m.Title,ep));
                    }
                    // A receipt with no collection is evidence of an accepted submission,
                    // never proof that this video was previously a member of this season.
                    var historical=group.Members.Select(m=>m.Aid).ToHashSet();
                    var related=receipts.Value.Where(r=>names.Exact(r.Show)).ToArray();
                    if(related.Length>0){
                        var visible=current.Videos.Where(v=>v.State==0).ToLookup(v=>Number(names,v.Title));
                        var slots=related.ToLookup(r=>r.Episode);
                        foreach(var r in related.Where(r=>!historical.Contains(r.Aid))){
                            if(r.Site!=null&&r.Site!=owner.Id||r.Collection!=null&&r.Collection!=old||
                               r.Episode!=Number(names,r.Title)||excluded.Contains((old,r.Aid))||slots[r.Episode].Count()!=1||
                               visible[r.Episode].Count()!=1||visible[r.Episode].First().Aid!=r.Aid||
                               candidates.Any(m=>m.Episode==r.Episode)){
                                held.Add(r.Bvid+" · 同番回执归属或集号待核");continue;
                            }
                            candidates.Add(new(r.Aid,r.Bvid,r.Title,r.Episode,true));
                        }
                    }
                }
                var occupied=current.Seasons.Where(g=>g.Id!=saved?.Target).SelectMany(g=>g.Members).ToHashSet();
                var duplicates=candidates.GroupBy(m=>m.Episode).Where(g=>g.Count()>1).Select(g=>g.Key).ToHashSet();
                var videos=current.Videos.ToDictionary(v=>v.Aid);
                var currentEpisodes=current.Videos.Where(v=>v.State!=-100).ToLookup(v=>Number(names,v.Title));
                var previousPublic=group?.Members.Where(m=>m.Status=="公开").Select(m=>m.Aid).ToHashSet();
                foreach(var m in candidates.ToArray()){
                    if(duplicates.Contains(m.Episode)||occupied.Contains(m.Aid)||!videos.TryGetValue(m.Aid,out var v)||
                       v.Bvid!=m.Bvid||v.Title!=m.Title||db.IsReviewBlocked(owner.Id,season,m.Episode)||
                       currentEpisodes[m.Episode].Any(copy=>copy.Aid!=m.Aid)||
                       excluded.Contains((old,m.Aid))||excluded.Contains((id,m.Aid))){
                        held.Add(m.Bvid+" · 身份、状态或归属待核");
                        candidates.Remove(m);
                        continue;
                    }
                    if(v.State==0)continue;
                    if(saved==null&&!m.Legacy&&previousPublic?.Contains(m.Aid)==true&&v.State is -4 or -2 or -1 or -30 or -60 or -6)
                        waiting.Add(m);
                    held.Add(m.Bvid+" · 原稿尚未公开");
                    candidates.Remove(m);
                }
                if(saved!=null&&!candidates.SequenceEqual(saved.Plan.Members))return "授权成员已变化，暂停接力";
                return candidates.Count>0?"":NoPublic;
            }
            var reason=Evaluate();
            rows.Add(new(owner.Id,subject,title,old,id,candidates.OrderBy(m=>m.Episode).ToArray(),reason,held.ToArray()){
                Watched=reason==NoPublic&&waiting.Count!=0?waiting.OrderBy(m=>m.Episode).ToArray():null
            });
        }
        return rows.ToArray();
    }
}

public sealed partial class Store {
    internal int WatchSeasonForReturn(ShowRow owner,BangumiEntry item){
        if(MigrationTable("source_page")&&MigrationTable("source_pin"))return WatchSeason(owner,item);
        var names=new[]{owner.Site,owner.Local,item.Name,item.Chinese}.Where(x=>!string.IsNullOrWhiteSpace(x))
            .Select(SourceMatching.Parse).ToArray();
        var seasons=names.Where(x=>x.Season>0).Select(x=>x.Season).Distinct().ToArray();
        if(names.Any(x=>x.Invalid||x.Year>0&&item.Year>0&&x.Year!=item.Year)||
           names.Where(x=>x.Part>0).Select(x=>x.Part).Distinct().Count()>1)return 0;
        return seasons.Length switch{0=>1,1=>seasons[0],_=>0};
    }
    internal ReturnState? ReadReturn(long uid,string show){
        if(!MigrationTable("native_return"))return null;
        using var q=Cmd("SELECT data FROM native_return WHERE uid=$0 AND show=$1 AND done=0",uid,show);
        return q.ExecuteScalar() is string data?JsonSerializer.Deserialize<ReturnState>(data)??throw new InvalidDataException("恢复记录损坏"):null;
    }
    internal void CancelPreparedReturn(long uid,long old){
        if(!MigrationTable("native_return"))return;
        using var query=Cmd("SELECT data FROM native_return WHERE uid=$0 AND old=$1 AND done=0",uid,old);
        if(query.ExecuteScalar() is string data&&JsonSerializer.Deserialize<ReturnState>(data) is {Prepared:true,Target:0})
            Exec("DELETE FROM native_return WHERE uid=$0 AND old=$1 AND done=0 AND data=$2",uid,old,data);
    }
    internal void SaveReturn(long uid,ReturnState? before,ReturnState after,bool bind=false)=>Atomic(()=>{
        var plan=after.Plan;
        var owner=Shows().Single(x=>x.Id==plan.Show);
        if(!NativeAutoSlot.Preview(this,uid).Contains((plan.Show,plan.Subject,owner.Season))||
           owner.Season!=plan.OldId.ToString()&&owner.Season!=after.Target.ToString())throw new InvalidDataException("恢复授权已变化。");
        Exec("""
            CREATE TABLE IF NOT EXISTS native_return(
            uid INTEGER NOT NULL,show TEXT NOT NULL,old INTEGER NOT NULL,subject INTEGER NOT NULL,
            data TEXT NOT NULL,done INTEGER NOT NULL,PRIMARY KEY(uid,old));
            CREATE UNIQUE INDEX IF NOT EXISTS one_return_per_show ON native_return(uid,show) WHERE done=0;
            CREATE UNIQUE INDEX IF NOT EXISTS one_return_per_subject ON native_return(uid,subject) WHERE done=0;
            """);
        if(before==null){
            CheckSeasonAttempt(uid,new(plan.Show,plan.Subject,plan.Title,[]));
            Exec("INSERT INTO native_return VALUES($0,$1,$2,$3,$4,0)",uid,plan.Show,plan.OldId,plan.Subject,JsonSerializer.Serialize(after));
        }else{
            using var update=Cmd("UPDATE native_return SET data=$0,done=$1 WHERE uid=$2 AND old=$3 AND done=0 AND data=$4",
                JsonSerializer.Serialize(after),after.Done?1:0,uid,plan.OldId,JsonSerializer.Serialize(before));
            if(update.ExecuteNonQuery()!=1)throw new InvalidDataException("已有恢复操作或回执已变化。");
        }
        if(bind){
            if(after.Target<=0||Shows().Any(x=>x.Season==after.Target.ToString())||owner.Season!=plan.OldId.ToString())
                throw new InvalidDataException("原绑定已变化或新合集编号已占用。");
            Exec("UPDATE shows SET season=$0 WHERE id=$1 AND season=$2",after.Target.ToString(),plan.Show,plan.OldId.ToString());
            BindSeriesMode(uid,plan.Show,plan.Subject,plan.OldId,after.Target);
        }
        Event("SEASON_RETURN",$"{plan.Show} · {plan.OldId} → {after.Target} · 待核 {after.Pending} · 完成 {after.Done}");
        return true;
    });
}
