using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Xuji.Core;

public sealed partial class Store {
    // PublishOnce writes this stage only when the transfer or a final read
    // failed before the durable "提交待核" marker. Neither an interrupted
    // process nor a missing AID alone establishes that the POST was never sent.
    internal int RecoverUnsubmitted(NativeCreator active,long uid,CreatorDirectory directory,NativeAutoSlot? grant=null){
        bool Current()=>uid>0&&active.Account?.Uid==uid&&ReferenceEquals(active.Directory,directory)&&
            active.MemberChecks is {Reused:0} checks&&checks.Read==directory.Seasons.Length;
        if(!Current()||!MigrationTable("native_posts"))return 0;
        using(var any=Cmd("SELECT 1 FROM native_posts WHERE uid=$0 AND stage='未提交，待复核' AND aid=0 AND bvid='' LIMIT 1",uid))
            if(any.ExecuteScalar()==null)return 0;
        if(!NativeRepairPlan.Complete(directory))return 0;
        return Atomic(()=>{
            if(!Current()||grant!=null&&!grant.SameScope(this,uid,DateTimeOffset.UtcNow))return 0;
            var scope=NativeAutoSlot.Preview(this,uid);
            var shows=Shows().ToDictionary(s=>s.Id);
            var aliases=NativeAlias.Index(this);
            var blocked=ReviewBlocks();
            var history=PreviousForCleanup(uid);
            var reviews=NativeReviews(uid);
            int released=0;
            var posts=NativePosts(uid);
            foreach(var post in posts){
                if(post is not {Stage:"未提交，待复核",Aid:0,Bvid:""}||post.Updated==default||
                   post.Updated>=directory.Captured||!ValidRevisionDigest(post.Sha256)||
                   grant!=null&&!grant.HasCollection(post.Collection))continue;
                string key=post.Collection.ToString(CultureInfo.InvariantCulture);
                if(scope.Where(s=>s.Collection==key).ToArray() is not [var owner]||
                   !aliases.TryGetValue(key,out var names)||SeriesUploadHeld(owner.Show)||
                   !directory.Seasons.Any(s=>s.Id==post.Collection&&s.State==0))continue;
                if(UnsubmittedEpisodes(post) is not {} episodes||
                   blocked.Any(h=>h.Show==owner.Show&&episodes.Contains(h.Episode))||
                   history.Any(p=>p.Collection==post.Collection&&episodes.Contains(p.Episode)||p.Sha256==post.Sha256)||
                   reviews.Any(r=>r.Collection==post.Collection&&episodes.Contains(r.Episode))||
                   posts.Any(p=>p!=post&&p.Collection==post.Collection&&episodes.Contains(p.Episode)))continue;
                var title=post.Title.Normalize(NormalizationForm.FormKC);
                var show=shows[owner.Show].Site;
                var alias=new NativeAlias.Names(show,names);
                var baseTitle=title;
                if(episodes.Length>1){
                    string suffix=$"【合辑 · 共{episodes.Length}P】";
                    if(!title.EndsWith(suffix,StringComparison.Ordinal))continue;
                    baseTitle=title[..^suffix.Length];
                }
                if(!alias.Usable||!alias.Exact(NativeOrder.Labels.Replace(baseTitle,"")))continue;
                var candidate=new CreatorQueueItem(0,key,show,post.Episode,title,
                    "receipt","done","pending",false,false,false,false,null,true);
                bool Clear(int ep){
                    var item=ep==post.Episode?candidate:candidate with{
                        Episode=ep,Title=NativeOrder.Labels.Replace(title,$"第{ep}话",1)};
                    return CreatorDirectoryPlan.Evaluate(directory,item,aliases:names).Action=="已匹配";
                }
                if(!episodes.All(Clear))continue;
                if(!Current()||grant!=null&&!grant.ValidAt(DateTimeOffset.UtcNow))break;
                using var remove=Cmd("""
                    DELETE FROM native_posts WHERE uid=$0 AND season=$1 AND ep=$2 AND title=$3 AND digest=$4
                      AND updated=$5 AND stage='未提交，待复核' AND aid=0 AND bvid=''
                    """,uid,post.Collection,post.Episode,post.Title,post.Sha256,post.Updated.ToString("O"));
                if(remove.ExecuteNonQuery()!=1)continue;
                ReleaseParts(post);
                Event("NATIVE_TRANSFER_RECOVERED",$"{post.Collection} E{post.Episode} · 传输中断，未发起投稿，完整核对后已释放占位");
                released++;
            }
            return released;
        });
    }

    // One receipt may cover a single split episode or several different
    // episodes. Never free the rest of a group on the strength of its head.
    int[]? UnsubmittedEpisodes(NativePost post){
        if(!MigrationTable("native_part_manifest"))return [post.Episode];
        using var query=Cmd("""
            SELECT episodes,parts,original FROM native_part_manifest
            WHERE uid=$0 AND season=$1 AND head=$2 AND digest=$3
            """,post.Uid,post.Collection,post.Episode,post.Sha256);
        using var row=query.ExecuteReader();
        if(!row.Read())return [post.Episode];
        try{
            if(JsonSerializer.Deserialize<int[]>(row.GetString(0)) is not [var head,..] episodes||
               head!=post.Episode||episodes.Any(ep=>ep is <1 or >99999)||episodes.Distinct().Count()!=episodes.Length||
               JsonSerializer.Deserialize<EpisodePart[]>(row.GetString(1)) is not [{ } first,..] parts||
               first.Sha256!=post.Sha256||parts.Where((p,i)=>p==null||p.Number!=i+1||!ValidRevisionDigest(p.Sha256)).Any()||
               !ValidRevisionDigest(row.GetString(2))||
               episodes.Length>1&&(parts.Length!=episodes.Length||row.GetString(2)!=post.Sha256))return null;
            return episodes;
        }catch(JsonException){return null;}
    }
}
