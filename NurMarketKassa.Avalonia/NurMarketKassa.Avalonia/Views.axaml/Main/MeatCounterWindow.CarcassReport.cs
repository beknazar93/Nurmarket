using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.AvaloniaHost.Views.Controls;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views;

/// <summary>2026-12-22 (ТЗ «Туши по описанию владельца», п. 9, решение «делай как рекомендуешь»): вкладка «По тушам» окна «Мясной отдел» — как отчёт «по категориям».
/// Сверху период и итог (туш, продано кг, выручка, себестоимость, прибыль туш с сервера, туш за месяц по дате прихода); ниже по каждой туше — товары: продано кг, доля, выручка,
/// себестоимость = продано × закупка за кг ИМЕННО этой туши, прибыль, остаток, списания/брак. «По дням» — по кнопке, из allocations чеков периода (lot_no «ТУША-N»).
/// Без права видеть закупку себестоимость и прибыль скрыты. Счёт — <see cref="MeatCarcassReportBuilder"/> и <see cref="MeatCarcassDaysBuilder"/>; здесь только разметка.</summary>
public sealed partial class MeatCounterWindow
{
    private MeatPeriodKind _cKind = MeatPeriodKind.Month;
    private readonly Dictionary<MeatPeriodKind, Button> _cPeriodButtons = [];
    private readonly CalendarDatePicker _cFrom = new() { SelectedDateFormat = CalendarDatePickerFormat.Short, MinHeight = 48, MinWidth = 150 };
    private readonly CalendarDatePicker _cTo = new() { SelectedDateFormat = CalendarDatePickerFormat.Short, MinHeight = 48, MinWidth = 150 };
    private readonly StackPanel _cCustomRow = new() { Orientation = Orientation.Horizontal, Spacing = 8, IsVisible = false, VerticalAlignment = VerticalAlignment.Bottom };
    private readonly TextBlock _cStatus = new ThemedText("NurFontCaption") { TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel _cSummaryHost = new() { Spacing = 8 };
    private readonly StackPanel _cListHost = new() { Spacing = 10 };
    private readonly StackPanel _cDaysHost = new() { Spacing = 8 };
    private Button? _cDaysButton;
    private CancellationTokenSource? _cLoadCts;
    private CancellationTokenSource? _cDaysCts;
    private bool _cLoadedOnce;
    private MeatCarcassReportInput? _cInput;
    private MeatCarcassReport? _cReport;
    private (DateTime From, DateTime To) _cRange;
    private MeatCarcassDays? _cDays;
    private Button? _cExport;

    /// <summary>Для проверок: последний собранный отчёт «По тушам».</summary>
    public MeatCarcassReport? CarcassReportForTests => _cReport;

    /// <summary>Для проверок: загрузить вкладку «По тушам» (как при первом показе).</summary>
    public Task LoadCarcassReportForTestsAsync() => LoadCarcassReportAsync();

    /// <summary>Для проверок: нажать «Показать по дням».</summary>
    public Task LoadCarcassDaysForTestsAsync() => LoadCarcassDaysAsync();

    private Control BuildCarcassReport()
    {
        var page = new StackPanel { Spacing = 12, Margin = new Thickness(0, 4, 0, 16) };
        var period = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var kind in new[] { MeatPeriodKind.Today, MeatPeriodKind.Yesterday, MeatPeriodKind.Week, MeatPeriodKind.Month, MeatPeriodKind.Custom })
        {
            var button = ActionButton(MeatPeriods.Title(kind), kind == _cKind);
            button.Margin = new Thickness(0, 0, 8, 8);
            var k = kind;
            button.Click += async (_, _) => await SelectCarcassPeriodAsync(k).ConfigureAwait(true);
            _cPeriodButtons[kind] = button;
            period.Children.Add(button);
        }
        var today = _o.Today().Date;
        _cFrom.SelectedDate = new DateTime(today.Year, today.Month, 1);
        _cTo.SelectedDate = today;
        Avalonia.Automation.AutomationProperties.SetName(_cFrom, Tr.T("Период с", "Мөөнөт башталышы", "Period from", "Dönem başı", "Davr boshi"));
        Avalonia.Automation.AutomationProperties.SetName(_cTo, Tr.T("Период по", "Мөөнөт аягы", "Period to", "Dönem sonu", "Davr oxiri"));
        var show = ActionButton(Tr.T("Показать", "Көрсөтүү", "Show", "Göster", "Ko'rsatish"), false);
        show.Click += async (_, _) => await LoadCarcassReportAsync().ConfigureAwait(true);
        _cCustomRow.Children.Add(_cFrom);
        _cCustomRow.Children.Add(_cTo);
        _cCustomRow.Children.Add(show);
        _cCustomRow.Margin = new Thickness(0, 0, 0, 8);
        period.Children.Add(_cCustomRow);
        // 2026-12-22 (аудит 22.12, п. 7): выгрузка «По тушам» в Excel — как в других отчётах владельца
        _cExport = ActionButton(Tr.T("Выгрузить в Excel", "Excel'ге жүктөө", "Export to Excel", "Excel'e aktar", "Excel'ga yuklash"), false);
        _cExport.Name = "CarcassReportExport";
        _cExport.Margin = new Thickness(0, 0, 8, 8);
        _cExport.IsEnabled = false;
        _cExport.Click += async (_, _) => await ExportMeatTableAsync(BuildCarcassExportTable()).ConfigureAwait(true);
        period.Children.Add(_cExport);
        page.Children.Add(period);
        // создание туши — то же окно «Новая туша», что и на вкладке «Отчёт» (вид из списка, вес × цена = сумма сама); видно при праве и включённом модуле
        if (CarcassCreateDialog.CanCreate())
        {
            var create = ActionButton(Tr.T("＋ Создать тушу", "＋ Союш түзүү", "＋ Create carcass", "＋ Karkas oluştur", "＋ Tusha yaratish"), true);
            create.Name = "CarcassReportCreateButton";
            create.HorizontalAlignment = HorizontalAlignment.Left;
            create.Click += async (_, _) =>
            {
                if (_actionBusy)
                    return;
                _actionBusy = true;
                try
                {
                    if (await CarcassCreateDialog.OpenAsync(this).ConfigureAwait(true) is { Ok: true })
                        await LoadCarcassReportAsync().ConfigureAwait(true);
                }
                finally
                {
                    _actionBusy = false;
                }
            };
            page.Children.Add(create);
        }
        page.Children.Add(Soft(_cStatus));

        page.Children.Add(Card(Tr.T("Итого по тушам", "Союштар боюнча жыйынтык", "Carcass totals", "Karkas toplamı", "Tushalar bo'yicha jami"), _cSummaryHost,
            Tr.T("В отчёт входят туши, поступившие за период, и ещё открытые. Цифры по туше — за всё время туши: сервер по датам их не делит. Продажи за конкретные дни — в блоке «По дням».",
                "Отчётко мезгилде келген жана дагы ачык союштар кирет. Союштун сандары — союштун бүт мезгили үчүн: сервер аларды күндөргө бөлбөйт. Белгилүү күндөрдүн сатуулары — «Күндөр боюнча» блогунда.",
                "The report has carcasses received in the period and those still open. A carcass's figures cover its whole life: the server does not split them by date. Sales for specific days are in the “By day” block.",
                "Rapora dönemde gelen ve hâlâ açık karkaslar girer. Karkas rakamları tüm süresini kapsar: sunucu bunları tarihe göre bölmez. Belirli günlerin satışları «Günlere göre» bölümündedir.",
                "Hisobotga davrda kelgan va hali ochiq tushalar kiradi. Tusha raqamlari — tushaning butun davri uchun: server ularni sanalarga bo'lmaydi. Aniq kunlar sotuvi — «Kunlar bo'yicha» blokida.")));
        page.Children.Add(Card(Tr.T("Туши и товары", "Союштар жана товарлар", "Carcasses and products", "Karkaslar ve ürünler", "Tushalar va tovarlar"), _cListHost,
            // 2026-12-22 (аудит 22.12, п. 1): прибыль туши — серверная (как на вкладке «Отчёт»); товары — пояснение, разница — отдельной строкой. Без права на закупку — без слов о себестоимости.
            !CanSee
            ? Tr.T("По каждой туше: сколько продано и выручка, по товарам — продано, остаток и списания.",
                "Ар бир союш боюнча: канча сатылды жана түшүм, товарлар боюнча — сатылды, калдык жана эсептен чыгаруулар.",
                "For each carcass: kg sold and revenue; per product — sold, left and write-offs.",
                "Her karkas için: satılan kg ve ciro; ürün bazında — satılan, kalan ve silinenler.",
                "Har bir tusha bo'yicha: sotilgan kg va tushum; tovarlar bo'yicha — sotilgan, qoldiq va hisobdan chiqarilgan.")
            : Tr.T("Прибыль туши — как её считает сервер (с потерями разделки, списаниями и доп. расходами), то же число, что на вкладке «Отчёт». По товарам: себестоимость = продано кг × закупка за кг этой туши; разница с прибылью туши — отдельной строкой.",
                "Союштун пайдасы — сервер эсептегендей (бөлүүдөгү жоготуу, эсептен чыгаруу жана кошумча чыгымдар менен), «Отчёт» өтмөгүндөгү сан. Товарлар боюнча: өздүк нарк = сатылган кг × ушул союштун 1 кг баасы; союштун пайдасынан айырмасы — өзүнчө сапта.",
                "Carcass profit is the server's (with cutting losses, write-offs and extra expenses) — the same figure as on the “Report” tab. Per product: cost = kg sold × this carcass's price per kg; the difference from the carcass profit is a separate line.",
                "Karkas kârı sunucunun hesapladığıdır (parçalama kaybı, silinenler ve ek giderlerle) — «Rapor» sekmesindeki rakamın aynısı. Ürün bazında: maliyet = satılan kg × bu karkasın kilo fiyatı; karkas kârıyla fark ayrı satırda.",
                "Tusha foydasi — server hisoblaganidek (bo'laklash yo'qotishi, hisobdan chiqarish va qo'shimcha xarajatlar bilan), «Hisobot» yorlig'idagi raqamning o'zi. Tovarlar bo'yicha: tannarx = sotilgan kg × shu tushaning 1 kg narxi; tusha foydasidan farqi — alohida qatorda.")));

        if (_o.LoadCarcassDays is not null)
        {
            var daysBox = new StackPanel { Spacing = 8 };
            _cDaysButton = ActionButton(Tr.T("Показать по дням", "Күндөр боюнча көрсөтүү", "Show by day", "Günlere göre göster", "Kunlar bo'yicha ko'rsatish"), false);
            _cDaysButton.Name = "CarcassDaysButton";
            _cDaysButton.HorizontalAlignment = HorizontalAlignment.Left;
            _cDaysButton.Click += async (_, _) => await LoadCarcassDaysAsync().ConfigureAwait(true);
            daysBox.Children.Add(_cDaysButton);
            daysBox.Children.Add(_cDaysHost);
            page.Children.Add(Card(Tr.T("По дням", "Күндөр боюнча", "By day", "Günlere göre", "Kunlar bo'yicha"), daysBox,
                Tr.T($"Собирается из чеков выбранного периода (не больше {MeatCarcassDaysLoader.MaxReceipts} последних): какая туша и какой товар проданы в какой день.",
                    $"Тандалган мезгилдин чектеринен түзүлөт (акыркы {MeatCarcassDaysLoader.MaxReceipts} чектен ашык эмес): кайсы союш жана кайсы товар кайсы күнү сатылды.",
                    $"Built from the receipts of the chosen period (at most the last {MeatCarcassDaysLoader.MaxReceipts}): which carcass and which product sold on which day.",
                    $"Seçilen dönemin fişlerinden toplanır (en fazla son {MeatCarcassDaysLoader.MaxReceipts}): hangi karkas ve hangi ürün hangi gün satıldı.",
                    $"Tanlangan davr cheklaridan yig'iladi (oxirgi {MeatCarcassDaysLoader.MaxReceipts} tadan ko'p emas): qaysi tusha va qaysi tovar qaysi kuni sotildi.")));
        }
        RenderCarcassReport();
        return page;
    }

    private async Task SelectCarcassPeriodAsync(MeatPeriodKind kind)
    {
        _cKind = kind;
        foreach (var (k, b) in _cPeriodButtons)
        {
            b.Classes.Set("sec-primary", k == kind);
            b.Classes.Set("sec-outline", k != kind);
        }
        _cCustomRow.IsVisible = kind == MeatPeriodKind.Custom;
        if (kind != MeatPeriodKind.Custom)
            await LoadCarcassReportAsync().ConfigureAwait(true);
    }

    private async Task LoadCarcassReportAsync()
    {
        if (_o.LoadCarcassReport is not { } load)
            return;
        _cLoadedOnce = true;
        _cLoadCts?.Cancel();
        _cDaysCts?.Cancel();
        var cts = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
        _cLoadCts = cts;
        var (from, to) = MeatPeriods.Resolve(_cKind, _o.Today(), _cFrom.SelectedDate, _cTo.SelectedDate);
        _cStatus.Text = Tr.T("Загружаем…", "Жүктөлүүдө…", "Loading…", "Yükleniyor…", "Yuklanmoqda…");
        try
        {
            cts.CancelAfter(TimeSpan.FromSeconds(60));
            // 2026-12-23 (аудит владельца №8, быстродействие п. 4): детали туш показываются по мере прихода (шапки сразу, части — постепенно), а не после всех до 40 запросов
            var done = false;
            MeatCarcassSource.PartialSink.Value = partial => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (done || !ReferenceEquals(cts, _cLoadCts) || cts.IsCancellationRequested)
                    return;
                _cInput = partial;
                _cRange = (from, to);
                _cDays = null;
                RenderCarcassReport();
            });
            MeatCarcassReportInput input;
            try
            {
                input = await load(from, to, cts.Token).ConfigureAwait(true);
            }
            finally
            {
                done = true;
                MeatCarcassSource.PartialSink.Value = null;
            }
            if (!ReferenceEquals(cts, _cLoadCts))
                return;
            _cInput = input;
            _cRange = (from, to);
            _cDays = null;
            RenderCarcassReport();
        }
        catch (OperationCanceledException ex)
        {
            if (ReferenceEquals(cts, _cLoadCts) && !_closing.IsCancellationRequested)
                ShowCarcassLoadFailure(ex);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"«Мясной отдел»: отчёт «По тушам» не загрузился: {ex.Message}", "WARNING");
            if (ReferenceEquals(cts, _cLoadCts))
                ShowCarcassLoadFailure(ex);
        }
    }

    /// <summary>2026-12-22 (аудит 22.12, п. 7): сбой загрузки — цифры прежнего периода убираются (кнопка периода уже переключена, старые цифры вводили бы в заблуждение),
    /// на их месте «Не удалось загрузить» с «Повторить».</summary>
    private void ShowCarcassLoadFailure(Exception? ex)
    {
        _cInput = null;
        _cReport = null;
        _cDays = null;
        _cSummaryHost.Children.Clear();
        _cListHost.Children.Clear();
        _cDaysHost.Children.Clear();
        if (_cDaysButton is not null)
            _cDaysButton.IsEnabled = false;
        if (_cExport is not null)
            _cExport.IsEnabled = false;
        _cStatus.Text = "";
        var block = StateBlock.Failure(this, ex is OperationCanceledException ? null : ex,
            Tr.T("Не удалось загрузить отчёт «По тушам»", "«Союштар боюнча» отчёту жүктөлгөн жок", "Could not load the “By carcass” report", "«Karkaslara göre» raporu yüklenemedi", "«Tushalar bo'yicha» hisoboti yuklanmadi"),
            () => _ = LoadCarcassReportAsync(),
            ex is OperationCanceledException ? Tr.T("Сервер долго не отвечал.", "Сервер көпкө жооп берген жок.", "The server took too long to answer.", "Sunucu uzun süre yanıt vermedi.", "Server uzoq javob bermadi.") : null);
        block.Name = "CarcassReportFailure";
        _cSummaryHost.Children.Add(block);
    }

    private void RenderCarcassReport()
    {
        _cSummaryHost.Children.Clear();
        _cListHost.Children.Clear();
        _cReport = _cInput?.Carcasses is { } all ? MeatCarcassReportBuilder.Build(all, _cRange.From, _cRange.To, CanSee, _cInput.Truncated) : null;
        RenderCarcassDays();
        if (_cDaysButton is not null)
            _cDaysButton.IsEnabled = _cReport is not null;
        if (_cInput is null)
        {
            _cStatus.Text = Tr.T("Выберите период.", "Мөөнөттү тандаңыз.", "Choose a period.", "Dönemi seçin.", "Davrni tanlang.");
            _cSummaryHost.Children.Add(Soft(new ThemedText("NurFontBody") { Text = Tr.T("Данных пока нет.", "Азырынча маалымат жок.", "No data yet.", "Henüz veri yok.", "Hozircha ma'lumot yo'q."), TextWrapping = TextWrapping.Wrap }));
            return;
        }
        _cStatus.Text = Tr.T($"Период: {_cRange.From:dd.MM.yyyy} — {_cRange.To:dd.MM.yyyy}", $"Мөөнөт: {_cRange.From:dd.MM.yyyy} — {_cRange.To:dd.MM.yyyy}",
            $"Period: {_cRange.From:dd.MM.yyyy} — {_cRange.To:dd.MM.yyyy}", $"Dönem: {_cRange.From:dd.MM.yyyy} — {_cRange.To:dd.MM.yyyy}", $"Davr: {_cRange.From:dd.MM.yyyy} — {_cRange.To:dd.MM.yyyy}");
        var r = _cReport;
        if (r is null)
        {
            var off = Soft(new ThemedText("NurFontBody")
            {
                TextWrapping = TextWrapping.Wrap,
                Text = Tr.T("Туши не получены: модуль «Учёт мяса по тушам» не подключён или нет связи с сервером.", "Союштар алынган жок: «Союштар боюнча эт эсеби» модулу кошулган эмес же сервер менен байланыш жок.",
                    "Carcasses were not received: the “Meat by carcass” module is not connected or there is no connection to the server.", "Karkaslar alınamadı: «Karkasa göre et takibi» modülü bağlı değil veya sunucuyla bağlantı yok.",
                    "Tushalar olinmadi: «Tushalar bo'yicha go'sht hisobi» moduli ulanmagan yoki server bilan aloqa yo'q."),
            });
            off.Name = "CarcassReportOff";
            _cSummaryHost.Children.Add(off);
            return;
        }

        if (_cExport is not null)
            _cExport.IsEnabled = r.Rows.Count > 0;
        var tiles = new KpiTileGrid { MinTileWidth = 150, Spacing = 8 };
        tiles.Children.Add(Tile(Tr.T("Туш", "Союш", "Carcasses", "Karkas", "Tusha"), MoneyText.Count(r.Count)));
        // 2026-12-23 (аудит владельца №4, п. 9): туши без данных о продажах в итог не входят нулями — «(без N туш)»; нет данных ни у одной — «—»
        var allUnknown = r.SalesMissing > 0 && r.SalesMissing == r.Count;
        var salesWithout = MeatCarcassBlock.WithoutText(r.SalesMissing);
        tiles.Children.Add(Tile(Tr.T("Продано", "Сатылды", "Sold", "Satılan", "Sotildi"), allUnknown ? Dash : Kg(r.SoldKg) + salesWithout));
        tiles.Children.Add(Tile(Tr.T("Выручка", "Түшүм", "Revenue", "Ciro", "Tushum"), allUnknown ? Dash : MoneyText.Som(r.Revenue) + salesWithout));
        if (CanSee)
        {
            // 2026-12-22 (ревью Н-28): себестоимость и прибыль без туш с неизвестной прибылью или с прибылью, посчитанной кассой, — «≈» и пояснение под плитками
            var approx = r.WithoutCost > 0 || r.ProfitApprox > 0 ? "≈ " : "";
            tiles.Children.Add(Tile(Tr.T("Себестоимость", "Өздүк нарк", "Cost", "Maliyet", "Tannarx"), r.Cost is { } c ? approx + MoneyText.Som(c) + MeatCarcassBlock.WithoutText(r.CostMissing) : Dash)); // 2026-12-23 (аудит владельца №4, п. 9): набор туш меньше, чем у прибыли — «без N туш»
            // 2026-12-22 (аудит 22.12, п. 1): выручка − себестоимость − потери и доп. расходы = прибыль (серверная, как на вкладке «Отчёт»)
            if (r.LossAndExpenses is { } le && le != 0m)
                tiles.Children.Add(Tile(Tr.T("Потери и доп. расходы", "Жоготуу жана кошумча чыгымдар", "Losses and extra expenses", "Kayıp ve ek giderler", "Yo'qotish va qo'shimcha xarajatlar"), approx + MoneyText.Som(le)));
            tiles.Children.Add(Tile(Tr.T("Прибыль", "Пайда", "Profit", "Kâr", "Foyda"), r.Profit is { } p ? approx + MoneyText.Som(p) : Dash));
        }
        _cSummaryHost.Children.Add(tiles);
        if (CanSee && r.ProfitApprox > 0)
        {
            var n = MoneyText.Count(r.ProfitApprox);
            var approxNote = Soft(new ThemedText("NurFontCaption")
            {
                TextWrapping = TextWrapping.Wrap,
                Text = Tr.T($"≈ У {n} туш(и) сервер прибыль не прислал — она посчитана кассой: выручка − себестоимость − потери − доп. расходы.",
                    $"≈ {n} союштун пайдасын сервер жөнөткөн жок — аны касса эсептеди: түшүм − өздүк нарк − жоготуу − кошумча чыгымдар.",
                    $"≈ The server did not send the profit of {n} carcass(es) — the till worked it out: revenue − cost − losses − extra expenses.",
                    $"≈ {n} karkasın kârını sunucu göndermedi — kasa hesapladı: ciro − maliyet − kayıp − ek giderler.",
                    $"≈ {n} ta tushaning foydasini server yubormadi — kassa hisobladi: tushum − tannarx − yo'qotish − qo'shimcha xarajatlar."),
            });
            approxNote.Name = "CarcassReportProfitApprox";
            _cSummaryHost.Children.Add(approxNote);
        }
        if (CanSee && r.WithoutCost > 0)
        {
            var n = MoneyText.Count(r.WithoutCost);
            var rv = MoneyText.Som(r.RevenueWithoutCost);
            var note = Soft(new ThemedText("NurFontCaption")
            {
                TextWrapping = TextWrapping.Wrap,
                Text = Tr.T($"≈ Себестоимость и прибыль — без {n} туш(и) с неизвестной прибылью; их выручка {rv} в прибыль не вошла.",
                    $"≈ Өздүк нарк жана пайда — пайдасы белгисиз {n} союшсуз; алардын түшүмү {rv} пайдага кирген жок.",
                    $"≈ Cost and profit exclude {n} carcass(es) with an unknown profit; their revenue of {rv} is not in the profit.",
                    $"≈ Maliyet ve kâr, kârı bilinmeyen {n} karkas hariç; onların {rv} cirosu kâra dahil değil.",
                    $"≈ Tannarx va foyda — foydasi noma'lum {n} ta tushasiz; ularning {rv} tushumi foydaga kirmadi."),
            });
            note.Name = "CarcassReportWithoutCost";
            _cSummaryHost.Children.Add(note);
        }
        if (r.Months.Count > 0)
        {
            // 2026-12-22 (аудит 22.12, п. 7): «туш за месяц» — таблицей, а не строкой через точки
            _cSummaryHost.Children.Add(Strong(new ThemedText("NurFontBody") { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0),
                Text = Tr.T("Туш за месяц (по дате прихода)", "Айына союш (келген күнү боюнча)", "Carcasses per month (by arrival date)", "Aylık karkas (geliş tarihine göre)", "Oyiga tusha (kelgan sana bo'yicha)") }));
            _cSummaryHost.Children.Add(PartRow([Tr.T("Месяц", "Ай", "Month", "Ay", "Oy"), Tr.T("Туш", "Союш", "Carcasses", "Karkas", "Tusha"), Tr.T("Вес", "Салмак", "Weight", "Ağırlık", "Vazn")], header: true));
            foreach (var m in r.Months)
                _cSummaryHost.Children.Add(PartRow([m.Title, MoneyText.Count(m.Count),
                    m.WeightKg is { } wkg ? Kg(wkg) + (m.WeightMissing > 0 ? MeatCarcassBlock.WithoutText(m.WeightMissing) : "") : Dash], header: false)); // 2026-12-23 (аудит владельца №3, п. 7): веса нет — «—», а не «0 кг»
        }
        if (!CanSee)
            _cSummaryHost.Children.Add(Soft(new ThemedText("NurFontCaption")
            {
                TextWrapping = TextWrapping.Wrap,
                Text = Tr.T("Себестоимость и прибыль скрыты: нет права видеть закупку.", "Өздүк нарк жана пайда жашырылган: сатып алууну көрүү укугу жок.", "Cost and profit are hidden: no right to see purchases.", "Maliyet ve kâr gizli: alışları görme yetkisi yok.", "Tannarx va foyda yashirilgan: xaridlarni ko'rish huquqi yo'q."),
            }));
        if (r.Truncated)
            _cSummaryHost.Children.Add(Soft(new ThemedText("NurFontCaption")
            {
                TextWrapping = TextWrapping.Wrap,
                // 2026-12-23 (аудит владельца №3, п. 6): сколько туш всего и у скольких разбивка — числом, и в начале отчёта, а не строкой внизу
                Text = Tr.T($"Туш {r.Count}: разбивка по товарам — только у первых {MeatCarcassSource.MaxDetails} (деталей не больше {MeatCarcassSource.MaxDetails} туш за раз). У остальных — только итог туши. Выберите период короче.",
                    $"Союш {r.Count}: товарлар боюнча бөлүү — алгачкы {MeatCarcassSource.MaxDetails} союште гана (бир жолу {MeatCarcassSource.MaxDetails} союштан ашык эмес). Калгандарында — союштун жыйынтыгы гана. Кыскараак мезгил тандаңыз.",
                    $"{r.Count} carcasses: product breakdown only for the first {MeatCarcassSource.MaxDetails} (no more than {MeatCarcassSource.MaxDetails} carcass details at a time). The rest show only the carcass total. Choose a shorter period.",
                    $"{r.Count} karkas: ürün dağılımı yalnızca ilk {MeatCarcassSource.MaxDetails} karkasta (bir seferde en fazla {MeatCarcassSource.MaxDetails}). Diğerlerinde yalnızca karkas toplamı. Daha kısa bir dönem seçin.",
                    $"Tusha {r.Count}: tovarlar bo'yicha bo'linish — faqat birinchi {MeatCarcassSource.MaxDetails} tasida (bir martada {MeatCarcassSource.MaxDetails} tadan ko'p emas). Qolganlarida — faqat tusha jami. Qisqaroq davr tanlang."),
                Name = "CarcassDetailsLimit",
            }));

        if (r.Rows.Count == 0)
        {
            _cListHost.Children.Add(Soft(new ThemedText("NurFontBody") { TextWrapping = TextWrapping.Wrap, Text = Tr.T("Туш за этот период нет.", "Бул мезгилде союштар жок.", "No carcasses in this period.", "Bu dönemde karkas yok.", "Bu davrda tushalar yo'q.") }));
            return;
        }
        AddPaged(_cListHost, r.Rows.Select(row => (Func<IEnumerable<Control>>)(() => [CarcassReportCard(row)])).ToList(), "CarcassReportMore"); // 2026-12-23 (аудит владельца №5): страницами
    }

    private Control CarcassReportCard(MeatCarcassReportRow row)
    {
        var box = new StackPanel { Spacing = 4 };
        var h = row.Head;
        var head = h.Title + (h.Date is { } d ? " · " + d.ToString("dd.MM.yyyy") : "") + (h.IsOpen ? "" : " · " + Tr.T("закрыта", "жабык", "closed", "kapalı", "yopiq"));
        box.Children.Add(Strong(new ThemedText("NurFontBody") { Text = head, TextWrapping = TextWrapping.Wrap }));
        // 2026-12-22 (аудит 22.12, п. 7): цифры туши — подписанными ячейками (переносятся на узком окне), а не одной строкой через точки.
        // п. 1: себестоимость и прибыль — серверные (то же, что на вкладке «Отчёт»); прибыль, посчитанная кассой, — с «≈».
        var facts = new WrapPanel { Orientation = Orientation.Horizontal };
        if (h.WeightKg is { } w)
            facts.Children.Add(Cell(Tr.T("Вес", "Салмагы", "Weight", "Ağırlık", "Vazni"), Kg(w), 120));
        if (CanSee && h.PricePerKg is { } ppk)
            facts.Children.Add(Cell(Tr.T("Закупка за кг", "1 кг сатып алуу", "Purchase per kg", "Kilo alış", "1 kg xarid"), MoneyText.Som(ppk), 120));
        facts.Children.Add(Cell(Tr.T("Продано", "Сатылды", "Sold", "Satılan", "Sotildi"), row.SalesUnknown ? Dash : Kg(row.SoldKg), 120)); // 2026-12-23 (аудит владельца №4, п. 9): нет данных — «—», а не «0 кг»
        facts.Children.Add(Cell(Tr.T("Выручка", "Түшүм", "Revenue", "Ciro", "Tushum"), row.SalesUnknown ? Dash : MoneyText.Som(row.Revenue), 120));
        if (CanSee)
        {
            facts.Children.Add(Cell(Tr.T("Себестоимость", "Өздүк нарк", "Cost", "Maliyet", "Tannarx"), row.Cost is { } cost ? MoneyText.Som(cost) : Dash, 120));
            if (row.ExpensesTotal is { } ex && ex != 0m)
                facts.Children.Add(Cell(Tr.T("Доп. расходы", "Кошумча чыгымдар", "Extra expenses", "Ek giderler", "Qo'shimcha xarajatlar"), MoneyText.Som(ex), 120));
            if (h.LossCost is { } lc && lc != 0m)
                facts.Children.Add(Cell(Tr.T("Потери разделки", "Бөлүүдөгү жоготуу", "Cutting losses", "Parçalama kaybı", "Bo'laklash yo'qotishi"), MoneyText.Som(lc), 120));
            var profitCell = Cell(Tr.T("Прибыль", "Пайда", "Profit", "Kâr", "Foyda"), row.Profit is { } pr ? (row.ProfitFromServer ? "" : "≈ ") + MoneyText.Som(pr) : Dash, 120);
            profitCell.Name = "CarcassRowProfit";
            facts.Children.Add(profitCell);
        }
        if (row.LeftKg is { } left)
            facts.Children.Add(Cell(Tr.T("Остаток", "Калдык", "Left", "Kalan", "Qoldiq"), Kg(left), 120));
        if (row.LossKg > 0m)
            facts.Children.Add(Cell(Tr.T("Списано и брак", "Эсептен чыгарылды жана брак", "Written off and defects", "Silinen ve kusurlu", "Hisobdan chiqarilgan va brak"), Kg(row.LossKg), 150));
        box.Children.Add(facts);

        if (row.Parts.Count == 0)
            box.Children.Add(Soft(new ThemedText("NurFontCaption") { TextWrapping = TextWrapping.Wrap, Text = Tr.T("Товары туши не получены.", "Союштун товарлары алынган жок.", "The carcass products were not received.", "Karkas ürünleri alınamadı.", "Tusha tovarlari olinmadi.") }));
        else if (row.PartsUnknown)
        {
            // 2026-12-22 (ревью Н-27): детали туши не загрузились — товары только списком, без «0 кг / 0» (итог туши выше — из шапки, верный)
            var names = string.Join(", ", row.Parts.Select(p => p.Name));
            var unknown = Soft(new ThemedText("NurFontCaption")
            {
                TextWrapping = TextWrapping.Wrap,
                Text = Tr.T($"Товары: {names}. Детали туши не загрузились — продажи по товарам неизвестны, итог туши выше верный. Откройте отчёт ещё раз.",
                    $"Товарлар: {names}. Союштун чоо-жайы жүктөлгөн жок — товарлар боюнча сатуулар белгисиз, жогорудагы союштун жыйынтыгы туура. Отчётту кайра ачыңыз.",
                    $"Products: {names}. The carcass details did not load — sales per product are unknown, the carcass total above is correct. Open the report again.",
                    $"Ürünler: {names}. Karkas ayrıntıları yüklenmedi — ürün bazında satışlar bilinmiyor, yukarıdaki karkas toplamı doğru. Raporu yeniden açın.",
                    $"Tovarlar: {names}. Tusha tafsilotlari yuklanmadi — tovarlar bo'yicha sotuv noma'lum, yuqoridagi tusha jami to'g'ri. Hisobotni qayta oching."),
            });
            unknown.Name = "CarcassPartsUnknown";
            box.Children.Add(unknown);
        }
        else
        {
            var showMoney = CanSee && row.PartsCostKnown;
            var headers = new List<string> { Tr.T("Товар", "Товар", "Product", "Ürün", "Tovar"), Tr.T("Продано", "Сатылды", "Sold", "Satılan", "Sotildi"), Tr.T("Выручка", "Түшүм", "Revenue", "Ciro", "Tushum") };
            if (showMoney)
            {
                headers.Add(Tr.T("Себест.", "Өздүк нарк", "Cost", "Maliyet", "Tannarx"));
                headers.Add(Tr.T("Прибыль", "Пайда", "Profit", "Kâr", "Foyda"));
            }
            headers.Add(Tr.T("Остаток", "Калдык", "Left", "Kalan", "Qoldiq"));
            // 2026-12-23 (аудит владельца №4): на узком окне (1024) колонки не обрезаются — таблица прокручивается по горизонтали
            var table = new StackPanel();
            table.Children.Add(PartRow(headers.ToArray(), header: true));
            foreach (var p in row.Parts)
            {
                var name = p.Name + (p.SharePercent is { } s && s > 0m ? $" ({MoneyText.Qty(s)} %)" : "");
                var extra = new List<string>();
                if (p.WrittenOffKg > 0m) extra.Add(Tr.T("списано ", "эсептен чыгарылды ", "written off ", "silinen ", "hisobdan chiqarildi ") + Kg(p.WrittenOffKg));
                if (p.DefectKg > 0m) extra.Add(Tr.T("брак ", "брак ", "defect ", "kusurlu ", "brak ") + Kg(p.DefectKg));
                if (p.MovedKg > 0m) extra.Add(Tr.T("перемещено ", "которулду ", "moved ", "taşınan ", "ko'chirildi ") + Kg(p.MovedKg));
                if (p.ReturnedKg > 0m) extra.Add(Tr.T("возврат поставщику ", "жеткирүүчүгө кайтарылды ", "returned to supplier ", "tedarikçiye iade ", "yetkazib beruvchiga qaytarildi ") + Kg(p.ReturnedKg));
                if (extra.Count > 0)
                    name += " — " + string.Join(", ", extra);
                var cells = new List<string> { name, Kg(p.SoldKg), p.Revenue is { } rv ? MoneyText.Som(rv) : Dash };
                if (showMoney)
                {
                    cells.Add(p.Cost is { } pc ? MoneyText.Som(pc) : Dash);
                    cells.Add(p.Profit is { } pp ? MoneyText.Som(pp) : Dash);
                }
                cells.Add(p.LeftKg is { } pl ? Kg(pl) : Dash);
                table.Children.Add(PartRow(cells.ToArray(), header: false));
            }
            // 2026-12-22 (аудит 22.12, п. 1): разница «прибыль туши − сумма прибыли товаров» — отдельной строкой, чтобы колонка «Прибыль» сходилась с прибылью туши
            if (showMoney && row.PartsGap is { } gap && gap != 0m)
            {
                var gapRow = PartRow([Tr.T("Потери разделки, списания, доп. расходы", "Бөлүүдөгү жоготуу, эсептен чыгаруу, кошумча чыгымдар", "Cutting losses, write-offs, extra expenses", "Parçalama kaybı, silinenler, ek giderler", "Bo'laklash yo'qotishi, hisobdan chiqarish, qo'shimcha xarajatlar"),
                    "", "", "", MoneyText.Som(gap), ""], header: false);
                gapRow.Name = "CarcassPartsGap";
                table.Children.Add(gapRow);
            }
            if (showMoney && row.Profit is { } total)
                table.Children.Add(PartRow([Tr.T("Итого прибыль туши", "Союштун жалпы пайдасы", "Carcass profit total", "Karkas kârı toplamı", "Tusha foydasi jami"), "", "", "", (row.ProfitFromServer ? "" : "≈ ") + MoneyText.Som(total), ""], header: true));
            var minWidth = 120 + (headers.Count - 1) * 130.0;
            var scroll = new ScrollViewer { Name = "CarcassPartsScroll", HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, Content = table };
            table.MinWidth = minWidth;
            scroll.SizeChanged += (_, e) => table.Width = Math.Max(e.NewSize.Width, minWidth);
            box.Children.Add(scroll);
            if (CanSee && !row.PartsCostKnown)
                box.Children.Add(Soft(new ThemedText("NurFontCaption") { TextWrapping = TextWrapping.Wrap, Text = Tr.T("Цена за кг у туши не пришла — по товарам себестоимости нет; себестоимость и прибыль туши выше — с сервера.", "Союштун 1 кг баасы келген жок — товарлар боюнча өздүк нарк жок; жогорудагы союштун өздүк наркы жана пайдасы — серверден.", "The carcass price per kg did not arrive — there is no cost per product; the carcass cost and profit above are the server's.", "Karkasın kilo fiyatı gelmedi — ürün bazında maliyet yok; yukarıdaki karkas maliyeti ve kârı sunucudan.", "Tushaning 1 kg narxi kelmadi — tovarlar bo'yicha tannarx yo'q; yuqoridagi tusha tannarxi va foydasi — serverdan.") }));
        }
        var card = new Border { Padding = new Thickness(12, 10), Child = box };
        PanelLook(card);
        return card;
    }

    /// <summary>Строка таблицы: первая колонка тянется и переносится, числа — по правому краю (переносятся, а не обрезаются).
    /// 2026-12-22 (ревью Н-31): было 5 числовых колонок по 110 px — на узком окне название сжималось в столбик. Теперь доли: название 3*, число 1* (от 64 до 110 px) —
    /// на широком окне числа как раньше, на узком сжимаются вместе с названием; у всех строк одни определения, поэтому колонки совпадают.</summary>
    private static Control PartRow(string[] cells, bool header)
    {
        var columns = new ColumnDefinitions { new ColumnDefinition(3, GridUnitType.Star) { MinWidth = 120 } };
        for (var i = 1; i < cells.Length; i++)
            columns.Add(new ColumnDefinition(1, GridUnitType.Star) { MinWidth = 130, MaxWidth = 170 }); // 2026-12-22 (повторный аудит 22.12): «1 234 567,00 сом» не переносится внутри числа — от 130 px
        var grid = new Grid { ColumnDefinitions = columns, Margin = new Thickness(0, 3) };
        for (var i = 0; i < cells.Length; i++)
        {
            var t = header ? Soft(new ThemedText("NurFontCaption") { Text = cells[i] }) : Body(cells[i]);
            t.TextWrapping = TextWrapping.Wrap;
            t.Margin = new Thickness(i == 0 ? 0 : 8, 0, 0, 0);
            if (i > 0)
                t.TextAlignment = TextAlignment.Right;
            Grid.SetColumn(t, i);
            grid.Children.Add(t);
        }
        var line = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Child = grid };
        line.Bind(Border.BorderBrushProperty, line.GetResourceObservable("BrushBorder"));
        return line;
    }

    // ------------------------------------------------------------------ по дням

    private async Task LoadCarcassDaysAsync()
    {
        if (_o.LoadCarcassDays is not { } load || _cReport is null || _cInput?.Carcasses is not { } all)
            return;
        // 2026-12-23 (выкатка сервера 24.12): сервер прислал days[] в деталях туш — «По дням» сразу из них, без запроса на каждый чек; нет — прежний путь по чекам
        if (MeatCarcassDaysBuilder.FromServerDays(all, _cRange.From, _cRange.To, CanSee) is { } serverDays)
        {
            _cDaysCts?.Cancel();
            _cDaysCts = null;
            _cDays = serverDays;
            RenderCarcassDays();
            return;
        }
        _cDaysCts?.Cancel();
        var cts = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
        _cDaysCts = cts;
        _cDaysHost.Children.Clear();
        // 2026-12-23 (аудит владельца №6, п. 1): было «Загружаем чеки…» без счётчика и общий таймаут 120 с (при нём — ни одного дня).
        // Теперь «Загружено N из M», кнопка «Остановить» и таймаут на каждый чек; при остановке или обрыве — дни по уже скачанным чекам с пометкой «неполно».
        var progressText = Soft(new ThemedText("NurFontCaption") { TextWrapping = TextWrapping.Wrap, Name = "CarcassDaysProgress", Text = Tr.T("Загружаем чеки…", "Чектер жүктөлүүдө…", "Loading receipts…", "Fişler yükleniyor…", "Cheklar yuklanmoqda…") });
        var stop = ActionButton(Tr.T("Остановить", "Токтотуу", "Stop", "Durdur", "To'xtatish"), false);
        stop.Name = "CarcassDaysStop";
        stop.HorizontalAlignment = HorizontalAlignment.Left;
        stop.Click += (_, _) => { stop.IsEnabled = false; cts.Cancel(); };
        _cDaysHost.Children.Add(progressText);
        _cDaysHost.Children.Add(stop);
        var progress = new Progress<(int Done, int Total)>(p =>
        {
            if (ReferenceEquals(cts, _cDaysCts))
                progressText.Text = DaysProgressText(p.Done, p.Total);
        });
        try
        {
            var numbers = all.Select(c => c.Head.Number).Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var days = await load(_cRange.From, _cRange.To, numbers, CanSee, progress, cts.Token).ConfigureAwait(true);
            if (!ReferenceEquals(cts, _cDaysCts) || _closing.IsCancellationRequested)
                return;
            _cDays = days;
            RenderCarcassDays();
        }
        catch (OperationCanceledException)
        {
            if (ReferenceEquals(cts, _cDaysCts) && !_closing.IsCancellationRequested)
                ShowDaysText(Tr.T("Загрузка прервана — повторите позже.", "Жүктөө үзгүлтүккө учурады — кийинчерээк кайталаңыз.", "Loading was interrupted — try again later.", "Yükleme kesildi — daha sonra tekrar deneyin.", "Yuklash to'xtatildi — keyinroq qayta urinib ko'ring."));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"«Мясной отдел»: «По тушам» по дням не загрузилось: {ex.Message}", "WARNING");
            ShowDaysText(Tr.T("Не удалось загрузить чеки. Подробности — в журнале.", "Чектерди жүктөө мүмкүн болгон жок. Чоо-жайы — журналда.", "Could not load the receipts. See the log for details.", "Fişler yüklenemedi. Ayrıntılar günlükte.", "Cheklarni yuklab bo'lmadi. Tafsilotlar — jurnalda."));
        }
    }

    /// <summary>2026-12-23 (аудит владельца №6, п. 1): счётчик загрузки «По дням».</summary>
    internal static string DaysProgressText(int done, int total)
    {
        var d = MoneyText.Count(done);
        var t = MoneyText.Count(total);
        return Tr.T($"Загружено чеков: {d} из {t}…", $"Жүктөлгөн чектер: {t} ичинен {d}…", $"Receipts loaded: {d} of {t}…", $"Yüklenen fiş: {d} / {t}…", $"Yuklangan cheklar: {t} tadan {d} ta…");
    }

    /// <summary>2026-12-23 (аудит владельца №6, п. 1): загрузка остановлена — дни по уже скачанным чекам.</summary>
    internal static string DaysInterruptedText(int read, int planned)
    {
        var r = MoneyText.Count(read);
        var p = MoneyText.Count(planned);
        return Tr.T($"НЕПОЛНО: загрузка остановлена, учтено чеков {r} из {p}. Нажмите «Показать по дням» ещё раз — скачанные чеки повторно не качаются.",
            $"ТОЛУК ЭМЕС: жүктөө токтотулду, {p} чектен {r} эсепке алынды. «Күндөр боюнча көрсөтүү» баскычын кайра басыңыз — жүктөлгөн чектер кайра жүктөлбөйт.",
            $"INCOMPLETE: loading stopped, {r} of {p} receipts counted. Press “Show by day” again — receipts already loaded are not downloaded again.",
            $"EKSİK: yükleme durduruldu, {p} fişten {r} tanesi sayıldı. «Günlere göre göster»e yeniden basın — yüklenen fişler tekrar indirilmez.",
            $"TO'LIQ EMAS: yuklash to'xtatildi, {p} ta chekdan {r} tasi hisobga olindi. «Kunlar bo'yicha ko'rsatish»ni yana bosing — yuklangan cheklar qayta yuklanmaydi.");
    }

    private void AddDaysInterruptedNote(MeatCarcassDays d)
    {
        if (!d.Interrupted)
            return;
        var note = new ThemedText("NurFontCaption") { TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold, Name = "CarcassDaysInterrupted", Text = DaysInterruptedText(d.SalesRead, d.Planned) };
        note.Bind(TextBlock.ForegroundProperty, note.GetResourceObservable("BrushWarning"));
        _cDaysHost.Children.Add(note);
    }

    /// <summary>2026-12-22 (ревью Н-29): «Не загружено N чеков» — их продаж в днях нет.</summary>
    private static string DaysFailedText(int n)
    {
        var c = MoneyText.Count(n);
        return Tr.T($"Не загружено чеков: {c} — их продаж здесь нет, дни могут быть неполными. Нажмите «Показать по дням» ещё раз.",
            $"Жүктөлбөгөн чектер: {c} — алардын сатуулары бул жерде жок, күндөр толук эмес болушу мүмкүн. «Күндөр боюнча көрсөтүү» баскычын кайра басыңыз.",
            $"Receipts not loaded: {c} — their sales are missing here, days may be incomplete. Press “Show by day” again.",
            $"Yüklenmeyen fiş: {c} — satışları burada yok, günler eksik olabilir. «Günlere göre göster»e yeniden basın.",
            $"Yuklanmagan cheklar: {c} — ularning sotuvi bu yerda yo'q, kunlar to'liq bo'lmasligi mumkin. «Kunlar bo'yicha ko'rsatish»ni yana bosing.");
    }

    private void AddDaysFailedNote(MeatCarcassDays d)
    {
        if (d.Failed <= 0)
            return;
        var note = Soft(new ThemedText("NurFontCaption") { TextWrapping = TextWrapping.Wrap, Text = DaysFailedText(d.Failed) });
        note.Name = "CarcassDaysFailed";
        _cDaysHost.Children.Add(note);
    }

    private void ShowDaysText(string text, string? name = null)
    {
        _cDaysHost.Children.Clear();
        var t = Soft(new ThemedText("NurFontBody") { TextWrapping = TextWrapping.Wrap, Text = text });
        if (name is not null)
            t.Name = name;
        _cDaysHost.Children.Add(t);
    }

    private void RenderCarcassDays()
    {
        _cDaysHost.Children.Clear();
        var d = _cDays;
        if (d is null)
            return;
        if (d.SalesRead == 0 && d.Interrupted)
        {
            ShowDaysText(DaysInterruptedText(0, d.Planned), "CarcassDaysInterrupted");
            return;
        }
        if (d.SalesRead == 0)
        {
            ShowDaysText(d.Failed > 0 ? DaysFailedText(d.Failed) : Tr.T("За период чеков нет.", "Бул мезгилде чектер жок.", "No receipts in the period.", "Dönemde fiş yok.", "Davrda cheklar yo'q."), d.Failed > 0 ? "CarcassDaysFailed" : null);
            return;
        }
        if (!d.AllocationsSeen)
        {
            ShowDaysText(Tr.T("По дням: сервер пока не отдаёт, с какой туши продан товар (в строках чеков нет партий). Итоги по тушам выше — верные.",
                "Күндөр боюнча: сервер азырынча товар кайсы союштан сатылганын бербейт (чек саптарында партиялар жок). Жогорудагы союштар боюнча жыйынтыктар — туура.",
                "By day: the server does not yet say which carcass a product was sold from (receipt lines have no batches). The carcass totals above are correct.",
                "Günlere göre: sunucu ürünün hangi karkastan satıldığını henüz vermiyor (fiş satırlarında parti yok). Yukarıdaki karkas toplamları doğrudur.",
                "Kunlar bo'yicha: server hozircha tovar qaysi tushadan sotilganini bermaydi (chek qatorlarida partiyalar yo'q). Yuqoridagi tushalar bo'yicha jami — to'g'ri."), "CarcassDaysNoServer");
            AddDaysInterruptedNote(d);
            AddDaysFailedNote(d);
            return;
        }
        if (d.Rows.Count == 0)
        {
            ShowDaysText(Tr.T("За период с туш ничего не продано.", "Бул мезгилде союштардан эч нерсе сатылган жок.", "Nothing was sold from carcasses in the period.", "Dönemde karkaslardan hiçbir şey satılmadı.", "Davrda tushalardan hech narsa sotilmadi."));
            AddDaysInterruptedNote(d);
            AddDaysTruncatedNote(d);
            AddDaysFailedNote(d);
            return;
        }
        AddDaysInterruptedNote(d);
        AddDaysTruncatedNote(d);
        var titles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in _cInput?.Carcasses ?? [])
            if (c.Head.Number.Length > 0)
                titles.TryAdd(c.Head.Number, c.Head.Title);
        // 2026-12-23 (аудит владельца №5): дни — страницами (до 1000 чеков за период — сотни строк), день не рвётся между страницами
        AddPaged(_cDaysHost, d.Rows.GroupBy(r => r.Day).OrderByDescending(g => g.Key).Select(day => (Func<IEnumerable<Control>>)(() => DayControls(day, titles))).ToList(), "DaysMore");
        AddDaysFailedNote(d);
    }

    /// <summary>2026-12-23 (аудит владельца №3, п. 6): «По дням» — по последним N чекам периода; пометка над днями (не строкой внизу) и с датой, с которой дни полные.</summary>
    internal static string DaysTruncatedText(DateTime? firstDay) => firstDay is { } f
        ? Tr.T($"ПО ПОСЛЕДНИМ {MeatCarcassDaysLoader.MaxReceipts} ЧЕКАМ периода: показаны дни с {f:dd.MM.yyyy}, более ранние не вошли, первый день может быть неполным. Выберите период короче.",
            $"Мезгилдин АКЫРКЫ {MeatCarcassDaysLoader.MaxReceipts} ЧЕГИ БОЮНЧА: {f:dd.MM.yyyy} баштап күндөр көрсөтүлдү, мурункулары кирген жок, биринчи күн толук эмес болушу мүмкүн. Кыскараак мезгил тандаңыз.",
            $"BY THE LAST {MeatCarcassDaysLoader.MaxReceipts} RECEIPTS of the period: days from {f:dd.MM.yyyy} are shown, earlier days are missing, the first day may be incomplete. Choose a shorter period.",
            $"Dönemin SON {MeatCarcassDaysLoader.MaxReceipts} FİŞİNE GÖRE: {f:dd.MM.yyyy} itibarıyla günler gösterildi, önceki günler yok, ilk gün eksik olabilir. Daha kısa bir dönem seçin.",
            $"Davrning OXIRGI {MeatCarcassDaysLoader.MaxReceipts} TA CHEKI BO'YICHA: {f:dd.MM.yyyy} dan kunlar ko'rsatildi, oldingilari kirmadi, birinchi kun to'liq bo'lmasligi mumkin. Qisqaroq davr tanlang.")
        : Tr.T($"По последним {MeatCarcassDaysLoader.MaxReceipts} чекам периода — более ранние дни не вошли. Выберите период короче.", $"Мезгилдин акыркы {MeatCarcassDaysLoader.MaxReceipts} чеги боюнча — мурунку күндөр кирген жок. Кыскараак мезгил тандаңыз.",
            $"By the last {MeatCarcassDaysLoader.MaxReceipts} receipts of the period — earlier days are missing. Choose a shorter period.", $"Dönemin son {MeatCarcassDaysLoader.MaxReceipts} fişine göre — önceki günler yok. Daha kısa bir dönem seçin.",
            $"Davrning oxirgi {MeatCarcassDaysLoader.MaxReceipts} ta cheki bo'yicha — oldingi kunlar kirmadi. Qisqaroq davr tanlang.");

    private void AddDaysTruncatedNote(MeatCarcassDays d)
    {
        if (!d.Truncated)
            return;
        var note = new ThemedText("NurFontCaption") { TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold, Name = "CarcassDaysTruncated",
            Text = DaysTruncatedText(d.Rows.Count > 0 ? d.Rows.Min(r => r.Day) : null) };
        note.Bind(TextBlock.ForegroundProperty, note.GetResourceObservable("BrushWarning"));
        _cDaysHost.Children.Add(note);
    }

    private List<Control> DayControls(IGrouping<DateTime, MeatCarcassDayRow> day, Dictionary<string, string> titles)
    {
        var res = new List<Control>();
        var (kg, revenue, cost) = MeatCarcassDaysBuilder.DayTotal(day);
        var sum = day.Key.ToString("dd.MM.yyyy") + " — " + Kg(kg) + " · " + MoneyText.Som(revenue);
        if (CanSee && cost is { } c)
            sum += " · " + Tr.T("себестоимость ", "өздүк нарк ", "cost ", "maliyet ", "tannarx ") + MoneyText.Som(c) + " · " + Tr.T("прибыль ", "пайда ", "profit ", "kâr ", "foyda ") + MoneyText.Som(revenue - c);
        res.Add(Strong(new ThemedText("NurFontBody") { Text = sum, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) }));
        foreach (var row in day)
        {
            var lot = titles.TryGetValue(row.Lot, out var title) ? title : row.Lot;
            var cells = new List<string> { lot + " → " + row.Product, Kg(row.Kg), MoneyText.Som(row.Revenue) };
            if (CanSee)
            {
                cells.Add(row.Cost is { } rc ? MoneyText.Som(rc) : Dash);
                cells.Add(row.Profit is { } rp ? MoneyText.Som(rp) : Dash);
            }
            res.Add(PartRow(cells.ToArray(), header: false));
        }
        return res;
    }
}
