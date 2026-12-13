/// 2026-12-13 (печать штрихкодов): какой штрихкод печатать по тексту кода. Модуль без Flutter — проверяется юнит-тестами.
/// Правило как у картинки этикетки ([barcodeFor] в label_bitmap.dart) и у кассы ПК: 13 цифр с верной контрольной цифрой — EAN-13, 8 цифр с верной — EAN-8,
/// иначе Code128. Сам код не выдумывается: пустой или такой, что в Code128 не записать (не ASCII, длиннее 40) — null.
library;

enum LabelBarcodeKind { ean13, ean8, code128 }

/// Контрольная цифра EAN-13/EAN-8 сходится (длина проверяется отдельно).
bool _checkOk(String digits) {
  var sum = 0;
  final n = digits.length;
  for (var i = 0; i < n - 1; i++) {
    final d = digits.codeUnitAt(i) - 0x30;
    // веса справа налево от цифры перед контрольной: 3, 1, 3, 1 …
    sum += d * ((n - 2 - i).isEven ? 3 : 1);
  }
  return (10 - sum % 10) % 10 == digits.codeUnitAt(n - 1) - 0x30;
}

bool isValidEan13(String c) => RegExp(r'^\d{13}$').hasMatch(c) && _checkOk(c);
bool isValidEan8(String c) => RegExp(r'^\d{8}$').hasMatch(c) && _checkOk(c);

/// Вид штрихкода для [raw]; null — печатать нечего (пусто) или код в штрихкод не записать.
LabelBarcodeKind? labelBarcodeKindOf(String raw) {
  final c = raw.trim();
  if (c.isEmpty) return null;
  if (isValidEan13(c)) return LabelBarcodeKind.ean13;
  if (isValidEan8(c)) return LabelBarcodeKind.ean8;
  if (c.length <= 40 && c.codeUnits.every((u) => u >= 0x20 && u <= 0x7E)) return LabelBarcodeKind.code128;
  return null;
}

/// Код для печати: из основного штрихкода товара и дополнительных (через перевод строки) берётся первый, который можно напечатать;
/// предпочтение — EAN-13/EAN-8. Коды упаковок («код|кол-во|название») не берутся — это не штрихкод единицы товара. Нет такого — пустая строка.
String pickLabelCode(String? main, [String altBarcodes = '']) {
  final all = [
    if (main != null && main.trim().isNotEmpty) main.trim(),
    for (final a in altBarcodes.split('\n')) if (a.trim().isNotEmpty && !a.contains('|')) a.trim(),
  ];
  for (final c in all) {
    final k = labelBarcodeKindOf(c);
    if (k == LabelBarcodeKind.ean13 || k == LabelBarcodeKind.ean8) return c;
  }
  for (final c in all) {
    if (labelBarcodeKindOf(c) != null) return c;
  }
  return '';
}
