using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Microsoft.Win32;
using Xuji.Core;

namespace Xuji.Desktop;

// Author only a local manifest. No transport, job registration or permission change.
public sealed class BatchAuthorWindow : Window {
    sealed record Row(int Group,string Provider,BatchFile File);
    sealed class CountProgress(Action<int> report):IProgress<int>{
        public void Report(int value)=>report(value);
    }
    readonly string show;
    readonly int season;
    readonly List<Row[]> groups=[];
    string? folder;
    bool busy;
    CancellationTokenSource? hashing;
    public string? SavedFile{get;private set;}

    readonly ComboBox source=new(){Name="AuthorSource",SelectedValuePath="Id",MinWidth=190,MaxWidth=290,
        ItemTemplate=SourceUi.Option<SourceProvider>(provider=>SourceWorkspace.Friendly(provider.Name))};
    readonly TextBox files=new(){Name="AuthorFiles",AcceptsReturn=true,Height=65,Margin=new Thickness(5),
        HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
        ToolTip="可粘贴已获准的本机 MP4 完整路径，每行一份。"};
    readonly TextBox filename=new(){Name="AuthorName",Width=230,MaxLength=255};
    readonly TextBlock example=Note("AuthorExample"),status=Note("AuthorStatus"),summary=Note("AuthorSummary");
    readonly Button choose=ButtonFor("AuthorChoose","选择样片…"),add=ButtonFor("AuthorAdd","校验并加入本组"),
        cancel=ButtonFor("AuthorCancel","取消校验"),undo=ButtonFor("AuthorUndo","撤回最后一组"),
        save=ButtonFor("AuthorSave","保存新清单");
    readonly ProgressBar progress=new(){Name="AuthorProgress",Width=135,Height=12,Minimum=0};
    readonly DataGrid rows=new(){Name="AuthorRows",IsReadOnly=true,CanUserAddRows=false,AutoGenerateColumns=false,
        CanUserSortColumns=false,HeadersVisibility=DataGridHeadersVisibility.Column,Margin=new Thickness(5),RowHeight=30};
    SourceProvider? Selected=>source.SelectedItem as SourceProvider;

    static TextBlock Note(string name,string text="")=>new(){Name=name,Text=text,Margin=new Thickness(5),TextWrapping=TextWrapping.Wrap};
    static Button ButtonFor(string name,string title)=>new(){Name=name,Content=title,Padding=new Thickness(10,5,10,5)};
    static WrapPanel Line(params FrameworkElement[] controls){
        var panel=new WrapPanel();
        foreach(var c in controls){c.Margin=new Thickness(5);c.VerticalAlignment=VerticalAlignment.Center;panel.Children.Add(c);}
        return panel;
    }

    public BatchAuthorWindow(string show,int season,SourceProvider[] providers,string workName=""){
        this.show=show;this.season=season;
        CreatorVisual.WindowStyle(this);
        Title=$"制作附件清单 · 第 {season} 季"+(workName==""?"":" · "+workName);
        Width=940;Height=645;MinWidth=775;MinHeight=580;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        NameScope.SetNameScope(this,new NameScope());
        foreach(var el in new FrameworkElement[]{source,files,filename,example,status,summary,choose,add,cancel,undo,save,progress,rows})
            RegisterName(el.Name,el);
        var root=new DockPanel{Margin=new Thickness(15,10,15,12)};Content=root;
        void DockItem(FrameworkElement el,Dock edge=Dock.Top){DockPanel.SetDock(el,edge);root.Children.Add(el);}
        DockItem(SourceUi.WorkHeading(this));
        var help=CreatorVisual.Text("选择已获准的测试副本，每组一个来源，所有组共用同一目录。仅在本机校验文件、生成清单。");
        help.Margin=new Thickness(5,0,5,3);DockItem(help);
        CreatorVisual.SetAction(choose,true);
        System.Windows.Automation.AutomationProperties.SetName(files,"本组 MP4 路径，每行一条");
        System.Windows.Automation.AutomationProperties.SetName(filename,"清单文件名");
        DockItem(Line(Note("","已绑定来源"),source,choose,Note("","或在下方每行粘贴一条完整路径")));
        DockItem(example);DockItem(files);
        DockItem(Line(add,cancel,progress,undo));
        DockItem(status,Dock.Bottom);
        DockItem(Line(Note("","同目录文件名"),filename,save,Note("","不覆盖已有文件，清单不含绝对路径。")),Dock.Bottom);
        summary.TextWrapping=TextWrapping.NoWrap;summary.TextTrimming=TextTrimming.CharacterEllipsis;
        DockItem(summary,Dock.Bottom);
        void Column(string label,string path,int width)=>rows.Columns.Add(new DataGridTextColumn{
            Header=label,Binding=new Binding(path),Width=width});
        Column("组","Group",45);Column("集","File.Episode",55);Column("来源","Provider",125);
        Column("文件名","File.Name",220);Column("字节","File.Bytes",108);
        Column("来源代号","File.Source",165);Column("SHA-256","File.Sha256",545);
        root.Children.Add(CreatorVisual.Table(rows,"选择本组样片并通过校验后，在这里核对集号和来源。"));
        source.ItemsSource=providers.Where(x=>x.Enabled).ToArray();
        source.SelectionChanged+=(_,_)=>UpdateActions();
        source.SelectedIndex=0;
        filename.Text=FormattableString.Invariant($"{show}-S{season:00}.json");
        files.TextChanged+=(_,_)=>UpdateActions();filename.TextChanged+=(_,_)=>UpdateActions();
        choose.Click+=(_,_)=>{
            var picker=new OpenFileDialog{Title="选择同一来源的本机样片",Filter="MP4 样片|*.mp4",Multiselect=true,
                AddToRecent=false,CheckFileExists=false,CheckPathExists=false,DereferenceLinks=false};
            if(folder!=null)picker.InitialDirectory=folder;
            if(picker.ShowDialog(this)==true)files.Text=string.Join(Environment.NewLine,picker.FileNames);
        };
        add.Click+=(_,_)=>Run(AddGroup);save.Click+=(_,_)=>Run(Save);
        cancel.Click+=(_,_)=>{hashing?.Cancel();cancel.IsEnabled=false;};
        undo.Click+=(_,_)=>{
            if(busy||groups.Count==0)return;
            groups.RemoveAt(groups.Count-1);
            if(groups.Count==0)folder=null;
            ShowGroups();status.Text="已撤回最后一组，未改动样片。";
        };
        Closing+=(_,e)=>{if(busy){e.Cancel=true;hashing?.Cancel();}};
        status.Text=Selected==null?"没有启用且已选定的来源，请先核准作品。":"加入一组后可切换来源继续添加。关闭窗口会放弃未保存的清单。";
        ShowGroups();
    }
    void ShowGroups(){
        var all=groups.SelectMany(g=>g).ToArray();
        rows.ItemsSource=all;
        if(all.Length>0)rows.ScrollIntoView(all[^1]);
        summary.Text=folder==null?"尚未加入样片":$"{groups.Count} 组 · {all.Length} 份 · {all.Sum(r=>r.File.Bytes):N0} 字节 · {folder}";
        summary.ToolTip=summary.Text;
        progress.Value=0;
        UpdateActions();
    }
    static bool JsonName(string name)=>name.Length>5&&name.Trim()==name&&
        name.EndsWith(".json",StringComparison.OrdinalIgnoreCase)&&name.IndexOfAny(Path.GetInvalidFileNameChars())<0;
    void UpdateActions(){
        var hasInput=!string.IsNullOrWhiteSpace(files.Text);
        var id=Selected?.Id;
        example.Text=id==null?"请选择可用来源。":FormattableString.Invariant(
            $"来源代号 {id} · 命名示例：{show}-S{season:00}E03.mp4。同集多源请用 {show}-S{season:00}E03-{id}.mp4。");
        source.IsEnabled=files.IsEnabled=filename.IsEnabled=!busy;
        choose.IsEnabled=!busy&&id!=null;
        add.IsEnabled=choose.IsEnabled&&hasInput;
        cancel.IsEnabled=hashing!=null&&!hashing.IsCancellationRequested;
        undo.IsEnabled=!busy&&groups.Count>0;
        save.IsEnabled=undo.IsEnabled&&!hasInput&&JsonName(filename.Text);
        save.ToolTip=hasInput?"先校验本组，或清空未加入的路径。":"填写不含路径的 .json 文件名。";
    }
    async void Run(Func<Task> action){
        if(busy)return;
        busy=true;UpdateActions();
        try{await action();}
        catch(OperationCanceledException){status.Text="校验已取消，未加入本组。";}
        catch(InvalidDataException e){status.Text=e.Message;}
        catch(InvalidOperationException e){status.Text=e.Message;}
        catch(IOException){status.Text="无法读取样片或新建清单。请检查文件占用、同名清单和可用空间。";}
        catch(UnauthorizedAccessException){status.Text="无权访问文件，请使用有权限的独立本机目录。";}
        catch(Exception){status.Text="操作失败，请核对本机路径、文件名和来源后重试。";}
        finally{busy=false;UpdateActions();}
        if(SavedFile!=null)Close();
    }
    async Task AddGroup(){
        if(Selected is not {} provider)return;
        var paths=files.Text.Split(['\r','\n'],StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries)
            .Select(p=>p.Length>=2&&p[0]=='"'&&p[^1]=='"'?p[1..^1]:p).ToArray();
        var previous=groups.SelectMany(x=>x).Select(x=>x.File).ToArray();
        if(paths.Length==0||previous.Length+paths.Length>2000)throw new InvalidDataException("每份清单限 1 至 2000 份样片。");
        using var cts=new CancellationTokenSource();
        hashing=cts;UpdateActions();progress.Value=0;progress.Maximum=paths.Length;
        status.Text=$"正在校验 {provider.Name} · 0 / {paths.Length}";
        var report=new CountProgress(n=>Dispatcher.InvokeAsync(()=>{
            if(hashing!=cts||cts.IsCancellationRequested)return;
            progress.Value=n;status.Text=$"正在校验 {provider.Name} · {n} / {paths.Length}";
        }));
        try{
            var directory=ShelfFiles.Folder(Path.GetDirectoryName(paths[0])??"");
            if(folder!=null&&folder!=directory)
                throw new InvalidDataException("请在首组样片所在目录添加，或将其他目录另存为一份清单。");
            var manifest=await Task.Run(()=>BatchAuthor.Prepare(show,season,provider.Id,paths,cts.Token,report));
            cts.Token.ThrowIfCancellationRequested();
            var all=previous.Concat(manifest.Files).ToArray();
            if(all.DistinctBy(x=>x.Name,StringComparer.OrdinalIgnoreCase).Count()!=all.Length||
               all.DistinctBy(x=>(x.Source,x.Episode)).Count()!=all.Length)
                throw new InvalidDataException("文件名或同一来源的集号重复，本组未加入。");
            if(all.GroupBy(x=>x.Sha256).Any(g=>g.Select(x=>x.Episode).Distinct().Count()>1))
                throw new InvalidDataException("不同集号对应相同内容，请核对样片。本组未加入。");
            groups.Add(manifest.Files.Select(x=>new Row(groups.Count+1,provider.Name,x)).ToArray());
            folder=directory;files.Clear();ShowGroups();
            status.Text=$"第 {groups.Count} 组已加入 · {provider.Name} · {manifest.Files.Length} 份。请核对集号和来源后再保存。";
        }finally{hashing=null;progress.Value=0;}
    }
    async Task Save(){
        if(folder==null||groups.Count==0||!string.IsNullOrWhiteSpace(files.Text)||!JsonName(filename.Text))return;
        var target=Path.Combine(folder,filename.Text);
        var manifest=new BatchManifest(show,season,groups.SelectMany(g=>g).Select(x=>x.File).ToArray());
        status.Text="正在创建清单…";
        await Task.Run(()=>BatchManifest.SaveNew(target,manifest));
        SavedFile=target;
    }
}
