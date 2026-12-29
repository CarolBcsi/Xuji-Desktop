namespace Xuji.Core;

public sealed partial class NativeCreator {
    // Both the archive list and the owner view join state_desc with reason.
    // Only whole, known waiting labels are interchangeable. A redacted
    // diagnostic category is never evidence of what the platform said.
    static bool PlainReviewText(string text){
        if(string.IsNullOrWhiteSpace(text)||text.Length>96||text.Any(char.IsControl))return false;
        static string Label(string value){
            var trimmed=value.Trim();
            foreach(string ending in new[]{"......","...","……","…","。","."})
                if(trimmed.EndsWith(ending,StringComparison.Ordinal))return trimmed[..^ending.Length].TrimEnd();
            return trimmed;
        }
        var parts=text.Split(" · ",StringSplitOptions.TrimEntries);
        if(parts.Length is <1 or >2||!ReviewLabel(Label(parts[0])))return false;
        return parts.Length==1||parts[1] is "稿件中发现问题" or "稿件中发现问题。"||ReviewLabel(Label(parts[1]));
    }

    static bool PendingLabelOnly(DirectoryVideo prior,DirectoryVideo next)=>
        prior.State==-1&&next.State==-1&&prior.Aid==next.Aid&&prior.Bvid==next.Bvid&&prior.Title==next.Title&&
        PlainReviewText(prior.Reason)&&PlainReviewText(next.Reason);

    // A fallback only for a different, accepted episode under this upload's
    // active grant. Do not classify a changed result, edit in flight, archive
    // without a receipt, or this upload's own predecessor as harmless text.
    sealed class PendingLabelEvidence(Store db,NativePost target,CreatorQueueItem item){
        readonly Dictionary<long,(NativePost Post,NativeReview Review)> peers=[];
        NativePost[]? posts;
        NativeReview[]? reviews;
        internal bool Accept(DirectoryVideo video){
            if(item.ContinuousReview is not {} run||video.State!=-1||target.Uid<=0||
               target is not {Stage:"传输中",Aid:0,Bvid:""}||target.Title!=item.Title||
               target.Episode!=item.Episode||target.Collection.ToString(System.Globalization.CultureInfo.InvariantCulture)!=item.Collection||
               target.Sha256!=NativePartUpload.ReceiptDigest(item)||video.Title==target.Title||
               video.Aid==item.Revision?.Aid||video.Bvid==item.Revision?.Bvid)return false;
            posts??=db.NativePosts(target.Uid);
            reviews??=db.NativeReviews(target.Uid);
            if(!posts.Contains(target)||posts.Where(p=>p.Aid==video.Aid||p.Bvid==video.Bvid||p.Title==video.Title)
                   .ToArray() is not [{Stage:"已受理"} post]||
               post.Aid!=video.Aid||post.Bvid!=video.Bvid||post.Title!=video.Title||post.Uid!=target.Uid||
               !Store.ValidRevisionDigest(post.Sha256)||post.Collection<=0||post.Episode<=0||
               !run.Grant.CoversEpisode(post.Collection,post.Episode)||
               post.Collection==target.Collection&&(post.Episode==target.Episode||
                   item.PartOrigins?.Any(p=>p.Episode==post.Episode)==true||
                   ExistingOrder.Episode(post.Title)!=post.Episode||ExistingOrder.Episode(target.Title)!=target.Episode)||
               reviews.Where(r=>r.Aid==video.Aid||r.Bvid==video.Bvid).ToArray() is not
                   [{Action:"待回查" or "编辑已受理",Passed:false,PendingEdit:null,Edit:null,Reason:""} review]||
               review.Uid!=post.Uid||review.Collection!=post.Collection||review.Episode!=post.Episode||
               review.Aid!=post.Aid||review.Bvid!=post.Bvid||review.Title!=post.Title)return false;
            peers[post.Aid]=(post,review);
            return true;
        }
        internal bool Current(){
            if(peers.Count==0)return true;
            if(item.ContinuousReview is not {} run||run.Accepted==null||run.Accepted.Length!=run.Grant.Accepted||
               run.Accepted.Any(p=>p.Uid!=target.Uid||!run.Grant.AcceptedHere(p))||!run.Grant.OwnsClaim(item)||
               !run.Grant.SameScope(db,target.Uid,DateTimeOffset.UtcNow))return false;
            var live=db.NativePosts(target.Uid);
            var checking=db.NativeReviews(target.Uid);
            return live.Contains(target)&&peers.Values.All(p=>live.Contains(p.Post)&&checking.Contains(p.Review)&&
                run.Grant.CoversEpisode(p.Post.Collection,p.Post.Episode));
        }
    }
}
