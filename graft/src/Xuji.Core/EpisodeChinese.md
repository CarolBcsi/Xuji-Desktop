# src/Xuji.Core/EpisodeChinese.cs

- EpisodeSynopsisProblem · enum · L8-L8 — internal enum EpisodeSynopsisProblem { Timeout,Network,Refused,Response,Conflict,Translation,TooLong,InvalidText,Glossary }
- EpisodeSynopsisException · class · L9-L28 — internal sealed class EpisodeSynopsisException : IOException
- Subject · variable · L10-L10 — internal int Subject {get;set;}
- SafeReason · variable · L11-L11 — internal string SafeReason {get;}
- EpisodeSynopsisException · method · L12-L25 — internal EpisodeSynopsisException(EpisodeSynopsisProblem issue,Exception? cause=null)
- EpisodeSynopsisException · method · L27-L27 — private EpisodeSynopsisException(string reason,Exception? cause):base(reason+"，未上传。",cause)=>SafeReason=reason;
- BangumiSynopsis · class · L30-L122 — public static partial class BangumiSynopsis
- Plot · method · L43-L66 — static string Plot(string? raw)
- ChineseEpisodeText · method · L67-L71 — internal static string ChineseEpisodeText(string? text)
- CheckedEpisodeText · method · L72-L76 — internal static string CheckedEpisodeText(string? text)
- EpisodeInput · method · L78-L100 — internal static (string Chinese,string Foreign) EpisodeInput(JsonElement row,bool requireField)
- SelectEpisodeAsync · method · L101-L111 — internal static async Task<string> SelectEpisodeAsync(JsonElement row,
- TranslatedEpisode · method · L113-L121 — internal static string TranslatedEpisode(int subject,string original,string translated)
