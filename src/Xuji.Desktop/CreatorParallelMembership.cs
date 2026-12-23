using System.IO;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class CreatorWorkspace {
    internal static bool CanMaintainDuringUpload(NativePost post,CreatorQueueItem uploading,CreatorDirectory directory,long uid)=>
        post.Uid==uid&&post.Aid>0&&post.Collection.ToString(System.Globalization.CultureInfo.InvariantCulture)!=uploading.Collection&&
        post.Stage is "已受理" or "等待排序" or "入集待核" or "排序待核"&&
        directory.Videos.Any(v=>v.Aid==post.Aid&&v.Bvid==post.Bvid&&v.Title==post.Title&&v.State==0)&&
        directory.Seasons.Any(g=>g.Id==post.Collection&&g.Complete&&g.State==0);

    async Task<NativePost> SendWithMembership(NativeCreator active,NativeIdentity owner,NativeAutoSlot grant,
        CreatorDirectory directory,CreatorQueueItem uploading,Func<CancellationToken,Task<NativePost>> send,CancellationToken ct){
        using var write=CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var side=CancellationTokenSource.CreateLinkedTokenSource(ct);
        async Task Maintain(){
            try{await MaintainCollectionsDuringUpload(active,owner,grant,directory,uploading,side.Token);}
            catch(Exception ex)when(NativeCreator.NeedsLogin(ex)||NativeCreator.RequiresPause(ex)){
                write.Cancel();throw;
            }
        }
        var maintenance=Maintain();
        try{return await send(write.Token);}
        finally{
            side.Cancel();
            try{await maintenance;}
            catch(OperationCanceledException)when(side.IsCancellationRequested&&!ct.IsCancellationRequested){}
        }
    }

    // Keep the publishing snapshot immutable. Other collections can be maintained
    // while bytes are in flight; the active collection is reconciled at the next
    // handoff, so its section cannot change underneath its own publish guard.
    async Task MaintainCollectionsDuringUpload(NativeCreator active,NativeIdentity owner,NativeAutoSlot grant,
        CreatorDirectory directory,CreatorQueueItem uploading,CancellationToken ct){
        var visited=new HashSet<long>();
        try{
            for(int count=0;count<4;count++){
                ct.ThrowIfCancellationRequested();
                CheckTargetScope(active,owner,grant,ct);
                if(!ReferenceEquals(active.Directory,directory))return;
                using var db=new Store(RuntimePaths.Database);
                var excluded=db.ManualSeasonExclusions(owner.Uid);
                var now=DateTimeOffset.UtcNow;
                var candidate=db.NativePosts(owner.Uid).Where(p=>!visited.Contains(p.Aid)&&grant.HasCollection(p.Collection)&&
                    CanMaintainDuringUpload(p,uploading,directory,owner.Uid)&&!excluded.Contains((p.Collection,p.Aid))&&
                    recheckAfter.GetValueOrDefault((owner.Uid,p.Aid))<=now).OrderBy(p=>p.Updated).FirstOrDefault();
                if(candidate==null)return;
                visited.Add(candidate.Aid);
                try{await TrackMembershipWrite("上传期间回查合集",()=>
                    FollowReceipts(active,owner,directory,ct,new HashSet<long>{candidate.Aid},background:true));}
                finally{
                    // A cancellation may land after a durable pending marker or
                    // a remote write. Require a fresh member read at handoff even
                    // when no acknowledgement reached the presenter.
                    membershipChangedAt=DateTimeOffset.UtcNow;
                    changedCollections.Add(candidate.Collection);
                }
                if(count<3)await Task.Delay(TimeSpan.FromSeconds(2),ct);
            }
        }catch(OperationCanceledException)when(ct.IsCancellationRequested){}
        catch(Exception ex)when(!NativeCreator.NeedsLogin(ex)&&!NativeCreator.RequiresPause(ex)&&
            ex is IOException or InvalidOperationException or System.Net.Http.HttpRequestException or TimeoutException){
            if(closed||active!=client||slot!=grant||ct.IsCancellationRequested)return;
            using var db=new Store(RuntimePaths.Database);
            db.RecordCreatorIssue(new CreatorFlowIssue("上传期间并行入集与核序"),ex,true);
            reviewNote.Text="合集后处理暂缓，保留回执；当前上传继续。";
        }
    }
}
