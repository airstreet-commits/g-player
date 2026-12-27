namespace MuseVideoPlayer;

/// <summary>A-B 循环状态：None 未设、AOnly 已设 A 待设 B、Active 区间循环中。</summary>
internal enum AbLoopState
{
    None,
    AOnly,
    Active
}

/// <summary>逐帧 / A-B 循环 / 细倍速纯逻辑，与 WPF/LibVLC 解耦可独立单测。
/// UI 层（MainWindow.FrameAb.cs）只负责把结果喂给 LibVLC 并刷新指示。</summary>
internal static class FrameAbLogic
{
    // ---------- 逐帧 ----------

    /// <summary>Fps 未知（LibVLC 返回 0）时的兜底帧率：25fps 覆盖多数影视源，
    /// 后退一帧的步长误差可接受；纯音频无帧概念，调用方直接拒绝。</summary>
    public const double FallbackFps = 25.0;

    /// <summary>一帧时长（毫秒）：fps 合法（1–240）时取 1000/fps，
    /// 否则兜底 40ms。下限 1ms 防除零/离谱值把 seek 步长算没。</summary>
    public static long FrameDurationMs(double fps)
    {
        var effective = double.IsFinite(fps) && fps is >= 1 and <= 240
            ? fps : FallbackFps;
        return Math.Max(1, (long)Math.Round(1000.0 / effective));
    }

    /// <summary>逐帧后退目标：当前时间减一帧，钳制在 [0, 总时长]。
    /// LibVLC 无 PreviousFrame API，只能暂停态 seek；
    /// Time 报告粒度与关键帧会让落点有 ±1 帧误差，属内核限制。</summary>
    public static long FrameBackTargetMs(long currentMs, double fps, long lengthMs)
    {
        var target = currentMs - FrameDurationMs(fps);
        if (target < 0) target = 0;
        if (lengthMs > 0 && target > lengthMs) target = lengthMs;
        return target;
    }

    // ---------- A-B 循环 ----------

    /// <summary>A/B 两点最小间隔：太近（如误连按 B）区间循环会高频 seek 卡死，
    /// 设 B 时若与 A 间隔不足，视为无效并保持 AOnly 等重新设 B。</summary>
    public const long MinAbSpanMs = 500;

    /// <summary>B 键三态推进：None→设 A；AOnly→设 B（间隔够才激活，
    /// 不够保持 AOnly）；Active→清除。返回新状态与生效的 A/B（-1=未设）。
    /// 设 B 时若 B&lt;A（用户先跳回前面再设），自动交换保证 A&lt;B。</summary>
    public static (AbLoopState State, long A, long B) AdvanceAb(
        AbLoopState state, long aMs, long bMs, long nowMs)
    {
        switch (state)
        {
            case AbLoopState.None:
                return nowMs >= 0
                    ? (AbLoopState.AOnly, nowMs, -1)
                    : (AbLoopState.None, -1, -1);
            case AbLoopState.AOnly:
            {
                if (nowMs < 0) return (state, aMs, -1);
                var lo = Math.Min(aMs, nowMs);
                var hi = Math.Max(aMs, nowMs);
                return hi - lo >= MinAbSpanMs
                    ? (AbLoopState.Active, lo, hi)
                    : (AbLoopState.AOnly, aMs, -1); // 间隔太小，保持待设 B
            }
            default: // Active → 清除
                return (AbLoopState.None, -1, -1);
        }
    }

    /// <summary>显式设 A（菜单）：保留已有 B（若新 A 仍在 B 前且间隔够则保持
    /// Active，否则退回 AOnly 待重设 B）。</summary>
    public static (AbLoopState State, long A, long B) SetAbA(
        AbLoopState state, long bMs, long nowMs)
    {
        if (nowMs < 0) return (state, -1, bMs);
        return state == AbLoopState.Active && bMs - nowMs >= MinAbSpanMs
            ? (AbLoopState.Active, nowMs, bMs)
            : (AbLoopState.AOnly, nowMs, -1);
    }

    /// <summary>显式设 B（菜单）：未设 A 时等同设 A（先有起点才有区间）；
    /// 已有 A 时按 AdvanceAb 的间隔/交换规则激活。</summary>
    public static (AbLoopState State, long A, long B) SetAbB(
        AbLoopState state, long aMs, long nowMs) =>
        state == AbLoopState.None
            ? AdvanceAb(state, -1, -1, nowMs)
            : AdvanceAb(AbLoopState.AOnly, aMs, -1, nowMs);

    /// <summary>B 点结尾钳制：B 贴到总时长时 Time 可能永远到不了 B
    /// （先 EOF），循环不触发。设 B 时把 B 钳到结尾前 300ms；
    /// 时长未知不钳制，EndReached 兜底跳回 A。</summary>
    public const long AbEndGuardMs = 300;
    public static long ClampAbEnd(long bMs, long lengthMs) =>
        lengthMs > AbEndGuardMs && bMs > lengthMs - AbEndGuardMs
            ? lengthMs - AbEndGuardMs
            : bMs;

    /// <summary>AB 激活时是否该跳回 A：播放位置到达/越过 B（提前量内）。
    /// 50ms 轮询在高倍速下平均 overshoot 约 25ms×倍速，触发点按倍速
    /// 提前同等量，区间尾巴不被多播。位置在 A 之前（用户手动拖到
    /// 区间外）不干预，播到 B 再跳，与 PotPlayer 行为一致；
    /// 拖动进度中调用方应暂停检查。</summary>
    public static bool ShouldLoopBack(AbLoopState state, long aMs, long bMs,
        long currentMs, double rate = 1.0)
    {
        if (state != AbLoopState.Active || aMs < 0 || bMs <= aMs) return false;
        var margin = (long)(30 * Math.Clamp(
            double.IsFinite(rate) ? rate : 1.0, RateMin, RateMax));
        return currentMs >= bMs - margin;
    }

    /// <summary>AB 指示文案：未设为空串；AOnly 显示待设 B；Active 显示区间。</summary>
    public static string AbLabel(AbLoopState state, long aMs, long bMs,
        Func<long, string> formatTime) => state switch
    {
        AbLoopState.AOnly => $"A {formatTime(aMs)} · 待设 B",
        AbLoopState.Active => $"A-B {formatTime(aMs)}–{formatTime(bMs)}",
        _ => ""
    };

    /// <summary>进度条刻度位置（0–1 分数）：时长未知或点位非法返回 null 不画。</summary>
    public static double? MarkerFraction(long pointMs, long lengthMs) =>
        pointMs >= 0 && lengthMs > 0
            ? Math.Clamp((double)pointMs / lengthMs, 0, 1)
            : null;

    // ---------- 细倍速 ----------

    /// <summary>倍速下拉档位：覆盖听课 1.75x、慢放 0.25x 与快放 3x；
    /// [ ] 键在此基础上 ±0.1 微调出任意倍速。</summary>
    public static readonly double[] RatePresets =
        { 0.25, 0.5, 0.75, 1.0, 1.25, 1.5, 1.75, 2.0, 2.5, 3.0 };

    public const double RateMin = 0.25;
    public const double RateMax = 4.0;
    public const double RateStep = 0.1;

    /// <summary>倍速微调：±0.1 步进，钳制 [0.25, 4.0]，结果保留一位小数
    /// 防浮点漂移（1.30000000004 之类进 state.json/OSD）。</summary>
    public static double StepRate(double current, int steps)
    {
        if (!double.IsFinite(current)) current = 1.0;
        var stepped = Math.Round(current + steps * RateStep, 1);
        return Math.Clamp(stepped, RateMin, RateMax);
    }

    /// <summary>倍速收敛：非法/越界回 1.0 或钳制，与 PlayerState 持久化口径一致；
    /// 档位值（1.25/1.75）保留两位小数不被一位小数舍掉。</summary>
    public static double SanitizeRate(double rate) =>
        !double.IsFinite(rate) ? 1.0
        : Math.Clamp(Math.Round(rate, 2), RateMin, RateMax);

    /// <summary>倍速文案：1.0x / 1.25x / 1.3x（去尾零，与下拉框条目一致）。</summary>
    public static string FormatRate(double rate) => $"{SanitizeRate(rate):0.##}x";

    /// <summary>当前倍速是否正好命中下拉档位（命中则选中条目，
    /// 否则下拉框文本显示自定义倍速）。</summary>
    public static bool IsRatePreset(double rate) =>
        RatePresets.Any(p => Math.Abs(p - rate) < 0.001);
}
