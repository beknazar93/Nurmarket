using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.Core.Application;
using System.Globalization;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.AvaloniaHost.Views.Dialogs;

// 2026-12-24 (аудит кассы №9, Д-1/А-1): размеры шрифтов окна — токены шкалы темы (ThemedText / ThemedText.Font), а не числа: в сенсорном виде и при масштабе растут вместе с кассой.

/// <summary>Строка чека, которую покупатель возвращает при обмене. UnitRefund — сколько возвращается за 1 шт.</summary>
public sealed record ExchangeReturnLine(string LineId, string? ProductId, string Title, double MaxQuantity, decimal UnitRefund);

/// <summary>Итог проведённого обмена (суммы — по серверу).</summary>
/// <param name="Warning">2026-11-01 (аудит «10 из 10», К-05): сервер засчитал возвращённое больше, чем положено по чеку со скидкой на весь чек —
/// текст для кассира (дальше его показывает окно возврата).</param>
/// <param name="CorrectedDifference">2026-11-01 (контрольный аудит, К2-03): разница по расчёту кассы, когда сервер засчитал возвращённое больше положенного (скидка на весь чек): именно её
/// кассир выдаёт/берёт. null — сервер посчитал верно (берётся <c>Difference</c>).</param>
public sealed record ExchangeOutcome(string ExchangeId, string? NewSaleId, string? NewSaleNumber, decimal ReturnedAmount,
    decimal NewAmount, decimal Difference, string PaymentMethod, string? Warning = null, decimal? CorrectedDifference = null);

/// <summary>
/// 2026-10-06, исследование «Кассы для одежды» (О-30), владелец: «делай всё по этапно». Обмен в одном окне:
/// покупатель возвращает отмеченные позиции чека и берёт другой товар (другой размер, цвет или модель),
/// касса считает «Доплатить» или «Вернуть покупателю», сервер проводит всё одним документом
/// (POST pos/sales/{id}/exchange/: возврат + новый чек, где возвращённое засчитано, деньгами — только разница).
/// Новый товар — поиском по названию или сканером (штрихкод + Enter), у одежды — с выбором размера и цвета.
/// </summary>
public sealed class ExchangeWindow : Window
{
    private static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");

    private sealed class ReturnRow
    {
        public required ExchangeReturnLine Line { get; init; }
        public double Qty { get; set; }
        public decimal Sum => Math.Round(Line.UnitRefund * (decimal)Qty, 2);
    }

    private sealed class NewRow
    {
        public required string ProductId { get; init; }
        public string? VariantId { get; init; }
        public required string Title { get; init; }
        public decimal UnitPrice { get; init; }
        public double Qty { get; set; } = 1;
        public double MaxQty { get; init; } = double.MaxValue;
        public decimal Sum => Math.Round(UnitPrice * (decimal)Qty, 2);
    }

    private readonly string _saleId;
    private readonly string? _receiptNumber;
    private readonly DateTime? _saleDate;
    private readonly string? _reason;
    private readonly List<ReturnRow> _returnRows;
    private readonly List<NewRow> _newRows = new();
    private readonly StackPanel _returnPanel = new() { Spacing = 6 };
    private readonly StackPanel _newPanel = new() { Spacing = 6 };
    private readonly WrapPanel _results = new() { Orientation = Orientation.Horizontal };
    private readonly TextBox _search;
    private readonly TextBlock _returnedText = new ThemedText("NurFontBody") { };
    private readonly TextBlock _newText = new ThemedText("NurFontBody") { };
    private readonly TextBlock _resultText = new ThemedText("NurFontTitle") { FontWeight = FontWeight.Bold, TextWrapping = TextWrapping.Wrap };
    private readonly WrapPanel _methods = new() { Orientation = Orientation.Horizontal };
    private readonly TextBlock _error = new ThemedText("NurFontSmall") { TextWrapping = TextWrapping.Wrap };
    private readonly Button _go;
    private string _method = "cash";

    /// <summary>2026-10-15, ревью: обмен уже отправлен — повторное нажатие (кнопку могло снова включить UpdateTotals) не шлёт второй.</summary>
    private bool _running;
    // 2026-10-22 (модалки, пакет 1): оболочка окна — на время проведения обмена занята (IsBusy): подвал и ✕ выключены,
    // Enter/Esc ничего не нажимают, Alt+F4 не закрывает.
    private ModalShell? _shell;
    private bool _closingWithResult;

    /// <summary>2026-11-03 (аудит №3, Д3-01): окно закрыто (кассир закрыл его, не дождавшись медленного сервера) — итог обмена показываем отдельным сообщением.</summary>
    private bool _windowClosed;

    /// <summary>2026-10-15, ревью: ключ идемпотентности обмена живёт до ответа сервера (как в PayDebtDialog): после таймаута
    /// повтор ТОГО ЖЕ обмена (тот же чек, те же строки, товары и способ оплаты) уходит с тем же ключом, а не новым на каждый
    /// клик. Новый — после успеха, отказа по существу (4xx) или если состав обмена изменился. Static — переживает и
    /// повторное открытие окна.
    /// 2026-10-16, ревью: общий PendingIdempotencyKey; ключ живёт не дольше 10 минут.</summary>
    private static readonly PendingIdempotencyKey PendingExchange = new(TimeSpan.FromMinutes(10));

    /// <summary>2026-10-16, ревью: обмен, ответ на который не дошёл (таймаут, обрыв, 5xx/408/429): чек и сколько по
    /// отправленным строкам было к возврату перед отправкой. Ключ обмена сервер пока не проверяет (см.
    /// SalesApiService.PosExchangeAsync) — повтор провёл бы второй обмен, поэтому перед следующим обменом по этому чеку
    /// касса перечитывает чек (VerifyUnknownExchangeAsync). Static — переживает закрытие окна.</summary>
    private sealed record UnknownExchange(string SaleId, IReadOnlyDictionary<string, double> RefundableBefore);
    private static UnknownExchange? _unknownExchange;

    /// <summary>2026-10-16, ревью: по чеку видно, что обмен без ответа уже прошёл, — в этом окне больше не отправляем.</summary>
    private bool _appliedWithoutAnswer;

    /// <summary>2026-10-16, ревью: был обмен без ответа сервера — окно «Возврат» перечитывает чек.</summary>
    public bool SaleMayHaveChanged { get; private set; }

    public ExchangeOutcome? Outcome { get; private set; }

    public ExchangeWindow(string saleId, string? receiptNumber, DateTime? saleDate, IReadOnlyList<ExchangeReturnLine> lines, string? reason = null)
    {
        _saleId = saleId;
        _receiptNumber = receiptNumber;
        _saleDate = saleDate;
        _reason = reason;
        _returnRows = lines.Select(l => new ReturnRow { Line = l, Qty = l.MaxQuantity }).ToList();

        Title = T("Обмен товара", "Товарды алмаштыруу", "Exchange", "Ürün değişimi", "Mahsulotni almashtirish");
        // 2026-10-17, редизайн (этап 3): общая оболочка модалок ModalShell — карточка 640 (окно 672 с полями под
        // тень, было 780 с рамкой Windows), заголовок и номер чека в шапке, ✕ = Esc (закрыть без обмена),
        // «Отмена» и «Провести обмен» внизу справа; шапка и кнопки на месте, шаги прокручиваются. Высота окна
        // прежняя 860 (подгонка под экран — FitToKassaScreen), карточка не выше 85 % экрана.
        Width = 672;
        Height = 860;
        MinWidth = 360;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SystemDecorations = SystemDecorations.None;
        Use(this, BackgroundProperty, "DialogWindowBackground");
        Use(this, TransparencyLevelHintProperty, "DialogTransparencyHint");
        // 2026-10-22 (модалки, пакет 1): Esc — кнопка «Отмена» (IsCancel), как ✕; своя обработка Esc убрана, чтобы не закрывать дважды.
        // 2026-10-17, ревью этапа 3: пока обмен отправляется/печатается, Esc, «Отмена» и ✕ окно не закрывают — иначе
        // сервер проведёт обмен, а кассир не увидит «получить/выдать N сом» и окно возврата не перечитает чек.
        Closing += (_, e) =>
        {
            if (_running && !_closingWithResult && e.CloseReason == WindowCloseReason.WindowClosing)
                e.Cancel = true;
        };
        Closed += (_, _) => _windowClosed = true;

        _search = UiKit.Input(this, T("Название или штрихкод (можно сканером)", "Аталышы же штрихкоду (сканер менен болот)", "Name or barcode (scanner works too)",
            "Ad veya barkod (tarayıcı da olur)", "Nomi yoki shtrix-kodi (skaner bilan ham bo'ladi)"));

        var root = new StackPanel { Spacing = 14 };
        var number = string.IsNullOrWhiteSpace(receiptNumber) ? "" : receiptNumber!.Trim().TrimStart('№');
        var sub = T($"Чек №{number}", $"Чек №{number}", $"Receipt No. {number}", $"Fiş No. {number}", $"Chek №{number}")
                  + (saleDate is { } d && d > DateTime.MinValue
                      ? T($" от {d:dd.MM.yyyy}", $" {d:dd.MM.yyyy}", $" of {d:dd.MM.yyyy}", $", {d:dd.MM.yyyy}", $" {d:dd.MM.yyyy}") : "");

        // 1. Что возвращают
        root.Children.Add(Section(1, T("Покупатель возвращает", "Сатып алуучу кайтарат", "The customer returns", "Müşteri iade ediyor", "Xaridor qaytaradi"), _returnPanel));

        // 2. Что берут взамен
        _search.KeyDown += async (_, e) =>
        {
            if (e.Key != Key.Enter)
                return;
            e.Handled = true;
            await AddByTextAsync().ConfigureAwait(true);
        };
        _search.TextChanged += (_, _) => RenderResults();
        root.Children.Add(Section(2, T("Берёт взамен", "Ордуна алат", "Takes instead", "Yerine alıyor", "O'rniga oladi"), _search, _results, _newPanel));

        // 3. Расчёт
        Use(_returnedText, TextBlock.ForegroundProperty, "BrushText");
        Use(_newText, TextBlock.ForegroundProperty, "BrushText");
        root.Children.Add(Section(3, T("Расчёт", "Эсеп", "Settlement", "Hesap", "Hisob-kitob"), _returnedText, _newText, _resultText, _methods));

        Use(_error, TextBlock.ForegroundProperty, "BrushDanger");
        root.Children.Add(_error);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = UiKit.Ghost(this, T("Отмена", "Жокко чыгаруу", "Cancel", "İptal", "Bekor qilish"), isCancel: true);
        cancel.Click += (_, _) => Close(false);
        _go = UiKit.Primary(this, T("Провести обмен", "Алмаштырууну жүргүзүү", "Complete exchange", "Değişimi tamamla", "Almashtirishni o'tkazish"));
        _go.MinWidth = 220;
        _go.Click += async (_, _) => await RunAsync().ConfigureAwait(true);
        buttons.Children.Add(cancel);
        buttons.Children.Add(_go);
        // Шапка, низ с кнопками и прокрутка шагов — у ModalShell (стили — PosDialogStyles.axaml).
        var shell = new ModalShell { Margin = new Thickness(16), Title = Title, Subtitle = sub, Footer = buttons, Content = root };
        _shell = shell;
        Content = shell;

        // Телефон: поля поуже.
        NarrowLayout.Attach(this, 560, narrow =>
        {
            shell.Margin = narrow ? new Thickness(6) : new Thickness(16);
            shell.Padding = narrow ? new Thickness(12, 12) : new Thickness(24, 18);
        });

        RenderReturns();
        RenderNew();
        Opened += (_, _) => _search.Focus();
    }

    private static string T(string ru, string ky, string en, string tr, string uz) => Tr.T(ru, ky, en, tr, uz);

    private static string Money(decimal v) => v.ToString("N2", Ru) + T(" сом", " сом", " som", " som", " so'm");

    private decimal ReturnedTotal => _returnRows.Sum(r => r.Sum);
    private decimal NewTotal => _newRows.Sum(r => r.Sum);

    // ── Возвращаемые позиции ───────────────────────────────────────────────────────────

    private void RenderReturns()
    {
        _returnPanel.Children.Clear();
        foreach (var row in _returnRows)
        {
            var whole = Math.Abs(row.Line.MaxQuantity - Math.Round(row.Line.MaxQuantity)) < 1e-6;
            _returnPanel.Children.Add(LineRow(row.Line.Title, row.Qty, row.Sum,
                whole && row.Line.MaxQuantity > 1 ? delta =>
                {
                    row.Qty = Math.Clamp(row.Qty + delta, 0, row.Line.MaxQuantity);
                    RenderReturns();
                } : null,
                null));
        }
        UpdateTotals();
    }

    // ── Новый товар ────────────────────────────────────────────────────────────────────

    private List<CatalogProductTileVm> Find(string text)
    {
        try
        {
            return CatalogCacheService.Products
                .Where(p => !string.IsNullOrWhiteSpace(p.Title) && SearchMatch.Matches(text, p.Title, p.Barcode, p.Article)) // 2026-10-29: единый поиск
                .OrderBy(p => p.Title).Take(8).ToList();
        }
        catch
        {
            return new List<CatalogProductTileVm>();
        }
    }

    /// <summary>2026-10-06, владелец: «касса не видит товары на складе — при сканере говорит нет». Раньше здесь был
    /// свой поиск только по основному штрихкоду; теперь — тот же, что у основного скана кассы (база кассы: доп.
    /// штрихкоды, EAN-13/UPC-A с ведущим нулём и без, артикул).</summary>
    private static CatalogProductTileVm? FindByBarcode(string code)
    {
        try
        {
            var repo = LocalProductRepository.Instance;
            return repo.TryGetTileByBarcode(code) ?? repo.TryGetTileBySku(code);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Обмен: поиск штрихкода {code} не удался ({ex.Message}).", "WARNING");
            return null;
        }
    }

    private void RenderResults()
    {
        _results.Children.Clear();
        var text = _search.Text?.Trim() ?? "";
        if (text.Length < 2)
            return;
        foreach (var p in Find(text))
        {
            var b = UiKit.Chip(this, p.Title, false);
            b.Margin = new Thickness(0, 0, 8, 8);
            b.Click += async (_, _) => await PickAsync(p).ConfigureAwait(true);
            _results.Children.Add(b);
        }
    }

    /// <summary>Enter в поле поиска: штрихкод (сканер) — сразу этот товар; иначе — единственный найденный по названию.</summary>
    private async Task AddByTextAsync()
    {
        var text = _search.Text?.Trim() ?? "";
        if (text.Length == 0)
            return;
        // Этикетка размера — сразу этот размер, без окна выбора.
        if (VariantBarcodeIndex.Find(text) is { } hit
            && CatalogCacheService.Products.ToList().FirstOrDefault(p => string.Equals(p.Id, hit.ProductId, StringComparison.OrdinalIgnoreCase)) is { } sized
            && hit.Variant.Id is { } hitVariantId)
        {
            var label = string.Join(", ", new[] { hit.Variant.Size, hit.Variant.Color }.Where(x => !string.IsNullOrWhiteSpace(x)));
            AddNew(new NewRow
            {
                ProductId = sized.Id, VariantId = hitVariantId, Title = sized.Title + (label.Length > 0 ? " — " + label : ""),
                UnitPrice = hit.Variant.Price is > 0 ? (decimal)hit.Variant.Price.Value : (decimal)LocalCartService.ParsePrice(sized.PriceLine),
                MaxQty = hit.Variant.Quantity > 0 ? hit.Variant.Quantity : double.MaxValue,
            });
            _search.Text = "";
            _results.Children.Clear();
            _error.Text = "";
            return;
        }
        var product = FindByBarcode(text);
        if (product is null)
        {
            var byName = Find(text);
            if (byName.Count == 1)
                product = byName[0];
        }
        if (product is null)
        {
            _error.Text = T($"Товар «{text}» не найден в каталоге кассы.", $"«{text}» товары кассанын каталогунан табылган жок.", $"Product “{text}” was not found in the till catalog.",
                $"«{text}» ürünü kasa kataloğunda bulunamadı.", $"«{text}» mahsuloti kassa katalogida topilmadi.");
            return;
        }
        await PickAsync(product).ConfigureAwait(true);
    }

    private async Task PickAsync(CatalogProductTileVm p)
    {
        _error.Text = "";
        var basePrice = (decimal)LocalCartService.ParsePrice(p.PriceLine);
        var variants = await ProductVariantCache.GetAsync(p.Id, TimeSpan.FromSeconds(4)).ConfigureAwait(true);
        if (variants is { Count: > 0 } && variants.Any(v => v.IsActive))
        {
            var picker = new VariantPickerWindow(p, variants, T("Выбрать", "Тандоо", "Choose", "Seç", "Tanlash"));
            await picker.ShowDialog(this).ConfigureAwait(true);
            if (picker.Result is not { Id: { } variantId } chosen)
                return;
            var label = string.Join(", ", new[] { chosen.Size, chosen.Color }.Where(x => !string.IsNullOrWhiteSpace(x)));
            AddNew(new NewRow
            {
                ProductId = p.Id, VariantId = variantId, Title = p.Title + (label.Length > 0 ? " — " + label : ""),
                UnitPrice = chosen.Price is > 0 ? (decimal)chosen.Price.Value : basePrice, Qty = Math.Max(1, picker.Quantity),
                MaxQty = chosen.Quantity > 0 ? chosen.Quantity : double.MaxValue,
            });
        }
        else
        {
            AddNew(new NewRow { ProductId = p.Id, Title = p.Title, UnitPrice = basePrice });
        }
        _search.Text = "";
        _results.Children.Clear();
        _search.Focus();
    }

    private void AddNew(NewRow row)
    {
        var same = _newRows.FirstOrDefault(r => r.ProductId == row.ProductId && r.VariantId == row.VariantId);
        if (same != null)
            same.Qty += row.Qty;
        else
            _newRows.Add(row);
        RenderNew();
    }

    private void RenderNew()
    {
        _newPanel.Children.Clear();
        if (_newRows.Count == 0)
            _newPanel.Children.Add(Small(T("Найдите товар по названию или отсканируйте его штрихкод.", "Товарды аты боюнча табыңыз же штрихкодун сканерлеңиз.",
                "Find a product by name or scan its barcode.", "Ürünü adıyla bulun veya barkodunu tarayın.", "Mahsulotni nomi bo'yicha toping yoki shtrix-kodini skanerlang.")));
        foreach (var row in _newRows.ToList())
        {
            _newPanel.Children.Add(LineRow(row.Title, row.Qty, row.Sum,
                delta =>
                {
                    row.Qty = Math.Clamp(row.Qty + delta, 1, Math.Max(1, row.MaxQty));
                    RenderNew();
                },
                () =>
                {
                    _newRows.Remove(row);
                    RenderNew();
                }));
        }
        UpdateTotals();
    }

    // ── Итог ───────────────────────────────────────────────────────────────────────────

    private decimal Difference => NewTotal - ReturnedTotal;

    private void UpdateTotals()
    {
        _returnedText.Text = T("Возвращают на: ", "Кайтарылат: ", "Returned: ", "İade: ", "Qaytariladi: ") + Money(ReturnedTotal);
        _newText.Text = T("Новый товар на: ", "Жаңы товар: ", "New items: ", "Yeni ürünler: ", "Yangi mahsulot: ") + Money(NewTotal);
        var diff = Difference;
        _methods.Children.Clear();
        if (diff > 0.004m)
        {
            _resultText.Text = T("Доплатить: ", "Кошумча төлөө: ", "Customer pays: ", "Müşteri öder: ", "Qo'shimcha to'lov: ") + Money(diff);
            Use(_resultText, TextBlock.ForegroundProperty, "BrushCatalogPrice");
            foreach (var (code, text) in new[]
                     {
                         ("cash", T("Наличными", "Накталай", "Cash", "Nakit", "Naqd")),
                         ("transfer", T("Переводом (QR, карта)", "Которуу (QR, карта)", "Transfer (QR, card)", "Havale (QR, kart)", "O'tkazma (QR, karta)")),
                     })
            {
                var chip = UiKit.Chip(this, text, _method == code);
                chip.Margin = new Thickness(0, 6, 8, 0);
                chip.Click += (_, _) => { _method = code; UpdateTotals(); };
                _methods.Children.Add(chip);
            }
        }
        else if (diff < -0.004m)
        {
            _resultText.Text = T("Вернуть покупателю: ", "Сатып алуучуга кайтаруу: ", "Give back to the customer: ", "Müşteriye iade: ", "Xaridorga qaytarish: ") + Money(-diff)
                               + T(" наличными", " накталай", " in cash", " nakit", " naqd");
            Use(_resultText, TextBlock.ForegroundProperty, "BrushWarning");
        }
        else
        {
            _resultText.Text = T("Без доплаты", "Кошумча төлөмсүз", "No difference to pay", "Fark yok", "Qo'shimcha to'lovsiz");
            Use(_resultText, TextBlock.ForegroundProperty, "BrushSuccess");
        }
        if (_go != null)
            _go.IsEnabled = _returnRows.Any(r => r.Qty > 0) && _newRows.Count > 0;
    }

    // ── Проведение ─────────────────────────────────────────────────────────────────────

    private async Task RunAsync()
    {
        if (_running || _appliedWithoutAnswer)
            return;
        // 2026-11-03 (аудит №3, Д3-01): обмен/возврат по этому чеку уже отправлен и ждёт медленный сервер — второй не отправляем.
        if (SlowMoneyCall.IsActive("exchange|" + _saleId) || SlowMoneyCall.IsActive("return|" + _saleId))
        {
            _error.Text = SlowMoneyCall.StillRunningText;
            return;
        }
        _error.Text = "";
        var returns = _returnRows.Where(r => r.Qty > 0).ToList();
        if (returns.Count == 0 || _newRows.Count == 0)
        {
            _error.Text = T("Отметьте, что возвращают, и добавьте товар взамен.", "Эмне кайтарыларын белгилеп, ордуна товар кошуңуз.", "Mark what is returned and add the replacement.",
                "İade edileni işaretleyin ve yerine ürün ekleyin.", "Nima qaytarilishini belgilang va o'rniga mahsulot qo'shing.");
            return;
        }
        if (App.SalesApi is not IPosExchangeApi api)
        {
            _error.Text = T("Обмен в этой версии недоступен.", "Бул версияда алмаштыруу жок.", "Exchange is not available in this version.", "Bu sürümde değişim yok.", "Bu versiyada almashtirish yo'q.");
            return;
        }

        var estimate = Difference;
        var method = estimate > 0.004m ? _method : "cash";
        var signature = _saleId + "|" + method
            + "|" + string.Join(";", returns.Select(r => r.Line.LineId + ":" + r.Qty.ToString("0.###", CultureInfo.InvariantCulture)).OrderBy(x => x, StringComparer.Ordinal))
            + "|" + string.Join(";", _newRows.Select(n => n.ProductId + "/" + n.VariantId + ":" + n.Qty.ToString("0.###", CultureInfo.InvariantCulture)).OrderBy(x => x, StringComparer.Ordinal));
        _running = true;
        _go.IsEnabled = false;
        if (_shell != null)
            _shell.IsBusy = true; // 2026-10-22 (модалки, пакет 1): второй клик/Enter/Esc во время обмена ничего не делают
        // 2026-10-16, ревью: прошлый обмен по этому чеку остался без ответа — сначала проверяем по чеку, не провёл ли его
        // сервер; прошёл или проверить не удалось — второй раз не отправляем.
        if (!await VerifyUnknownExchangeAsync(beforeRetry: true).ConfigureAwait(true))
        {
            _running = false;
            if (_shell != null)
                _shell.IsBusy = false;
            _go.IsEnabled = !_appliedWithoutAnswer;
            return;
        }
        // 2026-11-01 (аудит «10 из 10», К-05): те же защиты, что у возврата — часть позиций могли уже вернуть на другой кассе или на сайте
        // (пока окно было открыто): количество к возврату сверяем с чеком до отправки, а не ждём отказа сервера.
        if (await StaleReturnLinesAsync(returns).ConfigureAwait(true) is { } staleText)
        {
            _error.Text = staleText;
            SaleMayHaveChanged = true;
            _running = false;
            if (_shell != null)
                _shell.IsBusy = false;
            _go.IsEnabled = !_appliedWithoutAnswer;
            return;
        }
        var exchangeKey = PendingExchange.Get(signature);
        var client = App.GetRequiredService<NurMarketApiClient>();
        var shiftId = NurMarketKassa.PosApp.ActiveShiftId;
        try
        {
            // Остаток смены до обмена — чтобы поймать известную ошибку сервера (см. ExchangeCashCorrections).
            var before = await ExchangeCashCorrections.ReadExpectedCashAsync(client, shiftId).ConfigureAwait(true);
            // 2026-11-03 (аудит №3, Д3-01/С-08): окно ждёт сервер не дольше 8 с; запрос НЕ отменяется и не задваивается (тот же ключ), ответ дожидается и обрабатывается ниже.
            // Через 8 с окно можно закрыть («обмен отправлен»); итог тогда покажет отдельное сообщение, а окно возврата перечитает чек.
            var res = await SlowMoneyCall.RunAsync("pos/exchange", "exchange|" + _saleId, t => api.PosExchangeAsync(_saleId,
                returns.Select(r => (r.Line.LineId, r.Qty)).ToList(),
                _newRows.Select(n => (n.ProductId, n.VariantId, n.Qty)).ToList(),
                method,
                t,
                exchangeKey), () =>
                {
                    SaleMayHaveChanged = true;
                    _error.Text = SlowMoneyCall.PendingText;
                    _running = false;
                    if (_shell != null)
                        _shell.IsBusy = false;
                }).ConfigureAwait(true);
            PendingExchange.OnSuccess();

            string? Str(string name) => res.ValueKind == JsonValueKind.Object && res.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.String or JsonValueKind.Number ? v.ToString() : null;
            // 2026-11-01 (контрольный аудит, К2-05): «-2,00» не должно стать −200 — общий культурно-независимый разбор денег.
            decimal Dec(string name, decimal fallback) => ServerRefundFigures.ParseMoney(Str(name)) ?? fallback;
            // 2026-10-15, ревью: сервер не прислал id обмена — берём ключ идемпотентности, а не новый Guid: он тот же
            // при повторе, и сверка наличных (ExchangeCashCorrections) и журнал смены не задвоят один обмен.
            // 2026-10-16, ревью: и у двух настоящих обменов ключ не общий — после успеха он забыт, а повторно уходит только
            // для той же операции без ответа, когда по чеку видно, что она не прошла (VerifyUnknownExchangeAsync).
            var exchangeId = Str("exchange") ?? exchangeKey;
            var returned = Dec("returned_amount", ReturnedTotal);
            var newAmount = Dec("new_amount", NewTotal);
            var difference = Dec("difference", newAmount - returned);
            // 2026-11-01 (К-05): чек со скидкой на весь чек — сервер мог засчитать возвращённое по полной цене строк. Положено — расчёт кассы
            // (доля скидки в UnitRefund); превышение — в журнал и «Некорректные чеки», кассиру — предупреждение.
            string? warning = null;
            var ours = ReturnedTotal;
            var tolerance = 0.01m + 0.005m * (decimal)returns.Sum(r => r.Qty);
            decimal? correctedDifference = null;
            if (returned > ours + tolerance)
            {
                warning = ReportServerOverCredit(returned, ours);
                // К2-03: сервер засчитал лишнее — кассир выдаёт/берёт разницу по расчёту кассы (новый товар − положенное за возвращённое), а не цифру сервера.
                correctedDifference = newAmount - ours;
            }
            Outcome = new ExchangeOutcome(exchangeId, Str("new_sale"), Str("new_sale_number"), returned, newAmount, difference, method, warning, correctedDifference);
            PosLogger.Log($"Обмен по продаже {_saleId}: вернули {returned:0.00}, выдали {newAmount:0.00}, разница {difference:0.00} ({method}), новый чек №{Str("new_sale_number")}, документ {exchangeId}.", "SALES");

            // Наличные, реально прошедшие через ящик: доплата наличными или сдача.
            var cashDelta = difference > 0 ? (method == "cash" ? difference : 0m) : difference;
            _ = Task.Run(() => ExchangeCashCorrections.CheckAsync(client, shiftId, before, cashDelta, returned, exchangeId));
            // К2-03: наличные по расчёту кассы отличаются от записанных сервером — поправка ящика на разницу (один раз на обмен), «Касса:» и X/Z сходятся.
            var payDifference = correctedDifference ?? difference;
            if (correctedDifference is { } fixedDiff)
            {
                var realCash = fixedDiff > 0 ? (method == "cash" ? fixedDiff : 0m) : fixedDiff;
                ExchangeCashCorrections.RecordAdjustment(shiftId, "exchange-overcredit:" + exchangeId, realCash - cashDelta, "Обмен (скидка на весь чек)");
            }

            // В журнал смены — как возврат (сервер тоже считает его возвратом), чтобы отчёты кассы сходились с сервером.
            // 2026-11-01 (К-05): с разбивкой для окна закрытия смены — из ящика ушла только сдача (разница), а не вся сумма возвращённого;
            // раньше заметка «exchange» без cash= считалась «наличными из ящика» на всю сумму.
            var drawerOut = payDifference < 0 ? -payDifference : 0m;
            // 2026-11-02 (аудит №2, К3-02): «засчитано за возвращённое» — одна цифра на экране, в журнале смены и на бумаге: при превышении сервера это расчёт кассы (ours).
            var shownReturned = correctedDifference is null ? returned : ours;
            ShiftEventsStore.Record(ShiftEventsStore.KindReturn, shiftId, ShiftEventsStore.OperationKey(exchangeId), (double)shownReturned,
                $"cash={SaleReturnLedger.Inv(drawerOut)};noncash=0.00;debt=0.00;exchange=1");
            // 2026-11-01 (К-05): обмен — в журнал возвратов чека, иначе следующий возврат по этому чеку считал бы остаток по устаревшим данным.
            RecordExchangeInLedger(returns, Math.Min(returned, Math.Max(ours, 0m)), drawerOut, returned, Str("return"));
            SaleDetailCache.Forget(_saleId);
            foreach (var n in _newRows.Where(n => n.VariantId != null))
                ProductVariantCache.Adjust(n.ProductId, n.VariantId!, -n.Qty);
            PosDataEvents.RaiseSalesChanged();

            var returnedLines = returns.Select(r => (r.Line.Title, r.Qty, r.Line.UnitRefund, r.Sum)).ToList();
            var issuedLines = _newRows.Select(n => (n.Title, n.Qty, n.UnitPrice, n.Sum)).ToList();
            var cashier = NurMarketKassa.PosApp.CurrentUserDisplayName;
            // К3-02: чек обмена — ТЕ ЖЕ суммы, что кассир видит и выдаёт (payDifference, засчитано ours), а цифра сервера — отдельной строкой в примечании, а не в «к выдаче».
            var printDifference = payDifference;
            var printReason = correctedDifference is null
                ? _reason
                : ((string.IsNullOrWhiteSpace(_reason) ? "" : _reason + "; ")
                   + T($"сервер засчитал {Money(returned)}, по скидке на весь чек положено {Money(ours)}",
                       $"сервер {Money(returned)} деп эсептеди, бүт чекке арзандатуу боюнча туурасы {Money(ours)}",
                       $"the server credited {Money(returned)}, by the whole-receipt discount {Money(ours)} is due",
                       $"sunucu {Money(returned)} saydı, tüm fiş indirimine göre {Money(ours)} olmalı",
                       $"server {Money(returned)} deb hisobladi, butun chek chegirmasi bo'yicha {Money(ours)} to'g'ri"));
            var printError = await Task.Run(() => OperationReceiptPrinter.PrintExchange(_receiptNumber, _saleDate, Outcome.NewSaleNumber,
                returnedLines, issuedLines, shownReturned, newAmount, printDifference, method, printReason, cashier)).ConfigureAwait(true);
            if (printError is not null)
                PosMessageBox.Show(this, printError, Title ?? "", MessageBoxButton.OK, MessageBoxImage.Warning);
            _closingWithResult = true;
            if (!_windowClosed)
                Close(true);
            else
            {
                // 2026-11-03 (Д3-01): ответ пришёл после того, как окно закрыли — окно возврата уже не ждёт итог, говорим кассиру сами.
                PosMessageBox.Show(null, T("Обмен оформлен (сервер ответил позже).", "Алмаштыруу таризделди (сервер кийинчерээк жооп берди).", "Exchange completed (the server answered later).",
                        "Değişim tamamlandı (sunucu daha geç yanıt verdi).", "Almashtirish rasmiylashtirildi (server keyinroq javob berdi).")
                    + (string.IsNullOrWhiteSpace(Outcome.NewSaleNumber) ? "" : T($"\nНовый чек №{Outcome.NewSaleNumber}.", $"\nЖаңы чек №{Outcome.NewSaleNumber}.", $"\nNew receipt No. {Outcome.NewSaleNumber}.",
                        $"\nYeni fiş No. {Outcome.NewSaleNumber}.", $"\nYangi chek №{Outcome.NewSaleNumber}."))
                    + "\n" + (payDifference > 0.004m
                        ? T($"Получить с покупателя: {Money(payDifference)}.", $"Сатып алуучудан алуу: {Money(payDifference)}.", $"Take from the customer: {Money(payDifference)}.",
                            $"Müşteriden alınacak: {Money(payDifference)}.", $"Xaridordan olish: {Money(payDifference)}.")
                        : payDifference < -0.004m
                            ? T($"Выдать покупателю: {Money(-payDifference)} наличными.", $"Сатып алуучуга берүү: {Money(-payDifference)} накталай.", $"Give the customer: {Money(-payDifference)} in cash.",
                                $"Müşteriye verilecek: {Money(-payDifference)} nakit.", $"Xaridorga berish: {Money(-payDifference)} naqd.")
                            : T("Без доплаты.", "Кошумча төлөмсүз.", "No difference to pay.", "Fark yok.", "Qo'shimcha to'lovsiz.")),
                    Title ?? "", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }
        catch (ApiException ex)
        {
            // 2026-11-01 (К-05): «возврат больше положенного» — понятный текст (как в окне возврата), ключ забыт (PendingIdempotencyKey), чек перечитается.
            _error.Text = T("Обмен не проведён: ", "Алмаштыруу жүргүзүлгөн жок: ", "Exchange failed: ", "Değişim yapılamadı: ", "Almashtirish o'tkazilmadi: ") + (ReturnSaleDialog.RefundExceedsText(ex) ?? ServerOutageMonitor.FriendlyError(ex, showServerText: true)); // 2026-12-07 (аудит 07.12, п. 10)
            if (RefundAmountMath.TryParseExceeds(ex, out _))
                SaleMayHaveChanged = true;
            if (_windowClosed) // 2026-11-03 (Д3-01): окно уже закрыли, пока сервер медлил — отказ показываем сообщением
                PosMessageBox.Show(null, _error.Text ?? "", Title ?? "", MessageBoxButton.OK, MessageBoxImage.Error);
            PosLogger.Log($"Обмен по продаже {_saleId} не проведён: {ex.StatusCode} {ex.Message}", "WARNING");
            // 2026-10-16, ревью: 4xx (кроме 408/429) — ключ забыт; иначе исход неизвестен — сразу сверяем по чеку.
            if (PendingExchange.OnError(ex))
                await RememberUnknownExchangeAsync(returns).ConfigureAwait(true);
            _go.IsEnabled = !_appliedWithoutAnswer;
        }
        catch (Exception ex)
        {
            _error.Text = T("Обмен не проведён (нет связи с сервером?): ", "Алмаштыруу жүргүзүлгөн жок (сервер менен байланыш жокпу?): ", "Exchange failed (no connection?): ",
                "Değişim yapılamadı (bağlantı yok mu?): ", "Almashtirish o'tkazilmadi (server bilan aloqa yo'qmi?): ")
                + T("подробности в журнале кассы.", "чоо-жайы касса журналында.", "details are in the till log.", "ayrıntılar kasa günlüğünde.", "tafsilotlar kassa jurnalida."); // 2026-11-02 (К2-24): без сырого ex.Message
            if (_windowClosed) // 2026-11-03 (Д3-01): окно уже закрыли, пока сервер медлил — ошибку показываем сообщением
                PosMessageBox.Show(null, _error.Text ?? "", Title ?? "", MessageBoxButton.OK, MessageBoxImage.Warning);
            PosLogger.Log($"Обмен по продаже {_saleId} не проведён: {ex}", "WARNING");
            // 2026-10-16, ревью: таймаут/обрыв — исход неизвестен, сразу сверяем по чеку.
            if (PendingExchange.OnError(ex))
                await RememberUnknownExchangeAsync(returns).ConfigureAwait(true);
            _go.IsEnabled = !_appliedWithoutAnswer;
        }
        finally
        {
            _running = false;
            if (_shell != null)
                _shell.IsBusy = false;
        }
    }

    /// <summary>2026-10-16, ревью: обмен остался без ответа — запоминаем, что было к возврату по его строкам, и сразу
    /// сверяем по чеку (не прошёл — запись остаётся: перед повтором чек перечитается ещё раз, сервер мог не успеть).</summary>
    private async Task RememberUnknownExchangeAsync(IReadOnlyList<ReturnRow> returns)
    {
        _unknownExchange = new UnknownExchange(_saleId, returns
            .DistinctBy(r => r.Line.LineId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(r => r.Line.LineId, r => r.Line.MaxQuantity, StringComparer.OrdinalIgnoreCase));
        SaleMayHaveChanged = true;
        await VerifyUnknownExchangeAsync(beforeRetry: false).ConfigureAwait(true);
    }

    /// <summary>2026-11-01 (К-05): запись обмена в журнал возвратов кассы (SaleReturnLedger) — только если касса этот чек знает.</summary>
    private void RecordExchangeInLedger(IReadOnlyList<ReturnRow> returns, decimal amount, decimal cashOut, decimal serverAmount, string? serverDocId)
    {
        try
        {
            if (SaleReturnLedger.Get(_saleId) is not { Total: > 0m })
                return;
            SaleReturnLedger.AddRefund(_saleId, new SaleLedgerRefund
            {
                At = DateTimeOffset.Now,
                Amount = amount,
                Cash = cashOut,
                NonCash = 0m,
                DebtReduced = 0m,
                ServerAmount = serverAmount,
                ServerDocId = serverDocId,
                Source = SaleLedgerRefund.SourceExchange, // 2026-11-13: сверка возвратов с сервером обмен не трогает (CustomerReturnReconciler)
                Whole = false,
                Lines = returns.Select(r => new SaleLedgerLine { LineId = r.Line.LineId, Name = r.Line.Title, Quantity = r.Qty, Total = r.Sum }).ToList(),
            });
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Обмен по продаже {_saleId}: в журнал возвратов чека не записан: {ex.Message}", "WARNING");
        }
    }

    /// <summary>2026-11-01 (К-05): сервер засчитал возвращённое на <paramref name="server"/>, по чеку (со скидкой на весь чек) положено <paramref name="ours"/> —
    /// журнал, «Некорректные чеки» (как у возврата, ReturnSaleDialog.ResolveRefundAsync) и текст для кассира.</summary>
    private string ReportServerOverCredit(decimal server, decimal ours)
    {
        // 2026-12-05: без номера — «без номера · дата», не серверный код продажи (он остаётся в строке журнала ниже)
        var number = NurMarketKassa.Services.StaffNames.Clean(_receiptNumber)?.TrimStart('№') ?? NurMarketKassa.Services.ReadableNames.NoNumber(_saleDate);
        PosLogger.Log($"Обмен по чеку {number} ({_saleId}): сервер засчитал возвращённое на {server:0.00} — больше, чем положено ({ours:0.00}; скидка на весь чек не учтена сервером).", "WARNING");
        try
        {
            IrregularReceiptsStore.Append(new IrregularReceiptEntry
            {
                Tag = IrregularReceiptEntry.ReturnOverpaid,
                CashierName = NurMarketKassa.PosApp.CurrentUserDisplayName,
                Note = T(
                    $"Обмен по чеку {number}: сервер засчитал возвращённое на {Money(server)}, положено {Money(ours)}.",
                    $"{number} чеги боюнча алмаштыруу: сервер кайтарылганды {Money(server)} деп эсептеди, туурасы {Money(ours)}.",
                    $"Exchange for receipt {number}: the server credited {Money(server)} for the returned items, due {Money(ours)}.",
                    $"{number} fişi değişimi: sunucu iade edilenleri {Money(server)} saydı, olması gereken {Money(ours)}.",
                    $"{number} chek bo'yicha almashtirish: server qaytarilganni {Money(server)} deb hisobladi, to'g'risi {Money(ours)}."),
                Total = (double)(server - ours),
                CartJson = "{}",
            });
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Некорректный обмен не записан в журнал: {ex.Message}", "WARNING");
        }
        return T(
            $"Внимание: сервер засчитал возвращённый товар на {Money(server)}, а по чеку со скидкой на весь чек положено {Money(ours)}. Разница {Money(server - ours)} записана в «Некорректные чеки» — решение о доплате покупателя принимает владелец.",
            $"Көңүл буруңуз: сервер кайтарылган товарды {Money(server)} деп эсептеди, ал эми бүт чекке арзандатуу менен чек боюнча {Money(ours)} туура. {Money(server - ours)} айырмасы «Туура эмес чектерге» жазылды — сатып алуучудан кошумча алуу чечимин ээси кабыл алат.",
            $"Warning: the server credited {Money(server)} for the returned items, but for a receipt with a whole-receipt discount {Money(ours)} is due. The difference of {Money(server - ours)} is recorded in “Irregular receipts” — the owner decides on any extra payment from the customer.",
            $"Dikkat: sunucu iade edilen ürünü {Money(server)} saydı, oysa tüm fişte indirimli fişe göre {Money(ours)} olmalı. {Money(server - ours)} tutarındaki fark «Düzensiz fişler»e yazıldı — müşteriden ek ödeme kararını sahibi verir.",
            $"Diqqat: server qaytarilgan tovarni {Money(server)} deb hisobladi, butun chekka chegirmali chek bo'yicha esa {Money(ours)} to'g'ri. {Money(server - ours)} farqi «Noto'g'ri cheklar»ga yozildi — xaridordan qo'shimcha olish haqida egasi qaror qiladi.");
    }

    /// <summary>2026-11-01 (К-05): по чеку сейчас — не меньше ли к возврату, чем собираются вернуть в обмене (вернули на другой кассе / на сайте, пока окно
    /// было открыто)? Текст для кассира или null (можно отправлять; чек не прочитался — тоже null: сервер отклонит 409, это учтено).</summary>
    private async Task<string?> StaleReturnLinesAsync(IReadOnlyList<ReturnRow> returns)
    {
        JsonElement sale;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(6));
            sale = await App.SalesApi.PosSaleGetAsync(_saleId, cts.Token).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Обмен по продаже {_saleId}: чек перед отправкой не прочитан ({ex.GetType().Name}) — сверку делает сервер.", "WARNING");
            return null;
        }
        if (sale.ValueKind != JsonValueKind.Object)
            return null;
        var items = CartDisplayHelper.EnumerateSaleLineItems(sale).ToList();
        foreach (var row in returns)
        {
            var item = items.FirstOrDefault(it => string.Equals(ReturnLineCheck.SaleItemId(it), row.Line.LineId, StringComparison.OrdinalIgnoreCase)); // 2026-11-11: sale_item_id = id строки чека (контракт Умара)
            if (item.ValueKind != JsonValueKind.Object)
                continue;
            var left = CartDisplayHelper.LineLooksFullyReturned(item) ? 0 : CartDisplayHelper.RefundableQuantity(item);
            if (row.Qty > left + 1e-6)
            {
                var leftText = NurMarketKassa.Services.MoneyText.Weight(left, "0.###"); // 2026-11-13 (Д-5): запятая (общий формат), было с точкой
                PosLogger.Log($"Обмен по продаже {_saleId}: «{row.Line.Title}» — к возврату {row.Qty:0.###}, по чеку осталось {leftText}; обмен не отправлен.", "WARNING");
                return T($"«{row.Line.Title}»: по чеку к возврату осталось {leftText} — часть уже вернули на другой кассе или на сайте. Закройте окно: чек перечитается, и выберите заново.",
                    $"«{row.Line.Title}»: чек боюнча кайтарууга {leftText} калды — бир бөлүгү башка кассада же сайтта кайтарылган. Терезени жабыңыз: чек кайра окулат, кайра тандаңыз.",
                    $"“{row.Line.Title}”: only {leftText} is left to return on the receipt — part was already returned on another till or the website. Close the window: the receipt will be reloaded; select again.",
                    $"“{row.Line.Title}”: fişte iade için {leftText} kaldı — bir kısmı başka kasada veya sitede iade edilmiş. Pencereyi kapatın: fiş yeniden okunur, tekrar seçin.",
                    $"«{row.Line.Title}»: chek bo'yicha qaytarish uchun {leftText} qoldi — bir qismi boshqa kassa yoki saytda qaytarilgan. Oynani yoping: chek qayta o'qiladi, qaytadan tanlang.");
            }
        }
        return null;
    }

    /// <summary>2026-10-16, ревью: был обмен по этому чеку без ответа сервера — прошёл ли он? Перечитываем чек
    /// (ReturnSaleDialog.LinesReturnedSince). true — обмена без ответа нет или он не прошёл (перед повтором,
    /// <paramref name="beforeRetry"/>, запись снимается — можно отправлять); false — прошёл (кассиру сказано, окно больше не
    /// отправляет) или чек прочитать не удалось.</summary>
    private async Task<bool> VerifyUnknownExchangeAsync(bool beforeRetry)
    {
        if (_unknownExchange is not { } unknown || !string.Equals(unknown.SaleId, _saleId, StringComparison.OrdinalIgnoreCase))
            return true;
        JsonElement sale;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            sale = await App.SalesApi.PosSaleGetAsync(_saleId, cts.Token).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Обмен по продаже {_saleId}: прошлый остался без ответа, чек перечитать не удалось — повтор не отправляем: {ex.Message}", "WARNING");
            if (beforeRetry)
                _error.Text = T("Прошлый обмен по этому чеку остался без ответа сервера, а проверить, прошёл ли он, сейчас не удалось. Повторите, когда появится связь: касса сначала проверит чек.",
                    "Бул чек боюнча мурунку алмаштыруу сервердин жообусуз калды, ал өттүбү — азыр текшерүү мүмкүн болгон жок. Байланыш пайда болгондо кайталаңыз: касса адегенде чекти текшерет.",
                    "The previous exchange for this receipt got no reply from the server, and it could not be checked now whether it went through. Retry when the connection is back: the till will check the receipt first.",
                    "Bu fiş için önceki değişim sunucudan yanıt alamadı ve gerçekleşip gerçekleşmediği şu an kontrol edilemedi. Bağlantı gelince tekrar deneyin: kasa önce fişi kontrol edecek.",
                    "Bu chek bo'yicha oldingi almashtirish serverdan javobsiz qoldi, u o'tgan-o'tmagani hozir tekshirib bo'lmadi. Aloqa paydo bo'lganda qayta urining: kassa avval chekni tekshiradi.");
            return false;
        }

        if (!ReturnSaleDialog.LinesReturnedSince(sale, unknown.RefundableBefore))
        {
            if (beforeRetry)
            {
                _unknownExchange = null;
                PosLogger.Log($"Обмен по продаже {_saleId}: прошлый остался без ответа, по чеку он не прошёл — отправляем повтор.", "SALES");
            }
            return true;
        }

        _unknownExchange = null;
        PendingExchange.OnSuccess();
        _appliedWithoutAnswer = true;
        SaleMayHaveChanged = true;
        _go.IsEnabled = false;
        PosLogger.Log($"Обмен по продаже {_saleId}: ответ не дошёл, но по чеку сервер его провёл — повторно не отправляем.", "WARNING");
        _error.Text = T("Сервер уже провёл этот обмен — ответ не дошёл до кассы из-за связи. Повторно не проводите. Закройте окно и найдите новый чек в «Истории чеков»: доплату или сдачу по нему выдайте, только если ещё не выдали (не дважды).",
            "Сервер бул алмаштырууну мурунтан эле жүргүзгөн — байланыштан улам жооп кассага жеткен жок. Кайра жүргүзбөңүз. Терезени жабып, жаңы чекти «Чектердин тарыхынан» табыңыз: кошумча төлөмдү же кайтарымды ага жараша, эгер али бере элек болсоңуз гана бериңиз (эки жолу эмес).",
            "The server has already processed this exchange — its reply did not reach the till because of the connection. Do not repeat it. Close the window and find the new receipt in the receipt history: settle the extra payment or change by it only if you have not done so yet (not twice).",
            "Sunucu bu değişimi zaten işledi — bağlantı nedeniyle yanıt kasaya ulaşmadı. Tekrarlamayın. Pencereyi kapatıp yeni fişi fiş geçmişinde bulun: ek ödemeyi veya para üstünü ona göre, yalnızca henüz yapmadıysanız verin (iki kez değil).",
            "Server bu almashtirishni allaqachon o'tkazgan — aloqa tufayli javob kassaga yetib kelmadi. Takrorlamang. Oynani yopib, yangi chekni «Cheklar tarixi»dan toping: qo'shimcha to'lov yoki qaytimni unga ko'ra, faqat hali bermagan bo'lsangiz bering (ikki marta emas).");
        return false;
    }

    // ── Оформление ─────────────────────────────────────────────────────────────────────

    /// <summary>Строка позиции: название, «− кол-во +», сумма, крестик (у нового товара).</summary>
    private Border LineRow(string title, double qty, decimal sum, Action<double>? step, Action? remove)
    {
        var row = new Border { CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 8), BorderThickness = new Thickness(1) };
        Use(row, Border.BackgroundProperty, "BrushPanelSoft");
        Use(row, Border.BorderBrushProperty, "BrushBorder");
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto,Auto") };
        var name = new ThemedText("NurFontLine") { Text = title, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        Use(name, TextBlock.ForegroundProperty, qty > 0 ? "BrushText" : "BrushTextSoft");
        g.Children.Add(name);

        var qtyPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0) };
        if (step != null)
            qtyPanel.Children.Add(SmallButton("−", () => step(-1), T("Убавить: ", "Азайтуу: ", "Decrease: ", "Azalt: ", "Kamaytirish: ") + title));
        var q = new ThemedText("NurFontLine") { Text = "× " + NurMarketKassa.Services.MoneyText.Weight(qty, "0.###"), FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, MinWidth = 36, TextAlignment = TextAlignment.Center }; // 2026-11-13 (Д-5): запятая (общий формат), было с точкой
        Use(q, TextBlock.ForegroundProperty, "BrushText");
        qtyPanel.Children.Add(q);
        if (step != null)
            qtyPanel.Children.Add(SmallButton("+", () => step(1), T("Прибавить: ", "Көбөйтүү: ", "Increase: ", "Artır: ", "Ko'paytirish: ") + title));
        Grid.SetColumn(qtyPanel, 1);
        g.Children.Add(qtyPanel);

        var s = new ThemedText("NurFontLine") { Text = Money(sum), FontWeight = FontWeight.Bold, VerticalAlignment = VerticalAlignment.Center, MinWidth = 90, TextAlignment = TextAlignment.Right };
        Use(s, TextBlock.ForegroundProperty, "BrushCatalogPrice");
        Grid.SetColumn(s, 2);
        g.Children.Add(s);

        if (remove != null)
        {
            var x = SmallButton("✕", remove, T("Убрать: ", "Алып салуу: ", "Remove: ", "Kaldır: ", "Olib tashlash: ") + title);
            x.Margin = new Thickness(8, 0, 0, 0);
            Grid.SetColumn(x, 3);
            g.Children.Add(x);
        }
        row.Child = g;
        return row;
    }

    // 2026-10-22 (модалки, пакет 1): ± и ✕ строки — 44×44 (было 34, касание), с именем для экранного диктора
    // («Убавить: товар»), а не «−».
    private Button SmallButton(string text, Action click, string? name = null)
    {
        var b = new Button
        {
            Content = text, Width = 44, Height = 44, Padding = new Thickness(0), CornerRadius = new CornerRadius(22), BorderThickness = new Thickness(1), Focusable = false,
            FontWeight = FontWeight.Bold, HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
        };
        ThemedText.Font(b, "NurFontLine"); // 2026-12-24 (аудит кассы №9, Д-1): кегль — токен темы (было 15)
        Use(b, Button.BackgroundProperty, "BrushPanel");
        Use(b, Button.BorderBrushProperty, "BrushBorder");
        Use(b, Button.ForegroundProperty, "BrushText");
        Avalonia.Automation.AutomationProperties.SetName(b, name ?? text);
        b.Click += (_, _) => click();
        return b;
    }

    /// <summary>Пронумерованная карточка шага — как в «Новом прокате».</summary>
    private Border Section(int number, string title, params Control[] content)
    {
        var card = new Border { CornerRadius = new CornerRadius(14), Padding = new Thickness(16, 14), BorderThickness = new Thickness(1) };
        Use(card, Border.BackgroundProperty, "BrushPanel");
        Use(card, Border.BorderBrushProperty, "BrushBorder");
        var stack = new StackPanel { Spacing = 10 };
        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        var badge = new Border { Width = 26, Height = 26, CornerRadius = new CornerRadius(13) };
        Use(badge, Border.BackgroundProperty, "BrushAccent");
        var num = new ThemedText("NurFontSmall") { Text = number.ToString(CultureInfo.InvariantCulture), FontWeight = FontWeight.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        Use(num, TextBlock.ForegroundProperty, "BrushAccentForeground");
        badge.Child = num;
        head.Children.Add(badge);
        var t = new ThemedText("NurFontSubtitle") { Text = title, FontWeight = FontWeight.Bold, VerticalAlignment = VerticalAlignment.Center };
        Use(t, TextBlock.ForegroundProperty, "BrushText");
        head.Children.Add(t);
        stack.Children.Add(head);
        foreach (var c in content)
            stack.Children.Add(c);
        card.Child = stack;
        return card;
    }

    private TextBlock Small(string text)
    {
        var t = new ThemedText("NurFontSmall") { Text = text, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        Use(t, TextBlock.ForegroundProperty, "BrushTextSoft");
        return t;
    }

    private void Use(AvaloniaObject target, AvaloniaProperty property, string key) =>
        target.Bind(property, (target is Control own ? own : this).GetResourceObservable(key));
}
