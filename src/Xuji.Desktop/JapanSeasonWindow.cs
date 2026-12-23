using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Xuji.Core;

namespace Xuji.Desktop;

internal sealed class JapanSeasonWindow:Window {
    readonly ComboBox year=new(){Width=88},quarter=new(){Width=108,ItemsSource=new[]{"1–3 月","4–6 月","7–9 月","10–12 月"}};
    readonly ComboBox origin=new(){Width=114,ItemsSource=new[]{"日本","产地待核","非日本"},SelectedIndex=0};
    readonly ComboBox format=new(){Width=138,ItemsSource=new[]{"全部形式","动画","动画剧场版","三次元","特摄"},SelectedIndex=0};
    readonly TextBox search=new(){Width=200,MaxLength=180,ToolTip="输入中文名、原名、编号或形式"};
    readonly DataGrid list=new(){IsReadOnly=true,CanUserAddRows=false,AutoGenerateColumns=false,RowHeight=34,
        HeadersVisibility=DataGridHeadersVisibility.Column,SelectionMode=DataGridSelectionMode.Extended};
    readonly TextBlock summary=new(){Margin=new(5),TextWrapping=TextWrapping.Wrap};
    readonly TextBlock detail=new(){Margin=new(5),TextWrapping=TextWrapping.Wrap};
    readonly TextBlock status=new(){Margin=new(5),TextWrapping=TextWrapping.Wrap};
    readonly Button fetch=new(){Content="查询季度"},track=new(){Content="加入追踪",IsEnabled=false};
    readonly Func<int,int,IProgress<string>,CancellationToken,Task<JapanSeasonCandidate[]>> discover;
    CancellationTokenSource? pending;
    Dictionary<int,string> owners=[];
    JapanSeasonCandidate[] rows=[];
    internal int SavedId{get;private set;}
    internal string? SavedShow{get;private set;}
    internal string Result{get;private set;}="";
    internal JapanSeasonWindow(Func<int,int,IProgress<string>,CancellationToken,Task<JapanSeasonCandidate[]>>? query=null){
        discover=query??JapanSeason.DiscoverAsync;
        Title="Bangumi · 日本当季作品";Width=1000;Height=680;MinWidth=655;MinHeight=490;
        SourceUi.Dialog(this);SourceUi.Primary(fetch);
        summary.Foreground=status.Foreground=SourceUi.Secondary;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        var current=JapanSeason.Quarter(DateTimeOffset.UtcNow);
        year.ItemsSource=Enumerable.Range(1900,current.Year-1898).Reverse();year.SelectedItem=current.Year;
        quarter.SelectedIndex=current.Quarter-1;
        var close=new Button{Content="关闭",IsCancel=true};
        static WrapPanel Line(params FrameworkElement[] items){
            var line=new WrapPanel();
            foreach(var item in items){
                item.Margin=new(4);item.VerticalAlignment=VerticalAlignment.Center;
                if(item is Control c)c.Padding=new(8,5,8,5);
                line.Children.Add(item);
            }
            return line;
        }
        var header=new StackPanel{Children={
            Line(new Label{Content="首播季度"},year,quarter,fetch),
            Line(new Label{Content="产地"},origin,format,SourceUi.Search(search,"番名、编号或形式")),
            summary
        }};
        var footer=new StackPanel{Children={detail,status,Line(track,close)}};
        var card=SourceUi.Card(header);
        DockPanel.SetDock(card,Dock.Top);DockPanel.SetDock(footer,Dock.Bottom);
        foreach(var (title,path,width) in new[]{("作品","Title",225),("原名","Entry.Name",200),("首播日期","Date",109),
            ("形式","Format",130),("产地","Country",100),("编号","Id",82),("依据","Evidence",330)})
            list.Columns.Add(new DataGridTextColumn{Header=title,Binding=new Binding(path){Mode=BindingMode.OneWay},Width=width});
        Content=new DockPanel{Margin=new(12),Children={card,footer,SourceUi.List(list,"当前筛选下暂无作品。可核对季度、产地或形式。")}};
        void Reset(){
            rows=[];Filter();status.Text="请查询所选季度，首播日期按北京时间划分。";
        }
        year.SelectionChanged+=(_,_)=>Reset();quarter.SelectionChanged+=(_,_)=>Reset();
        origin.SelectionChanged+=(_,_)=>Filter();format.SelectionChanged+=(_,_)=>Filter();search.TextChanged+=(_,_)=>Filter();
        list.SelectionChanged+=(_,_)=>Selection();
        fetch.Click+=async(_,_)=>await Fetch();
        track.Click+=(_,_)=>Apply();
        Closed+=(_,_)=>pending?.Cancel();
        ContentRendered+=async(_,_)=>await Fetch();
    }
    async Task Fetch(){
        if(pending!=null){pending.Cancel();return;}
        using var stop=new CancellationTokenSource();
        pending=stop;
        year.IsEnabled=quarter.IsEnabled=false;fetch.Content="取消查询";
        rows=[];Filter();status.Text="正在核对 Bangumi 当季作品和产地…";
        try{
            using(var db=new Store(RuntimePaths.Database)){
                db.CheckSubjectSearch();
                owners=db.BangumiOwners();
            }
            var progress=new Progress<string>(s=>{if(pending==stop&&!stop.IsCancellationRequested)status.Text=s;});
            var found=await discover((int)year.SelectedItem,quarter.SelectedIndex+1,progress,stop.Token);
            stop.Token.ThrowIfCancellationRequested();
            rows=found;
            status.Text="按 Ctrl 或 Shift 多选。只新增追踪，下载和投稿需另行开启。已关联的作品会跳过。";
        }catch(OperationCanceledException){status.Text="查询已取消，未改动名单。";}
        catch(Exception e){status.Text="没有采用本次结果。"+e.Message;}
        finally{
            pending=null;year.IsEnabled=quarter.IsEnabled=true;fetch.Content="查询季度";Filter();
        }
    }
    void Filter(){
        string q=search.Text.Trim().TrimStart('#');
        bool Match(JapanSeasonCandidate r)=>format.SelectedIndex switch{
            1=>r.Type==2,2=>r.Type==2&&(r.Format.Contains("剧场版")||r.Format.Contains("劇場版")||r.Format.Contains("电影")),
            3=>r.Type==6,4=>r.Format.StartsWith("特摄",StringComparison.Ordinal),_=>true
        };
        var shown=rows.Where(r=>r.Status==origin.SelectedItem as string&&Match(r)&&
            (q==""||new[]{r.Title,r.Entry.Name,r.Id.ToString(),r.Format}.Any(t=>t.Contains(q,StringComparison.OrdinalIgnoreCase)))).ToArray();
        list.UnselectAll();list.ItemsSource=shown;
        summary.Text=$"日本 {rows.Count(x=>x.IsJapan)} 部   ·   产地待核 {rows.Count(x=>x.Origin==JapanOrigin.Unknown)} 部   ·   非日本 {rows.Count(x=>x.Origin==JapanOrigin.Other)} 部   ·   当前显示 {shown.Length} 部";
        Selection();
    }
    JapanSeasonCandidate[] Selected()=>list.SelectedItems.OfType<JapanSeasonCandidate>()
        .Where(x=>x.IsJapan&&!owners.ContainsKey(x.Id)&&rows.Contains(x)).ToArray();
    void Selection(){
        var first=list.SelectedItem as JapanSeasonCandidate;
        int count=Selected().Length;
        track.IsEnabled=pending==null&&origin.SelectedIndex==0&&count>0;
        track.Content=$"加入追踪（{count} 部）";
        detail.Text=first==null?"选择一项查看产地依据。待核和非日本作品仅供查看。":
            $"{first.Title}  ·  {first.Evidence}"+(owners.TryGetValue(first.Id,out var owner)?$"  ·  已关联 {owner}":"");
    }
    void Apply(){
        if(pending!=null||origin.SelectedIndex!=0)return;
        var selected=Selected();
        if(selected.Length==0)return;
        int added=0;
        var errors=new List<string>();
        try{
            using var db=new Store(RuntimePaths.Database);
            foreach(var item in selected){
                try{
                    SavedShow=db.TrackJapanSeason(item,(int)year.SelectedItem,quarter.SelectedIndex+1);
                    SavedId=item.Id;added++;
                }catch(Exception ex){errors.Add($"#{item.Id} {ex.Message}");}
            }
        }catch(Exception e){errors.Add(e.Message);}
        Result=$"新增追踪 {added} 部，未开启下载或投稿。"+(errors.Count>0?$"未加入 {errors.Count} 部。"+string.Join("；",errors.Take(2)):"");
        if(added>0)DialogResult=true;else status.Text=Result;
    }
}
