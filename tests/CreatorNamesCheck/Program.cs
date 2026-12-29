using System.Globalization;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Data.Sqlite;
using Xuji.Core;
using Xuji.Desktop;

static class Program {
    const BindingFlags Flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
    static T Read<T>(object source,string field)=>(T)source.GetType().GetField(field,Flags)!.GetValue(source)!;
    static object? Call(object source,string name,params object[] args)=>source.GetType().GetMethod(name,Flags)!.Invoke(source,args);
    static T Property<T>(object source,string name)=>(T)source.GetType().GetProperty(name,Flags)!.GetValue(source)!;
    static int passed;
    static void Check(bool ok,string title){
        if(!ok)throw new InvalidOperationException(title);
        Console.WriteLine($"PASS {++passed} {title}");
    }
    [STAThread] static int Main(){
        var work=Directory.CreateTempSubdirectory("Xuji-CreatorNames-");
        RuntimePaths.TestDirectory=work.FullName;
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        app.Resources.MergedDictionaries.Add(new ResourceDictionary{
            Source=new Uri("/Xuji.Desktop;component/WorkspaceTheme.xaml",UriKind.Relative)});
        app.Startup+=async(_,_)=>{
            try{await Run();Console.WriteLine($"TOTAL {passed} checks passed");app.Shutdown(0);}
            catch(Exception e){Console.Error.WriteLine(e);app.Shutdown(1);}
        };
        try{return app.Run();}
        finally{
            SqliteConnection.ClearAllPools();
            if(work.Parent!.FullName==Path.TrimEndingDirectorySeparator(Path.GetTempPath())&&work.Name.StartsWith("Xuji-CreatorNames-"))
                work.Delete(true);
        }
    }
    static async Task Present(Window window){
        window.ShowInTaskbar=false;window.ShowActivated=false;window.Opacity=0;
        window.WindowStartupLocation=WindowStartupLocation.Manual;window.Left=window.Top=-12000;
        window.Show();
        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
        window.UpdateLayout();
    }
    static string Cell(DataGrid grid,int index,int column){
        grid.UpdateLayout();
        return ((TextBlock)grid.Columns[column].GetCellContent(grid.Items[index])).Text;
    }
    static void ReceiptStages(){
        const BindingFlags flags=BindingFlags.NonPublic|BindingFlags.Static;
        object Project(NativePost row)=>typeof(CreatorWorkspace).GetMethod("ReceiptRow",flags)!
            .Invoke(null,[row,null,new Dictionary<long,NativeReview>(),null,null,null])!;
        bool Matches(string filter,NativeReceiptView view)=>(bool)typeof(CreatorWorkspace).GetMethod(filter,flags)!.Invoke(null,[view])!;
        var row=new NativePost(99,9400025,12,"隔离传输",new string('a',64),0,"","传输中",DateTimeOffset.UtcNow);
        var view=NativeReceiptView.From(row,null);
        var projection=Project(row);
        Check(view.Online=="尚未提交"&&Matches("Processing",view)&&!Matches("NeedsReview",view)&&
              CreatorLabels.ReceiptNext(view).Contains("尚未提交"),"传输占位归为处理中，不显示平台结果未知");
        Check(Property<string>(projection,"localStage")=="transmitting"&&Property<string>(projection,"onlineState")=="not_submitted"&&
              Property<object?>(projection,"aid")==null&&Property<object?>(projection,"platformState")==null,
              "MCP 分开显示本地传输和平台未提交，不生成受理证据");
        var interrupted=row with{Stage="未提交，待复核"};
        view=NativeReceiptView.From(interrupted,null);
        projection=Project(interrupted);
        Check(view.Online=="未提交，待复核"&&Matches("NeedsReview",view)&&!Matches("Processing",view)&&
              Property<string>(projection,"localStage")=="pre_submit_interrupted"&&Property<string>(projection,"onlineState")=="pre_submit_interrupted",
              "明确提交前中断保留待复核状态，不与发送后未知混用");
        foreach(var pending in new[]{row with{Stage="提交待核"},row with{Stage="未知"},row with{Bvid="BV0000000001"},
                                     row with{Aid=-1},row with{Sha256=""}}){
            view=NativeReceiptView.From(pending,null);
            Check(view.Online=="未确认受理"&&Matches("NeedsReview",view)&&!Matches("Processing",view)&&
                  Property<string>(Project(pending),"onlineState")=="submission_uncertain"&&CreatorLabels.ReceiptNext(view).Contains("暂不重发"),
                  "提交待核或证据不完整不推断未发送，不建议重投");
        }
    }
    static async Task ResponsiveTables(){
        var grid=new DataGrid{AutoGenerateColumns=false,IsReadOnly=true,CanUserAddRows=false,HeadersVisibility=DataGridHeadersVisibility.Column};
        foreach(var text in new[]{"作品","下一步","补充依据","AID","BV","历史依据","本地编号"})grid.Columns.Add(new DataGridTextColumn{Header=text});
        CreatorTableLayout.Fit<string>(grid,[(-3,0),(-2,0),(120,750),(144,940),(142,962),(142,975),(150,1000)],(_,v)=>CreatorTableLayout.Meaningful(v));
        var window=new Window{Width=1040,Height=320,Content=grid};
        try{
            grid.ItemsSource=new[]{"—","-","--","未返回","  "};
            await Present(window);
            Check(grid.Columns[2].Visibility==Visibility.Collapsed&&grid.Columns[0].ActualWidth>400,"全为横杠的可选列让出番名空间");
            grid.ItemsSource=new[]{"未返回","核实过的原因"};window.UpdateLayout();
            Check(grid.Columns[2].Visibility==Visibility.Visible,"筛选后恢复含有有效依据的可选列");
            window.Width=580;await Dispatcher.Yield(DispatcherPriority.ContextIdle);window.UpdateLayout();
            Check(grid.Columns.Skip(2).All(c=>c.Visibility==Visibility.Collapsed)&&grid.Columns[1].ActualWidth>180&&grid.Columns[0].ActualWidth>290,
                "历史窗口从常规缩到最小后保留番名和下一步宽度");
            window.Width=1040;await Dispatcher.Yield(DispatcherPriority.ContextIdle);window.UpdateLayout();
            Check(grid.Columns[2].Visibility==Visibility.Visible,"再次放大后保留已有数据");
            grid.ItemsSource=Array.Empty<string>();window.UpdateLayout();
            Check(grid.Columns[2].Visibility==Visibility.Collapsed&&grid.Columns[0].Visibility==Visibility.Visible,"空筛选结果不展示无效列");
        }finally{window.Close();}
    }
    static async Task Capture(Window window,string name){
        await Dispatcher.Yield(DispatcherPriority.ContextIdle);window.UpdateLayout();
        if(Environment.GetEnvironmentVariable("XUJI_CREATOR_UI_CAPTURE") is not {Length:>0} folder)return;
        var body=(FrameworkElement)VisualTreeHelper.GetChild(window,0);
        var canvas=new RenderTargetBitmap((int)Math.Ceiling(body.ActualWidth),(int)Math.Ceiling(body.ActualHeight),96,96,PixelFormats.Pbgra32);
        canvas.Render(body);
        var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(canvas));
        using var output=File.Create(Path.Combine(Directory.CreateDirectory(folder).FullName,name+".png"));
        encoder.Save(output);
    }
    static async Task CheckPartWindows(){
        var input=new EpisodePartTail[]{new(1,AutoTailKind.Quick,true),new(3,AutoTailKind.First)};
        var editor=new PartTailWindow(input);
        editor.Width=editor.MinWidth;editor.Height=editor.MinHeight;
        await Present(editor);
        static void Press(Button button)=>button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,button));
        try{
            var list=Read<ListBox>(editor,"rows");
            var mode=Read<ComboBox>(editor,"kind");var number=Read<TextBox>(editor,"number");
            var apply=Read<Button>(editor,"change");var clear=Read<Button>(editor,"remove");
            Check(list.Items.Count==2&&list.ActualHeight>=65&&apply.ActualWidth>65,"逐 P 编辑器最小窗口显示已有设置和操作");
            number.Text="0";Press(apply);
            Check(editor.Plan.Length==2&&Read<TextBlock>(editor,"notice").Text.Contains("10000"),"拒绝无效 P 序号，保留原设置");
            number.Text="2";mode.SelectedIndex=3;Press(apply);
            Check(editor.Plan.Select(x=>x.Number).SequenceEqual([1,2,3])&&editor.Plan[1].Tail==AutoTailKind.Second&&editor.Plan[0].NoTail,
                "同一集可以同时保留不拼接、第一档、第二档片尾，按 P 序显示");
            var split=new EpisodeSplitEditor("PartPreview",true);
            Read<ComboBox>(split,"mode").SelectedIndex=1;
            Read<TextBox>(split,"minutes").Text="3";
            Read<TextBox>(split,"seconds").Text="20";
            Read<TextBox>(split,"jitter").Text="15";
            split.SetEndings(editor.Plan);
            Check(split.TryRead(out var setting,out _)&&setting is {TargetSeconds:200,JitterSeconds:15}&&
                setting.PartTails!.SequenceEqual(editor.Plan)&&EpisodeSplitEditor.Describe(setting).Contains("P2"),
                "停投恢复预览保留单段时长、浮动范围和三个独立片尾");
            split.Reset();Read<ComboBox>(split,"mode").SelectedIndex=1;
            Check(split.TryRead(out setting,out _)&&setting is {TargetSeconds:300,JitterSeconds:0}&&
                setting.PartTails is null or {Length:0},"切换恢复范围不带入上一集的逐 P 设置");
            await Capture(editor,"part-tails-minimum");
            mode.SelectedIndex=4;await Capture(editor,"part-tails-choose");
            var location=apply.TranslatePoint(new Point(),(UIElement)editor.Content);
            Check(location.X+apply.ActualWidth<=((FrameworkElement)editor.Content).ActualWidth+1&&
                location.Y+apply.ActualHeight<list.TranslatePoint(new Point(),(UIElement)editor.Content).Y,
                "自选视频按钮在最小窗内未被列表遮挡");
            Press(clear);
            Check(editor.Plan.SequenceEqual(input)&&input.Length==2,"只恢复所选 P 的默认片尾，原方案保持不变");
            editor.Width=560;editor.Height=425;await Capture(editor,"part-tails-normal");
        }finally{editor.Close();}
        var panel=new ExistingOrderPanel();
        var host=new Window{Width=680,Height=410,Content=panel};
        await Present(host);
        try{
            var sequence=new[]{1,2,2,3};
            var videos=sequence.Select((n,i)=>new DirectoryVideo(900+i,"BV"+(900+i).ToString("D10"),
                $"【星港 第二季 特别篇 全三集】第{n}话【简中字幕】",0,"")).ToArray();
            var season=new DirectorySeason(72,"【星港 第二季 特别篇】 全三集【简中字幕】",0,4,videos.Select(v=>v.Aid).ToArray(),true);
            var data=new CreatorDirectory(DateTimeOffset.UtcNow,videos,[season],1);
            panel.SetData(data,null,99,[]);
            var projected=CreatorWorkspace.CollectionMembersSnapshot(99,data,season,[],0,50);
            Check(Property<string>(projected,"orderState")=="part_coverage_pending"&&
                Property<int>(projected,"duplicateEpisodeCount")==0&&Property<int>(projected,"overlappingTitleCount")==1&&
                Property<int>(projected,"matchedFirstPartCount")==0,"MCP 区分分 P 疑似重叠和实证重复，不捏造首 P 证据");
            await Capture(host,"part-history-pending");
            var table=Read<DataGrid>(panel,"list");
            Check(Cell(table,0,0)=="分 P 待核"&&!Read<Button>(panel,"repair").IsEnabled&&
                Read<TextBox>(panel,"detail").Text.Contains("4 条原稿"),"特殊旧稿同集号且 P 标题缺失时保留原顺序和实际条数");
            panel.ShowDuplicates();await Capture(host,"part-history-protected");
            Check(!Read<Button>(panel,"keep").IsEnabled&&!Read<Button>(panel,"submit").IsEnabled&&
                Read<DataGrid>(panel,"duplicateList").Items.Count==0,"只读旧稿不进入可移出列表");
            panel.SetData(data with{Seasons=[season with{Title="普通正片"}]},null,99,[]);
            Check(Read<DataGrid>(panel,"duplicateList").Items.Count==2,"普通正片重复候选不受旧稿展示规则影响");
        }finally{host.Close();}
    }
    static async Task Run(){
        await ResponsiveTables();
        await CheckPartWindows();
        ReceiptStages();
        Check(CreatorTitles.DefaultTags("  星港记  ")=="动画,动漫,星港记"&&
              CreatorTitles.DefaultTags("星港，假期")=="动画,动漫"&&CreatorTitles.DefaultTags("星港,假期")=="动画,动漫"&&
              CreatorTitles.DefaultTags("动画")=="动画,动漫","番名含中英文逗号都不拆为额外标签，普通片名保留");
        Check(CreatorLabels.OfflineNames()==WorkNames.Empty&&!File.Exists(RuntimePaths.Database),"未初始化的离线窗口不会创建资料库");
        using var db=new Store(RuntimePaths.Database);
        Check(!CreatorProfile.Exists&&db.Control().Intent=="stopped","隔离资料库未登录且流程关闭");
        const string name="星港 第二季";
        const long collection=9400025;
        var shortTitle=CreatorTitles.Suggest("9400026","冷淡的佐藤同学只对我撒娇",12,[],[]).Title;
        Check(CreatorFreshProof.FormatFreshTitle("『星港！』第2话【中文字幕】","简中")=="『星港！』第2话【简中字幕】"&&
            CreatorFreshProof.FormatFreshTitle("『星港！』第2话","繁中")=="『星港！』第2话【繁中字幕】"&&
            CreatorFreshProof.FormatFreshTitle("『星港！』第2话","未知")=="『星港！』第2话",
            "新稿按实际字幕替换通用后缀或补齐缺失，不猜未知字幕");
        Check(CreatorFreshProof.FormatTitle("【简中字幕】『星港』第2话【中文字幕】","繁中")=="『星港』第2话【繁中字幕】"&&
            CreatorFreshProof.FormatTitle("『星港』第2话【繁中字幕】","未知")=="『星港』第2话【繁中字幕】"&&
            CreatorFreshProof.LegacySubmittedTitle("『星港』第2话【中文字幕】","繁中")=="『星港』第2话【中文字幕】",
            "历史字幕仅改已确认的标签，保留旧回执原题及未知字幕时的既有名称");
        Check(shortTitle=="『冷淡的佐藤同学只对我撒娇』第12话【简中字幕】",
            "短番名把作品放在集号前并使用空心直角书名号");
        var longTitle=CreatorTitles.Suggest("9400027","一觉醒来就有了最强装备跟太空船 决定以自家独栋建筑为目标当佣兵自由过活",12,[],[]).Title;
        Check(longTitle=="第12话『一觉醒来就有了最强装备跟太空船 决定以自家独栋建筑为目标当佣兵自由过活』【简中字幕】",
            "长番名把集号放在前面并保留字幕标签");
        var subject=new BangumiEntry(801,name,name,3,2026);
        db.SaveBangumiCalendar([subject]);
        var key=db.TrackBangumi(subject);
        db.UpsertLibraryShow(key,name,name,[],collection.ToString());
        var names=CreatorLabels.OfflineNames();
        Check(CreatorLabels.Work(names,collection.ToString(),"123456")==name&&CreatorLabels.Work(names,"",key)==name,
            "本地合集和追踪键都得到确切作品名");
        Check(CreatorLabels.Work(names,"112233","bgm:234234")=="未匹配番名","找不到作品时不把编号当作番名");
        var states=new[]{"public","review","-60","-6","1","2","-2","-50","-4"};
        Check(states.Select(CreatorLabels.State).SequenceEqual(["已公开","审核中","转码中","处理中","处理中","处理中","已退回","仅自己可见","已锁定"]),
            "手动采集支持的每种平台状态都以中文展示");
        var now=DateTimeOffset.Now.AddMinutes(-1);
        var videos=states.Select((s,i)=>new CaptureVideo(90100+i,"BV"+(90100+i).ToString("D10"),
            "123456",2,i+1,collection.ToString(),s)).ToArray();
        var session=new CaptureSession("demo","99",2,1,now,[new("99",now,1,1,videos.Length,videos)],[]);
        var input=new CreatorRowsWindow(session,false);
        input.Width=input.MinWidth;input.Height=input.MinHeight;
        await Present(input);
        Read<TextBox>(input,"input").Text=string.Join("\r\n",videos.Select(v=>
            $"{v.Aid}\t{v.Bvid}\t{v.SiteId}\t{v.Season}\t{v.Episode}\t{v.Collection}\t{v.State}"));
        Read<TextBox>(input,"page").Text="1";
        Read<TextBox>(input,"observed").Text=now.ToString("yyyy-MM-dd HH:mm:ss zzz",CultureInfo.InvariantCulture);
        await (Task)Call(input,"ReadRows")!;
        var table=Read<DataGrid>(input,"grid");
        Check(table.Items.Count==9&&Cell(table,0,0)==name&&Cell(table,1,3)=="审核中","真实粘贴预览显示作品名和审核进度");
        Check(table.Columns[3].ActualWidth>=86&&table.Columns[6].ActualWidth>=99&&table.Columns[7].ActualWidth>=90,
            "最小窗口保留五字中文状态与旧档案编号、合集编号的完整表头");
        Check(table.Items[1] is CaptureVideo{State:"review",SiteId:"123456",Collection:"9400025"}&&
            !Read<Button>(input,"save").IsEnabled,"保留原始采集状态和精确标识，不代替确认");
        input.Close();
        var reasons=new CreatorReasonsWindow(session);
        await Present(reasons);
        var current=Read<DataGrid>(reasons,"current");
        for(int n=0;n<200&&(current.Items.Count==0||Read<bool>(reasons,"busy"));n++)await Task.Delay(10);
        Check(current.Items.Count==3&&Cell(current,0,0)==name,"理由台账展示当前异常的真实作品名");
        var search=Read<TextBox>(reasons,"id");
        search.Text=name;
        Check(current.Items.Count==3,"支持按作品名筛选本轮异常");
        search.Text=videos[^1].Bvid;
        Check(current.Items.Count==1&&Read<TextBlock>(reasons,"target").Text.Contains(name+" · 第 2 季第 9 集 · 锁定"),
            "仍能用精确 BV 定位且显示作品、季、集和状态");
        reasons.Close();
        var audit=new ArchiveReconcilePanel();
        typeof(ArchiveReconcilePanel).GetField("names",Flags)!.SetValue(audit,names);
        var ledger=new ArchiveResult(1,"123456",2,collection.ToString(),4,90103,"BV0000090103","2026-11-03",
            "有效","公开","位置 4 → 3","已核对","按集号排序");
        Call(audit,"Show",new ArchiveReport([ledger],"隔离档案",true));
        var host=new Window{Width=900,Height=600,Content=audit};
        await Present(host);
        var history=Read<DataGrid>(audit,"grid");
        Check(Cell(history,0,0)==name&&Cell(history,0,4)=="按集号排序"&&ReferenceEquals(history.Items[0],ledger),
            "历史稿件预览先显示作品与下一步，保留原对象");
        host.Close();
        var receipt=new NativeReceiptView("示例","提交待核","未确认受理",name,2,0,"",now,"");
        Check(CreatorLabels.ReceiptNext(receipt).Contains("暂不重发")&&CreatorLabels.ReceiptStep(receipt)=="核对提交结果",
            "提交结果未明时不显示已受理或建议重投");
        var returned=receipt with{Aid=101,Bvid="BV0000000101",Online="退回",Stage="已受理"};
        Check(CreatorLabels.ReceiptStep(returned).Contains("审核记录")&&returned.Stage=="已受理",
            "退回稿不只显示已受理，保留真实回执用于查证");
        var old=returned with{Stage="已公开入集并核序"};
        foreach(var (online,hint) in new[]{
            ("已删除 · 版权待核","版权"),("已删除 · 受限待核","限制"),("已删除 · 待核补投","授权"),
            ("原稿受限待核","限制"),("缺失待回查","回查"),("身份待核","编号"),("等待回查","回查")}){
            var changed=old with{Online=online};
            var nextStep=CreatorLabels.ReceiptNext(changed);
            Check(!CreatorLabels.ReceiptStep(changed).Contains("排好序")&&nextStep.Contains(hint)&&
                nextStep.Contains("暂不重发")&&changed.Stage==old.Stage,"原始回执不覆盖后续状态 · "+online);
        }
        Check(CreatorLabels.ReceiptStep(old with{Online="审核中"}).Contains("等待")&&
              CreatorLabels.ReceiptStep(old with{Online="已公开 · 待核入集"}).Contains("核对")&&
              CreatorLabels.ReceiptStep(old with{Online="已公开 · 已入集"}).Contains("排好序"),
              "旧稿重新审核和归属变更后按最新状态显示下一步");
        Check(CreatorLabels.ReceiptNext(old with{Online="已公开 · 待核入集",Stage="已手动移出"}).Contains("手动"),
            "手工移出的稿件不可提示自动补入");
        var copy=new DataGrid{ItemsSource=new[]{returned}};
        string copied="";
        CreatorLabels.CopyDetails<NativeReceiptView>(copy,"复制所选回执与编号",r=>$"{r.Aid}/{r.Bvid}/{r.Stage}",s=>copied=s);
        var action=(MenuItem)copy.ContextMenu.Items[0];
        action.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Check(copied=="","未选中时不能复制上一行的编号");
        copy.SelectedItem=returned;action.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Check(copied=="101/BV0000000101/已受理"&&ReferenceEquals(copy.SelectedItem,returned),
            "复制保留原始 AID、BV 和进度，不改变目标，不动系统剪贴板");
        var notes=new CreatorResultPanel{CurrentReceipts=u=>u==99?[returned with{Title="星港第三封信"}]:[]};
        notes.BindAccount(99);
        Read<TextBox>(notes,"aid").Text=returned.Aid.ToString();
        Read<TextBox>(notes,"bvid").Text=returned.Bvid;
        Read<TextBox>(notes,"episode").Text=returned.Episode.ToString();
        Call(notes,"Access",true);
        var entries=Read<ListBox>(notes,"history");
        Check(entries.Items.Count==1&&Property<string>(entries.Items[0],"Label").StartsWith("星港第三封信")&&
            !File.ReadAllText(Path.Combine(RuntimePaths.Data,"Xuji","CreatorReceipts","99.json")).Contains("Work"),
            "手工备忘只显示本账号双编号与集号吻合的稿件名，不把名称写入记录文件");
        notes.CurrentReceipts=_=>[returned with{Episode=3}];Call(notes,"Access",false);
        Check(Property<string>(entries.Items[0],"Label").StartsWith("未匹配本机回执"),"同编号异集的手工记录不得套用标题");
        notes.BindAccount(100);
        Check(entries.Items.Count==0,"切换账号清空手工备注的作品投影");
        var batch=new CreatorBatchPostPanel{Works=names};
        var candidate=new CreatorQueueItem(1,collection.ToString(),key,4,"历史稿件","成片.mp4","done","pending",
            false,false,false,false,null,true);
        batch.SetItems([candidate]);
        Read<TextBox>(batch,"search").Text=name;
        Check(batch.DisplayWork(candidate)==name&&ReferenceEquals(Read<DataGrid>(batch,"rows").Items[0],candidate)&&candidate.Show==key,
            "批量页按中文番名查找，不改动任务原始键");
        var data=new CreatorDirectory(now,[new(101,"BV0000000101",$"第1话【{name}】【简中字幕】",0,"开放浏览"),
            new(102,"BV0000000102",$"第2话【{name}】【简中字幕】",-1,"审核中")],
            [new(collection,name+" 周六更新",0,0,[],true),new(9400026,"海港旧稿",0,1,[101],true)],1);
        var build=typeof(CreatorWorkspace).GetMethod("BuildMembershipAuditCache",BindingFlags.Static|BindingFlags.NonPublic)!;
        var plan=build.Invoke(null,[db,new NativeIdentity(99,"隔离账号"),data])!;
        var membership=Property<Array>(plan,"Rows").Cast<object>().Single(r=>Property<DirectoryVideo>(r,"Video").Aid==101);
        Check(Property<string>(membership,"Placement")=="海港旧稿 → 星港 第二季 周六更新"&&
            Property<string>(membership,"PlacementDetail").Contains("9400025")&&Property<string>(membership,"PlacementDetail").Contains("9400026"),
            "错入合集同时展示实际与目标名称，详细说明保留两个精确编号");
        Check((bool)Call(membership,"Matches","周六")!&&(bool)Call(membership,"Matches","9400025")!&&
            !Property<bool>(membership,"PlanReady"),"可按目标名称或编号查询，不因名称相似放行移动");
        var waiting=Property<Array>(plan,"Rows").Cast<object>().Single(r=>Property<DirectoryVideo>(r,"Video").Aid==102);
        Check(Property<string>(waiting,"Reason")=="稿件审核中","平台审核状态与回执处理保持一致");
        Check(!CreatorProfile.Exists&&db.Control().Intent=="stopped"&&db.NativePosts(99).Length==0,"仅显示与预览，未创建投稿或启动后台");
    }
}
