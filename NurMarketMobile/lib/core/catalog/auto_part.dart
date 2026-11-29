import 'part_numbers.dart';

// 2026-11-28 (владелец: «все автозапчасти имеют номер детали»): данные запчасти товара сферы «Автозапчасти» — то, что телефон читает и пишет на сервер.
// Раскладка ровно как у кассы (AutoPartInfo / ProductEditDialog.AutoPart): номер детали — поле товара `article` («как ввели», CZ-031) и атрибут `part_no_norm`
// (тот же номер без пробелов и дефисов); OEM-номера (оригинальные) — `oem`, `oem_2…`; кросс-номера — `cross_1…` (нормализованные); «подходит к» (марка и модель авто одной строкой «Toyota Camry 2012-2017») — `fits_1…`;
// состояние — `condition` (new / used / refurb); ячейка — поле `storage_location`. `part_type` и чужие атрибуты телефон не правит и при записи
// возвращает как есть: PATCH заменяет массив `attributes` ЦЕЛИКОМ (ответ Умара 19.11), поэтому перед записью берётся свежий список с сервера.
// Отдельных ключей марки и модели (car_brand / car_model) ни у сервера, ни у кассы нет — их телефон НЕ придумывает.
class AutoPartData {
  static const maxCross = 10;
  static const maxOem = 5;
  static const maxFits = 10;
  static const maxAttributes = 30;
  static const maxValue = 64;
  static const maxLocation = 32;
  static const conditions = ['new', 'used', 'refurb'];

  /// Номер детали как ввели («CZ-031»); пусто — не задан.
  final String partNo;

  /// OEM-номера (оригинальные), нормализованные.
  final List<String> oem;

  /// Кросс-номера (аналоги других производителей), нормализованные.
  final List<String> cross;

  /// «Подходит к»: марка, модель, годы — по строке на авто.
  final List<String> fits;

  /// new / used / refurb или пусто.
  final String condition;

  /// original / oes / aftermarket — не правится на телефоне, но сохраняется (у «новой» детали его ставит касса).
  final String partType;
  final String location;

  const AutoPartData({this.partNo = '', this.oem = const [], this.cross = const [], this.fits = const [], this.condition = '', this.partType = '', this.location = ''});

  bool get isEmpty => partNo.isEmpty && oem.isEmpty && cross.isEmpty && fits.isEmpty && condition.isEmpty && location.isEmpty;

  /// Номер детали без пробелов и дефисов — значение атрибута `part_no_norm`.
  String get partNoNorm => PartNumbers.norm(partNo);

  /// Код со сканера «устроен как штрихкод» (EAN-8 / UPC-A / EAN-13 / ITF-14: только цифры, 8, 12, 13 или 14 знаков). Иначе в сфере «Автозапчасти»
  /// это номер детали («CZ-031», «0986452041» из 10 цифр) — «Добавить товар» подставит его в поле номера, а не в штрихкод.
  static bool isBarcodeShaped(String code) => RegExp(r'^(\d{8}|\d{12,14})$').hasMatch(code.trim());

  static String _s(Object? v) => v == null ? '' : v.toString().trim();

  /// Из ответа сервера (products/{id}/ или строка products/list). Нет полей — пустые значения.
  factory AutoPartData.fromServer(Map<dynamic, dynamic> m) {
    var partNo = _s(m['article']);
    if (partNo.isEmpty) partNo = _s(m['sku']);
    String attrNo = '';
    final cross = <(int, String)>[];
    final oem = <(int, String)>[];
    final fits = <(int, String)>[];
    var condition = '', partType = '';
    final attrs = m['attributes'];
    if (attrs is List) {
      for (final a in attrs) {
        if (a is! Map) continue;
        final key = _s(a['key']);
        final value = _s(a['value']);
        if (value.isEmpty) continue;
        if (key == 'part_no_norm') {
          attrNo = value;
        } else if (key == 'condition') {
          final v = value.toLowerCase();
          if (conditions.contains(v)) condition = v;
        } else if (key == 'part_type') {
          final v = value.toLowerCase();
          if (const ['original', 'oes', 'aftermarket'].contains(v)) partType = v;
        } else if (key == 'oem' || key.startsWith('oem_')) {
          for (final n in PartNumbers.parseList(value)) {
            oem.add((key == 'oem' ? 1 : int.tryParse(key.substring(4)) ?? 1000 + oem.length, n));
          }
        } else if (key.startsWith('cross_')) {
          for (final n in PartNumbers.parseList(value)) {
            cross.add((int.tryParse(key.substring(6)) ?? 1000 + cross.length, n));
          }
        } else if (key.startsWith('fits_')) {
          fits.add((int.tryParse(key.substring(5)) ?? 1000 + fits.length, value));
        }
      }
    }
    if (partNo.isEmpty) partNo = attrNo;
    List<String> ordered(List<(int, String)> l) {
      final sorted = [...l]..sort((x, y) => x.$1.compareTo(y.$1));
      final out = <String>[];
      for (final e in sorted) {
        if (!out.contains(e.$2)) out.add(e.$2);
      }
      return out;
    }

    return AutoPartData(
      partNo: partNo,
      oem: ordered(oem),
      cross: ordered(cross),
      fits: ordered(fits),
      condition: condition,
      partType: partType,
      location: _s(m['storage_location']),
    );
  }

  /// «Подходит к»: текст поля → строки, до [maxFits], значение до [maxValue] знаков, без повторов.
  static List<String> parseFits(String? text) {
    final out = <String>[];
    for (final line in (text ?? '').split(RegExp(r'[\n\r]'))) {
      var t = line.trim();
      if (t.isEmpty) continue;
      if (t.length > maxValue) t = t.substring(0, maxValue);
      if (!out.any((x) => x.toLowerCase() == t.toLowerCase())) out.add(t);
      if (out.length >= maxFits) break;
    }
    return out;
  }

  AutoPartData copyWith({String? partNo, List<String>? oem, List<String>? cross, List<String>? fits, String? condition, String? location}) => AutoPartData(
    partNo: partNo ?? this.partNo,
    oem: oem ?? this.oem,
    cross: cross ?? this.cross,
    fits: fits ?? this.fits,
    condition: condition ?? this.condition,
    partType: partType,
    location: location ?? this.location,
  );

  static bool _same(List<String> a, List<String> b) => a.length == b.length && [for (var i = 0; i < a.length; i++) a[i] == b[i]].every((x) => x);

  /// Менялись ли атрибуты, которыми владеет телефон (номер, кросс, «подходит к», состояние).
  bool attrsDiffer(AutoPartData o) => partNoNorm != o.partNoNorm || !_same(oem, o.oem) || !_same(cross, o.cross) || !_same(fits, o.fits) || condition != o.condition;

  /// Атрибуты для записи: чужие атрибуты [server] — как пришли (значение и единица не меняются), свои — заново. Не больше [maxAttributes].
  /// `part_type` остаётся, пока деталь не стала «б/у» или «восстановленной» (у «Новой» он осмыслен, у остальных — нет, как State кассы).
  List<Map<String, Object?>> mergeAttributes(Object? server) {
    final out = <Map<String, Object?>>[];
    final dropType = condition == 'used' || condition == 'refurb';
    if (server is List) {
      for (final a in server) {
        if (a is! Map) continue;
        final key = _s(a['key']);
        if (key.isEmpty) continue;
        if (key == 'part_no_norm' || key == 'condition' || key == 'oem' || key.startsWith('oem_') || key.startsWith('cross_') || key.startsWith('fits_')) continue;
        if (key == 'part_type' && dropType) continue;
        final value = a['value'];
        if (value == null || (value is String && value.trim().isEmpty)) continue;
        final unit = _s(a['unit']);
        out.add({'key': key, 'value': value, if (unit.isNotEmpty) 'unit': unit});
      }
    }
    void add(String key, String value) {
      if (value.isEmpty || out.length >= maxAttributes) return;
      out.add({'key': key, 'value': value.length <= maxValue ? value : value.substring(0, maxValue)});
    }

    add('part_no_norm', partNoNorm);
    add('condition', condition);
    for (var i = 0; i < oem.length && i < maxOem; i++) {
      add(i == 0 ? 'oem' : 'oem_${i + 1}', oem[i]);
    }
    for (var i = 0; i < cross.length && i < maxCross; i++) {
      add('cross_${i + 1}', cross[i]);
    }
    for (var i = 0; i < fits.length && i < maxFits; i++) {
      add('fits_${i + 1}', fits[i]);
    }
    return out;
  }

  /// Поля нового товара в теле создания (`products/create-manual/`): только заполненное — пустая запчасть тело не меняет.
  Map<String, Object?> createFields() => {
    if (partNo.isNotEmpty) 'article': partNo.length > maxValue ? partNo.substring(0, maxValue) : partNo,
    if (attrsDiffer(const AutoPartData())) 'attributes': mergeAttributes(null),
    if (location.isNotEmpty) 'storage_location': location,
  };

  /// Поля правки в теле PATCH: только то, что изменилось. [freshAttributes] — свежие `attributes` карточки с сервера (ничего чужого не затираем).
  Map<String, Object?> patchFields(AutoPartData before, Object? freshAttributes) => {
    if (partNo != before.partNo) 'article': partNo.length > maxValue ? partNo.substring(0, maxValue) : partNo,
    if (attrsDiffer(before)) 'attributes': mergeAttributes(freshAttributes),
    if (location != before.location) 'storage_location': location,
  };

  /// Что-то из изменённого уходит на сервер.
  bool differs(AutoPartData o) => partNo != o.partNo || attrsDiffer(o) || location != o.location;

  /// Короткая строка для плитки и списка: «CZ-031 · яч. A-3-2» (пусто — нет ни номера, ни ячейки).
  String line({String cellWord = ''}) => [
    if (partNo.isNotEmpty) partNo,
    if (location.isNotEmpty) cellWord.isEmpty ? location : '$cellWord $location',
  ].join(' · ');
}
