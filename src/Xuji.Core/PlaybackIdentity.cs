using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Xuji.Core;

// A position belongs to a single response. Never blacklist the next work's #7,
// a language, an entire aggregator, or everyone behind the same media host.
internal static class PlaybackIdentity {
    static string ShortKey(string value)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)))[..16];
    static readonly Regex Untrusted=new(@"[\\/:?#&=@%]|\b(?:bearer|token|auth|cookie|session|sign|secret|password)\b|[a-z0-9_-]{27,}",
        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
    internal static string Safe(string? input,string fallback,int max=64){
        if(string.IsNullOrWhiteSpace(input)||input.Length>512||input.Any(char.IsControl)||Untrusted.IsMatch(input))return fallback;
        var s=input.Trim().Normalize(NormalizationForm.FormKC);
        return s.Length<=max&&input.Trim().Length<=max&&!Untrusted.IsMatch(s)?input.Trim():fallback;
    }
    static readonly Regex Language=new(@"(?:简体中文|簡體中文|繁體中文|繁体中文|简繁|簡繁|简中|簡中|繁中|简体|簡體|繁体|繁體|中文字幕|字幕|中字|\b(?:chs|cht|zh-hans|zh-hant|hls|mp4|m3u8|dash|flv)\b)",
        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
    // A final full-width question mark is common in show titles. Only allow
    // this punctuation at the end of an otherwise safe Chinese title.
    internal static string DisplayTitle(string? title){
        const string fallback="未命名作品";
        if(title is {Length:>1 and <=148}&&title.EndsWith('？')&&title.Any(c=>c is >= '一' and <= '鿿')){
            var stem=Safe(title[..^1],"",147);
            if(stem.Length!=0)return stem+"？";
        }
        return Safe(title,fallback,148);
    }
    static string Label(string? value){
        var label=Language.Replace(Safe(value,""),"").Trim(' ','·','-','_','|','[',']','(',')','【','】');
        return Regex.IsMatch(label,@"^(?:(?:原站|默认|默認|自动|自動|高清|超清|备用|備用|线路|線路|播放|源|视频|視頻|正片|中字|无名|標清|标清|1080[Pp]|720[Pp]|4[Kk])|[\d\p{P}\p{Z}])*$",
            RegexOptions.NonBacktracking)?"":label;
    }
    internal static string AniCh(AniChLine line){
        string origin=Label(line.Source),label=Label(line.Caption);
        if(origin.Length>0&&label.Length==0){
            var numbered=Language.Replace(Safe(line.Caption,""),"").Trim();
            if(Regex.IsMatch(numbered,@"^(?:线路|線路|通道|备用|備用|播放|源)\s*[一二三四五六七八九十\dA-Za-z]{1,5}$"))
                label=numbered;
        }
        // A named sub-provider may have several independently labelled routes.
        string name=origin.Length==0?label:label.Length==0||origin.Equals(label,StringComparison.OrdinalIgnoreCase)
            ?origin:origin+" · "+label;
        if(name.Length>0){
            if(name.Length>55)name=name[..34]+" · "+ShortKey(name);
            return "子源 "+name;
        }
        // Public four-field responses can contain nothing but a language tag.
        // In that case scope a hit to the media path, without storing a query or token.
        return "匿名线路 · 本集 "+ShortKey(line.Media is {} url&&url.AbsolutePath.Length>1?
            url.GetLeftPart(UriPartial.Path):line.Url);
    }
    internal static string Site(string line)=>Safe(line,"匿名线路 "+ShortKey(line));
}
