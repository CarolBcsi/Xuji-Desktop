#if !PRE_RECEIVE42
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Xuji.Core;
using Xuji.Desktop;

partial class Program {
    static void EnrollUi(string fixture,string ffmpeg){
        void Test(bool ok,string label)=>Check(ok,"周登记 WPF · "+label);
        const string a="WeekA40",b="WeekB40";
        var temp=Directory.CreateTempSubdirectory("xuji-enroll-ui-").FullName;
        using var s=new ReceiveSandbox(temp,fixture,ffmpeg);
        RuntimePaths.TestDirectory=Path.GetDirectoryName(s.Database)!;
        var board=s.Board();
        var lines=board.Filter("可投递","");
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
        var window=new WeekEnrollWindow(board,lines){Opacity=0,ShowInTaskbar=false,ShowActivated=false};
        T View<T>(string suffix) where T:FrameworkElement=>(T)window.FindName("WeekEnroll"+suffix);
        var folder=View<TextBox>("Folder");
        var tail=View<TextBox>("Tail");
        var preview=View<Button>("Preview");
        var apply=View<Button>("Apply");
        var close=View<Button>("Close");
        var grid=View<DataGrid>("Rows");
        var consent=View<CheckBox>("Consent");
        var binds=View<WrapPanel>("Binds").Children;
        CheckBox Grant(string id)=>binds.Cast<CheckBox>().Single(c=>c.Tag as string==id);
        string Status()=>View<TextBlock>("Status").Text;
        string Scope()=>View<TextBlock>("Scope").Text;
        bool Reset()=>!apply.IsEnabled&&!consent.IsEnabled&&consent.IsChecked!=true&&binds.Count==0&&
            grid.Columns[2].Visibility==Visibility.Collapsed;
        bool Empty()=>!s.Db.Inbox().Any()&&!s.Db.WeekIntakeHistory().Any();
        void Press(Button button){
            if(!button.IsEnabled||!button.IsVisible||button.ActualWidth<=0)
                throw new InvalidOperationException(button.Name+" 不可用："+Status());
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var elapsed=System.Diagnostics.Stopwatch.StartNew();
            do{
                window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(()=>{}));
                window.UpdateLayout();
                if(close.IsEnabled)return;
                Thread.Sleep(10);
            }while(elapsed.ElapsedMilliseconds<20000);
            throw new TimeoutException("周登记窗口未就绪："+Status());
        }
        try{
            window.Width=window.MinWidth;window.Height=window.MinHeight;
            window.Show();window.UpdateLayout();
            Test(Reset()&&!preview.IsEnabled&&grid.Items.Count==2&&grid.IsReadOnly&&grid.ActualHeight>0,
                "最小窗口展示整批两集，未预检前不展示到件状态、不放行授权");
            folder.Text=RuntimePaths.Data;tail.Text=s.Tail;
            Test(!preview.IsEnabled&&Status().Contains("重叠")&&Empty(),"收件目录与受管输出重叠时阻止预检");
            folder.Text=s.Folder;
            Press(preview);
            Test(Status().Contains("预检完成")&&View<TextBlock>("Summary").Text.Contains("未到 2 集")&&
                grid.Columns[2].Visibility==Visibility.Visible&&consent.IsEnabled&&consent.IsChecked!=true&&
                binds.Count==2&&!Grant(a).IsEnabled&&!Grant(b).IsEnabled&&!apply.IsEnabled&&Empty(),
                "预检两集未到，未写入、未默认授权");
            grid.SelectedIndex=1;
            consent.IsChecked=true;
            Test(apply.IsEnabled&&Grant(a).IsEnabled&&!Grant(b).IsEnabled&&Scope().Contains("全部只出片"),
                "高亮单行不缩减整批，收件授权不等于逐番模拟投稿授权");
            Grant(b).IsChecked=true;
            Grant(a).IsChecked=true;
            Test(Grant(b).IsChecked!=true&&Scope().Contains("模拟投稿 1 部 1 集"),"无权限番剧不可勾选，范围只计 A");
            consent.IsChecked=false;
            Test(!apply.IsEnabled&&Grant(a).IsChecked!=true&&!Grant(a).IsEnabled&&Scope().Contains("全部只出片"),
                "撤回收件同意同步清空逐番授权");
            consent.IsChecked=true;Grant(a).IsChecked=true;
            folder.Clear();folder.Text=s.Folder;
            Test(Reset()&&preview.IsEnabled&&Empty(),"变更路径即撤销全部确认，改回原值仍需预检");
            Press(preview);
            consent.IsChecked=true;Grant(a).IsChecked=true;
            File.AppendAllText(s.Tail,"-changed");
            Press(apply);
            Test(Status().Contains("尾段内容已变化")&&Reset()&&Empty(),"尾段路径未改但内容变化，整批拒绝且不残留等待");
            Press(preview);
            consent.IsChecked=true;
            File.WriteAllText(Path.Combine(s.Folder,lines.Single(x=>x.Show==a).FileName),"arrival-placeholder");
            Press(apply);
            Test(Status().Contains("到件状态")&&Reset()&&Empty(),"确认前新增到件，不沿用旧清单登记");
            Press(preview);
            Test(grid.Items.Cast<WeekArrival>().Single(x=>x.Present).Row.Show==a&&
                View<TextBlock>("Summary").Text.Contains("已见 1 集 · 未到 1 集")&&
                consent.IsChecked!=true&&Grant(a).IsChecked!=true&&!apply.IsEnabled,
                "重新预检展示 A 已见、B 待投递，需重新确认");
            consent.IsChecked=true;Grant(a).IsChecked=true;
            Press(apply);
            Test(Status().Contains("已登记 2 集")&&Scope().Contains(a)&&!Scope().Contains(b)&&
                !folder.IsEnabled&&!tail.IsEnabled&&!preview.IsEnabled&&!apply.IsEnabled&&!consent.IsEnabled,
                "登记后明确模拟投稿范围，锁住路径与重复提交入口");
            apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            preview.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            using var reopened=new Store(RuntimePaths.Database);
            var batch=reopened.WeekIntakeHistory().Single();
            Test(close.IsEnabled&&batch is {Shows:2,Pending:2,Bound:1,Handed:0}&&
                batch.Items.Single(x=>x.Bind).Show==a&&batch.Items.Single(x=>!x.Bind).Show==b&&
                reopened.Inbox().Count()==2&&!reopened.Intakes().Any()&&!reopened.Submissions().Any(),
                "重复点击不重放，重开库仅一批两项等待，只有 A 授权，未提前交接或投稿");
        }finally{window.Close();app.Shutdown();s.Db.Stop();}
    }
}
#endif
