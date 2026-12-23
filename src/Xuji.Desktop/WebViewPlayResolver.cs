using System.IO;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Web.WebView2.Core;
using Xuji.Core;

namespace Xuji.Desktop;

// The method the open-source player uses: load the site's own episode page in a browser
// engine and read the media address its player requests. Nothing here solves a challenge;
// a site that demands verification is passed by the user in SiteVerifyWindow.
public sealed class WebViewPlayResolver {
    static readonly SemaphoreSlim Gate=new(1,1);
    // Only inspect metadata already loaded by the player. Never navigate, fetch
    // or submit a request here. The subsequent file transfer has its own checks.
    internal static async Task<PlayMedia> ReadPlayerTiming(PlayMedia media,
        IEnumerable<Func<string,Task<string>>> documents,CancellationToken token){
        if(media.RangedMp4Bytes==null)return media;
        const string query="""
            Array.from(document.querySelectorAll('video')).slice(0,16)
                .filter(v => !v.error && v.readyState >= 1 && Number.isFinite(v.duration) && v.duration > 0 &&
                             v.currentSrc.startsWith('https://') && v.currentSrc.length <= 2048)
                .map(v => ({src:v.currentSrc, seconds:v.duration}))
            """;
        async Task<string> Read(Func<string,Task<string>> document){
            token.ThrowIfCancellationRequested();
            try{return await document(query).WaitAsync(TimeSpan.FromMilliseconds(850),token);}
            catch(Exception e)when(e is TimeoutException or InvalidOperationException or System.Runtime.InteropServices.COMException){return "";}
        }
        var data=await Task.WhenAll(documents.Take(17).Select(Read));
        token.ThrowIfCancellationRequested();
        return PlayerPageLink.WithTiming(media,data);
    }
    public static string Profile=>Path.Combine(MediaLibraryPaths.WorkRoot,"webview");
    static void PreventBlockedNavigation(CoreWebView2 core,Uri? expected=null){
        void BeforeNavigation(object? _,CoreWebView2NavigationStartingEventArgs e){
            if(Uri.TryCreate(e.Uri,UriKind.Absolute,out var page)&&!PlaybackLineBlocklist.NavigationAllowed(expected,page))e.Cancel=true;
        }
        core.NavigationStarting+=BeforeNavigation;
        core.FrameNavigationStarting+=BeforeNavigation;
    }

    public static async Task<PlayMedia> ResolveAsync(PlayPageRequest request,int seconds,CancellationToken token){
        token.ThrowIfCancellationRequested();
        PlaybackLineBlocklist.Check(request.Page);
        if(Store.DirectCatalogMedia(request) is {} direct)return direct;
        await Gate.WaitAsync(token).ConfigureAwait(false);
        try{
            return await Application.Current.Dispatcher.InvokeAsync(()=>RunAsync(request,seconds,token)).Task.Unwrap();
        }finally{Gate.Release();}
    }

    // The work page is read in the same browser profile, so a site the user has passed keeps working.
    public static async Task<string> ReadPageAsync(Uri url,int seconds,CancellationToken token){
        PlaybackLineBlocklist.Check(url);
        await Gate.WaitAsync(token).ConfigureAwait(false);
        try{
            return await Application.Current.Dispatcher.InvokeAsync(()=>ReadCoreAsync(url,seconds,token)).Task.Unwrap();
        }finally{Gate.Release();}
    }

    internal static async Task ExportCookiesAsync(CoreWebView2 core,params Uri[] urls){
        var all=new List<SiteCookie>();
        foreach(var url in urls.Where(u=>u.IsAbsoluteUri&&u.Scheme=="https").DistinctBy(u=>u.AbsoluteUri)){
            var cookies=await core.CookieManager.GetCookiesAsync(url.AbsoluteUri);
            all.AddRange(cookies.Select(c=>new SiteCookie(c.Name,c.Value,c.Domain,c.Path,
                c.Expires>DateTime.MinValue?new DateTimeOffset(DateTime.SpecifyKind(c.Expires,DateTimeKind.Utc)):null,c.IsSecure,c.IsHttpOnly)));
        }
        foreach(var group in all.GroupBy(c=>c.Domain.TrimStart('.').ToLowerInvariant()))
            SiteCookieStore.Save(group.Key,group.ToArray());
    }

    static async Task<string> ReadCoreAsync(Uri url,int seconds,CancellationToken token){
        var window=new Window{Width=1280,Height=720,Left=-32000,Top=-32000,ShowInTaskbar=false,
            ShowActivated=false,WindowStyle=WindowStyle.None};
        window.Show();
        CoreWebView2Controller? controller=null;
        try{
            var hwnd=new WindowInteropHelper(window).Handle;
            MediaEngine.RejectLinks(Profile);
            var environment=await CoreWebView2Environment.CreateAsync(null,Profile);
            controller=await environment.CreateCoreWebView2ControllerAsync(hwnd);
            controller.Bounds=new System.Drawing.Rectangle(0,0,1280,720);
            controller.IsVisible=false;
            var core=controller.CoreWebView2;
            PreventBlockedNavigation(core);
            core.Settings.AreDefaultContextMenusEnabled=false;
            core.Settings.AreDevToolsEnabled=false;
            core.NewWindowRequested+=(_,e)=>e.Handled=true;
            var done=new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnNavigated(object? _,CoreWebView2NavigationCompletedEventArgs e)=>
                done.TrySetResult(e.IsSuccess?"ok":"fail:"+e.WebErrorStatus);
            core.NavigationCompleted+=OnNavigated;
            using var cancel=token.Register(()=>done.TrySetCanceled(token));
            try{
                core.Navigate(url.AbsoluteUri);
                if(await Task.WhenAny(done.Task,Task.Delay(TimeSpan.FromSeconds(seconds),token))!=done.Task)
                    throw new TimeoutException($"页面 {seconds} 秒内未加载完成。");
                var state=await done.Task;
                if(state!="ok")throw new InvalidOperationException("页面加载失败（"+state+"）。");
                var html=await core.ExecuteScriptAsync("document.documentElement.outerHTML");
                return System.Text.Json.JsonSerializer.Deserialize<string>(html)??"";
            }finally{core.NavigationCompleted-=OnNavigated;}
        }finally{
            if(controller?.CoreWebView2 is {} readCore){try{await ExportCookiesAsync(readCore,url);}catch(Exception){/* Cookie export is optional state. */}}
            controller?.Close();
            window.Close();
        }
    }

    static async Task<PlayMedia> RunAsync(PlayPageRequest request,int seconds,CancellationToken token){
        // These players wait for a visible document before requesting media.
        // Keep the host window off-screen and mute its audio.
        var window=new Window{Width=1280,Height=720,Left=-32000,Top=-32000,ShowInTaskbar=false,
            ShowActivated=false,WindowStyle=WindowStyle.None};
        window.Show();
        CoreWebView2Controller? controller=null;
        Uri currentPage=request.Page;
        try{
            var hwnd=new WindowInteropHelper(window).Handle;
            MediaEngine.RejectLinks(Profile);
            var environment=await CoreWebView2Environment.CreateAsync(null,Profile);
            controller=await environment.CreateCoreWebView2ControllerAsync(hwnd);
            controller.Bounds=new System.Drawing.Rectangle(0,0,1280,720);
            controller.IsVisible=true;
            controller.CoreWebView2.IsMuted=true;
            var core=controller.CoreWebView2;
            PreventBlockedNavigation(core,request.Page);
            core.Settings.AreDefaultContextMenusEnabled=false;
            core.Settings.AreDevToolsEnabled=false;
            core.NewWindowRequested+=(_,e)=>e.Handled=true;
            core.AddWebResourceRequestedFilter("*",CoreWebView2WebResourceContext.All);
            var done=new TaskCompletionSource<PlayMedia>(TaskCreationOptions.RunContinuationsAsynchronously);
            PlayMedia? direct=null;
            bool hopped=false;
            bool pageChecked=false;
            long? unsupportedAt=null;
            var debug=Environment.GetEnvironmentVariable("XUJI_PLAY_DEBUG");
            var debugLog=new List<string>();
            var traceName=request.Page.IdnHost+"-"+DateTime.UtcNow.ToString("HHmmssfff",System.Globalization.CultureInfo.InvariantCulture);
            long started=Environment.TickCount64;
            var failures=new HashSet<string>();
            bool AcceptCandidate(Uri candidate){
                if(PlayerPageLink.MediaProblem(candidate) is not {} reason)return true;
                failures.Add(reason);
                if(debug!=null&&debugLog.Count<400)debugLog.Add("SKIP "+reason);
                return false;
            }
            void Consider(string uri,string method,string? type,long? rangedSize=null){
                if(method!="GET"||!Uri.TryCreate(uri,UriKind.Absolute,out var u)||u.Scheme!="https")return;
                var ext=Path.GetExtension(u.AbsolutePath).ToLowerInvariant();
                bool playlist=ext==".m3u8"||(type??"").Contains("mpegurl");
                bool file=ext is ".mp4" or ".flv"||type?.Split(';')[0].Trim()=="video/mp4"&&ext is not (".m4s" or ".ts");
                if(file&&!playlist&&rangedSize!=null&&!u.IsDefaultPort)unsupportedAt??=Environment.TickCount64;
                if(!(playlist||file)||!AcceptCandidate(u))return;
                if(playlist)done.TrySetResult(new(u,"GET",Page:currentPage));
                else if(direct==null||direct.Url==u&&rangedSize!=null)
                    direct=new(u,"GET",Page:currentPage){RangedMp4Bytes=rangedSize};
            }
            void OnMessage(object? _,CoreWebView2WebMessageReceivedEventArgs e){
                try{
                    var message=e.TryGetWebMessageAsString();if(string.IsNullOrEmpty(message)||message.Length>4*1024*1024+4096)return;
                    using var doc=System.Text.Json.JsonDocument.Parse(message);
                    var root=doc.RootElement;
                    var kind=root.GetProperty("kind").GetString();
                    var method=(root.GetProperty("method").GetString()??"GET").ToUpperInvariant();
                    if(!Uri.TryCreate(root.GetProperty("url").GetString(),UriKind.Absolute,out var uri)||uri.Scheme!="https")return;
                    if(kind=="playlist"){
                        var body=root.GetProperty("body").GetString()??"";
                        if(body.Length>4*1024*1024||!body.TrimStart().StartsWith("#EXTM3U",StringComparison.Ordinal)||method is not ("GET" or "POST"))return;
                        if(AcceptCandidate(uri))done.TrySetResult(new(uri,method,body,currentPage));
                    }else if(kind=="video"&&method=="GET")Consider(uri.AbsoluteUri,method,"video/mp4");
                }catch(Exception ex)when(ex is System.Text.Json.JsonException or KeyNotFoundException or InvalidOperationException){}
            }
            void OnRequest(object? _,CoreWebView2WebResourceRequestedEventArgs e){
                if(Uri.TryCreate(e.Request.Uri,UriKind.Absolute,out var resource)&&!PlaybackLineBlocklist.NavigationAllowed(request.Page,resource)){
                    e.Response=environment.CreateWebResourceResponse(null,403,"Blocked playback line","");
                    return;
                }
                if(debug!=null&&debugLog.Count<400&&Uri.TryCreate(e.Request.Uri,UriKind.Absolute,out var seen))
                    debugLog.Add("REQ "+e.Request.Method+" "+ResourceLabel(seen));
                // An outgoing request may subsequently fail (for example HTTP 404).
                // Only accept an actual successful response or a player-supplied body.
            }
            static string ResourceLabel(Uri uri)=>uri.IdnHost+" "+(Path.GetExtension(uri.AbsolutePath).ToLowerInvariant() switch{
                ".mp4"=>"MP4",".flv"=>"FLV",".m3u8"=>"HLS",".ts"=>"TS",_=>"resource"
            });
            void OnResponse(object? _,CoreWebView2WebResourceResponseReceivedEventArgs e){
                var response=e.Response;
                if(response==null)return;
                if(debug!=null&&debugLog.Count<400&&Uri.TryCreate(e.Request.Uri,UriKind.Absolute,out var observed))
                    debugLog.Add("RES "+response.StatusCode+" "+(observed==request.Page?"分集页 ":observed==currentPage?"播放器页 ":"")+ResourceLabel(observed));
                var mime=response.Headers.Contains("Content-Type")?response.Headers.GetHeader("Content-Type"):"";
                if(response.StatusCode>=400){
                    if(Uri.TryCreate(e.Request.Uri,UriKind.Absolute,out var failed)&&
                        (failed==currentPage||Path.GetExtension(failed.AbsolutePath).ToLowerInvariant() is ".m3u8" or ".mp4" or ".flv"||
                         mime.Contains("mpegurl",StringComparison.OrdinalIgnoreCase)||mime.StartsWith("video/",StringComparison.OrdinalIgnoreCase)||
                         failed.IdnHost=="api.xifanacg.com"&&failed.AbsolutePath=="/functions/v1/issue-web-playback")){
                        string stage=failed==request.Page?"分集页":failed==currentPage?"播放器页":
                            failed.IdnHost=="api.xifanacg.com"?"播放接口":"媒体";
                        failures.Add($"{stage} HTTP {response.StatusCode}");
                        if(response.StatusCode==429){
                            var retry=response.Headers.Contains("Retry-After")?response.Headers.GetHeader("Retry-After"):null;
                            var rate=PlayRateLimitedException.FromHeader(429,retry,DateTimeOffset.UtcNow);
                            if(debug!=null&&debugLog.Count<400)debugLog.Add(stage+" "+rate.Message);
                            done.TrySetException(rate);
                        }else if(PlayerPageLink.StopForHttp(response.StatusCode) is {} stop)done.TrySetException(stop);
                    }
                    return;
                }
                if(response.StatusCode is 200 or 206){
                    long? rangedSize=null;
                    if(mime.StartsWith("video/mp4",StringComparison.OrdinalIgnoreCase)){
                        if(response.StatusCode==206){
                            rangedSize=PlayerPageLink.Mp4Size(206,mime,response.Headers.Contains("Content-Range")?
                                response.Headers.GetHeader("Content-Range"):null);
                            if(rangedSize==null)return;
                        }else if(!response.Headers.Contains("Content-Length")||
                            !long.TryParse(response.Headers.GetHeader("Content-Length"),out var size)||size<1048576)return;
                    }
                    Consider(e.Request.Uri,e.Request.Method,mime.ToLowerInvariant(),rangedSize);
                }
            }
            const string playVideo="(()=>{const v=document.querySelector('video');if(v&&v.paused&&!v.ended){v.muted=true;v.play().catch(()=>{});}})()";
            async Task Poke(CoreWebView2Frame frame){
                try{await frame.ExecuteScriptAsync(playVideo);}catch(Exception){/* A frame can be gone by the time it is poked. */}
            }
            var frames=new List<CoreWebView2Frame>();
            void OnFrameCreated(object? _,CoreWebView2FrameCreatedEventArgs e){
                var frame=e.Frame;
                if(frames.Count<16)frames.Add(frame);
                frame.Destroyed+=(_,_)=>frames.Remove(frame);
                frame.NavigationCompleted+=async (_,_)=>await Poke(frame);
            }
            async void OnNavigated(object? _,CoreWebView2NavigationCompletedEventArgs e){
                if(PlayerPageLink.StopForHttp(e.HttpStatusCode) is {} stop){done.TrySetException(stop);return;}
                try{await core.ExecuteScriptAsync(playVideo);}catch(Exception){/* The page may already have moved on. */}
            }
            if(debug!=null){
                Directory.CreateDirectory(debug);
            }
            const string capture="""(()=>{if(window.__xujiCapture)return;window.__xujiCapture=true;const send=(kind,url,method,body)=>{try{if(!url||(body&&body.length>4194304))return;window.chrome&&window.chrome.webview&&window.chrome.webview.postMessage(JSON.stringify({kind,url,method:(method||'GET').toUpperCase(),body:body||null}));}catch(e){}};const methods=new WeakMap();const originalFetch=window.fetch;if(originalFetch){window.fetch=function(input,init){const method=String((init&&init.method)||(input&&input.method)||'GET').toUpperCase();return originalFetch.apply(this,arguments).then(response=>{methods.set(response,method);return response;});};}const text=Response.prototype.text;Response.prototype.text=function(){return text.call(this).then(value=>{if(value.trim().startsWith('#EXTM3U'))send('playlist',this.url,methods.get(this)||'GET',value);return value;});};const open=XMLHttpRequest.prototype.open;XMLHttpRequest.prototype.open=function(...args){this.addEventListener('load',()=>{try{const value=this.responseText;if(value.trim().startsWith('#EXTM3U'))send('playlist',this.responseURL||args[1],args[0],value);}catch(e){}});return open.apply(this,args);};const scan=()=>{for(const video of document.querySelectorAll('video')){const src=video.currentSrc||video.src;if(src&&src.startsWith('https://'))send('video',src,'GET',null);for(const source of video.querySelectorAll('source')){const value=source.src;if(value&&value.startsWith('https://'))send('video',value,'GET',null);}}};if(document.readyState==='loading')document.addEventListener('DOMContentLoaded',scan);else scan();new MutationObserver(scan).observe(document.documentElement,{childList:true,subtree:true,attributes:true,attributeFilter:['src']});})();""";
            await core.AddScriptToExecuteOnDocumentCreatedAsync(capture);
            core.WebMessageReceived+=OnMessage;
            core.WebResourceRequested+=OnRequest;
            core.WebResourceResponseReceived+=OnResponse;
            core.FrameCreated+=OnFrameCreated;
            core.NavigationCompleted+=OnNavigated;
            using var cancel=token.Register(()=>done.TrySetCanceled(token));
            try{
                core.Navigate(request.Page.AbsoluteUri);
                long nextPlay=2000;
                long nextHop=4000;
                while(!done.Task.IsCompleted){
                    var waited=await Task.WhenAny(done.Task,Task.Delay(500,token));
                    if(waited==done.Task)break;
                    token.ThrowIfCancellationRequested();
                    if(Environment.TickCount64-started>=nextPlay){
                        nextPlay+=3000;
                        foreach(var frame in frames.ToArray())_ = Poke(frame);
                        try{await core.ExecuteScriptAsync(playVideo).WaitAsync(TimeSpan.FromSeconds(1),token);}
                        catch(Exception e)when(e is TimeoutException or InvalidOperationException or System.Runtime.InteropServices.COMException){}
                    }
                    if(!hopped&&Environment.TickCount64-started>=nextHop){
                        hopped=true;
                        try{
                            var raw=await core.ExecuteScriptAsync("document.documentElement.outerHTML").WaitAsync(TimeSpan.FromSeconds(2),token);
                            var html=System.Text.Json.JsonSerializer.Deserialize<string>(raw)??"";
                            if(PlayerPageLink.Challenge(html))throw new InvalidDataException("播放页要求站点验证，已停止接收。");
                            pageChecked=!string.IsNullOrWhiteSpace(html);
                            if(PlayerPageLink.TryFallback(request,html,direct,out var next)){
                                if(!PlaybackLineBlocklist.NavigationAllowed(request.Page,next))
                                    throw new InvalidDataException("播放页尝试切换到其他线路或分集。");
                                if(debug!=null)debugLog.Add("PLAYER fallback "+ResourceLabel(next));
                                currentPage=next;frames.Clear();pageChecked=false;unsupportedAt=null;
                                core.Navigate(next.AbsoluteUri);
                                continue;
                            }
                        }catch(Exception e)when(e is TimeoutException or InvalidOperationException or System.Runtime.InteropServices.COMException or System.Text.Json.JsonException){}
                    }
                    if(done.Task.IsCompleted)break;
                    if(PlayerPageLink.EndUnsupported(request,unsupportedAt,Environment.TickCount64,pageChecked,direct))break;
                    if(direct!=null&&Environment.TickCount64-started>=12000){
                        var documents=new List<Func<string,Task<string>>>{core.ExecuteScriptAsync};
                        foreach(var frame in frames.ToArray())documents.Add(frame.ExecuteScriptAsync);
                        var timed=await ReadPlayerTiming(direct,documents,token);
                        if(debug!=null&&timed.PlayerSeconds is double duration)
                            debugLog.Add($"播放器时长 {duration:F3} 秒 · 已确认 206 完整资源长度");
                        done.TrySetResult(timed);break;
                    }
                    if(Environment.TickCount64-started>=seconds*1000L)break;
                }
                if(!done.Task.IsCompleted&&failures.Count>0)
                    throw new InvalidOperationException("未获取播放地址，"+string.Join("、",failures.Order()));
                if(!done.Task.IsCompleted)
                    throw PlayerPageLink.NoMedia(seconds);
                var result=await done.Task;
                PlaybackLineBlocklist.CheckCapture(request.Page,result);
                if(debug!=null)await File.WriteAllTextAsync(Path.Combine(debug,traceName+".result.txt"),ResourceLabel(result.Url),token);
                return result;
            }finally{
                if(debug!=null)await File.WriteAllTextAsync(Path.Combine(debug,traceName+".resources.txt"),string.Join("\n",debugLog));
                core.WebMessageReceived-=OnMessage;
                core.WebResourceRequested-=OnRequest;
                core.WebResourceResponseReceived-=OnResponse;
                core.FrameCreated-=OnFrameCreated;
                core.NavigationCompleted-=OnNavigated;
            }
        }finally{
            if(controller?.CoreWebView2 is {} playCore){
                try{await ExportCookiesAsync(playCore,currentPage,request.Page);}
                catch(Exception){/* Cookie export is optional state. */}
            }
            controller?.Close();
            window.Close();
        }
    }
}






