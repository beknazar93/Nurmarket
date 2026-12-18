using System.Globalization;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.ViewModels.Main;

/// <summary>2026-12-10 (просьба владельца «скидочные купоны с печатью на чековом принтере»): скан купона в кассе. Купон выдают владелец и администратор (окно «Скидочные купоны»),
/// в реестре компании — только хэш кода (<see cref="CouponRegistry"/>). Скан (NMC + 10 знаков) проверяется ДО QR клиента и до поиска товара: активен, срок, остаток применений
/// (локальный счётчик <see cref="CouponUseJournal"/> — пока сервер не считает, у каждой кассы он свой), свой клиент (именной купон без клиента в чеке подставляет клиента сам).
/// Скидка ставится в «скидку на чек» и ЗАМЕНЯЕТ ручную; акции работают как обычно. Одно применение = один чек: применение записывается только ПОСЛЕ успешной оплаты
/// (в том числе чека в очереди без связи); полный возврат чека возвращает применение (<see cref="ClientLoyaltyStore.ReverseRemainingForSale"/>), частичный — нет.
/// Перед оплатой купон проверяется заново (срок, остаток, клиент, минимальная сумма); если кассир сам поменял скидку на чек — купон считается снятым и не списывается.</summary>
public sealed partial class BasketPanelViewModel
{
    /// <param name="ServerCode">2026-12-10: купон проверил сервер (признак «coupons») — код хранится только в памяти (на диск не пишется); скидку при продаже считает сервер по promo_code.</param>
    private sealed record AppliedCoupon(CouponRecord Record, string? Percent, string? Total, string? ServerCode = null);

    /// <summary>Купоны, приложенные к открытым чекам (id вкладки → купон). Копия живёт в файле (<see cref="CouponAppliedStore"/>): после перезапуска кассы чек с купоном не теряет связь с ним.</summary>
    private readonly Dictionary<string, AppliedCoupon> _appliedCoupons = new(StringComparer.Ordinal);
    private bool _couponsHydrated;

    /// <summary>Купон текущей оплаты (после <see cref="PrepareCouponForPayment"/>): вкладка, запись и ожидаемая скидка на чек — по ней проверяем, что кассир не менял скидку в окне оплаты.</summary>
    private (string SessionId, CouponRecord Record, double ExpectedDiscount, bool Server)? _payCoupon;

    /// <summary>В снимок чека на время оплаты положен promo_code — после оплаты (успех или отказ) он убирается.</summary>
    private bool _promoMarkerSet;

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>«Купон …XA» вместо «Скидка на чек», пока скидка чека — от купона (подпись в строке итогов, раскладка не меняется).</summary>
    private string? ActiveCouponLabel()
    {
        var id = GetActiveSession()?.Id;
        if (id is null || !TryGetApplied(id, out var applied))
            return null;
        var (percent, total) = ReadOrderDiscount();
        if (!SameDiscount(percent, total, applied.Percent, applied.Total))
            return null;
        return Tr.T($"Купон …{applied.Record.Last2}", $"Купон …{applied.Record.Last2}", $"Coupon …{applied.Record.Last2}", $"Kupon …{applied.Record.Last2}", $"Kupon …{applied.Record.Last2}");
    }

    private bool TryGetApplied(string? sessionId, out AppliedCoupon applied)
    {
        applied = null!;
        if (string.IsNullOrEmpty(sessionId))
            return false;
        EnsureCouponsHydrated();
        return _appliedCoupons.TryGetValue(sessionId, out applied!);
    }

    /// <summary>2026-12-10 (аудит 10.12, дыры 2 и 4): купоны вкладок, связь с которыми после перезапуска не восстановилась (серверный купон — код на диск не пишется; локальный — записи нет в реестре).
    /// Скидка такого купона остаётся в чеке «бесплатно» (применение не спишется), поэтому она снимается, когда вкладка становится активной (<see cref="StripLostCoupon"/>).</summary>
    private readonly Dictionary<string, CouponAppliedEntry> _lostCoupons = new(StringComparer.Ordinal);

    private string? _couponLostNote;

    /// <summary>Купоны открытых вкладок поднимаются из файла один раз; <see cref="RestoreState"/> сбрасывает признак, чтобы разбор шёл по восстановленным вкладкам, а не по первичным.</summary>
    private void EnsureCouponsHydrated()
    {
        if (_couponsHydrated)
            return;
        _couponsHydrated = true;
        try
        {
            var records = CouponRegistry.Parse(UserPreferences.Instance.CouponsJson);
            foreach (var session in _sessions)
            {
                if (_appliedCoupons.ContainsKey(session.Id))
                    continue;
                var saved = CouponAppliedStore.Default.Get(session.Id);
                if (saved is null)
                    continue;
                var record = saved.Server ? null : records.FirstOrDefault(r => string.Equals(r.Id, saved.CouponId, StringComparison.OrdinalIgnoreCase));
                if (record is not null)
                    _appliedCoupons[session.Id] = new AppliedCoupon(record, saved.Percent, saved.Total);
                else
                    _lostCoupons[session.Id] = saved;
            }
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Купоны открытых чеков не восстановлены: {ex.Message}", "WARNING");
        }
    }

    /// <summary>Вкладка стала активной (UI-поток): если её купон потерян после перезапуска — скидка купона снимается из чека, кассиру — «отсканируйте купон заново». Если скидку уже поменяли руками — не трогаем.</summary>
    private void StripLostCoupon(string sessionId)
    {
        if (!_lostCoupons.Remove(sessionId, out var lost))
            return;
        CouponAppliedStore.Default.Remove(sessionId);
        var (percent, total) = ReadOrderDiscount();
        if ((percent is null && total is null) || !SameDiscount(percent, total, lost.Percent, lost.Total))
            return;
        ReceiptSnapshotCartEditor.PatchOrderDiscount(_cart, null, null);
        PosLogger.Log($"Купон: после перезапуска кассы связь с купоном чека потеряна ({(lost.Server ? "серверный" : "локальный")}) — скидка купона снята из чека.", "WARNING");
        _couponLostNote = Tr.T("Скидка по купону снята после перезапуска кассы: отсканируйте купон заново.", "Касса кайра иштеп баштагандан кийин купон боюнча арзандатуу алынды: купонду кайра сканерлеңиз.",
            "The coupon discount was removed after the till restarted: scan the coupon again.", "Kasa yeniden başladıktan sonra kupon indirimi kaldırıldı: kuponu yeniden okutun.", "Kassa qayta ishga tushgandan keyin kupon chegirmasi olib tashlandi: kuponni qayta skanerlang.");
        CartMessage = _couponLostNote;
    }

    private void ForgetCoupon(string? sessionId)
    {
        if (string.IsNullOrEmpty(sessionId))
            return;
        _appliedCoupons.Remove(sessionId);
        _lostCoupons.Remove(sessionId);
        CouponAppliedStore.Default.Remove(sessionId);
    }

    /// <summary>2026-12-10 (аудит 10.12, дыра 3): сколько применений купона уже «занято» другими открытыми чеками (вкладками). Применение пишется только после оплаты, поэтому без этого один купон
    /// на одно применение отсканировался бы в двух чеках сразу. Учитываются только живые вкладки.</summary>
    private int ReservedByOtherTabs(string couponId, string sessionId)
    {
        var open = _sessions.Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
        return _appliedCoupons.Count(p => !string.Equals(p.Key, sessionId, StringComparison.Ordinal) && open.Contains(p.Key)
                                          && string.Equals(p.Value.Record.Id, couponId, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Скидки совпадают: одинаковый процент или одинаковая сумма (сравнение числом, а не строкой — «10» и «10.0»).</summary>
    private static bool SameDiscount(string? percentA, string? totalA, string? percentB, string? totalB)
    {
        static double Num(string? s) => double.TryParse(s, NumberStyles.Any, Inv, out var v) ? v : 0;
        return Math.Abs(Num(percentA) - Num(percentB)) < 0.005 && Math.Abs(Num(totalA) - Num(totalB)) < 0.005;
    }

    private static string FormatNumber(decimal value) => value.ToString("0.##", Inv);

    private static ClientOption ClientOptionOf(CouponRecord record)
    {
        var name = record.ClientName ?? "";
        var phone = record.ClientPhone ?? "";
        var display = string.IsNullOrWhiteSpace(phone) ? name : $"{name} · {phone}";
        return new ClientOption { Id = record.ClientId ?? "", DisplayName = display, Name = name, Phone = phone };
    }

    private decimal ReceiptBase()
    {
        var totals = CartTotalsCalculator.Calculate(_cart.Root);
        return (decimal)Math.Max(0, totals.Subtotal - totals.LineDiscounts);
    }

    /// <summary>Скан купона до QR клиента и поиска товара. Есть признак сервера «coupons» и связь — купон проверяет сервер (GET pos/coupons/&lt;код&gt;/?client=); сети нет или признака нет — запасной путь
    /// по локальному реестру. Ответ сервера «нет такого / заблокирован / истёк / использован / чужой клиент / мал чек» — сообщение кассиру на 5 языках, скидка не ставится.</summary>
    private async Task HandleCouponScanAsync(string code)
    {
        ServerCouponCheck? server = null;
        var serverUnreachable = false;
        if (CouponsApi.ServerMode && OfflineModeHelper.SellLocally)
            serverUnreachable = true; // 2026-12-11: автономный режим — сервер купон не проверит
        else if (CouponsApi.ServerMode && CouponsApi.Default() is { } api)
        {
            string? clientId = null;
            await RunOnUiThreadAsync(() => clientId = GetActiveSession()?.Client?.Id).ConfigureAwait(true);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                // 2026-12-11 (аудит 11.12, блокер 7): было 8 с — кассир ждал с «занято» до 8 с при плохой связи. 4 с хватает живому серверу с запасом.
                using var cts = new CancellationTokenSource(CouponScanServerTimeout);
                server = await api.CheckAsync(code, clientId, cts.Token).ConfigureAwait(true);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // нет связи или сервер не ответил — запасной путь по локальному реестру (там только купоны, выданные до серверных); не найден — «нет связи», а не «купон не найден»
                serverUnreachable = true;
                PosLogger.Log($"Купон {CouponCode.Mask(code)}: сервер не ответил за {sw.ElapsedMilliseconds} мс ({ex.GetType().Name}) — проверка по локальному реестру.", "WARNING");
            }
        }
        // 2026-12-11 (аудит 11.12, п. 9): журнал применений читается вне UI-потока — проверка в UI-потоке берёт его из памяти.
        if (server is null)
            await Task.Run(CouponUseJournal.Default.Warm).ConfigureAwait(true);
        await RunOnUiThreadAsync(() => ApplyScannedCoupon(code, server, serverUnreachable)).ConfigureAwait(true);
    }

    /// <summary>2026-12-11 (аудит 11.12, блокер 7): сколько ждать сервер при скане купона.</summary>
    internal static readonly TimeSpan CouponScanServerTimeout = TimeSpan.FromSeconds(4);

    /// <summary>2026-12-11: текст кассиру — сервер купоны проверяет, но сейчас недоступен (вместо ложного «купон не найден»).</summary>
    internal static string CouponNoConnectionText() => Tr.T(
        "Нет связи с сервером: купон проверить нельзя. Скидка не применена. Повторите скан, когда связь появится, или продайте без купона.",
        "Сервер менен байланыш жок: купонду текшерүүгө болбойт. Арзандатуу колдонулган жок. Байланыш пайда болгондо кайра сканерлеңиз же купонсуз сатыңыз.",
        "No connection to the server: the coupon cannot be checked. The discount was not applied. Scan again when the connection is back, or sell without the coupon.",
        "Sunucuyla bağlantı yok: kupon kontrol edilemiyor. İndirim uygulanmadı. Bağlantı gelince yeniden okutun veya kuponsuz satın.",
        "Server bilan aloqa yo'q: kuponni tekshirib bo'lmaydi. Chegirma qo'llanmadi. Aloqa tiklanganda qayta skanerlang yoki kuponsiz soting.");

    /// <summary>Скан купона (UI-поток). <paramref name="server"/> — ответ сервера на проверку (null — проверка по локальному реестру).
    /// <paramref name="serverUnreachable"/> — 2026-12-11: сервер купоны проверяет, но не ответил (тогда «не найден в локальном реестре» = «нет связи»).</summary>
    private void ApplyScannedCoupon(string code, ServerCouponCheck? server = null, bool serverUnreachable = false)
    {
        var mask = CouponCode.Mask(code);
        PosLogger.Log($"Скан: скидочный купон {mask}.", "CART");
        var session = GetActiveSession();
        if (session is null)
            return;
        if (!_cart.HasCart || _cart.LineCount == 0)
        {
            CartMessage = Tr.T("Сначала добавьте товары в чек, потом отсканируйте купон.", "Адегенде чекке товар кошуңуз, анан купонду сканерлеңиз.",
                "Add items to the receipt first, then scan the coupon.", "Önce fişe ürün ekleyin, sonra kuponu okutun.", "Avval chekka mahsulot qo'shing, keyin kuponni skanerlang.");
            return;
        }

        CouponCheck check;
        if (server is not null)
        {
            if (!server.Ok)
            {
                PosLogger.Log($"Купон {mask}: сервер отказал ({server.Reason}).", "CART");
                CartMessage = CouponsApi.MessageFor(server.Reason, server.Detail);
                return;
            }
            if (server.Value is not { } serverValue || serverValue <= 0m)
            {
                PosLogger.Log($"Купон {mask}: сервер не вернул размер скидки.", "WARNING");
                CartMessage = CouponsApi.MessageFor(null);
                return;
            }
            var serverRecord = new CouponRecord
            {
                Id = "srv:" + code, // только в памяти; с диском и журналом эта запись не связана
                Last2 = code[^2..],
                Kind = string.Equals(server.Kind, "amount", StringComparison.OrdinalIgnoreCase) || string.Equals(server.Kind, "sum", StringComparison.OrdinalIgnoreCase) ? CouponRegistry.KindSum : CouponRegistry.KindPercent,
                Value = serverValue,
                MaxUses = Math.Max(1, server.UsesTotal ?? server.UsesLeft ?? 1),
                MinReceipt = server.MinReceipt is > 0 ? server.MinReceipt : null,
                ClientId = string.IsNullOrWhiteSpace(server.ClientId) ? null : server.ClientId,
                ClientName = server.ClientName,
                ExpiresAt = server.EndsAt?.ToUnixTimeMilliseconds(),
            };
            var maxUses = serverRecord.MaxUses;
            check = new CouponCheck(CouponStatus.Ok, serverRecord, Math.Max(0, maxUses - (server.UsesLeft ?? maxUses)));
        }
        else
        {
            var records = CouponRegistry.Parse(UserPreferences.Instance.CouponsJson);
            check = CouponRegistry.Verify(code, records, DateTimeOffset.UtcNow, CouponUseJournal.Default.UsedCount, session.Client?.Id, CouponRegistry.CompanySalt()); // 2026-12-17: ищем и с солью, и без (старые купоны)
            if (check.Status == CouponStatus.Unknown && serverUnreachable)
            {
                // 2026-12-11 (аудит 11.12, блокер 7): серверного купона в локальном реестре нет и быть не может — «купон не найден» было бы неправдой
                PosLogger.Log($"Купон {mask}: сервер недоступен, в локальном реестре купона нет — «нет связи».", "CART");
                CartMessage = CouponNoConnectionText();
                return;
            }
            if (check.Record is not null && !CouponUseJournal.Default.IsAvailable)
            {
                // 2026-12-11 (аудит 11.12, блокер 3): журнал применений не читается — купон недоступен (fail-closed), с понятным текстом
                PosLogger.Log($"Купон {mask}: журнал применений недоступен — скидка не применена.", "WARNING");
                CartMessage = CouponUseJournal.UnavailableText();
                return;
            }
            if (check.Status != CouponStatus.Ok || check.Record is null)
            {
                PosLogger.Log($"Купон {mask}: отказ ({check.Status}).", "CART");
                CartMessage = CouponRegistry.StatusText(check.Status, check);
                return;
            }
        }

        var record = check.Record;
        // 2026-12-10 (аудит 10.12, дыра 3): применения, уже занятые этим купоном в других открытых чеках, считаются сразу — не после оплаты.
        EnsureCouponsHydrated();
        var reservedElsewhere = ReservedByOtherTabs(record.Id, session.Id);
        if (reservedElsewhere > 0 && check.Left - reservedElsewhere < 1)
        {
            PosLogger.Log($"Купон {mask}: уже лежит в другом открытом чеке, свободных применений не осталось.", "CART");
            CartMessage = Tr.T($"Купон {CouponMaskText(record)} уже применён в другом открытом чеке, свободных применений не осталось. Скидка не применена.",
                $"{CouponMaskText(record)} купону башка ачык чекте колдонулуп жатат, бош колдонуу калган жок. Арзандатуу колдонулган жок.",
                $"Coupon {CouponMaskText(record)} is already used in another open receipt and no free uses are left. The discount was not applied.",
                $"{CouponMaskText(record)} kuponu başka bir açık fişte kullanılıyor, boş hak kalmadı. İndirim uygulanmadı.",
                $"{CouponMaskText(record)} kuponi boshqa ochiq chekda ishlatilmoqda, bo'sh qo'llanish qolmadi. Chegirma qo'llanmadi.");
            return;
        }

        var receiptBase = ReceiptBase();
        if (!CouponRegistry.MeetsMinimum(record, receiptBase))
        {
            PosLogger.Log($"Купон {mask}: сумма чека меньше минимальной.", "CART");
            CartMessage = CouponRegistry.StatusText(CouponStatus.MinReceipt, new CouponCheck(CouponStatus.MinReceipt, record, check.Used));
            return;
        }

        var amount = CouponRegistry.DiscountAmount(record, receiptBase);
        if (amount <= 0m)
        {
            CartMessage = Tr.T("Скидка по купону на этот чек равна нулю.", "Бул чекке купон боюнча арзандатуу нөлгө барабар.", "The coupon discount on this receipt is zero.",
                "Bu fişte kupon indirimi sıfır.", "Bu chekda kupon chegirmasi nolga teng.");
            return;
        }

        var (prevPercent, prevTotal) = ReadOrderDiscount();
        var hadPrevious = prevPercent is not null || prevTotal is not null;
        TryGetApplied(session.Id, out var previousCoupon);
        var wasCoupon = previousCoupon is not null && SameDiscount(prevPercent, prevTotal, previousCoupon.Percent, previousCoupon.Total);
        if (wasCoupon && string.Equals(previousCoupon!.Record.Id, record.Id, StringComparison.OrdinalIgnoreCase))
        {
            CartMessage = Tr.T($"Купон {CouponMaskText(record)} уже применён в этом чеке.", $"{CouponMaskText(record)} купону бул чекте колдонулуп калган.",
                $"Coupon {CouponMaskText(record)} is already applied to this receipt.", $"{CouponMaskText(record)} kuponu bu fişte zaten uygulanmış.", $"{CouponMaskText(record)} kuponi bu chekda allaqachon qo'llangan.");
            return;
        }

        // именной купон без клиента в чеке — касса сама ставит клиента (бонусы и долг пойдут на него)
        var clientAttached = false;
        if (record.IsPersonal && session.Client is null && (server is null || !string.IsNullOrWhiteSpace(record.ClientName)))
        {
            session.Client = ClientOptionOf(record);
            clientAttached = true;
        }

        var percentText = record.IsPercent ? FormatNumber(record.Value) : null;
        var sumText = record.IsPercent ? null : FormatNumber(amount);
        ReceiptSnapshotCartEditor.PatchOrderDiscount(_cart, percentText, sumText);
        var applied = new AppliedCoupon(record, percentText, sumText, server is not null ? code : null);
        _appliedCoupons[session.Id] = applied;
        // серверный код на диск не пишется (только пометка «серверный»: после перезапуска скидка такого купона снимается, аудит 10.12, дыра 2)
        CouponAppliedStore.Default.Set(new CouponAppliedEntry
        {
            SessionId = session.Id, CouponId = server is null ? record.Id : "srv:" + record.Last2, Percent = percentText, Total = sumText, At = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), Server = server is not null,
        });
        try { CouponAppliedStore.Default.Keep(_sessions.Select(s => s.Id).ToArray()); } catch { /* уборка — не повод ломать скан */ }
        RefreshFromCart();
        OnPropertyChanged(nameof(OrderDiscountText));

        var leftAfter = Math.Max(0, check.Left - 1);
        var text = Tr.T($"Купон {CouponMaskText(record)}: −{CouponRegistry.ValueText(record)} (после этого чека останется {leftAfter} из {record.MaxUses}).",
            $"Купон {CouponMaskText(record)}: −{CouponRegistry.ValueText(record)} (бул чектен кийин {leftAfter} / {record.MaxUses} калат).",
            $"Coupon {CouponMaskText(record)}: −{CouponRegistry.ValueText(record)} ({leftAfter} of {record.MaxUses} will be left after this receipt).",
            $"Kupon {CouponMaskText(record)}: −{CouponRegistry.ValueText(record)} (bu fişten sonra {record.MaxUses} hakkın {leftAfter}'i kalacak).",
            $"Kupon {CouponMaskText(record)}: −{CouponRegistry.ValueText(record)} (bu chekdan keyin {record.MaxUses} dan {leftAfter} qoladi).");
        if (clientAttached)
            text += " " + Tr.T($"Клиент: {record.ClientName}.", $"Кардар: {record.ClientName}.", $"Customer: {record.ClientName}.", $"Müşteri: {record.ClientName}.", $"Mijoz: {record.ClientName}.");
        if (hadPrevious && !wasCoupon)
            text += " " + Tr.T("Прежняя скидка на чек заменена.", "Мурдагы чектеги арзандатуу алмаштырылды.", "The previous receipt discount was replaced.", "Önceki fiş indirimi değiştirildi.", "Oldingi chek chegirmasi almashtirildi.");
        else if (wasCoupon)
            text += " " + Tr.T("Прежний купон заменён.", "Мурдагы купон алмаштырылды.", "The previous coupon was replaced.", "Önceki kupon değiştirildi.", "Oldingi kupon almashtirildi.");
        CartMessage = text;
    }

    private static string CouponMaskText(CouponRecord record) => "…" + record.Last2;

    /// <summary>Перед оплатой (UI-поток): купон чека проверяется заново — срок, остаток, клиент, минимальная сумма; скидка «суммой» пересчитывается под текущий чек.
    /// Возвращает текст, если оплату надо остановить (купон больше не действует и снят из чека), иначе null. Если кассир сам поменял скидку на чек — купон молча считается снятым.</summary>
    private string? PrepareCouponForPayment(string? sessionId)
    {
        _payCoupon = null;
        // 2026-12-11 (аудит 11.12, блокер 5): promo_code мог остаться в снимке чека после сбоя кассы при открытом окне оплаты (finally не успел). Он ставится заново только ниже,
        // для живого серверного купона этой вкладки; иначе сервер дал бы скидку купона, которой нет в итоге кассы.
        if (_cart.HasCart && QuickCheckoutBody.PromoCodeFrom(_cart.Root) is not null)
        {
            ReceiptSnapshotCartEditor.PatchPromoCode(_cart, null);
            PosLogger.Log("Купон: в снимке чека остался promo_code прошлой оплаты — убран до оплаты.", "WARNING");
        }
        _promoMarkerSet = false;
        if (!TryGetApplied(sessionId, out var applied))
            return null;
        var (curPercent, curTotal) = ReadOrderDiscount();
        if (!SameDiscount(curPercent, curTotal, applied.Percent, applied.Total))
        {
            PosLogger.Log($"Купон …{applied.Record.Last2}: скидка на чек изменена вручную — купон не списывается.", "CART");
            ForgetCoupon(sessionId);
            return null;
        }

        var session = GetActiveSession();
        if (applied.ServerCode is { } serverCode)
            return PrepareServerCouponForPayment(sessionId!, applied, serverCode);
        var record = CouponRegistry.Parse(UserPreferences.Instance.CouponsJson).FirstOrDefault(r => string.Equals(r.Id, applied.Record.Id, StringComparison.OrdinalIgnoreCase));
        var check = record is null
            ? new CouponCheck(CouponStatus.Unknown)
            : CouponRegistry.Check(record, DateTimeOffset.UtcNow, CouponUseJournal.Default.UsedCount, session?.Client?.Id);
        if (record is not null && !CouponUseJournal.Default.IsAvailable)
        {
            // 2026-12-11 (аудит 11.12, блокер 3): журнал применений не читается — купон снимается (fail-closed), кассиру — понятная причина
            PosLogger.Log($"Купон …{applied.Record.Last2}: перед оплатой журнал применений недоступен — снят из чека.", "WARNING");
            ReceiptSnapshotCartEditor.PatchOrderDiscount(_cart, null, null);
            ForgetCoupon(sessionId);
            RefreshFromCart();
            OnPropertyChanged(nameof(OrderDiscountText));
            return Tr.T($"Купон …{applied.Record.Last2} снят из чека, оплата не проведена. ", $"Купон …{applied.Record.Last2} чектен алынды, төлөм өткөрүлгөн жок. ",
                $"Coupon …{applied.Record.Last2} was removed from the receipt; the payment was not made. ", $"Kupon …{applied.Record.Last2} fişten kaldırıldı, ödeme yapılmadı. ",
                $"Kupon …{applied.Record.Last2} chekdan olib tashlandi, to'lov o'tkazilmadi. ") + CouponUseJournal.UnavailableText();
        }
        if (check.Status == CouponStatus.Ok && record is not null)
        {
            if (record.IsPersonal && session is not null && session.Client is null)
                session.Client = ClientOptionOf(record); // клиента убрали из чека — возвращаем: купон именной
            if (!CouponRegistry.MeetsMinimum(record, ReceiptBase()))
                check = new CouponCheck(CouponStatus.MinReceipt, record, check.Used);
        }

        if (check.Status != CouponStatus.Ok || record is null)
        {
            PosLogger.Log($"Купон …{applied.Record.Last2}: перед оплатой не прошёл проверку ({check.Status}) — снят из чека.", "CART");
            ReceiptSnapshotCartEditor.PatchOrderDiscount(_cart, null, null);
            ForgetCoupon(sessionId);
            RefreshFromCart();
            OnPropertyChanged(nameof(OrderDiscountText));
            return Tr.T($"Купон …{applied.Record.Last2} снят из чека, оплата не проведена. ", $"Купон …{applied.Record.Last2} чектен алынды, төлөм өткөрүлгөн жок. ",
                $"Coupon …{applied.Record.Last2} was removed from the receipt; the payment was not made. ", $"Kupon …{applied.Record.Last2} fişten kaldırıldı, ödeme yapılmadı. ",
                $"Kupon …{applied.Record.Last2} chekdan olib tashlandi, to'lov o'tkazilmadi. ") + CouponRegistry.StatusText(check.Status == CouponStatus.Ok ? CouponStatus.Unknown : check.Status, check);
        }

        if (!record.IsPercent)
        {
            // сумма скидки не больше суммы чека: чек мог вырасти или уменьшиться с момента скана
            var amountText = FormatNumber(CouponRegistry.DiscountAmount(record, ReceiptBase()));
            if (!SameDiscount(null, amountText, applied.Percent, applied.Total))
            {
                ReceiptSnapshotCartEditor.PatchOrderDiscount(_cart, null, amountText);
                applied = new AppliedCoupon(record, null, amountText);
                _appliedCoupons[sessionId!] = applied;
                CouponAppliedStore.Default.Set(new CouponAppliedEntry { SessionId = sessionId!, CouponId = record.Id, Total = amountText, At = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() });
                RefreshFromCart();
            }
        }

        _payCoupon = (sessionId!, record, CartTotalsCalculator.Calculate(_cart.Root).OrderDiscount, false);
        return null;
    }

    /// <summary>Перед оплатой купона, проверенного сервером: минимальная сумма и размер скидки «суммой» пересчитываются под текущий чек; в снимок чека ложится promo_code — скидку считает сервер,
    /// а локальная скидка на чек из тела продажи убирается (QuickCheckoutBody), expected_total включает скидку купона. Серверный отказ при оплате (купон уже использован на другой кассе) сервис оплаты возвращает как CouponRejected: чек не проводится, купон снимается (2026-12-10, аудит дыра 1).</summary>
    private string? PrepareServerCouponForPayment(string sessionId, AppliedCoupon applied, string code)
    {
        var record = applied.Record;
        // 2026-12-10 (аудит 10.12, дыра 1): без связи с сервером (автономный режим/авария) купон проверить нельзя, а старый путь провёл бы его скидку как ручную — купон снимается ДО окна оплаты.
        if (OfflineModeHelper.SellLocally)
        {
            DropCouponFromReceipt(sessionId);
            return Tr.T($"Купон …{record.Last2} снят из чека, оплата не проведена. ", $"Купон …{record.Last2} чектен алынды, төлөм өткөрүлгөн жок. ", $"Coupon …{record.Last2} was removed from the receipt; the payment was not made. ",
                $"Kupon …{record.Last2} fişten kaldırıldı, ödeme yapılmadı. ", $"Kupon …{record.Last2} chekdan olib tashlandi, to'lov o'tkazilmadi. ") + Tr.T("Нет связи с сервером, а скидочный купон проверяет только он. Продайте без купона или повторите, когда связь появится.",
                "Сервер менен байланыш жок, ал эми арзандатуу купонун ал гана текшерет. Купонсуз сатыңыз же байланыш пайда болгондо кайталаңыз.",
                "There is no connection to the server, and only the server verifies a discount coupon. Sell without the coupon or retry when the connection is back.",
                "Sunucuyla bağlantı yok, indirim kuponunu ise yalnızca sunucu doğrular. Kuponsuz satın veya bağlantı gelince tekrar deneyin.",
                "Server bilan aloqa yo'q, chegirma kuponini esa faqat server tekshiradi. Kuponsiz soting yoki aloqa tiklanganda qayta urining.");
        }
        if (!CouponRegistry.MeetsMinimum(record, ReceiptBase()))
        {
            DropCouponFromReceipt(sessionId);
            return Tr.T($"Купон …{record.Last2} снят из чека, оплата не проведена. ", $"Купон …{record.Last2} чектен алынды, төлөм өткөрүлгөн жок. ", $"Coupon …{record.Last2} was removed from the receipt; the payment was not made. ",
                $"Kupon …{record.Last2} fişten kaldırıldı, ödeme yapılmadı. ", $"Kupon …{record.Last2} chekdan olib tashlandi, to'lov o'tkazilmadi. ") + CouponsApi.MessageFor("coupon_min_receipt");
        }
        if (!record.IsPercent)
        {
            var amountText = FormatNumber(CouponRegistry.DiscountAmount(record, ReceiptBase()));
            if (!SameDiscount(null, amountText, applied.Percent, applied.Total))
            {
                ReceiptSnapshotCartEditor.PatchOrderDiscount(_cart, null, amountText);
                _appliedCoupons[sessionId] = applied with { Percent = null, Total = amountText };
                CouponAppliedStore.Default.Set(new CouponAppliedEntry { SessionId = sessionId, CouponId = "srv:" + record.Last2, Total = amountText, At = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), Server = true }); // 2026-12-10: запись для перезапуска — с новой суммой
                RefreshFromCart();
            }
        }
        ReceiptSnapshotCartEditor.PatchPromoCode(_cart, code);
        _promoMarkerSet = true;
        _payCoupon = (sessionId, record, CartTotalsCalculator.Calculate(_cart.Root).OrderDiscount, true);
        return null;
    }

    /// <summary>2026-12-10: купон и его скидка снимаются из чека (UI-поток): отказ сервера, нет связи, купон перестал подходить. Если вкладка не активная — скидка снимется при её открытии (<see cref="StripLostCoupon"/>).</summary>
    private void DropCouponFromReceipt(string? sessionId)
    {
        if (string.IsNullOrEmpty(sessionId))
            return;
        var hasApplied = TryGetApplied(sessionId, out var applied);
        ForgetCoupon(sessionId);
        if (hasApplied)
        {
            if (string.Equals(GetActiveSession()?.Id, sessionId, StringComparison.Ordinal))
            {
                var (percent, total) = ReadOrderDiscount();
                if (SameDiscount(percent, total, applied.Percent, applied.Total))
                    ReceiptSnapshotCartEditor.PatchOrderDiscount(_cart, null, null);
            }
            else
                _lostCoupons[sessionId] = new CouponAppliedEntry { SessionId = sessionId, Percent = applied.Percent, Total = applied.Total, Server = applied.ServerCode is not null };
        }
        RefreshFromCart();
        OnPropertyChanged(nameof(OrderDiscountText));
    }

    /// <summary>2026-12-10 (аудит 10.12, дыра 1): сервер отказал по купону при оплате (или проверить его нельзя) — купон снимается из чека; ручную скидку, которую кассир поставил вместо купона, не трогаем.</summary>
    private void DropRefusedCoupon(string? sessionId)
    {
        _payCoupon = null;
        DropCouponFromReceipt(sessionId);
    }

    /// <summary>2026-12-10 (аудит 10.12, дыра 6): сервер молча отбрасывает скидку на чек, если в теле есть promo_code (QuickCheckoutBody). Кассир в окне оплаты поменял скидку (или списал баллы) —
    /// серверный купон снимается: дальше чек идёт с этой скидкой как с ручной, итог окна оплаты и итог сервера совпадают. Возвращает true, если купон снят.</summary>
    private bool DropServerCouponIfDiscountEdited(CheckoutViewModel checkoutVm)
    {
        if (_payCoupon is not { Server: true } pay)
            return false;
        if (checkoutVm.PendingOrderDiscountBody is null && Math.Abs(checkoutVm.OrderDiscountAmount - pay.ExpectedDiscount) <= 0.02)
            return false;
        PosLogger.Log($"Купон …{pay.Record.Last2}: скидка изменена в окне оплаты — серверный купон снят, чек идёт с этой скидкой как с ручной.", "CART");
        _payCoupon = null;
        _promoMarkerSet = false;
        ReceiptSnapshotCartEditor.PatchPromoCode(_cart, null);
        ForgetCoupon(pay.SessionId);
        MainStatusViewModel.TryShowInfoToast(Tr.T($"Купон …{pay.Record.Last2} снят: скидка изменена в окне оплаты.", $"Купон …{pay.Record.Last2} алынды: төлөм терезесинде арзандатуу өзгөртүлдү.",
            $"Coupon …{pay.Record.Last2} removed: the discount was changed in the payment window.", $"Kupon …{pay.Record.Last2} kaldırıldı: ödeme penceresinde indirim değiştirildi.", $"Kupon …{pay.Record.Last2} olib tashlandi: to'lov oynasida chegirma o'zgartirildi."));
        return true;
    }

    /// <summary>После оплаты (успех или отказ): promo_code убирается из снимка чека — код не должен остаться в состоянии кассы.</summary>
    private async Task ClearPromoMarkerAsync()
    {
        if (!_promoMarkerSet)
            return;
        _promoMarkerSet = false;
        try
        {
            await RunOnUiThreadAsync(() =>
            {
                if (_cart.HasCart)
                    ReceiptSnapshotCartEditor.PatchPromoCode(_cart, null);
            }).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Купон: promo_code не убран из чека ({ex.GetType().Name}).", "WARNING");
        }
    }

    /// <summary>После успешной оплаты: записать применение купона (один чек = одно применение). Скидку в окне оплаты кассир мог изменить — тогда применение не списывается.</summary>
    private void RecordCouponUseAfterSale(CheckoutViewModel checkoutVm, string? saleRef, PosCheckoutResult? result = null)
    {
        var pay = _payCoupon;
        _payCoupon = null;
        if (pay is null)
            return;
        if (pay.Value.Server)
        {
            // применение записал сервер (счётчик общий, возврат чека вернёт его сам) — локальный журнал не ведём; скидку, которую он провёл, показываем кассиру
            ForgetCoupon(pay.Value.SessionId);
            if (ServerCouponNote(result) is { } note)
                _ = RunOnUiThreadAsync(() => MainStatusViewModel.TryShowInfoToast(note));
            return;
        }
        try
        {
            if (Math.Abs(checkoutVm.OrderDiscountAmount - pay.Value.ExpectedDiscount) > 0.02)
            {
                PosLogger.Log($"Купон …{pay.Value.Record.Last2}: скидка в окне оплаты изменена — применение не списано.", "CART");
                return;
            }
            CouponUseJournal.Default.Record(pay.Value.Record.Id, saleRef, DateTimeOffset.UtcNow);
            PosLogger.Log($"Купон …{pay.Value.Record.Last2}: применение записано (чек оплачен).", "CART");
            if (pay.Value.Record.IsPersonal && !string.Equals(checkoutVm.ClientId, pay.Value.Record.ClientId, StringComparison.OrdinalIgnoreCase))
                PosLogger.Log($"Купон …{pay.Value.Record.Last2}: именной, но в оплате другой клиент.", "WARNING");
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Купон: применение не записано: {ex.Message}", "WARNING");
        }
        finally
        {
            ForgetCoupon(pay.Value.SessionId);
        }
    }

    /// <summary>order_discounts[{kind:"coupon", code_mask, amount, uses_left}] из ответа pos/checkout/ — строка для кассира «Купон …XY: −N, осталось M». null — купона в ответе нет.</summary>
    public static string? ServerCouponNote(PosCheckoutResult? result)
    {
        if (result?.CheckoutResponse is not { ValueKind: System.Text.Json.JsonValueKind.Object } root)
            return null;
        var discounts = root.TryGetProperty("order_discounts", out var d) ? d
            : root.TryGetProperty("sale", out var sale) && sale.ValueKind == System.Text.Json.JsonValueKind.Object && sale.TryGetProperty("order_discounts", out var d2) ? d2 : default;
        if (discounts.ValueKind != System.Text.Json.JsonValueKind.Array)
            return null;
        foreach (var x in discounts.EnumerateArray())
        {
            if (x.ValueKind != System.Text.Json.JsonValueKind.Object || !x.TryGetProperty("kind", out var kind) || kind.GetString() != "coupon")
                continue;
            string Field(string name) => x.TryGetProperty(name, out var v) ? (v.ValueKind == System.Text.Json.JsonValueKind.String ? v.GetString() ?? "" : v.ToString()) : "";
            var mask = Field("code_mask");
            var amount = decimal.TryParse(Field("amount"), NumberStyles.Any, Inv, out var a) ? MoneyText.Som(a) : Field("amount");
            var left = Field("uses_left");
            return Tr.T($"Купон {mask}: −{amount}" + (left.Length > 0 ? $", осталось применений: {left}" : ""), $"Купон {mask}: −{amount}" + (left.Length > 0 ? $", калган колдонуу: {left}" : ""),
                $"Coupon {mask}: −{amount}" + (left.Length > 0 ? $", uses left: {left}" : ""), $"Kupon {mask}: −{amount}" + (left.Length > 0 ? $", kalan kullanım: {left}" : ""),
                $"Kupon {mask}: −{amount}" + (left.Length > 0 ? $", qolgan qo'llanish: {left}" : ""));
        }
        return null;
    }
}
