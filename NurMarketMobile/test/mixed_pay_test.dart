// 2026-12-13 (пакет Б, режим кассы): «Смешанная» оплата — наличные + безнал в одном чеке, как на кассе ПК
// (QuickCheckoutBody: payment { method: mixed, received = cash_amount = наличная часть, card_amount = итог − наличные }).
// 10 эталонных чеков: суммы, округление, весовые строки, скидки, долг с предоплатой, очередь без связи, повтор, печать строки оплаты.
// Сервер не трогается — запросы идут в фейк.
import 'dart:convert';
import 'dart:io';

import 'package:drift/native.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:nurmarket/core/api/api_client.dart';
import 'package:nurmarket/core/api/session_store.dart';
import 'package:nurmarket/core/db/database.dart';
import 'package:nurmarket/core/print/escpos.dart';
import 'package:nurmarket/core/sync/outbox_meta.dart';
import 'package:nurmarket/core/sync/sync_service.dart';
import 'package:nurmarket/core/util/audit.dart';
import 'package:nurmarket/core/util/ui.dart';
import 'package:nurmarket/features/payment/sales_repository.dart';
import 'package:nurmarket/features/receipt/receipt.dart';
import 'package:nurmarket/features/sale/cart.dart';
import 'package:nurmarket/features/sale/catalog_repository.dart';
import 'package:nurmarket/features/stock/stock_repository.dart';

typedef _Handler = Future<dynamic> Function(String method, String path, Object? body, Map<String, String>? headers);

class _Api extends ApiClient {
  _Api(this.handler) : super(SessionStore());
  final _Handler handler;
  @override
  Future<dynamic> get(String path, {Map<String, dynamic>? query, Duration? timeout}) => handler('GET', path, null, null);
  @override
  Future<dynamic> post(String path, {Object? body, Map<String, String>? headers, Duration? timeout}) => handler('POST', path, body, headers);
}

/// Сервер продаж с идемпотентностью: один ключ — одна продажа.
class _Server {
  final sales = <String, Map<String, dynamic>>{};
  final bodies = <Map<String, dynamic>>[];
  final keys = <String>[];
  bool offline = false;
  int loseReplies = 0;

  Future<dynamic> handle(String m, String p, Object? b, Map<String, String>? h) async {
    if (offline) throw ApiException('Нет связи с сервером.');
    if (m == 'POST' && p == 'api/main/pos/checkout/') {
      final key = h!['Idempotency-Key']!;
      bodies.add((b as Map).cast<String, dynamic>());
      keys.add(key);
      final sale = sales.putIfAbsent(key, () => {'id': 's${sales.length + 1}', 'number': '${sales.length + 1}', 'total': '0'});
      if (loseReplies > 0) {
        loseReplies--;
        throw ApiException('Сервер не ответил вовремя.');
      }
      return sale;
    }
    throw ApiException('не ожидали $m $p', status: 404);
  }
}

Cart _cart(double price, {double qty = 1, double discount = 0, double orderSum = 0, double orderPercent = 0}) => Cart(
  lines: [CartLine(productId: 'p1', name: 'Вода', price: price, qty: qty, discount: discount)],
  orderDiscountSum: orderSum,
  orderDiscountPercent: orderPercent,
);

Map<String, dynamic> _pay(Cart cart, double? cash) =>
    (SalesRepository.buildBody(cart: cart, shiftId: 'sh1', method: PayMethod.mixed, received: cash)['payment'] as Map).cast<String, dynamic>();

void main() {
  late AppDatabase db;
  setUpAll(() => Audit.testDirectory = Directory.systemTemp.createTempSync('nm_mixed_'));
  setUp(() => db = AppDatabase(NativeDatabase.memory()));
  tearDown(() async {
    ServerRounding.reset();
    await db.close();
  });

  group('MixedSplit: целые тыйыны', () {
    test('безнал = итог − наличные; сумма частей ровно итог', () {
      final s = MixedSplit.fromCash(1000.5, 400.1);
      expect(s.cashCents, 40010);
      expect(s.cardCents, 60040);
      expect(s.cashCents + s.cardCents, s.totalCents);
      expect(s.cashText, '400.10');
      expect(s.cardText, '600.40');
      expect(s.valid, isTrue);
    });

    test('ввод безнала: наличные = итог − безнал', () {
      final s = MixedSplit.fromCard(1000.5, 400.1);
      expect(s.cardText, '400.10');
      expect(s.cashText, '600.40');
    });

    test('недопустимые разбивки: нулевая часть, часть больше итога, отрицательное, итог меньше двух тыйынов', () {
      expect(MixedSplit.fromCash(100, 0).valid, isFalse, reason: 'нет наличной части — это обычный безнал');
      expect(MixedSplit.fromCash(100, 100).valid, isFalse, reason: 'нет безналичной части — это обычные наличные');
      expect(MixedSplit.fromCash(100, 150).valid, isFalse);
      expect(MixedSplit.fromCash(100, -5).valid, isFalse);
      expect(MixedSplit.fromCash(0.01, 0.01).valid, isFalse);
      expect(MixedSplit.fromCash(0, 0).valid, isFalse);
      expect(MixedSplit.fromCash(100, 0.01).valid, isTrue);
      expect(MixedSplit.fromCash(100, 99.99).valid, isTrue);
    });

    test('граница HALF_UP: 0,005 и 1,005 — как округляет сервер, без ошибки double', () {
      expect(MixedSplit.centsOf(1.005), 101);
      expect(MixedSplit.centsOf(0.005), 1);
      expect(MixedSplit.centsOf(2.675), 268);
      expect(MixedSplit.centsOf(double.nan), 0);
    });

    test('поля ввода: целое без копеек, дробное с двумя знаками', () {
      expect(MixedSplit.fieldOf(33000), '330');
      expect(MixedSplit.fieldOf(33005), '330.05');
      expect(MixedSplit.textOf(5), '0.05');
    });
  });

  group('10 эталонных чеков: тело pos/checkout (как QuickCheckoutBody кассы ПК)', () {
    test('1. простой: 2 × 100, наличными 50 → безнал 150', () {
      final p = _pay(_cart(100, qty: 2), 50);
      expect(p, {'method': 'mixed', 'received': '50.00', 'cash_amount': '50.00', 'card_amount': '150.00'});
      // порядок полей как у кассы ПК: method, received, cash_amount, card_amount
      expect(p.keys.toList(), ['method', 'received', 'cash_amount', 'card_amount']);
    });

    test('2. весовая строка 0,343 кг × 66 = 22,638 → итог вниз 22,63: нал 10 → безнал 12,63', () {
      final cart = Cart(lines: [CartLine(productId: 'w', name: 'Сыр', price: 66, qty: 0.343, isWeight: true, unit: 'кг')]);
      expect(cart.total, 22.63);
      expect(_pay(cart, 10), {'method': 'mixed', 'received': '10.00', 'cash_amount': '10.00', 'card_amount': '12.63'});
    });

    test('3. две весовые строки и штучная: весовые 4,86 + 22,638 = 27,498 → вниз 27,49; итог 127,49; нал 27,49 → безнал 100,00', () {
      final cart = Cart(
        lines: [
          CartLine(productId: 'w1', name: 'Сыр', price: 60, qty: 0.081, isWeight: true, unit: 'кг'), // 4,86
          CartLine(productId: 'w2', name: 'Колбаса', price: 66, qty: 0.343, isWeight: true, unit: 'кг'), // 22,638
          CartLine(productId: 'p1', name: 'Хлеб', price: 100),
        ],
      );
      expect(cart.total, 127.49);
      expect(_pay(cart, 27.49), {'method': 'mixed', 'received': '27.49', 'cash_amount': '27.49', 'card_amount': '100.00'});
    });

    test('4. скидка на чек процентом 10 %: 300 → 270; нал 100 → безнал 170; скидка в теле не теряется', () {
      final cart = _cart(100, qty: 3, orderPercent: 10);
      expect(cart.total, 270);
      final body = SalesRepository.buildBody(cart: cart, shiftId: 'sh1', method: PayMethod.mixed, received: 100);
      expect(body['order_discount_percent'], '10.00');
      expect(body['payment'], {'method': 'mixed', 'received': '100.00', 'cash_amount': '100.00', 'card_amount': '170.00'});
    });

    test('5. скидка строки 20 и скидка на чек суммой 30: 300 − 20 − 30 = 250; граничные части 0,01 / 249,99', () {
      final cart = _cart(100, qty: 3, discount: 20, orderSum: 30);
      expect(cart.total, 250);
      expect(_pay(cart, 0.01)['card_amount'], '249.99');
      expect(_pay(cart, 249.99)['card_amount'], '0.01');
      expect(_pay(cart, 250)['card_amount'], '0.00', reason: 'тело не строится «красиво» — экран и репозиторий такую разбивку не пропускают');
      expect(MixedSplit.fromCash(cart.total, 250).valid, isFalse);
    });

    test('6. копейки: 3 × 11,11 = 33,33; нал 11,11 → безнал 22,22 (сумма частей ровно итог)', () {
      final cart = _cart(11.11, qty: 3);
      expect(cart.total, 33.33);
      final p = _pay(cart, 11.11);
      expect(p['cash_amount'], '11.11');
      expect(p['card_amount'], '22.22');
    });

    test('7. «получено» не входит в сдачу: у смешанной received = наличная часть, сдачи нет (как на ПК)', () {
      final cart = _cart(430);
      final p = _pay(cart, 100);
      expect(p['received'], p['cash_amount']);
      expect(double.parse(p['cash_amount'] as String) + double.parse(p['card_amount'] as String), 430);
    });

    test('8. долг с предоплатой по-прежнему не затронут: наличная и безналичная предоплата', () {
      final cart = _cart(430);
      final cash = SalesRepository.buildBody(cart: cart, shiftId: 'sh1', method: PayMethod.debt, received: 100, clientId: 'c1')['payment'] as Map;
      expect(cash, {'method': 'debt', 'received': '100.00', 'cash_amount': '100.00', 'card_amount': '0.00'});
      final card = SalesRepository.buildBody(cart: cart, shiftId: 'sh1', method: PayMethod.debt, received: 100, clientId: 'c1', prepayCashless: true)['payment'] as Map;
      expect(card, {'method': 'debt', 'received': '100.00', 'cash_amount': '0.00', 'card_amount': '100.00', 'prepayment_method': 'transfer'});
      // обычные способы без разбивки
      expect(SalesRepository.buildBody(cart: cart, shiftId: 'sh1', method: PayMethod.cash, received: 500)['payment'], {'method': 'cash', 'received': '500.00'});
      expect(SalesRepository.buildBody(cart: cart, shiftId: 'sh1', method: PayMethod.card)['payment'], {'method': 'transfer'});
    });

    test('9. подпись попытки: другая разбивка — другая попытка (новый ключ), та же разбивка — тот же ключ', () {
      final cart = _cart(430);
      String sig(double cash) => SalesRepository.signatureOf(SalesRepository.buildBody(cart: cart, shiftId: 'sh1', method: PayMethod.mixed, received: cash), PayMethod.mixed);
      expect(sig(100), sig(100));
      expect(sig(100), isNot(sig(120)));
      expect(jsonDecode(sig(100))['payment']['card_amount'], '330.00');
    });
  });

  group('10. очередь без связи и повтор', () {
    SalesRepository repoOf(_Server server) => SalesRepository(_Api(server.handle)..attach(Session(email: 'a@x.kg', access: 'a', refresh: 'r', userId: 'u1', cashboxId: 'box1', cashboxName: 'Касса')), db);

    SyncService syncOf(SalesRepository repo) {
      final api = repo.api;
      return SyncService(db: db, sales: repo, stock: StockRepository(api, db), catalog: CatalogRepository(api, db), owner: () => 'a@x.kg');
    }

    test('без связи чек встаёт в очередь с обеими частями; досылка уходит тем же телом и ключом', () async {
      final server = _Server()..offline = true;
      final repo = repoOf(server);
      final r = await repo.checkout(cart: _cart(430), shiftId: 'sh1', method: PayMethod.mixed, received: 100);
      expect(r.queued, isTrue);
      final rows = await db.pending();
      expect(rows.length, 1);
      expect(rows.single.paymentMethod, 'mixed');
      final queued = (jsonDecode(rows.single.body) as Map)['payment'] as Map;
      expect(queued, {'method': 'mixed', 'received': '100.00', 'cash_amount': '100.00', 'card_amount': '330.00'});

      server.offline = false;
      await syncOf(repo).runOnce();
      expect(server.sales.length, 1);
      expect(server.keys.single, rows.single.id);
      final sent = (server.bodies.single['payment'] as Map);
      expect(sent, queued, reason: 'досылка не меняет части');
      expect(server.bodies.single.containsKey(OutboxMeta.key), isFalse);
      expect(await db.pending(), isEmpty);
    });

    test('ответ потерян: чек в очереди, досылка тем же ключом — одна продажа, части те же', () async {
      final server = _Server()..loseReplies = 1;
      final repo = repoOf(server);
      final r = await repo.checkout(cart: _cart(430), shiftId: 'sh1', method: PayMethod.mixed, received: 130.5);
      expect(r.queued, isTrue);
      await syncOf(repo).runOnce();
      expect(server.sales.length, 1, reason: 'повтор тем же ключом сервер второй раз не проводит');
      expect(server.bodies.length, 2);
      expect((server.bodies.first['payment'] as Map), (server.bodies.last['payment'] as Map));
      expect((server.bodies.last['payment'] as Map)['cash_amount'], '130.50');
      expect((server.bodies.last['payment'] as Map)['card_amount'], '299.50');
    });

    test('онлайн: одно обращение к серверу, тело со всеми четырьмя полями оплаты', () async {
      final server = _Server();
      final repo = repoOf(server);
      final r = await repo.checkout(cart: _cart(430), shiftId: 'sh1', method: PayMethod.mixed, received: 100);
      expect(r.queued, isFalse);
      expect(server.bodies.length, 1);
      expect(server.bodies.single['payment'], {'method': 'mixed', 'received': '100.00', 'cash_amount': '100.00', 'card_amount': '330.00'});
    });

    test('страховка: смешанная с нулевой или лишней наличной частью не уходит и не заводит ключ', () async {
      final server = _Server();
      final repo = repoOf(server);
      for (final cash in [null, 0.0, 430.0, 500.0]) {
        await expectLater(repo.checkout(cart: _cart(430), shiftId: 'sh1', method: PayMethod.mixed, received: cash), throwsStateError);
      }
      expect(server.bodies, isEmpty);
      expect(await db.getSetting(SalesRepository.pendingKeySetting) ?? '', isEmpty);
      expect(await db.pending(), isEmpty);
    });
  });

  group('печать строки оплаты', () {
    Receipt mixedReceipt() => Receipt.fromCart(
      session: null,
      cart: _cart(100, qty: 4),
      number: '1744',
      payment: 'mixed',
      received: 150.5,
      cashAmount: 150.5,
      cardAmount: 249.5,
      serverTotal: 400,
    );

    test('строки оплаты: «Оплата: Смешанная», «Наличными», «Безналичными»; сдачи нет', () {
      final r = mixedReceipt();
      expect(r.paymentLines, [('Оплата', 'Смешанная'), ('Наличными', money(150.5)), ('Безналичными', money(249.5))]);
      expect(r.change, 0);
      final text = r.toText();
      expect(text, contains('Оплата: Смешанная'));
      expect(text, contains('Наличными: ${money(150.5)}'));
      expect(text, contains('Безналичными: ${money(249.5)}'));
      expect(text, isNot(contains('Сдача')));
    });

    test('лента 58 и 80 мм: те же строки, не шире ленты; ящик открывается', () {
      for (final mm in [58, 80]) {
        final w = lineWidth(mm);
        final lines = receiptLines(mixedReceipt(), w);
        expect(lines.every((l) => l.text.length <= w), isTrue, reason: '$mm мм');
        final t = lines.map((l) => l.text).join('\n');
        expect(t, contains('Смешанная'));
        expect(t, matches(RegExp(r'Наличными\s+' + RegExp.escape(money(150.5)))));
        expect(t, matches(RegExp(r'Безналичными\s+' + RegExp.escape(money(249.5)))));
      }
      expect(receiptNeedsDrawer(mixedReceipt()), isTrue);
    });

    test('чек из «Чеков» (ответ сервера): части берутся из cash_amount / card_amount; нет частей — только «Оплата: Смешанная»', () {
      Receipt of(Map<String, dynamic> extra) => Receipt.fromSale(
        session: null,
        sale: {
          'id': 's1',
          'items': [
            {'name': 'Вода', 'qty': '2', 'price': '100.00', 'total': '200.00'},
          ],
          ...extra,
        },
        number: '12',
        total: 200,
        at: DateTime(2026, 12, 13, 10),
        payment: 'mixed',
      );
      final withParts = of({'cash_amount': '50.00', 'card_amount': '150.00'});
      expect(withParts.paymentLines, [('Оплата', 'Смешанная'), ('Наличными', money(50)), ('Безналичными', money(150))]);
      final without = of({});
      expect(without.paymentLines, [('Оплата', 'Смешанная')], reason: 'не выдаём весь чек за наличные, если частей нет');
    });

    test('другие способы печатаются как раньше', () {
      Receipt cash() => Receipt.fromCart(session: null, cart: _cart(100), number: '1', payment: 'cash', received: 150);
      expect(cash().paymentLines, [('Наличными', money(150))]);
      Receipt card() => Receipt.fromCart(session: null, cart: _cart(100), number: '1', payment: 'transfer');
      expect(card().paymentLines, [('Безналичными', money(100))]);
    });
  });
}
