namespace MuseVideoPlayer;

/// <summary>版本与关于信息（纯逻辑，可独立单测）。
/// 版本号与 csproj 的 &lt;Version&gt;、README 保持一致，改版时三处同步。</summary>
internal static class AppInfo
{
    public const string Version = "1.4.40";
    public const string ProductName = "G-Player";

    /// <summary>「关于」对话框文案：版本 + 第三方组件与许可证出处。
    /// 许可证细节见随程序分发的 LICENSE / NOTICE 文件，此处只给出处，
    /// 不转述许可证条款。</summary>
    public static string AboutText() =>
        $"{ProductName}\n版本 {Version}\n\n" +
        "播放内核：LibVLC 3.0.21（VideoLAN.LibVLC.Windows）\n" +
        "绑定库：LibVLCSharp / LibVLCSharp.WPF 3.9.0\n" +
        "以上组件由 VideoLAN 提供，许可证为 LGPL-2.1-or-later，\n" +
        "源码与许可证全文链接见随程序分发的 NOTICE 文件。\n\n" +
        "界面与运行时：.NET 8 / WPF（MIT 许可证，见 LICENSE 文件）。\n\n" +
        "隐私：播放历史与断点只存在本机 %AppData%\\G-Player，\n" +
        "可在右键菜单开启隐私模式或一键清除全部历史。";
}
