import 'package:intl/intl.dart';

import '../../features/sale/cart.dart';

/// 2026-12-13 (владелец: «в мобилке 2 экран не работает»): табло покупателя Sunmi T2 Mini — маленький LCD 128×40, которым управляет служба
/// принтера Sunmi (не второй экран Android). Образец — касса ПК (SunmiLcdContent/SunmiLcdLayout). Здесь только логика строк и раскладка:
/// без Android, без картинок — проверяется юнит-тестом. Рисует картинку customer_display_render.dart, шлёт customer_display_service.dart.

/// Одна строка экрана: слева подпись, справа сумма (или один текст по центру).
class LcdRow {
  final String left;
  final String right;
  final bool center;
  const LcdRow(this.left, [this.right = '', this.center = false]);

  static const empty = LcdRow('');

  @override
  bool operator ==(Object other) => other is LcdRow && other.left == left && other.right == right && other.center == center;
  @override
  int get hashCode => Object.hash(left, right, center);
  @override
  String toString() => '[$left|$right${center ? '|c' : ''}]';
}

/// Два ряда экрана 128×40 (по 20 точек).
class LcdFrame {
  final LcdRow top;
  final LcdRow bottom;
  const LcdFrame(this.top, this.bottom);

  static const blank = LcdFrame(LcdRow.empty, LcdRow.empty);

  @override
  bool operator ==(Object other) => other is LcdFrame && other.top == top && other.bottom == bottom;
  @override
  int get hashCode => Object.hash(top, bottom);
  @override
  String toString() => '$top $bottom';
}

/// Подобранная строка: что рисовать, каким размером шрифта, и резали ли текст.
class LcdRowLayout {
  final String left;
  final String right;
  final double size;
  final bool truncated;
  const LcdRowLayout(this.left, this.right, this.size, this.truncated);
}

/// Подбор размера шрифта под ширину ряда (чистая логика; [measure] — ширина текста в точках при заданном размере шрифта).
/// Как у кассы ПК (SunmiLcdLayout): сначала самый крупный размер, при котором слева и справа всё помещается целиком; обрезка с «…» — только
/// крайний случай (самый мелкий размер всё равно не помещается), и сумма справа не режется, пока она одна помещается.
class LcdLayout {
  LcdLayout._();

  static const width = 128;
  static const height = 40;
  static const maxSize = 16.0;
  static const minSize = 10.0;
  static const step = 1.0;

  /// Промежуток между подписью слева и суммой справа, точек.
  static const gap = 4.0;
  static const ellipsis = '…';

  static LcdRowLayout fit(LcdRow row, double usableWidth, double Function(String text, double size) measure, {double maxSize = LcdLayout.maxSize, double minSize = LcdLayout.minSize}) {
    final left = row.left;
    final right = row.right;
    if (usableWidth <= 0 || (left.isEmpty && right.isEmpty)) return LcdRowLayout(left, right, maxSize, false);

    double need(double size) {
      final l = left.isEmpty ? 0.0 : measure(left, size);
      final r = right.isEmpty ? 0.0 : measure(right, size);
      return l + r + (left.isNotEmpty && right.isNotEmpty ? gap : 0.0);
    }

    for (var size = maxSize; size >= minSize - 0.001; size -= step) {
      if (need(size) <= usableWidth) return LcdRowLayout(left, right, size, false);
    }
    // Крайний случай: даже самым мелким шрифтом не помещается — режем с «…».
    final small = minSize;
    if (right.isNotEmpty && measure(right, small) > usableWidth) {
      return LcdRowLayout('', cutEnd(right, usableWidth, small, measure), small, true); // одна сумма длиннее экрана — слева ничего
    }
    final budget = usableWidth - (right.isEmpty ? 0.0 : measure(right, small) + gap);
    if (measure(ellipsis, small) > budget) return LcdRowLayout('', right, small, left.isNotEmpty); // на подпись места нет — остаётся одна сумма
    return LcdRowLayout(cutEnd(left, budget, small, measure), right, small, true);
  }

  /// Укорачивает текст справа до [budget] и добавляет «…» (пробелы перед ним убираются).
  static String cutEnd(String text, double budget, double size, double Function(String text, double size) measure) {
    if (measure(text, size) <= budget) return text;
    var cut = text;
    while (cut.length > 1) {
      cut = cut.substring(0, cut.length - 1).trimRight();
      if (cut.isNotEmpty && measure(cut + ellipsis, size) <= budget) return cut + ellipsis;
    }
    return ellipsis;
  }
}

/// Надписи табло на языке приложения (порядок как в context.t5: ru, ky, uz, en, tr).
class LcdLabels {
  final String welcome;
  final String total;
  final String toPay;
  final String thanks;
  final String change;
  final String paid;
  final String emptyCheck;
  final String test;
  final String som;
  const LcdLabels({
    required this.welcome,
    required this.total,
    required this.toPay,
    required this.thanks,
    required this.change,
    required this.paid,
    required this.emptyCheck,
    required this.test,
    required this.som,
  });

  static String _pick(String lang, String ru, String ky, String uz, String en, String tr) => switch (lang) {
    'ky' => ky,
    'uz' => uz,
    'en' => en,
    'tr' => tr,
    _ => ru,
  };

  static LcdLabels of(String lang) => LcdLabels(
    welcome: _pick(lang, 'Добро пожаловать', 'Кош келиңиз', 'Xush kelibsiz', 'Welcome', 'Hoş geldiniz'),
    total: _pick(lang, 'Итого:', 'Жыйынтык:', 'Jami:', 'Total:', 'Toplam:'),
    toPay: _pick(lang, 'К оплате', 'Төлөнүүчү', "To'lov", 'To pay', 'Ödenecek'),
    thanks: _pick(lang, 'Спасибо!', 'Рахмат!', 'Rahmat!', 'Thank you!', 'Teşekkürler!'),
    change: _pick(lang, 'Сдача:', 'Кайтарым:', 'Qaytim:', 'Change:', 'Para üstü:'),
    paid: _pick(lang, 'Оплачено:', 'Төлөндү:', "To'landi:", 'Paid:', 'Ödendi:'),
    emptyCheck: _pick(lang, 'Чек пуст', 'Чек бош', "Chek bo'sh", 'Receipt is empty', 'Fiş boş'),
    test: _pick(lang, 'Тест экрана', 'Экранды текшерүү', 'Ekran sinovi', 'Screen test', 'Ekran testi'),
    som: _pick(lang, 'сом', 'сом', "so'm", 'som', 'som'),
  );
}

/// Что показать на табло: чистые функции «состояние → два ряда». Деньги не пересчитываются — берутся готовые суммы, которые видит кассир.
class LcdContent {
  LcdContent._();

  /// Сколько знаков отдаём рисунку ряда: режем только совсем длинное, остальное сжимает шрифт.
  static const maxChars = 40;

  static final _money = NumberFormat('#,##0.##', 'ru');

  /// Сумма для табло: «1 250,5» (обычный пробел вместо неразрывного, чтобы не зависеть от глифа).
  static String amount(double v) => _money.format(v.isFinite ? v : 0).replaceAll(RegExp('[  ]'), ' ');

  static String _qty(double v) => NumberFormat('#,##0.###', 'ru').format(v.isFinite ? v : 0).replaceAll(RegExp('[  ]'), ' ');

  /// Название для табло: без переводов строк и управляющих знаков, без пробелов по краям, не длиннее [max] (с «…»).
  static String clean(String? text, {int max = maxChars}) {
    final t = (text ?? '').replaceAll(RegExp(r'[\u0000-\u001F\u007F]+'), ' ').replaceAll(RegExp(r'\s+'), ' ').trim();
    if (t.length <= max) return t;
    return max <= 1 ? t.substring(0, max < 0 ? 0 : max) : '${t.substring(0, max - 1).trimRight()}…';
  }

  static LcdRow _centered(String text) => LcdRow(clean(text), '', true);

  static LcdFrame welcome(LcdLabels l, String? store) => LcdFrame(_centered(_store(store)), _centered(l.welcome));

  static LcdFrame emptyCheck(LcdLabels l, String? store) => LcdFrame(_centered(l.emptyCheck), _centered(_store(store)));

  /// Последний пробитый товар (количество, название, сумма строки) и «Итого» — сумма чека, как её видит кассир (со скидкой).
  static LcdFrame item(LcdLabels l, {required String name, required double qty, required String unit, required bool weighed, required double lineTotal, required double total}) {
    final q = _qty(qty);
    final left = weighed ? '$q ${clean(unit, max: 6)} ${clean(name)}' : (qty == 1 ? clean(name) : '$q× ${clean(name)}');
    return LcdFrame(LcdRow(left.trim(), amount(lineTotal)), LcdRow(l.total, amount(total)));
  }

  static LcdFrame toPay(LcdLabels l, double total) => LcdFrame(_centered(l.toPay), LcdRow('${amount(total)} ${l.som}', '', true));

  /// После оплаты: есть сдача — «Сдача: N» и «Спасибо!»; нет — «Спасибо!» и «Оплачено: N».
  static LcdFrame paid(LcdLabels l, {required double total, required double change}) {
    if (change > 0.004) return LcdFrame(LcdRow(l.change, amount(change)), _centered(l.thanks));
    return LcdFrame(_centered(l.thanks), total > 0.004 ? LcdRow(l.paid, amount(total)) : LcdRow.empty);
  }

  static LcdFrame test(LcdLabels l) => LcdFrame(_centered(l.test), LcdRow(l.total, amount(1234.5)));

  static String _store(String? s) {
    final t = clean(s);
    return t.isEmpty ? 'NurCRM' : t;
  }

  /// Какая строка чека «последняя пробитая»: первая, чья подпись (товар, цена, количество) не встречалась в прошлом чеке
  /// (новая строка или у прежней изменилось количество). Ничего нового (удалили строку, сменили скидку) — последняя строка списка.
  static int lastTouchedIndex(List<String> before, List<CartLine> lines) {
    if (lines.isEmpty) return -1;
    final seen = <String, int>{};
    for (final s in before) {
      seen[s] = (seen[s] ?? 0) + 1;
    }
    for (var i = lines.length - 1; i >= 0; i--) {
      final s = lineSignature(lines[i]);
      final n = seen[s] ?? 0;
      if (n == 0) return i;
      seen[s] = n - 1;
    }
    return lines.length - 1;
  }

  static String lineSignature(CartLine l) => '${l.productId}|${l.variantId ?? ''}|${l.salePackageId ?? ''}|${l.price.toStringAsFixed(2)}|${l.qty.toStringAsFixed(3)}';
}
