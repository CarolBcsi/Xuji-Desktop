using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Xuji.Core;
namespace Xuji.Desktop;

public sealed class CapturePanel:UserControl {
    public event Action<string,CapturePosition>? CheckRequested;
    readonly Button inspect=new(){Content="查重选中集",IsEnabled=false,ToolTip="选中下方一行，带入公开 UID 和季集并核对。"};
    public void Prefill(string account){
        work?.Cancel();
        uid.Text=account;count.Text="";
        Reset("已带入目标 UID。可载入本轮，或填写账号合集总数并新建轮次。");
    }
    readonly TextBox uid=new(){Name="CaptureUid",IsUndoEnabled=false,Width=142,MaxLength=16};
    readonly TextBox count=new(){Name="CaptureCount",Width=64,MaxLength=6};
    readonly Button begin=new(){Content="新建轮次"},resume=new(){Content="载入本轮"},pages=new(){Content="导入稿件页"},
        groups=new(){Content="导入合集明细"},export=new(){Content="导出核对清单"},stop=new(){Content="取消读取"};
    readonly Button pastePage=new(){Content="粘贴稿件页…"},pasteSet=new(){Content="粘贴合集成员…"},reasons=new(){Content="退回原因与历史…"};
    readonly CheckBox replace=new(){Content="替换同页或同合集",VerticalAlignment=VerticalAlignment.Center};
    readonly CheckBox issues=new(){Content="只看未入集或错序",VerticalAlignment=VerticalAlignment.Center};
    readonly TextBlock progress=new(){Name="CaptureProgress",TextWrapping=TextWrapping.Wrap,FontWeight=FontWeights.SemiBold};
    readonly TextBlock hint=new(){Name="CaptureHint",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,8)};
    readonly DataGrid table=new(){Name="CaptureTable",IsReadOnly=true,AutoGenerateColumns=false,CanUserAddRows=false,
        MinHeight=96,HeadersVisibility=DataGridHeadersVisibility.Column};
    readonly DataGrid delta=new(){Name="CaptureChanges",AutoGenerateColumns=false,IsReadOnly=true,CanUserAddRows=false,
        HeadersVisibility=DataGridHeadersVisibility.Column,MaxHeight=132,Visibility=Visibility.Collapsed};
    readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromSeconds(10)};
    CaptureView? data;
    CancellationTokenSource? work;
    long revision;
    public CapturePanel(){
        NameScope.SetNameScope(this,new NameScope());
        foreach(var field in new FrameworkElement[]{uid,count,progress,hint,table,delta})RegisterName(field.Name,field);
        var panel=new DockPanel{Margin=new Thickness(13)};
        var top=new StackPanel();
        top.Children.Add(new TextBlock{Text="稿件分页与合集成员  ·  本机核对",FontSize=18,FontWeight=FontWeights.SemiBold});
        top.Children.Add(new TextBlock{Text="可直接粘贴稿件页和合集成员，或导入 CSV / TSV。只核对本机记录，不改动线上内容。",
            TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,7)});
        void Bar(params object[] parts){
            var line=new WrapPanel();
            foreach(var part in parts){
                var e=part as FrameworkElement??new TextBlock{Text=(string)part,VerticalAlignment=VerticalAlignment.Center};
                e.Margin=new Thickness(0,0,8,6);line.Children.Add(e);
            }
            top.Children.Add(line);
        }
        Bar("公开 UID",uid,"账号合集总数",count,begin,resume,stop);
        Bar(pages,groups,replace,export,issues,inspect);
        Bar(pastePage,pasteSet,reasons);
        async Task OpenCapture(int mode){
            if(work!=null||data==null)return;
            var session=data.Session;
            Window editor=mode==2?new CreatorReasonsWindow(session):new CreatorRowsWindow(session,mode==1);
            editor.Owner=Window.GetWindow(this);
            editor.ShowDialog();
            await LoadCurrent();
        }
        pastePage.Click+=async (_,_)=>await OpenCapture(0);
        pasteSet.Click+=async (_,_)=>await OpenCapture(1);
        reasons.Click+=async (_,_)=>await OpenCapture(2);
        table.SelectionChanged+=(_,_)=>inspect.IsEnabled=work==null&&data?.Assessment.Complete==true&&table.SelectedItem is CapturePosition;
        inspect.Click+=(_,_)=>{
            if(work==null&&data?.Assessment.Complete==true&&table.SelectedItem is CapturePosition row)
                CheckRequested?.Invoke(data.Session.Account,row);
        };
        top.Children.Add(new Expander{Header="查看文件表头与采集要求",Content=new TextBox{IsReadOnly=true,
            TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,MaxHeight=112,
            Text="稿件页："+CaptureImport.PageHeader+"\n合集明细："+CaptureImport.CollectionHeader+
                "\nUTF-8，采集时间包含时区，最早一份不超过 40 分钟，同轮跨度不超过 20 分钟。位置从 1 开始。只有具备全部页与合集明细才可供离线查重。"}});
        top.Children.Add(progress);top.Children.Add(hint);
        foreach(var (name,key,width) in new[]{("与上轮对照","Kind",108),("目标","Target",237),("AID","Aid",107),("BVID","Bvid",148),("处理","Action",185)})
            delta.Columns.Add(new DataGridTextColumn{Header=name,Binding=new Binding(key),Width=width});
        top.Children.Add(delta);
        DockPanel.SetDock(top,Dock.Top);panel.Children.Add(top);
        foreach(var (title,key,size) in new[]{("核对结果","Action",96),("合集 ID","Collection",88),("旧档案编号","SiteId",207),
            ("季集","Part",98),("稿件","State",68),("原位置","Current",70),("建议位置","Proposed",86),("AID","Aid",99),("BVID","Bvid",132)})
            table.Columns.Add(new DataGridTextColumn{Header=title,Binding=new Binding(key),Width=size,
                ElementStyle=new Style(typeof(TextBlock)){Setters={new Setter(ToolTipProperty,new Binding(key))}}});
        panel.Children.Add(table);Content=panel;
        uid.TextChanged+=(_,_)=>Reset("输入公开 UID 后载入本轮；首次使用请填写合集总数并新建。");
        count.TextChanged+=(_,_)=>{if(work==null&&data!=null)Reset("总数已修改。新建轮次或载入本轮恢复原值。");};
        begin.Click+=async (_,_)=>{
            if(!int.TryParse(count.Text,out var total)||total<1){hint.Text="请填写账号实际合集总数。";return;}
            var id=uid.Text;
            try{
                using var db=new Store(RuntimePaths.Database);
                if(db.CurrentCapture(id)!=null&&MessageBox.Show(Window.GetWindow(this),"将保留上次记录，但不再用于当前核对。确定新建轮次？",
                    "新建轮次",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            }catch(Exception){hint.Text="请核实公开 UID 与本机数据。";return;}
            await Run((db,_)=>{db.BeginCapture(id,total);return (db.CaptureOverview(id),"已建立新轮次。");});
        };
        resume.Click+=async (_,_)=>await LoadCurrent();
        pages.Click+=async (_,_)=>await Pick(false);
        groups.Click+=async (_,_)=>await Pick(true);
        export.Click+=async (_,_)=>{
            if(data==null)return;
            var session=data.Session;
            var save=new SaveFileDialog{Title="导出本机核对清单（含公开 ID，请妥善保管）",Filter="JSON|*.json",
                FileName="离线核对-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+".json",AddToRecent=false,OverwritePrompt=false};
            if(save.ShowDialog(Window.GetWindow(this))!=true)return;
            var destination=save.FileName;
            await Run((db,_)=>{db.ExportCapture(session,destination);return (db.CaptureOverview(session.Account),"已导出本机 JSON，未变更平台。");});
        };
        stop.Click+=(_,_)=>work?.Cancel();
        issues.Checked+=(_,_)=>Draw();issues.Unchecked+=(_,_)=>Draw();
        timer.Tick+=(_,_)=>{
            if(work!=null||data==null||!data.Assessment.Complete)return;
            try{
                using var db=new Store(RuntimePaths.Database);
                if(db.CaptureStamp(uid.Text)!=data.Stamp){Reset("本轮已变化，请重新载入。");return;}
            }catch(Exception){Reset("档案不可用，请重新载入。");return;}
            var first=data.Session.Pages.Select(x=>x.Captured).Concat(data.Session.Collections.Select(x=>x.Captured)).Min();
            if(DateTimeOffset.UtcNow-first>TimeSpan.FromMinutes(40))Reset("证据已超过 40 分钟，须重新采集。");
        };
        Loaded+=(_,_)=>timer.Start();
        Unloaded+=(_,_)=>{timer.Stop();work?.Cancel();Reset("切换页面后请重新载入本轮。");};
        Reset("输入公开 UID 后载入本轮；首次使用请填写合集总数并新建。");
    }
    void Controls(){
        var idle=work==null;
        uid.IsEnabled=count.IsEnabled=begin.IsEnabled=resume.IsEnabled=idle;
        stop.IsEnabled=!idle;
        pastePage.IsEnabled=pasteSet.IsEnabled=reasons.IsEnabled=pages.IsEnabled=groups.IsEnabled=replace.IsEnabled=idle&&data!=null;
        export.IsEnabled=issues.IsEnabled=idle&&data?.Assessment.Complete==true;
        export.ToolTip=export.IsEnabled?"仅导出已核对的本机数据":"需本轮全部分页与合集通过核验。";
    }
    void Reset(string text){
        revision++;data=null;delta.ItemsSource=null;delta.Visibility=Visibility.Collapsed;progress.Text="";hint.Text=text;table.ItemsSource=null;
        replace.IsChecked=issues.IsChecked=false;Controls();
    }
    void Draw(){
        if(data==null)return;
        table.ItemsSource=issues.IsChecked==true?data.Rows.Where(x=>x.Proposed!=null&&x.Current!=x.Proposed).ToArray():data.Rows;
    }
    async Task LoadCurrent(){
        var id=uid.Text;
        await Run((db,_)=>(db.CaptureOverview(id),""));
    }
    async Task Pick(bool collections){
        if(data==null)return;
        var dialog=new OpenFileDialog{Multiselect=true,Filter="本机表格|*.csv;*.tsv",AddToRecent=false,CheckFileExists=false,DereferenceLinks=false,
            Title=collections?"选择合集明细，一份对应一个合集":"选择稿件分页，一份对应一页"};
        if(dialog.ShowDialog(Window.GetWindow(this))!=true)return;
        var overwrite=replace.IsChecked==true;
        if(overwrite&&MessageBox.Show(Window.GetWindow(this),"确认使用选中表格替换当前轮次同编号的页或合集？不会改变原始文件。","确认替换",
            MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        var paths=dialog.FileNames;
        await ImportFiles(paths,collections,overwrite);
    }
    public async Task ImportFiles(string[] paths,bool collections,bool overwrite){
        if(data==null)return;
        var selected=data.Session;
        await Run((db,token)=>{
            var result=db.ImportCaptureFiles(selected,paths,collections,overwrite,token);
            return (result.View,$"已读 {result.Passed}/{paths.Length} 份。"+string.Join("；",result.Failures.Take(3)));
        });
    }
    async Task Run(Func<Store,CancellationToken,(CaptureView View,string Extra)> read){
        if(work!=null)return;
        using var cts=MediaWorkScope.Link();work=cts;
        Reset("正在核对本机数据…");
        var current=revision;
        try{
            var result=await Task.Run(()=>{using var db=new Store(RuntimePaths.Database);return read(db,cts.Token);},cts.Token);
            if(current!=revision)return;
            if(cts.IsCancellationRequested){Reset("操作已取消，请重新载入。");return;}
            data=result.View;
            delta.ItemsSource=data.Changes;
            delta.Visibility=data.Changes.Length>0?Visibility.Visible:Visibility.Collapsed;
            var s=data.Session;var a=data.Assessment;
            count.Text=s.CollectionCount.ToString();
            var targets=s.Pages.FirstOrDefault();
            progress.Foreground=a.Complete?new SolidColorBrush(Color.FromRgb(8,110,92)):Brushes.SaddleBrown;
            progress.Text=$"轮次 {s.Started.ToLocalTime():MM-dd HH:mm:ss} · 页 {s.Pages.Length}/{targets?.PageCount.ToString()??"?"} · 稿件 {s.Pages.Sum(p=>p.Videos.Length)}/{targets?.Total.ToString()??"?"} · 合集 {s.Collections.Length}/{s.CollectionCount}";
            string Missing<T>(string label,T[] values)=>values.Length>0?$"  {label}：{string.Join("、",values.Take(10))}"+(values.Length>10?" …":""):"";
            hint.Text=result.Extra+" "+a.Message+" "+data.Comparison+Missing("缺页",a.MissingPages)+Missing("缺明细",a.MissingCollections);
            if(!a.Complete)hint.Text+=Missing("已收页码",s.Pages.Select(x=>x.Page).ToArray())+Missing("已收合集",s.Collections.Select(x=>x.Collection).ToArray());
            Draw();
        }catch(OperationCanceledException){if(current==revision)Reset("已取消读取。已提交的单页保留，请载入后重读未完成批次。");}
        catch(Exception e){if(current==revision)Reset(e is InvalidOperationException or InvalidDataException or ArgumentException?e.Message:"本机读取未完成，请核对路径与权限，然后重新载入。");}
        finally{work=null;Controls();}
    }
}
