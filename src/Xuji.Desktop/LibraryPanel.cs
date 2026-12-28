using System.Windows;
using System.Windows.Controls;
using Xuji.Core;
namespace Xuji.Desktop;
public partial class MainWindow {
    void OpenMaterialAudit(object sender,RoutedEventArgs e){
        if(Shows.SelectedItems.Count!=1||Shows.SelectedItem is not ShowRow row){
            Status.Text="请单选一部番剧，再进行素材对账。";return;
        }
        var existing=OwnedWindows.OfType<MaterialAuditWindow>().FirstOrDefault(w=>w.ShowId==row.Id);
        if(existing!=null){
            if(existing.WindowState==WindowState.Minimized)existing.WindowState=WindowState.Normal;
            existing.Activate();return;
        }
        var audit=new MaterialAuditWindow(row.Id){Owner=this,Opacity=Opacity,ShowActivated=Opacity>0};
        audit.PermissionsChanged+=Refresh;
        audit.Show();
    }
    void ClearImportedHold(object sender,RoutedEventArgs e){
        if(Shows.SelectedItems.Count!=1||Shows.SelectedItem is not ShowRow row){Status.Text="请单选需核实的番剧。";return;}
        try{
            using var db=new Store(RuntimePaths.Database);
            if(!db.MigrationExcluded(row.Id)){Status.Text="此 ID 没有待复核的迁移排除；不代表已获上传许可。";return;}
            if(MessageBox.Show(this,$"原名单明确排除 {row.Site}（{row.Id}）的上传。已核实此条目，确认仅在本机解除迁移排除？上传开关仍保持关闭。","手动解除迁移排除",
                MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            db.ReviewMigrationExclusion(row);
            Refresh();Status.Text="已解除本机迁移排除，未开启上传。";
        }catch(InvalidOperationException ex){Status.Text=ex.Message;}
         catch(Exception){Status.Text="操作失败，请检查本机名单和数据库状态。";}
    }
    sealed class SubjectLookup(Dictionary<string,int> subjects):System.Windows.Data.IValueConverter{
        public object Convert(object value,Type targetType,object parameter,System.Globalization.CultureInfo culture)=>
            value is string key&&subjects.TryGetValue(key,out int number)?number.ToString(System.Globalization.CultureInfo.InvariantCulture):"待关联";
        public object ConvertBack(object value,Type targetType,object parameter,System.Globalization.CultureInfo culture)=>
            System.Windows.Data.Binding.DoNothing;
    }
    // Keep the grid's real ShowRow objects for edits. Search should never open
    // the database or decode the two JSON alias lists on every keystroke.
    readonly record struct LibraryEntry(ShowRow Row,bool Removed,string Subject,string Aliases,string Title){
        internal bool Matches(string query)=>query.Length==0||
            Row.Site.Contains(query,StringComparison.OrdinalIgnoreCase)||
            Row.Local.Contains(query,StringComparison.OrdinalIgnoreCase)||
            Row.Id.Contains(query,StringComparison.OrdinalIgnoreCase)||
            Row.Season.Contains(query,StringComparison.OrdinalIgnoreCase)||
            Subject.Contains(query,StringComparison.OrdinalIgnoreCase)||
            Aliases.Contains(query,StringComparison.OrdinalIgnoreCase)||
            (Title!=Row.Site&&Title.Contains(query,StringComparison.OrdinalIgnoreCase));
    }
    LibraryEntry[] libraryIndex=[];
    Dictionary<string,int> librarySubjects=[];
    Dictionary<string,string> libraryFallbacks=[];
    internal void RefreshLibrary(Store store){
        if(LibrarySubject.Binding==null){
            Shows.RowHeight=double.NaN;
            Shows.MinRowHeight=36;
            Shows.Columns[1].Width=new DataGridLength(1.04,DataGridLengthUnitType.Star);
            foreach(var i in new[]{1,2,5}){
                var column=(DataGridTextColumn)Shows.Columns[i];
                var readable=new Style(typeof(TextBlock),column.ElementStyle);
                readable.Setters.Add(new Setter(TextBlock.TextWrappingProperty,TextWrapping.Wrap));
                readable.Setters.Add(new Setter(MaxHeightProperty,42d));
                column.ElementStyle=readable;
            }
        }
        var flags=store.LibraryFlags();
        var subjects=store.BangumiOwners().ToDictionary(x=>x.Value,x=>x.Key);
        var fallbacks=new Dictionary<string,string>();
        Dictionary<int,BangumiEntry>? calendar=null;
        var shows=store.Shows();
        var index=new List<LibraryEntry>(shows.Count);
        foreach(var item in shows){
            if(Store.IsOfflineSample(item))continue;
            var (removed,full)=flags.GetValueOrDefault(item.Id);
            var row=full?item with{Full=true}:item;
            if(index.Count<libraryIndex.Length&&libraryIndex[index.Count].Row==row)
                row=libraryIndex[index.Count].Row;
            var subject=subjects.GetValueOrDefault(row.Id);
            var title=row.Site;
            if(!WorkNames.IsName(title,row.Id,subject,row.Season)){
                calendar??=store.BangumiEntries().ToDictionary(x=>x.Id);
                title=WorkNames.WorkTitle(row,calendar.GetValueOrDefault(subject));
                if(title.Length==0)title="未匹配番名";
                fallbacks[row.Id]=title;
            }
            // Ordinary refreshes keep the same ordering. An insertion or
            // reordering can only miss this shortcut, never reuse stale text.
            var aliases=index.Count<libraryIndex.Length&&libraryIndex[index.Count].Row.Aliases==row.Aliases?
                libraryIndex[index.Count].Aliases:row.DisplayAliases;
            index.Add(new(row,removed,subject>0?subject.ToString(System.Globalization.CultureInfo.InvariantCulture):"待关联",
                aliases,title));
        }
        if(LibrarySubject.Binding==null||fallbacks.Count!=libraryFallbacks.Count||
            fallbacks.Any(x=>libraryFallbacks.GetValueOrDefault(x.Key)!=x.Value)){
            libraryFallbacks=fallbacks;
            ((DataGridTextColumn)Shows.Columns[1]).Binding=new System.Windows.Data.Binding{
                Converter=new SourceUi.Display<ShowRow>(row=>fallbacks.GetValueOrDefault(row.Id,row.Site)),
                Mode=System.Windows.Data.BindingMode.OneWay};
        }
        bool changed=LibrarySubject.Binding==null||subjects.Count!=librarySubjects.Count||
            subjects.Any(x=>librarySubjects.GetValueOrDefault(x.Key)!=x.Value);
        if(changed){
            librarySubjects=subjects;
            LibrarySubject.Binding=new System.Windows.Data.Binding("Id"){
                Converter=new SubjectLookup(subjects),Mode=System.Windows.Data.BindingMode.OneWay};
        }
        libraryIndex=index.ToArray();
        ApplyLibraryFilter();
    }
    void ApplyLibraryFilter(){
        if(LibrarySubject?.Binding==null)return;
        var query=Search.Text.Trim();
        bool archived=Archived.IsChecked==true;
        var matches=new List<ShowRow>();
        int mapped=0;
        bool local=false,season=false,aliases=false;
        foreach(var entry in libraryIndex){
            if(entry.Removed!=archived||!entry.Matches(query))continue;
            var row=entry.Row;
            matches.Add(row);
            if(librarySubjects.ContainsKey(row.Id))mapped++;
            if(!local&&row.Local!=entry.Title)local=WorkNames.HasText(row.Local);
            if(!season)season=WorkNames.HasText(row.Season);
            if(!aliases)aliases=WorkNames.HasText(entry.Aliases);
        }
        LibrarySummary.Text=matches.Count==0&&query.Length>0?
            (archived?"已移出名单":"追番库")+"没有匹配项，清空关键词可查看全部。":
            $"当前显示 {matches.Count} 部   ·   已关联 Bangumi {mapped} 部   ·   待关联 {matches.Count-mapped} 部";
        // Do not lose an actual name override, an alias or a collection ID
        // when a filter changes. Identical names need only one visible column.
        void Show(int i,bool yes)=>Shows.Columns[i].Visibility=yes||matches.Count==0?Visibility.Visible:Visibility.Collapsed;
        Show(2,local);Show(3,season);Show(5,aliases);
        if(Shows.ItemsSource is ShowRow[] old&&old.SequenceEqual(matches))return;
        var rows=matches.ToArray();
        var ids=Shows.SelectedItems.Cast<ShowRow>().Select(x=>x.Id).ToHashSet();
        Shows.ItemsSource=rows;
        foreach(var row in rows.Where(x=>ids.Contains(x.Id)))Shows.SelectedItems.Add(row);
    }
    void LibraryFilter(object sender,RoutedEventArgs e)=>ApplyLibraryFilter();
    void AddShow(object sender,RoutedEventArgs e)=>ShowBangumi();
    void EditShow(object sender,RoutedEventArgs e){
        if(Shows.SelectedItems.Count==1)EditLibrary((ShowRow)Shows.SelectedItem);
        else Status.Text="请选择一部番剧";
    }
    void EditLibrary(ShowRow row){
        if(Archived.IsChecked==true){Status.Text="请先切回活动名单或恢复条目";return;}
        var dialog=LibraryEditor(row,librarySubjects.GetValueOrDefault(row.Id));dialog.Owner=this;
        if(dialog.ShowDialog()==true){Status.Text="已保存本地名单";Refresh();}
    }
    internal static Window LibraryEditor(ShowRow row,int subject){
        var root=new DockPanel{Margin=new Thickness(20)};
        var panel=new StackPanel();
        var dialog=new Window{Title="编辑名称与合集绑定",Width=480,Height=435,MinWidth=350,MinHeight=310,
            Content=root,WindowStartupLocation=WindowStartupLocation.CenterOwner};
        SourceUi.Dialog(dialog);
        TextBox Field(string caption,string value){
            panel.Children.Add(new TextBlock{Text=caption,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,3)});
            var box=new TextBox{Text=value,Padding=new Thickness(6)};
            box.SetBinding(ToolTipProperty,new System.Windows.Data.Binding(nameof(TextBox.Text)){Source=box});
            panel.Children.Add(box);return box;
        }
        var heading=new TextBlock{Text=subject>0?$"Bangumi 条目  {subject}":"待关联 Bangumi 条目",FontSize=17,FontWeight=FontWeights.SemiBold};
        heading.ToolTip="本机编号 "+row.Id+" · 仅用于兼容原有文件及历史记录";
        panel.Children.Add(heading);
        var site=Field("番剧名称",row.Site);var local=Field("本地名（留空使用番剧名称）",row.Local);
        var aliases=Field("追加别名（用分号分隔；旧名称自动保留）","");
        var season=Field("B 站合集 ID（可选）",row.Season);
        var save=new Button{Content="保存",IsDefault=true,Padding=new Thickness(8),Margin=new Thickness(0,16,0,0)};
        DockPanel.SetDock(save,Dock.Bottom);root.Children.Add(save);
        root.Children.Add(new ScrollViewer{Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        SourceUi.Primary(save);
        save.Click+=(_,_)=>{
            try{
                using var db=new Store(RuntimePaths.Database);
                var current=db.Shows().SingleOrDefault(x=>x.Id==row.Id);
                if(current==null||current.Site!=row.Site||current.Local!=row.Local||current.Season!=row.Season||
                    (db.BangumiFor(row.Id)??0)!=subject)throw new InvalidOperationException("绑定或名称已改变，请重新打开该条目。");
                if(season.Text.Trim()!=row.Season&&db.Control().Intent!="stopped")
                    throw new InvalidOperationException("请先停止队列再修改合集绑定。");
                db.UpsertLibraryShow(row.Id,site.Text,local.Text,aliases.Text.Split(new[]{';','；'},StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries),season.Text.Trim());
                dialog.DialogResult=true;
            }catch(Exception ex){MessageBox.Show(dialog,ex.Message,"未保存");}
        };
        return dialog;
    }
    void ArchiveShow(object sender,RoutedEventArgs e){
        if(Shows.SelectedItems.Count!=1){Status.Text="请选择一部番剧";return;}
        var row=(ShowRow)Shows.SelectedItem;
        var restore=Archived.IsChecked==true;
        if(MessageBox.Show(this,$"{(restore?"恢复":"移出")} {row.Site}（{row.Id}）？三开和整部补全均关闭，不删除媒体。","确认名单变更",MessageBoxButton.YesNo)!=MessageBoxResult.Yes)return;
        try{using var db=new Store(RuntimePaths.Database);if(restore)db.RestoreLibraryShow(row.Id);else db.RemoveLibraryShow(row.Id);Refresh();}catch(Exception ex){Status.Text=ex.Message;}
    }
    void FullShow(object sender,RoutedEventArgs e){
        if(Shows.SelectedItems.Count!=1){Status.Text="请选择一部番剧";return;}
        var row=(ShowRow)Shows.SelectedItem;
        try{using var db=new Store(RuntimePaths.Database);db.SetFullCompletion(row.Id,!row.Full);Status.Text=row.Full?"已移除补全，取消尚未交接的整部收件单。已交接任务、普通单和文件保留。":"已加入补全。请在「快照分集明细」核对后点“整部缺集去收件”。";Refresh();}catch(Exception ex){Status.Text=ex.Message;}
    }
}
