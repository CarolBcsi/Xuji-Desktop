using System.Windows;
using System.Windows.Controls;
using System.IO;
using Microsoft.Win32;
using Xuji.Core;

namespace Xuji.Desktop;
public partial class RevisionWindow : Window {
    public sealed class Input(Correction item,Action invalidate,string material){
        public Correction Item=>item;
        public string Material=>File==""?material:Path.GetFileName(File);
        public string File {get;set;}="";
        string value="";
        public string Value{get=>value;set{if(this.value==value)return;this.value=value;invalidate();}}
        public RevisionInput Read()=>new(item,File,value);
    }
    CancellationTokenSource? pending;
    RevisionProof[] proofs=[];
    public RevisionWindow(string search=""){
        InitializeComponent();Filter.Text=search;
        foreach(var column in Rows.Columns.OfType<DataGridTextColumn>())
            if(column.Binding is System.Windows.Data.Binding {Path.Path:{} path})column.ElementStyle=MediaSurface.Cell(path);
        Loaded+=(_,_)=>Reload();
        Rows.SelectionChanged+=(_,_)=>Invalidate();
        Filter.TextChanged+=(_,_)=>{Rows.ItemsSource=null;Invalidate();Status.Text="点击刷新候选，按当前原因筛选。";};
        Rights.Checked+=(_,_)=>Confirm.IsEnabled=proofs.Length>0&&pending==null;
        Rights.Unchecked+=(_,_)=>Confirm.IsEnabled=false;
        Closing+=(_,e)=>{if(pending!=null){pending.Cancel();e.Cancel=true;}};
    }
    void Invalidate(){
        if(proofs.Length!=0){Log.ItemsSource=null;Subhead.Text="选项已变化，请重新核对";Status.Text="原确认失效。";}
        proofs=[];Rights.IsChecked=false;Confirm.IsEnabled=false;Details.Text="";
    }
    void Reload(){
        Invalidate();
        try{
            using var db=new Store(RuntimePaths.Database);
            var log=db.RevisionRows();
            var current=db.CorrectionCandidates(Filter.Text);
            Rows.ItemsSource=current.Select(x=>new Input(x,Invalidate,log.Any(y=>y.State=="待补源"&&y.Target.Entry==x.Entry)?"已申请，待选片":x.Material)).ToArray();
            Log.ItemsSource=log.AsEnumerable().Reverse().ToList();
            Subhead.Text="修订记录 · 选择一项查看配方、版本与受理结果";
            Status.Text=current.Count==0?"暂无符合条件的本机模拟稿。":$"{current.Count} 个候选。提交前会再次核验成片和回执。";
        }catch(Exception e){Status.Text=e.Message;Rows.ItemsSource=null;}
    }
    void ShowEntry(object sender,SelectionChangedEventArgs e){
        Details.Text=Log.SelectedItem switch{
            RevisionRow x when x.Proof is {} p=>$"{p.Recipe} · {p.Value} · {p.Version} · 尝试 {x.Attempt}",
            RevisionProof p=>$"{p.Target.Reason} → {p.Value} · {p.File}",_=>""};
    }
    void RefreshClick(object sender,RoutedEventArgs e)=>Reload();
    Input[] Selected(){
        Rows.CommitEdit(DataGridEditingUnit.Cell,true);Rows.CommitEdit(DataGridEditingUnit.Row,true);
        var items=Rows.SelectedItems.Cast<Input>().ToArray();
        if(items.Length is <1 or >50)throw new InvalidOperationException("请选 1–50 行。");
        return items;
    }
    void RequestClick(object sender,RoutedEventArgs e){
        try{
            var targets=Selected().Select(x=>x.Item).ToArray();
            if(MessageBox.Show(this,"确认仅登记以下离线补源请求？不会自动下载或渲染。\n"+string.Join("\n",targets.Select(x=>x.Episode+" "+x.OldId)),
               "确认补源",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            using var db=new Store(RuntimePaths.Database);var count=db.RequestRevisionSources(targets,true);
            Reload();Status.Text=$"已新增 {count} 条补源请求，重复项保持不变。";
        }catch(Exception ex){Status.Text=ex.Message;}
    }
    void ChooseClick(object sender,RoutedEventArgs e){
        try{
            if(Selected() is not [var row])throw new InvalidOperationException("一次仅为一集选片。");
            var dialog=new OpenFileDialog{Title="核对所属番季集："+row.Item.Episode,Filter="本机授权成片|*.mp4"};
            if(dialog.ShowDialog(this)!=true)return;
            Invalidate();row.File=dialog.FileName;Rows.Items.Refresh();Status.Text=row.File;
        }catch(Exception ex){Status.Text=ex.Message;}
    }
    void CoverClick(object sender,RoutedEventArgs e){
        try{
            if(Selected() is not [var row]||row.Item.Field!="封面")throw new InvalidOperationException("请只选一条需要修正封面的稿件。");
            var picker=new OpenFileDialog{Title="选择修正后的封面",Filter="本机封面|*.jpg;*.jpeg;*.png"};
            if(picker.ShowDialog(this)!=true)return;
            row.Value=picker.FileName;Rows.Items.Refresh();Status.Text=picker.FileName;
        }catch(Exception ex){Status.Text=ex.Message;}
    }
    void CancelClick(object sender,RoutedEventArgs e){
        try{
            if(Log.SelectedItem is not RevisionRow row)throw new InvalidOperationException("请点击刷新候选，从修订记录选择工作单。");
            if(MessageBox.Show(this,"取消工作单？保留文件。\n"+row.Label,"取消修订",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            using var db=new Store(RuntimePaths.Database);db.CancelRevision(row);Reload();
        }catch(Exception ex){Status.Text=ex.Message;}
    }
    async void PreviewClick(object sender,RoutedEventArgs e)=>await Run(false);
    async void ConfirmClick(object sender,RoutedEventArgs e)=>await Run(true);
    void Dismiss(object sender,RoutedEventArgs e)=>Close();
    void AbortClick(object sender,RoutedEventArgs e)=>pending?.Cancel();
    async Task Run(bool commit){
        if(pending!=null)return;
        using var cts=pending=MediaWorkScope.Link();
        try{
            var rows=Selected().Select(x=>x.Read()).ToArray();
            var confirmed=proofs;
            if(commit&&(Rights.IsChecked!=true||confirmed.Length==0||!rows.SequenceEqual(confirmed.Select(x=>new RevisionInput(x.Target,x.File,x.Value)))))
                throw new InvalidOperationException("选项有变，请重新核对与确认。");
            Invalidate();
            Rows.IsEnabled=Commands.IsEnabled=Revoke.IsEnabled=Rights.IsEnabled=false;
            Abort.IsEnabled=true;Status.Text="正在核验本机成片指纹、季集与权限…";
            if(commit){
                int count=await Task.Run(async()=>{using var db=new Store(RuntimePaths.Database);return await db.ConfirmRevisions(confirmed,true,cts.Token);});
                Reload();Status.Text=$"已登记 {count} 项，仍为停止。请到「本地队列设置」启动离线队列，再刷新回查结果。";
            }else{
                proofs=await Task.Run(async()=>{
                    using var db=new Store(RuntimePaths.Database);
                    var list=new List<RevisionProof>();
                    foreach(var row in rows){
                        if(row.File=="")throw new InvalidOperationException("请先选择成片："+row.Target.Episode);
                        list.Add(await db.InspectRevision(row,cts.Token));
                    }
                    return list.ToArray();
                });
                Log.ItemsSource=proofs;Subhead.Text="本次预览 · 尚未入队";Status.Text=$"已核对 {proofs.Length} 项，确认前请逐条核对下方清单。";
            }
        }catch(OperationCanceledException){Invalidate();Status.Text="已停止核对。";}
        catch(Exception e){Invalidate();Status.Text=e.Message.Split('\n')[0];}
        finally{pending=null;Abort.IsEnabled=false;Rows.IsEnabled=Commands.IsEnabled=Revoke.IsEnabled=Rights.IsEnabled=true;}
    }
}
