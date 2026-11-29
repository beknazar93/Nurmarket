using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using NurMarketKassa.Services;
using ReturnSaleLauncher = NurMarketKassa.AvaloniaHost.Services.ReturnSaleLauncher; // 2026-11-10

namespace NurMarketKassa.AvaloniaHost.Views;

/// <summary>История покупок одного клиента — отдельным окном.
///
/// В карточке клиента покупки показывались списком «дата — сумма», без номеров чеков. По такой
/// строке невозможно найти сам чек: ни сверить состав, ни распечатать повторно, ни сослаться
/// на него при разборе долга. Владелец попросил номера и отдельное окно — здесь и то и другое,
/// плюс сам чек по двойному щелчку.
///
/// Данные берутся тем же запросом, что и в карточке (pos/sales по клиенту), состав чека —
/// отдельным запросом уже по выбранной строке: тянуть содержимое всех чеков сразу незачем.</summary>
public sealed class ClientPurchasesWindow : Window
{
    private readonly DataGrid _grid = new()
    {
        AutoGenerateColumns = false,
        IsReadOnly = true,
        HeadersVisibility = DataGridHeadersVisibility.Column,
        GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
    };

    private readonly TextBlock _summary = new()
    {
        FontSize = 13,
        Margin = new Avalonia.Thickness(0, 0, 0, 8),
        TextWrapping = TextWrapping.Wrap,
    };

    // 2026-10-27, владелец: «вид чека как в мобилке» — чек клиента рисует общий контрол (SaleReceiptCardView) вместо моноширинного
    // текста; под ним панель «QR / PDF / Отправить» (ReceiptActionBar). Печатный текст чека (SaleReceiptTextBuilder) не затронут.
    private readonly ContentControl _paper = new() { HorizontalAlignment = HorizontalAlignment.Center };
    private readonly NurMarketKassa.AvaloniaHost.Services.ReceiptActionBar _bar = new() { IsVisible = false };
    private readonly TextBlock _receiptNote = new() { FontSize = 13, TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private NurMarketKassa.Services.SaleReceiptCardData? _card;

    private readonly string _clientId;
    private readonly TextBlock _rentalsHead = new() { FontSize = 14, FontWeight = FontWeight.SemiBold, Margin = new Avalonia.Thickness(0, 0, 0, 6), IsVisible = false };
    private readonly StackPanel _rentals = new() { Spacing = 6 };
    private CancellationTokenSource? _cts;

    // 2026-10-21, документы клиента: «Накладная по чеку» — выбранная продажа (у владельца).
    private System.Text.Json.JsonElement? _currentSale;
    private string? _currentReceipt;
    private readonly Button _waybillButton = new() { IsVisible = false };

    // 2026-11-10, владелец: «возврат добавь в клиентов которые брали в долг» — «Возврат» по выбранному чеку (то же окно возврата, ReturnSaleLauncher).
    private readonly Button _returnButton = new() { IsVisible = false };
    // 2026-11-11 (сервер Умара, pos_return_edit_24h): «Правка возвратов» у чека с возвратом (Редактировать / Удалить / История; у долгового — пояснение)
    private readonly NurMarketKassa.AvaloniaHost.Services.CustomerReturnsEntry _returnsEdit = new();
    private readonly string _clientName;

    public ClientPurchasesWindow(string clientId, string clientName)
    {
        _clientId = clientId ?? "";
        _clientName = clientName ?? "";

        Title = Tr.T("История покупок", "Сатып алуулар тарыхы", "Purchase history",
                     "Satın alma geçmişi", "Xaridlar tarixi");
        // 2026-10-22 (модалки, пакет 2): общая оболочка модалки (L 912, ModalShell) вместо окна с рамкой Windows 980×620 без прокрутки:
        // на 1024×600 и 910×512 низ (таблица, чек, «Накладная по чеку») обрезался. Теперь шапка с ✕ и подвал «Закрыть» (Esc)
        // закреплены, таблица и чек делят оставшуюся высоту (чек — без фиксированных 470 px). Цвета — привязкой к теме
        // (были взяты один раз через FindResource и Brushes.Gray — при смене темы не менялись).
        SectionCards.AsModal(this, 912);

        BuildColumns();
        _grid.SelectionChanged += (_, _) => _ = ShowReceiptAsync();
        _grid.MinHeight = 160;

        UseBrush(_summary, TextBlock.ForegroundProperty, "BrushTextSoft");
        // 2026-10-06 (О-05, магазин одежды): какие размеры и цвета берёт клиент.
        UseBrush(_sizes, TextBlock.ForegroundProperty, "BrushText");
        UseBrush(_rentalsHead, TextBlock.ForegroundProperty, "BrushText");
        var top = new StackPanel { Spacing = 0 };
        top.Children.Add(_summary);
        top.Children.Add(_sizes);
        // 2026-10-02, владелец: «добавь к истории клиентов прокат тоже».
        // Прокат — над таблицей чеков: под ней он уходил за край окна.
        top.Children.Add(_rentalsHead);
        top.Children.Add(new ScrollViewer { Content = _rentals, MaxHeight = 140, Margin = new Avalonia.Thickness(0, 0, 0, 10) });

        var receiptTitle = new TextBlock
        {
            Text = Tr.T("Чек", "Чек", "Receipt", "Fiş", "Chek"),
            FontWeight = FontWeight.SemiBold,
            FontSize = 13,
            Margin = new Avalonia.Thickness(0, 0, 0, 6),
        };
        UseBrush(receiptTitle, TextBlock.ForegroundProperty, "BrushText");
        var right = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto,Auto"), Margin = new Avalonia.Thickness(12, 0, 0, 0), Width = 372 };
        right.Children.Add(receiptTitle);
        _bar.GetData = () => _card;
        _bar.OwnerWindow = this;
        _bar.Margin = new Avalonia.Thickness(0, 10, 0, 0);
        var receiptScroll = new ScrollViewer
        {
            Content = new StackPanel { Children = { _receiptNote, _paper, _bar, _returnsEdit.View } }, // 2026-11-11: + «Правка возвратов»
            MinHeight = 160,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
        };
        Grid.SetRow(receiptScroll, 1);
        right.Children.Add(receiptScroll);
        // 2026-10-21, владелец: «из продажи/чека клиента — накладная по чеку» — строки чека в новую накладную (редактор документа).
        if (AppMode.IsOwner)
        {
            _waybillButton.Content = Tr.T("Накладная по чеку", "Чек боюнча накладной", "Waybill from receipt", "Fişten irsaliye", "Chek bo'yicha yuk xati");
            _waybillButton.Classes.Add("sec-outline");
            _waybillButton.Height = 44;
            _waybillButton.Margin = new Avalonia.Thickness(0, 8, 0, 0);
            Grid.SetRow(_waybillButton, 2);
            _waybillButton.HorizontalAlignment = HorizontalAlignment.Stretch;
            _waybillButton.HorizontalContentAlignment = HorizontalAlignment.Center;
            _waybillButton.Click += (_, _) =>
            {
                if (_currentSale is not { } sale)
                    return;
                var buyer = ClientDocsUi.BuyersCached().FirstOrDefault(b => b.Id == _clientId) ?? new ClientDocsUi.Buyer(_clientId, clientName, "", "", "", "");
                ClientDocsUi.Open(this, ClientDocsUi.WaybillFromSale(sale, _currentReceipt, buyer), isNew: true);
            };
            right.Children.Add(_waybillButton);
        }

        // 2026-11-10: «Возврат» по выбранному чеку — под чеком; у возвращённого целиком — неактивна с подсказкой; долговой чек — в счёт долга (так вернёт окно возврата).
        _returnButton.Content = ReturnSaleLauncher.ButtonText;
        _returnButton.Name = "ClientPurchaseReturnButton";
        _returnButton.Classes.Add("sec-outline");
        _returnButton.Height = 44;
        _returnButton.Margin = new Avalonia.Thickness(0, 8, 0, 0);
        _returnButton.HorizontalAlignment = HorizontalAlignment.Stretch;
        _returnButton.HorizontalContentAlignment = HorizontalAlignment.Center;
        Grid.SetRow(_returnButton, 3);
        _returnButton.Click += async (_, _) =>
        {
            if (_grid.SelectedItem is not PurchaseVm row || string.IsNullOrWhiteSpace(row.SaleId))
                return;
            var opened = await ReturnSaleLauncher.OpenAsync(this, row.SaleId, row.ReceiptText == "—" ? null : row.ReceiptText,
                clientId: _clientId, clientName: _clientName,
                status: row.IsDebt ? NurMarketKassa.Services.SaleListFilter.StatusKind.Debt : null).ConfigureAwait(true);
            if (opened)
                await LoadAsync().ConfigureAwait(true); // статус чеков и долг после возврата — с сервера
        };
        right.Children.Add(_returnButton);
        _returnsEdit.Changed = LoadAsync; // 2026-11-11: после правки/аннулирования возврата — статусы чеков и долг клиента с сервера

        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), RowDefinitions = new RowDefinitions("Auto,*") };
        body.Children.Add(top);
        Grid.SetColumnSpan(top, 2);
        Grid.SetRow(_grid, 1);
        body.Children.Add(_grid);
        Grid.SetColumn(right, 1);
        Grid.SetRow(right, 1);
        body.Children.Add(right);

        var close = SectionCards.Cancel(Tr.T("Закрыть", "Жабуу", "Close", "Kapat", "Yopish"));
        close.Click += (_, _) => Close();
        var shell = SectionCards.Shell(clientName, Title, body, SectionCards.Buttons(close));
        shell.ContentScroll = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled;
        Content = shell;
        Opened += async (_, _) =>
        {
            await LoadAsync();
            await LoadRentalsAsync();
        };
        Closed += (_, _) => _cts?.Cancel();
    }

    /// <summary>Прокаты клиента (на руках, просроченные, возвращённые) — из /api/rentals/.</summary>
    private async Task LoadRentalsAsync()
    {
        if (string.IsNullOrWhiteSpace(_clientId))
            return;
        try
        {
            var api = App.GetRequiredService<NurMarketKassa.Services.Api.RentalsApi>();
            var all = new List<NurMarketKassa.Services.Api.RentalDto>();
            foreach (var status in new[] { "active", "overdue", "returned" })
                all.AddRange(await api.ListAsync(status).ConfigureAwait(true));
            var mine = all.Where(r => string.Equals(r.ClientId, _clientId, StringComparison.OrdinalIgnoreCase))
                .GroupBy(r => r.Id).Select(g => g.First()).OrderByDescending(r => r.CreatedAt).ToList();
            _rentals.Children.Clear();
            _rentalsHead.IsVisible = mine.Count > 0;
            _rentalsHead.Text = Tr.T($"Прокат: {mine.Count}", $"Ижара: {mine.Count}", $"Rentals: {mine.Count}", $"Kiralama: {mine.Count}", $"Prokat: {mine.Count}");
            foreach (var r in mine)
            {
                var status = r.IsOverdue ? Tr.T("просрочен", "мөөнөтү өттү", "overdue", "gecikmiş", "muddati o'tgan")
                    : r.IsActive ? Tr.T("на руках", "колдо", "out", "dışarıda", "qo'lda")
                    : r.Condition == "damaged" ? Tr.T("возвращено, повреждено", "кайтарылды, бузулган", "returned, damaged", "iade, hasarlı", "qaytarildi, shikastlangan")
                    : Tr.T("возвращено", "кайтарылды", "returned", "iade edildi", "qaytarildi");
                var deposit = r.IsDocumentDeposit ? Tr.T("залог: документ", "күрөө: документ", "deposit: document", "depozito: belge", "garov: hujjat")
                    : Tr.T($"залог {r.DepositAmount:N0} сом", $"күрөө {r.DepositAmount:N0} сом", $"deposit {r.DepositAmount:N0} som", $"depozito {r.DepositAmount:N0} som", $"garov {r.DepositAmount:N0} so'm");
                var rowText = new TextBlock
                {
                    Text = $"№{r.Number} · {string.Join(", ", r.Items.Select(i => i.Label))} · {r.DateFrom:dd.MM}–{r.DateTo:dd.MM} · {status} · {deposit}"
                           + (r.Penalty > 0 ? Tr.T($" · штраф {r.Penalty:N0}", $" · айып {r.Penalty:N0}", $" · penalty {r.Penalty:N0}", $" · ceza {r.Penalty:N0}", $" · jarima {r.Penalty:N0}") : ""),
                    FontSize = 13,
                    TextWrapping = TextWrapping.Wrap,
                };
                UseBrush(rowText, TextBlock.ForegroundProperty, r.IsOverdue ? "BrushDanger" : "BrushText");
                var row = new Border
                {
                    CornerRadius = new Avalonia.CornerRadius(8),
                    Padding = new Avalonia.Thickness(10, 6),
                    Child = rowText,
                };
                UseBrush(row, Border.BackgroundProperty, "BrushPanelSoft");
                _rentals.Children.Add(row);
            }
        }
        catch (Exception ex)
        {
            PosLogger.Log($"История клиента: прокат не загружен ({ex.Message}).", "WARNING");
        }
    }

    /// <summary>2026-10-22 (модалки, пакет 2): цвет — привязкой к ресурсу темы (меняется вместе с темой).</summary>
    private void UseBrush(Avalonia.AvaloniaObject target, Avalonia.AvaloniaProperty property, string key) =>
        target.Bind(property, (target is Control own ? own : this).GetResourceObservable(key));

    private void BuildColumns()
    {
        // 2026-11-12 (Д-5): ширины колонок — долями (раньше фиксированные 150+130+120+130+130 = 660 px и справа чек 372 px: на 1024 появлялась горизонтальная
        // прокрутка и колонка «Возврат» обрезалась). Теперь таблица делит доступную ширину; в узком окне длинный текст ячейки сокращается многоточием.
        void Add(string header, string path, double width)
        {
            _grid.Columns.Add(new DataGridTextColumn
            {
                Header = header,
                Width = new DataGridLength(width / 100, DataGridLengthUnitType.Star),
                MinWidth = 72,
                Binding = new Avalonia.Data.Binding(path),
            });
        }

        Add(Tr.T("Дата", "Күнү", "Date", "Tarih", "Sana"), nameof(PurchaseVm.DateText), 150);
        Add(Tr.T("№ чека", "Чек №", "Receipt no.", "Fiş no", "Chek №"), nameof(PurchaseVm.ReceiptText), 130);
        Add(Tr.T("Оплата", "Төлөм", "Payment", "Ödeme", "To'lov"), nameof(PurchaseVm.PaymentText), 120);
        Add(Tr.T("Сумма", "Суммасы", "Amount", "Tutar", "Summa"), nameof(PurchaseVm.AmountText), 130);
        Add(Tr.T("Возврат", "Кайтаруу", "Return", "İade", "Qaytarish"), nameof(PurchaseVm.ReturnMark), 130); // 2026-11-10: «↩ возвращён» / «↩ частично»
    }

    private async Task LoadAsync()
    {
        if (string.IsNullOrWhiteSpace(_clientId))
            return;

        _cts?.Cancel();
        var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        _cts = cts;

        _summary.Text = Tr.T("Загружаю покупки…", "Сатып алуулар жүктөлүүдө…", "Loading purchases…",
                             "Satın almalar yükleniyor…", "Xaridlar yuklanmoqda…");

        try
        {
            var sales = await App.SalesApi
                .PosSalesByClientAsync(_clientId, maxPages: 5, cts.Token)
                .ConfigureAwait(true);

            var rows = new List<PurchaseVm>();
            decimal total = 0;

            foreach (var sale in sales)
            {
                var amount = ReadAmount(sale);
                total += amount;
                rows.Add(new PurchaseVm
                {
                    SaleId = ReadString(sale, "id") ?? "",
                    DateText = ReadDate(sale),
                    ReceiptText = ReadReceiptNumber(sale) ?? ShortId(ReadString(sale, "id")),
                    PaymentText = DescribePayment(ReadString(sale, "payment_method")),
                    AmountText = amount.ToString("N2", CultureInfo.CurrentCulture) + " "
                                 + Tr.T("сом", "сом", "som", "som", "so'm"),
                    Status = ReadString(sale, "status"),
                    ReturnStatus = ReadString(sale, "return_status"),
                    PaymentMethod = ReadString(sale, "payment_method"),
                });
            }

            _grid.ItemsSource = rows;
            if (MarketSpheres.IsClothing && rows.Count > 0)
                _ = LoadSizesAsync(rows.Select(r => r.SaleId).Where(id => id.Length > 0).Take(30).ToList(), cts.Token);
            _summary.Text = rows.Count == 0
                ? Tr.T("Покупок пока нет.", "Азырынча сатып алуу жок.", "No purchases yet.",
                       "Henüz satın alma yok.", "Hozircha xaridlar yo'q.")
                : Tr.T("Покупок", "Сатып алуулар", "Purchases", "Satın alma", "Xaridlar")
                  + $": {rows.Count} · " + Tr.T("на сумму", "суммасы", "total", "toplam", "jami")
                  + $" {total:N2} " + Tr.T("сом", "сом", "som", "som", "so'm");
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _summary.Text = Tr.T("Не удалось загрузить покупки", "Сатып алууларды жүктөө мүмкүн болгон жок",
                "Could not load purchases", "Satın almalar yüklenemedi",
                "Xaridlarni yuklab bo'lmadi") + ": " + ServerOutageMonitor.FriendlyError(ex);
        }
    }

    private readonly TextBlock _sizes = new() { FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Avalonia.Thickness(0, 0, 0, 10), IsVisible = false };

    /// <summary>2026-10-06, исследование «Кассы для одежды» (О-05): «Клиент по телефону — в карточке история с размерами
    /// и подсказка «обычно берёт M / 44»». Список продаж размеров не содержит, поэтому читаются сами чеки (последние 30,
    /// через общий кеш чеков и ограничитель запросов). Возвращённое не считается: берётся то, что осталось у клиента.</summary>
    private async Task LoadSizesAsync(List<string> saleIds, CancellationToken ct)
    {
        var sizes = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var colors = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        using var gate = new SemaphoreSlim(4);
        var tasks = saleIds.Select(async id =>
        {
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                return await SaleDetailCache.GetAsync(id, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return default;
            }
            finally
            {
                gate.Release();
            }
        }).ToList();
        JsonElement[] details;
        try
        {
            details = await Task.WhenAll(tasks).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        foreach (var sale in details)
        {
            if (sale.ValueKind != JsonValueKind.Object || !sale.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
                continue;
            foreach (var it in items.EnumerateArray())
            {
                var size = ReadString(it, "variant_size")?.Trim() ?? "";
                var color = ReadString(it, "variant_color")?.Trim() ?? "";
                if (size.Length == 0 && color.Length == 0)
                    continue;
                var qtyText = ReadString(it, "returnable_qty") ?? ReadString(it, "quantity") ?? "1";
                var qty = double.TryParse(qtyText, NumberStyles.Any, CultureInfo.InvariantCulture, out var q) ? q : 1;
                if (qty <= 0)
                    continue;
                if (size.Length > 0)
                    sizes[size] = sizes.GetValueOrDefault(size) + qty;
                if (color.Length > 0)
                    colors[color] = colors.GetValueOrDefault(color) + qty;
            }
        }
        if (sizes.Count == 0 && colors.Count == 0)
            return;
        static string Join(Dictionary<string, double> d) =>
            string.Join(", ", d.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key).Take(6)
                .Select(kv => $"{kv.Key} — {NurMarketKassa.Services.MoneyText.Weight(kv.Value, "0.##")}"));
        var text = "";
        if (sizes.Count > 0)
        {
            // «Обычно берёт» — только когда один размер явно чаще остальных (42 и 44 по разу — не «обычно»).
            var ranked = sizes.OrderByDescending(kv => kv.Value).ToList();
            if (ranked.Count == 1 || ranked[0].Value > ranked[1].Value)
            {
                var usual = ranked[0].Key;
                text += Tr.T($"Обычно берёт размер {usual}. ", $"Көбүнчө {usual} өлчөмүн алат. ", $"Usually buys size {usual}. ", $"Genellikle {usual} beden alır. ", $"Odatda {usual} o'lchamni oladi. ");
            }
            text += Tr.T("Размеры: ", "Өлчөмдөр: ", "Sizes: ", "Bedenler: ", "O'lchamlar: ") + Join(sizes) + ". ";
        }
        if (colors.Count > 0)
            text += Tr.T("Цвета: ", "Түстөр: ", "Colours: ", "Renkler: ", "Ranglar: ") + Join(colors) + ".";
        _sizes.Text = text.Trim();
        _sizes.IsVisible = true;
    }

    /// <summary>Состав выбранного чека. Тем же построителем, что и предпросмотр в «Продажах», —
    /// чтобы бумага и экран совпадали.</summary>
    private async Task ShowReceiptAsync()
    {
        if (_grid.SelectedItem is not PurchaseVm row || string.IsNullOrWhiteSpace(row.SaleId))
        {
            _currentSale = null;
            _waybillButton.IsVisible = false;
            _returnButton.IsVisible = false;
            _returnsEdit.Hide(); // 2026-11-11
            _card = null;
            _paper.Content = null;
            _bar.IsVisible = false;
            _receiptNote.IsVisible = false;
            return;
        }

        UpdateReturnButton(row);
        _returnsEdit.Hide(); // 2026-11-11: у чека с возвратом — «Правка возвратов» по списку сервера
        if (row.ReturnMark.Length > 0)
            _ = _returnsEdit.LoadForAsync(row.SaleId, row.ReceiptText == "—" ? "" : row.ReceiptText);
        try
        {
            var sale = await App.SalesApi.PosSaleGetAsync(row.SaleId).ConfigureAwait(true);
            _currentSale = sale;
            _currentReceipt = row.ReceiptText == "—" ? ClientDocEditorWindow.ReceiptNumber(sale) : row.ReceiptText;
            _waybillButton.IsVisible = AppMode.IsOwner;
            // 2026-10-27: скидка и итог — теми же функциями, что в «Продажах» (SalesWindow.ReadSaleDiscount / ReadSaleTotal): раньше здесь
            // шло discount 0 / total null, и чек клиента мог не сходиться с чеком в «Продажах».
            _card = SaleReceiptCardData.Build(sale, row.ReceiptText == "—" ? null : row.ReceiptText,
                SalesWindow.ReadSaleDiscount(sale), SalesWindow.ReadSaleTotal(sale));
            _paper.Content = NurMarketKassa.AvaloniaHost.Services.SaleReceiptCardView.Build(_card);
            _bar.IsReady = true;
            _bar.IsVisible = true;
            _receiptNote.IsVisible = false;
        }
        catch (Exception ex)
        {
            _card = null;
            _paper.Content = null;
            _bar.IsVisible = false;
            _receiptNote.Text = Tr.T("Чек не загрузился", "Чек жүктөлгөн жок", "Could not load the receipt",
                "Fiş yüklenemedi", "Chek yuklanmadi") + ": " + ServerOutageMonitor.FriendlyError(ex);
            _receiptNote.IsVisible = true;
        }
    }

    /// <summary>2026-11-10: «Возврат» видна с правом «Возврат»; у чека, возвращённого целиком, — неактивна с подсказкой.</summary>
    private void UpdateReturnButton(PurchaseVm row)
    {
        _returnButton.IsVisible = ReturnSaleLauncher.CanReturn() && !row.SaleId.StartsWith("local", StringComparison.Ordinal);
        var full = ReturnSaleLauncher.IsFullyReturned(row.Status, row.ReturnStatus);
        _returnButton.IsEnabled = !full;
        ToolTip.SetTip(_returnButton, full ? ReturnSaleLauncher.FullyReturnedHint : null);
        Avalonia.Automation.AutomationProperties.SetName(_returnButton, ReturnSaleLauncher.ButtonText + " — " + row.ReceiptText);
    }

    private static decimal ReadAmount(JsonElement sale)
    {
        if (sale.ValueKind != JsonValueKind.Object || !sale.TryGetProperty("total", out var value))
            return 0m;

        return value.ValueKind switch
        {
            JsonValueKind.Number => value.TryGetDecimal(out var n) ? n : 0m,
            JsonValueKind.String => decimal.TryParse(value.GetString(), NumberStyles.Any,
                CultureInfo.InvariantCulture, out var s) ? s : 0m,
            _ => 0m,
        };
    }

    private static string ReadDate(JsonElement sale)
    {
        var raw = ReadString(sale, "created_at");
        return DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.None, out var when)
            ? when.LocalDateTime.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture)
            : "—";
    }

    /// <summary>Читаемый номер чека. Идентификатор продажи (GUID) сюда не годится — по той же
    /// причине, по которой он не печатается на чеке.</summary>
    private static string? ReadReceiptNumber(JsonElement sale)
    {
        foreach (var key in new[] { "receipt_number", "receipt_no", "check_number", "check_no", "sale_number", "number" })
        {
            var text = ReadString(sale, key);
            if (!string.IsNullOrWhiteSpace(text))
                return text.Trim();
        }

        return null;
    }

    /// <summary>Короткий номер чека из идентификатора продажи.
    ///
    /// Читаемого номера сервер по продажам не отдаёт вовсе (проверено запросом к API): в
    /// ответе есть только id-GUID. Окно «Продажи» подставляет порядковые номера, но они свои у
    /// каждой страницы списка и к конкретному чеку не привязаны — по такому номеру чек не
    /// найти. Первые восемь символов идентификатора, наоборот, у чека всегда одни и те же:
    /// их можно записать в тетрадь, назвать по телефону и найти этот же чек здесь.</summary>
    private static string ShortId(string? id)
    {
        var text = (id ?? "").Replace("-", "");
        return text.Length >= 8 ? text[..8].ToUpperInvariant() : "—";
    }

    private static string? ReadString(JsonElement element, string property)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(property, out var value))
            return null;

        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.GetRawText(),
            _ => null,
        };
    }

    private static string DescribePayment(string? method) => (method ?? "").Trim().ToLowerInvariant() switch
    {
        "cash" => Tr.T("Наличные", "Накталай", "Cash", "Nakit", "Naqd"),
        "transfer" or "card" or "qr" or "noncash" => Tr.T("Безнал", "Накталай эмес", "Cashless", "Nakitsiz", "Naqdsiz"), // 2026-11-29: qr — тоже безнал
        "debt" => Tr.T("В долг", "Карызга", "On credit", "Veresiye", "Qarzga"),
        "mixed" => Tr.T("Смешанная", "Аралаш", "Mixed", "Karışık", "Aralash"),
        // 2026-10-02: штраф по прокату сервер проводит продажей «Зачёт» (offset) — показывалось слово «offset».
        "offset" => Tr.T("Зачёт из залога", "Күрөөдөн эсептөө", "From deposit", "Depozitodan mahsup", "Garovdan hisob"),
        "" => "—",
        _ => method!,
    };

    private sealed class PurchaseVm
    {
        public string SaleId { get; init; } = "";
        public string DateText { get; init; } = "";
        public string ReceiptText { get; init; } = "";
        public string PaymentText { get; init; } = "";
        public string AmountText { get; init; } = "";
        // 2026-11-10: статус возврата и способ оплаты — для кнопки «Возврат» и пометки.
        public string? Status { get; init; }
        public string? ReturnStatus { get; init; }
        public string? PaymentMethod { get; init; }
        public bool IsDebt => NurMarketKassa.Services.SaleListFilter.IsDebtSale(new NurMarketKassa.Services.SaleListFilter.Row(default, 0m, PaymentMethod, Status, ReturnStatus, null, null));
        public string ReturnMark => ReturnSaleLauncher.ReturnMark(Status, ReturnStatus);
    }
}
