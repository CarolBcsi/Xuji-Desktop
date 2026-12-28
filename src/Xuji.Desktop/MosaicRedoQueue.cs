using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class CreatorWorkspace {
    // A batch is a request to render local previews only. Keep the exact
    // posting hold and previous file identity, never just the episode number.
    sealed record MosaicRedoJob(MosaicKey Key,PostingHold Hold,AnimeMosaicResult Previous,MosaicOptions Options,bool Recovered);
    readonly HashSet<PostingHold> redoSelection=[];
    readonly HashSet<MosaicKey> redoPending=[];
    CancellationTokenSource? redoStop;
    MosaicRedoJob? currentRedo;
    bool MosaicRedoBusy=>redoStop!=null;
    bool MosaicRedoPending(PostingHold item)=>SavedKey(item) is {} key&&redoPending.Contains(key);
    long redoUid;
    string redoMessage="";
    readonly HashSet<long> checkedRedoAccounts=[];
    MosaicRedoCheckpoint? activeRedoCheckpoint;
    string? currentRedoStamp;
    void SaveRedoQueue(long uid,string[] stamps){
        checkedRedoAccounts.Add(uid);
        var state=new MosaicRedoCheckpoint(uid);
        state.Save(stamps);
        activeRedoCheckpoint=state;
    }
    void FinishRedoCheckpoint(bool all){
        if(activeRedoCheckpoint is not {} state)return;
        try{
            if(all)state.Clear();
            else if(currentRedoStamp is {} stamp)state.FinishOne(stamp);
        }catch(Exception e)when(e is not OutOfMemoryException){
            // No stale batch should survive a failed progress write.
            try{state.Clear();}catch(Exception ex)when(ex is not OutOfMemoryException){
                reviewNotice.Text="无法清除本机续做记录，请检查工作区权限。";
            }
            activeRedoCheckpoint=null;
        }finally{
            currentRedoStamp=null;
            if(all)activeRedoCheckpoint=null;
        }
    }
    void FinishOrProtect(bool all,bool cancelled){
        if(!cancelled&&activeRedoCheckpoint!=null&&MosaicGpuSafety.Blocked){
            // Leave the unfinished fingerprints intact. The next attempt
            // requires acknowledgement and a fresh scope + receipt check.
            activeRedoCheckpoint=null;
            currentRedoStamp=null;
            checkedRedoAccounts.Remove(holdUid);
            return;
        }
        FinishRedoCheckpoint(all);
    }
    void CancelCurrentPreview(){
        if(mosaicStop==null)return;
        FinishRedoCheckpoint(redoStop==null);
        mosaicStop.Cancel();
    }
    bool RecoverInterruptedRedos(){
        long uid=holdUid;
        if(uid<=0||checkedRedoAccounts.Contains(uid)||client?.Account?.Uid!=uid||
           client.ObservedDirectory is not {} dir||!NativeRepairPlan.Complete(dir)||reviewStop!=null||
           !MosaicSettingsReady||slot is not {Continuous:true} permit)return false;
        var checkpoint=new MosaicRedoCheckpoint(uid);
        try{
            var pending=checkpoint.Load();
            if(pending.Length==0){checkedRedoAccounts.Add(uid);return false;}
            var settings=ActiveMosaicOptions();
            var candidates=new List<(string Stamp,PostingHold Value)>();
            foreach(var row in holdRows){
                if(CurrentMosaic(row) is not {} key||!mosaicCopies.TryGetValue(key,out var copy)||
                   row.Receipt is not {} receipt||receipt.Updated>dir.Captured)continue;
                candidates.Add((MosaicRedoCheckpoint.Stamp(row,copy,settings),row));
            }
            var remaining=MosaicRedoCheckpoint.Match(pending,candidates);
            if(remaining.Any(x=>permit.IsClaiming(x.Collection,x.Episode)))return false;
            using(var db=new Store(RuntimePaths.Database))
                remaining=remaining.Where(x=>permit.CoversMosaic(db,uid,x)).ToArray();
            checkedRedoAccounts.Add(uid);
            if(remaining.Length==0){
                checkpoint.Clear();
                return false;
            }
            // StartMosaicRedos rechecks each live receipt and preview, and
            // pins both files before invoking the local processor.
            if(StartMosaicRedos(remaining,false,out var result,recovered:true)){
                redoMessage="接续上次中断的打码 · "+result;
                return true;
            }
            checkpoint.Clear();
            redoUid=uid;
            redoMessage="上次重做未接续。"+result;
        }catch(Exception ex)when(ex is not OutOfMemoryException){
            checkedRedoAccounts.Add(uid);
            redoUid=uid;
            redoMessage="无法核实上次重做记录，保留原片和已有副本。";
        }
        return false;
    }
    Button? redoAllButton,redoSelectedButton,cancelRedoButton,gpuResumeButton;
    TextBlock? redoProgress;
    internal string MosaicRedoStatus=>mosaicStop==null&&MosaicGpuSafety.Blocked?MosaicGpuSafety.Notice:
        redoUid>0&&redoUid==holdUid&&client?.Account?.Uid==redoUid?redoMessage:"";

    FrameworkElement MosaicRedoControls(){
        Button ActionButton(string id,string text){
            var button=HoldAction(id,text);
            AutomationProperties.SetAutomationId(button,id);
            AutomationProperties.SetName(button,text);
            return button;
        }
        redoAllButton=ActionButton("RedoAllMosaicPreviews","重做全部待审副本");
        redoSelectedButton=ActionButton("RedoSelectedMosaicPreviews","重做已选");
        cancelRedoButton=ActionButton("CancelMosaicRedos","取消整批");
        gpuResumeButton=ActionButton("ReviewMosaicGpuProtection","检查后解除显卡保护");
        gpuResumeButton.Click+=(_,_)=>{
            if(mosaicStop!=null||MosaicRedoBusy||!MosaicGpuSafety.Blocked)return;
            if(reviewWindow==null||MessageBox.Show(reviewWindow,
                "请先确认显卡驱动、温度和散热已恢复正常。解除后，运行中的全流程可以继续生成打码预览。仍有异常时请取消。\n\n是否解除本机打码保护？",
                "显卡保护",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            if(mosaicStop!=null||MosaicRedoBusy)return;
            if(MosaicGpuSafety.Acknowledge()){
                reviewNotice.Text="已解除保护。";
                redoMessage="";
            }else reviewNotice.Text="保护记录正在使用或无法核对，未解除。";
            RefreshMosaicList();
            ScheduleMosaic();
        };
        redoProgress=CreatorVisual.Text("");
        redoProgress.Name="MosaicRedoProgress";
        redoProgress.TextWrapping=TextWrapping.Wrap;
        AutomationProperties.SetAutomationId(redoProgress,"MosaicRedoProgress");
        AutomationProperties.SetName(redoProgress,"重做进度");
        void Request(bool all){
            var rows=RedoCandidates().Where(row=>all||redoSelection.Contains(row)).ToArray();
            if(!StartMosaicRedos(rows,true,out string message))reviewNotice.Text=message;
            else reviewNotice.Text="";
        }
        redoAllButton.Click+=(_,_)=>Request(true);
        redoSelectedButton.Click+=(_,_)=>Request(false);
        cancelRedoButton.Click+=(_,_)=>CancelMosaicRedos();
        RefreshMosaicRedoControls();
        return new StackPanel{Margin=new(0,8,0,4),Children={
            new WrapPanel{Children={redoAllButton,redoSelectedButton,cancelRedoButton,gpuResumeButton}},redoProgress}};
    }
    void CloseMosaicRedoControls(){
        redoAllButton=redoSelectedButton=cancelRedoButton=gpuResumeButton=null;
        redoProgress=null;
        redoSelection.Clear();
    }
    FrameworkElement MosaicRedoChoice(PostingHold item){
        var box=new CheckBox{Content="选中重做",Margin=new(0,4,0,0),IsChecked=redoSelection.Contains(item),
            IsEnabled=!MosaicRedoBusy&&CurrentMosaic(item)!=null};
        AutomationProperties.SetAutomationId(box,$"SelectMosaicRedo_{item.Collection}_{item.Episode}_{item.Aid}");
        AutomationProperties.SetName(box,HoldName(item)+" 选中重做");
        box.Checked+=(_,_)=>{redoSelection.Add(item);RefreshMosaicRedoControls();};
        box.Unchecked+=(_,_)=>{redoSelection.Remove(item);RefreshMosaicRedoControls();};
        return box;
    }
    IEnumerable<PostingHold> RedoCandidates()=>holdRows.Where(row=>SavedKey(row) is {} key&&mosaicCopies.ContainsKey(key))
        .OrderBy(HoldTitle).ThenBy(row=>row.Collection).ThenBy(row=>row.Episode);
    void RefreshMosaicRedoControls(){
        if(redoAllButton==null||redoSelectedButton==null||cancelRedoButton==null||redoProgress==null)return;
        var rows=RedoCandidates().ToArray();
        redoSelection.IntersectWith(rows);
        bool blocked=mosaicStop==null&&!MosaicRedoBusy&&MosaicGpuSafety.Blocked;
        if(gpuResumeButton!=null)gpuResumeButton.Visibility=blocked?Visibility.Visible:Visibility.Collapsed;
        bool available=!blocked&&!closed&&!MosaicRedoBusy&&mosaicStop==null&&reviewStop==null&&!holdBusy&&pendingHold==null&&MosaicSettingsReady;
        redoAllButton.IsEnabled=available&&rows.Length>0&&rows.All(x=>CurrentMosaic(x)!=null);
        redoSelectedButton.IsEnabled=available&&redoSelection.Count>0&&redoSelection.All(x=>CurrentMosaic(x)!=null);
        redoSelectedButton.Content=$"重做已选（{redoSelection.Count}）";
        cancelRedoButton.Visibility=MosaicRedoBusy?Visibility.Visible:Visibility.Collapsed;
        cancelRedoButton.IsEnabled=redoStop is {IsCancellationRequested:false};
        redoProgress.Text=blocked?MosaicGpuSafety.Notice:MosaicRedoStatus is {Length:>0} progress?progress:
            "只生成新的审阅副本。原片和停投状态保持不变，关闭窗口后继续处理。";
    }
    void CancelMosaicRedos(){
        if(redoStop==null)return;
        FinishRedoCheckpoint(true);
        redoStop.Cancel();
        redoMessage="正在取消整批，保留已完成的副本。";
        RefreshMosaicRedoControls();
    }
    internal bool TryRequestMosaicRedos(long collection,int[] episodes,out string message,string[]? hashes=null){
        if(!Dispatcher.CheckAccess()){message="请从工作台界面线程请求重做。";return false;}
        if(collection<=0||episodes is not {Length:>0}||episodes.Length>holdRows.Length||
            episodes.Any(ep=>ep<=0)||episodes.Distinct().Count()!=episodes.Length){
            message="请指定一个合集和不重复的待审集号。";return false;
        }
        var selected=new List<PostingHold>();
        foreach(int episode in episodes){
            if(holdRows.Where(h=>h.Collection==collection&&h.Episode==episode).ToArray() is not [var row]){
                message=$"第 {episode} 集没有唯一的当前停投回执，未加入队列。";return false;
            }
            selected.Add(row);
        }
        return StartMosaicRedos(selected.ToArray(),false,out message,hashes);
    }
    bool StartMosaicRedos(PostingHold[] selected,bool confirm,out string message,string[]? hashes=null,bool recovered=false){
        if(MosaicGpuSafety.Blocked){message=MosaicGpuSafety.Notice;return false;}
        message="请先同步账号目录，确认每集都有可用的待审副本。";
        if(closed||holdUid<=0||client?.Account?.Uid!=holdUid||client.ObservedDirectory is not {} directory||
            !NativeRepairPlan.Complete(directory)||selected.Length==0)return false;
        if(MosaicRedoBusy||mosaicStop!=null||reviewStop!=null||holdBusy||pendingHold!=null){
            message="已有打码或审阅任务，请完成后再重做。";return false;
        }
        if(!MosaicSettingsReady){message="请先保存有效的打码设置。";return false;}
        long uid=holdUid;
        try{
            var options=ActiveMosaicOptions();
            options=options with{Sticker=options.Sticker?.ToArray()};
            var jobs=new List<MosaicRedoJob>();
            foreach(var row in selected){
                if(CurrentMosaic(row) is not {} key||row.Receipt is not {} receipt||
                    receipt.Updated>directory.Captured||!holdRows.Contains(row)||
                    !mosaicCopies.TryGetValue(key,out var copy)||copy.Regions<=0||
                    !string.Equals(copy.Source,row.Review?.SeriesRound?.Source,StringComparison.OrdinalIgnoreCase)||
                    slot?.IsClaiming(row.Collection,row.Episode)==true||jobs.Any(job=>job.Key==key)){
                    message=HoldName(row)+"的回执或副本待核，整批未开始。";return false;
                }
                jobs.Add(new(key,row,copy,options with{ExpectedTraceHash=hashes?[jobs.Count]},recovered));
            }
            if(confirm){
                if(reviewWindow==null)return false;
                var names=string.Join("\n",jobs.Take(10).Select(job=>HoldName(job.Hold)));
                if(jobs.Count>10)names+=$"\n另有 {jobs.Count-10} 集";
                if(MessageBox.Show(reviewWindow,$"使用「{options.Style}」依次重做 {jobs.Count} 集？\n\n{names}\n\n"+
                    "只生成新的审阅副本，保留原片和上一份副本。不会恢复投稿。","确认重做待审副本",
                    MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes){
                    message="已取消，未加入重做队列。";return false;
                }
            }
            // A modal dialog runs a nested dispatcher loop. Re-read both the
            // identity and the exact receipts after confirmation, all or none.
            if(closed||MosaicRedoBusy||mosaicStop!=null||reviewStop!=null||holdBusy||pendingHold!=null||
                holdUid!=uid||client?.Account?.Uid!=uid||client.ObservedDirectory!=directory||!MosaicSettingsReady)return false;
            using var db=new Store(RuntimePaths.Database);
            var holds=db.PostingHolds(uid);
            foreach(var job in jobs){
                if(!holds.Contains(job.Hold)||!MatchesMosaicRedo(job)){
                    message=HoldName(job.Hold)+"的回执、目录或副本已变化，整批未开始。";return false;
                }
            }
            SaveRedoQueue(uid,jobs.Select(job=>MosaicRedoCheckpoint.Stamp(job.Hold,job.Previous,job.Options)).ToArray());
            redoUid=uid;
            redoStop=new CancellationTokenSource();
            redoPending.UnionWith(jobs.Select(job=>job.Key));
            redoSelection.Clear();
            message=redoMessage=$"已排队 {jobs.Count} 集 · {options.Style}。只生成审阅副本，不恢复投稿。";
            _=RunMosaicRedos(jobs,redoStop);
            return true;
        }catch(Exception ex)when(ex is not OutOfMemoryException){
            message="无法核实当前打码设置、回执或副本，未开始重做。";return false;
        }
    }
    bool MatchesMosaicRedo(MosaicRedoJob job)=>holdRows.Contains(job.Hold)&&CurrentMosaic(job.Hold)==job.Key&&
        slot?.IsClaiming(job.Hold.Collection,job.Hold.Episode)!=true&&
        mosaicCopies.GetValueOrDefault(job.Key)==job.Previous&&AnimeMosaic.SavedPreview(job.Hold)==job.Previous;

    async Task RunMosaicRedos(List<MosaicRedoJob> jobs,CancellationTokenSource batch){
        int done=0,failed=0;
        try{
            await Task.Yield();
            foreach(var job in jobs){
                if(MosaicGpuSafety.Blocked)break;
                if(batch.IsCancellationRequested||closed||client?.Account?.Uid!=job.Key.Uid||holdUid!=job.Key.Uid)break;
                currentRedo=job;
                try{
                    currentRedoStamp=MosaicRedoCheckpoint.Stamp(job.Hold,job.Previous,job.Options);
                    // A normal directory refresh can overlap the end of a
                    // long render. Wait for that same account before deciding
                    // whether the next exact hold is still current.
                    if(client?.ObservedDirectory==null){
                        redoMessage=$"等待当前账号完成目录同步 · {HoldName(job.Hold)}";
                        RefreshMosaicRedoControls();
                        for(int i=0;i<180&&client?.ObservedDirectory==null&&client?.Account?.Uid==job.Key.Uid&&
                            holdUid==job.Key.Uid&&!closed;i++)await Task.Delay(1000,batch.Token);
                    }
                    if(batch.IsCancellationRequested||closed||client?.Account?.Uid!=job.Key.Uid||holdUid!=job.Key.Uid)break;
                    redoMessage=$"正在重做 {done+failed+1}/{jobs.Count} · {HoldName(job.Hold)} · {job.Options.Style}";
                    RefreshMosaicList();
                    if(holdBusy||pendingHold!=null||!MatchesMosaicRedo(job)){
                        mosaicNotes[job.Key]="当前回执或副本已变化，已跳过。";
                    }else await MosaicPostingHold(true,job.Hold);
                    if(mosaicCopies.TryGetValue(job.Key,out var updated)&&updated.File!=job.Previous.File)done++;
                    else if(!batch.IsCancellationRequested)failed++;
                }catch(OperationCanceledException)when(batch.IsCancellationRequested){break;}
                catch(Exception ex)when(ex is not OutOfMemoryException){
                    failed++;
                    if(holdUid==job.Key.Uid)mosaicNotes[job.Key]="未能重做本集，已保留原片与旧副本。";
                }finally{FinishOrProtect(false,batch.IsCancellationRequested);redoPending.Remove(job.Key);currentRedo=null;}
            }
        }finally{
            int left=jobs.Count-done-failed;
            FinishOrProtect(true,batch.IsCancellationRequested);
            redoMessage=$"重做完成 {done}/{jobs.Count} 集"+(failed>0?$"，未完成 {failed} 集":"")+
                (left>0?$"，已取消 {left} 集":"")+"。请逐集审阅，未替换原片或恢复投稿。";
            redoPending.Clear();
            redoStop=null;
            batch.Dispose();
            if(!closed){RefreshMosaicList();UpdatePostingHoldControls();ScheduleMosaic();}
        }
    }
    static async Task<FileStream> PinMosaicRedo(string path,string digest,CancellationToken ct){
        MediaEngine.RejectLinks(path);
        var pin=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,131072,
            FileOptions.Asynchronous|FileOptions.SequentialScan);
        try{
            Store.CheckMosaicFile(pin);
            if(!Convert.ToHexString(await SHA256.HashDataAsync(pin,ct).ConfigureAwait(false))
                .Equals(digest,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("原片或上一份打码副本已变化，未重做。");
            return pin;
        }catch{pin.Dispose();throw;}
    }
}
