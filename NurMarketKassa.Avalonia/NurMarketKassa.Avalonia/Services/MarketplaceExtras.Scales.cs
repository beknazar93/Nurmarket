namespace NurMarketKassa.AvaloniaHost.Services;

// 2026-12-01 (1.18.0): дополнения страницы «Весы» (см. MarketplaceExtras.cs). Отправка цен и PLU на весы — ТОЛЬКО в программе владельца (с кассы её убрали): старые кадры и GIF от 24.10
// показывали отправку с кассы — заменены 7 кадрами настоящих окон программы владельца (MarketplaceShots.ScalesTests.cs), ReplaceOldMedia убирает старый GIF.
// Факты — по коду: автоотправка уходит после паузы 90 с, но не позже 3 минут с первой правки (ScaleAutoSend.cs); «Входит в тариф» — «Стандарт», на «Старте», «Мини» и «Своё» — дополнение,
// кто уже пользовался весами, получает 30 дней (TariffGate.ScalesGraceDays); взвешивание на кассе и «Штрих-код: вес / сумма» бесплатны.
public static partial class MarketplaceExtras
{
    private static MarketplaceExtra Scales() => new()
    {
        // 2026-12-04 (этап 4): где весы есть и в кассе, страница не говорит «только в программе владельца» — и тем, кто в кассе ещё только покупает (TariffGate.ScalesTextsNameKassa).
        Tagline = NurMarketKassa.Services.TariffGate.ScalesTextsNameKassa
            ? T("Цены — сразу на весы с этикетками, из кассы или программы владельца", "Баалар — кассадан же ээсинин программасынан дароо этикеткалуу таразага",
                "Prices straight to label scales, from the till or the owner's program", "Fiyatlar kasadan veya sahip programından doğrudan etiketli teraziye", "Narxlar kassadan yoki egasi dasturidan to'g'ridan-to'g'ri yorliqli taroziga")
            : T("Цены из программы владельца — сразу на весы с этикетками", "Ээсинин программасындагы баалар — дароо этикеткалуу таразага",
                "Prices from the owner's program — straight to label scales", "Sahip programındaki fiyatlar — doğrudan etiketli teraziye", "Egasi dasturidagi narxlar — to'g'ridan-to'g'ri yorliqli taroziga"),
        Facts =
        [
            T("Штрих · Rongta · TM-30F", "Штрих · Rongta · TM-30F", "Shtrikh · Rongta · TM-30F", "Shtrikh · Rongta · TM-30F", "Shtrix · Rongta · TM-30F"),
            T("Цены на весы сами (до 3 мин)", "Баа таразага өзү кетет (3 мүн. чейин)", "Prices sent automatically, ≤ 3 min", "Fiyat kendiliğinden gider (≤ 3 dk)", "Narx o'zi ketadi (3 daqiqagacha)"),
            T("Входит в «Стандарт»", "«Стандарт» тарифине кирет", "Included in “Standard”", "«Standart» tarifine dahil", "«Standart» tarifiga kiradi"),
        ],
        AutoNote = NurMarketKassa.Services.TariffGate.ScalesTextsNameKassa
            ? T("Цены уходят на весы из кассы или программы владельца. Включите автоотправку в одной из них — поменяли цену, и весы обновятся сами не позже чем через 3 минуты (пока программа открыта). Взвешивание на кассе бесплатно.",
                "Баа таразага кассадан же ээсинин программасынан кетет. Автожөнөтүүнү алардын биринде күйгүзүңүз — баа өзгөрсө, тараза өзү жаңыланат, көп дегенде 3 мүнөттө (программа ачык турганда). Кассада тартуу акысыз.",
                "Prices go to the scales from the till or the owner's program. Turn auto-send on in one of them: change a price and the scale updates itself within 3 minutes (while the program is open). Weighing at the till is free.",
                "Fiyatlar teraziye kasadan veya sahip programından gider. Otomatik gönderimi bunlardan birinde açın: fiyatı değiştirirsiniz, terazi en geç 3 dakikada kendiliğinden güncellenir (program açıkken). Kasada tartım ücretsizdir.",
                "Narxlar taroziga kassadan yoki egasi dasturidan ketadi. Avtoyuborishni ulardan birida yoqing — narx o'zgarsa, tarozi o'zi yangilanadi, ko'pi bilan 3 daqiqada (dastur ochiq turganda). Kassada tortish bepul.")
            : T("Цены уходят на весы из программы владельца. Включите автоотправку — поменяли цену, и весы обновятся сами не позже чем через 3 минуты (пока программа открыта). Взвешивание на кассе бесплатно.",
            "Баа ээсинин программасынан таразага кетет. Автожөнөтүүнү күйгүзүңүз — баа өзгөрсө, тараза өзү жаңыланат, көп дегенде 3 мүнөттө (программа ачык турганда). Кассада тартуу акысыз.",
            "Prices go to the scales from the owner's program. Turn on auto-send: change a price and the scale updates itself within 3 minutes (while the program is open). Weighing at the till is free.",
            "Fiyatlar sahip programından teraziye gider. Otomatik gönderimi açın: fiyatı değiştirirsiniz, terazi en geç 3 dakikada kendiliğinden güncellenir (program açıkken). Kasada tartım ücretsizdir.",
            "Narxlar egasi dasturidan taroziga ketadi. Avtoyuborishni yoqing — narx o'zgarsa, tarozi o'zi yangilanadi, ko'pi bilan 3 daqiqada (dastur ochiq turganda). Kassada tortish bepul."),
        Requirements =
        [
            NurMarketKassa.Services.TariffGate.ScalesTextsNameKassa
                ? T("Весы с печатью этикеток (Штрих, Rongta, TM-30F) в одной сети с компьютером, с которого отправляете",
                    "Этикетка басма тараза (Штрих, Rongta, TM-30F) жөнөтө турган компьютер менен бир тармакта",
                    "A label-printing scale (Shtrikh, Rongta, TM-30F) on the same network as the sending computer",
                    "Etiket basan terazi (Shtrikh, Rongta, TM-30F) gönderim yapan bilgisayarla aynı ağda",
                    "Yorliq bosadigan tarozi (Shtrix, Rongta, TM-30F) yuboradigan kompyuter bilan bir tarmoqda")
                : T("Весы с печатью этикеток (Штрих, Rongta, TM-30F) в одной сети с компьютером владельца",
                    "Этикетка басма тараза (Штрих, Rongta, TM-30F) ээсинин компьютери менен бир тармакта",
                    "A label-printing scale (Shtrikh, Rongta, TM-30F) on the same network as the owner's computer",
                    "Etiket basan terazi (Shtrikh, Rongta, TM-30F) sahibin bilgisayarıyla aynı ağda",
                    "Yorliq bosadigan tarozi (Shtrix, Rongta, TM-30F) egasi kompyuteri bilan bir tarmoqda"),
            NurMarketKassa.Services.TariffGate.ScalesTextsNameKassa
                ? T("Настройки и отправка цен — в кассе (Настройки → Весы) или в программе владельца",
                    "Жөндөө жана баа жөнөтүү — кассада (Жөндөөлөр → Тараза) же ээсинин программасында",
                    "Setup and price sending are in the till (Settings → Scales) or in the owner's program",
                    "Ayarlar ve fiyat gönderimi kasada (Ayarlar → Tartılar) veya sahip programında",
                    "Sozlash va narx yuborish kassada (Sozlamalar → Tarozilar) yoki egasi dasturida")
                : T("Программа владельца: настройки и отправка цен — только в ней, в кассе их нет",
                    "Ээсинин программасы: жөндөө жана баа жөнөтүү ошол жерде гана, кассада жок",
                    "The owner's program: setup and price sending are only there, not in the till",
                    "Sahip programı: ayarlar ve fiyat gönderimi yalnızca orada, kasada yok",
                    "Egasi dasturi: sozlash va narx yuborish faqat shu yerda, kassada yo'q"),
            T("Тариф «Стандарт» — входит; на «Старте», «Мини» и «Своё» — отдельное дополнение",
                "«Стандарт» тарифине кирет; «Старт», «Мини», «Өзүмдүкү» тарифтеринде — өзүнчө кошумча",
                "The “Standard” plan includes it; on “Start”, “Mini” and “Custom” it is a separate add-on",
                "«Standart» tarifesine dahildir; «Start», «Mini» ve «Özel»'de ayrı bir ek",
                "«Standart» tarifiga kiradi; «Start», «Mini», «O'zimniki» tariflarida — alohida qo'shimcha"),
            T("Кто уже пользовался весами, получает 30 дней без оплаты — успеть подключить",
                "Таразаны мурун колдонгондор 30 күн акысыз пайдаланат — туташтырууга үлгүрүү үчүн",
                "If you already used the scales, you get 30 days free — time to connect the add-on",
                "Tartıyı daha önce kullananlar 30 gün ücretsiz yararlanır — eki bağlamak için süre",
                "Tarozidan avval foydalanganlarga 30 kun to'lovsiz beriladi — ulashga ulgurish uchun"),
            T("У весового товара есть PLU и цена больше нуля — проверка перед отправкой покажет ошибки",
                "Салмактуу товарда PLU жана нөлдөн чоң баа бар — жөнөтүүдөн мурунку текшерүү каталарды көрсөтөт",
                "A weighed product has a PLU and a price above zero — the pre-send check lists the errors",
                "Tartılı üründe PLU ve sıfırdan büyük fiyat var — göndermeden önceki kontrol hataları gösterir",
                "Vaznli mahsulotda PLU va noldan katta narx bor — yuborishdan oldingi tekshiruv xatolarni ko'rsatadi"),
        ],
        Related = ["module:scales_labels", "module:plu_catalog", "module:fractional_qty"], // 2026-12-19: «Мясо: выход и учёт туш» убрано из Маркетплейса
        Inside =
        [
            T("Список весов магазина: у каждых своя марка, адрес, категории и кнопка «Отправить товары»",
                "Дүкөндүн таразаларынын тизмеси: ар биринин өз маркасы, дареги, категориялары жана «Товарларды жөнөтүү» баскычы",
                "A list of the shop's scales: each has its own brand, address, categories and a “Send goods” button",
                "Mağazanın terazi listesi: her birinin markası, adresi, kategorileri ve «Ürünleri gönder» düğmesi var",
                "Do'kon tarozilari ro'yxati: har birining markasi, manzili, kategoriyalari va «Mahsulotlarni yuborish» tugmasi bor"),
            T("Марки: Штрих, Rongta, TM-30F; для AI-весов — файл. Марка и адрес вписываются в «Настройках весов»",
                "Markalar: Штрих, Rongta, TM-30F; AI-таразалар үчүн — файл. Маркасы жана дареги «Тараза жөндөөлөрүндө» жазылат",
                "Brands: Shtrikh, Rongta, TM-30F; a file for AI scales. Brand and address go into “Scale settings”",
                "Markalar: Shtrikh, Rongta, TM-30F; AI teraziler için dosya. Marka ve adres «Tartı ayarları»na yazılır",
                "Markalar: Shtrix, Rongta, TM-30F; AI tarozilar uchun — fayl. Marka va manzil «Tarozi sozlamalari»ga yoziladi"),
            T("Постоянный PLU: у товара свой номер, он не «плывёт» от отправки к отправке, этикетки на полках не устаревают",
                "Туруктуу PLU: товардын өз номери бар, жөнөтүүдөн жөнөтүүгө өзгөрбөйт, текчедеги этикеткалар эскирбейт",
                "A fixed PLU: a product keeps its own number between sends, so the labels on the shelves stay valid",
                "Sabit PLU: ürünün kendi numarası var, gönderimden gönderime değişmez, raftaki etiketler eskimez",
                "Doimiy PLU: tovarning o'z raqami bor, yuborishdan yuborishga o'zgarmaydi, javondagi yorliqlar eskirmaydi"),
            T("«Проверка перед отправкой»: нет PLU, цена 0, слишком большая сумма — видно до отправки, с кнопкой «Исправить»",
                "«Жөнөтүүдөн мурун текшерүү»: PLU жок, баа 0, сумма өтө чоң — жөнөтүүдөн мурун көрүнөт, «Оңдоо» баскычы менен",
                "“Check before sending”: no PLU, zero price, amount too large — you see it before sending, with a “Fix” button",
                "«Göndermeden önce kontrol»: PLU yok, fiyat 0, tutar çok büyük — göndermeden önce görünür, «Düzelt» düğmesiyle",
                "«Yuborishdan oldin tekshiruv»: PLU yo'q, narx 0, summa juda katta — yuborishdan oldin ko'rinadi, «Tuzatish» tugmasi bilan"),
            T("«Результат» по каждому товару: «✓ отправлено» или причина, почему весы не приняли",
                "Ар бир товар боюнча «Жыйынтык»: «✓ жөнөтүлдү» же тараза эмне үчүн кабыл албаганы",
                "A “Result” for every product: “✓ sent” or the reason the scale did not accept it",
                "Her ürün için «Sonuç»: «✓ gönderildi» veya tartının neden kabul etmediği",
                "Har bir tovar bo'yicha «Natija»: «✓ yuborildi» yoki tarozi nega qabul qilmagani"),
            T("«Автоотправка»: изменённые цены и новые весовые товары уходят на весы сами — не позже чем через 3 минуты",
                "«Автожөнөтүү»: өзгөргөн баалар жана жаңы салмактуу товарлар таразага өзү кетет — көп дегенде 3 мүнөттө",
                "“Auto-send”: changed prices and new weighed products go to the scales by themselves — within 3 minutes",
                "«Otomatik gönderim»: değişen fiyatlar ve yeni tartılı ürünler tartıya kendiliğinden gider — en geç 3 dakikada",
                "«Avtoyuborish»: o'zgargan narxlar va yangi vaznli mahsulotlar taroziga o'zi ketadi — ko'pi bilan 3 daqiqada"),
        ],
        Frames =
        [
            new(1, T("Все весы магазина в одном списке — у каждых свои кнопки", "Дүкөндүн бардык таразалары бир тизмеде — ар бирине өз баскычтары",
                "All the shop's scales in one list — each with its own buttons", "Mağazanın tüm terazileri tek listede — her birinin kendi düğmeleri var", "Do'konning barcha tarozilari bitta ro'yxatda — har birining o'z tugmalari")),
            new(2, T("Марка и адрес весов — выберите марку и впишите адрес", "Тараза маркасы жана дареги — маркасын тандап, даректи жазыңыз",
                "Scale brand and address — pick the brand, type the address", "Terazi markası ve adresi — markayı seçin, adresi yazın", "Tarozi markasi va manzili — markani tanlang, manzilni yozing")),
            new(3, T("Проверка перед отправкой: нет PLU, цена 0 — видно заранее", "Жөнөтүүдөн мурун текшерүү: PLU жок, баа 0 — алдын ала көрүнөт",
                "Check before sending: no PLU, zero price — seen in advance", "Göndermeden önce kontrol: PLU yok, fiyat 0 — önceden görünür", "Yuborishdan oldin tekshiruv: PLU yo'q, narx 0 — oldindan ko'rinadi")),
            new(4, T("Отметьте весовые товары — у каждого свой постоянный PLU", "Салмактуу товарларды белгилеңиз — ар биринин туруктуу PLU'су бар",
                "Tick the weighed products — each keeps its own PLU", "Tartılı ürünleri işaretleyin — her birinin sabit PLU'su var", "Vaznli mahsulotlarni belgilang — har birining doimiy PLU'si bor")),
            new(5, T("«Отправить на весы» — у каждого товара «✓ отправлено»", "«Таразага жөнөтүү» — ар бир товарда «✓ жөнөтүлдү»",
                "“Send to the scale” — every product shows “✓ sent”", "«Tartıya gönder» — her üründe «✓ gönderildi»", "«Taroziga yuborish» — har bir tovarda «✓ yuborildi»")),
            new(6, T("Автоотправка: поменяли цену — весы обновятся сами, до 3 минут", "Автожөнөтүү: баа өзгөрдү — тараза өзү жаңыланат, 3 мүнөткө чейин",
                "Auto-send: change a price — the scale updates itself within 3 minutes", "Otomatik gönderim: fiyat değişti — terazi 3 dakikaya kadar kendiliğinden güncellenir", "Avtoyuborish: narx o'zgardi — tarozi o'zi yangilanadi, 3 daqiqagacha")),
            new(7, T("«Стандарт» — входит в тариф; на «Старте», «Мини», «Своё» — дополнение", "«Стандарт» тарифине кирет; «Старт», «Мини», «Өзүмдүкү» — кошумча",
                "“Standard” includes it; on “Start”, “Mini”, “Custom” it is an add-on", "«Standart»'a dahil; «Start», «Mini», «Özel»'de ek özellik", "«Standart»ga kiradi; «Start», «Mini», «O'zimniki»da — qo'shimcha")),
        ],
        ReplaceOldMedia = true,
        KeepNote = true,
    };
}
