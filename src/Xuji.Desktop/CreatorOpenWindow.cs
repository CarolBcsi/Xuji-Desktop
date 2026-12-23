using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Xuji.Core;

namespace Xuji.Desktop;

// Optional read-only app authorization. No browser session, saved settings or logging.
public sealed class CreatorOpenWindow : Window {
    readonly PasswordBox client=Secret("Client"),secret=Secret("Secret"),access=Secret("Access");
    readonly Button start=Button("Read","读取全部稿件"),cancel=Button("Cancel","取消读取"),reset=Button("Clear","清空");
    readonly TextBlock progress=Note("尚未发起查询。"),summary=Note(""),detail=Note("");
    readonly ComboBox state=new(){Name="OpenState",Width=165};
    readonly TextBox search=new(){Name="OpenSearch",Width=230,Padding=new Thickness(4),IsUndoEnabled=false,MaxLength=512};
    readonly DataGrid table=new(){Name="OpenVideos",IsReadOnly=true,AutoGenerateColumns=false,
        HeadersVisibility=DataGridHeadersVisibility.Column,SelectionMode=DataGridSelectionMode.Single,
        CanUserAddRows=false,EnableRowVirtualization=true,GridLinesVisibility=DataGridGridLinesVisibility.Horizontal};
    CreatorOpenVideo[] videos=[];
    CancellationTokenSource? active;
    bool closed;

    static PasswordBox Secret(string key)=>new(){Name="Open"+key,Width=184,AllowDrop=false,Padding=new Thickness(6,4,6,4)};
    static Button Button(string key,string text)=>new(){Name="Open"+key,Content=text,Padding=new Thickness(12,5,12,5)};
    static TextBlock Note(string text)=>new(){Text=text,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,6)};
    static WrapPanel Line(params object[] elements){
        var panel=new WrapPanel();
        foreach(var element in elements){
            var child=element as FrameworkElement??new TextBlock{Text=(string)element};
            child.VerticalAlignment=VerticalAlignment.Center;
            child.Margin=new Thickness(0,3,9,5);
            panel.Children.Add(child);
        }
        return panel;
    }

    public CreatorOpenWindow(){
        CreatorVisual.WindowStyle(this);
        Title="序集 · 开放平台稿件查询";Width=1080;Height=730;MinWidth=690;MinHeight=580;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        var page=new DockPanel{Margin=new Thickness(20)};
        Content=page;
        var top=new StackPanel{Children={
            new TextBlock{Text="开放平台 · 授权稿件",FontSize=21,FontWeight=FontWeights.SemiBold},
            Note("仅供已有 B 站开放平台应用和稿件查询授权的开发者使用。此处不使用网页登录；请勿填写登录密码或 Cookie。"),
            Note("仅向 B 站开放平台查询全部状态的稿件，不读取合集、不投稿。应用信息和结果不写入磁盘，开始查询即清空授权输入。"),
            Line("应用 ID",client,"应用密钥",secret,"授权访问令牌",access),
            Line(start,cancel,reset,progress),Line("标题 / 编号",search,"稿件状态",state,summary)
        }};
        DockPanel.SetDock(top,Dock.Top);page.Children.Add(top);
        var bottom=new ScrollViewer{Content=detail,MaxHeight=92,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        DockPanel.SetDock(bottom,Dock.Bottom);page.Children.Add(bottom);
        page.Children.Add(CreatorVisual.Table(table,"查询完成后在此查看稿件"));
        void Column(string label,string property,int width)=>table.Columns.Add(new DataGridTextColumn{
            Header=label,Binding=new Binding(property){Mode=BindingMode.OneWay},Width=width
        });
        Column("标题","Title",340);Column("状态","Status",135);Column("状态码","State",68);
        Column("BVID","Bvid",133);Column("AID","Aid",115);Column("资源编号","ResourceId",145);
        Column("时长（秒）","Duration",90);
        search.TextChanged+=(_,_)=>Filter();
        state.SelectionChanged+=(_,_)=>Filter();
        table.SelectionChanged+=(_,_)=>{
            if(table.SelectedItem is not CreatorOpenVideo video){detail.Text="";return;}
            string time=video.Created==0?"未提供":DateTimeOffset.FromUnixTimeSeconds(video.Created).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
            detail.Text=$"{video.Title}  ·  {video.Status}  ·  {time}\n"+(video.Reason==""?"接口未返回原因。":video.Reason);
        };
        start.Click+=async (_,_)=>await Read();
        cancel.Click+=(_,_)=>{cancel.IsEnabled=false;active?.Cancel();};
        reset.Click+=(_,_)=>{ClearInput();SetVideos([]);progress.Text="已清空本窗口内容。";};
        Closed+=(_,_)=>{closed=true;active?.Cancel();ClearInput();SetVideos([]);};
        Busy(false);SetVideos([]);
    }

    void ClearInput(){client.Clear();secret.Clear();access.Clear();}
    void SetVideos(CreatorOpenVideo[] items){
        videos=items;
        search.Clear();
        state.ItemsSource=new[]{"全部状态"}.Concat(videos.Select(v=>v.Status).Distinct().Order()).ToArray();
        state.SelectedIndex=0;
        detail.Text=items.Length==0?"":"选择一行查看完整标题、时间和退回原因。仅限本次查询，不作为无重复或合集归属证明。";
        Filter();
    }
    void Filter(){
        var query=search.Text.Trim();
        bool Match(string s)=>s.Contains(query,StringComparison.OrdinalIgnoreCase);
        string? wanted=state.SelectedIndex>0?state.SelectedItem as string:null;
        var rows=videos.Where(v=>(wanted==null||v.Status==wanted)&&
            (query==""||Match(v.Title)||Match(v.ResourceId)||Match(v.Bvid)||Match(v.Aid?.ToString()??""))).ToArray();
        table.ItemsSource=rows;
        summary.Text=$"显示 {rows.Length:N0} / {videos.Length:N0} 条";
    }
    void Busy(bool value){
        start.IsEnabled=reset.IsEnabled=client.IsEnabled=secret.IsEnabled=access.IsEnabled=
            state.IsEnabled=search.IsEnabled=!value;
        cancel.IsEnabled=value;
    }
    async Task Read(){
        if(closed||active!=null)return;
        using var source=new CancellationTokenSource();
        active=source;
        Busy(true);SetVideos([]);progress.Text="正在准备只读查询…";
        try{
            using var http=CreatorOpenClient.Create(client.Password,secret.Password,access.Password);
            ClearInput();
            var updates=new Progress<string>(message=>{
                if(!closed&&active==source&&!source.IsCancellationRequested)progress.Text=message;
            });
            var result=await CreatorOpenList.ReadAsync(http,updates,source.Token);
            source.Token.ThrowIfCancellationRequested();
            if(closed)return;
            SetVideos(result);
            progress.Text=result.Length==0?"接口未返回稿件，不能据此判定无稿。":$"已完成全部分页查询 · {DateTime.Now:HH:mm:ss}";
        }catch(Exception e){
            if(!closed)progress.Text=e switch{
                OperationCanceledException=>"已取消，本次数据未采用。",
                TimeoutException=>"查询超时，未保留部分结果。",
                ArgumentException=>"请填写完整的应用信息和令牌，不能包含空格或换行。",
                InvalidDataException=>"平台拒绝查询或分页不完整。请检查应用权限、令牌及稿件变动。",
                IOException=>"网络或响应异常，请稍后重试。",
                _=>"本次读取失败，未保留部分结果。"
            };
        }finally{
            active=null;
            if(!closed){ClearInput();Busy(false);}
        }
    }
}
