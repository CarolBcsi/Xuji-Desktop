using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class CreatorWorkspace {
    readonly Dictionary<MosaicKey,string> mosaicNotes=new();
    Window? reviewWindow;
    readonly TextBlock reviewNotice=CreatorVisual.Text("");
    readonly StackPanel reviewRows=new();
    readonly Button reviewHome=HoldAction("MosaicReviewHome","打码审阅");
    readonly Button reviewShortcut=HoldAction("MosaicReviewHolds","打码审阅");
    TextBlock? progressLabel;
    MosaicKey? progressKey;

    FrameworkElement BuildDailyActions(Button holdsLink,Button batchLink){
        var space=HoldAction("ManageDiskSpace","空间管理");
        IdentityChanged+=user=>{storageWindow?.Close();WatchStorage(user?.Uid??0);};
        space.Click+=(_,_)=>OpenStorage();
        IdentifyMosaic(reviewHome,reviewHome.Name,"打开打码审阅");
        IdentifyMosaic(reviewShortcut,reviewShortcut.Name,"从停投名单打开打码审阅");
        reviewHome.Click+=(_,_)=>OpenMosaicReview();
        reviewShortcut.Click+=(_,_)=>OpenMosaicReview();
        reviewHome.Foreground=CreatorVisual.Accent;
        reviewHome.FontWeight=FontWeights.SemiBold;
        reviewHome.ToolTip=reviewShortcut.ToolTip="逐集查看打码进度、审阅副本或改用贴纸。播放不会恢复投稿。";
        var custom=HoldAction("OpenPostingSettings","自定义设置");
        custom.Click+=(_,_)=>{
            if(Window.GetWindow(this) is MainWindow home)home.ShowCustomSettings();
            else if(Window.GetWindow(this) is {} host)AutoTailOverview.Edit(host);
        };
        var ordering=HoldAction("QuickOrder","排片顺序");
        ordering.Click+=(_,_)=>ShowQueueTool(true);
        return new WrapPanel{Margin=new(0,0,0,6),Children={incidentHome,holdsLink,reviewHome,batchLink,ordering,custom,space}};
    }

    MosaicKey? SavedKey(PostingHold? item){
        if(item is not {Episode:>0,RequiresManualCheck:true,Review:{} review,Receipt:{} receipt}||
           closed||holdUid<=0||review.Uid!=holdUid||receipt.Uid!=holdUid||client?.Account?.Uid!=holdUid)return null;
        return new(holdUid,item.ShowId,item.Subject,receipt.Sha256,review);
    }

    void SyncMosaicPreviews(){
        var keys=new HashSet<MosaicKey>();
        foreach(var item in holdRows){
            if(SavedKey(item) is not {} key)continue;
            keys.Add(key);
            if(mosaicCopies.ContainsKey(key))continue;
            try{
                if(AnimeMosaic.SavedPreview(item) is {} copy)mosaicCopies[key]=copy;
            }catch(Exception ex)when(ex is not OutOfMemoryException){mosaicNotes[key]="读取副本失败。"+ex.Message;}
        }
        foreach(var key in mosaicCopies.Keys.Where(k=>!keys.Contains(k)).ToArray())mosaicCopies.Remove(key);
        foreach(var key in mosaicNotes.Keys.Where(k=>!keys.Contains(k)).ToArray())mosaicNotes.Remove(key);
        RefreshMosaicList();
    }

    void SelectHeldEpisode(PostingHold item){
        tabs.SelectedIndex=5;
        OpenPostingHolds();
        holdFilter.SelectedIndex=0;
        holdSearch.Clear();
        holdTable.SelectedItem=holdRows.FirstOrDefault(r=>r==item);
        if(holdTable.SelectedItem!=null)holdTable.ScrollIntoView(holdTable.SelectedItem);
    }

    static string MosaicFeedback(PostingHold current){
        string reason=current.Review?.Reason??current.Reason;
        if(current is not {Receipt:{} post,Review:{SeriesRound:not null} row})return reason;
        var marks=Regex.Matches(reason,@"P(?<p>\d{1,4})[（(](?<at>\d\d:\d\d:\d\d)[-–](?<end>\d\d:\d\d:\d\d)[）)]");
        if(marks.Count==0)return reason;
        using var db=new Store(RuntimePaths.Database);
        if(db.PriorSeriesParts(post,row) is not {Length:>0} parts)return reason;
        static string Stamp(double t)=>TimeSpan.FromSeconds(t).ToString(@"hh\:mm\:ss\.f");
        foreach(Match mark in marks){
            if(!int.TryParse(mark.Groups["p"].Value,out int number)||
               parts.SingleOrDefault(x=>x.Number==number) is not {} part||
               !TimeSpan.TryParse(mark.Groups["at"].Value,out var start)||
               !TimeSpan.TryParse(mark.Groups["end"].Value,out var end)||
               end<=start||end.TotalSeconds>part.Duration)continue;
            reason+=$"\n原片 {Stamp(part.Start+start.TotalSeconds)}–{Stamp(part.Start+end.TotalSeconds)}";
        }
        return reason;
    }

    internal string DailyMosaicLabel=>reviewHome.Content?.ToString()??"打码审阅";
    internal void OpenDailyHolds(){if(!closed&&pagePicker.IsEnabled){OpenPostPage(5);OpenPostingHolds();}}
    internal void OpenDailyBatch(){if(!closed&&pagePicker.IsEnabled)OpenPostPage(10);}
    internal void OpenMosaicReview(){
        if(closed)return;
        if(reviewWindow!=null){reviewWindow.WindowState=WindowState.Normal;reviewWindow.Activate();return;}
        var host=new Window{Title="打码审阅",Owner=Window.GetWindow(this),WindowStartupLocation=WindowStartupLocation.CenterOwner,
            Width=Math.Min(820,SystemParameters.WorkArea.Width),Height=Math.Min(660,SystemParameters.WorkArea.Height),
            MinHeight=370,MinWidth=500};
        CreatorVisual.WindowStyle(host);
        IdentifyMosaic(host,"MosaicReviewWindow","打码审阅");
        var body=new StackPanel{Margin=new(18,14,18,14)};
        body.Children.Add(CreatorVisual.Text("打码审阅",CreatorVisual.Ink,22,true));
        body.Children.Add(CreatorVisual.Text("先看整集副本，确认遮挡效果后再恢复本集。未确认前保留原片与停投状态。"));
        reviewNotice.Text="";
        body.Children.Add(MosaicOptionsPanel());
        body.Children.Add(MosaicRedoControls());
        var folder=Path.Combine(AppContext.BaseDirectory,"tools","mosaic");
        var names=new[]{"动漫主模型","通用辅助","动漫复核","人脸复核"};
        var installed=new[]{"model.onnx","640m.onnx","review_v010s.onnx","face_v14s.onnx"}.Select(name=>new FileInfo(Path.Combine(folder,name))).ToArray();
        string sizes=string.Join("    ",installed.Select((f,i)=>names[i]+(f.Exists?$" {f.Length/1048576d:N1} MiB":" 未安装")));
        var detail=AnimeMosaic.HighResolutionFile;
        var independent=AnimeMosaic.IndependentFile;
        string locations=folder;
        void AddModel(string label,string? path){
            if(path==null)return;
            locations+=Environment.NewLine+label+"模型  "+path;
            try{sizes+=$"    {label} {new FileInfo(path).Length/1048576d:N1} MiB";}
            catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){sizes+="    "+label+"暂不可读";}
        }
        AddModel("高清复核",detail);
        AddModel("独立抽查 Nevermore v2",independent);
        if(independent!=null&&detail==null)sizes+="（需安装高清复核模型）";
        var links=new WrapPanel{Margin=new(0,6,0,0)};
        void AddFolder(string id,string title,string directory,string tip){
            var button=HoldAction(id,title);
            IdentifyMosaic(button,id,title);
            button.ToolTip=tip;
            button.IsEnabled=Directory.Exists(directory);
            button.Click+=(_,_)=>{
                try{MediaEngine.RejectLinks(directory);Process.Start(new ProcessStartInfo(directory){UseShellExecute=true});}
                catch(Exception error)when(error is not OutOfMemoryException){reviewNotice.Text=error.Message;}
            };
            links.Children.Add(button);
        }
        AddFolder("OpenDetectorFolder","打开模型目录",folder,locations);
        var detailFolder=Path.GetDirectoryName(detail);
        var independentFolder=Path.GetDirectoryName(independent);
        if(detailFolder!=null&&detailFolder!=folder){
            bool shared=detailFolder==independentFolder;
            AddFolder("OpenDetailFolder",shared?"打开高清和独立模型目录":"打开高清模型目录",detailFolder,
                shared?detail+Environment.NewLine+independent:detail!);
        }
        if(independentFolder!=null&&independentFolder!=folder&&independentFolder!=detailFolder)
            AddFolder("OpenIndependentFolder","打开独立模型目录",independentFolder,independent!);
        var inventory=CreatorVisual.Text(sizes);
        inventory.Name="MosaicModelInventory";
        inventory.ToolTip=locations;
        AutomationProperties.SetAutomationId(inventory,inventory.Name);
        body.Children.Add(links);
        body.Children.Add(inventory);
        reviewNotice.Margin=new(0,6,0,6);
        body.Children.Add(reviewNotice);
        body.Children.Add(reviewRows);
        host.Content=new ScrollViewer{Content=body,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        host.Closed+=(_,_)=>{
            MosaicSettingsReady=true;
            CloseMosaicRedoControls();
            body.Children.Clear();
            reviewRows.Children.Clear();
            reviewStop?.Cancel();
            reviewWindow=null;
            progressLabel=null;
        };
        reviewWindow=host;
        SyncMosaicPreviews();
        host.Show();
    }

    static AnimeMosaicResult? PreviousMosaic(PostingHold item,AnimeMosaicResult latest){
        var earlier=AnimeMosaic.SavedPreview(item,true);
        if(earlier==null||earlier.Source!=latest.Source||earlier.SourceHash!=latest.SourceHash||
           earlier.File.Equals(latest.File,StringComparison.OrdinalIgnoreCase)||
           earlier.SourceHash.Equals(earlier.ResultHash,StringComparison.OrdinalIgnoreCase))return null;
        return earlier;
    }

    async Task ComparePreviousMosaic(PostingHold item,MosaicKey key,AnimeMosaicResult latest,AnimeMosaicResult earlier){
        if(reviewWindow is not {} owner||reviewStop!=null||holdBusy||MosaicPreviewBusy(key)||
           SavedKey(item)!=key||!holdRows.Contains(item))return;
        using var stop=new CancellationTokenSource();
        reviewStop=stop;
        var token=stop.Token;
        bool Current()=>owner==reviewWindow&&holdRows.Contains(item)&&SavedKey(item)==key&&!MosaicPreviewBusy(key)&&
            mosaicCopies.GetValueOrDefault(key)==latest&&AnimeMosaic.SavedPreview(item)==latest&&PreviousMosaic(item,latest)==earlier;
        try{
            RefreshMosaicList();
            reviewNotice.Text="正在核对上次副本…";
            if(!Current())throw new InvalidDataException("副本已变化，请重新打开审阅清单。");
            MediaEngine.RejectLinks(earlier.File);
            using var pin=new FileStream(earlier.File,FileMode.Open,FileAccess.Read,FileShare.Read,65536,true);
            Store.CheckMosaicFile(pin);
            await VerifyMosaic(pin,earlier,token);
            var feedback=await Task.Run(()=>MosaicFeedback(item),token);
            token.ThrowIfCancellationRequested();
            if(!Current())throw new InvalidDataException("副本或停投记录已更新，请重新选择。");
            reviewNotice.Text="";
            await MosaicPlayer.CompareAsync(owner,HoldName(item)+" · "+earlier.Style,feedback,earlier,token);
        }catch(OperationCanceledException)when(token.IsCancellationRequested){}
        catch(Exception ex)when(ex is not OutOfMemoryException){
            if(owner==reviewWindow&&SavedKey(item)==key)reviewNotice.Text="无法对照上次副本。"+ex.Message;
        }finally{reviewStop=null;RefreshMosaicList();UpdatePostingHoldControls();}
    }

    void RefreshMosaicList(){
        RefreshMosaicRedoControls();
        var items=holdRows.Where(h=>h.RequiresManualCheck&&h.Episode>0).OrderBy(HoldTitle).ThenBy(h=>h.Episode).ToArray();
        int ready=items.Count(h=>SavedKey(h) is {} key&&mosaicCopies.ContainsKey(key));
        reviewHome.Content=reviewShortcut.Content=ready>0?$"打码审阅 · {ready} 集待审":items.Length>0?$"打码审阅 · {items.Length} 集待处理":"打码审阅";
        bool gpuHold=mosaicStop==null&&MosaicGpuSafety.Blocked;
        if(gpuHold)reviewHome.Content=reviewShortcut.Content="打码审阅 · 显卡保护";
        if(reviewWindow==null)return;
        reviewRows.Children.Clear();
        progressLabel=null;progressKey=null;
        if(items.Length==0)reviewRows.Children.Add(CreatorVisual.Text(holdUid>0?"暂无需要打码的单集。":"登录并同步审核记录后，在这里查看待处理单集。"));
        foreach(var item in items){
            var saved=SavedKey(item);
            var copy=saved is {} k?mosaicCopies.GetValueOrDefault(k):null;
            var busy=mosaicStop!=null&&saved!=null&&saved==lastMosaic;
            var row=new StackPanel();
            string episodeKey=$"{item.Collection}_{item.Episode}_{item.Aid}";
            string title=HoldName(item);
            row.Children.Add(CreatorVisual.Text(title,CreatorVisual.Ink,16,true));
            if(copy!=null)row.Children.Add(MosaicRedoChoice(item));
            var note=CreatorVisual.Text(saved is {} id&&mosaicNotes.TryGetValue(id,out var msg)?msg:
                copy!=null?$"待审阅 · {copy.Style} · {MosaicTimeIndex.Describe(copy)}":busy?"正在准备…":
                item.CheckBlock.Length>0?item.CheckBlock:CurrentMosaic(item)==null?"等待账号目录同步或核对原片。":"等待打码",copy!=null?CreatorVisual.Success:CreatorVisual.Muted);
            AutomationProperties.SetAutomationId(note,"MosaicStatus_"+episodeKey);
            if(!busy&&copy!=null&&saved is {} proof&&mosaicNotes.ContainsKey(proof))
                note.Text=$"现有副本 · {copy.Style} · {MosaicTimeIndex.Describe(copy)}\n"+note.Text;
            if(busy){progressLabel=note;progressKey=saved;}
            row.Children.Add(note);
            var actions=new WrapPanel{Margin=new(0,6,0,0)};
            if(copy!=null&&saved is {} key){
                var play=HoldAction("ReviewPreview","审阅副本");
                IdentifyMosaic(play,"ReviewPreview_"+episodeKey,title+" · 审阅副本");
                play.Foreground=CreatorVisual.Accent;
                play.IsEnabled=reviewStop==null&&!holdBusy&&!MosaicPreviewBusy(key);
                if(MosaicRedoPending(item)){
                    play.ToolTip="本集已排队重做，完成后请审阅新副本。";
                    ToolTipService.SetShowOnDisabled(play,true);
                }
                play.Click+=async(_,_)=>await ReviewSavedMosaic(item,key,copy);
                actions.Children.Add(play);
                try{
                    if(PreviousMosaic(item,copy) is {} earlier){
                        var compare=HoldAction("ComparePreviousPreview","对照上次副本");
                        IdentifyMosaic(compare,"ComparePreviousPreview_"+episodeKey,title+" · 对照上次副本");
                        compare.ToolTip=earlier.Style+" · 只读播放，不能换片或恢复投稿。";
                        compare.IsEnabled=play.IsEnabled;
                        compare.Click+=async(_,_)=>await ComparePreviousMosaic(item,key,copy,earlier);
                        actions.Children.Add(compare);
                    }
                }catch(Exception ex)when(ex is not OutOfMemoryException){
                    row.Children.Add(CreatorVisual.Text("上次副本暂时无法读取，当前副本仍可审阅。",CreatorVisual.Danger));
                }
                var folder=HoldAction("FindPreview","打开所在文件夹");
                IdentifyMosaic(folder,"FindPreview_"+episodeKey,title+" · 打开副本所在文件夹");
                folder.ToolTip=copy.File;
                folder.Click+=(_,_)=>{
                    try{
                        MediaEngine.RejectLinks(copy.File);
                        if(!File.Exists(copy.File))throw new IOException("副本不存在，请重新生成。");
                        Process.Start(new ProcessStartInfo(Path.GetDirectoryName(copy.File)!){UseShellExecute=true});
                    }catch(Exception ex)when(ex is not OutOfMemoryException){reviewNotice.Text=ex.Message;}
                };
                actions.Children.Add(folder);
            }
            var generate=HoldAction("PreparePreview",busy?"取消打码":copy==null?"开始打码":"按当前设置重做");
            IdentifyMosaic(generate,(busy?"CancelPreview_":"PreparePreview_")+episodeKey,title+" · "+generate.Content);
            generate.ToolTip=gpuHold?MosaicGpuSafety.Notice:busy?"仅取消这一集，保留停投状态。":!MosaicSettingsReady?"请先完成上方设置。":
                "用当前已保存的遮挡方式和检测设置生成审阅副本，不会自动替换原片或恢复投稿。";
            ToolTipService.SetShowOnDisabled(generate,true);
            generate.IsEnabled=busy||!gpuHold&&!MosaicRedoBusy&&MosaicSettingsReady&&mosaicStop==null&&reviewStop==null&&
                CurrentMosaic(item)!=null&&!holdBusy&&pendingHold==null;
            generate.Click+=async(_,_)=>{
                if(busy){if(lastMosaic==saved)CancelCurrentPreview();return;}
                if(!MosaicRedoBusy&&MosaicSettingsReady&&holdRows.Contains(item))await MosaicPostingHold(true,item);
            };
            actions.Children.Add(generate);
            var details=HoldAction("ShowPreviewHold","查看停投原因");
            IdentifyMosaic(details,"ShowPreviewHold_"+episodeKey,title+" · 查看停投原因");
            details.IsEnabled=reviewStop==null&&!holdBusy&&pendingHold==null;
            details.Click+=(_,_)=>{reviewWindow?.Close();SelectHeldEpisode(item);};
            actions.Children.Add(details);
            row.Children.Add(actions);
            var card=CreatorVisual.Card(row);
            card.Margin=new(0,0,0,9);
            reviewRows.Children.Add(card);
        }
    }
}
