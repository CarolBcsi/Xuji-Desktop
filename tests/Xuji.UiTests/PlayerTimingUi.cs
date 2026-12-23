using System.Windows;
using System.Windows.Interop;
using Microsoft.Web.WebView2.Core;
using Xuji.Core;
using Xuji.Desktop;

partial class Program {
    // Use a local WebView2 virtual host and a real MP4, never an external site.
    static void PlayerTimingUi(string sampleRoot){
        var root=Path.GetFullPath(sampleRoot);
        var file=Path.Combine(root,"movie.mp4");
        var total=new FileInfo(file).Length;
        Check(total>=1048576&&File.Exists(Path.Combine(root,"index.html")),"本机 MP4 和播放器测试页就绪");
        RuntimePaths.TestDirectory=Directory.CreateTempSubdirectory("xuji-player-timing-").FullName;
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        Exception? failure=null;
        app.Startup+=async (_,_)=>{
            var window=new Window{Width=550,Height=360,ShowActivated=false,ShowInTaskbar=false,Opacity=0};
            window.Show();
            CoreWebView2Controller? controller=null;
            using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(35));
            var ct=stop.Token;
            try{
                var runtime=await CoreWebView2Environment.CreateAsync(null,Path.Combine(RuntimePaths.TestDirectory,"webview")).WaitAsync(ct);
                controller=await runtime.CreateCoreWebView2ControllerAsync(new WindowInteropHelper(window).Handle).WaitAsync(ct);
                controller.Bounds=new System.Drawing.Rectangle(0,0,550,360);
                var view=controller.CoreWebView2;
                view.IsMuted=true;
                view.SetVirtualHostNameToFolderMapping("player.example.org",root,CoreWebView2HostResourceAccessKind.DenyCors);
                var page=new Uri("https://player.example.org/index.html");
                var address=new Uri(page,"movie.mp4");
                var ready=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                int requests=0;
                view.AddWebResourceRequestedFilter("*",CoreWebView2WebResourceContext.All);
                view.WebResourceRequested+=(_,e)=>{
                    if(e.Request.Uri==address.AbsoluteUri)requests++;
                    else if(e.Request.Uri!=page.AbsoluteUri)e.Response=runtime.CreateWebResourceResponse(null,404,"Local test","");
                };
                view.NavigationCompleted+=(_,e)=>ready.TrySetResult(e.IsSuccess);
                view.Navigate(page.AbsoluteUri);
                Check(await ready.Task.WaitAsync(ct),"本地虚拟主机加载成功");
                while(await view.ExecuteScriptAsync("document.querySelector('video')?.readyState >= 1").WaitAsync(ct)!="true")
                    await Task.Delay(100,ct);
                var src=new PlayMedia(address,"GET",Page:page){RangedMp4Bytes=total};
                var before=requests;
                var timed=await WebViewPlayResolver.ReadPlayerTiming(src,[view.ExecuteScriptAsync],ct);
                Check(timed.PlayerSeconds is >5 and <12&&await MediaDurationProbe.GetAsync(timed,ct,()=>throw new Exception("重复测时长"))==timed.PlayerSeconds,
                    $"真实 WebView2 读取当前视频时长 {timed.PlayerSeconds:F3} 秒，未额外请求视频");
                Check(requests==before&&await WebViewPlayResolver.ReadPlayerTiming(src with{Url=new Uri(page,"unrelated.mp4")},
                    [view.ExecuteScriptAsync],ct) is {PlayerSeconds:null},"不借用其他片源或预告的时长");
                using var canceled=new CancellationTokenSource();
                canceled.Cancel();
                try{await WebViewPlayResolver.ReadPlayerTiming(src,[view.ExecuteScriptAsync],canceled.Token);throw new Exception("未停止");}
                catch(OperationCanceledException){Check(true,"停止读取不返回过期时长");}
            }catch(Exception error){failure=error;}
            finally{controller?.Close();window.Close();app.Shutdown();}
        };
        app.Run();
        if(failure!=null)throw failure;
    }
}
