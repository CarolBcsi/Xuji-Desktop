using System.Diagnostics;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Xuji.Core;

// Opt-in: inspect a saved directory against a consistent, isolated DB snapshot.
// No account access, no API calls and no writes to the original library.
static class SnapshotAudit {
    sealed record Report(long Uid,CreatorDirectory Snapshot);
    internal static void Inspect(string data,string reportPath) {
        var report=JsonSerializer.Deserialize<Report>(File.ReadAllBytes(reportPath))??throw new InvalidDataException();
        if(!File.Exists(data)||report.Uid<=0||!NativeRepairPlan.Complete(report.Snapshot))
            throw new InvalidDataException("要求完整且时效内的本地目录和现有资料库");
        var temp=Directory.CreateTempSubdirectory("Xuji-ReadAudit-");
        try {
            RuntimePaths.TestDirectory=temp.FullName;
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(Store).TypeHandle);
            using(var src=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=data,Mode=SqliteOpenMode.ReadOnly,Pooling=false}.ToString()))
            using(var dst=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=RuntimePaths.Database,Pooling=false}.ToString())){
                src.Open();dst.Open();src.BackupDatabase(dst);
            }
            using var db=new Store(RuntimePaths.Database);
            var watch=Stopwatch.StartNew();
            var rows=NativeMembershipAudit.Plan(db,report.Uid,report.Snapshot);
            Console.WriteLine($"{report.Snapshot.Captured:O} · {rows.Length} 稿 · {watch.ElapsedMilliseconds}ms");
            foreach(var g in rows.GroupBy(p=>p.Blocked.Length>0?p.Blocked:p.Action).OrderByDescending(g=>g.Count()))
                Console.WriteLine($"{g.Count()} {g.Key} · 入集 {g.Count(p=>p.Member)} · 公开未匹配 {g.Count(p=>!p.Member&&p.Video.State==0)}");
            var members=report.Snapshot.Seasons.SelectMany(s=>s.Members).ToHashSet();
            var missing=rows.Where(p=>!members.Contains(p.Video.Aid)&&p.Video.State==0).ToArray();
            Console.WriteLine($"账号内公开且未入任何合集 {missing.Length}");
            foreach(var group in missing.GroupBy(p=>(p.Collection,p.Blocked)).Take(30))
                Console.WriteLine($"{group.Key.Collection} · {group.Count()} · {group.First().Video.Title} · {group.Key.Blocked}");
            foreach(var row in missing.Where(p=>p.Collection==0))
                Console.WriteLine($"未绑定 {row.Video.Title[..Math.Min(row.Video.Title.Length,80)]}");
            foreach(var g in ExistingOrder.Audit(report.Snapshot,db).GroupBy(r=>r.Status)) {
                Console.WriteLine($"合集 {g.Key} · {g.Count()}");
                if(g.Key!="已升序")foreach(var row in g.Take(10))
                    Console.WriteLine($"{row.Current} {row.Protection} {string.Join(" / ",row.Entries.Take(2))}");
            }
        } finally {
            SqliteConnection.ClearAllPools();
            if(temp.Parent?.FullName.Equals(Path.TrimEndingDirectorySeparator(Path.GetTempPath()),StringComparison.OrdinalIgnoreCase)==true&&
                temp.Name.StartsWith("Xuji-ReadAudit-",StringComparison.Ordinal)&&temp.LinkTarget==null)temp.Delete(true);
        }
    }
}
