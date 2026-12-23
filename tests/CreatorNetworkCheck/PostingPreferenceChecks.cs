using System.Windows;
using System.Windows.Controls;
using Xuji.Core;
using Xuji.Desktop;

static partial class Program {
    static void PostingPreferenceChecks(Store db){
        var initial=db.Dispatch();
        Check(db.GetPostingPreferences()==new PostingPreferences(initial.Priority),"未设置时沿用原调度优先级、同番最新集和细节封面");
        db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Repairs));
        var before=db.Control();
        var panel=new CreatorWorkspace();
        var queue=Read<AutoQueuePanel>(panel,"queue");
        var save=Read<Button>(queue,"savePreferences");
        Check(queue.Priority==PriorityMode.Repairs&&!save.IsEnabled,"独立工作台从已保存调度恢复补档优先");
        Read<ComboBox>(queue,"priority").SelectedIndex=1;
        Read<ComboBox>(queue,"episodeOrder").SelectedIndex=1;
        Read<ComboBox>(queue,"coverMode").SelectedIndex=(int)PostingCoverMode.Middle;
        var preferred=new PostingPreferences(PriorityMode.Gaps,true,PostingCoverMode.Middle);
        Check(queue.SelectedPreferences==preferred&&save.IsEnabled&&db.GetPostingPreferences()!=preferred&&
            Read<PostingCoverMode>(Read<VideoCoverPanel>(panel,"covers"),"preferred")==PostingCoverMode.Middle,
            "改选即时生效，保存前不写入资料库");
        save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(db.GetPostingPreferences()==preferred&&!save.IsEnabled&&db.Dispatch()==new DispatchSettings(WorkMode.Prepare,PriorityMode.Gaps)&&
            db.Control()==("stopped",before.Generation+1),"同一事务保存优先级与偏好，保留调度模式且未启动任务");
        panel.EndSession();
        var reopened=new CreatorWorkspace();
        var again=Read<AutoQueuePanel>(reopened,"queue");
        Check(again.SelectedPreferences==preferred&&Read<ComboBox>(reopened,"rights").SelectedIndex==0&&
            Read<PostingCoverMode>(Read<VideoCoverPanel>(reopened,"covers"),"preferred")==PostingCoverMode.Middle&&
            again.Scope==null&&again.Current==null&&reopened.CurrentUid==0&&!reopened.ContinuousRunning,
            "重开恢复偏好，保持默认自制，不继承账号、手选集与启动授权");
        db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Repairs));
        reopened.ApplySavedPriority(PriorityMode.Repairs);
        Check(again.SelectedPreferences==db.GetPostingPreferences()&&again.Ascending&&
            !Read<Button>(again,"savePreferences").IsEnabled,"主窗改优先级不会覆盖同番顺序或视频封面");
        reopened.EndSession();
        var saved=db.GetPostingPreferences();
        db.StartDrill();
        try{db.SetPostingPreferences(preferred);throw new Exception("运行期间保存偏好应失败");}
        catch(InvalidOperationException){Check(db.GetPostingPreferences()==saved,"运行期间不改写调度与投稿偏好");}
        db.Stop();
        try{db.SetPostingPreferences(preferred with{Cover=(PostingCoverMode)100});throw new Exception("无效覆盖");}
        catch(ArgumentException){Check(db.GetPostingPreferences()==saved,"无效封面选项不会部分改写调度");}
        VideoCoverFrame[] frames=[new(99,[1,2]),new(13,[1,2,3]),new(50,[1]),new(33,[1,2,3,4])];
        Check(Enum.GetValues<PostingCoverMode>().Select(m=>PostingPreferences.SelectFrame(frames,m).Seconds)
            .SequenceEqual(new double[]{33,13,50,99})&&
            Enum.GetValues<PostingCoverMode>().All(m=>PostingPreferences.SelectFrame([frames[0]],m)==frames[0]),
            "四种封面优先策略均从已抽取的候选中选，处理乱序和单张候选");
        db.SetPostingPreferences(new PostingPreferences(initial.Priority));
        db.SetDispatch(initial);
    }
}
