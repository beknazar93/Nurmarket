#if !NURANDROID
using System.Text;
using System.Text.RegularExpressions;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Services;

/// <summary>2026-12-19: переводы надписей редактора весов Rongta (Rongta.Editor, написан на русском). Редактор спрашивает перевод у <c>Rongta.Editor.Loc.Translate</c>,
/// касса ставит туда <see cref="Lookup"/>: русская строка → ky/en/tr/uz по таблице ниже через Tr.T; нет в таблице — остаётся русская.
/// 2026-12-19 (вторая половина): в таблице теперь ВСЕ видимые надписи редактора — вкладки, кнопки, подсказки, сообщения, названия и подсказки настроек весов, варианты выбора, подписи частей
/// этикетки и сообщения об ошибках из Rongta.Scales. Не переводятся нарочно: «/Кг» и «Кг» (их печатают сами весы своим шрифтом), названия учебных товаров и технические сообщения;
/// перечень таких исключений — в тесте RongtaEditorStringsTests (он же следит, чтобы новая надпись не осталась без перевода).
/// 2026-12-19 (третья часть): подписи, которые печатаются на бумаге («Упаковано», «Время», «ИТОГО, сом», «МОЙ МАГАЗИН», образец «Бананы»), тоже в таблице: их язык выбирается отдельно
/// (<see cref="LookupFor"/>, «Язык этикетки» в редакторе), по умолчанию — язык кассы.
/// Ключ должен совпадать со строкой в редакторе до буквы. Ключ с «{0}»: Loc.F подставляет значения после перевода, а готовая строка (текст ошибки) узнаётся по шаблону.</summary>
public static class RongtaEditorStrings
{
    private static readonly Dictionary<string, (string Ky, string En, string Tr, string Uz)> Table = new(StringComparer.Ordinal)
    {
        // вкладки и верхняя строка
        ["Весы"] = ("Тараза", "Scales", "Tartı", "Tarozi"),
        ["Этикетка"] = ("Этикетка", "Label", "Etiket", "Yorliq"),
        ["Товары"] = ("Товарлар", "Goods", "Ürünler", "Tovarlar"),
        ["Настройки"] = ("Жөндөөлөр", "Settings", "Ayarlar", "Sozlamalar"),
        ["Весы не выбраны"] = ("Тараза тандалган жок", "No scale selected", "Tartı seçilmedi", "Tarozi tanlanmagan"),
        ["На связи"] = ("Байланышта", "Connected", "Bağlantıda", "Aloqada"),
        ["Весы не отвечают"] = ("Тараза жооп бербейт", "The scale does not respond", "Tartı yanıt vermiyor", "Tarozi javob bermayapti"),
        ["Весы не отвечают. Проверьте, что они включены и кабель вставлен, потом нажмите ещё раз."] = ("Тараза жооп бербейт. Күйгүзүлгөнүн жана кабель сайылганын текшерип, кайра басыңыз.", "The scale does not respond. Check that it is on and the cable is plugged in, then press again.", "Tartı yanıt vermiyor. Açık olduğunu ve kablonun takılı olduğunu kontrol edip tekrar basın.", "Tarozi javob bermayapti. Yoqilganini va kabel ulanganini tekshirib, yana bosing."),
        ["Не получилось"] = ("Болгон жок", "Did not work", "Olmadı", "Bo‘lmadi"),
        ["Понятно"] = ("Түшүнүктүү", "Got it", "Anladım", "Tushunarli"),
        ["Отмена"] = ("Жокко чыгаруу", "Cancel", "İptal", "Bekor qilish"),
        ["Готово"] = ("Даяр", "Done", "Tamam", "Tayyor"),
        ["Сохранить"] = ("Сактоо", "Save", "Kaydet", "Saqlash"),
        ["Удалить"] = ("Өчүрүү", "Delete", "Sil", "O‘chirish"),
        ["Добавить"] = ("Кошуу", "Add", "Ekle", "Qo‘shish"),
        ["Вернуть"] = ("Кайтаруу", "Restore", "Geri al", "Qaytarish"),
        ["Отменить"] = ("Артка кайтаруу", "Undo", "Geri al", "Bekor qilish"),
        ["Больше"] = ("Көбүрөөк", "More", "Daha fazla", "Ko‘proq"),
        ["Меньше"] = ("Азыраак", "Less", "Daha az", "Kamroq"),
        // ход работы
        ["Отправляю"] = ("Жөнөтүп жатам", "Sending", "Gönderiliyor", "Yuboryapman"),
        ["Записываю"] = ("Жазып жатам", "Writing", "Yazılıyor", "Yozyapman"),
        ["Читаю"] = ("Окуп жатам", "Reading", "Okunuyor", "O‘qiyapman"),
        ["Сохраняю"] = ("Сактап жатам", "Saving", "Kaydediliyor", "Saqlayapman"),
        ["Возвращаю"] = ("Кайтарып жатам", "Restoring", "Geri yükleniyor", "Qaytaryapman"),
        ["Подключаю"] = ("Туташтырып жатам", "Connecting", "Bağlanıyor", "Ulanmoqda"),
        ["Ищу"] = ("Издеп жатам", "Searching", "Aranıyor", "Qidiryapman"),
        ["Беру"] = ("Алып жатам", "Taking", "Alınıyor", "Olyapman"),
        // страница «Весы»
        ["Подключение"] = ("Туташуу", "Connection", "Bağlantı", "Ulanish"),
        ["Найти весы"] = ("Таразаны издөө", "Find scales", "Tartıyı bul", "Tarozini qidirish"),
        ["Подключить"] = ("Туташтыруу", "Connect", "Bağla", "Ulash"),
        ["Адрес весов"] = ("Таразанын дареги", "Scale address", "Tartı adresi", "Tarozi manzili"),
        ["Адрес выглядит так: 192.168.1.87"] = ("Дарек мындай болот: 192.168.1.87", "The address looks like this: 192.168.1.87", "Adres şöyle görünür: 192.168.1.87", "Manzil shunday ko‘rinadi: 192.168.1.87"),
        ["Адрес написан в меню весов, раздел сети. Компьютер и весы должны быть в одной сети."] = ("Дарек таразанын менюсунда, тармак бөлүмүндө жазылган. Компьютер менен тараза бир тармакта болушу керек.", "The address is in the scale menu, network section. The computer and the scale must be on the same network.", "Adres tartının menüsünde, ağ bölümünde yazılıdır. Bilgisayar ve tartı aynı ağda olmalıdır.", "Manzil tarozi menyusidagi tarmoq bo‘limida yozilgan. Kompyuter va tarozi bir tarmoqda bo‘lishi kerak."),
        ["Найдите весы слева или впишите их адрес."] = ("Таразаны сол жактан табыңыз же дарегин жазыңыз.", "Find the scale on the left or type its address.", "Tartıyı soldan bulun veya adresini yazın.", "Tarozini chapdan toping yoki manzilini yozing."),
        ["Весы подключены"] = ("Тараза туташты", "Scale connected", "Tartı bağlandı", "Tarozi ulandi"),
        ["Весы не нашлись. Проверьте кабель или впишите адрес ниже."] = ("Тараза табылган жок. Кабелди текшериңиз же дарегин төмөн жазыңыз.", "No scale found. Check the cable or type the address below.", "Tartı bulunamadı. Kabloyu kontrol edin veya adresi aşağıya yazın.", "Tarozi topilmadi. Kabelni tekshiring yoki manzilni quyiga yozing."),
        ["Rongta, новое поколение"] = ("Rongta, жаңы муун", "Rongta, new generation", "Rongta, yeni nesil", "Rongta, yangi avlod"),
        ["Rongta, старое поколение"] = ("Rongta, эски муун", "Rongta, old generation", "Rongta, eski nesil", "Rongta, eski avlod"),
        ["Незнакомые весы"] = ("Белгисиз тараза", "Unknown scale", "Bilinmeyen tartı", "Noma’lum tarozi"),
        ["Настраиваются этикетка, цены, кнопки и настройки. Товары касса на весах не добавляет и не удаляет."] = ("Этикетка, баалар, баскычтар жана жөндөөлөр орнотулат. Касса таразада товарларды кошпойт жана өчүрбөйт.", "Label, prices, keys and settings can be changed. The till does not add or delete goods on the scale.", "Etiket, fiyatlar, tuşlar ve ayarlar değiştirilebilir. Kasa tartıda ürün eklemez ve silmez.", "Yorliq, narxlar, tugmalar va sozlamalar o‘zgartiriladi. Kassa tarozida tovar qo‘shmaydi va o‘chirmaydi."),
        ["Здесь можно посмотреть товары. Отправлять их на такие весы касса уже умеет сама."] = ("Бул жерде товарларды көрүүгө болот. Мындай таразаларга товарды касса өзү эле жөнөтөт.", "You can only view goods here. The till already sends goods to such scales itself.", "Burada yalnızca ürünlere bakılabilir. Kasa bu tartılara ürünleri zaten kendisi gönderir.", "Bu yerda tovarlarni ko‘rish mumkin. Bunday tarozilarga tovarni kassa o‘zi yuboradi."),
        ["Таких весов модуль не знает и ничего на них не пишет."] = ("Модуль мындай таразаларды билбейт жана аларга эч нерсе жазбайт.", "The module does not know such scales and writes nothing to them.", "Modül bu tartıları tanımaz ve onlara hiçbir şey yazmaz.", "Modul bunday tarozilarni bilmaydi va ularga hech narsa yozmaydi."),
        ["Вес не читается"] = ("Салмак окулбайт", "The weight cannot be read", "Ağırlık okunamıyor", "Vazn o‘qilmayapti"),
        ["Нет связи"] = ("Байланыш жок", "No connection", "Bağlantı yok", "Aloqa yo‘q"),
        ["кг"] = ("кг", "kg", "kg", "kg"),
        ["Прочитать заново"] = ("Кайра окуу", "Read again", "Yeniden oku", "Qayta o‘qish"),
        ["Сохранить копию"] = ("Көчүрмөнү сактоо", "Save a copy", "Kopyayı kaydet", "Nusxani saqlash"),
        ["Копии весов"] = ("Тараза көчүрмөлөрү", "Scale copies", "Tartı kopyaları", "Tarozi nusxalari"),
        ["Копий пока нет."] = ("Азырынча көчүрмө жок.", "No copies yet.", "Henüz kopya yok.", "Hozircha nusxa yo‘q."),
        ["Копия сохранена"] = ("Көчүрмө сакталды", "Copy saved", "Kopya kaydedildi", "Nusxa saqlandi"),
        ["Копия удалена"] = ("Көчүрмө өчүрүлдү", "Copy deleted", "Kopya silindi", "Nusxa o‘chirildi"),
        ["Удалить копию"] = ("Көчүрмөнү өчүрүү", "Delete the copy", "Kopyayı sil", "Nusxani o‘chirish"),
        ["Вернуть копию?"] = ("Көчүрмөнү кайтарасызбы?", "Restore the copy?", "Kopya geri yüklensin mi?", "Nusxa qaytarilsinmi?"),
        ["Весы вернулись к копии"] = ("Тараза көчүрмөгө кайтты", "The scale is back to the copy", "Tartı kopyaya döndü", "Tarozi nusxaga qaytdi"),
        ["Вернутся цены, кнопки, настройки и этикетка как было"] = ("Баалар, баскычтар, жөндөөлөр жана этикетка мурдагыдай болот:", "Prices, keys, settings and the label will be as they were on", "Fiyatlar, tuşlar, ayarlar ve etiket şu tarihteki gibi olacak:", "Narxlar, tugmalar, sozlamalar va yorliq avvalgidek bo‘ladi:"),
        ["Товары на весах не удаляются и не добавляются. То, что на весах сейчас, тоже сохранится копией."] = ("Таразадагы товарлар өчпөйт жана кошулбайт. Азыр таразада турганы да көчүрмө катары сакталат.", "Goods on the scale are not deleted or added. What is on the scale now is also saved as a copy.", "Tartıdaki ürünler silinmez ve eklenmez. Şu an tartıda olan da kopya olarak saklanır.", "Tarozidagi tovarlar o‘chirilmaydi va qo‘shilmaydi. Hozir tarozida turgani ham nusxa sifatida saqlanadi."),
        ["Копия снимается сама перед каждой отправкой: товары, кнопки, настройки и этикетка. Вернуть из копии можно цены, кнопки, настройки и этикетку."] = ("Көчүрмө ар бир жөнөтүүдөн мурун өзү алынат: товарлар, баскычтар, жөндөөлөр жана этикетка. Көчүрмөдөн баалар, баскычтар, жөндөөлөр жана этикетка кайтарылат.", "A copy is taken automatically before each send: goods, keys, settings and the label. From a copy you can restore prices, keys, settings and the label.", "Her göndermeden önce kopya otomatik alınır: ürünler, tuşlar, ayarlar ve etiket. Kopyadan fiyatlar, tuşlar, ayarlar ve etiket geri yüklenebilir.", "Har bir yuborishdan oldin nusxa o‘zi olinadi: tovarlar, tugmalar, sozlamalar va yorliq. Nusxadan narxlar, tugmalar, sozlamalar va yorliq qaytariladi."),
        // страница «Товары»
        ["Название или код"] = ("Аталышы же коду", "Name or code", "Ad veya kod", "Nomi yoki kodi"),
        ["Взять цены из кассы"] = ("Бааларды кассадан алуу", "Take prices from the till", "Fiyatları kasadan al", "Narxlarni kassadan olish"),
        ["Отправить на весы"] = ("Таразага жөнөтүү", "Send to the scale", "Tartıya gönder", "Taroziga yuborish"),
        ["Название"] = ("Аталышы", "Name", "Ad", "Nomi"),
        ["Товар"] = ("Товар", "Item", "Ürün", "Tovar"),
        ["Код"] = ("Код", "Code", "Kod", "Kod"),
        ["цена"] = ("баасы", "price", "fiyat", "narxi"),
        ["срок"] = ("мөөнөтү", "shelf life", "süre", "muddati"),
        ["дн."] = ("күн", "days", "gün", "kun"),
        ["нет"] = ("жок", "none", "yok", "yo‘q"),
        ["да"] = ("ооба", "yes", "evet", "ha"),
        ["Цена за кг, сом"] = ("Килограммынын баасы, сом", "Price per kg, som", "Kg fiyatı, som", "1 kg narxi, so‘m"),
        ["Срок годности, дней"] = ("Жарактуулук мөөнөтү, күн", "Shelf life, days", "Son kullanma, gün", "Yaroqlilik muddati, kun"),
        ["Кнопка на весах, номер"] = ("Таразадагы баскыч, номери", "Key on the scale, number", "Tartıdaki tuş, numara", "Tarozidagi tugma, raqami"),
        ["Ничего не нашлось."] = ("Эч нерсе табылган жок.", "Nothing found.", "Hiçbir şey bulunamadı.", "Hech narsa topilmadi."),
        ["Товаров нет. Подключите весы."] = ("Товар жок. Таразаны туташтырыңыз.", "No goods. Connect a scale.", "Ürün yok. Tartıyı bağlayın.", "Tovar yo‘q. Tarozini ulang."),
        ["Нажмите на товар, чтобы поменять цену или кнопку."] = ("Баасын же баскычын өзгөртүү үчүн товарды басыңыз.", "Tap an item to change its price or key.", "Fiyatı veya tuşu değiştirmek için ürüne dokunun.", "Narx yoki tugmani o‘zgartirish uchun tovarni bosing."),
        ["Название и срок годности меняются на самих весах. Товары касса на весах не добавляет и не удаляет."] = ("Аталышы жана жарактуулук мөөнөтү таразанын өзүндө өзгөрөт. Касса таразада товарларды кошпойт жана өчүрбөйт.", "The name and shelf life are changed on the scale itself. The till does not add or delete goods on the scale.", "Ad ve son kullanma süresi tartının üzerinde değiştirilir. Kasa tartıda ürün eklemez ve silmez.", "Nomi va yaroqlilik muddati tarozining o‘zida o‘zgartiriladi. Kassa tarozida tovar qo‘shmaydi va o‘chirmaydi."),
        ["Цена должна быть числом, например 120,50"] = ("Баа сан болушу керек, мисалы 120,50", "The price must be a number, for example 120.50", "Fiyat bir sayı olmalı, örneğin 120,50", "Narx son bo‘lishi kerak, masalan 120,50"),
        ["Цен изменено"] = ("Баа өзгөрдү", "Prices changed", "Değişen fiyat", "Narxlar o‘zgardi"),
        ["Нет на весах, не добавлены"] = ("Таразада жок, кошулган жок", "Not on the scale, not added", "Tartıda yok, eklenmedi", "Tarozida yo‘q, qo‘shilmadi"),
        ["Цены и кнопки на весах"] = ("Баалар жана баскычтар таразада", "Prices and keys are on the scale", "Fiyatlar ve tuşlar tartıda", "Narxlar va tugmalar tarozida"),
        // страница «Настройки»
        ["Найти настройку"] = ("Жөндөөнү табуу", "Find a setting", "Ayar bul", "Sozlamani topish"),
        ["Записать на весы"] = ("Таразага жазуу", "Write to the scale", "Tartıya yaz", "Taroziga yozish"),
        ["Изменено настроек"] = ("Өзгөргөн жөндөөлөр", "Settings changed", "Değişen ayarlar", "O‘zgargan sozlamalar"),
        ["Настройки на весах"] = ("Жөндөөлөр таразада", "Settings are on the scale", "Ayarlar tartıda", "Sozlamalar tarozida"),
        ["Сначала подключите весы на странице «Весы»."] = ("Алгач «Тараза» бетинде таразаны туташтырыңыз.", "First connect a scale on the “Scales” page.", "Önce “Tartı” sayfasında tartıyı bağlayın.", "Avval «Tarozi» sahifasida tarozini ulang."),
        ["У этих весов настройки по сети не читаются."] = ("Бул таразанын жөндөөлөрү тармак аркылуу окулбайт.", "This scale’s settings cannot be read over the network.", "Bu tartının ayarları ağ üzerinden okunamıyor.", "Bu tarozining sozlamalari tarmoq orqali o‘qilmaydi."),
        ["Ничего не нашлось. Попробуйте другое слово, например «дата»."] = ("Эч нерсе табылган жок. Башка сөз жазыңыз, мисалы «дата».", "Nothing found. Try another word, for example “date”.", "Hiçbir şey bulunamadı. Başka bir sözcük deneyin, örneğin “tarih”.", "Hech narsa topilmadi. Boshqa so‘z yozing, masalan «sana»."),
        ["Печать"] = ("Басып чыгаруу", "Printing", "Yazdırma", "Chop etish"),
        ["Бумага"] = ("Кагаз", "Paper", "Kağıt", "Qog‘oz"),
        ["Что писать"] = ("Эмне жазылат", "What to print", "Ne yazılacak", "Nima yoziladi"),
        ["Дата и часы"] = ("Дата жана саат", "Date and clock", "Tarih ve saat", "Sana va soat"),
        ["Вес и деньги"] = ("Салмак жана акча", "Weight and money", "Ağırlık ve para", "Vazn va pul"),
        ["Экран и сон"] = ("Экран жана уйку", "Screen and sleep", "Ekran ve uyku", "Ekran va uyqu"),
        ["Запреты продавцу"] = ("Сатуучуга тыюулар", "Seller restrictions", "Satıcı kısıtlamaları", "Sotuvchiga cheklovlar"),
        // страница «Этикетка»
        ["Макеты"] = ("Макеттер", "Layouts", "Şablonlar", "Maketlar"),
        ["Пробная печать"] = ("Сынак басма", "Test print", "Deneme baskısı", "Sinov chop etish"),
        ["Размер"] = ("Өлчөмү", "Size", "Boyut", "O‘lcham"),
        ["Размер этикетки"] = ("Этикетка өлчөмү", "Label size", "Etiket boyutu", "Yorliq o‘lchami"),
        ["Поставить размер"] = ("Өлчөмдү коюу", "Set the size", "Boyutu ayarla", "O‘lchamni qo‘yish"),
        ["Ширина, мм"] = ("Туурасы, мм", "Width, mm", "Genişlik, mm", "Eni, mm"),
        ["Высота, мм"] = ("Бийиктиги, мм", "Height, mm", "Yükseklik, mm", "Balandligi, mm"),
        ["Что на этикетке"] = ("Этикеткада эмне бар", "What is on the label", "Etikette ne var", "Yorliqda nima bor"),
        ["Показать"] = ("Көрсөтүү", "Show", "Göster", "Ko‘rsatish"),
        ["Исправить"] = ("Оңдоо", "Fix", "Düzelt", "Tuzatish"),
        ["Картинка"] = ("Сүрөт", "Picture", "Resim", "Rasm"),
        ["Линия"] = ("Сызык", "Line", "Çizgi", "Chiziq"),
        ["Рамка"] = ("Алкак", "Frame", "Çerçeve", "Ramka"),
        ["Надпись"] = ("Жазуу", "Text", "Yazı", "Yozuv"),
        ["Штрихкод"] = ("Штрих-код", "Barcode", "Barkod", "Shtrix-kod"),
        ["Название товара"] = ("Аталышы", "Item name", "Ürün adı", "Nomi"),
        ["Цена за кг"] = ("Баасы (кг)", "Price/kg", "Kg fiyatı", "1 kg narxi"),
        ["Вес"] = ("Салмак", "Weight", "Ağırlık", "Vazn"),
        ["Годен до"] = ("Мөөнөтү", "Best before", "SKT", "Yaroqli"),
        ["Дата упаковки"] = ("Таңгак датасы", "Packed on", "Paket tarihi", "Qadoq sanasi"),
        ["Этикетка на весах"] = ("Таразадагы этикетка", "Label on the scale", "Tartıdaki etiket", "Tarozidagi yorliq"),
        ["Этикетка пустая"] = ("Этикетка бош", "The label is empty", "Etiket boş", "Yorliq bo‘sh"),
        ["Сначала исправьте красное под этикеткой"] = ("Алгач этикеткандын астындагы кызылды оңдоңуз", "First fix the red notes under the label", "Önce etiketin altındaki kırmızıları düzeltin", "Avval yorliq ostidagi qizilni tuzating"),
        ["Всё помещается, ничего не налезает."] = ("Баары батат, эч нерсе бири-бирине тийбейт.", "Everything fits, nothing overlaps.", "Her şey sığıyor, hiçbir şey üst üste binmiyor.", "Hammasi sig‘adi, hech narsa ustma-ust tushmaydi."),
        ["Макет ещё не на весах"] = ("Макет таразада азырынча жок", "The layout is not on the scale yet", "Şablon henüz tartıda değil", "Maket hali tarozida emas"),
        ["Печатать прежнюю"] = ("Мурдагысын басуу", "Print the old one", "Eskisini yazdır", "Avvalgisini chop etish"),
        ["Отправить новую"] = ("Жаңысын жөнөтүү", "Send the new one", "Yenisini gönder", "Yangisini yuborish"),
        ["Нет кнопки"] = ("Баскыч жок", "No key", "Tuş yok", "Tugma yo‘q"),
        ["Как пользоваться"] = ("Кантип колдонуу", "How to use", "Nasıl kullanılır", "Qanday foydalanish"),
        ["Макет удалён"] = ("Макет өчүрүлдү", "Layout deleted", "Şablon silindi", "Maket o‘chirildi"),
        ["Название, чтобы сохранить мой макет"] = ("Макетимди сактоо үчүн аталышы", "A name to save my layout", "Şablonumu kaydetmek için ad", "Maketimni saqlash uchun nom"),
        ["Напишите название макета."] = ("Макеттин аталышын жазыңыз.", "Type a name for the layout.", "Şablon için bir ad yazın.", "Maket nomini yozing."),
        ["Копия повреждена."] = ("Көчүрмө бузулган.", "The copy is damaged.", "Kopya bozuk.", "Nusxa buzilgan."),
        ["Сначала выберите весы."] = ("Алгач таразаны тандаңыз.", "Choose a scale first.", "Önce tartıyı seçin.", "Avval tarozini tanlang."),
        // страница «Товары» (дополнение)
        ["Показано: {0} из {1}"] = ("Көрсөтүлдү: {1} ичинен {0}", "Shown: {0} of {1}", "Gösterilen: {0} / {1}", "Ko‘rsatildi: {1} tadan {0} ta"),
        ["Изменено и не отправлено: {0}"] = ("Өзгөргөн, бирок жөнөтүлө элек: {0}", "Changed and not sent: {0}", "Değişti ve gönderilmedi: {0}", "O‘zgargan, lekin yuborilmagan: {0}"),
        ["Номер кнопки от 1 до {0}"] = ("Баскыч номери: 1 – {0}", "Key number from 1 to {0}", "Tuş numarası 1 ile {0} arasında olmalı", "Tugma raqami 1 dan {0} gacha"),
        // страница «Весы» (дополнение)
        ["Весов под рукой нет"] = ("Тараза жок болсо", "No scale at hand", "Elinizde tartı yok", "Tarozi qo‘lda yo‘q"),
        ["Учебные весы живут внутри программы и говорят на настоящем языке весов."] = ("Окутуучу тараза программанын ичинде иштейт жана чыныгы тараза тилинде сүйлөйт.", "The practice scale lives inside the program and speaks the real language of scales.", "Deneme tartısı programın içinde çalışır ve gerçek tartı diliyle konuşur.", "O‘quv tarozisi dastur ichida ishlaydi va tarozining haqiqiy tilida gaplashadi."),
        ["Учебные весы, новые"] = ("Окутуучу тараза, жаңы", "Practice scale, new", "Deneme tartısı, yeni", "O‘quv tarozisi, yangi"),
        ["Учебные весы, старые"] = ("Окутуучу тараза, эски", "Practice scale, old", "Deneme tartısı, eski", "O‘quv tarozisi, eski"),
        ["версия неизвестна"] = ("версиясы белгисиз", "version unknown", "sürüm bilinmiyor", "versiyasi noma’lum"),
        ["товаров"] = ("товар", "items", "ürün", "tovar"),
        ["Эти весы такое не умеют."] = ("Бул тараза мындайды билбейт.", "These scales cannot do this.", "Bu tartı bunu yapamaz.", "Bu tarozi buni bajara olmaydi."),
        // страница «Этикетка»: части, размеры, подсказки
        ["Сумма к оплате"] = ("Төлөнүүчү сумма", "Amount to pay", "Ödenecek tutar", "To‘lov summasi"),
        ["Время упаковки"] = ("Таңгактоо убактысы", "Packing time", "Paketleme saati", "Qadoqlash vaqti"),
        ["Код товара"] = ("Товар коду", "Item code", "Ürün kodu", "Tovar kodi"),
        ["Аккуратная"] = ("Тыкан", "Neat", "Düzenli", "Ixcham"),
        ["Крупная сумма"] = ("Ири сумма", "Large total", "Büyük tutar", "Yirik summa"),
        ["С названием магазина"] = ("Дүкөндүн аты менен", "With the shop name", "Mağaza adıyla", "Do‘kon nomi bilan"),
        ["Только главное"] = ("Негизгиси гана", "Essentials only", "Yalnızca temel", "Faqat asosiysi"),
        ["Готовый под этот размер"] = ("Бул өлчөмгө даяр", "Ready-made for this size", "Bu boyuta hazır", "Shu o‘lchamga tayyor"),
        ["Поле {0}"] = ("Талаа {0}", "Field {0}", "Alan {0}", "Maydon {0}"),
        ["Рамка «{0}»"] = ("«{0}» алкагы", "Frame “{0}”", "“{0}” çerçevesi", "«{0}» ramkasi"),
        ["Рисунок с весов"] = ("Таразадагы сүрөт", "Picture from the scale", "Tartıdaki resim", "Tarozidagi rasm"),
        ["мм"] = ("мм", "mm", "mm", "mm"),
        ["самый мелкий"] = ("эң майда", "smallest", "en küçük", "eng mayda"),
        ["мелкий"] = ("майда", "small", "küçük", "mayda"),
        ["обычный"] = ("кадимки", "normal", "normal", "oddiy"),
        ["огромные цифры"] = ("өтө чоң цифралар", "huge digits", "dev rakamlar", "katta raqamlar"),
        ["широкий"] = ("кенен", "wide", "geniş", "keng"),
        ["высокий"] = ("бийик", "tall", "uzun", "baland"),
        ["крупный"] = ("ири", "large", "büyük", "yirik"),
        ["особый"] = ("өзгөчө", "custom", "özel", "maxsus"),
        ["Макет повреждён."] = ("Макет бузулган.", "The layout is damaged.", "Şablon bozuk.", "Maket buzilgan."),
        ["Нет штрихкода: касса не сможет прочитать этикетку."] = ("Штрих-код жок: касса этикетканы окуй албайт.", "No barcode: the till will not be able to read the label.", "Barkod yok: kasa etiketi okuyamaz.", "Shtrix-kod yo‘q: kassa yorliqni o‘qiy olmaydi."),
        ["{0}: не помещается."] = ("{0}: батпайт.", "{0}: does not fit.", "{0}: sığmıyor.", "{0}: sig‘mayapti."),
        ["{0} и {1}: налезают друг на друга."] = ("{0} жана {1}: бири-бирине тийип турат.", "{0} and {1}: overlap each other.", "{0} ve {1}: üst üste biniyor.", "{0} va {1}: bir-biriga ustma-ust tushyapti."),
        ["Штрихкод у самого края: сканер может не прочитать."] = ("Штрих-код четинде: сканер окубай калышы мүмкүн.", "The barcode is at the very edge: the scanner may fail to read it.", "Barkod kenara çok yakın: tarayıcı okuyamayabilir.", "Shtrix-kod chetida: skaner o‘qiy olmasligi mumkin."),
        ["{0} слишком близко к штрихкоду."] = ("{0} штрих-кодго өтө жакын.", "{0} is too close to the barcode.", "{0} barkoda çok yakın.", "{0} shtrix-kodga juda yaqin."),
        ["Сумма от 1000 сом не поместится: сдвиньте её левее."] = ("1000 сомдон ашкан сумма батпайт: сол жакка жылдырыңыз.", "A total of 1000 som or more will not fit: move it to the left.", "1000 somdan büyük tutar sığmaz: sola kaydırın.", "1000 so‘mdan katta summa sig‘maydi: uni chapga siljiting."),
        // страница «Этикетка»: правая панель и окна
        ["Вернуть отменённое"] = ("Кайра аткаруу", "Redo", "Yinele", "Qayta bajarish"),
        ["1. Нажмите на часть этикетки."] = ("1. Этикетканын бир бөлүгүн басыңыз.", "1. Tap a part of the label.", "1. Etiketin bir parçasına dokunun.", "1. Yorliqning biror qismini bosing."),
        ["2. Перетащите её или поменяйте здесь."] = ("2. Аны сүйрөңүз же бул жерден өзгөртүңүз.", "2. Drag it or change it here.", "2. Sürükleyin veya burada değiştirin.", "2. Uni sudrab o‘tkazing yoki shu yerda o‘zgartiring."),
        ["3. Нажмите «Отправить на весы»."] = ("3. «Таразага жөнөтүү» баскычын басыңыз.", "3. Press “Send to the scale”.", "3. “Tartıya gönder” düğmesine basın.", "3. «Taroziga yuborish» tugmasini bosing."),
        ["Испортить нельзя: есть «Отменить», а прежняя этикетка сохраняется копией."] = ("Бузуу мүмкүн эмес: «Артка кайтаруу» бар, мурдагы этикетка көчүрмө болуп сакталат.", "You cannot break anything: there is “Undo”, and the previous label is saved as a copy.", "Bozmak mümkün değil: “Geri al” var, önceki etiket kopya olarak saklanır.", "Buzib bo‘lmaydi: «Bekor qilish» bor, avvalgi yorliq nusxa sifatida saqlanadi."),
        ["Очистить этикетку"] = ("Этикетканы тазалоо", "Clear the label", "Etiketi temizle", "Yorliqni tozalash"),
        ["Эти линии и подписи лежали на весах одной картинкой. Двигать их по одной нельзя: уберите рисунок и нарисуйте свои."] = ("Бул сызыктар менен жазуулар таразада бир сүрөт болуп турган. Аларды бирден жылдырууга болбойт: сүрөттү алып салып, өзүңүздүкүн тартыңыз.", "These lines and captions were stored on the scale as one picture. They cannot be moved one by one: remove the picture and draw your own.", "Bu çizgiler ve yazılar tartıda tek bir resim olarak duruyordu. Tek tek taşınamazlar: resmi kaldırıp kendinizinkini çizin.", "Bu chiziqlar va yozuvlar tarozida bitta rasm bo‘lib turgan. Ularni birma-bir siljitib bo‘lmaydi: rasmni olib tashlab, o‘zingiznikini chizing."),
        ["Что написать"] = ("Эмне жазуу керек", "What to write", "Ne yazılacak", "Nima yozish kerak"),
        ["Заголовок рамки"] = ("Алкактын аталышы", "Frame title", "Çerçeve başlığı", "Ramka sarlavhasi"),
        ["Подпись сверху"] = ("Үстүндөгү жазуу", "Caption above", "Üstteki yazı", "Yuqoridagi yozuv"),
        ["без подписи"] = ("жазуусуз", "no caption", "yazısız", "yozuvsiz"),
        ["Размер штрихкода меняют сами весы. Слева и справа оставьте пустое место."] = ("Штрих-коддун өлчөмүн тараза өзү өзгөртөт. Сол жана оң жагында бош орун калтырыңыз.", "The scale changes the barcode size itself. Leave empty space on the left and right.", "Barkodun boyutunu tartı kendisi değiştirir. Sol ve sağda boş yer bırakın.", "Shtrix-kod o‘lchamini tarozining o‘zi o‘zgartiradi. Chap va o‘ng tomonda bo‘sh joy qoldiring."),
        ["Весы впишут сами: {0}"] = ("Тараза өзү жазат: {0}", "The scale will fill this in itself: {0}", "Tartı kendisi yazacak: {0}", "Tarozi o‘zi yozadi: {0}"),
        ["толщина"] = ("жоондук", "thickness", "kalınlık", "qalinlik"),
        ["Повернуть"] = ("Буруу", "Rotate", "Döndür", "Burish"),
        ["Чтобы растянуть, потяните за кружок в углу."] = ("Чоңойтуу үчүн бурчтагы тегерекчени тартыңыз.", "To resize, drag the circle in the corner.", "Boyutlandırmak için köşedeki daireyi sürükleyin.", "Kattalashtirish uchun burchakdagi doirani torting."),
        ["Влево"] = ("Солго", "Left", "Sola", "Chapga"),
        ["Вверх"] = ("Өйдө", "Up", "Yukarı", "Yuqoriga"),
        ["Вниз"] = ("Төмөн", "Down", "Aşağı", "Pastga"),
        ["Вправо"] = ("Оңго", "Right", "Sağa", "O‘ngga"),
        ["Подвинуть"] = ("Жылдыруу", "Move", "Taşı", "Siljitish"),
        ["Название весы всегда ставят по центру."] = ("Аталышын тараза ар дайым ортого коёт.", "The scale always puts the name in the center.", "Tartı adı her zaman ortaya yerleştirir.", "Nomni tarozi har doim o‘rtaga qo‘yadi."),
        ["Поставить по центру"] = ("Ортого коюу", "Center", "Ortala", "O‘rtaga qo‘yish"),
        ["Убрать с этикетки"] = ("Этикеткадан алып салуу", "Remove from the label", "Etiketten kaldır", "Yorliqdan olib tashlash"),
        ["Убрано: {0}"] = ("Алынды: {0}", "Removed: {0}", "Kaldırıldı: {0}", "Olib tashlandi: {0}"),
        ["Картинка для этикетки"] = ("Этикетка үчүн сүрөт", "Picture for the label", "Etiket için resim", "Yorliq uchun rasm"),
        ["Это не картинка. Выберите файл PNG или JPG."] = ("Бул сүрөт эмес. PNG же JPG файлын тандаңыз.", "This is not a picture. Choose a PNG or JPG file.", "Bu bir resim değil. PNG veya JPG dosyası seçin.", "Bu rasm emas. PNG yoki JPG faylini tanlang."),
        ["Подогнать мой макет"] = ("Макетимди ылайыктоо", "Fit my layout", "Şablonumu uyarla", "Maketimni moslashtirish"),
        ["Расставить заново"] = ("Кайрадан тизүү", "Arrange again", "Yeniden diz", "Qaytadan joylashtirish"),
        ["Померьте одну этикетку линейкой вместе с белыми полями."] = ("Бир этикетканы ак талааларын кошо сызгыч менен өлчөңүз.", "Measure one label with a ruler, including the white margins.", "Bir etiketi beyaz kenar boşluklarıyla birlikte cetvelle ölçün.", "Bitta yorliqni oq chetlari bilan birga chizg‘ich bilan o‘lchang."),
        ["Ширина 25–58, высота 20–60."] = ("Туурасы 25–58, бийиктиги 20–60.", "Width 25–58, height 20–60.", "Genişlik 25–58, yükseklik 20–60.", "Eni 25–58, balandligi 20–60."),
        ["Размер {0}"] = ("Өлчөмү {0}", "Size {0}", "Boyut {0}", "O‘lcham {0}"),
        ["Открыт макет «{0}»"] = ("«{0}» макети ачылды", "Layout “{0}” opened", "“{0}” şablonu açıldı", "«{0}» maketi ochildi"),
        ["Весы напечатают прежнюю этикетку, пока не отправите новую."] = ("Жаңысын жөнөтмөйүнчө тараза мурдагы этикетканы басып чыгарат.", "The scale will print the previous label until you send the new one.", "Yenisini göndermeyene kadar tartı önceki etiketi yazdırır.", "Yangisini yubormaguncha tarozi avvalgi yorliqni chop etadi."),
        ["Ни на одной кнопке весов нет товара. Поставьте товар на кнопку на странице «Товары»."] = ("Таразанын бир дагы баскычында товар жок. «Товарлар» бетинде баскычка товар коюңуз.", "No scale key has an item. Assign an item to a key on the “Goods” page.", "Tartının hiçbir tuşunda ürün yok. “Ürünler” sayfasında bir tuşa ürün atayın.", "Tarozining birorta tugmasida tovar yo‘q. «Tovarlar» sahifasida tugmaga tovar qo‘ying."),
        ["1. Положите что-нибудь на весы."] = ("1. Таразага бир нерсе коюңуз.", "1. Put something on the scale.", "1. Tartıya bir şey koyun.", "1. Tarozi ustiga biror narsa qo‘ying."),
        ["2. Нажмите на весах кнопку {0}: «{1}»."] = ("2. Таразада {0}-баскычты басыңыз: «{1}».", "2. Press key {0} on the scale: “{1}”.", "2. Tartıda {0} numaralı tuşa basın: “{1}”.", "2. Tarozida {0}-tugmani bosing: «{1}»."),
        ["3. Нажмите на весах кнопку печати."] = ("3. Таразада басып чыгаруу баскычын басыңыз.", "3. Press the print key on the scale.", "3. Tartıda yazdırma tuşuna basın.", "3. Tarozida chop etish tugmasini bosing."),
        ["По сети такие весы этикетку не печатают, только с кнопки."] = ("Мындай тараза этикетканы тармак аркылуу басып чыгарбайт, баскычтан гана.", "Such scales do not print a label over the network, only from the key.", "Bu tartılar etiketi ağ üzerinden yazdırmaz, yalnızca tuştan yazdırır.", "Bunday tarozilar yorliqni tarmoq orqali chop etmaydi, faqat tugmadan."),
        // страница «Настройки»
        ["сейчас"] = ("азыр", "now", "şu an", "hozir"),
        ["Скорость печати"] = ("Басып чыгаруу ылдамдыгы", "Print speed", "Yazdırma hızı", "Chop etish tezligi"),
        ["Бледно: поставьте медленнее. Мажет: быстрее."] = ("Бозомук болсо: жайыраак коюңуз. Жаюлып кетсе: ылдамыраак.", "Too pale: set it slower. Smears: set it faster.", "Soluksa: daha yavaş yapın. Bulaşıyorsa: daha hızlı yapın.", "Rangsiz bo‘lsa: sekinroq qo‘ying. Yoyilib ketsa: tezroq qo‘ying."),
        ["самая быстрая"] = ("эң ылдам", "fastest", "en hızlı", "eng tez"),
        ["самая медленная"] = ("эң жай", "slowest", "en yavaş", "eng sekin"),
        ["Сколько одинаковых этикеток"] = ("Бирдей этикеткалардын саны", "Number of identical labels", "Aynı etiketlerin sayısı", "Bir xil yorliqlar soni"),
        ["0 или 1: одна."] = ("0 же 1: бирөө.", "0 or 1: one.", "0 veya 1: bir tane.", "0 yoki 1: bitta."),
        ["Печатать сразу после взвешивания"] = ("Таразага тартылганда дароо басып чыгаруу", "Print right after weighing", "Tartımdan hemen sonra yazdır", "Tortilgandan keyin darhol chop etish"),
        ["Включается вместе с весами."] = ("Тараза менен бирге күйөт.", "Turns on together with the scale.", "Tartıyla birlikte açılır.", "Tarozi bilan birga yoqiladi."),
        ["Если на весах пусто"] = ("Таразада бош болсо", "If the scale is empty", "Tartı boşsa", "Tarozi bo‘sh bo‘lsa"),
        ["не печатать"] = ("басып чыгарбоо", "do not print", "yazdırma", "chop etmaslik"),
        ["печатать по кнопке"] = ("баскыч менен басып чыгаруу", "print on key press", "tuşla yazdır", "tugma bilan chop etish"),
        ["печатать самим"] = ("өзү басып чыгаруу", "print automatically", "kendisi yazdırsın", "o‘zi chop etsin"),
        ["Печатать товар с ценой 0"] = ("Баасы 0 болгон товарды басып чыгаруу", "Print an item with price 0", "Fiyatı 0 olan ürünü yazdır", "Narxi 0 bo‘lgan tovarni chop etish"),
        ["Не печатать сразу после смены цены"] = ("Баа өзгөргөндөн кийин дароо басып чыгарбоо", "Do not print right after a price change", "Fiyat değişince hemen yazdırma", "Narx o‘zgargandan keyin darhol chop etmaslik"),
        ["Сдвинуть печать вправо"] = ("Басманы оңго жылдыруу", "Shift printing to the right", "Baskıyı sağa kaydır", "Chopni o‘ngga siljitish"),
        ["Если слева текст обрезается."] = ("Сол жагында текст кесилип калса.", "If the text is cut off on the left.", "Soldaki yazı kesiliyorsa.", "Agar chap tomonda matn kesilsa."),
        ["Сдвинуть печать по длине"] = ("Басманы узундугу боюнча жылдыруу", "Shift printing along the length", "Baskıyı uzunlamasına kaydır", "Chopni uzunlik bo‘yicha siljitish"),
        ["Если печать заезжает на соседнюю этикетку. 9: середина."] = ("Басма коңшу этикеткага өтүп кетсе. 9: орто.", "If printing runs onto the neighboring label. 9: middle.", "Baskı komşu etikete taşıyorsa. 9: orta.", "Agar chop qo‘shni yorliqqa o‘tib ketsa. 9: o‘rta."),
        ["Выдвигать этикетку для отрыва"] = ("Үзүү үчүн этикетканы чыгаруу", "Feed the label out for tearing", "Koparmak için etiketi dışarı sür", "Yorliqni yirtish uchun chiqarish"),
        ["Прибавляйте понемногу."] = ("Аз-аздан кошуңуз.", "Add a little at a time.", "Azar azar artırın.", "Oz-ozdan qo‘shing."),
        ["Ждать, пока снимут этикетку"] = ("Этикетка алынгыча күтүү", "Wait until the label is taken", "Etiket alınana kadar bekle", "Yorliq olinguncha kutish"),
        ["Следующая не выйдет, пока не сняли эту."] = ("Бул алынмайынча кийинкиси чыкпайт.", "The next one will not come out until this one is taken.", "Bu alınmadan sonraki çıkmaz.", "Bu olinmaguncha keyingisi chiqmaydi."),
        ["Как повернуть печать"] = ("Басманы кантип буруу", "How to rotate printing", "Baskı nasıl döndürülsün", "Chopni qanday burish"),
        ["обычно"] = ("кадимкидей", "normal", "normal", "odatdagidek"),
        ["вверх ногами"] = ("оодарылган", "upside down", "ters", "teskari"),
        ["на бок вправо"] = ("оң жакка жаткыруу", "sideways, to the right", "sağa yatık", "o‘ngga yotiq"),
        ["на бок влево"] = ("сол жакка жаткыруу", "sideways, to the left", "sola yatık", "chapga yotiq"),
        ["Какая бумага"] = ("Кандай кагаз", "Which paper", "Hangi kağıt", "Qanday qog‘oz"),
        ["Лента: чековая бумага без промежутков."] = ("Лента: аралыксыз чек кагазы.", "Roll: receipt paper without gaps.", "Rulo: aralıksız fiş kağıdı.", "Lenta: oraliqsiz chek qog‘ozi."),
        ["этикетки"] = ("этикеткалар", "labels", "etiketler", "yorliqlar"),
        ["чековая лента"] = ("чек лентасы", "receipt roll", "fiş rulosu", "chek lentasi"),
        ["Линии и подписи на этикетке"] = ("Этикеткадагы сызыктар жана жазуулар", "Lines and captions on the label", "Etiketteki çizgiler ve yazılar", "Yorliqdagi chiziqlar va yozuvlar"),
        ["Если выключить, останутся только цифры и штрихкод."] = ("Өчүрсөңүз, цифралар менен штрих-код гана калат.", "If turned off, only the digits and the barcode remain.", "Kapatırsanız yalnızca rakamlar ve barkod kalır.", "O‘chirsangiz, faqat raqamlar va shtrix-kod qoladi."),
        ["Сжимать длинное название"] = ("Узун аталышты кысуу", "Squeeze a long name", "Uzun adı sıkıştır", "Uzun nomni siqish"),
        ["Чтобы влезло в строку."] = ("Саптын ичине батышы үчүн.", "So that it fits in the line.", "Satıra sığması için.", "Qatorga sig‘ishi uchun."),
        ["«/Кг» после цены"] = ("Баанын артында «/Кг»", "“/Kg” after the price", "Fiyattan sonra “/Kg”", "Narxdan keyin «/Kg»"),
        ["«Кг» после веса"] = ("Салмактын артында «Кг»", "“Kg” after the weight", "Ağırlıktan sonra “Kg”", "Vazndan keyin «Kg»"),
        ["Печатать время рядом с датой"] = ("Датанын жанына убакытты да басуу", "Print the time next to the date", "Saati tarihin yanına yazdır", "Sana yoniga vaqtni ham chop etish"),
        ["Отмечать скидку на этикетке"] = ("Арзандатууну этикеткада белгилөө", "Mark the discount on the label", "İndirimi etikette işaretle", "Chegirmani yorliqda belgilash"),
        ["Порядок даты"] = ("Датанын тартиби", "Date order", "Tarih sırası", "Sana tartibi"),
        ["день-месяц-год"] = ("күн-ай-жыл", "day-month-year", "gün-ay-yıl", "kun-oy-yil"),
        ["месяц-день-год"] = ("ай-күн-жыл", "month-day-year", "ay-gün-yıl", "oy-kun-yil"),
        ["год-месяц-день"] = ("жыл-ай-күн", "year-month-day", "yıl-ay-gün", "yil-oy-kun"),
        ["Год"] = ("Жыл", "Year", "Yıl", "Yil"),
        ["Брать время с компьютера"] = ("Убакытты компьютерден алуу", "Take the time from the computer", "Saati bilgisayardan al", "Vaqtni kompyuterdan olish"),
        ["Часы сверяются при каждом подключении."] = ("Саат ар бир туташууда тууралана.", "The clock is synchronized at every connection.", "Saat her bağlantıda eşitlenir.", "Soat har bir ulanishda tekshiriladi."),
        ["Не дёргаться от ветра и вентилятора"] = ("Шамалдан жана желдеткичтен термелбөө", "Ignore wind and fan vibration", "Rüzgârdan ve vantilatörden etkilenme", "Shamol va ventilyatordan titramaslik"),
        ["Как округлять сумму"] = ("Сумманы кантип тегеректөө", "How to round the total", "Tutar nasıl yuvarlansın", "Summani qanday yaxlitlash"),
        ["Сверьте сумму с кассой после смены."] = ("Өзгөрткөндөн кийин сумманы касса менен салыштырыңыз.", "Compare the total with the till after the change.", "Değişiklikten sonra tutarı kasayla karşılaştırın.", "O‘zgartirgandan keyin summani kassa bilan solishtiring."),
        ["обычно: 2,45 → 2,5"] = ("кадимкидей: 2,45 → 2,5", "normal: 2.45 → 2.5", "normal: 2,45 → 2,5", "odatdagidek: 2,45 → 2,5"),
        ["всегда вверх: 2,41 → 2,5"] = ("дайыма жогору: 2,41 → 2,5", "always up: 2.41 → 2.5", "hep yukarı: 2,41 → 2,5", "doim yuqoriga: 2,41 → 2,5"),
        ["до половины: 1,30 → 1,50"] = ("жарымына чейин: 1,30 → 1,50", "to the half: 1.30 → 1.50", "yarıma kadar: 1,30 → 1,50", "yarmigacha: 1,30 → 1,50"),
        ["Знаки в сумме"] = ("Суммадагы белгилер", "Digits in the total", "Tutardaki basamaklar", "Summadagi raqamlar"),
        ["Показывать «сом/Кг» на экране весов"] = ("Таразанын экранында «сом/Кг» көрсөтүү", "Show “som/Kg” on the scale screen", "Tartı ekranında “som/Kg” göster", "Tarozi ekranida «so‘m/Kg» ko‘rsatish"),
        ["Единица рядом с ценой и суммой."] = ("Баанын жана сумманын жанындагы бирдик.", "The unit next to the price and total.", "Fiyat ve tutarın yanındaki birim.", "Narx va summa yonidagi birlik."),
        ["Допуск при фасовке, %"] = ("Таңгактоодогу четтөө, %", "Packing tolerance, %", "Paketleme toleransı, %", "Qadoqlashdagi og‘ish, %"),
        ["На сколько вес пачки может отличаться."] = ("Таңгактын салмагы канчага айырмаланышы мүмкүн.", "By how much the pack weight may differ.", "Paket ağırlığı ne kadar farklı olabilir.", "Qadoq vazni qanchaga farq qilishi mumkin."),
        ["Яркость экрана"] = ("Экрандын жарыктыгы", "Screen brightness", "Ekran parlaklığı", "Ekran yorqinligi"),
        ["самая яркая"] = ("эң жарык", "brightest", "en parlak", "eng yorqin"),
        ["ярче"] = ("жарыгыраак", "brighter", "daha parlak", "yorqinroq"),
        ["средняя"] = ("орточо", "medium", "orta", "o‘rtacha"),
        ["темнее"] = ("караңгыраак", "darker", "daha koyu", "qoraroq"),
        ["самая тёмная"] = ("эң караңгы", "darkest", "en koyu", "eng qora"),
        ["Засыпать без работы, минут"] = ("Иштебесе уктап калуу, мүнөт", "Sleep when idle, minutes", "Boşta uyku, dakika", "Ishsiz uxlab qolish, daqiqa"),
        ["0: не засыпать."] = ("0: уктабайт.", "0: never sleep.", "0: uyumaz.", "0: uxlamaydi."),
        ["Запретить менять цену на весах"] = ("Таразада бааны өзгөртүүгө тыюу салуу", "Forbid changing the price on the scale", "Tartıda fiyat değiştirmeyi yasakla", "Tarozida narxni o‘zgartirishni taqiqlash"),
        ["Продавец не сможет вбить свою цену."] = ("Сатуучу өз баасын киргизе албайт.", "The seller will not be able to enter their own price.", "Satıcı kendi fiyatını giremez.", "Sotuvchi o‘z narxini kirita olmaydi."),
        ["Менять цену долгим нажатием"] = ("Бааны узак басуу менен өзгөртүү", "Change the price with a long press", "Fiyatı uzun basarak değiştir", "Narxni uzoq bosib o‘zgartirish"),
        ["Держать кнопку «Цена», и новая цена останется."] = ("«Баа» баскычын кармап турсаңыз, жаңы баа калат.", "Hold the “Price” key and the new price stays.", "“Fiyat” tuşunu basılı tutun, yeni fiyat kalır.", "«Narx» tugmasini bosib turing, yangi narx qoladi."),
        ["Запретить менять товары на весах"] = ("Таразада товарларды өзгөртүүгө тыюу салуу", "Forbid changing items on the scale", "Tartıda ürün değiştirmeyi yasakla", "Tarozida tovarlarni o‘zgartirishni taqiqlash"),
        ["Менять можно только с компьютера."] = ("Компьютерден гана өзгөртүүгө болот.", "They can be changed only from the computer.", "Yalnızca bilgisayardan değiştirilebilir.", "Faqat kompyuterdan o‘zgartirish mumkin."),
        ["Запретить скидки"] = ("Арзандатууларга тыюу салуу", "Forbid discounts", "İndirimleri yasakla", "Chegirmalarni taqiqlash"),
        ["Запретить вычитать тару"] = ("Таранын салмагын кемитүүгө тыюу салуу", "Forbid subtracting tare", "Dara düşmeyi yasakla", "Idish vaznini ayirishni taqiqlash"),
        ["Только кнопки товаров"] = ("Товар баскычтары гана", "Item keys only", "Yalnızca ürün tuşları", "Faqat tovar tugmalari"),
        ["Набрать код вручную не получится."] = ("Кодду кол менен терүүгө болбойт.", "The code cannot be typed by hand.", "Kod elle girilemez.", "Kodni qo‘lda terib bo‘lmaydi."),
        // сообщения об ошибках из Rongta.Scales (Editor показывает их словами)
        ["У товара с кодом {0} нет названия."] = ("{0} кодундагы товардын аталышы жок.", "The item with code {0} has no name.", "{0} kodlu ürünün adı yok.", "{0} kodli tovarning nomi yo‘q."),
        ["Код товара «{0}» должен быть от 1 до 999999."] = ("«{0}» товарынын коду 1ден 999999га чейин болушу керек.", "The code of item “{0}” must be from 1 to 999999.", "“{0}” ürününün kodu 1 ile 999999 arasında olmalı.", "«{0}» tovarining kodi 1 dan 999999 gacha bo‘lishi kerak."),
        ["Проверьте цену товара «{0}»."] = ("«{0}» товарынын баасын текшериңиз.", "Check the price of item “{0}”.", "“{0}” ürününün fiyatını kontrol edin.", "«{0}» tovarining narxini tekshiring."),
        ["Такой размер этикетки весы не поймут."] = ("Тараза этикетканын мындай өлчөмүн түшүнбөйт.", "The scale will not accept such a label size.", "Tartı bu etiket boyutunu kabul etmez.", "Tarozi yorliqning bunday o‘lchamini qabul qilmaydi."),
        ["Картинка этикетки неполная."] = ("Этикетканын сүрөтү толук эмес.", "The label picture is incomplete.", "Etiket resmi eksik.", "Yorliq rasmi to‘liq emas."),
        ["Часть этикетки вышла за край или повторяется."] = ("Этикетканын бир бөлүгү четинен чыгып кеткен же кайталанган.", "A part of the label goes beyond the edge or is repeated.", "Etiketin bir parçası kenardan taşıyor veya tekrarlanıyor.", "Yorliqning bir qismi chetdan chiqib ketgan yoki takrorlangan."),
        ["Это весы другого поколения. Сначала узнайте их через RongtaDetector."] = ("Бул башка муундагы тараза. Алгач аны RongtaDetector аркылуу аныктаңыз.", "These are scales of another generation. Identify them with RongtaDetector first.", "Bu başka nesil bir tartı. Önce RongtaDetector ile tanıyın.", "Bu boshqa avlod tarozisi. Avval uni RongtaDetector orqali aniqlang."),
        ["Список товаров пуст. Пустой список на весы не отправляем."] = ("Товарлар тизмеси бош. Бош тизме таразага жөнөтүлбөйт.", "The goods list is empty. An empty list is not sent to the scale.", "Ürün listesi boş. Boş liste tartıya gönderilmez.", "Tovarlar ro‘yxati bo‘sh. Bo‘sh ro‘yxat taroziga yuborilmaydi."),
        ["Слишком много товаров: {0}. Можно {1}."] = ("Товарлар өтө көп: {0}. Эң көбү {1}.", "Too many items: {0}. The limit is {1}.", "Çok fazla ürün: {0}. Sınır {1}.", "Tovarlar juda ko‘p: {0}. Ruxsat etilgani {1}."),
        ["Код {0} стоит у двух товаров."] = ("{0} коду эки товарда турат.", "Code {0} is used by two items.", "{0} kodu iki üründe var.", "{0} kodi ikkita tovarda turibdi."),
        ["На кнопке стоит товар, которого нет в списке."] = ("Баскычта тизмеде жок товар турат.", "A key has an item that is not in the list.", "Bir tuşta listede olmayan ürün var.", "Tugmada ro‘yxatda yo‘q tovar turibdi."),
        ["Проверьте цены: есть неправильное число."] = ("Бааларды текшериңиз: туура эмес сан бар.", "Check the prices: there is a wrong number.", "Fiyatları kontrol edin: yanlış bir sayı var.", "Narxlarni tekshiring: noto‘g‘ri son bor."),
        ["Цена не поменялась у кодов: {0}"] = ("Баа өзгөргөн жок, коддор: {0}", "The price did not change for codes: {0}", "Şu kodlarda fiyat değişmedi: {0}", "Quyidagi kodlarda narx o‘zgarmadi: {0}"),
        ["Кнопок на весах {0}, а передано {1}."] = ("Таразада {0} баскыч бар, ал эми {1} берилди.", "The scale has {0} keys, but {1} were given.", "Tartıda {0} tuş var, ancak {1} tuş verildi.", "Tarozida {0} ta tugma bor, lekin {1} ta berildi."),
        ["На кнопке стоит товар, которого нет на весах."] = ("Баскычта таразада жок товар турат.", "A key has an item that is not on the scale.", "Bir tuşta tartıda olmayan ürün var.", "Tugmada tarozida yo‘q tovar turibdi."),
        ["Кнопки записались с ошибкой. Отправьте ещё раз."] = ("Баскычтар ката менен жазылды. Дагы бир жолу жөнөтүңүз.", "The keys were written with an error. Send again.", "Tuşlar hatalı yazıldı. Tekrar gönderin.", "Tugmalar xato bilan yozildi. Yana yuboring."),
        ["Настройку 0x{0} = {1} записать нельзя."] = ("0x{0} = {1} жөндөөсүн жазууга болбойт.", "Setting 0x{0} = {1} cannot be written.", "0x{0} = {1} ayarı yazılamaz.", "0x{0} = {1} sozlamasini yozib bo‘lmaydi."),
        ["Не все товары записались. Отправьте ещё раз или верните копию."] = ("Бардык товарлар жазылган жок. Дагы бир жолу жөнөтүңүз же көчүрмөнү кайтарыңыз.", "Not all items were written. Send again or restore the copy.", "Tüm ürünler yazılmadı. Tekrar gönderin veya kopyayı geri yükleyin.", "Barcha tovarlar yozilmadi. Yana yuboring yoki nusxani qaytaring."),
        ["Весы не приняли настройку 0x{0}."] = ("Тараза 0x{0} жөндөөсүн кабыл алган жок.", "The scale did not accept setting 0x{0}.", "Tartı 0x{0} ayarını kabul etmedi.", "Tarozi 0x{0} sozlamasini qabul qilmadi."),
        ["Этикетка записалась с ошибкой. Отправьте ещё раз."] = ("Этикетка ката менен жазылды. Дагы бир жолу жөнөтүңүз.", "The label was written with an error. Send again.", "Etiket hatalı yazıldı. Tekrar gönderin.", "Yorliq xato bilan yozildi. Yana yuboring."),
        ["Ответ весов повреждён."] = ("Таразанын жообу бузулган.", "The scale reply is damaged.", "Tartının yanıtı bozuk.", "Tarozi javobi buzilgan."),
        ["Весы отказались выполнить {0}."] = ("Тараза {0} буйругун аткарган жок.", "The scale refused to carry out {0}.", "Tartı {0} işlemini yapmayı reddetti.", "Tarozi {0} ni bajarishdan bosh tortdi."),
        ["Весы {0} не отвечают."] = ("{0} таразасы жооп бербейт.", "The scale {0} does not respond.", "{0} tartısı yanıt vermiyor.", "{0} tarozisi javob bermayapti."),
        // 2026-12-19: язык надписей на бумажной этикетке (выбор «Язык этикетки») и сами печатные надписи: макеты и новые части берут их отсюда на выбранном языке
        ["Язык этикетки"] = ("Этикетка тили", "Label language", "Etiket dili", "Yorliq tili"),
        ["Как в кассе"] = ("Кассадагыдай", "Same as the till", "Kasadaki gibi", "Kassadagidek"),
        ["На каком языке печатать «Упаковано», «Время», «ИТОГО, сом» и другие подписи на бумаге."] = ("Кагазга «Таңгакталган», «Убакыт», «ЖЫЙЫНТЫК, сом» жана башка жазуулар кайсы тилде басылсын.", "Which language to print “Packed”, “Time”, “TOTAL, som” and other captions in on paper.", "Kağıda «Paketlendi», «Saat», «TOPLAM, som» ve diğer yazıların hangi dilde basılacağı.", "Qog‘ozga «Qadoqlangan», «Vaqt», «JAMI, so‘m» va boshqa yozuvlar qaysi tilda chop etilsin."),
        ["Название товара и «/Кг», «Кг» печатают сами весы своим шрифтом: их язык не меняется. В названии буквы, которых нет в памяти весов, заменяются на похожие (ş на s, ü на u, ү на у)."] = ("Товардын аталышын жана «/Кг», «Кг» таразанын өзү өз шрифти менен басат: алардын тили өзгөрбөйт. Аталыштагы таразанын эсинде жок тамгалар окшош тамгаларга алмаштырылат (ş — s, ü — u, ү — у).", "The item name and “/Kg”, “Kg” are printed by the scale itself in its own font: their language does not change. Letters in the name that the scale does not have are replaced by similar ones (ş by s, ü by u).", "Ürün adını ve «/Kg», «Kg» yazısını tartının kendisi kendi yazı tipiyle basar: dilleri değişmez. Addaki tartıda olmayan harfler benzerleriyle değiştirilir (ş yerine s, ü yerine u).", "Tovar nomini va «/Kg», «Kg» ni tarozining o‘zi o‘z shriftida chop etadi: ularning tili o‘zgarmaydi. Nomdagi tarozi xotirasida yo‘q harflar o‘xshashlariga almashtiriladi (ş o‘rniga s, ü o‘rniga u)."),
        ["Сохранённые макеты сами не переписываются. Чтобы перевести подписи в открытом макете, выберите «Выбрать и перевести подписи»; потом можно «Отменить»."] = ("Сакталган макеттер өзү кайра жазылбайт. Ачык макеттеги жазууларды которуу үчүн «Тандап, жазууларды которуу» баскычын басыңыз; андан кийин «Артка кайтаруу» мүмкүн.", "Saved layouts are never rewritten on their own. To translate the captions of the open layout, choose “Choose and translate captions”; you can “Undo” afterwards.", "Kayıtlı şablonlar kendiliğinden değiştirilmez. Açık şablondaki yazıları çevirmek için «Seç ve yazıları çevir»i seçin; sonra «Geri al» yapabilirsiniz.", "Saqlangan maketlar o‘zi qayta yozilmaydi. Ochiq maketdagi yozuvlarni tarjima qilish uchun «Tanlash va yozuvlarni tarjima qilish» ni bosing; keyin «Bekor qilish» mumkin."),
        ["Только выбрать язык"] = ("Тилди гана тандоо", "Only choose the language", "Yalnızca dili seç", "Faqat tilni tanlash"),
        ["Выбрать и перевести подписи"] = ("Тандап, жазууларды которуу", "Choose and translate captions", "Seç ve yazıları çevir", "Tanlash va yozuvlarni tarjima qilish"),
        ["Подписи уже на этом языке"] = ("Жазуулар мурдатан эле ушул тилде", "The captions are already in this language", "Yazılar zaten bu dilde", "Yozuvlar allaqachon shu tilda"),
        ["Переведено подписей: {0}"] = ("Которулган жазуулар: {0}", "Captions translated: {0}", "Çevrilen yazı: {0}", "Tarjima qilingan yozuvlar: {0}"),
        ["Упаковано"] = ("Таңгакталган", "Packed", "Paketlendi", "Qadoqlangan"),
        ["Время"] = ("Убакыт", "Time", "Saat", "Vaqt"),
        ["Дата"] = ("Күнү", "Date", "Tarih", "Sana"),
        ["сом"] = ("сом", "som", "som", "so‘m"),
        ["ИТОГО, сом"] = ("ЖЫЙЫНТЫК, сом", "TOTAL, som", "TOPLAM, som", "JAMI, so‘m"),
        ["МОЙ МАГАЗИН"] = ("МЕНИН ДҮКӨНҮМ", "MY SHOP", "MAĞAZAM", "MENING DO‘KONIM"),
        ["Бананы"] = ("Банан", "Bananas", "Muz", "Banan"),
    };

    /// <summary>2026-12-19: ключи с «{0}» как регулярные выражения: у сообщений об ошибках весов значения уже подставлены («Слишком много товаров: 5. Можно 3000.»).</summary>
    private static readonly List<(Regex Rx, string Key, (string Ky, string En, string Tr, string Uz) T)> Templates = Table.Where(p => p.Key.Contains("{0}"))
        .Select(p => (Pattern(p.Key), p.Key, p.Value)).ToList();

    private static Regex Pattern(string key)
    {
        var sb = new StringBuilder("^");
        var last = 0;
        foreach (Match m in Regex.Matches(key, @"\{\d\}"))
        {
            sb.Append(Regex.Escape(key[last..m.Index])).Append("(.+?)");
            last = m.Index + m.Length;
        }
        return new Regex(sb.Append(Regex.Escape(key[last..])).Append('$').ToString(), RegexOptions.Singleline | RegexOptions.CultureInvariant);
    }

    /// <summary>2026-12-19: перевод на выбранный язык (ru, ky, en, tr, uz), не на язык кассы: для надписей, которые печатаются на бумажной этикетке. Нет в таблице — та же строка.</summary>
    public static string LookupFor(string lang, string ru)
    {
        if (!Table.TryGetValue(ru, out var t))
            return ru;
        return lang switch { "ky" => t.Ky, "en" => t.En, "tr" => t.Tr, "uz" => t.Uz, _ => ru };
    }

    /// <summary>Код языка кассы для редактора (ru, ky, en, tr, uz).</summary>
    public static string KassaLanguage() => UserPreferences.Instance.Language switch
    {
        AppLanguage.Kyrgyz => "ky",
        AppLanguage.English => "en",
        AppLanguage.Turkish => "tr",
        AppLanguage.Uzbek => "uz",
        _ => "ru",
    };

    /// <summary>Подпись на языке кассы; нет в таблице — русская, как есть. Строка с «{0}» возвращается с «{0}» (значения подставит Loc.F).</summary>
    public static string Lookup(string ru)
    {
        if (Table.TryGetValue(ru, out var t))
            return Tr.T(ru, t.Ky, t.En, t.Tr, t.Uz);
        if (ru.Length < 8 || ru.Contains('{'))
            return ru;
        foreach (var (rx, key, v) in Templates)
        {
            var m = rx.Match(ru);
            if (!m.Success)
                continue;
            var text = Tr.T(key, v.Ky, v.En, v.Tr, v.Uz);
            // Русский язык: шаблон не нужен, строка уже русская.
            return text == key ? ru : string.Format(text, m.Groups.Cast<Group>().Skip(1).Select(g => (object)g.Value).ToArray());
        }
        return ru;
    }
}
#endif
