using System.Windows;
using System.Windows.Controls;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Xuji.Core;

namespace Xuji.Desktop;

// Shown only when a site demands a human check. The user passes it; the engine keeps
// the site's own pass state in the local profile for later page loads.
public sealed class SiteVerifyWindow:Window {
    internal string? PageBody{get;private set;}
    internal static Button ArrangeSiteWindow(Window shell,string name,FrameworkElement viewport,bool readSearch){
        shell.Title=readSearch?"验证与搜索 · "+name:"站点验证 · "+name+" · 通过后关闭窗口";
        shell.Width=1100;shell.Height=780;shell.MinWidth=420;shell.MinHeight=340;
        shell.WindowStartupLocation=WindowStartupLocation.CenterOwner;
        var accept=new Button{Content="完成验证并读取当前搜索结果",IsEnabled=false,Padding=new Thickness(10)};
        if(readSearch){
            DockPanel.SetDock(accept,Dock.Top);
            shell.Content=new DockPanel{Children={accept,viewport}};
        }else shell.Content=viewport;
        return accept;
    }
    public SiteVerifyWindow(string name,Uri url,bool readSearch=false,bool json=false){
        var web=new WebView2();
        var accept=ArrangeSiteWindow(this,name,web,readSearch);
        if(readSearch){
            accept.Click+=async (_,_)=>{
                accept.IsEnabled=false;
                try{
                    if(web.Source!=url)throw new InvalidOperationException("请先回到本次搜索地址。");
                    var raw=await web.CoreWebView2.ExecuteScriptAsync(json?"document.body.innerText":"document.documentElement.outerHTML");
                    if(!IsVisible||web.Source!=url)return;
                    var body=JsonSerializer.Deserialize<string>(raw);
                    if(string.IsNullOrWhiteSpace(body)||body.Length>4194304)throw new InvalidOperationException("返回页面为空或过大。");
                    PageBody=body;DialogResult=true;
                }catch(Exception ex){if(IsVisible)MessageBox.Show(this,ex.Message);}
                finally{accept.IsEnabled=true;}
            };
        }
        Closed+=async (_,_)=>{
            try{if(web.CoreWebView2!=null)await WebViewPlayResolver.ExportCookiesAsync(web.CoreWebView2,url);}
            catch(Exception){/* The verification page remains usable even if state cannot be exported. */}
            web.Dispose();
        };
        Loaded+=async (_,_)=>{
            try{
                MediaEngine.RejectLinks(WebViewPlayResolver.Profile);
                var environment=await CoreWebView2Environment.CreateAsync(null,WebViewPlayResolver.Profile);
                await web.EnsureCoreWebView2Async(environment);
                web.CoreWebView2.Settings.AreDevToolsEnabled=false;
                web.CoreWebView2.NewWindowRequested+=(_,e)=>e.Handled=true;
                web.CoreWebView2.NavigationCompleted+=(_,e)=>accept.IsEnabled=e.IsSuccess&&web.Source==url;
                web.CoreWebView2.Navigate(url.AbsoluteUri);
            }catch(Exception ex){
                MessageBox.Show(this,"无法启动内置浏览器："+ex.Message,"站点验证",MessageBoxButton.OK,MessageBoxImage.Warning);
                Close();
            }
        };
    }
}
