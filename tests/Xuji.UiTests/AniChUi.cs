using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Data.Sqlite;
using Xuji.Core;
using Xuji.Desktop;

partial class Program {
    static void AniChTimingUi(){
        RuntimePaths.TestDirectory=Directory.CreateTempSubdirectory("xuji-timing-ui-").FullName;
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext());
        var login=new AniChLogin(true,"",Guid.NewGuid().ToString("N"),"fixture");
        using var db=new Store(RuntimePaths.Database);
        db.SaveAniChAccount(login.Token,login.User);
        static string Wire(string name)=>Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes($"https://{name}.example.org/1.m3u8")).Insert(3,"x");
        int reads=0;
        bool wait=false;
        var window=new AniChWindow((_,_,_)=>throw new Exception("意外登录"),
            (_,_,_)=>Task.FromResult<AniChItem[]>([new(1,"星港",2)]),
            (_,_,_)=>Task.FromResult<AniChEpisode[]>([new(1,1420,"出发"),new(2,1420,"抵达")]),
            (_,_,_,_)=>Task.FromResult<AniChLine[]>([new("繁中",Wire("t"),"来源甲",1),new("简中",Wire("s"),"来源乙",1)]),
            measure:async (media,ct)=>{
                reads++;
                await Task.Yield();
                if(wait)await Task.Delay(Timeout.Infinite,ct);
                return media.Url.Host.StartsWith("s.")?1420.05:1454;
            });
        T Field<T>(string name)=>(T)typeof(AniChWindow).GetField(name,BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(window)!;
        void Click(string name){
            var b=Field<Button>(name);
            Check(b.IsEnabled,name+" 可操作");
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        void UntilIdle(){
            var until=Environment.TickCount64+3500;
            while(!Field<Button>("timings").IsEnabled&&Environment.TickCount64<until){
                var frame=new System.Windows.Threading.DispatcherFrame();
                window.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background,()=>frame.Continue=false);
                System.Windows.Threading.Dispatcher.PushFrame(frame);
            }
        }
        window.ShowActivated=false;window.ShowInTaskbar=false;window.Opacity=0;window.Show();window.UpdateLayout();
        window.Dispatcher.Invoke(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        Field<TextBox>("keyword").Text="星港";Click("search");
        Field<ListBox>("results").SelectedIndex=0;Click("loadEpisodes");
        var episodes=Field<ListBox>("episodes");
        episodes.SelectedIndex=0;Click("loadLines");
        var list=Field<ListBox>("lines");
        list.SelectedIndex=1;
        Click("timings");
        UntilIdle();
        var labels=list.Items.Cast<string>().ToArray();
        Check(reads==2&&labels.Length==2&&labels[0].StartsWith("2. ")&&labels[0].Contains("1420")&&labels[0].Contains("简中")&&
            labels[1].Contains("1454")&&labels[1].Contains("与分集标注不同")&&list.SelectedIndex==1,"简中优先、原线路号、时长差异和当前选择保留");
        Check(!db.SourceDownloadAllowed("AniCh")&&labels.All(x=>!x.Contains("://")&&!x.Contains(login.Token))&&
            Field<TextBlock>("status").Text.Contains("未保存视频"),"只看时长，未开放下载或泄露网址");
        wait=true;Click("timings");
        Check(!Field<Button>("timings").IsEnabled&&!Field<Button>("saveEpisode").IsEnabled,"检查时不能重复触发或保存");
        Click("cancel");
        UntilIdle();
        Check(Field<TextBlock>("status").Text.Contains("已取消")&&Field<Button>("timings").IsEnabled,"取消后可再次检查");
        episodes.SelectedIndex=1;
        Check(list.Items.Count==0&&!Field<Button>("timings").IsEnabled,"切集清空上集时长");
        window.Close();app.Shutdown();
    }

    static void AniChUi(string fixtures,string database,string preview){
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        var init=RuntimePaths.Database;
        Check(Path.GetFileName(Path.GetDirectoryName(init))=="Studio","发布配置选择 Studio");
        string CopyDatabase(string path){
            RuntimePaths.TestDirectory=Directory.CreateTempSubdirectory("xuji-account-").FullName;
            File.Copy(path,RuntimePaths.Database);
            return RuntimePaths.Database;
        }
        var file=CopyDatabase(database);
        using(var store=new Store(file)){
            Check(store.Control().Intent=="stopped"&&store.Shows().Any(),"正式库副本通过存储检查并保持停止");
            Console.WriteLine($"shows={store.Shows().Count()}");
            store.ClearAniChAccount();
        }
        byte[] Body(string name)=>File.ReadAllBytes(Path.Combine(fixtures,name+".bin"));
        var works=AniChClient.ParseSearch(Body("search"));
        var episodes=AniChClient.ParseEpisodes(Body("episodes"));
        var one=AniChClient.Lines(Body("vod-1"));
        var eleven=AniChClient.Lines(Body("vod-11"));
        Console.WriteLine($"works={works.Length} episodes={episodes.Length} lines1={one.Length} sources1={one.Select(x=>x.Source).Distinct().Count()} lines11={eleven.Length}");
        Check(works.Length>0&&episodes.Any(e=>e.Number==11)&&one.Length>0&&eleven.Length>0,"公开接口响应离线解析");
        var fixtureToken=Guid.NewGuid().ToString("N");
        var login=AniChClient.ParseLogin(System.Text.Encoding.UTF8.GetBytes(
            """{"error":false,"body":{"user":{"name":"fixture"},"token":"TOKEN"}}""".Replace("TOKEN",fixtureToken)),"fixture");
        AniChWindow Open(){
            var w=new AniChWindow((u,p,c)=>Task.FromResult(login),
                (q,t,c)=>Task.FromResult(t==fixtureToken?works:[]),
                (id,t,c)=>Task.FromResult(id==works[0].Id?episodes:[]),
                (id,n,t,c)=>Task.FromResult(n==1?one:eleven),
                (line,ct)=>Task.FromResult("可读 · MP4 文件头"),
                (line,dir,ct)=>Task.FromResult(Path.Combine(dir,$"E{line.Episode}.mp4")),
                ()=>RuntimePaths.TestDirectory,
                (q,cursor,t,ct)=>Task.FromResult(cursor==works[^1].Id?[new AniChItem(long.MaxValue,"下一页",0)]:Array.Empty<AniChItem>()));
            w.ShowActivated=false;w.ShowInTaskbar=false;w.Opacity=0;w.Show();w.UpdateLayout();
            System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            return w;
        }
        var window=Open();
        T Field<T>(string key)=>(T)typeof(AniChWindow).GetField(key,BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(window)!;
        void Click(string key){
            var b=Field<Button>(key);
            if(!b.IsEnabled)throw new Exception("disabled "+key);
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        void Login(){
            Field<TextBox>("user").Text="fixture";
            Field<PasswordBox>("password").Password="example";
            Click("login");
            Check(Field<PasswordBox>("password").Password.Length==0,"登录后清空密码框");
        }
        void Browse(){
            Field<TextBox>("keyword").Text="test";
            Click("search");
            Click("more");
            Check(Field<ListBox>("results").Items.Count==works.Length+1,"加载更多使用上一页最后作品 ID 并追加结果");
            Click("more");
            Check(!Field<Button>("more").IsEnabled,"空页停止加载更多");
            Field<ListBox>("results").SelectedIndex=0;Click("loadEpisodes");
            var list=Field<ListBox>("episodes");
            var routes=Field<ListBox>("lines");
            Check(list.Items.Count==episodes.Length,"搜索后选作品读取分集");
            list.SelectedIndex=Array.FindIndex(episodes,x=>x.Number==1);Click("loadLines");
            Check(routes.Items.Count==one.Length&&routes.Items.Cast<string>().All(x=>!x.Contains("://")&&!x.Contains(fixtureToken)),"第一集线路齐全且隐藏地址和令牌");
            routes.SelectedIndex=0;Click("checkLines");
            Check(routes.Items.Cast<string>().All(x=>x.Contains("文件头可读")),"逐行更新检查状态");
            Click("saveEpisode");
            Check(Field<TextBlock>("status").Text.Contains("E1.mp4")&&Field<Button>("openFolder").IsEnabled,"模拟指定线路保存后可打开目录");
            list.SelectedIndex=Array.FindIndex(episodes,x=>x.Number==11);
            Check(routes.Items.Count==0&&!Field<Button>("saveEpisode").IsEnabled&&!Field<Button>("openFolder").IsEnabled,"切集清空旧线路并禁用保存");
            Click("loadLines");Check(routes.Items.Count==eleven.Length,"第十一集线路匹配");
        }
        Login();window.Close();
        using(var store=new Store(file))Check(store.AniChAccount()?.Token==fixtureToken,"重开后解密已保存的模拟登录");
        object? Sql(string sql){
            using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=file,Pooling=false}.ToString());
            db.Open();using var cmd=db.CreateCommand();cmd.CommandText=sql;return cmd.ExecuteScalar();
        }
        Check(Sql("SELECT token LIKE 'dpapi:v1:%' FROM anich_account") is 1L,"本地记录已加密");
        window=Open();Browse();Click("logout");window.Close();
        Check(Sql("SELECT count(*) FROM anich_account") is 0L,"退出清除登录");
        Sql("INSERT INTO anich_account VALUES(1,'dpapi:v1:invalid','fixture',1)");
        window=Open();Click("logout");window.Close();
        Check(Sql("SELECT count(*) FROM anich_account") is 0L,"无法解密的记录也可退出");
        var bad=CopyDatabase(preview);
        try{using var blocked=new Store(bad);throw new Exception("incomplete preview accepted");}
        catch(InvalidDataException ex)when(ex.Message.Contains("非完整序集库")){Check(true,"复现截图，拒写缺表预览库");}
        window=Open();Login();
        Check(Field<TextBlock>("accountState").Text.Contains("仅本窗口"),"本机保存失败时提示临时登录");
        Browse();Click("logout");window.Close();
        Check(File.ReadAllBytes(bad).SequenceEqual(File.ReadAllBytes(preview)),"预览库副本内容未变");
        try{AniChClient.ParseEpisodes("""{"error":true,"message":"unauthorized"}"""u8.ToArray());
            throw new Exception("未授权被误判为无分集");}
        catch(InvalidDataException ex){Check(ex.Message.Contains("登录"),"未授权提示重新登录");}
        Check(AniChClient.Lines("[]"u8.ToArray()).Length==0,"无线路与接口错误分开显示");
        app.Shutdown();
    }
}
