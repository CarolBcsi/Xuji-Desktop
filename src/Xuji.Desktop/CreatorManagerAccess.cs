using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Wpf;
using Xuji.Core;

namespace Xuji.Desktop;

internal enum ManagerAccess { Unknown, NeedsLogin, WrongAccount, Confirmed }

internal sealed partial class ArchiveRemovalWindow {
    internal static bool ManagerUrl(Uri? url)=>url is {IsAbsoluteUri:true,Scheme:"https",IsDefaultPort:true,UserInfo:""}
        &&(url.Host=="bilibili.com"||url.Host.EndsWith(".bilibili.com",StringComparison.Ordinal));
    internal static bool IsManager(Uri? url)=>ManagerUrl(url)&&url!.GetLeftPart(UriPartial.Path)==Page;
    internal static ManagerAccess ManagerResult(string? result)=>result switch{
        "same"=>ManagerAccess.Confirmed,"different"=>ManagerAccess.WrongAccount,
        "signedOut"=>ManagerAccess.NeedsLogin,_=>ManagerAccess.Unknown
    };
    internal static string ManagerNotice(ManagerAccess state)=>state switch{
        ManagerAccess.Confirmed=>"已核实当前投稿账号。删除前仍会核对每条稿件和平台状态。",
        ManagerAccess.NeedsLogin=>"投稿账号已连接。创作中心需要本人登录，请在下方完成，返回后自动核对。",
        ManagerAccess.WrongAccount=>"创作中心与投稿账号不同。已停止操作，请切换到相同账号。",
        _=>"暂时无法确认管理权限。可返回重试，未发送删除请求。"
    };
    static string ManagerFolder(long uid)=>Path.Combine(SavedRoot,uid.ToString(CultureInfo.InvariantCulture));

    // A marker is only a UI hint. It never grants permission for a write.
    internal static void SaveManagerCheck(long uid,ManagerAccess result,bool persistent){
        if(!persistent||uid is <=0 or >9007199254740991||result==ManagerAccess.Unknown||
           !CreatorProfile.Exists||CreatorProfile.Paused)return;
        string file=Path.Combine(ManagerFolder(uid),ManagerConfirmation);
        MediaEngine.RejectLinks(file);
        if(result!=ManagerAccess.Confirmed){if(File.Exists(file))File.Delete(file);return;}
        if(!Directory.Exists(ManagerFolder(uid)))return;
        if(!File.Exists(file))using(File.Create(file)){}
        else File.SetLastWriteTimeUtc(file,DateTime.UtcNow);
    }

    // The official page answers only whether its current account matches this workspace.
    // The user signs in on the platform. No cookies or tokens cross login contexts.
    internal static string ManagerProbeScript(long uid,string key){
        if(uid is <=0 or >9007199254740991||!Guid.TryParseExact(key,"N",out _))throw new InvalidDataException("无效的管理账号或核对编号。");
        return $$$"""
            (()=>{
              if(location.origin!=='https://member.bilibili.com'||location.pathname!=='/platform/upload-manager/article')return 'unknown';
              const key='xuji_manager_{{{key}}}';
              const old=window[key];
              if(old!==undefined){
                if(old!=='wait')delete window[key];
                return old;
              }
              window[key]='wait';
              fetch('https://api.bilibili.com/x/web-interface/nav',{credentials:'include',cache:'no-store',redirect:'error'})
                .then(r=>r.ok?r.json():null).then(r=>{
                  const matched=r?.code===0&&r?.data?.isLogin===true&&Number.isSafeInteger(r.data.mid)&&r.data.mid>0;
                  window[key]=matched?(r.data.mid==={{{uid}}}?'same':'different'):
                    (r?.code===-101||r?.code===0&&r?.data?.isLogin===false?'signedOut':'unknown');
                }).catch(()=>window[key]='unknown');
              return 'wait';
            })()
            """;
    }

    // All interactive management surfaces use this same authorization check.
    sealed class ManagerVerifier(WebView2 view,long uid,bool persistent,Func<bool> alive,Action<ManagerAccess> report){
        int generation;
        bool checking;
        bool onManager;
        public bool Verified {get;private set;}
        public void Attach(){
            var core=view.CoreWebView2;
            core.NewWindowRequested+=(_,e)=>e.Handled=true;
            core.NavigationStarting+=(_,e)=>{
                if(!Uri.TryCreate(e.Uri,UriKind.Absolute,out var address)||!ManagerUrl(address)){
                    e.Cancel=true;return;
                }
                Invalidate();
            };
            core.SourceChanged+=(_,e)=>{
                if(!alive()||e.IsNewDocument)return;
                bool here=IsManager(view.Source);
                if(here==onManager)return;
                if(!here)Invalidate();else _=CheckAsync(false);
            };
            core.NavigationCompleted+=(_,e)=>{
                if(!alive())return;
                if(e.IsSuccess)_=CheckAsync(false);
                else report(ManagerAccess.Unknown);
            };
            core.Navigate(Page);
        }

        void Invalidate(){
            generation++;checking=false;Verified=false;onManager=false;
        }

        public async Task CheckAsync(bool explicitCheck){
            if(!alive()||checking)return;
            int current=++generation;
            bool Current()=>alive()&&generation==current;
            checking=true;Verified=false;
            try{
                onManager=IsManager(view.Source);
                if(!onManager){
                    if(explicitCheck){view.CoreWebView2.Navigate(Page);return;}
                    bool login=ManagerUrl(view.Source)&&view.Source!.Host=="passport.bilibili.com"
                        &&view.Source.AbsolutePath.Contains("login",StringComparison.OrdinalIgnoreCase);
                    var state=login?ManagerAccess.NeedsLogin:ManagerAccess.Unknown;
                    SaveManagerCheck(uid,state,persistent);
                    report(state);return;
                }
                string script=ManagerProbeScript(uid,Guid.NewGuid().ToString("N"));
                for(int n=0;n<32&&Current();n++){
                    string raw=await view.ExecuteScriptAsync(script).WaitAsync(TimeSpan.FromSeconds(5));
                    if(!Current()||!IsManager(view.Source))return;
                    var value=JsonSerializer.Deserialize<string>(raw);
                    if(value=="wait"){await Task.Delay(180);continue;}
                    var result=ManagerResult(value);
                    SaveManagerCheck(uid,result,persistent);
                    Verified=result==ManagerAccess.Confirmed;
                    report(result);return;
                }
                if(Current())report(ManagerAccess.Unknown);
            }catch(Exception e)when(e is not OutOfMemoryException){
                if(Current())report(ManagerAccess.Unknown);
            }finally{if(Current())checking=false;}
        }
    }

    internal static async Task<bool> LoginManagerAsync(CreatorWorkspace owner,long uid,CancellationToken ct){
        if(uid is <=0 or >9007199254740991||!owner.IsLoaded||!CreatorProfile.Exists||CreatorProfile.Paused)return false;
        string folder=ManagerFolder(uid);
        MediaEngine.RejectLinks(folder);
        using var view=new WebView2{CreationProperties=ManagerBrowser(folder)};
        var done=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var tip=CreatorVisual.Text("正在核对当前账号的稿件管理权限…",CreatorVisual.Muted,13);
        tip.TextWrapping=TextWrapping.Wrap;tip.Margin=new Thickness(4,3,4,5);
        var check=new Button{Name="ManagerRecheck",Content="返回稿件管理并核对",Padding=new Thickness(10,5,10,5),Margin=new Thickness(5),IsEnabled=false};
        var back=new Button{Name="ManagerBack",Content="返回",Margin=new Thickness(5),Padding=new Thickness(10,5,10,5)};
        back.Click+=(_,_)=>done.TrySetResult(false);
        var actions=new WrapPanel{Children={check,back}};
        var top=new DockPanel();DockPanel.SetDock(actions,Dock.Right);top.Children.Add(actions);
        top.Children.Add(CreatorVisual.Heading("\uE77B","稿件管理授权"));
        var header=CreatorVisual.Card(new StackPanel{Children={top,tip}},8);DockPanel.SetDock(header,Dock.Top);
        var host=new DockPanel{Children={header,view}};
        using var cancel=ct.Register(()=>done.TrySetCanceled(ct));
        bool Alive()=>!done.Task.IsCompleted&&!ct.IsCancellationRequested&&owner.IsLoaded;
        return await owner.InlineAsync(host,async ()=>{
            await view.EnsureCoreWebView2Async().WaitAsync(ct);
            if(!Alive())return false;
            var verifier=new ManagerVerifier(view,uid,true,Alive,state=>{
                tip.Text=ManagerNotice(state);check.IsEnabled=true;
                if(state==ManagerAccess.Confirmed&&!CreatorProfile.Paused&&HasManagerProfile(uid))
                    done.TrySetResult(true);
            });
            check.Click+=async(_,_)=>{if(Alive())await verifier.CheckAsync(true);};
            verifier.Attach();
            return await done.Task;
        },ct);
    }
}
