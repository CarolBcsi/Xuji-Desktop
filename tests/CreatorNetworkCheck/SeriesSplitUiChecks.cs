using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Data.Sqlite;
using Xuji.Core;
using Xuji.Desktop;

static partial class Program {
    static async Task SeriesSplitUiChecks(){
        var root=RuntimePaths.TestDirectory??throw new InvalidOperationException("需要隔离测试目录。");
        RuntimePaths.TestDirectory=Directory.CreateDirectory(Path.Combine(root,"series-ui-"+Guid.NewGuid().ToString("N"))).FullName;
        try{
            using var db=new Store(RuntimePaths.Database);
            const string show="seriesfixture";
            db.UpsertLibraryShow(show,"星港","星港",[],"71");
            db.SaveBangumiCalendar([new(401,"星港","星港",3,2026)]);
            db.BindBangumi(show,401);
            foreach(var key in new[]{"tracking","download","upload"})db.SetPermission(show,key,true);
            using var fake=new DirectoryFixture();
            using var creator=new NativeCreator(fake,fake);
            var owner=new NativeIdentity(99,"模拟昵称");
            var directory=new CreatorDirectory(DateTimeOffset.UtcNow,[],[new(71,"星港",0,0,[],true)],1);
            void Login(NativeIdentity user)=>typeof(NativeCreator).GetProperty(nameof(NativeCreator.Account))!.SetValue(creator,user);
            Login(owner);
            typeof(NativeCreator).GetProperty(nameof(NativeCreator.Directory))!.SetValue(creator,directory);
            var pane=new CreatorWorkspace();
            Set(pane,"client",creator);
            Set(pane,"displayDirectory",directory);
            Set(pane,"displayUid",99L);
            var dialog=new SeriesSplitWindow(pane,show){Opacity=0,ShowActivated=false,ShowInTaskbar=false};
            bool accept=true;
            var prompts=new List<string>();
            var panel=new BangumiWatchPanel(pane,text=>{prompts.Add(text);return accept;});
            var host=new Window{Content=panel,Width=952,Height=660,Opacity=0,ShowActivated=false,ShowInTaskbar=false};
            host.Resources.MergedDictionaries.Add(new ResourceDictionary{
                Source=new Uri("/Xuji.Desktop;component/WorkspaceTheme.xaml",UriKind.Relative)});
            static void CapturePosting(FrameworkElement element,string label){
                if(Environment.GetEnvironmentVariable("XUJI_POSTING_SHOTS") is not {Length:>0} folder)return;
                Directory.CreateDirectory(folder);
                element.UpdateLayout();
                var image=new RenderTargetBitmap((int)Math.Ceiling(element.ActualWidth*1.5),
                    (int)Math.Ceiling(element.ActualHeight*1.5),144,144,PixelFormats.Pbgra32);
                image.Render(element);
                var encoder=new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(image));
                using var target=File.Create(Path.Combine(folder,label+".png"));
                encoder.Save(target);
            }
            var grid=Read<DataGrid>(panel,"table");
            static IEnumerable<T> Visuals<T>(DependencyObject root) where T:DependencyObject {
                if(root is T match)yield return match;
                for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
                    foreach(var element in Visuals<T>(VisualTreeHelper.GetChild(root,i)))yield return element;
            }
            Button ModeButton(){
                host.UpdateLayout();
                return Visuals<Button>(grid.Columns[2].GetCellContent(grid.Items[0])).Single();
            }
            bool ModeIs(string label)=>ModeButton().Content?.ToString()?.StartsWith(label)==true;
            async Task CheckPostingCell(int width){
                host.Width=width;
                await host.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
                var button=ModeButton();
                var cell=grid.Columns[2].GetCellContent(grid.Items[0]);
                var toggle=Visuals<CheckBox>(cell).Single();
                var left=toggle.TranslatePoint(new Point(),grid);
                var right=button.TranslatePoint(new Point(),grid);
                var end=grid.Columns.Take(3).Sum(c=>c.ActualWidth);
                bool Hit(FrameworkElement control){
                    var center=control.TranslatePoint(new Point(control.ActualWidth/2,control.ActualHeight/2),grid);
                    return grid.InputHitTest(center) is DependencyObject target&&(target==control||control.IsAncestorOf(target));
                }
                Check(toggle.IsEnabled&&button.IsEnabled&&button.ActualWidth>=50&&left.X>=0&&
                    left.X+toggle.ActualWidth<=right.X+1&&right.X+button.ActualWidth<=end+2&&
                    right.X+button.ActualWidth<=grid.ActualWidth&&Hit(toggle)&&Hit(button),
                    $"{width} 宽窗口投稿开关与菜单在同一列，分别可点击");
            }
            async Task Choose(string selected,string action){
                var button=ModeButton();
                Click(button);
                var menu=button.ContextMenu??throw new Exception("未打开投稿菜单");
                await host.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
                menu.UpdateLayout();
                if(!SystemParameters.HighContrast){
                    Check(button.Template.FindName("Face",button) is Border {CornerRadius.TopLeft:7}&&
                        Visuals<System.Windows.Shapes.Path>(button).Any()&&
                        menu.Style==button.FindResource("Workspace.PostingMenu")&&
                        menu.Items.OfType<MenuItem>().All(m=>m.Style==button.FindResource("Workspace.PostingOption")),
                        "投稿按钮使用工作台圆角、矢量箭头与同主题菜单");
                    CapturePosting(grid,"grid-"+selected);
                    CapturePosting(menu,"menu-"+selected);
                }
                var choices=menu.Items.OfType<MenuItem>().Where(m=>m.IsCheckable).ToArray();
                var hint=choices.Single(m=>m.Name=="PostingSplit").ToolTip?.ToString()??"";
                Check(hint.Contains("正常公开的稿件保持原样")&&hint.Contains("短片尾、加长、最长")&&
                    hint.Contains("通过后再退回")&&hint.Contains("不加片尾"),
                    "分 P 菜单说明首审逐档与通过后无片尾新稿");
                Check(menu.IsOpen&&choices.Length==3&&choices.Single(m=>m.IsChecked).Name=="Posting"+selected,
                    "投稿方式只勾选 "+selected);
                var choice=choices.Single(m=>m.Name=="Posting"+action);
                if(!choice.IsEnabled)throw new Exception("菜单项不可用 "+choice.Name);
                choice.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,choice));
                for(int i=0;i<300&&Read<bool>(panel,"changingSeries");i++)await Task.Delay(20);
                await host.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
                Check(!menu.IsOpen&&!Read<bool>(panel,"changingSeries"),"处理投稿方式 "+action+" · "+Read<TextBlock>(panel,"status").Text);
            }
            static void Click(Button button){
                if(!button.IsEnabled)throw new Exception("操作不可用 "+button.Name);
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,button));
            }
            var save=Read<Button>(dialog,"save");
            var remove=Read<Button>(dialog,"remove");
            var editor=Read<EpisodeSplitEditor>(dialog,"editor");
            async Task Apply(Button button){
                Click(button);
                for(int i=0;i<300&&Read<bool>(dialog,"busy");i++)await Task.Delay(20);
                Check(!Read<bool>(dialog,"busy"),"名单变更已完成 · "+Read<TextBlock>(dialog,"result").Text);
            }
            try{
                dialog.Show();host.Show();
                await dialog.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
                Check(ModeIs("普通"),"已开普通投稿的作品，模式常显在投稿开关旁");
                Check(Read<DataGrid>(dialog,"list").SelectedItem is SeriesSplitRow {Work:"星港",CollectionTitle:"星港",Upload:true}&&
                    editor.TryRead(out var initial,out _)&&initial is {TargetSeconds:120,JitterSeconds:5,NoTail:true},
                    "正常投稿作品显示节目、栏目和默认每段 120±5 秒，无片尾");
                var episodeScope=Read<RadioButton>(dialog,"singleScope");
                var seriesScope=Read<RadioButton>(dialog,"seriesScope");
                var episodeNumber=Read<TextBox>(dialog,"number");
                var assigned=Read<ComboBox>(dialog,"assigned");
                episodeScope.IsChecked=true;
                Check(!save.IsEnabled&&!remove.IsEnabled&&episodeNumber.IsEnabled,"选择单集后需先填集号");
                var singleRules=Read<TextBlock>(dialog,"rules");
                Check(singleRules.IsVisible&&singleRules.Text.Contains("优先于整部方案")&&
                    singleRules.Text.Contains("正常公开的稿件保持原样")&&
                    singleRules.Text.Contains("本稿通过后再退回，不加片尾另投")&&singleRules.Text.Contains("首审退回"),
                    "指定单集也区分通过后退回和首审退回");
                episodeNumber.Text="2";
                Check(save.IsEnabled&&save.Content as string=="这一集分 P"&&!remove.IsEnabled,"普通投稿下可单独指定一集");
                Login(new(100,"另一账号"));
                await Apply(save);
                Check(db.EpisodePostingModes(99).Length==0&&db.EpisodePostingModes(100).Length==0,"单集指定防旧窗口跨账号写入");
                Login(owner);
                using(var transfer=new CancellationTokenSource()){
                    Set(pane,"running",transfer);
                    await Apply(save);
                    Check(!transfer.IsCancellationRequested&&db.EpisodePostingModes(99).Length==0,"不暂停在途传输来修改单集方案");
                    Set(pane,"running",null);
                }
                await Apply(save);
                Check(db.EpisodePostingModes(99).Single().Episode==2&&db.SeriesSplitSettings(99).Length==0&&
                    ModeIs("普通")&&remove.IsEnabled&&remove.Content as string=="解除单集指定"&&
                    Read<DataGrid>(dialog,"list").SelectedItem is SeriesSplitRow {SingleSummary:"2"}&&
                    Read<TextBlock>(dialog,"detail").Text.Contains("解除后按普通"),"单集指定可见，整部及其他集保持普通");
                episodeNumber.Text="3";
                Check(save.IsEnabled&&!remove.IsEnabled&&assigned.IsEnabled&&assigned.Items.Count==2,
                    "切换未指定集不得撤销其他集，已有名单可直达");
                await Apply(save);
                Check(episodeNumber.Text=="3"&&assigned.SelectedIndex==2&&remove.IsEnabled&&db.EpisodePostingModes(99).Length==2,
                    "连续指定两集，刷新仍停在刚保存的第 3 集");
                await Apply(remove);
                Check(episodeNumber.Text=="3"&&!remove.IsEnabled&&db.EpisodePostingModes(99).Single().Episode==2,
                    "解除第 3 集后不跳到第 2 集，防止重复点击误清其余集");
                assigned.SelectedIndex=1;
                Check(episodeNumber.Text=="2"&&remove.IsEnabled&&!save.IsEnabled,"从指定名单直达本集，未修改前禁用保存");
                await Apply(remove);
                Check(db.EpisodePostingModes(99).Length==0&&db.Shows().Single().Upload&&ModeIs("普通"),
                    "解除单集回普通，不关闭投稿");
                seriesScope.IsChecked=true;
                Check(save.IsEnabled&&!remove.IsEnabled&&remove.Content as string=="移出分 P 名单","切回整部显示对应操作");
                Login(new(100,"另一账号"));
                await Apply(save);
                Check(db.SeriesSplitSettings(99).Length==0&&db.SeriesSplitSettings(100).Length==0,"账号变更后旧界面不能越权保存");
                Login(owner);
                using(var transfer=new CancellationTokenSource()){
                    Set(pane,"running",transfer);
                    await Apply(save);
                    Check(!transfer.IsCancellationRequested&&db.SeriesSplitSettings(99).Length==0,"忙碌时拒绝变更，不取消在途任务");
                    Set(pane,"running",null);
                }
                await Apply(save);
                Check(db.SeriesSplitSettings(99).Single().Recipe==EpisodeSplit.DefaultSeries&&remove.IsEnabled&&ModeIs("分 P"),
                    "点击加入分 P 名单保存默认设置并同步点亮追番页，支持一键移出");
                Read<TextBox>(editor,"minutes").Text="3";
                Read<TextBox>(editor,"seconds").Text="12";
                Read<TextBox>(editor,"jitter").Text="8";
                editor.SetEndings([new(2,AutoTailKind.Second)]);
                await Apply(save);
                var saved=db.SeriesSplitSettings(99).Single().Recipe;
                Check(saved is {TargetSeconds:192,JitterSeconds:8,NoTail:true}&&saved.TailFor(2).Tail==AutoTailKind.Second,
                    "保存自定分段和逐 P 片尾");
                episodeScope.IsChecked=true;
                episodeNumber.Text="2";
                Check(editor.TryRead(out var same,out _)&&same==saved&&save.IsEnabled,"单集编辑器默认沿用整部自定方案");
                Read<TextBox>(editor,"minutes").Text="4";
                await Apply(save);
                Check(db.EpisodePostingModes(99).Single().Recipe.Minutes==4&&
                    Read<TextBlock>(dialog,"detail").Text.Contains("解除后仍按整部")&&db.SeriesSplitSettings(99).Single().Recipe==saved,
                    "单集可覆盖不同配方，撤销前解释原有整部影响");
                await Apply(remove);
                Check(db.EpisodePostingModes(99).Length==0&&db.SeriesSplitSettings(99).Single().Recipe==saved&&ModeIs("分 P"),
                    "解除单集指定不撤销整部授权");
                seriesScope.IsChecked=true;
                using(var sql=new SqliteConnection("Data Source="+RuntimePaths.Database)){
                    sql.Open();
                    using var command=sql.CreateCommand();
                    command.CommandText="""
                        INSERT INTO native_series_split_policy
                        SELECT uid,72,show_id,subject,enabled,recipe,$token FROM native_series_split_policy
                        WHERE uid=99 AND season=71
                        """;
                    command.Parameters.AddWithValue("$token",Guid.NewGuid().ToString("N"));
                    command.ExecuteNonQuery();
                }
                var history=new SeriesSplitWindow(pane,show);
                try{
                    var list=Read<DataGrid>(history,"list");
                    Check(list.Items.Count==2&&list.SelectedItem is SeriesSplitRow {Collection:71,Bound:true},
                        "同节目历史绑定与现行栏目分别列出，默认选中当前栏目");
                    list.SelectedItem=list.Items.Cast<SeriesSplitRow>().Single(r=>r.Collection==72);
                    Check(!Read<Button>(history,"save").IsEnabled,"历史栏目不允许重设方案");
                    Click(Read<Button>(history,"remove"));
                    for(int i=0;i<300&&Read<bool>(history,"busy");i++)await Task.Delay(20);
                    Check(db.SeriesSplitSettings(99).Single().Collection==71,"单独移出历史绑定不影响当前栏目");
                }finally{history.Close();}
                await Apply(remove);
                Check(db.SeriesSplitSettings(99).Length==0&&db.Shows().Single().Upload&&ModeIs("普通")&&
                    editor.TryRead(out var preset,out _)&&preset==saved,"移出即时生效，保留投稿开关和最后预设");
                db.SetPermission(show,"upload",false);
                db.NativeSeriesHolds(99);
                var hold=new NativeSeriesHold(99,71,show,401,"星港","测试整部停投",DateTimeOffset.UtcNow,0);
                using(var sql=new SqliteConnection("Data Source="+RuntimePaths.Database)){
                    sql.Open();
                    using var command=sql.CreateCommand();
                    command.CommandText="INSERT INTO native_series_holds VALUES(99,71,'seriesfixture',1,0,$record)";
                    command.Parameters.AddWithValue("$record",JsonSerializer.Serialize(hold));
                    command.ExecuteNonQuery();
                }
                var watch=db.BangumiWatchlist().Single(x=>x.Show==show);
                var heldWindow=new SeriesSplitWindow(pane,show);
                try{
                    var heldSave=Read<Button>(heldWindow,"save");
                    Check(heldSave.IsEnabled&&heldSave.Content as string=="恢复整部分 P"&&
                        Read<EpisodeSplitEditor>(heldWindow,"editor").TryRead(out var heldPreset,out _)&&heldPreset==saved,
                        "停投后可从名单恢复整部，预填上次自定义分段与片尾");
                }finally{heldWindow.Close();}
                int confirms=0;
                var notice=await pane.ResumeWatchSeries(watch,prompt=>{
                    confirms++;
                    Check(prompt.Contains("模拟昵称")&&prompt.Contains("星港")&&prompt.Contains("±8")&&prompt.Contains("今后"),
                        "追番整部恢复一步展示账号、节目、未来集和上次预设");
                    return false;
                });
                Check(confirms==1&&notice.Contains("取消")&&!db.Shows().Single().Upload&&db.NativeSeriesHolds(99).Contains(hold),
                    "拒绝确认保留整部停投，不能绕过原恢复路径");
                try{
                    await pane.ResumeWatchSeries(watch,_=>{Login(new(100,"另一账号"));return true;});
                    throw new Exception("确认期间切换账号仍允许整部恢复");
                }catch(InvalidDataException){}finally{Login(owner);}
                Check(!db.Shows().Single().Upload&&db.NativeSeriesHolds(99).Contains(hold)&&db.SeriesSplitSettings(100).Length==0,
                    "确认期间切换账号不恢复停投，不为新账号创建分 P 方案");
                panel.Reload();host.UpdateLayout();
                var box=Visuals<CheckBox>(grid.Columns[2].GetCellContent(grid.Items[0])).Single();
                box.IsChecked=true;box.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent,box));
                for(int i=0;i<300&&Read<bool>(panel,"changingSeries");i++)await Task.Delay(20);
                Check(prompts.Count==1&&db.Shows().Single().Upload&&db.NativeSeriesHolds(99).Length==0&&
                    db.SeriesSplitSettings(99).Single().Recipe==saved&&ModeIs("分 P"),"直接开投稿一次确认恢复未来集并保留上次自定义方案");
                db.SetPermission(show,"upload",false);
                var disabled=new SeriesSplitWindow(pane,show);
                try{
                    var disabledRemove=Read<Button>(disabled,"remove");
                    Check(disabledRemove.IsEnabled&&!Read<Button>(disabled,"save").IsEnabled,"已关闭投稿的作品仍可移出名单，不能新增授权");
                    Click(disabledRemove);
                    for(int i=0;i<300&&Read<bool>(disabled,"busy");i++)await Task.Delay(20);
                    Check(db.SeriesSplitSettings(99).Length==0&&!db.Shows().Single().Upload,"移出旧方案不重新打开投稿");
                }finally{disabled.Close();}
                Check(ModeIs("关闭"),"关闭时即使有预设也只显示已关闭");
                await CheckPostingCell(740);
                accept=false;
                await Choose("Off","Split");
                Check(ModeIs("关闭")&&!db.Shows().Single().Upload&&db.SeriesSplitSettings(99).Length==0,
                    "菜单取消保留关闭状态");
                accept=true;
                using(var transfer=new CancellationTokenSource()){
                    Set(pane,"running",transfer);
                    await Choose("Off","Split");
                    Check(ModeIs("关闭")&&!transfer.IsCancellationRequested&&Read<TextBlock>(panel,"status").Text.Contains("等本项完成"),
                        "在途不取消、不记入虚假生效状态，显示等待反馈");
                    Set(pane,"running",null);
                }
                await Choose("Off","Split");
                Check(ModeIs("分 P")&&db.Shows().Single().Upload&&db.SeriesSplitSettings(99).Single().Recipe==saved,
                    "从关闭直接开启分 P 并恢复本节目上次设置");
                await CheckPostingCell(1320);
                await Choose("Split","Normal");
                Check(ModeIs("普通")&&db.Shows().Single().Upload&&db.SeriesSplitSettings(99).Length==0,
                    "普通投稿互斥移出分 P，不关闭投稿");
                await Choose("Normal","Off");
                Check(ModeIs("关闭")&&!db.Shows().Single().Upload,"菜单关闭不清除追踪下载");
                db.UpsertLibraryShow("newfixture","新星","新星",[],"");
                db.SaveBangumiCalendar([new(401,"星港","星港",3,2026),new(402,"新星","新星",4,2026)]);
                db.BindBangumi("newfixture",402);
                foreach(var key in new[]{"tracking","download"})db.SetPermission("newfixture",key,true);
                panel.Reload();
                Read<TextBox>(panel,"query").Text="#402";
                await Choose("Off","Split");
                Check(ModeIs("分 P")&&db.SeriesSplitSettings(99).Single() is {Show:"newfixture",Collection:0,
                    Recipe:{TargetSeconds:120,JitterSeconds:5,NoTail:true}},"未建合集新番一步开启默认不拼接分 P");
                await Choose("Split","Normal");
                Check(ModeIs("普通")&&db.SeriesSplitSettings(99).Length==0,"新番首次建合集前也能切回普通");
                var final=hold with{Final=true,ThroughSeq=42,Reason="第 2、5、9 话分 P 档位全部用尽，整部最终停投。追踪、下载和投稿已关闭。"};
                using(var sql=new SqliteConnection("Data Source="+RuntimePaths.Database)){
                    sql.Open();
                    using var command=sql.CreateCommand();
                    command.CommandText="""
                        UPDATE shows SET tracking=0,download=0,upload=0 WHERE id='seriesfixture';
                        UPDATE native_series_holds SET record=$record,active=1 WHERE uid=99 AND season=71 AND show_id='seriesfixture';
                        """;
                    command.Parameters.AddWithValue("$record",JsonSerializer.Serialize(final));
                    Check(command.ExecuteNonQuery()==2,"设置隔离的整部最终停投");
                }
                var finalWindow=new SeriesSplitWindow(pane,show);
                try{
                    Check(Read<DataGrid>(finalWindow,"list").SelectedItem is SeriesSplitRow {Mode:"最终停投"}&&
                        !Read<Button>(finalWindow,"save").IsEnabled&&Read<TextBlock>(finalWindow,"detail").Text.Contains("停投与恢复"),
                        "分 P 名单可识别最终停投，不把关闭开关当成可恢复");
                }finally{finalWindow.Close();}
                typeof(CreatorWorkspace).GetMethod("RefreshPostingHolds",Flags)!.Invoke(pane,[db,99L]);
                var finalTab=Read<Button>(pane,"showFinalHolds");
                Check(finalTab.Visibility==Visibility.Visible&&finalTab.Content.ToString()!.Contains("1"),"最终停投入口显示当前账号整部计数");
                Click(finalTab);
                var finalList=Read<DataGrid>(pane,"holdTable");
                Check(finalList.Items.Count==1&&finalList.SelectedItem is PostingHold {FinalStop:true}&&
                    Read<TextBlock>(pane,"holdMessage").Text.Contains("2、5、9")&&
                    Read<Button>(pane,"releaseFinalHold") is {Visibility:Visibility.Visible,IsEnabled:true}&&
                    Read<Button>(pane,"chooseSingleHold").Visibility==Visibility.Collapsed&&
                    Read<Button>(pane,"resumeHold").Visibility==Visibility.Collapsed&&
                    Read<EpisodeSplitEditor>(pane,"holdSplit").Visibility==Visibility.Collapsed,
                    "筛选最终名单后显示原因，单集与旧恢复入口收起");
                var cancellation=await pane.ReleaseSelectedFinalHold(prompt=>{
                    Check(prompt.Contains("模拟昵称")&&prompt.Contains("星港")&&prompt.Contains("2、5、9")&&
                        prompt.Contains("追踪、下载和投稿仍关闭")&&prompt.Contains("不授权重投"),"仅解除最终停投的二次确认说明影响范围");
                    return false;
                });
                Check(cancellation.Contains("取消")&&db.FinalSeriesBlocked(99,show,401,71),"取消确认不更改开关和最终名单");
                try{
                    await pane.ReleaseSelectedFinalHold(_=>{Login(new(100,"另一账号"));return true;});
                    throw new Exception("确认过程中账号变化却解除最终停投");
                }catch(InvalidDataException){}finally{Login(owner);}
                Check(db.FinalSeriesBlocked(99,show,401,71),"确认期间切换账号不得使用旧证据");
                var released=await pane.ReleaseSelectedFinalHold(_=>true);
                Check(released.Contains("仍关闭")&&!db.HasSeriesStop(99,71)&&
                    db.Shows().Single(s=>s.Id==show) is {Tracking:false,Download:false,Upload:false}&&
                    finalTab.Visibility==Visibility.Collapsed&&finalList.Items.Count==0&&
                    Read<ComboBox>(pane,"holdFilter").SelectedIndex==0,"成功解除只刷新名单，三个开关必须单独重开");
                Check(fake.Requests==0&&db.NativePosts(99).Length==0&&db.Control().Intent=="stopped","仅离线界面设置，无平台请求、投稿或启动");
            }finally{host.Close();dialog.Close();pane.EndSession();}
        }finally{RuntimePaths.TestDirectory=root;}
    }
}
