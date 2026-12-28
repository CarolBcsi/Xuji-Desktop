using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using Microsoft.Win32;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed class ArchiveReconcilePanel : UserControl {
    readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,8)};
    readonly TextBox account=new(){Width=130,MaxLength=64,VerticalContentAlignment=VerticalAlignment.Center};
    readonly Button history=new(){Content="选择历史副本"};
    readonly Button useCapture=new(){Content="核对本轮分页",IsEnabled=false};
    readonly Button compare=new(){Content="导入稿件清单",IsEnabled=false};
    readonly ComboBox filter=new(){MinWidth=130};
    readonly DataGrid grid=new(){Name="HistoryAuditGrid",IsReadOnly=true,AutoGenerateColumns=false,CanUserAddRows=false};
    ArchiveLedger? ledger;
    ArchiveReport? report;
    WorkNames names=WorkNames.Empty;
    bool busy;

    public ArchiveReconcilePanel(){
        var root=new DockPanel{Margin=new Thickness(12)};
        var top=new StackPanel();DockPanel.SetDock(top,Dock.Top);root.Children.Add(top);
        top.Children.Add(new TextBlock{Text="历史回执核对",FontSize=20,FontWeight=FontWeights.SemiBold,
            Foreground=new SolidColorBrush(Color.FromRgb(22,59,82))});
        top.Children.Add(new TextBlock{Text="只读比对本机文件，不登录、不联网、不改稿。请使用 pipeline_state.json 业务副本及手工整理的脱敏清单，不要提供登录材料。",TextWrapping=TextWrapping.Wrap});
        var bar=new WrapPanel{Margin=new Thickness(0,8,0,0)};
        foreach(var control in new Control[]{history,new Label{Content="目标账号标识"},account,compare,useCapture,new Label{Content="分类"},filter}){
            control.Margin=new Thickness(0,2,6,2);control.Padding=new Thickness(8,4,8,4);bar.Children.Add(control);
        }
        top.Children.Add(bar);
        var instructions=new StackPanel();
        instructions.Children.Add(new TextBlock{TextWrapping=TextWrapping.Wrap,
            Text="标识使用公开 UID 或本机核对别名，不代表登录认证。captured 须为 40 分钟内含时区时间。仅见一页、数量不明或不全时 complete 必须填 false。state：0 公开，-30 在审，-60 转码，-2/-50 退回或仅自见，-4 锁定；members 是当前合集按位置排列的 AID。不得用合集 ID 代替季号。"});
        instructions.Children.Add(new TextBox{IsReadOnly=true,Text=ArchiveReconcile.Example,TextWrapping=TextWrapping.Wrap,MaxHeight=116,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        top.Children.Add(new Expander{Header="清单 JSON 格式与字段示例（仅示例，需替换实际业务字段）",Content=instructions});
        top.Children.Add(status);root.Children.Add(grid);Content=root;
        void Column(string title,string key,int width)=>grid.Columns.Add(new DataGridTextColumn{
            Header=title,Binding=new Binding(key),ElementStyle=CreatorLabels.Cell(),Width=width});
        grid.Columns.Add(CreatorLabels.Column<ArchiveResult>("作品",188,r=>CreatorLabels.Work(names,r.Collection,r.SiteId),
            r=>$"{CreatorLabels.Work(names,r.Collection,r.SiteId)}\n旧档案编号 {r.SiteId} · 合集编号 {r.Collection}"));
        Column("季","Season",48);Column("集","Episode",48);Column("分类","Status",130);Column("下一步","Next",240);
        Column("平台状态","State",92);Column("合集顺序","Order",126);Column("旧回执","Receipt",80);
        Column("受理日期（上海）","Day",126);Column("历史序号","Index",86);Column("旧档案编号","SiteId",116);
        Column("合集编号","Collection",110);Column("AID","Aid",144);Column("BVID","Bvid",132);
        status.Text="先选择旧流水线业务副本，仅提取已提交的稿件记录。";
        history.Click+=async (_,_)=>await LoadFile(true);
        compare.Click+=async (_,_)=>await LoadFile(false);
        useCapture.Click+=async (_,_)=>await LoadFile(false,true);
        Unloaded+=(_,_)=>{if(!busy&&ledger!=null)Show(ArchiveReconcile.Preview(ledger));};
        account.TextChanged+=(_,_)=>{
            if(ledger!=null&&!busy)Show(ArchiveReconcile.Preview(ledger));
        };
        filter.SelectionChanged+=(_,_)=>grid.ItemsSource=filter.SelectedIndex<=0?
            report?.Rows:report?.Rows.Where(x=>x.Status==(string)filter.SelectedItem).ToArray();
    }
    void Show(ArchiveReport data){
        report=data;
        status.Text=data.Summary;
        filter.ItemsSource=new[]{"全部"}.Concat(data.Rows.Select(x=>x.Status).Distinct()).ToArray();
        filter.SelectedIndex=0;grid.ItemsSource=data.Rows;
    }
    async Task LoadFile(bool legacy,bool fromCapture=false){
        if(busy)return;
        var open=new OpenFileDialog{Title=legacy?"选择 pipeline_state.json 业务副本":"选择脱敏稿件清单",
            Filter=legacy?"流水线业务副本|pipeline_state.json":"稿件清单|*.json",CheckFileExists=true};
        if(!fromCapture&&open.ShowDialog()!=true)return;
        var path=open.FileName;var expected=account.Text.Trim();
        busy=true;
        history.IsEnabled=compare.IsEnabled=useCapture.IsEnabled=account.IsEnabled=filter.IsEnabled=false;
        report=null;grid.ItemsSource=null;filter.ItemsSource=null;
        status.Text="正在核对本机业务字段…";
        try{
            if(legacy){
                ledger=null;
                if(!Path.GetFileName(path).Equals("pipeline_state.json",StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("请仅选择 pipeline_state.json 离线副本。");
                var data=await Task.Run(()=>(Ledger:ArchiveReconcile.ReadLegacy(path),Names:CreatorLabels.OfflineNames()));
                names=data.Names;ledger=data.Ledger;Show(ArchiveReconcile.Preview(ledger));
            }else if(ledger is {} current)
                Show(await Task.Run(()=>{
                    if(!fromCapture)return ArchiveReconcile.Compare(current,path,expected,DateTimeOffset.UtcNow);
                    using var db=new Store(RuntimePaths.Database);
                    return db.CompareCaptured(current,expected);
                }));
        }catch(InvalidDataException ex){status.Text=ex.Message;}
        catch(InvalidOperationException ex){status.Text=ex.Message;}
        catch(Exception ex)when(ex is Microsoft.Data.Sqlite.SqliteException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException){
            status.Text="无法读取本机副本，请核对文件位置、格式与读取权限。";
        }finally{
            busy=false;history.IsEnabled=account.IsEnabled=filter.IsEnabled=true;compare.IsEnabled=useCapture.IsEnabled=ledger!=null;
        }
    }
}
