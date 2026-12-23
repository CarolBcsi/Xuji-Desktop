using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Xuji.Core;

public sealed record EditionMark(string Language,bool Extra,string Reason);

// Metadata hints, not evidence that a media stream actually contains subtitles.
public static class EditionTags {
    // A language hint describes a release, not whether a media grant exists.
    // Apply the same extra/preview checks during selection and receipt replay.
    internal static EditionMark ForAttachment(string title,string label,string url){
        var file=Uri.UnescapeDataString(new Uri(url).Segments[^1]);
        var mark=Classify(title,label);
        var fromFile=Classify("",file);
        if(mark.Extra||fromFile.Extra||Regex.IsMatch(label+" "+file,
            @"(?:^|[^A-Za-z0-9])(?:OP|ED|OVA|OAD|SP|TRAILER|PV)[0-9]*(?:$|[^A-Za-z0-9])|番外|片段|预告|預告|花絮|特典",
            RegexOptions.IgnoreCase|RegexOptions.CultureInvariant|RegexOptions.NonBacktracking))
            return new(mark.Language,true,"疑似非正片");
        if(mark.Language=="未知")return fromFile;
        if(fromFile.Language=="未知")return mark;
        if(mark.Language=="冲突"||fromFile.Language=="冲突")return new("冲突",false,"字幕标记不明确");
        return Classify(mark.Language,fromFile.Language);
    }
    const int Simplified=1,Traditional=2,Dual=Simplified|Traditional;
    const int Limit=4096;
    static readonly Regex Both=new(@"[简簡](?:中|体|體)?[ /+&、・_-]{0,3}繁|繁(?:中|体|體)?[ /+&、・_-]{0,3}[简簡]");
    static readonly Regex Hans=new(@"[简簡][中体體]|(?<![A-Z0-9])(?:CHS|ZH[-_]HANS|GB)(?![A-Z0-9])");
    static readonly Regex Hant=new(@"繁[中体體]|(?<![A-Z0-9])(?:CHT|ZH[-_]HANT|BIG5)(?![A-Z0-9])");
    static readonly Regex Storage=new(@"[0-9] +GB(?![A-Z0-9])");
    static readonly Regex Negated=new(@"(?:[无無](?:字幕|字版)|生肉|NO[ _-]?SUBS?\b)|(?:无|無|非|不含|没有|沒有|缺少|不提供|不支持|不带|不帶|NO\b|WITHOUT\b)[ :：_-]{0,5}(?:[简簡繁]|CHS|CHT|ZH[-_]HAN[ST]|GB\b|BIG5)");
    static readonly Regex Bonus=new(
        @"(?<![A-Z0-9])(?:PV|NCOP|NCED)[0-9]{0,3}(?![A-Z0-9])|"+
        @"[预預]告片|[总總]集篇|(?:[预預]告|花絮|特典|[访訪][谈談])(?=$|[^\p{L}]|版|集|篇|映像|[简簡繁中])");

    static string? Prepare(string text){
        if(text==null||text.Length>Limit)return null;
        try{
            var value=text.Normalize(NormalizationForm.FormKC).ToUpperInvariant();
            if(value.Length>Limit)return null;
            foreach(var rune in value.EnumerateRunes()){
                if(Rune.GetUnicodeCategory(rune) is UnicodeCategory.Format or UnicodeCategory.Control
                    or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator or UnicodeCategory.Surrogate
                    ||rune.Value is 0x034F or >=0xFE00 and <=0xFE0F or >=0xE0100 and <=0xE01EF)return null;
            }
            return Storage.Replace(value," ");
        }catch(ArgumentException){return null;}
    }

    static int Language(string value){
        if(Both.IsMatch(value))return Dual;
        return (Hans.IsMatch(value)?Simplified:0)|(Hant.IsMatch(value)?Traditional:0);
    }

    public static EditionMark Classify(string title,string line){
        var name=Prepare(title);
        var track=Prepare(line);
        var extra=name!=null&&Bonus.IsMatch(name)||track!=null&&Bonus.IsMatch(track);
        if(name==null||track==null)return new("冲突",extra,"标签过长或含异常字符，请核对");
        if(Negated.IsMatch(name)||Negated.IsMatch(track))return new("冲突",extra,"含否定字幕标记，请核对");
        var a=Language(name);
        var b=Language(track);
        // Intersect independent declarations. A line can narrow a dual-language
        // title, but a contradictory declaration never silently wins.
        var common=a==0?b:b==0?a:a&b;
        var language=common switch{
            Simplified=>"简中",Traditional=>"繁中",Dual=>"简繁",
            _ when a!=0&&b!=0=>"冲突",_=>"未知"
        };
        var reason=language switch{
            "冲突"=>"标题与线路的字幕标记不一致",
            "未知"=>"未见明确简繁标记",
            _=>(a!=0&&b!=0?"标题与线路":a!=0?"标题":"线路")+"标记为"+language
        };
        return new(language,extra,extra?reason+" · 疑似非正片":reason);
    }
}
