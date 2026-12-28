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
        if(mosaicScheduled||closed||mosaicStop!=null||holdBusy||pendingHold!=null||!ContinuousRunning||
           CreatorProfile.Paused||VerificationPending||!RuntimePaths.IsInstalled)return;
        mosaicScheduled=true;
        _=Dispatcher.InvokeAsync(async ()=>{
            mosaicScheduled=false;
            if(closed||mosaicStop!=null||holdBusy||pendingHold!=null||slot is not {Continuous:true} permit||
                CreatorProfile.Paused||VerificationPending)return;
            foreach(var item in holdRows){
                if(item is not {SeriesEnabled:true,Policy:not null,Review.SeriesRound:not null}||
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
    string mosaicMessage="";

    FrameworkElement MosaicPanel(){
        mosaicHold.Click+=async(_,_)=>await MosaicPostingHold(false);
        redoMosaic.Click+=async(_,_)=>await MosaicPostingHold(true);
        cancelMosaic.Click+=(_,_)=>{mosaicStop?.Cancel();cancelMosaic.IsEnabled=false;};
        IdentityChanged+=owner=>{
            if(owner?.Uid==lastMosaic?.Uid&&!closed)return;
            mosaicStop?.Cancel();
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
        var key=CurrentMosaic(item);
        var copy=key is {} episode?mosaicCopies.GetValueOrDefault(episode):null;
        bool ready=copy!=null;
        bool busy=mosaicStop!=null;
        mosaicHold.Visibility=!asking&&item is {Episode:>0,RequiresManualCheck:true}?Visibility.Visible:Visibility.Collapsed;
        mosaicHold.IsEnabled=key!=null&&!holdBusy&&!busy;
        mosaicHold.Content=ready?"复核打码副本":"一键打码";
        mosaicHold.ToolTip=ready?"重新预览本集副本。替换原片须先核对目录和停投状态。":
            "本机检查整集，生成独立副本。确认后可按原分段方案恢复本集，其他稿件继续上传。";
        cancelMosaic.Visibility=busy?Visibility.Visible:Visibility.Collapsed;
        cancelMosaic.IsEnabled=mosaicStop is {IsCancellationRequested:false};
        redoMosaic.Visibility=ready&&!busy&&!holdBusy&&!asking?Visibility.Visible:Visibility.Collapsed;
        bool mine=lastMosaic?.Uid==holdUid&&holdUid>0;
        mosaicStatus.Text=mine&&(busy||item==null||key==lastMosaic)&&mosaicMessage.Length>0?mosaicMessage:
            copy!=null?HoldName(item!)+" · 副本已保留，可重新复核。 "+copy.File:"";
        mosaicPanel.Visibility=(busy&&mine)||(!asking&&mosaicStatus.Text.Length>0)?Visibility.Visible:Visibility.Collapsed;
    }

    async Task MosaicPostingHold(bool regenerate,PostingHold? automatic=null){
        if(holdBusy||pendingHold!=null||mosaicStop!=null||(automatic??holdTable.SelectedItem) is not PostingHold item||
           CurrentMosaic(item) is not {} key||client?.ObservedDirectory is not {} directory)return;
        var permit=automatic==null?null:slot;
        var label=HoldName(item);
        lastMosaic=key;
        if(regenerate)mosaicCopies.Remove(key);
        using var stop=new CancellationTokenSource();
        mosaicStop=stop;
        var token=stop.Token;
        if(automatic==null){inspectedHold=null;holdResult="";}
        UpdatePostingHoldControls();
        void Report(string message){
            if(!closed&&client?.Account?.Uid==key.Uid)mosaicStatus.Text=mosaicMessage=label+" · "+message;
        }
        bool Selected()=>CurrentMosaic(holdTable.SelectedItem as PostingHold)==key;
        try{
            if(!mosaicCopies.TryGetValue(key,out var copy)){
                Report("核对本集原片与退回回执…");
                var progress=new Progress<string>(message=>{
                    if(ReferenceEquals(mosaicStop,stop)&&!token.IsCancellationRequested)Report(message);
                });
                // This job reads a snapshot and writes an isolated copy only.
                // Never borrow Run's account lease, timer or workflow cancellation.
                copy=await Task.Run(async ()=>{
                    (string File,string Ffmpeg) input;
                    using(var db=new Store(RuntimePaths.Database)){
                        if(automatic!=null&&(permit==null||permit!=slot||!permit.CoversMosaic(db,key.Uid,item)))
                            throw new InvalidDataException("本集暂未获得当前流程授权。");
                        input=db.MosaicInput(key.Uid,item,directory,token);
                    }
                    var result=await AnimeMosaic.PrepareAsync(input.File,input.Ffmpeg,item,regenerate,progress,token);
                    if(!string.IsNullOrWhiteSpace(result.File)&&result.Source!=input.File)
                        throw new InvalidDataException("打码副本与本集原片不符。");
                    return result;
                },token);
                token.ThrowIfCancellationRequested();
                if(string.IsNullOrWhiteSpace(copy.File)||copy.Regions<=0){
                    mosaicAttempts[key]=DateTimeOffset.MaxValue;
                    Report(copy.Summary+" 未生成可用副本，请人工检查并更换素材。本集仍停投。");
                    return;
                }
            }
            if(!Path.IsPathFullyQualified(copy.File)||!Path.GetExtension(copy.File).Equals(".mp4",StringComparison.OrdinalIgnoreCase)||
               Path.GetFullPath(copy.File).Equals(Path.GetFullPath(copy.Source),StringComparison.OrdinalIgnoreCase)||
               string.Equals(copy.SourceHash,copy.ResultHash,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("未核实打码副本与所选单集的对应关系。");
            MediaEngine.RejectLinks(copy.File);
            Report("正在核对打码副本…");
            SeriesUiContext context;
            PostingHold current;
            NativeAutoSlot? grant=null;
            using(var pin=new FileStream(copy.File,FileMode.Open,FileAccess.Read,FileShare.Read,65536,true)){
                await VerifyMosaic(pin,copy,token);
                token.ThrowIfCancellationRequested();
                mosaicCopies[key]=copy;
                Report("副本已保留。选中本集可复核，原片未替换。 "+copy.File);
                if(automatic!=null)return;
                if(!Selected()||!mosaicHold.IsVisible||holdBusy||pendingHold!=null||holdTable.SelectedItem is not PostingHold selected||
                   client is not {Account:{} active,ObservedDirectory:{} snapshot})return;
                current=selected;
                context=new(active,snapshot);
                if(slot is {Continuous:true} live&&current is {SeriesEnabled:true,Policy:not null,Review.SeriesRound:not null}
                    &&live.HasCollection(current.Collection)&&!CreatorProfile.Paused&&!VerificationPending)
                    grant=live;
                string block=HoldBlock();
                if(grant!=null)block="";
                cancelMosaic.Content="关闭复核";
                if(!await ConfirmMosaic(current,copy,block,grant!=null,token)||block.Length!=0)return;
            }
            token.ThrowIfCancellationRequested();
            if(grant!=null){
                if(!Selected()||holdTable.SelectedItem is not PostingHold again||again!=current||
                   !ReferenceEquals(client?.Account,context.Owner)||client?.ObservedDirectory is not {} latest||
                   holdBusy||pendingHold!=null||VerificationPending||slot!=grant)
                    throw new InvalidDataException("本集退回记录、账号或投稿授权已变化，请重新复核。");
                string backup="";
                cancelMosaic.Content="取消核对";
                Report("正在备份、核对并恢复本集分 P…");
                try{
                    await Task.Run(async ()=>{
                        void Check(){
                            if(closed||slot!=grant||!ReferenceEquals(client?.Account,context.Owner)||
                               !ReferenceEquals(client?.ObservedDirectory,latest)||CreatorProfile.Paused||VerificationPending)
                                throw new InvalidDataException("工作台或目录已变化，请重新同步并核对。");
                        }
                        using var db=new Store(RuntimePaths.Database);
                        await db.ResumeMosaicInFlow(key.Uid,current,latest,grant,copy,path=>backup=path,Check,token);
                    },token);
                }catch(Exception ex)when(ex is not OutOfMemoryException){
                    Report((ex is OperationCanceledException?"已取消核对。":ex.Message)+
                        (backup==""?" 原片未替换。":" 已替换原片，备份  "+backup)+" 本集未恢复。");
                    return;
                }finally{if(backup!="")mosaicCopies.Remove(key);}
                Report("已恢复本集分 P，等待自动排片和原稿权限复核。原片备份  "+backup);
                if(!closed&&client?.Account?.Uid==key.Uid){
                    status.Text=mosaicMessage;
                    renderReady=true;
                    using var db=new Store(RuntimePaths.Database);
                    UpdateReviews(db,key.Uid);
                }
                return;
            }
            if(!Selected()||!ReferenceEquals(holdTable.SelectedItem,current)||!ReferenceEquals(client?.Account,context.Owner)||
               !ReferenceEquals(client?.ObservedDirectory,context.Directory)||HoldBlock().Length!=0||holdBusy||pendingHold!=null)
                throw new InvalidDataException("账号、目录或任务状态已变化。请重新选择本集并复核副本。");
            mosaicStop=null;
            await ApplyMosaic(current,key,context,copy);
        }catch(OperationCanceledException){mosaicAttempts[key]=DateTimeOffset.MaxValue;Report("打码已取消。本集仍停投。");}
        catch(Exception ex)when(ex is not OutOfMemoryException){Report(ex.Message+" 本集仍停投。");}
        finally{
            mosaicStop=null;
            cancelMosaic.Content="取消打码";
            UpdatePostingHoldControls();
            ScheduleMosaic();
        }
    }

    static async Task VerifyMosaic(FileStream pin,AnimeMosaicResult copy,CancellationToken token){
        var hash=Convert.ToHexString(await SHA256.HashDataAsync(pin,token));
        if(!hash.Equals(copy.ResultHash,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("打码结果已变化，请重新打码。");
    }

    async Task ApplyMosaic(PostingHold item,MosaicKey key,SeriesUiContext context,AnimeMosaicResult copy){
        var owner=context.Owner;
        var directory=context.Directory;
        string outcome="",backup="";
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
                        var source=work.MosaicInput(owner.Uid,item,directory,token);
                        if(source.File!=copy.Source)throw new InvalidDataException("本集原片已变动，请重新打码。");
                        var version=Version(work);
                        backup=await AnimeMosaic.ApplyAsync(copy,token,()=>{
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
                    token.ThrowIfCancellationRequested();
                    if(!Selected())throw new InvalidDataException("所选单集已变化，请重新核对。");
                    if(holdSplit.TryRead(out var recipe,out _)&&recipe==null)holdSplit.LoadRecipe(EpisodeSplit.DefaultSeries);
                    inspectedHold=inspection;
                    outcome="新素材已核对。请检查分 P 设置，再点“换源恢复”并确认。";
                }catch(OperationCanceledException){outcome="已取消处理。";}
                catch(Exception ex)when(ex is not OutOfMemoryException){outcome=ex.Message;}
            });
        }finally{
            holdBusy=false;
            if(backup.Length!=0)mosaicCopies.Remove(key);
            if(client?.Account?.Uid==owner.Uid){
                mosaicStatus.Text=mosaicMessage=HoldName(item)+(backup.Length==0?" · 原片未替换，副本已保留。":" · 已替换原片。独立备份  "+backup);
                if(Selected()){
                    status.Text=(outcome.Length==0?status.Text:outcome)+" 本集仍停投。";
                    holdResult=status.Text+"\n"+mosaicStatus.Text+"\n打码副本  "+copy.File;
                }
            }
            UpdatePostingHoldControls();
        }
    }

    async Task<bool> ConfirmMosaic(PostingHold item,AnimeMosaicResult copy,string block,bool rejoin,CancellationToken ct){
        var dialog=new Window{
            Title="复核打码副本",Owner=Window.GetWindow(this),WindowStartupLocation=WindowStartupLocation.CenterOwner,
            Width=580,Height=405,MinWidth=370,MinHeight=260,ShowInTaskbar=false
        };
        CreatorVisual.WindowStyle(dialog);
        var preview=HoldAction("PreviewMosaic","预览打码副本");
        var apply=HoldAction("ApplyMosaic",rejoin?"备份换片并恢复分 P":"备份并替换原片");
        var cancel=HoldAction("KeepMosaicHold","保留副本，暂不替换");
        var checkedCopy=new CheckBox{Name="ReviewedMosaic",IsEnabled=false,Margin=new(0,12,0,0),
            Content=CreatorVisual.Text("我已看过打码副本，确认需要遮挡的片段都已处理。",CreatorVisual.Ink)};
        var notice=CreatorVisual.Text("自动识别可能漏掉或遮错画面。请检查整集，特别是被退回的片段。",CreatorVisual.Danger);
        var details=new StackPanel{Children={
            CreatorVisual.Heading("\uE8B2",HoldName(item)),
            CreatorVisual.Text($"{item.ReviewResult}  ·  av{item.Aid}  ·  {copy.Regions} 个区域",CreatorVisual.Ink,14,true),
            CreatorVisual.Text(copy.Summary),
            new TextBox{Text=copy.File,IsReadOnly=true,TextWrapping=TextWrapping.Wrap,Margin=new(0,8,0,8),
                ToolTip="本次生成的打码副本路径，可复制"},
            notice,checkedCopy,
            CreatorVisual.Text(rejoin?"确认后备份原片并核对新素材。本集按原分段方案回到正在运行的分 P 队列，优先核对原稿换源权限。":
                block.Length==0?"确认替换会单独备份原片并核对新素材。本集继续停投，需另行确认恢复。":
                block+" 副本已保留。空闲后重新同步，选中本集点击“复核打码副本”再确认替换。")
        }};
        var actions=new WrapPanel{Margin=new(0,12,0,0),Children={preview,cancel,apply}};
        DockPanel.SetDock(actions,Dock.Bottom);
        dialog.Content=new DockPanel{Margin=new(14),Children={actions,CreatorVisual.Card(new ScrollViewer{
            Content=details,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,VerticalScrollBarVisibility=ScrollBarVisibility.Auto})}};
        CreatorVisual.SetAction(preview,true);
        var result=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool confirmed=false;
        apply.IsEnabled=false;
        cancel.Click+=(_,_)=>dialog.Close();
        dialog.PreviewKeyDown+=(_,e)=>{if(e.Key==System.Windows.Input.Key.Escape)dialog.Close();};
        dialog.Closed+=(_,_)=>result.TrySetResult(confirmed);
        if(block.Length!=0)checkedCopy.Visibility=apply.Visibility=Visibility.Collapsed;
        preview.Click+=(_,_)=>{
            checkedCopy.IsChecked=false;
            checkedCopy.IsEnabled=false;
            try{
                ct.ThrowIfCancellationRequested();
                using var player=Process.Start(new ProcessStartInfo(copy.File){UseShellExecute=true});
                checkedCopy.IsEnabled=block.Length==0;
                notice.Text=block.Length==0?"请检查整集。确认遮挡完整后关闭播放器，再勾选下方确认项。":
                    "自动识别可能漏掉或遮错画面。请核对整集。本集仍停投。";
            }catch(Exception ex)when(ex is not OutOfMemoryException){
                notice.Text="无法打开打码副本，请检查默认播放器。未替换原片。";
            }
        };
        checkedCopy.Checked+=(_,_)=>apply.IsEnabled=checkedCopy.IsEnabled;
        checkedCopy.Unchecked+=(_,_)=>apply.IsEnabled=false;
        apply.Click+=(_,_)=>{
            if(block.Length!=0||checkedCopy is not {IsEnabled:true,IsChecked:true}||ct.IsCancellationRequested)return;
            confirmed=true;
            dialog.Close();
        };
        using var registration=ct.Register(()=>dialog.Dispatcher.InvokeAsync(()=>{if(dialog.IsVisible)dialog.Close();}));
        ct.ThrowIfCancellationRequested();
        dialog.Show();
        return await result.Task;
    }
}
