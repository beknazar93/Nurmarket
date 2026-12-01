## v1.18.1

**ТЕСТОВАЯ ВЕРСИЯ — проверка перед выпуском клиентам.** Сынамык версия — кардарларга чыгаруудан мурун текшерүү. Test version — checked before release to customers.

Редактор товарного чека: отступы сверху и снизу, сохранение параметров печати. Сенсорный режим и маленькие экраны. «Лёгкий интерфейс» вместо «Режима слабого устройства». Всё из 1.18.0 сохраняется.

Файлы для установки:

- `NurMarketKassa-win-Setup.exe` — касса (при первом запуске спросит, ставить ли программу владельца).
- Linux — `nurmarket-kassa-linux-x64-1.18.1.tar.gz`; Android — `nurmarket-kassa-android-1.18.1.apk`.

Обновление не меняет ваши настройки. Если режим слабого устройства был включён — лёгкий вид сохранён, отрисовка вернулась на «Авто» (если окно не откроется, касса сама вернёт программную).

---

# Русский

### Что нового

- **Редактор товарного чека: отступы и QR.** В «Настройки → Печать → Редактор чека» — «Отступ сверху» и «Отступ снизу перед отрезкой» (0–30 мм), размер, положение и подпись QR; те же настройки, что в карточке «Отступы и QR чека». Предпросмотр показывает пустое место сверху и снизу, «Тест-печать» печатает с этими значениями до сохранения, «Отмена» сохранённое не меняет, «Сбросить отступы и QR» спрашивает подтверждение.
- **Сенсорный режим и маленькие экраны.** На небольшом экране (1366×768, 1280×1024 и меньше) без признаков сенсора касса один раз спросит «Это сенсорный экран?» (Да — включить, Нет — выключить, Отмена — спросить через 7 дней). В сенсорном режиме поздно появившиеся кнопки, мелкие «✕» и «?», пункты списков и строки таблицы чеков — не меньше 44 точек, полоса прокрутки всегда видна.
- **«Лёгкий интерфейс» вместо «Режима слабого устройства».** Больше не включает программную отрисовку; убирает анимации, размытие, узоры и обои; опрос при открытом чеке и отправка офлайн-продаж не замедляются. В журнал пишется строка о железе и подвисания интерфейса.

# Кыргызча

### Эмнелер жаңы

- **Товардык чек редактору: отступтар жана QR.** «Жөндөөлөр → Басып чыгаруу → Чек редактору» ичинде «Жогорку отступ» жана «Кесүүдөн мурунку төмөнкү отступ» (0–30 мм), QR өлчөмү, орду жана жазуусу; «Чектин отступтары жана QR» карточкасындагы эле жөндөөлөр. Алдын ала көрүү бош жерди көрсөтөт, «Сыноо басуу» сактоодон мурун ушул маанилер менен басат, «Жокко чыгаруу» сакталганды өзгөртпөйт.
- **Сенсордук режим жана кичине экрандар.** Кичине экранда (1366×768, 1280×1024 жана кичине) сенсор белгиси жок болсо, касса бир жолу «Бул сенсордук экранбы?» деп сурайт (Ооба — күйгүзүү, Жок — өчүрүү, Жокко чыгаруу — 7 күндөн кийин). Сенсордук режимде кийин пайда болгон баскычтар, майда «✕» жана «?», тизме пункттары жана чек таблицасынын саптары 44 чекиттен кем эмес, скролл тилкеси ар дайым көрүнөт.
- **Алсыз түзмөк режиминин ордуна «Жеңил интерфейс».** Программалык сүрөт тартууну күйгүзбөйт; анимацияны, бүдөмүктөтүүнү, оюуларды жана тушкагаздарды алып салат; ачык чекте сурамжылоо жана оффлайн сатууларды жөнөтүү жайыбайт.

# English

### What's new

- **Sales receipt editor: margins and QR.** “Settings → Print → Receipt editor” now has “Top margin” and “Bottom margin before cut” (0–30 mm), QR size, position and caption — the same settings as the “Receipt margins and QR” card. The preview shows the blank space, “Test print” uses these values before saving, “Cancel” leaves what is saved untouched, “Reset margins and QR” asks for confirmation.
- **Touch mode and small screens.** On a small screen (1366×768, 1280×1024 or smaller) with no sign of a touch sensor the till asks once “Is this a touch screen?” (Yes — turn on, No — turn off, Cancel — ask in 7 days). In touch mode late-appearing buttons, tiny “✕” and “?”, list items and receipt table rows are at least 44 points, and the scroll bar is always visible.
- **“Light interface” instead of “Low-power device mode”.** It no longer turns on software rendering; it removes animations, blur, patterns and wallpapers; polling with an open receipt and sending offline sales are not slowed down. The log gets a hardware line and interface freezes.

# Türkçe

### Yenilikler

- **Satış fişi düzenleyicisi: boşluklar ve QR.** «Ayarlar → Yazdırma → Fiş düzenleyici» içinde «Üst boşluk» ve «Kesmeden önce alt boşluk» (0–30 mm), QR boyutu, konumu ve yazısı; «Fiş boşlukları ve QR» kartıyla aynı ayarlar. Önizleme boş yeri gösterir, «Deneme baskısı» kaydetmeden önce bu değerlerle yazdırır, «İptal» kayıtlı olanı değiştirmez.
- **Dokunmatik mod ve küçük ekranlar.** Küçük ekranda (1366×768, 1280×1024 veya daha küçük) dokunmatik belirtisi yoksa kasa bir kez «Bu dokunmatik ekran mı?» diye sorar (Evet — aç, Hayır — kapat, İptal — 7 gün sonra). Dokunmatik modda sonradan görünen düğmeler, küçük «✕» ve «?», liste öğeleri ve fiş tablosu satırları en az 44 nokta, kaydırma çubuğu her zaman görünür.
- **«Zayıf cihaz modu» yerine «Hafif arayüz».** Artık yazılımsal çizimi açmaz; animasyon, bulanıklık, desen ve duvar kâğıdını kaldırır; açık fişte sorgulama ve çevrimdışı satışların gönderimi yavaşlamaz.

# O'zbekcha

### Yangiliklar

- **Tovar cheki muharriri: chetlar va QR.** «Sozlamalar → Chop etish → Chek muharriri» da «Yuqori chet» va «Kesishdan oldin pastki chet» (0–30 mm), QR o'lchami, joylashuvi va yozuvi; «Chek chetlari va QR» kartasidagi bilan bir xil sozlamalar. Oldindan ko'rish bo'sh joyni ko'rsatadi, «Sinov chop etish» saqlashdan oldin shu qiymatlar bilan chop etadi, «Bekor qilish» saqlanganni o'zgartirmaydi.
- **Sensorli rejim va kichik ekranlar.** Kichik ekranda (1366×768, 1280×1024 va kichikroq) sensor belgisi bo'lmasa, kassa bir marta «Bu sensorli ekranmi?» deb so'raydi (Ha — yoqish, Yo'q — o'chirish, Bekor qilish — 7 kundan keyin). Sensorli rejimda keyin paydo bo'lgan tugmalar, mayda «✕» va «?», ro'yxat punktlari va cheklar jadvali qatorlari kamida 44 nuqta, aylantirish yo'lagi doim ko'rinadi.
- **«Zaif qurilma rejimi» o'rniga «Yengil interfeys».** Dasturiy chizishni yoqmaydi; animatsiya, xiralashtirish, naqsh va fon rasmini olib tashlaydi; ochiq chekda so'rov va oflayn sotuvlarni yuborish sekinlashmaydi.
