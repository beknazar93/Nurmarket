import 'dart:typed_data';

/// 2026-12-13 (режим кассы для терминалов, пакет Г «Весы по сети»): Windows-1251 для названий товаров на весах — как `Encoding.GetEncoding(1251)`
/// с заменой «?» в кассе ПК (RongtaNameCodec, DahuaTmProtocol). Своя таблица: пакетов кодировок в сборке нет, зависимости не добавляем.

/// Знаки 0x80–0xBF Windows-1251 (юникод); 0 — в таблице нет (0x98).
const List<int> _cp1251High = [
  0x0402, 0x0403, 0x201A, 0x0453, 0x201E, 0x2026, 0x2020, 0x2021, 0x20AC, 0x2030, 0x0409, 0x2039, 0x040A, 0x040C, 0x040B, 0x040F, // 80
  0x0452, 0x2018, 0x2019, 0x201C, 0x201D, 0x2022, 0x2013, 0x2014, 0x0000, 0x2122, 0x0459, 0x203A, 0x045A, 0x045C, 0x045B, 0x045F, // 90
  0x00A0, 0x040E, 0x045E, 0x0408, 0x00A4, 0x0490, 0x00A6, 0x00A7, 0x0401, 0x00A9, 0x0404, 0x00AB, 0x00AC, 0x00AD, 0x00AE, 0x0407, // A0
  0x00B0, 0x00B1, 0x0406, 0x0456, 0x0491, 0x00B5, 0x00B6, 0x00B7, 0x0451, 0x2116, 0x0454, 0x00BB, 0x0458, 0x0405, 0x0455, 0x0457, // B0
];

final Map<int, int> _cp1251Back = () {
  final m = <int, int>{};
  for (var i = 0; i < _cp1251High.length; i++) {
    if (_cp1251High[i] != 0) m[_cp1251High[i]] = 0x80 + i;
  }
  return m;
}();

/// Байт Windows-1251 для знака (UTF-16 код); null — такого знака в кодировке нет (в кассе тогда «?»).
int? cp1251Byte(int unit) {
  if (unit < 0x80) return unit;
  if (unit >= 0x0410 && unit <= 0x044F) return 0xC0 + (unit - 0x0410);
  return _cp1251Back[unit];
}

/// Строка → байты Windows-1251; знак без пары — «?» (как EncoderReplacementFallback("?")). Эмодзи (пара суррогатов) в кассе даёт ДВА «?» (сверено
/// с эталоном кассы), поэтому идём по UTF-16 кодам, а не по знакам.
Uint8List cp1251Encode(String text) {
  final out = <int>[];
  for (final u in text.codeUnits) {
    out.add(cp1251Byte(u) ?? 0x3F);
  }
  return Uint8List.fromList(out);
}
