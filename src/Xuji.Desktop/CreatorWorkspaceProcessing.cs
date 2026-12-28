using System.IO;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class CreatorWorkspace {
    internal static string ProcessingError(Exception error)=>error switch{
        ArgumentException=>"稿件编号、页码或分 P 与当前列表不符，请重新选择。",
        _ when NativeCreator.NeedsLogin(error)=>"登录状态已失效，请核对当前投稿账号。",
        _ when NativeCreator.RequiresPause(error)=>"平台要求暂缓查询，已停止处理进度请求。",
        OperationCanceledException or TimeoutException=>"本次读取已取消或超时。",
        _=>"未能核实当前账号、稿件身份或处理进度。请核对目录后重试。"
    };

    async Task<ProcessingReport> ReadCreatorProcessing(long aid,int page,long? cid,CancellationToken ct){
        if(closed||client is not {Account:{} owner} active||CreatorProfile.Paused)
            throw new InvalidOperationException("当前不可查询。");
        var target=NativeCreator.ProcessingTarget(active.ObservedDirectory,aid,DateTimeOffset.UtcNow);
        var report=await active.InspectProcessingAsync(aid,page,cid,ct);
        ct.ThrowIfCancellationRequested();
        if(closed||client!=active||!ReferenceEquals(owner,active.Account)||CreatorProfile.Paused||
           NativeCreator.ProcessingTarget(active.ObservedDirectory,aid,DateTimeOffset.UtcNow)!=target)
            throw new InvalidDataException("账号或稿件已变化。");
        using var db=new Store(RuntimePaths.Database);
        return db.ProcessingPending(owner.Uid,target,out var prior) is {} receipt?
            report with{PendingEditObservation=Store.DescribeProcessing(report,receipt,prior)}:report;
    }

    async Task<CreatorReply> InspectCreatorProcessing(CreatorControlRequest request){
        CreatorReply Reply(bool ok,string state,string reason,object? snapshot=null)=>
            new(ok,state,reason,client?.Account!=null,slot!=null,running!=null||controlling,
                submit.IsEnabled,queue.Current?.Episode??0,receiptCount,snapshot){Workflow=CaptureWorkflowRuntime()};
        try{
            var args=request.Arguments;
            var names=new HashSet<string>(StringComparer.Ordinal);
            foreach(var field in args.EnumerateObject())
                if(field.Name is not ("aid" or "page" or "cid")||!names.Add(field.Name))throw new ArgumentException();
            var aid=RequiredLong(args,"aid",1,ProcessingData.MaxId);
            int page=names.Contains("page")?RequiredInteger(args,"page",1,ProcessingData.MaxPage):1;
            long? cid=names.Contains("cid")?RequiredLong(args,"cid",1,ProcessingData.MaxId):null;
            if(closed||client?.Account==null)return Reply(false,"loginRequired","请先登录投稿账号。");
            if(CreatorProfile.Paused)return Reply(false,"deferred","账号操作已暂停。");
            if(DirectoryState(client.ObservedDirectory)!="current")return Reply(false,"notSynced","需先取得当前账号的新鲜完整目录。");
            // A single status lookup should not occupy the command channel
            // for the long deadline used for media-related operations.
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(7));
            var report=await ReadCreatorProcessing(aid,page,cid,timeout.Token);
            bool partial=report.Audit==null||report.DetailIssue!=null;
            return Reply(true,partial?"partial":"ok",partial?"已读取分 P，部分处理信息暂不可用。":
                "已读取该稿的处理状态。转码进度不能证明编辑成功或已公开。",report);
        }catch(Exception error)when(error is not OutOfMemoryException){
            return Reply(false,error is ArgumentException?"invalid":NativeCreator.RequiresPause(error)?"deferred":
                NativeCreator.NeedsLogin(error)?"loginRequired":"unavailable",ProcessingError(error));
        }
    }

    readonly Dictionary<(long Uid,long Aid,long Cid),DateTimeOffset> processingObservationDue=[];
    DateTimeOffset nextProcessingObservation;

    // Only a scheduled, unsuccessful original-archive read can ask for a
    // supplementary observation. Do not await it on the upload scheduler.
    void ObservePendingProcessing(NativeCreator active,NativeIdentity owner,NativeAutoSlot grant,NativePost post,
        NativeEditReceipt receipt,NativeArchiveReadback read,CancellationToken ct){
        var now=DateTimeOffset.UtcNow;
        var key=(owner.Uid,post.Aid,receipt.Cid);
        if(ct.IsCancellationRequested||!grant.Continuous||!read.OwnerConfirmed||
           receipt.Cid<=0||now-receipt.Sent<TimeSpan.FromMinutes(1)||now<nextProcessingObservation||
           now<processingObservationDue.GetValueOrDefault(key))return;
        foreach(var expired in processingObservationDue.Where(p=>p.Value<=now).Select(p=>p.Key).ToArray())
            processingObservationDue.Remove(expired);
        processingObservationDue[key]=now.AddMinutes(15);
        nextProcessingObservation=now.AddMinutes(1);
        _=Observe();

        async Task Observe(){
            try{
                CheckTargetScope(active,owner,grant,ct);
                var target=NativeCreator.ProcessingTarget(active.ObservedDirectory,post.Aid,DateTimeOffset.UtcNow);
                using(var db=new Store(RuntimePaths.Database))
                    if(db.ProcessingPending(owner.Uid,target)!=receipt)return;
                var report=await active.InspectProcessingAsync(post.Aid,1,receipt.Cid,ct,read);
                CheckTargetScope(active,owner,grant,ct);
                using var saved=new Store(RuntimePaths.Database);
                saved.RecordProcessingObservation(owner.Uid,target,receipt,report);
            }catch(Exception error)when(error is not OutOfMemoryException){
                // No replay, publication decision or workflow pause on a
                // supplementary read. The native archive remains authoritative.
                if(NativeCreator.RequiresPause(error)||NativeCreator.NeedsLogin(error))
                    nextProcessingObservation=DateTimeOffset.UtcNow.AddMinutes(30);
            }
        }
    }
}
