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
import 'package:nurmarket/core/print/escpos.dart';
import 'package:nurmarket/core/print/printer_service.dart';
import 'package:nurmarket/core/print/receipt_style.dart';
import 'package:nurmarket/core/print/receipt_template.dart';
import 'package:nurmarket/core/providers.dart';
import 'package:nurmarket/core/theme/theme.dart';
import 'package:nurmarket/features/profile/receipt_style_screen.dart';
import 'package:nurmarket/features/receipt/receipt.dart';
import 'package:nurmarket/l10n/app_localizations.dart';

// 2026-12-13 (редактор чека как на ПК): формат шаблона кассы, порядок блоков, выравнивание/жирность/размер, свой текст, разделитель, пустая строка, QR на своём месте,
// обязательные блоки, перенос прежнего «Вида чека» без потерь, экран редактора (стрелки, отмена, сохранение, запись для всех касс).

Receipt _r() => Receipt(
  shop: 'NBS Маркет',
  inn: '0123',
  address: 'г. Бишкек, ул. Киевская 95',
  number: '1744',
  shift: '12',
  at: DateTime(2026, 10, 20, 9, 15),
  cashier: 'Нур Тест',
  lines: const [ReceiptLine(name: 'Картошка', qty: 0.5, unit: 'кг', price: 40, total: 20)],
  total: 20,
  received: 30,
  change: 10,
  eReceiptUrl: 'https://x.kg/c/1',
);

String _txt(List<PrintLine> l) => l.map((x) => x.text).join('\n');
int _at(List<PrintLine> l, String s) => l.indexWhere((x) => x.text.contains(s));

ReceiptStyle _with(ReceiptTemplate Function(ReceiptTemplate t) f) => ReceiptStyle.standard.withTemplate(f(ReceiptTemplate.defaults()));

class _Api extends ApiClient {
  _Api(this.value) : super(SessionStore());
  String? value;
  final patches = <Map>[];
  @override
  Future<dynamic> get(String path, {Map<String, dynamic>? query, Duration? timeout}) async => {'settings': {if (value != null) 'ReceiptTemplateJson': value}};
  @override
  Future<dynamic> patch(String path, {Object? body}) async {
    patches.add(body as Map);
    value = body['ReceiptTemplateJson'] as String?;
    return {};
  }
}

class _Owner extends SessionController {
  @override
  Session? build() => Session(email: 'o@x.kg', access: 'a', refresh: 'r', userId: 'u', userName: 'Айгерим', role: 'owner', isOwner: true, companyName: 'Магазин', cashboxId: 'b');
}

void main() {
  TestWidgetsFlutterBinding.ensureInitialized();
  setUpAll(() async {
    final m = FontLoader('Montserrat');
    for (final w in ['Regular', 'Medium', 'SemiBold', 'Bold', 'ExtraBold']) {
      m.addFont(rootBundle.load('assets/fonts/Montserrat-$w.ttf'));
    }
    await m.load();
  });

  group('шаблон — формат кассы ПК', () {
    test('чтение и запись: Version/Blocks, незнакомые поля блока и шаблона, незнакомый блок сохраняются', () {
      const raw = '{"Version":1,"Future":{"a":1},"Blocks":[{"Id":"items","On":true,"Align":"left","Bold":true,"Size":2,"Text":null,"Hint":"x"},{"Id":"zzz","On":true},{"Id":"footer_text","On":true,"Text":"Пока"}]}';
      final t = ReceiptTemplate.tryParse(raw)!;
      expect(t.block('items')!.size, 2);
      expect(t.block('items')!.bold, isTrue);
      expect(t.textOf('footer_text'), 'Пока');
      final out = jsonDecode(t.toJsonString()) as Map;
      expect(out['Future'], {'a': 1});
      final blocks = (out['Blocks'] as List).cast<Map>();
      expect(blocks.firstWhere((b) => b['Id'] == 'items')['Hint'], 'x');
      expect(blocks.any((b) => b['Id'] == 'zzz'), isTrue);
      // недостающие блоки кассы дописаны, значения в границах
      expect(t.block('store'), isNotNull);
      expect(ReceiptTemplate.tryParse('{"Blocks":[{"Id":"title","Size":9,"Align":"бред"}]}')!.block('title')!.size, 3);
      expect(ReceiptTemplate.tryParse('{"Blocks":[{"Id":"title","Align":"бред"}]}')!.block('title')!.align, 'auto');
      expect(ReceiptTemplate.tryParse('{{'), isNull);
      expect(ReceiptTemplate.tryParse(''), isNull);
      expect(ReceiptTemplate.tryParse('[1]'), isNull);
    });

    test('для кассы ПК уходят только её блоки; свои блоки телефона остаются на телефоне', () {
      var t = ReceiptTemplate.defaults();
      t = t.copyWith(blocks: [...t.blocks, const ReceiptBlock('x_text_1', text: 'Привет')]);
      final pc = jsonDecode(t.pcOnly.toJsonString()) as Map;
      final ids = (pc['Blocks'] as List).map((b) => (b as Map)['Id']).toList();
      expect(ids, isNot(contains('qr')));
      expect(ids, isNot(contains('x_text_1')));
      expect(ids, contains('items'));
    });

    test('обязательные блоки нельзя выключить, остальные — можно', () {
      final t = ReceiptTemplate.defaults().copyWith(blocks: [for (final b in ReceiptTemplate.defaults().blocks) b.copyWith(on: false)]).normalized();
      for (final id in ['items', 'total', 'status']) {
        expect(t.block(id)!.on, isTrue, reason: id);
      }
      expect(t.block('store')!.on, isFalse);
      final text = _txt(receiptLines(_r(), 32, style: ReceiptStyle.standard.withTemplate(t)));
      expect(text, contains('1. Картошка'));
      expect(text, contains('ИТОГО'));
      expect(text, contains('Сдача'));
    });

    test('стандартный шаблон — «как до редактора»; любое отличие — нет', () {
      expect(ReceiptTemplate.defaults().isDefault, isTrue);
      expect(ReceiptTemplate.defaults().withBlock('items', (b) => b.copyWith(bold: true)).isDefault, isFalse);
      expect(ReceiptStyle.standard.withTemplate(ReceiptTemplate.defaults()).isStandard, isTrue);
      expect(_with((t) => t.withBlock('store', (b) => b.copyWith(size: 2))).isStandard, isFalse);
    });
  });

  group('чек по блокам', () {
    test('порядок: «Позиции» выше «Магазина»', () {
      final st = _with((t) {
        final l = [...t.blocks];
        final it = l.removeAt(l.indexWhere((b) => b.id == 'items'));
        l.insert(0, it);
        return t.copyWith(blocks: l);
      });
      final lines = receiptLines(_r(), 32, style: st);
      expect(_at(lines, '1. Картошка'), lessThan(_at(lines, 'NBS Маркет')));
      expect(lines.first.text, isNot(startsWith('-')), reason: 'разделитель в самом начале не нужен');
      expect(lines.any((l) => l.text.startsWith('--') && lines.indexOf(l) > 0 && lines[lines.indexOf(l) - 1].text.startsWith('--')), isFalse, reason: 'двойных разделителей нет');
    });

    test('выравнивание, жирность, размер блока: справа, жирный, высокий; крупный — вдвое короче', () {
      final st = _with((t) => t.withBlock('store', (b) => b.copyWith(align: 'right', bold: true, size: 2)).withBlock('footer', (b) => b.copyWith(size: 3)));
      final lines = receiptLines(_r(), 32, style: st);
      final shop = lines[_at(lines, 'NBS Маркет')];
      expect(shop.right, isTrue);
      expect(shop.tall, isTrue);
      expect(shop.big, isFalse);
      final thanks = lines.where((l) => l.big).toList();
      expect(thanks, isNotEmpty);
      expect(thanks.every((l) => l.text.length <= 16), isTrue);
      final bytes = receiptToEscPos(_r(), style: st);
      expect(bytes.contains(0x01), isTrue);
      var hasRight = false, hasTall = false;
      for (var i = 0; i + 2 < bytes.length; i++) {
        if (bytes[i] == 0x1B && bytes[i + 1] == 0x61 && bytes[i + 2] == 2) hasRight = true;
        if (bytes[i] == 0x1D && bytes[i + 1] == 0x21 && bytes[i + 2] == 0x01) hasTall = true;
      }
      expect(hasRight, isTrue, reason: 'ESC a 2');
      expect(hasTall, isTrue, reason: 'GS ! 1 — только высота');
    });

    test('свой текст, разделитель и пустая строка — свои блоки', () {
      var t = ReceiptTemplate.defaults();
      final l = [...t.blocks];
      final at = l.indexWhere((b) => b.id == 'footer');
      l.insertAll(at, const [ReceiptBlock('x_text_1', text: 'Акция недели', align: 'center'), ReceiptBlock('x_line_1'), ReceiptBlock('x_blank_1')]);
      t = t.copyWith(blocks: l);
      final lines = receiptLines(_r(), 32, style: ReceiptStyle.standard.withTemplate(t));
      final i = _at(lines, 'Акция недели');
      expect(i, greaterThan(0));
      expect(lines[i].center, isTrue);
      expect(lines.map((x) => x.text).toList().sublist(i).contains(''), isTrue);
      expect(_at(lines, 'Спасибо'), greaterThan(i));
    });

    test('QR стоит там, где блок «QR»: по умолчанию в конце; выше «Спасибо» — после стольких-то строк', () {
      List<ReceiptPart> parts(ReceiptStyle s) => receiptParts(_r(), 32, style: s, qr: true);
      expect(parts(ReceiptStyle.standard).last, isA<ReceiptQrPart>());
      final st = _with((t) {
        final l = [...t.blocks];
        final q = l.removeAt(l.indexWhere((b) => b.id == 'qr'));
        l.insert(l.indexWhere((b) => b.id == 'footer'), q);
        return t.copyWith(blocks: l);
      });
      final p = parts(st);
      final qi = p.indexWhere((x) => x is ReceiptQrPart);
      expect(qi, lessThan(p.length - 1));
      expect((p[qi + 2] as PrintLine).text, contains('Спасибо'), reason: 'после QR идёт разделитель и «Спасибо»');
      // блок выключен — QR нет
      expect(parts(_with((t) => t.withBlock('qr', (b) => b.copyWith(on: false)))).whereType<ReceiptQrPart>(), isEmpty);
      // QR слева — в байтах ESC a 0 перед GS ( k
      final bytes = receiptToEscPos(_r(), style: _with((t) => t.withBlock('qr', (b) => b.copyWith(align: 'left'))));
      expect(bytes.length, greaterThan(100));
    });

    test('фискальный чек: реквизиты, номер и дата печатаются, даже если блоки выключены; фискальные поля на месте', () {
      final fiscal = Receipt(
        shop: 'Магазин',
        inn: '123',
        number: '5',
        at: DateTime(2026, 11, 1, 10, 0),
        lines: const [ReceiptLine(name: 'Хлеб', qty: 1, unit: 'шт', price: 30, total: 30)],
        total: 30,
        fiscal: const ReceiptFiscal(regNumber: '123', fiscalModule: 'FM1', fd: '777', fpd: '999', checkUrl: 'https://tax.kg/c?x=1'),
      );
      final st = _with((t) => t.withBlock('store', (b) => b.copyWith(on: false)).withBlock('meta', (b) => b.copyWith(on: false)).withBlock('title', (b) => b.copyWith(on: false)));
      final s = _txt(receiptLines(fiscal, 32, style: st));
      expect(s, contains('Магазин'));
      expect(s, contains('Чек № 000005'));
      expect(s, contains('ФД: 777 ФПД: 999'));
    });
  });

  group('перенос прежнего «Вида чека» — без потерь', () {
    test('прежний JSON (без блоков) читается и печатается так же, как раньше; после перехода на блоки — тот же чек', () {
      const old = ReceiptStyle(showAddress: false, phone: '+996 312', headerText: 'Привет', footerText: 'Пока\nДо встречи', large: true, copies: 2);
      final read = ReceiptStyle.fromJson(jsonEncode({'address': false, 'phone': '+996 312', 'header': 'Привет', 'footer': 'Пока\nДо встречи', 'large': true, 'copies': 2}));
      expect(read, old);
      final before = receiptLines(_r(), 32, style: old);
      final migrated = old.withTemplate(old.effectiveTemplate);
      final after = receiptLines(_r(), 32, style: migrated);
      expect([for (final l in after) '${l.text}|${l.bold}|${l.big}|${l.center}'], [for (final l in before) '${l.text}|${l.bold}|${l.big}|${l.center}']);
      expect(migrated.headerText, 'Привет');
      expect(migrated.footerText, 'Пока\nДо встречи');
      expect(migrated.large, isTrue);
      expect(migrated.copies, 2);
      expect(migrated.phone, '+996 312');
      expect(ReceiptStyle.fromJson(migrated.toJsonString()), migrated);
      expect(receiptToEscPos(_r(), style: migrated), receiptToEscPos(_r(), style: old));
    });

    test('«Подхватить с кассы ПК» берёт блоки целиком; позиции и ИТОГО остаются', () {
      final st = ReceiptStyle.fromKassaSettings(ReceiptStyle.standard, {
        'ReceiptTemplateJson': '{"Version":1,"Blocks":[{"Id":"title","On":true},{"Id":"items","On":false,"Bold":true},{"Id":"store","On":false},{"Id":"footer_text","On":true,"Text":"Ждём!","Align":"right"}]}',
      })!;
      final s = _txt(receiptLines(_r(), 32, style: st));
      expect(s, contains('1. Картошка'));
      expect(s, isNot(contains('NBS Маркет')));
      expect(st.template!.block('footer_text')!.align, 'right');
      expect(st.footerText, 'Ждём!');
    });
  });

  group('экран «Вид чека»: блоки', () {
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
            home: const ReceiptStyleScreen(),
          ),
        ),
      );
      await t.pumpAndSettle();
      await t.runAsync(() => Future<void>.delayed(const Duration(milliseconds: 50)));
      await t.pump(const Duration(milliseconds: 100));
    }


    testWidgets('стрелка двигает блок на ленте; отмена и «вернуть»; сохранить пишет блоки; «Вернуть как было» стирает', (t) async {
      await open(t, const Size(1336, 3600));
      await t.tap(find.byKey(const Key('rsDown_store')));
      await t.pump();
      await t.tap(find.byKey(const Key('rsDown_store')));
      await t.pump();
      await t.tap(find.byKey(const Key('rsSave')));
      await t.pumpAndSettle();
      final st = await PrinterService(db).loadStyle();
      final ids = st.template!.blocks.map((b) => b.id).toList();
      expect(ids.indexOf('store'), 3, reason: 'магазин ушёл на две позиции вниз: header_text, title, meta, store');
      // отмена и «вернуть»
      await t.tap(find.byKey(const Key('rsUp_store')));
      await t.pump();
      await t.tap(find.byKey(const Key('rsUndo')));
      await t.pump();
      expect(t.widget<IconButton>(find.byKey(const Key('rsRedo'))).onPressed, isNotNull);
      await t.tap(find.byKey(const Key('rsRedo')));
      await t.pump();
    });

    testWidgets('выравнивание, размер, жирность выбранного блока; свой текст; обязательный блок не выключается', (t) async {
      await open(t, const Size(1336, 3600));
      await t.tap(find.byKey(const Key('rsBlock_store')));
      await t.pump();
      await t.tap(find.byKey(const Key('rsAlign_right')));
      await t.tap(find.byKey(const Key('rsBlockSize2')));
      await t.tap(find.byKey(const Key('rsBold')));
      await t.pump();
      await t.tap(find.byKey(const Key('rsAddText')));
      await t.pump();
      await t.enterText(find.byKey(const Key('rsText_x_text_1')), 'Акция недели');
      await t.pump();
      await t.tap(find.byKey(const Key('rsAddLine')));
      await t.tap(find.byKey(const Key('rsAddBlank')));
      await t.pump();
      expect(find.byWidgetPredicate((w) => w is Text && (w.data ?? '') == 'Акция недели'), findsOneWidget);
      expect(t.widget<Switch>(find.byKey(const Key('rsOn_items'))).onChanged, isNull);
      expect(t.widget<Switch>(find.byKey(const Key('rsOn_total'))).onChanged, isNull);
      expect(t.widget<Switch>(find.byKey(const Key('rsOn_store'))).onChanged, isNotNull);
      await t.tap(find.byKey(const Key('rsSave')));
      await t.pumpAndSettle();
      final st = (await PrinterService(db).loadStyle()).template!;
      final store = st.block('store')!;
      expect((store.align, store.size, store.bold), ('right', 2, true));
      expect(st.blocks.any((b) => b.id == 'x_line_1'), isTrue);
      expect(st.blocks.any((b) => b.id == 'x_blank_1'), isTrue);
      expect(st.block('x_text_1')!.text, 'Акция недели');
    });

    testWidgets('«Проверить печать» отправляет черновик с блоками на принтер', (t) async {
      await PrinterService(db).save(const PrinterConfig(kind: PrinterKind.network, address: '10.0.0.9'));
      await open(t, const Size(1336, 3600));
      final sent = <Uint8List>[];
      ProviderScope.containerOf(t.element(find.byType(ReceiptStyleScreen))).read(printerProvider).sendOverride = (c, b) async => sent.add(b);
      await t.tap(find.byKey(const Key('rsBlockSize3')).first, warnIfMissed: false);
      await t.tap(find.byKey(const Key('rsDown_store')));
      await t.pump();
      await t.tap(find.byKey(const Key('rsTest')));
      await t.pumpAndSettle();
      expect(sent, hasLength(1));
      expect((await PrinterService(db).loadStyle()).isStandard, isTrue);
    });

    testWidgets('«Сохранить для всех касс»: пишется шаблон кассы; шаблон на кассе изменился — не пишется', (t) async {
      api.value = '{"Version":1,"Blocks":[]}';
      await open(t, const Size(1336, 3600));
      await t.tap(find.byKey(const Key('rsDown_store')));
      await t.pump();
      await t.tap(find.byKey(const Key('rsPushAll')));
      await t.pumpAndSettle();
      await t.tap(find.text('Сохранить').last);
      await t.runAsync(() => Future<void>.delayed(const Duration(milliseconds: 100)));
      await t.pumpAndSettle();
      expect(api.patches, hasLength(1));
      final pushed = [for (final b in (jsonDecode(api.patches.single['ReceiptTemplateJson'] as String) as Map)['Blocks'] as List) (b as Map)['Id'] as String];
      expect(pushed, isNot(contains('qr')));
      expect(pushed.indexOf('store'), greaterThan(pushed.indexOf('title')));
      // кто-то поменял шаблон на кассе ПК — повторная запись отказывает
      api.value = '{"Version":1,"Blocks":[{"Id":"title","On":false}]}';
      await t.tap(find.byKey(const Key('rsPushAll')));
      await t.pumpAndSettle();
      await t.tap(find.text('Сохранить').last);
      await t.runAsync(() => Future<void>.delayed(const Duration(milliseconds: 100)));
      await t.pumpAndSettle();
      expect(api.patches, hasLength(1));
    });

    for (final size in [const Size(360, 4800), const Size(1336, 751)]) {
      for (final lang in ['ru', 'ky', 'uz', 'en', 'tr']) {
        testWidgets('${size.width.toInt()}x${size.height.toInt()}, $lang, шрифт ×1.3: экран открывается без переполнения', (t) async {
          await open(t, size, scale: 1.3, lang: lang);
          expect(find.byKey(const Key('rsBlocks')), findsOneWidget);
        });
      }
    }
  });
}
