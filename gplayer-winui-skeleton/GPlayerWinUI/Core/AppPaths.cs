using System.IO;

namespace MuseVideoPlayer;

/// <summary>数据目录：1.3.7 改名 G-Player 后为 %AppData%\G-Player；
/// 旧版 %AppData%\MuseVideoPlayer 数据首次启动时拷贝迁移（只拷贝不删除，
/// 新目录已有文件不覆盖），断点/偏好/历史不丢，旧目录留作回退。</summary>
internal static class AppPaths
{
    private static readonly object Gate = new();
    private static bool _migrated;

    internal static string DataDir
    {
        get
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "G-Player");
            EnsureMigrated(dir, LegacyDir);
            return dir;
        }
    }

    internal static string LegacyDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "MuseVideoPlayer");

    private static void EnsureMigrated(string newDir, string legacyDir)
    {
        lock (Gate)
        {
            if (_migrated) return;
            _migrated = true;
            MigrateIfNeeded(newDir, legacyDir);
        }
    }

    /// <summary>把旧目录文件（state.json/crash.log/startup.log 等）拷贝到
    /// 新目录；新目录已有同名文件则跳过（以新为准）。返回拷贝文件数。
    /// 纯文件逻辑，可注入临时目录单测；任何失败静默（退回默认状态）。</summary>
    internal static int MigrateIfNeeded(string newDir, string legacyDir)
    {
        try
        {
            if (!Directory.Exists(legacyDir)) return 0;
            Directory.CreateDirectory(newDir);
            var copied = 0;
            foreach (var file in Directory.GetFiles(legacyDir))
            {
                var dest = Path.Combine(newDir, Path.GetFileName(file));
                if (File.Exists(dest)) continue;
                // 先拷临时名再改名落位：中途崩溃不留半截 state.json
                var tmp = dest + ".migrating";
                File.Copy(file, tmp, overwrite: true);
                File.Move(tmp, dest);
                copied++;
            }
            return copied;
        }
        catch { return 0; }
    }
}
