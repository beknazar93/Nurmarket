using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Services;

// 2026-12-07: карточки 11 платных модулей-функций сервера (GET users/func-modules/) на общей витрине кассы и программы владельца.
// Название, описание и цена — с сервера; значок, цвет и короткая фраза — наши. Ответа сервера нет (старый сервер, нет связи) — карточек нет.
// По этим модулям касса ничего не закрывает и не прячет.
internal static class MarketplaceFuncModules
{
    private static string T(string ru, string ky, string en, string tr, string uz) => Tr.T(ru, ky, en, tr, uz);

    private sealed record Visual(string Icon, string Color, MarketplaceGroup Group, Func<string> Line);

    private static readonly Dictionary<string, Visual> Visuals = new(StringComparer.OrdinalIgnoreCase)
    {
        [FuncModuleIds.StockPro] = new("checkbox-multiple-marked-outline", "#B45309", MarketplaceGroup.Warehouse, () => T(
            "Ревизия вслепую и по частям, проверка магазина, объединение дублей", "Сокур жана жарым-жартылай ревизия, дүкөндү текшерүү, кайталангандарды бириктирүү",
            "Blind and partial stock counts, shop check, merging duplicates", "Kör ve kısmi sayım, mağaza kontrolü, yinelenenleri birleştirme", "Yashirin va qisman inventarizatsiya, do'konni tekshirish, takrorlarni birlashtirish")),
        [FuncModuleIds.Purchasing] = new("cart-arrow-down", "#0F766E", MarketplaceGroup.Warehouse, () => T(
            "Заказы поставщикам, быстрая приёмка одной суммой и консигнация", "Жеткирүүчүлөргө буйрутма, бир суммага тез кабыл алуу жана консигнация",
            "Supplier orders, quick one-total receiving and consignment", "Tedarikçi siparişleri, tek tutarla hızlı kabul ve konsinye", "Yetkazib beruvchilarga buyurtma, bitta summada tez qabul va konsignatsiya")),
        [FuncModuleIds.Branches] = new("lan", "#1D4ED8", MarketplaceGroup.Warehouse, () => T(
            "Перемещение товаров между филиалами и остатки по точкам", "Филиалдар ортосунда товар жылдыруу жана түйүндөр боюнча калдыктар",
            "Stock transfers between branches and stock by location", "Şubeler arası stok transferi ve noktalara göre stok", "Filiallar o'rtasida tovar ko'chirish va nuqtalar bo'yicha qoldiq")),
        [FuncModuleIds.LabelsScales] = new("label-outline", "#4D7C0F", MarketplaceGroup.Warehouse, () => T(
            "Свои шаблоны этикеток и ценников, штрихкоды и весы", "Өз этикетка жана баа калыптары, штрихкод жана тараза",
            "Your own label and price tag templates, barcodes and scales", "Kendi etiket şablonlarınız, barkodlar ve tartı", "O'z yorliq shablonlaringiz, shtrix-kod va tarozi")),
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
        [FuncModuleIds.KassaPlus] = new("monitor-account", "#C2410C", MarketplaceGroup.Sales, () => T(
            "Экран покупателя, телефон как сканер и проверка цены", "Сатып алуучунун экраны, телефон сканер катары жана баасын текшерүү",
            "Customer display, phone as a scanner and price check", "Müşteri ekranı, tarayıcı olarak telefon ve fiyat sorgulama", "Xaridor ekrani, telefon skaner sifatida va narxni tekshirish")),
    };

    internal const string CardPrefix = "func:";

    internal static string IconKeyOf(string id) => Visuals.TryGetValue(id, out var v) ? v.Icon : MarketplaceModuleContent.FallbackIcon;

    internal static string? ColorOf(string id) => Visuals.TryGetValue(id, out var v) ? v.Color : null;

    internal static string? LineOf(string id) => Visuals.TryGetValue(id, out var v) ? v.Line() : null;

    internal static MarketplaceGroup? GroupOf(string cardId) =>
        cardId.StartsWith(CardPrefix, StringComparison.Ordinal) && Visuals.TryGetValue(cardId[CardPrefix.Length..], out var v) ? v.Group : null;

    private static string Day(DateTimeOffset d) => d.ToLocalTime().ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);

    private static bool Free(FuncModule m) => m.FreeOnPlan || m.Source == "default";

    /// <summary>Состояние: входит / подключён / куплен / пробный / по старым условиям / не подключён.</summary>
    internal static string StatusText(FuncModule m)
    {
        if (!m.Enabled)
            return T("Не подключён", "Туташтырылган эмес", "Not connected", "Bağlı değil", "Ulanmagan");
        return m.Source switch
        {
            "legacy" => T("По старым условиям", "Эски шарттар боюнча", "On the old terms", "Eski koşullarla", "Eski shartlarda"),
            "trial" => m.Until is { } t
                ? T($"Проба до {Day(t)}", $"Сыноо {Day(t)} чейин", $"Trial until {Day(t)}", $"Deneme: {Day(t)} tarihine kadar", $"Sinov {Day(t)} gacha")
                : T("Пробный период", "Сыноо мөөнөтү", "Trial period", "Deneme süresi", "Sinov muddati"),
            "purchased" => m.Until is { } p
                ? T($"Куплен до {Day(p)}", $"{Day(p)} чейин сатып алынган", $"Bought until {Day(p)}", $"{Day(p)} tarihine kadar satın alındı", $"{Day(p)} gacha sotib olingan")
                : T("Куплен", "Сатып алынган", "Bought", "Satın alındı", "Sotib olingan"),
            "default" => TariffGate.IncludedInPlanText,
            _ => m.FreeOnPlan ? TariffGate.IncludedInPlanText : T("Подключён", "Туташтырылган", "Connected", "Bağlı", "Ulangan"),
        };
    }

    /// <summary>Пояснение под карточкой: что с оплатой.</summary>
    internal static string Terms(FuncModule m)
    {
        var price = m.Price is { } amount ? new MarketplacePrice(amount, MarketplacePricePeriod.PerMonth).Label : null;
        if (m.Enabled && m.Source == "legacy")
        {
            var until = m.Until is { } l ? Day(l) : null;
            var text = until is null
                ? T("Бесплатно по старым условиям.", "Эски шарттар боюнча бекер.", "Free on the old terms.", "Eski koşullarla ücretsiz.", "Eski shartlar bo'yicha bepul.")
                : T($"Бесплатно по старым условиям до {until}.", $"Эски шарттар боюнча {until} чейин бекер.", $"Free on the old terms until {until}.", $"{until} tarihine kadar eski koşullarla ücretsiz.", $"Eski shartlar bo'yicha {until} gacha bepul.");
            return price is null ? text : text + " " + T($"Потом — {price}.", $"Андан кийин — {price}.", $"After that — {price}.", $"Sonrasında — {price}.", $"Keyin — {price}.");
        }
        if (m.Enabled && m.Source == "trial")
            return T("Пробный период: в абонентскую плату пока не входит.", "Сыноо мөөнөтү: азырынча абоненттик төлөмгө кирбейт.", "Trial period: not part of the subscription fee yet.",
                "Deneme süresi: henüz abonelik ücretine dahil değil.", "Sinov muddati: hozircha abonent to'loviga kirmaydi.");
        if (m.Enabled && m.Source == "purchased")
            return T("Куплен раньше — действует до своей даты, в абонентскую плату не входит.", "Мурда сатып алынган — өз мөөнөтүнө чейин иштейт, абоненттик төлөмгө кирбейт.",
                "Bought earlier — valid until its date, not part of the subscription fee.", "Daha önce satın alındı — kendi tarihine kadar geçerli, abonelik ücretine dahil değil.", "Avval sotib olingan — o'z muddatigacha amal qiladi, abonent to'loviga kirmaydi.");
        if (Free(m))
            return MarketplaceModules.PlanTerms();
        if (price is null)
            return T("Цену задаёт сервер — она ещё не получена.", "Бааны сервер коёт — ал азырынча алына элек.", "The price is set by the server — it has not been received yet.",
                "Fiyatı sunucu belirler — henüz alınmadı.", "Narxni server belgilaydi — hali olinmagan.");
        return T($"{price}, цена с сервера. Входит в абонентскую плату после подключения.", $"{price}, баа серверден. Туташтырылгандан кийин абоненттик төлөмгө кирет.",
            $"{price}, the price comes from the server. Added to the subscription fee once connected.", $"{price}, fiyat sunucudan gelir. Bağlandıktan sonra abonelik ücretine eklenir.", $"{price}, narx serverdan. Ulangach abonent to'loviga qo'shiladi.");
    }

    internal static string ConnectLabel => T("Подключить", "Туташтыруу", "Connect", "Bağla", "Ulash");

    internal static string DisconnectLabel => T("Отключить", "Өчүрүү", "Disconnect", "Bağlantıyı kes", "Uzish");

    /// <summary>Подключить можно: выключен и сервер прислал цену (или модуль входит в тариф).</summary>
    internal static bool CanConnect(FuncModule m) => !m.Enabled && (Free(m) || m.Price is not null);

    /// <summary>Текст окна подтверждения: название и цена в месяц.</summary>
    internal static string ConfirmText(FuncModule m) => Free(m) || m.Price is not { } amount
        ? T($"Модуль «{m.Name}».\nВходит в ваш тариф — доплаты нет.", $"«{m.Name}» модулу.\nСиздин тарифке кирет — кошумча төлөм жок.", $"The “{m.Name}” module.\nIncluded in your plan — no extra charge.",
            $"«{m.Name}» modülü.\nTarifinize dahil — ek ücret yok.", $"«{m.Name}» moduli.\nTarifingizga kiradi — qo'shimcha to'lov yo'q.")
        : T($"Модуль «{m.Name}» — {Money(amount)} в месяц.\nСумма добавится к абонентской плате.", $"«{m.Name}» модулу — айына {Money(amount)}.\nСумма абоненттик төлөмгө кошулат.",
            $"The “{m.Name}” module — {Money(amount)} per month.\nThe amount is added to the subscription fee.", $"«{m.Name}» modülü — aylık {Money(amount)}.\nTutar abonelik ücretine eklenir.",
            $"«{m.Name}» moduli — oyiga {Money(amount)}.\nSumma abonent to'loviga qo'shiladi.");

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
            if (!m.Enabled && !Free(m) && trialDays > 0 && !CompanyModules.IsTrialUsed(m.Id))
                secondary.Add(MarketplaceModules.TrialAction(m.Id, trialDays, run));
            if (m.Enabled && m.Source == "added" && !m.FreeOnPlan) // отключается только то, что владелец сам подключил; входящее, купленное и «старые условия» не трогаем
                secondary.Add(new MarketplaceAction(DisconnectLabel, () => run("func-off:" + m.Id)));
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
                Status = m.Enabled ? MarketplaceStatus.Installed : MarketplaceStatus.Available,
                StatusText = !m.Enabled && Free(m) ? TariffGate.IncludedInPlanText : StatusText(m),
                Version = version,
                Tags = [T("Модуль", "Модуль", "Module", "Modül", "Modul")],
                Features = features,
                Requirements = [T("Подключает владелец или администратор компании", "Компаниянын ээси же администратору туташтырат", "Connected by the company owner or an administrator", "Şirket sahibi veya yönetici bağlar", "Kompaniya egasi yoki administrator ulaydi")],
                Note = Terms(m),
                PriceTerms = Terms(m),
                Primary = CanConnect(m) ? new MarketplaceAction(ConnectLabel, () => run("func-on:" + m.Id)) : null,
                Secondary = secondary,
            });
        }
    }
}
