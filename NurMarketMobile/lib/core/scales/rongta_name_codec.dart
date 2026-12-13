import 'dart:typed_data';

import 'cp1251.dart';

/// 2026-12-13 (режим кассы для терминалов, пакет Г): названия товаров для весов Rongta и Dahua — перенос из кассы ПК БАЙТ В БАЙТ
/// (`RongtaNameCodec.cs`, `DahuaTmProtocol.ReplaceUnsupportedLetters/NameBytes/EncodeName`, `RongtaTransliterator.cs`).
/// Подобрано на живых весах владельца (192.168.1.87), форму не «улучшать»: сверка с эталонами кассы — test/scales_pc_golden_test.dart.
///
/// • «!0V» (TCP 4001) у Rongta: имя ПАРАМИ байт, пара = 4 цифры (байт − 0xA0, по 2 цифры); пара (0xA3, код+0x80) — латиница/цифра/знак ASCII,
///   (0xA1, 0xA1) — пробел, остальные пары весы печатают как ДВА символа Windows-1251. Первый байт пары 0xB0…0xF7, второй 0xA0…0xFF;
///   хвостовые 0xFF/0xA0 весы отрезают. Раскладка по парам — перебором (динамическое программирование) с «ценой» замен.
/// • Карточка UDP 5001 (тип 07): имя — обычный Windows-1251 побайтно, до 36 байт (пробел 0x20, ASCII как есть).
class RongtaNameCodec {
  RongtaNameCodec._();

  /// Сколько пар (4 цифры каждая) помещается в имя «!0V».
  static const maxPairs = 32;

  static const _asciiZone = 0xA3;
  static const _spaceByte = 0xA1;
  static const _padByte = 0xA0;

  static bool _hiOk(int b) => b >= 0xB0 && b <= 0xF7;
  static bool _loOk(int b) => b >= 0xA0;

  /// Русские буквы, у которых есть латинский двойник того же вида.
  static final Map<int, int> _lookAlike = {
    for (final e in const {
      'а': 'a', 'е': 'e', 'о': 'o', 'р': 'p', 'с': 'c', 'у': 'y', 'х': 'x', //
      'А': 'A', 'В': 'B', 'Е': 'E', 'К': 'K', 'М': 'M', 'Н': 'H', 'О': 'O',
      'Р': 'P', 'С': 'C', 'Т': 'T', 'Х': 'X', 'Ё': 'E', 'ё': 'e',
    }.entries)
      e.key.codeUnitAt(0): e.value.codeUnitAt(0),
  };

  /// Кыргызские/казахские буквы, которых нет в Windows-1251 (весы печатают «?»), заменяются ближайшими русскими;
  /// перевод строки, возврат каретки и табуляция — пробел (DahuaTmProtocol.ReplaceUnsupportedLetters).
  static String replaceUnsupportedLetters(String text) {
    if (text.isEmpty) return '';
    const map = {
      'Ң': 'Н', 'ң': 'н', 'Ө': 'О', 'ө': 'о', 'Ү': 'У', 'ү': 'у', 'Ә': 'А', 'ә': 'а', 'Ғ': 'Г', 'ғ': 'г', //
      'Қ': 'К', 'қ': 'к', 'Ұ': 'У', 'ұ': 'у', 'Һ': 'Х', 'һ': 'х', '\r': ' ', '\n': ' ', '\t': ' ',
    };
    final sb = StringBuffer();
    for (final ch in text.split('')) {
      sb.write(map[ch] ?? ch);
    }
    return sb.toString();
  }

  /// Общая подготовка текста: неразрывный пробел → пробел, длинные тире → «-», обрезка краёв (как в кассе).
  static String _prepare(String? name) =>
      replaceUnsupportedLetters((name ?? '').replaceAll(' ', ' ').replaceAll('—', '-').replaceAll('–', '-').trim());

  static int? _single(int unit) {
    final b = cp1251Byte(unit);
    // «?» в кассе — признак «такого знака нет»; настоящий «?» остаётся «?»
    return b == null || (b == 0x3F && unit != 0x3F) ? null : b;
  }

  static int _upper(int unit) {
    final u = String.fromCharCode(unit).toUpperCase();
    return u.length == 1 ? u.codeUnitAt(0) : unit;
  }

  /// Байты имени парами (чётной длины), не больше [maxPairs] пар. Пустой результат — имя в этот формат не укладывается
  /// (например, «» первым знаком пары) — вызывающий обязан это заметить, а не отправлять пустое имя.
  static Uint8List encodeBytes(String? name) {
    var text = _prepare(name);
    // «я» в самом конце весы отрежут (0xFF в хвосте) — заглавная видна.
    if (text.endsWith('я')) text = '${text.substring(0, text.length - 1)}Я';

    const closed = -1;
    final units = text.codeUnits;
    final n = units.length;
    final dp = List<Map<int, _Step>>.generate(n + 1, (_) => <int, _Step>{});
    dp[0][closed] = _Step(0, closed, const []);

    void put(int i, int state, int cost, int prev, List<int> bytes) {
      final old = dp[i][state];
      if (old == null || old.cost > cost) dp[i][state] = _Step(cost, prev, bytes);
    }

    for (var i = 0; i < n; i++) {
      final ch = units[i];
      for (final entry in dp[i].entries.toList()) {
        final state = entry.key;
        final cost = entry.value.cost;
        final open = state != closed;
        List<int> close() => open ? [state, _padByte] : const [];

        if (ch == 0x20) {
          // Пробел после нечётной буквы — вторым байтом пары, иначе — пара A1 A1.
          put(i + 1, closed, cost, state, open ? [state, _padByte] : [_spaceByte, _spaceByte]);
          continue;
        }

        if (ch >= 0x21 && ch <= 0x7E) {
          put(i + 1, closed, cost + (open ? 4 : 0), state, [...close(), _asciiZone, ch + 0x80]);
          continue;
        }

        final variants = <(int, int)>[];
        final b = _single(ch);
        if (b != null && b >= 0xA0) variants.add((0, b));
        if (ch == 0x0451 /* ё */) {
          final e1 = _single(0x0435 /* е */);
          if (e1 != null) variants.add((1, e1));
        }
        if (ch == 0x0401 /* Ё */) {
          final e2 = _single(0x0415 /* Е */);
          if (e2 != null) variants.add((1, e2));
        }
        final upper = _upper(ch);
        if (upper != ch) {
          final ub = _single(upper);
          if (ub != null && ub >= 0xA0) variants.add((5, ub));
        }

        for (final v in variants) {
          final extra = v.$1;
          final bb = v.$2;
          if (!open && _hiOk(bb)) put(i + 1, bb, cost + extra, state, const []);
          if (open && _loOk(bb)) put(i + 1, closed, cost + extra, state, [state, bb]);
        }

        final latin = _lookAlike[ch];
        if (latin != null) {
          put(i + 1, closed, cost + 1 + (open ? 4 : 0), state, [...close(), _asciiZone, latin + 0x80]);
        }

        if (variants.isEmpty && latin == null) {
          // Знак, которого нет ни в CP1251, ни в ASCII, — «?».
          put(i + 1, closed, cost + 8 + (open ? 4 : 0), state, [...close(), _asciiZone, 0x3F + 0x80]);
        }
      }
    }

    var bestState = closed;
    var bestCost = 0x7FFFFFFF;
    for (final entry in dp[n].entries) {
      if (entry.value.cost < bestCost) {
        bestCost = entry.value.cost;
        bestState = entry.key;
      }
    }
    if (n == 0 || bestCost == 0x7FFFFFFF) return Uint8List(0);

    final chunks = <List<int>>[];
    var s = bestState;
    for (var i = n; i > 0; i--) {
      final step = dp[i][s]!;
      chunks.add(step.bytes);
      s = step.prev;
    }
    final result = <int>[];
    for (final c in chunks.reversed) {
      result.addAll(c);
    }
    if (bestState != closed) {
      result.add(bestState);
      result.add(_padByte);
    }
    if (result.length > maxPairs * 2) result.removeRange(maxPairs * 2, result.length);
    return Uint8List.fromList(result);
  }

  /// Поле имени для строки «!0V»: по 2 цифры на байт (байт − 0xA0) и «0000» в конце.
  static String encode(String? name) {
    final sb = StringBuffer();
    for (final b in encodeBytes(name)) {
      sb.write((b - _padByte).toString().padLeft(2, '0'));
    }
    sb.write('0000');
    return sb.toString();
  }

  /// Имя для 64-байтной карточки PLU (UDP 5001): обычный Windows-1251 побайтно (пробел 0x20, ASCII как есть), до [maxBytes] байт;
  /// хвостовые пробелы срезаны; «я» последней буквой (0xFF в хвосте) — заглавная.
  static Uint8List encodeCardBytes(String? name, [int maxBytes = 36]) {
    final text = _prepare(name);
    var bytes = cp1251Encode(text);
    if (bytes.length > maxBytes) bytes = Uint8List.sublistView(bytes, 0, maxBytes);
    var end = bytes.length;
    while (end > 0 && bytes[end - 1] == 0x20) {
      end--;
    }
    final out = Uint8List.fromList(bytes.sublist(0, end));
    if (out.isNotEmpty && out.last == 0xFF) {
      final ya = _single(0x042F /* Я */);
      if (ya != null) out[out.length - 1] = ya;
    }
    return out;
  }

  /// Что напечатают весы по «!0V» (для подсказки и журнала).
  static String preview(String? name) {
    final bytes = encodeBytes(name);
    final sb = StringBuffer();
    for (var i = 0; i + 1 < bytes.length; i += 2) {
      final hi = bytes[i], lo = bytes[i + 1];
      if (hi == _spaceByte && lo == _spaceByte) {
        sb.write(' ');
      } else if (hi == _asciiZone) {
        sb.writeCharCode(lo - 0x80);
      } else {
        sb.write(_decode1251(hi));
        sb.write(_decode1251(lo));
      }
    }
    return sb.toString().trimRight();
  }

  static String _decode1251(int b) {
    if (b < 0x80) return String.fromCharCode(b);
    if (b >= 0xC0) return String.fromCharCode(0x0410 + (b - 0xC0));
    return String.fromCharCode(const [
      0x0402, 0x0403, 0x201A, 0x0453, 0x201E, 0x2026, 0x2020, 0x2021, 0x20AC, 0x2030, 0x0409, 0x2039, 0x040A, 0x040C, 0x040B, 0x040F, //
      0x0452, 0x2018, 0x2019, 0x201C, 0x201D, 0x2022, 0x2013, 0x2014, 0x003F, 0x2122, 0x0459, 0x203A, 0x045A, 0x045C, 0x045B, 0x045F,
      0x0020, 0x040E, 0x045E, 0x0408, 0x00A4, 0x0490, 0x00A6, 0x00A7, 0x0401, 0x00A9, 0x0404, 0x00AB, 0x00AC, 0x00AD, 0x00AE, 0x0407,
      0x00B0, 0x00B1, 0x0406, 0x0456, 0x0491, 0x00B5, 0x00B6, 0x00B7, 0x0451, 0x2116, 0x0454, 0x00BB, 0x0458, 0x0405, 0x0455, 0x0457,
    ][b - 0x80]);
  }
}

class _Step {
  final int cost;
  final int prev;
  final List<int> bytes;
  const _Step(this.cost, this.prev, this.bytes);
}

/// Кириллица → латиница (RongtaTransliterator.cs): запасной путь для прошивок весов, не печатающих кириллицу.
/// В потоке отправки не используется (имена идут кодеками выше) — оставлено для проверки формата и будущих марок.
class RongtaTransliterator {
  RongtaTransliterator._();

  static const _map = {
    'а': 'a', 'б': 'b', 'в': 'v', 'г': 'g', 'д': 'd', 'е': 'e', 'ё': 'yo', 'ж': 'zh', 'з': 'z', 'и': 'i', //
    'й': 'y', 'к': 'k', 'л': 'l', 'м': 'm', 'н': 'n', 'о': 'o', 'п': 'p', 'р': 'r', 'с': 's', 'т': 't',
    'у': 'u', 'ф': 'f', 'х': 'kh', 'ц': 'ts', 'ч': 'ch', 'ш': 'sh', 'щ': 'sch', 'ъ': '', 'ы': 'y', 'ь': '',
    'э': 'e', 'ю': 'yu', 'я': 'ya',
    'ң': 'ng', 'ү': 'u', 'ұ': 'u', 'қ': 'q', 'ғ': 'g', 'ө': 'o', 'һ': 'h', 'і': 'i',
  };

  static String transliterate(String? text) {
    if (text == null || text.isEmpty) return '';
    final sb = StringBuffer();
    for (final ch in text.split('')) {
      final lower = ch.toLowerCase();
      final latin = lower.length == 1 ? _map[lower] : null;
      if (latin != null) {
        final isUpper = ch != lower && ch == ch.toUpperCase();
        sb.write(isUpper && latin.isNotEmpty ? latin[0].toUpperCase() + latin.substring(1) : latin);
      } else {
        sb.write(ch);
      }
    }
    return sb.toString();
  }
}
