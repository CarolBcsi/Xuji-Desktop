using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Data.Sqlite;
using Xuji.Core;
using Xuji.Desktop;

static class Program {
    const string Site="girigiri愛動漫",Title="星港假期";
    const string Detail="https://m3u8.girigirilove.com/api.php/Vod/get_detail?vod_id=41";
    const string Media="https://akua.girigirilove.com/series/";
    const string Playlist="#EXTM3U\n#EXT-X-TARGETDURATION:8\n#EXTINF:7.0,\na.ts\n#EXTINF:5.5,\nb.ts\n#EXT-X-ENDLIST\n";
    static readonly string Body=JsonSerializer.Serialize(new{code=1,info=new{vod_id=41,vod_name=Title,
        vod_play_from="cht$$$chs",vod_play_url="3$"+Media+"cht-3.m3u8#4$"+Media+"cht-4.m3u8$$$3$"+Media+"chs-3.m3u8"}});
    static int passed;
    static void Check(bool ok,string name){
        if(!ok)throw new InvalidOperationException(name);
        Console.WriteLine($"PASS {++passed} {name}");
    }
    static async Task Deny(Func<Task> call,string label){
        try{await call();}
        catch(Exception ex)when(ex is InvalidOperationException or InvalidDataException){
            Check(true,label+" · "+ex.Message);return;
        }
        throw new Exception("未拦截 "+label);
    }
    sealed class Fixture(string? detail=null,string playlist=Playlist,HttpStatusCode status=HttpStatusCode.OK,
        Action? onDetail=null,HttpStatusCode playlistStatus=HttpStatusCode.OK):HttpMessageHandler {
        internal List<string> Calls=[];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken ct){
            ct.ThrowIfCancellationRequested();
            string url=req.RequestUri!.AbsoluteUri;
            if(req.Method!=HttpMethod.Get||req.Headers.Contains("Cookie")||req.Headers.Authorization!=null||
                url!=Detail&&url!=Media+"chs-3.m3u8"&&url!=Media+"cht-3.m3u8"&&url!=Media+"cht-4.m3u8")
                throw new Exception("不应请求媒体分片或携带账号信息");
            Calls.Add(url);
            if(url==Detail)onDetail?.Invoke();
            return Task.FromResult(new HttpResponseMessage(url==Detail?status:playlistStatus){
                RequestMessage=req,Content=new StringContent(url==Detail?detail??Body:playlist,Encoding.UTF8,
                    url==Detail?"application/json":"application/vnd.apple.mpegurl")});
        }
    }
    [STAThread] static void Main(){
        var root=Path.Combine(@"E:\","Xuji-giri-check-"+Guid.NewGuid().ToString("N"));
        if(Path.Exists(root))throw new InvalidOperationException("测试目录已有文件");
        RuntimePaths.TestDirectory=Directory.CreateDirectory(root).FullName;
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        try{
            using var db=new Store(RuntimePaths.Database);
            MediaLibraryPaths.Save(db,MediaLibraryPaths.ReadForEdit(),new(Path.Combine(root,"下载"),Path.Combine(root,"出片")));
            var entry=new BangumiEntry(790213,Title,Title,1,2026);
            db.SaveBangumiCalendar([entry]);
            var show=db.TrackBangumi(entry);
            var id=db.SourceProviders().Single(p=>p.Name==Site).Id;
            db.ImportSourcePage(id,show,1,JsonSerializer.Serialize(new{info=new{rows=new[]{new{vod_name=Title,vod_id=41}}}}));
            db.BindSource(db.SourceCandidates(show,1).Single(),true);
            var hit=db.SourceCandidates(show,1).Single();
            var file=Path.Combine(root,"pack.json");
            File.WriteAllText(file,JsonSerializer.Serialize(new{source=id,work="41",title=Title,season=1,
                lines=new[]{new{name="cht",episodes=new[]{3,4}}}}));
            db.ApplyPack(hit,file,"cht",-2,Store.PackDigest(db.PreviewPack(hit,file,"cht",-2)));
            var routes=db.SourceRoutes(show,1);
            Check(routes is [{Episode:1,Original:3},{Episode:2,Original:4}]&&!db.SourceDownloadAllowed(id),
                "绑定测试作品，保留上游集号和默认双源下载权限");
            TestCore(db,routes).GetAwaiter().GetResult();
            TestButton();
            Check(!db.SourceDownloadAllowed(id)&&db.SourceRoutes(show,1).SequenceEqual(routes)&&
                db.Intakes().Count==0&&db.RenderJobs().Count==0&&db.Submissions().Count==0&&
                !Directory.EnumerateFiles(root,"*.mp4",SearchOption.AllDirectories).Any(),
                "不更改路线、下载权限，不建立媒体、接收、出片或投稿任务");
        }finally{
            app.Shutdown();
            SqliteConnection.ClearAllPools();
            RuntimePaths.TestDirectory=null;
            MediaEngine.RejectLinks(root);
            if(Path.GetDirectoryName(root)==@"E:\"&&Path.GetFileName(root).StartsWith("Xuji-giri-check-",StringComparison.Ordinal))
                Directory.Delete(root,true);
        }
    }
    static async Task TestCore(Store db,SourceRoute[] routes){
        var route=routes[0];
        var good=new Fixture();
        var probe=await db.ResolveGiriPlaybackAsync(route,default,good);
        Check(probe.Target is {SiteEpisode:3,Episode:1,Line:"chs"}&&probe.Language=="简中"&&probe.Seconds==12.5&&
            !probe.CanSave&&good.Calls.SequenceEqual([Detail,Media+"chs-3.m3u8"]),"先选本集 chs，仅读公开详情和一份清单");
        await Deny(()=>db.SaveGiriEpisodeAsync(probe,"",null,default),"未授权不接收");
        await Deny(()=>db.SaveGiriEpisodeAsync(probe with{CanSave=true},"",null,default),"即使界面误启用保存也重查实际下载授权");
        var traditional=new Fixture();
        var other=await db.ResolveGiriPlaybackAsync(routes[1],default,traditional);
        Check(other.Target.Line=="cht"&&other.Language=="繁中"&&traditional.Calls.SequenceEqual([Detail,Media+"cht-4.m3u8"]),
            "同集无简中时才用繁中，按上游集号解析");
        var bad=new Fixture();
        await Deny(()=>db.ResolveGiriPlaybackAsync(route with{Revision="changed"},default,bad),"拒绝失效映射");
        await Deny(()=>db.ResolveGiriPlaybackAsync(route with{Original=1},default,bad),"拒绝外部替换上游集号");
        await Deny(()=>db.ResolveGiriPlaybackAsync(route with{Attachment=true},default,bad),"拒绝附件");
        Check(bad.Calls.Count==0,"失效选择不发请求");
        foreach(var fixture in new[]{new Fixture(Body.Replace("\"vod_id\":41","\"vod_id\":42")),
            new Fixture(Body.Replace(JsonSerializer.Serialize(Title),JsonSerializer.Serialize("另一部作品"))),
            new Fixture(Body.Replace("cht$$$chs","chs$$$chs")),
            new Fixture(Body.Replace("$$$3$","$$$EP3$")),
            new Fixture(Body.Replace(Media,"https://media.invalid/")),new Fixture(status:HttpStatusCode.Forbidden),
            new Fixture(status:HttpStatusCode.TooManyRequests),new Fixture(status:HttpStatusCode.Redirect)}){
            await Deny(()=>db.ResolveGiriPlaybackAsync(route,default,fixture),"详情异常即停");
            Check(fixture.Calls.SequenceEqual([Detail]),"不跟随或重试其他线路");
        }
        await Deny(()=>db.ResolveGiriPlaybackAsync(route,default,new Fixture(playlist:"#EXTM3U\n#EXT-X-ENDLIST")),
            "无有效时长清单不报成功");
        var refused=new Fixture(playlistStatus:HttpStatusCode.Forbidden);
        await Deny(()=>db.ResolveGiriPlaybackAsync(route,default,refused),"播放清单拒绝访问");
        Check(refused.Calls.SequenceEqual([Detail,Media+"chs-3.m3u8"]),"清单拒绝后不改走繁中");
        using var cts=new CancellationTokenSource();
        var cancelled=new Fixture(onDetail:cts.Cancel);
        try{await db.ResolveGiriPlaybackAsync(route,cts.Token,cancelled);throw new Exception("中途取消失败");}
        catch(OperationCanceledException){Check(cancelled.Calls.SequenceEqual([Detail]),"读取详情中途取消不再请求清单");}
        var rules=PlaybackLineBlocklist.Read();
        PlaybackLineBlocklist.Save(rules,[..rules,new(route.Source,"chs","禁用测试")]);
        var blocked=await db.ResolveGiriPlaybackAsync(route,default,new Fixture());
        Check(blocked.Target.Line=="cht","遵守本地线路黑名单");
        PlaybackLineBlocklist.Save(PlaybackLineBlocklist.Read(),rules);
        var changed=new Fixture(onDetail:()=>db.EnableSource(route.Source,false));
        await Deny(()=>db.ResolveGiriPlaybackAsync(route,default,changed),"详情等待期间停用来源");
        Check(changed.Calls.SequenceEqual([Detail]),"停用后不读取媒体清单");
        db.EnableSource(route.Source,true);
        try{await db.ResolveGiriPlaybackAsync(route,new CancellationToken(true),bad);throw new Exception("取消失效");}
        catch(OperationCanceledException){Check(bad.Calls.Count==0,"取消不发请求");}
    }
    static IEnumerable<DependencyObject> Tree(DependencyObject node){
        yield return node;
        foreach(var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>())
            foreach(var item in Tree(child))yield return item;
    }
    static void TestButton(){
        // Never load or show the workspace. Its Loaded handler normally checks for upstream updates.
        var fixture=new Fixture();
        var panel=new SourceWorkspace(()=>fixture);
        T Find<T>(string name)where T:FrameworkElement=>Tree(panel).OfType<T>().Single(x=>x.Name==name);
        // Source data is now loaded when the user opens the episode tab.
        var tabs=Tree(panel).OfType<TabControl>().First();
        tabs.SelectedItem=tabs.Items.OfType<TabItem>().Single(x=>x.Header?.ToString()=="按集追踪");
        var routes=Find<DataGrid>("SourceEpisodes");
        routes.SelectedIndex=0;
        var play=Find<Button>("ResolvePlayPage");
        var sync=new DispatcherSynchronizationContext();
        SynchronizationContext.SetSynchronizationContext(sync);
        play.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var until=DateTime.UtcNow.AddSeconds(8);
        while(!play.IsEnabled&&DateTime.UtcNow<until){
            var frame=new DispatcherFrame();
            panel.Dispatcher.BeginInvoke(DispatcherPriority.Background,()=>frame.Continue=false);
            Dispatcher.PushFrame(frame);
        }
        var text=Find<TextBlock>("SourceStatus").Text;
        Check(play.IsEnabled&&text.Contains("chs")&&text.Contains("简中")&&text.Contains("12.5")&&
            fixture.Calls.SequenceEqual([Detail,Media+"chs-3.m3u8"]),"按集追踪的真实解析按钮和时长反馈 · "+text);
        Check(new[]{"SaveEpisode","SaveEpisodeAs","PlayDownload","PreviewEpisode"}.All(n=>!Find<Button>(n).IsEnabled),
            "无授权不打开下载、另存、出片或站内播放按钮");
        panel.StopWork();
    }
}
