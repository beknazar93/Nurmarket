using NurMarketKassa.Core.Application;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api; // 2026-11-11: правка/аннулирование возвратов (ReturnEditGate)

namespace NurMarketKassa.AvaloniaHost.Views;

/// <summary>«История чеков» кассы (2026-09-27, просьба владельца: «как кассир может повторный
/// чек пробить вдруг!!! это добавь и ещё история чеков»).
///
/// Слева — чеки этой кассы за смену, сегодня или вчера (с сервера и из офлайн-очереди), справа —
/// состав выбранного чека, печать копии с отметкой «(повторная печать)» и переход к возврату.
/// Данные и печать — <see cref="ReceiptHistoryService"/>.</summary>
public partial class ReceiptHistoryWindow : Window
{
    private static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");

    private ReceiptHistoryPeriod _period = ReceiptHistoryPeriod.CurrentShift;
    // 2026-11-11: «Дата…» — дни «с» и «по» (включительно); запоминаются на время жизни окна, как и выбранный период.
    private DateTime? _customFrom;
    private DateTime? _customTo;
    private bool _datesSilent;
    private List<RowVm> _rows = new();
    private CancellationTokenSource? _loadCts;

    // 2026-11-05 (аудит №3, В4-01): сервер медлит >3 с — в плашке «Ждём ответ сервера NurCRM… N с» и «Отменить ожидание» (показаны чеки этой кассы).
    private ServerWaitIndicator? _serverWait;
    private Button? _serverWaitCancel;
    private string? _serverWaitShown;

    private ServerWaitIndicator EnsureServerWait()
    {
        if (_serverWait is not null)
            return _serverWait;
        _serverWaitCancel = new Button
        {
            Content = ServerWaitIndicator.CancelText, FontSize = 12.5, Padding = new Avalonia.Thickness(10, 3), IsVisible = false,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left, Margin = new Avalonia.Thickness(0, 4, 0, 0),
        };
        _serverWaitCancel.Click += (_, _) => _loadCts?.Cancel();
        if (NoticeBorder.Parent is Panel panel)
            panel.Children.Insert(panel.Children.IndexOf(NoticeBorder) + 1, _serverWaitCancel);
        _serverWait = new ServerWaitIndicator(
            text =>
            {
                if (text is not null)
                {
                    _serverWaitShown = text;
                    NoticeText.Text = text;
                    NoticeBorder.IsVisible = true;
                }
                else if (_serverWaitShown is not null)
                {
                    if (NoticeText.Text == _serverWaitShown)
                        NoticeText.Text = Tr.T("Данные сервера не получены — показаны чеки этой кассы.", "Сервердин маалыматы алынган жок — ушул кассанын чектери көрсөтүлдү.",
                            "Server data was not received — showing this till's receipts.", "Sunucu verileri alınamadı — bu kasanın fişleri gösteriliyor.", "Server ma'lumotlari olinmadi — shu kassaning cheklari ko'rsatildi.");
                    _serverWaitShown = null;
                }
            },
            visible => _serverWaitCancel.IsVisible = visible);
        return _serverWait;
    }
    private CancellationTokenSource? _detailCts;
    private RowVm? _selected;
    private JsonElement? _selectedDetail;

    /// <summary>id чека, состав которого сейчас показан: поиск не перечитывает его с сервера
    /// на каждую букву.</summary>
    private string? _shownDetailId;

    private bool _printing;
    private readonly bool _canReturn;

    /// <summary>2026-10-27: общий контрол чека «как в мобилке» — модель на экране и панель действий под ним.</summary>
    private SaleReceiptCardData? _card;
    private readonly ReceiptActionBar _bar;
    private readonly CustomerReturnsEntry _returnsEdit = new(); // 2026-11-11: «Правка возвратов» (правка/аннулирование возврата 24 ч)

    /// <summary>Кассир открывал возврат — главное окно после закрытия пересчитает остаток смены.</summary>
    public bool ReturnWasOpened { get; private set; }

    /// <summary>2026-10-20: «Отправить на сервер» — досылка офлайн-очереди (ReceiptHistoryService.SendPendingNowAsync →
    /// SyncService). Свойства — чтобы стенд снимков подставил свою досылку без сети и базы; касса их не меняет.</summary>
    public Func<string, CancellationToken, Task<(bool Sent, string Message)>> SendPending { get; set; } = ReceiptHistoryService.SendPendingNowAsync;

    public Func<bool> IsQueueSending { get; set; } = ReceiptHistoryService.IsQueueSending;

    private bool _sending;
    private SyncService? _sync;

    public ReceiptHistoryWindow()
    {
        InitializeComponent();
        _canReturn = CanReturn();
        EmptyHintText.Text = Tr.T("Выберите другой период — «Сегодня», «Вчера», «Неделя», «Месяц» или «Дата…», или нажмите «Обновить».",
            "Башка мезгилди тандаңыз — «Бүгүн», «Кечээ», «Апта», «Ай» же «Күн…», же «Жаңылоо» баскычын басыңыз.",
            "Choose another period — “Today”, “Yesterday”, “Week”, “Month” or “Date…”, or press “Refresh”.",
            "Başka bir dönem seçin — «Bugün», «Dün», «Hafta», «Ay» veya «Tarih…» ya da «Yenile»ye basın.",
            "Boshqa davrni tanlang — «Bugun», «Kecha», «Hafta», «Oy» yoki «Sana…», yoki «Yangilash»ni bosing.");
        // 2026-11-11 (владелец: «добавь фильтр: месяц, неделя, день, специальная дата!»): надписи новых сегментов и полей «с — по».
        WeekChip.Content = Tr.T("Неделя", "Апта", "Week", "Hafta", "Hafta");
        MonthChip.Content = Tr.T("Месяц", "Ай", "Month", "Ay", "Oy");
        DateChip.Content = Tr.T("Дата…", "Күн…", "Date…", "Tarih…", "Sana…");
        DateFromLabel.Text = Tr.T("С даты", "Башталган күн", "From", "Başlangıç", "Boshlanish");
        DateToLabel.Text = Tr.T("По дату", "Аякталган күн", "To", "Bitiş", "Tugash");
        Avalonia.Automation.AutomationProperties.SetName(DateFromPicker, Tr.T("Период: с даты", "Мезгил: башталган күн", "Period: from date", "Dönem: başlangıç tarihi", "Davr: boshlanish sanasi"));
        Avalonia.Automation.AutomationProperties.SetName(DateToPicker, Tr.T("Период: по дату", "Мезгил: аякталган күн", "Period: to date", "Dönem: bitiş tarihi", "Davr: tugash sanasi"));
        DateFromPicker.DisplayDateEnd = DateToPicker.DisplayDateEnd = DateTime.Today; // будущих чеков нет
        SendButtonText.Text = SendLabel;
        // 2026-10-27, владелец: «вид чека как в мобилке» — панель действий под чеком (общая ReceiptActionBar); «Печать» и «Вернуть» — прежние обработчики окна.
        _bar = new ReceiptActionBar
        {
            OwnerWindow = this,
            GetData = () => _card,
            Print = PrintCopyAsync,
            Return = ReturnAsync,
            Notify = (text, ok) => ShowAction(text, ok),
        };
        ActionBarHost.Content = _bar;
        // 2026-11-11 (сервер Умара, pos_return_edit_24h): «Правка возвратов» под чеком с возвратом — окно возвратов чека (Редактировать / Удалить / История);
        // у долгового чека кнопок нет — только пояснение. После изменения чек, его статус и долг перечитываются.
        if (ActionBarHost.Parent is Panel actions)
            actions.Children.Insert(actions.Children.IndexOf(ActionBarHost) + 1, _returnsEdit.View);
        if (ActionBarHost.Parent is Panel actionsElectronics)
            InitElectronics(actionsElectronics); // 2026-11-12 (ЭЛ3): кнопка «Гарантийный талон» (только сфера «Электроника»)
        if (ActionBarHost.Parent is Panel actionsFiscal)
            InitFiscal(actionsFiscal); // 2026-11-14 (П0-1): карточка «Фискальный чек (ККМ)» — только при включённой фискализации компании
        _returnsEdit.Changed = async () =>
        {
            ReturnWasOpened = true; // главное окно пересчитает остаток смены
            _shownDetailId = null;
            _selectedDetail = null;
            await LoadAsync(_selected?.Entry.Id).ConfigureAwait(true);
        };
        // Досылка идёт сама (раз в 45 с) — кнопка «Отправить на сервер» показывает «Отправляется…», пока она идёт.
        try
        {
            _sync = App.GetRequiredService<SyncService>();
            _sync.StateChanged += OnSyncStateChanged;
        }
        catch (Exception)
        {
            _sync = null;
        }
        Opened += OnFirstOpened;
        // 2026-10-05, снимок владельца с телефона: «Вчера», поиск и «Обновить» уходили за правый край.
        NarrowLayout.Attach(this, 600, ApplyNarrowLayout);
    }

    /// <summary>2026-10-05: телефон — период отдельной строкой, ниже поиск и «Обновить»; поля окна меньше.</summary>
    private void ApplyNarrowLayout(bool narrow)
    {
        RootCard.Padding = new Avalonia.Thickness(narrow ? 12 : 20);
        RootCard.Margin = new Avalonia.Thickness(narrow ? 6 : 12);
        // 2026-11-11: строки панели — сегменты периода (0), поиск (2), «с — по» и «Найдено» (3); телефон — «Обновить» рядом с поиском, строка с датами на всю ширину.
        if (narrow)
        {
            ToolbarGrid.ColumnDefinitions = new ColumnDefinitions("*,Auto");
            Grid.SetColumnSpan(PeriodChips, 2);
            Grid.SetColumnSpan(SearchBox, 1);
            SearchBox.Margin = new Avalonia.Thickness(0, 0, 8, 0);
            Grid.SetRow(RefreshButton, 2);
            Grid.SetColumn(RefreshButton, 1);
            Grid.SetColumnSpan(PeriodInfoRow, 2);
        }
        else
        {
            ToolbarGrid.ColumnDefinitions = new ColumnDefinitions("Auto,3*,*,Auto");
            ToolbarGrid.ColumnDefinitions[1].MaxWidth = 480;
            Grid.SetColumnSpan(PeriodChips, 3);
            Grid.SetColumnSpan(SearchBox, 2);
            SearchBox.Margin = new Avalonia.Thickness(0);
            Grid.SetRow(RefreshButton, 0);
            Grid.SetColumn(RefreshButton, 3);
            Grid.SetColumnSpan(PeriodInfoRow, 4);
        }
    }

    // 2026-10-24 (приёмка, ПР-4): размер и место окна кассы, которые надо повторить в первом Opened, если до показа не применились.
    private Window? _geometryRoot;
    private bool _geometryRetried;

    /// <summary>2026-10-24 (аудит круга 8, С-11, пакет П-10; приёмка, ПР-4): окно кассы не развёрнуто (1296×879 на экране 1920×1032) —
    /// История чеков открывалась на весь экран (1440×753). Теперь: корневое окно кассы развёрнуто — История на весь экран;
    /// иначе — по размеру (ClientSize) и месту (левый верхний угол клиентской области) окна кассы. В XAML состояние окна не задано
    /// (раньше стояло Maximized и перебивало размер). Владелец ставится до показа окна (Window.ShowDialog), поэтому размер меняем здесь.</summary>
#if !NURANDROID // 2026-10-24: в Android-оболочке (NurMarketKassa.Window) нет OwnerProperty — сборка APK падала CS0103; на Android размер по окну кассы и так не применяется (IsAndroid ниже)
    protected override void OnPropertyChanged(Avalonia.AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != OwnerProperty || OperatingSystem.IsAndroid())
            return;
        try
        {
            var root = change.NewValue as Window;
            while (root?.Owner is Window parent)
                root = parent;
            if (root is null || !root.IsVisible)
            {
                WindowState = WindowState.Maximized; // владельца нет — прежнее поведение: на весь экран
                return;
            }
            _geometryRoot = root;
            ApplyOwnerGeometry(root);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"История чеков: размер по окну кассы: {ex.Message}", "WARNING");
        }
    }
#endif

    /// <summary>2026-10-24 (приёмка, ПР-4): развёрнутая касса — История на весь экран; обычная — тот же размер и то же место.</summary>
    private void ApplyOwnerGeometry(Window root)
    {
        if (root.WindowState != WindowState.Normal)
        {
            WindowState = WindowState.Maximized;
            return;
        }
        var size = root.ClientSize;
        if (size.Width <= 0 || size.Height <= 0)
        {
            WindowState = WindowState.Maximized;
            return;
        }
        var topLeft = Avalonia.VisualExtensions.PointToScreen(root, new Avalonia.Point(0, 0));
        WindowStartupLocation = WindowStartupLocation.Manual;
        WindowState = WindowState.Normal;
        Width = size.Width;
        Height = size.Height;
        Position = topLeft;
    }

    /// <summary>2026-10-24 (приёмка, ПР-4): если размер до показа не применился — один раз повторяем в первом Opened. Владелец ставится
    /// уже после показа окна, а первый проход разметки (по размеру экрана) приходит позже — поэтому повтор идёт отложенно (Background),
    /// после него, а не внутри Opened.</summary>
    private void RetryOwnerGeometryOnce()
    {
        if (_geometryRetried || _geometryRoot is null || OperatingSystem.IsAndroid())
            return;
        _geometryRetried = true;
        try
        {
            var root = _geometryRoot;
            if (root.WindowState != WindowState.Normal)
            {
                if (WindowState != WindowState.Maximized)
                    WindowState = WindowState.Maximized;
                return;
            }
            var size = root.ClientSize;
            if (WindowState != WindowState.Normal || Math.Abs(ClientSize.Width - size.Width) > 2 || Math.Abs(ClientSize.Height - size.Height) > 2)
                ApplyOwnerGeometry(root);
            // 2026-11-11 (живой показ 1.17.85, Д-10: окно 1904×1016 стояло в левом верхнем углу, справа и снизу полосы по 16 px): размер окна ограничен экраном
            // (поля 16 px), а место бралось от угла окна кассы — теперь окно ставится по центру окна кассы.
            Avalonia.Threading.Dispatcher.UIThread.Post(() => CenterOnRoot(root), Avalonia.Threading.DispatcherPriority.Background);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"История чеков: повтор размера по окну кассы: {ex.Message}", "WARNING");
        }
    }

    /// <summary>2026-11-11 (Д-10): окно (обычное, не развёрнутое) — по центру клиентской области окна кассы.</summary>
    public void CenterOnRoot(Window root)
    {
#if !NURANDROID
        try
        {
            if (WindowState != WindowState.Normal || !root.IsVisible || root.ClientSize.Width <= 0)
                return;
            var scale = root.RenderScaling > 0 ? root.RenderScaling : 1.0;
            var origin = Avalonia.VisualExtensions.PointToScreen(root, new Avalonia.Point(0, 0));
            var width = Bounds.Width > 0 ? Bounds.Width : Width;
            var height = Bounds.Height > 0 ? Bounds.Height : Height;
            if (double.IsNaN(width) || double.IsNaN(height))
                return;
            var x = origin.X + (int)(Math.Max(0, root.ClientSize.Width - width) * scale / 2); // целые точки экрана (не деньги)
            var y = origin.Y + (int)(Math.Max(0, root.ClientSize.Height - height) * scale / 2);
            if (Position.X != x || Position.Y != y)
                Position = new Avalonia.PixelPoint(x, y);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"История чеков: по центру окна кассы: {ex.Message}", "WARNING");
        }
#endif
    }

    private async void OnFirstOpened(object? sender, EventArgs e)
    {
        Opened -= OnFirstOpened;
        Avalonia.Threading.Dispatcher.UIThread.Post(RetryOwnerGeometryOnce, Avalonia.Threading.DispatcherPriority.Background);
        ApplyShiftAvailability();
        await LoadAsync().ConfigureAwait(true);
    }

    /// <summary>2026-10-20, проверка фильтров: смена закрыта — «Эта смена» выключена (подсказка «Смена закрыта»), выбрано «Сегодня».
    /// Раньше «Эта смена» оставалась отмеченной, а показывались чеки за сегодня.</summary>
    private void ApplyShiftAvailability()
    {
        if (PeriodChips.Child is not Panel panel)
            return;
        var radios = panel.Children.OfType<RadioButton>().ToList();
        var shift = radios.FirstOrDefault(r => "shift".Equals(r.Tag));
        var today = radios.FirstOrDefault(r => "today".Equals(r.Tag));
        if (shift is null || today is null)
            return;
        var hasShift = ReceiptHistoryService.CurrentShiftId() is not null;
        shift.IsEnabled = hasShift;
        ToolTip.SetShowOnDisabled(shift, true);
        ToolTip.SetTip(shift, hasShift ? null : Tr.T("Смена закрыта — откройте смену, чтобы видеть её чеки",
            "Смена жабык — анын чектерин көрүү үчүн сменаны ачыңыз", "The shift is closed — open a shift to see its receipts",
            "Vardiya kapalı — fişlerini görmek için vardiya açın", "Smena yopiq — uning cheklarini ko'rish uchun smenani oching"));
        if (!hasShift && _period == ReceiptHistoryPeriod.CurrentShift)
        {
            _period = ReceiptHistoryPeriod.Today;
            today.IsChecked = true;
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _loadCts?.Cancel();
        _detailCts?.Cancel();
        _searchPause?.Dispose();
        if (_sync != null)
            _sync.StateChanged -= OnSyncStateChanged;
        base.OnClosed(e);
    }

    private void OnSyncStateChanged(object? sender, EventArgs e) =>
        Avalonia.Threading.Dispatcher.UIThread.Post(UpdateSendButton);

    private void Close_Click(object? sender, RoutedEventArgs e) => Close(false);

    private async void Refresh_Click(object? sender, RoutedEventArgs e)
    {
        _shownDetailId = null;
        await LoadAsync(_selected?.Entry.Id).ConfigureAwait(true);
    }

    private async void Period_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton { Tag: string tag })
            return;

        var period = tag switch
        {
            "today" => ReceiptHistoryPeriod.Today,
            "yesterday" => ReceiptHistoryPeriod.Yesterday,
            "week" => ReceiptHistoryPeriod.Week,
            "month" => ReceiptHistoryPeriod.Month,
            "date" => ReceiptHistoryPeriod.Custom,
            _ => ReceiptHistoryPeriod.CurrentShift,
        };
        if (period == _period && _rows.Count > 0)
            return;

        _period = period;
        _shownDetailId = null;
        CustomDatesPanel.IsVisible = period == ReceiptHistoryPeriod.Custom;
        if (period == ReceiptHistoryPeriod.Custom)
            ShowCustomDates();
        await LoadAsync().ConfigureAwait(true);
    }

    /// <summary>2026-11-11: «Дата…» — показать поля «с — по»; первый раз стоят на сегодня (один день), дальше — как выбрал кассир.</summary>
    private void ShowCustomDates()
    {
        _customFrom ??= DateTime.Today;
        _customTo ??= _customFrom;
        _datesSilent = true;
        DateFromPicker.SelectedDate = _customFrom;
        DateToPicker.SelectedDate = _customTo;
        _datesSilent = false;
    }

    /// <summary>2026-11-11: выбрана дата в «с» или «по» — применяется сразу, без кнопки. «С» позже «по» (или наоборот) — второе поле подтягивается к первому
    /// (один день), чтобы период не вышел перевёрнутым; перечитываются только чеки нужного периода.</summary>
    private async void CustomDate_Changed(object? sender, SelectionChangedEventArgs e)
    {
        if (_datesSilent || _period != ReceiptHistoryPeriod.Custom)
            return;
        var from = DateFromPicker.SelectedDate ?? _customFrom ?? DateTime.Today;
        var to = DateToPicker.SelectedDate ?? _customTo ?? from;
        if (ReferenceEquals(sender, DateFromPicker) && to < from)
            to = from;
        else if (ReferenceEquals(sender, DateToPicker) && from > to)
            from = to;
        if (from == _customFrom && to == _customTo && DateFromPicker.SelectedDate == from && DateToPicker.SelectedDate == to)
            return;
        _customFrom = from.Date;
        _customTo = to.Date;
        _datesSilent = true;
        DateFromPicker.SelectedDate = _customFrom;
        DateToPicker.SelectedDate = _customTo;
        _datesSilent = false;
        _shownDetailId = null;
        await LoadAsync().ConfigureAwait(true);
    }

    /// <summary>2026-11-11: подпись периода («09.11–11.11», «11.11») и «Найдено чеков: N» (при поиске — «N из M»); у «Этой смены» подписи периода нет. Те же
    /// границы, что уходят на сервер (<see cref="ReceiptHistoryService.PeriodBounds"/>).</summary>
    private void UpdatePeriodInfo(int found, int total)
    {
        var bounds = ReceiptHistoryService.PeriodBounds(_period, DateTime.Today, _customFrom, _customTo);
        var label = bounds is { } b ? PeriodRange.Label(b.From, b.ToExclusive.AddDays(-1)) : "";
        var count = found == total
            ? Tr.T($"Найдено чеков: {found}", $"Табылган чектер: {found}", $"Receipts found: {found}", $"Bulunan fiş: {found}", $"Topilgan cheklar: {found}")
            : Tr.T($"Найдено чеков: {found} из {total}", $"Табылган чектер: {found} / {total}", $"Receipts found: {found} of {total}", $"Bulunan fiş: {found} / {total}", $"Topilgan cheklar: {found} / {total}");
        PeriodInfoText.Text = (label.Length > 0 ? label + " · " : "") + count;
        CustomDatesPanel.IsVisible = _period == ReceiptHistoryPeriod.Custom;
        PeriodInfoRow.IsVisible = true;
    }

    // 2026-11-06 (В11, шаг 7, п. 26.3): история чеков (до 2000) фильтруется после паузы 200 мс с последней буквы, а не на каждую.
    private NurMarketKassa.AvaloniaHost.Services.SearchPause? _searchPause;

    private void SearchBox_TextChanged(object? sender, TextChangedEventArgs e) =>
        (_searchPause ??= new NurMarketKassa.AvaloniaHost.Services.SearchPause(() => ApplyFilter(), 200)).Trigger();

    // ── Список ──

    private async Task LoadAsync(string? keepSelectedId = null)
    {
        _loadCts?.Cancel();
        var cts = new CancellationTokenSource();
        _loadCts = cts;
        StateBlock.ShowOver(ReceiptsList, null); // 2026-11-13 (Н-4): новая загрузка — блок ошибки убираем

        LoadingBar.IsVisible = true;
        Avalonia.Threading.DispatcherTimer.RunOnce(() =>
        {
            if (ReferenceEquals(_loadCts, cts) && _historyPending)
                EnsureServerWait().OnSlow(true);
        }, ServerAnswerWait.SlowNoticeAfter);
        _historyPending = true; // 2026-11-03 (Д-3): пока сервер не ответил, «чеков нет» не пишем
        // 2026-11-11: период и дни «с — по» фиксируются на начало загрузки — смена периода посреди запроса не смешает чеки двух периодов.
        var period = _period;
        var (customFrom, customTo) = (_customFrom, _customTo);
        var rowsKey = PeriodKey();
        try
        {
            // 2026-11-03 (Д-3, живая проверка 1.17.73): при медленном сервере окно 8 с было пустым, потом писало «нет связи» и «чеков нет», хотя продажи
            // этой кассы есть в её базе. Теперь первым делом — чеки, которые касса знает сама (очередь и свои продажи), с пометкой «данные сервера
            // обновляются»; ответ сервера заменяет список. Уже показанный список того же периода не трогаем (кассир мог открыть чек).
            if (_rowsKey != rowsKey || _rows.Count == 0)
            {
                var quick = await Task.Run(() => ReceiptHistoryService.LoadLocalQuick(period, customFrom, customTo)).ConfigureAwait(true);
                if (cts.IsCancellationRequested)
                    return;
                _rows = quick.Entries.Select(entry => new RowVm(entry)).ToList();
                _rowsKey = rowsKey;
                _serverUnavailable = false;
                NoticeText.Text = _rows.Count > 0
                    ? Tr.T("Показаны чеки этой кассы. Данные сервера обновляются…", "Ушул кассанын чектери көрсөтүлдү. Сервердин маалыматы жаңыртылууда…",
                        "Showing this till's receipts. Server data is being updated…", "Bu kasanın fişleri gösteriliyor. Sunucu verileri güncelleniyor…",
                        "Shu kassaning cheklari ko'rsatildi. Server ma'lumotlari yangilanmoqda…")
                    : Tr.T("Загружаем чеки с сервера…", "Чектер серверден жүктөлүүдө…", "Loading receipts from the server…", "Fişler sunucudan yükleniyor…", "Cheklar serverdan yuklanmoqda…");
                NoticeBorder.IsVisible = true;
                ApplyFilter(keepSelectedId);
            }

            var result = await ReceiptHistoryService.LoadAsync(period, cts.Token, customFrom, customTo).ConfigureAwait(true);
            if (cts.IsCancellationRequested)
                return;

            _historyPending = false;
            _serverUnavailable = result.ServerUnavailable;
            _rows = result.Entries.Select(entry => new RowVm(entry)).ToList();
            _rowsKey = rowsKey;
            _serverWait?.OnSlow(false); // 2026-11-05: ответ пришёл — «Ждём ответ сервера…» убрана до показа итогового сообщения
            ShowNotice(result);
            ApplyFilter(keepSelectedId);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            // Выбран другой период или окно закрыто — эта загрузка уже не нужна.
        }
        catch (Exception ex)
        {
            PosLogger.Log($"История чеков не загружена: {ex}", "WARNING");
            // 2026-11-13 (Н-4): список пуст — общий блок ошибки с «Повторить» на месте списка (а не жёлтая полоса с сырым текстом .NET);
            // чеки этой кассы уже показаны — полоса над списком с понятной причиной.
            if (_rows.Count == 0 && StateBlock.ShowOver(ReceiptsList, StateBlock.Failure(this, ex,
                    Tr.T("Не удалось загрузить чеки", "Чектерди жүктөө мүмкүн болгон жок", "Could not load the receipts", "Fişler yüklenemedi", "Cheklarni yuklab bo'lmadi"),
                    () => _ = LoadAsync())))
            {
                NoticeBorder.IsVisible = false;
                EmptyText.IsVisible = false;
            }
            else
            {
            NoticeText.Text = Tr.T("Не удалось загрузить чеки: ", "Чектерди жүктөө мүмкүн болгон жок: ", "Could not load the receipts: ", "Fişler yüklenemedi: ", "Cheklarni yuklab bo'lmadi: ") + NurMarketKassa.Services.ServerOutageMonitor.UserText(ex);
                NoticeBorder.IsVisible = true;
            }
        }
        finally
        {
            if (ReferenceEquals(_loadCts, cts))
            {
                _loadCts = null;
                _serverWait?.OnSlow(false);
                LoadingBar.IsVisible = false;
                _historyPending = false;
            }

            cts.Dispose();
        }
    }

    // 2026-11-03 (Д-3): сервер ещё не ответил / не ответил вовсе — надпись «чеков нет» была бы неправдой.
    private bool _historyPending;
    private bool _serverUnavailable;
    private string? _rowsKey;

    /// <summary>2026-11-11: ключ показанного списка — период и (у «Даты…») дни «с — по»: смена дат тоже требует перечитать чеки.</summary>
    private string PeriodKey() => _period == ReceiptHistoryPeriod.Custom
        ? $"{_period}|{_customFrom:yyyyMMdd}|{_customTo:yyyyMMdd}"
        : _period.ToString();

    private void ShowNotice(ReceiptHistoryResult result)
    {
        var parts = new List<string>();
        if (result.NoOpenShift)
            parts.Add(Tr.T("Смена не открыта — показаны чеки этой кассы за сегодня.",
                "Смена ачылган эмес — ушул кассанын бүгүнкү чектери көрсөтүлдү.",
                "The shift is not open — showing this till's receipts for today.",
                "Vardiya açık değil — bu kasanın bugünkü fişleri gösteriliyor.",
                "Smena ochilmagan — shu kassaning bugungi cheklari ko'rsatildi."));
        // 2026-10-27 (аудит кассы, С-13): список обрезан по числу страниц — кассир должен это знать (искать старый чек — через «Вчера»/«Продажи»).
        if (result.TruncatedSlow)
            parts.Add(Tr.T("Показаны не все чеки: сервер отвечает медленно, загружены самые новые. Нажмите «Обновить» позже или выберите период короче.",
                "Бардык чектер көрсөтүлгөн жок: сервер жай жооп берип жатат, эң жаңылары жүктөлдү. Кийинчерээк «Жаңыртуу» басыңыз же кыскараак мезгилди тандаңыз.",
                "Not all receipts are shown: the server is slow, the newest ones are loaded. Press “Refresh” later or pick a shorter period.",
                "Tüm fişler gösterilmiyor: sunucu yavaş yanıt veriyor, en yeniler yüklendi. Daha sonra «Yenile»ye basın veya daha kısa bir dönem seçin.",
                "Hamma cheklar ko'rsatilmadi: server sekin javob beryapti, eng yangilari yuklandi. Keyinroq «Yangilash»ni bosing yoki qisqaroq davrni tanlang."));
        else if (result.Truncated)
            parts.Add(Tr.T("Показаны не все чеки: за период их очень много, загружены самые новые. Старый чек ищите по номеру в «Продажах» или выберите другой период.",
                "Бардык чектер көрсөтүлгөн жок: мезгил ичинде алар өтө көп, эң жаңылары жүктөлдү. Эски чекти «Сатуулардан» номери боюнча издеңиз же башка мезгилди тандаңыз.",
                "Not all receipts are shown: there are very many for the period, the newest ones are loaded. Look for an older receipt by number in “Sales” or pick another period.",
                "Tüm fişler gösterilmiyor: dönemde çok fazla var, en yeniler yüklendi. Eski bir fişi «Satışlar»da numarayla arayın veya başka bir dönem seçin.",
                "Hamma cheklar ko'rsatilmadi: davr ichida ular juda ko'p, eng yangilari yuklandi. Eski chekni «Sotuvlar»da raqami bo'yicha qidiring yoki boshqa davrni tanlang."));
        // 2026-11-27: сервер ответил пустым списком, но касса знает свои продажи за период — показаны они (иначе было бы «чеков нет»).
        if (result.ServerListEmptyUsedLocal)
            parts.Add(Tr.T("Сервер не вернул чеки за этот период. Показаны чеки, проведённые на этой кассе. Нажмите «Обновить» позже.",
                "Сервер бул мезгил үчүн чектерди кайтарган жок. Ушул кассада өткөрүлгөн чектер көрсөтүлдү. Кийинчерээк «Жаңыртуу» басыңыз.",
                "The server returned no receipts for this period. Showing the receipts made on this till. Press “Refresh” later.",
                "Sunucu bu dönem için fiş döndürmedi. Bu kasada yapılan fişler gösteriliyor. Daha sonra «Yenile»ye basın.",
                "Server bu davr uchun cheklarni qaytarmadi. Shu kassada o'tkazilgan cheklar ko'rsatildi. Keyinroq «Yangilash»ni bosing."));
        if (result.ServerUnavailable)
            // 2026-11-03 (Д-3): текст без «нет связи» — связь могла быть, сервер просто не ответил за 8 с; показаны чеки из базы кассы.
            parts.Add(Tr.T("Историю чеков с сервера получить не удалось (нет связи или сервер отвечает медленно). Показаны чеки, проведённые на этой кассе; состав чека откроется, когда сервер ответит. Нажмите «Обновить» позже.",
                "Сервердеги чектердин тарыхын алуу мүмкүн болгон жок (байланыш жок же сервер жай жооп берет). Ушул кассада өткөрүлгөн чектер көрсөтүлдү; чектин курамы сервер жооп бергенде ачылат. Кийинчерээк «Жаңыртуу» басыңыз.",
                "Could not get the receipt history from the server (no connection or the server is slow). Showing the receipts made on this till; the receipt items will open once the server answers. Press “Refresh” later.",
                "Sunucudan fiş geçmişi alınamadı (bağlantı yok veya sunucu yavaş). Bu kasada yapılan fişler gösteriliyor; fişin içeriği sunucu yanıt verince açılacak. Daha sonra «Yenile»ye basın.",
                "Serverdan cheklar tarixini olib bo'lmadi (aloqa yo'q yoki server sekin). Shu kassada o'tkazilgan cheklar ko'rsatildi; chek tarkibi server javob bergach ochiladi. Keyinroq «Yangilash»ni bosing."));

        NoticeText.Text = string.Join("\n", parts);
        NoticeBorder.IsVisible = parts.Count > 0;
    }

    private void ApplyFilter(string? keepSelectedId = null)
    {
        var query = (SearchBox.Text ?? "").Trim().TrimStart('№', '#').Trim();
        // 2026-11-12 (ЭЛ4): в сфере «Электроника» чек находится и по серийному номеру / IMEI (журнал этой кассы); в других сферах hits пусто.
        var serialHits = query.Length == 0 ? new List<SerialRecord>() : SerialHitsFor(query);
        var visible = query.Length == 0
            ? _rows
            : _rows.Where(r => SearchMatch.Matches(query, r.Entry.SearchText) || SerialHit(serialHits, r.Entry)).ToList(); // 2026-10-29: единый поиск
        UpdateNoMatchText(query, visible.Count);

        var selectId = keepSelectedId ?? _selected?.Entry.Id;
        ReceiptsList.ItemsSource = visible;
        EmptyText.IsVisible = _rows.Count == 0 && !_historyPending && !_serverUnavailable; // 2026-11-03 (Д-3)
        NoMatchText.IsVisible = _rows.Count > 0 && visible.Count == 0;
        UpdatePeriodInfo(visible.Count, _rows.Count); // 2026-11-11: подпись периода и «Найдено чеков: N»

        var again = selectId == null
            ? null
            : visible.FirstOrDefault(r => string.Equals(r.Entry.Id, selectId, StringComparison.OrdinalIgnoreCase));
        if (again != null)
            ReceiptsList.SelectedItem = again;
        else
            ClearDetails();
    }

    private async void ReceiptsList_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (ReceiptsList.SelectedItem is not RowVm row)
            return;

        // Тот же чек (поиск перестроил список) — состав уже на экране.
        if (_selectedDetail != null && string.Equals(_shownDetailId, row.Entry.Id, StringComparison.OrdinalIgnoreCase))
        {
            _selected = row;
            return;
        }

        await ShowDetailsAsync(row).ConfigureAwait(true);
    }

    // ── Выбранный чек ──

    private void ClearDetails()
    {
        _detailCts?.Cancel();
        _selected = null;
        _selectedDetail = null;
        _shownDetailId = null;
        DetailsPanel.IsVisible = false;
        SelectHintText.IsVisible = true;
        UpdateWarrantyButton(null); // 2026-11-12 (ЭЛ3)
        HideFiscalCard(); // 2026-11-14 (П0-1)
    }

    private async Task ShowDetailsAsync(RowVm row)
    {
        _detailCts?.Cancel();
        var cts = new CancellationTokenSource();
        _detailCts = cts;

        _selected = row;
        _selectedDetail = null;
        _shownDetailId = null;

        SelectHintText.IsVisible = false;
        DetailsPanel.IsVisible = true;
        FillHeader(row);
        UpdateWarrantyButton(row); // 2026-11-12 (ЭЛ3): талон — у чека с серийными номерами (сфера «Электроника»)
        HideFiscalCard(); // 2026-11-14 (П0-1): реквизиты прежнего чека — не показываем у нового
        ReceiptPaperHost.IsVisible = false;
        ReceiptPaperHost.Content = null;
        _card = null;
        // 2026-10-20 (К6): блок возвратов прежнего чека — не показываем у нового.
        _returnsCts?.Cancel();
        _returnsEdit.Hide(); // 2026-11-11: и кнопку «Правка возвратов»
        DetailErrorText.IsVisible = false;
        ActionMessage.IsVisible = false;
        _bar.IsReady = false;
        DocReceiptButton.IsEnabled = DocWaybillButton.IsEnabled = false;
        DetailLoadingBar.IsVisible = true;

        try
        {
            var detail = await ReceiptHistoryService.LoadDetailAsync(row.Entry, cts.Token).ConfigureAwait(true);
            if (cts.IsCancellationRequested || !ReferenceEquals(_selected, row))
                return;

            _selectedDetail = detail;
            _shownDetailId = row.Entry.Id;
            FillDetails(row, detail);
            UpdateWarrantyButton(row); // 2026-11-13 (сервер sn1311): карточка чека с serial_numbers / warranty_until загружена — талон по ней
            ShowFiscalCard(detail); // 2026-11-14 (П0-1): fiscal_* карточки чека
            _bar.IsReady = _card != null;
            DocReceiptButton.IsEnabled = DocWaybillButton.IsEnabled = true;
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            // Выбран другой чек.
        }
        catch (Exception ex)
        {
            if (!ReferenceEquals(_selected, row))
                return;
            PosLogger.Log($"История чеков: состав чека {row.Entry.Id} не загружен: {ex.Message}", "WARNING");
            DetailErrorText.Text = Tr.T("Не удалось загрузить состав чека: ", "Чектин курамын жүктөө мүмкүн болгон жок: ", "Could not load the receipt items: ", "Fiş içeriği yüklenemedi: ", "Chek tarkibini yuklab bo'lmadi: ") + (ex is ServerNotAnsweringException ? ServerOutageMonitor.FriendlyError(ex) : NurMarketKassa.Services.ServerOutageMonitor.UserText(ex)); // 2026-11-03 (ревью Н-4)
            DetailErrorText.IsVisible = true;
        }
        finally
        {
            if (ReferenceEquals(_detailCts, cts))
            {
                _detailCts = null;
                DetailLoadingBar.IsVisible = false;
            }

            cts.Dispose();
        }
    }

    private void FillHeader(RowVm row)
    {
        var entry = row.Entry;
        DetailTitle.Text = Tr.T("Чек ", "Чек ", "Receipt ", "Fiş ", "Chek ") + entry.ReceiptNumber;
        DetailStatusText.Text = row.StatusText;
        DetailBadge.Classes.Set("warn", row.IsWarn);
        DetailBadge.Classes.Set("danger", row.IsDanger);
        DetailBadge.Classes.Set("info", row.IsInfo);

        // 2026-10-20, как в макете: «12.10.2026 · 14:33 · Айгерим Садыкова».
        var meta = entry.CreatedAt.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)
                   + " · " + entry.CreatedAt.ToString("HH:mm", CultureInfo.InvariantCulture);
        if (!string.IsNullOrWhiteSpace(entry.Cashier))
            meta += " · " + entry.Cashier.Trim();
        DetailMeta.Text = meta;

        // 2026-10-20, владелец: под плашкой — причина последнего отказа сервера простыми словами и когда была попытка.
        var (reason, fromServer) = entry.IsLocal ? ReceiptHistoryService.DescribeUploadError(entry.Local!.LastError) : (null, false);
        DetailReasonText.Text = reason == null
            ? ""
            : (fromServer || entry.IsFailedUpload
                  ? Tr.T("Сервер не принял: ", "Сервер кабыл алган жок: ", "The server did not accept it: ", "Sunucu kabul etmedi: ", "Server qabul qilmadi: ")
                  : Tr.T("Почему не ушёл: ", "Эмне үчүн жөнөтүлгөн жок: ", "Why it was not sent: ", "Neden gönderilmedi: ", "Nega yuborilmadi: "))
              + reason;
        DetailReasonText.IsVisible = reason != null;
        var attempt = entry.Local?.LastAttemptAt;
        DetailAttemptText.Text = attempt is { } at
            ? Tr.T("Последняя попытка: ", "Акыркы аракет: ", "Last attempt: ", "Son deneme: ", "Oxirgi urinish: ")
              + at.LocalDateTime.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture)
            : "";
        DetailAttemptText.IsVisible = attempt != null && (entry.IsFailedUpload || entry.IsPendingUpload);

        if (entry.IsFailedUpload)
        {
            // 2026-10-29: причина — строкой выше; касса сама повторит до трёх раз, а сразу можно кнопкой «Повторить отправку».
            // 2026-10-29 (приёмка 1.17.65, Б-1): старый чек (старше суток или из закрытой смены) касса сама не повторяет — только кнопка.
            var staleLocal = entry.Local is { } localSale && OfflinePendingSalesStore.IsStaleForAutoRetry(localSale);
            DetailNoticeText.Text = staleLocal ? Tr.T(
                "Чек не ушёл на сервер — причина указана выше. Он старше суток или из закрытой смены, поэтому касса сама его не повторяет: проверьте, нет ли такой продажи на сервере, и нажмите «Повторить отправку».",
                "Чек серверге жөнөтүлгөн жок — себеби жогоруда. Ал бир суткадан эски же жабылган сменадан, ошондуктан касса аны өзү кайталабайт: серверде мындай сатуу жок экенин текшерип, «Жөнөтүүнү кайталоо» баскычын басыңыз.",
                "The receipt did not reach the server — the reason is above. It is over a day old or from a closed shift, so the till will not retry it by itself: check that the sale is not on the server, then press “Retry sending”.",
                "Fiş sunucuya ulaşmadı — neden yukarıda. Bir günden eski veya kapalı vardiyadan olduğu için kasa kendisi tekrar denemez: satışın sunucuda olmadığını kontrol edip «Göndermeyi tekrarla» düğmesine basın.",
                "Chek serverga yetib bormadi — sababi yuqorida. U bir kundan eski yoki yopilgan smenadan, shuning uchun kassa o'zi qayta urinmaydi: sotuv serverda yo'qligini tekshirib, «Yuborishni takrorlash» tugmasini bosing.")
            : Tr.T(
                "Чек не ушёл на сервер — причина указана выше. Касса сама попробует ещё несколько раз; отправить сейчас можно кнопкой «Повторить отправку» (или в разделе «Некорректные чеки»).",
                "Чек серверге жөнөтүлгөн жок — себеби жогоруда. Касса өзү дагы бир нече жолу аракет кылат; азыр «Жөнөтүүнү кайталоо» баскычы менен (же «Туура эмес чектер» бөлүмүнөн) жөнөтсө болот.",
                "The receipt did not reach the server — the reason is above. The till will retry by itself a few more times; you can send it now with “Retry sending” (or in “Irregular receipts”).",
                "Fiş sunucuya ulaşmadı — neden yukarıda. Kasa kendisi birkaç kez daha deneyecek; şimdi «Göndermeyi tekrarla» düğmesiyle (veya «Sorunlu fişler» bölümünden) gönderebilirsiniz.",
                "Chek serverga yetib bormadi — sababi yuqorida. Kassa o'zi yana bir necha marta urinadi; hozir «Yuborishni takrorlash» tugmasi bilan (yoki «Noto'g'ri cheklar» bo'limidan) yuborish mumkin.");
            DetailNotice.IsVisible = true;
        }
        else if (entry.IsPendingUpload)
        {
            DetailNoticeText.Text = Tr.T(
                "Чек ещё не отправлен на сервер — он сохранён на этой кассе и уйдёт, когда появится связь. Копию можно напечатать уже сейчас.",
                "Чек серверге али жөнөтүлө элек — ал ушул кассада сакталды жана байланыш пайда болгондо жөнөтүлөт. Көчүрмөсүн азыр эле басып чыгарса болот.",
                "This receipt has not been sent to the server yet — it is saved on this till and will be sent when the connection is back. You can print a copy right now.",
                "Bu fiş henüz sunucuya gönderilmedi — bu kasada kayıtlı ve bağlantı geldiğinde gönderilecek. Kopyasını şimdi yazdırabilirsiniz.",
                "Bu chek hali serverga yuborilmagan — u shu kassada saqlangan va aloqa paydo bo'lganda yuboriladi. Nusxasini hozir chop etish mumkin.");
            DetailNotice.IsVisible = true;
        }
        else
        {
            DetailNotice.IsVisible = false;
        }

        // Возврат — только по чеку, который уже есть на сервере, и тем, кому он разрешён.
        // 2026-10-29: чек из очереди (ждёт отправки) тоже можно вернуть — без связи, возврат уйдёт после чека.
        var canReturn = _canReturn && (!entry.IsLocal || entry.IsPendingUpload) && !ReceiptHistoryService.IsReturnedOrCanceled(entry);
        _bar.ShowReturn = canReturn;
        UpdateSendButton();
    }

    private static string SendLabel => Tr.T("Отправить на сервер", "Серверге жөнөтүү", "Send to the server", "Sunucuya gönder", "Serverga yuborish");

    /// <summary>2026-10-20: «Отправить на сервер» — только у чека «Не отправлен на сервер»; тогда она одна жёлтая, а
    /// «Печать копии» — обводкой. Пока досылка идёт (сама или по кнопке) — выключена, «Отправляется…».</summary>
    private void UpdateSendButton()
    {
        // 2026-10-29: кнопка и у «Ошибки отправки» — «Повторить отправку».
        var pending = _selected?.Entry.CanSendNow == true;
        SendButton.IsVisible = pending;
        // Неотправленный чек: жёлтая главная — «Отправить на сервер», «Печать» обводкой; иначе главная — «Печать».
        _bar.PrintPrimary = !pending;
        if (!pending)
            return;

        bool busy;
        try
        {
            busy = _sending || IsQueueSending();
        }
        catch (Exception)
        {
            busy = _sending;
        }

        SendButton.IsEnabled = !busy;
        SendButtonText.Text = busy ? ReceiptHistoryService.SendingNowText
            : _selected?.Entry.IsFailedUpload == true
                ? Tr.T("Повторить отправку", "Жөнөтүүнү кайталоо", "Retry sending", "Göndermeyi tekrarla", "Yuborishni takrorlash")
                : SendLabel;
        Avalonia.Automation.AutomationProperties.SetName(SendButton, SendButtonText.Text);
    }

    private async void Send_Click(object? sender, RoutedEventArgs e)
    {
        if (_sending || _selected is not { Entry: { CanSendNow: true } entry } row)
            return;

        _sending = true;
        UpdateSendButton();
        ShowAction(ReceiptHistoryService.SendingNowText, ok: true);
        var startedAt = DateTime.Now;
        (bool Sent, string Message) result;
        try
        {
            result = await SendPending(entry.Id, CancellationToken.None).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"История чеков: «Отправить на сервер» упало: {ex}", "OFFLINE");
            result = (false, Tr.T("Не удалось отправить чек: ", "Чекти жөнөтүү мүмкүн болгон жок: ", "Could not send the receipt: ",
                "Fiş gönderilemedi: ", "Chekni yuborib bo'lmadi: ") + NurMarketKassa.Services.ServerOutageMonitor.UserText(ex));
        }
        finally
        {
            _sending = false;
        }

        // Список — заново: отправленный чек приходит с сервера со статусом «Оплачен» и своим номером.
        _shownDetailId = null;
        _selectedDetail = null;
        await LoadAsync(result.Sent ? null : entry.Id).ConfigureAwait(true);
        if (result.Sent && FindSentReceipt(row, startedAt) is { } sent)
            ReceiptsList.SelectedItem = sent;
        UpdateSendButton();
        if (DetailsPanel.IsVisible)
        {
            ShowAction(result.Message, result.Sent);
        }
        else
        {
            // Чек ушёл, но в списке его не нашли (другой период, поиск) — сообщение над списком.
            NoticeText.Text = result.Message;
            NoticeBorder.IsVisible = true;
        }
    }

    /// <summary>Отправленный чек в обновлённом списке. Запись очереди удаляется после отправки, id продажи на сервере
    /// из неё уже не прочитать — ищем чек с сервера с той же суммой, проведённый после нажатия (новые — первыми).</summary>
    private RowVm? FindSentReceipt(RowVm was, DateTime startedAt) =>
        _rows.Where(r => !r.Entry.IsLocal
                         && Math.Abs(r.Entry.Total - was.Entry.Total) < 0.01m
                         && r.Entry.CreatedAt >= startedAt.AddMinutes(-2))
            .OrderByDescending(r => r.Entry.CreatedAt)
            .FirstOrDefault();

    private void FillDetails(RowVm row, JsonElement detail)
    {
        var entry = row.Entry;
        var lines = new List<LineVm>();
        var names = new List<string>();
        foreach (var line in CartDisplayHelper.EnumerateSaleLineItems(detail))
        {
            var name = CartDisplayHelper.ItemTitle(line); // 2026-11-21: название товара + variant_name
            names.Add(name);

            var qty = CartDisplayHelper.LineQuantity(line);
            var price = (decimal)CartDisplayHelper.UnitPrice(line);
            var lineTotal = decimal.TryParse(CartDisplayHelper.LineTotal(line), NumberStyles.Any, CultureInfo.InvariantCulture, out var parsed)
                ? parsed
                : (decimal)qty * price;
            var discount = LineDiscount(line);
            var returned = entry.IsLocal ? 0 : qty - CartDisplayHelper.RefundableQuantity(line);

            // 2026-10-20, как в макете: «2 × 85» мелко, сумма строки жирно справа; «сом» — только у итога (2026-10-27: суммы как в мобилке — целые без копеек).
            var unit = Str(line, "unit") ?? Str(line, "unit_name") ?? Str(line, "unit_display") ?? "";
            lines.Add(new LineVm
            {
                Name = name,
                QtyPriceText = $"{qty.ToString("0.###", Ru)}{(unit.Length == 0 ? "" : " " + unit)} × {SaleReceiptCardData.Fmt(price)}",
                TotalText = SaleReceiptCardData.Fmt(lineTotal),
                DiscountText = discount > 0
                    ? Tr.T("скидка −", "арзандатуу −", "discount −", "indirim −", "chegirma −") + SaleReceiptCardData.Fmt(discount)
                    : "",
                ReturnedText = returned > 1e-6
                    ? Tr.T("Возвращено: ", "Кайтарылды: ", "Returned: ", "İade edildi: ", "Qaytarildi: ") + returned.ToString("0.###", Ru)
                    : "",
            });
        }

        // 2026-10-20 (живой аудит кассы, К6): после частичного возврата сервер пересчитывает продажу (001836: «Получено
        // 70,59, Сдача 20,19» вместо 100,00 / 28,60, возвращённая строка пропадает). Если касса запомнила продажу до
        // возвратов (SaleReturnLedger) — чек как был, а возвраты — отдельным блоком ниже.
        var ledger = entry.IsLocal ? null : SaleReturnLedger.Get(entry.Id);
        var serverShowsReturns = !entry.IsLocal
            && (ReceiptHistoryService.IsReturnedOrCanceled(entry) || entry.Status == "partially_returned" || lines.Any(l => l.HasReturned));
        var hasReturns = ledger is { Refunds.Count: > 0 } || serverShowsReturns;
        var original = hasReturns && ledger is { Total: > 0m, Lines.Count: > 0 } ? ledger : null;
        if (original is not null)
            lines = OriginalLines(original, detail);

        // 2026-10-27, владелец: «вид чека как в мобилке» — модель общего контрола чека (SaleReceiptCardView): шапка, позиции, скидки,
        // итог, оплата и возвраты отдельным блоком; цифры считают те же функции, что и раньше (деньги не менялись).
        var card = new SaleReceiptCardData { ShowStatusBadge = false };
        FillCardHeader(card, entry, detail);
        foreach (var l in lines)
            card.Lines.Add(new SaleReceiptCardData.Line(l.Name, l.QtyPriceText, l.TotalText, l.HasDiscount ? l.DiscountText : null, l.HasReturned ? l.ReturnedText : null));
        if (lines.Count == 0)
        {
            DetailErrorText.Text = Tr.T("В чеке нет позиций.", "Чекте позиция жок.", "The receipt has no items.", "Fişte kalem yok.", "Chekda pozitsiyalar yo'q.");
            DetailErrorText.IsVisible = true;
        }

        // Поиск находит чек и по товарам, которые стали известны только сейчас.
        if (names.Count > 0)
            entry.SearchText += " " + string.Join(" ", names);

        var (discounts, total, payments) = hasReturns && ledger is { Total: > 0m }
            ? BuildOriginalSummary(ledger)
            : BuildSummary(entry, detail, hideCashDetails: hasReturns);
        foreach (var r in discounts)
            card.BeforeTotal.Add(new SaleReceiptCardData.Row(r.Label, r.Value, r.Value.StartsWith('−') ? 2 : 0));
        card.TotalText = SaleReceiptCardData.Som(total);
        // 2026-10-20 (К6): у пересчитанного сервером чека (касса продажу до возврата не видела) — «Итого после возвратов».
        card.TotalLabel = hasReturns && ledger is not { Total: > 0m }
            ? Tr.T("Итого после возвратов", "Кайтаруудан кийинки жыйынтык", "Total after returns", "İadelerden sonra toplam", "Qaytarishlardan keyingi jami")
            : Tr.T("ИТОГО", "ЖАЛПЫ", "TOTAL", "TOPLAM", "JAMI");
        foreach (var r in payments)
            card.Payment.Add(new SaleReceiptCardData.Row(r.Label, r.Value, r.Accent));
        _card = card;
        ShowReturns(entry, ledger, hasReturns);
        RenderPaper();
    }

    /// <summary>2026-10-27: перерисовать бумагу чека по модели (после загрузки возвратов сервера — тоже).</summary>
    private void RenderPaper()
    {
        if (_card == null)
            return;
        ReceiptPaperHost.Content = SaleReceiptCardView.Build(_card);
        ReceiptPaperHost.IsVisible = true;
    }

    /// <summary>2026-10-20: шапка карточки — те же сведения, что в печатном чеке (SaleReceiptTextBuilder /
    /// CartReceiptTextBuilder): магазин, ИНН и адрес по настройкам чека, «Товарный чек · Кассир»; внизу — клиент и
    /// консультант. Чек нефискальный (решение владельца 16.10) — «Товарный чек», без «Кассовый чек · Приход».
    /// 2026-10-27: теперь заполняет модель общего контрола чека (порядок блоков как у ReceiptView мобилки).</summary>
    private static void FillCardHeader(SaleReceiptCardData card, ReceiptHistoryEntry entry, JsonElement detail)
    {
        var prefs = UserPreferences.Instance;
        var store = (prefs.StoreName ?? "").Trim();
        // «MARKET PLUS» — значение по умолчанию, пока владелец не задал название: на экране — название компании.
        if ((store.Length == 0 || store == "MARKET PLUS") && !string.IsNullOrWhiteSpace(CompanyInfoService.LastCompany?.Name))
            store = CompanyInfoService.LastCompany!.Name!.Trim();
        card.Shop = prefs.ShowStoreName && store.Length > 0 ? store : "NurCRM";
        card.Address = prefs.ShowAddress && !string.IsNullOrWhiteSpace(prefs.StoreAddress) ? prefs.StoreAddress.Trim() : "";
        card.Inn = prefs.ShowInn && !string.IsNullOrWhiteSpace(prefs.StoreInn) ? prefs.StoreInn.Trim() : "";
        card.Title = SaleReceiptCardData.TitleText(false);
        card.Number = entry.ReceiptNumber ?? "";
        card.SaleId = entry.Id ?? ""; // 2026-10-27 (С-12)
        card.DateTimeText = entry.CreatedAt.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture);
        card.Cashier = (entry.Cashier ?? CartDisplayHelper.TryCashierName(detail) ?? "").Trim();
        card.Cashbox = Str(detail, "cashbox_name") ?? Str(detail, "cashbox_display") ?? "";
        card.Shift = SaleReceiptCardData.ShiftNo(detail); // 2026-11-26: shift_no с сервера
        card.Client = Str(detail, "client_name") ?? Str(detail, "client_display") ?? "";
        card.Consultant = Str(detail, "consultant_display") ?? "";
        card.QrUrl = SaleReceiptCardData.EReceiptUrl(detail);
    }

    /// <summary>Строки карточки: скидки (до итога), итог, оплата (после итога). 2026-10-20: способ оплаты — с суммой
    /// («Наличные 209», у смешанной — наличные и безнал отдельно), ниже «Получено» и «Сдача», у долга — остаток.</summary>
    /// <param name="hideCashDetails">2026-10-20 (К6): по чеку были возвраты, а касса продажу до них не видела — «Получено/Сдача»
    /// сервер уже пересчитал (выдуманные цифры), их не показываем.</param>
    private static (List<SummaryVm> Discounts, decimal Total, List<SummaryVm> Payments) BuildSummary(ReceiptHistoryEntry entry, JsonElement detail,
        bool hideCashDetails = false)
    {
        var rows = new List<SummaryVm>();
        var totals = CartTotalsCalculator.Calculate(detail);
        var total = entry.IsLocal
            ? entry.Total
            : SalesWindow.ReadSaleTotal(detail) ?? entry.Total;
        var lineDiscounts = (decimal)totals.LineDiscounts;
        var orderDiscount = (decimal)totals.OrderDiscount;

        // «Сумма без скидок» — только когда она сходится с итогом: три числа, которые
        // противоречат друг другу, хуже одного честного (см. SaleReceiptTextBuilder).
        if (lineDiscounts + orderDiscount > 0.005m
            && Math.Abs((decimal)totals.Subtotal - lineDiscounts - orderDiscount - total) < 0.01m)
            rows.Add(new SummaryVm(Tr.T("Сумма без скидок", "Арзандатуусуз сумма", "Subtotal", "Ara toplam", "Chegirmasiz summa"),
                SaleReceiptCardData.Fmt((decimal)totals.Subtotal)));
        if (lineDiscounts > 0.005m)
            rows.Add(new SummaryVm(Tr.T("Скидка на позиции", "Позицияларга арзандатуу", "Item discounts", "Ürün indirimleri", "Pozitsiyalarga chegirma"),
                "−" + SaleReceiptCardData.Fmt(lineDiscounts)));
        if (orderDiscount > 0.005m)
            rows.Add(new SummaryVm(Tr.T("Скидка на чек", "Чекке арзандатуу", "Receipt discount", "Fiş indirimi", "Chekka chegirma"),
                "−" + SaleReceiptCardData.Fmt(orderDiscount)));

        var pay = new List<SummaryVm>();
        var method = (entry.IsLocal ? entry.PaymentMethod : Str(detail, "payment_method") ?? entry.PaymentMethod).Trim().ToLowerInvariant();
        var received = hideCashDetails ? null : entry.IsLocal ? ParseMoney(entry.Local!.CashReceived) : Money(detail, "cash_received");
        // Долг с предоплатой у офлайн-чека — «debt-cash» / «debt-noncash» (см. CartReceiptTextBuilder).
        if (method.StartsWith("debt-", StringComparison.Ordinal))
            method = "debt";
        switch (method)
        {
            case "mixed" or "split":
                // 2026-10-27 (аудит кассы, С-15): сервер смешанную не разбивает (cash_received = 0), а касса знает доли из окна оплаты
                // (журнал SaleReturnLedger) — для смешанной берём их всегда, а не «Смешанная <итог>» одной строкой.
                if (!entry.IsLocal && SaleReturnLedger.Get(entry.Id) is { Total: > 0m } mixedLedger
                    && mixedLedger.PaidCash + mixedLedger.PaidNonCash > 0.005m)
                {
                    pay.Add(new SummaryVm(ReceiptHistoryService.PaymentLabel("cash"), SaleReceiptCardData.Fmt(mixedLedger.PaidCash)));
                    pay.Add(new SummaryVm(ReceiptHistoryService.PaymentLabel("cashless"), SaleReceiptCardData.Fmt(mixedLedger.PaidNonCash)));
                }
                else if (received is > 0)
                {
                    pay.Add(new SummaryVm(ReceiptHistoryService.PaymentLabel("cash"), SaleReceiptCardData.Fmt(received.Value)));
                    pay.Add(new SummaryVm(ReceiptHistoryService.PaymentLabel("cashless"), SaleReceiptCardData.Fmt(Math.Max(0, total - received.Value))));
                }
                else
                {
                    pay.Add(new SummaryVm(ReceiptHistoryService.PaymentLabel(method), SaleReceiptCardData.Fmt(total)));
                }
                break;
            case "debt":
                pay.Add(new SummaryVm(Tr.T("Оплата", "Төлөм", "Payment", "Ödeme", "To'lov"), ReceiptHistoryService.PaymentLabel(method)));
                // 2026-10-20, владелец (долг Д5): у долга — «Оплачено» (внесено при продаже).
                if (received is > 0)
                    pay.Add(new SummaryVm(Tr.T("Внесено", "Киргизилди", "Paid in", "Alınan", "Kiritildi"), SaleReceiptCardData.Fmt(received.Value)));
                break;
            case "":
                break;
            default:
                // 2026-10-27, как в мобилке: «Наличными 500» (внесено), ниже «Сдача» жирно.
                pay.Add(new SummaryVm(ReceiptHistoryService.PaymentLabel(method), SaleReceiptCardData.Fmt(method == "cash" && received is > 0 ? received.Value : total)));
                if (method == "cash" && received is > 0)
                {
                    var change = (entry.IsLocal ? null : Money(detail, "change")) ?? Math.Max(0, received.Value - total);
                    pay.Add(new SummaryVm(Tr.T("Сдача", "Кайтарым", "Change", "Para üstü", "Qaytim"), SaleReceiptCardData.Fmt(change), accent: 3));
                }
                break;
        }

        if (!entry.IsLocal && method == "debt" && !CartDisplayHelper.IsSaleFullyReturned(detail) // 2026-11-01: у возвращённого целиком чека сервер оставляет старый долг
            && (Money(detail, "remaining_debt") ?? Money(detail, "debt_amount")) is { } debt && debt >= 0)
        {
            // 2026-11-26 (жёсткая сверка): остаток 0 (долг погашен позже полностью) тоже входит — «Внесено 200 · Погашено позже 300 · Долг 0»; без оплат долга и с остатком 0 строк нет, как раньше.
            // 2026-11-26 (владелец, чек 000006: «Внесено 500 · Долг 454,25» при итоге 1 074,25 — «пропадает сумма 120»): сервер показывает ТЕКУЩИЙ остаток долга, а оплаты
            // долга клиента, которые он зачёл на этот чек, на экране нигде не названы. Теперь строка «Погашено позже» объясняет разницу: итог − внесено при продаже − остаток.
            var paidAtSale = SaleReturnLedger.Get(entry.Id) is { Total: > 0m } paidLedger ? paidLedger.PaidCash + paidLedger.PaidNonCash : received;
            // 2026-11-26 (Умар 16:20): сервер отдаёт оплаты долга по чеку (debt_payments) — «Погашено позже» берётся из них, ниже список «дата · способ — сумма»; нет поля — прежний расчёт
            var serverPays = SaleReceiptCardData.DebtPayments(detail);
            var (paidLater, showDebt) = SaleReceiptCardData.DebtTail(total, paidAtSale, debt, serverPays?.Sum(x => x.Amount));
            if (paidLater is { } later)
            {
                pay.Add(new SummaryVm(SaleReceiptCardData.DebtPaidLaterLabel, SaleReceiptCardData.Fmt(later)));
                foreach (var payment in serverPays ?? (IReadOnlyList<SaleReceiptCardData.DebtPaymentLine>)Array.Empty<SaleReceiptCardData.DebtPaymentLine>())
                {
                    var (label, value) = SaleReceiptCardData.DebtPaymentRow(payment);
                    pay.Add(new SummaryVm(label, value));
                }
            }
            if (showDebt)
                pay.Add(new SummaryVm(Tr.T("Долг", "Карыз", "Debt", "Borç", "Qarz"), SaleReceiptCardData.Fmt(debt), accent: 1));
        }
        if (!entry.IsLocal && method == "debt")
            AddDebtDueRows(pay, SaleReturnLedger.Get(entry.Id));

        return (rows, total, pay);
    }

    /// <summary>2026-10-20, владелец (долг Д5): «Вернуть до» или график рассрочки и клиент — из журнала кассы (запись при оплате).</summary>
    private static void AddDebtDueRows(List<SummaryVm> pay, SaleLedgerEntry? ledger)
    {
        if (ledger is null)
            return;
        if (ledger.DebtSchedule.Count > 1)
        {
            var no = 0;
            foreach (var p in ledger.DebtSchedule)
                pay.Add(new SummaryVm(Tr.T($"{++no}-й платёж до ", $"{no}-төлөм ", $"Payment {no} by ", $"{no}. ödeme ", $"{no}-to'lov ")
                                      + p.Date.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture), SaleReceiptCardData.Fmt(p.Amount)));
        }
        else if (ledger.DebtDueDate is { } due)
        {
            pay.Add(new SummaryVm(Tr.T("Вернуть до", "Кайтаруу мөөнөтү", "Repay by", "Son ödeme", "Qaytarish muddati"),
                due.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture), accent: 1));
        }
        if (CartReceiptTextBuilder.MaskPhone(ledger.ClientPhone) is { Length: > 0 } phone)
            pay.Add(new SummaryVm(Tr.T("Телефон клиента", "Кардардын телефону", "Client phone", "Müşteri telefonu", "Mijoz telefoni"), phone));
    }

    /// <summary>2026-10-20 (живой аудит кассы, К6): строки продажи до возвратов (снимок журнала возвратов); у каждой — сколько
    /// уже возвращено (по возвратам этой кассы, иначе по серверу).</summary>
    private static List<LineVm> OriginalLines(SaleLedgerEntry ledger, JsonElement detail)
    {
        var returnedByLine = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in ledger.Refunds.SelectMany(r => r.Lines))
        {
            if (!string.IsNullOrEmpty(line.LineId))
                returnedByLine[line.LineId] = (returnedByLine.TryGetValue(line.LineId, out var q) ? q : 0) + line.Quantity;
        }
        foreach (var line in CartDisplayHelper.EnumerateSaleLineItems(detail))
        {
            if (ReturnLineCheck.SaleItemId(line) is { } id && !returnedByLine.ContainsKey(id)) // 2026-11-11: sale_item_id = id строки чека (контракт Умара)
            {
                var serverReturned = CartDisplayHelper.LineQuantity(line) - CartDisplayHelper.RefundableQuantity(line);
                if (serverReturned > 1e-6)
                    returnedByLine[id] = serverReturned;
            }
        }

        var result = new List<LineVm>();
        foreach (var line in ledger.Lines)
        {
            var returned = line.LineId is { } id && returnedByLine.TryGetValue(id, out var r) ? Math.Min(r, line.Quantity) : 0;
            result.Add(new LineVm
            {
                Name = line.Name,
                QtyPriceText = $"{line.Quantity.ToString("0.###", Ru)} × {SaleReceiptCardData.Fmt(line.UnitPrice)}",
                TotalText = SaleReceiptCardData.Fmt(line.Total),
                ReturnedText = returned > 1e-6
                    ? Tr.T("Возвращено: ", "Кайтарылды: ", "Returned: ", "İade edildi: ", "Qaytarildi: ") + returned.ToString("0.###", Ru)
                    : "",
            });
        }
        return result;
    }

    /// <summary>2026-10-20 (К6): итог, оплата, «Получено/Сдача» — как при продаже (журнал возвратов), а не как их пересчитал сервер.</summary>
    private static (List<SummaryVm> Discounts, decimal Total, List<SummaryVm> Payments) BuildOriginalSummary(SaleLedgerEntry ledger)
    {
        var rows = new List<SummaryVm>();
        var orderDiscount = ledger.LinesTotal - ledger.Total;
        if (ledger.LinesTotal > 0m && orderDiscount > 0.005m)
        {
            rows.Add(new SummaryVm(Tr.T("Сумма без скидки на чек", "Чекке арзандатуусуз сумма", "Before the receipt discount", "Fiş indirimi öncesi", "Chek chegirmasisiz summa"),
                SaleReceiptCardData.Fmt(ledger.LinesTotal)));
            rows.Add(new SummaryVm(Tr.T("Скидка на чек", "Чекке арзандатуу", "Receipt discount", "Fiş indirimi", "Chekka chegirma"),
                "−" + SaleReceiptCardData.Fmt(orderDiscount)));
        }

        var pay = new List<SummaryVm>();
        switch (ledger.Method)
        {
            case "cash":
                pay.Add(new SummaryVm(ReceiptHistoryService.PaymentLabel("cash"), SaleReceiptCardData.Fmt(ledger.Received is > 0m ? ledger.Received.Value : ledger.Total)));
                if (ledger.Received is > 0m)
                {
                    pay.Add(new SummaryVm(Tr.T("Сдача", "Кайтарым", "Change", "Para üstü", "Qaytim"),
                        SaleReceiptCardData.Fmt(ledger.Change ?? Math.Max(0m, ledger.Received.Value - ledger.Total)), accent: 3));
                }
                break;
            case "mixed" or "split":
                pay.Add(new SummaryVm(ReceiptHistoryService.PaymentLabel("cash"), SaleReceiptCardData.Fmt(ledger.PaidCash)));
                pay.Add(new SummaryVm(ReceiptHistoryService.PaymentLabel("cashless"), SaleReceiptCardData.Fmt(ledger.PaidNonCash)));
                break;
            case "debt":
                pay.Add(new SummaryVm(Tr.T("Оплата", "Төлөм", "Payment", "Ödeme", "To'lov"), ReceiptHistoryService.PaymentLabel("debt")));
                if (ledger.PaidCash + ledger.PaidNonCash > 0.005m)
                    pay.Add(new SummaryVm(Tr.T("Внесено", "Киргизилди", "Paid in", "Alınan", "Kiritildi"), SaleReceiptCardData.Fmt(ledger.PaidCash + ledger.PaidNonCash)));
                // 2026-12-01: предоплата долга безналом — способ виден в истории чеков
                if (ledger.PaidNonCash > 0.005m)
                {
                    if (ledger.PaidCash > 0.005m)
                        pay.Add(new SummaryVm(ReceiptHistoryService.PaymentLabel("cash"), SaleReceiptCardData.Fmt(ledger.PaidCash)));
                    pay.Add(new SummaryVm(ReceiptHistoryService.PaymentLabel("cashless"), SaleReceiptCardData.Fmt(ledger.PaidNonCash)));
                }
                pay.Add(new SummaryVm(Tr.T("Долг", "Карыз", "Debt", "Borç", "Qarz"), SaleReceiptCardData.Fmt(ledger.Debt), accent: 1));
                AddDebtDueRows(pay, ledger);
                break;
            case "":
                break;
            default:
                pay.Add(new SummaryVm(ReceiptHistoryService.PaymentLabel(ledger.Method), SaleReceiptCardData.Fmt(ledger.Total)));
                break;
        }

        return (rows, ledger.Total, pay);
    }

    private CancellationTokenSource? _returnsCts;

    /// <summary>2026-10-20 (живой аудит кассы, К6): блок «Возвраты» под чеком — когда, что, на сколько и чем вернули. Возвраты этой
    /// кассы — из журнала возвратов (суммы кассы с долей скидки на чек); иначе — список возвратов сервера по чеку.</summary>
    private void ShowReturns(ReceiptHistoryEntry entry, SaleLedgerEntry? ledger, bool hasReturns)
    {
        _returnsCts?.Cancel();
        _returnsEdit.Hide(); // 2026-11-11
        if (_card is null || !hasReturns)
            return;
        // 2026-10-27: блок идёт в модель общего контрола чека (под оплатой).
        _card.ReturnsCaption = Tr.T("Возвраты", "Кайтаруулар", "Returns", "İadeler", "Qaytarishlar");

        if (ledger is { Refunds.Count: > 0 })
        {
            var rows = new List<SummaryVm>();
            foreach (var refund in ledger.Refunds.OrderBy(r => r.At))
            {
                var what = refund.Whole && refund.Lines.Count == 0
                    ? Tr.T("весь чек", "бүт чек", "whole receipt", "tüm fiş", "butun chek")
                    : string.Join(", ", refund.Lines.Select(l => l.Quantity is > 0 and not 1 ? $"{l.Name} × {l.Quantity.ToString("0.###", Ru)}" : l.Name));
                rows.Add(new SummaryVm(what, "−" + SaleReceiptCardData.Fmt(refund.Amount), meta: refund.At.LocalDateTime.ToString("dd.MM HH:mm", CultureInfo.InvariantCulture))); // 2026-11-20: дата отдельной строкой карточки возврата
                var how = new List<string>();
                if (refund.Cash > 0.005m)
                    how.Add(Tr.T("наличными ", "накталай ", "cash ", "nakit ", "naqd ") + SaleReceiptCardData.Fmt(refund.Cash));
                if (refund.NonCash > 0.005m)
                    how.Add(Tr.T("на карту/перевод ", "картага/которуу ", "card/transfer ", "kart/havale ", "karta/o'tkazma ") + SaleReceiptCardData.Fmt(refund.NonCash));
                if (refund.DebtReduced > 0.005m)
                    how.Add(Tr.T("в счёт долга ", "карыздын эсебинен ", "against the debt ", "borçtan ", "qarz hisobidan ") + SaleReceiptCardData.Fmt(refund.DebtReduced));
                if (how.Count > 0)
                    rows.Add(new SummaryVm("   " + string.Join(" · ", how), ""));
            }
            rows.Add(new SummaryVm(Tr.T("Возвращено всего", "Бардыгы кайтарылды", "Returned in total", "Toplam iade", "Jami qaytarildi"),
                "−" + SaleReceiptCardData.Fmt(ledger.Refunded)));
            foreach (var r in rows)
                _card.Returns.Add(new SaleReceiptCardData.Row(r.Label, r.Value, 0, r.Meta, r.Badge));
            if (!entry.IsLocal) // 2026-11-11: кнопка «Правка возвратов» — по списку возвратов сервера (can_edit/can_void)
                _ = _returnsEdit.LoadForAsync(entry.Id, entry.ReceiptNumber ?? "");
            return;
        }

        var cts = new CancellationTokenSource();
        _returnsCts = cts;
        _ = LoadServerReturnsAsync(entry.Id, cts);
    }

    private async Task LoadServerReturnsAsync(string saleId, CancellationTokenSource cts)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(8));
            // 2026-11-11: при признаке pos_return_edit_24h — и аннулированные (status=all): строка с меткой «АННУЛИРОВАН», без суммы
            var list = await NurMarketKassa.Services.Api.NurCrmReportsApi.ListReturnsAsync(null, null, saleId: saleId, ct: timeout.Token,
                includeVoided: ReturnEditGate.FeatureOn(ReturnDocKind.Customer)).ConfigureAwait(true);
            if (cts.IsCancellationRequested || list is null || !string.Equals(_selected?.Entry.Id, saleId, StringComparison.OrdinalIgnoreCase))
                return;
            var mine = list.Where(r => string.Equals(r.SaleId, saleId, StringComparison.OrdinalIgnoreCase)).OrderBy(r => r.CreatedAt).ToList();
            if (mine.Count == 0)
                return;
            _returnsEdit.ShowFor(saleId, _selected?.Entry.ReceiptNumber ?? "", mine);
            // 2026-11-20: возврат — карточка «дата / название / плашка статуса, сумма справа» (длинная строка с «АННУЛИРОВАН» вылезала за чек, сумма рвалась по цифре)
            var rows = mine.Select(r => new SummaryVm(
                    string.IsNullOrWhiteSpace(r.ItemsText)
                        ? (r.IsFull ? Tr.T("весь чек", "бүт чек", "whole receipt", "tüm fiş", "butun chek") : "")
                        : r.ItemsText,
                    NurMarketKassa.Services.Api.NurCrmReportsApi.IsVoided(r) ? "" : "−" + SaleReceiptCardData.Fmt(r.Amount),
                    meta: r.CreatedAt?.LocalDateTime.ToString("dd.MM HH:mm", CultureInfo.InvariantCulture) ?? "—",
                    badge: NurMarketKassa.Services.Api.NurCrmReportsApi.IsVoided(r) ? ReturnEditErrors.VoidedMark() : null))
                .ToList();
            rows.Add(new SummaryVm(Tr.T("По данным сервера", "Сервердин маалыматы боюнча", "According to the server", "Sunucu verilerine göre", "Server ma'lumotlariga ko'ra"), ""));
            if (_card is null || !string.Equals(_selected?.Entry.Id, saleId, StringComparison.OrdinalIgnoreCase))
                return;
            _card.Returns.Clear();
            foreach (var r in rows)
                _card.Returns.Add(new SaleReceiptCardData.Row(r.Label, r.Value, 0, r.Meta, r.Badge));
            RenderPaper();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            PosLogger.Log($"История чеков: возвраты по чеку {saleId} не загружены: {ex.Message}", "WARNING");
        }
    }

    // ── Действия ──

    private async Task PrintCopyAsync()
    {
        if (_printing || _selected is not { } row || _selectedDetail is not { } detail)
            return;

        _printing = true;
        ShowAction(Tr.T("Печатаю копию…", "Көчүрмөсү басылып жатат…", "Printing a copy…", "Kopya yazdırılıyor…", "Nusxa chop etilmoqda…"), ok: true);
        try
        {
            var text = ReceiptHistoryService.BuildReprintText(row.Entry, detail);
            if (row.Entry.Local is null)
                text = await ReceiptHistoryService.WithShareLinkAsync(text, row.Entry.Id, detail).ConfigureAwait(true); // 2026-11-26: QR со ссылкой на красивый чек
            var error = await ReceiptHistoryService.PrintAsync(text).ConfigureAwait(true);
            ShowAction(error ?? Tr.T("Копия чека напечатана.", "Чектин көчүрмөсү басылып чыкты.", "The receipt copy has been printed.", "Fiş kopyası yazdırıldı.", "Chek nusxasi chop etildi."),
                ok: error == null);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"История чеков: печать копии не удалась: {ex}", "PRINTER");
            ShowAction(Tr.T("Не удалось напечатать чек: ", "Чекти басып чыгаруу мүмкүн болгон жок: ", "Could not print the receipt: ", "Fiş yazdırılamadı: ", "Chekni chop etib bo'lmadi: ") + ServerOutageMonitor.PrintFailureText(ex), ok: false);
        }
        finally
        {
            _printing = false;
        }
    }

    // 2026-10-03, владелец: «нужна кнопка для печати документов из чека». Товарный чек или накладная на A4.
    private void DocReceipt_Click(object? sender, RoutedEventArgs e) => OpenDocument(SaleDocumentHtmlBuilder.Kind.SalesReceipt);

    private void DocWaybill_Click(object? sender, RoutedEventArgs e) => OpenDocument(SaleDocumentHtmlBuilder.Kind.Waybill);

    private void OpenDocument(SaleDocumentHtmlBuilder.Kind kind)
    {
        if (_selected is not { } row || _selectedDetail is not { } detail)
            return;
        try
        {
            var total = row.Entry.IsLocal ? row.Entry.Total : SalesWindow.ReadSaleTotal(detail) ?? row.Entry.Total;
            SaleDocumentHtmlBuilder.OpenForPrint(detail, row.Entry.ReceiptNumber, total, kind);
            ShowAction(Tr.T("Документ открыт в браузере — там же окно печати.", "Документ браузерде ачылды — басып чыгаруу терезеси ошол жерде.",
                "The document opened in the browser with the print dialog.", "Belge tarayıcıda yazdırma penceresiyle açıldı.",
                "Hujjat brauzerda chop etish oynasi bilan ochildi."), ok: true);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"История чеков: документ не открыт: {ex}", "PRINTER");
            ShowAction(Tr.T("Документ не открылся: ", "Документ ачылган жок: ", "The document did not open: ", "Belge açılmadı: ", "Hujjat ochilmadi: ") + ServerOutageMonitor.UserText(ex), ok: false);
        }
    }

    /// <summary>«Вернуть…» — то же окно возврата, что и в меню, сразу с этим чеком.</summary>
    private async Task ReturnAsync()
    {
        if (_selected is not { } row || (row.Entry.IsLocal && !row.Entry.IsPendingUpload))
            return;

        if (!CanReturn())
        {
            ShowAction(Tr.T("Недостаточно прав для возврата.", "Кайтарууга укук жетишсиз.", "You do not have permission to make returns.", "İade yapma yetkiniz yok.", "Qaytarish uchun huquq yetarli emas."), ok: false);
            return;
        }

        // 2026-10-29: чек из очереди или нет связи — возврат без связи (владелец разрешил): операция встанет в очередь и уйдёт на сервер после чека.
        if (row.Entry.IsLocal || OfflineModeHelper.SellLocally)
        {
            ReturnWasOpened = true;
            await OfflineOperationsWindow.OpenAsync(this, OfflineOperationsWindow.Mode.Return, row.Entry.Id).ConfigureAwait(true);
            _shownDetailId = null;
            _selectedDetail = null;
            await LoadAsync(row.Entry.Id).ConfigureAwait(true);
            return;
        }

        // 2026-11-01 (М-1, контрольный аудит): онлайн-возврат без открытой смены не попадал ни в один Z — сначала «откройте смену».
        if (string.IsNullOrEmpty(PosApp.ActiveShiftId))
        {
            ShowAction(Tr.T("Откройте смену, чтобы оформить возврат.", "Кайтарууну жасоо үчүн сменаны ачыңыз.", "Open a shift to make a return.", "İade yapmak için vardiya açın.", "Qaytarishni rasmiylashtirish uchun smenani oching."), ok: false);
            return;
        }

        try
        {
            ReturnWasOpened = true;
            var dialog = App.GetRequiredService<ReturnSaleDialog>();
            dialog.InitialSaleId = row.Entry.Id;
            dialog.InitialReceiptNumber = row.Entry.ReceiptNumber;
            await PosDialogHost.ShowAsync(dialog, this).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"История чеков: окно возврата не открылось: {ex}", "WARNING");
            ShowAction(Tr.T("Не удалось открыть возврат: ", "Кайтарууну ачуу мүмкүн болгон жок: ", "Could not open the return: ", "İade açılamadı: ", "Qaytarishni ochib bo'lmadi: ") + NurMarketKassa.Services.ServerOutageMonitor.UserText(ex), ok: false);
            return;
        }

        // После возврата у чека другой статус и состав — перечитываем.
        _shownDetailId = null;
        _selectedDetail = null;
        await LoadAsync(row.Entry.Id).ConfigureAwait(true);
    }

    private void ShowAction(string text, bool ok)
    {
        ActionMessage.Text = text;
        // Кисти лежат в словарях темы: FindResource без темы их не видит и отдаёт UnsetValue —
        // приведение к IBrush роняло окно ещё до печати (найдено тестом 2026-09-27).
        if (Avalonia.Application.Current?.TryFindResource(ok ? "BrushUiStatusOk" : "BrushDanger", ActualThemeVariant, out var brush) == true
            && brush is Avalonia.Media.IBrush foreground)
            ActionMessage.Foreground = foreground;
        ActionMessage.IsVisible = !string.IsNullOrWhiteSpace(text);
    }

    private static bool CanReturn()
    {
        try
        {
            // 2026-10-05, владелец: на сайте возврат есть и на «Старте» — тариф не проверяем, только право.
            return App.GetRequiredService<IPermissionService>().HasPermission(PosPermissions.EmployeeReturn);
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static decimal LineDiscount(JsonElement line)
    {
        foreach (var key in new[] { "discount_total", "line_discount", "discount" })
        {
            if (Money(line, key) is { } value && value > 0)
                return value;
        }

        return 0;
    }

    private static decimal? Money(JsonElement obj, string key)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(key, out var v))
            return null;
        return JsonNumericReader.TryToDouble(v, out var d) ? (decimal)d : null;
    }

    private static decimal? ParseMoney(string? text) =>
        decimal.TryParse((text ?? "").Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out var value) ? value : null;

    private static string? Str(JsonElement obj, string key) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(key, out var v)
            && v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString())
            ? v.GetString()!.Trim()
            : null;

    // ── Строки для разметки ──

    private sealed class RowVm
    {
        public RowVm(ReceiptHistoryEntry entry)
        {
            Entry = entry;
            StatusText = ReceiptHistoryService.StatusLabel(entry);
            IsDanger = entry.IsFailedUpload || ReceiptHistoryService.IsReturnedOrCanceled(entry);
            IsWarn = !IsDanger && (entry.IsPendingUpload || (!entry.IsLocal && entry.Status == "partially_returned"));
            IsInfo = !entry.IsLocal && entry.Status == "debt";
        }

        public ReceiptHistoryEntry Entry { get; }

        // 2026-10-22 (модалки, пакет 1, живой аудит): диктор читал у строки истории «ReceiptHistoryWindow+RowVm» —
        // теперь «Чек 001788, 12:40, 1 620,00 сом, Возврат».
        public override string ToString() =>
            Tr.T("Чек", "Чек", "Receipt", "Fiş", "Chek") + $" {NumberText}, {TimeText}, {TotalText}"
            + (string.IsNullOrWhiteSpace(StatusText) ? "" : ", " + StatusText);

        public string NumberText => Entry.ReceiptNumber;

        public string TimeText => Entry.CreatedAt.Date == DateTime.Today
            ? Entry.CreatedAt.ToString("HH:mm", CultureInfo.InvariantCulture)
            : Entry.CreatedAt.ToString("dd.MM  HH:mm", CultureInfo.InvariantCulture);

        public string SummaryText => string.IsNullOrWhiteSpace(Entry.FirstItemName) ? "—" : Entry.FirstItemName;

        public string SubText => string.IsNullOrWhiteSpace(Entry.Cashier)
            ? ReceiptHistoryService.PaymentLabel(Entry.PaymentMethod)
            : Entry.Cashier + "  ·  " + ReceiptHistoryService.PaymentLabel(Entry.PaymentMethod);

        // 2026-10-20 (живой аудит кассы, К6): после возврата сервер уменьшает итог продажи (001840: 50,00 вместо 75,00) —
        // в списке, как в карточке, сумма продажи (журнал возвратов кассы), статус «Возврат» рядом.
        public string TotalText => ReceiptHistoryService.Money(
            !Entry.IsLocal && SaleReturnLedger.Get(Entry.Id) is { Total: > 0m, Refunds.Count: > 0 } l ? l.Total : Entry.Total);

        public string StatusText { get; }

        public bool IsWarn { get; }

        public bool IsDanger { get; }

        public bool IsInfo { get; }
    }

    private sealed class LineVm
    {
        public string Name { get; init; } = "";
        public string QtyPriceText { get; init; } = "";
        public string TotalText { get; init; } = "";
        public string DiscountText { get; init; } = "";
        public bool HasDiscount => DiscountText.Length > 0;
        public string ReturnedText { get; init; } = "";
        public bool HasReturned => ReturnedText.Length > 0;
    }

    private sealed class SummaryVm
    {
        public SummaryVm(string label, string value, bool isTotal = false, int accent = 0, string? meta = null, string? badge = null)
        {
            Label = label;
            Value = value;
            IsTotal = isTotal;
            Accent = accent;
            Meta = meta;
            Badge = badge;
        }

        /// <summary>2026-11-20: у строки возврата — дата/время и плашка статуса (см. SaleReceiptCardData.Row).</summary>
        public string? Meta { get; }
        public string? Badge { get; }

        /// <summary>2026-10-27: 0 — обычная, 1 — цвет долга, 2 — цвет скидки, 3 — жирная (сдача); как у SaleReceiptCardData.Row.</summary>
        public int Accent { get; }

        public string Label { get; }
        public string Value { get; }
        public bool IsTotal { get; }
    }
}
