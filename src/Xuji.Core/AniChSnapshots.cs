using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Xuji.Core;

/// <summary>AniCh 1.0.0 metadata only: decoded search page and current episode from detail.</summary>
public static class AniChSnapshots
{
    const int Limit = 4 * 1024 * 1024;

    static T Read<T>(string json, Func<JsonElement, T> parse)
    {
        if (string.IsNullOrWhiteSpace(json) || json.Length > Limit || Encoding.UTF8.GetByteCount(json) > Limit)
            throw new InvalidDataException("AniCh 快照不能为空或超过 4 MiB。");
        try
        {
            using var doc = JsonDocument.Parse(json.TrimStart('\uFEFF'),
                new JsonDocumentOptions { MaxDepth = 6, AllowDuplicateProperties = false });
            return parse(doc.RootElement);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException)
        {
            throw new InvalidDataException("AniCh 快照损坏、层级过深或字段重复。", ex);
        }
    }

    static void Fields(JsonElement row, params ReadOnlySpan<string> allowed)
    {
        if (row.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("请选择 AniCh 元数据 JSON 对象。");
        foreach (var field in row.EnumerateObject())
            if (!allowed.Contains(field.Name))
                throw new InvalidDataException("AniCh 快照含未支持的字段，请仅导入搜索或详情元数据。");
    }

    static uint Number(JsonElement row, string field)
    {
        if (!row.TryGetProperty(field, out var item) || item.ValueKind != JsonValueKind.Number ||
            !item.TryGetUInt32(out uint value) || value == 0)
            throw new InvalidDataException($"AniCh 的 {field} 必须是正整数。");
        return value;
    }

    static AnimeSearchHit Identity(JsonElement row)
    {
        uint id = Number(row, "id");
        if (!row.TryGetProperty("title", out var value) || value.ValueKind != JsonValueKind.String ||
            value.GetString() is not { Length: > 0 and <= 512 } title || title != title.Trim() ||
            Regex.IsMatch(title, @"[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]|://"))
            throw new InvalidDataException("请核对 AniCh 作品标题，不可为空、含链接或不可见字符。");
        return new(title, "AniCh-" + id.ToString(CultureInfo.InvariantCulture));
    }

    public static AnimeSearchHit[] Search(string json) => Read(json, root =>
    {
        Fields(root, "data", "prev", "next");
        if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array ||
            data.GetArrayLength() is < 1 or > 500)
            throw new InvalidDataException("请选择含 1 至 500 条 data 记录的 AniCh 搜索解码 JSON。");
        var hits = new List<AnimeSearchHit>(data.GetArrayLength());
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in data.EnumerateArray())
        {
            Fields(item, "id", "title", "episode", "episodesTotal", "episodes_total", "status", "date", "image", "tagline");
            var hit = Identity(item);
            if (!seen.Add(hit.Link))
                throw new InvalidDataException("AniCh 搜索结果含重复作品 ID，请先核对。");
            hits.Add(hit);
        }
        return hits.ToArray();
    });

    public static EpisodePack Detail(SourceCandidate hit, string json) => Read(json, root =>
    {
        // The separate episodes message contains no work ID. Never attach a caller's ID to it.
        Fields(root, "id", "title", "episode", "episodes_total", "status", "airdate", "image", "genres",
            "marks", "rating", "overview");
        var work = Identity(root);
        if (hit is not { Source: "AniCh", Bound: true, Verdict: "精确" or "待确认", Season: >= 1 and <= 9999 } ||
            hit.Link != work.Link || hit.Title != work.Title)
            throw new InvalidDataException("AniCh 详情与已核准的作品 ID 或标题不一致，请重新选择。");
        uint episode = Number(root, "episode");
        uint? total = root.TryGetProperty("episodes_total", out _) ? Number(root, "episodes_total") : null;
        if (episode > 99999 || total < episode)
            throw new InvalidDataException("AniCh 更新集号超出范围或超过总集数。");
        if (root.TryGetProperty("status", out var status))
        {
            bool consistent = status.ValueKind == JsonValueKind.String && status.GetString() switch
            {
                "standard" => true,
                "released" => episode == 1 && total is null or 1,
                "finale" => total == episode,
                _ => false
            };
            if (!consistent)
                throw new InvalidDataException("AniCh 状态未知或与更新集号不符。");
        }
        return new EpisodePack("AniCh", work.Link, work.Title, hit.Season, [new("更新集", [(int)episode])]);
    });
}
