using System.IO;
using System.Windows;
using System.Windows.Controls;
using Xuji.Core;

namespace Xuji.Desktop;

internal sealed class MissingSeasonWindow:Window {
    internal static async Task<byte[]> CoverAsync(int subject,CancellationToken ct){
        if(RuntimePaths.TestDirectory!=null){
            if(SeasonCreationWindow.TestSeasonCover is {} local)return await local(subject,ct);
            throw new InvalidDataException("隔离恢复缺少测试封面。");
        }
        return SeasonCreationWindow.Prepare(await BangumiCover.DownloadAsync(subject,ct)).Bytes;
    }
    internal MissingSeasonPlan? Chosen {get;private set;}
    internal MissingSeasonWindow(MissingSeasonPlan[] rows,string account){
        CreatorVisual.WindowStyle(this);
        Title="核对消失的合集 · "+account;
        Width=760;Height=520;MinWidth=520;MinHeight=380;WindowStartupLocation=WindowStartupLocation.CenterOwner;
        var layout=new DockPanel{Margin=new Thickness(16)};
        var heading=CreatorVisual.Heading("\uE777","核对消失的合集");
        DockPanel.SetDock(heading,Dock.Top);layout.Children.Add(heading);
        var info=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,12),
            Text="目录未返回原合集，无法据此判断删除原因。主动删除、平台限制或无权重建的合集请勿恢复。仅处理允许重建并已核实的公开原稿，不上传或删除视频。"};
        info.Foreground=CreatorVisual.Muted;
        DockPanel.SetDock(info,Dock.Top);layout.Children.Add(info);
        var choose=new ComboBox{DisplayMemberPath=nameof(MissingSeasonPlan.Label),ItemsSource=rows,Margin=new Thickness(0,0,0,12)};
        choose.SetBinding(ToolTipProperty,new System.Windows.Data.Binding("SelectedItem.Label"){Source=choose});
        var choiceStyle=new Style(typeof(ComboBoxItem),choose.TryFindResource(typeof(ComboBoxItem)) as Style);
        choiceStyle.Setters.Add(new Setter(ToolTipProperty,new System.Windows.Data.Binding(nameof(MissingSeasonPlan.Label))));
        choose.ItemContainerStyle=choiceStyle;
        DockPanel.SetDock(choose,Dock.Top);layout.Children.Add(choose);
        var button=new Button{Content="确认恢复所选合集…",IsEnabled=false,Padding=new Thickness(12,7,12,7),
            Margin=new Thickness(0,10,0,0),HorizontalAlignment=HorizontalAlignment.Right};
        DockPanel.SetDock(button,Dock.Bottom);layout.Children.Add(button);
        button.IsEnabledChanged+=(_,_)=>CreatorVisual.SetAction(button,button.IsEnabled);
        var details=new TextBox{IsReadOnly=true,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            Padding=new Thickness(10),Text="当前没有待核合集。"};
        layout.Children.Add(details);
        Content=layout;
        choose.SelectionChanged+=(_,_)=>{
            if(choose.SelectedItem is not MissingSeasonPlan plan)return;
            button.IsEnabled=plan.Ready;
            details.Text=string.Join("\n",new[]{$"Bangumi {plan.Subject} · {plan.Title}",plan.Label,""}
                .Concat(plan.Members.Select(m=>$"{(m.Legacy?"同番回执":"历史成员")} · 第 {m.Episode} 话 · {m.Bvid} · av{m.Aid} · {m.Title}"))
                .Concat(plan.Held));
        };
        if(rows.Length>0)choose.SelectedIndex=0;
        else{
            choose.Visibility=Visibility.Collapsed;
            button.Content="关闭";button.IsCancel=true;button.IsEnabled=true;
            MinHeight=245;Height=275;
        }
        button.Click+=(_,_)=>{
            if(choose.SelectedItem is not MissingSeasonPlan {Ready:true} plan)return;
            if(MessageBox.Show(this,$"账号 {account}\n《{plan.Title}》原合集 {plan.OldId}\n\n确认原合集允许重新创建，使用 Bangumi 封面和简介创建或接续新合集，更新本机绑定并按集号补回 {plan.Count-plan.Receipts} 条历史成员、补入 {plan.Receipts} 条同番唯一回执对应的公开稿？",
                "确认恢复一部合集",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            Chosen=plan;DialogResult=true;
        };
    }
}

public sealed partial class CreatorWorkspace {
    readonly Button restoreMissing=Button("恢复消失合集…");
    void MissingControls()=>restoreMissing.IsEnabled=!closed&&running==null&&!controlling&&!waitingForFlow&&slot==null&&
        client?.Account!=null&&client.Directory!=null&&!CreatorProfile.Paused;
    void WireMissingSeason(){
        restoreMissing.Click+=async (_,_)=>{
            if(!restoreMissing.IsEnabled||client?.Account is not {} account)return;
            var active=client;
            await Run(async ct=>{
                void Guard(){
                    ct.ThrowIfCancellationRequested();
                    if(closed||client!=active||client.Account!=account||slot!=null||CreatorProfile.Paused)
                        throw new InvalidDataException("账号或授权已变化，停止恢复。");
                }
                Guard();
                status.Text="正在核对账号完整目录与历史报告…";
                await RefreshDirectory(ct,false);
                var data=active.Directory??throw new InvalidDataException("未完成账号同步。");
                var rows=await Task.Run(()=>{
                    using var db=new Store(RuntimePaths.Database);
                    return MissingSeasons.Preview(db,account.Uid,data);
                },ct);
                Guard();
                var window=new MissingSeasonWindow(rows,account.Name+" · "+account.Uid){Owner=Window.GetWindow(this)};
                if(window.ShowDialog()!=true||window.Chosen is not {} choice){ShowData();return;}
                Guard();
                status.Text="正在复核原稿并恢复所选合集…";
                var selected=new HashSet<(string,int,string)>{(choice.Show,choice.Subject,choice.CurrentId.ToString())};
                var message=await active.RestoreMissingAsync(RuntimePaths.Database,account.Uid,selected,Guard,
                    (_,_,_)=>{},MissingSeasonWindow.CoverAsync,ct,choice);
                Guard();
                await RefreshDirectory(ct,false);
                result.Text=message??"恢复依据发生变化，未执行。请重新核对。";
            });
        };
    }
}
