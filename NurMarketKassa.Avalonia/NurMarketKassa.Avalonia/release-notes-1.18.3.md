## v1.18.3

**ТЕСТОВАЯ ВЕРСИЯ — проверка перед выпуском клиентам.** Сынамык версия — кардарларга чыгаруудан мурун текшерүү. Test version — checked before release to customers.

Тарифы «Своё» и «Мини» открывают только купленное, «Хозмаг» и «Электроника» подхватываются с сайта, в настройках убраны повторы, исправлены снятие категории и сохранение процента бонусов. Всё из 1.18.2 сохраняется.

Файлы для установки:

- `NurMarketKassa-win-Setup.exe` — касса для Windows (при первом запуске спросит, ставить ли программу владельца).
- Linux — `nurmarket-kassa-linux-x64-1.18.3.tar.gz`; Android — `nurmarket-kassa-android-1.18.3.apk`.

Обновление не сбрасывает ваши настройки и данные. На Android и Linux часть пунктов, относящихся к программе владельца и Windows, может отсутствовать.

---

# Русский

### Что нового и что исправлено

- **Тарифы «Своё» и «Мини» открывают только купленное.** Платные функции без покупки на этих тарифах закрыты, купленные пакеты и дополнения работают. Долг (продажа «в долг», приём оплаты, список должников) — бесплатно. Закупки, поставщики и филиалы скрыты, как на «Старте». Свои сохранённые шаблоны этикеток остаются доступны. Пока касса не получила с сервера список купленного, ничего не закрывается. «Старт» и «Стандарт» не изменились.
- **«Хозмаг» и «Электроника» с сайта.** Если на сайте NurCRM выбран «Хозмаг и стройматериалы» или «Техника и электроника», касса и программа владельца переходят на этот вид магазина, а не на «Продуктовый». Выбранный на кассе «Строймаг» не меняется.
- **«Без категории» снимает категорию.** Выбрали в карточке товара «не указано» или сняли категорию у отмеченных товаров на складе — программа отправляет это серверу отдельным запросом. Если сервер не снял категорию, программа об этом скажет. Нужна связь с сервером.
- **Процент бонусов сохраняется на «Операциях».** Раньше процент, введённый в «Настройки → Операции», мог молча не сохраниться. Теперь он сохраняется при уходе с поля или по Enter, а под полем виден результат.
- **Настройки без повторов.** «Горячие» в шапке и пункт меню ☰ открывают одну страницу «Настройки → Клавиши». На странице «Монитор» — одна кнопка «Показать на мониторе / Скрыть», образец чека — в редакторе экрана покупателя («Посмотреть на мониторе»). Размер шрифта чека выбирается в одном месте, правила штрихкода весов — во вкладке «Штрих-код», кнопки сброса называются «Вернуть как было».
- **Редактор сайта: остаток публикаций.** Если сервер ограничивает число публикаций витрины в месяц, видно, сколько осталось и когда можно снова. Когда ограничения нет, счётчик не показывается.
- **Подписи по виду магазина.** Подсказки про хлеб — только в «Продуктовом»; пустая вкладка «Услуги» говорит об услугах и предлагает «+ Добавить услугу»; на 1366×768 «Удалить чек» помещается в строку; сообщение о ненастроенном принтере чеков стало понятнее.

### Что станет иначе в привычной работе

- На тарифах «Своё» и «Мини» платные функции, которые не куплены, закроются после того, как касса получит с сервера список купленного.
- «Горячие» открывают «Настройки → Клавиши»; на странице «Монитор» одна кнопка, образец чека переехал в редактор экрана покупателя; размер шрифта чека — в карточке «Настройки чека».

### Исправлено

| Было | Стало |
|---|---|
| «Своё» и «Мини» открывали все платные пакеты без покупки | Открыто только купленное |
| Выбранный на сайте «Хозмаг» или «Электроника» не доходил до кассы | Касса переходит на этот вид |
| «Без категории» не снимала категорию | Отправляется отдельный запрос, отказ сервера виден |
| Процент бонусов на «Операциях» мог молча не сохраниться | Сохраняется при уходе с поля или по Enter |
| Подсказки про хлеб были во всех видах магазина | Только в «Продуктовом» |
| Пустая вкладка «Услуги» писала про товары | Пишет об услугах, есть «+ Добавить услугу» |
| На 1366×768 «Удалить чек» переносилось в две строки | Помещается в строку |
| Рядом с «принтер не настроен» писалось, будто принтер на порту есть | Понятное сообщение, где поменять порт |

### Проверено перед выпуском

- Автоматические тесты расчётов: 6399 из 6399.
- Тесты окон по изменённым разделам: 2530 из 2537 с первого прогона, 2 пропущены; 4 упавших повторены отдельно и прошли, 1 давняя проверка оформления темы остаётся красной; поставщики, долг и возврат поставщику: 29 из 29.
- Снимки экранов: 300 из 300.
- Сборки Windows, Android и Linux.
- Вживую на тестовой учётной записи (Windows, промежуточная сборка): «Хозмаг» и «Электроника» с сайта, открытие настроек, переход «Горячие» → «Клавиши».
- Не проверено вживую: тарифы «Своё» и «Мини», снятие категории, сохранение процента бонусов, лимит публикаций витрины, новые подписи, Android и Linux на устройствах.

---

# Кыргызча

### Эмне жаңы жана эмне оңдолду

- **«Өзүмдүкү» жана «Мини» тарифтери сатып алынганды гана ачат.** Бул тарифтерде сатып алынбаган акылуу функциялар жабык, сатып алынган пакеттер жана кошумчалар иштейт. Карыз («карызга» сатуу, төлөм кабыл алуу, карыздарлардын тизмеси) — бекер. Сатып алуулар, жеткирүүчүлөр жана филиалдар «Старт» тарифиндегидей жашырылган. Өзүңүз сактаган этикетка калыптары жеткиликтүү бойдон калат. Касса серверден сатып алынгандардын тизмесин ала электе эч нерсе жабылбайт. «Старт» жана «Стандарт» өзгөргөн жок.
- **Сайттагы «Хозмаг» жана «Электроника».** NurCRM сайтында «Хозмаг жана курулуш материалдары» же «Техника жана электроника» тандалса, касса жана ээсинин программасы «Азык-түлүккө» эмес, дүкөндүн ушул түрүнө өтөт. Кассада тандалган «Строймаг» өзгөрбөйт.
- **«Категориясыз» категорияны алып салат.** Товар карточкасында «көрсөтүлгөн эмес» тандалса же кампада белгиленген товарлардан категория алынса, программа муну серверге өзүнчө суроо менен жөнөтөт. Сервер категорияны алып салбаса, программа айтат. Сервер менен байланыш керек.
- **Бонус пайызы «Операцияларда» сакталат.** Мурда «Жөндөөлөр → Операциялар» бөлүмүнө киргизилген пайыз унчукпай сакталбай калышы мүмкүн эле. Эми талаадан чыкканда же Enter басканда сакталат, талаанын астында жыйынтыгы көрүнөт.
- **Кайталоосуз жөндөөлөр.** Жогорку тилкедеги «Ысык баскычтар» жана ☰ менюсунун пункту бир эле «Жөндөөлөр → Баскычтар» барагын ачат. «Монитор» барагында бир гана «Мониторго көрсөтүү / Жашыруу» баскычы, чектин үлгүсү — кардар экранынын редакторунда. Чектин шрифт өлчөмү бир жерде тандалат, тараза штрих-кодунун эрежелери — «Штрих-код» өтмөгүндө, баштапкы абалга кайтаруу баскычтары «Мурункудай кайтаруу» деп аталат.
- **Сайт редактору: калган жарыялоолор.** Сервер витринаны айына жарыялоо санын чектесе, канча калганы жана качан кайра болору көрүнөт. Чектөө жок болсо, эсептегич көрсөтүлбөйт.
- **Дүкөндүн түрүнө ылайык жазуулар.** Нан жөнүндө кеңештер «Азык-түлүк» түрүндө гана; бош «Кызматтар» өтмөгү кызматтар жөнүндө жазат жана кызмат кошууну сунуштайт; 1366×768 экранда «Чекти өчүрүү» бир сапка батат; чек принтери жөндөлбөгөнү тууралуу билдирүү түшүнүктүүрөөк болду.

### Көнүмүш иште эмне башкача болот

- «Өзүмдүкү» жана «Мини» тарифтеринде сатып алынбаган акылуу функциялар касса серверден сатып алынгандардын тизмесин алгандан кийин жабылат.
- «Ысык баскычтар» «Жөндөөлөр → Баскычтар» барагын ачат; «Монитор» барагында бир баскыч, чектин үлгүсү кардар экранынын редакторуна көчтү; чектин шрифт өлчөмү «Чек жөндөөлөрү» карточкасында.

### Оңдолду

| Мурда | Эми |
|---|---|
| «Өзүмдүкү» жана «Мини» бардык акылуу пакеттерди сатып албай эле аччу | Сатып алынганы гана ачык |
| Сайтта тандалган «Хозмаг» же «Электроника» кассага жетчү эмес | Касса ушул түргө өтөт |
| «Категориясыз» категорияны алып салчу эмес | Өзүнчө суроо жөнөтүлөт, сервердин баш тартуусу көрүнөт |
| «Операциялардагы» бонус пайызы унчукпай сакталбай калышы мүмкүн эле | Талаадан чыкканда же Enter менен сакталат |
| Нан жөнүндө кеңештер дүкөндүн бардык түрүндө көрүнчү | «Азык-түлүк» түрүндө гана |
| Бош «Кызматтар» өтмөгү товарлар жөнүндө жазчу | Кызматтар жөнүндө жазат, кызмат кошуу баскычы бар |
| 1366×768 экранда «Чекти өчүрүү» эки сапка түшчү | Бир сапка батат |
| «Принтер жөндөлгөн эмес» жанында принтер бардай жазылчу | Портту кайдан өзгөртүү керектиги түшүнүктүү |

### Чыгаруудан мурун текшерилди

- Эсептөөлөрдүн автоматтык тесттери: 6399 ичинен 6399.
- Өзгөргөн бөлүмдөр боюнча терезе тесттери: биринчи жолу 2537 ичинен 2530, 2 өткөрүп жиберилди; кулаган 4 тест өзүнчө кайталанып өттү, темага байланыштуу эски 1 текшерүү кызыл бойдон; жеткирүүчүлөр, карыз жана кайтаруу: 29 ичинен 29.
- Экран сүрөттөрү: 300 ичинен 300.
- Windows, Android жана Linux жыйнактары.
- Тест эсебинде жандуу (Windows, аралык жыйнак): сайттан «Хозмаг» жана «Электроника», жөндөөлөрдү ачуу, «Ысык баскычтар» → «Баскычтар».
- Жандуу текшерилген жок: «Өзүмдүкү» жана «Мини» тарифтери, категорияны алып салуу, бонус пайызын сактоо, витринаны жарыялоо чеги, жаңы жазуулар, Android жана Linux түзмөктөрдө.

---

# English

### What's new and fixed

- **“Custom” and “Mini” plans open only what was bought.** Paid features that were not bought are closed on these plans; purchased packs and add-ons work. Debts (selling on credit, accepting payments, the debtor list) are free. Purchases, suppliers and branches are hidden, as on “Start”. Your own saved label templates stay available. Until the till receives the list of purchases from the server, nothing is closed. “Start” and “Standard” are unchanged.
- **“Hardware store” and “Electronics” from the website.** If “Hardware and building materials” or “Appliances and electronics” is chosen on the NurCRM website, the till and the owner program switch to that store type instead of “Grocery”. “Building supplies” chosen on the till is not changed.
- **“No category” really removes the category.** Choose “not specified” in the product card or remove the category from the ticked products in the warehouse — the program sends it to the server as a separate request. If the server does not remove the category, the program tells you. A server connection is required.
- **Bonus percentage is saved on “Operations”.** Before, a percentage entered in “Settings → Operations” could silently stay unsaved. Now it is saved when you leave the field or press Enter, and the result is shown under the field.
- **Settings without duplicates.** “Hotkeys” in the header and the ☰ menu item open one page, “Settings → Keys”. The “Monitor” page has a single “Show on monitor / Hide” button; the sample receipt is in the customer display editor (“View on monitor”). The receipt font size is chosen in one place, scale barcode rules are on the “Barcode” tab, and reset buttons are called “Restore the default”.
- **Site editor: publications left.** If the server limits how many times a month the storefront can be published, you see how many are left and when you can publish again. When there is no limit, the counter is not shown.
- **Wording that matches the store type.** Bread hints appear only in “Grocery”; the empty “Services” tab talks about services and offers to add a service; “Delete receipt” fits in one line on 1366×768; the message about an unconfigured receipt printer is clearer.

### What works differently now

- On “Custom” and “Mini”, paid features that were not bought close after the till receives the list of purchases from the server.
- “Hotkeys” opens “Settings → Keys”; the “Monitor” page has one button, the sample receipt moved to the customer display editor; the receipt font size is in the “Receipt settings” card.

### Fixed

| Before | After |
|---|---|
| “Custom” and “Mini” opened all paid packs without a purchase | Only what was bought is open |
| “Hardware store” or “Electronics” chosen on the website did not reach the till | The till switches to that type |
| “No category” did not remove the category | A separate request is sent; a server refusal is shown |
| The bonus percentage on “Operations” could silently stay unsaved | Saved when you leave the field or press Enter |
| Bread hints appeared in every store type | Only in “Grocery” |
| The empty “Services” tab talked about products | Talks about services and has “+ Add a service” |
| On 1366×768 “Delete receipt” wrapped to two lines | Fits in one line |
| Next to “printer is not set up” it looked as if a printer existed on the port | A clear message saying where to change the port |

### Checked before release

- Automated calculation tests: 6399 of 6399.
- Window tests for the changed areas: 2530 of 2537 on the first run, 2 skipped; 4 failures passed when re-run separately, 1 old theme-style check stays red; suppliers, debt and supplier returns: 29 of 29.
- Screen snapshots: 300 of 300.
- Windows, Android and Linux builds.
- Live on a test account (Windows, intermediate build): “Hardware store” and “Electronics” from the website, opening settings, “Hotkeys” → “Keys”.
- Not checked live: “Custom” and “Mini” plans, removing a category, saving the bonus percentage, the storefront publication limit, new wording, Android and Linux on devices.

---

# Türkçe

### Yenilikler ve düzeltmeler

- **«Özel» ve «Mini» tarifeleri yalnızca satın alınanı açar.** Bu tarifelerde satın alınmayan ücretli özellikler kapalıdır; satın alınan paketler ve eklentiler çalışır. Veresiye (veresiye satış, ödeme alma, borçlu listesi) ücretsizdir. Satın almalar, tedarikçiler ve şubeler «Start» tarifesindeki gibi gizlidir. Kaydettiğiniz kendi etiket şablonlarınız açık kalır. Kasa satın alınanların listesini sunucudan alana kadar hiçbir şey kapatılmaz. «Start» ve «Standart» değişmedi.
- **Siteden «Nalbur» ve «Elektronik».** NurCRM sitesinde «Nalbur ve yapı malzemeleri» veya «Teknoloji ve elektronik» seçiliyse kasa ve sahip programı «Market» yerine bu mağaza türüne geçer. Kasada seçilen «Yapı market» değişmez.
- **«Kategorisiz» kategoriyi gerçekten kaldırır.** Ürün kartında «belirtilmedi» seçilince veya depoda işaretli ürünlerin kategorisi kaldırılınca program bunu sunucuya ayrı bir istekle gönderir. Sunucu kategoriyi kaldırmazsa program bildirir. Sunucu bağlantısı gerekir.
- **Bonus yüzdesi «İşlemler»de kaydedilir.** Önceden «Ayarlar → İşlemler»e girilen yüzde sessizce kaydedilmeyebiliyordu. Artık alandan çıkınca veya Enter ile kaydedilir ve sonuç alanın altında görünür.
- **Tekrarsız ayarlar.** Üst çubuktaki «Kısayollar» ve ☰ menü maddesi tek bir sayfayı açar: «Ayarlar → Tuşlar». «Monitör» sayfasında tek bir «Monitörde göster / Gizle» düğmesi var; örnek fiş müşteri ekranı düzenleyicisinde. Fiş yazı boyutu tek yerde seçilir, terazi barkodu kuralları «Barkod» sekmesinde, sıfırlama düğmelerinin adı «Eskisine döndür».
- **Site düzenleyici: kalan yayın sayısı.** Sunucu vitrinin ayda yayınlanma sayısını sınırlıyorsa kaç hakkın kaldığı ve ne zaman yeniden yayınlanabileceği görünür. Sınır yoksa sayaç gösterilmez.
- **Mağaza türüne uygun yazılar.** Ekmekle ilgili ipuçları yalnızca «Market» türünde; boş «Hizmetler» sekmesi hizmetlerden söz eder ve hizmet eklemeyi önerir; 1366×768 ekranda «Fişi sil» tek satıra sığar; ayarlanmamış fiş yazıcısı mesajı daha anlaşılır.

### Alışılmış işleyişte değişenler

- «Özel» ve «Mini» tarifelerinde satın alınmayan ücretli özellikler, kasa satın alınanların listesini sunucudan aldıktan sonra kapanır.
- «Kısayollar» «Ayarlar → Tuşlar» sayfasını açar; «Monitör» sayfasında tek düğme var, örnek fiş müşteri ekranı düzenleyicisine taşındı; fiş yazı boyutu «Fiş ayarları» kartında.

### Düzeltildi

| Önce | Şimdi |
|---|---|
| «Özel» ve «Mini» tüm ücretli paketleri satın almadan açıyordu | Yalnızca satın alınan açık |
| Sitede seçilen «Nalbur» veya «Elektronik» kasaya ulaşmıyordu | Kasa bu türe geçer |
| «Kategorisiz» kategoriyi kaldırmıyordu | Ayrı istek gönderilir, sunucu reddi görünür |
| «İşlemler»deki bonus yüzdesi sessizce kaydedilmeyebiliyordu | Alandan çıkınca veya Enter ile kaydedilir |
| Ekmek ipuçları her mağaza türünde görünüyordu | Yalnızca «Market» türünde |
| Boş «Hizmetler» sekmesi ürünlerden söz ediyordu | Hizmetlerden söz eder, «+ Hizmet ekle» var |
| 1366×768 ekranda «Fişi sil» iki satıra düşüyordu | Tek satıra sığar |
| «Yazıcı ayarlanmadı» yanında bağlantı noktasında yazıcı varmış gibi yazıyordu | Bağlantı noktasının nereden değiştirileceği anlaşılır |

### Sürümden önce kontrol edildi

- Otomatik hesaplama testleri: 6399 testten 6399'u.
- Değişen bölümlerin pencere testleri: ilk çalıştırmada 2537 testten 2530'u, 2 atlandı; başarısız 4 test ayrı çalıştırıldığında geçti, temayla ilgili eski 1 kontrol kırmızı kalıyor; tedarikçiler, borç ve iade: 29/29.
- Ekran görüntüleri: 300/300.
- Windows, Android ve Linux derlemeleri.
- Test hesabında canlı (Windows, ara derleme): siteden «Nalbur» ve «Elektronik», ayarların açılması, «Kısayollar» → «Tuşlar».
- Canlı kontrol edilmedi: «Özel» ve «Mini» tarifeleri, kategori kaldırma, bonus yüzdesinin kaydı, vitrin yayın sınırı, yeni yazılar, cihazlarda Android ve Linux.

---

# O'zbekcha

### Yangiliklar va tuzatishlar

- **«O‘zimniki» va «Mini» tariflari faqat sotib olinganini ochadi.** Bu tariflarda sotib olinmagan pullik funksiyalar yopiq, sotib olingan paketlar va qo‘shimchalar ishlaydi. Qarz (qarzga sotish, to‘lov qabul qilish, qarzdorlar ro‘yxati) — bepul. Xaridlar, yetkazib beruvchilar va filiallar «Start» tarifidagidek yashirilgan. O‘zingiz saqlagan yorliq shablonlari ochiq qoladi. Kassa serverdan sotib olinganlar ro‘yxatini olmaguncha hech narsa yopilmaydi. «Start» va «Standart» o‘zgarmadi.
- **Saytdagi «Xo‘jalik mollari» va «Elektronika».** NurCRM saytida «Xo‘jalik va qurilish mollari» yoki «Texnika va elektronika» tanlangan bo‘lsa, kassa va egasi dasturi «Oziq-ovqat»ga emas, shu do‘kon turiga o‘tadi. Kassada tanlangan «Qurilish mollari» o‘zgarmaydi.
- **«Kategoriyasiz» kategoriyani olib tashlaydi.** Mahsulot kartochkasida «ko‘rsatilmagan» tanlansa yoki omborda belgilangan mahsulotlardan kategoriya olinsa, dastur buni serverga alohida so‘rov bilan yuboradi. Server kategoriyani olib tashlamasa, dastur xabar beradi. Server bilan aloqa kerak.
- **Bonus foizi «Amallar»da saqlanadi.** Avval «Sozlamalar → Amallar»ga kiritilgan foiz jimgina saqlanmay qolishi mumkin edi. Endi maydondan chiqqanda yoki Enter bosilganda saqlanadi, natija maydon ostida ko‘rinadi.
- **Takrorsiz sozlamalar.** Yuqori paneldagi «Tezkor tugmalar» va ☰ menyu bandi bitta sahifani ochadi: «Sozlamalar → Tugmalar». «Monitor» sahifasida bitta «Monitorda ko‘rsatish / Yashirish» tugmasi, chek namunasi — mijoz ekrani muharririda. Chek shrifti o‘lchami bir joyda tanlanadi, tarozi shtrix-kodi qoidalari — «Shtrix-kod» yorlig‘ida, tiklash tugmalari «Avvalgidek qaytarish» deb ataladi.
- **Sayt muharriri: qolgan nashrlar.** Server vitrinani oyiga nashr qilish sonini cheklasa, nechta qolgani va qachon yana mumkinligi ko‘rinadi. Cheklov bo‘lmasa, hisoblagich ko‘rsatilmaydi.
- **Do‘kon turiga mos yozuvlar.** Non haqidagi maslahatlar faqat «Oziq-ovqat» turida; bo‘sh «Xizmatlar» yorlig‘i xizmatlar haqida yozadi va xizmat qo‘shishni taklif qiladi; 1366×768 ekranda «Chekni o‘chirish» bir qatorga sig‘adi; sozlanmagan chek printeri haqidagi xabar tushunarliroq bo‘ldi.

### Odatiy ishda nima boshqacha bo'ladi

- «O‘zimniki» va «Mini» tariflarida sotib olinmagan pullik funksiyalar kassa serverdan sotib olinganlar ro‘yxatini olgandan keyin yopiladi.
- «Tezkor tugmalar» «Sozlamalar → Tugmalar» sahifasini ochadi; «Monitor» sahifasida bitta tugma, chek namunasi mijoz ekrani muharririga ko‘chdi; chek shrifti o‘lchami «Chek sozlamalari» kartochkasida.

### Tuzatildi

| Avval | Endi |
|---|---|
| «O‘zimniki» va «Mini» barcha pullik paketlarni sotib olmasdan ochardi | Faqat sotib olingani ochiq |
| Saytda tanlangan «Xo‘jalik mollari» yoki «Elektronika» kassaga yetib bormasdi | Kassa shu turga o‘tadi |
| «Kategoriyasiz» kategoriyani olib tashlamasdi | Alohida so‘rov yuboriladi, server rad etsa ko‘rinadi |
| «Amallar»dagi bonus foizi jimgina saqlanmay qolishi mumkin edi | Maydondan chiqqanda yoki Enter bilan saqlanadi |
| Non haqidagi maslahatlar barcha do‘kon turlarida ko‘rinardi | Faqat «Oziq-ovqat» turida |
| Bo‘sh «Xizmatlar» yorlig‘i mahsulotlar haqida yozardi | Xizmatlar haqida yozadi, xizmat qo‘shish tugmasi bor |
| 1366×768 ekranda «Chekni o‘chirish» ikki qatorga tushardi | Bir qatorga sig‘adi |
| «Printer sozlanmagan» yonida portda printer bordek yozilardi | Portni qayerdan o‘zgartirish tushunarli |

### Chiqarishdan oldin tekshirildi

- Hisob-kitoblarning avtomatik testlari: 6399 tadan 6399 tasi.
- O‘zgargan bo‘limlar bo‘yicha oyna testlari: birinchi ishga tushirishda 2537 tadan 2530 tasi, 2 tasi o‘tkazib yuborildi; yiqilgan 4 ta test alohida takrorlanganda o‘tdi, mavzu bezagiga oid eski 1 tekshiruv qizil qolmoqda; yetkazib beruvchilar, qarz va qaytarish: 29 tadan 29.
- Ekran suratlari: 300 tadan 300.
- Windows, Android va Linux yig‘malari.
- Sinov hisobida jonli (Windows, oraliq yig‘ma): saytdan «Xo‘jalik mollari» va «Elektronika», sozlamalarni ochish, «Tezkor tugmalar» → «Tugmalar».
- Jonli tekshirilmadi: «O‘zimniki» va «Mini» tariflari, kategoriyani olib tashlash, bonus foizini saqlash, vitrina nashri cheklovi, yangi yozuvlar, qurilmalarda Android va Linux.
