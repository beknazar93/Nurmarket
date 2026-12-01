## v1.18.0

**ТЕСТОВАЯ ВЕРСИЯ — проверка перед выпуском клиентам.** Сынамык версия — кардарларга чыгаруудан мурун текшерүү. Test version — checked before release to customers.

Сенсорный режим Авто/Вкл/Выкл, удаление из корзины без сбоев, весовой товар со скидкой 100 %, отправка цен на весы — в программе владельца, вид магазина с сайта NurCRM, проверка обновлений на Linux. Всё из 1.17.99 сохраняется.

Файлы для установки:

- `NurMarketKassa-win-Setup.exe` — касса (при первом запуске спросит, ставить ли программу владельца).
- Linux — `nurmarket-kassa-linux-x64-1.18.0.tar.gz`; Android — `nurmarket-kassa-android-1.18.0.apk`.

Обновление не меняет ваши настройки. Если вы отправляли цены на весы из кассы, теперь это делается в программе владельца (Настройки → Весы). Если на сайте NurCRM у вас выбран Хозмаг, Строймаг и т. п., касса после обновления получит этот вид магазина; автозакрытие смен в 23:59 — только для «Продуктового».

---

# Русский

### Что нового

- **Сенсорный режим.** В «Настройки → Экран» появился выбор «Сенсорный режим»: Авто, Включён, Выключен. «Авто» — как было, касса сама определяет сенсорный экран. «Включён» — крупные кнопки и экранная клавиатура по касанию поля, даже если Windows видит экран как мышь; «Выключен» — обычные размеры. Меняется сразу, без перезапуска.
- **Удаление из корзины.** Товар удаляется из чека двумя нажатиями на «корзину» и в длинном чеке, и на сенсорном экране — полоса прокрутки больше не закрывает кнопку, а второе нажатие не сбрасывается. Клавиши «−» и Delete удаляют выделенную строку. Если удаление ждёт окончания прошлого действия, касса об этом сообщает.
- **Весовой товар со скидкой 100 %.** Скидка 100 % на весовой товар больше не даёт «минус 1 тыйын» и не блокирует оплату — строка становится бесплатной, чек проходит.
- **Отправка цен на весы — в программе владельца.** Если вы отправляли цены на весы из кассы, теперь это делается в программе владельца (Настройки → Весы). В кассе остались взвешивание, весовые штрихкоды и проверка связи с весами.
- **Автоотправка цен на весы.** В программе владельца изменённые цены уходят на весы быстрее — не позже чем через 3 минуты; галочка «Отправлять автоматически» больше не снимается после «Отмена» в настройках весов.
- **Вид магазина с сайта.** Если на сайте NurCRM у вас выбран Хозмаг, Строймаг и т. п., касса после обновления получит этот вид магазина; автозакрытие смен в 23:59 — только для «Продуктового».
- **Обновление на Linux.** «Настройки → Обновления → Проверить обновления» показывает новую версию и даёт кнопки «Скачать» и «Как обновить» (обновление на Linux — вручную).
- **Срок подписки.** Если у аккаунта истёк срок подписки, программа теперь возвращает на вход с понятным сообщением, а не закрывается с ошибкой: «Срок подписки истёк дд.мм.гггг. Продлите на nurcrm.kg и войдите снова». Данные и неотправленные продажи сохраняются, после продления войти можно сразу, без перезапуска. В программе владельца срок проверяется и во время работы.
- **Весы (отправка цен на весы).** Входят в тариф «Стандарт»; на «Старте», «Мини» и «Своё» подключаются отдельно в Доп. функциях (Маркетплейс → «Весы»); тем, кто уже пользуется, — 30 дней доступа. Взвешивание на кассе и «Штрих-код: вес / сумма» остаются бесплатными.
- **Новые филиалы.** Добавление нового филиала — через техподдержку (кнопка «Написать в поддержку» в разделе «Филиалы»); список, правка и перемещения по филиалам работают как раньше.
- **Бейдж кассира (QR для входа).** Бейдж можно напечатать на A4 или чековой ленте, сохранить в PDF или скопировать картинкой (в окне «Настройки → Сотрудники → QR для входа»; кнопки «Напечатать…» и «Отправить…»). Пароль и PIN сотрудника на бейдж не попадают.
- **Страницы функций в Маркетплейсе.** Настоящие скриншоты и пошаговые демонстрации (Весы, Выход мяса, PLU весовых, Смета): у каждой функции 6–8 кадров настоящих окон, блок «Как это работает», конкретные требования и «Похожие». Страница «Весы» исправлена: цены на весы отправляются из программы владельца, а не из кассы.
- **Приёмка «Выход мяса».** Итог прихода сходится с суммой «К оплате поставщику» до копейки (было 119 999,99 при 120 000,00): платим поставщику всю сумму закупки.
- **Руководство по подключению весов обновлено.** В начале — где что делается (адрес, марка, отправка и автоотправка цен — в программе владельца; взвешивание у кассы — на кассе) и условия по тарифам; убраны устаревшие «компьютер кассы» и картинки с отправкой из кассы.
- **Продажа в долг: наличными или безналичными.** При частичной оплате можно выбрать способ — «Наличные» (по умолчанию) или «Безнал»; безналичная часть не идёт в кассу смены, остаток остаётся долгом клиента; без связи безналичную предоплату тоже можно принять.
- **QR электронного чека печатается картинкой — работает на любых чековых принтерах.** Исправлен принтер Xprinter XP-A160H: вместо QR печатался текст. Так же печатаются QR витрины, фискальный QR и бейдж кассира; ссылка и код бейджа на ленту текстом не выходят.
- **Печать чека: настройки QR.** «Настройки → Печать → Отступы и QR чека»: размер, положение, подпись над QR, предпросмотр и «Пробная печать QR»; исправлена раскладка страницы «Печать».
- **Печать чека: настраиваемые отступы сверху и снизу.** В миллиметрах (0–30); по умолчанию снизу 8 мм — раньше оставалось около 20 мм пустой ленты.

# Кыргызча

### Эмнелер жаңы

- **Сенсордук режим.** «Жөндөөлөр → Экран» бөлүмүндө «Сенсордук режим» тандоосу пайда болду: Авто, Күйүк, Өчүк. «Авто» — мурдагыдай, касса сенсордук экранды өзү аныктайт. «Күйүк» — чоң баскычтар жана талааны басканда экрандагы клавиатура, Windows экранды чычкан катары көрсө да; «Өчүк» — кадимки өлчөмдөр. Кайра иштетпей эле дароо өзгөрөт.
- **Себеттен өчүрүү.** Товар чектен «себетти» эки жолу басуу менен узун чекте да, сенсордук экранда да өчөт — жылдыруу тилкеси баскычты жаппайт, экинчи басуу жоголбойт. «−» жана Delete баскычтары белгиленген сапты өчүрөт. Өчүрүү мурунку аракеттин бүтүшүн күтсө, касса ал жөнүндө айтат.
- **100 % арзандатуу менен таразалык товар.** Таразалык товарга 100 % арзандатуу мындан ары «минус 1 тыйын» бербейт жана төлөмдү бөгөттөбөйт — сап акысыз болот, чек өтөт.
- **Таразага баа жөнөтүү — ээсинин программасында.** Эгер сиз таразага бааларды кассадан жөнөтсөңүз, эми бул ээсинин программасында жасалат (Жөндөөлөр → Таразалар). Кассада таразалоо, таразалык штрихкоддор жана таразалар менен байланышты текшерүү калды.
- **Таразага бааларды автоматтык жөнөтүү.** Ээсинин программасында өзгөргөн баалар таразага тезирээк кетет — 3 мүнөттөн кечиктирбей; «Автоматтык жөнөтүү» белгиси тараза жөндөөлөрүндө «Жокко чыгаруудан» кийин мындан ары алынбайт.
- **Сайттагы дүкөн түрү.** Эгер NurCRM сайтында сизде Чарба дүкөнү, Курулуш дүкөнү ж. б. тандалса, касса жаңыргандан кийин ушул дүкөн түрүн алат; сменаларды 23:59да автоматтык жабуу — «Азык-түлүк» үчүн гана.
- **Linux'та жаңыртуу.** «Жөндөөлөр → Жаңыртуулар → Жаңыртууларды текшерүү» жаңы версияны көрсөтөт жана «Жүктөп алуу» жана «Кантип жаңыртуу» баскычтарын берет (Linux'та жаңыртуу — кол менен).
- **Жазылуу мөөнөтү.** Эгер аккаунттун жазылуу мөөнөтү бүтсө, программа эми катачылык менен жабылбастан, түшүнүктүү билдирүү менен кирүү экранына кайтарат: «Жазылуунун мөөнөтү дд.мм.жжжж бүттү. nurcrm.kg сайтында узартып, кайра кириңиз». Маалыматтар жана жиберилбеген сатуулар сакталат, узарткандан кийин кайра иштетпей эле кирсе болот. Ээсинин программасында мөөнөт иштеп жатканда да текшерилет.
- **Тараза (таразага баа жөнөтүү).** «Стандарт» тарифине кирет; «Старт», «Мини» жана «Өзүмдүкү» тарифтеринде Кошумча функцияларда (Маркетплейс → «Тараза») өзүнчө туташтырылат; буга чейин колдонгондорго — 30 күн жеткиликтүү. Кассада тартуу жана «Штрих-код: салмак / сумма» акысыз бойдон калат.
- **Жаңы филиалдар.** Жаңы филиал кошуу — техкөмөк аркылуу («Филиалдар» бөлүмүндөгү «Колдоого жазуу» баскычы); филиалдардын тизмеси, оңдоо жана жылдыруулар мурдагыдай иштейт.
- **Кассирдин бейджи (кирүү үчүн QR).** Бейджди A4 барагына же чек лентасына басып чыгарса, PDF катары сактаса же сүрөт катары көчүрсө болот («Жөндөөлөр → Кызматкерлер → Кирүү үчүн QR» терезеси; «Басып чыгаруу…» жана «Жөнөтүү…» баскычтары). Кызматкердин сырсөзү жана PIN-коду бейджге түшпөйт.
- **Маркетплейстеги функциялардын беттери.** Чыныгы скриншоттор жана кадам-кадам көрсөтмөлөр (Тараза, Эттин чыгымы, PLU, Смета): ар бир функцияда чыныгы терезелердин 6–8 кадры, «Бул кандай иштейт» блогу, так талаптар жана «Окшоштор». «Тараза» барагы оңдолду: баа таразага ээсинин программасынан жөнөтүлөт.
- **Кабыл алуу «Эттин чыгышы».** Кирешенин жыйынтыгы «Жеткирүүчүгө төлөө» суммасы менен тыйынына чейин дал келет (120 000,00 ордуна 119 999,99 болчу).
- **Таразаларды туташтыруу колдонмосу жаңыртылды.** Башында — эмне кайда жасалат жана тарифтер боюнча шарттар; эскирген «кассанын компьютери» сөздөрү алынды.
- **Карызга сатуу: накталай же накталайсыз.** Бөлүп төлөгөндө «Накталай» (демейки) же «Накталайсыз» тандаса болот; накталайсыз бөлүк смена кассасына кирбейт.
- **Электрондук чектин QR коду сүрөт катары басылат — каалаган чек принтеринде иштейт.** Xprinter XP-A160H оңдолду: QR ордуна текст басылып калчу. Витрина QR, фискалдык QR жана кассир бейджи да ушундай басылат; шилтеме жана бейдж коду текст катары чыкпайт.
- **Чек басуу: QR жөндөөлөрү.** «Жөндөөлөр → Басып чыгаруу → Чектин отступтары жана QR»: өлчөмү, орду, QR үстүндөгү жазуу, алдын ала көрүү жана «QR сынак басуу»; «Басып чыгаруу» барагынын жайгашуусу оңдолду.
- **Чек басуу: үстүнкү жана астыңкы отступ жөндөлөт.** Миллиметр менен (0–30); демейки боюнча астында 8 мм — мурун 20 мм чамасындагы бош лента калчу.

# English

### What's new

- **Touch mode.** Settings → Screen now has a “Touch mode” choice: Auto, On, Off. “Auto” works as before — the till detects a touch screen by itself. “On” gives large buttons and the on-screen keyboard when you tap a field, even if Windows sees the screen as a mouse; “Off” keeps normal sizes. Applies immediately, no restart.
- **Removing from the cart.** An item is removed from the receipt with two taps on the “bin” even in a long receipt and on a touch screen — the scroll bar no longer covers the button and the second tap is not lost. The “−” and Delete keys remove the selected line. If removal is waiting for a previous action to finish, the till tells you.
- **Weighed item with a 100% discount.** A 100% discount on a weighed item no longer leaves “minus 1 tyiyn” and no longer blocks payment — the line becomes free and the receipt goes through.
- **Sending prices to scales — in the owner program.** If you sent prices to the scales from the till, this is now done in the owner program (Settings → Scales). The till still weighs, reads weight barcodes and checks the connection to the scales.
- **Automatic sending of prices to scales.** In the owner program changed prices reach the scales faster — within 3 minutes; the “Send automatically” box is no longer cleared after “Cancel” in the scale settings.
- **Shop type from the website.** If Hardware store, Building supplies or a similar type is selected on the NurCRM website, the till gets this shop type after the update; automatic shift closing at 23:59 is only for “Grocery”.
- **Updates on Linux.** Settings → Updates → Check for updates shows the new version and offers “Download” and “How to update” buttons (on Linux the update is manual).
- **Subscription term.** If an account's subscription has expired, the program now returns to the sign-in screen with a clear message instead of closing with an error: “Your subscription expired on dd.mm.yyyy. Renew it at nurcrm.kg and sign in again”. Your data and unsent sales are kept; after renewing you can sign in right away, no restart. The owner program also checks the term while you work.
- **Scales (sending prices to scales).** Included in the “Standard” plan; on “Start”, “Mini” and “Custom” connected separately in Extras (Marketplace → “Scales”); those who already use it get 30 days of access. Weighing at the till and “Barcode: weight / amount” stay free.
- **New branches.** Adding a new branch is done through technical support (the “Contact support” button in “Branches”); the branch list, editing and transfers work as before.
- **Cashier badge (sign-in QR).** The badge can be printed on A4 or a receipt tape, saved as PDF or copied as an image (Settings → Employees → Sign-in QR; “Print…” and “Send…” buttons). The employee's password and PIN never reach the badge.
- **Feature pages in the Marketplace.** Real screenshots and step-by-step demos (Scales, Meat yield, PLU, Estimate): each feature has 6–8 frames of real windows, a “How it works” block, concrete requirements and “Similar”. The “Scales” page is corrected: prices are sent to the scales from the owner program.
- **Receiving “Meat yield”.** The receipt total matches “To pay the supplier” to the kopeck (it was 119,999.99 against 120,000.00).
- **Scales connection guide updated.** It starts with what is done where (address, brand, sending and auto-sending prices — in the owner's program; weighing at the till — at the till) and the plan conditions; the outdated “till computer” wording and till-sending pictures are removed.
- **Credit sale: cash or non-cash.** With a partial payment you can choose “Cash” (default) or “Non-cash”; the non-cash part does not go into the shift cash, the rest stays as the client's debt; a non-cash prepayment can also be taken without a connection.
- **The e-receipt QR is printed as a picture — works on any receipt printer.** Fixed the Xprinter XP-A160H, which printed text instead of the QR. The storefront QR, the fiscal QR and the cashier badge are printed the same way; the link and the badge code never appear as readable text.
- **Receipt printing: QR settings.** “Settings → Printing → Receipt margins and QR”: size, position, caption above the QR, a preview and “Test print QR”; the layout of the Printing page is fixed.
- **Receipt printing: adjustable top and bottom margins.** In millimetres (0–30); the default bottom margin is 8 mm — before, about 20 mm of blank tape was left.

# Türkçe

### Yenilikler

- **Dokunmatik mod.** Ayarlar → Ekran bölümünde “Dokunmatik mod” seçimi var: Otomatik, Açık, Kapalı. “Otomatik” eskisi gibi — kasa dokunmatik ekranı kendisi algılar. “Açık” büyük düğmeler ve alana dokununca ekran klavyesi verir, Windows ekranı fare olarak görse bile; “Kapalı” normal boyutlar. Yeniden başlatmadan hemen uygulanır.
- **Sepetten silme.** Ürün, uzun fişte de dokunmatik ekranda da “çöp kutusuna” iki dokunuşla fişten silinir — kaydırma çubuğu artık düğmeyi kapatmıyor, ikinci dokunuş kaybolmuyor. “−” ve Delete tuşları seçili satırı siler. Silme önceki işlemin bitmesini bekliyorsa kasa bunu bildirir.
- **%100 indirimli tartılı ürün.** Tartılı ürüne %100 indirim artık “eksi 1 tıyın” bırakmıyor ve ödemeyi engellemiyor — satır ücretsiz olur, fiş geçer.
- **Terazilere fiyat gönderme — sahip programında.** Fiyatları teraziye kasadan gönderiyorsanız, bu artık sahip programında yapılır (Ayarlar → Teraziler). Kasada tartma, tartı barkodları ve terazi bağlantısı kontrolü kaldı.
- **Terazilere otomatik fiyat gönderme.** Sahip programında değişen fiyatlar teraziye daha hızlı gider — en geç 3 dakikada; “Otomatik gönder” işareti terazi ayarlarında “İptal”den sonra artık kalkmıyor.
- **Web sitesinden mağaza türü.** NurCRM web sitesinde Hırdavat, Yapı market vb. seçiliyse kasa güncellemeden sonra bu mağaza türünü alır; vardiyaların 23:59'da otomatik kapanması yalnızca “Gıda” içindir.
- **Linux'ta güncelleme.** Ayarlar → Güncellemeler → Güncellemeleri denetle yeni sürümü gösterir ve “İndir” ile “Nasıl güncellenir” düğmelerini verir (Linux'ta güncelleme elle yapılır).
- **Abonelik süresi.** Hesabın abonelik süresi dolduysa program artık hatayla kapanmak yerine anlaşılır bir mesajla giriş ekranına döner: «Abonelik süresi gg.aa.yyyy tarihinde doldu. nurcrm.kg adresinden uzatıp yeniden giriş yapın». Verileriniz ve gönderilmemiş satışlar saklanır, uzattıktan sonra yeniden başlatmadan hemen girebilirsiniz. Sahip programı süreyi çalışırken de denetler.
- **Teraziler (terazilere fiyat gönderme).** «Standart» tarifesine dahildir; «Start», «Mini» ve «Özel» tarifelerde Ek özelliklerden (Marketplace → «Tartı») ayrıca bağlanır; zaten kullananlara 30 gün erişim verilir. Kasada tartım ve «Barkod: ağırlık / tutar» ücretsiz kalır.
- **Yeni şubeler.** Yeni şube ekleme teknik destek üzerinden yapılır («Şubeler» bölümündeki «Destek ile iletişim» düğmesi); şube listesi, düzenleme ve transferler eskisi gibi çalışır.
- **Kasiyer rozeti (giriş QR'ı).** Rozet A4 sayfaya veya fiş şeridine yazdırılabilir, PDF olarak kaydedilebilir veya resim olarak kopyalanabilir («Ayarlar → Personel → Giriş QR'ı»; «Yazdır…» ve «Gönder…» düğmeleri). Personelin şifresi ve PIN'i rozete girmez.
- **Marketplace işlev sayfaları.** Gerçek ekran görüntüleri ve adım adım gösterimler (Teraziler, Et verimi, PLU, Teklif): her işlevde gerçek pencerelerden 6–8 kare, «Nasıl çalışır» bölümü, somut gereksinimler ve «Benzerler». «Teraziler» sayfası düzeltildi: fiyatlar teraziye sahip programından gönderilir.
- **Mal kabul «Et verimi».** Giriş toplamı «Tedarikçiye ödenecek» tutarıyla kuruşuna kadar uyuşur (120.000,00 yerine 119.999,99 çıkıyordu).
- **Tartı bağlantı kılavuzu güncellendi.** Başta neyin nerede yapıldığı ve tarife koşulları var; eski «kasa bilgisayarı» ifadeleri kaldırıldı.
- **Veresiye satış: nakit veya nakitsiz.** Kısmi ödemede «Nakit» (varsayılan) veya «Nakitsiz» seçilebilir; nakitsiz kısım vardiya kasasına girmez.
- **E-fiş QR'ı resim olarak basılır — her fiş yazıcısında çalışır.** QR yerine metin basan Xprinter XP-A160H düzeltildi. Vitrin QR'ı, mali QR ve kasiyer rozeti de böyle basılır; bağlantı ve rozet kodu okunur metin olarak çıkmaz.
- **Fiş baskısı: QR ayarları.** «Ayarlar → Yazdırma → Fiş boşlukları ve QR»: boyut, konum, QR üstündeki yazı, önizleme ve «QR deneme baskısı»; «Yazdırma» sayfasının düzeni düzeltildi.
- **Fiş baskısı: ayarlanabilir üst ve alt boşluk.** Milimetre olarak (0–30); varsayılan alt boşluk 8 mm — önceden yaklaşık 20 mm boş şerit kalıyordu.

# O'zbekcha

### Yangiliklar

- **Sensorli rejim.** «Sozlamalar → Ekran» bo'limida «Sensorli rejim» tanlovi paydo bo'ldi: Avto, Yoqilgan, O'chirilgan. «Avto» — avvalgidek, kassa sensorli ekranni o'zi aniqlaydi. «Yoqilgan» — katta tugmalar va maydonga tegilganda ekran klaviaturasi, Windows ekranni sichqoncha deb ko'rsa ham; «O'chirilgan» — oddiy o'lchamlar. Qayta ishga tushirmasdan darhol qo'llanadi.
- **Savatdan o'chirish.** Tovar chekdan «savat»ni ikki marta bosish bilan uzun chekda ham, sensorli ekranda ham o'chadi — aylantirish chizig'i endi tugmani yopmaydi, ikkinchi bosish yo'qolmaydi. «−» va Delete tugmalari belgilangan qatorni o'chiradi. O'chirish oldingi amal tugashini kutayotgan bo'lsa, kassa bu haqda aytadi.
- **100 % chegirmali tortiladigan tovar.** Tortiladigan tovarga 100 % chegirma endi «minus 1 tiyin» qoldirmaydi va to'lovni to'smaydi — qator bepul bo'ladi, chek o'tadi.
- **Tarozilarga narx yuborish — egasi dasturida.** Agar narxlarni tarozilarga kassadan yuborgan bo'lsangiz, endi bu egasi dasturida qilinadi (Sozlamalar → Tarozilar). Kassada tortish, tarozi shtrixkodlari va tarozi bilan aloqani tekshirish qoldi.
- **Tarozilarga narxlarni avtomatik yuborish.** Egasi dasturida o'zgargan narxlar tarozilarga tezroq ketadi — ko'pi bilan 3 daqiqada; «Avtomatik yuborish» belgisi tarozi sozlamalarida «Bekor qilish»dan keyin endi olinmaydi.
- **Saytdagi do'kon turi.** Agar NurCRM saytida sizda Xo'jalik mollari, Qurilish mollari va h. k. tanlangan bo'lsa, kassa yangilangandan keyin shu do'kon turini oladi; smenalarni 23:59 da avtomatik yopish — faqat «Oziq-ovqat» uchun.
- **Linux'da yangilash.** «Sozlamalar → Yangilanishlar → Yangilanishlarni tekshirish» yangi versiyani ko'rsatadi va «Yuklab olish» hamda «Qanday yangilash» tugmalarini beradi (Linux'da yangilash — qo'lda).
- **Obuna muddati.** Akkauntning obuna muddati tugagan bo'lsa, dastur endi xato bilan yopilmaydi, tushunarli xabar bilan kirish ekraniga qaytaradi: «Obuna muddati dd.mm.yyyy sanasida tugadi. nurcrm.kg saytida uzaytirib, qayta kiring». Ma'lumotlar va yuborilmagan sotuvlar saqlanadi, uzaytirgandan keyin qayta ishga tushirmasdan kirish mumkin. Ega dasturi muddatni ish paytida ham tekshiradi.
- **Tarozilar (taroziga narx yuborish).** «Standart» tarifiga kiradi; «Start», «Mini» va «O'zimniki» tariflarida Qo'shimcha funksiyalarda (Marketpleys → «Tarozi») alohida ulanadi; avval foydalanganlarga — 30 kun kirish. Kassada tortish va «Shtrix-kod: vazn / summa» bepul qoladi.
- **Yangi filiallar.** Yangi filial qo'shish — texnik yordam orqali («Filiallar» bo'limidagi «Yordamga yozish» tugmasi); filiallar ro'yxati, tahrirlash va ko'chirishlar avvalgidek ishlaydi.
- **Kassir beydji (kirish uchun QR).** Beydjni A4 varaqqa yoki chek lentasiga chop etish, PDF sifatida saqlash yoki rasm sifatida nusxalash mumkin («Sozlamalar → Xodimlar → Kirish uchun QR» oynasi; «Chop etish…» va «Yuborish…» tugmalari). Xodimning paroli va PIN-kodi beydjga tushmaydi.
- **Marketpleysdagi funksiya sahifalari.** Haqiqiy skrinshotlar va bosqichma-bosqich namoyishlar (Tarozilar, Go'sht chiqishi, PLU, Smeta): har bir funksiyada haqiqiy oynalarning 6–8 kadri, «Qanday ishlaydi» bloki, aniq talablar va «O'xshashlar». «Tarozilar» sahifasi tuzatildi: narxlar taroziga egasi dasturidan yuboriladi.
- **Qabul «Go'sht chiqishi».** Kirim jami «Yetkazib beruvchiga to'lanadi» summasi bilan tiyinigacha mos keladi (120 000,00 o'rniga 119 999,99 chiqardi).
- **Tarozilarni ulash qo'llanmasi yangilandi.** Boshida nima qayerda qilinishi va tarif shartlari bor; eskirgan «kassa kompyuteri» so'zlari olib tashlandi.
- **Qarzga sotuv: naqd yoki naqdsiz.** Qisman to'lovda «Naqd» (odatiy) yoki «Naqdsiz» tanlash mumkin; naqdsiz qism smena kassasiga kirmaydi.
- **Elektron chek QR'i rasm sifatida chop etiladi — har qanday chek printerida ishlaydi.** QR o'rniga matn chop etgan Xprinter XP-A160H tuzatildi. Vitrina QR'i, fiskal QR va kassir beydji ham shunday chop etiladi; havola va beydj kodi o'qiladigan matn sifatida chiqmaydi.
- **Chek chop etish: QR sozlamalari.** «Sozlamalar → Chop etish → Chek chetlari va QR»: o'lcham, joylashuv, QR ustidagi yozuv, oldindan ko'rish va «QR sinov chop etish»; «Chop etish» sahifasi joylashuvi tuzatildi.
- **Chek chop etish: yuqori va pastki chet sozlanadi.** Millimetrda (0–30); odatiy pastki chet — 8 mm: avval taxminan 20 mm bo'sh lenta qolardi.
