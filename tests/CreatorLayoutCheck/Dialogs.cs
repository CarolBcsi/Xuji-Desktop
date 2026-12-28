using System.Collections;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Xuji.Core;
using Xuji.Desktop;

static partial class Program {
    // Exercise the actual desktop dialog trees, without a browser, real media,
    // account credentials, worker, or clicking any remote/login controls.
    static async Task Dialogs(string output){
        using var db=new Store(RuntimePaths.Database);
        Require(!CreatorProfile.Exists&&db.Control().Intent=="stopped","Fixture is not isolated");
        using var remote=new Remote();
        using var creator=new NativeCreator(remote,remote);
        var now=DateTimeOffset.Now.AddMinutes(-1);
        const string title="寻找雨后的蓝色邮局与春天的第一封来信 第二季";
        const string episode="第12话【寻找雨后的蓝色邮局与春天的第一封来信 第二季】【简中字幕】";
        const string description="冬天的最后一天，旅行者再次走进那家藏在街角的邮局。在信箱深处，少女发现了一封从海边寄来的信。";
        var profile=new NativeIdentity(99,"隔离验收账号");
        Property(creator,"Account",profile);
        Property(creator,"Directory",new CreatorDirectory(now,[],[],1));
        var subject=new BangumiEntry(1155,title,title,3,2026);
        db.SaveBangumiCalendar([subject]);
        var key=db.TrackBangumi(subject);
        foreach(string p in new[]{"tracking","download","upload"})db.SetPermission(key,p,true);
        var files=Directory.CreateDirectory(Path.Combine(RuntimePaths.TestDirectory!,"sample-output")).FullName;
        for(int n=1;n<=9;n++)File.WriteAllBytes(Path.Combine(files,$"星港 S02 第{n:D2}集.mp4"),[0]);
        var videos=Enumerable.Range(1,12).Select(n=>new CaptureVideo(90100+n,"BV"+(90100+n).ToString("D10"),
            "123456",2,n,"9400010",n%2==0?"-2":"-4")).ToArray();
        var session=new CaptureSession("demo","99",2,1,now,[new("99",now,1,1,videos.Length,videos)],[]);
        var history=new NativeArchiveHistory(99,now,NativeArchive.Directory(new CreatorDirectory(now,
            videos.Select(v=>new DirectoryVideo(v.Aid,v.Bvid,$"第{v.Episode}话【星港】",-2,"审核退回")).ToArray(),
            [new DirectorySeason(9400010,"星港",0,12,videos.Select(v=>v.Aid).ToArray(),true)],1)));
        var row=new SubmissionRow("demo-attempt", "99",title,2,12,"v2","accepted",90112,videos[^1].Bvid,"2026-12-25");
        var post=new NativePost(99,9400010,12,episode,new string('A',64),row.Aid,row.Bvid,"已受理",now);
        var detail=new NativeDetail(row.Aid,row.Bvid,episode,0,"开放浏览","",27,"动画",1,1466,null,null,null,1,123,5,
            "来自远方的信件，重新开启了小镇的春天。"){DescriptionReceived=true};
        var target=new CreatorEpisodeTarget(detail,post,key,1155,title+" 周六更新",true,now);
        var draft=new PostDraft(12,2,12,episode,"27",description,"动画,星港","自制","","9400010","99",true);
        string[] names=[title,"星港 第二季","北风与旅行者 第三季","新雨落下的街道"];
        var cases=new (string Key,Func<Window> Open)[]{
            ("creator-cut",()=>new CreatorCutWindow()),
            ("creator-episode",()=>new CreatorEpisodeWindow(target,()=>true,(_,_,_)=>Task.FromResult(description),
                _=>throw new Exception("Unexpected clipboard write"),_=>throw new Exception("Unexpected navigation"))),
            ("creator-inventory",()=>new CreatorInventoryWindow(files)),
            ("creator-live",()=>new CreatorLiveWindow()),
            ("creator-history",()=>new NativeArchivePanel().BuildHistoryWindow(()=>["隔离历史目录"],_=>history)),
            ("creator-open",()=>new CreatorOpenWindow()),
            ("creator-preview",()=>new CreatorPreview(draft)),
            ("creator-reasons",()=>new CreatorReasonsWindow(session)),
            ("creator-archive-rows",()=>new CreatorRowsWindow(session,false)),
            ("creator-member-rows",()=>new CreatorRowsWindow(session,true)),
            ("creator-term",()=>new CreatorTermWindow(1155,title,()=>true)),
            ("creator-title",()=>new CreatorTitleWindow("9400010",title,12)),
            ("auto-tail",()=>new AutoTailWindow()),
            ("batch-author",()=>new BatchAuthorWindow(title,2,[new("local","隔离测试来源","local",1,true,null)])),
            ("flow-start",()=>new FlowStartWindow(profile.Name+" · UID 99",32,4,3,1,
                "公开后按集号核对所属合集。停投的番剧和单集保留在名单。",true,names,"常规投稿 · 最新集优先")),
            ("revision-cleanup",()=>new RevisionCleanupWindow()),
            ("revision",()=>new RevisionWindow()),
            ("season-creation",()=>new SeasonCreationWindow(creator,RuntimePaths.Database)),
            ("short-batch",()=>new ShortBatchWindow()),
            ("submission-trace",()=>new SubmissionTraceWindow(row))
        };
        string[] modes=["minimum","narrow","normal","maximized","fullscreen"];
        var report=new List<string>();
        var namesByMode=modes.ToDictionary(k=>k,_=>new List<string>());
        foreach(var (name,open) in cases){
            var window=open();
            window.ShowInTaskbar=false;window.ShowActivated=false;window.Opacity=0;
            window.WindowStartupLocation=WindowStartupLocation.Manual;
            window.Left=-12000;window.Top=-12000;
            var normal=(window.Width,window.Height);
            async Task Settle(){
                await window.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
                window.UpdateLayout();
            }
            try{
                window.Show();await Settle();
                switch(window){
                    case CreatorInventoryWindow:
                        for(int n=0;n<100&&Get<object?>(window,"active")!=null;n++)await Task.Delay(10);
                        Get<DataGrid>(window,"grid").SelectedIndex=0;
                        break;
                    case Window when name=="creator-history":
                        var historical=Find<NativeArchivePanel>(window).Single();
                        for(int n=0;n<100&&Get<DataGrid>(historical,"videos").Items.Count==0;n++)await Task.Delay(10);
                        Require(Get<DataGrid>(historical,"videos").Items.Count==12,"Missing offline history");
                        break;
                    case SubmissionTraceWindow:
                        Get<DataGrid>(window,"grid").ItemsSource=new[]{"已记意图","准备提交","收到响应","模拟受理"}
                            .Select((stage,n)=>new{Time=now.AddSeconds(n).ToString("yyyy-MM-dd HH:mm:ss"),Stage=stage,Explanation="隔离的本机演练记录。"}).ToArray();
                        Get<TextBlock>(window,"status").Text="已读取 4 条本机模拟轨迹。";
                        break;
                    case BatchAuthorWindow:
                        Get<DataGrid>(window,"rows").ItemsSource=videos.Select(v=>new{Group=1,Provider="本机演练",File=new{
                            v.Episode,Name=$"星港-S02E{v.Episode:D2}.mp4",Bytes=1048576,Source="fixture",Sha256=new string('A',64)}}).ToArray();
                        Get<TextBlock>(window,"summary").Text="1 组 · 12 份 · 12,582,912 字节 · 隔离演练";
                        break;
                    case CreatorTermWindow:
                        var terms=Get<System.Collections.ObjectModel.ObservableCollection<CreatorTermWindow.Draft>>(window,"rows");
                        terms.Add(new CreatorTermWindow.Draft(new PlotTerm("星の港","星的港口","星港")));
                        Invoke(window,"Controls");
                        break;
                    case CreatorOpenWindow:
                        var items=videos.Select(v=>new CreatorOpenVideo("offline-"+v.Aid,episode,v.Bvid,v.Aid,-2,
                            "退回","请核对本集简介和标题。",now.ToUnixTimeSeconds(),1400)).ToArray();
                        Invoke(window,"SetVideos",(object)items);
                        Get<DataGrid>(window,"table").SelectedIndex=0;
                        break;
                    case CreatorRowsWindow:
                        bool members=Get<bool>(window,"members");
                        Get<TextBox>(window,"input").Text=string.Join("\r\n",videos.Select(v=>members?
                            $"{v.Episode}\t{v.Aid}":$"{v.Aid}\t{v.Bvid}\t{v.SiteId}\t{v.Season}\t{v.Episode}\t{v.Collection}\t{v.State}"));
                        Get<TextBox>(window,"total").Text=videos.Length.ToString();
                        if(members){
                            Get<TextBox>(window,"collection").Text="9400010";
                            Get<TextBox>(window,"site").Text="123456";
                            Get<TextBox>(window,"season").Text="2";
                        }else Get<TextBox>(window,"page").Text="1";
                        Get<TextBox>(window,"observed").Text=now.ToString("yyyy-MM-dd HH:mm:ss zzz",System.Globalization.CultureInfo.InvariantCulture);
                        await (Task)window.GetType().GetMethod("ReadRows",Flags)!.Invoke(window,null)!;
                        break;
                    case AutoTailWindow:
                        var segment=typeof(AutoTailWindow).GetNestedType("Segment",BindingFlags.NonPublic)!;
                        var list=(IList)Get<Array>(window,"lists").GetValue(0)!;
                        for(int i=0;i<12;i++)list.Add(Activator.CreateInstance(segment,Path.Combine(files,$"素材 {i+1} 尾段.mp4"),1000000L+i));
                        Invoke(window,"Refresh",(object)new[]{2});
                        break;
                    case RevisionWindow:
                        var revisions=videos.Select((v,i)=>new Correction(new ReviewEvent(i,now.ToString("O"),new ReviewEvidence(
                            row with{Episode=v.Episode,Aid=v.Aid,Bvid=v.Bvid},-2,"标题问题","原版",true,true),"退回",false),1,"标题")).ToArray();
                        Get<DataGrid>(window,"Rows").ItemsSource=revisions.Select(r=>new RevisionWindow.Input(r,()=>{},r.Material)).ToArray();
                        Get<ListBox>(window,"Log").ItemsSource=revisions.Select((r,i)=>new RevisionRow(i,r,null,"待补源","demo","","已保存")).ToArray();
                        Get<TextBlock>(window,"Status").Text="共 12 个候选。提交前会再次核验成片和回执。";
                        break;
                    case ShortBatchWindow:
                        Get<DataGrid>(window,"Lines").ItemsSource=videos.Select(v=>new{
                            Input=$"星港 S02 第{v.Episode}集.mp4",FileName=$"【星港】 S02E{v.Episode:D3}.mp4",
                            Info=new{Title=episode},Format="1920×1080 · 24 · AAC 2ch"}).ToArray();
                        break;
                    case FlowStartWindow:
                        Find<Expander>(window).Single().IsExpanded=true;
                        break;
                }
                foreach(var mode in modes){
                    var (width,height)=mode switch{
                        "minimum"=>(window.MinWidth,window.MinHeight),
                        "narrow"=>(900d,600d),"normal"=>normal,
                        "maximized"=>(1707d,1019d),_=>(1707d,1067d)
                    };
                    if(mode=="fullscreen"){window.WindowStyle=WindowStyle.None;window.ResizeMode=ResizeMode.NoResize;}
                    window.Width=width;window.Height=height;
                    await Settle();
                    var body=(FrameworkElement)VisualTreeHelper.GetChild(window,0);
                    var area=new Size(Math.Round(body.ActualWidth),Math.Round(body.ActualHeight));
                    Require(area.Width>100&&area.Height>100,"Missing dialog content "+name);
                    var image=new RenderTargetBitmap((int)area.Width,(int)area.Height,96,96,PixelFormats.Pbgra32);
                    // Render the actual client without rescaling to overflow
                    // from long TextBoxes, hidden columns, or tooltip content.
                    image.Render(body);
                    var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(image));
                    using(var stream=File.Create(Path.Combine(output,$"{mode}-{name}.png")))png.Save(stream);
                    var grids=Find<DataGrid>(body).Where(g=>g.IsVisible).Select(g=>$"{g.Name}[{g.Items.Count}] {g.ActualWidth:F0}×{g.ActualHeight:F0}").ToArray();
                    var issues=Find<ButtonBase>(body).Where(b=>b.IsVisible&&b.Content is string&&
                        (b.ActualHeight<15||b.ActualWidth<22)).Select(b=>b.Content?.ToString()).ToArray();
                    Require(issues.Length==0,name+" clipped commands "+string.Join("/",issues));
                    if(window is CreatorOpenWindow or CreatorReasonsWindow)
                        foreach(var control in Find<Control>(body).Where(c=>c is PasswordBox||c.Name=="CreatorReasonsState"))
                            Require(System.Windows.Automation.AutomationProperties.GetLabeledBy(control)!=null,name+" detached input label");
                    var line=$"{mode}-{name} · {area.Width}×{area.Height} · {string.Join(" · ",grids)}"+
                        (issues.Length==0?"":" · clipped "+string.Join(" / ",issues));
                    report.Add(line);namesByMode[mode].Add(name);Console.WriteLine(line);
                }
            }finally{
                if(window is AutoTailWindow)Invoke(window,"LoadSaved");
                window.Close();
            }
        }
        foreach(var (mode,pages) in namesByMode)DialogOverview(output,mode,pages);
        Require(remote.Calls==0&&!CreatorProfile.Exists&&db.Control().Intent=="stopped","Unexpected account or worker activity");
        File.WriteAllLines(Path.Combine(output,"layout.txt"),report);
        Console.WriteLine($"PASS {report.Count} isolated WPF screenshots · {cases.Length} scenarios · {remote.Calls} account requests");
    }
    static void DialogOverview(string output,string mode,List<string> pages){
        const int cols=4,w=420,h=288;
        int rows=(pages.Count+cols-1)/cols;
        var visual=new DrawingVisual();
        using(var paint=visual.RenderOpen()){
            paint.DrawRectangle(Brushes.LightSlateGray,null,new Rect(0,0,cols*w,rows*h));
            for(int n=0;n<pages.Count;n++){
                var shot=new BitmapImage();
                shot.BeginInit();shot.UriSource=new Uri(Path.Combine(output,$"{mode}-{pages[n]}.png"));
                shot.CacheOption=BitmapCacheOption.OnLoad;shot.CreateOptions=BitmapCreateOptions.IgnoreImageCache;
                shot.DecodePixelWidth=w;shot.EndInit();
                double scale=Math.Min((w-4d)/shot.Width,(h-4d)/shot.Height);
                paint.DrawImage(shot,new Rect((n%cols)*w+2,(n/cols)*h+2,shot.Width*scale,shot.Height*scale));
            }
        }
        var result=new RenderTargetBitmap(cols*w,rows*h,96,96,PixelFormats.Pbgra32);
        result.Render(visual);
        var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(result));
        using var file=File.Create(Path.Combine(output,mode+"-overview.png"));png.Save(file);
    }
}
