using System.Windows;
using System.Windows.Controls;
using Xuji.Core;
using Xuji.Desktop;

partial class Program {
    static void LibraryFilteringCheck(MainWindow window,Store store){
        var search=(TextBox)window.FindName("Search");
        var grid=(DataGrid)window.FindName("Shows");
        var archived=(CheckBox)window.FindName("Archived");
        var summary=(TextBlock)window.FindName("LibrarySummary");
        // A second database makes it observable if a keypress reopens the
        // current profile instead of filtering the snapshot already on screen.
        var sandbox=RuntimePaths.TestDirectory??throw new InvalidOperationException("需要隔离的测试资料夹");
        using var db=new Store(Path.Combine(sandbox,"library-filter-"+Guid.NewGuid().ToString("N")+".db"));
        db.UpsertLibraryShow("MoonA","流星甲","本地标题",["旧译名"],"456783");
        db.UpsertLibraryShow("MoonB","流星乙","",[],"");
        db.UpsertLibraryShow("MoonC","月色","",[],"");
        db.RemoveLibraryShow("MoonC");
        db.UpsertLibraryShow("MoonD","MoonD","",[],"");
        db.SaveBangumiCalendar([new(380017,"Comet","日历标题",2,2026)]);
        db.BindBangumi("MoonD",380017);
        db.EnsureMediaFixture();
        bool Only(string id)=>grid.Items.Count==1&&((ShowRow)grid.Items[0]).Id==id;
        void Archive(bool value){
            archived.IsChecked=value;
            archived.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
        }
        try{
            search.Clear();
            archived.IsChecked=false;
            window.RefreshLibrary(db);
            Check(grid.Items.Count==3&&summary.Text.Contains("已关联 Bangumi 1 部"),"追番库忽略样片和移出项，按绑定统计");
            foreach(var row in grid.Items.Cast<ShowRow>().Where(x=>x.Id is "MoonA" or "MoonB"))
                grid.SelectedItems.Add(row);
            search.Text="流";
            var previous=grid.ItemsSource;
            search.Text="流星";
            Check(grid.SelectedItems.Count==2&&ReferenceEquals(previous,grid.ItemsSource),"连续输入保持多选且相同结果不重绑");
            foreach(var query in new[]{"mOoNa","旧译名","本地标题"," 456783 "}){
                search.Text=query;
                Check(Only("MoonA")&&grid.SelectedItem is ShowRow {Id:"MoonA"},"搜索保留目标 · "+query);
            }
            db.UpsertLibraryShow("MoonA","流星甲","本地标题",["新译名"],"456783");
            window.RefreshLibrary(db);
            search.Text="新译名";
            Check(Only("MoonA")&&grid.SelectedItem is ShowRow {Id:"MoonA"},"外部改名后更新别名索引并保留选中项");
            search.Text="日历标题";
            Check(Only("MoonD")&&grid.Items[0] is ShowRow {Site:"MoonD"},"按显示的回退标题搜索，保留原条目");
            search.Text="380017";
            Check(Only("MoonD"),"按 Bangumi 编号筛选");
            search.Text="月色";
            Check(grid.Items.Count==0&&summary.Text.Contains("清空关键词"),"无匹配项提示清空关键词");
            Archive(true);
            Check(Only("MoonC"),"切换已移出名单复用快照及关键词");
            db.RestoreLibraryShow("MoonC");
            window.RefreshLibrary(db);
            Check(grid.Items.Count==0,"外部恢复后刷新已移出名单");
            Archive(false);
            Check(Only("MoonC"),"外部恢复后重新进入活动名单");
            search.Clear();
            Check(grid.Items.Count==4,"清空搜索恢复所有活动番剧");
        }finally{
            archived.IsChecked=false;
            search.Clear();
            window.RefreshLibrary(store);
        }
    }
}
