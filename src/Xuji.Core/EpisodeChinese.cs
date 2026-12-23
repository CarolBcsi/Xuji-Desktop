using System.Text.Json;
using System.Text.RegularExpressions;

namespace Xuji.Core;

// Only raised before a native upload is claimed. It must not be mistaken for
// "this episode does not have a synopsis" or for an uncertain posting receipt.
internal enum EpisodeSynopsisProblem { Timeout,Network,Refused,Response,Conflict,Translation,TooLong,InvalidText,Glossary }
internal sealed class EpisodeSynopsisException : IOException {
    internal int Subject {get;set;}
    internal string SafeReason {get;}
    internal EpisodeSynopsisException(EpisodeSynopsisProblem issue,Exception? cause=null)
        :this(issue switch{
            EpisodeSynopsisProblem.Timeout=>"读取 Bangumi 单集简介超时",
            EpisodeSynopsisProblem.Network=>"读取 Bangumi 单集简介时连接中断",
            EpisodeSynopsisProblem.Refused=>"读取 Bangumi 单集简介时连接被拒绝",
            EpisodeSynopsisProblem.Response when cause?.InnerException is HttpRequestException {StatusCode:{} code}
                =>$"Bangumi 单集接口返回 HTTP {(int)code}",
            EpisodeSynopsisProblem.Conflict=>"Bangumi 普通集编号或集号冲突",
            EpisodeSynopsisProblem.Translation=>"本集有外文简介，暂未取得完整中文译文",
            EpisodeSynopsisProblem.TooLong=>"本集简介过长",
            EpisodeSynopsisProblem.InvalidText=>"本集简介未通过中文核验",
            EpisodeSynopsisProblem.Glossary=>"无法读取本作译名表",
            _=>"Bangumi 分集资料不完整或格式异常"
        },cause){}
    // Only a fixed explanation or the numeric HTTP code may reach the event log.
    private EpisodeSynopsisException(string reason,Exception? cause):base(reason+"，未上传。",cause)=>SafeReason=reason;
}

public static partial class BangumiSynopsis {
    static readonly Regex CreditLine=new(
        @"^[\s#*■◆●▼【\[＜「]*(?:STAFF|CAST|スタッフ|キャスト|制作人员|製作人員|制作名单|製作名單|演职员表?|演職員表?|脚本|腳本|シナリオ|絵コンテ|コンテ|分镜|分鏡|演出|(?:総|總|副|总|主)?(?:作[画畫][監监]督|作[監监]|[監监]督)|导演|導演|编剧|編劇|美術監督|美术监督|原画|声优|声優|配音演员|配音演員|制作進行|演出助手|レイアウト監修|キャラクターデザイン|撮影監督|音響監督|アクション作画監督)(?:補佐|補助|补佐|補|協力|協力者|助理|助手|辅佐|補完|修正|監修)?(?:[\s:：／/・·】\]＞」\-]|$)",
        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
    static readonly Regex StaffField=new(
        @"^[\s#*■◆●▼【\[＜「]*(?:[\p{L}\p{Nd}･・＆&/／+\-（）() ]{1,28})[：:]",
        RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
    static readonly Regex LanguageLabel=new(
        @"^(?:【(?:中文|简中|简体中文|繁体中文|日文|日语|英文)】|(?:中文|简中|简体中文|繁体中文|日文|日语|英文|剧情简介|あらすじ)[：:])\s*",
        RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
    static readonly Regex HeadingOnly=new(
        @"^(?:(?:下|上|本|前|次)一?[话話集回](?:预告|予告|回顾)?|第[〇零一二三四五六七八九十百0-9０-９]+[话話集回]|(?:剧情)?简介|あらすじ|制作名单|中文|日文|原文|翻译|预告|待补|暂无|暂无简介|暂无剧情简介|无简介|暂无介绍|なし|N/A|未填写|未提供|待更新)[ ：:。.!！…]*$",
        RegexOptions.CultureInvariant|RegexOptions.IgnoreCase|RegexOptions.NonBacktracking);
    static string Plot(string? raw){
        if(string.IsNullOrWhiteSpace(raw))return "";
        if(raw.Length>64000)throw new EpisodeSynopsisException(EpisodeSynopsisProblem.TooLong);
        var lines=new List<string>();
        bool credits=false;
        foreach(var source in raw.ReplaceLineEndings("\n").Split('\n')){
            var line=source.Trim();
            if(CreditLine.IsMatch(line)||credits&&!LanguageLabel.IsMatch(line)&&StaffField.IsMatch(line)){
                credits=true;
                continue;
            }
            // Unlabelled names may continue a credits row. Do not consume
            // prose merely because the preceding line was a credit.
            if(credits&&line.Length>0&&!LanguageLabel.IsMatch(line)&&
                Regex.IsMatch(line,@"^[\p{L}·]{1,12}(?:[ 　,、／/]+[\p{L}·]{1,12})+$")&&
                !Regex.IsMatch(line,@"[的了他们和在为へをはがに]"))continue;
            credits=false;
            line=LanguageLabel.Replace(line,"");
            if(HeadingOnly.IsMatch(line))continue;
            lines.Add(line);
        }
        var value=Clean(string.Join('\n',lines),64000);
        return value.Any(char.IsLetterOrDigit)?value:"";
    }
    internal static string ChineseEpisodeText(string? text){
        if(!ChineseMachineTranslation.IsChinese(text))return "";
        var simplified=SourceMatching.Simplify(text!);
        return Clean(simplified,EpisodeLimit);
    }
    internal static string CheckedEpisodeText(string? text){
        if(string.IsNullOrWhiteSpace(text))return "";
        var chinese=ChineseEpisodeText(text);
        return chinese.Length>0?chinese:throw new EpisodeSynopsisException(EpisodeSynopsisProblem.InvalidText);
    }

    internal static (string Chinese,string Foreign) EpisodeInput(JsonElement row,bool requireField){
        string original="",bilingual="";
        bool present=false;
        foreach(var name in new[]{"desc_cn","desc_zh_cn","desc_zh","description_cn","summary_cn","desc","description"}){
            if(!row.TryGetProperty(name,out var field))continue;
            present=true;
            if(field.ValueKind is JsonValueKind.Null)continue;
            if(field.ValueKind!=JsonValueKind.String)throw new EpisodeSynopsisException(EpisodeSynopsisProblem.Response);
            var plot=Plot(field.GetString());
            if(plot.Length==0)continue;
            if(original.Length==0||name=="desc")original=plot;
            var whole=ChineseEpisodeText(plot);
            if(whole.Length>0)return (whole,"");
            // Never turn Japanese writing into apparent Chinese by stripping kana.
            // Only take self-contained Chinese lines from a bilingual entry.
            var paragraphs=plot.Split('\n').Select(ChineseEpisodeText)
                .Where(p=>p.Length>=4&&p.IndexOfAny(['。','！','？','，','…','!','?'])>=0);
            var chinese=Clean(string.Join('\n',paragraphs),EpisodeLimit);
            if(chinese.Length>bilingual.Length)bilingual=chinese;
        }
        if(!present&&requireField)throw new EpisodeSynopsisException(EpisodeSynopsisProblem.Response);
        return bilingual.Length>0?(bilingual,""):("",original);
    }
    internal static async Task<string> SelectEpisodeAsync(JsonElement row,
        Func<string,CancellationToken,Task<string>>? translate,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        var (chinese,original)=EpisodeInput(row,translate!=null);
        if(chinese.Length>0)return chinese;
        if(original.Length==0||translate==null)return "";
        var translated=await translate(original,ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        int subject=row.TryGetProperty("subject_id",out var id)&&id.ValueKind==JsonValueKind.Number&&id.TryGetInt32(out int n)?n:0;
        return TranslatedEpisode(subject,original,translated);
    }

    internal static string TranslatedEpisode(int subject,string original,string translated){
        string result;
        try{result=ChineseEpisodeText(PlotGlossary.Apply(subject,original,translated));}
        catch(Exception ex)when(ex is InvalidDataException or IOException or UnauthorizedAccessException){
            throw new EpisodeSynopsisException(EpisodeSynopsisProblem.Glossary,ex);
        }
        if(result.Length==0)throw new EpisodeSynopsisException(EpisodeSynopsisProblem.Translation);
        return result;
    }
}
