using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class CreatorWorkspace {
    CreatorWorkflowIssueSnapshot? lastWorkflowIssue;
    WorkerRenderActivity? workerRender;
    internal void ObserveWorkerRender(WorkerRenderActivity? current){
        var prior=workerRender;
        workerRender=current;
        if(closed||current==null||!current.CompletedSince(prior)||slot is not {Continuous:true}||
            flowOwner?.PreparingFlow!=true||CreatorProfile.Paused)return;
        // The worker writes a durable proof first. Its completion is only a
        // signal. Re-ranking, permissions, frequency and quota still apply.
        renderReady=true;
        if(running!=null&&slot is {Continuous:true} permit&&client?.Account is {} owner){
            refreshSeriesPreparation=true;
            BeginParallelReview(permit,owner,queue.Current);
        }
        if(running==null&&!controlling)
            ScheduleDirectoryRetry(retryDirectoryAt??DateTimeOffset.UtcNow.AddSeconds(1));
    }
    internal CreatorWorkflowRuntimeSnapshot CaptureWorkflowRuntime(){
        // This method only copies dispatcher-owned fields. No network, credentials,
        // permission grants, database writes, or queue reconstruction occurs here.
        var now=DateTimeOffset.UtcNow;
        bool loggedIn=client?.Account!=null,armed=slot!=null,paused=CreatorProfile.Paused;
        var quota=CurrentQuota;
        var frequency=postingFrequencyUntil>now?postingFrequencyUntil:null;
        string gateState=closed?"closed":paused?"paused":VerificationPending?"verificationWait":!loggedIn?"loginRequired":
            startRequested&&!armed?"starting":autoState is "held" or "cancelled"?"held":
            !armed?"unarmed":uploadScopePaused?"uploadPaused":quota!=null?"quotaWait":frequency!=null?"frequencyWait":preuploadUntil>now?"preuploadWait":"open";
        var gate=new CreatorWorkflowGateSnapshot(gateState,gateState!="open",armed,loggedIn,paused,
            gateState switch{
                "closed"=>"工作台已关闭。","loginRequired"=>"当前未登录。","paused"=>"自动操作已暂停。",
                "unarmed"=>"未开启自动投稿授权。","uploadPaused"=>UploadOnlyPause,"quotaWait"=>QuotaLabel(quota!.Value),
                "preuploadWait"=>PreuploadLabel(preuploadUntil!.Value),
                "verificationWait"=>VerificationLabel,"starting"=>"已保留启动请求，正在核对启动条件。",
                "frequencyWait"=>FrequencyHoldLabel(frequency!.Value),"held"=>automaticHint.Text,_=>""
            },quota,frequency,gateState=="verificationWait"?armed?NextReadAt??verification.Until:verification.Until:reconnectAt??NextReadAt);
        var stages=(flowOwner?.PreparationStages??[]).ToList();
        foreach(string stage in new[]{"sourceWatch","download"})
            if(stages.All(x=>x.Stage!=stage))stages.Add(new(stage,"notObserved",false,null,
                "未连接准备工作台，当前活动未观察。",now));
        var local=queue.LocalActivitySnapshot;
        var worker=workerRender is {Job:>0} observation&&observation.At<=now&&now-observation.At<TimeSpan.FromSeconds(10)?
            observation:null;
        bool cutting=splitRendering.Length>0;
        bool desktopRender=cutting||concurrentEncoding||reviewRenderRunning||local?.State==CreatorQueueWorkflowStates.Rendering;
        bool rendering=desktopRender||worker!=null;
        var renderLabel=cutting?splitRendering+(concurrentEncoding?" · "+concurrentStatus:""):
            concurrentEncoding?concurrentStatus:reviewRenderRunning?reviewNote.Text:
            local?.State==CreatorQueueWorkflowStates.Rendering?local.Title:
            ParallelReviewRunning?concurrentStatus:"当前未观察到工作台出片任务。";
        if(worker!=null)renderLabel=desktopRender?worker.Label+" · "+renderLabel:worker.Label;
        stages.Add(new("render",rendering?"rendering":ParallelReviewRunning?"checking":"idle",flowOwner?.PreparingFlow==true||rendering,
            rendering,renderLabel,now));
        // A foreground original edit owns the same account lane as uploads.
        // Report its transfer once, under revision. Independent uploads remain
        // visible when a background edit is transferring at the same time.
        var foreground=foregroundEdit is {} row?queue.EditObservation(row):null;
        bool transferring=!cutting&&autoState=="transferring"&&editTransferTitle=="";
        stages.Add(new("upload",cutting?"preparingParts":transferring?"transmitting":gate.SubmissionBlocked?gate.State:editTransferTitle!=""?"idle":autoState,
            armed,transferring,cutting?"正在切分本集，核对所有 P 后合为一稿提交。":editTransferTitle!=""?"正在编辑原稿，当前没有独立的新稿传输。":
                transferring&&queue.Current is {} current?$"{current.Title} · {StageLabel}":gateState=="uploadPaused"?UploadOnlyPause:StageLabel,now,gate.NextCheckAt));
        if(parallelSeries is {} parts)
            stages.Add(new("splitUpload",parts.State,armed,true,parts.Label,now,gate.NextCheckAt));
        var edit=parallelEdit;
        stages.Add(new("revision",edit?.State??foreground?.State??(editTransferTitle!=""?"editing":"idle"),armed,
            edit!=null||editTransferTitle!="",edit!=null?(edit.Row==null?"":edit.Row.Title+" · ")+edit.Message:
            editTransferTitle!=""?(foreground?.Stage??"编辑原稿")+" · "+editTransferTitle+(splitUploading.Length>0?" · "+splitUploading:"")+
                (foreground?.State=="transmitting"&&!bar.IsIndeterminate&&bar.Value>0?$" · {bar.Value:P0}":""):parallelEditResult,now));
        // The live job stops the periodic timer while it performs a targeted
        // receipt read. That does not mean receipt handling is stopped: the
        // active job is the reader in that interval. Reflect the actual
        // lifecycle so monitoring does not report a false idle stage.
        bool receiptEnabled=timer.IsEnabled||running!=null;
        stages.Add(new("receipt",receiptEnabled?"watching":"idle",receiptEnabled,running!=null,
            focusedLabel.Length>0?focusedLabel.TrimStart(' ','·'):running!=null?$"正在定点回查；当前记录 {receiptCount} 条回执。":$"当前记录 {receiptCount} 条回执；瞬时回查活动未观察。",now,NextReadAt));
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
