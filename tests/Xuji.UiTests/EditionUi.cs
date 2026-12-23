#if !PRE_EDITION47
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Xuji.Core;
using Xuji.Desktop;

partial class Program {
    static void EditionUi(string fixture,string ffmpeg){
        void Test(bool ok,string label)=>Check(ok,"版本偏好 WPF · "+label);
        var root=Directory.CreateTempSubdirectory("xuji-ed-ui-").FullName;
        using var s=new EditionSandbox(root,fixture,ffmpeg);
        s.SetLine("AniCh","PV");
        RuntimePaths.TestDirectory=Path.GetDirectoryName(s.Database)!;
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
        EditionReview Saved()=>s.Db.ReadEdition(s.Show,s.Season);
        SourceRoute[] Chosen()=>s.Db.SourceRoutes(s.Show,s.Season);
        var other=s.Db.SourceRoutes("WeekB40",1);
        void Inspect(bool reopen){
            var w=new EditionWindow(s.Show,s.Season){Opacity=0,ShowActivated=false,ShowInTaskbar=false};
            T Get<T>(string key) where T:FrameworkElement=>(T)w.FindName("Edition47"+key);
            Button Btn(string key)=>Get<Button>(key);
            string Text(string key)=>Get<TextBlock>(key).Text;
            var mode=Get<ComboBox>("Mode");
            var filter=Get<ComboBox>("Filter");
            var extras=Get<CheckBox>("Extras");
            var consent=Get<CheckBox>("Consent");
            var grid=Get<DataGrid>("Rows");
            EditionRow[] Rows()=>grid.Items.Cast<EditionRow>().ToArray();
            bool Locked()=>consent.IsChecked==false&&!consent.IsEnabled&&!Btn("Apply").IsEnabled;
            void Ready(){
                var clock=System.Diagnostics.Stopwatch.StartNew();
                do{
                    w.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(()=>{}));
                    w.UpdateLayout();
                    if(Btn("Close").IsEnabled&&Text("Status").Length!=0)return;
                    Thread.Sleep(10);
                }while(clock.ElapsedMilliseconds<30000);
                throw new TimeoutException(Text("Status"));
            }
            void Click(string key){
                var button=Btn(key);
                if(!button.IsEnabled||!button.IsVisible||button.ActualWidth<=0)
                    throw new InvalidOperationException(button.Name+" 不可用："+Text("Status"));
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Ready();
            }
            void Filter(string name){
                filter.SelectedItem=name;w.UpdateLayout();
                if(!Equals(filter.SelectedItem,name))throw new InvalidOperationException("没有筛选项："+name);
            }
            try{
                w.Width=w.MinWidth;w.Height=w.MinHeight;
                w.Show();Ready();
                if(!reopen){
                    Test(Text("Heading").Contains("星港")&&Equals(mode.SelectedItem,"不限")&&extras.IsChecked==false&&
                        grid.ActualHeight>40&&grid.IsReadOnly&&grid.FrozenColumnCount==2&&grid.SelectedIndex==0&&
                        Rows().SequenceEqual(Saved().Rows)&&Rows().Single(r=>r.Episode==3&&r.Winner).Source==s.First&&Locked(),
                        "最小窗口显示星港的原始顺序和繁中首选，未确认时不可保存");
                    Click("Preview");
                    Test(Locked()&&Text("Status").Contains("无需保存"),"原设置不重复确认或保存");
                    mode.SelectedItem="简中优先";Click("Preview");
                    Test(consent.IsEnabled&&!Btn("Apply").IsEnabled&&Rows().Single(x=>x.Episode==3&&x.Winner).Source==s.Second&&
                        Rows().Single(x=>x.Episode==1) is {Language:"繁中",Winner:true}&&Saved().Mode=="不限",
                        "简中优先只预览第三集切换，第一集没有简中时仍可回落");
                    Filter("仅看变化");
                    Test(Rows().Length==4&&Rows().All(x=>x.Changed&&x.Episode is 2 or 3)&&Text("Summary").Contains("显示 4/7"),
                        "仅看变化只列两集的四条变化，整季分母不缩小");
                    consent.IsChecked=true;extras.IsChecked=true;
                    Test(Locked()&&Rows().Length==0&&grid.SelectedItem==null&&Text("Details")==""&&Text("Status").Contains("尚未预览"),
                        "编辑片型撤销原确认，清空已失效的变化和明细");
                    Click("Preview");
                    Test(Equals(filter.SelectedItem,"全部")&&Rows().Single(r=>r.Episode==5) is {Extra:true,Eligible:false,Winner:false}&&
                        Text("Summary").Contains("未选中来源 1 集"),"排除非正片后只有预告线路的第五集明确失去来源");
                    Filter("标签待核");
                    Test(Rows().Single() is {Episode:5,Language:"未知"}&&Text("Details").Contains("PV")&&
                        Text("Details").Contains("被排除"),"未知字幕标签筛选联动预告片的排除依据");
                    consent.IsChecked=true;mode.SelectedItem="仅简中";
                    Test(Locked()&&Saved().Mode=="不限","切换严格模式也须重新预览和确认");
                    Click("Preview");Filter("被排除");
                    Test(Rows().Length==5&&Rows().All(r=>!r.Eligible)&&Text("Summary").Contains("未选中来源 3 集"),
                        "严格预览列出五条排除线路及三集失去来源的风险");
                    consent.IsChecked=true;Click("Refresh");
                    Test(Locked()&&Equals(mode.SelectedItem,"不限")&&extras.IsChecked==false&&
                        Equals(filter.SelectedItem,"全部")&&Rows().SequenceEqual(Saved().Rows),
                        "刷新放弃筛选、未保存的严格草稿和确认");
                    mode.SelectedItem="仅简中";extras.IsChecked=true;Click("Preview");consent.IsChecked=true;
                    // A second connection changes the mapped line after the user consents.
                    s.SetLine(s.Second,"简繁");
                    Click("Apply");
                    Test(Locked()&&Text("Status").Contains("未完成")&&Saved() is {Mode:"不限",Exclude:false},
                        "确认后另一连接替换线路，拒绝用旧预览保存");
                    Click("Refresh");mode.SelectedItem="仅简中";extras.IsChecked=true;Click("Preview");
                    Filter("选中来源");
                    Test(Rows().Select(r=>r.Episode).SequenceEqual([2,3])&&
                        Rows().All(r=>r.Language=="简繁"&&r.Winner&&r.Source==s.Second),
                        "刷新后严格模式接受明确双标的第二、三集");
                    Filter("被排除");consent.IsChecked=true;Click("Apply");
                    Test(Locked()&&Text("Status").StartsWith("已保存")&&Equals(filter.SelectedItem,"全部")&&
                        Saved() is {Mode:"仅简中",Exclude:true}&&Rows().SequenceEqual(Saved().Rows)&&
                        Chosen().Select(r=>r.Episode).SequenceEqual([2,3]),
                        "只看排除项时确认仍保存整季，重读后实际选源与预览吻合");
                    return;
                }
                Test(Equals(mode.SelectedItem,"仅简中")&&extras.IsChecked==true&&Locked()&&
                    Text("Heading").Contains("仅简中")&&Rows().SequenceEqual(Saved().Rows),
                    "重开保留字幕和片型偏好，不带入先前确认");
                Click("Reset");
                Test(Equals(mode.SelectedItem,"不限")&&extras.IsChecked==false&&Locked()&&Saved().Mode=="仅简中",
                    "恢复不限按钮仅生成草稿，未直接改变当前选源");
                Click("Preview");consent.IsChecked=true;
                s.Start();Click("Refresh");Filter("选中来源");
                Test(Locked()&&!mode.IsEnabled&&!extras.IsEnabled&&!Btn("Reset").IsEnabled&&!Btn("Preview").IsEnabled&&
                    Text("Heading").Contains("只读")&&filter.IsEnabled&&Rows().Length==2&&Saved().Mode=="仅简中",
                    "运行中仍可查看入选线路，不能应用旧确认、修改或重置");
                s.Db.Stop();Click("Refresh");Click("Reset");Click("Preview");
                Test(consent.IsEnabled&&Rows().Count(x=>x.Winner)==5&&Rows().All(x=>x.Eligible)&&
                    Rows().Single(x=>x.Episode==3&&x.Winner).Source==s.First,
                    "停机后重新预览恢复不限，五集重新选源，第三集恢复原先顺序");
                consent.IsChecked=true;Click("Apply");
                Test(Locked()&&Saved() is {Mode:"不限",Exclude:false}&&Chosen().Length==5&&
                    Chosen().Single(x=>x.Episode==3).Source==s.First&&Rows().All(x=>!x.Changed),
                    "重新确认后恢复默认并清除变化标志");
            }finally{w.Close();}
        }
        try{
            Inspect(false);Inspect(true);
            Test(other.SequenceEqual(s.Db.SourceRoutes("WeekB40",1))&&s.Db.Control().Intent=="stopped"&&
                s.Db.Inbox().Count==0&&s.Db.Intakes().Count==0&&s.Db.RenderJobs().Count==0&&s.Db.Submissions().Count==0,
                "两次保存均不改变云帆选源，不产生收件、渲染或投稿任务");
        }finally{app.Shutdown();}
    }
}
#endif
