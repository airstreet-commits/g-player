namespace MuseVideoPlayer;

/// <summary>播放/暂停按钮的动作。Reload 表示当前没有可恢复的播放会话，
/// 必须重新加载媒体再播放（启动恢复待机、停止后、播完后、出错后）。</summary>
internal enum ToggleAction
{
    None,
    Pause,
    Resume,
    Reload
}

/// <summary>与 LibVLC/WPF 解耦的纯决策逻辑，可独立单测。</summary>
internal static class PlaybackLogic
{
    /// <summary>
    /// 决定播放/暂停按钮该做什么。
    /// 关键点：只有真正 Paused 的会话才能用 Play() 恢复；
    /// 从未启动（启动恢复待机）、Stopped、Ended、Error 状态下
    /// 直接对旧 Media 调 Play() 并不可靠（黑屏无帧、甚至无响应），
    /// 必须走与拖入新文件相同的全新加载路径。
    /// </summary>
    public static ToggleAction DecideToggle(
        bool hasCurrent, bool isPlaying, bool isPaused, bool isOpeningOrBuffering)
    {
        if (!hasCurrent) return ToggleAction.None;
        if (isPlaying) return ToggleAction.Pause;
        if (isPaused) return ToggleAction.Resume;
        if (isOpeningOrBuffering) return ToggleAction.None;
        return ToggleAction.Reload;
    }

    /// <summary>只有真正播放/暂停中的会话才保存位置，
    /// 待机/停止/出错时保存会把断点覆盖成 0 或错误值。</summary>
    public static bool ShouldSavePosition(bool isPlaying, bool isPaused, long lengthMs) =>
        (isPlaying || isPaused) && lengthMs > 0;

    /// <summary>总时长文案：未加载（长度未知）时显示占位符，
    /// 绝不显示 00:00 与已看到的断点并存误导用户。</summary>
    public static string FormatDuration(long lengthMs)
    {
        if (lengthMs <= 0) return "--:--";
        var t = TimeSpan.FromMilliseconds(lengthMs);
        return t.TotalHours >= 1
            ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}"
            : $"{t.Minutes:00}:{t.Seconds:00}";
    }

    /// <summary>控制条时钟格式 HH:MM:SS（帧中样式，恒三段）。</summary>
    public static string FormatClock(long ms)
    {
        var t = TimeSpan.FromMilliseconds(Math.Max(0, ms));
        return $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}";
    }

    /// <summary>续播跳转目标：编码切换等显式待跳转位置优先，
    /// 否则用上次记录（太靠前视为从头播）。</summary>
    public static long? ResumeSeekMs(long? pendingSeekMs, long savedMs)
    {
        if (pendingSeekMs is > 0) return pendingSeekMs;
        return savedMs > 10_000 ? savedMs : null;
    }
}
