using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;
using Forms = System.Windows.Forms;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using Cursors = System.Windows.Input.Cursors;
using Point = System.Windows.Point;
using Rectangle = System.Windows.Shapes.Rectangle;

namespace CliampMini;

public partial class MainWindow : Window
{
    private readonly CliampClient _client = new();
    private readonly DispatcherTimer _timer;
    private readonly List<Rectangle> _bars = new();
    private double[] _smoothedBands = Array.Empty<double>();
    private int _tickCounter;
    private bool _suppressSelection;

    private bool _hasSpectrumData;
    private bool _isConnected;
    private bool _isPlaying;
    private string _currentTitle = string.Empty;

    private Forms.NotifyIcon? _trayIcon;
    private bool _isPinned;

    private bool _prevO;
    private bool _prevA;
    private bool _prevI;
    private bool _prevD;
    private bool _prevV;

    private Color _colGreen;
    private Color _colYellow;
    private Color _colOrange;
    private Color _colRed;
    private Color _colMuted;
    private Color _colSpectrumBottom;

    public MainWindow()
    {
        InitializeComponent();
        ApplyTheme();

        // ~30 FPS для плавного спектра
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        _timer.Tick += Timer_Tick;

        Loaded += MainWindow_Loaded;
        InitTrayIcon();
        UpdatePinButtonVisual();

        Closing += (_, _) =>
        {
            _timer.Stop();
            if (_trayIcon != null)
            {
                _trayIcon.Visible = false;
                _trayIcon.Dispose();
            }
            _client.Shutdown();
        };
    }

    private void InitTrayIcon()
    {
        Icon? appIcon = null;
        string icoPath = System.IO.Path.Combine(AppContext.BaseDirectory, "app.ico");
        if (File.Exists(icoPath))
        {
            appIcon = new Icon(icoPath);
        }
        else
        {
            var exePath = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exePath) && File.Exists(exePath))
                appIcon = System.Drawing.Icon.ExtractAssociatedIcon(exePath);
        }

        var trayMenu = new Forms.ContextMenuStrip();
        trayMenu.Items.Add("Показать / Скрыть", null, (_, _) => ToggleWindowVisibility());
        trayMenu.Items.Add("Play / Pause", null, async (_, _) => await _client.TogglePlayPauseAsync());
        trayMenu.Items.Add(new Forms.ToolStripSeparator());
        trayMenu.Items.Add("Выход", null, (_, _) => Close());

        _trayIcon = new Forms.NotifyIcon
        {
            Icon = appIcon ?? SystemIcons.Application,
            Text = "CliampMini",
            Visible = true,
            ContextMenuStrip = trayMenu
        };

        _trayIcon.MouseClick += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left)
                RestoreFromTray();
        };
    }

    private void ToggleWindowVisibility()
    {
        if (IsVisible)
            MinimizeToTray();
        else
            RestoreFromTray();
    }

    private void MinimizeToTray()
    {
        ShowInTaskbar = false;
        Hide();
    }

    private void RestoreFromTray()
    {
        Show();
        ShowInTaskbar = true;
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Activate();
    }

    private void MinimizeBtn_Click(object sender, RoutedEventArgs e) => MinimizeToTray();

    private void PinBtn_Click(object sender, RoutedEventArgs e)
    {
        _isPinned = !_isPinned;
        Topmost = _isPinned;
        UpdatePinButtonVisual();
    }

    private void UpdatePinButtonVisual()
    {
        PinBtn.Foreground = _isPinned
            ? (Brush)Resources["GvYellow"]
            : (Brush)Resources["GvFgDim"];
        PinBtn.Background = _isPinned
            ? (Brush)Resources["GvBg2"]
            : (Brush)Resources["GvBg1"];
        PinBtn.BorderBrush = _isPinned
            ? (Brush)Resources["GvYellow"]
            : (Brush)Resources["GvBg2"];
    }

    private void ApplyTheme(string? themeName = null)
    {
        var theme = ThemeManager.LoadAndApply(Resources, themeName);
        _colGreen = ThemeManager.ParseColor(theme.Green, "#b8bb26");
        _colYellow = ThemeManager.ParseColor(theme.Yellow, "#fabd2f");
        _colOrange = ThemeManager.ParseColor(theme.Orange, "#fe8019");
        _colRed = ThemeManager.ParseColor(theme.Red, "#fb4934");
        _colMuted = ThemeManager.ParseColor(theme.FgMuted, "#7c6f64");
        _colSpectrumBottom = ThemeManager.ParseColor(theme.SpectrumBottom, "#427b58");

        // Сбрасываем столбцы спектра, чтобы на следующем тике пересоздался градиент под новую тему
        SpectrumCanvas.Children.Clear();
        _bars.Clear();

        // Сбрасываем состояние LED-индикаторов, чтобы они перекрасились в цвета новой темы
        _prevO = _prevA = _prevI = _prevD = _prevV = false;
        UpdateStatusLeds();

        // Обновляем цвет кнопки Play/Pause и статуса
        PlayPauseIcon.Foreground = new SolidColorBrush(_isPlaying ? _colYellow : _colGreen);
        StateTagText.Foreground = new SolidColorBrush(_isPlaying ? _colGreen : _colOrange);
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        PlaceInBottomRight(margin: 12);

        // 1. Сразу загружаем список станций с диска — он появится даже до старта демона
        var favorites = _client.LoadFavoriteStations();
        if (favorites.Count == 0)
        {
            favorites.Add(new RadioStation("cliamp Lofi", "http://radio.cliamp.stream/lofi/stream"));
        }

        _suppressSelection = true;
        StationsBox.ItemsSource = favorites;
        StationsBox.SelectedIndex = 0;
        _suppressSelection = false;

        // 2. Запускаем и подключаемся к cliamp.exe --daemon
        try
        {
            TrackTitleText.Text = "Запуск cliamp...";
            await _client.EnsureStartedAndConnectAsync();
            TrackTitleText.Text = "Готово";
            _timer.Start();

            if (StationsBox.SelectedItem is RadioStation firstStation)
            {
                TrackTitleText.Text = $"Загрузка {firstStation.Name}...";
                StationSubText.Text = firstStation.Name.ToUpperInvariant();
                await _client.PlayUrlAsync(firstStation.Url);
            }
        }
        catch (Exception ex)
        {
            TrackTitleText.Text = $"Ошибка: {ex.Message}";
        }
    }

    private void PlaceInBottomRight(double margin = 12)
    {
        var workArea = SystemParameters.WorkArea;
        double windowWidth = ActualWidth > 0 ? ActualWidth : Width;
        double windowHeight = ActualHeight > 0 ? ActualHeight : Height;

        Left = workArea.Right - windowWidth - margin;
        Top = workArea.Bottom - windowHeight - margin;
    }

    private async void Timer_Tick(object? sender, EventArgs e)
    {
        var bands = await _client.GetSpectrumAsync();
        if (bands.Length > 0)
        {
            _hasSpectrumData = bands.Any(b => b > 0.01);
            RenderSpectrum(bands);
        }
        else
        {
            _hasSpectrumData = false;
        }

        if (++_tickCounter % 15 == 0)
        {
            var (isPlaying, title) = await _client.GetStateAsync();
            _isConnected = title != "Нет связи";
            _isPlaying = isPlaying;
            _currentTitle = title;

            PlayPauseIcon.Text = isPlaying ? "⏸" : "▶";
            PlayPauseIcon.Foreground = new SolidColorBrush(isPlaying ? _colYellow : _colGreen);

            StateTagText.Text = isPlaying ? "LIVE" : "STOP";
            StateTagText.Foreground = new SolidColorBrush(isPlaying ? _colGreen : _colOrange);

            TrackTitleText.Text = title;
            ConnectionBadge.Text = _isConnected ? "LINK OK" : "OFFLINE";
        }

        UpdateStatusLeds();
    }

    private void UpdateStatusLeds()
    {
        bool hasInfo = !string.IsNullOrWhiteSpace(_currentTitle) &&
                       !_currentTitle.Equals("NO SIGNAL", StringComparison.OrdinalIgnoreCase) &&
                       !_currentTitle.Equals("TUNING...", StringComparison.OrdinalIgnoreCase) &&
                       !_currentTitle.Equals("Остановлено", StringComparison.OrdinalIgnoreCase);

        bool visualActive = _isPlaying && _hasSpectrumData;

        SetLedState(LedO, GlowO, ScaleO, _isPlaying, _colGreen, _colMuted, ref _prevO);
        SetLedState(LedA, GlowA, ScaleA, _hasSpectrumData, _colGreen, _colMuted, ref _prevA);
        SetLedState(LedI, GlowI, ScaleI, hasInfo, _colYellow, _colMuted, ref _prevI);
        SetLedState(LedD, GlowD, ScaleD, _isConnected, _colOrange, _colMuted, ref _prevD);
        SetLedState(LedV, GlowV, ScaleV, visualActive, _colGreen, _colMuted, ref _prevV);
    }

    private static void SetLedState(
        TextBlock led,
        DropShadowEffect glow,
        ScaleTransform scale,
        bool active,
        Color activeColor,
        Color mutedColor,
        ref bool prevState)
    {
        if (active == prevState)
            return;

        prevState = active;

        var duration = TimeSpan.FromMilliseconds(active ? 140 : 260);
        var ease = new QuadraticEase { EasingMode = active ? EasingMode.EaseOut : EasingMode.EaseIn };

        led.Foreground = new SolidColorBrush(active ? activeColor : mutedColor);
        led.FontWeight = active ? FontWeights.Bold : FontWeights.Normal;
        glow.Color = activeColor;

        var opacityAnim = new DoubleAnimation
        {
            To = active ? 1.0 : 0.45,
            Duration = duration,
            EasingFunction = ease
        };

        var blurAnim = new DoubleAnimation
        {
            To = active ? 8.0 : 0.0,
            Duration = duration,
            EasingFunction = ease
        };

        var glowOpacityAnim = new DoubleAnimation
        {
            To = active ? 0.9 : 0.0,
            Duration = duration,
            EasingFunction = ease
        };

        var scaleAnim = new DoubleAnimation
        {
            To = active ? 1.15 : 0.92,
            Duration = duration,
            EasingFunction = ease
        };

        led.BeginAnimation(UIElement.OpacityProperty, opacityAnim);
        glow.BeginAnimation(DropShadowEffect.BlurRadiusProperty, blurAnim);
        glow.BeginAnimation(DropShadowEffect.OpacityProperty, glowOpacityAnim);
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, scaleAnim);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, scaleAnim);
    }

    private void RenderSpectrum(double[] bands)
    {
        double width = SpectrumCanvas.ActualWidth;
        double height = SpectrumCanvas.ActualHeight;
        if (width <= 0 || height <= 0) return;

        if (_bars.Count != bands.Length)
        {
            SpectrumCanvas.Children.Clear();
            _bars.Clear();
            _smoothedBands = new double[bands.Length];

            var brush = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(0, 1),
                GradientStops = new GradientStopCollection
                {
                    new GradientStop(_colRed, 0.00),
                    new GradientStop(_colYellow, 0.25),
                    new GradientStop(_colGreen, 0.60),
                    new GradientStop(_colSpectrumBottom, 1.00)
                }
            };

            for (int i = 0; i < bands.Length; i++)
            {
                var rect = new Rectangle { Fill = brush, RadiusX = 1, RadiusY = 1 };
                _bars.Add(rect);
                SpectrumCanvas.Children.Add(rect);
            }
        }

        double gap = 2.0;
        double barWidth = Math.Max(2.0, (width - gap * (bands.Length - 1)) / bands.Length);

        for (int i = 0; i < bands.Length; i++)
        {
            double target = Math.Clamp(bands[i], 0.0, 1.0);
            _smoothedBands[i] = target > _smoothedBands[i]
                ? target
                : _smoothedBands[i] * 0.78 + target * 0.22;

            double barHeight = Math.Max(2.0, _smoothedBands[i] * height);
            var rect = _bars[i];
            rect.Width = barWidth;
            rect.Height = barHeight;
            Canvas.SetLeft(rect, i * (barWidth + gap));
            Canvas.SetTop(rect, height - barHeight);
        }
    }

    private async void PlayPauseBtn_Click(object sender, RoutedEventArgs e) =>
        await _client.TogglePlayPauseAsync();

    private async void StationsBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSelection) return;
        if (StationsBox.SelectedItem is RadioStation station)
        {
            StationSubText.Text = station.Name.ToUpperInvariant();
            TrackTitleText.Text = "TUNING...";
            await _client.PlayUrlAsync(station.Url);
        }
    }

    private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
            DragMove();
    }

    private void ThemeBtn_Click(object sender, RoutedEventArgs e)
    {
        if (ThemePopup.IsOpen)
        {
            ThemePopup.IsOpen = false;
            return;
        }
        ShowThemeMenu(ThemeBtn, PlacementMode.Bottom, horizontalOffset: -92);
    }

    private void Window_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        ShowThemeMenu(this, PlacementMode.MousePoint, horizontalOffset: 0);
    }

    private void ShowThemeMenu(UIElement target, PlacementMode placement, double horizontalOffset)
    {
        ThemeItemsPanel.Children.Clear();

        foreach (var name in ThemeManager.GetAvailableThemes())
        {
            bool isCurrent = name.Equals(ThemeManager.CurrentThemeName, StringComparison.OrdinalIgnoreCase);

            // Читаем цвета темы, чтобы показать мини-превью палитры (3 цветных квадратика)
            var preview = ThemeManager.PeekTheme(name);

            var rowBorder = new Border
            {
                Background = isCurrent ? (Brush)Resources["GvBg1"] : Brushes.Transparent,
                BorderBrush = isCurrent ? (Brush)Resources["GvBg2"] : Brushes.Transparent,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(2),
                Padding = new Thickness(6, 4, 6, 4),
                Margin = new Thickness(0, 1, 0, 1),
                Cursor = Cursors.Hand
            };

            var dock = new DockPanel { LastChildFill = true };

            // 3 цветных индикатора палитры справа (Green, Yellow, Orange)
            var swatchPanel = new StackPanel
            {
                Orientation = System.Windows.Controls.Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 0, 0)
            };
            DockPanel.SetDock(swatchPanel, Dock.Right);

            swatchPanel.Children.Add(MakeSwatch(preview.Green, "#b8bb26"));
            swatchPanel.Children.Add(MakeSwatch(preview.Yellow, "#fabd2f"));
            swatchPanel.Children.Add(MakeSwatch(preview.Orange, "#fe8019"));

            // Маркер активной темы + название
            var label = new TextBlock
            {
                Text = (isCurrent ? "▸ " : "  ") + name.ToUpperInvariant(),
                Foreground = isCurrent ? (Brush)Resources["GvYellow"] : (Brush)Resources["GvFg"],
                FontFamily = FontFamily,
                FontSize = 10,
                FontWeight = isCurrent ? FontWeights.Bold : FontWeights.Normal,
                VerticalAlignment = VerticalAlignment.Center
            };

            dock.Children.Add(swatchPanel);
            dock.Children.Add(label);
            rowBorder.Child = dock;

            // Подсветка при наведении в стиле Winamp
            rowBorder.MouseEnter += (_, _) =>
            {
                rowBorder.Background = (Brush)Resources["GvBg1"];
                rowBorder.BorderBrush = (Brush)Resources["GvYellow"];
            };
            rowBorder.MouseLeave += (_, _) =>
            {
                rowBorder.Background = isCurrent ? (Brush)Resources["GvBg1"] : Brushes.Transparent;
                rowBorder.BorderBrush = isCurrent ? (Brush)Resources["GvBg2"] : Brushes.Transparent;
            };

            string selected = name;
            rowBorder.MouseLeftButtonUp += (_, _) =>
            {
                ApplyTheme(selected);
                ThemePopup.IsOpen = false;
            };

            ThemeItemsPanel.Children.Add(rowBorder);
        }

        ThemePopup.PlacementTarget = target;
        ThemePopup.Placement = placement;
        ThemePopup.HorizontalOffset = horizontalOffset;
        ThemePopup.IsOpen = true;
    }

    private static Border MakeSwatch(string hex, string fallbackHex) => new()
    {
        Width = 6,
        Height = 6,
        Margin = new Thickness(2, 0, 0, 0),
        CornerRadius = new CornerRadius(1),
        Background = new SolidColorBrush(ThemeManager.ParseColor(hex, fallbackHex))
    };

    private void CloseBtn_Click(object sender, RoutedEventArgs e) => Close();
}