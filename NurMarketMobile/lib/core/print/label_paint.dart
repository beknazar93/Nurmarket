import 'dart:io';
import 'dart:math' as math;
import 'dart:typed_data';
import 'dart:ui' as ui;

import 'package:flutter/painting.dart';
import 'package:flutter/rendering.dart' show CustomPainter;
import 'package:image/image.dart' as img;

import 'label_bitmap.dart';
import 'label_render.dart' show monoFromRgba;
import 'label_scene.dart';

/// 2026-12-13 (редактор этикеток как на ПК): рисование сцены этикетки ([LabelScene]) — порт LabelSceneRenderer кассы ПК. Одна и та же функция рисует холст редактора
/// и картинку для принтера ([renderSceneMono]): предпросмотр и бумага совпадают. Текст подбирается по общему правилу LabelTextFit кассы (автоподбор в одну строку или перенос,
/// ручной размер с переносом и уменьшением), шрифт — Montserrat приложения (кириллица и ң ө ү печатаются картинкой, не шрифтом принтера).

const _ptToPx = 96.0 / 72.0;

/// Шрифт кассы (Windows) → шрифт телефона: моноширинные и с засечками — системные, остальные — Montserrat приложения.
String flutterFamily(String pc) {
  final f = pc.toLowerCase();
  if (f.contains('consolas') || f.contains('courier') || f.contains('mono')) return 'monospace';
  if (f.contains('times') || f.contains('georgia') || f.contains('serif') && !f.contains('sans')) return 'serif';
  return 'Montserrat';
}

TextStyle _style(SceneText t, double sizePt) => TextStyle(
  fontFamily: flutterFamily(t.family),
  fontSize: sizePt * _ptToPx,
  fontWeight: t.bold ? FontWeight.w700 : FontWeight.w500,
  fontStyle: t.italic ? FontStyle.italic : FontStyle.normal,
  decoration: t.strike ? TextDecoration.lineThrough : TextDecoration.none,
  color: const Color(0xFF000000),
  height: 1.0,
  letterSpacing: t.family == 'Consolas' ? 1 : 0,
);

TextPainter _lay(String text, SceneText t, double sizePt, {double? maxWidth, int? maxLines, TextAlign align = TextAlign.left}) => TextPainter(
  text: TextSpan(text: text, style: _style(t, sizePt)),
  textDirection: TextDirection.ltr,
  textAlign: align,
  maxLines: maxLines,
  ellipsis: maxLines != null ? '…' : null,
  textScaler: TextScaler.noScaling,
)..layout(maxWidth: maxWidth ?? double.infinity);

class _Fit {
  final double size;
  final bool wrap;
  final int maxLines;
  const _Fit(this.size, this.wrap, this.maxLines);
}

class _Measure {
  final SceneText t;
  _Measure(this.t);
  double lineWidth(double s) => _lay(t.text, t, s).width;
  double lineHeight(double s) => _lay('Ég', t, s).height;
  (int, double) wrap(double s, double maxW) {
    final tp = _lay(t.text, t, s, maxWidth: math.max(maxW, 1));
    final lines = math.max(1, (tp.height / math.max(lineHeight(s), 0.01)).round());
    var longest = 0.0;
    for (final w in t.text.replaceAll('\r', ' ').replaceAll('\n', ' ').split(' ').where((w) => w.isNotEmpty)) {
      longest = math.max(longest, _lay(w, t, s).width);
    }
    return (lines, longest);
  }
}

/// LabelTextFit.Auto: одна строка от наибольшего кегля вниз; сильно ужавшаяся строка переносится (кегль крупнее), а не уходит в «…» мелким.
_Fit _auto(double maxAutoPt, double w, double h, double maxHeight, _Measure m) {
  const minPt = 6.0, wrapGain = 1.2;
  final top = math.max(maxAutoPt, minPt);
  var s1 = top;
  while (s1 > minPt && m.lineWidth(s1) > w) {
    s1 -= 1;
  }
  while (s1 > minPt && m.lineHeight(s1) > maxHeight + 0.5) {
    s1 -= 1;
  }
  final fits1 = m.lineWidth(s1) <= w + 0.5;
  if (fits1 && s1 * wrapGain >= top) return _Fit(s1, false, 1);
  final lh1 = math.max(m.lineHeight(1), 0.01);
  final hh = math.min(h, maxHeight);
  final start = math.min(top, hh / (2 * lh1));
  for (var s = (start * 2).floorToDouble() / 2; s >= minPt; s -= 0.5) {
    final (lines, longest) = m.wrap(s, w);
    if (lines >= 2 && longest <= w + 0.5 && lines * m.lineHeight(s) <= hh + 0.5) {
      if (!fits1 || s >= s1 * wrapGain) return _Fit(s, true, lines);
      break;
    }
  }
  if (fits1) return _Fit(s1, false, 1);
  final maxLines = math.max(1, ((hh + 0.5) / math.max(m.lineHeight(minPt), 0.01)).floor());
  return _Fit(minPt, maxLines > 1, maxLines);
}

/// LabelTextFit.Manual: ручной размер — перенос по ширине; не помещается в блок — кегль уменьшается.
_Fit _manual(double sizePt, double w, double h, _Measure m) {
  const minPt = 4.0;
  var s = math.max(sizePt, 1.0);
  while (s > minPt) {
    final (lines, longest) = m.wrap(s, w);
    if (longest <= w + 0.5 && lines * m.lineHeight(s) <= h + 0.5) break;
    s = math.max(minPt, s - math.max(0.5, s * 0.05));
  }
  final maxLines = math.max(1, ((h + 0.5) / math.max(m.lineHeight(s), 0.01)).floor());
  return _Fit(s, true, maxLines);
}

void _paintText(ui.Canvas canvas, SceneText t) {
  if (t.rotation == 0) {
    _paintFlat(canvas, t);
    return;
  }
  final cx = t.x + t.w / 2, cy = t.y + t.h / 2;
  canvas.save();
  canvas.translate(cx, cy);
  canvas.rotate(math.pi / 180 * t.rotation);
  canvas.translate(-cx, -cy);
  _paintFlat(canvas, t);
  canvas.restore();
}

void _paintFlat(ui.Canvas canvas, SceneText t) {
  final m = _Measure(t);
  final fit = t.sizePt > 0 ? _manual(t.sizePt, t.w, t.h, m) : _auto(t.maxAutoPt, t.w, t.h, t.maxH > 0 ? t.maxH : double.maxFinite, m);
  final align = t.align == 0 ? TextAlign.left : (t.align == 2 ? TextAlign.right : TextAlign.center);
  if (fit.wrap) {
    final tp = _lay(t.text, t, fit.size, maxWidth: t.w, maxLines: math.max(fit.maxLines, 1), align: align);
    canvas.save();
    canvas.clipRect(Rect.fromLTWH(t.x, t.y, t.w, t.h));
    tp.paint(canvas, Offset(t.x, t.y + (t.h - tp.height) / 2));
    canvas.restore();
    return;
  }
  var tp = _lay(t.text, t, fit.size);
  if (tp.width > t.w) {
    var shown = t.text;
    while (shown.length > 1 && _lay('$shown…', t, fit.size).width > t.w) {
      shown = shown.substring(0, shown.length - 1);
    }
    tp = _lay('$shown…', t, fit.size);
  }
  final dx = t.align == 0 ? 0.0 : (t.align == 2 ? math.max(0.0, t.w - tp.width) : math.max(0.0, (t.w - tp.width) / 2));
  tp.paint(canvas, Offset(t.x + dx, t.y + math.max(0.0, (t.h - tp.height) / 2)));
}

void _paintBars(ui.Canvas canvas, SceneBars b, ui.Paint paint) {
  final rows = b.cells.length;
  final width = rows == 0 ? 0 : b.cells[0].length;
  final one = rows == 1;
  for (var y = 0; y < rows; y++) {
    var x = 0;
    while (x < width) {
      if (!b.cells[y][x]) {
        x++;
        continue;
      }
      final start = x;
      while (x < width && b.cells[y][x]) {
        x++;
      }
      final top = one ? b.y : b.y + y * b.module;
      final height = one ? b.heightPx : b.module;
      canvas.drawRect(Rect.fromLTWH((b.x + start * b.module).toDouble(), top.toDouble(), ((x - start) * b.module).toDouble(), height.toDouble()), paint);
    }
  }
}

/// Логотип: чёрно-белая сетка точек, вписанная в рамку (картинка из файла; нет файла или не читается — null, элемент не рисуется).
final _logoCache = <String, List<List<bool>>?>{};

List<List<bool>>? _logoCells(String path, int w, int h) {
  if (w < 4 || h < 4) return null;
  try {
    final f = File(path);
    if (!f.existsSync()) return null;
    final key = '$path|${f.lastModifiedSync().millisecondsSinceEpoch}|${w}x$h';
    return _logoCache.putIfAbsent(key, () {
      final src = img.decodeImage(f.readAsBytesSync());
      if (src == null || src.width < 1 || src.height < 1) return null;
      final k = math.min(w / src.width, h / src.height);
      final tw = math.max(1, (src.width * k).round());
      final th = math.max(1, (src.height * k).round());
      final small = img.copyResize(src, width: tw, height: th, interpolation: img.Interpolation.average);
      final cells = List.generate(th, (y) => List.generate(tw, (x) {
        final p = small.getPixel(x, y);
        final lum = 0.299 * p.r + 0.587 * p.g + 0.114 * p.b;
        return p.a > 128 && lum < 140;
      }));
      return cells;
    });
  } catch (_) {
    return null;
  }
}

/// Нарисовать сцену на [canvas] в точках принтера (0,0 — левый верхний угол этикетки). Белый фон не рисуется — это дело вызывающего.
void paintLabelScene(ui.Canvas canvas, LabelScene scene) {
  final black = ui.Paint()
    ..color = const Color(0xFF000000)
    ..isAntiAlias = false;
  for (final it in scene.items) {
    switch (it) {
      case SceneRect r:
        canvas.drawRect(Rect.fromLTWH(r.x, r.y, r.w, r.h), ui.Paint()..color = Color(r.argb)..isAntiAlias = false);
      case SceneFrame f:
        final paint = ui.Paint()
          ..color = Color(f.argb)
          ..style = ui.PaintingStyle.stroke
          ..strokeWidth = f.stroke
          ..isAntiAlias = true;
        final rr = RRect.fromRectAndRadius(Rect.fromLTWH(f.x, f.y, f.w, f.h), Radius.circular(f.radius));
        if (!f.dashed) {
          canvas.drawRRect(rr, paint);
        } else {
          final path = ui.Path()..addRRect(rr);
          for (final metric in path.computeMetrics()) {
            var d = 0.0;
            while (d < metric.length) {
              canvas.drawPath(metric.extractPath(d, math.min(d + 3 * f.stroke, metric.length)), paint);
              d += 5 * f.stroke;
            }
          }
        }
      case SceneBars b:
        _paintBars(canvas, b, black);
      case SceneText t:
        _paintText(canvas, t);
      case SceneLogo l:
        final cells = _logoCells(l.path, l.w.floor(), l.h.floor());
        if (cells != null) {
          final offX = ((l.w.floor() - cells[0].length) / 2).floor(), offY = ((l.h.floor() - cells.length) / 2).floor();
          _paintBars(canvas, SceneBars(l.x.floor() + offX, l.y.floor() + offY, 1, cells.length, cells), black);
        }
    }
  }
}

/// Сцена → чёрно-белая картинка для принтера (тот же порог, что у прежней этикетки телефона).
Future<MonoBitmap> renderSceneMono(LabelScene scene) async {
  final w = scene.widthPx, h = scene.heightPx;
  final rec = ui.PictureRecorder();
  final canvas = ui.Canvas(rec, Rect.fromLTWH(0, 0, w.toDouble(), h.toDouble()));
  canvas.drawRect(Rect.fromLTWH(0, 0, w.toDouble(), h.toDouble()), ui.Paint()..color = const Color(0xFFFFFFFF));
  paintLabelScene(canvas, scene);
  final image = await rec.endRecording().toImage(w, h);
  final data = await image.toByteData(format: ui.ImageByteFormat.rawRgba);
  image.dispose();
  if (data == null) return MonoBitmap(w, h, Uint8List((w + 7) ~/ 8 * h));
  return monoFromRgba(data.buffer.asUint8List(), w, h);
}

/// Рисовальщик холста редактора: сцена целиком, масштабированная под размер виджета.
class LabelScenePainter extends CustomPainter {
  final LabelScene scene;
  final Color paper;
  LabelScenePainter(this.scene, {this.paper = const Color(0xFFFFFFFF)});

  @override
  void paint(ui.Canvas canvas, Size size) {
    canvas.save();
    canvas.scale(size.width / scene.widthPx, size.height / scene.heightPx);
    canvas.drawRect(Rect.fromLTWH(0, 0, scene.widthPx.toDouble(), scene.heightPx.toDouble()), ui.Paint()..color = paper);
    paintLabelScene(canvas, scene);
    canvas.restore();
  }

  @override
  bool shouldRepaint(LabelScenePainter old) => !identical(old.scene, scene);
}
