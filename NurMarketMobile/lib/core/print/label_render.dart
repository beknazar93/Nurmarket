import 'dart:math' as math;
import 'dart:typed_data';
import 'dart:ui' as ui;

import 'package:barcode/barcode.dart';
import 'package:flutter/painting.dart';

import 'label_bitmap.dart';
import 'label_barcode.dart';

/// 2026-12-13 (печать штрихкодов): этикетка КАРТИНКОЙ — как в кассе ПК, где этикетка целиком рисуется растром и уходит принтеру этикеток (TSPL BITMAP).
/// Принтер этикеток своих кириллических шрифтов не имеет (кыргызские ң ө ү — тем более), поэтому название и цена рисуются здесь, шрифтом приложения
/// (Montserrat), а не текстом принтера. Разрешение 203 dpi (8 точек на мм), как у кассы ПК.

/// Точек на миллиметр при 203 dpi.
const labelDotsPerMm = 8.0;

/// Что напечатать на одной этикетке.
class LabelContent {
  final bool name;
  final bool price;
  final bool barcode;
  final bool article;
  const LabelContent({this.name = true, this.price = true, this.barcode = true, this.article = false});

  LabelContent copyWith({bool? name, bool? price, bool? barcode, bool? article}) =>
      LabelContent(name: name ?? this.name, price: price ?? this.price, barcode: barcode ?? this.barcode, article: article ?? this.article);

  /// Хоть что-то напечатается.
  bool get any => name || price || barcode || article;
}

/// Один товар для печати: [copies] этикеток.
class LabelItem {
  final String name;
  final String code;
  final double price;
  final String article;
  final int copies;
  final String currency;

  /// 2026-12-13 (редактор этикеток): данные для элементов шаблона — единица, PLU весового товара, название магазина.
  final String unit;
  final int plu;
  final String store;

  /// 2026-12-16 (как в вебе «Сколько на товар → По остатку»): остаток товара; весовой — 1 этикетка на товар.
  final double stock;
  final bool weight;
  const LabelItem({required this.name, required this.code, this.price = 0, this.article = '', this.copies = 1, this.currency = '', this.unit = '', this.plu = 0, this.store = '', this.stock = 0, this.weight = false});

  LabelItem withCopies(int n) => LabelItem(name: name, code: code, price: price, article: article, copies: n.clamp(1, 99), currency: currency, unit: unit, plu: plu, store: store, stock: stock, weight: weight);

  /// Сколько этикеток «по остатку»: целые штуки остатка (дробный — вверх), не меньше 1 и не больше 99; весовой товар — 1.
  int get stockCopies => weight || stock <= 0 ? 1 : stock.ceil().clamp(1, 99);

  /// Штрихкод можно напечатать.
  bool get hasCode => labelBarcodeKindOf(code) != null;

  /// Тот же товар с тем же видом этикетки — число копий не считается (предпросмотр не перерисовывается при +/−).
  @override
  bool operator ==(Object other) => other is LabelItem && other.name == name && other.code == code && other.price == price && other.article == article && other.currency == currency;

  @override
  int get hashCode => Object.hash(name, code, price, article, currency);
}

/// Размер этикетки и зазор между этикетками на рулоне, мм.
class LabelSpec {
  final double widthMm;
  final double heightMm;
  final double gapMm;
  const LabelSpec(this.widthMm, this.heightMm, {this.gapMm = 2});

  int get widthDots => (widthMm * labelDotsPerMm).round();
  int get heightDots => (heightMm * labelDotsPerMm).round();

  /// Размеры, которые чаще всего стоят в магазинах (как в окне «Печать штрихкодов» кассы).
  static const presets = [LabelSpec(58, 40), LabelSpec(43, 25), LabelSpec(40, 30), LabelSpec(30, 20)];

  String get text => '${_n(widthMm)}×${_n(heightMm)}';
  static String _n(double v) => v == v.roundToDouble() ? '${v.toInt()}' : '$v';

  @override
  bool operator ==(Object other) => other is LabelSpec && other.widthMm == widthMm && other.heightMm == heightMm && other.gapMm == gapMm;

  @override
  int get hashCode => Object.hash(widthMm, heightMm, gapMm);
}

/// Сколько модулей (самых узких полос) в штрихкоде вместе с полями; null — кодировать нельзя.
int? barcodeModuleCount(Barcode bc, String text) {
  try {
    final bars = bc.make(text, width: 1000, height: 10).whereType<BarcodeBar>().toList();
    if (bars.isEmpty) return null;
    final minW = bars.map((b) => b.width).where((w) => w > 0).fold<double>(double.infinity, math.min);
    if (!minW.isFinite || minW <= 0) return null;
    return (1000 / minW).round();
  } on BarcodeException {
    return null;
  }
}

/// Раскладка этикетки в точках: что где стоит. Чистая функция — проверяется тестом на налезание.
class LabelLayout {
  final Rect? name;
  final Rect? article;
  final Rect? bars;
  final Rect? digits;
  final Rect? price;
  final double nameFont;
  final double articleFont;
  final double digitsFont;
  final double priceFont;
  const LabelLayout({this.name, this.article, this.bars, this.digits, this.price, this.nameFont = 0, this.articleFont = 0, this.digitsFont = 0, this.priceFont = 0});

  Iterable<Rect> get rects => [?name, ?article, ?bars, ?digits, ?price];
}

/// Расставить блоки по высоте этикетки сверху вниз: название, артикул, штрихкод с цифрами, цена. Шрифты уменьшаются, пока всё не влезет;
/// штрихкод берёт всю остальную высоту (не меньше 22 точек — иначе блоки сжимаются сильнее).
LabelLayout layoutLabel(LabelSpec spec, LabelContent c, {required bool hasBarcode, int nameLines = 2}) {
  final w = spec.widthDots.toDouble();
  final h = spec.heightDots.toDouble();
  final pad = math.max(4.0, h * 0.04);
  final inner = w - 2 * pad;
  final showBars = c.barcode && hasBarcode;
  final needed = [c.name, c.article, showBars, c.price].where((x) => x).length;
  if (needed == 0) return const LabelLayout();
  const gap = 3.0;

  double fontScale = 1;
  for (var i = 0; i < 12; i++) {
    final nf = math.max(11.0, (h * 0.105).clamp(14, 30) * fontScale);
    final af = math.max(10.0, nf * 0.78);
    final df = math.max(10.0, (h * 0.075).clamp(11, 20) * fontScale);
    final pf = math.max(14.0, (h * 0.17).clamp(20, 56) * fontScale);
    final nameH = c.name ? nf * 1.2 * nameLines : 0.0;
    final artH = c.article ? af * 1.25 : 0.0;
    final digH = showBars ? df * 1.25 : 0.0;
    final priceH = c.price ? pf * 1.25 : 0.0;
    final gaps = (needed - 1) * gap;
    final barsH = showBars ? (h - 2 * pad - nameH - artH - digH - priceH - gaps) : 0.0;
    if (!showBars || barsH >= 22 || fontScale < 0.4 || i == 11) {
      var y = pad;
      Rect take(double hh) {
        final r = Rect.fromLTWH(pad, y, inner, hh);
        y += hh + gap;
        return r;
      }

      final name = c.name ? take(nameH) : null;
      final art = c.article ? take(artH) : null;
      Rect? bars;
      Rect? digits;
      if (showBars) {
        final bh = math.max(8.0, barsH);
        bars = take(bh);
        digits = take(digH);
      }
      final price = c.price ? take(priceH) : null;
      return LabelLayout(name: name, article: art, bars: bars, digits: digits, price: price, nameFont: nf, articleFont: af, digitsFont: df, priceFont: pf);
    }
    fontScale *= 0.88;
  }
  return const LabelLayout();
}

String _priceText(LabelItem it) {
  final v = it.price;
  final s = v == v.roundToDouble() ? v.toInt().toString() : v.toStringAsFixed(2).replaceAll('.', ',');
  return it.currency.isEmpty ? s : '$s ${it.currency}';
}

TextPainter _tp(String text, double size, {FontWeight weight = FontWeight.w600, int maxLines = 1, required double width, TextAlign align = TextAlign.center, double? letterSpacing}) {
  final p = TextPainter(
    text: TextSpan(
      text: text,
      style: TextStyle(fontFamily: 'Montserrat', fontSize: size, fontWeight: weight, color: const Color(0xFF000000), height: 1.05, letterSpacing: letterSpacing),
    ),
    textDirection: TextDirection.ltr,
    textAlign: align,
    maxLines: maxLines,
    ellipsis: '…',
    textScaler: TextScaler.noScaling,
  )..layout(minWidth: width, maxWidth: width);
  return p;
}

/// Нарисовать этикетку [item] и вернуть чёрно-белую картинку размером [spec] (бит 1 — чёрная точка, как у [MonoBitmap]).
/// Блоки, которых нет ([content]) или для которых нет кода, не рисуются; штрихкод — EAN-13/EAN-8 или Code128 по [labelBarcodeKindOf], полосы кратны целому числу точек.
Future<MonoBitmap> renderLabelBitmap(LabelItem item, LabelSpec spec, LabelContent content) async {
  final w = spec.widthDots;
  final h = spec.heightDots;
  final code = item.code.trim();
  final kind = labelBarcodeKindOf(code);
  final lay = layoutLabel(spec, content, hasBarcode: kind != null);

  final rec = ui.PictureRecorder();
  final canvas = ui.Canvas(rec, Rect.fromLTWH(0, 0, w.toDouble(), h.toDouble()));
  canvas.drawRect(Rect.fromLTWH(0, 0, w.toDouble(), h.toDouble()), ui.Paint()..color = const Color(0xFFFFFFFF));

  void paintText(TextPainter p, Rect r, {bool middle = false}) {
    final dy = middle ? math.max(0.0, (r.height - p.height) / 2) : 0.0;
    p.paint(canvas, Offset(r.left, r.top + dy));
  }

  if (lay.name != null) paintText(_tp(item.name, lay.nameFont, weight: FontWeight.w700, maxLines: 2, width: lay.name!.width), lay.name!);
  if (lay.article != null && item.article.trim().isNotEmpty) paintText(_tp(item.article.trim(), lay.articleFont, width: lay.article!.width), lay.article!);
  if (lay.bars != null && kind != null) {
    final bc = switch (kind) {
      LabelBarcodeKind.ean13 => Barcode.ean13(),
      LabelBarcodeKind.ean8 => Barcode.ean8(),
      LabelBarcodeKind.code128 => Barcode.code128(),
    };
    final r = lay.bars!;
    final modules = barcodeModuleCount(bc, code) ?? 0;
    if (modules > 0) {
      final dots = math.max(1, (r.width / modules).floor()); // точек на узкую полосу
      final total = (modules * dots).toDouble();
      final x0 = r.left + ((r.width - total) / 2).floorToDouble();
      final paint = ui.Paint()
        ..color = const Color(0xFF000000)
        ..isAntiAlias = false;
      for (final e in bc.make(code, width: total, height: r.height)) {
        if (e is! BarcodeBar || !e.black) continue;
        canvas.drawRect(Rect.fromLTRB(x0 + e.left.roundToDouble(), r.top, x0 + (e.left + e.width).roundToDouble(), r.top + r.height), paint);
      }
    }
    if (lay.digits != null) paintText(_tp(code, lay.digitsFont, weight: FontWeight.w500, width: lay.digits!.width, letterSpacing: 1), lay.digits!);
  }
  if (lay.price != null && item.price > 0) paintText(_tp(_priceText(item), lay.priceFont, weight: FontWeight.w800, width: lay.price!.width), lay.price!, middle: true);

  final img = await rec.endRecording().toImage(w, h);
  final data = await img.toByteData(format: ui.ImageByteFormat.rawRgba);
  img.dispose();
  if (data == null) return MonoBitmap(w, h, Uint8List((w + 7) ~/ 8 * h));
  return _toMono(data.buffer.asUint8List(), w, h);
}

/// RGBA → чёрно-белая: тёмнее 50 % яркости — чёрная точка.
/// 2026-12-13: общий разбор RGBA → чёрно-белая картинка (этикетка по шаблону рисуется тем же порогом).
MonoBitmap monoFromRgba(Uint8List rgba, int w, int h) => _toMono(rgba, w, h);

MonoBitmap _toMono(Uint8List rgba, int w, int h) {
  final rowBytes = (w + 7) ~/ 8;
  final out = Uint8List(rowBytes * h);
  for (var y = 0; y < h; y++) {
    for (var x = 0; x < w; x++) {
      final i = (y * w + x) * 4;
      // яркость по весам глаза; прозрачное считается белым
      final a = rgba[i + 3];
      final lum = (rgba[i] * 299 + rgba[i + 1] * 587 + rgba[i + 2] * 114) / 1000;
      final dark = a > 127 && lum < 128;
      if (dark) out[y * rowBytes + (x >> 3)] |= 0x80 >> (x & 7);
    }
  }
  return MonoBitmap(w, h, out);
}

/// Чёрно-белая картинка → RGBA для показа на экране (предпросмотр): чёрные точки — чёрные, остальное — белое.
Uint8List monoToRgba(MonoBitmap m) {
  final out = Uint8List(m.width * m.height * 4);
  for (var y = 0; y < m.height; y++) {
    for (var x = 0; x < m.width; x++) {
      final v = m.isBlack(x, y) ? 0 : 255;
      final i = (y * m.width + x) * 4;
      out[i] = v;
      out[i + 1] = v;
      out[i + 2] = v;
      out[i + 3] = 255;
    }
  }
  return out;
}
