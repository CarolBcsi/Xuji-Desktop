namespace Xuji.Core;

// The row carries the exact selection the operator saw. Re-read it before
// committing a change so a later decision for the same episode cannot be reset.
public sealed record PostingHold(string ShowId,string Title,long Collection,int Episode,long Aid,string Reason){
    public bool NeedsNewSource=>Review?.Action==NativeReview.SexualHold;
    public bool SeriesEnabled {get;internal init;}
    internal int Subject {get;init;}
    internal NativeReview? Review {get;init;}
    internal NativeSeriesHold? Series {get;init;}
}

public sealed partial class Store {
    public PostingHold[] PostingHolds(long uid){
        if(uid<=0)return [];
        var rows=new List<PostingHold>();
        var shows=Shows().ToLookup(x=>x.Season);
        var subjects=NativeSubjectsFor(uid);
        var posts=NativePosts(uid).Where(p=>p.Aid>0).ToLookup(p=>p.Aid);
        foreach(var hold in NativeSeriesHolds(uid)){
            rows.Add(new(hold.Show,hold.Title,hold.Collection,0,0,hold.Reason){Series=hold,Subject=hold.Subject});
        }
        foreach(var row in NativeReviews(uid)){
            if(row.Uid!=uid||row.Action is not (NativeReview.Stop or NativeReview.SexualHold)||
               posts[row.Aid].ToArray() is not [var post]||post.Collection!=row.Collection||post.Episode!=row.Episode||
               post.Title!=row.Title||post.Bvid!=row.Bvid)continue;
            var owners=shows[row.Collection.ToString()].ToArray();
            var owner=owners.Length==1?owners[0]:null;
            string title=owner?.Site??row.Title;
            string reason=row.Action==NativeReview.SexualHold?"涉色情退回，须更换原片":
                PostedParts(post).Count>0?"分 P 投稿退回":"最长版单独投稿后仍退回";
            var id=owner?.Id??"";
            rows.Add(new(id,title,row.Collection,row.Episode,row.Aid,reason){
                SeriesEnabled=owner?.Upload==true,Subject=subjects.GetValueOrDefault(id),Review=row});
        }
        return rows.ToArray();
    }

    void RequirePostingHold(long uid,PostingHold item,CreatorDirectory directory){
        if(uid<=0||!NativeRepairPlan.Complete(directory))
            throw new InvalidDataException("请先同步当前账号，核对稿件和合集。");
        if(!PostingHolds(uid).Contains(item)||item.ShowId.Length==0||item.Subject<=0||
            Shows().Where(s=>s.Season==item.Collection.ToString()).ToArray() is not [var show]||
            show.Id!=item.ShowId||!show.Download||!show.Tracking||NativeSubjectsFor(uid).GetValueOrDefault(show.Id)!=item.Subject||
            IsShowRemoved(show.Id)||MigrationExcluded(show.Id))
            throw new InvalidDataException("名单、回执或 Bangumi 关联已变化，请核对追踪与下载开关。");
        if(directory.Seasons.All(s=>s.Id!=item.Collection))
            throw new InvalidDataException("当前账号缺少对应合集，请先同步并核对合集。");
        if(item.Series!=null)return;
        if(item.Review is not {} prior||prior.Uid!=uid||prior.Aid!=item.Aid||prior.Collection!=item.Collection||
           prior.Episode!=item.Episode||prior.Episode<=0||NativeReview.PlatformHold(prior.Reason)||
           NativePosts(uid).SingleOrDefault(p=>p.Aid==item.Aid) is not {} post||
           post.Updated>directory.Captured||directory.Videos.SingleOrDefault(v=>v.Aid==item.Aid) is not {State:-2} video||
           video.Bvid!=prior.Bvid||video.Title!=prior.Title||video.Reason!=prior.Reason||
           directory.Seasons.Any(s=>s.Members.Contains(prior.Aid)))
            throw new InvalidDataException("当前回执未确认退回，或原稿仍在合集中。请同步后再核对。");
        var related=NativeReviews(uid).Where(x=>x.Collection==prior.Collection&&x.Episode==prior.Episode).ToArray();
        if(directory.Videos.Any(v=>(v.Title==prior.Title||related.Any(x=>x.Aid==v.Aid||x.Bvid==v.Bvid))&&
            (v.State!=-2||NativeReview.PlatformHold(v.Reason)||directory.Seasons.Any(s=>s.Members.Contains(v.Aid))||
             !related.Any(r=>r.Aid==v.Aid&&r.Bvid==v.Bvid&&r.Title==v.Title))))
            throw new InvalidDataException("同集另有公开、在审或无法确认的稿件，请先核对，避免重复投稿。");
    }

    public async Task<string> CheckPostingHoldAsync(long uid,PostingHold item,CreatorDirectory directory,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        RequirePostingHold(uid,item,directory);
        if(item.Review is not {} row)throw new InvalidDataException("请选择要核对原片的单集。");
        var source=await ChangedEpisodeSourceAsync(row,ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if(item.NeedsNewSource&&!source.Changed)throw new InvalidDataException("这集须先换掉旧原片，再重新核对。");
        RequirePostingHold(uid,item,directory);
        return (source.Changed?"已识别新原片":"原片未变，可沿用")+" · 已通过 1080p 检查 · "+source.File;
    }

    public async Task<string> ResumePostingHoldAsync(long uid,PostingHold item,CreatorDirectory directory,CancellationToken ct,EpisodeSplit? split=null){
        ct.ThrowIfCancellationRequested();
        split?.Validate();
        RequirePostingHold(uid,item,directory);
        if(item.Series is {} series){
            int episodes=ResumeSeriesUpload(uid,series,directory,split,ct);
            string recipe=split==null?"使用原流程":$"当前 {episodes} 集按每 {split.Minutes} 分钟 {split.Seconds} 秒一 P 分段";
            return $"已恢复整部上传，{recipe}，每集单独成稿。单集停投保持不变，重新启动全流程后生效。";
        }
        if(item.Review is not {} row)throw new InvalidDataException("请重新选择停投的单集。");
        var source=await ChangedEpisodeSourceAsync(row,ct).ConfigureAwait(false);
        if(item.NeedsNewSource&&!source.Changed)throw new InvalidDataException("请先替换这集的原片。");
        var restored=row with{Attempt=-1,Passed=false,Action=NativeReview.ReplacedAction,RestartAid=row.Aid,
            BeforeRestart=row with{BeforeRestart=null},Split=split,PartList=null,
            Input=new(source.File,0,0,source.Digest),Output="",Digest="",Edit=null};
        if(!restored.CanEdit||!AutomaticReview(restored,directory))
            throw new InvalidDataException("当前稿件状态不允许恢复，请同步并检查平台回执。");
        Atomic(()=>{
            ct.ThrowIfCancellationRequested();
            RequirePostingHold(uid,item,directory);
            WriteReview(restored);
            Event("NATIVE_EPISODE_RESUMED",$"{item.Collection} E{item.Episode} · "+(source.Changed?"换片恢复":"沿用原片恢复"));
            return true;
        });
        var mode=split==null?"快速版":$"每 {split.Minutes} 分钟一 P，合为一个稿件";
        return $"已恢复第 {item.Episode} 集，{mode}。"+(item.SeriesEnabled?"重新启动全流程后生效。":"整部仍未开启上传，请单独恢复整部。");
    }
}
