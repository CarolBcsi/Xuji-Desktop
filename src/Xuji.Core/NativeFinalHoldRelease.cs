using System.Security.Cryptography;
using System.Text.Json;

namespace Xuji.Core;

// A final stop is independent of the former upload-only hold. Its release
// never runs a restore path and cannot activate any upload permission.
internal sealed record FinalHoldProof(PostingHold Item,CreatorDirectory Directory,long Boundary,string Evidence);

public sealed partial class Store {
    internal FinalHoldProof InspectFinalHold(long uid,PostingHold item,CreatorDirectory directory){
        var now=DateTimeOffset.UtcNow;
        var control=Control();
        if(uid<=0||item is not {Episode:0,Aid:0,Series:{Final:true,Subject:>0,Collection:>0,ThroughSeq:>0} hold}||
           hold.Uid!=uid||hold.Subject!=item.Subject||hold.Collection!=item.Collection||hold.Show!=item.ShowId||
           hold.Title!=item.Title||hold.Reason!=item.Reason||string.IsNullOrWhiteSpace(hold.Reason)||
           control.Intent!="stopped"||!NativeRepairPlan.Complete(directory)||directory.Captured>now||
           now-directory.Captured>TimeSpan.FromMinutes(40)||!FinalSeriesBlocked(uid,hold.Show,hold.Subject,hold.Collection)||
           Shows().Where(s=>s.Season==hold.Collection.ToString()).ToArray() is not
                [{Tracking:false,Download:false,Upload:false} owner]||
           owner.Id!=hold.Show||owner.Site!=hold.Title||IsOfflineSample(owner)||IsShowRemoved(owner.Id)||
           BangumiFor(owner.Id)!=hold.Subject||NativeSubjectsFor(uid).GetValueOrDefault(owner.Id)!=hold.Subject||
           directory.Seasons.Where(g=>g.Id==hold.Collection).ToArray() is not [{Complete:true,State:0} group])
            throw new InvalidDataException("账号、合集、最终停投记录或开关已变化。请停止全流程并重新同步核对。");
        var names=new NativeAlias.Names(owner.Site,NativeAlias.For(this,owner.Season,directory));
        if(!names.Usable||!names.Exact(group.Title)||directory.Seasons.Count(g=>names.Exact(g.Title)||names.Compatible(g.Title))!=1)
            throw new InvalidDataException("无法核实唯一的合集绑定，保留最终停投。");
        using var scope=Cmd("SELECT resume_seq,record FROM native_series_holds WHERE uid=$0 AND season=$1 AND show_id=$2 AND active=1",
            uid,hold.Collection,hold.Show);
        using var saved=scope.ExecuteReader();
        if(!saved.Read()||JsonSerializer.Deserialize<NativeSeriesHold>(saved.GetString(1))!=hold)
            throw new InvalidDataException("整部最终停投的原因或记录已变化，请重新选择。");
        var cutoff=saved.GetInt64(0);
        saved.Close();
        // Compare only this account and collection. Re-reading a changed
        // decision under the same AID must also invalidate the confirmation.
        var reviews=new List<(long Sequence,string Record)>();
        using(var q=Cmd("SELECT seq,record FROM native_reviews WHERE uid=$0 AND season=$1 ORDER BY seq",uid,hold.Collection))
        using(var reader=q.ExecuteReader())
            while(reader.Read())reviews.Add((reader.GetInt64(0),reader.GetString(1)));
        var start=SeriesSplitBoundary(uid,hold.Collection,hold.Show);
        long boundary=Math.Max(Math.Max(hold.ThroughSeq,cutoff),Math.Max(start,reviews.LastOrDefault().Sequence));
        var evidence=JsonSerializer.SerializeToUtf8Bytes(new{
            hold,owner,control.Generation,cutoff,start,group,
            rows=reviews.Select(r=>new{r.Sequence,r.Record}),
            posts=NativePosts(uid).Where(p=>p.Collection==hold.Collection).OrderBy(p=>p.Episode)
        });
        return new(item,directory,boundary,Convert.ToHexString(SHA256.HashData(evidence)));
    }

    internal string ReleaseFinalHold(long uid,FinalHoldProof expected,CreatorDirectory directory,Action recheck)=>Atomic(()=>{
        recheck();
        if(!ReferenceEquals(directory,expected.Directory)||InspectFinalHold(uid,expected.Item,directory)!=expected)
            throw new InvalidDataException("确认期间目录、授权或终局回执已变化。请重新选择最终停投记录。");
        var item=expected.Item;
        // Keep a high-water mark even if the last rejected archive was
        // removed manually. Old receipts stay protected and cannot re-count.
        using var release=Cmd("""
            UPDATE native_series_holds SET active=0,resume_seq=MAX(resume_seq,$3)
            WHERE uid=$0 AND season=$1 AND show_id=$2 AND active=1
            """,uid,item.Collection,item.ShowId,expected.Boundary);
        if(release.ExecuteNonQuery()!=1)throw new InvalidDataException("最终停投记录已变化，未解除。");
        BeginSeriesSplitRound(uid,item.Collection,item.ShowId);
        recheck();
        const string result="已解除最终停投。追踪、下载和投稿仍关闭，单集限制保留。未恢复素材或授权重投。";
        Event("NATIVE_FINAL_RELEASE",$"{item.Title} · 合集 {item.Collection} · {result}");
        return result;
    });
}
