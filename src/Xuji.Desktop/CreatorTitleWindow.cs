using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed class CreatorTitleWindow : Window
{
    internal bool ReturnToDraft { get; init; }
    public string? ChosenTitle { get; private set; }
    public string ChosenCollection { get; private set; } = "";
    public int ChosenEpisode { get; private set; }
    public string ChosenShow { get; private set; } = "";

    sealed record Choice(string Id, string Show, int Latest)
    {
        public string Label => $"{Show}    ·    合集 {Id}    ·    " +
            (Latest > 0 ? $"本地记录至第 {Latest} 集" : "仅有计划");
    }

    public CreatorTitleWindow(string initialCollection = "", string initialShow = "", int initialEpisode = 0)
    {
        Title = "序集 · 投稿标题";
        MediaSurface.Setup(this);
        Width = 750; Height = Math.Min(708,SystemParameters.WorkArea.Height-32); MinWidth = 500; MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Build(initialCollection, initialShow, initialEpisode);
    }

    void Build(string initialCollection, string initialShow, int initialEpisode)
    {
        var page = new StackPanel();
        var card=MediaSurface.Card(new ScrollViewer { Content = page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled });
        card.Margin=new Thickness(14);card.MaxWidth=920;card.VerticalAlignment=VerticalAlignment.Center;Content=card;
        TextBlock Note(string value, double size = 14)
        {
            var label = new TextBlock { Text = value, FontSize = size, TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 5, 0, 5) };
            page.Children.Add(label);
            return label;
        }
        TextBox Field(string caption, string id, string value = "")
        {
            var row = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
            var box = new TextBox { Name = "Title" + id, Text = value, FontSize = 14, Padding = new Thickness(6, 4, 6, 4) };
            row.Children.Add(new Label { Content = caption, Target = box, Width = 99 });
            row.Children.Add(box);
            page.Children.Add(row);
            return box;
        }
        var top=new DockPanel();
        var import = new Button { Name="TitleImport", Content="更新本地标题资料…", HorizontalAlignment=HorizontalAlignment.Right, Padding=new Thickness(10,4,10,4) };
        DockPanel.SetDock(import,Dock.Right);top.Children.Add(import);
        top.Children.Add(MediaSurface.Heading("按合集生成投稿标题","\uE8D2"));
        page.Children.Add(top);
        Note("选择本地记录，或填写新合集 ID 和番名。全流程会另行核对当前账号目录。",13).Foreground=MediaSurface.Muted;
        import.Click += async (_,_) => {
            var folder = new Microsoft.Win32.OpenFolderDialog { Title="选择同时含 plan.json 和 pipeline_state.json 的本地文件夹", AddToRecent=false };
            if(folder.ShowDialog(this)!=true)return;
            var path=folder.FolderName;
            page.IsEnabled=false;
            try {
                var incoming=await Task.Run(()=>CreatorTitleCatalog.FromSnapshots(path));
                if(!IsVisible)return;
                if(MessageBox.Show(this,$"将使用 {incoming.Plans.Length} 条计划和 {incoming.History.Length} 条集号记录替换本机标题目录。仅保留合集、番名、模板、集号和标题，原资料不变。继续？",
                    "更新标题目录",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
                incoming.Save();
                Build(initialCollection, initialShow, initialEpisode);
            } catch(Exception) {
                if(IsVisible)MessageBox.Show(this,"未能更新。请核对两个文件是否完整、集号是否有效、软件目录是否可写。","标题资料");
            } finally { page.IsEnabled=true; }
        };
        CreatorTitleCatalog catalog;
        try { catalog = CreatorTitleCatalog.Load(); }
        catch (Exception)
        {
            Note("读取本地标题目录失败。请核对文件或更新本地资料。").Foreground = MediaSurface.Danger;
            return;
        }
        var choices = catalog.Plans.Select(p => new Choice(p.Collection, p.Show, 0))
            .Concat(catalog.History.Select(h => new Choice(h.Collection, h.Show, h.Episode)))
            .Where(c => !string.IsNullOrWhiteSpace(c.Id) && !string.IsNullOrWhiteSpace(c.Show))
            .GroupBy(c => (c.Id, c.Show)).Select(g => g.MaxBy(c => c.Latest)!)
            .OrderBy(c => c.Show).ThenBy(c => c.Id).ToArray();
        var search = Field("搜索番名 / ID", "Search");
        var list = new ListBox { Name = "TitleMatches", Height = choices.Length==0?0:124, DisplayMemberPath = nameof(Choice.Label),
            FontSize = 14, ItemsSource = choices };
        VirtualizingPanel.SetVirtualizationMode(list,VirtualizationMode.Recycling);
        System.Windows.Automation.AutomationProperties.SetName(list,"本地合集记录");
        page.Children.Add(list);
        var count = Note(choices.Length == 0 ? "暂无本地记录，无法比对历史，请手动填写并核对线上稿件。" : $"共 {choices.Length} 组本地记录");
        count.FontSize=13;count.Foreground=MediaSurface.Muted;
        if(choices.Length==0){
            list.Visibility=Visibility.Collapsed;search.IsEnabled=false;
            ((FrameworkElement)search.Parent).Visibility=Visibility.Collapsed;
        }
        Height=Math.Min(choices.Length==0?472:651,SystemParameters.WorkArea.Height-32);
        var collection = Field("合集 ID", "Collection", initialCollection.Trim());
        var show = Field("番名", "Show", initialShow.Trim());
        var episode = Field("集号", "Episode", initialEpisode > 0 ? initialEpisode.ToString(CultureInfo.InvariantCulture) : "");
        var preview = Note("", 17);
        preview.FontWeight = FontWeights.SemiBold;preview.Foreground=MediaSurface.Primary;
        var status = Note("");
        var copy = new Button { Name = "TitleCopy", Content = "复制标题", Padding = new Thickness(16, 6, 16, 6) };
        var use = new Button { Name = "TitleUse", Content = "回填标题", Padding = copy.Padding,
            Margin = new Thickness(10, 0, 0, 0), Visibility = Visibility.Collapsed };
        MediaSurface.Highlight(copy);
        page.Children.Add(new WrapPanel { Children = { copy, use } });
        Note("这里只生成标题。发布前请到「B 站投稿与回查」核对是否已投稿。",13).Foreground=MediaSurface.Muted;
        page.Loaded += (_, _) => {
            if (ReturnToDraft && Owner != null) use.Visibility = Visibility.Visible;
            if (show.Text.Length > 0 && collection.Text.Length > 0) episode.Focus();
            else search.Focus();
        };
        void Refresh()
        {
            preview.Text = "";
            copy.IsEnabled = use.IsEnabled = false;
            status.Foreground = MediaSurface.Muted;
            var id = collection.Text.Trim();
            var name = show.Text.Trim();
            if (id.Length == 0 || name.Length == 0) { status.Text = "请选择记录或填写完整合集信息。"; return; }
            if (choices.Any(c => c.Id == id) && !choices.Any(c => c.Id == id && c.Show == name))
            {
                status.Text = "番名与本地合集记录不符，请按合集 ID 搜索并重新选择。";
                status.Foreground = MediaSurface.Danger;
                return;
            }
            if (!int.TryParse(episode.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var ep) || ep is < 1 or > 99999)
            { status.Text = "请输入 1 到 99999 的集号。"; return; }
            try
            {
                var result = CreatorTitles.Suggest(id, name, ep, catalog.Plans, catalog.History);
                preview.Text = result.Title;
                status.Text = $"{result.Basis}  ·  {result.Title.Length}/80";
                if (result.Duplicate)
                {
                    status.Text += "  ·  重复，已禁止复制和回填。";
                    status.Foreground = MediaSurface.Danger;
                    return;
                }
                copy.IsEnabled = use.IsEnabled = true;
            }
            catch (InvalidDataException ex) { status.Text = ex.Message; status.Foreground = MediaSurface.Danger; }
        }
        search.TextChanged += (_, _) => {
            var query = search.Text.Trim();
            var matches = choices.Where(c => c.Id.Contains(query) ||
                c.Show.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
            list.ItemsSource = matches;
            count.Text = matches.Length == 0 ? "无匹配，请换个关键词或手动填写。" : $"找到 {matches.Length} 组记录，选择后填入下方。";
        };
        list.SelectionChanged += (_, _) => {
            if (list.SelectedItem is not Choice item) return;
            if (collection.Text.Trim() != item.Id) episode.Clear();
            collection.Text = item.Id;
            show.Text = item.Show;
        };
        foreach (var box in new[] { collection, show, episode }) box.TextChanged += (_, _) => Refresh();
        copy.Click += (_, _) => {
            Refresh();
            if (!copy.IsEnabled) return;
            try { Clipboard.SetText(preview.Text); status.Text = "已复制标题。  " + status.Text; }
            catch (System.Runtime.InteropServices.ExternalException) { status.Text = "剪贴板正忙，请重试。"; }
        };
        use.Click += (_, _) => {
            Refresh();
            if (!ReturnToDraft || Owner == null || !use.IsEnabled) return;
            ChosenTitle = preview.Text;
            ChosenCollection = collection.Text.Trim();
            ChosenShow = show.Text.Trim();
            ChosenEpisode = int.Parse(episode.Text.Trim(), CultureInfo.InvariantCulture);
            Close();
        };
        var bound = choices.Where(c => c.Id == collection.Text &&
            (show.Text.Length == 0 || c.Show == show.Text)).ToArray();
        if (bound.Length == 1) { list.SelectedItem = bound[0]; list.ScrollIntoView(bound[0]); }
        Refresh();
    }
}
