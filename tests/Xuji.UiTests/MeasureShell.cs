using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Xuji.Core;
using Xuji.Desktop;

partial class Program {
    static void MeasureShell(){
        RuntimePaths.TestDirectory=Directory.CreateTempSubdirectory("xuji-perf-").FullName;
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
        using var store=new Store(RuntimePaths.Database);
        using var p=Process.GetCurrentProcess();
        var sw=Stopwatch.StartNew();
        long bytes=GC.GetTotalAllocatedBytes();
        var main=new MainWindow{ShowActivated=false,ShowInTaskbar=false,Opacity=0};
        void Sample(string name,int delay=250){
            var until=sw.ElapsedMilliseconds+delay;
            do{main.Dispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);Thread.Sleep(25);}while(sw.ElapsedMilliseconds<until);
            p.Refresh();
            long now=GC.GetTotalAllocatedBytes();
            Console.WriteLine($"{name},t={sw.ElapsedMilliseconds},private={p.PrivateMemorySize64/1048576.0:F1},working={p.WorkingSet64/1048576.0:F1},managed={GC.GetTotalMemory(false)/1048576.0:F1},alloc={(now-bytes)/1048576.0:F2},handles={p.HandleCount}");
            bytes=now;
        }
        try{
            main.Show();Sample("cold");Sample("idle",6200);
            var pages=(TabControl)main.FindName("Pages");
            foreach(var page in pages.Items.OfType<TabItem>()){
                pages.SelectedItem=page;main.UpdateLayout();
                main.Dispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);
            }
            Sample("visited");pages.SelectedIndex=0;Sample("home",4200);
            main.Close();Sample("tray",5200);
            Check(store.Control().Intent=="stopped"&&store.Submissions().Count==0,"no submission or worker from performance check");
        }finally{main.AllowSessionExit();main.Close();app.Shutdown();}
    }
}
