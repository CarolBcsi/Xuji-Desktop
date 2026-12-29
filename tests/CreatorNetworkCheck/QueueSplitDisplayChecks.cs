using System.Windows.Controls;
using Xuji.Core;
using Xuji.Desktop;

static partial class Program
{
    static async Task QueueSplitDisplayChecks(){
        const long uid=927;
        var panel=new AutoQueuePanel();
        Set(panel,"uid",uid);
        var initialDirectory=new CreatorDirectory(DateTimeOffset.UtcNow,[],[],1);
        Set(panel,"directory",initialDirectory);
        typeof(AutoQueuePanel).GetProperty("NativePlan",Flags)!.SetValue(panel,new NativeQueuePlan(null!,[],0,0,0,[]));
        var raw=new LocalEpisodeFile("local-demo",3,@"E:\样片\原片-3.mp4",123,DateTime.UtcNow);
        var hold=new NativeSeriesHold(uid,71,raw.Show,503,"分段测试","整部停投",DateTimeOffset.UtcNow,1);
        var local=new LocalQueueEntry(raw,503,1,71,hold.Title,raw.Path,"第3话【分段测试】","缺口","简中"){
            HeldSplit=new(hold,1,raw,new string('C',64),EpisodeSplit.DefaultSeries,Guid.NewGuid())};
        var item=new CreatorQueueItem(3,"71",hold.Title,3,local.Title,raw.Path,"done","pending",false,false,false,false,null,true);
        var single=item with{Fresh=new CreatorFreshProof(RuntimePaths.Database,raw.Show,503,1,0,0,new string('C',64),item,"简中"){Local=local}};
        var series=item with{Index=4,Collection="72",Episode=4,Title="第4话【整部分段】",File="全季-4.mp4"};
        var excluded=item with{Index=5,Episode=5,Title="第5话【同名待核】",File="重名-5.mp4"};
        var regular=item with{Index=6,Episode=6,Title="第6话【普通稿】",File="成片-6.mp4"};
        Read<AutoQueuePanel.SeriesQueue>(panel,"seriesQueue").Add(new(uid,72,Guid.NewGuid(),EpisodeSplit.DefaultSeries,series),false);
        var queue=Read<DataGrid>(panel,"uploadRows");
        var removed=Read<DataGrid>(panel,"parkedRows");
        var plan=Read<DataGrid>(panel,"planRows");
        var scope=Read<ComboBox>(panel,"planScope");
        string Field(object row,string name)=>row.GetType().GetProperty(name)?.GetValue(row)?.ToString()??"";
        string Episodes(int filter){
            scope.SelectedIndex=filter;
            typeof(AutoQueuePanel).GetMethod("FilterPlan",Flags)!.Invoke(panel,null);
            return string.Join(",",plan.Items.Cast<object>().Select(row=>Field(row,"Episode")).Order());
        }
        var pick=new CreatorPick(single,"单集测试",2,[]){Choices=[series,single,regular],ExcludedByIndex={[5]="重名待复核"}};
        var show=typeof(AutoQueuePanel).GetMethod("ShowManualQueue",Flags)!;
        var full=typeof(AutoQueuePanel).GetMethod("ShowFullPlan",Flags)!;
        void Apply(CreatorPick order){
            show.Invoke(panel,[order]);
            panel.PublishWorkflowSnapshot();
        }
        full.Invoke(panel,[new CreatorQueueIndex([single,series,excluded,regular]),pick]);
        Apply(pick);
        var live=panel.WorkflowSnapshot;
        Check(live.WaitingRenderCount==1&&Episodes(3)=="4","整部预制中的待分 P 计入待出片筛选，排除前台单集任务");
        Check(live.HeldCount==1&&Episodes(6)=="5","普通排除原因进入暂缓筛选，不依赖 Review 标记");
        Check(live.ExecutableCount==2&&Episodes(4)=="3,6","只有当前可领取的单集分 P 和普通稿有顺位");
        void CheckSingle(int position){
            scope.SelectedIndex=0;
            var row=plan.Items.Cast<object>().Single(r=>Field(r,"Episode")=="3");
            var visible=queue.Items.Cast<object>().Single(r=>Field(r,"Episode")=="3");
            Check(Field(row,"Stage")=="单集分 P"&&Field(row,"Reason").Contains("切分")&&
                Field(row,"Source")=="原片-3.mp4"&&Field(row,"File")==""&&Field(visible,"Action")=="单集分 P",
                "刷新顺位后单集切分方案、原片和任务标识不被普通就绪覆盖 "+position);
            var current=panel.WorkflowSnapshot.Items.Single(x=>x.Episode==3);
            Check(current.ExecutionSequence==position&&current.State==CreatorQueueWorkflowStates.Ready&&
                current.Stage=="单集分 P"&&current.OutputFileName==""&&current.SourceFileName=="原片-3.mp4",
                "提交前切分仍可领取，回读原片不能当成成片 "+position);
        }
        CheckSingle(1);
        Apply(pick with{Next=regular,Choices=[series,regular],ParkedChoices=[single]});
        var parked=panel.WorkflowSnapshot.Items.Single(x=>x.Episode==3);
        Check(parked.State==CreatorQueueWorkflowStates.Parked&&parked.ExecutionSequence==null&&
            parked.RemovedSequence==1&&parked.OutputFileName==""&&Field(removed.Items[0],"Action")=="单集分 P",
            "单集移出只保留移出顺位、原片和分 P 身份");
        Apply(pick with{Next=regular,Choices=[regular,series,single]});
        CheckSingle(2);
        typeof(AutoQueuePanel).GetProperty("Current",Flags)!.SetValue(panel,single);
        typeof(AutoQueuePanel).GetMethod("ShowChoices",Flags)!.Invoke(panel,[pick,false]);
        var watch=Read<TextBlock>(panel,"rowInfo");
        var target=Read<Button>(panel,"setPostingTarget");
        var mode=Read<Button>(panel,"planTab");
        mode.RaiseEvent(new System.Windows.RoutedEventArgs(Button.ClickEvent));
        void Inspect(int episode)=>plan.SelectedItem=plan.Items.Cast<object>().Single(r=>Field(r,"Episode")==episode.ToString());
        Inspect(3);
        Check(watch.Text.Contains("本次投稿目标")&&watch.Text.Contains(local.Title)&&watch.Text.Contains("合集 71")&&
            target.Visibility==System.Windows.Visibility.Collapsed,"本集说明给出完整稿名、目标合集和原片，同一目标不用切换");
        Inspect(5);
        Check(target.Visibility==System.Windows.Visibility.Collapsed&&panel.Current==single&&watch.Text.Contains("正在查看"),
            "普通排除行只看依据，不允许切换");
        Inspect(4);
        Check(target.Visibility==System.Windows.Visibility.Collapsed&&panel.Current==single,"整部待预制不提供手选入口");
        Inspect(6);
        Check(target.Visibility==System.Windows.Visibility.Visible&&target.IsEnabled&&panel.Current==single&&watch.Text.Contains(regular.Title),
            "查看其他可用集时显示明确切换入口，浏览本身不改变本次目标");
        panel.ConfigurationLocked=true;panel.UpdateLiveControls();
        target.RaiseEvent(new System.Windows.RoutedEventArgs(Button.ClickEvent));
        Check(panel.Current==single&&target.Visibility==System.Windows.Visibility.Collapsed,"进入自动流程或锁定后，旧按钮不再切换");
        panel.ConfigurationLocked=false;panel.UpdateLiveControls();
        var old=Read<ComboBox>(panel,"chooseEpisode");
        var saved=old.SelectedItem;
        Set(panel,"directory",new CreatorDirectory(DateTimeOffset.UtcNow.AddHours(-2),[],[],1));
        target.RaiseEvent(new System.Windows.RoutedEventArgs(Button.ClickEvent));
        Check(panel.Current==single&&old.SelectedItem==saved,"过期目录不能通过旧按钮切换");
        Set(panel,"directory",new CreatorDirectory(DateTimeOffset.UtcNow,[],[],1));
        panel.UpdateLiveControls();
        Check(target.Visibility==System.Windows.Visibility.Collapsed,"同账号目录刚换新时不能沿用上轮按钮");
        Set(panel,"directory",initialDirectory);
        panel.UpdateLiveControls();
        var edits=0;
        old.SelectionChanged+=(_,args)=>{if(args.AddedItems.Cast<object>().Contains(regular))edits++;};
        target.RaiseEvent(new System.Windows.RoutedEventArgs(Button.ClickEvent));
        for(int i=0;i<500&&panel.WorkflowSnapshot.IsRanking;i++)await Task.Delay(10);
        Check(edits==1&&!panel.WorkflowSnapshot.IsRanking&&panel.Current==null,
            "点切换只送交现有选集流程，已消失的模拟稿不投稿或改选另一集");
        panel.EndSession();
    }
}
