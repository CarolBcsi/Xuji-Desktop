namespace Xuji.Core;

public sealed partial class Store {
    // The full-flow picker may only select a managed, receipted revision for
    // the current account. Loose titles, manual edits and a missing original
    // without an explicit takedown record do not qualify.
    internal static bool AutomaticReview(NativeReview row,CreatorDirectory directory){
        // Permission/lock wording is not itself a terminal decision. A row
        // already classified as First/Second/Repair remains eligible for the
        // history-based resubmission path; the platform status is rechecked
        // below against the exact post identity and state.
        if(!row.CanEdit||NativeReview.SubmissionForbidden(row.Reason)||
            row.Action!=NativeReview.ReplacedAction&&NativeReview.SexualReason(row.Reason,row.HadPublicReceipt))return false;
        var matching=directory.Videos.Where(v=>v.Aid==row.Aid||v.Bvid==row.Bvid).Take(2).ToArray();
        if(matching.Length==0)return (row.Action!=NativeReview.ReplacedAction||row.RestoredRemoval)&&
            row.Reason==NativeReview.ConfirmedRemoval&&!row.Restricted&&
            !directory.Videos.Any(v=>v.Title==row.Title)&&!directory.Seasons.Any(s=>s.Members.Contains(row.Aid));
        if(row.RemovedSource!=null)return false;
        if(matching is not [var original]||original.Aid!=row.Aid||original.Title!=row.Title||
           original.Bvid!=row.Bvid||row.Observe(original.State,original.Reason)!=row)return false;
        if(row.Restricted)return NativeReview.TrafficAffected(original.State,original.Reason);
        if(original.State is not (-2 or -4))return false;
        // A rejected or locked predecessor can still be listed in its own
        // collection. Never accept ambiguous ownership or a foreign member.
        var owners=directory.Seasons.Where(s=>s.Members.Contains(row.Aid)).ToArray();
        return owners.Length==0||owners is [var own]&&own.Id==row.Collection&&own.Complete&&
            own.Members.Count(a=>a==row.Aid)==1&&own.Count==own.Members.Length;
    }
    internal IReadOnlySet<(long Collection,int Episode)> ReviewScope(long user,NativeAutoSlot permit,
        CreatorDirectory directory,bool includeRestricted){
        var live=NativePosts(user).Where(x=>x.Aid>0&&permit.CoversEpisode(x.Collection,x.Episode))
            .Select(x=>(x.Aid,x.Bvid,x.Title,x.Collection,x.Episode)).ToHashSet();
        return NativeReviews(user).Where(r=>live.Contains((r.Aid,r.Bvid,r.Title,r.Collection,r.Episode))&&
            permit.AllowsReview(r)&&(includeRestricted||!r.Restricted)&&!NativeReview.SubmissionForbidden(r.Reason)&&
            AutomaticReview(r,directory)&&RevisionPreparationCurrent(r))
            .Select(r=>(r.Collection,r.Episode)).ToHashSet();
    }
    internal CreatorQueueItem? ManagedRevision(long user,NativeAutoSlot permit,CreatorDirectory directory)=>
        ManagedRevisions(user,permit,directory).FirstOrDefault();

    internal CreatorQueueItem[] ManagedRevisions(long user,NativeAutoSlot permit,CreatorDirectory directory,
        Dictionary<(long Collection,int Episode),string>? reasons=null,IReadOnlySet<long>? onlyAids=null){
        var result=new List<CreatorQueueItem>();
        var posts=NativePosts(user).Where(p=>p.Aid>0).ToLookup(p=>p.Aid);
        var owners=Shows().Where(s=>s.Season!="").ToLookup(s=>s.Season);
        var blocks=ReviewBlocks().ToLookup(h=>h.Show);
        var aliases=NativeAlias.Index(this,directory);
        var protectedAids=ProtectedForCleanup(user);
        var pendingReposts=PendingHistoricalReposts(user).Select(p=>p.Aid).ToHashSet();
        int serial=0;
        foreach(var row in NativeReviews(user).Where(r=>onlyAids==null||onlyAids.Contains(r.Aid))
                   .OrderBy(r=>r.Collection).ThenBy(r=>r.Episode)){
            var post=posts[row.Aid].SingleOrDefault();
            if(post==null||post.Bvid!=row.Bvid||post.Title!=row.Title||post.Collection!=row.Collection||
                post.Episode!=row.Episode||row.Uid!=user||!row.CanSubmitRevision)continue;
            void Skip(string why){if(reasons!=null)reasons[(row.Collection,row.Episode)]=why;}
            if(pendingReposts.Contains(row.Aid)){Skip("历史补档已受理，等待独立核实新稿视频编号。");continue;}
            if(NativeReview.SubmissionForbidden(row.Reason)){Skip("平台明确限制投稿或权利投诉，保留原记录。");continue;}
            if(!permit.AllowsReview(row)){Skip("该番已停投或不在本次授权名单内。");continue;}
            if(!CurrentRevisionMode(row)){Skip("投稿方式已变化，等待按当前名单重新核对原稿。");continue;}
            if(protectedAids.Contains(row.Aid)){Skip("已手工指定保留原稿。");continue;}
            if(!AutomaticReview(row,directory)){Skip("当前稿件状态、身份或合集归属已变化，等待定点回读。");continue;}
            if(row.Output==""){Skip($"待出片 · {(row.SeriesRound!=null?row.Summary:row.Action)}");continue;}
            if(row.Digest.Length!=64||row.Input?.Digest is not {Length:64}||
               row.Split==null&&!IsManagedRevisionFile(row,row.Output)||
               !File.Exists(row.Output)||!File.Exists(row.Input.File)){Skip("缺少本集成片、原片或对应指纹。");continue;}
            EpisodePart[]? parts;
            try{parts=ReviewParts(row);}catch(InvalidDataException){Skip("分 P 成片凭据不完整。");continue;}
            var collection=row.Collection.ToString();
            if(owners[collection].ToArray() is not [var show]||blocks[show.Id].Any(h=>h.Episode==0||h.Episode==row.Episode)){
                Skip("合集绑定不唯一或本集已停投。");continue;
            }
            if(row.SubmittedTitle.Length>80){Skip("字幕标识更新后标题超过 80 字符。");continue;}
            var item=new CreatorQueueItem(900000000+serial++,collection,show.Site,row.Episode,row.SubmittedTitle,row.Output,
                "done","pending",false,false,false,false,null,true){Revision=row,Parts=parts};
            if(!permit.Includes(item)){Skip("本集暂缓，等待下一次定点重试。");continue;}
            var check=RevisionDirectory(user,directory,row.Collection,row);
            var plan=CreatorDirectoryPlan.Evaluate(check,item,aliases:aliases.GetValueOrDefault(collection)??[]);
            if(plan.Action!="已匹配"){Skip(plan.Action+" · "+plan.Message);continue;}
            result.Add(item);
        }
        return result.ToArray();
    }

    // Only managed revisions may replace an occupied slot. Ordinary candidates
    // have already passed CreatorSelection; do not pass a revision through the
    // generic "any receipt means duplicate" filter a second time.
    internal static (CreatorQueueIndex Index,CreatorPick Pick) MergeRevisions(CreatorQueueIndex index,
        CreatorPick ordinary, CreatorQueueItem[] revisions, PriorityMode mode,bool ascending,
        IReadOnlyDictionary<string,int> order,IReadOnlySet<string> removed,UploadPriorityOrder? priorityTarget=null){
        if(revisions.Length==0)return (index,ordinary);
        static string Key(CreatorQueueItem item)=>item.Collection+"/"+item.Episode;
        var keys=revisions.Select(Key).ToHashSet();
        var items=index.Items.Where(i=>!keys.Contains(Key(i))).Concat(revisions).ToArray();
        var sequence=ordinary.Choices.Concat(ordinary.ParkedChoices).Where(i=>!keys.Contains(Key(i)))
            .Concat(revisions.OrderBy(i=>ascending?i.Episode:-i.Episode)).ToArray();
        string Kind(CreatorQueueItem i)=>i.Revision!=null?"补档":ordinary.KindsByIndex.GetValueOrDefault(i.Index,ordinary.Kind);
        int Rank(CreatorQueueItem i)=>DispatchSettings.Rank(mode,Kind(i));
        var sorted=sequence.OrderBy(i=>priorityTarget?.Rank(i)??int.MaxValue)
            .ThenBy(i=>order.GetValueOrDefault(Key(i),int.MaxValue)).ThenBy(Rank).ToArray();
        var choices=sorted.Where(i=>!removed.Contains(Key(i))).ToArray();
        var parked=sorted.Where(i=>removed.Contains(Key(i))).ToArray();
        var next=choices.FirstOrDefault();
        var reasons=new Dictionary<int,string>(ordinary.PriorityReasonsByIndex);
        foreach(var item in revisions)reasons[item.Index]="补档 · "+item.Revision!.Action;
        return (new(items),ordinary with{Choices=choices,ParkedChoices=parked,Next=next,Eligible=choices.Length,
            Kind=next==null?"":Kind(next),PriorityReasonsByIndex=reasons,
            Basis=next?.Revision!=null?reasons[next.Index]+" · 核对原稿与成片指纹":ordinary.Basis});
    }
}
