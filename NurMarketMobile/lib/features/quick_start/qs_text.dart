import 'package:flutter/widgets.dart';

import '../../core/util/ui.dart';

/// 2026-12-18 («ИИ-склад», быстрый старт): надписи на 5 языках (порядок [BuildContext.t5]: ru, ky, uz, en, tr).
extension QsText on BuildContext {
  String get qsTitle => t5('Быстрый старт', 'Тез баштоо', 'Tezkor start', 'Quick start', 'Hızlı başlangıç');
  String get qsSubtitle => t5('Пересчёт магазина телефонами', 'Дүкөндү телефондор менен санап чыгуу', "Do'konni telefonlar bilan sanash", 'Count the shop with phones', 'Mağazayı telefonlarla sayma');
  String get qsIntro => t5(
    'Сотрудники ходят по зонам с телефоном и сканируют товары — база и остатки собираются сами. Сканы хранятся на телефоне и не теряются без связи.',
    'Кызматкерлер телефон менен зоналарды кыдырып товарларды сканерлейт — база жана калдыктар өзү чогулат. Сканерлөөлөр телефондо сакталат, байланышсыз жоголбойт.',
    "Xodimlar telefon bilan zonalarni aylanib tovarlarni skanerlaydi — baza va qoldiqlar o'zi yig'iladi. Skanerlashlar telefonda saqlanadi, aloqasiz yo'qolmaydi.",
    'Staff walk the zones with a phone and scan goods — the catalog and stock build themselves. Scans stay on the phone and are not lost without a connection.',
    'Çalışanlar telefonla bölgeleri dolaşıp ürünleri tarar — katalog ve stok kendiliğinden oluşur. Taramalar telefonda saklanır, bağlantı olmadan kaybolmaz.',
  );
  String get qsOpenSession => t5('Открыть сессию', 'Сессияны ачуу', 'Sessiyani ochish', 'Open session', 'Oturumu aç');
  String get qsOnlyAdmin => t5('Сессию открывает владелец или администратор', 'Сессияны ээси же администратор ачат', 'Sessiyani egasi yoki administrator ochadi', 'The owner or an administrator opens the session', 'Oturumu sahip veya yönetici açar');
  List<String> get qsDefaultZones => [
    t5('Зал', 'Зал', 'Zal', 'Sales floor', 'Satış alanı'),
    t5('Склад', 'Кампа', 'Ombor', 'Storage', 'Depo'),
    t5('Холодильник', 'Муздаткыч', 'Muzlatgich', 'Fridge', 'Buzdolabı'),
  ];
  String qsOpenedBy(String date, String who) => t5('Открыта $date${who.isEmpty ? '' : ' · $who'}', 'Ачылды $date${who.isEmpty ? '' : ' · $who'}', 'Ochildi $date${who.isEmpty ? '' : ' · $who'}', 'Opened $date${who.isEmpty ? '' : ' · $who'}', 'Açıldı $date${who.isEmpty ? '' : ' · $who'}');
  String get qsZones => t5('Зоны', 'Зоналар', 'Zonalar', 'Zones', 'Bölgeler');
  String get qsAddZone => t5('Своя зона', 'Өз зонам', "O'z zonam", 'New zone', 'Yeni bölge');
  String get qsZoneName => t5('Название зоны', 'Зонанын аты', 'Zona nomi', 'Zone name', 'Bölge adı');
  String get qsScanCamera => t5('Сканировать камерой', 'Камера менен сканерлөө', 'Kamera bilan skanerlash', 'Scan with camera', 'Kamerayla tara');
  String get qsEnterCode => t5('Ввести код', 'Код киргизүү', 'Kod kiritish', 'Enter code', 'Kod gir');
  String get qsCode => t5('Штрихкод', 'Штрихкод', 'Shtrixkod', 'Barcode', 'Barkod');
  String get qsCloseZone => t5('Закрыть зону', 'Зонаны жабуу', 'Zonani yopish', 'Close zone', 'Bölgeyi kapat');
  String get qsReopenZone => t5('Открыть зону снова', 'Зонаны кайра ачуу', 'Zonani qayta ochish', 'Reopen zone', 'Bölgeyi yeniden aç');
  String get qsZoneClosedNote => t5('Зона закрыта. Править её может только администратор.', 'Зона жабылган. Аны администратор гана оңдой алат.', 'Zona yopilgan. Uni faqat administrator tahrirlay oladi.', 'The zone is closed. Only an administrator can edit it.', 'Bölge kapalı. Yalnızca yönetici düzenleyebilir.');
  String qsCloseZoneAsk(String zone) => t5('Закрыть зону «$zone»? Дальше сканировать в неё нельзя.', '«$zone» зонасын жабасызбы? Мындан ары ага сканерлөөгө болбойт.', "«$zone» zonasi yopilsinmi? Keyin unga skanerlab bo'lmaydi.", 'Close the zone "$zone"? You will not be able to scan into it any more.', '«$zone» bölgesi kapatılsın mı? Artık bu bölgeye tarama yapılamaz.');
  String get qsRecent => t5('Последние сканы', 'Акыркы сканерлөөлөр', 'Oxirgi skanerlashlar', 'Recent scans', 'Son taramalar');
  String get qsZoneEmpty => t5('В этой зоне пока ничего', 'Бул зонада азырынча эч нерсе жок', "Bu zonada hozircha hech narsa yo'q", 'Nothing in this zone yet', 'Bu bölgede henüz bir şey yok');
  // 2026-12-19 (аудит 19.12, пп. 3, 4)
  String get qsLineSent => t5(
    'Уже отправлено на сервер — убрать нельзя',
    'Серверге жөнөтүлгөн — алып салууга болбойт',
    "Serverga yuborilgan — olib tashlab bo'lmaydi",
    'Already sent to the server — cannot be removed',
    'Sunucuya gönderildi — kaldırılamaz',
  );
  String get qsApplyFlushFailed => t5(
    'Не все сканы дошли до сервера — акт не проведён. Проверьте связь и повторите.',
    'Бардык сканерлөөлөр серверге жеткен жок — акт өткөрүлгөн жок. Байланышты текшерип, кайра аракет кылыңыз.',
    "Barcha skanerlashlar serverga yetib bormadi — akt o'tkazilmadi. Aloqani tekshirib, qayta urining.",
    'Not all scans reached the server — the act was not applied. Check the connection and try again.',
    'Taramaların hepsi sunucuya ulaşmadı — belge işlenmedi. Bağlantıyı kontrol edip tekrar deneyin.',
  );
  String get qsRemove => t5('Убрать', 'Алып салуу', 'Olib tashlash', 'Remove', 'Kaldır');
  String get qsPositions => t5('Позиций', 'Позиция', 'Pozitsiya', 'Items', 'Kalem');
  String get qsPieces => t5('Штук', 'Даана', 'Dona', 'Pieces', 'Adet');
  String get qsDrafts => t5('Черновики', 'Долбоорлор', 'Qoralamalar', 'Drafts', 'Taslaklar');
  String get qsSummary => t5('Итог', 'Жыйынтык', 'Yakun', 'Summary', 'Özet');
  String get qsByZone => t5('По зонам', 'Зоналар боюнча', "Zonalar bo'yicha", 'By zone', 'Bölgelere göre');
  String get qsByUser => t5('По сотрудникам', 'Кызматкерлер боюнча', "Xodimlar bo'yicha", 'By employee', 'Çalışana göre');
  String get qsTotal => t5('Всего', 'Бардыгы', 'Jami', 'Total', 'Toplam');
  String get qsNoName => t5('Без имени', 'Аты жок', 'Nomsiz', 'No name', 'Adsız');
  String get qsNewItems => t5('Новые товары на проверку', 'Текшерүүгө жаңы товарлар', 'Tekshiruvga yangi tovarlar', 'New items to review', 'İncelenecek yeni ürünler');
  String get qsNoPrice => t5('без цены', 'баасыз', 'narxsiz', 'no price', 'fiyatsız');
  String get qsDraftsWarn => t5('Эти товары попадут в акт «без цены»: цену поставит владелец.', 'Бул товарлар актка «баасыз» кирет: баасын ээси коёт.', "Bu tovarlar aktga «narxsiz» tushadi: narxni egasi qo'yadi.", 'These items go into the report with no price: the owner sets it.', 'Bu ürünler belgeye «fiyatsız» girer: fiyatı sahip belirler.');
  // 2026-12-18 (ответ сервера 18.12): кнопка отправляет строки в акт-черновик; само проведение ревизии отдельно (пока не включено)
  String get qsSubmit => t5('Отправить строки', 'Саптарды жөнөтүү', 'Qatorlarni yuborish', 'Send lines', 'Satırları gönder');
  String qsSentN(int lines, int items) => t5(
    'Отправлено строк: $lines${items > 0 ? ', новых товаров: $items' : ''}',
    'Жөнөтүлгөн саптар: $lines${items > 0 ? ', жаңы товарлар: $items' : ''}',
    'Yuborilgan qatorlar: $lines${items > 0 ? ", yangi tovarlar: $items" : ""}',
    'Lines sent: $lines${items > 0 ? ', new items: $items' : ''}',
    'Gönderilen satır: $lines${items > 0 ? ', yeni ürün: $items' : ''}',
  );
  String get qsAllSent => t5('Всё уже отправлено', 'Баары жөнөтүлүп бүттү', 'Hammasi allaqachon yuborilgan', 'Everything has already been sent', 'Hepsi zaten gönderildi');
  String get qsWaitServer => t5('Ждём подключения сервера', 'Сервердин кошулушун күтөбүз', 'Serverning ulanishini kutamiz', 'Waiting for the server to connect', 'Sunucu bağlantısı bekleniyor');
  String get qsSubmitFailed => t5('Не отправилось. Сканы сохранены на телефоне.', 'Жөнөтүлгөн жок. Сканерлөөлөр телефондо сакталды.', "Yuborilmadi. Skanerlashlar telefonda saqlandi.", 'Not sent. The scans are kept on the phone.', 'Gönderilemedi. Taramalar telefonda saklandı.');
  String get qsDiscard => t5('Убрать сессию с телефона', 'Сессияны телефондон өчүрүү', 'Sessiyani telefondan olib tashlash', 'Remove session from phone', 'Oturumu telefondan kaldır');
  String get qsDiscardAsk => t5('Все сканы на этом телефоне пропадут. На сервер они не отправлены.', 'Бул телефондогу бардык сканерлөөлөр жоголот. Серверге жөнөтүлгөн эмес.', "Bu telefondagi barcha skanerlashlar yo'qoladi. Serverga yuborilmagan.", 'All scans on this phone will be lost. They have not been sent to the server.', 'Bu telefondaki tüm taramalar kaybolur. Sunucuya gönderilmedi.');
  String get qsAddMoreTitle => t5('Добавить ещё?', 'Дагы кошосузбу?', "Yana qo'shilsinmi?", 'Add one more?', 'Bir tane daha eklensin mi?');
  String get qsAddMoreText => t5('Этот товар только что отсканирован в этой зоне.', 'Бул товар ушул зонада жаңы эле сканерленди.', 'Bu tovar hozirgina shu zonada skanerlandi.', 'This item was just scanned in this zone.', 'Bu ürün az önce bu bölgede tarandı.');
  String get qsAdd => t5('Добавить', 'Кошуу', "Qo'shish", 'Add', 'Ekle');
  String get qsNo => t5('Нет', 'Жок', "Yo'q", 'No', 'Hayır');
  String get qsWeight => t5('Вес', 'Салмагы', "Og'irligi", 'Weight', 'Ağırlık');
  String get qsNewProduct => t5('Новый товар', 'Жаңы товар', 'Yangi tovar', 'New product', 'Yeni ürün');
  String get qsNotInBase => t5('Этого штрихкода нет в базе.', 'Бул штрихкод базада жок.', "Bu shtrixkod bazada yo'q.", 'This barcode is not in the catalog.', 'Bu barkod katalogda yok.');
  String get qsName => t5('Название', 'Аталышы', 'Nomi', 'Name', 'Ad');
  String get qsCategory => t5('Категория (необязательно)', 'Категория (милдеттүү эмес)', "Kategoriya (majburiy emas)", 'Category (optional)', 'Kategori (isteğe bağlı)');
  String get qsQty => t5('Сколько', 'Канча', 'Soni', 'Quantity', 'Adet');
  String get qsUnit => t5('Единица', 'Бирдик', 'Birlik', 'Unit', 'Birim');
  String get qsUnitPcs => t5('шт', 'даана', 'dona', 'pcs', 'adet');
  String get qsUnitKg => 'кг';
  String get qsPhoto => t5('Фото упаковки', 'Таңгактын сүрөтү', 'Qadoq surati', 'Package photo', 'Ambalaj fotoğrafı');
  String get qsPhotoSaved => t5('Фото сохранено', 'Сүрөт сакталды', 'Surat saqlandi', 'Photo saved', 'Fotoğraf kaydedildi');
  String get qsPriceNote => t5('Цену здесь не вводим: её поставит владелец при проверке.', 'Баа бул жерде киргизилбейт: аны ээси текшергенде коёт.', "Narx bu yerda kiritilmaydi: uni egasi tekshirganda qo'yadi.", 'No price here: the owner sets it during review.', 'Fiyat burada girilmez: sahip kontrol sırasında belirler.');
  String get qsSave => t5('Записать', 'Жазуу', 'Yozish', 'Save', 'Kaydet');
  String qsInZone(String n) => t5('В зоне: $n', 'Зонада: $n', 'Zonada: $n', 'In zone: $n', 'Bölgede: $n');
  String get qsDraftSaved => t5('Новый товар записан черновиком', 'Жаңы товар долбоор катары сакталды', 'Yangi tovar qoralama sifatida saqlandi', 'New product saved as a draft', 'Yeni ürün taslak olarak kaydedildi');
  String get qsDeclined => t5('Не добавлено', 'Кошулган жок', "Qo'shilmadi", 'Not added', 'Eklenmedi');
  String get qsNoSession => t5('Сессия не открыта', 'Сессия ачылган жок', 'Sessiya ochilmagan', 'No session open', 'Oturum açık değil');
  String get qsNoZone => t5('Выберите зону', 'Зонаны тандаңыз', 'Zonani tanlang', 'Choose a zone', 'Bir bölge seçin');
  String get qsZoneClosed => t5('Зона закрыта', 'Зона жабык', 'Zona yopiq', 'Zone is closed', 'Bölge kapalı');
  String get qsFailed => t5('Не записалось, отсканируйте ещё раз', 'Жазылган жок, кайра сканерлеңиз', 'Yozilmadi, qayta skanerlang', 'Not saved, scan again', 'Kaydedilmedi, tekrar tarayın');
  String qsScanned(int n) => t5('Отсканировано: $n', 'Сканерленди: $n', 'Skanerlandi: $n', 'Scanned: $n', 'Taranan: $n');
  String get qsScanHint => t5('Наведите камеру на штрихкод', 'Камераны штрихкодго багыттаңыз', "Kamerani shtrixkodga qarating", 'Point the camera at a barcode', 'Kamerayı barkoda doğrultun');
  // 2026-12-19 (ответ сервера 19.12): выбор акта перед отправкой и проведение акта владельцем
  String get qsTarget => t5('Куда отправить', 'Кайда жөнөтүү', 'Qayerga yuborish', 'Where to send', 'Nereye gönderilecek');
  String get qsTargetNew => t5('Новый акт', 'Жаңы акт', 'Yangi akt', 'New report', 'Yeni belge');
  String qsTargetOpen(String no, String date) => t5(
    'Добавить в открытый черновик № $no${date.isEmpty ? '' : ' от $date'}',
    'Ачык долбоорго кошуу № $no${date.isEmpty ? '' : ' $date'}',
    "Ochiq qoralamaga qo'shish № $no${date.isEmpty ? '' : ' $date'}",
    'Add to open draft #$no${date.isEmpty ? '' : ' of $date'}',
    'Açık taslağa ekle No $no${date.isEmpty ? '' : ' $date'}',
  );
  // 2026-12-19 (аудит 19.12): несколько открытых черновиков — выбор из списка; строка: дата, номер, число строк
  String qsTargetPick(String no, String date, int? lines) {
    final d = date.isEmpty ? '' : ' · $date';
    return t5(
      'Черновик № $no$d${lines == null ? '' : ' · строк: $lines'}',
      'Долбоор № $no$d${lines == null ? '' : ' · саптар: $lines'}',
      "Qoralama № $no$d${lines == null ? '' : ' · qatorlar: $lines'}",
      'Draft #$no$d${lines == null ? '' : ' · lines: $lines'}',
      'Taslak No $no$d${lines == null ? '' : ' · satır: $lines'}',
    );
  }
  String get qsTargetPickHint => t5('Добавить в открытый черновик — выберите какой', 'Ачык долбоорго кошуу — кайсынысын тандаңыз', "Ochiq qoralamaga qo'shish — qaysi birini tanlang", 'Add to an open draft — choose which one', 'Açık taslağa ekle — hangisini seçin');
  String qsSentToAct(String no) => t5('Строки в акте № $no', 'Саптар актта № $no', 'Qatorlar aktda № $no', 'Lines are in report #$no', 'Satırlar belgede No $no');
  String get qsApply => t5('Провести акт', 'Актты жүргүзүү', "Aktni o'tkazish", 'Apply report', 'Belgeyi işle');
  String get qsApplyAsk => t5('Провести акт?', 'Актты жүргүзөсүзбү?', "Akt o'tkazilsinmi?", 'Apply the report?', 'Belge işlensin mi?');
  String qsApplyWarn(int n) => t5(
    'Позиций: $n. Остатки этих товаров станут равны пересчитанным. Остальные товары не изменятся.',
    'Позиция: $n. Бул товарлардын калдыктары саналган санга барабар болот. Калган товарлар өзгөрбөйт.',
    "Pozitsiyalar: $n. Bu tovarlar qoldig'i sanalgan songa teng bo'ladi. Boshqa tovarlar o'zgarmaydi.",
    'Items: $n. The stock of these items will be set to the counted amounts. Other items will not change.',
    'Kalem: $n. Bu ürünlerin stoku sayılan miktara eşitlenecek. Diğer ürünler değişmeyecek.',
  );
  String get qsApplied => t5('Акт проведён', 'Акт жүргүзүлдү', "Akt o'tkazildi", 'Report applied', 'Belge işlendi');
  String get qsApplyFailed => t5('Не удалось провести акт', 'Актты жүргүзүү мүмкүн болгон жок', "Aktni o'tkazib bo'lmadi", 'Could not apply the report', 'Belge işlenemedi');
  String get qsSentOwner => t5('Акт отправлен, проведёт владелец', 'Акт жөнөтүлдү, ээси жүргүзөт', "Akt yuborildi, egasi o'tkazadi", 'The report is sent, the owner will apply it', 'Belge gönderildi, sahip işleyecek');
}
