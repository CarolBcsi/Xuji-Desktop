using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Xuji.Core;
using Xuji.Desktop;

static class Program {
    static int checks;
    static void Check(bool ok,string title){
        if(!ok)throw new InvalidOperationException(title);
        Console.WriteLine($"PASS {++checks} {title}");
    }
    [STAThread] static int Main(){
        var root=Directory.CreateDirectory(Path.Combine(@"E:\","Xuji-LiveEpisodes-"+Guid.NewGuid().ToString("N")));
        RuntimePaths.TestDirectory=root.FullName;
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        if(Environment.GetEnvironmentVariable("XUJI_CAPTURE_LIVE")=="1")
            app.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri(Path.GetFullPath("src/Xuji.Desktop/WorkspaceTheme.xaml"))});
        app.Startup+=async (_,_)=>{
            try{await Verify();app.Shutdown(0);}
            catch(Exception ex){Console.Error.WriteLine(ex);app.Shutdown(1);}
        };
        try{return app.Run();}
        finally{
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            root.Refresh();
            if(root.Parent?.FullName==@"E:\"&&root.Name.StartsWith("Xuji-LiveEpisodes-",StringComparison.Ordinal)&&root.LinkTarget==null)
                root.Delete(true);
        }
    }

    static async Task Verify(){
        var folders=MediaLibraryPaths.Read();
        const string title="星港假期";
        foreach(string dir in new[]{folders.Download,folders.Output}){
            Directory.CreateDirectory(dir);
            using var stream=File.Create(Path.Combine(dir,$"《{title}》第3集.mp4"));
            stream.SetLength(1048576);
        }
        using var db=new Store(RuntimePaths.Database);
        var entry=new BangumiEntry(401,title,title,3,2026);
        db.SaveBangumiCalendar([entry]);
        string id=db.TrackBangumi(entry);
        db.UpsertLibraryShow(id,title,title,["星港度假"],"721");
        db.UpsertLibraryShow("ARCHIVE","未启用","未启用",[],"");
        var owner=db.Shows().Single(x=>x.Id==id);
        db.SaveProof(owner,1,401,[
            new(1,1,"2024-01-01"),new(2,2,"2024-01-02"),new(3,3,"2024-01-03"),new(4,4,"2099-01-01")
        ],[new SourceCheck("来源甲","精确","成功",2){Numbers=[1,2]}]);
        var now=DateTimeOffset.UtcNow;
        const string published="第1话【星港假期】【简中字幕】";
        var first=new DirectoryVideo(11,"BV0000000001",published,0,"");
        var second=new DirectoryVideo(12,"BV0000000002","第2话【星港假期】【简中字幕】",-4,"锁定");
        var season=new DirectorySeason(721,"全4集【星港假期】【简中字幕】周三更新",0,1,[11],true);
        var directory=new CreatorDirectory(now,[first,second],[season],1);
        var receipt=new NativePost(99,721,1,published,new string('a',64),0,"","传输中",now);
        db.ClaimPost(receipt);
        db.AdvancePost(receipt,"已受理",11,first.Bvid);
        var priorEvents=db.Events().Count;
        LiveEpisodeShow Snapshot(long uid,CreatorDirectory? value)=>db.ReadLiveEpisodes(uid,value,default).Shows.Single();
        var ready=Snapshot(99,directory);
        Check(ready.Matches("#401")&&!ready.Matches("#40")&&ready.Matches("星港度假"),"追番名单与逐集页统一按编号或别名检索");
        Check(ready.Subject==401&&ready.Season==1&&ready.Rows.Length==4&&ready.Permissions=="仅追踪","无旧目录也展示追踪条目的 Bangumi 排期");
        var one=ready.Rows[0];
        Check(one.Joined&&one.Member=="第 1 位"&&one.Online=="已公开"&&one.Receipt=="已受理"&&one.Source=="来源甲","当前账号绑定合集、集号、状态和真实回执关联");
        Check(ready.Rows[1] is {Online:"锁定",Review:true,Gap:false,Member:"未入集"},"同名未入集锁定稿不误判缺集");
        Check(ready.Rows[2] is {HasRaw:true,HasOutput:true,Raw:"有文件",Output:"有文件",Gap:true},"原片、出片和目录缺集独立显示，不凭文件给验片通过");
        Check(!ready.Rows[3].Gap,"未来排期不记缺集");
        Check(Snapshot(0,directory).Rows.All(x=>!x.Joined&&!x.Gap&&x.Receipt=="—"),"未登录不借用传入目录或本机回执");
        Check(Snapshot(100,null).Rows.All(x=>x.Receipt=="—"&&!x.Joined&&!x.Gap),"切换账号不沿用其他账号的投稿记录");
        Check(Snapshot(99,directory with{Captured=now.AddHours(-1)}).Rows.All(x=>!x.Joined&&!x.Gap),"过期目录不推断缺集");
        Check(Snapshot(99,directory with{Seasons=[season with{Complete=false}]}).Rows.All(x=>!x.Joined&&!x.Gap),"不完整合集不推断缺集");
        Check(Snapshot(99,directory with{Videos=[first,second,first with{Aid=13,Bvid="BV0000000003"}]}).Rows[0]
            is {Review:true,Joined:false,Gap:false,Online:"同集 2 稿"},"同集重复稿不选赢家");
        Check(Snapshot(99,directory with{Videos=[first with{Bvid="BV0000000004"},second]}).Rows[0]
            is {Review:true,Joined:false,Gap:false},"回执与线上身份冲突不认领");
        Check(Snapshot(99,directory with{Seasons=[season with{Title="另一部番剧"}]}).Rows.All(x=>!x.Joined&&!x.Gap),"合集标题不符不认领");
        Check(db.Events().Count==priorEvents&&db.NativePosts(99).Length==1&&db.Control().Intent=="stopped","进度页不修改队列、回执或事件");
        using(var stop=new CancellationTokenSource()){
            stop.Cancel();
            try{db.ReadLiveEpisodes(99,directory,stop.Token);throw new Exception("未停止");}
            catch(OperationCanceledException){Check(true,"取消扫描及时退出");}
        }

        var other=new BangumiEntry(402,"夏日星河","夏日星河",3,2026);
        db.SaveBangumiCalendar([other]);
        var otherId=db.TrackBangumi(other);
        db.UpsertLibraryShow(otherId,other.Name,other.Name,[],"722");
        db.SaveProof(db.Shows().Single(x=>x.Id==otherId),1,402,[
            new(1,1,"2024-01-01"),new(2,2,"2024-01-02")
        ],[new SourceCheck("来源乙","精确","成功",2){Numbers=[1,2]}]);
        directory=directory with{Seasons=[season,new DirectorySeason(722,"全2集【夏日星河】【简中字幕】",0,0,[],true)]};
        var panel=new LiveEpisodesPanel{Background=MediaSurface.Canvas,FontFamily=new FontFamily("Microsoft YaHei UI"),FontSize=13};
        var host=new Window{Content=panel,Width=1120,Height=620,Opacity=0,ShowActivated=false,ShowInTaskbar=false};
        T Get<T>(string name)=>(T)typeof(LiveEpisodesPanel).GetField(name,BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(panel)!;
        async Task Wait(){
            for(int i=0;i<120&&Get<Button>("refresh").IsEnabled==false;i++)await Task.Delay(50);
            Check(Get<DataGrid>("grid").Items.Count==4,"真实 WPF 控件加载逐集数据");
        }
        try{
            panel.SetAccount(99,directory);
            host.Show();
            await Wait();
            var rows=Get<DataGrid>("grid");
            var scope=Get<ComboBox>("scope");
            var counts=Get<TextBlock>("rollup");
            var titles=Get<ComboBox>("shows");
            var copy=Get<Button>("copy");
            Check(titles.Items.Count==2&&counts.Text.Contains("缺集线索 2 部 / 3 集")&&
                counts.Text.Contains("待核对 1 集")&&counts.Text.Contains("已入集 1 集"),"两部作品跨番汇总来自当前快照");
            Check(copy.IsEnabled&&panel.GapList().Contains("#401 · 第 1 季 · 缺集线索 3")&&
                panel.GapList().Contains("#402 · 第 1 季 · 缺集线索 1、2"),"清单只含缺集线索，不包含未来排期或锁定稿");
            scope.SelectedIndex=1;Get<ComboBox>("filter").SelectedIndex=1;
            Get<Button>("next").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(rows.Items.Count==2&&titles.SelectedIndex==1&&Get<ComboBox>("filter").SelectedIndex==1,
                "下一部问题作品保留单部缺集筛选");
            Get<Button>("previous").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(rows.Items.Count==1&&titles.SelectedIndex==0,"上一部问题作品定位正确");
            scope.SelectedIndex=2;
            Check(titles.Items.Count==1&&!Get<Button>("next").IsEnabled&&!panel.GapList().Contains("#402"),
                "仅待核对时限制导航与复制范围");
            scope.SelectedIndex=4;
            Check(titles.Items.Count==1&&counts.Text.Contains("已入集 1 集"),"只看已入集作品");
            scope.SelectedIndex=0;Get<ComboBox>("filter").SelectedIndex=0;
            if(Environment.GetEnvironmentVariable("XUJI_CAPTURE_LIVE")=="1"){
                var folder=Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),"SourceUiCheck")).FullName;
                foreach(var size in new[]{(760,500),(1120,620)}){
                    host.Width=size.Item1;host.Height=size.Item2;host.UpdateLayout();await Task.Delay(40);
                    var frame=new RenderTargetBitmap((int)panel.ActualWidth,(int)panel.ActualHeight,96,96,PixelFormats.Pbgra32);
                    frame.Render(panel);
                    var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(frame));
                    using var output=File.Create(Path.Combine(folder,$"live-{size.Item1}.png"));
                    png.Save(output);
                    Check(rows.ActualHeight>100,"窄窗保留分集表 "+size.Item1);
                }
            }
            object? prev=rows.ItemsSource;
            panel.SetAccount(99,directory);
            Check(ReferenceEquals(prev,rows.ItemsSource),"相同目录对象不重复扫描");
            Get<ComboBox>("filter").SelectedIndex=3;
            Check(rows.Items.Count==1,"已入集筛选");
            Get<ComboBox>("filter").SelectedIndex=0;
            Get<TextBox>("search").Text="000";
            Check(rows.Items.Count==0,"无匹配时清空旧行");
            Get<TextBox>("search").Text="401";
            Check(rows.Items.Count==4,"按 Bangumi ID 定位");
            Check(!panel.GapList().Contains("#402")&&!Get<Button>("previous").IsEnabled,"按编号过滤后禁止跳往隐藏作品");
            scope.SelectedIndex=3;
            panel.SetAccount(0,null);
            Check(rows.Items.Count==0,"退出时同步清除账号数据");
            Check(counts.Text==""&&scope.SelectedIndex==0&&!copy.IsEnabled&&panel.GapList()==""&&titles.Items.Count==0,
                "切换账号立即移除汇总、筛选、清单和选择项");
            await Wait();
            Check(rows.Items.OfType<LiveEpisodeLine>().All(x=>!x.Joined&&x.Receipt=="—"),"退出后只保留本机素材和排期");
        }finally{host.Close();}
    }
}
