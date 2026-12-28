using System.Net;
using System.Security.Cryptography;
using System.Text.Json;

namespace Xuji.Core;

public sealed partial class Store {
    // A missing object is not a host ban. Keep the target and URL identity opaque.
    // Ignore expiring signatures, but retain query selectors that can distinguish
    // mirrors at one endpoint. Never store the request, manifest, cookie or URL.
    static string MissingMediaKey(SourceRoute route,string line,PlayMedia media){
        var url=media.Url;
        var selectors=url.Query.TrimStart('?').Split('&',StringSplitOptions.RemoveEmptyEntries)
            .Where(item=>Uri.UnescapeDataString(item.Split('=',2)[0]).ToLowerInvariant() is not
                ("sig" or "sign" or "signature" or "expires" or "expire" or "expiry" or "deadline" or
                 "auth" or "auth_key" or "token" or "access_token" or "ts" or "timestamp" or
                 "x-amz-date" or "x-amz-expires" or "x-amz-signature" or "x-amz-security-token"))
            .ToArray();
        var key=new{route.Show,route.Season,route.Episode,route.Original,route.Source,route.Title,
            line,media.Method,path=url.GetLeftPart(UriPartial.Path),selectors};
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(key)));
    }

    internal static bool MissingWatchMedia(Exception error){
        if(WatchHold(error))return false;
        for(Exception? e=error;e!=null;e=e.InnerException){
            if(e is HttpRequestException {StatusCode:{} status})return status==HttpStatusCode.NotFound;
            if(e is InvalidDataException {Message:"媒体返回 HTTP 404，已停止接收。"})return true;
        }
        return false;
    }

    const string ForeignMediaPrefix="non-zh:";
    internal bool WatchMediaCooling(SourceRoute route,string line,PlayMedia media,DateTimeOffset now)=>
        WatchMediaCoolingReason(route,line,media,now)!=null;
    internal string? WatchMediaCoolingReason(SourceRoute route,string line,PlayMedia media,DateTimeOffset now){
        if(!MigrationTable("watch_media_retry"))return null;
        string key=MissingMediaKey(route,line,media);
        using var cmd=Cmd("""
            SELECT fingerprint FROM watch_media_retry WHERE fingerprint IN ($0,$1) AND due>$2
            ORDER BY (fingerprint=$1) DESC LIMIT 1
            """,key,ForeignMediaPrefix+key,now.UtcTicks);
        return cmd.ExecuteScalar() is string active?active==key?"该地址此前返回 HTTP 404":"本集该地址的实片对白字幕为非中文":null;
    }

    internal void RememberMissingMedia(SourceRoute route,string line,PlayMedia media,DateTimeOffset now)=>
        RememberMediaRetry(route,line,media,now,false);
    internal void RememberNonChineseMedia(SourceRoute route,string line,PlayMedia media,Exception error,DateTimeOffset now){
        // Only the completed, pinned inspection can reject a candidate. No
        // message matching, no host cooldown and no provider/line block.
        if(error is not InvalidDataException||error.Data["AdReport"] is not ProgrammeAdReport {
            State:ProgrammeAdState.NoEvidence,Caption:"非中文",Samples:>0,Hits:{Length:0}})return;
        RememberMediaRetry(route,line,media,now,true);
    }
    void RememberMediaRetry(SourceRoute route,string line,PlayMedia media,DateTimeOffset now,bool foreign){
        string key=(foreign?ForeignMediaPrefix:"")+MissingMediaKey(route,line,media);
        Atomic(()=>{
            Exec("CREATE TABLE IF NOT EXISTS watch_media_retry(fingerprint TEXT PRIMARY KEY,failures INTEGER NOT NULL,last INTEGER NOT NULL,due INTEGER NOT NULL) WITHOUT ROWID");
            Exec("DELETE FROM watch_media_retry WHERE last<$0",now.AddDays(-7).UtcTicks);
            using var cmd=Cmd("SELECT failures FROM watch_media_retry WHERE fingerprint=$0",key);
            int failures=Math.Min(4,Convert.ToInt32(cmd.ExecuteScalar())+1);
            int hours=failures switch{1=>1,2=>4,3=>12,_=>24};
            using var update=Cmd("""
                INSERT INTO watch_media_retry VALUES($0,$1,$2,$3)
                ON CONFLICT(fingerprint) DO UPDATE SET failures=excluded.failures,last=excluded.last,due=excluded.due
                WHERE watch_media_retry.due<=excluded.last
                """,key,failures,now.UtcTicks,now.AddHours(hours).UtcTicks);
            if(update.ExecuteNonQuery()>0)
                Event(foreign?"WATCH_MEDIA_NON_CHINESE":"WATCH_MEDIA_404",
                    $"{route.Provider} · S{route.Season} E{route.Episode} · {(foreign?"实片对白字幕为非中文":"HTTP 404")}，仅该媒体地址退避 {hours} 小时，继续其他地址。");
            Exec("DELETE FROM watch_media_retry WHERE fingerprint IN (SELECT fingerprint FROM watch_media_retry ORDER BY last DESC LIMIT -1 OFFSET 2048)");
            return true;
        });
    }

    bool WatchMediaHeld(PlayMedia media){
        var holds=OnlineWatchHolds();
        return WatchHostPaused(holds,media.Url.IdnHost)||media.Page!=null&&WatchHostPaused(holds,media.Page.IdnHost);
    }
}
