global using System.IO;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Data.Sqlite;
using Xuji.Core;
using Xuji.Desktop;

partial class Program {
    sealed class IsolatedApp:App {protected override void OnStartup(StartupEventArgs e){}}
    [StructLayout(LayoutKind.Sequential)]
    struct Io {public ulong Reads,Writes,Other,Bytes,Written,OtherBytes;}
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool GetProcessIoCounters(nint process,out Io io);
    static void Check(bool ok,string name){
        if(!ok)throw new InvalidOperationException(name);
        Console.WriteLine("PASS "+name);
    }
    static void Sql(SqliteConnection db,string sql){
        using var cmd=db.CreateCommand();cmd.CommandText=sql;cmd.ExecuteNonQuery();
    }
    static (long Read,long Alloc) Measure(string label,Action work){
        using var p=Process.GetCurrentProcess();
        if(!GetProcessIoCounters(p.Handle,out var before))throw new IOException();
        long allocated=GC.GetAllocatedBytesForCurrentThread(),start=Stopwatch.GetTimestamp();
        work();
        var time=Stopwatch.GetElapsedTime(start);
        long bytes=GC.GetAllocatedBytesForCurrentThread()-allocated;
        if(!GetProcessIoCounters(p.Handle,out var after))throw new IOException();
        p.Refresh();
        Console.WriteLine($"{label} ms={time.TotalMilliseconds:F1} readKiB={(after.Bytes-before.Bytes)/1024.0:F1} allocKiB={bytes/1024.0:F1} privateMiB={p.PrivateMemorySize64/1048576.0:F1}");
        return ((long)(after.Bytes-before.Bytes),bytes);
    }
    [STAThread]
    static void Main(string[] args){
        bool measureOnly=args is ["--measure-only"];
        var folder=Directory.CreateTempSubdirectory("xuji-window-check-");
        RuntimePaths.TestDirectory=folder.FullName;
        try{
            if(!measureOnly){TransferDisplayCheck();ArchiveCaptionCheck();}
            if(args is ["--receipts"]){ReceiptIndexCheck();return;}
            if(args is ["--progress"]){ProgressReadCheck();return;}
            if(!measureOnly)ProgressReadCheck();
            Run(measureOnly,args is ["--cover-profile"]);
        }
        catch(Exception ex){
            Console.Error.WriteLine(ex);
            Environment.ExitCode=1;
        }
        finally{
            SqliteConnection.ClearAllPools();
            folder.Delete(true);
        }
    }
    static void Run(bool measureOnly,bool coversOnly){
        if(!measureOnly&&!coversOnly){HomeSummaryCheck();ReceiptIndexCheck();}
        var app=new IsolatedApp{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
        app.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/Xuji.Desktop;component/WorkspaceTheme.xaml",UriKind.Relative)});
        const BindingFlags access=BindingFlags.Instance|BindingFlags.NonPublic;
        typeof(App).GetProperty("LocalStart",access)!.SetValue(app,true);
        Check(app.LocalStart&&!CreatorProfile.Exists,"隔离启动，禁用真实账号及队列恢复");
        using var store=new Store(RuntimePaths.Database);
        if(coversOnly){CoverReadProfile(store);return;}
        using var writer=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=RuntimePaths.Database,Pooling=false}.ToString());
        writer.Open();
        Sql(writer,"""
            CREATE TABLE load_fixture(data BLOB);
            INSERT INTO load_fixture VALUES(zeroblob(14680064));
            WITH RECURSIVE s(n) AS (SELECT 1 UNION ALL SELECT n+1 FROM s WHERE n<500)
            INSERT INTO shows(id,site,local,tracking,download,upload,aliases,season)
            SELECT 'perf-'||n,'示例作品'||n,'',1,1,0,'{}','' FROM s;
            PRAGMA wal_checkpoint(TRUNCATE);
            """);
        MainWindow w=null!;
        Measure("window",()=>{
            w=new MainWindow{ShowActivated=false,ShowInTaskbar=false,Opacity=0};
            w.Show();w.UpdateLayout();
        });
        try{
            var tick=typeof(MainWindow).GetMethod("RefreshVisible",access)!.CreateDelegate<Action>(w);
            var pages=(TabControl)w.FindName("Pages");
            void Select(string title){
                pages.SelectedItem=pages.Items.OfType<TabItem>().Single(t=>t.Header as string==title);
                w.UpdateLayout();
            }
            void Repeat(int n,Action refresh){for(int i=0;i<n;i++)refresh();}
            tick();
            var idle=Measure("home-10",()=>Repeat(10,tick));
            var filter=(TextBox)w.FindName("PageFilter");
            string[] deferred=["投稿准备","档案汇总","档案查重","名称记录","目录监测","逐集进度","批量收件"];
            TabItem Tab(string key)=>pages.Items.OfType<TabItem>().Single(t=>t.Header as string==key);
            if(!measureOnly)Check(deferred.All(key=>Tab(key).Content==null),"七个后台工具首次进入时才创建");
            Measure("menu-12",()=>Repeat(3,()=>{filter.Text="投";filter.Text="投稿";filter.Text="投稿 回查";filter.Clear();}));
            Measure("library-open",()=>Select("追番库"));
            var search=(TextBox)w.FindName("Search");
            var shows=(DataGrid)w.FindName("Shows");
            Check(shows.Items.Count==500,"500 部作品可见");
            var typed=Measure("search-12",()=>Repeat(3,()=>{search.Text="示例";search.Text="示例作品";search.Text="示例作品5";search.Clear();}));
            tick();
            var library=Measure("library-10",()=>Repeat(10,tick));
            Check(shows.Items.Count==500&&store.Control().Intent=="stopped","筛选不丢条目、不启动任务");
            if(measureOnly)return;
            Check(idle.Read<2*1024*1024&&library.Read<2*1024*1024&&typed.Read<1024*1024,"连续刷新与输入不再逐次扫描 14 MiB 库");
            search.Text="新译名";
            Check(shows.Items.Count==0,"筛选前无该名称");
            Sql(writer,"UPDATE shows SET site='新译名' WHERE id='perf-23'");
            tick();
            Check(shows.Items.Count==1&&((ShowRow)shows.Items[0]).Id=="perf-23","其他连接修改在下次刷新立即可见");
            search.Clear();
            LibraryFilteringCheck(w,store);
            var hold=RuntimePaths.Database+".write-hold";
            File.WriteAllText(hold,"fixture");
            tick();
            var status=(TextBlock)w.FindName("Status");
            Check(status.Text.Contains("刷新未完成")||status.Text.Contains("读取失败"),"连接复用不会绕过存储保护");
            File.Delete(hold);
            Sql(writer,"UPDATE shows SET site='解除后' WHERE id='perf-23'");
            tick();search.Text="解除后";
            Check(shows.Items.Count==1&&status.Text.Contains("已恢复"),"解除保护后重新打开，清除旧错误");
            status.Text="单项操作已完成";tick();
            Check(status.Text=="单项操作已完成","常规刷新保留用户操作结果");
            foreach(var key in deferred){
                Select(key);
                var panel=Tab(key).Content;
                Select("工作台");Select(key);
                Check(panel is UserControl&&ReferenceEquals(panel,Tab(key).Content),"重访复用 "+key);
            }
            Select("运行记录");
            var logs=(DataGrid)typeof(EventLogPanel).GetField("grid",access)!.GetValue(w.LogPanel)!;
            int count=logs.Items.Count;
            Sql(writer,"INSERT INTO events(at,kind,detail) VALUES('2026-12-28T10:00:00Z','fixture','changed')");
            tick();
            Check(logs.Items.Count==count+1,"外部写入的记录按原频率出现");
            PanelActivationCheck(w,store);
            AccountReadCheck(store,writer);
            ReceiptStartupCheck();
            JournalActionCheck(store);
            ParallelCoverCheck(store);
            ManualCoverCheck(w);
            CollectionCoverCheck(store);
            LifetimeCheck(w,store);
            WatchProgressCheck(w,store);
            SourceDecisionCheck(store,writer);
            PriorityButtonCheck(w,store);
            WorkspaceJourneyCheck(w,store,writer);
            w.WindowState=WindowState.Minimized;
            var minimized=Measure("minimized-10",()=>Repeat(10,tick));
            Check(minimized.Read<128*1024&&store.Control().Intent=="stopped","最小化不刷新，不改变队列状态");
        }finally{w.AllowSessionExit();w.Close();app.Shutdown();}
    }
}
