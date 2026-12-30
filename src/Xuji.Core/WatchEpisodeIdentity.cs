using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Xuji.Core;

public sealed partial class Store {
    sealed class EpisodeConflict(string reason):InvalidOperationException(reason);

    // A repeated URL is only a hint. Skip it on the first pass, then allow
    // a fresh download when the short lease expires. Only byte identity can
    // reject a file. Never persist the URI, headers or playback page.
    internal static string? WatchDirectStamp(PlayMedia? media)=>
        media is {Method:"GET",Body:null}&&
        !media.Url.AbsolutePath.EndsWith(".m3u8",StringComparison.OrdinalIgnoreCase)
            ?Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(media.Url.AbsoluteUri))):null;

    static bool PriorStamp(WatchReceipt saved,string stamp,string? root){
        if(saved.MediaStamp!=null)return saved.MediaStamp==stamp;
        if(root==null)return false;
        // Receipts written before the stamp field have a proof remaining
        // after the last successful move. Never search arbitrary paths.
        var r=saved.Route;
        var file=Path.Combine(root,"watch-downloads",$"BGM{saved.Subject}-S{r.Season}-E{r.Episode}",
            "direct",stamp,"source.sha256");
        try{
            if(!File.Exists(file))return false;
            MediaEngine.RejectLinks(file);
            using var proof=File.OpenRead(file);
            if(proof.Length!=64)return false;
            Span<byte> bytes=stackalloc byte[64];
            proof.ReadExactly(bytes);
            return Encoding.ASCII.GetString(bytes)==saved.Digest;
        }catch(Exception e)when(e is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException){
            return false;
        }
    }

    void CheckWatchAddress(SourceRoute route,int subject,string line,PlayMedia media,CancellationToken ct){
        if(WatchDirectStamp(media) is not {} stamp||subject<=0||!MigrationTable("watch_play"))return;
        if(MigrationTable("watch_media_retry")){
            using var prior=Cmd("SELECT 1 FROM watch_media_retry WHERE fingerprint=$0",AddressPrefix+MissingMediaKey(route,line,media));
            if(prior.ExecuteScalar()!=null)return;
        }
        string? root=MainLibrary&&MediaLibraryPaths.Enabled?Path.Combine(MediaLibraryPaths.Read().Download,".序集工作区"):null;
        int conflict=0;
        using(var q=Cmd("SELECT episode,receipt FROM watch_play WHERE show=$0 AND season=$1 AND episode<>$2 ORDER BY episode",
            route.Show,route.Season,route.Episode))
        using(var rows=q.ExecuteReader()){
            while(rows.Read()){
                ct.ThrowIfCancellationRequested();
                int ep=rows.GetInt32(0);
                try{
                    if(ep<=0||JsonSerializer.Deserialize<WatchReceipt>(rows.GetString(1),WatchJson) is not {} saved||
                       !MatchesWatch(saved,route.Show,route.Season,ep,subject)||saved.Route.Source!=route.Source||
                       media.RangedMp4Bytes is {} size&&saved.Size!=size||!PriorStamp(saved,stamp,root))continue;
                }catch(JsonException){continue;}
                conflict=ep;
                break;
            }
        }
        if(conflict==0)return;
        RememberMediaRetry(route,line,media,DateTimeOffset.UtcNow,AddressPrefix);
        throw new EpisodeConflict($"直链与第 {conflict} 话相同，优先核对其他地址。");
    }

    internal string? WatchDigestIssue(SourceRoute route,string digest,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        if(digest is not {Length:64}||!digest.All(char.IsAsciiHexDigit))throw new InvalidDataException("原片指纹不完整。");
        string Detail(string show,int season,int ep){
            var other=show==route.Show&&season==route.Season&&ep>0?$"第 {ep} 话":"其他剧集";
            return $"原片与{other}的文件内容相同，已拦下本集，继续核对其他地址。";
        }
        if(MigrationTable("local_intake")){
            using var cmd=Cmd("""
                SELECT show_id,season,episode FROM local_intake WHERE digest=$0 COLLATE NOCASE
                AND (show_id,season,episode)<>($1,$2,$3) ORDER BY (show_id=$1 AND season=$2) DESC,episode LIMIT 1
                """,digest,route.Show,route.Season,route.Episode);
            using var record=cmd.ExecuteReader();
            if(record.Read())return Detail(record.GetString(0),record.GetInt32(1),record.GetInt32(2));
        }
        if(!MigrationTable("watch_play"))return null;
        using var q=Cmd("""
            SELECT show,season,episode,receipt FROM watch_play WHERE instr(upper(receipt),$0)>0
            AND (show,season,episode)<>($1,$2,$3) ORDER BY (show=$1 AND season=$2) DESC,episode
            """,digest.ToUpperInvariant(),route.Show,route.Season,route.Episode);
        using var rows=q.ExecuteReader();
        while(rows.Read()){
            ct.ThrowIfCancellationRequested();
            try{
                if(JsonSerializer.Deserialize<WatchReceipt>(rows.GetString(3),WatchJson) is {} other&&
                   string.Equals(other.Digest,digest,StringComparison.OrdinalIgnoreCase))
                    return Detail(rows.GetString(0),rows.GetInt32(1),rows.GetInt32(2));
            }catch(JsonException){
                throw new InvalidDataException("同指纹的下载记录不完整，已保留文件，等待核对。");
            }
        }
        return null;
    }

    void CheckWatchDigest(SourceRoute route,string digest,CancellationToken ct,PlayMedia? media=null,string? line=null){
        if(WatchDigestIssue(route,digest,ct) is not {} reason)return;
        if(media!=null&&line!=null)RememberMediaRetry(route,line,media,DateTimeOffset.UtcNow,DuplicatePrefix);
        throw new EpisodeConflict(reason);
    }
}
