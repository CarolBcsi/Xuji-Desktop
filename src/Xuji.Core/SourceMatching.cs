using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Runtime.InteropServices;

namespace Xuji.Core;

/// <summary>Conservative offline comparison of a single subject's names against provider results.</summary>
public static class SourceMatching
{
    private const string Exact = "精确", Review = "待确认", Conflict = "冲突", Miss = "不匹配";
    private static readonly Regex Suffix = new(
        @"(?:\s*[-:·]?\s*)(?:[\[(【]?\s*(?:第\s*(?<s>[0-9零一二三四五六七八九十两]+)\s*[季期]|(?:SEASON|S)\s*(?<s>[0-9]{1,3})|(?<y>(?:19|20)[0-9]{2})年?)\s*[\])】]?)$",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    internal readonly record struct Parts(string Key, int Season, int Year, bool Invalid, int Part=0);

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int LCMapStringEx(string locale, uint flags, string src, int length,
        [Out] char[]? destination, int capacity, IntPtr version, IntPtr reserved, IntPtr sort);

    internal static string Simplify(string text)
    {
        if (!OperatingSystem.IsWindows() || text.All(char.IsAscii)) return text;
        const uint simplifiedChinese = 0x02000000;
        int Map(char[]? buffer) => LCMapStringEx("zh-CN", simplifiedChinese, text, text.Length,
            buffer, buffer?.Length ?? 0, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        var length = Map(null);
        if (length <= 0) return text;
        var output = new char[length];
        return Map(output) == length ? new string(output) : text;
    }

    private static string Prepare(string text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 512) return "";
        try
        {
            var cleaned = text.Normalize(NormalizationForm.FormKC).Trim();
            // The same transliterated name may arrive with the CJK hyphenation
            // point (U+2027) on Bangumi and a middle dot on the platform.
            return Simplify(cleaned.Replace('‧','·')).ToUpperInvariant();
        }
        catch (ArgumentException) { return ""; }
    }

    // Keep significant punctuation such as +, !, /, #; these may distinguish sequels.
    private static string Compact(string text) =>
        new(text.Where(c => !char.IsWhiteSpace(c) && !"·・:—–-「」『』《》“”".Contains(c)).ToArray());

    public static string Normalize(string text) => Compact(Prepare(text));

    static readonly Regex PartSuffix=new(@"(?:第\s*(?<n>[0-9]{1,2})\s*(?:部分|クール)|(?:PART|COUR)\s*(?<n>[0-9]{1,2}))\s*$",
        RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
    static readonly Regex OrdinalSeason=new(@"\s+(FIRST|SECOND|THIRD|FOURTH)\s+SEASON$",
        RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
    static bool IsPart(string raw,Match m)=>m.Success&&m.Index>0&&
        (raw[m.Index]=='第'||!char.IsAsciiLetter(raw[m.Index-1]));
    internal static int Cour(string title)=>Parse(title).Part;
    internal static string PartSpelling(string title){
        var raw=Prepare(title);
        var m=PartSuffix.Match(raw);
        return IsPart(raw,m)?raw[..m.Index].TrimEnd()+" Part "+m.Groups["n"].Value:title;
    }

    private static int SeasonNumber(string value)
    {
        if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var n)) return n;
        const string digits = "零一二三四五六七八九";
        value = value.Replace('两', '二');
        if (value is "十") return 10;
        if (value.Length == 1) return digits.IndexOf(value[0]);
        var tens = value.Split('十');
        if (tens.Length != 2 || tens[0].Length > 1 || tens[1].Length > 1) return -1;
        var high = tens[0].Length == 0 ? 1 : digits.IndexOf(tens[0][0]);
        var low = tens[1].Length == 0 ? 0 : digits.IndexOf(tens[1][0]);
        return high <= 0 || low < 0 || (low == 0 && tens[1].Length > 0) ? -1 : high * 10 + low;
    }

    internal static Parts Parse(string text)
    {
        var raw = Prepare(text);
        int season = 0, year = 0, part = 0;
        bool invalid = false;
        while (raw.Length>0)
        {
            // A cour qualifies the season, never replaces it. Preserve the cour in
            // the key too, since older callers compare keys independently.
            var cour=PartSuffix.Match(raw);
            if(IsPart(raw,cour)){
                int n=int.Parse(cour.Groups["n"].Value,CultureInfo.InvariantCulture);
                invalid|=n==0||part!=0;
                part=n;
                raw=raw[..cour.Index].TrimEnd();
                continue;
            }
            var ordinal=OrdinalSeason.Match(raw);
            if(ordinal.Success&&ordinal.Index>0){
                int n=ordinal.Groups[1].Value switch{"FIRST"=>1,"SECOND"=>2,"THIRD"=>3,_=>4};
                invalid|=season!=0&&season!=n;
                season=n;
                raw=raw[..ordinal.Index].TrimEnd();
                continue;
            }
            var m=Suffix.Match(raw);
            if(!m.Success||m.Index==0)break;
            var token = m.Value.Trim().TrimStart('-', ':', '·').Trim();
            if (token.Length == 0) break;
            if ((token[0] == '(') != (token[^1] == ')') ||
                (token[0] == '[') != (token[^1] == ']') ||
                (token[0] == '【') != (token[^1] == '】')) break;
            // A number or S in a word may belong to the original name (e.g. 2046, NEWS2).
            if (m.Groups["y"].Success && char.IsDigit(raw[m.Index]) && !token.EndsWith('年')) break;
            if (raw[m.Index] == 'S' && char.IsAsciiLetter(raw[m.Index - 1])) break;
            if (m.Groups["s"].Success)
            {
                var n = SeasonNumber(m.Groups["s"].Value);
                invalid |= n <= 0 || (season != 0 && season != n);
                season = n;
            }
            else
            {
                int n = int.Parse(m.Groups["y"].Value, CultureInfo.InvariantCulture);
                invalid |= year != 0 && year != n;
                year = n;
            }
            raw = raw[..m.Index].TrimEnd();
        }
        var key=Compact(raw);
        return new(part==0||key==""?key:key+"PART"+part.ToString(CultureInfo.InvariantCulture),season,year,invalid,part);
    }

    public static string Classify(string title, string[] names, int season, int year)
    {
        var candidate = Parse(title);
        if (candidate.Key.Length == 0 || names is null || season < 0 || year < 0) return Miss;
        // A short alias naming the franchise cannot establish a match for another cour.
        var parts=names.Select(Cour).Where(n=>n>0).Distinct().ToArray();
        if(parts.Length>0&&(parts.Length!=1||Cour(title)!=parts[0]))return Miss;
        bool near = false, exact = false, review = false;
        foreach (var name in names)
        {
            var alias = Parse(name);
            if (alias.Key.Length == 0) continue;
            if (alias.Key != candidate.Key)
            {
                if (alias.Key.Contains(candidate.Key, StringComparison.Ordinal)
                    || candidate.Key.Contains(alias.Key, StringComparison.Ordinal))
                {
                    if (candidate.Invalid || Different(candidate.Season, season) || Different(candidate.Year, year)) return Conflict;
                    near = true;
                }
                continue;
            }
            static bool Different(int a, int b) => a > 0 && b > 0 && a != b;
            if (candidate.Invalid || alias.Invalid || Different(alias.Season, season) || Different(alias.Year, year)
                || Different(candidate.Season, season) || Different(candidate.Year, year)
                || Different(candidate.Season, alias.Season) || Different(candidate.Year, alias.Year)) return Conflict;
            int expectedSeason = season > 0 ? season : alias.Season;
            if ((candidate.Season == 0 && expectedSeason > 1) || (expectedSeason == 0 && candidate.Season > 1)
                || (candidate.Year > 0 && year == 0 && alias.Year == 0)) review = true;
            else exact = true;
        }
        return exact ? Exact : review || near ? Review : Miss;
    }

    /// <summary>Evaluate within a single provider; equal matches are never selected by list order.</summary>
    public static string[] ClassifyAll(string[] titles, string[] names, int season, int year)
    {
        var results = titles.Select(t => Classify(t, names, season, year)).ToArray();
        if (results.Count(r => r == Exact) > 1)
            for (int i = 0; i < results.Length; i++)
                if (results[i] == Exact) results[i] = Review;
        return results;
    }
}

