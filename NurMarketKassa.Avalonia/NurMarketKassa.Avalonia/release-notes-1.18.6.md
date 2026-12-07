## v1.18.6

Долг без чека и «Оплатить долг суммой»; фильтры и общие шаблоны ценников и этикеток, все шрифты в одном списке; значок «i» и номер PLU в каталоге не закрывают друг друга. «Сумма кассы наверху», отмена актов и «Быстрая приёмка» на сервере, модули с ценами в Маркетплейсе, более точные права сотрудников.

Файлы для установки:

- `NurMarketKassa-win-Setup.exe` — касса для Windows (при первом запуске спросит, ставить ли программу владельца).
- Linux — `nurmarket-kassa-linux-x64-1.18.6.tar.gz`; Android — `nurmarket-kassa-android-1.18.6.apk`.

Обновление не сбрасывает ваши настройки и данные. На Android и Linux часть пунктов, относящихся к программе владельца и Windows, может отсутствовать.

---


# Русский

### Что нового

- **Долг без чека и оплата долга суммой.** Долг, перенесённый из другой программы без чека, теперь виден в «Оплате долга» строкой «Долг без чека (перенос)». Если на сервере долг клиента больше, чем по чекам в списке, или есть только долг без чека, появляется кнопка «Оплатить долг суммой»: введите всю сумму или часть, сервер сам распределит её от старых долгов к новым. Если сервер такую оплату не принимает, касса пишет не брать деньги и принять долг на сайте NurCRM.
- **Значок «i» и номер PLU в каталоге.** На плитке товара значок «i» («Подробнее») больше не закрывает бейдж «PLU» и значок «Весовой»: они стоят рядом.
- **Фильтры в печати ценников и этикеток.** В печати ценников и этикеток, в «Штрихкодах» и в «Ценниках на полки» появились фильтры как на складе: «Единица продажи» (Весовые, Штучные, Поштучно из упаковки) и «Наличие» (Заканчивается, Нет в наличии). Отобранные товары можно добавить в список разом («Добавить все», до 1000 за раз).
- **Единые шаблоны ценников.** Отдельного окна «Массовая печать ценников» больше нет: его виды (простой, со штрихкодом, «Акция», подробный, с QR, «Хозтовары») стали готовыми шаблонами общего редактора, а «Печать» печатает выбранный шаблон — рабочий, быстрый по галочкам, готовый или свой. Ваш прежний свой шаблон ценника перенесён в «Мои шаблоны» («Мой ценник (из прежнего окна)»). В новых шаблонах нет цветной заливки «Акции», строки категории и цены за упаковку.
- **Все шрифты в редакторе этикеток.** В редакторе есть список «Все шрифты: размер, жирный, курсив»: все тексты этикетки настраиваются в одном месте, включая цифры под штрихкодом и крупный номер ПЛУ.
- **Сумма кассы наверху.** В Маркетплейсе есть функция «Сумма кассы наверху»: на главном экране видно, сколько наличных сейчас в ящике. Бесплатно, по умолчанию выключена.
- **Отмена актов списания и пересчёта.** Такой акт теперь отменяет сам сервер. Отменить можно в течение 7 дней после проведения.
- **Быстрая приёмка на сервере.** «Быстрая приёмка» записывается на сервер и видна на сайте и на других кассах.
- **Консигнация.** Консигнационные приходы отмечаются на сервере, а проданное, где это возможно, считается по партиям.
- **Закупки.** «Заказ по минимуму» быстрее находит поставщиков. Оплата поставщику не из смены записывается в кассу компании.
- **Модули в Маркетплейсе.** Видно, что делает каждый модуль и сколько он стоит в месяц. Подключить модуль может владелец или администратор, после окна с ценой.
- **Права сотрудников.** Владелец может точнее настроить права сотрудника. Если действие запрещено, касса пишет, какого права не хватает.


# Кыргызча

### Эмнелер жаңы

- **Чексиз карыз жана карызды сумма менен төлөө.** Башка программадан чексиз которулуп келинген карыз эми «Карызды төлөөдө» «Чексиз карыз (которуп келинген)» деген сап менен көрүнөт. Сервердеги кардардын карызы тизмедеги чектерден көп болсо же чексиз карыз гана болсо, «Карызды сумма менен төлөө» баскычы чыгат: бардык сумманы же бир бөлүгүн жазыңыз, сервер аны эски карыздардан жаңыларына карай өзү бөлөт. Сервер мындай төлөмдү кабыл албаса, касса акчаны албай, карызды NurCRM сайтынан кабыл алууну жазат.
- **Каталогдогу «i» белгиси жана PLU номери.** Товардын плиткасында «i» белгиси («Толугураак») эми «PLU» белгисин жана «Салмактуу» белгисин жаппайт: алар жанаша турат.
- **Баа белгилерин жана этикеткаларды басуудагы чыпкалар.** Баа белгилерин жана этикеткаларды басууда, «Штрихкоддордо» жана «Текчелерге баа белгилеринде» кампадагыдай чыпкалар пайда болду: «Сатуу бирдиги» (Салмактуу, Даана, Таңгактан даана менен) жана «Бар-жогу» (Түгөнүп баратат, Калдыкта жок). Тандалган товарларды тизмеге бир жолу кошсо болот («Баарын кошуу», бир жолуда 1000ге чейин).
- **Баа белгилеринин бирдиктүү шаблондору.** «Баа белгилерин массалык басып чыгаруу» деген өзүнчө терезе эми жок: анын түрлөрү (жөнөкөй, штрихкоддуу, «Акция», толук, QR менен, «Чарба буюмдары») жалпы редактордун даяр шаблондоруна айланды, ал эми «Басуу» тандалган шаблонду басат — иштөөчү, белгилер боюнча тез, даяр же өзүңүздүкү. Мурунку өз баа белгиңиздин шаблону «Менин шаблондорум» бөлүмүнө которулду («Менин баа белгим (мурунку терезеден)»). Жаңы шаблондордо «Акциянын» түстүү фону, категория сабы жана таңгактын баасы жок.
- **Этикетка редакторундагы бардык шрифттер.** Редактордо «Бардык шрифттер: өлчөм, калың, курсив» тизмеси бар: этикетканын бардык тексттери бир жерден жөндөлөт, анын ичинде штрихкоддун астындагы сандар жана чоң ПЛУ номери.
- **Кассадагы сумма жогоруда.** Маркетплейсте «Кассадагы сумма жогоруда» функциясы бар: башкы экранда азыр тартмада канча накталай акча бар экени көрүнөт. Акысыз, адегенде өчүк турат.
- **Эсептен чыгаруу жана кайра саноо актыларын жокко чыгаруу.** Мындай актыны эми сервер өзү жокко чыгарат. Өткөрүлгөндөн кийин 7 күндүн ичинде жокко чыгарса болот.
- **Тез кабыл алуу серверде.** «Тез кабыл алуу» серверге жазылат жана сайтта, башка кассаларда көрүнөт.
- **Консигнация.** Консигнациялык кирешелер серверде белгиленет, ал эми сатылганы мүмкүн болгон жерде партиялар боюнча эсептелет.
- **Сатып алуулар.** «Минимум боюнча буйрутма» жеткирүүчүлөрдү тезирээк табат. Сменадан тышкары жеткирүүчүгө төлөм компаниянын кассасына жазылат.
- **Маркетплейстеги модулдар.** Ар бир модул эмне кыларын жана айына канча турарын көрүүгө болот. Модулду ээси же администратор баасы көрсөтүлгөн терезеден кийин туташтыра алат.
- **Кызматкерлердин укуктары.** Ээси кызматкердин укуктарын так жөндөй алат. Аракетке тыюу салынса, касса кайсы укук жетишпей турганын жазат.


# English

### What's new

- **Debt without a receipt and paying a debt by amount.** A debt transferred from another program without a receipt is now visible in “Debt payment” as the row “Debt without a receipt (transferred)”. If the client's debt on the server is larger than the receipts in the list cover, or there is only a debt without a receipt, the “Pay the debt by amount” button appears: enter the whole amount or a part, and the server applies it from the oldest debts to the newest. If the server does not accept such a payment, the till says not to take the money and to accept the debt on the NurCRM site.
- **The “i” icon and the PLU number in the catalog.** On a product tile the “i” (“Details”) icon no longer covers the “PLU” badge or the “Weighed” label: they now stand side by side.
- **Filters in price tag and label printing.** Price tag and label printing, “Barcodes” and “Shelf price tags” now have the same filters as the warehouse: “Sale unit” (Weighed, Piece items, Single pieces from a pack) and “Stock” (Running low, Out of stock). The filtered products can be added to the list at once (“Add all”, up to 1000 at a time).
- **One set of price tag templates.** The separate “Bulk price tag printing” window is gone: its styles (simple, with barcode, “Promo”, detailed, with QR, “Hardware”) became ready templates of the single editor, and “Print” prints the chosen template: the working one, quick by ticks, a ready one or your own. Your previous own price tag template was moved to “My templates” (“My price tag (from the old window)”). The new templates have no coloured “Promo” background, no category line and no price per pack.
- **All fonts in the label editor.** The editor has an “All fonts: size, bold, italic” list: every text on the label is set in one place, including the digits under the barcode and the large PLU number.
- **Cash in the till at the top.** The Marketplace has the “Cash in the till at the top” feature: the main screen shows how much cash is in the drawer right now. Free, off by default.
- **Cancelling write-off and recount documents.** The server itself now cancels such a document. It can be cancelled within 7 days of posting.
- **Quick receiving on the server.** “Quick receiving” is recorded on the server and is visible on the website and on other tills.
- **Consignment.** Consignment receipts are marked on the server, and what has been sold is counted by batches where possible.
- **Purchases.** “Order up to minimum” finds suppliers faster. A supplier payment not made from a shift is recorded in the company cashbox.
- **Modules in the Marketplace.** You can see what each module does and how much it costs per month. The owner or an administrator can connect a module, after a window showing the price.
- **Employee permissions.** The owner can set an employee's permissions more precisely. If an action is forbidden, the till says which permission is missing.


# Türkçe

### Yenilikler

- **Fişsiz borç ve borcu tutarla ödeme.** Başka bir programdan fişsiz aktarılan borç artık «Borç ödemesi»nde «Fişsiz borç (aktarılan)» satırı olarak görünür. Müşterinin sunucudaki borcu listedeki fişlerin toplamından büyükse veya yalnızca fişsiz borç varsa «Borcu tutarla öde» düğmesi çıkar: tutarın tamamını veya bir kısmını girin, sunucu eski borçlardan yeniye doğru kendisi dağıtır. Sunucu bu ödemeyi kabul etmezse kasa parayı almamanızı ve borcu NurCRM sitesinde almanızı yazar.
- **Katalogda «i» simgesi ve PLU numarası.** Ürün karosunda «i» («Ayrıntılar») simgesi artık «PLU» rozetini ve «Tartılı» etiketini kapatmıyor: yan yana duruyorlar.
- **Fiyat etiketi ve etiket yazdırmada filtreler.** Fiyat etiketi ve etiket yazdırmada, «Barkodlar»da ve «Raf fiyat etiketleri»nde depodaki gibi filtreler var: «Satış birimi» (Tartılı, Adetli, Paketten tek tek) ve «Stok» (Tükenmek üzere, Stokta yok). Süzülen ürünler listeye tek seferde eklenebilir («Tümünü ekle», bir seferde en fazla 1000).
- **Tek fiyat etiketi şablonları.** Ayrı «Toplu fiyat etiketi yazdırma» penceresi kaldırıldı: oradaki türler (basit, barkodlu, «Kampanya», ayrıntılı, QR'lı, «Hırdavat») ortak düzenleyicinin hazır şablonları oldu; «Yazdır» seçilen şablonu basar: çalışan, işaretlere göre hızlı, hazır veya kendinizinki. Eski kendi fiyat etiketi şablonunuz «Şablonlarım»a taşındı («Fiyat etiketim (eski pencereden)»). Yeni şablonlarda renkli «Kampanya» zemini, kategori satırı ve paket fiyatı yoktur.
- **Etiket düzenleyicide tüm yazılar.** Düzenleyicide «Tüm yazılar: boyut, kalın, italik» listesi var: etiketteki bütün metinler tek yerden ayarlanır; barkodun altındaki rakamlar ve büyük PLU numarası da dahil.
- **Kasadaki tutar üstte.** Marketplace'te «Kasadaki tutar üstte» özelliği var: ana ekranda çekmecede şu anda ne kadar nakit olduğu görünür. Ücretsizdir, varsayılan olarak kapalıdır.
- **Fire ve sayım belgelerinin iptali.** Bu belgeyi artık sunucunun kendisi iptal eder. İşlendikten sonra 7 gün içinde iptal edilebilir.
- **Hızlı mal kabul sunucuda.** «Hızlı mal kabul» sunucuya yazılır; sitede ve diğer kasalarda görünür.
- **Konsinyasyon.** Konsinye girişleri sunucuda işaretlenir; satılan miktar, mümkün olan yerde partilere göre hesaplanır.
- **Satın alma.** «Minimuma göre sipariş» tedarikçileri daha hızlı bulur. Vardiya dışından yapılan tedarikçi ödemesi şirket kasasına yazılır.
- **Marketplace modülleri.** Her modülün ne yaptığı ve aylık ücreti görünür. Modülü sahip veya yönetici, fiyatın gösterildiği pencereden sonra bağlayabilir.
- **Personel yetkileri.** Sahip, bir çalışanın yetkilerini daha ayrıntılı ayarlayabilir. İşlem yasaksa kasa hangi yetkinin eksik olduğunu yazar.


# O'zbekcha

### Yangiliklar

- **Cheksiz qarz va qarzni summa bilan to'lash.** Boshqa dasturdan cheksiz ko'chirilgan qarz endi «Qarz to'lovi»da «Cheksiz qarz (ko'chirilgan)» qatori bo'lib ko'rinadi. Mijozning serverdagi qarzi ro'yxatdagi cheklardan katta bo'lsa yoki faqat cheksiz qarz bo'lsa, «Qarzni summa bilan to'lash» tugmasi chiqadi: summaning hammasini yoki bir qismini kiriting, server uni eski qarzlardan yangisiga qarab o'zi taqsimlaydi. Server bunday to'lovni qabul qilmasa, kassa pulni olmaslikni va qarzni NurCRM saytida qabul qilishni yozadi.
- **Katalogdagi «i» belgisi va PLU raqami.** Tovar plitkasida «i» («Batafsil») belgisi endi «PLU» belgisini va «Tortiladigan» yozuvini yopmaydi: ular yonma-yon turadi.
- **Narx yorlig'i va yorliq chop etishda filtrlar.** Narx yorlig'i va yorliq chop etishda, «Shtrix-kodlar»da va «Peshtaxta narx yorliqlari»da ombordagidek filtrlar paydo bo'ldi: «Sotish birligi» (Vaznli, Donali, Qadoqdan donalab) va «Mavjudlik» (Tugab bormoqda, Mavjud emas). Saralangan tovarlarni ro'yxatga birdaniga qo'shish mumkin («Hammasini qo'shish», bir safarda 1000 tagacha).
- **Yagona narx yorlig'i shablonlari.** Alohida «Narx yorliqlarini ommaviy chop etish» oynasi endi yo'q: undagi turlar (oddiy, shtrix-kodli, «Aksiya», batafsil, QR bilan, «Xo'jalik tovarlari») yagona muharrirning tayyor shablonlariga aylandi, «Chop etish» esa tanlangan shablonni chop etadi: ishchi, belgilar bo'yicha tezkor, tayyor yoki o'zingizniki. Avvalgi o'z narx yorlig'i shabloningiz «Mening shablonlarim»ga ko'chirildi («Mening narx yorlig'im (oldingi oynadan)»). Yangi shablonlarda «Aksiya»ning rangli foni, turkum qatori va qadoq narxi yo'q.
- **Yorliq muharririda barcha shriftlar.** Muharrirda «Barcha shriftlar: o'lcham, qalin, kursiv» ro'yxati bor: yorliqdagi barcha matnlar bir joydan sozlanadi, shu jumladan shtrix-kod ostidagi raqamlar va katta PLU raqami.
- **Kassadagi summa tepada.** Marketpleysda «Kassadagi summa tepada» funksiyasi bor: bosh ekranda hozir qutida qancha naqd pul borligi ko'rinadi. Bepul, boshida o'chirilgan.
- **Hisobdan chiqarish va qayta sanash dalolatnomalarini bekor qilish.** Bunday dalolatnomani endi serverning o'zi bekor qiladi. O'tkazilgandan keyin 7 kun ichida bekor qilish mumkin.
- **Tezkor qabul serverda.** «Tezkor qabul» serverga yoziladi va saytda hamda boshqa kassalarda ko'rinadi.
- **Konsignatsiya.** Konsignatsiya kirimlari serverda belgilanadi, sotilgani esa imkoni bor joyda partiyalar bo'yicha hisoblanadi.
- **Xaridlar.** «Minimum bo'yicha buyurtma» yetkazib beruvchilarni tezroq topadi. Smenadan tashqari yetkazib beruvchiga to'lov kompaniya kassasiga yoziladi.
- **Marketpleysdagi modullar.** Har bir modul nima qilishi va oyiga qancha turishi ko'rinadi. Modulni egasi yoki administrator narx ko'rsatilgan oynadan keyin ulashi mumkin.
- **Xodimlar huquqlari.** Egasi xodim huquqlarini aniqroq sozlashi mumkin. Amal taqiqlangan bo'lsa, kassa qaysi huquq yetishmasligini yozadi.
