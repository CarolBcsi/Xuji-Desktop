using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Data.Sqlite;
using Xuji.Core;
using Xuji.Desktop;

partial class Program {
    // Render the isolated window only. All titles, receipts and identities
    // here are synthetic, and the handler rejects every remote request.
    static void CaptureTestView(FrameworkElement content,string filename){
        var output=Environment.GetEnvironmentVariable("XUJI_TEST_PREVIEW_DIR");
        if(RuntimePaths.TestDirectory==null||string.IsNullOrEmpty(output))return;
        Directory.CreateDirectory(output);
        var target=new RenderTargetBitmap((int)Math.Ceiling(content.ActualWidth),(int)Math.Ceiling(content.ActualHeight),96,96,PixelFormats.Pbgra32);
        var background=new DrawingVisual();
        using(var pen=background.RenderOpen())
            pen.DrawRectangle(Window.GetWindow(content)?.Background??Brushes.White,null,
                new Rect(0,0,target.PixelWidth,target.PixelHeight));
        target.Render(background);
        target.Render(content);
        var encoder=new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(target));
        using var stream=File.Create(Path.Combine(output,filename+".png"));
        encoder.Save(stream);
    }
    static void WorkspaceJourneyCheck(MainWindow w,Store store,SqliteConnection writer){
        Check(RuntimePaths.TestDirectory!=null&&!CreatorProfile.Exists,"搜索和概览使用临时账号与隔离记录");
        const BindingFlags access=BindingFlags.Instance|BindingFlags.NonPublic;
        var before=store.Control();
        var pages=(TabControl)w.FindName("Pages");
        var filter=(TextBox)w.FindName("PageFilter");
        var home=(HomePanel)w.FindName("Home");
        var root=(FrameworkElement)w.Content;
        var holder=(ContentControl)w.FindName("StudioHost");
        T Field<T>(object o,string name)=>(T)o.GetType().GetField(name,access)!.GetValue(o)!;
        void Drain(){
            w.UpdateLayout();
            w.Dispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);
            w.UpdateLayout();
        }
        void Press(Button button)=>button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        void Search(string term){filter.Text=term;Drain();}
        void PressKey(Key key){
            var source=PresentationSource.FromVisual(w)!;
            filter.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,source,0,key){RoutedEvent=Keyboard.KeyDownEvent});
            Drain();
        }
        void OpenHome(){
            pages.SelectedItem=pages.Items.OfType<TabItem>().Single(t=>(string)t.Header=="工作台");
            Drain();
            store.ReadHome(()=>home.Refresh(store,holder.Content as CreatorWorkspace));
            Drain();
        }
        var results=Field<StackPanel>(w,"directResults");
        var sourceHost=(ContentControl)w.FindName("SourceHost");
        var originalCreator=holder.Content;
        var originalSource=sourceHost.Content;
        foreach(var (query,key) in new[]{
            ("马赛克","Review"),("停投","Holds"),("分Ｐ","Parts"),("分批上传","Parts"),
            ("缺原片","Progress"),("选源","Progress"),("优先下载","Progress"),("取消优先","Progress"),
            ("取消优先下载","Progress"),("取消优先上传","Plan"),("取消上传优先","Plan"),("整部优先","Plan"),
            ("断点","PartReceipts"),("分 P 进度","PartReceipts"),("分 P 明细","PartReceipts"),("合并待核","PartReceipts"),("分 P 上传","Parts"),("原稿保护","Protected"),("删除后修订","RemovedRevision"),
            ("片尾","Tails"),("上传顺序","Plan"),("封面设置","Presets"),("合集封面","CollectionCovers"),("字幕标注","CaptionLabels"),("简繁不一致","CaptionLabels"),("广告","Inspect"),
            ("受限站点","Sources"),("缓存","Space"),("搜番","Add"),("本机回执","Receipts"),
            ("提交待核","Pending"),("406","Interrupted"),("目录未见","Missing"),("锁定","Restricted"),
            ("审核中","InReview"),("待核入集","Membership"),("修订","ReviewLog"),("管理合集","Collections"),
            ("合集核序","Order"),("批量投稿","Batch"),("名单对照","Compare"),("版权待核","Protected"),("补档","Repair")
        }){
            Search(query);
            Check(results.Children.OfType<Button>().FirstOrDefault()?.Name=="Direct_"+key,"首个直达匹配 "+query);
        }
        Search("取消优先");
        Check(results.Children.OfType<Button>().Any(b=>b.Name=="Direct_Plan"),"通用取消优先同时列出上传顺序入口");
        Check(ReferenceEquals(originalCreator,holder.Content)&&ReferenceEquals(originalSource,sourceHost.Content),
            "搜索只展示入口，未实例化业务页面");
        PressKey(Key.Escape);
        Check(filter.Text==""&&results.Children.Count==0,"退出搜索清空临时结果");
        Search("投稿");
        var destination=results.Children.OfType<Button>().First();
        var source=PresentationSource.FromVisual(w)!;
        var dismiss=new KeyEventArgs(Keyboard.PrimaryDevice,source,0,Key.Escape){RoutedEvent=Keyboard.PreviewKeyDownEvent};
        destination.RaiseEvent(dismiss);Drain();
        Check(dismiss.Handled&&filter.Text==""&&!results.Children.OfType<Button>().Any(),"在搜索结果上按 Esc 也能取消，不打开页面");
        Search("406");PressKey(Key.Enter);
        var studio=(CreatorWorkspace)holder.Content;
        var selector=Field<ComboBox>(studio,"journalFilter");
        var journal=Field<DataGrid>(studio,"journal");
        Check(filter.Text==""&&selector.SelectedItem as string=="提交前中断"&&
            Field<TabControl>(studio,"tabs").SelectedIndex==4,"回车直接到目标筛选，不修改稿件");
        using var offline=new AccountReadOffline();
        using var account=new NativeCreator(offline,offline);
        typeof(CreatorWorkspace).GetField("client",access)!.SetValue(studio,account);
        var now=DateTimeOffset.UtcNow;
        var directory=new CreatorDirectory(now,[new(100,"BV0000000100","风与山海 第1话",0,"")],
            [new(30,"风与山海",0,1,[100],true)],1);
        void Observe(CreatorDirectory view)=>typeof(NativeCreator).GetProperty(nameof(NativeCreator.Directory))!.SetValue(account,view);
        void Login(long uid)=>typeof(NativeCreator).GetProperty(nameof(NativeCreator.Account))!.SetValue(account,new NativeIdentity(uid,"本地样例"));
        Login(11171);Observe(directory);
        Field<TextBlock>(studio,"account").Text="本地样例";
        Field<TextBlock>(studio,"status").Text="隔离测试数据，未连接平台。";
        var labels=new[]{"已公开 · 已入集","已公开 · 已入集","锁定","公开限流 · 已入集","等待回查","缺失待回查",
            "未确认受理","未提交，待复核","尚未提交","转码中","审核中","已公开 · 待核入集","已删除 · 版权待核",CreatorWorkspace.RemovedRevisionLabel,"审核中"};
        var rows=labels.Select((state,i)=>new NativeReceiptView($"风与山海 第{i+1}话",i switch{
            6=>"提交待核",7=>"未提交，待复核",8=>"传输中",_=>"已公开入集并核序"},state,"风与山海",i+1,
            i is 6 or 7 or 8?0:100+i,i is 6 or 7 or 8?"":"BV"+(100+i).ToString("D10"),now,"")).ToArray();
        const int total=14;
        foreach(var r in rows.Take(total))Sql(writer,$"INSERT INTO native_posts VALUES(11171,30,{r.Episode},'测试稿{r.Episode}','fixture{r.Episode}',{r.Aid},'{r.Bvid}','{r.Stage}','2026-12-01T00:00:00Z')");
        void Bind(bool complete){
            typeof(CreatorWorkspace).GetMethod("BindJournal",access)!.Invoke(studio,[11171L,rows,total]);
            typeof(CreatorWorkspace).GetMethod("ReviewHomeJournal",access)!.Invoke(studio,[directory,complete]);
        }
        var previousWidth=w.Width;var previousHeight=w.Height;
        try{
            Bind(true);
            var groups=studio.CurrentHomeJournal(total,now)!;
            Check(groups.Counts.Values.Sum()==total&&groups.Counts.Count==11&&groups.Counts["revision"]==1&&groups.Counts["published"]==2&&
                groups.Counts["restricted"]==2&&groups.Counts["missing"]==2&&groups.Counts["protected"]==1,"概览按最新观察分组，历史核序不覆盖锁定、缺失或限流，不计试投");
            Check(studio.CurrentHomeJournal(total-1,now)==null&&studio.CurrentHomeJournal(total,now.AddMinutes(41))==null&&
                studio.CurrentHomeJournal(total,now.AddSeconds(-1))==null,"本机数量变化、时钟回拨与目录过期不再沿用分类");
            OpenHome();
            var buttons=Field<WrapPanel>(home,"journalLinks");
            Check(buttons.Children.Count==11&&Field<TextBlock>(home,"receipts").Text==total.ToString(),
                "本机总数包含提交前中断，与回执列表相同");
            foreach(var size in new[]{(1240,810),(900,620)}){
                w.Width=size.Item1;w.Height=size.Item2;Drain();
                Check(buttons.Children.OfType<Button>().All(b=>b.IsVisible&&b.TranslatePoint(new Point(b.ActualWidth,0),buttons).X<=buttons.ActualWidth+1),
                    $"当前回执分类自动换行且未越界 {size.Item1}");
                CaptureTestView(root,"home-"+size.Item1);
            }
            Search("回执");CaptureTestView(root,"find-receipts");PressKey(Key.Escape);
            foreach(var (key,count) in groups.Counts){
                OpenHome();var button=buttons.Children.OfType<Button>().Single(b=>b.Name=="HomeReceipt_"+key);
                Press(button);Drain();
                Check(journal.Items.Count==count&&journal.Items.Cast<NativeReceiptView>().All(row=>CreatorWorkspace.HomeReceiptKey(row)==key),
                    "点概览查看同一组本机回执 "+key);
                if(key is "restricted" or "revision")CaptureTestView(root,"journal-"+key);
            }
            PartJournalCheck(w,studio,store);
            Bind(false);OpenHome();
            Check(buttons.Children.Count==0,"不完整目录不沿用历史已入集数量");
            Bind(true);Observe(directory with{Captured=now.AddSeconds(-4)});
            Check(studio.CurrentHomeJournal(total,now)==null,"同账号目录切换立即失效");
            Observe(directory);
            CollectionCoverUiCheck(w,studio,store,account);
            CaptionUiCheck(w,studio,account);
            Login(11172);
            Check(studio.CurrentHomeJournal(total,now)==null,"不同账号不能看到原回执分组");
            Check(offline.Requests==0&&store.Control()==before,"全程未联网，未启动、放行或停止任务");
        }finally{
            Sql(writer,"DELETE FROM native_posts WHERE uid=11171");
            w.Width=previousWidth;w.Height=previousHeight;
            typeof(CreatorWorkspace).GetField("client",access)!.SetValue(studio,null);
        }
    }
}
