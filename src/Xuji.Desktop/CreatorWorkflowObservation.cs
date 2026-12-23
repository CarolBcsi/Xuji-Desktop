using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class CreatorWorkspace {
    CreatorWorkflowIssueSnapshot? lastWorkflowIssue;
    internal CreatorWorkflowRuntimeSnapshot CaptureWorkflowRuntime(){
        // This method only copies dispatcher-owned fields. No network, credentials,
        // permission grants, database writes, or queue reconstruction occurs here.
        var now=DateTimeOffset.UtcNow;
        bool loggedIn=client?.Account!=null,armed=slot!=null,paused=CreatorProfile.Paused;
        var quota=CurrentQuota;
        var frequency=postingFrequencyUntil>now?postingFrequencyUntil:null;
        string gateState=closed?"closed":!loggedIn?"loginRequired":paused?"paused":autoState is "held" or "cancelled"?"held":
            !armed?"unarmed":quota!=null?"quotaWait":frequency!=null?"frequencyWait":"open";
        var gate=new CreatorWorkflowGateSnapshot(gateState,gateState!="open",armed,loggedIn,paused,
            gateState switch{
                "closed"=>"工作台已关闭。","loginRequired"=>"当前未登录。","paused"=>"自动操作已暂停。",
                "unarmed"=>"未开启自动投稿授权。","quotaWait"=>QuotaLabel(quota!.Value),
                "frequencyWait"=>FrequencyHoldLabel(frequency!.Value),"held"=>automaticHint.Text,_=>""
            },quota,frequency,NextReadAt);
        var stages=(flowOwner?.PreparationStages??[]).ToList();
        foreach(string stage in new[]{"sourceWatch","download"})
            if(stages.All(x=>x.Stage!=stage))stages.Add(new(stage,"notObserved",false,null,
                "未连接准备工作台，当前活动未观察。",now));
        var local=queue.LocalActivitySnapshot;
        bool rendering=ParallelReviewRunning||local?.State==CreatorQueueWorkflowStates.Rendering;
        stages.Add(new("render",rendering?"rendering":"idle",flowOwner?.PreparingFlow==true||rendering,
            rendering,rendering?(ParallelReviewRunning?reviewNote.Text:local!.Title):"当前未观察到工作台出片任务。",now));
        bool transferring=autoState=="transferring";
        stages.Add(new("upload",transferring?"transmitting":gate.SubmissionBlocked?gate.State:autoState,
            armed,transferring,StageLabel,now,gate.NextCheckAt));
        bool receiptEnabled=timer.IsEnabled;
        stages.Add(new("receipt",receiptEnabled?"watching":"idle",receiptEnabled,null,
            focusedLabel.Length>0?focusedLabel:$"当前记录 {receiptCount} 条回执；瞬时回查活动未观察。",now,NextReadAt));
        var membershipState=membershipWritesInFlight>0?"reconciling":
            membershipAuditLoading?"checkingPlan":membershipAuditOutstanding?"pending":"idle";
        var membershipDetail=membershipWritesInFlight>0?membershipWriteStage:membershipAuditNote.Text;
        stages.Add(new("membership",membershipState,receiptEnabled||armed,
            membershipWritesInFlight>0,membershipDetail,now,
            nextMembershipAudit>now?nextMembershipAudit:null));
        bool requested=!closed&&WorkflowStartRequested;
        string startState=closed?"closed":ContinuousRunning?"running":!requested?"none":
            !loggedIn?"loginRequired":paused?"paused":rights.SelectedIndex!=0?"rightsRequired":
            client?.Directory is null?"directoryRequired":waitingForFlow?"checking":
            slot is not null||running is not null||controlling?"workspaceBusy":"scheduled";
        var start=new CreatorWorkflowStartSnapshot(requested,startState,startState switch{
            "closed"=>"工作台已关闭，启动请求不再保留。",
            "running"=>"Bangumi 全流程已启动。",
            "none"=>"当前没有待处理的全流程启动请求。",
            "loginRequired"=>"已保留启动请求，等待本机已有账号核验或本人登录。",
            "paused"=>"已保留启动请求，等待解除自动操作暂停。",
            "rightsRequired"=>"已保留启动请求，等待在应用内确认发布权。",
            "directoryRequired"=>"已保留启动请求，等待账号目录就绪。",
            "checking"=>"正在核对启动条件或等待应用内确认；尚未取得投稿授权。",
            "workspaceBusy"=>"已保留启动请求，等待当前工作台操作结束。",
            _=>"已保留启动请求，等待原生启动入口继续核对。"
        });
        return new("live_desktop_memory",true,now,gate,stages.ToArray()){LastIssue=lastWorkflowIssue,StartRequest=start};
    }
}
