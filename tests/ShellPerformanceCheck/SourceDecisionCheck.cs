using System.Net;
using System.Net.Http;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Data.Sqlite;
using Xuji.Core;
using Xuji.Desktop;

partial class Program {
    sealed class DecisionPage(string page):HttpMessageHandler{
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)=>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){
                Content=new StringContent(page,Encoding.UTF8,request.Method==HttpMethod.Post?"application/json":"text/html")});
    }
    static void SourceDecisionCheck(Store store,SqliteConnection writer){
        if(RuntimePaths.TestDirectory==null)throw new InvalidOperationException("必须使用临时库");
        var before=store.Control();
        const string show="RouteTest",title="云间试片";
        store.SaveBangumiCalendar([new(82991,"Cloud",title,1,2026)]);
        store.UpsertLibraryShow(show,title,"",[],"");
        store.BindBangumi(show,82991);
        store.SetPermission(show,"tracking",true);
        store.SetPermission(show,"download",true);
        string rice=store.SourceProviders().Single(x=>x.Name=="xfdmnext").Id;
        void Observe(string source,string search,string result){
            store.ImportSourcePage(source,show,1,search);
            store.BindSource(store.SourceCandidates(show,1).Single(x=>x.Source==source),true);
            var hit=store.SourceCandidates(show,1).Single(x=>x.Source==source);
            using var offline=new DecisionPage(result);
            store.RefreshOnlineEpisodesCoreAsync(hit,true,offline).GetAwaiter().GetResult();
        }
        Observe("FSDM","""[{"title":"云间试片","link":"https://www.fsdm03.com/voddetail/Decision59.html"}]""",
            """<html><body><h1>云间试片</h1><a href="/vodplay/Decision59-1-9.html">第2话</a></body></html>""");
        Observe(rice,"""[{"title":"云间试片","id":35}]""",
            """{"id":35,"title":"云间试片","sources":[{"name":"简中","episodes":[{"title":"第2话","id":58}]}]}""");
        store.SetSourceDownload("FSDM",false);
        store.SetSourceDownload(rice,true);
        var at=DateTimeOffset.UtcNow.AddMinutes(15);
        Sql(writer,$"""
            CREATE TABLE IF NOT EXISTS watch_retry(show TEXT NOT NULL,season INTEGER NOT NULL,episode INTEGER NOT NULL,
                due INTEGER NOT NULL,PRIMARY KEY(show,season,episode));
            INSERT INTO watch_retry VALUES('RouteTest',1,2,{at.UtcTicks}),('RouteTest',2,2,{at.AddHours(2).UtcTicks});
            """);
        EpisodeSourceDecision Decide()=>store.ExplainEpisodeSources(store.ReadRouteReview(show,1),2);
        var result=Decide();
        Check(result.Choices.Single(r=>r.Winner) is {Source:"FSDM",Automatic:"仅搜索"}&&
            result.Choices.Single(r=>r.Automatic=="优先候选").Source==rice&&result.Eligible==1&&
            result.Choices.Length>result.Eligible&&result.Candidate==store.PreviewDownloads(show,1).Single().Candidate,
            "逐集选源区分检索首选与自动候选，未关联和未授权来源不充作线路");
        Check(result.RetryAt==at,"重试时间严格按番剧、季、集取值");
        var old=store.ReadRouteReview(show,1);
        store.PinSource(show,1,"FSDM");
        bool rejected=false;
        try{store.ExplainEpisodeSources(old,2);}catch(InvalidOperationException){rejected=true;}
        Check(rejected&&Decide() is {Eligible:0,Candidate:"",Reason:"仅搜索"}&&store.PinnedSource(show,1)=="FSDM",
            "来源变更后拒绝旧解释，固定到仅搜索来源不自动改选");
        store.PinSource(show,1,"");
        void Inspect(int ep,bool restricted=false){
            var window=new RouteReviewWindow(show,1,ep){Width=795,Height=600,Opacity=0,ShowActivated=false,ShowInTaskbar=false};
            try{
                window.Show();
                T Named<T>(string key)where T:FrameworkElement=>(T)window.FindName("RouteReview"+key);
                var grid=Named<DataGrid>("Rows");
                var choices=Named<DataGrid>("Choices");
                var pages=Named<TabControl>("Pages");
                void Layout(){
                    window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(()=>{}));
                    window.UpdateLayout();
                }
                var clock=System.Diagnostics.Stopwatch.StartNew();
                do{
                    Layout();
                    if(grid.IsEnabled&&Named<Button>("Refresh").IsEnabled&&(ep!=2||choices.Items.Count!=0))break;
                    Thread.Sleep(10);
                }while(clock.Elapsed<TimeSpan.FromSeconds(8));
                Check(pages.SelectedIndex==0&&choices.IsVisible&&!grid.IsVisible&&!Named<DataGrid>("Sources").IsVisible,
                    "单集入口先看本集判断和候选，不与全季和站点表挤在一起");
                if(ep==2)Check(grid.SelectedItem is RouteEpisode{Episode:2}&&
                    Named<TextBlock>("Detail").Text.Contains("初筛符合 1 个来源")&&Named<TextBlock>("Detail").Text.Contains("最早重试")&&
                    Named<TextBlock>("Why").Text.Contains("检索首选")&&Named<TextBlock>("Next").Text.Contains("下一步")&&
                    choices.Items.Cast<RouteChoice>().Take(2).Select(c=>c.Source).SequenceEqual([rice,"FSDM"])&&
                    choices.ActualHeight>180,"小窗口按集定位，自动呈现原因、可用来源数量和重试时间");
                else Check(grid.IsEnabled&&grid.Items.Count==0&&grid.SelectedItem==null&&choices.Items.Count==0&&
                    Named<TextBlock>("Status").Text.Contains("第 9 集")&&Named<TextBlock>("Next").Text.Contains("搜索与核对"),
                    "本机未收录目标集时说明下一步，不跳到相邻集");
                if(ep==2){
                    var reason=choices.Items.Cast<RouteChoice>().Single(c=>c.Source=="FSDM").Automatic;
                    Check(restricted?reason.Contains("复查目录"):reason=="仅搜索",
                        restricted?"受限站点在候选表注明复查时间":"候选表列出未授权下载的检索首选");
                    foreach(var (width,height) in new[]{(795,600),(1180,850)}){
                        window.Width=width;window.Height=height;
                        Layout();
                        Check(choices.Columns[2].ActualWidth>=220&&choices.ItemContainerGenerator.ContainerFromIndex(1) is DataGridRow candidate&&
                            candidate.TranslatePoint(new Point(0,candidate.ActualHeight),choices).Y<=choices.ActualHeight,
                            $"自动判断和第二行候选完整可见 {width}");
                        CaptureTestView((FrameworkElement)window.Content,
                            (restricted?"route-restricted-":"route-candidates-")+width);
                    }
                    var extra=Named<CheckBox>("MoreFields");
                    extra.IsChecked=true;Layout();
                    Check(choices.Columns[5].Visibility==Visibility.Visible,"可展开检索依据及本机接收字段");
                    extra.IsChecked=false;
                    pages.SelectedIndex=1;Layout();
                    var number=Named<TextBox>("Episode");
                    Check(grid.IsVisible&&grid.SelectedItem is RouteEpisode{Episode:2}&&number.Text=="",
                        "切到全季只清除入口自带筛选，保留本集位置");
                    number.Text="2";pages.SelectedIndex=2;Layout();
                    Check(Named<DataGrid>("Sources").IsVisible&&Named<TextBlock>("Summary").Text.Length>0,
                        "来源与健康页能看全季信息");
                    pages.SelectedIndex=1;Layout();
                    Check(number.Text=="2"&&Named<Button>("Inspect").IsEnabled&&!window.ProgressChanged,
                        "保留用户手动输入的集号，查看与换页不改变版本");
                }
            }finally{window.Close();}
        }
        Inspect(2);Inspect(9);
        Check(store.Control()==before&&store.PinnedSource(show,1)==""&&Decide().Choices.SequenceEqual(result.Choices)&&Decide().RetryAt==at,
            "仅查看来源不启动队列，不改固定偏好");
        store.SetSourceDownload("FSDM",true);
        var since=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        Sql(writer,$"INSERT INTO online_watch_hold(host,since) VALUES('www.fsdm03.com',{since})");
        var held=Decide();
        var note=held.Choices.Single(c=>c.Source=="FSDM").Automatic;
        Check(held.RetryAt==at&&held.PreferredSource==rice&&held.Eligible==1&&
            note.Contains(DateTimeOffset.FromUnixTimeSeconds(since).AddHours(1).ToLocalTime().ToString("HH:mm:ss"))&&
            note.Contains("复查目录")&&!note.Contains("fsdm03.com"),"站点复查与本集重试时钟独立，受限来源不影响候补");
        Inspect(2,restricted:true);
        Sql(writer,"DELETE FROM online_watch_hold WHERE host='www.fsdm03.com'");
        Check(Decide() is {Eligible:2,PreferredSource:"FSDM"},"站点解除限制后原顺位重新生效");
    }
}
