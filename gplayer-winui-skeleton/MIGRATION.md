# G-Player WinUI 迁移评估与分阶段计划（2026-12-27）

目标：迁移到 WinUI 3 架构，布局功能对齐 Fig Player，不抄图标资产品牌代码。
背景证据：Fig 为 UWP + WinUI2 + Win2D + LibVLC（SwapChainPanel 合成）；G-Player 现 WPF Popup + LibVLC 原生子窗多层 HWND，半透明/拖动闪烁多轮未根除。

## 可行方案
- **WinUI 3 unpackaged（推荐）**：WindowsPackageType=None + WindowsAppSDKSelfContained，普通 exe 分发，沿用 NSIS 安装器，无需 MSIX 签名/商店。LibVLCSharp.WinUI 官方支持 packaged 与 unpackaged，VideoView 走 SwapChainPanel + D3D11，视频与 UI 同一合成表面——半透明悬浮层、拖动改尺寸由合成器统一呈现，正是 Fig 路径。
- MSIX packaged：需签名证书（自签用户需手动信任、商店上架需开发者账号），与现有 NSIS 分发冲突，不推荐。

## 构建障碍（实测中）
- 本机 Linux + .NET SDK 8.0.428 + EnableWindowsTargeting：WPF 版一直如此交叉编译。
- WinUI 3 XAML 编译器（XamlCompiler）与 PRI 生成官方只支持 Windows；Linux 交叉编译 unpackaged 是否可行正在骨架实测，结果见汇报。
- 若本机不可行：GitHub Actions windows-latest runner（需用户仓库+授权）或用户电脑装 VS2022/Windows App SDK 本地构建；代码仍在本机写，构建走 CI。

## 核心逻辑复用清单（无 WPF 依赖，可直接搬）
AppInfo、AppPaths、Batch1Logic、CrashLogLogic、FrameAbLogic、IpcProtocol、
LetterboxLogic（WinUI 下 letterbox 由 SwapChainPanel 合成，色条逻辑大概率删除）、
MediaExtensions、PlaybackLogic、PlayerState、SingleInstance、StageBLogic、
ToolbarLayout、UpdateLogic。合计约 2400 行。
Icons.cs 图标路径数据可复用，渲染层改 WinUI Path。

## 需重写（WPF UI 层，约 9400 行）
MainWindow 全部 partial（OverlayUi/Playlist/Settings/Chrome/Features/StageB/
VideoInput/VideoOverlay/FrameAb/Batch1）+ App.xaml.cs + MainWindow.xaml。
WinUI 对应：Grid 叠层（不用 Popup）、AcrylicBrush 半透明、AppWindow 标题栏、
Flyout/MenuFlyout、ListView 播放列表、Settings 三页。

## 分阶段
1. 骨架+构建通路验证（本阶段）：项目、VideoView 播放、构建方式定案。
2. 主界面：主页、控制栏、标题、侧边按钮、自动收起、拖动/全屏。
3. 播放列表（六按钮）+ 设置三页 + 右键菜单。
4. 功能补齐：截图/GIF 预览卡、倍速、字幕/音轨、历史、单实例、更新。
5. 打包 NSIS、真机对照 Fig 复测、替换 WPF 版。

预计周期：构建通路通的前提下，2–4 阶段每阶段 1 次打包真机迭代；总计约 5–8 个版本迭代。构建不通则先解决 CI。

## 构建实测结果（2026-12-27）
本机 Linux 骨架构建失败，证据：restore 成功（LibVLCSharp.WinUI 3.10.0 +
WindowsAppSDK 1.8.251106002 + SDK.BuildTools 10.0.26100.7175），
XAML 编译步调用 Windows 二进制 XamlCompiler.exe 报 Exec format error
（MSB3073, exit 126）。本机无 wine/docker，官方不支持 Linux 构建 WinUI。
结论：代码在本机写，构建必须走 Windows 环境——GitHub Actions
windows-latest（workflow 已备在 src-winui/.github/workflows/build-winui.yml，
需用户仓库授权推送）或用户电脑装 VS2022 本地构建。
核心逻辑 13 个文件已复制进骨架 Core/（命名空间待统一改 GPlayerWinUI.Core）。

## UI 规格清单（2026-12-27 用户指出差距，逐项落实）
1. **窗口与视频重合**：打开视频后窗口默认适配视频尺寸/宽高比，界面与视频完全重合、无黑边（Fig 默认行为）。骨架已实现 `FitWindowToVideo`（Vout 事件触发、按原始尺寸缩放不超工作区 92%）。
2. **播放列表六按钮**：依次 显示模式→排序→筛选→无痕模式→自动播放模式→随机播放，**每个按钮带 tooltip 提示**，功能按 Fig：显示模式切紧凑/详细宽度、排序切文件夹/文件名、筛选展开/收起搜索框（默认隐藏）、无痕模式开关（开启高亮、不记历史）、自动播放模式关/单集/列表循环轮换、随机播放开关。骨架 XAML+事件已落地（排序逻辑待接 Core）。
3. **设置选择框对齐**：选项按钮同宽同高（62×32）、等距网格、上下左右对齐；均衡器五行标签/滑杆/重置三列对齐行高统一 32。骨架已实现，选中态蓝填充白字无边框。
验收：真机对照 Fig 逐项截图核对，未对照前不宣布对齐。
