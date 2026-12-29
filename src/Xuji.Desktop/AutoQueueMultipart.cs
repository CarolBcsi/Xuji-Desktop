using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class AutoQueuePanel {
    readonly ComboBox multipartMode=new(){Name="MultipartUploadMode",Items={"自动","始终独占","允许并行"},
        MinWidth=90,FontSize=13,Padding=new Thickness(7,4,7,4),VerticalContentAlignment=VerticalAlignment.Center};
    readonly TextBlock multipartSummary=new(){Name="MultipartUploadSummary",FontSize=12,
        Foreground=CreatorVisual.Muted,VerticalAlignment=VerticalAlignment.Center,TextWrapping=TextWrapping.Wrap,
        Margin=new Thickness(9,0,0,0)};
    bool settingMultipart;
    long multipartOwner;
    DateTimeOffset? multipartDisplayEnd;
    const string MultipartHelp="自动模式平时允许并行。分 P 申请上传地址返回 406 且没有平台统一等待时，本账号在 60 分钟内改为一集独占。"+
        "独占期间不新开其他视频传输，普通稿之间仍可并行。修改立即保存，已领取的稿件继续，下载、出片和审核不受影响。";
    FrameworkElement BuildMultipartControl(){
        var header=new TextBlock{Text="分 P 上传",FontSize=13,Foreground=CreatorVisual.Ink,
            Margin=new Thickness(0,0,8,0),VerticalAlignment=VerticalAlignment.Center};
        var line=new DockPanel{Margin=new Thickness(0,0,0,7),ToolTip=MultipartHelp,
            Children={header,multipartMode,multipartSummary}};
        AutomationProperties.SetName(multipartMode,"本账号的分 P 上传方式");
        AutomationProperties.SetHelpText(multipartMode,MultipartHelp);
        multipartMode.ToolTip=MultipartHelp;
        multipartMode.SelectionChanged+=(_,_)=>ChangeMultipartMode();
        SetMultipartMode(0,default);
        return line;
    }

    static bool PolicyReadFailure(Exception error)=>error is IOException or InvalidDataException or
        InvalidOperationException or Microsoft.Data.Sqlite.SqliteException or UnauthorizedAccessException;

    void SetMultipartMode(long owner,MultipartPolicy policy,bool error=false){
        settingMultipart=true;
        try{
            if(multipartOwner!=owner)multipartMode.IsDropDownOpen=false;
            multipartOwner=owner;
            multipartMode.IsEnabled=owner>0&&!error;
            multipartMode.SelectedIndex=error?-1:(int)policy.Mode;
            multipartDisplayEnd=owner>0&&!error&&policy.Mode==MultipartMode.Automatic&&policy.ExclusiveAt(DateTimeOffset.UtcNow)?
                policy.Until:null;
            string text=owner<=0?"同步后设置":error?"未读到设置，先独占":
                multipartDisplayEnd is {} end?$"独占至 {end.ToLocalTime():HH:mm}":
                policy.Mode==MultipartMode.Exclusive?"每次一集":"可并行";
            if(multipartSummary.Text!=text){
                multipartSummary.Text=text;
                AutomationProperties.SetName(multipartSummary,text);
            }
        }finally{settingMultipart=false;}
    }
    internal void RefreshMultipartExpiry(DateTimeOffset now){
        if(multipartDisplayEnd<=now&&uid==multipartOwner&&!closed)SetMultipartMode(uid,default);
    }

    // Reuse the ranking/dispatch connection. This is evaluated once on
    // admission, never for every P or PUT and never inside the active guard.
    internal bool ReadMultipartMode(Store db,long owner){
        if(owner<=0)return true;
        bool current=owner==uid&&directory!=null&&!closed;
        try{
            var policy=db.MultipartPreference(owner);
            if(current)SetMultipartMode(owner,policy);
            return policy.ExclusiveAt(DateTimeOffset.UtcNow);
        }catch(Exception error)when(PolicyReadFailure(error)){
            if(current)SetMultipartMode(owner,default,true);
            return true;
        }
    }
    internal bool CanStartOrdinaryEdit(long owner,bool alreadyReserved){
        if(alreadyReserved||owner<=0||closed)return false;
        try{
            using var db=new Store(RuntimePaths.Database);
            return !ReadMultipartMode(db,owner);
        }catch(Exception error)when(PolicyReadFailure(error)){return false;}
    }
    void ChangeMultipartMode(){
        if(settingMultipart||closed||directory==null||uid<=0||uid!=multipartOwner||
            multipartMode.SelectedIndex is <0 or >2||!multipartMode.IsEnabled)return;
        try{
            using var db=new Store(RuntimePaths.Database);
            var current=db.SetMultipartPreference(uid,(MultipartMode)multipartMode.SelectedIndex);
            SetMultipartMode(uid,current);
        }catch(Exception error)when(PolicyReadFailure(error)){
            SetMultipartMode(uid,default,true);
            multipartSummary.Text="未保存，请重新排片";
        }
    }
}
