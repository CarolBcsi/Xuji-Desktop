namespace Xuji.Core;

public sealed partial class Store {
    public const string AdaptedOrderLabel="番薯 → 稀饭 → AniCh → 其余适配来源";

    // Opt-in is independent from the download switches. The ledger deliberately
    // remembers even disabled sources. Scheduled sync can add an adapter once,
    // never re-enable it after the user has switched it off.
    public bool SourcePoolActive(){
        if(!MigrationTable("source_pool"))return false;
        using var q=Cmd("SELECT active FROM source_pool WHERE id=1");
        return q.ExecuteScalar() is long value&&value==1;
    }
    static bool TrustedPoolSource(SourceProvider p){
        if(p.Id=="FSDM")return p.Family=="原站";
        if(p.Id=="AniCh")return p.Family=="AniCh";
        if(p.Id==MikanId)return p.Family=="Animeko"&&p.Name==MikanName;
        if(p.IsAnimekoRule)
            return p.Subscription is {Ready:true} rule&&rule.Id==p.Id&&rule.SearchUrl("测试") is {} search&&
                AnimekoRule.Allowed(search,rule.Host)&&rule is {Type:"web-selector",Version:2} or {Type:"json-api" or "rss",Version:1};
        return p.Family=="AnimeFlow"&&p.Profile!=null&&p.Id==FlowId(p.Name)&&
            p.Profile==AnimeFlowProfiles.OfflineLayout(p.Name)&&p.AnimeFlowAdapter is
            {AutoReceive:true,Origin:"shared" or "directory" or "application"};
    }
    internal HashSet<string> SourcePoolCandidates(IReadOnlyList<SourceProvider> providers){
        // An explicitly imported profile is not a shipped adapter even when its
        // labels are identical. Do not infer trust from a source's display name.
        var candidates=providers.Where(TrustedPoolSource).Select(p=>p.Id).ToHashSet(StringComparer.Ordinal);
        using var q=Cmd("SELECT id FROM source_list WHERE profile<>''");
        using var rows=q.ExecuteReader();
        while(rows.Read())candidates.Remove(rows.GetString(0));
        return candidates;
    }
    static SourceProvider[] PoolPriority(SourceProvider[] rows)=>rows.OrderBy(p=>
        p.Id=="FSDM"?0:p.Id==RiceFlowId?1:p.Id=="AniCh"?2:p.SupportsDownload?3:4).ToArray();

    // Presets can narrow the current grants. Only a direct edit clears a
    // user's opt-out. Legacy pool members were enabled on first admission,
    // so a disabled member is protected unless upstream removal explains it.
    HashSet<(string Id,string Flag)> SourceOptOuts(){
        if(!MigrationTable("source_manual_off")){
            Exec("""
                CREATE TABLE IF NOT EXISTS source_manual_off(
                    provider TEXT NOT NULL,flag TEXT NOT NULL CHECK(flag IN ('search','download')),
                    PRIMARY KEY(provider,flag))
                """);
            if(MigrationTable("source_pool_member")){
                var members=new HashSet<string>();
                using(var q=Cmd("SELECT provider FROM source_pool_member"))
                using(var r=q.ExecuteReader())while(r.Read())members.Add(r.GetString(0));
                if(MigrationTable("source_pool_suspension")){
                    Exec("""
                        INSERT OR IGNORE INTO source_manual_off
                            SELECT provider,'search' FROM source_pool_suspension WHERE enabled=0;
                        INSERT OR IGNORE INTO source_manual_off
                            SELECT s.provider,'download' FROM source_pool_suspension s
                            JOIN source_list p ON p.id=s.provider WHERE p.family<>'Animeko' AND s.download=0;
                        """);
                    using var q=Cmd("SELECT provider FROM source_pool_suspension");
                    using var r=q.ExecuteReader();
                    while(r.Read())members.Remove(r.GetString(0));
                }
                foreach(var row in SourceProviders().Where(p=>members.Contains(p.Id)&&TrustedPoolSource(p))){
                    if(!row.Enabled)Exec("INSERT OR IGNORE INTO source_manual_off VALUES($0,'search')",row.Id);
                    if(row.SupportsDownload&&!row.DownloadAllowed)
                        Exec("INSERT OR IGNORE INTO source_manual_off VALUES($0,'download')",row.Id);
                }
            }
        }
        var result=new HashSet<(string,string)>();
        using var read=Cmd("SELECT provider,flag FROM source_manual_off");
        using var records=read.ExecuteReader();
        while(records.Read())result.Add((records.GetString(0),records.GetString(1)));
        return result;
    }
    void RememberSourceSwitch(string id,string flag,bool enabled){
        if(!MigrationTable("source_manual_off"))_ = SourceOptOuts();
        Exec(enabled?"DELETE FROM source_manual_off WHERE provider=$0 AND flag=$1":
            "INSERT OR IGNORE INTO source_manual_off VALUES($0,$1)",id,flag);
        KeepPoolSelection(id);
    }

    public bool UseAllAdaptedSources(bool enabled=true,IReadOnlyList<SourceProvider>? displayed=null,bool? expectedActive=null)=>
        Atomic(()=>{
            ShelfStopped();
            var previous=SourcePoolActive();
            var rows=SourceProviders();
            if(expectedActive.HasValue&&expectedActive.Value!=previous||displayed!=null&&!rows.SequenceEqual(displayed))
                throw new InvalidOperationException("来源设置已变化，请刷新后再操作。");
            if(!enabled)return StopSourcePool();
            // A clean MCP installation need not open the source board first.
            // Never supplement an existing snapshot: a missing id may be a removal.
            if(!MigrationTable("animeflow_source_directory")&&!MigrationTable("animeflow_membership")&&
               !MigrationTable("animeflow_application")&&AnimeFlowSyncStatus().LastSuccessAt==null){
                RegisterAnimeFlowDirectory(AnimeFlowUpstreamTracker.BundledSources(),appendOnly:true);
                rows=SourceProviders();
            }
            if(previous)return UpdateSourcePool(rows,false).Changed;
            _ = SourceOptOuts();
            bool resume=HasPoolMembers();
            Exec("""
                CREATE TABLE IF NOT EXISTS source_pool(id INTEGER PRIMARY KEY CHECK(id=1),active INTEGER NOT NULL CHECK(active IN (0,1)));
                CREATE TABLE IF NOT EXISTS source_pool_member(provider TEXT PRIMARY KEY);
                INSERT OR REPLACE INTO source_pool VALUES(1,1);
                """);
            var changed=UpdateSourcePool(rows,!resume);
            Event("SOURCE_ORDER",$"启用全部适配来源 · {(resume?"保留当前顺序":AdaptedOrderLabel)} · {changed.Report}");
            return true;
        });
    bool HasPoolMembers(){
        if(!MigrationTable("source_pool_member"))return false;
        using var q=Cmd("SELECT 1 FROM source_pool_member LIMIT 1");
        return q.ExecuteScalar()!=null;
    }
    bool StopSourcePool(){
        if(!SourcePoolActive())return false;
        Exec("UPDATE source_pool SET active=0 WHERE id=1");
        Event("SOURCE_RULES","已停止自动纳入新的适配来源，保留现有开关。");
        return true;
    }
    // A site removed from a validated snapshot is dormant. Its two switches
    // can only be restored to their exact prior state, after the same trusted
    // adapter returns. A user action during the absence supersedes the snapshot.
    void RememberPoolSuspension(SourceProvider row){
        if(!row.Enabled&&!row.DownloadAllowed)return;
        Exec("""
            CREATE TABLE IF NOT EXISTS source_pool_suspension(provider TEXT PRIMARY KEY,
                enabled INTEGER NOT NULL CHECK(enabled IN (0,1)),download INTEGER NOT NULL CHECK(download IN (0,1)));
            INSERT OR IGNORE INTO source_pool_suspension VALUES($0,$1,$2);
            INSERT OR IGNORE INTO source_pool_member VALUES($0);
            """,row.Id,row.Enabled?1:0,row.DownloadAllowed?1:0);
    }
    void KeepPoolSelection(string id){
        if(!SourcePoolActive()&&!HasPoolMembers())return;
        Exec("INSERT OR IGNORE INTO source_pool_member VALUES($0)",id);
        if(MigrationTable("source_pool_suspension"))Exec("DELETE FROM source_pool_suspension WHERE provider=$0",id);
    }
    // Called only inside the transaction that accepted the full upstream
    // snapshot, after its generation and identity checks have succeeded.
    string UpdateSourcePoolAfterSync(){
        if(!SourcePoolActive())return "";
        var update=UpdateSourcePool(SourceProviders(),false);
        return update.Changed?" "+update.Report:" 全源模式已开启，保留各站当前开关。";
    }
    (bool Changed,string Report) UpdateSourcePool(SourceProvider[] rows,bool initialize){
        var disabled=SourceOptOuts();
        var eligible=SourcePoolCandidates(rows);
        var known=new HashSet<string>(StringComparer.Ordinal);
        using(var q=Cmd("SELECT provider FROM source_pool_member"))
        using(var records=q.ExecuteReader())
            while(records.Read())known.Add(records.GetString(0));
        var suspended=new Dictionary<string,(bool Enabled,bool Download)>(StringComparer.Ordinal);
        if(MigrationTable("source_pool_suspension")){
            using var q=Cmd("SELECT provider,enabled,download FROM source_pool_suspension");
            using var records=q.ExecuteReader();
            while(records.Read())suspended.Add(records.GetString(0),(records.GetInt32(1)==1,records.GetInt32(2)==1));
        }
        int media=0,catalog=0,retired=0,restored=0;
        bool restoredMedia=false;
        Exec("CREATE TABLE IF NOT EXISTS source_download_grant(provider TEXT PRIMARY KEY,allowed INTEGER NOT NULL CHECK(allowed IN (0,1)))");
        foreach(var row in rows){
            if(!eligible.Contains(row.Id)){
                // Keep bindings and order for retired upstream adapters. Never
                // change an unrelated manual configuration or its credentials.
                if((initialize||known.Contains(row.Id))&&row.AnimeFlowAdapter is {Origin:"retained"}&&
                   (row.Enabled||row.DownloadAllowed)){
                    using var retiredSource=Cmd("UPDATE source_list SET enabled=0 WHERE id=$0 AND profile=''",row.Id);
                    if(retiredSource.ExecuteNonQuery()!=1)continue;
                    RememberPoolSuspension(row);
                    Exec("INSERT OR REPLACE INTO source_download_grant VALUES($0,0)",row.Id);
                    retired++;
                }
                continue;
            }
            if(suspended.TryGetValue(row.Id,out var prior)){
                Exec("DELETE FROM source_pool_suspension WHERE provider=$0",row.Id);
                if(row.Enabled||row.DownloadAllowed)continue;
                if(prior.Enabled&&!disabled.Contains((row.Id,"search")))Exec("UPDATE source_list SET enabled=1 WHERE id=$0",row.Id);
                if(row.SupportsDownload&&prior.Download&&!disabled.Contains((row.Id,"download"))){
                    Exec("INSERT OR REPLACE INTO source_download_grant VALUES($0,1)",row.Id);
                    restoredMedia|=prior.Enabled;
                }
                restored++;
                continue;
            }
            if(known.Contains(row.Id))continue;
            Exec("INSERT INTO source_pool_member VALUES($0)",row.Id);
            if(disabled.Contains((row.Id,"search")))continue;
            if(!row.Enabled)Exec("UPDATE source_list SET enabled=1 WHERE id=$0",row.Id);
            if(row.SupportsDownload&&!disabled.Contains((row.Id,"download"))){
                if(!row.DownloadAllowed)Exec("INSERT OR REPLACE INTO source_download_grant VALUES($0,1)",row.Id);
                media++;
            }else catalog++;
        }
        if(initialize)RankSources(PoolPriority(rows).ToList());
        bool changed=media+catalog+retired+restored>0;
        string report=$"纳入 {media} 个正片源、{catalog} 个查集源。"+(retired==0?"":$"停用 {retired} 个已撤下的来源。")+
            (restored==0?"":$"按先前开关恢复 {restored} 个回归来源。");
        if(changed){
            Event("SOURCE_RULES","全部适配来源 · "+report);
            // One batched wake-up, with existing pin, pause and cooldown checks.
            if(media>0||restoredMedia)WakeChangedSource("");
        }
        return (changed,report);
    }
}
