using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Xuji.Core;

namespace Xuji.Desktop;
public sealed class EpisodePanel:UserControl {
    sealed record Choice(DiscoveryRow Row,string Name){
        public override string ToString()=>$"{Name} · 第 {Row.Season} 季 · {SourceWorkspace.Friendly(Row.Site)} · 编号 {Row.Id}";
    }
    public sealed record Line(EpisodeCell Cell,bool Ready,string Intake,string Plan);
    readonly ComboBox shows=new(){Name="EpisodeShows",Width=292};
    readonly TextBox uid=new(){Name="EpisodeAccount",MaxLength=16,Width=144};
    readonly ComboBox filter=new(){Name="EpisodeFilter",Width=124,ItemsSource=new[]{"全部","可收件","缺口","新增","无源","未入集或错序","处理中","证据冲突","待核对"},SelectedIndex=0};
    readonly TextBox number=new(){Name="EpisodeNumber",Width=63,MaxLength=5};
    readonly Button reload=new(){Content="刷新逐集表"},send=new(){Content="去收件（仅准备）"},export=new(){Content="导出所示集"};
    readonly Button fullPick=new(){Name="EpisodeFullPick",Content="整部缺集去收件",ToolTip="按整部计划预选前 200 个可收件集，不限当前筛选；仍需手动确认目录与尾段。"};
    readonly TextBlock evidence=new(){Name="EpisodeEvidence",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,6)};
    readonly TextBlock summary=new(){TextWrapping=TextWrapping.Wrap,FontWeight=FontWeights.SemiBold,Foreground=new SolidColorBrush(Color.FromRgb(6,108,96))};
    readonly TextBlock result=new(){Name="EpisodeResult",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,5,0,5)};
    readonly DataGrid table=new(){Name="EpisodeRows",IsReadOnly=true,CanUserAddRows=false,AutoGenerateColumns=false,
        HeadersVisibility=DataGridHeadersVisibility.Column,SelectionMode=DataGridSelectionMode.Extended,MinHeight=85};
    readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromSeconds(6)};
    public event Action<EpisodePick>? Handoff;
    EpisodeWork? data;
    DiscoveryRow? requested;
    Line[] rows=[],shown=[];
    int version;
    bool busy,loading;
    public EpisodePanel(){
        NameScope.SetNameScope(this,new NameScope());
        foreach(var item in new FrameworkElement[]{shows,uid,filter,number,evidence,result,table,fullPick})RegisterName(item.Name,item);
        var dock=new DockPanel{Margin=new Thickness(14)};
        var top=new StackPanel();
        top.Children.Add(new TextBlock{Text="手动收件与分集核对",FontSize=18,FontWeight=FontWeights.SemiBold});
        top.Children.Add(new TextBlock{Text="每 6 秒刷新本机快照。可填写公开 UID 对照已导入档案。整部补全请在「名称与合集绑定」中选择。当前账号的分集请看「逐集进度」。",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,9)});
        void Bar(params object[] controls){
            var panel=new WrapPanel();
            foreach(var obj in controls){
                var e=obj is string s?new TextBlock{Text=s,VerticalAlignment=VerticalAlignment.Center}:(FrameworkElement)obj;
                e.Margin=new Thickness(0,0,8,5);panel.Children.Add(e);
            }
            top.Children.Add(panel);
        }
        var desk=new Button{Name="EpisodeDesk",Content="按季工作台…",ToolTip="按已核准的番季查看多源与处理进度。自动核对本地档案归属，不沿用临时 UID。"};
        desk.Click+=async (_,_)=>{
            if(busy||shows.SelectedItem is not Choice choice||!choice.Row.Bound){
                result.Text="请先选中已核准的番季。";return;
            }
            new SeasonDeskWindow(choice.Row.Id,choice.Row.Season){Owner=Window.GetWindow(this)}.ShowDialog();
            await LoadData(true);
        };
        Bar("番季",shows,"公开 UID",uid,reload,desk);
        top.Children.Add(summary);top.Children.Add(evidence);
        Bar("筛选",filter,"集号",number,export,send,fullPick);
        top.Children.Add(result);
        DockPanel.SetDock(top,Dock.Top);dock.Children.Add(top);
        foreach(var (label,key,width) in new[]{("集","Cell.Episode",50),("类型","Cell.Kind",60),("站点","Cell.SourceText",54),
            ("本地","Cell.LocalText",54),("成片","Cell.RenderedText",54),("稿件","Cell.State",121),
            ("合集","Cell.Membership",100),("收件","Intake",86),("整部补全","Plan",112),("下一步","Cell.Action",235),
            ("合集 ID","Cell.Collection",110),("AID","Cell.Aid",122),("BVID","Cell.Bvid",140)})
            table.Columns.Add(new DataGridTextColumn{Header=label,Binding=new Binding(key),Width=width,
                ElementStyle=new Style(typeof(TextBlock)){Setters={new Setter(ToolTipProperty,new Binding(key))}}});
        table.FrozenColumnCount=2;
        dock.Children.Add(table);Content=dock;
        IsVisibleChanged+=async (_,_)=>{
            if(!IsVisible){timer.Stop();return;}
            timer.Start();await LoadData(true);
        };
        Unloaded+=(_,_)=>{timer.Stop();Clear("");uid.Text="";};
        timer.Tick+=async (_,_)=>{
            if(data==null||busy)return;
            var now=DateTimeOffset.UtcNow;
            if(data.OldestArchive is {} first&&(first>now||now-first>TimeSpan.FromMinutes(40))||
                data.Status=="可信"&&(now<data.Stamp.LastGood||now-data.Stamp.LastGood>TimeSpan.FromMinutes(45)))
                Clear("证据时间已变化，请重新核对。");
            else await UpdateVisible();
        };
        shows.SelectionChanged+=async (_,_)=>{if(!loading){uid.Text="";await LoadData(false);}};
        uid.TextChanged+=(_,_)=>Clear("账号条件已变更，请刷新逐集表。");
        reload.Click+=async (_,_)=>await LoadData(true);
        filter.SelectionChanged+=(_,_)=>Apply();
        number.TextChanged+=(_,_)=>Apply();
        table.SelectionChanged+=(_,_)=>Buttons();
        send.Click+=async (_,_)=>await Forward();
        fullPick.Click+=async (_,_)=>await Forward(true);
        export.Click+=async (_,_)=>await Export();
        Buttons();
    }
    public void SelectDiscovery(DiscoveryRow row){
        requested=row;
        uid.Text="";filter.SelectedIndex=0;number.Text="";
    }
    void Clear(string text){
        version++;data=null;rows=shown=[];table.ItemsSource=null;
        summary.Text=evidence.Text="";result.Text=text;Buttons();
    }
    void Buttons(){
        shows.IsEnabled=uid.IsEnabled=reload.IsEnabled=!busy;
        filter.IsEnabled=number.IsEnabled=!busy&&data!=null;
        export.IsEnabled=!busy&&shown.Length>0;
        fullPick.IsEnabled=!busy&&data is {Full:true,Status:"可信",Stamp.FullRevision:not null}&&data.FullPlan.Values.Contains("可选收件");
        send.IsEnabled=!busy&&data!=null&&table.SelectedItems.Count is >0 and <=200&&table.SelectedItems.OfType<Line>().All(r=>r.Ready);
        send.ToolTip=send.IsEnabled?"再次核实，转到批量收件，不自动排队。":"请仅选择 1 至 200 个可收件集。";
    }
    void Apply(){
        if(data==null)return;
        var group=filter.SelectedItem as string;
        int.TryParse(number.Text,out var ep);
        shown=rows.Where(r=>(number.Text.Length==0||ep==r.Cell.Episode)&&(group switch{
            "可收件"=>r.Ready,"缺口" or "新增" or "无源"=>r.Cell.Kind==group,
            "未入集或错序"=>r.Cell.Membership is "公开未入集" or "位置不符",
            "处理中"=>r.Cell.State is "在审" or "处理中" or "转码中",
            "证据冲突"=>r.Cell.State.Contains("冲突"),"待核对"=>r.Cell.NeedsAttention,_=>true})).ToArray();
        table.ItemsSource=shown;
        result.Text=$"显示 {shown.Length} / {rows.Length} 集   ·   可收件 {shown.Count(r=>r.Ready)} 集   ·   按 Ctrl 或 Shift 多选；仅预选，不会自动投稿。";
        Buttons();
    }
    async Task LoadData(bool refresh){
        var preferred=requested??(shows.SelectedItem as Choice)?.Row;
        requested=null;
        Clear("正在核对本机证据…");int read=version;
        busy=true;Buttons();
        try{
            if(refresh){
                var list=await Task.Run(()=>{using var db=new Store(RuntimePaths.Database);
                    var records=db.Discoveries(DateTimeOffset.UtcNow);
                    var names=records.Any(r=>r.Bound&&!WorkNames.IsName(r.Title,r.Id))?WorkNames.Read(db):WorkNames.Empty;
                    return records.Select(r=>new Choice(r,WorkNames.IsName(r.Title,r.Id)?r.Title:
                        r.Bound?names.ForShow(r.Id):"番名待核")).ToArray();});
                if(read!=version)return;
                loading=true;
                try{
                    shows.ItemsSource=list;
                    shows.SelectedItem=preferred==null?list.FirstOrDefault(x=>x.Row.Bound)??list.FirstOrDefault():
                        list.SingleOrDefault(x=>(x.Row.Site,x.Row.Id,x.Row.Season)==(preferred.Site,preferred.Id,preferred.Season));
                }finally{loading=false;}
            }
            if(shows.SelectedItem is not Choice selected){result.Text="还没有番季快照。请先在「快照缺集对照」读取本地目录。";return;}
            var owner=selected.Row;
            var target=new EpisodeTarget(owner.Site,owner.Id,owner.Season,uid.Text);
            var latest=await Task.Run(()=>{using var db=new Store(RuntimePaths.Database);return db.ReadEpisodeWork(target);});
            if(read!=version)return;
            Display(latest);
        }catch(Exception e){if(version==read)Clear(Error(e));}
        finally{if(read==version||data==null){busy=false;Buttons();}}
    }
    void Display(EpisodeWork latest){
        data=latest;
        var ready=latest.Candidates.ToHashSet();var taken=latest.Occupied.ToHashSet();
        rows=latest.Sheet.Rows.Select(c=>new Line(c,ready.Contains(c.Episode),
            ready.Contains(c.Episode)?"可收件":taken.Contains(c.Episode)?"已有任务":"—",
            latest.Full?latest.FullPlan.GetValueOrDefault(c.Episode,latest.FullPlan.Count==0?"待更新":"范围外"):"未加入")).ToArray();
        summary.Text=latest.Sheet.Summary;
        var stamp=latest.Stamp.LastGood.ToLocalTime().ToString("MM-dd HH:mm:ss");
        evidence.Text=$"目录：{latest.Status}（可信记录 {stamp}）   ·   "+(latest.OldestArchive is {} a?$"离线档案最早 {a.ToLocalTime():MM-dd HH:mm:ss}":"未关联账号档案")+
            "   ·   本地和成片按记录列示，不代表文件已复验。";
        if(latest.Full)evidence.Text+=latest.Stamp.FullRevision==null?" 整部计划仅供查看，请在「名称与合集绑定」移出后手动加入。":
            $" 整部可收件 {latest.FullPlan.Values.Count(v=>v=="可选收件")} 集（不限筛选，每批最多 200 集）。";
        Apply();
    }
    bool polling;
    async Task UpdateVisible(){
        if(polling||busy||data==null||!IsVisible)return;
        var prior=data;int read=version;polling=true;
        try{
            var next=await Task.Run(()=>{using var db=new Store(RuntimePaths.Database);return db.ReadEpisodeWork(prior.Stamp.Target);});
            if(busy||read!=version||data!=prior)return;
            if(next.Stamp.Batch!=prior.Stamp.Batch||next.Stamp.Revision!=prior.Stamp.Revision){
                Clear("档案轮次或内容已变，请重新确认账号并刷新。");return;
            }
            if(next.Stamp==prior.Stamp&&next.Full==prior.Full&&next.Status==prior.Status&&next.Title==prior.Title&&
               next.Candidates.SequenceEqual(prior.Candidates)&&next.Occupied.SequenceEqual(prior.Occupied)&&
               next.FullPlan.SequenceEqual(prior.FullPlan)&&next.Sheet.Rows.SequenceEqual(prior.Sheet.Rows))return;
            version++;Display(next);
            result.Text="记录已更新，请重新选择。   "+result.Text;
        }catch(Exception e){if(!busy&&version==read)Clear(Error(e));}
        finally{polling=false;}
    }
    static string Error(Exception e)=>e is InvalidOperationException or InvalidDataException?e.Message:"读取或写入失败，请核实本机记录、目录与权限。";
    async Task Forward(bool full=false){
        if(data==null||busy)return;
        var stamp=data.Stamp;var read=version;
        var selected=table.SelectedItems.OfType<Line>().Select(r=>r.Cell.Episode).ToArray();
        busy=true;Buttons();
        try{
            var pick=await Task.Run(()=>{using var db=new Store(RuntimePaths.Database);return full?db.PrepareFullIntake(stamp):db.PrepareEpisodePick(stamp,selected);});
            if(read==version)Handoff?.Invoke(pick);
        }catch(Exception e){if(read==version)Clear(Error(e));}
        finally{busy=false;Buttons();}
    }
    async Task Export(){
        if(data==null||busy||shown.Length==0)return;
        var current=data;var stamp=current.Stamp;var target=stamp.Target;
        var read=version;var list=shown.Select(x=>x.Cell).ToArray();
        var dialog=new SaveFileDialog{Title="导出当前筛选的离线记录，含公开 ID，请妥善保管",Filter="CSV|*.csv",
            FileName="逐集核对-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+".csv",AddToRecent=false,OverwritePrompt=false};
        if(dialog.ShowDialog(Window.GetWindow(this))!=true||read!=version)return;
        var file=dialog.FileName;
        busy=true;Buttons();
        try{
            await Task.Run(()=>{
                using var db=new Store(RuntimePaths.Database);
                var check=db.ReadEpisodeWork(target);
                if(check.Stamp!=stamp||check.Status!=current.Status||!check.Sheet.Rows.SequenceEqual(current.Sheet.Rows))
                    throw new InvalidOperationException("核对依据已变化，请刷新。");
                EpisodeExport.Write(file,target.Site,target.Id,target.Season,current.Status,stamp.LastGood,list);
            });
            if(read==version)result.Text=$"已导出 {list.Length} 集的离线核对结果。未更改任何任务。";
        }catch(Exception e){if(read==version)result.Text=Error(e);}
        finally{busy=false;Buttons();}
    }
}
