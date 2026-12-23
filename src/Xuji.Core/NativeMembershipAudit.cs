namespace Xuji.Core;

// A read-only account observation, never an upload receipt or permission to write.
internal sealed record NativeMembershipItem(long Uid,string ShowId,int Subject,long Collection,int Episode,
    DirectoryVideo Video,bool Member,string Action,string Blocked){
    internal bool Ready=>Uid>0&&Subject>0&&Collection>0&&Episode>0&&Blocked.Length==0&&Action is "补入并核序" or "核序";
}

internal static class NativeMembershipAudit {
    internal static NativeMembershipItem[] Plan(Store db,long uid,CreatorDirectory data){
        var complete=uid>0&&NativeRepairPlan.Complete(data);
        var shows=db.Shows().Where(s=>!Store.IsOfflineSample(s)).ToArray();
        var aliases=NativeAlias.Index(db);
        var approved=NativeAutoSlot.Preview(db,uid);
        var excluded=db.ManualSeasonExclusions(uid);
        var manual=db.ManualSeasonEdits(uid);
        var subjects=db.BoundSubjects();
        var subjectCounts=shows.Where(s=>subjects.ContainsKey(s.Id)).GroupBy(s=>subjects[s.Id])
            .ToDictionary(g=>g.Key,g=>g.Count());
        var pendingCollections=db.NativePosts(uid)
            .Where(p=>p.Stage is "入集待核" or "排序待核" or "传输中" or "提交待核")
            .Select(p=>p.Collection).ToHashSet();
        var names=shows.ToDictionary(s=>s.Id,s=>new NativeAlias.Names(s.Site,
            s.Season==""?null:aliases.GetValueOrDefault(s.Season)??[]));
        var primary=shows.ToDictionary(s=>s.Id,s=>new NativeAlias.Names(s.Site,null));
        // A malformed duplicate AID is blocked by Complete before these cached
        // observations can authorize anything; do not throw while reporting it.
        var videos=data.Videos.DistinctBy(v=>v.Aid).ToDictionary(v=>v.Aid);
        var stems=videos.ToDictionary(v=>v.Key,v=>ExistingOrder.Stem(v.Value.Title));
        var episodes=videos.ToDictionary(v=>v.Key,v=>ExistingOrder.Episode(v.Value.Title));
        var matches=new Dictionary<(string Show,long Aid),bool>();
        // Primary names remain occupied even when alias uniqueness made the
        // authorized matcher unusable. Disabled siblings cannot donate identity.
        bool Match(ShowRow s,DirectoryVideo v){
            var key=(s.Id,v.Aid);
            if(!matches.TryGetValue(key,out var match)){
                match=names[s.Id].Exact(stems[v.Aid])||primary[s.Id].Exact(stems[v.Aid]);
                matches[key]=match;
            }
            return match;
        }
        NativeMembershipItem Read(DirectoryVideo video){
            var candidates=shows.Where(s=>Match(s,video)).ToArray();
            var owner=candidates.Length==1?candidates[0]:null;
            var subject=owner==null?0:subjects.GetValueOrDefault(owner.Id);
            long collection=owner!=null&&long.TryParse(owner.Season,out var id)?id:0;
            var episode=episodes[video.Aid];
            var group=data.Seasons.FirstOrDefault(s=>s.Id==collection);
            bool member=group?.Members.Contains(video.Aid)==true;
            string Block(){
                if(!complete)return "账号完整目录缺失、重复或已过期";
                if(candidates.Length!=1)return candidates.Length==0?"番名或季号未知":"番名或季号对应多个番剧";
                if(subject<=0||subjectCounts.GetValueOrDefault(subject)!=1)return "Bangumi 绑定不唯一或缺失";
                if(collection<=0||group==null)return "缺少已绑定的目标合集";
                if(!approved.Contains((owner!.Id,subject,owner.Season)))return "不在当前账号上传授权名单";
                if(!names[owner.Id].Usable||!names[owner.Id].Exact(stems[video.Aid])||
                   !names[owner.Id].Exact(group.Title)||data.Seasons.Count(s=>names[owner.Id].Exact(s.Title))!=1)
                    return "别名、季号或合集名称不唯一";
                if(episode<=0||ExistingOrder.Special(video.Title)||ExistingOrder.Special(group.Title))return "集号不唯一或属于特殊篇目";
                if(video.State!=0)return "稿件尚未公开";
                if(group.State!=0)return "目标合集状态未通过";
                if(data.Seasons.Any(s=>s.Id!=collection&&s.Members.Contains(video.Aid)))return "稿件已有其他合集归属";
                if(excluded.Contains((collection,video.Aid)))return "用户已手动移出或正在核实";
                if(manual.Any(e=>e.Collection==collection))return "目标合集存在手动操作或已手动解散";
                if(data.Videos.Count(v=>Match(owner,v)&&episodes[v.Aid]==episode)!=1)return "同集存在多个账号稿件";
                if(data.Videos.Where(v=>Match(owner,v)&&episodes[v.Aid]>0)
                    .GroupBy(v=>episodes[v.Aid]).Any(g=>g.Count()>1))return "目标番剧存在同集多稿，核序待核";
                var rows=group.Members.Select(a=>videos[a]).ToArray();
                if(rows.Any(v=>v.State!=0||!names[owner.Id].Exact(stems[v.Aid])||
                    episodes[v.Aid]<=0||ExistingOrder.Special(v.Title))||
                    rows.Select(v=>episodes[v.Aid]).Distinct().Count()!=rows.Length)
                    return "目标合集成员身份、公开状态或集号待核";
                if(pendingCollections.Contains(collection))
                    return "目标合集存在未决写入";
                return "";
            }
            var blocked=Block();
            return new(uid,owner?.Id??"",subject,collection,episode,video,member,
                blocked.Length>0?"阻断":member?"核序":"补入并核序",blocked);
        }
        return data.Videos.Select(Read).ToArray();
    }
}
