using System.Windows;
using System.Windows.Controls;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed class RevisionCleanupWindow:Window {
    readonly ComboBox choices=new(){DisplayMemberPath="Label"};
    readonly TextBox oldTitle=new(){Width=225,MaxLength=80};
    readonly TextBox newTitle=new(){Width=225,MaxLength=80};
    readonly ListBox tasks=new(){Height=130,DisplayMemberPath="Label"};
    readonly TextBlock report=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(4)};
    readonly TextBlock details=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(4)};
    RevisionCleanupQuote? quote;
    public RevisionCleanupWindow(){
        CreatorVisual.WindowStyle(this);
        Width=860;MinWidth=620;Height=610;MinHeight=410;
        Title="旧稿处置演练 · 本机模拟";WindowStartupLocation=WindowStartupLocation.CenterOwner;
        var panel=new StackPanel{Margin=new Thickness(14),MaxWidth=1050};
        report.Foreground=CreatorVisual.Muted;
        var body=new DockPanel{Margin=new Thickness(12)};
        DockPanel.SetDock(report,Dock.Bottom);body.Children.Add(report);
        body.Children.Add(CreatorVisual.Card(new ScrollViewer{Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto},1));
        Content=body;
        void Text(string text)=>panel.Children.Add(new TextBlock{Text=text,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(4,7,4,5)});
        Button Action(string title,System.Action<Store> action){
            var button=new Button{Content=title,Margin=new Thickness(4),Padding=new Thickness(10,6,10,6)};
            button.Click+=(_,_)=>Run(action);return button;
        }
        panel.Children.Add(CreatorVisual.Text("旧稿处置演练  ·  仅限本机",CreatorVisual.Accent,16,true));
        panel.Children.Add(CreatorVisual.Text("演练保留文件和受理回执，不操作平台。在「审核规则与恢复」登记新稿已公开，再开启正常自动、三项权限和队列。"));
        Text("1 · 选择回读一致的修订，填写演练标题，按集号升序建立模拟公开与排序样本。已建样本直接预览。");
        panel.Children.Add(choices);
        var setup=CreatorVisual.FieldLine(new Thickness(4),"旧稿",oldTitle,"新稿",newTitle);
        setup.Children.Add(Action("建立演练样本",db=>{
            db.StageCleanupDemo(Selected(),oldTitle.Text,newTitle.Text);quote=null;details.Text="";
            report.Text="已创建本机演练档案，未授权处置。";
        }));
        panel.Children.Add(setup);
        Text("2 · 预览两个稿件的身份和替代证据。历史先删例外需要单独人工核实，此处不执行。");
        var actions=new WrapPanel();
        actions.Children.Add(Action("刷新",Load));
        actions.Children.Add(Action("核对新旧稿",db=>{
            quote=null;details.Text="";quote=db.PreviewCleanup(Selected());details.Text=quote.Label;
            report.Text="预览有效期 5 分钟。确认前将重新核对，授权仅对本条生效。";
        }));
        actions.Children.Add(Action("逐稿确认演练",db=>{
            var target=quote??throw new InvalidOperationException("请先核对新旧稿。");
            if(MessageBox.Show(this,target.Label+"\n仅移除上面一条本机演练旧稿，保留媒体和回执。确认？","逐稿授权",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            quote=null;
            try{
                var result=db.ApplyCleanup(target,true);
                if(result.State=="待回查")result=db.RecheckCleanup(result.Ticket);
                report.Text=result.Label;
            }finally{tasks.ItemsSource=db.CleanupTasks();}
        }));
        panel.Children.Add(actions);panel.Children.Add(details);
        Text("3 · 历史记录。若上次中断，选中待回查记录后只核实结果，不重发处置。");
        panel.Children.Add(tasks);
        panel.Children.Add(Action("只回查所选结果",db=>{
            if(tasks.SelectedItem is not RevisionCleanupTask item)throw new InvalidOperationException("请选择回查记录。");
            var result=db.RecheckCleanup(item.Ticket);
            tasks.ItemsSource=db.CleanupTasks();report.Text=result.Label;
        }));
        tasks.SelectionChanged+=(_,_)=>{
            if(tasks.SelectedItem is RevisionCleanupTask item){quote=null;details.Text=item.Quote.Label;}
        };
        choices.SelectionChanged+=(_,_)=>{
            quote=null;details.Text="";oldTitle.Text="";
            newTitle.Text=choices.SelectedItem is RevisionRow {Target.Field:"标题",Proof:{} proof}?proof.Value:"";
        };
        oldTitle.TextChanged+=(_,_)=>{quote=null;details.Text="";};
        newTitle.TextChanged+=(_,_)=>{quote=null;details.Text="";};
        Loaded+=(_,_)=>Run(Load);
    }
    void Run(System.Action<Store> work){
        try{using var db=new Store(RuntimePaths.Database);work(db);}
        catch(Exception e){report.Text=e.Message;}
    }
    void Load(Store db){
        quote=null;details.Text="";
        choices.ItemsSource=db.RevisionRows().Where(x=>x.State=="回读一致").ToArray();
        tasks.ItemsSource=db.CleanupTasks();
        report.Text=choices.Items.Count==0?"暂无可核对的修订。请先在“补源与逐条修订”完成离线演练。":"请选择修订记录。";
    }
    RevisionRow Selected()=>choices.SelectedItem as RevisionRow??throw new InvalidOperationException("请选择修订记录。");
}

