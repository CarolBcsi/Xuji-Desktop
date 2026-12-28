using System.Windows;
using System.Windows.Controls;
using Xuji.Core;
namespace Xuji.Desktop;

public sealed class ChunkPanel:Window {
    readonly TextBlock state=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,8)};
    readonly TextBox detail=new(){TextWrapping=TextWrapping.Wrap,IsReadOnly=true,MinHeight=52,MaxHeight=120,
        VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Margin=new Thickness(0,6,0,0)};
    readonly TextBox minutes=new(){Text="360",Width=62,VerticalContentAlignment=VerticalAlignment.Center};
    readonly ListBox items=new(){DisplayMemberPath=nameof(ChunkEntry.Label)};
    public ChunkPanel(){
        Title="收件分片 · 本机离线";WindowStartupLocation=WindowStartupLocation.CenterOwner;
        Width=Math.Min(SystemParameters.WorkArea.Width,850);Height=Math.Min(SystemParameters.WorkArea.Height,550);
        MinWidth=Math.Min(490,Width);MinHeight=Math.Min(390,Height);
        var root=new DockPanel{Margin=new Thickness(16)};
        var top=new StackPanel();
        top.Children.Add(new TextBlock{Text="本机接收缓存与回收计划",FontSize=19,FontWeight=FontWeights.SemiBold});
        top.Children.Add(new TextBlock{Text="默认关闭。仅作用于此后本机接收产生的专属临时分片，额外占用约一份源文件空间。副本验片完成且无活动引用后，按周期清空已复核的缓存数据。原件、尾段、断点及模拟上传回执不清理。",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,8)});
        var commands=new WrapPanel();
        commands.Children.Add(new TextBlock{Text="周期（分钟）  ",VerticalAlignment=VerticalAlignment.Center});
        commands.Children.Add(minutes);
        Button Add(string name){
            var b=new Button{Content=name,Margin=new Thickness(6,1,0,1),Padding=new Thickness(10,5,10,5)};
            commands.Children.Add(b);return b;
        }
        Add("启用或更新计划").Click+=(_,_)=>{
            if(!int.TryParse(minutes.Text,out var n)||n is <1 or >1440){detail.Text="请输入 1–1440 分钟，默认 360 分钟。";return;}
            if(MessageBox.Show(this,$"启用接收缓存，每 {n} 分钟回收已确认的临时分片？清空分片不可撤销，不影响已验副本和原件。此操作不会启动后台。","确认分片计划",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes)Read(true,n);
        };
        Add("取消计划").Click+=(_,_)=>Read(false);
        Add("刷新分片记录").Click+=(_,_)=>Read();
        items.SelectionChanged+=(_,_)=>{
            if(items.SelectedItem is ChunkEntry item)detail.Text=$"{item.Label}\n{item.Path}\n副本 SHA-256：{item.Digest}";
        };
        top.Children.Add(commands);top.Children.Add(state);
        DockPanel.SetDock(top,Dock.Top);root.Children.Add(top);
        var records=new Grid();
        records.RowDefinitions.Add(new(){Height=new GridLength(3,GridUnitType.Star),MinHeight=60});
        records.RowDefinitions.Add(new(){Height=new GridLength(2,GridUnitType.Star),MinHeight=58,MaxHeight=126});
        Grid.SetRow(detail,1);
        records.Children.Add(items);records.Children.Add(detail);
        root.Children.Add(records);
        Content=root;Loaded+=(_,_)=>Read();
    }
    void Read(bool? set=null,int period=360){
        items.ItemsSource=null;
        try{
            using var s=new Store(RuntimePaths.Database);
            if(set is bool flag)s.ConfigureChunkPlan(flag,flag?period:s.ChunkSettings().Minutes);
            var plan=s.ChunkSettings();minutes.Text=plan.Minutes.ToString();
            var rows=s.ChunkEntries();
            state.Text=$"下次复核：{plan.Next} · {plan.Rounds} 轮 · 已测分配减少 {rows.Sum(x=>x.Released):N0} B\n"+
                (s.Control().Intent=="simulation"?"仅在后台运行时按计划执行。":"队列已停；计划保留，不会自行启动。");
            items.ItemsSource=rows;
            detail.Text=set==false?"计划已取消；不再新增缓存或回收，在途接收可完成。":rows.Count==0?"暂无本机接收缓存。":"选择记录查看文件路径和副本指纹。";
        }catch(Exception ex){state.Text="未确认，请刷新核实。";detail.Text=ex.Message;}
    }
}
