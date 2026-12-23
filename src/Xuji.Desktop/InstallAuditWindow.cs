using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Microsoft.Win32;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed class InstallAuditWindow:Window {
    readonly Button read=Command("核对当前安装"),compare=Command("对比安装包"),save=Command("导出匿名摘要"),stop=Command("取消核对");
    readonly TextBlock summary=Info("选择“核对当前安装”，逐项检查程序与后台。版本对比需同目录的安装包、payload.csv 和 SHA256.txt。");
    readonly TextBox notice=new(){IsReadOnly=true,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,10,0,0),Padding=new Thickness(8),MaxHeight=92,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
    readonly ComboBox category=new(){SelectedIndex=0,Width=144,ItemsSource=new[]{"全部结果","本机异常","版本对比","后台","桌面","运行依赖","目录检查"}};
    readonly TextBox search=new(){Width=175,Margin=new Thickness(6,0,0,0),Padding=new Thickness(5),ToolTip="按组件或差异搜索"};
    readonly DataGrid grid=new(){AutoGenerateColumns=false,CanUserAddRows=false,IsReadOnly=true,HeadersVisibility=DataGridHeadersVisibility.Column};
    CancellationTokenSource? pending;
    internal InstallCheck? Result{get;private set;}
    internal bool Busy=>pending!=null;
    readonly string root;
    readonly string? version;
    string? package;
    static Button Command(string name)=>new(){Content=name,Padding=new Thickness(11,6,11,6),Margin=new Thickness(0,6,8,6)};
    static TextBlock Info(string value)=>new(){Text=value,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,6)};
    public InstallAuditWindow():this(AppContext.BaseDirectory,Store.InstalledVersion){}
    internal InstallAuditWindow(string directory,string? installed){
        root=directory;version=installed;
        Title="安装核对与升级预览";Width=900;Height=590;MinWidth=660;MinHeight=460;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        FontFamily=new System.Windows.Media.FontFamily("Microsoft YaHei UI");FontSize=14;
        var panel=new DockPanel{Margin=new Thickness(18)};
        var top=new StackPanel();
        top.Children.Add(new TextBlock{Text="程序文件核对",FontWeight=FontWeights.Bold,FontSize=19});
        top.Children.Add(Info("仅读取程序目录及你选择的发布材料，不检查个人资料、不执行安装或删除。清单一致不代表签名可信，也不代表已注册安装。"));
        var bar=new WrapPanel();
        foreach(var b in new[]{read,compare,save,stop})bar.Children.Add(b);
        top.Children.Add(bar);top.Children.Add(summary);
        var tools=new WrapPanel{Margin=new Thickness(0,2,0,8)};
        tools.Children.Add(category);tools.Children.Add(new TextBlock{Text="    查找",VerticalAlignment=VerticalAlignment.Center});tools.Children.Add(search);
        top.Children.Add(tools);
        DockPanel.SetDock(top,Dock.Top);panel.Children.Add(top);
        notice.Text="出现差异时，先核对版本和安装包来源。升级前退出并停止后台，备份整个资料目录。";
        DockPanel.SetDock(notice,Dock.Bottom);panel.Children.Add(notice);
        foreach(var (title,property,width) in new[]{("模块","Module",.85),("相对位置","Path",2.4),("结果","Result",1.25),("处理建议","Advice",2.1)}){
            var style=new Style(typeof(TextBlock));
            style.Setters.Add(new Setter(TextBlock.TextWrappingProperty,TextWrapping.Wrap));
            style.Setters.Add(new Setter(TextBlock.MarginProperty,new Thickness(5)));
            grid.Columns.Add(new DataGridTextColumn{Header=title,Binding=new Binding(property),Width=new DataGridLength(width,DataGridLengthUnitType.Star),ElementStyle=style});
        }
        panel.Children.Add(grid);Content=panel;
        read.Click+=async (_,_)=>await Inspect(null);
        compare.Click+=async (_,_)=>{
            var picker=new OpenFileDialog{Filter="序集 x64 安装包|Xuji-Offline-*-x64.msi",Title="选择要与当前版本比较的受信发布包（只读）"};
            if(picker.ShowDialog(this)==true)await Inspect(picker.FileName);
        };
        save.Click+=async (_,_)=>await Inspect(package,true);
        stop.Click+=(_,_)=>pending?.Cancel();
        Closed+=(_,_)=>pending?.Cancel();
        category.SelectionChanged+=(_,_)=>Filter();search.TextChanged+=(_,_)=>Filter();
        stop.IsEnabled=save.IsEnabled=false;
        if(version==null){read.IsEnabled=compare.IsEnabled=false;summary.Text="本地开发版无发布清单。请在完整安装版中使用本功能。";}
    }
    void Filter(){
        if(Result is not {} report)return;
        var filter=category.SelectedItem as string;
        var chosen=report.Rows.Where(x=>filter switch{"本机异常"=>x.Module!="版本对比","全部结果" or null=>true,_=>filter==x.Module})
            .Where(x=>(x.Path+" "+x.Result).Contains(search.Text.Trim(),StringComparison.OrdinalIgnoreCase)).ToArray();
        grid.ItemsSource=chosen;
        summary.Text=report.Summary+$" · 当前显示 {chosen.Length} 条";
    }
    internal async Task Inspect(string? msi,bool export=false){
        if(Busy||version==null)return;
        var old=Result;
        using var work=MediaWorkScope.Link();
        pending=work;
        try{
            save.IsEnabled=compare.IsEnabled=read.IsEnabled=false;stop.IsEnabled=true;
            Result=null;grid.ItemsSource=null;
            summary.Text=export?"重新校验报告依据…":"正在逐项比对…";
            notice.Text="核对期间请勿安装、更新或修改程序文件。";
            if(export){
                if(old==null||msi!=package)throw new InvalidOperationException("请先核对程序。");
                var output=await Task.Run(()=>InstallAudit.WriteReport(root,version,msi,old,RuntimePaths.Data,work.Token));
                notice.Text="已保存匿名摘要（不含文件名及个人路径）："+output;
                Result=old;
            }else{
                var data=await Task.Run(()=>InstallAudit.Scan(root,version,msi,work.Token));
                work.Token.ThrowIfCancellationRequested();
                package=msi;Result=data;
                search.Clear();category.SelectedIndex=0;
                notice.Text=(data.Clean?"本机程序与本地清单一致。":"本机存在异常或未核对项，先核实，勿直接覆盖。")+
                    (msi==null?"":data.Package==version?" 选定同版，请检查是否存在版本差异。":
                    Version.Parse(data.Package)<Version.Parse(version)?" 选定的是旧版，禁止直接降级。":" 选择的是较新版，比较操作不会安装。")+
                    (msi==null?"":" 安装包 SHA-256："+data.PackageHash);
            }
            Filter();
        }catch(OperationCanceledException){summary.Text="已取消核对。";notice.Text="未执行安装或删除。";}
        catch(Exception ex){summary.Text="未完成，请重新核对。";notice.Text=ex.Message;}
        finally{pending=null;compare.IsEnabled=read.IsEnabled=true;save.IsEnabled=Result!=null;stop.IsEnabled=false;}
    }
}
