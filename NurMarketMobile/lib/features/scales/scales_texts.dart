import 'package:flutter/material.dart';

import '../../core/scales/cas.dart';
import '../../core/scales/dahua_tm.dart';
import '../../core/scales/massak.dart';
import '../../core/scales/plu_planner.dart';
import '../../core/scales/rongta_udp.dart';
import '../../core/scales/scale_check.dart';
import '../../core/scales/scale_sender.dart';
import '../../core/scales/scale_store.dart';
import '../../core/scales/shtrikh_print.dart';
import '../../core/util/ui.dart';

// 2026-12-13 (режим кассы для терминалов, пакет Г «Весы по сети»): надписи экранов «Весы» на 5 языках (порядок t5: ru, ky, uz, en, tr; arb не трогаем).

String scaleBrandName(BuildContext c, ScaleBrand b) => switch (b) {
  ScaleBrand.rongta => 'Rongta',
  ScaleBrand.tm => 'TM-30F (Dahua)',
  ScaleBrand.cas => 'CAS',
  ScaleBrand.massak => c.t5('Масса-К', 'Масса-К', 'Massa-K', 'Massa-K', 'Massa-K'),
  ScaleBrand.shtrikh => c.t5('Штрих-ПРИНТ', 'Штрих-ПРИНТ', 'Shtrix-PRINT', 'Shtrih-PRINT', 'Shtrih-PRINT'),
};

/// Пометка марок, не проверенных на настоящих весах (как в кассе ПК: CAS и Масса-К; у Штрих-ПРИНТ в кассе ПК проверены только опознание и порт на весах владельца).
String scaleVerifyNote(BuildContext c, ScaleBrand b) => switch (b) {
  ScaleBrand.cas => c.t5(
    'CAS: не проверено на настоящих весах — первую отправку сверьте глазами (название, цена), напечатайте пробную этикетку и считайте её на кассе.',
    'CAS: чыныгы таразада текшерилген эмес — биринчи жөнөтүүнү көз менен салыштырыңыз (аталышы, баасы), сынак этикетка басып, кассада окуңуз.',
    'CAS: haqiqiy tarozida tekshirilmagan — birinchi yuborishni ko‘z bilan solishtiring (nomi, narxi), sinov yorlig‘ini chop etib, kassada o‘qing.',
    'CAS: not verified on real scales — check the first send by eye (name, price), print a trial label and scan it at the till.',
    'CAS: gerçek tartıda doğrulanmadı — ilk gönderimi gözle kontrol edin (ad, fiyat), deneme etiketi basıp kasada okutun.',
  ),
  ScaleBrand.massak => c.t5(
    'Масса-К: не проверено на настоящих весах — первую запись сверьте на весах, напечатайте пробную этикетку и считайте её на кассе; потом отметьте «Проверено на весах».',
    'Масса-К: чыныгы таразада текшерилген эмес — биринчи жазууну таразада салыштырыңыз, сынак этикетка басып, кассада окуңуз; анан «Таразада текшерилди» деп белгилеңиз.',
    'Massa-K: haqiqiy tarozida tekshirilmagan — birinchi yozuvni tarozida solishtiring, sinov yorlig‘ini chop etib, kassada o‘qing; keyin «Tarozida tekshirildi»ni belgilang.',
    'Massa-K: not verified on real scales — check the first record on the scale, print a trial label and scan it at the till; then tick “Verified on the scale”.',
    'Massa-K: gerçek tartıda doğrulanmadı — ilk kaydı tartıda kontrol edin, deneme etiketi basıp kasada okutun; sonra «Tartıda doğrulandı» işaretleyin.',
  ),
  ScaleBrand.shtrikh => c.t5(
    'Штрих-ПРИНТ: на живых весах проверены только опознание и порт 1111 — блоки 55h, быструю загрузку и клавиши сверьте на первой отправке.',
    'Штрих-ПРИНТ: жандуу таразада 1111 порту жана таануу гана текшерилген — 55h блокторду, ыкчам жүктөөнү жана баскычтарды биринчи жөнөтүүдө салыштырыңыз.',
    'Shtrix-PRINT: jonli tarozida faqat aniqlash va 1111 port tekshirilgan — 55h bloklar, tez yuklash va tugmalarni birinchi yuborishda solishtiring.',
    'Shtrih-PRINT: on live scales only identification and port 1111 were checked — verify the 55h blocks, fast load and keys on the first send.',
    'Shtrih-PRINT: canlı tartıda yalnızca tanıma ve 1111 portu denendi — 55h blokları, hızlı yükleme ve tuşları ilk gönderimde kontrol edin.',
  ),
  _ => '',
};

/// Короткая подпись товара-замечания (результат по товару и «проверка перед отправкой»).
String scaleReasonText(BuildContext c, ScaleItemReason r, [String detail = '']) {
  switch (r) {
    case ScaleItemReason.none:
      return '';
    case ScaleItemReason.noPlu:
      return c.t5('нет PLU в карточке товара', 'товардун карточкасында PLU жок', 'tovar kartochkasida PLU yo‘q', 'no PLU in the product card', 'ürün kartında PLU yok');
    case ScaleItemReason.pluTooLong:
      return c.t5('PLU больше таблицы весов (до 4000)', 'PLU тараза таблицасынан чоң (4000ге чейин)', 'PLU tarozi jadvalidan katta (4000 gacha)', 'PLU is above the scale table (up to 4000)', 'PLU tartı tablosundan büyük (4000’e kadar)');
    case ScaleItemReason.duplicatePlu:
      return c.t5('один PLU у нескольких товаров', 'бир PLU бир нече товарда', 'bir PLU bir nechta tovarda', 'one PLU on several products', 'birden fazla üründe aynı PLU');
    case ScaleItemReason.priceZero:
      return c.t5('цена 0 — на весы не отправляется', 'баасы 0 — таразага жөнөтүлбөйт', 'narxi 0 — taroziga yuborilmaydi', 'price is 0 — not sent to the scale', 'fiyat 0 — tartıya gönderilmez');
    case ScaleItemReason.priceTooHigh:
      return c.t5(
        'цена выше предела весов${detail.isEmpty ? '' : ' (до $detail сом)'} — не загружен',
        'баа таразанын чегинен жогору${detail.isEmpty ? '' : ' ($detail сомго чейин)'} — жүктөлгөн жок',
        'narx tarozi chegarasidan yuqori${detail.isEmpty ? '' : ' ($detail so‘mgacha)'} — yuklanmadi',
        'price above the scale limit${detail.isEmpty ? '' : ' (up to $detail som)'} — not loaded',
        'fiyat tartı sınırının üzerinde${detail.isEmpty ? '' : ' (en fazla $detail som)'} — yüklenmedi',
      );
    case ScaleItemReason.nameRejected:
      return c.t5(
        'в названии знак, который весы Rongta не принимают («», …) — измените название',
        'аталышта Rongta таразасы кабыл албаган белги бар («», …) — аталышты өзгөртүңүз',
        'nomda Rongta tarozisi qabul qilmaydigan belgi bor («», …) — nomni o‘zgartiring',
        'the name has a character the Rongta scale does not accept («», …) — change the name',
        'adda Rongta tartının kabul etmediği karakter var («», …) — adı değiştirin',
      );
    case ScaleItemReason.invalid:
      return c.t5('данные не прошли проверку', 'маалымат текшерүүдөн өткөн жок', 'ma’lumot tekshiruvdan o‘tmadi', 'the data did not pass the check', 'veriler kontrolden geçmedi');
    case ScaleItemReason.notReached:
      return c.t5('не отправлен: отправка остановилась раньше', 'жөнөтүлгөн жок: жөнөтүү мурда токтоду', 'yuborilmadi: yuborish oldinroq to‘xtadi', 'not sent: sending stopped earlier', 'gönderilmedi: gönderim daha önce durdu');
    case ScaleItemReason.connectFailed:
      return c.t5(
        'нет связи с весами (IP, Wi-Fi или кабель, порт; весы включены)',
        'таразага туташуу жок (IP, Wi-Fi же кабель, порт; тараза күйүк)',
        'taroziga ulanish yo‘q (IP, Wi-Fi yoki kabel, port; tarozi yoqilgan)',
        'no connection to the scale (IP, Wi-Fi or cable, port; the scale is on)',
        'tartıya bağlantı yok (IP, Wi-Fi veya kablo, port; tartı açık)',
      );
    case ScaleItemReason.noReply:
      return c.t5('весы не ответили', 'тараза жооп берген жок', 'tarozi javob bermadi', 'the scale did not answer', 'tartı yanıt vermedi');
    case ScaleItemReason.rejected:
      return c.t5('весы отказали', 'тараза баш тартты', 'tarozi rad etdi', 'the scale refused', 'tartı reddetti');
    case ScaleItemReason.connectionLost:
      return c.t5('весы разорвали соединение', 'тараза туташууну үздү', 'tarozi ulanishni uzdi', 'the scale closed the connection', 'tartı bağlantıyı kesti');
    case ScaleItemReason.sendFailed:
      return c.t5('не удалось отправить данные', 'маалыматты жөнөтүү мүмкүн болгон жок', 'ma’lumotni yuborib bo‘lmadi', 'could not send the data', 'veriler gönderilemedi');
    case ScaleItemReason.cancelled:
      return c.t5('остановлено', 'токтотулду', 'to‘xtatildi', 'stopped', 'durduruldu');
    case ScaleItemReason.pieceNotSupported:
      return c.t5(
        'штучный товар на Масса-К пока не отправляется',
        'даана товар Масса-К’га азырынча жөнөтүлбөйт',
        'dona tovar Massa-K ga hozircha yuborilmaydi',
        'a piece product is not sent to Massa-K yet',
        'adetli ürün Massa-K’ya henüz gönderilmiyor',
      );
    case ScaleItemReason.busy:
      return c.t5(
        'весы заняты (меню или ввод) — выйдите на весах в обычный режим и повторите',
        'тараза бош эмес (меню же киргизүү) — таразаны кадимки режимге которуп, кайра аракет кылыңыз',
        'tarozi band (menyu yoki kiritish) — tarozini oddiy rejimga o‘tkazib, qayta urinib ko‘ring',
        'the scale is busy (menu or input) — switch it to normal mode and try again',
        'tartı meşgul (menü veya giriş) — normal moda dönüp tekrar deneyin',
      );
    case ScaleItemReason.password:
      return c.t5(
        'пароль весов не подошёл — отправка остановлена (проверьте пароль в настройках весов, весы считают неудачные попытки)',
        'таразанын сырсөзү туура келген жок — жөнөтүү токтотулду (тараза жөндөөлөрүндөгү сырсөздү текшериңиз, тараза ийгиликсиз аракеттерди эсептейт)',
        'tarozi paroli mos kelmadi — yuborish to‘xtatildi (tarozi sozlamalaridagi parolni tekshiring, tarozi muvaffaqiyatsiz urinishlarni sanaydi)',
        'the scale password was refused — sending stopped (check the password in the scale settings; the scale counts failed attempts)',
        'tartı parolu reddedildi — gönderim durdu (tartı ayarlarındaki parolu kontrol edin; tartı başarısız denemeleri sayar)',
      );
    case ScaleItemReason.modelNoNetwork:
      return c.t5(
        'эта модель CAS в кассе ПК получает только файл для CL-Works — по сети с телефона не отправляется',
        'CAS’тын бул модели ПК кассасында CL-Works файлын гана алат — телефондон тармак аркылуу жөнөтүлбөйт',
        'CAS ning bu modeli kompyuter kassasida faqat CL-Works fayli oladi — telefondan tarmoq orqali yuborilmaydi',
        'this CAS model gets only a CL-Works file in the PC till — it is not sent over the network from the phone',
        'bu CAS modeli PC kasada yalnızca CL-Works dosyası alır — telefondan ağ üzerinden gönderilmez',
      );
    case ScaleItemReason.scaleError:
      return c.t5(
        'весы ответили ошибкой${detail.isEmpty ? '' : ' (код $detail)'}',
        'тараза ката менен жооп берди${detail.isEmpty ? '' : ' (коду $detail)'}',
        'tarozi xato bilan javob berdi${detail.isEmpty ? '' : ' (kodi $detail)'}',
        'the scale answered with an error${detail.isEmpty ? '' : ' (code $detail)'}',
        'tartı hatayla yanıt verdi${detail.isEmpty ? '' : ' (kod $detail)'}',
      );
    case ScaleItemReason.typeNotWritten:
      return c.t5(
        'название и цена записаны, тип штрихкода весы не подтвердили — повторите отправку',
        'аталышы жана баасы жазылды, штрих-коддун түрүн тараза ырастаган жок — кайра жөнөтүңүз',
        'nom va narx yozildi, shtrix-kod turini tarozi tasdiqlamadi — qayta yuboring',
        'name and price are written, the scale did not confirm the barcode type — send again',
        'ad ve fiyat yazıldı, tartı barkod türünü onaylamadı — tekrar gönderin',
      );
  }
}

String scaleStateText(BuildContext c, ScaleItemState s) => switch (s) {
  ScaleItemState.waiting => c.t5('ждёт', 'күтүүдө', 'kutmoqda', 'waiting', 'bekliyor'),
  ScaleItemState.sending => c.t5('отправляется…', 'жөнөтүлүүдө…', 'yuborilmoqda…', 'sending…', 'gönderiliyor…'),
  ScaleItemState.ok => c.t5('принят весами', 'тараза кабыл алды', 'tarozi qabul qildi', 'accepted by the scale', 'tartı kabul etti'),
  ScaleItemState.partial => c.t5('записан частично', 'жарым-жартылай жазылды', 'qisman yozildi', 'partly written', 'kısmen yazıldı'),
  ScaleItemState.failed => c.t5('не принят', 'кабыл алынган жок', 'qabul qilinmadi', 'not accepted', 'kabul edilmedi'),
  ScaleItemState.skipped => c.t5('не отправлен', 'жөнөтүлгөн жок', 'yuborilmadi', 'not sent', 'gönderilmedi'),
};

/// Текст замечания проверки перед отправкой.
String scaleIssueText(BuildContext c, ScalePreflightIssue i) {
  switch (i.kind) {
    case ScalePreflightKind.noPlu:
      return scaleReasonText(c, ScaleItemReason.noPlu);
    case ScalePreflightKind.pluTooLong:
      return scaleReasonText(c, ScaleItemReason.pluTooLong);
    case ScalePreflightKind.duplicatePlu:
      return '${scaleReasonText(c, ScaleItemReason.duplicatePlu)} (PLU ${i.detail})';
    case ScalePreflightKind.priceZero:
      return scaleReasonText(c, ScaleItemReason.priceZero);
    case ScalePreflightKind.priceTooHigh:
      return scaleReasonText(c, ScaleItemReason.priceTooHigh, i.detail);
    case ScalePreflightKind.nameRejected:
      return scaleReasonText(c, ScaleItemReason.nameRejected);
    case ScalePreflightKind.nameChars:
      return c.t5(
        'в названии есть буквы, которых весы не печатают (ң, ө, ү…) — заменятся похожими',
        'аталышта тараза басбаган тамгалар бар (ң, ө, ү…) — окшош тамгаларга алмашат',
        'nomda tarozi chop etmaydigan harflar bor (ң, ө, ү…) — o‘xshashlariga almashtiriladi',
        'the name has letters the scale does not print (ң, ө, ү…) — they are replaced by similar ones',
        'adda tartının basmadığı harfler var (ң, ө, ү…) — benzerleriyle değiştirilir',
      );
    case ScalePreflightKind.overLimit:
      return c.t5(
        'отмечено ${i.detail}: больше, чем вмещают весы',
        'белгиленген ${i.detail}: тараза батыргандан көп',
        'belgilangan ${i.detail}: tarozi sig‘diradiganidan ko‘p',
        'ticked ${i.detail}: more than the scale holds',
        'işaretli ${i.detail}: tartının alabileceğinden fazla',
      );
  }
}

/// Итог проверки связи — по строке на шаг.
List<String> scaleCheckLines(BuildContext c, ScaleProfile p, ScaleCheck r) {
  if (r.cas != null) return _casCheckLines(c, p, r.cas!);
  if (r.massak != null) return _massakCheckLines(c, p, r.massak!);
  if (r.shtrikh != null) return _shtrikhCheckLines(c, p, r.shtrikh!);
  String tmLine(DahuaTmCheckResult tm, String where) {
    if (tm.ok) return c.t5('$where: весы ответили (${tm.connectMs} мс)', '$where: тараза жооп берди (${tm.connectMs} мс)', '$where: tarozi javob berdi (${tm.connectMs} ms)', '$where: the scale answered (${tm.connectMs} ms)', '$where: tartı yanıt verdi (${tm.connectMs} ms)');
    return switch (tm.error) {
      DahuaTmError.connectFailed || DahuaTmError.badAddress => c.t5(
        '$where: нет подключения — проверьте IP, Wi-Fi или кабель; весы включены и не в меню настроек',
        '$where: туташуу жок — IP, Wi-Fi же кабелди текшериңиз; тараза күйүк жана жөндөө менюсунда эмес',
        '$where: ulanish yo‘q — IP, Wi-Fi yoki kabelni tekshiring; tarozi yoqilgan va sozlamalar menyusida emas',
        '$where: no connection — check the IP, Wi-Fi or cable; the scale is on and not in its settings menu',
        '$where: bağlantı yok — IP, Wi-Fi veya kabloyu kontrol edin; tartı açık ve ayar menüsünde değil',
      ),
      DahuaTmError.connectionLost => c.t5('$where: весы разорвали соединение', '$where: тараза туташууну үздү', '$where: tarozi ulanishni uzdi', '$where: the scale closed the connection', '$where: tartı bağlantıyı kesti'),
      _ => c.t5('$where: подключились, но весы не ответили', '$where: туташты, бирок тараза жооп берген жок', '$where: ulandi, lekin tarozi javob bermadi', '$where: connected, but the scale did not answer', '$where: bağlandı ama tartı yanıt vermedi'),
    };
  }

  final lines = <String>[tmLine(r.tm!, 'TCP ${p.brand == ScaleBrand.rongta ? DahuaTmProtocol.defaultPort : p.port}')];
  final udp = r.udp;
  if (udp != null) {
    lines.add(
      udp.ok
          ? c.t5('UDP ${p.port}: весы ответили', 'UDP ${p.port}: тараза жооп берди', 'UDP ${p.port}: tarozi javob berdi', 'UDP ${p.port}: the scale answered', 'UDP ${p.port}: tartı yanıt verdi')
          : udp.error == RongtaUdpError.rejected
          ? c.t5('UDP ${p.port}: весы отказали', 'UDP ${p.port}: тараза баш тартты', 'UDP ${p.port}: tarozi rad etdi', 'UDP ${p.port}: the scale refused', 'UDP ${p.port}: tartı reddetti')
          : c.t5(
              'UDP ${p.port}: нет ответа — тип штрихкода на весы не запишется (его можно поставить на самих весах)',
              'UDP ${p.port}: жооп жок — штрих-коддун түрү таразага жазылбайт (аны таразанын өзүнөн коюуга болот)',
              'UDP ${p.port}: javob yo‘q — shtrix-kod turi taroziga yozilmaydi (uni tarozining o‘zida qo‘yish mumkin)',
              'UDP ${p.port}: no answer — the barcode type will not be written (it can be set on the scale itself)',
              'UDP ${p.port}: yanıt yok — barkod türü yazılmaz (tartının kendisinde ayarlanabilir)',
            ),
    );
  }
  return lines;
}

String _noConnect(BuildContext c, String where) => c.t5(
  '$where: нет подключения — проверьте IP, Wi-Fi или кабель; весы включены и не в меню настроек',
  '$where: туташуу жок — IP, Wi-Fi же кабелди текшериңиз; тараза күйүк жана жөндөө менюсунда эмес',
  '$where: ulanish yo‘q — IP, Wi-Fi yoki kabelni tekshiring; tarozi yoqilgan va sozlamalar menyusida emas',
  '$where: no connection — check the IP, Wi-Fi or cable; the scale is on and not in its settings menu',
  '$where: bağlantı yok — IP, Wi-Fi veya kabloyu kontrol edin; tartı açık ve ayar menüsünde değil',
);

String _noAnswer(BuildContext c, String where) => c.t5(
  '$where: подключились, но весы не ответили',
  '$where: туташты, бирок тараза жооп берген жок',
  '$where: ulandi, lekin tarozi javob bermadi',
  '$where: connected, but the scale did not answer',
  '$where: bağlandı, ama tartı yanıt vermedi',
);

List<String> _casCheckLines(BuildContext c, ScaleProfile p, CasStatusResult r) {
  final where = 'TCP ${p.port}';
  if (r.ok) {
    final st = r.status;
    final lines = <String>[
      c.t5('$where: весы ответили (состояние прочитано, ничего не записано)', '$where: тараза жооп берди (абалы окулду, эч нерсе жазылган жок)', '$where: tarozi javob berdi (holat o‘qildi, hech narsa yozilmadi)', '$where: the scale answered (status read, nothing written)', '$where: tartı yanıt verdi (durum okundu, hiçbir şey yazılmadı)'),
    ];
    if (st != null && st.priceDecimalPoint != p.pricePoint && st.priceDecimalPoint <= 3) {
      lines.add(c.t5(
        'На весах знаков цены: ${st.priceDecimalPoint}, в настройках: ${p.pricePoint} — если цены на этикетке в 10 раз другие, сверьте.',
        'Таразада баанын белгилери: ${st.priceDecimalPoint}, жөндөөдө: ${p.pricePoint} — этикеткадагы баа 10 эсе башка болсо, салыштырыңыз.',
        'Tarozida narx xonalari: ${st.priceDecimalPoint}, sozlamada: ${p.pricePoint} — yorliqdagi narx 10 baravar boshqacha bo‘lsa, solishtiring.',
        'Price decimals on the scale: ${st.priceDecimalPoint}, in the settings: ${p.pricePoint} — if prices on the label are 10 times off, compare them.',
        'Tartıda fiyat hanesi: ${st.priceDecimalPoint}, ayarlarda: ${p.pricePoint} — etiketteki fiyat 10 kat farklıysa karşılaştırın.',
      ));
    }
    return lines;
  }
  return [
    switch (r.error) {
      CasError.connectFailed || CasError.badAddress => _noConnect(c, where),
      CasError.connectionLost => c.t5('$where: весы разорвали соединение', '$where: тараза туташууну үздү', '$where: tarozi ulanishni uzdi', '$where: the scale closed the connection', '$where: tartı bağlantıyı kesti'),
      CasError.rejected => c.t5('$where: ответ не похож на весы CAS — проверьте IP и порт 20304', '$where: жооп CAS таразасына окшобойт — IP жана 20304 портун текшериңиз', '$where: javob CAS tarozisiga o‘xshamaydi — IP va 20304 portni tekshiring', '$where: the answer does not look like a CAS scale — check the IP and port 20304', '$where: yanıt CAS tartısına benzemiyor — IP ve 20304 portunu kontrol edin'),
      _ => _noAnswer(c, where),
    },
  ];
}

List<String> _massakCheckLines(BuildContext c, ScaleProfile p, MassaKCheckResult r) {
  final where = 'TCP ${p.port}';
  if (r.ok) {
    final extra = <String>[
      if (r.serial != null) c.t5('№ ${r.serial}', '№ ${r.serial}', '№ ${r.serial}', 'S/N ${r.serial}', 'S/N ${r.serial}'),
      if (r.weightKg != null) c.t5('масса на платформе ${r.weightKg!.toStringAsFixed(3)} кг', 'платформадагы салмак ${r.weightKg!.toStringAsFixed(3)} кг', 'platformadagi vazn ${r.weightKg!.toStringAsFixed(3)} kg', 'weight on the platform ${r.weightKg!.toStringAsFixed(3)} kg', 'platformdaki ağırlık ${r.weightKg!.toStringAsFixed(3)} kg'),
    ];
    return [
      c.t5('$where: весы ответили (только чтение)${extra.isEmpty ? '' : ': ${extra.join(', ')}'}', '$where: тараза жооп берди (окуу гана)${extra.isEmpty ? '' : ': ${extra.join(', ')}'}', '$where: tarozi javob berdi (faqat o‘qish)${extra.isEmpty ? '' : ': ${extra.join(', ')}'}', '$where: the scale answered (read only)${extra.isEmpty ? '' : ': ${extra.join(', ')}'}', '$where: tartı yanıt verdi (yalnızca okuma)${extra.isEmpty ? '' : ': ${extra.join(', ')}'}'),
    ];
  }
  return [
    switch (r.error) {
      MassaKError.connectFailed || MassaKError.badAddress => _noConnect(c, where),
      MassaKError.nack => c.t5('$where: весы ответили, но не поняли команды — это не Масса-К серий R/SL или другая серия', '$where: тараза жооп берди, бирок буйруктарды түшүнгөн жок — бул R/SL сериясындагы Масса-К эмес', '$where: tarozi javob berdi, lekin buyruqlarni tushunmadi — bu R/SL seriyali Massa-K emas', '$where: the scale answered but did not understand the commands — not a Massa-K R/SL series', '$where: tartı yanıt verdi ama komutları anlamadı — R/SL serisi Massa-K değil'),
      _ => _noAnswer(c, where),
    },
  ];
}

List<String> _shtrikhCheckLines(BuildContext c, ScaleProfile p, ShtrikhCheckResult r) {
  final where = 'UDP ${p.port}';
  if (r.ok) {
    final info = r.info;
    final st = r.status;
    final lines = <String>[
      c.t5(
        '$where: весы ответили${info == null || info.name.isEmpty ? '' : ' (${info.name})'}${r.beeped ? ', подан звуковой сигнал' : ''}',
        '$where: тараза жооп берди${info == null || info.name.isEmpty ? '' : ' (${info.name})'}${r.beeped ? ', үн сигналы берилди' : ''}',
        '$where: tarozi javob berdi${info == null || info.name.isEmpty ? '' : ' (${info.name})'}${r.beeped ? ', ovozli signal berildi' : ''}',
        '$where: the scale answered${info == null || info.name.isEmpty ? '' : ' (${info.name})'}${r.beeped ? ', a beep was sounded' : ''}',
        '$where: tartı yanıt verdi${info == null || info.name.isEmpty ? '' : ' (${info.name})'}${r.beeped ? ', sesli sinyal verildi' : ''}',
      ),
    ];
    if (st != null) {
      lines.add(c.t5(
        'Знаков цены на весах: ${st.decimalPointDigits} (читаются с весов), ячеек: ${st.productTableSize}, ${st.isIdle ? 'весы свободны' : 'весы заняты (меню или ввод)'}.',
        'Таразада баанын белгилери: ${st.decimalPointDigits} (таразадан окулат), уячалар: ${st.productTableSize}, ${st.isIdle ? 'тараза бош' : 'тараза бош эмес (меню же киргизүү)'}.',
        'Tarozida narx xonalari: ${st.decimalPointDigits} (tarozidan o‘qiladi), kataklar: ${st.productTableSize}, ${st.isIdle ? 'tarozi bo‘sh' : 'tarozi band (menyu yoki kiritish)'}.',
        'Price decimals on the scale: ${st.decimalPointDigits} (read from the scale), slots: ${st.productTableSize}, ${st.isIdle ? 'the scale is free' : 'the scale is busy (menu or input)'}.',
        'Tartıda fiyat hanesi: ${st.decimalPointDigits} (tartıdan okunur), hücre: ${st.productTableSize}, ${st.isIdle ? 'tartı boş' : 'tartı meşgul (menü veya giriş)'}.',
      ));
    }
    lines.add(c.t5(
      'Пароль в проверке не участвует — он понадобится при отправке.',
      'Сырсөз текшерүүгө катышпайт — жөнөтүүдө керек болот.',
      'Parol tekshiruvda ishtirok etmaydi — yuborishda kerak bo‘ladi.',
      'The password is not used in the check — it is needed when sending.',
      'Parola kontrolde kullanılmaz — gönderimde gerekir.',
    ));
    return lines;
  }
  if (r.notScale) {
    return [c.t5('$where: по этому адресу отвечает не весы Штрих-ПРИНТ', '$where: бул даректе Штрих-ПРИНТ таразасы эмес жооп берет', '$where: bu manzilda Shtrix-PRINT tarozisi emas javob beradi', '$where: this address answers, but it is not a Shtrih-PRINT scale', '$where: bu adres yanıt veriyor ama Shtrih-PRINT tartısı değil')];
  }
  return [
    r.errorKind == 'timeout' || r.errorKind == 'nak'
        ? c.t5(
            '$where: нет ответа — проверьте IP и UDP-порт (он задаётся в системном меню весов, обычно 1111), весы включены',
            '$where: жооп жок — IP жана UDP портун текшериңиз (ал таразанын тутум менюсунда коюлат, адатта 1111), тараза күйүк',
            '$where: javob yo‘q — IP va UDP portni tekshiring (u tarozining tizim menyusida belgilanadi, odatda 1111), tarozi yoqilgan',
            '$where: no answer — check the IP and the UDP port (set in the scale system menu, usually 1111), the scale is on',
            '$where: yanıt yok — IP ve UDP portunu kontrol edin (tartının sistem menüsünde ayarlanır, genelde 1111), tartı açık',
          )
        : _noConnect(c, where),
  ];
}
