using System.Net.Http.Json;
using System.Text.Json;

namespace Xuji.Core;

public sealed partial class NativeCreator {
    // The caller owns the account's final submission turn and pins the
    // verified source and all transferred parts until this call returns.
    internal async Task<NativeEditOutcome> SubmitPublicSeriesAsync(Store db,NativeAutoSlot grant,
        PublicSeriesSnapshot first,PublicSeriesSnapshot verified,NativeRevisionInput input,
        EpisodePart[] parts,string[] filenames,long[] cids,Action guard,CancellationToken ct){
        static InvalidDataException Changed()=>new("公开原稿分 P 原片、授权或双验已变化，未确认提交。");
        ct.ThrowIfCancellationRequested();
        if(Account is not {} owner||!ReferenceEquals(verified.Owner,owner)||Directory is not {} directory||
           !ReferenceEquals(verified.Directory,directory)||first.Observed>verified.Observed||
           input is not {Width:>0,Height:>0,Digest:{} hash}||!Store.ValidRevisionDigest(hash)||
           string.IsNullOrWhiteSpace(input.File)||!Path.IsPathFullyQualified(input.File)||
           parts==null||filenames==null||cids==null||guard==null)throw Changed();
        var endpoint=new Uri(Member+EditRoute);
        string? Session()=>jar.GetCookies(endpoint)["bili_jct"]?.Value;
        if(Session() is not {} csrf)throw Changed();
        parts=[..parts];filenames=[..filenames];cids=[..cids];
        var payload=BuildPublicSeriesForm(first,verified,parts,filenames,cids,csrf);
        var policy=verified.Setting;
        var uid=owner.Uid;
        var collection=policy.Collection;
        int ep=verified.Episode;
        var original=verified.Original;
        var member=verified.Rows[verified.Position];
        void Verify(){
            ct.ThrowIfCancellationRequested();
            guard();
            ct.ThrowIfCancellationRequested();
            var now=DateTimeOffset.UtcNow;
            db.RequireSeriesOpen(uid,collection);
            if(!ReferenceEquals(Account,owner)||!ReferenceEquals(Directory,directory)||Session()!=csrf||
               verified.Observed>now||now-verified.Observed>TimeSpan.FromMinutes(2)||
               !grant.Continuous||!grant.SameScope(db,uid,now)||!grant.Approved.Contains((policy.Show,policy.Subject,collection.ToString()))||
               !grant.EpisodeReady(collection.ToString(),ep,now)||grant.IsClaiming(collection,ep)||
               grant.ApprovedSingleSplits.Any(x=>x.Collection==collection.ToString()&&x.Episode==ep)||
               grant.SelectedCategory is not {Animation:true} category||category.Tid!=verified.WebOrigin.Category||
               !Categories.Contains(category)||db.PostingHoldActive(uid,now)||db.SeriesUploadHeld(policy.Show)||
               db.IsReviewBlocked(policy.Show,verified.Season,ep)||!db.ReceptionRule(policy.Show,verified.Season).Includes(ep)||
               db.ManualUploadQueue(uid).Any(q=>q.Removed&&q.Collection==collection.ToString()&&q.Episode==ep)||
               db.ActiveSeriesSplit(uid,policy.Show,policy.Subject,collection)!=policy||
               !NativeRepairPlan.Complete(directory)||!directory.Seasons.Any(g=>g.Id==collection&&g.Title==verified.GroupTitle&&
                    g.Members.SequenceEqual(verified.Rows.Select(x=>x.Aid)))||
               !directory.Videos.Contains(original))throw Changed();
            // This checks the alias/subject binding and other receipts,
            // independently of this edit's own pending reservation.
            if(PublicMemberTarget(db,uid,directory,original.Aid) is not {} target||
               target.Original!=original||target.Setting!=policy||target.Season!=verified.Season||
               target.Episode!=ep||target.Position!=verified.Position||!ReferenceEquals(Account,owner)||
               !ReferenceEquals(Directory,directory)||Session()!=csrf)throw Changed();
        }
        Verify();
        if((await Identity(ct)).Uid!=uid)throw Changed();
        await CheckSeriesBeforeCommit(db,uid,collection,ep,ct);
        var proof=new NativeEditReceipt(cids[0],DateTimeOffset.UtcNow,BeforeCid:verified.BeforeCid,PayloadRevision:4){
            PartCids=JsonSerializer.Serialize(cids)};
        var round=new NativeSeriesRound(policy.Token,policy.Show,policy.Subject,verified.Season,input.File,hash,
            policy.Recipe,NativeSeriesRound.Start(policy.Recipe),parts[0].Sha256,proof.PartCids);
        var digest=NativePublicSeriesEdit.Hash(JsonSerializer.Serialize(new{
            verified.GroupTitle,verified.SectionTitle,verified.Rows,verified.MemberCids}));
        var edit=new NativePublicSeriesEdit(uid,collection,ep,original.Aid,original.Bvid,original.Title,verified.SectionId,
            member.Id,verified.Position,digest,verified.WebOrigin,input,round,
            JsonSerializer.Serialize(parts.Select((p,i)=>p with{UploadedCid=cids[i]})),proof);
        using var request=new HttpRequestMessage(HttpMethod.Post,Member+EditRoute+"?t="+
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()+"&csrf="+Escape(csrf)){Content=JsonContent.Create(payload)};
        db.RegisterPublicSeries(edit,Verify);
        Verify();
        if(!db.PendingPublicSeries(uid).Contains(edit))throw Changed();
        ct.ThrowIfCancellationRequested();
        try{
            var reply=await Send(site,request,ct);
            var receipt=Data(reply,EditRoute);
            return EditAcknowledged(reply,receipt,edit.Identity,cids[0],out _,cids)?
                NativeEditOutcome.Submitted:NativeEditOutcome.Unconfirmed;
        }catch(Exception ex)when(DailyQuotaReached(ex)){
            throw new UploadQuotaWaitException(uid,db.StartUploadQuota(uid,DateTimeOffset.UtcNow,ex),ex);
        }catch(Exception ex)when(SubmissionFrequencyRestricted(ex)){
            db.StartSubmissionFrequencyHold(uid,DateTimeOffset.UtcNow);
            throw;
        }catch(Exception ex)when(!ct.IsCancellationRequested&&!RequiresPause(ex)&&!NeedsLogin(ex)&&
            ex is HttpRequestException or IOException or InvalidDataException or JsonException or OperationCanceledException or TimeoutException){
            return NativeEditOutcome.Unconfirmed;
        }
    }

    // This is reconciliation only. An interrupted or refused edit can never
    // acquire another transmission turn by waiting, changing policy or logging in.
    internal async Task<NativePost?> ReadPublicSeriesEditAsync(Store db,NativePublicSeriesEdit pending,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        if(Account is not {} owner||owner.Uid!=pending.Uid||pending.Sent>DateTimeOffset.UtcNow||
           !db.PendingPublicSeries(owner.Uid).Contains(pending))return null;
        void Current(){
            ct.ThrowIfCancellationRequested();
            if(!ReferenceEquals(Account,owner))throw new InvalidDataException("公开分 P 编辑回查期间账号已变化。");
        }
        if((await Identity(ct)).Uid!=owner.Uid)return null;
        Current();
        var data=await Get(Member+"/x/vupre/web/archive/view?bvid="+Escape(pending.Bvid),ct);
        Current();
        var arc=Field(data,"archive");
        if(!PublicUniqueFields(data)||!PublicReviewFields(data)||N(arc,"tid")!=pending.WebOrigin.Category||
           !PublicLocation(arc,"season_id",pending.Collection)||
           !PublicLocation(arc,"seasonId",pending.Collection)||!PublicLocation(arc,"section_id",pending.SectionId)||
           !PublicLocation(arc,"sectionId",pending.SectionId)||
           new[]{"archive","videos","aid","mid","bvid","reject_reason"}.Any(k=>AmbiguousField(data,k))||
           new[]{"mid","aid","bvid","title","state","state_desc","tid","is_auditing","is_review","reason","reject_reason",
               "audit","source","creation_statement","copyright"}.Any(k=>AmbiguousField(arc,k)))return null;
        NativeArchiveReadback read;
        try{read=ParseOwnArchive(data,owner.Uid,pending.Identity);}
        catch(InvalidDataException){return null;}
        return db.MatchPublicSeries(pending,read,Current);
    }
}
