using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Interfaces;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views.Dialogs;

/// <summary>2026-12-03 (задача «проверка цены без чека»): отсканировали или набрали название — крупно цена, за какую единицу, опт, остаток.
/// Чек не меняется: окно только читает каталог (не нашли — спрашивает сервер, как касса при скане).</summary>
public sealed class PriceCheckDialog : Window
{
    private static string T(string ru, string ky, string en, string tr, string uz) => Tr.T(ru, ky, en, tr, uz);

    public static string ActionText => T("Проверка цены", "Бааны текшерүү", "Price check", "Fiyat sorgulama", "Narxni tekshirish");

    private readonly TextBox _box;
    private readonly TextBlock _status;
    private readonly TextBlock _title;
    private readonly TextBlock _price;
    private readonly TextBlock _per;
    private readonly StackPanel _card;
    private readonly StackPanel _notes = new() { Spacing = 3 };
    private readonly StackPanel _matches = new() { Name = "PriceCheckMatches", Spacing = 6 };
    private IBarcodeInputService? _scanner;
    private int _search;

    public PriceCheckDialog()
    {
        Title = ActionText;
        Width = 560;
        Height = 520; // высота постоянная: результат не выталкивает окно за низ экрана 1024×600
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SystemDecorations = SystemDecorations.None;
        CanResize = false;
        Bind(BackgroundProperty, this.GetResourceObservable("DialogWindowBackground"));
        Bind(TransparencyLevelHintProperty, this.GetResourceObservable("DialogTransparencyHint"));

        _box = new TextBox
        {
            Name = "PriceCheckBox", FontSize = 18, Height = 46, MaxLength = 100, VerticalContentAlignment = VerticalAlignment.Center,
            Watermark = T("Штрихкод или название", "Штрихкод же аталышы", "Barcode or name", "Barkod veya ad", "Shtrix-kod yoki nomi"),
        };
        Avalonia.Automation.AutomationProperties.SetName(_box, _box.Watermark);
        _box.InnerRightContent = new NurMarketKassa.AvaloniaHost.Controls.CameraScanButton(null, size: 36); // 2026-12-13: камера — как скан (диалог слушает сканер)
        _box.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter)
                return;
            e.Handled = true;
            _ = SearchAsync(_box.Text);
        };
        var find = new Button { Name = "PriceCheckFind", Content = T("Найти", "Табуу", "Find", "Bul", "Topish"), MinHeight = 46, VerticalContentAlignment = VerticalAlignment.Center };
        find.Classes.Add("modal-cancel");
        find.Click += (_, _) => _ = SearchAsync(_box.Text);
        find.Margin = new Avalonia.Thickness(8, 0, 0, 0);
        var searchRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { _box, find } };
        Grid.SetColumn(find, 1);

        _status = Text("PriceCheckStatus", 13.5, "BrushTextSoft");
        _status.Text = T("Отсканируйте товар или наберите название и нажмите Enter. Чек не изменится.", "Товарды сканерлеңиз же аталышын жазып Enter басыңыз. Чек өзгөрбөйт.",
            "Scan a product or type its name and press Enter. The receipt stays unchanged.", "Ürünü okutun veya adını yazıp Enter'a basın. Fiş değişmez.",
            "Tovarni skanerlang yoki nomini yozib Enter bosing. Chek o'zgarmaydi.");
        _title = Text("PriceCheckName", 17, "BrushText", FontWeight.SemiBold);
        _price = Text("PriceCheckPrice", 38, "BrushText", FontWeight.Bold);
        _per = Text("PriceCheckPer", 14, "BrushTextSoft");
        _card = new StackPanel { Spacing = 4, IsVisible = false, Children = { _title, _price, _per, _notes } };

        var close = new Button { Name = "PriceCheckClose", Content = T("Закрыть", "Жабуу", "Close", "Kapat", "Yopish"), IsCancel = true };
        close.Classes.Add("modal-cancel");
        close.Click += (_, _) => Close();

        Content = new ModalShell
        {
            Margin = new Avalonia.Thickness(16), Title = ActionText, InitialFocus = _box,
            Footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { close } },
            Content = new StackPanel { Spacing = 12, Children = { searchRow, _status, _card, _matches } },
        };

        Opened += (_, _) =>
        {
            _box.Focus();
            // Камера на Android и встроенный сканер терминала отдают код не клавишами, а событием (обычный USB-сканер печатает прямо в поле).
            _scanner = App.AppHost?.Services.GetService<IBarcodeInputService>();
            if (_scanner is not null)
                _scanner.BarcodeScanned += OnScanned;
        };
        Closed += (_, _) =>
        {
            _search++;
            if (_scanner is not null)
                _scanner.BarcodeScanned -= OnScanned;
        };
    }

    private void OnScanned(string code)
    {
        if (!IsActive)
            return;
        _box.Text = code;
        _ = SearchAsync(code);
    }

    private static List<CatalogProductTileVm> Catalog() => CatalogCacheService.Products.ToList();

    /// <summary>Найти по коду или названию и показать. Новый поиск отменяет ответ старого.</summary>
    public async Task SearchAsync(string? text)
    {
        var raw = (text ?? "").Trim();
        if (raw.Length == 0)
            return;
        var run = ++_search;
        try
        {
            var code = ProductCodeLookup.Normalize(raw);
            if (ProductCodeLookup.FindLocal(code) is { } local)
            {
                Show(PriceCheck.For(local.Product, local, code));
                return;
            }

            if (PriceCheck.FindPack(Catalog(), code) is { } pack)
            {
                Show(PriceCheck.ForPack(pack.Product, pack.Unit));
                return;
            }

            var isCode = PriceCheck.LooksLikeCode(code);
            // Длинный код без точного совпадения — не подбираем «похожие» названия, а спрашиваем сервер.
            if (!(isCode && code.Length >= 8) && ShowMatches(PriceCheck.ByName(Catalog(), raw)))
                return;

            Message(T("Ищем на сервере…", "Серверден изделүүдө…", "Searching the server…", "Sunucuda aranıyor…", "Serverdan qidirilmoqda…"));
            bool unavailable;
            if (isCode)
            {
                var result = await ProductCodeLookup.FindOnServerAsync(code).ConfigureAwait(true);
                if (run != _search)
                    return;
                if (result.Hit is { } found)
                {
                    Show(PriceCheck.For(found.Product, found, code));
                    return;
                }

                unavailable = result.Unavailable;
            }
            else
            {
                var (added, reachable) = await ProductCodeLookup.StoreTextSearchHitsAsync(raw).ConfigureAwait(true);
                if (run != _search)
                    return;
                if (added > 0 && ShowMatches(PriceCheck.ByName(Catalog(), raw)))
                    return;
                unavailable = !reachable;
            }

            Message(unavailable
                ? T("Нет связи с сервером, а в каталоге этой кассы такого товара нет.", "Сервер менен байланыш жок, бул кассанын каталогунда мындай товар жок.",
                    "No connection to the server, and this register's catalog has no such product.", "Sunucuya bağlantı yok, bu kasanın kataloğunda da böyle bir ürün yok.",
                    "Server bilan aloqa yo'q, bu kassa katalogida esa bunday tovar yo'q.")
                : T($"Товар не найден: {raw}", $"Товар табылган жок: {raw}", $"Product not found: {raw}", $"Ürün bulunamadı: {raw}", $"Tovar topilmadi: {raw}"));
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Проверка цены «{raw}» не удалась: {ex.Message}", "WARNING");
            if (run == _search)
                Message(T("Не получилось проверить цену. Повторите.", "Бааны текшерүү мүмкүн болгон жок. Кайталаңыз.", "Could not check the price. Try again.",
                    "Fiyat sorgulanamadı. Tekrar deneyin.", "Narxni tekshirib bo'lmadi. Qayta urinib ko'ring."));
        }
        finally
        {
            if (run == _search)
                _box.SelectAll(); // следующий скан заменяет прошлый код
        }
    }

    private void Message(string text)
    {
        _card.IsVisible = false;
        _matches.Children.Clear();
        _status.Text = text;
        _status.IsVisible = true;
    }

    private void Show(PriceCheck.Card card)
    {
        _status.IsVisible = false;
        _matches.Children.Clear();
        _title.Text = card.Title;
        _price.Text = card.Price;
        _per.Text = card.PerUnit;
        _notes.Children.Clear();
        foreach (var note in card.Notes)
        {
            var line = Text(null, 14, "BrushText");
            line.Text = note;
            _notes.Children.Add(line);
        }

        _card.IsVisible = true;
    }

    /// <summary>Один товар — сразу карточка; несколько — список на выбор. false — ничего не нашлось.</summary>
    private bool ShowMatches(IReadOnlyList<CatalogProductTileVm> found)
    {
        if (found.Count == 0)
            return false;
        if (found.Count == 1)
        {
            Show(PriceCheck.For(found[0]));
            return true;
        }

        Message(T("Выберите товар:", "Товарды тандаңыз:", "Choose a product:", "Ürün seçin:", "Tovarni tanlang:"));
        foreach (var product in found)
        {
            var name = Text(null, 14, "BrushText");
            name.Text = product.Title;
            name.MaxLines = 2;
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            name.VerticalAlignment = VerticalAlignment.Center;
            var price = Text(null, 15, "BrushText", FontWeight.Bold);
            price.Text = PriceCheck.For(product).Price;
            price.VerticalAlignment = VerticalAlignment.Center;
            price.Margin = new Avalonia.Thickness(10, 0, 0, 0);
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { name, price } };
            Grid.SetColumn(price, 1);
            var button = new Button { Content = row, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, MinHeight = 44 };
            button.Classes.Add("modal-cancel");
            Avalonia.Automation.AutomationProperties.SetName(button, product.Title);
            var chosen = product;
            button.Click += (_, _) =>
            {
                Show(PriceCheck.For(chosen));
                _box.Focus();
            };
            _matches.Children.Add(button);
        }

        return true;
    }

    private TextBlock Text(string? name, double size, string brush, FontWeight? weight = null)
    {
        var t = new TextBlock { Name = name, FontSize = size, FontWeight = weight ?? FontWeight.Normal, TextWrapping = TextWrapping.Wrap };
        t.Bind(TextBlock.ForegroundProperty, t.GetResourceObservable(brush));
        return t;
    }
}
