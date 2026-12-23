namespace Xuji.Core;

public static partial class BangumiSynopsis {
    // Compatibility for older season callers and injected offline transports.
    internal static async Task<string> TranslateJapaneseAsync(string source,CancellationToken ct)=>
        Clean(await ChineseMachineTranslation.TranslateAsync(source,ct).ConfigureAwait(false),SeasonLimit);

    internal static async Task<string> TranslateJapaneseAsync(HttpClient client,string source,CancellationToken ct)=>
        Clean(await new ChineseMachineTranslation.Service(client).TranslateAsync(source,ct).ConfigureAwait(false),SeasonLimit);
}
