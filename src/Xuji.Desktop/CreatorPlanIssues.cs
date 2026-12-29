using Xuji.Core;

namespace Xuji.Desktop;

// One projection on the UI thread. Never publish this as a posting decision
// or retain a second directory. A trial receipt has no local identity.
internal sealed class PlanIssueEvidence {
    readonly Dictionary<(string Collection,int Episode),NativePost?> receipts=[];
    readonly HashSet<NativePost> previews;
    readonly HashSet<NativePost> delayed=[];
    readonly NativeReceiptIndex? index;
    readonly DateTimeOffset captured;

    PlanIssueEvidence(long uid,CreatorDirectory directory,IEnumerable<NativePost> planned,
        IEnumerable<NativeReceiptView> local,IEnumerable<NativePost> ready,bool inspect){
        captured=directory.Captured;
        var wanted=planned.Where(p=>p.Uid==uid).GroupBy(p=>(p.Collection,p.Episode))
            .Where(group=>group.Count()==1).Select(group=>group.First()).ToHashSet();
        foreach(var view in local){
            if(view.LocalReceipt is not {} post||post.Uid!=uid)continue;
            var key=(post.Collection.ToString(System.Globalization.CultureInfo.InvariantCulture),post.Episode);
            if(!receipts.TryAdd(key,post)||!wanted.Contains(post)||post.Sha256 is not {Length:64}||
                !post.Sha256.All(char.IsAsciiHexDigit)||post.Aid!=view.Aid||post.Bvid!=view.Bvid||
                post.Episode!=view.Episode||post.Title!=view.Title||post.Stage!=view.Stage)receipts[key]=null;
            else if(post is {Stage:"未提交，待复核",Aid:0,Bvid:""}&&view.PreuploadReviewAt>DateTimeOffset.UtcNow)
                delayed.Add(post);
        }
        previews=ready.ToHashSet();
        if(inspect)index=NativeReceiptIndex.ForJournal(directory,true);
    }

    internal static PlanIssueEvidence? Read(long uid,CreatorDirectory directory,IEnumerable<NativePost> planned,
        IEnumerable<NativeReceiptView> local,IEnumerable<NativePost> ready,bool inspect){
        if(uid<=0||!NativeRepairPlan.CurrentTimestamp(directory.Captured,DateTimeOffset.UtcNow)||
            inspect&&!NativeRepairPlan.Complete(directory))return null;
        return new(uid,directory,planned,local,ready,inspect);
    }

    internal bool PreviewReady(string collection,int episode,string title)=>
        receipts.GetValueOrDefault((collection,episode)) is {} post&&post.Title==title&&previews.Contains(post);
    internal bool Deferred(string collection,int episode,string title)=>
        receipts.GetValueOrDefault((collection,episode)) is {} post&&post.Title==title&&delayed.Contains(post);

    // All returned strings are fixed, safe labels, never platform text.
    internal string Compare(string collection,int episode,string title){
        if(index==null)return "目录待同步";
        if(!receipts.TryGetValue((collection,episode),out var post))return "无匹配本机回执";
        if(post==null||episode<=0||post.Title!=title)return "回执不唯一或已变化";
        if(post.Aid<=0||post.Bvid.Length==0||post.Stage is "提交待核" or "未提交，待复核" or "传输中")
            return "受理未确认，保留回执";
        if(post.Updated>captured)return "目录早于本机回执，待同步";
        if(index.Exact(post)==null)return index.NoTrace(post)?"目录未见，保留回执":"稿件身份待核";
        if(!index.Verified(post.Collection)||index.InAnotherCollection(post))return "合集归属待核";
        return index.IsMember(post)?"目录已列入，顺序另核":"目录未列入该合集";
    }
}

public sealed partial class CreatorWorkspace {
    internal PlanIssueEvidence? CurrentPlanEvidence(AutoQueuePanel origin,long account,CreatorDirectory expected,
        IEnumerable<NativePost> planned,bool inspect){
        if(!ReferenceEquals(queue,origin)||account!=journalUid||journalLoading||
            CurrentHomeJournal(receiptCount,DateTimeOffset.UtcNow)==null||
            !ReferenceEquals(expected,client?.ObservedDirectory)||!ReferenceEquals(expected,client?.Directory))return null;
        var ready=holdRows.Where(item=>item.Receipt is {} post&&post.Uid==account&&item.Review is {} review&&
            SameReceiptReview(post,review)&&SavedKey(item) is {} key&&!MosaicPreviewBusy(key)&&mosaicCopies.ContainsKey(key))
            .Select(item=>item.Receipt!).ToArray();
        if(!inspect&&ready.Length==0&&!receiptRows.Take(receiptCount).Any(x=>x.PreuploadReviewAt!=null))return null;
        return PlanIssueEvidence.Read(account,expected,planned,receiptRows.Take(receiptCount),ready,inspect);
    }
}
