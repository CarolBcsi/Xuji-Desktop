using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Xuji.Core;
using Xuji.Desktop;

partial class Program {
    static void TransferDisplayCheck(){
        const long prefix=1L<<30;
        var resumed=new NativeProgress("正在传输",prefix,prefix*2){ReusedBytes=prefix};
        var start=CreatorWorkspace.DescribeTransfer(resumed,TimeSpan.FromSeconds(2));
        Check(start.Fraction==.5&&start.BytesPerSecond==0&&!start.Label.Contains("MiB/s")&&!start.Label.Contains("预计"),
            "接续前缀计入进度，空闲不产生虚假带宽或预计时间");
        var active=CreatorWorkspace.DescribeTransfer(resumed with{Bytes=prefix+(8L<<20)},TimeSpan.FromSeconds(2));
        Check(active.BytesPerSecond==(4L<<20)&&active.Label.Contains("00:04:14"),"断点续传只按本轮流量估速");
        foreach(var total in new[]{1000L,long.MaxValue}){
            var almost=CreatorWorkspace.DescribeTransfer(new("传输",total-1,total),TimeSpan.FromSeconds(2));
            Check(almost.Fraction<1&&almost.Label.Contains("99")&&!almost.Label.Contains("100")&&almost.Label.Contains("预计"),
                "剩一个字节时不能提前报 100% · "+total);
        }
        var ordinary=CreatorWorkspace.DescribeTransfer(new("传输",8L<<20,8L<<20),TimeSpan.FromSeconds(1));
        Check(ordinary.Fraction==1&&ordinary.BytesPerSecond==(8L<<20)&&!ordinary.Label.Contains("预计"),
            "普通稿按实际进度估速，完成后不再倒计时");
        Check(CreatorWorkspace.DescribeTransfer(new("等待",0,0),TimeSpan.Zero)==(0d,0d,"等待")&&
            CreatorWorkspace.DescribeTransfer(new("传输",1,long.MaxValue),TimeSpan.FromHours(1)).Label.Contains("超过一天"),
            "未知总量和极慢传输的时间边界");
        var now=DateTimeOffset.UtcNow;
        var report=new NativePartProgressRead(3,1,1,"pending",now.AddMinutes(1),null,[]);
        Check(CreatorWorkspace.CheckpointLabel(report,now).Contains("待核")&&
            CreatorWorkspace.CheckpointLabel(report,now.AddMinutes(1))=="断点已过期","显示断点到期边界，未确认时不宣称一定能续传");
    }

    static void PartJournalCheck(MainWindow w,CreatorWorkspace studio,Store db){
        var root=RuntimePaths.TestDirectory??throw new InvalidOperationException("只测试临时库");
        const BindingFlags access=BindingFlags.Instance|BindingFlags.NonPublic;
        T Field<T>(string name)=>(T)typeof(CreatorWorkspace).GetField(name,access)!.GetValue(studio)!;
        void Invoke(string name,params object[] args)=>typeof(CreatorWorkspace).GetMethod(name,access)!.Invoke(studio,args);
        void Drain(){
            w.UpdateLayout();
            w.Dispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);
            w.UpdateLayout();
        }
        void Until(Func<bool> done){
            var frame=new DispatcherFrame();
            var start=Environment.TickCount64;
            var clock=new DispatcherTimer(DispatcherPriority.Background,w.Dispatcher){Interval=TimeSpan.FromMilliseconds(15)};
            clock.Tick+=(_,_)=>{if(done()||Environment.TickCount64-start>5000)frame.Continue=false;};
            try{
                if(!done()){clock.Start();Dispatcher.PushFrame(frame);}
            }finally{clock.Stop();}
            if(!done())throw new TimeoutException("等待本地分 P 回执状态超时");
            Drain();
        }
        bool Idle()=>Field<CancellationTokenSource?>("partRequest")==null;
        var parts=Enumerable.Range(1,3).Select(n=>new EpisodePart(n,"PRIVATE-"+n,Path.Combine(root,"PRIVATE-"+n+".mp4"),
            new string((char)('A'+n),64),n-1,1)).ToArray();
        var post=new NativePost(11171,730,3,"星河列车 第3话",parts[0].Sha256,0,"","传输中",DateTimeOffset.UtcNow.AddMinutes(-1));
        CreatorQueueItem origin=new(1,"730","星河列车",3,post.Title,parts[0].File,"done","pending",false,false,false,false,null,true);
        db.ClaimPost(post,multipart:origin with{Parts=parts,PartOrigins=[origin]});
        var log=new NativePartJournal(db,post,parts);
        log.Merge(0,11,"PRIVATE-REMOTE",false);
        log.Merge(0,11,"PRIVATE-REMOTE",true);
        log.Merge(1,12,"PRIVATE-NEXT",false);
        var series=new DirectorySeason(730,"星河列车",0,0,[],true);
        var directory=new CreatorDirectory(DateTimeOffset.UtcNow,[],[series],0);
        var rows=new[]{NativeReceiptView.From(post,directory),
            NativeReceiptView.From(post with{Title="星河列车 第4话",Episode=4},directory)};
        db.TagPartReceipts(11171,rows);
        var changed=new[]{rows[0],NativeReceiptView.From(post with{Updated=post.Updated.AddTicks(-1)},directory),
            NativeReceiptView.From(post with{Sha256=new string('F',64)},directory)};
        db.TagPartReceipts(11171,changed);
        Check(rows[0].HasPartManifest==true&&rows[1].HasPartManifest==false&&
            changed.Select(x=>x.HasPartManifest).SequenceEqual(new bool?[]{true,false,false}),
            "分 P 筛选绑定本轮时间和摘要，不凭集号借用记录");
        db.TagPartReceipts(22272,changed);
        Check(changed.All(row=>row.HasPartManifest==null),"同一组对象换账号后不会继续显示原分 P 标记");
        var local=(NativeReceiptView[])typeof(CreatorWorkspace).GetMethod("ReadLocalJournal",BindingFlags.Static|BindingFlags.NonPublic)!
            .Invoke(null,[RuntimePaths.Database,11171L,CancellationToken.None])!;
        Check(local.Single(v=>v.LocalReceipt==post).HasPartManifest==true,"登录后目录同步前也能查到当前本机分 P 回执");
        var report=db.ReadPartProgress(post);
        var safe=JsonSerializer.Serialize(new{row=rows[0],summary=CreatorWorkspace.PartProgressSummary(report)});
        Check(safe.Contains("\"noRecord\":1")&&safe.Contains("\"mergePending\":1")&&!safe.Contains("PRIVATE")&&
            !safe.Contains(post.Sha256)&&!safe.Contains("LocalReceipt"),"回执和合并摘要不暴露内部凭据或摘要");
        Invoke("BindJournal",11171L,rows,2);
        Check(studio.OpenReceiptFilter("all",true),"打开本机回执查看分段记录");
        Drain();
        var grid=Field<DataGrid>("journal");
        var query=(TextBox)w.FindName("PageFilter");
        query.Text="分 P 明细";Drain();
        var buttons=(StackPanel)typeof(MainWindow).GetField("directResults",access)!.GetValue(w)!;
        buttons.Children.OfType<Button>().First().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Drain();
        Check(grid.Items.Count==1&&ReferenceEquals(grid.Items[0],rows[0])&&
            Field<ComboBox>("journalFilter").SelectedItem?.ToString()=="分 P 回执"&&
            Field<TextBlock>("journalDetail").Text.Contains("分 P 明细"),
            "功能搜索直达分 P 回执，提示如何展开明细");
        grid.SelectedIndex=0;Until(Idle);
        Check(Field<Expander>("partExpander").IsVisible,"从筛选后的分 P 回执读取当前所选集");
        Check(studio.OpenReceiptFilter("all",true)&&grid.Items.Count==2,"取消分 P 筛选恢复本机全部回执");Drain();
        var expander=Field<Expander>("partExpander");
        var lines=Field<ListBox>("partLines");
        string Title()=>Field<TextBlock>("partTitle").Text;
        string Spoken()=>System.Windows.Automation.AutomationProperties.GetName(expander);
        Invoke("CloseAccountReader");
        grid.SelectedItem=rows[0];
        Invoke("ReadSelectedParts",true);
        Until(Idle);
        Check(Field<object?>("accountReader")==null&&Spoken()==Title(),"回执后台预览不创建或占用 MCP 连接，辅助名称同步");
        Check(grid.IsVisible&&expander.IsVisible&&Field<TextBlock>("partTitle").Text.Contains("1/3 P")&&
            !expander.IsExpanded&&lines.Items.Count==0,"分 P 只展示所选回执的合并摘要，展开前不构建明细行");
        expander.IsExpanded=true;Drain();
        Check(lines.Items.Count==3&&lines.Items[0].ToString()!.Contains("已合并")&&lines.Items[1].ToString()!.Contains("待核")&&
            lines.Items[2].ToString()!.Contains("暂无合并记录"),"按 P 逐条区分合并、待核和无记录");
        foreach(var size in new[]{(1240,810),(900,620)}){
            w.Width=size.Item1;w.Height=size.Item2;Drain();
            CaptureTestView((FrameworkElement)w.Content,"journal-parts-"+size.Item1);
            var visible=grid.Columns.Where(c=>c.Visibility==Visibility.Visible).ToArray();
            double used=visible.Sum(c=>c.ActualWidth);
            Check(grid.Columns[3].ActualWidth>=55&&grid.Columns[0].ActualWidth>=160&&
                used<=grid.ActualWidth+1&&used>=grid.ActualWidth-SystemParameters.VerticalScrollBarWidth-12,
                "回执列表缩放后集号、下一步和标题列完整利用可用空间 "+size.Item1);
            Check(grid.ActualHeight>=61&&lines.ActualHeight>=35&&
                lines.TranslatePoint(new Point(0,lines.ActualHeight),w).Y<=w.ActualHeight+1,
                "展开分 P 不挤掉回执行和详情 "+size.Item1);
        }
        log.Merge(1,12,"PRIVATE-NEXT",true);
        var refresh=(Button)((DockPanel)((StackPanel)expander.Content).Children[0]).Children[0];
        refresh.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Until(Idle);
        Check(expander.IsExpanded&&Field<TextBlock>("partTitle").Text.Contains("2/3 P")&&
            lines.Items[1].ToString()!.Contains("已合并"),"手动刷新只重读本机合并状态，保留展开");
        var current=db.ReadPartProgress(post)!;
        Invoke("ShowPartDetails",current with{Checkpoint="pending",Expires=DateTimeOffset.UtcNow.AddMilliseconds(250)});
        Check(Title().Contains("断点待核")&&Title()==Spoken()&&Field<DispatcherTimer>("partExpiry").IsEnabled,
            "断点期限只设置一次到期提醒");
        Until(()=>Title().Contains("断点已过期"));
        Check(Title()==Spoken()&&Field<DispatcherTimer?>("partExpiry")==null&&Idle()&&lines.Items.Count==3,
            "展开中到期自动同步辅助名称，不重读、不重置明细、不留下轮询");
        Invoke("ShowPartDetails",current with{Checkpoint="pending",Expires=DateTimeOffset.UtcNow.AddMinutes(20)});
        var expiry=Field<DispatcherTimer>("partExpiry");
        var slot=Field<SemaphoreSlim>("partReadSlot");
        if(!slot.Wait(0))throw new InvalidOperationException("上次读取尚未释放");
        try{
            Invoke("ReadSelectedParts",true);
            var pending=Field<CancellationTokenSource>("partRequest");
            grid.SelectedItem=rows[1];grid.SelectedItem=rows[0];grid.SelectedItem=rows[1];
            Check(pending.IsCancellationRequested&&!expiry.IsEnabled&&Spoken()==""&&Field<DispatcherTimer?>("partExpiry")==null,
                "取数等待期间快速换行取消旧请求、到期时钟和旧辅助名称");
        }finally{slot.Release();}
        Until(Idle);
        Check(!expander.IsVisible&&lines.Items.Count==0&&Title()==""&&slot.CurrentCount==1,
            "快速切换不显示上一话的过期读取，最终释放读取名额");
        grid.SelectedItem=rows[0];
        Until(Idle);
        Check(expander.IsVisible&&Title().Contains("2/3 P"),"返回同一集按新选择重新载入");
        grid.Visibility=Visibility.Collapsed;
        Drain();
        Check(!expander.IsVisible&&Idle()&&Title()==""&&Spoken()==""&&Field<object?>("selectedPartOwner")==null&&
            Field<object?>("shownParts")==null,"切页后释放账号、所选记录、辅助名称和计时器");
        grid.SelectedItem=null;
        grid.Visibility=Visibility.Visible;
    }
}
