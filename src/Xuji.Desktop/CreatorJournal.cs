using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class CreatorWorkspace {
    readonly TextBox journalQuery=new(){Name="ReceiptQuery",MaxLength=256,Padding=new(7,4,7,4),MinWidth=130,
        ToolTip="搜索标题、集号、合集、AID、BVID 或原因，多个关键词用空格隔开"};
    readonly ComboBox journalFilter=new(){Name="ReceiptFilter",SelectedIndex=0,Width=132,Margin=new(0,0,6,0),
        Items={"全部回执","需复核","处理中","待核入集","已入集","仅本机投稿","仅试投记录"}};
    readonly Button journalLocate=Button("定位稿件"),journalReset=Button("重置");
    readonly TextBlock journalDetail=CreatorVisual.Text("");
    NativeReceiptView[] receiptRows=[];
    long journalUid;
    int localReceiptCount;
    bool journalUpdating;
    readonly TextBlock journalCounts=CreatorVisual.Text("",CreatorVisual.Accent,13,true);
    static bool NeedsReview(NativeReceiptView row)=>row.Online is "退回" or "锁定" or "仅自见" or "身份待核" or "状态待核" or "未确认受理"||
        row.Online.StartsWith("公开限流",StringComparison.Ordinal)||row.Stage is "入集待核" or "排序待核";
    static bool Processing(NativeReceiptView row)=>row.Online is "等待回查" or "审核中" or "处理中" or "转码中";
    UIElement BuildJournal(){
        journal.Name="CreatorReceipts";
        journal.SelectionMode=DataGridSelectionMode.Single;
        journal.CanUserDeleteRows=false;
        foreach(var (caption,key,width) in new[]{("标题","Title",275),("平台状态","Online",165),("本机进度","Stage",120),
            ("集号","Episode",60),("合集","Collection",172),("更新","Updated",150),("AID","Aid",115),("BVID","Bvid",140),("平台说明","Message",240)}){
            var style=new Style(typeof(TextBlock));
            style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis));
            style.Setters.Add(new Setter(ToolTipProperty,new Binding(key)));
            style.Setters.Add(new Setter(VerticalAlignmentProperty,VerticalAlignment.Center));
            journal.Columns.Add(new DataGridTextColumn{Header=caption,Width=width,ElementStyle=style,
                Binding=new Binding(key){Mode=BindingMode.OneWay,StringFormat=key=="Updated"?"{0:yyyy-MM-dd HH:mm}":null}});
        }
        var tools=new DockPanel{Margin=new(0,2,0,5)};
        foreach(var action in new[]{journalLocate,journalReset}){
            action.Margin=new(6,0,0,0);action.Padding=new(10,4,10,4);
            DockPanel.SetDock(action,Dock.Right);tools.Children.Add(action);
        }
        tools.Children.Add(journalFilter);
        tools.Children.Add(CreatorVisual.Search(journalQuery,"标题、合集、集号或 BV…"));
        var top=new StackPanel{Children={tools,journalStatus,journalCounts,BuildMembershipAudit()}};
        journalCounts.Margin=new(0,0,0,5);
        journalStatus.Margin=new(0,1,0,4);
        journalDetail.Margin=new(0,5,0,1);
        journalDetail.MaxHeight=42;
        journalDetail.TextTrimming=TextTrimming.CharacterEllipsis;
        journalDetail.SetBinding(ToolTipProperty,new Binding(nameof(TextBlock.Text)){Source=journalDetail});
        CreatorVisual.HideEmpty(journalCounts,TextBlock.TextProperty);
        CreatorVisual.HideEmpty(journalDetail,TextBlock.TextProperty);
        DockPanel.SetDock(top,Dock.Top);DockPanel.SetDock(journalDetail,Dock.Bottom);
        var root=new DockPanel{Margin=new(10,6,10,9),Children={top,journalDetail,CreatorVisual.Table(journal,"暂无符合条件的回执")}};
        root.SizeChanged+=(_,e)=>{
            bool small=e.NewSize.Width<850;
            journal.Columns[0].Width=small?215:275;
            journal.Columns[1].Width=small?152:165;
            journalFilter.Width=small?115:132;
        };
        journalQuery.TextChanged+=(_,_)=>FilterJournal();
        journalFilter.SelectionChanged+=(_,_)=>FilterJournal();
        journal.SelectionChanged+=(_,_)=>JournalSelection();
        journalReset.Click+=(_,_)=>ShowReceipts(0);
        journalLocate.Click+=(_,_)=>{
            if(journal.SelectedItem is NativeReceiptView row&&CanLocate(row))LocateArchive(row.Bvid);
        };
        journalLocate.ToolTip="仅在当前目录的 AID、BV 和标题全部一致时定位，不提交或删除稿件。";
        journalLocate.IsEnabled=false;
        return root;
    }
    void BindJournal(long uid,NativeReceiptView[] rows,int localCount){
        if(uid!=journalUid)ClearJournal();
        journalUid=uid;receiptRows=rows;localReceiptCount=localCount;
        journalStatus.Text=rows.Length==0?"当前账号暂无本机投稿回执。全部线上稿件请查看「稿件与合集」。":
            $"本机投稿回执 {localCount} 条"+(rows.Length==localCount?"":$" · 另有试投记录 {rows.Length-localCount} 条，仅供查看")+
            (client?.Directory==null?" · 等待同步平台状态":"");
        FilterJournal();
        UpdateReceiptLink();
    }
    void ClearJournal(){
        journalUpdating=true;
        try{
            receiptRows=[];journalUid=0;localReceiptCount=0;journal.ItemsSource=null;
            journalQuery.Clear();journalFilter.SelectedIndex=0;
            journalCounts.Text=journalDetail.Text="";
            journalLocate.IsEnabled=false;
            membershipAuditDirectory=null;membershipAuditGrid.ItemsSource=null;
            membershipAuditNote.Text="等待完整账号同步，尚未核验遗漏入集。";
            UpdateReceiptLink();
        }finally{journalUpdating=false;}
    }
    void ShowReceipts(int filterIndex){
        journalUpdating=true;
        try{journalQuery.Clear();journalFilter.SelectedIndex=filterIndex;}
        finally{journalUpdating=false;}
        tabs.SelectedIndex=4;
        FilterJournal();
    }
    static bool Contains(NativeReceiptView row,string word){
        bool Has(string value)=>value.Contains(word,StringComparison.OrdinalIgnoreCase);
        return Has(row.Title)||Has(row.Collection)||Has(row.Online)||Has(row.Stage)||Has(row.Message)||
            Has(row.Bvid)||row.Aid>0&&Has("av"+row.Aid)||word==row.Episode.ToString();
    }
    void FilterJournal(){
        if(journalUpdating)return;
        var words=CreatorVisual.Terms(journalQuery.Text);
        int filter=journalFilter.SelectedIndex;
        var results=filter==0&&words.Length==0?receiptRows:receiptRows.Where((x,i)=>(filter switch{
            1=>NeedsReview(x),2=>Processing(x),3=>x.Online.EndsWith("待核入集",StringComparison.Ordinal),
            4=>x.Online.EndsWith("已入集",StringComparison.Ordinal),5=>i<localReceiptCount,6=>i>=localReceiptCount,_=>true
        })&&words.All(word=>Contains(x,word))).ToArray();
        journal.SelectedIndex=-1;
        journal.ItemsSource=results;
        journalCounts.Text=receiptRows.Length==0?"":$"显示 {results.Length}/{receiptRows.Length}    需复核 {results.Count(NeedsReview)}    处理中 {results.Count(Processing)}    待核入集 {results.Count(x=>x.Online.EndsWith("待核入集",StringComparison.Ordinal))}";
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
        journalDetail.Text=row==null?"":$"{row.Collection} · 第 {row.Episode} 话 · {row.Updated:MM-dd HH:mm}"+
            (row.Aid>0?$" · av{row.Aid} · {row.Bvid}":"")+(row.Message.Length>0?"\n"+row.Message:"");
    }
}
