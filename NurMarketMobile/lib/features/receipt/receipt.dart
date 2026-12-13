import '../../core/api/api_client.dart';
import '../sale/variant_service.dart';
import '../../core/api/session_store.dart';
import '../../core/util/ui.dart';
import '../payment/receipt_qr.dart' as qr;
import '../sale/cart.dart';

/// 13.10, владелец: «отображение чека сделай красивым и приведи чек по стандартам Кыргызстана».
/// Один чек — три вида: экран (ReceiptView), PDF (receipt_pdf.dart) и текст для мессенджера/QR.
///
/// По Порядку применения ККМ (ПКМ КР от 08.04.2022 № 193): в чеке — реквизиты продавца (наименование, ИНН, адрес),
/// номер, дата и время, позиции (наименование, количество, цена, стоимость), итог и форма оплаты; у фискального чека —
/// регистрационный номер ККМ, номер фискального модуля, ФД и ФПД, налоги и QR для проверки. Пока продажа не прошла
/// через ККМ (сервер не прислал ФД), документ называется «Товарный чек» — не выдаём его за кассовый.
/// Язык документа — русский, как у печатного чека кассы.
class ReceiptLine {
  final String name;
  final double qty;
  final String unit;
  final double price;
  final double discount;
  final double total;

  /// 2026-11-06 (аудит №5, М7-01): сумма строки до скидки так, как её посчитал сервер (весовая — вниз до шага весов); null — qty × price (HALF_UP).
  final double? gross;

  /// 2026-11-28 (сфера «Автозапчасти»): номер детали (артикул) — «Арт. CZ-031» под названием; пусто — строки нет (другие сферы чек не меняют).
  final String article;
  const ReceiptLine({required this.name, required this.qty, this.unit = '', required this.price, this.discount = 0, required this.total, this.gross, this.article = ''});

  /// Строка под названием на бумаге и в тексте («Арт.» — документ по-русски, как весь чек); пусто — нет артикула.
  String get articleText => article.isEmpty ? '' : 'Арт. $article';

  /// Сумма строки до скидки для бумаги: [gross] или qty × price, HALF_UP до копейки.
  double get printedGross => gross ?? roundMoney(qty * price);
}

class ReceiptTax {
  final String name;
  final double amount;
  const ReceiptTax(this.name, this.amount);
}

/// Фискальные реквизиты (часть 20 ТЗ бэкенда) — есть, только когда продажа зарегистрирована в ККМ.
class ReceiptFiscal {
  final String regNumber;
  final String fiscalModule;
  final String fd;
  final String fpd;
  final String? checkUrl;
  final List<ReceiptTax> taxes;
  const ReceiptFiscal({this.regNumber = '', this.fiscalModule = '', this.fd = '', this.fpd = '', this.checkUrl, this.taxes = const []});

  static ReceiptFiscal? parse(Map<String, dynamic>? sale) {
    if (sale == null) return null;
    final f = sale['fiscal'] is Map ? (sale['fiscal'] as Map).cast<String, dynamic>() : sale;
    final fd = str(f, 'fd') ?? str(f, 'fd_number') ?? str(f, 'fiscal_document');
    if (fd == null) return null;
    final taxes = <ReceiptTax>[
      for (final t in asList(f['taxes'] ?? sale['taxes'])) ReceiptTax(str(t, 'name') ?? str(t, 'title') ?? 'Налог', num0(t, 'amount')),
    ];
    return ReceiptFiscal(
      regNumber: str(f, 'reg_number') ?? str(f, 'rn_kkm') ?? str(f, 'registration_number') ?? '',
      fiscalModule: str(f, 'fiscal_module') ?? str(f, 'fm') ?? str(f, 'fm_number') ?? '',
      fd: fd,
      fpd: str(f, 'fpd') ?? str(f, 'fiscal_sign') ?? '',
      checkUrl: str(f, 'check_url') ?? str(f, 'qr') ?? str(f, 'qr_url'),
      taxes: taxes,
    );
  }
}

/// 2026-12-11 (живая проверка): единый вид номера чека — с нулями, как на самом чеке (2289 → 002289); в заголовках «Чек №2289» и на ленте
/// «Чек № 002289» он был разным. Номер не из цифр (офлайн-метка) остаётся как есть.
String checkNoText(String number) => number.isEmpty ? '—' : (int.tryParse(number) != null ? number.padLeft(6, '0') : number);

class Receipt {
  final String shop;
  final String inn;
  final String address;
  final bool isReturn;
  final String number;
  final String shift;
  final DateTime at;
  final String cashier;
  final String cashbox;
  final String client;

  /// 2026-11-28 (П2, поля онлайн-чека как у конкурента): продавец-консультант (`consultant_display` продажи — то же поле, что в чеке кассы),
  /// телефон покупателя (`client.phone` / `client_phone`) и заметка продажи (`note` / `comment`) — только если сервер их прислал; пусто — строки нет.
  final String seller;
  final String clientPhone;
  final String note;
  final List<ReceiptLine> lines;
  final double discount;
  final double total;
  final String payment; // cash | card | transfer | debt | mixed
  final double? received;
  final double change;

  /// 2026-12-13 (пакет Б): смешанная оплата — наличная и безналичная части (сумма = итог); у остальных способов null.
  final double? cashAmount;
  final double? cardAmount;
  final ReceiptFiscal? fiscal;
  final String? eReceiptUrl;

  /// 2026-11-26: id продажи на сервере — по нему просим ссылку на красивый чек (POST pos/sales/{id}/share-link/), если её нет в ответе.
  /// null — офлайн-чек (ссылка появится после синхронизации) или сервер ссылку отозвал (share_url: null) — новую молча не создаём.
  final String? saleId;
  final bool offline;

  /// 2026-10-22 (мобилка, деньги): продажа в долг — срок «Вернуть до» (как в чеке кассы; у сервера в продаже его нет).
  final DateTime? debtDue;

  /// 2026-11-02 (аудит №2, М3-02): подытог корзины (FLOOR весовых + HALF_UP остальных) — чтобы «Сумма без скидки − Скидка = ИТОГО» сходилось
  /// до копейки; null — по строкам чека.
  final double? subtotalOverride;

  /// 2026-11-05 (М4-14, М6-06): строка «Округление» — на сколько сумма напечатанных строк больше подытога (минус) или меньше (плюс); 0 — не показываем.
  final double weightRounding;

  const Receipt({
    required this.shop,
    this.inn = '',
    this.address = '',
    this.isReturn = false,
    this.number = '',
    this.shift = '',
    required this.at,
    this.cashier = '',
    this.cashbox = '',
    this.client = '',
    this.seller = '',
    this.clientPhone = '',
    this.note = '',
    required this.lines,
    this.discount = 0,
    required this.total,
    this.payment = 'cash',
    this.received,
    this.change = 0,
    this.cashAmount,
    this.cardAmount,
    this.fiscal,
    this.eReceiptUrl,
    this.saleId,
    this.offline = false,
    this.debtDue,
    this.subtotalOverride,
    this.weightRounding = 0,
  });

  /// 2026-10-22 (мобилка, деньги): строки оплаты для экрана, PDF, текста и печати. В долг — «Внесено / Долг / Вернуть до»
  /// (раньше «В долг: 300» при чеке 1000 и предоплате 300 — будто весь чек 300).
  /// 2026-11-26: тот же чек со ссылкой на страницу чека (получена позже запросом share-link).
  Receipt withEReceiptUrl(String? url) => Receipt(
    shop: shop,
    inn: inn,
    address: address,
    isReturn: isReturn,
    number: number,
    shift: shift,
    at: at,
    cashier: cashier,
    cashbox: cashbox,
    client: client,
    seller: seller,
    clientPhone: clientPhone,
    note: note,
    lines: lines,
    discount: discount,
    total: total,
    payment: payment,
    received: received,
    change: change,
    cashAmount: cashAmount,
    cardAmount: cardAmount,
    fiscal: fiscal,
    eReceiptUrl: url,
    saleId: saleId,
    offline: offline,
    debtDue: debtDue,
    subtotalOverride: subtotalOverride,
    weightRounding: weightRounding,
  );

  List<(String, String)> get paymentLines {
    if (payment == 'debt') {
      final paid = received ?? 0;
      final debt = roundMoney(total - paid);
      final d = debtDue;
      return [
        ('Оплата', paymentText),
        if (paid > 0) ('Внесено', money(paid)),
        ('Долг', money(debt < 0 ? 0 : debt)),
        if (d != null) ('Вернуть до', '${d.day.toString().padLeft(2, '0')}.${d.month.toString().padLeft(2, '0')}.${d.year}'),
      ];
    }
    // 2026-12-13 (пакет Б): смешанная — «Оплата: Смешанная», «Наличными: …», «Безналичными: …» (как CartReceiptTextBuilder кассы ПК)
    if (payment == 'mixed') {
      final c = cashAmount, k = cardAmount;
      return [('Оплата', paymentText), if (c != null && k != null) ...[('Наличными', money(c)), ('Безналичными', money(k))]];
    }
    return [(paymentText, money(received ?? total))];
  }

  double get subtotal => subtotalOverride ?? roundMoney(lines.fold(0.0, (s, l) => s + (l.gross ?? l.qty * l.price)));
  int get itemCount => lines.length;

  String get title {
    if (fiscal == null) return isReturn ? 'ТОВАРНЫЙ ЧЕК · ВОЗВРАТ' : 'ТОВАРНЫЙ ЧЕК';
    return isReturn ? 'КАССОВЫЙ ЧЕК · ВОЗВРАТ ПРИХОДА' : 'КАССОВЫЙ ЧЕК · ПРИХОД';
  }

  String get paymentText => switch (payment) {
    'cash' => 'Наличными',
    // 2026-11-29 (владелец: «в безнал входит оплата по QR и переводом — не разделяй»): card и qr с других устройств — тоже «Безналичными»
    'card' || 'transfer' || 'qr' => 'Безналичными',
    'debt' => 'В долг',
    'mixed' => 'Смешанная', // 2026-12-13: как «Способ оплаты: Смешанная» кассы ПК
    _ => payment,
  };

  String get dateText =>
      '${at.day.toString().padLeft(2, '0')}.${at.month.toString().padLeft(2, '0')}.${at.year} ${at.hour.toString().padLeft(2, '0')}:${at.minute.toString().padLeft(2, '0')}';

  /// Номер с нулями, как на кассе: 1744 → 001744.
  String get numberText => checkNoText(number);

  /// Чек сразу после оплаты — из корзины (сервер мог ещё не ответить: offline).
  factory Receipt.fromCart({
    required Session? session,
    required Cart cart,
    required String? number,
    required String payment,
    double? received,
    double? cashAmount,
    double? cardAmount,
    String client = '',
    Map<String, dynamic>? response,
    bool offline = false,
    DateTime? debtDue,
    double? serverTotal,
  }) {
    // 2026-11-06 (аудит №5, М7-01/М7-02): строки — как их запишет сервер (весовые вниз до шага весов, одинаковые склеены), gross печатается на бумаге
    final lines = [for (final l in cart.printedLines) ReceiptLine(name: l.name, qty: l.qty, unit: l.unit, price: l.price, discount: l.discount, total: l.total, gross: l.gross, article: l.article)];
    // 2026-11-05 (М4-14): итог чека — из ответа сервера (его и записал сервер), корзина — запасной путь (чек в очереди, ответ без суммы)
    final total = serverTotal != null && serverTotal > 0 ? serverTotal : cart.total;
    final discount = roundMoney(cart.lineDiscounts + cart.orderDiscount);
    return Receipt(
      shop: _shop(session),
      inn: session?.companyInn ?? '',
      address: session?.companyAddress ?? '',
      number: number ?? '',
      shift: _shiftNo(response),
      at: DateTime.now(),
      cashier: session?.userName ?? '',
      cashbox: session?.cashboxName ?? '',
      client: client,
      lines: lines,
      discount: discount,
      total: total,
      payment: payment,
      received: received,
      change: payment == 'cash' && received != null && received > total ? roundMoney(received - total) : 0,
      cashAmount: payment == 'mixed' ? cashAmount : null,
      cardAmount: payment == 'mixed' ? cardAmount : null,
      fiscal: ReceiptFiscal.parse(response),
      eReceiptUrl: qr.eReceiptUrl(response),
      // 2026-11-26: ссылки в ответе нет и ключа share_url тоже нет — можно запросить; share_url: null — отозвана, не создаём
      saleId: qr.hasShareUrlKey(response) ? null : str(response, 'id'),
      offline: offline,
      debtDue: debtDue,
      subtotalOverride: cart.printedSubtotal, // 2026-11-05 (аудит №4, М6-06): подытог = сумма напечатанных строк
      // 2026-11-05 (ревью волн 0–3, М-5): «Округление» — от ИТОГОВОЙ суммы (серверной, если есть), чтобы бумага сходилась до копейки:
      // сумма напечатанных строк − скидка − итог. Без ответа сервера (total = cart.total) это прежний cart.paperRounding.
      weightRounding: roundMoney(cart.printedSubtotal - discount - total),
    );
  }

  /// Чек из «Чеков» — по ответу сервера `pos/sales/{id}/`.
  factory Receipt.fromSale({
    required Session? session,
    required Map<String, dynamic> sale,
    required String number,
    required double total,
    required DateTime? at,
    required String payment,
    String status = '',
    bool articles = false,
  }) {
    dynamic items = sale['items'] ?? sale['lines'];
    if (items == null && sale['cart'] is Map) items = (sale['cart'] as Map)['items'];
    final lines = <ReceiptLine>[];
    for (final m in asList(items)) {
      final qty = num0(m, 'quantity') > 0 ? num0(m, 'quantity') : num0(m, 'qty');
      final price = num0(m, 'unit_price') > 0 ? num0(m, 'unit_price') : num0(m, 'price');
      final lineTotal = num0(m, 'total') > 0 ? num0(m, 'total') : (num0(m, 'line_total') > 0 ? num0(m, 'line_total') : roundMoney(qty * price));
      final discTotal = num0(m, 'discount_total');
      // 2026-11-06 (аудит №5, М7-03): у весовой строки разница qty × price − line_total меньше шага весов — это округление сервера (вниз),
      // а не скидка: без неё на повторной печати была «скидка −0,01», которой никто не давал.
      final step = (ServerRounding.weightStepCents < 1 ? 1 : ServerRounding.weightStepCents) / 100;
      final diff = qty * price - lineTotal;
      final weighed = _isWeighedItem(m, _unitOf(m));
      final rounded = weighed && discTotal <= 0 && diff > 0 && diff < step + 0.005;
      final disc = discTotal > 0 ? discTotal : (rounded ? 0.0 : roundMoney(diff.clamp(0, double.infinity).toDouble()));
      lines.add(
        ReceiptLine(
          name: saleItemName(m), // 2026-10-31: с размером и цветом
          qty: qty,
          // 2026-10-27 (М4): штука из упаковки (sale_package_id в строке продажи) — «3 шт × 12», а не единица упаковки товара
          // 2026-12-11 (живая проверка): сервер без единицы у строки — «1 × 10», сразу после оплаты — «1 шт × 10»; теперь везде «шт» по умолчанию
          unit: (str(m, 'sale_package_id') ?? '').isNotEmpty || _unitOf(m).isEmpty ? 'шт' : _unitOf(m),
          price: price,
          discount: disc,
          total: lineTotal,
          gross: weighed && (discTotal > 0 || rounded) ? roundMoney(lineTotal + disc) : null,
          // 2026-11-28 (сфера «Автозапчасти»): артикул строки продажи, если сервер его прислал (имена полей — как у товара: article / sku; у строки — product_article / product_sku)
          article: articles ? (str(m, 'product_article') ?? str(m, 'article') ?? str(m, 'product_sku') ?? str(m, 'sku') ?? '').trim() : '',
        ),
      );
    }
    final gross = roundMoney(lines.fold(0.0, (s, l) => s + (l.gross ?? l.qty * l.price)));
    final client = sale['client'] is Map
        ? (str((sale['client'] as Map).cast<String, dynamic>(), 'full_name') ?? str((sale['client'] as Map).cast<String, dynamic>(), 'name') ?? '')
        : (str(sale, 'client_name') ?? '');
    final received = num0(sale, 'cash_received') > 0 ? num0(sale, 'cash_received') : (num0(sale, 'received') > 0 ? num0(sale, 'received') : null);
    final clientMap = sale['client'] is Map ? (sale['client'] as Map).cast<String, dynamic>() : null;
    return Receipt(
      shop: _shop(session),
      inn: session?.companyInn ?? '',
      address: session?.companyAddress ?? '',
      isReturn: status.contains('return') || str(sale, 'kind') == 'return',
      number: number,
      shift: _shiftNo(sale),
      at: at ?? DateTime.tryParse(str(sale, 'created_at') ?? '')?.toLocal() ?? DateTime.now(),
      cashier:
          // 2026-10-26 (живой аудит, П4): сервер отдаёт кассира в cashier_display, а кассу — в cashbox_name
          str(sale, 'cashier_display') ??
          str(sale, 'cashier_name') ??
          str(sale, 'user_display') ??
          (sale['user'] is Map ? str((sale['user'] as Map).cast<String, dynamic>(), 'full_name') ?? '' : ''),
      cashbox: str(sale, 'cashbox_name') ?? str(sale, 'cashbox_display') ?? '',
      client: client,
      // 2026-11-28 (П2): только то, что есть в ответе продажи
      seller: (str(sale, 'consultant_display') ?? str(sale, 'consultant_name') ?? '').trim(),
      clientPhone: (str(clientMap, 'phone') ?? str(sale, 'client_phone') ?? '').trim(),
      note: (str(sale, 'note') ?? str(sale, 'comment') ?? '').trim(),
      lines: lines,
      discount: roundMoney((gross - total).clamp(0, double.infinity).toDouble()),
      total: total,
      payment: payment,
      received: received,
      change: num0(sale, 'change') > 0 ? num0(sale, 'change') : (received != null && received > total ? roundMoney(received - total) : 0),
      // 2026-12-13 (пакет Б): сервер хранит смешанную в cash_amount / card_amount продажи; нет обеих частей — строк разбивки в чеке нет
      cashAmount: payment == 'mixed' && num0(sale, 'cash_amount') + num0(sale, 'card_amount') > 0 ? num0(sale, 'cash_amount') : null,
      cardAmount: payment == 'mixed' && num0(sale, 'cash_amount') + num0(sale, 'card_amount') > 0 ? num0(sale, 'card_amount') : null,
      fiscal: ReceiptFiscal.parse(sale),
      eReceiptUrl: qr.eReceiptUrl(sale),
      saleId: str(sale, 'id'),
    );
  }

  static String _unitOf(Map<String, dynamic> m) => str(m, 'unit') ?? '';

  static bool _isWeighedItem(Map<String, dynamic> m, String unit) {
    final u = unit.trim().toLowerCase();
    return m['is_weight'] == true || u == 'кг' || u == 'kg' || u == 'г' || u == 'g';
  }

  static String _shop(Session? s) => (s?.companyName.isNotEmpty ?? false) ? s!.companyName : 'NurCRM';

  static String _shiftNo(Map<String, dynamic>? m) {
    if (m == null) return '';
    final shift = m['shift'];
    if (shift is Map) return str(shift.cast<String, dynamic>(), 'number') ?? '';
    return str(m, 'shift_number') ?? '';
  }

  /// Текст для мессенджера и QR без ссылки — те же реквизиты строками.
  String toText() {
    const dash = '--------------------------------';
    final b = StringBuffer()..writeln(shop);
    if (inn.isNotEmpty) b.writeln('ИНН $inn');
    if (address.isNotEmpty) b.writeln(address);
    b
      ..writeln(title)
      ..writeln('Чек № $numberText${shift.isEmpty ? '' : ' · смена № $shift'}')
      ..writeln(dateText);
    if (cashier.isNotEmpty) b.writeln('Кассир: $cashier');
    if (seller.isNotEmpty) b.writeln('Продавец: $seller');
    if (client.isNotEmpty) b.writeln('Покупатель: $client');
    if (clientPhone.isNotEmpty) b.writeln('Тел. покупателя: $clientPhone');
    if (note.isNotEmpty) b.writeln('Заметка: $note');

    b.writeln(dash);
    for (var i = 0; i < lines.length; i++) {
      final l = lines[i];
      b.writeln('${i + 1}. ${l.name}');
      if (l.article.isNotEmpty) b.writeln('   ${l.articleText}');
      b.writeln('  ${qtyText(l.qty)}${l.unit.isEmpty ? '' : ' ${l.unit}'} × ${money(l.price)} = ${money(l.total)}');
      if (l.discount > 0) b.writeln('  скидка −${money(l.discount)}');
    }
    b.writeln(dash);
    if (discount > 0) b.writeln('Скидка: −${money(discount)}');
    if (weightRounding.abs() >= 0.005) b.writeln('Округление: ${roundingSigned(weightRounding)}'); // 2026-11-05 (М4-14, М6-06)
    b.writeln('ИТОГО: ${money(total)} сом');
    for (final (k, v) in paymentLines) {
      b.writeln('$k: $v');
    }
    if (change > 0) b.writeln('Сдача: ${money(change)}');
    final f = fiscal;
    if (f != null) {
      for (final t in f.taxes) {
        b.writeln('${t.name}: ${money(t.amount)}');
      }
      if (f.regNumber.isNotEmpty) b.writeln('РН ККМ: ${f.regNumber}');
      if (f.fiscalModule.isNotEmpty) b.writeln('ФМ: ${f.fiscalModule}');
      b.writeln('ФД: ${f.fd}${f.fpd.isEmpty ? '' : '  ФПД: ${f.fpd}'}');
    }
    if (eReceiptUrl != null) b.writeln('Электронный чек: $eReceiptUrl');
    b.writeln('Спасибо за покупку!');
    return b.toString();
  }

  String get fileName => '${isReturn ? 'Возврат' : 'Чек'} №$numberText';
}

/// 2026-11-05 (аудит №4, М6-06): строка «Округление» чека: [v] > 0 — вычитается («−0,01»), [v] < 0 — прибавляется («+0,01»).
/// [ascii] — дефис вместо «−» (чековые принтеры без Юникода).
String roundingSigned(double v, {bool ascii = false}) => v > 0 ? '${ascii ? '-' : '−'}${money(v)}' : '+${money(-v)}';
