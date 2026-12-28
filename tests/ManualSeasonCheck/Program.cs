using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Xuji.Core;
using Xuji.Desktop;

static class Program {
    const string Show="日历测试番季",Title=Show+" 周三更新";
    static string Name(int n)=>$"第{n}话【{Show}】【简中字幕】";
    static string Bv(int n)=>$"BV{n:D10}";
    static void Check(bool ok,string label){
        if(!ok)throw new InvalidOperationException(label);
    }
    sealed class Profile:ICreatorProfile {
        public void ProtectAndSave(byte[] payload)=>throw new NotSupportedException();
        public byte[] OpenProtected()=>JsonSerializer.SerializeToUtf8Bytes(new{
            Format=1,Owner=99,SavedUtc=DateTime.UtcNow,Entries=new[]{"SESSDATA","bili_jct"}.Select(Name=>
                new{Name,Value="mock-only",ExpiresUtc=DateTime.UtcNow.AddHours(1),HttpOnly=true})});
    }
    sealed class Service(string mode):HttpMessageHandler {
        public int Writes;
        public bool Confirmed,Gone,Added;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct){
            var uri=request.RequestUri!;
            object data;
            bool multi=mode is "multiple" or "bad-selection" or "wrong-section";
            int[] initial=mode=="empty"?[]:[1];
            int[] first=Added&&!multi?[..initial,2]:initial;
            int[] second=Added&&multi?[2]:[];
            if(mode=="wrong-section"&&Added)(first,second)=(second,first);
            var season=new{id=72,title=Title,mid=mode=="owner"&&Confirmed?98:99,
                state=Gone?-100:0,epCount=first.Length+second.Length,season_price=mode=="paid"?1:0};
            object Part(int id,int[] ids)=>new{id,seasonId=72,order=id-16,type=1,state=0,
                title=Confirmed&&mode=="changed"?"变更小节":"正片"+id,epCount=ids.Length,
                episodes=ids.Select(aid=>new{aid,id=200+aid,sectionId=id})};
            switch(uri.AbsolutePath){
                case "/x/web-interface/nav":data=new{isLogin=true,mid=mode=="switch"&&Confirmed?98:99,uname="test"};break;
                case "/x/web/archives":
                    data=new{page=new{count=3},arc_audits=new[]{1,2,3}.Select(n=>new{Archive=new{
                        mid=99,aid=n,bvid=Bv(n),title=Name(n),state=n==3?-2:0}})};break;
                case "/x2/creative/web/seasons":data=new{total=Gone?0:1,seasons=new[]{new{season}}.Take(Gone?0:1)};break;
                case "/x2/creative/web/season" when uri.Query=="?id=72"&&request.Method==HttpMethod.Get:
                    data=new{season,sections=new{total=multi?2:1,sections=new[]{Part(17,first),Part(18,second)}.Take(multi?2:1)}};break;
                case "/x/web-interface/view" when uri.Query=="?aid=2"&&request.Method==HttpMethod.Get:
                    data=new{aid=2,bvid=Bv(2),title=Name(2),owner=new{mid=mode=="foreign"?55:99},cid=82,
                        pages=new[]{new{cid=82},new{cid=83}}.Take(mode=="parts"?2:1),state=0,season_id=mode=="assigned"?67:0};break;
                case "/x2/creative/web/season/del":
                case "/x2/creative/web/season/section/episodes/add":
                    Check(Confirmed&&request.Method==HttpMethod.Post&&uri.Query=="?csrf=mock-only"&&++Writes==1,
                        "未经确认、非本人或重复提交");
                    var body=JsonSerializer.Deserialize<JsonElement>(await request.Content!.ReadAsStringAsync(ct));
                    bool dissolve=uri.AbsolutePath.EndsWith("/season/del");
                    var expected=dissolve?JsonSerializer.SerializeToElement(new{id=72}):
                        JsonSerializer.SerializeToElement(new{sectionId=multi?18:17,
                            episodes=new[]{new{aid=2,cid=82,title=Name(2),charging_pay=0,member_first=0,limited_free=false}}});
                    Check(JsonElement.DeepEquals(body,expected),"写请求字段不符");
                    if(mode=="refused")return new(HttpStatusCode.Forbidden);
                    if(mode!="stale"){
                        if(dissolve)Gone=true;
                        else Added=true;
                    }
                    if(mode=="lost")throw new HttpRequestException("模拟中断");
                    data=new{};break;
                default:throw new Exception("禁止其他请求 "+uri.AbsolutePath);
            }
            return new(HttpStatusCode.OK){Content=new StringContent(JsonSerializer.Serialize(new{code=0,data}))};
        }
    }
    static IEnumerable<DependencyObject> Tree(DependencyObject node){
        yield return node;
        foreach(var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>())
            foreach(var part in Tree(child))yield return part;
    }
    static async Task Ui(string folder,Store db,CreatorDirectory data){
        var control=new SeasonManagementPanel();
        control.SetData(data,99,db);
        // A detached DataGrid has no presentation source for the deferred
        // star-column calculation. Exercise real headers before taking widths.
        var host=new Window{Content=control,Width=820,Height=420,WindowStyle=WindowStyle.None,
            ResizeMode=ResizeMode.NoResize,ShowActivated=false,ShowInTaskbar=false,Opacity=0};
        try{
            host.Show();
            await host.Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            host.UpdateLayout();
            CheckUi(folder,db,data,control,host);
        }finally{host.Close();}
    }
    static void CheckUi(string folder,Store db,CreatorDirectory data,SeasonManagementPanel control,Window host){
        T Find<T>(string name)where T:FrameworkElement=>Tree(control).OfType<T>().Single(x=>x.Name==name);
        var seasons=Find<DataGrid>("ManualSeasons");
        var videos=Find<DataGrid>("AvailableVideos");
        var add=Find<Button>("PreviewSeasonAdd");
        var remove=Find<Button>("PreviewSeasonDissolve");
        var related=Find<Button>("FindSeasonSubmissions");
        var rebuild=Find<Button>("PreviewSeasonRebuild");
        var filter=Find<TextBox>("SeasonSearch");
        bool SingleActionsOff()=>!add.IsEnabled&&!remove.IsEnabled&&!related.IsEnabled;
        bool Cleared()=>seasons.SelectedItems.Count==0&&seasons.SelectedItem==null&&SingleActionsOff()&&!rebuild.IsEnabled;
        Check(seasons.SelectionMode==DataGridSelectionMode.Extended&&seasons.SelectionUnit==DataGridSelectionUnit.FullRow,
            "合集支持整行多选");
        bool ReadableTitle(DataGrid table,string label)=>table.Columns.Single(c=>c.Header as string==label)
            is {Visibility:Visibility.Visible,ActualWidth:>=156};
        Check(ReadableTitle(seasons,"合集")&&ReadableTitle(videos,"本人已公开稿件"),
            $"窄窗口下仍保留标题列，合集 {seasons.Columns[0].ActualWidth}/{seasons.ActualWidth}，稿件 {videos.Columns[0].ActualWidth}/{videos.ActualWidth}");
        Check(seasons.Items.Count==1&&videos.Items.Count==1&&((DirectoryVideo)videos.Items[0]).Aid==2&&
            Cleared(),"候选过滤及默认保护");
        seasons.SelectedIndex=0;
        Check(remove.IsEnabled&&related.IsEnabled&&!add.IsEnabled,"仅选合集能找稿，不能加稿");
        related.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,related));
        Check(Find<TextBox>("SeasonVideoSearch").Text==Show&&videos.Items.Count==1&&
            videos.SelectedItem==null&&!add.IsEnabled,"按合集名找稿去掉更新日，仍需手选");
        videos.SelectedIndex=0;
        Check(add.IsEnabled,"选择稿件后可以预览");
        void Capture(string file){
            host.Width=960;host.Height=530;host.UpdateLayout();
            var view=new DrawingVisual();
            var rect=new Rect(0,0,960,530);
            using(var canvas=view.RenderOpen()){
                canvas.DrawRectangle(Brushes.White,null,rect);
                canvas.DrawRectangle(new VisualBrush(control),null,rect);
            }
            var bitmap=new RenderTargetBitmap(960,530,96,96,PixelFormats.Pbgra32);
            bitmap.Render(view);
            var encoder=new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var target=File.Create(Path.Combine(folder,file));
            encoder.Save(target);
        }
        Capture("management.png");
        Find<TextBox>("SeasonVideoSearch").Text="不存在";
        Check(videos.Items.Count==0&&!add.IsEnabled,"搜索清除选择");
        bool visited=false;
        control.DuplicatesRequested+=()=>visited=true;
        var duplicate=Find<Button>("ChooseSeasonDuplicate");
        Check(duplicate.IsEnabled,"可进入重复集号选择");
        duplicate.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,duplicate));
        control.Reset();
        Check(visited&&seasons.Items.Count==0&&!remove.IsEnabled,"重复项入口及退出清空");
        Console.WriteLine("PASS WPF candidates, explicit selections, stale filter, duplicate navigation, reset");
        var second=new DirectorySeason(73,"第二部测试合集",0,1,[4],true);
        var empty=new DirectorySeason(74,"空白测试合集",0,0,[],true);
        var batch=data with{
            Seasons=[..data.Seasons,second,empty],
            Videos=[..data.Videos,new DirectoryVideo(4,Bv(4),"第二部测试合集 第1话",0,"")]
        };
        control.SetData(batch,99,db);
        Check(Cleared()&&seasons.Items.Count==3&&videos.Items.Count==1,"批量场景初始无遗留选择");
        void SelectPair(){
            seasons.SelectedItem=data.Seasons.Single();
            videos.SelectedIndex=0;
            Check(add.IsEnabled&&remove.IsEnabled&&related.IsEnabled,"单选操作可用");
            seasons.SelectedItems.Add(second);
            Check(seasons.SelectedItems.Count==2&&rebuild.IsEnabled&&SingleActionsOff(),
                "选中两个非空合集后只允许重建，已选稿件不能加入");
        }
        SelectPair();
        Capture("management-rebuild.png");
        seasons.SelectedItems.Remove(second);
        Check(seasons.SelectedItems.Count==1&&remove.IsEnabled&&add.IsEnabled&&related.IsEnabled,
            "取消多选恢复单合集操作");
        seasons.SelectedItems.Add(empty);
        Check(seasons.SelectedItems.Count==2&&!rebuild.IsEnabled&&SingleActionsOff(),"含空合集不可批量重建");
        seasons.SelectedItems.Remove(empty);
        seasons.SelectedItems.Add(second);
        Check(rebuild.IsEnabled,"移除空合集重新选中两部有效合集后恢复重建");
        filter.Text=second.Title;
        Check(seasons.Items.Count==1&&Cleared(),"过滤时清除多选，匹配的原选中行也不能沿用");
        filter.Clear();
        Check(seasons.Items.Count==3&&Cleared(),"清空筛选后不恢复旧选择");
        SelectPair();
        Find<Button>("ResetSeasonSearch").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(Cleared()&&videos.SelectedItem==null,"重置后清除批量目标及稿件");
        SelectPair();
        control.Reset();
        Check(Cleared()&&seasons.Items.Count==0&&videos.Items.Count==0,"退出后批量操作和旧目录全部清空");
        Console.WriteLine("PASS WPF batch rebuild selection, empty season guard, deselection, filter and reset");
    }
    static async Task Run(string folder,string mode){
        var database=Path.Combine(folder,mode+".db");
        using var db=new Store(database);
        using var service=new Service(mode);
        using var client=new NativeCreator(service,service);
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var ct=stop.Token;
        await client.RestoreRemembered(new Profile(),ct);
        var snapshot=await client.Sync(null,ct);
        if(mode=="add")await Ui(folder,db,snapshot);
        bool remove=mode is "dissolve" or "lost" or "empty" or "cancel-delete";
        if(mode=="dissolve"){
            db.UpsertLibraryShow("demo",Show,Show,[],"72");
            db.SaveBangumiCalendar([new(101,Show,Show,3,2026)]);db.BindBangumi("demo",101);
            foreach(var scope in new[]{"tracking","download","upload"})db.SetPermission("demo",scope,true);
            var root=Directory.CreateDirectory(Path.Combine(folder,"CreatorReports")).FullName;
            File.WriteAllText(Path.Combine(root,$"99-{Guid.NewGuid():N}.json"),JsonSerializer.Serialize(new{Uid=99,Snapshot=snapshot}));
        }
        long? Confirm(ManualSeasonPrompt prompt){
            Check(prompt.Text.Contains("UID 99")&&prompt.Text.Contains(Title)&&
                prompt.Text.Contains("72")&&(mode=="empty"||prompt.Text.Contains(Bv(remove?1:2))),"预览身份与稿件");
            if(mode is "cancel" or "cancel-delete")return null;
            service.Confirmed=true;
            if(mode=="stop")stop.Cancel();
            if(mode=="bad-selection")return 999;
            return remove?0:prompt.Sections.Last().Id;
        }
        long aid=remove?0:mode=="already"?1:mode=="hidden"?3:2;
        Task<string> Apply()=>client.ManageSeasonAsync(database,snapshot,99,72,
            remove?ManualSeasonAction.Dissolve:ManualSeasonAction.Add,aid,Confirm,ct);
        bool success=mode is "dissolve" or "empty" or "add" or "multiple" or "double";
        bool uncertain=mode is "stale" or "lost" or "refused" or "wrong-section";
        try{
            var task=Apply();
            if(mode=="double"){
                try{await Apply();throw new Exception("重复点击未拦截");}
                catch(InvalidDataException){}
            }
            string result=await task;
            Check(success||mode is "cancel" or "cancel-delete"&&result.StartsWith("已取消"),"意外成功 "+mode);
        }catch(OperationCanceledException)when(mode=="stop"){}
        catch(HttpRequestException)when(mode=="lost"){}
        catch(InvalidDataException ex)when(!success&&mode is not ("cancel" or "cancel-delete" or "stop" or "lost")
            &&(mode!="refused"||NativeCreator.RequiresPause(ex))){}
        Check(service.Writes==(success||uncertain?1:0),"错误写入次数 "+mode);
        if(success||uncertain){
            Check(client.Directory==null,"变更后仍可使用旧目录");
            try{await Apply();throw new Exception("复用旧目录");}catch(InvalidDataException){}
        }
        using var reopen=new Store(database);
        var holds=reopen.ManualSeasonEdits(99);
        Check(reopen.ManualSeasonEdits(100).Length==0&&holds.Length==(uncertain||success&&remove?1:0),"账号或状态记录不符 "+mode);
        if(mode is "dissolve" or "lost" or "stale"){
            var current=await client.Sync(null,ct);
            Check(holds[0].Verified==(mode=="dissolve"),"确认记录错误");
            if(mode=="dissolve"){
                var row=MissingSeasons.Preview(reopen,99,current).Single();
                Check(!row.Ready&&row.Reason.Contains("手动解散"),"手动解散被自动建回");
            }
            async Task Release(bool allow)=>await client.ManageSeasonAsync(database,current,99,72,
                ManualSeasonAction.Release,aid,p=>allow?0:null,ct);
            await Release(false);
            Check(reopen.ManualSeasonEdits(99).Length==1,"取消解除时记录丢失");
            await Release(true);
            Check(reopen.ManualSeasonEdits(99).Length==0&&service.Writes==1,"解除暂停额外写入平台");
            if(mode=="dissolve")Check(MissingSeasons.Preview(reopen,99,current).Single().Ready,"重新启用后未恢复候选");
        }
        Console.WriteLine($"PASS {mode} · posted {service.Writes}");
    }
    [STAThread] static int Main(){
        var root=Directory.CreateTempSubdirectory("Xuji-ManualSeason-").FullName;
        RuntimePaths.TestDirectory=root;
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        app.Startup+=async(_,_)=>{
            try{
                Console.WriteLine(root);
                await Task.WhenAll(new[]{"add","multiple","bad-selection","dissolve","empty","cancel","cancel-delete",
                    "stop","double","switch","owner","foreign","changed","paid","assigned","already","hidden",
                    "parts","refused","stale","lost","wrong-section"}.Select(m=>Run(root,m)));
                app.Shutdown(0);
            }catch(Exception e){Console.Error.WriteLine(e);app.Shutdown(1);}
        };
        return app.Run();
    }
}
