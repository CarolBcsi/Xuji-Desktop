using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Microsoft.Win32;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed class ShelfScheduleWindow : Window {
    sealed record Preview(string File,string Line,int Offset,int Day,int Hour,int Minute,
        (string Intent,long Generation) Control,string Digest);
    sealed record ScheduleRow(ShelfSchedule Item,string Work){
        public string Show=>$"第 {Item.Hit.Season} 季 · {Work}";
        public string Frequency=>$"{Days[Item.Weekday]} {Item.Hour:00}:{Item.Minute:00}";
        public string Last=>Stamp(Item.Last);
        public string Next=>Stamp(Item.Next);
        static string Stamp(DateTimeOffset? value)=>value?.ToOffset(TimeSpan.FromHours(8)).ToString("MM-dd HH:mm")??"—";
    }
    static readonly string[] Days=["每日","周一","周二","周三","周四","周五","周六","周日"];
    readonly SourceCandidate? hit;
    readonly TextBlock identity=Label("");
    readonly TabControl tabs=new(){Name="ShelfTabs"};
    readonly TextBox file=new(){Name="ShelfFile",ToolTip="可粘贴本机 JSON 的完整路径，再点读取线路"};
    readonly ComboBox line=new(){Name="ShelfLine",Width=162};
    readonly TextBox offset=new(){Name="ShelfOffset",Width=65,MaxLength=6,Text="0"};
    readonly ComboBox frequency=new(){Name="ShelfFrequency",Width=155};
    readonly TextBox time=new(){Name="ShelfTime",Width=66,MaxLength=5,Text="18:00"};
    readonly CheckBox consent=new(){Name="ShelfConsent",IsEnabled=false,Content="授权本轮离线队列按所选时间读取此 JSON，停止后失效"};
    readonly TextBlock status=new(){Name="ShelfStatus",Margin=new Thickness(6,8,6,0),TextWrapping=TextWrapping.Wrap};
    readonly TextBlock detail=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(5,7,5,0)};
    readonly Button choose=ButtonFor("ShelfChoose","选择 JSON");
    readonly Button read=ButtonFor("ShelfRead","读取线路");
    readonly Button preview=ButtonFor("ShelfPreview","预览映射");
    readonly Button apply=ButtonFor("ShelfApply","确认导入分集");
    readonly Button arm=ButtonFor("ShelfArm","启用本机计划");
    readonly Button health=ButtonFor("ShelfHealth","观察日报…");
    readonly Button refresh=ButtonFor("ShelfRefresh","刷新计划");
    readonly Button revoke=ButtonFor("ShelfCancel","撤销所选计划");
    readonly DataGrid mapping=Table("ShelfMap",("上游集号","Original",110),("本地集号","Episode",110),("线路","Line",160),("作品","Title",300));
    readonly DataGrid schedules=Table("ShelfSchedules",("状态","Item.State",78),("作品","Show",165),("来源","Item.Hit.Provider",108),
        ("线路","Item.Line",98),("偏移","Item.Offset",55),("上海时间","Frequency",110),("上次","Last",105),("下次","Next",105),("说明","Item.Note",230));
    Preview? verified;
    int weekday;
    bool busy;

    static Button ButtonFor(string name,string label)=>new(){Name=name,Content=label,Padding=new Thickness(10,5,10,5)};
    static TextBlock Label(string text)=>new(){Text=text,Margin=new Thickness(5),TextWrapping=TextWrapping.Wrap};
    static DataGrid Table(string name,params (string Caption,string Key,int Width)[] fields){
        var grid=new DataGrid{Name=name,IsReadOnly=true,CanUserAddRows=false,AutoGenerateColumns=false,
            HeadersVisibility=DataGridHeadersVisibility.Column,SelectionMode=DataGridSelectionMode.Single};
        foreach(var f in fields)grid.Columns.Add(new DataGridTextColumn{Header=f.Caption,Binding=new Binding(f.Key),Width=f.Width,
            ElementStyle=SourceUi.ReadableCell()});
        return grid;
    }
    static WrapPanel Row(params FrameworkElement[] elements){
        var row=new WrapPanel();
        foreach(var el in elements){
            el.Margin=new Thickness(5,4,5,4);el.VerticalAlignment=VerticalAlignment.Center;
            row.Children.Add(el);
        }
        return row;
    }
    static void DockAt(DockPanel root,UIElement item,Dock edge){
        DockPanel.SetDock(item,edge);root.Children.Add(item);
    }
    public ShelfScheduleWindow(SourceCandidate? hit){
        this.hit=hit;
        Title="分集映射与追踪计划 · 仅本机";WindowStartupLocation=WindowStartupLocation.CenterOwner;
        Width=900;Height=610;MinWidth=710;MinHeight=505;
        NameScope.SetNameScope(this,new NameScope());
        foreach(var e in new FrameworkElement[]{tabs,file,line,offset,frequency,time,consent,status,choose,read,preview,apply,arm,health,refresh,revoke,mapping,schedules})
            RegisterName(e.Name,e);
        var root=new DockPanel{Margin=new Thickness(14)};
        DockAt(root,status,Dock.Bottom);
        root.Children.Add(tabs);Content=root;
        if(hit!=null){
            var editor=new DockPanel{Margin=new Thickness(10)};
            identity.Text=$"{SourceWorkspace.Friendly(hit.Provider)} · 第 {hit.Season} 季 · {hit.Title}";
            identity.TextWrapping=TextWrapping.NoWrap;identity.TextTrimming=TextTrimming.CharacterEllipsis;
            identity.ToolTip=$"{hit.Title}\n番库 ID {hit.Show} · 来源 {hit.Source}\n{hit.Link}";
            var path=new DockPanel{LastChildFill=true};
            DockAt(path,Row(choose,read),Dock.Right);
            file.Margin=new Thickness(5);file.VerticalContentAlignment=VerticalAlignment.Center;path.Children.Add(file);
            DockAt(editor,identity,Dock.Top);
            DockAt(editor,path,Dock.Top);
            DockAt(editor,Row(Label("线路"),line,Label("本地集号 = 上游集号 +"),offset,preview),Dock.Top);
            DockAt(editor,Row(consent,arm),Dock.Bottom);
            DockAt(editor,Row(Label("上海时间"),frequency,time,Label("HH:mm"),apply),Dock.Bottom);
            editor.Children.Add(mapping);
            tabs.Items.Add(new TabItem{Header="核对分集",Content=editor});
        }
        var records=new DockPanel{Margin=new Thickness(10)};
        DockAt(records,Row(refresh,revoke,health,Label("上海时间 · 只读本地分集")),Dock.Top);
        DockAt(records,detail,Dock.Bottom);records.Children.Add(schedules);
        tabs.Items.Add(new TabItem{Header="计划记录",Content=records});
        schedules.SelectionChanged+=(_,_)=>{
            var row=schedules.SelectedItem as ScheduleRow;
            var selected=row?.Item;
            revoke.IsEnabled=selected?.State=="等待";
            detail.Text=selected==null?"选择记录查看本机路径与复核说明。":$"{row!.Show} · 计划 #{selected.Id} · {selected.File}\n{selected.Note}";
        };
        file.TextChanged+=(_,_)=>{line.ItemsSource=null;InvalidatePreview();};
        line.SelectionChanged+=(_,_)=>InvalidatePreview();
        offset.TextChanged+=(_,_)=>InvalidatePreview();
        time.TextChanged+=(_,_)=>InvalidatePreview();
        frequency.SelectionChanged+=(_,_)=>InvalidatePreview();
        consent.Checked+=(_,_)=>arm.IsEnabled=verified?.Control.Intent=="simulation";
        consent.Unchecked+=(_,_)=>arm.IsEnabled=false;
        choose.Click+=(_,_)=>Run(async ()=>{
            var picker=new OpenFileDialog{Title="选择已获准使用的本机分集文件",Filter="分集快照|*.json",
                AddToRecent=false,CheckFileExists=false,CheckPathExists=false,DereferenceLinks=false};
            if(picker.ShowDialog(this)!=true)return;
            file.Text=picker.FileName;
            await ReadLines();
        });
        read.Click+=(_,_)=>Run(ReadLines);
        preview.Click+=(_,_)=>Run(PreviewSelection);
        apply.Click+=(_,_)=>Run(()=>Save(false));
        arm.Click+=(_,_)=>Run(()=>Save(true));
        health.Click+=(_,_)=>Run(async ()=>{
            InvalidatePreview();
            new HealthWindow{Owner=this}.ShowDialog();
            await Reload("日报已关闭，请重新预览。");
        });
        refresh.Click+=(_,_)=>Run(()=>Reload("计划列表已刷新。"));
        revoke.Click+=(_,_)=>Run(async ()=>{
            if(schedules.SelectedItem is not ScheduleRow row)return;
            var ok=await InStore(db=>db.CancelShelf(row.Item.Id));
            await Reload(ok?"已撤销，未改动快照或历史记录。":"状态已变化，请核对。");
        });
        Closing+=(_,e)=>{if(busy)e.Cancel=true;};
        revoke.IsEnabled=false;InvalidatePreview();
        Loaded+=(_,_)=>Run(()=>Reload(hit==null?"可查看和撤销本地计划。":"选择同一作品的标准分集、AnimeFlow 详情封装或 AniCh 当前集 JSON。"));
    }
    static Task<T> InStore<T>(Func<Store,T> perform)=>Task.Run(()=>{
        using var db=new Store(RuntimePaths.Database);
        return perform(db);
    });
    void InvalidatePreview(){
        if(verified!=null)status.Text="配置已改变，请重新预览。";
        verified=null;mapping.ItemsSource=null;
        consent.IsChecked=false;consent.IsEnabled=apply.IsEnabled=arm.IsEnabled=false;
        preview.IsEnabled=hit is {Bound:true}&&line.SelectedItem!=null;
    }
    async void Run(Func<Task> action){
        if(busy)return;
        busy=true;tabs.IsEnabled=false;
        try{await action();}
        catch(Exception ex){InvalidatePreview();status.Text="操作未完成："+ex.Message;}
        finally{busy=false;tabs.IsEnabled=true;}
    }
    async Task Reload(string message){
        InvalidatePreview();
        var result=await InStore(db=>{
            var subject=hit==null?null:db.BangumiFor(hit.Show);
            int day=subject==null?0:db.BangumiEntries().SingleOrDefault(x=>x.Id==subject)?.Weekday??0;
            var names=WorkNames.Read(db);
            return (Day:day,Title:hit==null?"":names.ForShow(hit.Show,hit.Title),
                List:db.ShelfSchedules().Select(x=>new ScheduleRow(x,names.ForShow(x.Hit.Show,x.Hit.Title))).ToArray());
        });
        if(hit!=null)identity.Text=$"{SourceWorkspace.Friendly(hit.Provider)} · 第 {hit.Season} 季 · {result.Title}";
        weekday=result.Day;
        frequency.ItemsSource=weekday is >=1 and <=7?new[]{"每日","Bangumi · "+Days[weekday]}:new[]{"每日"};
        frequency.SelectedIndex=0;
        schedules.ItemsSource=result.List;
        revoke.IsEnabled=false;
        detail.Text="选择记录查看本机路径与复核说明。";
        status.Text=message;
    }
    async Task ReadLines(){
        InvalidatePreview();
        var path=file.Text;
        line.ItemsSource=null;
        if(hit is not {Bound:true})throw new InvalidOperationException("请先选定并核准作品。");
        if(!Path.IsPathFullyQualified(path))throw new InvalidDataException("请填写本机 JSON 文件的完整路径。");
        status.Text="正在核对作品标识…";
        var pack=await Task.Run(()=>{
            var result=Store.DecodeEpisodeSnapshot(hit,ShelfFiles.ReadSnapshot(Path.GetDirectoryName(path)!,Path.GetFileName(path)));
            result.Select(hit,result.Lines[0].Name,0);
            return result;
        });
        line.ItemsSource=pack.Lines.Select(x=>x.Name).ToArray();
        line.SelectedIndex=0;
        status.Text=$"已核对作品、来源与季号。共 {pack.Lines.Length} 条线路，请选择后预览。";
    }
    async Task PreviewSelection(){
        InvalidatePreview();
        if(hit==null||line.SelectedItem is not string route)throw new InvalidOperationException("请先读取并选择线路。");
        if(!int.TryParse(offset.Text,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out var delta)||delta is <-10000 or >10000)
            throw new InvalidDataException("请输入 -10000 至 10000 的整数偏移量。");
        if(!TimeOnly.TryParseExact(time.Text,"HH:mm",CultureInfo.InvariantCulture,DateTimeStyles.None,out var at))
            throw new InvalidDataException("请输入上海时间，例如 18:30。");
        int day=frequency.SelectedIndex==1?weekday:0;
        string path=file.Text;
        status.Text="正在核对集号映射…";
        var view=await InStore(db=>{
            var before=db.Control();
            var report=db.PreviewPack(hit,path,route,delta);
            if(before!=db.Control())throw new InvalidOperationException("队列代次已变化，请重新预览。");
            var stamp=new Preview(path,route,delta,day,at.Hour,at.Minute,before,Store.PackDigest(report));
            var rows=report.Entries.Select(x=>new{Original=x.Episode-delta,x.Episode,Line=route,x.Title}).ToArray();
            return (Stamp:stamp,Rows:rows);
        });
        verified=view.Stamp;
        mapping.ItemsSource=view.Rows;
        apply.IsEnabled=verified.Control.Intent=="stopped";
        consent.IsEnabled=verified.Control.Intent=="simulation";
        status.Text=$"共 {view.Rows.Length} 集 · "+(apply.IsEnabled
            ?"当前已停止，可立即导入。按时追踪需先在主窗口开启离线队列。"
            :"可授权按时追踪，仅登记本机观察计划；立即导入需先全部停止。");
    }
    async Task Save(bool schedule){
        if(hit==null||verified is not {} p)throw new InvalidOperationException("请重新预览。");
        if(schedule){
            if(consent.IsChecked!=true||p.Control.Intent!="simulation")throw new InvalidOperationException("请在离线运行时重新预览并授权。");
        }else{
            if(p.Control.Intent!="stopped")throw new InvalidOperationException("请先全部停止。");
            if(MessageBox.Show(this,$"{hit.Provider} · {hit.Title} 第 {hit.Season} 季\n线路：{p.Line}，偏移：{p.Offset}，共 {mapping.Items.Count} 集。\n确认用预览结果更新分集记录？不会下载或投稿。",
                "确认分集",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        }
        InvalidatePreview();
        status.Text="正在重新核对文件与运行代次…";
        var message=await InStore(db=>{
            if(db.Control()!=p.Control)throw new InvalidOperationException("队列状态已变化，请重新预览。");
            if(schedule){
                var id=db.ArmShelf(hit,p.File,p.Line,p.Offset,p.Day,p.Hour,p.Minute,p.Control.Generation,p.Digest);
                return $"已启用本机计划 #{id} · {Days[p.Day]} {p.Hour:00}:{p.Minute:00}，停止后失效。";
            }
            var result=db.ApplyPack(hit,p.File,p.Line,p.Offset,p.Digest,p.Control.Generation);
            return $"已导入 {result.Entries.Length} 集。请回到“按集追踪”核对。";
        });
        status.Text=message;
        if(schedule){tabs.SelectedIndex=1;await Reload(message);}
    }
}
