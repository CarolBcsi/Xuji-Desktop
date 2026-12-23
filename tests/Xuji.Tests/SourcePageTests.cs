using System.Text.Json;
using Xuji.Core;

public static class SourcePageTests
{
    public static Task Run(string temp, Action<bool,string> check)
    {
        const string url = "https://example.invalid/voddetail/12.html";
        static string Page(string link, string title = "星空") => JsonSerializer.Serialize(new[] { new { title, link } });
        static string Pair(string a, string b) => a[..^1] + "," + b[1..];
        void Reject(string input, string why)
        {
            try { SourcePage.Parse(input); }
            catch (InvalidDataException) { check(true, "SourcePage rejects " + why); return; }
            check(false, "SourcePage rejects " + why);
        }
        var results = SourcePage.Parse("\uFEFF" + Pair(Page(url, " 星空 "), Page("https://EXAMPLE.invalid/13")));
        check(results.SequenceEqual([new AnimeSearchHit("星空",url), new AnimeSearchHit("星空","https://example.invalid/13")]),
            "SourcePage preserves same-title works for manual review, order and canonical host");
        Reject("", "empty input");
        Reject("[]", "empty snapshot");
        Reject("""[{"title":"甲","title":"乙","link":"https://example.invalid/1"}]""", "duplicate fields");
        Reject("""[{"title":42,"link":"https://example.invalid/1"}]""", "non-text name");
        Reject("""[{"title":"甲","link":"https://example.invalid/1","headers":"extra"}]""", "unknown fields");
        Reject(Page(url, "  "), "blank name");
        Reject(Page(url, "abc\u202Edef"), "bidi override");
        Reject(Page(url, new string('a',513)), "long title");
        Reject(Pair(Page(url),Page(url + "/", "其他")), "ambiguous repeated detail");
        Reject(Pair(Page(url),Page("https://other.invalid/13")), "mixed host");
        Reject(Pair(Page(url),Page("https://example.invalid/13?token=example")), "partial batch with query");
        Reject(Page("https://user@example.invalid/1"), "userinfo");
        Reject(Page("https://example.invalid/path%3Ftoken"), "encoded delimiter");
        Reject(Page("https://example.invalid/../2"), "path traversal");
        Reject(Page("https://127.0.0.1/12"), "loopback");
        Reject(Page("file:///abc"), "local URL");
        Reject(Page("https://example.invalid/1.MP4"), "direct media");
        Reject(Page("https://example.invalid/1.m3u8"), "playlist");
        Reject(JsonSerializer.Serialize(Enumerable.Range(0,2001).Select(i=>new { title="星", link="https://example.invalid/"+i })), "too many rows");
        Reject("[" + new string('星',1500000) + "]", "oversized UTF8 document");
        return Task.CompletedTask;
    }
}
