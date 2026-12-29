using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Windows.Controls;
using Xuji.Core;
using Xuji.Desktop;

static partial class Program {
    static async Task WorkflowStartChecks(){
        var host=(MainWindow)RuntimeHelpers.GetUninitializedObject(typeof(MainWindow));
        var studio=new ContentControl();
        Set(host,"StudioHost",studio);
        Set(host,"SourceHost",new ContentControl());
        Set(host,"StudioAccount",new Button());
        Set(host,"Pages",new WorkspacePages());
        var route=typeof(MainWindow).GetMethod("HandleCreatorCommandAsync",Flags);
        Check(route is not null,"冷工作区命令通过可测试的同一原生路由处理");
        async Task<JsonElement> Route(string command){
            var result=await (Task<CreatorReply>)route!.Invoke(host,[command])!;
            using var document=JsonDocument.Parse(result.Line());
            return document.RootElement.Clone();
        }
        var idle=await Route("status");
        Check(idle.GetProperty("state").GetString()=="offline"&&studio.Content is null,
            "仅查询冷工作区不会实例化工作区或申请登录");
        Set(host,"stopping",true);
        var stopping=await Route("start-workflow");
        Check(stopping.GetProperty("state").GetString()=="stopping"&&studio.Content is null,
            "主窗停止期间拒绝启动，不创建冷工作区");
        Set(host,"stopping",false);
        var accepted=await Route("start-workflow");
        var pane=studio.Content as CreatorWorkspace;
        Check(pane is not null&&accepted.GetProperty("ok").GetBoolean()&&
            accepted.GetProperty("state").GetString()=="starting"&&pane.WorkflowStartRequested&&
            ReferenceEquals(Read<MainWindow>(pane,"flowOwner"),host),
            "冷启动创建并附加原生工作区，保存同一次全流程启动意图");
        var pending=accepted.GetProperty("workflow").GetProperty("startRequest");
        Check(pending.GetProperty("requested").GetBoolean()&&pending.GetProperty("state").GetString()=="loginRequired"&&
            !accepted.GetProperty("armed").GetBoolean()&&pane!.CurrentUid==0&&Read<object?>(pane,"running") is null,
            "未登录的启动意图独立可读，不等于授予投稿权限或打开扫码登录");
        var repeated=await Route("start-workflow");
        Check(ReferenceEquals(studio.Content,pane)&&repeated.GetProperty("state").GetString()=="starting"&&
            repeated.GetProperty("workflow").GetProperty("startRequest").GetProperty("requested").GetBoolean(),
            "重复启动复用同一工作区及请求，不增加第二份授权");

        var projection=typeof(CreatorMcpServer).GetMethod("WorkflowRuntime",BindingFlags.Static|BindingFlags.NonPublic)!;
        JsonElement Project(JsonElement source){
            using var output=JsonDocument.Parse(JsonSerializer.Serialize(projection.Invoke(null,[source])));
            return output.RootElement.Clone();
        }
        var projected=Project(repeated).GetProperty("startRequest");
        Check(projected.GetProperty("requested").GetBoolean()&&projected.GetProperty("state").GetString()=="loginRequired"&&
            projected.GetProperty("reason").GetString()!.Length>0,
            "MCP 保留启动意图、当前等待状态与具体原因");
        using(var legacy=JsonDocument.Parse("{\"workflow\":{\"gate\":{}}}"))
            Check(Project(legacy.RootElement).GetProperty("startRequest").ValueKind==JsonValueKind.Null,
                "旧版缺少启动意图字段时保留未知，不伪造没有启动请求");
        using(var unsafeValue=JsonDocument.Parse("{\"workflow\":{\"gate\":{},\"startRequest\":{\"requested\":true,\"state\":\"E:\\\\private\\\\state\",\"reason\":\"Cookie: fixture-secret\",\"extra\":\"not-allowed\"}}}")){
            var safe=Project(unsafeValue.RootElement).GetProperty("startRequest");
            Check(safe.EnumerateObject().Count()==3&&safe.GetProperty("state").GetString()=="[本机路径]"&&
                safe.GetProperty("reason").GetString()=="[敏感详情已隐藏]"&&!safe.GetRawText().Contains("fixture-secret"),
                "MCP 启动状态只输出允许字段，并隐藏路径及凭据");
        }
        using var fixture=new DirectoryFixture();
        using var creator=new NativeCreator(fixture,fixture);
        typeof(NativeCreator).GetProperty(nameof(NativeCreator.Account))!.SetValue(creator,new NativeIdentity(99,"offline"));
        Set(pane!,"client",creator);
        var accountKnown=await Route("status");
        Check(accountKnown.GetProperty("workflow").GetProperty("startRequest").GetProperty("state").GetString()=="directoryRequired"&&
            !accountKnown.GetProperty("armed").GetBoolean(),
            "已有账号但目录未就绪时保留请求，明确等待目录且不自动取得授权");
        typeof(NativeCreator).GetProperty(nameof(NativeCreator.Directory))!.SetValue(creator,
            new CreatorDirectory(DateTimeOffset.UtcNow,[],[],1));
        Set(pane!,"waitingForFlow",true);
        var checking=await Route("status");
        Check(checking.GetProperty("workflow").GetProperty("startRequest").GetProperty("state").GetString()=="checking"&&
            checking.GetProperty("workflow").GetProperty("startRequest").GetProperty("requested").GetBoolean()&&
            !checking.GetProperty("armed").GetBoolean(),
            "启动条件或原生确认尚未完成时只报告正在核对，不冒充已布防");
        var cancelled=await Route("stop-workflow");
        Check(cancelled.GetProperty("ok").GetBoolean()&&
            !cancelled.GetProperty("workflow").GetProperty("startRequest").GetProperty("requested").GetBoolean()&&
            cancelled.GetProperty("workflow").GetProperty("startRequest").GetProperty("state").GetString()=="none",
            "原生停止同时清除尚未完成的启动请求");
        pane!.EndSession();
        using var closed=JsonDocument.Parse(JsonSerializer.Serialize(pane.CaptureWorkflowRuntime(),JsonSerializerOptions.Web));
        Check(!closed.RootElement.GetProperty("startRequest").GetProperty("requested").GetBoolean()&&
            closed.RootElement.GetProperty("startRequest").GetProperty("state").GetString()=="closed"&&
            fixture.Writes==0,"结束工作区清除启动意图，整个回归没有平台写入");

        var capabilities=typeof(CreatorMcpServer).GetMethod("DesktopCapabilities",BindingFlags.Static|BindingFlags.NonPublic)!.Invoke(null,null);
        using var cap=JsonDocument.Parse(JsonSerializer.Serialize(capabilities));
        var native=cap.RootElement.GetProperty("operations").EnumerateArray().Select(x=>x.GetProperty("operation").GetString()!).ToHashSet();
        var workflow=cap.RootElement.GetProperty("workflowTools").EnumerateArray().ToDictionary(x=>x.GetProperty("name").GetString()!,x=>x);
        Check(native.SetEquals(CreatorControlProtocol.OperationNames())&&native.Count==CreatorControlProtocol.OperationNames().Length&&workflow.Count==3&&
            new[]{"workflow_status","start_full_workflow","stop_full_workflow"}.All(workflow.ContainsKey),
            "发现信息列出既有工作流工具，同时保持原生操作白名单不变");
        Check(workflow["workflow_status"].GetProperty("readOnly").GetBoolean()&&
            !workflow["start_full_workflow"].GetProperty("readOnly").GetBoolean()&&
            !workflow["start_full_workflow"].GetProperty("requiresNativeConfirmation").GetBoolean()&&
            !workflow["stop_full_workflow"].GetProperty("changesAccount").GetBoolean(),
            "工作流能力区分只读观测、原生确认启动和不撤回稿件的停止");
        await DirectoryStartupFailure();
    }

    static async Task DirectoryStartupFailure(){
        using var remote=new DirectoryFixture{IncludeSeasons=true,DirectoryCode=21107};
        using var client=new NativeCreator(remote,remote);
        typeof(NativeCreator).GetProperty(nameof(NativeCreator.Account))!.SetValue(client,new NativeIdentity(99,"offline"));
        var pane=new CreatorWorkspace();
        Set(pane,"client",client);
        var sync=typeof(CreatorWorkspace).GetMethod("ReadOnlySync",Flags)!.CreateDelegate<Func<CancellationToken,Task>>(pane);
        var run=typeof(CreatorWorkspace).GetMethod("Run",Flags)!.CreateDelegate<Func<Func<CancellationToken,Task>,Task>>(pane);
        try{
            Set(pane,"startRequested",true);
            Set(pane,"startRequestedByControl",true);
            var before=DateTimeOffset.UtcNow;
            await (Task)typeof(CreatorWorkspace).GetMethod("StartRequestedWorkflow",Flags)!.Invoke(pane,null)!;
            var state=pane.CaptureWorkflowRuntime();
            Check(state.Gate.NextCheckAt>=before.AddSeconds(29)&&state.StartRequest is {Requested:true,State:"directoryRequired"}&&
                state.StartRequest.Reason.Contains("复查")&&state.LastIssue is {Deferred:true}&&
                pane.CurrentDirectory==null&&!state.Gate.Armed&&remote.Writes==0,
                "启动时合集暂不可读，保留同一请求，等待定时只读核对");
            Check(state.LastIssue!.Reason.Contains("21107")&&state.LastIssue.Reason.Contains("合集")&&
                !JsonSerializer.Serialize(state).Contains("fixture-private-marker"),
                "启动读目录保留内部业务码及接口类别，不写入平台正文");
            int calls=remote.Requests;
            await (Task)typeof(CreatorWorkspace).GetMethod("StartRequestedWorkflow",Flags)!.Invoke(pane,null)!;
            Check(calls==remote.Requests,"复查到期前不立即重跑失败的目录页");
            await pane.HandleCommandAsync("stop-workflow");
            Check(!pane.WorkflowStartRequested&&!Read<bool>(pane,"startRequestedByControl")&&remote.Writes==0,
                "复查等待期停止工作清除授权意图");
            remote.DirectoryCode=0;
            await run(sync);
            Check(pane.CurrentDirectory?.Seasons.Length==3&&!pane.ContinuousRunning&&remote.Writes==0,
                "人工停止后完整只读同步不会重新授权");
            foreach(var item in new[]{(21107,"/x/web/archives"),(-403,"/x2/creative/web/season")}){
                remote.DirectoryCode=item.Item1;
                remote.FailurePath=item.Item2;
                await run(sync);
                var deny=pane.CaptureWorkflowRuntime();
                Check(deny.LastIssue is {Deferred:false}&&deny.LastIssue.Reason.Contains(item.Item1.ToString())&&
                    Read<DateTimeOffset?>(pane,"reconnectAt")==null&&pane.CurrentDirectory==null&&remote.Writes==0,
                    "不把其他接口或拒绝访问当作可恢复的合集故障 "+item);
            }
        }finally{pane.EndSession();}
    }
}
