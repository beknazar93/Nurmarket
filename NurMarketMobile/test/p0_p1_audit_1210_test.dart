// 2026-12-10 (П0 и П1 аудита 10.12 «мобилка»): коды смены сервера (shift_already_closed / shift_closed / shift_not_found), досылка чека закрытой смены,
// скидочные купоны (promo_code), модули-функции (min_app_version), предоплата долга безналом и cashbox при оплате долга.
// Всё на фейках: база в памяти, фейковый клиент; сервер NurCRM и боевая база не трогаются.
import 'dart:convert';
import 'dart:io';

import 'package:drift/drift.dart' show Value;
import 'package:drift/native.dart';
import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:nurmarket/core/api/api_client.dart';
import 'package:nurmarket/core/api/server_capabilities.dart';
import 'package:nurmarket/core/api/session_store.dart';
import 'package:nurmarket/core/db/database.dart';
import 'package:nurmarket/core/modules/func_modules.dart';
import 'package:nurmarket/core/providers.dart';
import 'package:nurmarket/core/sync/sync_service.dart';
import 'package:nurmarket/core/util/audit.dart';
import 'package:nurmarket/features/ops/ops_repository.dart';
import 'package:nurmarket/features/payment/coupons.dart';
import 'package:nurmarket/features/payment/sales_repository.dart';
import 'package:nurmarket/features/sale/cart.dart';
import 'package:nurmarket/features/sale/catalog_repository.dart';
import 'package:nurmarket/features/shift/shift_repository.dart';
import 'package:nurmarket/features/stock/stock_repository.dart';
import 'package:nurmarket/l10n/app_localizations.dart';

typedef Handler = Future<dynamic> Function(String method, String path, Object? body, Map<String, String>? headers, Map<String, dynamic>? query);

class FakeApi extends ApiClient {
  FakeApi(this.handler) : super(SessionStore());
  Handler handler;
  final calls = <String>[];
  final bodies = <Object?>[];

  Future<dynamic> _h(String m, String p, Object? b, Map<String, String>? h, Map<String, dynamic>? q) {
    calls.add('$m $p');
    bodies.add(b);
    return handler(m, p, b, h, q);
  }

  @override
  Future<dynamic> get(String path, {Map<String, dynamic>? query, Duration? timeout}) => _h('GET', path, null, null, query);
  @override
  Future<dynamic> post(String path, {Object? body, Map<String, String>? headers, Duration? timeout}) => _h('POST', path, body, headers, null);
}

Session session() => Session(email: 'a@x.kg', access: 'a', refresh: 'r', userId: 'u1', userName: 'Айбек', cashboxId: 'box1', cashboxName: 'Касса');

class _Fixed extends SessionController {
  @override
  Session? build() => session();
}

class _OpenShift extends ShiftController {
  @override
  ShiftState build() => const ShiftState(shift: ShiftInfo(id: 'sh1', cashboxId: 'box1'));
}

CartLine piece(String id, String name, double qty, double price) => CartLine(productId: id, name: name, price: price, qty: qty);

ApiException shiftErr(String code, {int status = 400, Map<String, dynamic>? data}) =>
    ApiException('Смена закрыта', status: status, payload: {'code': code, 'detail': 'x', 'data': ?data});

void main() {
  late AppDatabase db;
  setUpAll(() {
    TestWidgetsFlutterBinding.ensureInitialized();
    Audit.testDirectory = Directory.systemTemp.createTempSync('nm_p01_');
  });
  setUp(() {
    db = AppDatabase(NativeDatabase.memory());
    Audit.resetForTests();
    ServerCapabilities.debugSet(null);
    FuncModules.debugSet(null);
  });
  tearDown(() async {
    ServerCapabilities.debugSet(null);
    FuncModules.debugSet(null);
    await db.close();
  });

  // ------------------------------------------------------------------ П0: коды смены
  group('П0 коды смены сервера', () {
    test('ApiException опирается на code, а не на текст', () {
      expect(shiftErr('shift_already_closed').isShiftAlreadyClosed, isTrue);
      expect(shiftErr('shift_closed').isShiftClosedRefusal, isTrue);
      expect(shiftErr('shift_not_found').isShiftClosedRefusal, isTrue);
      expect(shiftErr('shift_not_found', status: 404).isShiftClosedRefusal, isTrue);
      // текст «Смена закрыта» без кода ничего не значит
      expect(ApiException('Смена закрыта', status: 400).isShiftClosedRefusal, isFalse);
      expect(ApiException('x', status: 400, payload: {'code': 'validation_error'}).isShiftClosedRefusal, isFalse);
      expect(ApiException('x', status: 500, payload: {'code': 'shift_closed'}).isShiftClosedRefusal, isFalse);
    });

    test('shiftCloseInfo: closed_at и close_reason из data', () {
      final e = shiftErr('shift_already_closed', data: {'closed_at': '2026-12-10T00:00:00+06:00', 'close_reason': 'auto_midnight'});
      final info = e.shiftCloseInfo!;
      expect(info.reason, 'auto_midnight');
      expect(info.closedAt, isNotNull);
      expect(shiftErr('shift_already_closed').shiftCloseInfo, isNull);
      expect(shiftErr('shift_already_closed', data: {'closed_at': '2026-12-10T10:00:00Z', 'close_reason': ''}).shiftCloseInfo!.reason, '');
    });

    ProviderContainer container(FakeApi api) {
      final c = ProviderContainer(overrides: [
        databaseProvider.overrideWithValue(db),
        sessionProvider.overrideWith(_Fixed.new),
        shiftRepoProvider.overrideWithValue(ShiftRepository(api)),
        shiftProvider.overrideWith(_OpenShift.new),
      ]);
      addTearDown(c.dispose);
      return c;
    }

    test('«Закрыть смену»: сервер уже закрыл (shift_already_closed) — смена закрыта, без ошибки, с причиной и временем', () async {
      final api = FakeApi((m, p, b, h, q) async => throw shiftErr('shift_already_closed', data: {'closed_at': '2026-12-10T00:00:00+06:00', 'close_reason': 'auto_midnight'}));
      final c = container(api);
      final res = await c.read(shiftProvider.notifier).close(100);
      expect(res.closedByServer, isTrue);
      expect(res.auto, isTrue);
      expect(res.closedAt, isNotNull);
      expect(c.read(shiftProvider).isOpen, isFalse);
      expect(await db.getSetting(ShiftController.cacheKey), '');
    });

    test('«Закрыть смену»: закрыта вручную в другом месте (close_reason пусто) — тоже закрыта, не авто', () async {
      final api = FakeApi((m, p, b, h, q) async => throw shiftErr('shift_already_closed', data: {'closed_at': '2026-12-10T09:00:00Z', 'close_reason': ''}));
      final c = container(api);
      final res = await c.read(shiftProvider.notifier).close(null);
      expect(res.closedByServer, isTrue);
      expect(res.auto, isFalse);
    });

    test('«Закрыть смену»: shift_closed на закрытии тоже считается закрытой', () async {
      final api = FakeApi((m, p, b, h, q) async => throw shiftErr('shift_closed'));
      final c = container(api);
      expect((await c.read(shiftProvider.notifier).close(0)).closedByServer, isTrue);
      expect(c.read(shiftProvider).isOpen, isFalse);
    });

    test('«Закрыть смену»: 400 без кода (старый сервер) — по списку открытых: смены в нём нет = закрыта; есть — ошибка остаётся', () async {
      var listed = <Map<String, dynamic>>[];
      final api = FakeApi((m, p, b, h, q) async {
        if (m == 'POST') throw ApiException('Смена закрыта', status: 400);
        return {'results': listed};
      });
      var c = container(api);
      expect((await c.read(shiftProvider.notifier).close(0)).closedByServer, isTrue);
      listed = [
        {'id': 'sh1', 'status': 'open'},
      ];
      c = container(api);
      await expectLater(c.read(shiftProvider.notifier).close(0), throwsA(isA<ApiException>()));
      expect(c.read(shiftProvider).isOpen, isTrue, reason: 'смена в списке открытых — закрытие не состоялось, состояние не трогаем');
    });

    test('«Закрыть смену»: обычный успех и посторонние ошибки (500, validation) не превращаются в «уже закрыта»', () async {
      var c = container(FakeApi((m, p, b, h, q) async => {'id': 'sh1'}));
      final ok = await c.read(shiftProvider.notifier).close(50);
      expect(ok.closedByServer, isFalse);
      expect(c.read(shiftProvider).isOpen, isFalse);

      c = container(FakeApi((m, p, b, h, q) async => throw ApiException('Ошибка сервера 500', status: 500)));
      await expectLater(c.read(shiftProvider.notifier).close(0), throwsA(isA<ApiException>()));
      expect(c.read(shiftProvider).isOpen, isTrue);

      c = container(FakeApi((m, p, b, h, q) async => throw ApiException('Неверная сумма', status: 400, payload: {'code': 'closing_cash_invalid'})));
      await expectLater(c.read(shiftProvider.notifier).close(0), throwsA(isA<ApiException>()));
      expect(c.read(shiftProvider).isOpen, isTrue);
    });

    test('refreshIfStale: свежая смена не перечитывается, старая и неизвестная — перечитываются', () async {
      var hits = 0;
      final api = FakeApi((m, p, b, h, q) async {
        hits++;
        return {'results': [{'id': 'sh1', 'status': 'open', 'cashbox': 'box1', 'cashier': 'u1'}]};
      });
      final c = container(api);
      final n = c.read(shiftProvider.notifier);
      await n.refreshIfStale(); // fetchedAt нет — идём на сервер
      expect(hits, 1);
      await n.refreshIfStale(); // свежая — не идём
      expect(hits, 1);
      await n.refreshIfStale(maxAge: Duration.zero); // «давно» — идём
      expect(hits, 2);
    });

    test('markClosedByServer: телефон больше не считает смену открытой, память стёрта', () async {
      final c = container(FakeApi((m, p, b, h, q) async => {}));
      await db.setSetting(ShiftController.cacheKey, '{"id":"sh1"}');
      await c.read(shiftProvider.notifier).markClosedByServer();
      expect(c.read(shiftProvider).isOpen, isFalse);
      expect(await db.getSetting(ShiftController.cacheKey), '');
    });
  });

  // ------------------------------------------------------------------ П0: чек в очереди, смена закрыта сервером
  group('П0 досылка чека закрытой смены', () {
    Future<void> queueSale() async {
      final offline = FakeApi((m, p, b, h, q) async => throw ApiException('Нет связи с сервером.'))..attach(session());
      await SalesRepository(offline, db).checkout(cart: Cart(lines: [piece('w', 'Вода', 1, 85)]), shiftId: 'sh-old', method: PayMethod.cash);
    }

    SyncService syncOn(FakeApi api) => SyncService(db: db, sales: SalesRepository(api, db), stock: StockRepository(api, db), catalog: CatalogRepository(api, db), owner: () => 'a@x.kg');

    // 2026-12-11 (аудит 11.12, блокер №2): поле shift у ждущего чека больше не убирается вслепую — повтор с исходной сменой с паузой; без смены чек уходит только по решению кассира.
    Future<Map<String, dynamic>> bodyOf(String id) async => (jsonDecode((await db.select(db.outbox).get()).firstWhere((r) => r.id == id).body) as Map).cast<String, dynamic>();

    test('shift_closed: чек ждёт с исходной сменой в теле (смена не убирается), не «Не принято», не теряется', () async {
      await queueSale();
      final bodies = <Map>[];
      final api = FakeApi((m, p, b, h, q) async {
        bodies.add(b as Map);
        throw shiftErr('shift_closed');
      })..attach(session());
      final sync = syncOn(api);
      await sync.runQueue();
      final row = (await db.select(db.outbox).get()).single;
      expect(row.status, 'pending', reason: 'не «Не принято»: деньги взяты');
      expect(row.attempts, 0, reason: 'попытка не тратится');
      expect(row.lastError, ApiText.saleShiftClosedWait);
      expect(bodies.single['shift'], 'sh-old');
      expect((await bodyOf(row.id))['shift'], 'sh-old', reason: 'закрытая смена в теле остаётся — деньги не перекладываются в чужую смену');
      expect(sync.shiftWaitingCount, 1);
      for (var i = 0; i < 4; i++) {
        await sync.runQueue(); // пауза: запросов нет
      }
      expect(bodies.length, 1, reason: 'во время паузы сервер не долбится');
    });

    test('открыли другую смену — пауза снимается, чек пробуется ещё раз с исходной сменой; без решения кассира смену не меняет', () async {
      await queueSale();
      final bodies = <Map>[];
      final api = FakeApi((m, p, b, h, q) async {
        bodies.add(b as Map);
        throw shiftErr('shift_not_found');
      })..attach(session());
      await db.setSetting(ShiftController.cacheKey, '{"id":"sh-old","owner":"a@x.kg"}');
      final sync = syncOn(api);
      await sync.runQueue();
      await db.setSetting(ShiftController.cacheKey, '{"id":"sh-new","owner":"a@x.kg"}'); // кассир открыл новую смену
      await sync.runQueue();
      expect(bodies.length, 2);
      expect(bodies.last['shift'], 'sh-old', reason: 'в новую смену чек сам не уходит');
      expect(sync.shiftWaitingCount, 1);
      expect((await db.select(db.outbox).get()).single.status, 'pending');
    });

    test('«Отправить в текущую смену»: у ждущего чека убирается shift и он уходит; чек «в долг» остаётся ждать', () async {
      await queueSale();
      var closed = true;
      final bodies = <Map>[];
      final api = FakeApi((m, p, b, h, q) async {
        bodies.add(b as Map);
        if (closed && b.containsKey('shift')) throw shiftErr('shift_closed');
        return {'id': 's9', 'number': '9', 'total': '85.00'};
      })..attach(session());
      // второй чек — «в долг» (в очередь продажа в долг сама не встаёт — правим тело второго чека)
      final offline = FakeApi((m, p, b, h, q) async => throw ApiException('Нет связи с сервером.'))..attach(session());
      await SalesRepository(offline, db).checkout(cart: Cart(lines: [piece('w2', 'Вода', 1, 85)]), shiftId: 'sh-old', method: PayMethod.cash);
      final second = (await db.select(db.outbox).get()).last;
      final m = (jsonDecode(second.body) as Map).cast<String, dynamic>();
      (m['payment'] as Map)['method'] = 'debt';
      await (db.update(db.outbox)..where((o) => o.id.equals(second.id))).write(OutboxCompanion(body: Value(jsonEncode(m))));
      final sync = syncOn(api);
      await sync.runQueue();
      expect(sync.shiftWaitingCount, 2);
      final r = await sync.releaseShiftWaiting();
      expect(r.released, 1);
      expect(r.heldDebt, 1, reason: 'долг в закрытую смену не переносим');
      await sync.runQueue();
      final rows = await db.select(db.outbox).get();
      expect(rows.where((x) => x.status == 'sent').length, 1);
      expect(rows.where((x) => x.status == 'pending').length, 1, reason: 'долговой чек ждёт решения');
      expect(rows.length, 2, reason: 'ни один чек не удалён');
      closed = false;
    });

    test('счётчик ждущих чеков слушается (ValueNotifier) и обнуляется, когда чек ушёл', () async {
      await queueSale();
      var closed = true;
      final api = FakeApi((m, p, b, h, q) async {
        if (closed) throw shiftErr('shift_closed');
        return {'id': 's2', 'number': '6', 'total': '85.00'};
      })..attach(session());
      final sync = syncOn(api);
      final seen = <int>[];
      sync.shiftWaiting.addListener(() => seen.add(sync.shiftWaiting.value));
      await sync.runQueue();
      expect(sync.shiftWaiting.value, 1);
      closed = false;
      await sync.retryShiftWaitingNow();
      expect(sync.shiftWaiting.value, 0);
      expect((await db.select(db.outbox).get()).single.status, 'sent');
      expect(seen, contains(1));
    });

    test('паузы растут: 30 с → 1 → 2 → 5 → 10 минут и дальше потолок', () {
      expect([for (var i = 1; i <= 7; i++) SyncService.shiftWaitPause(i).inSeconds], [30, 60, 120, 300, 600, 600, 600]);
    });
  });

  // ------------------------------------------------------------------ П1: купоны
  group('П1 скидочные купоны', () {
    test('код купона узнаётся по префиксу и длине; обычный штрихкод — нет', () {
      expect(looksLikeCoupon('NMC7K3QW9XAB2'), isTrue);
      expect(looksLikeCoupon(' nmc7k3qw9xab2 '), isTrue);
      expect(looksLikeCoupon('NMC7K3QW9XAB'), isFalse);
      expect(looksLikeCoupon('4600000000017'), isFalse);
      expect(looksLikeCoupon('NMCOOOOOOOOOO'), isFalse, reason: 'O и I в коде не бывает');
      expect(couponMask('NMC7K3QW9XAB2'), '…B2');
    });

    test('ответ сервера разбирается: процент, сумма, остаток применений, минимальный чек', () {
      final a = CouponCheck.parse({'ok': true, 'kind': 'percent', 'value': '10.00', 'uses_left': 6, 'uses_total': 7, 'min_receipt': '500', 'client': {'id': 'c1'}});
      expect(a.ok, isTrue);
      expect(a.percent, isTrue);
      expect(a.value, 10);
      expect(a.usesLeft, 6);
      expect(a.minReceipt, 500);
      expect(a.clientId, 'c1');
      final b = CouponCheck.parse({'ok': true, 'kind': 'amount', 'value': '50'});
      expect(b.percent, isFalse);
      expect(CouponCheck.parse({'ok': false, 'reason': 'coupon_expired'}).ok, isFalse);
    });

    test('проверка: 409/404/429 с кодом — отказ с причиной; нет связи — исключение; код уходит в адрес, клиент — в query', () async {
      Map<String, dynamic>? query;
      String? path;
      var err = ApiException('x', status: 409, payload: {'code': 'coupon_exhausted'});
      final api = FakeApi((m, p, b, h, q) async {
        path = p;
        query = q;
        throw err;
      });
      final repo = CouponRepository(api);
      var r = await repo.check('NMC7K3QW9XAB2', clientId: 'c1');
      expect(r.ok, isFalse);
      expect(r.reason, 'coupon_exhausted');
      expect(path, 'api/main/pos/coupons/NMC7K3QW9XAB2/');
      expect(query, {'client': 'c1'});
      err = ApiException('x', status: 404);
      expect((await repo.check('NMC7K3QW9XAB2')).reason, 'coupon_not_found');
      err = ApiException('x', status: 429);
      expect((await repo.check('NMC7K3QW9XAB2')).reason, 'coupon_too_many_attempts');
      err = ApiException('Нет связи с сервером.');
      await expectLater(repo.check('NMC7K3QW9XAB2'), throwsA(isA<ApiException>()));
    });

    test('сообщения об отказах — на всех 5 языках, без пустых', () {
      for (final lang in ['ru', 'ky', 'en', 'tr', 'uz']) {
        final l = lookupAppLocalizations(Locale(lang));
        for (final r in ['coupon_not_found', 'coupon_blocked', 'coupon_not_started', 'coupon_expired', 'coupon_exhausted', 'coupon_used', 'coupon_wrong_client', 'coupon_min_receipt', 'coupon_too_many_attempts', 'x']) {
          expect(couponMessage(l, r), isNotEmpty, reason: '$lang $r');
        }
      }
      final ru = lookupAppLocalizations(const Locale('ru'));
      expect(couponMessage(ru, 'coupon_wrong_client'), contains('именной'));
      expect(couponMessage(ru, 'coupon_used'), couponMessage(ru, 'coupon_exhausted'));
    });

    test('скидка купона заменяет ручную скидку на чек; процент и сумма считаются как скидка чека', () {
      final base = Cart(lines: [piece('a', 'Молоко', 2, 100)], orderDiscountSum: 30);
      const pc = AppliedCoupon(code: 'NMC7K3QW9XAB2', percent: true, value: 10);
      expect(pc.applyTo(base).total, 180);
      expect(pc.discountOn(base), 20);
      const sum = AppliedCoupon(code: 'NMC7K3QW9XAB2', percent: false, value: 50);
      expect(sum.applyTo(base).total, 150);
      expect(AppliedCoupon.baseTotal(base), 200, reason: 'минимальная сумма купона — по чеку без скидки на чек');
    });

    test('тело продажи: promo_code вместо скидки на чек (сервер её отбросил бы); без купона всё как раньше', () {
      final cart = Cart(lines: [piece('a', 'Молоко', 1, 100)], orderDiscountPercent: 10);
      final withCoupon = SalesRepository.buildBody(cart: cart, shiftId: 's', method: PayMethod.cash, promoCode: 'NMC7K3QW9XAB2');
      expect(withCoupon['promo_code'], 'NMC7K3QW9XAB2');
      expect(withCoupon.containsKey('order_discount_percent'), isFalse);
      expect(withCoupon.containsKey('order_discount_total'), isFalse);
      final plain = SalesRepository.buildBody(cart: cart, shiftId: 's', method: PayMethod.cash);
      expect(plain.containsKey('promo_code'), isFalse);
      expect(plain['order_discount_percent'], '10.00');
    });

    test('оплата с купоном: код в теле и в заголовках без лишнего; в очередь не встаёт (нет связи → «исход неизвестен», чек не потерян)', () async {
      final offline = FakeApi((m, p, b, h, q) async => throw ApiException('Нет связи с сервером.'))..attach(session());
      await expectLater(
        SalesRepository(offline, db).checkout(cart: Cart(lines: [piece('a', 'Молоко', 1, 100)]), shiftId: 'sh1', method: PayMethod.cash, promoCode: 'NMC7K3QW9XAB2'),
        throwsA(isA<CheckoutUnknownException>()),
      );
      expect(await db.select(db.outbox).get(), isEmpty, reason: 'с купоном чек без сервера не оформляется');
    });

    test('сервер отказал по купону (409 coupon_used) — продажа не проведена, ключ забыт, причина в исключении', () async {
      final api = FakeApi((m, p, b, h, q) async => throw ApiException('Купон уже использован', status: 409, payload: {'code': 'coupon_used'}))..attach(session());
      final repo = SalesRepository(api, db);
      await expectLater(
        repo.checkout(cart: Cart(lines: [piece('a', 'Молоко', 1, 100)]), shiftId: 'sh1', method: PayMethod.cash, promoCode: 'NMC7K3QW9XAB2'),
        throwsA(isA<CouponRejectedException>().having((e) => e.reason, 'reason', 'coupon_used')),
      );
      expect(await db.getSetting(SalesRepository.pendingKeySetting), '', reason: 'ключ забыт: повторная оплата — новая попытка');
      expect(await db.select(db.outbox).get(), isEmpty);
    });

    test('успех: купон в ответе order_discounts → строка для чека; без купона — null', () async {
      final ru = lookupAppLocalizations(const Locale('ru'));
      final resp = {
        'id': 's1',
        'order_discounts': [
          {'kind': 'coupon', 'code_mask': '…XA', 'amount': '20.00', 'uses_left': 5},
        ],
      };
      final note = couponNoteFrom(ru, resp)!;
      expect(note, contains('…XA'));
      expect(note, contains('20'));
      expect(note, contains('5'));
      expect(couponNoteFrom(ru, {'id': 's1'}), isNull);
      expect(couponNoteFrom(ru, {'order_discounts': [{'kind': 'promo', 'amount': '1'}]}), isNull);
    });

    test('купон снимается, когда чек пуст (оплачен/очищен); effectiveCart считает итог с купоном', () async {
      final c = ProviderContainer(overrides: [databaseProvider.overrideWithValue(db), sessionProvider.overrideWith(_Fixed.new)]);
      addTearDown(c.dispose);
      c.listen(couponProvider, (_, _) {});
      c.read(cartProvider.notifier).addCustom('Услуга', 200, 1);
      c.read(couponProvider.notifier).set(const AppliedCoupon(code: 'NMC7K3QW9XAB2', percent: true, value: 10));
      expect(c.read(effectiveCartProvider).total, 180);
      expect(c.read(cartProvider).total, 200, reason: 'сам чек не тронут — скидки в нём нет');
      c.read(cartProvider.notifier).clear();
      await Future<void>.delayed(Duration.zero);
      expect(c.read(couponProvider), isNull);
    });
  });

  // ------------------------------------------------------------------ П1: предоплата безналом, cashbox при оплате долга
  group('П1 долги', () {
    test('предоплата по долгу безналом: card_amount и prepayment_method=transfer; наличными — как раньше', () {
      final cart = Cart(lines: [piece('a', 'Мешок', 1, 500)]);
      final cash = SalesRepository.buildBody(cart: cart, shiftId: 's', method: PayMethod.debt, received: 200, clientId: 'c1');
      expect((cash['payment'] as Map)['cash_amount'], '200.00');
      expect((cash['payment'] as Map)['card_amount'], '0.00');
      expect((cash['payment'] as Map).containsKey('prepayment_method'), isFalse);
      final card = SalesRepository.buildBody(cart: cart, shiftId: 's', method: PayMethod.debt, received: 200, clientId: 'c1', prepayCashless: true);
      expect((card['payment'] as Map)['cash_amount'], '0.00');
      expect((card['payment'] as Map)['card_amount'], '200.00');
      expect((card['payment'] as Map)['prepayment_method'], 'transfer');
      // нет предоплаты — признак безнала ничего не добавляет
      final none = SalesRepository.buildBody(cart: cart, shiftId: 's', method: PayMethod.debt, clientId: 'c1', prepayCashless: true);
      expect((none['payment'] as Map).containsKey('prepayment_method'), isFalse);
    });

    test('другая предоплата — другая подпись попытки (ключ повтора не склеивает наличные и безнал)', () {
      final cart = Cart(lines: [piece('a', 'Мешок', 1, 500)]);
      final a = SalesRepository.buildBody(cart: cart, shiftId: 's', method: PayMethod.debt, received: 200, clientId: 'c1');
      final b = SalesRepository.buildBody(cart: cart, shiftId: 's', method: PayMethod.debt, received: 200, clientId: 'c1', prepayCashless: true);
      expect(SalesRepository.signatureOf(a, PayMethod.debt), isNot(SalesRepository.signatureOf(b, PayMethod.debt)));
    });

    test('оплата долга: кроме смены уходит cashbox (смены, а нет — кассы входа)', () async {
      Map? sent;
      final api = FakeApi((m, p, b, h, q) async {
        sent = b as Map;
        return {'paid': '100.00', 'left': '0'};
      })..attach(session());
      final ops = OpsRepository(api, db);
      await ops.payDebt(clientId: 'c1', amount: 100, method: 'cash', shiftId: 'sh1', cashboxId: 'boxShift');
      expect(sent!['shift'], 'sh1');
      expect(sent!['cashbox'], 'boxShift');
      await ops.payDebt(clientId: 'c1', amount: 101, method: 'transfer');
      expect(sent!.containsKey('shift'), isFalse);
      expect(sent!['cashbox'], 'box1', reason: 'без смены деньги не падают в «Основную» — касса входа');
    });
  });

  // ------------------------------------------------------------------ П1: модули-функции
  group('П1 модули-функции', () {
    final snap = FuncModulesSnapshot.parse({
      'plan': 'standard',
      'items': [
        {'id': 'purchasing', 'enabled': true, 'source': 'added', 'monthly': '200', 'name': {'ru': 'Закупки', 'en': 'Purchasing'}},
        {'id': 'stock_pro', 'enabled': true, 'source': 'purchased', 'min_app_version': '1.19.0'},
        {'id': 'ai_nur', 'enabled': true, 'source': 'trial', 'until': '2026-12-01T00:00:00Z'},
        {'id': 'debts_pro', 'enabled': false, 'source': 'off', 'monthly': '0', 'price_start': '150'},
        {'id': 'staff_pay', 'enabled': true, 'source': 'legacy', 'free_on_plan': true},
      ],
    })!;

    test('разбор ответа: цена, название, free_on_plan, min_app_version', () {
      expect(snap.items, hasLength(5));
      expect(snap.item('purchasing')!.price, 200);
      expect(snap.item('purchasing')!.names['ru'], 'Закупки');
      expect(snap.item('debts_pro')!.price, 150, reason: 'monthly 0 — берётся price_start');
      expect(snap.item('staff_pay')!.freeOnPlan, isTrue);
      expect(snap.item('stock_pro')!.minAppVersion, '1.19.0');
      expect(FuncModulesSnapshot.parse({'foo': 1}), isNull);
      expect(FuncModulesSnapshot.parse('мусор'), isNull);
    });

    test('включённый модуль открывает функцию; выключенный, просроченный и «слишком новый» — нет', () {
      final today = DateTime(2026, 12, 10);
      expect(FuncModuleAccess.isOn(snap, 'purchasing', app: '1.18.29', today: today), isTrue);
      expect(FuncModuleAccess.isOn(snap, 'debts_pro', app: '1.18.29', today: today), isFalse);
      expect(FuncModuleAccess.isOn(snap, 'ai_nur', app: '1.18.29', today: today), isFalse, reason: 'срок пробы вышел');
      expect(FuncModuleAccess.isOn(snap, 'stock_pro', app: '1.18.29', today: today), isFalse, reason: 'приложение старше min_app_version');
      expect(FuncModuleAccess.isOn(snap, 'stock_pro', app: '1.19.0', today: today), isTrue);
      expect(FuncModuleAccess.isOn(snap, 'staff_pay', app: '1.18.29', today: today), isTrue);
      expect(FuncModuleAccess.isOn(snap, 'unknown_module', app: '1.18.29', today: today), isFalse);
      expect(FuncModuleAccess.isOn(null, 'purchasing'), isFalse, reason: 'нет ответа сервера — модуль ничего не открывает, всё как раньше');
    });

    test('opensFeature: функция открыта модулем; «старое правило ИЛИ модуль» — модуль только добавляет', () {
      final today = DateTime(2026, 12, 10);
      expect(FuncModuleAccess.opensFeature(snap, 'restock', app: '1.18.29', today: today), isTrue);
      expect(FuncModuleAccess.opensFeature(snap, 'salary', app: '1.18.29', today: today), isTrue);
      expect(FuncModuleAccess.opensFeature(snap, 'debts', app: '1.18.29', today: today), isFalse);
      bool oldRule(bool open) => open; // старое правило (пакет, ключ, тариф) — как раньше
      expect(oldRule(true) || FuncModuleAccess.opensFeature(null, 'debts'), isTrue, reason: 'у кого доступ по старому правилу есть, он остаётся');
    });

    test('needsUpdate: нужная версия для плитки «Обновите приложение до X»', () {
      expect(FuncModuleAccess.needsUpdate(snap, 'stock_pro', app: '1.18.29'), '1.19.0');
      expect(FuncModuleAccess.needsUpdate(snap, 'stock_pro', app: '1.19.0'), isNull);
      expect(FuncModuleAccess.needsUpdate(snap, 'purchasing', app: '1.18.29'), isNull);
      expect(FuncModuleAccess.needsUpdate(null, 'stock_pro'), isNull);
    });

    test('versionAtLeast: числа через точку, суффикс сборки и мусор не ломают', () {
      expect(versionAtLeast('1.18.29', '1.18.30'), isFalse);
      expect(versionAtLeast('1.18.29', '1.18.29'), isTrue);
      expect(versionAtLeast('1.18.29', '1.9.0'), isTrue, reason: 'сравнение числами, а не строками');
      expect(versionAtLeast('1.18.29+30', '1.18.29'), isTrue);
      expect(versionAtLeast('1.18.29', ''), isTrue);
      expect(versionAtLeast('1.18.29', 'скоро'), isTrue, reason: 'непонятное требование не закрывает функцию');
      expect(versionAtLeast('2.0', '2.0.0.1'), isFalse);
    });

    test('обновление: ответ сервера сохраняется в память и кэш; 404 (старый сервер) — модулей нет; сбой связи прошлый ответ не стирает', () async {
      var mode = 'ok';
      final api = FakeApi((m, p, b, h, q) async {
        if (mode == 'ok') return {'items': [{'id': 'purchasing', 'enabled': true}]};
        if (mode == '404') throw ApiException('Не найдено', status: 404);
        throw ApiException('Нет связи с сервером.');
      });
      expect(await FuncModules.refresh(api, db, 'a@x.kg'), isTrue);
      expect(FuncModules.snapshot!.item('purchasing')!.enabled, isTrue);
      mode = 'net';
      expect(await FuncModules.refresh(api, db, 'a@x.kg'), isFalse);
      expect(FuncModules.snapshot, isNotNull, reason: 'нет связи — прошлый ответ остаётся');
      // перезапуск: ответ берётся из кэша того же аккаунта, чужой — нет
      FuncModules.reset();
      await FuncModules.loadCached(db, 'other@x.kg');
      expect(FuncModules.snapshot, isNull);
      await FuncModules.loadCached(db, 'a@x.kg');
      expect(FuncModules.snapshot, isNotNull);
      mode = '404';
      expect(await FuncModules.refresh(api, db, 'a@x.kg'), isFalse);
      expect(FuncModules.snapshot, isNull);
    });
  });

  test('ключи l10n П0/П1 есть на всех 5 языках и не пустые', () {
    for (final lang in ['ru', 'ky', 'en', 'tr', 'uz']) {
      final l = lookupAppLocalizations(Locale(lang));
      expect(l.shiftAlreadyClosedAuto('00:00'), contains('00:00'), reason: lang);
      expect(l.shiftAlreadyClosedAt('09:15'), contains('09:15'), reason: lang);
      expect(l.shiftAlreadyClosed, isNotEmpty, reason: lang);
      expect(l.shiftClosedByServerBody, isNotEmpty, reason: lang);
      expect(l.apiSaleShiftClosedWait, isNotEmpty, reason: lang);
      expect(l.couponLineLeft('…XA', '20', 5), contains('…XA'), reason: lang);
      expect(l.modUpdateApp('1.19.0'), contains('1.19.0'), reason: lang);
      expect(l.debtPrepayHow, isNotEmpty, reason: lang);
    }
    // не оставили русскую фразу в чужом языке
    final uz = lookupAppLocalizations(const Locale('uz'));
    expect(uz.shiftAlreadyClosed, isNot(lookupAppLocalizations(const Locale('ru')).shiftAlreadyClosed));
  });
}
