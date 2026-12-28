using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Data.Sqlite;
using Xuji.Core;

internal static partial class Program
{
    [StructLayout(LayoutKind.Sequential)]
    struct Counters { public ulong Reads, Writes, Other, Bytes, Written, OtherBytes; }
    [DllImport("kernel32.dll", SetLastError=true)]
    static extern bool GetProcessIoCounters(nint process, out Counters counters);

    static Counters Totals()
    {
        using var current = Process.GetCurrentProcess();
        if (!GetProcessIoCounters(current.Handle, out var counters)) throw new IOException();
        return counters;
    }

    static int tests;
    static void Check(bool ok,string name)
    {
        if (!ok) throw new InvalidOperationException(name);
        Console.WriteLine($"PASS {++tests} {name}");
    }

    static void ExpectFailure(Action action,string name)
    {
        try { action(); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or SqliteException)
        { Check(true,name); return; }
        throw new InvalidOperationException(name);
    }

    static SqliteConnection Open(string path)
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = path, Mode = SqliteOpenMode.ReadWrite, Pooling = false }.ToString());
        db.Open();
        return db;
    }
    static void Sql(SqliteConnection db, string sql)
    {
        using var cmd = db.CreateCommand(); cmd.CommandText = sql; cmd.ExecuteNonQuery();
    }

    static ulong ReadCost(Action tick, int n, string mode)
    {
        tick();
        var clock = Stopwatch.StartNew();
        var before = Totals();
        for (int i = 0; i < n; i++) tick();
        var after = Totals();
        Console.WriteLine($"{mode}: {n} polls, {after.Reads-before.Reads} reads, {(after.Bytes-before.Bytes)/1048576d:F3} MiB, {clock.ElapsedMilliseconds} ms");
        return after.Bytes-before.Bytes;
    }

    static string Encoder(string? explicitFile)
    {
        static bool Paired(string file) => File.Exists(file) &&
            File.Exists(Path.Combine(Path.GetDirectoryName(file)!,"ffprobe.exe"));
        string? selected=explicitFile??Environment.GetEnvironmentVariable("XUJI_TEST_FFMPEG");
        if (!string.IsNullOrWhiteSpace(selected))
        {
            selected=Path.GetFullPath(selected);
            if (Paired(selected)) return selected;
            throw new FileNotFoundException("给定 FFmpeg 路径下缺少 ffmpeg.exe 或配套 ffprobe.exe。");
        }
        foreach(string entry in (Environment.GetEnvironmentVariable("PATH")??"").Split(Path.PathSeparator,
                    StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries))
        {
            string dir=entry.Trim('"');
            if (!Path.IsPathFullyQualified(dir)) continue;
            var candidate=Path.Combine(dir,"ffmpeg.exe");
            if (Paired(candidate)) return candidate;
        }
        throw new FileNotFoundException("请通过参数或 PATH 指定 ffmpeg.exe 及同目录的 ffprobe.exe。");
    }

    static async Task Main(string[] args)
    {
        var mode=args.FirstOrDefault() is "--decode" or "--encode" or "--switch" ? args[0] : null;
        var paths=mode==null?args:args[1..];
        if(paths.Length>1)throw new ArgumentException("WorkerPollCheck [--decode | --encode | --switch] [ffmpeg.exe]");
        var encoder=Encoder(paths.FirstOrDefault());
        var folder = Directory.CreateTempSubdirectory("Xuji-WorkerPoll-").FullName;
        RuntimePaths.TestDirectory = folder;
        string file = RuntimePaths.Database;
        try
        {
            if (mode!=null)
            {
                await CompareDecode(folder,encoder,mode);
                return;
            }
            await VerificationCheck();
            using var db = new Store(file);
            using var other = Open(file);
            db.SetDispatch(new(WorkMode.Prepare, PriorityMode.Normal));
            db.StartDrill();
            var active = db.Control();
            Sql(other,"""
                CREATE TABLE pressure(id INTEGER PRIMARY KEY, pad BLOB NOT NULL);
                WITH RECURSIVE items(i) AS (VALUES(1) UNION ALL SELECT i+1 FROM items WHERE i<960)
                INSERT INTO pressure SELECT i, zeroblob(3100) FROM items;
                PRAGMA wal_checkpoint(TRUNCATE);
                """);
            long now = 0;
            using var poll = new Store.WorkerPoll(file, () => now);
            var current = poll.Next(out var state);
            Check(state==active && ReferenceEquals(current,poll.Next(out _)), "同一消费循环复用连接");
            using var second = new Store.WorkerPoll(file);
            Check(!ReferenceEquals(current,second.Next(out _)), "不同消费循环独立连接");
            const int count = 32;
            ulong baseline = ReadCost(() => { using var open=new Store(file); _=open.Control(); }, count, "reopen");
            ulong steady = ReadCost(() => poll.Next(out _), count, "reused");
            Check(baseline > 64*1024*1024 && steady < baseline/8, "约四兆库的常态控制轮询读取量至少下降八成");
            ulong changing = ReadCost(() => {
                Sql(other, "UPDATE pressure SET pad=randomblob(3100) WHERE id=1");
                _=poll.Next(out _);
            }, count, "wal-writes");
            Check(changing < baseline/4, "另一连接持续提交 WAL 不引起每轮整库扫描");
            var initialState=db.Control();
            await Task.WhenAll(Enumerable.Range(0,4).Select(i=>Task.Run(() =>
            {
                using var reader=new Store.WorkerPoll(file);
                using var writer=Open(file);
                for(int row=0;row<12;row++){
                    Sql(writer,$"UPDATE pressure SET pad=randomblob(3100) WHERE id={10+i}");
                    if(reader.Next(out var seen).Control()!=initialState||seen!=initialState)
                        throw new Exception("读取到错误代次");
                }
            })));
            Check(poll.Next(out _).Control()==initialState, "四路独立连接并行读写不共用事务");
            current=poll.Next(out _);
            now += 20_001;
            Check(!ReferenceEquals(current,current=poll.Next(out _)), "超过 20 秒重新完整验库");
            Sql(other, "CREATE TABLE moved(id INTEGER PRIMARY KEY)");
            Check(!ReferenceEquals(current,current=poll.Next(out _)), "结构变化立即重新完整验库");
            db.Stop();
            Check(!ReferenceEquals(current,current=poll.Next(out state)) && state==db.Control() && state.Intent=="stopped", "另一连接停止在下一次轮询生效");
            db.StartDrill();
            Check(!ReferenceEquals(current,current=poll.Next(out state)) && state.Generation!=active.Generation, "启动代次变化不复用旧连接");
            Check(!await current.RunNextRenderAsync(default,active.Generation), "旧代次不能领取新渲染");
            var markers = file + ".write-hold";
            File.WriteAllText(markers, "test");
            ExpectFailure(() => poll.Next(out _), "写保护无需等待 20 秒窗口");
            File.Delete(markers);
            var reopened = poll.Next(out _);
            Check(!ReferenceEquals(current, reopened), "故障后重新核实连接");
            poll.Reset();
            Check(!ReferenceEquals(reopened, poll.Next(out _)), "锁冲突后使连接失效");
            Sql(other, "UPDATE control SET intent='invalid' WHERE id=1");
            ExpectFailure(() => poll.Next(out _), "每轮仍检查控制行非法值");
            Sql(other, "UPDATE control SET intent='simulation' WHERE id=1");
            string input = Directory.CreateDirectory(Path.Combine(folder, "input")).FullName;
            var media = Path.Combine(input,"original.mp4");
            var tail = Path.Combine(input,"tail.mp4");
            File.WriteAllText(media,"test original"); File.WriteAllText(tail,"test tail");
            db.UpsertLibraryShow("demo","测试","测试",[],"");
            db.SetPermission("demo","tracking",true);
            db.SetPermission("demo","download",true);
            var id = db.EnqueueRender("demo",media,tail,Path.Combine(folder,"out","out.mp4"),
                encoder,Path.Combine(Path.GetDirectoryName(encoder)!,"ffprobe.exe"));
            var claim = db.ClaimRender(expectedGeneration:db.Control().Generation) ?? throw new InvalidOperationException("无测试任务");
            Check(claim.Id == id && poll.Next(out _).RenderStillAllowed(claim), "运行中出片最初具有权限");
            _=poll.Next(out _);
            ulong prior = ReadCost(() => { using var store=new Store(file);_=store.RenderStillAllowed(claim); }, count, "watcher-reopen");
            ulong after = ReadCost(() => poll.Next(out _).RenderStillAllowed(claim), count, "watcher-reuse");
            Check(after < prior/8,"运行中原片权限轮询保持轻量");
            db.SetScopePaused("preparation","",true);
            Check(!poll.Next(out _).RenderStillAllowed(claim), "另一连接暂停准备队列立即生效");
            db.SetScopePaused("preparation","",false);
            Check(poll.Next(out _).RenderStillAllowed(claim), "恢复准备队列不残留旧快照");
            db.SetPermission("demo", "download",false);
            Check(!poll.Next(out _).RenderStillAllowed(claim), "另一连接撤销该番下载授权立即生效");
            db.SetPermission("demo", "download",true);
            db.CancelRenderJob(id);
            Check(!poll.Next(out _).RenderStillAllowed(claim), "另一连接单项取消立即生效");
            db.FinishRender(claim,null,"CANCELLED");
            Check(db.RenderJobs().Single(x=>x.Id==id).State=="cancelled", "取消不会保存为成功成片");
            await CheckBackgroundSignals(file,db,other);
            var failed = Path.Combine(folder,"broken.db");
            using(var broken = new Store(failed)) { }
            SqliteConnection.ClearAllPools();
            using var corrupted = new Store.WorkerPoll(failed);
            _=corrupted.Next(out _);
            using (var f = new FileStream(failed,FileMode.Open,FileAccess.Write, FileShare.ReadWrite))
                f.SetLength(20);
            ExpectFailure(() => corrupted.Next(out _),"运行中库被截断立即停止");
            var pageFile=Path.Combine(folder,"page-check.db");
            long rootPage;
            int size;
            using(var init = new Store(pageFile)) { }
            using(var init = Open(pageFile)){
                Sql(init,"CREATE TABLE checks(id INTEGER PRIMARY KEY,text TEXT); INSERT INTO checks VALUES(1,'row'); PRAGMA wal_checkpoint(TRUNCATE);");
                using var cmd=init.CreateCommand();
                cmd.CommandText="SELECT rootpage FROM sqlite_master WHERE name='checks'";
                rootPage=(long)cmd.ExecuteScalar()!;
                cmd.CommandText="PRAGMA page_size";
                size=Convert.ToInt32(cmd.ExecuteScalar());
            }
            SqliteConnection.ClearAllPools();
            using(var f=new FileStream(pageFile,FileMode.Open,FileAccess.Write,FileShare.ReadWrite)){
                f.Position=(rootPage-1)*size;
                f.WriteByte(0xff);
            }
            using var pageCheck = new Store.WorkerPoll(pageFile);
            ExpectFailure(() => pageCheck.Next(out _), "有效文件头下非控制表坏页仍会被完整核验拒绝");
            Console.WriteLine($"WorkerPollCheck PASS {tests}");
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            RuntimePaths.TestDirectory=null;
            Directory.Delete(folder,true);
        }
    }
}
