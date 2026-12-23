using System.Windows;
using System.Windows.Controls;
using Xuji.Core;
using Xuji.Desktop;
partial class Program {
    static void CreatorBatch(){
        var root=Directory.CreateTempSubdirectory("xuji-creator-ui-").FullName;
        RuntimePaths.TestDirectory=root;
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        var work=new CreatorWorkspace();
        var w=new Window{Content=work,ShowActivated=false,ShowInTaskbar=false,Opacity=0,Width=1160,Height=800};
        w.Show();w.UpdateLayout();
        Check(Find<CheckBox>(w).Single(b=>b.Name=="RememberHere").IsChecked==true,"首次默认记住登录");
        work.EndSession();
        byte[] dummy=[3,1,4,1,5,9];
        using(var first=new CreatorProfile())first.ProtectAndSave(dummy);
        using(var second=new CreatorProfile()){
            Check(second.OpenProtected().SequenceEqual(dummy),"隔离目录 Windows 加密保存与重开读取");
            second.Forget();
            Check(!CreatorProfile.Exists,"清除隔离登录");
        }
        var archive=new NativeArchivePanel();
        w.Content=archive;
        var rows=new[]{new DirectoryVideo(1,"BV1234567890","同名",-2,"退回"),new DirectoryVideo(2,"BV1234567891","同名",-2,"退回"),new DirectoryVideo(3,"BV1234567892","其他",0,"")};
        archive.SetDirectory(new(DateTimeOffset.UtcNow,rows,[],1));
        w.UpdateLayout();
        NativeArchiveItem[] captured=[];
        archive.DeleteRequested+=items=>captured=items;
        Find<ComboBox>(archive).Single(x=>x.Name=="CreatorArchiveFilter").SelectedItem="退回";
        void Tap(string s)=>Find<Button>(archive).Single(b=>Equals(b.Content,s)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Tap("全选筛选结果");
        Check(!Find<Button>(archive).Single(b=>Equals(b.Content,"批量删除 2 条…")).IsEnabled,"未启用管理权限不得删除");
        archive.AllowRemoval=true;
        Tap("批量删除 2 条…");
        Check(captured.Length==2&&captured.All(v=>v.State==-2)&&captured.Select(v=>v.Aid).Distinct().Count()==2,"筛选全选只含两条退回，同名不同编号");
        Tap("清空选择");
        Check(!Find<Button>(archive).Single(b=>Equals(b.Content,"删除所选稿件…")).IsEnabled,"清空后禁用删除");
        w.Close();app.Shutdown();
    }
}
