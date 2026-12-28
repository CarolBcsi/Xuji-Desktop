using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Microsoft.Win32;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed class MigrationAuditWindow : Window {
    readonly Button pick=ActionButton("选择隔离副本"),refresh=ActionButton("重新审计"),save=ActionButton("导出脱敏摘要"),cancel=ActionButton("取消");
    readonly ComboBox view=new(){Width=145,ItemsSource=new[]{"分类对数","附账勾稽","未覆盖与差异","未决旧稿","本机范围"},SelectedIndex=0};
    readonly ComboBox filter=new(){Width=130};
    readonly TextBox search=new(){Width=180,MaxLength=100,ToolTip="本机查找，不改变导出范围"};
    readonly TextBlock status=Text(),counts=Text(),guide=Text();
    readonly DataGrid grid=new(){CanUserAddRows=false,IsReadOnly=true,AutoGenerateColumns=false,HeadersVisibility=DataGridHeadersVisibility.Column};
    string? directory;
    MigrationAuditReport? report;
    CancellationTokenSource? busy;
    static TextBlock Text(string message="")=>new(){Text=message,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(4)};
    static Button ActionButton(string content)=>new(){Content=content,Padding=new Thickness(10,5,10,5)};
    static WrapPanel Row(params FrameworkElement[] controls){
        var line=new WrapPanel();
        foreach(var item in controls){item.Margin=new Thickness(4);item.VerticalAlignment=VerticalAlignment.Center;line.Children.Add(item);}
        return line;
    }

    public MigrationAuditWindow():this(null){}
    public MigrationAuditWindow(string? path){
        Title="迁移审计 · 只读核对";
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        Width=1010;Height=680;MinWidth=680;MinHeight=500;
        directory=path;
        var panel=new DockPanel{Margin=new Thickness(12)};
        var top=new StackPanel();
        top.Children.Add(Text("停机后选择隔离副本。只核对本机，不写旧账、不代签、不创建任务。明细仅在本机查看，分享请用脱敏摘要。"));
        top.Children.Add(Row(pick,refresh,save,cancel));
        top.Children.Add(status);
        top.Children.Add(counts);
        top.Children.Add(Row(view,filter,Text("筛选"),search));
        top.Children.Add(guide);
        DockPanel.SetDock(top,Dock.Top);
        panel.Children.Add(top);
        panel.Children.Add(grid);
        Content=panel;
        save.IsEnabled=cancel.IsEnabled=false;
        refresh.IsEnabled=path!=null;
        status.Text="等待选择已隔离的副本。";
        pick.Click+=async (_,_)=>{
            var picker=new OpenFolderDialog{Title="选择含监控及流水线的隔离副本根目录"};
            if(picker.ShowDialog(this)!=true)return;
            directory=picker.FolderName;
            await Run(false);
        };
        refresh.Click+=async (_,_)=>await Run(false);
        save.Click+=async (_,_)=>await Run(true);
        cancel.Click+=(_,_)=>busy?.Cancel();
        view.SelectionChanged+=(_,_)=>{search.Clear();Configure();};
        filter.SelectionChanged+=(_,_)=>Display();
        search.TextChanged+=(_,_)=>Display();
        Loaded+=async (_,_)=>{if(directory!=null)await Run(false);};
        Closing+=(_,e)=>{
            if(busy==null)return;
            e.Cancel=true;
            busy.Cancel();
            status.Text="正在取消，请完成后再关闭。";
        };
        Configure();
    }

    void Configure(){
        grid.Columns.Clear();
        var wrapped=new Style(typeof(TextBlock));
        wrapped.Setters.Add(new Setter(TextBlock.TextWrappingProperty,TextWrapping.Wrap));
        wrapped.Setters.Add(new Setter(TextBlock.MarginProperty,new Thickness(4)));
        void Columns(params (string Name,string Property,int Width)[] columns){
            foreach(var (name,prop,width) in columns)
                grid.Columns.Add(new DataGridTextColumn{Header=name,Binding=new Binding(prop),ElementStyle=wrapped,
                    Width=columns.Length>4?new DataGridLength(width,DataGridLengthUnitType.Star):
                        width==0?new DataGridLength(1,DataGridLengthUnitType.Star):new DataGridLength(width),
                    MinWidth=columns.Length>4?Math.Max(name.Length*14+20,prop is "Kind" or "Group"?82:52):75});
        }
        switch(view.SelectedIndex){
            case 0:
                guide.Text="副本 = 一致 + 源独有 + 冲突；本机 = 一致 + 本机独有 + 冲突。孤儿单列，不累加。未覆盖不等于空账。";
                Columns(("分类","Kind",125),("覆盖","Coverage",110),("副本","Source",78),("本机","Target",78),("一致","Matched",78),
                    ("源独有","SourceOnly",85),("本机独有","TargetOnly",90),("冲突","Conflicts",78),("孤儿","Orphans",78));
                break;
            case 1:
                guide.Text="副本预期与本机附账按键核对。悬空表示本机缺对应原账或隔离标记；各异常可重叠，不据此补写。";
                Columns(("来源","Group",145),("预期","Expected",85),("本机","Stored",85),("已勾稽","Matched",85),("缺附账","Missing",85),
                    ("悬空","Unanchored",85),("冲突","Conflict",85),("本机独有","TargetOnly",105));
                break;
            default:
                guide.Text=view.SelectedIndex switch{
                    2=>"仅本机显示。缺失文件请核对副本；冲突和目标独有保留现状。孤儿请到“孤儿复核”逐条确认。",
                    3=>"列出任一侧待核实或存在冲突的旧流水。旧状态为来源记录，不是本机平台回执。",
                    _=>"只统计本机已有队列及模拟账记录，含已结束项，不是待执行数。不会从旧流水生成任务。"
                };
                Columns(("类别","Group",105),("编号 / 范围","Key",175),("状态","Result",105),("核对说明","Detail",0));
                break;
        }
        filter.IsEnabled=view.SelectedIndex is 2 or 3;
        var rows=view.SelectedIndex==2?report?.Findings:report?.History;
        filter.ItemsSource=(rows??[]).Select(x=>x.Result).Distinct().Order().Prepend("全部状态").ToArray();
        filter.SelectedIndex=0;
        Display();
    }
    void Display(){
        if(report==null){grid.ItemsSource=null;return;}
        var s=report.Summary;
        var q=search.Text.Trim();
        bool Match(string text)=>text.Contains(q,StringComparison.OrdinalIgnoreCase);
        if(view.SelectedIndex==0){grid.ItemsSource=s.Ledgers.Where(x=>Match(x.Kind+" "+x.Coverage)).ToArray();return;}
        if(view.SelectedIndex==1){grid.ItemsSource=s.Links.Where(x=>Match(x.Group)).ToArray();return;}
        MigrationDiff[] rows=view.SelectedIndex switch{
            2=>report.Findings,
            3=>report.History,
            _=>[
                new("旧稿","旧流水",s.PendingHistory+" 待核",$"副本旧提交 {s.SubmittedHistory} 条，不计入模拟受理。"),
                new("本机","离线队列","已停机",$"演练任务 {s.Local.Jobs} · 接收 {s.Local.Intakes} · 出片 {s.Local.Renders}"),
                new("本机","模拟投稿",s.Local.LocalSubmissions+" 条",$"模拟受理 {s.Local.SimulatedAccepted} 条。{s.Local.Status}"),
                new("隔离复核","本机事件",s.ReviewBlocked?"核对受阻":"只读",$"保留隔离 {s.ReviewConfirmed} · 待复核 {s.ReviewPending} · 依据异常 {s.ReviewInvalid}")
            ]
        };
        grid.ItemsSource=rows.Where(x=>(!filter.IsEnabled||filter.SelectedIndex<=0||x.Result==(string)filter.SelectedItem)
            &&Match($"{x.Group} {x.Key} {x.Result} {x.Detail}")).ToArray();
    }

    async Task Run(bool export){
        if(directory==null||busy!=null||export&&report==null)return;
        var path=directory;
        var previous=report;
        using var cts=MediaWorkScope.Link();
        busy=cts;
        pick.IsEnabled=refresh.IsEnabled=save.IsEnabled=false;
        cancel.IsEnabled=true;
        report=null;
        counts.Text="";
        grid.ItemsSource=null;
        status.Text=export?"正在复核来源、资料库和复核事件，随后导出…":"正在只读核对副本…";
        try{
            if(export){
                var file=await Task.Run(()=>{
                    using var db=new Store(RuntimePaths.Database);
                    return db.ExportMigrationAudit(path,Path.Combine(RuntimePaths.Data,"reports","migration-audit"),previous!.Fingerprint,cts.Token);
                },cts.Token);
                report=previous!;
                status.Text="已导出全量脱敏摘要（不受筛选影响）："+file;
            }else{
                report=await Task.Run(()=>{
                    using var db=new Store(RuntimePaths.Database);
                    return db.AuditMigration(path,cts.Token);
                },cts.Token);
                status.Text="只读核对完成，未签收。快照 "+report.Fingerprint[..16];
                search.Clear();
            }
            var s=report.Summary;
            counts.Text=$"文件 {s.Files} · 缺失项 {s.MissingFiles} · 番库 {s.SourceShows}/{s.TargetShows} · 流水 {s.SourceHistory}/{s.TargetHistory} · 未决 {s.PendingHistory} · 源待入账 {s.NotImported} · 冲突 {s.Conflicts} · 孤儿 {s.Orphans} · 目标独有 {s.TargetOnly}";
            Configure();
        }catch(OperationCanceledException){status.Text="已取消，请重新审计。";}
        catch(Exception ex){status.Text="未完成："+ex.Message;}
        finally{
            busy=null;
            cancel.IsEnabled=false;
            pick.IsEnabled=refresh.IsEnabled=true;
            save.IsEnabled=report!=null;
        }
    }
}
