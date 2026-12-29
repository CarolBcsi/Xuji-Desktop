using System.Globalization;
using System.Text.Json;

namespace Xuji.Core;

internal sealed partial class NativeAutoSlot {
    internal bool OwnsOrdinaryTransfer(CreatorQueueItem row)=>Continuous&&ReferenceEquals(Volatile.Read(ref claiming),row)&&
        row is {Fresh:{} proof,Revision:null,Parts:null,PartOrigins:null,BatchGate:null,HistoricalCandidate:null,
            LinkedGrant:null,PreparedSeriesToken:null,ContinuousReview:null}&&
        proof.Local?.HeldSplit==null&&proof.Matches(row);

    // Unlike the foreground dispatcher, a private read cannot prune the
    // grant's owner list or adopt an amended selection. Require exact equality.
    internal bool PriorityReadScope(Store db,long user,DateTimeOffset now){
        if(!Continuous||!Active(db,user,now)||Volatile.Read(ref scopeInvalidated)!=0)return false;
        var current=Allowed(db,true,user);
        var singles=ScopedEpisodes(db,user);
        lock(ownersGate)return current.Count==owners.Count&&owners.All(x=>current.GetValueOrDefault(x.Key)==x.Value)&&
            singleSplits.SetEquals(singles)&&ValidAt(DateTimeOffset.UtcNow);
    }
}

public sealed partial class Store {
    internal sealed record PriorityPartTarget(NativePost Upload,NativePost Post,DateTimeOffset Due,
        string Purpose,string Manifest,string Origin);

    // Read the season without initializing an old source catalogue. A
    // preflight with no due targets must not perform catalogue maintenance.
    bool PriorityEpisodeAllowed(string show,int subject,int episode,int? expectedSeason=null){
        if(Shows().SingleOrDefault(x=>x.Id==show) is not {Tracking:true,Download:true,Upload:true} owner||
           BangumiEntries().SingleOrDefault(e=>e.Id==subject) is not {} entry)return false;
        int season=ReadWatchSeason(owner,entry,MigrationTable("source_page")&&MigrationTable("source_pin"));
        return season>0&&(expectedSeason==null||season==expectedSeason)&&
            !IsReviewBlocked(show,season,episode)&&ReceptionRule(show,season).Includes(episode);
    }

    // ReceiptPartRefusalUntil also supports ordinary single-file refusals,
    // which are saved after their transition. Here a multipart claim must
    // prove its original identity, including the legacy pending ticket case.
    string? PriorityPartOrigin(NativePost post){
        var stamp=post.Updated.ToString("O");
        string? origin=null;
        if(MigrationTable("native_part_receipt_origin")){
            using var query=Cmd("""
                SELECT CASE WHEN receipt=$3 AND digest=$4 AND title=$5 THEN origin ELSE '' END
                FROM native_part_receipt_origin WHERE uid=$0 AND season=$1 AND ep=$2
                """,post.Uid,post.Collection,post.Episode,stamp,post.Sha256,post.Title);
            origin=query.ExecuteScalar() as string;
        }
        if(MigrationTable("native_part_checkpoint")){
            using var query=Cmd("""
                SELECT CASE WHEN slot=$3 THEN origin ELSE '' END
                FROM native_part_checkpoint WHERE uid=$0 AND season=$1 AND ep=$2
                """,post.Uid,post.Collection,post.Episode,"pending:"+stamp);
            if(query.ExecuteScalar() is string ticket){
                if(origin!=null&&ticket!=origin)return null;
                origin=ticket;
            }
        }
        return origin!=null&&ParseReceiptTime(origin,out var claimed)&&claimed!=default&&claimed<=post.Updated?origin:null;
    }

    internal PriorityPartTarget[] PriorityPartTargets(long uid,NativeAutoSlot grant,CreatorQueueItem foreground,
        UploadPriorityTurn turn,CreatorDirectory? directory,DateTimeOffset cutoff){
        var now=DateTimeOffset.UtcNow;
        if(!turn.Active||turn.First<0||turn.First>=turn.Order.Targets.Count||!ReferenceEquals(turn,grant.PriorityTurn)||
           !grant.OwnsOrdinaryTransfer(foreground)||!grant.Includes(foreground)||uid<=0||cutoff>now||
           !MigrationTable("native_part_refusal")||!MigrationTable("native_series_part_claim")||
           !MigrationTable("native_part_manifest")||!MigrationTable("native_posts")||PostingHoldActive(uid,now)||
           !turn.Order.Targets.SequenceEqual(UploadPriorities(uid).Targets)||!grant.PriorityReadScope(this,uid,now))return [];
        var target=turn.Order.Targets[turn.First];
        if(!long.TryParse(target.Collection,out var collection)||!grant.HasCollection(collection)||
           !grant.OriginReady(target.Subject,now)||HasSeriesStop(uid,collection)||SeriesUploadHeld(target.Show))return [];
        var posts=NativePosts(uid);
        var input=foreground.Fresh!;
        var manual=ManualUploadQueue(uid);
        if(posts.SingleOrDefault(x=>x.Collection.ToString(CultureInfo.InvariantCulture)==foreground.Collection&&
               x.Episode==foreground.Episode) is not {Stage:"传输中",Aid:0,Bvid:""} active||
           active.Title!=foreground.Title||active.Sha256!=input.Digest||active.Updated==default||active.Updated>cutoff||
           !ValidRevisionDigest(active.Sha256)||PartMembershipManifest(active)!=null||HasSeriesReservation(active)||
           HasSeriesStop(uid,active.Collection)||EffectiveEpisodeSplit(uid,input.ShowId,input.Subject,input.Season,active.Collection,active.Episode)!=null||
           manual.Any(x=>x.Removed&&x.Collection==foreground.Collection&&x.Episode==active.Episode)||
           !PriorityEpisodeAllowed(input.ShowId,input.Subject,active.Episode,input.Season))return [];
        var removed=manual.Where(x=>x.Collection==target.Collection&&x.Removed)
            .Select(x=>x.Episode).ToHashSet();
        var found=new Dictionary<NativePost,PriorityPartTarget>();
        foreach(var post in posts){
            if(post is not {Stage:"未提交，待复核",Aid:0,Bvid:"",Episode:>0}||post.Collection!=collection||
               turn.Order.Rank(collection,post.Episode)!=turn.First||
               post.Updated>=cutoff||removed.Contains(post.Episode)||grant.IsClaiming(collection,post.Episode)||
               !grant.EpisodeReady(target.Collection,post.Episode,now)||!grant.SynopsisReady(target.Collection,post.Episode,now)||
               NativeAutoSlot.RefusalRecheck(this,post) is not {} due||due>cutoff||PartRefusalUntil(post)!=due||
               CurrentEpisodeSetting(uid,collection,post.Episode) is not {} policy||
               policy.Show!=target.Show||policy.Subject!=target.Subject||
               SubmittedSeriesToken(post)!=policy.Token||SeriesPartPurpose(post) is not {} purpose||
               PriorityPartOrigin(post) is not {} origin||PartMembershipManifest(post) is not {Length:>0} manifest||
               posts.Any(other=>other!=post&&(other.Title==post.Title||other.Sha256==post.Sha256))||
               !PriorityEpisodeAllowed(target.Show,target.Subject,post.Episode))continue;
            using var original=Cmd("""
                SELECT origin FROM native_series_part_claim WHERE uid=$0 AND season=$1 AND ep=$2 AND digest=$3
                """,uid,collection,post.Episode,post.Sha256);
            if(original.ExecuteScalar() is not string digest||UnsubmittedEpisodes(post,digest) is not [var ep]||
               ep!=post.Episode||JsonSerializer.Deserialize<EpisodePart[]>(manifest) is not {Length:>1} parts||
               parts.Any(p=>p.UploadedCid!=0))continue;
            found.Add(post,new(active,post,due,purpose,manifest,origin));
        }
        if(found.Count==0)return [];
        // A long ordinary upload can outlive its foreground directory. Local
        // eligibility may start a private read but can never release a post.
        if(directory==null)return found.Values.ToArray();
        // Reuse the directory, alias, subscription, whole-show and per-episode
        // checks. Initial screening only saves a network read. The final pass
        // must use the new independent complete directory and a write transaction.
        var matches=PriorityWaitingMatches(uid,directory,grant,turn.Order,posts,
            found.ToDictionary(x=>x.Key,x=>x.Value.Due));
        return matches.Keys.Select(post=>found[post]).ToArray();
    }

    sealed class PriorityTransferChanged:Exception {}
    internal int RecoverPriorityParts(NativeCreator.TransferMembership.PriorityProof proof,PriorityPartTarget[] planned){
        if(!proof.Valid||planned.Length==0||!NativeRepairPlan.Complete(proof.Directory))return 0;
        void Check(){
            proof.Token.ThrowIfCancellationRequested();
            if(!proof.Valid)throw new PriorityTransferChanged();
        }
        try{
            return Atomic(()=>{
                Check();
                var actual=PriorityPartTargets(proof.Uid,proof.Grant,proof.Foreground,proof.Turn,
                    proof.Directory,proof.Directory.Captured);
                int released=0;
                foreach(var match in actual.Intersect(planned)){
                    Check();
                    if(proof.Grant.IsClaiming(match.Post.Collection,match.Post.Episode))continue;
                    if(!ReleaseVerifiedReservation(match.Post,single:false,series:true,refused:false,
                        structured:false,purgeExpired:false))throw new PriorityTransferChanged();
                    released++;
                }
                Check();
                return released;
            });
        }catch(PriorityTransferChanged){return 0;}
    }
}
