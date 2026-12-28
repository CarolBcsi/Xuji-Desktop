using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Xuji.Core;
namespace Xuji.Desktop;

public sealed class FeedPauseWindow:Window {
    readonly DataGrid grid=new(){IsReadOnly=true,AutoGenerateColumns=false,CanUserAddRows=false,HeadersVisibility=DataGridHeadersVisibility.Column};
    readonly CheckBox processed=new(){Content="已完成人工核对，仅允许原请求在另行授权后复核一次",Margin=new Thickness(6)};
    readonly Button refresh=new(){Content="刷新状态",Margin=new Thickness(5)};
    readonly Button approve=new(){Content="确认已处理",Margin=new Thickness(5)};
    readonly TextBlock status=new(){Margin=new Thickness(6),TextWrapping=TextWrapping.Wrap};
    bool busy;
    long generation;
    bool active;
    Dictionary<string,string> providers=[];
    string Provider(string id)=>SourceWorkspace.Friendly(providers.GetValueOrDefault(id,id));
    public FeedPauseWindow(){
        Title="分站暂停 · 订阅与详情";Width=900;Height=540;MinWidth=620;MinHeight=375;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        var root=new DockPanel{Margin=new Thickness(12)};
        var head=new TextBlock{Text="冷却到期后，先在站点按要求完成人工处理，再刷新并选择对应行。此处不登录、不联网，不会自动恢复。只有同一来源、番季和地址在单独授权下返回完整有效内容，才可恢复。停止队列后须再次确认。",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(6,4,6,12)};
        DockPanel.SetDock(head,Dock.Top);root.Children.Add(head);
        var footer=new StackPanel();
        footer.Children.Add(status);footer.Children.Add(processed);
        footer.Children.Add(new WrapPanel{Children={refresh,approve}});
        DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);
        foreach(var (title,path,width) in new[]{("来源","Source",1d),("站点","Host",1.4),("原因","Reason",2),("最早复核（本地）","Deadline",2)}){
            var style=new Style(typeof(TextBlock));
            style.Setters.Add(new Setter(TextBlock.TextWrappingProperty,TextWrapping.Wrap));
            style.Setters.Add(new Setter(TextBlock.MarginProperty,new Thickness(4)));
            var binding=new Binding(path){Mode=BindingMode.OneWay};
            if(path=="Source"){
                binding.Converter=new SourceUi.Display<string>(Provider);
                style.Setters.Add(new Setter(ToolTipProperty,new Binding(path)));
            }
            grid.Columns.Add(new DataGridTextColumn{Header=title,Binding=binding,Width=new DataGridLength(width,DataGridLengthUnitType.Star),ElementStyle=style});
        }
        grid.SelectionMode=DataGridSelectionMode.Single;
        root.Children.Add(grid);Content=root;
        grid.SelectionChanged+=(_,_)=>{processed.IsChecked=false;Controls();};
        processed.Checked+=(_,_)=>Controls();processed.Unchecked+=(_,_)=>Controls();
        refresh.Click+=async (_,_)=>await LoadNotices();
        approve.Click+=async (_,_)=>{if(approve.IsEnabled&&grid.SelectedItem is FeedPause p)await LoadNotices(p);};
        Loaded+=async (_,_)=>await LoadNotices();
        Controls();
    }
    void Controls(){
        refresh.IsEnabled=grid.IsEnabled=!busy;
        var row=grid.SelectedItem as FeedPause;
        var now=DateTimeOffset.UtcNow;
        processed.IsEnabled=!busy&&active&&row!=null&&row.Until<=now&&row.ReviewedGeneration!=generation;
        approve.IsEnabled=processed.IsEnabled&&processed.IsChecked==true;
        if(!busy&&row!=null)status.Text=$"{Provider(row.Source)} · {row.State(now,generation)} · {row.Reason}"+(active?"":" · 当前停机，不能确认。");
    }
    async Task LoadNotices(FeedPause? reviewed=null){
        if(busy)return;
        busy=true;processed.IsChecked=false;grid.ItemsSource=null;Controls();
        try{
            var snapshot=await Task.Run(()=>{
                using var db=new Store(RuntimePaths.Database);
                if(reviewed!=null)db.ReviewFeedPause(reviewed);
                var rows=db.FeedPauses();
                return (Rows:rows,Run:db.Control(),Providers:rows.Count==0?new Dictionary<string,string>():
                    db.SourceProviders().ToDictionary(p=>p.Id,p=>p.Name));
            });
            providers=snapshot.Providers;
            active=snapshot.Run.Intent=="simulation";generation=snapshot.Run.Generation;
            grid.ItemsSource=snapshot.Rows;
            status.Text=reviewed!=null?"已确认处理。本站仍暂停，尚未联网。":snapshot.Rows.Count==0?"暂无分站暂停记录。":$"共 {snapshot.Rows.Count} 个暂停站点，请选中查看复核状态。";
        }catch(Exception ex){status.Text="未完成，请刷新。"+ex.Message;}
        finally{busy=false;Controls();}
    }
}

