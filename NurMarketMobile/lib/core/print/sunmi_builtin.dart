import 'dart:async';
import 'dart:io' show Platform;
import 'dart:ui' show PlatformDispatcher;

import 'package:flutter/foundation.dart' show visibleForTesting;
import 'package:flutter/services.dart';
import 'package:sunmi_printer_plus/sunmi_printer_plus.dart';

import 'escpos.dart';
import 'label_barcode.dart';
import 'label_render.dart' show LabelContent, LabelItem;
import 'printer_service.dart';

/// 2026-11-05 (волна 0-D, М5-05; разрешено владельцем, пакет sunmi_printer_plus, BSD-3): встроенный принтер Sunmi (V2, T2…).
/// Печать идёт средствами самого Sunmi (все буквы, в том числе кыргызские ң ө ү и ş ğ), а не байтами ESC/POS.
///
/// Защита (проверить на устройстве нельзя — пишем осторожно):
///  • путь работает только если Build.MANUFACTURER — SUNMI (Kotlin MainActivity, метод `manufacturer`);
///  • включается отдельной настройкой «Встроенный принтер Sunmi» ([PrinterConfig.sunmi], по умолчанию выключена);
///  • любая ошибка плагина ловится и превращается в [PrinterException], не в падение приложения;
///  • обычные принтеры (Bluetooth, сеть, USB) идут прежним кодом и этих функций не трогают.
class SunmiBuiltIn {
  SunmiBuiltIn._();

  static const _channel = MethodChannel('kg.nurcrm.nurmarket/printer');
  static bool? _isSunmi;

  /// Только для тестов: подменяет определение производителя.
  static Future<bool> Function()? isSunmiOverride;

  /// Только для тестов: вместо вызова плагина (строки чека, импульс ящика).
  static Future<void> Function(List<PrintLine> lines, {String? qr, bool drawer})? printOverride;

  /// Только для тестов: вместо вызова плагина при печати этикетки (товар, что печатать, вид штрихкода).
  static Future<void> Function(LabelItem item, LabelContent content, LabelBarcodeKind? kind)? labelOverride;

  /// Только для тестов: ответ принтера о ширине ленты и вызов отрезки.
  static Future<int?> Function()? paperOverride;
  static Future<void> Function()? cutOverride;

  /// Только для тестов: сбросить запомненный ответ.
  static void resetForTests() {
    _isSunmi = null;
    isSunmiOverride = null;
    printOverride = null;
    labelOverride = null;
    imageOverride = null;
    paperOverride = null;
    cutOverride = null;
  }

  /// 2026-11-06 (аудит №5, М7-13): уже выяснили, что телефон НЕ Sunmi (запомненный ответ) — настройка «Встроенный принтер Sunmi» не делает принтер готовым.
  static bool get knownNotSunmi => _isSunmi == false;

  /// Производитель телефона — SUNMI (регистр не важен). Не Android, ошибка канала или таймаут — false.
  static Future<bool> isSunmi() async {
    final o = isSunmiOverride;
    if (o != null) return o();
    final cached = _isSunmi;
    if (cached != null) return cached;
    if (!Platform.isAndroid) return _isSunmi = false;
    try {
      final m = await _channel.invokeMethod<String>('manufacturer').timeout(const Duration(seconds: 3));
      return _isSunmi = (m ?? '').toLowerCase().contains('sunmi');
    } catch (_) {
      return false; // не запоминаем: следующий раз спросим снова
    }
  }

  /// 2026-12-13 (владелец, T2 Mini: «чек маленький, у него принтер 80 мм»): ширина ленты встроенного принтера, 58 или 80.
  /// Спрашиваем сам принтер; ответ непонятен — по экрану: настольный терминал (короткая сторона от 600 dp) — 80, ручной — 58.
  /// null — принтер ещё не подключился, спросим в следующий раз.
  static Future<int?> paperMm() async {
    final o = paperOverride;
    if (o != null) return o();
    try {
      final parsed = parsePaper(await SunmiConfig.getPaper().timeout(const Duration(seconds: 3)));
      if (parsed != null) return parsed;
      final d = PlatformDispatcher.instance.displays.firstOrNull;
      if (d == null || d.devicePixelRatio <= 0) return null;
      return d.size.shortestSide / d.devicePixelRatio >= 600 ? 80 : 58;
    } catch (_) {
      return null;
    }
  }

  /// «80mm», «58», «MM80» → 80/58; прочее — null.
  @visibleForTesting
  static int? parsePaper(String? reply) {
    final m = RegExp(r'(?<!\d)(58|80)(?!\d)').firstMatch(reply ?? '');
    return m == null ? null : int.parse(m.group(1)!);
  }

  /// Отрезать ленту. Чек уже вышел, поэтому сбой резака — не ошибка печати: иначе кассир напечатал бы чек второй раз.
  static Future<void> _cut() async {
    try {
      final o = cutOverride;
      o != null ? await o() : checkReply(await SunmiPrinter.cutPaper());
    } catch (_) {}
  }

  /// Строки чека → принтер Sunmi. [qr] — адрес для QR под чеком; [drawer] — открыть ящик после печати.
  /// 2026-12-13 (редактор чека): [qrAfter] — после какой по счёту строки печатать QR (null — в конце, как раньше); у блока «QR» шаблона своё место.
  /// Выравнивание «справа» — SunmiPrintAlign.RIGHT; «высокий» размер (только высота) принтер Sunmi не умеет — такие строки печатаются обычным размером.
  static Future<void> printLines(List<PrintLine> lines, {String? qr, bool drawer = false, bool cut = false, int fontSize = 24, int? qrAfter}) async {
    final o = printOverride;
    if (o != null) {
      await o(lines, qr: qr, drawer: drawer);
      if (cut) await _cut();
      return;
    }
    var started = false;
    try {
      // 2026-11-05 (ревью волн 0–3, М-9/М-11): плагин при сбое SDK отвечает строкой «error», а не исключением — проверяем ответ каждой команды,
      // иначе кассир видел «напечатано», хотя ничего не вышло. «Начали» ставим после первой принятой команды: сбой на первой строке
      // (принтер не найден) — ничего не вышло, повтор безопасен.
      final hasQr = qr != null && qr.isNotEmpty;
      var qrDone = false;
      if (hasQr && qrAfter == 0) {
        qrDone = true;
        checkReply(await SunmiPrinter.printQRCode(qr));
        started = true;
      }
      for (var i = 0; i < lines.length; i++) {
        final l = lines[i];
        final r = await SunmiPrinter.printText(
          l.text,
          style: SunmiTextStyle(fontSize: l.big ? fontSize + 8 : fontSize, bold: l.bold, align: l.right ? SunmiPrintAlign.RIGHT : (l.center ? SunmiPrintAlign.CENTER : SunmiPrintAlign.LEFT)),
        );
        checkReply(r); // 2026-11-06 (аудит №5, М7-12): «начали» — только после ПРИНЯТОЙ команды: «error» на первой строке — ничего не вышло
        started = true;
        if (hasQr && qrAfter != null && !qrDone && i + 1 == qrAfter) {
          qrDone = true;
          checkReply(await SunmiPrinter.printQRCode(qr));
        }
      }
      if (hasQr && !qrDone) checkReply(await SunmiPrinter.printQRCode(qr));
      checkReply(await SunmiPrinter.lineWrap(3));
    } catch (e) {
      // часть строк могла уже выйти — повтор напечатал бы чек второй раз, поэтому sent = true, если начали
      throw PrinterException(PrinterProblem.io, '$e', started);
    }
    if (cut) await _cut(); // 2026-12-13: резак есть у настольных терминалов с лентой 80 мм; ручным (58 мм) не шлём
    if (drawer) await openDrawer();
  }

  /// 2026-12-13 (печать штрихкодов): одна этикетка на ленту встроенного принтера Sunmi — название и цена текстом Sunmi (все буквы, как в чеке),
  /// штрихкод командой принтера [SunmiPrinter.printBarCode] (EAN-13 → JAN13, EAN-8 → JAN8, остальное — Code128), цифры под штрихом печатает сам принтер.
  /// «Начали» — после первой принятой команды: сбой после неё помечается «часть ушла», повтор этикетку продублировал бы.
  static Future<void> printLabel(LabelItem item, LabelContent content, {required LabelBarcodeKind? kind, bool cut = false, int paperMm = 58}) async {
    final o = labelOverride;
    if (o != null) {
      await o(item, content, kind);
      return;
    }
    var started = false;
    Future<void> step(Future<String?> call) async {
      checkReply(await call);
      started = true;
    }

    try {
      if (content.name && item.name.trim().isNotEmpty) {
        await step(SunmiPrinter.printText(item.name.trim(), style: SunmiTextStyle(fontSize: 24, bold: true, align: SunmiPrintAlign.CENTER)));
      }
      if (content.article && item.article.trim().isNotEmpty) {
        await step(SunmiPrinter.printText(item.article.trim(), style: SunmiTextStyle(fontSize: 20, align: SunmiPrintAlign.CENTER)));
      }
      if (content.barcode && kind != null) {
        final type = switch (kind) {
          LabelBarcodeKind.ean13 => SunmiBarcodeType.JAN13,
          LabelBarcodeKind.ean8 => SunmiBarcodeType.JAN8,
          LabelBarcodeKind.code128 => SunmiBarcodeType.CODE128,
        };
        // ширина полосы: EAN-13 (≈113 модулей) на ленте 58 мм (384 точки) — 3, на 80 мм (576) — 4; Code128 — 2
        final dot = kind == LabelBarcodeKind.code128 ? 2 : (paperMm >= 80 ? 4 : 3);
        await step(
          SunmiPrinter.printBarCode(item.code.trim(), style: SunmiBarcodeStyle(size: dot, height: 90, textPos: SunmiBarcodeTextPos.TEXT_UNDER, type: type, align: SunmiPrintAlign.CENTER)),
        );
      }
      if (content.price && item.price > 0) {
        await step(SunmiPrinter.printText(_labelPrice(item), style: SunmiTextStyle(fontSize: 36, bold: true, align: SunmiPrintAlign.CENTER)));
      }
      checkReply(await SunmiPrinter.lineWrap(3));
    } catch (e) {
      throw PrinterException(PrinterProblem.io, '$e', started);
    }
    if (cut) await _cut();
  }

  /// Только для тестов: вместо вызова плагина при печати картинки этикетки по шаблону.
  static Future<void> Function(Uint8List png)? imageOverride;

  /// 2026-12-13 (редактор этикеток): этикетка по шаблону картинкой на встроенный принтер Sunmi — выглядит как в редакторе. «Начали» — после принятой команды.
  static Future<void> printImage(Uint8List png, {bool cut = false}) async {
    final o = imageOverride;
    if (o != null) {
      await o(png);
      return;
    }
    var started = false;
    try {
      checkReply(await SunmiPrinter.printImage(png, align: SunmiPrintAlign.CENTER));
      started = true;
      checkReply(await SunmiPrinter.lineWrap(3));
    } catch (e) {
      throw PrinterException(PrinterProblem.io, '$e', started);
    }
    if (cut) await _cut();
  }

  static String _labelPrice(LabelItem it) {
    final v = it.price;
    final s = v == v.roundToDouble() ? v.toInt().toString() : v.toStringAsFixed(2).replaceAll('.', ',');
    return it.currency.isEmpty ? s : '$s ${it.currency}';
  }

  /// Ответ команды плагина: «ok»/«OK»/null — принято; «error» и текст ошибки — сбой. Выбрасывает [StateError] (его ловит вызывающий).
  @visibleForTesting
  static void checkReply(Object? reply) {
    if (reply == null || reply == true) return;
    final s = '$reply'.trim().toLowerCase();
    if (s.isEmpty || s == 'ok') return;
    throw StateError('Sunmi: $reply');
  }

  /// Импульс денежного ящика через принтер Sunmi.
  static Future<void> openDrawer() async {
    final o = printOverride;
    if (o != null) return o(const [], drawer: true);
    try {
      checkReply(await SunmiDrawer.openDrawer());
    } catch (e) {
      throw PrinterException(PrinterProblem.io, '$e');
    }
  }
}
