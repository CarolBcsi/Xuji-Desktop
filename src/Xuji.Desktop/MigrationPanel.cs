using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Microsoft.Win32;
using Xuji.Core;
namespace Xuji.Desktop;

public sealed class MigrationPanel : UserControl {
    readonly Button review=new(){Content="孤儿复核"};
    readonly Button archived=new(){Content="本机历史语义"};
    readonly Button browse=new(){Content="选择副本并预检"};
    readonly Button commit=new(){Content="合并无冲突项",IsEnabled=false};
    readonly Button cancel=new(){Content="取消",IsEnabled=false};
    readonly Button save=new(){Content="保存核对报告",IsEnabled=false};
    readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(4,8,4,8)};
    readonly DataGrid table=new(){Name="MigrationAuditGrid",AutoGenerateColumns=false,IsReadOnly=true,CanUserAddRows=false};
    readonly ComboBox filter=new(){Width=146,Margin=new Thickness(0,2,8,5)};
    readonly ComboBox category=new(){Width=130,Margin=new Thickness(0,2,8,5)};
    readonly TextBox search=new(){Width=145,Margin=new Thickness(0,2,8,5),ToolTip="搜索编号、状态或摘要"};
    string? folder;
    MigrationReport? report;
    CancellationTokenSource? current;

    public MigrationPanel(){
        var root=new DockPanel{Margin=new Thickness(12)};
        var head=new StackPanel();
        head.Children.Add(new TextBlock{
            Text="请选择含 02-追番监控 和 01-B站投稿流水线 的离线备份根目录。导入番库、偏好和历史业务账。历史只留档待核实，不覆盖冲突，不启动任务。",TextWrapping=TextWrapping.Wrap});
        var bar=new WrapPanel();
        archived.Click+=(_,_)=>{
            if(current!=null)return;
            try{
                using var db=new Store(RuntimePaths.Database);
                var rows=db.MigrationSemantics().ToArray();
                folder=null;
                report=new MigrationReport("",[],[],0,0,0,0,false){Semantics=rows};
                commit.IsEnabled=save.IsEnabled=false;
                search.Clear();
                filter.SelectedIndex=5;
                filter.IsEnabled=false;
                category.ItemsSource=rows.Select(x=>x.Group).Distinct().Order().Prepend("全部类别").ToArray();
                category.SelectedIndex=0;
                Display();
                status.Text=$"本机已留档 {rows.Length} 条历史语义。只作旧账参考，不代表当前权限、审核或剔除结果。";
            }catch(Exception ex){status.Text="历史查询失败："+ex.Message;}
        };
        review.Click+=(_,_)=>{
            if(current!=null)return;
            new MigrationReviewWindow(report==null?null:folder){Owner=Window.GetWindow(this)}.ShowDialog();
        };
        var audit=new Button{Content="迁移对账"};
        audit.Click+=(_,_)=>{if(current==null)new MigrationAuditWindow(report==null?null:folder){Owner=Window.GetWindow(this)}.ShowDialog();};
        foreach(var b in new[]{browse,commit,cancel,save,archived,review,audit}){
            b.Padding=new Thickness(10,5,10,5);
            b.Margin=new Thickness(0,8,8,0);
            bar.Children.Add(b);
        }
        head.Children.Add(bar);
        head.Children.Add(status);
        var filters=new WrapPanel();
        filter.ItemsSource=new[]{"分类汇总","逐条核对","冲突与孤儿","缺失与复核","源文件","历史语义"};
        filter.SelectedIndex=0;
        foreach(var field in new Control[]{filter,category,search})filters.Children.Add(field);
        filters.Children.Add(new TextBlock{Text="按编号或状态搜索",VerticalAlignment=VerticalAlignment.Center});
        filter.SelectionChanged+=(_,_)=>{
            if(report!=null){
                var groups=filter.SelectedIndex==5?report.Semantics.Select(x=>x.Group):report.Ledgers.Select(x=>x.Kind).Concat(report.Differences.Select(x=>x.Group));
                category.ItemsSource=groups.Distinct().Order().Prepend("全部类别").ToArray();
                category.SelectedIndex=0;
            }
            Display();
        };
        category.SelectionChanged+=(_,_)=>Display();
        search.TextChanged+=(_,_)=>Display();
        head.Children.Add(filters);
        DockPanel.SetDock(head,Dock.Top);
        root.Children.Add(head);
        var wrapped=new Style(typeof(TextBlock));
        wrapped.Setters.Add(new Setter(TextBlock.TextWrappingProperty,TextWrapping.Wrap));
        wrapped.Setters.Add(new Setter(TextBlock.MarginProperty,new Thickness(3)));
        foreach(var (label,path,width) in new[]{("类别","Group",96),("编号 / 文件","Key",145),("处理","Result",98),("差异与状态","Detail",550)})
            table.Columns.Add(new DataGridTextColumn{Header=label,ElementStyle=wrapped,Binding=new Binding(path),Width=new DataGridLength(width)});
        root.Children.Add(table);
        Content=root;
        browse.Click+=async (_,_)=>{
            var picker=new OpenFolderDialog{Title="选择已隔离的旧库备份目录"};
            if(picker.ShowDialog()!=true)return;
            await PreviewFolder(picker.FolderName);
        };
        commit.Click+=async (_,_)=>{
            if(report==null||folder==null)return;
            if(MessageBox.Show($"向离线库新增 {report.Added} 条；冲突 {report.Conflicts} 条不覆盖。另计历史语义新增 {report.SemanticAdded} 条、冲突 {report.SemanticConflicts} 条。未关联历史仅隔离留档。请先备份新库。继续？",
                "确认离线合并",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)==MessageBoxResult.Yes)
                await Run(report.Fingerprint);
        };
        cancel.Click+=(_,_)=>current?.Cancel();
        save.Click+=(_,_)=>{
            if(report==null)return;
            try{
                var path=Path.Combine(RuntimePaths.Data,"reports");
                Directory.CreateDirectory(path);
                var file=Path.Combine(path,"migration-"+Guid.NewGuid().ToString("N")+".json");
                using(var stream=new FileStream(file,FileMode.CreateNew,FileAccess.Write))
                    JsonSerializer.Serialize(stream,report,new JsonSerializerOptions{WriteIndented=true,Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping});
                status.Text="已保存核对报告："+file;
            }catch(Exception ex){status.Text="保存失败："+ex.Message;}
        };
    }

    internal Task PreviewFolder(string path){
        if(current!=null)return Task.CompletedTask;
        folder=path;
        return Run(null);
    }
    void Display(){
        if(report==null)return;
        var rows=filter.SelectedIndex switch {
            0=>report.Ledgers.Select(x=>new MigrationDiff(x.Kind,$"源 {x.Source} / 目标 {x.Target}",$"新增 {x.New}",
                $"相同 {x.Identical} · 冲突 {x.Conflicts} · 孤儿 {x.Orphans} · 仅留档")),
            2=>report.Differences.Where(x=>x.Result is "冲突" or "孤儿"),
            3=>report.Differences.Where(x=>x.Result is "缺失" or "复核" or "目标独有"),
            4=>report.Files.Select(x=>new MigrationDiff("源文件",x.Name,x.Rows+" 条",x.Sha256)),
            5=>report.Semantics.AsEnumerable(),
            _=>report.Differences.AsEnumerable()
        };
        category.IsEnabled=filter.SelectedIndex!=4;
        if(category.IsEnabled&&category.SelectedIndex>0)rows=rows.Where(x=>x.Group==(string)category.SelectedItem);
        var query=search.Text.Trim();
        table.ItemsSource=rows.Where(x=>query==""||$"{x.Group} {x.Key} {x.Result} {x.Detail}".Contains(query,StringComparison.OrdinalIgnoreCase)).ToArray();
    }
    async Task Run(string? proof){
        if(folder==null||current!=null)return;
        var path=folder;
        using var cts=MediaWorkScope.Link();
        current=cts;
        review.IsEnabled=archived.IsEnabled=browse.IsEnabled=commit.IsEnabled=save.IsEnabled=false;
        filter.IsEnabled=true;
        cancel.IsEnabled=true;
        report=null;
        table.ItemsSource=null;
        status.Text=proof==null?"正在只读预检副本…":"重算指纹并合并到本机离线库…";
        try{
            var result=await Task.Run(()=>{
                using var db=new Store(RuntimePaths.Database);
                return proof==null?db.PreviewMigration(path,cts.Token):db.CommitMigration(path,proof,cts.Token);
            });
            report=result;
            search.Clear();
            category.ItemsSource=result.Ledgers.Select(x=>x.Kind).Concat(result.Differences.Select(x=>x.Group)).Distinct().Order().Prepend("全部类别").ToArray();
            category.SelectedIndex=0;
            filter.SelectedIndex=result.Ledgers.Length>0?0:1;
            Display();
            status.Text=$"{(result.Committed?"已合并":"预检")} · 源 / 目标：番库 {result.SourceShows} / {result.TargetShows}，历史 {result.SourceHistory} / {result.TargetHistory}。新增 {result.Added}，冲突 {result.Conflicts}，孤儿 {result.Orphans}，流水待核实 {result.Review}。扩展账 {result.Ledgers.Sum(c=>c.Source)} 条均需核实，缺失 {result.Differences.Count(x=>x.Result=="缺失")} 项。历史语义另计：新增 {result.SemanticAdded}，冲突 {result.SemanticConflicts}，仅留档。";
            commit.IsEnabled=!result.Committed&&(result.Added>0||result.SemanticAdded>0);
            save.IsEnabled=true;
        }catch(OperationCanceledException){status.Text="已取消，未提交";}
        catch(Exception ex){status.Text="未合并："+ex.Message;}
        finally{current=null;cancel.IsEnabled=false;review.IsEnabled=archived.IsEnabled=browse.IsEnabled=true;}
    }
}
