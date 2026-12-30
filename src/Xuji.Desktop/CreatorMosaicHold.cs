using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class CreatorWorkspace {
    // A copy is only a preview for this account and rejected submission.
    // It never doubles as the operator's permission to resume an episode.
    readonly record struct MosaicKey(long Uid,string Show,int Subject,string Digest,NativeReview Review);
    readonly Dictionary<MosaicKey,AnimeMosaicResult> mosaicCopies=new();
    readonly Dictionary<MosaicKey,DateTimeOffset> mosaicAttempts=new();
    bool mosaicScheduled;
    void ScheduleMosaic(){
        if(mosaicScheduled||closed||MosaicRedoBusy||mosaicStop!=null||holdBusy||pendingHold!=null||!ContinuousRunning||
           CreatorProfile.Paused||VerificationPending||!RuntimePaths.IsInstalled)return;
        mosaicScheduled=true;
        _=Dispatcher.InvokeAsync(async ()=>{
            mosaicScheduled=false;
            if(closed||MosaicRedoBusy||mosaicStop!=null||holdBusy||pendingHold!=null||slot is not {Continuous:true} permit||
                CreatorProfile.Paused||VerificationPending)return;
            if(MosaicGpuSafety.Blocked){RefreshMosaicRedoControls();return;}
            if(RecoverInterruptedRedos())return;
            foreach(var item in holdRows){
                if(item is not {SeriesEnabled:true,RequiresManualCheck:true}||
                   CurrentMosaic(item) is not {} key||mosaicCopies.ContainsKey(key)||
                   !permit.HasCollection(item.Collection)||permit.IsClaiming(item.Collection,item.Episode)||
                   mosaicAttempts.GetValueOrDefault(key)>DateTimeOffset.UtcNow)continue;
                mosaicAttempts[key]=DateTimeOffset.UtcNow.AddMinutes(30);
                await MosaicPostingHold(false,item);
                break;
            }
        },System.Windows.Threading.DispatcherPriority.Background);
    }
    readonly Button cancelMosaic=HoldAction("CancelMosaic","取消打码");
    readonly Button redoMosaic=HoldAction("RedoMosaic","重新打码");
    readonly TextBlock mosaicStatus=CreatorVisual.Text("");
    readonly DockPanel mosaicPanel=new(){Margin=new(0,0,0,5)};
    CancellationTokenSource? mosaicStop;
    MosaicKey? lastMosaic;
    bool MosaicPreviewBusy(MosaicKey key)=>mosaicStop!=null&&lastMosaic==key||redoPending.Contains(key);
    string mosaicMessage="";
    CancellationTokenSource? reviewStop;

    FrameworkElement MosaicPanel(){
        mosaicHold.Click+=async(_,_)=>await MosaicPostingHold(false);
        redoMosaic.Click+=async(_,_)=>await MosaicPostingHold(true);
        cancelMosaic.Click+=(_,_)=>{CancelCurrentPreview();cancelMosaic.IsEnabled=false;};
        IdentityChanged+=owner=>{
            if(owner?.Uid!=redoUid||closed){
                CancelMosaicRedos();
                redoSelection.Clear();
                redoUid=0;
            }
            if(owner?.Uid!=holdUid||closed){
                reviewStop?.Cancel();
                reviewWindow?.Close();
            }
            if(owner?.Uid==lastMosaic?.Uid&&!closed)return;
            CancelCurrentPreview();
            mosaicStatus.Text=mosaicMessage="";
        };
        mosaicStatus.Name="MosaicStatus";
        mosaicStatus.TextWrapping=TextWrapping.NoWrap;
        mosaicStatus.TextTrimming=TextTrimming.CharacterEllipsis;
        mosaicStatus.SetBinding(ToolTipProperty,new System.Windows.Data.Binding(nameof(TextBlock.Text)){Source=mosaicStatus});
        mosaicPanel.Children.Add(cancelMosaic);mosaicPanel.Children.Add(redoMosaic);mosaicPanel.Children.Add(mosaicStatus);
        return mosaicPanel;
    }

    MosaicKey? CurrentMosaic(PostingHold? item){
        if(item is not {Episode:>0,RequiresManualCheck:true,CheckBlock.Length:0,Review:{} review,Receipt:{} receipt}||
           item is {RemovedOriginal:true,SeriesEnabled:false}||closed||holdUid<=0||review.Uid!=holdUid||receipt.Uid!=holdUid||
           client is not {Account:{} owner,ObservedDirectory:{} directory}||owner.Uid!=holdUid||
           !NativeRepairPlan.Complete(directory))return null;
        return new(holdUid,item.ShowId,item.Subject,receipt.Sha256,review);
    }

    void UpdateMosaicControls(PostingHold? item,bool asking){
        var key=SavedKey(item);
        var copy=key is {} episode?mosaicCopies.GetValueOrDefault(episode):null;
        bool ready=copy!=null;
        bool busy=mosaicStop!=null;
        mosaicHold.Visibility=!asking&&item is {Episode:>0,RequiresManualCheck:true}?Visibility.Visible:Visibility.Collapsed;
        mosaicHold.IsEnabled=!holdBusy&&reviewStop==null&&
            (ready?key is {} current&&!MosaicPreviewBusy(current):!busy&&!MosaicRedoBusy&&CurrentMosaic(item)!=null);
        mosaicHold.Content=ready?"复核打码副本":"一键打码";
        mosaicHold.ToolTip=ready&&key is {} pending&&MosaicPreviewBusy(pending)?"本集正在排队或重做，请在完成后审阅新副本。":
            ready?"重新预览本集副本。替换原片须先核对目录和停投状态。":
            "本机检查整集，生成独立副本。审阅窗会显示确认后的投稿方式，其他稿件继续上传。";
        cancelMosaic.Visibility=busy?Visibility.Visible:Visibility.Collapsed;
        cancelMosaic.IsEnabled=mosaicStop is {IsCancellationRequested:false};
        redoMosaic.Visibility=ready&&CurrentMosaic(item)!=null&&reviewStop==null&&!busy&&!MosaicRedoBusy&&!holdBusy&&!asking?Visibility.Visible:Visibility.Collapsed;
        bool mine=lastMosaic?.Uid==holdUid&&holdUid>0;
        mosaicStatus.Text=mine&&(busy||item==null||key==lastMosaic)&&mosaicMessage.Length>0?mosaicMessage:
            copy!=null?HoldName(item!)+" · 副本已保留，可重新复核。 "+copy.File:"";
        mosaicPanel.Visibility=(busy&&mine)||(!asking&&mosaicStatus.Text.Length>0)?Visibility.Visible:Visibility.Collapsed;
    }

    async Task MosaicPostingHold(bool regenerate,PostingHold? automatic=null){
        if(automatic==null&&!regenerate&&holdTable.SelectedItem is PostingHold row&&
           SavedKey(row) is {} selectedKey&&mosaicCopies.TryGetValue(selectedKey,out var ready)){
            if(reviewStop!=null||MosaicPreviewBusy(selectedKey))return;
            OpenMosaicReview();
            await ReviewSavedMosaic(row,selectedKey,ready);
            return;
        }
        if(holdBusy||pendingHold!=null||mosaicStop!=null||(automatic??holdTable.SelectedItem) is not PostingHold item||
           CurrentMosaic(item) is not {} key||client?.ObservedDirectory is not {} directory)return;
        var redo=currentRedo;
        if(MosaicGpuSafety.Blocked){
            reviewNotice.Text=MosaicGpuSafety.Notice;
            mosaicStatus.Text=MosaicGpuSafety.Notice;
            RefreshMosaicRedoControls();
            return;
        }
        if(regenerate&&redo==null&&reviewStop!=null)return;
        if(MosaicRedoBusy&&(!regenerate||automatic==null||redo==null||redo.Key!=key||redo.Hold!=item||
            redoStop is not {IsCancellationRequested:false}))return;
        var permit=automatic==null?null:slot;
        var label=HoldName(item);
        lastMosaic=key;
        using var stop=redo!=null&&redoStop!=null?CancellationTokenSource.CreateLinkedTokenSource(redoStop.Token):new CancellationTokenSource();
        mosaicStop=stop;
        var token=stop.Token;
        AnimeMosaicResult? openAfterCompletion=null;
        if(automatic==null){inspectedHold=null;holdResult="";}
        UpdatePostingHoldControls();
        RefreshMosaicList();
        void Report(string message){
            if(!closed&&client?.Account?.Uid==key.Uid){
                mosaicStatus.Text=mosaicMessage=label+" · "+message;
                mosaicNotes[key]=message;
                if(progressLabel!=null&&progressKey==key)progressLabel.Text=message;
            }
        }

        try{
            if(!mosaicCopies.TryGetValue(key,out var copy)||regenerate){
                var options=redo?.Options??ActiveMosaicOptions();
                if(regenerate&&redo==null&&copy is {Regions:>0}){
                    currentRedoStamp=MosaicRedoCheckpoint.Stamp(item,copy,options);
                    SaveRedoQueue(key.Uid,[currentRedoStamp]);
                }
                Report("核对本集原片与退回回执…");
                var progress=new Progress<string>(message=>{
                    if(ReferenceEquals(mosaicStop,stop)&&!token.IsCancellationRequested)Report(message);
                });
                // This job reads a snapshot and writes an isolated copy only.
                // Never borrow Run's account lease, timer or workflow cancellation.
                copy=await Task.Run(async ()=>{
                    (string File,string Ffmpeg) input;
                    using(var db=new Store(RuntimePaths.Database)){
                        if(automatic!=null&&(!regenerate||redo?.Recovered==true)&&
                            (permit==null||permit!=slot||!permit.CoversMosaic(db,key.Uid,item)))
                            throw new InvalidDataException("本集暂未获得当前流程授权。");
                        input=db.MosaicInput(key.Uid,item,directory,token);
                    }
                    if(redo!=null&&(input.File!=redo.Previous.Source||AnimeMosaic.SavedPreview(item)!=redo.Previous))
                        throw new InvalidDataException("本集原片或待审副本已变化，未重做。");
                    using var original=redo==null?null:await PinMosaicRedo(input.File,redo.Previous.SourceHash,token);
                    using var previous=redo==null?null:await PinMosaicRedo(redo.Previous.File,redo.Previous.ResultHash,token);
                    var result=await AnimeMosaic.PrepareAsync(input.File,input.Ffmpeg,item,regenerate,progress,token,options);
                    if(!string.IsNullOrWhiteSpace(result.File)&&result.Source!=input.File)
                        throw new InvalidDataException("打码副本与本集原片不符。");
                    return result;
                },token);
                if(closed||holdUid!=key.Uid||client?.Account?.Uid!=key.Uid||!holdRows.Contains(item))return;
                // Both individual and batch cancellation can race the index swap.
                if(token.IsCancellationRequested&&copy.Regions>0&&AnimeMosaic.SavedPreview(item)==copy){
                    mosaicCopies[key]=copy;
                    Report("本集副本已保存，等待审阅，未替换原片。");
                    return;
                }
                token.ThrowIfCancellationRequested();
                if(string.IsNullOrWhiteSpace(copy.File)||copy.Regions<=0){
                    mosaicAttempts[key]=DateTimeOffset.MaxValue;
                    Report(copy.Summary+" 未生成可用副本，请人工检查并更换素材。本集仍停投。");
                    return;
                }
            }
            token.ThrowIfCancellationRequested();
            mosaicCopies[key]=copy;
            Report("已完成，打开“打码审阅”查看。原片未替换。");
            if(automatic==null&&redo==null)openAfterCompletion=copy;
        }catch(OperationCanceledException){mosaicAttempts[key]=DateTimeOffset.MaxValue;Report("打码已取消。本集仍停投。");}
        catch(Exception ex)when(ex is not OutOfMemoryException){Report(ex.Message+" 本集仍停投。");}
        finally{
            if(redo==null&&regenerate)FinishOrProtect(true,token.IsCancellationRequested);
            mosaicStop=null;
            cancelMosaic.Content="取消打码";
            RefreshMosaicList();
            UpdatePostingHoldControls();
            ScheduleMosaic();
        }
        // A successful single render can open its newly committed copy only
        // after relinquishing the render slot. Other episodes can now run.
        if(openAfterCompletion!=null)await ReviewSavedMosaic(item,key,openAfterCompletion);
    }

    static async Task VerifyMosaic(FileStream pin,AnimeMosaicResult copy,CancellationToken token){
        var hash=Convert.ToHexString(await SHA256.HashDataAsync(pin,token));
        if(!hash.Equals(copy.ResultHash,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("打码结果已变化，请重新打码。");
    }

    async Task ApplyMosaic(PostingHold item,MosaicKey key,SeriesUiContext context,AnimeMosaicResult copy,
        MosaicPostingPlan? plan){
        var owner=context.Owner;
        var directory=context.Directory;
        string outcome="",backup="";
        bool resumed=false;
        bool Selected()=>!closed&&ReferenceEquals(holdTable.SelectedItem,item)&&ReferenceEquals(client?.Account,owner)&&
            ReferenceEquals(client?.ObservedDirectory,directory)&&holdUid==owner.Uid;
        inspectedHold=null;holdBusy=true;
        holdMessage.Text="正在复核回执、备份原片并核对替换后的素材…";
        try{
            await Run(async token=>{
                step=new("核对打码副本",0,item.Episode);
                string Version(Store work){
                    RecheckSeriesUi(work,context,token);
                    if(directory.Captured>DateTimeOffset.UtcNow||DateTimeOffset.UtcNow-directory.Captured>TimeSpan.FromMinutes(40))
                        throw new InvalidDataException("账号目录已过期，请重新同步后核对本集。");
                    return PostingHoldVersion(work,owner.Uid,work.PostingHolds(owner.Uid),
                        DirectoryVersion(owner.Uid,directory),AutoTailSettings.Read().Version);
                }
                try{
                    var inspection=await Task.Run(async ()=>{
                        using var work=new Store(RuntimePaths.Database);
                        var source=work.MosaicInput(owner.Uid,item,directory,token,plan?.Deletion);
                        if(source.File!=copy.Source)throw new InvalidDataException("本集原片已变动，请重新打码。");
                        var version=Version(work);
                        if(plan!=null){
                            await work.ApplyReviewedMosaicAsync(owner.Uid,item,directory,null,copy,plan,path=>backup=path,()=>{
                                if(Version(work)!=version)throw new InvalidDataException("审核记录或本集授权已变化。");
                            },token);
                            return null;
                        }
                        backup=await AnimeMosaic.ApplyCurrentAsync(item,copy,token,()=>{
                            if(Version(work)!=version||work.MosaicInput(owner.Uid,item,directory,token)!=source)
                                throw new InvalidDataException("目录或本集回执已变化，未替换原片。");
                        });
                        using var pin=File.OpenRead(source.File);
                        await VerifyMosaic(pin,copy,token);
                        var proof=await work.InspectPostingHoldAsync(owner.Uid,item,directory,token);
                        if(!proof.Changed||Version(work)!=version)
                            throw new InvalidDataException("核对期间回执或授权已变化，请重新同步并核对原片。");
                        return new HoldInspection(item,directory,proof.Version,version);
                    },token);
                    if(plan!=null){
                        resumed=true;
                        outcome="本集已恢复"+plan.Mode+"。启动全流程后将使用已审阅的新原片。";
                        using var db=new Store(RuntimePaths.Database);
                        UpdateReviews(db,owner.Uid);
                        return;
                    }
                    token.ThrowIfCancellationRequested();
                    if(!Selected())throw new InvalidDataException("所选单集已变化，请重新核对。");
                    inspectedHold=inspection;
                    outcome="新原片已核对。请按当前授权选择本集恢复方式。";
                }catch(OperationCanceledException){outcome="已取消处理。";}
                catch(Exception ex)when(ex is not OutOfMemoryException){outcome=ex.Message;}
            });
        }finally{
            holdBusy=false;
            if(backup.Length!=0)mosaicCopies.Remove(key);
            if(client?.Account?.Uid==owner.Uid){
                mosaicStatus.Text=mosaicMessage=HoldName(item)+(backup.Length==0?" · 原片未替换，副本已保留。":" · 已替换原片。独立备份  "+backup);
                if(resumed){
                    status.Text=reviewNotice.Text=outcome+" 原片备份  "+backup;
                }else if(Selected()){
                    status.Text=(outcome.Length==0?status.Text:outcome)+" 本集仍停投。";
                    holdResult=status.Text+"\n"+mosaicStatus.Text+"\n打码副本  "+copy.File;
                }
            }
            UpdatePostingHoldControls();
        }
    }

    async Task ReviewSavedMosaic(PostingHold current,MosaicKey key,AnimeMosaicResult copy){
        if(reviewStop!=null||closed||holdBusy||MosaicPreviewBusy(key)||client?.Account is not {} active||active.Uid!=key.Uid||
           !holdRows.Contains(current)||mosaicCopies.GetValueOrDefault(key)!=copy)return;
        using var stop=new CancellationTokenSource();
        reviewStop=stop;
        var token=stop.Token;
        void Report(string message){
            if(closed||client?.Account?.Uid!=key.Uid)return;
            reviewNotice.Text=HoldName(current)+" · "+message;
            mosaicNotes[key]=message;
        }
        void RequireCurrent(){
            token.ThrowIfCancellationRequested();
            if(!holdRows.Contains(current)||SavedKey(current)!=key||MosaicPreviewBusy(key)||mosaicCopies.GetValueOrDefault(key)!=copy)
                throw new InvalidDataException("本集状态已变化，请重新选择待审副本。");
            var latest=AnimeMosaic.SavedPreview(current);
            if(latest==copy)return;
            if(latest==null)mosaicCopies.Remove(key);
            else mosaicCopies[key]=latest;
            throw new InvalidDataException("本集待审副本已变化，未换片。请重新核对最新副本。");
        }
        try{
            RefreshMosaicList();
            UpdatePostingHoldControls();
            RequireCurrent();
            Report("正在核对打码副本…");
            if(!Path.IsPathFullyQualified(copy.File)||!Path.GetExtension(copy.File).Equals(".mp4",StringComparison.OrdinalIgnoreCase)||
               string.Equals(copy.SourceHash,copy.ResultHash,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("打码副本信息不完整。");
            MediaEngine.RejectLinks(copy.File);
            NativeAutoSlot? grant=null;
            var snapshot=client.ObservedDirectory;
            MosaicPostingPlan? plan=null;
            using(var pin=new FileStream(copy.File,FileMode.Open,FileAccess.Read,FileShare.Read,65536,true)){
                await VerifyMosaic(pin,copy,token);
                token.ThrowIfCancellationRequested();
                if(!holdRows.Contains(current)||client?.Account?.Uid!=key.Uid)return;
                if(slot is {Continuous:true} live&&current is {SeriesEnabled:true}
                    &&live.HasCollection(current.Collection)&&!CreatorProfile.Paused&&!VerificationPending)
                    grant=live;
                string block=grant!=null?"":HoldBlock();
                if(block==""&&current.SeriesEnabled){
                    if(snapshot==null)block="请等待账号目录同步。";
                    else try{
                        var deletion=current is {RequiresManualCheck:true,Policy:not null,Review.SeriesRound:not null}&&
                            !snapshot.Videos.Any(v=>v.Aid==current.Aid)&&!snapshot.Seasons.Any(s=>s.Members.Contains(current.Aid))?
                                await client.VerifyMosaicRemovalAsync(current,token):null;
                        RequireCurrent();
                        if(!ReferenceEquals(client.Account,active)||!ReferenceEquals(client.ObservedDirectory,snapshot))
                            throw new InvalidDataException("目录刚刚更新，请重新打开本集副本。");
                        plan=await Task.Run(()=>{
                            using var db=new Store(RuntimePaths.Database);
                            return db.MosaicPlan(key.Uid,current,snapshot,deletion);
                        },token);
                    }catch(Exception ex)when(ex is InvalidDataException or InvalidOperationException){
                        block=ex.Message;
                    }
                }
                var feedback=await Task.Run(()=>MosaicFeedback(current),token);
                RequireCurrent();
                Report("审阅中。请检查整集和平台标记片段。");
                if(!await MosaicPlayer.ReviewAsync(reviewWindow??Window.GetWindow(this),HoldName(current),
                    feedback,copy,block,grant!=null,token,plan)||block.Length!=0){
                    Report("已保留副本，本集仍停投。");return;
                }
            }
            RequireCurrent();
            if(grant!=null&&client?.ObservedDirectory==null){
                Report("正在等账号目录同步完成，再核对本集。");
                for(int i=0;i<180&&client?.ObservedDirectory==null&&slot==grant&&!closed;i++)await Task.Delay(1000,token);
            }
            if(!ReferenceEquals(client?.Account,active)||client.ObservedDirectory is not {} now||!holdRows.Contains(current))
                throw new InvalidDataException("目录或退回信息已变化，请刷新后重试。");
            RequireCurrent();
            if(plan?.Deletion is {} original){
                Report("再次核对已删除的原稿及分 P 编号…");
                var refreshed=await client.VerifyMosaicRemovalAsync(current,token);
                RequireCurrent();
                if(original.Post!=refreshed.Post||original.Cids!=refreshed.Cids||
                   !ReferenceEquals(client.Account,active)||!ReferenceEquals(client.ObservedDirectory,now))
                    throw new InvalidDataException("已删除原稿或账号目录已变化，未换片。");
                plan=plan with{Deletion=refreshed};
            }
            var context=new SeriesUiContext(client.Account,now);
            if(grant!=null){
                if(plan==null||!holdRows.Contains(current)||
                   !ReferenceEquals(client?.Account,context.Owner)||client?.ObservedDirectory is not {} latest||
                   holdBusy||pendingHold!=null||VerificationPending||slot!=grant)
                    throw new InvalidDataException("本集退回记录、账号或投稿授权已变化，请重新复核。");
                string backup="";
                Report("正在备份、核对并恢复本集"+plan.Mode+"…");
                try{
                    await Task.Run(async ()=>{
                        void Check(){
                            if(closed||slot!=grant||!ReferenceEquals(client?.Account,context.Owner)||
                               !ReferenceEquals(client?.ObservedDirectory,latest)||CreatorProfile.Paused||VerificationPending)
                                throw new InvalidDataException("工作台或目录已变化，请重新同步并核对。");
                        }
                        using var db=new Store(RuntimePaths.Database);
                        await db.ApplyReviewedMosaicAsync(key.Uid,current,latest,grant,copy,plan,path=>backup=path,Check,token);
                    },token);
                }catch(Exception ex)when(ex is not OutOfMemoryException){
                    Report((ex is OperationCanceledException?"已取消核对。":ex.Message)+
                        (backup==""?" 原片未替换。":" 已替换原片，备份  "+backup)+" 本集未恢复。");
                    return;
                }finally{if(backup!="")mosaicCopies.Remove(key);}
                Report("已恢复本集"+plan.Mode+(plan.Deletion!=null?"，将复核已删除原稿后另投。":"，等待自动排片和原稿权限复核。")+"原片备份  "+backup);
                if(!closed&&client?.Account?.Uid==key.Uid){
                    status.Text=reviewNotice.Text;
                    renderReady=true;
                    using var db=new Store(RuntimePaths.Database);
                    UpdateReviews(db,key.Uid);
                }
                return;
            }

            if(!ReferenceEquals(now,snapshot)||HoldBlock().Length!=0||holdBusy||pendingHold!=null)
                throw new InvalidDataException("账号、目录或任务状态已变化，请重新核对。");
            reviewWindow?.Close();
            SelectHeldEpisode(current);
            if(holdTable.SelectedItem is not PostingHold selected||selected!=current)
                throw new InvalidDataException("请选择当前停投集。");
            await ApplyMosaic(selected,key,context,copy,plan);
        }catch(OperationCanceledException){Report("审阅已取消。");}
        catch(Exception ex)when(ex is not OutOfMemoryException){Report(ex.Message);}
        finally{reviewStop=null;RefreshMosaicList();UpdatePostingHoldControls();}
    }
}
