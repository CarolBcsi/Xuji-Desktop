namespace Xuji.Core;

public sealed partial class Store {
    static readonly string RiceFlowId=FlowId("xfdmnext");
    static bool PrimaryDownloadProvider(SourceProvider p)=>p.Id=="FSDM"||
        p.Id==RiceFlowId&&p.Name=="xfdmnext"&&p.Profile==AnimeFlowProfiles.OfflineLayout(p.Name);
    // Keep the diagnostic source directory separate from the actual download grants.
    public bool UsePrimaryDownloads(IReadOnlyList<SourceProvider> displayed)=>ApplyDownloadPreset(displayed,false);
    public bool UsePrimaryAndAniChDownloads(IReadOnlyList<SourceProvider> displayed)=>ApplyDownloadPreset(displayed,true);
    bool ApplyDownloadPreset(IReadOnlyList<SourceProvider> displayed,bool includeAniCh)=>Atomic(()=>{
        ShelfStopped();
        var rows=SourceProviders();
        if(!rows.SequenceEqual(displayed))throw new InvalidOperationException("来源设置已变化，请刷新后再操作。");
        if(rows.Count(PrimaryDownloadProvider)!=2)
            throw new InvalidOperationException("请核对番薯和内置稀饭规则，未更改下载设置。");
        if(includeAniCh&&!rows.Any(p=>p.Id=="AniCh"&&p.Family=="AniCh"))
            throw new InvalidOperationException("未找到内置 AniCh，未更改下载设置。");
        bool changed=false;
        foreach(var row in rows){
            bool allowed=PrimaryDownloadProvider(row)||includeAniCh&&row.Id=="AniCh";
            if(allowed&&!row.Enabled){
                Exec("UPDATE source_list SET enabled=1 WHERE id=$0",row.Id);
                Event("SOURCE_ENABLE",row.Id+" · 启用");
                changed=true;
            }
            if(row.DownloadAllowed==allowed)continue;
            WriteSourceDownload(row.Id,allowed);
            changed=true;
        }
        var next=rows.OrderBy(p=>p.Id=="FSDM"?0:p.Id==RiceFlowId?1:includeAniCh&&p.Id=="AniCh"?2:3).ToList();
        if(!rows.SequenceEqual(next)){
            RankSources(next);
            Event("SOURCE_ORDER",includeAniCh?"仅番薯 → 稀饭 → AniCh 下载":"仅番薯、稀饭下载 · 番薯优先，稀饭次选");
            changed=true;
        }
        return changed;
    });
    internal static EditionMark AutomaticEdition(string source,EditionMark mark){
        if(!mark.Extra&&mark.Language=="未知"&&(source=="FSDM"||source==RiceFlowId))
            return new("简中",false,"按指定站点默认简中");
        return mark;
    }
    internal static bool AutomaticEligible(EditionMark mark)=>!mark.Extra&&mark.Language=="简中";
    internal bool AllowedMediaHost(string source,Uri media){
        if(!SourceDownloadAllowed(source)||!media.IsAbsoluteUri||media.Scheme!="https"||
           !media.IsDefaultPort||media.UserInfo!="")return false;
        var host=media.IdnHost.ToLowerInvariant();
        if(source=="FSDM")return host==FsdmHost;
        if(source==RiceFlowId)return host=="next.xifanacg.com";
        if(source==FlowId("七色动漫"))return host=="www.7sefun.top";
        if(source==FlowId("AGE动漫"))return host=="www.agedm.io";
        if(source==FlowId("girigiri愛動漫"))return host is "akua.girigirilove.com" or "m3u8.girigirilove.com";
        return false;
    }
    const string PriorFactoryMigration="旧默认顺序迁移 · 番薯动漫 → AnimeFlow → AniCh";
    public const string PreferredOrderLabel="番薯动漫 → 稀饭动漫（xfdmnext）→ 其余 AnimeFlow → AniCh";

    // Accept both the initial factory layout and 0.51.9's automatic FSDM-first
    // migration. A manual order must survive even if it matches an old default.
    bool LegacyFactoryOrder(SourceProvider[] rows){
        var known=AnimeFlowProfiles.KnownNames;
        if(rows.Length<known.Length+2||rows[^1].Id!="AniCh"||
           (rows[0].Id!="FSDM"&&rows[^2].Id!="FSDM"))return false;
        var flow=rows[0].Id=="FSDM"?rows[1..^1]:rows[..^2];
        if(flow.Any(p=>p.Family!="AnimeFlow")||
           !flow.Take(known.Length).Select(p=>p.Id).SequenceEqual(known.Select(FlowId)))return false;
        using var q=Cmd("SELECT 1 FROM events WHERE kind='SOURCE_ORDER' AND detail<>$0 LIMIT 1",PriorFactoryMigration);
        return q.ExecuteScalar()==null;
    }
    static SourceProvider[] Preferred(SourceProvider[] rows)=>rows
        .OrderBy(p=>p.Id=="FSDM"?0:p.Id==RiceFlowId?1:p.Id=="AniCh"?3:2).ToArray();

    // Worker and read-only views must agree even before the first stopped UI
    // maintenance opportunity. Ranking is effective in-memory, not a read-side write.
    public SourceProvider[] SourceProviders(){
        var rows=StoredSourceProviders();
        return (LegacyFactoryOrder(rows)?Preferred(rows):rows).Select((p,i)=>p with{Rank=i+1}).ToArray();
    }
    public bool MigrateSourcePriority(){
        if(Control().Intent!="stopped"||!LegacyFactoryOrder(StoredSourceProviders()))return false;
        return SavePreferredOrder(true);
    }
    public bool ApplyPreferredSourceOrder()=>SavePreferredOrder(false);
    bool SavePreferredOrder(bool automatic)=>Atomic(()=>{
        if(automatic&&Control().Intent!="stopped")return false;
        ShelfStopped();
        var rows=StoredSourceProviders();
        if(automatic&&!LegacyFactoryOrder(rows))return false;
        var next=Preferred(rows);
        if(rows.SequenceEqual(next))return false;
        RankSources(next.ToList());
        Event("SOURCE_ORDER",(automatic?"旧默认顺序迁移":"应用全局顺序")+" · "+PreferredOrderLabel);
        return true;
    });
}
