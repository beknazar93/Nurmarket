## v1.18.5

Склад: ревизия вслепую, заказ по минимуму, быстрая приёмка, отмена актов, консигнация; чек с неизвестным исходом после обрыва связи, понятные ошибки, способ оплаты отдельного долга.

Файлы для установки:

- `NurMarketKassa-win-Setup.exe` — касса для Windows (при первом запуске спросит, ставить ли программу владельца).
- Linux — `nurmarket-kassa-linux-x64-1.18.5.tar.gz`; Android — `nurmarket-kassa-android-1.18.5.apk`.

Обновление не сбрасывает ваши настройки и данные. На Android и Linux часть пунктов, относящихся к программе владельца и Windows, может отсутствовать.

---


# Русский

### Что нового

- **Чек с неизвестным исходом.** Если связь оборвалась в момент отправки чека и касса не знает, принял ли его сервер, такой чек помечается «Исход неизвестен — сверьте с сайтом» и не отправляется второй раз вслепую. Сверьте его с «Продажами» на сайте и отметьте «Проведён на сервере» или отправьте заново. При закрытии смены касса предупреждает о таких чеках и о чеках, которые сервер отклонил после оплаты: называет их число и сумму.
- **Понятные сообщения об ошибках.** В смене, оплате долга и «Некорректных чеках» вместо технического текста касса пишет, что случилось и что делать, например: нет связи или сервер не ответил вовремя. Подробности по-прежнему сохраняются в журнале для техподдержки.
- **Оплата долга: способ оплаты.** Когда в «Оплате долга» нажимаете «Оплатить» у отдельной строки (чека), касса спрашивает способ: «Наличные», «Безнал» или «Смешанно». Если список долгов не загрузился, есть кнопка «Повторить».
- **Ревизия вслепую (по настройке).** В Настройки → Операции можно включить «Ревизию вслепую». Тогда кассир при пересчёте склада не видит учётный остаток, разницу и деньги по расхождению, а остатки на вкладке «Склад» скрыты, пока идёт ревизия. Расхождения открываются после PIN или бейджа владельца либо администратора. По умолчанию выключено; настройка общая для всех касс магазина.
- **Заказ поставщику по минимальному остатку.** В «Закупках» кнопка «Ниже минимума» собирает товары, остаток которых ниже «Минимального остатка» в карточке, считает, сколько заказать до минимума, и раскладывает по поставщикам. Количество можно изменить; заказ сохраняется во вкладке «Заказы поставщикам».
- **Быстрая приёмка одной суммой.** В «Закупках» кнопка «Быстрая приёмка» записывает приход одной суммой, без строк товара: выберите поставщика, введите сумму и способ оплаты (из кассы компании, из ящика смены, частично или в долг). Остатки товаров не меняются. Документ хранится в журнале закупок на этом компьютере; долг поставщику и расход видны на всех кассах и на сайте.
- **Отмена актов списания и ревизии.** Владелец и администратор могут отменить проведённый акт списания или ревизии: касса проводит обратный акт с причиной, а исходный акт не удаляется. Если после акта товар уже продан и отмена увела бы остаток в минус, отмена не проводится — показан список таких товаров. Кассир отменять акты не может.
- **Консигнация: товар на реализации.** В «Закупках» кнопка «Консигнация» показывает товар от поставщика, взятый на реализацию: сколько получено, продано и осталось. Владелец или администратор может начислить долг поставщику за проданное по мере продажи и вернуть непроданное. Журнал консигнации хранится на этом компьютере; долг и возврат записываются на сервер.
- **Мастер первого запуска.** В конце мастера есть список «Первые 7 шагов» с галочками: вид магазина, принтер чеков, весы, три товара, учебная продажа, открытие смены и первая настоящая продажа. Пока нужное действие не сделано, главная жёлтая кнопка — само действие, а «Пропустить» — запасная.
- **«Сенсорный» вид: жёлтый акцент.** Главная кнопка («Оплатить») и выбранные вкладки в «Сенсорном» виде стали фирменного жёлтого цвета, как в остальных видах (раньше были синими).
- **Исправления интерфейса.** «Приёмка» на малом экране прячет редкие поля, чтобы поместились главные; в «Финансах» убрана вертикальная линия через «Повторить»; в боковом меню владельца на сенсорном экране есть подписи под значками; очистка памяти в программе владельца больше не прерывает ввод.


# Кыргызча

### Эмнелер жаңы

- **Натыйжасы белгисиз чек.** Чек жөнөтүлүп жатканда байланыш үзүлүп, сервер аны кабыл алды-алган жокпу — касса билбей калса, мындай чекке «Натыйжасы белгисиз — сайт менен салыштырыңыз» деген белги коюлат жана ал сокур түрдө экинчи жолу жөнөтүлбөйт. Аны сайттагы «Сатуулар» менен салыштырып, «Серверде өткөрүлгөн» деп белгилеңиз же кайра жөнөтүңүз. Сменаны жапканда касса мындай чектер жана төлөмдөн кийин сервер четке каккан чектер тууралуу эскертет: алардын санын жана суммасын айтат.
- **Түшүнүктүү ката билдирүүлөрү.** Сменада, карызды төлөөдө жана «Туура эмес чектерде» техникалык текст ордуна касса эмне болгонун жана эмне кылуу керектигин жазат, мисалы: байланыш жок же сервер убагында жооп берген жок. Майда-чүйдөсү мурдагыдай эле техкызматка арналган журналда сакталат.
- **Карызды төлөө: төлөм ыкмасы.** «Карызды төлөөдө» өзүнчө саптын (чектин) жанындагы «Төлөө» баскычын бассаңыз, касса төлөм ыкмасын сурайт: «Накталай», «Накталай эмес» же «Аралаш». Карыздар тизмеси жүктөлбөсө, «Кайталоо» баскычы бар.
- **Сокур ревизия (жөндөө боюнча).** Жөндөөлөр → Операциялар бөлүмүндө «Сокур ревизияны» күйгүзсө болот. Анда кассир кампаны кайра санаганда эсептик калдыкты, айырманы жана айырма боюнча акчаны көрбөйт, ал эми «Склад» өтмөгүндөгү калдыктар ревизия жүрүп жатканда жашырылат. Айырмалар ээсинин же администратордун PIN-кодунан же бейджинен кийин ачылат. Демейде өчүк; жөндөө дүкөндүн бардык кассасында бирдей.
- **Минималдуу калдык боюнча жеткирүүчүгө заказ.** «Сатып алуулар» бөлүмүндөгү «Минимумдан төмөн» баскычы карточкадагы «Минималдуу калдыктан» аз калган товарларды чогултат, минимумга чейин канчадан заказ берүү керектигин эсептейт жана жеткирүүчүлөр боюнча бөлөт. Санын өзгөртсө болот; заказ «Жеткирүүчүлөргө заказдар» өтмөгүндө сакталат.
- **Тез кабыл алуу бир сумма менен.** «Сатып алуулар» бөлүмүндөгү «Тез кабыл алуу» баскычы кирүүнү товар саптарысыз, бир сумма менен жазат: жеткирүүчүнү тандап, сумманы жана төлөм ыкмасын киргизиңиз (компаниянын кассасынан, смена ящигинен, жарым-жартылай же карызга). Товар калдыктары өзгөрбөйт. Документ ушул компьютердеги сатып алуулар журналында сакталат; жеткирүүчүгө карыз жана чыгым бардык кассаларда жана сайтта көрүнөт.
- **Эсептен чыгаруу жана ревизия актыларын жокко чыгаруу.** Ээси жана администратор өткөрүлгөн эсептен чыгаруу же ревизия актысын жокко чыгара алат: касса себеби менен тескери акт өткөрөт, баштапкы акт өчүрүлбөйт. Актыдан кийин товар сатылып калып, жокко чыгаруу калдыкты минуска чыгарса, жокко чыгаруу өткөрүлбөйт — мындай товарлардын тизмеси көрсөтүлөт. Кассир актыларды жокко чыгара албайт.
- **Консигнация: сатууга алынган товар.** «Сатып алуулар» бөлүмүндөгү «Консигнация» баскычы жеткирүүчүдөн сатууга алынган товарды көрсөтөт: канча алынган, сатылган жана калган. Ээси же администратор сатылганы үчүн жеткирүүчүгө карызды сатылган сайын эсептей алат жана сатылбаганын кайтарат. Консигнация журналы ушул компьютерде сакталат; карыз жана кайтаруу серверге жазылат.
- **Биринчи ишке түшүрүү устасы.** Устанын аягында белгилери бар «Алгачкы 7 кадам» тизмеси бар: дүкөндүн түрү, чек принтери, таразалар, үч товар, окуу сатуусу, сменаны ачуу жана алгачкы чыныгы сатуу. Керектүү иш аткарылмайынча башкы сары баскыч — ошол иштин өзү, «Өткөрүп жиберүү» — запастагы вариант.
- **«Сенсордук» көрүнүш: сары акцент.** «Сенсордук» көрүнүштө башкы баскыч («Төлөө») жана тандалган өтмөктөр башка көрүнүштөрдөгүдөй фирмалык сары түскө өттү (мурун көк болчу).
- **Интерфейстеги оңдоолор.** Кичине экрандагы «Кабыл алууда» сейрек талаалар жашырылып, башкылары батат; «Финансыда» «Кайталоону» кесип өткөн тик сызык алынды; сенсордук экрандагы ээсинин каптал менюсунда белгилердин астында жазуулар бар; ээсинин программасында эсти тазалоо киргизүүнү бөлбөйт.


# English

### What's new

- **Receipts with an unknown outcome.** If the connection drops while a receipt is being sent and the till does not know whether the server accepted it, the receipt is marked “Outcome unknown — check the website” and is not blindly sent a second time. Compare it with “Sales” on the website and mark it “Posted on the server” or send it again. When you close the shift, the till warns about such receipts and about receipts the server rejected after payment, and shows their number and total.
- **Clear error messages.** In the shift, in debt payment and in “Irregular receipts” the till now says what happened and what to do instead of showing technical text, for example: no connection or the server did not answer in time. The details are still saved in the log for technical support.
- **Debt payment: choosing the method.** When you press “Pay” on a single row (receipt) in “Debt payment”, the till asks for the method: “Cash”, “Non-cash” or “Mixed”. If the debt list did not load, there is a “Retry” button.
- **Blind stocktake (optional setting).** In Settings → Operations you can turn on “Blind stocktake”. Then the cashier does not see the book quantity, the difference or the money for the discrepancy while counting, and stock on the “Warehouse” tab is hidden while the stocktake is in progress. Discrepancies open after the PIN or badge of the owner or an administrator. Off by default; the setting is shared by all tills of the store.
- **Supplier order by minimum stock.** In “Purchases” the “Below minimum” button collects the products whose stock is below the “Minimum stock” of the product card, works out how much to order up to the minimum and groups them by supplier. You can change the quantities; the order is saved in the “Supplier orders” tab.
- **Quick receiving with a single sum.** In “Purchases” the “Quick receiving” button records a delivery as one sum, without product lines: choose the supplier, enter the sum and the payment method (from the company cash desk, from the shift drawer, partly, or on debt). Product stock does not change. The document is kept in the purchase log on this computer; the debt to the supplier and the expense are visible on all tills and on the website.
- **Cancelling write-off and stocktake acts.** The owner and an administrator can cancel a posted write-off or stocktake act: the till posts a reverse act with a reason, and the original act is not deleted. If a product has already been sold after the act and the cancellation would push its stock below zero, the cancellation is not posted and the list of such products is shown. A cashier cannot cancel acts.
- **Consignment: goods on sale.** In “Purchases” the “Consignment” button shows goods taken from a supplier on consignment: how much was received, sold and is left. The owner or an administrator can charge the debt to the supplier for what has been sold, as it sells, and return the unsold goods. The consignment log is kept on this computer; the debt and the return are recorded on the server.
- **First-run wizard.** At the end of the wizard there is a “First 7 steps” checklist: store type, receipt printer, scales, three products, a training sale, opening the shift and the first real sale. Until the needed action is done, the main yellow button is the action itself and “Skip” is the secondary one.
- **“Touch” look: yellow accent.** In the “Touch” look the main button (“Pay”) and the selected tabs are now the brand yellow, like in the other looks (they used to be blue).
- **Interface fixes.** “Receiving” on a small screen hides the rarely used fields so the main ones fit; in “Finance” the vertical line across “Retry” is gone; the owner side menu on a touch screen has labels under the icons; memory cleanup in the owner program no longer interrupts typing.


# Türkçe

### Yenilikler

- **Sonucu belirsiz fişler.** Fiş gönderilirken bağlantı koparsa ve kasa sunucunun fişi kabul edip etmediğini bilmiyorsa, fiş «Sonuç belirsiz — siteyle karşılaştırın» olarak işaretlenir ve körü körüne ikinci kez gönderilmez. Fişi sitedeki «Satışlar» ile karşılaştırıp «Sunucuda işlendi» olarak işaretleyin veya yeniden gönderin. Vardiyayı kapatırken kasa bu tür fişler ve ödemeden sonra sunucunun reddettiği fişler hakkında uyarır: sayılarını ve tutarlarını gösterir.
- **Anlaşılır hata mesajları.** Vardiyada, borç ödemesinde ve «Düzensiz fişler»de kasa teknik metin yerine ne olduğunu ve ne yapılacağını yazar, örneğin: bağlantı yok veya sunucu zamanında yanıt vermedi. Ayrıntılar teknik destek için günlükte kaydedilmeye devam eder.
- **Borç ödemesi: ödeme yöntemi seçimi.** «Borç ödemesi»nde tek bir satırın (fişin) yanındaki «Öde» düğmesine bastığınızda kasa yöntemi sorar: «Nakit», «Nakitsiz» veya «Karma». Borç listesi yüklenmediyse «Tekrar dene» düğmesi vardır.
- **Kör sayım (ayara bağlı).** Ayarlar → İşlemler bölümünde «Kör sayım» açılabilir. Bu durumda kasiyer sayım sırasında kayıtlı stoğu, farkı ve fark tutarını görmez; «Depo» sekmesindeki stoklar da sayım sürerken gizlenir. Farklar, sahibin veya yöneticinin PIN'i ya da rozetiyle açılır. Varsayılan olarak kapalıdır; ayar mağazanın tüm kasalarında ortaktır.
- **Minimum stoğa göre tedarikçi siparişi.** «Alımlar»da «Minimumun altında» düğmesi, stoğu kartındaki «Minimum stok»un altına düşen ürünleri toplar, minimuma kadar ne kadar sipariş edileceğini hesaplar ve tedarikçilere göre gruplar. Miktarlar değiştirilebilir; sipariş «Tedarikçi siparişleri» sekmesine kaydedilir.
- **Tek tutarla hızlı mal kabul.** «Alımlar»da «Hızlı mal kabul» düğmesi girişi ürün satırları olmadan tek tutar olarak kaydeder: tedarikçiyi seçin, tutarı ve ödeme yöntemini girin (şirket kasasından, vardiya çekmecesinden, kısmen veya borca). Ürün stokları değişmez. Belge bu bilgisayardaki alım günlüğünde saklanır; tedarikçiye borç ve gider tüm kasalarda ve sitede görünür.
- **Silme ve sayım belgelerinin iptali.** Sahip ve yönetici, işlenmiş bir silme veya sayım belgesini iptal edebilir: kasa nedeniyle birlikte ters belge işler, asıl belge silinmez. Belgeden sonra ürün satılmışsa ve iptal stoğu eksiye düşürecekse, iptal yapılmaz — bu ürünlerin listesi gösterilir. Kasiyer belgeleri iptal edemez.
- **Konsinyasyon: satışa alınan ürünler.** «Alımlar»da «Konsinyasyon» düğmesi tedarikçiden satışa alınan ürünleri gösterir: ne kadar alındı, satıldı ve kaldı. Sahip veya yönetici, satıldıkça satılanlar için tedarikçiye borç işleyebilir ve satılmayanı iade edebilir. Konsinyasyon günlüğü bu bilgisayarda saklanır; borç ve iade sunucuya kaydedilir.
- **İlk çalıştırma sihirbazı.** Sihirbazın sonunda işaretli bir «İlk 7 adım» listesi vardır: mağaza türü, fiş yazıcısı, teraziler, üç ürün, eğitim satışı, vardiya açma ve ilk gerçek satış. Gerekli işlem yapılana kadar ana sarı düğme işlemin kendisidir, «Atla» ise ikincil düğmedir.
- **«Dokunmatik» görünüm: sarı vurgu.** «Dokunmatik» görünümde ana düğme («Öde») ve seçili sekmeler, diğer görünümlerdeki gibi marka sarısı oldu (eskiden maviydi).
- **Arayüz düzeltmeleri.** Küçük ekranda «Mal kabul» seyrek kullanılan alanları gizler, böylece asıl alanlar sığar; «Finans»ta «Tekrar dene»nin üzerinden geçen dikey çizgi kaldırıldı; dokunmatik ekranda sahip yan menüsünde simgelerin altında etiketler var; sahip programında bellek temizliği artık yazmayı kesmiyor.


# O'zbekcha

### Yangiliklar

- **Natijasi noma'lum chek.** Chek yuborilayotganda aloqa uzilib, kassa server uni qabul qilganini bilmasa, bunday chek «Natijasi noma'lum — sayt bilan solishtiring» deb belgilanadi va ko'r-ko'rona ikkinchi marta yuborilmaydi. Uni saytdagi «Sotuvlar» bilan solishtirib, «Serverda o'tkazilgan» deb belgilang yoki qayta yuboring. Smenani yopishda kassa bunday cheklar va to'lovdan keyin server rad etgan cheklar haqida ogohlantiradi: ularning soni va summasini aytadi.
- **Tushunarli xato xabarlari.** Smenada, qarz to'lovida va «Noto'g'ri cheklar»da kassa texnik matn o'rniga nima bo'lganini va nima qilish kerakligini yozadi, masalan: aloqa yo'q yoki server o'z vaqtida javob bermadi. Tafsilotlar avvalgidek texnik yordam uchun jurnalda saqlanadi.
- **Qarz to'lovi: to'lov usulini tanlash.** «Qarz to'lovi»da alohida qator (chek) yonidagi «To'lash» tugmasini bossangiz, kassa usulni so'raydi: «Naqd», «Naqd pulsiz» yoki «Aralash». Qarzlar ro'yxati yuklanmasa, «Qayta urinish» tugmasi bor.
- **Ko'r inventarizatsiya (sozlama bo'yicha).** Sozlamalar → Operatsiyalar bo'limida «Ko'r inventarizatsiya»ni yoqish mumkin. Unda kassir sanash paytida hisobdagi qoldiqni, farqni va farq bo'yicha pulni ko'rmaydi, «Ombor» yorlig'idagi qoldiqlar ham inventarizatsiya davomida yashiriladi. Farqlar egasi yoki administratorning PIN-kodi yoki beyjidan keyin ochiladi. Odatda o'chirilgan; sozlama do'konning barcha kassalarida umumiy.
- **Minimal qoldiq bo'yicha yetkazib beruvchiga buyurtma.** «Xaridlar»dagi «Minimumdan past» tugmasi kartochkadagi «Minimal qoldiq»dan kam qolgan tovarlarni yig'adi, minimumgacha qancha buyurtma berish kerakligini hisoblaydi va yetkazib beruvchilar bo'yicha taqsimlaydi. Miqdorni o'zgartirish mumkin; buyurtma «Yetkazib beruvchilarga buyurtmalar» yorlig'ida saqlanadi.
- **Bitta summa bilan tezkor qabul.** «Xaridlar»dagi «Tezkor qabul» tugmasi kirimni tovar qatorlarisiz, bitta summa bilan yozadi: yetkazib beruvchini tanlang, summa va to'lov usulini kiriting (kompaniya kassasidan, smena g'aznasidan, qisman yoki qarzga). Tovar qoldiqlari o'zgarmaydi. Hujjat shu kompyuterdagi xaridlar jurnalida saqlanadi; yetkazib beruvchiga qarz va xarajat barcha kassalarda va saytda ko'rinadi.
- **Hisobdan chiqarish va inventarizatsiya aktlarini bekor qilish.** Egasi va administrator o'tkazilgan hisobdan chiqarish yoki inventarizatsiya aktini bekor qila oladi: kassa sabab ko'rsatilgan teskari akt o'tkazadi, asl akt o'chirilmaydi. Aktdan keyin tovar sotilgan bo'lsa va bekor qilish qoldiqni minusga tushirsa, bekor qilish o'tkazilmaydi — bunday tovarlar ro'yxati ko'rsatiladi. Kassir aktlarni bekor qila olmaydi.
- **Konsignatsiya: sotuvga olingan tovar.** «Xaridlar»dagi «Konsignatsiya» tugmasi yetkazib beruvchidan sotuvga olingan tovarni ko'rsatadi: qancha olingan, sotilgan va qolgan. Egasi yoki administrator sotilgani uchun yetkazib beruvchiga qarzni sotilgan sari hisoblashi va sotilmaganini qaytarishi mumkin. Konsignatsiya jurnali shu kompyuterda saqlanadi; qarz va qaytarish serverga yoziladi.
- **Birinchi ishga tushirish ustasi.** Usta oxirida belgilari bor «Birinchi 7 qadam» ro'yxati bor: do'kon turi, chek printeri, tarozilar, uchta tovar, o'quv sotuvi, smenani ochish va birinchi haqiqiy sotuv. Kerakli ish bajarilmaguncha asosiy sariq tugma — shu ishning o'zi, «O'tkazib yuborish» esa ikkinchi darajali.
- **«Sensorli» ko'rinish: sariq urg'u.** «Sensorli» ko'rinishda asosiy tugma («To'lash») va tanlangan yorliqlar boshqa ko'rinishlardagidek firma sariq rangiga o'tdi (avval ko'k edi).
- **Interfeys tuzatishlari.** Kichik ekrandagi «Qabul»da kam ishlatiladigan maydonlar yashiriladi, asosiylari sig'adi; «Moliya»da «Qayta urinish»dan o'tgan vertikal chiziq olib tashlandi; sensorli ekranda egasining yon menyusida belgilar ostida yozuvlar bor; egasi dasturida xotirani tozalash endi yozishni to'xtatmaydi.
