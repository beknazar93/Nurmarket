import 'dart:convert';
import 'dart:typed_data';

import 'package:drift/native.dart';
import 'package:flutter/material.dart';
import 'package:flutter/services.dart' show FontLoader, rootBundle;
import 'package:flutter_localizations/flutter_localizations.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:nurmarket/core/api/api_client.dart';
import 'package:nurmarket/core/api/session_store.dart';
import 'package:nurmarket/core/db/database.dart';
import 'package:nurmarket/core/print/kassa_settings.dart';
import 'package:nurmarket/core/print/label_designs.dart';
import 'package:nurmarket/core/print/label_paint.dart';
import 'package:nurmarket/core/print/label_print.dart';
import 'package:nurmarket/core/print/label_render.dart';
import 'package:nurmarket/core/print/label_scene.dart';
import 'package:nurmarket/core/print/label_template.dart';
import 'package:nurmarket/core/print/printer_service.dart';
import 'package:nurmarket/core/print/sunmi_builtin.dart';
import 'package:nurmarket/core/providers.dart';
import 'package:nurmarket/core/theme/theme.dart';
import 'package:nurmarket/features/stock/label_editor_screen.dart';
import 'package:nurmarket/l10n/app_localizations.dart';

// 2026-12-13 (редактор этикеток как на ПК): формат JSON шаблона кассы и сохранение незнакомого, готовые шаблоны, расчёты холста, сцена (штрихкод, рамка, свои элементы),
// картинка для принтера, печать по шаблону на TSPL / чековый / Sunmi, запись «для всех касс» с проверкой «не изменилось», экран «Шаблоны этикеток» и редактор.

const _pcJson = '''
{"WidthMm":40,"HeightMm":30,"FontFamily":"Arial","FontSizePx":0,
 "Barcode":{"XMm":2,"YMm":1,"WidthMm":36,"HeightMm":16,"Enabled":true,"FontFamily":null,"FontSizePx":null,"Bold":null,"Italic":null,"Align":null,"Rotation":0,"Mystery":7},
 "ProductName":{"XMm":2,"YMm":18,"WidthMm":36,"HeightMm":6,"Enabled":true,"Rotation":0},
 "Price":{"XMm":2,"YMm":24.5,"WidthMm":36,"HeightMm":5,"Enabled":true,"Rotation":0},
 "Sku":{"XMm":2,"YMm":0,"WidthMm":17,"HeightMm":3,"Enabled":false,"Rotation":0},
 "Unit":{"XMm":21,"YMm":0,"WidthMm":17,"HeightMm":3,"Enabled":false,"Rotation":0},
 "StoreName":{"XMm":2,"YMm":0,"WidthMm":36,"HeightMm":3,"Enabled":false,"Rotation":0},
 "Variant":{"XMm":2,"YMm":0,"WidthMm":36,"HeightMm":4,"Enabled":false,"Rotation":0},
 "BarcodeFormat":0,"BarcodeModuleDots":0,"BarcodeShowDigits":true,"BarcodeMargin":2,"PriceCurrencyText":"сом","PriceHideDecimals":false,"SkuCustomText":null,
 "Frame":false,"FrameThicknessMm":0.3,"FrameRadiusMm":0,"FrameInsetMm":0,"FrameGray":false,"FrameDashed":false,
 "Extras":[{"Id":"a1","Kind":0,"Text":"Акция!","ImagePath":null,"XMm":2,"YMm":0,"WidthMm":20,"HeightMm":4,"Enabled":true,"Rotation":0,"Wow":1},{"Id":"zz","Kind":42,"XMm":0,"YMm":0,"WidthMm":1,"HeightMm":1}],
 "FutureField":{"a":1}}
''';

Future<void> _fonts() async {
  final m = FontLoader('Montserrat');
  for (final w in ['Regular', 'Medium', 'SemiBold', 'Bold', 'ExtraBold']) {
    m.addFont(rootBundle.load('assets/fonts/Montserrat-$w.ttf'));
  }
  await m.load();
}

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

class _Api extends ApiClient {
  _Api(this.value) : super(SessionStore());
  String? value;
  final patches = <Map>[];
  @override
  Future<dynamic> get(String path, {Map<String, dynamic>? query, Duration? timeout}) async => {'settings': {if (value != null) 'LabelDesignsJson': value}};
  @override
  Future<dynamic> patch(String path, {Object? body}) async {
    patches.add(body as Map);
    value = body['LabelDesignsJson'] as String?;
    return {};
  }
}

class _Owner extends SessionController {
  @override
  Session? build() => Session(email: 'o@x.kg', access: 'a', refresh: 'r', userId: 'u', userName: 'Айгерим', role: 'owner', isOwner: true, companyName: 'Магазин', cashboxId: 'b');
}

void main() {
  TestWidgetsFlutterBinding.ensureInitialized();
  setUpAll(_fonts);

  group('формат шаблона — как у кассы ПК', () {
    test('чтение и запись: незнакомые поля шаблона, элемента, вид элемента новее телефона — сохраняются', () {
      final t = LabelTemplate.fromJson(jsonDecode(_pcJson));
      expect(t.widthMm, 40);
      expect(t.box('barcode').w, 36);
      expect(t.extras.single.text, 'Акция!');
      final out = jsonDecode(jsonEncode(t.toJson())) as Map;
      expect(out['FutureField'], {'a': 1});
      expect((out['Barcode'] as Map)['Mystery'], 7);
      final extras = out['Extras'] as List;
      expect((extras.first as Map)['Wow'], 1);
      expect(extras.any((e) => (e as Map)['Kind'] == 42), isTrue);
      expect(out['Extras'], isA<List>());
      expect(out.containsKey('PluBand'), isFalse, reason: 'как ПК: значение по умолчанию не пишется');
      // ключи — как у ПК (PascalCase)
      for (final k in ['WidthMm', 'ProductName', 'StoreName', 'BarcodeFormat', 'PriceCurrencyText', 'FrameThicknessMm', 'Extras']) {
        expect(out.containsKey(k), isTrue, reason: k);
      }
    });

    test('«Мои шаблоны»: список как LabelDesignsJson; запись без имени и без шаблона отбрасывается; запись вокруг не ломается', () {
      final raw = jsonEncode([
        {'Name': 'Мой', 'Template': jsonDecode(_pcJson), 'DefaultCopies': 3, 'CopiesMode': 'default', 'New': 1},
        {'Name': '', 'Template': {}},
        {'Template': {}},
        'мусор',
      ]);
      final l = LabelDesignList.parse(raw);
      expect(l.single.name, 'Мой');
      expect(l.single.defaultCopies, 3);
      expect((jsonDecode(LabelDesignList.encode(l)) as List).single['New'], 1);
      expect(LabelDesignList.parse('{{'), isEmpty);
      expect(LabelDesignList.parse(null), isEmpty);
    });

    test('имена: свободно без учёта регистра, копия получает свободное имя', () {
      final l = [LabelDesign('Полка', LabelTemplate.standard()), LabelDesign('Полка копия', LabelTemplate.standard())];
      expect(LabelDesignList.nameFree(l, 'полка'), isFalse);
      expect(LabelDesignList.nameFree(l, 'Полка', except: 'Полка'), isTrue);
      expect(LabelDesignList.copyName(l, 'Полка', 'копия'), 'Полка копия 2');
    });

    test('все готовые шаблоны кассы: собираются, внутри этикетки, сцена без падений', () {
      expect(labelPresets, hasLength(15)); // 2026-12-16: +3 ценника из веба (Классика, Крупная цена, Акция)
      for (final p in labelPresets) {
        final t = p.build();
        for (final b in t.visible) {
          expect(b.x >= -0.01 && b.y >= -0.01 && b.x + b.w <= t.widthMm + 0.01 && b.y + b.h <= t.heightMm + 0.01, isTrue, reason: '${p.id}: $b');
        }
        final s = buildLabelScene(LabelData.sample, t);
        expect(s.items, isNotEmpty, reason: p.id);
        expect(LabelTemplate.fromJson(jsonDecode(jsonEncode(t.toJson()))), t, reason: '${p.id}: туда и обратно');
      }
    });
  });

  group('расчёты холста', () {
    final t = LabelTemplate.standard();
    test('сдвиг стрелкой с привязкой к сетке и границами', () {
      final b = LabelMath.nudge(const LabelBox(x: 2, y: 2, w: 10, h: 5), t, 0.5, 0, 0.5);
      expect(b.x, 2.5);
      final edge = LabelMath.nudge(const LabelBox(x: 29.5, y: 2, w: 10, h: 5), t, 5, -9, 1);
      expect(edge.x, 30);
      expect(edge.y, 0);
    });
    test('перемещение, размер за угол, прижать к центру', () {
      final m = LabelMath.move(const LabelBox(x: 2, y: 2, w: 10, h: 5), t, 2, 2, 3.3, 1.2, 0.5);
      expect(m.x, 5.5);
      expect(m.y, 3);
      final r = LabelMath.resize(const LabelBox(x: 2, y: 2, w: 10, h: 5), t, 10, 5, 100, 100, 0);
      expect(r.w, 40);
      expect(r.h, 30);
      expect(LabelMath.alignTo(const LabelBox(x: 0, y: 0, w: 10, h: 5), t, 'centerH').x, 15);
    });
    test('заходят ли элементы друг на друга и рамка', () {
      expect(LabelMath.overlaps(const LabelBox(x: 0, y: 0, w: 10, h: 10), const LabelBox(x: 5, y: 5, w: 10, h: 10)), isTrue);
      expect(LabelMath.overlaps(const LabelBox(x: 0, y: 0, w: 10, h: 10), const LabelBox(x: 10, y: 0, w: 10, h: 10)), isFalse);
      expect(LabelMath.touchesFrame(const LabelBox(x: 0.1, y: 5, w: 5, h: 5), t.copy(frame: true)), isTrue);
      expect(LabelMath.touchesFrame(const LabelBox(x: 0.1, y: 5, w: 5, h: 5), t), isFalse);
    });
    test('новый свой элемент внутри этикетки; дубликат со сдвигом', () {
      for (final k in LabelExtraKind.values) {
        final e = LabelMath.newExtra(k, t);
        expect(e.box.x + e.box.w <= t.widthMm + 0.01 && e.box.y + e.box.h <= t.heightMm + 0.01, isTrue, reason: '$k');
      }
      final e = LabelMath.newExtra(LabelExtraKind.freeText, t);
      final d = LabelMath.duplicate(e, t);
      expect(d.id, isNot(e.id));
      expect(d.box.x, greaterThan(e.box.x));
    });
  });

  group('штрихкод и сцена', () {
    test('какой код печатать — как у кассы', () {
      expect(planBarcode('4870001159955', LabelBarcodeFormat.auto).kind, PlanKind.ean13);
      expect(planBarcode('96385074', LabelBarcodeFormat.auto).kind, PlanKind.ean8);
      expect(planBarcode('0123456789012', LabelBarcodeFormat.auto).warning, isNotNull, reason: 'EAN-13 с нулём — Code 128 с предупреждением');
      expect(planBarcode('4870001159954', LabelBarcodeFormat.auto).warning, LabelWarningKind.codeBadCheck);
      expect(planBarcode('АБВ', LabelBarcodeFormat.auto).kind, PlanKind.none);
      expect(planBarcode('abc-1', LabelBarcodeFormat.qr).kind, PlanKind.qr);
    });

    test('EAN-13: полосы кратны целому числу точек, штрихкод внутри блока; QR — квадрат', () {
      final s = buildLabelScene(LabelData.sample, LabelTemplate.standard());
      final bars = s.items.whereType<SceneBars>().single;
      expect(bars.cells.length, 1);
      expect(bars.cells[0].length, 95);
      expect(bars.module, greaterThanOrEqualTo(2));
      expect(bars.x >= 0 && bars.x + bars.cells[0].length * bars.module <= s.widthPx, isTrue);
      final q = buildLabelScene(LabelData.sample, LabelTemplate.standard().copy(barcodeFormat: LabelBarcodeFormat.qr, barcodeShowDigits: false));
      final qb = q.items.whereType<SceneBars>().single;
      expect(qb.cells.length, qb.cells[0].length);
    });

    test('блок штрихкода слишком узкий — предупреждение, а не падение', () {
      final t = LabelTemplate.standard().withBox('barcode', const LabelBox(x: 2, y: 1, w: 6, h: 10));
      final s = buildLabelScene(LabelData.sample, t);
      expect(s.warnings.map((w) => w.kind), contains(LabelWarningKind.barcodeThin));
    });

    test('свои элементы: старая цена зачёркнута, скидка, дата; нет данных — не рисуются; рамка и линия', () {
      final t = LabelTemplate.standard().copy(
        frame: true,
        extras: [
          LabelExtra(id: 'o', kind: LabelExtraKind.oldPrice, box: const LabelBox(x: 1, y: 1, w: 10, h: 4)),
          LabelExtra(id: 'd', kind: LabelExtraKind.discount, box: const LabelBox(x: 1, y: 5, w: 10, h: 4)),
          LabelExtra(id: 'l', kind: LabelExtraKind.line, box: const LabelBox(x: 1, y: 9, w: 20, h: 0.4)),
          LabelExtra(id: 'dt', kind: LabelExtraKind.date, text: 'dd.MM.yy', box: const LabelBox(x: 1, y: 10, w: 10, h: 4)),
        ],
      );
      final s = buildLabelScene(LabelData.sample, t, now: DateTime(2026, 12, 13));
      final texts = s.items.whereType<SceneText>().toList();
      expect(texts.any((x) => x.text == '350 сом' && x.strike), isTrue);
      expect(texts.any((x) => x.text == '−18%'), isTrue);
      expect(texts.any((x) => x.text == '13.12.26'), isTrue);
      expect(s.items.whereType<SceneRect>().length, greaterThanOrEqualTo(5), reason: 'линия и четыре полосы рамки');
      final none = buildLabelScene(const LabelData(name: 'Х', code: '4870001159955', priceText: '5 сом'), t);
      expect(none.items.whereType<SceneText>().where((x) => x.strike || x.text.startsWith('−')), isEmpty);
    });

    test('цена: валюта шаблона и «без копеек»', () {
      final t = LabelTemplate.standard().copy(priceCurrencyText: 'KGS', priceHideDecimals: true);
      expect(formatPriceText('285,00 сом', t), '285 KGS');
      expect(formatPriceText('285,50 сом', t), '285,50 KGS');
    });

    test('артикул: «{артикул}» подставляется, «Артикул: 0» без артикула не печатается', () {
      expect(applySku('Арт. {артикул}', 'A1'), 'Арт. A1');
      expect(applySku('Артикул: 0', 'A1'), 'Артикул: A1');
      expect(applySku('Артикул: 0', '0'), isNull);
      expect(applySku('Акция', '0'), 'Акция');
    });
  });

  group('картинка и печать по шаблону', () {
    testWidgets('картинка 40×30 = 320×240 точек, чёрные точки есть; текст кириллицей', (t) async {
      await t.runAsync(() async {
        final scene = buildLabelScene(LabelData.sample, LabelTemplate.standard());
        final bmp = await renderSceneMono(scene);
        expect((bmp.width, bmp.height), (320, 240));
        expect(bmp.blackCount, greaterThan(300));
      });
    });

    testWidgets('шире ленты: шаблон 58 мм на ленте 58 мм (384 точки) уменьшается целиком', (t) async {
      await t.runAsync(() async {
        final tpl = labelPresets.firstWhere((p) => p.id == 'promo').build();
        final bmp = await renderDesign(const LabelItem(name: 'Макароны', code: '4870001159955', price: 85, currency: 'сом'), tpl, maxDots: paperDots(58));
        expect(bmp.width, lessThanOrEqualTo(384));
        expect(bmp.blackCount, greaterThan(300));
      });
    });

    late AppDatabase db;
    setUp(() => db = AppDatabase(NativeDatabase.memory()));
    tearDown(() async {
      SunmiBuiltIn.resetForTests();
      await db.close();
    });
    final design = LabelDesign('Полка', labelPresets.firstWhere((p) => p.id == 'shelf').build());
    const it = LabelItem(name: 'Макароны «Макфа»', code: '4870001159955', price: 85, currency: 'сом');

    testWidgets('TSPL: размер этикетки из шаблона, BITMAP, копии', (t) async {
      await t.runAsync(() async {
        final svc = LabelPrintService(db, PrinterService(db));
        final sent = <Uint8List>[];
        svc.sendOverride = (c, b) async => sent.add(b);
        const cfg = LabelPrintConfig(target: LabelTarget.tspl, kind: PrinterKind.network, address: '10.0.0.7');
        final r = await svc.print([it.withCopies(2)], cfg: cfg, design: design);
        expect(r.ok, isTrue);
        final s = String.fromCharCodes(sent.single.map((x) => x < 0x20 || x > 0x7E ? 0x2E : x));
        expect(s, contains('SIZE 58 mm,40 mm'));
        expect(s, contains('BITMAP 0,0,58,320,0,'));
        expect(s, contains('PRINT 2,1'));
      });
    });

    testWidgets('чековый принтер: картинка растром GS v 0 и отрезка на каждую копию', (t) async {
      await t.runAsync(() async {
        final svc = LabelPrintService(db, PrinterService(db));
        final sent = <Uint8List>[];
        svc.sendOverride = (c, b) async => sent.add(b);
        final r = await svc.print([it.withCopies(2)], cfg: const LabelPrintConfig(), receiptPrinter: const PrinterConfig(kind: PrinterKind.network, address: '10.0.0.5', paperMm: 80), design: design);
        expect(r.ok, isTrue);
        expect(_has(sent.single, [0x1D, 0x76, 0x30, 0x00]), isTrue);
        expect(_has(sent.single, [0x1D, 0x56, 0x42, 0x00]), isTrue);
        var cuts = 0;
        for (var i = 0; i + 3 < sent.single.length; i++) {
          if (sent.single[i] == 0x1D && sent.single[i + 1] == 0x56 && sent.single[i + 2] == 0x42) cuts++;
        }
        expect(cuts, 2);
      });
    });

    testWidgets('встроенный Sunmi: картинкой (PNG) на каждую копию', (t) async {
      await t.runAsync(() async {
        SunmiBuiltIn.isSunmiOverride = () async => true;
        final png = <Uint8List>[];
        SunmiBuiltIn.imageOverride = (b) async => png.add(b);
        final svc = LabelPrintService(db, PrinterService(db));
        final r = await svc.print([it.withCopies(3)], cfg: const LabelPrintConfig(), receiptPrinter: const PrinterConfig(sunmi: true), design: design);
        expect(r.ok, isTrue);
        expect(png, hasLength(3));
        expect(png.first.sublist(1, 4), [0x50, 0x4E, 0x47]);
      });
    });

    testWidgets('товар без штрихкода при включённом блоке штрихкода — пропуск с сообщением', (t) async {
      await t.runAsync(() async {
        final svc = LabelPrintService(db, PrinterService(db));
        final sent = <Uint8List>[];
        svc.sendOverride = (c, b) async => sent.add(b);
        const cfg = LabelPrintConfig(target: LabelTarget.tspl, kind: PrinterKind.network, address: '10.0.0.7');
        final r = await svc.print([const LabelItem(name: 'Без кода', code: '')], cfg: cfg, design: design);
        expect(r.noCode, hasLength(1));
        expect(sent, isEmpty);
      });
    });

    test('«Мои шаблоны» на устройстве: сохранить, выбрать, прочитать; пустой выбор — прежний вид', () async {
      final store = LabelDesignsStore(db);
      expect(await store.load(), isEmpty);
      await store.save([design]);
      await store.select('Полка');
      expect((await store.selected())!.name, 'Полка');
      await store.select('нет такого');
      expect(await store.selected(), isNull);
    });
  });

  group('«для всех касс»: запись с проверкой «не изменилось»', () {
    test('не менялось — пишется; поменяли на кассе — не пишется; нет связи — не пишется', () async {
      final api = _Api('[]');
      expect(await KassaSettingsWrite.pushIfUnchanged(api, 'LabelDesignsJson', '[1]', expected: '[]'), KassaPushResult.ok);
      expect(api.patches.single, {'LabelDesignsJson': '[1]'});
      expect(await KassaSettingsWrite.pushIfUnchanged(api, 'LabelDesignsJson', '[2]', expected: '[]'), KassaPushResult.changed);
      expect(api.patches, hasLength(1));
      // пробелы в JSON — то же значение
      final api2 = _Api('[ 1 ]');
      expect(await KassaSettingsWrite.pushIfUnchanged(api2, 'LabelDesignsJson', '[2]', expected: '[1]'), KassaPushResult.ok);
    });
  });

  group('экран «Шаблоны этикеток» и редактор', () {
    late AppDatabase db;
    late _Api api;
    setUp(() {
      db = AppDatabase(NativeDatabase.memory());
      api = _Api(null);
    });
    tearDown(() => db.close());

    Future<void> open(WidgetTester t, Size size, {double scale = 1, String lang = 'ru'}) async {
      t.view.physicalSize = size * 2;
      t.view.devicePixelRatio = 2.0;
      t.view.display.size = size * 2;
      t.view.display.devicePixelRatio = 2.0;
      t.platformDispatcher.textScaleFactorTestValue = scale;
      addTearDown(() {
        t.view.resetPhysicalSize();
        t.view.resetDevicePixelRatio();
        t.view.display.reset();
        t.platformDispatcher.clearTextScaleFactorTestValue();
      });
      final prev = FlutterError.onError;
      FlutterError.onError = (d) {
        if (d.exceptionAsString().contains('not supported by all of its localization delegates')) return;
        prev?.call(d);
      };
      addTearDown(() => FlutterError.onError = prev);
      await t.pumpWidget(
        ProviderScope(
          overrides: [databaseProvider.overrideWithValue(db), apiProvider.overrideWithValue(api), sessionProvider.overrideWith(_Owner.new)],
          child: MaterialApp(
            theme: buildTheme(dark: false),
            locale: Locale(lang),
            supportedLocales: AppLocalizations.supportedLocales,
            localizationsDelegates: const [AppLocalizations.delegate, GlobalMaterialLocalizations.delegate, GlobalWidgetsLocalizations.delegate, GlobalCupertinoLocalizations.delegate],
            home: const LabelEditorListScreen(),
          ),
        ),
      );
      await t.pumpAndSettle();
    }

    for (final size in [const Size(360, 780), const Size(1336, 751)]) {
      for (final lang in ['ru', 'ky', 'uz', 'en', 'tr']) {
        testWidgets('${size.width.toInt()}x${size.height.toInt()}, $lang, шрифт ×1.3: список и редактор без переполнения', (t) async {
          await open(t, size, scale: 1.3, lang: lang);
          await t.tap(find.byKey(const Key('ledPreset_promo')));
          await t.pumpAndSettle();
          expect(find.byKey(const Key('leCanvas')), findsOneWidget);
          expect(find.byKey(const Key('leSave')), findsOneWidget);
          await t.tap(find.byKey(const Key('leRaster')));
          await t.runAsync(() => Future<void>.delayed(const Duration(milliseconds: 200)));
          await t.pump(const Duration(milliseconds: 100));
        });
      }
    }

    testWidgets('создать из готового → сдвинуть стрелкой → отменить → вернуть → сохранить; копия, переименование, удаление с вопросом', (t) async {
      await open(t, const Size(1336, 751));
      await t.tap(find.byKey(const Key('ledPreset_simple')));
      await t.pumpAndSettle();
      final tpl0 = LabelTemplate.standard();
      await t.tap(find.byKey(const Key('leSel_price')));
      await t.pump();
      await t.tap(find.byKey(const Key('leDown')));
      await t.pump();
      await t.tap(find.byKey(const Key('leUndo')));
      await t.pump();
      await t.tap(find.byKey(const Key('leRedo')));
      await t.pump();
      await t.tap(find.byKey(const Key('leSel_name')));
      await t.pump();
      await t.tap(find.byKey(const Key('leRight')));
      await t.pump();
      await t.tap(find.byKey(const Key('leSave')));
      await t.pumpAndSettle();
      var list = await LabelDesignsStore(db).load();
      expect(list, hasLength(1));
      expect(list.single.template.box('name').x, tpl0.box('name').x + 0.5);
      expect(list.single.template.box('price').y, tpl0.box('price').y + 0.5);
      // копия
      await t.tap(find.byKey(const Key('ledMenu0')));
      await t.pumpAndSettle();
      await t.tap(find.text('Копировать'));
      await t.pumpAndSettle();
      expect(find.byKey(const Key('leCanvas')), findsOneWidget);
      await t.tap(find.byKey(const Key('leSave')));
      await t.pumpAndSettle();
      list = await LabelDesignsStore(db).load();
      expect(list, hasLength(2));
      expect(list[1].name, contains('копия'));
      // удалить с вопросом: «Отмена» — остаётся, «Удалить» — пропадает
      await t.tap(find.byKey(const Key('ledMenu1')));
      await t.pumpAndSettle();
      await t.tap(find.text('Удалить').last);
      await t.pumpAndSettle();
      await t.tap(find.text('Отмена'));
      await t.pumpAndSettle();
      expect(await LabelDesignsStore(db).load(), hasLength(2));
      await t.tap(find.byKey(const Key('ledMenu1')));
      await t.pumpAndSettle();
      await t.tap(find.text('Удалить').last);
      await t.pumpAndSettle();
      await t.tap(find.text('Удалить').last);
      await t.pumpAndSettle();
      expect(await LabelDesignsStore(db).load(), hasLength(1));
    });

    testWidgets('перетаскивание пальцем двигает элемент; угол меняет размер', (t) async {
      await open(t, const Size(1336, 751));
      await t.tap(find.byKey(const Key('ledPreset_simple')));
      await t.pumpAndSettle();
      await t.tap(find.byKey(const Key('leSel_name')));
      await t.pump();
      final before = t.getTopLeft(find.byKey(const Key('leEl_name')));
      final g = await t.startGesture(t.getCenter(find.byKey(const Key('leEl_name'))));
      for (var i = 0; i < 6; i++) {
        await g.moveBy(const Offset(15, 0));
        await t.pump();
      }
      await g.up();
      await t.pump();
      final after = t.getTopLeft(find.byKey(const Key('leEl_name')));
      expect(after.dx, greaterThan(before.dx + 10));
      final sizeBefore = t.getSize(find.byKey(const Key('leEl_name')));
      final g2 = await t.startGesture(t.getCenter(find.byKey(const Key('leResize'))));
      for (var i = 0; i < 6; i++) {
        await g2.moveBy(const Offset(-15, 0));
        await t.pump();
      }
      await g2.up();
      await t.pump();
      expect(t.getSize(find.byKey(const Key('leEl_name'))).width, lessThan(sizeBefore.width - 5));
    });

    testWidgets('добавить свой элемент, дублировать, убрать', (t) async {
      await open(t, const Size(1336, 751));
      await t.tap(find.byKey(const Key('ledPreset_simple')));
      await t.pumpAndSettle();
      await t.tap(find.byKey(const Key('leAdd')));
      await t.pumpAndSettle();
      await t.tap(find.text('Свой текст').last);
      await t.pumpAndSettle();
      expect(find.byKey(const Key('leDup')), findsOneWidget);
      await t.tap(find.byKey(const Key('leDup')));
      await t.pump();
      await t.tap(find.byKey(const Key('leDelEl')));
      await t.pump();
      await t.tap(find.byKey(const Key('leSave')));
      await t.pumpAndSettle();
      expect((await LabelDesignsStore(db).load()).single.template.extras, hasLength(1));
    });

    testWidgets('«Сохранить для всех касс» в редакторе: шаблон уходит в список магазина, чужие шаблоны остаются', (t) async {
      final other = LabelDesign('Чужой', LabelTemplate.standard());
      api.value = LabelDesignList.encode([other]);
      await open(t, const Size(1336, 2400));
      await t.tap(find.byKey(const Key('ledPreset_simple')));
      await t.pumpAndSettle();
      await t.runAsync(() => Future<void>.delayed(const Duration(milliseconds: 100)));
      await t.tap(find.byKey(const Key('lePushAll')));
      await t.pumpAndSettle();
      await t.tap(find.text('Сохранить').last);
      await t.runAsync(() => Future<void>.delayed(const Duration(milliseconds: 100)));
      await t.pumpAndSettle();
      expect(api.patches, hasLength(1));
      final pushed = LabelDesignList.parse(api.patches.single['LabelDesignsJson'] as String);
      expect(pushed.map((d) => d.name), ['Чужой', 'Простой 40×30']);
    });
  });
}
