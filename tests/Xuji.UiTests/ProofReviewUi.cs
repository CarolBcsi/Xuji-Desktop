#if !PRE_PROOF46
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Xuji.Core;
using Xuji.Desktop;

partial class Program {
    static void ProofReviewUi(string fixture,string worker,string ffmpeg){
        void Test(bool ok,string label)=>Check(ok,"交付核验 WPF · "+label);
        var root=Directory.CreateTempSubdirectory("xuji-proof-ui-").FullName;
        using var s=ProofSandbox.Create(root,fixture,worker,ffmpeg).GetAwaiter().GetResult();
        RuntimePaths.TestDirectory=Path.GetDirectoryName(s.Database)!;
        var before=s.Db.Control();
        var journal=s.Db.Events();
        var deliveries=s.Db.Deliveries();
        var transfers=s.Db.Transfers();
        var input=MediaEngine.Hash(s.Input);
        var output=MediaEngine.Hash(s.Output);
        var receipt=s.Submission;
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
        var w=new DeliveryProofWindow("WeekA40",1,[2,3,4]){Opacity=0,ShowActivated=false,ShowInTaskbar=false};
        T Get<T>(string name) where T:FrameworkElement=>(T)w.FindName("Proof46"+name);
        Button Btn(string key)=>Get<Button>(key);
        string Text(string key)=>Get<TextBlock>(key).Text;
        var group=Get<ComboBox>("Group");
        var rows=Get<DataGrid>("Rows");
        var steps=Get<DataGrid>("Steps");
        var progress=Get<ProgressBar>("Progress");
        var consent=Get<CheckBox>("Consent");
        ProofRow[] Items()=>rows.Items.Cast<ProofRow>().ToArray();
        bool Matches(ProofRow row)=>row.Confirmed&&row.State=="模拟回查一致"&&
            row.Aid==receipt.Aid&&row.Bvid==receipt.Bvid&&row.Day==receipt.AcceptedDay&&
            row.Digest==output&&row.Digest==receipt.Version&&row.Bytes==new FileInfo(s.Output).Length;
        bool Unchecked()=>consent.IsChecked==false&&!Btn("Verify").IsEnabled;
        bool NoReceipt()=>Items().All(r=>!r.Confirmed&&r.Aid==0&&r.Bvid==""&&r.Day==""&&
            r.Lines.All(l=>!l.Detail.Contains(receipt.Bvid)));
        void Ready(){
            var watch=System.Diagnostics.Stopwatch.StartNew();
            do{
                w.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(()=>{}));
                w.UpdateLayout();
                if(Btn("Close").IsEnabled&&Text("Status").Length>0)return;
                Thread.Sleep(10);
            }while(watch.ElapsedMilliseconds<30000);
            throw new TimeoutException(Text("Status"));
        }
        void Click(string key){
            var button=Btn(key);
            if(!button.IsVisible||button.ActualWidth<=0||!button.IsEnabled)
                throw new InvalidOperationException(button.Name+" 未就绪："+Text("Status"));
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Ready();
        }
        void Filter(string state){
            group.SelectedItem=state;
            w.UpdateLayout();
            if(!Equals(group.SelectedItem,state))throw new InvalidOperationException("缺少筛选项："+state);
        }
        try{
            w.Width=w.MinWidth;w.Height=w.MinHeight;
            w.Show();Ready();
            Test(Text("Status").Contains("只读摘要")&&Text("Heading").Contains("星港")&&
                Items().Select(r=>r.Episode).SequenceEqual([2,3,4])&&rows.SelectedIndex==0&&
                rows.IsReadOnly&&steps.IsReadOnly&&rows.ActualHeight>40&&steps.ActualHeight>40,
                "最小窗口只列所选三集，双表只读，默认选中首集");
            Test(NoReceipt()&&Items().Single(x=>x.Completed).Episode==3&&
                Text("Summary").Contains("模拟回查一致 0 集"),"有已受理的本机记录也不提前展示模拟双号或受理日期");
            Test(Unchecked()&&consent.IsEnabled&&!Btn("Export").IsEnabled&&!Btn("Cancel").IsEnabled,
                "只读摘要未授权不能核验或导出");
            Filter("待核验");
            Test(Items().Single().Episode==3&&Text("Detail").Contains("第 3 集")&&
                steps.Items.Cast<ProofLine>().SequenceEqual(Items().Single().Lines),
                "待核验筛选选中第三集，明细切换到该集");
            Filter("未出片");
            Test(Items().Select(r=>r.Episode).SequenceEqual([2,4])&&Text("Count").Contains("2 / 3"),
                "未出片与有成片记录分开，保留整批总数");
            rows.SelectedIndex=1;
            Test(Text("Detail").Contains("第 4 集")&&steps.Items.Cast<ProofLine>().SequenceEqual(Items()[1].Lines),
                "切换选中行同步展示第四集步骤，不残留上一集");
            consent.IsChecked=true;
            Test(Btn("Verify").IsEnabled&&!Btn("Export").IsEnabled,"同意只开启核验，尚未实核仍禁止导出");
            // The accepted episode is deliberately hidden from the active filter.
            Click("Verify");
            Test(Text("Status").Contains("核验完成")&&Equals(group.SelectedItem,"全部")&&Items().Length==3&&
                Text("Summary").Contains("模拟回查一致 1 集")&&progress.Value==progress.Maximum&&
                !progress.IsIndeterminate,"只显示未出片时核验仍覆盖整批，完成后恢复全表和进度");
            Test(Unchecked()&&Btn("Export").IsEnabled&&!Btn("Cancel").IsEnabled,
                "完成后可以复核导出，再次核验必须重新同意");
            Filter("模拟回查一致");
            var accepted=Items().Single();
            Test(accepted.Episode==3&&Matches(accepted)&&Text("Count").Contains("1 / 3"),
                "第三集字节、成片摘要、双号和受理日与实际夹具回执一致");
            Test(accepted.Lines.Length>1&&steps.Items.Cast<ProofLine>().SequenceEqual(accepted.Lines)&&
                Text("Detail").Contains("第 3 集"),"回查一致行展示完整分步依据");
            Filter("仅成片");
            Test(rows.Items.Count==0&&steps.Items.Count==0&&rows.SelectedItem==null&&
                Text("Detail").Contains("没有选中")&&Btn("Export").IsEnabled,
                "空筛选清空明细但不丢失整批导出资格");
            Filter("未出片");
            Test(Items().Select(r=>r.Episode).SequenceEqual([2,4])&&NoReceipt()&&Items().All(r=>!r.Completed),
                "未出片的第二、四集不会借用第三集的回执");
            consent.IsChecked=true;Click("Verify");
            Test(Unchecked()&&Btn("Export").IsEnabled&&Matches(Items().Single(x=>x.Confirmed)),
                "重新确认后可复核同一批，仍只有一份匹配回执");
            Filter("模拟回查一致");consent.IsChecked=true;Click("Refresh");
            Test(Text("Status").Contains("只读摘要")&&Items().Length==3&&Equals(group.SelectedItem,"全部")&&
                NoReceipt()&&Unchecked()&&!Btn("Export").IsEnabled&&progress.Value==0,
                "刷新清除授权、导出资格、筛选、进度和上次回查结果");
            Test(before==s.Db.Control()&&before.Intent=="stopped"&&journal.SequenceEqual(s.Db.Events())&&
                s.Db.Submissions().Single()==receipt&&deliveries.SequenceEqual(s.Db.Deliveries())&&
                transfers.SequenceEqual(s.Db.Transfers())&&MediaEngine.Hash(s.Input)==input&&MediaEngine.Hash(s.Output)==output,
                "两次核验不重投、不重传、不启动队列，不修改成片、副本或原始账本");
        }finally{w.Close();app.Shutdown();}
    }
}
#endif
