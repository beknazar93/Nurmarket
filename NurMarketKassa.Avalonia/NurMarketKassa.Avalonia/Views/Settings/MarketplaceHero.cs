using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views.Settings;

/// <summary>2026-10-23, ТЗ «Маркетплейс — редизайн и медиа» (П-2), 3.2–3.4: тёмный баннер «Рекомендуем» наверху витрины.
/// До 5 элементов (IsFeatured), ‹ › и точки, автосмена раз в 8 с (пауза при наведении), таймер стоит, пока баннер не на экране
/// (DetachedFromVisualTree). Цвета баннера фиксированные (тёмный всегда, как в брендбуке) — в обеих темах программы одинаков.
/// Справа — первый слайд элемента (если файл есть), иначе обложка кодом: градиент цвета элемента и векторный значок.</summary>
internal sealed class MarketplaceHero : Border
{
    private const string Ink = "#191919";
    private static readonly IBrush White = Brushes.White;
    private static readonly IBrush Light = new SolidColorBrush(Color.Parse("#DDDDDD"));
    private static readonly IBrush LabelBrush = new SolidColorBrush(Color.Parse("#CCCCCC"));

    private readonly IReadOnlyList<MarketplaceItem> _items;
    private readonly Action<string> _open;
    private readonly bool _compact;
    private readonly ContentControl _slot = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(8) };
    private readonly Dictionary<int, Bitmap?> _bitmaps = new();
    private int _index;
    private bool _hover;

    public MarketplaceHero(IReadOnlyList<MarketplaceItem> items, bool compact, Action<string> open)
    {
        _items = items;
        _compact = compact;
        _open = open;
        Height = compact ? 156 : 220;
        CornerRadius = new CornerRadius(20);
        ClipToBounds = true;
        Child = new Grid
        {
            Children =
            {
                new BrandPattern { Foreground = White, Opacity = 0.06, CellSize = 64 },
                _slot,
            },
        };
        _timer.Tick += (_, _) =>
        {
            if (!_hover && _items.Count > 1)
                Show((_index + 1) % _items.Count);
        };
        PointerEntered += (_, _) => _hover = true;
        PointerExited += (_, _) => _hover = false;
        Show(0);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_slot.Content == null)
            Show(_index);
        if (_items.Count > 1)
            _timer.Start();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        // Таймер стоит и картинки освобождаются, пока баннера не видно (на странице «подробно» он не нужен).
        _timer.Stop();
        _generation++;
        _slot.Content = null;
        foreach (var bmp in _bitmaps.Values)
            bmp?.Dispose();
        _bitmaps.Clear();
    }

    private void Show(int index)
    {
        _index = (index % _items.Count + _items.Count) % _items.Count;
        var item = _items[_index];
        var color = ParseColor(item.IconColor);
        Background = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0.5, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 0.5, RelativeUnit.Relative),
            GradientStops =
            {
                new GradientStop(Color.Parse(Ink), 0),
                new GradientStop(Color.Parse(AccentThemeService.MixHex(Ink, ToHex(color), 0.35)), 1),
            },
        };
        _slot.Content = BuildSlide(item);
    }

    private void Restart()
    {
        if (_items.Count > 1)
        {
            _timer.Stop();
            _timer.Start();
        }
    }

    private Control BuildSlide(MarketplaceItem item)
    {
        var iconSize = _compact ? 56.0 : 72.0;
        var icon = MarketplaceStoreView.BuildIcon(item, iconSize);
        icon.VerticalAlignment = VerticalAlignment.Top;

        var label = new TextBlock
        {
            Text = item.KindLabel.ToUpperInvariant() + " · " + Tr.T("РЕКОМЕНДУЕМ", "СУНУШТАЙБЫЗ", "RECOMMENDED", "ÖNERİLEN", "TAVSIYA ETAMIZ"),
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            Foreground = LabelBrush,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var title = new TextBlock
        {
            Text = item.Title,
            FontSize = _compact ? 22 : 28,
            FontWeight = FontWeight.Bold,
            Foreground = White,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
        };
        var tagline = new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(item.Tagline) ? item.ShortDescription : item.Tagline,
            FontSize = _compact ? 14 : 15,
            Foreground = Light,
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = _compact ? 1 : 2,
            // 2026-12-18 (волна 2 аудита): явная высота строки — высота подписи не зависит от того, одна строка в слайде или две (баннер не прыгает при автосмене).
            LineHeight = 20,
            Height = 20 * (_compact ? 1 : 2),
        };
        // 2026-12-18 (волна 2 аудита): текстовая колонка не «по ширине текста», а всегда на всю доступную ширину до MaxWidth — иначе при автосмене слайда
        // (каждые 8 с) ширина колонки и всё, что от неё зависит, менялась (LayoutStabilityTests.Owner_Section_LayoutIsStable[marketplace] мигал).
        var texts = new StackPanel { Spacing = 2, MaxWidth = _compact ? 560 : 580, HorizontalAlignment = HorizontalAlignment.Stretch, Children = { label, title, tagline } };
        Grid.SetColumn(texts, 1);
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Children = { icon, texts } };
        icon.Margin = new Thickness(0, 0, 16, 0);

        var more = new Button { Content = Tr.T("Подробнее", "Кененирээк", "Details", "Ayrıntılar", "Batafsil") };
        more.Classes.Add("mp-hero-btn");
        more.Height = 40; // 2026-11-28: в компактном виде было 36 — меньше цели нажатия 40 px
        Avalonia.Automation.AutomationProperties.SetName(more, item.Title);
        more.Click += (_, _) => _open(item.Id);

        var price = BuildPrice(item);
        var nav = BuildNav();

        Control actions;
        if (_compact)
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto") };
            more.Margin = new Thickness(0, 0, 16, 0);
            Grid.SetColumn(price, 1);
            Grid.SetColumn(nav, 3);
            row.Children.Add(more);
            row.Children.Add(price);
            row.Children.Add(nav);
            actions = row;
        }
        else
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, Children = { more, price } };
            actions = new StackPanel { Spacing = 10, Children = { row, nav } };
            nav.HorizontalAlignment = HorizontalAlignment.Left;
        }

        var left = new StackPanel
        {
            Spacing = _compact ? 8 : 12,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { head, actions },
        };

        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions(_compact ? "*" : "*,Auto"),
            Margin = _compact ? new Thickness(20, 12) : new Thickness(28, 14, 28, 14),
            Background = Brushes.Transparent,
        };
        grid.Children.Add(left);
        if (!_compact)
        {
            var pic = BuildPicture(item);
            pic.Margin = new Thickness(16, 0, 0, 0);
            Grid.SetColumn(pic, 1);
            grid.Children.Add(pic);
        }

        grid.Cursor = new Cursor(StandardCursorType.Hand);
        grid.Tapped += (_, e) =>
        {
            // Нажатие на ‹ › и точки — не открытие; на любое другое место баннера — открытие страницы «подробно».
            for (var v = e.Source as Visual; v != null && !ReferenceEquals(v, grid); v = v.GetVisualParent())
                if (v is Button)
                    return;
            _open(item.Id);
        };
        return grid;
    }

    private Control BuildPrice(MarketplaceItem item)
    {
        var line = item.TileStatusLine;
        var check = line.StartsWith('✓');
        var text = new TextBlock
        {
            Text = line.TrimStart('✓', ' '),
            FontSize = _compact ? 15 : 16,
            FontWeight = FontWeight.Bold,
            Foreground = White,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        // 2026-12-18 (волна 2 аудита): блок цены фиксированной ширины и с одинаковым составом на любом слайде (галочка есть всегда, у слайдов без неё — прозрачная и без сдвига текста):
        // раньше ширина и состав зависели от строки статуса, и автосмена слайда двигала кнопки рядом.
        var panel = new Grid { Width = _compact ? 190 : 210, VerticalAlignment = VerticalAlignment.Center, Background = Brushes.Transparent };
        panel.Children.Add(new PathIcon { Width = 16, Height = 16, Data = MarketplaceIcons.Get("check"), Foreground = White, Opacity = check ? 1 : 0, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center });
        text.Margin = new Thickness(check ? 22 : 0, 0, 0, 0);
        panel.Children.Add(text);
        return panel;
    }

    private Control BuildNav()
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        if (_items.Count < 2)
            return panel;

        Button Arrow(string key, int delta, string name)
        {
            var b = new Button { Content = MarketplaceIcons.Icon(key, 18) };
            b.Classes.Add("mp-hero-nav");
            Avalonia.Automation.AutomationProperties.SetName(b, name);
            b.Click += (_, _) =>
            {
                Show(_index + delta);
                Restart();
            };
            return b;
        }

        panel.Children.Add(Arrow("chevron-left", -1, Tr.T("Назад", "Артка", "Previous", "Önceki", "Orqaga")));
        // 2026-12-24 (аудит кассы №12): точка — прозрачная кнопка 16×44 с видимой точкой 8×8 внутри (цель нажатия), промежуток даёт сама ширина кнопки
        var dots = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 0, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0) };
        for (var i = 0; i < _items.Count; i++)
        {
            var target = i;
            var mark = new Border();
            mark.Classes.Add("mp-dot-mark");
            var dot = new Button { Content = mark };
            dot.Classes.Add("mp-hero-dot");
            dot.Classes.Set("active", i == _index);
            Avalonia.Automation.AutomationProperties.SetName(dot, _items[i].Title);
            dot.Click += (_, _) =>
            {
                Show(target);
                Restart();
            };
            dots.Children.Add(dot);
        }
        panel.Children.Add(dots);
        panel.Children.Add(Arrow("chevron-right", 1, Tr.T("Вперёд", "Алдыга", "Next", "Sonraki", "Oldinga")));
        return panel;
    }

    private Control BuildPicture(MarketplaceItem item)
    {
        var frame = new Border
        {
            Width = 340,
            Height = 191,
            CornerRadius = new CornerRadius(12),
            ClipToBounds = true,
            VerticalAlignment = VerticalAlignment.Center,
            BoxShadow = BoxShadows.Parse("0 8 24 0 #66000000"),
            Background = Brushes.Transparent,
        };
        // 2026-12-13 (аудит 13.12, С-7): картинка 1280×720 больше не декодируется на UI-потоке при открытии Маркетплейса — сначала обложка кодом, картинка подменяет её, когда декодируется в фоне.
        var uri = item.Slides.Count > 0 ? MarketplaceMedia.ResolveSlide(item, item.Slides[0]) : null;
        var loading = uri != null && !_bitmaps.ContainsKey(_index);
        if (uri != null && _bitmaps.TryGetValue(_index, out var cached) && cached != null)
        {
            frame.Child = new Image { Source = cached, Stretch = Stretch.UniformToFill };
        }
        else
        {
            // Нет слайда — обложка кодом: градиент цвета элемента и белый (или тёмный по контрасту) значок.
            var color = ParseColor(item.IconColor);
            var hex = ToHex(color);
            var cover = new Grid
            {
                Background = new LinearGradientBrush
                {
                    StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                    EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                    GradientStops =
                    {
                        new GradientStop(color, 0),
                        new GradientStop(Color.Parse(AccentThemeService.MixHex(hex, "#000000", 0.35)), 1),
                    },
                },
            };
            var geo = MarketplaceIcons.Get(item.IconKey);
            if (geo != null)
                cover.Children.Add(new PathIcon { Width = 88, Height = 88, Data = geo, Foreground = new SolidColorBrush(Color.Parse(MarketplaceStoreView.GlyphColorOn(hex))), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
            else
                cover.Children.Add(new TextBlock { Text = item.IconGlyph, FontSize = 64, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
            frame.Child = cover;
            if (loading)
                _ = LoadPictureAsync(frame, _index, uri!);
        }
        return frame;
    }

    private int _generation; // растёт, когда баннер уходит с экрана: опоздавшая картинка из фона выбрасывается

    private async System.Threading.Tasks.Task LoadPictureAsync(Border frame, int index, string uri)
    {
        var generation = _generation;
        _bitmaps[index] = null; // занято: повторно не грузим; после загрузки заменится
        Bitmap? bmp;
        try
        {
            bmp = await System.Threading.Tasks.Task.Run(() => MarketplaceMedia.LoadBitmap(uri, 680)).ConfigureAwait(true); // 340 px × 2 для плотных экранов
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Маркетплейс: картинка баннера «{uri}» не загрузилась: {ex.Message}", "WARNING");
            return;
        }
        if (bmp == null)
            return;
        if (generation != _generation || !this.IsAttachedToVisualTree())
        {
            bmp.Dispose();
            return;
        }
        _bitmaps[index] = bmp;
        if (frame.IsAttachedToVisualTree())
            frame.Child = new Image { Source = bmp, Stretch = Stretch.UniformToFill };
    }

    private static Color ParseColor(string hex) => Color.TryParse(hex, out var c) ? c : Color.Parse("#FFB208");

    private static string ToHex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";
}
