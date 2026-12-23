using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Microsoft.Win32;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class CreatorWorkspace {
    sealed class ReviewTailLabel : IValueConverter {
        readonly Dictionary<string,string> labels=new(StringComparer.OrdinalIgnoreCase);
        public void Reset()=>labels.Clear();
        public object Convert(object value,Type targetType,object parameter,System.Globalization.CultureInfo culture){
            if(value is not string name||name.Length==0)return "—";
            if(!labels.TryGetValue(name,out var label))labels[name]=label=AutoTailOverview.ReviewLabel(name);
            return label;
        }
        public object ConvertBack(object value,Type targetType,object parameter,System.Globalization.CultureInfo culture)=>Binding.DoNothing;
    }
    readonly ReviewTailLabel displayTail=new();
    readonly Button chooseReviewSource=Button("选择正片并出片…");
    static bool SourceLocked(NativeReview row)=>row.RestartAid>0||row.Action==NativeReview.ReplacedAction;
    readonly DataGrid reviewGrid=new(){IsReadOnly=true,CanUserAddRows=false,AutoGenerateColumns=false,SelectionMode=DataGridSelectionMode.Single};
    readonly TextBlock reviewNote=Note("同步后显示本机投稿的审核进度。");
    FrameworkElement ReviewTab(){
        foreach(var (header,property,width) in new[]{("下一步","Summary",230),("集号","Episode",62),("稿件","Title",295),
                ("原稿 BV","Bvid",150),("当前拼接素材","Tail",176),("说明","Reason",290),("成片位置","Output",350)})
            reviewGrid.Columns.Add(new DataGridTextColumn{Header=header,Width=width,
                Binding=new Binding(property){Mode=BindingMode.OneWay,Converter=property=="Tail"?displayTail:null}});
        var chooseTails=Button("自动拼接素材…");
        chooseTails.Click+=(_,_)=>{
            AutoTailOverview.Edit(Window.GetWindow(this));
            displayTail.Reset();
            reviewGrid.Items.Refresh();
        };
        var initial=Button("登记已删稿 · 初审未过");
        var later=Button("登记已删稿 · 通过后退回");
        var edit=chooseReviewSource;
        var automatic=Button("自动核对素材并出片 1 条");
        automatic.Click+=async(_,_)=>await Run(RenderNextReview);
        var second=Button("公开限流 · 转第二档");
        var load=Button("载入修订成片");
        initial.Click+=async(_,_)=>await ReviewAction("initial");
        later.Click+=async(_,_)=>await ReviewAction("later");
        edit.Click+=async(_,_)=>await ReviewAction("edit");
        second.Click+=async(_,_)=>await ReviewAction("second");
        load.Click+=async(_,_)=>await ReviewAction("load");
        var rules=new StackPanel{Children={
            Note("初审退回后依次使用两档加长片尾。第二档仍退回时，最长版再单独投稿一次，仍未通过则本集停投。连续三集停投只关闭投稿，保留追踪和下载。"),
            Note("公开后退回从短版补档。请选择已核对的原始正片，避免叠加旧片尾。已登记的回执不会重复计数。"),
            Note("公开限流 · 手动模式只备片。全流程优先在原稿换源，30 分钟后复查。若仍受影响，最多再提交一条关联修订稿。")}};
        var actions=new WrapPanel{Children={initial,later,automatic,edit,second,load,chooseTails}};
        var instructions=new Expander{Header="查看审核与修订规则",Content=new ScrollViewer{MaxHeight=100,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Content=rules}};
        var head=new StackPanel{Children={instructions,actions,reviewNote}};
        void Enable(){
            bool hasSelection=reviewGrid.SelectedItem is NativeReview;
            bool lockedSource=reviewGrid.SelectedItem is NativeReview selected&&SourceLocked(selected);
            actions.Visibility=reviewGrid.Items.Count==0?Visibility.Collapsed:Visibility.Visible;
            foreach(var action in new[]{initial,later,edit,second,load})action.IsEnabled=hasSelection;
            edit.IsEnabled=hasSelection&&!lockedSource;
            edit.ToolTip=lockedSource?"换片已锁定原片，请用“自动核对素材并出片 1 条”。":"选择本机原片进行修订。";
            ToolTipService.SetShowOnDisabled(edit,true);
            automatic.IsEnabled=reviewGrid.Items.Count!=0;
        }
        reviewGrid.SelectionChanged+=(_,_)=>Enable();
        ((System.Collections.Specialized.INotifyCollectionChanged)reviewGrid.Items).CollectionChanged+=(_,_)=>Enable();
        Enable();
        head.SizeChanged+=(_,e)=>{
            foreach(var button in actions.Children.OfType<Button>())
                button.Padding=e.NewSize.Width<950?new(7,3,7,3):new(13,7,13,7);
        };
        DockPanel.SetDock(head,Dock.Top);
        return ReviewAndHolds(new DockPanel{Children={head,CreatorVisual.Table(reviewGrid,"暂无需要复核的投稿记录")}});
    }
    void UpdateReviews(Store db,long uid){
        displayTail.Reset();
        var posts=db.NativePosts(uid).Where(x=>x.Aid>0).Select(x=>x.Aid).ToHashSet();
        var rows=db.NativeReviews(uid).Where(x=>posts.Contains(x.Aid)).OrderBy(x=>x.Restricted).ToArray();
        reviewGrid.ItemsSource=rows;
        RefreshPostingHolds(db,uid);
        reviewNote.Text=$"本机回执 {rows.Length} · 待修订 {rows.Count(x=>x.CanSubmitRevision)} · 公开限流 {rows.Count(x=>x.Restricted)} · 单集停投 {rows.Count(x=>x.Action is NativeReview.Stop or NativeReview.SexualHold)}";
    }
    static string ResolveReviewTail(string name)=>name.Length==0?"":AutoTailSettings.ReviewTail(name);
    internal async Task RenderNextReview(CancellationToken ct){
        if(closed||controlling||slot!=null||client?.Account is not {} user||client.Directory is not {} directory||
            CreatorProfile.Paused||DateTimeOffset.UtcNow-directory.Captured>TimeSpan.FromMinutes(40)){
            reviewNote.Text="请先停止自动投稿并完成本账号同步。";return;
        }
        using var db=new Store(RuntimePaths.Database);
        db.ObserveReviews(user.Uid,directory);
        UpdateReviews(db,user.Uid);
        var all=db.NativePosts(user.Uid).Select(p=>(p.Collection,p.Episode)).ToHashSet();
        if(!await RenderNextReview(ct,user.Uid,all))
            reviewNote.Text="无可自动出片的任务。请核实本机投递回执、接收记录、正片和片尾，必要时手动选择。";
    }
    NativeReview? finishedReview;
    internal async Task<bool> RenderNextReview(CancellationToken ct,long uid,IReadOnlySet<(long Collection,int Episode)> allowed){
        finishedReview=null;
        ct.ThrowIfCancellationRequested();
        if(closed||uid<=0||allowed.Count==0||client?.Account is not {} user||user.Uid!=uid||
           client.Directory is not {} directory||CreatorProfile.Paused||
           directory.Captured>DateTimeOffset.UtcNow||DateTimeOffset.UtcNow-directory.Captured>TimeSpan.FromMinutes(40)||
           directory.Pages!=Math.Max(1,(directory.Videos.Length+49)/50))return false;
        using var db=new Store(RuntimePaths.Database);
        foreach(var row in db.ReviewCandidates(uid,allowed)){
            ct.ThrowIfCancellationRequested();
            bool Current()=>!closed&&!CreatorProfile.Paused&&client?.Account==user&&client.Directory==directory&&allowed.Contains((row.Collection,row.Episode));
            if(!Current())return false;
            var tail=ResolveReviewTail(row.Tail);
            if(tail.Length==0)continue;
            if(!Store.AutomaticReview(row,directory))continue;
            step=new("核验原片并生成修订成片",0,row.Episode);
            reviewGrid.SelectedItem=row;
            reviewNote.Text=$"正在核对第 {row.Episode} 集 · {row.Action} · {row.Bvid}";
            using var progress=new RenderStatusProgress(status,bar,
                ()=>!closed&&running?.Token==ct&&!ct.IsCancellationRequested,$"第 {row.Episode} 集 · 修订");
            var result=await Task.Run(()=>NativeReviewMedia.RenderAsync(RuntimePaths.Database,row,directory,tail,progress,ct,Current),ct);
            string duration=progress.Finish();
            ct.ThrowIfCancellationRequested();
            if(!Current())return false;
            if(result==null){status.Text=$"第 {row.Episode} 集未生成新成片。";continue;}
            UpdateReviews(db,user.Uid);
            reviewGrid.SelectedItem=((NativeReview[])reviewGrid.ItemsSource).Single(x=>x.Aid==row.Aid);
            status.Text=$"第 {row.Episode} 集本地修订完成 · {duration}";
            finishedReview=row;
            reviewNote.Text=$"已完成本地修订，未投稿。{duration} · {result.Output}";
            return true;
        }
        return false;
    }
    async Task ReviewAction(string action){
        if(reviewGrid.SelectedItem is not NativeReview row||closed||running!=null||controlling||slot!=null||
           client?.Account?.Uid!=row.Uid||client.Directory is not {} directory||CreatorProfile.Paused){
            reviewNote.Text="请先停止自动投稿，完成同步并选中本账号的一条回执。";return;
        }
        if(action=="edit"&&SourceLocked(row)){
            reviewNote.Text="换片已锁定原片，请使用自动核对素材并出片。";return;
        }
        await Run(async ct=>{
            using var db=new Store(RuntimePaths.Database);
            var post=db.NativePosts(row.Uid).SingleOrDefault(x=>x.Aid==row.Aid);
            if(post==null||!db.NativeReviews(row.Uid).Contains(row))throw new InvalidDataException("回执已变化，请重新同步。");
            var owner=Window.GetWindow(this);
            if(action is "initial" or "later"){
                bool later=action=="later";
                if(!later&&row.Passed){reviewNote.Text="已有通过记录，请选通过后退回。";return;}
                if(MessageBox.Show(owner,$"{row.Title} · {row.Bvid}\n确认原稿已删除，且{(later?"曾公开后退回":"首次审核未通过")}？此记录将影响失败计数和上传开关。",
                    "补登记退回记录",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
                db.ObserveReviews(row.Uid,directory,post,later);
                UpdateReviews(db,row.Uid);
                await queue.UseDirectory(directory,row.Uid);
                return;
            }
            if(!row.CanEdit&&!(action=="load"&&row.FinalSubmission&&row.CanSubmitRevision)){reviewNote.Text="当前回执没有可执行的修订任务。";return;}
            if(row.Restricted&&action=="load"){reviewNote.Text="原稿仍公开，仅支持本地出片，不能载入新稿投稿。";return;}
            var show=db.Shows().SingleOrDefault(x=>x.Season==row.Collection.ToString());
            if(show==null||!show.Upload||!show.Tracking||!show.Download||db.IsShowRemoved(show.Id)||db.MigrationExcluded(show.Id)||
                db.IsReviewBlocked(show.Id)||db.ReviewBlocks().Any(x=>x.Show==show.Id&&x.Episode==row.Episode))
                throw new InvalidDataException("名单或合集绑定不允许投稿。");
            if(action=="second"){
                if(!row.Restricted||row.Action!=NativeReview.First||!File.Exists(row.Output)){
                    reviewNote.Text="请选中公开限流且已完成第一档出片的稿件。";return;
                }
                if(MessageBox.Show(owner,$"{row.Title} · {row.Bvid}\n切换到第二档？保留第一档文件 {row.Output}。不会修改线上稿件。",
                   "切换本地片尾",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
                db.NextRestrictedDraft(row,directory);
                UpdateReviews(db,row.Uid);
                reviewGrid.SelectedItem=((NativeReview[])reviewGrid.ItemsSource).Single(x=>x.Aid==row.Aid);
                return;
            }
            if(action=="edit"){
                var picker=new OpenFileDialog{Title="选择无片尾正片 · "+row.Title,Filter="正片|*.mp4;*.mkv",AddToRecent=false};
                if(picker.ShowDialog(owner)!=true)return;
                var tail=ResolveReviewTail(row.Tail);
                if(tail.Length==0){
                    var choose=new OpenFileDialog{Title="定位 "+row.Tail,Filter="片尾|"+row.Tail,AddToRecent=false};
                    if(choose.ShowDialog(owner)!=true||Path.GetFileName(choose.FileName)!=row.Tail)return;
                    tail=choose.FileName;
                }
                var folder=Path.Combine(NativeReviewMedia.OutputFolder(row.Uid),"手动");
                var selected=tail==row.Tail?AutoTailOverview.ReviewLabel(row.Tail):tail;
                if(MessageBox.Show(owner,$"{row.Title}\n正片 {picker.FileName}\n片尾 {selected}\n输出目录 {folder}\n将另存新文件。"+
                    (row.Restricted?"原稿仍公开，仅保留本地草稿。":"完成后可载入投稿页核对。"),
                    "确认修订出片",MessageBoxButton.OKCancel,MessageBoxImage.Question,MessageBoxResult.Cancel)!=MessageBoxResult.OK)return;
                var encoder=db.ConfiguredEncoder()??throw new InvalidDataException("请先配置 FFmpeg。");
                MediaLibraryPaths.PrepareFolder(folder);
                var output=Path.Combine(folder,$"{row.Aid}-{row.Action}-{Guid.NewGuid():N}.mp4");
                using var progress=new RenderStatusProgress(status,bar,
                    ()=>!closed&&running?.Token==ct&&!ct.IsCancellationRequested,$"第 {row.Episode} 集 · 手动修订");
                using var source=File.OpenRead(NativeReviewMedia.SourceFile(picker.FileName));
                var number=LocalEpisodeIndex.Episode(source.Name,out _);
                if(number!=0&&number!=row.Episode)throw new InvalidDataException("所选正片集号与回执不符。");
                void Confirm(){
                    ct.ThrowIfCancellationRequested();
                    if(closed||CreatorProfile.Paused||client?.Account?.Uid!=row.Uid||client.Directory!=directory)
                        throw new InvalidOperationException("修订期间账号或目录已变化，未关联新成片。");
                }
                Confirm();
                var request=NativeReviewMedia.CreateRevisionRequest(db,row,source.Name,tail,output,Confirm);
                var sourceDigest=await Store.RevisionSourceDigestAsync(source,ct);
                Confirm();
                var result=await Task.Run(()=>VideoCoverFrames.RenderRevisionAsync(request,encoder,ct,progress),ct);
                Confirm();
                db.SaveRevision(row,result,sourceDigest);
                UpdateReviews(db,row.Uid);
                reviewGrid.SelectedItem=((NativeReview[])reviewGrid.ItemsSource).Single(x=>x.Aid==row.Aid);
                status.Text=progress.Finish()+" · "+(row.Restricted?"草稿已保存，未修改公开原稿。":"修订完成，请载入成片。若目录已过期，请重新同步。");
                reviewNote.Text=result.Output;
                return;
            }
            if(!File.Exists(row.Output)){reviewNote.Text="请先完成修订出片。";return;}
            var item=new CreatorQueueItem(0,row.Collection.ToString(),show.Site,row.Episode,row.Title,row.Output,
                "done","pending",false,false,false,false,null,true){Revision=row,Parts=Store.ReviewParts(row)};
            var plan=CreatorDirectoryPlan.Evaluate(db.RevisionDirectory(row.Uid,directory,row.Collection),item,aliases:NativeAlias.For(db,item.Collection));
            if(plan.Action!="已匹配")throw new InvalidDataException(plan.Message);
            queue.SelectRevision(item);
            await inspection;
            if(media.Verified(item)!=row.Digest){queue.BeginSync();throw new InvalidDataException("成片已变化，请重新核验。");}
            tabs.SelectedIndex=0;
            status.Text="已载入修订版。请核对封面、分区和版权类型后提交。";
        });
    }
}
