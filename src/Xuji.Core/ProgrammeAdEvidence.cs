using System.Text;
using System.Text.RegularExpressions;

namespace Xuji.Core;

internal static partial class ProgrammeAd
{
    internal enum Confidence { None, Possible, Likely, Clear }
    internal readonly record struct Feature(Confidence Level, string Reason, int Zone = 0);

    // Marketing words, websites, a mention of gambling, or a fansub tag on their
    // own are not an advertisement. Require independent cues within a single
    // overlay (one line, or adjacent lines), not unrelated text across the frame.
    static readonly Regex Web = new(
        @"(?:HTTPS?[:：]|W{3}[.。·]|[A-Z0-9]{3,24}[.。·](?:C[0O]M|NET|ORG|VIP|TOP|BET|GAME|APP|CN|CC|TV|XYZ|INVALID)(?:[^A-Z0-9]|$))",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    static readonly Regex NumberOffer = new(
        @"(?:首充|首存|注册|存款|开户|充值|赠送|领取|红包|送|彩金|满)[¥￥$]?[\d]{2,}|[0-9]{2,}元(?:红包|现金|彩金|体验金)",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    internal static string Simplify(string source)
    {
        if (string.IsNullOrWhiteSpace(source)) return "";
        var normalized = SourceMatching.Simplify(source.Normalize(NormalizationForm.FormKC));
        return string.Concat(normalized.Where(c => !char.IsWhiteSpace(c))).ToUpperInvariant();
    }

    static bool Has(string t, params ReadOnlySpan<string> markers)
    {
        foreach (var m in markers)
            if (t.Contains(m, StringComparison.Ordinal)) return true;
        return false;
    }

    internal static Feature Classify(string t)
    {
        if (t.Length < 4 || Has(t, "反诈", "戒赌", "禁止赌博", "切勿", "远离赌博", "警惕", "谨防",
            "不要相信", "不要点击", "请勿", "拒绝赌博", "防范诈骗", "骗局", "举报赌博", "字幕组", "字幕制作"))
            return default;
        bool brand = Has(t, "新葡京", "澳门葡京", "威尼斯人", "金沙娱乐城", "开元棋牌", "真人荷官", "博彩平台", "在线赌场", "网络赌场",
            "体育博彩", "体育投注", "百家乐", "彩票投注平台", "棋牌娱乐", "澳门赌场", "电子游艺", "真人娱乐", "澳门永利");
        bool wager = brand || Has(t, "博彩", "下注", "投注", "赌场", "六合彩", "赌球", "赌注", "娱乐城", "购彩",
            "买球", "彩票", "棋牌", "CASINO", "SPORTSBET");
        bool offer = Has(t, "注册送", "注册即送", "首充", "首存", "首冲", "首储", "开户送", "充值送", "送彩金",
            "彩金", "返水", "投注返", "存款送", "充值返", "赠送体验金", "免费送", "新人红包", "新用户福利",
            "限时优惠", "注册领取", "免费领取", "领红包", "送现金", "独家优惠", "免费试玩") || NumberOffer.IsMatch(t);
        bool invite = Has(t, "立即注册", "扫码注册", "马上注册", "点击注册", "注册有礼", "点击下载", "扫码下载",
            "立即下载", "下载APP", "扫码领取", "扫码加", "扫码进入", "立即领取", "邀请码", "官方网址",
            "官方网站", "官方入口", "点击进入", "立即开户", "在线投注", "广告招商", "招募代理", "领取福利");
        bool site = Web.IsMatch(t);
        if (!site && Has(t, "我在", "我们去", "听说", "你说", "我说", "你知道", "被骗", "上当", "不要去", "你去过", "怎么会"))
            return default;
        if (wager && (offer || site || invite) || brand && Has(t, "官网", "注册即", "二维码"))
            return new(Confidence.Clear, "同一区域出现博彩推广和网址、邀约或奖励");
        if (offer && (site || invite))
            return new(Confidence.Clear, "同一区域出现奖励信息和推广入口");
        if (site && invite)
            return new(Confidence.Likely, "推广网址与注册、下载或招揽提示相邻");
        if (brand && Has(t, "会员专区", "线上游戏", "迎新活动", "在线代理", "娱乐热线", "专属福利"))
            return new(Confidence.Possible, "画面疑似娱乐场推广，缺少明确邀请或奖励信息");
        return default;
    }

    static int Zone(ProgrammeAdLine line) =>
        Math.Clamp((int)((line.Left + line.Right) * 1.5 / Width), 0, 2)
        + 3 * Math.Clamp((int)((line.Top + line.Bottom) * 1.5 / Height), 0, 2);

    static bool Adjacent(ProgrammeAdLine a, ProgrammeAdLine b)
    {
        var verticalGap = Math.Max(a.Top, b.Top) - Math.Min(a.Bottom, b.Bottom);
        var horizontalGap = Math.Max(a.Left, b.Left) - Math.Min(a.Right, b.Right);
        return verticalGap < Height * .09 && horizontalGap < Width * .075 &&
            (verticalGap < 0 || Math.Abs((a.Left + a.Right) - (b.Left + b.Right)) < Width * .45);
    }

    internal static Feature Measure(ProgrammeAdLine[] lines)
    {
        var texts = new string[lines.Length];
        var best = default(Feature);
        for (int i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            var text = texts[i] = Simplify(line.Text);
            var mark = Classify(text);
            if (mark.Level > best.Level) best = mark with { Zone = Zone(line) };
            if (best.Level == Confidence.Clear) return best;
            for (int j = Math.Max(0, i - 5); j < i; j++)
            {
                if (!Adjacent(lines[j], line)) continue;
                mark = Classify(texts[j] + text);
                if (mark.Level > best.Level) best = mark with { Zone = Zone(line) };
                if (best.Level == Confidence.Clear) return best;
            }
        }
        return best;
    }

    // Never persist OCR text. Only distinct, changing, lower-centre subtitle rows
    // contribute to language choice. A fixed centre watermark repeated throughout
    // a programme, a corner logo or the text of an ad cannot vote each frame.
    internal sealed class Captions
    {
        readonly List<(double Time, string Text)> candidates = [];
        readonly Dictionary<string, int> counts = new(StringComparer.Ordinal);

        internal void Read(double seconds, ProgrammeAdLine[] lines)
        {
            foreach (var line in lines)
            {
                if (line.Top < Height * .68 || line.Bottom > Height * .998 ||
                    line.Bottom - line.Top > Height * .14 ||
                    Math.Abs((line.Left + line.Right) / 2 - Width / 2) > Width * .15) continue;
                string text = string.Concat(line.Text.Where(c => !char.IsWhiteSpace(c)));
                if (text.Length is < 2 or > 90 || text.Count(c => c is >= '\u3400' and <= '\u9fff') < 2 ||
                    Web.IsMatch(text.ToUpperInvariant()) || Has(text, "字幕组", "字幕組", "制作组", "製作組", "官方", "翻译组", "翻譯組")) continue;
                if (counts.TryGetValue(text, out var count)) counts[text] = count + 1;
                else if (counts.Count < 4096)
                {
                    counts.Add(text, 1);
                    candidates.Add((seconds, text));
                }
            }
        }

        internal void Emit(Action<double, string> observe)
        {
            if (candidates.Count < 2) return;
            foreach (var row in candidates)
                if (counts[row.Text] <= 2) observe(row.Time, row.Text);
        }
    }
}
