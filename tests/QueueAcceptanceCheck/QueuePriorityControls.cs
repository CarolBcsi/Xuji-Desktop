using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using Xuji.Core;
using Xuji.Desktop;

static partial class Program {
    static async Task PriorityControls(){
        var previous=RuntimePaths.TestDirectory;
        var home=Directory.CreateDirectory(Path.Combine(previous!,"优先操作")).FullName;
        RuntimePaths.TestDirectory=Directory.CreateDirectory(Path.Combine(home,"隔离库")).FullName;
        const long account=819;
        const string show="隔离队列",owner="prioritytest",collection="701";
        try{
            using var db=new Store(RuntimePaths.Database);
            MediaLibraryPaths.Save(db,MediaLibraryPaths.ReadForEdit(),new(Path.Combine(home,"原片"),Path.Combine(home,"成片")));
            db.UpsertLibraryShow(owner,show,show,[],collection);
            db.SaveBangumiCalendar([new(44661,show,show,1,2026)]);
            db.BindBangumi(owner,44661);
            foreach(var permission in new[]{"tracking","download","upload"})db.SetPermission(owner,permission,true);
            db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));
            db.ReorderManualUploadQueue(account,[(collection,7),(collection,8)]);
            var manual=db.ManualUploadQueue(account);
            db.StartDrill();
            var permit=NativeAutoSlot.Arm(db,account,null,true,DateTimeOffset.UtcNow,true);
            var data=new CreatorDirectory(DateTimeOffset.UtcNow,[],[new(701,show,0,0,[],true)],1);
            var panel=new AutoQueuePanel{ConfigurationLocked=true,Scope=permit};
            Set(panel,"uid",account);
            Set(panel,"directory",data);
            Set(panel,"workNames",WorkNames.Read(db,data));
            var upload=Read<DataGrid>(panel,"uploadRows");
            var plan=Read<DataGrid>(panel,"planRows");
            var bar=Read<DockPanel>(panel,"priorityBar");
            Button ButtonFor(string name)=>Read<Button>(panel,name);
            void Click(string name){
                var action=ButtonFor(name);
                if(!action.IsEnabled||action.Visibility!=Visibility.Visible)
                    throw new InvalidOperationException(name+" 不可用 "+action.ToolTip);
                action.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,action));
            }
            async Task Apply(string button){
                Click(button);
                for(int i=0;i<300&&Read<bool>(panel,"changingUploadPriority");i++)await Task.Delay(15);
                await Dispatcher.Yield(DispatcherPriority.ContextIdle);
                Check(!Read<bool>(panel,"changingUploadPriority"),"优先操作结束 "+button);
            }
            void Rows(bool omitEight=false){
                var a=Item(7);var b=Item(8);
                CreatorQueueItem[] ready=omitEight?[a]:[a,b];
                var pick=new CreatorPick(a,"新增",ready.Length,new()){Choices=ready};
                var index=new CreatorQueueIndex(ready);
                var native=new NativeQueuePlan(new(DateTimeOffset.UtcNow,index,new([],[])),[],2,0,1,[]){
                    Holds=[new(collection,owner,show,9,"原稿待复核","等待核验原稿","")],
                    Notices=[new(collection,owner,show,"等待元数据","等待重新读取条目")]
                };
                typeof(AutoQueuePanel).GetProperty("NativePlan",Flags)!.SetValue(panel,native);
                Set(panel,"manualSnapshot",db.ManualUploadQueue(account));
                Invoke(panel,"ShowFullPlan",index,pick);Invoke(panel,"ShowManualQueue",pick);
                panel.PublishWorkflowSnapshot();Invoke(panel,"UpdateQueueEditControls");
            }
            void Select(DataGrid grid,int episode)=>grid.SelectedItem=grid.Items.Cast<object>().Single(x=>Cell<int>(x,"Episode")==episode);
            Rows();panel.OpenOrdering();
            var series=ButtonFor("prioritySeries");
            var single=ButtonFor("priorityEpisode");
            var cancel=ButtonFor("priorityCancel");
            Check(!series.IsEnabled&&!single.IsEnabled&&!cancel.IsEnabled&&cancel.Visibility==Visibility.Collapsed,
                "未选中行不误操作，没有优先项时隐藏管理入口");
            Select(upload,8);
            Check(series.IsEnabled&&single.IsEnabled&&AutomationProperties.GetName(single).Contains("第 8 集"),
                "运行中上传顺序按选中集操作，辅助名称带集号");
            bar.Measure(new Size(296,double.PositiveInfinity));bar.Arrange(new Rect(0,0,296,bar.DesiredSize.Height));
            Check(bar.DesiredSize.Height<=76&&series.ActualWidth>=54&&single.ActualWidth>=54,
                "窄栏下按钮可读，操作区不挤占列表");
            Click("planTab");Select(plan,9);
            Check(series.IsEnabled&&!single.IsEnabled&&AutomationProperties.GetName(series).Contains(show),
                "完整计划的待复核行可选整部，不给该集临时投稿许可");
            Select(plan,0);
            Check(series.IsEnabled&&!single.IsEnabled,"没有集号的元数据行不被当成单集");
            Select(plan,9);Read<TextBox>(panel,"findPlan").Text="查无此集";
            Check(!series.IsEnabled&&!single.IsEnabled,"筛选隐藏原选择后不能误操作上一个合集");
            Read<TextBox>(panel,"findPlan").Clear();Select(plan,9);
            await Apply("prioritySeries");
            Check(panel.IsPriorityUpload(collection,0)&&!panel.IsPriorityUpload(collection,9)&&cancel.IsEnabled,
                "完整计划整部优先精确绑定合集，单集没有被重新授权");
            Rows();Click("orderTab");Select(upload,8);await Apply("priorityEpisode");
            Check(panel.IsPriorityUpload(collection,0)&&panel.IsPriorityUpload(collection,8)&&
                db.UploadPriorities(account).Targets.Select(x=>x.Episode).SequenceEqual([8,0]),
                "同一部的单集可再提前，整部优先仍保留");
            var list=PriorityList();
            DataGrid PriorityList(){
                Click("priorityCancel");
                return Read<DataGrid>(panel,"priorityList");
            }
            int[] Episodes()=>list.Items.Cast<object>().Select(x=>Cell<int>(x,"Episode")).ToArray();
            var top=ButtonFor("priorityFirst");
            Check(Episodes().SequenceEqual([8,0])&&!top.IsEnabled&&
                Cell<string>(list.Items[0],"ScopeLabel").Contains("8")&&Cell<string>(list.Items[1],"ScopeLabel")=="整部"&&
                Read<TextBlock>(panel,"priorityNow").Text.Contains("第 8 集"),
                "管理优先显示完整名单、首位和范围，首位不可重复置顶");
            var card=(Border)Read<Popup>(panel,"priorityPopup").Child;
            card.Width=296;
            card.Measure(new Size(296,double.PositiveInfinity));card.Arrange(new Rect(0,0,296,card.DesiredSize.Height));
            Check(list.ActualWidth>=240&&list.ActualHeight>=95&&top.ActualWidth>=54&&
                ButtonFor("priorityClear").ActualWidth>=54,"窄弹层可读且置顶和清空可达");
            Select(list,0);
            Check(top.IsEnabled&&ButtonFor("priorityRemoveSeries").IsEnabled,"弹层选择整部独立于下方的单集选择");
            var detail=Read<TextBlock>(panel,"priorityDetail");
            Check(ButtonFor("priorityRelease").Content as string=="仅优先可投"&&
                detail.Text.Contains("待核")&&detail.Text.Contains("我的追番")&&
                Read<ScrollViewer>(panel,"priorityDetailScroll").VerticalScrollBarVisibility==ScrollBarVisibility.Auto,
                "默认整部优先说明未核实的已播范围、下一步和放行入口，窄窗详情可滚动");
            await Apply("priorityRelease");
            Check(db.UploadPriorities(account).Targets.ToArray() is [{Episode:8},{Episode:0,ReadyOnly:true}]&&
                db.ManualUploadQueue(account).SequenceEqual(manual),"仅优先可投只改所选作品，不改同一部单集优先和原顺序");
            Rows();Click("orderTab");Select(upload,8);PriorityList();
            Check(ButtonFor("priorityRelease").Visibility==Visibility.Collapsed,"单集没有整部放行操作");
            Select(list,0);
            Check(ButtonFor("priorityRelease").Content as string=="等整部完成","仅可投可明确恢复整部优先");
            await Apply("priorityRelease");
            Check(db.UploadPriorities(account).Targets.ToArray() is [{Episode:8},{Episode:0,WholeSeries:true}],
                "恢复后逐集核对，保留原优先顺位");
            Rows();Click("orderTab");Select(upload,8);PriorityList();Select(list,0);
            await Apply("priorityFirst");
            Check(db.UploadPriorities(account).Targets.Select(x=>x.Episode).SequenceEqual([0,8])&&
                db.ManualUploadQueue(account).SequenceEqual(manual),"整部可移回首位，原手动顺序不变");
            Rows();Click("orderTab");Select(upload,8);Click("priorityCancel");
            await Apply("priorityRemoveEpisode");
            Check(panel.IsPriorityUpload(collection,0)&&!panel.IsPriorityUpload(collection,8),
                "只取消这集不删除整部优先");
            Rows();Click("planTab");Select(plan,9);Click("priorityCancel");
            await Apply("priorityRemoveSeries");
            Check(!panel.IsPriorityUpload(collection,0),"可在待复核行单独取消该番优先");
            Rows();Click("orderTab");Select(upload,7);
            var claimed=Cell<CreatorQueueItem>(upload.SelectedItem,"Item");
            typeof(AutoQueuePanel).GetProperty("Current",Flags)!.SetValue(panel,claimed);
            panel.SetClaimedItem(claimed);
            Check(series.IsEnabled&&!single.IsEnabled,"在途项目不接受单集抢占，整部仍可优先后续集");
            panel.ReleaseClaimedItem(claimed);
            Rows();Click("orderTab");Select(upload,8);await Apply("priorityEpisode");
            Check(panel.IsPriorityUpload(collection,8)&&!panel.IsPriorityUpload(collection,7),
                "单集优先取当前选中集，不影响同番其他集");
            Rows();Click("orderTab");Select(upload,8);Click("priorityCancel");
            Select(upload,7);
            Check(ButtonFor("priorityRemoveEpisode").Visibility!=Visibility.Visible,
                "切换选中集后退出原取消操作，不能错删相邻集");
            upload.SelectedIndex=-1;
            Click("priorityCancel");await Apply("priorityClear");
            Check(panel.PrioritySummary.Length==0&&db.ManualUploadQueue(account).SequenceEqual(manual)&&db.NativePosts(account).Length==0,
                "未选行仍可清空本账号优先，保留原手动顺序，不产生任何投稿");
            Rows();Select(upload,8);await Apply("priorityEpisode");
            Rows();Click("planTab");Select(plan,7);
            Check(Cell<string>(plan.SelectedItem,"Stage")=="等待优先项目"&&Cell<int?>(plan.SelectedItem,"Sequence")==null&&
                single.IsEnabled,"普通集等待优先项时没有执行顺位，但仍可从完整计划设置单集优先");
            var currentRows=Read<Array>(panel,"visibleQueueRows");
            var onlyEight=Array.CreateInstance(currentRows.GetType().GetElementType()!,1);
            onlyEight.SetValue(currentRows.Cast<object>().Single(x=>Cell<int>(x,"Episode")==8),0);
            Set(panel,"visibleQueueRows",onlyEight);Invoke(panel,"UpdateQueueEditControls");
            Check(!single.IsEnabled,"等待优先字样不能代替本机排片，另一集仍在也不可沿用先前资格");
            Set(panel,"visibleQueueRows",currentRows);Invoke(panel,"UpdateQueueEditControls");
            await Apply("priorityEpisode");
            Click("orderTab");
            Rows(true);Select(upload,7);PriorityList();Select(list,8);
            Check(Episodes().SequenceEqual([7,8])&&Cell<string>(list.SelectedItem,"State").Contains("未就绪")&&
                !top.IsEnabled&&ButtonFor("priorityRemoveEpisode").IsEnabled,
                "单集已离开上传顺序时仍可查到和单独取消，不可置顶");
            Click("priorityBack");Rows();Select(upload,7);PriorityList();Select(list,8);
            Check(top.IsEnabled,"单集重新进入上传顺序后恢复置顶操作");
            var eighth=Cell<CreatorQueueItem>(upload.Items.Cast<object>().Single(x=>Cell<int>(x,"Episode")==8),"Item");
            typeof(AutoQueuePanel).GetProperty("Current",Flags)!.SetValue(panel,eighth);
            panel.SetClaimedItem(eighth);
            if(top.IsEnabled)await Apply("priorityFirst");
            Check(db.UploadPriorities(account).Targets.Select(x=>x.Episode).SequenceEqual([7,8]),
                "打开弹层后另一集被领取，旧按钮不能抢占在途单集");
            panel.ReleaseClaimedItem(eighth);
            Rows();Select(upload,7);PriorityList();Select(list,8);await Apply("priorityFirst");
            Check(db.UploadPriorities(account).Targets.Select(x=>x.Episode).SequenceEqual([8,7]),
                "单集可重新置顶，保留同一部的其他优先项");
            permit.PriorityTurn=new(db.UploadPriorities(account),1);
            Rows(true);Select(upload,7);PriorityList();Select(list,8);
            Check(Episodes().SequenceEqual([8,7])&&Read<TextBlock>(panel,"priorityNow").Text.Contains("第 7 集")&&
                Cell<string>(list.SelectedItem,"State").Contains("未就绪"),
                "名单首位暂不可用时，本轮优先明确显示实际处理的另一集");
            await Apply("priorityRemoveEpisode");
            Check(db.UploadPriorities(account).Targets.Select(x=>x.Episode).SequenceEqual([7]),
                "精确取消的对象来自管理名单，不误删下方选中的其他集");
            Rows();PriorityList();
            Set(panel,"uid",account+1);
            await Apply("priorityClear");
            Check(db.UploadPriorities(account).Targets.Single().Episode==7&&!db.UploadPriorities(account+1).Any&&
                list.Items.Count==0,"切换账号后旧弹层不可改动任何账号，释放旧行");
            Set(panel,"uid",account);Rows();PriorityList();
            Set(panel,"directory",data with{});
            await Apply("priorityRemoveEpisode");
            Check(db.UploadPriorities(account).Targets.Single().Episode==7&&list.Items.Count==0,
                "同账号同步替换目录后旧选择作废，即使目录值相同");
            Set(panel,"directory",data);Rows();PriorityList();Click("priorityBack");
            Check(list.Items.Count==0&&db.UploadPriorities(account).Targets.Count==1,"关闭管理层不改优先，清空界面缓存");
            PriorityList();await Apply("priorityClear");
            Rows();Click("parkedTab");
            Check(bar.Visibility==Visibility.Collapsed,"已移出页不提供绕过暂停的优先操作");
            Click("planTab");Select(plan,9);panel.BeginRecheck();
            Check(!series.IsEnabled&&!single.IsEnabled,"旧目录复核期间不接受新的优先指令");
            panel.EndSession();db.Stop();
        }finally{RuntimePaths.TestDirectory=previous;}
    }
}
