using System.IO;
using System.Text.RegularExpressions;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class AutoQueuePanel {
    Dictionary<NativePost,DateTimeOffset> priorityRechecks=[];
    Dictionary<NativePost,DateTimeOffset> priorityLocalRetries=[];
    internal DateTimeOffset? PriorityRecheckAt {get;private set;}
    internal DateTimeOffset? PriorityLocalRetryAt {get;private set;}
    void ClearPriorityWaits(){
        priorityRechecks=[];
        priorityLocalRetries=[];
        PriorityRecheckAt=PriorityLocalRetryAt=null;
    }
    internal void RefreshPriorityRechecks(Store db,NativeAutoSlot permit,UploadPriorityOrder order){
        ClearPriorityWaits();
        if(uid<=0||!order.Any||directory==null||!ReferenceEquals(permit,Scope))return;
        priorityLocalRetries=db.PriorityInterruptedTransfers(uid,directory,permit,order,NativePlan);
        if(!workflowPosts.Any(p=>p.Uid==uid&&p is {Stage:"未提交，待复核",Aid:0,Bvid:""}&&
            order.Rank(p.Collection,p.Episode)!=int.MaxValue))return;
        priorityRechecks=db.PriorityPreuploadRechecks(uid,directory,permit,order);
    }
    internal const string PriorityWaitStage="等待优先项目";
    internal static string PriorityWaitReason(DateTimeOffset? recheck,DateTimeOffset? localRetry=null,UploadPriorityTurn? turn=null)=>
        localRetry is {} retry&&(recheck==null||retry<recheck)?
        $"优先稿件传输中断，尚未提交。{retry.ToLocalTime():MM-dd HH:mm:ss} 后重新排片，仍需核实本次回执。":
        recheck is {} due?
        $"优先稿申请上传地址时收到 HTTP 406，尚未提交。{due.ToLocalTime():MM-dd HH:mm:ss} 后先核对完整目录，同集无冲突再排片。":
        turn!=null&&turn.First>=0&&turn.First<turn.Order.Targets.Count&&turn.Order.Targets[turn.First] is {WholeSeries:true} target?
            "整部优先 · "+(turn.Order.Report(target.Collection)?.Summary??"等待核对已播集和合集。")+" 详见「管理优先」。":
            "优先项目正在准备或传输，完成后继续原排片。";
    // This is a reversible projection. Keep the saved order and the actual
    // authorization untouched while omitting currently unavailable positions.
    internal static CreatorQueueWorkflowItem ProjectPriorityWait(CreatorQueueWorkflowItem item,UploadPriorityTurn turn,
        DateTimeOffset? recheck=null,DateTimeOffset? localRetry=null){
        if(item is not {Active:false,State:CreatorQueueWorkflowStates.Ready,ExecutionSequence:>0,RemovedSequence:null}||
           turn.Allows(item.Collection,item.Episode))return item;
        return item with{ExecutionSequence=null,Stage=PriorityWaitStage,
            BlockingReason="已保留上传顺序。"+PriorityWaitReason(recheck,localRetry,turn),ControlKey=null,Enabled=false};
    }
    UploadPriorityOrder uploadOrder=UploadPriorityOrder.Empty;
    internal event Action? PriorityTargetsChanged;
    // The desktop command transports its snapshot verbatim. Reject the entire
    // label if a malformed title resembles a path, URL or credential, including
    // when it is embedded in the summary or the acknowledgement.
    static readonly Regex privatePriorityName=new(
        @"[\\\p{Cc}\p{Cf}]|://|^[./~]*\/|[a-z]:/|www\.|[?&][a-z_]+=|[\w.-]+@[\w.-]+\."+
        @"|authorization|bearer\s|cookie\s*[:=]|sessdata|bili_jct|csrf|voucher|(?:access|refresh)[_-]?(?:key|token)"+
        @"|(?:token|password|secret|session|auth|uid)\s*[:=]|\b(?:\d{8,20}|av\d{4,}|BV[a-z0-9]{8,})\b",
        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
    string PriorityName(UploadPriorityTarget target){
        var name=DisplayShow(target.Collection,target.Collection);
        return name.Length is 0 or >180||privatePriorityName.IsMatch(name)?"合集 "+target.Collection:name;
    }
    string PriorityLabel(UploadPriorityTarget target)=>PriorityName(target)+
        (target.Episode==0?target.ReadyOnly?" · 仅优先可投":" · 整部":" · 第 "+target.Episode+" 集");
    internal string WholePriorityWait => Scope?.PriorityTurn is {Active:true} turn&&
        turn.First>=0&&turn.First<turn.Order.Targets.Count&&turn.Order.Targets[turn.First] is {WholeSeries:true} target?
        PriorityName(target)+" · "+PriorityWaitReason(null,null,turn):"";
    internal string WaitingSeriesLabel {
        get{
            if(Current!=null||claimedItem!=null||RankingFailed||ranking!=null||directory==null||
               Scope?.PriorityTurn is not {Active:true} turn||turn.First<0||turn.First>=turn.Order.Targets.Count||
               turn.Order.Targets[turn.First] is not {WholeSeries:true} target||
               turn.Order.Report(target.Collection) is not {Waiting:true} report)return "";
            if(PriorityRecheckAt!=null||PriorityLocalRetryAt!=null)
                return PriorityWaitReason(PriorityRecheckAt,PriorityLocalRetryAt,turn);
            return $"整部优先 · {PriorityName(target)} · {report.WaitBreakdown}";
        }
    }
    internal string PrioritySummary=>!uploadOrder.Any?"":PriorityLabel(uploadOrder.Targets[0])+
        (uploadOrder.Targets.Count>1?$" 等 {uploadOrder.Targets.Count} 项":"");
    internal bool IsPriorityUpload(string collection,int episode)=>uploadOrder.Contains(collection,episode);
    internal object UploadPriorityTargets()=>new{
        // Keep the original public contract. Moderation evidence belongs only
        // to the local priority manager, never in this account snapshot.
        targets=uploadOrder.Targets.Select(t=>new{collection=t.Collection,episode=t.Episode,name=PriorityName(t)}).ToArray(),
        summary=PrioritySummary
    };
    string PriorityReason(CreatorQueueItem item,string previous){
        int rank=uploadOrder.Rank(item);
        if(rank==int.MaxValue)return previous;
        string prefix=uploadOrder.Targets[rank].Episode==0?"整部优先":"单集优先";
        return $"{prefix} {rank+1} · {previous}";
    }
    void ReviewUploadPriorities(Store db,UploadPriorityOrder order){
        // Revoke a stale completion result *before* refreshing. If evidence
        // becomes unreadable, later uploads must wait for the next good read.
        uploadOrder=order.HasWhole?new(order.Targets):order;
        if(Scope is {Continuous:true} grant)grant.PriorityTurn=UploadPriorityTurn.For(uploadOrder,[],grant.CurrentPriorityClaims());
        if(!order.HasWhole)return;
        try{uploadOrder=db.CheckSeriesPriorities(uid,uploadOrder,directory,manualSnapshot??[],NativePlan);}
        catch(Exception error)when(error is IOException or InvalidDataException or System.Text.Json.JsonException or
            Microsoft.Data.Sqlite.SqliteException or UnauthorizedAccessException){/* A missing proof remains closed. */}
    }
    internal Task<CreatorQueueControlResult> PrioritizeUploadAsync(string collection,int episode,bool clear)=>
        SaveUploadOrder(collection,episode,clear,null);
    async Task<CreatorQueueControlResult> SaveUploadOrder(string collection,int episode,bool clear,bool? readyOnly){
        string block=QueueEditBlock();
        if(block.Length>0||directory==null)return new(false,"blocked",block);
        if(collection==""&&(!clear||episode!=0)||collection!=""&&!ArchiveCapture.Id(collection)||
            episode is <0 or >100000)return new(false,"invalid","请指定有效的合集和集号。");
        if(!clear&&episode>0&&!visibleQueueRows.Any(row=>row.Item.Collection==collection&&
            row.Item.Episode==episode&&!IsCurrentTask(row.Item)))
            return new(false,"stale","只可选择上传顺序里尚未领取的集。");
        var account=uid;
        var captured=directory;
        queueEditBusy=true;
        try{
            // No await between the live identity check and the atomic write.
            using var db=new Store(RuntimePaths.Database);
            var order=db.ChangeUploadPriority(account,uploadOrder,collection,episode,clear,Scope,captured,readyOnly);
            uploadOrder=order;
            if(Scope is {Continuous:true} grant){
                ReviewUploadPriorities(db,order);
                // An in-progress upload owns Current. Update only unclaimed rows
                // in place and let the dispatcher revalidate at the next turn.
                RefreshPriorityRechecks(db,grant,uploadOrder);
                if(!order.Any)SortPendingPriority();
                ApplyQueueEdit();
                PriorityTargetsChanged?.Invoke();
            }else if(Scope==null){
                await Reload();
            }
            if(uid!=account||directory!=captured||closed)return new(false,"stale","目录已变，请重新读取当前优先列表。");
            if(RankingFailed)return new(false,"stale","优先顺序已保存，等待重新核对排片。");
            string message=clear?(order.Any?"已取消该项优先。":"已取消优先，恢复原排片。"):
                readyOnly==true?"本部改为仅优先可投，保留待处理项和原顺位。":
                readyOnly==false?"本部恢复整部优先，逐集核对已播范围。":
                $"优先处理 {PriorityLabel(order.Targets[0])}。已领取的任务不变。"+
                    (order.Targets[0].WholeSeries?"已播集公开入集并核序或明确排除后再接续其他作品。":"可投任务处理后继续原排片。");
            queueEditHint.Text=message;
            return new(true,clear?"cleared":"prioritized",message);
        }catch(Exception e)when(e is InvalidOperationException or ArgumentException or IOException or
            InvalidDataException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException){
            return new(false,"blocked",e is InvalidOperationException or ArgumentException?e.Message:"无法保存优先顺序，请核对本机资料库。");
        }finally{
            queueEditBusy=false;UpdateQueueEditControls();PublishWorkflowSnapshot();
        }
    }

    // Preserve parked and busy positions. A priority target is a rank over
    // the normal ordering and never overwrites manual positions on disk.
    void SortPendingPriority(IReadOnlySet<(string Collection,int Episode)>? pinned=null){
        if(workflowPick is not {} pick||visibleQueueRows.Length==0)return;
        var previous=visibleQueueRows;
        var manual=(manualSnapshot??[]).Where(x=>!x.Removed).ToDictionary(r=>(r.Collection,r.Episode),r=>r.Position);
        int Position(QueueRow x)=>manual.GetValueOrDefault((x.Item.Collection,x.Item.Episode),
            x.Item.Fresh?.Local?.HeldSplit!=null?int.MinValue:int.MaxValue);
        // Read each claim once. A worker may finish while we rebuild the view.
        var fixedRows=previous.Where(row=>pinned?.Contains((row.Item.Collection,row.Item.Episode))==true||
            IsCurrentTask(row.Item)).ToHashSet();
        var sourceOrder=workflowIndex?.Items.Select((item,n)=>(item.Index,n))
            .GroupBy(x=>x.Index).ToDictionary(g=>g.Key,g=>g.First().n)??[];
        // Match MergeRevisions. Revision rows have no ordinary automatic
        // position, but must still rank ahead of new items in repair mode.
        var free=new Queue<QueueRow>(previous.Where(x=>!fixedRows.Contains(x))
            .OrderBy(x=>uploadOrder.Rank(x.Item)).ThenBy(Position)
            .ThenBy(row=>DispatchSettings.Rank(Priority,row.Item.Revision!=null?"补档":
                pick.KindsByIndex.GetValueOrDefault(row.Item.Index,"新增")))
            .ThenBy(row=>row.Item.Revision==null?0:1)
            .ThenBy(row=>row.Item.Revision==null?pick.AutomaticPositions.GetValueOrDefault(row.Item.Index,int.MaxValue):
                Ascending?row.Item.Episode:-row.Item.Episode)
            .ThenBy(row=>sourceOrder.GetValueOrDefault(row.Item.Index,int.MaxValue)));
        var selected=uploadRows.SelectedItem as QueueRow;
        visibleQueueRows=Numbered(previous.Select(row=>fixedRows.Contains(row)?row:free.Dequeue()));
        uploadRows.ItemsSource=visibleQueueRows;
        if(selected!=null)uploadRows.SelectedItem=visibleQueueRows.FirstOrDefault(r=>ReferenceEquals(r.Item,selected.Item));
    }
    internal UploadPriorityTurn BuildTurn(NativeAutoSlot permit,UploadPriorityOrder order,CreatorQueueItem[] choices,
        NativeQueuePlan? plan,NativeReview[] edits,SeriesQueue? currentSeries=null){
        PriorityRecheckAt=PriorityLocalRetryAt=null;
        var now=DateTimeOffset.UtcNow;
        if(!order.Any||!permit.Continuous||!permit.ValidAt(now))return UploadPriorityTurn.None;
        order=order.ForDirectory(uid,directory,manualSnapshot??[]);
        var parked=(manualSnapshot??[]).Where(x=>x.Removed).Select(x=>(x.Collection,x.Episode)).ToHashSet();
        var interrupted=priorityLocalRetries.Count==0?Array.Empty<NativeAutoSlot.InterruptedTransfer>():
            permit.InterruptedTransfers(uid,now).Where(x=>ReferenceEquals(permit,Scope)&&
                priorityLocalRetries.GetValueOrDefault(x.Post)==x.Until&&
                order.Rank(x.Post.Collection,x.Post.Episode)!=int.MaxValue&&
                !parked.Contains((x.Original.Collection,x.Post.Episode))&&
                (x.Cleared==null?workflowPosts.Contains(x.Post):!workflowPosts.Any(p=>
                    p.Collection==x.Post.Collection&&p.Episode==x.Post.Episode||p.Title==x.Post.Title))).ToArray();
        var waiting=priorityRechecks.Where(pair=>pair.Key.Uid==uid&&ReferenceEquals(permit,Scope)&&
            permit.CoversEpisode(pair.Key.Collection,pair.Key.Episode)&&
            !parked.Contains((pair.Key.Collection.ToString(),pair.Key.Episode))&&
            order.Rank(pair.Key.Collection,pair.Key.Episode)!=int.MaxValue&&workflowPosts.Contains(pair.Key)).ToArray();
        IEnumerable<(long,int)> Other(){
            foreach(var (post,_) in waiting)if(!order.ReadyOnly(post.Collection,post.Episode))yield return(post.Collection,post.Episode);
            foreach(var retry in interrupted)if(!order.ReadyOnly(retry.Post.Collection,retry.Post.Episode))yield return(retry.Post.Collection,retry.Post.Episode);
            if(plan!=null){
                foreach(var local in plan.Candidates(Priority,Ascending,permit))
                    if(!order.ReadyOnly(local.Collection,local.Raw.Episode)&&!parked.Contains((local.Collection.ToString(),local.Raw.Episode)))
                        yield return(local.Collection,local.Raw.Episode);
            }
            var deferred=edits.Length>0?DeferredEdits?.Invoke(uid):null;
            foreach(var edit in edits){
                string collection=edit.Collection.ToString();
                if(edit.Uid!=uid||parked.Contains((collection,edit.Episode))||deferred?.Contains(edit.Aid)==true||
                   !permit.EpisodeReady(collection,edit.Episode,now)||!permit.HasCollection(edit.Collection)||
                   edit.Edit!=null&&(!edit.CanSubmitLinked||!permit.SynopsisReady(collection,edit.Episode,now)))continue;
                yield return(edit.Collection,edit.Episode);
            }
            if(claimedItem is {} claimed&&long.TryParse(claimed.Collection,out var id)&&
               permit.CoversEpisode(id,claimed.Episode))yield return(id,claimed.Episode);
            if(TransmittingEdit?.Invoke() is {} flight&&flight.Uid==uid&&
               permit.CoversEpisode(flight.Collection,flight.Episode))yield return(flight.Collection,flight.Episode);
            foreach(var work in this.edits.Values)
                if(work.Row.Uid==uid&&work.Phase is ("checking" or "transmitting" or "waitingCommit" or "submitting")&&
                   permit.CoversEpisode(work.Row.Collection,work.Row.Episode))yield return(work.Row.Collection,work.Row.Episode);
            foreach(var t in permit.CurrentPriorityClaims())yield return t;
        }
        var turn=UploadPriorityTurn.For(order,choices.Where(x=>!parked.Contains((x.Collection,x.Episode))&&
            (!(currentSeries??seriesQueue).Waiting(x)||!long.TryParse(x.Collection,out var id)||!order.ReadyOnly(id,x.Episode))&&
            DispatchReady(permit,x,now)),Other());
        if(waiting.Length>0)PriorityRecheckAt=waiting.Where(pair=>turn.Allows(pair.Key.Collection,pair.Key.Episode))
            .Select(pair=>(DateTimeOffset?)pair.Value).Min();
        if(interrupted.Length>0)PriorityLocalRetryAt=interrupted.Where(x=>turn.Allows(x.Post.Collection,x.Post.Episode))
            .Select(x=>(DateTimeOffset?)x.Until).Min();
        return turn;
    }
    static bool DispatchReady(NativeAutoSlot permit,CreatorQueueItem row,DateTimeOffset now)=>
        permit.EpisodeReady(row.Collection,row.Episode,now)&&permit.SynopsisReady(row.Collection,row.Episode,now)&&
        (row.Fresh==null||permit.OriginReady(row.Fresh.Subject,now))&&
        (row.HistoricalCandidate==null||permit.OriginReady(row.HistoricalCandidate.Target.Subject,now));
    CreatorPick ForTurn(CreatorPick pick,UploadPriorityTurn turn){
        if(!turn.Active)return pick;
        var allowed=pick.Choices.Where(turn.Allows).ToArray();
        var next=pick.Next!=null&&turn.Allows(pick.Next)?pick.Next:allowed.FirstOrDefault();
        return pick with{Choices=allowed,Next=next,Eligible=allowed.Length,Kind=next==null?"":next.Revision!=null?
            "补档":pick.KindsByIndex.GetValueOrDefault(next.Index,"新增"),
            Basis=next==null?PriorityWaitReason(PriorityRecheckAt,PriorityLocalRetryAt,turn):pick.Basis};
    }
}
