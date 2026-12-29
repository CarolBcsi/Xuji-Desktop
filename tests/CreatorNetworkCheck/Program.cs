using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Xuji.Core;
using Xuji.Desktop;

static partial class Program {
    const BindingFlags Flags=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance;
    static FieldInfo Member(object target,string name)=>target.GetType().GetField(name,Flags)??throw new MissingFieldException(name);
    static T Read<T>(object target,string name)=>(T)Member(target,name).GetValue(target)!;
    static void Set(object target,string name,object? value)=>Member(target,name).SetValue(target,value);
    static int passed;
    static void Check(bool condition,string label){
        if(!condition)throw new Exception(label);
        Console.WriteLine($"PASS {++passed} {label}");
    }
    [STAThread] static int Main(string[] args){
        RuntimePaths.TestDirectory=Directory.CreateTempSubdirectory("Xuji-CreatorNetwork-").FullName;
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        app.DispatcherUnhandledException+=(_,e)=>{Console.Error.WriteLine(e.Exception);e.Handled=true;app.Shutdown(2);};
        app.Startup+=async (_,_)=>{
            if(args is ["--upload-priority-mcp"]){
                try{await UploadPriorityMcpChecks();Console.WriteLine($"TOTAL {passed} checks passed");app.Shutdown(0);}
                catch(Exception ex){Console.Error.WriteLine(ex);app.Shutdown(1);}
                return;
            }
            if(args is ["--ranking-read"]){
                try{await RankingReadChecks();Console.WriteLine($"TOTAL {passed} checks passed");app.Shutdown(0);}
                catch(Exception ex){Console.Error.WriteLine(ex);app.Shutdown(1);}
                return;
            }
            if(args is ["--parallel-preparation"]){
                try{
                    var host=(MainWindow)RuntimeHelpers.GetUninitializedObject(typeof(MainWindow));
                    Set(host,"SourceHost",new ContentControl());
                    await PostingHoldPreparationChecks(host);
                    Console.WriteLine($"TOTAL {passed} checks passed");app.Shutdown(0);
                }catch(Exception ex){Console.Error.WriteLine(ex);app.Shutdown(1);}
                return;
            }
            if(args is ["--series-split-ui"]){
                try{await SeriesSplitUiChecks();Console.WriteLine($"TOTAL {passed} checks passed");app.Shutdown(0);}
                catch(Exception ex){Console.Error.WriteLine(ex);app.Shutdown(1);}
                return;
            }
            if(args is ["--interrupted-flow"]){
                try{await InterruptedFlowChecks();Console.WriteLine($"TOTAL {passed} checks passed");app.Shutdown(0);}
                catch(Exception ex){Console.Error.WriteLine(ex);app.Shutdown(1);}
                return;
            }
            if(args is ["--submission-deferral"]){
                try{SubmissionDeferralChecks();Console.WriteLine($"TOTAL {passed} checks passed");app.Shutdown(0);}
                catch(Exception ex){Console.Error.WriteLine(ex);app.Shutdown(1);}
                return;
            }
            if(args is ["--edit-receipts"]){
                try{await EditReceiptChecks();Console.WriteLine($"TOTAL {passed} checks passed");app.Shutdown(0);}
                catch(Exception ex){Console.Error.WriteLine(ex);app.Shutdown(1);}
                return;
            }
            if(args is ["--posting-holds",var encoder]){
                try{await PostingHoldMcpChecks(encoder);Console.WriteLine($"TOTAL {passed} checks passed");app.Shutdown(0);}
                catch(Exception ex){Console.Error.WriteLine(ex);app.Shutdown(1);}
                return;
            }
            try{if(args is ["--membership-audit"])await MembershipAuditChecks();else if(args is ["--transfer-review"])await TransferReviewChecks();else if(args is ["--layout"])await LayoutChecks();else if(args is ["--queue-pages"])QueueSnapshotPagingChecks();else if(args is ["--queue-grouping"]){QueueGroupingChecks();await QueueSplitDisplayChecks();}else if(args is ["--queue-recheck"])await QueueRecheckChecks();else if(args is ["--workflow-start"])await WorkflowStartChecks();else if(args is ["--mcp-operations"])await McpOperationChecks();else if(args is ["--media-members"])await MediaAndMembersMcpChecks();else if(args is ["--member-edges"])await CollectionMembersEdgeChecks.RunAsync(Check);else if(args is ["--navigation"])await NavigationMcpChecks();else if(args is ["--retention-failure"])await RetentionFailureChecks();else if(args is ["--season-creation"])await SeasonCreationMcpChecks();else if(args is ["--transfer-diagnostics"])await TransferDiagnosticsChecks();else await Verify();Console.WriteLine($"TOTAL {passed} checks passed");app.Shutdown(0);}
            catch(Exception ex){Console.Error.WriteLine(ex);app.Shutdown(1);}
        };
        return app.Run();
    }
    static void QueueSnapshotPagingChecks(){
        var panel=new AutoQueuePanel();
        var items=Enumerable.Range(0,45).Select(i=>new CreatorQueueWorkflowItem(i,"作品"+i,i+1,"collection-"+i,"标题"+i,
            CreatorQueueWorkflowStates.Ready,"ready",i+1,null,"优先依据","",@"E:\素材\第"+i+"集.mp4",
            @"E:\成片\第"+i+"集.mp4","done","pending",true,false,false,false)).ToArray();
        var groups=Enumerable.Range(0,23).Select(i=>new CreatorQueueWorkflowGroup("collection-"+i,"作品"+i,2,1,0,0,0,0,0,0)).ToArray();
        var all=CreatorQueueWorkflowSnapshot.Empty with{Available=true,TotalCount=items.Length,GroupCount=groups.Length,
            Items=items,Groups=groups,ExecutableCount=items.Length};
        Set(panel,"workflowSnapshot",all);
        var first=panel.GetWorkflowSnapshot(0,20,0,7);
        Check(first.TotalCount==45&&first.GroupCount==23&&first.Items.Length==20&&first.Groups.Length==7&&
            first.ItemOffset==0&&first.GroupOffset==0&&first.ItemsHaveMore&&first.GroupsHaveMore,
            "实时快照保留全量计数，队列与合集独立返回首页");
        var middle=panel.GetWorkflowSnapshot(20,20,7,7);
        Check(middle.TotalCount==45&&middle.GroupCount==23&&middle.Items.Length==20&&middle.Groups.Length==7&&
            middle.ItemOffset==20&&middle.GroupOffset==7&&middle.Items[0].Index==20&&middle.Groups[0].Show=="作品7"&&
            middle.ItemsHaveMore&&middle.GroupsHaveMore,
            "队列与合集可按各自游标读取中间页");
        var last=panel.GetWorkflowSnapshot(40,20,21,20);
        Check(last.Items.Length==5&&last.Groups.Length==2&&last.ItemOffset==40&&last.GroupOffset==21&&
            !last.ItemsHaveMore&&!last.GroupsHaveMore,
            "尾页计数准确且不再报告后续页");
        var over=panel.GetWorkflowSnapshot(999,100,999,100);
        Check(over.ItemOffset==45&&over.Items.Length==0&&over.GroupOffset==23&&over.Groups.Length==0&&
            !over.ItemsHaveMore&&!over.GroupsHaveMore,
            "偏移越界安全夹到队列末端，超大请求限制为每类二十条");
        var large=items[0] with{Show=new string('作',200),Title=new string('标',300),BlockingReason=new string('因',600),
            SourceFileName=@"E:\private\raw.mp4",OutputFileName=@"E:\private\out.mp4"};
        Set(panel,"workflowSnapshot",all with{Items=[large]});
        var safe=panel.GetWorkflowSnapshot(0,20,0,20).Items.Single();
        Check(safe.Show.Length==96&&safe.Title.Length==128&&safe.BlockingReason.Length==256&&
            safe.SourceFileName=="raw.mp4"&&safe.OutputFileName=="out.mp4",
            "分页输出截断自由文本并只保留文件名");
        static (bool Ok,int ItemOffset,int ItemLimit,int GroupOffset,int GroupLimit) Parse(string command){
            bool ok=CreatorCommandServer.TryParseQueueSnapshot(command,out int itemOffset,out int itemLimit,
                out int groupOffset,out int groupLimit);
            return (ok,itemOffset,itemLimit,groupOffset,groupLimit);
        }
        Check(Parse("queue-snapshot")== (true,0,20,0,20),
            "管道快照命令默认采用零偏移和每类二十条");
        Check(Parse("queue-snapshot:2147483647:1:0:20")== (true,int.MaxValue,1,0,20)&&
            Parse("queue-snapshot:0:20:2147483647:1")== (true,0,20,int.MaxValue,1),
            "管道快照命令接受非负偏移及一到二十条的边界");
        Check(!Parse("queue-snapshot:-1:1:0:20").Ok&&!Parse("queue-snapshot:0:1:-1:20").Ok&&
            !Parse("queue-snapshot:0:21:0:1").Ok&&!Parse("queue-snapshot:0:1:0:21").Ok&&
            !Parse("queue-snapshot:0:0:0:1").Ok&&!Parse("queue-snapshot:0:1:0:0").Ok,
            "管道快照命令拒绝负偏移、零页长和超过二十条的页长");
        Check(!Parse("queue-snapshot:0:1:0:1:extra").Ok&&!Parse("queue-snapshot:0:1:0").Ok&&
            !Parse("queue-snapshot:2147483648:1:0:1").Ok,
            "管道快照命令拒绝多余或缺失字段及整数溢出");
        QueueControlMcpChecks();
        WorkflowObservationChecks();
    }
    static void QueueControlMcpChecks(){
        static CreatorQueueWorkflowItem Row(int episode,string state,bool active=false)=>new(episode,"Show",episode,"123456789","Episode",
            state,"ready",episode,null,"","","raw.mp4","out.mp4","done","pending",true,false,false,active);
        var local=CreatorQueueWorkflowSnapshot.Empty with{Available=true,AccountSynchronized=true,Items=[
            Row(8,CreatorQueueWorkflowStates.Ready),Row(9,CreatorQueueWorkflowStates.Parked),
            Row(10,CreatorQueueWorkflowStates.Ready,true),Row(11,CreatorQueueWorkflowStates.Transmitting,true)
        ]};
        var pipeSnapshot=CreatorCommandServer.SafeQueueSnapshot(local);
        string first=pipeSnapshot.Items[0].ControlKey!,second=pipeSnapshot.Items[1].ControlKey!;
        Check(first.Length==24&&CreatorQueueControlKey.IsValid(first)&&first==CreatorQueueControlKey.For("123456789",8)&&
            first!=second&&!first.Contains("123456789",StringComparison.Ordinal)&&!first.Contains('/',StringComparison.Ordinal),
            "桌面 pipe 发出的队列控制键稳定且不可逆，不暴露合集编号或集号");
        string legacy=Convert.ToBase64String(Encoding.UTF8.GetBytes("123456789/8")).TrimEnd('=').Replace('+','-').Replace('/','_');
        Check(!CreatorQueueControlKey.IsValid(legacy)&&!CreatorQueueControlKey.IsValid(first+"="),
            "队列控制键拒绝旧式可逆 Base64 和非规范输入");

        var definitionsMethod=typeof(CreatorMcpServer).GetMethod("ToolDefinitions",BindingFlags.Static|BindingFlags.NonPublic)!;
        var definitions=(object[])definitionsMethod.Invoke(null,null)!;
        const string currentDesktopReply="{\"ok\":true,\"state\":\"waiting\",\"message\":\"等待回查回执\",\"loggedIn\":true,\"armed\":true,\"busy\":false,\"ready\":false,\"episode\":9,\"receipts\":46,\"snapshot\":null,\"workflow\":{\"source\":\"live_desktop_memory\",\"current\":true}}";
        Check(CreatorCommandClient.TryValidateReply(currentDesktopReply),
            "命令客户端兼容桌面端新增的 snapshot 和 workflow 回执字段");
        using(var schema=JsonDocument.Parse(JsonSerializer.Serialize(definitions))){
            var tools=schema.RootElement.EnumerateArray().ToArray();
            var names=tools.Select(x=>x.GetProperty("name").GetString()).ToHashSet(StringComparer.Ordinal);
            Check(new[]{"workflow_status","recent_events","queue_snapshot","set_priority","move_queue_item","park_queue_item","restore_queue_item",
                "start_full_workflow","stop_full_workflow","get_creator_account","list_creator_collections","list_creator_receipts"}.All(names.Contains),
                "MCP 同时发现监控、队列管理和全流程启动/停止工具");
            Check(tools.Where(x=>new[]{"set_priority","move_queue_item","park_queue_item","restore_queue_item"}.Contains(x.GetProperty("name").GetString(),StringComparer.Ordinal))
                .All(x=>x.GetProperty("inputSchema").GetProperty("additionalProperties").GetBoolean()==false&&
                    x.GetProperty("annotations").GetProperty("readOnlyHint").GetBoolean()==false),
                "MCP 队列编辑工具要求严格参数且明确标记为本地写操作");
            Check(tools.Where(x=>new[]{"start_full_workflow","stop_full_workflow"}.Contains(x.GetProperty("name").GetString(),StringComparer.Ordinal))
                .All(x=>x.GetProperty("inputSchema").GetProperty("additionalProperties").GetBoolean()==false&&
                    x.GetProperty("inputSchema").GetProperty("properties").EnumerateObject().Count()==0&&
                    x.GetProperty("annotations").GetProperty("readOnlyHint").GetBoolean()==false),
                "MCP 全流程命令不接受未定义参数，启动与停止均走受控桌面入口");
            var desktopTool=tools.Single(x=>x.GetProperty("name").GetString()=="desktop_control");
            var declared=desktopTool.GetProperty("inputSchema").GetProperty("properties").GetProperty("operation")
                .GetProperty("enum").EnumerateArray().Select(x=>x.GetString()!).ToHashSet(StringComparer.Ordinal);
            var protocol=typeof(CreatorControlProtocol).GetField("Operations",BindingFlags.Static|BindingFlags.NonPublic)!;
            var accepted=((IEnumerable<string>)protocol.GetValue(null)!).ToHashSet(StringComparer.Ordinal);
            var capabilities=(object)typeof(CreatorMcpServer).GetMethod("DesktopCapabilities",BindingFlags.Static|BindingFlags.NonPublic)!.Invoke(null,null)!;
            using var capabilityJson=JsonDocument.Parse(JsonSerializer.Serialize(capabilities));
            var advertised=capabilityJson.RootElement.GetProperty("operations").EnumerateArray()
                .Select(x=>x.GetProperty("operation").GetString()!).ToHashSet(StringComparer.Ordinal);
            var nativeTools=tools.Where(x=>accepted.Contains(x.GetProperty("name").GetString()!))
                .ToDictionary(x=>x.GetProperty("name").GetString()!,x=>x,StringComparer.Ordinal);
            var expectedProperties=new Dictionary<string,string[]>(StringComparer.Ordinal){
                ["get_upload_priority_targets"]=[],["set_upload_priority_target"]=["collection","episode","clear"],
                ["get_desktop_info"]=[],["stop_all_work"]=["expected_instance_id","expected_revision"],
                ["shutdown_desktop"]=["expected_instance_id","expected_revision"],
                ["list_desktop_pages"]=[],["navigate_desktop_page"]=["page_key"],["get_desktop_preferences"]=[],
                ["set_desktop_preferences"]=["expected_version","accent","spacing","opaque","focus","startup_page",
                    "pinned_pages","show_status","show_news","show_shortcuts","show_stats"],
                ["use_all_adapted_sources"]=["enabled"],["list_source_lines"]=["offset","limit"],["list_sources"]=[],["refresh_animeflow_sources"]=[],["set_source_network"]=["mode"],["set_download_parallelism"]=["parallel_segments"],["refresh_animeko_sources"]=[],["inspect_animeko_catalog"]=["show","season","source_id"],["review_source_hold"]=["source_id","host","expected_held_since"],["set_source_download"]=["source_id","allowed"],
                ["set_source_enabled"]=["source_id","enabled"],["move_source"]=["source_id","direction"],
                ["pin_source"]=["show","season","source_id"],["list_blocked_lines"]=[],
                ["replace_blocked_lines"]=["expected_version","rules"],["get_render_preferences"]=[],
                ["set_render_preferences"]=["route","speed","factor","prefer_copy"],
                ["get_auto_tail_recipes"]=[],["set_auto_tail_recipes"]=["expected_version","quick","first","second"],
                ["get_media_paths"]=[],["set_media_paths"]=["expected_version","download","output"],
                ["list_watchlist"]=["offset","limit"],["track_bangumi_subject"]=["expected_version","subject"],
                ["set_watch_permission"]=["expected_version","show_id","subject_id","permission","enabled"],
                ["list_scope_pauses"]=[],["set_scope_pause"]=["scope","key","paused"],["set_creator_pause"]=["paused"],
                ["list_render_tasks"]=["limit"],
                ["cancel_render_task"]=["task_id","expected_generation","expected_state"],
                ["retry_render_task"]=["task_id","expected_generation","expected_state"],
                ["get_creator_account"]=[],["list_creator_collections"]=["offset","limit"],
                ["list_creator_collection_members"]=["collection_id","offset","limit"],
                ["list_replacement_cleanup"]=["offset","limit"],
                ["set_replacement_cleanup"]=["expected_revision","enabled","confirm"],
                ["list_posting_holds"]=["offset","limit"],
                ["request_mosaic_redo"]=["expected_version","collection_id","episodes","confirm","scan_hashes"],
                ["check_posting_source"]=["expected_version","collection_id","episode","aid"],
                ["resume_posting_hold"]=["expected_version","collection_id","episode","aid","mode","confirm","source_version","split"],
                ["list_membership_audit"]=["offset","limit","collection_id","aid","state","query"],
                ["list_edit_receipts"]=["offset","limit","collection_id","aid","state"],
                ["list_creator_receipts"]=["offset","limit","collection_id"],["inspect_creator_receipt"]=["aid"],
                ["inspect_creator_processing"]=["aid","page","cid"],
                ["list_unbound_creator_seasons"]=["offset","limit"],
                ["manage_creator_season"]=["action","expected_version","collection_id","aid"],
                ["create_creator_season"]=["candidate_version","show_id","subject_id"]
            };
            var expectedRequired=new Dictionary<string,string[]>(expectedProperties,StringComparer.Ordinal)
            { ["list_creator_receipts"]=["offset","limit"],["list_membership_audit"]=["offset","limit"],["set_desktop_preferences"]=["expected_version"] };
            expectedRequired["resume_posting_hold"]=["expected_version","collection_id","episode","aid","mode","confirm"];
            expectedRequired["request_mosaic_redo"]=["expected_version","collection_id","episodes","confirm"];
            expectedRequired["list_edit_receipts"]=["offset","limit"];
            expectedRequired["inspect_creator_processing"]=["aid"];
            bool NativeSchemaMatches(string operation){
                if(!nativeTools.TryGetValue(operation,out var tool))return false;
                var schema=tool.GetProperty("inputSchema");
                if(schema.GetProperty("type").GetString()!="object"||schema.GetProperty("additionalProperties").GetBoolean()!=false)return false;
                var properties=schema.GetProperty("properties").EnumerateObject().Select(p=>p.Name).ToHashSet(StringComparer.Ordinal);
                var required=schema.TryGetProperty("required",out var requiredNode)?requiredNode.EnumerateArray().Select(x=>x.GetString()!).ToHashSet(StringComparer.Ordinal):new HashSet<string>(StringComparer.Ordinal);
                return expectedProperties.TryGetValue(operation,out var expected)&&expectedRequired.TryGetValue(operation,out var requiredFields)&&
                    properties.SetEquals(expected)&&required.SetEquals(requiredFields);
            }
            Check(declared.SetEquals(accepted)&&accepted.SetEquals(advertised)&&accepted.Count==expectedProperties.Count&&
                accepted.SetEquals(expectedProperties.Keys)&&nativeTools.Count==accepted.Count&&accepted.All(NativeSchemaMatches),
                "MCP 每个原生桌面操作均有独立严格 schema，且与 envelope 白名单、能力清单逐项一致");
            var auditSpec=nativeTools["list_membership_audit"];
            var edits=nativeTools["list_edit_receipts"];
            Check(edits.GetProperty("annotations").GetProperty("readOnlyHint").GetBoolean()&&
                !edits.GetProperty("annotations").GetProperty("openWorldHint").GetBoolean()&&
                edits.GetProperty("inputSchema").GetProperty("properties").GetProperty("state").GetProperty("enum")
                    .EnumerateArray().Select(x=>x.GetString()).SequenceEqual(CreatorControlProtocol.EditReceiptStates()),
                "MCP 原稿编辑回执为离线只读，筛选状态与协议一致");
            Check(auditSpec.GetProperty("annotations").GetProperty("readOnlyHint").GetBoolean()&&
                auditSpec.GetProperty("inputSchema").GetProperty("properties").GetProperty("limit").GetProperty("maximum").GetInt32()==50,
                "MCP 入集查漏使用只读工具，最多每页五十条");
            Check(nativeTools["review_source_hold"].GetProperty("annotations").GetProperty("openWorldHint").GetBoolean()&&
                !nativeTools["review_source_hold"].GetProperty("annotations").GetProperty("readOnlyHint").GetBoolean(),
                "MCP 指定来源复核标注目录访问与本机暂停写入");
            Check(nativeTools["refresh_animeflow_sources"].GetProperty("annotations").GetProperty("openWorldHint").GetBoolean()&&
                !nativeTools["refresh_animeflow_sources"].GetProperty("annotations").GetProperty("readOnlyHint").GetBoolean(),
                "MCP 上游刷新只允许固定地址并标注网络及本机变更");
            Check(nativeTools["move_source"].GetProperty("inputSchema").GetProperty("properties").GetProperty("direction")
                    .GetProperty("enum").EnumerateArray().Select(x=>x.GetString()).SequenceEqual(["up","down"])&&
                nativeTools["set_watch_permission"].GetProperty("inputSchema").GetProperty("properties").GetProperty("permission")
                    .GetProperty("enum").EnumerateArray().Select(x=>x.GetString()).SequenceEqual(["tracking","download","upload"])&&
                nativeTools["cancel_render_task"].GetProperty("inputSchema").GetProperty("properties").GetProperty("expected_state")
                    .GetProperty("enum").EnumerateArray().Select(x=>x.GetString()).SequenceEqual(["queued","running"])&&
                nativeTools["retry_render_task"].GetProperty("inputSchema").GetProperty("properties").GetProperty("expected_state")
                    .GetProperty("enum").EnumerateArray().Select(x=>x.GetString()).SequenceEqual(["needs_review","cancelled"]),
                "MCP 原生操作 schema 暴露来源、追番和渲染任务的准确枚举约束");
            Check(nativeTools["manage_creator_season"].GetProperty("inputSchema").GetProperty("properties").GetProperty("action")
                    .GetProperty("enum").EnumerateArray().Select(x=>x.GetString()).SequenceEqual(["add","dissolve","release"])&&
                nativeTools["manage_creator_season"].GetProperty("annotations").GetProperty("destructiveHint").GetBoolean()&&
                advertised.Contains("manage_creator_season")&&capabilityJson.RootElement.GetProperty("operations").EnumerateArray()
                    .Single(x=>x.GetProperty("operation").GetString()=="manage_creator_season").GetProperty("changesAccount").GetBoolean(),
                "MCP 合集管理严格区分 add/dissolve/release，并标记账号写入和破坏性操作");
            var unboundSchema=nativeTools["list_unbound_creator_seasons"].GetProperty("inputSchema").GetProperty("properties");
            var createSchema=nativeTools["create_creator_season"].GetProperty("inputSchema").GetProperty("properties");
            var createCapability=capabilityJson.RootElement.GetProperty("operations").EnumerateArray()
                .Single(x=>x.GetProperty("operation").GetString()=="create_creator_season");
            Check(nativeTools["list_unbound_creator_seasons"].GetProperty("annotations").GetProperty("readOnlyHint").GetBoolean()&&
                unboundSchema.GetProperty("offset").GetProperty("type").GetString()=="integer"&&
                unboundSchema.GetProperty("offset").GetProperty("minimum").GetInt64()==0&&
                unboundSchema.GetProperty("offset").GetProperty("maximum").GetInt64()==int.MaxValue&&
                unboundSchema.GetProperty("limit").GetProperty("minimum").GetInt64()==1&&
                unboundSchema.GetProperty("limit").GetProperty("maximum").GetInt64()==50&&
                createSchema.GetProperty("candidate_version").GetProperty("type").GetString()=="string"&&
                createSchema.GetProperty("candidate_version").GetProperty("minLength").GetInt32()==64&&
                createSchema.GetProperty("candidate_version").GetProperty("maxLength").GetInt32()==64&&
                createSchema.GetProperty("candidate_version").GetProperty("pattern").GetString()=="^[A-Fa-f0-9]{64}$"&&
                createSchema.GetProperty("show_id").GetProperty("type").GetString()=="string"&&
                createSchema.GetProperty("show_id").GetProperty("minLength").GetInt32()==1&&
                createSchema.GetProperty("show_id").GetProperty("maxLength").GetInt32()==128&&
                createSchema.GetProperty("subject_id").GetProperty("type").GetString()=="integer"&&
                createSchema.GetProperty("subject_id").GetProperty("minimum").GetInt64()==1&&
                createSchema.GetProperty("subject_id").GetProperty("maximum").GetInt64()==int.MaxValue&&
                !nativeTools["create_creator_season"].GetProperty("annotations").GetProperty("readOnlyHint").GetBoolean()&&
                !nativeTools["create_creator_season"].GetProperty("annotations").GetProperty("destructiveHint").GetBoolean()&&
                createCapability.GetProperty("scope").GetString()=="account"&&createCapability.GetProperty("changesAccount").GetBoolean(),
                "MCP 未绑定合集查询使用必填分页，创建只接收候选版本和精确 Bangumi 身份，并标记账号写入");
            Check(nativeTools["get_creator_account"].GetProperty("annotations").GetProperty("readOnlyHint").GetBoolean()&&
                nativeTools["list_creator_collections"].GetProperty("annotations").GetProperty("readOnlyHint").GetBoolean()&&
                nativeTools["list_creator_receipts"].GetProperty("annotations").GetProperty("readOnlyHint").GetBoolean()&&
                !nativeTools["list_creator_receipts"].GetProperty("inputSchema").GetProperty("required").EnumerateArray()
                    .Any(x=>x.GetString()=="collection_id"),
                "投稿账号、合集和回执查询标为只读；回执可选合集筛选且分页参数必填");
            var desktopArgs=typeof(CreatorMcpServer).GetMethod("BuildDesktopControlCommand",BindingFlags.Static|BindingFlags.NonPublic)!;
            string DesktopCommand(string json)=>(string)desktopArgs.Invoke(null,[Call(json)])!;
            using(var sourceCall=JsonDocument.Parse("{\"arguments\":{\"operation\":\"list_sources\",\"arguments\":{}}}")){
                string command=DesktopCommand(sourceCall.RootElement.GetRawText());
                Check(CreatorControlProtocol.TryParse(command,out var parsedSourceRequest)&&parsedSourceRequest is {Operation:"list_sources"},
                    "MCP 来源查询严格编码为工作台原生控制协议");
            }
            bool RejectDesktop(string json){try{_ = DesktopCommand(json);return false;}catch(TargetInvocationException){return true;}}
            Check(RejectDesktop("{\"arguments\":{\"operation\":\"delete_post\",\"arguments\":{}}}")&&
                RejectDesktop("{\"arguments\":{\"operation\":\"set_source_enabled\",\"arguments\":{},\"extra\":true}}")&&
                RejectDesktop("{\"arguments\":{\"operation\":\"set_source_enabled\",\"arguments\":[]}}"),
                "MCP 桌面控制拒绝未知操作、额外外层字段和非对象业务参数");
            var directArgs=typeof(CreatorMcpServer).GetMethod("BuildDesktopOperationCommand",BindingFlags.Static|BindingFlags.NonPublic)!;
            string DirectCommand(string operation,string json)=>(string)directArgs.Invoke(null,[operation,Call(json)])!;
            Check(accepted.All(operation=>CreatorControlProtocol.TryParse(DirectCommand(operation,"{\"arguments\":{}}"),out var parsed)&&parsed?.Operation==operation&&
                    parsed.Arguments.ValueKind==JsonValueKind.Object&&parsed.Arguments.EnumerateObject().Count()==0),
                "MCP 独立工具名称只将 params.arguments 编码为受控业务参数，未误传工具包装层");
            using(var directCall=JsonDocument.Parse("{\"arguments\":{\"source_id\":\"anich\",\"allowed\":true}}")){
                Check(CreatorControlProtocol.TryParse(DirectCommand("set_source_download",directCall.RootElement.GetRawText()),out var parsedDirect)&&
                    parsedDirect?.Operation=="set_source_download"&&parsedDirect.Arguments.GetProperty("source_id").GetString()=="anich"&&
                    parsedDirect.Arguments.GetProperty("allowed").GetBoolean(),
                    "MCP 独立操作解码后的业务参数与 tools/call 的 arguments 完全一致");
            }
            bool RejectDirect(string operation,string json){try{_ = DirectCommand(operation,json);return false;}catch(TargetInvocationException){return true;}}
            Check(RejectDirect("not_a_tool","{}")&&RejectDirect("list_sources","[]"),
                "MCP 独立操作拒绝未知名称与非对象参数");
        }

        var project=typeof(CreatorMcpServer).GetMethod("QueueItem",BindingFlags.Static|BindingFlags.NonPublic)!;
        JsonElement Project(CreatorQueueWorkflowItem item){
            using var input=JsonDocument.Parse(JsonSerializer.Serialize(item,new JsonSerializerOptions(JsonSerializerDefaults.Web)));
            var value=project.Invoke(null,[input.RootElement])!;
            using var output=JsonDocument.Parse(JsonSerializer.Serialize(value));
            return output.RootElement.Clone();
        }
        var ready=Project(pipeSnapshot.Items[0]);var parked=Project(pipeSnapshot.Items[1]);
        string readyKey=ready.GetProperty("controlKey").GetString()!;
        Check(CreatorQueueControlKey.IsValid(readyKey)&&CreatorQueueControlKey.IsValid(parked.GetProperty("controlKey").GetString()!)&&
            !JsonSerializer.Serialize(ready).Contains("123456789",StringComparison.Ordinal),
            "MCP 只给可编辑待办/暂缓项发放不透明键，并继续脱敏集合编号");
        Check(Project(pipeSnapshot.Items[2]).GetProperty("controlKey").ValueKind==JsonValueKind.Null&&
            Project(pipeSnapshot.Items[3]).GetProperty("controlKey").ValueKind==JsonValueKind.Null,
            "MCP 不为领取中、传输中或非可编辑项目提供控制键");

        var build=typeof(CreatorMcpServer).GetMethod("BuildQueueMutationCommand",BindingFlags.Static|BindingFlags.NonPublic)!;
        static JsonElement Call(string json){using var d=JsonDocument.Parse(json);return d.RootElement.Clone();}
        string Command(string name,string json)=>(string)build.Invoke(null,[name,Call(json)])!;
        var move=Command("move_queue_item",$"{{\"name\":\"move_queue_item\",\"arguments\":{{\"item_key\":\"{first}\",\"neighbor_key\":\"{second}\",\"direction\":\"up\"}}}}");
        Check(CreatorCommandServer.TryParseQueueMutation(move,out var parsed)&&parsed is {Kind:"move",Direction:-1,ItemKey:var item,NeighborKey:var neighbor}&&item==first&&neighbor==second,
            "MCP 移动命令严格转换到已有的相邻队列保护路径");
        Check(Command("set_priority","{\"name\":\"set_priority\",\"arguments\":{\"priority\":\"repairs\"}}")=="set-priority:repairs"&&
            CreatorCommandServer.TryParseQueueMutation(Command("park_queue_item",$"{{\"arguments\":{{\"item_key\":\"{first}\"}}}}"),out var park)&&park is {Kind:"state",Value:"park"}&&
            CreatorCommandServer.TryParseQueueMutation(Command("restore_queue_item",$"{{\"arguments\":{{\"item_key\":\"{first}\"}}}}"),out var restore)&&restore is {Kind:"state",Value:"restore"},
            "MCP 优先级、暂缓和恢复调用正确映射到现有本地队列控制");
        bool Reject(string name,string json){try{_ = Command(name,json);return false;}catch(TargetInvocationException){return true;}}
        Check(Reject("move_queue_item","{\"arguments\":{\"item_key\":\"bad\",\"neighbor_key\":\"bad\",\"direction\":\"up\"}}")&&
            Reject("set_priority","{\"arguments\":{\"priority\":\"anything\",\"extra\":true}}")&&
            Reject("park_queue_item","{\"arguments\":{\"item_key\":\""+first+"\",\"episode\":8}}"),
            "MCP 队列写调用拒绝无效键、未知优先级及额外参数");
        var workflowBuild=typeof(CreatorMcpServer).GetMethod("BuildWorkflowCommand",BindingFlags.Static|BindingFlags.NonPublic)!;
        string WorkflowCommand(string name,string json)=>(string)workflowBuild.Invoke(null,[name,Call(json)])!;
        Check(WorkflowCommand("start_full_workflow","{\"arguments\":{}}") == "start-workflow"&&
            WorkflowCommand("stop_full_workflow","{\"arguments\":{}}") == "stop-workflow"&&
            CreatorCommandServer.IsWorkflowControl("start-workflow")&&CreatorCommandServer.IsWorkflowControl("stop-workflow"),
            "MCP 全流程启动/停止被严格映射到应用命令白名单");
        bool RejectWorkflow(string json){try{_ = WorkflowCommand("start_full_workflow",json);return false;}catch(TargetInvocationException){return true;}}
        Check(RejectWorkflow("{\"arguments\":{\"deleteOldPosts\":true}}")&&
            !CreatorCommandServer.IsWorkflowControl("start-anything"),
            "MCP 全流程启动拒绝额外参数，不暴露旧稿删除开关或任意命令");
    }
    static async Task Verify(){
        SubmissionDeferralChecks();
        QueueSnapshotPagingChecks();
        await QueueRecheckChecks();
        await WorkflowStartChecks();
        await InterruptedFlowChecks();
        await SeriesSplitUiChecks();
        await TransferDiagnosticsChecks();
        await McpOperationChecks();
        await MediaAndMembersMcpChecks();
        await CollectionMembersEdgeChecks.RunAsync(Check);
        await NavigationMcpChecks();
        await RetentionFailureChecks();
        await SeasonCreationMcpChecks();
        RenderTaskMcpChecks();
        Check(NativeCreator.DirectoryPause(0)==500&&NativeCreator.DirectoryPause(180)==320&&
            NativeCreator.DirectoryPause(870)==150&&NativeCreator.DirectoryPause(double.NaN)==500,
            "串行拉取目录将响应耗时计入间隔，慢响应后仍留安静时间");
        Check(RuntimePaths.TestDirectory!=null&&!CreatorProfile.Exists&&!CreatorProfile.Paused,"使用空白隔离登录目录");
        using(var interrupted=new CreatorProfile()){
            var token=Guid.NewGuid();
            string Scope(long uid,Guid id)=>InterruptedFlow.Fingerprint(uid,new(1,"动画","综合"),new(),
                [("test",123,"123")],[("closed",456,"456",2,0,id)],[]);
            var now=DateTimeOffset.UtcNow;
            var receipt=new InterruptedFlow(4,now,Scope(1,token));
            Check(receipt.Matches(("simulation",4),Scope(1,token),now)&&
                !receipt.Matches(("stopped",4),Scope(1,token),now)&&
                !receipt.Matches(("simulation",5),Scope(1,token),now)&&
                !receipt.Matches(("simulation",4),Scope(2,token),now)&&
                !receipt.Matches(("simulation",4),Scope(1,Guid.NewGuid()),now)&&
                !receipt.Matches(("simulation",4),Scope(1,token),now.AddDays(91))&&
                !receipt.Matches(("simulation",4),Scope(1,token),now.AddSeconds(-1)),
                "中断接续绑定账号、准备代次及分段授权，主动停止、时钟异常或过期均不接续");
            interrupted.ProtectAndSave([1,2,3]);
            Check(interrupted.TakeInterruptedFlow()==null,"仅保存登录不允许接续");
            interrupted.SaveInterruptedFlow(receipt);
            Check(interrupted.TakeInterruptedFlow()==receipt&&interrupted.TakeInterruptedFlow()==null,"中断接续许可只消费一次");
            interrupted.SaveInterruptedFlow(receipt);
            interrupted.ClearInterruptedFlow();
            Check(interrupted.TakeInterruptedFlow()==null,"正常退出撤销接续");
            interrupted.Forget();
        }
        using var db=new Store(RuntimePaths.Database);
        PostingPreferenceChecks(db);
        var entry=new BangumiEntry(401,"星港","星港",1,2026);
        db.SaveBangumiCalendar([entry]);
        var show=db.TrackBangumi(entry);
        db.SetPermission(show,"download",true);
        db.SetPermission(show,"upload",true);
        db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));
        db.StartDrill();
        var service=new DirectoryFixture();
        using var creator=new NativeCreator(service,service);
        // Synthetic account metadata only. No saved session, cookies, app startup or network.
        typeof(NativeCreator).GetProperty(nameof(NativeCreator.Account))!.SetValue(creator,new NativeIdentity(99,"offline"));
        await creator.Sync(null,default);
        await creator.LoadCategories(default);
        var category=creator.Categories.Single();
        NativeAutoSlot Arm()=>NativeAutoSlot.Arm(db,99,category,true,DateTimeOffset.UtcNow,true);
        var permit=Arm();
        var host=(MainWindow)RuntimeHelpers.GetUninitializedObject(typeof(MainWindow));
        var board=new SourceWorkspace();
        Set(host,"SourceHost",new ContentControl{Content=board});
        var watch=Read<object>(board,"watch");
        using var receive=new CancellationTokenSource();
        using var cycle=new CancellationTokenSource();
        Set(watch,"accepting",receive);Set(watch,"cycle",cycle);Set(watch,"joined",true);
        Check(!board.IsLoaded&&host.PreparingFlow,"仅构造控件和准备状态，未启动后台或查集");
        await ArchiveRecheckChecks();
        await FlowSafetyChecks(db,host);
        await PostingHoldPreparationChecks(host);
        var shellRequested=new CreatorWorkspace();
        shellRequested.AttachFlow(host);
        shellRequested.RequestWorkflow();
        var shellFlow=Read<Button>(shellRequested,"flow");
        Check(shellRequested.WorkflowStartRequested&&!shellFlow.IsEnabled&&
            shellFlow.Content?.ToString()?.Contains("启动中") == true,
            "主窗全流程请求在登录或目录同步期间保留，投稿页不要求二次点击");
        shellRequested.EndSession();
        var panel=new CreatorWorkspace();
        Set(panel,"client",creator);
        panel.AttachFlow(host);
        Set(panel,"slot",permit);
        panel.RequestWorkflow();
        Check(panel.ContinuousRunning&&panel.CurrentUid==99&&ReferenceEquals(panel.CurrentDirectory,creator.Directory)&&
            !panel.IsSyncing&&panel.StageLabel.Contains("等待"),"概览快捷入口不取消现有流程，复用同一账号和目录");
        var verify=Read<Func<int,CancellationToken,Task<JapanSeasonCandidate>>>(panel,"readOrigin");
        var task=new LocalQueueEntry(new(show,11,"episode.mp4",123,DateTime.UtcNow),401,1,71,"星港","ready.mp4","第11话","新增","简中");
        Task Prepare(CancellationToken ct=default)=>(Task)typeof(CreatorWorkspace).GetMethod("PrepareLibraryItem",Flags)!
            .Invoke(panel,[task,permit,creator.Account,ct])!;
        void FailOrigin(Exception failure)=>Set(panel,"readOrigin",
            (Func<int,CancellationToken,Task<JapanSeasonCandidate>>)((_,_)=>Task.FromException<JapanSeasonCandidate>(failure)));
        FailOrigin(new IOException("mock remote path should not be persisted",new HttpRequestException(HttpRequestError.NameResolutionError)));
        await Prepare();
        Check(panel.ContinuousRunning&&!permit.OriginReady(401,DateTimeOffset.UtcNow)&&permit.OriginReady(402,DateTimeOffset.UtcNow)
            &&permit.OriginReady(401,DateTimeOffset.UtcNow.AddMinutes(3)),"本地待出片的番剧断网时只延后该条目");
        var issue=db.Events().First(row=>row.Kind=="CREATOR_DEFERRED");
        Check(issue.Detail.Contains("核对 Bangumi 条目")&&issue.Detail.Contains("401")&&issue.Detail.Contains("第 11 集")&&
            issue.Detail.Contains("NameResolutionError")&&!issue.Detail.Contains("mock remote"),"保留失败节点和内部网络类别，未保存原始异常文本");
        Check(permit.SameScope(db,99,DateTimeOffset.UtcNow)&&db.NativePosts(99).Length==0,"延后不改变授权、名单或回执");
        using(var cancelled=new CancellationTokenSource()){
            cancelled.Cancel();
            try{await Prepare(cancelled.Token);throw new Exception("未响应主动停止");}
            catch(OperationCanceledException){Check(true,"主动停止不转为自动重试");}
        }
        FailOrigin(new InvalidDataException("Bangumi 返回 HTTP 403"));
        await Prepare();
        Check(!permit.OriginReady(401,DateTimeOffset.UtcNow.AddHours(1))&&panel.ContinuousRunning,
            "条目读取被拒绝不做定时重试，不暂停其他作品");
        Set(panel,"readOrigin",verify);
        permit=Arm();
        Set(panel,"slot",permit);
        Check(permit.OriginReady(401,DateTimeOffset.UtcNow),"重新明确启动后恢复资格，未修改原名单");
        var when=DateTimeOffset.UtcNow;
        foreach(var area in new[]{JapanOrigin.Other,JapanOrigin.Unknown,JapanOrigin.Japan}){
            var tracked=new JapanSeasonCandidate(new(401,"原名","译名",3,2026),2,"","TV","","",area);
            Check(permit.VerifyOrigin(401,tracked,when)&&permit.VerifiedOrigin(401,when)&&permit.OriginReady(401,when),
                "已授权的 Bangumi 作品按条目核验，不受产地标签影响 · "+area);
        }
        string State()=>Read<string>(panel,"autoState");
        string Hint()=>Read<TextBlock>(panel,"automaticHint").Text;
        Task Tick(bool force=false)=>(Task)typeof(CreatorWorkspace).GetMethod("CheckLocal",Flags)!.Invoke(panel,[true,force])!;
        void Elapse(string field)=>Set(panel,field,DateTimeOffset.UtcNow.AddSeconds(-1));
        try{
            service.FailPageOnce=true;
            int reads=service.IdentityReads;
            await creator.Sync(null,default);
            Check(!service.FailPageOnce&&service.IdentityReads==reads+2,"单页掉线后仅重读当前页，保留完整目录前后两次身份核验");
            var scan=Read<System.Windows.Threading.DispatcherTimer>(panel,"localScan");
            scan.Start();
            var receipt=DateTimeOffset.UtcNow.AddMinutes(5);
            Set(panel,"nextAfterReceipt",receipt);
            int baseline=service.Requests;
            service.Offline=true;
            await Tick(true);
            Check(service.Requests==baseline+2&&creator.Directory==null&&panel.ContinuousRunning&&
                State()=="waiting"&&Hint().Contains("重新核对目录"),"只读同步两次连接中断后清空目录并保留原授权");
            Check(Read<DateTimeOffset?>(panel,"nextAfterReceipt")==receipt&&Read<DateTimeOffset?>(panel,"retryDirectoryAt")>DateTimeOffset.UtcNow,
                "单独记录目录重试时间，未缩短回执等待");
            Check(panel.CurrentDirectory==null&&panel.StageLabel.Contains("等待重查目录")&&
                !Read<Button>(panel,"sync").IsEnabled&&Read<TextBlock>(panel,"summary").Text.Contains("未完成")&&
                panel.HandleCommand("status").Message==panel.StageLabel,
                "重查期间清除原统计，概览与后台状态一致，不能手工提前同步");
            Check(Read<Expander>(panel,"singleOptions").Visibility==Visibility.Collapsed&&
                Read<Button>(panel,"submit").Visibility==Visibility.Collapsed&&Read<Button>(panel,"flow").IsEnabled&&
                Read<Button>(panel,"flow").Content.ToString()!.Contains("停止")&&Read<CheckBox>(panel,"freshOnly").IsChecked==false,
                "全流程仅保留统一停止入口，不展示冲突的单次投稿按钮或改写单次偏好");
            Check(scan.Interval>TimeSpan.FromMinutes(4)&&scan.Interval<=TimeSpan.FromMinutes(5.1)&&db.Events().Any(x=>x.Kind=="CREATOR_DEFERRED"&&x.Detail.Contains("NameResolutionError")&&x.Detail.Contains("同步账号")),"按回执期限重设定时器并记录同步中断");
            scan.Stop();
            service.Offline=false;
            baseline=service.Requests;
            await Tick(true);
            Check(service.Requests==baseline,"定时复查前不会再次请求目录");
            Elapse("retryDirectoryAt");
            await Tick();
            await Tick(true);
            Check(service.Requests==baseline,"平台回执等待尚未结束时不提前恢复");
            Elapse("nextAfterReceipt");
            await Tick();
            Check(creator.Directory!=null&&service.Requests>baseline&&Read<DateTimeOffset?>(panel,"retryDirectoryAt")==null,
                "断线后空目录可由原循环自行完整同步");
            Check(panel.ContinuousRunning&&permit.Accepted==0&&State()=="waiting",
                "目录恢复后回到原排片等待 "+State()+" "+Hint());
            baseline=service.Requests;
            await Tick();
            Check(service.Requests==baseline,"恢复后的普通本地扫描不会重复同步");
            service.FailCategory=true;
            await Tick(true);
            Check(panel.ContinuousRunning&&State()=="waiting"&&Hint().Contains("分区")&&
                Read<DateTimeOffset?>(panel,"retryDirectoryAt")>DateTimeOffset.UtcNow&&service.Writes==0,
                "完整目录之后分区请求断线，保留队列，禁止采用猜测分区");
            service.FailCategory=false;
            Elapse("retryDirectoryAt");
            await Tick();
            Check(panel.ContinuousRunning&&creator.Categories.Contains(category)&&State()=="waiting"&&
                Read<DateTimeOffset?>(panel,"retryDirectoryAt")==null,"自动恢复后重新核验原分区");
            service.Offline=true;
            await Tick(true);
            Check(creator.Directory==null&&panel.ContinuousRunning,"第二次中断仍采用同一恢复机制");
            baseline=service.Requests;
            db.SetScopePaused("show",show,true);
            service.Offline=false;
            Elapse("retryDirectoryAt");
            await Tick();
            Check(service.Requests==baseline&&!panel.ContinuousRunning&&State()=="held","作品暂停后不再读取目录，不恢复授权");
            Check(Read<Expander>(panel,"singleOptions").Visibility==Visibility.Visible&&
                Read<Button>(panel,"submit").Visibility==Visibility.Visible&&!Read<Expander>(panel,"singleOptions").IsExpanded,
                "全流程退出后恢复手工入口，单次设置默认折叠");
            db.SetScopePaused("show",show,false);
            Set(panel,"slot",Arm());
            await Tick();
            Check(service.Requests==baseline,"没有本轮网络中断凭据时不凭空重启空目录");
            await creator.Sync(null,default);
            service.Deny=true;
            var before=Read<NativeAutoSlot>(panel,"slot");
            scan.Start();
            baseline=service.Requests;
            await Tick(true);
            await Tick();
            var wait=Read<VerificationWindow>(panel,"verification");
            var profile=Read<CreatorProfile>(panel,"profile");
            Check(service.Requests==baseline+1&&panel.ContinuousRunning&&!CreatorProfile.Paused&&
                wait.Attempts==1&&wait.Until>DateTimeOffset.UtcNow.AddMinutes(4)&&profile.ReadVerification()==wait&&
                panel.CaptureWorkflowRuntime().Gate is {State:"verificationWait",SubmissionBlocked:true,GlobalPaused:false}&&
                panel.CaptureWorkflowRuntime().Gate.NextCheckAt>=wait.Until&&scan.IsEnabled&&State()=="waiting",
                "HTTP 403 等待平台复核，保留工作代次和定时器，不写手动暂停");
            try{await creator.Sync(null,default);throw new Exception("旁路不应提前访问平台");}
            catch(InvalidDataException e){Check(NativeCreator.VerificationRequired(e)&&service.Requests==baseline+1,
                "旁路读写共用复核期限，不能因后台唤醒而提前访问");}
            service.Deny=false;
            var past=DateTimeOffset.UtcNow.AddSeconds(-1);
            Set(panel,"verification",new VerificationWindow(past,1));
            Set(Read<NativeCreatorTransport>(creator,"transport"),"verifyAfter",past);
            Elapse("retryDirectoryAt");
            Elapse("nextAfterReceipt");
            await Tick();
            Check(creator.Directory!=null&&service.Requests>baseline+1&&profile.ReadVerification()==default&&
                panel.ContinuousRunning&&ReferenceEquals(before,Read<NativeAutoSlot>(panel,"slot"))&&
                Read<DateTimeOffset?>(panel,"retryDirectoryAt")==null&&State()=="waiting",
                "验证解除后原账号原授权完成目录和分区复查，继续排片");
            Check(service.Writes==0&&db.NativePosts(99).Length==0,"所有模拟平台请求均为只读，未产生投稿或回执");
        }finally{panel.EndSession();}
        await StartupChecks();
    }
    static async Task StartupChecks(){
        using var remote=new DirectoryFixture{IncludeSeasons=true};
        using var user=new NativeCreator(remote,remote);
        typeof(NativeCreator).GetProperty(nameof(NativeCreator.Account))!.SetValue(user,new NativeIdentity(99,"offline"));
        var before=await user.Sync(null,default);
        Check(user.MemberChecks==(3,0)&&before.Seasons.Length==3&&before.Seasons.All(x=>x.Complete)&&
            remote.MemberReads.SequenceEqual([71,72,73]),"三部合集首次逐个核验");
        remote.MemberReads.Clear();
        int identity=remote.IdentityReads,archives=remote.ArchiveReads,lists=remote.SeasonReads;
        var after=await user.SyncForStart(before,99,71,new HashSet<long>{72},null,default);
        Check(user.DirectoryTiming.Contains("目录读取")&&user.DirectoryTiming.Contains("可复用 1 个"),"可查看复用原因和读取耗时");
        Check(user.MemberChecks==(2,1)&&remote.MemberReads.SequenceEqual([71,72])&&after.Captured==before.Captured&&
            after.Seasons.All(x=>x.Complete),"启动复查目标及回执合集，仅复用无关成员且不延长目录有效期");
        Check(remote.IdentityReads==identity+2&&remote.ArchiveReads==archives+2&&remote.SeasonReads==lists+2,
            "复用仍保留两次身份、两轮全量稿件与合集列表核验");
        int requests=remote.Requests;
        try{
            await user.SyncForStart(before,99,71,new HashSet<long>(),null,default);
            throw new Exception("不应使用旧目录");
        }catch(InvalidDataException){Check(requests==remote.Requests,"已替换的目录不得重用");}
        remote.MemberReads.Clear();
        remote.Rename=true;
        var renamed=await user.SyncForStart(after,99,71,new HashSet<long>{72},null,default);
        Check(remote.MemberReads.SequenceEqual([71,72,73])&&renamed.Seasons[2].Title=="新合集"&&renamed.Captured>after.Captured,
            "无关合集更名后重新读取成员，全部实读后更新采集时刻");
        remote.MemberReads.Clear();
        var stale=renamed with{Captured=DateTimeOffset.UtcNow.AddMinutes(-10)};
        typeof(NativeCreator).GetProperty(nameof(NativeCreator.Directory))!.SetValue(user,stale);
        var fresh=await user.SyncForStart(stale,99,71,new HashSet<long>{72},null,default);
        Check(remote.MemberReads.SequenceEqual([71,72,73])&&fresh.Captured>stale.Captured,"非近期目录强制重读");
        remote.ChangeAccount=true;
        remote.MemberReads.Clear();
        try{
            await user.SyncForStart(fresh,99,71,new HashSet<long>{72},null,default);
            throw new Exception("未拦截切换账号");
        }catch(InvalidDataException ex)when(NativeCreator.NeedsLogin(ex)){
            Check(user.Directory==null&&user.MemberChecks==null&&remote.MemberReads.Count==0&&remote.Writes==0,"复核身份变化时清空计数、不查成员、不写平台");
        }
    }
    sealed class DirectoryFixture:HttpMessageHandler {
        internal int Requests,Writes;
        internal bool Offline,Deny,FailCategory;
        internal bool FailPageOnce;
        internal int DirectoryCode;
        internal string FailurePath="/x2/creative/web/season";
        internal int IdentityReads;
        internal int ArchiveReads,SeasonReads;
        internal bool IncludeSeasons,Rename,ChangeAccount;
        internal List<int> MemberReads=new();
        object Season(int id)=>new{id,title=Rename&&id==73?"新合集":"合集"+id,epCount=0,state=0,mid=99};
        object Members(Uri uri){
            int id=int.Parse(uri.Query.Split('=')[1]);
            MemberReads.Add(id);
            return new{season=Season(id),sections=Array.Empty<object>()};
        }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token){
            token.ThrowIfCancellationRequested();
            Requests++;
            if(request.Method!=HttpMethod.Get||request.Content!=null){
                Writes++;
                throw new Exception("不应提交");
            }
            if(Offline)throw new HttpRequestException(HttpRequestError.NameResolutionError);
            if(FailCategory&&request.RequestUri!.AbsolutePath=="/x/vupre/web/archive/pre")
                throw new HttpRequestException(HttpRequestError.NameResolutionError);
            if(request.RequestUri!.AbsolutePath=="/x/web-interface/nav")IdentityReads++;
            if(request.RequestUri.AbsolutePath=="/x/web/archives")ArchiveReads++;
            if(request.RequestUri.AbsolutePath=="/x2/creative/web/seasons")SeasonReads++;
            if(FailPageOnce&&request.RequestUri.AbsolutePath=="/x/web/archives"){
                FailPageOnce=false;
                throw new HttpRequestException(HttpRequestError.ConnectionError);
            }
            if(DirectoryCode!=0&&request.RequestUri.AbsolutePath==FailurePath)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){
                    RequestMessage=request,Content=new StringContent(JsonSerializer.Serialize(
                        new{code=DirectoryCode,message="fixture-private-marker"}),Encoding.UTF8,"application/json")
                });
            if(Deny)return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden));
            object data=request.RequestUri!.AbsolutePath switch{
                "/x/web-interface/nav"=>new{isLogin=true,mid=ChangeAccount?100:99,uname="offline"},
                "/x/web/archives"=>new{page=new{count=0}},
                "/x2/creative/web/seasons" when IncludeSeasons=>new{total=3,seasons=Enumerable.Range(71,3).Select(id=>new{season=Season(id)})},
                "/x2/creative/web/seasons"=>new{total=0},
                "/x2/creative/web/season" when IncludeSeasons=>Members(request.RequestUri),
                "/x/vupre/web/archive/pre"=>new{typelist=new[]{new{id=1,name="动画",children=new[]{new{id=27,name="综合动画"}}}}},
                "/x/vupre/web/archive/human/type2/list"=>new{type_list=new[]{new{id=127,name="动画"}}},
                _=>throw new Exception("不应请求非目录接口")
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){
                RequestMessage=request,Content=new StringContent(JsonSerializer.Serialize(new{code=0,data}),Encoding.UTF8,"application/json")
            });
        }
    }
}
