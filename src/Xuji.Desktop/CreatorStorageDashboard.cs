using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class CreatorWorkspace {
    internal sealed class StorageDashboard:UserControl {
        readonly TextBlock total=Label("StorageTotal",18,true),status=Label("StorageStatus"),
            warning=Label("StorageWarnings"),last=Label("StorageLastSweep"),title=Label("StorageWork",14,true),
            reason=Label("StorageReason"),selected=Label("StorageDetail");
        readonly Button usage=HoldAction("StorageByUse","按用途"),titles=HoldAction("StorageByTitle","按作品");
        readonly TextBox query=new(){Name="StorageSearch",MaxLength=100,Padding=new(6,3,6,3)};
        readonly StackPanel content=new(),categories=new(),works=new();
        readonly StorageTable main=new("StorageTitles","作品"),detail=new("StorageEpisodes","集数");
        StorageLine[] all=[];
        bool byTitle,titlesBound;

        static TextBlock Label(string name,int size=13,bool strong=false){
            var text=CreatorVisual.Text("",strong?CreatorVisual.Ink:CreatorVisual.Muted,size,strong);
            text.Name=name;
            return text;
        }
        public StorageDashboard(){
            Name="StorageDashboard";
            Margin=new(0,0,0,8);
            var summary=new StackPanel{Children={total,status,warning,last}};
            total.Foreground=CreatorVisual.Accent;
            warning.Margin=new(0,3,0,0);
            AutomationProperties.SetLiveSetting(status,AutomationLiveSetting.Polite);
            AutomationProperties.SetLiveSetting(warning,AutomationLiveSetting.Polite);
            AutomationProperties.SetLiveSetting(reason,AutomationLiveSetting.Polite);
            var tabs=new WrapPanel{Margin=new(0,8,0,6),Children={usage,titles,
                CreatorVisual.Text("按占用从大到小排列")}};
            usage.Click+=(_,_)=>Switch(false);
            titles.Click+=(_,_)=>Switch(true);
            var clear=HoldAction("StorageClearSearch","清空");
            clear.Margin=new(5,0,0,0);
            clear.Click+=(_,_)=>{query.Clear();query.Focus();};
            query.TextChanged+=(_,_)=>Filter();
            DockPanel.SetDock(clear,Dock.Right);
            var search=new DockPanel{Margin=new(0,0,0,6),Children={clear,CreatorVisual.Search(query,"按作品名查找…")}};
            var left=new StackPanel{Children={search,main}};
            var right=new StackPanel{Children={title,reason,detail,selected}};
            title.Margin=new(0,0,0,3);
            reason.Margin=new(0,0,0,5);
            selected.Margin=new(0,5,0,0);
            var split=new Grid{ColumnDefinitions={new(),new()},RowDefinitions={new(){Height=GridLength.Auto},new(){Height=GridLength.Auto}},
                Children={left,right}};
            void Fit(double width){
                bool narrow=width<664;
                split.ColumnDefinitions[1].Width=narrow?new GridLength(0):new GridLength(1,GridUnitType.Star);
                Grid.SetRow(right,narrow?1:0);Grid.SetColumn(right,narrow?0:1);
                right.Margin=narrow?new(0,10,0,0):new(12,0,0,0);
                main.Table.Height=narrow?173:263;
                detail.Table.Height=narrow?145:198;
            }
            Fit(0);
            split.SizeChanged+=(_,args)=>Fit(args.NewSize.Width);
            works.Children.Add(split);
            main.Table.SelectionChanged+=(_,_)=>Details();
            detail.Table.SelectionChanged+=(_,_)=>DetailNote();
            content.Children.Add(tabs);
            content.Children.Add(CreatorVisual.Card(new Grid{Children={categories,works}},10));
            Content=new StackPanel{Children={CreatorVisual.Card(summary,10),content}};
            Switch(false);
        }

        void Switch(bool showTitles){
            byTitle=showTitles;
            CreatorVisual.SetAction(usage,!byTitle);
            CreatorVisual.SetAction(titles,byTitle);
            AutomationProperties.SetItemStatus(usage,!byTitle?"当前视图":"");
            AutomationProperties.SetItemStatus(titles,byTitle?"当前视图":"");
            categories.Visibility=byTitle?Visibility.Collapsed:Visibility.Visible;
            works.Visibility=byTitle?Visibility.Visible:Visibility.Collapsed;
            if(byTitle&&!titlesBound)Filter();
        }
        internal void Reset(string message){
            all=[];titlesBound=false;main.Bind([]);detail.Bind([]);
            categories.Children.Clear();
            content.Visibility=Visibility.Collapsed;
            total.Text=message;status.Text=warning.Text=last.Text="";
            title.Text=selected.Text=reason.Text="";
        }
        internal void Display(StorageDisplay report){
            all=report.Works;titlesBound=false;
            total.Text=$"{StorageSize(report.Bytes)}  ·  {report.Files:N0} 个文件  ·  {report.Titles:N0} 部作品";
            status.Text=$"{DateTime.Now:HH:mm} 统计下载与出片目录，含工作区。文件逻辑大小不等于可回收量。";
            var notes=new List<string>();
            if(report.Skipped>0)notes.Add($"仅部分统计，跳过 {report.Skipped:N0} 项，可能是链接或暂不可读的目录和文件");
            if(report.Duplicates>0)notes.Add($"已合并 {report.Duplicates:N0} 条重复路径，同一文件只计一次");
            if(report.Unresolved>0)notes.Add($"归属资料有 {report.Unresolved:N0} 处未能核实");
            if(all.Any(work=>!work.Assigned))notes.Add("在「按作品」查看未确认或共享文件");
            warning.Text=string.Join("。",notes)+(notes.Count>0?"。":"");
            warning.Foreground=report.Skipped>0||report.Unresolved>0?CreatorVisual.Danger:CreatorVisual.Muted;
            warning.Visibility=notes.Count==0?Visibility.Collapsed:Visibility.Visible;
            last.Text=report.LastSweep.Length==0?"":"最近清理  "+report.LastSweep;
            last.Visibility=last.Text.Length==0?Visibility.Collapsed:Visibility.Visible;
            categories.Children.Clear();
            foreach(var row in report.Categories){
                var value=CreatorVisual.Text(row.Size,CreatorVisual.Accent,14,true);
                DockPanel.SetDock(value,Dock.Right);
                var label=CreatorVisual.Text(row.Label,CreatorVisual.Ink,14);
                label.Margin=new(0,0,7,0);
                var line=new DockPanel{Children={value,label},ToolTip=row.Description};
                AutomationProperties.SetName(line,row.Description);
                var meter=new ProgressBar{Height=4,BorderThickness=new(0),Background=CreatorVisual.Edge,
                    Foreground=CreatorVisual.Accent,Margin=new(0,3,0,7),Maximum=100,
                    Value=report.Bytes>0?100d*row.Bytes/report.Bytes:0,ToolTip=row.Description};
                AutomationProperties.SetName(meter,row.Label+"占总量比例");
                categories.Children.Add(line);
                categories.Children.Add(meter);
            }
            content.Visibility=Visibility.Visible;
            if(byTitle)Filter();
        }
        void Filter(){
            titlesBound=true;
            var words=CreatorVisual.Terms(query.Text);
            var hits=words.Length==0?all:all.Where(row=>words.All(word=>
                row.Label.Contains(word,StringComparison.CurrentCultureIgnoreCase))).ToArray();
            main.Bind(hits);
            Details();
        }
        void Details(){
            var row=main.Table.SelectedItem as StorageLine;
            title.Text=row?.Description??(all.Length==0?"目录里暂未统计到文件。":
                main.Table.Items.Count==0?"没有匹配的作品，请调整搜索词。":"请选择一部作品。");
            reason.Text=row?.Note??"";
            detail.Visibility=row==null?Visibility.Collapsed:Visibility.Visible;
            detail.Table.Columns[0].Header=row?.Assigned==true?"集数":"用途";
            AutomationProperties.SetName(detail.Table,row==null?"占用明细":row.Label+(row.Assigned?"逐集占用":"按用途占用"));
            detail.Bind(row?.Details??[]);
            DetailNote();
        }
        void DetailNote(){
            selected.Text=detail.Table.SelectedItem is StorageLine row&&row.Note!=""?row.Label+"  ·  "+row.Note:"";
            selected.Visibility=selected.Text.Length>0?Visibility.Visible:Visibility.Collapsed;
        }

        sealed class StorageTable:StackPanel {
            const int PageSize=20;
            internal readonly DataGrid Table=new(){AutoGenerateColumns=false,IsReadOnly=true,CanUserAddRows=false,
                CanUserDeleteRows=false,CanUserReorderColumns=false,CanUserResizeColumns=false,CanUserResizeRows=false,
                CanUserSortColumns=false,SelectionMode=DataGridSelectionMode.Single,SelectionUnit=DataGridSelectionUnit.FullRow,
                HeadersVisibility=DataGridHeadersVisibility.Column,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility=ScrollBarVisibility.Auto,EnableRowVirtualization=true,FontSize=13,RowHeight=33};
            readonly TextBlock count;
            readonly Button prev,next;
            StorageLine[] rows=[];
            int page;
            internal StorageTable(string name,string heading){
                Table.Name=name;
                AutomationProperties.SetName(Table,heading+"占用，按大小降序排列");
                void Column(string title,string property,int width=0){
                    var style=new Style(typeof(TextBlock));
                    style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis));
                    style.Setters.Add(new Setter(MarginProperty,new Thickness(5,0,3,0)));
                    style.Setters.Add(new Setter(VerticalAlignmentProperty,VerticalAlignment.Center));
                    style.Setters.Add(new Setter(ToolTipProperty,new Binding(nameof(StorageLine.Description))));
                    Table.Columns.Add(new DataGridTextColumn{Header=title,Binding=new Binding(property),ElementStyle=style,
                        Width=width>0?new DataGridLength(width):new DataGridLength(1,DataGridLengthUnitType.Star)});
                }
                Column(heading,nameof(StorageLine.Label));
                Column("文件",nameof(StorageLine.FileCount),54);
                Column("占用",nameof(StorageLine.Size),98);
                Table.SizeChanged+=(_,e)=>Table.Columns[1].Visibility=e.NewSize.Width<278?Visibility.Collapsed:Visibility.Visible;
                count=Label(name+"Count");
                AutomationProperties.SetLiveSetting(count,AutomationLiveSetting.Polite);
                prev=HoldAction(name+"Previous","上页");next=HoldAction(name+"Next","下页");
                foreach(var button in new[]{prev,next}){
                    button.Padding=new(7,3,7,3);button.Margin=new(0,1,4,1);button.MinWidth=0;
                    AutomationProperties.SetName(button,heading+"列表"+button.Content);
                }
                prev.Click+=(_,_)=>Show(page-1);next.Click+=(_,_)=>Show(page+1);
                Children.Add(Table);
                Children.Add(new WrapPanel{Margin=new(0,4,0,0),Children={prev,next,count}});
            }
            internal void Bind(StorageLine[] items){rows=items;Show(0);}
            void Show(int target){
                int pages=Math.Max(1,(rows.Length+PageSize-1)/PageSize);
                page=Math.Clamp(target,0,pages-1);
                prev.IsEnabled=page>0;next.IsEnabled=page+1<pages;
                prev.Visibility=next.Visibility=pages>1?Visibility.Visible:Visibility.Collapsed;
                count.Text=pages>1?$"{page+1} / {pages} 页 · {rows.Length:N0} 项":$"共 {rows.Length:N0} 项";
                var shown=rows.Skip(page*PageSize).Take(PageSize).ToArray();
                Table.ItemsSource=shown;
                if(shown.Length==0)return;
                Table.SelectedIndex=0;
                if(Table.IsVisible)Table.ScrollIntoView(shown[0]);
            }
        }
    }
}
