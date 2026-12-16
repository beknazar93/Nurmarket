// 2026-12-13: «высокие» размеры 360x3000 и 1336x2400 сделаны выше (4800 и 3600) — после редактора блоков экран «Вид чека» длиннее.
// 2026-12-13 («Вид чека» и «Печать штрихкодов» мобилки): раскладка на телефоне 360 dp и на терминале 1336×751 dp при 5 языках и крупном шрифте — без переполнения
// и налезания полей; живой предпросмотр; сохранение и «Вернуть как было»; поиск, количество копий, предупреждение о большом тираже, ход и отмена печати.
import 'dart:typed_data';

import 'package:drift/drift.dart' show Value;
import 'package:drift/native.dart';
import 'package:flutter/material.dart';
import 'package:flutter/services.dart' show FontLoader, rootBundle;
import 'package:flutter_localizations/flutter_localizations.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:nurmarket/core/api/api_client.dart';
import 'package:nurmarket/core/api/session_store.dart';
import 'package:nurmarket/core/db/database.dart';
import 'package:nurmarket/core/print/label_designs.dart';
import 'package:nurmarket/core/print/label_print.dart';
import 'package:nurmarket/core/print/label_render.dart';
import 'package:nurmarket/core/print/printer_service.dart';
import 'package:nurmarket/core/providers.dart';
import 'package:nurmarket/core/theme/theme.dart';
import 'package:nurmarket/features/profile/printer_settings.dart';
import 'package:nurmarket/features/profile/receipt_style_screen.dart';
import 'package:nurmarket/features/stock/label_print_screen.dart';
import 'package:nurmarket/l10n/app_localizations.dart';

class _Api extends ApiClient {
  _Api() : super(SessionStore());
  @override
  Future<dynamic> get(String path, {Map<String, dynamic>? query, Duration? timeout}) async => throw ApiException('Нет связи с сервером.');
}

Session _session({bool owner = true}) => Session(
  email: 'o@x.kg',
  access: 'a',
  refresh: 'r',
  userId: 'u',
  userName: 'Айгерим Токтогулова',
  role: owner ? 'owner' : 'cashier',
  isOwner: owner,
  companyName: 'Магазин «Нур» очень длинное название компании',
  companyAddress: 'г. Бишкек, ул. Бишкек имени кого-то, дом 95, офис 12',
  companyInn: '01234567891011',
  cashboxId: 'b',
  cashboxName: 'Касса 1',
  perms: owner ? null : const ['can_view_products'],
);

class _Owner extends SessionController {
  @override
  Session? build() => _session();
}

class _Cashier extends SessionController {
  @override
  Session? build() => _session(owner: false);
}

class _NoProducts extends SessionController {
  @override
  Session? build() => Session(email: 'c@x.kg', access: 'a', refresh: 'r', userId: 'c', userName: 'Кассир', role: 'cashier', cashboxId: 'b', perms: const ['can_view_sales']);
}

Future<void> _fonts() async {
  final m = FontLoader('Montserrat');
  for (final w in ['Regular', 'Medium', 'SemiBold', 'Bold', 'ExtraBold']) {
    m.addFont(rootBundle.load('assets/fonts/Montserrat-$w.ttf'));
  }
  await m.load();
}

const _sizes = <String, Size>{'1336x751': Size(1336, 751), '360x780': Size(360, 780), '360x3000': Size(360, 4800), '1336x2400': Size(1336, 3600)};
const _langs = ['ru', 'ky', 'uz', 'en', 'tr'];

void main() {
  late AppDatabase db;
  setUpAll(() async {
    TestWidgetsFlutterBinding.ensureInitialized();
    await _fonts();
  });
  setUp(() async {
    db = AppDatabase(NativeDatabase.memory());
    await db.replaceProducts([
      for (var i = 0; i < 6; i++)
        ProductsCompanion.insert(
          id: 'p$i',
          name: 'Очень длинное название товара для проверки переноса строк №$i',
          price: const Value(1285),
          quantity: const Value(12),
          barcode: Value(i == 5 ? '' : '48700011122${i.toString().padLeft(2, '0')}'),
          searchKey: Value('очень длинное название товара $i'),
        ),
    ]);
  });
  tearDown(() => db.close());

  Future<void> open(WidgetTester t, Widget home, Size size, double scale, String lang, {bool owner = true, bool noProducts = false, LabelPrintService? labels, PrinterConfig? printer}) async {
    t.view.physicalSize = size * 2;
    t.view.devicePixelRatio = 2.0;
    t.view.display.size = size * 2;
    t.view.display.devicePixelRatio = 2.0;
    t.platformDispatcher.textScaleFactorTestValue = scale;
    final prev = FlutterError.onError;
    FlutterError.onError = (d) {
      if (d.exceptionAsString().contains('not supported by all of its localization delegates')) return;
      prev?.call(d);
    };
    addTearDown(() {
      FlutterError.onError = prev;
      t.view.resetPhysicalSize();
      t.view.resetDevicePixelRatio();
      t.view.display.reset();
      t.platformDispatcher.clearTextScaleFactorTestValue();
    });
    if (printer != null) await PrinterService(db).save(printer);
    await t.pumpWidget(
      ProviderScope(
        overrides: [
          databaseProvider.overrideWithValue(db),
          apiProvider.overrideWithValue(_Api()),
          sessionProvider.overrideWith(noProducts ? _NoProducts.new : (owner ? _Owner.new : _Cashier.new)),
          if (labels != null) labelPrintServiceProvider.overrideWithValue(labels),
        ],
        child: MaterialApp(
          theme: buildTheme(dark: false),
          locale: Locale(lang),
          supportedLocales: AppLocalizations.supportedLocales,
          localizationsDelegates: const [AppLocalizations.delegate, GlobalMaterialLocalizations.delegate, GlobalWidgetsLocalizations.delegate, GlobalCupertinoLocalizations.delegate],
          home: home,
        ),
      ),
    );
    await t.pumpAndSettle();
    for (var k = 0; k < 3; k++) {
      await t.runAsync(() => Future<void>.delayed(const Duration(milliseconds: 30)));
      await t.pump(const Duration(milliseconds: 100));
    }
  }

  void noOverlap(WidgetTester t, List<Key> keys) {
    final rects = [for (final k in keys) t.getRect(find.byKey(k))];
    for (var i = 0; i < rects.length; i++) {
      for (var j = i + 1; j < rects.length; j++) {
        final inter = rects[i].intersect(rects[j]);
        expect(inter.width > 0.5 && inter.height > 0.5, isFalse, reason: '${keys[i]} налезает на ${keys[j]}: ${rects[i]} / ${rects[j]}');
      }
    }
  }

  group('«Вид чека»: раскладка', () {
    for (final size in ['360x780', '360x3000', '1336x751', '1336x2400']) {
      for (final lang in _langs) {
        for (final scale in [1.0, 1.3]) {
          testWidgets('$size, $lang, шрифт ×$scale: без переполнения и налезания', (t) async {
            await open(t, const ReceiptStyleScreen(), _sizes[size]!, scale, lang);
            expect(find.byKey(const Key('receiptPaper58')), findsOneWidget);
            expect(find.byKey(const Key('rsTest')), findsOneWidget);
            if (size.endsWith('3000') || size.endsWith('2400')) {
              noOverlap(t, const [Key('rsPhone'), Key('rsHeader'), Key('rsFooter')]);
              noOverlap(t, const [Key('rsShop'), Key('rsAddress'), Key('rsCashier'), Key('rsCashbox'), Key('rsNumber'), Key('rsDate'), Key('rsArticle'), Key('rsDiscounts'), Key('rsClient'), Key('rsQr')]);
              noOverlap(t, const [Key('rsSizeNormal'), Key('rsSizeLarge')]);
              noOverlap(t, const [Key('rsFromKassa'), Key('rsReset')]);
            }
            // кнопки внизу видны и не налезают
            noOverlap(t, const [Key('rsTest'), Key('rsSave')]);
            final screen = t.view.physicalSize / 2;
            for (final k in const [Key('rsTest'), Key('rsSave')]) {
              final r = t.getRect(find.byKey(k));
              expect(r.left >= 0 && r.right <= screen.width && r.bottom <= screen.height, isTrue, reason: '$k вне экрана: $r');
            }
          });
        }
      }
    }

    testWidgets('лента 80 мм и «крупный» тоже влезают на телефон', (t) async {
      await open(t, const ReceiptStyleScreen(), _sizes['360x3000']!, 1.3, 'ru');
      await t.tap(find.byKey(const Key('rsPaper80')));
      await t.tap(find.byKey(const Key('rsSizeLarge')));
      await t.pumpAndSettle();
      expect(find.byKey(const Key('receiptPaper80')), findsOneWidget);
      final paper = t.getRect(find.byKey(const Key('receiptPaper80')));
      expect(paper.right <= 360, isTrue, reason: 'лента не шире экрана: $paper');
    });
  });

  group('«Вид чека»: работа', () {
    testWidgets('переключатель сразу меняет предпросмотр, «Сохранить» пишет вид, «Вернуть как было» стирает', (t) async {
      await open(t, const ReceiptStyleScreen(), _sizes['360x3000']!, 1.0, 'ru');
      bool hasText(String s) => find.byWidgetPredicate((w) => w is Text && (w.data ?? '').contains(s)).evaluate().isNotEmpty;
      expect(hasText('Бишкек'), isTrue);
      expect(hasText('Покупатель: Айгерим'), isTrue);
      await t.tap(find.byKey(const Key('rsAddress')));
      await t.pump();
      await t.tap(find.byKey(const Key('rsClient')));
      await t.pump();
      expect(hasText('Бишкек'), isFalse);
      expect(hasText('Покупатель: Айгерим'), isFalse);
      expect(hasText('ИТОГО'), isTrue, reason: 'ИТОГО скрыть нельзя');
      // свой текст сверху и копии
      await t.enterText(find.byKey(const Key('rsHeader')), 'Добро пожаловать!');
      await t.tap(find.byKey(const Key('rsCopies2')));
      await t.pump();
      expect(hasText('Добро пожаловать!'), isTrue);
      await t.tap(find.byKey(const Key('rsSave')));
      await t.pumpAndSettle();
      final st = await PrinterService(db).loadStyle();
      expect(st.showAddress, isFalse);
      expect(st.showClient, isFalse);
      expect(st.headerText, 'Добро пожаловать!');
      expect(st.copies, 2);
      // заново открыть — вид сохранился
      await open(t, const ReceiptStyleScreen(), _sizes['360x3000']!, 1.0, 'ru');
      expect(find.byKey(const Key('rsAddress')), findsOneWidget);
      expect(t.widget<SwitchListTile>(find.byKey(const Key('rsAddress'))).value, isFalse);
      // вернуть как было
      await t.tap(find.byKey(const Key('rsReset')));
      await t.pumpAndSettle();
      await t.tap(find.text('Вернуть').last);
      await t.pumpAndSettle();
      expect((await PrinterService(db).loadStyle()).isStandard, isTrue);
      expect(await db.getSetting('printer.receiptStyle'), '');
    });

    testWidgets('«Проверить печать»: образец уходит на принтер с ЧЕРНОВИКОМ вида, не сохраняя его', (t) async {
      final sent = <Uint8List>[];
      await open(t, const ReceiptStyleScreen(), _sizes['360x3000']!, 1.0, 'ru', printer: const PrinterConfig(kind: PrinterKind.network, address: '10.0.0.9'));
      final printers = ProviderScope.containerOf(t.element(find.byType(ReceiptStyleScreen))).read(printerProvider);
      printers.sendOverride = (c, b) async => sent.add(b);
      await t.tap(find.byKey(const Key('rsCopies3')));
      await t.pump();
      await t.tap(find.byKey(const Key('rsTest')));
      await t.pumpAndSettle();
      expect(sent, hasLength(1));
      var cuts = 0;
      final b = sent.single;
      for (var i = 0; i + 3 < b.length; i++) {
        if (b[i] == 0x1D && b[i + 1] == 0x56 && b[i + 2] == 0x42) cuts++;
      }
      expect(cuts, 3);
      expect((await printers.loadStyle()).isStandard, isTrue, reason: 'пробная печать вид не сохраняет');
    });

    testWidgets('кассир: можно посмотреть и проверить печать, менять и сохранять нельзя', (t) async {
      await open(t, const ReceiptStyleScreen(), _sizes['360x3000']!, 1.0, 'ru', owner: false);
      expect(find.byKey(const Key('rsSave')), findsNothing);
      expect(find.byKey(const Key('rsReset')), findsNothing);
      expect(t.widget<SwitchListTile>(find.byKey(const Key('rsAddress'))).onChanged, isNull);
      expect(find.byKey(const Key('rsTest')), findsOneWidget);
    });

    testWidgets('вход «Вид чека» и «Печать штрихкодов» есть на экране «Принтер чеков»', (t) async {
      await open(t, const PrinterSettingsScreen(), _sizes['360x780']!, 1.0, 'ru');
      expect(find.byKey(const Key('prnOpenStyle')), findsOneWidget);
      expect(find.byKey(const Key('prnOpenLabels')), findsOneWidget);
      await t.tap(find.byKey(const Key('prnOpenStyle')));
      await t.pumpAndSettle();
      expect(find.byType(ReceiptStyleScreen), findsOneWidget);
    });
  });

  group('«Печать штрихкодов»: раскладка', () {
    const items = [
      LabelItem(name: 'Очень длинное название товара для проверки переноса строк №1', code: '4870001159955', price: 1285, currency: 'сом'),
      LabelItem(name: 'Без кода', code: ''),
    ];
    for (final size in ['360x780', '360x3000', '1336x751', '1336x2400']) {
      for (final lang in _langs) {
        for (final scale in [1.0, 1.3]) {
          testWidgets('$size, $lang, шрифт ×$scale: без переполнения и налезания', (t) async {
            await open(t, const LabelPrintScreen(initial: items), _sizes[size]!, scale, lang);
            expect(find.byKey(const Key('lpSearch')), findsOneWidget);
            noOverlap(t, const [Key('lpSearch'), Key('lpScan')]);
            if (size.endsWith('3000') || size.endsWith('2400')) {
              noOverlap(t, const [Key('lpItem0'), Key('lpItem1')]);
              noOverlap(t, const [Key('lpMinus0'), Key('lpCopies0'), Key('lpPlus0'), Key('lpRemove0')]);
              noOverlap(t, const [Key('lpName'), Key('lpPrice'), Key('lpCode'), Key('lpArticle')]);
              // принтер этикеток, размеры, предпросмотр
              await t.tap(find.byKey(const Key('lpTargetTspl')));
              await t.pumpAndSettle();
              await t.tap(find.byKey(const Key('lpKindnetwork')));
              await t.tap(find.byKey(const Key('lpSizeCustom')));
              await t.pumpAndSettle();
              noOverlap(t, const [Key('lpIp'), Key('lpPort')]);
              noOverlap(t, const [Key('lpW'), Key('lpH')]);
              noOverlap(t, const [Key('lpSize58×40'), Key('lpSize43×25'), Key('lpSize40×30'), Key('lpSize30×20'), Key('lpSizeCustom')]);
              expect(find.byKey(const Key('lpPreview')), findsOneWidget);
            }
            final r = t.getRect(find.byKey(const Key('lpPrint')));
            final screen = t.view.physicalSize / 2;
            expect(r.right <= screen.width && r.bottom <= screen.height && r.left >= 0, isTrue, reason: 'кнопка «Напечатать» вне экрана: $r');
          });
        }
      }
    }

    testWidgets('нет доступа к товарам — понятное сообщение вместо экрана', (t) async {
      await open(t, const LabelPrintScreen(), _sizes['360x780']!, 1.0, 'ru', noProducts: true);
      expect(find.byKey(const Key('lpSearch')), findsNothing);
      expect(find.textContaining('доступ к товарам'), findsOneWidget);
    });

    testWidgets('кассир с доступом к товарам — экран открыт', (t) async {
      await open(t, const LabelPrintScreen(), _sizes['360x780']!, 1.0, 'ru', owner: false);
      expect(find.byKey(const Key('lpSearch')), findsOneWidget);
    });
  });

  group('«Печать штрихкодов»: работа', () {
    late LabelPrintService svc;
    final sent = <Uint8List>[];
    setUp(() {
      sent.clear();
      svc = LabelPrintService(db, PrinterService(db));
      svc.sendOverride = (c, b) async => sent.add(b);
    });

    Future<void> chooseTspl(WidgetTester t) async {
      await svc.saveConfig(const LabelPrintConfig(target: LabelTarget.tspl, kind: PrinterKind.network, address: '10.0.0.7'));
    }

    testWidgets('поиск → в список → копии +/− → печать на принтер этикеток', (t) async {
      await chooseTspl(t);
      await open(t, const LabelPrintScreen(), _sizes['360x3000']!, 1.0, 'ru', labels: svc);
      await t.enterText(find.byKey(const Key('lpSearch')), 'название товара 2');
      await t.pump(const Duration(milliseconds: 400));
      await t.runAsync(() => Future<void>.delayed(const Duration(milliseconds: 100)));
      await t.pump();
      await t.tap(find.byKey(const Key('lpFound_p2')));
      await t.pump();
      expect(find.byKey(const Key('lpItem0')), findsOneWidget);
      await t.tap(find.byKey(const Key('lpPlus0')));
      await t.tap(find.byKey(const Key('lpPlus0')));
      await t.pump();
      expect(t.widget<Text>(find.byKey(const Key('lpCopies0'))).data, '3');
      await t.tap(find.byKey(const Key('lpMinus0')));
      await t.pump();
      expect(t.widget<Text>(find.byKey(const Key('lpCopies0'))).data, '2');
      expect(find.text('Напечатать (2)'), findsOneWidget);
      await t.runAsync(() async {
        await t.tap(find.byKey(const Key('lpPrint')));
        await Future<void>.delayed(const Duration(milliseconds: 600));
      });
      await t.pumpAndSettle();
      expect(sent, hasLength(1));
      expect(String.fromCharCodes(sent.single.take(40)), contains('SIZE 58 mm,40 mm'));
      expect(find.byKey(const Key('lpNote')), findsOneWidget);
      expect(t.widget<Text>(find.byKey(const Key('lpNote'))).data, contains('2'));
    });

    // 2026-12-16 (как в вебе): «Добавить все найденные», «Сколько на товар», готовый ценник 58×38 сразу для печати.
    testWidgets('все найденные → «По остатку» (по 12) → «По одной» → ценник «Классика» печатается 58×38', (t) async {
      await chooseTspl(t);
      await open(t, const LabelPrintScreen(), _sizes['360x3000']!, 1.0, 'ru', labels: svc);
      await t.enterText(find.byKey(const Key('lpSearch')), 'название товара');
      await t.pump(const Duration(milliseconds: 400));
      await t.runAsync(() => Future<void>.delayed(const Duration(milliseconds: 100)));
      await t.pump();
      await t.tap(find.byKey(const Key('lpAddAll')));
      await t.pump();
      expect(find.byKey(const Key('lpItem5')), findsOneWidget);
      noOverlap(t, const [Key('lpQtyone'), Key('lpQtystock'), Key('lpQtymanual')]);
      await t.tap(find.byKey(const Key('lpQtystock')));
      await t.pump();
      expect(t.widget<Text>(find.byKey(const Key('lpCopies0'))).data, '12');
      expect(find.text('Напечатать (60)'), findsOneWidget, reason: '5 товаров со штрихкодом по 12');
      await t.tap(find.byKey(const Key('lpQtyone')));
      await t.pump();
      expect(find.text('Напечатать (5)'), findsOneWidget);
      await t.ensureVisible(find.byKey(const Key('lpPreset_web_classic')));
      await t.tap(find.byKey(const Key('lpPreset_web_classic')));
      await t.pumpAndSettle();
      expect(await LabelDesignsStore(db).selectedName(), 'preset:web_classic');
      await t.runAsync(() async {
        await t.tap(find.byKey(const Key('lpPrint')));
        await Future<void>.delayed(const Duration(milliseconds: 1500));
      });
      await t.pumpAndSettle();
      expect(sent, isNotEmpty);
      expect(String.fromCharCodes(sent.first.take(40)), contains('SIZE 58 mm,38 mm'));
    });

    testWidgets('товар без штрихкода: подпись «не напечатается»; печать только таких — сообщение, на принтер ничего не уходит', (t) async {
      await chooseTspl(t);
      await open(t, const LabelPrintScreen(initial: [LabelItem(name: 'Без кода', code: '')]), _sizes['360x3000']!, 1.0, 'ru', labels: svc);
      expect(find.textContaining('не напечатается'), findsOneWidget);
      await t.tap(find.byKey(const Key('lpPrint')));
      await t.pumpAndSettle();
      expect(sent, isEmpty);
      expect(find.textContaining('нет штрихкода'), findsWidgets);
    });

    testWidgets('большой тираж: перед печатью вопрос «Напечатать N этикеток?»; «Нет» — ничего не уходит', (t) async {
      await chooseTspl(t);
      await open(t, LabelPrintScreen(initial: [const LabelItem(name: 'Товар', code: '4870001159955').withCopies(99), const LabelItem(name: 'Товар 2', code: '96385074').withCopies(5)]), _sizes['360x3000']!, 1.0, 'ru', labels: svc);
      await t.tap(find.byKey(const Key('lpPrint')));
      await t.pumpAndSettle();
      expect(find.text('Напечатать 104 этикеток?'), findsOneWidget);
      await t.tap(find.text('Отмена').last);
      await t.pumpAndSettle();
      expect(sent, isEmpty);
    });

    testWidgets('принтер этикеток не выбран — подсказка, печати нет', (t) async {
      await open(t, const LabelPrintScreen(initial: [LabelItem(name: 'Товар', code: '4870001159955')]), _sizes['360x3000']!, 1.0, 'ru', labels: svc);
      await t.tap(find.byKey(const Key('lpTargetTspl')));
      await t.pumpAndSettle();
      await t.tap(find.byKey(const Key('lpPrint')));
      await t.pumpAndSettle();
      expect(find.text('Выберите принтер этикеток'), findsOneWidget);
      expect(sent, isEmpty);
    });

    testWidgets('«Отмена» во время печати останавливает после текущей части; остаток остаётся в списке', (t) async {
      await chooseTspl(t);
      svc.sendOverride = (c, b) async {
        sent.add(b);
        await Future<void>.delayed(const Duration(milliseconds: 150));
      };
      await open(t, LabelPrintScreen(initial: [const LabelItem(name: 'Товар', code: '4870001159955').withCopies(60)]), _sizes['360x3000']!, 1.0, 'ru', labels: svc);
      await t.runAsync(() async {
        await t.tap(find.byKey(const Key('lpPrint')));
        await t.pump(const Duration(milliseconds: 100));
        await Future<void>.delayed(const Duration(milliseconds: 60));
        await t.pump();
        expect(find.byKey(const Key('lpCancel')), findsOneWidget);
        await t.tap(find.byKey(const Key('lpCancel')));
        await Future<void>.delayed(const Duration(milliseconds: 600));
      });
      await t.pumpAndSettle();
      expect(sent, hasLength(1), reason: 'вторая часть (10 копий) не ушла');
      expect(t.widget<Text>(find.byKey(const Key('lpCopies0'))).data, '10');
      expect(find.textContaining('Остановлено'), findsOneWidget);
    });
  });
}
