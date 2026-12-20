// 2026-12-18 (ответ сервера 18.12): возврат передаёт открытую смену кассира (`shift_id`); при досылке из очереди берётся смена, открытая на момент досылки,
// а не та, что была в теле записи. Всё на фейках: база в памяти, фейковый клиент.
import 'dart:convert';
import 'dart:io';

import 'package:drift/native.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:nurmarket/core/api/api_client.dart';
import 'package:nurmarket/core/api/server_capabilities.dart';
import 'package:nurmarket/core/api/session_store.dart';
import 'package:nurmarket/core/db/database.dart';
import 'package:nurmarket/core/sync/outbox_meta.dart';
import 'package:nurmarket/core/sync/sync_service.dart';
import 'package:nurmarket/core/util/audit.dart';
import 'package:nurmarket/features/ops/ops_repository.dart';
import 'package:nurmarket/features/payment/sales_repository.dart';
import 'package:nurmarket/features/sale/catalog_repository.dart';
import 'package:nurmarket/features/stock/stock_repository.dart';

typedef Handler = Future<dynamic> Function(String method, String path, Object? body, Map<String, String>? headers, Map<String, dynamic>? query);

class FakeApi extends ApiClient {
  FakeApi(this.handler) : super(SessionStore());
  Handler handler;
  final calls = <String>[];

  @override
  Future<dynamic> get(String path, {Map<String, dynamic>? query, Duration? timeout}) {
    calls.add('GET $path');
    return handler('GET', path, null, null, query);
  }

  @override
  Future<dynamic> post(String path, {Object? body, Map<String, String>? headers, Duration? timeout}) {
    calls.add('POST $path');
    return handler('POST', path, body, headers, null);
  }
}

Session session() => Session(email: 'a@x.kg', access: 'a', refresh: 'r', userId: 'u1', userName: 'Айбек', cashboxId: 'box1', cashboxName: 'Касса');

void main() {
  late AppDatabase db;
  setUpAll(() {
    TestWidgetsFlutterBinding.ensureInitialized();
    Audit.testDirectory = Directory.systemTemp.createTempSync('nm_ret_shift_');
  });
  setUp(() {
    db = AppDatabase(NativeDatabase.memory());
    Audit.resetForTests();
    ServerCapabilities.debugSet(null);
  });
  tearDown(() async => db.close());

  Map<String, dynamic> openShift(String id, {String cashier = 'u1', String box = 'box1'}) => {'id': id, 'status': 'open', 'cashbox': box, 'cashier': cashier};

  /// Сервер возвратов: запоминает тела, смены отдаёт из [shifts].
  FakeApi server(List<Map<String, dynamic>> shifts, List<Map> posted, {Object? shiftsError, ApiException? returnError}) => FakeApi((m, p, b, h, q) async {
    if (m == 'GET' && p == 'api/construction/shifts/') {
      if (shiftsError != null) throw shiftsError;
      return {'results': shifts};
    }
    if (m == 'POST' && p.endsWith('/return/')) {
      posted.add(Map<String, dynamic>.from(b as Map));
      if (returnError != null) throw returnError;
      return {'refund': {'id': 'doc-1', 'amount': '100.00'}};
    }
    return {'results': <dynamic>[]};
  })..attach(session());

  group('онлайн-возврат', () {
    test('передаёт shift_id открытой смены кассира', () async {
      final posted = <Map>[];
      await OpsRepository(server(const [], posted), db).returnSale('sA', const [], shiftId: 'sh7');
      expect(posted.single['shift_id'], 'sh7');
      expect(posted.single['cashbox_role'], 'pos_main');
    });

    test('без смены или со сменой «offline-…» (ещё не на сервере) shift_id не уходит', () async {
      final posted = <Map>[];
      final ops = OpsRepository(server(const [], posted), db);
      await ops.returnSale('sA', const []);
      await ops.returnSale('sB', const [], shiftId: 'offline-12');
      await ops.returnSale('sC', const [], shiftId: '');
      expect(posted, hasLength(3));
      for (final b in posted) {
        expect(b.containsKey('shift_id'), isFalse);
      }
    });

    test('400 shift_closed — понятный текст вместо сырого кода', () {
      expect(OpsRepository.shiftClosedText, contains('Смена не открыта'));
      expect(ApiException('x', status: 400, payload: {'code': 'shift_closed'}).isShiftClosedRefusal, isTrue);
    });
  });

  group('возврат в очереди', () {
    Future<OutboxData> queued(OpsRepository ops, {String? shiftId}) async {
      await ops.queueReturn('sA', [('i1', 1.0)], number: '7', amount: 50, shiftId: shiftId);
      return (await db.select(db.outbox).get()).single;
    }

    test('смена на момент постановки сохраняется в теле записи', () async {
      final row = await queued(OpsRepository(server(const [], <Map>[]), db), shiftId: 'shOld');
      expect((jsonDecode(row.body) as Map)['shift_id'], 'shOld');
    });

    test('досылка: смена в теле закрыта — уходит смена, открытая сейчас', () async {
      final ops = OpsRepository(server(const [], <Map>[]), db);
      final row = await queued(ops, shiftId: 'shOld');
      final posted = <Map>[];
      final api = server([openShift('shNow')], posted);
      await OpsRepository(api, db).replayReturn(row);
      expect(posted.single['shift_id'], 'shNow', reason: 'не устаревшая из тела очереди');
      expect(api.calls, ['GET api/construction/shifts/', 'POST api/main/pos/sales/sA/return/']);
      expect((await db.select(db.outbox).get()).single.status, 'sent');
    });

    test('досылка: открытой смены нет — shift_id из тела убирается, сервер выберет сам', () async {
      final ops = OpsRepository(server(const [], <Map>[]), db);
      final row = await queued(ops, shiftId: 'shOld');
      final posted = <Map>[];
      await OpsRepository(server(const [], posted), db).replayReturn(row);
      expect(posted.single.containsKey('shift_id'), isFalse);
    });

    test('досылка: чужая смена на этой кассе не берётся', () async {
      final ops = OpsRepository(server(const [], <Map>[]), db);
      final row = await queued(ops, shiftId: 'shOld');
      final posted = <Map>[];
      await OpsRepository(server([openShift('shOther', cashier: 'u2')], posted), db).replayReturn(row);
      expect(posted.single.containsKey('shift_id'), isFalse, reason: 'смена другого кассира — никогда');
    });

    test('досылка: смены узнать не удалось — возврат всё равно уходит, без shift_id', () async {
      final ops = OpsRepository(server(const [], <Map>[]), db);
      final row = await queued(ops, shiftId: 'shOld');
      final posted = <Map>[];
      await OpsRepository(server(const [], posted, shiftsError: ApiException('Нет связи с сервером.')), db).replayReturn(row);
      expect(posted.single.containsKey('shift_id'), isFalse);
    });

    test('досылка: 400 shift_closed — понятный текст в «Не принято», статус не «отправлено»', () async {
      final ops = OpsRepository(server(const [], <Map>[]), db);
      final row = await queued(ops, shiftId: 'shOld');
      final api = server(const [], <Map>[], returnError: ApiException('raw', status: 400, payload: {'code': 'shift_closed'}));
      await expectLater(
        OpsRepository(api, db).replayReturn(row),
        throwsA(isA<ApiException>().having((e) => e.message, 'message', contains('Смена не открыта')).having((e) => e.status, 'status', 400)),
      );
      expect((await db.select(db.outbox).get()).single.status, isNot('sent'));
    });
  });

  // 2026-12-19 (аудит 19.12, п. 2): возврат без связи, досылка при закрытой смене → shift_closed. Деньги покупателю уже выданы: возврат НЕ уходит в «Не принято»
  // (иначе «Снять» вернула бы остаток чека), а ждёт открытия смены в очереди — как чек.
  group('очередь: возврат и закрытая смена', () {
    SyncService syncOn(FakeApi api) =>
        SyncService(db: db, sales: SalesRepository(api, db), stock: StockRepository(api, db), catalog: CatalogRepository(api, db), owner: () => OutboxMeta.ownerOf(session()));

    Future<OutboxData> queued() async {
      await OpsRepository(server(const [], <Map>[]), db).queueReturn('sA', [('i1', 1.0)], number: '7', amount: 50);
      return (await db.select(db.outbox).get()).single;
    }

    test('shift_closed: возврат остаётся в очереди (pending), не «Не принято», попытка не тратится, «Снять» недоступно', () async {
      await queued();
      final posted = <Map>[];
      final api = server(const [], posted, returnError: ApiException('raw', status: 400, payload: {'code': 'shift_closed'}));
      final sync = syncOn(api);
      await sync.runQueue();
      final row = (await db.select(db.outbox).get()).single;
      expect(row.status, 'pending', reason: 'не failed: «Снять» есть только у «Не принято»');
      expect(row.attempts, 0, reason: 'попытка не тратится');
      expect(row.lastError, contains('Смена не открыта'));
      await OutboxMeta.drop(db, row);
      expect((await db.select(db.outbox).get()).single.status, 'pending', reason: '«Снять» не действует на возврат в очереди: остаток чека остаётся занятым');
      expect(sync.returnsWaitingCount, 1);
      // ключ повтора и тело те же: после открытия смены уйдёт тот же возврат
      expect(posted.single['idempotency_key'], jsonDecode(row.body)['idempotency_key']);
      // пауза: следующие проходы сервер не дёргают
      for (var i = 0; i < 3; i++) {
        await sync.runQueue();
      }
      expect(posted, hasLength(1));
    });

    test('смену открыли — пауза снимается, возврат уходит тем же ключом и становится «отправлено»', () async {
      await queued();
      final posted = <Map>[];
      var closed = true;
      final api = FakeApi((m, p, b, h, q) async {
        if (m == 'GET') return {'results': closed ? <dynamic>[] : [openShift('shNew')]};
        posted.add(Map<String, dynamic>.from(b as Map));
        if (closed) throw ApiException('raw', status: 400, payload: {'code': 'shift_closed'});
        return {'refund': {'id': 'doc-1', 'amount': '50.00'}};
      })..attach(session());
      final sync = syncOn(api);
      await sync.runQueue();
      expect((await db.select(db.outbox).get()).single.status, 'pending');
      closed = false;
      await db.setSetting('shift.id', jsonEncode({'id': 'shNew', 'owner': 'a@x.kg'})); // кассир открыл смену
      await sync.runQueue();
      expect((await db.select(db.outbox).get()).single.status, 'sent');
      expect(posted, hasLength(2));
      expect(posted.last['idempotency_key'], posted.first['idempotency_key']);
      expect(posted.last['shift_id'], 'shNew');
      expect(sync.returnsWaitingCount, 0);
    });

    test('другой отказ по существу (400 без кода смены) — по-прежнему «Не принято»', () async {
      await queued();
      final api = server(const [], <Map>[], returnError: ApiException('Нельзя вернуть больше проданного', status: 400));
      await syncOn(api).runQueue();
      expect((await db.select(db.outbox).get()).single.status, 'failed');
    });
  });
}
