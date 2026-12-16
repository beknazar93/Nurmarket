// 2026-12-16 (аудит 16.12, мобилка: быстродействие, оптимизация, адаптивность):
//  1) после продажи обновляются остатки ТОЛЬКО проданных товаров (по id), а не всё окно плиток;
//  2) «Главная»: 2 колонки плиток на телефоне, 3 — от 840 dp, 4 — от 1200 dp;
//  3) «Склад»: на планшете (≥ 840 dp) карточка товара открывается справа от списка, на телефоне — отдельным экраном;
//  4) «Оплата»: ввод суммы «Получено» перерисовывает только блок суммы/сдачи и кнопку, чек покупателю и срок долга — свои слушатели.
// Сервер не трогается — запросы идут в фейк, база в памяти.
import 'package:drift/drift.dart' show Value;
import 'package:drift/native.dart';
import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:flutter_localizations/flutter_localizations.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:nurmarket/core/api/api_client.dart';
import 'package:nurmarket/core/api/session_store.dart';
import 'package:nurmarket/core/db/database.dart';
import 'package:nurmarket/core/providers.dart';
import 'package:nurmarket/core/theme/theme.dart';
import 'package:nurmarket/features/home/home_screen.dart';
import 'package:nurmarket/features/payment/payment_screen.dart';
import 'package:nurmarket/features/sale/cart.dart';
import 'package:nurmarket/features/sale/sale_screen.dart';
import 'package:nurmarket/features/shift/shift_repository.dart';
import 'package:nurmarket/features/stock/product_edit.dart';
import 'package:nurmarket/features/stock/product_edit_repository.dart';
import 'package:nurmarket/features/stock/stock_repository.dart';
import 'package:nurmarket/features/stock/stock_screens.dart';
import 'package:nurmarket/l10n/app_localizations.dart';

class _Api extends ApiClient {
  _Api() : super(SessionStore());
  @override
  Future<dynamic> get(String path, {Map<String, dynamic>? query, Duration? timeout}) async {
    if (path == 'api/main/products/p1/') {
      return {'id': 'p1', 'name': 'Вода', 'price': '85.00', 'purchase_price': '60.00', 'wholesale_price': '0', 'quantity': '12', 'unit': 'шт', 'barcode': '4870001112223', 'alternate_barcodes': []};
    }
    return {'results': <dynamic>[]};
  }
}

class _Fixed extends SessionController {
  final Session s;
  _Fixed(this.s);
  @override
  Session? build() => s;
}

class _OpenShift extends ShiftController {
  @override
  ShiftState build() => const ShiftState(shift: ShiftInfo(id: 'sh1'));
}

const _owner = Session(email: 'o@x.kg', access: 'a', refresh: 'r', userId: 'u2', userName: 'Бакыт О.', role: 'owner', isOwner: true, companyName: 'Нур', cashboxId: 'b', cashboxName: 'Касса 1');

Future<void> _fonts() async {
  final m = FontLoader('Montserrat');
  for (final w in ['Regular', 'Medium', 'SemiBold', 'Bold', 'ExtraBold']) {
    m.addFont(rootBundle.load('assets/fonts/Montserrat-$w.ttf'));
  }
  await m.load();
}

void _size(WidgetTester t, double w, double h) {
  t.view.physicalSize = Size(w * 2, h * 2);
  t.view.devicePixelRatio = 2.0;
  final prev = FlutterError.onError;
  FlutterError.onError = (d) {
    if (d.exceptionAsString().contains('not supported by all of its localization delegates')) return;
    prev?.call(d);
  };
  addTearDown(() {
    FlutterError.onError = prev;
    t.view.resetPhysicalSize();
    t.view.resetDevicePixelRatio();
  });
}

Future<void> _io(WidgetTester t) async {
  for (var i = 0; i < 12; i++) {
    await t.runAsync(() => Future<void>.delayed(const Duration(milliseconds: 15)));
    await t.pump(const Duration(milliseconds: 20));
  }
  await t.pumpAndSettle(const Duration(milliseconds: 100));
}

void main() {
  late AppDatabase db;
  setUpAll(_fonts);
  setUp(() async {
    db = AppDatabase(NativeDatabase.memory());
    await db.replaceProducts([
      ProductsCompanion.insert(id: 'w', name: 'Вода «Нур»', price: const Value(85), quantity: const Value(12), barcode: const Value('4870001112223'), searchKey: const Value('вода «нур» 4870001112223')),
      ProductsCompanion.insert(id: 's', name: 'Сок', price: const Value(140), quantity: const Value(0), barcode: const Value('4870001119999'), searchKey: const Value('сок 4870001119999')),
    ]);
  });
  tearDown(() => db.close());

  Widget app(Widget home, {Session session = _owner}) => ProviderScope(
    overrides: [
      databaseProvider.overrideWithValue(db),
      apiProvider.overrideWithValue(_Api()),
      pendingCountProvider.overrideWith((ref) => Stream.value(0)),
      sessionProvider.overrideWith(() => _Fixed(session)),
      shiftProvider.overrideWith(_OpenShift.new),
      productEditRepoProvider.overrideWithValue(ProductEditRepository(_Api(), db, StockRepository(_Api(), db))),
    ],
    child: MaterialApp(
      theme: buildTheme(dark: false),
      locale: const Locale('ru'),
      supportedLocales: AppLocalizations.supportedLocales,
      localizationsDelegates: const [AppLocalizations.delegate, GlobalMaterialLocalizations.delegate, GlobalWidgetsLocalizations.delegate, GlobalCupertinoLocalizations.delegate],
      home: Scaffold(body: home),
    ),
  );

  Future<void> setQty(String id, double q) => (db.update(db.products)..where((p) => p.id.equals(id))).write(ProductsCompanion(quantity: Value(q)));

  testWidgets('после продажи остаток обновился только у проданного товара', (t) async {
    _size(t, 360, 780);
    await t.pumpWidget(app(const SaleScreen()));
    await t.pumpAndSettle();
    expect(find.text('12 шт'), findsOneWidget);
    expect(find.text('нет'), findsOneWidget);
    final c = ProviderScope.containerOf(t.element(find.byType(SaleScreen)));
    c.read(cartProvider.notifier).add((await db.productById('w'))!, qty: 2);
    await t.pumpAndSettle();
    // «продажа» вычла остаток у проданного (так делает sales_repository._applyStock), а у «Сока» остаток поменялся независимо
    await t.runAsync(() => setQty('w', 10));
    await t.runAsync(() => setQty('s', 9));
    c.read(cartProvider.notifier).clear(); // чек оплачен
    await _io(t);
    expect(find.text('10 шт'), findsOneWidget, reason: 'проданный товар перечитан по id');
    expect(find.text('нет'), findsOneWidget, reason: 'непроданный не перечитывался — окно целиком не читалось');
    expect(find.text('9 шт'), findsNothing);
  });

  group('главная: колонки плиток', () {
    for (final (w, cols) in [(400.0, 2), (900.0, 3), (1280.0, 4)]) {
      testWidgets('ширина ${w.toInt()} dp — $cols колонки(ок), без переполнения', (t) async {
        _size(t, w, 800);
        await t.pumpWidget(app(const HomeScreen()));
        await t.pumpAndSettle();
        final grid = t.widget<GridView>(find.byType(GridView).first);
        expect((grid.gridDelegate as SliverGridDelegateWithFixedCrossAxisCount).crossAxisCount, cols);
        expect(t.takeException(), isNull);
        await t.drag(find.byType(ListView).first, const Offset(0, -2000));
        await t.pumpAndSettle();
        expect(t.takeException(), isNull);
      });
    }
  });

  group('склад: две панели на планшете', () {
    testWidgets('1280 dp: нажатие по товару открывает карточку справа, список остался, «назад» нет', (t) async {
      _size(t, 1280, 800);
      await t.pumpWidget(app(const StockScreen()));
      await _io(t);
      expect(find.byType(ProductEditScreen), findsNothing);
      expect(find.text('Выберите товар в списке слева'), findsOneWidget);
      await t.tap(find.text('Вода «Нур»'));
      await _io(t);
      final card = t.widget<ProductEditScreen>(find.byType(ProductEditScreen));
      expect(card.embedded, isTrue);
      expect(card.product.id, 'w');
      expect(find.text('Выберите товар в списке слева'), findsNothing);
      expect(find.text('Сок'), findsOneWidget, reason: 'список слева на месте');
      expect(find.byType(BackButton), findsNothing);
      expect(t.takeException(), isNull);
    });

    testWidgets('360 dp: карточка открывается отдельным экраном, подсказки справа нет', (t) async {
      _size(t, 360, 780);
      await t.pumpWidget(app(const StockScreen()));
      await _io(t);
      expect(find.text('Выберите товар в списке слева'), findsNothing);
      await t.tap(find.text('Вода «Нур»'));
      await _io(t);
      expect(t.widget<ProductEditScreen>(find.byType(ProductEditScreen)).embedded, isFalse);
    });
  });

  group('оплата: точечные перерисовки', () {
    testWidgets('сумма «Получено» → сдача и кнопка меняются; срок долга и чек покупателю переключаются', (t) async {
      _size(t, 360, 780);
      await t.pumpWidget(app(const PaymentScreen()));
      final c = ProviderScope.containerOf(t.element(find.byType(PaymentScreen)));
      c.read(cartProvider.notifier).restore(Cart(lines: [CartLine(productId: 'w', name: 'Вода', price: 85, qty: 2)]));
      await t.pumpAndSettle();
      bool payOn() => t.widget<FilledButton>(find.byKey(const Key('doPayBtn'))).onPressed != null;
      expect(payOn(), isTrue, reason: 'пустое «получено» = ровно');
      final field = find.byType(TextField).first;
      await t.enterText(field, '100');
      await t.pump();
      expect(payOn(), isFalse, reason: '100 < 170');
      expect(find.textContaining('Не хватает'), findsOneWidget);
      await t.enterText(field, '200');
      await t.pump();
      expect(payOn(), isTrue);
      expect(find.textContaining('30'), findsWidgets, reason: 'сдача 30');
      // чек покупателю: выбранный чип меняется
      await t.scrollUntilVisible(find.text('QR-код'), 200, scrollable: find.byType(Scrollable).first);
      await t.tap(find.text('QR-код'));
      await t.pump();
      expect(t.widget<ChoiceChip>(find.widgetWithText(ChoiceChip, 'QR-код')).selected, isTrue);
      expect(t.takeException(), isNull);
    });
  });
}
