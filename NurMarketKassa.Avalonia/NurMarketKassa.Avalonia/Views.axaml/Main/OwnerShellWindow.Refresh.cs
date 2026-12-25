using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Shapes;
using Path = Avalonia.Controls.Shapes.Path;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views.Analytics;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Core.Contracts;
using ChartPalette = NurMarketKassa.Core.Application.ChartPalette;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Services.Lan;

namespace NurMarketKassa.AvaloniaHost.Views;

// 2026-11-06: В15 — часть класса OwnerShellWindow (разбор огромного файла на partial-файлы), логика не менялась; остальное — OwnerShellWindow.axaml.cs
public partial class OwnerShellWindow
{
    private (DateTime From, DateTime To) CurrentRange()
    {
        var today = ServerClock.Today;
        return _period switch
        {
            // 2026-10-20: аудит владельца — «Неделя» была с понедельника (20 447 при 97 242 за 7 дней в других окнах).
            // Теперь общее правило PeriodRange: неделя = 7 дней включая сегодня, месяц — с 1-го числа.
            "week" => (PeriodRange.WeekFrom(today), today),
            "month" => (PeriodRange.MonthFrom(today), today),
            "custom" => (_customFrom.Date, _customTo.Date),
            _ => (today, today),
        };
    }

    /// <summary>С чем сравнивать: вчера; те же дни прошлой недели; те же числа прошлого месяца.</summary>
    private (DateTime From, DateTime To) PreviousRange(DateTime from, DateTime to)
    {
        // 2026-11-13 (Л-13): «Год назад» — те же даты год назад (одни правила с отчётом «Кассиры и часы», OwnerReportsMath).
        if (_compareYear)
            return NurMarketKassa.Services.OwnerReportsMath.ComparePeriod(from, to, NurMarketKassa.Services.OwnerReportsMath.PeriodKind.Custom, NurMarketKassa.Services.OwnerReportsMath.CompareBase.YearAgo);
        var days = (to - from).Days;
        switch (_period)
        {
            case "week":
                return (from.AddDays(-7), from.AddDays(-7 + days));
            case "month":
            {
                var prevFrom = from.AddMonths(-1);
                var lastDay = DateTime.DaysInMonth(prevFrom.Year, prevFrom.Month) - 1;
                return (prevFrom, prevFrom.AddDays(Math.Min(days, lastDay)));
            }
            case "custom":
                // Свои даты — с таким же по длине периодом прямо перед ними.
                return (from.AddDays(-(days + 1)), from.AddDays(-1));
            default:
                return (from.AddDays(-1), to.AddDays(-1));
        }
    }

    /// <summary>Карточки прошлого периода для сравнения: итоги периода сервера (analytics/market/summary/, ТЗ ч.12, п. 3.7),
    /// а если сервер их не отдаёт — карточки полного отчёта, как раньше.</summary>
    private static async Task<JsonElement?> PreviousCardsAsync(DateTime from, DateTime to, CancellationToken ct)
    {
        try
        {
            if (await App.SalesApi.MarketSummaryCardsAsync(new[] { (from, to) }, ct).ConfigureAwait(true) is { Count: 1 } cards)
                return cards[0];
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Owner app: итоги прошлого периода не получены ({ex.Message}) — полный отчёт.", "WARNING");
        }
        var report = await App.SalesApi.MarketSalesReportAsync(from, to, ct).ConfigureAwait(true);
        return report.ValueKind == JsonValueKind.Object && report.TryGetProperty("cards", out var pc) ? pc.Clone() : null;
    }

    /// <summary>График по дням самого периода (месяц, свои даты), иначе — последние 7 дней.</summary>
    private bool ChartIsPeriod => _period is "month" or "custom";

    private string CompareHint() => _compareYear
        ? Tr.T("к году назад", "жыл мурунга карата", "vs a year ago", "geçen yıla göre", "bir yil oldingiga nisbatan")
        : _period switch
    {
        "week" => Tr.T("к прошлой неделе", "өткөн жумага карата", "vs last week", "geçen haftaya göre", "o'tgan haftaga nisbatan"),
        "month" => Tr.T("к прошлому месяцу", "өткөн айга карата", "vs last month", "geçen aya göre", "o'tgan oyga nisbatan"),
        "custom" => Tr.T("к предыдущему периоду", "мурунку мезгилге карата", "vs previous period", "önceki döneme göre", "oldingi davrga nisbatan"),
        _ => Tr.T("к вчера", "кечээге карата", "vs yesterday", "düne göre", "kechaga nisbatan"),
    };

    /// <summary>2026-11-06 (В11, шаг 10): убрать из списков «Сводки» серые заглушки строк (Border.skel), показанные до первого ответа сервера.</summary>
    private void RemoveSkeletons()
    {
        foreach (var list in new[] { RecentList, TopList, AttentionList })
        {
            for (var i = list.Children.Count - 1; i >= 0; i--)
                if (list.Children[i].Classes.Contains("skel"))
                    list.Children.RemoveAt(i);
        }
    }

    /// <summary>Сервер недоступен: последние полученные данные (плюс продажи касс по локальной
    /// сети) с пометкой, на какое время они. 2026-09-29: вынесено из RefreshAsync; в аварии
    /// сервера (ServerOutageMonitor) — «Сервер не отвечает · данные на HH:mm» вместо «Нет связи».</summary>
    private async Task ShowOverviewStaleAsync()
    {
        // 2026-12-24 (аудит владельца №9, п. 8): и без связи журнал касс по сети читается в фоне — диск и SQLite в это время может держать касса
        var sales = await ReadLanSalesAsync().ConfigureAwait(true);
        if (!_loggingOut)
            ShowOverviewStale(sales);
    }

    private void ShowOverviewStale(List<LanPeerSale> preRead)
    {
        RemoveSkeletons(); // 2026-11-06 (В11, шаг 10): данных не будет — серые заглушки строк не оставляем
        UseBrush(LiveDot, Shape.FillProperty, "BrushWarning");
        _offline = true;
        if (!ApplyLanSales(online: false, preRead))
        {
            ShowOverviewNoData(); // 2026-11-13 (Н-4)
            UpdatedText.Text = NurMarketKassa.Services.ServerOutageMonitor.IsOutage
                ? NurMarketKassa.Services.ServerOutageMonitor.StaleDataNote(_lastSuccess)
                : _lastSuccess is { } at
                    ? Tr.T($"Сервер недоступен · данные на {at:HH:mm}", $"Сервер жеткиликсиз · маалымат {at:HH:mm} боюнча", $"Server unavailable · data as of {at:HH:mm}",
                        $"Sunucu kullanılamıyor · veriler {at:HH:mm} itibarıyla", $"Server mavjud emas · ma'lumotlar {at:HH:mm} holatiga ko'ra")
                    : Tr.T("Сервер недоступен", "Сервер жеткиликсиз", "The server is unavailable", "Sunucu kullanılamıyor", "Server mavjud emas");
        }
        // 2026-11-06 (Б-8): сервер отвечает 401 — это не «недоступен»: честная подпись «Войдите снова».
        if (SessionExpiryMonitor.IsExpired)
            UpdatedText.Text = ExpiredHeaderText();
        SetOverviewNote(null); // 2026-12-23 (аудит владельца №7, п. 9): прежняя строка «не загрузилось…» к данным без связи не относится
        // 2026-10-18, ревью О1: каталог локальный — товары на исходе видны и без связи (иначе «Требует внимания» пустой).
        ApplyLowStockBySize(); // 2026-12-23 (аудит владельца №8, быстродействие): большой каталог без связи — в фоне, не в потоке интерфейса
    }

    /// <summary>2026-11-13 (Н-4): сервер недоступен и за выбранный период показать нечего. Раньше карточки «Выручка за N дней»,
    /// «Способы оплаты», «Последние продажи», «Лучшие товары» оставались пустыми белыми без подписи, а при смене периода без связи
    /// в плитках висели числа ПРОШЛОГО периода под новым названием. Теперь: плитки — «—», в карточке графика — общий блок
    /// «Сервер NurCRM недоступен» с «Повторить», в остальных — короткая подпись «Нет данных — сервер недоступен».</summary>
    private Control? _overviewOfflineBlock;

    /// <summary>2026-11-13 (Н-4): убрать блок «сервер недоступен» из карточки графика (пришли данные).</summary>
    private void RemoveOverviewOfflineBlock()
    {
        if (_overviewOfflineBlock is { } old)
            (old.Parent as Panel)?.Children.Remove(old);
        _overviewOfflineBlock = null;
    }

    /// <summary>2026-12-22 (повторный аудит 22.12, п. 8): сменили период — плитки «…» до ответа сервера (пришёл — ApplyCards; не пришёл — ShowOverviewNoData).</summary>
    private void BlankOverviewTiles()
    {
        foreach (var value in new[] { RevenueValue, ChecksValue, AvgValue, ProfitValue })
        {
            value.Inlines = null;
            value.Text = "…";
        }
        RevenueDelta.IsVisible = ChecksDelta.IsVisible = AvgDelta.IsVisible = ProfitDelta.IsVisible = false;
        KpiCompareNote.IsVisible = false;
        ProfitMargin.IsVisible = false;
        ToolTip.SetTip(ProfitValue, null);
    }

    private void ShowOverviewNoData()
    {
        foreach (var value in new[] { RevenueValue, ChecksValue, AvgValue, ProfitValue })
        {
            value.Inlines = null;
            value.Text = "—";
        }
        RevenueDelta.IsVisible = ChecksDelta.IsVisible = AvgDelta.IsVisible = ProfitDelta.IsVisible = false;
        KpiCompareNote.IsVisible = false;
        _lastMargin = 0;
        _profitHidden = false;
        _profitApprox = false;
        ProfitMargin.IsVisible = false; // 2026-12-20: данных нет — и маржи нет
        ApplyRevenueCaption(0m); // 2026-12-05: цифры нет — и приписки о долге нет

        // Строки и колонки сетки графика не трогаем (замена определений между замером и раскладкой роняла Grid) — блок стоит
        // рядом с сеткой, в общей панели карточки, и убирается в ApplyChart. Карточку, в которой уже что-то показано
        // (например «Последние продажи» пришли, а отчёт — нет), не трогаем: подпись «нет данных» — только в пустую.
        RemoveOverviewOfflineBlock();
        if (ChartBars.Children.Count == 0 && !ChartEmptyText.IsVisible && ChartBars.Parent is Panel chartHost)
        {
            var block = StateBlock.Offline(this, () => _ = RefreshAsync(forceChart: true, supersede: true));
            block.Margin = new Thickness(12, 0);
            _overviewOfflineBlock = block;
            chartHost.Children.Add(block);
        }
        if (PaymentsLegend.Children.Count == 0 && !PaymentsEmptyText.IsVisible)
            PaymentsLegend.Children.Add(NoDataLine());
        if (RecentList.Children.Count == 0 && !RecentEmptyText.IsVisible)
            RecentList.Children.Add(NoDataLine());
        if (TopList.Children.Count == 0 && !TopEmptyText.IsVisible)
            TopList.Children.Add(NoDataLine());

        TextBlock NoDataLine()
        {
            var line = new TextBlock
            {
                Text = Tr.T("Нет данных — сервер недоступен", "Маалымат жок — сервер жеткиликсиз", "No data — the server is unavailable",
                    "Veri yok — sunucu kullanılamıyor", "Ma'lumot yo'q — server mavjud emas"),
                TextWrapping = TextWrapping.Wrap,
            };
            line.Classes.Add("empty");
            return line;
        }
    }

    /// <summary>2026-10-04, п. 7: «Сводка» видна владельцу — окно активно, не свёрнуто и не закрыто
    /// открытым разделом (тогда сводка спрятана, см. OverviewScroll).</summary>
    private bool IsOverviewShown =>
        IsVisible && IsActive && WindowState != WindowState.Minimized && OverviewScroll.IsVisible;

    /// <summary>Обновление по таймеру и при возврате в окно — только когда «Сводку» видно (см. RefreshInterval).</summary>
    /// <param name="byTimer">2026-11-06 (В11, шаг 5): вызов от таймера — пока пульс продаж жив, интервал растягивается до страховочного (OverviewIntervalNow); сигнал продаж и
    /// возврат в окно (byTimer = false) обновляют по прежним правилам — новый чек появляется в «Сводке» сразу.</param>
    private Task RefreshWhenShownAsync(bool byTimer = false)
    {
        // 2026-11-26, жалоба «ИИ при звонке тормозит»: сервер NurCRM отдаёт «Сводку» (analytics/market/ и др.) за 5–6 с — пока идёт живой разговор,
        // плановое обновление по таймеру не мешает данным для звонка. Возврат в окно и сигнал продаж обновляют как прежде; после звонка таймер идёт дальше.
        if (byTimer && AiAdvisorWindow.LiveCallActive)
            return Task.CompletedTask;
        // 2026-11-02 (живая проверка круга 3): в простое программа владельца делала ~19 запросов в минуту (касса — ~5,6). «Сводка» (несколько
        // запросов за раз) обновлялась каждые 30 с даже при простое, а видимая-но-неактивная — тоже каждые 30 с. Теперь тихо: см. OverviewIntervalNow.
        // 2026-12-22 (аудит программы владельца 22.12, «Быстродействие»): за неделю и больше полный отчёт периода тяжёлый — сами (таймер, сигнал продаж, возврат в окно)
        // обновляем не чаще раза в 2 минуты; «Обновить» по-прежнему сразу. Время данных видно в «Обновлено HH:mm».
        var (rangeFrom, rangeTo) = CurrentRange();
        var floor = LongPeriodRefreshFloor(rangeFrom, rangeTo);
        if (IsOverviewShown)
            return DateTime.UtcNow - _lastRefreshStartedUtc >= Max(OverviewIntervalNow(inactive: false, byTimer), floor) - TimeSpan.FromSeconds(5) ? RefreshAsync() : Task.CompletedTask;
        // 2026-10-22 (аудит 1.17.59, П-З): окно владельца видно, но не активно (владелец работает в кассе рядом) — сводка
        // раньше стояла («Обновлено в 07:10» в 07:45, «Чеки 0» при прошедших возвратах). Теперь обновляется и так, но реже —
        // раз в 5 минут, одним запросом сводки, без пересборки окна; не во время ввода текста.
        // 2026-10-23 (аудит, круг 8, В-6): интервал — RefreshInterval (60 с; допуск 5 с на дрожание таймера, иначе
        // обновление пропускалось бы до следующего тика), а «не во время ввода» — только если печатали менее 15 с назад
        // (раньше любое поле с фокусом, даже пустое «Найти раздел», останавливало обновление насовсем).
        var visibleInactive = IsVisible && WindowState != WindowState.Minimized && OverviewScroll.IsVisible && !IsActive;
        if (visibleInactive && DateTime.UtcNow - _lastRefreshStartedUtc >= Max(OverviewIntervalNow(inactive: true, byTimer), floor) - TimeSpan.FromSeconds(5)
            && !(TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is TextBox
                 && DateTime.UtcNow - _lastKeyInputUtc < TypingQuietPeriod))
            return RefreshAsync();
        return Task.CompletedTask;
    }

    private static TimeSpan Max(TimeSpan a, TimeSpan b) => a > b ? a : b;

    /// <summary>2026-12-22 (повторный аудит 22.12, п. 8): пауза «Сводки» для сигнала продажи — та же, что в <see cref="RefreshWhenShownAsync"/> (без таймера);
    /// null — «Сводку» сейчас не обновляют вовсе (спрятана, свёрнута или идёт ввод).</summary>
    private TimeSpan? SignalGateNow()
    {
        var (rangeFrom, rangeTo) = CurrentRange();
        var floor = LongPeriodRefreshFloor(rangeFrom, rangeTo);
        if (IsOverviewShown)
            return Max(OverviewIntervalNow(inactive: false), floor) - TimeSpan.FromSeconds(5);
        var visibleInactive = IsVisible && WindowState != WindowState.Minimized && OverviewScroll.IsVisible && !IsActive;
        return visibleInactive ? Max(OverviewIntervalNow(inactive: true), floor) - TimeSpan.FromSeconds(5) : null;
    }

    private DispatcherTimer? _signalDefer;

    /// <summary>2026-12-22 (повторный аудит 22.12, п. 8): сигнал продажи пришёл раньше конца паузы — не отбрасываем, а обновляем «Сводку» сразу по её окончании
    /// (раньше новый чек ждал таймера — до 2 минут при живом пульсе). Один отложенный запуск на все сигналы паузы.</summary>
    private void DeferSignalRefresh()
    {
        if (SignalGateNow() is not { } gate)
            return; // «Сводку» не видно — обновится при возврате в окно
        var delay = NurMarketKassa.Services.OwnerReportRules.SignalRefreshDelay(_lastRefreshStartedUtc, DateTime.UtcNow, gate);
        if (delay <= TimeSpan.Zero || _signalDefer is { IsEnabled: true })
            return;
        _signalDefer ??= new DispatcherTimer();
        _signalDefer.Stop();
        _signalDefer.Interval = delay + TimeSpan.FromMilliseconds(300);
        _signalDefer.Tick -= SignalDefer_Tick;
        _signalDefer.Tick += SignalDefer_Tick;
        _signalDefer.Start();
    }

    private void SignalDefer_Tick(object? sender, EventArgs e)
    {
        _signalDefer?.Stop();
        if (_loggingOut || _cts.IsCancellationRequested)
            return;
        RefreshWhenShownAsync().FireAndForget("OWNER_REFRESH_SHOWN"); // 2026-12-23: сбой — в журнал
    }

    private DispatcherTimer? _lanRecheck;
    private DateTime _lanRecheckAtUtc = DateTime.MinValue;

    /// <summary>2026-12-23 (аудит владельца №8, деньги п. 2): перечитать отчёт сервера через ~1,5 с (после текущей загрузки), не чаще раза в 15 с, в обход паузы длинного периода.</summary>
    private void ScheduleLanRecheck()
    {
        if (_loggingOut || _cts.IsCancellationRequested || DateTime.UtcNow - _lanRecheckAtUtc < TimeSpan.FromSeconds(15) || _lanRecheck is { IsEnabled: true })
            return;
        _lanRecheckAtUtc = DateTime.UtcNow;
        _lanRecheck ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
        _lanRecheck.Tick -= LanRecheck_Tick;
        _lanRecheck.Tick += LanRecheck_Tick;
        _lanRecheck.Start();
    }

    private void LanRecheck_Tick(object? sender, EventArgs e)
    {
        _lanRecheck?.Stop();
        if (_loggingOut || _cts.IsCancellationRequested)
            return;
        if (_refreshing)
        {
            _lanRecheckAtUtc = DateTime.MinValue; // идёт загрузка — она сама применит чеки по новому началу; проверим ещё раз после неё
            return;
        }
        PosLogger.Log("Owner app: чек кассы по сети выгружен во время загрузки отчёта — «Сводка» перечитывает отчёт сервера (без двойного счёта).", "LAN");
        RefreshAsync().FireAndForget("OWNER_LAN_RECHECK");
    }

    /// <summary>2026-12-22: нижняя граница автообновления «Сводки» для длинного периода: от 7 дней — 2 минуты (полный отчёт месяца не качаем каждые 30 с); короче — без границы.</summary>
    public static TimeSpan LongPeriodRefreshFloor(DateTime from, DateTime to) => (to.Date - from.Date).TotalDays >= 6 ? TimeSpan.FromMinutes(2) : TimeSpan.Zero;

    /// <summary>2026-11-02: как часто обновлять «Сводку» по таймеру. Работаю в окне — <see cref="RefreshInterval"/> (30 с); окно не в фокусе или нет ввода
    /// дольше <see cref="SyncCenter.IdleAfter"/> — 60 с; нет ввода дольше <see cref="SyncCenter.DeepIdleAfter"/> — 5 минут. Возврат в окно (Activated) и сигнал
    /// продаж обновляют сразу, поэтому видимые цифры не устаревают.</summary>
    private static TimeSpan OverviewIntervalNow(bool inactive, bool byTimer = false)
    {
        var idle = SyncCenter.InputIdle();
        if (idle >= SyncCenter.DeepIdleAfter)
            return TimeSpan.FromMinutes(5);
        // 2026-11-06 (В11, шаг 5): пульс продаж жив — «Сводку» обновляет его сигнал (OnSalesChangedForAbc) и возврат в окно, таймер — лишь страховка раз в 2 минуты
        // (было 30–60 с: те же 3 запроса сводки по таймеру при каждой «ничего не изменилось»). Пульс не отвечает — как раньше.
        var pulseAlive = byTimer && SyncCenter.SalesPulseAlive;
        if (idle >= SyncCenter.IdleAfter || inactive)
            return SyncCenter.OverviewIntervalFor(TimeSpan.FromSeconds(60), pulseAlive);
        return SyncCenter.OverviewIntervalFor(RefreshInterval, pulseAlive);
    }

    // 2026-11-05 (аудит №3, В4-01): строка ожидания сервера в шапке «Сводки» + «Отменить ожидание» (отменяет идущую загрузку, прежние цифры остаются).
    private ServerWaitIndicator? _refreshWait;
    private Button? _refreshWaitCancel;
    private string? _refreshWaitSaved;
    private string? _refreshWaitShown;

    private ServerWaitIndicator EnsureRefreshWait()
    {
        if (_refreshWait is not null)
            return _refreshWait;
        _refreshWaitCancel = new Button
        {
            Content = ServerWaitIndicator.CancelText, Padding = new Thickness(8, 2), MinHeight = 0, IsVisible = false, VerticalAlignment = VerticalAlignment.Center,
        };
        NurMarketKassa.AvaloniaHost.Controls.ThemedText.Font(_refreshWaitCancel, "NurFontMicro"); // 2026-12-24 (аудит владельца №11, п. 6): кегль из шкалы (было 12 числом)
        _refreshWaitCancel.Click += (_, _) =>
        {
            try { _refreshCts?.Cancel(); } catch (ObjectDisposedException) { }
        };
        // 2026-12-23 (аудит владельца №7, п. 9): подпись теперь в DockPanel и заполняет остаток — «Отмена» прижимаем справа перед ней
        if (UpdatedText.Parent is DockPanel dock)
        {
            DockPanel.SetDock(_refreshWaitCancel, Dock.Right);
            _refreshWaitCancel.Margin = new Thickness(6, 0, 0, 0);
            dock.Children.Insert(dock.Children.IndexOf(UpdatedText), _refreshWaitCancel);
        }
        else if (UpdatedText.Parent is Panel panel)
            panel.Children.Add(_refreshWaitCancel);
        _refreshWait = new ServerWaitIndicator(
            text =>
            {
                if (text is not null)
                {
                    if (_refreshWaitShown is null)
                        _refreshWaitSaved = UpdatedText.Text;
                    _refreshWaitShown = text;
                    UpdatedText.Text = text;
                }
                else if (_refreshWaitShown is not null)
                {
                    if (UpdatedText.Text == _refreshWaitShown)
                        UpdatedText.Text = _refreshWaitSaved;
                    _refreshWaitShown = null;
                }
            },
            visible => _refreshWaitCancel.IsVisible = visible);
        Avalonia.Automation.AutomationProperties.SetLiveSetting(UpdatedText, Avalonia.Automation.AutomationLiveSetting.Polite);
        return _refreshWait;
    }

    private async Task RefreshAsync(bool forceChart = false, bool supersede = false)
    {
        if (_loggingOut || _cts.IsCancellationRequested)
            return;
        if (_refreshing)
        {
            if (supersede)
            {
                _refreshAgain = true;
                try { _refreshCts?.Cancel(); } catch (ObjectDisposedException) { }
            }

            return;
        }

        // 2026-09-29: сервер не отвечает — «Сводку» не перезапрашиваем каждые 20 с (таймауты и
        // лишняя нагрузка на лежащий сервер), показываем последние данные с пометкой времени.
        // Проверку связи ведёт ServerOutageMonitor; после восстановления таймер обновит сам.
        if (NurMarketKassa.Services.ServerOutageMonitor.IsOutage)
        {
            await ShowOverviewStaleAsync().ConfigureAwait(true);
            return;
        }

        _refreshing = true;
        // 2026-11-03 (С-13): «Обновить» во время загрузки не серая — нажатие отменяет идущую загрузку и начинает заново.
        _lastRefreshStartedUtc = DateTime.UtcNow;
        string? startedKey = null;
        var refreshCts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
        _refreshCts = refreshCts;
        // 2026-11-05 (аудит №3, В4-01): сервер медлит (>3 с) — в шапке «Ждём ответ сервера NurCRM… N с» и «Отменить ожидание» (ServerWaitIndicator).
        DispatcherTimer.RunOnce(() =>
        {
            if (_refreshing && ReferenceEquals(_refreshCts, refreshCts))
                EnsureRefreshWait().OnSlow(true);
        }, NurMarketKassa.Services.ServerAnswerWait.SlowNoticeAfter);
        try
        {
            var (from, to) = CurrentRange();
            startedKey = RangeKey(from, to);
            var ct = refreshCts.Token;
            var fetchStartedUtc = DateTime.UtcNow;

            // 2026-09-28, «аналитика грузится долго»: все запросы «Сводки» (период, прошлый период,
            // график, последние чеки, возвраты) уходят одновременно, а не один за другим — ожидание
            // равно самому долгому из них, а не их сумме.
            var (prevFrom, prevTo) = PreviousRange(from, to);
            var compareKey = $"{_period}:{_compareYear}:{prevFrom:yyyyMMdd}:{prevTo:yyyyMMdd}";
            // График: для «сегодня» и «недели» — последние 7 дней, для месяца — дни месяца (они уже
            // есть в отчёте за период).
            var (chartFrom, chartTo) = !ChartIsPeriod ? (ServerClock.Today.AddDays(-6), ServerClock.Today) : (from, to);

            var reportTask = App.SalesApi.MarketSalesReportAsync(from, to, ct);
            // 2026-10-06, ТЗ ч.12, п. 3.7: для сравнения нужны только карточки — итоги периода (summary), не весь отчёт.
            // 2026-10-18, ревью О1: прошлый период другой — старые карточки сравнения не показывать, пока не пришли новые.
            if (_compareKey != compareKey)
                _compareCards = null;
            var previousTask = _compareKey != compareKey ? PreviousCardsAsync(prevFrom, prevTo, ct) : null;
            // 2026-10-04, п. 7: график 7 дней — раз в 5 минут (и сразу по «Обновить» / смене дня).
            var chartKey = $"{chartFrom:yyyyMMdd}:{chartTo:yyyyMMdd}";
            var chartCached = !forceChart
                && _chartCache is not null
                && _chartCacheKey == chartKey
                && DateTime.UtcNow - _chartCacheAtUtc < ChartRefreshInterval;
            var chartTask = !ChartIsPeriod && !chartCached ? App.SalesApi.MarketSalesReportAsync(chartFrom, chartTo, ct) : null;
            var rowsTask = App.SalesApi.PosSalesListAsync(1, RecentRows, null, ct, dateFrom: from, dateToExclusive: to.AddDays(1));
            // 2026-09-28 (BE-09): возвраты периода — из списка возвратов сервера (null — не
            // ответил, тогда из «Документы → Возврат продажи» отчёта, как раньше).
            var returnsTask = NurMarketKassa.Services.Api.NurCrmReportsApi.ReturnsTotalsAsync(from, to, ct);
            // 2026-10-06: «Сегодня» сравнивается со вчера до того же часа (OwnerShellWindow.SameTime.cs).
            var yesterdayTask = EnsureYesterdaySalesAsync(ct);
            // 2026-10-06, лог владельца (17:12, сбой SSL): если отчёт падает раньше, остальные запросы никто не ждёт — их
            // ошибки уходили в «UnobservedTaskException». Ошибку помечаем просмотренной; await ниже бросает её как раньше.
            foreach (var started in new Task?[] { previousTask, chartTask, rowsTask, returnsTask, yesterdayTask })
                _ = started?.ContinueWith(t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);

            var report = await reportTask.ConfigureAwait(true);

            // 2026-12-22 (повторный аудит 22.12, п. 5): «всё или ничего» убрано — свежий отчёт периода показывается, даже если прошлый период, график,
            // последние чеки или возвраты не пришли; не пришедшее отмечается в шапке («не загрузилось: …»). Раньше любой такой сбой выбрасывал отчёт
            // и писал «Сервер недоступен».
            bool compareFailed = false, chartFailed = false, rowsFailed = false, returnsFailed = false;
            if (previousTask != null)
            {
                try
                {
                    _compareCards = await previousTask.ConfigureAwait(true);
                    _compareKey = compareKey;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    PosLogger.Log($"Owner app: прошлый период не получен: {ex.Message}", "WARNING");
                    compareFailed = true; // _compareKey не меняем — при следующем обновлении спросим снова
                }
            }

            JsonElement chartSource;
            try
            {
                chartSource = chartTask != null
                    ? await chartTask.ConfigureAwait(true)
                    : !ChartIsPeriod && chartCached ? _chartCache!.Value : report;
                if (chartTask != null)
                {
                    _chartCache = chartSource.Clone();
                    _chartCacheKey = chartKey;
                    _chartCacheAtUtc = DateTime.UtcNow;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                PosLogger.Log($"Owner app: график не получен: {ex.Message}", "WARNING");
                chartFailed = true;
                // прежний график тех же дней, если он есть; иначе пустой (карточка графика — «нет данных»), но не отчёт периода за 7 дней
                chartSource = _chartCache is { } old && _chartCacheKey == chartKey ? old : default;
            }

            List<JsonElement> rows;
            try
            {
                rows = await rowsTask.ConfigureAwait(true);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                PosLogger.Log($"Owner app: последние продажи не получены: {ex.Message}", "WARNING");
                rowsFailed = true;
                rows = _lastReportKey == RangeKey(from, to) && _lastRows != null ? _lastRows : new List<JsonElement>();
            }

            try
            {
                _lastReturns = await returnsTask.ConfigureAwait(true);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                PosLogger.Log($"Owner app: возвраты периода не получены: {ex.Message}", "WARNING");
                returnsFailed = true;
                _lastReturns = null; // возвраты — из отчёта, как раньше без списка возвратов
            }
            _lastReturnsKey = RangeKey(from, to);
            try
            {
                await yesterdayTask.ConfigureAwait(true);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                PosLogger.Log($"Owner app: вчерашние продажи для сравнения не получены: {ex.Message}", "WARNING");
            }
            _overviewMissing = NurMarketKassa.Services.OwnerReportRules.OverviewMissingText(compareFailed, chartFailed, rowsFailed, returnsFailed);

            // Отчёт сервера запоминается как есть: к нему добавляются чеки касс, которые сервер
            // ещё не видит (касса без интернета), — и сейчас, и когда связь пропадёт.
            _lastReport = report.Clone();
            _lastChart = chartSource.ValueKind == JsonValueKind.Undefined ? null : chartSource.Clone(); // 2026-12-22: график не пришёл и прежнего нет
            _lastRows = rows.Select(r => r.Clone()).ToList();
            _lastReportKey = RangeKey(from, to);
            _lastFetchStartedUtc = fetchStartedUtc;
            _lastSuccess = DateTime.Now;
            _offline = false;
            ApplyLanSales(online: true, await ReadLanSalesAsync().ConfigureAwait(true)); // 2026-12-23 (аудит №4): журнал касс читается в фоне
            // 2026-10-05, ТЗ часть 7, п. 2.5: карточка «План продаж на месяц» (обновляется не чаще раза в 5 минут).
            _ = RefreshSalesPlanAsync();
            // 2026-10-05, владелец: «где в сводке долги??» — карточка «Долги клиентов» (не чаще раза в 2 минуты).
            _ = RefreshDebtsCardAsync();
            // 2026-12-25 (сравнение с UMAG, волна 2, п. 1): плитка «Кассы» — на связи / всего, старые версии (не чаще раза в минуту).
            RefreshDevicesCardAsync().FireAndForget("Сводка: плитка «Кассы»");
            // 2026-10-05, запрос NurCRM: заметка «Ваш магазин в приложении NurCRM — бесплатно», пока магазин не подключён.
            _ = RefreshAppShopNoteAsync();
            if (DateTime.UtcNow - _abcRefreshedUtc > TimeSpan.FromMinutes(1))
                RefreshAbcWhenVisible();

            UseBrush(LiveDot, Shape.FillProperty, _overviewMissing is null ? "BrushSuccess" : "BrushWarning");
            // 2026-12-22 (повторный аудит 22.12, п. 8): подсказка — как на самом деле: после каждой продажи (не чаще раза в 30 с) и по таймеру, длинный период — раз в 2 минуты
            var secs = MoneyText.Count((long)RefreshInterval.TotalSeconds); // 2026-12-24 (NumberFormatRatchet): число секунд — общим форматтером, не «{x:0}»
            ToolTip.SetTip(UpdatedText, Tr.T($"Обновляется само после продаж (не чаще раза в {secs} с, за неделю и больше — раз в 2 мин) и по таймеру. F5 — обновить сейчас.",
                $"Сатуулардан кийин өзү жаңырат ({secs} с бир жолудан көп эмес, жума жана андан көп — 2 мүнөттө бир) жана таймер боюнча. F5 — азыр жаңыртуу.",
                $"Refreshes by itself after sales (at most every {secs} s, a week or longer — every 2 min) and on a timer. F5 refreshes now.",
                $"Satışlardan sonra kendiliğinden yenilenir (en sık {secs} sn'de bir, bir hafta ve üzeri — 2 dakikada bir) ve zamanlayıcıyla. F5 — şimdi yenile.",
                $"Sotuvlardan keyin o'zi yangilanadi ({secs} soniyada bir martadan ko'p emas, hafta va undan ko'p — 2 daqiqada bir) va taymer bo'yicha. F5 — hozir yangilash."));
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Owner app: overview refresh failed: {ex.Message}", "WARNING");
            await ShowOverviewStaleAsync().ConfigureAwait(true);
        }
        finally
        {
            _refreshing = false;
            _refreshWait?.OnSlow(false); // 2026-11-05 (В4-01): убрать «Ждём ответ сервера…» и «Отменить ожидание»
            if (ReferenceEquals(_refreshCts, refreshCts))
                _refreshCts = null;
            refreshCts.Dispose();
            RefreshButton.IsEnabled = true;
            // 2026-11-03 (С-13): загрузку отменили («Обновить» / смена периода) — сразу начинаем новую.
            var restarted = false;
            if (_refreshAgain)
            {
                _refreshAgain = false;
                if (!_loggingOut && !_cts.IsCancellationRequested)
                {
                    restarted = true;
                    _ = RefreshAsync(forceChart: true);
                }
            }

            // 2026-10-30 (стресс-тест «Отчёты», гонка периодов): пока шла загрузка, владелец нажал другой период — его RefreshAsync вернулся
            // сразу (идёт предыдущая), а предыдущая закончилась для прежнего периода: на кнопке новый период, цифры — прежнего, до таймера
            // (до минуты). Теперь, если период сменился за время загрузки, обновляем ещё раз — уже по нему.
            if (!restarted && startedKey != null && !_loggingOut && !_cts.IsCancellationRequested)
            {
                var (nowFrom, nowTo) = CurrentRange();
                if (RangeKey(nowFrom, nowTo) != startedKey)
                    _ = RefreshAsync();
            }
        }
    }

    // ── Без интернета: продажи касс по локальной сети ────────────────────────────────

    // Последний отчёт сервера за текущий период и когда его начали грузить (по своим часам) —
    // к нему добавляются продажи касс, которых в нём ещё нет.
    private JsonElement? _lastReport;
    private JsonElement? _lastChart;
    private List<JsonElement>? _lastRows;
    private string? _lastReportKey;
    // Возвраты периода по списку возвратов сервера (2026-09-28, BE-09) и для какого периода.
    private (int Count, decimal Sum)? _lastReturns;
    private string? _lastReturnsKey;
    private DateTime _lastFetchStartedUtc;
    private bool _offline;
    // 2026-12-22 (повторный аудит 22.12, п. 5): что из «Сводки» не загрузилось при последнем обновлении (подпись в шапке); всё пришло — null.
    private string? _overviewMissing;

    private string RangeKey(DateTime from, DateTime to) => $"{_period}:{from:yyyyMMdd}:{to:yyyyMMdd}";

    private (DateTime From, DateTime To) ChartRange(DateTime from, DateTime to) =>
        !ChartIsPeriod ? (ServerClock.Today.AddDays(-6), ServerClock.Today) : (from, to);

    private void OnLanPeerData() => Dispatcher.UIThread.Post(async () =>
    {
        if (_refreshing || _loggingOut)
            return;
        // 2026-12-23 (аудит №4): чтение журнала касс (SQLite/диск) — в фоне, на UI-потоке только пересчёт
        var sales = await ReadLanSalesAsync().ConfigureAwait(true);
        if (!_refreshing && !_loggingOut)
            ApplyLanSales(online: !_offline, sales);
    });

    /// <summary>2026-12-23 (аудит №4): продажи касс по сети за текущий период — чтение в фоновом потоке.</summary>
    private Task<List<LanPeerSale>> ReadLanSalesAsync()
    {
        var (from, to) = CurrentRange();
        var (chartFrom, _) = ChartRange(from, to);
        var sinceUtc = chartFrom.AddDays(-1).ToUniversalTime();
        return Task.Run(() => ReadLanSalesSafe(sinceUtc));
    }

    private static List<LanPeerSale> ReadLanSalesSafe(DateTime sinceUtc)
    {
        try
        {
            return LanJournal.ReadPeerSales(sinceUtc);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Owner app: продажи касс по локальной сети не прочитаны: {ex.Message}", "LAN");
            return new List<LanPeerSale>();
        }
    }

    /// <summary>
    /// Отчёт сервера плюс продажи касс из локальной сети, которых в нём нет.
    /// online — отчёт только что получен: добавляются только чеки, которые кассы ещё не
    /// отправили на сервер (касса без интернета). Иначе сервер недоступен: продажа уже в
    /// последнем отчёте, если владелец узнал, что она на сервере, раньше, чем отчёт начали
    /// грузить; если отчёта за этот период не было — только продажи касс (прибыль и возвраты
    /// тогда неизвестны). false — показать нечего.
    /// </summary>
    private bool ApplyLanSales(bool online, List<LanPeerSale> preRead)
    {
        var (from, to) = CurrentRange();
        var (chartFrom, chartTo) = ChartRange(from, to);
        var hasBase = _lastReportKey == RangeKey(from, to) && _lastReport is not null;
        if (online && !hasBase)
            return false;

        // 2026-12-23 (аудит №4): уже прочитано в фоне — не читаем журнал на UI-потоке; 2026-12-24 (аудит №9, п. 8): без связи — тоже из фона (ShowOverviewStaleAsync)
        var peerSales = preRead;

        // 2026-12-23 (аудит владельца №7, п. 1): одно правило со связью и без — по моменту, когда стало известно, что чек на сервере, и по id чека в «Последних продажах»
        // (было при связи !IsOnServer: чек, уже вошедший в отчёт, считался второй раз, пока сообщение «выгружено» шло по сети)
        var reportIds = hasBase && _lastRows != null
            ? _lastRows.Select(SaleIdOf).Where(id => id.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase)
            : null;
        var extra = NurMarketKassa.Services.OwnerReportRules.LanSalesToAdd(peerSales, hasBase, _lastFetchStartedUtc, reportIds);
        // 2026-12-23 (аудит владельца №8, деньги п. 2): чек выгружен во время загрузки отчёта и его нет среди строк отчёта — отчёт мог его уже посчитать.
        // Не ждём планового обновления (за неделю — до 2 минут двойного счёта): сразу перечитываем отчёт сервера; после этого чек отсекается («известно до начала загрузки»).
        // 2026-12-24 (независимый аудит владельца №10, п. 4): пока перечитывание не прошло, выручка может быть посчитана дважды — на плитке «≈» и видимая строка
        _lanRecheckPending = online && NurMarketKassa.Services.OwnerReportRules.LanNeedsServerRecheck(peerSales.Where(s => InDays(s, from, to) || InDays(s, chartFrom, chartTo)), hasBase, _lastFetchStartedUtc, reportIds);
        if (_lanRecheckPending)
            ScheduleLanRecheck();
        var inPeriod = extra.Where(s => InDays(s, from, to)).ToList();
        var inChart = extra.Where(s => InDays(s, chartFrom, chartTo)).ToList();
        if (!hasBase && inPeriod.Count == 0 && inChart.Count == 0)
            return false;

        var report = MergeReport(hasBase ? _lastReport : null, inPeriod);
        var chartBase = hasBase ? (ChartIsPeriod ? _lastReport : _lastChart) : null;
        var chart = MergeDynamics(chartBase, inChart);
        var rows = new List<JsonElement>();
        if (hasBase && _lastRows != null)
            rows.AddRange(_lastRows);
        rows.AddRange(inPeriod.Select(LanSaleRow));
        rows = rows
            .OrderByDescending(r => DateTimeOffset.TryParse(Str(r, "created_at"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : DateTimeOffset.MinValue)
            .Take(RecentRows)
            .ToList();

        ApplyCards(report);
        if (!hasBase)
        {
            // Себестоимость кассы не передают — без отчёта сервера прибыль неизвестна, а не ноль.
            ProfitValue.Inlines = null;
            ProfitValue.Text = "—";
            // 2026-10-18, ревью О1: и сравнение прибыли неизвестно (было «▼ 100 % …» под «—»).
            ProfitDelta.Inlines = null;
            ProfitDelta.Text = "—";
            _lastMargin = 0;
            _profitHidden = false;
            ApplyProfitMargin(0); // 2026-12-20: и маржа неизвестна
        }
        ApplyChart(chart, chartFrom, chartTo, OwnerJsonMoney.TodayRevenueFromCards(report, from, to, ServerClock.Today)); // 2026-12-20: итог «сегодня» из карточки — для столбца, которого нет в данных графика
        ApplyPayments(report);
        ApplyTopProducts(report);
        ApplyRecent(rows);

        var count = inPeriod.Count;
        if (online)
        {
            var now = _lastSuccess ?? DateTime.Now;
            ShowUpdatedAt(now);
            // 2026-12-23 (аудит владельца №7, п. 9): «ещё N чек. касс без интернета» и «не загрузилось: …» — отдельной строкой с переносом (OverviewNoteText),
            // а не хвостом UpdatedText (там многоточие на 1024/1366 съедало именно эту часть)
            var notes = new List<string>();
            if (count > 0)
                notes.Add(Tr.T($"ещё {count} чек. касс без интернета", $"интернетсиз кассалардан дагы {count} чек",
                    $"plus {count} receipts from tills without internet", $"internetsiz kasalardan {count} fiş daha",
                    $"internetsiz kassalardan yana {count} ta chek"));
            if (_lanRecheckPending)
                notes.Add(LanRecheckNote); // 2026-12-24 (аудит №10, п. 4)
            if (_overviewMissing is { } missing)
                notes.Add(missing); // 2026-12-22 (п. 5)
            SetOverviewNote(notes.Count > 0 ? string.Join(" · ", notes) : null);
            return true;
        }

        UpdatedText.Text = hasBase && _lastSuccess is { } at
            ? Tr.T($"Сервер недоступен · данные на {at:HH:mm} + {count} чек. с касс по локальной сети",
                $"Сервер жеткиликсиз · маалымат {at:HH:mm} боюнча + жергиликтүү тармактагы кассалардан {count} чек",
                $"Server unavailable · data as of {at:HH:mm} + {count} receipts from tills on the local network",
                $"Sunucu kullanılamıyor · veriler {at:HH:mm} itibarıyla + yerel ağdaki kasalardan {count} fiş",
                $"Server mavjud emas · ma'lumotlar {at:HH:mm} holatiga ko'ra + mahalliy tarmoqdagi kassalardan {count} ta chek")
            : Tr.T($"Сервер недоступен · по данным касс в локальной сети ({count} чек.)",
                $"Сервер жеткиликсиз · жергиликтүү тармактагы кассалардын маалыматы боюнча ({count} чек)",
                $"Server unavailable · from tills on the local network ({count} receipts)",
                $"Sunucu kullanılamıyor · yerel ağdaki kasaların verilerine göre ({count} fiş)",
                $"Server mavjud emas · mahalliy tarmoqdagi kassalar ma'lumotlari bo'yicha ({count} ta chek)");
        if (SessionExpiryMonitor.IsExpired)
            UpdatedText.Text = ExpiredHeaderText(); // 2026-11-06 (Б-8): сервер отвечает 401 — «Войдите снова», а не «Сервер недоступен»
        SetOverviewNote(null);
        ToolTip.SetTip(UpdatedText, UpdatedText.Text); // 2026-12-23 (аудит владельца №7, п. 9): длинная подпись без связи — целиком в подсказке
        return true;
    }

    /// <summary>2026-12-23 (аудит владельца №7, п. 9): вторая строка под «Обновлено в …» (переносится, не обрезается); null — скрыта.</summary>
    // 2026-12-23 (аудит владельца №7, п. 9): «Обновлено в 21:50» на 1024 шире колонки заголовка «Сводка» (шапка в одну строку
    // выбирается по ширине заголовка) и уходило под «Обновить» — в зависимости от цифр времени. Теперь, если подпись с «00:00»
    // не помещается в колонку, время переносится второй строкой; решение не зависит от текущих цифр (снимки стабильны).
    private DateTime? _updatedAtShown;
    private bool _updatedAtHooked;

    private static string UpdatedAtText(DateTime at, bool twoLines)
    {
        var sep = twoLines ? "\n" : " ";
        return Tr.T($"Обновлено в{sep}{at:HH:mm}", $"{at:HH:mm}{sep}жаңыртылды", $"Updated at{sep}{at:HH:mm}",
            $"Güncellendi:{sep}{at:HH:mm}", $"Yangilandi:{sep}{at:HH:mm}");
    }

    private bool UpdatedAtNarrow()
    {
        var avail = TitlePanel.Bounds.Width;
        if (avail <= 0)
            return false;
        var sample = new FormattedText(UpdatedAtText(new DateTime(2000, 1, 1, 0, 0, 0), false), UiCulture, FlowDirection.LeftToRight,
            new Typeface(UpdatedText.FontFamily, UpdatedText.FontStyle, UpdatedText.FontWeight), UpdatedText.FontSize, null).Width;
        return 8 + 6 + sample + 4 > avail; // точка 8 + отступ 6 + подпись + запас
    }

    private void ShowUpdatedAt(DateTime at)
    {
        _updatedAtShown = at;
        UpdatedText.Text = UpdatedAtText(at, UpdatedAtNarrow());
        if (_updatedAtHooked)
            return;
        _updatedAtHooked = true;
        TitlePanel.SizeChanged += (_, _) =>
        {
            if (_updatedAtShown is not { } t)
                return;
            var cur = UpdatedText.Text;
            if (cur != UpdatedAtText(t, false) && cur != UpdatedAtText(t, true))
                return; // сейчас там другая подпись («Сервер недоступен…», ожидание) — не трогаем
            var want = UpdatedAtText(t, UpdatedAtNarrow());
            if (cur != want)
                UpdatedText.Text = want;
        };
    }

    private void SetOverviewNote(string? text)
    {
        if (OverviewNoteText is null)
            return;
        OverviewNoteText.Text = text ?? "";
        OverviewNoteText.IsVisible = !string.IsNullOrEmpty(text);
    }

    /// <summary>2026-12-23 (аудит владельца №7, п. 1): id чека строки «Последних продаж» (строкой или числом).</summary>
    private static string SaleIdOf(JsonElement r) =>
        r.ValueKind == JsonValueKind.Object && r.TryGetProperty("id", out var v)
            ? v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : v.ValueKind == JsonValueKind.Number ? v.GetRawText() : ""
            : "";

    private static bool InDays(LanPeerSale s, DateTime from, DateTime to)
    {
        var day = NurMarketKassa.Services.OwnerReportRules.LanSaleDay(s.Sale.CreatedAtUtc, s.Sale.ClockSkewSeconds); // 2026-12-24 (аудит владельца №13, п. 8; №14, Б-2): по часам кассы чека, как плашка «Финансов»
        return day >= from.Date && day <= to.Date;
    }

    /// <summary>2026-12-19: decimal вместо double — сложение с продажами касс по локальной сети без ошибок округления.</summary>
    private static decimal NodeNum(JsonNode? node) => NurMarketKassa.Services.OwnerJsonMoney.NodeNum(node);

    /// <summary>Продажа кассы приходит по сети как double — в деньги переводим сразу (OwnerJsonMoney.FromDouble).</summary>
    private static decimal LanMoney(double value) => NurMarketKassa.Services.OwnerJsonMoney.FromDouble(value);

    private static JsonObject Obj(JsonObject parent, string name)
    {
        if (parent[name] is JsonObject o)
            return o;
        var created = new JsonObject();
        parent[name] = created;
        return created;
    }

    private static JsonArray Arr(JsonObject parent, string name)
    {
        if (parent[name] is JsonArray a)
            return a;
        var created = new JsonArray();
        parent[name] = created;
        return created;
    }

    /// <summary>Карточки, способы оплаты и топ товаров отчёта + продажи касс.</summary>
    private static JsonElement MergeReport(JsonElement? baseReport, List<LanPeerSale> sales)
    {
        // 2026-12-23 (аудит владельца №7, п. 4 и оптимизация): продаж касс по сети нет — отчёт сервера как есть: средний чек сервера не пересчитывается,
        // и весь отчёт не разбирается в JsonNode заново при каждом обновлении
        if (sales.Count == 0 && baseReport is { ValueKind: JsonValueKind.Object } same)
            return same;
        var root = baseReport is { ValueKind: JsonValueKind.Object } b
            ? JsonNode.Parse(b.GetRawText())!.AsObject()
            : new JsonObject();

        var cards = Obj(root, "cards");
        // 2026-12-22 (повторный аудит 22.12, п. 6): чеки в долг — не в «Выручку (без долга)» и не в «Чеки» (они видны в способах оплаты строкой «Долг»);
        // возврат (сумма меньше нуля) вычитается из выручки, а не считается чеком (OwnerReportRules.LanTotals)
        var add = NurMarketKassa.Services.OwnerReportRules.LanTotals(sales.Select(s => (LanMoney(s.Sale.Total), (string?)s.Sale.PaymentMethod)));
        var revenue = NodeNum(cards["revenue"]) + add.Revenue;
        var checks = NodeNum(cards["transactions"]) + add.Checks;
        cards["revenue"] = revenue;
        cards["transactions"] = checks;
        cards["avg_check"] = checks > 0 ? revenue / checks : 0m;
        // себестоимость кассы по сети не передают: прибыль и маржа сервера — без этих чеков, на экране «≈»
        // 2026-12-24 (независимый аудит владельца №10, п. 6): чеки в долг выручку и чеки не меняют — в счёт «≈» не входят (было sales.Count — ложное «≈» у прибыли и среднего чека)
        var lanCounted = NurMarketKassa.Services.OwnerReportRules.LanApproxCount(add, sales.Count);
        if (lanCounted > 0)
            cards["lan_sales"] = lanCounted;

        var methods = Arr(Obj(root, "charts"), "payment_methods");
        foreach (var group in sales.GroupBy(s => string.IsNullOrWhiteSpace(s.Sale.PaymentMethod) ? "cash" : s.Sale.PaymentMethod))
        {
            var row = methods.OfType<JsonObject>().FirstOrDefault(m =>
                string.Equals(m["method"]?.ToString(), group.Key, StringComparison.OrdinalIgnoreCase));
            if (row == null)
            {
                row = new JsonObject { ["method"] = group.Key, ["count"] = 0m, ["total"] = 0m };
                methods.Add(row);
            }
            row["count"] = NodeNum(row["count"]) + group.Count();
            row["total"] = NodeNum(row["total"]) + group.Sum(s => LanMoney(s.Sale.Total));
        }

        // 2026-12-23 (аудит владельца №6, п. 4): без чеков в долг и возвратов (как плитка выручки и серверный tab=products), склейка по id товара, а не по названию
        var top = Arr(Obj(root, "tables"), "top_products");
        var lanTop = NurMarketKassa.Services.OwnerReportRules.LanTopProducts(sales.Select(s => (LanMoney(s.Sale.Total), (string?)s.Sale.PaymentMethod,
            s.Sale.Items.Select(i => new NurMarketKassa.Services.OwnerReportRules.LanTopLine(i.ProductId, i.Name, LanMoney(i.Qty), LanMoney(i.LineTotal))))));
        foreach (var group in lanTop)
        {
            static string? RowId(JsonObject p) => (p["product_id"] ?? p["product"] ?? p["id"])?.ToString();
            var row = group.ProductId is { } pid
                ? top.OfType<JsonObject>().FirstOrDefault(p => string.Equals(RowId(p), pid, StringComparison.OrdinalIgnoreCase))
                    ?? top.OfType<JsonObject>().FirstOrDefault(p => RowId(p) is null && string.Equals(p["name"]?.ToString(), group.Name, StringComparison.Ordinal))
                : top.OfType<JsonObject>().FirstOrDefault(p => string.Equals(p["name"]?.ToString(), group.Name, StringComparison.Ordinal));
            if (row == null)
            {
                row = new JsonObject { ["name"] = group.Name, ["sold"] = 0m, ["revenue"] = 0m };
                if (group.ProductId is { } id)
                    row["product_id"] = id;
                top.Add(row);
            }
            row["sold"] = NodeNum(row["sold"]) + group.Sold;
            row["revenue"] = NodeNum(row["revenue"]) + group.Revenue;
        }

        return JsonSerializer.SerializeToElement(root);
    }

    /// <summary>Выручка по дням для графика + продажи касс.</summary>
    private static JsonElement MergeDynamics(JsonElement? baseReport, List<LanPeerSale> sales)
    {
        if (sales.Count == 0 && baseReport is { ValueKind: JsonValueKind.Object } same)
            return same; // 2026-12-23 (аудит владельца №7, оптимизация): добавлять нечего — без разбора JSON
        var root = baseReport is { ValueKind: JsonValueKind.Object } b
            ? JsonNode.Parse(b.GetRawText())!.AsObject()
            : new JsonObject();
        var points = Arr(Obj(root, "charts"), "sales_dynamics");
        // 2026-12-23 (аудит владельца №5, п. 3): то же правило, что у плитки «Выручка (без долга)» — чеки в долг в график не входят (OwnerReportRules.LanDailyRevenue)
        var daily = NurMarketKassa.Services.OwnerReportRules.LanDailyRevenue(
            sales.Select(s => (NurMarketKassa.Services.OwnerReportRules.LanSaleDay(s.Sale.CreatedAtUtc, s.Sale.ClockSkewSeconds), LanMoney(s.Sale.Total), (string?)s.Sale.PaymentMethod)));
        foreach (var (day, sum) in daily)
        {
            var date = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var point = points.OfType<JsonObject>().FirstOrDefault(p => p["date"]?.ToString() == date);
            if (point == null)
            {
                point = new JsonObject { ["date"] = date, ["value"] = 0m };
                points.Add(point);
            }
            point["value"] = NodeNum(point["value"]) + sum;
        }

        return JsonSerializer.SerializeToElement(root);
    }

    /// <summary>Строка «последних продаж» в том же виде, что приходит с сервера.</summary>
    private static JsonElement LanSaleRow(LanPeerSale s)
    {
        var place = s.Sale.CashboxName is { Length: > 0 } name ? name : s.DeviceName;
        if (!s.IsOnServer)
            place += " · " + Tr.T("ещё не на сервере", "серверге али жете элек", "not on the server yet", "henüz sunucuda değil", "hali serverda emas");
        var row = new JsonObject
        {
            ["status"] = "paid",
            ["payment_method"] = s.Sale.PaymentMethod,
            ["total"] = LanMoney(s.Sale.Total),
            ["created_at"] = s.Sale.CreatedAtUtc.ToString("o", CultureInfo.InvariantCulture),
            ["first_item_name"] = s.Sale.Items.FirstOrDefault()?.Name ?? "",
            // Для «+ ещё N» в «Последних продажах» (2026-09-28): состав чека кассы уже известен.
            ["items_count"] = s.Sale.Items.Count,
            ["user_display"] = s.Sale.CashierName ?? "",
            ["cashbox_name"] = place,
        };
        return JsonSerializer.SerializeToElement(row);
    }

    private void ApplyCards(JsonElement report)
    {
        if (report.ValueKind != JsonValueKind.Object || !report.TryGetProperty("cards", out var cards))
            return;

        var prev = _compareCards;
        var hint = CompareHint();
        decimal? prevRevenue = prev is { } p1 ? Num(p1, "revenue") : null;
        decimal? prevChecks = prev is { } p2 ? Num(p2, "transactions") : null;
        decimal? prevAvg = prev is { } p3 ? Num(p3, "avg_check") : null;
        decimal? prevProfit = prev is { } p4 ? Num(p4, "gross_profit") : null;
        // 2026-10-06: «Сегодня» — со вчера до того же часа, а не с целым вчерашним днём (OwnerShellWindow.SameTime.cs).
        var sameTime = false;
        if (prev != null && !_compareYear && YesterdayShareNow() is { } share)
        {
            prevRevenue *= (decimal)share.Revenue; // 2026-12-19: доля вчерашнего дня — коэффициент (double), деньги остаются decimal
            prevChecks *= (decimal)share.Checks;
            prevAvg = prevChecks is > 0 ? prevRevenue / prevChecks : null;
            prevProfit *= (decimal)share.Revenue;
            hint = Tr.T("к вчера на это время", "кечээки ушул убакытка карата", "vs yesterday at this time", "dünün aynı saatine göre", "kechaning shu vaqtiga nisbatan");
            sameTime = true;
        }
        // 2026-10-18, этап О1, «—» во всех четырёх карточках: прошлый период получен, но чеков в нём (к этому часу) не было —
        // сравнивать не с чем (у NBS 18.10 в 12:02 все 22 вчерашних чека были после 16:00). Теперь так и написано, а не «—».
        var noneBefore = prev != null && prevChecks is not > 0 ? NoSalesBeforeText(sameTime) : null;
        // 2026-10-21 (пакет 2, п. 85, аудит 18.10: «вчера к этому времени продаж не было» 4 раза): сравнивать не с чем — одна
        // строка под плитками, а строки сравнения в плитках скрыты; то же, если прошлый период не получен (было «— к вчера» ×4).
        var sharedNote = noneBefore ?? (prev == null ? NoCompareText() : null);
        KpiCompareNote.Text = sharedNote;
        KpiCompareNote.IsVisible = sharedNote != null;
        RevenueDelta.IsVisible = ChecksDelta.IsVisible = AvgDelta.IsVisible = ProfitDelta.IsVisible = sharedNote == null;

        SetMoney(RevenueValue, Num(cards, "revenue"));
        // 2026-12-24 (независимый аудит владельца №10, п. 4): чек кассы выгружен во время загрузки отчёта — до перечитывания (≈1,5 с) выручка «≈», а не завышенная без пометки
        if (_lanRecheckPending)
            RevenueValue.Inlines?.Insert(0, new Run("≈ "));
        ToolTip.SetTip(RevenueValue, _lanRecheckPending ? LanRecheckNote : null);
        ApplyRevenueCaption(NurMarketKassa.Services.PaymentMethodRows.RepaidDebtIncluded(report)); // 2026-12-05
        SetDelta(RevenueDelta, Num(cards, "revenue"), prevRevenue, hint, noneBefore);

        ChecksValue.Inlines = null;
        ChecksValue.Text = Num(cards, "transactions").ToString("N0", UiCulture);
        SetDelta(ChecksDelta, Num(cards, "transactions"), prevChecks, hint, noneBefore);

        // 2026-12-22 (повторный аудит 22.12, п. 6): к выручке добавлены чеки касс без интернета, а их себестоимость неизвестна — прибыль и маржа сервера «≈»
        var lanSales = (int)Num(cards, "lan_sales");
        // 2026-12-23 (аудит владельца №7, п. 4): средний чек — с сервера; пересчёт (выручка / чеки) только с чеками касс без интернета — тогда «≈» и подсказка
        var (avg, avgApprox) = NurMarketKassa.Services.OwnerReportRules.SummaryAvgCheck(
            NurMarketKassa.Services.OwnerJsonMoney.NumOrNull(cards, "avg_check"), Num(cards, "revenue"), Num(cards, "transactions"), lanSales);
        SetMoney(AvgValue, avg);
        if (avgApprox)
            AvgValue.Inlines?.Insert(0, new Run("≈ "));
        ToolTip.SetTip(AvgValue, avgApprox
            ? Tr.T($"≈ Средний чек пересчитан вместе с {lanSales} чек. касс без интернета: сервер их ещё не видит.",
                $"≈ Орточо чек интернетсиз кассалардын {lanSales} чеги менен кайра эсептелди: сервер аларды азырынча көрбөйт.",
                $"≈ The average receipt is recalculated with {lanSales} receipts from tills without internet: the server does not see them yet.",
                $"≈ Ortalama fiş, internetsiz kasaların {lanSales} fişiyle yeniden hesaplandı: sunucu bunları henüz görmüyor.",
                $"≈ O'rtacha chek internetsiz kassalarning {lanSales} ta cheki bilan qayta hisoblandi: server ularni hali ko'rmaydi.")
            : null);
        SetDelta(AvgDelta, avg, prevAvg, hint, noneBefore);

        // 2026-12-22 (аудит 22.12, п. 4 топа): прибыли нет в ответе (null — нет права видеть закупку или сервер не посчитал) — «—» и «скрыто/неизвестно»,
        // как в Финансах и Продажах; раньше null читался как 0 и Сводка показывала «0 сом».
        var grossProfit = NurMarketKassa.Services.OwnerJsonMoney.NumOrNull(cards, "gross_profit");
        _profitApprox = lanSales > 0 && grossProfit is not null;
        ToolTip.SetTip(ProfitValue, _profitApprox
            ? Tr.T($"≈ Прибыль и маржа — по данным сервера, без {lanSales} чек. касс без интернета (их себестоимость станет известна после отправки на сервер).",
                $"≈ Пайда жана маржа — сервердин маалыматы боюнча, интернетсиз кассалардын {lanSales} чегисиз (алардын өздүк наркы серверге жөнөтүлгөндөн кийин белгилүү болот).",
                $"≈ Profit and margin are the server's, without {lanSales} receipts from tills without internet (their cost will be known once they reach the server).",
                $"≈ Kâr ve marj sunucuya göre, internetsiz kasaların {lanSales} fişi hariç (maliyetleri sunucuya gönderilince belli olacak).",
                $"≈ Foyda va marja — server ma'lumotlari bo'yicha, internetsiz kassalarning {lanSales} ta chekisiz (ularning tannarxi serverga yuborilgach ma'lum bo'ladi).")
            : null);
        if (grossProfit is { } gp)
        {
            SetMoney(ProfitValue, gp);
            if (_profitApprox)
                ProfitValue.Inlines?.Insert(0, new Run("≈ "));
        }
        else
        {
            ProfitValue.Inlines = null;
            ProfitValue.Text = "—";
        }
        var margin = grossProfit is null ? 0d : (double)Num(cards, "margin_percent"); // 2026-12-19: процент — не деньги, double
        _lastMargin = margin;
        // 2026-10-18, этап О1: маржа — в названии («Валовая прибыль · 21,2 %», макет Owner), а строка под числом —
        // сравнение, как у остальных показателей (раньше при марже сравнения у прибыли не было).
        // 2026-12-20: процент вынесен из подписи в отдельную строку под числом — на 1024 подпись с «· NN %» переносилась на 2 строки.
        ToolTip.SetTip(ProfitLabel, SummaryProfitWhy); // 2026-12-23 (аудит владельца №8, п. 8)
        ProfitLabel.Text = SummaryProfitLabel; // 2026-12-23 (аудит владельца №7, п. 2): «без долга», как «Выручка (без долга)» рядом — в «Финансах» валовая из pnl с долгом
        _profitHidden = grossProfit is null;
        ApplyProfitMargin(margin);
        if (grossProfit is null)
            ProfitDelta.IsVisible = false;
        else
            SetDelta(ProfitDelta, grossProfit.Value, prevProfit, hint, noneBefore, approx: sameTime); // 2026-12-23 (аудит владельца №5): прибыль вчера к этому часу — оценка долей выручки, отсюда «≈»

        // 2026-10-05: те же цифры — «ИИ-советнику» (OwnerOverviewSnapshot), точнее локальной истории продаж.
        OwnerOverviewSnapshot.Set("1-cards",
            $"Сводка сервера NurCRM за период «{PeriodNameForAi()}»: выручка {Num(cards, "revenue"):0.##} сом, чеков {Num(cards, "transactions"):0}, " +
            $"средний чек {avg:0.##} сом, валовая прибыль " + (grossProfit is { } aiProfit ? MoneyText.Som(aiProfit) /* 2026-12-23: единый формат денег */ : "неизвестна (скрыта)") +
            (margin != 0 ? $" (маржа {margin:0.#}%)" : "") + ".");
    }

    /// <summary>2026-12-22: подпись под «—» в плитке прибыли, когда сервер прибыль не прислал (тот же смысл, что «неизвестно» в Финансах и Продажах).</summary>
    private bool _profitHidden;

    /// <summary>2026-12-22 (повторный аудит 22.12, п. 6): прибыль и маржа без чеков касс по сети — «≈».</summary>
    private bool _profitApprox;

    /// <summary>2026-12-24 (независимый аудит владельца №10, п. 4): есть чек кассы по сети, выгруженный во время загрузки отчёта, — отчёт перечитывается, выручка до этого «≈».</summary>
    private bool _lanRecheckPending;

    internal static string LanRecheckNote => Tr.T("≈ уточняется: чек кассы выгружен во время загрузки отчёта",
        "≈ такталууда: кассанын чеги отчёт жүктөлүп жатканда жөнөтүлдү",
        "≈ updating: a till receipt was uploaded while the report was loading",
        "≈ güncelleniyor: rapor yüklenirken bir kasa fişi gönderildi",
        "≈ aniqlanmoqda: hisobot yuklanayotganda kassa cheki yuborildi");

    /// <summary>2026-12-23 (аудит владельца №7, п. 2): подпись плитки прибыли «Сводки» — валовая сводки «Продажи» (оплаченные чеки), как выручка рядом.</summary>
    /// <summary>2026-12-23 (аудит владельца №8, п. 8): почему «Валовая» «Сводки» не равна валовой «Финансов» — подсказка на плитке (одна главная — «Финансы», с долгом).</summary>
    internal static string SummaryProfitWhy => Tr.T(
        "Валовая по оплаченным чекам — как «Выручка (без долга)» рядом. Главная валовая за период — в «Финансах»: она из отчёта прибылей и включает продажи в долг, поэтому больше на прибыль от них.",
        "Төлөнгөн чектер боюнча дүң пайда — жанындагы «Түшүм (карызсыз)» сыяктуу. Мезгилдин негизги дүң пайдасы — «Финансыда»: ал пайда отчётунан жана карызга сатууларды камтыйт, ошондуктан алардын пайдасына чоңураак.",
        "Gross profit on paid receipts — like “Revenue (excl. debt)” next to it. The main gross profit for the period is in “Finance”: it comes from the profit report and includes credit sales, so it is larger by their profit.",
        "Ödenmiş fişlerin brüt kârı — yanındaki «Ciro (borç hariç)» gibi. Dönemin ana brüt kârı «Finans»tadır: kâr raporundan gelir ve veresiye satışları içerir, bu yüzden onların kârı kadar büyüktür.",
        "To'langan cheklar bo'yicha yalpi foyda — yonidagi «Tushum (qarzsiz)» kabi. Davrning asosiy yalpi foydasi — «Moliya»da: u foyda hisobotidan va qarzga sotuvlarni o'z ichiga oladi, shuning uchun ularning foydasiga kattaroq.");

    /// <summary>2026-12-24 (аудит владельца №11, п. 9): строка под валовой при марже 0 — вход к пояснению (касание/наведение).</summary>
    internal static string ProfitDiffersNote => Tr.T("Почему не как в «Финансах»", "Эмне үчүн «Финансыдагыдай» эмес", "Why it differs from “Finance”", "Neden «Finans»tan farklı", "Nega «Moliya»dagidek emas");

    internal static string SummaryProfitLabel => Tr.T("Валовая (без долга)", "Дүң пайда (карызсыз)", "Gross (excl. debt)", "Brüt kâr (borç hariç)", "Yalpi foyda (qarzsiz)"); // короче — в одну строку на 1024, как «Выручка (без долга)»

    internal static string ProfitHiddenText => Tr.T("Скрыто или неизвестно: нет права видеть закупку", "Жашырылган же белгисиз: сатып алууну көрүү укугу жок",
        "Hidden or unknown: no right to see purchases", "Gizli veya bilinmiyor: alışları görme yetkisi yok", "Yashirilgan yoki noma'lum: xaridlarni ko'rish huquqi yo'q");

    /// <summary>2026-12-20: маржа валовой прибыли — «Маржа 21,2 %» отдельной строкой под числом (0 — строка скрыта).</summary>
    private void ApplyProfitMargin(double margin)
    {
        if (_profitHidden)
        {
            // 2026-12-22: прибыль не пришла — вместо маржи «скрыто или неизвестно» (и при смене языка тоже)
            ProfitMargin.Text = ProfitHiddenText;
            ProfitMargin.IsVisible = true;
            return;
        }
        // 2026-12-24 (независимый аудит владельца №10, п. 3): «ⓘ» в короткой строке маржи (в подписи плитки на 1024 ky переносился на 2-ю строку) — по касанию и наведению
        // пояснение, почему эта валовая меньше главной валовой «Финансов» (HintButton.TapShowsTip, подключено в конструкторе окна)
        // 2026-12-24 (аудит владельца №11, п. 9): при марже 0 строка больше не прячется — иначе пояснение «почему валовая не как в „Финансах“» пропадало совсем
        ProfitMargin.Text = margin != 0
            ? Tr.T("Маржа ", "Маржа ", "Margin ", "Marj ", "Marja ") + (_profitApprox ? "≈ " : "") + Percent(margin) + NurMarketKassa.AvaloniaHost.Views.Controls.HintButton.InfoMark
            : ProfitDiffersNote + NurMarketKassa.AvaloniaHost.Views.Controls.HintButton.InfoMark;
        ToolTip.SetTip(ProfitMargin, SummaryProfitWhy);
        ProfitMargin.IsVisible = true;
    }

    private decimal _repaidDebtShown;

    /// <summary>2026-12-05 («Сводка» 228,20 против 198,20 в окне смены под одной подписью): выручка сервера включает погашенный долг по чекам —
    /// тогда так и написано, с суммой. Формулы не менялись.</summary>
    private void ApplyRevenueCaption(decimal repaidDebt)
    {
        _repaidDebtShown = repaidDebt;
        RevenueLabel.Text = NurMarketKassa.Services.PaymentMethodRows.RevenueLabel(repaidDebt,
            Tr.T("Выручка (без долга)", "Түшүм (карызсыз)", "Revenue (excl. debt)", "Ciro (borç hariç)", "Tushum (qarzsiz)"));
        RevenueNote.Text = repaidDebt > 0m ? NurMarketKassa.Services.PaymentMethodRows.RepaidDebtNote(repaidDebt) : "";
        RevenueNote.IsVisible = repaidDebt > 0m;
    }

    /// <summary>Название выбранного периода «Сводки» для «ИИ-советника».</summary>
    private string PeriodNameForAi()
    {
        var (from, to) = CurrentRange();
        return from.Date == to.Date
            ? from.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) + (from.Date == ServerClock.Today ? " (сегодня)" : "")
            : $"{from:dd.MM}–{to:dd.MM.yyyy}";
    }

    /// <summary>Сумма крупно, «сом» мелко и приглушённо. 2026-10-18, этап О1: без копеек (точная сумма — в «Продажах»).</summary>
    private void SetMoney(TextBlock target, decimal value)
    {
        // 2026-12-24 (аудит владельца №11, п. 6): кегль «сом» — из шкалы темы (NurFontSubtitle; было число 17)
        var currency = new Run(" " + Som()) { FontSize = ScaleFont("NurFontSubtitle", 16), FontWeight = FontWeight.Medium };
        UseRunBrush(currency, "BrushTextSoft", target);
        target.Text = null;
        target.Inlines = new InlineCollection { new Run(Whole(value)), currency };
    }

    /// <summary>2026-10-18, этап О1: строка сравнения «▲ 10 % к вчера на это время (3 900)» — стрелка и процент красным/зелёным,
    /// остальное серым; прошлое значение — в скобках. Нет прошлого периода — «—»; в нём не было продаж — noneBefore.</summary>
    private void SetDelta(TextBlock line, decimal current, decimal? previous, string hintText, string? noneBefore, bool approx = false)
    {
        line.Inlines = null;
        if (_runBrushSubs.Remove(line, out var oldSub))
            oldSub.Dispose();
        if (previous is not { } prev || prev <= 0)
        {
            line.Text = noneBefore ?? "— " + hintText;
            return;
        }

        var change = (current - prev) / prev * 100;
        var abs = Math.Abs(change);
        var flat = abs < 0.5m;
        var up = change > 0;
        var number = abs >= 100 ? abs.ToString("0", CultureInfo.InvariantCulture) : abs.ToString("0.#", UiCulture);
        var head = new Run((flat ? "" : up ? "▲ " : "▼ ") + Percent(flat ? 0 : (double)abs, flat ? "0" : number)) { FontWeight = FontWeight.SemiBold };
        UseRunBrush(head, flat ? "BrushText" : up ? "BrushSuccess" : "BrushDanger", line);
        line.Text = null;
        line.Inlines = new InlineCollection { head, new Run($" {hintText} ({(approx ? "≈ " : "")}{Whole(prev)})") };
    }

    /// <summary>«10 %» (в турецком «%10»), с неразрывным пробелом.</summary>
    private static string Percent(double value, string? formatted = null)
    {
        var n = formatted ?? value.ToString("0.#", UiCulture);
        return Tr.T($"{n} %", $"{n} %", $"{n}%", $"%{n}", $"{n} %");
    }

    /// <summary>Сумма без копеек: 4 300.</summary>
    /// <summary>2026-12-24 (аудит владельца №11, п. 6): размер шрифта из шкалы темы (App.axaml, NurFont*) — для Run, которому DynamicResource не привязать к окну.</summary>
    private static double ScaleFont(string key, double fallback) =>
        Avalonia.Application.Current is { } app && app.TryGetResource(key, null, out var v) && v is double d ? d : fallback;

    // 2026-12-24 (аудит владельца №11, п. 2): общее правило MoneyText (от нуля) — было Math.Round к чётному, «Сводка» и «Итоги периода» расходились на 1 сом на «,50»
    private static string Whole(decimal value) => MoneyText.Whole(value);

    /// <summary>Подпись, когда в прошлом периоде (вчера к этому часу) продаж не было.
    /// 2026-10-21 (пакет 2, п. 85): одна строка под всеми плитками — с объяснением, почему нет «▲ / ▼».</summary>
    private string NoSalesBeforeText(bool sameTime) => _compareYear
        ? Tr.T("Сравнить не с чем: год назад за этот период продаж не было", "Салыштырууга эч нерсе жок: жыл мурун бул мезгилде сатуу болгон эмес", "Nothing to compare with: no sales in this period a year ago",
            "Karşılaştırılacak bir şey yok: geçen yıl bu dönemde satış yoktu", "Taqqoslash uchun hech narsa yo'q: bir yil oldin bu davrda sotuv bo'lmagan")
        : _period switch
    {
        "week" => Tr.T("Сравнить не с чем: на прошлой неделе продаж не было", "Салыштырууга эч нерсе жок: өткөн жумада сатуу болгон эмес", "Nothing to compare with: no sales last week", "Karşılaştırılacak bir şey yok: geçen hafta satış yoktu", "Taqqoslash uchun hech narsa yo'q: o'tgan haftada sotuv bo'lmagan"),
        "month" => Tr.T("Сравнить не с чем: в прошлом месяце продаж не было", "Салыштырууга эч нерсе жок: өткөн айда сатуу болгон эмес", "Nothing to compare with: no sales last month", "Karşılaştırılacak bir şey yok: geçen ay satış yoktu", "Taqqoslash uchun hech narsa yo'q: o'tgan oyda sotuv bo'lmagan"),
        "custom" => Tr.T("Сравнить не с чем: в прошлом периоде продаж не было", "Салыштырууга эч нерсе жок: мурунку мезгилде сатуу болгон эмес", "Nothing to compare with: no sales in the previous period", "Karşılaştırılacak bir şey yok: önceki dönemde satış yoktu", "Taqqoslash uchun hech narsa yo'q: oldingi davrda sotuv bo'lmagan"),
        _ => sameTime
            ? Tr.T("Сравнить не с чем: вчера к этому времени продаж не было", "Салыштырууга эч нерсе жок: кечээ ушул убакытка чейин сатуу болгон эмес", "Nothing to compare with: no sales by this time yesterday", "Karşılaştırılacak bir şey yok: dün bu saate kadar satış yoktu", "Taqqoslash uchun hech narsa yo'q: kecha shu vaqtgacha sotuv bo'lmagan")
            : Tr.T("Сравнить не с чем: вчера продаж не было", "Салыштырууга эч нерсе жок: кечээ сатуу болгон эмес", "Nothing to compare with: no sales yesterday", "Karşılaştırılacak bir şey yok: dün satış yoktu", "Taqqoslash uchun hech narsa yo'q: kecha sotuv bo'lmagan"),
    };

    /// <summary>2026-10-21 (пакет 2, п. 85): прошлый период не получен (сервер не ответил) — одна строка вместо «— к вчера» в каждой плитке.</summary>
    private string NoCompareText() => _compareYear
        ? Tr.T("Сравнения с годом назад пока нет — данные за тот период не получены", "Жыл мурунку менен салыштыруу азырынча жок — ал мезгилдин маалыматы алынган жок", "No comparison with a year ago yet — data for that period was not received",
            "Geçen yılla karşılaştırma henüz yok — o dönemin verileri alınamadı", "Bir yil oldingi bilan taqqoslash hozircha yo'q — o'sha davr ma'lumotlari olinmadi")
        : _period switch
    {
        "week" => Tr.T("Сравнения с прошлой неделей пока нет — её данные не получены", "Өткөн жума менен салыштыруу азырынча жок — анын маалыматы алынган жок", "No comparison with last week yet — its data was not received", "Geçen haftayla karşılaştırma henüz yok — verileri alınamadı", "O'tgan hafta bilan taqqoslash hozircha yo'q — uning ma'lumotlari olinmadi"),
        "month" => Tr.T("Сравнения с прошлым месяцем пока нет — его данные не получены", "Өткөн ай менен салыштыруу азырынча жок — анын маалыматы алынган жок", "No comparison with last month yet — its data was not received", "Geçen ayla karşılaştırma henüz yok — verileri alınamadı", "O'tgan oy bilan taqqoslash hozircha yo'q — uning ma'lumotlari olinmadi"),
        "custom" => Tr.T("Сравнения с прошлым периодом пока нет — его данные не получены", "Мурунку мезгил менен салыштыруу азырынча жок — анын маалыматы алынган жок", "No comparison with the previous period yet — its data was not received", "Önceki dönemle karşılaştırma henüz yok — verileri alınamadı", "Oldingi davr bilan taqqoslash hozircha yo'q — uning ma'lumotlari olinmadi"),
        _ => Tr.T("Сравнения со вчера пока нет — данные за вчера не получены", "Кечээ менен салыштыруу азырынча жок — кечээки маалымат алынган жок", "No comparison with yesterday yet — yesterday's data was not received", "Dünle karşılaştırma henüz yok — dünün verileri alınamadı", "Kecha bilan taqqoslash hozircha yo'q — kechagi ma'lumotlar olinmadi"),
    };
}
