using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Xuji.Core;

// Isolated platform handlers never receive the public client and never trigger Internet access.
internal interface IBangumiSynopsis {
    Task<string> LookupAsync(int subject,int? episode,CancellationToken ct);
}

public static partial class BangumiSynopsis {
    // Episode descriptions are optional metadata. The entire lookup, shared
    // request queue and machine translation share one upload-time budget.
    internal static async Task<(string Text,string Note)> UploadEpisodeAsync(int subject,int episode,
        Func<int,int?,CancellationToken,Task<string>>? lookup,CancellationToken ct,TimeSpan? budget=null){
        ct.ThrowIfCancellationRequested();
        if(lookup==null)return ("","未配置单集简介查询，简介留空");
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(budget??TimeSpan.FromSeconds(5));
        try{
            var text=CheckedEpisodeText(await lookup(subject,episode,limit.Token).ConfigureAwait(false));
            limit.Token.ThrowIfCancellationRequested();
            return (text,text.Length>0?$"已核实中文简介 · {text.Length} 字":"本集没有对应简介，简介留空");
        }catch(OperationCanceledException)when(!ct.IsCancellationRequested){
            return ("","单集简介查询或翻译超时，简介留空，继续上传本集");
        }catch(Exception ex)when(!ct.IsCancellationRequested&&ex is IOException or TimeoutException or HttpRequestException or JsonException){
            return ("",ex is EpisodeSynopsisException issue?issue.SafeReason+"，简介留空，继续上传本集":
                "单集简介暂不可用，简介留空，继续上传本集");
        }
    }
    public const int SeasonLimit=500,EpisodeLimit=2000;
    internal static string ChineseSeasonText(string? text){
        if(string.IsNullOrWhiteSpace(text)||text.Length>64000)return "";
        var clean=Clean(text,64000);
        if(!ChineseMachineTranslation.IsChinese(clean))return "";
        return Clean(SourceMatching.Simplify(clean),SeasonLimit);
    }
    public static async Task<string> SeasonAsync(int subject,CancellationToken ct=default){
        var text=await TrackingCalendar.Synopsis(null,subject,null,ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return text==""?ReviewedSeason(subject):text;
    }
    public static Task<string> EpisodeAsync(int subject,int episode,CancellationToken ct=default)=>LookupAsync(subject,episode,ct);
    internal static async Task<string> LookupAsync(int subject,int? episode,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        if(episode==null)return await SeasonAsync(subject,ct).ConfigureAwait(false);
        // Only the production caller reuses the validated, one-day episode
        // cache. Explicit fresh reads keep their conflict/invalidation checks.
        var prior=PlotTranslationCache.VerifiedSource(subject,episode.Value);
        if(ChineseMachineTranslation.IsChinese(prior))return CheckedEpisodeText(prior);
        var secondary=await Store.CachedAniChOverview(subject,episode.Value,ct).ConfigureAwait(false);
        if(prior.Length>0){
            if(secondary.Length>0)return secondary;
            var cached=await PlotTranslationCache.ReadEpisodeAsync(subject,episode.Value,PlotTranslationCache.TranslateAsync,ct).ConfigureAwait(false);
            if(cached.Length>0)return cached;
        }
        return await TrackingCalendar.EpisodeWithFallback(subject,episode.Value,secondary,ct).ConfigureAwait(false);
    }

    internal static async Task PrefetchEpisodeAsync(int subject,int episode,CancellationToken ct){
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(15));
        try{await LookupAsync(subject,episode,budget.Token).ConfigureAwait(false);}
        catch(Exception ex)when(ex is OperationCanceledException or IOException or TimeoutException or HttpRequestException or JsonException){
            // Optional prefetch never changes the upload queue or receipt.
        }
    }

    internal static string Clean(string? text,int limit){
        if(string.IsNullOrWhiteSpace(text))return "";
        var lines=text.ReplaceLineEndings("\n").Split('\n');
        var result=new StringBuilder();
        bool gap=false;
        foreach(var raw in lines){
            var line=Regex.Replace(raw,@"[\s\p{Cc}]+"," ").Trim();
            if(line.Length==0){gap=true;continue;}
            if(result.Length>0)result.Append(gap?"\n\n":"\n");
            gap=false;
            result.Append(line);
            if(result.Length>limit)break;
        }
        var value=result.ToString();
        if(value.Length<=limit)return value;
        var ends=StringInfo.ParseCombiningCharacters(value);
        int boundary=ends.Last(i=>i<=limit-1);
        return boundary==0?"":value[..boundary].TrimEnd()+"…";
    }
}

public static partial class TrackingCalendar {
    static bool InterruptedSynopsis(Exception error)=>error switch{
        TimeoutException or OperationCanceledException=>true,
        HttpRequestException {StatusCode:null,HttpRequestError:HttpRequestError.ConnectionError or
            HttpRequestError.NameResolutionError or HttpRequestError.ResponseEnded} request=>
                !WatchNetworkRecovery.ConnectionRefused(request),
        HttpIOException {HttpRequestError:HttpRequestError.ResponseEnded}=>true,
        IOException {InnerException:HttpRequestException request}=>InterruptedSynopsis(request),
        _=>false
    };

    static bool UnavailableSynopsis(Exception ex)=>ex is InvalidDataException {InnerException:HttpRequestException{
        StatusCode:System.Net.HttpStatusCode.RequestTimeout or System.Net.HttpStatusCode.BadGateway or
            System.Net.HttpStatusCode.ServiceUnavailable or System.Net.HttpStatusCode.GatewayTimeout}};

    static async Task<string> ReadEpisode(HttpClient client,int subject,int episode,CancellationToken ct,
        Func<string,CancellationToken,Task<string>>? translate,string secondary){
        bool observed=false;
        bool validated=false;
        try{
            for(int attempt=0;;attempt++){
                // A retry must discard all prior pages, including a previously seen match.
                JsonElement? match=null;
                HashSet<int> ids=[];
                HashSet<int> episodes=[];
                List<(int Ep,int Id,int Sort,string Source)> nearby=[];
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(secondary.Length==0?18:2));
                try{
                    await Read(client,subject,timeout.Token,(ep,row)=>{
                        observed=true;
                        if(translate!=null){
                            int id=row.GetProperty("id").GetInt32();
                            if(id<=0||!ids.Add(id)||!episodes.Add(ep))throw new EpisodeSynopsisException(EpisodeSynopsisProblem.Conflict);
                            if(ep!=episode&&Math.Abs((long)ep-episode)<=12){
                                // Do not translate neighbouring episodes now. Keep only a
                                // bounded, validated source and apply current glossary later.
                                try{
                                    var (zh,foreign)=BangumiSynopsis.EpisodeInput(row,true);
                                    string value=zh!=""?zh:foreign;
                                    if(value.Length is >0 and <=2000)nearby.Add((ep,id,Number(row.GetProperty("sort")),value));
                                }catch(EpisodeSynopsisException){ /* not reusable; validate again when this episode is requested */ }
                            }
                        }
                        if(ep!=episode)return;
                        if(match.HasValue)throw new EpisodeSynopsisException(EpisodeSynopsisProblem.Conflict);
                        match=row.Clone();
                    }).ConfigureAwait(false);
                }catch(Exception ex)when(!ct.IsCancellationRequested&&(InterruptedSynopsis(ex)||UnavailableSynopsis(ex))){
                    // A partial page may already contradict the old binding.
                    if(!observed&&translate!=null){
                        if(secondary.Length>0)return secondary;
                        string cached=await PlotTranslationCache.ReadEpisodeAsync(subject,episode,translate,ct).ConfigureAwait(false);
                        ct.ThrowIfCancellationRequested();
                        if(cached!="")return cached;
                    }
                    if(attempt!=0||!InterruptedSynopsis(ex))throw;
                    // Replay only this public GET. ReadPage still enforces the shared rate limit.
                    continue;
                }
                ct.ThrowIfCancellationRequested();
                if(!match.HasValue){
                    if(translate!=null)PlotTranslationCache.ReplaceEpisodes(subject,episode,nearby,ids);
                    return secondary;
                }
                var row=match.Value;
                if(translate==null)return await BangumiSynopsis.SelectEpisodeAsync(row,null,ct).ConfigureAwait(false);
                // Save the verified source before calling an independent
                // translation service. Its quota/network failure must not
                // discard valid Bangumi episode identity or neighbouring text.
                var input=BangumiSynopsis.EpisodeInput(row,true);
                nearby.Add((episode,row.GetProperty("id").GetInt32(),Number(row.GetProperty("sort")),
                    input.Chinese.Length>0?input.Chinese:input.Foreign));
                PlotTranslationCache.ReplaceEpisodes(subject,episode,nearby,ids);
                validated=true;
                if(input.Chinese==""&&secondary.Length>0)return secondary;
                var text=await BangumiSynopsis.SelectEpisodeAsync(row,translate,ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                return text;
            }
        }catch(Exception ex)when(!validated&&translate!=null&&(observed||ex is InvalidDataException{
            InnerException:HttpRequestException{StatusCode:System.Net.HttpStatusCode.NotFound}})){
            PlotTranslationCache.ReplaceEpisodes(subject,episode,[]);
            throw;
        }
    }
    internal static Task<string> Synopsis(HttpClient? client,int subject,int? episode,CancellationToken ct)=>
        Synopsis(client??Client,subject,episode,ct,client==null?PlotTranslationCache.TranslateAsync:null);

    internal static Task<string> EpisodeWithFallback(int subject,int episode,string secondary,CancellationToken ct)=>
        Synopsis(Client,subject,episode,ct,PlotTranslationCache.TranslateAsync,secondary);

    internal static async Task<string> Synopsis(HttpClient client,int subject,int? episode,CancellationToken ct,
        Func<string,CancellationToken,Task<string>>? translate,string secondary=""){
        ct.ThrowIfCancellationRequested();
        if(subject<=0||episode is <=0)return "";
        bool production=translate!=null;
        try{
            if(episode==null){
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(12));
                using var request=new HttpRequestMessage(HttpMethod.Get,FormattableString.Invariant($"https://api.bgm.tv/v0/subjects/{subject}"));
                request.Headers.Accept.ParseAdd("application/json");
                request.Headers.UserAgent.ParseAdd($"XujiStudio/XujiDesktop ({typeof(TrackingCalendar).Assembly.GetName().Version}; Windows)");
                using var body=await ReadPage(client,request,timeout.Token).ConfigureAwait(false);
                var root=body.RootElement;
                ct.ThrowIfCancellationRequested();
                if(root.GetProperty("id").GetInt32()!=subject||root.GetProperty("type").GetInt32() is not (2 or 6))return "";
                return await BangumiSynopsis.SelectSeasonAsync(subject,root,translate,ct).ConfigureAwait(false);
            }
            // ep is relative to this subject. sort can span seasons, and neither array
            // order nor the order in which videos were published identifies an episode.
            return await ReadEpisode(client,subject,episode.Value,ct,translate,
                production?Store.CleanAniChOverview(secondary):"").ConfigureAwait(false);
        }catch(EpisodeSynopsisException ex){
            ct.ThrowIfCancellationRequested();
            if(!production)return "";
            ex.Subject=subject;
            throw;
        }
        catch(OperationCanceledException)when(!ct.IsCancellationRequested){
            if(production&&episode!=null)throw new EpisodeSynopsisException(EpisodeSynopsisProblem.Timeout){Subject=subject};
            return "";
        }
        catch(Exception ex)when(ex is InvalidDataException or IOException or TimeoutException or HttpRequestException or
            JsonException or InvalidOperationException or KeyNotFoundException or FormatException or OverflowException){
            ct.ThrowIfCancellationRequested();
            if(production&&episode!=null){
                var issue=ex is TimeoutException?EpisodeSynopsisProblem.Timeout:
                    WatchNetworkRecovery.ConnectionRefused(ex)?EpisodeSynopsisProblem.Refused:
                    ex is IOException or HttpRequestException?EpisodeSynopsisProblem.Network:EpisodeSynopsisProblem.Response;
                throw new EpisodeSynopsisException(issue,ex){Subject=subject};
            }
            return "";
        }
    }
}

public sealed partial class NativeCreator {
    readonly Func<int,int?,CancellationToken,Task<string>>? SynopsisLookup=BangumiSynopsis.LookupAsync;
    internal async Task<string> SeasonSummaryAsync(int subject,CancellationToken ct){
        var text=SynopsisLookup==null?"":await SynopsisLookup(subject,null,ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        var chinese=BangumiSynopsis.ChineseSeasonText(text);
        return chinese==""?BangumiSynopsis.ReviewedSeason(subject):chinese;
    }
    internal static object SeasonBody(string title,string summary,string cover)=>new{
        title,desc=BangumiSynopsis.RequiredSeason(summary),cover,isEnd=0,season_price=0,captcha_token=""
    };
}
