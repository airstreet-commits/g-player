using System.IO;

namespace MuseVideoPlayer;

/// <summary>阶段B纯逻辑：画面比例/裁剪/旋转、字幕与音频延迟、音量上限、
/// 播放列表编辑（移动/移除/随机/过滤）、m3u 读写、续播策略。
/// 与 WPF/LibVLC 解耦，可独立单测；UI 层只负责把结果喂给 LibVLC。</summary>
internal static class StageBLogic
{
    // ---------- 宽高比 / 裁剪 ----------

    /// <summary>宽高比模式（持久化字符串）：default 原始比例、16:9、4:3、
    /// fill 裁剪填满窗口、stretch 拉伸填满窗口（不保持比例）。</summary>
    // 1.4.25：补齐设置面板已有的 16:10/2:1/1:1，否则选了重启
    // 会被 PlayerState 校验打回 fill、A 键循环也跳过这三档
    public static readonly string[] AspectModes =
        { "default", "16:9", "16:10", "4:3", "2:1", "1:1",
          "fill", "stretch" };

    public static string AspectModeLabel(string mode) => mode switch
    {
        "16:9" or "16:10" or "4:3" or "2:1" or "1:1" => mode,
        "fill" => "填充（占满窗口）",
        "stretch" => "拉伸（填满窗口）",
        _ => "默认（完整显示）"
    };

    /// <summary>裁剪模式（持久化字符串）：none 不裁剪，其余为裁剪目标比例。
    /// 与宽高比 fill 模式互斥：fill 时裁剪由窗口比例决定，忽略此项。</summary>
    public static readonly string[] CropModes =
        { "none", "16:9", "4:3", "1:1", "2.35:1" };

    public static string CropModeLabel(string mode) =>
        mode == "none" ? "不裁剪" : $"裁剪为 {mode}";

    /// <summary>把窗口像素尺寸化为 LibVLC 接受的比例字符串（约分到小整数）。
    /// 尺寸未知/非法时返回 null，调用方保持现状不乱设。</summary>
    public static string? RatioString(double width, double height)
    {
        if (!double.IsFinite(width) || !double.IsFinite(height) ||
            width < 16 || height < 16)
            return null;
        // 找分母 ≤64 的最佳近似比例：1280x720 → 16:9，
        // 避免千分比约分得到 889:500 这类怪异大比例
        var ratio = width / height;
        var bestW = 1;
        var bestH = 1;
        var bestError = double.MaxValue;
        for (var h = 1; h <= 64; h++)
        {
            var w = Math.Max(1, (int)Math.Round(ratio * h));
            var error = Math.Abs((double)w / h - ratio);
            if (error < bestError)
            {
                bestError = error;
                bestW = w;
                bestH = h;
            }
        }
        return $"{bestW}:{bestH}";
    }

    /// <summary>跨平台取文件名：Windows 路径在 Linux 单测里反斜杠不是
    /// 分隔符，Path.GetFileName 会整串返回，故手动按两种分隔符切。</summary>
    private static bool IsWindowsRooted(string path) =>
        path.Length >= 3 && char.IsLetter(path[0]) && path[1] == ':' &&
        (path[2] == '\\' || path[2] == '/') ||
        path.StartsWith(@"\\");

    internal static string FileNameOf(string path)
    {
        var i = path.LastIndexOfAny(new[] { '\\', '/' });
        return i >= 0 ? path[(i + 1)..] : path;
    }

    /// <summary>由模式算出要喂给 LibVLC 的 (AspectRatio, CropGeometry)。
    /// null 表示清除该项（LibVLC 约定：AspectRatio=null、CROP="" 为默认）。
    /// fill：裁剪到窗口比例（画面填满、无黑边、边缘被裁）；
    /// stretch：把显示比例强制为窗口比例（填满但变形）。</summary>
    public static (string? Aspect, string? Crop) DisplayGeometry(
        string aspectMode, string cropMode, double windowWidth, double windowHeight)
    {
        var windowRatio = RatioString(windowWidth, windowHeight);
        var crop = cropMode == "none" ? null : cropMode;
        return aspectMode switch
        {
            // 1.4.18 设置面板比例档（16:10/2:1/1:1）直通 LibVLC
            "16:9" or "16:10" or "4:3" or "2:1" or "1:1" =>
                (aspectMode, crop),
            // 窗口尺寸未知时 fill/stretch 退化为默认，不设错误比例
            "fill" => (null, windowRatio ?? crop),
            "stretch" => (windowRatio, crop),
            _ => (null, crop)
        };
    }

    /// <summary>像素尺寸约分到最简整数比（拖动实时裁剪用）：比
    /// RatioString 的分母≤64 量化更细，拖动中裁剪比例与窗口
    /// 比例几乎严丝合缝，不出现量化跳动；去重+节流控制调用频次。
    /// 非法尺寸返回 null。</summary>
    public static string? ReduceRatio(int width, int height)
    {
        if (width < 16 || height < 16) return null;
        var a = width; var b = height;
        while (b != 0) { var t = a % b; a = b; b = t; }
        return $"{width / a}:{height / a}";
    }

    /// <summary>拖动改尺寸中要实时喂给 LibVLC 的几何（1.4.26，
    /// Fig 式跟随）：fill 实时裁剪到当前窗口比例（占满无黑条
    /// 无拉伸）、stretch 实时改显示比例；其余模式 LibVLC 自行
    /// 保持比例 letterbox，拖动中不调用（Apply=false），避免
    /// 无谓 vout 参数重配置。</summary>
    public static (bool Apply, string? Aspect, string? Crop)
        DragDisplayGeometry(string aspectMode, string cropMode,
            int stageWidth, int stageHeight)
    {
        var ratio = ReduceRatio(stageWidth, stageHeight);
        if (ratio == null) return (false, null, null);
        return aspectMode switch
        {
            "fill" => (true, null, ratio),
            "stretch" => (true, ratio,
                cropMode == "none" ? null : cropMode),
            _ => (false, null, null)
        };
    }

    /// <summary>快捷键循环切换模式（A 键宽高比、C 键裁剪）。</summary>
    public static string NextMode(string[] modes, string current)
    {
        var i = Array.IndexOf(modes, current);
        return modes[(i + 1) % modes.Length]; // 未知值 i=-1 → 回到第一个
    }

    // ---------- 旋转 ----------

    public static readonly int[] Rotations = { 0, 90, 180, 270 };

    public static int NextRotation(int current)
    {
        var i = Array.IndexOf(Rotations, current);
        return Rotations[(i + 1) % Rotations.Length];
    }

    /// <summary>旋转走 LibVLC transform 视频滤镜的 per-media 选项
    /// （LibVLCSharp 无直接旋转 API；transform-type 取值经捆绑插件核实）。
    /// 0 度不加选项，保持原始路径零开销。</summary>
    public static string[] RotationOptions(int rotation) => rotation switch
    {
        90 or 180 or 270 => new[]
            { ":video-filter=transform", $":transform-type={rotation}" },
        _ => Array.Empty<string>()
    };

    // ---------- 字幕样式 ----------

    /// <summary>字幕字号缩放档位（百分比，喂 :sub-text-scale=）。
    /// ASS 等自带样式字幕可能忽略此项，属内核行为。</summary>
    public static readonly int[] SubtitleScales = { 75, 100, 125, 150, 200 };

    /// <summary>字幕距画面底部的边距档位（像素，喂 :sub-margin=）。</summary>
    public static readonly int[] SubtitleMargins = { 0, 20, 50, 100 };

    public static int NextInCycle(int[] values, int current)
    {
        var i = Array.IndexOf(values, current);
        return values[(i + 1) % values.Length];
    }

    /// <summary>字幕样式 per-media 选项。1.4.25：边距恒加基础偏移
    /// 90px——悬浮控制条压在画面底部，字幕默认贴底会被控制条
    /// 遮挡（真机录屏证据）；用户档位在此基础上再上移。</summary>
    public const int SubtitleBaseMarginPx = 90;

    public static string[] SubtitleStyleOptions(int scalePercent, int marginPx)
    {
        var options = new List<string>();
        if (scalePercent != 100) options.Add($":sub-text-scale={scalePercent}");
        options.Add($":sub-margin={SubtitleBaseMarginPx + marginPx}");
        return options.ToArray();
    }

    // ---------- 延迟微调（字幕/音频） ----------

    public const long DelayStepMs = 100;
    public const long DelayLimitMs = 10_000;

    /// <summary>延迟步进并钳制在 ±10 秒内（再大基本是误操作）。</summary>
    public static long StepDelay(long currentMs, int steps) =>
        Math.Clamp(currentMs + steps * DelayStepMs, -DelayLimitMs, DelayLimitMs);

    public static string FormatDelay(long ms) =>
        ms == 0 ? "0 ms" : $"{(ms > 0 ? "+" : "")}{ms} ms";

    // ---------- 音量上限 ----------

    /// <summary>1.4.31：音量满格为 100，不再提供 150/200 软件增益。
    /// 旧存量上限与音量一律钳到 100。</summary>
    public const int VolumeLimit = 100;
    public static readonly int[] VolumeMaxOptions = { VolumeLimit };

    public static int ClampVolume(int volume, int volumeMax) =>
        Math.Clamp(volume, 0, Math.Min(VolumeLimit, Math.Max(0, volumeMax)));

    // ---------- 续播策略 ----------

    /// <summary>续播策略：resume 断点续播（旧行为）、restart 总是从头、
    /// ask 有断点时询问。显式待跳转（编码/样式切换重载）不受策略影响。</summary>
    public static readonly string[] ResumePolicies = { "resume", "restart", "ask" };

    public enum ResumeDecision { Seek, FromStart, Ask }

    public static ResumeDecision DecideResume(
        string policy, long? pendingSeekMs, long savedMs)
    {
        if (pendingSeekMs is > 0) return ResumeDecision.Seek;
        if (pendingSeekMs.HasValue) return ResumeDecision.FromStart; // 显式 0=强制从头
        if (savedMs <= 10_000) return ResumeDecision.FromStart;
        return policy switch
        {
            "restart" => ResumeDecision.FromStart,
            "ask" => ResumeDecision.Ask,
            _ => ResumeDecision.Seek
        };
    }

    // ---------- 播放列表编辑 ----------

    /// <summary>移动条目并返回移动后当前播放项的新下标（当前项跟随移动，
    /// 移动的是别的条目时下标随之平移）。越界返回原下标且不改列表。</summary>
    public static int MoveItem(List<string> list, int from, int to, int currentIndex)
    {
        if (from < 0 || from >= list.Count || to < 0 || to >= list.Count ||
            from == to)
            return currentIndex;
        var item = list[from];
        list.RemoveAt(from);
        list.Insert(to, item);
        if (currentIndex == from) return to;
        if (from < currentIndex && to >= currentIndex) return currentIndex - 1;
        if (from > currentIndex && to <= currentIndex) return currentIndex + 1;
        return currentIndex;
    }

    /// <summary>移除条目后当前下标的调整：移除当前项返回 -1（调用方停播待机），
    /// 移除其前条目下标减一，其余不变。</summary>
    public static int IndexAfterRemove(int removedIndex, int currentIndex)
    {
        if (removedIndex == currentIndex) return -1;
        return removedIndex < currentIndex ? currentIndex - 1 : currentIndex;
    }

    /// <summary>搜索过滤：返回命中条目的原始下标（保持原顺序），
    /// 空关键词返回全部。大小写不敏感，按文件名匹配。</summary>
    public static List<int> FilterIndices(IReadOnlyList<string> list, string? query)
    {
        var result = new List<int>();
        var q = (query ?? "").Trim();
        for (var i = 0; i < list.Count; i++)
            if (q.Length == 0 ||
                FileNameOf(list[i]).Contains(q, StringComparison.OrdinalIgnoreCase))
                result.Add(i);
        return result;
    }

    /// <summary>下一项下标：随机模式在非当前项中均匀选（random01 由调用方注入，
    /// 便于单测）；顺序模式到尾后仅列表循环时回绕；无下一项返回 -1。</summary>
    public static int NextIndex(int count, int current, bool shuffle,
        bool loopList, double random01)
    {
        if (count <= 0) return -1;
        if (shuffle && count > 1)
        {
            var pick = (int)(Math.Clamp(random01, 0, 0.999999) * (count - 1));
            return pick >= current ? pick + 1 : pick; // 跳过当前项
        }
        if (current + 1 < count) return current + 1;
        return loopList ? 0 : -1;
    }

    // ---------- m3u 播放列表 ----------

    /// <summary>保存为 m3u：#EXTM3U 头 + 每项 #EXTINF:秒,文件名 + 绝对路径。
    /// 时长未知写 -1（m3u 约定）。</summary>
    public static string SerializeM3u(
        IReadOnlyList<string> paths, IReadOnlyDictionary<string, long>? durationsMs)
    {
        var lines = new List<string> { "#EXTM3U" };
        foreach (var path in paths)
        {
            var seconds = durationsMs != null &&
                          durationsMs.TryGetValue(path, out var ms) && ms > 0
                ? ms / 1000 : -1;
            lines.Add($"#EXTINF:{seconds},{FileNameOf(path)}");
            lines.Add(path);
        }
        return string.Join("\r\n", lines) + "\r\n";
    }

    /// <summary>解析 m3u 文本：跳过 # 指令行与空行；相对路径按 m3u 所在目录
    /// 解析；file:// URI 还原为本地路径；网络 URL 原样保留由调用方过滤。
    /// 同时回收 #EXTINF 里的时长（秒→毫秒）供列表显示。</summary>
    public static (List<string> Paths, Dictionary<string, long> DurationsMs)
        ParseM3u(string? text, string? baseDirectory)
    {
        var paths = new List<string>();
        var durations = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        long pendingSeconds = -1;
        foreach (var raw in (text ?? "").Split('\n'))
        {
            var line = raw.Trim().TrimStart('﻿'); // BOM
            if (line.Length == 0) continue;
            if (line.StartsWith('#'))
            {
                if (line.StartsWith("#EXTINF:", StringComparison.OrdinalIgnoreCase))
                {
                    var rest = line[8..];
                    var comma = rest.IndexOf(',');
                    var num = comma >= 0 ? rest[..comma] : rest;
                    pendingSeconds = long.TryParse(num.Trim(), out var s) ? s : -1;
                }
                continue;
            }
            var path = line;
            if (path.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
            {
                try { path = new Uri(path).LocalPath; }
                catch { /* 还原失败保留原文，调用方按不存在过滤 */ }
            }
            else if (!Path.IsPathRooted(path) &&
                     !IsWindowsRooted(path) && // C:\... 在非 Windows 上 IsPathRooted 为假
                     !path.Contains("://") &&
                     !string.IsNullOrEmpty(baseDirectory))
            {
                path = Path.GetFullPath(Path.Combine(baseDirectory, path));
            }
            paths.Add(path);
            if (pendingSeconds > 0) durations[path] = pendingSeconds * 1000;
            pendingSeconds = -1;
        }
        return (paths, durations);
    }
}
