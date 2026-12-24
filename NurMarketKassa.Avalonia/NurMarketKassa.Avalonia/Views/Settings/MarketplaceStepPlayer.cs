using System;
using System.Collections.Generic;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using NurMarketKassa.AvaloniaHost.Services;

namespace NurMarketKassa.AvaloniaHost.Views.Settings;

// 2026-12-01 (1.18.0, «максимально лучшее описание» страниц Маркетплейса): проигрыватель «Как это работает» из кадров WebP (настоящие окна, 1280×720) вместо тяжёлых GIF.
// Подпись шага — текстом Avalonia на 5 языках (не на картинке), под кадром: точки шагов, пауза и счётчик «2 / 7», смена кадра ≈3,2 с, как у MarketplaceMockDemoPlayer.
// Один DispatcherTimer, пока страница на экране и не на паузе; при уходе со страницы он останавливается (RunningTimers = 0). Кадры читаются лениво и по одному.

/// <summary>Кадры настоящих окон со сменой по таймеру, подписью текстом, точками, паузой и счётчиком.</summary>
public sealed class MarketplaceStepPlayer : Border
{
    /// <summary>Сколько таймеров проигрывателя сейчас запущено (в проверках после ухода со страницы должно быть 0).</summary>
    public static int RunningTimers;

    public static readonly TimeSpan StepDelay = TimeSpan.FromMilliseconds(3200);

    private readonly IReadOnlyList<(string Uri, string Caption)> _steps;
    private readonly Bitmap?[] _bitmaps;
    private bool[]? _loading; // 2026-12-24 (аудит №8, п. 4): кадр пакета уже читается в фоне
    private readonly Image _image = new() { Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly };
    private readonly List<TextBlock> _captions = [];
    private readonly List<Avalonia.Controls.Shapes.Ellipse> _dots = [];
    private readonly TextBlock _counter = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
    private readonly PathIcon _playIcon = new() { Width = 14, Height = 14, IsHitTestVisible = false };
    private readonly Border _playButton = new();
    private readonly DispatcherTimer _timer = new() { Interval = StepDelay };
    private int _index;
    private bool _paused;
    private bool _timerRunning;

    public int Index => _index;
    public int StepCount => _steps.Count;

    /// <summary>Перейти на шаг (проверки и снимки).</summary>
    public void Show(int index)
    {
        if (_steps.Count == 0)
            return;
        _index = ((index % _steps.Count) + _steps.Count) % _steps.Count;
        Refresh();
    }

    public MarketplaceStepPlayer(IReadOnlyList<(string Uri, string Caption)> steps)
    {
        _steps = steps;
        _bitmaps = new Bitmap?[steps.Count];
        CornerRadius = new CornerRadius(16);
        ClipToBounds = true;
        BorderThickness = new Thickness(1);
        Padding = new Thickness(0, 0, 0, 10);
        MarketplaceDetailUi.Bind(this, BackgroundProperty, "BrushPanelSoft");
        MarketplaceDetailUi.Bind(this, BorderBrushProperty, "BrushBorder");

        // Рамка кадра 16:9 по ширине колонки: высота не прыгает от шага к шагу.
        var frame = new Border { CornerRadius = new CornerRadius(16, 16, 0, 0), ClipToBounds = true, Background = Brushes.White, Child = _image };
        _image.MaxWidth = 960;
        _image.HorizontalAlignment = HorizontalAlignment.Center;

        // Подписи шагов — в одной ячейке, видна одна; невидимые держат высоту самой длинной.
        var captionHost = new Grid { Margin = new Thickness(16, 10, 16, 0) };
        foreach (var (_, caption) in steps)
        {
            var text = MarketplaceDetailUi.Text(caption, 15, "BrushText", FontWeight.SemiBold);
            text.TextWrapping = TextWrapping.Wrap;
            text.TextAlignment = TextAlignment.Center;
            text.HorizontalAlignment = HorizontalAlignment.Center;
            text.Opacity = 0;
            _captions.Add(text);
            captionHost.Children.Add(text);
        }

        var dotsRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        for (var i = 0; i < steps.Count; i++)
        {
            var dot = new Avalonia.Controls.Shapes.Ellipse { Width = 8, Height = 8 };
            var index = i;
            dot.PointerPressed += (_, _) => Show(index);
            _dots.Add(dot);
            dotsRow.Children.Add(dot);
        }
        _playButton.Width = _playButton.Height = 28;
        _playButton.CornerRadius = new CornerRadius(14);
        _playButton.Background = Brushes.Transparent;
        _playButton.Child = _playIcon;
        _playIcon.HorizontalAlignment = HorizontalAlignment.Center;
        _playIcon.VerticalAlignment = VerticalAlignment.Center;
        MarketplaceDetailUi.Bind(_playIcon, PathIcon.ForegroundProperty, "BrushText");
        MarketplaceDetailUi.Bind(_counter, TextBlock.ForegroundProperty, "BrushTextSoft");
        MarketplaceDetailUi.MakeClickable(_playButton, MarketplaceDetailUi.Word("pause"), TogglePause);
        _counter.Margin = new Thickness(2, 0, 8, 0);
        var controls = new Border
        {
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(10, 2, 4, 2),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 8, 0, 0),
            Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { dotsRow, _playButton, _counter } },
        };
        MarketplaceDetailUi.Bind(controls, BackgroundProperty, "BrushPanel");

        Child = new StackPanel { Children = { frame, captionHost, controls } };
        UpdatePlayIcon();
        Refresh();

        _timer.Tick += (_, _) => Advance();
        AttachedToVisualTree += (_, _) => ResumeTimer();
        DetachedFromVisualTree += (_, _) => StopTimer();
    }

    private Bitmap? BitmapAt(int i)
    {
        if (_bitmaps[i] is null)
        {
            var uri = _steps[i].Uri;
            // 2026-12-24 (аудит №8, п. 4): кадр из пакета модуля сверяется с подписанным манифестом (sha256 файла до 32 МБ) — читаем в фоне, а не в потоке интерфейса;
            // встроенные кадры (avares) — как раньше, сразу.
            if (uri.StartsWith(MarketplaceModulePackages.MediaScheme, StringComparison.Ordinal))
            {
                _loading ??= new bool[_bitmaps.Length];
                if (!_loading[i])
                {
                    _loading[i] = true;
                    System.Threading.Tasks.Task.Run(() => MarketplaceMedia.LoadBitmap(uri)).ContinueWith(t =>
                    {
                        var bmp = t.IsCompletedSuccessfully ? t.Result : null;
                        Dispatcher.UIThread.Post(() =>
                        {
                            if (_bitmaps[i] is not null || bmp is null)
                            {
                                bmp?.Dispose();
                                return;
                            }
                            _bitmaps[i] = bmp;
                            if (i == _index)
                                _image.Source = bmp;
                        });
                    }, System.Threading.Tasks.TaskScheduler.Default);
                }
                return null;
            }
            _bitmaps[i] = MarketplaceMedia.LoadBitmap(uri);
        }
        return _bitmaps[i];
    }

    private void Refresh()
    {
        _image.Source = BitmapAt(_index);
        for (var i = 0; i < _captions.Count; i++)
        {
            _captions[i].Opacity = i == _index ? 1 : 0;
            MarketplaceDetailUi.Bind(_dots[i], Avalonia.Controls.Shapes.Shape.FillProperty, i == _index ? "BrushAccent" : "BrushBorderStrong");
        }
        _counter.Text = $"{_index + 1} / {_steps.Count}";
    }

    private void Advance()
    {
        if (_steps.Count < 2)
            return;
        _index = (_index + 1) % _steps.Count;
        Refresh();
    }

    private void ResumeTimer()
    {
        if (_steps.Count < 2 || _paused || _timerRunning)
            return;
        _timer.Start();
        _timerRunning = true;
        Interlocked.Increment(ref RunningTimers);
    }

    private void StopTimer()
    {
        _timer.Stop();
        if (_timerRunning)
        {
            _timerRunning = false;
            Interlocked.Decrement(ref RunningTimers);
        }
    }

    private void TogglePause()
    {
        _paused = !_paused;
        if (_paused)
            StopTimer();
        else
            ResumeTimer();
        UpdatePlayIcon();
    }

    private void UpdatePlayIcon()
    {
        _playIcon.Data = MarketplaceDetailUi.Icon(_paused ? "play" : "pause");
        Avalonia.Automation.AutomationProperties.SetName(_playButton, MarketplaceDetailUi.Word(_paused ? "play" : "pause"));
        ToolTip.SetTip(_playButton, MarketplaceDetailUi.Word(_paused ? "play" : "pause"));
    }
}
