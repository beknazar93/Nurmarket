import 'dart:convert';
import 'dart:typed_data';

import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../api/session_store.dart';
import '../db/database.dart';
import '../mode/plan_info.dart';
import '../modules/func_modules.dart';
import '../providers.dart';
import 'escpos.dart';
import 'label_barcode.dart';
import 'label_bitmap.dart';
import 'label_designs.dart';
import 'label_template.dart';
import 'label_render.dart';
import 'printer_service.dart';
import 'sunmi_builtin.dart';

/// 2026-12-13 (просьба владельца: «печать штрихкодов в мобилку»): печать этикеток и штрихкодов с телефона. Как в кассе ПК:
///  • этикеточный принтер (TSPL по сети, Bluetooth или USB — тот же транспорт, что у чекового принтера): этикетка рисуется картинкой
///    ([renderLabelBitmap]) и уходит командой BITMAP — кириллица и кыргызские буквы не превращаются в кракозябры;
///  • чековый принтер (ESC/POS, в том числе встроенный Sunmi): название и цена — текстом, штрихкод — командой принтера (GS k у ESC/POS,
///    SunmiPrinter.printBarCode у встроенного).
/// Штрихкод сам не выдумывается: у товара без кода печатается понятное сообщение (код задаётся в карточке товара, там есть «Сгенерировать»).

/// Куда печатать этикетки.
enum LabelTarget { tspl, receipt }

/// Настройка печати этикеток на этом устройстве (хранится в настройках телефона `label.config`).
class LabelPrintConfig {
  final LabelTarget target;

  /// Принтер этикеток (TSPL): тип подключения и адрес — те же правила, что у принтера чеков.
  final PrinterKind kind;
  final String address;
  final String name;
  final int port;
  final LabelSpec spec;
  final LabelContent content;

  /// 2026-12-16 (как «Сдвиг по горизонтали/вертикали» в вебе): сдвиг картинки на принтере этикеток, точки (0–80) — если печать съезжает с этикетки.
  final int shiftX;
  final int shiftY;

  const LabelPrintConfig({
    this.target = LabelTarget.receipt,
    this.kind = PrinterKind.none,
    this.address = '',
    this.name = '',
    this.port = 9100,
    this.spec = const LabelSpec(58, 40),
    this.content = const LabelContent(),
    this.shiftX = 0,
    this.shiftY = 0,
  });

  /// Принтер этикеток для отправки байтов (транспорт общий с чековым).
  PrinterConfig get tsplPrinter => PrinterConfig(kind: kind, address: address, name: name, port: port);

  bool get tsplReady => kind != PrinterKind.none && address.trim().isNotEmpty;

  LabelPrintConfig copyWith({LabelTarget? target, PrinterKind? kind, String? address, String? name, int? port, LabelSpec? spec, LabelContent? content, int? shiftX, int? shiftY}) => LabelPrintConfig(
    target: target ?? this.target,
    kind: kind ?? this.kind,
    address: address ?? this.address,
    name: name ?? this.name,
    port: port ?? this.port,
    spec: spec ?? this.spec,
    content: content ?? this.content,
    shiftX: (shiftX ?? this.shiftX).clamp(0, labelMaxShift),
    shiftY: (shiftY ?? this.shiftY).clamp(0, labelMaxShift),
  );

  Map<String, Object?> toJson() => {
    'target': target.name,
    'kind': kind.name,
    'address': address,
    'name': name,
    'port': port,
    'w': spec.widthMm,
    'h': spec.heightMm,
    'gap': spec.gapMm,
    'cName': content.name,
    'cPrice': content.price,
    'cCode': content.barcode,
    'cArt': content.article,
    'sx': shiftX,
    'sy': shiftY,
  };

  static LabelPrintConfig fromJson(String? raw) {
    if (raw == null || raw.trim().isEmpty) return const LabelPrintConfig();
    try {
      final m = jsonDecode(raw) as Map;
      double d(String k, double def, double lo, double hi) => ((m[k] as num?)?.toDouble() ?? def).clamp(lo, hi).toDouble();
      return LabelPrintConfig(
        target: LabelTarget.values.where((t) => t.name == m['target']).firstOrNull ?? LabelTarget.receipt,
        kind: PrinterKind.values.where((k) => k.name == m['kind']).firstOrNull ?? PrinterKind.none,
        address: m['address']?.toString() ?? '',
        name: m['name']?.toString() ?? '',
        port: (m['port'] as num?)?.toInt() ?? 9100,
        spec: LabelSpec(d('w', 58, 20, 110), d('h', 40, 15, 200), gapMm: d('gap', 2, 0, 10)),
        content: LabelContent(name: m['cName'] != false, price: m['cPrice'] != false, barcode: m['cCode'] != false, article: m['cArt'] == true),
        shiftX: ((m['sx'] as num?)?.toInt() ?? 0).clamp(0, labelMaxShift),
        shiftY: ((m['sy'] as num?)?.toInt() ?? 0).clamp(0, labelMaxShift),
      );
    } catch (_) {
      return const LabelPrintConfig();
    }
  }
}

/// Сколько копий одной этикетки уходит принтеру одним заданием (остальные — следующими: сбой посреди печати не повторяет весь тираж).
const labelChunkCopies = 50;

/// Всего этикеток, начиная с которых перед печатью спрашиваем «точно?».
const labelWarnTotal = 100;

/// Предел копий одной позиции.
const labelMaxCopies = 99;

/// 2026-12-16: самый большой сдвиг картинки на принтере этикеток, точки (10 мм при 203 dpi).
const labelMaxShift = 80;

/// Чековый принтер: печать одной этикетки обычным чеком (ESC/POS). Название — текстом, штрихкод — командой GS k, цена — крупно. [copies] копий подряд,
/// после каждой протяжка и отрезка.
Uint8List labelToEscPos(
  LabelItem it,
  LabelContent c, {
  int paperMm = 58,
  PrinterCodepage codepage = PrinterCodepage.cp866,
  int? codeTable,
  int copies = 1,
}) {
  final w = lineWidth(paperMm);
  final dots = paperMm >= 80 ? 576 : 384;
  final kind = labelBarcodeKindOf(it.code);
  final p = EscPos(codepage, codeTable: codeTable);
  for (var i = 0; i < copies; i++) {
    if (c.name && it.name.trim().isNotEmpty) {
      for (final s in wrapText(it.name.trim(), w)) {
        p.text(s, bold: true, center: true);
      }
    }
    if (c.article && it.article.trim().isNotEmpty) p.text(it.article.trim(), center: true);
    if (c.barcode && kind != null) {
      // ширина полосы подбирается так, чтобы штрихкод целиком влез в ленту: модулей у EAN-13 — 113, у EAN-8 — 85, у Code128 — 11 на знак и 35 служебных
      final modules = switch (kind) {
        LabelBarcodeKind.ean13 => 113,
        LabelBarcodeKind.ean8 => 85,
        LabelBarcodeKind.code128 => 11 * it.code.trim().length + 35,
      };
      p.barcode(it.code.trim(), kind: kind, height: paperMm >= 80 ? 100 : 80, module: (dots ~/ modules).clamp(2, 4));
    }
    if (c.price && it.price > 0) p.text(_priceLine(it), bold: true, big: true, center: true);
    p.feedAndCut(lines: 3);
  }
  return p.bytes();
}

String _priceLine(LabelItem it) {
  final v = it.price;
  final s = v == v.roundToDouble() ? v.toInt().toString() : v.toStringAsFixed(2).replaceAll('.', ',');
  return it.currency.isEmpty ? s : '$s ${it.currency}';
}

/// Остановка печати этикеток кнопкой «Отмена»: проверяется между частями задания — то, что уже ушло принтеру, не отменить.
class LabelCancel {
  bool _cancelled = false;
  bool get cancelled => _cancelled;
  void cancel() => _cancelled = true;
}

/// Итог печати: сколько этикеток ушло и что осталось.
class LabelPrintReport {
  /// Всего этикеток в задании (только по товарам, которые можно печатать).
  final int total;

  /// Этикеток, ушедших принтеру целиком.
  final int sent;

  /// Товары, которые не печатались: нет штрихкода, который можно напечатать (а печать штрихкода включена).
  final List<LabelItem> noCode;

  /// Не напечатанное: товары, которые остались (после остановки или сбоя) с нужным числом копий — повторить можно именно их.
  final List<LabelItem> remaining;

  /// Сбой принтера; null — не было.
  final PrinterException? error;
  final bool cancelled;

  const LabelPrintReport({this.total = 0, this.sent = 0, this.noCode = const [], this.remaining = const [], this.error, this.cancelled = false});

  bool get ok => error == null && !cancelled;

  /// Исход последней части неизвестен (принтер перестал отвечать посреди печати) — повторять вслепую нельзя, этикетки могли выйти.
  bool get uncertain => error != null && (error!.sent || error!.problem == PrinterProblem.stalled);
}

/// Отправка этикеток на принтер.
class LabelPrintService {
  final AppDatabase? db;
  final PrinterService printers;
  LabelPrintService(this.db, this.printers);

  static const _key = 'label.config';

  Future<LabelPrintConfig> loadConfig() async {
    try {
      return LabelPrintConfig.fromJson(await db?.getSetting(_key));
    } catch (_) {
      return const LabelPrintConfig();
    }
  }

  Future<void> saveConfig(LabelPrintConfig c) async => await db?.setSetting(_key, jsonEncode(c.toJson()));

  /// Только для тестов: вместо настоящей отправки байтов на принтер этикеток.
  Future<void> Function(PrinterConfig c, Uint8List bytes)? sendOverride;

  Future<void> _send(PrinterConfig c, Uint8List bytes) {
    final o = sendOverride;
    return o != null ? o(c, bytes) : printers.send(c, bytes);
  }

  /// Bluetooth: до печати проверить разрешение и включить, иначе вместо печати — понятное «включите Bluetooth».
  Future<void> ensureBluetooth() => printers.ensureBluetooth();

  /// Напечатать [items]. [receiptPrinter] — настройки чекового принтера (для цели «чековый принтер»). [onProgress] — сколько этикеток уже ушло.
  Future<LabelPrintReport> print(
    List<LabelItem> items, {
    required LabelPrintConfig cfg,
    PrinterConfig? receiptPrinter,
    LabelCancel? cancel,
    void Function(int sent, int total)? onProgress,
    LabelDesign? design, // 2026-12-13: шаблон из редактора — этикетка рисуется по нему картинкой на любой принтер
  }) async {
    final tpl = design?.template;
    final needCode = tpl != null ? designNeedsCode(tpl) : cfg.content.barcode;
    final noCode = <LabelItem>[];
    final todo = <LabelItem>[];
    for (final it in items) {
      if (needCode && !(tpl != null ? designCodeOk(it, tpl) : it.hasCode)) {
        noCode.add(it);
      } else {
        todo.add(it);
      }
    }
    final total = todo.fold<int>(0, (a, b) => a + b.copies.clamp(1, labelMaxCopies));
    var sent = 0;
    onProgress?.call(0, total);
    PrinterException? error;
    var cancelled = false;
    final remaining = <LabelItem>[];

    final useTspl = cfg.target == LabelTarget.tspl;
    final rc = receiptPrinter;
    final sunmi = !useTspl && rc != null && rc.sunmi && await SunmiBuiltIn.isSunmi();

    outer:
    for (var i = 0; i < todo.length; i++) {
      final it = todo[i];
      var left = it.copies.clamp(1, labelMaxCopies);
      MonoBitmap? bmp;
      try {
        if (tpl != null) {
          bmp = await renderDesign(it, tpl, maxDots: useTspl ? null : paperDots(rc?.paperMm ?? 58));
        } else if (useTspl) {
          bmp = await renderLabelBitmap(it, cfg.spec, cfg.content);
        }
        while (left > 0) {
          if (cancel?.cancelled == true) {
            cancelled = true;
            remaining.add(it.withCopies(left));
            remaining.addAll(todo.skip(i + 1));
            break outer;
          }
          final n = left < labelChunkCopies ? left : labelChunkCopies;
          if (useTspl) {
            // 2026-12-16: по шаблону размер этикетки — из шаблона (раньше брался из настройки: шаблон 58×40 при настройке 40×30 печатался не на ту этикетку)
            await _send(cfg.tsplPrinter, tsplBitmapLabel(widthMm: tpl?.widthMm ?? cfg.spec.widthMm, heightMm: tpl?.heightMm ?? cfg.spec.heightMm, bitmap: bmp!, gapMm: cfg.spec.gapMm, copies: n, x: cfg.shiftX, y: cfg.shiftY));
          } else if (rc == null || !rc.ready) {
            throw const PrinterException(PrinterProblem.notConfigured);
          } else if (sunmi) {
            final kind = labelBarcodeKindOf(it.code);
            for (var k = 0; k < n; k++) {
              if (cancel?.cancelled == true) {
                cancelled = true;
                remaining.add(it.withCopies(left));
                remaining.addAll(todo.skip(i + 1));
                break outer;
              }
              try {
                if (tpl != null) {
                  final png = monoToPng(bmp!);
                  await printers.runQueued(() => SunmiBuiltIn.printImage(png, cut: rc.paperMm >= 80));
                } else {
                  await printers.runQueued(() => SunmiBuiltIn.printLabel(it, cfg.content, kind: kind, cut: rc.paperMm >= 80, paperMm: rc.paperMm));
                }
              } on PrinterException catch (e) {
                // первая этикетка этой части вышла — сбой на следующих не повторять вслепую
                if (k > 0 && !e.sent) throw PrinterException(e.problem, e.detail, true);
                rethrow;
              }
              sent++;
              left--;
              onProgress?.call(sent, total);
            }
            continue;
          } else {
            if (tpl != null) {
              final p = EscPos(rc.codepage, codeTable: rc.codeTable);
              for (var c = 0; c < n; c++) {
                p.image(bmp!);
                p.feedAndCut(lines: 3);
              }
              await _send(rc, p.bytes());
            } else {
              await _send(rc, labelToEscPos(it, cfg.content, paperMm: rc.paperMm, codepage: rc.codepage, codeTable: rc.codeTable, copies: n));
            }
          }
          sent += n;
          left -= n;
          onProgress?.call(sent, total);
        }
      } on PrinterException catch (e) {
        error = e;
        // неизвестный исход — оставшиеся копии этого товара и следующие товары; ушедшие целиком не повторяются
        remaining.add(it.withCopies(left <= 0 ? 1 : left));
        remaining.addAll(todo.skip(i + 1));
        break;
      } catch (e) {
        error = PrinterException(PrinterProblem.io, '$e');
        remaining.add(it.withCopies(left <= 0 ? 1 : left));
        remaining.addAll(todo.skip(i + 1));
        break;
      }
    }
    return LabelPrintReport(total: total, sent: sent, noCode: noCode, remaining: remaining, error: error, cancelled: cancelled);
  }
}

final labelPrintServiceProvider = Provider((ref) => LabelPrintService(ref.watch(databaseProvider), ref.watch(printerProvider)));

/// Доступ к печати этикеток — как у кассы ПК (PaidTools.IsOpen(LabelPrinter)), насколько его видит телефон:
///  • роль: тот, кому открыты товары ([Session.viewProducts]) — владелец и администратор всегда; у кассира — по флагу сервера;
///  • тариф: закрыто только на «Старте», когда сервер ПРЕДЛАГАЕТ модуль «Этикетки и весы» (labels_scales), он не включён и ключей покупки
///    (редактор этикеток/ценников, массовые ценники) в общих настройках кассы нет. Нет ответа сервера по модулям — не закрываем.
enum LabelGate { open, noRole, needsModule }

LabelGate labelPrintGate({required Session? session, required PlanInfo plan, required FuncModulesSnapshot? modules, bool keysUnlocked = false}) {
  if (session == null || !(session.isOwner || session.isAdmin || session.can(Session.viewProducts))) return LabelGate.noRole;
  if (plan.code != 'start') return LabelGate.open;
  final offered = modules?.item(FuncModuleIds.labelsScales) != null;
  if (!offered) return LabelGate.open;
  if (FuncModuleAccess.isOn(modules, FuncModuleIds.labelsScales) || keysUnlocked) return LabelGate.open;
  return LabelGate.needsModule;
}
