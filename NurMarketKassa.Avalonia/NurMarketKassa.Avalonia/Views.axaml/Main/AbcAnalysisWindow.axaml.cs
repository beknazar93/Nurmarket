using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views;

/// <summary>Отдельное окно ABC-анализа.
///
/// Вынесено из «Продаж» и «Финансов» в самостоятельный раздел: там ABC был зажат в нижнюю треть
/// окна рядом с таблицей чеков, а у него пять срезов, по три диаграммы и полный список товаров в
/// каждом — на такое нужно всё окно, иначе всё время приходится скроллить.
///
/// Данные считаются локально (AnalyticsReportData), поэтому раздел работает и без интернета.
/// 2026-09-28: при связи с сервером — по вкладке «Товары» сайта (те же цифры, что на сайте),
/// локальная история остаётся запасным вариантом.</summary>
public partial class AbcAnalysisWindow : Window, IOwnerSection
{
    // 2026-10-20: проверка фильтров — было AddDays(-30) (31 день): ни один сегмент не совпадал, окно открывалось без
    // выбранного периода. Теперь «Месяц» по общему правилу (PeriodRange: с 1-го числа) — выбран при открытии.
    // 2026-12-24 (независимый аудит владельца №14, Б-4): «сегодня» по часам сервера (ServerClock), как «Финансы» и «Сводка», а не по часам ПК
    private DateTime _from = NurMarketKassa.AvaloniaHost.Services.PeriodRange.MonthFrom(ServerClock.Today);
    // 2026-10-20: нажатый сегмент — когда у двух сегментов одни даты (7-го числа «Неделя» = «Месяц»), подсвечен нажатый.
    private Button? _chosenPreset;
    private DateTime _to = ServerClock.Today;
    private CancellationTokenSource? _cts;
    private bool _suppressPickerEvents;

    public AbcAnalysisWindow()
    {
        InitializeComponent();
    }

    private async void Window_Loaded(object? sender, RoutedEventArgs e)
    {
        PosDataEvents.SalesChanged += OnSalesChangedExternally;
        // 2026-11-05 (аудит №4, Л4-12): показали спрятанный раздел с устаревшими данными — один пересчёт.
        Activated += (_, _) =>
        {
            if (IsVisible && _staleWhileHidden)
            {
                _staleWhileHidden = false;
                OnSalesChangedExternally();
            }
        };
        AbcSection.ProductAnalyticsRequested += ShowProductAnalytics;
        AbcSection.RetryRequested += () => _ = ReloadAsync(); // 2026-10-31: «Нет связи с сервером» → «Повторить»
        ApplyTexts();
        ExcelButton.IsEnabled = TariffGate.CanUseAnalyticsExport;
        WordButton.IsEnabled = TariffGate.CanUseAnalyticsExport;
        SyncPickers();
        await ReloadAsync();
    }

    /// <summary>Подписи задаются из кода через Tr.T, а не литералами в разметке: иначе окно
    /// остаётся русским при кыргызском (и любом другом) интерфейсе — именно так и было.</summary>
    private void ApplyTexts()
    {
        Title = Tr.T("ABC-анализ", "ABC-анализ", "ABC analysis", "ABC analizi", "ABC tahlili");
        TitleText.Text = Title;
        SubtitleText.Text = Tr.T(
            "Группа A даёт первые 80 % результата, B — следующие 15 %, C — остальные 5 %.",
            "A тобу натыйжанын алгачкы 80 пайызын берет, B — кийинки 15 пайызын, C — калган 5 пайызын.",
            "Group A makes up the first 80% of the result, B the next 15%, C the remaining 5%.",
            "A grubu sonucun ilk %80'ini, B sonraki %15'ini, C kalan %5'ini verir.",
            "A guruhi natijaning dastlabki 80 % ini beradi, B — keyingi 15 % ini, C — qolgan 5 % ini.");
        // 2026-11-06: В6 Д4-25 — кнопка-значок: надпись только в подсказке и для диктора.
        var refreshLabel = Tr.T("Обновить", "Жаңылоо", "Refresh", "Yenile", "Yangilash");
        ToolTip.SetTip(RefreshButton, refreshLabel);
        Avalonia.Automation.AutomationProperties.SetName(RefreshButton, refreshLabel);
        CloseButton.Content = Tr.T("Закрыть", "Жабуу", "Close", "Kapat", "Yopish");
        TodayButton.Content = Tr.T("Сегодня", "Бүгүн", "Today", "Bugün", "Bugun");
        WeekButton.Content = Tr.T("Неделя", "Жума", "Week", "Hafta", "Hafta");
        MonthButton.Content = Tr.T("Месяц", "Ай", "Month", "Ay", "Oy");
        QuarterButton.Content = Tr.T("Квартал", "Чейрек", "Quarter", "Çeyrek", "Chorak");
    }

    /// <summary>Разбор одного товара поверх раздела. Окно немодальное: владелец сравнивает
    /// несколько товаров подряд, и каждый раз закрывать разбор, чтобы вернуться к диаграмме,
    /// было бы лишней работой.</summary>
    private void ShowProductAnalytics(string productName, string? productId)
    {
        try
        {
            new ProductAnalyticsWindow(productName, _from, _to, productId: productId).Show(this); // 2026-12-23 (аудит владельца №3, п. 8): разбор по id товара из ABC
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Разбор товара не открылся: {ex}", "WARNING");
        }
    }

    private async void Refresh_Click(object? sender, RoutedEventArgs e)
    {
        // 2026-09-29: «Обновить» — всегда свежие цифры сервера, мимо короткого кэша отчётов.
        NurMarketKassa.Services.Api.SalesApiService.InvalidateReportCache();
        await ReloadAsync();
    }

    private void Close_Click(object? sender, RoutedEventArgs e) => Close();

    /// <summary>Раздел программы владельца (см. <see cref="IOwnerSection"/>): крупное название уже
    /// стоит над разделом, «Закрыть» не нужна. Пояснение остаётся мелкой строкой слева, кнопки —
    /// справа в той же строке.
    ///
    /// 2026-09-27: здесь — все срезы сразу, включая «Склад по стоимости остатка» (в разделах
    /// «Финансы», «Продажи» и «Склад» у каждого только свои). Таблица среза — с пределом высоты:
    /// на срезе склада в ней тысячи строк.</summary>
    public void AsOwnerSection()
    {
        AbcSection.SliceKeys = Analytics.AbcSectionView.AllSliceKeys;
        AbcSection.TableMaxHeight = 560;
        TitleText.IsVisible = false;
        CloseButton.IsVisible = false;
        RefreshButton.Margin = new Avalonia.Thickness(0);
        SubtitleText.Margin = new Avalonia.Thickness(0, 0, 16, 0);
        if (SubtitleText.Parent is Control subtitlePanel)
            subtitlePanel.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
        RootGrid.Margin = OwnerSectionLayout.Margin;
    }

    private async void Today_Click(object? sender, RoutedEventArgs e) => await SetPresetAsync(TodayButton, ServerClock.Today);

    private async void Week_Click(object? sender, RoutedEventArgs e) => await SetPresetAsync(WeekButton, NurMarketKassa.AvaloniaHost.Services.PeriodRange.WeekFrom(ServerClock.Today));

    private async void Month_Click(object? sender, RoutedEventArgs e) => await SetPresetAsync(MonthButton, NurMarketKassa.AvaloniaHost.Services.PeriodRange.MonthFrom(ServerClock.Today));

    private async void Quarter_Click(object? sender, RoutedEventArgs e) => await SetPresetAsync(QuarterButton, ServerClock.Today.AddDays(-89));

    private async Task SetPresetAsync(Button preset, DateTime from)
    {
        _chosenPreset = preset;
        await SetPeriodAsync(from, ServerClock.Today);
    }

    private async void Period_Changed(object? sender, SelectionChangedEventArgs e)
    {
        // SyncPickers сам меняет SelectedDate и снова поднял бы это событие — без флага получалась
        // бы лишняя перезагрузка на каждый программный сдвиг периода.
        if (_suppressPickerEvents)
            return;

        if (FromPicker.SelectedDate is { } from)
            _from = from.Date;
        if (ToPicker.SelectedDate is { } to)
            _to = to.Date;

        if (_from > _to)
            (_from, _to) = (_to, _from);

        _chosenPreset = null;
        SyncPickers();
        await ReloadAsync();
    }

    private async Task SetPeriodAsync(DateTime from, DateTime to)
    {
        _from = from;
        _to = to;
        SyncPickers();
        await ReloadAsync();
    }

    private void SyncPickers()
    {
        _suppressPickerEvents = true;
        FromPicker.SelectedDate = _from;
        ToPicker.SelectedDate = _to;
        _suppressPickerEvents = false;

        var days = (_to - _from).Days + 1;
        PeriodText.Text = Tr.T("период", "мезгил", "period", "dönem", "davr") + $": {days} " + Tr.T("дн.", "күн", "days", "gün", "kun")
            + " · " + NurMarketKassa.AvaloniaHost.Services.PeriodRange.Label(_from, _to); // 2026-10-20: даты периода
        HighlightActivePeriod();
    }

    /// <summary>Отмечает кнопку периода, которой соответствуют текущие даты. Нужна и после
    /// нажатия самой кнопки, и после ручного выбора дат в календарях: если кассир выставил
    /// ровно неделю руками, подсветиться должна «Неделя», а если произвольный отрезок — ни
    /// одна.</summary>
    private void HighlightActivePeriod()
    {
        var today = ServerClock.Today;
        var presets = new (Button Button, DateTime From, DateTime To)[]
        {
            (TodayButton, today, today),
            (WeekButton, NurMarketKassa.AvaloniaHost.Services.PeriodRange.WeekFrom(today), today),
            (MonthButton, NurMarketKassa.AvaloniaHost.Services.PeriodRange.MonthFrom(today), today),
            (QuarterButton, today.AddDays(-89), today),
        };

        // 2026-10-20, проверка фильтров: подсвечен один сегмент — нажатый, если его даты совпадают, иначе первый подходящий.
        var matching = presets.Where(p => _from.Date == p.From && _to.Date == p.To).Select(p => p.Button).ToList();
        var chosen = _chosenPreset != null && matching.Contains(_chosenPreset) ? _chosenPreset : matching.FirstOrDefault();
        foreach (var (button, from, to) in presets)
        {
            var isActive = ReferenceEquals(button, chosen);
            if (isActive && !button.Classes.Contains("active"))
                button.Classes.Add("active");
            else if (!isActive)
                button.Classes.Remove("active");
        }
    }

    private CancellationTokenSource? _liveCts;
    private bool _staleWhileHidden; // 2026-11-05 (Л4-12)

    /// <summary>Пересчёт по сигналу «продажи изменились». С задержкой: за один чек сигнал
    /// приходит несколько раз, а при выгрузке офлайн-очереди — по разу на чек, и без неё
    /// раздел перезагружался бы десятки раз подряд. Сигнал приходит из фонового потока,
    /// поэтому уходим на UI-поток.</summary>
    private void OnSalesChangedExternally()
    {
        // 2026-10-31 (приёмка 1.17.68): SalesChanged поднимается и с фоновых потоков (оплата долга, пульс продаж) — поля и _liveCts трогаем только в UI-потоке.
        if (!Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(OnSalesChangedExternally);
            return;
        }
        // 2026-11-05 (аудит №4, Л4-12): окно спрятано — только пометка «устарело», пересчёт при показе.
        if (!IsVisible)
        {
            _staleWhileHidden = true;
            _liveCts?.Cancel();
            return;
        }
        _liveCts?.Cancel();
        _liveCts?.Dispose();
        var cts = new CancellationTokenSource();
        _liveCts = cts;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(1200, cts.Token).ConfigureAwait(false);
                await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(async () =>
                {
                    if (!IsVisible) { _staleWhileHidden = true; return; } // 2026-11-05 (Л4-12)
                    await ReloadAsync();
                });
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                PosLogger.Log($"Живое обновление ABC не выполнено: {ex.Message}", "WARNING");
            }
        });
    }

    private async Task ReloadAsync()
    {
        _cts?.Cancel();
        var cts = new CancellationTokenSource();
        _cts = cts;

        LoadingBar.IsVisible = true;
        try
        {
            ShowError(null);
            var from = _from;
            var to = _to;
            // Расчёт читает всю историю продаж за период — на большом магазине в UI-потоке это
            // заметно подвесило бы окно.
            var data = await AnalyticsReportData.BuildAsync(AvaloniaHost.App.SalesApi, from, to, ct: cts.Token)
                .ConfigureAwait(true);
            cts.Token.ThrowIfCancellationRequested();

            // Аналитика считается по локальным строкам, а их пишет только сама касса. На
            // компьютере, где эта компания ещё не продавала, история пуста, хотя на сервере
            // продажи есть — тогда один раз подтягиваем их оттуда и пересчитываем.
            AbcSection.Update(data);
            // 2026-12-22 (повторный аудит 22.12): «данные на ЧЧ:мм» — когда построен отчёт
            var at = DateTime.Now;
            SyncPickers();
            PeriodText.Text += Tr.T($" · данные на {at:HH:mm}", $" · маалымат {at:HH:mm} боюнча", $" · data as of {at:HH:mm}", $" · veriler {at:HH:mm} itibarıyla", $" · ma'lumotlar {at:HH:mm} holatiga");
        }
        catch (OperationCanceledException)
        {
            // Период переключили, пока считался прошлый — результат уже не нужен.
        }
        catch (Exception ex)
        {
            PosLogger.Log($"ABC-анализ не построен: {ex}", "WARNING");
            ShowError(Tr.T("Не удалось построить ABC-анализ", "ABC-анализди түзүү мүмкүн болгон жок", "Could not build the ABC analysis", "ABC analizi oluşturulamadı", "ABC tahlilini tuzib bo'lmadi") + ": " + ServerOutageMonitor.FriendlyError(ex));
        }
        finally
        {
            if (ReferenceEquals(_cts, cts))
            {
                _cts = null;
                LoadingBar.IsVisible = false;
            }
            cts.Dispose();
        }
    }

    private async void ExportExcel_Click(object? sender, RoutedEventArgs e) => await ExportAsync(toWord: false);

    private async void ExportWord_Click(object? sender, RoutedEventArgs e) => await ExportAsync(toWord: true);

    private async Task ExportAsync(bool toWord)
    {
        if (!NurMarketKassa.AvaloniaHost.Services.FuncRightGate.Allow(this, NurMarketKassa.Services.FuncRights.ExportReports))
            return;
        if (!TariffGate.CanUseAnalyticsExport)
        {
            ShowError(TariffGate.AnalyticsExportLockedMessage);
            return;
        }

        var extension = toWord ? "docx" : "xlsx";
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = toWord
                ? Tr.T("Сохранить отчёт в Word", "Отчётту Word форматында сактоо", "Save the report to Word", "Raporu Word olarak kaydet", "Hisobotni Word formatida saqlash")
                : Tr.T("Сохранить отчёт в Excel", "Отчётту Excel форматында сактоо", "Save the report to Excel", "Raporu Excel olarak kaydet", "Hisobotni Excel formatida saqlash"),
            SuggestedFileName = AnalyticsExportService.SuggestFileName(
                Tr.T("ABC-анализ", "ABC-анализ", "ABC analysis", "ABC analizi", "ABC tahlili"),
                _from, _to, ReportShopName.Current, extension),
            FileTypeChoices = [new FilePickerFileType(toWord ? "Word" : "Excel") { Patterns = [$"*.{extension}"] }],
        });
        if (file is null)
            return;

        var path = ExportFileBridge.PathFor(file); // 2026-11-05 (А3-05): на Android без локального пути — через временный файл

        try
        {
            ShowError(Tr.T("Готовлю отчёт…", "Отчёт даярдалууда…", "Preparing the report…", "Rapor hazırlanıyor…", "Hisobot tayyorlanmoqda…"));
            // 2026-09-28: цифры выгрузки — те же, что на экране и на сайте (см. AnalyticsReportData.ServerFigures).
            var data = await AnalyticsReportData.BuildAsync(AvaloniaHost.App.SalesApi, _from, _to, full: true).ConfigureAwait(true);
            var shop = ReportShopName.Current;

            await Task.Run(() =>
            {
                if (toWord)
                    AnalyticsExportService.ExportToWord(path!, data, shop);
                else
                    AnalyticsExportService.ExportToExcel(path!, data, shop);
            }).ConfigureAwait(true);
            path = await ExportFileBridge.CompleteAsync(file, path); // 2026-11-05 (А3-05)

            // 2026-12-23 (аудит владельца №3, п. 2): без сервера файл — по истории этой кассы; не писать «Отчёт сохранён», как будто он полный.
            if (data.ServerFailed)
                ShowError(Tr.T("Сохранён НЕПОЛНЫЙ отчёт: сервер не ответил, цифры — по истории этой кассы", "ТОЛУК ЭМЕС отчёт сакталды: сервер жооп берген жок, сандар — ушул касанын тарыхы боюнча",
                    "An INCOMPLETE report was saved: the server did not respond, figures are from this register's history", "EKSİK rapor kaydedildi: sunucu yanıt vermedi, rakamlar bu kasanın geçmişinden",
                    "TO'LIQ EMAS hisobot saqlandi: server javob bermadi, raqamlar shu kassa tarixidan") + $": {path}");
            else
            {
                ShowError(Tr.T("Отчёт сохранён", "Отчёт сакталды", "Report saved", "Rapor kaydedildi", "Hisobot saqlandi") + $": {path}");
                AvaloniaHost.Services.NoticeBanner.Apply(ErrorBox, ErrorText, success: true);
            }
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Выгрузка ABC не удалась: {ex}", "WARNING");
            ShowError(Tr.T("Не удалось сохранить отчёт", "Отчётту сактоо мүмкүн болгон жок", "Could not save the report", "Rapor kaydedilemedi", "Hisobotni saqlab bo'lmadi") + ": " + ServerOutageMonitor.FileFailureText(ex));
        }
    }

    /// <summary>Расчёт ABC читает всю историю продаж и идёт в фоне. Без отмены при закрытии
    /// окно закрывалось, а расчёт продолжал грузить процессор и диск до конца, после чего
    /// продолжение писало в контролы уже закрытого окна.</summary>
    protected override void OnClosed(EventArgs e)
    {
        PosDataEvents.SalesChanged -= OnSalesChangedExternally;
        _liveCts?.Cancel();
        _liveCts?.Dispose();
        _liveCts = null;
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
        base.OnClosed(e);
    }

    private void ShowError(string? message)
    {
        ErrorText.Text = message ?? "";
        ErrorBox.IsVisible = !string.IsNullOrEmpty(message);
        AvaloniaHost.Services.NoticeBanner.Apply(ErrorBox, ErrorText, success: false);
    }
}
