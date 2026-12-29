using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Windows.Controls;
using Xuji.Core;
using Xuji.Desktop;

static partial class Program
{
    static async Task UploadPriorityMcpChecks()
    {
        if (string.IsNullOrEmpty(RuntimePaths.TestDirectory)) throw new InvalidOperationException("需要隔离测试库。");
        const string get = "get_upload_priority_targets", set = "set_upload_priority_target";
        const long uid = 99;
        static MethodInfo Mcp(string name) => typeof(CreatorMcpServer).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static)!;
        var caps = JsonSerializer.SerializeToElement(Mcp("DesktopCapabilities").Invoke(null, null));
        var operations = caps.GetProperty("operations").EnumerateArray()
            .Where(x => x.GetProperty("operation").GetString() is get or set).ToArray();
        Check(operations.Length == 2 && operations.All(x => x.GetProperty("scope").GetString() == "account" &&
            !x.GetProperty("changesAccount").GetBoolean()), "优先顺序绑定当前账号，两种操作均不修改平台账号");
        var tools = JsonSerializer.SerializeToElement(Mcp("ToolDefinitions").Invoke(null, null))
            .EnumerateArray().ToDictionary(x => x.GetProperty("name").GetString()!);
        var read = tools[get].GetProperty("inputSchema");
        var write = tools[set].GetProperty("inputSchema");
        var props = write.GetProperty("properties");
        Check(tools[get].GetProperty("annotations").GetProperty("readOnlyHint").GetBoolean() &&
            !tools[set].GetProperty("annotations").GetProperty("readOnlyHint").GetBoolean() &&
            new[] { get, set }.All(name => !tools[name].GetProperty("annotations").GetProperty("openWorldHint").GetBoolean() &&
                !tools[name].GetProperty("annotations").GetProperty("destructiveHint").GetBoolean() &&
                !tools[name].GetProperty("inputSchema").GetProperty("additionalProperties").GetBoolean()) &&
            !read.GetProperty("properties").EnumerateObject().Any() && props.EnumerateObject().Count() == 3 &&
            props.GetProperty("collection").GetProperty("type").GetString() == "string" &&
            props.GetProperty("episode").GetProperty("maximum").GetInt32() == 100000 &&
            props.GetProperty("clear").GetProperty("type").GetString() == "boolean" &&
            write.GetProperty("required").EnumerateArray().Select(x => x.GetString()).ToHashSet()
                .SetEquals(["collection", "episode", "clear"]), "优先查询无参数，写入只接受明确的合集、集数和清除选择");

        // Exercise both MCP encoders and the shell route in memory. No listener, app start or platform connection.
        var host = (MainWindow)RuntimeHelpers.GetUninitializedObject(typeof(MainWindow));
        var studio = new ContentControl();
        Set(host, "StudioHost", studio);
        Task<CreatorReply> Call(string operation, object args, bool envelope = false)
        {
            string command = envelope
                ? (string)Mcp("BuildDesktopControlCommand").Invoke(null,
                    [JsonSerializer.SerializeToElement(new { arguments = new { operation, arguments = args } })])!
                : (string)Mcp("BuildDesktopOperationCommand").Invoke(null,
                    [operation, JsonSerializer.SerializeToElement(new { arguments = args })])!;
            return host.HandleCreatorCommandAsync(command);
        }
        Task<CreatorReply> Get(bool envelope = false) => Call(get, new { }, envelope);
        Task<CreatorReply> Change(string collection, int episode, bool clear = false, bool envelope = false) =>
            Call(set, new { collection, episode, clear }, envelope);
        static (string, int)[] Targets(CreatorReply reply)
        {
            if (!reply.Ok) throw new InvalidOperationException(reply.State + " " + reply.Message);
            var snapshot = JsonSerializer.SerializeToElement(reply.Snapshot, JsonSerializerOptions.Web);
            if (snapshot.EnumerateObject().Count() != 2 ||
                snapshot.GetProperty("summary").ValueKind != JsonValueKind.String ||
                snapshot.GetProperty("targets").ValueKind != JsonValueKind.Array ||
                snapshot.GetRawText().Contains("SENSITIVE", StringComparison.Ordinal) ||
                reply.Message.Contains("SENSITIVE", StringComparison.Ordinal))
                throw new Exception("优先列表缺少摘要或错误回显了账号标识。");
            return snapshot.GetProperty("targets").EnumerateArray().Select(x =>
            {
                if (x.EnumerateObject().Count() != 3 ||
                    x.GetProperty("name").ValueKind != JsonValueKind.String ||
                    x.GetProperty("collection").ValueKind != JsonValueKind.String ||
                    !ArchiveCapture.Id(x.GetProperty("collection").GetString()!) ||
                    x.GetProperty("episode").GetInt32() is < 0 or > 100000 ||
                    x.EnumerateObject().Any(p => p.Name is not ("collection" or "episode" or "name")))
                    throw new Exception("只应公开合集编号、集数和展示名称。");
                return (x.GetProperty("collection").GetString()!, x.GetProperty("episode").GetInt32());
            }).ToArray();
        }

        Check((await Get()).State == "offline" && (await Change("71", 0, envelope: true)).State == "offline" &&
            studio.Content == null, "冷工作台不会因查询或设置优先而创建、登录或启动");
        using var db = new Store(RuntimePaths.Database);
        using var remote = new DirectoryFixture { Offline = true };
        using var creator = new NativeCreator(remote, remote);
        var pane = new CreatorWorkspace();
        studio.Content = pane;
        Set(pane, "client", creator);
        var queue = Read<AutoQueuePanel>(pane, "queue");
        void Owner(long id) => typeof(NativeCreator).GetProperty(nameof(NativeCreator.Account))!
            .SetValue(creator, new NativeIdentity(id, "SENSITIVE"));
        Check((await Get(true)).State == "loginRequired" && (await Change("", 0, true)).State == "loginRequired",
            "未登录时拒绝读取和清空本机账号的优先项");
        Owner(uid);
        Check((await Get()).State == "notSynced" && (await Change("71", 0)).State == "notSynced",
            "登录账号与队列尚未同步时拒绝操作");
        db.SaveBangumiCalendar([new(401, "星港", "星港", 1, 2026), new(402, "晚风", "晚风", 2, 2026)]);
        foreach (var (show, name, subject, collection) in new[] { ("port", "星港", 401, "71"), ("wind", "晚风", 402, "72") })
        {
            db.UpsertLibraryShow(show, name, name, [], collection);
            db.BindBangumi(show, subject);
            foreach (string permission in new[] { "tracking", "download", "upload" }) db.SetPermission(show, permission, true);
        }
        var directory = new CreatorDirectory(DateTimeOffset.UtcNow, [],
            [new(71, "星港", 0, 0, [], true), new(72, "晚风", 0, 0, [], true)], 1);
        typeof(NativeCreator).GetProperty(nameof(NativeCreator.Directory))!.SetValue(creator, directory);
        await queue.UseDirectory(directory, uid);
        var original = db.Control();
        var permissions = NativeAutoSlot.Preview(db, uid);
        Check(permissions.Count == 2 && Targets(await Get()).Length == 0, "隔离账号有两个已绑定项目，初始无优先项");
        Check(Targets(await Change("71", 0)).SequenceEqual([("71", 0)]) &&
            Targets(await Get(true)).SequenceEqual([("71", 0)]), "整部优先写入和桌面兼容入口读回一致");
        var initialOrder = Read<UploadPriorityOrder>(queue, "uploadOrder");
        var initialNames = Read<WorkNames>(queue, "workNames");
        try
        {
            var names = WorkNames.Read(db, directory);
            var labels = Read<Dictionary<string,string>>(names, "collections");
            Set(queue, "workNames", names);
            var privateAudit = new UploadSeriesAudit(3, 3, 0, "SENSITIVE", new Dictionary<int,string> { [1] = "SENSITIVE" });
            Set(queue, "uploadOrder", new UploadPriorityOrder(initialOrder, uid, directory,
                new() { ["71"] = privateAudit }, []));
            foreach (var malformed in new[] { @"D:\SENSITIVE\3.mp4", "https://site.invalid/SENSITIVE",
                "SESSDATA=SENSITIVE", "星港\nSENSITIVE", "voucher=SENSITIVE", "uid=12345678 SENSITIVE" })
            {
                labels["71"] = malformed;
                var readback = await Get();
                var snapshot = JsonSerializer.SerializeToElement(readback.Snapshot, JsonSerializerOptions.Web);
                Check(Targets(readback).SequenceEqual([("71", 0)]) &&
                    snapshot.GetProperty("targets")[0].GetProperty("name").GetString() == "合集 71" &&
                    snapshot.GetProperty("summary").GetString() == "合集 71 · 整部",
                    "优先快照不带本机审核证据，异常展示名在列表和摘要中均回退到合集号");
            }
            labels["71"] = "星港 / 晚风";
            Set(queue, "uploadOrder", new UploadPriorityOrder([initialOrder.Targets.Single() with { ReadyOnly = true }]));
            var readyOnly = await Get(true);
            Check(Targets(readyOnly).SequenceEqual([("71", 0)]) &&
                JsonSerializer.SerializeToElement(readyOnly.Snapshot, JsonSerializerOptions.Web).GetProperty("summary").GetString()
                    == "星港 / 晚风 · 仅优先可投" && db.UploadPriorities(uid).Targets.SequenceEqual(initialOrder.Targets),
                "仅优先可投保持原三字段，摘要说明模式，读取不改本机顺序和设置");
        }
        finally
        {
            Set(queue, "workNames", initialNames);
            Set(queue, "uploadOrder", initialOrder);
        }
        Check(!(await Change("72", 3)).Ok && !(await Change("73", 0)).Ok &&
            Targets(await Get()).SequenceEqual([("71", 0)]), "不可见的单集和目录外的合集不会改变已有优先项");

        var row = new CreatorQueueItem(1, "72", "晚风", 3, "第3话", "offline.mp4", "done", "pending", false, false, false, false, null, true);
        var pick = new CreatorPick(row, "测试顺序", 1, []) { Choices = [row] };
        typeof(AutoQueuePanel).GetMethod("ShowManualQueue", Flags)!.Invoke(queue, [pick]);
        Check(Targets(await Change("72", 3, envelope: true)).SequenceEqual([("72", 3), ("71", 0)]) &&
            Targets(await Get()).SequenceEqual([("72", 3), ("71", 0)]), "单集优先排在整部之前，兼容写入和独立查询结果一致");
        var saved = db.UploadPriorities(uid).Targets.ToArray();
        Set(queue, "queueEditBusy", true);
        try
        {
            var pending = await Get();
            Check(pending.State == "notSynced" && pending.Snapshot == null && !(await Change("", 0, true)).Ok &&
                db.UploadPriorities(uid).Targets.SequenceEqual(saved), "重排期间不把旧快照当新结果，拒绝并发清空");
        }
        finally { Set(queue, "queueEditBusy", false); }
        Owner(100);
        Check((await Get()).State == "notSynced" && (await Change("", 0, true)).State == "notSynced" &&
            !db.UploadPriorities(100).Any && db.UploadPriorities(uid).Targets.SequenceEqual(saved),
            "切换账号时不泄露原账号优先顺序，不跨号清除");
        Owner(uid);
        foreach (var invalid in new object[] {
            new { }, new { clear = true }, new { episode = 0, clear = true }, new { collection = "", clear = true },
            new { collection = "", episode = 0 }, new { collection = "", episode = 0, clear = false },
            new { collection = "", episode = 1, clear = true }, new { collection = " ", episode = 0, clear = true },
            new { collection = (string?)null, episode = 0, clear = true }, new { collection = 71, episode = 0, clear = true },
            new { collection = "71", episode = "0", clear = true }, new { collection = "71", episode = -1, clear = true },
            new { collection = "71", episode = 100001, clear = true }, new { collection = "71", episode = 1.1, clear = true },
            new { collection = "71", episode = 0, clear = "true" }, new { collection = "71", episode = 0, clear = true, uid },
            new { collection = "71", episode = 0, clear = false, readyOnly = true },
            new { collection = "71", episode = 0, clear = true, review = "SENSITIVE" },
            new { collection = "71", episode = 0, clear = false, name = "SENSITIVE" },
            new { collection = "071", episode = 0, clear = true }, new { collection = "７１", episode = 0, clear = true },
            new { collection = "0", episode = 0, clear = true }, new { collection = "+71", episode = 0, clear = true },
            new { collection = "71 ", episode = 0, clear = true }, new { collection = "9007199254740992", episode = 0, clear = true }
        })
            Check((await Call(set, invalid)).State == "invalid", "优先项拒绝缺字段、错误类型、错误范围和未授权参数");
        using var duplicate = JsonDocument.Parse("""{"collection":"71","collection":"","episode":0,"clear":true}""");
        Check((await host.HandleCreatorCommandAsync(CreatorControlProtocol.Encode(set, duplicate.RootElement))).State == "invalid" &&
            (await Call(get, new { clear = true }, true)).State == "invalid" &&
            db.UploadPriorities(uid).Targets.SequenceEqual(saved), "重复字段和查询夹带写入参数均不能清空或改写顺序");
        Check(Targets(await Change("71", 0, true)).SequenceEqual([("72", 3)]) &&
            Targets(await Change("71", 0)).SequenceEqual([("71", 0), ("72", 3)]) &&
            Targets(await Change("72", 3, true)).SequenceEqual([("71", 0)]), "撤销整部或单集仅移除指定目标，保留其他优先项");
        Check(Targets(await Change("", 0, true, true)).Length == 0 && Targets(await Get()).Length == 0 &&
            !db.UploadPriorities(uid).Any, "显式空合集、零集和清除开关可清空本账号优先项");
        Check(db.Control() == original && permissions.SetEquals(NativeAutoSlot.Preview(db, uid)) &&
            !pane.WorkflowStartRequested && Read<object?>(pane, "slot") == null && Read<object?>(pane, "running") == null &&
            remote.Requests == 0 && remote.Writes == 0, "整个过程不启动工作流、不授权、不修改投稿权限、无平台请求");
        pane.EndSession();
    }
}
