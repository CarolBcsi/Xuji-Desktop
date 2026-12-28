using System.Globalization;
using System.Text.RegularExpressions;

namespace Xuji.Core;

public sealed partial class NativeCreator {
    // Parse once at the time of the refusal. Re-reading a persisted gate or
    // handling the same exception after midnight must not move "tomorrow".
    static readonly object quotaDeadlineKey=new();
    internal static DateTimeOffset? QuotaDeadline(Exception refusal)=>
        DailyQuotaReached(refusal)&&refusal.Data[quotaDeadlineKey] is DateTimeOffset date?date:null;

    // Only a single explicit retry/reset time on a confirmed daily response.
    // A bare weekday, an example, a clock without a date or a range is not
    // evidence that uploads will be permitted at midnight.
    internal static DateTimeOffset? DailyRetryAt(string message,DateTimeOffset received){
        if(message.Length is 0 or >512)return null;
        var text=Regex.Replace(message.Trim(),@"\s+"," ").Replace('：',':');
        if(new[]{"示例","例如","预计","可能","暂不","不可","不能","UTC","GMT","当地时间","时区","美东","太平洋时间"}
            .Any(word=>text.Contains(word,StringComparison.OrdinalIgnoreCase)))return null;
        const string date=@"(?<day>明天|明日|次日|今天|今日|当日|[0-9]{4}年[0-9]{1,2}月[0-9]{1,2}日|[0-9]{4}[-/][0-9]{1,2}[-/][0-9]{1,2}(?= ))";
        const string clock=@"(?<h>[0-9]{1,2})(?::(?<m>[0-9]{2})(?::(?<s>[0-9]{2}))?|[点时](?:整|(?<m>[0-9]{1,2})分(?:(?<s>[0-9]{1,2})秒)?)?)";
        const string action=@" *(?:之?后|起)? *(?:即可|可|请)?(?:重新|继续|自动)?(?:再试|重试|再尝试|再(?:次)?(?:投稿|上传|提交|发布)|投稿|上传|提交|发布|(?:投稿)?(?:额度|次数)?(?:刷新|重置|恢复)|解除限制|恢复(?:投稿|上传|提交|发布|额度))[。！!.]*$";
        var match=Regex.Match(text,date+@" *(?:北京时间 *)?"+clock+action,RegexOptions.CultureInvariant);
        if(!match.Success)return null;
        var prefix=text[..match.Index];
        if(Regex.IsMatch(prefix,@"[0-9][:点时]|[0-9]{4}[-/年]|明天|明日|次日|[0-9]$|不允许|不得",RegexOptions.CultureInvariant))return null;
        var zone=TimeSpan.FromHours(8);
        var day=received.ToOffset(zone).Date;
        switch(match.Groups["day"].Value){
            case "明日":case "明天":case "次日":day=day.AddDays(1);break;
            case "今天":case "今日":case "当日":break;
            default:
                var value=match.Groups["day"].Value;
                if(!DateTime.TryParseExact(value,["yyyy-M-d","yyyy/M/d","yyyy年M月d日"],CultureInfo.InvariantCulture,
                    DateTimeStyles.None,out day))return null;
                break;
        }
        int Number(string key)=>match.Groups[key].Success?int.Parse(match.Groups[key].Value,CultureInfo.InvariantCulture):0;
        int h=Number("h"),m=Number("m"),s=Number("s");
        if(h>23||m>59||s>59)return null;
        if(day.Year<received.Year-1)return null;
        var due=new DateTimeOffset(day.Year,day.Month,day.Day,h,m,s,zone).ToUniversalTime();
        return due>received?due:null;
    }
}
