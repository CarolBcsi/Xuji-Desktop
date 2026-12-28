using System.IO;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Microsoft.Win32;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed class CreatorInventoryWindow : Window
{
    internal bool ReturnToPicker { get; init; }
    public string? ChosenFile { get; private set; }
    public CreatorCandidate? ChosenItem { get; private set; }
    sealed record Entry(CreatorCandidate Item)
    {
        public string FileName => Path.GetFileName(Item.Path);
        public string Episode => Item.Episode > 0 ? Item.Episode.ToString() : "—";
        public string Work { get; init; } = Item.Show;
    }

    readonly Button browse = Action("Browse", "选择目录…"), refresh = Action("Refresh", "刷新"),
        copy = Action("Copy", "复制文件名"), choose = Action("Choose", "回到选片"),
        open = Action("OpenFolder", "打开所在文件夹"), path = Action("CopyPath", "复制完整路径");
    readonly TextBlock directory = Note(), summary = Note(), details = Note(), feedback = Note(), empty = Note();
    readonly CheckBox rights = new() { Name = "InventoryRights", Margin = new Thickness(0, 6, 0, 6),
        Content = new TextBlock { Text = "我确认有权向选定的账号投稿这份成片。仅本人原创可声明自制。",TextWrapping=TextWrapping.Wrap } };
    readonly TextBox query = new() { Name = "InventoryQuery", Padding = new Thickness(6, 4, 6, 4) };
    readonly ComboBox filter = new() { Name = "InventoryFilter", MinWidth = 145, MaxWidth = 240,
        Margin = new Thickness(12, 0, 0, 0), Padding = new Thickness(6, 4, 6, 4) };
    readonly DataGrid grid = new() { Name = "InventoryResults", AutoGenerateColumns = false,
        IsReadOnly = true, SelectionMode = DataGridSelectionMode.Single, HeadersVisibility = DataGridHeadersVisibility.Column,
        CanUserAddRows=false,CanUserDeleteRows=false,MinRowHeight=35 };
    string folder;
    Entry[] rows = [];
    CancellationTokenSource? active;
    static TextBlock Note() => new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 4) };
    static Button Action(string id, string label) => new() { Name = "Inventory" + id, Content = label,
        Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(0, 2, 8, 2) };

    public CreatorInventoryWindow(string folder = "")
    {
        this.folder = string.IsNullOrWhiteSpace(folder) ? MediaToolDefaults.Folder(true) : folder;
        Title = "序集 · 成片检索";
        Width = 920; Height = 710; MinWidth = 650; MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        MediaSurface.Setup(this);
        var page = new DockPanel();
        var card=MediaSurface.Card(page);
        card.Margin=new Thickness(14);
        Content=card;
        MediaSurface.Highlight(browse);MediaSurface.Highlight(choose);
        directory.TextWrapping=TextWrapping.NoWrap;directory.TextTrimming=TextTrimming.CharacterEllipsis;
        directory.Foreground=feedback.Foreground=MediaSurface.Muted;
        directory.FontSize=feedback.FontSize=13;
        summary.FontWeight=FontWeights.SemiBold;
        System.Windows.Automation.AutomationProperties.SetName(filter,"按本地状态筛选");
        var search = new DockPanel { Margin = new Thickness(0, 6, 0, 4) };
        DockPanel.SetDock(filter, Dock.Right);
        search.Children.Add(filter);
        search.Children.Add(new Label { Content = "文件名 / 番名", Target = query });
        query.ToolTip="按文件名、作品名、旧番名或合集编号查找";
        search.Children.Add(query);
        var title=new DockPanel();
        var tools=new WrapPanel { Children = { browse, refresh } };
        DockPanel.SetDock(tools,Dock.Right);title.Children.Add(tools);
        title.Children.Add(MediaSurface.Heading("本机 MP4 成片","\uE8E5"));
        var top = new StackPanel { Children = {title, directory, search, summary } };
        var bottom = new StackPanel { Children = {
            new ScrollViewer { Content = details, MaxHeight = 108, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
            rights, new WrapPanel { Children = { open, path, copy, choose } }, feedback } };
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(bottom, Dock.Bottom);
        page.Children.Add(top);
        page.Children.Add(bottom);
        page.Children.Add(MediaSurface.DataView(grid,empty));
        void Column(string label, string property, double width) => grid.Columns.Add(new DataGridTextColumn {
            Header = label, Binding = new Binding(property) { Mode = BindingMode.OneWay },
            ElementStyle=MediaSurface.Cell(property),Width = new DataGridLength(width, DataGridLengthUnitType.Star), MinWidth = 62 });
        Column("文件名", "FileName", 4);
        Column("番名", "Work", 2);
        Column("集号", "Episode", 0.7);
        Column("本地状态", "Item.Status", 2);
        browse.Click += async (_, _) => {
            var picker = new OpenFolderDialog { Title = "选择本机 MP4 成片目录", AddToRecent = false, DereferenceLinks=false,
                InitialDirectory=MediaToolDefaults.Folder(true) };
            if (picker.ShowDialog(this) != true) return;
            this.folder = picker.FolderName;
            query.Clear();
            await Reload();
        };
        refresh.Click += async (_, _) => await Reload();
        query.TextChanged += (_, _) => ApplyFilter();
        filter.SelectionChanged += (_, _) => ApplyFilter();
        grid.SelectionChanged += (_, _) => Inspect();
        rights.Checked += (_, _) => UpdateActions();
        rights.Unchecked += (_, _) => UpdateActions();
        copy.Click += (_, _) => {
            if (grid.SelectedItem is not Entry row) return;
            try { Clipboard.SetText(row.FileName); feedback.Text = "已复制文件名，不含目录路径。"; }
            catch (System.Runtime.InteropServices.ExternalException) { feedback.Text = "剪贴板正忙，请重试。"; }
        };
        open.Click += (_,_)=>UseFile(true);
        path.Click += (_,_)=>UseFile(false);
        choose.Click += (_, _) => {
            if (!ReturnToPicker || Owner == null || active != null || rights.IsChecked != true ||
                grid.SelectedItem is not Entry row || !row.Item.CanChoose) return;
            ChosenFile = row.Item.Path;
            ChosenItem = row.Item;
            Close();
        };
        Closed += (_, _) => active?.Cancel();
        Loaded += async (_, _) => {
            rights.Visibility = choose.Visibility = ReturnToPicker && Owner != null ? Visibility.Visible : Visibility.Collapsed;
            await Reload();
        };
    }

    async Task Reload()
    {
        if (active != null) return;
        using var work = new CancellationTokenSource();
        active = work;
        browse.IsEnabled = refresh.IsEnabled = query.IsEnabled = filter.IsEnabled = false;
        rows = [];
        var old = filter.SelectedItem as string;
        filter.ItemsSource = null;
        ApplyFilter();
        directory.Text = folder.Length == 0 ? "请选择成片目录，仅在本机检索。" : folder;
        directory.ToolTip=directory.Text;
        empty.Text=folder.Length==0?"请选择出片目录查看成片。":"正在读取成片目录…";
        summary.Text = "";
        try
        {
            if (folder.Length == 0) return;
            summary.Text = "正在读取本地文件名并匹配标题记录…";
            var files = await Task.Run(() => {
                var candidates=CreatorInventory.ScanMedia(folder,work.Token);
                var names=candidates.Length==0?WorkNames.Empty:CreatorLabels.OfflineNames();
                return candidates.Select(f=>new Entry(f){Work=names.Resolve(f.Collection,f.Show,f.Title)})
                    .OrderBy(r=>r.FileName,StringComparer.CurrentCultureIgnoreCase).ToArray();
            },work.Token);
            work.Token.ThrowIfCancellationRequested();
            rows = files;
            var statuses = rows.Select(r => r.Item.Status).Distinct().Order().Prepend("全部状态").ToArray();
            filter.ItemsSource = statuses;
            filter.SelectedIndex = Math.Max(0, Array.IndexOf(statuses, old ?? ""));
        }
        catch (OperationCanceledException) { }
        catch (InvalidDataException ex) { empty.Text = ex.Message; }
        catch (Exception) { empty.Text = "读取失败，请核对本机目录权限和标题资料后刷新。"; }
        finally
        {
            active = null;
            browse.IsEnabled = true;
            refresh.IsEnabled = folder.Length > 0;
            query.IsEnabled = filter.IsEnabled = rows.Length > 0;
            UpdateActions();
        }
    }

    void ApplyFilter()
    {
        var value = query.Text.Trim();
        var matches = rows.Where(row => (filter.SelectedIndex <= 0 || row.Item.Status == filter.SelectedItem as string) &&
            (row.FileName.Contains(value, StringComparison.OrdinalIgnoreCase) ||
             row.Work.Contains(value,StringComparison.OrdinalIgnoreCase)||row.Item.Collection.Contains(value)||
             row.Item.Show.Contains(value, StringComparison.OrdinalIgnoreCase))).ToArray();
        grid.SelectedItem = null;
        grid.ItemsSource = matches;
        empty.Text=matches.Length>0?"":rows.Length>0?"没有符合条件的成片，请调整关键词或本地状态。":"此目录还没有可识别的 MP4 成片。";
        summary.Text = $"共 {rows.Length} 条  ·  显示 {matches.Length} 条" +
            (ReturnToPicker ? $"  ·  其中本地可选 {matches.Count(r => r.Item.CanChoose)} 条" : "");
        Inspect();
    }

    void Inspect()
    {
        rights.IsChecked = false;
        feedback.Text = grid.SelectedItem==null?"":"线上投稿结果请到「B 站投稿与回查」核对。";
        details.Text = grid.SelectedItem is Entry row
            ? $"{row.Work}  ·  集号 {row.Episode}  ·  {row.Item.Status}  ·  合集 {(row.Item.Collection==""?"未绑定":row.Item.Collection)}\n" +
              (row.Item.CanChoose ? $"本地名称：{row.Item.Title}" : "匹配或回执待核，仅供本机查看。")+$"\n{row.Item.Path}"
            : "选择一行可查看匹配明细并复制文件名。";
        UpdateActions();
    }

    void UpdateActions()
    {
        open.IsEnabled = path.IsEnabled = copy.IsEnabled = active == null && grid.SelectedItem is Entry;
        rights.IsEnabled = ReturnToPicker && Owner != null && copy.IsEnabled && grid.SelectedItem is Entry row && row.Item.CanChoose;
        choose.IsEnabled = rights.IsEnabled && rights.IsChecked == true;
    }

    void UseFile(bool openFolder)
    {
        if (active != null || grid.SelectedItem is not Entry row) return;
        try {
            string dir = Path.GetDirectoryName(row.Item.Path)!;
            var file = ShelfFiles.Sample(dir,row.FileName);
            if (!string.Equals(file,row.Item.Path,StringComparison.OrdinalIgnoreCase) || !File.Exists(file))
                throw new IOException();
            if (openFolder) Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true });
            else Clipboard.SetText(file);
            feedback.Text = openFolder ? "已打开所在文件夹。" : "已复制本机完整路径。";
        } catch (Exception) { feedback.Text="无法访问文件或剪贴板，请刷新后重试。"; }
    }
}
