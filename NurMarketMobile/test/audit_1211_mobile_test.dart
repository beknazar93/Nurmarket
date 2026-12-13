// 2026-12-11 (аудит 11.12 «мобилка»): тупик закрытия смены (блокер №1), подписка 1/3/6/12 со счётом ELQR, словарь кодов отказа сервера на 5 языках,
// повтор открытия смены только по ошибке поля кассы (БЛ-6), код купона с дефисом и в раскладке ЙЦУКЕН, ревизия страницами.
// Всё на фейках: база в памяти, фейковый клиент; сервер NurCRM и боевая база не трогаются.
import 'dart:async';
import 'dart:io';

import 'package:drift/drift.dart' show Value;
import 'package:drift/native.dart';
import 'package:flutter/material.dart';
import 'package:flutter_localizations/flutter_localizations.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_riverpod/misc.dart' show Override;
import 'package:flutter_test/flutter_test.dart';
import 'package:nurmarket/core/api/api_client.dart';
import 'package:nurmarket/core/api/server_codes.dart';
import 'package:nurmarket/core/api/session_store.dart';
import 'package:nurmarket/core/db/database.dart';
import 'package:nurmarket/core/providers.dart';
import 'package:nurmarket/core/sync/sync_service.dart';
import 'dart:convert';
import 'package:nurmarket/core/theme/theme.dart';
import 'package:nurmarket/core/util/audit.dart';
import 'package:nurmarket/features/marketplace/billing.dart';
import 'package:nurmarket/features/marketplace/subscription_screen.dart';
import 'package:nurmarket/features/payment/coupons.dart';
import 'package:nurmarket/features/payment/sales_repository.dart';
import 'package:nurmarket/features/sale/cart.dart';
import 'package:nurmarket/features/shift/close_shift_screen.dart';
import 'package:nurmarket/features/shift/shift_repository.dart';
import 'package:nurmarket/features/shift/shift_waiting.dart';
import 'package:nurmarket/features/sale/catalog_repository.dart';
import 'package:nurmarket/features/stock/stock_repository.dart';
import 'package:nurmarket/features/stock/stock_screens.dart';
import 'package:nurmarket/l10n/app_localizations.dart';

typedef Handler = Future<dynamic> Function(String method, String path, Object? body, Map<String, String>? headers, Map<String, dynamic>? query);

class FakeApi extends ApiClient {
  FakeApi(this.handler) : super(SessionStore());
  Handler handler;
  final calls = <String>[];
  final bodies = <Object?>[];
  final headersSeen = <Map<String, String>?>[];

  Future<dynamic> _h(String m, String p, Object? b, Map<String, String>? h, Map<String, dynamic>? q) {
    calls.add('$m $p');
    bodies.add(b);
    headersSeen.add(h);
    return handler(m, p, b, h, q);
  }

  @override
  Future<dynamic> get(String path, {Map<String, dynamic>? query, Duration? timeout}) => _h('GET', path, null, null, query);
  @override
  Future<dynamic> post(String path, {Object? body, Map<String, String>? headers, Duration? timeout}) => _h('POST', path, body, headers, null);
}

const _owner = Session(email: 'a@x.kg', access: 'a', refresh: 'r', userId: 'u1', userName: 'Айбек', role: 'owner', isOwner: true, cashboxId: 'box1', cashboxName: 'Касса');

class _Fixed extends SessionController {
  @override
  Session? build() => _owner;
}

class _ClosedShift extends ShiftController {
  @override
  ShiftState build() => const ShiftState();
}

class _OpenShift extends ShiftController {
  @override
  ShiftState build() => const ShiftState(shift: ShiftInfo(id: 'sh-old', cashboxId: 'box1'));
}

ApiException shiftErr(String code) => ApiException('Смена закрыта', status: 400, payload: {'code': code, 'detail': 'x'});

Widget _app(Widget home, {required AppDatabase db, required ApiClient api, List<Override> extra = const [], String lang = 'ru'}) => ProviderScope(
  overrides: [
    databaseProvider.overrideWithValue(db),
    apiProvider.overrideWithValue(api),
    sessionProvider.overrideWith(_Fixed.new),
    ...extra,
  ],
  child: MaterialApp(
    theme: buildTheme(dark: false),
    locale: Locale(lang),
    supportedLocales: AppLocalizations.supportedLocales,
    localizationsDelegates: const [AppLocalizations.delegate, GlobalMaterialLocalizations.delegate, GlobalWidgetsLocalizations.delegate, GlobalCupertinoLocalizations.delegate],
    home: home,
  ),
);

/// Пока идёт закрытие смены, в кнопке крутится индикатор — pumpAndSettle не дождётся; ответы базы и фейка приходят вне часов теста.
Future<void> pumpFor(WidgetTester t, {int n = 12}) async {
  for (var i = 0; i < n; i++) {
    await t.runAsync(() => Future<void>.delayed(const Duration(milliseconds: 20)));
    await t.pump(const Duration(milliseconds: 100));
  }
}

AppLocalizations lx(String lang) => lookupAppLocalizations(Locale(lang));

void main() {
  late AppDatabase db;
  setUpAll(() {
    TestWidgetsFlutterBinding.ensureInitialized();
    Audit.testDirectory = Directory.systemTemp.createTempSync('nm_1211_');
  });
  setUp(() {
    db = AppDatabase(NativeDatabase.memory());
    Audit.resetForTests();
  });
  tearDown(() async {
    ApiText.l = null;
    await db.close();
  });

  // ------------------------------------------------------------------ блокер №1: тупик закрытия смены
  group('закрытие смены, когда чеки ждут смену', () {
    Future<void> queueSale() async {
      final offline = FakeApi((m, p, b, h, q) async => throw ApiException('Нет связи с сервером.'))..attach(_owner);
      await SalesRepository(offline, db).checkout(cart: Cart(lines: [CartLine(productId: 'w', name: 'Вода', price: 85, qty: 1)]), shiftId: 'sh-old', method: PayMethod.cash);
    }

    testWidgets('сервер закрыл смену: окно «Смена закрыта сервером» с кнопкой «Открыть смену», чек не потерян', (t) async {
      await queueSale();
      var serverClosed = false;
      final api = FakeApi((m, p, b, h, q) async {
        if (m == 'POST') throw shiftErr('shift_closed');
        if (p == 'api/construction/shifts/') {
          return {
            'results': serverClosed
                ? <dynamic>[]
                : [
                    {'id': 'sh-old', 'status': 'open', 'cashbox': 'box1', 'cashier': 'u1'},
                  ],
          };
        }
        return {'results': <dynamic>[]};
      })..attach(_owner);
      t.view.physicalSize = const Size(800, 1600);
      t.view.devicePixelRatio = 2;
      addTearDown(t.view.reset);
      await t.pumpWidget(_app(const CloseShiftScreen(), db: db, api: api, extra: [shiftProvider.overrideWith(_OpenShift.new)]));
      await t.pumpAndSettle();
      serverClosed = true; // сервер закрыл смену (полночь)
      await t.tap(find.byType(FilledButton).first);
      await pumpFor(t);
      final l = lx('ru');
      expect(find.text(l.shiftClosedByServerTitle), findsWidgets);
      expect(find.byKey(const Key('closeShiftOpenNewDialog')), findsOneWidget, reason: 'вместо тупика «чеки ждут отправки» — кнопка «Открыть смену»');
      expect(find.text(l.closeShiftWaitClosedBody(1)), findsOneWidget);
      // чек в очереди остался (не удалён и не «Не принято»)
      final rows = await db.select(db.outbox).get();
      expect(rows.single.status, 'pending');
      // отмена окна — на экране панель «Смена закрыта сервером» с кнопкой, а счётчик ждущих чеков показан
      await t.tap(find.text(l.cancel));
      await t.pumpAndSettle();
      expect(find.byKey(const Key('closeShiftServerClosed')), findsOneWidget);
      expect(find.byKey(const Key('closeShiftOpenNew')), findsOneWidget);
      expect(find.byKey(const Key('shiftWaitingBar')), findsOneWidget);
      expect(find.text(l.shiftWaitBar(1)), findsOneWidget);
      await t.pumpWidget(const SizedBox());
    });

    testWidgets('смена открыта, а чеки ждут старую: предлагается «Отправить в текущую смену», по согласию чек уходит', (t) async {
      await queueSale();
      var accept = false;
      final api = FakeApi((m, p, b, h, q) async {
        if (m == 'POST') {
          if (!accept || (b as Map).containsKey('shift')) throw shiftErr('shift_closed');
          return {'id': 's1', 'number': '1', 'total': '85.00'};
        }
        if (p == 'api/construction/shifts/') {
          return {
            'results': [
              {'id': 'sh-new', 'status': 'open', 'cashbox': 'box1', 'cashier': 'u1'},
            ],
          };
        }
        return {'results': <dynamic>[]};
      })..attach(_owner);
      t.view.physicalSize = const Size(800, 1600);
      t.view.devicePixelRatio = 2;
      addTearDown(t.view.reset);
      await t.pumpWidget(_app(const CloseShiftScreen(), db: db, api: api, extra: [shiftProvider.overrideWith(_OpenShift.new)]));
      await t.pumpAndSettle();
      await t.tap(find.byType(FilledButton).first);
      await pumpFor(t);
      final l = lx('ru');
      expect(find.byKey(const Key('shiftWaitReleaseOk')), findsOneWidget);
      expect(find.text(l.shiftWaitReleaseBody(1)), findsOneWidget);
      accept = true;
      await t.tap(find.byKey(const Key('shiftWaitReleaseOk')));
      await pumpFor(t);
      expect((await db.select(db.outbox).get()).single.status, 'sent');
      await t.pumpWidget(const SizedBox());
    });
  });

  // ------------------------------------------------------------------ БЛ-6: открытие смены
  group('открытие смены (БЛ-6)', () {
    test('повтор с cashbox_id — только по ошибке поля кассы', () async {
      var n = 0;
      final api = FakeApi((m, p, b, h, q) async {
        n++;
        if (n == 1) throw ApiException('cashbox', status: 400, payload: {'cashbox': ['Недопустимое значение']});
        return {'id': 's1', 'status': 'open', 'cashbox': 'box1'};
      });
      final shift = await ShiftRepository(api).open('box1', 100);
      expect(shift.id, 's1');
      expect(api.calls.length, 2);
      expect((api.bodies.last as Map).containsKey('cashbox_id'), isTrue);
    });

    test('shift_already_open и ошибка суммы — без второго запроса', () async {
      for (final e in [
        ApiException('Смена уже открыта', status: 400, payload: {'code': 'shift_already_open', 'detail': 'x'}),
        ApiException('Сумма неверна', status: 400, payload: {'opening_cash': ['Введите число']}),
        ApiException('x', status: 400),
      ]) {
        final api = FakeApi((m, p, b, h, q) async => throw e);
        await expectLater(ShiftRepository(api).open('box1', 100), throwsA(isA<ApiException>()));
        expect(api.calls.length, 1, reason: '${e.message}: без повтора');
      }
    });

    test('shift_already_open: смена перечитывается и считается открытой, ошибки нет', () async {
      final api = FakeApi((m, p, b, h, q) async {
        if (m == 'POST') throw ApiException('Смена уже открыта', status: 400, payload: {'code': 'shift_already_open'});
        return {
          'results': [
            {'id': 'sh9', 'status': 'open', 'cashbox': 'box1', 'cashier': 'u1'},
          ],
        };
      });
      final c = ProviderContainer(overrides: [databaseProvider.overrideWithValue(db), sessionProvider.overrideWith(_Fixed.new), shiftRepoProvider.overrideWithValue(ShiftRepository(api))]);
      addTearDown(c.dispose);
      await c.read(shiftProvider.notifier).open(100);
      expect(c.read(shiftProvider).shift?.id, 'sh9');
    });
  });

  // ------------------------------------------------------------------ подписка
  group('подписка 1/3/6/12 и счёт ELQR', () {
    final cfgJson = {
      'available': true,
      'mode': 'live',
      'bank_fee': '30.00',
      'months': [1, 3, 6, 12],
      'current_plan': 'standard',
      'valid_until': '2026-12-30',
      'qr_ttl_seconds': 1200,
      'period_discounts': {'3': 5, '6': 10, '12': 20},
      'gift_months': {'12': 1},
      'plans': [
        {
          'code': 'start',
          'name': {'ru': 'Старт'},
          'price_month': 1300,
          'prices': {'1': 1300, '3': '3705.00', '6': '7020', '12': 12480},
        },
        {
          'code': 'standard',
          'name': {'ru': 'Стандарт'},
          'price_month': 3600,
          'prices': {'1': 3600, '3': 10260, '6': 19440, '12': 34560},
        },
      ],
    };

    test('разбор config: цены сроков, скидки, подарок, комиссия; без prices — один месяц', () {
      final c = BillingConfig.parse(cfgJson);
      expect(c.available, isTrue);
      expect(c.bankFee, 30);
      expect(c.termsFor('standard'), [1, 3, 6, 12]);
      expect(c.termPrice('standard', 3), 10260);
      expect(c.termPrice('start', 3), 3705);
      expect(c.discountPercent(12), 20);
      expect(c.giftFor(12), 1);
      expect(c.giftFor(3), 0);
      expect(c.currentPlan, 'standard');
      final old = BillingConfig.parse({'available': true, 'plans': [{'code': 'start', 'price_month': 1300}]});
      expect(old.termsFor('start'), [1], reason: 'старый сервер: только месяц, своих скидок не считаем');
      expect(old.termPrice('start', 1), 1300);
      expect(old.termPrice('start', 12), isNull);
    });

    test('разбор счёта: сумма, extend_months, строки, QR; статусы', () {
      final inv = BillingInvoice.parse({
        'invoice_id': 'i1',
        'status': 'pending',
        'months': 12,
        'extend_months': 13,
        'amount': '34590.00',
        'bank_fee': 30,
        'lines': [
          {'title': 'Подписка NurCRM, 12 мес.', 'amount': '43200'},
          {'title': 'Комиссия банка', 'amount': 30},
        ],
        'qr_image': 'data:image/png;base64,iVBORw0KGgo=',
        'qr_link': 'https://bank/pay',
        'expires_at': '2026-12-11T12:20:00+06:00',
      });
      expect(inv.id, 'i1');
      expect(inv.extendMonths, 13);
      expect(inv.amount, 34590);
      expect(inv.lines.length, 2);
      expect(inv.qrBytes, isNotNull);
      expect(inv.isFinal, isFalse);
      expect(parseBillingStatus('paid'), BillingStatus.paid);
      expect(BillingInvoice.parse({'status': 'expired'}).isFinal, isTrue);
    });

    test('ключ повтора — по паре тариф+срок: тот же при повторе, новый при другой паре и после ответа', () {
      var n = 0;
      final k = BillingAttemptKey(() => 'k${++n}');
      final a = k.forPair('standard', 3);
      expect(k.forPair('standard', 3), a);
      final b = k.forPair('standard', 6);
      expect(b, isNot(a));
      expect(k.forPair('start', 6), isNot(b));
      final c = k.forPair('start', 6);
      k.reset();
      expect(k.forPair('start', 6), isNot(c));
    });

    test('коды ошибок оплаты разбираются по code и статусу', () {
      ApiException e(String code, [int s = 400]) => ApiException('x', status: s, payload: {'code': code});
      expect(classifyBilling(e('billing_unavailable', 409)), BillingError.unavailable);
      expect(classifyBilling(e('invalid')), BillingError.invalidTerm);
      expect(classifyBilling(e('plan_unknown')), BillingError.planUnknown);
      expect(classifyBilling(e('too_many_invoices', 429)), BillingError.tooMany);
      expect(classifyBilling(e('bank_unavailable', 502)), BillingError.bankUnavailable);
      expect(classifyBilling(e('invoice_final', 409)), BillingError.invoiceFinal);
      expect(classifyBilling(ApiException('x', status: 403)), BillingError.noRights);
      expect(classifyBilling(ApiException('Нет связи')), BillingError.other);
    });

    testWidgets('экран: срок 3 мес. — цена и комиссия сверху, счёт с extend_months и Idempotency-Key, «Оплачено» с датой', (t) async {
      var polls = 0;
      final api = FakeApi((m, p, b, h, q) async {
        if (p == 'api/users/billing/config/') return cfgJson;
        if (m == 'POST' && p == 'api/users/billing/invoices/') {
          return {
            'invoice_id': 'inv1',
            'status': 'pending',
            'months': (b as Map)['months'],
            'extend_months': 3,
            'amount': '10290.00',
            'lines': [
              {'title': 'Подписка NurCRM, 3 мес.', 'amount': '10260'},
              {'title': 'Комиссия банка', 'amount': '30'},
            ],
            'qr_link': 'https://bank/pay',
            'expires_at': DateTime.now().add(const Duration(minutes: 20)).toIso8601String(),
          };
        }
        if (p == 'api/users/billing/invoices/inv1/') {
          polls++;
          return {'invoice_id': 'inv1', 'status': polls < 2 ? 'pending' : 'paid', 'valid_until': '2027-03-30', 'amount': '10290.00', 'months': 3};
        }
        throw ApiException('Нет связи с сервером.');
      })..attach(_owner);
      t.view.physicalSize = const Size(800, 2000);
      t.view.devicePixelRatio = 2;
      addTearDown(t.view.reset);
      await t.pumpWidget(_app(const SubscriptionScreen(pollEvery: Duration(milliseconds: 200)), db: db, api: api));
      await t.pumpAndSettle();
      final l = lx('ru');
      expect(find.byKey(const Key('subTerm_12')), findsOneWidget);
      expect(find.textContaining(l.subGiftBadge(1)), findsOneWidget, reason: 'у года — месяц в подарок');
      await t.tap(find.byKey(const Key('subTerm_3')));
      await t.pumpAndSettle();
      expect(find.byKey(const Key('subFeeNote')), findsOneWidget);
      expect(find.textContaining('30'), findsWidgets);
      await t.tap(find.byKey(const Key('subPay')));
      await t.pump();
      await t.pump(const Duration(milliseconds: 50));
      expect(api.bodies.whereType<Map>().any((b) => b['months'] == 3 && b['plan_code'] == 'standard'), isTrue);
      final created = api.headersSeen.firstWhere((h) => h?['Idempotency-Key'] != null)!;
      expect(created['Idempotency-Key'], isNotEmpty);
      expect(created['Idempotency-Key'], isNot(contains('-')));
      expect(find.byKey(const Key('subAmount')), findsOneWidget);
      // опрос → оплачено
      for (var i = 0; i < 6 && find.byKey(const Key('subPaidTitle')).evaluate().isEmpty; i++) {
        await t.pump(const Duration(milliseconds: 250));
      }
      expect(find.byKey(const Key('subPaidTitle')), findsOneWidget);
      expect(find.text(l.subPaid), findsOneWidget);
      expect(find.text(l.subPaidUntil('30.03.2027')), findsOneWidget);
      await t.pumpWidget(const SizedBox());
      await t.pump(const Duration(seconds: 1));
    });

    testWidgets('нет оплаты через приложение (available:false) — понятный текст, без кнопки оплаты', (t) async {
      final api = FakeApi((m, p, b, h, q) async => {'available': false, 'plans': <dynamic>[]})..attach(_owner);
      await t.pumpWidget(_app(const SubscriptionScreen(), db: db, api: api));
      await t.pumpAndSettle();
      expect(find.text(lx('ru').srvErrBillingUnavailable), findsOneWidget);
      expect(find.byKey(const Key('subPay')), findsNothing);
    });

    test('надписи подписки и кодов оплаты — на всех 5 языках', () {
      for (final lang in ['ru', 'ky', 'en', 'tr', 'uz']) {
        final l = lx(lang);
        for (final s in [
          l.subTitle, l.subPlan, l.subTerm, l.subPayElqr, l.subWaiting, l.subProcessing, l.subOpenBank, l.subCopyLink, l.subPaid, l.subReceipt, l.subDone, l.subNewQr,
          l.subTryAgain, l.subExpired, l.subCancelled, l.subFailed, l.subPayMenu, l.subPayMenuHint, l.subNoRights, l.modFreeOnPlan, l.modUpdateBtn,
          l.subMonths(3), l.subDiscountBadge('5'), l.subGiftBadge(1), l.subFeeNote('1', '2', '3'), l.subToPay('1'), l.subExtend(13, 12, 1), l.subPaidUntil('01.01.2027'),
          l.shiftWaitReleaseTitle, l.shiftWaitReleaseOk, l.shiftWaitBar(2), l.shiftWaitReleaseBody(2), l.closeShiftWaitClosedBody(2), l.closeShiftNoShiftBody, l.shiftWaitDebtHeld(1),
        ]) {
          expect(s.trim(), isNotEmpty, reason: lang);
        }
      }
    });
  });

  // ------------------------------------------------------------------ словарь кодов отказа
  group('словарь кодов отказа сервера', () {
    test('у каждого известного кода есть текст на всех 5 языках, и тексты различаются по языкам', () {
      for (final code in ServerCodes.known) {
        final ru = ServerCodes.text(lx('ru'), code);
        expect(ru, isNotNull, reason: code);
        for (final lang in ['ky', 'en', 'tr', 'uz']) {
          final txt = ServerCodes.text(lx(lang), code);
          expect(txt, isNotNull, reason: '$code $lang');
          expect(txt!.trim(), isNotEmpty, reason: '$code $lang');
          expect(txt, isNot(ru), reason: '$code: перевод на $lang не должен совпадать с русским');
        }
      }
    });

    test('код ищется в корне и во вложенных строках; незнакомый код — null', () {
      expect(ServerCodes.find({'code': 'price_below_cost', 'detail': 'x'}), 'price_below_cost');
      expect(ServerCodes.find({'error': 'PRICE_ZERO'}), 'price_zero');
      expect(
        ServerCodes.find({
          'errors': [
            {'index': 1, 'code': 'barcode_checksum'},
          ],
        }),
        'barcode_checksum',
      );
      expect(ServerCodes.find({'code': 'something_new'}), isNull);
      expect(ServerCodes.find('text'), isNull);
    });

    test('ApiText.friendly: известный код — текст на языке приложения; без языка и незнакомый — как раньше', () {
      final body = {'code': 'price_below_cost', 'detail': 'Цена ниже закупки'};
      ApiText.l = null;
      expect(ApiText.friendly(body, 400), 'Цена ниже закупки');
      ApiText.l = lx('en');
      expect(ApiText.friendly(body, 400), lx('en').srvErrPriceBelowCost);
      ApiText.l = lx('uz');
      expect(ApiText.friendly(body, 400), lx('uz').srvErrPriceBelowCost);
      expect(ApiText.friendly({'code': 'zzz', 'detail': 'Своё'}, 400), 'Своё');
    });
  });

  // ------------------------------------------------------------------ купон
  group('код купона', () {
    test('дефисы, пробелы, нижний регистр и раскладка ЙЦУКЕН — тот же код', () {
      expect(couponParse('NMC7K3QW9XAB2'), 'NMC7K3QW9XAB2');
      expect(couponParse('nmc-7k3q-w9xa-b2'), 'NMC7K3QW9XAB2');
      expect(couponParse(' NMC 7K3Q_W9XA B2 '), 'NMC7K3QW9XAB2');
      // та же строка, набранная в русской раскладке: N→Т M→Ь C→С K→Л Q→Й W→Ц X→Ч A→Ф B→И
      expect(couponParse('ТЬС7Л3ЙЦ9ЧФИ2'), 'NMC7K3QW9XAB2');
      expect(couponParse('тьс-7л3й-ц9чф-и2'), 'NMC7K3QW9XAB2');
      expect(looksLikeCoupon('ТЬС7Л3ЙЦ9ЧФИ2'), isTrue);
      expect(couponNormalize('nmc-7k3q-w9xa-b2'), 'NMC7K3QW9XAB2');
    });

    test('обычный штрихкод, лишние и недопустимые знаки — не купон', () {
      expect(looksLikeCoupon('4600000000017'), isFalse);
      expect(looksLikeCoupon('NMC7K3QW9XAB'), isFalse);
      expect(looksLikeCoupon('NMCOOOOOOOOOO'), isFalse);
      expect(looksLikeCoupon('NMC7K3QW9XAB22'), isFalse);
      expect(looksLikeCoupon(''), isFalse);
    });

    test('проверка с клиентом: client уходит в запросе', () async {
      Map<String, dynamic>? query;
      final api = FakeApi((m, p, b, h, q) async {
        query = q;
        return {'ok': true, 'kind': 'percent', 'value': '10'};
      });
      await CouponRepository(api).check('NMC7K3QW9XAB2', clientId: 'c7');
      expect(query, {'client': 'c7'});
    });
  });

  // ------------------------------------------------------------------ ревизия страницами
  group('ревизия читает каталог страницами', () {
    testWidgets('450 товаров: всего — счётом из базы, список подгружается при прокрутке, итог по посчитанному верный', (t) async {
      for (var i = 0; i < 450; i++) {
        final id = 'p${i.toString().padLeft(3, '0')}';
        await db.upsertProduct(ProductsCompanion.insert(id: id, name: 'Товар $id', quantity: const Value(10), price: const Value(50), searchKey: Value('товар $id')));
      }
      t.view.physicalSize = const Size(800, 1600);
      t.view.devicePixelRatio = 2;
      addTearDown(t.view.reset);
      await t.pumpWidget(_app(const AuditScreen(), db: db, api: FakeApi((m, p, b, h, q) async => {})));
      await t.pumpAndSettle();
      final l = lx('ru');
      await t.tap(find.text(l.allStock));
      await t.pumpAndSettle();
      expect(find.text(l.checkedOf(0, 450)), findsOneWidget, reason: 'всего — счёт из базы, а не длина прочитанного списка');
      expect(find.text('Товар p449'), findsNothing, reason: 'последняя страница ещё не прочитана');
      final scrollable = find.byWidgetPredicate((w) => w is Scrollable && w.axis == Axis.vertical).first;
      await t.scrollUntilVisible(find.text('Товар p449'), 400, scrollable: scrollable, maxScrolls: 200);
      await t.pumpAndSettle();
      expect(find.text('Товар p449'), findsOneWidget, reason: 'страницы подгрузились при прокрутке');
      await t.pumpWidget(const SizedBox());
      await t.pump(const Duration(seconds: 1));
    });
  });

  // ------------------------------------------------------------------ аудит раунда 4, У-1: продажа «в долг», ждущая закрытую смену
  group('У-1: чек «в долг» ждёт решения кассира и не блокирует закрытие новой смены', () {
    Future<String> queueDebt({double prepay = 0}) async {
      final offline = FakeApi((m, p, b, h, q) async => throw ApiException('Нет связи с сервером.'))..attach(_owner);
      await SalesRepository(offline, db).checkout(cart: Cart(lines: [CartLine(productId: 'w', name: 'Вода', price: 85, qty: 1)]), shiftId: 'sh-old', method: PayMethod.cash);
      final row = (await db.select(db.outbox).get()).single;
      final m = (jsonDecode(row.body) as Map).cast<String, dynamic>();
      (m['payment'] as Map)['method'] = 'debt';
      if (prepay > 0) (m['payment'] as Map)['received'] = prepay.toStringAsFixed(2);
      await (db.update(db.outbox)..where((o) => o.id.equals(row.id))).write(OutboxCompanion(body: Value(jsonEncode(m))));
      return row.id;
    }

    Future<String> queueBonusFor(String saleRowId) async {
      final offline = FakeApi((m, p, b, h, q) async => throw ApiException('Нет связи с сервером.'))..attach(_owner);
      return SalesRepository(offline, db).queueBonus(clientId: 'c1', delta: 5, reason: 'earn', keyRef: saleRowId, afterSale: saleRowId);
    }

    SyncService syncOn(FakeApi api) => SyncService(db: db, sales: SalesRepository(api, db), stock: StockRepository(api, db), catalog: CatalogRepository(api, db), owner: () => 'a@x.kg');

    test('отказ «смена закрыта» → чек в счёте долгов, не в обычных ждущих; решения: отправить / снять', () async {
      final id = await queueDebt();
      final api = FakeApi((m, p, b, h, q) async {
        if (m == 'POST' && (b as Map).containsKey('shift')) throw shiftErr('shift_closed');
        return {'id': 's1', 'number': '1', 'total': '85.00'};
      })..attach(_owner);
      final sync = syncOn(api);
      await sync.runQueue();
      expect(sync.debtWaitingCount, 1);
      expect(sync.debtWaitingIds, {id});
      expect(sync.plainWaitingCount, 0, reason: 'обычных ждущих нет — общее «отправить в текущую смену» долг не трогает');
      // «Отправить в текущую смену» — только явным решением: shift убирается, чек уходит
      expect(await sync.releaseWaitingDebt(), 1);
      await sync.runQueue();
      expect((await db.select(db.outbox).get()).single.status, 'sent');
      expect(sync.debtWaitingCount, 0);
    });

    test('«Снять»: чек уходит из очереди (dropped), долг не отправляется, остаток возвращается', () async {
      await db.upsertProduct(ProductsCompanion.insert(id: 'w', name: 'Вода', quantity: const Value(10)));
      final id = await queueDebt();
      final api = FakeApi((m, p, b, h, q) async => throw shiftErr('shift_closed'))..attach(_owner);
      final sync = syncOn(api);
      await sync.runQueue();
      expect(sync.debtWaitingIds, {id});
      expect(await sync.dropWaitingDebt(), 1);
      expect((await db.select(db.outbox).get()).single.status, 'dropped');
      expect(sync.debtWaitingCount, 0);
      expect(api.calls.where((c) => c.startsWith('POST')).length, 1, reason: 'после «Снять» ничего не отправляется');
    });

    testWidgets('закрытие новой смены не блокируется ждущим долгом; плашка «ждут решения» с кнопкой «Решить» → «Снять» с подтверждением', (t) async {
      final id = await queueDebt();
      final api = FakeApi((m, p, b, h, q) async {
        if (m == 'POST') throw shiftErr('shift_closed');
        if (p == 'api/construction/shifts/') {
          return {
            'results': [
              {'id': 'sh-new', 'status': 'open', 'cashbox': 'box1', 'cashier': 'u1'},
            ],
          };
        }
        return {'results': <dynamic>[]};
      })..attach(_owner);
      t.view.physicalSize = const Size(800, 1600);
      t.view.devicePixelRatio = 2;
      addTearDown(t.view.reset);
      await t.pumpWidget(_app(const CloseShiftScreen(), db: db, api: api, extra: [shiftProvider.overrideWith(_OpenShift.new)]));
      await t.pumpAndSettle();
      await t.tap(find.byType(FilledButton).first); // «Закрыть смену»
      await pumpFor(t);
      final l = lx('ru');
      expect(find.text(l.closeShiftAsk), findsOneWidget, reason: 'раньше здесь был тост «чеки ждут отправки» без выхода — теперь идёт обычное подтверждение закрытия');
      await t.tap(find.text(l.cancel).last);
      await t.pumpAndSettle();
      expect(find.byKey(const Key('shiftWaitingDebtBar')), findsOneWidget);
      expect(find.text(l.shiftWaitDebtBar(1)), findsOneWidget);
      await t.tap(find.byKey(const Key('shiftWaitingDebtAction')));
      await t.pumpAndSettle();
      expect(find.text(l.shiftWaitDebtTitle), findsOneWidget);
      expect(find.byKey(const Key('debtWaitSend')), findsOneWidget);
      await t.tap(find.byKey(const Key('debtWaitDrop')));
      await t.pumpAndSettle();
      expect(find.text(l.shiftWaitDebtDropAsk(1)), findsOneWidget, reason: 'второе подтверждение: долг клиента не запишется');
      await t.tap(find.byKey(const Key('debtWaitDropOk')));
      await pumpFor(t, n: 4);
      expect((await db.select(db.outbox).get()).firstWhere((r) => r.id == id).status, 'dropped');
      await t.pumpWidget(const SizedBox());
    });

    test('ревью п. 1: бонус клиента к ждущему долговому чеку не считается неотправленным; «Снять» снимает и его', () async {
      final id = await queueDebt();
      final bonus = await queueBonusFor(id);
      final api = FakeApi((m, p, b, h, q) async => throw shiftErr('shift_closed'))..attach(_owner);
      final sync = syncOn(api);
      await sync.runQueue();
      final rows = await db.select(db.outbox).get();
      final b = rows.firstWhere((r) => r.id == bonus);
      expect(SyncService.bonusAfter(b), id);
      expect(await sync.dropWaitingDebt(), 1);
      final after = await db.select(db.outbox).get();
      expect(after.firstWhere((r) => r.id == id).status, 'dropped');
      expect(after.firstWhere((r) => r.id == bonus).status, 'dropped', reason: 'бонус снят вместе с чеком');
    });

    testWidgets('ревью п. 1 и 8: закрытие смены не блокируется бонусом ждущего долга; «Снять» предупреждает о предоплате', (t) async {
      final id = await queueDebt(prepay: 100);
      final bonus = await queueBonusFor(id);
      final api = FakeApi((m, p, b, h, q) async {
        if (m == 'POST') throw shiftErr('shift_closed');
        if (p == 'api/construction/shifts/') {
          return {
            'results': [
              {'id': 'sh-new', 'status': 'open', 'cashbox': 'box1', 'cashier': 'u1'},
            ],
          };
        }
        return {'results': <dynamic>[]};
      })..attach(_owner);
      t.view.physicalSize = const Size(800, 1600);
      t.view.devicePixelRatio = 2;
      addTearDown(t.view.reset);
      await t.pumpWidget(_app(const CloseShiftScreen(), db: db, api: api, extra: [shiftProvider.overrideWith(_OpenShift.new)]));
      await t.pumpAndSettle();
      await t.tap(find.byType(FilledButton).first);
      await pumpFor(t);
      final l = lx('ru');
      expect(find.text(l.closeShiftAsk), findsOneWidget, reason: 'бонус долгового чека не блокирует закрытие');
      await t.tap(find.text(l.cancel).last);
      await t.pumpAndSettle();
      await t.tap(find.byKey(const Key('shiftWaitingDebtAction')));
      await t.pumpAndSettle();
      await t.tap(find.byKey(const Key('debtWaitDrop')));
      await t.pumpAndSettle();
      expect(find.textContaining(l.shiftWaitDebtDropPrepay('100')), findsOneWidget, reason: 'предоплата остаётся в ящике — сказано прямо');
      await t.tap(find.byKey(const Key('debtWaitDropOk')));
      await pumpFor(t, n: 4);
      final rows = await db.select(db.outbox).get();
      expect(rows.firstWhere((r) => r.id == id).status, 'dropped');
      expect(rows.firstWhere((r) => r.id == bonus).status, 'dropped');
      await t.pumpWidget(const SizedBox());
    });

    test('ревью п. 6: после перезапуска списки ждущих восстанавливаются из базы (до прохода очереди)', () async {
      final id = await queueDebt();
      final api = FakeApi((m, p, b, h, q) async => throw shiftErr('shift_closed'))..attach(_owner);
      await syncOn(api).runQueue();
      final reborn = syncOn(FakeApi((m, p, b, h, q) async => throw ApiException('нет'))..attach(_owner)); // «новый запуск»: память пуста
      expect(reborn.debtWaitingCount, 0);
      await reborn.restoreWaiting();
      expect(reborn.debtWaitingIds, {id});
      expect(reborn.debtWaitingCount, 1);
      expect(reborn.shiftWaitingCount, 1);
    });

    test('ревью п. 5: «Отправить» во время идущего прохода — ждёт его и уходит со СВЕЖИМ текстом чека (без старой смены)', () async {
      final id = await queueDebt();
      final gate = <Completer<void>>[];
      final bodies = <Map>[];
      final api = FakeApi((m, p, b, h, q) async {
        bodies.add(b as Map);
        if (b.containsKey('shift')) {
          if (gate.isNotEmpty) await gate.first.future; // проход «завис» на старом тексте
          throw shiftErr('shift_closed');
        }
        return {'id': 's1', 'number': '1', 'total': '85.00'};
      })..attach(_owner);
      final sync = syncOn(api);
      await sync.runQueue(); // отказ → ждёт решения
      gate.add(Completer<void>());
      final pass = sync.retryShiftWaitingNow(); // идёт проход со старой копией
      await Future<void>.delayed(const Duration(milliseconds: 50));
      final release = sync.releaseWaitingDebt(); // нажали «Отправить» посреди прохода
      gate.first.complete();
      await pass;
      expect(await release, 1);
      await sync.runQueue();
      final row = (await db.select(db.outbox).get()).firstWhere((r) => r.id == id);
      expect(row.status, 'sent');
      expect(bodies.last.containsKey('shift'), isFalse, reason: 'последняя отправка — без закрытой смены');
    });

    testWidgets('ревью п. 7: «Отправить в текущую смену» для долга требует открытой смены (как у обычных чеков)', (t) async {
      final id = await queueDebt();
      final api = FakeApi((m, p, b, h, q) async {
        if (m == 'POST') throw shiftErr('shift_closed');
        return {'results': <dynamic>[]};
      })..attach(_owner);
      t.view.physicalSize = const Size(800, 1600);
      t.view.devicePixelRatio = 2;
      addTearDown(t.view.reset);
      await t.pumpWidget(_app(const Scaffold(body: ShiftWaitingBar()), db: db, api: api, extra: [shiftProvider.overrideWith(_ClosedShift.new)]));
      await t.pumpAndSettle();
      final c = ProviderScope.containerOf(t.element(find.byType(ShiftWaitingBar)));
      await t.runAsync(() => c.read(syncProvider).runQueue());
      await t.pumpAndSettle();
      await t.tap(find.byKey(const Key('shiftWaitingDebtAction')));
      await t.pumpAndSettle();
      await t.tap(find.byKey(const Key('debtWaitSend')));
      await t.pumpAndSettle();
      final l = lx('ru');
      expect(find.text(l.openShift), findsWidgets, reason: 'вместо отправки — предложение открыть смену');
      final body = jsonDecode((await db.select(db.outbox).get()).firstWhere((r) => r.id == id).body) as Map;
      expect(body.containsKey('shift'), isTrue, reason: 'чек не тронут, пока смены нет');
      await t.pumpWidget(const SizedBox());
    });
  });
}
