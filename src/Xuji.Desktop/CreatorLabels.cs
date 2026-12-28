using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Xuji.Core;

namespace Xuji.Desktop;

// Display-only projections. Keep the original object, identifiers and receipt
// text for selection, identity checks, copying and platform requests.
internal static class CreatorLabels {
    sealed class Label<T>(Func<T,string> describe):IValueConverter {
        public object Convert(object value,Type targetType,object parameter,CultureInfo culture)=>
            value is T item?describe(item):"";
        public object ConvertBack(object value,Type targetType,object parameter,CultureInfo culture)=>Binding.DoNothing;
    }
    internal static Binding Display<T>(Func<T,string> describe)=>new("."){
        Converter=new Label<T>(describe),Mode=BindingMode.OneWay};
    internal static Style Cell(Binding? detail=null){
        var style=new Style(typeof(TextBlock));
        style.Setters.Add(new Setter(FrameworkElement.MarginProperty,new Thickness(5,0,4,0)));
        style.Setters.Add(new Setter(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center));
        style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis));
        style.Setters.Add(new Setter(FrameworkElement.ToolTipProperty,detail??
            new Binding(nameof(TextBlock.Text)){RelativeSource=RelativeSource.Self}));
        return style;
    }
    internal static DataGridTextColumn Column<T>(string heading,double width,Func<T,string> text,Func<T,string>? detail=null)=>
        new(){Header=heading,Width=width,Binding=Display(text),ElementStyle=Cell(detail==null?null:Display(detail)),
            CanUserSort=false};
    // Keep IDs available even when compact layouts hide secondary columns.
    // The menu never changes selection or posts an action against the account.
    internal static void CopyDetails<T>(DataGrid table,string label,Func<T,string> describe,Action<string>? write=null){
        var copy=new MenuItem{Header=label};
        write??=Clipboard.SetText;
        table.ContextMenu=new ContextMenu{Items={copy}};
        table.ContextMenu.Opened+=(_,_)=>copy.IsEnabled=table.SelectedItems.Count==1&&table.SelectedItem is T;
        copy.Click+=(_,_)=>{
            if(table.SelectedItems.Count!=1||table.SelectedItem is not T item)return;
            try{write(describe(item));}
            catch(System.Runtime.InteropServices.ExternalException){
                MessageBox.Show("剪贴板正忙，请稍后再试。","未复制",MessageBoxButton.OK,MessageBoxImage.Information);
            }
        };
    }
    // The offline import screens can run without any initialized library.
    // A failed optional lookup must never block previewing or saving raw data.
    internal static WorkNames Names(Store db,CreatorDirectory? directory=null){
        try{return WorkNames.Read(db,directory);}
        catch(Exception error)when(error is Microsoft.Data.Sqlite.SqliteException or IOException or
            InvalidDataException or UnauthorizedAccessException or InvalidOperationException or ArgumentException){
            return WorkNames.Empty;
        }
    }
    internal static WorkNames OfflineNames(){
        if(!File.Exists(RuntimePaths.Database))return WorkNames.Empty;
        try{
            using var db=new Store(RuntimePaths.Database);
            return Names(db);
        }catch(Exception error)when(error is Microsoft.Data.Sqlite.SqliteException or IOException or
            InvalidDataException or UnauthorizedAccessException or InvalidOperationException or ArgumentException){
            return WorkNames.Empty;
        }
    }
    internal static string Work(WorkNames names,string collection,string id,string title=""){
        var name=names.ForShow(id);
        return names.Resolve(collection,name=="未匹配番名"?"":name,title);
    }
    internal static string State(string code)=>code switch{
        "0" or "published" or "public"=>"已公开","-1" or "-30" or "review" or "reviewing"=>"审核中",
        "-2" or "rejected"=>"已退回","-50"=>"仅自己可见","-4" or "locked"=>"已锁定",
        "-6" or "1" or "2"=>"处理中","-60" or "transcoding"=>"转码中","pending"=>"等待确认",
        ""=>"状态未知",_ when int.TryParse(code,out _)=>"未识别状态",_=>code};
    internal static string ReceiptStep(NativeReceiptView row)=>row.Stage switch{
        "提交待核"=>"核对提交结果","未提交，待复核"=>"核查未提交原因",
        "已受理" when row.Online is "退回" or "仅自见" or "锁定"=>"已收稿，见审核记录",
        "已受理" when row.Online is "转码中" or "审核中" or "处理中"=>"等待平台处理",
        "已受理" when row.Online.EndsWith("待核入集",StringComparison.Ordinal)=>"核对目标合集",
        "已受理" when row.Online.EndsWith("已入集",StringComparison.Ordinal)=>"核对合集顺序",
        "已受理" when row.Online is "状态待核" or "等待回查" or "身份待核"=>"核对稿件状态",
        "已公开入集并核序"=>"已入集并排好序","入集待核"=>"确认是否入集","等待排序"=>"等待调整顺序",
        "排序待核"=>"核对排序结果",_=>row.Stage};
    internal static string ReceiptNext(NativeReceiptView row)=>row.Online switch{
        "尚未提交"=>"已登记文件传输，尚未提交稿件。实时进度见「排片与投稿」",
        "未提交，待复核"=>"提交前中断，等待自动核对原因",
        "未确认受理"=>"核对平台是否收到稿件，暂不重发",
        "身份待核"=>"核对稿件编号和标题，暂不重发",
        "状态待核" or "等待回查"=>"等待平台返回稿件状态",
        "审核中" or "处理中" or "转码中"=>"等待平台处理完成，再核对公开状态",
        "退回" or "仅自见" or "锁定"=>"见「审核记录」核对原因和下一步",
        _ when row.Online.StartsWith("公开限流",StringComparison.Ordinal)=>"见「审核记录」查看修订进度",
        _ when row.Online.EndsWith("待核入集",StringComparison.Ordinal)=>"见「账号入集查漏」核对目标合集",
        _=>ReceiptStep(row)};
    internal static string Review(NativeReview row){
        if(row.PendingEdit!=null)return "核对原稿编辑结果，暂不重发";
        if(row.Edit?.Phase==NativeTrafficEdit.Editing)return "核对换源回执，暂不重发";
        if(row.Edit?.Phase==NativeTrafficEdit.Held)return "核对原稿状态，暂不重发";
        if(row.Edit!=null)return row.Summary;
        if(row.RemovedOriginal)return "原稿已移除，核对替换原片";
        if(row.Action==NativeReview.SexualHold)return "本集停投，换源后恢复";
        if(row.Action==NativeReview.Stop)return "本集停投，见「停投与恢复」";
        return row.Summary;
    }
}
