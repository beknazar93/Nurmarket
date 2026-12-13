/// 2026-12-13 (редактор этикеток как на ПК): раскладка этикетки по шаблону «сценой» из простых фигур — порт BarcodeLabelService.BuildLabelScene кассы ПК (то, чем касса
/// рисует предпросмотр на Android/Linux): целый модуль штрихкода, цифры под кодом, автоподбор шрифта, рамка, свои элементы. Координаты — точки принтера
/// ([labelDotsPerMm] на мм, как у картинки этикетки телефона). Одна сцена рисуется и на экране редактора, и в картинку для принтера (label_paint.dart) —
/// предпросмотр и бумага совпадают. Модуль без Flutter — проверяется юнит-тестами (test/label_scene_1213_test.dart).
library;

import 'dart:math' as math;

import 'package:barcode/barcode.dart';

import 'label_template.dart';

/// Точек на миллиметр (203 dpi).
const double sceneDotsPerMm = 8.0;

double mmToDots(double mm) => mm * sceneDotsPerMm;

// ───────────────────────────── данные товара ─────────────────────────────

/// Что подставляется в этикетку: товар и данные для своих элементов.
class LabelData {
  final String name;
  final String code;

  /// Цена одной строкой с валютой, как «285 сом»; пусто — цены нет.
  final String priceText;
  final String sku;
  final String unit;
  final String store;
  final String variant;
  final String brand;
  final String oldPriceText;
  final double discountPercent;
  final String cell;

  /// Адрес витрины магазина для «QR витрины»; null — витрины нет (элемент не рисуется).
  final String? shopUrl;

  /// PLU весового товара; 0 — нет.
  final int plu;

  /// «PLU» или «ПЛУ» — по языку приложения.
  final String pluWord;

  /// Подпись под «QR витрины».
  final String shopWord;

  const LabelData({
    this.name = '',
    this.code = '',
    this.priceText = '',
    this.sku = '',
    this.unit = '',
    this.store = '',
    this.variant = '',
    this.brand = '',
    this.oldPriceText = '',
    this.discountPercent = 0,
    this.cell = '',
    this.shopUrl,
    this.plu = 0,
    this.pluWord = 'PLU',
    this.shopWord = 'Заказать онлайн',
  });

  /// Образец для редактора, пока товар не выбран (как LabelExtras.Sample кассы).
  static const sample = LabelData(
    name: 'Капсула First Fresh 1шт*18',
    code: '4604049095476',
    priceText: '285 сом',
    sku: 'FF-018',
    unit: 'шт',
    store: 'Мой магазин',
    variant: '44, красный',
    brand: 'Nur',
    oldPriceText: '350 сом',
    discountPercent: 18,
    cell: 'A-12',
    shopUrl: 'https://market.nurcrm.kg/catalog/my-shop',
    plu: 12,
  );
}

// ───────────────────────────── сцена ─────────────────────────────

sealed class SceneItem {}

class SceneRect extends SceneItem {
  final double x, y, w, h;
  final int argb;
  SceneRect(this.x, this.y, this.w, this.h, this.argb);
}

class SceneFrame extends SceneItem {
  final double x, y, w, h, stroke, radius;
  final int argb;
  final bool dashed;
  SceneFrame(this.x, this.y, this.w, this.h, this.stroke, this.radius, this.argb, this.dashed);
}

/// Штрихи или модули QR: [cells] — строки модулей; у линейного кода одна строка, растянутая на [heightPx].
class SceneBars extends SceneItem {
  final int x, y, module, heightPx;
  final List<List<bool>> cells;
  SceneBars(this.x, this.y, this.module, this.heightPx, this.cells);
}

/// Текст в рамке. [sizePt] > 0 — ручной размер (перенос по ширине, обрезка по рамке); 0 — автоподбор от [maxAutoPt] вниз до 6 в одну строку.
class SceneText extends SceneItem {
  final double x, y, w, h;
  final String text, family;
  final bool bold, italic, strike;
  final double sizePt, maxAutoPt, maxH;
  final int align, rotation;
  SceneText(this.x, this.y, this.w, this.h, this.text, this.family, this.bold, this.italic, this.strike, this.sizePt, this.maxAutoPt, this.align, this.rotation, this.maxH);
}

/// Логотип: картинка из файла в рамке (чёрно-белая сетка точек строится при рисовании).
class SceneLogo extends SceneItem {
  final double x, y, w, h;
  final String path;
  SceneLogo(this.x, this.y, this.w, this.h, this.path);
}

class LabelScene {
  final int widthPx;
  final int heightPx;
  final List<SceneItem> items;

  /// Предупреждения о штрихкоде (код не напечатан, напечатан Code 128 и т. п.).
  final List<LabelWarning> warnings;
  LabelScene(this.widthPx, this.heightPx, this.items, this.warnings);
}

/// Что не так с этикеткой — экран переводит на язык пользователя.
enum LabelWarningKind {
  /// В коде есть символы, которых не бывает в линейном штрихкоде — штрихкод не напечатан.
  codeNotAscii,

  /// EAN-13 с ведущим нулём сканеры читают как 12 цифр — напечатан Code 128.
  codeLeadingZero,

  /// Код не EAN-13, а выбран EAN-13 — напечатан Code 128.
  codeNotEan13,

  /// Неверная контрольная цифра EAN — напечатан Code 128.
  codeBadCheck,

  /// Штрихкод не помещается в свой блок с полями — не напечатан или меньше читаемого (блок надо расширить).
  barcodeTooSmall,

  /// Штрихкод помещается, но полосы тоньше 2 точек — сканер может не прочитать.
  barcodeThin,

  /// QR не помещается в блок.
  qrTooSmall,
}

class LabelWarning {
  final LabelWarningKind kind;
  final String code;
  const LabelWarning(this.kind, [this.code = '']);
}

// ───────────────────────────── штрихкод ─────────────────────────────

enum PlanKind { ean13, upcA, ean8, code128, qr, none }

/// Как будет напечатан код: вид, содержимое, предупреждение.
class BarcodePlan {
  final PlanKind kind;
  final String content;
  final LabelWarningKind? warning;
  const BarcodePlan(this.kind, this.content, [this.warning]);
}

bool _gtinOk(String digits) {
  var sum = 0;
  for (var i = digits.length - 2, wgt = 3; i >= 0; i--, wgt = 4 - wgt) {
    sum += (digits.codeUnitAt(i) - 0x30) * wgt;
  }
  return (10 - sum % 10) % 10 == digits.codeUnitAt(digits.length - 1) - 0x30;
}

/// Как PlanBarcode кассы: сканер должен прочитать РОВНО тот код, что записан у товара; что нельзя честно закодировать в EAN/UPC, печатается Code 128 (с предупреждением).
BarcodePlan planBarcode(String? raw, LabelBarcodeFormat requested) {
  final code = (raw ?? '').trim();
  if (requested == LabelBarcodeFormat.qr) return BarcodePlan(PlanKind.qr, code);
  final digits = code.isNotEmpty && code.codeUnits.every((c) => c >= 0x30 && c <= 0x39);
  if (requested != LabelBarcodeFormat.code128 && digits) {
    if (code.length == 13 && code[0] != '0' && _gtinOk(code)) return BarcodePlan(PlanKind.ean13, code);
    if (code.length == 12 && _gtinOk(code)) return BarcodePlan(PlanKind.upcA, code);
    if (requested == LabelBarcodeFormat.auto && code.length == 8 && _gtinOk(code)) return BarcodePlan(PlanKind.ean8, code);
  }
  if (!code.codeUnits.every((c) => c >= 0x20 && c <= 0x7E)) return BarcodePlan(PlanKind.none, code, LabelWarningKind.codeNotAscii);
  LabelWarningKind? w;
  if (requested != LabelBarcodeFormat.code128 && digits && code.length == 13 && code[0] == '0' && _gtinOk(code)) {
    w = LabelWarningKind.codeLeadingZero;
  } else if (requested == LabelBarcodeFormat.ean13) {
    w = LabelWarningKind.codeNotEan13;
  } else if (requested == LabelBarcodeFormat.auto && digits && (code.length == 13 || code.length == 8)) {
    w = LabelWarningKind.codeBadCheck;
  }
  return BarcodePlan(PlanKind.code128, code, w);
}

Barcode _bc(PlanKind k) => switch (k) {
  PlanKind.ean13 => Barcode.ean13(),
  PlanKind.upcA => Barcode.upcA(),
  PlanKind.ean8 => Barcode.ean8(),
  PlanKind.qr => Barcode.qrCode(),
  _ => Barcode.code128(),
};

/// Модули кода: у линейного — одна строка (без белых полей по краям), у QR — квадрат. null — закодировать нельзя (печать не падает из-за штрихкода).
List<List<bool>>? encodeModules(BarcodePlan plan) {
  if (plan.kind == PlanKind.none || plan.content.isEmpty) return null;
  try {
    final qr = plan.kind == PlanKind.qr;
    final bars = _bc(plan.kind).make(plan.content, width: 1000, height: qr ? 1000 : 10).whereType<BarcodeBar>().toList();
    if (bars.isEmpty) return null;
    if (qr) {
      final minH = bars.map((b) => b.height).where((h) => h > 0).fold<double>(double.infinity, math.min);
      final minW = bars.map((b) => b.width).where((w) => w > 0).fold<double>(double.infinity, math.min);
      if (!minH.isFinite || !minW.isFinite) return null;
      final n = (1000 / minH).round();
      final pw = 1000 / n;
      final rows = List.generate(n, (_) => List<bool>.filled(n, false));
      for (final b in bars.where((b) => b.black)) {
        final y = (b.top / minH).round();
        final x0 = (b.left / pw).round();
        final x1 = ((b.left + b.width) / pw).round();
        if (y < 0 || y >= n) continue;
        for (var x = x0; x < x1 && x < n; x++) {
          if (x >= 0) rows[y][x] = true;
        }
      }
      return rows;
    }
    final minW = bars.map((b) => b.width).where((w) => w > 0).fold<double>(double.infinity, math.min);
    if (!minW.isFinite) return null;
    final n = (1000 / minW).round();
    final all = List<bool>.filled(n, false);
    for (final b in bars.where((b) => b.black)) {
      final x0 = (b.left / minW).round();
      final x1 = ((b.left + b.width) / minW).round();
      for (var x = x0; x < x1 && x < n; x++) {
        if (x >= 0) all[x] = true;
      }
    }
    final first = all.indexOf(true);
    final last = all.lastIndexOf(true);
    if (first < 0) return null;
    return [all.sublist(first, last + 1)];
  } catch (_) {
    return null;
  }
}

/// Сколько точек на модуль: целое, наибольшее при полях [quiet] модулей с каждой стороны внутри блока; не помещается даже по 1 точке — 1, если с полями влезает в этикетку; иначе 0.
int fitLinearModule(int modules, int quiet, double boxW, double labelW) {
  final q = math.max(quiet, 0);
  final m = (boxW / (modules + 2 * q)).floor();
  if (m >= 1) return m;
  return modules + 2 * q + 2 <= labelW ? 1 : 0;
}

int placeLinear(double centeredX0, int widthPx, int module, int quiet, double left, double right) {
  final x0 = centeredX0.round();
  final q = math.max(quiet, 0) * module;
  var min = left.ceil() + math.max(q, 1);
  var max = right.floor() - math.max(q, 1) - widthPx;
  if (max < min) {
    min = left.ceil() + 1;
    max = math.max(min, right.toInt() - 1 - widthPx);
  }
  return x0.clamp(min, max).toInt();
}

/// Высота и кегль строки цифр под штрихкодом.
(double, double) digitsBand(LabelTemplate t, double blockH) {
  if (!t.barcodeShowDigits) return (0, 0);
  if (t.barcodeDigitsFontPx > 0) {
    final font = math.min(t.barcodeDigitsFontPx, 200.0);
    return (math.min(font * 1.6, blockH * 0.5), font);
  }
  final auto = math.min(blockH * 0.22, 16.0);
  return (auto, (auto * 0.72).clamp(6.0, 14.0));
}

// ───────────────────────────── свои элементы и тексты ─────────────────────────────

bool isEmptySku(String? sku) {
  final s = sku?.trim();
  return s == null || s.isEmpty || s.split('').every((c) => c == '0') || s == '-' || s == '—' || s == '–' || s.toLowerCase() == 'null';
}

final _skuPlaceholder = RegExp(r'\{\s*(артикул|sku|article|artikul)\s*\}', caseSensitive: false);
final _skuCaption = RegExp(r'^\s*(артикул|арт\.?|article|art\.?|sku|artikul|stok\s+kodu)\s*[:№#.\-–—]?\s*(?<v>.*?)\s*$', caseSensitive: false);

/// Свой текст с артикулом: «{артикул}» заменяется, подпись «Артикул:» без значения или со значением-заглушкой у товара без артикула не печатается (null).
String? applySku(String? text, String? sku) {
  if (text == null || text.trim().isEmpty) return text;
  final has = !isEmptySku(sku);
  if (_skuPlaceholder.hasMatch(text)) return has ? text.replaceAll(_skuPlaceholder, sku!.trim()) : null;
  final m = _skuCaption.firstMatch(text);
  if (m == null) return text;
  final v = m.namedGroup('v') ?? '';
  if (v.isEmpty) return has ? text : null;
  if (isEmptySku(v)) return has ? text.substring(0, text.trimRight().length - v.length) + sku!.trim() : null;
  return text;
}

String? printableSku(String? sku, LabelTemplate t) {
  if (t.skuCustomText != null && t.skuCustomText!.trim().isNotEmpty) return applySku(t.skuCustomText, sku);
  return isEmptySku(sku) ? null : sku!.trim();
}

/// Цена: число из строки («285 сом»), без копеек (если так задано) и с валютой шаблона.
String formatPriceText(String priceText, LabelTemplate t) {
  final m = RegExp(r'^[\d\s.,]+').firstMatch(priceText);
  if (m == null) return priceText;
  var numeric = m.group(0)!.trim();
  if (t.priceHideDecimals) numeric = numeric.replaceFirst(RegExp(r'[.,]0+$'), '');
  final cur = t.priceCurrencyText.trim().isEmpty ? '' : ' ${t.priceCurrencyText}';
  return numeric + cur;
}

/// Дата по формату .NET (дд.ММ.гггг по умолчанию): гггг/yyyy, yy, MM, dd, HH, mm, M, d, H — остальное как есть.
String formatLabelDate(DateTime d, String? fmt) {
  final f = (fmt == null || fmt.trim().isEmpty) ? 'dd.MM.yyyy' : fmt;
  String two(int v) => v.toString().padLeft(2, '0');
  final out = StringBuffer();
  var i = 0;
  while (i < f.length) {
    int run(String c) {
      var n = 0;
      while (i + n < f.length && f[i + n] == c) {
        n++;
      }
      return n;
    }

    final c = f[i];
    if (c == 'y' || c == 'M' || c == 'd' || c == 'H' || c == 'm') {
      final n = run(c);
      out.write(switch (c) {
        'y' => n >= 4 ? d.year.toString().padLeft(4, '0') : two(d.year % 100),
        'M' => n >= 2 ? two(d.month) : '${d.month}',
        'd' => n >= 2 ? two(d.day) : '${d.day}',
        'H' => n >= 2 ? two(d.hour) : '${d.hour}',
        _ => n >= 2 ? two(d.minute) : '${d.minute}',
      });
      i += n;
    } else {
      out.write(c);
      i++;
    }
  }
  return out.toString();
}

String? _extraText(LabelExtra e, LabelData d, LabelTemplate t, DateTime now) {
  switch (e.kind) {
    case LabelExtraKind.freeText:
      return applySku(e.text, d.sku);
    case LabelExtraKind.oldPrice:
      return d.oldPriceText.trim().isEmpty ? null : formatPriceText(d.oldPriceText, t);
    case LabelExtraKind.discount:
      return d.discountPercent > 0 && d.discountPercent <= 100 ? '−${_num(d.discountPercent)}%' : null;
    case LabelExtraKind.brand:
      return d.brand.trim().isEmpty ? null : d.brand;
    case LabelExtraKind.cell:
      return d.cell.trim().isEmpty ? null : d.cell;
    case LabelExtraKind.plu:
      return d.plu > 0 ? '${d.pluWord} ${d.plu}' : null;
    case LabelExtraKind.date:
      return formatLabelDate(now, e.text);
    default:
      return null;
  }
}

String _num(double v) => v == v.roundToDouble() ? '${v.toInt()}' : v.toStringAsFixed(2).replaceFirst(RegExp(r'0+$'), '');

bool _extraBold(LabelExtra e) => e.box.bold ?? (e.kind == LabelExtraKind.discount || e.kind == LabelExtraKind.plu);

// ───────────────────────────── полоса PLU ─────────────────────────────

double pluBandHeightMm(double labelH) => math.min((labelH * 0.24).clamp(5.0, 14.0), labelH * 0.4);

/// Этикетка с крупной полосой «ПЛУ» внизу (PluLabels.WithBand кассы): остальное сжимается по высоте.
LabelTemplate withPluBand(LabelTemplate t, LabelData d) {
  if (!t.pluBand || d.plu <= 0 || t.extras.any((e) => e.box.enabled && e.kind == LabelExtraKind.plu)) return t;
  final inset = t.frame ? LabelMath.frameInset(t) + LabelMath.frameThickness(t) + 0.5 : 0.0;
  var band = pluBandHeightMm(t.heightMm);
  if (t.pluBandFontPx > 0) band = math.min(math.max(band, t.pluBandFontPx * 0.2), t.heightMm * 0.45);
  final scale = ((t.heightMm - band - inset) / t.heightMm).clamp(0.4, 1.0);
  LabelBox squeeze(LabelBox b) {
    final font = b.fontSizePx ?? t.fontSizePx;
    return b.copyWith(fontSizePx: font > 0 ? font * scale : b.fontSizePx, y: b.y * scale, h: b.h * scale);
  }

  final side = math.max(inset, 1.0);
  return t.copy(
    boxes: {for (final k in labelBuiltInKeys) k: squeeze(t.box(k))},
    extras: [
      for (final e in t.extras) e.copyWith(box: squeeze(e.box)),
      LabelExtra(
        id: 'plu-band',
        kind: LabelExtraKind.plu,
        box: LabelBox(x: side, y: t.heightMm - band - inset, w: math.max(t.widthMm - 2 * side, 4), h: band, bold: true, fontSizePx: t.pluBandFontPx),
      ),
    ],
  );
}

// ───────────────────────────── построение сцены ─────────────────────────────

typedef LabelRect = ({double x, double y, double w, double h});

/// Часть блока внутри этикетки: блок, сдвинутый за край, обрезается по краю.
LabelRect clampToLabel(double x, double y, double w, double h, double labelW, double labelH) {
  final l = math.max(x, 0.0);
  final t = math.max(y, 0.0);
  final r = math.min(x + w, labelW);
  final b = math.min(y + h, labelH);
  return (x: l, y: t, w: math.max(r - l, 0.0), h: math.max(b - t, 0.0));
}

/// Сцена этикетки по шаблону [template] для товара [d]. [now] — дата для «Даты» (в тестах задаётся).
LabelScene buildLabelScene(LabelData d, LabelTemplate template, {DateTime? now}) {
  final t = withPluBand(template, d);
  var name = d.name;
  final variantBox = t.box('variant');
  if (d.variant.trim().isNotEmpty && !variantBox.enabled) name = '$name — ${d.variant.trim()}';
  final widthPx = math.max((t.widthMm * sceneDotsPerMm).floor(), 10);
  final heightPx = math.max((t.heightMm * sceneDotsPerMm).floor(), 10);
  final items = <SceneItem>[];
  final warnings = <LabelWarning>[];
  final labelW = mmToDots(t.widthMm);
  final labelH = mmToDots(t.heightMm);

  // штрихкод
  final bb = t.box('barcode');
  final rect = clampToLabel(mmToDots(bb.x), mmToDots(bb.y), mmToDots(bb.w), mmToDots(bb.h), labelW, labelH);
  if (bb.enabled && rect.w >= 4 && rect.h >= 4 && d.code.trim().isNotEmpty) {
    final plan = planBarcode(d.code, t.barcodeFormat);
    if (plan.warning != null) warnings.add(LabelWarning(plan.warning!, plan.content));
    if (t.barcodeFormat == LabelBarcodeFormat.qr) {
      _addQr(items, warnings, rect.x, rect.y, rect.w, rect.h, plan, t.barcodeMargin);
    } else {
      final (dh, df) = digitsBand(t, rect.h);
      _addLinear(items, warnings, rect.x, rect.y, rect.w, rect.h, labelW, plan, t.barcodeMargin, dh, df, t.barcodeModuleDots);
    }
  }

  _addText(items, t.box('name'), name, false, t);
  if (d.priceText.trim().isNotEmpty) _addText(items, t.box('price'), formatPriceText(d.priceText, t), true, t);
  final sku = printableSku(d.sku, t);
  if (sku != null && sku.trim().isNotEmpty) _addText(items, t.box('sku'), sku, false, t);
  if (d.unit.trim().isNotEmpty) _addText(items, t.box('unit'), d.unit, false, t);
  if (d.store.trim().isNotEmpty) _addText(items, t.box('store'), d.store, false, t);
  if (d.variant.trim().isNotEmpty && variantBox.enabled) _addText(items, variantBox, d.variant.trim(), true, t);

  // свои элементы
  final when = now ?? DateTime.now();
  for (final e in t.extras) {
    if (!e.box.enabled) continue;
    final b = e.box;
    final r = (x: mmToDots(b.x), y: mmToDots(b.y), w: mmToDots(b.w), h: mmToDots(b.h));
    switch (e.kind) {
      case LabelExtraKind.line:
        items.add(SceneRect(r.x, r.y, math.max(r.w, 1), math.max(r.h, 1), 0xFF000000));
      case LabelExtraKind.shopQr:
        final url = d.shopUrl;
        if (url == null || url.isEmpty) break;
        // QR и (если блок достаточно высокий) подпись под ним
        if (b.h < 8 || b.w < 7) {
          _addQr(items, warnings, r.x, r.y, r.w, r.h, BarcodePlan(PlanKind.qr, url), 1);
        } else {
          final cap = (b.h * 0.2).clamp(1.5, 2.2);
          _addQr(items, warnings, r.x, r.y, r.w, mmToDots(b.h - cap), BarcodePlan(PlanKind.qr, url), 1);
          _addText(items, LabelBox(x: b.x, y: b.y + b.h - cap, w: b.w, h: cap, fontFamily: b.fontFamily, fontSizePx: 0, align: 1), d.shopWord, false, t);
        }
      case LabelExtraKind.logo:
        final p = e.imagePath;
        if (p != null && p.trim().isNotEmpty) items.add(SceneLogo(r.x, r.y, r.w, r.h, p));
      default:
        final text = _extraText(e, d, t, when);
        if (text != null && text.trim().isNotEmpty) _addText(items, b, text, _extraBold(e), t, strike: e.kind == LabelExtraKind.oldPrice);
    }
  }

  if (t.frame) _addFrame(items, t, widthPx.toDouble(), heightPx.toDouble());
  return LabelScene(widthPx, heightPx, items, warnings);
}

void _addText(List<SceneItem> items, LabelBox box, String text, bool defBold, LabelTemplate t, {bool strike = false}) {
  final labelW = mmToDots(t.widthMm);
  final labelH = mmToDots(t.heightMm);
  final r = clampToLabel(mmToDots(box.x), mmToDots(box.y), mmToDots(box.w), mmToDots(box.h), labelW, labelH);
  if (!box.enabled || r.w < 4 || r.h < 4 || text.trim().isEmpty) return;
  final size = box.fontSizePx ?? t.fontSizePx;
  final rot = ((box.rotation % 360) + 360) % 360;
  final turned = rot == 90 || rot == 270;
  final x = turned ? r.x + r.w / 2 - r.h / 2 : r.x;
  final y = turned ? r.y + r.h / 2 - r.w / 2 : r.y;
  final w = turned ? r.h : r.w;
  final h = turned ? r.w : r.h;
  final family = (box.fontFamily ?? '').trim().isEmpty ? (t.fontFamily.trim().isEmpty ? 'Arial' : t.fontFamily) : box.fontFamily!;
  items.add(
    SceneText(x, y, w, h, text, family, box.bold ?? defBold, box.italic == true, strike, size > 0 ? math.max(size, 1.0) : 0, (h * 0.72).clamp(6.0, 40.0), box.align ?? 1, rot, rot == 0 ? labelH - y : h),
  );
}

void _addLinear(List<SceneItem> items, List<LabelWarning> warnings, double rx, double ry, double rw, double rh, double labelW, BarcodePlan plan, int quiet, double digitsH, double digitsFont, int maxModuleDots) {
  if (plan.content.isEmpty) return;
  final barsH = digitsH > 0 ? math.max(rh - digitsH - 2, 8.0) : rh;
  final matrix = encodeModules(plan);
  if (matrix == null) {
    if (plan.kind != PlanKind.none) warnings.add(const LabelWarning(LabelWarningKind.barcodeTooSmall));
    return;
  }
  final n = matrix[0].length;
  var m = fitLinearModule(n, quiet, rw, labelW);
  if (m > 0 && maxModuleDots > 0) m = math.max(1, math.min(m, maxModuleDots));
  if (m <= 0) {
    warnings.add(LabelWarning(LabelWarningKind.barcodeTooSmall, plan.content));
    return;
  }
  if (m < 2) warnings.add(LabelWarning(LabelWarningKind.barcodeThin, plan.content));
  final widthPx = n * m;
  final x0 = placeLinear(rx + (rw - widthPx) / 2, widthPx, m, quiet, 0, labelW);
  items.add(SceneBars(x0, ry.round(), m, math.max(barsH.round(), 1), matrix));
  if (digitsH > 0) {
    items.add(SceneText(rx, ry + barsH + 1, rw, math.max(rh - barsH - 1, 1), plan.content, 'Consolas', false, false, false, digitsFont, 0, 1, 0, 0));
  }
}

void _addQr(List<SceneItem> items, List<LabelWarning> warnings, double rx, double ry, double rw, double rh, BarcodePlan plan, int quiet) {
  final matrix = encodeModules(BarcodePlan(PlanKind.qr, plan.content));
  if (matrix == null) return;
  final n = matrix.length;
  final cells = n + 2 * math.max(quiet, 0);
  final side = math.min(rw, rh);
  final m = (side / cells).floor();
  if (m < 1 || side < cells) {
    warnings.add(LabelWarning(LabelWarningKind.qrTooSmall, plan.content));
    return;
  }
  final size = n * m;
  items.add(SceneBars((rx + (rw - size) / 2).round(), (ry + (rh - size) / 2).round(), m, size, matrix));
}

void _addFrame(List<SceneItem> items, LabelTemplate t, double w, double h) {
  final stroke = math.max(1.0, (LabelMath.frameThickness(t) * sceneDotsPerMm).roundToDouble());
  final inset = LabelMath.frameInset(t) * sceneDotsPerMm;
  final argb = t.frameGray ? 0xFF808080 : 0xFF000000;
  final radius = LabelMath.frameRadius(t);
  if (radius <= 0.001 && !t.frameDashed) {
    final iw = math.max(w - 2 * inset, stroke);
    final ih = math.max(h - 2 * inset, stroke);
    items
      ..add(SceneRect(inset, inset, iw, stroke, argb))
      ..add(SceneRect(inset, inset + ih - stroke, iw, stroke, argb))
      ..add(SceneRect(inset, inset, stroke, ih, argb))
      ..add(SceneRect(inset + iw - stroke, inset, stroke, ih, argb));
    return;
  }
  final off = inset + stroke / 2;
  final cw = math.max(w - 2 * off, 1.0);
  final ch = math.max(h - 2 * off, 1.0);
  items.add(SceneFrame(off, off, cw, ch, stroke, math.min(radius * sceneDotsPerMm, math.min(cw, ch) / 2), argb, t.frameDashed));
}
