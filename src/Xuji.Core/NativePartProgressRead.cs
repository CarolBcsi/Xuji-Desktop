using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Xuji.Core;

// Local merge observations only. No paths, titles, media IDs, digests or
// upload credentials can leave the projection. A P has no submission status.
internal sealed record NativePartProgressRow(int Number,string State,DateTimeOffset? Started,DateTimeOffset? Merged);
internal sealed record NativePartProgressRead(int Total,int MergedCount,int PendingCount,string Checkpoint,
    DateTimeOffset? Expires,DateTimeOffset? RecheckAt,NativePartProgressRow[] Parts);

public sealed partial class Store {
    internal void TagPartReceipts(long uid,NativeReceiptView[] views)=>TagPartReceipts(db,uid,views,CancellationToken.None);
    internal static void TagPartReceipts(SqliteConnection source,long uid,NativeReceiptView[] views,CancellationToken ct){
        for(int i=0;i<views.Length;i++)
            if(views[i].HasPartManifest!=null)views[i]=views[i] with{HasPartManifest=null};
        if(uid<=0||views.Length==0)return;
        // The account view already has its receipt rows. Read just the
        // corresponding manifest keys, never part paths or upload material.
        var present=new HashSet<NativePost>();
        try{
            ct.ThrowIfCancellationRequested();
            using var exists=PartReadQuery(source,"SELECT 1 FROM sqlite_master WHERE type='table' AND name='native_part_manifest'");
            if(exists.ExecuteScalar()!=null){
                using var query=PartReadQuery(source,"""
                    SELECT p.season,p.ep,p.title,p.digest,p.aid,p.bvid,p.stage,p.updated
                    FROM native_part_manifest m JOIN native_posts p ON p.uid=m.uid AND p.season=m.season
                        AND p.ep=m.head AND p.digest=m.digest
                    WHERE m.uid=$0
                    """,uid);
                using var reader=query.ExecuteReader();
                while(reader.Read()){
                    ct.ThrowIfCancellationRequested();
                    if(reader[7] is not string stamp||!ParseReceiptTime(stamp,out var updated)||updated==default||
                       reader[3] is not string digest||!ValidRevisionDigest(digest))continue;
                    present.Add(new(uid,reader.GetInt64(0),reader.GetInt32(1),reader.GetString(2),digest,
                        reader.GetInt64(4),reader.GetString(5),reader.GetString(6),updated));
                }
            }
        }catch(Exception ex)when(ex is SqliteException or InvalidCastException or OverflowException){
            // Failure in an optional filter must not hide submission receipts.
            return;
        }
        for(int i=0;i<views.Length;i++)
            if(views[i] is {LocalReceipt:{} post} row&&post.Uid==uid)
                views[i]=row with{HasPartManifest=present.Contains(post)};
    }
    internal NativePartProgressRead? ReadPartProgress(NativePost post)=>
        ReadPartProgressPage([post]).GetValueOrDefault(post);

    // A selection preview can run while the dispatcher owns a separate MCP
    // page. Never borrow its connection or initialize a missing database.
    internal static NativePartProgressRead? PreviewPartProgress(string database,NativePost post,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        string path=Path.GetFullPath(database);
        MediaEngine.RejectLinks(path);
        void Verify(){
            ct.ThrowIfCancellationRequested();
            if(Faults.ContainsKey(path)||Path.Exists(path+HoldSuffix))throw new IOException("本机回执暂不可读。");
        }
        Verify();
        using var read=new SqliteConnection(new SqliteConnectionStringBuilder{
            DataSource=path,Mode=SqliteOpenMode.ReadOnly,Pooling=false,Cache=SqliteCacheMode.Private,DefaultTimeout=1
        }.ToString());
        read.Open();
        using var interrupt=ct.Register(()=>SQLitePCL.raw.sqlite3_interrupt(read.Handle!));
        Verify();
        Raw(read,"PRAGMA trusted_schema=OFF");
        Raw(read,"PRAGMA query_only=ON");
        var result=PartProgressPage(read,[post],ct).GetValueOrDefault(post);
        Verify();
        return result;
    }
    internal IReadOnlyDictionary<NativePost,NativePartProgressRead> ReadPartProgressPage(IReadOnlyList<NativePost> page)=>
        PartProgressPage(db,page,CancellationToken.None);
    static SqliteCommand PartReadQuery(SqliteConnection source,string sql,params object[] values){
        var query=source.CreateCommand();
        query.CommandText=sql;
        for(int i=0;i<values.Length;i++)query.Parameters.AddWithValue("$"+i,values[i]);
        return query;
    }
    static IReadOnlyDictionary<NativePost,NativePartProgressRead> PartProgressPage(SqliteConnection source,
        IReadOnlyList<NativePost> page,CancellationToken ct){
        ArgumentNullException.ThrowIfNull(page);
        if(page.Count>50)throw new ArgumentException("分 P 进度每页最多 50 条。",nameof(page));
        if(page.Count==0)return new Dictionary<NativePost,NativePartProgressRead>();
        long uid=page[0].Uid;
        if(page.Any(p=>p.Uid!=uid))throw new ArgumentException("每页只能读取同一账号的回执。",nameof(page));
        var result=new Dictionary<NativePost,NativePartProgressRead>();
        if(uid<=0)return result;
        void Read(){
            var tables=new HashSet<string>(StringComparer.Ordinal);
            ct.ThrowIfCancellationRequested();
            using(var query=PartReadQuery(source,"""
                SELECT name FROM sqlite_master WHERE type='table' AND name IN (
                  'native_posts','native_part_manifest','native_part_transfers','native_part_checkpoint',
                  'native_part_refusal','native_held_episode_split','native_series_part_claim','native_series_split_policy',
                  'native_episode_posting_mode','native_part_receipt_origin')
                """))
            using(var rows=query.ExecuteReader())while(rows.Read())tables.Add(rows.GetString(0));
            if(!tables.Contains("native_posts")||!tables.Contains("native_part_manifest"))return;
            var now=DateTimeOffset.UtcNow;
            var posts=page.Where(p=>p.Collection>0&&p.Episode is >0 and <=99999&&p.Updated!=default&&p.Updated<=now&&
                ValidRevisionDigest(p.Sha256)&&!string.IsNullOrWhiteSpace(p.Title)&&
                (p.Stage is "传输中" or "未提交，待复核" or "提交待核"?
                    p.Aid==0&&p.Bvid=="":p.Aid>0&&p.Bvid is {Length:12}&&p.Bvid.StartsWith("BV",StringComparison.Ordinal)&&
                    p.Bvid.All(char.IsAsciiLetterOrDigit))).Distinct().ToArray();
            if(posts.Length==0)return;
            var projections=ReadPartManifests(source,posts,tables,now,ct);
            if(tables.Contains("native_part_transfers"))
                ReadPartMerges(source,projections.Where(p=>p.Claimed!=null).ToArray(),now,ct);
            ct.ThrowIfCancellationRequested();
            foreach(var p in projections)result[p.Post]=p.Project(now);
        }
        // The MCP account reader already holds a snapshot. A standalone
        // selection also needs consistent manifests, claim pointers and merges.
        if(SQLitePCL.raw.sqlite3_get_autocommit(source.Handle!)!=0){
            Raw(source,"BEGIN");
            try{Read();}
            finally{Raw(source,"ROLLBACK");}
        }else Read();
        return result;
    }

    // Read only the fields needed to associate a journal with the exact
    // ordered manifest. EpisodePart also contains local paths and labels.
    sealed record PartIdentity(int Number,string Sha256,long UploadedCid=0);
    static PartIdentity[]? ReadPartIdentities(NativePost post,string episodes,string manifest){
        try{
            var scope=JsonSerializer.Deserialize<int[]>(episodes);
            var parts=JsonSerializer.Deserialize<PartIdentity[]>(manifest);
            if(scope is not {Length:>0 and <=10000}||scope[0]!=post.Episode||
               scope.Any(ep=>ep is <1 or >99999)||scope.Distinct().Count()!=scope.Length||
               parts is not {Length:>=2 and <=10000}||scope.Length>1&&parts.Length!=scope.Length||
               parts.Where((p,i)=>p==null||p.Number!=i+1||!ValidRevisionDigest(p.Sha256)).Any()||
               parts[0].Sha256!=post.Sha256||parts.DistinctBy(p=>p.Sha256,StringComparer.OrdinalIgnoreCase).Count()!=parts.Length)
                return null;
            // RecordPartCids and SaveEditedPartManifest bind every CID in
            // one transaction. A mixed or duplicate sequence proves nothing.
            if(parts.Any(p=>p.UploadedCid!=0)&&(parts.Any(p=>p.UploadedCid is <=0 or >9007199254740991)||
               parts.DistinctBy(p=>p.UploadedCid).Count()!=parts.Length))return null;
            return parts;
        }catch(JsonException){return null;}
    }

    // One bounded lookup per page. Only a currently matching native_posts
    // row can supply a manifest. A stale selection must not see a later claim.
    static List<PartProjection> ReadPartManifests(SqliteConnection source,NativePost[] posts,HashSet<string> tables,
        DateTimeOffset now,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        bool checkpoint=tables.Contains("native_part_checkpoint");
        bool refusal=tables.Contains("native_part_refusal");
        bool link=tables.Contains("native_part_receipt_origin");
        string single=tables.Contains("native_held_episode_split")?"""
            EXISTS (SELECT 1 FROM native_held_episode_split h WHERE h.uid=p.uid AND h.season=p.season
                    AND h.ep=p.ep AND h.claimed=p.digest AND h.record!='')
            """:"0";
        bool episode=tables.Contains("native_episode_posting_mode");
        string series=tables.Contains("native_series_part_claim")&&tables.Contains("native_series_split_policy")?$"""
            EXISTS (SELECT 1 FROM native_series_part_claim s JOIN native_series_split_policy b
                    ON b.uid=s.uid AND b.season=s.season AND b.enabled=1 AND b.token=s.token
                    WHERE s.uid=p.uid AND s.season=p.season AND s.ep=p.ep AND s.digest=p.digest
                      {(episode?"AND NOT EXISTS (SELECT 1 FROM native_episode_posting_mode e WHERE e.uid=s.uid AND e.season=s.season AND e.ep=s.ep AND e.enabled=1)":"")}
                      AND s.origin=m.original AND length(s.origin)=64)
            """:"0";
        if(episode&&tables.Contains("native_series_part_claim"))series+="""
             OR EXISTS (SELECT 1 FROM native_series_part_claim s JOIN native_episode_posting_mode b
                    ON b.uid=s.uid AND b.season=s.season AND b.ep=s.ep AND b.enabled=1 AND b.token=s.token
                    WHERE s.uid=p.uid AND s.season=p.season AND s.ep=p.ep AND s.digest=p.digest
                      AND s.origin=m.original AND length(s.origin)=64)
            """;
        string checkpointJoin=checkpoint?"""
            LEFT JOIN native_part_checkpoint c ON c.uid=p.uid AND c.season=p.season AND c.ep=p.ep AND
                ((p.stage='传输中' AND c.slot='held' AND c.origin=p.updated) OR
                 (p.stage='未提交，待复核' AND c.slot='pending:'||p.updated))
            """:"";
        string refusalJoin=refusal?"""
            LEFT JOIN native_part_refusal r ON r.uid=p.uid AND r.season=p.season AND r.ep=p.ep
                AND r.digest=p.digest AND p.stage='未提交，待复核'
            """:"";
        string values=string.Join(",",posts.Select((_,i)=>$"({i},${2*i+1},${2*i+2})"));
        object[] args=[posts[0].Uid,..posts.SelectMany(p=>new object[]{p.Collection,p.Episode})];
        using var query=PartReadQuery(source,$"""
            SELECT w.column1,p.title,p.digest,p.aid,p.bvid,p.stage,p.updated,m.episodes,m.parts,
                {(checkpoint?"c.origin,c.expires,typeof(c.data)='blob' AND length(c.data)>0":"NULL,NULL,0")},
                {single} OR {series}, {(refusal?"r.observed,r.due":"NULL,NULL")}, {(link?InterruptedOriginValue:"NULL")}
            FROM (VALUES {values}) w
            JOIN native_posts p ON p.uid=$0 AND p.season=w.column2 AND p.ep=w.column3
            JOIN native_part_manifest m ON m.uid=p.uid AND m.season=p.season AND m.head=p.ep AND m.digest=p.digest
            {checkpointJoin}
            {refusalJoin}
            {(link?InterruptedOriginJoin:"")}
            WHERE length(m.episodes)<=100000 AND length(m.parts)<=16777216
            """,args);
        using var rows=query.ExecuteReader();
        var result=new List<PartProjection>();
        while(rows.Read()){
            ct.ThrowIfCancellationRequested();
            var post=posts[rows.GetInt32(0)];
            if(rows.GetString(1)!=post.Title||rows.GetString(2)!=post.Sha256||rows.GetInt64(3)!=post.Aid||
               rows.GetString(4)!=post.Bvid||rows.GetString(5)!=post.Stage||rows.GetString(6)!=post.Updated.ToString("O")||
               ReadPartIdentities(post,rows.GetString(7),rows.GetString(8)) is not {} parts)continue;
            var projection=new PartProjection(post,parts);
            string? ticketOrigin=rows[9] as string;
            string? origin=rows[15] as string??ticketOrigin;
            if(origin!=null)projection.RecheckAt=InterruptedRefusal(post,origin,rows[13],rows[14],now);
            if(parts[0].UploadedCid==0||post.Stage=="未提交，待复核"){
                if(post.Stage=="传输中")projection.Claimed=post.Updated.ToString("O");
                if(origin!=null&&ParseReceiptTime(origin,out var claimed)&&claimed!=default&&
                   claimed<=post.Updated&&claimed<=now){
                    projection.Claimed=origin;
                    projection.Checkpoint=origin==ticketOrigin;
                    // SaveMergedPrefix starts a fixed two-hour window. A
                    // restored claim never renews that original deadline.
                    if(projection.Checkpoint&&rows[10] is long expires&&expires>0&&expires<=now.AddHours(2).UtcTicks&&
                       rows.GetBoolean(11)&&rows.GetBoolean(12))
                        projection.Expires=new DateTimeOffset(expires,TimeSpan.Zero);
                }
            }
            result.Add(projection);
        }
        return result;
    }

    // An interruption changes native_posts.updated. Only the receipt binding
    // or its exact legacy pending slot can identify the original claim.
    static void ReadPartMerges(SqliteConnection source,PartProjection[] page,DateTimeOffset now,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        if(page.Length==0)return;
        string values=string.Join(",",page.Select((_,i)=>$"({i},${3*i+1},${3*i+2},${3*i+3})"));
        object[] args=[page[0].Post.Uid,..page.SelectMany(p=>new object[]{p.Post.Collection,p.Post.Episode,p.Claimed!})];
        using var query=PartReadQuery(source,$"""
            SELECT w.column1,t.head_digest,t.part,t.digest,t.cid,t.media_hash,t.started,t.merged
            FROM (VALUES {values}) w JOIN native_part_transfers t
              ON t.uid=$0 AND t.season=w.column2 AND t.ep=w.column3 AND t.claimed=w.column4
            ORDER BY w.column1,t.part
            """,args);
        using var rows=query.ExecuteReader();
        while(rows.Read()){
            ct.ThrowIfCancellationRequested();
            page[rows.GetInt32(0)].Observe(rows,now);
        }
    }

    sealed class PartProjection(NativePost post,PartIdentity[] parts){
        internal NativePost Post=>post;
        internal string? Claimed;
        internal bool Checkpoint;
        internal DateTimeOffset? Expires,RecheckAt;
        readonly List<NativePartProgressRow> journal=[];
        readonly HashSet<long> cids=[];
        readonly HashSet<string> media=new(StringComparer.OrdinalIgnoreCase);
        bool invalid;
        internal void Observe(SqliteDataReader row,DateTimeOffset now){
            if(invalid)return;
            int i=journal.Count;
            if(i>=parts.Length||row[1] is not string head||head!=post.Sha256||row[2] is not long number||number!=i+1||
               row[3] is not string digest||digest!=parts[i].Sha256||row[4] is not long cid||cid is <=0 or >9007199254740991||
               parts[i].UploadedCid>0&&parts[i].UploadedCid!=cid||
               !cids.Add(cid)||row[5] is not string hash||!ValidRevisionDigest(hash)||!media.Add(hash)||
               row[6] is not string stamp||!ParseReceiptTime(stamp,out var start)||start==default||start>now||
               post.Stage=="未提交，待复核"&&start>post.Updated||
               i>0&&(journal[^1].Merged==null||journal[^1].Merged>start)){
                invalid=true;return;
            }
            if(row.IsDBNull(7))journal.Add(new(i+1,"mergePending",start,null));
            else if(row[7] is string saved&&ParseReceiptTime(saved,out var merged)&&merged>=start&&merged<=now&&
                    (post.Stage!="未提交，待复核"||merged<=post.Updated))
                journal.Add(new(i+1,"merged",start,merged));
            else invalid=true;
        }
        internal NativePartProgressRead Project(DateTimeOffset now){
            if(invalid)journal.Clear();
            bool complete=parts[0].UploadedCid>0;
            int pending=journal.Count>0&&journal[^1].Merged==null?1:0;
            int count=complete?parts.Length:journal.Count-pending;
            var rows=new NativePartProgressRow[parts.Length];
            for(int i=0;i<rows.Length;i++)
                rows[i]=i<journal.Count?journal[i]:new(i+1,complete?"merged":"unknown",null,null);
            // A checkpoint marker is not proof of a usable ticket. In
            // particular a later, unconfirmed merge prevents prefix reuse.
            string status=!Checkpoint||count==parts.Length&&post.Stage!="未提交，待复核"?"none":
                complete&&journal.Count!=parts.Length?"unverified":
                Expires==null||pending!=0||count==0?"unverified":Expires<=now?"expired":"pending";
            return new(parts.Length,count,pending,status,status=="pending"?Expires:null,RecheckAt,rows);
        }
    }
}
