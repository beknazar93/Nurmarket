import 'dart:convert';
import 'dart:typed_data';

import 'package:drift/native.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:nurmarket/core/db/database.dart';
import 'package:nurmarket/core/print/label_designs.dart';
import 'package:nurmarket/core/print/label_print.dart';
import 'package:nurmarket/core/print/label_render.dart';
import 'package:nurmarket/core/print/label_template.dart';
import 'package:nurmarket/core/print/printer_service.dart';

// 2026-12-16 (просьба владельца: «штрихкоды и шаблоны сделай как в вебе»): «Сколько на товар → По остатку», сдвиг печати в точках,
// ценники из веба (Классика, Крупная цена, Акция), готовый шаблон выбирается сразу для печати, размер этикетки TSPL — из шаблона.

String _ascii(Uint8List b) => String.fromCharCodes(b.map((x) => x < 0x20 || x > 0x7E ? 0x2E : x));

void main() {
  TestWidgetsFlutterBinding.ensureInitialized();

  group('по остатку', () {
    test('целые штуки; дробный — вверх; нет остатка — 1; весовой — 1; больше 99 — 99', () {
      LabelItem it(double q, {bool w = false}) => LabelItem(name: 'Т', code: '1', stock: q, weight: w);
      expect(it(5).stockCopies, 5);
      expect(it(2.3).stockCopies, 3);
      expect(it(0).stockCopies, 1);
      expect(it(-4).stockCopies, 1);
      expect(it(7.5, w: true).stockCopies, 1);
      expect(it(500).stockCopies, 99);
      expect(it(5).withCopies(2).stock, 5, reason: 'копии не теряют остаток');
    });
  });

  group('сдвиг печати', () {
    test('хранится, границы 0–80, старая настройка без сдвига — 0', () {
      const c = LabelPrintConfig();
      expect(c.shiftX, 0);
      final s = c.copyWith(shiftX: 16, shiftY: 500);
      expect(s.shiftY, labelMaxShift);
      final back = LabelPrintConfig.fromJson(jsonEncode(s.toJson()));
      expect((back.shiftX, back.shiftY), (16, labelMaxShift));
      expect(LabelPrintConfig.fromJson('{"w":58,"h":40}').shiftX, 0);
    });
  });

  group('ценники из веба', () {
    test('три шаблона 58×38 есть и выбираются как «preset:id»', () async {
      final db = AppDatabase(NativeDatabase.memory());
      addTearDown(db.close);
      for (final id in ['web_classic', 'web_big', 'web_sale']) {
        final p = labelPresets.firstWhere((x) => x.id == id);
        final t = p.build();
        expect((t.widthMm, t.heightMm), (58.0, 38.0), reason: id);
        expect(p.names, hasLength(5));
      }
      final store = LabelDesignsStore(db);
      await store.select('${labelPresetPrefix}web_big');
      final d = await store.selected();
      expect(d, isNotNull);
      expect(d!.template.widthMm, 58);
      await store.select('preset:нет_такого');
      expect(await store.selected(), isNull);
    });

    testWidgets('TSPL по шаблону: SIZE из шаблона, сдвиг уходит в BITMAP', (t) async {
      await t.runAsync(() async {
        final db = AppDatabase(NativeDatabase.memory());
        final sent = <Uint8List>[];
        final svc = LabelPrintService(db, PrinterService(db))..sendOverride = (c, b) async => sent.add(b);
        const cfg = LabelPrintConfig(target: LabelTarget.tspl, kind: PrinterKind.network, address: '10.0.0.7', spec: LabelSpec(40, 30), shiftX: 8, shiftY: 16);
        final design = LabelDesign('Классика', labelPresets.firstWhere((x) => x.id == 'web_classic').build());
        final r = await svc.print([const LabelItem(name: 'Макароны', code: '4870001159955', price: 85, currency: 'сом', store: 'NBS')], cfg: cfg, design: design);
        expect(r.ok, isTrue);
        final s = _ascii(sent.single);
        expect(s, contains('SIZE 58 mm,38 mm'));
        expect(s, contains('BITMAP 8,16,'));
        await db.close();
      });
    });
  });
}
