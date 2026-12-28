using System.IO;
using System.Windows;
using Xuji.Core;

namespace Xuji.Desktop;

internal sealed record SeriesUiContext(NativeIdentity Owner,CreatorDirectory Directory){
    internal long Uid=>Owner.Uid;
    internal string AccountLabel=>$"{Owner.Name} · UID {Uid}";
}

public partial class MainWindow {
    internal bool OwnsSplitPreparation(Store db)=>!starting&&!stopping&&!exiting&&ownedPreparation is long generation&&
        db.Control()==("simulation",generation)&&db.Dispatch().Mode==WorkMode.Prepare;
}

public sealed partial class CreatorWorkspace {
    internal event Action? PostingModesChanged;
    internal void NotifyPostingModes()=>PostingModesChanged?.Invoke();
    internal SeriesUiContext SeriesContext(){
        if(closed||client?.Account is not {Uid:>0} user||CreatorProfile.Paused||
           !HasCurrentDirectory||client.ObservedDirectory is not {} directory||!NativeRepairPlan.Complete(directory))
            throw new InvalidDataException("请先进入投稿工作台，登录并同步全部目录，核实账号后再设置整部分 P。");
        return new(user,directory);
    }
    void CheckSeriesChange(Store db,SeriesUiContext context){
        var now=SeriesContext();
        if(!ReferenceEquals(now.Owner,context.Owner)||!ReferenceEquals(now.Directory,context.Directory))
            throw new InvalidDataException("账号或目录已变化，请重新打开名单。");
        if(holdBusy||pendingHold!=null||waitingForFlow||startRequested||controlling||running!=null||
           slot is {Continuous:false}||ParallelReviewRunning||parallelEdit!=null||parallelSeries!=null||membershipWritesInFlight>0||
           reviewRenderRunning||autoState=="transferring"||db.RenderJobs().Any(x=>x.State=="running"))
            throw new InvalidOperationException("正在传输、出片、核对或等待确认。请等本项完成或取消待确认操作，再重新点击。不会中断在途任务。");
        if(db.Control().Intent!="stopped"&&(!ContinuousRunning||flowOwner?.OwnsSplitPreparation(db)!=true))
            throw new InvalidOperationException("准备队列由其他入口启动。请等待在途任务完成，全部停止并重新核对账号后再操作。");
    }
    internal static bool ConfirmSeriesChange(Window owner,string prompt)=>
        MessageBox.Show(owner,prompt,"确认调整整部投稿",MessageBoxButton.OKCancel,MessageBoxImage.Question,
            MessageBoxResult.Cancel)==MessageBoxResult.OK;
    bool PrepareSeriesChange(Store db,SeriesUiContext context,string change,Func<string,bool> confirm,bool alwaysAsk){
        CheckSeriesChange(db,context);
        var grant=slot;
        if((alwaysAsk||grant!=null)&&!confirm($"{context.AccountLabel}\n{change}\n\n"+
            (grant==null?"":"将先停止当前全流程，保留账号、成片和回执。")+"不会立即投稿，需重新启动全流程。"))return false;
        CheckSeriesChange(db,context);
        if(!ReferenceEquals(slot,grant))throw new InvalidOperationException("全流程状态有变化，请重新核对。");
        if(grant!=null)StopAutomaticRun("已按确认停止全流程，正在重新核对整部设置。");
        if(db.Control().Intent!="stopped"||HoldBlock(false).Length!=0)
            throw new InvalidOperationException("正在停止准备队列。请等待队列停止后重试，设置尚未更改。");
        RevokeInterruptedFlow();
        return true;
    }
    internal Task<string> ResumeWatchSeries(BangumiWatchRow expected,Func<string,bool> confirm)=>
        ChangeWatchPosting(expected,true,confirm,requireHold:true);

    internal async Task<string> ChangeWatchPosting(BangumiWatchRow expected,bool split,Func<string,bool> confirm,
        bool requireHold=false,EpisodeSplit? custom=null,long? expectedCollection=null,SeriesSplitSetting? expectedSetting=null){
        var context=SeriesContext();
        using var db=new Store(RuntimePaths.Database);
        var uid=context.Uid;
        if(expected.Subject<=0||!expected.Tracking||!expected.Download||
           db.Shows().SingleOrDefault(s=>s.Id==expected.Show) is not {Tracking:true,Download:true} show||
           show.Upload!=expected.Upload||db.BangumiFor(show.Id)!=expected.Subject)
            throw new InvalidDataException("请先核对追踪、下载、投稿开关及 Bangumi 关联。");
        long collection=0;
        if(show.Season!=""&&(!long.TryParse(show.Season,out collection)||collection<=0))
            throw new InvalidDataException("作品合集编号待核，请先核对绑定。");
        var group=context.Directory.Seasons.SingleOrDefault(g=>g.Id==collection);
        var hold=db.PostingHolds(uid).SingleOrDefault(h=>h.ShowId==show.Id&&h.Series!=null);
        if((requireHold||db.SeriesUploadHeld(show.Id))&&hold==null||
            hold!=null&&(expected.Upload||hold.Subject!=expected.Subject||hold.Episode!=0||hold.Collection!=collection)||
            collection>0&&(group is not {State:0}||db.Shows().Count(s=>s.Season==show.Season)!=1))
            throw new InvalidDataException("当前账号、停投原因或作品绑定无法唯一核实。请到投稿工作台核对“停投与恢复”。");
        var current=db.SeriesSplitSettings(uid).SingleOrDefault(x=>x.Collection==collection&&x.Show==show.Id&&x.Subject==expected.Subject);
        if(expectedCollection!=null&&(collection!=expectedCollection||current!=expectedSetting))
            throw new InvalidOperationException("合集绑定或分 P 名单已变化，请刷新后重新选择。");
        EpisodeSplit Preset()=>db.LastSeriesSplit(uid,show.Id,expected.Subject,collection)??EpisodeSplit.DefaultSeries;
        var recipe=split?custom??Preset():null;
        var summary=(hold!=null?"恢复整部 · ":"")+$"《{expected.Name}》 · "+(group==null?"待首次绑定合集":$"合集《{group.Title}》")+"\n"+
            (recipe==null?"普通投稿，每集单独成稿。单集停投保持不变。":
                $"分 P 投稿，符合条件的未成功集和今后新集每集单独成稿。{EpisodeSplitEditor.Describe(recipe,true)}\n{EpisodeSplitEditor.SeriesRule}")+
            "\n单集设置优先，已公开、在审及受限稿件不会重投。";
        if(!PrepareSeriesChange(db,context,summary,confirm,true))return "已取消，投稿设置未变。";
        if(split&&custom==null&&Preset()!=recipe)
            throw new InvalidOperationException("上次分 P 设置已变化，未恢复。请重新核对。");
        return await ApplySeriesChange(context,(work,ct,check)=>
            work.SetWatchPostingModeAsync(uid,expected,collection,context.Directory,current,hold,recipe,ct,check));
    }
    internal async Task<string?> ChangeSeriesRecipe(SeriesUiContext context,SeriesSplitRow row,EpisodeSplit? recipe,Func<string,bool> confirm){
        using var db=new Store(RuntimePaths.Database);
        string message=recipe==null?$"从分 P 名单移出《{row.Name}》，以后按普通流程投稿。":
            $"《{row.Name}》当前和今后的适用集按分 P 投稿。{EpisodeSplitEditor.Describe(recipe,true)}\n{EpisodeSplitEditor.SeriesRule}";
        if(!PrepareSeriesChange(db,context,message,confirm,false))return null;
        return await ApplySeriesChange(context,(work,_,check)=>{
            void Current(){
                check();
                if(work.SeriesSplitSettings(context.Uid).SingleOrDefault(x=>x.Collection==row.Collection&&
                    x.Show==row.Show&&x.Subject==row.Subject)!=row.Setting)
                    throw new InvalidOperationException("分 P 名单已变化，请刷新后重新选择。");
            }
            return Task.FromResult(work.SetSeriesSplit(context.Uid,row.Show,row.Subject,row.Collection,context.Directory,recipe,Current));
        });
    }
    void RecheckSeriesUi(Store work,SeriesUiContext context,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        if(closed||!ReferenceEquals(client?.Account,context.Owner)||!ReferenceEquals(client?.ObservedDirectory,context.Directory)||
           CreatorProfile.Paused||slot!=null||waitingForFlow||startRequested||work.Control().Intent!="stopped"||
           work.RenderJobs().Any(x=>x.State=="running"))
            throw new InvalidDataException("核对期间账号、目录、授权或准备队列有变化，未修改设置。");
    }
    async Task<string> ApplySeriesChange(SeriesUiContext context,Func<Store,CancellationToken,Action,Task<string>> change){
        string? result=null;
        holdBusy=true;
        try{
            await Run(async ct=>{
                string path=RuntimePaths.Database;
                step=new("核对整部投稿与分 P 名单");
                result=await Task.Run(async ()=>{
                    using var work=new Store(path);
                    void Check()=>RecheckSeriesUi(work,context,ct);
                    Check();
                    return await change(work,ct,Check);
                },ct);
                if(closed||!ReferenceEquals(client?.Account,context.Owner)||!ReferenceEquals(client?.ObservedDirectory,context.Directory))return;
                using var db=new Store(path);
                UpdateReviews(db,context.Uid);
                InvalidateMembershipAudit();
                status.Text=result;
                if(!ct.IsCancellationRequested)await queue.UseDirectory(context.Directory,context.Uid);
            });
            return result??throw new InvalidOperationException(status.Text);
        }finally{holdBusy=false;UpdatePostingHoldControls();if(result!=null)NotifyPostingModes();}
    }
}
