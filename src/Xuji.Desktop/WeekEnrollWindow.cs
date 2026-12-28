using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Microsoft.Win32;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed class WeekEnrollWindow:Window {
    readonly WeekReceiving board;
    readonly WeekReceiptLine[] lines;
    readonly string database=RuntimePaths.Database;
    readonly TextBox folder=PathBox("Folder"),tail=PathBox("Tail");
    readonly Button chooseFolder=Btn("ChooseFolder","选择收件目录…"),chooseTail=Btn("ChooseTail","选择共用尾段…"),
        inspect=Btn("Preview","收件预检"),apply=Btn("Apply","确认登记整批"),cancel=Btn("Cancel","取消操作"),close=Btn("Close","关闭");
    readonly TextBlock summary=Note("Summary"),status=Note("Status"),scope=Note("Scope");
    readonly CheckBox consent=new(){Name="WeekEnrollConsent",IsChecked=false,Margin=new Thickness(0,6,0,5)};
    readonly WrapPanel binds=new(){Name="WeekEnrollBinds"};
    readonly DataGrid rows=new(){Name="WeekEnrollRows",AutoGenerateColumns=false,IsReadOnly=true,CanUserAddRows=false,
        CanUserReorderColumns=false,CanUserSortColumns=false,SelectionMode=DataGridSelectionMode.Single,
        HeadersVisibility=DataGridHeadersVisibility.Column,GridLinesVisibility=DataGridGridLinesVisibility.Horizontal};
    readonly DataGridTextColumn presence;
    readonly List<(CheckBox Box,string Show,int Count,bool Allowed)> grants=[];
    WeekEnrollment? preview;
    CancellationTokenSource? pending;
    bool registered;
    int revision;

    static TextBox PathBox(string key)=>new(){Name="WeekEnroll"+key,Padding=new Thickness(6,4,6,4),
        VerticalContentAlignment=VerticalAlignment.Center,ToolTip="可粘贴独立本机测试目录或文件的完整路径。"};
    static Button Btn(string key,string label)=>new(){Name="WeekEnroll"+key,Content=label,
        Padding=new Thickness(12,5,12,5),Margin=new Thickness(0,0,8,0)};
    static TextBlock Note(string key)=>new(){Name="WeekEnroll"+key,TextWrapping=TextWrapping.Wrap,
        Margin=new Thickness(0,4,0,4)};

    public WeekEnrollWindow(WeekReceiving board,WeekReceiptLine[] lines){
        this.board=board with{Sheet=board.Sheet with{Rows=board.Sheet.Rows.ToArray()},
            Selected=board.Selected.ToArray(),Rows=board.Rows.ToArray()};
        this.lines=lines.ToArray();
        Title="整周收件 · 核对与登记";
        Width=Math.Min(1080,SystemParameters.WorkArea.Width);Height=Math.Min(750,SystemParameters.WorkArea.Height);
        MinWidth=Math.Min(750,Width);MinHeight=Math.Min(565,Height);
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        NameScope.SetNameScope(this,new NameScope());
        foreach(var el in new FrameworkElement[]{folder,tail,chooseFolder,chooseTail,inspect,apply,cancel,close,
            summary,scope,status,consent,binds,rows})RegisterName(el.Name,el);

        var root=new DockPanel{Margin=new Thickness(16,12,16,12)};Content=root;
        void Put(UIElement el,Dock side=Dock.Top){DockPanel.SetDock(el,side);root.Children.Add(el);}
        Put(new TextBlock{Text=$"核对整批收件 · {lines.Select(x=>x.Show).Distinct().Count()} 部 {lines.Length} 集",
            FontSize=19,FontWeight=FontWeights.SemiBold});
        Put(new TextBlock{Text="仅接收本机测试副本，不联网。请复制完成后再按表中完整文件名改名。已见文件可能在登记后立即处理，未到件将等待。",
            Margin=new Thickness(0,5,0,8),TextWrapping=TextWrapping.Wrap});
        foreach(var (button,box) in new[]{(chooseFolder,folder),(chooseTail,tail)}){
            button.MinWidth=130;
            Put(new DockPanel{Margin=new Thickness(0,0,0,5),Children={button,box}});
            box.TextChanged+=(_,_)=>{
                if(registered)return;
                revision++;pending?.Cancel();Reset();
            };
        }
        Put(summary);
        Put(new ScrollViewer{Content=status,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,MaxHeight=55},Dock.Bottom);
        Put(new WrapPanel{Children={inspect,apply,cancel,close}},Dock.Bottom);
        Put(new ScrollViewer{Content=scope,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,MaxHeight=48},Dock.Bottom);
        Put(new ScrollViewer{Content=binds,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,MaxHeight=78},Dock.Bottom);
        Put(new TextBlock{Text="额外授权：出片后本机模拟投稿（逐部勾选，仅限本次所列集号；未勾选只出片）",TextWrapping=TextWrapping.Wrap},Dock.Bottom);
        consent.Content=new TextBlock{Text=$"已核对整批 {lines.Length} 集的来源、集号和文件名，授权接收并出片。正片和尾段均为获准的测试副本，不是原媒体。",
            TextWrapping=TextWrapping.Wrap};
        Put(consent,Dock.Bottom);
        DataGridTextColumn Column(string title,string field,int width){
            var style=new Style(typeof(TextBlock));
            style.Setters.Add(new Setter(MarginProperty,new Thickness(5,4,5,4)));
            style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis));
            style.Setters.Add(new Setter(ToolTipProperty,new Binding(field)));
            var column=new DataGridTextColumn{Header=title,Width=width,Binding=new Binding(field),ElementStyle=style};
            rows.Columns.Add(column);return column;
        }
        Column("番剧与季","Row.Label",154);Column("集号","Row.Episode",55);
        presence=Column("预检状态","Status",88);
        Column("期望文件名","Row.FileName",240);Column("来源","Row.Provider",130);
        Column("线路","Row.Line",135);Column("依据","Row.Gap",80);Column("番库 ID","Row.Show",116);
        rows.FrozenColumnCount=2;
        root.Children.Add(rows);

        chooseFolder.Click+=(_,_)=>Choose(true);
        chooseTail.Click+=(_,_)=>Choose(false);
        inspect.Click+=(_,_)=>{if(inspect.IsEnabled)Run(null);};
        apply.Click+=(_,_)=>{if(apply.IsEnabled&&consent.IsChecked==true&&preview!=null)Run(preview);};
        consent.Checked+=(_,_)=>Controls();
        consent.Unchecked+=(_,_)=>{
            foreach(var grant in grants)grant.Box.IsChecked=false;
            Controls();
        };
        cancel.Click+=(_,_)=>Cancel();
        close.Click+=(_,_)=>Close();
        Closing+=(_,e)=>{if(pending!=null){e.Cancel=true;Cancel();}};
        Reset();
    }

    void Choose(bool directory){
        if(pending!=null||registered)return;
        try{
            if(directory){
                var picker=new OpenFolderDialog{Title="选择独立的本机测试收件目录",AddToRecent=false,DereferenceLinks=false};
                if(picker.ShowDialog(this)==true)folder.Text=ShelfFiles.Folder(picker.FolderName);
            }else{
                var picker=new OpenFileDialog{Title="选择整批共用的测试尾段",Filter="尾段 MP4|*.mp4",AddToRecent=false,DereferenceLinks=false};
                if(picker.ShowDialog(this)==true)tail.Text=ShelfFiles.Sample(Path.GetDirectoryName(picker.FileName)!,Path.GetFileName(picker.FileName));
            }
        }catch(Exception){
            (directory?folder:tail).Clear();Reset();
            status.Text="未选用。请检查本机目录、文件类型和读取权限。";
        }
    }
    string? Issue(){
        if(board.Sheet.Intent!="simulation"||lines.Length is <1 or >200||lines.Any(x=>!x.Eligible))
            return "请先启动离线接收，并返回选择 1 至 200 个可投递分集。";
        if(string.IsNullOrWhiteSpace(folder.Text)||string.IsNullOrWhiteSpace(tail.Text))
            return "请选择独立的本机收件目录与共用尾段。预检不会登记等待。";
        return Store.InboxLayoutIssue(database,folder.Text,tail.Text);
    }
    void Reset(){
        preview=null;consent.IsChecked=false;binds.Children.Clear();grants.Clear();
        rows.ItemsSource=lines.Select(x=>new WeekArrival(x,false)).ToArray();
        presence.Visibility=Visibility.Collapsed;
        summary.Text="文件状态未检查。表内高亮仅供查看，登记范围为整张表。";
        status.Text=Issue()??"请先预检。登记时还会核对来源、缺集、授权和尾段。";
        Controls();
    }
    void Controls(){
        bool edit=pending==null&&!registered;
        chooseFolder.IsEnabled=chooseTail.IsEnabled=folder.IsEnabled=tail.IsEnabled=edit;
        inspect.IsEnabled=edit&&Issue()==null;
        consent.IsEnabled=edit&&preview!=null;
        apply.IsEnabled=consent.IsEnabled&&consent.IsChecked==true;
        cancel.IsEnabled=pending is {IsCancellationRequested:false};
        close.IsEnabled=pending==null;
        foreach(var grant in grants)grant.Box.IsEnabled=grant.Allowed&&apply.IsEnabled;
        if(!registered&&pending==null){
            var selected=grants.Where(g=>g.Box.IsEnabled&&g.Box.IsChecked==true).ToArray();
            scope.Text=selected.Length==0?"全部只出片，不模拟投稿。":
                $"模拟投稿 {selected.Length} 部 {selected.Sum(g=>g.Count)} 集，其余只出片。";
        }
    }
    void Display(WeekEnrollment result){
        preview=result;
        rows.ItemsSource=result.Items;
        presence.Visibility=Visibility.Visible;
        var seen=result.Items.Count(x=>x.Present);
        summary.Text=$"已见 {seen} 集 · 未到 {result.Items.Length-seen} 集。已见仅表示文件存在，不代表已验片或已接收。";
        foreach(var group in result.Items.GroupBy(x=>x.Row.Show)){
            bool allowed=group.All(x=>x.Row.CanBind);
            string label=$"{group.Count()} 集"+(allowed?"":"（不可授权）")+" · "+group.First().Row.Title;
            var box=new CheckBox{Tag=group.Key,IsChecked=false,Margin=new Thickness(0,6,16,3),
                Content=new TextBlock{Text=label,MaxWidth=360,TextTrimming=TextTrimming.CharacterEllipsis},ToolTip=label+"\n番库 ID "+group.Key};
            box.Checked+=(_,_)=>{if(!box.IsEnabled)box.IsChecked=false;else Controls();};
            box.Unchecked+=(_,_)=>Controls();
            grants.Add((box,group.Key,group.Count(),allowed));binds.Children.Add(box);
        }
        status.Text="预检完成。请核对全部文件，先确认收件，再按需逐部允许模拟投稿。";
    }
    void Cancel(){
        if(pending==null)return;
        pending.Cancel();Controls();status.Text="已请求取消，请等待最终结果。";
    }
    async void Run(WeekEnrollment? commit){
        if(pending!=null||registered)return;
        using var work=MediaWorkScope.Link();
        var token=work.Token;
        string dir=folder.Text,end=tail.Text;
        int before=revision;
        var simulated=grants.Where(x=>x.Box.IsEnabled&&x.Box.IsChecked==true).Select(x=>x.Show).ToArray();
        pending=work;
        if(commit==null)Reset();
        Controls();
        status.Text=commit==null?"正在核对分集与本机文件…":"正在复核整批并登记，请稍候…";
        try{
            if(commit==null){
                var result=await Task.Run(()=>{
                    using var db=new Store(database);
                    return db.PreviewWeekEnrollment(board,lines,dir,end,token);
                },token);
                token.ThrowIfCancellationRequested();
                if(before==revision)Display(result);
                return;
            }
            var ids=await Task.Run(()=>{
                using var db=new Store(database);
                return db.EnrollWeek(commit,simulated,token);
            },token);
            // Cancellation arriving after a committed transaction must not imply a retry.
            registered=true;preview=null;
            consent.IsChecked=false;
            folder.Text=commit.Folder;tail.Text=commit.Tail;
            var titles=lines.GroupBy(x=>x.Show).ToDictionary(g=>g.Key,g=>g.First().Title);
            scope.Text=simulated.Length==0?"本批仅收件出片，不模拟投稿。":"已允许模拟投稿："+string.Join("、",simulated.Select(id=>titles[id]));
            status.Text=$"已登记 {ids.Length} 集。请到周表的“收件批次”查看或撤销等待。任务号：{string.Join("、",ids)}";
        }catch(OperationCanceledException){
            Reset();status.Text="操作已取消，请重新预检。";
        }catch(Exception ex){
            Reset();
            status.Text="未完成："+(ex is InvalidDataException or InvalidOperationException or ArgumentException?
                ex.Message:"请检查测试文件、目录权限或本机资料库。")+" 请重新预检，分集有变化时返回刷新。";
        }finally{pending=null;Controls();}
    }
}

