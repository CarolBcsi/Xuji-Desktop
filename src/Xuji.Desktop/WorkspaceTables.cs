using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using Xuji.Core;

namespace Xuji.Desktop;

public partial class MainWindow {
    // Minimum readable widths in display order, followed by the columns
    // that may move to the expanded view (least frequently used first).
    sealed record TableLayout(int[] Widths,int[] Extras);
    static readonly IReadOnlyDictionary<string,TableLayout> TableRules=new Dictionary<string,TableLayout>{
        ["DiscoveryGrid"]=new([182,98,43,62,90,86,76,56,56,56,56,56,158,106,130],[14,13,12,3,7,8,9,11,10,6]),
        ["IntakeRows"]=new([60,177,41,41,96,141,94,94,78,52,141,154,172],[12,5,7,8,6,0,9,10]),
        ["TransferRows"]=new([76,99,78,106,106,94,88,78,134],[5,3,8,6]),
        ["SubmissionRows"]=new([130,44,44,105,108,142,144,192,146,160],[9,8,7,6,4]),
        ["AuditRows"]=new([124,45,110,57,57,57,141,141,83],[6,8,3]),
        ["CaptureTable"]=new([109,102,145,83,82,74,90,148,140],[7,2,8,5]),
        ["CaptureChanges"]=new([113,150,144,135,150],[2,3]),
        ["ArchiveGateRows"]=new([63,101,91,148,137,62,100,145],[7,3,6]),
        ["RecoveryRows"]=new([105,100,75,150,58,152,117,184],[7,6,4,1]),
        ["AssetRows"]=new([56,165,92,155,145,98,180],[6,5]),
        ["MigrationAuditGrid"]=new([99,140,95,245],[]),
        ["DownloadWaitRows"]=new([173,95,117,112,197,166,80,166,66,124],[7,8,9,6,2,5]),
        ["EpisodeRows"]=new([47,60,57,57,57,93,88,70,97,161,103,148,137],[11,12,10,8,1,7,2]),
        ["InboxRows"]=new([64,130,46,165,118,96,95,280],[7,5,4]),
        ["DailySummaryGrid"]=new([100,63,75,95,166,108,46,46,149,139],[8,9,0,1]),
        ["TitleHistoryGrid"]=new([153,82,131,131,47,98,96,187],[6,5,4,0]),
        ["CatalogRows"]=new([90,102,141,85,141,141,95,210],[5,6,7]),
        ["HistoryAuditGrid"]=new([147,42,42,98,170,86,126,80,126,86,116,110,144,132],[9,10,11,12,13,8,7,6,5]),
    };
    // Evaluate once per changed snapshot. Numbers such as episode zero and
    // failure counts are real values, not generic placeholders. Only listed
    // optional fields may disappear; a command column is never hidden here.
    internal static int EmptyDetails(DataGrid grid){
        int mask=0;
        void Omit(int index,bool absent){if(absent)mask|=1<<index;}
        if(grid.Items.Count==0)return 0;
        switch(grid.Name){
            case "DiscoveryGrid" when grid.ItemsSource is IEnumerable<DiscoveryRow> observed:
                Omit(3,!observed.Any(x=>WorkNames.HasText(x.Region)));
                Omit(4,!observed.Any(x=>WorkNames.HasText(x.Gaps)));
                Omit(5,!observed.Any(x=>WorkNames.HasText(x.Tail)));
                Omit(7,!observed.Any(x=>WorkNames.HasText(x.Source)));
                Omit(8,!observed.Any(x=>WorkNames.HasText(x.Local)));
                Omit(9,!observed.Any(x=>WorkNames.HasText(x.Rendered)));
                Omit(10,!observed.Any(x=>WorkNames.HasText(x.Published)));
                Omit(11,!observed.Any(x=>WorkNames.HasText(x.Review)));
                Omit(12,!observed.Any(x=>x.LastGood!=null));
                break;
            case "IntakeRows" when grid.ItemsSource is IEnumerable<IntakeJob> intake:
                Omit(7,!intake.Any(x=>x.Resumed>0));
                Omit(8,!intake.Any(x=>x.RenderId>0));
                Omit(10,!intake.Any(x=>x.State=="retry"));
                Omit(11,!intake.Any(x=>WorkNames.HasText(x.Error)));
                Omit(12,!intake.Any(x=>WorkNames.HasText(x.Local)));
                break;
            case "AssetRows" when grid.ItemsSource is IEnumerable<AssetPreview> files:
                Omit(3,!files.Any(x=>WorkNames.HasText(x.Target)&&x.Target!=x.Name));
                Omit(4,!files.Any(x=>WorkNames.HasText(x.Protection)));
                Omit(6,!files.Any(x=>WorkNames.HasText(x.Digest)));
                break;
            case "DownloadWaitRows" when grid.ItemsSource is IEnumerable<DownloadWaitRow> waiting:
                Omit(4,!waiting.Any(x=>WorkNames.HasText(x.Reason)));
                Omit(5,!waiting.Any(x=>x.RetryAt!=null));
                Omit(9,!waiting.Any(x=>WorkNames.HasText(x.Site)));
                break;
            case "CatalogRows" when grid.ItemsSource is IEnumerable<CatalogWatch> sources:
                Omit(2,!sources.Any(x=>x.LastGood!=null));
                Omit(4,!sources.Any(x=>x.Due!=null));
                Omit(5,!sources.Any(x=>x.LastAttempt!=null));
                break;
            case "EpisodeRows" when grid.ItemsSource is IEnumerable<EpisodePanel.Line> episodes:
                Omit(6,!episodes.Any(x=>WorkNames.HasText(x.Cell.Membership)));
                Omit(7,!episodes.Any(x=>WorkNames.HasText(x.Intake)));
                Omit(8,!episodes.Any(x=>WorkNames.HasText(x.Plan)));
                Omit(10,!episodes.Any(x=>WorkNames.HasText(x.Cell.Collection)));
                Omit(11,!episodes.Any(x=>x.Cell.Aid>0));
                Omit(12,!episodes.Any(x=>WorkNames.HasText(x.Cell.Bvid)));
                break;
        }
        return mask;
    }
    // An empty WPF DataGrid reports a scroll extent of zero even if its
    // headers overflow. Give headers their measured widths while it is empty,
    // then restore the normal, scrollable layout as soon as rows arrive.
    sealed class ManagedTable {
        public readonly TableLayout Layout;
        public int[] HeaderWidths {get;private set;}=[];
        public readonly Style? Standard;
        Style? compact;
        public bool Filled;
        public int Missing,Previous=-1;
        public bool Overflow;
        public int Count=-1;
        public bool Condensed;
        public ManagedTable(DataGrid grid,TableLayout layout){
            Layout=layout;
            Filled=grid.HasItems;
            Missing=EmptyDetails(grid);
            Standard=grid.ColumnHeaderStyle;
        }
        public Style Compact(DataGrid grid){
            if(compact!=null)return compact;
            compact=new Style(typeof(DataGridColumnHeader),Standard??grid.TryFindResource(typeof(DataGridColumnHeader)) as Style);
            compact.Setters.Add(new Setter(FontSizeProperty,12d));
            // With no rows WPF has no horizontal scroll extent. Fit all 14
            // history headings in the 660 DIP pane beside the navigation.
            int inset=grid.Name=="HistoryAuditGrid"?1:3;
            compact.Setters.Add(new Setter(Control.PaddingProperty,new Thickness(inset,8,inset,8)));
            compact.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty,HorizontalAlignment.Center));
            var face=new Typeface(grid.FontFamily,FontStyles.Normal,FontWeights.SemiBold,FontStretches.Normal);
            double dpi=VisualTreeHelper.GetDpi(grid).PixelsPerDip;
            HeaderWidths=grid.Columns.Select(c=>4+2*inset+(int)Math.Ceiling(new FormattedText(c.Header?.ToString()??"",
                System.Globalization.CultureInfo.CurrentCulture,grid.FlowDirection,face,12,Brushes.Black,null,
                TextOptions.GetTextFormattingMode(grid),dpi).Width)).ToArray();
            return compact;
        }
    }
    readonly Dictionary<DataGrid,ManagedTable> managedTables=new();
    readonly HashSet<string> expandedTables=[];
    static IEnumerable<DataGrid> PageGrids(DependencyObject root){
        if(root is DataGrid grid){yield return grid;yield break;}
        for(int n=0;n<VisualTreeHelper.GetChildrenCount(root);n++)
            foreach(var child in PageGrids(VisualTreeHelper.GetChild(root,n)))yield return child;
    }
    void AdjustTable(DataGrid grid,bool force=false){
        if(!grid.IsVisible||grid.ActualWidth<100||!managedTables.TryGetValue(grid,out var info))return;
        var plan=info.Layout;
        var columns=grid.Columns;
        if(columns.Count!=plan.Widths.Length)return;
        int available=(int)Math.Floor(grid.ActualWidth-SystemParameters.VerticalScrollBarWidth-6);
        bool Missing(int i)=>(info.Missing&(1<<i))!=0;
        int total=0;
        for(int i=0;i<columns.Count;i++)if(!Missing(i))total+=plan.Widths[i];
        int hidden=0;
        info.Overflow=false;
        while(total>available&&hidden<plan.Extras.Length){
            int i=plan.Extras[hidden++];
            if(Missing(i))continue;
            total-=plan.Widths[i];info.Overflow=true;
        }
        bool showAll=expandedTables.Contains(ActiveKey);
        int count=showAll?0:hidden;
        bool condensed=showAll&&hidden>0&&!grid.HasItems;
        if(force||count!=info.Count||condensed!=info.Condensed||info.Previous!=info.Missing){
            info.Previous=info.Missing;
            info.Count=count;
            if(condensed!=info.Condensed){
                info.Condensed=condensed;
                if(condensed)grid.ColumnHeaderStyle=info.Compact(grid);
                else if(info.Standard!=null)grid.ColumnHeaderStyle=info.Standard;
                else grid.ClearValue(DataGrid.ColumnHeaderStyleProperty);
            }
            for(int i=0;i<columns.Count;i++){
                var column=columns[i];
                var visible=!Missing(i)&&!plan.Extras.AsSpan(0,count).Contains(i);
                column.Visibility=visible?Visibility.Visible:Visibility.Collapsed;
                if(!visible)continue;
                int min=condensed?info.HeaderWidths[i]:plan.Widths[i];
                column.MinWidth=min;
                column.Width=new DataGridLength(min,DataGridLengthUnitType.Star);
            }
        }
    }
    void ChangeTableColumns(object sender,RoutedEventArgs e){
        if(!expandedTables.Add(ActiveKey))expandedTables.Remove(ActiveKey);
        FitPageTables();
    }
    void FitPageTables(){
        bool hasMore=false;
        foreach(var grid in PageGrids(Pages)){
            if(!grid.IsVisible||!TableRules.TryGetValue(grid.Name,out var rule)||grid.Columns.Count!=rule.Widths.Length)continue;
            if(!managedTables.ContainsKey(grid)){
                var info=new ManagedTable(grid,rule);
                managedTables.Add(grid,info);
                grid.HeadersVisibility=DataGridHeadersVisibility.Column;
                grid.HorizontalScrollBarVisibility=ScrollBarVisibility.Auto;
                foreach(var col in grid.Columns.OfType<DataGridTextColumn>()){
                    var style=new Style(typeof(TextBlock),col.ElementStyle);
                    style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis));
                    style.Setters.Add(new Setter(ToolTipProperty,new Binding("Text"){RelativeSource=RelativeSource.Self}));
                    col.ElementStyle=style;
                }
                grid.SizeChanged+=(_,e)=>{if(e.WidthChanged&&grid.IsVisible){AdjustTable(grid);ScheduleFitTables();}};
                ((System.Collections.Specialized.INotifyCollectionChanged)grid.Items).CollectionChanged+=(_,_)=>{
                    // HasItems can lag the collection's own notification.
                    bool filled=grid.Items.Count>0;
                    int missing=EmptyDetails(grid);
                    if(info.Filled==filled&&info.Missing==missing)return;
                    info.Filled=filled;
                    info.Missing=missing;
                    if(grid.IsVisible)ScheduleFitTables();
                };
            }
            AdjustTable(grid);
            hasMore|=managedTables[grid].Overflow;
        }
        bool expanded=expandedTables.Contains(ActiveKey);
        TableColumns.Visibility=hasMore?Visibility.Visible:Visibility.Collapsed;
        TableColumns.Content=expanded?"常用列":"全部列";
        TableColumns.ToolTip=expanded?"按窗口宽度显示常用列":"展开其余列，可横向滚动查看完整信息";
    }
    bool fittingTables;
    void ScheduleFitTables(){
        if(fittingTables)return;
        fittingTables=true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(()=>{
            fittingTables=false;
            if(IsLoaded)FitPageTables();
        }));
    }
}
