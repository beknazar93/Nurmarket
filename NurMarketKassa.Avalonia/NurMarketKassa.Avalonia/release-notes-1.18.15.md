## v1.18.15

Долгом можно поделиться с клиентом, переводы между кассами, исправления по сменам, тушам и печати чеков.

**Важно: продажа в минус теперь выключена по умолчанию.** Если она вам нужна, включите: Настройки → Операции → «Продавать товар без остатка (в минус)».

Windows: установка — `NurMarketKassa-win-Setup.exe`; касса 1.18.9 и новее обновится сама (при выходе или после закрытия смены), более старые — через Настройки → Обновления.

Обновление не сбрасывает ваши настройки, данные и настроенные весы. Исключение — переключатель продажи в минус (см. выше).

---

# Русский

### Что нового

- **Продажа в минус теперь выключена по умолчанию.** Если она вам нужна, включите: Настройки → Операции → «Продавать товар без остатка (в минус)». Включить может владелец или администратор.
- **Поделиться долгом с клиентом.** Значок рядом с именем клиента в «Долгах» и «Клиентах»: отправьте один чек, несколько или общую сумму долга в WhatsApp, Telegram или скопируйте текст.
- **PIN владельца на продажу в минус.** По желанию кассир продаёт сверх остатка только по PIN владельца или администратора (Настройки → Операции). Если PIN не задан, касса не будет просить несуществующий код, а объяснит, что сделать.
- **Старые чеки без лишних преград.** Чеки старше 7 суток отправляются без PIN, если PIN владельца не задан.
- **Смена и наличные.** Внесения, изъятия и закрытие смены больше не застревают в очереди без объяснения: видна причина отказа и есть кнопка «Повторить».
- **Касса Плюс: переводы и запреты продажи.** Переводы денег между кассами и в сейф, запреты продажи 18+ и по часам. Отметка «18+» у товара берётся с сервера.
- **Тариф «Старт».** Модули, включённые вашей компании, открываются, а в тарифе показывается ваша настоящая цена.
- **Мясной отдел и туши.** Можно указывать вес каждой части, остаток проверяется одинаково при добавлении в чек и перед оплатой, ошибки объясняются понятно.
- **Чековый принтер.** Принтер, подключённый через WinUSB (например, Xprinter), больше не теряет начало чека; название магазина в текстовом чеке — по центру.
- **Владельцу.** Плитка «Кассы» — какие кассы на связи и где старая версия; сезонность по месяцам; свой выбор колонок в списках; итоги по дням в чеках.
- **Точнее деньги и количество.** Числа с запятой («450,5») везде читаются правильно; исправлены возвраты поставщику, в том числе весового товара.
- **Легче для компьютера и интернета.** Касса реже обращается к серверу и меньше занимает память при долгой работе и смене кассиров.

# Кыргызча

### Эмнелер жаңы

- **Минуска сатуу эми демейки боюнча өчүрүлгөн.** Сизге керек болсо, күйгүзүңүз: Жөндөөлөр → Операциялар → «Калдыксыз товарды сатуу (минуска)». Ээси же администратор гана күйгүзө алат.
- **Карызды кардар менен бөлүшүү.** «Карыздарда» жана «Кардарларда» кардардын атынын жанында белги бар: бир чекти, бир нечесин же карыздын жалпы суммасын WhatsApp, Telegram аркылуу жөнөтүңүз же текстти көчүрүңүз.
- **Минуска сатууга ээсинин PIN коду.** Кааласаңыз, кассир калдыктан ашык товарды ээсинин же администратордун PIN коду менен гана сатат (Жөндөөлөр → Операциялар). PIN коюлбаса, касса жок кодду сурабайт, эмне кылуу керектигин түшүндүрөт.
- **Эски чектер ашыкча тоскоолдуксуз.** Ээсинин PIN коду коюлбаса, 7 суткадан эски чектер PIN кодсуз жөнөтүлөт.
- **Смена жана накталай акча.** Акча салуу, алуу жана сменаны жабуу эми кезекте түшүндүрмөсүз калып калбайт: баш тартуунун себеби көрүнөт жана «Кайталоо» баскычы бар.
- **Касса Плюс: которуулар жана сатууга тыюу.** Кассалар ортосунда жана сейфке акча которуу, 18+ жана саат боюнча сатууга тыюу салуу. Товардагы «18+» белгиси серверден алынат.
- **«Старт» тарифи.** Компанияңызга күйгүзүлгөн модулдар ачылат, тарифте болсо сиздин чыныгы баа көрсөтүлөт.
- **Эт бөлүмү жана союштар.** Ар бир бөлүктүн салмагын көрсөтүүгө болот, калдык чекке кошкондо да, төлөө алдында да бирдей текшерилет, каталар түшүнүктүү айтылат.
- **Чек принтери.** WinUSB аркылуу туташкан принтер (мисалы, Xprinter) эми чектин башын жоготпойт; тексттик чекте дүкөндүн аты ортодо турат.
- **Ээсине.** «Кассалар» плиткасы — кайсы кассалар байланышта жана кайсынысында эски версия; айлар боюнча мезгилдүүлүк; тизмелерде өз мамычаларыңызды тандоо; чектерде күндөр боюнча жыйынтык.
- **Акча жана сан тагыраак.** Үтүрлүү сандар («450,5») бардык жерде туура окулат; жеткирүүчүгө кайтаруулар, анын ичинде таразалуу товарды кайтаруу оңдолду.
- **Компьютерге жана интернетке жеңилирээк.** Касса серверге азыраак кайрылат жана узак иштегенде, кассир алмашканда эс тутумду азыраак ээлейт.

# English

### What's new

- **Selling into negative stock is now off by default.** If you need it, turn it on: Settings → Operations → “Sell products without stock (into negative)”. Only the owner or an administrator can turn it on.
- **Share a debt with the customer.** An icon next to the customer's name in “Debts” and “Customers”: send one receipt, several or the total debt via WhatsApp or Telegram, or copy the text.
- **Owner's PIN for selling into negative.** If you want, the cashier can sell beyond stock only with the owner's or administrator's PIN (Settings → Operations). If no PIN is set, the till will not ask for a code that does not exist and will explain what to do.
- **Old receipts without extra hurdles.** Receipts older than 7 days are sent without a PIN if the owner has not set one.
- **Shift and cash.** Cash in, cash out and shift closing no longer get stuck in the queue without explanation: you see why it was refused and there is a “Retry” button.
- **Till Plus: transfers and sales restrictions.** Money transfers between tills and to the safe, sales restrictions for 18+ and by hours. The product's “18+” mark comes from the server.
- **“Start” plan.** Modules enabled for your company now open, and your real price is shown for your plan.
- **Meat counter and carcasses.** You can enter the weight of each part, stock is checked the same way when adding to the receipt and before payment, and errors are explained clearly.
- **Receipt printer.** A printer connected via WinUSB (for example, Xprinter) no longer loses the beginning of the receipt; the shop name on a text receipt is centred.
- **For the owner.** The “Tills” tile — which tills are online and where the version is old; seasonality by month; your own choice of list columns; daily totals in receipts.
- **More accurate money and quantities.** Numbers with a comma (“450,5”) are read correctly everywhere; returns to suppliers are fixed, including goods sold by weight.
- **Lighter on the computer and internet.** The till contacts the server less often and uses less memory during long work and cashier changes.

# Türkçe

### Yenilikler

- **Eksiye satış artık varsayılan olarak kapalı.** Gerekiyorsa açın: Ayarlar → İşlemler → «Stoksuz ürün sat (eksiye)». Yalnızca sahip veya yönetici açabilir.
- **Borcu müşteriyle paylaşın.** «Borçlar» ve «Müşteriler»de müşteri adının yanındaki simge: tek fişi, birkaç fişi veya toplam borcu WhatsApp ya da Telegram ile gönderin veya metni kopyalayın.
- **Eksiye satış için sahip PIN'i.** İsterseniz kasiyer stoktan fazlasını yalnızca sahip veya yönetici PIN'i ile satar (Ayarlar → İşlemler). PIN belirlenmemişse kasa olmayan bir kodu istemez, ne yapılacağını açıklar.
- **Eski fişlerde gereksiz engel yok.** Sahip PIN'i belirlenmemişse 7 günden eski fişler PIN'siz gönderilir.
- **Vardiya ve nakit.** Para giriş-çıkışı ve vardiya kapatma artık açıklama olmadan kuyrukta takılmaz: ret nedeni görünür ve «Tekrarla» düğmesi vardır.
- **Kasa Plus: transferler ve satış yasakları.** Kasalar arasında ve kasaya (emanet) para transferi, 18+ ve saate göre satış yasağı. Ürünün «18+» işareti sunucudan alınır.
- **«Start» tarifesi.** Şirketiniz için açılan modüller artık çalışır ve tarifenizde gerçek fiyatınız gösterilir.
- **Et reyonu ve karkaslar.** Her parçanın ağırlığı girilebilir, stok fişe eklerken ve ödemeden önce aynı şekilde kontrol edilir, hatalar anlaşılır açıklanır.
- **Fiş yazıcısı.** WinUSB ile bağlı yazıcı (örneğin Xprinter) artık fişin başını kaybetmez; metin fişinde mağaza adı ortalanır.
- **Sahip için.** «Kasalar» kutucuğu — hangi kasalar bağlı, hangisinde sürüm eski; aylara göre mevsimsellik; listelerde kendi sütun seçiminiz; fişlerde günlük toplamlar.
- **Para ve miktarlar daha doğru.** Virgüllü sayılar («450,5») her yerde doğru okunur; tartılı ürünler dahil tedarikçiye iadeler düzeltildi.
- **Bilgisayara ve internete daha az yük.** Kasa sunucuya daha seyrek bağlanır; uzun çalışmada ve kasiyer değişiminde daha az bellek kullanır.

# O'zbekcha

### Nima yangi

- **Minusga sotish endi sukut bo'yicha o'chirilgan.** Agar kerak bo'lsa, yoqing: Sozlamalar → Operatsiyalar → «Qoldiqsiz mahsulotni sotish (minusga)». Faqat egasi yoki administrator yoqa oladi.
- **Qarzni mijoz bilan ulashish.** «Qarzlar» va «Mijozlar»da mijoz ismi yonidagi belgi: bitta chek, bir nechta chek yoki umumiy qarz summasini WhatsApp yoki Telegram orqali yuboring yoki matnni nusxalang.
- **Minusga sotish uchun egasining PIN kodi.** Xohlasangiz, kassir qoldiqdan ortiq tovarni faqat egasi yoki administrator PIN kodi bilan sotadi (Sozlamalar → Operatsiyalar). PIN o'rnatilmagan bo'lsa, kassa mavjud bo'lmagan kodni so'ramaydi, nima qilish kerakligini tushuntiradi.
- **Eski cheklar ortiqcha to'siqsiz.** Egasining PIN kodi o'rnatilmagan bo'lsa, 7 kundan eski cheklar PIN kodsiz yuboriladi.
- **Smena va naqd pul.** Pul kiritish, olish va smenani yopish endi izohsiz navbatda qolib ketmaydi: rad etish sababi ko'rinadi va «Takrorlash» tugmasi bor.
- **Kassa Plus: o'tkazmalar va sotish taqiqlari.** Kassalar o'rtasida va seyfga pul o'tkazish, 18+ va soat bo'yicha sotishni taqiqlash. Tovardagi «18+» belgisi serverdan olinadi.
- **«Start» tarifi.** Kompaniyangizga yoqilgan modullar ochiladi, tarifda esa haqiqiy narxingiz ko'rsatiladi.
- **Go'sht bo'limi va tushalar.** Har bir qismning vaznini kiritish mumkin, qoldiq chekka qo'shishda ham, to'lovdan oldin ham bir xil tekshiriladi, xatolar tushunarli aytiladi.
- **Chek printeri.** WinUSB orqali ulangan printer (masalan, Xprinter) endi chekning boshini yo'qotmaydi; matnli chekda do'kon nomi o'rtada turadi.
- **Egasiga.** «Kassalar» plitkasi — qaysi kassalar aloqada va qaysinisida versiya eski; oylar bo'yicha mavsumiylik; ro'yxatlarda o'z ustunlaringizni tanlash; cheklarda kunlik yakunlar.
- **Pul va miqdor aniqroq.** Vergulli sonlar («450,5») hamma joyda to'g'ri o'qiladi; yetkazib beruvchiga qaytarishlar, jumladan tarozida sotiladigan tovar qaytarilishi tuzatildi.
- **Kompyuter va internetga yengilroq.** Kassa serverga kamroq murojaat qiladi, uzoq ishlaganda va kassir almashganda xotirani kamroq egallaydi.
