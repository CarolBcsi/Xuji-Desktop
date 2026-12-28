namespace Xuji.Core;

public sealed record PlaybackInspection(string Source,string Provider,string Line,string Title,int Episode,
    string Caption,string Result,int Samples,double? FirstHit,DateTimeOffset CheckedAt,bool Blocked);

public sealed partial class Store {
    void InitPlaybackInspections()=>Exec("""
        CREATE TABLE IF NOT EXISTS playback_inspection(
            source TEXT NOT NULL,line TEXT NOT NULL,sha TEXT NOT NULL,title TEXT NOT NULL,episode INTEGER NOT NULL,
            caption TEXT NOT NULL,result TEXT NOT NULL,samples INTEGER NOT NULL,first_hit REAL NOT NULL,checked INTEGER NOT NULL,
            PRIMARY KEY(source,line,sha));
        CREATE INDEX IF NOT EXISTS playback_inspection_time ON playback_inspection(checked DESC);
        """);

    public IReadOnlyList<PlaybackInspection> PlaybackInspections(int offset=0,int limit=500){
        if(offset<0||limit is <1 or >2000)throw new ArgumentOutOfRangeException();
        return ReadPlaybackInspections(offset,limit);
    }
    internal IReadOnlyList<PlaybackInspection> AllPlaybackInspections()=>ReadPlaybackInspections(0,2000+1024);
    IReadOnlyList<PlaybackInspection> ReadPlaybackInspections(int offset,int limit){
        if(!MigrationTable("playback_inspection"))return [];
        var providers=SourceProviders().ToDictionary(s=>s.Id,s=>s.Name);
        var rows=new List<PlaybackInspection>();
        using var q=Cmd("""
            SELECT source,line,title,episode,caption,result,samples,first_hit,checked FROM playback_inspection
            ORDER BY checked DESC,rowid DESC LIMIT $0 OFFSET $1
            """,limit,offset);
        using var r=q.ExecuteReader();
        while(r.Read()){
            string id=r.GetString(0),line=r.GetString(1);
            rows.Add(new(id,providers.GetValueOrDefault(id,"历史来源"),line,r.GetString(2),r.GetInt32(3),r.GetString(4),
                r.GetString(5),r.GetInt32(6),r.GetDouble(7)<0?null:r.GetDouble(7),DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(8)),
                PlaybackLineBlocklist.Listed(id,line)));
        }
        return rows;
    }
    public int PlaybackInspectionCount(){
        if(!MigrationTable("playback_inspection"))return 0;
        using var q=Cmd("SELECT count(*) FROM playback_inspection");
        return Convert.ToInt32(q.ExecuteScalar());
    }

    internal void RecordInspection(string site,string line,string title,int episode,string digest,ProgrammeAdReport report){
        var marker=PlaybackIdentity.Site(line);
        string safeTitle=PlaybackIdentity.DisplayTitle(title);
        var hit=report.State==ProgrammeAdState.Detected?report.ConfirmedHit:
            report.Hits.FirstOrDefault(h=>h!=null&&double.IsFinite(h.Seconds)&&h.Seconds>=0);
        bool confirmed=report.State==ProgrammeAdState.Detected&&hit!=null;
        bool added=confirmed&&PlaybackLineBlocklist.BlockDetected(site,marker,report);
        string status=report.State switch{
            ProgrammeAdState.Detected when confirmed=>"检测到广告",
            ProgrammeAdState.NoEvidence when report.CreditObstructionAt!=null=>"署名大面积遮挡，已跳过",
            ProgrammeAdState.NoEvidence when report.Samples>0&&report.Hits.Length==0=>"抽检未见广告",
            ProgrammeAdState.Suspected=>"疑似广告，已跳过",
            _=>"查验不完整，已跳过"
        };
        string caption=report.Caption is "简中" or "繁中" or "简繁" or "非中文"?report.Caption:
            ProgrammeAdGuard.NoSubtitles(report.Caption)?"无字幕":"未判定";
        InitPlaybackInspections();
        Exec("""
            INSERT OR REPLACE INTO playback_inspection VALUES($0,$1,$2,$3,$4,$5,$6,$7,$8,$9)
            """,site,marker,digest,safeTitle,episode,caption,status,report.Samples,hit?.Seconds??report.CreditObstructionAt??-1,DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        // Keep the full recent window. Busy months must not erase the only
        // explanation for a block. Bound the extra history to the rule capacity.
        Exec("""
            DELETE FROM playback_inspection WHERE rowid IN (
                SELECT rowid FROM playback_inspection ORDER BY checked DESC,rowid DESC LIMIT -1 OFFSET 2000
            ) AND rowid NOT IN (
                SELECT id FROM (
                    SELECT rowid AS id,checked,
                        row_number() OVER(PARTITION BY source,line ORDER BY checked DESC,rowid DESC) AS position
                    FROM playback_inspection WHERE result='检测到广告' AND samples>0 AND first_hit>=0
                ) WHERE position=1 ORDER BY checked DESC,id DESC LIMIT 1024
            )
            """);
        if(added||report.State!=ProgrammeAdState.NoEvidence)
            Event(added?"WATCH_AD_BLOCKED":"WATCH_AD_SKIPPED",$"{safeTitle} 第 {episode} 话 · {marker} · {status}"+(added?"，已加入线路黑名单":""));
        else if(report.CreditObstructionAt!=null)
            Event("WATCH_CREDIT_SKIPPED",$"{safeTitle} 第 {episode} 话 · {marker} · {status}，未屏蔽线路。");
        else if(ProgrammeAdGuard.NoSubtitles(caption))
            Event("WATCH_CAPTION_SKIPPED",$"{safeTitle} 第 {episode} 话 · {marker} · {ProgrammeAdGuard.SubtitleProblem(caption)}，已跳过本片源。");
    }

    internal async Task<ProgrammeAdReport> InspectPlayback(FileStream pin,string encoder,MediaInfo info,string digest,
        string site,string line,string title,int episode,CancellationToken ct,IProgress<string>? progress=null){
        var marker=PlaybackIdentity.Site(line);
        PlaybackLineBlocklist.Check(site,marker);
        var context=ForEpisode($"{title} 第 {episode} 话",marker switch{"cht"=>"繁中","chs"=>"简中",_=>marker},progress);
        context?.Report("正在抽检画面");
        ProgrammeAdReport report;
        try{
            report=await ProgrammeAdGuard.RequirePinned(pin,encoder,info,digest,ct,context).ConfigureAwait(false);
        }catch(InvalidDataException e)when(e.Data["AdReport"] is ProgrammeAdReport result){
            ct.ThrowIfCancellationRequested();
            RecordInspection(site,marker,title,episode,digest,result);
            throw;
        }
        ct.ThrowIfCancellationRequested();
        RecordInspection(site,marker,title,episode,digest,report);
        PlaybackLineBlocklist.Check(site,marker);
        return report;
    }
    internal async Task InspectManualPlayback(string path,string encoder,string site,string line,string title,int episode,
        CancellationToken ct,IProgress<string>? progress=null){
        MediaEngine.RejectLinks(path);
        using var pin=File.OpenRead(path);
        var info=await LocalProgrammeQuality.ProbeAsync(path,encoder,ct).ConfigureAwait(false);
        ProgrammeQuality.Require(info.Width,info.Height);
        await InspectPlayback(pin,encoder,info,await MirrorHash(pin,ct).ConfigureAwait(false),
            site,line,title,episode,ct,progress).ConfigureAwait(false);
    }
}
