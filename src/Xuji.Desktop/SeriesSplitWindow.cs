using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Xuji.Core;

namespace Xuji.Desktop;

internal sealed record SeriesSplitRow(string Show,int Subject,long Collection,string Name,string Channel,
    bool Upload,bool Bound,SeriesSplitSetting? Setting){
    internal BangumiWatchRow? Enable {get;init;}
    internal bool Held {get;init;}
    internal bool FinalStop {get;init;}
    internal EpisodePostingChoice[] Singles {get;init;}=[];
    public string SingleSummary=>Singles.Length==0?"—":string.Join("、",Singles.Take(3).Select(x=>x.Episode))+
        (Singles.Length>3?$" 等 {Singles.Length} 集":"");
    public string UploadLabel=>Upload?"开启":"关闭";
    public string Mode=>FinalStop?"最终停投":!Upload?Held?"停投":"关闭":Setting==null?"普通":"分 P";
    public string Recipe=>Setting==null?"—":EpisodeSplitEditor.Describe(Setting.Recipe,true);
    public string Work=>Name;
    public string CollectionTitle=>Channel;
}

internal sealed partial class SeriesSplitWindow:Window {
    readonly CreatorWorkspace workspace;
    readonly SeriesUiContext context;
    readonly string? enableShow;
    readonly DataGrid list=new(){Name="SeriesSplitRows",IsReadOnly=true,AutoGenerateColumns=false,
        CanUserAddRows=false,CanUserDeleteRows=false,SelectionMode=DataGridSelectionMode.Single,HeadersVisibility=DataGridHeadersVisibility.Column};
    readonly TextBox search=new(){Name="SeriesSplitSearch",Width=215,MaxLength=160};
    readonly CheckBox only=new(){Name="SeriesSplitOnly",Content="仅看分 P 名单",VerticalAlignment=VerticalAlignment.Center,Margin=new(8,0,8,0)};
    readonly EpisodeSplitEditor editor=new("SeriesSplit",false);
    readonly Button save=ActionButton("SaveSeriesSplit","加入分 P 名单"),remove=ActionButton("RemoveSeriesSplit","移出分 P 名单");
    readonly TextBlock detail=Note("SeriesSplitDetail"),result=Note("SeriesSplitResult"),counts=Note("SeriesSplitCount"),
        rules=Note("SeriesSplitRules");
    SeriesSplitRow[] rows=[];
    bool busy,loading;

    static Button ActionButton(string name,string caption)=>new(){Name=name,Content=caption,Margin=new(2,3,6,3),Padding=new(11,5,11,5)};
    static TextBlock Note(string name)=>new(){Name=name,TextWrapping=TextWrapping.Wrap,Margin=new(3,4,3,4),VerticalAlignment=VerticalAlignment.Center};
    internal SeriesSplitWindow(CreatorWorkspace pane,string? selected=null,bool allowEnable=false){
        workspace=pane;context=pane.SeriesContext();
        enableShow=allowEnable?selected:null;
        SourceUi.Dialog(this);
        Title="分 P 名单 · 整部与单集";Width=925;Height=660;MinWidth=625;MinHeight=480;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        var root=new DockPanel{Margin=new(14)};
        Content=root;
        var heading=new TextBlock{Text=Title+"   ·   "+context.AccountLabel,
            FontWeight=FontWeights.SemiBold,FontSize=17,TextTrimming=TextTrimming.CharacterEllipsis,Margin=new(2,0,0,5)};
        var top=new StackPanel{Children={heading,new WrapPanel{Children={
            SourceUi.Search(search,"搜索节目、栏目或编号"),only,counts}}}};
        DockPanel.SetDock(top,Dock.Top);root.Children.Add(top);
        var close=ActionButton("CloseSeriesSplit","关闭");
        close.IsCancel=true;
        close.Click+=(_,_)=>Close();
        SourceUi.Primary(save);
        rules.Foreground=SourceUi.Secondary;
        SourceUi.AccentText(result);
        var buttons=new WrapPanel{Children={save,remove,close}};
        var settings=SourceUi.Card(new StackPanel{Children={ScopeControls(),detail,editor,rules,buttons,result}});
        var footer=new ScrollViewer{Content=settings,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
        root.SizeChanged+=(_,_)=>footer.MaxHeight=Math.Max(180,root.ActualHeight-215);
        DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);
        foreach(var (title,key,width) in new[]{("整部","Mode",62),("节目","Work",-3),("栏目 / 合集","CollectionTitle",-3),
                ("投稿","UploadLabel",60),("单集指定","SingleSummary",109),("整部方案","Recipe",-4)})
            list.Columns.Add(new DataGridTextColumn{Header=title,Binding=new Binding(key){Mode=BindingMode.OneWay},
                Width=width>0?new DataGridLength(width):new DataGridLength(-width,DataGridLengthUnitType.Star)});
        root.Children.Add(SourceUi.List(list,"暂无符合条件的节目，请检查追番与上传开关，或清除筛选。"));
        list.SelectionChanged+=(_,_)=>Select();
        search.TextChanged+=(_,_)=>Filter();
        only.Click+=(_,_)=>Filter();
        editor.Changed+=()=>{if(!loading){result.Text="";Preview();}};
        save.Click+=async(_,_)=>await Change(false);
        remove.Click+=async(_,_)=>await Change(true);
        Closing+=(_,e)=>{if(busy)e.Cancel=true;};
        Reload(selected);
    }
    void Reload(string? selected,long? selectedCollection=null){
        using var db=new Store(RuntimePaths.Database);
        var settings=db.SeriesSplitSettings(context.Uid);
        var singles=db.EpisodePostingModes(context.Uid).ToLookup(x=>(x.Show,x.Subject,x.Collection));
        var showsWithSingles=singles.Select(g=>g.Key.Show).ToHashSet();
        var byKey=settings.ToDictionary(r=>(r.Show,r.Subject,r.Collection));
        var occupied=settings.Where(r=>r.Collection>0).Select(r=>r.Collection).ToHashSet();
        var heldSeries=db.NativeSeriesHolds(context.Uid);
        var holds=heldSeries.Select(h=>(h.Show,h.Subject,h.Collection)).ToHashSet();
        var final=heldSeries.Where(h=>h.Final).Select(h=>(h.Show,h.Subject,h.Collection)).ToHashSet();
        var watches=db.BangumiWatchlist().Where(w=>w.Show!="").ToLookup(w=>w.Show);
        var subjects=db.NativeSubjectsFor(context.Uid);
        var groups=context.Directory.Seasons.ToDictionary(s=>s.Id);
        var calendar=db.BangumiEntries().ToDictionary(e=>e.Id);
        var all=db.Shows().Where(s=>!Store.IsOfflineSample(s)).ToArray();
        var current=all.Where(s=>s.Upload||selected==s.Id||settings.Any(p=>p.Show==s.Id)||holds.Any(h=>h.Show==s.Id)||
            showsWithSingles.Contains(s.Id))
            .Select(s=>{
                var subject=subjects.GetValueOrDefault(s.Id);
                long.TryParse(s.Season,out var id);
                var group=groups.GetValueOrDefault(id);
                var key=(s.Id,subject,id);
                var prior=byKey.GetValueOrDefault(key);
                bool held=holds.Contains(key);
                bool bound=subject>0&&(s.Season==""||id>0&&group is {State:0,Complete:true})&&
                    (prior!=null||!occupied.Contains(id));
                var enable=bound&&!final.Contains(key)&&!s.Upload&&s.Download&&s.Tracking&&(held||enableShow==s.Id)&&
                    watches[s.Id].ToArray() is [var watch]&&watch.Subject==subject?watch:null;
                var entry=calendar.GetValueOrDefault(subject);
                var work=WorkNames.WorkTitle(s,entry);
                return new SeriesSplitRow(s.Id,subject,id,work.Length>0?work:"节目名待核",
                    group?.Title??(s.Season==""?"待首次绑定":"合集待核"),s.Tracking&&s.Download&&s.Upload,bound,prior){
                        Enable=enable,Held=held,FinalStop=final.Contains(key),Singles=singles[key].ToArray()};
            }).ToArray();
        var active=current.Where(r=>r.Setting!=null).Select(r=>r.Setting!).ToHashSet();
        var historical=settings.Where(p=>!active.Contains(p)).Select(p=>
            new SeriesSplitRow(p.Show,p.Subject,p.Collection,calendar.GetValueOrDefault(p.Subject)?.Chinese is {Length:>0} name?name:"原节目",
                "历史绑定 · "+(p.Collection==0?"未绑定":groups.GetValueOrDefault(p.Collection)?.Title??p.Collection.ToString()),false,false,p));
        rows=current.Concat(historical).OrderByDescending(r=>r.Setting!=null||r.Singles.Length!=0).ThenBy(r=>r.Name).ToArray();
        Filter(selected,selectedCollection);
    }
    void Filter(string? selected=null,long? selectedCollection=null){
        if(selected==null&&list.SelectedItem is SeriesSplitRow last){selected=last.Show;selectedCollection=last.Collection;}
        var text=search.Text.Trim();
        var found=rows.Where(r=>(only.IsChecked!=true||r.Setting!=null||r.Singles.Length!=0)&&
            (r.Name.Contains(text,StringComparison.OrdinalIgnoreCase)||r.Channel.Contains(text,StringComparison.OrdinalIgnoreCase)||
             r.Collection.ToString().Contains(text)||r.Subject.ToString().Contains(text))).ToArray();
        counts.Text=$"整部 {rows.Count(r=>r.Setting!=null)} 部  ·  单集指定 {rows.Sum(r=>r.Singles.Length)} 集  ·  显示 {found.Length} 部";
        list.ItemsSource=found;
        list.SelectedItem=found.FirstOrDefault(r=>r.Show==selected&&(selectedCollection!=null?r.Collection==selectedCollection:r.Bound));
        if(list.SelectedItem!=null)list.ScrollIntoView(list.SelectedItem);
        Select();
    }
    void Select(){
        loading=true;
        try{
            result.Text="";
            var chosen=list.SelectedItem as SeriesSplitRow;
            if(chosen!=null)LoadEpisodes(chosen);
            if(singleScope.IsChecked==true)LoadSingle(chosen);
            else if(list.SelectedItem is SeriesSplitRow {Bound:true} row){
                using var db=new Store(RuntimePaths.Database);
                editor.LoadRecipe(row.Setting?.Recipe??db.LastSeriesSplit(context.Uid,row.Show,row.Subject,row.Collection)??EpisodeSplit.DefaultSeries);
            }else editor.LoadRecipe((list.SelectedItem as SeriesSplitRow)?.Setting?.Recipe??EpisodeSplit.DefaultSeries);
        }catch(Exception e)when(e is not OutOfMemoryException){
            list.SelectedItem=null;result.Text=e.Message;
        }finally{loading=false;}
        Preview();
    }
    void Preview(){
        var row=list.SelectedItem as SeriesSplitRow;
        list.IsEnabled=search.IsEnabled=only.IsEnabled=!busy;
        seriesScope.IsEnabled=singleScope.IsEnabled=!busy;
        singleInputs.Visibility=singleScope.IsChecked==true?Visibility.Visible:Visibility.Collapsed;
        if(row?.FinalStop==true){
            save.IsEnabled=remove.IsEnabled=editor.IsEnabled=false;
            save.Content="最终停投";
            remove.Content="移出分 P 名单";
            rules.Text="最终停投关闭追踪、下载和投稿。解除后仍需单独开启。";
            detail.Text=$"《{row.Name}》 · 请在“审核与修订 → 停投与恢复 → 最终停投”核对原因和解除。";
            return;
        }
        if(singleScope.IsChecked==true){PreviewSingle(row);return;}
        rules.Text="每集单独成稿，单集指定优先。"+EpisodeSplitEditor.SeriesRule+
            "移出整部名单不会撤销单集指定、停投或已提交的稿件。";
        remove.Content="移出分 P 名单";
        editor.IsEnabled=!busy&&row is {Bound:true}&&(row.Upload||row.Enable!=null);
        save.Content=row?.Enable!=null?row.Held?"恢复整部分 P":"开启分 P 投稿":
            row?.Setting==null?"加入分 P 名单":"保存分 P 设置";
        remove.IsEnabled=!busy&&row?.Setting!=null;
        bool valid=editor.TryRead(out var recipe,out var error);
        save.IsEnabled=editor.IsEnabled&&valid&&(row?.Enable!=null||recipe!=row?.Setting?.Recipe);
        detail.Text=row==null?"选择节目后可加入名单或修改设置。":
            $"《{row.Name}》  ·  Bangumi {row.Subject}  ·  "+(row.Collection==0?"待首次绑定合集":$"合集 {row.Collection}")+"\n"+
            (!row.Bound?row.Setting==null?"当前账号的目录与作品绑定未核实，请先同步。":"绑定已变化，仅可移出这条历史设置，不会更改当前作品。":
             !row.Upload&&row.Enable==null?"投稿已关闭，请先在追番页核对投稿权限。":
             !valid?error:(row.Enable==null?"":row.Held?"确认后将恢复整部上传。":"确认后将开启投稿。")+EpisodeSplitEditor.Describe(recipe!,true));
    }
    async Task Change(bool removing){
        if(busy||list.SelectedItem is not SeriesSplitRow row||!(removing?remove:save).IsEnabled)return;
        EpisodeSplit? recipe=null;
        if(!removing&&!editor.TryRead(out recipe,out _))return;
        busy=true;Preview();result.Text="正在核对账号、名单和投稿状态…";
        try{
            bool Confirm(string prompt)=>CreatorWorkspace.ConfirmSeriesChange(this,prompt);
            string? message;
            if(singleScope.IsChecked==true){
                if(!ReadSingle(row,out var episode,out var choice))return;
                message=await workspace.ChangeSingleRecipe(context,row,singleSeason,episode,choice,recipe,prompt=>
                    MessageBox.Show(this,prompt,"确认调整单集投稿",MessageBoxButton.OKCancel,MessageBoxImage.Question,
                        MessageBoxResult.Cancel)==MessageBoxResult.OK);
                if(message!=null)pendingSelection=(row.Show,row.Collection,episode);
            }else if(!removing&&row.Enable is {} watch){
                var now=workspace.SeriesContext();
                if(!ReferenceEquals(now.Owner,context.Owner)||!ReferenceEquals(now.Directory,context.Directory))
                    throw new InvalidOperationException("投稿账号或目录已变化，请重新打开名单。");
                message=await workspace.ChangeWatchPosting(watch,true,Confirm,row.Held,recipe,row.Collection,row.Setting);
            }else message=await workspace.ChangeSeriesRecipe(context,row,recipe,Confirm);
            if(message!=null)Reload(row.Show,row.Collection);
            result.Text=message??"已取消，设置未变。";
        }catch(Exception ex)when(ex is not OutOfMemoryException){result.Text=ex.Message;}
        finally{pendingSelection=null;busy=false;Preview();}
    }
}
