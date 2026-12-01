## v1.18.2

**ТЕСТОВАЯ ВЕРСИЯ — проверка перед выпуском клиентам.** Сынамык версия — кардарларга чыгаруудан мурун текшерүү. Test version — checked before release to customers.

Оплата не ждёт сервер: если связь медленная или сервера нет, чек оформляется сразу, а отправка идёт в фоне. Всё из 1.18.1 сохраняется.

Файлы для установки:

- `NurMarketKassa-win-Setup.exe` — касса (при первом запуске спросит, ставить ли программу владельца).
- Linux — `nurmarket-kassa-linux-x64-1.18.2.tar.gz`; Android — `nurmarket-kassa-android-1.18.2.apk`.

Обновление не меняет ваши настройки.

---

# Русский

### Что нового

- **Оплата не ждёт сервер.** Если связь медленная или сервера нет, чек оформляется сразу (ожидание ответа сервера — не дольше 2 секунд), а отправка идёт в фоне с тем же ключом, поэтому продажа не задваивается. Так работают наличные, безнал, смешанная оплата и «в долг». Ответ «сервер занят» больше не задаёт вопросов кассиру — чек сразу встаёт в очередь отправки.
- **Денежный ящик и печать.** Ящик открывается сразу после записи чека, а не после печати; ссылка для QR электронного чека ждётся не больше секунды (не успела — чек печатается без QR). Сеть печати больше не держит очередь принтера. Фискальный чек eKassa работает как раньше.
- **Быстрее перед окном оплаты.** Сверка смены с сервером ждёт не больше секунды; перечитывание прав кассира — только если в чеке есть строки ниже закупки.

# Кыргызча

### Эмнелер жаңы

- **Төлөм серверди күтпөйт.** Байланыш жай болсо же сервер жок болсо, чек дароо түзүлөт (серверден жооп күтүү 2 секунддан ашпайт), ал эми жөнөтүү фондо ошол эле ачкыч менен жүрөт, ошондуктан сатуу эки эселенбейт. Накталай, накталай эмес, аралаш төлөм жана «карызга» ушундай иштейт. «Сервер бош эмес» деген жооп кассирге суроо бербейт — чек дароо жөнөтүү кезегине коюлат.
- **Акча суурмасы жана басып чыгаруу.** Суурма чекти жазгандан кийин дароо ачылат, басып чыгаргандан кийин эмес; электрондук чектин QR шилтемеси бир секунддан ашык күтүлбөйт (үлгүрбөсө — чек QR жок басылат). Басып чыгаруу тармагы принтер кезегин кармабайт. eKassa фискалдык чеги мурдагыдай иштейт.
- **Төлөм терезесинен мурун тезирээк.** Сменаны сервер менен салыштыруу бир секунддан ашык күтпөйт; кассирдин укуктарын кайра окуу — чекте сатып алуу баасынан төмөн саптар болсо гана.

# English

### What's new

- **Payment does not wait for the server.** If the connection is slow or the server is down, the receipt is completed at once (waiting for the server for no more than 2 seconds) and sending continues in the background with the same key, so the sale is never doubled. Cash, card, mixed payment and “on credit” all work this way. A “server busy” reply no longer asks the cashier anything — the receipt goes straight into the send queue.
- **Cash drawer and printing.** The drawer opens right after the receipt is saved, not after printing; the link for the e-receipt QR is awaited for at most a second (if it is not ready, the receipt prints without the QR). Print-related network calls no longer hold up the printer queue. The eKassa fiscal receipt works as before.
- **Faster before the payment window.** The shift check with the server waits at most a second; the cashier's rights are re-read only if the receipt has lines below the purchase price.

# Türkçe

### Yenilikler

- **Ödeme sunucuyu beklemez.** Bağlantı yavaşsa veya sunucu yoksa fiş hemen düzenlenir (sunucu yanıtı en fazla 2 saniye beklenir), gönderim aynı anahtarla arka planda sürer, bu yüzden satış ikilenmez. Nakit, kart, karışık ödeme ve «veresiye» böyle çalışır. «Sunucu meşgul» yanıtı artık kasiyere soru sormaz — fiş doğrudan gönderim kuyruğuna girer.
- **Para çekmecesi ve yazdırma.** Çekmece, fiş kaydedildikten hemen sonra açılır, yazdırmadan sonra değil; e-fiş QR bağlantısı en çok bir saniye beklenir (yetişmezse fiş QR'sız yazdırılır). Yazdırma ağı artık yazıcı kuyruğunu tutmaz. eKassa mali fişi eskisi gibi çalışır.
- **Ödeme penceresinden önce daha hızlı.** Vardiyanın sunucuyla kontrolü en çok bir saniye bekler; kasiyer haklarının yeniden okunması yalnızca fişte alış fiyatının altında satır varsa yapılır.

# O'zbekcha

### Yangiliklar

- **To'lov serverni kutmaydi.** Aloqa sekin bo'lsa yoki server bo'lmasa, chek darhol rasmiylashtiriladi (server javobi ko'pi bilan 2 soniya kutiladi), yuborish esa o'sha kalit bilan fonda davom etadi, shuning uchun sotuv ikki baravar bo'lmaydi. Naqd, naqdsiz, aralash to'lov va «qarzga» shunday ishlaydi. «Server band» javobi endi kassirdan hech narsa so'ramaydi — chek darhol yuborish navbatiga qo'yiladi.
- **Pul qutisi va chop etish.** Quti chek yozilgandan keyin darhol ochiladi, chop etishdan keyin emas; elektron chek QR havolasi ko'pi bilan bir soniya kutiladi (ulgurmasa — chek QR'siz chop etiladi). Chop etish tarmog'i endi printer navbatini ushlab turmaydi. eKassa fiskal cheki avvalgidek ishlaydi.
- **To'lov oynasidan oldin tezroq.** Smenani server bilan tekshirish ko'pi bilan bir soniya kutadi; kassir huquqlarini qayta o'qish — faqat chekda sotib olish narxidan past qatorlar bo'lsa.
