using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Xuji.Core;
using Xuji.Desktop;

partial class Program {
    static void PriorityButtonCheck(MainWindow w,Store store){
        if(RuntimePaths.TestDirectory==null||CreatorProfile.Exists||store.Control().Intent!="stopped")
            throw new InvalidOperationException("单集优先测试仅可使用已停止的隔离库");
        var control=store.Control();
        var dispatch=store.Dispatch();
        string Fixture(int subject,string name){
            var entry=new BangumiEntry(subject,name,name,1,2026);
            store.SaveBangumiCalendar([entry]);
            var key=store.TrackBangumi(entry);
            store.SetPermission(key,"download",true);
            var tag="Priority"+subject;
            var link=$"https://www.fsdm03.com/voddetail/{tag}.html";
            store.ImportSourcePage("FSDM",key,1,JsonSerializer.Serialize(new[]{new{title=name,link}}));
            var candidate=store.SourceCandidates(key,1).Single(x=>x.Source=="FSDM");
            store.BindSource(candidate,true);
            using var page=new DecisionPage($"<html><h1>{name}</h1><a href='/vodplay/{tag}-1-1.html'>第1话</a>"+
                $"<a href='/vodplay/{tag}-1-2.html'>第2话</a></html>");
            store.RefreshOnlineEpisodesCoreAsync(store.SourceCandidates(key,1).Single(x=>x.Source=="FSDM"),true,page)
                .GetAwaiter().GetResult();
            var route=store.SourceOptions(key,1).First();
            store.SaveProof(store.Shows().Single(x=>x.Id==key),1,subject,[
                new(1,1,"2025-01-01"),new(2,2,"2025-01-02"),new(3,3,"2099-01-03")
            ],[new SourceCheck(route.Provider,"匹配","已读",2){
                Numbers=[1,2],Selected=[1,2],ExactTitle=route.Title,Line=route.Line
            }]);
            var ready=store.CheckWatchPriority(key,subject,1,1);
            Check(ready.CanRequest&&ready.Pending==null,"优先按钮使用已核实的离线候选 · "+ready.Reason);
            return key;
        }
        const string a="雨夜邮局",b="星海航线",longTitle="海边旅人和从深夜车站出发的漫长星际列车";
        const int aId=88305,bId=88306,longId=88307;
        var first=Fixture(aId,a);var second=Fixture(bId,b);
        var third=Fixture(longId,longTitle);
        var live=(LiveEpisodesPanel)w.FindName("LiveEpisodes");
        T Field<T>(string name)=>(T)typeof(LiveEpisodesPanel).GetField(name,BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(live)!;
        var grid=Field<DataGrid>("grid");
        var action=Field<Button>("priority");
        var cancel=Field<Button>("cancelPriority");
        var note=Field<TextBlock>("priorityNote");
        var current=Field<TextBlock>("priorityPending");
        var original=Field<TextBlock>("originalPriority");
        var replacement=Field<TextBlock>("newPriority");
        var details=Field<TextBlock>("details");
        void Drain(){w.Dispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);w.UpdateLayout();}
        void Wait(Func<bool> ready,string label){
            var timer=Stopwatch.StartNew();
            do{
                Drain();
                if(ready()){Check(true,label);return;}
                Thread.Sleep(12);
            }while(timer.Elapsed<TimeSpan.FromSeconds(10));
            throw new Exception($"{label} · {action.Content} / {note.Text} / {current.Text} / {grid.Items.Count} 集 / 账号 {Field<long>("account")} / 选集 {(grid.SelectedItem as LiveEpisodeLine)?.Episode}");
        }
        void Click(Button button){
            if(!button.IsVisible||!button.IsEnabled)throw new Exception("按钮不可操作 "+button.Content);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        bool Ready(string title)=>action.IsEnabled&&action.Content as string==title;
        void Capture(string name){
            var previous=(w.Width,w.Height);
            try{
                foreach(var (width,height) in new[]{(900,600),(1240,810)}){
                    w.Width=width;w.Height=height;Drain();
                    foreach(var element in new FrameworkElement[]{action,cancel,note,current,original,replacement}.Where(e=>e.IsVisible)){
                        var end=element.TranslatePoint(new Point(element.ActualWidth,element.ActualHeight),live);
                        Check(element.ActualWidth>0&&element.ActualHeight>0&&end.X<=live.ActualWidth+1&&end.Y<=live.ActualHeight+1,
                            $"优先操作和提示可见 · {element.Name} · {width}");
                    }
                    Check(grid.ActualHeight>=105&&(replacement.IsVisible?replacement:note).ActualWidth>=270,
                        "有足够空间核对分集和优先状态 "+width);
                    Check(details.ActualHeight<=27,"常见追番信息一行完整显示，不拆开未绑定合集 "+width);
                    var selected=(TextBlock)grid.Columns[0].GetCellContent(grid.SelectedItem);
                    var ordinary=(TextBlock)grid.Columns[0].GetCellContent(grid.Items[grid.SelectedIndex==0?1:0]);
                    Check(selected.FontWeight==FontWeights.Bold&&ReferenceEquals(selected.Background,selected.FindResource("Workspace.Teal"))&&
                        ordinary.FontWeight!=FontWeights.Bold&&ordinary.Background!=selected.Background,
                        "仅当前集号使用主题强调和加粗，焦点移到按钮仍能分辨 "+width);
                    CaptureTestView((FrameworkElement)w.Content,"watch-priority-"+name+"-"+width);
                }
            }finally{(w.Width,w.Height)=previous;Drain();}
        }

        w.ShowWatchProgress(new(first,aId,1,a));
        live.Refresh();
        Wait(()=>grid.Items.Count==3&&Ready("优先下载此集"),"本番进度直接提供一次性优先下载");
        // Logging into the posting account must not become a prerequisite
        // or a blocker for a show tracked for downloads only.
        const long account=77301;
        var directory=new CreatorDirectory(DateTimeOffset.UtcNow,[],[],1);
        // Only this panel is given the synthetic account. A normal tick from the
        // signed-out host would log it out and change the selected episode.
        var hostTimer=(DispatcherTimer)typeof(MainWindow).GetField("timer",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(w)!;
        var ticking=hostTimer.IsEnabled;
        hostTimer.Stop();
        try{
            live.SetAccount(account,directory);
            Wait(()=>grid.SelectedItem is LiveEpisodeLine{Episode:1,Review:true}&&Ready("优先下载此集"),
                "仅下载且未绑定投稿合集，登录后保留合集提示和单集优先入口");
            Click(action);
            Wait(()=>Ready("取消优先")&&store.GetWatchPriority()?.Matches(first,aId,1,1)==true,
                "未绑定合集的纯下载作品仍按准确的作品、季、集保存优先");
            Click(action);
            Wait(()=>Ready("优先下载此集")&&store.GetWatchPriority()==null,"登录后仍能取消本集优先");
            var observed=new DirectoryVideo(67501,"BV0000067501",$"『{a}』第1话【繁中字幕】",0,"");
            live.SetAccount(account,directory with{Videos=[observed]});
            Wait(()=>grid.SelectedItem is LiveEpisodeLine{Episode:1}&&!action.IsEnabled&&note.Text.Contains("待核对"),
                "未绑定合集也不能越过同名同集的在投稿件");
            grid.SelectedIndex=1;
            Wait(()=>Ready("优先下载此集"),"其他集的同名稿件不阻断本集");
            live.SetAccount(account,directory with{Videos=[observed with{Title=$"『{b}』第2话【简中字幕】"}]});
            Wait(()=>grid.SelectedItem is LiveEpisodeLine{Episode:2}&&Ready("优先下载此集"),
                "同集号但不同作品的稿件不影响优先下载");
            store.NativePosts(account);
            using(var testDb=new Microsoft.Data.Sqlite.SqliteConnection("Data Source="+RuntimePaths.Database)){
                testDb.Open();
                try{
                    Sql(testDb,"INSERT INTO native_posts VALUES(77301,6702,2,'『雨夜邮局』第2话【简中字幕】','priority-hold',0,'','提交待核','2026-12-01T00:00:00Z')");
                    var pending=store.CheckWatchPriority(first,aId,1,2);
                    Check(!pending.CanRequest&&pending.Reason.Contains("提交记录")&&Field<long>("account")==account&&
                        grid.SelectedItem is LiveEpisodeLine{Episode:2},"点击前确认第 2 集的旧回执已在本地生效，账号和选集保持不变");
                    Click(action);
                    Wait(()=>!action.IsEnabled&&note.Text.Contains("提交记录")&&store.GetWatchPriority()==null,
                        "按钮显示后出现的旧合集同集回执亦须阻断，不根据未绑定状态重投或认领");
                }finally{Sql(testDb,"DELETE FROM native_posts WHERE uid=77301 AND digest='priority-hold'");}
            }
        }finally{if(ticking)hostTimer.Start();}
        live.SetAccount(0,null);
        Wait(()=>grid.Items.Count==3&&Ready("优先下载此集"),"退出登录后纯下载行也可正常选择");
        var originalRows=grid.ItemsSource;
        for(int i=0;i<30;i++)grid.SelectedIndex=i%3;
        grid.SelectedIndex=1;
        Check(!action.IsEnabled,"快速切换时旧资格立即失效");
        Wait(()=>Ready("优先下载此集")&&grid.SelectedItem is LiveEpisodeLine{Episode:2},"只显示最后选中的第 2 集");
        Capture("ready");
        Click(action);
        Wait(()=>Ready("取消优先")&&current.IsVisible&&current.Text.Contains(a),"保存后显示排队作品及取消入口");
        var saved=store.GetWatchPriority()!;
        Check(saved.Matches(first,aId,1,2)&&ReferenceEquals(originalRows,grid.ItemsSource),"只写本地作品的精确季集，不重扫媒体目录");
        grid.SelectedIndex=2;
        Wait(()=>!action.IsEnabled&&cancel.IsVisible&&cancel.IsEnabled&&note.Text.Contains("等待查集"),
            "未来集数不给优先资格，仍能核对和取消已有请求");
        Capture("pending");
        live.FocusShow(new(second,bId,1,b));
        Wait(()=>Ready("改为优先此集")&&grid.SelectedItem is LiveEpisodeLine{Episode:1},"切换作品保留原等待项，允许明确替换");
        Click(action);
        Check(Ready("确认替换")&&note.Text.Contains(a)&&note.Text.Contains(b)&&note.Text.Contains("第 2 集")&&
            note.Text.Contains("第 1 集")&&store.GetWatchPriority()==saved,"确认前并列原作品及目标季集，未提前写入");
        Drain();
        Check(original.IsVisible&&replacement.IsVisible&&!note.IsVisible&&
            original.Text.Contains(a)&&original.Text.Contains("第 2 集")&&
            replacement.Text.Contains(b)&&replacement.Text.Contains("第 1 集"),"替换对象各占一行，准确分清原集和目标集");
        Capture("confirm");
        Click(cancel);
        Check(Ready("改为优先此集")&&store.GetWatchPriority()==saved,"放弃替换保留原请求");
        live.FocusShow(new(third,longId,1,longTitle));
        Wait(()=>Ready("改为优先此集"),"长片名作品也能独立选择");
        Click(action);
        var normal=(w.Width,w.Height);
        try{
            w.Width=900;w.Height=650;
            original.FontSize=replacement.FontSize=19;
            Drain();
            Check(original.IsVisible&&replacement.IsVisible&&original.Text.Contains("#"+aId)&&
                replacement.Text.Contains("#"+longId)&&replacement.Text.IndexOf("第 1 集",StringComparison.Ordinal)<
                replacement.Text.IndexOf(longTitle,StringComparison.Ordinal)&&
                (replacement.ToolTip as string)?.Contains(longTitle)==true&&
                replacement.TranslatePoint(new Point(0,0),live).Y>=original.TranslatePoint(new Point(0,original.ActualHeight),live).Y-1,
                "大字号下长片名保留两行季集、条目号及完整悬停说明");
            CaptureTestView((FrameworkElement)w.Content,"watch-priority-long-900");
            var escape=new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(w)!,Environment.TickCount,Key.Escape){
                RoutedEvent=Keyboard.PreviewKeyDownEvent};
            action.RaiseEvent(escape);
            Check(escape.Handled&&Ready("改为优先此集")&&store.GetWatchPriority()==saved,"Esc 退出替换确认，原请求保持不变");
        }finally{
            original.ClearValue(TextBlock.FontSizeProperty);replacement.ClearValue(TextBlock.FontSizeProperty);
            (w.Width,w.Height)=normal;Drain();
        }
        live.FocusShow(new(second,bId,1,b));
        Wait(()=>Ready("改为优先此集"),"返回原目标未残留上一个替换确认");
        Click(action);grid.SelectedIndex=1;
        Wait(()=>Ready("改为优先此集"),"更换集数使先前的替换确认失效");
        Click(action);Click(action);
        Wait(()=>Ready("取消优先")&&current.Text.Contains(b),"二次确认后才切换等待作品");
        var changed=store.GetWatchPriority()!;
        Check(changed.Matches(second,bId,1,2)&&changed.Token!=saved.Token,"新请求绑定新作品及单独令牌");

        // A second window changes the waiting episode before this click.
        var newer=store.SetWatchPriority(first,aId,1,1,changed.Token);
        Click(action);
        Wait(()=>Ready("改为优先此集")&&current.Text.Contains(a),"旧窗口取消只刷新当前请求");
        Check(store.GetWatchPriority()==newer,"不误清其他窗口刚换上的一集");
        Click(cancel);
        Wait(()=>Ready("优先下载此集")&&!current.IsVisible,"不切回原番也能取消等待项");
        store.SetPermission(second,"download",false);
        Click(action);
        Wait(()=>!action.IsEnabled&&note.Text.Contains("开启追踪和下载"),"点击时重新核实下载授权，旧资格不能提交");
        Check(store.GetWatchPriority()==null&&store.Control()==control&&store.Dispatch()==dispatch&&
            !store.Shows().Any(x=>(x.Id==first||x.Id==second||x.Id==third)&&x.Upload),"优先检查不启动队列、不改变投稿顺序及投稿开关");
    }
}
