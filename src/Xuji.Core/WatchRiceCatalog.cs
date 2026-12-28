namespace Xuji.Core;

public sealed partial class Store {
    const string RicePlayer="next.xifanacg.com";
    const string RiceCatalog="api.xifanacg.com";

    // The shipped adapter calls a single public search RPC. Accept only the
    // unchanged header pair already built by that adapter for this endpoint.
    // Never copy a browser token to another host or log header values.
    internal static bool BuiltInPublicSearch(HttpRequestMessage request){
        if(request.Method!=HttpMethod.Post||
           request.RequestUri?.AbsoluteUri!="https://api.xifanacg.com/rest/v1/rpc/search_animes"||
           AnimeFlowProfiles.OfflineLayout("xfdmnext") is not {} profile)return false;
        var headers=AnimeFlowProfiles.SearchHeaders(profile);
        foreach(var name in new[]{"Authorization","apikey"}){
            var expected=headers.SingleOrDefault(h=>string.Equals(h.Key,name,StringComparison.OrdinalIgnoreCase)).Value;
            if(string.IsNullOrEmpty(expected)||!request.Headers.NonValidated.TryGetValues(name,out var values)||
               values.ToArray() is not [var actual]||!string.Equals(actual,expected,StringComparison.Ordinal))return false;
        }
        return true;
    }

    // A player hold is never an API success or a licence to retry playback.
    // A separate check can restore ONLY public metadata on the fixed API.
    void PrepareRiceCatalog(long now){
        using var q=Cmd("SELECT since FROM online_watch_hold WHERE host=$0",RicePlayer);
        if(q.ExecuteScalar() is not long since||since<=0||since>now)return;
        using var stage=Cmd("SELECT 1 FROM online_watch_rice_catalog WHERE since=$0",since);
        if(stage.ExecuteScalar()!=null||ReadCatalogPermit(RicePlayer,since,0)!=null||
           OnlineWatchHolds().Any(h=>h!=RicePlayer&&h!=RiceCatalog&&WatchHostPaused([h],RicePlayer)))return;
        using var reason=Cmd("""
            SELECT detail FROM events WHERE kind='ONLINE_WATCH_HOLD' AND detail LIKE $0
             AND unixepoch(at) BETWEEN $1 AND $1+59 ORDER BY id DESC LIMIT 1
            """,RicePlayer+" · %",since);
        if(reason.ExecuteScalar() is not string label||label is not
            (RicePlayer+" · HTTP 403" or RicePlayer+" · HTTP 456" or
             RicePlayer+" · 站点要求验证" or RicePlayer+" · 站点要求滑块验证"))return;
        try{
            var provider=ReviewProvider(RiceCatalog);
            if(provider.Id!=RiceFlowId||!PrimaryDownloadProvider(provider))return;
            _=ReviewTarget(provider);
        }catch(Exception e)when(BatchSiteFailure(e)){return;}
        Exec("INSERT OR REPLACE INTO online_watch_rice_catalog VALUES(1,$0,0)",since);
        ExtendWatchProbe(RicePlayer,since,since+3601);
        GrantCatalogPermit(RicePlayer,since,RiceFlowId,true,0);
    }

    bool RiceCatalogVerified(){
        if(!MigrationTable("online_watch_rice_catalog"))return false;
        using var q=Cmd("""
            SELECT 1 FROM online_watch_rice_catalog c JOIN online_watch_hold h ON c.since=h.since
            WHERE h.host=$0 AND c.verified=1
            """,RicePlayer);
        return q.ExecuteScalar()!=null;
    }
    internal string[] MetadataHolds(){
        var held=OnlineWatchHolds();
        return held.Contains(RicePlayer)&&RiceCatalogVerified()?held.Where(h=>h!=RicePlayer).ToArray():held;
    }
    bool MetadataPaused(SourceProvider provider)=>WatchCatalogHost(provider) is {} host&&
        WatchHostPaused(host==RiceCatalog?MetadataHolds():OnlineWatchHolds(),host);
    // If both sides are paused, only the API permit may send. Its response
    // can also establish metadata availability for the player-side gate when
    // both independent permits are current AND both deadlines have passed.
    WatchCatalogPermit? DueRiceMetadata(long generation){
        using var q=Cmd("""
            SELECT p.since,c.version FROM online_watch_rice_catalog r
            JOIN online_watch_hold h ON h.since=r.since
            JOIN online_watch_probe p ON p.host=h.host AND p.since=h.since
            JOIN online_watch_public_review c ON c.host=h.host AND c.since=h.since
            WHERE h.host=$0 AND c.provider=$1 AND c.reserved=0 AND r.verified=0
                AND p.due>=p.since+3600 AND p.due<=$2
            """,RicePlayer,RiceFlowId,DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        using var read=q.ExecuteReader();
        return read.Read()&&read.GetInt64(0)>0&&Guid.TryParseExact(read.GetString(1),"N",out _)
            ?new(RiceFlowId,RicePlayer,read.GetInt64(0),read.GetString(1),generation,true):null;
    }
    bool ConflictingReviewHold(string host){
        var held=host==RiceCatalog?MetadataHolds():OnlineWatchHolds();
        return held.Any(h=>h!=host&&WatchHostPaused([h],host)&&
            !(host==RiceCatalog&&h==RicePlayer&&DueRiceMetadata(0)!=null));
    }
    void ConfirmRiceMetadata(long since){
        using var verify=Cmd("""
            UPDATE online_watch_rice_catalog SET verified=1
            WHERE verified=0 AND since=$0
            """,since);
        if(verify.ExecuteNonQuery()!=1)throw new InvalidOperationException("目录复核记录已变化，保留暂停。");
        CancelCatalogRecovery(RicePlayer);
        Exec("DELETE FROM online_watch_probe WHERE host=$0 AND since=(SELECT since FROM online_watch_rice_catalog WHERE id=1)",RicePlayer);
        Event("ONLINE_WATCH_CATALOG_ONLY","稀饭公开目录已核实，播放站点仍暂停");
    }
}
