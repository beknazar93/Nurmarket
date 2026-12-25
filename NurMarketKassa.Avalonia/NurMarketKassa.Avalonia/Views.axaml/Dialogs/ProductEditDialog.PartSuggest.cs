using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.Core.Application;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views.Dialogs;

// 2026-11-28 (владелец, сфера «Автозапчасти»: «добавление товара по каталожным номерам — как при сканере сразу выходили название и марка»): в карточке НОВОГО товара
// после ввода / скана / вставки номера в «Каталожный номер» или «OEM» (пауза 0,6 с, потеря фокуса, Enter) ищем среди товаров компании (PartNumberSuggest: основной номер,
// OEM, кросс-номера; пробелы, дефисы, регистр и кириллица не мешают; сеть не нужна) и под полем показываем плашку «Найдено: название · марка — Подставить».
// Ничего не меняется само: поля заполняются только по кнопке. Сервер «каталога по номеру детали» не даёт (ответы Умара 19.11/20.11) — внешних запросов здесь нет.
// Вне сферы «Автозапчасти» и у существующего товара ничего не происходит.
public partial class ProductEditDialog
{
    private StackPanel _apSuggestHost = null!;
    private DispatcherTimer? _apSuggestTimer;
    private string _apSuggestSig = "";     // подпись последнего поиска: тот же ввод — не ищем снова (и не показываем плашку повторно после «Скрыть»)
    private bool _apSuggestMute;           // идёт подстановка — правки полей поиск не запускают
    private int _apSuggestRun;             // номер запроса: устаревший ответ отбрасывается

    private static readonly TimeSpan PartSuggestPause = TimeSpan.FromMilliseconds(600);

    private bool PartSuggestOn => AutoPartVisible && _existing is null && !IsQuickAddMode;

    /// <summary>Номер, набранный в поле «Каталожный номер» или «OEM», — отсканированный/вставленный текст остаётся в поле (не уходит в «Штрихкод»).</summary>
    private bool IsPartNumberField(object? focused) =>
        AutoPartVisible && focused is TextBox box && (ReferenceEquals(box, CodeBox) || ReferenceEquals(box, _apOem));

    private void InitPartSuggest()
    {
        if (!AutoPartsProfile.IsActive || _existing is not null)
            return;
        _apSuggestHost = new StackPanel { Spacing = 6, IsVisible = false };
        AutoPartBlock.Children.Insert(0, _apSuggestHost);

        CodeBox.TextChanged += (_, _) => SchedulePartSuggest();
        _apOem.TextChanged += (_, _) => SchedulePartSuggest();
        CodeBox.LostFocus += (_, _) => RunPartSuggestNow();
        _apOem.LostFocus += (_, _) => RunPartSuggestNow();
        CodeBox.KeyDown += (_, e) =>
        {
            // Скан каталожного номера кончается Enter: ищем сразу и не даём Enter сработать как «Сохранить».
            if (e.Key == Avalonia.Input.Key.Enter)
            {
                e.Handled = true;
                RunPartSuggestNow();
            }
        };
        Closed += (_, _) => _apSuggestTimer?.Stop();
    }

    private void SchedulePartSuggest()
    {
        if (!PartSuggestOn || _apSuggestMute)
            return;
        _apSuggestTimer ??= new DispatcherTimer { Interval = PartSuggestPause };
        _apSuggestTimer.Stop();
        _apSuggestTimer.Tick -= OnPartSuggestTick;
        _apSuggestTimer.Tick += OnPartSuggestTick;
        _apSuggestTimer.Start();
    }

    private void OnPartSuggestTick(object? sender, EventArgs e)
    {
        _apSuggestTimer?.Stop();
        RunPartSuggestNow();
    }

    private void RunPartSuggestNow()
    {
        _apSuggestTimer?.Stop();
        if (!PartSuggestOn || _apSuggestMute)
            return;
        var codeText = _code;
        var oemText = _apOem.Text;
        var sig = string.Join("|", PartNumberSuggest.Queries(new[] { codeText }, true)) + "#" + string.Join("|", PartNumberSuggest.Queries(new[] { oemText }, false));
        if (sig == _apSuggestSig)
            return;
        _apSuggestSig = sig;
        var run = ++_apSuggestRun;
        CatalogProductTileVm[] catalog;
        try { catalog = CatalogCacheService.Products.ToArray(); }
        catch (Exception) { catalog = []; } // каталог как раз перезаписывается — подсказка подождёт следующего ввода
        var own = PartNumbers.Norm(codeText);
        _ = FindAndShowAsync(run, catalog, codeText, oemText, own);
    }

    private async Task FindAndShowAsync(int run, CatalogProductTileVm[] catalog, string? codeText, string? oemText, string own)
    {
        List<PartSuggestion> found;
        try
        {
            found = await Task.Run(() =>
            {
                var list = PartNumberSuggest.Find(new[] { codeText }, catalog, asMainNumber: true, ownNumber: own, brandOf: AutoPartHub.BrandOf);
                // Из поля OEM — аналоги; товар, уже найденный по каталожному номеру, второй раз не показываем.
                foreach (var a in PartNumberSuggest.Find(new[] { oemText }, catalog, asMainNumber: false, ownNumber: own, brandOf: AutoPartHub.BrandOf))
                    if (list.All(x => !ReferenceEquals(x.Product, a.Product)))
                        list.Add(a);
                return list.Take(3).ToList();
            }).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Карточка товара: поиск по каталожному номеру не удался: {ex.GetType().Name}: {ex.Message}", "DEBUG");
            return;
        }
        if (run != _apSuggestRun)
            return; // ввод уже изменился — ответ устарел
        ShowPartSuggestions(found);
    }

    private void ShowPartSuggestions(IReadOnlyList<PartSuggestion> found)
    {
        _apSuggestHost.Children.Clear();
        _apSuggestHost.IsVisible = found.Count > 0;
        foreach (var s in found)
            _apSuggestHost.Children.Add(BuildSuggestionRow(s));
        if (found.Count > 0)
            PosLogger.Log($"Карточка товара: по каталожному номеру найдено в каталоге компании: {found.Count} (первый — товар {found[0].Product.Id}).", "CATALOG");
    }

    private Control BuildSuggestionRow(PartSuggestion s)
    {
        var same = s.Kind == PartSuggestKind.SameProduct;
        var nameBrand = string.Join(" · ", new[] { s.Name, s.Brand }.Where(x => !string.IsNullOrWhiteSpace(x)));
        var via = s.Via switch
        {
            "oem" => Tr.T("тот же OEM", "ошол эле OEM", "same OEM", "aynı OEM", "xuddi shu OEM"),
            "cross" => Tr.T("кросс-номер", "кросс-номер", "cross number", "çapraz numara", "kross-raqam"),
            _ => Tr.T("номер совпал", "номер дал келди", "number matches", "numara eşleşti", "raqam mos keldi"),
        };
        var title = new TextBlock
        {
            Text = "✓ " + Tr.T("Найдено: ", "Табылды: ", "Found: ", "Bulundu: ", "Topildi: ") + nameBrand + (same ? "" : " — " + via),
            FontWeight = FontWeight.SemiBold, FontSize = 13.5, TextWrapping = TextWrapping.Wrap,
        };
        title.Bind(TextBlock.ForegroundProperty, title.GetResourceObservable("BrushText"));
        var note = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap };
        note.Bind(TextBlock.ForegroundProperty, note.GetResourceObservable("BrushTextSoft"));
        note.Text = same
            ? Tr.T("Этот номер уже есть в вашем каталоге — чтобы не плодить дубль, откройте этот товар. «Подставить» возьмёт название, марку, OEM, кросс-номера и «подходит к» (для той же детали с другим состоянием).",
                "Бул номер каталогуңузда бар — кайталабоо үчүн ошол товарды ачыңыз. «Коюу» аталышын, маркасын, OEM, кросс-номерлерди жана «ылайыктуу» дегенди алат (абалы башка ошол эле тетик үчүн).",
                "This number is already in your catalog — to avoid a duplicate, open that product. “Fill in” takes the name, brand, OEM, cross numbers and “fits” (for the same part in another condition).",
                "Bu numara kataloğunuzda zaten var — kopya olmasın diye o ürünü açın. «Uygula» adı, markayı, OEM, çapraz numaraları ve «uyumlu» bilgisini alır (aynı parçanın başka durumu için).",
                "Bu raqam katalogingizda bor — takrorlanmasligi uchun bu mahsulotni oching. «Qo'yish» nomi, brendi, OEM, kross-raqamlar va «mos keladi»ni oladi (xuddi shu detalning boshqa holati uchun).")
            : Tr.T("Аналог по номеру. «Подставить» возьмёт название, OEM, кросс-номера и «подходит к»; марку не трогает — у аналога она своя.",
                "Номер боюнча аналог. «Коюу» аталышын, OEM, кросс-номерлерди жана «ылайыктуу» дегенди алат; маркага тийбейт — аналогдун өз маркасы бар.",
                "An analogue by number. “Fill in” takes the name, OEM, cross numbers and “fits”; the brand is left alone — the analogue has its own.",
                "Numaraya göre muadil. «Uygula» adı, OEM, çapraz numaraları ve «uyumlu» bilgisini alır; markaya dokunmaz — muadilin kendi markası var.",
                "Raqam bo'yicha analog. «Qo'yish» nomi, OEM, kross-raqamlar va «mos keladi»ni oladi; brendga tegmaydi — analogning o'z brendi bor.");

        var apply = new Button { Content = Tr.T("Подставить", "Коюу", "Fill in", "Uygula", "Qo'yish"), MinHeight = 40, Padding = new Thickness(16, 0) };
        apply.Classes.Add("PrimaryButton");
        apply.Click += (_, _) => ApplySuggestion(s);
        var buttons = new WrapPanel { Orientation = Orientation.Horizontal };
        apply.Margin = new Thickness(0, 0, 8, 6);
        buttons.Children.Add(apply);
        if (same)
        {
            var open = new Button { Content = Tr.T("Открыть товар", "Товарды ачуу", "Open the product", "Ürünü aç", "Mahsulotni ochish"), MinHeight = 40, Padding = new Thickness(16, 0), Margin = new Thickness(0, 0, 8, 6) };
            open.Classes.Add("SecondaryButton");
            open.Click += async (_, _) => await OpenExistingFromSuggestionAsync(s).ConfigureAwait(true);
            buttons.Children.Add(open);
        }
        var hide = new Button { Content = Tr.T("Скрыть", "Жашыруу", "Hide", "Gizle", "Yashirish"), MinHeight = 40, Padding = new Thickness(16, 0), Margin = new Thickness(0, 0, 8, 6) };
        hide.Classes.Add("SecondaryButton");
        hide.Click += (_, _) => { _apSuggestHost.Children.Clear(); _apSuggestHost.IsVisible = false; };
        buttons.Children.Add(hide);

        var stack = new StackPanel { Spacing = 4 };
        stack.Children.Add(title);
        stack.Children.Add(note);
        stack.Children.Add(buttons);
        var card = new Border { CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 10), BorderThickness = new Thickness(1), Child = stack };
        card.Bind(Border.BackgroundProperty, card.GetResourceObservable("BrushAccentSoft"));
        card.Bind(Border.BorderBrushProperty, card.GetResourceObservable("BrushAccent"));
        return card;
    }

    /// <summary>Подстановка по кнопке: название и (для того же товара) марка — поверх набранного, категория — только в пустое поле; OEM, кросс-номера и «подходит к» дополняются (набранное остаётся).</summary>
    private void ApplySuggestion(PartSuggestion s)
    {
        var filled = new List<string>();
        _apSuggestMute = true;
        try
        {
            if (!string.IsNullOrWhiteSpace(s.Name) && !string.Equals(ProductName?.Trim(), s.Name.Trim(), StringComparison.Ordinal))
            {
                ProductName = s.Name.Trim();
                filled.Add(Tr.T("название", "аталышы", "name", "ad", "nomi"));
            }
            if (s.Kind == PartSuggestKind.SameProduct && s.Brand.Length > 0 && !string.Equals(Brand?.Trim(), s.Brand, StringComparison.Ordinal))
            {
                Brand = s.Brand;
                filled.Add(Tr.T("марка", "марка", "brand", "marka", "brend"));
            }
            if (string.IsNullOrWhiteSpace(Category) && s.Category.Length > 0)
            {
                Category = s.Category;
                filled.Add(Tr.T("категория", "категория", "category", "kategori", "kategoriya"));
            }
            var oem = PartNumbers.ParseList(_apOem.Text);
            var oemBefore = oem.Count;
            foreach (var n in s.Oem)
                if (!oem.Contains(n, StringComparer.Ordinal) && oem.Count < AutoPartInfo.MaxOem)
                    oem.Add(n);
            if (oem.Count > oemBefore)
            {
                _apOem.Text = string.Join(", ", oem);
                filled.Add("OEM");
            }
            var own = PartNumbers.Norm(_code);
            var cross = PartNumbers.ParseList(_apCross.Text);
            var crossBefore = cross.Count;
            foreach (var n in s.Cross)
                if (n != own && !cross.Contains(n, StringComparer.Ordinal) && !oem.Contains(n, StringComparer.Ordinal) && cross.Count < AutoPartInfo.MaxCross)
                    cross.Add(n);
            if (cross.Count > crossBefore)
            {
                _apCross.Text = string.Join("\n", cross);
                filled.Add(Tr.T("кросс-номера", "кросс-номерлер", "cross numbers", "çapraz numaralar", "kross-raqamlar"));
            }
            var fits = (_apFits.Text ?? "").Split('\n', '\r').Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
            var fitsBefore = fits.Count;
            foreach (var f in s.Fits)
                if (!fits.Contains(f, StringComparer.OrdinalIgnoreCase) && fits.Count < AutoPartInfo.MaxFits)
                    fits.Add(f);
            if (fits.Count > fitsBefore)
            {
                _apFits.Text = string.Join("\n", fits);
                filled.Add(Tr.T("подходит к", "ылайыктуу", "fits", "uyumlu", "mos keladi"));
            }
        }
        finally
        {
            _apSuggestMute = false;
        }
        // Подставленное не должно тут же вызывать новый поиск.
        _apSuggestSig = string.Join("|", PartNumberSuggest.Queries(new[] { _code }, true)) + "#" + string.Join("|", PartNumberSuggest.Queries(new[] { _apOem.Text }, false));
        _apTouched = true;

        _apSuggestHost.Children.Clear();
        var done = new ThemedText("NurFontCaption")
        {
            Text = "✓ " + Tr.T("Подставлено: ", "Коюлду: ", "Filled in: ", "Uygulandı: ", "Qo'yildi: ")
                   + (filled.Count == 0 ? Tr.T("ничего нового — всё уже заполнено", "жаңы эч нерсе жок — баары толтурулган", "nothing new — everything is already filled", "yeni bir şey yok — hepsi dolu", "yangi narsa yo'q — hammasi to'ldirilgan") : string.Join(", ", filled))
                   + Tr.T(". Можно поправить.", ". Оңдосоңуз болот.", ". You can edit it.", ". Düzenleyebilirsiniz.", ". Tahrirlash mumkin."),
            TextWrapping = TextWrapping.Wrap,
        };
        done.Bind(TextBlock.ForegroundProperty, done.GetResourceObservable("BrushTextSoft"));
        _apSuggestHost.Children.Add(done);
        _apSuggestHost.IsVisible = true;
        PosLogger.Log($"Карточка товара: по каталожному номеру подставлено из товара {s.Product.Id} ({(filled.Count == 0 ? "ничего" : string.Join(", ", filled))}).", "CATALOG");
    }

    /// <summary>«Открыть товар»: карточка найденного товара поверх этого окна; сохранили — перечитываем в каталоге только его.</summary>
    private async Task OpenExistingFromSuggestionAsync(PartSuggestion s)
    {
        if (_catalogApi is null)
            return;
        var dialog = new ProductEditDialog(_catalogApi, s.Product);
        var saved = await dialog.ShowDialog<bool>(this).ConfigureAwait(true);
        if (saved && !dialog.SavePending)
            await CatalogCacheService.RefreshProductsAsync([dialog.SavedProductId ?? s.Product.Id]).ConfigureAwait(true);
    }
}
