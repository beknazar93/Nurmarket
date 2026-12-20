using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.AvaloniaHost.Views;

/// <summary>2026-12-06 (ТЗ «склад лучше UMAG», волна 5, решение владельца: FIFO по приходам): «Консигнация» — товар от поставщика на реализации. Для каждого прихода с меткой «[Консигнация]»
/// видно: получено, продано (по продажам товара, FIFO — продано списывается с самых ранних приходов), возвращено, осталось, «к начислению» в сомах. Два действия (только владелец и администратор):
/// «Начислить долг за проданное» (сделка-долг поставщику тем же путём, что долг при приёмке; метка КН-…, второй долг при повторе не создаётся) и «Вернуть непроданное» (обычный возврат поставщику
/// без денежной компенсации). Перед деньгами — подтверждение с суммой; не законченное действие повторяется кнопкой «Повторить …» с теми же меткой и ключом. Цифры считает ConsignmentService.</summary>
public sealed class ConsignmentWindow : Window
{
    private static string T(string ru, string ky, string en, string tr, string uz) => Tr.T(ru, ky, en, tr, uz);

    private sealed record CardButtons(Button Charge, Button Return, Button? Reconcile = null, Button? Cancel = null);

    private readonly StackPanel _list = new() { Spacing = 10 };
    private readonly TextBlock _status = new() { FontSize = 13.5, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _error = new() { FontSize = 13, TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly TextBlock _info = new() { FontSize = 13.5, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _refresh;
    private readonly Dictionary<string, CardButtons> _buttons = new(StringComparer.OrdinalIgnoreCase);
    private ConsignmentService? _service;
    private bool _busy;

    /// <summary>Только для проверок: свой сервис (с подставным сервером) вместо настоящего.</summary>
    public static Func<ConsignmentService>? ServiceForTests { get; set; }

    /// <summary>Только для проверок: ответ на подтверждение (текст вопроса → да/нет) вместо окна вопроса.</summary>
    public static Func<string, Task<bool>>? ConfirmForTests { get; set; }

    /// <summary>Последнее посчитанное состояние (для проверок).</summary>
    public ConsignmentSnapshot? Snapshot { get; private set; }

    public string StatusText => _status.IsVisible ? _status.Text ?? "" : "";
    public string ErrorText => _error.IsVisible ? _error.Text ?? "" : "";
    public string InfoText => _info.Text ?? "";

    public ConsignmentWindow()
    {
        Title = T("Консигнация — товар на реализации", "Консигнация — сатууга алынган товар", "Consignment — goods on sale", "Konsinyasyon — satışa alınan ürünler", "Konsignatsiya — sotuvga olingan tovar");
        SectionCards.AsModal(this, 820);
        Use(_status, TextBlock.ForegroundProperty, "BrushTextSoft");
        Use(_info, TextBlock.ForegroundProperty, "BrushText");
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(_status);
        var errorBox = SectionCards.ErrorBox(this, _error);
        errorBox.Margin = new Thickness(0, 4, 0, 0);
        panel.Children.Add(errorBox);
        panel.Children.Add(_list);

        var close = SectionCards.Cancel(T("Закрыть", "Жабуу", "Close", "Kapat", "Yopish"));
        close.Click += (_, _) => { if (!_busy) Close(); };
        _refresh = SectionCards.Secondary(T("Обновить", "Жаңыртуу", "Refresh", "Yenile", "Yangilash"));
        _refresh.Click += async (_, _) => await LoadAsync().ConfigureAwait(true);
        Content = SectionCards.Shell(Title, T("Приходы «на реализацию»: платим поставщику только за проданное. Продано считается по продажам товара — сначала из самых ранних приходов. Долг за проданное начисляется кнопкой, непроданное можно вернуть поставщику.",
                "«Сатууга» кирүүлөр: жеткирүүчүгө сатылганы үчүн гана төлөйбүз. Сатылганы товардын сатуулары боюнча эсептелет — алгач эң алгачкы кирүүлөрдөн. Сатылганы үчүн карыз баскыч менен эсептелет, сатылбаганын жеткирүүчүгө кайтарууга болот.",
                "Deliveries “on consignment”: we pay the supplier only for what is sold. “Sold” is counted from the product's sales — from the earliest deliveries first. The debt for what was sold is charged with a button; the unsold goods can be returned to the supplier.",
                "«Konsinyasyon» girişleri: tedarikçiye yalnızca satılan için öderiz. Satılan, ürünün satışlarından hesaplanır — önce en eski girişlerden. Satılan için borç düğmeyle tahakkuk ettirilir, satılmayan tedarikçiye iade edilebilir.",
                "«Sotuvga» kirimlar: yetkazib beruvchiga faqat sotilgani uchun to'laymiz. Sotilgani mahsulot sotuvlaridan hisoblanadi — avval eng dastlabki kirimlardan. Sotilgani uchun qarz tugma bilan hisoblanadi, sotilmaganini yetkazib beruvchiga qaytarish mumkin."),
            panel, SectionCards.Buttons(close, _refresh), _info);
        Closing += (_, e) =>
        {
            // Пока идёт начисление или возврат, окно не закрывается — иначе не узнать, прошли ли деньги.
            if (_busy)
                e.Cancel = true;
        };
        ShowStatus(T("Считаю проданное…", "Сатылганы эсептелүүдө…", "Counting what was sold…", "Satılan hesaplanıyor…", "Sotilgani hisoblanmoqda…"));
    }

    /// <summary>Открыть окно: приходы и продажи грузятся после показа. Права как у «Склада»: без них окно не открывается.</summary>
    public static async Task OpenAsync(Window owner)
    {
        if (QuickReceiptAccess.OpenRefusal() is { } denied)
        {
            await Views.Dialogs.PosAlertDialog.ShowAsync(owner, T("Консигнация", "Консигнация", "Consignment", "Konsinyasyon", "Konsignatsiya"), denied, Views.Dialogs.PosAlertKind.Warning).ConfigureAwait(true);
            return;
        }
        if (!NurMarketKassa.AvaloniaHost.Services.FuncRightGate.Allow(owner, NurMarketKassa.Services.FuncRights.Consignment))
            return;
        var window = new ConsignmentWindow();
        window.Opened += async (_, _) => await window.LoadAsync().ConfigureAwait(true);
        await window.ShowDialog(owner).ConfigureAwait(true);
    }

    internal static string? MoneyRefusal() => QuickReceiptAccess.IsOwnerOrAdmin ? null
        : T("Начислять долг и возвращать товар поставщику может владелец или администратор.", "Карыз эсептөө жана товарды жеткирүүчүгө кайтаруу — ээси же администратор.",
            "Only the owner or an administrator can charge the debt and return goods to the supplier.", "Borcu tahakkuk ettirmek ve ürünü tedarikçiye iade etmek yalnızca sahip veya yöneticinin işidir.",
            "Qarzni hisoblash va tovarni yetkazib beruvchiga qaytarish — faqat egasi yoki administrator.");

    private ConsignmentService Service() =>
        _service ??= ServiceForTests?.Invoke() ?? new ConsignmentService(new ConsignmentGateway(App.GetRequiredService<NurMarketApiClient>()), MoneyRefusal);

    // ------------------------------------------------------------------ загрузка

    public async Task LoadAsync()
    {
        if (_busy)
            return;
        SetBusy(true);
        try
        {
            await ReloadCoreAsync().ConfigureAwait(true);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async Task ReloadCoreAsync()
    {
        ShowStatus(T("Считаю проданное…", "Сатылганы эсептелүүдө…", "Counting what was sold…", "Satılan hesaplanıyor…", "Sotilgani hisoblanmoqda…"));
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(3));
            Snapshot = await Service().LoadAsync(cts.Token).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Консигнация: окно не смогло посчитать ({ex.GetType().Name}: {ex.Message}).", "WARNING");
            Snapshot = null;
            ShowStatus(ServerOutageMonitor.UserText(ex));
            Render();
            return;
        }
        Render();
        ShowStatus(Snapshot.Items.Count == 0
            ? T("Приходов «на реализацию» нет. Выберите способ оплаты «На реализацию (консигнация)», когда принимаете товар у поставщика.",
                "«Сатууга» кирүүлөр жок. Жеткирүүчүдөн товар кабыл алганда «Сатууга (консигнация)» төлөм ыкмасын тандаңыз.",
                "There are no deliveries “on consignment”. Choose the payment type “On consignment” when you receive goods from a supplier.",
                "«Konsinyasyon» girişi yok. Tedarikçiden mal kabul ederken «Konsinyasyon» ödeme türünü seçin.",
                "«Sotuvga» kirimlar yo'q. Yetkazib beruvchidan tovar qabul qilganda «Sotuvga (konsignatsiya)» to'lov turini tanlang.")
            : Snapshot.ServerProblem);
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        _refresh.IsEnabled = !busy;
        foreach (var b in _buttons.Values)
        {
            b.Charge.IsEnabled = !busy && b.Charge.Tag is true;
            b.Return.IsEnabled = !busy && b.Return.Tag is true;
            if (b.Reconcile is { } rec)
                rec.IsEnabled = !busy;
            if (b.Cancel is { } cnl)
                cnl.IsEnabled = !busy;
        }
    }

    private void ShowStatus(string text)
    {
        _status.Text = text;
        _status.IsVisible = !string.IsNullOrWhiteSpace(text);
    }

    private void ShowOutcome(ConsignmentOutcome outcome)
    {
        if (outcome.Warning)
        {
            _error.Text = outcome.Text;
            _error.IsVisible = true;
            _info.Text = "";
        }
        else
        {
            _error.IsVisible = false;
            _info.Text = outcome.Text;
        }
    }

    // ------------------------------------------------------------------ отрисовка

    private static string Q(double v) => MoneyText.Weight(v, "0.###");

    private void Render()
    {
        _list.Children.Clear();
        _buttons.Clear();
        if (Snapshot is null)
            return;
        var owner = MoneyRefusal() is null;
        foreach (var st in Snapshot.Items)
            _list.Children.Add(Card(st, owner));
    }

    private Control Card(ConsignmentStatus st, bool canMoney)
    {
        var doc = st.Doc;
        var body = new StackPanel { Spacing = 6 };

        // Шапка: поставщик и номер/дата прихода — слева, состояние — справа.
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var left = new StackPanel { Spacing = 2 };
        var who = new TextBlock { Text = doc.SupplierName.Length > 0 ? doc.SupplierName : "—", FontSize = 15, FontWeight = FontWeight.Bold, TextWrapping = TextWrapping.Wrap };
        Use(who, TextBlock.ForegroundProperty, "BrushText");
        left.Children.Add(who);
        var meta = new ThemedText("NurFontCaption")
        {
            Text = T("Приход № ", "Кирүү № ", "Delivery № ", "Giriş № ", "Kirim № ") + doc.Number + (doc.ReceivedAt is { } at ? " · " + at.ToString("dd.MM.yyyy HH:mm", System.Globalization.CultureInfo.InvariantCulture) : ""),
            TextWrapping = TextWrapping.Wrap,
        };
        Use(meta, TextBlock.ForegroundProperty, "BrushTextSoft");
        left.Children.Add(meta);
        head.Children.Add(left);
        var (stateText, stateBg, stateFg) = State(st);
        var pill = SectionCards.Pill(this, stateText, stateBg, stateFg);
        pill.Margin = new Thickness(12, 0, 0, 0);
        pill.VerticalAlignment = VerticalAlignment.Top;
        Grid.SetColumn(pill, 1);
        head.Children.Add(pill);
        body.Children.Add(head);

        // Строки: получено / продано / осталось.
        var rows = st.Lines.Select(l => (l.Line.Name + (l.Returned > ConsignmentRules.Eps ? T($" (возвр. {Q(l.Returned)})", $" (кайт. {Q(l.Returned)})", $" (ret. {Q(l.Returned)})", $" (iade {Q(l.Returned)})", $" (qayt. {Q(l.Returned)})") : ""),
            Q(l.Line.Qty) + (l.Line.Unit.Length > 0 ? " " + l.Line.Unit : ""), st.SoldKnown ? Q(l.Sold) : "—", st.SoldKnown ? Q(l.Unsold) : "—")).ToList();
        body.Children.Add(SectionCards.LinesTable(this, rows, T("Товар", "Товар", "Product", "Ürün", "Mahsulot"), T("Получено", "Алынды", "Received", "Alınan", "Olingan"),
            T("Продано", "Сатылды", "Sold", "Satılan", "Sotilgan"), T("Осталось", "Калды", "Left", "Kalan", "Qoldi")));

        // Суммы.
        if (st.SoldKnown && st.ChargesKnown)
        {
            var money = new TextBlock { FontSize = 13.5, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
            money.Text = T($"К начислению за проданное: {MoneyText.Som(st.ToChargeAmount)} ({Q(st.ToChargeQty)}) · уже начислено: {MoneyText.Som(st.ChargedAmount)} · непроданное: {Q(st.UnsoldQty)}",
                $"Сатылганы үчүн эсептелүүчү: {MoneyText.Som(st.ToChargeAmount)} ({Q(st.ToChargeQty)}) · мурун эсептелген: {MoneyText.Som(st.ChargedAmount)} · сатылбаганы: {Q(st.UnsoldQty)}",
                $"To charge for what was sold: {MoneyText.Som(st.ToChargeAmount)} ({Q(st.ToChargeQty)}) · already charged: {MoneyText.Som(st.ChargedAmount)} · unsold: {Q(st.UnsoldQty)}",
                $"Satılan için tahakkuk edecek: {MoneyText.Som(st.ToChargeAmount)} ({Q(st.ToChargeQty)}) · daha önce tahakkuk: {MoneyText.Som(st.ChargedAmount)} · satılmayan: {Q(st.UnsoldQty)}",
                $"Sotilgani uchun hisoblanadi: {MoneyText.Som(st.ToChargeAmount)} ({Q(st.ToChargeQty)}) · avval hisoblangan: {MoneyText.Som(st.ChargedAmount)} · sotilmagani: {Q(st.UnsoldQty)}");
            Use(money, TextBlock.ForegroundProperty, "BrushText");
            body.Children.Add(money);
        }
        else if (st.SoldProblem.Length > 0)
            body.Children.Add(Note(st.SoldProblem, danger: true));
        // 2026-12-06 (ревью денег, п. 2): начислено за единицы, которые покупатель потом вернул, — эти единицы поставщику не вернуть, пока долг не поправлен; причина — на экране, не молча.
        if (st.OverchargedQty > ConsignmentRules.Eps || st.OverchargedAmount > ConsignmentRules.MoneyEps)
            body.Children.Add(Note(ConsignmentService.OverchargedText(st.OverchargedQty, st.OverchargedAmount), danger: true));
        // 2026-12-06 (ревью денег, п. 1, 6, 8): «уже начислено» не прочиталось с сервера / в очереди есть неотправленные продажи — причина видна, а не только в подсказке кнопки.
        if (st.OnServer && st.SoldKnown && !st.ChargesKnown && st.ChargesProblem.Length > 0)
            body.Children.Add(Note(st.ChargesProblem, danger: true));
        if (st.PendingSalesProblem.Length > 0)
            body.Children.Add(Note(st.PendingSalesProblem, danger: false));

        var pendingCharge = doc.Charges.FirstOrDefault(c => !c.Done);
        if (pendingCharge is not null)
            body.Children.Add(Note(T($"Начисление {ConsignmentRules.ChargeNumber(doc.Number, pendingCharge.N)} на {MoneyText.Som(pendingCharge.Amount)} не завершено" + (pendingCharge.Error.Length > 0 ? ": " + pendingCharge.Error : "") + ". Нажмите «Повторить начисление» — второй долг не создастся.",
                $"{ConsignmentRules.ChargeNumber(doc.Number, pendingCharge.N)} эсептөөсү {MoneyText.Som(pendingCharge.Amount)} аякталган жок" + (pendingCharge.Error.Length > 0 ? ": " + pendingCharge.Error : "") + ". «Эсептөөнү кайталоо» баскычын басыңыз — экинчи карыз түзүлбөйт.",
                $"Charge {ConsignmentRules.ChargeNumber(doc.Number, pendingCharge.N)} of {MoneyText.Som(pendingCharge.Amount)} is not finished" + (pendingCharge.Error.Length > 0 ? ": " + pendingCharge.Error : "") + ". Press “Retry charge” — no second debt will be created.",
                $"{ConsignmentRules.ChargeNumber(doc.Number, pendingCharge.N)} tahakkuku {MoneyText.Som(pendingCharge.Amount)} tamamlanmadı" + (pendingCharge.Error.Length > 0 ? ": " + pendingCharge.Error : "") + ". «Tahakkuku tekrarla»ya basın — ikinci borç oluşmaz.",
                $"{ConsignmentRules.ChargeNumber(doc.Number, pendingCharge.N)} hisoblash {MoneyText.Som(pendingCharge.Amount)} tugallanmadi" + (pendingCharge.Error.Length > 0 ? ": " + pendingCharge.Error : "") + ". «Hisoblashni qayta urinish»ni bosing — ikkinchi qarz yaratilmaydi."), danger: true));
        var pendingReturn = doc.Returns.FirstOrDefault(r => !r.Done);
        if (pendingReturn is not null)
            body.Children.Add(Note(T($"Возврат непроданного ({Q(pendingReturn.Lines.Sum(l => l.Qty))}) не подтверждён сервером" + (pendingReturn.Error.Length > 0 ? ": " + pendingReturn.Error : "") + ". Нажмите «Повторить возврат» — второй возврат не оформится.",
                $"Сатылбаганды кайтаруу ({Q(pendingReturn.Lines.Sum(l => l.Qty))}) сервер тарабынан ырасталган жок" + (pendingReturn.Error.Length > 0 ? ": " + pendingReturn.Error : "") + ". «Кайтарууну кайталоо» баскычын басыңыз — экинчи кайтаруу түзүлбөйт.",
                $"The return of unsold goods ({Q(pendingReturn.Lines.Sum(l => l.Qty))}) is not confirmed by the server" + (pendingReturn.Error.Length > 0 ? ": " + pendingReturn.Error : "") + ". Press “Retry return” — a second return will not be created.",
                $"Satılmayanın iadesi ({Q(pendingReturn.Lines.Sum(l => l.Qty))}) sunucu tarafından onaylanmadı" + (pendingReturn.Error.Length > 0 ? ": " + pendingReturn.Error : "") + ". «İadeyi tekrarla»ya basın — ikinci iade oluşmaz.",
                $"Sotilmaganini qaytarish ({Q(pendingReturn.Lines.Sum(l => l.Qty))}) server tomonidan tasdiqlanmadi" + (pendingReturn.Error.Length > 0 ? ": " + pendingReturn.Error : "") + ". «Qaytarishni qayta urinish»ni bosing — ikkinchi qaytarish yaratilmaydi."), danger: true));

        // Действия: кнопки всегда на месте, закрытые — с подсказкой, почему.
        var charge = SectionCards.Secondary(pendingCharge is not null
            ? T("Повторить начисление", "Эсептөөнү кайталоо", "Retry charge", "Tahakkuku tekrarla", "Hisoblashni qayta urinish")
            : T("Начислить долг за проданное", "Сатылганы үчүн карыз эсептөө", "Charge debt for what was sold", "Satılan için borç tahakkuk ettir", "Sotilgani uchun qarz hisoblash"));
        var back = SectionCards.Secondary(pendingReturn is not null
            ? T("Повторить возврат", "Кайтарууну кайталоо", "Retry return", "İadeyi tekrarla", "Qaytarishni qayta urinish")
            : T("Вернуть непроданное", "Сатылбаганды кайтаруу", "Return the unsold", "Satılmayanı iade et", "Sotilmaganini qaytarish"));
        var canCharge = canMoney && st.OnServer && st.SoldKnown && st.ChargesKnown && (pendingCharge is not null || st.CanCharge); // 2026-12-06: без серверных начислений начислять нельзя
        var canReturn = canMoney && st.OnServer && st.SoldKnown && (pendingReturn is not null || st.CanReturn);
        charge.Tag = canCharge;
        back.Tag = canReturn;
        charge.IsEnabled = canCharge && !_busy;
        back.IsEnabled = canReturn && !_busy;
        ToolTip.SetTip(charge, canCharge ? T("Записать долг поставщику за проданное — деньги не списываются", "Жеткирүүчүгө сатылганы үчүн карыз жазуу — акча чыкпайт", "Record the debt to the supplier for what was sold — no money is taken",
                "Satılan için tedarikçiye borç yaz — para düşülmez", "Sotilgani uchun yetkazib beruvchiga qarz yozish — pul chiqarilmaydi") : DisabledReason(st, canMoney, charge: true));
        ToolTip.SetTip(back, canReturn ? T("Вернуть непроданный остаток поставщику (возврат без денежной компенсации)", "Сатылбаган калдыкты жеткирүүчүгө кайтаруу (акчалай компенсациясыз)", "Return the unsold remainder to the supplier (a return without money compensation)",
                "Satılmayan kalanı tedarikçiye iade et (para tazminatsız iade)", "Sotilmagan qoldiqni yetkazib beruvchiga qaytarish (pul kompensatsiyasisiz)") : DisabledReason(st, canMoney, charge: false));
        charge.Click += async (_, _) => await ChargeClickAsync(doc.Id).ConfigureAwait(true);
        back.Click += async (_, _) => await ReturnClickAsync(doc.Id).ConfigureAwait(true);
        // 2026-12-06 (второе ревью, п. 1, 2): выход из «заблокировано навсегда» — «Сверить с сервером» (принять сумму сервера, когда метка уже есть на сервере на другую сумму) и «Отменить начисление»
        // (убрать начисление, до сервера не дошедшее, чтобы «Начислить» посчитало заново). Только владелец и администратор; перед действием — подтверждение.
        Button? reconcile = null, cancel = null;
        if (canMoney && st.ChargesConflict && pendingCharge is not null)
        {
            reconcile = SectionCards.Secondary(T("Сверить с сервером", "Сервер менен салыштыруу", "Reconcile with server", "Sunucuyla eşitle", "Server bilan solishtirish"));
            ToolTip.SetTip(reconcile, T("Принять сумму из долга на сервере как фактическую (без новых денег); запись остаётся в журнале", "Сервердеги карыздын суммасын чындык катары кабыл алуу (жаңы акчасыз); жазуу журналда калат",
                "Accept the amount of the debt on the server as the actual one (no new money); the record stays in the journal", "Sunucudaki borcun tutarını gerçek kabul et (yeni para yok); kayıt defterde kalır", "Serverdagi qarz summasini haqiqiy deb qabul qilish (yangi pulsiz); yozuv jurnalda qoladi"));
            var recDoc = doc.Id;
            reconcile.Click += async (_, _) => await ReconcileClickAsync(recDoc).ConfigureAwait(true);
        }
        if (canMoney && pendingCharge is not null)
        {
            cancel = SectionCards.Secondary(T("Отменить начисление", "Эсептөөнү жокко чыгаруу", "Cancel charge", "Tahakkuku iptal et", "Hisoblashni bekor qilish"));
            ToolTip.SetTip(cancel, T("Убрать не законченное начисление (на сервере долга с этой меткой нет) — «Начислить» посчитает заново по свежим данным", "Аякталбаган эсептөөнү алып салуу (серверде бул белги менен карыз жок) — «Эсептөө» жаңы маалымат боюнча кайра эсептейт",
                "Remove the unfinished charge (there is no debt with this mark on the server) — “Charge” will recalculate from fresh data", "Tamamlanmamış tahakkuku kaldır (sunucuda bu işaretle borç yok) — «Tahakkuk» güncel verilerle yeniden hesaplar", "Tugallanmagan hisoblashni olib tashlash (serverda bu belgi bilan qarz yo'q) — «Hisoblash» yangi ma'lumot bo'yicha qaytadan hisoblaydi"));
            var cnlDoc = doc.Id;
            cancel.Click += async (_, _) => await CancelChargeClickAsync(cnlDoc).ConfigureAwait(true);
        }
        _buttons[doc.Id] = new CardButtons(charge, back, reconcile, cancel);
        var actions = new WrapPanel { Orientation = Orientation.Horizontal };
        charge.Margin = new Thickness(0, 4, 10, 0);
        back.Margin = new Thickness(0, 4, 10, 0);
        actions.Children.Add(charge);
        actions.Children.Add(back);
        foreach (var extra in new[] { reconcile, cancel })
            if (extra is not null)
            {
                extra.Margin = new Thickness(0, 4, 10, 0);
                actions.Children.Add(extra);
            }
        body.Children.Add(actions);
        if (!canMoney)
            body.Children.Add(Note(MoneyRefusal() ?? "", danger: false));

        return SectionCards.Group(this, body);
    }

    private static string DisabledReason(ConsignmentStatus st, bool canMoney, bool charge)
    {
        if (!canMoney)
            return MoneyRefusal() ?? "";
        if (!st.OnServer || !st.SoldKnown)
            return st.SoldProblem;
        if (charge && !st.ChargesKnown)
            return st.ChargesProblem;
        if (!charge && !st.ChargesKnown)
            return st.ChargesProblem;
        if (!charge && st.PendingSalesProblem.Length > 0)
            return st.PendingSalesProblem;
        if (!charge && (st.OverchargedQty > ConsignmentRules.Eps || st.OverchargedAmount > ConsignmentRules.MoneyEps))
            return ConsignmentService.OverchargedText(st.OverchargedQty, st.OverchargedAmount);
        if (charge)
            return T("Начислять пока нечего: проданное уже начислено или ничего не продано.", "Эсептей турган эч нерсе жок: сатылганы эсептелген же эч нерсе сатылган эмес.", "Nothing to charge yet: what was sold is already charged, or nothing was sold.",
                "Henüz tahakkuk ettirilecek bir şey yok: satılan zaten tahakkuk etti veya hiçbir şey satılmadı.", "Hisoblanadigan narsa yo'q: sotilgani allaqachon hisoblangan yoki hech narsa sotilmagan.");
        return T("Возвращать нечего: непроданного остатка нет.", "Кайтарууга эч нерсе жок: сатылбаган калдык жок.", "Nothing to return: there is no unsold stock.", "İade edilecek bir şey yok: satılmamış stok yok.",
            "Qaytariladigan narsa yo'q: sotilmagan qoldiq yo'q.");
    }

    private static (string Text, string Bg, string Fg) State(ConsignmentStatus st)
    {
        if (st.Doc.HasPendingCharge || st.Doc.HasPendingReturn)
            return (T("⚠ Не завершено", "⚠ Аякталган жок", "⚠ Not finished", "⚠ Tamamlanmadı", "⚠ Tugallanmadi"), "BrushDangerSoft", "BrushDangerOnSoft");
        if (!st.OnServer || !st.SoldKnown)
            return (T("Не посчитано", "Эсептелген жок", "Not counted", "Hesaplanmadı", "Hisoblanmadi"), "BrushWarningSoft", "BrushText");
        if (!st.ChargesKnown)
            return (T("Начисленное не прочитано", "Эсептелгени окулган жок", "Charges not read", "Tahakkuk okunamadı", "Hisoblangani o'qilmadi"), "BrushWarningSoft", "BrushText");
        if (st.OverchargedQty > ConsignmentRules.Eps || st.OverchargedAmount > ConsignmentRules.MoneyEps)
            return (T("⚠ Начислено больше", "⚠ Көп эсептелген", "⚠ Over-charged", "⚠ Fazla tahakkuk", "⚠ Ortiqcha hisoblangan"), "BrushDangerSoft", "BrushDangerOnSoft");
        if (st.Settled)
            return (T("Закрыто", "Жабык", "Settled", "Kapandı", "Yopilgan"), "BrushSuccessSoft", "BrushSuccess");
        if (st.CanCharge)
            return (T("К начислению " + MoneyText.Som(st.ToChargeAmount), "Эсептелет " + MoneyText.Som(st.ToChargeAmount), "To charge " + MoneyText.Som(st.ToChargeAmount), "Tahakkuk " + MoneyText.Som(st.ToChargeAmount), "Hisoblanadi " + MoneyText.Som(st.ToChargeAmount)), "BrushWarningSoft", "BrushText");
        return (T("На реализации", "Сатууда", "On consignment", "Konsinyasyonda", "Sotuvda"), "BrushPanelSoft", "BrushText");
    }

    private TextBlock Note(string text, bool danger)
    {
        var t = new ThemedText("NurFontCaption") { Text = text, TextWrapping = TextWrapping.Wrap };
        Use(t, TextBlock.ForegroundProperty, danger ? "BrushDangerOnSoft" : "BrushTextSoft");
        return t;
    }

    // ------------------------------------------------------------------ действия

    private async Task<bool> ConfirmAsync(string text, string confirm)
    {
        if (ConfirmForTests is { } f)
            return await f(text).ConfigureAwait(true);
        return await PosDialogs.ConfirmYesNoModalAsync(this, text, Title, confirm, T("Отмена", "Жокко чыгаруу", "Cancel", "İptal", "Bekor qilish")).ConfigureAwait(true);
    }

    private ConsignmentStatus? Find(string docId) => Snapshot?.Items.FirstOrDefault(i => string.Equals(i.Doc.Id, docId, StringComparison.OrdinalIgnoreCase));

    /// <summary>«Начислить долг за проданное» / «Повторить начисление»: подтверждение с суммой → ConsignmentService.ChargeAsync (с проверкой, что сумма не изменилась) → перечитать.</summary>
    public async Task ChargeClickAsync(string docId)
    {
        if (_busy || Find(docId) is not { } st)
            return;
        if (MoneyRefusal() is { } denied)
        {
            ShowOutcome(new ConsignmentOutcome(denied, true)); // права — до вопроса «Начислить?»
            return;
        }
        var pending = st.Doc.Charges.FirstOrDefault(c => !c.Done);
        if ((pending is null && !st.CanCharge) || !st.ChargesKnown)
        {
            // 2026-12-06 (ревью денег): кнопка закрыта — вопрос «Начислить?» не задаём, а говорим причину.
            ShowOutcome(new ConsignmentOutcome(DisabledReason(st, true, charge: true), true));
            return;
        }
        var amount = pending?.Amount ?? st.ToChargeAmount;
        var qty = pending is null ? st.ToChargeQty : ConsignmentRules.R3(pending.Lines.Sum(l => l.Qty));
        var text = T($"Начислить долг поставщику «{st.Doc.SupplierName}» за проданное: {Q(qty)} на {MoneyText.Som(amount)}?\nДеньги не списываются: в «Поставщиках» появится долг со сроком {ConsignmentRules.DebtDays} дней.",
            $"«{st.Doc.SupplierName}» жеткирүүчүсүнө сатылганы үчүн карыз эсептейлиби: {Q(qty)}, {MoneyText.Som(amount)}?\nАкча чыкпайт: «Жеткирүүчүлөрдө» {ConsignmentRules.DebtDays} күн мөөнөтү менен карыз пайда болот.",
            $"Charge the supplier “{st.Doc.SupplierName}” for what was sold: {Q(qty)}, {MoneyText.Som(amount)}?\nNo money is taken: a debt with a {ConsignmentRules.DebtDays}-day term will appear in “Suppliers”.",
            $"«{st.Doc.SupplierName}» tedarikçisine satılan için tahakkuk ettirilsin mi: {Q(qty)}, {MoneyText.Som(amount)}?\nPara düşülmez: «Tedarikçiler»de {ConsignmentRules.DebtDays} gün vadeli borç oluşur.",
            $"«{st.Doc.SupplierName}» yetkazib beruvchiga sotilgani uchun hisoblansinmi: {Q(qty)}, {MoneyText.Som(amount)}?\nPul chiqarilmaydi: «Yetkazib beruvchilar»da {ConsignmentRules.DebtDays} kunlik muddatli qarz paydo bo'ladi.");
        if (!await ConfirmAsync(text, T("Начислить", "Эсептөө", "Charge", "Tahakkuk ettir", "Hisoblash")).ConfigureAwait(true))
            return;
        await RunAsync(() => Service().ChargeAsync(docId, amount)).ConfigureAwait(true);
    }

    /// <summary>«Сверить с сервером»: подтверждение с суммами → ConsignmentService.ReconcileAsync → перечитать.</summary>
    public async Task ReconcileClickAsync(string docId)
    {
        if (_busy || Find(docId) is not { } st)
            return;
        if (MoneyRefusal() is { } denied)
        {
            ShowOutcome(new ConsignmentOutcome(denied, true));
            return;
        }
        var pending = st.Doc.Charges.FirstOrDefault(c => !c.Done);
        var server = pending is null ? null : st.ServerCharges?.FirstOrDefault(s => s.N == pending.N);
        if (pending is null || server is null)
        {
            ShowOutcome(new ConsignmentOutcome(T("Расхождений с сервером нет — сверять нечего. Нажмите «Обновить».", "Сервер менен айырма жок — салыштыра турган нерсе жок. «Жаңыртуу» баскычын басыңыз.", "No discrepancy with the server — nothing to reconcile. Press “Refresh”.",
                "Sunucuyla fark yok — eşitlenecek bir şey yok. «Yenile»ye basın.", "Server bilan farq yo'q — solishtiradigan narsa yo'q. «Yangilash»ni bosing."), false));
            return;
        }
        var text = T($"На сервере долг по метке {pending.Marker} — {MoneyText.Som(server.Amount)}, а в журнале этой кассы начисление было на {MoneyText.Som(pending.Amount)}.\nПринять сумму сервера как фактическую? Новые деньги не создаются; запись о сверке останется в журнале.",
            $"Серверде {pending.Marker} белгиси боюнча карыз — {MoneyText.Som(server.Amount)}, ал эми бул кассанын журналында эсептөө {MoneyText.Som(pending.Amount)} болчу.\nСервердин суммасын чындык катары кабыл алабызбы? Жаңы акча түзүлбөйт; салыштыруу жөнүндө жазуу журналда калат.",
            $"On the server the debt with the mark {pending.Marker} is {MoneyText.Som(server.Amount)}, while this till's journal had a charge of {MoneyText.Som(pending.Amount)}.\nAccept the server's amount as the actual one? No new money is created; the record of the reconciliation stays in the journal.",
            $"Sunucuda {pending.Marker} işaretli borç {MoneyText.Som(server.Amount)}, bu kasanın defterinde ise tahakkuk {MoneyText.Som(pending.Amount)} idi.\nSunucunun tutarı gerçek olarak kabul edilsin mi? Yeni para oluşmaz; eşitleme kaydı defterde kalır.",
            $"Serverda {pending.Marker} belgisi bo'yicha qarz {MoneyText.Som(server.Amount)}, bu kassa jurnalida esa hisoblash {MoneyText.Som(pending.Amount)} edi.\nServer summasi haqiqiy deb qabul qilinsinmi? Yangi pul yaratilmaydi; solishtirish yozuvi jurnalda qoladi.");
        if (!await ConfirmAsync(text, T("Сверить", "Салыштыруу", "Reconcile", "Eşitle", "Solishtirish")).ConfigureAwait(true))
            return;
        await RunAsync(() => Service().ReconcileAsync(docId)).ConfigureAwait(true);
    }

    /// <summary>«Отменить начисление»: подтверждение → ConsignmentService.CancelChargeAsync → перечитать.</summary>
    public async Task CancelChargeClickAsync(string docId)
    {
        if (_busy || Find(docId) is not { } st)
            return;
        if (MoneyRefusal() is { } denied)
        {
            ShowOutcome(new ConsignmentOutcome(denied, true));
            return;
        }
        var pending = st.Doc.Charges.FirstOrDefault(c => !c.Done);
        if (pending is null)
        {
            ShowOutcome(new ConsignmentOutcome(T("Незаконченного начисления нет — отменять нечего.", "Аякталбаган эсептөө жок — жокко чыгара турган нерсе жок.", "There is no unfinished charge — nothing to cancel.",
                "Tamamlanmamış tahakkuk yok — iptal edilecek bir şey yok.", "Tugallanmagan hisoblash yo'q — bekor qilinadigan narsa yo'q."), false));
            return;
        }
        var text = T($"Отменить не законченное начисление {ConsignmentRules.ChargeNumber(st.Doc.Number, pending.N)} на {MoneyText.Som(pending.Amount)}?\nДолг на сервере не создавался (это проверяется). Потом «Начислить» посчитает проданное заново.",
            $"{ConsignmentRules.ChargeNumber(st.Doc.Number, pending.N)} аякталбаган эсептөөсүн {MoneyText.Som(pending.Amount)} жокко чыгарабызбы?\nСерверде карыз түзүлгөн эмес (бул текшерилет). Андан кийин «Эсептөө» сатылганды кайра эсептейт.",
            $"Cancel the unfinished charge {ConsignmentRules.ChargeNumber(st.Doc.Number, pending.N)} of {MoneyText.Som(pending.Amount)}?\nNo debt was created on the server (this is checked). Then “Charge” will recalculate what was sold.",
            $"Tamamlanmamış {ConsignmentRules.ChargeNumber(st.Doc.Number, pending.N)} tahakkuku {MoneyText.Som(pending.Amount)} iptal edilsin mi?\nSunucuda borç oluşturulmadı (bu kontrol edilir). Sonra «Tahakkuk» satılanı yeniden hesaplar.",
            $"Tugallanmagan {ConsignmentRules.ChargeNumber(st.Doc.Number, pending.N)} hisoblash {MoneyText.Som(pending.Amount)} bekor qilinsinmi?\nServerda qarz yaratilmagan (bu tekshiriladi). Keyin «Hisoblash» sotilganini qaytadan hisoblaydi.");
        if (!await ConfirmAsync(text, T("Отменить начисление", "Эсептөөнү жокко чыгаруу", "Cancel charge", "Tahakkuku iptal et", "Hisoblashni bekor qilish")).ConfigureAwait(true))
            return;
        await RunAsync(() => Service().CancelChargeAsync(docId)).ConfigureAwait(true);
    }

    /// <summary>«Вернуть непроданное» / «Повторить возврат»: подтверждение с количеством → ConsignmentService.ReturnAsync → перечитать.</summary>
    public async Task ReturnClickAsync(string docId)
    {
        if (_busy || Find(docId) is not { } st)
            return;
        if (MoneyRefusal() is { } denied)
        {
            ShowOutcome(new ConsignmentOutcome(denied, true));
            return;
        }
        var pending = st.Doc.Returns.FirstOrDefault(r => !r.Done);
        if (pending is null && !st.CanReturn)
        {
            ShowOutcome(new ConsignmentOutcome(DisabledReason(st, true, charge: false), true)); // 2026-12-06 (ревью денег): причина вместо вопроса «Вернуть 0?»
            return;
        }
        var qty = pending is null ? st.UnsoldQty : ConsignmentRules.R3(pending.Lines.Sum(l => l.Qty));
        var text = T($"Вернуть поставщику «{st.Doc.SupplierName}» непроданное: {Q(qty)}?\nОстаток на складе уменьшится на это количество. Деньги не возвращаются — за непроданное долг не начислялся.",
            $"«{st.Doc.SupplierName}» жеткирүүчүсүнө сатылбаганды кайтаруу: {Q(qty)}?\nКампадагы калдык ушул санга азаят. Акча кайтарылбайт — сатылбаганы үчүн карыз эсептелген эмес.",
            $"Return the unsold goods to the supplier “{st.Doc.SupplierName}”: {Q(qty)}?\nThe stock will decrease by this quantity. No money is returned — no debt was charged for the unsold goods.",
            $"Satılmayan «{st.Doc.SupplierName}» tedarikçisine iade edilsin mi: {Q(qty)}?\nStok bu miktar kadar azalır. Para iade edilmez — satılmayan için borç tahakkuk ettirilmedi.",
            $"Sotilmagani «{st.Doc.SupplierName}» yetkazib beruvchiga qaytarilsinmi: {Q(qty)}?\nOmbordagi qoldiq shu miqdorga kamayadi. Pul qaytarilmaydi — sotilmagani uchun qarz hisoblanmagan.");
        if (!await ConfirmAsync(text, T("Вернуть", "Кайтаруу", "Return", "İade et", "Qaytarish")).ConfigureAwait(true))
            return;
        await RunAsync(() => Service().ReturnAsync(docId, qty)).ConfigureAwait(true);
    }

    private async Task RunAsync(Func<Task<ConsignmentOutcome>> action)
    {
        SetBusy(true);
        try
        {
            ConsignmentOutcome outcome;
            try
            {
                outcome = await action().ConfigureAwait(true);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                PosLogger.Log($"Консигнация: действие прервано ({ex.GetType().Name}: {ex.Message}).", "ERROR");
                outcome = new ConsignmentOutcome(ServerOutageMonitor.UserText(ex) + " " + T("Нажмите «Обновить» и проверьте состояние прихода.", "«Жаңыртуу» баскычын басып, кирүүнүн абалын текшериңиз.",
                    "Press “Refresh” and check the delivery state.", "«Yenile»ye basıp girişin durumunu kontrol edin.", "«Yangilash»ni bosib, kirim holatini tekshiring."), true);
            }
            ShowOutcome(outcome);
            await ReloadCoreAsync().ConfigureAwait(true);
        }
        finally
        {
            SetBusy(false);
        }
    }

    /// <summary>Только для проверок: состояние кнопок прихода — (текст «начислить», доступна, текст «вернуть», доступна).</summary>
    public (string Charge, bool ChargeEnabled, string Return, bool ReturnEnabled)? ButtonsForTests(string docId) =>
        _buttons.TryGetValue(docId, out var b) ? (b.Charge.Content as string ?? "", b.Charge.IsEnabled, b.Return.Content as string ?? "", b.Return.IsEnabled) : null;

    /// <summary>Только для проверок: есть ли у прихода кнопки «Сверить с сервером» / «Отменить начисление» и доступны ли они.</summary>
    public (bool Reconcile, bool Cancel)? ExtraButtonsForTests(string docId) =>
        _buttons.TryGetValue(docId, out var b) ? (b.Reconcile is { IsEnabled: true }, b.Cancel is { IsEnabled: true }) : null;

    private void Use(AvaloniaObject target, AvaloniaProperty property, string key) => target.Bind(property, (target is Control own ? own : this).GetResourceObservable(key));
}
