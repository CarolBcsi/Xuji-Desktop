using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class CreatorWorkspace {
    readonly ContentControl inlineArea=new(){Name="CreatorInline",Visibility=Visibility.Collapsed,
        HorizontalContentAlignment=HorizontalAlignment.Stretch,VerticalContentAlignment=VerticalAlignment.Stretch};
    internal async Task<T> InlineAsync<T>(UIElement body,Func<Task<T>> run,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        if(closed||inlineArea.Content!=null)throw new InvalidDataException("请先结束当前核对。");
        var previous=Keyboard.FocusedElement;
        var picker=pagePicker.IsEnabled;
        tabs.Visibility=Visibility.Collapsed;pagePicker.IsEnabled=false;
        inlineArea.Content=body;inlineArea.Visibility=Visibility.Visible;
        try{return await run().WaitAsync(ct);}
        finally{
            inlineArea.Visibility=Visibility.Collapsed;inlineArea.Content=null;
            tabs.Visibility=Visibility.Visible;pagePicker.IsEnabled=picker;
            if(!closed&&previous is UIElement {IsVisible:true,IsEnabled:true} focus)focus.Focus();
        }
    }
    internal async Task<long?> ReviewInlineAsync(string title,string message,string? action,bool destructive,
        CancellationToken ct,ManualSection[]? sections=null){
        var done=new TaskCompletionSource<long?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var panel=new DockPanel{Margin=new Thickness(12)};
        var heading=CreatorVisual.Heading(destructive?"\uE74D":"\uE9D5",title);
        DockPanel.SetDock(heading,Dock.Top);panel.Children.Add(heading);
        var buttons=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,10,0,0)};
        DockPanel.SetDock(buttons,Dock.Bottom);panel.Children.Add(buttons);
        var cancel=Button(action==null?"返回":"取消");cancel.Name="CancelInline";
        cancel.Click+=(_,_)=>done.TrySetResult(null);buttons.Children.Add(cancel);
        panel.PreviewKeyDown+=(_,e)=>{if(e.Key==Key.Escape){e.Handled=true;done.TrySetResult(null);}};
        panel.Loaded+=(_,_)=>cancel.Focus();
        if(action!=null){
            var ok=Button(action);ok.Name="ConfirmInline";buttons.Children.Add(ok);
            ComboBox? choices=null;
            if(sections!=null){
                choices=new ComboBox{Name="SelectSection",ItemsSource=sections,DisplayMemberPath="Label",
                    SelectedIndex=sections.Length==1?0:-1,Margin=new Thickness(3,8,3,2),Padding=new Thickness(6)};
                DockPanel.SetDock(choices,Dock.Bottom);panel.Children.Add(choices);
                var label=Note("选择加入的小节");DockPanel.SetDock(label,Dock.Bottom);panel.Children.Add(label);
                ok.IsEnabled=choices.SelectedItem is ManualSection;
                choices.SelectionChanged+=(_,_)=>ok.IsEnabled=choices.SelectedItem is ManualSection;
            }
            CreatorVisual.SetAction(ok,ok.IsEnabled,destructive);
            ok.IsEnabledChanged+=(_,_)=>CreatorVisual.SetAction(ok,ok.IsEnabled,destructive);
            ok.Click+=(_,_)=>{if(ok.IsEnabled)done.TrySetResult(choices==null?0:(choices.SelectedItem as ManualSection)?.Id);};
        }
        var text=new TextBox{Name="InlineDetails",Text=message,IsReadOnly=true,TextWrapping=TextWrapping.Wrap,
            VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Padding=new Thickness(12),BorderThickness=new Thickness(0)};
        panel.Children.Add(CreatorVisual.Card(text,4));
        return await InlineAsync(panel,()=>done.Task,ct);
    }

    async Task RunSeasonRebuild(){
        if(slot!=null||controlling||waitingForFlow||CreatorProfile.Paused||client is not {} active||
           active.Directory is not {} snapshot||active.Account is not {} account){
            status.Text="请先停止自动投稿并同步账号。";return;
        }
        var ids=seasonManagement.RebuildIds(snapshot,account.Uid);
        if(ids.Length==0)return;
        await Run(async ct=>{
            void Guard(){
                ct.ThrowIfCancellationRequested();
                if(closed||client!=active||active.Account!=account||slot!=null||CreatorProfile.Paused)
                    throw new InvalidDataException("账号或操作范围改变，已停止。");
            }
            bool confirmed=false,processing=true;
            var progress=new Progress<string>(s=>{if(processing&&!ct.IsCancellationRequested&&!closed)status.Text=s;});
            async Task<bool> Confirm(string details){
                Guard();
                var choice=await ReviewInlineAsync($"解散并重建 {ids.Length} 个合集",
                    "逐个处理，保留原稿。旧合集编号和链接会失效，收藏等数据可能无法恢复。每个合集完成回读后才处理下一个。\n\n"+details,
                    $"确认重建 {ids.Length} 个合集",true,ct);
                Guard();
                return confirmed=choice==0&&seasonManagement.RebuildIds(snapshot,account.Uid).SequenceEqual(ids);
            }
            step=new("预检合集及原成员");status.Text="正在核对原稿、合集、封面和中文简介…";
            string message;
            try{
                message=await active.RebuildSeasonsAsync(RuntimePaths.Database,snapshot,account.Uid,ids,Confirm,Guard,
                    MissingSeasonWindow.CoverAsync,progress,ct);
            }finally{
                processing=false;
                if(confirmed&&!closed&&!ct.IsCancellationRequested&&client==active&&active.Account==account&&!CreatorProfile.Paused)
                    await RefreshDirectory(ct,false);
                else if(!closed&&client==active&&active.Directory!=snapshot)ShowData();
            }
            status.Text=message;
            if(confirmed)await ReviewInlineAsync("合集重建结果",message,null,false,ct);
        });
    }
}

internal sealed partial class SeasonManagementPanel {
    readonly Button rebuild=Command("PreviewSeasonRebuild","解散并重建…");
    internal event Func<Task>? RebuildRequested;
    internal long[] RebuildIds(CreatorDirectory data,long account){
        if(!ReferenceEquals(snapshot,data)||account!=uid||!rebuild.IsEnabled&&IsEnabled)return [];
        var rows=seasons.SelectedItems.Cast<DirectorySeason>().ToArray();
        return rows.All(s=>s.Complete&&s.Count>0&&available.Contains(s))?rows.Select(s=>s.Id).ToArray():[];
    }
}
