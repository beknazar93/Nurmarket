// 2026-12-11: добавлены шрифт ×2,0, тёмная тема, альбомный телефон 780×360 и экраны «Админ», «Долги», «Клиенты» (аудит 11.12).
// 2026-12-10 (аудит мобилки, «адаптивность 7,3 → 9»): ключевые экраны — «Продажа», «Оплата», «Закрытие смены», «Маркетплейс», «Склад» — не дают переполнения
// (RenderFlex overflow) на узком телефоне 320×640, обычном 360×780 и планшете 1280×800 при крупном шрифте ×1,5 на длинных языках (ky, uz) и ru.
// Сеть не нужна: фейковый клиент, база в памяти, настоящий шрифт приложения.
import 'dart:convert';
import 'dart:io';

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
import 'package:nurmarket/core/providers.dart';
import 'package:nurmarket/core/theme/theme.dart';
import 'package:nurmarket/features/admin/admin_screens.dart' show AdminScreen, ClientsScreen;
import 'package:nurmarket/features/checks/checks_screen.dart';
import 'package:nurmarket/features/marketplace/marketplace_content.dart';
import 'package:nurmarket/features/marketplace/marketplace_screen.dart';
import 'package:nurmarket/features/ops/ops_screens.dart' show DebtsScreen;
import 'package:nurmarket/features/payment/payment_screen.dart';
import 'package:nurmarket/features/sale/cart.dart';
import 'package:nurmarket/features/sale/sale_screen.dart';
import 'package:nurmarket/features/shift/close_shift_screen.dart';
import 'package:nurmarket/features/shift/shift_repository.dart';
import 'package:nurmarket/features/stock/stock_screens.dart';
import 'package:nurmarket/l10n/app_localizations.dart';

final _modulesJson = File('test/fixtures/marketplace_public_modules.json').readAsStringSync();
final _tariffsJson = File('test/fixtures/marketplace_public_tariffs.json').readAsStringSync();

class _Api extends ApiClient {
  _Api() : super(SessionStore());
  @override
  Future<dynamic> get(String path, {Map<String, dynamic>? query, Duration? timeout}) async {
    if (path.startsWith('api/public/modules')) return jsonDecode(_modulesJson);
    if (path.startsWith('api/public/tariffs')) return jsonDecode(_tariffsJson);
    if (path == 'api/main/capabilities/') return <String, dynamic>{};
    if (path == 'api/main/clients/') return {'results': <dynamic>[]};
    if (path.contains('sales')) {
      return {
        'results': [
          for (var i = 1; i <= 8; i++) {'id': 's$i', 'number': i, 'total': '430.00', 'payment_method': 'cash', 'first_item_name': 'Очень длинное название товара в чеке'},
        ],
      };
    }
    throw ApiException('Нет связи с сервером.');
  }
}

class _Fixed extends SessionController {
  @override
  Session? build() => const Session(
    email: 'o@x.kg',
    access: 'a',
    refresh: 'r',
    userId: 'u',
    userName: 'Айгерим Т.',
    role: 'owner',
    isOwner: true,
    companyName: 'Нур',
    cashboxId: 'b',
    cashboxName: 'Касса 1',
  );
}

class _OpenShift extends ShiftController {
  @override
  ShiftState build() => const ShiftState(shift: ShiftInfo(id: 'sh1'));
}

Future<void> _fonts() async {
  final m = FontLoader('Montserrat');
  for (final w in ['Regular', 'Medium', 'SemiBold', 'Bold', 'ExtraBold']) {
    m.addFont(rootBundle.load('assets/fonts/Montserrat-$w.ttf'));
  }
  await m.load();
}

const _sizes = <String, Size>{'320x640': Size(320, 640), '360x780': Size(360, 780), '1280x800': Size(1280, 800), '780x360': Size(780, 360), '800x1280': Size(800, 1280), '640x360': Size(640, 360)};
const _langs = ['ru', 'ky', 'uz'];

void main() {
  late AppDatabase db;
  setUpAll(() async {
    TestWidgetsFlutterBinding.ensureInitialized();
    await _fonts();
    MarketplaceContent.setForTests(MarketplaceContent.fromJson((jsonDecode(File('assets/marketplace/content.json').readAsStringSync()) as Map).cast<String, dynamic>()));
  });
  setUp(() async {
    db = AppDatabase(NativeDatabase.memory());
    await db.replaceProducts([
      for (var i = 0; i < 30; i++)
        ProductsCompanion.insert(
          id: 'p$i',
          name: 'Очень длинное название товара для проверки переноса строк №$i',
          price: const Value(85),
          quantity: const Value(12),
          barcode: Value('48700011122${i.toString().padLeft(2, '0')}'),
          searchKey: Value('очень длинное название товара $i'),
        ),
    ]);
  });
  tearDown(() => db.close());

  Future<void> open(WidgetTester t, Widget home, Size size, double scale, String lang, {bool cart = false, bool dark = false}) async {
    t.view.physicalSize = size * 2;
    t.view.devicePixelRatio = 2.0;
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
      t.platformDispatcher.clearTextScaleFactorTestValue();
    });
    await t.pumpWidget(
      ProviderScope(
        overrides: [
          databaseProvider.overrideWithValue(db),
          apiProvider.overrideWithValue(_Api()),
          sessionProvider.overrideWith(_Fixed.new),
          shiftProvider.overrideWith(_OpenShift.new),
          pendingCountProvider.overrideWith((ref) => Stream.value(0)),
        ],
        child: MaterialApp(
          theme: buildTheme(dark: false),
          darkTheme: buildTheme(dark: true),
          themeMode: dark ? ThemeMode.dark : ThemeMode.light,
          locale: Locale(lang),
          supportedLocales: AppLocalizations.supportedLocales,
          localizationsDelegates: const [AppLocalizations.delegate, GlobalMaterialLocalizations.delegate, GlobalWidgetsLocalizations.delegate, GlobalCupertinoLocalizations.delegate],
          home: home,
        ),
      ),
    );
    if (cart) {
      final c = ProviderScope.containerOf(t.element(find.byType(Scaffold).first));
      c.read(cartProvider.notifier).restore(Cart(lines: [CartLine(productId: 'p0', name: 'Очень длинное название товара для проверки переноса строк', price: 430, qty: 2)]));
    }
    await t.pumpAndSettle();
    for (var k = 0; k < 4; k++) {
      // ответы базы и фейкового сервера приходят вне часов теста
      await t.runAsync(() => Future<void>.delayed(const Duration(milliseconds: 20)));
      await t.pump(const Duration(milliseconds: 100));
    }
  }

  final screens = <String, (Widget Function(), bool)>{
    'Продажа': (() => const Scaffold(body: SaleScreen()), true),
    'Оплата': (() => const PaymentScreen(), true),
    'Закрытие смены': (() => const CloseShiftScreen(), false),
    'Маркетплейс': (() => const MarketplaceScreen(), false),
    'Склад': (() => const Scaffold(body: StockScreen()), false),
    'Чеки': (() => const Scaffold(body: ChecksScreen()), false),
    'Админ': (() => const AdminScreen(), false),
    'Долги': (() => const DebtsScreen(), false),
    'Клиенты': (() => const ClientsScreen(), false),
  };
  const newOnes = {'Админ', 'Долги', 'Клиенты'};

  // (размер, язык, шрифт, тёмная тема). Основная сетка — как раньше (телефон и планшет, до ×1,5); сверху — ×2,0, тёмная тема и альбомный телефон 780×360.
  List<(String, String, double, bool)> combosFor(String screen) {
    final light = newOnes.contains(screen);
    return [
      for (final size in ['320x640', '360x780', '1280x800'])
        for (final lang in (light ? ['ru', 'ky'] : _langs))
          for (final scale in (light ? [1.0, 1.5] : [1.0, 1.3, 1.5])) (size, lang, scale, false),
      for (final size in ['320x640', '360x780']) for (final lang in ['ru', 'ky']) (size, lang, 2.0, false),
      for (final scale in [1.0, 1.5]) ('360x780', 'ru', scale, true),
      ('1280x800', 'ky', 1.0, true),
      for (final lang in ['ru', 'ky']) for (final scale in [1.0, 1.3]) ('780x360', lang, scale, false),
      // 2026-12-11 (аудит раунда 4, А-5): планшет в портрете и узкий альбом
      ('800x1280', 'ru', 1.0, false),
      ('800x1280', 'ky', 1.3, false),
      ('640x360', 'ru', 1.0, false),
    ];
  }


  for (final e in screens.entries) {
    for (final c in combosFor(e.key)) {
      final (sizeKey, lang, scale, dark) = c;
      testWidgets('${e.key}: $sizeKey, $lang, шрифт ×$scale${dark ? ', тёмная тема' : ''} — без переполнения', (t) async {
        await open(t, e.value.$1(), _sizes[sizeKey]!, scale, lang, cart: e.value.$2, dark: dark);
        expect(t.takeException(), isNull);
        // экран действительно построен, а не «пустая» заставка: есть текст и данные
        expect(find.byType(Text).evaluate().length, greaterThan(newOnes.contains(e.key) ? 1 : 5), reason: 'экран ${e.key} построен');
        if (e.key == 'Продажа' || e.key == 'Склад') {
          // на тесном экране шапка склада едет с самим списком — товары видны после прокрутки
          for (var i = 0; i < 6 && find.textContaining('Очень длинное').evaluate().isEmpty; i++) {
            await t.drag(find.byType(ListView).last, const Offset(0, -300));
            await t.pumpAndSettle();
          }
          expect(find.textContaining('Очень длинное'), findsWidgets);
          expect(t.takeException(), isNull);
        }
        if (e.key == 'Чеки') expect(find.textContaining('№'), findsWidgets);
        if (e.key == 'Оплата') expect(find.textContaining('860'), findsWidgets);
        // потоки базы и таймеры экранов — до конца теста
        await t.pumpWidget(const SizedBox());
        await t.pump(const Duration(seconds: 2));
      });
    }
  }

  // 2026-12-11 (аудит раунда 4, А-3): две колонки «Продажи» — по фактической ширине экрана
  group('Продажа: раскладка по фактической ширине', () {
    Future<void> sale(WidgetTester t, String size) async {
      await open(t, const Scaffold(body: SaleScreen()), _sizes[size]!, 1.0, 'ru', cart: true);
    }

    testWidgets('планшет в портрете 800×1280: товары и чек рядом, переключателя «Товары / Чек» нет', (t) async {
      await sale(t, '800x1280');
      expect(find.byKey(const Key('saleCheckColumn')), findsOneWidget);
      expect(find.byIcon(Icons.grid_view_rounded), findsNothing, reason: 'вкладки «Товары / Чек» не нужны');
      expect(t.takeException(), isNull);
      await t.pumpWidget(const SizedBox());
      await t.pump(const Duration(seconds: 2));
    });

    testWidgets('телефон 360×780: одна колонка с переключателем', (t) async {
      await sale(t, '360x780');
      expect(find.byKey(const Key('saleCheckColumn')), findsNothing);
      expect(find.byIcon(Icons.grid_view_rounded), findsOneWidget);
      await t.pumpWidget(const SizedBox());
      await t.pump(const Duration(seconds: 2));
    });

    testWidgets('альбом 780×360: две колонки, чеку не меньше 320 dp, панели «Оплатить» под чеком', (t) async {
      await sale(t, '780x360');
      final w = t.getSize(find.byKey(const Key('saleCheckColumn'))).width;
      expect(w, greaterThanOrEqualTo(320));
      expect(t.takeException(), isNull);
      await t.pumpWidget(const SizedBox());
      await t.pump(const Duration(seconds: 2));
    });
  });
}
