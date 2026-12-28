using Microsoft.Win32;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Xuji.Core;

namespace Xuji.Desktop;

internal sealed class TrackingDifferenceWindow : Window {
    readonly TextBox path=new(){IsReadOnly=true,MinWidth=220,Padding=new Thickness(6)};
    readonly TextBox term=new(){Name="CompareQuery",Width=190,MaxLength=128,Padding=new Thickness(5)};
    readonly ComboBox filter=new(){Name="CompareFilter",ItemsSource=new[]{"全部追踪","站点有缺集","仅排期领先","待关联 Bangumi","尚未查站","允许下载","允许投稿"},SelectedIndex=0,MinWidth=145};
    readonly TextBlock state=Note("正在读取本地记录…"),count=Note("");
    readonly TextBox detail=new(){Name="CompareDetails",IsReadOnly=true,TextWrapping=TextWrapping.Wrap,
        Padding=new Thickness(10),VerticalScrollBarVisibility=ScrollBarVisibility.Auto,MinHeight=82};
    readonly DataGrid table=new(){Name="CompareRows",IsReadOnly=true,AutoGenerateColumns=false,CanUserAddRows=false,
        HeadersVisibility=DataGridHeadersVisibility.Column,SelectionMode=DataGridSelectionMode.Single,MinRowHeight=34,
        GridLinesVisibility=DataGridGridLinesVisibility.Horizontal,EnableRowVirtualization=true};
    readonly Button choose=Button("选择素材目录…"),refresh=Button("刷新本地快照"),inspect=Button("核对全名单"),
        receive=Button("缺集下载并出片"),cancel=Button("取消");
    readonly Button audit=Button("查看逐集进度");
    readonly ProgressBar bar=new(){Height=4,Visibility=Visibility.Hidden};
    WatchDifference[] rows=[];
    CancellationTokenSource? pending;
    string? folder;
    bool closed;
    enum ActionKind { Local, Inspect, Receive }
    static bool LocalFolder(string? value)=>!string.IsNullOrWhiteSpace(value)&&Path.IsPathFullyQualified(value)&&
        !value.StartsWith(@"\\",StringComparison.Ordinal)&&!value.StartsWith("//",StringComparison.Ordinal);
    static Button Button(string label)=>new(){Content=label,Padding=new Thickness(12,6,12,6),Margin=new Thickness(4,0,0,0)};
    static TextBlock Note(string text)=>new(){Text=text,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(5,6,6,6),
        VerticalAlignment=VerticalAlignment.Center};
    public TrackingDifferenceWindow(){
        Title="追踪名单 · 更新与缺集";Width=1290;Height=745;MinWidth=765;MinHeight=510;
        SourceUi.Dialog(this);SourceUi.Primary(inspect);
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        var root=new DockPanel{Margin=new Thickness(16)};Content=root;
        var top=new StackPanel();
        DockPanel.SetDock(top,Dock.Top);root.Children.Add(top);
        var dir=new DockPanel{Margin=new Thickness(0,0,0,8)};
        DockPanel.SetDock(choose,Dock.Right);dir.Children.Add(choose);
        dir.Children.Add(Note("本机素材 · 只读"));dir.Children.Add(path);top.Children.Add(dir);
        inspect.Name="CompareAll";refresh.Name="CompareLocal";cancel.Name="CompareCancel";receive.Name="CompareReceive";
        inspect.ToolTip="仅停止状态可用。按名单逐部更新公开分集与排期，不更改授权或订阅，不下载或投稿。";
        receive.ToolTip="先核对全名单。仅用近 8 小时的本机联网结果，自动选择允许下载的一集，不受筛选或选中行影响。只读原素材，不投稿。";
        ToolTipService.SetShowOnDisabled(receive,true);
        refresh.ToolTip="重读素材文件名与本机已保存记录，不访问网络。";
        audit.Name="CompareCurrentEpisodes";
        audit.ToolTip="查看已配置的原片与出片目录，以及当前账号的回执、稿件和合集。";
        Loaded+=(_,_)=>audit.Visibility=Owner is MainWindow?Visibility.Visible:Visibility.Collapsed;
        audit.Click+=(_,_)=>{
            if(pending!=null||Owner is not MainWindow host)return;
            Close();
            host.Dispatcher.BeginInvoke(new Action(host.ShowCurrentEpisodes));
        };
        top.Children.Add(new WrapPanel{Children={SourceUi.Search(term,"番名或 Bangumi ID"),filter,refresh,inspect,audit,receive,cancel}});
        top.Children.Add(count);
        top.Children.Add(bar);
        var bottom=new StackPanel{Children={state,Note("各列为最高话数；缺号按实际集号差集计算。仅排期不是已上线，站点列出也不等于可下载。选中条目查看来源与版本。")}};
        DockPanel.SetDock(bottom,Dock.Bottom);root.Children.Add(bottom);
        var grid=new Grid();
        grid.RowDefinitions.Add(new(){Height=new GridLength(3,GridUnitType.Star),MinHeight=85});
        grid.RowDefinitions.Add(new(){Height=new GridLength(7)});
        grid.RowDefinitions.Add(new(){Height=new GridLength(1,GridUnitType.Star),MinHeight=82});
        var split=new GridSplitter{HorizontalAlignment=HorizontalAlignment.Stretch,VerticalAlignment=VerticalAlignment.Stretch,
            ResizeDirection=GridResizeDirection.Rows,ResizeBehavior=GridResizeBehavior.PreviousAndNext};
        Grid.SetRow(split,1);Grid.SetRow(detail,2);
        grid.Children.Add(table);grid.Children.Add(split);grid.Children.Add(detail);root.Children.Add(grid);
        foreach(var (label,key,width) in new[]{("番名","Name",205),("Bangumi ID","SubjectLabel",105),("季","Season",42),("本地","Local",68),("站点","Sites",58),
            ("排期至今","Calendar",83),("站点缺号","Missing",96),("仅排期","PlanOnly",80),("更新状态","Status",186),
            ("权限","Permission",145),("核对时间","Checked",115)}){
            var style=new Style(typeof(TextBlock));
            style.Setters.Add(new Setter(MarginProperty,new Thickness(5,2,4,2)));
            if(key is "Name" or "Status" or "PlanOnly" or "Missing"){
                style.Setters.Add(new Setter(TextBlock.TextWrappingProperty,TextWrapping.Wrap));
                style.Setters.Add(new Setter(MaxHeightProperty,key=="Name"?61d:42d));
            }
            style.Setters.Add(new Setter(FrameworkElement.ToolTipProperty,new Binding(key)));
            style.Setters.Add(new Setter(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center));
            style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis));
            table.Columns.Add(new DataGridTextColumn{Header=label,Width=width,Binding=new Binding(key){Mode=BindingMode.OneWay},ElementStyle=style});
        }
        table.FrozenColumnCount=1;
        table.SizeChanged+=(_,e)=>{if(e.WidthChanged)FitColumns(table.ItemsSource as WatchDifference[]??[]);};
        table.SelectionChanged+=(_,_)=>{
            if(table.SelectedItem is not WatchDifference row){detail.Text="无匹配条目";return;}
            string Field(string label,string value)=>WorkNames.HasText(value)?"　"+label+" "+value:"";
            var detailText=row.Detail.Replace("本机已有：—　站点已列：—　缺集含简中标记：—\n","",StringComparison.Ordinal);
            detail.Text=row.Name+(row.Season>0?$"　第 {row.Season} 季":"")+
                (row.TotalEpisodes is int count?row.TotalEstimated?$"　约 {count} 话（来源推定）":$"　共 {count} 话":"")+
                Field("Bangumi",row.SubjectLabel)+"　"+row.Permission+"　"+row.Status+Field("核对",row.Checked)+"\n"+
                (Field("本地",row.Local)+Field("来源",row.Sites)+Field("排期",row.Calendar)+Field("缺集",row.Missing)+
                    Field("仅排期",row.PlanOnly)).TrimStart()+(WorkNames.HasText(detailText)?"\n"+detailText:"");
        };
        term.TextChanged+=(_,_)=>Filter();filter.SelectionChanged+=(_,_)=>Filter();
        choose.Click+=async(_,_)=>{
            if(pending!=null)return;
            var picker=new OpenFolderDialog{Title="选择本机素材根目录（只读）",AddToRecent=false,Multiselect=false,DereferenceLinks=false};
            if(picker.ShowDialog(this)!=true)return;
            folder=picker.FolderName;
            rows=[];Filter();
            await Load(ActionKind.Local);
        };
        cancel.Click+=(_,_)=>{pending?.Cancel();cancel.IsEnabled=false;state.Text="正在取消，请稍候…";};
        refresh.Click+=async(_,_)=>await Load(ActionKind.Local);
        inspect.Click+=async(_,_)=>await Load(ActionKind.Inspect);
        receive.Click+=async(_,_)=>await Load(ActionKind.Receive);
        ContentRendered+=async(_,_)=>await Load(ActionKind.Local);
        Closed+=(_,_)=>{closed=true;pending?.Cancel();};
        inspect.IsEnabled=receive.IsEnabled=cancel.IsEnabled=false;
    }

    void FitColumns(WatchDifference[] list){
        int[] minimum=[208,106,43,65,58,82,94,89,173,145,115];
        bool[] show=[true,true,true,true,true,true,true,true,true,true,true];
        if(list.Length>0){
            show[2]=list.Any(x=>x.Season>0);
            show[3]=list.Any(x=>WorkNames.HasText(x.Local));
            show[4]=list.Any(x=>WorkNames.HasText(x.Sites));
            show[5]=list.Any(x=>WorkNames.HasText(x.Calendar));
            show[6]=list.Any(x=>WorkNames.HasText(x.Missing));
            show[7]=list.Any(x=>WorkNames.HasText(x.PlanOnly));
            show[10]=list.Any(x=>WorkNames.HasText(x.Checked));
        }
        int width=Enumerable.Range(0,show.Length).Where(i=>show[i]).Sum(i=>minimum[i]);
        foreach(int optional in new[]{9,10,1,2,5,7}){
            if(width+25<=table.ActualWidth)break;
            if(show[optional]){show[optional]=false;width-=minimum[optional];}
        }
        var remaining=Math.Max(0,table.ActualWidth-25-width);
        for(int i=0;i<show.Length;i++){
            var col=table.Columns[i];
            col.Visibility=show[i]?Visibility.Visible:Visibility.Collapsed;
            col.MinWidth=minimum[i];
            col.Width=minimum[i]+(i==0?remaining*.65:i==8?remaining*.35:0);
        }
    }
    void Filter(){
        string? last=(table.SelectedItem as WatchDifference)?.Id;
        string key=term.Text.Trim();
        var list=rows.Where(x=>(key.StartsWith('#')?x.Subject>0&&x.SubjectLabel==key[1..]:
            $"{x.Name} {x.SubjectLabel}".Contains(key,StringComparison.OrdinalIgnoreCase))&&
            (filter.SelectedIndex switch{
                1=>x.Missing!="—",2=>x.PlanOnly!="—",3=>x.Subject==0,4=>x.Checked=="—",
                5=>x.Permission.Contains("下载"),6=>x.Permission.Contains("投稿"),_=>true
            })).ToArray();
        FitColumns(list);
        table.ItemsSource=list;
        table.SelectedItem=list.FirstOrDefault(x=>x.Id==last)??list.FirstOrDefault();
        if(list.Length==0)detail.Text="无匹配条目";
        count.Text=$"显示 {list.Length} / {rows.Length} 部　站点列出本机未见 {rows.Count(x=>x.Missing!="—")} 部　仅排期缺号 {rows.Count(x=>x.PlanOnly!="—")} 部　未关联 {rows.Count(x=>x.Subject==0)} 部";
    }

    async Task Load(ActionKind action){
        if(closed||pending!=null)return;
        bool online=action==ActionKind.Inspect,download=action==ActionKind.Receive;
        bool stopped=inspect.IsEnabled,eligible=false;
        using var source=new CancellationTokenSource();
        pending=source;
        choose.IsEnabled=refresh.IsEnabled=inspect.IsEnabled=receive.IsEnabled=audit.IsEnabled=false;
        cancel.IsEnabled=true;bar.Visibility=Visibility.Visible;bar.IsIndeterminate=true;
        state.Text=download?"正在从全名单选择一集，下载并出片，不投稿…":
            online?"正在按追踪名单核对，联网读取可能需要数分钟…":"正在读取本机素材与最近一次站点记录…";
        var progress=new Progress<string>(message=>{if(!closed&&pending==source&&!source.IsCancellationRequested)state.Text=message;});
        string? selected=folder;
        string? receipt=null;
        try{
            var result=await Task.Run(async()=>{
                using var db=new Store(RuntimePaths.Database);
                var ct=source.Token;
                ct.ThrowIfCancellationRequested();
                string? root=selected??TrackedLocalFiles.Locate();
                if(download){
                    if(db.Control().Intent!="stopped")throw new InvalidOperationException("请先停止主队列。");
                    if(root==null||!LocalFolder(root)||!Directory.Exists(root))
                        throw new InvalidOperationException("请先选择本机素材目录，原素材仅供读取。");
                    receipt=await db.ReceivePublicVodAsync(root,progress,ct).ConfigureAwait(false);
                }
                if(online)await db.InspectTrackedAsync(progress,ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                var values=db.TrackingComparison(root,ct);
                if(values.Any(x=>!WorkNames.IsName(x.Name,x.Id,x.Subject))){
                    var names=WorkNames.Read(db);
                    values=values.Select(x=>WorkNames.IsName(x.Name,x.Id,x.Subject)?x:x with{Name=names.ForShow(x.Id)}).ToArray();
                }
                var allowed=db.Shows().Where(s=>s.Tracking&&s.Download).Select(s=>s.Id).ToHashSet();
                var missing=values.Where(x=>allowed.Contains(x.Id)&&x.Missing.Any(char.IsDigit)).ToArray();
                return (root,values,hasMissing:missing.Length>0,fresh:missing.Any(x=>x.FreshLocal),ready:db.Control().Intent=="stopped");
            },source.Token);
            if(closed)return;
            source.Token.ThrowIfCancellationRequested();
            stopped=result.ready;folder=result.root;rows=result.values;
            eligible=LocalFolder(folder)&&result.fresh;
            path.Text=folder??"未定位素材目录，请选择后刷新。";path.ToolTip=folder;
            Filter();
            state.Text=receipt??((online?"已完成本轮核对。":"已读取本地快照，未联网。")+
                (folder==null?" 未盘点素材，不判断缺集。":"")+
                (!stopped?" 主队列运行中，停止后可核对和补集。":eligible?" 可自动下载并出片一集，不投稿。":
                    result.hasMissing?" 请先核对全名单，再下载缺集。":""));
        }catch(OperationCanceledException)when(source.IsCancellationRequested){
            if(!closed)state.Text=receipt!=null?receipt+" 已取消刷新。":"已取消。请刷新本地快照查看已完成的部分。";
        }catch(Exception e){
            if(!closed)state.Text=receipt!=null?receipt+" 未能刷新列表，请刷新本地快照。":
                download?"下载出片未完成："+(e is OperationCanceledException?"连接超时，请稍后重试。":e.Message):
                e is IOException?"读取失败或已有核对任务。请确认目录及运行状态，再刷新本地快照。":"核对未完成："+e.Message;
        }finally{
            pending=null;
            if(!closed){
                bar.IsIndeterminate=false;bar.Visibility=Visibility.Hidden;
                choose.IsEnabled=refresh.IsEnabled=audit.IsEnabled=true;inspect.IsEnabled=stopped;receive.IsEnabled=stopped&&eligible;cancel.IsEnabled=false;
            }
        }
    }
}
