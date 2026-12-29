using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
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
    static readonly string[] Titles=["快速版 · 短片尾","第一档 · 加长片尾","第二档 · 最长片尾"];
    static readonly AutoTailKind[] Kinds=Enum.GetValues<AutoTailKind>();
    sealed record Segment(string Path,long Bytes){
        public long Ticks {get;init;}
        public string Name=>System.IO.Path.GetFileName(Path);
        public string Folder=>System.IO.Path.GetDirectoryName(Path)??"";
        public string Size=>Bytes<=0?"缺失或不可用":DisplaySize(Bytes);
    }
    // Repeated clips must remain distinct even when the exact same file is selected.
    sealed class Row(int number,Segment file):INotifyPropertyChanged {
        public int Number=>number;
        public Segment File=>file;
        public string Duration {get;private set;}="";
        public event PropertyChangedEventHandler? PropertyChanged;
        public void SetDuration(string value){
            if(Duration==value)return;
            Duration=value;
            PropertyChanged?.Invoke(this,new(nameof(Duration)));
        }
    }
    readonly record struct Timing(double Seconds,string Display);
    readonly Dictionary<Segment,Timing> timings=[];
    readonly CancellationTokenSource lifetime=new();
    bool reading;
    readonly Segment?[] installed=new Segment?[3];
    static string DisplaySize(double bytes)=>bytes switch{
        <1048576=>$"{bytes/1024:N1} KB",<1073741824=>$"{bytes/1048576:N1} MB",_=>$"{bytes/1073741824:N2} GB"
    };
    readonly List<Segment>[] lists=[[],[],[]];
    readonly bool[] cleared=new bool[3],defaults=new bool[3];
    readonly string?[] issues=new string?[3];
    readonly Button[] modes=new Button[3];
    readonly TextBlock[] summaries=new TextBlock[3];
    readonly TextBlock[] filenames=new TextBlock[3];
    readonly DataGrid grid=new(){Name="AutoTailFiles",IsReadOnly=true,CanUserAddRows=false,
        AutoGenerateColumns=false,CanUserSortColumns=false,CanUserReorderColumns=false,
        HeadersVisibility=DataGridHeadersVisibility.Column,SelectionMode=DataGridSelectionMode.Extended,
        SelectionUnit=DataGridSelectionUnit.FullRow};
    readonly TextBlock note=new(){Name="AutoTailStatus",TextWrapping=TextWrapping.Wrap,
        VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,12,0)};
    readonly TextBlock info=new(){Name="AutoTailInfo",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(2,6,2,10)};
    readonly DockPanel editor=new();
    readonly Button save,close,remove,up,down,top,bottom,restore,add,replace,reveal;
    AutoTailConfig saved=AutoTailSettings.Read();
    int active;
    CancellationTokenSource? saving;
    List<Segment> Current=>lists[active];
    bool IsDefault(int index)=>!cleared[index]&&lists[index].Count==0;
    IReadOnlyList<Segment> Shown(int index)=>IsDefault(index)&&installed[index] is {} file?[file]:lists[index];
    bool Dirty(int i)=>cleared[i]||!lists[i].Select(x=>x.Path).SequenceEqual(saved.Files((AutoTailKind)i));
    bool Changed=>Kinds.Any(k=>Dirty((int)k));
    static Button ActionButton(string name,string text,Action action,string? tip=null){
        var button=new Button{Name="AutoTail"+name,Content=text,MinHeight=32,ToolTip=tip,Margin=new Thickness(0,2,6,2)};
        button.Click+=(_,_)=>action();
        return button;
    }
    public AutoTailWindow():this(null,null){}
    internal AutoTailWindow(Func<string?>? chooseReplacement,Action<string>? showFile){
        Title="加长视频 · 自动拼接素材";Name="AutoTailEditor";CreatorVisual.WindowStyle(this);FontSize=13;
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
        header.Children.Add(SourceUi.Heading("\uE8B2","加长视频与拼接顺序"));
        header.Children.Add(new TextBlock{Name="AutoTailUsage",Text=
            "普通投稿默认用快速版。允许加长修订时，依次改用第一档、第二档。\n"+
            "整部分 P 默认不加片尾，指定单集也可依次用快速版、第一档、第二档。停投名单里恢复的单集分 P 只试投一次。",
            Foreground=SourceUi.Secondary,Margin=new Thickness(0,0,0,9),TextWrapping=TextWrapping.Wrap,
            ToolTip=EpisodeSplitEditor.SeriesRule+"\n"+EpisodeSplitEditor.TrialRule+"\n指定单独片尾的分段按自己的设置执行。"});
        var tabs=new UniformGrid{Rows=1,Columns=3,Margin=new Thickness(0,0,0,9)};
        header.Children.Add(tabs);
        foreach(var kind in Kinds){
            int index=(int)kind;
            var title=new TextBlock{Text=Titles[index],FontSize=15,FontWeight=FontWeights.SemiBold};
            filenames[index]=new TextBlock{Name="AutoTailNames"+kind,FontSize=13,Margin=new Thickness(0,4,0,0),
                TextTrimming=TextTrimming.CharacterEllipsis};
            summaries[index]=new TextBlock{Name="AutoTailTotal"+kind,FontSize=12,Margin=new Thickness(0,2,0,0),
                TextTrimming=TextTrimming.CharacterEllipsis};
            var tab=modes[index]=ActionButton(kind.ToString(),"",()=>{active=index;Refresh();});
            tab.HorizontalContentAlignment=HorizontalAlignment.Stretch;
            tab.Padding=new Thickness(10,7,10,7);
            tab.Margin=new Thickness(index==0?0:4,0,index==2?0:4,0);
            tab.Content=new StackPanel{Children={title,filenames[index],summaries[index]}};
            tabs.Children.Add(tab);
        }
        add=ActionButton("Add","添加 MP4…",Pick,$"按顺序添加，可重复，每档最多 {AutoTailSettings.MaxSegments} 段。Ctrl+O");
        SourceUi.Primary(add);
        replace=ActionButton("Replace","替换所选…",()=>Replace(chooseReplacement??ChooseReplacement),
            "仅替换选中的这一段，原文件和其他片段保留。Ctrl+R");
        reveal=ActionButton("Reveal","查看文件",()=>Reveal(showFile??ShowInFolder),"在本机文件夹中选中这段视频。Ctrl+Enter");
        remove=ActionButton("Remove","移除",Remove,"只移出列表，保留原文件  Delete");
        up=ActionButton("Up","上移",()=>Move(-1),"向前移动一段  Alt+↑");
        down=ActionButton("Down","下移",()=>Move(1),"向后移动一段  Alt+↓");
        top=ActionButton("Top","置顶",()=>Move(-2),"将选中项按原顺序放到开头");
        bottom=ActionButton("Bottom","置底",()=>Move(2),"将选中项按原顺序放到末尾");
        restore=ActionButton("Default","恢复本版默认",()=>{Current.Clear();cleared[active]=false;Refresh();},
            "仅恢复当前方案，保存后生效。原文件会保留。");
        var actions=new WrapPanel{Children={add,replace,reveal,remove,up,down,top,bottom,restore}};
        foreach(Button action in actions.Children)action.Padding=new Thickness(8,4,8,4);
        header.Children.Add(actions);
        header.Children.Add(info);
        void Column(string title,string property,int size,bool star=false){
            grid.Columns.Add(new DataGridTextColumn{Header=title,Binding=new Binding(property),
                Width=new DataGridLength(size,star?DataGridLengthUnitType.Star:DataGridLengthUnitType.Pixel)});
        }
        Column("顺序","Number",55);Column("素材名称","File.Name",5,true);
        Column("时长","Duration",105);Column("大小","File.Size",112);Column("所在目录","File.Folder",6,true);
        grid.LoadingRow+=(_,e)=>e.Row.ToolTip=((Row)e.Row.Item).File.Path;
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
                (ModifierKeys.Control,Key.R)=>replace,(ModifierKeys.Control,Key.Enter)=>reveal,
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
        Loaded+=(_,_)=>_ = ReadTimings(lifetime.Token);
        Closed+=(_,_)=>{lifetime.Cancel();lifetime.Dispose();};
        LoadSaved();
    }
    static Segment ReadFile(string path){
        try{
            var file=new FileInfo(ShelfFiles.Sample(Path.GetDirectoryName(path)!,Path.GetFileName(path)));
            return file.Exists?new(file.FullName,file.Length){Ticks=file.LastWriteTimeUtc.Ticks}:new(file.FullName,0);
        }catch(Exception e)when(e is IOException or InvalidDataException or ArgumentException or UnauthorizedAccessException or NotSupportedException){
            return new(path,0);
        }
    }
    void LoadSaved(){
        var checkedFiles=new Dictionary<string,Segment>(StringComparer.OrdinalIgnoreCase);
        foreach(var kind in Kinds){
            int i=(int)kind;
            lists[i].Clear();cleared[i]=false;
            installed[i]=null;
            defaults[i]=AutoTailSettings.DefaultAvailable(kind);
            if(defaults[i]){
                try{
                    var path=AutoTailSettings.DefaultPath(kind);
                    if(path.Length!=0&&ReadFile(path) is {Bytes:>0} item)installed[i]=item;
                }catch(Exception e)when(e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException){}
                defaults[i]=installed[i]!=null;
            }
            issues[i]=AutoTailSettings.Issue(kind);
            foreach(var file in saved.Files(kind)){
                if(!checkedFiles.TryGetValue(file,out var clip))checkedFiles[file]=clip=ReadFile(file);
                lists[i].Add(clip);
            }
        }
        Refresh();
    }
    void Status(string message,Brush? color=null){note.Text=message;note.Foreground=color??SourceUi.Secondary;}
    static string Clock(double seconds){
        long tenths=(long)Math.Round(seconds*10,MidpointRounding.AwayFromZero);
        return $"{tenths/36000:00}:{tenths/600%60:00}:{tenths/10%60:00}"+(tenths%10==0?"":"."+tenths%10);
    }
    Timing Duration(Segment file)=>file.Bytes<=0?new(0,"文件缺失"):
        timings.TryGetValue(file,out var result)?result:new(0,"读取中…");
    static string? ProbeTool(){
        using var db=new Store(RuntimePaths.Database);
        string? encoder=db.ConfiguredEncoder();
        if(encoder==null||!EnvironmentCheck.Pair(encoder))return null;
        var probe=Path.Combine(Path.GetDirectoryName(encoder)!,"ffprobe.exe");
        MediaEngine.RejectLinks(encoder);MediaEngine.RejectLinks(probe);
        return probe;
    }
    static async Task<Timing> ReadTiming(Segment file,string? probe,CancellationToken token){
        if(probe==null)return new(0,"待配 FFmpeg");
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(8));
        try{
            if(file!=ReadFile(file.Path))return new(0,"文件已变化");
            // Read the MP4 video track's own duration. No stream analysis,
            // audio/video decoding, frame extraction or network protocols.
            var text=await MediaEngine.Run(probe,["-v","error","-protocol_whitelist","file","-f","mov",
                "-nofind_stream_info","-select_streams","v:0","-show_entries","stream=duration",
                "-of","default=nw=1:nk=1",file.Path],limit.Token).ConfigureAwait(false);
            if(file!=ReadFile(file.Path))return new(0,"文件已变化");
            if(double.TryParse(text.Trim(),NumberStyles.Float,CultureInfo.InvariantCulture,out var value)&&
                value>0&&value<TimeSpan.MaxValue.TotalSeconds)return new(value,Clock(value));
            return new(0,"时长未知");
        }catch(OperationCanceledException)when(!token.IsCancellationRequested){return new(0,"读取超时");}
        catch(Exception e)when(e is not (OutOfMemoryException or OperationCanceledException)){return new(0,"读取失败");}
    }
    // One probe at a time. Reconsider the active group between files so opening
    // another tab doesn't queue behind the remaining files in the first one.
    async Task ReadTimings(CancellationToken token){
        if(reading||token.IsCancellationRequested)return;
        reading=true;
        try{
            Segment? Next()=>Enumerable.Range(0,3).SelectMany(offset=>Shown((active+offset)%3))
                .FirstOrDefault(file=>file.Bytes>0&&!timings.ContainsKey(file));
            if(Next()==null)return;
            string? probe;
            try{probe=await Task.Run(ProbeTool,token);}
            catch(Exception e)when(e is not (OutOfMemoryException or OperationCanceledException)){probe=null;}
            while(!token.IsCancellationRequested&&Next() is {} file){
                var result=await Task.Run(()=>ReadTiming(file,probe,token),token);
                if(token.IsCancellationRequested)return;
                timings[file]=result;
                RefreshDurations();
            }
        }catch(OperationCanceledException)when(token.IsCancellationRequested){}
        finally{reading=false;}
    }
    void RefreshDurations(){
        for(int i=0;i<lists.Length;i++){
            var files=Shown(i);
            int count=files.Count,missing=files.Count(x=>x.Bytes<=0);
            bool dirty=Dirty(i),problem=cleared[i]||missing>0||(!dirty&&issues[i]!=null)||(count==0&&!defaults[i]);
            var durations=files.Select(Duration).ToArray();
            string total=durations.Any(x=>x.Seconds<=0)?durations.First(x=>x.Seconds<=0).Display:
                "共 "+Clock(durations.Sum(x=>x.Seconds));
            string label=cleared[i]?"待添加或恢复默认":count==0?"默认素材缺失":
                (IsDefault(i)?"默认":$"{count} 段")+(missing>0?$" · 缺 {missing} 段":problem?" · 待核对":" · "+total);
            var tab=modes[i];var text=summaries[i];
            filenames[i].Text=cleared[i]?"尚未选择":count==0?AutoTailSettings.DefaultName((AutoTailKind)i):
                string.Join(" → ",files.Take(2).Select(x=>x.Name))+(count>2?" …":"");
            text.Text=label+(dirty?" · 未保存":"");
            text.Foreground=problem?SourceUi.Danger:SourceUi.Secondary;
            tab.Background=i==active?SourceUi.Soft:Brushes.White;
            tab.BorderBrush=i==active?SourceUi.Accent:SourceUi.Edge;
            tab.Foreground=i==active?SourceUi.Accent:SourceUi.Ink;
            tab.ToolTip=Titles[i]+" · "+text.Text+string.Concat(files.Select((file,j)=>$"\n{j+1}. {file.Name}   {durations[j].Display}"));
            AutomationProperties.SetName(tab,Titles[i]+" "+filenames[i].Text+" "+text.Text+(i==active?" 已选中":""));
        }
        if(grid.ItemsSource is Row[] rows)
            foreach(var row in rows)row.SetDuration(Duration(row.File).Display);
    }
    void Refresh(IEnumerable<int>? selected=null){
        string fileName=installed[active]?.Name??AutoTailSettings.DefaultName((AutoTailKind)active);
        var reason=cleared[active]?"列表已清空，请添加素材或点击「恢复本版默认」。":
            Current.Count==0&&!defaults[active]?$"未找到默认素材「{fileName}」，可另选本机 MP4。":
            !Dirty(active)?issues[active]:Current.FindIndex(x=>x.Bytes<=0) is >=0 and var missingIndex?
            $"第 {missingIndex+1} 段已不可用，请选中后替换或移除。":null;
        info.Text=reason??(Current.Count==0?"当前使用默认片尾。添加或拖入 MP4 后改用自定义列表，原文件保留。":
            $"正片后依次拼接以下 {Current.Count} 段 · {DisplaySize(Current.Sum(x=>(double)x.Bytes))} · Ctrl 或 Shift 多选，Alt + ↑ / ↓ 调整顺序。");
        info.ToolTip=$"支持拖入本地 MP4，允许重复，每档最多 {AutoTailSettings.MaxSegments} 段。时长合计仅含片尾，按各段视频轨计算。";
        info.Foreground=reason!=null?SourceUi.Danger:SourceUi.Secondary;
        AutomationProperties.SetName(grid,Titles[active]+"拼接顺序");
        var rows=Shown(active).Select((file,index)=>new Row(index+1,file)).ToArray();
        grid.ItemsSource=rows;
        RefreshDurations();
        if(IsLoaded)_=ReadTimings(lifetime.Token);
        if(IsDefault(active)&&rows.Length==1)grid.SelectedIndex=0;
        if(selected!=null)foreach(int index in selected)grid.SelectedItems.Add(rows[index]);
        if(grid.SelectedItems.Count>0)grid.ScrollIntoView(grid.SelectedItems[0]);
        UpdateButtons();
        int unfinished=Array.IndexOf(cleared,true);
        if(unfinished>=0)Status(Titles[unfinished]+"已清空，请补充素材或恢复默认。",SourceUi.Danger);
        else Status(Changed?"修改尚未生效。保存后仅用于后续新任务。":"保存后仅用于后续新任务，已开始的渲染保持原方案。");
    }
    int[] Selection()=>Current.Count==0?[]:grid.SelectedItems.Cast<Row>().Select(x=>x.Number-1).Order().ToArray();
    void UpdateButtons(){
        var selected=Selection();
        replace.IsEnabled=grid.SelectedItems.Count==1;
        reveal.IsEnabled=replace.IsEnabled&&grid.SelectedItem is Row {File.Bytes:>0};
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
    string? ChooseReplacement(){
        var picker=new OpenFileDialog{Title="选择替换这一段的 MP4",Filter="本机视频 (*.mp4)|*.mp4",
            Multiselect=false,CheckFileExists=true,AddToRecent=false,DereferenceLinks=false};
        return picker.ShowDialog(this)==true?picker.FileName:null;
    }
    void Replace(Func<string?> pick){
        if(saving!=null||grid.SelectedItems.Count!=1||grid.SelectedItem is not Row row)return;
        int index=active;
        if(pick() is not {} path||active!=index||grid.SelectedItem!=row||saving!=null)return;
        var clip=ReadFile(path);
        if(clip.Bytes<=0){
            Status("未替换。请选择存在且非空的本机 MP4。",SourceUi.Danger);return;
        }
        if(IsDefault(active))Current.Add(clip);
        else Current[row.Number-1]=clip;
        cleared[active]=false;
        if(timings.TryGetValue(clip,out var value)&&value.Seconds==0)timings.Remove(clip);
        Refresh([row.Number-1]);
    }
    static void ShowInFolder(string path){
        var explorer=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe");
        using var viewer=Process.Start(new ProcessStartInfo(explorer){UseShellExecute=false,Arguments="/select,\""+path+"\""});
    }
    void Reveal(Action<string> show){
        if(saving!=null||grid.SelectedItems.Count!=1||grid.SelectedItem is not Row row)return;
        var file=ReadFile(row.File.Path);
        if(file.Bytes<=0||file!=row.File){
            Status("文件已移走或有变化。请重新选择本机素材。",SourceUi.Danger);return;
        }
        try{show(file.Path);}
        catch(Exception e)when(e is Win32Exception or IOException or InvalidOperationException or UnauthorizedAccessException){
            Status("无法打开文件位置。"+e.Message,SourceUi.Danger);
        }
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
