using System.Text.Json;

namespace Xuji.Core;

// A preview, old split, or output file never grants a restart. This receipt
// is written only with the approval of the CURRENT, pinned full-episode copy.
// Held is immutable. Accepted advances only on an add receipt or CID readback.
internal sealed record ReviewedSource(NativePost Held,string Show,int Subject,int Season,int State,string Reason,
    string File,string Previous,string Hash,string Backup,string Inspection,string? OldCids,Guid? Token,EpisodeSplit? Recipe){
    public NativePost? Accepted {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public MosaicRemoval? Deletion {get;init;}
    public string Earlier {get;init;}="";
    // The operator might replace a previously approved file by hand. Keep
    // the real backup; never claim to have backed up an overwritten version.
    public bool ManualConfirmation {get;init;}
    public string GenerationLog {get;init;}="";
    internal string AppendGeneration()=>GenerationLog+JsonSerializer.Serialize(new{
        Previous,Hash,Inspection,Backup,ManualConfirmation,Held.Aid,AcceptedAid=Accepted?.Aid})+"\n";
    internal ReviewedSource ConfirmChangedFile(NativeReview prior,NativePost post,MosaicPostingPlan plan,
        (string File,string Digest,bool Changed) source,string version,EpisodeSplit? split){
        var used=Earlier.Split(',',StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.OrdinalIgnoreCase);
        used.Add(Previous);used.Add(Hash);
        if(Accepted==null||prior.Reviewed!=this||prior.Action!=NativeReview.SexualHold||!Binds(prior,post)||
           plan.Season!=Season||source.File!=File||!source.Changed||!Store.ValidRevisionDigest(version)||
           version==Inspection||!Store.ValidRevisionDigest(source.Digest)||used.Contains(source.Digest)||
           used.Any(h=>!Store.ValidRevisionDigest(h))||plan.Selection!=null&&
              (split==null||!plan.KeepRound&&split!=plan.Recipe))
            throw new InvalidDataException("新原片、已审阅版本或投稿模式已变化，请重新核对后再确认。");
        return new(post,Show,Subject,Season,plan.State,prior.Reason,File,Hash,source.Digest,Backup,
            version,plan.Cids,plan.Selection?.Token,split){
                ManualConfirmation=true,GenerationLog=AppendGeneration(),
                Earlier=string.Join(",",used.Order(StringComparer.OrdinalIgnoreCase))};
    }
    internal bool Binds(NativeReview row,NativePost? post=null){
        var current=Accepted??Held;
        return Held!=null&&current!=null&&Held.Uid>0&&Held.Collection>0&&Held.Episode>0&&Held.Aid>0&&
            Held.Bvid is {Length:12}&&Held.Bvid.StartsWith("BV",StringComparison.Ordinal)&&Held.Bvid.All(char.IsAsciiLetterOrDigit)&&
            current.Bvid is {Length:12}&&current.Bvid.StartsWith("BV",StringComparison.Ordinal)&&current.Bvid.All(char.IsAsciiLetterOrDigit)&&
            !string.IsNullOrWhiteSpace(Reason)&&!string.IsNullOrWhiteSpace(Held.Title)&&!string.IsNullOrWhiteSpace(current.Title)&&
            !string.IsNullOrWhiteSpace(Show)&&Subject>0&&Season>0&&
            (Deletion==null?State is -2 or -4:State==-100&&Deletion.Post==Held&&Deletion.Cids==OldCids&&
                OldCids is {Length:>0}&&Token!=null&&Recipe!=null&&!ManualConfirmation&&
                Deletion.Checked>Held.Updated&&Deletion.Checked<=DateTimeOffset.UtcNow)&&
            Store.ValidRevisionDigest(Held.Sha256)&&Store.ValidRevisionDigest(current.Sha256)&&
            Store.ValidRevisionDigest(Inspection)&&Store.ValidRevisionDigest(Previous)&&Store.ValidRevisionDigest(Hash)&&
            !Hash.Equals(Previous,StringComparison.OrdinalIgnoreCase)&&!string.IsNullOrWhiteSpace(File)&&
            !string.IsNullOrWhiteSpace(Backup)&&Path.IsPathFullyQualified(File)&&Path.IsPathFullyQualified(Backup)&&
            !string.Equals(File,Backup,StringComparison.OrdinalIgnoreCase)&&current.Aid>0&&
            (current.Uid,current.Collection,current.Episode)==(Held.Uid,Held.Collection,Held.Episode)&&
            (row.Uid,row.Collection,row.Episode,row.Aid,row.Bvid,row.Title)==
            (current.Uid,current.Collection,current.Episode,current.Aid,current.Bvid,current.Title)&&
            (post==null||post.Uid==current.Uid&&post.Aid==current.Aid&&post.Bvid==current.Bvid&&post.Title==current.Title&&
                post.Collection==current.Collection&&post.Episode==current.Episode&&post.Sha256==current.Sha256);
    }
    internal bool Matches(NativeReview row){
        if(Accepted!=null||row.Reviewed!=this||!Binds(row)||row is not {Attempt:-1,Passed:false,
            Action:NativeReview.ReplacedAction,Input:{} input,Edit:null,WebOrigin:null,RemovedSource:null,SingleSplit:null,
            BeforeRestart:{Action:NativeReview.SexualHold,PendingEdit:null,BeforeRestart:null} prior}||
            row.RestartAid!=Held.Aid||input.File!=File||input.Digest!=Hash||row.Split!=Recipe||
            (Token==null)!=(Recipe==null)&&!(ManualConfirmation&&Token==null)||Token==Guid.Empty||
            row.Reason!=Reason||prior.Reason!=Reason||
            !Binds(prior)||prior.Replaces!=row.Replaces||prior.HadPublicReceipt!=row.PreviouslyPublic||
            NativeReview.SubmissionForbidden(Reason)||NativeTrafficEdit.RestrictedReason(Reason)||
            !NativeReview.SexualReason(Reason,prior.HadPublicReceipt))return false;
        if(ManualConfirmation&&(prior.Reviewed is not {Accepted:not null} origin||origin.Hash!=Previous||
            origin.File!=File||origin.Backup!=Backup||!origin.Binds(prior,Held)||
            origin.Show!=Show||origin.Subject!=Subject||origin.Season!=Season||
            origin.Inspection==Inspection||GenerationLog!=origin.AppendGeneration()))return false;
        if(row.ManualSource is {} manual)return manual.PolicyToken==Token&&manual.HeldState==State&&
            manual.Inspection==Inspection&&manual.Matches(row)&&row.SeriesRound?.Cids==OldCids;
        return Deletion==null&&row.SeriesRound==null&&row.SeriesChoice==(Token!=null)&&row.SeriesToken==Token&&
            (prior.SeriesRound==null||prior.SeriesRound.Cids==OldCids);
    }
    internal ReviewedSource BindAccepted(NativeReview row,NativePost next){
        if(!Binds(row)||Accepted==null&&!Matches(row)||next.Aid<=0||next.Uid!=row.Uid||
           next.Collection!=row.Collection||next.Episode!=row.Episode||next.Title!=row.SubmittedTitle||
           next.Sha256!=row.Digest||row.Input?.File!=File||row.Input.Digest!=Hash)
            throw new InvalidDataException("新稿回执与本次已审阅原片不一致，保留待核。");
        return this with{Accepted=next};
    }
}

internal sealed record MosaicPostingPlan(int Season,int State,string? Cids,SeriesSplitSetting? Selection,
    EpisodeSplit? Recipe,bool KeepRound){
    internal MosaicRemoval? Deletion {get;init;}
    internal string Mode=>Recipe==null?"普通投稿":"分 P";
    internal string Description=>Deletion!=null?"本人详情已确认旧分 P 稿已删除。确认后备份原片，按原分段另投新稿。":
        Recipe==null?"普通投稿，从基础版重新开始，后续按普通档位加长。":
        $"按当前授权恢复分 P，每段约 {Recipe.TargetSeconds} 秒，"+(Recipe.NoTail?"不加片尾。":"沿用指定片尾。");
}

public sealed partial class Store {
    internal static string? ReviewedBeforePartCids(NativeReview row)=>
        row.Reviewed is {Accepted:null} copy&&copy.Matches(row)?copy.OldCids:null;

    // Called before and after the filesystem operation and again under the
    // write transaction. A retired selection cannot be revived from history.
    internal MosaicPostingPlan MosaicPlan(long uid,PostingHold item,CreatorDirectory directory,MosaicRemoval? deletion=null){
        RequirePostingHold(uid,item,directory,deletion);
        if(!item.SeriesEnabled||item.Review is not {Action:NativeReview.SexualHold,PendingEdit:null,WebOrigin:null,
               Edit:null} prior||item.Receipt is not {} post||!ReceiptIdentityMatches(post,prior)||
           !NativeAutoSlot.Preview(this,uid).Contains((item.ShowId,item.Subject,item.Collection.ToString()))||
           Shows().SingleOrDefault(s=>s.Id==item.ShowId) is not {} owner||
           BangumiEntries().SingleOrDefault(e=>e.Id==item.Subject) is not {} entry||
           LocalOrdinal(owner,entry) is not (>0 and var season)||
           !ReviewedEpisodeAllowed(uid,item.ShowId,item.Subject,season,item.Collection,item.Episode,item.Aid)||
           directory.Seasons.SingleOrDefault(s=>s.Id==item.Collection) is not {State:0,Complete:true} group||
           NativeTrafficEdit.RestrictedReason(prior.Reason)||
           !NativeReview.SexualReason(prior.Reason,prior.HadPublicReceipt)||
           NativePosts(uid).Any(p=>p!=post&&(p.Title==post.Title||p.Bvid==post.Bvid||p.Aid==post.Aid||
               p.Collection==post.Collection&&p.Episode==post.Episode)))
            throw new InvalidDataException("请先核对本集停投、账号、分集范围和原稿状态，未恢复投稿。");
        int state;
        if(deletion!=null){
            if(!ReviewedRemovalAllowed(item,directory,deletion))
                throw new InvalidDataException("已删除分 P 稿的身份或同集情况发生变化，请刷新后再复核。");
            state=-100;
        }else if(directory.Videos.SingleOrDefault(v=>v.Aid==item.Aid) is {State:-2 or -4} target&&
            prior.SameHeldReturn(target.State,target.Reason))state=target.State;
        else throw new InvalidDataException("尚未核实原稿状态，本集仍停投。");
        var names=new NativeAlias.Names(owner.Site,NativeAlias.For(this,owner.Season,directory));
        if(!names.Usable||!names.Exact(group.Title)||ExistingOrder.Episode(post.Title)!=post.Episode||
           directory.Seasons.Count(s=>names.Exact(s.Title)||names.Compatible(s.Title))!=1)
            throw new InvalidDataException("番名、合集或集号不唯一，未替换原片。");
        string? cids=null;
        if(PartMembershipManifest(post)!=null){
            if(SeriesManifest(post) is not {} parts||prior.SeriesRound!=null&&PriorSeriesParts(post,prior)==null)
                throw new InvalidDataException("未核实原稿的全部分 P 编号，不替换原片。");
            cids=SeriesCids(parts);
        }else if(prior.SeriesRound!=null||prior.Split!=null||prior.SeriesChoice||HasSeriesReservation(post))
            throw new InvalidDataException("原稿分 P 凭据不完整，请先核对。");
        var selection=EffectiveEpisodeSplit(uid,item.ShowId,item.Subject,season,item.Collection,item.Episode);
        // When the original is still under the active whole-series policy
        // retain its cuts so a same-AID edit cannot drop or reorder parts.
        bool keep=prior.SeriesRound!=null&&selection!=null&&selection==item.Policy;
        var recipe=keep?prior.SeriesRound!.Base:selection?.Recipe;
        recipe?.Validate();
        if(deletion!=null&&(!keep||recipe==null||cids!=deletion.Cids))
            throw new InvalidDataException("已删除的原稿需按原有分 P 方案复核换片。");
        return new(season,state,cids,selection,recipe,keep){Deletion=deletion};
    }

    bool ReviewedEpisodeAllowed(long uid,string show,int subject,int season,long collection,int episode,long aid)=>
        !FinalSeriesBlocked(uid,show,subject,collection)&&!SeriesUploadHeld(show)&&!IsReviewBlocked(show,season,episode)&&
        ReceptionRule(show,season).Includes(episode)&&!ProtectedForCleanup(uid).Contains(aid)&&
        !ManualSeasonExclusions(uid).Contains((collection,aid))&&
        !ManualUploadQueue(uid).Any(m=>m.Collection==collection.ToString()&&m.Episode==episode&&m.Removed)&&
        !PendingHistoricalEdits(uid).Select(x=>x.Target).Concat(PendingHistoricalReposts(uid).Select(x=>x.Target))
            .Any(t=>t.Collection==collection&&t.Episode==episode)&&
        !HistoricalProhibitions(uid).Any(p=>p.Proof.Prohibited&&p.Collection==collection&&p.Episode==episode);

    internal bool? ReviewedRestartModeCurrent(NativeReview row)=>ReviewedRestartScope(row,false);
    bool? ReviewedRestartScope(NativeReview row,bool preparing){
        if(row.Reviewed is not {Accepted:null} proof)return null;
        if(!proof.Matches(row)||!ReviewedEpisodeAllowed(row.Uid,proof.Show,proof.Subject,proof.Season,
               row.Collection,row.Episode,row.Aid)||!(preparing?NativeAutoSlot.PreparationOwners(this,row.Uid):NativeAutoSlot.Preview(this,row.Uid))
               .Contains((proof.Show,proof.Subject,row.Collection.ToString()))||
           Shows().SingleOrDefault(s=>s.Id==proof.Show) is not {} owner||
           BangumiEntries().SingleOrDefault(e=>e.Id==proof.Subject) is not {} entry||
           LocalOrdinal(owner,entry)!=proof.Season)return false;
        var selection=EffectiveEpisodeSplit(row.Uid,proof.Show,proof.Subject,proof.Season,row.Collection,row.Episode);
        if(selection?.Token!=proof.Token||row.Split!=proof.Recipe)return false;
        if(row.ManualSource!=null)return SeriesRevisionScope(row,preparing);
        return selection?.Recipe==row.Split||proof.ManualConfirmation&&selection==null&&proof.Token==null;
    }

    // The effective raw source has a distinct receipt. Do not rewrite a
    // download digest, claim an old output was made from it, or depend on
    // the continued existence of an obsolete, rejected render.
    SourceAnchor ReviewedAnchor(NativeReview row,NativePost post,ReviewedSource approved,string show,
        int subject,int season,string file,bool resumed,HashSet<string> used){
        if(!approved.Binds(row,post)||approved.Show!=show||approved.Subject!=subject||approved.Season!=season||
           approved.File!=file||NativeReviewMedia.SourceFile(file)!=file||
           approved.Accepted==null&&(!resumed||ReviewedRestartScope(row,true)!=true)||
           resumed&&row.Input!=null&&(row.Input.File!=file||row.Input.Digest!=approved.Hash))
            throw new InvalidDataException("已审阅的本集原片与账号、原稿或季集凭据已变化。");
        foreach(var hash in approved.Earlier.Split(',',StringSplitOptions.RemoveEmptyEntries)){
            if(!ValidRevisionDigest(hash))throw new InvalidDataException("本集原片历史摘要无效。");
            used.Add(hash);
        }
        used.Add(approved.Previous);
        if(!used.Add(approved.Hash))throw new InvalidDataException("打码原片不能回退到已用版本。");
        return new(file,approved.Previous,approved.Hash,"","",show,season,row.Episode,subject,row.Uid,
            resumed?approved.Hash:null);
    }
}
