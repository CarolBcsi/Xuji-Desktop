namespace Xuji.Core;

// A read-only account observation, never an upload receipt or permission to write.
internal sealed record NativeMembershipItem(long Uid,string ShowId,int Subject,long Collection,int Episode,
    DirectoryVideo Video,bool Member,string Action,string Blocked){
    internal bool Ready=>Uid>0&&Subject>0&&Collection>0&&Episode>0&&Blocked.Length==0&&Action is "补入并核序" or "核序";
    internal bool TitleReady=>Member&&(Ready||Uid>0&&Subject>0&&Collection>0&&Episode>0&&Action=="仅核展示名");
}

internal static class NativeMembershipAudit {
    // A section write can affect every member, even when the audit picked
    // another AID. Let the original receipt finish its own add/sort first.
    // Rejected or still-moderating receipts in a newer directory are not
    // member jobs. An older snapshot cannot release a newly accepted claim.
    internal static HashSet<long> ReceiptPriority(Store db,long uid,CreatorDirectory data){
        var live=data.Videos.Where(v=>v.State==0).Select(v=>v.Aid).ToHashSet();
        var posts=db.NativePosts(uid);
        var active=posts.Select(p=>p.Aid).ToHashSet();
        return posts.Where(p=>p.Stage is "入集待核" or "等待排序" or "排序待核"||
                p.Stage=="已受理"&&(live.Contains(p.Aid)||p.Updated>=data.Captured)).Select(p=>p.Collection)
            .Concat(db.NativeReviews(uid).Where(r=>r.PendingEdit!=null&&active.Contains(r.Aid)).Select(r=>r.Collection))
            .Concat(db.PendingHistoricalEdits(uid).Select(e=>e.Target.Collection)).ToHashSet();
    }
    internal static NativeMembershipItem[] Plan(Store db,long uid,CreatorDirectory data)=>
        PlanForWorkflow(db,uid,data,null);
    internal static NativeMembershipItem[] PlanForWorkflow(Store db,long uid,CreatorDirectory data,NativeAutoSlot? grant)=>
        InspectForWorkflow(db,uid,data,grant,out _);
    internal static NativeMembershipItem[] InspectForWorkflow(Store db,long uid,CreatorDirectory data,NativeAutoSlot? grant,
        out IReadOnlySet<long> restoredReceipts){
        var restored=new HashSet<long>();
        restoredReceipts=restored;
        var complete=uid>0&&NativeRepairPlan.Complete(data);
        var shows=db.Shows().Where(s=>!Store.IsOfflineSample(s)).ToArray();
        var aliases=NativeAlias.Index(db,data);
        var approved=grant is {Continuous:true}?NativePreparation.WorkflowOwners(db,uid,grant):NativeAutoSlot.Preview(db,uid);
        var excluded=db.ManualSeasonExclusions(uid);
        var manual=db.ManualSeasonEdits(uid);
        var subjects=db.BoundSubjects();
        var subjectCounts=shows.Where(s=>subjects.ContainsKey(s.Id)).GroupBy(s=>subjects[s.Id])
            .ToDictionary(g=>g.Key,g=>g.Count());
        var posts=db.NativePosts(uid);
        var byAid=posts.Where(p=>p.Aid>0).ToLookup(p=>p.Aid);
        var pendingCollections=posts
            .Where(p=>p.Stage is "入集待核" or "排序待核" or "传输中" or "提交待核")
            .Select(p=>p.Collection).ToHashSet();
        var names=shows.ToDictionary(s=>s.Id,s=>new NativeAlias.Names(s.Site,
            s.Season==""?null:aliases.GetValueOrDefault(s.Season)??[]));
        var links=db.RepairBindings(uid);
        var paths=new Dictionary<string,(string Issue,HashSet<long> Ids)>();
        if(links.Length!=0){
            var pendingEdits=db.NativeReviews(uid).Where(r=>r.PendingEdit!=null).Select(r=>r.Collection)
                .Concat(db.PendingHistoricalEdits(uid).Select(e=>e.Target.Collection)).ToHashSet();
            foreach(var show in shows.Where(x=>ArchiveCapture.Id(x.Season))){
                var id=long.Parse(show.Season);
                int subject=subjects.GetValueOrDefault(show.Id);
                if(!links.Any(x=>x.Plan.Show==show.Id||x.Plan.Subject==subject||x.Target==id))continue;
                var issue=NativeRepairPlan.TraceRecovery(links,show.Id,subject,id,names[show.Id],data,out var ids);
                if(issue.Length==0&&links.Any(x=>ids.Contains(x.Target)&&(x.Plan.Show!=show.Id||x.Plan.Subject!=subject)))
                    issue="历史恢复记录与当前归属冲突";
                if(issue.Length==0&&ids.Any(x=>x!=id&&(pendingCollections.Contains(x)||pendingEdits.Contains(x)||manual.Any(e=>e.Collection==x))))
                    issue="原合集有待核操作";
                paths[show.Id]=(issue,ids);
            }
        }
        var primary=shows.ToDictionary(s=>s.Id,s=>new NativeAlias.Names(s.Site,null));
        // A malformed duplicate AID is blocked by Complete before these cached
        // observations can authorize anything; do not throw while reporting it.
        var videos=data.Videos.DistinctBy(v=>v.Aid).ToDictionary(v=>v.Aid);
        var stems=videos.ToDictionary(v=>v.Key,v=>NativeAlias.Parse(ExistingOrder.Stem(v.Value.Title)));
        var episodes=videos.ToDictionary(v=>v.Key,v=>ExistingOrder.Episode(v.Value.Title));
        // Resolve each distinct title once. Keep primary titles occupied even
        // if a disabled sibling or another series makes an alias unusable.
        var byName=shows.SelectMany(s=>names[s.Id].Identities.Concat(primary[s.Id].Identities)
            .Distinct().Select(key=>(key,show:s))).ToLookup(pair=>pair.key,pair=>pair.show);
        var superseded=complete?db.HistoricalPredecessors(uid,data):[];
        var pendingReposts=db.PendingHistoricalReposts(uid).Select(x=>x.Aid).ToHashSet();
        var byEpisode=videos.Values.Where(v=>episodes[v.Aid]>0&&!superseded.Contains(v.Aid))
            .SelectMany(v=>byName[stems[v.Aid]].Select(owner=>(owner.Id,Episode:episodes[v.Aid])))
            .GroupBy(pair=>pair).ToDictionary(g=>g.Key,g=>g.Count());
        var duplicateShows=byEpisode.Where(p=>p.Value>1).Select(p=>p.Key.Id).ToHashSet();
        var seasonTitles=data.Seasons.Select(s=>NativeAlias.Parse(s.Title)).ToArray();
        var groups=data.Seasons.DistinctBy(s=>s.Id).ToDictionary(s=>s.Id);
        var members=data.Seasons.SelectMany(s=>s.Members.Select(a=>(a,s.Id))).ToLookup(p=>p.a,p=>p.Id);
        NativeMembershipItem Read(DirectoryVideo video){
            var candidates=byName[stems[video.Aid]].ToArray();
            var owner=candidates.Length==1?candidates[0]:null;
            var subject=owner==null?0:subjects.GetValueOrDefault(owner.Id);
            long collection=owner!=null&&long.TryParse(owner.Season,out var id)?id:0;
            var episode=episodes[video.Aid];
            var group=groups.GetValueOrDefault(collection);
            bool member=group?.Members.Contains(video.Aid)==true;
            bool titleOnly=false;
            string Block(){
                if(!complete)return "账号完整目录缺失、重复或已过期";
                if(candidates.Length!=1)return candidates.Length==0?"番名或季号未知":"番名或季号对应多个番剧";
                if(subject<=0||subjectCounts.GetValueOrDefault(subject)!=1)return "Bangumi 绑定不唯一或缺失";
                if(collection<=0||group==null)return "缺少已绑定的目标合集";
                if(!approved.Contains((owner!.Id,subject,owner.Season)))return "不在当前账号上传授权名单";
                if(!names[owner.Id].Usable||!names[owner.Id].Exact(stems[video.Aid])||
                   !names[owner.Id].Exact(group.Title)||seasonTitles.Count(names[owner.Id].Exact)!=1)
                    return "别名、季号或合集名称不唯一";
                if(episode<=0||ExistingOrder.Special(video.Title)||ExistingOrder.Special(group.Title))return "集号不唯一或属于特殊篇目";
                var prior=paths.GetValueOrDefault(owner.Id);
                if(prior.Issue is {Length:>0})return prior.Issue;
                if(prior.Ids!=null&&prior.Ids.Any(id=>excluded.Contains((id,video.Aid))))
                    return "用户已手动移出或正在核实";
                if(byAid[video.Aid].Any(p=>p.Collection!=collection)){
                    // A title match alone cannot move a receipt between seasons.
                    if(byAid[video.Aid].Take(2).ToArray() is not [var receipt]||prior.Ids==null||
                       !prior.Ids.Contains(receipt.Collection)||receipt.Episode!=episode||receipt.Bvid!=video.Bvid||
                       receipt.Title!=video.Title||receipt.Updated>=data.Captured||
                       receipt.Stage is not ("已公开入集并核序" or "已受理" or "已手动加入"))
                        return "回执与目标合集或集号不一致";
                    restored.Add(video.Aid);
                }
                if(video.State!=0)return "稿件尚未公开";
                if(pendingReposts.Contains(video.Aid))return "补档新稿等待独立核对视频编号";
                if(group.State!=0)return "目标合集状态未通过";
                if(members[video.Aid].Any(id=>id!=collection))return "稿件已有其他合集归属";
                if(excluded.Contains((collection,video.Aid)))return "用户已手动移出或正在核实";
                if(manual.Any(e=>e.Collection==collection))return "目标合集存在手动操作或已手动解散";
                if(byEpisode.GetValueOrDefault((owner.Id,episode))!=1)return "同集存在多个账号稿件";
                if(duplicateShows.Contains(owner.Id))return "目标番剧存在同集多稿，核序待核";
                var rows=group.Members.Select(a=>videos[a]).ToArray();
                if(rows.Any(v=>v.State!=0||episodes[v.Aid]<=0||ExistingOrder.Special(v.Title))||
                    rows.Select(v=>episodes[v.Aid]).Distinct().Count()!=rows.Length)
                    return "目标合集成员身份、公开状态或集号待核";
                if(pendingCollections.Contains(collection))
                    return "目标合集存在未决写入";
                // A legacy bilingual stem on a different, untouched member cannot
                // authorize adding or sorting anything. Only the target must match
                // exactly for a caption correction, with all member IDs re-read.
                var unknown=rows.Where(v=>!names[owner.Id].Exact(stems[v.Aid])).ToArray();
                if(unknown.Length>0){
                    titleOnly=member&&unknown.All(v=>v.Aid!=video.Aid&&!byName[stems[v.Aid]].Any());
                    return "目标合集成员身份、公开状态或集号待核";
                }
                return "";
            }
            var blocked=Block();
            return new(uid,owner?.Id??"",subject,collection,episode,video,member,
                titleOnly?"仅核展示名":blocked.Length>0?"阻断":member?"核序":"补入并核序",blocked);
        }
        return data.Videos.Select(Read).ToArray();
    }
}
