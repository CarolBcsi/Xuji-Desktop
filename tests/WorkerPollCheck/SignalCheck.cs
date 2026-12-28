using Microsoft.Data.Sqlite;
using Xuji.Core;

internal static partial class Program
{
    // Invoke only the two in-process consumers on the test database. No named
    // pipe, second Worker, desktop, login session or real account is involved.
    static async Task CheckBackgroundSignals(string path,Store db,SqliteConnection observer)
    {
        long LastSample()
        {
            using var query=observer.CreateCommand();
            query.CommandText="SELECT generation FROM continuity_sample ORDER BY id DESC LIMIT 1";
            return query.ExecuteScalar() is long value ? value : -1;
        }
        var generation=db.Control().Generation;
        using var lifetime=new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var pulse=WorkerHealth.Pulse(path,lifetime.Token);
        var samples=ContinuitySampler.Run(path,lifetime.Token);
        try
        {
            var first=db.ReadWorkerBeat();
            Check(first?.Generation==generation && first.Owner.Pid==Environment.ProcessId && LastSample()==generation,
                "独立会话上报当前进程心跳和持久化样本");
            while (db.ReadWorkerBeat()?.Stamp==first!.Stamp) await Task.Delay(80,lifetime.Token);
            Check(db.ReadWorkerBeat()?.Stamp>first.Stamp, "两秒心跳按时推进");
            db.Stop();
            db.StartDrill();
            var next=db.Control().Generation;
            while (db.ReadWorkerBeat()?.Generation!=next||LastSample()!=next)
                await Task.Delay(80,lifetime.Token);
            Check(generation!=next && !pulse.IsCompleted && !samples.IsCompleted,
                "控制代次变化后心跳与采样均更新");
        }
        finally
        {
            lifetime.Cancel();
            await Task.WhenAll(pulse,samples);
        }
        Check(pulse.IsCompletedSuccessfully&&samples.IsCompletedSuccessfully,"取消独立监测后释放两个会话");
    }
}
