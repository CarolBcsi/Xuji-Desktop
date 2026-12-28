using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Data.Sqlite;
using Xuji.Core;
using Xuji.Desktop;

static class Program {
    const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic;
    static int passed;
    static void Check(bool ok,string message){
        if(!ok)throw new InvalidOperationException(message);
        Console.WriteLine($"PASS {++passed} {message}");
    }
    [STAThread] static int Main(){
        var root=Directory.CreateTempSubdirectory("Xuji-CatalogUi-");
        RuntimePaths.TestDirectory=Directory.CreateDirectory(Path.Combine(root.FullName,"Data")).FullName;
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        app.Startup+=async (_,_)=>{
            try{await Verify();app.Shutdown(0);}
            catch(Exception e){Console.Error.WriteLine(e);app.Shutdown(1);}
        };
        try{return app.Run();}
        finally{
            SqliteConnection.ClearAllPools();
            if(root.Parent?.FullName.Equals(Path.TrimEndingDirectorySeparator(Path.GetTempPath()),StringComparison.OrdinalIgnoreCase)==true&&
               root.Name.StartsWith("Xuji-CatalogUi-",StringComparison.Ordinal)&&root.LinkTarget==null)root.Delete(true);
        }
    }
    static async Task Verify(){
        using var db=new Store(RuntimePaths.Database);
        var session=Guid.NewGuid().ToString("N");
        db.SaveAniChAccount(session,"fixture");
        Check(!db.SourceDownloadAllowed("AniCh")&&db.OnlineWatchHolds().Length==0,"隔离目录未授予下载，站点未暂停");
        var gate=new AniChCatalogSchedule(TimeSpan.FromMilliseconds(110));
        var requests=new List<(string Resource,long At)>();
        Task<T> Record<T>(string operation,T response,string? token){
            if(session!=token)throw new Exception("请求不应使用其他账号");
            requests.Add((operation,Environment.TickCount64));
            if(operation=="线路")throw new InvalidDataException($"HTTP 429 · private · {session}");
            return Task.FromResult(response);
        }
        var w=new AniChWindow((_,_,_)=>throw new Exception("不应调用登录"),
            (title,t,_)=>Record<AniChItem[]>("搜索",[new(21,title,2){DeclaredCount=12}],t),
            (_,t,_)=>Record<AniChEpisode[]>("分集",[new(2,1500,"出发"),new(3,1500,"预定"){AirDate=DateTimeOffset.UtcNow.AddDays(1)},
                new(4,1500,"暂停"){HasResource=false},new(5,10,"特别篇"){Special=true},new(6,1200,"起"),new(6,1300,"止")],t),
            (_,_,t,_)=>Record<AniChLine[]>("线路",[],t),
            findPage:(_,cursor,t,_)=>cursor==21?Record<AniChItem[]>("翻页",[new(19,"星港 第二季",2)],t):
                throw new Exception("错误游标"),catalog:gate);
        T Field<T>(string name)=>(T)typeof(AniChWindow).GetField(name,Members)!.GetValue(w)!;
        string Status()=>Field<TextBlock>("status").Text;
        void Click(string key){
            var button=Field<Button>(key);
            if(!button.IsEnabled)throw new Exception("操作被禁用 "+key+" "+Status());
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,button));
        }
        async Task Idle(){
            for(int i=0;i<250&&Field<CancellationTokenSource?>("active")!=null;i++)await Task.Delay(10);
            Check(Field<CancellationTokenSource?>("active")==null,"请求已结束");
        }
        static void Open(Window dialog){
            dialog.Left=-22000;dialog.Top=-22000;dialog.WindowStartupLocation=WindowStartupLocation.Manual;
            dialog.ShowInTaskbar=false;dialog.ShowActivated=false;dialog.Opacity=0;dialog.Show();
        }
        try{
            Open(w);await Dispatcher.Yield(DispatcherPriority.ContextIdle);
            Field<TextBox>("keyword").Text="星港";
            var block=new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            var busy=gate.Read(()=>block.Task,()=>{},_=>{},default);
            Click("search");Click("cancel");await Idle();
            Check(requests.Count==0&&Status().Contains("取消"),"排队取消不发出网络请求");
            Click("search");
            db.SaveAniChAccount(Guid.NewGuid().ToString("N"),"其他");
            block.SetResult(1);await busy;await Idle();
            Check(requests.Count==0&&Status().Contains("已变化"),"等待期间账号变化，旧请求不得发送");
            db.SaveAniChAccount(session,"fixture");
            Click("search");await Idle();Click("more");await Idle();
            Check(Field<ListBox>("results").Items.Count==2,"未授予下载时仍可搜索和翻页");
            Field<ListBox>("results").SelectedIndex=0;Click("loadEpisodes");await Idle();
            string Label(string list,int index){
                var item=Field<ListBox>(list).Items.GetItemAt(index);
                return item.GetType().GetProperty("Label")!.GetValue(item) as string??"";
            }
            Check(Label("results",0).Contains("更新至 2")&&Label("results",0).Contains("共 12"),"搜索阶段展示来源集数与来源总数");
            Check(Field<ListBox>("episodes").Items.Count==5&&Status().Contains("可查线路 1 集"),"确认同集冲突合并成单行，状态栏注明实际数量");
            string[] issues=["未播","暂无资源","非正片","集号冲突"];
            for(int i=1;i<=issues.Length;i++){
                Field<ListBox>("episodes").SelectedIndex=i;
                Check(Label("episodes",i).Contains(issues[i-1])&&!Field<Button>("loadLines").IsEnabled&&requests.Count==3,
                    "显示并禁用无效分集 · "+issues[i-1]);
            }
            Field<ListBox>("episodes").SelectedIndex=0;Click("loadLines");await Idle();
            Check(requests.Select(x=>x.Resource).SequenceEqual(["搜索","翻页","分集","线路"])&&
                requests.Zip(requests.Skip(1)).All(pair=>pair.Second.At-pair.First.At>=80),
                "手动搜索、翻页、分集和线路共享同一请求间隔");
            Check(Status().Contains("HTTP 429")&&Status().Contains("暂停")&&!Status().Contains(session)&&!Status().Contains("private"),
                "显示脱敏后的限频原因");
            Check(db.OnlineWatchHolds().SequenceEqual([Store.AniChWatchHost])&&
                db.WatchHostStatuses().Single(s=>s.Held).Reason=="HTTP 429","手动触发限频时自动查集也遵守该暂停");
            Click("search");Click("loadEpisodes");Click("loadLines");
            Check(requests.Count==4&&Field<ListBox>("results").Items.Count==2&&Field<ListBox>("episodes").Items.Count==5,
                "暂停期间既不发送请求，也不清空已有结果");
        }finally{w.Close();}
        w=new AniChWindow();
        try{
            Open(w);await Dispatcher.Yield(DispatcherPriority.ContextIdle);
            Check(ReferenceEquals(Field<AniChCatalogSchedule>("catalog"),Store.AniChRequests)&&Status().Contains("HTTP 429"),
                "重新打开标准窗口即显示持久化暂停，手动和自动共享生产调度器");
        }finally{w.Close();}
        Check(db.Control().Intent=="stopped"&&db.Intakes().Count==0&&!db.SourceDownloadAllowed("AniCh")&&
            db.AniChAccount()?.Token==session,"未启动队列、修改下载授权或重登账号");
    }
}
