using NurMarketKassa.Core.Application;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views;

/// <summary>Полноэкранная версия истории списаний (по запросу пользователя, 2026-09-04) —
/// узкая панель на вкладке "Списание товара" в WarehouseWindow осталась для беглого просмотра,
/// а эта отдельная модалка даёт больше места, поиск и сводку. Источник данных тот же
/// WriteOffHistoryStore (локальный журнал этой кассы — API актов списания не отдаёт историю).</summary>
public partial class WriteOffHistoryWindow : Window
{
    private List<HistoryRow> _allRows = new();

    // 2026-12-04 (1.18.2, задача 2): период отчёта. Порядок — как кнопки; 0 — «Всё время» (как было до периодов).
    private int _period;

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
                if (chip.IsChecked != true)
                    return;
                _period = index;
                ApplyFilter(SearchBox.Text ?? "");
            };
            PeriodPanel.Children.Add(chip);
        }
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
        _allRows = local
            .Select(row => Row(row.ProductId, row.ProductName, row.Quantity, row.UnitCost, row.Reason, row.CashierName, row.CreatedAt))
            .ToList();

        ApplyFilter(SearchBox.Text ?? "");

        // 2026-12-04: у владельца к местному журналу добавляются списания всех касс компании (как на вкладке «Списание») — иначе итог за период пустой.
        if (AppMode.IsOwner && ProductActions.InventoryApi is { } api)
            Pending = MergeServerAsync(api, local.Select(r => (r.ProductId, r.ProductName, r.Quantity, r.UnitCost, r.Reason, r.CashierName, r.CreatedAt)).ToList());
    }

    private static HistoryRow Row(string productId, string name, double quantity, double? unitCost, string reason, string? cashier, DateTime createdAt)
    {
        // У записей до 2026-09-24 (и у серверных) себестоимости нет — берём текущую цену закупки товара.
        var cost = unitCost
            ?? LocalProductRepository.Instance.TryGetTileById(productId)?.PurchasePrice
            ?? 0;
        var ru = CultureInfo.GetCultureInfo("ru-RU");
        return new HistoryRow
        {
            ProductName = name,
            Quantity = quantity,
            QuantityText = NurMarketKassa.Services.MoneyText.Weight(quantity, "0.###"), // 2026-11-13 (Д-5): запятая (общий формат), было с точкой
            UnitCost = cost,
            UnitCostText = cost > 0 ? cost.ToString("N2", ru) : "—",
            Total = cost * quantity,
            TotalText = cost > 0 ? (cost * quantity).ToString("N2", ru) : "—",
            Reason = reason,
            CashierName = string.IsNullOrWhiteSpace(cashier) ? "—" : StaffNames.Show(cashier), // 2026-12-05
            When = createdAt == DateTime.MinValue ? DateTime.MinValue : createdAt.ToLocalTime(),
            DateText = createdAt == DateTime.MinValue ? "" : createdAt.ToLocalTime().ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture),
        };
    }

    private async System.Threading.Tasks.Task MergeServerAsync(NurMarketKassa.Services.Api.IInventoryApiService api,
        List<(string ProductId, string ProductName, double Quantity, double? UnitCost, string Reason, string? CashierName, DateTime CreatedAt)> local)
    {
        try
        {
            if (await api.ListActsAsync().ConfigureAwait(true) is not { } acts)
                return;
            var lines = WriteOffAct.ServerLines(acts).ToList();
            var own = local.Where(r => !lines.Any(s => WriteOffAct.IsSameWriteOff(s, r.ProductName, r.Quantity, r.CreatedAt.ToUniversalTime())))
                .Select(r => Row(r.ProductId, r.ProductName, r.Quantity, r.UnitCost, r.Reason, r.CashierName, r.CreatedAt));
            _allRows = lines.Select(s => Row(s.ProductId, s.Name, s.Quantity, null, s.Reason, s.Cashier, s.CreatedUtc))
                .Concat(own).OrderByDescending(r => r.When).ToList();
            ApplyFilter(SearchBox.Text ?? "");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Отчёт списаний: документы сервера не получены ({ex.Message}).", "WARNING");
        }
    }

    private void SearchBox_TextChanged(object? sender, TextChangedEventArgs e) =>
        ApplyFilter(SearchBox.Text ?? "");

    private void ApplyFilter(string query)
    {
        query = query.Trim();
        var now = DateTime.Now;
        var inPeriod = _period == 0 ? _allRows : _allRows.Where(r => InPeriod(r.When, _period, now)).ToList();
        var filtered = string.IsNullOrEmpty(query)
            ? inPeriod
            : inPeriod.Where(r =>
                SearchMatch.Matches(query, r.ProductName, r.Reason, r.CashierName)) // 2026-10-29: единый поиск
              .ToList();

        HistoryGrid.ItemsSource = filtered;
        EmptyText.IsVisible = filtered.Count == 0;

        var totalQty = filtered.Sum(r => r.Quantity);
        SummaryText.Text = string.Format(
            CultureInfo.InvariantCulture,
            Tr.T("Записей: {0} · Списано единиц: {1}", "Жазуулар: {0} · Эсептен чыгарылган бирдик: {1}", "Entries: {0} · Units written off: {1}", "Kayıt: {0} · Zayi edilen birim: {1}", "Yozuvlar: {0} · Hisobdan chiqarilgan birliklar: {1}"),
            filtered.Count,
            NurMarketKassa.Services.MoneyText.Weight(totalQty, "0.###")); // 2026-11-13 (Д-5): запятая (общий формат), было с точкой

        var ru = CultureInfo.GetCultureInfo("ru-RU");
        var totalCost = filtered.Sum(r => r.Total);
        TotalText.Text = Tr.T("Итого списано", "Жалпы эсептен чыгарылганы", "Total written off", "Toplam zayi edilen", "Jami hisobdan chiqarilgan")
            + (_period == 0 ? "" : " (" + PeriodTexts[_period].ToLower(CultureInfo.CurrentCulture) + ")")
            + $": {NurMarketKassa.Services.MoneyText.Weight(totalQty, "0.###")} "
            + Tr.T("ед.", "бирд.", "units", "birim", "birlik")
            + " · " + totalCost.ToString("N2", ru) + " " + Tr.T("сом", "сом", "som", "som", "so'm");
        ReasonsText.Text = string.Join("   ·   ", filtered
            .GroupBy(r => string.IsNullOrWhiteSpace(r.Reason) ? "—" : NurMarketKassa.Services.WriteOffAct.ReasonOnly(r.Reason)) // 2026-12-04: по причине, без комментария
            .OrderByDescending(g => g.Sum(r => r.Total))
            .Select(g => $"{g.Key}: {g.Sum(r => r.Total).ToString("N2", ru)}"));
    }

    private void Close_Click(object? sender, RoutedEventArgs e) => Close();

    private sealed class HistoryRow
    {
        public string ProductName { get; set; } = "";
        public double Quantity { get; set; }
        public string QuantityText { get; set; } = "";
        public double UnitCost { get; set; }
        public string UnitCostText { get; set; } = "";
        public double Total { get; set; }
        public string TotalText { get; set; } = "";
        public string Reason { get; set; } = "";
        public string CashierName { get; set; } = "";
        public string DateText { get; set; } = "";
        public DateTime When { get; set; }
    }
}
