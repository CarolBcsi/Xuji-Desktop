using Microsoft.Data.Sqlite;
using System.IO;
using System.Text.Json;
using Xuji.Core;
using Xuji.Desktop;

static partial class Program
{
    static void RenderTaskMcpChecks()
    {
        string? previous = RuntimePaths.TestDirectory;
        string tempPath = Path.Combine(Directory.GetCurrentDirectory(), ".tmp-render-mcp-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempPath);
        RuntimePaths.TestDirectory = tempPath;
        try
        {
            using (var store = new Store(RuntimePaths.Database)) _ = store.RenderJobs();
            string source = Path.Combine(tempPath, "private-source.mp4");
            string tail = Path.Combine(tempPath, "private-tail.mp4");
            string output = Path.Combine(tempPath, "private-output.mp4");
            using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = RuntimePaths.Database,
                Pooling = false
            }.ToString()))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = """
                    INSERT INTO render_jobs(id,show_id,source,tail,output,ffmpeg,ffprobe,source_hash,tail_hash,state,generation,evidence,error)
                    VALUES(901,'test-show',$source,$tail,$output,'hidden-ffmpeg','hidden-ffprobe','hash-a','hash-b','queued',5,'','')
                    """;
                command.Parameters.AddWithValue("$source", source);
                command.Parameters.AddWithValue("$tail", tail);
                command.Parameters.AddWithValue("$output", output);
                command.ExecuteNonQuery();
            }

            var pane = new CreatorWorkspace();
            CreatorReply? Call(string operation, string json)
            {
                using var document = JsonDocument.Parse(json);
                return pane.HandleMcpRenderTaskControl(new CreatorControlRequest(operation, document.RootElement.Clone()));
            }

            var listed = Call("list_render_tasks", """{"limit":10}""");
            string serialized = JsonSerializer.Serialize(listed?.Snapshot);
            Check(listed is { Ok: true } && serialized.Contains("private-source.mp4", StringComparison.Ordinal) &&
                serialized.Contains("private-output.mp4", StringComparison.Ordinal) &&
                !serialized.Contains(tempPath, StringComparison.OrdinalIgnoreCase) &&
                !serialized.Contains("hidden-ffmpeg", StringComparison.Ordinal),
                "MCP 本机渲染任务列表只暴露有限状态和文件名，不泄露绝对路径或工具路径");

            var stale = Call("cancel_render_task", """{"task_id":901,"expected_generation":4,"expected_state":"queued"}""");
            using (var store = new Store(RuntimePaths.Database))
                Check(stale is { Ok: false, State: "stale" } && store.RenderJobs().Single(x => x.Id == 901).State == "queued",
                    "MCP 取消渲染任务拒绝过期代次且不改队列状态");

            var runningJob = new RenderJob(902, "test-show", source, tail, Path.Combine(tempPath, "running-output.mp4"),
                "hidden-ffmpeg", "hidden-ffprobe", "hash-a", "hash-b", "running", 5, "", "");
            using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = RuntimePaths.Database,
                Pooling = false
            }.ToString()))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = """
                    INSERT INTO render_jobs(id,show_id,source,tail,output,ffmpeg,ffprobe,source_hash,tail_hash,state,generation,evidence,error)
                    VALUES(902,'test-show',$source,$tail,$output,'hidden-ffmpeg','hidden-ffprobe','hash-a','hash-b','running',5,'','')
                    """;
                command.Parameters.AddWithValue("$source", source);
                command.Parameters.AddWithValue("$tail", tail);
                command.Parameters.AddWithValue("$output", runningJob.Output);
                command.ExecuteNonQuery();
            }
            var runningCancel = Call("cancel_render_task", """{"task_id":902,"expected_generation":5,"expected_state":"running"}""");
            using (var store = new Store(RuntimePaths.Database))
            {
                var job = store.RenderJobs().Single(x => x.Id == 902);
                Check(runningCancel is { Ok: true } && job.State == "running" && job.Error == "CANCEL_REQUESTED",
                    "MCP 取消运行中渲染只发取消信号，保留 worker 收尾状态");
                store.FinishRender(runningJob, null, "CANCELLED_OR_STOPPED");
                Check(store.RenderJobs().Single(x => x.Id == 902).State == "cancelled",
                    "worker 收到取消信号后由原生完成路径收尾为 cancelled");
            }

            var cancelled = Call("cancel_render_task", """{"task_id":901,"expected_generation":5,"expected_state":"queued"}""");
            using (var store = new Store(RuntimePaths.Database))
                Check(cancelled is { Ok: true } && store.RenderJobs().Single(x => x.Id == 901).State == "cancelled",
                    "MCP 取消操作通过原生 Store 逻辑取消本机待渲染任务");

            var staleRetry = Call("retry_render_task", """{"task_id":901,"expected_generation":4,"expected_state":"cancelled"}""");
            using (var store = new Store(RuntimePaths.Database))
                Check(staleRetry is { Ok: false, State: "stale" } && store.RenderJobs().Single(x => x.Id == 901).State == "cancelled",
                    "MCP 重试渲染任务拒绝过期代次且不重入队");

            var blockedRetry = Call("retry_render_task", """{"task_id":901,"expected_generation":5,"expected_state":"cancelled"}""");
            using (var store = new Store(RuntimePaths.Database))
                Check(blockedRetry is { Ok: false, State: "blocked" } && store.RenderJobs().Single(x => x.Id == 901).State == "cancelled",
                    "MCP 重试复用原生源文件与指纹核验，缺失源素材时保持任务取消状态");
        }
        finally
        {
            RuntimePaths.TestDirectory = previous;
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(tempPath)) Directory.Delete(tempPath, recursive: true);
        }
    }
}
