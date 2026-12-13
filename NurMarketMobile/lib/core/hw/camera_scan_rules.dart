/// 2026-12-13 («Скан sunmi не работает», T2 Mini): правила камеры-сканера окна SCAN. Чистая логика без платформы — её проверяют тесты.
/// Камера присылает КАЖДОЕ чтение кода в кадре (до ~7 раз в секунду, пока товар перед окном); здесь решается, когда это настоящий скан:
///  • один и тот же код, пока товар остаётся перед окном, — один скан; повтор — когда код не виден не меньше [repeatGap] (0,7 с);
///  • чтение подтверждается двумя кадрами подряд с тем же кодом (не дальше [repeatGap] друг от друга); исключение — форматы с контрольной цифрой
///    (EAN-13/8, UPC-A/E): там хватает одного верного чтения, цифра проверяется и здесь.
class CamFormat {
  CamFormat._();

  // Значения Barcode.FORMAT_* из ML Kit (то, что присылает SunmiCameraScanner.kt)
  static const code128 = 1;
  static const code39 = 2;
  static const qr = 256;
  static const ean13 = 32;
  static const ean8 = 64;
  static const upcA = 512;
  static const upcE = 1024;

  static const _selfChecked = {ean13, ean8, upcA, upcE};

  /// Формат с контрольной цифрой.
  static bool hasCheckDigit(int format) => _selfChecked.contains(format);

  /// Читаемое имя для окна проверки.
  static String name(int format) => switch (format) {
    code128 => 'Code128',
    code39 => 'Code39',
    qr => 'QR',
    ean13 => 'EAN-13',
    ean8 => 'EAN-8',
    upcA => 'UPC-A',
    upcE => 'UPC-E',
    _ => '#$format',
  };

  /// Контрольная цифра EAN-13 / EAN-8 / UPC-A верна (одни цифры, длина 13, 8 или 12). UPC-E проверяет сам ML Kit.
  static bool checkDigitOk(String digits) {
    final n = digits.length;
    if ((n != 13 && n != 8 && n != 12) || !RegExp(r'^\d+$').hasMatch(digits)) return false;
    var sum = 0;
    // справа налево, без последней цифры: позиции 1, 3, 5… — вес 3, остальные — вес 1
    for (var i = 0; i < n - 1; i++) {
      final d = digits.codeUnitAt(n - 2 - i) - 48;
      sum += i.isEven ? d * 3 : d;
    }
    return (10 - sum % 10) % 10 == digits.codeUnitAt(n - 1) - 48;
  }
}

class _Track {
  _Track(this.lastSeen);
  DateTime lastSeen;
  int hits = 1;
  bool emitted = false;
}

class CameraScanRules {
  CameraScanRules({this.repeatGap = const Duration(milliseconds: 700), this.keepFor = const Duration(seconds: 5)});

  /// Код не виден дольше этого — следующий показ считается новым сканом; два чтения дальше друг от друга — не подтверждение.
  final Duration repeatGap;

  /// Забывать коды, которых не было в кадре дольше этого (чтобы таблица не росла).
  final Duration keepFor;

  final _seen = <String, _Track>{};

  /// Чтение кода [code] формата [format] в момент [now]. Возвращает код, который пора отдать кассе (один раз за показ товара), иначе null.
  String? accept(String code, int format, DateTime now) {
    final c = code.trim();
    if (c.isEmpty || c.length > 128) return null;
    if (_seen.length > 32) _seen.removeWhere((_, t) => now.difference(t.lastSeen) > keepFor);
    final t = _seen[c];
    if (t == null) {
      _seen[c] = _Track(now);
    } else {
      final gap = now.difference(t.lastSeen);
      if (gap >= repeatGap) {
        // код пропадал из кадра — это новый показ товара
        t.emitted = false;
        t.hits = 1;
      } else if (!t.emitted) {
        t.hits++;
      }
      t.lastSeen = now;
    }
    final cur = _seen[c]!;
    if (cur.emitted) return null;
    // EAN/UPC: одного верного чтения хватает (цифру проверяем сами); остальные форматы — два кадра подряд
    final single = CamFormat.hasCheckDigit(format) && (format == CamFormat.upcE || CamFormat.checkDigitOk(c));
    if (cur.hits >= (single ? 1 : 2)) {
      cur.emitted = true;
      return c;
    }
    return null;
  }

  /// Забыть всё (смена экрана, выключение).
  void reset() => _seen.clear();
}
