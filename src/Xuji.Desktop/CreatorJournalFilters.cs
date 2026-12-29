using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class CreatorWorkspace {
    // Keep the original seven combo indices stable. Status keys also serve
    // direct, read-only navigation from the workspace.
    static readonly (string Key,string Title)[] receiptKeys=[
        ("all","全部回执"),("review","需复核"),("processing","处理中"),("membership","待核入集"),
        ("member","已入集"),("local","仅本机投稿"),("trial","仅试投记录"),("pending","提交待核"),
        ("interrupted","提交前中断"),("audit","审核中"),("missing","目录未见"),("transfer","传输已登记"),
        ("transcoding","转码与处理"),("restricted","退回或受限"),("published","公开且已入集"),
        ("verify","其他待核"),("protected","原稿保护"),("revision","移除后待修订"),("parts","分 P 回执")];
    static readonly Dictionary<string,int> receiptIndices=receiptKeys.Select((entry,i)=>(entry.Key,i)).ToDictionary(x=>x.Key,x=>x.i);
    internal static string ReceiptTitle(string key)=>receiptKeys[receiptIndices[key]].Title;
    readonly WrapPanel receiptShortcuts=new(){Name="ReceiptShortcuts",Margin=new(0,0,0,4),Visibility=Visibility.Collapsed};
    readonly List<(int Index,Button Link)> receiptLinks=[];
    readonly TextBlock localScope=CreatorVisual.Text("");
    bool onlyLocalReceipts;

    // The online text comes from the directory readback, or from conservative
    // local pre-receipt classification. A saved ordering stage is never proof
    // that the member is still public, present or matched to the same video.
    static int ReceiptFlags(NativeReceiptView row){
        // The quick links partition the records using exactly the home
        // counts. Legacy combo filters can overlap (e.g. limited + in group).
        int flags=1|(1<<receiptIndices[HomeReceiptKey(row)]);
        if(row is {HasPartManifest:true,LocalReceipt:not null})flags|=1<<receiptIndices["parts"];
        if(NeedsReview(row))flags|=1<<1;
        if(Processing(row))flags|=1<<2;
        if(row.Online.EndsWith("待核入集",StringComparison.Ordinal))flags|=1<<3;
        if(row.Online.EndsWith("已入集",StringComparison.Ordinal))flags|=1<<4;
        return flags;
    }
    internal static bool MatchesReceiptFilter(NativeReceiptView row,string state){
        return receiptIndices.TryGetValue(state,out int index)&&(ReceiptFlags(row)&(1<<index))!=0;
    }
    internal bool OpenReceiptFilter(string state,bool localOnly=false){
        if(!CanOpenPostPage(4)||!receiptIndices.TryGetValue(state,out int index)||localOnly&&state=="trial")return false;
        ShowReceipts(index,localOnly);
        return true;
    }
    UIElement BuildReceiptShortcuts(){
        AutomationProperties.SetName(journalFilter,"筛选投稿回执");
        receiptShortcuts.Children.Add(journalCounts);
        journalCounts.Margin=new(0,0,10,0);
        journalCounts.VerticalAlignment=VerticalAlignment.Center;
        journalCounts.ToolTip="按当前搜索词统计，点击状态筛选。更多入集筛选见上方列表。";
        var scopeLink=new Hyperlink(new Run("仅本机 ×")){ToolTip="取消仅本机，包含试投记录"};
        scopeLink.SetResourceReference(TextElement.ForegroundProperty,"Workspace.Teal");
        scopeLink.Click+=(_,_)=>{onlyLocalReceipts=false;FilterJournal(preserve:true);};
        localScope.Inlines.Add(scopeLink);localScope.Margin=new(0,0,12,0);
        localScope.VerticalAlignment=VerticalAlignment.Center;
        receiptShortcuts.Children.Add(localScope);
        foreach(var index in new[]{7,8,11,9,12,13,16,17,10,15,14}){
            var title=(string)journalFilter.Items[index];
            var link=new Button{Name="ReceiptFilter"+index,ToolTip="只看"+title+"，保留搜索词。再点一次取消筛选。",
                Margin=new(0,1,5,2),Padding=new(7,3,7,3),FontSize=13};
            link.Click+=(_,_)=>journalFilter.SelectedIndex=journalFilter.SelectedIndex==index?0:index;
            receiptLinks.Add((index,link));
            receiptShortcuts.Children.Add(link);
        }
        return receiptShortcuts;
    }
    NativeReceiptView[] MatchReceiptRows(int filter,string[] words){
        // Count matches before applying the selected status, so a click can
        // switch directly between sibling states without clearing the search.
        Span<int> counts=stackalloc int[receiptKeys.Length];
        counts.Clear();
        bool unchanged=filter==0&&words.Length==0&&!onlyLocalReceipts;
        List<NativeReceiptView>? list=unchanged?null:new();
        for(int i=0;i<receiptRows.Length;i++){
            var row=receiptRows[i];
            if(onlyLocalReceipts&&i>=receiptCount)break;
            if(words.Length>0&&!words.All(word=>Contains(row,word)))continue;
            int flags=ReceiptFlags(row)|(i<receiptCount?1<<5:1<<6);
            foreach(var entry in receiptLinks)
                if((flags&(1<<entry.Index))!=0)counts[entry.Index]++;
            if(filter<0||(flags&(1<<filter))!=0)list?.Add(row);
        }
        var results=list?.ToArray()??receiptRows;
        receiptShortcuts.Visibility=receiptRows.Length>0||onlyLocalReceipts?Visibility.Visible:Visibility.Collapsed;
        localScope.Visibility=onlyLocalReceipts?Visibility.Visible:Visibility.Collapsed;
        journalCounts.Text=$"显示 {results.Length}/{(onlyLocalReceipts?receiptCount:receiptRows.Length)}";
        foreach(var (index,link) in receiptLinks){
            bool active=filter==index;
            int count=counts[index];
            link.Visibility=count==0&&!active?Visibility.Collapsed:Visibility.Visible;
            var title=$"{journalFilter.Items[index]} {count}";
            if(!Equals(link.Content,title))link.Content=title;
            link.Background=active?CreatorVisual.AccentSurface:CreatorVisual.Surface;
            link.BorderBrush=active?CreatorVisual.Accent:CreatorVisual.Edge;
            link.Foreground=active?CreatorVisual.Accent:CreatorVisual.Ink;
            link.FontWeight=active?FontWeights.SemiBold:FontWeights.Normal;
            AutomationProperties.SetName(link,title+(active?"，取消筛选":"，筛选"));
        }
        return results;
    }
}
