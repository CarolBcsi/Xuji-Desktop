using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Xuji.Core;
using Xuji.Desktop;

static class Program {
    const long Uid=99;
    const string Show="日历测试番季";
    static int passed;
    [STAThread] static int Main(){
        var root=Directory.CreateTempSubdirectory("Xuji-RepairPlanUi-").FullName;
        RuntimePaths.TestDirectory=root;
        Console.WriteLine(root);
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        app.Startup+=async (_,_)=>{
            try{await Run(root);app.Shutdown(0);}
            catch(Exception ex){Console.Error.WriteLine(ex);app.Shutdown(1);}
        };
        return app.Run();
    }
    static void Check(bool ok,string label){
        if(!ok)throw new InvalidOperationException(label);
        Console.WriteLine($"PASS {++passed} {label}");
    }
    static IEnumerable<DependencyObject> Tree(DependencyObject node){
        yield return node;
        foreach(var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>())
            foreach(var part in Tree(child))yield return part;
    }
    static async Task Run(string root){
        using var db=new Store(RuntimePaths.Database);
        var folders=new MediaFolders(Path.Combine(root,"原片"),Path.Combine(root,"出片"));
        MediaLibraryPaths.Save(db,MediaLibraryPaths.ReadForEdit(),folders);
        db.UpsertLibraryShow("test",Show,Show,[],"71");
        db.SaveBangumiCalendar([new(101,Show,Show,3,2026)]);
        db.BindBangumi("test",101);
        foreach(var key in new[]{"tracking","download","upload"})db.SetPermission("test",key,true);
        var raw=Path.Combine(Directory.CreateDirectory(Path.Combine(folders.Download,Show)).FullName,$"《{Show}》第03集.mkv");
        using(var output=File.Create(raw))output.SetLength(1048577);
        DirectoryVideo Video(int n,int state,string reason)=>new(n,$"BV{n:D10}",$"第{n}话【{Show}】【简中字幕】",state,reason);
        DirectoryVideo[] videos=[Video(3,-4,"已锁定"),Video(4,-2,"审核退回 · 字幕缺失"),
            Video(5,-4,"已锁定 · 版权限制"),Video(6,-2,"退回")];
        var now=DateTimeOffset.UtcNow;
        var current=new CreatorDirectory(now,videos,[new(72,Show+" 周三更新",0,4,[3,4,5,6],true)],1);
        var prior=new CreatorDirectory(now.AddDays(-1),videos.Take(3).Select(x=>x with{State=0,Reason="公开"}).ToArray(),
            [new(71,Show+" 周三更新",0,3,[3,4,5],true)],1);
        var reports=Directory.CreateDirectory(Path.Combine(root,"CreatorReports")).FullName;
        File.WriteAllText(Path.Combine(reports,$"{Uid}-{Guid.NewGuid():N}.json"),JsonSerializer.Serialize(new{Uid,Snapshot=prior}));
        var plan=new MissingSeasonPlan("test",101,Show+" 周三更新",71,71,[new(3,videos[0].Bvid,videos[0].Title,3)],"",[]);
        var link=new ReturnState(plan,72,"","",0,false,false);
        db.SaveReturn(Uid,null,link,true);
        db.SaveReturn(Uid,link,link with{Done=true,Confirmed=[3]});
        var control=db.Control();
        // Never show or load the workspace. All input comes from this synthetic test directory.
        var workspace=new CreatorWorkspace();
        var views=Tree(workspace).OfType<TabControl>().Single(t=>t.Name=="RepairViews");
        var panel=Tree(views).OfType<RepairPlanPanel>().Single();
        var tabs=views.Items.Cast<TabItem>().ToArray();
        var inspection=tabs.Single(t=>t.Content==panel);
        Check(tabs.Single(t=>t.Header as string=="补档对照").Content is NativeRepairPanel&&
            tabs.Single(t=>t.Header as string=="旧稿清理").Content!=null&&
            inspection.Header as string=="锁定与退回 · 原片核对"&&inspection.IsEnabled&&inspection.Visibility==Visibility.Visible,
            "补档对照、原片核对与旧稿清理入口独立");
        views.SelectedItem=inspection;
        Check(views.SelectedContent==panel,"选择原片核对页签显示补片面板");
        T Find<T>(string name)where T:FrameworkElement=>Tree(panel).OfType<T>().Single(c=>c.Name==name);
        var grid=Find<DataGrid>("RepairPlanRows");
        var summary=Find<TextBlock>("RepairSummary");
        var paths=Find<TextBlock>("RepairFolders");
        var detail=Find<TextBox>("RepairDetail");
        var search=Find<TextBox>("RepairSearch");
        var filter=Find<ComboBox>("RepairFilter");
        Check(grid.Items.Count==0&&summary.Text.Contains("完整同步"),"完整同步前不展示计划");
        try{await workspace.RepairPlanAsync(Uid,current,default);throw new Exception("账号未连接时误用外部目录");}
        catch(InvalidOperationException){Check(true,"账号未连接时拒绝外部目录");}
        var first=panel.LoadAsync(Uid,current,default);
        var second=panel.LoadAsync(Uid,current,default);
        var rows=await first;
        Check(ReferenceEquals(rows,await second)&&ReferenceEquals(rows,await panel.LoadAsync(Uid,current,default)),
            "同一次同步的并发及后续请求共享一次计算");
        Check(rows.Length==4&&rows.Count(r=>r.Ready)==2&&grid.Items.Count==4&&summary.Text.Contains("暂缓 2"),
            "模拟历史报告与恢复记录产生两项可备片、两项暂缓");
        Check(grid.IsReadOnly&&detail.IsReadOnly&&paths.Text.Contains(folders.Download)&&paths.Text.Contains(folders.Output),
            "只读回显原片与出片目录");
        RepairPlanPanel.Row Row(int ep)=>grid.Items.Cast<RepairPlanPanel.Row>().Single(r=>r.Item.Episode==ep);
        var ready=Row(3);
        Check(ready.Work==Show&&grid.Columns.Any(c=>c.Header as string=="番名"),"补片按当前合集和番库关联显示番名");
        Check(ready is {Status:"已备原片",Prior:"71",Current:"72"}&&ready.File==raw&&ready.Evidence.Contains("公开")&&
            ready.Item.Reason.Contains("曾公开后锁定"),"已备原片识别前导零 MKV，并显示换号与曾公开依据");
        grid.SelectedItem=Row(4);
        Check(Row(4).Status=="缺片"&&detail.Text.Contains("曾公开后退回")&&detail.Text.Contains("字幕缺失")&&
            detail.Text.Contains("原合集 71")&&detail.Text.Contains("当前合集 72"),"退回缺片逐条显示平台原因和两次合集编号");
        Check(Row(5).Status=="暂缓"&&Row(5).Hold.Contains("平台限制")&&Row(6).Hold.Contains("公开")&&Row(6).Prior=="待核",
            "限制和无公开证据保留各自暂缓原因");
        Render(panel,root);
        var priorRows=grid.ItemsSource;
        var updated=ready.Item with{Blocked="正在核对原稿编辑权限和单集信息。"};
        panel.UpdateInspection(current,updated with{Uid=100});
        panel.UpdateInspection(current with{Pages=1},updated);
        Check(ready.Status=="已备原片","不同账号或另一份目录的回调不刷新本次原稿");
        panel.UpdateInspection(current,updated);
        Check(ready.Status=="暂缓"&&ready.Hold.Contains("编辑权限")&&summary.Text.Contains("暂缓 3")&&
            ReferenceEquals(priorRows,grid.ItemsSource)&&grid.SelectedItem==Row(4)&&detail.Text.Contains("字幕缺失"),
            "定点结果就地更新单行和计数，保留正在查看的稿件");
        panel.UpdateInspection(current,rows.Single(r=>r.Episode==3));
        Check(ready.Status=="已备原片"&&summary.Text.Contains("暂缓 2"),"复核通过后恢复备片状态且原始目录未改");
        filter.SelectedItem="暂缓";search.Text="版权";
        Check(grid.Items.Count==1&&detail.Text.Contains("版权限制")&&detail.Text.Contains("暂缓原因"),"筛选和搜索不重新读取目录");
        search.Text="无此标题";
        Check(grid.Items.Count==0&&!detail.Text.Contains("版权限制"),"空结果清除旧选择");
        var other=await panel.LoadAsync(100,current,default);
        Check(other.All(r=>!r.Ready)&&grid.Items.Count==4&&search.Text=="","换账号清空上次筛选并隔离历史");
        var incomplete=await panel.LoadAsync(Uid,current with{Pages=2},default);
        Check(incomplete.All(r=>!r.Ready)&&!summary.Text.Contains("缺片 1"),"缺页目录不列可补原片");
        var expired=panel.LoadAsync(Uid,current with{Captured=now.AddSeconds(-1)},default);
        panel.Reset();
        try{await expired;throw new Exception("失效计算不应回显");}
        catch(OperationCanceledException){Check(grid.Items.Count==0&&paths.Text==""&&detail.Text=="","退出后拒绝回填历史和文件路径");}
        workspace.EndSession();
        Check(db.Control()==control&&db.NativePosts(Uid).Length==0&&db.NativeReviews(Uid).Length==0&&
            !Directory.EnumerateFileSystemEntries(folders.Output).Any(),"未建立任务、回执或输出媒体");
    }
    static void Render(FrameworkElement panel,string root){
        var size=new Size(1020,420);
        panel.Measure(size);panel.Arrange(new Rect(size));panel.UpdateLayout();
        var view=new DrawingVisual();
        using(var canvas=view.RenderOpen()){
            canvas.DrawRectangle(Brushes.White,null,new Rect(size));
            canvas.DrawRectangle(new VisualBrush(panel),null,new Rect(size));
        }
        var image=new RenderTargetBitmap(1020,420,96,96,PixelFormats.Pbgra32);
        image.Render(view);
        var png=new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(image));
        using var output=File.Create(Path.Combine(root,"repair-plan.png"));
        png.Save(output);
    }
}
