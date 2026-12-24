using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views.Dialogs;

/// <summary>2026-12-04 (решение владельца, этап 2 плана «касса и программа владельца вместе»): «Итог дня» кассы на «Старте», «Мини» и «Своё» — простой экран,
/// не вся «Сводка». Источники — те же, что у «Сводки» программы владельца: выручка и оплаты из отчёта сервера (analytics/market, cards и charts.payment_methods,
/// OwnerShellWindow.PaymentRows), долги — DebtsView, «заканчиваются» — OwnerShellWindow.LowStockProducts. Своих расчётов денег здесь нет.
/// Нет ответа сервера — понятное сообщение вместо сумм (нулей не показываем).</summary>
public sealed class DaySummaryDialog : Window
{
    private const int StockRows = 8;

    private static string T(string ru, string ky, string en, string tr, string uz) => Tr.T(ru, ky, en, tr, uz);

    private static string TitleText => T("Итог дня", "Күндүн жыйынтыгы", "Day summary", "Gün özeti", "Kun yakuni");

    private readonly StackPanel _sales = new() { Name = "DaySales", Spacing = 6 };
    private readonly StackPanel _debts = new() { Name = "DayDebts", Spacing = 6 };
    private readonly StackPanel _stock = new() { Name = "DayStock", Spacing = 6 };
    private readonly TextBlock _unsent;
    private readonly Button _refresh;
    private CancellationTokenSource? _cts;

    /// <summary>Идущая (или законченная) загрузка — для проверок.</summary>
    public Task Loading { get; private set; } = Task.CompletedTask;

    public DaySummaryDialog()
    {
        Title = TitleText;
        Width = 600;
        Height = 660; // помещается на 1024×768 и 1366×768; список прокручивается
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SystemDecorations = SystemDecorations.None;
        CanResize = false;
        Bind(BackgroundProperty, this.GetResourceObservable("DialogWindowBackground"));
        Bind(TransparencyLevelHintProperty, this.GetResourceObservable("DialogTransparencyHint"));

        _unsent = Text("", 13, "BrushWarning");
        _unsent.Name = "DayUnsent";
        _unsent.IsVisible = false;

        _refresh = new Button { Name = "DayRefresh", Content = T("Обновить", "Жаңыртуу", "Refresh", "Yenile", "Yangilash") };
        _refresh.Classes.Add("sec-outline");
        _refresh.MinHeight = 44;
        _refresh.Click += (_, _) => Loading = LoadAsync();
        var close = new Button { Name = "DayClose", Content = T("Закрыть", "Жабуу", "Close", "Kapat", "Yopish"), IsCancel = true };
        close.Classes.Add("modal-cancel");
        close.Click += (_, _) => Close();

        var list = new StackPanel { Spacing = 14, Margin = new Thickness(0, 0, 10, 0) };
        list.Children.Add(_unsent);
        list.Children.Add(Section(T("Выручка и оплаты за сегодня", "Бүгүнкү түшүм жана төлөмдөр", "Today's revenue and payments", "Bugünkü ciro ve ödemeler", "Bugungi tushum va to'lovlar"), _sales));
        list.Children.Add(Section(T("Долги клиентов — всего сейчас", "Кардарлардын карыздары — азыр баары", "Customer debts — total now", "Müşteri borçları — şu an toplam", "Mijozlar qarzlari — hozirgi jami"), _debts));
        list.Children.Add(Section(T("Заканчиваются товары", "Түгөнүп бараткан товарлар", "Items running low", "Azalan ürünler", "Tugayotgan mahsulotlar"), _stock));

        Content = new ModalShell
        {
            Margin = new Thickness(16), Title = TitleText,
            Footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 10, Children = { _refresh, close } },
            Content = new ScrollViewer { Content = list, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled },
        };
        Opened += (_, _) =>
        {
            this.FitToKassaScreen();
            Loading = LoadAsync();
        };
        Closed += (_, _) => _cts?.Cancel();
    }

    private async Task LoadAsync()
    {
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        _refresh.IsEnabled = false;
        Fill(_sales, Loader());
        Fill(_debts, Loader());
        try
        {
            ShowStock();
            await Task.WhenAll(LoadSalesAsync(cts), LoadDebtsAsync(cts), LoadUnsentAsync()).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Итог дня: не собран ({ex.GetType().Name}: {ex.Message}).", "WARNING");
        }
        finally
        {
            if (ReferenceEquals(_cts, cts))
                _refresh.IsEnabled = true;
        }
    }

    private async Task LoadSalesAsync(CancellationTokenSource cts)
    {
        try
        {
            var today = ServerClock.Today;
            var report = await App.SalesApi.MarketSalesReportAsync(today, today, cts.Token).ConfigureAwait(true);
            if (!ReferenceEquals(_cts, cts))
                return;
            // Нет карточек или выручки в ответе — это «неизвестно», а не ноль.
            if (report.ValueKind != JsonValueKind.Object || !report.TryGetProperty("cards", out var cards)
                || cards.ValueKind != JsonValueKind.Object || Number(cards, "revenue") is not { } revenue)
            {
                Fill(_sales, Problem("DaySalesProblem", NoSalesText()));
                return;
            }

            var repaidDebt = PaymentMethodRows.RepaidDebtIncluded(report);
            var rows = new List<Control>
            {
                Text(today.ToString("dd.MM.yyyy", System.Globalization.CultureInfo.InvariantCulture), 13, "BrushTextSoft"),
                // 2026-12-05: выручка сервера с погашенным долгом по чекам — так и подписана (в смене «без долга» его нет).
                Row(PaymentMethodRows.RevenueLabel(repaidDebt,
                    T("Выручка (без долга)", "Түшүм (карызсыз)", "Revenue (excl. debt)", "Ciro (borç hariç)", "Tushum (qarzsiz)")), MoneyText.Som(revenue), "DayRevenue", 20),
            };
            if (repaidDebt > 0m)
                rows.Add(Text(PaymentMethodRows.RepaidDebtNote(repaidDebt), 13, "BrushTextSoft"));
            if (Number(cards, "transactions") is { } checks)
                rows.Add(Row(T("Чеков", "Чектер", "Receipts", "Fiş sayısı", "Cheklar"), checks.ToString("0", System.Globalization.CultureInfo.InvariantCulture), "DayChecks", 15));

            var payments = OwnerShellWindow.PaymentRows(report);
            if (payments.Count == 0)
                rows.Add(Text(T("Оплат за сегодня ещё нет.", "Бүгүн төлөм боло элек.", "No payments today yet.", "Bugün henüz ödeme yok.", "Bugun hali to'lov yo'q."), 13, "BrushTextSoft"));
            else
                foreach (var (method, count, total) in payments)
                    rows.Add(Row(OwnerShellWindow.PaymentLabel(method) + " · " + OwnerShellWindow.ChecksWord(count), MoneyText.Som(total), "DayPayment", 15));
            Fill(_sales, rows.ToArray());
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!ReferenceEquals(_cts, cts))
                return; // окно закрыто или нажали «Обновить»
            PosLogger.Log($"Итог дня: выручка не получена ({ex.GetType().Name}: {ex.Message}).", "WARNING");
            Fill(_sales, Problem("DaySalesProblem", NoSalesText() + " " + ServerOutageMonitor.UserText(ex)));
        }
    }

    private static string NoSalesText() => T(
        "Нет данных с сервера NurCRM — выручку и оплаты за сегодня показать нельзя. Проверьте интернет и нажмите «Обновить».",
        "NurCRM серверинен маалымат жок — бүгүнкү түшүм менен төлөмдөрдү көрсөтүү мүмкүн эмес. Интернетти текшерип, «Жаңыртуу» басыңыз.",
        "No data from the NurCRM server — today's revenue and payments cannot be shown. Check the internet and press “Refresh”.",
        "NurCRM sunucusundan veri yok — bugünkü ciro ve ödemeler gösterilemiyor. İnterneti kontrol edip «Yenile»ye basın.",
        "NurCRM serveridan ma'lumot yo'q — bugungi tushum va to'lovlarni ko'rsatib bo'lmaydi. Internetni tekshirib, «Yangilash» ni bosing.");

    private async Task LoadDebtsAsync(CancellationTokenSource cts)
    {
        try
        {
            // Как карточка «Долги клиентов» в «Сводке»: точный список, если он свежий, иначе быстрый (тогда сумма с «≈»).
            var exact = DebtsView.KnownExact();
            var debtors = exact ?? await DebtsView.LoadFastDebtorsAsync(cts.Token).ConfigureAwait(true);
            if (!ReferenceEquals(_cts, cts))
                return;
            if (debtors.Count == 0)
            {
                Fill(_debts, Text(T("Долгов нет — все клиенты рассчитались.", "Карыз жок — бардык кардарлар эсептешти.", "No debts — every customer has paid.",
                    "Borç yok — tüm müşteriler ödedi.", "Qarz yo'q — barcha mijozlar to'lagan."), 14, "BrushText"));
                return;
            }

            var checking = debtors.SelectMany(d => d.Sales).Count(s => s.Checking);
            var rows = new List<Control>
            {
                Row(T("Должны магазину", "Дүкөнгө карыз", "Owed to the store", "Mağazaya borç", "Do'konga qarz"),
                    (checking > 0 ? "≈ " : "") + MoneyText.Som(debtors.Sum(d => d.Total)), "DayDebtTotal", 20),
                Row(T("Должников", "Карыздарлар", "Debtors", "Borçlu sayısı", "Qarzdorlar"), debtors.Count.ToString(System.Globalization.CultureInfo.InvariantCulture), "DayDebtors", 15),
            };
            var old = debtors.SelectMany(d => d.Sales).Where(s => DebtsView.AgeDays(s.At) > 30).Sum(s => s.Left);
            if (old > 0.005m) // 2026-12-24 (аудит №10, п. 7): остаток долга — decimal
                rows.Add(Row(T("Больше 30 дней", "30 күндөн ашык", "Over 30 days", "30 günden fazla", "30 kundan ortiq"), MoneyText.Som(old), "DayDebtOld", 15));
            if (checking > 0)
                rows.Add(Text(exact is null ? DebtsView.ApproxNote() : DebtPaymentFlow.CheckingSuffix(checking).Trim(), 12, "BrushTextSoft"));
            Fill(_debts, rows.ToArray());
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!ReferenceEquals(_cts, cts))
                return;
            PosLogger.Log($"Итог дня: долги не получены ({ex.GetType().Name}: {ex.Message}).", "WARNING");
            Fill(_debts, Problem("DayDebtsProblem", T("Долги получить не удалось — нет ответа сервера. Нажмите «Обновить», когда появится связь.",
                "Карыздарды алуу мүмкүн болгон жок — сервер жооп бербейт. Байланыш пайда болгондо «Жаңыртуу» басыңыз.",
                "Could not load debts — the server did not answer. Press “Refresh” when the connection is back.",
                "Borçlar alınamadı — sunucu yanıt vermiyor. Bağlantı gelince «Yenile»ye basın.",
                "Qarzlarni olib bo'lmadi — server javob bermadi. Aloqa tiklanganda «Yangilash» ni bosing.")));
        }
    }

    private void ShowStock()
    {
        if (CatalogCacheService.Products.Count == 0)
        {
            Fill(_stock, Problem("DayStockProblem", T("Каталог товаров ещё не загружен — остатки неизвестны.", "Товарлар каталогу али жүктөлө элек — калдыктар белгисиз.",
                "The product catalogue is not loaded yet — stock is unknown.", "Ürün kataloğu henüz yüklenmedi — stok bilinmiyor.", "Mahsulotlar katalogi hali yuklanmagan — qoldiq noma'lum.")));
            return;
        }

        var low = OwnerShellWindow.LowStockProducts();
        if (low.Count == 0)
        {
            Fill(_stock, Text(T("Заканчивающихся товаров нет.", "Түгөнүп бараткан товарлар жок.", "Nothing is running low.", "Azalan ürün yok.", "Tugayotgan mahsulot yo'q."), 14, "BrushText"));
            return;
        }

        var rows = new List<Control>();
        foreach (var p in low.Take(StockRows))
        {
            var qty = p.Quantity.ToString("#,0.###", System.Globalization.CultureInfo.GetCultureInfo("ru-RU"))
                      + (string.IsNullOrWhiteSpace(p.Unit) ? "" : " " + p.Unit);
            var left = p.Quantity <= 0
                ? T("Нет в наличии", "Жок", "Out of stock", "Stokta yok", "Mavjud emas")
                : T($"Осталось {qty}", $"{qty} калды", $"{qty} left", $"{qty} kaldı", $"{qty} qoldi");
            rows.Add(Row(p.Title, left, "DayStockRow", 14));
        }

        if (low.Count > StockRows)
        {
            var more = low.Count - StockRows;
            rows.Add(Text(T($"Ещё товаров на исходе: {more} — полный список в «Складе».", $"Дагы түгөнүп бараткан товарлар: {more} — толук тизме «Кампада».",
                $"{more} more items running low — the full list is in Warehouse.", $"Azalan {more} ürün daha — tam liste «Depo»da.",
                $"Yana {more} ta mahsulot tugayapti — to'liq ro'yxat «Ombor»da."), 12, "BrushTextSoft"));
        }

        Fill(_stock, rows.ToArray());
    }

    /// <summary>Неотправленное этой кассы сервер ещё не видит — предупреждаем, суммы сами не досчитываем.</summary>
    private async Task LoadUnsentAsync()
    {
        try
        {
            OutboxSetup.EnsureRegistered();
            var access = OutboxSetup.CurrentAccess(); // роль берётся на UI-потоке
            var count = await Task.Run(() => OutboxService.Default.Snapshot(access).Count).ConfigureAwait(true);
            _unsent.IsVisible = count > 0;
            _unsent.Text = T($"Не отправлено на сервер: {count} — это может ещё не входить в суммы ниже.", $"Серверге жөнөтүлө элек: {count} — төмөнкү суммаларга кире элек болушу мүмкүн.",
                $"Not sent to the server: {count} — it may not be included in the figures below yet.", $"Sunucuya gönderilmedi: {count} — aşağıdaki tutarlara henüz dahil olmayabilir.",
                $"Serverga yuborilmagan: {count} — quyidagi summalarga hali kirmagan bo'lishi mumkin.");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Итог дня: неотправленное не прочитано ({ex.Message}).", "WARNING");
        }
    }

    private static double? Number(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var v)
            ? v.ValueKind switch
            {
                JsonValueKind.Number => v.GetDouble(),
                JsonValueKind.String when double.TryParse(v.GetString(), System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var d) => d,
                _ => null,
            }
            : null;

    private static void Fill(StackPanel host, params Control[] rows)
    {
        host.Children.Clear();
        host.Children.AddRange(rows);
    }

    private TextBlock Loader() => Text(T("Загрузка…", "Жүктөлүүдө…", "Loading…", "Yükleniyor…", "Yuklanmoqda…"), 13, "BrushTextSoft");

    private TextBlock Problem(string name, string text)
    {
        var block = Text(text, 14, "BrushWarning");
        block.Name = name;
        return block;
    }

    private TextBlock Text(string text, double size, string brush)
    {
        var block = new TextBlock { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap };
        block.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable(brush));
        return block;
    }

    private Grid Row(string label, string value, string name, double size)
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var left = Text(label, size >= 18 ? 15 : size, "BrushText");
        left.VerticalAlignment = VerticalAlignment.Center;
        left.Margin = new Thickness(0, 0, 12, 0);
        var right = Text(value, size, "BrushText");
        right.Name = name;
        right.FontWeight = FontWeight.SemiBold;
        right.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(right, 1);
        row.Children.Add(left);
        row.Children.Add(right);
        return row;
    }

    private Control Section(string title, Control body)
    {
        var head = Text(title, 15, "BrushText");
        head.FontWeight = FontWeight.Bold;
        return new StackPanel { Spacing = 8, Children = { head, body } };
    }
}
