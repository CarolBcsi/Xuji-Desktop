using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Xuji.Core;
using Xuji.Desktop;

partial class Program {
    static void AnimeFlowDirectoryUi(string cachedRoot){
        var home=Directory.CreateTempSubdirectory("xuji-animeflow-directory-ui-").FullName;
        RuntimePaths.TestDirectory=home;
        var cache=Path.Combine(home,"AnimeFlowUpstream");
        foreach(var directory in Directory.GetDirectories(cachedRoot,"*",SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(cache,Path.GetRelativePath(cachedRoot,directory)));
        foreach(var file in Directory.GetFiles(cachedRoot,"*",SearchOption.AllDirectories)){
            var copy=Path.Combine(cache,Path.GetRelativePath(cachedRoot,file));
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            File.Copy(file,copy);
        }

        var latest=Path.Combine(cache,"latest.json");
        using(var doc=JsonDocument.Parse(File.ReadAllBytes(latest))){
            var root=doc.RootElement;
            string snapshot=root.EnumerateObject().Single(x=>x.Name.Equals("SnapshotId",StringComparison.OrdinalIgnoreCase)).Value.GetString()!;
            File.WriteAllText(latest,JsonSerializer.Serialize(new{SnapshotId=snapshot,CheckedAt=DateTimeOffset.UtcNow}));
        }
        var cached=AnimeFlowUpstreamTracker.ReadLatestSources(cache);
        Check(cached.Length==20,"AnimeFlow 目录 WPF · 使用完整 20 项上游缓存");
        Check(!AnimeFlowUpstreamTracker.NeedsCheck(cache,DateTimeOffset.UtcNow),"AnimeFlow 目录 WPF · 调整隔离缓存时间以跳过网络检查");

        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
        using var db=new Store(RuntimePaths.Database);
        Check(RuntimePaths.Database.StartsWith(home,StringComparison.OrdinalIgnoreCase),"AnimeFlow 目录 WPF · 数据库位于独立测试目录");
        db.MoveSource("AniCh",-1); // Record a manual order before the directory refresh.
        var before=db.SourceProviders().Select(x=>x.Id).ToArray();

        var workspace=new SourceWorkspace();
        var window=new Window{Content=workspace,Opacity=0,ShowActivated=false,ShowInTaskbar=false,Width=1050,Height=700};
        void Settle(){
            window.UpdateLayout();
            window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(()=>{}));
            window.UpdateLayout();
        }
        try{
            window.Show();Settle();
            var tabs=Find<TabControl>(window).Single();
            tabs.SelectedItem=tabs.Items.OfType<TabItem>().Single(x=>x.Header?.ToString()=="来源顺序");
            Settle();
            var settings=Find<Expander>(window).Single(x=>x.Header?.ToString()=="网络和规则设置");
            settings.IsExpanded=true;Settle();
            Check(Find<Button>(window).Any(x=>x.Name=="VerifyBeforeSearch"&&x.IsVisible),"来源顺序页可在取得分集前打开验证");
            var order=Find<DataGrid>(window).Single(x=>x.Name=="SourceOrder");
            var selectors=Find<ComboBox>(window).Where(x=>x.ItemsSource is IEnumerable<SourceProvider>).ToArray();
            var selector=selectors.Single();
            SourceProvider[] GridRows()=>order.Items.Cast<SourceProvider>().ToArray();
            SourceProvider[] SelectRows()=>selector.Items.Cast<SourceProvider>().ToArray();
            var rows=GridRows();
            var expected=cached.Select(x=>x.Name).Append("xfdmnext").ToHashSet(StringComparer.OrdinalIgnoreCase);
            var animeFlow=rows.Where(x=>x.Family=="AnimeFlow").ToArray();
            Check(animeFlow.Length==21&&animeFlow.Select(x=>x.Name).ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(expected),
                "AnimeFlow 目录 WPF · 来源顺序表显示 20 项缓存与内置 xfdmnext，共 21 个来源");
            Check(SelectRows().Where(x=>x.Family=="AnimeFlow").Select(x=>x.Name).ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(expected),
                "AnimeFlow 目录 WPF · 操作来源下拉显示同一组 21 个 AnimeFlow 来源");
            var pending=rows.Where(x=>x.UpstreamVersion!=""&&!AnimeFlowProfiles.KnownNames.Contains(x.Name)).ToArray();
            Check(pending.Length==17&&pending.All(x=>!x.Enabled&&!x.DownloadAllowed&&x.Profile!=null&&Store.SupportsPublicEpisodes(x.Name)),
                "AnimeFlow 目录 WPF · 新增 17 项具备解析配置，默认停用且下载未授权");
            var orderAfterDiscovery=rows.Select(x=>x.Id).ToArray();
            Check(orderAfterDiscovery.Where(before.Contains).SequenceEqual(before),
                "AnimeFlow 目录 WPF · 首次显示新增来源时保留手动设置的既有顺序");

            int added=db.RefreshAnimeFlowDirectory(cached);
            var refresh=Find<Button>(window).First(x=>x.Content?.ToString()=="刷新");
            refresh.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Settle();
            var afterRepeat=GridRows();
            Check(added==0&&afterRepeat.Count(x=>x.Family=="AnimeFlow")==21&&
                afterRepeat.Select(x=>x.Id).SequenceEqual(orderAfterDiscovery),
                "AnimeFlow 目录 WPF · 重复刷新不重复添加来源且不改变全局顺序");
            Check(SelectRows().Where(x=>x.Family=="AnimeFlow").Select(x=>x.Id).SequenceEqual(afterRepeat.Where(x=>x.Family=="AnimeFlow").Select(x=>x.Id)),
                "AnimeFlow 目录 WPF · 重复刷新后下拉与来源表保持一致");
            Check(db.Control().Intent=="stopped"&&db.Intakes().Count==0&&RuntimePaths.Database.StartsWith(home,StringComparison.OrdinalIgnoreCase),
                "AnimeFlow 目录 WPF · 全程仅操作隔离资料库且未启动业务队列");
            Console.WriteLine($"AnimeFlow directory UI: {afterRepeat.Length} total sources; {afterRepeat.Count(x=>x.Family=="AnimeFlow")} AnimeFlow; 20 cached upstream entries.");
        }finally{
            window.Close();workspace.StopWork();app.Shutdown();
        }
    }
}
