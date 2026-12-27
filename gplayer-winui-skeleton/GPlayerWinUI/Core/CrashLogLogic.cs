namespace MuseVideoPlayer;

/// <summary>crash.log 轮转上限（纯逻辑，可独立单测）。
/// 崩溃日志无限追加会慢慢吃掉磁盘且含文件路径等本机信息，
/// 写入前把旧内容裁到上限内，只保留最近的尾部。</summary>
internal static class CrashLogLogic
{
    /// <summary>日志文件上限（字节量级，字符数近似）：512 KB。</summary>
    public const int MaxLogChars = 512 * 1024;

    /// <summary>裁剪后保留的尾部大小：上限的一半，给新条目留空间，
    /// 避免每次写入都触发裁剪。</summary>
    public const int KeepTailChars = MaxLogChars / 2;

    public const string TrimMarker = "[旧日志已轮转裁剪，只保留最近部分]\n";

    /// <summary>内容未超限原样返回；超限保留尾部 KeepTailChars，
    /// 并尽量从条目边界（空行后的 [时间] 行）切起，不留半条记录。</summary>
    public static string TrimToLimit(string? content)
    {
        if (string.IsNullOrEmpty(content) || content.Length <= MaxLogChars)
            return content ?? "";
        var tail = content[^KeepTailChars..];
        // 从尾部里找第一个条目开头（"\n["），丢掉被切断的半条
        var boundary = tail.IndexOf("\n[", StringComparison.Ordinal);
        if (boundary >= 0) tail = tail[(boundary + 1)..];
        return TrimMarker + tail;
    }
}
