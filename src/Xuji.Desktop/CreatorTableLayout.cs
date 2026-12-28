using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;

namespace Xuji.Desktop;

// Keep the work and the decision in the grid. Identifiers and long notes are
// still available in the selected row and the copy action at every width.
internal static class CreatorTableLayout {
    internal static void Fit<T>(DataGrid grid,(int Size,int MinWidth)[] layout,
        Func<int,T,bool>? filled=null){
        if(layout.Length!=grid.Columns.Count)throw new ArgumentException(nameof(layout));
        var columns=grid.Columns.ToArray();
        var shown=new bool[columns.Length];
        for(int i=0;i<columns.Length;i++){
            if(columns[i] is DataGridTextColumn {ElementStyle:null} text)text.ElementStyle=CreatorLabels.Cell();
        }
        double lastWidth=-1;
        void Resize(double width){
            bool changed=lastWidth!=width;
            int reserved=0,weight=0;
            for(int i=0;i<columns.Length;i++){
                bool visible=shown[i]&&width>=layout[i].MinWidth;
                var visibility=visible?Visibility.Visible:Visibility.Collapsed;
                if(columns[i].Visibility!=visibility){
                    columns[i].Visibility=visibility;
                    changed=true;
                }
                if(!visible)continue;
                if(layout[i].Size>0)reserved+=layout[i].Size;
                else weight-=layout[i].Size;
            }
            if(!changed||width<=0)return;
            // When several fixed columns disappear on resize WPF can leave
            // star columns at 20 px. Use the settled viewport, with a stable
            // allowance for a vertical scrollbar, for every visible column.
            lastWidth=width;
            var available=Math.Max(0,width-grid.BorderThickness.Left-grid.BorderThickness.Right-
                SystemParameters.VerticalScrollBarWidth-3-reserved);
            for(int i=0;i<columns.Length;i++){
                if(columns[i].Visibility!=Visibility.Visible)continue;
                int size=layout[i].Size;
                columns[i].Width=new(size>0?size:Math.Floor(available*(-size)/Math.Max(weight,1)));
            }
        }
        void Refresh(){
            for(int i=0;i<columns.Length;i++){
                shown[i]=filled==null||layout[i].MinWidth==0||
                    grid.ItemsSource is IEnumerable<T> rows&&rows.Any(row=>filled(i,row));
            }
            Resize(grid.ActualWidth);
        }
        grid.SizeChanged+=(_,e)=>{if(e.WidthChanged)Resize(e.NewSize.Width);};
        if(filled!=null)((INotifyCollectionChanged)grid.Items).CollectionChanged+=(_,_)=>Refresh();
        Refresh();
    }
    internal static bool Meaningful(string? value)=>!string.IsNullOrWhiteSpace(value)&&
        value.Trim() is not ("—" or "-" or "--" or "未返回" or "不适用");
    internal static string WithoutId(string text){
        int pos=text.LastIndexOf(" · ",StringComparison.Ordinal);
        return pos>0&&long.TryParse(text.AsSpan(pos+3),out _)?text[..pos]:text;
    }
}
