using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Xuji.Core;

namespace Xuji.Desktop;

internal sealed partial class SeasonManagementPanel:UserControl {
    readonly TextBlock hint=new(){TextWrapping=TextWrapping.Wrap,Margin=new(5),FontSize=13,Foreground=CreatorVisual.Muted};
    readonly TextBox seasonSearch=new(){Name="SeasonSearch",ToolTip="按合集名或编号查找",Padding=new(6),Margin=new(4)};
    readonly TextBox videoSearch=new(){Name="SeasonVideoSearch",ToolTip="按稿件标题、BV 或 AID 查找",Padding=new(6),Margin=new(4)};
    readonly DataGrid seasons=Table("ManualSeasons",("合集","Title",0),("稿件","Count",54),("编号","Id",96));
    readonly DataGrid videos=Table("AvailableVideos",("本人已公开稿件","Title",0),("BV","Bvid",142),("AID","Aid",146));
    readonly ComboBox holds=new(){Name="ManualSeasonHolds",Padding=new(6),Margin=new(4)};
    readonly Button add=Command("PreviewSeasonAdd","预览加入合集…");
    readonly Button dissolve=Command("PreviewSeasonDissolve","预览解散合集…");
    readonly Button release=Command("ReleaseManualSeason","核对并解除暂停…");
    readonly Button duplicates=Command("ChooseSeasonDuplicate","选择重复集号并移出…");
    readonly Button findRelated=Command("FindSeasonSubmissions","按合集名找稿");
    readonly Button resetFilter=Command("ResetSeasonSearch","重置");
    readonly TextBlock seasonHeading=CreatorVisual.Text("",CreatorVisual.Ink,13,true);
    readonly TextBlock videoHeading=CreatorVisual.Text("",CreatorVisual.Ink,13,true);
    readonly TextBlock selection=CreatorVisual.Text("",CreatorVisual.Accent,13,true);
    readonly DockPanel recovery=new(){Margin=new(0,6,0,0)};
    CreatorDirectory? snapshot;
    long uid;
    DirectorySeason[] available=[];
    DirectoryVideo[] free=[];
    bool membersPending;
    internal event Func<ManualSeasonAction,Task>? Requested;
    internal event Action? DuplicatesRequested;

    static Button Command(string name,string label)=>new(){Name=name,Content=label,Padding=new(10,6,10,6),Margin=new(4)};
    static DataGrid Table(string name,params (string Label,string Field,int Width)[] columns){
        var grid=new DataGrid{Name=name,Margin=new(4),RowHeight=34,SelectionMode=DataGridSelectionMode.Single,
            IsReadOnly=true,CanUserAddRows=false,AutoGenerateColumns=false,HeadersVisibility=DataGridHeadersVisibility.Column};
        foreach(var (label,field,width) in columns)grid.Columns.Add(new DataGridTextColumn{Header=label,ElementStyle=CreatorLabels.Cell(),
            Binding=new Binding(field){Mode=BindingMode.OneWay},Width=width==0?new(180):new(width)});
        grid.SizeChanged+=(_,e)=>{
            // Keep titles readable; the selected item's identifiers remain visible
            // in the summary even when narrow panes hide secondary columns.
            int fixedWidth=0;
            for(int i=1;i<columns.Length;i++){
                int width=columns[i].Width;
                int titleSpace=columns[i].Field is "Bvid" or "Aid"?305:178;
                bool visible=e.NewSize.Width>=titleSpace+fixedWidth+width;
                grid.Columns[i].Visibility=visible?Visibility.Visible:Visibility.Collapsed;
                if(visible)fixedWidth+=width;
            }
            grid.Columns[0].Width=new(1,DataGridLengthUnitType.Star);
        };
        return grid;
    }
    internal SeasonManagementPanel(){
        CreatorLabels.CopyDetails<DirectorySeason>(seasons,"复制所选合集名称与编号",s=>$"{s.Title} · 合集 {s.Id}");
        CreatorLabels.CopyDetails<DirectoryVideo>(videos,"复制所选稿件标题与编号",v=>$"{v.Title} · {v.Bvid} · av{v.Aid}");
        var heldText=new FrameworkElementFactory(typeof(TextBlock));
        heldText.SetBinding(TextBlock.TextProperty,CreatorLabels.Display<ManualSeasonEdit>(edit=>
            edit.Aid!=0?$"{edit.Title} · 等待核对入集结果 · {edit.Bvid}":
                $"{edit.Title} · {(edit.Verified?"已解散，自动恢复暂停":"等待核对解散结果")} · 合集 {edit.Collection}"));
        heldText.SetBinding(ToolTipProperty,new Binding(nameof(ManualSeasonEdit.Label)));
        heldText.SetValue(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis);
        holds.ItemTemplate=new DataTemplate{VisualTree=heldText};
        var layout=new DockPanel{Margin=new(8)};
        seasons.SelectionMode=DataGridSelectionMode.Extended;
        seasons.SelectionUnit=DataGridSelectionUnit.FullRow;
        var danger=new WrapPanel{Children={dissolve,rebuild}};
        var divider=new Border{Child=danger,BorderBrush=CreatorVisual.Edge,BorderThickness=new(1,0,0,0),Margin=new(5,0,0,0),Padding=new(4,0,0,0)};
        var tools=new WrapPanel{Children={findRelated,resetFilter,add,duplicates,divider}};
        resetFilter.ToolTip="清空两处搜索、全部选择和待核记录的选中状态（Esc）";
        seasonSearch.ToolTip+="。Ctrl+F 定位搜索，按住 Ctrl 多选合集。";
        PreviewKeyDown+=(_,e)=>{
            if(e.Key==System.Windows.Input.Key.F&&System.Windows.Input.Keyboard.Modifiers==System.Windows.Input.ModifierKeys.Control){
                seasonSearch.Focus();seasonSearch.SelectAll();e.Handled=true;
            }else if(e.Key==System.Windows.Input.Key.Escape&&!holds.IsDropDownOpen&&resetFilter.IsEnabled&&
                !(seasonSearch.IsKeyboardFocusWithin&&seasonSearch.Text.Length>0)&&
                !(videoSearch.IsKeyboardFocusWithin&&videoSearch.Text.Length>0)){
                ClearSelection();e.Handled=true;
            }
        };
        rebuild.ToolTip="按住 Ctrl 多选合集。先逐项验证原成员与重建条件，确认后逐个解散并重建，保留视频。";
        rebuild.Click+=async(_,_)=>{if(RebuildRequested!=null&&rebuild.IsEnabled)await RebuildRequested();};
        findRelated.ToolTip="按所选合集的名称查找未入集公开稿件，移除更新日后缀。仍需手动选中稿件。";
        findRelated.Click+=(_,_)=>{
            if(seasons.SelectedItem is not DirectorySeason s)return;
            var name=System.Text.RegularExpressions.Regex.Replace(s.Title,@"\s*周[一二三四五六日天]更新\s*$","").Trim();
            videos.UnselectAll();
            videoSearch.Text=name.Length==0?s.Title:name;
            videoSearch.Focus();videoSearch.SelectAll();
        };
        void ClearSelection(){
            seasonSearch.Clear();videoSearch.Clear();seasons.UnselectAll();videos.UnselectAll();holds.SelectedIndex=-1;
        }
        resetFilter.Click+=(_,_)=>ClearSelection();
        dissolve.ToolTip="仅解散当前合集，保留原稿并暂停自动重建。需要保留成员关系时请选择解散并重建。";
        duplicates.ToolTip="选择保留的集数版本，只移出其他重复成员。稿件仍在账号中。";
        DockPanel.SetDock(release,Dock.Right);
        var label=new TextBlock{Text="待核及暂停记录",VerticalAlignment=VerticalAlignment.Center,Margin=new(5)};
        recovery.Children.Add(release);recovery.Children.Add(label);recovery.Children.Add(holds);
        DockPanel.SetDock(hint,Dock.Top);DockPanel.SetDock(tools,Dock.Top);DockPanel.SetDock(recovery,Dock.Bottom);
        layout.Children.Add(hint);layout.Children.Add(tools);layout.Children.Add(recovery);
        selection.Margin=new(5,4,5,3);
        selection.TextTrimming=TextTrimming.CharacterEllipsis;selection.TextWrapping=TextWrapping.Wrap;
        selection.MaxHeight=44;
        selection.SetBinding(ToolTipProperty,new Binding(nameof(TextBlock.Text)){Source=selection});
        CreatorVisual.HideEmpty(selection,TextBlock.TextProperty);
        var selectedBar=CreatorVisual.Card(selection,1,CreatorVisual.AccentSurface);
        selectedBar.SetBinding(VisibilityProperty,new Binding(nameof(Visibility)){Source=selection});
        selectedBar.Margin=new(4,2,4,0);
        DockPanel.SetDock(selectedBar,Dock.Bottom);layout.Children.Add(selectedBar);
        var panes=new Grid{ColumnDefinitions={new(){Width=new(2,GridUnitType.Star)},new(){Width=new(3,GridUnitType.Star)}}};
        void Pane(int index,TextBlock title,TextBox filter,DataGrid table){
            title.Margin=new Thickness(5,5,5,2);
            var box=CreatorVisual.Search(filter,index==0?"合集名称或编号…":"稿件标题、BV 或 AID…");
            DockPanel.SetDock(title,Dock.Top);DockPanel.SetDock(box,Dock.Top);
            var pane=new DockPanel{Children={title,box,CreatorVisual.Table(table,index==0?"没有匹配的可管理合集":"没有匹配的未入集公开稿件")}};
            Grid.SetColumn(pane,index);panes.Children.Add(pane);
        }
        Pane(0,seasonHeading,seasonSearch,seasons);
        Pane(1,videoHeading,videoSearch,videos);
        layout.Children.Add(panes);Content=layout;
        foreach(var action in new[]{dissolve,add,rebuild}){
            CreatorVisual.SetAction(action,action.IsEnabled,action==dissolve);
            action.IsEnabledChanged+=(_,_)=>CreatorVisual.SetAction(action,action.IsEnabled,action==dissolve);
        }
        SizeChanged+=(_,e)=>{
            layout.Margin=e.NewSize.Height<410?new(3):new(8);
            bool small=e.NewSize.Height<410||e.NewSize.Width<780;
            foreach(var button in new[]{add,dissolve,rebuild,duplicates,release,findRelated,resetFilter}){
                button.Padding=small?new(4,3,4,3):new(10,6,10,6);
                button.Margin=small?new(2,2,2,2):new(4);
            }
            hint.Margin=small?new(4,2,4,2):new(5);
            selection.Margin=small?new(6,2,6,2):new(8,5,8,5);
            seasonSearch.Padding=videoSearch.Padding=small?new(6,3,6,3):new(6);
            duplicates.Content=small?"处理重复集…":"选择重复集号并移出…";
        };
        seasonSearch.TextChanged+=(_,_)=>FilterSeasons();
        videoSearch.TextChanged+=(_,_)=>FilterVideos();
        seasons.SelectionChanged+=(_,_)=>Buttons();
        videos.SelectionChanged+=(_,_)=>Buttons();
        holds.SelectionChanged+=(_,_)=>Buttons();
        foreach(var (button,action) in new[]{(add,ManualSeasonAction.Add),(dissolve,ManualSeasonAction.Dissolve),
            (release,ManualSeasonAction.Release)})
            button.Click+=async(_,_)=>{if(Requested!=null)await Requested(action);};
        duplicates.Click+=(_,_)=>DuplicatesRequested?.Invoke();
        Reset();
    }
    void Buttons(){
        int count=seasons.SelectedItems.Count;
        dissolve.IsEnabled=count==1&&seasons.SelectedItem is DirectorySeason;
        rebuild.IsEnabled=snapshot!=null&&count>0&&seasons.SelectedItems.Cast<DirectorySeason>().All(x=>x.Complete&&x.Count>0);
        rebuild.Content=count>1?$"预览重建 {count} 个合集…":"解散并重建…";
        findRelated.IsEnabled=dissolve.IsEnabled&&free.Length>0;
        add.IsEnabled=dissolve.IsEnabled&&videos.SelectedItem is DirectoryVideo;
        var target=seasons.SelectedItem as DirectorySeason;
        var video=videos.SelectedItem as DirectoryVideo;
        bool blocked=count>0&&!rebuild.IsEnabled;
        selection.Foreground=blocked?CreatorVisual.Danger:CreatorVisual.Accent;
        selection.Text=count>1?$"已选 {count} 个合集 · 共 {seasons.SelectedItems.Cast<DirectorySeason>().Sum(s=>s.Count)} 条原稿 · "+
            (blocked?"请取消选择空合集后再批量重建":"仅可批量重建，保留原稿并逐个恢复成员"):
            video!=null&&target!=null?$"将《{video.Title}》加入《{target.Title}》 · 合集 {target.Id} · {video.Bvid} / av{video.Aid}":
            target!=null?$"已选合集 · {target.Title} · "+(blocked?"空合集没有可恢复的成员":$"已有 {target.Members.Length} 条稿件")+$" · 编号 {target.Id}":
            video!=null?$"已选稿件 · {video.Title} · {video.Bvid} / av{video.Aid}":"";
        resetFilter.IsEnabled=target!=null||video!=null||seasonSearch.Text.Length>0||videoSearch.Text.Length>0||holds.SelectedIndex>=0;
        release.IsEnabled=holds.SelectedItem is ManualSeasonEdit;
        if(holds.SelectedItem is ManualSeasonEdit edit){
            release.Content=edit.Aid==0?"重新启用自动恢复…":"核对加入结果…";
            holds.ToolTip=edit.Label;
        }else{release.Content="核对并解除暂停…";holds.ToolTip=null;}
    }
    void FilterSeasons(){
        var terms=CreatorVisual.Terms(seasonSearch.Text);
        seasons.ItemsSource=available.Where(s=>terms.All(text=>s.Title.Contains(text,StringComparison.OrdinalIgnoreCase)||s.Id.ToString().Contains(text))).ToArray();
        seasons.SelectedIndex=-1;
        seasonHeading.Text=$"选择合集  ·  {seasons.Items.Count}/{available.Length}  ·  Ctrl 多选";
        Buttons();
    }
    void FilterVideos(){
        var terms=CreatorVisual.Terms(videoSearch.Text);
        videos.ItemsSource=free.Where(v=>terms.All(text=>v.Title.Contains(text,StringComparison.OrdinalIgnoreCase)||
            ("av"+v.Aid).Contains(text,StringComparison.OrdinalIgnoreCase)||v.Bvid.Contains(text,StringComparison.OrdinalIgnoreCase))).ToArray();
        videos.SelectedIndex=-1;
        videoHeading.Text=membersPending?"未入集公开稿件  ·  成员待核，数量未知":$"未入集公开稿件  ·  {videos.Items.Count}/{free.Length}";
        Buttons();
    }
    internal void Reset(){
        snapshot=null;uid=0;available=[];free=[];membersPending=false;
        recovery.Visibility=Visibility.Collapsed;
        holds.ItemsSource=seasons.ItemsSource=videos.ItemsSource=null;
        seasonSearch.Clear();videoSearch.Clear();Buttons();
        seasonHeading.Text="选择合集";videoHeading.Text="未入集公开稿件";
        hint.Text="请登录并同步账号。普通解散保留稿件并暂停自动重建，解散并重建会逐个恢复成员。";
    }
    internal void SetData(CreatorDirectory? data,long user,Store db){
        Reset();
        if(data==null||user<=0)return;
        uid=user;snapshot=data;
        var pending=db.ManualSeasonEdits(user);
        recovery.Visibility=pending.Length==0?Visibility.Collapsed:Visibility.Visible;
        holds.ItemsSource=pending;holds.SelectedIndex=-1;
        var paused=pending.Select(x=>x.Collection).ToHashSet();
        available=data.Seasons.Where(s=>s.Complete&&s.State==0&&!paused.Contains(s.Id)).ToArray();
        var assigned=data.Seasons.SelectMany(s=>s.Members).ToHashSet();
        bool complete=data.Seasons.All(s=>s.Complete);
        membersPending=!complete;
        free=complete?data.Videos.Where(v=>v.State==0&&!assigned.Contains(v.Aid)).ToArray():[];
        hint.Text=(pending.Length>0?$"待核或暂停 {pending.Length} 项 · ":"")+
            (complete?"":"成员未核全，暂不可加入。")+
            "普通解散会暂停自动重建，解散并重建会逐个恢复成员。两种操作都保留原稿。";
        FilterSeasons();FilterVideos();Buttons();
    }
    internal bool SelectForMcp(CreatorDirectory data,long user,Store db,ManualSeasonAction action,long collection,long aid){
        if(user<=0||collection<=0||action is not (ManualSeasonAction.Add or ManualSeasonAction.Dissolve or ManualSeasonAction.Release))return false;
        if(!ReferenceEquals(snapshot,data)||uid!=user)SetData(data,user,db);
        if(!ReferenceEquals(snapshot,data)||uid!=user)return false;
        seasonSearch.Clear();videoSearch.Clear();
        seasons.SelectedIndex=videos.SelectedIndex=holds.SelectedIndex=-1;
        if(action==ManualSeasonAction.Release){
            var matches=holds.Items.Cast<ManualSeasonEdit>().Where(x=>x.Collection==collection&&x.Aid==aid).Take(2).ToArray();
            if(matches.Length!=1)return false;
            holds.SelectedItem=matches[0];
            Buttons();
            return true;
        }
        var targets=available.Where(x=>x.Id==collection&&x.Complete&&x.Count==x.Members.Length).Take(2).ToArray();
        if(targets.Length!=1)return false;
        if(action==ManualSeasonAction.Dissolve&&aid!=0)return false;
        seasons.SelectedItem=targets[0];
        if(action==ManualSeasonAction.Add){
            if(aid<=0)return false;
            var candidates=free.Where(x=>x.Aid==aid&&x.State==0).Take(2).ToArray();
            if(candidates.Length!=1){seasons.SelectedIndex=-1;return false;}
            videos.SelectedItem=candidates[0];
        }
        Buttons();
        return true;
    }
    internal async Task<string> Execute(CreatorWorkspace workspace,NativeCreator client,ManualSeasonAction action,CancellationToken ct){
        if(action!=ManualSeasonAction.Release&&seasons.SelectedItems.Count!=1)
            throw new InvalidDataException("请只选一个目标合集。批量重建请使用单独的重建操作。");
        if(snapshot==null||client.Account?.Uid!=uid||!ReferenceEquals(client.Directory,snapshot))
            throw new InvalidDataException("请先重新同步本人账号。");
        var hold=holds.SelectedItem as ManualSeasonEdit;
        var target=seasons.SelectedItem as DirectorySeason;
        var video=videos.SelectedItem as DirectoryVideo;
        long id=action==ManualSeasonAction.Release?hold?.Collection??0:target?.Id??0;
        long aid=action switch{ManualSeasonAction.Release=>hold?.Aid??0,ManualSeasonAction.Add=>video?.Aid??0,_=>0};
        try{
            return await client.ManageSeasonInteractiveAsync(RuntimePaths.Database,snapshot,uid,id,action,aid,async ask=>{
                ct.ThrowIfCancellationRequested();
                string label=action switch{
                    ManualSeasonAction.Add=>"确认加入所选小节", ManualSeasonAction.Dissolve=>$"确认解散合集 {id}",_=>"确认解除本机暂停"};
                var selected=await workspace.ReviewInlineAsync("核对本次合集操作",ask.Text,label,
                    action==ManualSeasonAction.Dissolve,ct,action==ManualSeasonAction.Add?ask.Sections:null);
                if(!ReferenceEquals(hold,holds.SelectedItem)||!ReferenceEquals(target,seasons.SelectedItem)||
                    !ReferenceEquals(video,videos.SelectedItem)||action!=ManualSeasonAction.Release&&seasons.SelectedItems.Count!=1)
                    return null;
                return selected;
            },ct);
        }finally{seasons.SelectedIndex=videos.SelectedIndex=holds.SelectedIndex=-1;Buttons();}
    }
}

public sealed partial class CreatorWorkspace {
    readonly SeasonManagementPanel seasonManagement=new();
    void WireSeasonManagement(){
        seasonManagement.RebuildRequested+=RunSeasonRebuild;
        seasonManagement.DuplicatesRequested+=()=>{
            tabs.SelectedItem=tabs.Items.OfType<TabItem>().Single(t=>t.Tag==existingOrder);
            existingOrder.ShowDuplicates();
        };
        seasonManagement.Requested+=async action=>{
            if(slot!=null||controlling||waitingForFlow||CreatorProfile.Paused||client?.Directory==null){
                status.Text="请先停止自动投稿并完整同步本人账号。";return;
            }
            await Run(async ct=>{
                status.Text="正在只读核对合集、账号和稿件，确认后才会修改。";
                string message=await seasonManagement.Execute(this,client,action,ct);
                if(!message.StartsWith("已取消",StringComparison.Ordinal)&&!CreatorProfile.Paused)
                    await RefreshDirectory(ct,false);
                status.Text=message;
            });
        };
    }
}
