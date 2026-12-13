import 'dart:async';
import 'dart:collection';
import 'dart:convert';
import 'dart:io';
import 'dart:math';
import 'dart:typed_data' show BytesBuilder;

import 'package:crypto/crypto.dart';
import 'package:flutter/foundation.dart';

import 'kassa_link.dart';
import 'phone_link_pairing.dart';

// 2026-12-13 (просьба владельца «добавь возможность подключить телефон как сканер»): сервер PhoneLink v1 на Dart — терминал с мобилкой принимает
// запросы телефонов так же, как касса ПК (NurMarketKassa.Infrastructure/Services/PhoneLink/PhoneLinkServer.cs + PhoneLinkProtocol.cs).
// Протокол тот же байт в байт: уже выпущенный клиент (kassa_link.dart) подключается без изменений. Транспорт: TCP, одно соединение = один запрос —
// одна строка JSON в UTF-8 до «\n» (≤ 64 КБ), ответ — одна строка JSON с «\n», соединение закрывается. Порт 47830, занят — 47831…47839.
// Порядок проверок как у кассы: разбор → подпись → время (±10 мин) → повтор nonce (25 мин, 5000) → тело → сопряжение → операция.
// Лимиты: чтение 5 с, 20 запросов в секунду с адреса, 16 соединений всего и не больше 4 с одного адреса (сверх — `busy`), операция ≤ 15 с.
// Ключи и подписи в журнал не пишутся. Операции подключаются через [PhoneLinkServer.register] (сейчас: `scan`, в host).

/// Коды ответов (как PhoneLinkCodes кассы ПК).
class PhoneLinkCodes {
  PhoneLinkCodes._();
  static const ok = 'ok', added = 'added', notFound = 'not_found', tillInactive = 'till_inactive', duplicate = 'duplicate';
  static const badSig = 'bad_sig', badTime = 'bad_time', replay = 'replay', tooBig = 'too_big', unknownPhone = 'unknown_phone';
  static const revoked = 'revoked', disabled = 'disabled', badRequest = 'bad_request', busy = 'busy', stale = 'stale';
}

/// Ответ терминала: `{"ok":bool,"code":"…","msg":"…", …доп. поля}`. Доп. поля — только строки, true/false и целые (так их подписывает протокол).
class PhoneLinkReply {
  final bool ok;
  final String code;
  final String? msg;
  final Map<String, Object> extra;
  const PhoneLinkReply(this.ok, this.code, {this.msg, this.extra = const {}});
  const PhoneLinkReply.success([String code = PhoneLinkCodes.ok, String? msg, Map<String, Object> extra = const {}]) : this(true, code, msg: msg, extra: extra);
  const PhoneLinkReply.fail(String code, [String? msg, Map<String, Object> extra = const {}]) : this(false, code, msg: msg, extra: extra);
}

/// Разобранный запрос (формат запроса — раздел 2 документа протокола).
class PhoneLinkRequest {
  final String op, phone, nonce, body, sig;
  final int ts;
  const PhoneLinkRequest({required this.op, required this.phone, required this.ts, required this.nonce, required this.body, required this.sig});
}

/// Запрос, прошедший проверку подписи, времени и повтора: его получают обработчики операций.
class PhoneLinkCall {
  final String op, phone, phoneName, bodyText, remoteAddress;
  final Map<String, dynamic> body;
  const PhoneLinkCall({required this.op, required this.phone, required this.phoneName, required this.bodyText, required this.body, required this.remoteAddress});
}

/// Сведения для ответа на hello.
class PhoneLinkHostInfo {
  final String kassa;
  final String company8;
  final bool shiftOpen;
  const PhoneLinkHostInfo({required this.kassa, required this.company8, required this.shiftOpen});
}

/// Стук телефона (для подсказки «телефон стучался, но…»): адрес, операция, код ответа. Ключей и подписей нет.
class PhoneLinkKnock {
  final String address, op, code;
  final DateTime at;
  const PhoneLinkKnock(this.address, this.op, this.code, this.at);
}

typedef PhoneLinkOpHandler = Future<PhoneLinkReply> Function(PhoneLinkCall call);

/// Чистые функции протокола со стороны принимающего (разбор запроса, ответ с подписью) — проверяются тестами на эталонах кассы ПК.
class PhoneLinkWire {
  PhoneLinkWire._();

  static final _b64u = RegExp(r'^[A-Za-z0-9_\-]+$');

  /// Как TryBase64UrlDecode кассы ПК: только знаки алфавита, без «=».
  static List<int>? decodeB64u(String? text) {
    if (text == null || text.isEmpty || !_b64u.hasMatch(text)) return null;
    try {
      return KassaProtocol.fromB64u(text);
    } catch (_) {
      return null;
    }
  }

  static bool _isControl(int c) => c < 0x20 || (c >= 0x7f && c <= 0x9f);

  /// Разбор строки запроса; null — формат неверный (`bad_request`). Правила — как PhoneLinkProtocol.TryParseRequest кассы ПК.
  static PhoneLinkRequest? parseRequest(String line) {
    final Map root;
    try {
      final decoded = jsonDecode(line);
      if (decoded is! Map) return null;
      root = decoded;
    } catch (_) {
      return null;
    }
    final v = root['v'];
    if (v is! int || v != KassaProtocol.version) return null;
    String? str(String name) => root[name] is String ? root[name] as String : null;
    final op = str('op');
    if (op == null || op.isEmpty || op.length > 32) return null;
    final phone = str('phone');
    if (phone == null || phone.length < 8 || phone.length > 64 || phone.runes.any(_isControl) || phone.contains('|')) return null;
    final ts = root['ts'];
    if (ts is! int) return null;
    final nonce = str('nonce');
    if (nonce == null || nonce.length < 16 || nonce.length > 64 || decodeB64u(nonce) == null) return null;
    final body = str('body'); // именно строка (JSON внутри строки), иначе хэш для подписи неоднозначен
    if (body == null) return null;
    final sig = str('sig');
    if (sig == null || sig.isEmpty || sig.length > 128) return null;
    return PhoneLinkRequest(op: op, phone: phone, ts: ts, nonce: nonce, body: body, sig: sig);
  }

  /// Подпись запроса верна (сравнение за постоянное время).
  static bool verify(List<int> key, PhoneLinkRequest r) {
    final given = decodeB64u(r.sig);
    if (given == null) return false;
    final expected = Hmac(sha256, key).convert(utf8.encode(KassaProtocol.signedText(op: r.op, phone: r.phone, ts: r.ts, nonce: r.nonce, body: r.body))).bytes;
    if (given.length != expected.length) return false;
    var diff = 0;
    for (var i = 0; i < expected.length; i++) {
      diff |= given[i] ^ expected[i];
    }
    return diff == 0;
  }

  /// Тело операции как JSON-объект. Пустая строка — пустой объект. Не объект — null.
  static Map<String, dynamic>? parseBody(String body) {
    if (body.trim().isEmpty) return <String, dynamic>{};
    try {
      final m = jsonDecode(body);
      return m is Map ? m.cast<String, dynamic>() : null;
    } catch (_) {
      return null;
    }
  }

  /// Ответ одной строкой JSON (без «\n»). [key] + [request] — подписать ответ (поля `sv` и `sig`, раздел 7 протокола); без них ответ без подписи.
  static String buildReply(PhoneLinkReply reply, {List<int>? key, PhoneLinkRequest? request}) {
    final map = <String, dynamic>{'ok': reply.ok, 'code': reply.code};
    final msg = reply.msg;
    if (msg != null && msg.trim().isNotEmpty) map['msg'] = msg;
    for (final e in reply.extra.entries) {
      if (const {'ok', 'code', 'msg', 'sig', 'sv'}.contains(e.key)) continue;
      map[e.key] = e.value;
    }
    if (key != null && request != null) {
      map['sig'] = KassaProtocol.signReply(key: key, op: request.op, phone: request.phone, nonce: request.nonce, ok: reply.ok, code: reply.code, raw: map);
      // порядок полей как у кассы ПК: sv перед sig
      final sig = map.remove('sig');
      map['sv'] = 1;
      map['sig'] = sig;
    }
    return jsonEncode(map);
  }

  /// Строка для QR: `nurmarket-link:v1?d=…&h=…&p=…&k=…&c=…` (как BuildQr кассы ПК 1.17.97+: без имени, id ≤ 12 знаков).
  static String buildQr({required String deviceId, required String ipv4, required int port, required String keyBase64Url, required String company8}) {
    final d = deviceId.length > PhoneLinkPairing.qrDeviceIdChars ? deviceId.substring(0, PhoneLinkPairing.qrDeviceIdChars) : deviceId;
    return 'nurmarket-link:v1?d=${Uri.encodeQueryComponent(d)}&h=$ipv4&p=$port&k=$keyBase64Url&c=$company8';
  }

  /// 8 hex-символов SHA-256 от строки компании.
  static String company8(String company) => sha256.convert(utf8.encode(company)).toString().substring(0, 8);
}

/// Защита от повтора: запоминает пары (телефон, nonce) на 25 минут, ёмкость 5000 (как PhoneLinkNonceCache кассы ПК).
class PhoneLinkNonceCache {
  static const window = Duration(minutes: 25);
  static const capacity = 5000;
  final _seen = <String>{};
  final _order = Queue<(String, DateTime)>();

  /// true — значение новое (запомнено); false — повтор.
  bool tryRegister(String phone, String nonce, DateTime nowUtc) {
    final key = '$phone|$nonce';
    while (_order.isNotEmpty && nowUtc.difference(_order.first.$2) > window) {
      _seen.remove(_order.removeFirst().$1);
    }
    if (_seen.contains(key)) return false;
    _seen.add(key);
    _order.add((key, nowUtc));
    while (_order.length > capacity) {
      _seen.remove(_order.removeFirst().$1);
    }
    return true;
  }
}

class PhoneLinkServer {
  static const maxLine = KassaProtocol.maxLine;
  static const maxClockSkew = Duration(minutes: 10);
  static const readTimeout = Duration(seconds: 5);
  static const opTimeout = Duration(seconds: 15);
  static const ratePerSecond = 20;
  static const maxParallel = 16;
  static const maxParallelPerAddress = 4;

  final PhoneLinkPairing pairing;
  final PhoneLinkHostInfo Function() hostInfo;
  final DateTime Function() _clock;
  final int firstPort;
  final int lastPort;
  final int startOffset;
  final InternetAddress bindAddress;

  PhoneLinkServer({
    required this.pairing,
    required this.hostInfo,
    DateTime Function()? clock,
    this.firstPort = KassaLink.defaultPort,
    this.lastPort = KassaLink.lastPort,
    this.startOffset = 0,
    InternetAddress? bindAddress,
  }) : _clock = clock ?? DateTime.now,
       bindAddress = bindAddress ?? InternetAddress.anyIPv4;

  final _nonces = PhoneLinkNonceCache();
  final _handlers = <String, PhoneLinkOpHandler>{};
  final _rate = <String, Queue<int>>{};
  final _perAddress = <String, int>{};
  final _watch = Stopwatch()..start();
  int _lastRatePrune = 0;
  int _parallel = 0;

  ServerSocket? _socket;
  StreamSubscription<Socket>? _sub;
  final _knocks = StreamController<PhoneLinkKnock>.broadcast();

  /// Стуки телефонов (адрес, операция, код).
  Stream<PhoneLinkKnock> get knocks => _knocks.stream;

  /// Порт, на котором слушаем (0 — остановлен).
  int get port => _socket?.port ?? 0;
  bool get isRunning => _socket != null;

  /// Подключить обработчик операции. hello занят самим сервером.
  void register(String op, PhoneLinkOpHandler handler) {
    if (op == 'hello') throw ArgumentError('hello обслуживает сам сервер');
    _handlers[op] = handler;
  }

  /// Открыть порт (перебор 47830…47839 по кругу с [startOffset]). false — свободного порта нет.
  Future<bool> start() async {
    if (_socket != null) return true;
    final count = lastPort - firstPort + 1;
    for (var i = 0; i < count; i++) {
      final p = firstPort + (startOffset + i) % count;
      try {
        final s = await ServerSocket.bind(bindAddress, p, shared: false);
        if (_socket != null) {
          await s.close(); // параллельный start() успел раньше
          return true;
        }
        _socket = s;
        _sub = s.listen(_onSocket, onError: (_) {}, cancelOnError: false);
        return true;
      } on SocketException {
        // порт занят или закрыт системой — следующий
      }
    }
    return false;
  }

  Future<void> stop() async {
    final s = _socket;
    _socket = null;
    await _sub?.cancel();
    _sub = null;
    try {
      await s?.close();
    } catch (_) {}
  }

  Future<void> dispose() async {
    await stop();
    await _knocks.close();
  }

  // ------------------------------------------------------------------ приём соединений

  bool _rateExceeded(String address) {
    final nowMs = _watch.elapsedMilliseconds;
    if (nowMs - _lastRatePrune > 10000) {
      _lastRatePrune = nowMs;
      _rate.removeWhere((_, q) => q.isEmpty || nowMs - q.first > 1000);
    }
    final q = _rate.putIfAbsent(address, Queue.new);
    while (q.isNotEmpty && nowMs - q.first >= 1000) {
      q.removeFirst();
    }
    if (q.length >= ratePerSecond) return true;
    q.add(nowMs);
    return false;
  }

  bool _enterAddress(String address) {
    if (address == '127.0.0.1' || address == '?') return true;
    final n = _perAddress[address] ?? 0;
    if (n >= maxParallelPerAddress) return false;
    _perAddress[address] = n + 1;
    return true;
  }

  void _leaveAddress(String address) {
    if (address == '127.0.0.1' || address == '?') return;
    final n = _perAddress[address] ?? 0;
    if (n <= 1) {
      _perAddress.remove(address);
    } else {
      _perAddress[address] = n - 1;
    }
  }

  void _onSocket(Socket socket) => unawaited(_serve(socket));

  Future<void> _serve(Socket socket) async {
    var address = '?';
    var parallelTaken = false;
    var addressTaken = false;
    final conn = _Conn(socket);
    try {
      try {
        address = socket.remoteAddress.address.replaceFirst('::ffff:', '');
        socket.setOption(SocketOption.tcpNoDelay, true);
      } catch (_) {}
      if (_rateExceeded(address)) {
        await conn.reply(utf8.encode('${PhoneLinkWire.buildReply(const PhoneLinkReply.fail(PhoneLinkCodes.busy, 'Слишком много запросов, повторите через секунду.'))}\n'));
        await conn.finish(const Duration(milliseconds: 300), 128 * 1024);
        return;
      }
      if (_parallel >= maxParallel) {
        await conn.reply(utf8.encode('${PhoneLinkWire.buildReply(const PhoneLinkReply.fail(PhoneLinkCodes.busy, 'Терминал занят, повторите.'))}\n'));
        await conn.finish(const Duration(milliseconds: 300), 128 * 1024);
        return;
      }
      _parallel++;
      parallelTaken = true;
      if (!_enterAddress(address)) {
        await conn.reply(utf8.encode('${PhoneLinkWire.buildReply(const PhoneLinkReply.fail(PhoneLinkCodes.busy, 'Слишком много соединений, повторите.'))}\n'));
        await conn.finish(const Duration(milliseconds: 300), 128 * 1024);
        return;
      }
      addressTaken = true;

      final read = await conn.readLine(readTimeout, maxLine);
      if (read.timedOut) return; // запрос не получен за 5 с — соединение закрыто без ответа
      final PhoneLinkReply reply;
      List<int>? key;
      PhoneLinkRequest? request;
      String op = '?';
      if (read.tooBig) {
        reply = const PhoneLinkReply.fail(PhoneLinkCodes.tooBig, 'Запрос больше 64 КБ.');
      } else {
        final ctx = _SignContext();
        reply = await _process(read.line!, address, ctx);
        key = ctx.key;
        request = ctx.request;
        op = ctx.op ?? '?';
      }
      await conn.reply(utf8.encode('${PhoneLinkWire.buildReply(reply, key: key, request: request)}\n'));
      if (!_knocks.isClosed) _knocks.add(PhoneLinkKnock(address, op, reply.code, _clock()));
      if (read.tooBig) {
        await conn.finish(const Duration(seconds: 2), 4 * 1024 * 1024); // дочитываем остаток, иначе закрытие сбросит ответ (RST)
      } else {
        await conn.finish(const Duration(milliseconds: 300), 128 * 1024);
      }
    } catch (e) {
      // телефон оборвал связь или сервер остановлен — молча; ничего секретного в журнал не пишем
      if (kDebugMode && e is! SocketException && e is! StateError) debugPrint('PHONELINK: ошибка обработки запроса: ${e.runtimeType}');
    } finally {
      if (addressTaken) _leaveAddress(address);
      if (parallelTaken) _parallel--;
      conn.destroy();
    }
  }

  // ------------------------------------------------------------------ проверки и разбор операции

  Future<PhoneLinkReply> _process(String line, String address, _SignContext ctx) async {
    final request = PhoneLinkWire.parseRequest(line);
    if (request == null) return const PhoneLinkReply.fail(PhoneLinkCodes.badRequest, 'Неверный формат запроса.');
    ctx.op = request.op;
    await pairing.ensureLoaded();

    // 1. Чей это телефон и каким ключом проверять подпись.
    final (standing, key) = pairing.standing(request.phone);
    final pendingKey = request.op == 'hello' ? pairing.pendingKeyBytes() : null;
    var viaPairingKey = false;

    if (standing == PhoneStanding.paired && key != null && PhoneLinkWire.verify(key, request)) {
      ctx.key = key; // обычный случай
      ctx.request = request;
    } else if (pendingKey != null && PhoneLinkWire.verify(pendingKey, request)) {
      viaPairingKey = true; // первое сопряжение (или повторное: телефон заново отсканировал QR)
      ctx.key = pendingKey;
      ctx.request = request;
    } else if (standing == PhoneStanding.revoked) {
      return const PhoneLinkReply.fail(PhoneLinkCodes.revoked, 'Телефон отключён на терминале. Подключите его заново: «Подключить телефон».');
    } else if (standing == PhoneStanding.unknown && pendingKey == null) {
      return const PhoneLinkReply.fail(PhoneLinkCodes.unknownPhone, 'Терминал не знает этот телефон. Подключите его: «Подключить телефон».');
    } else {
      return const PhoneLinkReply.fail(PhoneLinkCodes.badSig, 'Неверная подпись.');
    }

    // 2. Время телефона (±10 минут).
    final now = _clock().toUtc();
    final tsSec = request.ts.clamp(0, 253402300799);
    final phoneTime = DateTime.fromMillisecondsSinceEpoch(tsSec * 1000, isUtc: true);
    if (now.difference(phoneTime).abs() > maxClockSkew) {
      return const PhoneLinkReply.fail(PhoneLinkCodes.badTime, 'Время на телефоне и на терминале различается больше чем на 10 минут. Проверьте время на телефоне.');
    }

    // 3. Повтор nonce (запоминается только после верной подписи).
    if (!_nonces.tryRegister(request.phone, request.nonce, now)) {
      return const PhoneLinkReply.fail(PhoneLinkCodes.replay, 'Этот запрос уже был.');
    }

    // 4. Тело — JSON-объект.
    final body = PhoneLinkWire.parseBody(request.body);
    if (body == null) return const PhoneLinkReply.fail(PhoneLinkCodes.badRequest, 'Тело запроса — не JSON-объект.');

    // 5. Сопряжение: ключ окна сопряжения привязывается к телефону (одноразово).
    if (viaPairingKey) {
      final name = body['name'] is String ? body['name'] as String : '';
      if (!await pairing.completePairing(request.phone, name)) {
        return const PhoneLinkReply.fail(PhoneLinkCodes.busy, 'Не удалось запомнить телефон, нажмите «Подключить телефон» ещё раз.');
      }
    } else {
      pairing.touch(request.phone, newName: request.op == 'hello' && body['name'] is String ? body['name'] as String : null);
    }

    // 6. Операция.
    if (request.op == 'hello') {
      final info = hostInfo();
      return PhoneLinkReply.success(PhoneLinkCodes.ok, null, {'kassa': info.kassa, 'company': info.company8, 'shift_open': info.shiftOpen});
    }
    final handler = _handlers[request.op];
    if (handler == null) {
      // product_put, product_status, events, hint и прочее: терминал это не умеет — корректный отказ без `invalid`, а не молчание
      return const PhoneLinkReply.fail(PhoneLinkCodes.badRequest, 'Операция не поддерживается этим терминалом.');
    }
    final call = PhoneLinkCall(op: request.op, phone: request.phone, phoneName: pairing.nameOf(request.phone), bodyText: request.body, body: body, remoteAddress: address);
    try {
      return await handler(call).timeout(opTimeout);
    } on TimeoutException {
      return const PhoneLinkReply.fail(PhoneLinkCodes.busy, 'Терминал не успел ответить, повторите.');
    } catch (_) {
      return const PhoneLinkReply.fail(PhoneLinkCodes.badRequest, 'Терминал не смог выполнить операцию.');
    }
  }
}

class _SignContext {
  List<int>? key;
  PhoneLinkRequest? request;
  String? op;
}

class _ReadResult {
  final String? line;
  final bool tooBig;
  final bool timedOut;
  const _ReadResult({this.line, this.tooBig = false, this.timedOut = false});
}

/// Одно соединение: чтение одной строки, ответ, «дочитывание» остатка и закрытие.
class _Conn {
  final Socket _socket;
  final _buf = BytesBuilder(copy: false);
  final _done = Completer<void>(); // удалённая сторона закончила отправку или закрыла соединение
  Completer<_ReadResult>? _wait;
  _ReadResult? _early; // строка пришла раньше, чем её начали ждать
  var _got = 0;
  var _lineDone = false;
  var _limit = maxLineDefault;
  StreamSubscription<List<int>>? _sub;
  static const maxLineDefault = KassaProtocol.maxLine;
  var _drained = 0;
  var _drainMax = 0;
  Completer<void>? _drainDone;

  _Conn(this._socket) {
    _sub = _socket.listen(_onData, onDone: _onEnd, onError: (_) => _onEnd(), cancelOnError: true);
  }

  void _onEnd() {
    if (!_done.isCompleted) _done.complete();
    if (!_lineDone) {
      // телефон закончил отправку без перевода строки — берём что есть
      _finishLine(_ReadResult(line: _decode(_buf.takeBytes())));
    }
    final d = _drainDone;
    if (d != null && !d.isCompleted) d.complete();
  }

  static String _decode(List<int> bytes) {
    var n = bytes.length;
    if (n > 0 && bytes[n - 1] == 13) n--;
    return utf8.decode(bytes.sublist(0, n), allowMalformed: true);
  }

  void _onData(List<int> chunk) {
    if (_lineDone) {
      if (_drainDone != null) {
        _drained += chunk.length;
        if (_drained >= _drainMax && !_drainDone!.isCompleted) _drainDone!.complete();
      }
      return;
    }
    final nl = chunk.indexOf(10);
    if (nl >= 0) {
      if (_got + nl > _limit) return _finishLine(const _ReadResult(tooBig: true));
      _buf.add(chunk.sublist(0, nl));
      return _finishLine(_ReadResult(line: _decode(_buf.takeBytes())));
    }
    _got += chunk.length;
    if (_got > _limit) return _finishLine(const _ReadResult(tooBig: true));
    _buf.add(chunk);
  }

  void _finishLine(_ReadResult r) {
    _lineDone = true;
    _buf.clear();
    final w = _wait;
    if (w != null && !w.isCompleted) {
      w.complete(r);
    } else {
      _early = r;
    }
  }

  /// Прочитать строку: не дольше [timeout] и не больше [maxBytes].
  Future<_ReadResult> readLine(Duration timeout, int maxBytes) {
    _limit = maxBytes;
    final early = _early;
    if (early != null) return Future.value(early);
    final w = _wait = Completer<_ReadResult>();
    return w.future.timeout(timeout, onTimeout: () => const _ReadResult(timedOut: true));
  }

  Future<void> reply(List<int> bytes) async {
    _socket.add(bytes);
    await _socket.flush();
  }

  /// Закрыть отправку и подождать, пока телефон закончит (но не дольше [limit] и не больше [maxBytes] мусора): иначе закрытие сбросит ответ (RST).
  Future<void> finish(Duration limit, int maxBytes) async {
    try {
      await _socket.close();
    } catch (_) {}
    _drainMax = maxBytes;
    _drainDone = Completer<void>();
    if (_done.isCompleted) return;
    await Future.any([_done.future, _drainDone!.future, Future<void>.delayed(limit)]);
  }

  void destroy() {
    unawaited(_sub?.cancel());
    try {
      _socket.destroy();
    } catch (_) {}
  }
}

/// Случайные 16 байт для nonce в тестах (клиент делает так же).
String debugNonce([Random? r]) => KassaProtocol.newNonce(r);
