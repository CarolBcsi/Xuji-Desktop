#if !PRE_ROUTE44
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Xuji.Core;
using Xuji.Desktop;

partial class Program {
    static void RouteOrderUi(string fixture,string ffmpeg){
        void Test(bool ok,string label)=>Check(ok,"本季顺序 WPF · "+label);
        var home=Directory.CreateTempSubdirectory("xuji-order-ui-").FullName;
        using var s=new RouteSandbox(home,fixture,ffmpeg);
        RuntimePaths.TestDirectory=Path.GetDirectoryName(s.Database)!;
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
        var global=s.Db.SourceProviders().Select(x=>x.Id).ToArray();
        var other=s.Db.SourceRoutes("WeekB40",1);
        var order=s.First("FSDM");
        var initial=s.Report();
        var original=initial.Rows.Select(x=>x.Source).ToArray();
        void RO44Inspect(int stage){
            var w=new RouteOrderWindow(s.Report()){Opacity=0,ShowInTaskbar=false,ShowActivated=false};
            T Get<T>(string key) where T:FrameworkElement=>(T)w.FindName("RouteOrder"+key);
            Button Btn(string key)=>Get<Button>(key);
            string Text(string key)=>Get<TextBlock>(key).Text;
            var pin=Get<ComboBox>("Pin");
            var consent=Get<CheckBox>("Consent");
            var list=Get<DataGrid>("Sources");
            var rows=Get<DataGrid>("Rows");
            string[] Sources()=>list.Items.Cast<RouteSource>().Select(x=>x.Id).ToArray();
            RouteEpisode[] Episodes()=>rows.Items.Cast<RouteEpisode>().OrderBy(x=>x.Episode).ToArray();
            bool Locked()=>!Btn("Apply").IsEnabled&&!consent.IsEnabled&&consent.IsChecked==false;
            void Ready(){
                var clock=System.Diagnostics.Stopwatch.StartNew();
                do{
                    w.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(()=>{}));
                    w.UpdateLayout();
                    if(Btn("Close").IsEnabled)return;
                    Thread.Sleep(10);
                }while(clock.ElapsedMilliseconds<20000);
                throw new TimeoutException(Text("Status"));
            }
            void Click(string key){
                var button=Btn(key);
                if(!button.IsEnabled||!button.IsVisible||button.ActualWidth<=0)
                    throw new InvalidOperationException(button.Name+" 未就绪："+Text("Status"));
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            void Preview(){
                Click("Preview");Ready();
                if(!Text("Summary").StartsWith("预览"))throw new InvalidOperationException(Text("Status"));
            }
            void Save(){
                consent.IsChecked=true;
                Click("Apply");Ready();
                if(!Text("Status").Contains("已保存"))throw new InvalidOperationException(Text("Status"));
            }
            try{
                w.Width=w.MinWidth;w.Height=w.MinHeight;
                w.Show();Ready();
                if(stage==1){
                    Test(list.IsReadOnly&&rows.IsReadOnly&&list.ActualHeight>0&&rows.ActualHeight>0&&
                        Sources().SequenceEqual(global)&&!Btn("Up").IsEnabled&&Locked()&&
                        original.SequenceEqual([s.FlowId,s.FlowId,"FSDM",s.FlowId,"AniCh"]),
                        "最小窗口显示全局顺序和五集原线路，首位禁上移，未预览禁保存");
                    Preview();
                    Test(Locked()&&Text("Status").Contains("未变化"),"原设置未改动不可重复保存");
                    list.SelectedIndex=Array.IndexOf(global,"FSDM");
                    for(int n=list.SelectedIndex;n>0;n--)Click("Up");
                    Test(Sources().SequenceEqual(order)&&!Btn("Up").IsEnabled&&Locked()&&
                        s.Report().Policy=="全局顺序","原站逐项移至首位，仅改变本季草稿");
                    Preview();
                    Test(Episodes().Single(x=>x.Changed) is {Episode:2,Source:"FSDM",Before:"xfdmnext"}&&
                        consent.IsEnabled&&!Btn("Apply").IsEnabled&&s.Report().Rows.Single(x=>x.Episode==2).Source==s.FlowId,
                        "第二集双路命中才换源，未确认时不落库");
                    consent.IsChecked=true;
                    Click("Down");
                    Test(Locked()&&Episodes().Select(x=>x.Source).SequenceEqual(original),
                        "下移撤销旧同意并还原基线供核对");
                    Click("Up");Preview();consent.IsChecked=true;
                    pin.SelectedValue="FSDM";
                    Test(Locked(),"切换固定来源也必须重做预览");
                    Preview();
                    Test(Episodes().Select(x=>x.Source).SequenceEqual(["","FSDM","FSDM","",""])&&
                        Text("Summary").Contains("丢失来源或附件 3 集"),"单源缺失保留三条空行并提示风险，不自动回落");
                    pin.SelectedValue="";Preview();Save();
                    Test(Locked()&&!Btn("Preview").IsEnabled&&!pin.IsEnabled&&!Btn("Global").IsEnabled&&
                        s.Report() is {Policy:"本季顺序",Pin:""}&&s.Db.SourceRoutes("WeekA40",1).Single(x=>x.Episode==2).Source=="FSDM",
                        "自动顺序保存后立即生效，本窗口不可二次提交");
                }else if(stage==2){
                    Test(Sources().SequenceEqual(order)&&Equals(pin.SelectedValue,"")&&Locked(),
                        "重开保留本季顺序，不保留前次授权");
                    pin.SelectedValue="FSDM";Preview();Save();
                    Test(s.Report().Pin=="FSDM"&&s.Db.SourceRoutes("WeekA40",1).Select(x=>x.Episode).SequenceEqual([2,3]),
                        "另存固定原站后只采用其两集");
                }else if(stage==3){
                    Test(Equals(pin.SelectedValue,"FSDM")&&Sources().SequenceEqual(order),"重开固定选项和自定义顺位共存");
                    Click("Global");
                    Test(Locked()&&Equals(pin.SelectedValue,"")&&s.Report().Pin=="FSDM","恢复全局只清草稿固定，不直接改库");
                    Preview();
                    Test(Sources().SequenceEqual(global)&&Episodes().Select(x=>x.Source).SequenceEqual(original),
                        "恢复预览补回全部来源并恢复第二集优选");
                    Save();
                    Test(s.Report() is {Policy:"全局顺序",Pin:""}&&s.Report().Rows.Select(x=>x.Source).SequenceEqual(original),
                        "确认后全局顺序及自动回落重新生效");
                }else{
                    pin.SelectedValue="FSDM";Preview();consent.IsChecked=true;
                    s.Db.PinSource("WeekA40",1,"AniCh");
                    Click("Apply");Ready();
                    Test(Locked()&&Text("Status").Contains("未完成")&&s.Report().Pin=="AniCh",
                        "另一连接改写本季后，旧确认保存失败且不覆盖新设置");
                    s.Db.PinSource("WeekA40",1,"");
                }
            }finally{w.Close();}
        }
        try{
            for(int stage=1;stage<=4;stage++)RO44Inspect(stage);
            Test(s.Db.SourceProviders().Select(x=>x.Id).SequenceEqual(global)&&s.Db.SourceRoutes("WeekB40",1).SequenceEqual(other)&&
                s.Db.Control().Intent=="stopped"&&s.Db.Intakes().Count==0&&s.Db.Jobs().Count==0&&s.Db.RenderJobs().Count==0&&
                s.Db.Submissions().Count==0,"本季变更未影响全局或另一番，停机期间未创建收件、渲染和投稿任务");
        }finally{app.Shutdown();}
    }
}
#endif
