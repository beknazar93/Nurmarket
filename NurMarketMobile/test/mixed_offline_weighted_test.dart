// 2026-12-20: жалоба клиента «смешанная продажа не работает в локальном режиме» (без связи). Разбор: очередь хранит обе части
// (cash_amount + card_amount), досылка уходит тем же телом и ключом (test/mixed_pay_test.dart, группа 10). Здесь — недостающие случаи:
// весовые строки и скидки без связи (ровно итог, «вниз» до 0,01), смена остаётся в теле, сумма очереди = итог чека.
import 'dart:convert';
import 'dart:io';

import 'package:drift/native.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:nurmarket/core/api/api_client.dart';
import 'package:nurmarket/core/api/session_store.dart';
import 'package:nurmarket/core/db/database.dart';
import 'package:nurmarket/core/sync/sync_service.dart';
import 'package:nurmarket/core/util/audit.dart';
import 'package:nurmarket/features/payment/sales_repository.dart';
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

class _Server {
  final sales = <String, Map<String, dynamic>>{};
  final bodies = <Map<String, dynamic>>[];
  bool offline = false;

  Future<dynamic> handle(String m, String p, Object? b, Map<String, String>? h) async {
    if (offline) throw ApiException('Нет связи с сервером.');
    if (m == 'POST' && p == 'api/main/pos/checkout/') {
      bodies.add((b as Map).cast<String, dynamic>());
      return sales.putIfAbsent(h!['Idempotency-Key']!, () => {'id': 's${sales.length + 1}', 'number': '${sales.length + 1}', 'total': '0'});
    }
    throw ApiException('не ожидали $m $p', status: 404);
  }
}

void main() {
  late AppDatabase db;
  setUpAll(() => Audit.testDirectory = Directory.systemTemp.createTempSync('nm_mixed_off_'));
  setUp(() => db = AppDatabase(NativeDatabase.memory()));
  tearDown(() async => db.close());

  SalesRepository repoOf(_Server s) => SalesRepository(_Api(s.handle)..attach(Session(email: 'a@x.kg', access: 'a', refresh: 'r', userId: 'u1', cashboxId: 'box1', cashboxName: 'Касса')), db);
  SyncService syncOf(SalesRepository repo) => SyncService(db: db, sales: repo, stock: StockRepository(repo.api, db), catalog: CatalogRepository(repo.api, db), owner: () => 'a@x.kg');

  test('без связи: две весовые строки + штучная — очередь хранит нал + безнал = итог (вниз до 0,01), досылка тем же телом', () async {
    final cart = Cart(
      lines: [
        CartLine(productId: 'w1', name: 'Сыр', price: 60, qty: 0.081, isWeight: true, unit: 'кг'), // 4,86
        CartLine(productId: 'w2', name: 'Колбаса', price: 66, qty: 0.343, isWeight: true, unit: 'кг'), // 22,638
        CartLine(productId: 'p1', name: 'Хлеб', price: 100),
      ],
    );
    expect(cart.total, 127.49);
    final server = _Server()..offline = true;
    final repo = repoOf(server);
    final r = await repo.checkout(cart: cart, shiftId: 'sh1', method: PayMethod.mixed, received: 27.49);
    expect(r.queued, isTrue);
    final row = (await db.pending()).single;
    expect(row.paymentMethod, 'mixed');
    expect(row.total, 127.49, reason: 'сумма записи очереди — итог чека');
    final body = (jsonDecode(row.body) as Map).cast<String, dynamic>();
    final pay = (body['payment'] as Map).cast<String, dynamic>();
    expect(pay, {'method': 'mixed', 'received': '27.49', 'cash_amount': '27.49', 'card_amount': '100.00'});
    expect(body['shift'], 'sh1');
    final weights = [for (final it in (body['items'] as List)) if ((it as Map)['product'].toString().startsWith('w')) it['qty']];
    expect(weights, ['0.081', '0.343'], reason: 'вес в очереди с тремя знаками');

    server.offline = false;
    await syncOf(repo).runOnce();
    expect(server.sales.length, 1);
    final sent = server.bodies.single;
    expect(sent['payment'], pay, reason: 'досылка не меняет части');
    expect(sent['sold_at'], isNotNull);
    expect(await db.pending(), isEmpty);
  });

  test('без связи: скидка на чек 10 % — части в очереди считаются от итога после скидки', () async {
    final cart = Cart(lines: [CartLine(productId: 'p1', name: 'Вода', price: 150, qty: 2)], orderDiscountPercent: 10);
    expect(cart.total, 270);
    final server = _Server()..offline = true;
    final repo = repoOf(server);
    final r = await repo.checkout(cart: cart, shiftId: 'sh1', method: PayMethod.mixed, received: 100);
    expect(r.queued, isTrue);
    final body = (jsonDecode((await db.pending()).single.body) as Map).cast<String, dynamic>();
    expect(body['payment'], {'method': 'mixed', 'received': '100.00', 'cash_amount': '100.00', 'card_amount': '170.00'});
    expect(body['order_discount_percent'], '10.00');
  });
}
