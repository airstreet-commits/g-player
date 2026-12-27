using System.Text.Json;

namespace MuseVideoPlayer;

/// <summary>更新检查的纯逻辑（版本比较 / 更新源清单解析 / URL 校验），
/// 与 WPF、网络解耦，可独立单测。实际联网只发生在用户手动点击
/// 「检查更新」时（见 MainWindow.Update.cs），程序启动与播放期间
/// 绝不自动联网。</summary>
internal static class UpdateLogic
{
    /// <summary>内置更新源占位：当前没有官方更新服务器，默认为空 =
    /// 未配置。用户可在偏好设置里填自己的 https 更新清单地址，
    /// 格式见 installer/README-安装器与签名.md 的「更新源」一节。
    /// 示例（勿直接使用）：https://example.com/g-player/update.json</summary>
    public const string DefaultFeedUrl = "";

    /// <summary>更新清单（固定字段，见 installer 文档「更新源」）：
    /// schemaVersion/version/downloadUrl/sha256/publishedAt/notes。</summary>
    internal sealed record UpdateManifest(
        string Version, string? DownloadUrl, string? Notes,
        string? Sha256 = null, string? PublishedAt = null);

    /// <summary>客户端支持的最高清单 schema 版本；更高视为格式不受支持。</summary>
    public const int SupportedSchemaVersion = 1;

    /// <summary>下载地址主机白名单（更新源自身域名之外允许的已知下载域，
    /// 如 GitHub Releases 的跳转域）。白名单外地址拒绝打开。</summary>
    public static readonly string[] DownloadHostAllowlist =
    {
        "github.com",
        "objects.githubusercontent.com",
        "release-assets.githubusercontent.com"
    };

    /// <summary>下载地址是否可打开：https 且主机与更新源相同，
    /// 或在已知下载域白名单内。</summary>
    public static bool IsAllowedDownloadUrl(string? downloadUrl, string? feedUrl)
    {
        if (!IsValidHttpsUrl(downloadUrl)) return false;
        var host = new Uri(downloadUrl!.Trim()).Host;
        if (IsValidHttpsUrl(feedUrl) &&
            string.Equals(host, new Uri(feedUrl!.Trim()).Host,
                StringComparison.OrdinalIgnoreCase))
            return true;
        return DownloadHostAllowlist.Contains(
            host, StringComparer.OrdinalIgnoreCase);
    }

    internal enum UpdateDecision
    {
        Invalid,        // 清单或版本号无法解析
        UpToDate,       // 已是最新
        UpdateAvailable,// 有更新版本
        CurrentNewer    // 本地版本比更新源还新（开发版等）
    }

    /// <summary>更新源/下载地址只接受绝对 https URL（防明文劫持与
    /// file:/javascript: 等危险协议被当下载页打开）。</summary>
    public static bool IsValidHttpsUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        return Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)
               && uri.Scheme == Uri.UriSchemeHttps
               && !string.IsNullOrEmpty(uri.Host)
               && string.IsNullOrEmpty(uri.UserInfo)
               && uri.Port is >= 1 and <= 65535;
    }

    /// <summary>收敛用户填写的更新源：合法 https 原样（去首尾空白）保留，
    /// 其余一律清空为未配置，绝不把可疑地址存进 state.json 后再访问。</summary>
    public static string SanitizeFeedUrl(string? url) =>
        IsValidHttpsUrl(url) ? url!.Trim() : "";

    /// <summary>解析版本号：容忍前导 v、缺省段（1.3 = 1.3.0）、
    /// 四段版本与 -预发布后缀（1.3.0-beta &lt; 1.3.0）；+构建号后缀明确拒绝。</summary>
    public static bool TryParseVersion(
        string? text, out int[] parts, out string? prerelease)
    {
        parts = Array.Empty<int>();
        prerelease = null;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var s = text.Trim();
        if (s.StartsWith("v", StringComparison.OrdinalIgnoreCase))
            s = s[1..];
        var dash = s.IndexOf('-');
        if (dash >= 0)
        {
            prerelease = s[(dash + 1)..];
            s = s[..dash];
            if (prerelease.Length == 0 ||
                prerelease[0] == '.' || prerelease[^1] == '.' ||
                !prerelease.All(c => char.IsAsciiLetterOrDigit(c) ||
                                     c == '.' || c == '-'))
                return false;
        }
        var segments = s.Split('.');
        if (segments.Length is < 1 or > 4) return false;
        var parsed = new int[segments.Length];
        for (var i = 0; i < segments.Length; i++)
        {
            // 只接受纯数字段（拒绝 +构建号、空格、负数等花式写法）
            if (segments[i].Length == 0 ||
                !segments[i].All(char.IsAsciiDigit) ||
                !int.TryParse(segments[i], out parsed[i]))
                return false;
        }
        parts = parsed;
        return true;
    }

    /// <summary>比较两个版本号：&lt;0 表示 a 旧、0 相同、&gt;0 表示 a 新。
    /// 任一无法解析时返回 null（调用方按「无法判断」处理，不误报更新）。</summary>
    public static int? CompareVersions(string? a, string? b)
    {
        if (!TryParseVersion(a, out var pa, out var preA) ||
            !TryParseVersion(b, out var pb, out var preB))
            return null;
        for (var i = 0; i < Math.Max(pa.Length, pb.Length); i++)
        {
            var x = i < pa.Length ? pa[i] : 0;
            var y = i < pb.Length ? pb[i] : 0;
            if (x != y) return x.CompareTo(y);
        }
        // 数字段相同：正式版 > 预发布版；两个预发布按字典序粗排
        if (preA == null && preB == null) return 0;
        if (preA == null) return 1;
        if (preB == null) return -1;
        var segA = preA.Split('.');
        var segB = preB.Split('.');
        for (var i = 0; i < Math.Max(segA.Length, segB.Length); i++)
        {
            if (i >= segA.Length) return -1;
            if (i >= segB.Length) return 1;
            var aNumeric = int.TryParse(segA[i], out var na);
            var bNumeric = int.TryParse(segB[i], out var nb);
            var bothNumeric = aNumeric && bNumeric;
            var c = bothNumeric
                ? na.CompareTo(nb)
                : string.Compare(segA[i], segB[i],
                      StringComparison.OrdinalIgnoreCase);
            if (c != 0) return c;
        }
        return 0;
    }

    /// <summary>解析更新清单 JSON：
    /// {"version":"1.4.0","downloadUrl":"https://…","notes":"…"}
    /// downloadUrl 也可写 url；字段名大小写不敏感。版本号缺失/非法、
    /// downloadUrl 非 https 时整份清单作废（返回 null），不半信半疑。</summary>
    public static UpdateManifest? ParseManifest(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return null;
            string? Get(string name)
            {
                foreach (var prop in doc.RootElement.EnumerateObject())
                    if (string.Equals(prop.Name, name,
                            StringComparison.OrdinalIgnoreCase) &&
                        prop.Value.ValueKind == JsonValueKind.String)
                        return prop.Value.GetString();
                return null;
            }
            // schemaVersion 缺失按 1 处理；高于支持版本整份作废
            foreach (var prop in doc.RootElement.EnumerateObject())
                if (string.Equals(prop.Name, "schemaVersion",
                        StringComparison.OrdinalIgnoreCase))
                {
                    if (prop.Value.ValueKind != JsonValueKind.Number ||
                        !prop.Value.TryGetInt32(out var schema) ||
                        schema < 1 || schema > SupportedSchemaVersion)
                        return null;
                }
            var version = Get("version")?.Trim();
            if (!TryParseVersion(version, out _, out _)) return null;
            var download = Get("downloadUrl") ?? Get("url");
            if (download != null && !IsValidHttpsUrl(download))
                return null;
            var sha256 = Get("sha256")?.Trim().ToLowerInvariant();
            if (sha256 != null &&
                (sha256.Length != 64 || !sha256.All(char.IsAsciiHexDigit)))
                return null; // 校验值格式不对的清单不可信
            var publishedAt = Get("publishedAt")?.Trim();
            if (publishedAt is { Length: > 40 }) publishedAt = null;
            var notes = Get("notes")?.Trim();
            if (notes is { Length: > 2000 })
            {
                var cut = char.IsHighSurrogate(notes[1999]) ? 1999 : 2000;
                notes = notes[..cut] + "…";
            }
            return new UpdateManifest(
                version!, download?.Trim(),
                string.IsNullOrEmpty(notes) ? null : notes,
                sha256,
                string.IsNullOrEmpty(publishedAt) ? null : publishedAt);
        }
        catch { return null; /* 清单损坏/非 JSON 时按无更新处理 */ }
    }

    public static UpdateDecision Decide(string currentVersion,
        UpdateManifest? manifest)
    {
        if (manifest == null) return UpdateDecision.Invalid;
        var cmp = CompareVersions(manifest.Version, currentVersion);
        return cmp switch
        {
            null => UpdateDecision.Invalid,
            > 0 => UpdateDecision.UpdateAvailable,
            < 0 => UpdateDecision.CurrentNewer,
            _ => UpdateDecision.UpToDate
        };
    }
}
