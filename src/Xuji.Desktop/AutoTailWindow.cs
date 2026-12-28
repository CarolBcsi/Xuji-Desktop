using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using Xuji.Core;

namespace Xuji.Desktop;

// Keep the three drafts local until the media checks and the versioned save finish.
internal sealed class AutoTailWindow : Window {
    static readonly string[] Titles=["快速版","第一阶段长版","第二阶段长版"];
    static readonly AutoTailKind[] Kinds=Enum.GetValues<AutoTailKind>();
    sealed record Segment(string Path,long Bytes){
        public string Name=>System.IO.Path.GetFileName(Path);
        public string Folder=>System.IO.Path.GetDirectoryName(Path)??"";
        public string Size=>Bytes<=0?"缺失或不可用":DisplaySize(Bytes);
    }
    // Repeated clips must remain distinct even when the exact same file is selected.
    sealed record Row(int Number,Segment File);
    static string DisplaySize(double bytes)=>bytes switch{
        <1048576=>$"{bytes/1024:N1} KB",<1073741824=>$"{bytes/1048576:N1} MB",_=>$"{bytes/1073741824:N2} GB"
    };
    readonly List<Segment>[] lists=[[],[],[]];
    readonly bool[] cleared=new bool[3],defaults=new bool[3];
    readonly string?[] issues=new string?[3];
    readonly Button[] modes=new Button[3];
    readonly TextBlock[] summaries=new TextBlock[3];
    readonly DataGrid grid=new(){Name="AutoTailFiles",IsReadOnly=true,CanUserAddRows=false,
        AutoGenerateColumns=false,CanUserSortColumns=false,CanUserReorderColumns=false,
        HeadersVisibility=DataGridHeadersVisibility.Column,SelectionMode=DataGridSelectionMode.Extended,
        SelectionUnit=DataGridSelectionUnit.FullRow};
    readonly TextBlock note=new(){Name="AutoTailStatus",TextWrapping=TextWrapping.Wrap,
        VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,12,0)};
    readonly TextBlock info=new(){Name="AutoTailInfo",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(2,6,2,10)};
    readonly DockPanel editor=new();
    readonly Button save,close,remove,up,down,top,bottom,restore,add;
    AutoTailConfig saved=AutoTailSettings.Read();
    int active;
    CancellationTokenSource? saving;
    List<Segment> Current=>lists[active];
    bool Dirty(int i)=>cleared[i]||!lists[i].Select(x=>x.Path).SequenceEqual(saved.Files((AutoTailKind)i));
    bool Changed=>Kinds.Any(k=>Dirty((int)k));
    static Button ActionButton(string name,string text,Action action,string? tip=null){
        var button=new Button{Name="AutoTail"+name,Content=text,MinHeight=32,ToolTip=tip,Margin=new Thickness(0,2,6,2)};
        button.Click+=(_,_)=>action();
        return button;
    }
    public AutoTailWindow(){
        Title="自动拼接素材";Name="AutoTailEditor";CreatorVisual.WindowStyle(this);FontSize=13;
        Width=Math.Min(1040,SystemParameters.WorkArea.Width);Height=Math.Min(830,SystemParameters.WorkArea.Height);
        MinWidth=720;MinHeight=520;WindowStartupLocation=WindowStartupLocation.CenterOwner;
        var root=new DockPanel{Margin=new Thickness(18,15,18,14)};
        Content=new Border{Background=SourceUi.Canvas,Child=root};
        save=ActionButton("Save","保存全部",async ()=>await Save(),"核验并保存修改过的方案  Ctrl+S");
        SourceUi.Primary(save);
        close=ActionButton("Close","关闭",()=>{if(saving!=null)saving.Cancel();else Close();});
        close.Margin=new Thickness(0,2,0,2);
        var footer=new DockPanel{Margin=new Thickness(0,10,0,0)};
        DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);
        foreach(var b in new[]{close,save}){DockPanel.SetDock(b,Dock.Right);footer.Children.Add(b);}
        var messages=new ScrollViewer{Content=note,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            MaxHeight=62,VerticalAlignment=VerticalAlignment.Center};
        footer.Children.Add(messages);
        root.Children.Add(editor);
        var header=new StackPanel();
        DockPanel.SetDock(header,Dock.Top);editor.Children.Add(header);
        header.Children.Add(SourceUi.Heading("\uE8B2","自动拼接素材"));
        header.Children.Add(new TextBlock{Text=$"正片后按顺序拼接。可拖入多个本机 MP4，允许重复，每版最多 {AutoTailSettings.MaxSegments} 段。",
            Foreground=SourceUi.Secondary,Margin=new Thickness(0,0,0,10),TextWrapping=TextWrapping.Wrap});
        var tabs=new UniformGrid{Rows=1,Columns=3,Margin=new Thickness(0,0,0,9)};
        header.Children.Add(tabs);
        foreach(var kind in Kinds){
            int index=(int)kind;
            var title=new TextBlock{Text=Titles[index],FontSize=15,FontWeight=FontWeights.SemiBold};
            summaries[index]=new TextBlock{FontSize=13,Margin=new Thickness(0,4,0,0),
                TextTrimming=TextTrimming.CharacterEllipsis};
            var tab=modes[index]=ActionButton(kind.ToString(),"",()=>{active=index;Refresh();});
            tab.HorizontalContentAlignment=HorizontalAlignment.Stretch;
            tab.Padding=new Thickness(14,10,14,10);
            tab.Margin=new Thickness(index==0?0:4,0,index==2?0:4,0);
            tab.Content=new StackPanel{Children={title,summaries[index]}};
            tabs.Children.Add(tab);
        }
        add=ActionButton("Add","添加 MP4…",Pick,"一次选择多个素材  Ctrl+O");
        SourceUi.Primary(add);
        remove=ActionButton("Remove","移除",Remove,"只移出列表，保留原文件  Delete");
        up=ActionButton("Up","上移",()=>Move(-1),"向前移动一段  Alt+↑");
        down=ActionButton("Down","下移",()=>Move(1),"向后移动一段  Alt+↓");
        top=ActionButton("Top","置顶",()=>Move(-2),"将选中项按原顺序放到开头");
        bottom=ActionButton("Bottom","置底",()=>Move(2),"将选中项按原顺序放到末尾");
        restore=ActionButton("Default","恢复本版默认",()=>{Current.Clear();cleared[active]=false;Refresh();},
            "仅恢复当前方案，保存后生效。原文件会保留。");
        header.Children.Add(new WrapPanel{Children={add,remove,up,down,top,bottom,restore}});
        header.Children.Add(info);
        void Column(string title,string property,int size,bool star=false){
            grid.Columns.Add(new DataGridTextColumn{Header=title,Binding=new Binding(property),
                Width=new DataGridLength(size,star?DataGridLengthUnitType.Star:DataGridLengthUnitType.Pixel)});
        }
        Column("顺序","Number",58);Column("素材名称","File.Name",5,true);
        Column("大小","File.Size",122);Column("所在目录","File.Folder",6,true);
        editor.Children.Add(SourceUi.List(grid,"拖入 MP4 或点击「添加 MP4…」开始自定义"));
        grid.SelectionChanged+=(_,_)=>UpdateButtons();
        AllowDrop=true;
        PreviewDragOver+=(_,e)=>{
            e.Effects=saving==null&&e.Data.GetDataPresent(DataFormats.FileDrop)?DragDropEffects.Copy:DragDropEffects.None;
            e.Handled=true;
        };
        PreviewDrop+=(_,e)=>{
            e.Handled=true;
            AcceptDrop(e.Data);
        };
        PreviewKeyDown+=(_,e)=>{
            var key=e.Key==Key.System?e.SystemKey:e.Key;
            if(key==Key.Escape){e.Handled=true;Close();return;}
            if(saving!=null)return;
            var button=(Keyboard.Modifiers,key) switch{
                (ModifierKeys.Control,Key.O)=>add,(ModifierKeys.Control,Key.S)=>save,
                (ModifierKeys.None,Key.Delete)=>remove,(ModifierKeys.Alt,Key.Up)=>up,
                (ModifierKeys.Alt,Key.Down)=>down,_=>null
            };
            if(button==null)return;
            e.Handled=true;
            if(button.IsEnabled)button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        };
        Closing+=(_,e)=>{
            if(saving!=null){e.Cancel=true;saving.Cancel();return;}
            if(Changed)e.Cancel=MessageBox.Show(this,"放弃尚未保存的拼接修改？","自动拼接素材",
                MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes;
        };
        LoadSaved();
    }
    static Segment ReadFile(string path){
        try{
            var file=new FileInfo(ShelfFiles.Sample(Path.GetDirectoryName(path)!,Path.GetFileName(path)));
            return new(file.FullName,file.Exists?file.Length:0);
        }catch(Exception e)when(e is IOException or InvalidDataException or ArgumentException or UnauthorizedAccessException or NotSupportedException){
            return new(path,0);
        }
    }
    void LoadSaved(){
        var checkedFiles=new Dictionary<string,Segment>(StringComparer.OrdinalIgnoreCase);
        foreach(var kind in Kinds){
            int i=(int)kind;
            lists[i].Clear();cleared[i]=false;
            defaults[i]=AutoTailSettings.DefaultAvailable(kind);
            issues[i]=AutoTailSettings.Issue(kind);
            foreach(var file in saved.Files(kind)){
                if(!checkedFiles.TryGetValue(file,out var clip))checkedFiles[file]=clip=ReadFile(file);
                lists[i].Add(clip);
            }
        }
        Refresh();
    }
    void Status(string message,Brush? color=null){note.Text=message;note.Foreground=color??SourceUi.Secondary;}
    void Refresh(IEnumerable<int>? selected=null){
        for(int i=0;i<lists.Length;i++){
            int count=lists[i].Count,missing=lists[i].Count(x=>x.Bytes<=0);
            bool dirty=Dirty(i),problem=cleared[i]||missing>0||(!dirty&&issues[i]!=null)||(count==0&&!defaults[i]);
            string label=cleared[i]?"待添加或恢复默认":count==0?defaults[i]?"默认素材":"默认素材缺失":
                $"{count} 段"+(missing>0?$" · {missing} 段不可用":problem?" · 待核对":"");
            var tab=modes[i];var text=summaries[i];
            text.Text=label+(dirty?"  ·  未保存":"");
            text.Foreground=problem?SourceUi.Danger:SourceUi.Secondary;
            tab.Background=i==active?SourceUi.Soft:Brushes.White;
            tab.BorderBrush=i==active?SourceUi.Accent:SourceUi.Edge;
            tab.Foreground=i==active?SourceUi.Accent:SourceUi.Ink;
            AutomationProperties.SetName(tab,Titles[i]+" "+text.Text+(i==active?" 已选中":""));
        }
        string fileName=AutoTailSettings.DefaultName((AutoTailKind)active);
        var reason=cleared[active]?"列表已清空，请添加素材或点击「恢复本版默认」。":
            Current.Count==0&&!defaults[active]?$"未找到默认素材「{fileName}」，可另选本机 MP4。":
            !Dirty(active)?issues[active]:Current.FindIndex(x=>x.Bytes<=0) is >=0 and var missingIndex?
            $"第 {missingIndex+1} 段已不可用，请移除后重新添加。":null;
        info.Text=reason??(Current.Count==0?$"当前默认素材为「{fileName}」。添加素材后将改用下方列表。":
            $"共 {Current.Count} 段   ·   {DisplaySize(Current.Sum(x=>(double)x.Bytes))}   ·   按住 Ctrl 或 Shift 可多选，Alt + ↑ / ↓ 调整顺序。");
        info.Foreground=reason!=null?SourceUi.Danger:SourceUi.Secondary;
        AutomationProperties.SetName(grid,Titles[active]+"拼接顺序");
        var rows=Current.Select((file,index)=>new Row(index+1,file)).ToArray();
        grid.ItemsSource=rows;
        if(selected!=null)foreach(int index in selected)grid.SelectedItems.Add(rows[index]);
        if(grid.SelectedItems.Count>0)grid.ScrollIntoView(grid.SelectedItems[0]);
        UpdateButtons();
        int unfinished=Array.IndexOf(cleared,true);
        if(unfinished>=0)Status(Titles[unfinished]+"已清空，请补充素材或恢复默认。",SourceUi.Danger);
        else Status(Changed?"修改尚未生效。保存后仅用于后续新任务。":"保存后仅用于后续新任务，已开始的渲染保持原方案。");
    }
    int[] Selection()=>grid.SelectedItems.Cast<Row>().Select(x=>x.Number-1).Order().ToArray();
    void UpdateButtons(){
        var selected=Selection();
        remove.IsEnabled=selected.Length>0;
        up.IsEnabled=top.IsEnabled=selected.Length>0&&selected[^1]>=selected.Length;
        down.IsEnabled=bottom.IsEnabled=selected.Length>0&&selected[0]<Current.Count-selected.Length;
        restore.IsEnabled=Current.Count>0||cleared[active];
        add.IsEnabled=Current.Count<AutoTailSettings.MaxSegments;
        save.IsEnabled=saving==null&&!cleared.Contains(true)&&(Changed||issues.Any(x=>x!=null));
    }
    void Pick(){
        var picker=new OpenFileDialog{Title="按顺序添加拼接素材",Filter="本机视频 (*.mp4)|*.mp4",
            Multiselect=true,CheckFileExists=true,AddToRecent=false,DereferenceLinks=false};
        if(picker.ShowDialog(this)==true)AddFiles(picker.FileNames);
    }
    internal void AcceptDrop(IDataObject data){
        try{
            if(saving==null&&data.GetData(DataFormats.FileDrop,false) is string[] paths)AddFiles(paths);
        }catch(System.Runtime.InteropServices.ExternalException){
            Status("未能读取拖入的文件，请使用「添加 MP4…」。",SourceUi.Danger);
        }
    }
    internal void AddFiles(string[] paths){
        if(saving!=null||paths.Length==0)return;
        if(Current.Count+paths.Length>AutoTailSettings.MaxSegments){
            Status($"本版还可添加 {AutoTailSettings.MaxSegments-Current.Count} 段，本次未添加。",SourceUi.Danger);return;
        }
        var batch=paths.Select(ReadFile).ToArray();
        if(batch.FirstOrDefault(x=>x.Bytes<=0) is {} bad){
            Status($"未添加本批素材。「{bad.Name}」缺失、为空或不是可用的本机 MP4。",SourceUi.Danger);return;
        }
        int start=Current.Count;
        Current.AddRange(batch);cleared[active]=false;
        Refresh(Enumerable.Range(start,batch.Length));
    }
    void Remove(){
        var selected=Selection();if(selected.Length==0)return;
        foreach(int index in selected.Reverse())Current.RemoveAt(index);
        cleared[active]=Current.Count==0;
        Refresh(Current.Count==0?null:[Math.Min(selected[0],Current.Count-1)]);
    }
    void Move(int direction){
        // Reorder by position, never by path. Adjacent selections move as one block.
        var indices=Selection().ToHashSet();
        var order=Enumerable.Range(0,Current.Count).ToArray();
        if(Math.Abs(direction)==2)order=order.OrderBy(i=>indices.Contains(i)?direction:0).ToArray();
        else{
            foreach(int i in direction<0?indices.Order():indices.OrderDescending()){
                int next=i+direction;
                if(next>=0&&next<order.Length&&!indices.Contains(order[next]))(order[i],order[next])=(order[next],order[i]);
            }
        }
        var clips=order.Select(i=>Current[i]).ToArray();
        Current.Clear();Current.AddRange(clips);
        Refresh(Enumerable.Range(0,order.Length).Where(i=>indices.Contains(order[i])));
    }
    async Task Save(){
        if(!save.IsEnabled||saving!=null)return;
        using var cts=new CancellationTokenSource();
        saving=cts;editor.IsEnabled=false;save.IsEnabled=false;close.Content="取消保存";
        try{
            Status("正在检查素材和音视频轨道…");
            var progress=new Progress<string>(msg=>{if(saving==cts)Status(msg);});
            string[] Paths(int i)=>lists[i].Select(x=>x.Path).ToArray();
            var edited=saved with{Quick=Paths(0),First=Paths(1),Second=Paths(2)};
            saved=await AutoTailSettings.SaveAsync(saved,edited,cts.Token,progress);
            LoadSaved();
            int issue=Array.FindIndex(issues,x=>x!=null);
            if(issue>=0)Status("修改已保存。"+issues[issue],SourceUi.Danger);
            else Status("已保存。后续新任务按对应版本的顺序拼接。",SourceUi.Good);
        }catch(OperationCanceledException){Status("已取消保存，保留本次编辑。");}
        catch(Exception error){Status("未保存。"+error.Message,SourceUi.Danger);}
        finally{saving=null;editor.IsEnabled=true;close.Content="关闭";UpdateButtons();}
    }
}
