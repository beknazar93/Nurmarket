import '../../features/scan/barcode_lookup.dart' show ScaleRules, WeightLabel, parseWeightLabel;

/// 2026-12-13 (режим кассы для терминалов, пакет Г): сверка формата весовой этикетки, которую печатают весы после выгрузки, с тем, что читает продажа
/// (`ScaleRules` / `parseWeightLabel`). Весы Rongta, тип штрихкода 07 («DD IIIII WW.WWW C»: отдел 2 цифры, код товара 5 цифр, вес в граммах 5 цифр,
/// контрольная цифра EAN-13): на весах владельца 13.11.2026 этикетка 5,165 кг на 1074,32 сом напечатала 2000011051655 (код 11), касса прочитала верно.
/// У типа по весу предела суммы нет — этикетки с суммой >1000 сом печатаются со штрихкодом (с типом 02 их штрихкод пропадал).
class ScaleLabelCheck {
  ScaleLabelCheck._();

  /// Контрольная цифра EAN-13 для 12 цифр.
  static String ean13Check(String digits12) {
    var sum = 0;
    for (var i = 0; i < 12; i++) {
      sum += (digits12.codeUnitAt(i) - 48) * (i.isEven ? 1 : 3);
    }
    return '${(10 - sum % 10) % 10}';
  }

  /// Этикетка типа 07: отдел [department] (2 цифры), [code] (5 цифр), вес в граммах [grams] (5 цифр).
  static String type07Sample({required int department, required int code, required int grams}) {
    String d(int v, int n) {
      final t = (v < 0 ? 0 : v).toString();
      return t.length >= n ? t.substring(t.length - n) : t.padLeft(n, '0');
    }

    final body = '${d(department, 2)}${d(code, 5)}${d(grams, 5)}';
    return body + ean13Check(body);
  }

  /// Почему этикетка выгружаемого товара не будет прочитана продажей как ВЕС товара с этим PLU; пусто — всё читается.
  /// [department] — «префикс штрихкода» весов (по умолчанию 20), [plu] — PLU/код товара.
  static String? problem({required int department, required int plu, ScaleRules? rules}) {
    if (plu < 1 || plu > 99999) return 'code';
    final sample = type07Sample(department: department, code: plu, grams: 1000);
    final label = parseWeightLabel(sample, rules: rules ?? ScaleRules.current);
    if (label == null) return 'unread';
    if (label.isAmount) return 'amount';
    if (!_hasCode(label, plu)) return 'layout';
    return null;
  }

  static bool _hasCode(WeightLabel label, int plu) => label.candidates.any((c) => c.code.length == 5 && int.tryParse(c.code) == plu);
}
