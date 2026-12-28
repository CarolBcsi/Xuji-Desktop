namespace Xuji.Core;

public sealed record PlaybackCaption(string Line,string Detected,string Confirmed,string Effective,int[] Episodes);

public sealed partial class Store {
    // The same label may carry different subtitles for two shows. Keep a confirmation
    // bound to the selected provider, work id, Bangumi entry, season and label.
    string ConfirmedCaption(SourceCandidate hit,string line){
        if(!MigrationTable("playback_caption"))return "";
        using var q=Cmd("""
            SELECT caption FROM playback_caption WHERE show=$0 AND season=$1 AND provider=$2
                AND work=$3 AND subject=$4 AND title=$5 AND line=$6
            """,hit.Show,hit.Season,hit.Source,hit.Link,BangumiFor(hit.Show)??0,hit.Title,line);
        return q.ExecuteScalar() as string??"";
    }
    EditionMark PlaybackMark(SourceCandidate hit,string line){
        var mark=AutomaticEdition(hit.Source,EditionTags.Classify(hit.Title,line));
        if(mark.Extra||mark.Language!="未知")return mark;
        var label=ConfirmedCaption(hit,line);
        return label is "简中" or "繁中" or "简繁"?new(label,false,"本季线路已核实"):mark;
    }
    EditionMark PlaybackMark(SourceRoute route,string? actual=null){
        var label=actual??route.Line;
        var mark=AutomaticEdition(route.Source,EditionTags.Classify(route.Title,label));
        if(mark.Extra||mark.Language!="未知"||!MigrationTable("playback_caption"))return mark;
        return PlaybackMark(AutoBindingChoice(route.Show,route.Season,route.Source),label);
    }
    internal static bool CanWatch(EditionMark mark)=>!mark.Extra&&mark.Language is "简中" or "简繁" or "繁中";
    internal static int WatchRank(EditionMark mark)=>!CanWatch(mark)?2:EditionRule.HasHans(mark)?0:1;
    public Task<PlaybackCaption[]> InspectPlaybackLinesAsync(SourceCandidate hit,CancellationToken ct)=>
        InspectPlaybackLinesAsync(hit,ct,null);
    async Task<PlaybackCaption[]> InspectPlaybackLinesAsync(SourceCandidate hit,CancellationToken ct,HttpMessageHandler? transport){
        ShelfStopped();CurrentChoice(hit);
        if(hit.Source=="AniCh")throw new InvalidOperationException("AniCh 的字幕和线路按集变化，请在「AniCh 账号与分集」中查看。");
        if(hit.Verdict!="精确"||BangumiFor(hit.Show) is not >0||!WatchSupported(hit.Source))
            throw new InvalidOperationException("需先关联 Bangumi，并精确选定可解析的作品。");
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(35));
        using var client=new HttpClient(transport??new WatchHandler(this,()=>{ShelfStopped();CurrentChoice(hit);}));
        var body=await ReadDetailAsync(client,hit,Provider(hit.Source).Profile,timeout.Token).ConfigureAwait(false);
        var pack=ReadPublicEpisodes(hit,body);
        ShelfStopped();CurrentChoice(hit);
        return pack.Lines.Where(l=>!EditionTags.Classify(hit.Title,l.Name).Extra).Select(l=>{
            var detected=AutomaticEdition(hit.Source,EditionTags.Classify(hit.Title,l.Name));
            return new PlaybackCaption(l.Name,detected.Language,ConfirmedCaption(hit,l.Name),
                PlaybackMark(hit,l.Name).Language,l.Episodes);
        }).ToArray();
    }
    public Task SetPlaybackCaptionAsync(SourceCandidate hit,string line,string caption,CancellationToken ct)=>
        SetPlaybackCaptionCoreAsync(hit,line,caption,ct,null);
    internal async Task SetPlaybackCaptionCoreAsync(SourceCandidate hit,string line,string caption,CancellationToken ct,HttpMessageHandler? transport){
        var subject=BangumiFor(hit.Show);
        var control=Control();
        var options=await InspectPlaybackLinesAsync(hit,ct,transport).ConfigureAwait(false);
        var selected=options.SingleOrDefault(x=>x.Line==line)??throw new InvalidDataException("该线路不可选。");
        if(caption is not ("" or "简中" or "繁中" or "简繁")||caption!=""&&selected.Detected!="未知")
            throw new InvalidDataException("只能确认未标明字幕的线路，不能覆盖已有标记。");
        Atomic(()=>{
            ct.ThrowIfCancellationRequested();
            ShelfStopped();CurrentChoice(hit);
            PlaybackLineBlocklist.Check(hit.Source,line);
            if(Control()!=control||subject is not >0||BangumiFor(hit.Show)!=subject||ConfirmedCaption(hit,line)!=selected.Confirmed)
                throw new InvalidOperationException("设置已变化，请重新核实。");
            if(selected.Confirmed==caption)return false;
            if(Intakes().Any(j=>j.Show==hit.Show&&j.Season==hit.Season&&j.Site==hit.Source&&
                ReadWatch(j.Show,j.Season,j.Episode,j.Id)?.Line==line))
                throw new InvalidOperationException("已有接收凭据引用此线路，不能更改既有成片的字幕归属。");
            Exec("""
                CREATE TABLE IF NOT EXISTS playback_caption(
                    show TEXT NOT NULL,season INTEGER NOT NULL,provider TEXT NOT NULL,work TEXT NOT NULL,
                    subject INTEGER NOT NULL,title TEXT NOT NULL,line TEXT NOT NULL,caption TEXT NOT NULL,
                    PRIMARY KEY(show,season,provider,work,subject,title,line))
                """);
            if(caption=="")Exec("""
                DELETE FROM playback_caption WHERE show=$0 AND season=$1 AND provider=$2 AND work=$3 AND subject=$4 AND title=$5 AND line=$6
                """,hit.Show,hit.Season,hit.Source,hit.Link,subject,hit.Title,line);
            else Exec("INSERT OR REPLACE INTO playback_caption VALUES($0,$1,$2,$3,$4,$5,$6,$7)",
                hit.Show,hit.Season,hit.Source,hit.Link,subject,hit.Title,line,caption);
            Event("PLAYBACK_CAPTION",$"{hit.Show} S{hit.Season} · {hit.Provider} · {line} · {(caption==""?"清除":caption)}");
            return true;
        });
    }
    string WatchLanguage(IntakeJob job,SourceRoute route)=>ReadWatch(job.Show,job.Season,job.Episode,job.Id) is {} saved
        &&saved.Route==route?VerifiedCaption(saved).Language:"未知";
}
