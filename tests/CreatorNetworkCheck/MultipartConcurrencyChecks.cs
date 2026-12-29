using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Xuji.Core;
using Xuji.Desktop;

static partial class Program {
    static void MultipartConcurrencyChecks(NativeAutoSlot permit,CreatorQueueItem ordinary,NativeCreator creator){
        if(RuntimePaths.TestDirectory==null)throw new InvalidOperationException("只允许隔离排片测试。");
        const long owner=46020;
        using var db=new Store(RuntimePaths.Database);
        var control=db.Control();
        var posts=db.NativePosts(owner);
        var work=new CreatorWorkspace();
        var panel=Read<AutoQueuePanel>(work,"queue");
        var choice=Read<ComboBox>(panel,"multipartMode");
        var summary=Read<TextBlock>(panel,"multipartSummary");
        var split=ordinary with{Index=708,Episode=15,Title="第 15 话",File="split-15.mp4",
            Parts=[new(1,"P1","a.mp4",new string('A',64),0,10),new(2,"P2","b.mp4",new string('B',64),10,10)]};
        var review=new NativeReview(owner,71,15,129,"BV0000000129","第十五集",0,false,NativeReview.Repair,"复查");
        Check(!choice.IsEnabled&&AutomationProperties.GetName(choice).Contains("分 P")&&
            AutomationProperties.GetHelpText(choice).Contains("60 分钟"),"未登录时不保存传输设置，键盘和读屏均可了解作用范围");
        Set(panel,"uid",owner);
        Set(panel,"directory",new CreatorDirectory(DateTimeOffset.UtcNow,[],[],1));
        panel.ConfigurationLocked=true;
        panel.UpdateLiveControls();
        Check(!panel.ReadMultipartMode(db,owner)&&choice.IsEnabled&&choice.SelectedIndex==0&&summary.Text=="可并行",
            "全流程已开时仍可设置下一次传输，初始自动并行");
        choice.SelectedIndex=1;
        Check(db.MultipartPreference(owner).Mode==MultipartMode.Exclusive&&summary.Text=="每次一集"&&
            db.Control()==control&&db.NativePosts(owner).SequenceEqual(posts),
            "点击始终独占只保存账号偏好，不重开任务、修改回执或领取稿件");
        var line=(DockPanel)choice.Parent;
        line.Measure(new Size(260,double.PositiveInfinity));
        line.Arrange(new Rect(0,0,260,line.DesiredSize.Height));
        Check(summary.ActualWidth>=32&&choice.ActualWidth>=90&&line.DesiredSize.Height<64,
            "窄列仍能看到分 P 选择和生效状态");
        Check(panel.IsMultipartCandidate(split)&&!panel.IsMultipartCandidate(ordinary)&&
            panel.IsMultipartCandidate(ordinary with{Revision=review with{Split=EpisodeSplit.DefaultSeries}})&&
            !panel.IsMultipartCandidate(ordinary with{Revision=review}),"独占按当前稿件和修订类型识别，不由旧稿件状态推断");

        var available=new CreatorWorkspace.UploadOccupancy(false,false,false);
        var normal=new CreatorWorkspace.UploadOccupancy(true,false,false);
        var parts=new CreatorWorkspace.UploadOccupancy(false,true,false);
        var mixed=new CreatorWorkspace.UploadOccupancy(true,true,false);
        var locked=new CreatorWorkspace.UploadOccupancy(false,true,true);
        Check(!available.Blocks(false,true)&&!available.Blocks(true,true)&&
            !normal.Blocks(false,true)&&normal.Blocks(true,true)&&!normal.Blocks(true,false),
            "普通和修订保留并行，独占分 P 不抢已领取的普通稿");
        Check(normal.Blocks(false,true,true)&&!normal.Blocks(false,false,true)&&!normal.Blocks(false,true,false),
            "排在前面的分 P 已就绪时先等在途编辑结束，后排普通稿不插队，允许并行或分 P 尚未就绪时可继续");
        Check(parts.Blocks(false,true)&&parts.Blocks(true,true)&&mixed.Blocks(true,true)&&mixed.Blocks(false,true)&&
            !parts.Blocks(true,false)&&!parts.Blocks(false,false)&&locked.Blocks(false,false)&&locked.Blocks(true,false),
            "从并行切独占先排空在途，撤销或自动到期也不打断已独占的整集");

        void Select(CreatorQueueItem current,params CreatorQueueItem[] rows){
            typeof(AutoQueuePanel).GetProperty("Current",Flags)!.SetValue(panel,current);
            Set(panel,"workflowPick",new CreatorPick(current,"原顺序",rows.Length,[]){Choices=rows});
        }
        bool AllowsSeries()=>(bool)typeof(CreatorWorkspace).GetMethod("AllowSeriesStart",Flags)!
            .Invoke(work,[db,owner,split,false])!;
        bool AllowsEdit()=>(bool)typeof(CreatorWorkspace).GetMethod("AllowOrdinaryEdit",Flags)!
            .Invoke(work,[db,owner])!;
        Select(ordinary,ordinary,split);
        Check(!AllowsSeries(),"即使分 P 已就绪，普通稿手排在前时不抢位");
        Select(ordinary,split,ordinary);
        Check(AllowsSeries(),"分 P 排在前面时可领取整集");
        panel.SetClaimedItem(ordinary);
        Check(!AllowsSeries()&&AllowsEdit(),"实际前台领取后排除分 P，普通换片仍可并行");
        panel.ReleaseClaimedItem(ordinary);
        Set(work,"trafficInspecting",true);
        Check(!AllowsSeries(),"无成片时接手的原稿编辑也受独占保护");
        Set(work,"trafficInspecting",false);
        Select(split,split,ordinary);
        Set(work,"foregroundMultipart",true);
        Set(work,"foregroundExclusive",true);
        panel.SetClaimedItem(split);
        choice.SelectedIndex=2;
        Check(!AllowsSeries()&&!AllowsEdit()&&db.MultipartPreference(owner).Mode==MultipartMode.Parallel,
            "已独占的前台分 P 继续持有至结束，手选并行只影响此后领取");
        panel.ReleaseClaimedItem(split);
        Check(AllowsSeries()&&AllowsEdit(),"原任务退出后不遗留独占锁");

        var request=new SeriesPartRequest(owner,71,Guid.NewGuid(),EpisodeSplit.DefaultSeries,split);
        var transfer=new NativeSeriesTransfer(request,split.Parts!,()=>{});
        var type=typeof(CreatorWorkspace).GetNestedType("ParallelSeries",BindingFlags.NonPublic)!;
        var run=Activator.CreateInstance(type,Flags,null,[permit,transfer],null)!;
        Set(work,"client",creator);
        var automate=Read<Button>(work,"automate");
        Read<ComboBox>(work,"rights").SelectedIndex=0;
        void Refresh()=>typeof(CreatorWorkspace).GetMethod("Controls",Flags)!.Invoke(work,null);
        string BatchReason()=>(string)typeof(CreatorWorkspace).GetMethod("BatchBlock",Flags)!.Invoke(work,null)!;
        bool Protected(){
            Refresh();
            return !Read<Button>(work,"submit").IsEnabled&&!automate.IsEnabled&&
                BatchReason().Contains("收尾")&&Read<TextBlock>(work,"readiness").Text.Contains("收尾");
        }
        Set(work,"parallelSeries",run);
        try{
            Check(Protected(),"全流程已停止但分 P 尚未退出时，手动单稿、自动一条、手动批量都等待收尾");
            Check(AllowsEdit(),"允许并行时原有并行修订入口仍可用");
            db.RecordMultipartRefusal(owner,DateTimeOffset.UtcNow);
            choice.SelectedIndex=0;
            Check(!AllowsEdit()&&summary.Text.Contains("独占至")&&ReferenceEquals(Read<object>(work,"parallelSeries"),run)&&
                !Read<CancellationTokenSource>(run,"Source").IsCancellationRequested,
                "自动 406 保护只阻止新修订，已有后台分 P 不中断");
            var until=db.MultipartPreference(owner).Until!.Value;
            panel.RefreshMultipartExpiry(until.AddTicks(-1));
            Check(summary.Text.Contains("独占至"),"到期前保留自动独占的截止时间");
            panel.RefreshMultipartExpiry(until);
            Check(summary.Text=="可并行"&&choice.SelectedIndex==0&&db.MultipartPreference(owner).Until==until,
                "到期更新提示，无需重新打开页面或更改已存偏好");
            panel.ReadMultipartMode(db,owner);
        }finally{
            Set(work,"parallelSeries",null);
            Read<CancellationTokenSource>(run,"Source").Dispose();
        }
        var editType=typeof(CreatorWorkspace).GetNestedType("ParallelEdit",BindingFlags.NonPublic)!;
        using(var edit=(IDisposable)Activator.CreateInstance(editType,Flags,null,[null,permit,0L],null)!){
            Set(work,"parallelEdit",edit);
            try{Check(Protected(),"修订尚未退出时三个手工入口都不会越过收尾等待");}
            finally{Set(work,"parallelEdit",null);}
        }
        typeof(CreatorWorkspace).GetMethod("RefreshAfterTransferExit",Flags)!.Invoke(work,null);
        Check(automate.IsEnabled&&!BatchReason().Contains("收尾")&&Read<object?>(work,"slot")==null,
            "最后一个后台传输退出后刷新手动入口，不自动重启流程");
        Set(work,"client",null);
        panel.BeginSync();
        Check(!choice.IsEnabled&&!summary.Text.Contains("独占至"),"账号同步前清除上个账号的临时独占说明");
        Set(panel,"uid",owner+1);
        Set(panel,"directory",new CreatorDirectory(DateTimeOffset.UtcNow,[],[],1));
        Check(!panel.ReadMultipartMode(db,owner+1)&&choice.SelectedIndex==0&&summary.Text=="可并行"&&
            panel.ReadMultipartMode(db,owner)&&summary.Text=="可并行","切换账号后既不继承独占也不接受旧账号的迟到刷新");
    }
}
