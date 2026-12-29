using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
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
            void Rows(){
                var a=Item(7);var b=Item(8);
                var pick=new CreatorPick(a,"新增",2,new()){Choices=[a,b]};
                var index=new CreatorQueueIndex([a,b]);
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
            Check(!series.IsEnabled&&!single.IsEnabled&&!cancel.IsEnabled,"没有选中行和优先项时不误操作");
            Select(upload,8);
            Check(series.IsEnabled&&single.IsEnabled&&AutomationProperties.GetName(single).Contains("第 8 集"),
                "运行中上传顺序按选中集操作，辅助名称带集号");
            bar.Measure(new Size(296,double.PositiveInfinity));bar.Arrange(new Rect(0,0,296,bar.DesiredSize.Height));
            Check(bar.DesiredSize.Height<=76&&series.ActualWidth>=54&&single.ActualWidth>=54&&cancel.ActualWidth>=54,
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
            Rows();Click("parkedTab");
            Check(bar.Visibility==Visibility.Collapsed,"已移出页不提供绕过暂停的优先操作");
            Click("planTab");Select(plan,9);panel.BeginRecheck();
            Check(!series.IsEnabled&&!single.IsEnabled,"旧目录复核期间不接受新的优先指令");
            panel.EndSession();db.Stop();
        }finally{RuntimePaths.TestDirectory=previous;}
    }
}
