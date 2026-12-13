// 2026-12-11 (живая проверка мобилки): мелкие исправления — названия тарифов, склонение «чек», номер чека, QR на чеке в тёмной теме,
// заголовки окон, ловушка «провайдер зависит от себя». Крупные (вход, плашка данных) — в account_load_1211_test.dart.
import 'dart:io';

import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:nurmarket/core/api/session_store.dart';
import 'package:nurmarket/core/api/api_client.dart';
import 'package:nurmarket/core/theme/theme.dart';
import 'package:nurmarket/core/util/audit.dart';
import 'package:nurmarket/features/ops/ops_repository.dart';
import 'package:nurmarket/features/ops/ops_screens.dart' show debtMixedSplit;
import 'package:nurmarket/features/sale/cart.dart';
import 'package:nurmarket/features/sale/sale_screen.dart' show cartRowSignature;
import 'package:nurmarket/core/db/database.dart';
import 'package:drift/native.dart';
import 'package:nurmarket/features/home/shell.dart';
import 'package:nurmarket/features/marketplace/billing.dart';
import 'package:nurmarket/features/receipt/receipt.dart';
import 'package:nurmarket/features/receipt/receipt_view.dart';
import 'package:nurmarket/l10n/app_localizations.dart';
import 'package:qr_flutter/qr_flutter.dart';

void main() {
  test('чипы тарифа: нет названия от сервера — «Мини / Старт / Стандарт» (5 языков), а не коды', () {
    final root = {
      'available': true,
      'plans': [
        {'code': 'mini', 'price_month': 500},
        {'code': 'start', 'price_month': 1300},
        {'code': 'standard', 'price_month': 3600},
        {'code': 'custom', 'price_month': 0},
      ],
    };
    List<String?> names(String lang) => [for (final p in BillingConfig.parse(root, lang: lang).plans) p.name];
    expect(names('ru'), ['Мини', 'Старт', 'Стандарт', 'custom']);
    expect(names('ky'), ['Мини', 'Старт', 'Стандарт', 'custom']);
    expect(names('en'), ['Mini', 'Start', 'Standard', 'custom']);
    expect(names('tr'), ['Mini', 'Başlangıç', 'Standart', 'custom']);
    expect(names('uz'), ['Mini', 'Start', 'Standart', 'custom']);
    // название от сервера главнее запасного
    final named = BillingConfig.parse({
      'plans': [
        {'code': 'mini', 'name': 'Мини+', 'price_month': 500},
      ],
    });
    expect(named.plans.single.name, 'Мини+');
  });

  test('«2 чек» → склонение: 1 чек, 2 чека, 5 чеков (ru), экран долгов берёт checksCount', () {
    final ru = lookupAppLocalizations(const Locale('ru'));
    expect([1, 2, 5, 21, 22, 25].map(ru.checksCount), ['1 чек', '2 чека', '5 чеков', '21 чек', '22 чека', '25 чеков']);
    final en = lookupAppLocalizations(const Locale('en'));
    expect([en.checksCount(1), en.checksCount(2)], ['1 receipt', '2 receipts']);
    for (final lang in ['ky', 'tr', 'uz']) {
      expect(lookupAppLocalizations(Locale(lang)).checksCount(2), contains('2'));
    }
    final src = File('lib/features/ops/ops_screens.dart').readAsStringSync();
    expect(src, contains('l.checksCount(d.salesCount)'));
    expect(src, isNot(contains("'\${d.salesCount} \${l.check.toLowerCase()}'")));
  });

  test('номер чека везде как на ленте: 2289 → 002289; не цифры (офлайн-метка) — как есть', () {
    expect(checkNoText('2289'), '002289');
    expect(checkNoText('002289'), '002289');
    expect(checkNoText(''), '—');
    expect(checkNoText('offline-1'), 'offline-1');
  });

  testWidgets('QR на чеке в тёмной теме — тёмные точки на белой подложке', (tester) async {
    const session = Session(email: 'a@b.kg', access: '', refresh: '', companyName: 'NBS');
    final r = Receipt.fromSale(
      session: session,
      sale: {
        'items': [
          {'product_name': 'Товар', 'quantity': 1, 'unit_price': 10, 'total': 10},
        ],
        'share_url': 'https://app.nurcrm.kg/r/AbCdEf123',
      },
      number: '2289',
      total: 10,
      at: null,
      payment: 'cash',
    );
    for (final dark in [true, false]) {
      tester.view.physicalSize = const Size(440, 1400);
      tester.view.devicePixelRatio = 1;
      addTearDown(tester.view.reset);
      await tester.pumpWidget(
        MaterialApp(
          theme: buildTheme(dark: dark),
          home: Scaffold(body: SingleChildScrollView(child: ReceiptView(receipt: r))),
        ),
      );
      final qr = tester.widget<QrImageView>(find.byKey(const Key('receiptViewQr')));
      expect(qr.backgroundColor, Colors.white, reason: dark ? 'тёмная тема' : 'светлая тема');
      final eye = qr.eyeStyle.color!;
      expect(eye.computeLuminance(), lessThan(0.2), reason: 'точки QR тёмные при dark=$dark');
    }
  });

  test('заголовок окон один: DialogTheme.titleTextStyle — жирный 18 в светлой и тёмной теме', () {
    for (final dark in [false, true]) {
      final st = buildTheme(dark: dark).dialogTheme.titleTextStyle!;
      expect(st.fontSize, 18);
      expect(st.fontWeight, FontWeight.w800);
    }
  });

  test('ловушка «провайдер зависит от себя»: SessionController не читает sessionProvider через ref', () {
    final src = File('lib/core/providers.dart').readAsStringSync();
    final start = src.indexOf('class SessionController');
    final end = src.indexOf('final sessionProvider');
    final body = src.substring(start, end).split('\n').where((x) => !x.trimLeft().startsWith('//') && !x.trimLeft().startsWith('///')).join('\n'); // комментарии не считаем
    // в debug-сборке riverpod бросает «A provider cannot depend on itself» — именно это роняло шаг «смена» при входе (плашка данных аккаунта)
    expect(RegExp(r'ref\s*\.\s*(read|watch)\(\s*sessionProvider\s*\)').hasMatch(body), isFalse);
  });

  testWidgets('альбом (высота < 500): вкладки — колонкой слева, нижней панели нет; портрет — нижняя панель', (tester) async {
    Future<void> pump(Size size) async {
      tester.view.physicalSize = size;
      tester.view.devicePixelRatio = 1;
      await tester.pumpWidget(
        MaterialApp(
          theme: buildTheme(dark: false),
          localizationsDelegates: AppLocalizations.localizationsDelegates,
          supportedLocales: AppLocalizations.supportedLocales,
          home: const CashierShell(location: '/sale', child: Center(child: Text('контент'))),
        ),
      );
    }

    final stock = lookupAppLocalizations(const Locale('en')).tabStock;
    addTearDown(tester.view.reset);
    await pump(const Size(800, 360));
    expect(find.byKey(const Key('shellRail')), findsOneWidget);
    expect(find.text('контент'), findsOneWidget);
    expect(find.text(stock), findsOneWidget, reason: 'подписи вкладок остались');
    final sizes = {
      for (final t in tester.widgetList<Text>(find.descendant(of: find.byKey(const Key('shellRail')), matching: find.byType(Text)))) t.style?.fontSize,
    };
    expect(sizes, {10.5}, reason: 'подпись одного размера у всех вкладок');
    final rail = tester.getSize(find.byKey(const Key('shellRail')));
    expect(rail.height, 360, reason: 'колонка на всю высоту, контент не теряет высоту под нижнюю панель');
    await pump(const Size(400, 800));
    expect(find.byKey(const Key('shellRail')), findsNothing);
    expect(find.text(stock), findsOneWidget);
  });

  // ------------------------------------------------------------------ аудит раунда 4
  testWidgets('А-1: альбом 780×360 с открытой клавиатурой — колонка вкладок не переполняется', (tester) async {
    tester.view.physicalSize = const Size(780, 360);
    tester.view.devicePixelRatio = 1;
    tester.view.viewInsets = const FakeViewPadding(bottom: 180); // клавиатура
    addTearDown(tester.view.reset);
    await tester.pumpWidget(
      MaterialApp(
        theme: buildTheme(dark: false),
        localizationsDelegates: AppLocalizations.localizationsDelegates,
        supportedLocales: AppLocalizations.supportedLocales,
        home: const CashierShell(location: '/sale', child: Center(child: Text('контент'))),
      ),
    );
    expect(tester.takeException(), isNull, reason: 'колонка вкладок не сжимается клавиатурой');
    expect(tester.getSize(find.byKey(const Key('shellRail'))).height, 360);
  });

  testWidgets('А-2: разделённый экран в портрете 360×400 — вкладки остаются снизу (колонки нет)', (tester) async {
    tester.view.physicalSize = const Size(360, 400);
    tester.view.devicePixelRatio = 1;
    addTearDown(tester.view.reset);
    await tester.pumpWidget(
      MaterialApp(
        theme: buildTheme(dark: false),
        localizationsDelegates: AppLocalizations.localizationsDelegates,
        supportedLocales: AppLocalizations.supportedLocales,
        home: const CashierShell(location: '/sale', child: Center(child: Text('контент'))),
      ),
    );
    expect(find.byKey(const Key('shellRail')), findsNothing);
    expect(tester.takeException(), isNull);
  });

  test('Б-1: подпись строки чека меняется при правке самой строки (qty, цена, скидка, опт) и не меняется от правки соседней', () {
    final a = CartLine(productId: 'a', name: 'A', price: 10, qty: 1);
    final b = CartLine(productId: 'b', name: 'B', price: 20, qty: 1);
    final before = cartRowSignature(a);
    b.qty = 5; // соседняя строка
    expect(cartRowSignature(a), before, reason: 'правка соседней строки не перестраивает эту');
    a.qty = 2;
    expect(cartRowSignature(a), isNot(before), reason: 'своё количество');
    final q2 = cartRowSignature(a);
    a.price = 11;
    expect(cartRowSignature(a), isNot(q2), reason: 'своя цена');
    expect(cartRowSignature(a), isNot(cartRowSignature(b)), reason: 'другая строка на том же индексе');
  });

  test('смешанная оплата долга: проверка сумм (безнал > 0 и < общей, общая ≤ долга), копейки', () {
    expect(debtMixedSplit(1000, 300, 1000), (cash: 700.0, non: 300.0));
    expect(debtMixedSplit(100.10, 50.05, 200), (cash: 50.05, non: 50.05));
    expect(debtMixedSplit(1000, 0, 1000), isNull, reason: 'безнал 0 — это обычная оплата наличными');
    expect(debtMixedSplit(1000, 1000, 1000), isNull, reason: 'всё безналом — обычная оплата безналом');
    expect(debtMixedSplit(1000, 1200, 2000), isNull);
    expect(debtMixedSplit(1500, 500, 1000), isNull, reason: 'общая сумма больше долга');
    expect(debtMixedSplit(0, 0, 1000), isNull);
  });

  group('смешанная оплата долга: две оплаты pay-debt, как PayMixedAsync кассы', () {
    late AppDatabase db;
    setUp(() => db = AppDatabase(NativeDatabase.memory()));
    tearDown(() => db.close());

    test('наличная часть, затем безналичная; у каждой свой ключ повтора и своя сумма', () async {
      final api = _MixApi();
      await OpsRepository(api, db).payDebtMixed(clientId: 'c1', cash: 700, nonCash: 300, shiftId: 'sh1', cashboxId: 'box1');
      expect(api.bodies.map((b) => '${b['method']}:${b['amount']}').toList(), ['cash:700.00', 'transfer:300.00']);
      expect(api.paths, everyElement('api/main/clients/c1/pay-debt/'));
      expect(api.keys.toSet().length, 2, reason: 'ключи повтора разные');
      expect(api.bodies.every((b) => b['shift'] == 'sh1' && b['cashbox'] == 'box1'), isTrue);
    });

    test('первая часть не принята — вторая не уходит, ошибка идёт наверх', () async {
      final api = _MixApi(failAt: 0);
      await expectLater(OpsRepository(api, db).payDebtMixed(clientId: 'c1', cash: 700, nonCash: 300), throwsA(isA<ApiException>()));
      expect(api.bodies.length, 1);
    });

    test('первая принята, вторая нет — MixedDebtPartial с принятой наличной частью (повторно наличные не брать)', () async {
      final api = _MixApi(failAt: 1);
      try {
        await OpsRepository(api, db).payDebtMixed(clientId: 'c1', cash: 700, nonCash: 300);
        fail('ждали MixedDebtPartial');
      } on MixedDebtPartial catch (e) {
        expect(e.cashAccepted, 700);
      }
    });

    test('ревью п. 2: обрыв, тайм-аут, 5xx, 408 — исход безнала неизвестен; ясный отказ 4xx — «не принята»', () async {
      for (final (status, unknown) in [(null, true), (500, true), (503, true), (408, true), (400, false), (403, false), (429, false)]) {
        final api = _MixApi(failAt: 1, failStatus: status);
        try {
          await OpsRepository(api, db).payDebtMixed(clientId: 'c1', cash: 700, nonCash: 300);
          fail('ждали MixedDebtPartial');
        } on MixedDebtPartial catch (e) {
          expect(e.unknown, unknown, reason: 'статус $status');
          expect(e.cashAccepted, 700);
        }
      }
    });
  });

  test('О-1: ошибка разбора заголовка Date больше не молчит — запись в журнале (один раз за запуск)', () async {
    final dir = Directory.systemTemp.createTempSync('nm_audit_r4');
    addTearDown(() => dir.deleteSync(recursive: true));
    Audit.testDirectory = dir;
    Audit.resetForTests();
    ServerClock.note('это не дата');
    ServerClock.note('и это не дата');
    await Audit.syncToDisk();
    final entries = await Audit.read();
    expect(entries.where((e) => e.text.contains('ServerClock.note')).length, 1);
    Audit.testDirectory = null;
  });
}

class _MixApi extends ApiClient {
  _MixApi({this.failAt = -1, this.failStatus}) : super(SessionStore());
  final int failAt;
  final int? failStatus;
  final bodies = <Map<String, dynamic>>[];
  final paths = <String>[];
  final keys = <String>[];
  @override
  Future<dynamic> post(String path, {Object? body, Map<String, String>? headers, Duration? timeout}) async {
    final i = bodies.length;
    bodies.add((body as Map).cast<String, dynamic>());
    paths.add(path);
    keys.add(headers?['Idempotency-Key'] ?? '');
    if (i == failAt) throw ApiException('Нет связи с сервером.', status: failStatus);
    return {'id': 'x$i'};
  }
}
