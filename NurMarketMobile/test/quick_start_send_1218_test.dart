// 2026-12-18 (ответ сервера 18.12, «ИИ-склад»): настоящая отправка быстрого старта — акт-черновик, товары «на проверку» (needs_review, без цены),
// строки пачками до 500 с детерминированным ключом повтора, прогресс на телефоне, повтор не удваивает. Всё на фейках: база в памяти, фейковый сервер.
import 'dart:convert';

import 'package:drift/native.dart';
import 'package:flutter/widgets.dart' show Locale;
import 'package:flutter_test/flutter_test.dart';
import 'package:nurmarket/core/api/api_client.dart';
import 'package:nurmarket/core/api/session_store.dart';
import 'package:nurmarket/core/db/database.dart';
import 'package:nurmarket/features/quick_start/qs_models.dart';
import 'package:nurmarket/features/quick_start/qs_sender.dart';
import 'package:nurmarket/l10n/app_localizations.dart';
import 'package:nurmarket/features/quick_start/qs_store.dart';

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

/// Сервер с идемпотентностью: запрос с уже виденным ключом не применяется второй раз (`replayed: true`); суммы строк — по товарам.
class FakeServer {
  final keys = <String>{};
  final sessionKeys = <String>[];
  final sessionBodies = <Map>[]; // 2026-12-19: что ушло при создании акта (с первой позицией)
  final applied = <String>[];
  ApiException? applyError;
  bool appliedOnServer = false;
  final productBodies = <Map>[];
  final batches = <Map>[]; // {key, session, items}
  final batchKeys = <String>[];
  final totals = <String, double>{};
  int _sessions = 0;
  int _products = 0;

  /// Сбои по очереди: ближайший POST на lines/ — обрыв; [dropReply] — запрос дошёл, ответ потерян.
  int failBatchAt = -1;
  bool dropReply = false;
  bool dropCreateReply = false; // 2026-12-19: акт создан на сервере, ответ потерян
  ApiException? linesError;
  ApiException? createProductError;
  List<Map<String, dynamic>> existing = const [];
  List<Map<String, dynamic>> openActs = const [];
  int _batchNo = 0;

  Future<dynamic> handle(String m, String p, Object? b, Map<String, String>? h, Map<String, dynamic>? q) async {
    final key = h?['Idempotency-Key'];
    if (m == 'POST' && p == 'api/main/inventory/sessions/') {
      // 2026-12-19 (ответ сервера 19.12): акт без позиций сервер не принимает
      final items = (b as Map)['items'];
      if (items is! List || items.isEmpty) throw ApiException('Укажите хотя бы одну позицию', status: 400);
      sessionKeys.add(key!);
      if (keys.add('s:$key')) {
        _sessions++;
        sessionBodies.add(Map<String, dynamic>.from(b));
        for (final i in items.cast<Map>()) {
          totals['${i['product_id']}'] = (totals['${i['product_id']}'] ?? 0) + double.parse('${i['quantity_fact']}');
        }
      }
      if (dropCreateReply) {
        dropCreateReply = false;
        throw ApiException('Нет связи с сервером.');
      }
      return {'id': 'srv$_sessions'};
    }
    if (m == 'GET' && p.startsWith('api/main/products/barcode/')) {
      final code = Uri.decodeComponent(p.split('/')[4]);
      for (final e in existing) {
        if (e['barcode'] == code) return e;
      }
      throw ApiException('Не найдено', status: 404);
    }
    if (m == 'GET' && p == 'api/main/inventory/sessions/') return {'results': openActs};
    if (m == 'GET' && p.startsWith('api/main/inventory/sessions/')) return {'status': appliedOnServer ? 'applied' : 'draft'};
    if (m == 'POST' && p.endsWith('/apply/')) {
      applied.add(p.split('/')[4]);
      if (applyError != null) throw applyError!;
      return {'ok': true};
    }
    if (m == 'POST' && p == 'api/main/products/create-manual/') {
      if (createProductError != null) throw createProductError!;
      productBodies.add(Map<String, dynamic>.from(b as Map));
      _products++;
      return {'id': 'new$_products'};
    }
    if (m == 'POST' && p.contains('/lines/')) {
      final n = _batchNo++;
      if (linesError != null) throw linesError!;
      if (n == failBatchAt) throw ApiException('Нет связи с сервером.');
      final items = ((b as Map)['items'] as List).cast<Map>();
      batchKeys.add(key!);
      final fresh = keys.add('l:$key');
      if (fresh) {
        batches.add({'key': key, 'session': p.split('/')[4], 'items': items});
        for (final i in items) {
          totals['${i['product_id']}'] = (totals['${i['product_id']}'] ?? 0) + double.parse('${i['quantity_fact']}');
        }
      }
      if (dropReply) {
        dropReply = false;
        throw ApiException('Нет связи с сервером.');
      }
      return {'ok': true, 'replayed': !fresh};
    }
    return <String, dynamic>{};
  }
}

void main() {
  late AppDatabase db;
  late FakeServer server;
  late FakeApi api;
  late ApiQuickStartSender sender;

  setUp(() {
    db = AppDatabase(NativeDatabase.memory());
    server = FakeServer();
    api = FakeApi(server.handle);
    sender = ApiQuickStartSender(api, db);
  });
  tearDown(() async => db.close());

  final t0 = DateTime.utc(2026, 12, 18, 9);
  QsSession session() => QsSession(id: 'S1', owner: 'o@x.kg', openedAt: DateTime(2026, 12, 18), openedBy: 'Айгерим', zones: const [QsZone(id: 'z1', name: 'Зал'), QsZone(id: 'z2', name: 'Склад')]);
  QsLine line(String key, {String? product = 'p1', String? draft, double qty = 1, String zone = 'z1', int sec = 0}) =>
      QsLine(key: key, zoneId: zone, code: '4870', productId: product, draftId: draft, name: 'Молоко', qty: qty, at: t0.add(Duration(seconds: sec)), user: 'Нурлан');
  QsDraft draft({String id = 'd1', String barcode = '5000000000099', String unit = 'шт', String category = 'Сладости'}) =>
      QsDraft(id: id, barcode: barcode, name: 'Печенье', category: category, unit: unit, at: t0, user: 'Нурлан');
  QsPayload payload(List<QsLine> lines, [List<QsDraft> drafts = const []]) => QsPayload(session: session(), lines: lines, drafts: drafts);

  test('заглушка осталась, а настоящая отправка доступна', () {
    expect(sender.available, isTrue);
    expect(const NoopQuickStartSender().available, isFalse);
  });

  test('полный путь: акт с ключом, товар на проверку без цены, строки с зоной и ключом пачки', () async {
    final r = await sender.send(payload([line('k1', qty: 2), line('k2', product: null, draft: 'd1', qty: 3, zone: 'z2', sec: 5)], [draft()]));
    expect(r.status, QsSendStatus.sent);
    expect((r.sentLines, r.sentDrafts), (2, 1));
    expect(api.calls, ['POST api/main/inventory/sessions/', 'POST api/main/products/create-manual/', 'POST api/main/inventory/sessions/srv1/lines/']);
    final p = server.productBodies.single;
    expect(p['needs_review'], isTrue);
    expect(p['name'], 'Печенье');
    expect(p['barcode'], '5000000000099');
    expect(p['category_name'], 'Сладости');
    expect(p.containsKey('price'), isFalse, reason: 'цену ставит владелец при проверке');
    expect(p.containsKey('purchase_price'), isFalse);
    // 2026-12-19: акт заводится с ПЕРВОЙ позицией, остальные идут через lines/
    expect((server.sessionBodies.single['items'] as List).single, {'product_id': 'p1', 'quantity_fact': '2.00', 'zone': 'Зал', 'counted_at': t0.toIso8601String()});
    final items = (server.batches.single['items'] as List).cast<Map>();
    expect(items.single['product_id'], 'new1', reason: 'строка нового товара идёт под id, созданным сервером');
    expect(items.single['zone'], 'Склад');
    expect(server.totals, {'p1': 2.0, 'new1': 3.0});
  });

  test('весовой черновик: единица кг и is_weight', () async {
    await sender.send(payload([line('k1', product: null, draft: 'd1', qty: 1.235)], [draft(unit: 'кг')]));
    expect((server.productBodies.single['is_weight'], server.productBodies.single['unit']), (true, 'кг'));
    expect(((server.sessionBodies.single['items'] as List).single as Map)['quantity_fact'], '1.235', reason: 'вес — три знака, как у ревизии');
    expect(((server.sessionBodies.single['items'] as List).single as Map)['product_id'], 'new1', reason: 'товар создан до акта: в первой позиции его id');
    expect(api.calls, ['POST api/main/products/create-manual/', 'POST api/main/inventory/sessions/'], reason: 'одна строка — вся в создании акта, lines/ не нужен');
  });

  test('повторная отправка тех же строк ничего не шлёт и не удваивает', () async {
    final data = payload([line('k1'), line('k2', sec: 1)]);
    await sender.send(data);
    final calls = api.calls.length;
    final r = await sender.send(data);
    expect(r.status, QsSendStatus.sent);
    expect((r.sentLines, r.sentDrafts), (0, 0));
    expect(api.calls, hasLength(calls), reason: 'всё уже принято — запросов нет');
    expect(server.totals['p1'], 2.0);
  });

  test('новые сканы после отправки уходят отдельной пачкой в тот же акт; старые не повторяются', () async {
    await sender.send(payload([line('k1')]));
    final r = await sender.send(payload([line('k1'), line('k2', sec: 9)]));
    expect(r.sentLines, 1);
    expect(server.batches, hasLength(1), reason: 'k1 ушла в создании акта, k2 — отдельной пачкой');
    expect(server.batches.last['session'], 'srv1');
    expect(server.totals['p1'], 2.0);
    expect(server.sessionKeys, hasLength(1), reason: 'акт заведён один раз');
  });

  test('пачки по 500: 1200 строк = 500 + 500 + 200, ключи разные', () async {
    final lines = [for (var i = 0; i < 1200; i++) line('k$i', product: 'p${i % 7}', sec: i)];
    final r = await sender.send(payload(lines));
    expect(r.status, QsSendStatus.sent);
    expect(server.batches.map((b) => (b['items'] as List).length), [500, 500, 199], reason: 'первая строка ушла в создании акта');
    expect(server.batchKeys.toSet(), hasLength(3));
    expect(r.sentLines, 1200);
  });

  test('ключ пачки детерминирован: тот же набор строк на другом экземпляре и с чистой базой — тот же ключ', () async {
    final lines = [for (var i = 0; i < 3; i++) line('k$i', sec: i)];
    await sender.send(payload(lines));
    final other = FakeServer();
    await ApiQuickStartSender(FakeApi(other.handle), AppDatabase(NativeDatabase.memory())).send(payload(lines.reversed.toList()));
    expect(other.batchKeys, server.batchKeys, reason: 'порядок строк в списке не важен: пачка собирается по времени и ключу');
  });

  test('обрыв на второй пачке: первая записана, повтор досылает только остальные теми же ключами', () async {
    final lines = [for (var i = 0; i < 1200; i++) line('k$i', sec: i)];
    server.failBatchAt = 1;
    final r1 = await sender.send(payload(lines));
    expect(r1.status, QsSendStatus.notConnected);
    expect(r1.sentLines, 501, reason: 'первая позиция (в акте) и первая пачка приняты и запомнены');
    final firstKeys = [...server.batchKeys];
    final r2 = await sender.send(payload(lines));
    expect(r2.status, QsSendStatus.sent);
    expect(r2.sentLines, 699);
    expect(server.batches.map((b) => (b['items'] as List).length), [500, 500, 199]);
    expect(server.totals['p1'], 1200.0, reason: 'ни одна строка не посчитана дважды');
    expect(server.batchKeys.sublist(firstKeys.length).first, isNot(firstKeys.first));
    expect(server.sessionKeys.toSet(), hasLength(1));
  });

  test('ответ потерян (пачка дошла): повтор идёт тем же ключом, сервер отвечает replayed и сумма не удваивается', () async {
    server.dropReply = true;
    final data = payload([line('k1', qty: 5), line('k2', qty: 1, sec: 1)]);
    final r1 = await sender.send(data);
    expect(r1.status, QsSendStatus.notConnected);
    final r2 = await sender.send(data);
    expect(r2.status, QsSendStatus.sent);
    expect(server.batchKeys.toSet(), hasLength(1), reason: 'оба раза один ключ пачки');
    expect(server.batchKeys, hasLength(2));
    expect(server.totals['p1'], 6.0);
  });

  test('без связи с самого начала: ничего не принято, строки остаются, потом уходят', () async {
    server = FakeServer();
    var online = false;
    api.handler = (m, p, b, h, q) async {
      if (!online) throw ApiException('Нет связи с сервером.');
      return server.handle(m, p, b, h, q);
    };
    final data = payload([line('k1')]);
    final r1 = await sender.send(data);
    expect((r1.status, r1.sentLines), (QsSendStatus.notConnected, 0));
    expect(await sender.loadProgress('S1'), isA<QsProgress>().having((p) => p.sentLines, 'sent', isEmpty).having((p) => p.serverSession, 'srv', isNull));
    online = true;
    final r2 = await sender.send(data);
    expect((r2.status, r2.sentLines), (QsSendStatus.sent, 1));
  });

  test('товар по этому штрихкоду уже заведён другим телефоном: берётся он, а не ошибка', () async {
    server.createProductError = ApiException('Штрихкод занят', status: 400);
    server.existing = [
      {'id': 'x9', 'barcode': '5000000000099'},
    ];
    final r = await sender.send(payload([line('k1', product: null, draft: 'd1')], [draft()]));
    expect(r.status, QsSendStatus.sent);
    expect(((server.sessionBodies.single['items'] as List).single as Map)['product_id'], 'x9');
    expect(api.calls, contains('GET api/main/products/barcode/5000000000099/'), reason: '2026-12-19: точный поиск по штрихкоду, не через список');
    expect(api.calls.where((c) => c.contains('products/list')), isEmpty);
  });

  test('отказ создания товара без совпадения: отправка прервана, строки не уходят, повтор возможен', () async {
    server.createProductError = ApiException('Нет прав', status: 403);
    final r = await sender.send(payload([line('k1', product: null, draft: 'd1')], [draft()]));
    expect(r.status, QsSendStatus.failed);
    expect(r.message, 'Нет прав');
    expect(server.batches, isEmpty);
    server.createProductError = null;
    final r2 = await sender.send(payload([line('k1', product: null, draft: 'd1')], [draft()]));
    expect(r2.status, QsSendStatus.sent);
  });

  test('товар из черновика создаётся один раз, даже если строк по нему несколько и отправка повторялась', () async {
    server.failBatchAt = 0;
    final data = payload([line('k1', product: null, draft: 'd1'), line('k2', product: null, draft: 'd1', sec: 1)], [draft()]);
    await sender.send(data);
    await sender.send(data);
    expect(server.productBodies, hasLength(1));
    expect(server.totals['new1'], 2.0);
  });

  test('409 inventory_not_draft: акт уже проведён — ошибка с текстом, следующая отправка заводит НОВЫЙ акт и досылает строки', () async {
    final data = payload([line('k1'), line('k2', sec: 1)]);
    server.linesError = ApiException('Акт уже проведён', status: 409, payload: {'code': 'inventory_not_draft'});
    final r1 = await sender.send(data);
    expect((r1.status, r1.message), (QsSendStatus.failed, 'Акт уже проведён'));
    server.linesError = null;
    final r2 = await sender.send(data);
    expect(r2.status, QsSendStatus.sent);
    expect(server.sessionKeys.toSet(), hasLength(2), reason: 'второй акт — другой ключ повтора');
    expect(server.batches, isEmpty, reason: 'k1 ушла в первом акте, k2 — первая позиция нового акта');
    expect(server.sessionBodies, hasLength(2));
    expect(((server.sessionBodies.last['items'] as List).single as Map)['counted_at'], t0.add(const Duration(seconds: 1)).toIso8601String());
    expect(server.totals['p1'], 2.0);
  });

  test('две одновременные отправки — один проход', () async {
    final data = payload([line('k1')]);
    final a = sender.send(data);
    final b = sender.send(data);
    expect(identical(a, b), isTrue);
    await a;
    expect(server.sessionBodies, hasLength(1));
  });

  test('убрать сессию с телефона стирает и прогресс отправки', () async {
    final s = session();
    final store = QsStore(db);
    await store.saveSession(s);
    await sender.send(payload([line('k1')]));
    expect(await db.getSetting(ApiQuickStartSender.progressKey('S1')), isNotEmpty);
    await store.deleteSession(s);
    expect(await db.getSetting(ApiQuickStartSender.progressKey('S1')) ?? '', isEmpty);
  });

  // ---------------------------------------------------------------- 2026-12-19: ответ сервера 19.12

  test('акт не создаётся с пустым items: первая позиция в теле создания, в lines/ её нет; остальные — пачкой', () async {
    final r = await sender.send(payload([line('k2', sec: 1), line('k1', qty: 4)]));
    expect(r.status, QsSendStatus.sent);
    expect(r.sentLines, 2);
    final first = (server.sessionBodies.single['items'] as List).single as Map;
    expect((first['product_id'], first['quantity_fact']), ('p1', '4.00'), reason: 'первая по времени (k1)');
    expect(((server.batches.single['items'] as List).single as Map)['quantity_fact'], '1.00');
    expect(server.totals['p1'], 5.0);
  });

  test('повтор после обрыва между созданием и записью прогресса: тот же ключ создания, позиция не удваивается', () async {
    final data = payload([line('k1', qty: 4), line('k2', qty: 1, sec: 1)]);
    // ответ на создание дошёл до сервера, но прогресс не записался (имитация: стираем его)
    await sender.send(payload([line('k1', qty: 4)]));
    await db.setSetting(ApiQuickStartSender.progressKey('S1'), '');
    final r = await sender.send(data);
    expect(r.status, QsSendStatus.sent);
    expect(server.sessionKeys.toSet(), hasLength(1), reason: 'тот же Idempotency-Key создания');
    expect(server.sessionBodies, hasLength(1), reason: 'сервер узнал ключ — второго акта нет');
    expect(server.totals['p1'], 5.0, reason: 'k1 учтена один раз: сервер повтор создания не применил');
    expect(((server.batches.single['items'] as List).single as Map)['quantity_fact'], '1.00', reason: 'k1 через lines/ не ушла');
  });

  test('полный повтор отправки после успеха: первая позиция не уходит второй раз через lines/', () async {
    final data = payload([line('k1', qty: 4), line('k2', qty: 1, sec: 1)]);
    await sender.send(data);
    final calls = api.calls.length;
    await sender.send(data);
    expect(api.calls, hasLength(calls));
    expect(server.totals['p1'], 5.0);
  });

  test('404 по штрихкоду: товара нет — берётся исходная ошибка (отправка прервана), строки не уходят', () async {
    server.createProductError = ApiException('Штрихкод занят', status: 400);
    final r = await sender.send(payload([line('k1', product: null, draft: 'd1')], [draft()]));
    expect(r.status, QsSendStatus.failed);
    expect(r.message, 'Штрихкод занят');
    expect(api.calls, contains('GET api/main/products/barcode/5000000000099/'));
    expect(server.sessionBodies, isEmpty);
  });

  test('штрихкод находится и по дополнительному штрихкоду товара: сервер сам отвечает на products/barcode/', () async {
    server.createProductError = ApiException('Штрихкод занят', status: 409);
    server.existing = [
      {'id': 'x1', 'barcode': '5000000000099'},
    ];
    final r = await sender.send(payload([line('k1', product: null, draft: 'd1')], [draft()]));
    expect(r.status, QsSendStatus.sent);
    expect(((server.sessionBodies.single['items'] as List).single as Map)['product_id'], 'x1');
  });

  test('выбран открытый черновик: акт не создаётся, все строки идут в него пачкой; номер сохраняется', () async {
    final r = await sender.send(QsPayload(session: session(), lines: [line('k1'), line('k2', sec: 1)], drafts: const [], targetSession: 'srv77'));
    expect(r.status, QsSendStatus.sent);
    expect(server.sessionBodies, isEmpty);
    expect(api.calls, ['POST api/main/inventory/sessions/srv77/lines/']);
    expect((server.batches.single['items'] as List), hasLength(2));
    expect(await sender.serverSessionOf('S1'), 'srv77');
    // позже выбор уже не действует: строки идут в тот же акт
    await sender.send(QsPayload(session: session(), lines: [line('k1'), line('k2', sec: 1), line('k3', sec: 2)], drafts: const [], targetSession: 'srv99'));
    expect(server.batches.last['session'], 'srv77');
  });

  test('список открытых черновиков: первый status=draft, у остальных статусов — пропуск; нет связи — пусто', () async {
    server.openActs = [
      {'id': 'a3', 'status': 'applied', 'number': '3'},
      {'id': 'a2', 'status': 'draft', 'number': '2', 'created_at': '2026-12-18T10:00:00Z', 'lines_count': 5},
      {'id': 'a1', 'status': 'draft', 'number': '1'},
    ];
    final list = await sender.openDrafts();
    expect(list.map((d) => d.id), ['a2', 'a1']);
    expect((list.first.number, list.first.date, list.first.lines), ('2', '2026-12-18', 5));
    expect(list.last.lines, isNull, reason: 'сервер число строк не дал — не показываем');
    api.handler = (m, p, b, h, q) async => throw ApiException('Нет связи с сервером.');
    expect(await sender.openDrafts(), isEmpty);
  });

  test('проведение: apply/ с allow_negative=false; после успеха акт закрыт — следующая отправка заводит новый, старые строки не шлются', () async {
    final data = payload([line('k1'), line('k2', sec: 1)]);
    await sender.send(data);
    final r = await sender.apply('srv1', sessionId: 'S1');
    expect(r.ok, isTrue);
    expect(server.applied, ['srv1']);
    expect(await sender.serverSessionOf('S1'), isNull);
    final again = await sender.send(payload([line('k1'), line('k2', sec: 1), line('k3', sec: 2)]));
    expect(again.sentLines, 1);
    expect(server.sessionBodies, hasLength(2));
    expect(server.totals['p1'], 3.0);
  });

  test('проведение: отказ сервера — ошибка с текстом, номер акта остаётся; потерянный ответ, но акт уже проведён — успех', () async {
    await sender.send(payload([line('k1')]));
    server.applyError = ApiException('Нет прав', status: 403);
    final bad = await sender.apply('srv1', sessionId: 'S1');
    expect((bad.ok, bad.message), (false, 'Нет прав'));
    expect(await sender.serverSessionOf('S1'), 'srv1');
    server.applyError = ApiException('Нет связи с сервером.');
    server.appliedOnServer = true;
    expect((await sender.apply('srv1', sessionId: 'S1')).ok, isTrue);
  });

  // ---------------------------------------------------------------- 2026-12-19: аудит 19.12, п. 1 (пачка «в пути»)

  test('потерян ответ + новый скан: старые строки не уходят второй раз с другим ключом (пачка «в пути» уходит как была)', () async {
    server.dropReply = true; // пачка k2+k3 дошла до сервера, ответ потерян
    final l1 = line('k1', qty: 1);
    final l2 = line('k2', qty: 2, sec: 1);
    final l3 = line('k3', qty: 4, sec: 2);
    final r1 = await sender.send(payload([l1, l2, l3]));
    expect(r1.status, QsSendStatus.notConnected);
    expect(await sender.sentLineKeys('S1'), {'k1', 'k2', 'k3'}, reason: 'k2 и k3 могли дойти — считаются отправленными (убрать нельзя)');
    // кассир доснял товар и нажал «Отправить» снова: состав пачки теперь другой (k2+k3+k4)
    final l4 = line('k4', qty: 8, sec: 3);
    final r2 = await sender.send(payload([l1, l2, l3, l4]));
    expect(r2.status, QsSendStatus.sent);
    expect(server.batchKeys, hasLength(3));
    expect(server.batchKeys[1], server.batchKeys[0], reason: 'сначала досылается пачка «в пути» тем же ключом');
    expect(server.batchKeys[2], isNot(server.batchKeys[0]), reason: 'новая строка — отдельная пачка со своим ключом');
    expect(server.totals['p1'], 15.0, reason: '1+2+4+8: старые строки учтены один раз, новая тоже');
    expect(((server.batches.last['items'] as List).single as Map)['quantity_fact'], '8.00');
    expect((await sender.loadProgress('S1')).flight, isNull);
  });

  test('потерян ответ на создание акта + первую строку убрали: повтор шлёт сохранённое тело с тем же ключом, вторая строка не теряется', () async {
    server.dropCreateReply = true;
    final l1 = line('k1', qty: 1);
    final l2 = line('k2', qty: 2, sec: 1);
    final r1 = await sender.send(payload([l1, l2]));
    expect(r1.status, QsSendStatus.notConnected);
    expect(server.sessionBodies, hasLength(1));
    // k1 уже на сервере (создание дошло), а из списка строк её убрали: прежний код собрал бы новое тело (k2) под тем же ключом — сервер отдал бы старый акт,
    // а k2 осталась бы «отправленной» без записи
    final r2 = await sender.send(payload([l2]));
    expect(r2.status, QsSendStatus.sent);
    expect(server.sessionKeys.toSet(), hasLength(1));
    expect(server.sessionBodies, hasLength(1), reason: 'второго акта нет');
    expect(((server.sessionBodies.single['items'] as List).single as Map)['quantity_fact'], '1.00', reason: 'ушло сохранённое тело первой позиции');
    expect(server.totals['p1'], 3.0, reason: 'k1 один раз (в акте), k2 один раз (пачкой)');
    expect(((server.batches.single['items'] as List).single as Map)['quantity_fact'], '2.00');
    expect((await sender.loadProgress('S1')).create, isNull);
  });

  test('«в пути» переживает перезапуск: прогресс читается из настроек вместе с телом и ключом', () async {
    server.dropReply = true;
    await sender.send(payload([line('k1'), line('k2', sec: 1)]));
    final restored = ApiQuickStartSender(api, db); // другой экземпляр, та же база телефона
    final f = (await restored.loadProgress('S1')).flight!;
    expect(f.lineKeys, ['k2']);
    expect(f.session, 'srv1');
    expect(f.key, server.batchKeys.single);
    expect((f.items.single)['quantity_fact'], '1.00');
    final r = await restored.send(payload([line('k1'), line('k2', sec: 1), line('k3', sec: 2)]));
    expect(r.status, QsSendStatus.sent);
    expect(server.totals['p1'], 3.0);
  });

  test('явный отказ сервера (400) снимает «в пути»: сервер ничего не записал, строки уходят заново; обрыв оставляет', () async {
    server.linesError = ApiException('Неверное количество', status: 400);
    final r1 = await sender.send(payload([line('k1'), line('k2', sec: 1)]));
    expect(r1.status, QsSendStatus.failed);
    expect((await sender.loadProgress('S1')).flight, isNull);
    expect(await sender.sentLineKeys('S1'), {'k1'}, reason: 'k2 не отправлена — её можно убрать или исправить');
    server.linesError = null;
    final r2 = await sender.send(payload([line('k1'), line('k2', sec: 1)]));
    expect(r2.status, QsSendStatus.sent);
    expect(server.totals['p1'], 2.0);
  });

  test('проведение с пачкой «в пути» отказывает: сначала дослать', () async {
    server.dropReply = true;
    await sender.send(payload([line('k1'), line('k2', sec: 1)]));
    final r = await sender.apply('srv1', sessionId: 'S1');
    expect(r.ok, isFalse);
    expect(server.applied, isEmpty);
    await sender.send(payload([line('k1'), line('k2', sec: 1)]));
    expect((await sender.apply('srv1', sessionId: 'S1')).ok, isTrue);
  });

  test('старый прогресс без «в пути» читается как раньше', () async {
    await db.setSetting(ApiQuickStartSender.progressKey('S1'), jsonEncode({'s': 'srv1', 'g': 0, 'd': {}, 'l': ['k1']}));
    final p = await sender.loadProgress('S1');
    expect((p.serverSession, p.flight, p.create), ('srv1', null, null));
    expect(p.knownLines, {'k1'});
  });

  // ---------------------------------------------------------------- 2026-12-19: аудит 19.12, п. 9 (серверные ошибки на 5 языках)

  test('«Сервер не вернул номер акта»: сообщение на языке приложения (ru по умолчанию)', () async {
    api.handler = (m, p, b, h, q) async => m == 'POST' && p == 'api/main/inventory/sessions/' ? <String, dynamic>{} : server.handle(m, p, b, h, q);
    addTearDown(() => ApiText.l = null);
    final expected = {
      'ru': 'Сервер не вернул номер акта ревизии.',
      'ky': 'Сервер ревизия актынын номерин кайтарган жок.',
      'uz': 'Server taftish aktining raqamini qaytarmadi.',
      'en': 'The server did not return the stocktake act number.',
      'tr': 'Sunucu sayım belgesi numarasını döndürmedi.',
    };
    for (final e in expected.entries) {
      ApiText.l = e.key == 'ru' ? null : lookupAppLocalizations(Locale(e.key));
      await db.setSetting(ApiQuickStartSender.progressKey('S1'), ''); // свежий прогресс на каждый язык
      final r = await ApiQuickStartSender(api, db).send(payload([line('k1')]));
      expect(r.status, QsSendStatus.failed, reason: e.key);
      expect(r.message, e.value, reason: e.key);
    }
  });

  test('«Сервер не вернул номер товара»: сообщение на языке приложения', () async {
    api.handler = (m, p, b, h, q) async => m == 'POST' && p == 'api/main/products/create-manual/' ? <String, dynamic>{} : server.handle(m, p, b, h, q);
    addTearDown(() => ApiText.l = null);
    ApiText.l = lookupAppLocalizations(const Locale('en'));
    final r = await sender.send(payload([line('k1', product: null, draft: 'd1')], [draft()]));
    expect(r.message, 'The server did not return the product number.');
    ApiText.l = lookupAppLocalizations(const Locale('ky'));
    final r2 = await ApiQuickStartSender(api, db).send(payload([line('k1', product: null, draft: 'd1')], [draft()]));
    expect(r2.message, 'Сервер товардын номерин кайтарган жок.');
  });
}
