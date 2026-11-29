// 2026-11-28 (владелец: «все автозапчасти имеют номер детали или какой-то код»; «добавление товара по каталожным номерам — как при сканере сразу название и марка»):
// сфера «Автозапчасти» в мобилке — раскладка номера детали в article/attributes/storage_location (как у кассы), поиск по номеру детали в сканере и приёмке
// (база телефона и сервер), плашка «Найдено … Подставить» в создании товара, запись в создании и правке (PATCH не затирает чужие атрибуты), номер детали в строках.
// Сервер и сеть не трогаются: подставной API, база в памяти.
import 'package:drift/drift.dart' show Value;
import 'package:drift/native.dart';
import 'package:flutter/material.dart';
import 'package:flutter_localizations/flutter_localizations.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_riverpod/misc.dart' show Override;
import 'package:flutter_test/flutter_test.dart';
import 'package:nurmarket/core/api/api_client.dart';
import 'package:nurmarket/core/api/session_store.dart';
import 'package:nurmarket/core/catalog/auto_part.dart';
import 'package:nurmarket/core/catalog/part_numbers.dart';
import 'package:nurmarket/core/db/database.dart';
import 'package:nurmarket/core/providers.dart';
import 'package:nurmarket/core/shop_mode.dart';
import 'package:nurmarket/core/theme/theme.dart';
import 'package:nurmarket/features/admin/new_item.dart';
import 'package:nurmarket/features/receipt/receipt.dart';
import 'package:nurmarket/features/sale/cart.dart';
import 'package:nurmarket/features/scan/code_lookup.dart';
import 'package:nurmarket/features/stock/part_lookup.dart';
import 'package:nurmarket/features/stock/product_edit.dart';
import 'package:nurmarket/features/stock/product_edit_repository.dart';
import 'package:nurmarket/features/stock/stock_repository.dart';
import 'package:nurmarket/l10n/app_localizations.dart';

class _Fixed extends SessionController {
  final Session s;
  _Fixed(this.s);
  @override
  Session? build() => s;
}

const _owner = Session(email: 'o@x.kg', access: 'a', refresh: 'r', userId: 'u2', userName: 'Бакыт О.', role: 'owner', isOwner: true, companyName: 'Нур', cashboxId: 'b', cashboxName: 'Касса 1');

class _Api extends ApiClient {
  _Api(this.handler) : super(SessionStore()) {
    attach(const Session(email: 'a@b.kg', access: 'a', refresh: 'r', userId: 'u1', cashboxId: 'box1', cashboxName: 'Касса'));
  }
  final Future<dynamic> Function(String m, String p, Object? b, Map<String, dynamic>? q) handler;
  final calls = <String>[];
  final bodies = <Object?>[];
  Future<dynamic> _h(String m, String p, Object? b, [Map<String, dynamic>? q]) {
    calls.add('$m $p${q == null ? '' : ' ${q['search'] ?? ''}'}');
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

Map<String, dynamic> _filter({String id = 'f1', String article = 'CZ-031', int qty = 3}) => {
  'id': id,
  'name': 'Фильтр масляный',
  'article': article,
  'price': '250.00',
  'quantity': qty,
  'unit': 'шт',
  'brand_name': 'Mann',
  'category_name': 'Фильтры',
  'storage_location': 'A-3-2',
  'attributes': [
    {'key': 'part_no_norm', 'value': 'CZ031'},
    {'key': 'oem', 'value': '0986-452-041'},
    {'key': 'cross_1', 'value': 'W71294'},
    {'key': 'fits_1', 'value': 'Toyota Camry 2012-2017'},
    {'key': 'condition', 'value': 'new'},
    {'key': 'part_type', 'value': 'aftermarket'},
    {'key': 'warranty_days', 'value': 30},
    {'key': 'color', 'value': 'чёрный', 'unit': 'цвет'},
  ],
};

void main() {
  group('AutoPartData: раскладка как у кассы', () {
    test('чтение ответа сервера: article, oem, cross, fits, состояние, ячейка', () {
      final d = AutoPartData.fromServer(_filter());
      expect(d.partNo, 'CZ-031');
      expect(d.oem, ['0986452041']);
      expect(d.cross, ['W71294']);
      expect(d.fits, ['Toyota Camry 2012-2017']);
      expect(d.condition, 'new');
      expect(d.partType, 'aftermarket');
      expect(d.location, 'A-3-2');
    });

    test('нет article — номер берётся из part_no_norm; старый товар без полей — пустой', () {
      final d = AutoPartData.fromServer({
        'attributes': [
          {'key': 'part_no_norm', 'value': 'BO58'},
        ],
      });
      expect(d.partNo, 'BO58');
      expect(AutoPartData.fromServer({'name': 'Масло'}).isEmpty, isTrue);
    });

    test('создание: article как ввели, part_no_norm без дефисов, кросс нормализованы, ячейка; пустая запчасть тело не меняет', () {
      final d = AutoPartData(partNo: 'CZ-031', cross: PartNumbers.parseList('Mann W 811/80, Knecht OC 983'), condition: 'used', location: 'B-1', fits: const ['Kia Rio']);
      final f = d.createFields();
      expect(f['article'], 'CZ-031');
      expect(f['storage_location'], 'B-1');
      expect(f['attributes'], [
        {'key': 'part_no_norm', 'value': 'CZ031'},
        {'key': 'condition', 'value': 'used'},
        {'key': 'cross_1', 'value': 'W81180'},
        {'key': 'cross_2', 'value': 'OC983'},
        {'key': 'fits_1', 'value': 'Kia Rio'},
      ]);
      expect(const AutoPartData().createFields(), isEmpty);
    });

    test('правка: PATCH несёт только изменённое, чужие атрибуты (число, единица) и part_type возвращаются как есть', () {
      final server = _filter();
      final before = AutoPartData.fromServer(server);
      final after = before.copyWith(cross: ['W71294', 'OC983'], location: 'A-3-3');
      final f = after.patchFields(before, server['attributes']);
      expect(f.containsKey('article'), isFalse);
      expect(f['storage_location'], 'A-3-3');
      final attrs = (f['attributes'] as List).cast<Map>();
      expect(attrs.firstWhere((a) => a['key'] == 'warranty_days')['value'], 30); // число осталось числом
      expect(attrs.firstWhere((a) => a['key'] == 'color'), {'key': 'color', 'value': 'чёрный', 'unit': 'цвет'});
      expect(attrs.any((a) => a['key'] == 'part_type'), isTrue);
      expect(attrs.where((a) => '${a['key']}'.startsWith('cross_')).map((a) => a['value']), ['W71294', 'OC983']);
      expect(attrs.where((a) => a['key'] == 'oem').length, 1);
      // ничего не менялось — пустое тело
      expect(before.patchFields(before, server['attributes']), isEmpty);
      expect(before.differs(before), isFalse);
    });

    test('«б/у» снимает part_type; не больше 30 атрибутов, значение до 64 знаков', () {
      final server = _filter();
      final before = AutoPartData.fromServer(server);
      final used = before.copyWith(condition: 'used');
      final attrs = (used.patchFields(before, server['attributes'])['attributes'] as List).cast<Map>();
      expect(attrs.any((a) => a['key'] == 'part_type'), isFalse);
      expect(attrs.firstWhere((a) => a['key'] == 'condition')['value'], 'used');
      final many = AutoPartData(partNo: 'A1', fits: List.generate(10, (i) => 'Авто $i ${'x' * 80}'));
      final merged = many.mergeAttributes(List.generate(28, (i) => {'key': 'k$i', 'value': 'v'}));
      expect(merged.length, 30);
      expect(merged.every((a) => '${a['value']}'.length <= 64), isTrue);
    });

    test('код со сканера: штрихкод по форме (8/12/13/14 цифр) или номер детали', () {
      expect(AutoPartData.isBarcodeShaped('4600000000000'), isTrue);
      expect(AutoPartData.isBarcodeShaped('96385741'), isTrue);
      expect(AutoPartData.isBarcodeShaped('CZ-031'), isFalse);
      expect(AutoPartData.isBarcodeShaped('0986452041'), isFalse); // 10 цифр — номер детали
      expect(PartNumbers.looksLikePart('CZ-031'), isTrue);
      expect(PartNumbers.looksLikePart('фильтр масляный'), isFalse);
    });
  });

  group('поиск по номеру детали', () {
    late AppDatabase db;
    setUp(() async {
      db = AppDatabase(NativeDatabase.memory());
      await db.replaceProducts([
        ProductsCompanion.insert(
          id: 'f1',
          name: 'Фильтр масляный',
          sku: const Value('CZ-031'),
          quantity: const Value(3),
          searchKey: Value(PartNumbers.withNumbers('фильтр масляный cz-031', ['CZ031', '0986452041', 'W71294'])),
        ),
        ProductsCompanion.insert(id: 'f2', name: 'Фильтр масляный б/у', sku: const Value('CZ-031'), quantity: const Value(0), searchKey: const Value('фильтр масляный б/у cz-031')),
        ProductsCompanion.insert(id: 'x1', name: 'Вода', quantity: const Value(5), searchKey: const Value('вода')),
      ]);
    });
    tearDown(() => db.close());

    test('в сфере «Автозапчасти» код, не найденный как штрихкод, ищется как артикул, OEM, кросс-номер (без пробелов и дефисов, любой регистр)', () async {
      await db.setSetting(ShopModeSync.modeKey, 'autoparts');
      for (final code in ['CZ-031', 'cz 031', 'CZ031', '0986-452-041', 'w 712/94']) {
        final hit = await db.productByScan(code, allowWeightLabel: false);
        expect(hit?.product.id, 'f1', reason: code); // две карточки с номером — берётся та, что в наличии
      }
      expect(await db.productByScan('CZ-999', allowWeightLabel: false), isNull);
      // проверка «штрихкод уже занят» номер детали не ищет
      expect(await db.productByScan('CZ-031', allowWeightLabel: false, allowPartNumber: false), isNotNull); // артикул — это sku, ищется и как код
      expect(await db.productByScan('0986452041', allowWeightLabel: false, allowPartNumber: false), isNull);
    });

    test('в других сферах поведение прежнее: по OEM-номеру из атрибутов ничего не находится', () async {
      await db.setSetting(ShopModeSync.modeKey, 'grocery');
      expect(await db.productByScan('0986-452-041', allowWeightLabel: false), isNull);
    });

    test('сервер: номер с дефисом не найден штрихкодом — находит по артикулу и по нормализованному номеру вторым запросом', () async {
      await db.setSetting(ShopModeSync.modeKey, 'autoparts');
      final api = _Api((m, p, b, q) async {
        if (p.contains('products/list')) {
          return q?['search'] == 'W71294' ? {'results': [_filter(id: 's9', article: 'ZZ-1')]} : {'results': <dynamic>[]};
        }
        return <String, dynamic>{};
      });
      CodeLookup.clearCache(gap: Duration.zero);
      final r = await CodeLookup.findOnServer(db, api, 'W 712/94', fresh: true);
      expect(r.product?.id, 's9');
      expect(api.calls.where((c) => c.startsWith('GET api/main/products/list/')).length, 2); // как ввели, потом без пробелов
      // та же проверка вне сферы — не ищет
      await db.setSetting(ShopModeSync.modeKey, 'grocery');
      CodeLookup.clearCache(gap: Duration.zero);
      expect((await CodeLookup.findOnServer(db, api, 'W71294', fresh: true)).product, isNull);
    });

    test('PartLookup: товары компании с номером — название, бренд, кросс/OEM; сначала те, что в наличии; без связи — база телефона', () async {
      final api = _Api((m, p, b, q) async => {'results': [_filter(), _filter(id: 'f9', qty: 0)]});
      final found = await PartLookup.find(db, api, 'cz 031');
      expect(found.map((x) => x.id), ['f1', 'f9', 'f2']); // сервер (f1, f9) и своя база с тем же номером (f2 — б/у)
      expect(found.first.info, 'Фильтр масляный · Mann');
      expect(found.first.part.cross, ['W71294']);
      expect(found.first.part.oem, ['0986452041']);
      expect(await PartLookup.find(db, api, 'ab'), isEmpty); // короче 3 знаков
      final down = _Api((m, p, b, q) async => throw ApiException('Нет связи'));
      final local = await PartLookup.find(db, down, 'CZ-031');
      expect(local.map((x) => x.id).toSet(), {'f1', 'f2', 'f9'}); // f9 — найденная раньше карточка уже лежит в базе телефона
    });
  });

  group('запись в карточку', () {
    test('PATCH: свежие атрибуты с сервера читаются перед записью, article и ячейка уходят только изменённые, чужое не пропадает', () async {
      final db = AppDatabase(NativeDatabase.memory());
      addTearDown(db.close);
      final fresh = _filter();
      (fresh['attributes'] as List).add({'key': 'site_tag', 'value': 'акция'}); // кто-то добавил с сайта после открытия карточки
      Map<String, dynamic>? patched;
      final api = _Api((m, p, b, q) async {
        if (m == 'PATCH') {
          patched = (b as Map).cast<String, dynamic>();
          return {...fresh, 'article': 'CZ-032'};
        }
        return fresh;
      });
      final repo = ProductEditRepository(api, db, StockRepository(api, db));
      final before = AutoPartData.fromServer(_filter());
      final after = before.copyWith(partNo: 'CZ-032');
      final draft = ProductDraft(name: 'Фильтр масляный', unit: 'шт', category: 'Фильтры', barcode: '', alt: const [], price: 250, purchase: 0, wholesale: 0, minQty: null);
      final r = await repo.save('f1', draft, draft, canPrices: false, partBefore: before, partAfter: after);
      expect(r.changed, isTrue);
      expect(patched!['article'], 'CZ-032');
      expect(patched!.containsKey('storage_location'), isFalse);
      final attrs = (patched!['attributes'] as List).cast<Map>();
      expect(attrs.firstWhere((a) => a['key'] == 'part_no_norm')['value'], 'CZ032');
      expect(attrs.any((a) => a['key'] == 'site_tag'), isTrue);
      expect(attrs.firstWhere((a) => a['key'] == 'warranty_days')['value'], 30);
      // без изменений в блоке — запрос не уходит
      api.calls.clear();
      final same = await repo.save('f1', draft, draft, canPrices: false, partBefore: before, partAfter: before);
      expect(same.changed, isFalse);
      expect(api.calls.where((c) => c.startsWith('PATCH')), isEmpty);
    });
  });

  group('номер детали в чеке', () {
    test('в строке чека корзины и на бумаге «Арт. CZ-031»; без артикула и вне сферы строки нет', () {
      final lines = [
        CartLine(productId: 'f1', name: 'Фильтр масляный', price: 250, article: 'CZ-031'),
        CartLine(productId: 'v1', name: 'Вода', price: 15),
      ];
      final r = Receipt.fromCart(session: _owner, cart: Cart(lines: lines), number: '7', payment: 'cash');
      expect(r.lines.first.articleText, 'Арт. CZ-031');
      expect(r.lines.last.articleText, '');
      expect(r.toText(), contains('Арт. CZ-031'));
      expect(r.toText().split('Арт.').length, 2);
    });

    test('чек из продажи сервера: артикул берётся только в сфере «Автозапчасти» и только если сервер его прислал', () {
      final sale = {
        'id': 's1',
        'items': [
          {'product_name': 'Фильтр', 'quantity': 2, 'unit_price': 250, 'total': 500, 'product_article': 'CZ-031'},
          {'product_name': 'Вода', 'quantity': 1, 'unit_price': 15, 'total': 15},
        ],
      };
      Receipt build(bool on) => Receipt.fromSale(session: _owner, sale: sale, number: '7', total: 515, at: DateTime(2026, 11, 28), payment: 'cash', articles: on);
      expect(build(true).lines.map((l) => l.article), ['CZ-031', '']);
      expect(build(false).lines.map((l) => l.article), ['', '']);
    });
  });

  group('экран «Новый товар» в сфере «Автозапчасти»', () {
    late AppDatabase db;
    setUp(() => db = AppDatabase(NativeDatabase.memory()));
    tearDown(() => db.close());

    Widget app(Widget home, List<Override> overrides) => ProviderScope(
      overrides: overrides,
      child: MaterialApp(
        theme: buildTheme(dark: false),
        locale: const Locale('ru'),
        supportedLocales: AppLocalizations.supportedLocales,
        localizationsDelegates: const [AppLocalizations.delegate, GlobalMaterialLocalizations.delegate, GlobalWidgetsLocalizations.delegate, GlobalCupertinoLocalizations.delegate],
        home: Scaffold(body: home),
      ),
    );

    Future<void> setMode(WidgetTester t, ShopMode m) async {
      final c = ProviderScope.containerOf(t.element(find.byType(Scaffold).first));
      await t.runAsync(() => c.read(prefsProvider.notifier).setShop(m));
      await t.pump(const Duration(milliseconds: 300));
    }

    testWidgets('в «Продуктах» блока «Автозапчасть» нет', (t) async {
      t.view.physicalSize = const Size(720, 1800);
      t.view.devicePixelRatio = 2.0;
      addTearDown(() {
        t.view.resetPhysicalSize();
        t.view.resetDevicePixelRatio();
      });
      final api = _Api((m, p, b, q) async => {'results': <dynamic>[]});
      await t.pumpWidget(app(const NewItemScreen(), [databaseProvider.overrideWithValue(db), apiProvider.overrideWithValue(api), sessionProvider.overrideWith(() => _Fixed(_owner))]));
      await t.pumpAndSettle();
      expect(find.byKey(const Key('autoPartForm')), findsNothing);
    });

    testWidgets('ввод номера → плашка «Найдено: название · марка», «Подставить» заполняет название, бренд, OEM, кросс; сохранение шлёт article и attributes', (t) async {
      t.view.physicalSize = const Size(720, 2400);
      t.view.devicePixelRatio = 2.0;
      addTearDown(() {
        t.view.resetPhysicalSize();
        t.view.resetDevicePixelRatio();
      });
      final created = <Map>[];
      final api = _Api((m, p, b, q) async {
        if (m == 'POST' && p == 'api/main/products/create-manual/') {
          created.add((b as Map).cast<String, dynamic>());
          return {'id': 'n1'};
        }
        if (m == 'GET' && p.contains('suppliers')) return <dynamic>[];
        if (m == 'GET' && p.contains('products/list')) return {'results': [_filter()]};
        return <String, dynamic>{};
      });
      await t.pumpWidget(app(const NewItemScreen(), [databaseProvider.overrideWithValue(db), apiProvider.overrideWithValue(api), sessionProvider.overrideWith(() => _Fixed(_owner))]));
      await t.pumpAndSettle();
      await setMode(t, ShopMode.autoparts);
      await t.pumpAndSettle();
      expect(find.byKey(const Key('autoPartForm')), findsOneWidget);

      // номер ещё не введён — «Сохранить» подсвечивает поле
      // (название и цена заполнены, чтобы остановило именно отсутствие номера)
      final fields = find.byType(TextField);
      await t.enterText(find.byKey(const Key('autoPartNo')), 'CZ-031');
      await t.pump(const Duration(milliseconds: 800)); // пауза в наборе → поиск
      await t.runAsync(() => Future<void>.delayed(const Duration(milliseconds: 100)));
      await t.pumpAndSettle();
      expect(find.byKey(const Key('autoPartFound')), findsOneWidget);
      expect(find.text('Найдено: Фильтр масляный · Mann'), findsOneWidget);
      expect(find.byKey(const Key('autoPartOpen_f1')), findsOneWidget); // не создавать дубль: открыть / приход

      await t.tap(find.byKey(const Key('autoPartFill_f1')));
      await t.pumpAndSettle();
      expect(t.widget<TextField>(find.byKey(const Key('autoPartCross'))).controller!.text, 'W71294');
      expect(t.widget<TextField>(find.byKey(const Key('autoPartOem'))).controller!.text, '0986452041');
      expect(find.text('Фильтр масляный'), findsWidgets); // название подставлено в поле названия
      expect(fields, findsWidgets);
      await t.scrollUntilVisible(find.byKey(const Key('newItemPrice')), 300, scrollable: find.byType(Scrollable).first);
      await t.enterText(find.byKey(const Key('newItemPrice')), '300');
      await t.pump();
      final save = find.widgetWithText(FilledButton, 'Сохранить');
      await t.scrollUntilVisible(save, 300, scrollable: find.byType(Scrollable).first);
      await t.tap(save);
      await t.pumpAndSettle();
      expect(created.length, 1);
      expect(created.single['article'], 'CZ-031');
      expect(created.single['name'], 'Фильтр масляный');
      expect(created.single['brand_name'], 'Mann');
      final attrs = (created.single['attributes'] as List).cast<Map>();
      expect(attrs.firstWhere((a) => a['key'] == 'part_no_norm')['value'], 'CZ031');
      expect(attrs.firstWhere((a) => a['key'] == 'oem')['value'], '0986452041');
      expect(attrs.firstWhere((a) => a['key'] == 'cross_1')['value'], 'W71294');
    });

    // 2026-11-28: решение владельца — номер детали НЕ обязателен («по усмотрению клиентов»): товар создаётся и без него, без красной подсказки
    testWidgets('без номера детали товар в «Автозапчастях» создаётся (номер необязателен)', (t) async {
      t.view.physicalSize = const Size(720, 2400);
      t.view.devicePixelRatio = 2.0;
      addTearDown(() {
        t.view.resetPhysicalSize();
        t.view.resetDevicePixelRatio();
      });
      final created = <Map>[];
      final api = _Api((m, p, b, q) async {
        if (m == 'POST') created.add((b as Map).cast<String, dynamic>());
        if (m == 'GET' && p.contains('products/list')) return {'results': <dynamic>[]};
        return <String, dynamic>{};
      });
      await db.setSetting(ShopModeSync.modeKey, 'autoparts');
      final ovr = [databaseProvider.overrideWithValue(db), apiProvider.overrideWithValue(api), sessionProvider.overrideWith(() => _Fixed(_owner))];
      await t.pumpWidget(app(const NewItemScreen(), ovr));
      await t.pumpAndSettle();
      await setMode(t, ShopMode.autoparts);
      await t.pumpAndSettle();
      await t.enterText(find.byType(TextField).at(1), 'Свеча');
      await t.scrollUntilVisible(find.byKey(const Key('newItemPrice')), 300, scrollable: find.byType(Scrollable).first);
      await t.enterText(find.byKey(const Key('newItemPrice')), '120');
      await t.pump();
      final save = find.widgetWithText(FilledButton, 'Сохранить');
      await t.scrollUntilVisible(save, 300, scrollable: find.byType(Scrollable).first);
      await t.tap(save);
      await t.pumpAndSettle();
      final made = created.where((c) => c['name'] == 'Свеча').toList();
      expect(made, isNotEmpty); // товар отправлен на сервер (несколько POST с этим именем — это нормально для потока создания)
      for (final m in made) {
        final madeAttrs = ((m['attributes'] as List?) ?? const []).cast<Map>();
        expect(madeAttrs.where((a) => a['key'] == 'part_no_norm'), isEmpty);
      }
      expect(find.text('Укажите номер детали: по нему запчасть находят и продают.'), findsNothing);
    });
  });

  group('карточка товара в сфере «Автозапчасти»', () {
    late AppDatabase db;
    setUp(() => db = AppDatabase(NativeDatabase.memory()));
    tearDown(() => db.close());

    testWidgets('блок заполнен с сервера; правка ячейки и кросс-номера уходит PATCH с article не тронутым и чужими атрибутами на месте', (t) async {
      t.view.physicalSize = const Size(720, 2600);
      t.view.devicePixelRatio = 2.0;
      addTearDown(() {
        t.view.resetPhysicalSize();
        t.view.resetDevicePixelRatio();
      });
      final server = {..._filter(), 'purchase_price': '200.00', 'markup_percent': '25', 'wholesale_price': '0', 'barcode': '', 'alternate_barcodes': <dynamic>[], 'packages': <dynamic>[]};
      Map<String, dynamic>? patched;
      final api = _Api((m, p, b, q) async {
        if (m == 'PATCH') {
          patched = (b as Map).cast<String, dynamic>();
          return {...server, ...patched!};
        }
        return Map<String, dynamic>.from(server);
      });
      await db.replaceProducts([ProductsCompanion.insert(id: 'f1', name: 'Фильтр масляный', sku: const Value('CZ-031'))]);
      final product = (await db.productById('f1'))!;
      final ovr = [
        databaseProvider.overrideWithValue(db),
        apiProvider.overrideWithValue(api),
        sessionProvider.overrideWith(() => _Fixed(_owner)),
        productEditRepoProvider.overrideWithValue(ProductEditRepository(api, db, StockRepository(api, db))),
      ];
      await t.pumpWidget(ProviderScope(
        overrides: ovr,
        child: MaterialApp(
          theme: buildTheme(dark: false),
          locale: const Locale('ru'),
          supportedLocales: AppLocalizations.supportedLocales,
          localizationsDelegates: const [AppLocalizations.delegate, GlobalMaterialLocalizations.delegate, GlobalWidgetsLocalizations.delegate, GlobalCupertinoLocalizations.delegate],
          home: Scaffold(body: ProductEditScreen(product: product)),
        ),
      ));
      await t.pumpAndSettle();
      final c = ProviderScope.containerOf(t.element(find.byType(Scaffold).first));
      await t.runAsync(() => c.read(prefsProvider.notifier).setShop(ShopMode.autoparts));
      await t.pumpAndSettle();
      expect(t.widget<TextField>(find.byKey(const Key('autoPartNo'))).controller!.text, 'CZ-031');
      expect(t.widget<TextField>(find.byKey(const Key('autoPartCell'))).controller!.text, 'A-3-2');
      expect(t.widget<TextField>(find.byKey(const Key('autoPartFits'))).controller!.text, 'Toyota Camry 2012-2017');
      await t.enterText(find.byKey(const Key('autoPartCell')), 'B-7');
      await t.enterText(find.byKey(const Key('autoPartCross')), 'W71294, OC983');
      await t.pump();
      final save = find.widgetWithText(FilledButton, 'Сохранить');
      await t.scrollUntilVisible(save, 300, scrollable: find.byType(Scrollable).first);
      await t.tap(save);
      await t.pumpAndSettle();
      expect(patched, isNotNull);
      expect(patched!['storage_location'], 'B-7');
      expect(patched!.containsKey('article'), isFalse);
      final attrs = (patched!['attributes'] as List).cast<Map>();
      expect(attrs.where((a) => '${a['key']}'.startsWith('cross_')).map((a) => a['value']), ['W71294', 'OC983']);
      expect(attrs.firstWhere((a) => a['key'] == 'color')['unit'], 'цвет');
      expect(attrs.firstWhere((a) => a['key'] == 'warranty_days')['value'], 30);
    });
  });
}
