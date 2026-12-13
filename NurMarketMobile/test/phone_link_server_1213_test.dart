// 2026-12-13 («Телефон как сканер» на терминале, просьба владельца): сервер PhoneLink v1 на Dart против НАСТОЯЩЕГО клиента мобилки (KassaLink) через localhost —
// сопряжение по QR, скан, неверная подпись, повтор, истёкшее окно, отзыв, обрыв и переподключение, слишком большой кадр, отказ на операции, которых терминал не
// умеет; совпадение с эталонами протокола кассы ПК (docs/Протокол PhoneLink v1, раздел 7); жизненный цикл (выключено по умолчанию, только в режиме кассы, на
// переднем плане, по тарифу); тариф и роль.
import 'dart:async';
import 'dart:convert';
import 'dart:io';

import 'package:flutter_test/flutter_test.dart';
import 'package:nurmarket/core/api/session_store.dart';
import 'package:nurmarket/core/link/kassa_link.dart';
import 'package:nurmarket/core/link/pc_products.dart';
import 'package:nurmarket/core/link/phone_link_server.dart';
import 'package:nurmarket/core/link/phone_scanner_gate.dart';
import 'package:nurmarket/core/link/phone_scanner_host.dart';
import 'package:nurmarket/core/mode/plan_info.dart';
import 'package:nurmarket/core/modules/func_modules.dart';

// Порты тестов — не рабочие 47830–47839 (на этом ПК может стоять настоящая касса).
const _first = 47850;
const _last = 47859;

DateTime _base = DateTime.utc(2026, 12, 13, 10);
Duration _skew = Duration.zero;
DateTime _now() => _base.add(_skew);

Future<List<PhoneAddress>> _noNets() async => const [];

class _Rig {
  final store = MemoryKassaLinkStore();
  late final PhoneScannerHost host;
  final scans = <String>[];
  PhoneScanResult Function(String code) answer = (c) => const PhoneScanResult.added(name: 'Сахар 1 кг', price: '95.50');

  _Rig({Future<List<PhoneAddress>> Function()? addresses}) {
    host = PhoneScannerHost(
      store: store,
      clock: _now,
      addresses: addresses ?? (() async => const [PhoneAddress('wlan0', '192.168.1.50', PhoneAddressKind.wifi)]),
      firstPort: _first,
      lastPort: _last,
      bindAddress: InternetAddress.loopbackIPv4,
      addressPoll: const Duration(milliseconds: 40),
    );
    host.scanHandler = (code, ticket) async {
      scans.add(code);
      return answer(code);
    };
  }

  /// Режим кассы на экране, приложение на переднем плане, тариф открыт, приём включён.
  Future<void> run() async {
    host.configure(shellActive: true, foreground: true, gateOpen: true, info: const PhoneLinkHostInfo(kassa: 'Магазин Нур', company8: 'a1b2c3d4', shiftOpen: true));
    await host.setEnabled(true);
  }

  KassaLink client() => KassaLink(store: MemoryKassaLinkStore(), clock: _now, retryEvery: const Duration(milliseconds: 80), subnets: () async => <String>[]);

  /// QR сопряжения на адрес localhost (в приложении в QR идёт адрес Wi-Fi/LAN, в тесте — 127.0.0.1).
  String qr({String? key, int? port}) {
    host.pairing.beginPairing();
    return PhoneLinkWire.buildQr(deviceId: host.pairing.deviceId, ipv4: '127.0.0.1', port: port ?? host.port, keyBase64Url: key ?? host.pairing.pendingKeyForQr!, company8: 'a1b2c3d4');
  }

  Future<void> close() async {
    await host.forgetAccount();
    host.dispose();
  }
}

/// Сырой запрос по протоколу: возвращает разобранный ответ (или null, если сервер закрыл соединение без ответа).
Future<Map<String, dynamic>?> _raw(
  int port,
  String op,
  Map<String, dynamic> body, {
  required String phone,
  required List<int> key,
  int? ts,
  String? nonce,
  String? sigOverride,
  String? lineOverride,
}) async {
  final n = nonce ?? KassaProtocol.newNonce();
  final line = lineOverride ?? KassaProtocol.buildRequest(op: op, phone: phone, key: key, ts: ts ?? _now().millisecondsSinceEpoch ~/ 1000, nonce: n, body: jsonEncode(body));
  final text = await socketExchange('127.0.0.1', port, sigOverride == null ? line : line.replaceFirst(RegExp(r'"sig":"[^"]*"'), '"sig":"$sigOverride"'), const Duration(seconds: 2), const Duration(seconds: 4));
  return jsonDecode(text) as Map<String, dynamic>;
}

void main() {
  setUp(() {
    _skew = Duration.zero;
  });

  // ---------------------------------------------------------------- эталоны кассы ПК
  group('совпадение с эталонами протокола кассы ПК (раздел 7)', () {
    final key = List<int>.generate(32, (i) => i);
    const phone = 'AAAAAAAAAAAAAAAAAAAAAA';
    const nonce = 'AQIDBAUGBwgJCgsMDQ4PEA';
    const op = 'scan';
    final req = PhoneLinkRequest(op: op, phone: phone, ts: 1, nonce: nonce, body: '', sig: 'x');

    String sigOf(PhoneLinkReply r) => (jsonDecode(PhoneLinkWire.buildReply(r, key: key, request: req)) as Map)['sig'] as String;

    test('added: seq + name', () {
      expect(sigOf(const PhoneLinkReply.success('added', null, {'seq': 1730000000, 'name': 'Товар 1'})), 'QqWfeYfZUTG3lkbblS5JFKDlM1eGGO32e6IxR6q6NNw');
    });
    test('hello-ответ: kassa, company, shift_open', () {
      expect(sigOf(const PhoneLinkReply.success('ok', null, {'kassa': 'Касса 1', 'company': 'a1b2c3d4', 'shift_open': true})), 'i18YJKB0neTp1zveeMZ2kUtTQrXZWeuv2NYQ7s8Za9Y');
    });
    test('till_inactive с seq', () {
      expect(sigOf(const PhoneLinkReply.fail('till_inactive', null, {'seq': 1730000001})), 'oDhQZyLa0a5Mp6Mp5MEUkaZ79RGhdJty7BM9RPcLTA8');
    });
    test('bad_time без доп. полей', () {
      expect(sigOf(const PhoneLinkReply.fail('bad_time')), '_bK5taXFXDEvzzU8xnLfon1Np-J12lcJY4lFy0x-_oY');
    });
    test('ответ — одна строка JSON: ok, code, msg, поля, sv, sig; русский текст как есть', () {
      final line = PhoneLinkWire.buildReply(const PhoneLinkReply.fail('not_found', 'Товар не найден в каталоге.', {'seq': 5}), key: key, request: req);
      expect(line.contains('\n'), isFalse);
      expect(line.contains('Товар не найден'), isTrue);
      expect((jsonDecode(line) as Map).keys.toList(), ['ok', 'code', 'msg', 'seq', 'sv', 'sig']);
      // клиент мобилки проверяет подпись той же формулой
      final r = KassaReply.parse(line);
      expect(KassaProtocol.verifyReply(key: key, op: op, phone: phone, nonce: nonce, reply: r), isTrue);
      expect(KassaProtocol.verifyReply(key: key, op: op, phone: phone, nonce: 'AQIDBAUGBwgJCgsMDQ4PEQ', reply: r), isFalse, reason: 'ответ привязан к nonce запроса');
    });
    test('запрос клиента (вектор kassa_link_test) разбирается и проверяется', () {
      const k = 'AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8';
      final line = KassaProtocol.buildRequest(op: 'scan', phone: 'phone-test-0001', key: KassaProtocol.fromB64u(k), ts: 1761500000, nonce: 'AAECAwQFBgcICQoLDA0ODw', body: '{"code":"4870001234567","seq":7}');
      final r = PhoneLinkWire.parseRequest(line.trim())!;
      expect(r.sig, 'GsHm4jzIWsMK_kdNLfyu5DG_X6UZVD0ihs3CweRJsmQ');
      expect(PhoneLinkWire.verify(KassaProtocol.fromB64u(k), r), isTrue);
      expect(PhoneLinkWire.verify(List<int>.filled(32, 1), r), isFalse);
    });
    test('разбор запроса: те же правила, что у кассы ПК', () {
      String line(Map<String, dynamic> m) => jsonEncode({'v': 1, 'op': 'scan', 'phone': 'phone-test-0001', 'ts': 1, 'nonce': nonce, 'body': '', 'sig': 'abc', ...m});
      expect(PhoneLinkWire.parseRequest(line({})), isNotNull);
      expect(PhoneLinkWire.parseRequest(line({'v': 2})), isNull);
      expect(PhoneLinkWire.parseRequest(line({'op': ''})), isNull);
      expect(PhoneLinkWire.parseRequest(line({'op': 'x' * 33})), isNull);
      expect(PhoneLinkWire.parseRequest(line({'phone': 'short'})), isNull);
      expect(PhoneLinkWire.parseRequest(line({'phone': 'phone|0000001'})), isNull);
      expect(PhoneLinkWire.parseRequest(line({'nonce': 'коротко'})), isNull);
      expect(PhoneLinkWire.parseRequest(line({'nonce': 'AAAA'})), isNull);
      expect(PhoneLinkWire.parseRequest(line({'body': {'code': '1'}})), isNull, reason: 'body — строка, не объект');
      expect(PhoneLinkWire.parseRequest(line({'ts': '1'})), isNull);
      expect(PhoneLinkWire.parseRequest('не json'), isNull);
      expect(PhoneLinkWire.parseRequest('[1]'), isNull);
    });
    test('QR: как у кассы ПК 1.17.97+ (id ≤ 12 знаков, без имени), клиент мобилки его читает', () {
      final q = PhoneLinkWire.buildQr(deviceId: 'ABCDEFGHIJKLMNOPQRSTUVWX', ipv4: '192.168.1.50', port: 47831, keyBase64Url: KassaProtocol.b64u(List<int>.generate(32, (i) => i)), company8: 'a1b2c3d4');
      expect(q, 'nurmarket-link:v1?d=ABCDEFGHIJKL&h=192.168.1.50&p=47831&k=AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8&c=a1b2c3d4');
      final p = KassaPairing.parseQr(q);
      expect((p.host, p.port, p.company, p.key.length), ('192.168.1.50', 47831, 'a1b2c3d4', 32));
    });
  });

  // ---------------------------------------------------------------- настоящий клиент против сервера
  group('клиент мобилки ↔ сервер терминала (localhost)', () {
    late _Rig rig;
    setUp(() async {
      rig = _Rig();
      await rig.run();
    });
    tearDown(() => rig.close());

    test('сопряжение по QR: онлайн, имя и смена из hello, телефон в списке', () async {
      final c = rig.client()..deviceName = 'Айгерим';
      expect(await c.pairFromQr(rig.qr()), KassaLinkStatus.online);
      expect(c.kassaName, 'Магазин Нур');
      expect(c.shiftOpen, isTrue);
      expect(c.peerIsOwner, isFalse);
      expect(rig.host.pairing.phones.map((p) => p.name), ['Айгерим']);
      expect(rig.host.pairing.hasPending, isFalse, reason: 'окно сопряжения одноразовое');
      expect(rig.host.pairing.lastPairedName, 'Айгерим');
    });

    test('ключ сопряжения одноразовый: второй телефон тем же QR не подключается', () async {
      final q = rig.qr();
      expect(await rig.client().pairFromQr(q), KassaLinkStatus.online);
      final other = rig.client();
      expect(await other.pairFromQr(q), KassaLinkStatus.rePair);
      expect(other.lastFailure, KassaFailReason.codeExpired);
      expect(rig.host.pairing.phones.length, 1);
    });

    test('ключ окна случайный: новый на каждое окно, 32 байта', () {
      final a = rig.host.pairing.beginPairing();
      final b = rig.host.pairing.beginPairing();
      expect(a, isNot(b));
      expect(KassaProtocol.fromB64u(a).length, 32);
      expect(a.contains('='), isFalse);
    });

    test('скан: код доходит до обработчика, телефон получает added и название; повтор seq — duplicate без второго добавления', () async {
      final c = rig.client();
      await c.pairFromQr(rig.qr());
      final events = <KassaScanEvent>[];
      c.events.listen(events.add);
      expect(c.submitScan('4870001234567'), KassaSubmit.accepted);
      await Future<void>.delayed(const Duration(milliseconds: 300));
      expect(rig.scans, ['4870001234567']);
      expect(events.single.outcome, KassaScanOutcome.added);
      expect(events.single.productName, 'Сахар 1 кг');
      expect(rig.host.acceptedCount, 1);

      // тот же seq с тем же телефоном (потерян ответ) — duplicate, обработчик второй раз не зовётся
      final p = rig.host.pairing.phones.single;
      final key = rig.host.pairing.standing(p.id).$2!;
      final r1 = await _raw(rig.host.port, 'scan', {'code': '999', 'seq': 5}, phone: p.id, key: key);
      expect(r1!['code'], 'added');
      expect(r1['price'], '95.50');
      expect(r1['seq'], 5);
      final r2 = await _raw(rig.host.port, 'scan', {'code': '999', 'seq': 5}, phone: p.id, key: key);
      expect([r2!['ok'], r2['code']], [true, 'duplicate']);
      expect(rig.scans.where((s) => s == '999').length, 1);
    });

    test('ответ на scan подписан (клиент это проверяет сам: неверная подпись отбросила бы ответ)', () async {
      final c = rig.client();
      await c.pairFromQr(rig.qr());
      final p = rig.host.pairing.phones.single;
      final key = rig.host.pairing.standing(p.id).$2!;
      final nonce = KassaProtocol.newNonce();
      final r = (await _raw(rig.host.port, 'scan', {'code': '1234', 'seq': 1}, phone: p.id, key: key, nonce: nonce))!;
      expect(r['sv'], 1);
      expect(KassaProtocol.verifyReply(key: key, op: 'scan', phone: p.id, nonce: nonce, reply: KassaReply.parse(jsonEncode(r))), isTrue);
    });

    test('«не найден», «касса занята», «окно не готово» — по протоколу, seq возвращается', () async {
      final c = rig.client();
      await c.pairFromQr(rig.qr());
      final p = rig.host.pairing.phones.single;
      final key = rig.host.pairing.standing(p.id).$2!;
      Future<Map<String, dynamic>> scan(int seq) async => (await _raw(rig.host.port, 'scan', {'code': '777', 'seq': seq}, phone: p.id, key: key))!;
      rig.answer = (_) => const PhoneScanResult(PhoneScanVerdict.notFound);
      var r = await scan(1);
      expect([r['ok'], r['code'], r['seq']], [false, 'not_found', 1]);
      rig.answer = (_) => const PhoneScanResult(PhoneScanVerdict.busy);
      r = await scan(2);
      expect([r['ok'], r['code'], r['seq']], [false, 'busy', 2]);
      rig.answer = (_) => const PhoneScanResult(PhoneScanVerdict.tillInactive);
      r = await scan(3);
      expect([r['ok'], r['code']], [false, 'till_inactive']);
      // занято/не найдено seq не запоминают: тот же код с тем же seq после освобождения добавляется
      rig.answer = (_) => const PhoneScanResult.added(name: 'Х');
      r = await scan(2);
      expect(r['code'], 'added');
      // обработчика нет (терминал не на экране продажи) — till_inactive
      rig.host.scanHandler = null;
      r = await scan(4);
      expect(r['code'], 'till_inactive');
    });

    test('клиент мобилки показывает «касса занята» и повторяет тем же seq, пока терминал не освободится', () async {
      final c = rig.client();
      await c.pairFromQr(rig.qr());
      final events = <KassaScanOutcome>[];
      c.events.listen((e) => events.add(e.outcome));
      var busy = true;
      rig.answer = (_) => busy ? const PhoneScanResult(PhoneScanVerdict.busy) : const PhoneScanResult.added(name: 'Чай');
      c.submitScan('555666');
      await Future<void>.delayed(const Duration(milliseconds: 250));
      expect(events, [KassaScanOutcome.busy]);
      busy = false;
      await Future<void>.delayed(const Duration(milliseconds: 300));
      expect(events, [KassaScanOutcome.busy, KassaScanOutcome.added]);
    });

    test('скан старше 30 с (поле at) — stale, обработчик не зовётся', () async {
      final c = rig.client();
      await c.pairFromQr(rig.qr());
      final p = rig.host.pairing.phones.single;
      final key = rig.host.pairing.standing(p.id).$2!;
      final at = _now().millisecondsSinceEpoch ~/ 1000 - 31;
      final r = (await _raw(rig.host.port, 'scan', {'code': '321321', 'seq': 9, 'at': at}, phone: p.id, key: key))!;
      expect([r['ok'], r['code']], [false, 'stale']);
      expect(rig.scans, isEmpty);
    });

    test('плохие коды: пустой, длиннее 128, управляющие знаки, нет seq — bad_request', () async {
      final c = rig.client();
      await c.pairFromQr(rig.qr());
      final p = rig.host.pairing.phones.single;
      final key = rig.host.pairing.standing(p.id).$2!;
      for (final body in [
        {'code': '', 'seq': 1},
        {'code': 'a' * 129, 'seq': 2},
        {'code': 'a\nb', 'seq': 3},
        {'code': '123'},
        {'seq': 5},
        {'code': 123, 'seq': 6},
      ]) {
        final r = (await _raw(rig.host.port, 'scan', body, phone: p.id, key: key))!;
        expect(r['code'], 'bad_request', reason: '$body');
      }
      expect(rig.scans, isEmpty);
    });

    test('неверная подпись: bad_sig без подписи ответа; чужой телефон: unknown_phone', () async {
      final c = rig.client();
      await c.pairFromQr(rig.qr());
      final p = rig.host.pairing.phones.single;
      final bad = (await _raw(rig.host.port, 'scan', {'code': '1111', 'seq': 1}, phone: p.id, key: List<int>.filled(32, 7)))!;
      expect([bad['ok'], bad['code']], [false, 'bad_sig']);
      expect(bad.containsKey('sig'), isFalse);
      final stranger = (await _raw(rig.host.port, 'scan', {'code': '1111', 'seq': 1}, phone: 'ZZZZZZZZZZZZZZZZZZZZZZ', key: List<int>.filled(32, 7)))!;
      expect(stranger['code'], 'unknown_phone');
      expect(rig.scans, isEmpty);
    });

    test('повтор запроса (тот же nonce) — replay; новый nonce с тем же seq — duplicate не нужен, пока seq не принят', () async {
      final c = rig.client();
      await c.pairFromQr(rig.qr());
      final p = rig.host.pairing.phones.single;
      final key = rig.host.pairing.standing(p.id).$2!;
      const nonce = 'AAECAwQFBgcICQoLDA0ODw';
      final a = (await _raw(rig.host.port, 'scan', {'code': '2222', 'seq': 1}, phone: p.id, key: key, nonce: nonce))!;
      expect(a['code'], 'added');
      final b = (await _raw(rig.host.port, 'scan', {'code': '2222', 'seq': 1}, phone: p.id, key: key, nonce: nonce))!;
      expect([b['ok'], b['code']], [false, 'replay']);
      expect(b['sv'], 1, reason: 'replay отвечают после верной подписи — ответ подписан');
      expect(rig.scans.length, 1);
    });

    test('время телефона: сдвиг больше 10 минут — bad_time (ответ подписан)', () async {
      final c = rig.client();
      await c.pairFromQr(rig.qr());
      final p = rig.host.pairing.phones.single;
      final key = rig.host.pairing.standing(p.id).$2!;
      final old = (_now().millisecondsSinceEpoch ~/ 1000) - 11 * 60;
      final r = (await _raw(rig.host.port, 'scan', {'code': '3333', 'seq': 1}, phone: p.id, key: key, ts: old))!;
      expect([r['ok'], r['code']], [false, 'bad_time']);
      expect(r['sig'], isNotNull);
      final ok = (await _raw(rig.host.port, 'scan', {'code': '3333', 'seq': 2}, phone: p.id, key: key, ts: (_now().millisecondsSinceEpoch ~/ 1000) - 9 * 60))!;
      expect(ok['code'], 'added', reason: '9 минут допустимо');
    });

    test('истёкшее окно сопряжения (5 минут): новый телефон не подключается, ключ не работает', () async {
      final q = rig.qr();
      _skew = const Duration(minutes: 6); // для клиента и сервера часы общие: время запроса в допуске
      final c = rig.client();
      expect(await c.pairFromQr(q), KassaLinkStatus.rePair);
      expect(c.lastFailure, KassaFailReason.codeExpired);
      expect(rig.host.pairing.phones, isEmpty);
      expect(rig.host.pairing.pendingExpired || !rig.host.pairing.hasPending, isTrue);
    });

    test('отзыв: «Отключить» — телефон получает revoked, сканы не принимаются; заново подключить можно', () async {
      final c = rig.client();
      await c.pairFromQr(rig.qr());
      final p = rig.host.pairing.phones.single;
      await rig.host.pairing.revoke(p.id);
      expect(rig.host.pairing.phones, isEmpty);
      expect(await c.check(discover: false), KassaLinkStatus.revoked);
      expect(c.status.refusesScans, isTrue);
      expect(rig.scans, isEmpty);
      // подключить заново тем же телефоном по новому QR
      expect(await c.pairFromQr(rig.qr()), KassaLinkStatus.online);
      expect(rig.host.pairing.phones.length, 1);
    });

    test('«Отключить все» и выход/смена аккаунта: ключи стёрты, старый телефон больше не подключится', () async {
      final c = rig.client();
      await c.pairFromQr(rig.qr());
      await rig.host.pairing.revokeAll();
      expect(await c.check(discover: false), KassaLinkStatus.revoked);
      // выход: всё стёрто, включение тоже (по умолчанию выключено)
      await rig.host.forgetAccount();
      expect(rig.host.isRunning, isFalse);
      expect(rig.host.enabled, isFalse);
      expect(rig.store.data.keys.where((k) => k.startsWith('termlink.')), isEmpty, reason: 'в хранилище ничего не осталось');
    });

    test('обрыв и переподключение: скан ждёт в очереди и уходит сам, когда терминал снова в сети', () async {
      final c = rig.client();
      await c.pairFromQr(rig.qr());
      final events = <KassaScanOutcome>[];
      c.events.listen((e) => events.add(e.outcome));
      final port = rig.host.port;
      rig.host.configure(shellActive: true, foreground: false, gateOpen: true); // в фоне порт закрывается
      await Future<void>.delayed(const Duration(milliseconds: 100));
      expect(rig.host.isRunning, isFalse);
      c.submitScan('8801234');
      await Future<void>.delayed(const Duration(milliseconds: 2600)); // на Windows подключение к закрытому порту длится 2 с
      expect(events, [KassaScanOutcome.queued]);
      expect(c.status, KassaLinkStatus.notFound);
      rig.host.configure(shellActive: true, foreground: true, gateOpen: true); // вернулись на передний план
      await Future<void>.delayed(const Duration(milliseconds: 100));
      expect(rig.host.isRunning, isTrue);
      expect(rig.host.port, port, reason: 'порт запоминается: адрес в QR и у телефона не меняется');
      await Future<void>.delayed(const Duration(milliseconds: 1200));
      expect(events, [KassaScanOutcome.queued, KassaScanOutcome.added]);
      expect(rig.scans, ['8801234']);
    });

    test('слишком большой кадр (> 64 КБ): too_big, соединение закрыто, терминал живёт дальше', () async {
      final s = await Socket.connect('127.0.0.1', rig.host.port);
      s.add(List<int>.filled(70 * 1024, 65)); // без перевода строки
      await s.flush();
      final lines = await s.cast<List<int>>().transform(utf8.decoder).transform(const LineSplitter()).toList().timeout(const Duration(seconds: 5));
      s.destroy();
      final r = jsonDecode(lines.first) as Map<String, dynamic>;
      expect([r['ok'], r['code']], [false, 'too_big']);
      // после этого обычный запрос проходит
      expect(await rig.client().pairFromQr(rig.qr()), KassaLinkStatus.online);
    });

    test('не JSON и пустая строка — bad_request без подписи', () async {
      final r = (await _raw(rig.host.port, 'scan', {}, phone: 'x', key: const [], lineOverride: 'это не json\n'))!;
      expect([r['ok'], r['code']], [false, 'bad_request']);
      expect(r.containsKey('sig'), isFalse);
    });

    test('частота: больше 20 запросов в секунду с одного адреса — busy', () async {
      final replies = await Future.wait([for (var i = 0; i < 30; i++) _raw(rig.host.port, 'scan', {}, phone: 'x', key: const [], lineOverride: 'мусор\n')]);
      expect(replies.where((r) => r!['code'] == 'busy').length, greaterThanOrEqualTo(5));
      expect(replies.where((r) => r!['code'] == 'bad_request').length, greaterThan(0));
    });

    test('операции, которых терминал не умеет, — корректный отказ bad_request (не молчание, без признака invalid)', () async {
      final c = rig.client();
      await c.pairFromQr(rig.qr());
      final p = rig.host.pairing.phones.single;
      final key = rig.host.pairing.standing(p.id).$2!;
      for (final op in ['product_put', 'product_status', 'events', 'hint', 'print', 'cart', 'sale', 'pay', 'price', 'delete_line']) {
        final r = (await _raw(rig.host.port, op, {'op_id': 'AbCdEfGhIjKlMnOpQrStUv', 'name': 'Х', 'price': 1}, phone: p.id, key: key))!;
        expect([r['ok'], r['code']], [false, 'bad_request'], reason: op);
        expect(r['sv'], 1, reason: '$op: ответ подписан');
        expect(r.containsKey('invalid'), isFalse, reason: '$op: без invalid — клиент понимает «операция не поддерживается»');
      }
      expect(rig.scans, isEmpty, reason: 'ни одна из них не трогает чек');
    });

    test('клиент мобилки: «Новый товар через ПК» на терминале уходит на обычный путь (unavailable «unsupported»), а не висит', () async {
      final c = rig.client();
      await c.pairFromQr(rig.qr());
      final tracker = PcProductTracker(link: c, store: MemoryKassaLinkStore());
      final r = await tracker.send(const PcProduct(opId: 'AbCdEfGhIjKlMnOpQrStUv', name: 'Сахар', price: 90, barcode: '4601234567890', quantity: 0));
      expect(r.kind, PcSendKind.unavailable);
      expect(r.message, 'unsupported');
    });

    test('телефон не может ничего, кроме скана: нет операций смены цены, удаления строки и оплаты', () {
      // сервер регистрирует единственную операцию — scan (hello — сам сервер)
      expect(() => PhoneLinkServer(pairing: rig.host.pairing, hostInfo: () => const PhoneLinkHostInfo(kassa: '', company8: '', shiftOpen: false)).register('hello', (_) async => const PhoneLinkReply.success()), throwsArgumentError);
    });
  });

  // ---------------------------------------------------------------- перебор портов, адреса
  group('порты и адреса', () {
    test('порт занят — берётся следующий (47850 → 47851), поле в QR — настоящий порт', () async {
      final block = await ServerSocket.bind(InternetAddress.loopbackIPv4, _first);
      final rig = _Rig();
      await rig.run();
      expect(rig.host.port, _first + 1);
      expect(await rig.client().pairFromQr(rig.qr()), KassaLinkStatus.online);
      await rig.close();
      await block.close();
    });

    test('все порты диапазона заняты — состояние «нет порта», ничего не падает', () async {
      final blocks = [for (var p = _first; p <= _last; p++) await ServerSocket.bind(InternetAddress.loopbackIPv4, p)];
      final rig = _Rig();
      await rig.run();
      expect(rig.host.isRunning, isFalse);
      expect(rig.host.state, PhoneScannerState.noPort);
      await rig.close();
      for (final b in blocks) {
        await b.close();
      }
    });

    test('смена адреса (Wi-Fi → LAN): QR обновляется сам, ключ окна остаётся', () async {
      var addrs = const [PhoneAddress('wlan0', '192.168.1.50', PhoneAddressKind.wifi)];
      final rig = _Rig(addresses: () async => addrs);
      await rig.run();
      await rig.host.beginPairing();
      final q1 = rig.host.qrData!;
      expect(q1, contains('h=192.168.1.50'));
      addrs = const [PhoneAddress('eth0', '10.0.0.7', PhoneAddressKind.lan)];
      await Future<void>.delayed(const Duration(milliseconds: 200));
      final q2 = rig.host.qrData!;
      expect(q2, contains('h=10.0.0.7'));
      expect(Uri.splitQueryString(q2.split('?')[1])['k'], Uri.splitQueryString(q1.split('?')[1])['k']);
      // два интерфейса — по умолчанию Wi-Fi, адрес можно выбрать
      addrs = const [PhoneAddress('eth0', '10.0.0.7', PhoneAddressKind.lan), PhoneAddress('wlan0', '192.168.1.50', PhoneAddressKind.wifi)];
      await Future<void>.delayed(const Duration(milliseconds: 200));
      expect(rig.host.addresses.length, 2);
      rig.host.pickAddress('10.0.0.7');
      expect(rig.host.qrData, contains('h=10.0.0.7'));
      await rig.close();
    });

    test('адреса: только Wi-Fi/LAN, без loopback, link-local и мобильных интерфейсов; Wi-Fi первым', () {
      final list = phoneAddressesFrom([
        ('lo', ['127.0.0.1']),
        ('rmnet_data0', ['10.200.1.1']),
        ('eth0', ['10.0.0.7']),
        ('wlan0', ['192.168.1.50', '169.254.3.3']),
        ('tun0', ['10.8.0.2']),
      ]);
      expect([for (final a in list) a.ip], ['192.168.1.50', '10.0.0.7']);
      expect([for (final a in list) a.kind], [PhoneAddressKind.wifi, PhoneAddressKind.lan]);
    });

    test('сети нет — QR не строится', () async {
      final rig = _Rig(addresses: _noNets);
      await rig.run();
      await rig.host.beginPairing();
      expect(rig.host.qrData, isNull);
      await rig.close();
    });
  });

  // ---------------------------------------------------------------- жизненный цикл
  group('когда сервер работает', () {
    test('по умолчанию выключен: порт закрыт, даже в режиме кассы на переднем плане', () async {
      final rig = _Rig();
      rig.host.configure(shellActive: true, foreground: true, gateOpen: true);
      await Future<void>.delayed(const Duration(milliseconds: 50));
      expect(rig.host.isRunning, isFalse);
      expect(rig.host.state, PhoneScannerState.off);
      await rig.close();
    });

    test('нужны все условия: включён + режим кассы + передний план + тариф; пропало любое — порт закрыт', () async {
      final rig = _Rig();
      await rig.run();
      expect(rig.host.isRunning, isTrue);
      for (final off in [(false, true, true), (true, false, true), (true, true, false)]) {
        rig.host.configure(shellActive: off.$1, foreground: off.$2, gateOpen: off.$3);
        await Future<void>.delayed(const Duration(milliseconds: 80));
        expect(rig.host.isRunning, isFalse, reason: '$off');
        expect(rig.host.state, PhoneScannerState.waiting);
        rig.host.configure(shellActive: true, foreground: true, gateOpen: true);
        await Future<void>.delayed(const Duration(milliseconds: 80));
        expect(rig.host.isRunning, isTrue);
      }
      await rig.host.setEnabled(false);
      expect(rig.host.isRunning, isFalse);
      await expectLater(Socket.connect('127.0.0.1', _first, timeout: const Duration(seconds: 1)), throwsA(isA<SocketException>()));
      await rig.close();
    });

    test('порт закрыт — окно сопряжения закрыто, QR пропал', () async {
      final rig = _Rig();
      await rig.run();
      await rig.host.beginPairing();
      expect(rig.host.qrData, isNotNull);
      rig.host.configure(shellActive: false, foreground: true, gateOpen: true);
      await Future<void>.delayed(const Duration(milliseconds: 80));
      expect(rig.host.qrData, isNull);
      expect(rig.host.pairing.hasPending, isFalse);
      await rig.close();
    });

    test('включение и список телефонов переживают перезапуск (защищённое хранилище), ключ — только там', () async {
      final rig = _Rig();
      await rig.run();
      final c = rig.client();
      await c.pairFromQr(rig.qr());
      final key = rig.host.pairing.standing(rig.host.pairing.phones.single.id).$2!;
      await Future<void>.delayed(const Duration(milliseconds: 50));
      // «новый запуск» приложения с тем же хранилищем
      final again = PhoneScannerHost(store: rig.store, clock: _now, addresses: _noNets, firstPort: _first, lastPort: _last, bindAddress: InternetAddress.loopbackIPv4);
      await again.pairing.ensureLoaded();
      expect(again.enabled, isTrue);
      expect(again.pairing.phones.length, 1);
      expect(again.pairing.standing(again.pairing.phones.single.id).$2, key);
      expect(rig.store.data['termlink.phones'], contains(KassaProtocol.b64u(key)), reason: 'ключ хранится только в защищённом хранилище');
      again.dispose();
      await rig.close();
    });

    test('номера сканов (seq) переживают перезапуск: повтор после перезапуска — duplicate', () async {
      final rig = _Rig();
      await rig.run();
      await rig.client().pairFromQr(rig.qr());
      final p = rig.host.pairing.phones.single;
      final key = rig.host.pairing.standing(p.id).$2!;
      expect((await _raw(rig.host.port, 'scan', {'code': '4444', 'seq': 77}, phone: p.id, key: key))!['code'], 'added');
      await Future<void>.delayed(const Duration(milliseconds: 50));
      await rig.host.setEnabled(false);
      final again = PhoneScannerHost(store: rig.store, clock: _now, addresses: _noNets, firstPort: _first, lastPort: _last, bindAddress: InternetAddress.loopbackIPv4);
      again.scanHandler = (c, t) async => const PhoneScanResult.added();
      again.configure(shellActive: true, foreground: true, gateOpen: true);
      await again.setEnabled(true);
      final r = await _raw(again.port, 'scan', {'code': '4444', 'seq': 77}, phone: p.id, key: key);
      expect(r!['code'], 'duplicate');
      await again.forgetAccount();
      again.dispose();
      await rig.close();
    });

    test('поиск товара дольше 2,5 с: телефону «не найден», а в чек товар уже не ставится (талон отменён)', () async {
      final rig = _Rig();
      await rig.run();
      await rig.client().pairFromQr(rig.qr());
      final p = rig.host.pairing.phones.single;
      final key = rig.host.pairing.standing(p.id).$2!;
      PhoneScanTicket? seen;
      rig.host.scanHandler = (code, ticket) {
        seen = ticket;
        return Completer<PhoneScanResult>().future;
      };
      final r = (await _raw(rig.host.port, 'scan', {'code': '5555', 'seq': 1}, phone: p.id, key: key))!;
      expect([r['ok'], r['code']], [false, 'not_found']);
      expect(seen!.cancelled, isTrue);
      await rig.close();
    });
  });

  // ---------------------------------------------------------------- тариф и роль
  group('тариф и роль (PhoneScannerGate, как «Касса Плюс» в кассе ПК)', () {
    Session s({bool owner = true}) => Session(email: 'o@x.kg', access: 'a', refresh: 'r', userName: 'Н', role: owner ? 'owner' : 'cashier', isOwner: owner);
    FuncModulesSnapshot mods({required bool enabled, double? monthly = 150}) => FuncModulesSnapshot.parse({
      'plan': 'start',
      'items': [
        {'id': 'kassa_plus', 'enabled': enabled, 'monthly': monthly},
      ],
    })!;
    PlanInfo plan(String c) => c.isEmpty ? PlanInfo.none : PlanInfo(code: c, present: true);

    test('«Стандарт» и неизвестный тариф, и без плана — открыто', () {
      for (final code in ['standard', '', 'weird']) {
        expect(PhoneScannerGate.access(session: s(), plan: plan(code), modules: mods(enabled: false)), PhoneScannerAccess.open, reason: code);
      }
    });

    test('«Старт», «Мини», «Своё»: модуль предлагается и не подключён — закрыто; подключён — открыто', () {
      for (final code in ['start', 'mini', 'custom']) {
        expect(PhoneScannerGate.access(session: s(), plan: plan(code), modules: mods(enabled: false)), PhoneScannerAccess.needsModule, reason: code);
        expect(PhoneScannerGate.access(session: s(), plan: plan(code), modules: mods(enabled: true)), PhoneScannerAccess.open, reason: code);
      }
    });

    test('не хватает данных (нет ответа сервера по модулям, в списке нет kassa_plus) — не закрываем', () {
      expect(PhoneScannerGate.access(session: s(), plan: plan('start'), modules: null), PhoneScannerAccess.open);
      final other = FuncModulesSnapshot.parse({
        'items': [
          {'id': 'stock_pro', 'enabled': false},
        ],
      })!;
      expect(PhoneScannerGate.access(session: s(), plan: plan('start'), modules: other), PhoneScannerAccess.open);
    });

    test('модуль включён, но приложение старее min_app_version — закрыто, видно нужную версию', () {
      final m = FuncModulesSnapshot.parse({
        'items': [
          {'id': 'kassa_plus', 'enabled': true, 'min_app_version': '99.0.0'},
        ],
      })!;
      expect(PhoneScannerGate.access(session: s(), plan: plan('start'), modules: m), PhoneScannerAccess.needsModule);
      expect(PhoneScannerGate.needsUpdate(m), '99.0.0');
    });

    test('цена — только с сервера: нет цены у сервера — null (сумму не выдумываем)', () {
      expect(PhoneScannerGate.serverPrice(mods(enabled: false, monthly: 150)), 150);
      expect(PhoneScannerGate.serverPrice(mods(enabled: false, monthly: null)), isNull);
      expect(PhoneScannerGate.serverPrice(null), isNull);
    });

    test('роль: кассир и вход без сессии — только смотрят; владелец и администратор — настраивают', () {
      expect(PhoneScannerGate.access(session: s(owner: false), plan: plan('standard'), modules: null), PhoneScannerAccess.noRole);
      expect(PhoneScannerGate.access(session: null, plan: plan('standard'), modules: null), PhoneScannerAccess.noRole);
      expect(PhoneScannerGate.access(session: s(), plan: plan('standard'), modules: null), PhoneScannerAccess.open);
    });

    test('тариф закрыл функцию после запуска — порт закрывается, сканы не принимаются', () async {
      final rig = _Rig();
      await rig.run();
      await rig.client().pairFromQr(rig.qr());
      rig.host.configure(shellActive: true, foreground: true, gateOpen: false);
      await Future<void>.delayed(const Duration(milliseconds: 80));
      expect(rig.host.isRunning, isFalse);
      await rig.close();
    });
  });
}
