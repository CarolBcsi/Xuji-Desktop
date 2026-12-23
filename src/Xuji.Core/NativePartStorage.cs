using System.Text.Json;

namespace Xuji.Core;

public sealed partial class Store {
    // One accepted AID can cover more than one episode. Only its lead episode
    // owns the receipt. The other episodes must not be selected again.
    internal HashSet<(long Collection,int Episode)> PartCoverage(long uid,CreatorQueueItem? active=null){
        HashSet<(long,int)> result=[];
        if(uid<=0||!MigrationTable("native_part_manifest"))return result;
        using var cmd=Cmd("""
            SELECT m.season,m.head,m.digest,m.episodes,p.stage,p.aid FROM native_part_manifest m
            JOIN native_posts p ON p.uid=m.uid AND p.season=m.season AND p.ep=m.head AND p.digest=m.digest
            WHERE m.uid=$0
            """,uid);
        using var rows=cmd.ExecuteReader();
        while(rows.Read()){
            long collection=rows.GetInt64(0);
            int head=rows.GetInt32(1);
            if(active?.Parts is [var first,..]&&active.Collection==collection.ToString()&&head==active.Episode&&
               first.Sha256==rows.GetString(2)&&rows.GetString(4)=="传输中"&&rows.GetInt64(5)==0)continue;
            foreach(int ep in JsonSerializer.Deserialize<int[]>(rows.GetString(3))??throw new InvalidDataException("缺少分 P 集号。"))
                if(ep!=head)result.Add((collection,ep));
        }
        return result;
    }
    internal void CheckPartSlot(NativePost post){
        if(PartCoverage(post.Uid).Contains((post.Collection,post.Episode)))
            throw new InvalidDataException("该集已包含在另一条多 P 投稿中。");
    }
    internal void ReserveSubmissionParts(NativePost post,CreatorQueueItem item){
        if(item.Parts is not [var first,..] parts||post.Collection.ToString()!=item.Collection||post.Episode!=item.Episode||
           first.Sha256!=post.Sha256||first.File!=item.File||post.Title!=item.Title)
            throw new InvalidDataException("多 P 稿件绑定不符。");
        var sources=item.PartOrigins??[item];
        int[] episodes=sources.Select(x=>x.Episode).ToArray();
        if(episodes.Length==0||episodes[0]!=post.Episode||episodes.Any(x=>x<=0)||episodes.Distinct().Count()!=episodes.Length||
           sources.Any(x=>x.Collection!=item.Collection)||episodes.Length>1&&parts.Length!=episodes.Length)
            throw new InvalidDataException("多 P 集数或合集不一致。");
        if(item.Revision is {} review&&!parts.SequenceEqual(ReviewParts(review)??[]))
            throw new InvalidDataException("分 P 列表与本次恢复记录不符。");
        var covered=PartCoverage(post.Uid);
        var others=NativePosts(post.Uid).Where(x=>x.Collection!=post.Collection||x.Episode!=post.Episode).ToArray();
        if(episodes.Any(ep=>covered.Contains((post.Collection,ep)))||
           others.Any(p=>p.Collection==post.Collection&&episodes.Contains(p.Episode)||parts.Any(part=>part.Sha256==p.Sha256)))
            throw new InvalidDataException("多 P 中已有在途或已投稿的剧集，未重复领取。");
        Exec("""
          CREATE TABLE IF NOT EXISTS native_part_manifest(
            uid INTEGER NOT NULL,season INTEGER NOT NULL,head INTEGER NOT NULL,digest TEXT NOT NULL,
            episodes TEXT NOT NULL,parts TEXT NOT NULL,original TEXT NOT NULL,
            PRIMARY KEY(uid,season,head,digest))
          """);
        Exec("""
          INSERT OR REPLACE INTO native_part_manifest VALUES($0,$1,$2,$3,$4,$5,$6)
          """,post.Uid,post.Collection,post.Episode,post.Sha256,JsonSerializer.Serialize(episodes),
            JsonSerializer.Serialize(parts),sources[0].FreshSha256??"");
    }
    internal void ReleaseParts(NativePost pending){
        if(MigrationTable("native_part_manifest"))
            Exec("DELETE FROM native_part_manifest WHERE uid=$0 AND season=$1 AND head=$2 AND digest=$3",
                pending.Uid,pending.Collection,pending.Episode,pending.Sha256);
    }
    internal (int Count,string Original) PostedParts(NativePost post){
        if(!MigrationTable("native_part_manifest"))return default;
        using var cmd=Cmd("SELECT episodes,original FROM native_part_manifest WHERE uid=$0 AND season=$1 AND head=$2 AND digest=$3",
            post.Uid,post.Collection,post.Episode,post.Sha256);
        using var reader=cmd.ExecuteReader();
        if(!reader.Read())return default;
        return (JsonSerializer.Deserialize<int[]>(reader.GetString(0))!.Length,reader.GetString(1));
    }
    internal static EpisodePart[]? ReviewParts(NativeReview row){
        if(row.Split==null)return null;
        if(row.PartList==null||JsonSerializer.Deserialize<EpisodePart[]>(row.PartList) is not [var first,..] parts||
           first.Sha256!=row.Digest||first.File!=row.Output||row.Action!=NativeReview.ReplacedAction||
           row.RestartAid!=row.Aid)throw new InvalidDataException("请重新核对分 P 的成片清单。");
        var parent=Path.GetDirectoryName(row.Output)!;
        if(Path.GetDirectoryName(parent)!=NativeReviewMedia.OutputFolder(row.Uid)||
           parts.Any(p=>Path.GetDirectoryName(p.File)!=parent||!File.Exists(p.File)))
            throw new InvalidDataException("分 P 成片目录已变化或有文件缺失。");
        return parts;
    }
    internal void SavePartRevision(NativeReview row,CutResult file,string sourceHash,EpisodePart[] parts)=>Atomic(()=>{
        if(row.Split==null||row.Action!=NativeReview.ReplacedAction||row.Output.Length!=0||
            !NativeReviews(row.Uid).Contains(row)||!NativePosts(row.Uid).Any(p=>p.Aid==row.Aid&&p.Episode==row.Episode&&p.Collection==row.Collection)||
            row.Input?.Digest!=sourceHash||row.Input.File!=file.Source)throw new InvalidDataException("分 P 原片或回执有变化。");
        var saved=row with{Output=file.Output,Digest=file.Sha256,PartList=JsonSerializer.Serialize(parts),
            Input=new(file.Source!,file.SourceWidth,file.SourceHeight,sourceHash)};
        _=ReviewParts(saved);
        Exec("""
            CREATE TABLE IF NOT EXISTS video_cover_boundaries(
                output TEXT NOT NULL,digest TEXT NOT NULL,seconds REAL NOT NULL,
                PRIMARY KEY(output,digest))
            """);
        Exec("INSERT OR REPLACE INTO video_cover_boundaries VALUES($0,$1,$2)",file.Output,file.Sha256,parts[0].Duration);
        WriteReview(saved);
        Event("NATIVE_PARTS_READY",$"{row.Collection} E{row.Episode} · {parts.Length} P 已出片");
        return true;
    });
}
