using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class CreatorWorkspace {
    static string CleanupStatus(NativeCleanupItem item)=>item.Ready?"可清理":item.AwaitingReadback?"等平台回读":
        item.Refused?"平台拒绝":item.AlreadyAbsent?"原稿已不在目录":"保留原稿";
    static string CleanupReason(NativeCleanupItem item)=>item.Ready?"新稿已公开、入集并核序，删除前将再次核对原稿。":
        item.AwaitingReadback?"已发出删除请求，结果待核实，不重复删除。":
        item.Refused?"平台拒绝删除，请在稿件管理核对。程序不会重复请求。":
        item.AlreadyAbsent?"已找不到原稿，不再发起删除。":item.Blocked;
    NativeAutoSlot? CleanupSession=>!closed&&slot is {Continuous:true} run&&
        ReferenceEquals(run,cleanupGrant)&&run.ValidAt(DateTimeOffset.UtcNow)?run:null;
    bool ChangeCleanup(Store db,long uid,Guid expected,bool value){
        if(client?.Account?.Uid!=uid||CleanupSession is not {} grant||
           value&&(CreatorProfile.Paused||follow.IsChecked!=true||rights.SelectedIndex!=0||
            flowOwner?.PreparingFlow!=true||DirectoryState(client.Directory)!="current")||
           !grant.SetCleanup(db,uid,expected,value))return false;
        if(value&&running==null&&!controlling)ScheduleDirectoryRetry(DateTimeOffset.UtcNow.AddSeconds(1));
        return true;
    }
    CreatorReply HandleReplacementCleanup(CreatorControlRequest request){
        CreatorReply Reply(bool ok,string state,string note,object? value=null)=>new(ok,state,note,
            client?.Account!=null,slot!=null,running!=null||controlling,submit.IsEnabled,queue.Current?.Episode??0,
            receiptCount,value){Workflow=CaptureWorkflowRuntime()};
        try{
            if(closed||client?.Account is not {} account)return Reply(false,"loginRequired","请先登录当前投稿账号。");
            var args=request.Arguments;
            var run=CleanupSession;
            long uid=account.Uid;
            using var db=new Store(RuntimePaths.Database);
            if(request.Operation=="set_replacement_cleanup"){
                RequireArguments(args,"expected_revision","enabled","confirm");
                bool enabled=RequiredBoolean(args,"enabled");
                if(!RequiredBoolean(args,"confirm"))
                    return Reply(false,"confirmationRequired","仅在确认本轮旧稿清理设置后更改。");
                if(!Guid.TryParseExact(RequiredString(args,"expected_revision",32),"N",out var revision))
                    throw new ArgumentException("请先读取本次运行的旧稿清理状态。");
                if(run==null||!ChangeCleanup(db,uid,revision,enabled))
                    return Reply(false,"stale","全流程、名单或账号目录已变化，未更改。请重新读取旧稿清理状态。");
                return Reply(true,"ok",enabled?"本轮仅清理已确认替换且新稿正常公开、入集和核序的原稿。":
                    "本轮不再发起新的自动删除。已发出的操作仍会核对结果。",
                    new{enabled=run.AllowCleanup,expected_revision=run.CleanupRevision.ToString("N"),run_only=true});
            }
            RequireArguments(args,"offset","limit");
            int offset=RequiredInteger(args,"offset",0,int.MaxValue),limit=RequiredInteger(args,"limit",1,50);
            var directory=client.ObservedDirectory;
            string state=DirectoryState(directory);
            var rows=directory==null?[]:NativeReplacementCleanup.Preview(db,uid,directory);
            return Reply(true,"ok","已读取本账号的替换关联和清理状态，未执行删除。",new{
                enabled=run?.AllowCleanup==true,run_only=true,expected_revision=run?.CleanupRevision.ToString("N"),
                directory_state=state,total=rows.Length,offset,limit,has_more=offset<rows.Length-limit,
                counts=NativeReplacementCleanup.Counts(rows),
                items=rows.Skip(offset).Take(limit).Select(x=>new{collection_id=x.Collection,episode=x.Episode,
                    title=SafeLabel(x.Original.Title,256),original_aid=x.Original.Aid,original_bvid=x.Original.Bvid,
                    replacement_aid=x.Replacement.Aid,replacement_bvid=x.Replacement.Bvid,
                    eligible=x.Ready&&state=="current",status=CleanupStatus(x),reason=SafeLabel(CleanupReason(x),220)}).ToArray()});
        }catch(ArgumentException e){return Reply(false,"invalid",e.Message);}
        catch(Exception e)when(e is InvalidOperationException or InvalidDataException or IOException or Microsoft.Data.Sqlite.SqliteException){
            return Reply(false,"unavailable","清理状态暂时不可用，请重新读取。");
        }
    }

    sealed record ReplacementEntry(string Title,string Status,string Reason,string Original,string Replacement);
    FrameworkElement BuildReplacementCleanup(){
        var panel=new DockPanel{Name="ReplacementCleanupPanel",Margin=new Thickness(6)};
        var summary=Note("正在读取本次流程。");
        var detail=Note("选择一行，查看原稿、新稿和保留原因。");
        var toggle=Button("本轮启用自动清理");
        toggle.Name="ChangeReplacementCleanup";
        var refresh=Button("刷新");
        var locate=Button("查看原稿");
        var replacement=Button("查看新稿");
        var head=new StackPanel{Children={new WrapPanel{Children={toggle,refresh,locate,replacement}},summary}};
        DockPanel.SetDock(head,Dock.Top);panel.Children.Add(head);
        DockPanel.SetDock(detail,Dock.Bottom);panel.Children.Add(detail);
        var table=new DataGrid{Name="ReplacementPairs",IsReadOnly=true,AutoGenerateColumns=false,
            CanUserAddRows=false,CanUserDeleteRows=false,SelectionMode=DataGridSelectionMode.Single,
            HeadersVisibility=DataGridHeadersVisibility.Column,EnableRowVirtualization=true,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Auto};
        foreach(var (label,field,weight,min) in new[]{("作品与集数","Title",3,165),("状态","Status",1,110),("原因与下一步","Reason",4,210)}){
            var style=new Style(typeof(TextBlock));
            style.Setters.Add(new Setter(TextBlock.TextWrappingProperty,TextWrapping.Wrap));
            style.Setters.Add(new Setter(FrameworkElement.MarginProperty,new Thickness(5)));
            table.Columns.Add(new DataGridTextColumn{Header=label,Binding=new Binding(field),ElementStyle=style,
                MinWidth=min,Width=new DataGridLength(weight,DataGridLengthUnitType.Star)});
        }
        panel.Children.Add(table);
        Guid? shown=null;
        bool enabled=false,confirm=false;
        void Detail(){
            var selected=table.SelectedItem as ReplacementEntry;
            locate.IsEnabled=selected!=null;
            replacement.IsEnabled=selected!=null;
            detail.Text=selected==null?"同稿编辑不会删除原稿。另发的新稿须先正常公开、加入对应合集并核实顺序。":
                $"原稿 {selected.Original}  →  新稿 {selected.Replacement}  ·  {selected.Reason}";
        }
        void Reload(){
            confirm=false;
            shown=null;
            toggle.IsEnabled=false;
            try{
                if(closed||client?.Account is not {} account||client.ObservedDirectory is not {} directory){
                    table.ItemsSource=null;summary.Text="登录后同步稿件目录即可查看替换记录。";return;
                }
                using var db=new Store(RuntimePaths.Database);
                var rows=NativeReplacementCleanup.Preview(db,account.Uid,directory);
                var stats=NativeReplacementCleanup.Counts(rows);
                var session=CleanupSession;
                enabled=session?.AllowCleanup==true;
                shown=session?.CleanupRevision;
                bool current=DirectoryState(directory)=="current";
                string mode=session==null?"全流程未运行":enabled?"自动清理已开启":"本轮保留原稿";
                summary.Text=$"{mode}  ·  可清理 {stats.Ready}  ·  回读中 {stats.AwaitingReadback}  ·  平台拒绝 {stats.Refused}  ·  已移除 {stats.AlreadyAbsent}  ·  保留 {stats.Blocked}"+
                    (!current?"  ·  目录待同步，暂不清理":"");
                toggle.Content=enabled?"停止本轮自动清理":"本轮启用自动清理";
                toggle.IsEnabled=shown!=null&&(enabled||current&&!CreatorProfile.Paused);
                var old=table.SelectedItem as ReplacementEntry;
                var list=rows.Select(x=>new ReplacementEntry(x.Original.Title,CleanupStatus(x),CleanupReason(x),x.Original.Bvid,x.Replacement.Bvid)).ToArray();
                if(table.ItemsSource is not ReplacementEntry[] prior||!prior.SequenceEqual(list)){
                    table.ItemsSource=list;
                    if(old!=null)table.SelectedItem=list.FirstOrDefault(x=>x.Original==old.Original);
                }
                Detail();
            }catch(Exception e)when(e is InvalidOperationException or IOException or InvalidDataException or Microsoft.Data.Sqlite.SqliteException){
                table.ItemsSource=null;summary.Text="暂时无法读取替换记录，请刷新。";
            }
        }
        table.SelectionChanged+=(_,_)=>Detail();
        locate.Click+=(_,_)=>{if(table.SelectedItem is ReplacementEntry row)LocateArchive(row.Original);};
        replacement.Click+=(_,_)=>{if(table.SelectedItem is ReplacementEntry row)LocateArchive(row.Replacement);};
        refresh.Click+=(_,_)=>Reload();
        toggle.Click+=(_,_)=>{
            if(shown is not {} revision||client?.Account is not {} account||CleanupSession?.CleanupRevision!=revision){Reload();return;}
            if(!enabled&&!confirm){
                confirm=true;toggle.Content="确认本轮自动删除";summary.Text="删除不可撤销。仅限本轮已替换且新稿核实正常的旧稿。点击刷新可取消。";return;
            }
            try{
                using var db=new Store(RuntimePaths.Database);
                bool ok=ChangeCleanup(db,account.Uid,revision,!enabled);
                Reload();
                if(!ok)summary.Text="账号、状态或名单已变化，未更改清理设置。";
            }catch(Exception e)when(e is InvalidOperationException or IOException or InvalidDataException or Microsoft.Data.Sqlite.SqliteException){
                Reload();summary.Text="无法确认设置结果，请刷新。";
            }
        };
        var timer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(20)};
        timer.Tick+=(_,_)=>{if(!panel.IsVisible||closed)timer.Stop();else if(!confirm||shown!=CleanupSession?.CleanupRevision)Reload();};
        panel.IsVisibleChanged+=(_,_)=>{if(panel.IsVisible&&!closed){Reload();timer.Start();}else timer.Stop();};
        return panel;
    }
}
