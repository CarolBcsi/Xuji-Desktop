using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed class CreatorReasonsWindow : Window {
    sealed record DraftRow(int Page, DateTimeOffset Captured, CaptureVideo Video, string State) {
        public string Time=>Captured.LocalDateTime.ToString("MM-dd HH:mm");
    }

    readonly CaptureSession session;
    WorkNames names=WorkNames.Empty;
    readonly Dictionary<(long,string,string,int,int),string> capturedCollections=new();
    string Work(CaptureVideo v)=>CreatorLabels.Work(names,v.Collection,v.SiteId);
    string PriorWork(CreatorReason r)=>CreatorLabels.Work(names,
        capturedCollections.GetValueOrDefault((r.Aid,r.Bvid,r.SiteId,r.Season,r.Episode),""),r.SiteId);
    readonly TextBox id=Box("Id",156), page=Box("Page",55), season=Box("Season",48), episode=Box("Episode",60);
    readonly ComboBox state=new(){Name="CreatorReasonsState",ItemsSource=new[]{"全部","退回","仅自见","锁定"},SelectedIndex=0,Width=95};
    readonly TextBox reason=new(){Name="CreatorReasonsReason",Height=55,Padding=new Thickness(5),
        TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,IsUndoEnabled=false,AllowDrop=false};
    readonly CheckBox absent=new(){Name="CreatorReasonsAbsent",Content="平台未提供理由"};
    readonly CheckBox selectedOnly=new(){Name="CreatorReasonsSelectedOnly",Content="只看所选稿件的历次记录",IsChecked=true};
    readonly TextBlock count=new(),target=new(){FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap},
        status=new(){TextWrapping=TextWrapping.Wrap,Name="CreatorReasonsStatus"};
    readonly TextBox detail=new(){IsReadOnly=true,IsUndoEnabled=false,TextWrapping=TextWrapping.Wrap,Height=62,
        VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Padding=new Thickness(5)};
    readonly Button save=Btn("Save","保存本机理由"),refresh=Btn("Refresh","刷新历史");
    readonly DataGrid current=Table("Rows",("季","Video.Season",50),("集","Video.Episode",55),
        ("状态","State",78),("采集时间","Time",118),("页","Page",50),("AID","Video.Aid",142),
        ("BVID","Video.Bvid",145),("旧档案编号","Video.SiteId",160));
    readonly DataGrid history=Table("History",("季","Season",45),("集","Episode",55),("状态","StateLabel",75),
        ("理由","Reason",220),("下一步","Advice",255),("记录时间","Recorded.LocalDateTime",155),
        ("AID","Aid",142),("BVID","Bvid",145),("页","Page",45));
    readonly StackPanel content=new();
    DraftRow[] rows=[];
    CreatorReason[] log=[];
    bool busy;

    static TextBox Box(string name,double width)=>new(){Name="CreatorReasons"+name,Width=width,IsUndoEnabled=false,Padding=new Thickness(4)};
    static Button Btn(string name,string text)=>new(){Name="CreatorReasons"+name,Content=text,Padding=new Thickness(12,4,12,4)};
    static DataGrid Table(string name,params (string title,string path,int width)[] columns){
        var grid=new DataGrid{Name="CreatorReasons"+name,IsReadOnly=true,AutoGenerateColumns=false,
            CanUserAddRows=false,SelectionMode=DataGridSelectionMode.Single,HeadersVisibility=DataGridHeadersVisibility.Column,
            EnableRowVirtualization=true,MinHeight=95,Height=164};
        foreach(var (title,path,width) in columns)
            grid.Columns.Add(new DataGridTextColumn{Header=title,Binding=new Binding(path),ElementStyle=MediaSurface.Cell(path),Width=width});
        return grid;
    }
    static WrapPanel Line(params object[] parts)=>CreatorVisual.FieldLine(new Thickness(0,0,9,4),parts);
    public CreatorReasonsWindow(CaptureSession session){
        CreatorVisual.WindowStyle(this);
        this.session=session;
        current.Columns.Insert(0,CreatorLabels.Column<DraftRow>("作品",182,r=>Work(r.Video)));
        history.Columns.Insert(0,CreatorLabels.Column<CreatorReason>("作品",182,PriorWork));
        Title="稿件理由 · 本机台账";Width=1040;Height=805;MinWidth=680;MinHeight=520;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        NameScope.SetNameScope(this,new NameScope());
        var clear=Btn("Clear","清空筛选");
        var close=Btn("Close","关闭");
        foreach(var e in new FrameworkElement[]{id,page,season,episode,state,current,reason,absent,save,selectedOnly,history,refresh,status,clear,close})
            RegisterName(e.Name,e);
        content.Margin=new Thickness(18,14,18,12);
        Content=new ScrollViewer{VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Content=content};
        void Add(FrameworkElement element){
            element.Margin=new Thickness(0,0,0,7);content.Children.Add(element);
        }
        Add(new TextBlock{Text=$"本轮异常稿件  ·  UID {session.Account}",FontSize=18,FontWeight=FontWeights.SemiBold});
        Add(Line("作品 / 编号",id,"页",page,"季",season,"集",episode,"状态",state,clear,count));
        id.ToolTip="按作品名、合集编号、旧档案编号、AID 或 BVID 筛选";
        Add(current);Add(target);
        Add(new TextBlock{Text="请粘贴已脱敏的单行理由（最多 500 字），不要填写账号资料、联系方式或链接。仅在本机留档，不会修订或重投。",
            TextWrapping=TextWrapping.Wrap});
        Add(reason);Add(Line(absent,save));Add(status);
        Add(Line("历史与建议",selectedOnly,refresh,close));Add(history);Add(detail);
        close.IsCancel=true;close.Click+=(_,_)=>Close();
        Closing+=(_,e)=>e.Cancel=busy;
        foreach(var filter in new[]{id,page,season,episode})filter.TextChanged+=(_,_)=>Filter();
        state.SelectionChanged+=(_,_)=>Filter();
        clear.Click+=(_,_)=>{id.Clear();page.Clear();season.Clear();episode.Clear();state.SelectedIndex=0;};
        current.SelectionChanged+=(_,_)=>SelectRow();
        reason.TextChanged+=(_,_)=>Buttons();
        absent.Checked+=(_,_)=>{reason.Clear();Buttons();};absent.Unchecked+=(_,_)=>Buttons();
        selectedOnly.Checked+=(_,_)=>DrawHistory();selectedOnly.Unchecked+=(_,_)=>DrawHistory();
        history.SelectionChanged+=(_,_)=>detail.Text=history.SelectedItem is CreatorReason r
            ?$"{PriorWork(r)} · 第 {r.Season} 季第 {r.Episode} 集 · {r.StateLabel} · {r.Captured.LocalDateTime:g} 采集\n"+
             $"{r.Reason}\n{r.Advice}\n旧档案编号 {r.SiteId} · AID {r.Aid} / {r.Bvid}":"";
        save.Click+=async (_,_)=>await ReadOrSave(true);
        refresh.Click+=async (_,_)=>await ReadOrSave(false);
        Loaded+=async (_,_)=>{
            names=await Task.Run(CreatorLabels.OfflineNames);
            rows=session.Pages.SelectMany(p=>p.Videos.Select(v=>new DraftRow(p.Page,p.Captured,v,v.State switch{
                "-2" or "退回" or "rejected"=>"退回","-50" or "仅自见"=>"仅自见","-4" or "锁定" or "locked"=>"锁定",_=>""
            }))).Where(r=>r.State!="").ToArray();
            capturedCollections.Clear();
            foreach(var r in rows){
                var v=r.Video;
                var key=(v.Aid,v.Bvid,v.SiteId,v.Season,v.Episode);
                if(!capturedCollections.TryAdd(key,v.Collection))capturedCollections[key]="";
            }
            if(rows.Length==0)selectedOnly.IsChecked=false;
            Filter();await ReadOrSave(false);
        };
    }
    static bool Number(TextBox field,int value)=>string.IsNullOrWhiteSpace(field.Text)||int.TryParse(field.Text,out var n)&&n==value;
    void Filter(){
        var key=id.Text.Trim();
        var matches=rows.Where(r=>(state.SelectedIndex==0||r.State==state.SelectedItem as string)&&Number(page,r.Page)
            &&Number(season,r.Video.Season)&&Number(episode,r.Video.Episode)
            &&(key==""||r.Video.Aid.ToString().Contains(key)||r.Video.Bvid.Contains(key,StringComparison.OrdinalIgnoreCase)||
                r.Video.SiteId.Contains(key,StringComparison.OrdinalIgnoreCase)||r.Video.Collection.Contains(key)||
                Work(r.Video).Contains(key,StringComparison.OrdinalIgnoreCase))).ToArray();
        count.Text=$"{matches.Length} / {rows.Length} 条";
        current.ItemsSource=matches;current.SelectedIndex=matches.Length==1?0:-1;SelectRow();
    }
    void SelectRow(){
        absent.IsChecked=false;reason.Clear();status.Text="";
        target.Text=current.SelectedItem is DraftRow row
            ?$"{Work(row.Video)} · 第 {row.Video.Season} 季第 {row.Video.Episode} 集 · {row.State} · AID {row.Video.Aid} / {row.Video.Bvid}"
            :rows.Length==0?"本轮尚未采集到退回、仅自见或锁定稿件。":"请先选中上方一条稿件。";
        DrawHistory();Buttons();
    }
    void DrawHistory(){
        history.ItemsSource=selectedOnly.IsChecked==true
            ?log.Where(r=>current.SelectedItem is DraftRow d&&r.Aid==d.Video.Aid&&r.Bvid==d.Video.Bvid).ToArray():log;
        history.SelectedIndex=history.Items.Count==0?-1:0;
        if(history.Items.Count==0)detail.Clear();
    }
    void Buttons(){
        absent.IsEnabled=!busy&&current.SelectedItem is DraftRow;
        reason.IsEnabled=absent.IsEnabled&&absent.IsChecked!=true;
        save.IsEnabled=absent.IsEnabled&&(absent.IsChecked==true||
            reason.Text.Length<=500&&reason.Text.Trim() is not ("" or "未提供"));
        if(reason.Text.Length>500)status.Text="理由超过 500 字，请缩短后再保存。";
        else if(reason.Text.Trim()=="未提供")status.Text="如无理由，请明确勾选「平台未提供理由」。";
        else if(reason.IsKeyboardFocusWithin)status.Text="";
    }
    async Task ReadOrSave(bool write){
        if(busy||write&&!save.IsEnabled)return;
        var row=current.SelectedItem as DraftRow;
        string value=absent.IsChecked==true?"":reason.Text;
        busy=true;content.IsEnabled=false;Buttons();
        bool saved=false;
        try{
            log=await Task.Run(()=>{
                using var db=new Store(RuntimePaths.Database);
                if(write&&row!=null){
                    db.RecordCreatorReason(session,row.Video.Aid,row.Video.Bvid,value);saved=true;
                }
                return db.CreatorReasons(session.Account);
            });
            if(saved){reason.Clear();absent.IsChecked=false;selectedOnly.IsChecked=true;}
            DrawHistory();
            status.Text=saved?"已保存到本机，未执行线上操作。":$"本机共 {log.Length} 条理由记录。";
        }catch(InvalidOperationException ex)when(!saved){status.Text=ex.Message;}
        catch(Exception){status.Text=saved?"已保存，读取历史失败，请刷新历史。":"本机记录不可用，请关闭窗口并重新载入轮次。";}
        finally{busy=false;content.IsEnabled=true;Buttons();}
    }
}
