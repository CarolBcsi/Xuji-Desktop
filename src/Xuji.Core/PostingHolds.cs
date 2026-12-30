namespace Xuji.Core;

// The row carries the exact selection the operator saw. Re-read it before
// committing a change so a later decision for the same episode cannot be reset.
public sealed record PostingHold(string ShowId,string Title,long Collection,int Episode,long Aid,string Reason){
    public bool FinalStop=>Series?.Final==true;
    public bool RemovedOriginal=>Review?.RemovedOriginal==true;
    public bool NeedsNewSource=>RemovedOriginal||Review?.Action==NativeReview.SexualHold;
    public bool RequiresManualCheck=>Review?.Action==NativeReview.SexualHold;
    public string AffectedVersion {get;internal init;}="";
    public string ReviewResult {get;internal init;}="";
    public string CheckBlock {get;internal init;}="";
    internal NativePost? Receipt {get;init;}
    internal SeriesSplitSetting? Policy {get;init;}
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
        var reviews=NativeReviews(uid);
        var policies=ReadSeriesSplitSettings(uid,true).ToDictionary(p=>p.Collection);
        var seriesHolds=NativeSeriesHolds(uid);
        var final=seriesHolds.Where(h=>h.Final).Select(h=>h.Collection).ToHashSet();
        foreach(var hold in seriesHolds){
            if(hold.Final){
                rows.Add(new(hold.Show,hold.Title,hold.Collection,0,0,hold.Reason){
                    Series=hold,Subject=hold.Subject,Policy=policies.GetValueOrDefault(hold.Collection),
                    CheckBlock="仅可在“停投与恢复”中单独解除最终停投，不可直接恢复投稿。"});
                continue;
            }
            var counted=AutoStopEpisodes(hold);
            var published=reviews.Where(r=>r.Uid==uid&&r.Collection==hold.Collection&&counted.Contains(r.Episode)&&
                r.HadPublicReceipt&&posts[r.Aid].Any(p=>ReceiptIdentityMatches(p,r))).Select(r=>r.Episode).Distinct().Order().ToArray();
            var message=published.Length==0?hold.Reason:
                $"原停投记录中的第 {string.Join("、",published)} 集曾公开，不计初审终局。仍保留停投，请核对开关、分 P 授权和平台限制。";
            rows.Add(new(hold.Show,hold.Title,hold.Collection,0,0,message){
                Series=hold,Subject=hold.Subject,Policy=policies.GetValueOrDefault(hold.Collection)});
        }
        foreach(var row in reviews){
            if(row.Uid!=uid||!row.RemovedOriginal&&row.Action is not (NativeReview.Stop or NativeReview.SexualHold)||
               posts[row.Aid].ToArray() is not [var post]||post.Collection!=row.Collection||post.Episode!=row.Episode||
               post.Title!=row.Title||post.Bvid!=row.Bvid)continue;
            if(row.Action==NativeReview.Stop&&row.PendingEdit==null&&row.SeriesRound==null&&
               !NativeReview.SexualReason(row.Reason,row.HadPublicReceipt)&&!NativeReview.PlatformHold(row.Reason)&&
               !NativeReview.SubmissionForbidden(row.Reason)&&SupersededBySeries(post,row))continue;
            var owners=shows[row.Collection.ToString()].ToArray();
            var owner=owners.Length==1?owners[0]:null;
            string title=owner?.Site??row.Title;
            var manifest=PartMembershipManifest(post);
            string reason=row.RemovedOriginal?(owner?.Upload==true?"原稿已移除，可核对替换原片":"投稿已关闭，原稿已移除"):
                row.Action==NativeReview.SexualHold?"涉色情退回，须更换原片":
                manifest!=null?"分 P 投稿退回":"最长版单独投稿后仍退回";
            var id=owner?.Id??"";
            var policy=policies.GetValueOrDefault(row.Collection);
            var subject=subjects.GetValueOrDefault(id);
            string block=final.Contains(row.Collection)?"整部已最终停投。解除最终停投后仍需单独核对本集。":
                row.PendingEdit!=null?"原稿编辑待核，请先核对平台回执。":
                manifest==""?"原分 P 稿涉及多集或清单不全，不能按单集恢复。":
                NativeReview.PlatformHold(row.Reason)&&!row.MayCheckLockedSource||NativeReview.SubmissionForbidden(row.Reason)?
                    "原稿有平台限制，请先核对审核结果。":
                policy!=null&&(policy.Show!=id||policy.Subject!=subject)?"整部分 P 名单与当前作品绑定不符，请重新核对。":
                row.SeriesRound is {} round&&(round.Show!=id||round.Subject!=subject||PriorSeriesParts(post,row)==null)?
                    "分 P 归属或原稿视频编号待核，未解除停投。":
                row.SeriesChoice&&row.SeriesRound==null&&row.Attempt>=0?"整部分 P 回执待核，未解除停投。":"";
            var affected=row.Attempt<0&&row.BeforeRestart is {} before?before:row;
            string version=affected.SeriesRound is {} submitted?"分 P · "+NativeSeriesRound.LevelName(submitted.Level):
                affected.SeriesChoice||manifest!=null?"分 P · 档位待核":
                affected.Attempt switch{0=>affected.HadPublicReceipt?"基础版 · 曾公开":"基础版",
                    1=>"第一档加长",2=>"第二档加长",3=>"旧版最长档",_=>"原稿版本待核"};
            string result=row.RemovedOriginal?"原稿已移除":NativeReview.RightsComplaint(row.Reason)?"权利投诉":
                row.Action==NativeReview.SexualHold?row.Reason.Contains("色情")?"涉色情退回":
                    row.Reason.Contains("露点")?"露点退回":"内容限制退回":
                NativeReview.SubmissionForbidden(row.Reason)?"平台限制":"审核退回";
            rows.Add(new(id,title,row.Collection,row.Episode,row.Aid,reason){
                SeriesEnabled=owner?.Upload==true,Subject=subject,Review=row,Receipt=post,Policy=policy,
                AffectedVersion=version,ReviewResult=result,CheckBlock=block});
        }
        return rows.ToArray();
    }

    RemovedSourceReceipt? RequirePostingHold(long uid,PostingHold item,CreatorDirectory directory,MosaicRemoval? deletion=null){
        if(uid<=0||!NativeRepairPlan.Complete(directory))
            throw new InvalidDataException("请先同步当前账号，核对稿件和合集。");
        if(item.FinalStop||FinalSeriesBlocked(uid,item.ShowId,item.Subject,item.Collection))
            throw new InvalidDataException("整部已最终停投。请在“停投与恢复”查看原因，不能直接开启投稿或指定单集。");
        if(!PostingHolds(uid).Contains(item)||item.ShowId.Length==0||item.Subject<=0||
            Shows().Where(s=>s.Season==item.Collection.ToString()).ToArray() is not [var show]||
            show.Id!=item.ShowId||!show.Download||!show.Tracking||NativeSubjectsFor(uid).GetValueOrDefault(show.Id)!=item.Subject||
            IsShowRemoved(show.Id)||MigrationExcluded(show.Id))
            throw new InvalidDataException("名单、回执或 Bangumi 关联已变化，请核对追踪与下载开关。");
        if(directory.Seasons.All(s=>s.Id!=item.Collection))
            throw new InvalidDataException("当前账号缺少对应合集，请先同步并核对合集。");
        if(item.Series!=null)return null;
        if(item.CheckBlock.Length!=0)throw new InvalidDataException(item.CheckBlock);
        if(item.Review is not {} prior||prior.Uid!=uid||prior.Aid!=item.Aid||prior.Collection!=item.Collection||
           prior.Episode!=item.Episode||prior.Episode<=0||NativeReview.PlatformHold(prior.Reason)&&!prior.MayCheckLockedSource||
           NativeReview.SubmissionForbidden(prior.Reason)||
           NativePosts(uid).SingleOrDefault(p=>p.Aid==item.Aid) is not {} post||
           post.Updated>directory.Captured)throw new InvalidDataException("当前账号回执已变化，请同步稿件后再核对。");
        if(deletion!=null){
            if(!ReviewedRemovalAllowed(item,directory,deletion))
                throw new InvalidDataException("旧分 P 删除凭据已变化或不适用于本集，仍保留停投。");
            return null;
        }
        if(prior.RemovedOriginal){
            if(!show.Upload)throw new InvalidDataException("这部作品的投稿开关已关闭。换源不会开启投稿，请先在“我的追番”中明确开启。");
            if(!NativeAutoSlot.Preview(this,uid).Contains((show.Id,item.Subject,show.Season))||SeriesUploadHeld(show.Id)||
               BangumiEntries().SingleOrDefault(x=>x.Id==item.Subject) is not {} entry||
               LocalOrdinal(show,entry) is not (>0 and var season)||IsReviewBlocked(show.Id,season,item.Episode)||
               !ReceptionRule(show.Id,season).Includes(item.Episode))
                throw new InvalidDataException("当前季集不在本账号的可投稿范围内，请核对暂停状态和分集设置。");
            if(!RestartReceipt(post,prior)||!AutomaticReview(prior,directory)||ProtectedForCleanup(uid).Contains(post.Aid)||
               NativePosts(uid).Any(p=>p!=post&&(p.Title==post.Title||p.Collection==post.Collection&&p.Episode==post.Episode)))
                throw new InvalidDataException("原稿仍可见、同集另有稿件或回执不完整，不恢复投稿。");
            var aliases=NativeAlias.For(this,show.Season,directory);
            var expected=MediaLibraryPaths.EpisodePath(MediaLibraryPaths.Read().Output,
                string.IsNullOrWhiteSpace(show.Local)?show.Site:show.Local,item.Episode);
            var proposed=new CreatorQueueItem(0,show.Season,show.Site,item.Episode,prior.Title,expected,
                "done","pending",false,false,false,false,null,true);
            if(!new NativeAlias.Names(show.Site,aliases).Exact(NativeOrder.Labels.Replace(prior.Title,""))||
               CreatorDirectoryPlan.Evaluate(directory,proposed,aliases:aliases).Action!="已匹配")
                throw new InvalidDataException("合集、番名或集号不唯一，或已有同集在审或公开，未恢复投稿。");
            return new(show.Id,item.Subject,season,post.Sha256);
        }
        var owners=directory.Seasons.Where(s=>s.Members.Contains(prior.Aid)).ToArray();
        if(directory.Videos.Where(v=>v.Aid==item.Aid||v.Bvid==prior.Bvid).ToArray() is not [var video]||
           video.Aid!=item.Aid||video.Bvid!=prior.Bvid||video.Title!=prior.Title||!prior.SameHeldReturn(video.State,video.Reason)||
           owners.Length!=0&&(prior.Action!=NativeReview.SexualHold||owners is not [{Complete:true,State:0} own]||
               own.Id!=prior.Collection||own.Count!=own.Members.Length||own.Members.Count(a=>a==prior.Aid)!=1))
            throw new InvalidDataException("当前回执未确认退回或锁定，或原稿的合集归属不符。请同步后再核对。");
        var related=NativeReviews(uid).Where(x=>x.Collection==prior.Collection&&x.Episode==prior.Episode).ToArray();
        var names=prior.Action==NativeReview.SexualHold?new NativeAlias.Names(show.Site,NativeAlias.For(this,show.Season,directory)):null;
        if(directory.Videos.Any(v=>v.Aid!=prior.Aid&&(v.Title==prior.Title||related.Any(x=>x.Aid==v.Aid||x.Bvid==v.Bvid)||
            names!=null&&ExistingOrder.Episode(v.Title)==prior.Episode&&names.Exact(ExistingOrder.Stem(v.Title)))&&
            (v.State!=-2||NativeReview.PlatformHold(v.Reason)||NativeReview.SubmissionForbidden(v.Reason)||directory.Seasons.Any(s=>s.Members.Contains(v.Aid))||
             !related.Any(r=>r.Aid==v.Aid&&r.Bvid==v.Bvid&&r.Title==v.Title))))
            throw new InvalidDataException("同集另有公开、在审或无法确认的稿件，请先核对，避免重复投稿。");
        return null;
    }

    string SourceVersion(long uid,PostingHold item,(string File,string Digest,bool Changed) source,CreatorDirectory directory,MosaicRemoval? deletion=null)=>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(
            new{uid,item.ShowId,item.Subject,item.Collection,item.Episode,item.Aid,item.SeriesEnabled,
                heldState=item.RequiresManualCheck?deletion!=null?-100:directory.Videos.Single(v=>v.Aid==item.Aid).State:0,
                choice=item.Review?.Reviewed is {} approved?EpisodePostingMode(uid,item.ShowId,item.Subject,
                    approved.Season,item.Collection,item.Episode)?.Token:null,
                item.Receipt,item.Review,item.Policy,token=item.Policy?.Token,source.File,source.Digest,source.Changed})));
    // Compatibility for callers that only receive a message from Check.
    // UI and MCP pass the inspection version explicitly across Store instances.
    string? checkedReplacement;
    public async Task<string> CheckPostingHoldAsync(long uid,PostingHold item,CreatorDirectory directory,CancellationToken ct){
        Interlocked.Exchange(ref checkedReplacement,null);
        var result=await InspectPostingHoldAsync(uid,item,directory,ct).ConfigureAwait(false);
        if(item.RequiresManualCheck)Interlocked.Exchange(ref checkedReplacement,result.Version);
        return result.Message;
    }
    internal async Task<(string Message,string Version,bool Changed)> InspectPostingHoldAsync(
        long uid,PostingHold item,CreatorDirectory directory,CancellationToken ct,MosaicRemoval? deletion=null){
        ct.ThrowIfCancellationRequested();
        RequirePostingHold(uid,item,directory,deletion);
        if(item.Review is not {} row)throw new InvalidDataException("请选择要核对原片的单集。");
        var source=await ChangedEpisodeSourceAsync(row,ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if(item.NeedsNewSource&&!source.Changed)throw new InvalidDataException("这集须先换掉旧原片，再重新核对。");
        RequirePostingHold(uid,item,directory,deletion);
        var message=(item.RemovedOriginal?"已核对替换原片，保留原投稿回执":source.Changed?"已识别新原片":"原片未变，可沿用")+" · 已通过 1080p 检查 · "+source.File;
        return (message,SourceVersion(uid,item,source,directory,deletion),source.Changed);
    }

    public Task<string> ResumePostingHoldAsync(long uid,PostingHold item,CreatorDirectory directory,CancellationToken ct,EpisodeSplit? split=null)=>
        ResumeVerifiedHoldAsync(uid,item,directory,ct,split,null,null);
    static NativeReview RestartPosting(NativeReview row,CreatorDirectory directory,
        (string File,string Digest,bool Changed) source,EpisodeSplit? split,RemovedSourceReceipt? removed=null,
        ManualSeriesSource? manual=null,ReviewedSource? reviewed=null){
        if(row.Reviewed is {} used&&reviewed==null&&(source.File!=used.File||source.Digest!=used.Hash))
            throw new InvalidDataException("原片已变化，须先重新核对本集并明确确认替换。");
        var restored=row with{Attempt=-1,Passed=false,PreviouslyPublic=row.HadPublicReceipt,
            Action=NativeReview.ReplacedAction,RestartAid=row.Aid,RemovedSource=removed,
            BeforeRestart=row with{BeforeRestart=null,SingleSplit=null},Split=split,PartList=null,SingleSplit=null,
            Input=new(source.File,0,0,source.Digest),Output="",Digest="",OutputCaption=null,SplitCaption=null,Edit=null,
            ManualSource=manual,Reviewed=reviewed??row.Reviewed};
        if(reviewed!=null){
            if(manual==null)restored=restored with{SeriesRound=null,SeriesChoice=reviewed.Token!=null,SeriesToken=reviewed.Token};
            restored=restored with{AutoSplit=null};
            if(!reviewed.Matches(restored))throw new InvalidDataException("换片凭据已变化，请重新审阅本集。");
        }
        if(!restored.CanEdit||!(AutomaticReview(restored,directory)||
           restored is {NewSplitSubmission:true,Reviewed:{State:-100,Deletion:{} proof}}&&
           MosaicTargetClear(proof.Post,directory)&&reviewed!.Matches(restored)))
            throw new InvalidDataException("当前稿件状态不允许恢复，请同步并检查平台回执。");
        return restored;
    }
    internal async Task<string> ResumeVerifiedHoldAsync(long uid,PostingHold item,CreatorDirectory directory,CancellationToken ct,
        EpisodeSplit? split,string? sourceVersion,Action? recheck,ReviewedSource? reviewed=null){
        ct.ThrowIfCancellationRequested();
        split?.Validate();
        var deletion=reviewed?.Deletion;
        if(deletion!=null&&(!item.RequiresManualCheck||reviewed is not {State:-100,ManualConfirmation:false}||
           split==null||sourceVersion==null||recheck==null))
            throw new InvalidDataException("已删除稿件必须在审阅当前副本后换片恢复。");
        var removed=RequirePostingHold(uid,item,directory,deletion);
        if(item.Series is {} series){
            if(split==null){
                Atomic(()=>{
                    ct.ThrowIfCancellationRequested();
                    recheck?.Invoke();
                    RequirePostingHold(uid,item,directory);
                    ResumeSeriesUploadInside(uid,series,null,[]);
                    return true;
                });
                return "已恢复整部上传，使用原流程，每集单独成稿。单集停投保持不变，重新启动全流程后生效。";
            }
            var summary=await ResumeSeriesSplitAsync(uid,item,directory,split,ct,recheck).ConfigureAwait(false);
            return $"已恢复整部上传并加入分 P 名单，后续新集自动沿用。当前 {summary.Fresh+summary.Resumed} 集分 P，含 {summary.Resumed} 集核实退回。"+
                $"每段 {split.TargetSeconds} 秒，浮动 ±{split.JitterSeconds} 秒，每集单独成稿。"+
                (summary.Remaining==0?"":$"另有 {summary.Remaining} 集仍停投。")+"重新启动全流程后生效。";
        }
        if(item.Review is not {} row)throw new InvalidDataException("请重新选择停投的单集。");
        if(item.RequiresManualCheck){
            var inspected=Interlocked.Exchange(ref checkedReplacement,null);
            sourceVersion??=inspected??throw new InvalidDataException("请先自行替换本集原片并点击“核对原片”，再确认恢复。");
        }
        // The built-in approval path already pins its newly installed copy.
        // For a later hand replacement, keep the exact bound path read-only
        // across the full verification and the transaction that consumes it.
        using var manualPin=reviewed==null&&item.RequiresManualCheck&&row.Reviewed is {Accepted:not null}?
            File.OpenRead(ResolveChangedSource(row,false,ct,out _).File):null;
        if(manualPin!=null)CheckMosaicFile(manualPin);
        var source=await ChangedEpisodeSourceAsync(row,ct).ConfigureAwait(false);
        if(sourceVersion!=null&&SourceVersion(uid,item,source,directory,deletion)!=sourceVersion)
            throw new InvalidDataException("所选原片已变化，请重新核对后再确认。");
        if(item.NeedsNewSource&&!source.Changed)throw new InvalidDataException("请先替换这集的原片。");
        if(reviewed==null&&item.RequiresManualCheck&&row.Reviewed is {} approved&&item.Receipt is {} post&&
           sourceVersion!=null&&source.Changed)
            reviewed=approved.ConfirmChangedFile(row,post,MosaicPlan(uid,item,directory),source,sourceVersion,split);
        ManualSeriesSource? manual=null;
        if(reviewed!=null&&(!item.RequiresManualCheck||reviewed.Held!=item.Receipt||reviewed.Inspection!=sourceVersion||
           reviewed.File!=source.File||reviewed.Hash!=source.Digest||reviewed.Recipe!=split||!source.Changed))
            throw new InvalidDataException("审阅记录与本次换片核对不一致。");
        if(row.SeriesRound is {} submitted&&(reviewed==null||split!=null&&reviewed.Token==item.Policy?.Token)){
            if(split==null||item.Policy is not {} policy||policy.Show!=submitted.Show||policy.Subject!=submitted.Subject||
               !item.SeriesEnabled||!source.Changed||source.File!=submitted.Source||item.Receipt==null||
               PriorSeriesParts(item.Receipt,row)==null)
                throw new InvalidDataException("该分 P 稿须先换片并核对原稿编号，选择本集分 P 后再恢复。");
            manual=new(policy.Token,source.File,source.Digest,split,SourceVersion(uid,item,source,directory,deletion)){
                HeldState=deletion!=null?-100:directory.Videos.Single(v=>v.Aid==row.Aid).State};
        }
        var restored=RestartPosting(row,directory,source,split,removed,manual,reviewed);
        Atomic(()=>{
            ct.ThrowIfCancellationRequested();
            recheck?.Invoke();
            if(RequirePostingHold(uid,item,directory,deletion)!=removed)
                throw new InvalidDataException("核对期间原投稿回执或换源授权已变化，未恢复。");
            if(reviewed!=null&&ReviewedRestartModeCurrent(restored)!=true)
                throw new InvalidDataException("本集的投稿模式或授权已变化，请重新核对。");
            if(!item.SeriesEnabled&&split!=null){
                if(NativeSeriesHolds(uid).Where(s=>s.Collection==item.Collection&&s.Show==item.ShowId&&s.Subject==item.Subject)
                        .ToArray() is not [var hold]||
                   !SeriesPartScope(hold,directory,ct,item).Returned.Contains(item))
                    throw new InvalidDataException("未确认本集可单独分 P。请检查当前停投记录、稿件状态和授权范围。");
                restored=restored with{SingleSplit=new(hold,Guid.NewGuid())};
            }
            WriteReview(restored);
            if(manual!=null&&!AuthorizedSeriesRevision(restored))
                throw new InvalidDataException("本集换片授权或原稿分 P 编号有变化，已保留停投记录。");
            if(restored.SingleSplit!=null&&!SingleSplitAuthorized(uid,restored))
                throw new InvalidDataException("本集已暂停，或当前追踪、下载、合集绑定与选择不一致，已保留停投记录。");
            Event("NATIVE_EPISODE_RESUMED",$"{item.Collection} E{item.Episode} · "+
                (removed!=null?"已移除稿件换源恢复":source.Changed?"换片恢复":"沿用原片恢复"));
            return true;
        });
        var mode=split==null?"快速版":$"每 P {split.TargetSeconds} 秒，浮动 ±{split.JitterSeconds} 秒，合为一个稿件";
        return $"已恢复第 {item.Episode} 集，{mode}。"+(restored.SingleSplit!=null?
            "仅授权该集，整部和其他集保持停投。重新启动全流程后生效。":
            item.SeriesEnabled?"重新启动全流程后生效。":"整部仍未开启上传，请单独恢复整部。");
    }
}
