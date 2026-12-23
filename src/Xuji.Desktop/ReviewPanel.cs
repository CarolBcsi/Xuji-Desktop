using System.Windows;
using System.Windows.Controls;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed class ReviewPanel : UserControl {
    readonly ComboBox receipt=new(){MinWidth=345,MaxWidth=610};
    readonly ComboBox prior=new(){MinWidth=275,MaxWidth=520};
    readonly ComboBox state=new(){ItemsSource=new[]{"未知 / 在审","-2 退回仅自见","-50 仅自见","-4 锁定","0 公开"},SelectedIndex=0};
    readonly TextBox reason=new(){Width=320,MaxLength=1000};
    readonly TextBox recipe=new(){Width=220,MaxLength=240};
    readonly TextBox filter=new(){Width=200};
    readonly CheckBox terminal=new(){Content="已确认终局"};
    readonly CheckBox source=new(){Content="已核实有源"};
    readonly TextBlock feedback=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(4)};
    readonly TextBlock details=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(4)};
    readonly ListBox audit=new(){Height=154,DisplayMemberPath="Label"};
    readonly ListBox blocks=new(){Height=90,DisplayMemberPath="Label"};
    readonly ListBox dispatchLog=new(){Height=90};
    readonly ListBox restores=new(){Height=75};
    List<SubmissionRow> receipts=[];
    List<ReviewEvent> history=[];
    static string ReceiptLabel(SubmissionRow x)=>$"{x.Show} · S{x.Season}E{x.Episode} · {x.Bvid} · {x.Version}";
    static TextBlock Label(string text)=>new(){Text=text,TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Center};
    void WithStore(Action<Store> work){
        try{using var db=new Store(RuntimePaths.Database);work(db);}
        catch(Exception e){feedback.Text=e.Message;}
    }
    public ReviewPanel(){
        var body=new StackPanel{Margin=new Thickness(12)};
        Content=new ScrollViewer{VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Content=body};
        void Row(params FrameworkElement[] fields){
            var row=new WrapPanel();
            foreach(var field in fields){field.Margin=new Thickness(4);field.VerticalAlignment=VerticalAlignment.Center;row.Children.Add(field);}
            body.Children.Add(row);
        }
        Button ActionButton(string text,Action<Store> work){
            var button=new Button{Content=text,Padding=new Thickness(10,5,10,5)};
            button.Click+=(_,_)=>WithStore(work);return button;
        }
        body.Children.Add(Label("离线审核复核  ·  只登记本机模拟回执。不会自动重投、修改或删除平台稿件。"));
        Row(Label("受理稿"),receipt,ActionButton("刷新",Reload));
        Row(Label("修订来源"),prior,Label("回查状态"),state);
        Row(Label("原始理由"),reason,Label("实际配方"),recipe);
        Row(terminal,source,ActionButton("预览",db=>Evaluate(db,false)),ActionButton("登记回查",db=>Evaluate(db,true)));
        body.Children.Add(feedback);
        Row(Label("历史理由筛选"),filter,ActionButton("批量预览匹配项",PreviewBatch),ActionButton("补源与逐条修订",db=>{
            new RevisionWindow(filter.Text){Owner=Window.GetWindow(this)}.ShowDialog();Reload(db);
        }));
        Row(ActionButton("旧稿处置演练",db=>{
            new RevisionCleanupWindow{Owner=Window.GetWindow(this)}.ShowDialog();Reload(db);
        }));
        body.Children.Add(audit);body.Children.Add(details);
        body.Children.Add(Label("后台只读核对 · 回执匹配不代表已公开，也不自动重投。点击“刷新”查看最新结果。"));
        body.Children.Add(dispatchLog);
        Row(Label("剔除名单"),ActionButton("仅恢复所选集",db=>{
            if(blocks.SelectedItem is not ReviewBlock {Season:>0} b)throw new InvalidOperationException("请选择单集剔除记录。");
            if(db.IsReviewBlocked(b.Show))throw new InvalidOperationException("整番仍被剔除。需要恢复全番时请点“恢复所选番剧（仅追踪）”。");
            if(MessageBox.Show($"仅归档《{b.Name}》S{b.Season} 第 {b.Episode} 集本轮记录？其余集和当前权限不变。重新盘点后按已有权限处理缺集。","确认恢复单集",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            db.RestoreReviewEpisode(b);Reload(db);feedback.Text=$"已恢复 S{b.Season} 第 {b.Episode} 集。请重新盘点与核对档案，未更改任何权限。";
        }),ActionButton("恢复所选番剧（仅追踪）",db=>{
            if(blocks.SelectedItem is not ReviewBlock b)throw new InvalidOperationException("请选择一条剔除记录");
            var expected=blocks.Items.Cast<ReviewBlock>().Where(x=>x.Show==b.Show).ToArray();
            if(MessageBox.Show($"归档《{b.Name}》全番本轮审核记录，解除全部集数剔除，仅保留追踪，关闭下载和上传？","确认恢复",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            db.RestoreReview(b.Show,expected);Reload(db);feedback.Text="已恢复追踪；下载和上传须分别重新开启。";
        }));
        var removalSummary=Label("");
        body.Children.Add(blocks);
        body.Children.Add(removalSummary);
        blocks.SelectionChanged+=(_,_)=>{
            removalSummary.Text="";
            if(blocks.SelectedItem is ReviewBlock b)
                WithStore(db=>removalSummary.Text=db.ReviewStopSummary(b));
        };
        body.Children.Add(Label("人工恢复轨迹 · 按原剔除记录保留"));body.Children.Add(restores);
        Loaded+=(_,_)=>WithStore(Reload);
        receipt.SelectionChanged+=(_,_)=>SelectReceipt();
        filter.TextChanged+=(_,_)=>Filter();
        audit.SelectionChanged+=(_,_)=>{
            if(audit.SelectedItem is not ReviewEvent entry){details.Text="";return;}
            var e=entry.Evidence;
            details.Text=$"{ReceiptLabel(e.Receipt)} · aid {e.Receipt.Aid} · 状态 {e.State?.ToString()??"未知"} · {e.Recipe} · 尝试 {e.Receipt.Attempt} · 来源 {(e.RevisionOf==""?"初稿":e.RevisionOf)}";
        };
    }
    void Reload(Store db){
        var selected=Selected;
        receipts=db.ReviewReceipts();history=db.ReviewHistory();
        receipt.ItemsSource=receipts.Select(ReceiptLabel).ToArray();
        receipt.SelectedIndex=selected==null?-1:receipts.IndexOf(selected);
        dispatchLog.ItemsSource=db.ReviewChecks().AsEnumerable().Reverse().Select(x=>
            $"{x.At[..19]} UTC · {x.Show} S{x.Season}E{x.Episode} · {(x.Traffic?"流量受影响":"补档")} · {x.Result}").ToArray();
        Filter();blocks.ItemsSource=db.ReviewBlocks();restores.ItemsSource=db.ReviewRestores();
        feedback.Text=receipts.Count==0?"暂无可核对回执。请先完成本机离线样片受理。":$"可核对 {receipts.Count} 条模拟回执。";
    }
    SubmissionRow? Selected=>receipts.ElementAtOrDefault(receipt.SelectedIndex);
    List<SubmissionRow> Earlier(SubmissionRow row)=>receipts.TakeWhile(x=>x!=row).Where(x=>ReviewPolicy.SameEpisode(x,row)).TakeLast(1).ToList();
    void SelectReceipt(){
        if(Selected is not {} row)return;
        var earlier=Earlier(row);
        prior.ItemsSource=new[]{"初稿（非修订）"}.Concat(earlier.Select(ReceiptLabel)).ToArray();
        var last=history.LastOrDefault(x=>!x.Archived&&x.Evidence.Receipt==row)?.Evidence;
        prior.SelectedIndex=1+earlier.FindIndex(x=>x.Attempt==last?.RevisionOf);
        recipe.Text=last?.Recipe??"";reason.Text=last?.Reason??"";
        source.IsChecked=last?.SourceReady??false;terminal.IsChecked=last?.Terminal??false;
        state.SelectedIndex=last?.State switch{-2=>1,-50=>2,-4=>3,0=>4,_=>0};
    }
    IEnumerable<ReviewEvent> Matching()=>history.Where(x=>x.Evidence.Reason.Contains(filter.Text.Trim(),StringComparison.OrdinalIgnoreCase)).Reverse();
    void Filter()=>audit.ItemsSource=Matching().ToList();
    void PreviewBatch(Store db){
        var rows=Matching().Where(x=>!x.Archived).DistinctBy(x=>x.Evidence.Receipt.Attempt);
        var results=new List<string>();
        foreach(var x in rows){
            var e=x.Evidence;
            if(history.Any(y=>y.Id>x.Id&&y.Evidence.Receipt==e.Receipt))continue;
            try{results.Add(e.Receipt.Bvid+" · "+db.PreviewReview(e).Result);}
            catch(InvalidOperationException ex){results.Add(e.Receipt.Bvid+" · "+ex.Message);}
        }
        details.Text=results.Count==0?"没有匹配的最新回查记录。":string.Join(Environment.NewLine,results);
    }
    void Evaluate(Store db,bool save){
        var row=Selected??throw new InvalidOperationException("请先选择受理稿");
        var e=new ReviewEvidence(row,state.SelectedIndex switch{1=>-2,2=>-50,3=>-4,4=>0,_=>null},
            reason.Text.Trim(),recipe.Text.Trim(),terminal.IsChecked==true,source.IsChecked==true,
            Earlier(row).ElementAtOrDefault(prior.SelectedIndex-1)?.Attempt??"");
        var verdict=db.PreviewReview(e);
        if(save){
            if(MessageBox.Show($"{ReceiptLabel(row)}\n{verdict.Result}\n三集终局剔除将关闭整番追踪、下载和上传。确认登记本机证据？","登记离线回查",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            verdict=db.RecordReview(e);Reload(db);
        }
        feedback.Text=$"{(save?"已登记":"预览")}：{verdict.Result} · 审核修订终局失败 {verdict.Failures}/3 · 流量修订终局 {verdict.TrafficAttempts}/2";
    }
}

