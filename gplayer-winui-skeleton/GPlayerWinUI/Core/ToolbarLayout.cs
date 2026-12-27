namespace MuseVideoPlayer;

/// <summary>底部工具栏的响应式档位。单行显示、永不换行：
/// 窗口变窄时逐步图标化压缩，而不是 WrapPanel 折成两行。</summary>
public enum ToolbarMode
{
    /// <summary>宽窗口：全部按钮带文字标签。</summary>
    Full,
    /// <summary>中窗口：次要按钮图标化，主要按钮保留文字。</summary>
    Medium,
    /// <summary>窄窗口（最小宽度 720）：低频功能入「⋯ 更多」菜单，其余图标化。
    /// 字幕/音轨不常驻工具栏（1.4.3），入口在右键/设置/更多菜单。</summary>
    Compact
}

public static class ToolbarLayout
{
    // 估算占用：全文字档约 1130px（13 个按钮 + 倍速下拉 + 音量滑杆）、
    // 中档约 840px、窄档约 620px（低频 4 项入更多菜单后余量充足）；
    // 阈值均留余量，避免单行贴边裁切（居中 StackPanel 溢出会两边同裁）。
    // 1.4.1 新增设置齿轮按钮阈值上移；1.4.3 移走字幕/音轨常驻按钮
    // （每档省约 140–150px），阈值相应下调，宽/中档更早进入。
    public const double FullMinWidth = 1230;
    public const double MediumMinWidth = 880;

    public static ToolbarMode ModeForWidth(double width)
    {
        if (!double.IsFinite(width) || width < MediumMinWidth)
            return ToolbarMode.Compact;
        return width < FullMinWidth ? ToolbarMode.Medium : ToolbarMode.Full;
    }
}
