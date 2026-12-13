/// 2026-12-13 (режим кассы для терминалов, пакет Г): предел цены весов и перевод цены в «единицы весов» — перенос ScalePriceLimits.cs и
/// DahuaTmProtocol.ScalePrice кассы ПК. Цена на весах — целое число (сом × 10^знаков), поле конечной ширины: у Dahua/Rongta («!0V», поле mprice) — 6 цифр
/// (при 2 знаках потолок 9999,99 сом). Молча обрезать нельзя — весы напечатали бы неверную цену: вызывающий проверяет [fits].
class ScalePriceLimits {
  ScalePriceLimits._();

  /// Dahua / TM-30F / Rongta по сети: поле mprice — 6 цифр.
  static const dahuaMaxUnits = 999999;

  static int _clampDecimals(int d) => d < 0 ? 0 : (d > 3 ? 3 : d);

  /// Цена (double из каталога) в единицах весов: сом × 10^знаков, округление «от нуля» (+0,5 и отбросить дробь), как decimal в кассе ПК.
  /// Цена из каталога — double (1.005 хранится как 1.00499999…), поэтому сначала она переводится в десятичную запись с 9 знаками —
  /// ровно то, что видел бы `decimal` в кассе. Отрицательная цена даёт 0 в [units] и отрицательное число в [scaleDecimal] (как в кассе).
  static int scaleDecimal(double value, int decimals) {
    if (value.isNaN || value.isInfinite) return 0;
    final d = _clampDecimals(decimals);
    if (value.abs() >= 1e15) return value < 0 ? -9007199254740991 : 9007199254740991; // заведомо не поместится ни в одно поле весов
    // 9 знаков после запятой — запас сверх цены каталога (до 4 знаков); BigInt — чтобы не терять разряды у больших чисел
    final fixed = value.abs().toStringAsFixed(9).replaceAll('.', '');
    final scaled = BigInt.parse(fixed); // value × 10^9
    final pow = BigInt.from(10).pow(d);
    final half = BigInt.from(500000000);
    final billion = BigInt.from(1000000000);
    // floor(value × 10^d + 0,5) для модуля; для отрицательной — через floor
    final up = (scaled * pow + half) ~/ billion; // для value ≥ 0 это и есть floor
    if (value >= 0) return up.toInt();
    final exact = scaled * pow; // |value| × 10^d × 10^9
    // floor(-x + 0,5) = -ceil(x - 0,5)
    final minusHalf = exact - half;
    var ceil = minusHalf ~/ billion;
    if (minusHalf % billion != BigInt.zero) ceil += BigInt.one;
    return (-ceil).toInt();
  }

  /// Цена в единицах весов; отрицательная — 0 (ScalePriceLimits.Units).
  static int units(double priceSom, int decimals) => priceSom <= 0 ? 0 : scaleDecimal(priceSom, decimals);

  /// Помещается ли цена в поле весов без обрезки.
  static bool fits(double priceSom, int maxUnits, int decimals) => units(priceSom, decimals) <= maxUnits;

  static double _pow10(int decimals) => switch (decimals) {
    <= 0 => 1,
    1 => 10,
    2 => 100,
    _ => 1000,
  };

  /// Самая большая цена в сомах, которая помещается в поле.
  static double maxPriceSom(int maxUnits, int decimals) => maxUnits / _pow10(decimals);

  /// «9 999,99» — предел для текста ошибки.
  static String formatMax(int maxUnits, int decimals) {
    final d = decimals.clamp(0, 3);
    final v = maxPriceSom(maxUnits, d).toStringAsFixed(d);
    final parts = v.split('.');
    final whole = parts[0].replaceAllMapped(RegExp(r'\B(?=(\d{3})+(?!\d))'), (_) => ' ');
    return parts.length > 1 ? '$whole,${parts[1]}' : whole;
  }
}
