#if !PRE_LAB43
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Xuji.Core;
using Xuji.Desktop;

partial class Program {
    static void WeekLabUi(string worker,string ffmpeg){
        void Test(bool ok,string label)=>Check(ok,"实训入口 WPF · "+label);
        var home=Directory.CreateTempSubdirectory("xuji-lab-entry-").FullName;
        RuntimePaths.TestDirectory=home;
        using var db=new Store(RuntimePaths.Database);
        if(Store.InstalledVersion is string version)db.ActivateRelease(version);
        worker=Path.GetFullPath(worker);
        ffmpeg=Path.GetFullPath(ffmpeg);
        var original=db.Control();
        var shows=db.Shows();
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
        var owner=new WeekWindow{Opacity=0,ShowActivated=false,ShowInTaskbar=false};
        var entry=(Button)owner.FindName("WeekLab");
        var grid=(DataGrid)owner.FindName("WeekRows");
        int visits=0;
        Exception? failed=null;
        void Inspect(WeekLabWindow window){
            visits++;
            window.Width=window.MinWidth;window.Height=window.MinHeight;
            window.WorkerPath=worker;
            window.UpdateLayout();
            T View<T>(string key) where T:FrameworkElement=>(T)window.FindName("WeekLab"+key);
            Button Btn(string key)=>View<Button>(key);
            string Text(string key)=>View<TextBlock>(key).Text;
            var editor=View<TextBox>("Encoder");
            var consent=View<CheckBox>("Consent");
            var simulate=View<CheckBox>("Simulate");
            var steps=View<DataGrid>("Rows");
            var start=Btn("Start");
            bool Reset()=>consent.IsChecked!=true&&simulate.IsChecked!=true&&!simulate.IsEnabled&&!start.IsEnabled;
            bool Idle()=>!Btn("Cancel").IsEnabled&&Btn("Close").IsEnabled&&Btn("Pick").IsEnabled&&editor.IsEnabled&&
                steps.Items.Count==0&&!Btn("Open").IsEnabled&&!Btn("Export").IsEnabled;
            if(visits==1){
                Test(window.Owner==owner&&start.IsVisible&&start.ActualWidth>0&&steps.IsReadOnly&&steps.ActualHeight>0&&
                    Idle()&&Reset(),"最小窗口保留只读步骤和操作入口，无结果时不能打开目录或导出");
                Test(editor.Text==""&&!consent.IsEnabled&&Text("Status").Contains("ffprobe"),
                    "未配置工具不自动探测或授予演练权限，提示需要工具对");
                editor.Text=Path.Combine(home,"missing","ffmpeg.exe");
                Test(!consent.IsEnabled&&Reset(),"不存在的工具不能解锁确认");
                editor.Text=ffmpeg;
                Test(consent.IsEnabled&&Reset()&&Text("Summary").Contains("不模拟投稿"),
                    "临时指定工具只开放确认，不默认授权投稿");
                simulate.IsChecked=true;
                start.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Test(Reset()&&Idle(),"未确认时额外授权立即撤销，发出开始事件也不启动");
                consent.IsChecked=true;
                Test(start.IsEnabled&&simulate.IsEnabled&&simulate.IsChecked!=true&&Text("Summary").Contains("不模拟投稿"),
                    "确认演练后默认只出片");
                simulate.IsChecked=true;
                Test(Text("Summary").Contains("仅星港模拟投稿"),"额外授权只允许星港，不扩大到云帆");
                consent.IsChecked=false;
                Test(Reset()&&Idle()&&Text("Summary").Contains("不模拟投稿"),"撤回演练同意同步清除模拟投稿许可");
                consent.IsChecked=true;simulate.IsChecked=true;
                editor.Clear();editor.Text=ffmpeg;
                Test(Reset()&&consent.IsEnabled,"工具路径改回原值也必须重新确认");
                consent.IsChecked=true;simulate.IsChecked=true;
                window.WorkerPath=Path.Combine(home,"missing","Xuji.Worker.exe");
                Test(Reset()&&!consent.IsEnabled&&Text("Status").Contains("后台"),"后台路径失效即撤权并提示缺项");
                window.WorkerPath=worker;
                Test(Reset()&&consent.IsEnabled&&Idle(),"后台恢复后不会重放旧授权");
                consent.IsChecked=true;simulate.IsChecked=true;
            }else{
                Test(editor.Text==ffmpeg&&Reset()&&Idle()&&consent.IsEnabled,
                    "重开只预填当前库指定工具，不继承上次窗口的授权");
                editor.Clear();
                Test(!consent.IsEnabled&&Reset()&&Idle(),"本窗口清空路径即禁用开始，不改工作区配置");
            }
            Btn("Close").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(window.IsVisible)throw new InvalidOperationException("未能关闭演练窗口");
        }
        var type=typeof(WeekLabWindow);
        var hidden=new Style(type);
        hidden.Setters.Add(new Setter(UIElement.OpacityProperty,0d));
        hidden.Setters.Add(new Setter(Window.ShowActivatedProperty,false));
        hidden.Setters.Add(new Setter(Window.ShowInTaskbarProperty,false));
        app.Resources[type]=hidden;
        EventManager.RegisterClassHandler(type,FrameworkElement.LoadedEvent,new RoutedEventHandler((sender,_)=>{
            var window=(WeekLabWindow)sender;
            window.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(()=>{
                try{Inspect(window);}
                catch(Exception e){failed=e;if(window.IsVisible)window.Close();}
            }));
        }));
        try{
            owner.Show();
            var clock=System.Diagnostics.Stopwatch.StartNew();
            do{
                owner.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(()=>{}));
                owner.UpdateLayout();
                if(entry.IsEnabled&&grid.IsEnabled)break;
                Thread.Sleep(10);
            }while(clock.ElapsedMilliseconds<20000);
            Test(entry.IsVisible&&entry.IsEnabled&&entry.ActualWidth>0&&grid.IsEnabled&&grid.SelectedItems.Count==0,
                "停机周表不必选择真实番剧即可进入独立实训");
            for(int i=0;i<2;i++){
                if(i==1)db.ConfigureEncoder(ffmpeg);
                var before=db.Events();
                entry.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if(failed!=null)throw failed;
                Test(visits==i+1&&owner.IsVisible&&entry.IsEnabled&&db.Events().SequenceEqual(before)&&
                    db.ConfiguredEncoder()==(i==0?null:ffmpeg),
                    i==0?"关闭已勾选窗口不启动演练或保存临时工具":"重开后更改工具不覆盖预填来源，不添加事件");
            }
            Test(db.Control()==original&&original.Intent=="stopped"&&db.Shows().SequenceEqual(shows)&&
                !db.Inbox().Any()&&!db.Jobs().Any()&&!db.RenderJobs().Any()&&!db.Submissions().Any(),
                "两次真实入口均保留原库、停机代次、名单和空队列");
        }finally{owner.Close();app.Shutdown();}
    }
}
#endif
