using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Xuji.Core;
using Xuji.Desktop;

partial class Program {
    static void CaptionUiCheck(MainWindow w,CreatorWorkspace studio,NativeCreator account){
        if(RuntimePaths.TestDirectory==null)throw new InvalidOperationException("仅限模拟窗口");
        const BindingFlags access=BindingFlags.Instance|BindingFlags.NonPublic;
        var previous=account.Directory!;
        var actual=account.Account!.Uid;
        var videos=Enumerable.Range(1,12).Select(i=>new DirectoryVideo(i,"BV"+i.ToString("D10"),
            $"第{i}话【星河列车】"+(i switch{1=>"【中文字幕】",3=>"【简繁字幕】",9 or 10=>"【繁中字幕】",_=>"【简中字幕】"}),0,"")).ToArray();
        var group=new DirectorySeason(911,"全12集【星河列车】【简中字幕】周三更新",0,12,videos.Select(x=>x.Aid).ToArray(),true);
        var directory=new CreatorDirectory(DateTimeOffset.UtcNow,videos,[group],1);
        var raw=new NativeMembers(group.Id,group.Title,group.Count,group.Members,719);
        var labels=videos.Where(v=>v.Aid!=11).ToDictionary(v=>v.Aid,v=>new NativeMemberTitles.Label(
            v.Aid switch{1=>"星河列车 第一集",6=>"第6话【星河列车】【繁中字幕】",_=>v.Title},v.Title,v.Bvid,v.Bvid,719,v.Aid+400,v.Aid+500));
        NativeMemberTitles.Remember(raw,actual,labels);
        NativeMemberTitles.Bind(directory,actual,new(){[group.Id]=raw},videos.ToDictionary(x=>x.Aid,x=>(DirectoryVideo?)x),null,null);
        T Field<T>(object o,string name)=>(T)o.GetType().GetField(name,access)!.GetValue(o)!;
        var library=Field<NativeArchivePanel>(studio,"library");
        void Drain(){w.UpdateLayout();w.Dispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);w.UpdateLayout();}
        void Bind(CreatorDirectory view){
            typeof(NativeCreator).GetProperty(nameof(NativeCreator.Directory))!.SetValue(account,view);
            typeof(CreatorWorkspace).GetField("displayDirectory",access)!.SetValue(studio,view);
            library.SetAccountDirectory(view,actual);Drain();
        }
        void KeyPress(UIElement el,Key key){
            var evt=new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(w)!,0,key){RoutedEvent=Keyboard.PreviewKeyDownEvent};
            el.RaiseEvent(evt);Drain();
        }
        try{
            Bind(directory);
            var filter=(TextBox)w.FindName("PageFilter");
            filter.Text="字幕标注";Drain();
            var shortcut=Field<StackPanel>(w,"directResults").Children.OfType<Button>().First();
            shortcut.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Drain();
            Check(library.Content is NativeArchivePanel.CaptionOverview,"查找功能直达三层字幕标注核对");
            var comparison=(NativeArchivePanel.CaptionOverview)library.Content;
            var rows=Field<DataGrid>(comparison,"results");
            var scope=Field<ComboBox>(comparison,"scope");
            var query=Field<TextBox>(comparison,"find");
            var titles=Field<TextBlock[]>(comparison,"titles");
            var explanation=Field<TextBlock>(comparison,"explanation");
            Check(rows.Items.Count==3&&scope.SelectedIndex==0&&explanation.Text.Contains("单集展示名标繁中")&&
                titles[0].Text==videos[5].Title&&titles[1].Text==labels[6].Display&&titles[2].Text==group.Title,
                "只列单集与稿件或总名与单集标注明确对立的项，不误判普通改名、双语、未知");
            scope.SelectedIndex=1;Drain();
            Check(rows.Items.Count==2&&explanation.Text.Contains("总标题标简中"),"总名差异与单集差异可单独筛选");
            rows.SelectedIndex=1;Drain();
            Check(titles[0].Text==videos[9].Title&&titles[0].Text==titles[1].Text,"单集与稿件同为繁中，总标题简中单独列出");
            foreach(var size in new[]{(1240,810),(900,620)}){
                w.Width=size.Item1;w.Height=size.Item2;Drain();
                CaptureTestView((FrameworkElement)w.Content,"caption-labels-"+size.Item1);
                Check(rows.ActualHeight>=90&&titles.All(t=>t.IsVisible&&t.ActualWidth>220&&
                    t.TranslatePoint(new Point(0,t.ActualHeight),w).Y<w.ActualHeight)&&
                    rows.Columns.Where(c=>c.Visibility==Visibility.Visible).Sum(c=>c.ActualWidth)<=rows.ActualWidth+1,
                    "标题对照表、解释与明细不遮挡 "+size.Item1);
            }
            query.Text=videos[9].Bvid;Drain();
            Check(rows.Items.Count==1&&titles[0].Text==videos[9].Title,"BV 搜索保留当前标注筛选");
            KeyPress(query,Key.Escape);
            Check(library.Content==comparison&&query.Text==""&&rows.Items.Count==2,"按 Esc 先取消搜索范围");
            rows.SelectedIndex=1;Drain();
            Field<Button>(comparison,"locate").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Drain();
            Check(library.Content is DockPanel&&Field<DataGrid>(library,"members").SelectedItem is NativeArchiveMember{Aid:10,Position:10}&&
                !Field<Button>(library,"remove").IsEnabled,"只定位指定合集成员和原序号，没有激活删除");
            Field<Button>(library,"captions").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Drain();
            var again=(NativeArchivePanel.CaptionOverview)library.Content;
            Field<ComboBox>(again,"scope").SelectedIndex=2;Drain();
            Check(Field<DataGrid>(again,"results").Items.Count==1,"稿件与单集名语言不同可单独查看");
            KeyPress(Field<TextBox>(again,"find"),Key.Escape);
            Check(library.Content is DockPanel,"再次 Esc 回到原页面");
            Check(library.OpenCaptions(),"返回后能再次展开");
            Bind(directory with{Captured=DateTimeOffset.UtcNow.AddHours(-1)});
            Check(library.Content is DockPanel&&library.OpenCaptions(),"更新目录时释放旧标注对照");
            var stale=(NativeArchivePanel.CaptionOverview)library.Content;
            Check(!Field<Button>(stale,"locate").IsEnabled&&Field<ComboBox>(stale,"scope").SelectedIndex==4&&
                !Field<TextBlock>(stale,"explanation").Text.Contains("标繁中"),"过期目录不声称字幕冲突，也不允许按旧结果定位");
            Bind(directory);Check(library.OpenCaptions(),"相同账号新目录可恢复核对");
            library.SetAccountDirectory(directory,actual+1);Drain();
            Check(library.Content is DockPanel&&!library.OpenCaptions()&&Field<DataGrid>(library,"members").Items.Count==0,
                "同一目录对象切换账号后，原成员和核对入口立即失效");
            library.SetDirectory(null);Drain();
            Check(!library.OpenCaptions()&&!Field<Button>(library,"captions").IsEnabled,"清空账号后原对照失效");
        }finally{Bind(previous);}
    }
}
