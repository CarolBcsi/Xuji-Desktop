using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Microsoft.Win32;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed class BackupCompareWindow : Window {
    readonly StackPanel choices=new();
    readonly TextBox first=new(){IsReadOnly=true,VerticalContentAlignment=VerticalAlignment.Center};
    readonly TextBox second=new(){IsReadOnly=true,VerticalContentAlignment=VerticalAlignment.Center};
    readonly CheckBox restore=new(){Content="右侧是左侧的隔离还原副本（要求已停止、代次加一、就绪任务转暂停）",Margin=new Thickness(0,8,0,10)};
    readonly CheckBox differences=new(){Content="只看异常差异",VerticalAlignment=VerticalAlignment.Center};
    readonly TextBlock hint=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,10,0,10)};
    readonly DataGrid grid=new(){AutoGenerateColumns=false,IsReadOnly=true,CanUserAddRows=false,HeadersVisibility=DataGridHeadersVisibility.Column};
    readonly Button compare=Btn("开始核对"),export=Btn("导出脱敏摘要"),cancel=Btn("取消核对");
    CancellationTokenSource? pending;
    BackupComparison? result;

    static Button Btn(string name)=>new(){Content=name,Padding=new Thickness(12,5,12,5),Margin=new Thickness(0,3,9,3)};
    public BackupCompareWindow(){
        Title="备份比对 · 只读验收";WindowStartupLocation=WindowStartupLocation.CenterOwner;
        Width=Math.Min(860,SystemParameters.WorkArea.Width);Height=Math.Min(690,SystemParameters.WorkArea.Height);
        MinWidth=Math.Min(640,Width);MinHeight=Math.Min(480,Height);
        var root=new DockPanel{Margin=new Thickness(18)};Content=root;
        var top=new StackPanel();DockPanel.SetDock(top,Dock.Top);root.Children.Add(top);
        top.Children.Add(new TextBlock{Text="快照与隔离副本核对",FontSize=21,FontWeight=FontWeights.SemiBold});
        top.Children.Add(new TextBlock{Text="选择两个含 snapshot.json 的完整备份目录。只读核对，不切换资料库、不恢复任务。",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,5,0,8)});
        top.Children.Add(choices);
        void Picker(string label,TextBox field){
            var row=new DockPanel();
            var choose=Btn(label);row.Children.Add(choose);row.Children.Add(field);choices.Children.Add(row);
            choose.Click+=(_,_)=>{
                var folder=Path.Combine(RuntimePaths.Data,field==second&&restore.IsChecked==true?"isolated-restores":"backups");
                var pick=new OpenFolderDialog{Title=label,Multiselect=false};
                if(Directory.Exists(folder))pick.InitialDirectory=folder;
                if(pick.ShowDialog(this)==true){field.Text=pick.FolderName;Reset();}
            };
        }
        Picker("左侧 · 原始快照",first);Picker("右侧 · 对照目录",second);
        choices.Children.Add(restore);restore.Click+=(_,_)=>Reset();
        var actions=new WrapPanel();top.Children.Add(actions);
        actions.Children.Add(compare);actions.Children.Add(export);actions.Children.Add(cancel);actions.Children.Add(differences);
        compare.Click+=(_,_)=>Run(null);
        export.Click+=(_,_)=>{
            var save=new SaveFileDialog{Title="另存脱敏摘要（不覆盖）",FileName=$"备份核对-{DateTime.Now:yyyyMMdd-HHmmss}.txt",Filter="纯文本|*.txt",DefaultExt=".txt"};
            if(save.ShowDialog(this)==true)Run(save.FileName);
        };
        cancel.Click+=(_,_)=>{pending?.Cancel();cancel.IsEnabled=false;hint.Text="已申请取消，正在释放只读文件…";};
        Closed+=(_,_)=>pending?.Cancel();
        top.Children.Add(hint);
        void Column(string title,string field,double width)=>grid.Columns.Add(new DataGridTextColumn{
            Header=title,Binding=new Binding(field),Width=new DataGridLength(width,DataGridLengthUnitType.Star)
        });
        Column("资料库","Database",1);Column("业务表","Table",1.4);Column("左侧","Before",1);Column("右侧","After",1);Column("结论","Description",1.8);
        root.Children.Add(grid);differences.Click+=(_,_)=>ShowRows();Reset();
    }
    void ShowRows()=>grid.ItemsSource=differences.IsChecked==true?
        result?.Tables.Where(x=>x.Change is not (BackupChange.Same or BackupChange.Expected)).ToArray():result?.Tables;
    void Refresh(){
        choices.IsEnabled=pending==null;cancel.IsEnabled=pending!=null;
        compare.IsEnabled=pending==null&&first.Text!=""&&second.Text!="";
        export.IsEnabled=pending==null&&result!=null;
    }
    void Reset(){
        result=null;ShowRows();Refresh();
        hint.Text="核对包含表数量及内容；摘要隐藏路径、原始记录及非标准表名。";
    }
    async void Run(string? output){
        if(pending!=null)return;
        var previous=result;
        using var cts=MediaWorkScope.Link();pending=cts;Refresh();
        result=null;ShowRows();hint.Text="正在固定快照、检查清单及逐表核对，请稍候…";
        try{
            if(output==null)result=await BackupCompare.Compare(first.Text,second.Text,restore.IsChecked==true,cts.Token);
            else{await BackupCompare.Export(first.Text,second.Text,previous!,output,cts.Token);result=previous;}
            ShowRows();
            hint.Text=(output==null?"":"已另存脱敏报告。")+(result!.Matched?"核对一致":"发现差异，请核实")+" · "+result.Pairing+"\n"+result.Control;
        }catch(Exception)when(cts.IsCancellationRequested){hint.Text="已取消，未更改快照。";}
        catch(InvalidDataException e){hint.Text="未通过核验："+e.Message;}
        catch(InvalidOperationException e){hint.Text="核对中断："+e.Message;}
        catch(Exception){hint.Text="操作未完成。请核对目录、链接、文件占用及清单，报告请另选快照外的新文件。";}
        finally{pending=null;Refresh();}
    }
}
