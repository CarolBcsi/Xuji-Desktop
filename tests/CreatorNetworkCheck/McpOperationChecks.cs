using System.Reflection;
using System.Text.Json;
using Xuji.Desktop;

static partial class Program {
    static async Task McpOperationChecks(){
        var dedupe=typeof(CreatorMcpServer).GetMethod("OperationDedupeKey",BindingFlags.Static|BindingFlags.NonPublic)!;
        string Key(string operation,string arguments){
            using var document=JsonDocument.Parse(arguments);
            var command=CreatorControlProtocol.Encode(operation,document.RootElement);
            return (string)dedupe.Invoke(null,[operation,command])!;
        }
        var create=Key("create_creator_season","{\"candidate_version\":\"A\",\"show_id\":\"show-1\",\"subject_id\":401}");
        Check(create!=Key("create_creator_season","{\"candidate_version\":\"A\",\"show_id\":\"show-2\",\"subject_id\":401}")&&
            create!=Key("create_creator_season","{\"candidate_version\":\"A\",\"show_id\":\"show-1\",\"subject_id\":402}")&&
            create!=Key("create_creator_season","{\"candidate_version\":\"B\",\"show_id\":\"show-1\",\"subject_id\":401}"),
            "different collection-creation targets and candidate versions cannot reuse another target's in-flight task");
        Check(create==Key("create_creator_season","{\"subject_id\":401,\"show_id\":\"show-1\",\"candidate_version\":\"A\"}"),
            "identical collection-creation requests deduplicate regardless of JSON property order");
        Check(Key("manage_creator_season","{\"action\":\"add\",\"expected_version\":\"A\",\"collection_id\":71,\"aid\":101}")!=
            Key("manage_creator_season","{\"action\":\"add\",\"expected_version\":\"A\",\"collection_id\":72,\"aid\":101}"),
            "collection-management deduplication remains scoped to its exact target");
        var registryType=typeof(CreatorMcpServer).Assembly.GetType("Xuji.Desktop.CreatorMcpOperationRegistry");
        Check(registryType is not null,"MCP has an in-process operation registry for confirmation-gated work");
        if(registryType is null)return;

        const BindingFlags memberFlags=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance;
        var registry=Activator.CreateInstance(registryType,nonPublic:true)!;
        var start=registryType.GetMethod("Start",memberFlags)!;
        var read=registryType.GetMethod("Read",memberFlags)!;
        var gate=new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var invoked=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int workCalls=0;
        Func<Task<object?>> work=()=>{Interlocked.Increment(ref workCalls);invoked.TrySetResult();return gate.Task;};
        string? id=(string?)start.Invoke(registry,["manage_creator_season","same-confirmation",work]);
        Check(id is {Length:32},"confirmation-gated operation returns a bounded opaque task ID immediately");
        await invoked.Task.WaitAsync(TimeSpan.FromSeconds(2));
        string? duplicate=(string?)start.Invoke(registry,["manage_creator_season","same-confirmation",
            (Func<Task<object?>>)(()=>Task.FromException<object?>(new Exception("duplicate must not start")))]);
        Check(duplicate==id&&workCalls==1,"identical in-flight confirmation requests reuse the task instead of opening a duplicate dialog");
        object? Snapshot()=>read.Invoke(registry,[id]);
        string State(object? value)=>(string)registryType.GetNestedType("Snapshot",BindingFlags.Public|BindingFlags.NonPublic)!
            .GetProperty("State")!.GetValue(value)!;
        Check(State(Snapshot())=="running","operation status is readable while the native confirmation is still pending");
        Check(State(read.Invoke(registry,[id!.ToUpperInvariant()]))=="running","task status lookup normalizes uppercase hexadecimal IDs");

        gate.SetResult(new{accepted=true,collectionId=71});
        for(int attempt=0;attempt<100&&State(Snapshot())=="running";attempt++)await Task.Delay(10);
        var completed=Snapshot();
        string json=JsonSerializer.Serialize(completed);
        Check(State(completed)=="completed"&&json.Contains("collectionId",StringComparison.Ordinal)&&
            json.Contains("71",StringComparison.Ordinal),"completed task exposes its targeted operation result");

        string? failed=(string?)start.Invoke(registry,["manage_creator_season","failure",
            (Func<Task<object?>>)(()=>Task.FromException<object?>(new InvalidOperationException("private path and account detail")))]);
        for(int attempt=0;attempt<100&&State(read.Invoke(registry,[failed]))=="running";attempt++)await Task.Delay(10);
        var uncertain=read.Invoke(registry,[failed]);
        string uncertainJson=JsonSerializer.Serialize(uncertain);
        Check(State(uncertain)=="needs_recheck"&&uncertainJson.Contains("InvalidOperationException",StringComparison.Ordinal)&&
            !uncertainJson.Contains("private path",StringComparison.Ordinal),
            "ambiguous operation failure requests a state recheck without exposing exception details");

        var definitions=(object[])typeof(CreatorMcpServer).GetMethod("ToolDefinitions",BindingFlags.Static|BindingFlags.NonPublic)!
            .Invoke(null,null)!;
        using var schema=JsonDocument.Parse(JsonSerializer.Serialize(definitions));
        var status=schema.RootElement.EnumerateArray().Single(x=>x.GetProperty("name").GetString()=="desktop_operation_status");
        Check(status.GetProperty("annotations").GetProperty("readOnlyHint").GetBoolean()&&
            status.GetProperty("inputSchema").GetProperty("additionalProperties").GetBoolean()==false&&
            status.GetProperty("inputSchema").GetProperty("required")[0].GetString()=="task_id",
            "operation status is a strict read-only MCP tool keyed by task ID");
    }
}
