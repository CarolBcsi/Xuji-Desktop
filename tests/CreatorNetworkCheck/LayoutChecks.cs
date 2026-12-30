using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Xuji.Core;
using Xuji.Desktop;

static partial class Program {
    static async Task LayoutChecks(){
        var folder=RuntimePaths.TestDirectory??throw new InvalidOperationException();
        Console.WriteLine(folder);
        Check(!CreatorProfile.Exists&&!CreatorProfile.Paused,"独立窗口，不读取已登录账号");
        using var db=new Store(RuntimePaths.Database);
        using var remote=new DirectoryFixture();
        using var creator=new NativeCreator(remote,remote);
        var host=(MainWindow)RuntimeHelpers.GetUninitializedObject(typeof(MainWindow));
        var panel=new CreatorWorkspace();
        panel.AttachFlow(host);
        var shell=new Window{Opacity=0,ShowActivated=false,ShowInTaskbar=false,WindowStyle=WindowStyle.None,
            ResizeMode=ResizeMode.NoResize,Width=660,Height=386,Content=panel};
        CreatorVisual.WindowStyle(shell);
        var picker=Read<ComboBox>(panel,"pagePicker");
        var tabs=Read<TabControl>(panel,"tabs");
        static void Click(Button b){
            if(!b.IsEnabled)throw new Exception("按钮不可用 "+b.Content);
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,b));
        }
        void Method(string name)=>typeof(CreatorWorkspace).GetMethod(name,Flags)!.Invoke(panel,[]);
        async Task Capture(string key){
            await shell.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
            panel.UpdateLayout();
            var output=new RenderTargetBitmap((int)panel.ActualWidth,(int)panel.ActualHeight,96,96,PixelFormats.Pbgra32);
            output.Render(panel);
            var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(output));
            using var stream=File.Create(Path.Combine(folder,key+".png"));
            encoder.Save(stream);
            Console.WriteLine($"VIEW {key} {panel.ActualWidth}×{panel.ActualHeight} · {tabs.ActualHeight} · {picker.SelectedIndex}/{tabs.SelectedIndex}");
            if(key is "start" or "wide-9")Console.WriteLine($"单独测试进程 {key} 包含渲染器与测试数据 · 工作集 {Environment.WorkingSet/1048576d:F1} MiB · 托管内存 {GC.GetTotalMemory(false)/1048576d:F1} MiB");
        }
        async Task CaptureDialog(Window dialog,string key){
            dialog.Opacity=0;dialog.ShowActivated=false;dialog.ShowInTaskbar=false;
            dialog.Owner=shell;
            try{
                dialog.Show();
                await shell.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
                var body=(FrameworkElement)dialog.Content;
                dialog.UpdateLayout();
                Check(body.ActualWidth>250&&body.ActualHeight>180,$"对话框 {key} 有可用内容区");
                var content=(FrameworkElement)VisualTreeHelper.GetChild(dialog,0);
                var output=new RenderTargetBitmap((int)content.ActualWidth,(int)content.ActualHeight,96,96,PixelFormats.Pbgra32);
                output.Render(content);
                var strip=new int[output.PixelWidth*40];
                output.CopyPixels(new Int32Rect(0,20,output.PixelWidth,40),strip,output.PixelWidth*4,0);
                Check(strip.Distinct().Take(3).Count()>=3,$"{key} 实际渲染了图标和内容");
                var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(output));
                using var stream=File.Create(Path.Combine(folder,key+".png"));encoder.Save(stream);
            }finally{dialog.Close();}
        }
        try{
            shell.Show();
            await Capture("start");
            Check(picker.IsVisible&&picker.Items.Count==tabs.Items.Count&&tabs.ActualHeight>=220,
                "窄窗工作页选择器保留全部入口，主操作区可用");
            var videos=Enumerable.Range(1,6).Select(i=>new DirectoryVideo(i,"BV"+i.ToString("D10"),
                $"第{(i==3?2:i)}话【星港 第二季】【简中字幕】",i==6?-4:0,i==6?"测试原因":"")).ToArray();
            var snapshot=new CreatorDirectory(DateTimeOffset.UtcNow,videos,[
                new(71,"星港 第二季 周二更新",0,4,[1,2,3,4],true),
                new(72,"春日 周三更新",0,0,[],true)],1);
            typeof(NativeCreator).GetProperty(nameof(NativeCreator.Account))!.SetValue(creator,new NativeIdentity(99,"离线验收账号"));
            typeof(NativeCreator).GetProperty(nameof(NativeCreator.Directory))!.SetValue(creator,snapshot);
            var category=new NativeCategory(27,"动画","综合动画",127);
            typeof(NativeCreator).GetProperty(nameof(NativeCreator.Categories))!.SetValue(creator,new[]{category});
            var dropdown=Read<ComboBox>(panel,"tid");
            dropdown.ItemsSource=creator.Categories;dropdown.SelectedItem=category;
            Read<TextBlock>(panel,"categoryHint").Text="已核对当前账号的可用分区。";
            await Read<AutoQueuePanel>(panel,"queue").UseDirectory(snapshot,99);
            Set(panel,"client",creator);
            Read<TextBlock>(panel,"account").Text="离线验收账号";
            Method("ShowData");Method("Controls");Method("UpdateJournal");
            Check(Read<HashSet<int>>(panel,"loadedViews").Count==0,"排片页同步后未扫描旧回执目录或生成隐藏页面明细");
            Check(Read<TextBlock>(panel,"journalStatus").Text.Contains("暂无本机投稿回执"),"空回执说明线上稿件入口");
            var notes=Read<CreatorResultPanel>(panel,"notes");
            var uid=Read<TextBox>(notes,"uid");
            var ep=Read<TextBox>(notes,"episode");
            ep.Text="3";
            Method("Controls");
            Check(uid.IsReadOnly&&uid.Text=="99"&&ep.Text=="3","手工记录沿用当前账号，刷新控件时保留输入");
            notes.BindAccount(91);
            Check(uid.Text=="91"&&ep.Text=="","切换账号自动清除上个账号的手工输入");
            notes.BindAccount(0);
            Check(!uid.IsReadOnly&&uid.Text=="","退出后可手工指定本机记录账号");
            Method("Controls");
            Read<TextBlock>(panel,"status").Text="已完成隔离目录同步。";
            var queue=Read<AutoQueuePanel>(panel,"queue");
            var mode=Read<ComboBox>(queue,"coverMode");
            mode.SelectedIndex=(int)PostingCoverMode.Early;
            await Capture("preferences");
            Check(mode.IsVisible&&mode.ActualWidth>=128&&Read<Button>(queue,"savePreferences").IsEnabled&&
                Read<TextBlock>(queue,"preferenceHint").Text.Contains("下次"),"窄窗可改封面偏好，区分本次与下次启动");
            mode.SelectedIndex=(int)PostingCoverMode.Detail;
            var accountLibrary=Read<NativeArchivePanel>(panel,"library");
            var libraryRows=Read<DataGrid>(accountLibrary,"videos");
            Click(Read<Button>(panel,"reviewLink"));
            Check(tabs.SelectedIndex==1&&libraryRows.Items.Count==1&&libraryRows.Items[0] is NativeArchiveItem{State:-4},
                "首页复核数直达本次目录的锁定、退回和公开限流筛选");
            tabs.SelectedIndex=0;Click(Read<Button>(panel,"collectionLink"));
            var groups=Read<DataGrid>(accountLibrary,"seasons");
            var memberRows=Read<DataGrid>(accountLibrary,"members");
            var groupFilter=Read<ComboBox>(accountLibrary,"groupFilter");
            groupFilter.SelectedIndex=2;
            Check(groups.Items.Count==1&&groups.Items[0] is NativeArchiveGroup{Id:72}&&memberRows.Items.Count==0&&
                Read<Button>(accountLibrary,"remove").Visibility==Visibility.Collapsed,"空合集独立筛选，隐藏稿件删除入口");
            groupFilter.SelectedIndex=0;
            Read<TextBox>(accountLibrary,"query").Text="星港 BV0000000004";
            Check(groups.Items.Count==1&&memberRows.SelectedItem is NativeArchiveMember{Aid:4},
                "合集与编号组合查找后选中命中的成员");
            await Capture("collection-member");
            tabs.SelectedIndex=0;Click(Read<Button>(panel,"archiveLink"));
            Check(libraryRows.Items.Count==6&&libraryRows.SelectedItems.Count==0,"首页全部稿件清除上一次筛选和选择");
            tabs.SelectedIndex=0;
            Check(Read<TextBlock>(panel,"summary").Text.Contains("稿件 6 条")&&
                Read<TextBlock>(panel,"summary").Text.Contains("锁定 1"),"统计以本人完整目录为准，详情缺失不误报稿件为零");
            for(int i=0;i<tabs.Items.Count;i++){
                picker.SelectedIndex=i;
                await Capture("page-"+i);
                Check(tabs.SelectedIndex==i&&((FrameworkElement)((TabItem)tabs.Items[i]).Content).IsVisible,
                    $"窄窗打开第 {i+1} 页");
                if(i==1){
                    var archive=Read<NativeArchivePanel>(panel,"library");
                    var acts=Read<DataGrid>(archive,"videos");
                    var remove=Read<Button>(archive,"remove");
                    Check(!remove.IsEnabled&&Read<TextBox>(archive,"detail").Text.Contains("选择稿件")&&acts.ActualHeight>98,
                        "六条稿件未选择时提示选择，列表可见，不开启删除");
                    Click(Read<Button>(archive,"all"));
                    Check(remove.IsEnabled&&acts.SelectedItems.Count==6&&remove.Content.ToString()!.Contains("6"),
                        "批量选择数量与删除预览按钮一致，未点击删除");
                    Check(archive.SelectedCodes(true).Distinct().Count()==6&&archive.SelectedCodes(false).Distinct().Count()==6&&
                        Read<TextBox>(archive,"detail").Text.Contains("公开 5")&&Read<TextBox>(archive,"detail").Text.Contains("锁定 1"),
                        "多选汇总列出实际公开与锁定数量，复制编号保留全部选中项，未写剪贴板");
                    await Capture("selected-submissions");
                    var clear=Read<Button>(archive,"clear");
                    Check(remove.TranslatePoint(new Point(),archive).Y>acts.TranslatePoint(new Point(),archive).Y&&
                        clear.IsEnabled,"删除操作在选择详情区，清空选择可用");
                    Click(clear);
                    Check(acts.SelectedItems.Count==0&&!remove.IsEnabled&&acts.Items.Count==6,"清空选择保留筛选结果并撤销删除目标");
                    var needsReview=Read<Button>(archive,"review");
                    Click(needsReview);
                    Check(acts.Items.Count==1&&acts.Items[0] is NativeArchiveItem{State:-4}&&!remove.IsEnabled,
                        "快速复核只显示需核对的账号稿件，不自动选择");
                    await Capture("review-submissions");
                    Click(needsReview);
                    Check(acts.Items.Count==6,"再次点击返回全部状态");
                    Click(Read<Button>(archive,"all"));
                    Read<TextBox>(archive,"query").Text="星港 测试原因";
                    Check(acts.Items.Count==1&&acts.SelectedItems.Count==0&&!remove.IsEnabled,"组合关键词跨标题和原因筛选，清空删除目标");
                    Read<TextBox>(archive,"query").Text="BV0000000006";
                    Check(acts.Items.Count==1&&acts.SelectedItems.Count==0&&!remove.IsEnabled,
                        "多选后改变筛选条件，即使只匹配一条也清空删除选择");
                    acts.SelectedIndex=0;archive.AllowRemoval=false;
                    Check(!remove.IsEnabled,"自动流程或账号未核实时禁止手工删除");
                    archive.SetDirectory(null);
                    Check(!Read<Button>(archive,"all").IsEnabled&&acts.Items.Count==0,"清空目录后不可全选旧数据");
                    Method("ShowData");Method("Controls");
                }
                if(i==2){
                    var map=Read<NativeMapPanel>(panel,"map");
                    await EpisodePreviewChecks(map,Capture,CaptureDialog,Click);
                    Check(Read<DataGrid>(map,"table").ActualHeight>=86,"窄窗名单对照表有可用行高");
                }
                if(i==4){
                    var first=videos[0];
                    var entry=new NativeReceiptView(first.Title,"已受理","已公开 · 已入集","星港 第二季",1,
                        first.Aid,first.Bvid,DateTimeOffset.Now,"");
                    NativeReceiptView[] demo=[
                        entry,entry with{Title=videos[5].Title,Aid=6,Bvid=videos[5].Bvid,Online="锁定",Episode=6,Message="测试原因"},
                        entry with{Title="待回查回执",Aid=89,Bvid="BV0000000089",Online="等待回查"},
                        entry with{Title="试投只读",Online="身份待核"}];
                    typeof(CreatorWorkspace).GetMethod("BindJournal",Flags)!.Invoke(panel,[99L,demo,3]);
                    var receipts=Read<DataGrid>(panel,"journal");
                    var locator=Read<Button>(panel,"journalLocate");
                    var selection=Read<ComboBox>(panel,"journalFilter");
                    var query=Read<TextBox>(panel,"journalQuery");
                    selection.SelectedIndex=1;
                    Check(receipts.Items.Count==2,"可按需复核状态抽出锁定与身份异常记录");
                    query.Text="星港 测试原因";
                    receipts.SelectedIndex=0;
                    Check(receipts.Items.Count==1&&locator.IsEnabled,"回执组合查询与真实目录身份核对后启用定位");
                    await Capture("filtered-receipts");
                    Click(locator);
                    Check(tabs.SelectedIndex==1&&libraryRows.SelectedItem is NativeArchiveItem{Aid:6},"回执可定位到同一账号的对应稿件");
                    tabs.SelectedIndex=4;
                    query.Clear();selection.SelectedIndex=6;receipts.SelectedIndex=0;
                    Check(receipts.Items.Count==1&&!locator.IsEnabled,"仅试投记录与真实回执分开，身份不符不可定位");
                    Click(Read<Button>(panel,"journalReset"));
                    Check(receipts.Items.Count==4&&receipts.SelectedIndex<0&&!locator.IsEnabled,"重置回执搜索后清空旧操作目标");
                    Method("UpdateJournal");
                    Check(receipts.Items.Count==0,"重新读取本机空回执，不残留演示记录");
                    var audit=Read<DataGrid>(panel,"membershipAuditGrid");
                    Check(audit.Name=="AccountMembershipAudit"&&audit.IsReadOnly&&audit.Columns.Count==6&&
                        audit.EnableRowVirtualization,"账号入集查漏有独立只读列表并启用行虚拟化");
                }
                if(i==5)Check(Read<DataGrid>(panel,"reviewGrid").ActualHeight>=82,"窄窗审核表未被说明遮挡");
                if(i==5){
                    PostingHold[] offlineHolds=[
                      new("test1","星港 第二季",71,0,0,"三个不同集停投，整部暂停上传"),
                      new("test1","星港 第二季",71,3,4,"同一集三次退回"),
                      new("test2","春日",72,8,5,"涉色情退回，须更换原片"){SeriesEnabled=true,Review=new NativeReview(99,72,8,5,"BV0000000005","春日",0,false,NativeReview.SexualHold,"涉色情")}];
                    typeof(CreatorWorkspace).GetMethod("SetPostingHolds",Flags)!.Invoke(panel,[99L,offlineHolds]);
                    panel.OpenPostingHolds();
                    var htable=Read<DataGrid>(panel,"holdTable");
                    var check=Read<Button>(panel,"checkHold");
                    var resume=Read<Button>(panel,"resumeHold");
                    var yes=Read<Button>(panel,"confirmHold");
                    var message=Read<TextBlock>(panel,"holdMessage");
                    Check(htable.Items.Count==3&&!check.IsEnabled&&!resume.IsEnabled,"停投全部列表不默认选中");
                    htable.SelectedIndex=0;
                    Check(!check.IsEnabled&&resume.IsEnabled&&Equals(resume.Content,"恢复整部"),"整部无核对按钮");
                    Click(resume);
                    await Capture("holds-series");
                    Check(yes.IsEnabled&&message.Text.Contains("未来新集"),"整部恢复默认方案明确后续新集");
                    Click(Read<Button>(panel,"cancelHold"));
                    var recipe=Read<EpisodeSplitEditor>(panel,"holdSplit");
                    var recipeMode=Read<ComboBox>(recipe,"mode");
                    var minutes=Read<TextBox>(recipe,"minutes");
                    var seconds=Read<TextBox>(recipe,"seconds");
                    var jitter=Read<TextBox>(recipe,"jitter");
                    Check(recipe.IsVisible&&recipeMode.SelectedIndex==1&&recipe.TryRead(out var standard,out _)&&
                        standard is {TargetSeconds:120,JitterSeconds:5,NoTail:true},"整部默认两分钟浮动五秒且不拼接");
                    recipeMode.SelectedIndex=0;
                    Click(resume);
                    Check(yes.IsEnabled&&message.Text.Contains("单集保持停投"),"普通模式仍可独立确认整部恢复");
                    Click(Read<Button>(panel,"cancelHold"));
                    recipeMode.SelectedIndex=1;
                    Read<ComboBox>(recipe,"tail").SelectedIndex=3;
                    seconds.Text="10";jitter.Text="500";
                    Check(!resume.IsEnabled&&!yes.IsEnabled,"整部分 P 时长无效禁止确认");
                    jitter.Text="15";
                    Click(resume);
                    await Capture("holds-series-split");
                    Check(yes.IsEnabled&&!recipe.IsEnabled&&message.Text.Contains("每集单独成稿")&&
                        message.Text.Contains("未成功集")&&message.Text.Contains("单集设置优先")&&
                        message.Text.Contains("已公开、在审")&&message.Text.Contains("±15")&&
                        message.Text.Contains("不拼接")&&message.Text.Contains("短片尾、加长、最长")&&
                        message.Text.Contains("本稿通过后再退回，不加片尾另投")&&message.Text.Contains("首审退回")&&
                        message.Text.Contains("曾公开的从基础档重试")&&message.Text.Contains("未公开过的本集停投")&&
                        !message.Text.Contains("只试投一次")&&htable.ActualHeight>=72,"整部分 P 明确范围、优先级与片尾");
                    htable.SelectedIndex=1;
                    Check(check.IsEnabled&&resume.IsEnabled&&message.Text.Contains("沿用")&&message.Text.Contains("整部上传仍关闭"),"单集正常提示");
                    Check(Read<Button>(panel,"mosaicHold").Visibility==Visibility.Collapsed,"普通退回不显示打码入口");
                    await Capture("holds-episode");
                    Check(recipe.IsVisible&&recipeMode.SelectedIndex==0&&seconds.Text=="0"&&jitter.Text=="0"&&
                        !yes.IsEnabled,"切至单集取消整部确认并恢复默认选项");
                    recipeMode.SelectedIndex=1;
                    minutes.Text="0";Check(!resume.IsEnabled&&check.IsEnabled,"分段分钟校验不影响核对原片");
                    seconds.Text="50";jitter.Text="50";
                    Check(!resume.IsEnabled&&check.IsEnabled,"下限为零拒绝恢复，保留核对原片入口");
                    jitter.Text="10";Read<ComboBox>(recipe,"tail").SelectedIndex=3;
                    Click(resume);
                    await Capture("holds-no-tail");
                    Check(yes.IsEnabled&&message.Text.Contains("不拼接")&&message.Text.Contains("±10")&&
                        message.Text.Contains("整部上传仍关闭")&&message.Text.Contains("仅本集按分 P 投稿")&&message.Text.Contains("只试投一次"),
                        "停投恢复确认包含浮动、无片尾、单集授权及整部开关状态");
                    Click(Read<Button>(panel,"cancelHold"));
                    Read<ComboBox>(recipe,"tail").SelectedIndex=4;
                    Check(!resume.IsEnabled,"恢复单集自选片尾缺少素材不可确认");
                    var tailFile=Path.Combine(folder,"恢复单集片尾.mp4");
                    File.WriteAllBytes(tailFile,[1]);
                    recipe.SetTailFile(tailFile);
                    Click(resume);
                    await Capture("holds-custom-tail");
                    Check(yes.IsEnabled&&message.Text.Contains("恢复单集片尾.mp4")&&htable.ActualHeight>=72,
                        "停投恢复自选文件预览与窄窗表格可见");
                    Click(Read<Button>(panel,"cancelHold"));
                    seconds.Text="0";jitter.Text="0";
                    minutes.Text="120";Read<ComboBox>(recipe,"tail").SelectedIndex=2;
                    Click(resume);
                    await Capture("holds-split");
                    Check(yes.IsEnabled&&!recipe.IsEnabled&&message.Text.Contains("120")&&message.Text.Contains("第二档")
                        &&message.Text.Contains("不预拼")&&htable.ActualHeight>=72,"确认页明确分段方案，窄屏保留列表");
                    htable.SelectedIndex=2;
                    Check(!yes.IsEnabled&&message.Text.Contains("涉色情需先换片")&&recipeMode.SelectedIndex==0&&minutes.Text=="5",
                        "切换单集取消确认并重置分段设置");
                    await Capture("holds-replace");
                    Check(Read<Button>(panel,"mosaicHold") is {IsVisible:true,IsEnabled:false,ActualWidth:>40},
                        "须换片单集展示打码入口，原始回执缺失不能启动");
                    Check(!resume.IsEnabled&&!yes.IsEnabled&&check.IsEnabled,"未确认新素材时只能核对原片，不允许直接恢复");
                    Set(panel,"controlling",true);Method("Controls");
                    Check(!yes.IsEnabled&&!check.IsEnabled&&!resume.IsEnabled,"运行状态禁止恢复");
                    Set(panel,"controlling",false);Method("Controls");
                    var reviewRows=Read<DataGrid>(panel,"reviewGrid");
                    var previousRows=reviewRows.ItemsSource;
                    reviewRows.ItemsSource=new NativeReview[]{
                        new NativeReview(99,72,8,5,"BV0000000005","春日",1,false,NativeReview.First,"已退回"){RestartAid=5}};
                    reviewRows.SelectedIndex=0;
                    Check(!Read<Button>(panel,"chooseReviewSource").IsEnabled,"换片后的后续修订仍不允许手选原片");
                    reviewRows.ItemsSource=previousRows;
                    Read<TextBox>(panel,"holdSearch").Text="春日";
                    Check(htable.Items.Count==1&&!yes.IsEnabled&&!resume.IsEnabled,"筛选清空选择和确认");
                    Read<TextBox>(panel,"holdSearch").Clear();
                    Read<ComboBox>(panel,"holdFilter").SelectedIndex=2;
                    Check(htable.Items.Count==1&&htable.Items[0] is PostingHold{Episode:0},"仅整部筛选");
                    typeof(CreatorWorkspace).GetMethod("SetPostingHolds",Flags)!.Invoke(panel,[0L,Array.Empty<PostingHold>()]);
                    Check(htable.Items.Count==0&&!yes.IsEnabled,"清除停投清单");
                    Click(Read<Button>(panel,"reviewRecords"));
                }
                if(i==8)Check(Read<DataGrid>(Read<ExistingOrderPanel>(panel,"existingOrder"),"list").ActualHeight>=90,
                    "核序表可显示数据行");
                if(i==9){
                    var management=Read<SeasonManagementPanel>(panel,"seasonManagement");
                    var seasons=Read<DataGrid>(management,"seasons");
                    var free=Read<DataGrid>(management,"videos");
                    var add=Read<Button>(management,"add");
                    Check(seasons.ActualHeight>=85&&seasons.Items.Count==2&&free.Items.Count==1&&!add.IsEnabled,
                        "管理合集只列可加入的公开稿件，未选时不能提交");
                    seasons.SelectedIndex=0;free.SelectedIndex=0;
                    Check(add.IsEnabled,"选中合集与稿件后启用预览，未发出写请求");
                    Click(Read<Button>(management,"findRelated"));
                    Check(free.Items.Count==1&&free.SelectedIndex<0&&!add.IsEnabled&&
                        Read<TextBox>(management,"videoSearch").Text=="星港 第二季","按合集名找稿自动去掉更新日，不自动选中");
                    free.SelectedIndex=0;
                    Check(Read<TextBlock>(management,"selection").Text.Contains("av5")&&
                        Read<TextBlock>(management,"selection").Text.Contains("71"),"预览前可核对确切合集与稿件编号");
                    await Capture("selected-season");
                    var hint=Read<TextBlock>(management,"hint").Text;
                    Check(hint.Contains("暂停自动重建")&&hint.Contains("恢复成员"),"解散暂停和解散并重建的不同后果均可见");
                    seasons.SelectedItems.Add(seasons.Items[1]);
                    await Capture("mixed-empty-season");
                    Check(!Read<Button>(management,"rebuild").IsEnabled&&!add.IsEnabled&&
                        !Read<Button>(management,"dissolve").IsEnabled&&Read<TextBlock>(management,"selection").Text.Contains("空合集")&&
                        seasons.ActualHeight>=85,"混选空合集显示不可重建原因，保留可操作高度");
                    Read<TextBox>(management,"seasonSearch").Text="无匹配";
                    Check(!add.IsEnabled&&!Read<Button>(management,"dissolve").IsEnabled,"更换合集筛选自动清空操作对象");
                    Click(Read<Button>(management,"duplicates"));
                    Check(tabs.SelectedIndex==8,"管理合集入口能打开真实核序页");
                    Read<TextBox>(management,"seasonSearch").Clear();
                    Click(Read<Button>(management,"resetFilter"));
                    Check(free.SelectedIndex<0&&seasons.SelectedIndex<0&&!add.IsEnabled,"重置合集页后没有残留操作对象");
                    tabs.SelectedIndex=9;
                    management.SetData(snapshot with{Seasons=[
                        snapshot.Seasons[0] with{Count=3,Members=[1,2,3]},
                        snapshot.Seasons[1] with{Count=1,Members=[4]}]},99,db);
                    seasons.SelectAll();
                    await Capture("selected-rebuild");
                    Check(Read<Button>(management,"rebuild").IsEnabled&&!Read<Button>(management,"dissolve").IsEnabled&&
                        !add.IsEnabled&&!Read<Button>(management,"findRelated").IsEnabled,"两部非空合集可批量重建，禁用其余单选操作");
                    management.SetData(snapshot,99,db);
                }
            }
            var orders=Read<ExistingOrderPanel>(panel,"existingOrder");
            tabs.SelectedIndex=8;
            orders.ShowDuplicates();
            await Capture("duplicate");
            Check(picker.SelectedIndex==8,"跨页定位与窄窗选择器同步");
            var dup=Read<DataGrid>(orders,"duplicateList");
            Check(dup.ActualHeight>=86&&dup.Items.Count==2,"重复集号单组显示两条，窄窗留有操作行");
            dup.SelectedIndex=0;Click(Read<Button>(orders,"keep"));
            Check(Read<Button>(orders,"submit").IsEnabled,"选择保留项并生成移出预览，未提交");
            dup.SelectedIndex=1;
            Check(!Read<Button>(orders,"submit").IsEnabled,"改选保留项后之前的移出预览失效");
            await Capture("selected-duplicate");
            shell.Width=1230;shell.Height=790;
            await Capture("wide");
            Check(!picker.IsVisible&&tabs.SelectedIndex==8&&Read<DataGrid>(orders,"duplicateList").IsVisible,
                "切换宽窗后保留同一个活动页与选择");
            foreach(int page in new[]{0,1,2,3,4,5,6,7,8,9}){
                tabs.SelectedIndex=page;await Capture("wide-"+page);
            }
            await CaptureDialog(new FlowStartWindow("模拟账号（99） · 动画 / 综合动画",36,31,4,2,
                "有 1 个可恢复的合集。仅将确认归属的公开原稿加回对应合集。",true,["星港 第二季  ·  Bangumi 401"],
                queue.SelectedPreferences.Description),"confirmation");
            await BatchViewChecks(CaptureDialog,Click);
            await CaptureDialog(new SeasonCreationWindow(creator,RuntimePaths.Database),"new-season");
            await CaptureDialog(new MissingSeasonWindow([],"模拟账号"),"missing-season");
            using(var abort=new CancellationTokenSource()){
                var review=panel.ReviewInlineAsync("删除前核对 · 共 2 条",
                    "模拟账号\n锁定 2 · 公开 0\n此操作不可撤销。\n\n1. 星港 第 2 话\n锁定 · BV0000000002\n\n2. 春日 第 4 话\n锁定 · BV0000000006",
                    "在本页核对并逐条确认",true,abort.Token);
                await Capture("delete-preview");
                Check(!review.IsCompleted&&Read<ContentControl>(panel,"inlineArea").IsVisible,"删稿预览留在工作台且未自动执行");
                abort.Cancel();
                try{await review;}catch(OperationCanceledException){}
                Check(Read<ContentControl>(panel,"inlineArea").Content==null,"取消后释放内嵌页并允许回到列表");
            }
            using(var abort=new CancellationTokenSource()){
                var review=panel.ReviewLockedAsync("模拟账号 · 锁定 2 条\n原片和成片保留。\n\n1. 星港 第 2 话\n锁定 · BV0000000002\n\n2. 星港 第 3 话\n锁定 · BV0000000003",2,abort.Token);
                await Capture("locked-batch");
                Check(!review.IsCompleted&&Read<ContentControl>(panel,"inlineArea").IsVisible,"锁定稿授权和确认留在本页");
                abort.Cancel();
                try{await review;}catch(OperationCanceledException){}
                Check(Read<ContentControl>(panel,"inlineArea").Content==null,"锁定稿取消后清空页面");
            }
            Method("ReleaseViews");
            Check(Read<HashSet<int>>(panel,"loadedViews").Count==0&&
                Read<DataGrid>(Read<NativeArchivePanel>(panel,"library"),"videos").Items.Count==0,"同步或退出前清空上次目录和隐藏页面明细");
            Check(remote.Requests==0&&remote.Writes==0,"切换窗口未触发真实或模拟平台请求");
        }finally{panel.EndSession();shell.Close();}
    }
}
