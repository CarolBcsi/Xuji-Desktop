namespace Xuji.Core;

public sealed partial class Store {
    // A later public AID can be separated from the former member by
    // intermediate, rejected attempts. Walk only the accepted CID chain.
    internal NativeLinkedMember? SplitMemberChain(NativePost current,NativeReview child,CreatorDirectory batch,
        DirectorySeason season,DirectoryVideo member){
        if(!NativeRepairPlan.Complete(batch)||season.Id!=current.Collection||season.State!=0||
           member.State!=-2||!ReceiptIdentityMatches(current,child)||child.SeriesRound==null||
           season.Members.Count(a=>a==member.Aid)!=1||batch.Seasons.Any(g=>g.Id!=season.Id&&
               (g.Members.Contains(member.Aid)||g.Members.Contains(current.Aid)))||
           ExistingOrder.Episode(member.Title)!=current.Episode||PriorSeriesParts(current,child) is not {} parts)return null;
        var history=PreviousForCleanup(current.Uid).Where(p=>p.Collection==current.Collection&&p.Episode==current.Episode)
            .ToDictionary(p=>p.Aid);
        var reviews=NativeReviews(current.Uid).Where(r=>r.Collection==current.Collection&&r.Episode==current.Episode)
            .ToDictionary(r=>r.Aid);
        var manual=ProtectedForCleanup(current.Uid);
        var row=child;
        var post=current;
        var ids=parts.Select(p=>p.UploadedCid).ToHashSet();
        var chain=new HashSet<long>{post.Aid};
        while(row.Replaces is {Kind:null,EditUnavailable:false} link&&row.SeriesRound is {} accepted&&
              link.ShowId==accepted.Show&&link.Subject==accepted.Subject&&link.Season==accepted.Season&&
              chain.Add(link.OriginalAid)&&history.TryGetValue(link.OriginalAid,out var old)&&
              reviews.TryGetValue(old.Aid,out var prior)&&RefersTo(link,prior)&&ReceiptIdentityMatches(old,prior)&&
              old.Bvid!=post.Bvid&&old.Updated<=post.Updated&&!manual.Contains(old.Aid)&&
              prior.SubmittedTitle==post.Title&&prior.NewSplitSubmission&&prior.ManualSource==null&&
              prior.PendingEdit==null&&HasCorrectableSplitProof(old,prior)&&
              PriorSeriesParts(old,prior) is {} previous&&previous.All(p=>ids.Add(p.UploadedCid))&&
              SeriesHistoryStep(accepted,post,prior,old)){
            if(old.Aid==member.Aid){
                if(!prior.RestartPublishedSplit||member.Title!=old.Title||member.Bvid!=old.Bvid||
                   member.Reason!=prior.Reason||NativeReview.SubmissionForbidden(member.Reason)||
                   RemovedCopyrightReason(member.Reason)||RecordedCopyright(old.Uid).ContainsKey(old.Aid))return null;
                return new(old,current,prior,child){ReturnedSplit=true};
            }
            if(batch.Seasons.Any(g=>g.Members.Contains(old.Aid))||batch.Videos.Any(v=>
                (v.Aid==old.Aid||v.Bvid==old.Bvid)&&(v.Aid!=old.Aid||v.Bvid!=old.Bvid||v.Title!=old.Title||
                    v.State!=-2||v.Reason!=prior.Reason)))return null;
            post=old;
            row=prior;
        }
        return null;
    }

    internal NativeLinkedMember? ReturnedSplitMember(NativePost post,NativeReview row,CreatorDirectory batch,
        DirectorySeason season,DirectoryVideo prior,ShowRow owner,NativeAlias.Names names,NativeCreator reader){
        if(row is not {Action:NativeReview.Public,Passed:true,PendingEdit:null,Replaces.Kind:null}||
           !reader.VerifiedSince(batch,post.Aid,post.Updated,post.Collection)||
           !names.Usable||!names.Exact(season.Title)||!names.Exact(ExistingOrder.Stem(post.Title))||
           ExistingOrder.Episode(post.Title)!=post.Episode||ExistingOrder.Special(post.Title)||
           batch.Seasons.Any(g=>g.Id!=season.Id&&(names.Exact(g.Title)||names.Hint(g.Title)>=.82))||
           SplitMemberChain(post,row,batch,season,prior) is not {} pair||!pair.Authorized(this,owner,batch))return null;
        var videos=batch.Videos.ToDictionary(v=>v.Aid);
        if(!videos.TryGetValue(post.Aid,out var published)||published.Bvid!=post.Bvid||published.Title!=post.Title||
           !NativeTrafficEdit.Normal(published))return null;
        var numbers=new HashSet<int>();
        foreach(long aid in season.Members){
            var v=videos[aid];
            int number=ExistingOrder.Episode(v.Title);
            if(number<=0||ExistingOrder.Special(v.Title)||!names.Exact(ExistingOrder.Stem(v.Title))||
               v.State is not (0 or -4 or -2)||aid!=post.Aid&&!numbers.Add(number))return null;
        }
        // A third public, processing or unrelated copy cannot be hidden.
        var remaining=RevisionDirectory(post.Uid,batch,post.Collection);
        foreach(var video in remaining.Videos){
            if(video.Aid==prior.Aid||video.Aid==post.Aid)continue;
            int number=ExistingOrder.Episode(video.Title);
            if(number!=0&&number!=post.Episode)continue;
            var stem=ExistingOrder.Stem(video.Title);
            if(names.Exact(stem)||names.Hint(stem)>=.82)return null;
        }
        return pair;
    }

    // If the first new AID itself fails review before joining, the old
    // member still occupies the episode. Ignore it only in the duplicate
    // projection for this exact descendant, never in the account directory.
    long PendingSplitMember(NativeReview target,CreatorDirectory directory){
        if(!target.NewSplitSubmission||target.Replaces is not {Kind:null}||!target.HadPublicReceipt||
           directory.Seasons.Where(s=>s.Id==target.Collection).ToArray() is not [{State:0} season])return 0;
        var members=season.Members.ToHashSet();
        if(directory.Videos.Where(v=>v.State==-2&&v.Aid!=target.Aid&&members.Contains(v.Aid)&&
           ExistingOrder.Episode(v.Title)==target.Episode).ToArray() is not [var prior]||
           NativePosts(target.Uid).SingleOrDefault(p=>p.Aid==target.Aid) is not {} post)return 0;
        return SplitMemberChain(post,target,directory,season,prior)!=null?prior.Aid:0;
    }
}
