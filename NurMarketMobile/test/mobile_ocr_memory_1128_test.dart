// 2026-11-28 (пакет «Мобилка: автозапчасти и продажи», решения владельца А/Б/В/Г + «поставщики без интернета»):
// А — кандидаты номера детали из текста распознавания (ML Kit подменён), лист выбора, ИИ как запасной путь, отказ камеры, нет интернета;
// Б — память деталей/прайсов (запись, чтение, срок, лимит, очистка, тихий откат при 404/403/без связи), миграция схемы 10 → 11;
// В — плашка «Найдено» в приёмке и создание детали с номером; Г — поиск чека по номеру и по QR, поля онлайн-чека;
// поставщики офлайн — копия в базе телефона. Сервер и сеть не трогаются: подставной API, база в памяти.
import 'package:drift/drift.dart' show Value;
import 'package:drift/native.dart';
import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:flutter_localizations/flutter_localizations.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_riverpod/misc.dart' show Override;
import 'package:flutter_test/flutter_test.dart';
import 'package:nurmarket/core/ai/vision.dart';
import 'package:nurmarket/core/api/api_client.dart';
import 'package:nurmarket/core/api/session_store.dart';
import 'package:nurmarket/core/ai/assistant/knowledge_tools.dart';
import 'package:nurmarket/core/catalog/auto_part.dart';
import 'package:nurmarket/core/invoice/invoice_match.dart' show fetchSuppliers;
import 'package:nurmarket/core/catalog/part_memory.dart';
import 'package:nurmarket/core/catalog/part_ocr.dart';
import 'package:nurmarket/core/db/database.dart';
import 'package:nurmarket/core/providers.dart';
import 'package:nurmarket/core/shop_mode.dart';
import 'package:nurmarket/core/sync/supplier_cache.dart';
import 'package:nurmarket/core/theme/theme.dart';
import 'package:nurmarket/features/admin/admin_receive.dart';
import 'package:nurmarket/features/checks/check_lookup.dart';
import 'package:nurmarket/features/checks/checks_screen.dart';
import 'package:nurmarket/features/admin/analytics.dart' show noncashKey;
import 'package:nurmarket/features/ops/ops_screens.dart' show bonusReturnPreview;
import 'package:nurmarket/features/payment/sales_repository.dart';
import 'package:nurmarket/features/sale/cart.dart';
import 'package:nurmarket/features/receipt/receipt.dart';
import 'package:nurmarket/features/stock/part_lookup.dart';
import 'package:nurmarket/features/stock/part_photo.dart';
import 'package:nurmarket/l10n/app_localizations.dart';

class _Api extends ApiClient {
  _Api(this.handler, {String email = 'a@b.kg'}) : super(SessionStore()) {
    attach(Session(email: email, access: 'a', refresh: 'r', userId: 'u1', cashboxId: 'box1', cashboxName: 'Касса'));
  }
  Future<dynamic> Function(String m, String p, Object? b, Map<String, dynamic>? q) handler;
  final calls = <String>[];
  final bodies = <Object?>[];
  Future<dynamic> _h(String m, String p, Object? b, [Map<String, dynamic>? q]) {
    calls.add('$m $p');
    bodies.add(b);
    return handler(m, p, b, q);
  }

  @override
  Future<dynamic> get(String path, {Map<String, dynamic>? query, Duration? timeout}) => _h('GET', path, null, query);
  @override
  Future<dynamic> post(String path, {Object? body, Map<String, String>? headers, Duration? timeout}) => _h('POST', path, body);
  @override
  Future<dynamic> patch(String path, {Object? body}) => _h('PATCH', path, body);
}

class _FakeReader implements PartTextReader {
  String text;
  _FakeReader(this.text);
  @override
  Future<String> read(String imagePath) async => text;
  @override
  Future<void> close() async {}
}

Widget _app(Widget home, {List<Override> overrides = const []}) => ProviderScope(
  overrides: overrides,
  child: MaterialApp(
    theme: buildTheme(dark: false),
    locale: const Locale('ru'),
    supportedLocales: AppLocalizations.supportedLocales,
    localizationsDelegates: const [AppLocalizations.delegate, GlobalMaterialLocalizations.delegate, GlobalWidgetsLocalizations.delegate, GlobalCupertinoLocalizations.delegate],
    home: Scaffold(body: home),
  ),
);

void main() {
  // ------------------------------------------------------------------ А: распознавание номера
  group('А: кандидаты номера детали из текста распознавания', () {
    const box = 'BOSCH\n0 986 452 041\nMFG 07/29/2026 EXP 07/29/2031\nLOT BO2026\n4006381333931\nOEM: 04465-0K090\nCZ-031X\nMade in Germany';

    test('номера найдены, даты, партия, штрихкод EAN и слова отброшены', () {
      final c = PartOcr.candidates(box).map((x) => x.text).toList();
      expect(c, contains('04465-0K090'));
      expect(c, contains('CZ-031X'));
      expect(c, contains('0 986 452 041'));
      expect(c.any((x) => x.contains('2026') || x.contains('2031')), isFalse, reason: 'даты MFG/EXP и партия BO2026');
      expect(c, isNot(contains('4006381333931')), reason: 'штрихкод EAN-13 с верной контрольной цифрой');
      expect(c, isNot(contains('BOSCH')));
      expect(c.first, '04465-0K090', reason: 'номер после «OEM:» — первым');
    });

    test('длина 5–20 после очистки, нормализация как у поиска (PartNumbers.norm)', () {
      expect(PartOcr.candidates('A12'), isEmpty, reason: 'короче 5 знаков');
      expect(PartOcr.candidates('X123456789012345678901'), isEmpty, reason: 'длиннее 20');
      final c = PartOcr.candidates('W 712/75 W712/75').single;
      expect(c.norm, 'W71275');
      expect(PartOcr.candidates('11111'), isEmpty, reason: 'одни и те же знаки');
    });

    test('номера от ИИ проходят тот же фильтр, порядок ИИ сохраняется', () {
      final c = PartOcr.fromList(['0986452041', '07/29/2026', '4006381333931', 'cz-031x', '0986-452-041']);
      expect(c.map((x) => x.text), ['0986452041', 'CZ-031X']);
    });

    test('ответ ИИ про номер: JSON, мусор, одна строка вместо списка', () {
      final r = VisionService.parsePartJson('```json {"numbers": ["CZ-031X", ""], "brand": "Mann", "name": "Фильтр"} ```');
      expect(r.numbers, ['CZ-031X']);
      expect(r.brand, 'Mann');
      expect(VisionService.parsePartJson('не json').numbers, isEmpty);
      expect(VisionService.parsePartJson('{"number": "W712"}').numbers, ['W712']);
    });

    test('отказ в доступе к камере и «нет интернета» узнаются', () {
      expect(isCameraDenied(PlatformException(code: 'camera_access_denied')), isTrue);
      expect(isCameraDenied(PlatformException(code: 'no_available_camera')), isFalse);
      expect(isOfflineAiError(const VisionException('нет связи с интернетом')), isTrue);
      expect(isOfflineAiError(const VisionException('ключ не подошёл')), isFalse);
    });

    Future<PartPhotoResult?> openSheet(WidgetTester t, {required _FakeReader reader, Future<({List<String> numbers, String brand, String name})> Function(String)? ai}) async {
      PartPhotoResult? result;
      await t.pumpWidget(
        _app(
          Builder(builder: (c) => TextButton(onPressed: () async => result = await showPartPhotoSheet(c, 'shot.jpg'), child: const Text('go'))),
          overrides: [
            partTextReaderProvider.overrideWithValue(reader),
            if (ai != null) partAiReaderProvider.overrideWithValue(ai),
          ],
        ),
      );
      await t.tap(find.text('go'));
      await t.pumpAndSettle();
      return result;
    }

    testWidgets('лист: кандидаты с телефона, нажатие возвращает номер', (t) async {
      PartPhotoResult? result;
      await t.pumpWidget(
        _app(
          Builder(builder: (c) => TextButton(onPressed: () async => result = await showPartPhotoSheet(c, 'shot.jpg'), child: const Text('go'))),
          overrides: [partTextReaderProvider.overrideWithValue(_FakeReader(box))],
        ),
      );
      await t.tap(find.text('go'));
      await t.pumpAndSettle();
      expect(find.text('Выберите номер детали'), findsOneWidget);
      expect(find.byKey(const Key('ocrCand_044650K090')), findsOneWidget);
      await t.tap(find.byKey(const Key('ocrCand_044650K090')));
      await t.pumpAndSettle();
      expect(result?.number, '04465-0K090');
    });

    testWidgets('пусто на телефоне → «не нашлось», «Распознать точнее (ИИ)» → номера и марка от ИИ', (t) async {
      await openSheet(t, reader: _FakeReader('Made in China'), ai: (_) async => (numbers: ['W712/75'], brand: 'Mann', name: 'Фильтр масляный'));
      expect(find.byKey(const Key('ocrNone')), findsOneWidget);
      await t.tap(find.byKey(const Key('ocrMore')));
      await t.pumpAndSettle();
      expect(find.byKey(const Key('ocrCand_W71275')), findsOneWidget);
      expect(find.text('ИИ: Фильтр масляный · Mann'), findsOneWidget);
    });

    testWidgets('ИИ без интернета — понятный текст, а не ошибка Google', (t) async {
      await openSheet(t, reader: _FakeReader(''), ai: (_) async => throw const VisionException('нет связи с интернетом'));
      await t.tap(find.byKey(const Key('ocrMore')));
      await t.pumpAndSettle();
      expect(find.textContaining('Нет интернета'), findsOneWidget);
      expect(find.byKey(const Key('ocrMore')), findsOneWidget, reason: 'можно повторить, когда связь вернётся');
    });
  });

  // ------------------------------------------------------------------ Б: память деталей и прайсов
  group('Б: память деталей по номеру', () {
    late AppDatabase db;
    var now = DateTime(2026, 11, 28, 12);
    setUp(() {
      db = AppDatabase(NativeDatabase.memory());
      now = DateTime(2026, 11, 28, 12);
      PartMemory.resetForTest();
    });
    tearDown(() => db.close());

    test('запись и чтение: номер в любом написании, своё первым; срок 30 суток; очистка', () async {
      final mem = PartMemory(db, null, () => now);
      await mem.save('0986-452-041', const [PartRefHit(source: 'catalog', name: 'Фильтр масляный', brand: 'Bosch')]);
      await mem.remember('0 986 452 041', name: 'Фильтр Bosch', brand: 'Bosch');
      final hits = await mem.cached('0986452041');
      expect(hits.map((h) => h.source), ['own', 'catalog']);
      expect(hits.first.number, '0 986 452 041', reason: 'номер как напечатан');
      now = now.add(const Duration(days: 31));
      expect(await mem.cached('0986452041'), isEmpty, reason: 'старше 30 суток не показывается');
      await mem.prune();
      expect(await db.select(db.partRefs).get(), isEmpty, reason: 'и удаляется');
      await mem.remember('CZ-031', name: 'Фильтр');
      await mem.clear();
      expect(await mem.cached('CZ031'), isEmpty);
    });

    test('лимит строк: лишние самые старые удаляются', () async {
      final mem = PartMemory(db, null, () => now);
      for (var i = 0; i < PartMemory.maxRows + 5; i++) {
        now = now.add(const Duration(seconds: 1));
        await mem.save('AB${10000 + i}', [PartRefHit(source: 'own', name: 'Деталь $i')]);
      }
      await mem.prune();
      final rows = await db.select(db.partRefs).get();
      expect(rows.length, PartMemory.maxRows);
      expect(rows.any((r) => r.number == 'AB10000'), isFalse, reason: 'первая (самая старая) удалена');
    });

    test('сервер: справочник записывается; прайсов нет (404) — тихо и больше не спрашиваем; повтор за сутки — без сервера', () async {
      final api = _Api((m, p, b, q) async {
        if (p.contains('part-catalog')) {
          return {
            'results': [
              {'number': '0986-452-041', 'name': 'Фильтр масляный', 'brand': {'name': 'Bosch'}},
              {'number': 'OTHER1', 'name': 'Чужая деталь'}, // сервер мог проигнорировать номер — отбрасывается
            ],
          };
        }
        throw ApiException('нет', status: 404);
      });
      final mem = PartMemory(db, api, () => now);
      final hits = await mem.lookup('0986452041');
      expect(hits.single.info, 'Фильтр масляный · Bosch');
      expect(PartMemory.serverLacksPrices, isTrue);
      final before = api.calls.length;
      final again = await mem.lookup('0986-452-041');
      expect(again.single.name, 'Фильтр масляный');
      expect(api.calls.length, before, reason: 'спрашивали меньше суток назад — только память, мгновенно');
    });

    test('без связи и при 403 — тихо, из памяти; прайс поставщика с ценой', () async {
      final mem0 = PartMemory(db, null, () => now);
      await mem0.save('CZ-031', const [PartRefHit(source: 'supplier', name: 'Фильтр', supplier: 'Автомир', price: 1200)]);
      final offline = _Api((m, p, b, q) async => throw ApiException('нет связи'));
      final hits = await PartMemory(db, offline, () => now).lookup('CZ031');
      expect(hits.single.price, 1200);
      expect(hits.single.supplier, 'Автомир');
      final denied = _Api((m, p, b, q) async => throw ApiException('нет права', status: 403));
      expect((await PartMemory(db, denied, () => now).lookup('CZ031')).single.name, 'Фильтр');
      expect(PartMemory.serverLacksCatalog || PartMemory.serverLacksPrices, isFalse, reason: '403 — не «метода нет»');
    });

    test('разбор прайса: поставщик, цена строкой, кросс-номер как совпадение', () {
      final r = PartMemory.parse([
        {'part_number': 'W71294', 'cross': ['CZ-031'], 'title': 'Фильтр', 'manufacturer': 'Mann', 'supplier_name': 'Автомир', 'price': '1200,50', 'currency': 'KGS'},
      ], 'CZ031', 'supplier');
      expect(r.single.supplier, 'Автомир');
      expect(r.single.price, 1200.5);
      expect(r.single.currency, 'KGS');
    });

    test('PartLookup: товары компании первыми, затем справочник и прайсы без повторов', () async {
      await db.save0();
      final api = _Api((m, p, b, q) async {
        if (p.contains('products/list')) return {'results': <dynamic>[]};
        if (p.contains('part-catalog')) {
          return [
            {'number': 'CZ-031', 'name': 'Фильтр', 'brand': 'Mann'},
          ];
        }
        if (p.contains('supplier-prices')) {
          return [
            {'number': 'CZ-031', 'name': 'Фильтр', 'brand': 'Mann', 'supplier': 'Автомир', 'price': 900},
            {'number': 'CZ-031', 'name': 'Фильтр', 'brand': 'Mann', 'supplier': 'Запчасть.kg', 'price': 950},
          ];
        }
        return <String, dynamic>{};
      });
      final found = await PartLookup.find(db, api, 'CZ-031', memory: PartMemory(db, api, () => now));
      expect(found.first.isProduct, isTrue);
      expect(found.where((m) => !m.isProduct).map((m) => '${m.source}:${m.supplier}'), ['catalog:', 'supplier:Автомир', 'supplier:Запчасть.kg']);
    });

    test('миграция 10 → 11: прежние товары, настройки и очередь целы, память деталей работает', () async {
      final old = AppDatabase(
        NativeDatabase.memory(
          setup: (raw) {
            raw.execute('''CREATE TABLE products (
              id TEXT NOT NULL PRIMARY KEY, name TEXT NOT NULL, price REAL NOT NULL DEFAULT 0, wholesale_price REAL NOT NULL DEFAULT 0,
              barcode TEXT NULL, alt_barcodes TEXT NOT NULL DEFAULT '', sku TEXT NULL, plu TEXT NULL, unit TEXT NOT NULL DEFAULT 'шт',
              is_weight INTEGER NOT NULL DEFAULT 0, is_service INTEGER NOT NULL DEFAULT 0, is_favorite INTEGER NOT NULL DEFAULT 0,
              quantity REAL NOT NULL DEFAULT 0, category TEXT NOT NULL DEFAULT '', image_url TEXT NULL,
              search_key TEXT NOT NULL DEFAULT '', promo_rules TEXT NOT NULL DEFAULT '', min_quantity REAL NOT NULL DEFAULT 0, purchase_price REAL NULL,
              expires_on TEXT NULL, is_weight_flag INTEGER NULL, product_code TEXT NULL)''');
            raw.execute('CREATE TABLE outbox (id TEXT NOT NULL PRIMARY KEY, kind TEXT NOT NULL, body TEXT NOT NULL, created_at INTEGER NOT NULL, '
                "status TEXT NOT NULL DEFAULT 'pending', attempts INTEGER NOT NULL DEFAULT 0, last_error TEXT NULL, total REAL NOT NULL DEFAULT 0, "
                "summary TEXT NOT NULL DEFAULT '', payment_method TEXT NOT NULL DEFAULT '', server_id TEXT NULL, server_number TEXT NULL, "
                "shift_id TEXT NULL, display TEXT NOT NULL DEFAULT '[]')");
            raw.execute('CREATE TABLE settings (key TEXT NOT NULL PRIMARY KEY, value TEXT NOT NULL)');
            raw.execute("CREATE TABLE product_variants (id TEXT NOT NULL PRIMARY KEY, product_id TEXT NOT NULL, size TEXT NOT NULL DEFAULT '', color TEXT NOT NULL DEFAULT '', barcode TEXT NULL, quantity REAL NOT NULL DEFAULT 0, price REAL NULL, is_active INTEGER NOT NULL DEFAULT 1)");
            raw.execute('CREATE TABLE variant_checks (product_id TEXT NOT NULL PRIMARY KEY, checked_at INTEGER NOT NULL, total INTEGER NOT NULL DEFAULT 0)');
            raw.execute("INSERT INTO settings (key, value) VALUES ('shop.mode', 'autoparts')");
            raw.execute("INSERT INTO settings (key, value) VALUES ('printer.width', '58')");
            raw.execute("INSERT INTO products (id, name, price, quantity, sku) VALUES ('old1', 'Старый фильтр', 250, 4, 'CZ-031')");
            raw.execute("INSERT INTO outbox (id, kind, body, created_at, total) VALUES ('s1', 'sale', '{}', 0, 500)");
            raw.execute('PRAGMA user_version = 10');
          },
        ),
      );
      expect((await old.productById('old1'))!.quantity, 4);
      expect(await old.getSetting('printer.width'), '58', reason: 'настройки клиента не тронуты');
      expect(await old.getSetting('shop.mode'), 'autoparts');
      expect((await old.select(old.outbox).get()).single.total, 500, reason: 'неотправленная продажа цела');
      final mem = PartMemory(old, null, () => DateTime(2026, 11, 28));
      await mem.remember('CZ-031', name: 'Фильтр масляный', brand: 'Mann');
      expect((await mem.cached('cz 031')).single.brand, 'Mann');
      await old.close();
    });

    test('смена аккаунта стирает память деталей', () async {
      await PartMemory(db, null, () => now).remember('CZ-031', name: 'Фильтр');
      await db.wipeCatalogForAccountSwitch();
      expect(await db.select(db.partRefs).get(), isEmpty);
    });
  });

  // ------------------------------------------------------------------ В: приёмка
  group('В: подсказка по номеру в приёмке', () {
    const product = PartMatch(id: 'f1', name: 'Фильтр масляный', brand: 'Mann', quantity: 3);
    const ref = PartMatch(id: '', name: 'Фильтр', brand: 'Mann', source: 'supplier', supplier: 'Автомир', price: 1200, currency: 'KGS');

    Future<List<String>> pump(WidgetTester t, {required List<PartMatch> matches, bool showPrices = false, bool searched = true}) async {
      final log = <String>[];
      await t.pumpWidget(
        _app(
          ReceivePartPlaque(
            matches: matches,
            searching: false,
            searched: searched,
            showPrices: showPrices,
            onAdd: (m) => log.add('add ${m.id}'),
            onFill: (m) => log.add('fill ${m.name}'),
            onNew: () => log.add('new'),
          ),
        ),
      );
      return log;
    }

    testWidgets('товар компании — «В приход», прайс — «Подставить»; закупка видна только при праве', (t) async {
      var log = await pump(t, matches: const [product, ref]);
      expect(find.text('Найдено: Фильтр масляный · Mann'), findsOneWidget);
      expect(find.text('Прайс: Автомир'), findsOneWidget, reason: 'без права на закупку цены нет');
      await t.tap(find.byKey(const Key('recvPartAdd_0')));
      await t.tap(find.byKey(const Key('recvPartFill_1')));
      expect(log, ['add f1', 'fill Фильтр']);
      log = await pump(t, matches: const [ref], showPrices: true);
      expect(find.textContaining('Закупка:'), findsOneWidget);
    });

    testWidgets('ничего не нашлось — текст и «Новая деталь»; до поиска плашки нет', (t) async {
      var log = await pump(t, matches: const []);
      expect(find.text('По номеру ничего не найдено'), findsOneWidget);
      await t.tap(find.byKey(const Key('recvPartNew')));
      expect(log, ['new']);
      log = await pump(t, matches: const [], searched: false);
      expect(find.byKey(const Key('recvPartPlaque')), findsNothing);
    });

    testWidgets('экран приёмки в «Автозапчастях»: номер детали → плашка, «Подставить» → новая строка с названием, маркой и номером', (t) async {
      t.view.physicalSize = const Size(720, 2200);
      t.view.devicePixelRatio = 2.0;
      addTearDown(t.view.resetPhysicalSize);
      addTearDown(t.view.resetDevicePixelRatio);
      PartMemory.resetForTest();
      final db = AppDatabase(NativeDatabase.memory());
      addTearDown(db.close);
      final api = _Api((m, p, b, q) async {
        if (p.contains('part-catalog')) {
          return [
            {'number': 'CZ-031', 'name': 'Фильтр масляный', 'brand': 'Mann'},
          ];
        }
        if (p.contains('supplier-prices')) throw ApiException('нет', status: 404);
        return {'results': <dynamic>[]};
      });
      await t.pumpWidget(
        ProviderScope(
          overrides: [databaseProvider.overrideWithValue(db), apiProvider.overrideWithValue(api)],
          child: MaterialApp(
            theme: buildTheme(dark: false),
            locale: const Locale('ru'),
            supportedLocales: AppLocalizations.supportedLocales,
            localizationsDelegates: const [AppLocalizations.delegate, GlobalMaterialLocalizations.delegate, GlobalWidgetsLocalizations.delegate, GlobalCupertinoLocalizations.delegate],
            home: const AdminReceiveScreen(),
          ),
        ),
      );
      final c = ProviderScope.containerOf(t.element(find.byType(AdminReceiveScreen)));
      await t.runAsync(() => c.read(prefsProvider.notifier).setShop(ShopMode.autoparts));
      await t.pumpAndSettle();
      expect(find.byKey(const Key('recvPartNo')), findsOneWidget);
      await t.enterText(find.byKey(const Key('recvPartNo')), 'CZ-031');
      await t.pump(const Duration(milliseconds: 800));
      for (var i = 0; i < 5; i++) {
        await t.runAsync(() => Future<void>.delayed(const Duration(milliseconds: 30)));
        await t.pump();
      }
      await t.pumpAndSettle();
      expect(find.text('Найдено: Фильтр масляный · Mann'), findsOneWidget);
      expect(find.text('Справочник деталей'), findsOneWidget);
      await t.tap(find.byKey(const Key('recvPartFill_0')));
      await t.pumpAndSettle();
      expect(find.text('Номер детали: CZ-031 · Mann'), findsOneWidget);
      await t.enterText(find.widgetWithText(TextField, 'Закупка').first, '900');
      await t.tap(find.text('Создать и добавить'));
      await t.pumpAndSettle();
      expect(find.text('Фильтр масляный'), findsWidgets, reason: 'строка прихода с названием');
      expect(find.byKey(const Key('recvPartPlaque')), findsNothing, reason: 'поле номера очищено');
      final own = await t.runAsync(() => PartMemory(db).cached('CZ031'));
      expect(own!.first.source, 'own', reason: 'своя находка запомнена');
    });

    test('новая строка с номером детали создаёт товар с article и attributes; обычная — тело прежнее', () async {
      final db = AppDatabase(NativeDatabase.memory());
      addTearDown(db.close);
      final created = <Map<String, dynamic>>[];
      final api = _Api((m, p, b, q) async {
        if (m == 'POST' && p == 'api/main/products/create-manual/') {
          created.add((b as Map).cast<String, dynamic>());
          return {'id': 'n${created.length}'};
        }
        return <String, dynamic>{};
      });
      final repo = AdminReceiveRepository(api, db);
      final part = ReceiveLine(productId: '', name: 'Фильтр', brand: 'Mann', cost: 900, price: 1200, isNew: true, part: const AutoPartData(partNo: 'CZ-031'));
      final plain = ReceiveLine(productId: '', name: 'Мыло', barcode: '4006381333931', cost: 50, price: 70, isNew: true);
      await repo.post([part, plain], null, false);
      expect(created[0]['article'], 'CZ-031');
      expect(created[0]['brand_name'], 'Mann');
      expect((created[0]['attributes'] as List).cast<Map>().firstWhere((a) => a['key'] == 'part_no_norm')['value'], 'CZ031');
      expect(created[0]['barcode'], isNull, reason: 'номер детали — не штрихкод');
      expect(created[1].containsKey('article'), isFalse);
      expect(created[1].containsKey('attributes'), isFalse);
    });
  });

  // ------------------------------------------------------------------ Г: чек по номеру и QR, поля чека
  group('Г: чек по номеру и по QR', () {
    test('номер из ввода — как в кассе', () {
      expect(CheckLookup.parseNumber('1115'), 1115);
      expect(CheckLookup.parseNumber('№1115'), 1115);
      expect(CheckLookup.parseNumber('#001115'), 1115);
      expect(CheckLookup.parseNumber('Фильтр'), isNull);
      expect(CheckLookup.parseNumber('0'), isNull);
      expect(CheckLookup.parseNumber('1234567890123'), isNull);
    });

    test('QR чека: ссылка на красивый чек, номер; штрихкод товара и чужая ссылка — не чек', () {
      expect(CheckLookup.parseQr('https://app.nurcrm.kg/r/AbC123xyz_-9')!.token, 'AbC123xyz_-9');
      expect(CheckLookup.parseQr('https://app.nurcrm.kg/r/AbC123xyz/')!.token, 'AbC123xyz');
      expect(CheckLookup.parseQr('№001744')!.number, 1744);
      expect(CheckLookup.parseQr('1744')!.number, 1744);
      expect(CheckLookup.parseQr('4006381333931'), isNull, reason: 'штрихкод товара');
      expect(CheckLookup.parseQr('https://example.com/r/AbC123xyz'), isNull);
      expect(CheckLookup.parseQr('https://app.nurcrm.kg/shop/abc'), isNull);
    });

    test('поиск по номеру: номер сверяется (сервер мог проигнорировать параметр)', () async {
      final api = _Api((m, p, b, q) async {
        if (q?['number'] == 1744) {
          return {
            'results': [
              {'id': 'x', 'number': 1700, 'total': '10'},
              {'id': 's1744', 'number': 1744, 'total': '500.00', 'payment_method': 'cash'},
            ],
          };
        }
        return {'results': [{'id': 'x', 'number': 1}]};
      });
      final row = await CheckLookup.byNumber(api, 1744);
      expect(row!.id, 's1744');
      expect(row.total, 500);
      expect(await CheckLookup.byNumber(api, 99), isNull);
    });

    test('поиск по QR-ссылке — по share_url среди последних продаж (вторая страница)', () async {
      final api = _Api((m, p, b, q) async {
        final page = q?['page'];
        if (page == 1) return {'next': 'x', 'results': [{'id': 'a', 'number': 1, 'share_url': 'https://app.nurcrm.kg/r/zzzzzz'}]};
        if (page == 2) return {'next': null, 'results': [{'id': 'b', 'number': 2, 'share_url': 'https://app.nurcrm.kg/r/TOKEN42'}]};
        return {'results': <dynamic>[]};
      });
      expect((await CheckLookup.byQr(api, CheckLookup.parseQr('https://app.nurcrm.kg/r/TOKEN42')!))!.id, 'b');
      expect(await CheckLookup.byQr(api, const ReceiptQr(token: 'NOPE00')), isNull);
    });

    testWidgets('«Мои чеки»: номер, которого нет в смене, ищется на сервере и показывается первым; не найден — текст', (t) async {
      final db = AppDatabase(NativeDatabase.memory());
      addTearDown(db.close);
      final api = _Api((m, p, b, q) async {
        if (q?['number'] == 1744) {
          return {
            'results': [
              {'id': 's1744', 'number': 1744, 'total': '500.00', 'payment_method': 'cash', 'first_item_name': 'Фильтр'},
            ],
          };
        }
        if (q?['number'] != null) return {'results': <dynamic>[]};
        return {'results': [{'id': 'a', 'number': 5, 'total': '10', 'payment_method': 'cash'}]};
      });
      Future<void> settle() async {
        for (var k = 0; k < 6; k++) {
          await t.runAsync(() => Future<void>.delayed(const Duration(milliseconds: 20)));
          await t.pump(const Duration(milliseconds: 100));
        }
      }

      await t.pumpWidget(_app(const ChecksScreen(), overrides: [databaseProvider.overrideWithValue(db), apiProvider.overrideWithValue(api)]));
      await settle();
      expect(find.text('Чек №000005'), findsOneWidget);
      await t.enterText(find.byKey(const Key('checkSearchField')), '№1744');
      await t.pump(const Duration(milliseconds: 700));
      await settle();
      expect(find.text('Чек №001744'), findsOneWidget);
      expect(find.byKey(const Key('checkFoundServer')), findsOneWidget);
      await t.enterText(find.byKey(const Key('checkSearchField')), '99');
      await t.pump(const Duration(milliseconds: 700));
      await settle();
      expect(find.text('Чек №99 не найден'), findsOneWidget);
      expect(find.byKey(const Key('checkScanQr')), findsOneWidget);
      // таймеры потока базы и провайдеров — до конца теста
      await t.pumpWidget(const SizedBox());
      await t.pump(const Duration(seconds: 2));
    });

    test('онлайн-чек: продавец, телефон покупателя, заметка — из ответа продажи; нет полей — строк нет', () {
      final r = Receipt.fromSale(
        session: null,
        sale: {
          'id': 's1',
          'consultant_display': 'Айгуль',
          'client': {'full_name': 'Бакыт', 'phone': '+996 555 123 456'},
          'note': 'Доставка завтра',
          'items': [
            {'product_name': 'Фильтр', 'quantity': 1, 'unit_price': '500', 'total': '500'},
          ],
        },
        number: '1744',
        total: 500,
        at: DateTime(2026, 11, 28),
        payment: 'cash',
      );
      expect(r.seller, 'Айгуль');
      expect(r.clientPhone, '+996 555 123 456');
      expect(r.note, 'Доставка завтра');
      final text = r.toText();
      expect(text, contains('Продавец: Айгуль'));
      expect(text, contains('Тел. покупателя: +996 555 123 456'));
      expect(text, contains('Заметка: Доставка завтра'));
      expect(r.withEReceiptUrl('https://app.nurcrm.kg/r/x').seller, 'Айгуль', reason: 'ссылка не теряет полей');
      final bare = Receipt.fromSale(session: null, sale: {'id': 's2', 'items': <dynamic>[]}, number: '1', total: 0, at: null, payment: 'cash');
      expect(bare.toText(), isNot(contains('Продавец')));
      expect(bare.toText(), isNot(contains('Заметка')));
    });
  });

  // ------------------------------------------------------------------ поставщики без интернета
  group('Поставщики офлайн', () {
    late AppDatabase db;
    setUp(() {
      db = AppDatabase(NativeDatabase.memory());
      SupplierCache.stale.value = false;
    });
    tearDown(() => db.close());

    test('ошибка сети → список из копии и плашка; сеть вернулась → свежий список, плашки нет', () async {
      var online = true;
      var list = [
        {'id': 's1', 'full_name': 'Автомир', 'phone': '0555'},
      ];
      final api = _Api((m, p, b, q) async {
        if (!online) throw ApiException('нет связи');
        return {'results': list};
      });
      final repo = AdminReceiveRepository(api, db);
      expect(await repo.suppliers(), [('s1', 'Автомир')]);
      expect(SupplierCache.stale.value, isFalse);
      online = false;
      expect(await repo.suppliers(), [('s1', 'Автомир')], reason: 'без связи — из копии');
      expect((await repo.supplierContacts()).single.$3, '0555');
      expect(SupplierCache.stale.value, isTrue);
      online = true;
      list = [
        {'id': 's1', 'full_name': 'Автомир'},
        {'id': 's2', 'full_name': 'Запчасть.kg'},
      ];
      expect((await repo.suppliers()).length, 2);
      expect(SupplierCache.stale.value, isFalse);
    });

    test('копии нет или она другого аккаунта — ошибка как раньше; 403 — не подменяется копией', () async {
      final ok = _Api((m, p, b, q) async => {'results': [{'id': 's1', 'full_name': 'Автомир'}]});
      await AdminReceiveRepository(ok, db).suppliers();
      final other = _Api((m, p, b, q) async => throw ApiException('нет связи'), email: 'other@x.kg');
      await expectLater(AdminReceiveRepository(other, db).suppliers(), throwsA(isA<ApiException>()));
      final denied = _Api((m, p, b, q) async => throw ApiException('нет права', status: 403));
      await expectLater(AdminReceiveRepository(denied, db).suppliers(), throwsA(isA<ApiException>()));
    });

    test('сверка поставщика накладной (fetchSuppliers) и Нур-советник без связи — из копии', () async {
      var online = true;
      final api = _Api((m, p, b, q) async {
        if (!online) throw ApiException('нет связи');
        return {
          'results': [
            {'id': 's1', 'full_name': 'ОсОО Автомир', 'inn': '0123-4567-8901'},
          ],
        };
      });
      final fresh = await fetchSuppliers(api, db: db);
      expect(fresh.single.inn, '012345678901');
      online = false;
      final cached = await fetchSuppliers(api, db: db);
      expect(cached.single.name, 'ОсОО Автомир', reason: 'накладная по скану сверяет поставщика по копии');
      expect(cached.single.inn, '012345678901', reason: 'ИНН в копии сохраняется');
      expect(SupplierCache.stale.value, isTrue);
      await expectLater(fetchSuppliers(api), throwsA(isA<ApiException>()), reason: 'без базы — прежнее поведение');
      final c = ProviderContainer(overrides: [databaseProvider.overrideWithValue(db), apiProvider.overrideWithValue(api)]);
      addTearDown(c.dispose);
      final advisor = await RepoKnowledgeSource.fromReader(c.read).suppliers();
      expect(advisor.single.name, 'ОсОО Автомир', reason: 'Нур-советник тоже берёт копию');
      expect(api.calls.where((x) => x.startsWith('POST') || x.startsWith('PATCH')), isEmpty, reason: 'на сервер ничего не пишется');
    });

    testWidgets('плашка «Данные из сохранённой копии (нет связи)»', (t) async {
      await t.pumpWidget(_app(const SuppliersCachedBar()));
      expect(find.byKey(const Key('suppliersCachedBar')), findsNothing);
      SupplierCache.stale.value = true;
      await t.pump();
      expect(find.text('Данные из сохранённой копии (нет связи)'), findsOneWidget);
      SupplierCache.stale.value = false;
    });
  });

  // ------------------------------------------------------------------ 29.11: бэкенд в бою — безнал, баллы при возврате, атрибуты
  group('Сервер 29.11: безнал одной строкой, баллы при возврате, лимиты атрибутов', () {
    test('безнал: card, qr, transfer и банки — одна доля «Безнал», в чеке «Безналичными»; продажа уходит transfer, как раньше', () {
      for (final m in ['transfer', 'card', 'qr', 'mbank', 'optima', 'obank', 'bakai']) {
        expect(noncashKey(m), 'noncash', reason: m);
      }
      expect(noncashKey('cash'), 'cash');
      expect(noncashKey('debt'), 'debt');
      Receipt r(String p) => Receipt(shop: 'Нур', at: DateTime(2026, 11, 29), lines: const [], total: 100, payment: p);
      for (final m in ['card', 'qr', 'transfer']) {
        expect(r(m).paymentText, 'Безналичными', reason: m);
      }
      final body = SalesRepository.buildBody(cart: const Cart(), shiftId: 's', method: PayMethod.card);
      expect((body['payment'] as Map)['method'], 'transfer', reason: 'решение владельца: QR и перевод не разделять');
    });

    test('баллы при возврате: подсказка по bonus_return_preview, не больше остатка; поля нет — подсказки нет', () {
      final sale = {
        'bonus_return_preview': {'bonus_return_left': 30, 'bonus_revert_left': '12.5', 'bonus_return_per_som': 0.1, 'bonus_revert_per_som': '0.05'},
      };
      final p = bonusReturnPreview(sale, 200)!;
      expect(p.back, 20);
      expect(p.revert, 10);
      final big = bonusReturnPreview(sale, 1000)!;
      expect(big.back, 30, reason: 'не больше, чем осталось вернуть');
      expect(big.revert, 12.5);
      expect(bonusReturnPreview(const {}, 200), isNull);
      expect(bonusReturnPreview(sale, 0), isNull);
    });

    test('атрибуты запчасти: ключи латиница/цифры/_ до 32 с буквы, значения до 64, не больше 30 — без ошибки сохранения', () {
      final d = AutoPartData(
        partNo: 'CZ-031',
        oem: const ['0986452041'],
        cross: [for (var i = 0; i < 10; i++) 'W7129$i'],
        fits: [for (var i = 0; i < 10; i++) 'Toyota Camry 2012-2017 ${'очень длинное описание кузова и двигателя ' * 3}$i'],
        condition: 'used',
        location: 'A-3-2',
      );
      final attrs = d.mergeAttributes([
        for (var i = 0; i < 25; i++) {'key': 'warranty_$i', 'value': i},
      ]);
      expect(attrs.length, lessThanOrEqualTo(30));
      final keyOk = RegExp(r'^[A-Za-z][A-Za-z0-9_]{0,31}$');
      for (final a in attrs) {
        expect(keyOk.hasMatch('${a['key']}'), isTrue, reason: '${a['key']}');
        final v = a['value'];
        if (v is String) expect(v.length, lessThanOrEqualTo(64));
      }
      final body = d.createFields();
      expect(body['article'], 'CZ-031');
      expect(body['storage_location'], 'A-3-2');
      expect(((body['attributes'] as List).cast<Map>()).every((a) => '${a['value']}'.length <= 64), isTrue);
    });
  });
}

extension on AppDatabase {
  /// Деталь компании CZ-031 в базе телефона (для PartLookup без сервера).
  Future<void> save0() => into(products).insert(ProductsCompanion.insert(id: 'f1', name: 'Фильтр масляный', sku: const Value('CZ-031'), quantity: const Value(3)));
}
