using System.IO;
using System.Text.Json;

namespace MuseVideoPlayer;

/// <summary>播放状态：上次文件、各文件播放位置、音量、倍速。存于 %AppData%\G-Player\state.json（旧 MuseVideoPlayer 目录自动迁移）</summary>
public class PlayerState
{
    public string? LastFile { get; set; }
    public Dictionary<string, long> Positions { get; set; } = new();
    public int Volume { get; set; } = 80;
    public bool Muted { get; set; }
    public double Rate { get; set; } = 1.0;
    // 1.4.27：默认不显示。旧默认 true 使首启在首页左侧自动弹出
    // 大面积播放列表面板（宽37%/高66%），被误认为异常提示窗口。
    public bool PlaylistVisible { get; set; } = false;
    public List<string> RecentFiles { get; set; } = new();
    // 隐私模式：开启后不记录最近文件/播放位置/上次文件，
    // 也不恢复上次文件与断点；开关本身持久化（旧 state.json 无此字段=关）
    public bool PrivacyMode { get; set; }
    // 1.4.39 删除浅色模式（Fig 只有深色）：恒深色，旧存量浅色忽略
    public bool DarkMode { get => true; set { } }
    public string SubtitleEncoding { get; set; } = ""; // 空=自动，另有 UTF-8/GB18030/BIG5
    // ---- 阶段B偏好（旧 state.json 无这些字段时取默认值，行为与旧版一致） ----
    // 1.4.31 按 Fig 实际效果：默认完整显示（保持原始比例、画面
    // 不裁剪，窗口比例不同时 letterbox 黑边）；填充裁剪只在
    // 用户于设置里主动选择时生效。拖动改尺寸后画面始终完整。
    public string AspectMode { get; set; } = "default"; // default/fill/16:9/4:3/stretch
    // 1.4.22 一次性迁移到 fill 的旧标记，保留兼容旧 state.json；
    // 1.4.31 起不再据此把 default 改成 fill。
    public bool FillDefaultApplied { get; set; }
    // 1.4.31 一次性迁移回完整显示的标记：旧版被默认成 fill 的
    // 全局与按文件设置迁回 default；迁移后用户主动选 fill 不再被改
    // （旧 state.json 无此字段=false）。
    public bool CompleteDefaultApplied { get; set; }
    public string CropMode { get; set; } = "none"; // none/16:9/4:3/1:1/2.35:1
    public int Rotation { get; set; } // 0/90/180/270
    public long SubtitleDelayMs { get; set; } // 正=字幕延后显示
    public long AudioDelayMs { get; set; } // 正=音频延后
    public int SubtitleScale { get; set; } = 100; // 字号缩放百分比档位
    public int SubtitleMargin { get; set; } // 字幕距底边距像素档位
    public int VolumeMax { get; set; } = StageBLogic.VolumeLimit; // 1.4.31 满格 100，旧增益档强制收敛
    public bool Shuffle { get; set; } // 随机播放
    public bool HardwareDecoding { get; set; } = true;
    public string ScreenshotDirectory { get; set; } = ""; // 空=图片\G-Player截图
    public string ResumePolicy { get; set; } = "resume"; // resume/restart/ask
    // ---- 阶段C：更新源（空=未配置，默认不联网；只接受 https） ----
    public string UpdateFeedUrl { get; set; } = UpdateLogic.DefaultFeedUrl;
    public double WindowLeft { get; set; }
    public double WindowTop { get; set; }
    public double WindowWidth { get; set; }
    public double WindowHeight { get; set; }
    // ---- 第1批：双语 / 均衡器 / 迷你条 / 按文件记忆（旧文件无字段取默认） ----
    public string Language { get; set; } = Batch1Logic.LangZh; // zh/en
    public bool EqEnabled { get; set; }
    public string EqPreset { get; set; } = ""; // 空=自定义/平直
    public double EqPreamp { get; set; }
    public double[] EqBands { get; set; } = new double[Batch1Logic.EqBandCount];
    public double MiniLeft { get; set; } = -1; // -1=未定位，首次居中偏下
    public double MiniTop { get; set; } = -1;
    public Dictionary<string, FilePlaybackSettings> FileSettings { get; set; } = new();
    // 画面色彩（LibVLC adjust，1=原始，色调 0=原始）
    public double Brightness { get; set; } = 1;
    public double Contrast { get; set; } = 1;
    public double Saturation { get; set; } = 1;
    public double Gamma { get; set; } = 1;
    public int Hue { get; set; }

    private static string StatePath => Path.Combine(AppPaths.DataDir, "state.json");

    public static PlayerState Load() => LoadFrom(StatePath);

    /// <summary>读配置：主文件损坏/缺失时依次回退 bak1..bak3，
    /// 全部不可用才用默认值。路径可注入便于单测。</summary>
    internal static PlayerState LoadFrom(string statePath)
    {
        foreach (var candidate in CandidatePaths(statePath))
        {
            try
            {
                if (!File.Exists(candidate)) continue;
                var json = File.ReadAllText(candidate);
                // 主文件是合法 JSON 才采用；损坏则试备份，不直接回默认值
                // 把断点/偏好全丢（Parse 本身对损坏回默认值，这里先验合法性）
                using var doc = System.Text.Json.JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind !=
                    System.Text.Json.JsonValueKind.Object) continue;
                return Parse(json);
            }
            catch { /* 该候选损坏，试下一份 */ }
        }
        return new PlayerState();
    }

    private static IEnumerable<string> CandidatePaths(string statePath)
    {
        yield return statePath;
        var dir = Path.GetDirectoryName(statePath) ?? "";
        var name = Path.GetFileName(statePath);
        for (var slot = 1; slot <= Batch1Logic.ConfigBackupCount; slot++)
            yield return Path.Combine(dir,
                Batch1Logic.ConfigBackupName(name, slot));
    }

    /// <summary>解析 state.json 内容；损坏/旧版本/越界值一律收敛为安全默认值，
    /// 绝不让状态文件把启动恢复带进异常状态。</summary>
    public static PlayerState Parse(string? json)
    {
        PlayerState state;
        try
        {
            state = string.IsNullOrWhiteSpace(json)
                ? new PlayerState()
                : JsonSerializer.Deserialize<PlayerState>(json) ?? new PlayerState();
        }
        catch { state = new PlayerState(); /* 状态文件损坏时用默认值 */ }
        state.Sanitize();
        return state;
    }

    private void Sanitize()
    {
        // 旧版本 state.json 兼容：集合/字符串可能为 null，数值可能越界
        Positions ??= new();
        RecentFiles ??= new();
        SubtitleEncoding ??= "";
        if (SubtitleEncoding is not ("" or "UTF-8" or "GB18030" or "BIG5"))
            SubtitleEncoding = "";
        if (string.IsNullOrWhiteSpace(LastFile)) LastFile = null;
        // 隐私模式下不保留上次文件记录（旧版本/手动改文件带入的也清掉）
        if (PrivacyMode) LastFile = null;
        // 阶段B字段收敛：未知枚举回默认，数值钳制到合法档位/范围
        AspectMode ??= "default";
        if (!StageBLogic.AspectModes.Contains(AspectMode)) AspectMode = "default";
        CropMode ??= "none";
        if (!StageBLogic.CropModes.Contains(CropMode)) CropMode = "none";
        if (!StageBLogic.Rotations.Contains(Rotation)) Rotation = 0;
        SubtitleDelayMs = Math.Clamp(SubtitleDelayMs,
            -StageBLogic.DelayLimitMs, StageBLogic.DelayLimitMs);
        AudioDelayMs = Math.Clamp(AudioDelayMs,
            -StageBLogic.DelayLimitMs, StageBLogic.DelayLimitMs);
        if (!StageBLogic.SubtitleScales.Contains(SubtitleScale)) SubtitleScale = 100;
        if (!StageBLogic.SubtitleMargins.Contains(SubtitleMargin)) SubtitleMargin = 0;
        VolumeMax = StageBLogic.VolumeLimit; // 旧存量 150/200 一律钳到 100
        ScreenshotDirectory ??= "";
        UpdateFeedUrl = UpdateLogic.SanitizeFeedUrl(UpdateFeedUrl);
        ResumePolicy ??= "resume";
        if (!StageBLogic.ResumePolicies.Contains(ResumePolicy)) ResumePolicy = "resume";
        Volume = StageBLogic.ClampVolume(Volume, VolumeMax);
        if (!double.IsFinite(Rate) || Rate < 0.25 || Rate > 4)
            Rate = 1.0;
        if (!double.IsFinite(WindowLeft)) WindowLeft = 0;
        if (!double.IsFinite(WindowTop)) WindowTop = 0;
        if (!double.IsFinite(WindowWidth) || WindowWidth < 0) WindowWidth = 0;
        if (!double.IsFinite(WindowHeight) || WindowHeight < 0) WindowHeight = 0;

        Language = Batch1Logic.SanitizeLanguage(Language);
        EqPreset ??= "";
        if (EqPreset.Length > 64) EqPreset = "";
        EqPreamp = Batch1Logic.ClampEqDb(EqPreamp);
        EqBands = Batch1Logic.SanitizeEqBands(EqBands);
        if (!double.IsFinite(MiniLeft)) MiniLeft = -1;
        if (!double.IsFinite(MiniTop)) MiniTop = -1;
        FileSettings = Batch1Logic.SanitizeFileSettings(FileSettings);
        // 1.4.31 一次性迁移回完整显示：1.4.22–1.4.30 默认 fill
        // 裁剪，拖窄/拖高窗口后画面被放大裁掉、显示不完全（真机
        // 证据），与 Fig 拖动后完整显示不一致。全局与按文件记忆里
        // 的 fill 一并迁回 default；其余既有选择（16:9 等）不触碰。
        // 迁移后用户在设置里主动选填充，标记已置位，不再被改。
        // FillDefaultApplied 同步置位，降级旧版也不会再迁回 fill。
        if (!CompleteDefaultApplied)
        {
            if (AspectMode == "fill") AspectMode = "default";
            foreach (var entry in FileSettings.Values)
                if (entry.AspectMode == "fill") entry.AspectMode = "default";
            CompleteDefaultApplied = true;
            FillDefaultApplied = true;
        }
        Brightness = Batch1Logic.ClampAdjust("brightness", Brightness);
        Contrast = Batch1Logic.ClampAdjust("contrast", Contrast);
        Saturation = Batch1Logic.ClampAdjust("saturation", Saturation);
        Gamma = Batch1Logic.ClampAdjust("gamma", Gamma);
        Hue = (int)Batch1Logic.ClampAdjust("hue", Hue);
        // 隐私模式不删除已有按文件记忆（与最近/位置口径一致），
        // 只是不记录、不应用，用户可用清除全部历史一并清掉

        // 位置记录：去掉空键、非正值与离谱的大值（>30 天）
        foreach (var key in Positions
                     .Where(kv => string.IsNullOrWhiteSpace(kv.Key) ||
                                  kv.Value <= 0 || kv.Value > 30L * 24 * 3600 * 1000)
                     .Select(kv => kv.Key).ToList())
            Positions.Remove(key);

        // 最近文件：去空、去重（保留首次出现）、上限 20
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        RecentFiles = RecentFiles
            .Where(p => !string.IsNullOrWhiteSpace(p) && seen.Add(p))
            .Take(20).ToList();
    }

    /// <summary>一键清除全部历史：最近文件 + 全部播放位置 + 上次文件。
    /// 只清历史，不动音量/倍速/主题/窗口/隐私开关等偏好。</summary>
    public void ClearHistory()
    {
        RecentFiles.Clear();
        Positions.Clear();
        LastFile = null;
        FileSettings.Clear(); // 按文件记忆同属历史，一并清除
    }

    /// <summary>是否允许记录历史（最近/位置/上次文件）。
    /// 隐私模式开启时一切记录入口都应先查这里。</summary>
    public bool CanRecordHistory => !PrivacyMode;

    private static DateTime _lastBackupUtc = DateTime.MinValue;
    private static readonly TimeSpan BackupInterval = TimeSpan.FromMinutes(1);

    public void Save() => SaveTo(StatePath);

    /// <summary>原子写 + 备份轮转：先写临时文件并校验 JSON 可解析，
    /// 再 File.Replace 原子替换（不支持时回退 Move 覆盖）；
    /// 替换前按间隔把旧主文件轮转进 bak1..bak3（最多 3 份），
    /// 断电/崩溃写一半时主文件与备份至少一份完好。</summary>
    internal void SaveTo(string statePath)
    {
        // 防线：隐私模式下无论调用方是否记得清，上次文件都不落盘
        if (PrivacyMode) LastFile = null;
        try
        {
            var dir = Path.GetDirectoryName(statePath)!;
            Directory.CreateDirectory(dir);
            var json = JsonSerializer.Serialize(this);
            using (System.Text.Json.JsonDocument.Parse(json)) { } // 写前校验
            var tmp = statePath + ".tmp";
            File.WriteAllText(tmp, json);
            if (File.Exists(statePath))
            {
                RotateBackups(statePath);
                try { File.Replace(tmp, statePath, null); }
                catch { File.Move(tmp, statePath, overwrite: true); }
            }
            else
                File.Move(tmp, statePath);
        }
        catch { /* 保存失败不影响播放 */ }
    }

    private static void RotateBackups(string statePath)
    {
        try
        {
            var now = DateTime.UtcNow;
            if (!Batch1Logic.ShouldRotateBackup(
                    _lastBackupUtc, now, BackupInterval)) return;
            _lastBackupUtc = now;
            var dir = Path.GetDirectoryName(statePath) ?? "";
            var name = Path.GetFileName(statePath);
            string Bak(int slot) => Path.Combine(dir,
                Batch1Logic.ConfigBackupName(name, slot));
            // bak2->bak3, bak1->bak2, 主文件->bak1（拷贝不移动，主文件随后被 Replace）
            for (var slot = Batch1Logic.ConfigBackupCount; slot > 1; slot--)
                if (File.Exists(Bak(slot - 1)))
                    File.Copy(Bak(slot - 1), Bak(slot), overwrite: true);
            File.Copy(statePath, Bak(1), overwrite: true);
        }
        catch { /* 备份失败不阻断保存本身 */ }
    }
}
