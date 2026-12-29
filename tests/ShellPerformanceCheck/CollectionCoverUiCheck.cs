using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Xuji.Core;
using Xuji.Desktop;

partial class Program {
    static void CoverReadProfile(Store db){
        if(RuntimePaths.TestDirectory==null)throw new InvalidOperationException();
        const BindingFlags access=BindingFlags.Instance|BindingFlags.NonPublic;
        using var offline=new AccountReadOffline();
        using var client=new NativeCreator(offline,offline);
        var studio=new CreatorWorkspace();
        var videos=Enumerable.Range(1,10000).Select(i=>new DirectoryVideo(i,"BV"+i.ToString("D10"),"星岛 第"+i+"集",0,"")).ToArray();
        var groups=videos.Chunk(5).Select((c,i)=>new DirectorySeason(i+1,"测试合集"+i,0,5,c.Select(v=>v.Aid).ToArray(),true)).ToArray();
        var directory=new CreatorDirectory(DateTimeOffset.UtcNow,videos,groups,200);
        const int uid=17270;
        typeof(NativeCreator).GetProperty(nameof(NativeCreator.Account))!.SetValue(client,new NativeIdentity(uid,"本地测试"));
        typeof(NativeCreator).GetProperty(nameof(NativeCreator.Directory))!.SetValue(client,directory);
        typeof(CreatorWorkspace).GetField("client",access)!.SetValue(studio,client);
        VideoCoverFrame[] frames=[new(9,[1]),new(19,[2]),new(29,[3]),new(12,[4,4])];
        try{
            db.IndexPublished(studio,uid,directory);
            db.SetCollectionCover(uid,directory,10,PostingCoverMode.Late);
            var initial=studio.CaptureSeriesCover(10);
            Check(initial(frames)[0]==3,"大目录首次选择命中合集偏好");
            var samples=Measure("cover-10000x2000-60",()=>{
                for(int i=0;i<60;i++){
                    var pick=studio.CaptureSeriesCover(i%2==0?10:20);
                    if(i%2==0&&pick(frames)[0]!=3)throw new InvalidOperationException("合集偏好丢失");
                }
            });
            db.SetCollectionCover(uid,directory,10,PostingCoverMode.Middle);
            Check(initial(frames)[0]==3&&studio.CaptureSeriesCover(10)(frames)[0]==2,
                "跨连接保存后只影响下一次新领取");
            Check(samples.Alloc<16L*1024*1024,"热读不再逐件重建整份目录和全部合集偏好");
            var standard=studio.CaptureSeriesCover(0)(frames)[0];
            var prior=directory.Seasons[9];
            directory.Seasons[9]=prior with{State=-1};
            Check(studio.CaptureSeriesCover(10)(frames)[0]==standard,"目标合集在原目录中被替换时旧取帧缓存失效");
            directory.Seasons[9]=prior;
            typeof(NativeCreator).GetProperty(nameof(NativeCreator.Directory))!.SetValue(client,directory with{});
            Check(studio.CaptureSeriesCover(10)(frames)[0]==standard,"同值的新目录没有定点证据时不使用缓存");
            typeof(NativeCreator).GetProperty(nameof(NativeCreator.Directory))!.SetValue(client,directory);
            Check(studio.CaptureSeriesCover(10)(frames)[0]==2,"原目录仍可读取刚保存的位置");
            Store.ClearPublished(studio);
            Check(studio.CaptureSeriesCover(10)(frames)[0]==standard&&studio.CaptureCoverPlan().ByCollection.Count==0&&
                offline.Requests==0,"撤销本次目录后不保留可用偏好，不联网");
            Console.WriteLine("cover-warm-alloc="+samples.Alloc);
        }finally{
            typeof(CreatorWorkspace).GetField("client",access)!.SetValue(studio,null);
            studio.EndSession();
        }
    }
    static void CollectionCoverUiCheck(MainWindow w,CreatorWorkspace studio,Store db,NativeCreator account){
        if(RuntimePaths.TestDirectory==null)throw new InvalidOperationException();
        const BindingFlags access=BindingFlags.Instance|BindingFlags.NonPublic;
        const long uid=11171;
        T Field<T>(string name)=>(T)typeof(CreatorWorkspace).GetField(name,access)!.GetValue(studio)!;
        void Set(string name,object? value)=>typeof(CreatorWorkspace).GetField(name,access)!.SetValue(studio,value);
        void Bind(CreatorDirectory data){
            typeof(NativeCreator).GetProperty(nameof(NativeCreator.Directory))!.SetValue(account,data);
            Set("displayUid",uid);Set("displayDirectory",data);
            typeof(CreatorWorkspace).GetMethod("UpdateHeader",access)!.Invoke(studio,null);
        }
        void Drain(){
            w.UpdateLayout();w.Dispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);w.UpdateLayout();
        }
        var previous=account.Directory!;
        var owner=account.Account!;
        var control=db.Control();
        var saved=db.GetPostingPreferences();
        var directory=new CreatorDirectory(DateTimeOffset.UtcNow,[new(41,"BV1234567890","星港 第1话",0,"")],
            [new(881,"星港",0,1,[41],true),new(882,"星港",0,0,[],true),new(883,"海边日记",0,0,[],true),
             new(884,"暂停的合集",-1,0,[],true)],1);
        var panel=Field<Expander>("coverOptions");
        var query=Field<TextBox>("coverQuery");
        var target=Field<ComboBox>("coverCollection");
        var mode=Field<ComboBox>("collectionMode");
        var save=Field<Button>("saveCollectionMode");
        void Press(){save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Drain();}
        try{
            Bind(directory);
            db.IndexPublished(studio,uid,directory);
            w.CustomTool("collectionCovers");Drain();
            Check(panel.IsVisible&&panel.IsExpanded&&target.Items.Count==3&&mode.SelectedIndex==0&&!save.IsEnabled,
                "按合集选封面只列可用合集，默认跟随排片，不自动写入");
            query.Text="星港";Drain();
            Check(target.Items.Count==2&&target.Items[0].ToString()!.Contains("881")&&target.Items[1].ToString()!.Contains("882"),
                "按片名筛选，同名合集显示编号");
            query.Text="882";mode.SelectedIndex=4;Drain();
            Check(studio.CanApplyOrder&&save.IsEnabled&&target.Items.Count==1,"按编号定位可保存的合集");
            Press();
            Check(!save.IsEnabled&&db.GetCollectionCover(uid,directory,882)==PostingCoverMode.Late&&
                db.GetCollectionCover(uid,directory,881)==null,"点击保存只更新选中的合集");
            var captured=studio.CaptureCoverPlan();
            var sample=studio.CaptureSeriesCover(882);
            VideoCoverFrame[] frames=[new(9,[1]),new(19,[2]),new(29,[3]),new(12,[4,4])];
            CreatorQueueItem item=new(1,"882","星港",2,"星港 第2话","模拟成片.mp4","done","pending",false,false,false,false,null,true);
            typeof(CreatorWorkspace).GetMethod("ChooseQueueCover",access)!.Invoke(studio,[item]);
            Check(typeof(VideoCoverPanel).GetField("preferred",access)!.GetValue(Field<VideoCoverPanel>("covers")) is PostingCoverMode.Late,
                "普通新稿准备阶段使用合集的取帧位置");
            query.Clear();Drain();
            Check(target.SelectedIndex==0&&target.SelectedItem!.ToString()!.Contains("882"),"已设置的合集排前，保留选中项");
            foreach(var size in new[]{(1240,810),(900,620)}){
                w.Width=size.Item1;w.Height=size.Item2;Drain();
                panel.BringIntoView();Drain();
                CaptureTestView((FrameworkElement)w.Content,"cover-by-collection-"+size.Item1);
                Check(mode.ActualWidth>104&&save.ActualWidth>44&&save.TranslatePoint(new Point(save.ActualWidth,0),panel).X<=panel.ActualWidth+1,
                    "合集封面操作可见且未超宽 "+size.Item1);
            }
            panel.IsExpanded=false;
            Check(query.Text==""&&target.Items.Count==0,"收起释放合集列表与查询条件");
            panel.IsExpanded=true;query.Text="882";Drain();
            Check(mode.SelectedIndex==4&&target.Items.Count==1,"重开后恢复本合集偏好");
            mode.SelectedIndex=1;Press();
            Check(captured.For("882")==PostingCoverMode.Late&&captured.For("881")==captured.Fallback&&
                studio.CaptureCoverPlan().For("882")==PostingCoverMode.Detail&&
                Task.Run(()=>sample(frames)[0]).GetAwaiter().GetResult()==3,
                "并行分 P 和批量按领取时的合集偏好选帧，后改设置不串用");
            mode.SelectedIndex=0;
            Bind(directory with{});
            Press();
            Check(db.GetCollectionCover(uid,directory,882)==PostingCoverMode.Detail&&studio.CaptureCoverPlan().ByCollection.Count==0,
                "同值目录副本没有当前会话证明，不清除或复用偏好");
            Bind(directory);
            panel.IsExpanded=false;panel.IsExpanded=true;query.Text="882";mode.SelectedIndex=0;
            db.SetCollectionCover(uid,directory,882,PostingCoverMode.Early);
            Press();
            Check(db.GetCollectionCover(uid,directory,882)==PostingCoverMode.Early&&mode.SelectedIndex==2,
                "其他连接修改了当前项时重新显示，拒绝覆盖");
            mode.SelectedIndex=0;Press();
            Check(db.GetCollectionCover(uid,directory,882)==null&&saved==db.GetPostingPreferences()&&db.Control()==control,
                "恢复跟随默认只删除一个偏好，不启动排片、不改变全局方案");
            db.SetCollectionCover(uid,directory,881,PostingCoverMode.Late);
            typeof(NativeCreator).GetProperty(nameof(NativeCreator.Account))!.SetValue(account,new NativeIdentity(uid+1,"另一账号"));
            Check(studio.CaptureCoverPlan().ByCollection.Count==0,"切换账号立刻失去旧合集封面选择");
        }finally{
            typeof(NativeCreator).GetProperty(nameof(NativeCreator.Account))!.SetValue(account,owner);
            Store.ClearPublished(studio);
            panel.IsExpanded=false;
            Bind(previous);
        }
    }
}
