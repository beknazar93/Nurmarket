## v1.18.12

Отчёт по ТМЗ, «Оплата тарифа» в меню, сфера «Аптека», сумма чека как на сервере, сообщение о закрытой смене, тихая установка обновления, предупреждение об устаревшей версии. Всё из 1.18.11 сохраняется.

Windows: установка — `NurMarketKassa-win-Setup.exe`; касса 1.18.9 и новее обновится сама (при выходе или после закрытия смены), более старые — через Настройки → Обновления.

Обновление не сбрасывает ваши настройки, данные и настроенные весы.

---

# Русский

### Что нового

- **Отчёт по ТМЗ у владельца.** В Маркетплейсе появилась функция «Отчёт по ТМЗ» (оборотная ведомость) — остаток, приход и расход каждого товара за любой период, выгрузка в Excel.
- **Оплата тарифа — в меню.** В меню кассы и программы владельца есть пункт «Оплата тарифа». Нажатие на сообщение о сроке подписки сразу открывает оплату.
- **Новая сфера «Аптека».** При выборе вида магазина доступна сфера «Аптека» — с подписями и настройками для аптек. Упаковки и блистеры продаются как единицы продажи таблетки (при скане выбираете упаковку, блистер или таблетку). В карточке товара — действующее вещество (МНН), форма, дозировка, производитель и отметка «по рецепту»; поиск и аналоги — по действующему веществу.
- **Сумма чека — как на сервере.** Округление чека теперь такое же, как на сервере. Если сумма всё же отличается, касса объяснит причину расхождения.
- **Касса сообщает, что смена закрыта.** Если сервер закрыл смену (в полночь, через 24 часа, вручную владельцем или из-за удаления сотрудника), касса покажет, когда и почему она закрыта, и предложит «Открыть смену». Неотправленные чеки ждут в очереди и не теряются — они уйдут сразу после открытия смены. Касса заново проверяет смену после выхода ПК из сна и после полуночи. Повторных запросов каждые ~90 секунд больше нет.
- **Обновление ставится само.** Новая версия устанавливается в тихий момент (при выходе или после закрытия смены). Если обновление ждёт больше суток, а касса простаивает 10+ минут, появится отсчёт 30 секунд с кнопкой «Позже» (откладывает на 4 часа). Во время продажи или приёмки — никогда.
- **Касса предупреждает об устаревшей версии.** Если вышла более новая версия, вверху появляется полоса с предложением обновиться. Её можно закрыть.

# Кыргызча

### Эмнелер жаңы

- **Ээнин программасында ТМЗ боюнча отчёт.** Маркетплейске «ТМЗ боюнча отчёт» (жүгүртүү ведомосту) функциясы кошулду — ар бир товардын калдыгы, кириши жана чыгышы каалаган мөөнөткө, Excel'ге жүктөө.
- **Тариф төлөмү — менюда.** Касса менюсунда жана ээнин программасында «Тариф төлөмү» пункту бар. Жазылуу мөөнөтү жөнүндө билдирүүнү басканда төлөм дароо ачылат.
- **Жаңы «Дарыкана» тармагы.** Дүкөн түрүн тандаганда «Дарыкана» тармагы жеткиликтүү — дарыканаларга ылайыкталган жазуулар жана жөндөөлөр менен. Таңгактар жана блистерлер таблетканын сатуу бирдиги катары сатылат (скандоодо таңгак, блистер же таблетка тандайсыз). Товардын карточкасында — активдүү зат (МНН), формасы, дозасы, өндүрүүчү жана «рецепт боюнча» белгиси; издөө жана аналогдор — активдүү зат боюнча.
- **Чектин суммасы — сервердегидей.** Чекти тегеректөө эми сервердегидей. Сумма дагы эле айырмаланса, касса айырманын себебин түшүндүрөт.
- **Касса смана жабылганын билдирет.** Сервер смананы жапса (түн ортосунда, 24 сааттан кийин, ээси кол менен же кызматкер өчүрүлгөндүктөн), касса качан жана эмне үчүн жабылганын көрсөтүп, «Смананы ачуу» сунуштайт. Жөнөтүлбөгөн чектер кезекте күтөт жана жоголбойт — смана ачылары менен жөнөтүлөт. ПК уйкудан чыккандан кийин жана түн ортосунан кийин касса сманасын кайра текшерет. Ар ~90 секунд сайын кайталанма суроолор жок.
- **Жаңыртуу өзү орнотулат.** Жаңы версия тынч учурда (чыкканда же смана жабылгандан кийин) орнотулат. Жаңыртуу бир суткадан ашык күтүп, касса 10+ мүнөт бош турса, 30 секунддук саноо жана «Кийинчерээк» баскычы (4 саатка жылдырат) чыгат. Сатуу же кабыл алуу учурунда — эч качан.
- **Касса эскирген версия жөнүндө эскертет.** Жаңыраак версия чыкса, үстүндө жаңыртууну сунуштаган тилке чыгат. Аны жабууга болот.

# English

### What's new

- **Inventory (TMZ) report for the owner.** The Marketplace now has an “Inventory turnover report” feature — opening balance, incoming and outgoing for each product over any period, exported to Excel.
- **Plan payment — in the menu.** The till and owner program menus have a “Plan payment” item. Clicking the subscription-expiry message opens payment right away.
- **New “Pharmacy” sphere.** When choosing the store type, the “Pharmacy” sphere is available — with labels and settings for pharmacies. Packs and blisters are sold as sale units of a tablet (choose pack, blister or tablet when scanning). The product card has the active substance (INN), form, dose, manufacturer and a “prescription only” flag; search and analogues work by active substance.
- **Receipt total — as on the server.** Receipt rounding now matches the server. If the total still differs, the till explains the reason for the difference.
- **The till tells you when the shift is closed.** If the server closed the shift (at midnight, after 24 hours, manually by the owner, or because the employee was deleted), the till shows when and why it was closed and offers “Open shift”. Unsent receipts wait in the queue and are not lost — they are sent right after the shift is opened. The till now re-checks the shift after the PC wakes from sleep and after midnight. No more repeated requests every ~90 seconds.
- **Updates install themselves.** The new version installs at a quiet moment (on exit or after the shift is closed). If an update has been waiting for more than a day and the till is idle for 10+ minutes, a 30-second countdown appears with a “Later” button (postpones for 4 hours). Never during a sale or receiving.
- **The till warns about an outdated version.** If a newer version is available, a banner at the top suggests updating. You can close it.

# Türkçe

### Yenilikler

- **Sahip için stok (TMZ) raporu.** Marketplace'te «Stok hareket raporu (ТМЗ)» özelliği eklendi — her ürünün devir, giriş ve çıkışı istediğiniz dönem için, Excel'e aktarım.
- **Tarife ödemesi — menüde.** Kasa ve sahip programı menüsünde «Tarife ödemesi» öğesi var. Abonelik süresi mesajına tıklamak doğrudan ödemeyi açar.
- **Yeni «Eczane» sektörü.** Mağaza türü seçilirken «Eczane» sektörü kullanılabilir — eczanelere uygun etiketler ve ayarlarla. Paket ve blisterler tabletin satış birimi olarak satılır (taramada paket, blister veya tablet seçilir). Ürün kartında etken madde (INN), form, doz, üretici ve «reçeteli» işareti bulunur; arama ve benzer ürünler etken maddeye göre yapılır.
- **Fiş tutarı — sunucudaki gibi.** Fiş yuvarlaması artık sunucuyla aynı. Tutar yine de farklıysa kasa farkın nedenini açıklar.
- **Kasa vardiyanın kapandığını bildirir.** Sunucu vardiyayı kapattıysa (gece yarısı, 24 saat sonra, sahip elle veya çalışan silindiği için), kasa vardiyanın ne zaman ve neden kapandığını gösterir ve «Vardiya aç» önerir. Gönderilmemiş fişler kuyrukta bekler, kaybolmaz — vardiya açılır açılmaz gönderilir. Kasa, bilgisayar uykudan çıktıktan ve gece yarısından sonra vardiyayı yeniden kontrol eder. Yaklaşık her 90 saniyede bir tekrarlanan istekler artık yok.
- **Güncelleme kendiliğinden kurulur.** Yeni sürüm sessiz bir anda (çıkışta veya vardiya kapandıktan sonra) kurulur. Güncelleme bir günden uzun beklerse ve kasa 10+ dakika boştaysa, «Sonra» düğmeli 30 saniyelik geri sayım çıkar (4 saat erteler). Satış veya mal kabul sırasında asla.
- **Kasa eski sürümü bildirir.** Daha yeni bir sürüm varsa, üstte güncellemeyi öneren bir şerit çıkar. Kapatılabilir.

# O'zbekcha

### Yangiliklar

- **Egasi uchun TMZ bo'yicha hisobot.** Marketpleysda «TMZ bo'yicha hisobot» (aylanma qaydnoma) funksiyasi paydo bo'ldi — har bir tovarning qoldig'i, kirimi va chiqimi istalgan davr uchun, Excel'ga yuklash.
- **Tarif to'lovi — menyuda.** Kassa va egasi dasturi menyusida «Tarif to'lovi» bandi bor. Obuna muddati haqidagi xabarni bossangiz, to'lov darhol ochiladi.
- **Yangi «Dorixona» sohasi.** Do'kon turini tanlashda «Dorixona» sohasi mavjud — dorixonalarga mos yozuvlar va sozlamalar bilan. Qadoq va blisterlar tabletkaning sotuv birligi sifatida sotiladi (skanerlashda qadoq, blister yoki tabletkani tanlaysiz). Tovar kartochkasida — faol modda (INN), shakli, dozasi, ishlab chiqaruvchi va «retsept bo'yicha» belgisi; qidiruv va analoglar faol modda bo'yicha.
- **Chek summasi — serverdagidek.** Chekni yaxlitlash endi serverdagidek. Summa baribir farq qilsa, kassa farq sababini tushuntiradi.
- **Kassa smena yopilganini xabar qiladi.** Server smenani yopsa (yarim tunda, 24 soatdan keyin, egasi qo'lda yoki xodim o'chirilgani sababli), kassa qachon va nima uchun yopilganini ko'rsatadi va «Smenani ochish»ni taklif qiladi. Yuborilmagan cheklar navbatda kutadi va yo'qolmaydi — smena ochilishi bilanoq yuboriladi. Kassa kompyuter uyqudan chiqqandan keyin va yarim tundan keyin smenani qayta tekshiradi. Har ~90 soniyada takroriy so'rovlar endi yo'q.
- **Yangilanish o'zi o'rnatiladi.** Yangi versiya tinch vaqtda (chiqishda yoki smena yopilgandan keyin) o'rnatiladi. Yangilanish bir kundan ko'p kutsa va kassa 10+ daqiqa bo'sh tursa, «Keyinroq» tugmali 30 soniyalik sanoq chiqadi (4 soatga kechiktiradi). Sotuv yoki qabul paytida — hech qachon.
- **Kassa eskirgan versiya haqida ogohlantiradi.** Yangiroq versiya bor bo'lsa, tepada yangilashni taklif qiluvchi lenta chiqadi. Uni yopish mumkin.
