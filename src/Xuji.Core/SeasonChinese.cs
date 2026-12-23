using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Xuji.Core;

public static partial class BangumiSynopsis {
    // Reviewed Chinese synopses for titles whose Bangumi summary is Japanese.
    // Keep the subject ID as the key so sequels and remakes never share a plot.
    internal static string ReviewedSeason(int subject)=>LocalChinese.Value.GetValueOrDefault(subject,"");

    static readonly Lazy<Dictionary<int,string>> LocalChinese=new(()=>{
        using var stream=typeof(BangumiSynopsis).Assembly.GetManifestResourceStream("Xuji.Chinese.SeasonSynopses.json")!;
        return JsonSerializer.Deserialize<Dictionary<int,string>>(stream,new JsonSerializerOptions{AllowDuplicateProperties=false})??[];
    });

    internal static string RequiredSeason(string? text){
        var summary=ChineseSeasonText(text);
        return summary.Length>0?summary:throw new InvalidDataException("暂未取得可用的中文剧情简介，本轮不创建合集。");
    }

    static string ChineseParagraphs(string? source){
        if(string.IsNullOrWhiteSpace(source)||source.Length>64000)return "";
        var plain=ChineseSeasonText(source);
        if(plain.Length>0)return plain;
        // An introduction may contain a full Japanese and Chinese version. Do
        // not truncate before choosing the language or strip kana out of prose.
        var paragraphs=Regex.Split(source.ReplaceLineEndings("\n"),@"\n\s*\n");
        var chinese=paragraphs.Select(ChineseSeasonText).Where(p=>p.Length>=12&&
            Regex.IsMatch(p,@"[的了着在与为让将和这却于从被过后他们她个]")&&p.IndexOfAny(['。','！','？','，'])>=0);
        return Clean(string.Join("\n\n",chinese),SeasonLimit);
    }

    internal static async Task<string> SelectSeasonAsync(int subject,JsonElement root,
        Func<string,CancellationToken,Task<string>>? translate,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        string Text(string property)=>root.TryGetProperty(property,out var x)&&x.ValueKind==JsonValueKind.String?x.GetString()??"":"";
        foreach(var field in new[]{"summary_cn","summary_zh_cn","summary_zh","summary"}){
            var text=ChineseParagraphs(Text(field));
            if(text.Length>0)return text;
        }
        if(ReviewedSeason(subject) is {Length:>0} reviewed)return reviewed;
        var source=Text("summary");
        if(translate!=null&&!string.IsNullOrWhiteSpace(source)){
            var value=await translate(source,ct).ConfigureAwait(false);
            var translated=ChineseSeasonText(PlotGlossary.Apply(subject,source,value));
            ct.ThrowIfCancellationRequested();
            return translated;
        }
        // Metadata only. Never borrow the plot from a similarly named season.
        var title=ChineseSeasonText(Text("name_cn"));
        if(title==""||title.Length>150||!DateOnly.TryParseExact(Text("date"),"yyyy-MM-dd",CultureInfo.InvariantCulture,
            DateTimeStyles.None,out var day))return "";
        var type=Text("platform") switch{
            "TV"=>"电视动画","剧场版" or "劇場版"=>"动画电影","WEB"=>"网络动画",
            "OVA"=>"OVA 动画","TV特摄" or "特摄"=>"特摄剧",_=>""
        };
        if(type==""||root.GetProperty("type").GetInt32()!=2&&type!="特摄剧")return "";
        var debut=type=="动画电影"?"上映":type=="OVA 动画"?"发行":"开播";
        return $"《{title}》是于{day.Year}年{day.Month}月{day.Day}日{debut}的{type}。";
    }
}
