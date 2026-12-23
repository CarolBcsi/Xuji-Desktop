using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Xuji.Core;

namespace Xuji.Desktop;

internal sealed class BangumiReviewWindow:Window {
    sealed record Choice(BangumiProposal Proposal){
        public bool Checked {get;set;}
        public bool Available=>Proposal.CanSelect;
        public string Chinese=>System.Net.WebUtility.HtmlDecode(Proposal.Subject?.Chinese??"");
        public string Original=>System.Net.WebUtility.HtmlDecode(Proposal.Subject?.Name??"");
    }
    readonly DataGrid table=new(){Name="BangumiPending",AutoGenerateColumns=false,CanUserAddRows=false,
        CanUserDeleteRows=false,SelectionMode=DataGridSelectionMode.Single,HeadersVisibility=DataGridHeadersVisibility.Column,
        RowHeight=43,GridLinesVisibility=DataGridGridLinesVisibility.Horizontal};
    readonly TextBlock note=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(5,10,5,8)};
    readonly Button apply=new(){Content="关联勾选的条目…",Padding=new Thickness(17,8,17,8)};
    Choice[] choices=[];
    public BangumiReviewWindow(){
        Title="核对未关联的 Bangumi 名单";Width=1150;Height=625;MinWidth=790;MinHeight=460;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;FontSize=14;
        SourceUi.Dialog(this);SourceUi.Primary(apply);note.Foreground=SourceUi.Secondary;
        var root=new DockPanel{Margin=new Thickness(16)};
        var head=new TextBlock{Margin=new Thickness(4,0,4,12),TextWrapping=TextWrapping.Wrap,
            Text="请核对番名、季号、分部和 Bangumi 编号。总序与季内编号可能不同，关联不会改号。已有投稿开关、合集和下载文件将保留。"};
        DockPanel.SetDock(head,Dock.Top);root.Children.Add(head);
        var cancel=new Button{Content="关闭",Padding=new Thickness(15,8,15,8),Margin=new Thickness(10,0,0,0),IsCancel=true};
        var actions=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Children={apply,cancel}};
        var foot=new StackPanel{Children={note,actions}};
        DockPanel.SetDock(foot,Dock.Bottom);root.Children.Add(foot);
        var box=new FrameworkElementFactory(typeof(CheckBox));
        box.SetBinding(CheckBox.IsCheckedProperty,new Binding(nameof(Choice.Checked)){Mode=BindingMode.TwoWay,UpdateSourceTrigger=UpdateSourceTrigger.PropertyChanged});
        box.SetBinding(IsEnabledProperty,new Binding(nameof(Choice.Available)));
        box.SetValue(HorizontalAlignmentProperty,HorizontalAlignment.Center);
        box.SetValue(VerticalAlignmentProperty,VerticalAlignment.Center);
        table.Columns.Add(new DataGridTemplateColumn{Header="关联",Width=55,CellTemplate=new DataTemplate{VisualTree=box}});
        foreach(var (label,path,width) in new[]{("番库名称","Owner.Site",211),("Bangumi ID","Subject.Id",100),
            ("条目中文名","Chinese",240),("首播年","Subject.Year",68),("候选来源","Basis",154),
            ("分集编号","Numbers",184),("现有开关","Switches",155),("原名","Original",305)})
            table.Columns.Add(new DataGridTextColumn{Header=label,Width=width,IsReadOnly=true,
                Binding=new Binding(path is "Chinese" or "Original"?path:"Proposal."+path)});
        table.SelectionChanged+=(_,_)=>{
            if(table.SelectedItem is Choice c)note.Text=$"{c.Proposal.Owner.Site}   →   {c.Proposal.Display}\n{c.Proposal.Basis}   {c.Proposal.Numbers}";
        };
        root.Children.Add(SourceUi.List(table,"当前没有待关联的 Bangumi 条目。"));Content=root;
        using var db=new Store(RuntimePaths.Database);
        choices=db.PendingBangumi().Select(p=>new Choice(p)).ToArray();
        table.ItemsSource=choices;
        apply.IsEnabled=choices.Any(c=>c.Available)&&db.Control().Intent=="stopped";
        note.Text=$"未关联 {choices.Length} 部 · 可核对 {choices.Count(c=>c.Available)} 部。"+
            (db.Control().Intent=="stopped"?"只写入勾选项。没有候选时可在日历按名称或 #编号搜索。":"请先全部停止，再核对并关联。");
        apply.Click+=(_,_)=>{
            var selected=choices.Where(c=>c.Checked&&c.Available).Select(c=>c.Proposal).ToArray();
            if(selected.Length==0){note.Text="请先勾选核对过的条目。";return;}
            if(MessageBox.Show(this,$"确认关联 {selected.Length} 部？其中 {selected.Count(c=>c.Owner.Upload)} 部已开启投稿。\n不会启动队列、下载或投稿。",
                "确认关联",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            try{
                using var store=new Store(RuntimePaths.Database);
                store.AcceptBangumi(selected);
                DialogResult=true;
            }catch(Exception e){note.Text="本批未关联。"+e.Message;}
        };
    }
}
