using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class AutoQueuePanel {
    // A single account can have an original edit in flight beside a normal
    // upload. Never derive this from the existence of a revision file alone.
    sealed record EditWork(NativeReview Row,string Phase);
    readonly Dictionary<long,EditWork> edits=[];
    static bool SameEdit(NativeReview a,NativeReview b)=>a.Uid==b.Uid&&a.Aid==b.Aid&&a.Bvid==b.Bvid&&
        a.Collection==b.Collection&&a.Episode==b.Episode&&a.Title==b.Title;

    internal int? EditSequence(NativeReview row){
        if(closed||uid!=row.Uid||!row.Restricted||row.Edit!=null||row.PendingEdit!=null||directory==null||
           Scope is not {Continuous:true} grant||!grant.ValidAt(DateTimeOffset.UtcNow)||
           !grant.EpisodeReady(row.Collection.ToString(),row.Episode,DateTimeOffset.UtcNow)||
           !grant.HasCollection(row.Collection))return null;
        var number=0;
        foreach(var candidate in plannedEdits){
            if(candidate.Edit!=null||edits.ContainsKey(candidate.Aid)||
               !grant.PriorityTurn.Allows(candidate.Collection,candidate.Episode))continue;
            number++;
            if(candidate==row)return number;
        }
        return null;
    }
    internal (string State,string Stage,string Reason,bool Active)? EditObservation(NativeReview row){
        if(closed||uid<=0||uid!=row.Uid||row.Aid<=0)return null;
        if(edits.TryGetValue(row.Aid,out var work)&&SameEdit(work.Row,row)){
            return work.Phase switch{
                "checking"=>("checking","核对编辑条件","正在核对原稿、成片和编辑权限。",true),
                "transmitting"=>("transmitting","编辑传输中","正在向原稿传输修订视频。",true),
                "waitingCommit"=>("waitingCommit","编辑待提交","修订视频已传完，等待提交前核对。",true),
                "submitting"=>("submitting","编辑提交中","正在提交原稿编辑，等待平台答复。",true),
                _=>null
            };
        }
        if(row.PendingEdit is {} pending)return pending.Accepted
            ?("awaitingReadback","编辑已受理","平台已受理编辑，等待读回原稿的新视频编号。",false)
            :("awaitingReadback","编辑回执待核","尚未确认平台受理，等待核对原稿的视频编号。",false);
        if(EditSequence(row) is {} order)
            return ("queued","待编辑 "+order,$"原稿修订顺序第 {order} 位，成片已就绪，传输前会再核对编辑条件。",false);
        if(row.Edit is not {} saved||!saved.Matches(row))return null;
        return saved.Phase switch{
            NativeTrafficEdit.Waiting when saved.Accepted!=null=>("awaitingReadback","等待复查",saved.Label,false),
            NativeTrafficEdit.Editing=>("awaitingReadback","编辑回执待核",saved.Label,false),
            _=>null
        };
    }
    internal void SetEditActivity(NativeReview row,string phase){
        if(closed||uid!=row.Uid||row.Aid<=0)return;
        if(edits.TryGetValue(row.Aid,out var prior)&&SameEdit(prior.Row,row)&&prior.Phase==phase)return;
        edits[row.Aid]=new(row,phase);
        PublishWorkflowSnapshot();
    }
    internal void EndEditActivity(NativeReview row){
        if(!edits.TryGetValue(row.Aid,out var prior)||!SameEdit(prior.Row,row))return;
        edits.Remove(row.Aid);
        if(!closed&&row.Uid==uid)PublishWorkflowSnapshot();
    }

    // Project onto the grid and MCP together. Leave the executable queue and
    // its original choices unchanged; the submit path owns the actual claim.
    bool editRowsShown;
    static CreatorQueueWorkflowItem ProjectEdit(CreatorQueueWorkflowItem existing,NativeReview review,
        (string State,string Stage,string Reason,bool Active) edit){
        var state=edit.State switch{
            "transmitting"=>CreatorQueueWorkflowStates.Transmitting,
            "awaitingReadback"=>CreatorQueueWorkflowStates.AwaitingReceipt,
            _=>CreatorQueueWorkflowStates.Editing
        };
        return existing with{
            State=state,Stage=edit.Stage,UploadState=edit.State,BlockingReason=edit.Reason,
            Active=edit.Active,ExecutionSequence=null,RemovedSequence=null,ControlKey=null,
            Review=false,Enabled=false,HasReceipt=true,RenderState="done",
            SourceFileName=Leaf(review.Input?.File),OutputFileName=Leaf(review.Output)
        };
    }
    // A refresh disables every action on the old directory, but an existing
    // transfer may still be reading its file. Keep just that observation.
    CreatorQueueWorkflowSnapshot DuringRefresh(CreatorQueueWorkflowSnapshot snapshot){
        if(snapshot.AccountUid!=uid||edits.Count==0&&primaryObservation==null&&seriesObservation==null){
            ShowEditRows(null);
            return snapshot;
        }
        var changed=new Dictionary<(string,int),CreatorQueueWorkflowItem>();
        var items=snapshot.Items.ToArray();
        for(int i=0;i<items.Length;i++){
            if(ProjectTransfer(items[i]) is {} transfer)
                items[i]=changed[(transfer.Collection,transfer.Episode)]=transfer;
        }
        foreach(var work in edits.Values){
            var row=work.Row;
            if(EditObservation(row) is not {Active:true} edit)continue;
            var key=(row.Collection.ToString(),row.Episode);
            int i=Array.FindIndex(items,x=>x.Collection==key.Item1&&x.Episode==key.Item2&&
                (x.Title==row.SubmittedTitle||x.Title==row.Title));
            if(i>=0)items[i]=changed[key]=ProjectEdit(items[i],row,edit);
        }
        ShowEditRows(changed.Count>0?changed:null);
        return changed.Count==0?snapshot:snapshot with{
            Items=items,Groups=BuildWorkflowGroups(items),HeldCount=items.Count(x=>x.State==CreatorQueueWorkflowStates.Blocked),
            ExecutableCount=items.Count(x=>x.ExecutionSequence!=null),RemovedCount=items.Count(x=>x.RemovedSequence!=null),
            NeedsReviewCount=items.Count(NeedsWorkflowReview)
        };
    }
    void ProjectEdits(Dictionary<(string Collection,int Episode),CreatorQueueWorkflowItem> rows,
        IReadOnlyDictionary<long,NativeReview> reviews){
        Dictionary<(string,int),CreatorQueueWorkflowItem>? changed=null;
        foreach(var post in workflowPosts){
            if(post.Uid!=uid||!reviews.TryGetValue(post.Aid,out var review)||
               !MatchesReviewIdentity(review,post)||EditObservation(review) is not {} edit)continue;
            var key=(post.Collection.ToString(),post.Episode);
            if(!rows.TryGetValue(key,out var existing))continue;
            rows[key]=(changed??=[])[key]=ProjectEdit(existing,review,edit);
        }
        // The visible upload order remains pinned during a claim. In the
        // plan and the monitor, only unclaimed work gets an executable number.
        // Keep this overlay reversible when the local task or claim ends.
        var now=DateTimeOffset.UtcNow;
        foreach(var original in visiblePlanRows){
            var key=(original.Collection,original.Episode);
            if(!rows.TryGetValue(key,out var result))continue;
            if(changed?.ContainsKey(key)!=true&&ProjectTransfer(result) is {} transfer)
                rows[key]=result=transfer;
            if(result.Active&&(result.ExecutionSequence!=null||result.RemovedSequence!=null)){
                if(result.State is CreatorQueueWorkflowStates.Ready or CreatorQueueWorkflowStates.Parked)
                    result=result with{State=CreatorQueueWorkflowStates.Preparing,Stage="核对投稿资料",
                        BlockingReason="已领取，等待传输状态。"};
                rows[key]=result=result with{ExecutionSequence=null,RemovedSequence=null,ControlKey=null,Enabled=false};
            }
            if(Scope is {Continuous:true} permit&&
               result is {Active:false,State:CreatorQueueWorkflowStates.Ready,ExecutionSequence:>0,RemovedSequence:null})
                rows[key]=result=DispatchReady(permit,original.Item,now)?
                    ProjectPriorityWait(result,permit.PriorityTurn,PriorityRecheckAt,PriorityLocalRetryAt):
                    result with{ExecutionSequence=null,State=CreatorQueueWorkflowStates.Blocked,Stage="本集暂缓",
                        BlockingReason="当前集仍在等待复核，核验后重新排片。",ControlKey=null,Enabled=false};
            if(result.Active||original.Active!=result.Active||original.Sequence!=result.ExecutionSequence||
                original.RemovedSequence!=result.RemovedSequence||original.HasReceipt!=result.HasReceipt||
                result.HasReceipt&&(original.Stage!=result.Stage||original.Title!=result.Title||original.Reason!=result.BlockingReason))
                (changed??=[])[key]=result;
        }
        ShowEditRows(changed);
    }
    void ShowEditRows(Dictionary<(string,int),CreatorQueueWorkflowItem>? changed){
        if(changed==null){
            if(editRowsShown)SetPlanView(visiblePlanRows);
            editRowsShown=false;
            return;
        }
        var display=visiblePlanRows.Select(row=>changed.TryGetValue((row.Collection,row.Episode),out var result)?
            row with{Projected=true,State=result.State,Stage=result.Stage,Title=result.Title,
                Reason=result.State==CreatorQueueWorkflowStates.Completed&&result.BlockingReason.Length==0
                    ?PostProgress(result.Stage):result.BlockingReason,Source=result.SourceFileName,
                File=result.OutputFileName,Sequence=result.ExecutionSequence,RemovedSequence=result.RemovedSequence,
                Review=result.Review,Active=result.Active,Enabled=result.Enabled,HasReceipt=result.HasReceipt,
                Render=result.RenderState,Upload=result.UploadState}:row).ToArray();
        if(!projectedPlan.SequenceEqual(display))SetPlanView(display);
        editRowsShown=true;
    }
}
