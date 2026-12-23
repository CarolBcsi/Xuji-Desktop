using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Xuji.Core;
namespace Xuji.Desktop;

// Local-only; the controls own plain strings. No navigation, embedded document or script.
public sealed class CreatorPreview : Window {
    readonly TextBlock info=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(12)};
    readonly Button compare=new(){Content="重新核对当前表单",Margin=new Thickness(8),Padding=new Thickness(12,6,12,6)};
    readonly Dictionary<string,TextBox> fields=new(StringComparer.Ordinal);
    readonly PostDraft draft;
    readonly CancellationTokenSource lifetime;
    readonly CancellationToken token;
    readonly CancellationTokenRegistration registration;
    bool closed;
    public Task<string[]>? InitialCheck{get;private set;}
    public CreatorPreview(PostDraft draft):this(draft,CancellationToken.None){}
    public CreatorPreview(PostDraft draft,CancellationToken cancellation){
        CreatorVisual.WindowStyle(this);
        if(draft==null||!Store.IsSafeDraft(draft))throw new InvalidDataException("草稿未通过安全核对，不能打开预览。");
        this.draft=draft with{Cover="",Rights=false};
        lifetime=MediaWorkScope.Link(cancellation);
        token=lifetime.Token;
        Title="表单核对 · 本机演练";Width=760;Height=650;MinWidth=460;MinHeight=390;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        var panel=new DockPanel();
        var help=new TextBlock{Text="仅核对本机草稿。修改字段后可再次核对，不会改变原草稿或发起投稿。请勿填写登录资料。",
            TextWrapping=TextWrapping.Wrap,Margin=new Thickness(12),FontWeight=FontWeights.SemiBold};
        DockPanel.SetDock(help,Dock.Top);panel.Children.Add(help);
        DockPanel.SetDock(compare,Dock.Bottom);panel.Children.Add(compare);
        DockPanel.SetDock(info,Dock.Bottom);panel.Children.Add(info);
        var form=new StackPanel{Margin=new Thickness(12,0,12,0)};
        foreach(var (name,value) in PreviewBoundary.Fields(this.draft)){
            bool multiline=name=="简介";
            var box=new TextBox{
                Text=multiline?value:SingleLine(value),MaxLength=5000,AcceptsReturn=multiline,
                TextWrapping=multiline?TextWrapping.Wrap:TextWrapping.NoWrap,Padding=new Thickness(6),
                MaxLines=multiline?6:1,MinLines=multiline?3:1,VerticalScrollBarVisibility=ScrollBarVisibility.Auto
            };
            box.TextChanged+=(_,_)=>info.Text="表单已修改，请重新核对。";
            fields.Add(name,box);
            var row=new DockPanel{Margin=new Thickness(0,4,0,4)};
            row.Children.Add(new Label{Content=name,Target=box,Width=94});
            row.Children.Add(box);form.Children.Add(row);
        }
        panel.Children.Add(new ScrollViewer{Content=form,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        Content=panel;
        Loaded+=async (_,_)=>{
            if(InitialCheck!=null||closed)return;
            try{InitialCheck=Start();await InitialCheck;}
            catch(OperationCanceledException){}
            catch(Exception){if(!closed)info.Text="无法核对本机草稿，请关闭后重新预检。";}
        };
        compare.Click+=async (_,_)=>{
            try{await ReadBack();}
            catch(OperationCanceledException){}
            catch(Exception){if(!closed)info.Text="无法安全核对表单，已拒绝异常内容。请检查字段。";}
        };
        Closed+=(_,_)=>{
            closed=true;compare.IsEnabled=false;
            registration.Dispose();lifetime.Cancel();lifetime.Dispose();
        };
        registration=token.Register(RequestClose);
    }
    static string SingleLine(string value)=>value.Replace("\r","").Replace("\n","");
    void RequestClose(){
        if(!Dispatcher.HasShutdownStarted)Dispatcher.InvokeAsync(()=>{if(!closed)Close();});
    }
    async Task<string[]> Start(){
        await System.Windows.Threading.Dispatcher.Yield(DispatcherPriority.Loaded);
        return await ReadBack();
    }
    public Task<string[]> ReadBack(){
        Dispatcher.VerifyAccess();
        token.ThrowIfCancellationRequested();
        var text=JsonSerializer.Serialize(fields.Select(x=>new[]{x.Key,x.Key=="简介"?x.Value.Text:SingleLine(x.Value.Text)}));
        var differences=PreviewBoundary.Compare(draft,text);
        token.ThrowIfCancellationRequested();
        info.Text=differences.Length>0?"与草稿不符："+string.Join("、",differences):"本次回读与草稿一致（9 个文本字段）。不代表预检通过或平台受理。";
        return Task.FromResult(differences);
    }
}
