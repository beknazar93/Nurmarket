/// 2026-12-13 (просьба владельца: «редактора как в десктопе нету — чека и штрихкода»): шаблон этикетки/ценника — тот же, что в «Редакторе ценников» кассы ПК
/// (LabelTemplate.cs, LabelDesigner.cs, LabelExtras.cs): размер в мм, встроенные элементы (штрихкод, название, цена, артикул, единица, магазин, размер и цвет),
/// свои элементы поверх них (текст, старая цена, скидка, бренд, дата, ячейка, линия, логотип, QR витрины, PLU), рамка, шрифт, вид штрихкода. Формат JSON — как в ПК
/// (PascalCase, enum числом): шаблоны «Мои шаблоны» магазина (`LabelDesignsJson`) читаются в телефоне, шаблон телефона читается на кассе. Что ПК пишет новее телефона,
/// сохраняется как есть (незнакомые поля шаблона, элемента и записи списка). Модуль без Flutter — проверяется юнит-тестами (test/label_template_1213_test.dart).
library;

import 'dart:convert';
import 'dart:math' as math;

/// Вид штрихкода в шаблоне (число в JSON: 0 авто, 1 EAN-13, 2 Code 128, 3 QR).
enum LabelBarcodeFormat { auto, ean13, code128, qr }

/// Виды своих элементов (числа в JSON — как в ПК, новые только в конец).
enum LabelExtraKind { freeText, oldPrice, discount, brand, date, cell, line, logo, shopQr, plu }

/// Ключи встроенных элементов (порядок — как у кассы: BuiltIns).
const labelBuiltInKeys = ['barcode', 'name', 'price', 'sku', 'unit', 'store', 'variant'];

/// Рамка одного элемента: положение и размер в мм от левого верхнего угла и оформление текста.
class LabelBox {
  final double x;
  final double y;
  final double w;
  final double h;
  final bool enabled;

  /// null — как у шаблона.
  final String? fontFamily;
  final double? fontSizePx;

  /// null — как раньше (цена и «Размер и цвет» жирные, остальное обычное).
  final bool? bold;
  final bool? italic;

  /// 0 — слева, 1 — по центру, 2 — справа; null — по центру.
  final int? align;

  /// 0, 90, 180, 270.
  final int rotation;
  final Map<String, Object?> extra;

  const LabelBox({
    this.x = 0,
    this.y = 0,
    this.w = 10,
    this.h = 5,
    this.enabled = true,
    this.fontFamily,
    this.fontSizePx,
    this.bold,
    this.italic,
    this.align,
    this.rotation = 0,
    this.extra = const {},
  });

  LabelBox copyWith({
    double? x,
    double? y,
    double? w,
    double? h,
    bool? enabled,
    Object? fontFamily = _keep,
    Object? fontSizePx = _keep,
    Object? bold = _keep,
    Object? italic = _keep,
    Object? align = _keep,
    int? rotation,
  }) => LabelBox(
    x: x ?? this.x,
    y: y ?? this.y,
    w: w ?? this.w,
    h: h ?? this.h,
    enabled: enabled ?? this.enabled,
    fontFamily: identical(fontFamily, _keep) ? this.fontFamily : fontFamily as String?,
    fontSizePx: identical(fontSizePx, _keep) ? this.fontSizePx : fontSizePx as double?,
    bold: identical(bold, _keep) ? this.bold : bold as bool?,
    italic: identical(italic, _keep) ? this.italic : italic as bool?,
    align: identical(align, _keep) ? this.align : align as int?,
    rotation: rotation ?? this.rotation,
    extra: extra,
  );

  static const _keep = Object();

  Map<String, Object?> toJson() => {
    ...extra,
    'XMm': _r(x),
    'YMm': _r(y),
    'WidthMm': _r(w),
    'HeightMm': _r(h),
    'Enabled': enabled,
    'FontFamily': fontFamily,
    'FontSizePx': fontSizePx,
    'Bold': bold,
    'Italic': italic,
    'Align': align,
    'Rotation': rotation,
  };

  static const knownKeys = {'XMm', 'YMm', 'WidthMm', 'HeightMm', 'Enabled', 'FontFamily', 'FontSizePx', 'Bold', 'Italic', 'Align', 'Rotation'};

  static LabelBox fromJson(Object? j, {LabelBox fallback = const LabelBox(), Set<String> skip = const {}}) {
    if (j is! Map) return fallback;
    final extra = <String, Object?>{};
    j.forEach((k, v) {
      if (!knownKeys.contains(k) && !skip.contains(k)) extra['$k'] = v;
    });
    return LabelBox(
      x: _d(j['XMm'], fallback.x),
      y: _d(j['YMm'], fallback.y),
      w: _d(j['WidthMm'], fallback.w),
      h: _d(j['HeightMm'], fallback.h),
      enabled: j['Enabled'] is bool ? j['Enabled'] as bool : true,
      fontFamily: j['FontFamily'] is String ? j['FontFamily'] as String : null,
      fontSizePx: j['FontSizePx'] is num ? (j['FontSizePx'] as num).toDouble() : null,
      bold: j['Bold'] is bool ? j['Bold'] as bool : null,
      italic: j['Italic'] is bool ? j['Italic'] as bool : null,
      align: j['Align'] is num ? (j['Align'] as num).toInt() : null,
      rotation: j['Rotation'] is num ? (j['Rotation'] as num).toInt() : 0,
      extra: extra,
    );
  }
}

double _d(Object? v, double def) => v is num ? v.toDouble() : def;
double _r(double v) => (v * 1000).roundToDouble() / 1000;

/// Свой элемент этикетки (поверх встроенных).
class LabelExtra {
  final String id;
  final LabelExtraKind kind;

  /// Текст для «Произвольного текста»; формат даты для «Даты».
  final String? text;

  /// Путь к файлу логотипа (на ПК — путь на компьютере; на телефоне картинка берётся, только если файл есть здесь).
  final String? imagePath;
  final LabelBox box;
  final Map<String, Object?> extra;

  const LabelExtra({required this.id, required this.kind, this.text, this.imagePath, this.box = const LabelBox(), this.extra = const {}});

  LabelExtra copyWith({LabelBox? box, Object? text = LabelBox._keep, Object? imagePath = LabelBox._keep}) => LabelExtra(
    id: id,
    kind: kind,
    text: identical(text, LabelBox._keep) ? this.text : text as String?,
    imagePath: identical(imagePath, LabelBox._keep) ? this.imagePath : imagePath as String?,
    box: box ?? this.box,
    extra: extra,
  );

  Map<String, Object?> toJson() => {...extra, ...box.toJson(), 'Id': id, 'Kind': kind.index, 'Text': text, 'ImagePath': imagePath};

  static LabelExtra? fromJson(Object? j) {
    if (j is! Map) return null;
    final k = (j['Kind'] as num?)?.toInt() ?? 0;
    if (k < 0 || k >= LabelExtraKind.values.length) return null; // вид новее телефона: не рисуем, но весь список не ломаем
    return LabelExtra(
      id: j['Id'] is String && (j['Id'] as String).isNotEmpty ? j['Id'] as String : newId(),
      kind: LabelExtraKind.values[k],
      text: j['Text'] is String ? j['Text'] as String : null,
      imagePath: j['ImagePath'] is String ? j['ImagePath'] as String : null,
      box: LabelBox.fromJson(j, skip: const {'Id', 'Kind', 'Text', 'ImagePath'}),
      extra: {
        for (final e in j.entries)
          if (!LabelBox.knownKeys.contains(e.key) && !const {'Id', 'Kind', 'Text', 'ImagePath'}.contains(e.key)) '${e.key}': e.value,
      },
    );
  }

  static int _seq = 0;
  static String newId() {
    final s = (DateTime.now().microsecondsSinceEpoch * 1000 + (_seq++ % 1000)).toRadixString(36).padLeft(8, '0');
    return s.substring(s.length - 8);
  }
}

/// Шаблон этикетки.
class LabelTemplate {
  final double widthMm;
  final double heightMm;
  final String fontFamily;

  /// 0 — размер подбирается по высоте блока.
  final double fontSizePx;

  /// Встроенные элементы по ключам [labelBuiltInKeys].
  final Map<String, LabelBox> boxes;
  final LabelBarcodeFormat barcodeFormat;
  final int barcodeModuleDots;
  final bool barcodeShowDigits;
  final int barcodeMargin;
  final String priceCurrencyText;
  final bool priceHideDecimals;
  final String? skuCustomText;
  final bool pluBand;
  final double barcodeDigitsFontPx;
  final double pluBandFontPx;
  final bool frame;
  final double frameThicknessMm;
  final double frameRadiusMm;
  final double frameInsetMm;
  final bool frameGray;
  final bool frameDashed;
  final List<LabelExtra> extras;

  /// Свои элементы вида, которого телефон не знает (кассы новее): не рисуются, но при записи сохраняются как есть.
  final List<Object?> unknownExtras;
  final Map<String, Object?> extra;

  const LabelTemplate({
    this.widthMm = 40,
    this.heightMm = 30,
    this.fontFamily = 'Arial',
    this.fontSizePx = 0,
    this.boxes = const {},
    this.barcodeFormat = LabelBarcodeFormat.auto,
    this.barcodeModuleDots = 0,
    this.barcodeShowDigits = true,
    this.barcodeMargin = 2,
    this.priceCurrencyText = 'сом',
    this.priceHideDecimals = false,
    this.skuCustomText,
    this.pluBand = false,
    this.barcodeDigitsFontPx = 0,
    this.pluBandFontPx = 0,
    this.frame = false,
    this.frameThicknessMm = 0.3,
    this.frameRadiusMm = 0,
    this.frameInsetMm = 0,
    this.frameGray = false,
    this.frameDashed = false,
    this.extras = const [],
    this.unknownExtras = const [],
    this.extra = const {},
  });

  /// Шаблон кассы «по умолчанию» (LabelTemplate.CreateDefault): 40×30, штрихкод, название, цена.
  factory LabelTemplate.standard() => const LabelTemplate().withBoxes({
    'barcode': const LabelBox(x: 2, y: 1, w: 36, h: 16),
    'name': const LabelBox(x: 2, y: 18, w: 36, h: 6),
    'price': const LabelBox(x: 2, y: 24.5, w: 36, h: 5),
    'sku': const LabelBox(x: 2, y: 0, w: 17, h: 3, enabled: false),
    'unit': const LabelBox(x: 21, y: 0, w: 17, h: 3, enabled: false),
    'store': const LabelBox(x: 2, y: 0, w: 36, h: 3, enabled: false),
    'variant': const LabelBox(x: 2, y: 0, w: 36, h: 4, enabled: false),
  });

  LabelBox box(String key) => boxes[key] ?? _defaultBox(key);

  static LabelBox _defaultBox(String key) => switch (key) {
    'barcode' => const LabelBox(x: 2, y: 1, w: 36, h: 16),
    'name' => const LabelBox(x: 2, y: 18, w: 36, h: 6),
    'price' => const LabelBox(x: 2, y: 24.5, w: 36, h: 5),
    'sku' => const LabelBox(x: 2, y: 0, w: 17, h: 3, enabled: false),
    'unit' => const LabelBox(x: 21, y: 0, w: 17, h: 3, enabled: false),
    'store' => const LabelBox(x: 2, y: 0, w: 36, h: 3, enabled: false),
    _ => const LabelBox(x: 2, y: 0, w: 36, h: 4, enabled: false),
  };

  LabelTemplate withBoxes(Map<String, LabelBox> b) => copy(boxes: {...boxes, ...b});

  LabelTemplate withBox(String key, LabelBox b) => withBoxes({key: b});

  LabelTemplate copy({
    double? widthMm,
    double? heightMm,
    String? fontFamily,
    double? fontSizePx,
    Map<String, LabelBox>? boxes,
    LabelBarcodeFormat? barcodeFormat,
    int? barcodeModuleDots,
    bool? barcodeShowDigits,
    int? barcodeMargin,
    String? priceCurrencyText,
    bool? priceHideDecimals,
    Object? skuCustomText = LabelBox._keep,
    bool? pluBand,
    double? barcodeDigitsFontPx,
    double? pluBandFontPx,
    bool? frame,
    double? frameThicknessMm,
    double? frameRadiusMm,
    double? frameInsetMm,
    bool? frameGray,
    bool? frameDashed,
    List<LabelExtra>? extras,
  }) => LabelTemplate(
    widthMm: widthMm ?? this.widthMm,
    heightMm: heightMm ?? this.heightMm,
    fontFamily: fontFamily ?? this.fontFamily,
    fontSizePx: fontSizePx ?? this.fontSizePx,
    boxes: boxes ?? this.boxes,
    barcodeFormat: barcodeFormat ?? this.barcodeFormat,
    barcodeModuleDots: barcodeModuleDots ?? this.barcodeModuleDots,
    barcodeShowDigits: barcodeShowDigits ?? this.barcodeShowDigits,
    barcodeMargin: barcodeMargin ?? this.barcodeMargin,
    priceCurrencyText: priceCurrencyText ?? this.priceCurrencyText,
    priceHideDecimals: priceHideDecimals ?? this.priceHideDecimals,
    skuCustomText: identical(skuCustomText, LabelBox._keep) ? this.skuCustomText : skuCustomText as String?,
    pluBand: pluBand ?? this.pluBand,
    barcodeDigitsFontPx: barcodeDigitsFontPx ?? this.barcodeDigitsFontPx,
    pluBandFontPx: pluBandFontPx ?? this.pluBandFontPx,
    frame: frame ?? this.frame,
    frameThicknessMm: frameThicknessMm ?? this.frameThicknessMm,
    frameRadiusMm: frameRadiusMm ?? this.frameRadiusMm,
    frameInsetMm: frameInsetMm ?? this.frameInsetMm,
    frameGray: frameGray ?? this.frameGray,
    frameDashed: frameDashed ?? this.frameDashed,
    extras: extras ?? this.extras,
    unknownExtras: unknownExtras,
    extra: extra,
  );

  /// Элемент по ключу: встроенный (barcode, name, …) или свой (id).
  LabelBox? boxOf(String key) {
    if (labelBuiltInKeys.contains(key)) return box(key);
    for (final e in extras) {
      if (e.id == key) return e.box;
    }
    return null;
  }

  LabelTemplate withBoxOf(String key, LabelBox b) {
    if (labelBuiltInKeys.contains(key)) return withBox(key, b);
    return copy(extras: [for (final e in extras) e.id == key ? e.copyWith(box: b) : e]);
  }

  LabelExtra? extraOf(String key) {
    for (final e in extras) {
      if (e.id == key) return e;
    }
    return null;
  }

  /// Все включённые элементы (встроенные и свои) — для проверки наложений.
  Iterable<LabelBox> get visible => [for (final k in labelBuiltInKeys) box(k), for (final e in extras) e.box].where((b) => b.enabled);

  // ── JSON ──

  Map<String, Object?> toJson() => {
    ...extra,
    'WidthMm': _r(widthMm),
    'HeightMm': _r(heightMm),
    'FontFamily': fontFamily,
    'FontSizePx': fontSizePx,
    'Barcode': box('barcode').toJson(),
    'ProductName': box('name').toJson(),
    'Price': box('price').toJson(),
    'Sku': box('sku').toJson(),
    'Unit': box('unit').toJson(),
    'StoreName': box('store').toJson(),
    'Variant': box('variant').toJson(),
    'BarcodeFormat': barcodeFormat.index,
    'BarcodeModuleDots': barcodeModuleDots,
    'BarcodeShowDigits': barcodeShowDigits,
    'BarcodeMargin': barcodeMargin,
    'PriceCurrencyText': priceCurrencyText,
    'PriceHideDecimals': priceHideDecimals,
    'SkuCustomText': skuCustomText,
    if (pluBand) 'PluBand': true,
    if (barcodeDigitsFontPx != 0) 'BarcodeDigitsFontPx': barcodeDigitsFontPx,
    if (pluBandFontPx != 0) 'PluBandFontPx': pluBandFontPx,
    'Frame': frame,
    'FrameThicknessMm': frameThicknessMm,
    'FrameRadiusMm': frameRadiusMm,
    'FrameInsetMm': frameInsetMm,
    'FrameGray': frameGray,
    'FrameDashed': frameDashed,
    'Extras': [for (final e in extras) e.toJson(), ...unknownExtras],
  };

  static const _known = {
    'WidthMm', 'HeightMm', 'FontFamily', 'FontSizePx', 'Barcode', 'ProductName', 'Price', 'Sku', 'Unit', 'StoreName', 'Variant', 'BarcodeFormat',
    'BarcodeModuleDots', 'BarcodeShowDigits', 'BarcodeMargin', 'PriceCurrencyText', 'PriceHideDecimals', 'SkuCustomText', 'PluBand',
    'BarcodeDigitsFontPx', 'PluBandFontPx', 'Frame', 'FrameThicknessMm', 'FrameRadiusMm', 'FrameInsetMm', 'FrameGray', 'FrameDashed', 'Extras',
  };

  static LabelTemplate fromJson(Object? j) {
    if (j is! Map) return LabelTemplate.standard();
    final std = LabelTemplate.standard();
    int i(String k, int def) => j[k] is num ? (j[k] as num).toInt() : def;
    bool b(String k, bool def) => j[k] is bool ? j[k] as bool : def;
    final fmt = i('BarcodeFormat', 0);
    return LabelTemplate(
      widthMm: _d(j['WidthMm'], 40).clamp(1, 1000).toDouble(),
      heightMm: _d(j['HeightMm'], 30).clamp(1, 1000).toDouble(),
      fontFamily: j['FontFamily'] is String && (j['FontFamily'] as String).trim().isNotEmpty ? j['FontFamily'] as String : 'Arial',
      fontSizePx: _d(j['FontSizePx'], 0),
      boxes: {
        'barcode': LabelBox.fromJson(j['Barcode'], fallback: std.box('barcode')),
        'name': LabelBox.fromJson(j['ProductName'], fallback: std.box('name')),
        'price': LabelBox.fromJson(j['Price'], fallback: std.box('price')),
        'sku': LabelBox.fromJson(j['Sku'], fallback: std.box('sku')),
        'unit': LabelBox.fromJson(j['Unit'], fallback: std.box('unit')),
        'store': LabelBox.fromJson(j['StoreName'], fallback: std.box('store')),
        'variant': LabelBox.fromJson(j['Variant'], fallback: std.box('variant')),
      },
      barcodeFormat: fmt >= 0 && fmt < LabelBarcodeFormat.values.length ? LabelBarcodeFormat.values[fmt] : LabelBarcodeFormat.auto,
      barcodeModuleDots: i('BarcodeModuleDots', 0),
      barcodeShowDigits: b('BarcodeShowDigits', true),
      barcodeMargin: i('BarcodeMargin', 2),
      priceCurrencyText: j['PriceCurrencyText'] is String ? j['PriceCurrencyText'] as String : 'сом',
      priceHideDecimals: b('PriceHideDecimals', false),
      skuCustomText: j['SkuCustomText'] is String ? j['SkuCustomText'] as String : null,
      pluBand: b('PluBand', false),
      barcodeDigitsFontPx: _d(j['BarcodeDigitsFontPx'], 0),
      pluBandFontPx: _d(j['PluBandFontPx'], 0),
      frame: b('Frame', false),
      frameThicknessMm: _d(j['FrameThicknessMm'], 0.3),
      frameRadiusMm: _d(j['FrameRadiusMm'], 0),
      frameInsetMm: _d(j['FrameInsetMm'], 0),
      frameGray: b('FrameGray', false),
      frameDashed: b('FrameDashed', false),
      extras: [
        if (j['Extras'] is List)
          for (final e in j['Extras'] as List) ...[?LabelExtra.fromJson(e)],
      ],
      unknownExtras: [
        if (j['Extras'] is List)
          for (final e in j['Extras'] as List)
            if (e is Map && LabelExtra.fromJson(e) == null) e,
      ],
      extra: {
        for (final e in j.entries)
          if (!_known.contains(e.key)) '${e.key}': e.value,
      },
    );
  }

  /// Один шаблон из строки JSON; ошибка — null.
  static LabelTemplate? tryParse(String? raw) {
    try {
      if (raw == null || raw.trim().isEmpty) return null;
      final m = jsonDecode(raw);
      return m is Map ? fromJson(m) : null;
    } catch (_) {
      return null;
    }
  }

  @override
  bool operator ==(Object other) => other is LabelTemplate && jsonEncode(toJson()) == jsonEncode(other.toJson());

  @override
  int get hashCode => jsonEncode(toJson()).hashCode;
}

/// Запись «Моих шаблонов»: имя, шаблон, число копий по умолчанию (как BarcodeLabelPreset кассы ПК).
class LabelDesign {
  final String name;
  final LabelTemplate template;
  final int defaultCopies;
  final String copiesMode;
  final Map<String, Object?> extra;
  const LabelDesign(this.name, this.template, {this.defaultCopies = 1, this.copiesMode = 'default', this.extra = const {}});

  LabelDesign copyWith({String? name, LabelTemplate? template, int? defaultCopies}) =>
      LabelDesign(name ?? this.name, template ?? this.template, defaultCopies: defaultCopies ?? this.defaultCopies, copiesMode: copiesMode, extra: extra);

  Map<String, Object?> toJson() => {...extra, 'Name': name, 'Template': template.toJson(), 'DefaultCopies': defaultCopies, 'CopiesMode': copiesMode};

  static LabelDesign? fromJson(Object? j) {
    if (j is! Map || j['Template'] is! Map) return null;
    final name = j['Name'] is String ? (j['Name'] as String).trim() : '';
    if (name.isEmpty) return null;
    return LabelDesign(
      name,
      LabelTemplate.fromJson(j['Template']),
      defaultCopies: ((j['DefaultCopies'] as num?)?.toInt() ?? 1).clamp(1, 99),
      copiesMode: j['CopiesMode'] is String ? j['CopiesMode'] as String : 'default',
      extra: {
        for (final e in j.entries)
          if (!const {'Name', 'Template', 'DefaultCopies', 'CopiesMode'}.contains(e.key)) '${e.key}': e.value,
      },
    );
  }
}

/// Список «Моих шаблонов» (в общих настройках магазина — строка JSON, массив записей [LabelDesign]).
class LabelDesignList {
  LabelDesignList._();

  static const maxCount = 30;
  static const maxJsonBytes = 256 * 1024;
  static const maxNameChars = 40;

  static List<LabelDesign> parse(String? raw) {
    try {
      if (raw == null || raw.trim().isEmpty) return [];
      final m = jsonDecode(raw);
      if (m is! List) return [];
      return [for (final e in m) ...[?LabelDesign.fromJson(e)]].take(maxCount).toList();
    } catch (_) {
      return [];
    }
  }

  static String encode(List<LabelDesign> list) => jsonEncode([for (final d in list) d.toJson()]);

  /// Имя свободно (без учёта регистра), кроме [except].
  static bool nameFree(List<LabelDesign> list, String name, {String? except}) {
    final n = name.trim().toLowerCase();
    return !list.any((d) => d.name.toLowerCase() == n && d.name != except);
  }

  /// Новое имя для копии: «Имя копия», «Имя копия 2» …
  static String copyName(List<LabelDesign> list, String name, String suffix) {
    String cut(String s) => s.length > maxNameChars ? s.substring(0, maxNameChars) : s;
    var cand = cut('$name $suffix');
    for (var i = 2; !nameFree(list, cand); i++) {
      cand = cut('${name.length > maxNameChars - suffix.length - 4 ? name.substring(0, maxNameChars - suffix.length - 4) : name} $suffix $i');
    }
    return cand;
  }
}

// ───────────────────────────── расчёты холста (LabelDesignerMath кассы) ─────────────────────────────

class LabelMath {
  LabelMath._();

  static const minSizeMm = 15.0;
  static const maxSizeMm = 150.0;
  static const minElementMm = 0.3;

  /// Шаги сетки, мм (0 — привязки нет).
  static const gridSteps = [0.0, 0.5, 1.0, 2.0];

  /// Размеры этикеток в редакторе кассы (мм).
  static const sizes = [(30.0, 20.0), (40.0, 20.0), (40.0, 30.0), (58.0, 30.0), (58.0, 40.0), (100.0, 70.0)];

  static double snap(double v, double step) => step <= 0 ? v : (v / step).roundToDouble() * step;

  static double clampSize(double mm) => mm.clamp(minSizeMm, maxSizeMm).toDouble();

  static double _r2(double v) => (v * 100).roundToDouble() / 100;

  /// Элемент целиком внутри этикетки; ширина и высота не меньше минимума.
  static LabelBox clampInside(LabelBox e, LabelTemplate t) {
    final w = e.w.clamp(minElementMm, math.max(t.widthMm, minElementMm)).toDouble();
    final h = e.h.clamp(minElementMm, math.max(t.heightMm, minElementMm)).toDouble();
    final x = e.x.clamp(0, math.max(0, t.widthMm - w)).toDouble();
    final y = e.y.clamp(0, math.max(0, t.heightMm - h)).toDouble();
    return e.copyWith(x: x, y: y, w: w, h: h);
  }

  /// Сдвиг на dx, dy мм (с привязкой к сетке, если шаг задан).
  static LabelBox nudge(LabelBox e, LabelTemplate t, double dx, double dy, double grid) {
    final m = clampInside(e.copyWith(x: snap(e.x + dx, grid), y: snap(e.y + dy, grid)), t);
    return m.copyWith(x: _r2(m.x), y: _r2(m.y));
  }

  /// Перемещение пальцем: начальная позиция + смещение, с привязкой и границами.
  static LabelBox move(LabelBox e, LabelTemplate t, double startX, double startY, double dxMm, double dyMm, double grid) {
    final m = clampInside(e.copyWith(x: snap(startX + dxMm, grid), y: snap(startY + dyMm, grid)), t);
    return m.copyWith(x: _r2(m.x), y: _r2(m.y));
  }

  /// Размер за правый нижний угол.
  static LabelBox resize(LabelBox e, LabelTemplate t, double startW, double startH, double dxMm, double dyMm, double grid) {
    final m = clampInside(e.copyWith(w: math.max(snap(startW + dxMm, grid), minElementMm), h: math.max(snap(startH + dyMm, grid), minElementMm)), t);
    return m.copyWith(w: _r2(m.w), h: _r2(m.h));
  }

  /// Прижать к краю или центру: 'left', 'centerH', 'right', 'top', 'middleV', 'bottom'.
  static LabelBox alignTo(LabelBox e, LabelTemplate t, String to) {
    final m = clampInside(
      switch (to) {
        'left' => e.copyWith(x: 0),
        'centerH' => e.copyWith(x: (t.widthMm - e.w) / 2),
        'right' => e.copyWith(x: t.widthMm - e.w),
        'top' => e.copyWith(y: 0),
        'middleV' => e.copyWith(y: (t.heightMm - e.h) / 2),
        'bottom' => e.copyWith(y: t.heightMm - e.h),
        _ => e,
      },
      t,
    );
    return m.copyWith(x: _r2(m.x), y: _r2(m.y));
  }

  /// Заходят ли два элемента друг на друга по площади больше 0,5 мм² (подсказка, не запрет).
  static bool overlaps(LabelBox a, LabelBox b) {
    final w = math.min(a.x + a.w, b.x + b.w) - math.max(a.x, b.x);
    final h = math.min(a.y + a.h, b.y + b.h) - math.max(a.y, b.y);
    return w > 0 && h > 0 && w * h > 0.5;
  }

  /// Элемент заходит на полосу рамки (отступ + толщина) — рамка заденет текст или штрихкод.
  static bool touchesFrame(LabelBox e, LabelTemplate t) {
    if (!t.frame) return false;
    final band = frameInset(t) + frameThickness(t);
    return e.x < band - 0.01 || e.y < band - 0.01 || e.x + e.w > t.widthMm - band + 0.01 || e.y + e.h > t.heightMm - band + 0.01;
  }

  static double frameThickness(LabelTemplate t) {
    final v = t.frameThicknessMm;
    return (v.isFinite && v > 0 ? v : 0.3).clamp(0.2, 2).toDouble();
  }

  static double frameRadius(LabelTemplate t) => (t.frameRadiusMm.isFinite ? t.frameRadiusMm : 0).clamp(0, 5).toDouble();
  static double frameInset(LabelTemplate t) => (t.frameInsetMm.isFinite ? t.frameInsetMm : 0).clamp(0, 5).toDouble();

  /// Новый свой элемент: размер по виду, положение — внизу этикетки.
  static LabelExtra newExtra(LabelExtraKind kind, LabelTemplate t) {
    final w = math.max(t.widthMm - 4, 4.0);
    var box = switch (kind) {
      LabelExtraKind.discount => LabelBox(w: math.min(14, w), h: 5),
      LabelExtraKind.line => LabelBox(w: w, h: 0.4),
      LabelExtraKind.logo => LabelBox(w: math.min(10, w), h: math.min(10, math.max(t.heightMm - 2, 3))),
      LabelExtraKind.shopQr => LabelBox(w: math.min(14, w), h: math.min(14, math.max(t.heightMm - 2, 4))),
      LabelExtraKind.date || LabelExtraKind.cell => LabelBox(w: math.min(16, w), h: 3.5),
      LabelExtraKind.plu => LabelBox(w: math.min(26, w), h: math.min(8, math.max(t.heightMm - 2, 4)), fontSizePx: 0),
      _ => LabelBox(w: math.min(20, w), h: 4.5),
    };
    box = clampInside(box.copyWith(x: 2, y: math.max(0, t.heightMm - box.h - 1)), t);
    return LabelExtra(id: LabelExtra.newId(), kind: kind, text: kind == LabelExtraKind.freeText ? 'Текст' : null, box: box);
  }

  /// Дубликат элемента: чуть правее и ниже, внутри этикетки.
  static LabelExtra duplicate(LabelExtra e, LabelTemplate t) =>
      LabelExtra(id: LabelExtra.newId(), kind: e.kind, text: e.text, imagePath: e.imagePath, box: clampInside(e.box.copyWith(x: e.box.x + 1.5, y: e.box.y + 1.5), t), extra: e.extra);
}

// ───────────────────────────── готовые шаблоны кассы ─────────────────────────────

/// Готовый шаблон-пресет (LabelDesignPresets кассы): [names] — ru, ky, uz, en, tr.
class LabelPreset {
  final String id;
  final List<String> names;
  final LabelTemplate Function() build;
  const LabelPreset(this.id, this.names, this.build);
}

LabelExtra _x(LabelExtraKind kind, double x, double y, double w, double h, [LabelBox Function(LabelBox b)? tune]) {
  var b = LabelBox(x: x, y: y, w: w, h: h);
  if (tune != null) b = tune(b);
  return LabelExtra(id: LabelExtra.newId(), kind: kind, box: b);
}

LabelTemplate _lay(LabelTemplate t, String key, double x, double y, double w, double h, {bool on = true}) =>
    t.withBox(key, t.box(key).copyWith(x: x, y: y, w: w, h: h, enabled: on));

LabelTemplate _tune(LabelTemplate t, String key, LabelBox Function(LabelBox b) f) => t.withBox(key, f(t.box(key)));

/// Готовые шаблоны — те же, что в «Редакторе ценников» кассы ПК.
final List<LabelPreset> labelPresets = [
  // 2026-12-16 (просьба владельца «шаблоны сделай как в вебе»): ценники на полку из веба market.nurcrm.kg (Классика, Крупная цена, Акция; ч/б — термопринтер цвет не печатает), 58×38.
  LabelPreset('web_classic', ['Классика 58×38', 'Классика 58×38', 'Klassika 58×38', 'Classic 58×38', 'Klasik 58×38'], () {
    var t = LabelTemplate.standard().copy(widthMm: 58, heightMm: 38);
    t = _lay(t, 'store', 2, 1, 34, 4);
    t = _tune(t, 'store', (b) => b.copyWith(align: 0));
    t = _lay(t, 'name', 2, 5.5, 54, 9);
    t = _tune(t, 'name', (b) => b.copyWith(bold: true, align: 0));
    t = _lay(t, 'price', 2, 15, 54, 12);
    t = _tune(t, 'price', (b) => b.copyWith(fontSizePx: 30.0));
    t = _lay(t, 'barcode', 2, 28, 54, 9.5);
    return t.copy(extras: [_x(LabelExtraKind.date, 37, 1, 19, 4, (b) => b.copyWith(align: 2))]);
  }),
  LabelPreset('web_big', ['Крупная цена 58×38', 'Ири баа 58×38', 'Katta narx 58×38', 'Big price 58×38', 'Büyük fiyat 58×38'], () {
    var t = LabelTemplate.standard().copy(widthMm: 58, heightMm: 38);
    t = _lay(t, 'name', 2, 1.5, 54, 7);
    t = _tune(t, 'name', (b) => b.copyWith(align: 0));
    t = _lay(t, 'price', 2, 9, 54, 18);
    t = _tune(t, 'price', (b) => b.copyWith(fontSizePx: 44.0));
    t = _lay(t, 'barcode', 2, 28, 36, 9.5);
    return t.copy(extras: [_x(LabelExtraKind.date, 39, 32, 17, 4, (b) => b.copyWith(align: 2))]);
  }),
  LabelPreset('web_sale', ['Акция 58×38', 'Акция 58×38', 'Aksiya 58×38', 'Sale 58×38', 'Kampanya 58×38'], () {
    var t = LabelTemplate.standard().copy(widthMm: 58, heightMm: 38, frame: true);
    t = _lay(t, 'name', 2, 7.5, 54, 7);
    t = _tune(t, 'name', (b) => b.copyWith(bold: true));
    t = _lay(t, 'price', 2, 19, 54, 9);
    t = _tune(t, 'price', (b) => b.copyWith(fontSizePx: 26.0));
    t = _lay(t, 'barcode', 2, 28.5, 54, 8.5);
    return t.copy(
      extras: [
        LabelExtra(id: LabelExtra.newId(), kind: LabelExtraKind.freeText, text: 'АКЦИЯ', box: const LabelBox(x: 2, y: 1, w: 54, h: 6, bold: true)),
        _x(LabelExtraKind.oldPrice, 2, 14.5, 54, 4.5),
      ],
    );
  }),
  LabelPreset('simple', ['Простой 40×30', 'Жөнөкөй 40×30', 'Oddiy 40×30', 'Simple 40×30', 'Basit 40×30'], LabelTemplate.standard),
  LabelPreset('mini', ['Мини 30×20', 'Мини 30×20', 'Mini 30×20', 'Mini 30×20', 'Mini 30×20'], () {
    var t = LabelTemplate.standard().copy(widthMm: 30, heightMm: 20);
    t = _lay(t, 'barcode', 1.5, 1, 27, 9);
    t = _lay(t, 'name', 1.5, 10.5, 27, 4);
    return _lay(t, 'price', 1.5, 14.8, 27, 4.2);
  }),
  LabelPreset('shelf', ['Полка 58×40 (бренд, ячейка)', 'Текче 58×40 (бренд, уяча)', 'Javon 58×40 (brend, katak)', 'Shelf 58×40 (brand, cell)', 'Raf 58×40 (marka, hücre)'], () {
    var t = LabelTemplate.standard().copy(widthMm: 58, heightMm: 40);
    t = _lay(t, 'name', 2, 1.5, 54, 8);
    t = _lay(t, 'barcode', 2, 19, 36, 15);
    t = _lay(t, 'price', 2, 10, 36, 8);
    t = _tune(t, 'price', (b) => b.copyWith(align: 0));
    t = _tune(t, 'name', (b) => b.copyWith(align: 0));
    return t.copy(
      extras: [
        _x(LabelExtraKind.brand, 39, 12, 17, 4.5, (b) => b.copyWith(align: 2)),
        _x(LabelExtraKind.cell, 39, 20, 17, 5, (b) => b.copyWith(bold: true, align: 2)),
        _x(LabelExtraKind.date, 39, 34.5, 17, 3.5, (b) => b.copyWith(align: 2)),
      ],
    );
  }),
  LabelPreset('promo', ['Ценник с акцией 58×40', 'Акциялуу баа белгиси 58×40', 'Aksiyali narx yorlig\'i 58×40', 'Promo price tag 58×40', 'Promosyonlu etiket 58×40'], () {
    var t = LabelTemplate.standard().copy(widthMm: 58, heightMm: 40, frame: true);
    t = _lay(t, 'name', 2, 2, 54, 9);
    t = _tune(t, 'name', (b) => b.copyWith(bold: true));
    t = _lay(t, 'price', 2, 16, 36, 12);
    t = _tune(t, 'price', (b) => b.copyWith(align: 0, fontSizePx: 30.0));
    t = _lay(t, 'barcode', 2, 29.5, 54, 9);
    return t.copy(
      extras: [
        _x(LabelExtraKind.oldPrice, 2, 11.5, 28, 4.5, (b) => b.copyWith(align: 0)),
        _x(LabelExtraKind.discount, 40, 14, 16, 8, (b) => b.copyWith(fontSizePx: 18.0)),
      ],
    );
  }),
  LabelPreset('price58x30', ['Только цена 58×30', 'Баасы гана 58×30', 'Faqat narx 58×30', 'Price only 58×30', 'Sadece fiyat 58×30'], () {
    var t = LabelTemplate.standard().copy(widthMm: 58, heightMm: 30);
    t = _lay(t, 'name', 2, 2, 54, 9);
    t = _lay(t, 'price', 2, 12, 54, 14);
    t = _tune(t, 'price', (b) => b.copyWith(fontSizePx: 36.0));
    t = _lay(t, 'barcode', 2, 0, 20, 5, on: false);
    return t.copy(extras: [_x(LabelExtraKind.oldPrice, 2, 26, 54, 3.5)]);
  }),
  LabelPreset('clothes', ['Одежда 40×30 (размер и цвет)', 'Кийим 40×30 (өлчөм жана түс)', 'Kiyim 40×30 (o\'lcham va rang)', 'Clothes 40×30 (size and colour)', 'Giyim 40×30 (beden ve renk)'], () {
    var t = LabelTemplate.standard();
    t = _lay(t, 'name', 2, 1, 36, 5);
    t = _lay(t, 'variant', 2, 6.2, 36, 4.5);
    t = _lay(t, 'barcode', 2, 11, 36, 11);
    return _lay(t, 'price', 2, 23, 36, 6);
  }),
  LabelPreset('tag_simple', ['Ценник простой 40×20', 'Жөнөкөй баа белгиси 40×20', 'Oddiy narx yorlig\'i 40×20', 'Simple price tag 40×20', 'Basit fiyat etiketi 40×20'], () {
    var t = LabelTemplate.standard().copy(widthMm: 40, heightMm: 20);
    t = _tune(t, 'barcode', (b) => b.copyWith(enabled: false));
    t = _lay(t, 'name', 2, 1.2, 36, 7.2);
    return _lay(t, 'price', 2, 9.2, 36, 9.6);
  }),
  LabelPreset('tag_barcode', ['Ценник со штрихкодом 40×30', 'Штрих-кодду баа белгиси 40×30', 'Shtrix-kodli narx yorlig\'i 40×30', 'Price tag with barcode 40×30', 'Barkodlu fiyat etiketi 40×30'], () {
    var t = LabelTemplate.standard();
    t = _lay(t, 'barcode', 2, 0.9, 36, 16.5);
    t = _lay(t, 'name', 2, 18, 36, 5.4);
    return _lay(t, 'price', 2, 24, 36, 5.4);
  }),
  LabelPreset('tag_promo', ['Ценник «Акция» 50×30', '«Акция» баа белгиси 50×30', '«Aksiya» narx yorlig\'i 50×30', '“Promo” price tag 50×30', '«Kampanya» fiyat etiketi 50×30'], () {
    var t = LabelTemplate.standard().copy(widthMm: 50, heightMm: 30);
    t = _tune(t, 'barcode', (b) => b.copyWith(enabled: false));
    t = _lay(t, 'name', 2.5, 1.2, 45, 6);
    t = _lay(t, 'price', 2.5, 15.6, 45, 12.6);
    return t.copy(
      extras: [
        _x(LabelExtraKind.oldPrice, 2.5, 8.4, 27.5, 5.4, (b) => b.copyWith(align: 0)),
        _x(LabelExtraKind.discount, 31, 7.8, 16.5, 6.6),
      ],
    );
  }),
  LabelPreset('tag_detailed', ['Ценник подробный 60×40', 'Толук баа белгиси 60×40', 'Batafsil narx yorlig\'i 60×40', 'Detailed price tag 60×40', 'Ayrıntılı fiyat etiketi 60×40'], () {
    var t = LabelTemplate.standard().copy(widthMm: 60, heightMm: 40);
    t = _lay(t, 'store', 3, 0.4, 54, 4);
    t = _lay(t, 'name', 3, 4.8, 54, 8);
    t = _tune(t, 'name', (b) => b.copyWith(bold: true));
    t = _lay(t, 'barcode', 3, 18.4, 54, 12.8);
    t = _lay(t, 'unit', 3, 32, 21, 7.2);
    t = _tune(t, 'unit', (b) => b.copyWith(align: 0));
    return _lay(t, 'price', 25.2, 31.2, 31.8, 8);
  }),
  LabelPreset('tag_qr', ['Ценник с QR-кодом 40×30', 'QR-коддуу баа белгиси 40×30', 'QR-kodli narx yorlig\'i 40×30', 'Price tag with QR code 40×30', 'QR kodlu fiyat etiketi 40×30'], () {
    var t = LabelTemplate.standard().copy(barcodeFormat: LabelBarcodeFormat.qr, barcodeShowDigits: false);
    t = _lay(t, 'barcode', 2, 1.5, 19.2, 18.6);
    t = _lay(t, 'name', 23.2, 2.4, 14.8, 15);
    t = _tune(t, 'name', (b) => b.copyWith(align: 0));
    return _lay(t, 'price', 2, 21, 36, 7.8);
  }),
  LabelPreset('tag_hardware', ['Ценник «Хозтовары» 58×40', '«Чарба буюмдары» баа белгиси 58×40', '«Xo\'jalik tovarlari» narx yorlig\'i 58×40', '“Hardware” price tag 58×40', '«Hırdavat» fiyat etiketi 58×40'], () {
    var t = LabelTemplate.standard().copy(widthMm: 58, heightMm: 40);
    t = _lay(t, 'name', 2.9, 1.2, 52.2, 8);
    t = _tune(t, 'name', (b) => b.copyWith(bold: true));
    t = _lay(t, 'price', 2.9, 9.6, 52.2, 14);
    return _lay(t, 'barcode', 2.9, 29.6, 52.2, 9.6);
  }),
];
