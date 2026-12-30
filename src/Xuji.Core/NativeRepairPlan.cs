using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Xuji.Core;

// A local source request only. It never authorizes editing or replacing the platform's original.
internal sealed record NativeRepairItem(long Uid,string ShowId,int Subject,int Season,long Collection,
    int Episode,DirectoryVideo Original,long OriginalCollection,string Evidence,string Reason,string Blocked){
    public bool LocalOnly=>true;
    [JsonInclude,JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    internal bool MemberProbe {get;init;}
    // A formerly public original can still be inspected after its collection disappears.
    // This observation can retain a prohibition, never confer edit or repost authority.
    [JsonInclude,JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    internal bool MissingLockProbe {get;init;}
    [JsonInclude,JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    internal HistoricalTrafficProof? Traffic {get;init;}
    internal bool CanInspect=>Blocked.Length==0&&Evidence.Length>0&&Uid>0&&ShowId.Length>0&&Subject>0&&Season>0&&
        Collection>0&&OriginalCollection>0&&Episode>0&&(Original.State is -2 or -4||
        (MemberProbe||Traffic!=null)&&Original.State==0&&NativeTrafficEdit.Allowed(Original));
    internal (NativePost Post, NativeReview Review) InspectionKeys(){
        if(!CanInspect)throw new InvalidDataException("历史原稿未核实。");
        var post=new NativePost(Uid,Collection,Episode,Original.Title,"",Original.Aid,Original.Bvid,"历史目录核对",default);
        var review=new NativeReview(Uid,Collection,Episode,Original.Aid,Original.Bvid,Original.Title,0,true,
            Original.State==0?NativeReview.First:NativeReview.Repair,Original.Reason);
        return (post,review);
    }
    public bool Ready=>CanInspect&&!MemberProbe&&!MissingLockProbe&&(Original.State==0?Traffic?.Matches(this)==true:Traffic==null);
}

internal static class NativeRepairPlan {
    sealed record Observation(long Aid,string Bvid,string Title,long Collection,string Name,int? State);
    sealed record Parsed(DirectoryVideo Video,string Name,int Episode);
    sealed record Owner(ShowRow Row,long Collection,NativeAlias.Names Names);

    // The creator directory joins status and platform details with a middle dot.
    // Unknown details, including new kinds of restrictions, always require review.
    static readonly Regex MaterialIssue=new(
        // Missing local media is a recoverable source/download issue. It must
        // enter the repair queue for this episode, never become a whole-series
        // stop just because one episode's file is absent.
        @"\A(?:素材|标题|简介|描述|封面|标签|分区|字幕|音画|音轨|画质|画面|音量)(?:不符|不一致|不准确|不规范|不清晰|需修改|需调整|需补充|错误|缺失|空白|模糊|不同步|黑屏|无声|错别字|过长|过短|过低|过高)\z",
        RegexOptions.NonBacktracking);
    static bool PermitClause(string text)=>text is "允许重新投稿" or "可以重新投稿" or "可重新投稿" or "请重新投稿";
    // This classification alone never grants a write. The owner must also
    // explicitly report that this exact single part cannot be edited.
    internal static bool HistoricalRepostReason(DirectoryVideo video){
        if(video.State is not (-2 or -4)||!KnownReason(video)||NativeReview.SubmissionForbidden(video.Reason)||
           NativeReview.SexualReason(video.Reason,true))return false;
        var parts=video.Reason.Split('·',StringSplitOptions.TrimEntries).Select(p=>p.TrimEnd('。')).ToArray();
        var status=parts[0];
        if(parts.Length<2||video.State==-2&&status is not ("退回" or "已退回" or "被退回" or "已被退回" or
            "稿件退回" or "稿件已退回" or "审核退回" or "审核未通过")||
           video.State==-4&&status is not ("锁定" or "已锁定" or "被锁定" or "已被锁定" or "稿件锁定" or "稿件已锁定" or "稿件被锁定"))
            return false;
        var technical=parts.Skip(1).Where(p=>!PermitClause(p)).ToArray();
        return technical.All(p=>MaterialIssue.IsMatch(p)&&
            new[]{"音量","音画","音轨","画质","画面","字幕"}.Any(x=>p.StartsWith(x,StringComparison.Ordinal)))&&
            (video.State==-2?technical.Length>0:parts.Any(PermitClause));
    }
    internal static bool KnownReason(DirectoryVideo video){
        foreach(var part in video.Reason.Split('·',StringSplitOptions.TrimEntries)){
            var reason=part.TrimEnd('。');
            if(PermitClause(reason)&&video.Reason.Contains('·'))continue;
            // The creator directory sometimes supplies only its generic problem
            // text. It permits preparing a local copy, never a submission.
            if(video.State==-4&&reason=="稿件中发现问题"&&video.Reason.StartsWith("已锁定 · ",StringComparison.Ordinal))continue;
            if(video.State==-4&&reason is "锁定" or "已锁定" or "被锁定" or "已被锁定" or "稿件锁定" or "稿件已锁定" or "稿件被锁定")continue;
            if(video.State==-2&&reason is "退回" or "已退回" or "被退回" or "已被退回" or "稿件退回" or "稿件已退回" or "审核退回" or "审核未通过")continue;
            if(!MaterialIssue.IsMatch(reason))return false;
        }
        return true;
    }

    internal static bool CurrentTimestamp(DateTimeOffset captured,DateTimeOffset now)=>
        captured<=now&&now-captured<=TimeSpan.FromMinutes(40);
    internal static bool Complete(CreatorDirectory data)=>
        CurrentTimestamp(data.Captured,DateTimeOffset.UtcNow)&&StructurallyComplete(data);
    internal static bool StructurallyComplete(CreatorDirectory data){
        if(data.Videos.Length>10000||data.Seasons.Length>2000||data.Videos.Any(v=>v==null)||data.Seasons.Any(g=>g==null))return false;
        static bool Valid(long id)=>id is >0 and <=9007199254740991;
        var ids=data.Videos.Select(v=>v.Aid).ToHashSet();
        return data.Pages==Math.Max(1,(data.Videos.Length+49)/50)&&
            data.Videos.Length==ids.Count&&data.Videos.Select(v=>v.Bvid).Distinct().Count()==ids.Count&&
            data.Videos.All(v=>Valid(v.Aid)&&v.Bvid is {Length:12}&&v.Bvid.StartsWith("BV",StringComparison.Ordinal)&&
                v.Bvid.All(char.IsAsciiLetterOrDigit)&&!string.IsNullOrWhiteSpace(v.Title)&&v.Title.Length<=1024&&!v.Title.Any(char.IsControl))&&
            data.Seasons.DistinctBy(s=>s.Id).Count()==data.Seasons.Length&&
            data.Seasons.All(g=>Valid(g.Id)&&!string.IsNullOrWhiteSpace(g.Title)&&g.Complete&&g.Members!=null&&
                g.Count==g.Members.Length&&g.Members.All(ids.Remove));
    }

    // Read only this account's own report names. Incomplete or unreadable files cannot supply proof.
    static HashSet<Observation> History(long uid,DateTimeOffset before,DirectoryVideo[] wanted,CancellationToken ct){
        var root=Path.Combine(RuntimePaths.TestDirectory??
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Xuji"),"CreatorReports");
        var result=new HashSet<Observation>();
        if(!Directory.Exists(root))return result;
        var aids=wanted.Select(v=>v.Aid).ToHashSet();
        var bvids=wanted.Select(v=>v.Bvid).ToHashSet();
        var prefix=uid.ToString(CultureInfo.InvariantCulture)+"-";
        try{
            var folder=ShelfFiles.Folder(root);
            foreach(var file in Directory.EnumerateFiles(folder,prefix+"*.json")){
                ct.ThrowIfCancellationRequested();
                string name=Path.GetFileName(file);
                if(name.Length!=prefix.Length+37||!name.StartsWith(prefix,StringComparison.Ordinal)||
                    !Guid.TryParseExact(name.AsSpan(prefix.Length,32),"N",out _))continue;
                try{
                    using var stream=File.OpenRead(ShelfFiles.Manifest(folder,name));
                    var report=NativeArchiveHistory.Read(stream,uid);
                    if(report.Captured>=before||report.View.Groups.Any(g=>!g.Complete||g.Count!=g.Members.Length))continue;
                    var groups=report.View.Groups.SelectMany(g=>g.Members.Select(m=>(m.Aid,Group:g))).ToDictionary(x=>x.Aid,x=>x.Group);
                    foreach(var v in report.View.Videos){
                        if(v.Aid is not long aid||!aids.Contains(aid)&&!bvids.Contains(v.Bvid))continue;
                        var group=groups.GetValueOrDefault(aid);
                        result.Add(new(aid,v.Bvid,v.Title,group?.Id??0,group?.Title??"",group?.State==0?v.State:null));
                    }
                }catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or ArgumentException){
                    continue;
                }
            }
        }catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException){
            return [];
        }
        return result;
    }

    static Parsed Parse(DirectoryVideo video){
        var title=video.Title.Normalize(NormalizationForm.FormKC);
        var labels=NativeOrder.Labels.Matches(title);
        int episode=labels.Count==1&&NativeOrder.TryNumber(labels[0],out int n)?n:0;
        return new(video,NativeOrder.Labels.Replace(title,"").Trim(),episode);
    }

    internal static NativeRepairItem[] Build(Store db,long uid,CreatorDirectory current,CancellationToken ct=default)=>
        BuildForWorkflow(db,uid,current,null,ct);
    internal static NativeRepairItem[] BuildForWorkflow(Store db,long uid,CreatorDirectory current,
        NativeAutoSlot? grant,CancellationToken ct=default){
        ct.ThrowIfCancellationRequested();
        if(uid<=0)return [];
        var wanted=current.Videos.Where(v=>v?.State is -2 or -4||v?.State==0&&NativeTrafficEdit.Allowed(v)).ToArray();
        if(wanted.Length==0)return [];
        if(!Complete(current))return wanted.Select(v=>new NativeRepairItem(uid,"",0,0,0,0,v,0,"",
            v.State==-4?"锁定":v.State==0?"限流":"退回","账号目录缺页、过期、身份重复或成员归属不完整")).ToArray();
        var history=History(uid,current.Captured,wanted,ct);
        NativeRepairItem[] result=[];
        // Several existing Store readers initialize tables lazily. ReadHome rolls that back too.
        db.ReadHome(()=>result=Evaluate(db,uid,current,history,ct,grant));
        return result;
    }

    // A rebound can be committed before the last member has been read back.
    // Carry exclusions during that gap too. Never use this for a positive grant.
    internal static IEnumerable<long> ProtectionSources(ReturnState[] links,string show,int subject,long target){
        var visited=new HashSet<long>();
        while(target>0&&visited.Add(target)){
            yield return target;
            var matches=links.Where(x=>x.Target==target&&x.Plan.Show==show&&x.Plan.Subject==subject).Take(2).ToArray();
            if(matches is not [var previous])yield break;
            target=previous.Plan.OldId;
        }
    }

    // Both repair and membership must follow exactly the same account-bound
    // history. A half-finished return owns its member list until it completes.
    internal static string TraceRecovery(ReturnState[] links,string show,int subject,long collection,
        NativeAlias.Names names,CreatorDirectory data,out HashSet<long> chain){
        chain=[collection];
        var related=links.Where(x=>x.Plan.Show==show||x.Plan.Subject==subject).ToArray();
        if(related.Any(x=>!x.Done))return "合集恢复尚未完成";
        for(long id=collection;;){
            var prior=related.Where(x=>x.Target==id).ToArray();
            if(prior.Length==0)break;
            if(prior.Length!=1)return "历史恢复记录的目标合集不唯一";
            var link=prior[0];
            if(link.Plan.Show!=show||link.Plan.Subject!=subject||!names.Exact(link.Plan.Title)||link.Pending!=0||
                link.Plan.OldId<=0||!chain.Add(link.Plan.OldId)||data.Seasons.Any(g=>g.Id==link.Plan.OldId))
                return "历史恢复记录与当前归属冲突";
            id=link.Plan.OldId;
        }
        return "";
    }

    static NativeRepairItem[] Evaluate(Store db,long uid,CreatorDirectory data,HashSet<Observation> history,
        CancellationToken ct,NativeAutoSlot? grant){
        var aliases=NativeAlias.Index(db);
        var owners=db.Shows().Where(x=>ArchiveCapture.Id(x.Season)).Select(x=>new Owner(x,
            long.Parse(x.Season,CultureInfo.InvariantCulture),new(x.Site,aliases.GetValueOrDefault(x.Season)??[]))).ToArray();
        var allowed=grant is {Continuous:true}?NativePreparation.WorkflowOwners(db,uid,grant):NativeAutoSlot.Preview(db);
        var subjects=db.BoundSubjects();
        var calendar=db.BangumiEntries().ToDictionary(x=>x.Id);
        var removed=db.ManualSeasonExclusions(uid);
        var manual=db.ManualSeasonEdits(uid).Where(x=>x.Aid==0).Select(x=>x.Collection).ToHashSet();
        var receipts=db.NativePosts(uid);
        var reviews=db.NativeReviews(uid);
        var links=db.RepairBindings(uid);
        var members=data.Seasons.SelectMany(s=>s.Members.Select(aid=>(aid,s.Id))).ToDictionary(x=>x.aid,x=>x.Id);
        var videos=data.Videos.Select(Parse).ToArray();
        var byEpisode=videos.ToLookup(x=>x.Episode);
        var result=new List<NativeRepairItem>();
        var memberNames=new NativeLibraryQueue.ScheduleIndex(data,[]);
        foreach(var old in videos.Where(v=>v.Video.State is -2 or -4||v.Video.State==0&&NativeTrafficEdit.Allowed(v.Video))){
            ct.ThrowIfCancellationRequested();
            var v=old.Video;
            int ep=old.Episode;
            long membership=members.GetValueOrDefault(v.Aid);
            var exact=owners.Where(o=>o.Names.Usable&&o.Names.Exact(old.Name)).ToArray();
            var owner=exact.Length==1?exact[0]:owners.FirstOrDefault(x=>x.Collection==membership);
            string show=owner?.Row.Id??"";
            int subject=subjects.GetValueOrDefault(show);
            int season=0;
            long collection=owner?.Collection??0,original=0;
            string evidence="";
            string status=v.State==-4?"锁定":v.State==0?"限流":"退回";
            bool probe=false,missingLock=false;
            string Check(){
                if(ep<=0||owner==null||exact.Length>1)return "标题、季号、集号或本机名单归属不唯一";
                var names=owner.Names;
                var target=data.Seasons.SingleOrDefault(g=>g.Id==collection);
                bool generic=v.State==-2&&v.Reason.TrimEnd('。') is "退回仅自见 · 稿件中发现问题" or "退回仅自见";
                missingLock=target==null&&membership==0&&v.State==-4&&exact.Length==1&&
                    owners.Count(o=>o.Collection==collection)==1&&!manual.Contains(collection);
                probe=missingLock||generic||v.State==0||exact.Length==0||target!=null&&!names.Exact(target.Title);
                if(!allowed.Contains((show,subject,owner.Row.Season))||!calendar.TryGetValue(subject,out var entry)||
                    subjects.Count(x=>x.Value==subject)!=1||!names.Exact(entry.Name)&&!names.Exact(entry.Chinese))
                    return "Bangumi 身份、名单开关或暂停状态待核";
                season=db.WatchSeasonForReturn(owner.Row,entry);
                if(season<=0||!db.ReceptionRule(show,season).Includes(ep)||db.IsReviewBlocked(show,season,ep))
                    return "季号、接收范围或人工复核状态不符";
                if(probe&&!missingLock&&(target==null||membership!=collection||owners.Count(o=>o.Collection==collection)!=1||
                   !memberNames.MatchesHistory(db,owner.Row,target,names,v,ep)))
                    return "历史稿与当前唯一同集成员不符";
                if(!missingLock&&(target==null||target.State!=0||!probe&&!names.Exact(target.Title))||membership!=0&&membership!=collection||
                    data.Seasons.Any(g=>g.Id!=collection&&(names.Exact(g.Title)||names.Hint(g.Title)>=.82)))
                    return "当前合集缺失、异常、同名或原稿归属冲突";

                var issue=TraceRecovery(links,show,subject,collection,names,data,out var chain);
                if(issue.Length>0)return issue;
                if(chain.Any(id=>removed.Contains((id,v.Aid))))return "已手动移出或正在核对移出结果";
                var priorViews=history.Where(h=>h.Aid==v.Aid||h.Bvid==v.Bvid).ToArray();
                if(priorViews.Any(h=>h.Aid!=v.Aid||h.Bvid!=v.Bvid||h.Title!=v.Title||
                    h.Collection!=0&&(!chain.Contains(h.Collection)||!names.Exact(h.Name)&&
                        !(probe&&target!=null&&h.Collection==collection&&h.Name==target.Title))))
                    return "历史目录中的原稿身份、标题或归属冲突";
                var current=receipts.Where(p=>p.Aid==v.Aid||p.Bvid==v.Bvid).ToArray();
                if(current.Length>1||current.Any(p=>p.Uid!=uid||p.Aid!=v.Aid||p.Bvid!=v.Bvid||p.Title!=v.Title||
                    p.Episode!=ep||!chain.Contains(p.Collection)||p.Updated>=data.Captured))
                    return "原稿回执的身份、时间或集位冲突";
                if(receipts.Any(p=>p.Aid!=v.Aid&&(p.Title==v.Title||p.Episode==ep&&chain.Contains(p.Collection))))
                    return "同集已有其他回执或在途任务";
                var published=priorViews.FirstOrDefault(h=>h.State==0&&h.Collection>0);
                var receipt=current.SingleOrDefault();
                if(receipt!=null&&(receipt.Stage is "已公开入集并核序" or "等待排序" or "排序待核" or "入集待核"||
                    reviews.Any(r=>r.Passed&&r.Uid==uid&&r.Collection==receipt.Collection&&r.Episode==ep&&
                        r.Aid==v.Aid&&r.Bvid==v.Bvid&&r.Title==v.Title))){
                    evidence="同账号原稿公开回执";original=receipt.Collection;
                }else if(published!=null){
                    evidence="同账号完整历史目录已公开";original=published.Collection;
                }
                bool Same(Parsed x)=>members.GetValueOrDefault(x.Video.Aid)==collection||names.Exact(x.Name);
                var others=byEpisode[ep].Where(x=>x.Video.Aid!=v.Aid).ToArray();
                if(others.Any(x=>Same(x)&&x.Video.State==0))return "同集另有公开稿";
                if(others.Any(x=>Same(x)))return "同集另有审核中或非公开稿";
                if(others.Any(x=>names.Hint(x.Name)>=.82)||byEpisode[0].Any(x=>Same(x)||names.Hint(x.Name)>=.82))
                    return "另有相近标题或集号不明的稿件";
                if(string.IsNullOrWhiteSpace(v.Reason))return "平台未提供处理原因";
                if(!missingLock&&!generic&&v.State!=0&&!KnownReason(v))return "平台限制、权利问题或原因不明，须人工核对";
                if(probe&&(current.Length!=0||!priorViews.Any(h=>h.State==0&&h.Collection==collection&&
                    (missingLock?names.Exact(h.Name):h.Name==target?.Title))))
                    return "缺少当前同合集、同原稿历史公开证据或已存在本机回执";
                return evidence==""?"缺少同账号、同稿件、同合集曾公开的证据":"";
            }
            string blocked=Check();
            result.Add(new NativeRepairItem(uid,show,subject,season,collection,ep,v,original,evidence,
                (evidence.Length>0?"曾公开后":"")+status+(membership==0?" · 未入集":" · 仍在集内"),blocked)
                {MemberProbe=probe&&blocked=="",MissingLockProbe=missingLock&&blocked==""});
        }
        return result.ToArray();
    }
}

public sealed partial class Store {
    internal ReturnState[] RepairBindings(long uid){
        if(!MigrationTable("native_return"))return [];
        using var command=Cmd("SELECT show,old,subject,done,data FROM native_return WHERE uid=$0",uid);
        using var rows=command.ExecuteReader();
        var result=new List<ReturnState>();
        while(rows.Read()){
            var item=JsonSerializer.Deserialize<ReturnState>(rows.GetString(4));
            if(item?.Plan==null||item.Plan.Show!=rows.GetString(0)||item.Plan.OldId!=rows.GetInt64(1)||
                item.Plan.Subject!=rows.GetInt32(2)||item.Done!=rows.GetBoolean(3))
                throw new InvalidDataException("合集恢复记录与原绑定不一致。");
            result.Add(item);
        }
        return result.ToArray();
    }
}
