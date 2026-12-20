// 2026-12-19 (ТЗ «ИИ-закупщик», этап 1, исполнитель D): мобилка — плитка и экран «ИИ-закупщик» на серверных suppliers/{id}/recommendations/ + «до минимума»,
// заказы на телефоне (черновик/отправлен), «Почему столько?», текст заказа без цен без права закупки, метка «подорожал» (10 %) в приёмке,
// доступ по модулю ai_procurement (нет модуля — «не подключён»), раскладка 360 dp / планшет на 5 языках. Сервер — фейк, сети и боевой базы нет.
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
import 'package:nurmarket/core/modules/func_modules.dart';
import 'package:nurmarket/core/providers.dart';
import 'package:nurmarket/core/theme/theme.dart';
import 'package:nurmarket/core/util/ui.dart' show BackSquare, money;
import 'package:nurmarket/features/admin/admin_receive.dart';
import 'package:nurmarket/features/admin/ai_procurement.dart';
import 'package:nurmarket/features/admin/ai_procurement_logic.dart';
import 'package:nurmarket/features/admin/purchases_hub.dart';
import 'package:nurmarket/features/admin/receive_wide.dart';
import 'package:nurmarket/l10n/app_localizations.dart';

import 'admin_stock_fixes_test.dart' show FakeApi, StockServer;

Session _s({bool owner = true}) => Session(email: 'o@x.kg', access: 'a', refresh: 'r', userId: 'u', userName: 'Айгерим', role: owner ? 'owner' : 'cashier', isOwner: owner, companyName: 'Магазин', cashboxId: '1');

class _Owner extends SessionController {
  @override
  Session? build() => _s();
}

class _Cashier extends SessionController {
  @override
  Session? build() => _s(owner: false);
}

/// Фейк сервера: поставщики и рекомендации. Счётчик запросов — для проверки копии на 10 минут и ограничения параллельности.
class _Api extends ApiClient {
  _Api() : super(SessionStore());
  final calls = <String>[];
  int running = 0, maxRunning = 0;
  bool suppliersFail = false;

  static Map<String, dynamic> row(String id, String name, {double stock = 0, double rec = 0, double perDay = 0, double sold30 = 0, double? days, String status = '', double price = 0, bool weight = false, String? lastDate, double lastQty = 0}) => {
    'product_id': id,
    'product_name': name,
    'unit': weight ? 'кг' : 'шт',
    'is_weight': weight,
    'current_stock': '$stock',
    'purchase_price': '$price',
    'recommended_quantity': rec,
    'sales': {'average_per_day': perDay, 'last_7_days': perDay * 7, 'last_30_days': sold30},
    'stock_forecast': {'days_remaining': ?days, 'status': status},
    'last_purchase': ?(lastDate == null ? null : {'date': lastDate, 'quantity': lastQty}),
  };

  @override
  Future<dynamic> get(String path, {Map<String, dynamic>? query, Duration? timeout}) async {
    calls.add(path);
    running++;
    if (running > maxRunning) maxRunning = running;
    try {
      await Future<void>.delayed(const Duration(milliseconds: 5));
      if (path.contains('recommendations')) {
        if (path.contains('/s2/')) throw ApiException('not found', status: 404);
        if (path.contains('/s3/')) return {'results': <dynamic>[], 'next': null};
        return {
          'results': [
            row('p1', 'Мука пшеничная высший сорт 50 кг', stock: 2, rec: 24, perDay: 3, sold30: 84, days: 0.6, status: 'critical', price: 4000, lastDate: '2026-12-10', lastQty: 20),
            row('p2', 'Сахар', stock: 50, rec: 0, perDay: 1, sold30: 30, days: 50, status: 'ok', price: 80),
            row('p3', 'Соль', stock: 2, rec: 0, perDay: 0, sold30: 0),
          ],
          'next': null,
        };
      }
      if (path.contains('clients')) {
        if (suppliersFail) throw ApiException('Нет связи');
        return {
          'results': [
            {'id': 's1', 'full_name': 'ОсОО Нур Опт', 'phone': '0700123456'},
            {'id': 's2', 'full_name': 'ИП Азамат'},
            {'id': 's3', 'full_name': 'ИП Пустой'},
          ],
        };
      }
      return {'results': <dynamic>[]};
    } finally {
      running--;
    }
  }
}

FuncModulesSnapshot _mods({bool? on, bool? expired}) => FuncModulesSnapshot.parse({
  'items': [
    if (on != null) {'id': 'ai_procurement', 'enabled': on, 'source': on ? 'purchased' : '', 'monthly': 250, if (expired == true) 'until': '2020-01-01'},
  ],
})!;

Future<void> _fonts() async {
  final m = FontLoader('Montserrat');
  for (final w in ['Regular', 'Medium', 'SemiBold', 'Bold', 'ExtraBold']) {
    m.addFont(rootBundle.load('assets/fonts/Montserrat-$w.ttf'));
  }
  await m.load();
}

const _langs = ['ru', 'ky', 'uz', 'en', 'tr'];
const _sizes = [Size(360, 780), Size(1280, 800)];

T5 _ru = (ru, ky, uz, en, tr) => ru;
T5 _en = (ru, ky, uz, en, tr) => en;

void main() {
  late AppDatabase db;

  setUpAll(() async {
    TestWidgetsFlutterBinding.ensureInitialized();
    await _fonts();
  });
  setUp(() {
    db = AppDatabase(NativeDatabase.memory());
    FuncModules.debugSet(null);
    AiProcurementLoader.clearCache();
  });
  tearDown(() async {
    FuncModules.debugSet(null);
    AiProcurementLoader.clearCache();
    await db.close();
  });

  // ------------------------------------------------------------------ метка «подорожал»

  group('метка «подорожал» (порог 10 % и 5 сом)', () {
    test('120 → 138 (+15 %) — метка; 120 → 126 (+5 %) — нет', () {
      expect(priceRisePercent(120, 138), closeTo(15, 1e-9));
      expect(priceRisePercent(120, 126), isNull);
    });

    test('ровно 10 % и разница не меньше 5 сом — метка; дешёвый товар с малой разницей в сомах — нет', () {
      expect(priceRisePercent(100, 110), isNotNull);
      expect(priceRisePercent(50, 55), isNotNull);
      expect(priceRisePercent(20, 22), isNull, reason: '10 %, но всего 2 сом');
    });

    test('прошлой цены нет, цена не выросла или упала — метки нет', () {
      expect(priceRisePercent(0, 100), isNull);
      expect(priceRisePercent(-5, 100), isNull);
      expect(priceRisePercent(100, 100), isNull);
      expect(priceRisePercent(100, 80), isNull);
    });

    test('подпись на 5 языках с числом', () {
      final seen = <String>{};
      for (final lang in _langs) {
        final t = _tr(lang);
        final s = priceRiseLabel(t, 15.2);
        expect(s, contains('15'), reason: lang);
        seen.add(s);
      }
      expect(seen.length, 5, reason: 'на каждом языке своя подпись');
    });
  });

  // ------------------------------------------------------------------ разбор и расчёт

  group('строки закупки: сервер + «до минимума»', () {
    test('разбор рекомендаций: остаток, продажи, прогноз, прошлая закупка', () {
      final rows = ProcRow.parse({
        'results': [_Api.row('p1', 'Мука', stock: 2, rec: 24, perDay: 3, sold30: 84, days: 0.6, status: 'critical', price: 4000, lastDate: '2026-12-10', lastQty: 20), {'product_name': 'без id'}],
      });
      expect(rows, hasLength(1), reason: 'строка без product_id отбрасывается');
      final r = rows.single;
      expect(r.stock, 2);
      expect(r.perDay, 3);
      expect(r.sold30, 84);
      expect(r.daysLeft, 0.6);
      expect(r.status, 'critical');
      expect(r.serverQty, 24);
      expect(r.purchasePrice, 4000);
      expect(r.lastAt, DateTime(2026, 12, 10));
      expect(r.lastQty, 20);
    });

    test('количество = большее из «рекомендует сайт» и «до минимума»; нули не попадают в заказ', () {
      final lines = buildProcLines(
        [
          const ProcRow(id: 'a', name: 'А', stock: 2, serverQty: 24, perDay: 3),
          const ProcRow(id: 'b', name: 'Б', stock: 50, serverQty: 0),
          const ProcRow(id: 'c', name: 'В', stock: 2, serverQty: 0), // по минимуму: 5 − 2 = 3
          const ProcRow(id: 'd', name: 'Г', stock: 1, serverQty: 2), // минимум 10 → 9 больше 2
        ],
        {'c': 5, 'd': 10},
      );
      expect({for (final l in lines) l.id: l.qty}, {'a': 24, 'c': 3, 'd': 9});
      expect(lines.any((l) => l.id == 'b'), isFalse);
    });

    test('весовые — до 0,001, штучные — вверх до целого', () {
      final lines = buildProcLines(
        [
          const ProcRow(id: 'w', name: 'Мясо', unit: 'кг', weighted: true, stock: 0.3333, serverQty: 0),
          const ProcRow(id: 'p', name: 'Хлеб', stock: 0, serverQty: 2.2),
        ],
        {'w': 1},
      );
      expect(lines.firstWhere((l) => l.id == 'w').qty, 0.667);
      expect(lines.firstWhere((l) => l.id == 'p').qty, 3);
    });

    test('сначала кончающиеся (по дням запаса), потом остальные по названию', () {
      final lines = buildProcLines(
        [
          const ProcRow(id: '1', name: 'Яблоки', stock: 5, serverQty: 5, daysLeft: 6, status: 'low'),
          const ProcRow(id: '2', name: 'Арбуз', stock: 5, serverQty: 5, daysLeft: 6, status: 'low'),
          const ProcRow(id: '3', name: 'Молоко', stock: 1, serverQty: 5, daysLeft: 0.5, status: 'critical'),
        ],
        {},
      );
      expect([for (final l in lines) l.id], ['3', '2', '1']);
    });

    test('сумма и итог — только по строкам с закупочной ценой; без цены итога нет', () {
      final a = ProcLine(const ProcRow(id: 'a', name: 'А', serverQty: 10, purchasePrice: 40));
      final b = ProcLine(const ProcRow(id: 'b', name: 'Б', serverQty: 2));
      expect(a.sum, 400);
      expect(b.sum, isNull);
      expect(procTotal([a, b]), 400);
      expect(procTotal([b]), isNull);
    });

    test('«кончается»: нет в наличии, статус critical или хватит на сутки', () {
      expect(ProcLine(const ProcRow(id: 'a', name: 'А', stock: 0, serverQty: 1)).critical, isTrue);
      expect(ProcLine(const ProcRow(id: 'a', name: 'А', stock: 5, serverQty: 1, status: 'critical')).critical, isTrue);
      expect(ProcLine(const ProcRow(id: 'a', name: 'А', stock: 5, serverQty: 1, daysLeft: 1)).critical, isTrue);
      expect(ProcLine(const ProcRow(id: 'a', name: 'А', stock: 5, serverQty: 1, daysLeft: 6, status: 'low')).critical, isFalse);
    });

    test('строка и заказ переживают запись на телефон (JSON): количество, предложение и минимум сохраняются', () {
      final l = ProcLine(const ProcRow(id: 'a', name: 'А', stock: 2, serverQty: 24, perDay: 3, sold30: 84, daysLeft: 0.6, status: 'critical', purchasePrice: 40, lastQty: 20), minQuantity: 5)..qty = 30;
      final o = AiOrder(id: AiOrder.draftId('s1'), supplierId: 's1', supplierName: 'Нур Опт', phone: '0700', lines: [l]);
      final back = AiOrder.fromJson(o.toJson())!;
      expect(back.supplierName, 'Нур Опт');
      expect(back.lines.single.qty, 30);
      expect(back.lines.single.baseQty, 24);
      expect(back.lines.single.minQuantity, 5);
      expect(back.lines.single.row.daysLeft, 0.6);
      expect(back.lines.single.edited, isTrue);
    });
  });

  // ------------------------------------------------------------------ «Почему столько?»

  group('«Почему столько?» — цифры только из данных', () {
    final l = ProcLine(
      ProcRow(id: 'p1', name: 'Мука', stock: 2, serverQty: 24, perDay: 3, sold30: 84, daysLeft: 0.6, lastQty: 20, lastAt: DateTime(2026, 12, 10)),
      minQuantity: 10,
    );

    test('скорость, остаток, расчёт сайта, минимум, прошлая закупка, итог', () {
      final t = procReason(_ru, l);
      expect(t, contains('Продаётся 3 шт в день'));
      expect(t, contains('за 30 дн. — 84'));
      expect(t, contains('Есть 2 шт'));
      expect(t, contains('Расчёт сайта: 24'));
      expect(t, contains('До минимума 10 не хватает 8'));
      expect(t, contains('10.12.2026'));
      expect(t, contains('Предложено: 24'));
    });

    test('нет продаж и расчёта — нет и выдуманных цифр про них', () {
      final t = procReason(_ru, ProcLine(const ProcRow(id: 'a', name: 'А', stock: 2), minQuantity: 5));
      expect(t, contains('Продаж за период нет'));
      expect(t, isNot(contains('Расчёт сайта')));
      expect(t, isNot(contains('Прошлая закупка')));
      expect(t, contains('До минимума 5 не хватает 3'));
    });

    test('поправленное количество видно в тексте', () {
      final edited = ProcLine(const ProcRow(id: 'a', name: 'А', stock: 2, serverQty: 24))..qty = 30;
      expect(procReason(_ru, edited), contains('вы поставили 30'));
    });

    test('5 языков: у каждого свой текст с теми же цифрами', () {
      final seen = <String>{};
      for (final lang in _langs) {
        final t = procReason(_tr(lang), l);
        for (final n in ['84', '24', '10']) {
          expect(t, contains(n), reason: '$lang: $n');
        }
        seen.add(t);
      }
      expect(seen.length, 5);
    });
  });

  // ------------------------------------------------------------------ текст заказа

  group('текст заказа', () {
    final lines = [
      ProcLine(const ProcRow(id: 'a', name: 'Мука', unit: 'шт', serverQty: 10, purchasePrice: 40)),
      ProcLine(const ProcRow(id: 'b', name: 'Соль', unit: 'шт', serverQty: 3)),
      ProcLine(const ProcRow(id: 'c', name: 'Удалённое', unit: 'шт', serverQty: 5, purchasePrice: 10))..qty = 0,
    ];

    test('без права закупки — только название и количество, ни цены, ни суммы', () {
      final t = aiOrderText(_ru, lines, company: 'Магазин');
      expect(t, contains('1. Мука — 10 шт'));
      expect(t, contains('2. Соль — 3 шт'));
      expect(t, isNot(contains('40')));
      expect(t, isNot(contains('Итого')));
      expect(t, isNot(contains('Удалённое')), reason: 'количество 0 — строки нет');
      expect(t, contains('от Магазин'));
    });

    test('с ценами: «× цена = сумма» и итог только по строкам с ценой', () {
      final t = aiOrderText(_ru, lines, withPrices: true);
      expect(t, contains('1. Мука — 10 шт × 40 = 400'));
      expect(t, contains('2. Соль — 3 шт\n'), reason: 'цены нет — без суммы');
      expect(t, contains('Итого: 400'));
    });

    test('5 языков: приветствие и подпись свои', () {
      final seen = <String>{};
      for (final lang in _langs) {
        seen.add(aiOrderText(_tr(lang), lines).split('\n').first);
      }
      expect(seen.length, 5);
      expect(aiOrderText(_en, lines), startsWith('Hello!'));
    });
  });

  // ------------------------------------------------------------------ заказы на телефоне

  group('заказы на телефоне', () {
    AiOrder order(String sid, {String? id, int n = 1}) => AiOrder(id: id ?? AiOrder.draftId(sid), supplierId: sid, supplierName: 'П$sid', lines: [for (var i = 0; i < n; i++) ProcLine(ProcRow(id: 'p$i', name: 'Т$i', serverQty: 5))]);

    test('черновик один на поставщика: повторная запись заменяет, а не плодит', () async {
      await AiOrdersStore.save(db, order('s1'));
      await AiOrdersStore.save(db, order('s1', n: 3));
      final all = await AiOrdersStore.load(db);
      expect(all, hasLength(1));
      expect(all.single.lines, hasLength(3));
    });

    test('отправленный заказ получает свой id, черновик поставщика освобождается', () async {
      final d = AiOrderDraft(order('s1'), db);
      await AiOrdersStore.save(db, d.order);
      await d.markSent(DateTime(2026, 12, 19, 10, 30));
      final all = await AiOrdersStore.load(db);
      expect(all, hasLength(1));
      expect(all.single.isDraft, isFalse);
      expect(all.single.id, startsWith('o'));
      expect(all.single.sentAt, DateTime(2026, 12, 19, 10, 30));
      d.dispose();
    });

    test('правка количества и удаление строки сохраняются сразу', () async {
      final d = AiOrderDraft(order('s1', n: 2), db);
      d.setQty(d.lines.first, 17);
      await Future<void>.delayed(const Duration(milliseconds: 30));
      var all = await AiOrdersStore.load(db);
      expect(all.single.lines.first.qty, 17);
      d.remove(d.lines.first);
      await Future<void>.delayed(const Duration(milliseconds: 30));
      all = await AiOrdersStore.load(db);
      expect(all.single.lines, hasLength(1));
      d.remove(d.lines.first);
      await Future<void>.delayed(const Duration(milliseconds: 30));
      expect(await AiOrdersStore.load(db), isEmpty, reason: 'пустой черновик не хранится');
      d.dispose();
    });

    test('хранится не больше 30 последних заказов', () async {
      for (var i = 0; i < 35; i++) {
        await AiOrdersStore.save(db, order('s$i'));
      }
      expect(await AiOrdersStore.load(db), hasLength(AiOrdersStore.maxOrders));
    });

    test('испорченная запись не ломает: пустой список', () async {
      await db.setSetting(AiOrdersStore.key, '{не json');
      expect(await AiOrdersStore.load(db), isEmpty);
    });
  });

  // ------------------------------------------------------------------ модуль и загрузка

  group('модуль ai_procurement', () {
    test('сервер модуль не присылает — «не предлагается», закрыто; есть, но выключен — закрыто; включён — открыто', () {
      expect(aiProcurementAccess(null), AiProcurementAccess.notOffered);
      expect(aiProcurementOn(FuncModulesSnapshot.parse({'items': []})), isFalse);
      expect(aiProcurementAccess(_mods(on: false)), AiProcurementAccess.off);
      expect(aiProcurementAccess(_mods(on: true)), AiProcurementAccess.on);
      expect(aiProcurementOn(_mods(on: true, expired: true)), isFalse, reason: 'срок модуля вышел');
    });
  });

  group('загрузка рекомендаций', () {
    test('копия на 10 минут: повторное открытие без запросов; «обновить» — с запросом; 404 — null', () async {
      final api = _Api();
      final loader = AiProcurementLoader(api);
      expect((await loader.rows('s1'))!, hasLength(3));
      expect(api.calls.where((c) => c.contains('recommendations')), hasLength(1));
      await loader.rows('s1');
      expect(api.calls.where((c) => c.contains('recommendations')), hasLength(1), reason: 'из копии');
      await loader.rows('s1', force: true);
      expect(api.calls.where((c) => c.contains('recommendations')), hasLength(2));
      expect(await loader.rows('s2'), isNull, reason: '404 — сервер не умеет');
    });

    test('не больше 4 запросов одновременно', () async {
      final api = _Api();
      final loader = AiProcurementLoader(api);
      await runPool([for (var i = 0; i < 12; i++) 's1-$i'], AiProcurementLoader.parallel, (id) async {
        await loader.rows(id);
      });
      expect(api.calls.where((c) => c.contains('recommendations')), hasLength(12));
      expect(api.maxRunning, lessThanOrEqualTo(4));
      expect(api.maxRunning, greaterThan(1));
    });
  });

  // ------------------------------------------------------------------ экраны

  Future<void> pump(WidgetTester t, Widget home, {Size size = const Size(360, 780), String lang = 'ru', bool owner = true, _Api? api, double scale = 1.0}) async {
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
    await t.pumpWidget(
      ProviderScope(
        key: UniqueKey(),
        overrides: [databaseProvider.overrideWithValue(db), sessionProvider.overrideWith(owner ? _Owner.new : _Cashier.new), apiProvider.overrideWithValue(api ?? _Api())],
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
  }

  Future<void> seedMin() async {
    await db.upsertProduct(ProductsCompanion.insert(id: 'p3', name: 'Соль', quantity: const Value(2), minQuantity: const Value(5)));
  }

  void on() => FuncModules.debugSet(_mods(on: true));

  void noOverlapV(WidgetTester t, List<Finder> finders) {
    final screen = t.view.physicalSize / t.view.devicePixelRatio;
    Rect? prev;
    for (final f in finders) {
      if (f.evaluate().isEmpty) continue;
      final r = t.getRect(f.first);
      expect(r.left >= -0.5 && r.right <= screen.width + 0.5, isTrue, reason: '$f выходит за ширину экрана: $r');
      if (prev != null) expect(r.top >= prev.bottom - 0.5, isTrue, reason: '$f налезает на предыдущий ($prev / $r)');
      prev = r;
    }
  }

  group('плитка в «Закупках»', () {
    testWidgets('модуля нет — плитка видна с замком; модуль подключён — без замка', (t) async {
      await pump(t, const PurchasesHubScreen());
      expect(find.byKey(const Key('hub_/admin/ai-procurement')), findsOneWidget);
      expect(find.byKey(const Key('lockAiProcurement')), findsOneWidget);
      on();
      await t.pumpAndSettle();
      expect(find.byKey(const Key('lockAiProcurement')), findsNothing);
      expect(find.text('ИИ-закупщик'), findsOneWidget);
    });

    for (final lang in _langs) {
      testWidgets('раскладка 360 · $lang: плитки без переполнения', (t) async {
        await pump(t, const PurchasesHubScreen(), lang: lang, scale: 1.3);
        expect(t.takeException(), isNull);
        await t.scrollUntilVisible(find.byKey(const Key('hub_/admin/ai-procurement')), 200, scrollable: find.byType(Scrollable).first);
        expect(t.takeException(), isNull);
      });
    }
  });

  group('экран «ИИ-закупщик»: модуль не подключён', () {
    testWidgets('владелец: «Подключается отдельно» и кнопка «Подключить»; список поставщиков не грузится', (t) async {
      final api = _Api();
      await pump(t, const AiProcurementScreen(), api: api);
      expect(find.byKey(const Key('aiLockedPanel')), findsOneWidget);
      expect(find.byKey(const Key('aiLockedConnect')), findsOneWidget);
      expect(api.calls, isEmpty, reason: 'без модуля сервер не спрашиваем');
    });

    testWidgets('кассир: «Обратитесь к владельцу», кнопки «Подключить» нет', (t) async {
      FuncModules.debugSet(_mods(on: false));
      await pump(t, const AiProcurementScreen(), owner: false);
      expect(find.byKey(const Key('aiLockedPanel')), findsOneWidget);
      expect(find.byKey(const Key('aiLockedConnect')), findsNothing);
      expect(find.textContaining('Обратитесь к владельцу'), findsOneWidget);
    });
  });

  group('экран «ИИ-закупщик»: поставщики и заказ', () {
    testWidgets('карточка поставщика: позиции, «кончается», сумма; пустые поставщики не мешают; 404 одного — не ошибка', (t) async {
      on();
      await seedMin();
      await pump(t, const AiProcurementScreen());
      expect(find.byKey(const Key('aiSup_s1')), findsOneWidget);
      expect(find.byKey(const Key('aiSup_s2')), findsNothing, reason: 'сервер не знает адрес — карточки нет');
      expect(find.byKey(const Key('aiSup_s3')), findsNothing, reason: 'заказывать нечего');
      expect(find.text('2 поз.'), findsOneWidget, reason: 'мука (сайт: 24) и соль (до минимума: 3)');
      expect(find.text('Кончается: 1'), findsOneWidget);
      expect(find.textContaining(money(96000)), findsOneWidget, reason: '24 × 4000');
      expect(find.byKey(const Key('aiNothingNote')), findsOneWidget);
    });

    testWidgets('«Заказ по минимуму» не дублируется — только кнопка-ссылка', (t) async {
      on();
      await pump(t, const AiProcurementScreen());
      expect(find.byKey(const Key('aiToMin')), findsOneWidget);
    });

    testWidgets('кассир с закупками: суммы и итоги скрыты', (t) async {
      on();
      await seedMin();
      await pump(t, const AiProcurementScreen(), owner: false);
      expect(find.byKey(const Key('aiSup_s1')), findsOneWidget);
      expect(find.textContaining(money(96000)), findsNothing);
      await t.tap(find.byKey(const Key('aiSup_s1')));
      await t.pumpAndSettle();
      expect(find.byKey(const Key('aiTotal')), findsNothing);
      expect(find.byKey(const Key('aiWithPrices')), findsNothing);
      expect(find.byKey(const Key('aiSum_p1')), findsNothing);
      expect(find.byKey(const Key('aiLine_p1')), findsOneWidget);
    });

    testWidgets('нет связи — понятная ошибка и «Повторить»', (t) async {
      on();
      final api = _Api()..suppliersFail = true;
      await pump(t, const AiProcurementScreen(), api: api);
      expect(find.byKey(const Key('aiError')), findsOneWidget);
      expect(find.text('Нет связи'), findsOneWidget);
    });

    testWidgets('открыть заказ: строки, «+/−» меняют количество и сразу сохраняются черновиком; «Почему столько?» раскрывается', (t) async {
      on();
      await seedMin();
      await pump(t, const AiProcurementScreen());
      await t.tap(find.byKey(const Key('aiSup_s1')));
      await t.pumpAndSettle();
      expect(find.byKey(const Key('aiLine_p1')), findsOneWidget);
      expect(find.byKey(const Key('aiLine_p3')), findsOneWidget);
      expect(find.byKey(const Key('aiLine_p2')), findsNothing, reason: 'хватает — в заказ не входит');
      expect(t.widget<Text>(find.descendant(of: find.byKey(const Key('aiQty_p1')), matching: find.byType(Text))).data, '24');
      expect(t.widget<Text>(find.descendant(of: find.byKey(const Key('aiQty_p3')), matching: find.byType(Text))).data, '3', reason: '5 − 2 до минимума');

      await t.tap(find.byKey(const Key('aiPlus_p1')));
      await t.pumpAndSettle();
      expect(t.widget<Text>(find.descendant(of: find.byKey(const Key('aiQty_p1')), matching: find.byType(Text))).data, '25');
      final saved = await t.runAsync(() => AiOrdersStore.load(db));
      expect(saved!.single.id, 'draft:s1');
      expect(saved.single.lines.firstWhere((l) => l.id == 'p1').qty, 25);

      expect(find.byKey(const Key('aiReason_p1')), findsNothing);
      await t.tap(find.byKey(const Key('aiWhy_p1')));
      await t.pumpAndSettle();
      final why = t.widget<Text>(find.byKey(const Key('aiReason_p1'))).data!;
      expect(why, contains('Продаётся 3 шт в день'));
      expect(why, contains('вы поставили 25'));
      expect(find.byKey(const Key('aiTotal')), findsOneWidget);
    });

    testWidgets('число в центре: ввод количества', (t) async {
      on();
      await pump(t, const AiProcurementScreen());
      await t.tap(find.byKey(const Key('aiSup_s1')));
      await t.pumpAndSettle();
      await t.tap(find.byKey(const Key('aiQty_p1')));
      await t.pumpAndSettle();
      await t.enterText(find.byType(TextField).last, '30');
      await t.tap(find.text('Готово'));
      await t.pumpAndSettle();
      expect(t.widget<Text>(find.descendant(of: find.byKey(const Key('aiQty_p1')), matching: find.byType(Text))).data, '30');
    });

    testWidgets('смахнуть строку и нажать «Убрать» — строки нет и в сохранённом черновике', (t) async {
      on();
      await seedMin();
      await pump(t, const AiProcurementScreen());
      await t.tap(find.byKey(const Key('aiSup_s1')));
      await t.pumpAndSettle();
      await t.drag(find.byKey(const Key('aiLine_p3')), const Offset(-300, 0));
      await t.pumpAndSettle();
      await t.tap(find.text('Убрать').last);
      await t.pumpAndSettle();
      expect(find.byKey(const Key('aiLine_p3')), findsNothing);
      final saved = await t.runAsync(() => AiOrdersStore.load(db));
      expect(saved!.single.lines.map((l) => l.id), ['p1']);
    });

    testWidgets('вернулись на список: у поставщика «Есть черновик», заказ виден в «Заказах на этом телефоне»; открыть повторно — правки на месте', (t) async {
      on();
      await pump(t, const AiProcurementScreen());
      await t.tap(find.byKey(const Key('aiSup_s1')));
      await t.pumpAndSettle();
      await t.tap(find.byKey(const Key('aiPlus_p1')));
      await t.pumpAndSettle();
      await t.tap(find.byType(BackSquare));
      await t.pumpAndSettle();
      expect(find.text('Есть черновик'), findsOneWidget);
      expect(find.byKey(const Key('aiOrder_draft:s1')), findsOneWidget);
      await t.tap(find.byKey(const Key('aiSup_s1')));
      await t.pumpAndSettle();
      expect(t.widget<Text>(find.descendant(of: find.byKey(const Key('aiQty_p1')), matching: find.byType(Text))).data, '25', reason: 'черновик с правкой, а не пересчёт заново');
      await t.tap(find.byKey(const Key('aiRecalc')));
      await t.pumpAndSettle();
      expect(t.widget<Text>(find.descendant(of: find.byKey(const Key('aiQty_p1')), matching: find.byType(Text))).data, '24', reason: '«Пересчитать» возвращает расчёт');
    });

    testWidgets('удалить сохранённый заказ — после подтверждения', (t) async {
      on();
      await t.runAsync(() => AiOrdersStore.save(db, AiOrder(id: AiOrder.draftId('s1'), supplierId: 's1', supplierName: 'ОсОО Нур Опт', lines: [ProcLine(const ProcRow(id: 'p1', name: 'Мука', serverQty: 5))])));
      await pump(t, const AiProcurementScreen());
      expect(find.byKey(const Key('aiOrder_draft:s1')), findsOneWidget);
      await t.tap(find.byKey(const Key('aiOrderDel_draft:s1')));
      await t.pumpAndSettle();
      await t.tap(find.byKey(const Key('aiDeleteConfirm')));
      await t.pumpAndSettle();
      expect(find.byKey(const Key('aiOrder_draft:s1')), findsNothing);
      expect(await t.runAsync(() => AiOrdersStore.load(db)), isEmpty);
    });

    testWidgets('все поставщики без адреса рекомендаций — подсказка про «Заказ по минимуму»', (t) async {
      on();
      final api = _Api();
      await pump(t, const AiProcurementScreen(), api: _OnlyNotFound(api));
      expect(find.byKey(const Key('aiUnsupported')), findsOneWidget);
    });
  });

  group('раскладка: 360 dp, планшет, крупный шрифт, 5 языков', () {
    for (final size in [..._sizes, const Size(360, 640)]) {
      for (final lang in _langs) {
        testWidgets('${size.width.toInt()}×${size.height.toInt()} · $lang · ×1,3: список и заказ без переполнения, строки не налезают', (t) async {
          on();
          await seedMin();
          await pump(t, const AiProcurementScreen(), size: size, lang: lang, scale: 1.3);
          expect(t.takeException(), isNull);
          expect(find.byKey(const Key('aiSup_s1')), findsOneWidget);
          await t.tap(find.byKey(const Key('aiSup_s1')));
          await t.pumpAndSettle();
          await t.tap(find.byKey(const Key('aiWhy_p1')));
          await t.pumpAndSettle();
          await t.scrollUntilVisible(find.byKey(const Key('aiWhy_p3')), 100, scrollable: find.byType(Scrollable).first);
          await t.ensureVisible(find.byKey(const Key('aiWhy_p3')));
          await t.pumpAndSettle();
          await t.tap(find.byKey(const Key('aiWhy_p3')));
          await t.pumpAndSettle();
          expect(t.takeException(), isNull);
          await t.drag(find.byType(Scrollable).first, const Offset(0, 2000));
          await t.pumpAndSettle();
          noOverlapV(t, [find.byKey(const Key('aiLine_p1')), find.byKey(const Key('aiLine_p3'))]);
          await t.drag(find.byType(Scrollable).first, const Offset(0, -2000));
          await t.pumpAndSettle();
          expect(t.takeException(), isNull);
          noOverlapV(t, [find.byKey(const Key('aiSendWa')), find.byKey(const Key('aiShare'))]);
        });
      }
    }

    for (final lang in _langs) {
      testWidgets('модуль не подключён · $lang · 360: панель без переполнения', (t) async {
        await pump(t, const AiProcurementScreen(), lang: lang, scale: 1.3);
        expect(t.takeException(), isNull);
      });
    }
  });

  // ------------------------------------------------------------------ метка «подорожал» в приёмке

  group('приёмка: метка «подорожал»', () {
    Future<void> pumpReceive(WidgetTester t, List<ReceiveLine> lines, {Size size = const Size(700, 1400), String lang = 'ru'}) async {
      final s = StockServer();
      final api = FakeApi((m, p, b, q) => s.handle(m, p, b, q))..attach(_s());
      t.view.physicalSize = size;
      t.view.devicePixelRatio = 1;
      addTearDown(t.view.reset);
      await t.pumpWidget(
        ProviderScope(
          overrides: [databaseProvider.overrideWithValue(db), apiProvider.overrideWithValue(api), sessionProvider.overrideWith(_Owner.new)],
          child: MaterialApp(
            theme: buildTheme(dark: false),
            locale: Locale(lang),
            supportedLocales: AppLocalizations.supportedLocales,
            localizationsDelegates: const [AppLocalizations.delegate, GlobalMaterialLocalizations.delegate, GlobalWidgetsLocalizations.delegate, GlobalCupertinoLocalizations.delegate],
            home: AdminReceiveScreen(initialLines: lines),
          ),
        ),
      );
      await t.pump();
    }

    testWidgets('карточка: 100 → 120 (+20 %) — метка; 100 → 105 — нет; новый товар — нет', (t) async {
      await pumpReceive(t, [
        ReceiveLine(productId: 'p1', name: 'Масло', before: 3, qty: 2, oldCost: 100, cost: 120, price: 150),
        ReceiveLine(productId: 'p2', name: 'Вода', before: 3, qty: 2, oldCost: 100, cost: 105, price: 150),
        ReceiveLine(productId: 'p3', name: 'Новое', qty: 2, cost: 500, price: 600, isNew: true),
      ]);
      expect(find.text('Подорожал на 20 %'), findsOneWidget);
      expect(find.textContaining('Подорожал'), findsOneWidget);
      expect(t.takeException(), isNull);
    });

    testWidgets('цена снижена и прошлой цены нет — метки нет', (t) async {
      await pumpReceive(t, [
        ReceiveLine(productId: 'p1', name: 'Масло', before: 3, qty: 2, oldCost: 100, cost: 80, price: 150),
        ReceiveLine(productId: 'p2', name: 'Вода', before: 3, qty: 2, oldCost: 0, cost: 80, price: 150),
      ]);
      expect(find.textContaining('Подорожал'), findsNothing);
    });

    for (final lang in _langs) {
      testWidgets('карточка 360 · $lang · ×1: метка без переполнения', (t) async {
        await pumpReceive(t, [ReceiveLine(productId: 'p1', name: 'Масло подсолнечное рафинированное 5 л', before: 3, qty: 2, oldCost: 100, cost: 130, price: 150)], size: const Size(360, 800), lang: lang);
        expect(t.takeException(), isNull);
        expect(find.textContaining('30'), findsWidgets);
      });
    }

    testWidgets('широкая таблица (планшет): метка в подписи строки', (t) async {
      t.view.physicalSize = const Size(1280, 800);
      t.view.devicePixelRatio = 1;
      addTearDown(t.view.reset);
      final line = ReceiveLine(productId: 'p1', name: 'Масло', before: 3, qty: 2, oldCost: 100, cost: 138, price: 150);
      await t.pumpWidget(
        MaterialApp(
          theme: buildTheme(dark: false),
          locale: const Locale('ru'),
          supportedLocales: AppLocalizations.supportedLocales,
          localizationsDelegates: const [AppLocalizations.delegate, GlobalMaterialLocalizations.delegate, GlobalWidgetsLocalizations.delegate, GlobalCupertinoLocalizations.delegate],
          home: Scaffold(
            body: ReceiveWideRow(
              line: line,
              cost: TextEditingController(text: '138'),
              price: TextEditingController(text: '150'),
              markup: TextEditingController(text: '8'),
              onCost: (_) {},
              onPrice: (_) {},
              onMarkup: (_) {},
              onQtyMinus: () {},
              onQtyPlus: () {},
              onQtyTap: () {},
              onRemove: () {},
            ),
          ),
        ),
      );
      await t.pump();
      expect(find.textContaining('Подорожал на 38 %'), findsOneWidget);
      expect(t.takeException(), isNull);
    });
  });

  // ------------------------------------------------------------------ 2026-12-19: шесть мелочей

  group('мелочи 19.12', () {
    AiOrder ord(String sid, {int n = 1, DateTime? createdAt}) => AiOrder(id: AiOrder.draftId(sid), supplierId: sid, supplierName: 'П$sid', createdAt: createdAt, lines: [for (var i = 0; i < n; i++) ProcLine(ProcRow(id: 'p$i', name: 'Т$i', serverQty: 5))]);

    test('п.3: 404 на второй странице — уже собранные строки, не null; признак «неполно»', () async {
      final loader = AiProcurementLoader(_Paged(notFoundFrom: 2, lastPage: 3));
      final rows = await loader.rows('s1');
      expect(rows, isNotNull);
      expect(rows, hasLength(3), reason: 'строки первой страницы не теряются');
      expect(loader.isPartial('s1'), isTrue);
    });

    test('п.3: 404 на первой странице — по-прежнему null (сервер не умеет)', () async {
      final loader = AiProcurementLoader(_Paged(notFoundFrom: 1));
      expect(await loader.rows('s1'), isNull);
    });

    test('п.3: упёрлись в maxPages — строки отдаются, признак «неполно» стоит', () async {
      final api = _Paged(endless: true);
      final loader = AiProcurementLoader(api);
      final rows = await loader.rows('s1');
      expect(api.pages, AiProcurementLoader.maxPages);
      expect(rows, hasLength(3 * AiProcurementLoader.maxPages));
      expect(loader.isPartial('s1'), isTrue);
    });

    test('п.3: все страницы получены — признака нет', () async {
      final loader = AiProcurementLoader(_Paged(lastPage: 2));
      expect((await loader.rows('s1'))!, hasLength(6));
      expect(loader.isPartial('s1'), isFalse);
    });

    test('п.4: ноль и отрицательное количество строку не удаляют и не меняют', () async {
      final d = AiOrderDraft(ord('s1', n: 2), db);
      final l = d.lines.first;
      final before = l.qty;
      d.setQty(l, 0);
      d.setQty(l, -3);
      await Future<void>.delayed(const Duration(milliseconds: 30));
      expect(d.lines, hasLength(2));
      expect(l.qty, before);
      d.setQty(l, 7);
      expect(l.qty, 7, reason: 'обычная правка работает');
      d.remove(l);
      expect(d.lines, hasLength(1), reason: 'смахивание удаляет');
      await Future<void>.delayed(const Duration(milliseconds: 30));
      d.dispose();
    });

    test('п.6: параллельные save и remove не теряют записи (очередь)', () async {
      await AiOrdersStore.save(db, ord('s1'));
      await Future.wait([
        AiOrdersStore.save(db, ord('s2')),
        AiOrdersStore.remove(db, AiOrder.draftId('s1')),
        AiOrdersStore.save(db, ord('s3')),
      ]);
      final ids = [for (final o in await AiOrdersStore.load(db)) o.id]..sort();
      expect(ids, ['draft:s2', 'draft:s3']);
    });

    test('п.6: save, затем сразу remove — черновик не воскресает', () async {
      final f = [AiOrdersStore.save(db, ord('s1')), AiOrdersStore.remove(db, AiOrder.draftId('s1'))];
      await Future.wait(f);
      expect(await AiOrdersStore.load(db), isEmpty);
    });

    test('п.5: дата расчёта — в JSON с обратной совместимостью; старый черновик определяется', () {
      final old = ord('s1', createdAt: DateTime(2026, 12, 18, 9, 5));
      expect(old.isStaleDraft(DateTime(2026, 12, 19, 9, 5)), isTrue);
      expect(old.isStaleDraft(DateTime(2026, 12, 18, 9, 30)), isFalse);
      old.calcAt = DateTime(2026, 12, 19, 9, 0);
      expect(old.isStaleDraft(DateTime(2026, 12, 19, 9, 30)), isFalse, reason: 'пересчитан недавно');
      final back = AiOrder.fromJson(old.toJson())!;
      expect(back.calcAt, DateTime(2026, 12, 19, 9, 0));
      final legacy = old.toJson()..remove('ca');
      expect(AiOrder.fromJson(legacy)!.calcAt, isNull, reason: 'запись без поля читается');
      expect(AiOrder.fromJson(legacy)!.calcTime, DateTime(2026, 12, 18, 9, 5), reason: 'тогда считаем от создания');
    });
  });

  group('мелочи 19.12 · экраны', () {
    Future<void> pumpScreen(WidgetTester t, Widget home) async {
      t.view.physicalSize = const Size(360, 780);
      t.view.devicePixelRatio = 1;
      addTearDown(t.view.reset);
      await t.pumpWidget(
        ProviderScope(
          key: UniqueKey(),
          overrides: [databaseProvider.overrideWithValue(db), sessionProvider.overrideWith(_Owner.new), apiProvider.overrideWithValue(_Api())],
          child: MaterialApp(
            theme: buildTheme(dark: false),
            locale: const Locale('ru'),
            supportedLocales: AppLocalizations.supportedLocales,
            localizationsDelegates: const [AppLocalizations.delegate, GlobalMaterialLocalizations.delegate, GlobalWidgetsLocalizations.delegate, GlobalCupertinoLocalizations.delegate],
            home: home,
          ),
        ),
      );
      await t.pumpAndSettle();
    }

    String qtyOf(WidgetTester t, String id) => t.widget<Text>(find.descendant(of: find.byKey(Key('aiQty_$id')), matching: find.byType(Text))).data!;

    for (final input in ['0', '']) {
      testWidgets('п.4: в окне количества «${input.isEmpty ? 'пусто' : input}» — прежнее количество, строка на месте', (t) async {
        FuncModules.debugSet(_mods(on: true));
        await pumpScreen(t, const AiProcurementScreen());
        await t.tap(find.byKey(const Key('aiSup_s1')));
        await t.pumpAndSettle();
        await t.tap(find.byKey(const Key('aiQty_p1')));
        await t.pumpAndSettle();
        await t.enterText(find.byType(TextField).last, input);
        await t.tap(find.text('Готово'));
        await t.pumpAndSettle();
        expect(find.byKey(const Key('aiLine_p1')), findsOneWidget);
        expect(qtyOf(t, 'p1'), '24');
      });
    }

    testWidgets('п.2: модуль подключили, пока экран открыт — замок сменяется списком', (t) async {
      await pumpScreen(t, const AiProcurementScreen());
      expect(find.byKey(const Key('aiLockedPanel')), findsOneWidget);
      FuncModules.debugSet(_mods(on: true));
      await t.pumpAndSettle();
      expect(find.byKey(const Key('aiLockedPanel')), findsNothing);
      expect(find.byKey(const Key('aiSup_s1')), findsOneWidget);
    });

    testWidgets('п.5: старый черновик — пометка с датой и «Пересчитать»; после пересчёта пометки нет', (t) async {
      FuncModules.debugSet(_mods(on: true));
      final old = DateTime.now().subtract(const Duration(days: 2));
      await t.runAsync(() => AiOrdersStore.save(db, AiOrder(id: AiOrder.draftId('s1'), supplierId: 's1', supplierName: 'ОсОО Нур Опт', createdAt: old, lines: [ProcLine(ProcRow(id: 'p1', name: 'Мука', serverQty: 5, stock: 1))])));
      await pumpScreen(t, const AiProcurementScreen());
      await t.tap(find.byKey(const Key('aiSup_s1')));
      await t.pumpAndSettle();
      final note = t.widget<Text>(find.byKey(const Key('aiStaleDraft'))).data!;
      final dd = old.day.toString().padLeft(2, '0'), mm = old.month.toString().padLeft(2, '0');
      expect(note, contains('Черновик от $dd.$mm'));
      expect(note, contains('Пересчитать'));
      await t.tap(find.byKey(const Key('aiRecalc')));
      await t.pumpAndSettle();
      expect(find.byKey(const Key('aiStaleDraft')), findsNothing);
    });
  });
}

/// Перевод по коду языка (как `context.t5`).
T5 _tr(String lang) => (ru, ky, uz, en, tr) => switch (lang) {
  'ky' => ky,
  'uz' => uz,
  'en' => en,
  'tr' => tr,
  _ => ru,
};

/// Сервер без адреса рекомендаций: любой поставщик отвечает 404.
class _OnlyNotFound extends _Api {
  _OnlyNotFound(this.inner);
  final _Api inner;
  @override
  Future<dynamic> get(String path, {Map<String, dynamic>? query, Duration? timeout}) async {
    if (path.contains('recommendations')) throw ApiException('not found', status: 404);
    return inner.get(path, query: query, timeout: timeout);
  }
}

/// Рекомендации по страницам: по 3 строки на страницу; [notFoundFrom] — с этой страницы 404; [endless] — «next» есть всегда; [lastPage] — последняя страница.
class _Paged extends _Api {
  _Paged({this.notFoundFrom, this.endless = false, this.lastPage = 1});
  final int? notFoundFrom;
  final bool endless;
  final int lastPage;
  int pages = 0;
  @override
  Future<dynamic> get(String path, {Map<String, dynamic>? query, Duration? timeout}) async {
    final page = (query?['page'] as int?) ?? 1;
    if (notFoundFrom != null && page >= notFoundFrom!) throw ApiException('not found', status: 404);
    pages++;
    return {
      'results': [for (var i = 0; i < 3; i++) _Api.row('p${page}_$i', 'Т$page-$i', stock: 1, rec: 5)],
      'next': endless || page < lastPage ? 'x' : null,
    };
  }
}
