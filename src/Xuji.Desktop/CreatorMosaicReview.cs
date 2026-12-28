using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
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
        return new WrapPanel{Margin=new(0,0,0,6),Children={holdsLink,reviewHome,batchLink,ordering,custom,space}};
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
        var body=new StackPanel{Margin=new(18,14,18,14)};
        body.Children.Add(CreatorVisual.Text("打码审阅",CreatorVisual.Ink,22,true));
        body.Children.Add(CreatorVisual.Text("先看整集副本，确认遮挡效果后再恢复本集。未确认前保留原片与停投状态。"));
        reviewNotice.Text="";
        body.Children.Add(MosaicOptionsPanel());
        var folder=Path.Combine(AppContext.BaseDirectory,"tools","mosaic");
        var models=HoldAction("OpenDetectorFolder","打开模型目录");
        var installed=new[]{"model.onnx","640m.onnx"}.Select(name=>new FileInfo(Path.Combine(folder,name))).ToArray();
        string sizes=string.Join("    ",installed.Select((f,i)=>(i==0?"动漫模型":"辅助模型")+(f.Exists?$" {f.Length/1048576d:N1} MiB":" 未安装")));
        models.ToolTip=folder;models.IsEnabled=Directory.Exists(folder);
        models.Click+=(_,_)=>{
            try{MediaEngine.RejectLinks(folder);Process.Start(new ProcessStartInfo(folder){UseShellExecute=true});}
            catch(Exception error)when(error is not OutOfMemoryException){reviewNotice.Text=error.Message;}
        };
        body.Children.Add(new WrapPanel{Margin=new(0,6,0,0),Children={models,CreatorVisual.Text(sizes)}});
        reviewNotice.Margin=new(0,6,0,6);
        body.Children.Add(reviewNotice);
        body.Children.Add(reviewRows);
        host.Content=new ScrollViewer{Content=body,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        host.Closed+=(_,_)=>{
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

    void RefreshMosaicList(){
        var items=holdRows.Where(h=>h.RequiresManualCheck&&h.Episode>0).OrderBy(HoldTitle).ThenBy(h=>h.Episode).ToArray();
        int ready=items.Count(h=>SavedKey(h) is {} key&&mosaicCopies.ContainsKey(key));
        reviewHome.Content=reviewShortcut.Content=ready>0?$"打码审阅 · {ready} 集待审":items.Length>0?$"打码审阅 · {items.Length} 集待处理":"打码审阅";
        if(reviewWindow==null)return;
        reviewRows.Children.Clear();
        progressLabel=null;progressKey=null;
        if(items.Length==0)reviewRows.Children.Add(CreatorVisual.Text(holdUid>0?"暂无需要打码的单集。":"登录并同步审核记录后，在这里查看待处理单集。"));
        foreach(var item in items){
            var saved=SavedKey(item);
            var copy=saved is {} k?mosaicCopies.GetValueOrDefault(k):null;
            var busy=mosaicStop!=null&&saved!=null&&saved==lastMosaic;
            var row=new StackPanel();
            row.Children.Add(CreatorVisual.Text(HoldName(item),CreatorVisual.Ink,16,true));
            var note=CreatorVisual.Text(saved is {} id&&mosaicNotes.TryGetValue(id,out var msg)?msg:
                copy!=null?$"待审阅 · {copy.Style} · {copy.Regions} 段遮挡":busy?"正在准备…":
                item.CheckBlock.Length>0?item.CheckBlock:CurrentMosaic(item)==null?"等待账号目录同步或核对原片。":"等待打码",copy!=null?CreatorVisual.Success:CreatorVisual.Muted);
            if(busy){progressLabel=note;progressKey=saved;}
            row.Children.Add(note);
            var actions=new WrapPanel{Margin=new(0,6,0,0)};
            if(copy!=null&&saved is {} key){
                var play=HoldAction("ReviewPreview","审阅副本");
                play.Foreground=CreatorVisual.Accent;
                play.IsEnabled=reviewStop==null&&!busy&&!holdBusy;
                play.Click+=async(_,_)=>await ReviewSavedMosaic(item,key,copy);
                actions.Children.Add(play);
                var folder=HoldAction("FindPreview","打开所在文件夹");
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
            generate.IsEnabled=busy||mosaicStop==null&&reviewStop==null&&CurrentMosaic(item)!=null&&!holdBusy&&pendingHold==null;
            generate.Click+=async(_,_)=>{
                if(busy){if(lastMosaic==saved)mosaicStop?.Cancel();return;}
                if(holdRows.Contains(item))await MosaicPostingHold(true,item);
            };
            actions.Children.Add(generate);
            var details=HoldAction("ShowPreviewHold","查看停投原因");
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
