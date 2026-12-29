using System.Text.Json;

namespace Xuji.Core;

public sealed partial class Store {
    // One accepted AID can cover more than one episode. Only its lead episode
    // owns the receipt. The other episodes must not be selected again.
    internal HashSet<(long Collection,int Episode)> PartCoverage(long uid,CreatorQueueItem? active=null){
        HashSet<(long,int)> result=[];
        if(uid<=0)return result;
        if(MigrationTable("native_public_series_edit")){
            using var pending=Cmd("SELECT season,ep FROM native_public_series_edit WHERE uid=$0 AND confirmed=0",uid);
            using var records=pending.ExecuteReader();
            while(records.Read())result.Add((records.GetInt64(0),records.GetInt32(1)));
        }
        if(!MigrationTable("native_part_manifest"))return result;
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
        if(PublicSeriesConflict(post))
            throw new InvalidDataException("该稿件已有公开原稿分 P 编辑待核，不重复领取。");
        if(PartCoverage(post.Uid).Contains((post.Collection,post.Episode)))
            throw new InvalidDataException("该集已包含在另一条多 P 投稿中。");
    }
    internal void ReserveSubmissionParts(NativePost post,CreatorQueueItem item){
        if(item.PreparedSeriesToken is {} prepared&&(item.ContinuousReview==null||item.PartOrigins is not [var origin]||
           SeriesPartRequest.For(this,post.Uid,origin)?.Token!=prepared))
            throw new InvalidDataException("整部分 P 预制授权已变化，未提交。");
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
        WritePartManifest(post,episodes,parts,sources[0].FreshSha256??"");
        if(sources is [{Fresh.Local.HeldSplit:{} held}]){
            using var mark=Cmd("""
                UPDATE native_held_episode_split SET claimed=$0
                WHERE uid=$1 AND season=$2 AND ep=$3 AND record=$4 AND claimed=''
                """,post.Sha256,post.Uid,post.Collection,post.Episode,JsonSerializer.Serialize(held));
            if(mark.ExecuteNonQuery()!=1)throw new InvalidDataException("单集分 P 授权已变化，未登记本次领取。");
            BindMergedPrefix(post);
        }else if(item.Revision==null&&item.ContinuousReview!=null&&item.PartOrigins is [{Fresh:{} proof}]&&
            EffectiveEpisodeSplit(post.Uid,proof.ShowId,proof.Subject,proof.Season,post.Collection,post.Episode) is {} policy)
            RegisterSeriesPartClaim(post,proof,policy);
    }
    void WritePartManifest(NativePost post,int[] episodes,EpisodePart[] parts,string original){
        Exec("""
          CREATE TABLE IF NOT EXISTS native_part_manifest(
            uid INTEGER NOT NULL,season INTEGER NOT NULL,head INTEGER NOT NULL,digest TEXT NOT NULL,
            episodes TEXT NOT NULL,parts TEXT NOT NULL,original TEXT NOT NULL,
            PRIMARY KEY(uid,season,head,digest))
          """);
        Exec("""
          INSERT OR REPLACE INTO native_part_manifest VALUES($0,$1,$2,$3,$4,$5,$6)
          """,post.Uid,post.Collection,post.Episode,post.Sha256,JsonSerializer.Serialize(episodes),
            JsonSerializer.Serialize(parts),original);
    }
    // Called only inside MatchOriginalEdit's atomic, identity-confirmed readback.
    // The old receipt is still the live slot until this transaction completes.
    internal void SaveEditedPartManifest(NativePost post,NativeReview prior,EpisodePart[] parts,long[] cids){
        if(SQLitePCL.raw.sqlite3_get_autocommit(db.Handle!)!=0||prior.PendingEdit is not {} sent||
           prior is not {Split:not null,PartList:not null,Action:NativeReview.ReplacedAction,Attempt:-1}||
           prior.RestartAid!=prior.Aid||!ReceiptIdentityMatches(post,prior)||!NativePosts(post.Uid).Contains(post)||
           !NativeReviews(post.Uid).Contains(prior)||parts is not [{ } head,..]||head.Sha256!=prior.Digest||
           post.Sha256==prior.Digest||head.File!=prior.Output||cids.Length!=parts.Length||cids[0]!=sent.Cid||
           cids.Any(c=>c is <=0 or >9007199254740991||c==sent.BeforeCid)||cids.Distinct().Count()!=cids.Length||
           !parts.SequenceEqual(JsonSerializer.Deserialize<EpisodePart[]>(prior.PartList)??[])||
           parts.Where((p,i)=>p==null||p.Number!=i+1||p.UploadedCid!=0||!ValidRevisionDigest(p.Sha256)).Any())
            throw new InvalidDataException("编辑回执与本次分 P 的稿件或媒体编号不一致，保留原稿待回查。");
        WritePartManifest(post with{Sha256=prior.Digest},[post.Episode],
            parts.Select((p,i)=>p with{UploadedCid=cids[i]}).ToArray(),"");
    }
    internal void ReleaseParts(NativePost pending){
        ForgetInterruptedPartOrigin(pending);
        EndSplitClaim(pending);
        if(MigrationTable("native_series_part_claim"))
            Exec("DELETE FROM native_series_part_claim WHERE uid=$0 AND season=$1 AND ep=$2 AND digest=$3",
                pending.Uid,pending.Collection,pending.Episode,pending.Sha256);
        if(MigrationTable("native_held_episode_split"))
            Exec("UPDATE native_held_episode_split SET claimed='' WHERE uid=$0 AND season=$1 AND ep=$2 AND claimed=$3",
                pending.Uid,pending.Collection,pending.Episode,pending.Sha256);
        if(MigrationTable("native_part_manifest"))
            Exec("DELETE FROM native_part_manifest WHERE uid=$0 AND season=$1 AND head=$2 AND digest=$3",
                pending.Uid,pending.Collection,pending.Episode,pending.Sha256);
    }
    // Persist the CIDs from this exact upload before the final POST. A failed
    // transfer releases the manifest together with its existing reservation.
    internal void RecordPartCids(NativePost pending,EpisodePart[] parts,long[] cids)=>Atomic(()=>{
        if(pending is not {Stage:"传输中",Aid:0,Bvid:""}||parts.Length<2||parts.Length!=cids.Length||
           cids.Any(c=>c is <=0 or >9007199254740991)||cids.Distinct().Count()!=cids.Length||
           parts[0].Sha256!=pending.Sha256||parts.Any(p=>p.UploadedCid!=0)||
           !NativePosts(pending.Uid).Contains(pending)||!MigrationTable("native_part_manifest"))
            throw new InvalidDataException("分 P 上传编号重复、缺失或与领取记录不符，未提交。");
        if(SharesSplitPredecessorCid(pending,cids))
            throw new InvalidDataException("新稿视频编号与原分 P 重复，保留原稿，未提交。");
        var confirmed=parts.Select((p,i)=>p with{UploadedCid=cids[i]}).ToArray();
        using var update=Cmd("""
            UPDATE native_part_manifest SET parts=$0
            WHERE uid=$1 AND season=$2 AND head=$3 AND digest=$4 AND parts=$5
            """,JsonSerializer.Serialize(confirmed),pending.Uid,pending.Collection,pending.Episode,
            pending.Sha256,JsonSerializer.Serialize(parts));
        if(update.ExecuteNonQuery()!=1)throw new InvalidDataException("分 P 领取清单已变化，未提交。");
        return true;
    });
    // Null denotes a normal, single video. A present but invalid manifest can
    // never be interpreted as a single video or a verified multiple-episode post.
    internal string? PartMembershipManifest(NativePost post){
        if(ArchivedSplitManifest(post) is {} archived)return archived;
        if(!MigrationTable("native_part_manifest"))return null;
        using var query=Cmd("""
            SELECT episodes,parts FROM native_part_manifest
            WHERE uid=$0 AND season=$1 AND head=$2 AND digest=$3
            """,post.Uid,post.Collection,post.Episode,post.Sha256);
        using var row=query.ExecuteReader();
        if(!row.Read())return null;
        try{
            if(JsonSerializer.Deserialize<int[]>(row.GetString(0)) is not [var only]||only!=post.Episode)return "";
            return row.GetString(1);
        }catch(JsonException){return "";}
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
        if(Path.GetDirectoryName(parent)!=NativeReviewMedia.OutputFolder(row.Uid)&&
           (!PartFolder(parent,row.Uid,row.Aid,row.Episode,row.Collection)||parts.Where((p,i)=>p==null||p.Number!=i+1||
              p.File!=Path.Combine(parent,$"P{i+1:D3}.mp4")).Any())||
           parts.Any(p=>Path.GetDirectoryName(p.File)!=parent||!File.Exists(p.File)))
            throw new InvalidDataException("分 P 成片目录已变化或有文件缺失。");
        return parts;
    }
    internal void SavePartRevision(NativeReview row,CutResult file,string sourceHash,EpisodePart[] parts)=>Atomic(()=>{
        if(row.Split==null||row.Action!=NativeReview.ReplacedAction||row.Output.Length!=0||
            !NativeReviews(row.Uid).Contains(row)||!NativePosts(row.Uid).Any(p=>p.Aid==row.Aid&&p.Episode==row.Episode&&p.Collection==row.Collection)||
            row.Input?.Digest!=sourceHash||row.Input.File!=file.Source||
            row.Reviewed is {} approved&&(approved.Hash!=sourceHash||approved.File!=file.Source||
                !NativePosts(row.Uid).Any(p=>approved.Binds(row,p))||!RevisionPreparationCurrent(row))||
            row.SeriesRound!=null&&!CanRenderSeriesRevision(row))throw new InvalidDataException("分 P 原片或回执有变化。");
        var caption=ProgrammeAdGuard.ScreenCaption(sourceHash);
        if(ProgrammeAdGuard.NoSubtitles(caption))
            throw new InvalidDataException("明确没有中文字幕的原片不能关联分 P。");
        var saved=row with{Output=file.Output,Digest=file.Sha256,PartList=JsonSerializer.Serialize(parts),
            SplitCaption=caption,
            Input=new(file.Source!,file.SourceWidth,file.SourceHeight,sourceHash)};
        _=ReviewParts(saved);
        string destination=Path.GetDirectoryName(saved.Output)!;
        if(Path.GetDirectoryName(destination)!=NativeReviewMedia.OutputFolder(row.Uid)){
            var loc=PartDestination(row.Uid,row.Collection,row.Episode,row.SeriesRound==null&&!row.SeriesChoice);
            if(!StoredParts(loc).Any(s=>s.Entry.Folder==destination&&s.Entry.Hash==sourceHash&&
                s.Entry.Source==file.Source&&s.Entry.Parts==saved.PartList&&s.Entry.Recipe==row.Split&&s.Approval==""))
                throw new InvalidDataException("正式分 P 的原片、配方或登记清单已变更。");
        }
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
