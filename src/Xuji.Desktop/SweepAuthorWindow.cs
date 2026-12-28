using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Microsoft.Win32;
using Xuji.Core;

namespace Xuji.Desktop;

// Only creates a list of local file names. Matching, binding and scheduling require a separate preview.
public sealed class SweepAuthorWindow : Window {
    readonly int subject,season;
    readonly List<SweepInput> items=[];
    string? folder;
    bool busy;
    public string? SavedFile{get;private set;}

    readonly ComboBox source=new(){Name="SweepAuthorSource",SelectedValuePath="Id",Width=200,
        ItemTemplate=SourceUi.Option<SourceProvider>(provider=>SourceWorkspace.Friendly(provider.Name))};
    readonly TextBox search=Field("Search"),detail=Field("Detail"),line=Field("Line"),offset=Field("Offset"),filename=Field("Name");
    readonly Button searchPick=ActionButton("SearchPick","选择搜索结果…"),detailPick=ActionButton("DetailPick","选择详情…"),
        add=ActionButton("Add","加入清单"),clear=ActionButton("Clear","清空输入"),
        remove=ActionButton("Remove","移除选中来源"),save=ActionButton("Save","保存新清单");
    readonly TextBlock status=Note("Status"),summary=Note("Summary"),hint=Note("Hint");
    readonly DataGrid rows=new(){Name="SweepAuthorRows",AutoGenerateColumns=false,CanUserAddRows=false,IsReadOnly=true,
        CanUserSortColumns=false,HeadersVisibility=DataGridHeadersVisibility.Column,SelectionMode=DataGridSelectionMode.Single,
        Margin=new Thickness(5),RowHeight=30};
    static TextBlock Note(string key,string text="")=>new(){Name=key==""?"":"SweepAuthor"+key,Text=text,Margin=new Thickness(5),TextWrapping=TextWrapping.Wrap};
    static TextBox Field(string key)=>new(){Name="SweepAuthor"+key,Padding=new Thickness(5,3,5,3)};
    static Button ActionButton(string key,string title)=>new(){Name="SweepAuthor"+key,Content=title,Padding=new Thickness(10,5,10,5)};
    static WrapPanel Row(params FrameworkElement[] parts){
        var bar=new WrapPanel();
        foreach(var c in parts){c.Margin=new Thickness(5);c.VerticalAlignment=VerticalAlignment.Center;bar.Children.Add(c);}
        return bar;
    }
    static DockPanel PathRow(string label,TextBox box,Button button){
        var bar=new DockPanel{Margin=new Thickness(5)};
        var caption=Note("",label);caption.Width=99;
        bar.Children.Add(caption);
        button.Width=132;DockPanel.SetDock(button,Dock.Right);bar.Children.Add(button);
        box.Margin=new Thickness(0,0,8,0);box.VerticalContentAlignment=VerticalAlignment.Center;bar.Children.Add(box);
        return bar;
    }

    public SweepAuthorWindow(SourceProvider[] providers,int subject,int season,string workName=""){
        this.subject=subject;this.season=season;
        Title=$"制作本机联搜清单 · 第 {season} 季 · "+(workName==""?"":workName+" · ")+(subject==0?"未关联 Bangumi":$"Bangumi #{subject}");
        Width=910;Height=650;MinWidth=750;MinHeight=550;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        NameScope.SetNameScope(this,new NameScope());
        foreach(var el in new FrameworkElement[]{source,search,detail,line,offset,filename,searchPick,detailPick,add,clear,remove,save,rows,status,summary,hint})
            RegisterName(el.Name,el);
        var root=new DockPanel{Margin=new Thickness(12)};Content=root;
        void Put(FrameworkElement control,Dock edge=Dock.Top){DockPanel.SetDock(control,edge);root.Children.Add(control);}
        Put(SourceUi.WorkHeading(this));
        Put(Note("","每个来源加入一次，可选择或粘贴同一目录下的快照完整路径。优先级以来源设置为准。这里只制作清单，不联网、不绑定作品、不启动任务。"));
        Put(Row(Note("","启用来源"),source,hint));
        Put(PathRow("搜索结果",search,searchPick));
        Put(PathRow("详情（可选）",detail,detailPick));
        line.Width=150;line.MaxLength=64;offset.Width=75;offset.Text="0";
        Put(Row(Note("","线路名"),line,Note("","集号偏移"),offset,add,clear));
        Put(Note("","无详情时仅联搜候选。线路留空时只采用唯一线路。映射集号 = 原集号 + 偏移，如第 13 集映射到第 1 集填 -12。"));
        Put(status,Dock.Bottom);
        Put(PathRow("同目录文件名",filename,save),Dock.Bottom);
        summary.TextTrimming=TextTrimming.CharacterEllipsis;summary.TextWrapping=TextWrapping.NoWrap;
        var tools=new DockPanel{Margin=new Thickness(5)};
        DockPanel.SetDock(remove,Dock.Right);tools.Children.Add(remove);tools.Children.Add(summary);Put(tools,Dock.Bottom);
        void Column(string title,string key,int width)=>rows.Columns.Add(new DataGridTextColumn{Header=title,Binding=new Binding(key),Width=width});
        Column("来源","Provider",125);Column("搜索结果","Search",185);Column("详情","Detail",185);Column("线路名","Line",118);Column("偏移","Offset",62);
        root.Children.Add(rows);
        source.ItemsSource=providers.Where(x=>x.Enabled).OrderBy(x=>x.Rank).ToArray();
        source.SelectedIndex=0;
        filename.Text=FormattableString.Invariant($"联搜-{subject}-S{season:00}.json");
        filename.MaxLength=255;
        foreach(var box in new[]{search,detail,line,offset,filename})box.TextChanged+=(_,_)=>UpdateActions();
        source.SelectionChanged+=(_,_)=>UpdateActions();
        rows.SelectionChanged+=(_,_)=>UpdateActions();
        searchPick.Click+=(_,_)=>Pick(search);
        detailPick.Click+=(_,_)=>Pick(detail);
        clear.Click+=(_,_)=>{ClearFields();status.Text="已清空待加入的输入，清单未变。";};
        add.Click+=(_,_)=>{if(add.IsEnabled)Run(Add);};
        remove.Click+=(_,_)=>{
            if(busy||rows.SelectedItem is not SweepInput item)return;
            items.Remove(item);
            if(items.Count==0)folder=null;
            Refresh();status.Text="已移除选中来源，原文件未变。";
        };
        save.Click+=(_,_)=>{if(save.IsEnabled)Run(Save);};
        Closing+=(_,e)=>{if(busy)e.Cancel=true;};
        status.Text=source.SelectedItem==null?"没有启用的来源。请先在来源设置中启用。":"请选择来源并加入第一份搜索结果。关闭窗口将放弃未保存的清单。";
        Refresh();
    }

    void Pick(TextBox target){
        var picker=new OpenFileDialog{Title=target==search?"选择本机搜索结果":"选择本机详情快照",
            Filter=target==search?"搜索快照|*.json;*.html;*.xml;*.txt":"详情快照|*.json",
            AddToRecent=false,CheckPathExists=false,CheckFileExists=false,DereferenceLinks=false};
        if(folder!=null)picker.InitialDirectory=folder;
        if(picker.ShowDialog(this)==true)target.Text=picker.FileName;
    }
    void ClearFields(){
        search.Clear();detail.Clear();line.Clear();offset.Text="0";
    }
    void Refresh(){
        rows.ItemsSource=items.ToArray();
        summary.Text=folder==null?"尚未加入来源":$"已加入 {items.Count} / 32 个来源 · {folder}";
        summary.ToolTip=summary.Text;
        UpdateActions();
    }
    void UpdateActions(){
        var provider=source.SelectedItem as SourceProvider;
        hint.Text=provider==null?"请选择来源。":$"{provider.Family} · {provider.Format}";
        source.IsEnabled=filename.IsEnabled=rows.IsEnabled=!busy;
        search.IsEnabled=detail.IsEnabled=line.IsEnabled=offset.IsEnabled=searchPick.IsEnabled=detailPick.IsEnabled=!busy&&provider!=null;
        bool pending=search.Text!=""||detail.Text!=""||line.Text!=""||offset.Text!="0";
        add.IsEnabled=!busy&&provider!=null&&items.Count<32&&!string.IsNullOrWhiteSpace(search.Text);
        clear.IsEnabled=!busy&&pending;
        remove.IsEnabled=!busy&&rows.SelectedItem!=null;
        string name=filename.Text;
        save.IsEnabled=!busy&&items.Count>0&&!pending&&name.Length>5&&name.Trim()==name&&
            name.EndsWith(".json",StringComparison.OrdinalIgnoreCase)&&name.IndexOfAny(Path.GetInvalidFileNameChars())<0;
        save.ToolTip=pending?"请先加入此来源或清空待加入的输入。":"使用新的 .json 文件名，不覆盖已有清单。";
    }
    async void Run(Func<Task> action){
        if(busy)return;
        busy=true;UpdateActions();
        try{await action();}
        catch(InvalidDataException ex){status.Text=ex.Message;}
        catch(FileNotFoundException){status.Text="快照不存在，请核对文件名，必要时移除来源并重新添加。";}
        catch(IOException){status.Text="文件读取失败或清单已存在，请检查本机目录、文件占用和保存名称。";}
        catch(UnauthorizedAccessException){status.Text="没有访问权限。请使用独立的本机目录。";}
        catch(Exception){status.Text="无法完成操作，请核实输入文件、目录和清单名称。";}
        finally{busy=false;UpdateActions();}
        if(SavedFile!=null)Close();
    }
    static string Unquote(string text){
        text=text.Trim();
        return text.Length>=2&&text[0]=='"'&&text[^1]=='"'?text[1..^1]:text;
    }
    static void ReadFiles(string directory,SweepInput item){
        ShelfFiles.ReadSearch(directory,item.Search);
        if(item.Detail!="")ShelfFiles.ReadSnapshot(directory,item.Detail);
    }
    async Task Add(){
        if(source.SelectedItem is not SourceProvider provider)return;
        var from=Unquote(search.Text);var info=Unquote(detail.Text);
        var directory=ShelfFiles.Folder(Path.GetDirectoryName(from)??"");
        if(folder!=null&&!directory.Equals(folder,StringComparison.OrdinalIgnoreCase)||
           info!=""&&!directory.Equals(ShelfFiles.Folder(Path.GetDirectoryName(info)??""),StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("所有搜索结果和详情须在同一目录。");
        if(!int.TryParse(offset.Text.Trim(),NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out var shift)||shift is <-10000 or >10000)
            throw new InvalidDataException("请填写 -10000 到 10000 的整数集号偏移。");
        var route=line.Text.Trim();
        if(info==""&&(route!=""||shift!=0))throw new InvalidDataException("请先选择详情再设置线路和集号偏移。");
        var item=new SweepInput(provider.Name,Path.GetFileName(from),Path.GetFileName(info),route,shift);
        new SweepManifest(1,subject,season,[..items,item]).Validate(filename.Text);
        status.Text="正在检查快照文件…";
        await Task.Run(()=>ReadFiles(directory,item));
        folder=directory;items.Add(item);
        ClearFields();Refresh();
        rows.SelectedItem=item;rows.ScrollIntoView(item);
        status.Text=$"已加入 {item.Provider}。可换源继续添加，或保存后联搜核对内容。";
    }
    async Task Save(){
        if(folder==null||items.Count==0)return;
        var directory=folder;
        var file=Path.Combine(directory,filename.Text);
        var manifest=new SweepManifest(1,subject,season,items.ToArray());
        status.Text="正在复查快照并保存新清单…";
        await Task.Run(()=>{
            foreach(var item in manifest.Inputs)ReadFiles(directory,item);
            manifest.SaveNew(file);
        });
        SavedFile=file;
    }
}
