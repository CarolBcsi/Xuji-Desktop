using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Data.Sqlite;
using Xuji.Core;
using Xuji.Desktop;

// Off-screen, real WPF controls with local synthetic inventory and a transport
// that rejects even read requests. No installed workspace or live pipe is used.
static partial class Program {
    const BindingFlags Flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
    static T Get<T>(object item,string key)=>(T)item.GetType().GetField(key,Flags)!.GetValue(item)!;
    static void Field(object item,string key,object value)=>item.GetType().GetField(key,Flags)!.SetValue(item,value);
    static void Property(object item,string key,object value)=>item.GetType().GetProperty(key,Flags)!.SetValue(item,value);
    static void Invoke(object item,string key,params object[] args)=>item.GetType().GetMethod(key,Flags)!.Invoke(item,args);
    static void Click(Button item)=>item.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,item));
    static void Require(bool test,string error){if(!test)throw new Exception(error);}
    sealed class Remote:HttpMessageHandler {
        public int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancellationToken){
            Calls++;
            throw new InvalidOperationException("Fixture must not contact the account");
        }
    }
    static IEnumerable<T> Find<T>(DependencyObject root) where T:DependencyObject{
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++){
            var item=VisualTreeHelper.GetChild(root,i);
            if(item is UIElement {Visibility:not Visibility.Visible})continue;
            if(item is T target)yield return target;
            foreach(var nested in Find<T>(item))yield return nested;
        }
    }
    [STAThread] static int Main(string[] args){
        bool dialogs=args is [_, "--dialogs"];
        bool queueOnly=args is [_, "--queue"];
        if(!dialogs&&!queueOnly&&args.Length!=1)return 2;
        var destination=Directory.CreateDirectory(args[0]).FullName;
        var work=Directory.CreateTempSubdirectory("Xuji-CreatorLayout-");
        RuntimePaths.TestDirectory=work.FullName;
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        app.Resources.MergedDictionaries.Add(new ResourceDictionary{
            Source=new Uri("/Xuji.Desktop;component/WorkspaceTheme.xaml",UriKind.Relative)});
        app.Startup+=async(_,_)=>{
            try{if(dialogs)await Dialogs(destination);else await Inspect(destination,queueOnly);app.Shutdown(0);}
            catch(Exception e){Console.Error.WriteLine(e);app.Shutdown(1);}
        };
        try{return app.Run();}
        finally{
            SqliteConnection.ClearAllPools();
            if(work.Parent!.FullName==Path.TrimEndingDirectorySeparator(Path.GetTempPath())&&work.Name.StartsWith("Xuji-CreatorLayout-"))
                work.Delete(true);
        }
    }
    static async Task Inspect(string destination,bool queueOnly=false){
        using var db=new Store(RuntimePaths.Database);
        Require(!CreatorProfile.Exists&&db.Control().Intent=="stopped","Fixture is not isolated");
        using var service=new Remote();
        using var creator=new NativeCreator(service,service);
        var host=new MainWindow{ShowActivated=false,ShowInTaskbar=false,Opacity=0,WindowStyle=WindowStyle.None,
            ResizeMode=ResizeMode.NoResize,WindowStartupLocation=WindowStartupLocation.Manual,Left=-12000,Top=-12000};
        host.ShowCreator();
        host.Show();
        var panel=(CreatorWorkspace)host.StudioHost.Content;
        var tabs=Get<TabControl>(panel,"tabs");
        var queue=Get<AutoQueuePanel>(panel,"queue");
        var batch=Get<CreatorBatchPostPanel>(panel,"batchPost");
        string[] names=["星港 第二季","寻找雨后的蓝色邮局与春天的第一封来信","北风与旅行者 第三季"];
        const long uid=99;
        const string receiptOnly="你好，我是受心上人所托来做恋爱药的魔女。";
        if(queueOnly)names=[..names,receiptOnly];
        var videos=new List<DirectoryVideo>();
        var seasons=new List<DirectorySeason>();
        var details=Get<Dictionary<long,NativeDetail>>(creator,"details");
        for(int i=0;i<names.Length;i++){
            var name=names[i];
            int season=i==3?9400101:9400010+i;
            var entry=new BangumiEntry(801+i,name,name,3,2026);
            db.SaveBangumiCalendar([entry]);
            var key=db.TrackBangumi(entry);
            db.UpsertLibraryShow(key,name,name,[],season.ToString());
            foreach(string permission in new[]{"tracking","download","upload"})db.SetPermission(key,permission,true);
            var members=new List<long>();
            for(int e=1;e<=10;e++){
                int aid=30101+100*i+e;
                var title=$"第{e}话【{name}】【简中字幕】";
                int state=e switch{9=>-4,10=>-2,_=>0};
                string reason=e switch{9=>"已锁定",10=>"审核退回",_=>"开放浏览"};
                var video=new DirectoryVideo(aid,"BV"+aid.ToString("D10"),title,state,reason);
                videos.Add(video);
                details[aid]=new(aid,video.Bvid,title,state,reason,"",27,"动画",1,1487,null,null,null,1,154,8,"隔离测试稿件");
                if(e<=7)members.Add(aid);
                var post=new NativePost(uid,season,e,title,aid.ToString("X64"),0,"","传输中",DateTimeOffset.UtcNow);
                db.ClaimPost(post);
                var sent=db.AdvancePost(post,"提交待核");
                var accepted=db.AdvancePost(sent,"已受理",aid,video.Bvid);
                if(e<=7)db.AdvancePost(accepted,"已公开入集并核序");
            }
            if(i==0)members.Reverse();
            seasons.Add(new(season,name+" 周六更新",0,members.Count,members.ToArray(),true));
        }
        var data=new CreatorDirectory(DateTimeOffset.UtcNow,videos.ToArray(),seasons.ToArray(),1);
        var owner=new NativeIdentity(uid,"隔离验收账号");
        Property(creator,"Account",owner);
        Property(creator,"Directory",data);
        var category=new NativeCategory(27,"动画","综合动画",127);
        Property(creator,"Categories",new[]{category});
        var dropdown=Get<ComboBox>(panel,"tid");
        dropdown.ItemsSource=creator.Categories;dropdown.SelectedItem=category;
        await queue.UseDirectory(data,uid);
        Field(panel,"client",creator);
        Get<TextBlock>(panel,"account").Text=owner.Name;
        host.StudioAccount.Content=owner.Name;
        host.StudioBadge.Text="已登录";
        db.ObserveReviews(uid,data);
        Invoke(panel,"ShowData");Invoke(panel,"UpdateReviews",db,uid);Invoke(panel,"UpdateJournal");
        await panel.RepairPlanAsync(uid,data,CancellationToken.None);
        var items=Enumerable.Range(0,15).Select(index=>{
            int i=index/5,e=15-index%5;
            string title=$"第{e}话【{names[i]}】【简中字幕】";
            return new CreatorQueueItem(index,(9400010+i).ToString(),names[i],e,title,title+".mp4","done","pending",
                false,false,false,false,null,true);
        }).ToArray();
        var pick=new CreatorPick(items[0],"常规上传",13,new()){Choices=items[..13],ParkedChoices=items[13..]};
        if(queueOnly){
            var entry=db.Shows().Single(s=>s.Season=="9400012");
            NativePlannedEpisode Scheduled(int ep,string state,string stage,string reason)=>new(
                entry.Season,entry.Id,803,3,entry.Site,ep,$"第{ep}话【{entry.Site}】",state,stage,reason);
            Property(queue,"NativePlan",queue.NativePlan! with{Schedule=[
                Scheduled(16,"waitingDownload","待补查来源","未找到本集原片，等待可用的同季来源。"),
                Scheduled(17,"metadataWait","等待播出","本集尚未到已确认的播出日期。"),
                Scheduled(18,"blocked","单集停投","本集位于停投名单，其他集不受影响。")]});
        }
        Invoke(queue,"ShowFullPlan",new CreatorQueueIndex(items),pick);Invoke(queue,"ShowManualQueue",pick);
        Property(queue,"Current",items[0]);
        if(queueOnly){
            Invoke(queue,"ShowChoices",pick,false);
            queue.PublishWorkflowSnapshot();
        }
        Get<TextBlock>(panel,"pick").Text=items[0].Title;
        Get<TextBlock>(panel,"status").Text="已核对 30 份稿件与 3 个合集。";
        Get<TextBlock>(queue,"summary").Text=$"完整计划 {Get<DataGrid>(queue,"planRows").Items.Count} 集 · 可上传 {Get<DataGrid>(queue,"uploadRows").Items.Count} 集 · 已移出 {Get<DataGrid>(queue,"parkedRows").Items.Count} 集";
        Get<TextBlock>(queue,"basis").Text="常规顺序 · 同番最新集优先";
        Get<TextBlock>(panel,"categoryHint").Text="已核对当前账号可用分区。";
        Invoke(panel,"Controls");
        Invoke(host,"RefreshVisible");
        PostingHold[] holds=[new("test1",names[0],9400010,0,0,"三个不同集停投，整部暂停上传"),
            new("test1",names[0],9400010,3,4,"单集经过三次审核未通过"),
            new("test2",names[1],9400011,8,5,"需更换原片"){SeriesEnabled=true}];
        Invoke(panel,"SetPostingHolds",uid,holds);
        var root=(FrameworkElement)host.Content;
        var report=new List<string>();
        var pages=new List<string>();
        string prefix="";
        async Task Settle(){
            await host.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
            host.UpdateLayout();
        }
        async Task Capture(string suffix){
            await Settle();
            Require(tabs.ActualHeight>=200&&panel.ActualWidth>580,"Workspace too small");
            var canvas=new RenderTargetBitmap((int)Math.Round(root.ActualWidth),(int)Math.Round(root.ActualHeight),96,96,PixelFormats.Pbgra32);
            canvas.Render(root);
            var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(canvas));
            using var file=File.Create(Path.Combine(destination,prefix+"-"+suffix+".png"));
            png.Save(file);
            string Table(DataGrid g)=>$"{g.Name}/{g.Items.Count} {(int)g.ActualWidth}×{(int)g.ActualHeight}";
            var grids=Find<DataGrid>(panel).Where(g=>g.IsVisible).Select(Table);
            var line=$"{prefix}-{suffix} · workspace {panel.ActualWidth:F0}×{panel.ActualHeight:F0} · tabs {tabs.ActualHeight:F0} · {string.Join(" · ",grids)}";
            pages.Add(suffix);
            Console.WriteLine(line);report.Add(line);
        }
        try{
            foreach(var (label,width,height) in new[]{("narrow",900,600),("normal",1240,810),("maximized",1707,1019),("fullscreen",1707,1067)}){
                prefix=label;host.Width=width;host.Height=height;pages.Clear();
                await Settle();
                foreach(var page in Enumerable.Range(0,queueOnly?1:tabs.Items.Count)){
                    tabs.SelectedIndex=page;
                    await Settle();
                    Require(((FrameworkElement)((TabItem)tabs.Items[page]).Content).IsVisible,"Page not available "+page);
                    if(page==0){
                        Get<Expander>(panel,"loginOptions").IsExpanded=false;
                        Click(Get<Button>(queue,"orderTab"));
                        Get<Border>(panel,"loginCard").BringIntoView();
                        await Capture("00-post");
                        var upload=Get<DataGrid>(queue,"uploadRows");
                        upload.SelectedIndex=2;
                        Get<StackPanel>(queue,"manualQueuePanel").BringIntoView();
                        await Capture("00-order");
                        if(queueOnly)Require(Get<Button>(queue,"setPostingTarget").IsVisible&&
                            Get<TextBlock>(queue,"rowInfo").Text.Contains("正在查看")&&
                            Get<TextBlock>(queue,"rowInfo").Text.Contains(items[2].Title)&&
                            queue.Current==items[0],"选中不同作品时只展示切换入口，不修改投稿目标");
                        Require(upload.Items.Count==13&&upload.Columns.Count==4&&Equals(upload.Columns[0].Header,"顺位")&&upload.Columns[1].ActualWidth>=90&&Get<Button>(queue,"moveUp").IsEnabled,
                            "Unreadable or disabled upload order");
                        var parked=Get<DataGrid>(queue,"parkedRows");
                        Click(Get<Button>(queue,"parkedTab"));parked.SelectedIndex=0;
                        await Capture("00-removed");
                        Require(!Get<Button>(queue,"setPostingTarget").IsVisible,"移出行不能切换投稿目标");
                        Require(parked.IsVisible&&parked.Items.Count==2&&parked.Columns.Count==3&&Equals(parked.Columns[0].Header,"作品")&&Get<Button>(queue,"restoreToQueue").IsEnabled,
                            "Cannot restore a parked task");
                        var plan=Get<DataGrid>(queue,"planRows");
                        Click(Get<Button>(queue,"planTab"));plan.SelectedIndex=0;
                        if(queueOnly){
                            string ReadRow(object row,string property)=>row.GetType().GetProperty(property)?.GetValue(row)?.ToString()??"";
                            var expected=plan.Items.Cast<object>().Where(r=>ReadRow(r,"Collection")=="9400101").ToArray();
                            Require(expected.Length==10&&expected.All(r=>ReadRow(r,"Show")==receiptOnly),
                                "只有回执且无待上传项时，作品列仍须显示番名 "+string.Join(",",expected.Select(r=>ReadRow(r,"Show"))));
                            Require(plan.Items.Cast<object>().All(r=>!long.TryParse(ReadRow(r,"Show"),out _)),
                                "作品列出现纯数字合集号");
                            int allBefore=plan.Items.Count,totalBefore=queue.WorkflowSnapshot.TotalCount;
                            var find=Get<TextBox>(queue,"findPlan");
                            var mode=Get<ComboBox>(queue,"planScope");
                            find.Text="恋爱药";
                            Require(plan.Items.Count==10,"按片名搜索遗漏仅有回执的集");
                            mode.SelectedIndex=7;
                            Require(plan.Items.Count==7&&plan.Items.Cast<object>().All(r=>ReadRow(r,"DisplayState")=="已核序"),
                                "完成筛选误把待入集、锁定或退回当完成");
                            Require(queue.WorkflowSnapshot.TotalCount==totalBefore,"搜索改变了真实队列");
                            find.Text="不会匹配的内容";
                            Require(plan.Items.Count==0&&Get<TextBlock>(queue,"planResult").Text.Contains("没有匹配"),"无结果缺少反馈");
                            mode.SelectedIndex=0;find.Clear();
                            Require(plan.Items.Count==allBefore,"清空筛选未恢复全量计划");
                            var first=expected.First(r=>ReadRow(r,"Episode")=="1");
                            Require(ReadRow(first,"Reason").Contains("顺序")&&ReadRow(first,"Reason").Contains("合集"),"回执行丢失入集或排序结果");
                            plan.SelectedItem=first;plan.ScrollIntoView(first);
                            await Settle();
                            Require(Get<TextBlock>(queue,"rowInfo").Text.Contains(receiptOnly)&&
                                Get<TextBlock>(queue,"rowInfo").Text.Contains("合集 9400101")&&
                                !Get<Button>(queue,"setPostingTarget").IsVisible,"回执详情需要完整番名、合集编号，禁用重新选稿");
                        }
                        await Capture("00-plan");
                        Require(plan.IsVisible&&plan.Items.Count>=15&&plan.Columns.Count==4&&Equals(plan.Columns[0].Header,"作品")&&plan.Columns[0].ActualWidth>=76&&
                            !string.IsNullOrWhiteSpace(Get<TextBlock>(queue,"rowInfo").Text),"Cannot read plan row details");
                        if(queueOnly){
                            var review=db.NativeReviews(uid).Single(r=>r.Collection==9400012&&r.Episode==10);
                            async Task FocusStage(int episode,string expected,string key){
                                var item=plan.Items.Cast<object>().Single(row=>
                                    row.GetType().GetProperty("Collection")!.GetValue(row) as string=="9400012"&&
                                    row.GetType().GetProperty("Episode")!.GetValue(row) is int n&&n==episode);
                                plan.SelectedItem=item;
                                plan.ScrollIntoView(item);
                                Get<StackPanel>(queue,"manualQueuePanel").BringIntoView();
                                await Settle();
                                var info=Get<TextBlock>(queue,"rowInfo");
                                Require(info.Text.Contains(expected)&&
                                    item.GetType().GetProperty("DisplayState")!.GetValue(item) as string==expected,
                                    "编辑/订阅状态列或详情不一致 "+info.Text);
                                var capture=queue.WorkflowSnapshot;
                                var allPages=new List<CreatorQueueWorkflowItem>(capture.Items);
                                while(capture.ItemsHaveMore){
                                    capture=queue.GetWorkflowSnapshot(allPages.Count,CreatorQueueWorkflowSnapshot.MaxPageSize,0,1);
                                    allPages.AddRange(capture.Items);
                                }
                                var mcp=allPages.Single(r=>r.Collection=="9400012"&&r.Episode==episode);
                                Require(mcp.Stage==expected&&mcp.ControlKey==null,"页面与队列快照不一致");
                                Require(!Find<ScrollViewer>(plan).Any(v=>v.ComputedHorizontalScrollBarVisibility==Visibility.Visible),
                                    "完整计划出现多余横向滚动条");
                                await Capture("00-"+key);
                            }
                            queue.SetEditActivity(review,"transmitting");
                            await FocusStage(10,"编辑传输中","edit");
                            queue.SetEditActivity(review,"waitingCommit");
                            await FocusStage(10,"编辑待提交","edit-wait");
                            queue.EndEditActivity(review);
                            await FocusStage(17,"等待播出","schedule");
                        }
                        Click(Get<Button>(queue,"orderTab"));
                        Get<Expander>(panel,"loginOptions").IsExpanded=true;
                        Get<Border>(panel,"loginCard").BringIntoView();
                        await Capture("00-account");
                        Get<Expander>(panel,"loginOptions").IsExpanded=false;
                    }else if(page==1){
                        var library=Get<NativeArchivePanel>(panel,"library");
                        library.Browse(false,"全部状态");
                        await Capture("01-archives");library.Browse(true,"全部状态");await Capture("01-seasons");
                    }else if(page==3){
                        var nav=Find<TabControl>(panel).Single(x=>x.Name=="RepairViews");
                        nav.SelectedIndex=0;await Capture("03-repairs");nav.SelectedIndex=1;await Capture("03-local");
                        Require(Find<DataGrid>(panel).Single(x=>x.Name=="RepairPlanRows").Items.Count>0,"No repair fixtures");
                    }else if(page==4){
                        var audit=Find<Expander>(panel).Single(x=>x.Header?.ToString()?.Contains("入集查漏")==true);
                        var journal=Get<DataGrid>(panel,"journal");
                        var auditRows=Get<DataGrid>(panel,"membershipAuditGrid");
                        var auditSearch=Get<TextBox>(panel,"membershipAuditQuery");
                        var back=Get<Button>(panel,"membershipAuditBack");
                        void CheckTable(DataGrid table){
                            Require(table.ActualHeight>=165,"Too few visible rows in "+table.Name+" "+table.ActualHeight);
                            Require(!Find<ScrollViewer>(table).Any(v=>v.ComputedHorizontalScrollBarVisibility==Visibility.Visible),
                                "Redundant horizontal scrollbar in "+table.Name);
                            var used=table.Columns.Where(c=>c.Visibility==Visibility.Visible).Sum(c=>c.ActualWidth);
                            Require(used<=table.ActualWidth+1,"Data columns clipped in "+table.Name+" "+used+" vs "+table.ActualWidth);
                        }
                        void CheckAudit(){
                            Require(auditRows.IsVisible&&auditSearch.IsVisible&&back.IsVisible&&auditRows.Items.Count==30,
                                "Audit controls or rows unavailable");
                            CheckTable(auditRows);
                            if(journal.IsVisible){
                                Require(width>900,"Narrow screen should display only one table");
                                CheckTable(journal);
                            }else Require(back.Content?.ToString()=="返回投稿回执"&&!Get<TextBox>(panel,"journalQuery").IsVisible&&
                                !Get<TextBlock>(panel,"journalDetail").IsVisible,"Single-table mode leaked receipt controls");
                        }
                        journal.SelectedIndex=0;
                        audit.IsExpanded=false;await Capture("04-receipts");CheckTable(journal);
                        audit.IsExpanded=true;auditRows.SelectedIndex=0;await Capture("04-audit");CheckAudit();
                        Field(panel,"autoState","held");Invoke(panel,"UpdateFlowStrip");
                        await Capture("04-audit-active");CheckAudit();
                        auditSearch.Text="星港 BV0000030109";await Settle();
                        Require(auditRows.Items.Count==1&&journal.Items.Count==30,"Audit search changed the receipts or failed to filter");
                        auditSearch.Clear();Click(back);await Settle();
                        Require(!audit.IsExpanded&&journal.IsVisible&&journal.SelectedIndex==0&&!auditRows.IsVisible,
                            "Back button should restore the user's receipt selection");
                        Field(panel,"autoState","idle");Invoke(panel,"UpdateFlowStrip");
                        audit.IsExpanded=false;
                    }else if(page==5){
                        Click(Get<Button>(panel,"reviewRecords"));await Capture("05-review");
                        panel.OpenPostingHolds();Get<DataGrid>(panel,"holdTable").SelectedIndex=0;
                        var split=Get<EpisodeSplitEditor>(panel,"holdSplit");
                        Get<ComboBox>(split,"mode").SelectedIndex=1;
                        await Capture("05-holds");
                        var removed=new PostingHold("test2",names[1],9400011,12,515,"原稿已移除，可核对替换原片"){
                            Review=new(uid,9400011,12,515,"BV0000000515",$"第12话【{names[1]}】【简中字幕】",
                                0,false,NativeReview.First,NativeReview.ConfirmedRemoval)};
                        var holdTable=Get<DataGrid>(panel,"holdTable");
                        var resume=Get<Button>(panel,"resumeHold");
                        Invoke(panel,"SetPostingHolds",uid,new PostingHold[]{removed with{Reason="投稿已关闭，原稿已移除"}});
                        holdTable.SelectedIndex=0;
                        await Capture("05-removed-disabled");
                        Require(!resume.IsEnabled&&Get<TextBlock>(panel,"holdMessage").Text.Contains("投稿仍关闭"),
                            "Removed archive must not override a closed upload switch");
                        Invoke(panel,"SetPostingHolds",uid,new PostingHold[]{removed with{SeriesEnabled=true}});
                        holdTable.SelectedIndex=0;
                        await Settle();
                        Require(resume.IsEnabled&&resume.Content as string=="换源恢复","Missing explicit removed-source recovery");
                        Click(resume);
                        await Capture("05-removed-recovery");
                        Require(Get<Button>(panel,"confirmHold").IsVisible&&Get<TextBlock>(panel,"holdMessage").Text.Contains("保留旧回执"),
                            "Recovery must be confirmed and preserve the original receipt");
                        Click(Get<Button>(panel,"cancelHold"));
                        Invoke(panel,"SetPostingHolds",uid,holds);
                    }else if(page==7){
                        var old=Get<LegacyReceiptPanel>(panel,"olderReceipts");
                        var legacy=videos.Take(10).Select((v,i)=>new LegacyReceiptRow(v.Aid,v.Bvid,v.Title,names[0],i+1,9400010,
                            "公开","隔离历史目录","已核实",true,true,"旧成片缺失",[v.Title+".mp4"])).ToArray();
                        Field(old,"rows",legacy);Field(old,"summary","旧回执 10 条 · 编号和标题一致 10 条 · 身份和归属一致 10 条");
                        Invoke(old,"Filter");
                        await Capture("07");
                    }else if(page==10){
                        batch.SetItems(items[..13]);batch.SetState(true,false);
                        var mode=Get<ComboBox>(batch,"mode");
                        var rows=Get<DataGrid>(batch,"rows");
                        rows.UnselectAll();rows.SelectedIndex=1;
                        mode.SelectedIndex=0;await Capture("10-batch");
                        mode.SelectedIndex=1;await Capture("10-split");
                        mode.SelectedIndex=2;rows.SelectedItems.Add(rows.Items[2]);await Capture("10-combined");
                    }else await Capture(page.ToString("D2"));
                }
                Overview(destination,prefix,pages,width,height);
            }
            if(queueOnly){
                Require(service.Calls==0&&db.Control().Intent=="stopped","Unexpected requests or worker activity");
                File.WriteAllLines(Path.Combine(destination,"layout.txt"),report);
                Console.WriteLine($"PASS {report.Count} real WPF queue captures; {service.Calls} account requests");
                return;
            }
            // Reconcile a different season while the management page is hidden,
            // then verify both its lazy refresh and logout cleanup.
            tabs.SelectedIndex=2;await Settle();
            var map=Get<NativeMapPanel>(panel,"map");
            var exact=map.SelectedTarget??throw new Exception("No mapped episode for the native original lookup");
            var locate=Get<Func<CreatorEpisodeTarget,bool>>(map,"locateOriginal");
            var libraryForEpisode=Get<NativeArchivePanel>(panel,"library");
            Require(!locate(exact with{Post=exact.Post with{Aid=999}})&&tabs.SelectedIndex==2,
                "Unselected archive must not trigger a page change");
            Require(locate(exact)&&tabs.SelectedIndex==1&&libraryForEpisode.SelectedCodes(false).SequenceEqual([exact.Post.Bvid])&&
                libraryForEpisode.SelectedCodes(true).SequenceEqual([exact.Post.Aid.ToString()]),"Correct original archive was not selected");
            tabs.SelectedIndex=0;
            Invoke(creator,"ObserveMembers",data,uid,9400010L,seasons[0].Members.Reverse().ToArray());
            Invoke(panel,"RefreshMembershipViews",creator,owner);
            var deferred=Get<HashSet<int>>(panel,"dirtyViews");
            Require(deferred.Contains(8)&&deferred.Contains(9),"Hidden membership projections were lost");
            tabs.SelectedIndex=8;await Settle();
            var orders=Get<ExistingOrderPanel>(panel,"existingOrder");
            Require(!deferred.Contains(8)&&deferred.Contains(9)&&Get<DataGrid>(orders,"list").Items.Cast<ExistingOrderRow>()
                .Single(row=>row.Id==9400010).Status=="已升序","Readback did not refresh the selected page");
            Invoke(panel,"ReleaseViews");
            Require(!locate(exact),"Stale episode lookup survived account release");
            Require(deferred.Count==0&&Get<DataGrid>(Get<SeasonManagementPanel>(panel,"seasonManagement"),"seasons").Items.Count==0,
                "Hidden account rows survived a directory release");
            Require(service.Calls==0&&db.Control().Intent=="stopped","Unexpected requests or worker activity");
            File.WriteAllLines(Path.Combine(destination,"layout.txt"),report);
            Console.WriteLine($"PASS {report.Count} real WPF captures; {service.Calls} account requests");
        }finally{panel.EndSession();host.Close();}
    }
    static void Overview(string destination,string prefix,List<string> pages,int width,int height){
        const int cols=4,tile=386;
        int h=height*tile/width;
        var visual=new DrawingVisual();
        using(var paint=visual.RenderOpen()){
            for(int i=0;i<pages.Count;i++){
                var shot=new BitmapImage();
                shot.BeginInit();
                shot.UriSource=new Uri(Path.Combine(destination,prefix+"-"+pages[i]+".png"));
                shot.CacheOption=BitmapCacheOption.OnLoad;
                shot.CreateOptions=BitmapCreateOptions.IgnoreImageCache;
                shot.DecodePixelWidth=tile;
                shot.EndInit();
                paint.DrawImage(shot,new Rect(i%cols*(tile+4),i/cols*(h+4),tile,h));
            }
        }
        var canvas=new RenderTargetBitmap((tile+4)*cols,(h+4)*((pages.Count+cols-1)/cols),96,96,PixelFormats.Pbgra32);
        canvas.Render(visual);
        var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(canvas));
        using var file=File.Create(Path.Combine(destination,prefix+"-overview.png"));png.Save(file);
    }
}
