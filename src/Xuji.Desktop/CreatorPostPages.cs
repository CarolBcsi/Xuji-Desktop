using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;

namespace Xuji.Desktop;

public sealed partial class CreatorWorkspace {
    // The underlying tab indices also drive lazy loading and deep links.
    // Only the controls used to reach those tabs change with the window size.
    readonly record struct PostPage(string Group,string Title,string Tip,int First,int Second);
    static readonly PostPage[] postPageInfo=[
        new("日常","排片与投稿","核对名单与成片，选择单集或全流程。待处理事项在投稿区上方。",5,4),
        new("账号","稿件与合集","按标题或编号查找稿件，切换到合集可查看成员。",4,9),
        new("排查","名单对照","核对本地追番与账号目录，查找遗漏和对应错误。",1,3),
        new("排查","补档与复核","先对照缺集，再检查锁定和退回的原片。旧稿清理单独确认。",2,5),
        new("回查","回执与核序","按回执状态筛选，定位账号稿件并核对哪些集还没入集。",1,8),
        new("回查","审核与修订","查看退回原因和修订进度。停投名单可核对新素材并手动恢复。",4,0),
        new("记录","手工记录","登记人工核对结果，先确认账号、作品和集号。",4,7),
        new("记录","旧回执核对","核对历史投稿回执，回到账号目录确认现状。",4,1),
        new("合集","合集核序","检查缺集、重复和排序，确认后再处理所选成员。",9,4),
        new("合集","管理合集","查找合集和待加入稿件，按所选合集核对成员与顺序。",8,1),
        new("日常","批量投稿","核对多集或多 P 的标题、顺序和素材，确认后再投稿。",0,4)
    ];
    readonly StackPanel postPages=new(){Name="CreatorPostPages",Orientation=Orientation.Horizontal,
        Margin=new(0,0,0,6),Visibility=Visibility.Collapsed};
    readonly List<(Button Link,string Title,int[] Pages)> postLinks=[];
    readonly Button postShortcut=Button("投稿"),auditShortcut=Button("审核");
    readonly TextBlock pagePurpose=CreatorVisual.Text("");

    bool CanOpenPostPage(int index)=>!closed&&pagePicker.IsEnabled&&tabs.IsEnabled&&tabs.Visibility==Visibility.Visible&&
        index>=0&&index<tabs.Items.Count&&tabs.Items[index] is TabItem {IsEnabled:true};
    void OpenPostPage(int index){
        if(CanOpenPostPage(index))tabs.SelectedIndex=index;
    }

    MenuItem PostDestination(int index){
        var page=postPageInfo[index];
        var item=new MenuItem{Header=page.Title,ToolTip=page.Tip,IsChecked=tabs.SelectedIndex==index};
        item.Click+=(_,_)=>OpenPostPage(index);
        return item;
    }

    void ConfigurePostPages(Button open){
        pagePicker.ItemsSource=postPageInfo.Select(info=>new ComboBoxItem{
            Content=info.Group+" · "+info.Title,ToolTip=info.Tip,Padding=new(6,4,6,4)
        }).ToArray();
        AutomationProperties.SetName(pagePicker,"切换投稿工作页");
        postShortcut.Name="CreatorPostShortcut";auditShortcut.Name="CreatorReviewShortcut";
        postShortcut.Click+=(_,_)=>OpenPostPage(0);
        auditShortcut.Click+=(_,_)=>OpenPostPage(5);
        postShortcut.ToolTip="返回排片与投稿，查看待处理事项";
        auditShortcut.ToolTip="查看审核、修订和停投名单";
        foreach(var control in new FrameworkElement[]{postPages,postShortcut,auditShortcut,more})
            control.SetBinding(IsEnabledProperty,new Binding(nameof(IsEnabled)){Source=pagePicker});
        pagePurpose.Margin=new(6,0,0,0);
        pagePurpose.TextWrapping=TextWrapping.NoWrap;
        pagePurpose.TextTrimming=TextTrimming.CharacterEllipsis;
        pagePurpose.MaxWidth=490;

        void Add(string title,params int[] pages){
            var button=Button(title);
            button.Name="CreatorPage"+pages[0];
            button.FontSize=13;button.Padding=new(10,5,10,5);button.Margin=new(0,0,5,0);
            button.ToolTip=string.Join("\n",pages.Select(i=>postPageInfo[i].Title+" · "+postPageInfo[i].Tip));
            button.Click+=(_,_)=>{
                if(pages.Length==1){OpenPostPage(pages[0]);return;}
                var menu=new ContextMenu{Placement=PlacementMode.Bottom,PlacementTarget=button};
                foreach(var i in pages)menu.Items.Add(PostDestination(i));
                menu.IsOpen=true;
            };
            postLinks.Add((button,title,pages));postPages.Children.Add(button);
        }
        foreach(int index in new[]{0,1,4,5,10})Add(postPageInfo[index].Title,index);
        Add("合集工具",9,8);Add("名单与补档",2,3);Add("历史与手工",7,6);

        more.Name="CreatorMoreActions";
        more.ToolTip="本页说明、关联页面、合集工具和账号操作";
        var actions=new ContextMenu{Placement=PlacementMode.Bottom,PlacementTarget=more};
        void FillActions(){
            actions.Items.Clear();
            void Command(Button button){
                var item=new MenuItem{Header=button.Content,ToolTip=button.ToolTip};
                item.SetBinding(IsEnabledProperty,new Binding(nameof(IsEnabled)){Source=button});
                item.Click+=(_,_)=>{
                    if(!closed&&button.IsEnabled&&pagePicker.IsEnabled)
                        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent,button));
                };
                actions.Items.Add(item);
            }
            if(tabs.SelectedIndex>=0&&tabs.SelectedIndex<postPageInfo.Length){
                var page=postPageInfo[tabs.SelectedIndex];
                actions.Items.Add(new MenuItem{IsHitTestVisible=false,Focusable=false,
                    Header=new TextBlock{Text=page.Tip,MaxWidth=280,TextWrapping=TextWrapping.Wrap}});
                actions.Items.Add(PostDestination(page.First));
                actions.Items.Add(PostDestination(page.Second));
                actions.Items.Add(new Separator());
            }
            Command(newSeason);Command(restoreMissing);
            if(!reviewBindings.IsVisible)Command(reviewBindings);
            actions.Items.Add(new Separator());
            Command(open);
            if(!leave.IsVisible&&client?.Account!=null)Command(leave);
        }
        more.ContextMenu=actions;
        more.ContextMenuOpening+=(_,_)=>FillActions();
        more.Click+=(_,_)=>{FillActions();actions.IsOpen=true;};
        pagePicker.IsEnabledChanged+=(_,_)=>UpdatePostPages();
        tabs.SelectionChanged+=(_,e)=>{if(ReferenceEquals(e.OriginalSource,tabs))UpdatePostPages();};
    }

    void UpdatePostPages(){
        var index=tabs.SelectedIndex;
        if(index<0||index>=postPageInfo.Length)return;
        var info=postPageInfo[index];
        postPages.Visibility=pagePurpose.Visibility=compact||!pagePicker.IsEnabled?Visibility.Collapsed:Visibility.Visible;
        postShortcut.Visibility=compact&&index!=0?Visibility.Visible:Visibility.Collapsed;
        auditShortcut.Visibility=compact&&index!=5?Visibility.Visible:Visibility.Collapsed;
        pagePurpose.Text=info.Tip;
        pagePicker.ToolTip=pagePurpose.ToolTip=info.Title+" · "+info.Tip;
        foreach(var (link,title,pages) in postLinks){
            bool selected=pages.Contains(index);
            link.Content=(selected?info.Title:title)+(pages.Length>1?" ▾":"");
            link.FontWeight=selected?FontWeights.SemiBold:FontWeights.Normal;
            CreatorVisual.SetAction(link,selected);
        }
    }
}
