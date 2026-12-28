using System.Text.Json;

namespace Xuji.Core;

public sealed partial class Store {
    internal Task<NativePost> RunHistoricalReplacementAsync(NativeCreator active,NativeAutoSlot grant,CreatorQueueItem item,
        Action guard,IProgress<NativeProgress> progress,CancellationToken ct){
        if(item.HistoricalRepost is not {Inspection.Code:"repost_allowed"} source)throw InvalidHistoricalEdit();
        return WithHistoricalMedia(active,grant,item,guard,progress,ct,async (input,check,verify,category)=>{
            var target=source.Target;
            var uid=target.Uid;
            var snapshot=active.Directory??throw InvalidHistoricalEdit();
            grant.TakeHistoricalReplacement(this,uid,item,category,DateTimeOffset.UtcNow);
            NativeHistoricalRepost? reservation=null;
            void Register(long cid){
                if(reservation!=null)throw InvalidHistoricalEdit();
                var next=new NativeHistoricalRepost(target,source.Render.OutputHash,input.Digest!,category.Tid,
                    source.Inspection.Cid,cid,DateTimeOffset.UtcNow){
                    Caption=source.Local.Caption,ExactCaptionTitle=true};
                RegisterHistoricalRepost(next,verify);
                reservation=next;
            }
            try{
                (long aid,string bv)=await active.SendHistoricalReplacement(this,grant,item,category,snapshot,
                    check,verify,Register,progress,ct);
                if(reservation==null||snapshot.Videos.Any(v=>v.Aid==aid||v.Bvid==bv)||
                    SaveHistoricalRepost(reservation,aid,bv,false) is not {} saved)
                    throw new HistoricalRepostUnconfirmedException();
                grant.Complete(this,saved);
                return saved;
            }catch(Exception error){
                bool quota=NativeCreator.DailyQuotaReached(error);
                bool frequency=NativeCreator.SubmissionFrequencyRestricted(error);
                bool login=NativeCreator.NeedsLogin(error);
                var now=DateTimeOffset.UtcNow;
                if(quota)StartUploadQuota(uid,now,error);
                if(frequency)StartSubmissionFrequencyHold(uid,now);
                if(reservation!=null&&NativeCreator.ResponseEndpoint(error)=="/x/vu/web/add/v3"&&(quota||frequency||login)){
                    Atomic(()=>{
                        if(!SetHistoricalRepost(reservation,null))return false;
                        Event("NATIVE_HISTORY_REPOST_REJECTED",$"{target.Collection} E{target.Episode} · 平台明确未受理");
                        return true;
                    });
                }else if(reservation!=null&&!NativeCreator.RequiresPause(error)&&!login&&
                    error is not (HistoricalRepostUnconfirmedException or OutOfMemoryException or OperationCanceledException)&&
                    PendingHistoricalReposts(uid).Contains(reservation))
                    throw new HistoricalRepostUnconfirmedException(error);
                if(quota)throw new UploadQuotaWaitException(uid,StartUploadQuota(uid,now,error),error);
                throw;
            }finally{grant.ReleaseHistoricalReplacement(item);}
        });
    }
}

public sealed partial class NativeCreator {
    // A manual predecessor cannot be archived as a prior local upload. Keep
    // this dispatch independent from both the original-edit and fresh routes.
    internal async Task<(long Aid,string Bvid)> SendHistoricalReplacement(Store db,NativeAutoSlot grant,CreatorQueueItem item,
        NativeCategory category,CreatorDirectory directory,Action check,Action verify,Action<long> register,
        IProgress<NativeProgress> progress,CancellationToken ct){
        static InvalidDataException Changed()=>new("历史稿的另投权限、原稿或合集已变化，未提交新稿。");
        if(item.HistoricalRepost is not {Inspection.Code:"repost_allowed"} source||
            !members.TryGetValue(source.Target.Collection,out var bound)||bound.OnlySection is not >0||
            bound.Members==null||Account?.Uid!=source.Target.Uid||!ReferenceEquals(Directory,directory)||
            !grant.Includes(item)||category!=grant.SelectedCategory||!category.Animation)throw Changed();
        var t=source.Target;
        var (post,review)=t.InspectionKeys();
        if(directory.Seasons.Where(s=>s.Id==t.Collection).ToArray() is not [var group]||
            group.State!=0||!group.Complete||group.Title!=bound.Title||!group.Members.SequenceEqual(bound.Members))
            throw Changed();
        void Candidate(DirectoryVideo[] added){
            // Only the precise, independently checked predecessor is exempt
            // from this one duplicate check. Keep every other archive visible.
            if(!directory.Videos.Contains(t.Original)||added.Any(v=>v.Title==item.Title||
               v.Aid==t.Original.Aid||v.Bvid==t.Original.Bvid))throw Changed();
            var lookup=directory with{
                Videos=[..added,..directory.Videos.Where(v=>v!=t.Original)],
                Seasons=directory.Seasons.Select(s=>s.Id==t.Collection&&s.Members.Contains(t.Original.Aid)?
                    s with{Members=s.Members.Where(a=>a!=t.Original.Aid).ToArray(),Count=s.Count-1}:s).ToArray()};
            if(CreatorDirectoryPlan.Evaluate(lookup,item,aliases:NativeAlias.For(db,item.Collection,directory)).Action!="已匹配")
                throw Changed();
        }
        async Task ConfirmPermission(bool afterTransfer=false){
            if(afterTransfer)check();else verify();
            await Identity(ct);
            check();
            var detail=await InspectOriginalAsync(post,review,ct);
            check();
            if(afterTransfer&&detail.RepostCategory==category.Tid)db.RenewHistoricalProof(source,directory,detail);
            verify();
            if(detail.RepostCategory!=category.Tid||detail.Cid!=source.Inspection.Cid||
                HistoricalRepairEvidence.From(t,detail,DateTimeOffset.UtcNow)?.Code!="repost_allowed"){
                db.SaveHistoricalInspection(t,directory,detail);
                throw Changed();
            }
        }
        Candidate([]);
        progress.Report(new($"核对第 {t.Episode} 话历史原稿的补档依据"));
        await ConfirmPermission();
        var csrf=jar.GetCookies(new Uri(Member))["bili_jct"]?.Value;
        if(string.IsNullOrWhiteSpace(csrf))throw Expired();
        var synopsis=await BangumiSynopsis.UploadEpisodeAsync(t.Subject,t.Episode,SynopsisLookup,ct);
        verify();
        using var file=new FileStream(item.File,FileMode.Open,FileAccess.Read,FileShare.Read,131072,
            FileOptions.Asynchronous|FileOptions.SequentialScan);
        if(file.Length<=1024*1024)throw Changed();
        long cid=0;
        var filename=await Transfer(file,check,progress,ct,transferredCid:id=>cid=id);
        if(cid<=0||cid==source.Inspection.Cid)throw Changed();
        check();
        var receipts=grant.AcceptedThisRun;
        progress.Report(new("正在复核近期稿件和目标合集"));
        var added=await RecheckArchiveHead(directory,page=>Page("videos",page,0,ct),check,receipts,
            new HashSet<long>{t.Original.Aid});
        var current=db.NativePosts(t.Uid);
        foreach(var video in added){
            var receipt=receipts.Single(p=>p.Aid==video.Aid);
            if(receipt.Collection==t.Collection&&receipt.Episode==t.Episode||!grant.HasCollection(receipt.Collection)||
                !current.Any(p=>NativeAutoSlot.SameReceiptOrMembership(receipt,p)))throw Changed();
        }
        Candidate(added);
        var fresh=await ReadMembers(t.Collection,ct);
        if(fresh.OnlySection!=bound.OnlySection||fresh.Title!=bound.Title||fresh.Members==null||
            !fresh.Members.SequenceEqual(bound.Members))throw Changed();
        await ConfirmPermission(true);
        if(csrf!=jar.GetCookies(new Uri(Member))["bili_jct"]?.Value)throw Expired();
        var payload=BuildSubmission(item,category,true,"",filename,null,csrf,synopsis.Text);
        await CheckSeriesBeforeCommit(db,t.Uid,t.Collection,t.Episode,ct);
        progress.Report(new($"提交第 {t.Episode} 话短版补档，保留历史原稿"));
        register(cid);
        var result=await Post("/x/vu/web/add/v3",_=>payload,ct);
        var bv=S(result,"bvid");
        if(result.ValueKind!=JsonValueKind.Object||N(result,"aid") is not long aid||aid<=0||
            Field(result,"cid").ValueKind!=JsonValueKind.Undefined&&N(result,"cid")!=cid||
            Field(result,"mid").ValueKind!=JsonValueKind.Undefined&&N(result,"mid")!=t.Uid||
            added.Any(v=>v.Aid==aid||v.Bvid==bv))
            throw new HistoricalRepostUnconfirmedException();
        return (aid,bv);
    }
}
