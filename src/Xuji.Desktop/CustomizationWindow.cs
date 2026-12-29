using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using Xuji.Core;

namespace Xuji.Desktop;

public partial class MainWindow {
    void CustomizeStudio(object sender,RoutedEventArgs e){
        try{new CustomizationWindow(this).ShowDialog();}
        catch(Exception ex)when(ex is not OutOfMemoryException){MessageBox.Show(this,ex.Message,"自定义设置");}
    }
    void ReviewFromMedia(object sender,RoutedEventArgs e)=>EnsureCreator().OpenMosaicReview();
    internal void ShowCustomSettings()=>CustomizeStudio(this,new RoutedEventArgs());
    internal void EditEndings(Window host){
        AutoTailOverview.Edit(host);
        ShowMediaLocations();
    }
    internal void CustomTool(string key){
        switch(key){
            case "collectionCovers":
                NavigatePage("B站投稿与扫码登录");
                EnsureCreator().OpenCollectionCovers();break;
            case "ordering":case "preferences":
                NavigatePage("B站投稿与扫码登录");
                EnsureCreator().ShowQueueTool(key=="ordering");break;
            case "parts":new SeriesSplitWindow(EnsureCreator(),null,true){Owner=this}.ShowDialog();break;
            case "preview":EnsureCreator().OpenMosaicReview();break;
            case "storage":EnsureCreator().OpenStorage();break;
            case "sources":ShowSources();((SourceWorkspace)SourceHost.Content).ShowSourceOrder();break;
            case "library":ShowWatchLibrary();break;
            case "style":Appearance(this,new RoutedEventArgs());break;
            default:NavigatePage(key);break;
        }
    }
    internal void SaveCustomPriority(PostingPreferences before,PostingPreferences selected){
        using var store=new Store(RuntimePaths.Database);
        if(store.GetPostingPreferences()!=before)throw new InvalidOperationException("默认偏好已更新，请重新打开设置。");
        var pane=StudioHost.Content as CreatorWorkspace;
        if(PreparingFlow||pane?.CanApplyOrder==false)throw new InvalidOperationException("当前流程正在使用原方案。可先保存命名方案，流程空闲时再应用。");
        var dispatch=store.SetPostingPreferences(selected);
        SyncPostingPriority(dispatch);
        pane?.LoadCustomOrder(selected);
    }
}

public sealed partial class CreatorWorkspace {
    internal void ShowQueueTool(bool order){
        OpenPostPage(0);
        if(closed||tabs.SelectedIndex!=0)return;
        if(order)queue.OpenOrdering();else queue.FocusPreferences();
    }
    internal bool CanApplyOrder=>!closed&&slot==null&&!controlling&&!waitingForFlow&&running==null&&queue.ReadyForDefaults;
    internal void LoadCustomOrder(PostingPreferences preferences)=>queue.LoadCustomOrder(preferences);
}
public sealed partial class AutoQueuePanel {
    internal bool ReadyForDefaults=>!closed&&!ConfigurationLocked&&ranking==null&&Scope==null;
    internal void LoadCustomOrder(PostingPreferences preferences){
        applyingPriority=true;
        try{
            saved=preferences;
            ChoosePriority(preferences.Priority);
            episodeOrder.SelectedIndex=preferences.Ascending?1:0;
            coverMode.SelectedIndex=(int)preferences.Cover;
            ShowPreferenceState();
        }finally{applyingPriority=false;}
        if(started||directory!=null)_=Reload();
    }
}

internal sealed class CustomizationWindow:Window {
    readonly MainWindow shell;
    readonly StackPanel body=new();
    readonly TextBlock status=CreatorVisual.Text("");
    readonly TextBlock active=CreatorVisual.Text("",CreatorVisual.Accent,13,true);
    readonly TextBlock tails=CreatorVisual.Text("");
    readonly ComboBox savedList=Choice("OrderTemplates",205);
    readonly ComboBox order=Choice("OrderPriority",140,"常规顺序","缺口优先","补档优先");
    readonly ComboBox direction=Choice("WithinShow",164,"同番最新集优先","同番第 1 集优先");
    readonly ComboBox cover=Choice("CoverPreference",148,"封面细节优先","封面靠前","封面居中","封面靠后");
    readonly TextBox customName=new(){Name="PresetName",MinWidth=150,MaxLength=36,Padding=new(7,5,7,5),Margin=new(0,3,6,3)};
    readonly Dictionary<string,PostingPreferences> presets=new();
    readonly PriorityMode[] modes=[PriorityMode.Normal,PriorityMode.Gaps,PriorityMode.Repairs];
    readonly Button delete;
    PostingPreferences current;
    const string Default="当前默认";
    static ComboBox Choice(string name,int width,params string[] options){
        var box=new ComboBox{Name=name,Width=width,Padding=new(6,4,6,4),Margin=new(0,3,6,3),VerticalContentAlignment=VerticalAlignment.Center};
        foreach(string option in options)box.Items.Add(option);
        return box;
    }
    static Button Command(string name,string text,Action action){
        var button=new Button{Name=name,Content=text,Padding=new(11,6,11,6),Margin=new(0,3,6,3)};
        button.Click+=(_,_)=>action();
        return button;
    }
    static WrapPanel Line(params UIElement[] controls){
        var line=new WrapPanel{Margin=new(0,3,0,0)};
        foreach(var control in controls)line.Children.Add(control);
        return line;
    }
    void Group(string title,params UIElement[] rows){
        var panel=new StackPanel();
        panel.Children.Add(CreatorVisual.Text(title,CreatorVisual.Ink,16,true));
        foreach(var row in rows)panel.Children.Add(row);
        var card=CreatorVisual.Card(panel,13);card.Margin=new(0,0,0,9);
        body.Children.Add(card);
    }
    Button Link(string id,string title)=>Command("Custom_"+id,title,()=>{
        Close();
        shell.Dispatcher.InvokeAsync(()=>{
            try{shell.CustomTool(id);}
            catch(Exception ex)when(ex is not OutOfMemoryException){MessageBox.Show(shell,ex.Message,"打开设置");}
        });
    });
    public CustomizationWindow(MainWindow owner){
        shell=owner;Owner=owner;Name="CustomizationCenter";Title="自定义设置";
        CreatorVisual.WindowStyle(this);WindowStartupLocation=WindowStartupLocation.CenterOwner;
        Width=Math.Min(820,SystemParameters.WorkArea.Width);Height=Math.Min(790,SystemParameters.WorkArea.Height);
        MinWidth=490;MinHeight=370;
        using var store=new Store(RuntimePaths.Database);
        current=store.GetPostingPreferences();
        var close=Command("CloseCustom","完成",Close);close.IsCancel=true;
        var header=new DockPanel{Margin=new(0,0,0,10)};
        DockPanel.SetDock(close,Dock.Right);header.Children.Add(close);
        header.Children.Add(CreatorVisual.Text("自定义设置",CreatorVisual.Ink,22,true));
        var frame=new DockPanel{Margin=new(18,12,12,12)};
        DockPanel.SetDock(header,Dock.Top);frame.Children.Add(header);
        body.Margin=new(0,0,7,0);
        frame.Children.Add(new ScrollViewer{Content=body,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        Content=frame;
        tails.Text=AutoTailOverview.Summary(true);
        var tailButton=Command("CustomizeTails","更换加长视频 / 调整拼接顺序",()=>{
            shell.EditEndings(this);
            tails.Text=AutoTailOverview.Summary(true);
        });
        tailButton.Foreground=CreatorVisual.Accent;
        Group("片尾与分 P",tails,Line(tailButton,Link("parts","整部分 P 名单与逐 P 设置"),Link("preview","打码审阅与贴纸")),
            CreatorVisual.Text("普通稿使用快速版，审核加长依次用两档长版。分 P 默认不拼接，可按集、按 P 单独选片。"));
        var apply=Command("ApplyOrder","设为默认",()=>Try(()=>{
            var next=Selected();
            shell.SaveCustomPriority(current,next);current=next;ShowActive();
            Feedback("已更新默认顺序和封面偏好。手排记录仍保留，可在上传顺序中恢复自动排序。");
        }));
        var save=Command("SaveOrderPreset","保存命名方案",()=>Try(Save));
        delete=Command("RemoveOrderPreset","删除所选方案",()=>Try(Delete));
        var manual=Link("ordering","查看上传顺序 / 手动调整");
        manual.Foreground=CreatorVisual.Accent;
        AutomationProperties.SetName(customName,"自定义方案名");
        AutomationProperties.SetName(savedList,"已保存的排片方案");
        AutomationProperties.SetName(order,"投稿优先级");
        AutomationProperties.SetName(direction,"同番集号顺序");
        AutomationProperties.SetName(cover,"封面选帧");
        ShowActive();
        Group("排片顺序与封面",active,
            Line(savedList,manual,Link("preferences","查看当前排片偏好"),Link("collectionCovers","按合集选封面")),
            Line(order,direction,cover,apply),
            Line(CreatorVisual.Text("方案名  "),customName,save,delete),
            CreatorVisual.Text("可以先存多套方案。设为默认会同步主窗和投稿偏好。已移出、正在上传和待核稿件不会被重新加入。"),
            status);
        var inspections=Command("Custom_inspections","广告与字幕检查",()=>PlaybackInspectionWindow.ShowLatest(this));
        inspections.ToolTip=PlaybackInspectionWindow.Guide;
        Group("追番、来源与出片",Line(Link("library","追番与投稿模式"),inspections,Link("sources","来源顺序与屏蔽线路"),
            Link("剪辑与投稿工具","剪辑与素材"),Link("环境与路径","目录与工具"),Link("storage","空间管理")));
        Group("工作台",Line(Link("style","外观、启动页与常用页面"),Link("运行记录","运行记录")));
        savedList.SelectionChanged+=(_,_)=>Load();
        ReloadNames(store,Default);
        if(store.Control().Intent!="stopped"){apply.IsEnabled=false;Feedback("流程运行中，仍可保存命名方案。空闲后再设为默认。");}
    }
    void Try(Action action){
        try{action();}catch(Exception ex)when(ex is not OutOfMemoryException){Feedback(ex.Message,true);}
    }
    void Feedback(string text,bool error=false){status.Text=text;status.Foreground=error?CreatorVisual.Danger:CreatorVisual.Accent;}
    void ShowActive()=>active.Text="当前默认  ·  "+current.Description;
    PostingPreferences Selected()=>new(modes[order.SelectedIndex],direction.SelectedIndex==1,(PostingCoverMode)cover.SelectedIndex);
    void ReloadNames(Store store,string selection){
        presets.Clear();
        foreach(var p in store.PostingPresets())presets[p.Key]=p.Value;
        savedList.ItemsSource=new[]{Default}.Concat(presets.Keys).ToArray();
        savedList.SelectedItem=selection;
        Load();
    }
    void Load(){
        if(savedList.SelectedItem is not string name)return;
        var entry=presets.GetValueOrDefault(name)??current;
        customName.Text=name==Default?"":name;
        delete.IsEnabled=name!=Default;
        order.SelectedIndex=Array.IndexOf(modes,entry.Priority);
        direction.SelectedIndex=entry.Ascending?1:0;
        cover.SelectedIndex=(int)entry.Cover;
    }
    void Save(){
        string name=customName.Text.Trim();
        if(name.Length==0||name==Default)throw new ArgumentException("请给这套顺序起个名字，例如“完结番从头补”。");
        var value=Selected();
        if(presets.TryGetValue(name,out var old)&&old!=value&&
           MessageBox.Show(this,$"更新已有方案“{name}”的排序与封面设置？","更新方案",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        using var store=new Store(RuntimePaths.Database);
        store.EditPostingPreset(name,old,value);
        ReloadNames(store,name);
        Feedback("已保存方案。设为默认后才会用于排片。");
    }
    void Delete(){
        if(savedList.SelectedItem is not string name||!presets.TryGetValue(name,out var old))return;
        if(MessageBox.Show(this,$"删除保存的方案“{name}”？默认顺序和当前任务保持不变。","删除命名方案",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        using var store=new Store(RuntimePaths.Database);
        store.EditPostingPreset(name,old,null);
        ReloadNames(store,Default);
        Feedback("已删除所选方案。");
    }
}
