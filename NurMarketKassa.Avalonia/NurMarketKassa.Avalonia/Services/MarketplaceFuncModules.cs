using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Services;

// 2026-12-07: карточки 11 платных модулей-функций сервера (GET users/func-modules/) на общей витрине кассы и программы владельца.
// Название, описание и цена — с сервера; значок, цвет и короткая фраза — наши. Ответа сервера нет (старый сервер, нет связи) — карточек нет.
// По этим модулям касса ничего не закрывает и не прячет.
// 2026-12-10: включённый модуль открывает функции (FuncModuleAccess). min_app_version модуля выше версии кассы — вместо «Подключить» надпись «Обновите кассу до X».
internal static class MarketplaceFuncModules
{
    private static string T(string ru, string ky, string en, string tr, string uz) => Tr.T(ru, ky, en, tr, uz);

    private sealed record Visual(string Icon, string Color, MarketplaceGroup Group, Func<string> Line);

    private static readonly Dictionary<string, Visual> Visuals = new(StringComparer.OrdinalIgnoreCase)
    {
        [FuncModuleIds.StockPro] = new("checkbox-multiple-marked-outline", "#B45309", MarketplaceGroup.Warehouse, () => T(
            "Ревизия вслепую и по частям, проверка магазина, объединение дублей", "Сокур жана жарым-жартылай ревизия, дүкөндү текшерүү, кайталангандарды бириктирүү",
            "Blind and partial stock counts, shop check, merging duplicates", "Kör ve kısmi sayım, mağaza kontrolü, yinelenenleri birleştirme", "Yashirin va qisman inventarizatsiya, do'konni tekshirish, takrorlarni birlashtirish")),
        // 2026-12-25 (сравнение с UMAG, п. 4): + массовые действия в приёмке (галочки, цена/наценка выбранным, прежняя цена, ценники выбранным)
        [FuncModuleIds.Purchasing] = new("cart-arrow-down", "#0F766E", MarketplaceGroup.Warehouse, () => T(
            "Заказы поставщикам, быстрая приёмка одной суммой, консигнация и массовая смена цен в приёмке", "Жеткирүүчүлөргө буйрутма, бир суммага тез кабыл алуу, консигнация жана кабыл алууда бааларды топтоп өзгөртүү",
            "Supplier orders, quick one-total receiving, consignment and bulk price changes in receiving", "Tedarikçi siparişleri, tek tutarla hızlı kabul, konsinye ve mal kabulünde toplu fiyat değişikliği", "Yetkazib beruvchilarga buyurtma, bitta summada tez qabul, konsignatsiya va qabulda narxlarni ommaviy o'zgartirish")),
        [FuncModuleIds.Branches] = new("lan", "#1D4ED8", MarketplaceGroup.Warehouse, () => T(
            "Перемещение товаров между филиалами и остатки по точкам", "Филиалдар ортосунда товар жылдыруу жана түйүндөр боюнча калдыктар",
            "Stock transfers between branches and stock by location", "Şubeler arası stok transferi ve noktalara göre stok", "Filiallar o'rtasida mahsulot ko'chirish va nuqtalar bo'yicha qoldiq")),
        [FuncModuleIds.LabelsScales] = new("label-outline", "#4D7C0F", MarketplaceGroup.Warehouse, () => T(
            // 2026-12-12 (решение владельца): на «Старте» одни весы бесплатны — модуль даёт несколько весов, свои шаблоны этикеток и ценников, штрихкоды
            // 2026-12-16 (решение владельца: «весы на кассу в маркетплейс»): модуль открывает и отправку товаров на весы прямо из кассы
            "Отправка товаров на весы прямо из кассы, несколько весов, свои шаблоны этикеток и ценников", "Товарларды таразага түз кассадан жөнөтүү, бир нече тараза, өз этикетка жана баа калыптары",
            "Send products to scales right from the till, several scales, your own label and price tag templates", "Ürünleri doğrudan kasadan teraziye gönderme, birden çok tartı, kendi etiket ve fiyat şablonlarınız", "Mahsulotlarni to'g'ridan-to'g'ri kassadan taroziga yuborish, bir nechta tarozi, o'z yorliq va narx shablonlaringiz")),
        [FuncModuleIds.AnalyticsPro] = new("chart-box-outline", "#6D28D9", MarketplaceGroup.Owner, () => T(
            "Расширенные отчёты, выгрузка в файл и свои отчёты", "Кеңейтилген отчёттор, файлга жүктөө жана өз отчётторуңуз",
            "Advanced reports, export to a file and your own reports", "Gelişmiş raporlar, dosyaya aktarma ve kendi raporlarınız", "Kengaytirilgan hisobotlar, faylga eksport va o'z hisobotlaringiz")),
        [FuncModuleIds.ClientsLoyalty] = new("account-heart-outline", "#BE185D", MarketplaceGroup.Sales, () => T(
            "Бонусы и акции для постоянных покупателей", "Туруктуу сатып алуучуларга бонустар жана акциялар",
            "Bonuses and promotions for regular customers", "Düzenli müşteriler için bonus ve kampanyalar", "Doimiy xaridorlar uchun bonus va aksiyalar")),
        [FuncModuleIds.DebtsPro] = new("book-account-outline", "#B91C1C", MarketplaceGroup.Sales, () => T(
            "Правка долгов и напоминания должникам", "Карыздарды оңдоо жана карызкорлорго эскертме",
            "Editing debts and reminders to debtors", "Borç düzenleme ve borçlulara hatırlatma", "Qarzlarni tahrirlash va qarzdorlarga eslatma")),
        [FuncModuleIds.StaffPay] = new("account-clock-outline", "#0369A1", MarketplaceGroup.Owner, () => T(
            "Табель смен и расчёт зарплаты сотрудников", "Сменалар табели жана кызматкерлердин айлыгын эсептөө",
            "Shift timesheet and employee salary calculation", "Vardiya puantajı ve personel maaş hesabı", "Smenalar tabeli va xodimlar ish haqi hisobi")),
        [FuncModuleIds.AiNur] = new("creation", "#4338CA", MarketplaceGroup.Owner, () => T(
            "ИИ-советник Нур: вопросы о продажах и складе обычными словами", "Нур ЖИ кеңешчиси: сатуу жана склад тууралуу жөнөкөй сөз менен суроо",
            "Nur AI advisor: ask about sales and stock in plain words", "Nur yapay zekâ danışmanı: satış ve stoku sade sözlerle sorun", "Nur SI maslahatchisi: savdo va ombor haqida oddiy so'z bilan so'rang")),
        [FuncModuleIds.OnlineStore] = new("store-outline", "#15803D", MarketplaceGroup.Sales, () => T(
            "Сайт магазина, заказы с него и Telegram-бот", "Дүкөндүн сайты, андан келген буйрутмалар жана Telegram-бот",
            "The shop website, its orders and a Telegram bot", "Mağaza sitesi, siparişleri ve Telegram botu", "Do'kon sayti, undan buyurtmalar va Telegram-bot")),
        // 2026-12-25 (сравнение с UMAG, п. 6): + запреты продажи (18+ и по часам, обход по PIN владельца)
        // 2026-12-25: + переводы денег между кассами и в сейф (признак сервера finance_transfers)
        [FuncModuleIds.KassaPlus] = new("monitor-account", "#C2410C", MarketplaceGroup.Sales, () => T(
            "Экран покупателя, телефон как сканер, проверка цены, запреты продажи (18+, по часам) и переводы денег между кассами и в сейф", "Сатып алуучунун экраны, телефон сканер катары, баасын текшерүү, сатууга тыюулар (18+, саат боюнча) жана кассалар ортосунда, сейфке акча которуу",
            "Customer display, phone as a scanner, price check, sale restrictions (18+, by hours) and money transfers between cash desks and to the safe", "Müşteri ekranı, tarayıcı olarak telefon, fiyat sorgulama, satış kısıtlamaları (18+, saate göre) ve kasalar arası ile seyfe para transferi", "Xaridor ekrani, telefon skaner sifatida, narxni tekshirish, sotuv cheklovlari (18+, soat bo'yicha) va kassalar orasida hamda seyfga pul o'tkazish")),
    };

    internal const string CardPrefix = "func:";

    internal static string IconKeyOf(string id) => Visuals.TryGetValue(id, out var v) ? v.Icon : MarketplaceModuleContent.FallbackIcon;

    internal static string? ColorOf(string id) => Visuals.TryGetValue(id, out var v) ? v.Color : null;

    internal static string? LineOf(string id) => Visuals.TryGetValue(id, out var v) ? v.Line() : null;

    internal static MarketplaceGroup? GroupOf(string cardId) =>
        cardId.StartsWith(CardPrefix, StringComparison.Ordinal) && Visuals.TryGetValue(cardId[CardPrefix.Length..], out var v) ? v.Group : null;

    private static string Day(DateTimeOffset d) => d.ToLocalTime().ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);

    // 2026-12-11 (решения владельца 11.12): на «Старте», «Мини» и «Своё» «бесплатно» с сервера (free_on_plan, default) плитка не показывает — только цену или «Платно — цена уточняется» (StartPlanPolicy).
    private static bool Free(FuncModule m) => (m.FreeOnPlan || m.Source == "default") && !StartPlanPolicy.DistrustFree(m);

    /// <summary>Модуль включён с учётом правил «Старта»: льгота «по старым условиям» там не действует (StartPlanPolicy).</summary>
    private static bool On(FuncModule m) => StartPlanPolicy.IsEnabled(m);

    /// <summary>Состояние: входит / подключён / куплен / пробный / по старым условиям / не подключён.</summary>
    internal static string StatusText(FuncModule m)
    {
        if (!On(m))
            return T("Не подключён", "Туташтырылган эмес", "Not connected", "Bağlı değil", "Ulanmagan");
        return m.Source switch
        {
            "legacy" => T("По старым условиям", "Эски шарттар боюнча", "On the old terms", "Eski koşullarla", "Eski shartlarda"),
            "trial" => m.Until is { } t
                ? T($"Проба до {Day(t)}", $"Сыноо {Day(t)} чейин", $"Trial until {Day(t)}", $"Deneme: {Day(t)} tarihine kadar", $"Sinov {Day(t)} gacha")
                : T("Пробный период", "Сыноо мөөнөтү", "Trial period", "Deneme süresi", "Sinov muddati"),
            // 2026-12-11 (ответ Умара 11.12): source "purchased" — оплаченный модуль, подключённый поддержкой; на плитке «Оплачено»
            "purchased" => m.Until is { } p
                ? T($"Оплачено до {Day(p)}", $"{Day(p)} чейин төлөнгөн", $"Paid until {Day(p)}", $"{Day(p)} tarihine kadar ödendi", $"{Day(p)} gacha to'langan")
                : T("Оплачено", "Төлөнгөн", "Paid", "Ödendi", "To'langan"),
            "default" => StartPlanPolicy.Active ? T("Подключён", "Туташтырылган", "Connected", "Bağlı", "Ulangan") : TariffGate.IncludedInPlanText, // 2026-12-11: на платных тарифах «Входит в тариф» не пишем
            _ => m.FreeOnPlan && !StartPlanPolicy.Active ? TariffGate.IncludedInPlanText : T("Подключён", "Туташтырылган", "Connected", "Bağlı", "Ulangan"),
        };
    }

    /// <summary>Пояснение под карточкой: что с оплатой. 2026-12-11: у модуля с отключённой льготой «по старым условиям» (платные тарифы) добавляется строка о том, что льгота не действует.</summary>
    internal static string Terms(FuncModule m)
    {
        var text = TermsCore(m);
        if (m.Enabled && StartPlanPolicy.IsLegacy(m) && !On(m))
            text += " " + T("Льгота «по старым условиям» на этом тарифе не действует — функция платная.", "«Эски шарттар боюнча» жеңилдиги бул тарифте иштебейт — функция акылуу.",
                "The “old terms” benefit does not apply on this plan — the feature is paid.", "«Eski koşullar» avantajı bu tarifede geçerli değil — özellik ücretlidir.", "«Eski shartlar» imtiyozi bu tarifda amal qilmaydi — funksiya pullik.");
        return text;
    }

    private static string TermsCore(FuncModule m)
    {
        var price = m.Price is { } amount ? new MarketplacePrice(amount, MarketplacePricePeriod.PerMonth).Label : null;
        if (On(m) && m.Source == "legacy")
        {
            var until = m.Until is { } l ? Day(l) : null;
            var text = until is null
                ? T("Бесплатно по старым условиям.", "Эски шарттар боюнча бекер.", "Free on the old terms.", "Eski koşullarla ücretsiz.", "Eski shartlar bo'yicha bepul.")
                : T($"Бесплатно по старым условиям до {until}.", $"Эски шарттар боюнча {until} чейин бекер.", $"Free on the old terms until {until}.", $"{until} tarihine kadar eski koşullarla ücretsiz.", $"Eski shartlar bo'yicha {until} gacha bepul.");
            return price is null ? text : text + " " + T($"Потом — {price}.", $"Андан кийин — {price}.", $"After that — {price}.", $"Sonrasında — {price}.", $"Keyin — {price}.");
        }
        if (On(m) && m.Source == "trial")
            return T("Пробный период: в абонентскую плату пока не входит.", "Сыноо мөөнөтү: азырынча абоненттик төлөмгө кирбейт.", "Trial period: not part of the subscription fee yet.",
                "Deneme süresi: henüz abonelik ücretine dahil değil.", "Sinov muddati: hozircha abonent to'loviga kirmaydi.");
        if (On(m) && m.Source == "purchased")
            return T("Куплен раньше — действует до своей даты, в абонентскую плату не входит.", "Мурда сатып алынган — өз мөөнөтүнө чейин иштейт, абоненттик төлөмгө кирбейт.",
                "Bought earlier — valid until its date, not part of the subscription fee.", "Daha önce satın alındı — kendi tarihine kadar geçerli, abonelik ücretine dahil değil.", "Avval sotib olingan — o'z muddatigacha amal qiladi, abonent to'loviga kirmaydi.");
        if (Free(m))
            return MarketplaceModules.PlanTerms();
        if (price is null)
            return T("Цену задаёт сервер — она ещё не получена.", "Бааны сервер коёт — ал азырынча алына элек.", "The price is set by the server — it has not been received yet.",
                "Fiyatı sunucu belirler — henüz alınmadı.", "Narxni server belgilaydi — hali olinmagan.");
        if (m.PaymentRequired)
            return PayFirstTerms(price);
        return T($"{price}, цена с сервера. Входит в абонентскую плату после подключения.", $"{price}, баа серверден. Туташтырылгандан кийин абоненттик төлөмгө кирет.",
            $"{price}, the price comes from the server. Added to the subscription fee once connected.", $"{price}, fiyat sunucudan gelir. Bağlandıktan sonra abonelik ücretine eklenir.", $"{price}, narx serverdan. Ulangach abonent to'loviga qo'shiladi.");
    }

    /// <summary>2026-12-11: старые карточки (Табель, Аналитика склада, Ценники и этикетки) убраны — у включённого модуля, который их заменил, кнопка «Открыть» ведёт туда же (MarketplaceView.OpenFeature).</summary>
    private static readonly Dictionary<string, string> OpenTargets = new(StringComparer.OrdinalIgnoreCase)
    {
        [FuncModuleIds.StaffPay] = "open:timesheet",
        [FuncModuleIds.AnalyticsPro] = "open:analytics",
        [FuncModuleIds.LabelsScales] = "open:labeleditor",
    };

    internal static string OpenLabel => T("Открыть", "Ачуу", "Open", "Aç", "Ochish");

    internal static string ConnectLabel => T("Подключить", "Туташтыруу", "Connect", "Bağla", "Ulash");

    internal static string DisconnectLabel => T("Отключить", "Өчүрүү", "Disconnect", "Bağlantıyı kes", "Uzish");

    // 2026-12-11 (ответ Умара 11.12, «Старт»): модуль с payment_required подключается только после оплаты — кнопка «Оплатить и подключить», на плитке пометка у цены.
    internal static string PayAndConnectLabel => T("Оплатить и подключить", "Төлөп туташтыруу", "Pay and connect", "Öde ve bağla", "To'lab ulash");

    internal static string PayConfirmTitle => T("Оплатить и подключить модуль?", "Модулду төлөп туташтырасызбы?", "Pay and connect the module?", "Modül ödenip bağlansın mı?", "Modul to'lab ulansinmi?");

    internal static string PaymentBeforeText => T("Оплата перед подключением", "Туташтыруудан мурун төлөнөт", "Payment before connecting", "Bağlamadan önce ödeme", "Ulashdan oldin to'lov");

    /// <summary>2026-12-12: условия цены у модуля с payment_required (общие для модулей-функций и модулей сфер).</summary>
    internal static string PayFirstTerms(string price) =>
        T($"{price}, цена с сервера. Оплата перед подключением: после оплаты модуль включает NurCRM.", $"{price}, баа серверден. Туташтыруудан мурун төлөнөт: төлөмдөн кийин модулду NurCRM күйгүзөт.",
            $"{price}, the price comes from the server. Payment before connecting: NurCRM turns the module on after payment.", $"{price}, fiyat sunucudan gelir. Bağlamadan önce ödeme: ödemeden sonra modülü NurCRM açar.",
            $"{price}, narx serverdan. Ulashdan oldin to'lov: to'lovdan keyin modulni NurCRM yoqadi.");

    /// <summary>Надпись главной кнопки: «Оплатить и подключить» для модуля с payment_required, иначе «Подключить».</summary>
    internal static string ConnectLabelOf(FuncModule m) => m.PaymentRequired ? PayAndConnectLabel : ConnectLabel;

    private static string PricePerMonth(decimal amount, string? currency) => new MarketplacePrice(amount, MarketplacePricePeriod.PerMonth, null, string.IsNullOrWhiteSpace(currency) ? "сом" : currency).Label;

    /// <summary>Окно после 402 payment_required: «Модуль „X“ подключается после оплаты: N сом/мес. Как оплатить: …». Сумма и валюта — только из ответа сервера (нет суммы — без неё);
    /// срок подключения не обещаем — его у сервера нет. Способа онлайн-оплаты в кассе нет — оплата через поддержку NurCRM, после неё модуль включает поддержка.</summary>
    internal static string PaymentRequiredText(string moduleName, ModuleChangeResult r)
    {
        var amount = r.Payment?.Amount is { } a ? PricePerMonth(a, r.Payment.Currency) : null;
        var phone = MarketSphereLock.SupportPhone;
        var head = amount is null
            ? T($"Модуль «{moduleName}» подключается после оплаты.", $"«{moduleName}» модулу төлөмдөн кийин туташтырылат.", $"The “{moduleName}” module is connected after payment.",
                $"«{moduleName}» modülü ödemeden sonra bağlanır.", $"«{moduleName}» moduli to'lovdan keyin ulanadi.")
            : T($"Модуль «{moduleName}» подключается после оплаты: {amount}.", $"«{moduleName}» модулу төлөмдөн кийин туташтырылат: {amount}.", $"The “{moduleName}” module is connected after payment: {amount}.",
                $"«{moduleName}» modülü ödemeden sonra bağlanır: {amount}.", $"«{moduleName}» moduli to'lovdan keyin ulanadi: {amount}.");
        var how = T($"Как оплатить: нажмите «Написать в поддержку» или напишите в WhatsApp {phone}. После оплаты модуль включит NurCRM.",
            $"Кантип төлөө: «Колдоого жазуу» баскычын басыңыз же WhatsApp {phone} номерине жазыңыз. Төлөмдөн кийин модулду NurCRM күйгүзөт.",
            $"How to pay: press “Contact support” or write on WhatsApp {phone}. After payment NurCRM turns the module on.",
            $"Nasıl ödenir: «Destek ile iletişim» düğmesine basın veya WhatsApp {phone} numarasına yazın. Ödemeden sonra modülü NurCRM açar.",
            $"Qanday to'lash: «Yordamga yozish» tugmasini bosing yoki WhatsApp {phone} raqamiga yozing. To'lovdan keyin modulni NurCRM yoqadi.");
        // 2026-12-11 (живая проверка): detail сервера повторял наш же текст третьим абзацем — в окно не добавляем, только в журнал.
        if (!string.IsNullOrWhiteSpace(r.Detail))
            PosLogger.Log($"Маркетплейс: 402 по модулю «{moduleName}»: {r.Detail}", "INFO");
        return head + "\n\n" + how;
    }

    /// <summary>2026-12-13 (оплата модулей по QR): при отключении платного модуля — деньги за оплаченный срок не возвращаются, модуль работает до конца срока (дата — если сервер её прислал; что именно доступно после отключения, решает сервер).
    /// Модуль без цены или входящий в тариф — пустая строка.</summary>
    internal static string DisconnectPaidNote(FuncModule m)
    {
        if (m.FreeOnPlan || m.Price is null)
            return "";
        var until = m.Until is { } u && u > DateTimeOffset.Now ? Day(u) : null;
        return "\n\n" + (until is null
            ? T("Деньги за оплаченный срок не возвращаются. Модуль работает до конца оплаченного срока.", "Төлөнгөн мөөнөт үчүн акча кайтарылбайт. Модуль төлөнгөн мөөнөттүн аягына чейин иштейт.",
                "Money for the paid term is not refunded. The module works until the end of the paid term.", "Ödenen süre için para iade edilmez. Modül ödenen sürenin sonuna kadar çalışır.", "To'langan muddat uchun pul qaytarilmaydi. Modul to'langan muddat oxirigacha ishlaydi.")
            : T($"Деньги за оплаченный срок не возвращаются. Модуль работает до конца оплаченного срока — до {until}.", $"Төлөнгөн мөөнөт үчүн акча кайтарылбайт. Модуль төлөнгөн мөөнөттүн аягына чейин — {until} чейин иштейт.",
                $"Money for the paid term is not refunded. The module works until the end of the paid term — until {until}.", $"Ödenen süre için para iade edilmez. Modül ödenen sürenin sonuna kadar — {until} tarihine kadar çalışır.", $"To'langan muddat uchun pul qaytarilmaydi. Modul to'langan muddat oxirigacha — {until} gacha ishlaydi."));
    }

    /// <summary>Подключить можно: выключен, версия кассы не ниже min_app_version модуля и сервер прислал цену (или модуль входит в тариф).</summary>
    internal static bool CanConnect(FuncModule m) => !On(m) && m.MeetsMinAppVersion() && (Free(m) || m.Price is not null);

    /// <summary>2026-12-10: модуль требует версию кассы новее этой. 2026-12-11: надпись «Нужно обновить кассу до X» (по просьбе владельца).</summary>
    internal static string UpdateText(FuncModule m) => T($"Нужно обновить кассу до {m.MinAppVersion}", $"Кассаны {m.MinAppVersion} версиясына чейин жаңыртуу керек", $"The till must be updated to {m.MinAppVersion}",
        $"Kasanın {m.MinAppVersion} sürümüne güncellenmesi gerekir", $"Kassani {m.MinAppVersion} versiyasigacha yangilash kerak");

    /// <summary>Текст окна подтверждения: название и цена в месяц.</summary>
    internal static string ConfirmText(FuncModule m) => m.PaymentRequired && !Free(m) && m.Price is { } payable
        // 2026-12-11: подключение только после оплаты — сумма с сервера, срок включения не обещаем
        ? PayConfirmText(m.Name, payable)
        : Free(m) || m.Price is not { } amount
        ? T($"Модуль «{m.Name}».\nВходит в ваш тариф — доплаты нет.", $"«{m.Name}» модулу.\nСиздин тарифке кирет — кошумча төлөм жок.", $"The “{m.Name}” module.\nIncluded in your plan — no extra charge.",
            $"«{m.Name}» modülü.\nTarifinize dahil — ek ücret yok.", $"«{m.Name}» moduli.\nTarifingizga kiradi — qo'shimcha to'lov yo'q.")
        : T($"Модуль «{m.Name}» — {Money(amount)} в месяц.\nСумма добавится к абонентской плате.", $"«{m.Name}» модулу — айына {Money(amount)}.\nСумма абоненттик төлөмгө кошулат.",
            $"The “{m.Name}” module — {Money(amount)} per month.\nThe amount is added to the subscription fee.", $"«{m.Name}» modülü — aylık {Money(amount)}.\nTutar abonelik ücretine eklenir.",
            $"«{m.Name}» moduli — oyiga {Money(amount)}.\nSumma abonent to'loviga qo'shiladi.");

    /// <summary>2026-12-12: подтверждение «Оплатить и подключить» (общее для модулей-функций и модулей сфер): название и сумма с сервера; суммы нет — без неё.</summary>
    internal static string PayConfirmText(string name, decimal? amount) => amount is { } payable
        ? T($"Модуль «{name}» — {Money(payable)} в месяц.\nМодуль подключается после оплаты: оплата — через поддержку NurCRM, после оплаты модуль включит NurCRM.",
            $"«{name}» модулу — айына {Money(payable)}.\nМодул төлөмдөн кийин туташтырылат: төлөм — NurCRM колдоо кызматы аркылуу, төлөгөндөн кийин модулду NurCRM күйгүзөт.",
            $"The “{name}” module — {Money(payable)} per month.\nThe module is connected after payment: pay through NurCRM support, after payment NurCRM turns the module on.",
            $"«{name}» modülü — aylık {Money(payable)}.\nModül ödemeden sonra bağlanır: ödeme NurCRM desteği üzerinden yapılır, ödemeden sonra modülü NurCRM açar.",
            $"«{name}» moduli — oyiga {Money(payable)}.\nModul to'lovdan keyin ulanadi: to'lov NurCRM yordami orqali, to'lovdan keyin modulni NurCRM yoqadi.")
        : T($"Модуль «{name}».\nМодуль подключается после оплаты: оплата — через поддержку NurCRM, после оплаты модуль включит NurCRM.",
            $"«{name}» модулу.\nМодул төлөмдөн кийин туташтырылат: төлөм — NurCRM колдоо кызматы аркылуу, төлөгөндөн кийин модулду NurCRM күйгүзөт.",
            $"The “{name}” module.\nThe module is connected after payment: pay through NurCRM support, after payment NurCRM turns the module on.",
            $"«{name}» modülü.\nModül ödemeden sonra bağlanır: ödeme NurCRM desteği üzerinden yapılır, ödemeden sonra modülü NurCRM açar.",
            $"«{name}» moduli.\nModul to'lovdan keyin ulanadi: to'lov NurCRM yordami orqali, to'lovdan keyin modulni NurCRM yoqadi.");

    private static string Money(decimal amount) => new MarketplacePrice(amount).Label;

    /// <summary>Карточки модулей-функций — только когда сервер их прислал.</summary>
    internal static void Append(IList<MarketplaceItem> items, Action<string> run, string version)
    {
        if (FuncModules.Snapshot is not { } snap)
            return;
        foreach (var m in snap.Items.Where(m => FuncModuleIds.IsFunc(m.Id)))
        {
            var visual = Visuals[m.Id];
            var line = visual.Line();
            var rights = m.Permissions.Select(code => FuncRights.Find(code)?.Name).OfType<string>().ToList();
            var features = new List<string>();
            if (rights.Count > 0)
                features.Add(T($"Права сотрудников: {string.Join(", ", rights)}", $"Кызматкерлердин укуктары: {string.Join(", ", rights)}", $"Employee permissions: {string.Join(", ", rights)}",
                    $"Personel yetkileri: {string.Join(", ", rights)}", $"Xodim huquqlari: {string.Join(", ", rights)}"));
            var trialDays = PublicModules.TrialDaysOf(m.Id);
            var secondary = new List<MarketplaceAction>();
            var needsUpdate = !m.MeetsMinAppVersion();
            if (!On(m) && !Free(m) && trialDays > 0 && !needsUpdate && !CompanyModules.IsTrialUsed(m.Id) && !m.TrialUsed && !m.InTrial()) // 2026-12-11: trial_used с сервера — пробного больше нет
                secondary.Add(MarketplaceModules.TrialAction(m.Id, trialDays, run));
            if (On(m) && m.Source == "added" && !m.FreeOnPlan) // отключается только то, что владелец сам подключил; входящее, купленное и «старые условия» не трогаем
                secondary.Add(new MarketplaceAction(DisconnectLabel, () => run("func-off:" + m.Id), OwnerOnly: true));
            items.Add(new MarketplaceItem
            {
                Id = CardPrefix + m.Id,
                IsModule = true,
                Kind = MarketplaceKind.Feature,
                Title = m.Name,
                IconKey = visual.Icon,
                IconGlyph = "➕",
                IconColor = visual.Color,
                Tagline = line,
                Line = line,
                ShortDescription = m.Description ?? line,
                LongDescription = m.Description ?? line,
                Price = Free(m) || m.Price is not { } amount ? null : new MarketplacePrice(amount, MarketplacePricePeriod.PerMonth),
                Status = On(m) ? MarketplaceStatus.Installed : MarketplaceStatus.Available,
                StatusText = needsUpdate ? UpdateText(m) : m.TrialText() is { } trialText ? trialText /* 2026-12-11: «Пробный период до DD.MM» (trial_until сервера) */ : !On(m) && m.PaymentRequired && !Free(m)
                    ? (TariffGate.PaidOnlyIfBought ? MarketplaceStartPlan.PlanPaidLabel(m.Price) + " · " : "") + PaymentBeforeText /* 2026-12-11: пометка рядом с ценой */ : !On(m) && Free(m) ? TariffGate.IncludedInPlanText : !On(m) && TariffGate.PaidOnlyIfBought ? MarketplaceStartPlan.PlanPaidLabel(m.Price) : StatusText(m), // 2026-12-11: на «Своё» — «+N сом/мес к абонплате» // 2026-12-11: на платных тарифах — «+N сом/мес» или «Платно — цена уточняется»
                Version = m.MinAppVersion ?? "", // 2026-12-11: не «версия 1.18.6» кассы, а минимальная версия кассы модуля (если сервер задал)
                VersionIsMinimum = true,
                Tags = [T("Модуль", "Модуль", "Module", "Modül", "Modul")],
                Features = features,
                Requirements = [T("Подключает владелец или администратор компании", "Компаниянын ээси же администратору туташтырат", "Connected by the company owner or an administrator", "Şirket sahibi veya yönetici bağlar", "Kompaniya egasi yoki administrator ulaydi")],
                Note = needsUpdate ? UpdateText(m) : Terms(m),
                PriceTerms = needsUpdate ? UpdateText(m) : Terms(m),
                Primary = CanConnect(m) ? new MarketplaceAction(ConnectLabelOf(m), () => run("func-on:" + m.Id), OwnerOnly: true)
                    : On(m) && OpenTargets.TryGetValue(m.Id, out var target) ? new MarketplaceAction(OpenLabel, () => run(target)) : null,
                Secondary = secondary,
            });
        }
    }
}
