using System.IO;

namespace MuseVideoPlayer;

/// <summary>可播放扩展名表（纯数据，与 WPF/LibVLC 解耦，可独立单测）。
/// 主窗口、命令行与单实例 IPC 共用同一份，避免校验口径漂移。</summary>
internal static class MediaExtensions
{
    public static readonly string[] Video =
    {
        ".mp4", ".mkv", ".avi", ".mov", ".webm", ".flv", ".wmv", ".wm",
        ".ts", ".m2ts", ".mts", ".m2t", ".tp", ".trp", ".rmvb", ".rm",
        ".vob", ".vro", ".3gp", ".3g2", ".3gpp", ".m4v", ".f4v", ".f4p",
        ".asf", ".divx", ".mpg", ".mpeg", ".mpe", ".mpv", ".m2v",
        ".ogv", ".ogm", ".mxf", ".qt", ".amv", ".drc", ".gifv", ".mng",
        ".nsv", ".flc", ".fli", ".mod", ".tod", ".rec", ".viv", ".vivo",
        ".pva", ".nut", ".smk", ".bik", ".roq", ".wve", ".mve", ".swf",
        ".264", ".h264", ".hevc", ".mjpg", ".mjpeg", ".yuv", ".dav",
        ".h261", ".h263", ".ivf", ".vp6"
    };

    public static readonly string[] Audio =
    {
        ".mp3", ".flac", ".wav", ".wave", ".ogg", ".oga", ".m4a", ".m4b",
        ".aac", ".wma", ".opus", ".ape", ".dts", ".dtshd", ".ac3", ".eac3",
        ".a52", ".mlp", ".thd", ".mka", ".mp2", ".mpa", ".mp1", ".aif",
        ".aiff", ".aifc", ".amr", ".awb", ".ra", ".ram", ".voc", ".vox",
        ".shn", ".tta", ".wv", ".spx", ".mid", ".midi", ".kar", ".gsm",
        ".mmf", ".dvf", ".msv", ".rf64", ".8svx", ".cda", ".f4a", ".f4b",
        ".caf", ".w64", ".s3m", ".it", ".xm"
    };

    public static readonly string[] Playlist =
        { ".m3u", ".m3u8", ".pls", ".asx", ".xspf", ".cue" };

    public static readonly string[] Subtitle =
        { ".srt", ".ass", ".ssa", ".vtt", ".sub", ".smi", ".sbv", ".ttml", ".dfxp", ".lrc" };

    public static readonly string[] Media =
        Video.Concat(Audio).Concat(Playlist).Distinct().ToArray();

    private static readonly HashSet<string> MediaSet =
        new(Media, StringComparer.OrdinalIgnoreCase);

    /// <summary>扩展名是否在可播放表内（大小写不敏感，无扩展名/空路径为否）。</summary>
    public static bool IsMediaExtension(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        var ext = Path.GetExtension(path.Trim());
        return ext.Length > 0 && MediaSet.Contains(ext);
    }
}
