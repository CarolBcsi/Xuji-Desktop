using System.IO;
using System.Windows;
using System.Windows.Controls;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed class BackupPanel : UserControl {
    static string Root=>Path.Combine(RuntimePaths.Data,"backups");
    readonly ComboBox snapshots=new(){MinWidth=230,Margin=new Thickness(0,6,0,6)};
    readonly TextBox report=new(){IsReadOnly=true,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
        MinHeight=110,Padding=new Thickness(10),Text="操作只针对本机离线预览库。点击“刷新列表”查看本机快照。"};
    readonly StackPanel controls=new();
    public BackupPanel(){
        var panel=new DockPanel{Margin=new Thickness(14)};
        Content=panel;
        DockPanel.SetDock(controls,Dock.Top);
        controls.Children.Add(new TextBlock{Text="数据库健康与备份",FontSize=19,FontWeight=FontWeights.SemiBold});
        controls.Children.Add(new TextBlock{Text="快照包含本地业务记录与文件路径，不含媒体文件。请勿外传。隔离恢复不会切换当前数据库。",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,6,0,6)});
        var actions=new WrapPanel();
        controls.Children.Add(actions);
        void Add(string label,Action click){
            var btn=new Button{Content=label,Margin=new Thickness(0,3,8,3),Padding=new Thickness(10,5,10,5)};
            btn.Click+=(_,_)=>click();
            actions.Children.Add(btn);
        }
        Add("只读检查主库",()=>Run(()=>Describe(OfflineBackup.Inspect(RuntimePaths.Database))));
        Add("检查写保护与租约",()=>Run(()=>Store.StorageReport(RuntimePaths.Database)));
        Add("创建在线备份",()=>Run(()=>Describe(OfflineBackup.Create(RuntimePaths.Database,Root)),true));
        Add("刷新列表",()=>Run(()=>"列表已刷新。选择快照后可校验或恢复。",true));
        controls.Children.Add(snapshots);
        actions=new WrapPanel{Margin=new Thickness(0,0,0,8)};
        controls.Children.Add(actions);
        Add("核验选中快照",()=>Selected(false));
        Add("恢复到隔离目录",()=>Selected(true));
        Add("比较备份与还原",()=>new BackupCompareWindow{Owner=Window.GetWindow(this)}.ShowDialog());
        Add("隔离恢复演练",()=>new RestoreDrillWindow(snapshots.SelectedItem as string){Owner=Window.GetWindow(this)}.ShowDialog());
        panel.Children.Add(controls);
        panel.Children.Add(report);
    }
    void Selected(bool restore){
        if(snapshots.SelectedItem is not string path){report.Text="请先刷新列表并选择快照。";return;}
        if(!restore){Run(()=>Describe(OfflineBackup.Verify(path)));return;}
        if(MessageBox.Show("将创建新的停机副本，不覆盖现有数据，不启动后台。继续吗？","隔离恢复",
            MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        Run(()=>Describe(OfflineBackup.Restore(path,Path.Combine(RuntimePaths.Data,"isolated-restores"))));
    }
    async void Run(Func<string> work,bool refresh=false){
        if(!controls.IsEnabled)return;
        controls.IsEnabled=false;
        report.Text="处理中，请稍候…";
        try{
            report.Text=await Task.Run(work);
            if(refresh){
                var items=await Task.Run(()=>OfflineBackup.ListSnapshots(Root));
                snapshots.ItemsSource=items;
                snapshots.SelectedIndex=items.Length==0?-1:0;
                if(items.Length==0)report.Text+="\n暂无完整快照。";
            }
        }catch(Exception ex){report.Text="操作失败，未切换当前库。请保留原件、锁和临时件以便核实。\n"+ex.Message;}
        finally{controls.IsEnabled=true;}
    }
    static string Describe(BackupResult set)=>$"核验通过 · {set.Created.ToLocalTime():yyyy-MM-dd HH:mm:ss}\n{set.Directory}\n\n"+string.Join("\n\n",set.Files.Select(Describe));
    static string Describe(BackupFile file)=>$"{file.Name} · 完整性及外键通过 · {file.Bytes:N0} 字节\n"+
        $"意图：{file.Intent} · 代次：{file.Generation}\n"+(file.Sha256.Length>0?$"SHA-256：{file.Sha256}\n":"")+
        string.Join("  ·  ",file.Tables.Select(t=>$"{t.Key}: {t.Value:N0}"));
}
