// 2026-12-16 (аудит 16.12, склад 07.12): «Быстрая приёмка» (приход одной суммой, kind = quick, как в кассе) и «Заказ по минимуму».
// Проверяется: расчёт «до нормы», разбор суммы и разбиение «сразу / в долг», тело запроса, доступ по модулю «Закупки» и правам сотрудника,
// раскладка 360×780 и 1280×800 на 5 языках (поля не налезают, переполнения нет), отправка и отказы сервера (фейк, сети нет).
import 'package:drift/drift.dart' show Value;
import 'package:drift/native.dart';
import 'package:flutter/material.dart';
import 'package:flutter/services.dart' show FontLoader, rootBundle;
import 'package:flutter_localizations/flutter_localizations.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:nurmarket/core/api/api_client.dart';
import 'package:nurmarket/core/api/server_capabilities.dart';
import 'package:nurmarket/core/api/session_store.dart';
import 'package:nurmarket/core/db/database.dart';
import 'package:nurmarket/core/mode/plan_info.dart';
import 'package:nurmarket/core/modules/func_modules.dart';
import 'package:nurmarket/core/modules/paid_tools.dart';
import 'package:nurmarket/core/providers.dart';
import 'package:nurmarket/core/theme/theme.dart';
import 'package:nurmarket/features/admin/min_order.dart';
import 'package:nurmarket/features/admin/quick_receipt.dart';
import 'package:nurmarket/features/sale/catalog_repository.dart';
import 'package:nurmarket/l10n/app_localizations.dart';

Session _s({bool owner = true, List<String>? perms}) => Session(email: 'o@x.kg', access: 'a', refresh: 'r', userId: 'u', userName: 'Айгерим', role: owner ? 'owner' : 'cashier', isOwner: owner, companyName: 'Магазин', cashboxId: '1', perms: perms);

class _Owner extends SessionController {
  @override
  Session? build() => _s();
}

class _Cashier extends SessionController {
  @override
  Session? build() => _s(owner: false);
}

/// Фейк сервера: поставщики и приход. [answer] решает, чем ответить на POST прихода.
class _Api extends ApiClient {
  _Api({this.answer}) : super(SessionStore());
  final Future<dynamic> Function(String path, Object? body, Map<String, String>? headers)? answer;
  final posts = <({String path, Object? body, Map<String, String>? headers})>[];

  /// 2026-12-18: что вернёт список приходов (проверка «записан ли приход» после обрыва); [receiptsFail] — списка нет (связи нет).
  List<Map<String, Object?>> receipts = [];
  bool receiptsFail = false;
  int receiptLookups = 0;

  @override
  Future<dynamic> get(String path, {Map<String, dynamic>? query, Duration? timeout}) async {
    if (path.contains('suppliers/receipts')) {
      receiptLookups++;
      if (receiptsFail) throw ApiException('timeout');
      return {'results': receipts};
    }
    if (path.contains('clients')) {
      return {
        'results': [
          {'id': 's1', 'full_name': 'ОсОО Нур Опт'},
          {'id': 's2', 'full_name': 'ИП Азамат'},
        ],
      };
    }
    return {'results': <dynamic>[]};
  }

  @override
  Future<dynamic> post(String path, {Object? body, Map<String, String>? headers, Duration? timeout}) async {
    posts.add((path: path, body: body, headers: headers));
    return answer == null ? {'id': 'r1'} : answer!(path, body, headers);
  }
}

/// 2026-12-18: каталог без сети — экран «Заказ по минимуму» теперь сверяет остатки перед списком; фейк считает вызовы и может «не дозвониться».
class _Catalog extends CatalogRepository {
  _Catalog(super.api, super.db);
  int syncs = 0;
  bool offline = false;

  @override
  Future<int> sync({bool full = false}) async {
    syncs++;
    if (offline) throw ApiException('offline');
    return 0;
  }
}

PlanInfo _plan(String code) => PlanInfo(code: code, present: true);

FuncModulesSnapshot _snap({required bool purchasingOn}) => FuncModulesSnapshot.parse({
  'plan': 'start',
  'items': [
    {'id': 'purchasing', 'enabled': purchasingOn, 'source': purchasingOn ? 'purchased' : '', 'monthly': 150},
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

void main() {
  late AppDatabase db;

  setUpAll(() async {
    TestWidgetsFlutterBinding.ensureInitialized();
    await _fonts();
  });
  setUp(() {
    db = AppDatabase(NativeDatabase.memory());
    FuncModules.debugSet(null);
    ServerCapabilities.debugSet(null);
  });
  tearDown(() async {
    FuncModules.debugSet(null);
    ServerCapabilities.debugSet(null);
    await db.close();
  });

  // ------------------------------------------------------------------ расчёт «до нормы»

  group('заказ по минимуму: расчёт до нормы', () {
    test('ниже минимума — только когда минимум задан и остаток строго меньше', () {
      expect(isBelowMin(3, 10), isTrue);
      expect(isBelowMin(10, 10), isFalse, reason: 'при равенстве заказывать нечего');
      expect(isBelowMin(12, 10), isFalse);
      expect(isBelowMin(0, 0), isFalse, reason: 'минимум не задан');
      expect(isBelowMin(-2, 5), isTrue);
    });

    test('сколько заказать: минимум − остаток, вверх до целого', () {
      expect(orderNeed(3, 10), 7);
      expect(orderNeed(9.2, 10), 1, reason: '0,8 → 1 шт.');
      expect(orderNeed(10, 10), 0);
      expect(orderNeed(2, 0), 0);
    });

    test('отрицательный остаток считается нулём', () {
      expect(orderNeed(-4, 5), 5);
    });

    test('весовой товар — до 0,001', () {
      expect(orderNeed(0.35, 1, weighted: true), 0.65);
      expect(orderNeed(0.3333, 1, weighted: true), 0.667);
    });

    test('итог по закупочным: только строки с ценой; цен нет совсем — null', () {
      final a = MinOrderLine(id: 'a', name: 'A', unit: 'шт', stock: 0, minQuantity: 5, weighted: false, qty: 5, purchasePrice: 20);
      final b = MinOrderLine(id: 'b', name: 'B', unit: 'шт', stock: 0, minQuantity: 2, weighted: false, qty: 2);
      expect(a.sum, 100);
      expect(b.sum, isNull);
      expect(minOrderTotal([a, b]), 100);
      expect(minOrderTotal([b]), isNull);
    });

    test('список из базы: услуги, товары без минимума и «в норме» не входят; количество до нормы', () async {
      await db.upsertProduct(ProductsCompanion.insert(id: '1', name: 'Мука', quantity: const Value(3), minQuantity: const Value(10), purchasePrice: const Value(40)));
      await db.upsertProduct(ProductsCompanion.insert(id: '2', name: 'Сахар', quantity: const Value(10), minQuantity: const Value(10)));
      await db.upsertProduct(ProductsCompanion.insert(id: '3', name: 'Соль', quantity: const Value(1)));
      await db.upsertProduct(ProductsCompanion.insert(id: '4', name: 'Доставка', quantity: const Value(0), minQuantity: const Value(5), isService: const Value(true)));
      await db.upsertProduct(ProductsCompanion.insert(id: '5', name: 'Рис', quantity: const Value(0), minQuantity: const Value(4)));
      final lines = await loadMinOrderLines(db);
      expect([for (final l in lines) l.name], ['Мука', 'Рис'], reason: 'по названию; Сахар в норме, Соль без минимума, Доставка — услуга');
      expect([for (final l in lines) l.qty], [7, 4]);
    });
  });

  // ------------------------------------------------------------------ правила быстрого прихода

  group('быстрая приёмка: правила суммы и оплаты', () {
    test('разбор суммы', () {
      expect(QuickAmount.parse('1500').value, 1500);
      expect(QuickAmount.parse('1 500,50').value, 1500.5);
      expect(QuickAmount.parse('').problem, QuickProblem.emptyTotal);
      expect(QuickAmount.parse('abc').problem, QuickProblem.badTotal);
      expect(QuickAmount.parse('-5').problem, QuickProblem.badTotal);
      expect(QuickAmount.parse('1,000').problem, QuickProblem.totalAmbiguous, reason: 'тысяча или единица — не угадываем');
      expect(QuickAmount.parse('12.500').problem, QuickProblem.totalAmbiguous);
      expect(QuickAmount.parse('10.1234').problem, QuickProblem.tooManyDecimals);
    });

    QuickReceiptPlan plan(QuickPay p, double total, {double paid = 0, int days = 30, bool supplier = true, bool cash = true}) =>
        QuickReceiptPlan.build(pay: p, total: total, paidNow: paid, dueDays: days, hasSupplier: supplier, canPayFromCash: cash);

    test('наличными — вся сумма сразу; в долг — вся в долг; часть — остаток в долг', () {
      expect((plan(QuickPay.cash, 1000).paid, plan(QuickPay.cash, 1000).debt), (1000.0, 0.0));
      expect((plan(QuickPay.debt, 1000).paid, plan(QuickPay.debt, 1000).debt), (0.0, 1000.0));
      final p = plan(QuickPay.partial, 1000, paid: 300);
      expect(p.ok, isTrue);
      expect((p.paid, p.debt), (300.0, 700.0));
    });

    test('отказы: нет поставщика, нулевая сумма, часть = 0 или ≥ суммы, срок вне 1…3650', () {
      expect(plan(QuickPay.cash, 1000, supplier: false).problem, QuickProblem.noSupplier);
      expect(plan(QuickPay.cash, 0).problem, QuickProblem.totalNotPositive);
      expect(plan(QuickPay.partial, 1000, paid: 0).problem, QuickProblem.paidNotPositive);
      expect(plan(QuickPay.partial, 1000, paid: 1000).problem, QuickProblem.paidNotBelowTotal);
      expect(plan(QuickPay.debt, 1000, days: 0).problem, QuickProblem.badTerm);
      expect(plan(QuickPay.debt, 1000, days: 3651).problem, QuickProblem.badTerm);
      expect(plan(QuickPay.cash, 1000, days: 0).ok, isTrue, reason: 'срок нужен только когда есть долг');
    });

    test('платить из кассы компании — только владельцу и администратору; в долг можно всем', () {
      expect(plan(QuickPay.cash, 1000, cash: false).problem, QuickProblem.cashNotAllowed);
      expect(plan(QuickPay.partial, 1000, paid: 100, cash: false).problem, QuickProblem.cashNotAllowed);
      expect(plan(QuickPay.debt, 1000, cash: false).ok, isTrue);
    });

    test('очень большая сумма требует подтверждения', () {
      expect(QuickReceiptPlan.isLarge(9999999), isFalse);
      expect(QuickReceiptPlan.isLarge(10000000), isTrue);
    });

    test('тело запроса как у кассы: kind quick, items пуст, ключ повтора; долг — без кассы расходов', () {
      final today = DateTime(2026, 12, 16);
      final debt = quickReceiptBody(pay: QuickPay.debt, total: 1000, paid: 0, key: 'abc-def', today: today, dueDays: 14, docNumber: ' Н-5 ', comment: 'заметка');
      expect(debt['kind'], 'quick');
      expect(debt['items'], isEmpty);
      expect(debt['total_amount'], '1000.00');
      expect(debt['payment_type'], 'debt');
      expect(debt['create_deal'], true);
      expect(debt['idempotency_key'], 'quick-abc-def');
      expect(debt['document_date'], '2026-12-16');
      expect(debt['document_number'], 'Н-5');
      expect(debt['first_due_date'], '2026-12-30');
      expect(debt.containsKey('cashbox_role'), isFalse);
      expect(debt.containsKey('paid_amount'), isFalse);
      expect(debt['comment'], contains('заметка'));
      expect(debt['comment'], contains('quick:abcdef'));

      final part = quickReceiptBody(pay: QuickPay.partial, total: 1000, paid: 300, key: 'k', today: today, dueDays: 7);
      expect(part['payment_type'], 'prepayment');
      expect(part['paid_amount'], '300.00');
      expect(part['first_due_date'], '2026-12-23');
      expect(part['cashbox_role'], 'expense_variable');

      final cash = quickReceiptBody(pay: QuickPay.cash, total: 1000, paid: 1000, key: 'k', today: today, dueDays: 7);
      expect(cash['payment_type'], 'cash');
      expect(cash.containsKey('first_due_date'), isFalse);
      expect(cash['cashbox_role'], 'expense_variable');
      expect(cash.containsKey('document_number'), isFalse);
    });
  });

  // ------------------------------------------------------------------ доступ по модулю

  group('доступ: модуль «Закупки» и права сотрудника', () {
    test('оба раздела закрываются модулем «Закупки» на «Старте», когда он не подключён', () {
      for (final route in ['/admin/quick-receipt', '/admin/min-order']) {
        final tool = PaidTools.toolForRoute(route)!;
        expect(PaidTools.moduleOf(tool), 'purchasing');
        expect(PaidTools.isLocked(tool, plan: _plan('start'), modules: _snap(purchasingOn: false)), isTrue, reason: route);
        expect(PaidTools.isLocked(tool, plan: _plan('start'), modules: _snap(purchasingOn: true)), isFalse, reason: route);
        expect(PaidTools.isLocked(tool, plan: _plan('standard'), modules: _snap(purchasingOn: false)), isFalse, reason: '«Стандарт» — всё открыто');
        expect(PaidTools.isLocked(tool, plan: _plan('start'), modules: null), isFalse, reason: 'нет ответа сервера — не закрываем');
      }
    });

    test('сотруднику без закупок и склада разделы закрыты; владельцу и кассиру со складом и закупками — открыты', () {
      for (final route in ['/admin/quick-receipt', '/admin/min-order']) {
        expect(_s(owner: false, perms: const []).canRoute(route), isFalse, reason: route);
        expect(_s(owner: false, perms: const [Session.viewProducts]).canRoute(route), isFalse, reason: 'склад без закупок');
        expect(_s(owner: false, perms: const [Session.viewProducts, Session.procurement]).canRoute(route), isTrue, reason: route);
        expect(_s().canRoute(route), isTrue);
      }
    });
  });

  // ------------------------------------------------------------------ экраны

  Future<void> pump(WidgetTester t, Widget home, {Size size = const Size(360, 780), String lang = 'ru', bool owner = true, _Api? api, double scale = 1.0, _Catalog? catalog}) async {
    t.view.physicalSize = size * 2;
    t.view.devicePixelRatio = 2.0;
    t.view.display.size = size * 2;
    t.view.display.devicePixelRatio = 2.0;
    t.platformDispatcher.textScaleFactorTestValue = scale;
    final theApi = api ?? _Api();
    addTearDown(() {
      t.view.resetPhysicalSize();
      t.view.resetDevicePixelRatio();
      t.view.display.reset();
      t.platformDispatcher.clearTextScaleFactorTestValue();
    });
    await t.pumpWidget(
      ProviderScope(
        key: UniqueKey(),
        overrides: [databaseProvider.overrideWithValue(db), sessionProvider.overrideWith(owner ? _Owner.new : _Cashier.new), apiProvider.overrideWithValue(theApi), catalogRepoProvider.overrideWithValue(catalog ?? _Catalog(theApi, db))],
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

  /// Ни один из ключевых виджетов не вылезает за экран и не налезает на соседа по вертикали.
  void noOverlap(WidgetTester t, List<Key> keys) {
    final screen = t.view.physicalSize / t.view.devicePixelRatio;
    Rect? prev;
    for (final k in keys) {
      final f = find.byKey(k);
      if (f.evaluate().isEmpty) continue;
      final r = t.getRect(f.first);
      expect(r.left >= -0.5 && r.right <= screen.width + 0.5, isTrue, reason: '$k выходит за ширину экрана: $r');
      if (prev != null) expect(r.top >= prev.bottom - 0.5, isTrue, reason: '$k налезает на предыдущее поле ($prev / $r)');
      prev = r;
    }
  }

  group('экран «Быстрая приёмка»', () {
    for (final size in _sizes) {
      for (final lang in _langs) {
        testWidgets('раскладка ${size.width.toInt()} px · $lang: поля не налезают, переполнения нет', (t) async {
          await pump(t, const QuickReceiptScreen(), size: size, lang: lang);
          await t.tap(find.byKey(const Key('qrPay_partial')));
          await t.pumpAndSettle();
          expect(t.takeException(), isNull);
          noOverlap(t, const [Key('qrSupplier'), Key('qrTotal'), Key('qrPaid'), Key('qrDocNumber'), Key('qrComment'), Key('qrSubmit')]);
        });
      }
    }

    testWidgets('крупный шрифт на телефоне 360 — без переполнения', (t) async {
      await pump(t, const QuickReceiptScreen(), scale: 1.6);
      await t.tap(find.byKey(const Key('qrPay_partial')));
      await t.pumpAndSettle();
      expect(t.takeException(), isNull);
    });

    testWidgets('без поставщика и суммы — понятные подсказки, на сервер ничего не уходит', (t) async {
      final api = _Api();
      await pump(t, const QuickReceiptScreen(), api: api);
      await t.ensureVisible(find.byKey(const Key('qrSubmit')));
      await t.tap(find.byKey(const Key('qrSubmit')));
      await t.pumpAndSettle();
      expect(find.text('Выберите поставщика.'), findsOneWidget);
      expect(api.posts, isEmpty);
    });

    testWidgets('кассир: «Наличными» и «Часть сразу» недоступны, «В долг» — да', (t) async {
      await pump(t, const QuickReceiptScreen(), owner: false);
      expect(t.widget<ChoiceChip>(find.byKey(const Key('qrPay_cash'))).onSelected, isNull);
      expect(t.widget<ChoiceChip>(find.byKey(const Key('qrPay_partial'))).onSelected, isNull);
      expect(t.widget<ChoiceChip>(find.byKey(const Key('qrPay_debt'))).onSelected, isNotNull);
      expect(find.textContaining('владелец или администратор'), findsOneWidget);
    });

    testWidgets('владелец: поставщик, сумма, в долг → один запрос kind quick с ключом повтора', (t) async {
      final api = _Api();
      await pump(t, const QuickReceiptScreen(), api: api);
      await t.tap(find.byKey(const Key('qrSupplier')));
      await t.pumpAndSettle();
      await t.tap(find.text('ОсОО Нур Опт'));
      await t.pumpAndSettle();
      await t.enterText(find.byKey(const Key('qrTotal')), '2500');
      await t.pumpAndSettle();
      expect(find.byKey(const Key('qrSummary')), findsOneWidget);
      await t.ensureVisible(find.byKey(const Key('qrSubmit')));
      await t.tap(find.byKey(const Key('qrSubmit')));
      await t.pumpAndSettle();
      expect(api.posts, hasLength(1));
      expect(api.posts.single.path, 'api/main/suppliers/s1/receipt/');
      final body = api.posts.single.body! as Map;
      expect(body['kind'], 'quick');
      expect(body['payment_type'], 'debt');
      expect(body['total_amount'], '2500.00');
      expect(body['items'], isEmpty);
      expect(api.posts.single.headers!['Idempotency-Key'], body['idempotency_key']);
      // после записи кнопка меняется на «Готово», второй раз документ не уходит
      await t.tap(find.byKey(const Key('qrSubmit')));
      await t.pumpAndSettle();
      expect(api.posts, hasLength(1));
    });

    testWidgets('нет связи: сообщение, повтор идёт тем же ключом и не задваивает документ', (t) async {
      var calls = 0;
      final api = _Api(
        answer: (p, b, h) async {
          calls++;
          if (calls == 1) throw ApiException('timeout');
          return {'id': 'r1'};
        },
      )..receiptsFail = true;
      await pump(t, const QuickReceiptScreen(), api: api);
      await t.tap(find.byKey(const Key('qrSupplier')));
      await t.pumpAndSettle();
      await t.tap(find.text('ИП Азамат'));
      await t.pumpAndSettle();
      await t.enterText(find.byKey(const Key('qrTotal')), '900');
      await t.ensureVisible(find.byKey(const Key('qrSubmit')));
      await t.tap(find.byKey(const Key('qrSubmit')));
      await t.pumpAndSettle();
      expect(find.byKey(const Key('qrError')), findsOneWidget);
      expect(find.textContaining('Нет связи'), findsOneWidget);
      await t.drag(find.byType(Scrollable).first, const Offset(0, -400)); // кнопка ушла ниже подсказки об ошибке
      await t.pumpAndSettle();
      await t.tap(find.byKey(const Key('qrSubmit')));
      await t.pumpAndSettle();
      expect(api.posts, hasLength(2));
      expect((api.posts[0].body! as Map)['idempotency_key'], (api.posts[1].body! as Map)['idempotency_key'], reason: 'исход первой попытки неизвестен — ключ тот же');
      expect(find.byKey(const Key('qrError')), findsNothing);
    });

    testWidgets('отказ сервера по существу: свой текст, новая попытка получит новый ключ', (t) async {
      var calls = 0;
      final api = _Api(
        answer: (p, b, h) async {
          calls++;
          if (calls == 1) throw ApiException('bad', status: 400, payload: {'code': 'total_amount_invalid'});
          return {'id': 'r1'};
        },
      );
      await pump(t, const QuickReceiptScreen(), api: api);
      await t.tap(find.byKey(const Key('qrSupplier')));
      await t.pumpAndSettle();
      await t.tap(find.text('ОсОО Нур Опт'));
      await t.pumpAndSettle();
      await t.enterText(find.byKey(const Key('qrTotal')), '900');
      await t.ensureVisible(find.byKey(const Key('qrSubmit')));
      await t.tap(find.byKey(const Key('qrSubmit')));
      await t.pumpAndSettle();
      expect(find.textContaining('не принял сумму'), findsOneWidget);
      await t.drag(find.byType(Scrollable).first, const Offset(0, -400)); // кнопка ушла ниже подсказки об ошибке
      await t.pumpAndSettle();
      await t.tap(find.byKey(const Key('qrSubmit')));
      await t.pumpAndSettle();
      expect(api.posts, hasLength(2));
      expect((api.posts[0].body! as Map)['idempotency_key'], isNot((api.posts[1].body! as Map)['idempotency_key']));
    });
  });

  group('экран «Заказ по минимуму»', () {
    Future<void> seed() async {
      await db.upsertProduct(ProductsCompanion.insert(id: '1', name: 'Мука пшеничная высший сорт 50 кг', quantity: const Value(3), minQuantity: const Value(10), purchasePrice: const Value(40), unit: const Value('шт')));
      await db.upsertProduct(ProductsCompanion.insert(id: '2', name: 'Сахар', quantity: const Value(0), minQuantity: const Value(4)));
      await db.upsertProduct(ProductsCompanion.insert(id: '3', name: 'Соль', quantity: const Value(50), minQuantity: const Value(4)));
    }

    for (final size in _sizes) {
      for (final lang in _langs) {
        testWidgets('раскладка ${size.width.toInt()} px · $lang: список и кнопка без переполнения', (t) async {
          await seed();
          await pump(t, const MinOrderScreen(), size: size, lang: lang);
          expect(t.takeException(), isNull);
          expect(find.byKey(const Key('moRow_1')), findsOneWidget);
          expect(find.byKey(const Key('moRow_2')), findsOneWidget);
          expect(find.byKey(const Key('moRow_3')), findsNothing, reason: 'остаток выше минимума');
          noOverlap(t, const [Key('moRow_1'), Key('moRow_2'), Key('moShare')]);
        });
      }
    }

    testWidgets('количество — до нормы: 10 − 3 = 7 и 4 − 0 = 4; владельцу виден итог по закупочным', (t) async {
      await seed();
      await pump(t, const MinOrderScreen());
      expect(t.widget<Text>(find.byKey(const Key('moQty_1'))).data, contains('7'));
      expect(t.widget<Text>(find.byKey(const Key('moQty_2'))).data, contains('4'));
      expect(find.byKey(const Key('moTotal')), findsOneWidget);
      expect(find.textContaining('280'), findsWidgets, reason: '7 × 40 = 280 сом');
    });

    testWidgets('кассир без права видеть закупку — сумм нет', (t) async {
      await seed();
      await pump(t, const MinOrderScreen(), owner: false);
      expect(find.byKey(const Key('moTotal')), findsNothing);
    });

    testWidgets('пустой список — подсказка про минимум в карточке', (t) async {
      await pump(t, const MinOrderScreen());
      expect(find.byKey(const Key('moEmpty')), findsOneWidget);
    });

    testWidgets('убрать строку — она уходит из заказа', (t) async {
      await seed();
      await pump(t, const MinOrderScreen());
      await t.tap(find.descendant(of: find.byKey(const Key('moRow_2')), matching: find.byIcon(Icons.close_rounded)));
      await t.pumpAndSettle();
      expect(find.byKey(const Key('moRow_2')), findsNothing);
      expect(find.byKey(const Key('moRow_1')), findsOneWidget);
    });
  });
  // ------------------------------------------------------------------ 2026-12-18 (аудит 18.12): размеры, свежие остатки, поиск прихода после обрыва

  /// Телефон 360×640, планшет 1024×600 и крупный шрифт 1,3 — поля не налезают, обрезки и переполнения нет.
  const wave1Sizes = [Size(1024, 600), Size(360, 640)];

  group('2026-12-18: быстрая приёмка — 1024×600 и 360×640, шрифт ×1,3', () {
    for (final size in wave1Sizes) {
      for (final lang in _langs) {
        testWidgets('${size.width.toInt()}×${size.height.toInt()} · $lang · ×1,3: без переполнения, поля не налезают', (t) async {
          await pump(t, const QuickReceiptScreen(), size: size, lang: lang, scale: 1.3);
          await t.tap(find.byKey(const Key('qrPay_partial')));
          await t.pumpAndSettle();
          await t.enterText(find.byKey(const Key('qrTotal')), '125000');
          await t.pumpAndSettle();
          expect(t.takeException(), isNull);
          noOverlap(t, const [Key('qrSupplier'), Key('qrTotal'), Key('qrPaid'), Key('qrDocNumber'), Key('qrComment'), Key('qrSubmit')]);
          // прокрутка до конца: нижние поля и кнопка тоже не ломаются
          await t.drag(find.byType(Scrollable).first, const Offset(0, -2000));
          await t.pumpAndSettle();
          expect(t.takeException(), isNull);
          noOverlap(t, const [Key('qrDocNumber'), Key('qrComment'), Key('qrSubmit')]);
        });
      }
    }
  });

  group('2026-12-18: заказ по минимуму — 1024×600 и 360×640, шрифт ×1,3', () {
    Future<void> seed() async {
      await db.upsertProduct(ProductsCompanion.insert(id: '1', name: 'Мука пшеничная высший сорт 50 кг в мешках', quantity: const Value(3), minQuantity: const Value(10), purchasePrice: const Value(4000), unit: const Value('шт')));
      await db.upsertProduct(ProductsCompanion.insert(id: '2', name: 'Сахар', quantity: const Value(0), minQuantity: const Value(4)));
    }

    for (final size in wave1Sizes) {
      for (final lang in _langs) {
        testWidgets('${size.width.toInt()}×${size.height.toInt()} · $lang · ×1,3: список, подпись времени и кнопка без переполнения', (t) async {
          await seed();
          await db.setSetting('catalog.checkedAt', DateTime(2026, 12, 18, 14, 35).toIso8601String());
          await pump(t, const MinOrderScreen(), size: size, lang: lang, scale: 1.3);
          expect(t.takeException(), isNull);
          expect(find.byKey(const Key('moRow_1')), findsOneWidget);
          noOverlap(t, const [Key('moRow_1'), Key('moRow_2'), Key('moShare')]);
          await t.drag(find.byType(Scrollable).first, const Offset(0, -2000));
          await t.pumpAndSettle();
          expect(t.takeException(), isNull);
        });
      }
    }

    testWidgets('перед списком остатки сверяются с сервером и подписаны «Остатки на ЧЧ:ММ»', (t) async {
      await seed();
      await db.setSetting('catalog.checkedAt', DateTime(2026, 12, 18, 14, 35).toIso8601String());
      final cat = _Catalog(_Api(), db);
      await pump(t, const MinOrderScreen(), catalog: cat);
      expect(cat.syncs, 1, reason: 'свежие остатки запрошены один раз');
      expect(find.textContaining('Остатки на'), findsOneWidget);
      expect(find.textContaining('14:35'), findsOneWidget);
    });

    testWidgets('нет связи: сверка не мешает — список из базы телефона, время прежней сверки на экране', (t) async {
      await seed();
      await db.setSetting('catalog.checkedAt', DateTime(2026, 12, 18, 9, 5).toIso8601String());
      final cat = _Catalog(_Api(), db)..offline = true;
      await pump(t, const MinOrderScreen(), catalog: cat);
      expect(cat.syncs, 1);
      expect(find.byKey(const Key('moRow_1')), findsOneWidget);
      expect(find.textContaining('9:05'), findsOneWidget);
      expect(t.takeException(), isNull);
    });

    testWidgets('сверки не было ни разу — подписи времени нет, список есть', (t) async {
      await seed();
      await pump(t, const MinOrderScreen());
      expect(find.byKey(const Key('moRow_1')), findsOneWidget);
      expect(find.textContaining('Остатки на'), findsNothing);
    });
  });

  group('2026-12-18: быстрая приёмка — обрыв ответа, поиск прихода по метке', () {
    Future<void> fillAndSend(WidgetTester t, _Api api) async {
      await pump(t, const QuickReceiptScreen(), api: api);
      await t.tap(find.byKey(const Key('qrSupplier')));
      await t.pumpAndSettle();
      await t.tap(find.text('ОсОО Нур Опт'));
      await t.pumpAndSettle();
      await t.enterText(find.byKey(const Key('qrTotal')), '900');
      await t.ensureVisible(find.byKey(const Key('qrSubmit')));
      await t.tap(find.byKey(const Key('qrSubmit')));
      await t.pumpAndSettle();
    }

    testWidgets('сервер принял, ответ потерялся: по метке найден — «Приход записан», кнопка «Готово», второй раз не уходит', (t) async {
      late _Api api;
      api = _Api(
        answer: (p, b, h) async {
          // сервер приход записал (метка в комментарии), но ответ не дошёл
          api.receipts = [
            {'id': 'r9', 'comment': (b! as Map)['comment'], 'supplier_id': 's1'},
          ];
          throw ApiException('timeout');
        },
      );
      await fillAndSend(t, api);
      expect(api.receiptLookups, 1);
      expect(find.byKey(const Key('qrError')), findsNothing);
      expect(find.text('Готово'), findsOneWidget);
      expect(find.textContaining('Приход записан'), findsOneWidget);
      await t.pump(const Duration(seconds: 8)); // плашка «Приход записан» закрывает кнопку — ждём, пока уйдёт
      await t.pumpAndSettle();
      await t.tap(find.byKey(const Key('qrSubmit')));
      await t.pumpAndSettle();
      expect(api.posts, hasLength(1), reason: 'документ второй раз не уходит');
    });

    testWidgets('сервер не принял: приходов с меткой нет — «Не записан», повтор идёт тем же ключом', (t) async {
      var calls = 0;
      final api = _Api(
        answer: (p, b, h) async {
          calls++;
          if (calls == 1) throw ApiException('timeout');
          return {'id': 'r1'};
        },
      );
      await fillAndSend(t, api);
      expect(api.receiptLookups, 1);
      expect(find.byKey(const Key('qrError')), findsOneWidget);
      expect(find.textContaining('Не записан'), findsOneWidget);
      await t.drag(find.byType(Scrollable).first, const Offset(0, -400));
      await t.pumpAndSettle();
      await t.tap(find.byKey(const Key('qrSubmit')));
      await t.pumpAndSettle();
      expect(api.posts, hasLength(2));
      expect((api.posts[0].body! as Map)['idempotency_key'], (api.posts[1].body! as Map)['idempotency_key']);
      expect(api.receiptLookups, 2, reason: 'перед повтором приход снова ищется по метке (как в кассе)');
    });

    testWidgets('списка приходов тоже нет (связи нет): прежнее сообщение «мог записаться», ничего не выдумываем', (t) async {
      final api = _Api(answer: (p, b, h) async => throw ApiException('timeout'))..receiptsFail = true;
      await fillAndSend(t, api);
      expect(api.receiptLookups, 1);
      expect(find.textContaining('Нет связи или сервер не ответил'), findsOneWidget);
      expect(find.textContaining('Не записан'), findsNothing);
    });
  });
}
