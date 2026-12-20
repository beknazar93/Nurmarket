// 2026-12-18 (аудит 18.12, волна 2): возврат без связи через очередь (kind 'return') и сверка итога с сервером перед оплатой (pos/quote).
// Всё на фейках: база в памяти, фейковый клиент; сервер NurCRM и боевая база не трогаются.
import 'dart:async';
import 'dart:convert';
import 'dart:io';

import 'package:drift/native.dart';
import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:flutter_localizations/flutter_localizations.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:nurmarket/core/api/api_client.dart';
import 'package:nurmarket/core/api/server_capabilities.dart';
import 'package:nurmarket/core/api/session_store.dart';
import 'package:nurmarket/core/db/database.dart';
import 'package:nurmarket/core/providers.dart';
import 'package:nurmarket/core/sync/outbox_meta.dart';
import 'package:nurmarket/core/sync/sync_service.dart';
import 'package:nurmarket/core/theme/theme.dart';
import 'package:nurmarket/core/util/audit.dart';
import 'package:nurmarket/features/ops/ops_repository.dart';
import 'package:nurmarket/features/ops/return_ledger.dart';
import 'package:nurmarket/features/payment/payment_screen.dart';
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

  Future<dynamic> _h(String m, String p, Object? b, Map<String, String>? h, Map<String, dynamic>? q) {
    calls.add('$m $p');
    return handler(m, p, b, h, q);
  }

  @override
  Future<dynamic> get(String path, {Map<String, dynamic>? query, Duration? timeout}) => _h('GET', path, null, null, query);
  @override
  Future<dynamic> post(String path, {Object? body, Map<String, String>? headers, Duration? timeout}) => _h('POST', path, body, headers, null);
}

Session session(String email, {List<String>? perms}) =>
    Session(email: email, access: 'a', refresh: 'r', userId: 'u1', userName: 'Айбек', cashboxId: 'box1', cashboxName: 'Касса', perms: perms);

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

/// Пока идёт оплата, на кнопке крутится индикатор — pumpAndSettle не дождётся; прокручиваем кадры вручную.
Future<void> _spin(WidgetTester t) async {
  for (var i = 0; i < 6; i++) {
    await t.pump(const Duration(milliseconds: 300));
  }
}

/// Запись в журнал асинхронна: ждём до 3 с, пока нужная строка появится.
Future<bool> _auditHas(String part) async {
  for (var i = 0; i < 60; i++) {
    if ((await Audit.read()).any((e) => e.text.contains(part))) return true;
    await Future<void>.delayed(const Duration(milliseconds: 50));
  }
  return false;
}

Future<void> _fonts() async {
  final m = FontLoader('Montserrat');
  for (final w in ['Regular', 'Medium', 'SemiBold', 'Bold', 'ExtraBold']) {
    m.addFont(rootBundle.load('assets/fonts/Montserrat-$w.ttf'));
  }
  await m.load();
}

CartLine piece(String id, String name, double qty, double price) => CartLine(productId: id, name: name, price: price, qty: qty);

/// Сервер с идемпотентностью: возврат с тем же ключом второй раз не проводится (деньги выдаются один раз).
class ReturnServer {
  final keys = <String>{};
  final attempts = <String>[];
  int posted = 0;

  /// Ответ потерян: запрос дошёл (возврат проведён), а клиент получил обрыв.
  bool dropReplyOnce = false;

  Future<dynamic> handle(String m, String p, Object? b, Map<String, String>? h, Map<String, dynamic>? q) async {
    if (m == 'POST' && p.endsWith('/return/')) {
      final key = (b as Map)['idempotency_key'] as String;
      attempts.add(key);
      if (keys.add(key)) posted++;
      if (dropReplyOnce) {
        dropReplyOnce = false;
        throw ApiException('Нет связи с сервером.');
      }
      return {
        'refund': {'id': 'doc-1', 'amount': '100.00', 'cash': '100.00'},
      };
    }
    return {'results': <dynamic>[]};
  }
}

void main() {
  late AppDatabase db;
  setUpAll(() {
    TestWidgetsFlutterBinding.ensureInitialized();
    Audit.testDirectory = Directory.systemTemp.createTempSync('nm_ret_q_');
  });
  setUp(() {
    db = AppDatabase(NativeDatabase.memory());
    Audit.resetForTests();
    ServerCapabilities.debugSet(null);
  });
  tearDown(() async => db.close());

  SyncService syncOn(FakeApi api) => SyncService(db: db, sales: SalesRepository(api, db), stock: StockRepository(api, db), catalog: CatalogRepository(api, db), owner: () => 'a@x.kg');

  // ---------------------------------------------------------------- Задача А: возврат без связи
  group('А. возврат без связи', () {
    test('returnQueueable: нет ответа, 408 и шлюзовые 502/503/504 — в очередь; 500, 4xx — нет', () {
      expect(OpsRepository.returnQueueable(ApiException('нет связи')), isTrue);
      for (final s in [408, 502, 503, 504]) {
        expect(OpsRepository.returnQueueable(ApiException('x', status: s)), isTrue, reason: '$s');
      }
      for (final s in [400, 403, 404, 409, 422, 500]) {
        expect(OpsRepository.returnQueueable(ApiException('x', status: s)), isFalse, reason: '$s');
      }
      expect(OpsRepository.returnQueueable(StateError('не сеть')), isFalse);
    });

    test('без связи: ключ создан ДО первой попытки, запись очереди берёт тот же ключ; повторное сохранение второй записи не создаёт', () async {
      final sent = <String>[];
      final api = FakeApi((m, p, b, h, q) async {
        sent.add((b as Map)['idempotency_key'] as String);
        throw ApiException('Нет связи с сервером.');
      })..attach(session('a@x.kg'));
      final ops = OpsRepository(api, db);
      final lines = [('i1', 2.0)];
      await expectLater(ops.returnSale('sA', lines), throwsA(isA<ApiException>()));
      expect(sent, hasLength(1));
      final id = await ops.queueReturn('sA', lines, number: '42', amount: 200);
      expect(id, 'return-${sent.single}', reason: 'ключ записи очереди = ключ первой (неудавшейся) отправки');
      expect(await ops.queueReturn('sA', lines, number: '42', amount: 200), id);
      final rows = await db.select(db.outbox).get();
      expect(rows, hasLength(1));
      final row = rows.single;
      expect((row.kind, row.status, row.total), ('return', 'pending', 200.0));
      final body = jsonDecode(row.body) as Map;
      expect(body['idempotency_key'], sent.single);
      expect(body['sale'], 'sA');
      expect((body['items'] as List).single, {'sale_item_id': 'i1', 'quantity': '2'});
      expect(OutboxMeta.ownerOfRow(row), 'a@x.kg');
      expect(await ops.queuedReturnFor('sA', lines), isNotNull, reason: 'такой же возврат с экрана будет остановлен');
      expect(await ops.queuedReturnFor('sA', [('i1', 1.0)]), isNull, reason: 'другой состав — другой возврат');
      expect(await db.pendingCountFor('a@x.kg'), 1, reason: 'виден в списке неотправленного и держит закрытие смены');
    });

    test('связь вернулась: очередь шлёт возврат тем же ключом и телом, запись «отправлена», ключ забыт', () async {
      final offline = FakeApi((m, p, b, h, q) async => throw ApiException('Нет связи с сервером.'))..attach(session('a@x.kg'));
      final ops = OpsRepository(offline, db);
      await expectLater(ops.returnSale('sA', const []), throwsA(isA<ApiException>()));
      await ops.queueReturn('sA', const [], number: '7', amount: 100);
      final server = ReturnServer();
      final online = FakeApi(server.handle)..attach(session('a@x.kg'));
      await syncOn(online).runQueue();
      final row = (await db.select(db.outbox).get()).single;
      expect(row.status, 'sent');
      expect(server.posted, 1);
      expect(online.calls, ['GET api/construction/shifts/', 'POST api/main/pos/sales/sA/return/'], reason: '2026-12-18: перед досылкой узнаём открытую смену кассира');
      expect(await db.getSetting('ops.pending.return') ?? '', isEmpty, reason: 'ключ забыт после успеха');
    });

    test('повтор с тем же ключом не задваивает деньги: первая попытка дошла до сервера, ответ потерян, потом досылка', () async {
      final server = ReturnServer()..dropReplyOnce = true;
      final api = FakeApi(server.handle)..attach(session('a@x.kg'));
      final ops = OpsRepository(api, db);
      await expectLater(ops.returnSale('sA', const []), throwsA(isA<ApiException>()));
      expect(server.posted, 1, reason: 'сервер возврат уже провёл — ответ не дошёл');
      await ops.queueReturn('sA', const [], number: '7', amount: 100);
      await syncOn(api).runQueue();
      expect(server.attempts, hasLength(2));
      expect(server.attempts.toSet(), hasLength(1), reason: 'оба раза один ключ');
      expect(server.posted, 1, reason: 'деньги возврата один раз');
      expect((await db.select(db.outbox).get()).single.status, 'sent');
    });

    test('повторная отправка уже отправленной записи (двойной проход) возврат не проводит второй раз', () async {
      final api0 = FakeApi((m, p, b, h, q) async => throw ApiException('Нет связи с сервером.'))..attach(session('a@x.kg'));
      await expectLater(OpsRepository(api0, db).returnSale('sA', [('i1', 1.0)]), throwsA(isA<ApiException>()));
      await OpsRepository(api0, db).queueReturn('sA', [('i1', 1.0)], number: '7', amount: 50);
      final server = ReturnServer();
      final api = FakeApi(server.handle)..attach(session('a@x.kg'));
      final sync = syncOn(api);
      await sync.runQueue();
      final row = (await db.select(db.outbox).get()).single;
      await db.retryFailed(row.id); // как «Отправить снова» / второй фоновый проход по той же записи
      await sync.runQueue();
      expect(server.attempts, hasLength(2));
      expect(server.posted, 1);
    });

    test('отказ сервера 4xx при досылке не теряется: «Не принято» с причиной, запись видна в списке очереди', () async {
      final offline = FakeApi((m, p, b, h, q) async => throw ApiException('Нет связи с сервером.'))..attach(session('a@x.kg'));
      await expectLater(OpsRepository(offline, db).returnSale('sA', const []), throwsA(isA<ApiException>()));
      await OpsRepository(offline, db).queueReturn('sA', const [], number: '7', amount: 100);
      final api = FakeApi((m, p, b, h, q) async => throw ApiException('Возврат больше оплаченного.', status: 400, payload: {'code': 'refund_exceeds_paid'}))..attach(session('a@x.kg'));
      await syncOn(api).runQueue();
      final row = (await db.select(db.outbox).get()).single;
      expect(row.status, 'failed');
      expect(row.lastError, 'Возврат больше оплаченного.');
      final listed = await db.watchOutbox(kind: 'return', hideSent: true, hideDropped: true).first;
      expect(listed.single.id, row.id, reason: 'виден на экране «Синхронизация»');
      expect(await db.pendingCountFor('a@x.kg'), 0);
    });

    test('403 pin_required при досылке — «Не принято», не повтор бесконечно', () async {
      final offline = FakeApi((m, p, b, h, q) async => throw ApiException('Нет связи с сервером.'))..attach(session('a@x.kg'));
      await expectLater(OpsRepository(offline, db).returnSale('sA', const []), throwsA(isA<ApiException>()));
      await OpsRepository(offline, db).queueReturn('sA', const [], number: '7', amount: 100);
      final api = FakeApi((m, p, b, h, q) async => throw ApiException('pin', status: 403, payload: {'code': 'pin_required'}))..attach(session('a@x.kg'));
      await syncOn(api).runQueue();
      expect((await db.select(db.outbox).get()).single.status, 'failed');
    });

    test('сервер лежит (503) или связи всё ещё нет — возврат остаётся ждать, не «Не принято»', () async {
      final offline = FakeApi((m, p, b, h, q) async => throw ApiException('Нет связи с сервером.'))..attach(session('a@x.kg'));
      await expectLater(OpsRepository(offline, db).returnSale('sA', const []), throwsA(isA<ApiException>()));
      await OpsRepository(offline, db).queueReturn('sA', const [], number: '7', amount: 100);
      await syncOn(offline).runQueue();
      expect((await db.select(db.outbox).get()).single.status, 'pending');
      final down = FakeApi((m, p, b, h, q) async => throw ApiException('Bad gateway', status: 503))..attach(session('a@x.kg'));
      await syncOn(down).runQueue();
      expect((await db.select(db.outbox).get()).single.status, 'pending');
    });

    test('чужой аккаунт: возврат другого входа не уходит под этим токеном', () async {
      final offline = FakeApi((m, p, b, h, q) async => throw ApiException('Нет связи с сервером.'))..attach(session('other@x.kg'));
      await expectLater(OpsRepository(offline, db).returnSale('sA', const []), throwsA(isA<ApiException>()));
      await OpsRepository(offline, db).queueReturn('sA', const [], number: '7', amount: 100);
      final server = ReturnServer();
      await syncOn(FakeApi(server.handle)..attach(session('a@x.kg'))).runQueue();
      expect(server.attempts, isEmpty);
    });

    test('журнал возвратов чека: возврат из очереди сразу занимает остаток, «Снять» освобождает его и забывает ключ', () async {
      final ledger = ReturnLedger(db);
      await ledger.rememberPayment(saleId: 'sA', total: 100, method: 'cash', paidCash: 100, paidNonCash: 0);
      final api = FakeApi((m, p, b, h, q) async => throw ApiException('Нет связи с сервером.'))..attach(session('a@x.kg'));
      final ops = OpsRepository(api, db);
      await expectLater(ops.returnSale('sA', const []), throwsA(isA<ApiException>()));
      final id = await ops.queueReturn('sA', const [], number: '7', amount: 100);
      await ledger.addRefund('sA', LedgerRefund(at: DateTime.now(), amount: 100, cash: 100, queueKey: id.substring('return-'.length)));
      expect((await ledger.get('sA'))!.remaining, 0);
      var row = (await db.select(db.outbox).get()).single;
      // 2026-12-18 (ревью волны 2, п. 2): ждущий возврат (исход неизвестен) снять нельзя — иначе ключ забудется и возврат можно провести второй раз
      await OutboxMeta.drop(db, row);
      expect((await db.select(db.outbox).get()).single.status, 'pending', reason: 'ждущий возврат не снимается');
      expect((await ledger.get('sA'))!.remaining, 0);
      // «Не принято» (сервер отказал по существу) — снять можно
      await db.markAttempt(row.id, 'отказ', failed: true);
      row = (await db.select(db.outbox).get()).single;
      await OutboxMeta.drop(db, row);
      expect((await db.select(db.outbox).get()).single.status, OutboxMeta.dropped);
      expect((await ledger.get('sA'))!.remaining, 100, reason: 'снятый возврат больше не занимает остаток');
      expect(await db.getSetting('ops.pending.return') ?? '', isEmpty);
      expect(await ops.queuedReturnFor('sA', const []), isNull);
    });

    test('журнал возвратов: после приёма сервером запись остаётся, добавляются сумма и id документа сервера', () async {
      final ledger = ReturnLedger(db);
      await ledger.rememberPayment(saleId: 'sA', total: 100, method: 'cash', paidCash: 100, paidNonCash: 0);
      final offline = FakeApi((m, p, b, h, q) async => throw ApiException('Нет связи с сервером.'))..attach(session('a@x.kg'));
      final ops = OpsRepository(offline, db);
      await expectLater(ops.returnSale('sA', const []), throwsA(isA<ApiException>()));
      final id = await ops.queueReturn('sA', const [], number: '7', amount: 100);
      await ledger.addRefund('sA', LedgerRefund(at: DateTime.now(), amount: 100, cash: 100, queueKey: id.substring('return-'.length)));
      await syncOn(FakeApi(ReturnServer().handle)..attach(session('a@x.kg'))).runQueue();
      final e = (await ledger.get('sA'))!;
      expect(e.refunds, hasLength(1), reason: 'второй записи нет — деньги не задвоены');
      expect(e.refunds.single.serverDocId, 'doc-1');
      expect(e.refunds.single.serverAmount, 100);
      expect(e.remaining, 0);
    });

    test('исход неизвестен (500, 408, 409 без «idempotency_conflict», сбой разбора) — возврат остаётся ждать, а не «Не принято»', () async {
      // 2026-12-18 (ревью волны 2, п. 2): «Снять» освободил бы остаток и забыл ключ — второй возврат при уже проведённом первом
      final offline = FakeApi((m, p, b, h, q) async => throw ApiException('Нет связи с сервером.'))..attach(session('a@x.kg'));
      await expectLater(OpsRepository(offline, db).returnSale('sA', const []), throwsA(isA<ApiException>()));
      await OpsRepository(offline, db).queueReturn('sA', const [], number: '7', amount: 100);
      final errors = <Object>[
        ApiException('boom', status: 500),
        ApiException('timeout', status: 408),
        ApiException('busy', status: 409, payload: {'code': 'locked'}),
        StateError('сбой разбора'),
      ];
      for (final err in errors) {
        final api = FakeApi((m, p, b, h, q) async => throw err)..attach(session('a@x.kg'));
        await syncOn(api).runQueue();
        final row = (await db.select(db.outbox).get()).single;
        expect(row.status, 'pending', reason: '$err');
        await OutboxMeta.drop(db, row);
        expect((await db.select(db.outbox).get()).single.status, 'pending', reason: 'ждущий возврат не снимается ($err)');
      }
      expect(await db.getSetting('ops.pending.return') ?? '', isNotEmpty, reason: 'ключ жив — досылка пойдёт тем же ключом');
    });

    test('409 idempotency_conflict: сервер уже провёл возврат с этим ключом — «отправлено» с пометкой, ключ забыт', () async {
      final offline = FakeApi((m, p, b, h, q) async => throw ApiException('Нет связи с сервером.'))..attach(session('a@x.kg'));
      await expectLater(OpsRepository(offline, db).returnSale('sA', const []), throwsA(isA<ApiException>()));
      await OpsRepository(offline, db).queueReturn('sA', const [], number: '7', amount: 100);
      final api = FakeApi((m, p, b, h, q) async => throw ApiException('conflict', status: 409, payload: {'code': 'idempotency_conflict'}))..attach(session('a@x.kg'));
      await syncOn(api).runQueue();
      final row = (await db.select(db.outbox).get()).single;
      expect(row.status, 'sent');
      expect(row.lastError, contains('уже провёл'));
      expect(await db.getSetting('ops.pending.return') ?? '', isEmpty);
    });

    test('PIN: признак «возврат требует PIN» ставится при pin_required и снимается после успешного возврата', () async {
      final ops0 = OpsRepository(FakeApi((m, p, b, h, q) async => throw ApiException('pin', status: 403, payload: {'code': 'pin_required'}))..attach(session('a@x.kg')), db);
      expect(await ops0.returnNeedsPin(), isFalse);
      await expectLater(ops0.returnSale('sA', const []), throwsA(isA<ApiException>()));
      expect(await ops0.returnNeedsPin(), isTrue);
      final ok = OpsRepository(FakeApi(ReturnServer().handle)..attach(session('a@x.kg')), db);
      await ok.returnSale('sB', const []);
      expect(await ok.returnNeedsPin(), isFalse);
    });

    test('в очереди ждёт возврат чека → queuedReturnForSale видит его при любом составе строк', () async {
      final offline = FakeApi((m, p, b, h, q) async => throw ApiException('Нет связи с сервером.'))..attach(session('a@x.kg'));
      final ops = OpsRepository(offline, db);
      await expectLater(ops.returnSale('sA', [('i1', 1.0)]), throwsA(isA<ApiException>()));
      await ops.queueReturn('sA', [('i1', 1.0)], number: '7', amount: 50);
      expect(await ops.queuedReturnForSale('sA'), isNotNull);
      expect(await ops.queuedReturnForSale('sB'), isNull);
    });
  });

  // ---------------------------------------------------------------- Задача Б: pos/quote
  group('Б. сверка итога с pos/quote', () {
    Cart cart100() => Cart(lines: [piece('k', 'Кола', 2, 50)]);

    test('тело quote — как у checkout, без оплаты, смены и печати', () {
      final body = SalesRepository.quoteBody(Cart(lines: [piece('k', 'Кола', 2, 50)], orderDiscountPercent: 10), clientId: 'c1');
      expect(body.keys.toSet(), {'items', 'client', 'order_discount_percent'});
      expect((body['items'] as List).single, {'product': 'k', 'qty': '2', 'price': '50.00'});
    });

    test('совпало: итоги равны (и разница в одну копейку не расхождение)', () async {
      ServerCapabilities.debugSet(['pos_quote']);
      for (final total in ['100.00', '100.01', '99.99']) {
        final api = FakeApi((m, p, b, h, q) async => {'total': total, 'lines': <dynamic>[]})..attach(session('a@x.kg'));
        final r = await SalesRepository(api, db).quote(cart100());
        expect(r.status, PosQuoteStatus.match, reason: total);
        expect(api.calls, ['POST api/main/pos/quote/']);
      }
    });

    test('расхождение: итог сервера и его строки; тело запроса без payment/shift', () async {
      ServerCapabilities.debugSet(['pos_quote']);
      Object? sentBody;
      final api = FakeApi((m, p, b, h, q) async {
        sentBody = b;
        return {
          'total': '90.00',
          'lines': [
            {'index': 0, 'amount': '90.00', 'discount': '10.00'},
          ],
        };
      })..attach(session('a@x.kg'));
      final r = await SalesRepository(api, db).quote(cart100());
      expect(r.status, PosQuoteStatus.mismatch);
      expect(r.serverTotal, 90);
      expect(r.localTotal, 100);
      expect(r.lines.single.name, 'Кола', reason: 'сервер имя не прислал — берём по индексу из чека');
      expect((r.lines.single.amount, r.lines.single.discount), (90.0, 10.0));
      expect((sentBody as Map).containsKey('payment'), isFalse);
      expect((sentBody as Map).containsKey('shift'), isFalse);
      expect(r.sig, isNotEmpty);
    });

    test('0,02 — уже расхождение', () async {
      ServerCapabilities.debugSet(['pos_quote']);
      final api = FakeApi((m, p, b, h, q) async => {'total': '100.02'})..attach(session('a@x.kg'));
      expect((await SalesRepository(api, db).quote(cart100())).status, PosQuoteStatus.mismatch);
    });

    test('нет признака pos_quote — запрос не уходит', () async {
      final api = FakeApi((m, p, b, h, q) async => throw StateError('quote не должен вызываться'))..attach(session('a@x.kg'));
      final r = await SalesRepository(api, db).quote(cart100());
      expect(r.status, PosQuoteStatus.skipped);
      expect(api.calls, isEmpty);
    });

    test('нет связи: запрос не уходит, продажа не блокируется, причина — в журнале', () async {
      ServerCapabilities.debugSet(['pos_quote']);
      final api = FakeApi((m, p, b, h, q) async => throw StateError('нет связи — запроса быть не должно'))..attach(session('a@x.kg'));
      api.link.value = const LinkStatus(offline: true);
      final r = await SalesRepository(api, db).quote(cart100());
      expect(r.status, PosQuoteStatus.unavailable);
      expect(api.calls, isEmpty);
      expect(await _auditHas('quote: нет связи'), isTrue); // 2026-12-18: запись журнала асинхронна — ждём с опросом, а не 50 мс (тест был нестабильным)
    });

    test('обрыв и ошибка сервера: unavailable, оплата не блокируется', () async {
      ServerCapabilities.debugSet(['pos_quote']);
      for (final err in [ApiException('Нет связи с сервером.'), ApiException('boom', status: 500), ApiException('нет такого', status: 404)]) {
        final api = FakeApi((m, p, b, h, q) async => throw err)..attach(session('a@x.kg'));
        expect((await SalesRepository(api, db).quote(cart100())).status, PosQuoteStatus.unavailable, reason: '${err.status}');
      }
      final bad = FakeApi((m, p, b, h, q) async => {'ok': true})..attach(session('a@x.kg'));
      expect((await SalesRepository(bad, db).quote(cart100())).status, PosQuoteStatus.unavailable, reason: 'ответ без total');
    });

    test('тайм-аут: сервер молчит дольше лимита — unavailable за лимит, а не за минуту', () async {
      ServerCapabilities.debugSet(['pos_quote']);
      final api = FakeApi((m, p, b, h, q) => Completer<dynamic>().future)..attach(session('a@x.kg'));
      final t = Stopwatch()..start();
      final r = await SalesRepository(api, db).quote(cart100(), timeout: const Duration(milliseconds: 120));
      t.stop();
      expect(r.status, PosQuoteStatus.unavailable);
      expect(t.elapsedMilliseconds, lessThan(1500));
      expect(await _auditHas('сервер не ответил'), isTrue);
    });

    // ------------------------------------------------------------ экран оплаты
    testWidgets('экран оплаты: расхождение — диалог с суммой сервера; «Принять» берёт сумму сервера, оплата идёт только после повторного нажатия', (t) async {
      await _fonts();
      t.view.physicalSize = const Size(720, 1280);
      t.view.devicePixelRatio = 2.0;
      addTearDown(() {
        t.view.resetPhysicalSize();
        t.view.resetDevicePixelRatio();
      });
      ServerCapabilities.debugSet(['pos_quote']);
      var quotes = 0;
      final checkouts = <Map>[];
      final api = FakeApi((m, p, b, h, q) async {
        if (m == 'POST' && p == 'api/main/pos/quote/') {
          quotes++;
          return {
            'total': '120.00',
            'lines': [
              {'index': 0, 'name': 'Кола', 'amount': '120.00'},
            ],
          };
        }
        if (m == 'POST' && p == 'api/main/pos/checkout/') {
          checkouts.add((b as Map).cast<String, dynamic>());
          return {'id': 's1', 'number': '77', 'total': '120.00'};
        }
        return {'results': <dynamic>[]};
      })..attach(session('o@x.kg', perms: const ['can_view_market_delete_cart_item']));
      await t.pumpWidget(
        ProviderScope(
          overrides: [
            databaseProvider.overrideWithValue(db),
            apiProvider.overrideWithValue(api),
            sessionProvider.overrideWith(() => _Fixed(session('o@x.kg', perms: const ['can_view_market_delete_cart_item']))),
            shiftProvider.overrideWith(_OpenShift.new),
          ],
          child: MaterialApp(
            theme: buildTheme(dark: false),
            locale: const Locale('ru'),
            supportedLocales: AppLocalizations.supportedLocales,
            localizationsDelegates: const [AppLocalizations.delegate, GlobalMaterialLocalizations.delegate, GlobalWidgetsLocalizations.delegate, GlobalCupertinoLocalizations.delegate],
            home: const PaymentScreen(),
          ),
        ),
      );
      final c = ProviderScope.containerOf(t.element(find.byType(Scaffold).first));
      c.read(cartProvider.notifier).restore(Cart(lines: [piece('k', 'Кола', 2, 50)]));
      await t.pumpAndSettle();
      await t.ensureVisible(find.byKey(const Key('doPayBtn')));
      await t.tap(find.byKey(const Key('doPayBtn')));
      await _spin(t);
      expect(quotes, 1);
      expect(find.text('Итог отличается от сервера'), findsOneWidget);
      expect(find.textContaining('120'), findsWidgets);
      expect(checkouts, isEmpty, reason: 'пока кассир не подтвердил, оплата не идёт');
      // отмена: чек не тронут, итог прежний
      await t.tap(find.text('Отмена'));
      await _spin(t);
      expect(find.byKey(const Key('payServerTotalNote')), findsNothing);
      expect(checkouts, isEmpty);
      // второй раз — принять
      await t.ensureVisible(find.byKey(const Key('doPayBtn')));
      await t.tap(find.byKey(const Key('doPayBtn')));
      await _spin(t);
      await t.tap(find.byKey(const Key('quoteAccept')));
      await _spin(t);
      expect(find.byKey(const Key('payServerTotalNote')), findsOneWidget, reason: 'итог сервера показан на экране');
      expect(checkouts, isEmpty, reason: 'после «Принять» кассир сверяет сумму и нажимает «Оплатить» сам');
    });

    testWidgets('смешанная оплата: после «Принять» безнал пересчитан от итога сервера (наличные 40, итог 100 → 120: безнал 80, а не 60)', (t) async {
      // 2026-12-18 (ревью волны 2, п. 1): раньше безнал оставался 60 и сумма частей не сходилась с итогом сервера
      await _fonts();
      t.view.physicalSize = const Size(720, 1600);
      t.view.devicePixelRatio = 2.0;
      addTearDown(() {
        t.view.resetPhysicalSize();
        t.view.resetDevicePixelRatio();
      });
      ServerCapabilities.debugSet(['pos_quote']);
      final api = FakeApi((m, p, b, h, q) async {
        if (m == 'POST' && p == 'api/main/pos/quote/') return {'total': '120.00', 'lines': <dynamic>[]};
        return {'results': <dynamic>[]};
      })..attach(session('o@x.kg', perms: const ['can_view_market_delete_cart_item']));
      await t.pumpWidget(
        ProviderScope(
          overrides: [
            databaseProvider.overrideWithValue(db),
            apiProvider.overrideWithValue(api),
            sessionProvider.overrideWith(() => _Fixed(session('o@x.kg', perms: const ['can_view_market_delete_cart_item']))),
            shiftProvider.overrideWith(_OpenShift.new),
          ],
          child: MaterialApp(
            theme: buildTheme(dark: false),
            locale: const Locale('ru'),
            supportedLocales: AppLocalizations.supportedLocales,
            localizationsDelegates: const [AppLocalizations.delegate, GlobalMaterialLocalizations.delegate, GlobalWidgetsLocalizations.delegate, GlobalCupertinoLocalizations.delegate],
            home: const PaymentScreen(),
          ),
        ),
      );
      final c = ProviderScope.containerOf(t.element(find.byType(Scaffold).first));
      c.read(cartProvider.notifier).restore(Cart(lines: [piece('k', 'Кола', 2, 50)]));
      await t.pumpAndSettle();
      await t.tap(find.text('Смешанная'));
      await t.pumpAndSettle();
      final cardField = find.byKey(const Key('mixedCardPart'));
      final cashField = find.byWidgetPredicate((w) => w is TextField && w.key != const Key('mixedCardPart') && w.decoration?.hintText == '0');
      await t.enterText(cashField.first, '40');
      await t.pump();
      expect((t.widget(cardField) as TextField).controller!.text, '60', reason: 'до сверки безнал = 100 − 40');
      await t.ensureVisible(find.byKey(const Key('doPayBtn')));
      await t.tap(find.byKey(const Key('doPayBtn')));
      await _spin(t);
      await t.tap(find.byKey(const Key('quoteAccept')));
      await _spin(t);
      expect((t.widget(cardField) as TextField).controller!.text, '80', reason: 'безнал пересчитан от итога сервера 120');
    });
  });
}
