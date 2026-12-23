#if !PRE_SUB45
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Xuji.Core;
using Xuji.Desktop;

partial class Program {
    static void SubEditorUi(string fixture,string ffmpeg){
        const string show="WeekA40";
        void Test(bool ok,string label)=>Check(ok,"分集编辑 WPF · "+label);
        var home=Directory.CreateTempSubdirectory("xuji-sub-editor-").FullName;
        using var s=new RouteSandbox(home,fixture,ffmpeg);
        RuntimePaths.TestDirectory=Path.GetDirectoryName(s.Database)!;
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
        EpisodeRule Saved()=>s.Db.Subscription(show,1);
        var original=s.Db.SourceRoutes(show,1);
        void Inspect(bool reopen){
            var w=new EpisodeSubscriptionWindow(show,1){Opacity=0,ShowInTaskbar=false,ShowActivated=false};
            T Get<T>(string key) where T:FrameworkElement=>(T)w.FindName("Sub45"+key);
            Button Btn(string key)=>Get<Button>(key);
            string Text(string key)=>Get<TextBlock>(key).Text;
            var mode=Get<ComboBox>("Mode");
            var field=Get<TextBox>("Expression");
            var consent=Get<CheckBox>("Consent");
            var changes=Get<CheckBox>("Changes");
            var grid=Get<DataGrid>("Rows");
            SubscriptionRow[] Rows()=>grid.Items.Cast<SubscriptionRow>().ToArray();
            int[] Included()=>Rows().Where(x=>x.Included).Select(x=>x.Episode).ToArray();
            bool Locked()=>!Btn("Apply").IsEnabled&&!consent.IsEnabled&&consent.IsChecked==false;
            void Ready(){
                var clock=System.Diagnostics.Stopwatch.StartNew();
                do{
                    w.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(()=>{}));
                    w.UpdateLayout();
                    if(Btn("Close").IsEnabled&&!string.IsNullOrEmpty(Text("Status")))return;
                    Thread.Sleep(10);
                }while(clock.ElapsedMilliseconds<20000);
                throw new TimeoutException(Text("Status"));
            }
            void Click(string key){
                var button=Btn(key);
                if(!button.IsEnabled||!button.IsVisible||button.ActualWidth<=0)
                    throw new InvalidOperationException(button.Name+" 未就绪："+Text("Status"));
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Ready();
            }
            void Preview(){
                Click("Preview");
                if(!Text("Summary").StartsWith("预览"))throw new InvalidOperationException(Text("Status"));
            }
            void Save(){
                consent.IsChecked=true;
                Click("Apply");
                if(!Text("Status").Contains("已保存"))throw new InvalidOperationException(Text("Status"));
            }
            void Select(params int[] episodes){
                grid.UnselectAll();
                foreach(int n in episodes)grid.SelectedItems.Add(Rows().Single(r=>r.Episode==n));
            }
            try{
                w.Width=w.MinWidth;w.Height=w.MinHeight;
                w.Show();Ready();
                if(!reopen){
                    Test(grid.ActualHeight>40&&grid.IsReadOnly&&grid.FrozenColumnCount==1&&
                        Included().SequenceEqual([1,2,3,4,5])&&Equals(mode.SelectedItem,"全季")&&!field.IsEnabled&&
                        Locked()&&!Btn("Only").IsEnabled&&!Btn("Skip").IsEnabled,"最小窗口全季五集，未选集不开放批选操作");
                    Preview();
                    Test(Locked()&&Text("Status").Contains("无需保存"),"原规则不重复授权");
                    Select(4,2,1);Click("Only");
                    Test(Equals(mode.SelectedItem,"只追")&&field.IsEnabled&&field.Text=="1-2,4"&&
                        Saved().Mode=="全季"&&Locked(),"多选按集号排序、合并连续区间，只替换草稿");
                    Preview();
                    Test(Included().SequenceEqual([1,2,4])&&consent.IsEnabled&&!Btn("Apply").IsEnabled&&
                        Saved().Mode=="全季","只追预览显示将排除的分集，未确认不写库");
                    changes.IsChecked=true;
                    Test(Rows().Select(r=>r.Episode).SequenceEqual([3,5])&&
                        Rows().All(r=>r.Changed&&r.Before&&!r.Included)&&Text("Summary").Contains("已知 5 集"),
                        "仅看变化保留第三、五集及全季统计");
                    consent.IsChecked=true;field.Text="5-2";
                    Test(Locked()&&!changes.IsEnabled&&changes.IsChecked==false&&Rows().Length==5&&
                        Rows().All(r=>!r.Changed&&r.Included),"修改范围撤销同意与变化筛选，恢复已保存清单");
                    Click("Preview");
                    Test(Locked()&&Text("Status").Contains("未完成")&&Saved().Mode=="全季",
                        "拒绝反向范围，不复用上次预览");
                    field.Text="8+，4、2,1";Preview();
                    Test(Text("Summary").Contains("只追 1-2,4,8+")&&Rows().Length==5,
                        "手填中式分隔符归一化，未来集规则不虚构分集");
                    consent.IsChecked=true;mode.SelectedItem="跳过";
                    Test(Locked()&&!changes.IsEnabled,"切换订阅模式撤销原授权");
                    mode.SelectedItem="只追";Preview();Save();
                    Test(Locked()&&field.Text=="1-2,4,8+"&&Included().SequenceEqual([1,2,4])&&
                        !Saved().Includes(7)&&Saved().Includes(8),"保存后自动重读规范范围，后续集生效且可继续编辑");
                    return;
                }
                Test(Equals(mode.SelectedItem,"只追")&&field.Text=="1-2,4,8+"&&Locked()&&
                    Text("Heading").Contains("只追 1-2,4,8+"),"重开读取本季订阅，不带入前次确认");
                field.Text="1-2,4,9+";Preview();
                Test(consent.IsEnabled&&Rows().All(x=>!x.Changed)&&Text("Status").Contains("未来集"),
                    "仅改变未来范围也能确认，明确当前清单无差异");
                Save();
                Test(!Saved().Includes(8)&&Saved().Includes(9),"未来起点变更已持久化");
                Select(3,2);Click("Skip");Preview();
                Test(Equals(mode.SelectedItem,"跳过")&&field.Text=="2-3"&&Included().SequenceEqual([1,4,5])&&
                    Rows().Single(r=>r.Episode==5) is {Before:false,Changed:true,Included:true},
                    "跳过所选同时预告原先未订阅的第五集将纳入");
                consent.IsChecked=true;Click("Refresh");
                Test(Locked()&&field.Text=="1-2,4,9+"&&grid.SelectedItems.Count==0&&
                    Equals(mode.SelectedItem,"只追"),"刷新丢弃草稿、选择和授权");
                mode.SelectedItem="全季";Preview();consent.IsChecked=true;
                var other=s.Db.PreviewSubscription(s.Db.ReadSubscription(show,1),"跳过","3");
                s.Db.ApplySubscription(other);
                Click("Apply");
                Test(Locked()&&Text("Status").Contains("未完成")&&Saved().Label=="跳过 3",
                    "另一连接保存后拒绝覆盖本季新规则");
                s.Start();Click("Refresh");Select(3);
                Test(!mode.IsEnabled&&!field.IsEnabled&&!Btn("Only").IsEnabled&&!Btn("Skip").IsEnabled&&
                    !Btn("Preview").IsEnabled&&Locked()&&Text("Heading").Contains("只读")&&
                    Rows().Single(r=>r.Episode==3) is {Included:false,CanReceive:false},
                    "运行中显示刚保存的排除集，选中也不允许编辑或收件");
                s.Db.Stop();Click("Refresh");
                mode.SelectedItem="全季";Preview();
                Test(!field.IsEnabled&&field.Text==""&&Rows().Single(x=>x.Changed).Episode==3,
                    "恢复全季清空范围，重新预览仅补回一集");
                Save();
                Test(Saved().Mode=="全季"&&Rows().All(x=>x.Included)&&Locked(),"全季恢复后立即刷新五集并清除授权");
            }finally{w.Close();}
        }
        try{
            Inspect(false);Inspect(true);
            Test(s.Db.SourceRoutes(show,1).SequenceEqual(original)&&s.Db.Subscription("WeekB40",1).Mode=="全季"&&
                s.Db.Control().Intent=="stopped"&&s.Db.Intakes().Count==0&&s.Db.Inbox().Count==0&&
                s.Db.RenderJobs().Count==0&&s.Db.Submissions().Count==0,
                "订阅编辑不改优选来源、其他番或创建业务任务");
        }finally{app.Shutdown();}
    }
}
#endif
