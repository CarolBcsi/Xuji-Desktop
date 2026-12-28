using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Xuji.Core;
using Xuji.Desktop;

partial class Program {
    static void LifetimeCheck(MainWindow w,Store store){
        Check(RuntimePaths.TestDirectory!=null&&!CreatorProfile.Exists,"仅使用离线封面与追番名单");
        var before=store.Control();
        store.SaveBangumiCalendar([new(82001,"Moon","月面",1,2026),new(82002,"Sea","海面",2,2026)]);
        store.UpsertLibraryShow("LifeA","月面","",[],"");
        store.UpsertLibraryShow("LifeB","海面","",[],"");
        store.BindBangumi("LifeA",82001);
        store.BindBangumi("LifeB",82002);
        var panel=new BangumiWatchPanel();
        T Field<T>(string name)=>(T)typeof(BangumiWatchPanel)
            .GetField(name,BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(panel)!;
        var table=Field<DataGrid>("table");
        var status=Field<TextBlock>("status");
        var button=Field<Button>("cover");
        void Select(string key){
            table.SelectedItem=table.Items.Cast<object>().Single(o=>
                ((BangumiWatchRow)o.GetType().GetProperty("Item")!.GetValue(o)!).Show==key);
        }
        void Drain()=>w.Dispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);
        Window Host()=>new(){Width=940,Height=680,Opacity=0,ShowActivated=false,ShowInTaskbar=false};
        var a=Host();var b=Host();
        var requests=new List<(int Id,CancellationToken Token,TaskCompletionSource<byte[]> Source)>();
        Task<byte[]> Read(int id,CancellationToken ct){
            var source=new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            requests.Add((id,ct,source));
            return source.Task;
        }
        try{
            a.Content=panel;a.Show();Drain();
            Select("LifeA");
            var first=panel.ShowSelectedCover(Read);
            Check(requests.Count==1&&requests[0].Id==82001&&!button.IsEnabled,"打开封面请求与当前作品绑定");
            Select("LifeB");
            Check(requests[0].Token.IsCancellationRequested&&button.IsEnabled,"改选后立即取消旧封面并恢复按钮");
            var second=panel.ShowSelectedCover(Read);
            var progress=status.Text;
            requests[0].Source.TrySetResult([]);
            Drain();
            Check(first.IsCompletedSuccessfully&&requests.Count==2&&requests[1].Id==82002&&
                status.Text==progress&&!button.IsEnabled,"迟到的旧封面不影响新请求或打开弹窗");
            a.Content=null;Drain();
            Check(requests[1].Token.IsCancellationRequested&&second.IsCompletedSuccessfully&&button.IsEnabled,
                "离开追番页无需等待网络超时");
            b.Content=panel;b.Show();Drain();
            Select("LifeA");
            var third=panel.ShowSelectedCover(Read);
            a.Close();Drain();
            Check(requests.Count==3&&!requests[2].Token.IsCancellationRequested&&!third.IsCompleted,
                "追番页换窗后关闭旧窗口不取消新操作");
            b.Close();Drain();
            Check(requests[2].Token.IsCancellationRequested&&third.IsCompletedSuccessfully,
                "关闭当前窗口取消封面请求");
        }finally{
            if(a.IsVisible)a.Close();
            if(b.IsVisible)b.Close();
            foreach(var request in requests)request.Source.TrySetCanceled();
        }
        var previews=Enumerable.Range(0,3).Select(_=>ClosedCover()).ToArray();
        Drain();
        GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();
        Check(previews.All(x=>!x.Original.IsAlive),"关闭封面窗后即使窗口仍有引用也不保留原图");
        GC.KeepAlive(previews);
        Check(store.Control()==before,"预览与关闭不改变队列授权");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static (Window Closed,WeakReference Original) ClosedCover(){
        var encoder=new JpegBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(80,80,96,96,PixelFormats.Bgr24,null,new byte[80*80*3],80*3)));
        using var stream=new MemoryStream();
        encoder.Save(stream);
        var original=stream.ToArray();
        var dialog=BangumiWatchPanel.CoverPreview(new(82001,"月面","LifeA",false,false,false,1,""),original);
        dialog.ShowInTaskbar=false;dialog.ShowActivated=false;dialog.Opacity=0;
        dialog.Show();
        var image=((DockPanel)dialog.Content).Children.OfType<Image>().Single();
        var bitmap=(BitmapImage)image.Source;
        var stride=(bitmap.PixelWidth*bitmap.Format.BitsPerPixel+7)/8;
        bitmap.CopyPixels(new byte[stride*bitmap.PixelHeight],stride,0);
        Check(bitmap.PixelWidth==80&&bitmap.PixelHeight==80&&bitmap.StreamSource?.CanRead==false,
            "关闭解码流后预览仍能独立读取全部像素");
        dialog.Close();
        Check(image.Source==null,"关闭窗口即解除解码图像引用");
        return (dialog,new WeakReference(original));
    }
}
