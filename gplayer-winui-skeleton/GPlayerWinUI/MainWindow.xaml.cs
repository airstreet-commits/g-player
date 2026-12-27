using LibVLCSharp.Shared;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Windowing;
using Windows.Graphics;

namespace GPlayerWinUI;

public sealed partial class MainWindow : Window
{
    private LibVLC? _libVlc;
    private MediaPlayer? _player;
    private bool _incognito;
    private bool _shuffle;
    private int _autoplayMode; // 0 关 / 1 单集循环 / 2 列表循环（Fig 自动播放模式）
    private bool _compactList = true;

    public MainWindow()
    {
        InitializeComponent();
        Core.Initialize();
        _libVlc = new LibVLC("--no-video-title-show", "--no-snapshot-preview");
        _player = new MediaPlayer(_libVlc);
        VideoView.MediaPlayer = _player;
        // Fig 行为：打开视频后窗口默认与视频尺寸完全重合。
        _player.Vout += (_, _) => DispatcherQueue.TryEnqueue(FitWindowToVideo);
        BuildAspectOptions();
        BuildEqRows();
    }

    // 窗口适配视频：按视频原始宽高比缩放窗口客户区（不超工作区 92%），画面完整无黑边。
    private void FitWindowToVideo()
    {
        if (_player == null) return;
        uint w = 0, h = 0;
        if (!_player.Size(0, ref w, ref h) || w == 0 || h == 0) return;
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        double scale = Math.Min(1.0, Math.Min(area.Width * 0.92 / w, area.Height * 0.92 / h));
        AppWindow.Resize(new SizeInt32((int)(w * scale), (int)(h * scale)));
    }

    // 设置选择框：同宽 62、同高 32、间距一致，上下对齐成网格；选中蓝填充白字无边框。
    private void BuildAspectOptions()
    {
        foreach (var label in new[] { "默认", "16:9", "16:10", "4:3", "2:1", "1:1" })
        {
            var b = new Button { Content = label, Width = 62, Height = 32, Margin = new Thickness(2) };
            ToolTipService.SetToolTip(b, $"屏幕宽高比：{label}");
            AspectOptions.Items.Add(b);
        }
    }

    // 色彩均衡器五行：标签/滑杆/重置三列对齐，行高统一。
    private void BuildEqRows()
    {
        var names = new[] { "亮度", "对比度", "饱和度", "色相", "伽玛值" };
        for (int i = 0; i < names.Length; i++)
        {
            EqGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(32) });
            var label = new TextBlock { Text = names[i], Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.White), VerticalAlignment = VerticalAlignment.Center };
            var slider = new Slider { Minimum = 0, Maximum = 2, Value = 1, VerticalAlignment = VerticalAlignment.Center };
            var reset = new Button { Content = "重置", Height = 32, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetRow(label, i); Grid.SetRow(slider, i); Grid.SetRow(reset, i);
            Grid.SetColumn(slider, 1); Grid.SetColumn(reset, 2);
            EqGrid.Children.Add(label); EqGrid.Children.Add(slider); EqGrid.Children.Add(reset);
        }
    }

    // 播放列表六按钮（Fig 顺序与行为，提示见 XAML ToolTip）：
    private void OnDisplayMode(object sender, RoutedEventArgs e)
    { _compactList = !_compactList; PlaylistPanel.Width = _compactList ? 360 : 460; }
    private void OnSort(object sender, RoutedEventArgs e) { /* 文件夹/文件名排序切换 */ }
    private void OnFilter(object sender, RoutedEventArgs e)
    { PlaylistSearch.Visibility = PlaylistSearch.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible; }
    private void OnIncognito(object sender, RoutedEventArgs e)
    { _incognito = !_incognito; BtnIncognito.Opacity = _incognito ? 1.0 : 0.55; }
    private void OnAutoplay(object sender, RoutedEventArgs e)
    { _autoplayMode = (_autoplayMode + 1) % 3; }
    private void OnShuffle(object sender, RoutedEventArgs e)
    { _shuffle = !_shuffle; BtnShuffle.Opacity = _shuffle ? 1.0 : 0.55; }
}
