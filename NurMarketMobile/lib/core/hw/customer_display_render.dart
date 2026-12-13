import 'dart:typed_data';
import 'dart:ui' as ui;

import 'package:flutter/painting.dart';
import 'package:image/image.dart' as img;

import 'customer_display_content.dart';

/// 2026-12-13: картинка для маленького экрана Sunmi (LCD 128×40, чёрное на белом). Службе принтера Sunmi кириллицу «встроенным шрифтом»
/// не доверяем (в документации не обещана), поэтому рисуем сами шрифтом Android (кириллица и кыргызские ң ө ү) и шлём картинкой.
/// Как у кассы ПК (AndroidSunmiLcd.Render): размер шрифта подбирается по ширине (LcdLayout), поля слева и справа не меньше 3 точек,
/// а если тёмные точки всё же коснулись края стекла — текст перерисовывается с бо́льшим полем (до трёх раз).

/// Чёрно-белая картинка: [black] — по одному байту на точку (1 — чёрная), строка за строкой.
class LcdBitmap {
  final int width;
  final int height;
  final Uint8List black;
  const LcdBitmap(this.width, this.height, this.black);

  bool isBlack(int x, int y) => black[y * width + x] == 1;

  int get blackCount {
    var n = 0;
    for (final b in black) {
      n += b;
    }
    return n;
  }

  /// Есть ли чёрные точки в [cols] крайних столбцах слева или справа (текст упёрся в край).
  bool touchesEdge({int cols = 2}) {
    for (var y = 0; y < height; y++) {
      for (var i = 0; i < cols; i++) {
        if (isBlack(i, y) || isBlack(width - 1 - i, y)) return true;
      }
    }
    return false;
  }

  /// PNG (чёрное/белое, без прозрачности) — его принимает sendImageLCD плагина.
  Uint8List toPng({bool invert = false}) {
    final image = img.Image(width: width, height: height, numChannels: 3);
    for (var y = 0; y < height; y++) {
      for (var x = 0; x < width; x++) {
        final dark = isBlack(x, y) != invert;
        final v = dark ? 0 : 255;
        image.setPixelRgb(x, y, v, v, v);
      }
    }
    return Uint8List.fromList(img.encodePng(image));
  }
}

class LcdRenderer {
  LcdRenderer._();

  /// Безопасные поля слева и справа, точек: край стекла LED FSTN и служба Sunmi могут срезать крайние столбцы.
  static const baseMargin = 3.0;
  static const marginStep = 3.0;

  /// Яркость, ниже которой точка считается чёрной (у LED FSTN нет полутонов).
  static const threshold = 160;

  /// Шрифт табло: узкий системный Android (кириллица, ң ө ү); тест подменяет на шрифт из проекта.
  static String fontFamily = 'sans-serif-condensed';

  static TextPainter _painter(String text, double size) => TextPainter(
    text: TextSpan(
      text: text,
      style: TextStyle(
        color: const Color(0xFF000000),
        fontSize: size,
        fontWeight: FontWeight.w700,
        fontFamily: fontFamily,
        fontFamilyFallback: const ['Roboto'],
        height: 1.0,
      ),
    ),
    textDirection: TextDirection.ltr,
    textScaler: TextScaler.noScaling,
    maxLines: 1,
  )..layout();

  static double measure(String text, double size) => _painter(text, size).width;

  /// Раскладка обоих рядов (для проверок): что и каким размером нарисуется при поле [margin].
  static (LcdRowLayout, LcdRowLayout) layoutOf(LcdFrame frame, {double margin = baseMargin}) {
    final usable = LcdLayout.width - 2 * margin;
    return (LcdLayout.fit(frame.top, usable, measure), LcdLayout.fit(frame.bottom, usable, measure));
  }

  /// Кадр → чёрно-белая картинка 128×40. Бросает исключение, только если сама отрисовка недоступна (в службе его ловят).
  static Future<LcdBitmap> render(LcdFrame frame) async {
    var margin = baseMargin;
    for (var attempt = 0;; attempt++) {
      final bitmap = await _draw(frame, margin);
      if (attempt >= 3 || !bitmap.touchesEdge()) return bitmap;
      margin += marginStep;
    }
  }

  /// Кадр → PNG для службы принтера.
  static Future<Uint8List> renderPng(LcdFrame frame) async => (await render(frame)).toPng();

  static Future<LcdBitmap> _draw(LcdFrame frame, double margin) async {
    const w = LcdLayout.width;
    const h = LcdLayout.height;
    final recorder = ui.PictureRecorder();
    final canvas = ui.Canvas(recorder, Rect.fromLTWH(0, 0, w.toDouble(), h.toDouble()));
    canvas.drawRect(Rect.fromLTWH(0, 0, w.toDouble(), h.toDouble()), ui.Paint()..color = const Color(0xFFFFFFFF));
    final (top, bottom) = layoutOf(frame, margin: margin);
    _drawRow(canvas, frame.top, top, 0, margin);
    _drawRow(canvas, frame.bottom, bottom, h / 2, margin);
    final picture = recorder.endRecording();
    final image = await picture.toImage(w, h);
    try {
      final data = await image.toByteData(format: ui.ImageByteFormat.rawRgba);
      if (data == null) throw StateError('Не удалось получить точки картинки табло');
      final rgba = data.buffer.asUint8List(data.offsetInBytes, data.lengthInBytes);
      final black = Uint8List(w * h);
      for (var i = 0; i < w * h; i++) {
        final o = i * 4;
        // чёрное на белом: прозрачная точка (альфа 0) — белая; иначе средняя яркость с учётом прозрачности
        final a = rgba[o + 3];
        final luma = ((rgba[o] + rgba[o + 1] + rgba[o + 2]) ~/ 3) * a ~/ 255 + (255 - a);
        black[i] = luma < threshold ? 1 : 0;
      }
      return LcdBitmap(w, h, black);
    } finally {
      image.dispose();
      picture.dispose();
    }
  }

  static void _drawRow(ui.Canvas canvas, LcdRow row, LcdRowLayout layout, double rowTop, double margin) {
    const rowHeight = LcdLayout.height / 2;
    final usable = LcdLayout.width - 2 * margin;
    final left = layout.left.isEmpty ? null : _painter(layout.left, layout.size);
    final right = layout.right.isEmpty ? null : _painter(layout.right, layout.size);
    final ref = left ?? right;
    if (ref == null) return;
    final y = rowTop + (rowHeight - ref.height) / 2;
    if (right == null && row.center) {
      left!.paint(canvas, Offset(margin + ((usable - left.width) / 2).clamp(0.0, usable), y));
      return;
    }
    left?.paint(canvas, Offset(margin, y));
    right?.paint(canvas, Offset(LcdLayout.width - margin - right.width, y));
  }
}
