using System.IO;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class AutoQueuePanel {
    UploadPriorityOrder uploadOrder=UploadPriorityOrder.Empty;
    internal event Action? PriorityTargetsChanged;
    string PriorityName(UploadPriorityTarget target)=>DisplayShow(target.Collection,target.Collection);
    string PriorityLabel(UploadPriorityTarget target)=>PriorityName(target)+
        (target.Episode==0?" · 整部":" · 第 "+target.Episode+" 集");
    internal string PrioritySummary=>!uploadOrder.Any?"":PriorityLabel(uploadOrder.Targets[0])+
        (uploadOrder.Targets.Count>1?$" 等 {uploadOrder.Targets.Count} 项":"");
    internal bool IsPriorityUpload(string collection,int episode)=>uploadOrder.Contains(collection,episode);
    internal object UploadPriorityTargets()=>new{
        targets=uploadOrder.Targets.Select(t=>new{collection=t.Collection,episode=t.Episode,name=PriorityName(t)}).ToArray(),
        summary=PrioritySummary
    };
    string PriorityReason(CreatorQueueItem item,string previous){
        int rank=uploadOrder.Rank(item);
        if(rank==int.MaxValue)return previous;
        string prefix=uploadOrder.Targets[rank].Episode==0?"整部优先":"单集优先";
        return $"{prefix} {rank+1} · {previous}";
    }
    internal async Task<CreatorQueueControlResult> PrioritizeUploadAsync(string collection,int episode,bool clear){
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
            var order=db.ChangeUploadPriority(account,uploadOrder,collection,episode,clear,Scope,captured);
            uploadOrder=order;
            if(Scope is {Continuous:true} grant&&workflowPick is {} pick){
                // An in-progress upload owns Current. Update only unclaimed rows
                // in place and let the dispatcher revalidate at the next turn.
                grant.PriorityTurn=BuildTurn(grant,order,pick.Choices,NativePlan,plannedEdits);
                SortPendingPriority();
                ApplyQueueEdit();
                PriorityTargetsChanged?.Invoke();
            }else if(Scope==null){
                await Reload();
            }
            if(uid!=account||directory!=captured||closed)return new(false,"stale","目录已变，请重新读取当前优先列表。");
            if(RankingFailed)return new(false,"stale","优先顺序已保存，等待重新核对排片。");
            string message=clear?(order.Any?"已取消该项优先。":"已取消优先，恢复原排片。"):
                $"优先处理 {PriorityLabel(order.Targets[0])}。已领取的任务不变，处理完可投集后继续原排片。";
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
    void SortPendingPriority(){
        if(workflowPick is not {} pick||visibleQueueRows.Length==0)return;
        var manual=(manualSnapshot??[]).Where(x=>!x.Removed).ToDictionary(r=>(r.Collection,r.Episode),r=>r.Position);
        int Position(QueueRow x)=>manual.GetValueOrDefault((x.Item.Collection,x.Item.Episode),
            x.Item.Fresh?.Local?.HeldSplit!=null||x.Item.Revision?.SingleSplit!=null?int.MinValue:int.MaxValue);
        var free=new Queue<QueueRow>(visibleQueueRows.Where(x=>!IsCurrentTask(x.Item))
            .OrderBy(x=>uploadOrder.Rank(x.Item)).ThenBy(Position)
            .ThenBy(x=>pick.AutomaticPositions.GetValueOrDefault(x.Item.Index,int.MaxValue)));
        var rows=visibleQueueRows.Select(x=>IsCurrentTask(x.Item)?x:free.Dequeue()).ToArray();
        visibleQueueRows=Numbered(rows);
        uploadRows.ItemsSource=visibleQueueRows;
    }
    UploadPriorityTurn BuildTurn(NativeAutoSlot permit,UploadPriorityOrder order,CreatorQueueItem[] choices,
        NativeQueuePlan? plan,NativeReview[] edits){
        if(!order.Any)return UploadPriorityTurn.None;
        IEnumerable<(long,int)> Other(){
            if(plan!=null){
                var parked=(manualSnapshot??[]).Where(x=>x.Removed).Select(x=>(x.Collection,x.Episode)).ToHashSet();
                foreach(var local in plan.Candidates(Priority,Ascending,permit))
                    if(!parked.Contains((local.Collection.ToString(),local.Raw.Episode)))yield return(local.Collection,local.Raw.Episode);
            }
            foreach(var edit in edits)yield return(edit.Collection,edit.Episode);
            foreach(var t in permit.CurrentPriorityClaims())yield return t;
        }
        return UploadPriorityTurn.For(order,choices,Other());
    }
    static CreatorPick ForTurn(CreatorPick pick,UploadPriorityTurn turn){
        if(!turn.Active)return pick;
        var allowed=pick.Choices.Where(turn.Allows).ToArray();
        var next=pick.Next!=null&&turn.Allows(pick.Next)?pick.Next:allowed.FirstOrDefault();
        return pick with{Choices=allowed,Next=next,Eligible=allowed.Length,Kind=next==null?"":next.Revision!=null?
            "补档":pick.KindsByIndex.GetValueOrDefault(next.Index,"新增"),
            Basis=next==null?"优先项目正在准备或传输，完成后继续原排片。":pick.Basis};
    }
}
