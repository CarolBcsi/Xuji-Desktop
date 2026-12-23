using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Xuji.Core;

/// <summary>Inert search metadata exchange, not a transport or a media URL resolver.</summary>
public static class SourcePage
{
    const int MaxBytes = 4 * 1024 * 1024;
    static readonly JsonDocumentOptions Options = new() { MaxDepth = 2, AllowDuplicateProperties = false };

    // Deliberately small portable subset: plain, public detail paths only.
    static readonly Regex Detail = new(
        @"\Ahttps://(?:[a-z0-9-]+\.)+[a-z]+(?:/[a-z0-9_-]+)+(?:\.html?)?/?\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    public static AnimeSearchHit[] Parse(string json)
    {
        if (string.IsNullOrWhiteSpace(json) || json.Length > MaxBytes || Encoding.UTF8.GetByteCount(json) > MaxBytes)
            throw new InvalidDataException("搜索结果不能为空或超过 4 MiB。");
        try
        {
            using var doc = JsonDocument.Parse(json.TrimStart('\uFEFF'), Options);
            var rows = doc.RootElement;
            if (rows.ValueKind != JsonValueKind.Array || rows.GetArrayLength() is < 1 or > 2000)
                throw new InvalidDataException("请提供 1 至 2000 条搜索结果的 JSON 数组。");
            var hits = new List<AnimeSearchHit>(rows.GetArrayLength());
            var links = new HashSet<string>(StringComparer.Ordinal);
            string? host = null;
            foreach (var row in rows.EnumerateArray())
            {
                if (row.ValueKind != JsonValueKind.Object || row.EnumerateObject().Count() != 2 ||
                    !row.TryGetProperty("title", out var name) || name.ValueKind != JsonValueKind.String ||
                    !row.TryGetProperty("link", out var link) || link.ValueKind != JsonValueKind.String)
                    throw new InvalidDataException("每条搜索结果仅接受 title 和 link 两个字符串字段。");
                string title = name.GetString()!;
                if (title.Length is 0 or > 512 || string.IsNullOrWhiteSpace(title) ||
                    title.Any(char.IsControl) || Regex.IsMatch(title, @"[\p{Cf}\p{Zl}\p{Zp}]"))
                    throw new InvalidDataException("搜索标题为空、超长或含不可见控制字符。");
                string raw = link.GetString()!;
                if (raw.Length > 2048 || !raw.All(char.IsAscii) || !Detail.IsMatch(raw) ||
                    !Uri.TryCreate(raw, UriKind.Absolute, out var uri) || uri.IsLoopback ||
                    uri.HostNameType != UriHostNameType.Dns || uri.Host.EndsWith(".local", StringComparison.Ordinal) ||
                    uri.Host.EndsWith(".localhost", StringComparison.Ordinal))
                    throw new InvalidDataException("仅接受无凭据、无参数的 HTTPS 详情页，不接受媒体链接。");
                host ??= uri.Host;
                if (host != uri.Host || !links.Add(uri.AbsoluteUri.TrimEnd('/')))
                    throw new InvalidDataException("同一来源不得混合域名或重复详情页，请核对后重新导入。");
                // Preserve distinct works with the same name for explicit disambiguation.
                hits.Add(new(title.Trim(), uri.AbsoluteUri));
            }
            return hits.ToArray();
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException)
        {
            throw new InvalidDataException("搜索结果 JSON 损坏、嵌套过深或含重复字段。", ex);
        }
    }
}
