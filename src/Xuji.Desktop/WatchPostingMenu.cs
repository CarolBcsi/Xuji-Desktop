using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class BangumiWatchPanel {
    readonly CreatorWorkspace? attachedStudio;
    readonly Func<string,bool>? confirmPostingMode;
    CreatorWorkspace? observedStudio;
    bool ConfirmPosting(string prompt)=>confirmPostingMode?.Invoke(prompt)??
        CreatorWorkspace.ConfirmSeriesChange(Window.GetWindow(this),prompt);

    void ObservePostingModes(CreatorWorkspace? studio){
        if(ReferenceEquals(studio,observedStudio))return;
        if(observedStudio!=null){
            observedStudio.IdentityChanged-=AccountChanged;
            observedStudio.PostingModesChanged-=PostingChanged;
        }
        observedStudio=studio;
        if(studio==null)return;
        studio.IdentityChanged+=AccountChanged;
        studio.PostingModesChanged+=PostingChanged;
    }
    void AccountChanged(NativeIdentity? _)=>PostingChanged();
    void PostingChanged(){
        if(IsLoaded&&!changingSeries)Reload();
    }
    FrameworkElementFactory PostingCell(FrameworkElementFactory toggle){
        var row=new FrameworkElementFactory(typeof(StackPanel));
        row.SetValue(StackPanel.OrientationProperty,Orientation.Horizontal);
        row.SetValue(HorizontalAlignmentProperty,HorizontalAlignment.Center);
        row.SetValue(VerticalAlignmentProperty,VerticalAlignment.Center);
        row.AppendChild(toggle);
        var button=new FrameworkElementFactory(typeof(Button),"WatchPostingMode");
        button.SetValue(WidthProperty,60d);
        button.SetValue(HeightProperty,28d);
        button.SetValue(Control.PaddingProperty,new Thickness(2,0,2,1));
        button.SetValue(Control.FontSizeProperty,12d);
        button.SetBinding(Button.ContentProperty,new Binding(nameof(Row.ModeButton)));
        button.SetBinding(ToolTipProperty,new Binding(nameof(Row.SplitDetail)));
        button.SetBinding(AutomationProperties.NameProperty,new Binding(nameof(Row.Name)){StringFormat="{0} 投稿方式"});
        button.SetValue(MarginProperty,new Thickness(0));
        if(!SystemParameters.HighContrast)button.SetResourceReference(StyleProperty,"Workspace.PostingChoice");
        button.AddHandler(Button.ClickEvent,new RoutedEventHandler((sender,_)=>{
            if(sender is Button {DataContext:Row selected} target)OpenPostingMenu(target,selected);
        }));
        row.AppendChild(button);
        return row;
    }
    void OpenPostingMenu(Button button,Row row){
        if(changingSeries){status.Text="正在核对上一项设置，请稍候。";return;}
        var pane=WatchStudio();
        if((pane?.CurrentUid??0)!=row.Uid){Reload();status.Text="投稿账号已变化，请重新选择。";return;}
        var menu=new ContextMenu{Placement=PlacementMode.Bottom,PlacementTarget=button,VerticalOffset=3};
        if(!SystemParameters.HighContrast&&button.TryFindResource("Workspace.PostingMenu") is Style theme){
            menu.Resources["Workspace.Teal"]=button.TryFindResource("Workspace.Teal")??SourceUi.Accent;
            menu.Style=theme;
        }
        var canEnable=row.CanUpload&&row.Download&&row.Item.Subject>0&&row.Uid>0&&!row.Conflict;
        void Choice(string key,string caption,bool? split,bool selected){
            var choice=new MenuItem{Name="Posting"+key,Header=caption,IsCheckable=true,IsChecked=selected,
                IsEnabled=!selected&&(split==null?row.Upload:canEnable)};
            if(split==true){
                choice.ToolTip="适用于当前可投集和未来新集。"+EpisodeSplitEditor.SeriesRule+"可在“分 P 设置”自定。";
                ToolTipService.SetShowOnDisabled(choice,true);
            }
            choice.Click+=async(_,_)=>{
                menu.IsOpen=false;
                if(choice.IsEnabled)await SelectPostingMode(row,pane,split);
            };
            menu.Items.Add(choice);
        }
        Choice("Off","已关闭",null,!row.Upload);
        Choice("Normal","普通投稿",false,row.SplitLabel=="普通");
        Choice("Split","分 P 投稿",true,row.SplitLabel=="分 P");
        menu.Items.Add(new Separator());
        if(!canEnable){
            var text=row.Uid<=0?"请先登录投稿账号":row.Conflict?"请核对合集绑定":
                !row.Download?"请先开启追踪和下载":row.Item.Subject<=0?"请先关联 Bangumi":"投稿受限，请核对权限";
            menu.Items.Add(new MenuItem{Header=text,IsEnabled=false});
        }else{
            var settings=new MenuItem{Name="PostingOptions",Header="分 P 设置…"};
            settings.Click+=(_,_)=>{
                menu.IsOpen=false;
                Run(db=>{
                    if(!ReferenceEquals(pane,WatchStudio())||pane?.CurrentUid!=row.Uid)
                        throw new InvalidOperationException("账号有变化，请重新核对。");
                    new SeriesSplitWindow(pane!,row.Item.Show,allowEnable:true){Owner=Window.GetWindow(this)}.ShowDialog();
                    Refresh(db);
                });
            };
            menu.Items.Add(settings);
        }
        if(!SystemParameters.HighContrast&&button.TryFindResource("Workspace.PostingOption") is Style option)
            foreach(var entry in menu.Items.OfType<MenuItem>())entry.Style=option;
        button.ContextMenu=menu;
        menu.Closed+=(_,_)=>{if(ReferenceEquals(button.ContextMenu,menu))button.ContextMenu=null;};
        menu.IsOpen=true;
    }
    async Task SelectPostingMode(Row row,CreatorWorkspace? pane,bool? split){
        if(changingSeries)return;
        changingSeries=true;
        try{
            if(!ReferenceEquals(pane,WatchStudio())||(pane?.CurrentUid??0)!=row.Uid||
               !table.Items.Contains(row))throw new InvalidOperationException("账号或名单已变化，请重新选择。");
            if(split==null){
                using var db=new Store(RuntimePaths.Database);
                db.SetWatchPermission(row.Item,"upload",false);
                UpdateCreatorAudit();
                status.Text=$"《{row.Name}》已关闭投稿，保留分 P 预设。";
            }else{
                if(pane==null||row.Uid<=0)throw new InvalidOperationException("请先登录投稿账号。");
                status.Text="正在核对投稿方式…";
                status.Text=await pane.ChangeWatchPosting(row.Item,split.Value,ConfirmPosting,
                    expectedCollection:row.Collection,expectedSetting:row.Setting);
            }
        }catch(Exception ex)when(ex is not OutOfMemoryException){status.Text=ex.Message;}
        finally{changingSeries=false;Reload();}
    }
}
