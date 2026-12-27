using System.IO;
using System.Text.RegularExpressions;

namespace MuseVideoPlayer;

/// <summary>按文件记忆的播放设置（音轨/字幕轨/延迟/画面/倍速/软解标记）。
/// 轨存流 Id 而非名称；null=未记忆该项，沿用全局偏好。
/// 隐私模式下不记录（调用方守卫），清除全部历史时一并清除。</summary>
public class FilePlaybackSettings
{
    public int? AudioTrackId { get; set; }
    public int? SubtitleTrackId { get; set; } // -1=关闭字幕
    public long? SubtitleDelayMs { get; set; }
    public long? AudioDelayMs { get; set; }
    public string? AspectMode { get; set; }
    public string? CropMode { get; set; }
    public int? Rotation { get; set; }
    public double? Rate { get; set; }
    public bool ForceSoftwareDecode { get; set; } // 硬解失败回退后标记
    public long UpdatedAtUnixMs { get; set; }

    public void Sanitize()
    {
        if (AudioTrackId is < -1 or > 10_000) AudioTrackId = null;
        if (SubtitleTrackId is < -1 or > 10_000) SubtitleTrackId = null;
        if (SubtitleDelayMs.HasValue)
            SubtitleDelayMs = Math.Clamp(SubtitleDelayMs.Value,
                -StageBLogic.DelayLimitMs, StageBLogic.DelayLimitMs);
        if (AudioDelayMs.HasValue)
            AudioDelayMs = Math.Clamp(AudioDelayMs.Value,
                -StageBLogic.DelayLimitMs, StageBLogic.DelayLimitMs);
        if (AspectMode != null && !StageBLogic.AspectModes.Contains(AspectMode))
            AspectMode = null;
        if (CropMode != null && !StageBLogic.CropModes.Contains(CropMode))
            CropMode = null;
        if (Rotation.HasValue && !StageBLogic.Rotations.Contains(Rotation.Value))
            Rotation = null;
        if (Rate.HasValue && (!double.IsFinite(Rate.Value) ||
                              Rate.Value < 0.25 || Rate.Value > 4))
            Rate = null;
        if (UpdatedAtUnixMs < 0) UpdatedAtUnixMs = 0;
    }
}

/// <summary>第1批提升的纯逻辑：均衡器、LRC 歌词、本地封面候选、
/// 按文件记忆收敛、进度悬停换算、配置备份轮转、硬解回退决策、
/// 中英双语核心文案。全部可独立单测，不依赖 WPF/LibVLC。</summary>
internal static partial class Batch1Logic
{
    // ---------- 十段均衡器 ----------

    public const int EqBandCount = 10;
    public const double EqMinDb = -20;
    public const double EqMaxDb = 20;

    /// <summary>LibVLC 十段中心频率（Hz），与 Equalizer.BandFrequency 对应。</summary>
    public static readonly int[] EqBandFrequencies =
        { 31, 62, 125, 250, 500, 1000, 2000, 4000, 8000, 16000 };

    public static string EqBandLabel(int index) =>
        index is >= 0 and < EqBandCount
            ? EqBandFrequencies[index] >= 1000
                ? $"{EqBandFrequencies[index] / 1000}k"
                : $"{EqBandFrequencies[index]}"
            : "";

    public static double ClampEqDb(double db) =>
        double.IsFinite(db) ? Math.Clamp(db, EqMinDb, EqMaxDb) : 0;

    /// <summary>均衡器增益数组收敛：长度补齐/截断到十段，逐段钳制，
    /// NaN/无穷回 0。旧 state.json 无此字段（null）时全零=平直。</summary>
    public static double[] SanitizeEqBands(double[]? bands)
    {
        var result = new double[EqBandCount];
        if (bands == null) return result;
        for (var i = 0; i < Math.Min(bands.Length, EqBandCount); i++)
            result[i] = ClampEqDb(bands[i]);
        return result;
    }

    public static bool IsFlatEq(double preamp, double[]? bands) =>
        ClampEqDb(preamp) == 0 && SanitizeEqBands(bands).All(b => b == 0);

    // ---------- LRC 歌词 ----------

    public sealed record LyricLine(long TimeMs, string Text);

    [GeneratedRegex(@"\[(\d{1,3}):(\d{1,2})(?:[.:](\d{1,3}))?\]")]
    private static partial Regex LrcTimeRegex();

    [GeneratedRegex(@"\[offset:\s*([+-]?\d+)\s*\]", RegexOptions.IgnoreCase)]
    private static partial Regex LrcOffsetRegex();

    /// <summary>解析 LRC：支持一行多时间戳、[offset:±ms]（正值=歌词提前，
    /// 与常见 LRC 约定一致：实际时间 = 戳 - offset）、元信息行忽略、
    /// 空文本行保留为空（间奏清屏）。结果按时间升序。</summary>
    public static List<LyricLine> ParseLrc(string? content)
    {
        var lines = new List<LyricLine>();
        if (string.IsNullOrWhiteSpace(content)) return lines;
        long offsetMs = 0;
        var offsetMatch = LrcOffsetRegex().Match(content);
        if (offsetMatch.Success &&
            long.TryParse(offsetMatch.Groups[1].Value, out var parsed))
            offsetMs = Math.Clamp(parsed, -60_000, 60_000);

        foreach (var raw in content.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            var matches = LrcTimeRegex().Matches(line);
            if (matches.Count == 0) continue; // 元信息/无戳行
            var text = LrcTimeRegex().Replace(line, "").Trim();
            foreach (Match m in matches)
            {
                if (!long.TryParse(m.Groups[1].Value, out var min) ||
                    !long.TryParse(m.Groups[2].Value, out var sec)) continue;
                long fracMs = 0;
                if (m.Groups[3].Success)
                {
                    var frac = m.Groups[3].Value;
                    fracMs = long.Parse(frac) * (frac.Length == 1 ? 100
                        : frac.Length == 2 ? 10 : 1);
                }
                var timeMs = Math.Max(0, (min * 60 + sec) * 1000 + fracMs - offsetMs);
                lines.Add(new LyricLine(timeMs, text));
            }
        }
        return lines.OrderBy(l => l.TimeMs).ToList();
    }

    /// <summary>当前歌词行下标（二分）：最后一个 TimeMs &lt;= now 的行；
    /// 第一行未到返回 -1。lines 须已按时间升序（ParseLrc 保证）。</summary>
    public static int CurrentLyricIndex(IReadOnlyList<LyricLine> lines, long nowMs)
    {
        int lo = 0, hi = lines.Count - 1, result = -1;
        while (lo <= hi)
        {
            var mid = (lo + hi) / 2;
            if (lines[mid].TimeMs <= nowMs) { result = mid; lo = mid + 1; }
            else hi = mid - 1;
        }
        return result;
    }

    // ---------- 本地封面 / 歌词候选 ----------

    /// <summary>同目录封面候选（按优先序）：同名图 > cover > folder > front。
    /// 调用方逐个 File.Exists 取第一个存在的。</summary>
    public static List<string> CoverCandidates(string mediaPath)
    {
        var dir = Path.GetDirectoryName(mediaPath) ?? "";
        var baseName = Path.GetFileNameWithoutExtension(mediaPath);
        var names = new List<string>();
        foreach (var stem in new[] { baseName, "cover", "folder", "front", "album" })
        foreach (var ext in new[] { ".jpg", ".jpeg", ".png", ".webp", ".bmp" })
            names.Add(Path.Combine(dir, stem + ext));
        return names;
    }

    public static List<string> LyricCandidates(string mediaPath)
    {
        var dir = Path.GetDirectoryName(mediaPath) ?? "";
        var baseName = Path.GetFileNameWithoutExtension(mediaPath);
        return new List<string>
        {
            Path.Combine(dir, baseName + ".lrc"),
            Path.Combine(dir, baseName + ".LRC")
        };
    }

    // ---------- 按文件记忆收敛 ----------

    public const int MaxFileSettings = 500;

    /// <summary>按文件设置表收敛：去空键、逐条 Sanitize、超上限按
    /// UpdatedAt 删最旧。返回收敛后的新表（不改入参引用语义外的内容）。</summary>
    public static Dictionary<string, FilePlaybackSettings> SanitizeFileSettings(
        Dictionary<string, FilePlaybackSettings>? table)
    {
        var result = new Dictionary<string, FilePlaybackSettings>(
            StringComparer.OrdinalIgnoreCase);
        if (table == null) return result;
        foreach (var (key, value) in table)
        {
            if (string.IsNullOrWhiteSpace(key) || value == null) continue;
            value.Sanitize();
            result[key] = value;
        }
        while (result.Count > MaxFileSettings)
        {
            var oldest = result.OrderBy(kv => kv.Value.UpdatedAtUnixMs)
                .First().Key;
            result.Remove(oldest);
        }
        return result;
    }

    // ---------- 进度条悬停时间 ----------

    /// <summary>悬停位置换算目标时间：fraction 钳 0..1，时长未知返回 null
    /// （不显示伪时间）。与点击跳转同一换算口径（值/1000*时长）。</summary>
    public static long? HoverTimeMs(double fraction, long lengthMs)
    {
        if (lengthMs <= 0 || !double.IsFinite(fraction)) return null;
        return (long)(Math.Clamp(fraction, 0, 1) * lengthMs);
    }

    // ---------- 配置备份轮转 ----------

    public const int ConfigBackupCount = 3;

    /// <summary>备份文件名：state.json.bak1（最新）.. bak3（最旧）。</summary>
    public static string ConfigBackupName(string stateFileName, int slot) =>
        $"{stateFileName}.bak{Math.Clamp(slot, 1, ConfigBackupCount)}";

    /// <summary>是否该轮转备份：距上次备份超过间隔才轮转，避免播放中
    /// 每 5 秒存断点时把三份备份刷成同一内容、失去回滚意义。</summary>
    public static bool ShouldRotateBackup(
        DateTime lastBackupUtc, DateTime nowUtc, TimeSpan interval) =>
        nowUtc - lastBackupUtc >= interval;

    // ---------- 硬解失败软解回退决策 ----------

    /// <summary>是否触发软解回退：硬解开着、本文件未标记软解、
    /// 本次播放未回退过、且确有失败信号（报错/Play 失败/超时未出画）。
    /// 纯音频无视频轨不回退（硬解与它无关）。</summary>
    public static bool ShouldFallbackToSoftware(
        bool hardwareEnabled, bool fileMarkedSoftware,
        bool alreadyFellBackThisPlay, bool hasVideoTrack, bool failureSignal) =>
        hardwareEnabled && !fileMarkedSoftware && !alreadyFellBackThisPlay &&
        hasVideoTrack && failureSignal;

    /// <summary>播放看门狗：开始播放后超过阈值仍无 Playing 事件且
    /// 处于 Opening/Buffering，视为硬解卡死信号。</summary>
    public static readonly TimeSpan PlaybackWatchdogTimeout =
        TimeSpan.FromSeconds(8);

    public static bool WatchdogExpired(
        DateTime playStartedUtc, DateTime nowUtc, bool playingSeen) =>
        !playingSeen && playStartedUtc != DateTime.MinValue &&
        nowUtc - playStartedUtc >= PlaybackWatchdogTimeout;

    // ---------- 跳转到指定时间 / 画面色彩 ----------

    /// <summary>解析时间输入：纯秒数、mm:ss、hh:mm:ss（分秒可带小数）。
    /// 非法返回 null。结果钳制非负。</summary>
    public static long? ParseTimeInput(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var parts = text.Trim().Split(':');
        if (parts.Length > 3) return null;
        double totalSeconds = 0;
        foreach (var part in parts)
        {
            if (!double.TryParse(part.Trim(),
                    System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out var value) || value < 0 || !double.IsFinite(value))
                return null;
            totalSeconds = totalSeconds * 60 + value;
        }
        // mm:ss 形式分/秒段不强制 <60（90:00 也接受为 90 分钟）
        return (long)Math.Round(totalSeconds * 1000);
    }

    /// <summary>画面色彩参数钳制（LibVLC adjust 范围）。</summary>
    public static double ClampAdjust(string kind, double value)
    {
        if (!double.IsFinite(value)) return kind == "hue" ? 0 : 1;
        return kind switch
        {
            "brightness" or "contrast" => Math.Clamp(value, 0, 2),
            "saturation" => Math.Clamp(value, 0, 3),
            "gamma" => Math.Clamp(value, 0.01, 10),
            "hue" => Math.Clamp(value, -180, 180),
            _ => value
        };
    }

    // ---------- 中英双语核心文案 ----------

    public const string LangZh = "zh";
    public const string LangEn = "en";

    public static string SanitizeLanguage(string? lang) =>
        lang == LangEn ? LangEn : LangZh;

    private static readonly Dictionary<string, (string Zh, string En)> Strings =
        new()
        {
            ["open"] = ("打开文件", "Open"),
            ["open_short"] = ("打开", "Open"),
            ["prev"] = ("上一个", "Prev"),
            ["next"] = ("下一个", "Next"),
            ["play"] = ("播放", "Play"),
            ["pause"] = ("暂停", "Pause"),
            ["stop"] = ("停止", "Stop"),
            ["subtitle"] = ("字幕", "Subs"),
            ["audio_track"] = ("音轨", "Audio"),
            ["snapshot"] = ("截图", "Shot"),
            ["recent"] = ("最近", "Recent"),
            ["playlist"] = ("播放列表", "Playlist"),
            ["list"] = ("列表", "List"),
            ["more"] = ("更多", "More"),
            ["fullscreen"] = ("全屏", "Full"),
            ["rate"] = ("倍速", "Speed"),
            ["loop_off"] = ("关", "Off"),
            ["loop_one"] = ("单集", "One"),
            ["loop_list"] = ("列表", "List"),
            ["loop_one_short"] = ("单", "1"),
            ["loop_list_short"] = ("列", "All"),
            ["theme_light"] = ("浅色", "Light"),
            ["theme_dark"] = ("深色", "Dark"),
            ["files_count"] = ("{0} 个文件", "{0} files"),
            ["standby_title"] = ("把音视频文件拖到这里", "Drop audio / video files here"),
            ["standby_sub"] = ("支持 mp4 / mkv / mov / webm 等视频，mp3 / flac / wav 等音频",
                "mp4 / mkv / mov / webm video, mp3 / flac / wav audio"),
            ["standby_foot"] = ("或把文件拖入窗口任意位置", "or drop files anywhere in the window"),
            ["settings"] = ("偏好设置", "Settings"),
            ["equalizer"] = ("均衡器", "Equalizer"),
            ["mini"] = ("迷你悬浮条", "Mini player"),
            ["collapse_list"] = ("折叠播放列表", "Collapse playlist"),
            ["expand_list"] = ("展开播放列表", "Expand playlist"),
            ["diagnostics"] = ("打包诊断日志…", "Package diagnostics…"),
            ["language"] = ("语言 / Language", "Language / 语言"),
        };

    /// <summary>取文案：未知键回退键本身（不抛异常、不留空白按钮）。</summary>
    public static string T(string lang, string key) =>
        Strings.TryGetValue(key, out var pair)
            ? (SanitizeLanguage(lang) == LangEn ? pair.En : pair.Zh)
            : key;
}
