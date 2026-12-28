using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Xuji.Desktop;
using Xuji.Core;

static partial class Program {
    static async Task VerifyMaintenance(){
        using var db=new Store(RuntimePaths.Database);
        var screens=new Window[]{
            new DeskStyleWindow(new DeskOptions(Opaque:true),[("工作台","概览"),("多源追番与自动下载","我的追番"),("B站投稿与扫码登录","B 站投稿与回查")],["工作台"]),
            new ScanHistoryWindow(),new BackupCompareWindow(),new RestoreDrillWindow(),
            new MigrationAuditWindow(),new MigrationReviewWindow()
        };
        string[] keys=["small","normal","max","full"];
        foreach(var win in screens){
            int page=Array.IndexOf(screens,win);
            win.WindowStartupLocation=WindowStartupLocation.Manual;
            win.Top=win.Left=-12000;
            win.Opacity=0;win.ShowInTaskbar=win.ShowActivated=false;
            double width=win.Width,height=win.Height;
            var inner=(UIElement)win.Content;
            win.Content=null;
            win.Content=new Border{Child=inner,Background=win.Background??SystemColors.WindowBrush};
            try{
                win.Show();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                for(int i=0;i<4;i++){
                    win.WindowState=WindowState.Normal;
                    if(i<2){
                        win.Width=i==0?win.MinWidth:width;
                        win.Height=i==0?win.MinHeight:height;
                    }else{
                        if(i==3){win.WindowStyle=WindowStyle.None;win.ResizeMode=ResizeMode.NoResize;}
                        win.WindowState=WindowState.Maximized;
                    }
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    win.UpdateLayout();
                    var frame=(FrameworkElement)win.Content;
                    int w=(int)Math.Ceiling(frame.ActualWidth),h=(int)Math.Ceiling(frame.ActualHeight);
                    string key=$"{page:00}-{keys[i]}";
                    modes.Add($"{key} {win.Title} {w}x{h}");
                    foreach(var button in Find<ButtonBase>(frame).Where(b=>b.IsVisible&&b is not DataGridColumnHeader&&b.Content is string)){
                        var pos=button.TranslatePoint(new Point(),frame);
                        if(pos.X+button.ActualWidth>w+2&&Owner<ScrollViewer>(button)?.ScrollableWidth is not >0||
                            pos.Y+button.ActualHeight>h+2&&Owner<ScrollViewer>(button)?.ScrollableHeight is not >0)
                            issues.Add($"{key} {button.Content} 操作越界 {pos}");
                    }
                    foreach(var grid in Find<DataGrid>(frame).Where(b=>b.IsVisible)){
                        if(grid.ActualHeight<90)issues.Add($"{key} 列表仅 {grid.ActualHeight:F1} 高");
                        if(grid.Columns.Sum(c=>c.Visibility==Visibility.Visible?c.ActualWidth:0)>grid.ActualWidth+1)
                            issues.Add($"{key} 列表宽度大于窗口 {grid.Name}");
                    }
                    var bitmap=new RenderTargetBitmap(w,h,96,96,PixelFormats.Pbgra32);
                    bitmap.Render(frame);
                    var encoder=new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(bitmap));
                    using(var file=File.Create(Path.Combine(output,key+".png")))encoder.Save(file);
                }
            }finally{win.Close();}
        }
        File.WriteAllLines(Path.Combine(output,"layout.txt"),issues);
        File.WriteAllLines(Path.Combine(output,"modes.txt"),modes);
        Console.WriteLine($"Screens={screens.Length} Captures={modes.Count} Flags={issues.Count}");
    }
}
