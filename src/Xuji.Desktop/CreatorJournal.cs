using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Microsoft.Data.Sqlite;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class CreatorWorkspace {
    readonly TextBox journalQuery=new(){Name="ReceiptQuery",MaxLength=256,Padding=new(7,4,7,4),MinWidth=130,
        ToolTip="搜索标题、集号、合集、AID、BVID 或原因，多个关键词用空格隔开"};
    readonly ComboBox journalFilter=new(){Name="ReceiptFilter",Width=132,Margin=new(0,0,6,0),
        ItemsSource=receiptKeys.Select(x=>x.Title).ToArray(),SelectedIndex=0};
    readonly Button journalLocate=Button("定位稿件"),journalReset=Button("重置");
    readonly TextBlock journalDetail=CreatorVisual.Text("");
    NativeReceiptView[] receiptRows=[];
    long journalUid;
    NativeIdentity? journalOwner;
    long journalGeneration;
    bool journalLoading;
    int? CurrentReceiptCount=>!closed&&journalUid>0&&journalOwner?.Uid==journalUid&&
        ReferenceEquals(journalOwner,client?.Account)?receiptCount:null;
    bool journalUpdating;
    readonly TextBlock journalCounts=CreatorVisual.Text("",CreatorVisual.Accent,13,true);
    static bool NeedsReview(NativeReceiptView row)=>row.Online is "退回" or "锁定" or "仅自见" or "身份待核" or "状态待核" or "未确认受理" or "未提交，待复核"||
        row.Online.StartsWith("公开限流",StringComparison.Ordinal)||row.Online.StartsWith("已删除 ·",StringComparison.Ordinal)||
        row.Online=="原稿受限待核"||IsMissingReviewProtection(row.Online)||row.Online!=RemovedRevisionLabel&&row.Stage is "入集待核" or "排序待核";
    static bool Processing(NativeReceiptView row)=>row.Online is "尚未提交" or "目录待同步" or "等待回查" or "缺失待回查" or "审核中" or "处理中" or "转码中" or RemovedRevisionLabel;
    UIElement BuildJournal(){
        journal.Name="CreatorReceipts";
        journal.SelectionMode=DataGridSelectionMode.Single;
        journal.CanUserDeleteRows=false;
        journal.HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled;
        CreatorLabels.CopyDetails<NativeReceiptView>(journal,"复制所选回执与编号",row=>
            $"{row.Title}\n{row.Collection} · 第 {row.Episode} 话 · {row.Online} · {row.Stage}\n"+
            (row.Aid>0?$"av{row.Aid} · {row.Bvid}\n":"")+$"{row.Updated:yyyy-MM-dd HH:mm} · {row.Message}".TrimEnd(' ','·'));
        foreach(var (caption,key,width) in new[]{("标题","Title",275),("平台状态","Online",165),("下一步","Stage",120),
            ("集号","Episode",60),("合集","Collection",172),("更新","Updated",150),("AID","Aid",115),("BVID","Bvid",140),("平台说明","Message",240)}){
            var style=new Style(typeof(TextBlock));
            style.Setters.Add(new Setter(MarginProperty,new Thickness(5,0,4,0)));
            style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis));
            style.Setters.Add(new Setter(ToolTipProperty,key=="Stage"?
                CreatorLabels.Display<NativeReceiptView>(row=>CreatorLabels.ReceiptNext(row)+"\n本机进度 · "+row.Stage):new Binding(key)));
            style.Setters.Add(new Setter(VerticalAlignmentProperty,VerticalAlignment.Center));
            journal.Columns.Add(new DataGridTextColumn{Header=caption,Width=width,ElementStyle=style,
                SortMemberPath=key,CanUserSort=key!="Stage",Binding=key=="Stage"?CreatorLabels.Display<NativeReceiptView>(CreatorLabels.ReceiptStep):
                    new Binding(key){Mode=BindingMode.OneWay,StringFormat=key=="Updated"?"{0:yyyy-MM-dd HH:mm}":null}});
        }
        var tools=new DockPanel{Margin=new(0,2,0,5)};
        foreach(var action in new[]{journalLocate,journalReset}){
            action.Margin=new(6,0,0,0);action.Padding=new(10,4,10,4);
            DockPanel.SetDock(action,Dock.Right);tools.Children.Add(action);
        }
        tools.Children.Add(journalFilter);
        tools.Children.Add(CreatorVisual.Search(journalQuery,"标题、合集、集号或 BV…"));
        var audit=BuildMembershipAudit();
        var top=new StackPanel{Children={tools,journalStatus,BuildReceiptShortcuts()}};
        journalStatus.Margin=new(0,1,0,4);
        journalDetail.Margin=new(0,5,0,1);
        journalDetail.MaxHeight=42;
        journalDetail.TextTrimming=TextTrimming.CharacterEllipsis;
        journalDetail.SetBinding(ToolTipProperty,new Binding(nameof(TextBlock.Text)){Source=journalDetail});
        CreatorVisual.HideEmpty(journalCounts,TextBlock.TextProperty);
        CreatorVisual.HideEmpty(journalDetail,TextBlock.TextProperty);
        var foot=new StackPanel{Children={journalDetail,BuildPartDetails()}};
        DockPanel.SetDock(top,Dock.Top);DockPanel.SetDock(foot,Dock.Bottom);
        var receipts=new DockPanel{Children={top,foot,CreatorVisual.Table(journal,"暂无符合条件的回执")}};
        var root=new Grid{Margin=new(10,6,10,9)};
        var auditRow=new RowDefinition{Height=GridLength.Auto};
        var receiptRow=new RowDefinition();
        root.RowDefinitions.Add(auditRow);root.RowDefinitions.Add(receiptRow);
        Grid.SetRow(receipts,1);
        root.Children.Add(audit);root.Children.Add(receipts);
        void FitAudit(){
            double width=root.ActualWidth;
            // Share space only when both tables can show at least four rows,
            // their filters and selection details at the same time.
            bool single=audit.IsExpanded&&(width<850||root.ActualHeight<610);
            receipts.Visibility=single?Visibility.Collapsed:Visibility.Visible;
            auditRow.Height=audit.IsExpanded?new GridLength(1,GridUnitType.Star):GridLength.Auto;
            receiptRow.Height=single?new GridLength(0):new GridLength(1,GridUnitType.Star);
            membershipAuditBack.Content=single?"返回投稿回执":"收起入集查漏";
            journalStatus.Visibility=audit.IsExpanded?Visibility.Collapsed:Visibility.Visible;
        }
        void FitColumns(double width){
            bool small=width<850;
            void Show(DataGridColumn col,double minimum)=>col.Visibility=width>=minimum?Visibility.Visible:Visibility.Collapsed;
            journalFilter.Width=small?116:132;
            journalQuery.MinWidth=width<520?60:130;
            membershipAuditGrid.Columns[0].MinWidth=small?140:225;
            membershipAuditGrid.Columns[0].Width=new DataGridLength(1,DataGridLengthUnitType.Star);
            membershipAuditGrid.Columns[2].Width=small?148:Math.Clamp(width*.21,177,325);
            membershipAuditGrid.Columns[3].Width=small?93:96;
            membershipAuditGrid.Columns[4].MinWidth=small?148:205;
            membershipAuditGrid.Columns[4].Width=new DataGridLength(1,DataGridLengthUnitType.Star);
            Show(membershipAuditGrid.Columns[5],900);
        }
        audit.Expanded+=(_,_)=>FitAudit();
        audit.Collapsed+=(_,_)=>FitAudit();
        root.SizeChanged+=(_,e)=>{FitColumns(e.NewSize.Width);FitAudit();};
        // Size after optional columns have settled. WPF can otherwise leave
        // star columns clipped after resizing a visible journal from wide to compact.
        CreatorTableLayout.Fit<NativeReceiptView>(journal,
            [(-7,0),(164,0),(139,0),(59,0),(-5,755),(150,875),(144,1390),(140,1220),(178,1110)],
            (i,row)=>i switch{
                6=>row.Aid>0,7=>CreatorTableLayout.Meaningful(row.Bvid),8=>CreatorTableLayout.Meaningful(row.Message),_=>true
            });
        journalQuery.TextChanged+=(_,_)=>FilterJournal();
        journalFilter.SelectionChanged+=(_,_)=>{
            if(journalFilter.SelectedIndex is 5 or 6)onlyLocalReceipts=false;
            FilterJournal(preserve:true);
        };
        journal.SelectionChanged+=(_,_)=>JournalSelection();
        journalReset.Click+=(_,_)=>ShowReceipts(0);
        journalLocate.Click+=(_,_)=>{
            if(journal.SelectedItem is NativeReceiptView row&&CanLocate(row))LocateArchive(row.Bvid);
        };
        journalLocate.ToolTip="仅在当前目录的 AID、BV 和标题全部一致时定位，不提交或删除稿件。";
        journalLocate.IsEnabled=false;
        return root;
    }
    // This is a preview of local rows, never a recovery or account operation.
    // A normal Store open can initialize tables and run a full integrity check.
    static NativeReceiptView[] ReadLocalJournal(string path,long uid,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        MediaEngine.RejectLinks(path);
        if(Path.Exists(path+".write-hold"))throw new IOException();
        using var db=new SqliteConnection(new SqliteConnectionStringBuilder{
            DataSource=path,Mode=SqliteOpenMode.ReadOnly,Pooling=false,DefaultTimeout=1
        }.ToString());
        db.Open();
        using var cmd=db.CreateCommand();
        cmd.CommandText="PRAGMA trusted_schema=OFF";
        cmd.ExecuteNonQuery();
        cmd.CommandText="SELECT count(*) FROM sqlite_master WHERE type='table' AND name='native_posts'";
        if(cmd.ExecuteScalar() is not 1L)throw new InvalidDataException();
        cmd.CommandText="""
            SELECT season,ep,title,digest,aid,bvid,stage,updated FROM native_posts
            WHERE uid=$uid ORDER BY updated DESC
            """;
        cmd.Parameters.AddWithValue("$uid",uid);
        using var rows=cmd.ExecuteReader();
        var views=new List<NativeReceiptView>();
        var local=new NativeReceiptIndex(null);
        while(rows.Read()){
            ct.ThrowIfCancellationRequested();
            views.Add(local.View(new NativePost(uid,rows.GetInt64(0),rows.GetInt32(1),rows.GetString(2),rows.GetString(3),
                rows.GetInt64(4),rows.GetString(5),rows.GetString(6),DateTimeOffset.Parse(rows.GetString(7)))));
        }
        rows.Close();
        var result=views.ToArray();
        Store.TagPartReceipts(db,uid,result,ct);
        return result;
    }
    async Task ShowLocalJournalAsync(NativeCreator active,NativeIdentity owner,CancellationToken ct){
        if(closed||ct.IsCancellationRequested||owner.Uid<=0||!ReferenceEquals(active,client)||!ReferenceEquals(active.Account,owner))return;
        if(CurrentReceiptCount is {} count){
            journalStatus.Text=$"本机投稿回执 {count} 条 · 正在同步平台状态，以下为上次记录";
            return;
        }
        if(journalUid!=0)ClearJournal();
        long generation=++journalGeneration;
        journalLoading=true;
        journalStatus.Text="正在读取当前账号的本机回执 · 平台状态待同步";
        bool Current()=>!closed&&generation==journalGeneration&&ReferenceEquals(active,client)&&ReferenceEquals(active.Account,owner);
        try{
            string path=RuntimePaths.Database;
            var rows=await Task.Run(()=>ReadLocalJournal(path,owner.Uid,ct),ct);
            if(!Current()||ct.IsCancellationRequested||path!=RuntimePaths.Database)return;
            BindJournal(owner.Uid,rows,rows.Length);
            journalStatus.Text=$"本机投稿回执 {rows.Length} 条 · 平台审核和入集状态待同步";
        }catch(Exception){
            if(Current())journalStatus.Text="本机回执暂未读到，目录同步后重新核对。";
        }finally{
            if(Current())journalLoading=false;
        }
    }
    void BindJournal(long uid,NativeReceiptView[] rows,int localCount){
        if(journalUid!=0&&uid!=journalUid)ClearJournal();
        // A changed receipt may be the only evidence of a pending sort.
        // Do not wait for the next full directory sync, or include trial rows.
        if(localCount!=receiptCount||!receiptRows.AsSpan(0,localCount).SequenceEqual(rows.AsSpan(0,localCount)))
            membershipAuditDirectory=null;
        journalGeneration++;journalLoading=false;
        journalOwner=client?.Account;
        journalUid=uid;receiptRows=rows;receiptCount=localCount;
        journalStatus.Text=rows.Length==0?"当前账号暂无本机投稿回执。全部线上稿件请查看「稿件与合集」。":
            $"本机投稿回执 {localCount} 条"+(rows.Length==localCount?"":$" · 另有试投记录 {rows.Length-localCount} 条，仅供查看")+
            (client?.Directory==null?" · 等待同步平台状态":"");
        FilterJournal(preserve:true);
        UpdateReceiptLink();
    }
    void ClearJournal(){
        journalUpdating=true;
        try{
            ForgetParts();
            journalGeneration++;journalLoading=false;journalOwner=null;
            receiptRows=[];journalUid=0;receiptCount=0;journal.ItemsSource=null;
            journalStatus.Text="登录后显示当前账号的本机投稿回执与平台回查结果。";
            onlyLocalReceipts=false;journalQuery.Clear();journalFilter.SelectedIndex=0;
            journalCounts.Text=journalDetail.Text="";
            receiptShortcuts.Visibility=Visibility.Collapsed;
            journalLocate.IsEnabled=false;
            ClearMembershipAudit();
            UpdateReceiptLink();
        }finally{journalUpdating=false;}
    }
    void ShowReceipts(int filterIndex,bool localOnly=false){
        membershipAuditSection.IsExpanded=false;
        journalUpdating=true;
        try{onlyLocalReceipts=localOnly;journalQuery.Clear();journalFilter.SelectedIndex=filterIndex;}
        finally{journalUpdating=false;}
        tabs.SelectedIndex=4;
        FilterJournal();
    }
    static bool Contains(NativeReceiptView row,string word){
        bool Has(string value)=>value.Contains(word,StringComparison.OrdinalIgnoreCase);
        return Has(row.Title)||Has(row.Collection)||Has(row.Online)||Has(row.Stage)||Has(row.Message)||
            Has(CreatorLabels.ReceiptStep(row))||Has(CreatorLabels.ReceiptNext(row))||
            Has(row.Bvid)||row.Aid>0&&Has("av"+row.Aid)||word==row.Episode.ToString();
    }
    void FilterJournal(bool preserve=false){
        if(journalUpdating)return;
        var words=CreatorVisual.Terms(journalQuery.Text);
        int filter=journalFilter.SelectedIndex;
        var results=MatchReceiptRows(filter,words);
        if(!preserve||journal.ItemsSource is not NativeReceiptView[] previous||!previous.SequenceEqual(results)){
            var selected=preserve?journal.SelectedItem as NativeReceiptView:null;
            journal.SelectedIndex=-1;
            journal.ItemsSource=results;
            if(selected is not null){
                if(results.Any(r=>ReferenceEquals(r,selected)))journal.SelectedItem=selected;
                else if(selected.Aid>0){
                    var matches=results.Where(r=>r.Aid==selected.Aid&&r.Bvid==selected.Bvid&&
                        r.Title==selected.Title&&r.Collection==selected.Collection&&r.Episode==selected.Episode).Take(2).ToArray();
                    if(matches.Length==1)journal.SelectedItem=matches[0];
                }
            }
        }
        JournalSelection();
    }
    bool CanLocate(NativeReceiptView row)=>row.Aid>0&&row.Bvid.Length>0&&journalUid==displayUid&&
        client?.Account?.Uid==displayUid&&client.Directory is {} data&&ReferenceEquals(displayDirectory,data)&&
        data.Videos.Count(x=>x.Aid==row.Aid||x.Bvid==row.Bvid)==1&&
        data.Videos.Any(x=>x.Aid==row.Aid&&x.Bvid==row.Bvid&&x.Title==row.Title);
    void JournalSelection(){
        var row=journal.SelectedItem as NativeReceiptView;
        journalLocate.IsEnabled=row!=null&&CanLocate(row);
        CreatorVisual.SetAction(journalLocate,journalLocate.IsEnabled);
        journalDetail.Foreground=row!=null&&NeedsReview(row)?CreatorVisual.Danger:CreatorVisual.Muted;
        string partsHint=journalFilter.SelectedIndex!=receiptIndices["parts"]?"":receiptRows.Take(receiptCount)
            .Any(x=>x.LocalReceipt!=null&&x.HasPartManifest==null)?"部分分 P 清单暂不可读，可在全部回执中按标题查找。":
            journal.Items.Count==0?"当前范围内没有匹配的本机分 P 清单。":"选一条回执，再展开下方「分 P 明细」查看每个 P 的合并记录。";
        journalDetail.Text=row==null?partsHint:$"{CreatorLabels.ReceiptNext(row)} · {row.Collection} · 第 {row.Episode} 话\n"+
            "本机进度 · "+row.Stage+" · "+(row.Message.Length>0?row.Message+" · ":"")+row.Title+$" · {row.Updated:MM-dd HH:mm}"+
            (row.Aid>0?$" · av{row.Aid} · {row.Bvid}":"");
        ReadSelectedParts();
    }
}
