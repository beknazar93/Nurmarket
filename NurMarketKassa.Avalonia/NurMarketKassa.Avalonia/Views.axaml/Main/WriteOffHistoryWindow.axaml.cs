using NurMarketKassa.Core.Application;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views;

/// <summary>Полноэкранная версия истории списаний (по запросу пользователя, 2026-09-04) —
/// узкая панель на вкладке "Списание товара" в WarehouseWindow осталась для беглого просмотра,
/// а эта отдельная модалка даёт больше места, поиск и сводку. Источник данных тот же
/// WriteOffHistoryStore (локальный журнал этой кассы — API актов списания не отдаёт историю).</summary>
public partial class WriteOffHistoryWindow : Window
{
    private List<HistoryRow> _allRows = new();
    private List<HistoryRow> _filtered = new();
    // 2026-12-06: отмеченные строки (по ключу) — переживают перечитывание списка (докачка списаний других касс) и смену фильтра.
    private readonly HashSet<string> _selectedKeys = new();
    private bool _syncing;

    // 2026-12-04 (1.18.2, задача 2): период отчёта. Порядок — как кнопки; 0 — «Всё время» (как было до периодов).
    // 2026-12-06: -1 — период задан датами «с — по» (кнопки не нажаты).
    private int _period;
    private DateTime? _from, _to;
    private string? _reasonKey;

    /// <summary>Догрузка списаний других касс (только программа владельца) — проверки ждут её.</summary>
    public System.Threading.Tasks.Task Pending { get; private set; } = System.Threading.Tasks.Task.CompletedTask;

    private static string[] PeriodTexts => new[]
    {
        Tr.T("Всё время", "Бардык убакыт", "All time", "Tüm zamanlar", "Butun davr"),
        Tr.T("Сегодня", "Бүгүн", "Today", "Bugün", "Bugun"),
        Tr.T("7 дней", "7 күн", "7 days", "7 gün", "7 kun"),
        Tr.T("Этот месяц", "Ушул ай", "This month", "Bu ay", "Shu oy"),
        Tr.T("Прошлый месяц", "Өткөн ай", "Last month", "Geçen ay", "O'tgan oy"),
    };

    /// <summary>Попадает ли местное время записи в период (номер — как в кнопках).</summary>
    public static bool InPeriod(DateTime local, int period, DateTime now)
    {
        var today = now.Date;
        var month = new DateTime(today.Year, today.Month, 1);
        return period switch
        {
            1 => local.Date == today,
            2 => local.Date > today.AddDays(-7) && local.Date <= today,
            3 => local >= month && local < month.AddMonths(1),
            4 => local >= month.AddMonths(-1) && local < month,
            _ => true,
        };
    }

    /// <summary>2026-12-06: даты «с — по» для кнопки периода (те же границы, что у <see cref="InPeriod"/>); нет границ — «Всё время».</summary>
    public static (DateTime? From, DateTime? To) PeriodRange(int period, DateTime now)
    {
        var today = now.Date;
        var month = new DateTime(today.Year, today.Month, 1);
        return period switch
        {
            1 => (today, today),
            2 => (today.AddDays(-6), today),
            3 => (month, month.AddMonths(1).AddDays(-1)),
            4 => (month.AddMonths(-1), month.AddDays(-1)),
            _ => (null, null),
        };
    }

    public WriteOffHistoryWindow()
    {
        InitializeComponent();
        var texts = PeriodTexts;
        for (var i = 0; i < texts.Length; i++)
        {
            var index = i;
            var chip = new RadioButton { GroupName = "writeoff-period", Content = texts[i], IsChecked = i == 0, Margin = new Avalonia.Thickness(0, 0, 8, 0), MinHeight = 44, Tag = "writeoff-period" };
            chip.Classes.Add("modal-seg");
            chip.IsCheckedChanged += (_, _) =>
            {
                if (chip.IsChecked != true || _syncing)
                    return;
                _period = index;
                (_from, _to) = PeriodRange(index, DateTime.Now);
                SyncPickers();
                ApplyFilter();
            };
            PeriodPanel.Children.Add(chip);
        }

        // 2026-12-06: подписи фильтра, «Excel» / «Word», «Выбрать все» над таблицей.
        FromLabel.Text = Tr.T("С", "Башталышы", "From", "Başlangıç", "Boshlanishi");
        ToLabel.Text = Tr.T("по", "аягы", "to", "bitiş", "tugashi");
        Avalonia.Automation.AutomationProperties.SetName(DateFromPicker, Tr.T("Период: с даты", "Мезгил: башталган күн", "Period: from date", "Dönem: başlangıç tarihi", "Davr: boshlanish sanasi"));
        Avalonia.Automation.AutomationProperties.SetName(DateToPicker, Tr.T("Период: по дату", "Мезгил: аякталган күн", "Period: to date", "Dönem: bitiş tarihi", "Davr: tugash sanasi"));
        Avalonia.Automation.AutomationProperties.SetName(ReasonBox, Tr.T("Причина списания", "Эсептен чыгаруу себеби", "Write-off reason", "Zayiat nedeni", "Hisobdan chiqarish sababi"));
        ExcelButton.Content = "Excel";
        WordButton.Content = "Word";
        var exportTip = Tr.T("Выгрузит отмеченные строки; если ничего не отмечено — все строки по фильтру.", "Белгиленген саптарды чыгарат; эч нерсе белгиленбесе — чыпка боюнча бардык саптар.",
            "Exports the ticked rows; if none are ticked — all rows of the filter.", "İşaretli satırları aktarır; hiçbiri işaretli değilse — filtredeki tüm satırlar.", "Belgilangan qatorlarni chiqaradi; hech narsa belgilanmagan bo'lsa — filtrdagi barcha qatorlar.");
        ToolTip.SetTip(ExcelButton, exportTip);
        ToolTip.SetTip(WordButton, exportTip);
        Avalonia.Automation.AutomationProperties.SetName(ExcelButton, "Excel");
        Avalonia.Automation.AutomationProperties.SetName(WordButton, "Word");
        DateFromPicker.DisplayDateEnd = DateToPicker.DisplayDateEnd = DateTime.Today;
        SelectAllBox.Content = Tr.T("Выбрать все", "Баарын тандоо", "Select all", "Tümünü seç", "Hammasini tanlash");
        Avalonia.Automation.AutomationProperties.SetName(SelectAllBox, Tr.T("Выбрать все строки", "Бардык саптарды тандоо", "Select all rows", "Tüm satırları seç", "Barcha qatorlarni tanlash"));
        SelectAllBox.Click += (_, _) => SetAllSelected(SelectAllBox.IsChecked == true);
        // Подписи колонок цены и суммы: короткие и с переносом по словам (на 1024×600 длинные не помещались), а по какой цене считано — в итоге внизу и в файле.
        static TextBlock Head(string text) => new() { Text = text, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        HistoryGrid.Columns[3].Header = Head(Tr.T("Кол-во", "Саны", "Qty", "Adet", "Soni"));
        HistoryGrid.Columns[4].Header = Head(WriteOffReport.UnitCostHeader);
        HistoryGrid.Columns[5].Header = Head(WriteOffReport.TotalHeader);
        FillReasons();
        // 2026-12-06 (волна 4): отменённый акт — строка бледная (название и причина ещё и зачёркнуты).
        CancelActButton.Content = Tr.T("Отменить акт", "Актыны жокко чыгаруу", "Cancel document", "Belgeyi iptal et", "Hujjatni bekor qilish");
        CancelActButton.IsVisible = StockActCancelFlow.CanOffer;
        ToolTip.SetTip(CancelActButton, Tr.T("Отметьте строку акта: акт отменится и остатки вернутся. Только владелец и администратор, не позже 7 суток.", "Актынын сабын белгилеңиз: акт жокко чыгарылып, калдык кайтат. Ээси жана администратор гана, 7 суткадан кечиктирбей.",
            "Tick a row of the document: it is cancelled and the stock is restored. Owner and administrator only, within 7 days.", "Belgenin satırını işaretleyin: belge iptal edilir ve stok geri döner. Yalnızca sahip ve yönetici, 7 gün içinde.", "Hujjat qatorini belgilang: hujjat bekor qilinib, qoldiq qaytadi. Faqat egasi va administrator, 7 sutka ichida.")); // 2026-12-07
        Avalonia.Automation.AutomationProperties.SetName(CancelActButton, Tr.T("Отменить акт", "Актыны жокко чыгаруу", "Cancel document", "Belgeyi iptal et", "Hujjatni bekor qilish"));
        HistoryGrid.LoadingRow += (_, args) => args.Row.Opacity = args.Row.DataContext is HistoryRow { Data.Cancelled: true } ? 0.5 : 1;
    }

    public static void Open(Window? owner)
    {
        // 2026-11-19 (список владельца, п. 7): одно окно на программу.
        NurMarketKassa.AvaloniaHost.Views.Dialogs.WindowSingleton.ShowOnce(owner, () => new WriteOffHistoryWindow());
    }

    private void Window_Loaded(object? sender, RoutedEventArgs e) => LoadHistory();

    private void LoadHistory()
    {
        var local = WriteOffHistoryStore.LoadReport(5000);
        SetRows(local.Select(row => Make(row.ProductId, row.ProductName, row.Quantity, row.UnitCost, row.Reason, row.CashierName, row.CreatedAt)));

        // 2026-12-04: у владельца к местному журналу добавляются списания всех касс компании (как на вкладке «Списание») — иначе итог за период пустой.
        if (AppMode.IsOwner && ProductActions.InventoryApi is { } api)
            Pending = MergeServerAsync(api, local.Select(r => (r.ProductId, r.ProductName, r.Quantity, r.UnitCost, r.Reason, r.CashierName, r.CreatedAt)).ToList(), addOthers: true);
        // 2026-12-06 (волна 4): администратор на кассе списания других касс не получает (как раньше), но отменённые акты своей кассы видит зачёркнутыми и без суммы.
        else if (StockActCancelFlow.CanOffer && ProductActions.InventoryApi is { } adminApi)
            Pending = MergeServerAsync(adminApi, local.Select(r => (r.ProductId, r.ProductName, r.Quantity, r.UnitCost, r.Reason, r.CashierName, r.CreatedAt)).ToList(), addOthers: false);
    }

    /// <summary>Строка отчёта. 2026-12-06: себестоимость — записанная при списании; у записей до 2026-09-24 и у серверных — текущая закупочная цена товара; нет ни той ни другой — null
    /// («—» в таблице, не 0 и не в итоге).</summary>
    private static WriteOffReportRow Make(string productId, string name, double quantity, double? unitCost, string reason, string? cashier, DateTime createdAt, WriteOffAct.ServerLine? server = null)
    {
        var purchase = LocalProductRepository.Instance.TryGetTileById(productId)?.PurchasePrice;
        double? cost = unitCost is > 0 ? unitCost : purchase is > 0 ? purchase : null;
        return new WriteOffReportRow(productId, name, quantity, cost, reason,
            string.IsNullOrWhiteSpace(cashier) ? "—" : StaffNames.Show(cashier), // 2026-12-05
            createdAt == DateTime.MinValue ? DateTime.MinValue : createdAt.ToLocalTime(), server?.ActId ?? "", server?.Cancelled == true, CancelNoteOf(server));
    }

    /// <summary>2026-12-06 (волна 4): «Отменён 06.12.2026, Иванов» для строки отменённого акта.</summary>
    private static string CancelNoteOf(WriteOffAct.ServerLine? server)
    {
        if (server is not { Cancelled: true })
            return "";
        var when = server.CancelledUtc is { } w && w != DateTime.MinValue ? " " + w.ToLocalTime().ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) : "";
        var who = string.IsNullOrWhiteSpace(server.CancelledBy) ? "" : ", " + StaffNames.Show(server.CancelledBy);
        return Tr.T("Отменён", "Жокко чыгарылды", "Cancelled", "İptal edildi", "Bekor qilindi") + when + who;
    }

    private void SetRows(IEnumerable<WriteOffReportRow> rows)
    {
        _allRows = rows.Select(r => new HistoryRow(r, this) { Selected = false }).ToList();
        foreach (var row in _allRows)
            row.LoadSelected(_selectedKeys.Contains(row.Key));
        FillReasons();
        ApplyFilter();
    }

    private async System.Threading.Tasks.Task MergeServerAsync(NurMarketKassa.Services.Api.IInventoryApiService api,
        List<(string ProductId, string ProductName, double Quantity, double? UnitCost, string Reason, string? CashierName, DateTime CreatedAt)> local, bool addOthers)
    {
        try
        {
            if (await api.ListActsAsync().ConfigureAwait(true) is not { } acts)
                return;
            // 2026-12-06 (волна 4): отменённые акты приходят помеченными (зачёркнуты, в итоги не входят); местная запись, совпавшая с актом сервера, берёт его номер и отметку.
            var lines = WriteOffAct.ServerLines(acts, includeCancelled: true).ToList();
            var own = local.Select(r => (Row: r, Match: lines.FirstOrDefault(s => WriteOffAct.IsSameWriteOff(s, r.ProductName, r.Quantity, r.CreatedAt.ToUniversalTime()))))
                .Where(x => x.Match is null || !addOthers)
                .Select(x => Make(x.Row.ProductId, x.Row.ProductName, x.Row.Quantity, x.Row.UnitCost, x.Row.Reason, x.Row.CashierName, x.Row.CreatedAt, x.Match));
            var others = addOthers ? lines.Select(s => Make(s.ProductId, s.Name, s.Quantity, null, s.Reason, s.Cashier, s.CreatedUtc, s)) : Enumerable.Empty<WriteOffReportRow>();
            SetRows(others.Concat(own).OrderByDescending(r => r.When));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Отчёт списаний: документы сервера не получены ({ex.Message}).", "WARNING");
        }
    }

    private void SearchBox_TextChanged(object? sender, TextChangedEventArgs e) => ApplyFilter();

    private void ReasonBox_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_syncing)
            return;
        _reasonKey = ReasonBox.SelectedIndex > 0 ? ReasonBox.SelectedItem as string : null;
        ApplyFilter();
    }

    /// <summary>Даты «с — по» руками: кнопки периода отпускаются, фильтр — по датам; «по» раньше «с» — вторая дата подтягивается (как в «Истории чеков»).</summary>
    private void CustomDate_Changed(object? sender, SelectionChangedEventArgs e)
    {
        if (_syncing)
            return;
        var from = DateFromPicker.SelectedDate;
        var to = DateToPicker.SelectedDate;
        // 2026-12-06 (живая проверка): поле дат сообщает о смене и после подстановки периода кнопкой (событие приходит позже защёлки _syncing) — это не ручной ввод:
        // даты те же, что уже в фильтре, — кнопка периода остаётся выбранной.
        if (from?.Date == _from?.Date && to?.Date == _to?.Date)
            return;
        if (from is { } f && to is { } t && t < f)
        {
            if (ReferenceEquals(sender, DateFromPicker))
                to = f;
            else
                from = t;
        }
        _from = from;
        _to = to;
        _period = -1;
        _syncing = true;
        try
        {
            foreach (var chip in PeriodPanel.Children.OfType<RadioButton>())
                chip.IsChecked = false;
        }
        finally
        {
            _syncing = false;
        }
        SyncPickers();
        ApplyFilter();
    }

    private void SyncPickers()
    {
        _syncing = true;
        try
        {
            DateFromPicker.SelectedDate = _from;
            DateToPicker.SelectedDate = _to;
        }
        finally
        {
            _syncing = false;
        }
    }

    /// <summary>Список причин — те, что есть в данных; выбранная остаётся, если она ещё есть.</summary>
    private void FillReasons()
    {
        var reasons = WriteOffReport.Reasons(_allRows.Select(r => r.Data));
        _syncing = true;
        try
        {
            ReasonBox.Items.Clear();
            ReasonBox.Items.Add(Tr.T("Все причины", "Бардык себептер", "All reasons", "Tüm nedenler", "Barcha sabablar"));
            foreach (var reason in reasons)
                ReasonBox.Items.Add(reason);
            var index = _reasonKey is null ? 0 : reasons.FindIndex(r => string.Equals(r, _reasonKey, StringComparison.OrdinalIgnoreCase)) + 1;
            if (index <= 0)
                _reasonKey = null;
            ReasonBox.SelectedIndex = Math.Max(0, index);
        }
        finally
        {
            _syncing = false;
        }
    }

    private void ApplyFilter()
    {
        var visible = new HashSet<WriteOffReportRow>(WriteOffReport.Filter(_allRows.Select(r => r.Data), _from, _to, SearchBox.Text, _reasonKey), ReferenceEqualityComparer.Instance);
        _filtered = _allRows.Where(r => visible.Contains(r.Data)).ToList();

        HistoryGrid.ItemsSource = _filtered;
        EmptyText.IsVisible = _filtered.Count == 0;
        RefreshTotals();
    }

    /// <summary>Сводка, «Итого» и отметки: пересчитываются при смене фильтра и при каждом флажке.</summary>
    private void RefreshTotals()
    {
        var filtered = _filtered.Select(r => r.Data).ToList();
        var ru = CultureInfo.GetCultureInfo("ru-RU");
        var totalQty = WriteOffReport.TotalQuantity(filtered);
        var picked = _filtered.Where(r => r.Selected && !r.Data.Cancelled).ToList();
        var exportText = picked.Count > 0
            ? Tr.T($"Выгрузка: отмеченные ({picked.Count})", $"Чыгаруу: белгиленгендер ({picked.Count})", $"Export: ticked rows ({picked.Count})", $"Aktarım: işaretliler ({picked.Count})", $"Chiqarish: belgilanganlar ({picked.Count})")
              + (WriteOffReport.TotalCost(picked.Select(r => r.Data)) is { } pickedSum ? " · " + pickedSum.ToString("N2", ru) + " " + ReportLabels.Currency : "")
            : Tr.T($"Выгрузка: все по фильтру ({_filtered.Count})", $"Чыгаруу: чыпка боюнча бардыгы ({_filtered.Count})", $"Export: all rows of the filter ({_filtered.Count})", $"Aktarım: filtredeki tümü ({_filtered.Count})", $"Chiqarish: filtr bo'yicha hammasi ({_filtered.Count})");
        SummaryText.Text = string.Format(
            CultureInfo.InvariantCulture,
            Tr.T("Записей: {0} · Списано единиц: {1}", "Жазуулар: {0} · Эсептен чыгарылган бирдик: {1}", "Entries: {0} · Units written off: {1}", "Kayıt: {0} · Zayi edilen birim: {1}", "Yozuvlar: {0} · Hisobdan chiqarilgan birliklar: {1}"),
            _filtered.Count,
            NurMarketKassa.Services.MoneyText.Weight(totalQty, "0.###")) // 2026-11-13 (Д-5): запятая (общий формат), было с точкой
            + " · " + exportText;

        var totalCost = WriteOffReport.TotalCost(filtered);
        var unknown = WriteOffReport.UnknownCostCount(filtered);
        var periodLabel = _period > 0 ? PeriodTexts[_period].ToLower(CultureInfo.CurrentCulture) : _period < 0 ? WriteOffReport.PeriodText(_from, _to) : "";
        TotalText.Text = Tr.T("Итого списано", "Жалпы эсептен чыгарылганы", "Total written off", "Toplam zayi edilen", "Jami hisobdan chiqarilgan")
            + (periodLabel.Length == 0 ? "" : " (" + periodLabel + ")")
            + $": {NurMarketKassa.Services.MoneyText.Weight(totalQty, "0.###")} "
            + Tr.T("ед.", "бирд.", "units", "birim", "birlik")
            + " · " + (totalCost is { } sum ? sum.ToString("N2", ru) + " " + Tr.T("сом", "сом", "som", "som", "so'm") : "—")
            + " " + Tr.T("(по закупочной цене)", "(сатып алуу баасы боюнча)", "(at purchase price)", "(alış fiyatıyla)", "(xarid narxida)")
            + (unknown > 0 ? Tr.T($" · без цены: {unknown}", $" · баасы жок: {unknown}", $" · no price: {unknown}", $" · fiyatsız: {unknown}", $" · narxsiz: {unknown}") : "");
        ReasonsText.Text = string.Join("   ·   ", _filtered
            .Where(r => !r.Data.Cancelled) // 2026-12-06: отменённые акты в разбивку по причинам не входят
            .GroupBy(r => string.IsNullOrWhiteSpace(r.Data.Reason) ? "—" : r.Data.ReasonKey) // 2026-12-04: по причине, без комментария
            .OrderByDescending(g => g.Sum(r => r.Data.Total ?? 0))
            .Select(g => $"{g.Key}: {(WriteOffReport.TotalCost(g.Select(r => r.Data)) is { } s ? s.ToString("N2", ru) : "—")}"));

        _syncing = true;
        try
        {
            SelectAllBox.IsChecked = _filtered.Count > 0 && _filtered.All(r => r.Selected);
            SelectAllBox.IsEnabled = _filtered.Count > 0;
        }
        finally
        {
            _syncing = false;
        }
    }

    private void SetAllSelected(bool selected)
    {
        if (_syncing)
            return;
        foreach (var row in _filtered)
            row.Selected = selected;
    }

    private void OnRowToggled(HistoryRow row)
    {
        if (row.Selected)
            _selectedKeys.Add(row.Key);
        else
            _selectedKeys.Remove(row.Key);
        RefreshTotals();
    }

    // ── Excel и Word ──

    /// <summary>Что выгружать: отмеченные строки из показанных; если ничего не отмечено — все показанные (по фильтру).</summary>
    public List<WriteOffReportRow> ExportRows()
    {
        var picked = _filtered.Where(r => r.Selected).ToList();
        return (picked.Count > 0 ? picked : _filtered).Select(r => r.Data).Where(r => !r.Cancelled).ToList(); // 2026-12-06: отменённые акты в файл не попадают
    }

    /// <summary>2026-12-06: строка фильтров для шапки файла — причина, поиск, отмеченные строки или «все по фильтру».</summary>
    public string FilterLine() =>
        WriteOffReport.FilterLine(_reasonKey, SearchBox.Text, _filtered.Count(r => r.Selected), _filtered.Count);

    private async void ExportExcel_Click(object? sender, RoutedEventArgs e) => await ExportAsync(word: false).ConfigureAwait(true);

    private async void ExportWord_Click(object? sender, RoutedEventArgs e) => await ExportAsync(word: true).ConfigureAwait(true);

    private async Task ExportAsync(bool word)
    {
        // 2026-12-23: аудит владельца №3 — право «Выгрузка отчётов» во всех выгрузках отчётов.
        if (!NurMarketKassa.AvaloniaHost.Services.FuncRightGate.Allow(this, NurMarketKassa.Services.FuncRights.ExportReports))
            return;
        try
        {
            if (!TariffGate.CanUseAnalyticsExport)
            {
                Message(TariffGate.AnalyticsExportLockedMessage);
                return;
            }
            var rows = ExportRows();
            if (rows.Count == 0)
            {
                Message(Tr.T("Выгружать пока нечего: список пуст.", "Чыгара турган нерсе жок: тизме бош.", "Nothing to export yet: the list is empty.", "Henüz aktarılacak bir şey yok: liste boş.", "Hozircha chiqariladigan narsa yo'q: ro'yxat bo'sh."));
                return;
            }
            var shop = ReportShopName.Current;
            var extension = word ? "docx" : "xlsx";
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = word
                    ? Tr.T("Сохранить в Word", "Word'го сактоо", "Save to Word", "Word olarak kaydet", "Word'ga saqlash")
                    : Tr.T("Сохранить в Excel", "Excel'ге сактоо", "Save to Excel", "Excel olarak kaydet", "Excel'ga saqlash"),
                SuggestedFileName = word ? WriteOffReport.SuggestWordName(_from, _to, shop) : WriteOffReport.SuggestExcelName(rows, _from, _to, shop),
                FileTypeChoices = [new FilePickerFileType(word ? "Word" : "Excel") { Patterns = [$"*.{extension}"] }],
            }).ConfigureAwait(true);
            if (file is null)
                return;
            var path = ExportFileBridge.PathFor(file);
            var from = _from;
            var to = _to;
            var filterLine = FilterLine(); // 2026-12-06: выбранные фильтры — отдельной строкой в шапке файла
            await Task.Run(() =>
            {
                if (word)
                    WriteOffReport.ExportToWord(path, rows, from, to, shop, filterLine);
                else
                    WriteOffReport.ExportToExcel(path, rows, from, to, shop, filterLine);
            }).ConfigureAwait(true);
            path = await ExportFileBridge.CompleteAsync(file, path).ConfigureAwait(true);
            Message(Tr.T($"Файл сохранён: {path}", $"Файл сакталды: {path}", $"File saved: {path}", $"Dosya kaydedildi: {path}", $"Fayl saqlandi: {path}"));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"История списаний: выгрузка не удалась: {ex}", "WARNING");
            Message(Tr.T("Не удалось сохранить файл: ", "Файлды сактоо мүмкүн болгон жок: ", "Could not save the file: ", "Dosya kaydedilemedi: ", "Faylni saqlab bo'lmadi: ")
                + ServerOutageMonitor.FriendlyError(ex));
        }
    }

    private void Message(string text) =>
        PosMessageBox.Show(this, text, Title ?? "", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);

    /// <summary>2026-12-06 (ТЗ «Склад лучше UMAG», волна 4; решение владельца — владелец и администратор): «Отменить акт» по отмеченной строке. Акт берётся из строки (номер с сервера)
    /// или находится по товару, количеству и времени среди актов сервера; дальше — общий путь с причиной и обратным актом.</summary>
    private async void CancelAct_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            var picked = _filtered.Where(r => r.Selected).ToList();
            if (picked.Count == 0)
            {
                Message(Tr.T("Отметьте строку акта, который нужно отменить.", "Жокко чыгара турган актынын сабын белгилеңиз.", "Tick a row of the document you want to cancel.", "İptal etmek istediğiniz belgenin satırını işaretleyin.", "Bekor qilmoqchi bo'lgan hujjat qatorini belgilang."));
                return;
            }
            if (picked.Any(r => r.Data.Cancelled))
            {
                Message(StockActReversal.AlreadyText());
                return;
            }
            var ids = picked.Select(r => r.Data.ActId).Where(id => id.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var unresolved = picked.Where(r => r.Data.ActId.Length == 0).ToList();
            if (unresolved.Count > 0)
            {
                if (ProductActions.InventoryApi is not { } api)
                {
                    Message(StockActReversal.NotFoundText());
                    return;
                }
                NurMarketKassa.Services.Api.InventoryApiService.InvalidateActsCache();
                if (await api.ListActsAsync().ConfigureAwait(true) is not { } acts)
                {
                    Message(Tr.T("Не удалось получить акты с сервера — ничего не отменено.", "Актыларды серверден алуу мүмкүн болгон жок — эч нерсе жокко чыгарылган жок.", "Could not get the documents from the server — nothing was cancelled.", "Belgeler sunucudan alınamadı — hiçbir şey iptal edilmedi.", "Hujjatlarni serverdan olib bo'lmadi — hech narsa bekor qilinmadi."));
                    return;
                }
                var lines = WriteOffAct.ServerLines(acts, includeCancelled: true).ToList();
                foreach (var row in unresolved)
                {
                    var match = row.Data.When == DateTime.MinValue ? null : lines.FirstOrDefault(s => WriteOffAct.IsSameWriteOff(s, row.Data.ProductName, row.Data.Quantity, row.Data.When.ToUniversalTime()));
                    if (match is null)
                    {
                        Message(Tr.T("Этого списания нет среди актов сервера: оно записано без связи и ещё не отправлено, либо сделано не актом. Отменить его здесь нельзя.",
                            "Бул эсептен чыгаруу сервердин актыларында жок: байланышсыз жазылган жана али жөнөтүлө элек, же акт менен жасалган эмес. Аны бул жерден жокко чыгаруу мүмкүн эмес.",
                            "This write-off is not among the server documents: it was recorded offline and not sent yet, or was not made as a document. It cannot be cancelled here.",
                            "Bu düşüm sunucu belgeleri arasında yok: bağlantısız kaydedildi ve henüz gönderilmedi ya da belge olarak yapılmadı. Burada iptal edilemez.",
                            "Bu hisobdan chiqarish server hujjatlari orasida yo'q: aloqasiz yozilgan va hali yuborilmagan yoki hujjat sifatida qilinmagan. Uni bu yerda bekor qilib bo'lmaydi."));
                        return;
                    }
                    if (match.Cancelled)
                    {
                        Message(StockActReversal.AlreadyText());
                        return;
                    }
                    if (!ids.Contains(match.ActId, StringComparer.OrdinalIgnoreCase))
                        ids.Add(match.ActId);
                }
            }
            if (ids.Count != 1)
            {
                Message(Tr.T("Отмечены строки разных актов — отменяйте по одному акту: отметьте строки только одного.", "Ар кандай актылардын саптары белгиленген — актыларды бирден жокко чыгарыңыз: бирөөнүн гана саптарын белгилеңиз.",
                    "Rows of different documents are ticked — cancel one document at a time: tick rows of one only.", "Farklı belgelerin satırları işaretli — belgeleri tek tek iptal edin: yalnızca birinin satırlarını işaretleyin.",
                    "Turli hujjatlar qatorlari belgilangan — hujjatlarni birma-bir bekor qiling: faqat bittasining qatorlarini belgilang."));
                return;
            }
            if (await StockActCancelFlow.RunAsync(this, ids).ConfigureAwait(true))
            {
                _selectedKeys.Clear();
                LoadHistory();
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"История списаний: отмена акта не удалась: {ex}", "WARNING");
            Message(Tr.T("Акт не отменён: ", "Акт жокко чыгарылган жок: ", "The document was not cancelled: ", "Belge iptal edilmedi: ", "Hujjat bekor qilinmadi: ") + ServerOutageMonitor.FriendlyError(ex));
        }
    }

    private void Close_Click(object? sender, RoutedEventArgs e) => Close();

    private sealed class HistoryRow : INotifyPropertyChanged
    {
        private readonly WriteOffHistoryWindow _owner;
        private bool _selected;

        public HistoryRow(WriteOffReportRow data, WriteOffHistoryWindow owner)
        {
            Data = data;
            _owner = owner;
            var ru = CultureInfo.GetCultureInfo("ru-RU");
            QuantityText = NurMarketKassa.Services.MoneyText.Weight(data.Quantity, "0.###"); // 2026-11-13 (Д-5): запятая (общий формат), было с точкой
            UnitCostText = data.UnitCost is > 0 ? data.UnitCost.Value.ToString("N2", ru) : "—";
            TotalText = data.Total is { } total ? total.ToString("N2", ru) : "—"; // 2026-12-06: цены нет — «—», не 0
            DateText = data.When == DateTime.MinValue ? "" : data.When.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture);
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        public WriteOffReportRow Data { get; }
        public string ProductName => Data.ProductName;
        /// <summary>2026-12-06 (волна 4): причина и, у отменённого акта, «Отменён дата, кто».</summary>
        public string ReasonText => Data.CancelNote.Length == 0 ? Data.Reason : Data.CancelNote + (Data.Reason.Length == 0 ? "" : " · " + Data.Reason);
        public Avalonia.Media.TextDecorationCollection? Decorations => Data.Cancelled ? Avalonia.Media.TextDecorations.Strikethrough : null;
        public double Quantity => Data.Quantity;
        public string QuantityText { get; }
        public string UnitCostText { get; }
        public string TotalText { get; }
        public string Reason => Data.Reason;
        public string CashierName => Data.Cashier;
        public string DateText { get; }
        public DateTime When => Data.When;

        /// <summary>Ключ строки для запоминания отметки при перечитывании списка.</summary>
        public string Key => string.Join("|", Data.When.Ticks, Data.ProductId, Data.ProductName, Data.Quantity.ToString("R", CultureInfo.InvariantCulture), Data.Reason);

        public bool Selected
        {
            get => _selected;
            set
            {
                if (_selected == value)
                    return;
                _selected = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Selected)));
                _owner.OnRowToggled(this);
            }
        }

        /// <summary>Отметка при создании строки — без пересчёта итогов (их считает вызывающий).</summary>
        public void LoadSelected(bool value) => _selected = value;
    }
}
