using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed class ArchiveGatePanel : UserControl {
    public event Action<string>? CollectRequested;
    readonly Button collect=new(){Content="去汇总分页",Margin=new Thickness(0,0,8,0)};
    public Task CheckCurrent()=>Run(true);
    readonly TextBox account=Input("ArchiveGateAccount",125,16),site=Input("ArchiveGateSite",230,64,true),
        collection=Input("ArchiveGateCollection",119,16),season=Input("ArchiveGateSeason",60,4),episode=Input("ArchiveGateEpisode",64,5);
    readonly Button local=new(){Content="用本轮查重",Margin=new Thickness(0,0,8,0),ToolTip="读取该 UID 最新轮次，不回退到旧轮次。"};
    readonly Button open=new(){Name="ArchiveGateOpen",Content="选择脱敏清单",Margin=new Thickness(0,0,8,0)};
    readonly Button check=new(){Name="ArchiveGateCheck",Content="核对同集稿件",IsEnabled=false,Foreground=Brushes.White,Background=new SolidColorBrush(Color.FromRgb(8,127,115))};
    readonly TextBlock file=new(){Text="尚未选择本机 JSON 文件",Margin=new Thickness(12,0,0,0),VerticalAlignment=VerticalAlignment.Center,TextTrimming=TextTrimming.CharacterEllipsis};
    readonly TextBlock status=new(){Name="ArchiveGateStatus",Margin=new Thickness(0,12,0,9),TextWrapping=TextWrapping.Wrap,
        Foreground=Brushes.SaddleBrown,FontWeight=FontWeights.SemiBold,Text="请选择清单并填写完整目标身份。"};
    readonly DataGrid table=new(){Name="ArchiveGateRows",AutoGenerateColumns=false,IsReadOnly=true,CanUserAddRows=false,
        HeadersVisibility=DataGridHeadersVisibility.Column,SelectionMode=DataGridSelectionMode.Single,Background=Brushes.White,MinHeight=90};
    readonly DispatcherTimer clock=new(){Interval=TimeSpan.FromSeconds(5)};
    DateTimeOffset? captured;
    string? path;
    int revision;
    bool busy;

    static TextBox Input(string name,int width,int length,bool code=false){
        var input=new TextBox{Name=name,Width=width,MaxLength=length,AllowDrop=false,IsUndoEnabled=false};
        bool Valid(string t)=>t.All(c=>char.IsAsciiDigit(c)||code&&(char.IsAsciiLetter(c)||c is '-' or '_'));
        InputMethod.SetIsInputMethodEnabled(input,false);
        input.PreviewTextInput+=(_,e)=>e.Handled=!Valid(e.Text);
        DataObject.AddPastingHandler(input,(_,e)=>{
            if(e.DataObject.GetData(DataFormats.UnicodeText) is not string t||t.Length>length||!Valid(t))e.CancelCommand();
        });
        return input;
    }
    public ArchiveGatePanel(){
        NameScope.SetNameScope(this,new NameScope());
        foreach(var c in new FrameworkElement[]{account,site,collection,season,episode,open,check,status,table})RegisterName(c.Name,c);
        var root=new DockPanel{Margin=new Thickness(13)};
        var top=new StackPanel();
        top.Children.Add(new TextBlock{Text="个人档案查重 · 只读本机清单",FontWeight=FontWeights.SemiBold,FontSize=18});
        top.Children.Add(new TextBlock{Text="只对照本地快照。请在「离线档案汇总」导入分页，或选择完整 JSON 清单。须为目标公开 UID，采集时间不超过 40 分钟。不要输入登录信息。按导入文件中的旧编号、合集和季集核对。这里不填写 Bangumi 编号。",
            Margin=new Thickness(0,6,0,10),TextWrapping=TextWrapping.Wrap});
        var fields=new WrapPanel();
        foreach(var (label,box) in new[]{("公开 UID",account),("旧档案编号",site),("合集 ID",collection),("季号",season),("集号",episode)}){
            var group=new StackPanel{Margin=new Thickness(0,0,12,9)};
            group.Children.Add(new TextBlock{Text=label,Margin=new Thickness(0,0,0,4)});
            group.Children.Add(box);fields.Children.Add(group);
            box.TextChanged+=(_,_)=>Invalidate("目标条件已更改，请重新核对。");
        }
        fields.SizeChanged+=(_,e)=>{
            if(!e.WidthChanged)return;
            // Keep season and episode on one line at the shell minimum.
            site.Width=Math.Clamp(fields.ActualWidth-125-119-60-64-66,130,230);
        };
        top.Children.Add(fields);
        var actions=new DockPanel();
        foreach(var button in new[]{collect,local,open,check}){DockPanel.SetDock(button,Dock.Left);actions.Children.Add(button);}
        actions.Children.Add(file);
        top.Children.Add(actions);top.Children.Add(status);
        top.Children.Add(new TextBlock{Text="下表列出同番季或目标合集内的稿件，目标集优先。未联网、未登录；查重结果不授权投稿。",
            TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,9)});
        DockPanel.SetDock(top,Dock.Top);root.Children.Add(top);
        foreach(var (label,key,width) in new[]{("集号","Episode",62),("状态","State",108),("合集成员","Order",97),
            ("AID","Aid",106),("BVID","Bvid",147),("季号","Season",61),("合集 ID","Collection",100),("旧档案编号","SiteId",204)})
            table.Columns.Add(new DataGridTextColumn{Header=label,Binding=new Binding(key),Width=width});
        root.Children.Add(table);Content=root;
        open.Click+=(_,_)=>{
            var picker=new OpenFileDialog{Title="选择当前账号的完整脱敏稿件清单",Filter="稿件清单|*.json",AddToRecent=false,
                CheckFileExists=false,CheckPathExists=false,DereferenceLinks=false};
            if(picker.ShowDialog()!=true)return;
            path=picker.FileName;file.Text=Path.GetFileName(path);
            Invalidate("已选择文件，点击“核对同集稿件”读取清单。");
        };
        check.Click+=async (_,_)=>await Run(false);
        collect.Click+=(_,_)=>CollectRequested?.Invoke(account.Text);
        local.Click+=async (_,_)=>await Run(true);
        clock.Tick+=(_,_)=>CheckTime();
        Unloaded+=(_,_)=>Invalidate("请重新核对当前清单。");
    }
    public void Prefill(string account,string siteId,string collection,int season,int episode){
        this.account.Text=account??"";site.Text=siteId??"";this.collection.Text=collection??"";
        this.season.Text=season>0?season.ToString(CultureInfo.InvariantCulture):"";
        this.episode.Text=episode>0?episode.ToString(CultureInfo.InvariantCulture):"";
        path=null;file.Text="尚未选择本机 JSON 文件";
        Invalidate("已带入目标。可用本轮查重、去汇总分页，或选择对应 UID 的完整清单。");
    }
    void Invalidate(string message){
        revision++;clock.Stop();stamp=null;captured=null;table.ItemsSource=null;
        status.Text=message;check.IsEnabled=!busy&&path!=null;
    }
    string? stamp;
    void CheckTime(){
        if(stamp!=null){
            try{
                using var db=new Store(RuntimePaths.Database);
                if(db.CaptureStamp(account.Text)!=stamp){Invalidate("本轮已变化，请重新核对。");return;}
            }catch(Exception){Invalidate("无法读取本轮，请重新核对。");return;}
        }
        var now=DateTimeOffset.UtcNow;
        if(captured is {} at&&(at>now||now-at>TimeSpan.FromMinutes(40)))
            Invalidate("清单已过期或时间异常，请选择最新的完整清单。");
    }
    async Task Run(bool useCapture){
        var selected=path;
        if((!useCapture&&selected==null)||busy)return;
        if(useCapture){path=null;file.Text="本机分页 · 当前账号最新轮次";}
        Invalidate("正在只读核对本机清单…");
        var version=revision;
        var uid=account.Text;var sid=site.Text;var group=collection.Text;
        int.TryParse(season.Text,NumberStyles.None,CultureInfo.InvariantCulture,out int s);
        int.TryParse(episode.Text,NumberStyles.None,CultureInfo.InvariantCulture,out int ep);
        busy=true;check.IsEnabled=open.IsEnabled=local.IsEnabled=collect.IsEnabled=false;
        try{
            string? capturedVersion=null;
            var report=await Task.Run(()=>{
                if(!useCapture)return ArchiveGate.Check(selected!,uid,sid,group,s,ep,DateTimeOffset.UtcNow);
                using var db=new Store(RuntimePaths.Database);
                capturedVersion=db.CaptureStamp(uid);
                return db.CheckCapturedDraft(uid,sid,group,s,ep);
            });
            if(version!=revision)return;
            this.stamp=capturedVersion;captured=report.Captured;
            var stamp=captured==null?"":"  ·  采集于 "+captured.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
            status.Text=$"{report.Verdict}{stamp}\n{report.Reason}";
            table.ItemsSource=report.Rows;
            if(captured!=null){clock.Start();CheckTime();}
        }catch(InvalidOperationException ex){if(version==revision)Invalidate(ex.Message);}
        catch(Microsoft.Data.Sqlite.SqliteException){if(version==revision)Invalidate("本机分页读取失败，请重新载入。");}
        catch(Exception ex) when(ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or NotSupportedException){
            if(version==revision)Invalidate(ex is InvalidDataException?ex.Message:"清单不可读，请核对文件和访问权限。");
        }finally{busy=false;open.IsEnabled=local.IsEnabled=collect.IsEnabled=true;check.IsEnabled=path!=null;}
    }
}
