import 'dart:typed_data';

import 'package:barcode/barcode.dart';
import 'package:drift/native.dart';
import 'package:flutter/painting.dart' show Rect;
import 'package:flutter_test/flutter_test.dart';
import 'package:nurmarket/core/api/session_store.dart';
import 'package:nurmarket/core/db/database.dart';
import 'package:nurmarket/core/mode/plan_info.dart';
import 'package:nurmarket/core/modules/func_modules.dart';
import 'package:nurmarket/core/print/escpos.dart';
import 'package:nurmarket/core/print/kassa_settings.dart';
import 'package:nurmarket/core/print/label_barcode.dart';
import 'package:nurmarket/core/print/label_bitmap.dart';
import 'package:nurmarket/core/print/label_print.dart';
import 'package:nurmarket/core/print/label_render.dart';
import 'package:nurmarket/core/print/printer_service.dart';
import 'package:nurmarket/core/print/sunmi_builtin.dart';

// 2026-12-13 (печать штрихкодов в мобилке): выбор вида штрихкода и контрольная цифра, этикетка картинкой (кириллица, полосы кратны точкам), TSPL-задание, ESC/POS-этикетка,
// копии и их разбиение, отмена, сбой посреди печати (вышедшее не повторяется), встроенный Sunmi, доступ (роль, «Старт», модуль «Этикетки и весы»).

bool _has(List<int> hay, List<int> needle) {
  for (var i = 0; i + needle.length <= hay.length; i++) {
    var ok = true;
    for (var j = 0; j < needle.length && ok; j++) {
      ok = hay[i + j] == needle[j];
    }
    if (ok) return true;
  }
  return false;
}

String _ascii(Uint8List b) => String.fromCharCodes(b.map((x) => x < 0x20 || x > 0x7E ? 0x2E : x));

const _ean13 = '4870001159955';

void main() {
  TestWidgetsFlutterBinding.ensureInitialized();

  group('какой штрихкод печатать', () {
    test('EAN-13 и EAN-8 — только с верной контрольной цифрой, иначе Code128', () {
      expect(labelBarcodeKindOf(_ean13), LabelBarcodeKind.ean13);
      expect(labelBarcodeKindOf('4870001159956'), LabelBarcodeKind.code128, reason: 'контрольная цифра не сходится');
      expect(labelBarcodeKindOf('96385074'), LabelBarcodeKind.ean8);
      expect(labelBarcodeKindOf('96385075'), LabelBarcodeKind.code128);
      expect(labelBarcodeKindOf('ABC-123'), LabelBarcodeKind.code128);
      expect(labelBarcodeKindOf('  $_ean13  '), LabelBarcodeKind.ean13);
    });

    test('пусто и то, что в штрихкод не записать, — null, код не выдумывается', () {
      expect(labelBarcodeKindOf(''), isNull);
      expect(labelBarcodeKindOf('   '), isNull);
      expect(labelBarcodeKindOf('Ң123'), isNull);
      expect(labelBarcodeKindOf('1' * 41), isNull);
      expect(const LabelItem(name: 'Х', code: '').hasCode, isFalse);
    });

    test('pickLabelCode: основной EAN, затем дополнительный; коды упаковок не берутся', () {
      expect(pickLabelCode(_ean13, ''), _ean13);
      expect(pickLabelCode(null, '$_ean13\n'), _ean13);
      expect(pickLabelCode('X-1', _ean13), _ean13, reason: 'EAN предпочтительнее');
      expect(pickLabelCode(null, '4870001159955|12|Упаковка'), '');
      expect(pickLabelCode('', ''), '');
      expect(pickLabelCode('ABC', ''), 'ABC');
    });
  });

  group('ESC/POS: штрихкод командой GS k и этикета обычным чеком', () {
    test('EAN-13: GS k 67 13 + цифры; EAN-8: 68 8; Code128: 73 n {B…', () {
      Uint8List b(LabelBarcodeKind k, String d) => (EscPos(PrinterCodepage.cp866)..barcode(d, kind: k)).bytes();
      expect(_has(b(LabelBarcodeKind.ean13, _ean13), [0x1D, 0x6B, 0x43, 13, ..._ean13.codeUnits]), isTrue);
      expect(_has(b(LabelBarcodeKind.ean8, '96385074'), [0x1D, 0x6B, 0x44, 8, ...'96385074'.codeUnits]), isTrue);
      expect(_has(b(LabelBarcodeKind.code128, 'AB-12'), [0x1D, 0x6B, 0x49, 7, 0x7B, 0x42, ...'AB-12'.codeUnits]), isTrue);
      // цифры под штрихом, высота, ширина полосы
      expect(_has(b(LabelBarcodeKind.ean13, _ean13), [0x1D, 0x48, 0x02]), isTrue);
      expect(_has(b(LabelBarcodeKind.ean13, _ean13), [0x1D, 0x68, 80]), isTrue);
    });

    test('не ASCII и пустое не печатаются', () {
      final base = EscPos(PrinterCodepage.cp866).bytes().length;
      expect((EscPos(PrinterCodepage.cp866)..barcode('Ң1', kind: LabelBarcodeKind.code128)).bytes().length, base);
      expect((EscPos(PrinterCodepage.cp866)..barcode('', kind: LabelBarcodeKind.code128)).bytes().length, base);
    });

    test('labelToEscPos: название CP866, штрихкод, цена крупно, отрезка на каждую копию', () {
      const it = LabelItem(name: 'Макароны', code: _ean13, price: 85, article: 'CZ-1', currency: 'сом');
      final one = labelToEscPos(it, const LabelContent(article: true));
      expect(_has(one, encodeText('Макароны', PrinterCodepage.cp866)), isTrue);
      expect(_has(one, [0x1D, 0x6B, 0x43, 13, ..._ean13.codeUnits]), isTrue);
      expect(_has(one, encodeText('85 сом', PrinterCodepage.cp866)), isTrue);
      expect(_has(one, 'CZ-1'.codeUnits), isTrue);
      final three = labelToEscPos(it, const LabelContent(), copies: 3);
      var cuts = 0;
      for (var i = 0; i + 3 < three.length; i++) {
        if (three[i] == 0x1D && three[i + 1] == 0x56 && three[i + 2] == 0x42) cuts++;
      }
      expect(cuts, 3);
    });

    test('без штрихкода или с выключенным штрихкодом GS k нет', () {
      const noCode = LabelItem(name: 'Хлеб', code: '', price: 30);
      expect(_has(labelToEscPos(noCode, const LabelContent()), [0x1D, 0x6B]), isFalse);
      expect(_has(labelToEscPos(const LabelItem(name: 'Хлеб', code: _ean13), const LabelContent(barcode: false)), [0x1D, 0x6B]), isFalse);
    });

    test('ширина полосы подбирается под ленту: длинный Code128 не шире ленты', () {
      const it = LabelItem(name: 'X', code: 'ABCDEFGHIJKLMNOPQRSTUVWXYZ12345678');
      final b = labelToEscPos(it, const LabelContent());
      final i = List.generate(b.length - 3, (k) => k).firstWhere((k) => b[k] == 0x1D && b[k + 1] == 0x77);
      expect(b[i + 2], 2, reason: '34 знака Code128 ≈ 409 модулей — только узкая полоса');
    });
  });

  group('раскладка этикетки', () {
    test('блоки внутри этикетки и не налезают друг на друга: все размеры × все наборы', () {
      for (final spec in [...LabelSpec.presets, const LabelSpec(50, 30), const LabelSpec(30, 15), const LabelSpec(100, 150)]) {
        for (var mask = 1; mask < 16; mask++) {
          final c = LabelContent(name: mask & 1 != 0, price: mask & 2 != 0, barcode: mask & 4 != 0, article: mask & 8 != 0);
          final lay = layoutLabel(spec, c, hasBarcode: true);
          final all = Rect.fromLTWH(0, 0, spec.widthDots.toDouble(), spec.heightDots.toDouble());
          final rs = lay.rects.toList();
          for (final r in rs) {
            expect(r.left >= 0 && r.top >= 0 && r.right <= all.right + .01 && r.bottom <= all.bottom + .01, isTrue, reason: '${spec.text} $mask: $r вне $all');
          }
          for (var i = 0; i < rs.length; i++) {
            for (var j = i + 1; j < rs.length; j++) {
              final x = rs[i].intersect(rs[j]);
              expect(x.width > .5 && x.height > .5, isFalse, reason: '${spec.text} $mask: ${rs[i]} налезает на ${rs[j]}');
            }
          }
          if (c.barcode) expect(lay.bars!.height, greaterThanOrEqualTo(8), reason: '${spec.text} $mask: штрихкод слишком низкий');
        }
      }
    });

    test('без штрихкода у товара блок штрихкода не резервируется', () {
      final lay = layoutLabel(const LabelSpec(58, 40), const LabelContent(), hasBarcode: false);
      expect(lay.bars, isNull);
      expect(lay.name, isNotNull);
      expect(lay.price, isNotNull);
    });
  });

  group('этикетка картинкой', () {
    testWidgets('58×40: название кириллицей, штрихкод, цена — чёрные точки на своих местах', (t) async {
      await t.runAsync(() async {
        const it = LabelItem(name: 'Ңөү Макароны «Макфа» спагетти 450 г', code: _ean13, price: 85.5, currency: 'сом');
        const spec = LabelSpec(58, 40);
        final bmp = await renderLabelBitmap(it, spec, const LabelContent());
        expect(bmp.width, 464);
        expect(bmp.height, 320);
        final lay = layoutLabel(spec, const LabelContent(), hasBarcode: true);
        int black(Rect r) {
          var n = 0;
          for (var y = r.top.floor(); y < r.bottom.ceil(); y++) {
            for (var x = r.left.floor(); x < r.right.ceil(); x++) {
              if (bmp.isBlack(x, y)) n++;
            }
          }
          return n;
        }

        expect(black(lay.name!), greaterThan(150), reason: 'название нарисовано');
        expect(black(lay.bars!), greaterThan(1500), reason: 'штрихкод нарисован');
        expect(black(lay.price!), greaterThan(100), reason: 'цена нарисована');
      });
    });

    testWidgets('полосы штрихкода кратны целому числу точек (EAN-13 читается сканером)', (t) async {
      await t.runAsync(() async {
        for (final (code, bc) in [(_ean13, Barcode.ean13()), ('ABC-12345', Barcode.code128())]) {
          for (final spec in [const LabelSpec(58, 40), const LabelSpec(43, 25), const LabelSpec(30, 20)]) {
            final it = LabelItem(name: 'X', code: code);
            const c = LabelContent(name: false, price: false);
            final bmp = await renderLabelBitmap(it, spec, c);
            final lay = layoutLabel(spec, c, hasBarcode: true);
            final modules = barcodeModuleCount(bc, code)!;
            final dots = (lay.bars!.width / modules).floor().clamp(1, 99);
            final y = (lay.bars!.top + lay.bars!.height / 3).round();
            final runs = <int>[];
            var run = 0;
            var cur = false;
            for (var x = 0; x < bmp.width; x++) {
              final b = bmp.isBlack(x, y);
              if (b == cur) {
                run++;
              } else {
                if (run > 0 && (cur || runs.isNotEmpty)) runs.add(run);
                cur = b;
                run = 1;
              }
            }
            expect(runs, isNotEmpty);
            expect(runs.every((r) => r % dots == 0), isTrue, reason: '$code ${spec.text}: полосы $runs не кратны $dots');
          }
        }
      });
    });

    testWidgets('без названия, цены и штрихкода — пустая картинка не падает; нечего кодировать — этикетка без штриха', (t) async {
      await t.runAsync(() async {
        final empty = await renderLabelBitmap(const LabelItem(name: 'X', code: ''), const LabelSpec(40, 30), const LabelContent(name: false, price: false, barcode: false));
        expect(empty.blackCount, 0);
        final noBars = await renderLabelBitmap(const LabelItem(name: 'Хлеб', code: '', price: 30), const LabelSpec(40, 30), const LabelContent());
        expect(noBars.blackCount, greaterThan(0));
      });
    });
  });

  group('печать: TSPL, чековый принтер, Sunmi', () {
    late AppDatabase db;
    late PrinterService printers;
    late LabelPrintService svc;
    final tspl = <(PrinterConfig, Uint8List)>[];
    setUp(() {
      db = AppDatabase(NativeDatabase.memory());
      printers = PrinterService(db);
      svc = LabelPrintService(db, printers);
      tspl.clear();
      svc.sendOverride = (c, b) async => tspl.add((c, b));
    });
    tearDown(() async {
      SunmiBuiltIn.resetForTests();
      await db.close();
    });

    const net = PrinterKind.network;
    const cfg = LabelPrintConfig(target: LabelTarget.tspl, kind: net, address: '10.0.0.7', spec: LabelSpec(58, 40));
    const it = LabelItem(name: 'Макароны', code: _ean13, price: 85, currency: 'сом');

    testWidgets('TSPL: размер, зазор, BITMAP 58×40 мм (58 байт × 320 строк), PRINT с числом копий', (t) async {
      await t.runAsync(() async {
        final r = await svc.print([it.withCopies(3)], cfg: cfg);
        expect(r.ok, isTrue);
        expect(r.sent, 3);
        expect(tspl, hasLength(1));
        expect(tspl.single.$1.address, '10.0.0.7');
        final s = _ascii(tspl.single.$2);
        expect(s, contains('SIZE 58 mm,40 mm'));
        expect(s, contains('GAP 2 mm,0 mm'));
        expect(s, contains('BITMAP 0,0,58,320,0,'));
        expect(s, contains('PRINT 3,1'));
      });
    });

    testWidgets('много копий уходят частями по 50, по очереди; прогресс растёт', (t) async {
      await t.runAsync(() async {
        final progress = <int>[];
        final r = await svc.print([it.withCopies(99)], cfg: cfg, onProgress: (s, tt) => progress.add(s));
        expect(r.sent, 99);
        expect(tspl, hasLength(2));
        expect(_ascii(tspl[0].$2), contains('PRINT 50,1'));
        expect(_ascii(tspl[1].$2), contains('PRINT 49,1'));
        expect(progress, [0, 50, 99]);
      });
    });

    testWidgets('несколько товаров: каждому своя картинка; без штрихкода — пропуск с сообщением, остальное печатается', (t) async {
      await t.runAsync(() async {
        const bad = LabelItem(name: 'Без кода', code: '');
        final r = await svc.print([it, bad, it.withCopies(2)], cfg: cfg);
        expect(r.ok, isTrue);
        expect(r.total, 3);
        expect(r.sent, 3);
        expect(r.noCode, [bad]);
        expect(tspl, hasLength(2));
      });
    });

    testWidgets('все без штрихкода — ничего не уходит на принтер', (t) async {
      await t.runAsync(() async {
        final r = await svc.print([const LabelItem(name: 'А', code: ''), const LabelItem(name: 'Б', code: '')], cfg: cfg);
        expect(r.total, 0);
        expect(r.sent, 0);
        expect(r.noCode, hasLength(2));
        expect(tspl, isEmpty);
      });
    });

    testWidgets('печать без штрихкода (только название и цена) товару без кода разрешена', (t) async {
      await t.runAsync(() async {
        final r = await svc.print([const LabelItem(name: 'Хлеб', code: '', price: 30)], cfg: cfg.copyWith(content: const LabelContent(barcode: false)));
        expect(r.ok, isTrue);
        expect(r.sent, 1);
        expect(tspl, hasLength(1));
      });
    });

    testWidgets('отмена: после первой части печать останавливается, остаток — в списке', (t) async {
      await t.runAsync(() async {
        final cancel = LabelCancel();
        svc.sendOverride = (c, b) async {
          tspl.add((c, b));
          cancel.cancel(); // нажали «Отмена», пока уходила первая часть
        };
        final r = await svc.print([it.withCopies(99), it], cfg: cfg, cancel: cancel);
        expect(r.cancelled, isTrue);
        expect(r.ok, isFalse);
        expect(r.sent, 50);
        expect(tspl, hasLength(1));
        expect(r.remaining.map((e) => e.copies), [49, 1]);
      });
    });

    testWidgets('сбой с неизвестным исходом на второй части: ушедшее не повторяется, повтор — только остаток', (t) async {
      await t.runAsync(() async {
        var n = 0;
        svc.sendOverride = (c, b) async {
          if (++n == 2) throw const PrinterException(PrinterProblem.stalled, '', true);
          tspl.add((c, b));
        };
        final r = await svc.print([it.withCopies(60), const LabelItem(name: 'Второй', code: '96385074')], cfg: cfg);
        expect(r.error?.problem, PrinterProblem.stalled);
        expect(r.uncertain, isTrue);
        expect(r.sent, 50);
        expect(r.remaining.map((e) => e.name), ['Макароны', 'Второй']);
        expect(r.remaining.first.copies, 10);
        expect(tspl, hasLength(1), reason: 'после сбоя ничего не отправлено повторно');
      });
    });

    testWidgets('принтер не отвечает (ничего не ушло) — сбой, неопределённости нет', (t) async {
      await t.runAsync(() async {
        svc.sendOverride = (c, b) async => throw const PrinterException(PrinterProblem.timeout);
        final r = await svc.print([it], cfg: cfg);
        expect(r.error?.problem, PrinterProblem.timeout);
        expect(r.uncertain, isFalse);
        expect(r.sent, 0);
        expect(r.remaining, hasLength(1));
      });
    });

    testWidgets('чековый принтер: ESC/POS-байты с GS k, копии одним заданием', (t) async {
      await t.runAsync(() async {
        final sent = <Uint8List>[];
        svc.sendOverride = null;
        printers.sendOverride = (c, b) async => sent.add(b);
        const rc = PrinterConfig(kind: net, address: '10.0.0.5', paperMm: 80);
        final r = await svc.print([it.withCopies(2)], cfg: const LabelPrintConfig(), receiptPrinter: rc);
        expect(r.ok, isTrue);
        expect(r.sent, 2);
        expect(sent, hasLength(1));
        expect(_has(sent.single, [0x1D, 0x6B, 0x43, 13, ..._ean13.codeUnits]), isTrue);
        expect(tspl, isEmpty);
      });
    });

    testWidgets('чековый принтер не выбран — понятная ошибка, ничего не ушло', (t) async {
      await t.runAsync(() async {
        final r = await svc.print([it], cfg: const LabelPrintConfig(), receiptPrinter: const PrinterConfig());
        expect(r.error?.problem, PrinterProblem.notConfigured);
        expect(r.sent, 0);
      });
    });

    testWidgets('встроенный Sunmi: по этикетке на каждую копию, штрихкод — через printBarCode (kind), отмена между копиями', (t) async {
      await t.runAsync(() async {
        SunmiBuiltIn.isSunmiOverride = () async => true;
        final got = <(String, LabelBarcodeKind?)>[];
        final cancel = LabelCancel();
        SunmiBuiltIn.labelOverride = (item, content, kind) async {
          got.add((item.code, kind));
          if (got.length == 2) cancel.cancel();
        };
        final r = await svc.print([it.withCopies(4)], cfg: const LabelPrintConfig(), receiptPrinter: const PrinterConfig(sunmi: true), cancel: cancel);
        expect(got.map((e) => e.$2), [LabelBarcodeKind.ean13, LabelBarcodeKind.ean13]);
        expect(r.cancelled, isTrue);
        expect(r.sent, 2);
        expect(r.remaining.single.copies, 2);
        expect(tspl, isEmpty);
      });
    });

    testWidgets('Sunmi: сбой на второй этикетке — «часть ушла»', (t) async {
      await t.runAsync(() async {
        SunmiBuiltIn.isSunmiOverride = () async => true;
        var n = 0;
        SunmiBuiltIn.labelOverride = (item, content, kind) async {
          if (++n == 2) throw const PrinterException(PrinterProblem.io, 'x');
        };
        final r = await svc.print([it.withCopies(3)], cfg: const LabelPrintConfig(), receiptPrinter: const PrinterConfig(sunmi: true));
        expect(r.sent, 1);
        expect(r.uncertain, isTrue);
        expect(r.remaining.single.copies, 2);
      });
    });

    test('настройка хранится на устройстве; мусор — по умолчанию', () async {
      expect((await svc.loadConfig()).target, LabelTarget.receipt);
      await svc.saveConfig(cfg.copyWith(spec: const LabelSpec(43, 25), content: const LabelContent(article: true, price: false)));
      final c = await svc.loadConfig();
      expect(c.target, LabelTarget.tspl);
      expect(c.address, '10.0.0.7');
      expect(c.spec, const LabelSpec(43, 25));
      expect(c.content.article, isTrue);
      expect(c.content.price, isFalse);
      expect(LabelPrintConfig.fromJson('{{').target, LabelTarget.receipt);
      expect(LabelPrintConfig.fromJson('{"w":9999,"h":1}').spec.widthMm, 110);
    });
  });

  group('TSPL с нецелыми размерами', () {
    test('43×25 и 40,5×30 пишутся в SIZE; целые — как раньше', () {
      final bmp = MonoBitmap(8, 2, Uint8List(2));
      expect(_ascii(tsplBitmapLabel(widthMm: 58, heightMm: 40, bitmap: bmp)), contains('SIZE 58 mm,40 mm'));
      expect(_ascii(tsplBitmapLabel(widthMm: 40.5, heightMm: 30, bitmap: bmp, gapMm: 2.5)), contains('SIZE 40.5 mm,30 mm..GAP 2.5 mm,0 mm'));
    });
  });

  group('доступ: как у кассы ПК', () {
    Session s({bool owner = false, List<String>? perms}) => Session(email: 'a', access: 'a', refresh: 'r', userId: 'u', userName: 'U', role: owner ? 'owner' : 'cashier', isOwner: owner, perms: perms);
    const start = PlanInfo(code: 'start', present: true);
    const standard = PlanInfo(code: 'standard', present: true);
    FuncModulesSnapshot mods({bool enabled = false, bool offered = true}) => FuncModulesSnapshot(items: [if (offered) FuncModuleItem(id: FuncModuleIds.labelsScales, enabled: enabled)]);

    test('роль: без доступа к товарам — закрыто; владелец и администратор — всегда', () {
      expect(labelPrintGate(session: null, plan: standard, modules: null), LabelGate.noRole);
      expect(labelPrintGate(session: s(perms: const ['can_view_sales']), plan: standard, modules: null), LabelGate.noRole);
      expect(labelPrintGate(session: s(perms: const [Session.viewProducts]), plan: standard, modules: null), LabelGate.open);
      expect(labelPrintGate(session: s(owner: true, perms: const []), plan: start, modules: mods(enabled: true)), LabelGate.open);
    });

    test('не «Старт» — открыто', () {
      expect(labelPrintGate(session: s(owner: true), plan: standard, modules: mods()), LabelGate.open);
      expect(labelPrintGate(session: s(owner: true), plan: PlanInfo.none, modules: mods()), LabelGate.open);
    });

    test('«Старт»: закрыто, только когда модуль предлагается, не включён и нет ключей кассы', () {
      expect(labelPrintGate(session: s(owner: true), plan: start, modules: mods()), LabelGate.needsModule);
      expect(labelPrintGate(session: s(owner: true), plan: start, modules: mods(enabled: true)), LabelGate.open);
      expect(labelPrintGate(session: s(owner: true), plan: start, modules: mods(), keysUnlocked: true), LabelGate.open);
      expect(labelPrintGate(session: s(owner: true), plan: start, modules: mods(offered: false)), LabelGate.open, reason: 'сервер модуль не предлагает — не закрываем');
      expect(labelPrintGate(session: s(owner: true), plan: start, modules: null), LabelGate.open, reason: 'нет ответа сервера по модулям — не закрываем');
    });

    test('ключи покупки в общих настройках кассы', () {
      expect(KassaSettings.labelKeysUnlocked({'LabelEditorUnlocked': true}), isTrue);
      expect(KassaSettings.labelKeysUnlocked({'PriceTagEditorUnlocked': 'true'}), isTrue);
      expect(KassaSettings.labelKeysUnlocked({'BulkPriceTagUnlocked': false, 'Language': 'ru'}), isFalse);
      expect(KassaSettings.labelKeysUnlocked(null), isFalse);
    });
  });
}
