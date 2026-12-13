// 2026-12-13 («Мобилка без интернета: товары через ПК»): выбор пути сохранения (сервер / ПК), отправка товара ПК и статус операции, плашка
// «Нет интернета — товар сохранён на ПК «Имя»». Сеть и ПК подставные (KassaLink с подставным транспортом), база в памяти.
import 'dart:convert';

import 'package:drift/native.dart';
import 'package:flutter/material.dart';
import 'package:flutter_localizations/flutter_localizations.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_riverpod/misc.dart' show Override;
import 'package:flutter_test/flutter_test.dart';
import 'package:nurmarket/core/api/api_client.dart';
import 'package:nurmarket/core/api/session_store.dart';
import 'package:nurmarket/core/db/database.dart';
import 'package:nurmarket/core/link/kassa_link.dart';
import 'package:nurmarket/core/link/pc_products.dart';
import 'package:nurmarket/core/providers.dart';
import 'package:nurmarket/core/theme/theme.dart';
import 'package:nurmarket/features/admin/new_item.dart';
import 'package:nurmarket/features/admin/pc_saved_dialog.dart';
import 'package:nurmarket/l10n/app_localizations.dart';

const _key = 'AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8';
const _qr = 'nurmarket-link:v1?d=KASSA-1&h=192.168.1.20&p=47830&k=$_key&n=%D0%9E%D1%81%D0%BD%D0%BE%D0%B2%D0%BD%D0%B0%D1%8F&c=1a2b3c4d';
const _opId = 'AbCdEfGhIjKlMnOpQrStUv';

/// Подставной «ПК»: отвечает на hello, product_put и product_status; ответ задаёт тест.
class _Pc {
  final store = MemoryKassaLinkStore();
  final requests = <Map<String, dynamic>>[];
  bool netDown = false;
  String? helloKind; // kind в ответе hello: owner — программа владельца
  Map<String, dynamic> Function(String op, Map<String, dynamic> body) answer = (op, body) => {'ok': true, 'code': 'ok'};
  late KassaLink link;
  late PcProductTracker tracker;
  DateTime now = DateTime.utc(2026, 12, 13, 10);

  _Pc() {
    link = KassaLink(
      store: store,
      clock: () => now,
      retryEvery: const Duration(milliseconds: 20),
      subnets: () async => <String>[],
      transport: (host, port, line, connect, reply) async {
        if (netDown) throw const KassaNetException('socket');
        final req = jsonDecode(line) as Map<String, dynamic>;
        requests.add(req);
        final op = req['op'] as String;
        final body = jsonDecode(req['body'] as String) as Map<String, dynamic>;
        if (op == 'hello') return jsonEncode({'ok': true, 'code': 'ok', 'kassa': 'Касса Бакыта', 'company': '1a2b3c4d', 'shift_open': true, if (helloKind != null) 'kind': helloKind});
        return jsonEncode(answer(op, body));
      },
    );
    tracker = PcProductTracker(link: link, store: store, clock: () => now);
  }

  Future<void> pair() async => expect(await link.pairFromQr(_qr), KassaLinkStatus.online);

  List<Map<String, dynamic>> bodies(String op) => [for (final r in requests.where((r) => r['op'] == op)) jsonDecode(r['body'] as String) as Map<String, dynamic>];
}

PcProduct _product({String opId = _opId, String barcode = '4601234567890'}) => PcProduct(opId: opId, name: 'Сахар 1 кг', price: 95.5, barcode: barcode, purchasePrice: 80, quantity: 10);

Map<String, dynamic> _queued(String state, {String error = '', String productId = ''}) => {
  'ok': true,
  'code': 'queued',
  'op_id': _opId,
  'state': state,
  if (error.isNotEmpty) 'error': error,
  if (productId.isNotEmpty) 'product_id': productId,
};

class _Fixed extends SessionController {
  final Session s;
  _Fixed(this.s);
  @override
  Session? build() => s;
}

const _owner = Session(email: 'o@x.kg', access: 'a', refresh: 'r', userId: 'u2', userName: 'Бакыт О.', role: 'owner', isOwner: true, companyName: 'Нур', cashboxId: 'b', cashboxName: 'Касса 1');

class _Api extends ApiClient {
  _Api(this.handler) : super(SessionStore()) {
    attach(const Session(email: 'a@b.kg', access: 'a', refresh: 'r', userId: 'u1', cashboxId: 'box1', cashboxName: 'Касса'));
  }
  final Future<dynamic> Function(String m, String p, Object? b) handler;
  final calls = <String>[];
  @override
  Future<dynamic> get(String path, {Map<String, dynamic>? query, Duration? timeout}) {
    calls.add('GET $path');
    return handler('GET', path, null);
  }

  @override
  Future<dynamic> post(String path, {Object? body, Map<String, String>? headers, Duration? timeout}) {
    calls.add('POST $path');
    return handler('POST', path, body);
  }

  @override
  Future<dynamic> patch(String path, {Object? body}) {
    calls.add('PATCH $path');
    return handler('PATCH', path, body);
  }
}

Widget _app(Widget home, {String lang = 'ru', List<Override> overrides = const []}) => ProviderScope(
  overrides: overrides,
  child: MaterialApp(
    theme: buildTheme(dark: false),
    locale: Locale(lang),
    supportedLocales: AppLocalizations.supportedLocales,
    localizationsDelegates: const [AppLocalizations.delegate, GlobalMaterialLocalizations.delegate, GlobalWidgetsLocalizations.delegate, GlobalCupertinoLocalizations.delegate],
    home: Scaffold(body: home),
  ),
);

void main() {
  group('выбор пути сохранения', () {
    test('начало: сервера нет и ПК сопряжён — сразу ПК; иначе сервер', () {
      expect(ProductSavePolicy.first(serverKnownOffline: true, pcPaired: true, eligible: true), ProductSavePath.pc);
      expect(ProductSavePolicy.first(serverKnownOffline: false, pcPaired: true, eligible: true), ProductSavePath.server, reason: 'интернет есть — как раньше');
      expect(ProductSavePolicy.first(serverKnownOffline: true, pcPaired: false, eligible: true), ProductSavePath.server, reason: 'ПК не подключён — как раньше');
      expect(ProductSavePolicy.first(serverKnownOffline: true, pcPaired: true, eligible: false), ProductSavePath.server, reason: 'одежда/поставщик/упаковка через ПК не идут');
    });

    test('после неудачи: нет ответа сервера → ПК; отказ сервера по существу → нет', () {
      bool f({int? status, bool timedOut = false, bool hasBarcode = false, bool paired = true, bool eligible = true}) =>
          ProductSavePolicy.fallbackToPc(status: status, timedOut: timedOut, hasBarcode: hasBarcode, pcPaired: paired, eligible: eligible);
      expect(f(status: null), isTrue, reason: 'нет связи');
      expect(f(status: 502), isTrue);
      expect(f(status: 503), isTrue);
      expect(f(status: 504), isTrue);
      expect(f(status: 522), isTrue);
      expect(f(status: 408), isTrue);
      expect(f(status: 400), isFalse, reason: 'сервер отказал — штрихкод занят и т. п.');
      expect(f(status: 403), isFalse);
      expect(f(status: 409), isFalse);
      expect(f(status: 500), isFalse, reason: 'сервер жив, но ответил ошибкой — не обходим');
      expect(f(status: null, timedOut: true, hasBarcode: false), isFalse, reason: 'тайм-аут без штрихкода: товар мог уже создаться на сервере');
      expect(f(status: null, timedOut: true, hasBarcode: true), isTrue, reason: 'по штрихкоду ПК найдёт уже созданный');
      expect(f(status: null, paired: false), isFalse);
      expect(f(status: null, eligible: false), isFalse);
    });

    test('тело product_put: только заполненное; номер операции и тип', () {
      final body = PcProduct(
        opId: _opId,
        name: ' Сахар ',
        price: 95.5,
        barcode: ' 4601234567890 ',
        altBarcodes: const [(barcode: '4601234567891', name: 'Мешок', quantity: 25)],
        purchasePrice: 80,
        wholesalePrice: 0,
        unit: 'кг',
        isWeight: true,
        plu: 12,
        category: ' Бакалея ',
        quantity: 10,
      ).toBody();
      expect(body['op_id'], _opId);
      expect(body['name'], 'Сахар');
      expect(body['barcode'], '4601234567890');
      expect(body['alt_barcodes'], [
        {'barcode': '4601234567891', 'name': 'Мешок', 'quantity': 25.0},
      ]);
      expect(body['purchase_price'], 80);
      expect(body.containsKey('wholesale_price'), isFalse, reason: 'ноль не отправляется');
      expect(body['is_weight'], isTrue);
      expect(body['plu'], 12);
      expect(body['category'], 'Бакалея');
      expect(body.containsKey('brand'), isFalse);
      expect(body['kind'], 'product');
      expect(body['quantity'], 0, reason: '2026-12-13: ПК не принимает начальный остаток (invalid:1) — всегда 0, даже если задано 10');
      expect(utf8.encode(jsonEncode(body)).length, lessThan(KassaProtocol.maxLine));
    });
  });

  group('товар → ПК', () {
    test('hello программы владельца (kind=owner) — телефон знает, что смены там нет; касса — как раньше', () async {
      final owner = _Pc()..helloKind = 'owner';
      await owner.pair();
      expect(owner.link.peerIsOwner, isTrue);
      expect(owner.link.kassaName, 'Касса Бакыта');
      final till = _Pc();
      await till.pair();
      expect(till.link.peerIsOwner, isFalse);
      expect(till.link.shiftOpen, isTrue);
    });

    test('принят: операция сохранена, имя ПК из hello; после перезапуска приложения помнится', () async {
      final pc = _Pc();
      await pc.pair();
      pc.answer = (op, body) => _queued('queued');
      final res = await pc.tracker.send(_product());
      expect(res.kind, PcSendKind.accepted);
      expect(res.op!.state, PcOpState.queued);
      expect(res.op!.pcName, 'Касса Бакыта');
      final sent = pc.bodies('product_put').single;
      expect(sent['op_id'], _opId);
      expect(sent['name'], 'Сахар 1 кг');
      expect(sent['barcode'], '4601234567890');
      expect(sent['price'], 95.5);
      // «перезапуск»: новый трекер читает то же хранилище
      final again = PcProductTracker(link: pc.link, store: pc.store, clock: () => pc.now);
      await again.ensureLoaded();
      expect(again.ops.single.opId, _opId);
      expect(again.ops.single.name, 'Сахар 1 кг');
      expect(again.hasOpen, isTrue);
    });

    test('повтор «Сохранить» с тем же номером: одна операция, статус обновлён', () async {
      final pc = _Pc();
      await pc.pair();
      pc.answer = (op, body) => _queued('queued');
      await pc.tracker.send(_product());
      pc.answer = (op, body) => {..._queued('sent', productId: 'srv-1'), 'code': 'duplicate'};
      final res = await pc.tracker.send(_product());
      expect(res.accepted, isTrue);
      expect(pc.tracker.ops, hasLength(1));
      expect(pc.tracker.ops.single.state, PcOpState.sent);
      expect(pc.tracker.ops.single.productId, 'srv-1');
      expect(pc.bodies('product_put').map((b) => b['op_id']).toSet(), {_opId}, reason: 'номер операции один и тот же');
    });

    test('«штрихкод уже есть» и ошибка полей: показываем текст ПК, товар не принят', () async {
      final pc = _Pc();
      await pc.pair();
      pc.answer = (op, body) => {'ok': false, 'code': 'exists', 'msg': 'Товар с таким штрихкодом уже есть: «Сахар Бишкек».'};
      var res = await pc.tracker.send(_product());
      expect(res.kind, PcSendKind.exists);
      expect(res.message, contains('Сахар Бишкек'));
      pc.answer = (op, body) => {'ok': false, 'code': 'bad_request', 'msg': 'Укажите цену продажи больше нуля.', 'invalid': '1'};
      res = await pc.tracker.send(_product());
      expect(res.kind, PcSendKind.rejected);
      expect(res.message, 'Укажите цену продажи больше нуля.');
      expect(pc.tracker.ops, isEmpty);
    });

    test('ПК не отвечает, не сопряжён, старая версия программы или отключил телефон — «недоступен»', () async {
      final unpaired = _Pc();
      expect((await unpaired.tracker.send(_product())).kind, PcSendKind.unavailable);

      final pc = _Pc();
      await pc.pair();
      pc.netDown = true;
      expect((await pc.tracker.send(_product())).kind, PcSendKind.unavailable, reason: 'ПК не в сети');
      pc.netDown = false;
      pc.answer = (op, body) => {'ok': false, 'code': 'bad_request', 'msg': 'Операция не поддерживается этой кассой.'};
      expect((await pc.tracker.send(_product())).kind, PcSendKind.unavailable, reason: 'старая версия: признака invalid нет');
      pc.answer = (op, body) => {'ok': false, 'code': 'revoked', 'msg': 'Телефон отключён'};
      expect((await pc.tracker.send(_product())).kind, PcSendKind.unavailable);
      expect(pc.tracker.ops, isEmpty);
    });

    test('статус: ждёт → отправлено (счётчик для обновления каталога), отказ с текстом, убрали из «Неотправленного»', () async {
      final pc = _Pc();
      await pc.pair();
      pc.answer = (op, body) => _queued('queued');
      await pc.tracker.send(_product());
      await pc.tracker.send(_product(opId: 'ZyXwVuTsRqPoNmLkJiHgFe', barcode: ''));
      await pc.tracker.send(_product(opId: 'QqQqQqQqQqQqQqQqQqQqQq', barcode: '4601234567899'));
      pc.answer = (op, body) {
        expect(op, 'product_status');
        return switch (body['op_id']) {
          _opId => {'ok': true, 'code': 'ok', 'op_id': _opId, 'state': 'sent', 'product_id': 'srv-9'},
          'ZyXwVuTsRqPoNmLkJiHgFe' => {'ok': true, 'code': 'ok', 'state': 'failed', 'error': 'Штрихкод занят'},
          _ => {'ok': false, 'code': 'not_found', 'state': 'unknown'},
        };
      };
      expect(await pc.tracker.refresh(), 1, reason: 'один товар стал «отправлен»');
      PcProductOp op(String id) => pc.tracker.ops.firstWhere((o) => o.opId == id);
      expect(op(_opId).state, PcOpState.sent);
      expect(op(_opId).productId, 'srv-9');
      expect(op('ZyXwVuTsRqPoNmLkJiHgFe').state, PcOpState.failed);
      expect(op('ZyXwVuTsRqPoNmLkJiHgFe').error, 'Штрихкод занят');
      expect(op('QqQqQqQqQqQqQqQqQqQqQq').state, PcOpState.unknown);
      // завершённые больше не опрашиваются; отказанный — ещё да (на ПК его могут исправить)
      pc.requests.clear();
      await pc.tracker.refresh();
      expect(pc.bodies('product_status').map((b) => b['op_id']).toList(), ['ZyXwVuTsRqPoNmLkJiHgFe']);
    });

    test('ПК не в сети при опросе: статусы прежние, ошибки нет', () async {
      final pc = _Pc();
      await pc.pair();
      pc.answer = (op, body) => _queued('queued');
      await pc.tracker.send(_product());
      pc.netDown = true;
      expect(await pc.tracker.refresh(), 0);
      expect(pc.tracker.ops.single.state, PcOpState.queued);
    });

    test('смена аккаунта забывает операции; «убрать» убирает одну', () async {
      final pc = _Pc();
      await pc.pair();
      pc.answer = (op, body) => _queued('queued');
      await pc.tracker.send(_product());
      await pc.tracker.dismiss(_opId);
      expect(pc.tracker.ops, isEmpty);
      await pc.tracker.send(_product());
      await pc.tracker.forgetAccount();
      expect(pc.tracker.ops, isEmpty);
      final again = PcProductTracker(link: pc.link, store: pc.store, clock: () => pc.now);
      await again.ensureLoaded();
      expect(again.ops, isEmpty);
    });

    test('завершённые старше недели забываются, число операций ограничено', () async {
      final pc = _Pc();
      await pc.pair();
      pc.answer = (op, body) => _queued('sent', productId: 'x');
      await pc.tracker.send(_product());
      pc.now = pc.now.add(const Duration(days: 8));
      pc.answer = (op, body) => _queued('queued');
      await pc.tracker.send(_product(opId: 'NewNewNewNewNewNewNewNe'));
      expect(pc.tracker.ops.map((o) => o.opId), ['NewNewNewNewNewNewNewNe']);
    });
  });

  group('плашка и экраны', () {
    testWidgets('плашка: «Нет интернета — товар сохранён на ПК «Имя»…», статус, «Проверить статус» подтягивает «отправлено»', (t) async {
      final pc = _Pc();
      await pc.pair();
      pc.answer = (op, body) => _queued('queued');
      final res = await pc.tracker.send(_product());
      await t.pumpWidget(_app(Builder(builder: (c) => TextButton(onPressed: () => showPcSavedDialog(c, op: res.op!, photosSkipped: true, tracker: pc.tracker), child: const Text('open')))));
      await t.tap(find.text('open'));
      await t.pumpAndSettle();
      expect(find.text('Нет интернета — товар сохранён на ПК «Касса Бакыта». Он отправится на сервер, когда у ПК появится интернет.'), findsOneWidget);
      expect(find.text('Статус: ждёт отправки на сервер'), findsOneWidget);
      expect(find.textContaining('Фото через ПК не передаются'), findsOneWidget);
      pc.answer = (op, body) => {'ok': true, 'code': 'ok', 'state': 'sent', 'product_id': 'srv-1'};
      await t.tap(find.text('Проверить статус'));
      await t.pumpAndSettle();
      expect(find.text('Статус: отправлено на сервер'), findsOneWidget);
      await t.tap(find.byKey(const Key('pcSavedDone')));
      await t.pumpAndSettle();
      expect(find.byKey(const Key('pcSavedBanner')), findsNothing);
    });

    testWidgets('плашка: ПК не ответил на проверку — «нет связи с ПК», статус прежний', (t) async {
      final pc = _Pc();
      await pc.pair();
      pc.answer = (op, body) => _queued('queued');
      final res = await pc.tracker.send(_product());
      await t.pumpWidget(_app(PcSavedDialog(opId: _opId, first: res.op!, tracker: pc.tracker)));
      pc.netDown = true;
      await t.tap(find.text('Проверить статус'));
      await t.pumpAndSettle();
      expect(find.byKey(const Key('pcSavedNoLink')), findsOneWidget);
      expect(find.text('Статус: ждёт отправки на сервер'), findsOneWidget);
    });

    testWidgets('плашка: сервер не принял — текст причины и подсказка про «Неотправленное» на ПК; на 5 языках без пустых строк', (t) async {
      final pc = _Pc();
      await pc.pair();
      pc.answer = (op, body) => _queued('failed', error: 'Штрихкод занят');
      final res = await pc.tracker.send(_product());
      for (final lang in ['ru', 'ky', 'en', 'tr', 'uz']) {
        await t.pumpWidget(_app(PcSavedDialog(opId: _opId, first: res.op!, tracker: pc.tracker), lang: lang));
        await t.pumpAndSettle();
        final banner = (t.widget(find.byKey(const Key('pcSavedBanner'))) as Text).data!;
        expect(banner, contains('Касса Бакыта'), reason: lang);
        final status = (t.widget(find.byKey(const Key('pcSavedStatus'))) as Text).data!;
        expect(status, contains('Штрихкод занят'), reason: lang);
      }
    });

    testWidgets('раздел «Товары через ПК» на экране связи: операции и статусы; убрать отправленное', (t) async {
      final pc = _Pc();
      await pc.pair();
      pc.answer = (op, body) => _queued('sent', productId: 'srv-1');
      await pc.tracker.send(_product());
      await t.pumpWidget(_app(SingleChildScrollView(child: PcOpsPanel(tracker: pc.tracker))));
      expect(find.text('Товары через ПК'), findsOneWidget);
      expect(find.text('Сахар 1 кг'), findsOneWidget);
      expect(find.text('Статус: отправлено на сервер'), findsOneWidget);
      await t.tap(find.byIcon(Icons.close_rounded));
      await t.pumpAndSettle();
      expect(find.text('Товары через ПК'), findsNothing, reason: 'список пуст — раздела нет');
    });
  });

  group('экран «Новый товар»', () {
    late AppDatabase db;
    late PcProductTracker saved;
    setUp(() {
      db = AppDatabase(NativeDatabase.memory());
      saved = PcProductTracker.instance;
    });
    tearDown(() async {
      PcProductTracker.instance = saved;
      await db.close();
    });

    Future<void> fill(WidgetTester t) async {
      final fields = find.byType(TextField);
      await t.enterText(fields.at(1), 'Сигареты Тест'); // 0 — штрихкод, 1 — название
      await t.enterText(fields.at(4), '150'); // закупка
      await t.enterText(fields.at(5), '200'); // розница
      await t.pump();
    }

    Future<void> tapSave(WidgetTester t) async {
      final save = find.widgetWithText(FilledButton, 'Сохранить');
      await t.scrollUntilVisible(save, 300, scrollable: find.byType(Scrollable).first);
      await t.pumpAndSettle();
      await t.tap(save);
      await t.pumpAndSettle();
    }

    Future<_Api> mount(WidgetTester t, {required Future<dynamic> Function(String m, String p, Object? b) server, bool serverKnownOffline = false}) async {
      t.view.physicalSize = const Size(720, 1800);
      t.view.devicePixelRatio = 2.0;
      addTearDown(() {
        t.view.resetPhysicalSize();
        t.view.resetDevicePixelRatio();
      });
      final api = _Api((m, p, b) async {
        if (m == 'GET' && p.contains('suppliers')) return <dynamic>[];
        if (m == 'GET' && p.contains('products/list')) return {'results': <dynamic>[]};
        return server(m, p, b);
      });
      if (serverKnownOffline) api.link.value = const LinkStatus(offline: true);
      await t.pumpWidget(_app(const NewItemScreen(), overrides: [databaseProvider.overrideWithValue(db), apiProvider.overrideWithValue(api), sessionProvider.overrideWith(() => _Fixed(_owner))]));
      await t.pumpAndSettle();
      return api;
    }

    testWidgets('сервер не отвечает (нет связи), ПК сопряжён → товар уходит на ПК, плашка с именем ПК, экран закрыт', (t) async {
      final pc = _Pc();
      await pc.pair();
      pc.answer = (op, body) => _queued('queued');
      PcProductTracker.instance = pc.tracker;
      final api = await mount(t, server: (m, p, b) async => throw ApiException('Нет связи с сервером.'));
      await fill(t);
      await tapSave(t);
      expect(api.calls.where((c) => c.startsWith('POST') && c.contains('create-manual')), isNotEmpty, reason: 'сначала пробуем сервер');
      final sent = pc.bodies('product_put').single;
      expect(sent['name'], 'Сигареты Тест');
      expect(sent['price'], 200);
      expect(sent['purchase_price'], 150);
      expect(sent['kind'], 'product');
      expect(find.text('Нет интернета — товар сохранён на ПК «Касса Бакыта». Он отправится на сервер, когда у ПК появится интернет.'), findsOneWidget);
      await t.tap(find.byKey(const Key('pcSavedDone')));
      await t.pumpAndSettle();
      expect(find.byType(NewItemScreen), findsNothing, reason: 'после «Готово» экран закрыт без вопроса «выйти без сохранения»');
      expect(pc.tracker.ops.single.name, 'Сигареты Тест');
    });

    testWidgets('нет интернета, ПК сопряжён: поле остатка закрыто, подсказка «добавите приходом», на ПК уходит quantity 0', (t) async {
      final pc = _Pc();
      await pc.pair();
      pc.answer = (op, body) => _queued('queued');
      PcProductTracker.instance = pc.tracker;
      await mount(t, server: (m, p, b) async => throw ApiException('Нет связи с сервером.'), serverKnownOffline: true);
      expect(find.byKey(const Key('newItemQtyPcHint')), findsOneWidget);
      expect(find.text('Остаток добавите приходом, когда появится интернет.'), findsOneWidget);
      expect(t.widget<TextField>(find.byKey(const Key('newItemQty'))).enabled, isFalse);
      await fill(t);
      await tapSave(t);
      expect(pc.bodies('product_put').single['quantity'], 0);
    });

    testWidgets('интернет есть: поле остатка доступно, подсказки нет', (t) async {
      final pc = _Pc();
      await pc.pair();
      PcProductTracker.instance = pc.tracker;
      await mount(t, server: (m, p, b) async => <String, dynamic>{});
      expect(find.byKey(const Key('newItemQtyPcHint')), findsNothing);
      expect(t.widget<TextField>(find.byKey(const Key('newItemQty'))).enabled, isTrue);
    });

    testWidgets('сервер не ответил при введённом остатке → на ПК quantity 0, в плашке пояснение про приход', (t) async {
      final pc = _Pc();
      await pc.pair();
      pc.answer = (op, body) => _queued('queued');
      PcProductTracker.instance = pc.tracker;
      await mount(t, server: (m, p, b) async => throw ApiException('Нет связи с сервером.'));
      await fill(t);
      await t.enterText(find.byKey(const Key('newItemQty')), '7');
      await t.pump();
      await tapSave(t);
      expect(pc.bodies('product_put').single['quantity'], 0);
      expect(find.byKey(const Key('pcSavedQtySkipped')), findsOneWidget);
    });

    testWidgets('по последнему запросу интернета нет → сервер даже не пробуем, сразу ПК', (t) async {
      final pc = _Pc();
      await pc.pair();
      pc.answer = (op, body) => _queued('queued');
      PcProductTracker.instance = pc.tracker;
      final api = await mount(t, server: (m, p, b) async => throw ApiException('Нет связи с сервером.'), serverKnownOffline: true);
      await fill(t);
      await tapSave(t);
      expect(api.calls.where((c) => c.startsWith('POST')), isEmpty, reason: 'без 10 секунд ожидания сервера');
      expect(pc.bodies('product_put'), hasLength(1));
      expect(find.byKey(const Key('pcSavedBanner')), findsOneWidget);
    });

    testWidgets('сервер не отвечает, ПК не подключён → как раньше: ошибка сервера, экран остаётся', (t) async {
      final pc = _Pc(); // не сопряжён
      PcProductTracker.instance = pc.tracker;
      await mount(t, server: (m, p, b) async => throw ApiException('Нет связи с сервером.'));
      await fill(t);
      await tapSave(t);
      expect(find.text('Нет связи с сервером.'), findsWidgets);
      expect(find.byKey(const Key('pcSavedBanner')), findsNothing);
      expect(find.byType(NewItemScreen), findsOneWidget);
      expect(pc.requests, isEmpty);
    });

    testWidgets('ПК сопряжён, но не отвечает → ошибка сервера как раньше', (t) async {
      final pc = _Pc();
      await pc.pair();
      pc.netDown = true;
      PcProductTracker.instance = pc.tracker;
      await mount(t, server: (m, p, b) async => throw ApiException('Нет связи с сервером.'));
      await fill(t);
      await tapSave(t);
      expect(find.text('Нет связи с сервером.'), findsWidgets);
      expect(find.byKey(const Key('pcSavedBanner')), findsNothing);
    });

    testWidgets('сервер отказал по существу (штрихкод занят) → через ПК не обходим', (t) async {
      final pc = _Pc();
      await pc.pair();
      pc.answer = (op, body) => _queued('queued');
      PcProductTracker.instance = pc.tracker;
      await mount(t, server: (m, p, b) async => throw ApiException('Товар с таким штрихкодом уже есть', status: 400));
      await fill(t);
      await tapSave(t);
      expect(pc.bodies('product_put'), isEmpty);
      expect(find.text('Товар с таким штрихкодом уже есть'), findsWidgets);
    });

    testWidgets('интернет есть → товар на сервере, ПК не трогается', (t) async {
      final pc = _Pc();
      await pc.pair();
      PcProductTracker.instance = pc.tracker;
      final api = await mount(t, server: (m, p, b) async => m == 'POST' ? {'id': 'n1'} : <String, dynamic>{});
      await fill(t);
      await tapSave(t);
      expect(api.calls.where((c) => c.contains('create-manual')), hasLength(1));
      expect(pc.bodies('product_put'), isEmpty);
      expect(find.byKey(const Key('pcSavedBanner')), findsNothing);
    });

    testWidgets('ПК отказал: штрихкод уже есть на ПК → показан текст ПК, сохранение не прошло', (t) async {
      final pc = _Pc();
      await pc.pair();
      pc.answer = (op, body) => {'ok': false, 'code': 'exists', 'msg': 'Товар с таким штрихкодом уже есть: «Сахар Бишкек».'};
      PcProductTracker.instance = pc.tracker;
      await mount(t, server: (m, p, b) async => throw ApiException('Нет связи с сервером.'));
      await fill(t);
      await tapSave(t);
      expect(find.text('Товар с таким штрихкодом уже есть: «Сахар Бишкек».'), findsWidgets);
      expect(find.byKey(const Key('pcSavedBanner')), findsNothing);
      expect(find.byType(NewItemScreen), findsOneWidget);
    });
  });
}
