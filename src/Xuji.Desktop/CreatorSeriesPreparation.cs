using System.IO;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class CreatorWorkspace {
    bool splitReviewTurn,refreshSeriesPreparation;
    // A local/Worker render can finish while the existing upload still owns
    // the foreground queue. Rebuild a read-only projection off the dispatcher.
    static SeriesPartRequest? FindNewSeriesCandidate(string database,long uid,NativeAutoSlot permit,
        CreatorDirectory directory,CreatorQueueItem? transmitting,PriorityMode priority,bool ascending,CancellationToken ct){
        using var db=new Store(database);
        if(!permit.SameWorkflow(db,uid,DateTimeOffset.UtcNow))return null;
        var policies=db.SeriesSplitSettings(uid).Where(s=>s.Collection>0).Select(s=>s.Collection.ToString()).ToHashSet();
        var singles=db.EpisodePostingModes(uid).Select(s=>(s.Collection.ToString(),s.Episode)).ToHashSet();
        if(policies.Count==0&&singles.Count==0)return null;
        var snapshot=NativeLibraryQueue.BuildForPreparation(db,directory,uid,permit,ct,transmitting).Snapshot;
        var order=permit.PriorityTurn;
        var queue=new CreatorQueueIndex(snapshot.Queue.Items.Select(x=>(order.Allows(x)||order.Order.RequiredRank<int.MaxValue)&&
            (policies.Contains(x.Collection)||singles.Contains((x.Collection,x.Episode)))&&
            x.Fresh!=null&&x.Fresh.Local?.HeldSplit==null&&permit.Includes(x)&&long.TryParse(x.Collection,out long id)&&
            !UploadingEpisode(transmitting,id,x.Episode)&&!permit.IsClaiming(id,x.Episode)?x:x with{Enabled=false}).ToArray());
        var manual=db.ManualUploadQueue(uid);
        var positions=manual.ToDictionary(x=>x.Collection+"/"+x.Episode,x=>x.Position);
        var pick=CreatorSelection.PickForPreparation(permit,uid,queue,snapshot.Titles.Plans,snapshot.Titles.History,DateTimeOffset.Now,
            directory:directory,cancellation:ct,byCollection:NativeAlias.Index(db,directory),receipts:db.NativePosts(uid),
            ascending:ascending,manualOrder:positions,
            removed:manual.Where(x=>x.Removed).Select(x=>x.Collection+"/"+x.Episode).ToHashSet(),priorityMode:priority,priorityTarget:order.Order.Rank);
        if(pick.Next==null)return null;
        var series=AutoQueuePanel.SeriesQueue.Build(db,uid,permit,ref pick,ct,snapshot,positions,true,order.Order);
        return AutoQueuePanel.SeriesQueue.PreparationGroup(series.PreparationOrder(pick),order).FirstOrDefault();
    }
    async Task<bool> PrepareSeriesCandidate(NativeAutoSlot permit,NativeIdentity owner,RenderWork work,
        Func<bool> current,Func<RenderTarget,Task<bool>> reserve,IProgress<string> progress,CancellationToken ct){
        if(!work.Split||!current()||!permit.PreparedSeries.Empty)return false;
        async Task<bool> Reserve(SeriesPartRequest candidate)=>candidate.Uid==owner.Uid&&queue.MayPrepareSeries(permit,candidate.Item)&&permit.Includes(candidate.Item)&&
            permit.EpisodeReady(candidate.Item.Collection,candidate.Item.Episode,DateTimeOffset.UtcNow)&&
            await reserve(new(candidate.Collection,candidate.Item.Episode,
                candidate.Item.Fresh!.Local?.Raw.Path??candidate.Item.File,candidate.Item.File));
        SeriesPartRequest? request=null;
        // A private read released a reservation that the foreground plan
        // still shows as pending. Do not consume an older candidate first.
        bool rebuild=recheckSeriesFirst||refreshSeriesPreparation&&queue.PreferPriorityRender;
        recheckSeriesFirst=false;
        if(!rebuild)foreach(var candidate in queue.PendingSeries){
            if(!current()||!permit.PreparedSeries.Empty)return false;
            if(await Reserve(candidate)){request=candidate;break;}
        }
        if(request==null&&refreshSeriesPreparation&&client?.Directory is {} directory){
            refreshSeriesPreparation=false;
            var transmitting=queue.Current;
            var priority=queue.Priority;
            var ascending=queue.Ascending;
            var fresh=await Task.Run(()=>FindNewSeriesCandidate(RuntimePaths.Database,owner.Uid,permit,
                directory,transmitting,priority,ascending,ct),ct);
            if(fresh!=null&&current()&&permit.PreparedSeries.Empty&&await Reserve(fresh))request=fresh;
        }
        if(request==null)return false;
        var active=client;
        var row=request.Item;
        var proof=row.Fresh!;
        var database=RuntimePaths.Database;
        work.Episode=" · "+row.Title;
        work.Status="正在核验整部名单分 P 原片"+work.Episode;
        work.Encoding=true;
        queue.RenderingSeries=request;
        var batch=new PreparedSeriesParts(request,permit.PreparedSeries);
        bool offered=false;
        try{
            queue.PublishWorkflowSnapshot();
            await Task.Run(async ()=>{
                using var db=new Store(database);
                void Guard(){
                    ct.ThrowIfCancellationRequested();
                    if(permit!=slot||active!=client||!ReferenceEquals(active?.Account,owner)||CreatorProfile.Paused||
                        db.Dispatch().Mode!=WorkMode.Prepare||!permit.EpisodeReady(row.Collection,row.Episode,DateTimeOffset.UtcNow)||
                        proof.Local!=null&&db.Intakes().Any(j=>j.Show==proof.ShowId&&j.Episode==row.Episode)||
                        !request.Allowed(db,permit))
                        throw new InvalidDataException("分 P 预制授权、队列或同集回执已变化。");
                }
                Guard();
                if(!proof.VerifyForPreparation(permit,owner.Uid,ct))throw new InvalidDataException("分 P 新集原片或成片凭据已变化。");
                await NativePartRender.RenderFreshAsync(database,owner.Uid,row,request.Recipe,progress,ct,Guard,batch)
                    .ConfigureAwait(false);
                Guard();
                if(!batch.Current(db))throw new InvalidDataException("分 P 输出位置、编码或片尾设置已变化。");
            },ct);
            if(!current())return false;
            using var latest=new Store(database);
            if(!queue.MayPrepareSeries(permit,row)||!request.Allowed(latest,permit)||!permit.PreparedSeries.Offer(batch))return false;
            offered=true;
            renderReady=true;
            splitReviewTurn=true;
            reviewNote.Text=$"分 P 预制完成 · {row.Title} · {batch.Parts.Length} P，等待重新排片。";
            TryStartParallelSeries(permit,owner,request);
            return true;
        }catch(Exception error)when(!offered&&!ct.IsCancellationRequested&&CreatorFreshProof.Rejected(error)){
            if(current()){
                permit.HoldEpisode(row.Collection,row.Episode,DateTimeOffset.UtcNow.AddMinutes(2));
                var issue=new CreatorFlowIssue("整部名单分 P 预制",proof.Subject,row.Episode);
                try{using var log=new Store(database);log.RecordCreatorIssue(issue,error,true);}catch(Exception){}
                reviewNote.Text=$"{row.Title} · {issue.Explain(error)}，暂缓本集，其他任务继续。";
                renderReady=true;
            }
            return false;
        }finally{
            if(!offered)batch.Dispose();
            work.Encoding=false;
            work.Target=null;
            renderSeats.Release(work.Lane);
            work.Episode="";
            queue.RenderingSeries=null;
            if(!closed)queue.PublishWorkflowSnapshot();
        }
    }
}
