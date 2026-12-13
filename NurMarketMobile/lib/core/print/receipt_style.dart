/// 2026-12-13 (просьба владельца: «редактор чека тоже добавь в мобилку»): вид печатного чека — что показывать, свой текст сверху и снизу, размер текста,
/// число копий. Хранится на устройстве (настройка `printer.receiptStyle`), как и сам принтер. Модуль без Flutter — проверяется юнит-тестами
/// (test/receipt_style_1213_test.dart).
///
/// Скрыть НЕЛЬЗЯ (в модели таких полей просто нет): позиции, количество, цену, ИТОГО, способ оплаты и части смешанной, сдачу, фискальные поля (ФД/ФПД, РН ККМ,
/// ФМ, налоги), пометку «сохранён без связи». У фискального чека (есть ФД) не скрываются и реквизиты продавца (название, адрес, номер, дата) — как на ПК
/// «Фискальный чек ГНС печатается по требованиям ГНС и здесь не меняется».
/// Вид по умолчанию — [ReceiptStyle.standard]: чек печатается байт в байт как до редактора.
/// 2026-12-13 (редактор чека как на ПК): к виду добавлен [template] — блоки чека в формате кассы ПК (порядок, «печатать», выравнивание, жирность, размер, свой текст).
/// Пока шаблона нет (прежние сохранённые виды), свой текст и «Крупный текст» живут в прежних полях и печатаются так же, как раньше; после первой правки блоков они
/// переезжают в шаблон ([ReceiptTemplate.fromLegacy]) и ничего не теряются.
library;

import 'dart:convert';

import 'receipt_template.dart';

class ReceiptStyle {
  /// Название магазина, адрес, строка кассира и кассы, номер чека (и смена), дата и время.
  final bool showShop;
  final bool showAddress;
  final bool showCashier;
  final bool showCashbox;
  final bool showNumber;
  final bool showDate;

  /// «Арт. …» под названием позиции (у «Автозапчастей»).
  final bool showArticle;

  /// Строки «скидка» у позиции и «Скидка» в итогах.
  final bool showDiscounts;

  /// «Покупатель» и «Тел. покупателя».
  final bool showClient;

  /// Телефон магазина — отдельной строкой под адресом; пусто — строки нет (в чеке сервера телефона магазина нет, поэтому он вводится здесь).
  final String phone;

  /// Свой текст: [headerText] — в самом верху, [footerText] — под «Спасибо за покупку!». До [maxTextLines] строк и [maxTextChars] знаков.
  /// 2026-12-13: при шаблоне блоков текст берётся из его блоков «Текст шапки» и «Текст подвала».
  final String _headerText;
  final String _footerText;
  String get headerText => template?.textOf(ReceiptTemplate.headerText) ?? _headerText;
  String get footerText => template?.textOf(ReceiptTemplate.footerText) ?? _footerText;

  /// Крупный текст: весь чек печатается вдвое крупнее (двойная ширина и высота), строка — вдвое короче. При шаблоне блоков — все блоки двойного размера.
  final bool _large;
  bool get large => template?.isLarge ?? _large;

  /// Копий чека за одну печать (1–[maxCopies]).
  final int copies;

  /// 2026-12-13: блоки чека (как в редакторе кассы ПК); null — прежний вид без блоков.
  final ReceiptTemplate? template;

  const ReceiptStyle({
    this.showShop = true,
    this.showAddress = true,
    this.showCashier = true,
    this.showCashbox = true,
    this.showNumber = true,
    this.showDate = true,
    this.showArticle = true,
    this.showDiscounts = true,
    this.showClient = true,
    this.phone = '',
    this._headerText = '',
    this._footerText = '',
    this._large = false,
    this.copies = 1,
    this.template,
  });

  static const standard = ReceiptStyle();

  static const maxCopies = 3;
  static const maxTextLines = 6;
  static const maxTextChars = 400;
  static const maxPhoneChars = 30;

  /// Вид как до редактора — [receiptLines] и [receiptToEscPos] дают прежние байты.
  bool get isStandard =>
      showShop &&
      showAddress &&
      showCashier &&
      showCashbox &&
      showNumber &&
      showDate &&
      showArticle &&
      showDiscounts &&
      showClient &&
      phone.trim().isEmpty &&
      _headerText.trim().isEmpty &&
      _footerText.trim().isEmpty &&
      !_large &&
      copies <= 1 &&
      (template == null || template!.isDefault);

  /// Блоки чека, по которым печатается чек: свои, а у прежнего вида — собранные из его текстов и «Крупного текста».
  ReceiptTemplate get effectiveTemplate => template ?? ReceiptTemplate.fromLegacy(headerText: _headerText, footerText: _footerText, large: _large);

  /// Вид с этими блоками: прежние поля текста и размера уходят в шаблон (чтобы не складывались дважды).
  ReceiptStyle withTemplate(ReceiptTemplate t) => ReceiptStyle(
    showShop: showShop,
    showAddress: showAddress,
    showCashier: showCashier,
    showCashbox: showCashbox,
    showNumber: showNumber,
    showDate: showDate,
    showArticle: showArticle,
    showDiscounts: showDiscounts,
    showClient: showClient,
    phone: phone,
    copies: copies,
    template: t.normalized(),
  );

  ReceiptStyle copyWith({
    bool? showShop,
    bool? showAddress,
    bool? showCashier,
    bool? showCashbox,
    bool? showNumber,
    bool? showDate,
    bool? showArticle,
    bool? showDiscounts,
    bool? showClient,
    String? phone,
    String? headerText,
    String? footerText,
    bool? large,
    int? copies,
  }) {
    // при блоках чека текст и размер правятся в самих блоках
    var tpl = template;
    if (tpl != null) {
      if (headerText != null) tpl = tpl.withText(ReceiptTemplate.headerText, headerText);
      if (footerText != null) tpl = tpl.withText(ReceiptTemplate.footerText, footerText);
      if (large != null) tpl = tpl.withAllSize(large ? 3 : 1);
    }
    return ReceiptStyle(
      showShop: showShop ?? this.showShop,
      showAddress: showAddress ?? this.showAddress,
      showCashier: showCashier ?? this.showCashier,
      showCashbox: showCashbox ?? this.showCashbox,
      showNumber: showNumber ?? this.showNumber,
      showDate: showDate ?? this.showDate,
      showArticle: showArticle ?? this.showArticle,
      showDiscounts: showDiscounts ?? this.showDiscounts,
      showClient: showClient ?? this.showClient,
      phone: phone ?? this.phone,
      headerText: template != null ? '' : (headerText ?? _headerText),
      footerText: template != null ? '' : (footerText ?? _footerText),
      large: template != null ? false : (large ?? _large),
      copies: copies ?? this.copies,
      template: tpl,
    );
  }

  /// Приведение к допустимому виду: длины текста, число копий, блоки.
  ReceiptStyle normalized() => ReceiptStyle(
    showShop: showShop,
    showAddress: showAddress,
    showCashier: showCashier,
    showCashbox: showCashbox,
    showNumber: showNumber,
    showDate: showDate,
    showArticle: showArticle,
    showDiscounts: showDiscounts,
    showClient: showClient,
    phone: _limit(phone, 1, maxPhoneChars),
    headerText: _limit(_headerText, maxTextLines, maxTextChars),
    footerText: _limit(_footerText, maxTextLines, maxTextChars),
    large: _large,
    copies: copies.clamp(1, maxCopies),
    template: template?.normalized(),
  );

  static String _limit(String s, int lines, int chars) {
    final t = s.replaceAll('\r', '').split('\n').map((l) => l.trimRight()).take(lines).join('\n').trim();
    return t.length > chars ? t.substring(0, chars) : t;
  }

  Map<String, Object?> toJson() => {
    'shop': showShop,
    'address': showAddress,
    'cashier': showCashier,
    'cashbox': showCashbox,
    'number': showNumber,
    'date': showDate,
    'article': showArticle,
    'discounts': showDiscounts,
    'client': showClient,
    'phone': phone,
    if (template == null) ...{'header': _headerText, 'footer': _footerText, 'large': _large},
    'copies': copies,
    if (template != null) 'template': template!.toJson(),
  };

  /// Разбор сохранённого: пусто или испорчено — стандартный вид; незнакомое поле — по умолчанию. Прежний формат (без блоков) читается как есть.
  static ReceiptStyle fromJson(String? raw) {
    if (raw == null || raw.trim().isEmpty) return standard;
    try {
      final m = jsonDecode(raw);
      if (m is! Map) return standard;
      bool b(String k) => m[k] != false;
      String s(String k) => m[k] is String ? m[k] as String : '';
      return ReceiptStyle(
        showShop: b('shop'),
        showAddress: b('address'),
        showCashier: b('cashier'),
        showCashbox: b('cashbox'),
        showNumber: b('number'),
        showDate: b('date'),
        showArticle: b('article'),
        showDiscounts: b('discounts'),
        showClient: b('client'),
        phone: s('phone'),
        headerText: s('header'),
        footerText: s('footer'),
        large: m['large'] == true,
        copies: (m['copies'] as num?)?.toInt() ?? 1,
        template: m['template'] is Map ? ReceiptTemplate.tryParse(m['template']) : null,
      ).normalized();
    } catch (_) {
      return standard;
    }
  }

  String toJsonString() => jsonEncode(normalized().toJson());

  @override
  bool operator ==(Object other) => other is ReceiptStyle && other.toJsonString() == toJsonString();

  @override
  int get hashCode => toJsonString().hashCode;

  /// Подхватить вид с кассы ПК: общие настройки магазина `nurmarket-kassa` (ShowStoreName, ShowAddress, ShowReceiptNumber, ShowDate и шаблон чека
  /// `ReceiptTemplateJson` — блоки целиком: порядок, «печатать», выравнивание, жирность, размер, свой текст). Берётся только то, что в мобилке можно менять;
  /// остальное остаётся как у телефона. Позиции, ИТОГО и фискальные поля выключить нельзя и на телефоне — выключение на ПК не берётся.
  /// [settings] — поле `settings` ответа `api/main/app-settings/nurmarket-kassa/`; нет нужных ключей — вид не меняется (null).
  static ReceiptStyle? fromKassaSettings(ReceiptStyle base, Map<dynamic, dynamic>? settings) {
    if (settings == null) return null;
    bool? flag(String k) {
      final v = settings[k];
      if (v is bool) return v;
      if (v is String) {
        final t = v.trim().toLowerCase();
        if (t == 'true') return true;
        if (t == 'false') return false;
      }
      return null;
    }

    var out = base;
    var found = false;
    void take(String key, ReceiptStyle Function(bool v) f) {
      final v = flag(key);
      if (v == null) return;
      found = true;
      out = f(v);
    }

    take('ShowStoreName', (v) => out.copyWith(showShop: v));
    take('ShowAddress', (v) => out.copyWith(showAddress: v));
    take('ShowReceiptNumber', (v) => out.copyWith(showNumber: v));
    take('ShowDate', (v) => out.copyWith(showDate: v));

    // шаблон чека: значение — строка JSON (так хранит касса) или уже объект. 2026-12-13: берётся целиком
    final tpl = ReceiptTemplate.tryParse(settings['ReceiptTemplateJson']);
    if (tpl != null) {
      found = true;
      out = out.withTemplate(tpl);
    }
    return found ? out.normalized() : null;
  }
}
