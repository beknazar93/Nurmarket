import 'dart:async';
import 'dart:io';
import 'dart:math';

import 'package:flutter/foundation.dart';

import 'kassa_link.dart';
import 'phone_link_pairing.dart';
import 'phone_link_server.dart';

// 2026-12-13 (просьба владельца «добавь возможность подключить телефон как сканер»): «Телефон как сканер» на терминале с мобилкой (режим кассы).
// Терминал — принимающая сторона PhoneLink v1 ([PhoneLinkServer]), телефон с той же мобилкой — клиент (kassa_link.dart, «Профиль → Связь с кассой»).
// Реализована только операция `scan` (и служебный hello). Всё остальное (product_put, product_status, events, hint) терминал отвергает по протоколу
// `bad_request` «операция не поддерживается» — мобилка-клиент по такому ответу (без признака `invalid`) уходит на обычный путь «Новый товар».
// Сервер работает ТОЛЬКО когда сразу выполнены четыре условия: приём включён (по умолчанию выключен), оболочка режима кассы на экране, приложение на
// переднем плане, тариф/модуль открывают функцию. Любое условие пропало — порт закрывается.

/// Итог скана для телефона.
enum PhoneScanVerdict {
  /// Товар найден и встаёт в чек терминала (вариант/вес — окно выбора на терминале).
  added,

  /// Товара нет в каталоге.
  notFound,

  /// Терминал не готов: не экран продажи, смена закрыта.
  tillInactive,

  /// Терминал занят: открыта оплата или окно, скан в обработке — телефон повторит позже.
  busy,
}

class PhoneScanResult {
  final PhoneScanVerdict verdict;
  final String? name;

  /// Цена за единицу строкой (для ответа телефону: поле `price`, строка — как требует подпись ответа).
  final String? price;
  const PhoneScanResult(this.verdict, {this.name, this.price});
  const PhoneScanResult.added({String? name, String? price}) : this(PhoneScanVerdict.added, name: name, price: price);
}

/// Талон одного скана: поиск товара не уложился в срок — телефону уже ответили «не найден», и обработчик НЕ должен ставить товар в чек.
class PhoneScanTicket {
  bool cancelled = false;
}

/// Обработчик скана (его ставит экран продажи терминала: тот же путь, что у встроенного сканера — `_submitScan`).
typedef PhoneScanHandler = Future<PhoneScanResult> Function(String code, PhoneScanTicket ticket);

enum PhoneAddressKind { wifi, lan, hotspot }

/// Адрес терминала в локальной сети.
class PhoneAddress {
  final String ifName;
  final String ip;
  final PhoneAddressKind kind;
  const PhoneAddress(this.ifName, this.ip, this.kind);

  @override
  bool operator ==(Object other) => other is PhoneAddress && other.ip == ip && other.kind == kind && other.ifName == ifName;
  @override
  int get hashCode => Object.hash(ifName, ip, kind);
}

/// Адреса терминала в Wi-Fi и проводной сети из списка (имя интерфейса, IPv4-адреса): без loopback и link-local 169.254.*; Wi-Fi — первым.
List<PhoneAddress> phoneAddressesFrom(Iterable<(String, List<String>)> interfaces) {
  final out = <PhoneAddress>[];
  for (final (name, addresses) in interfaces) {
    if (!isWifiInterface(name)) continue;
    final n = name.toLowerCase();
    final kind = n.startsWith('eth') || n.startsWith('en') ? PhoneAddressKind.lan : (n.startsWith('ap') ? PhoneAddressKind.hotspot : PhoneAddressKind.wifi);
    for (final a in addresses) {
      final parts = a.split('.');
      if (parts.length != 4 || a.startsWith('169.254.') || a.startsWith('127.') || !KassaPairing.isIPv4(a)) continue;
      final item = PhoneAddress(name, a, kind);
      if (!out.contains(item)) out.add(item);
    }
  }
  out.sort((a, b) => a.kind.index.compareTo(b.kind.index));
  return out;
}

Future<List<PhoneAddress>> localPhoneAddresses() async {
  try {
    final nics = await NetworkInterface.list(type: InternetAddressType.IPv4, includeLoopback: false);
    return phoneAddressesFrom([for (final nic in nics) (nic.name, [for (final a in nic.addresses) a.address])]);
  } catch (_) {
    return <PhoneAddress>[];
  }
}

/// Состояние приёма для экрана.
enum PhoneScannerState {
  /// Выключен (по умолчанию).
  off,

  /// Включён, но сейчас не работает: нет режима кассы на экране, приложение свёрнуто или тариф не открывает.
  waiting,

  /// Порт открыт, телефоны могут подключаться.
  running,

  /// Включён, но свободного порта 47830–47839 нет.
  noPort,
}

class PhoneScannerHost extends ChangeNotifier {
  static final PhoneScannerHost instance = PhoneScannerHost();

  /// Сканов с телефонов: не старше этого (по полю `at`), иначе `stale` — как в кассе ПК.
  static const maxScanAge = Duration(seconds: 30);

  /// Сколько ждём обработчик скана: телефон ждёт ответ 4 с, поиск товара в кассе ПК ограничен 2,5 с.
  static const lookupBudget = Duration(milliseconds: 2500);

  final PhoneLinkPairing pairing;
  final Future<List<PhoneAddress>> Function() _addresses;
  final DateTime Function() _clock;
  final int firstPort;
  final int lastPort;
  final InternetAddress? bindAddress;
  final Duration addressPoll;

  PhoneScannerHost({
    KassaLinkStore? store,
    DateTime Function()? clock,
    Random? random,
    Future<List<PhoneAddress>> Function()? addresses,
    this.firstPort = KassaLink.defaultPort,
    this.lastPort = KassaLink.lastPort,
    this.bindAddress,
    this.addressPoll = const Duration(seconds: 5),
  }) : pairing = PhoneLinkPairing(store: store, clock: clock, random: random),
       _addresses = addresses ?? localPhoneAddresses,
       _clock = clock ?? DateTime.now {
    pairing.addListener(_onPairing);
  }

  void _onPairing() => notifyListeners();

  PhoneLinkServer? _server;
  StreamSubscription<PhoneLinkKnock>? _knockSub;
  Future<void>? _chain; // не Future.value(): готовое будущее, созданное в чужой зоне (тест), вешало цепочку
  Timer? _poll;

  // условия работы
  bool _shellActive = false;
  bool _foreground = true;
  bool _gateOpen = false;
  PhoneLinkHostInfo _info = const PhoneLinkHostInfo(kassa: 'NurCRM', company8: '00000000', shiftOpen: false);
  bool _portFailed = false;

  /// Обработчик скана ставит экран продажи терминала, пока он открыт; null — терминал не на экране продажи (телефону — `till_inactive`).
  PhoneScanHandler? scanHandler;

  /// Принято сканов с телефонов с запуска приложения.
  int acceptedCount = 0;

  /// Последний стук телефона (подсказка «телефон стучался, но…»). Ключей и подписей нет.
  PhoneLinkKnock? lastKnock;

  List<PhoneAddress> _addrs = const [];
  String? _pickedIp;
  final _inFlight = <String>{};

  bool get shellActive => _shellActive;
  bool get foreground => _foreground;
  bool get gateOpen => _gateOpen;
  bool get isRunning => _server?.isRunning ?? false;
  int get port => _server?.port ?? 0;
  bool get enabled => pairing.enabled;

  PhoneScannerState get state {
    if (!pairing.enabled) return PhoneScannerState.off;
    if (isRunning) return PhoneScannerState.running;
    if (_portFailed && _shellActive && _foreground && _gateOpen) return PhoneScannerState.noPort;
    return PhoneScannerState.waiting;
  }

  /// Адреса терминала в локальной сети (Wi-Fi первым).
  List<PhoneAddress> get addresses => _addrs;

  /// Адрес для QR: выбранный пользователем, иначе первый (Wi-Fi, затем LAN). null — сети нет.
  PhoneAddress? get qrAddress {
    if (_addrs.isEmpty) return null;
    final picked = _pickedIp;
    if (picked != null) {
      for (final a in _addrs) {
        if (a.ip == picked) return a;
      }
    }
    return _addrs.first;
  }

  void pickAddress(String ip) {
    _pickedIp = ip;
    notifyListeners();
  }

  /// Строка для QR (протокол v1: один адрес `h`); null — сопряжение не начато/истекло, порт закрыт или сети нет.
  String? get qrData {
    final srv = _server;
    final addr = qrAddress;
    final key = pairing.pendingKeyForQr;
    if (srv == null || !srv.isRunning || addr == null || key == null) return null;
    return PhoneLinkWire.buildQr(deviceId: pairing.deviceId, ipv4: addr.ip, port: srv.port, keyBase64Url: key, company8: _info.company8);
  }

  // ------------------------------------------------------------------ управление

  /// Оболочка режима кассы сообщает условия работы (вызывается при каждой сборке, повторы ничего не делают).
  void configure({required bool shellActive, required bool foreground, required bool gateOpen, PhoneLinkHostInfo? info}) {
    var changed = false;
    if (_shellActive != shellActive) {
      _shellActive = shellActive;
      changed = true;
    }
    if (_foreground != foreground) {
      _foreground = foreground;
      changed = true;
    }
    if (_gateOpen != gateOpen) {
      _gateOpen = gateOpen;
      changed = true;
    }
    if (info != null && (info.kassa != _info.kassa || info.company8 != _info.company8 || info.shiftOpen != _info.shiftOpen)) {
      _info = info; // hello читает это при каждом запросе, перезапуск не нужен
    }
    if (changed) unawaited(_apply());
  }

  /// Включить или выключить приём (владелец и администратор — проверяет экран).
  Future<void> setEnabled(bool on) async {
    await pairing.setEnabled(on);
    await _apply();
  }

  /// Новое окно сопряжения (5 минут). false — приём сейчас не работает, QR показывать нечем.
  Future<bool> beginPairing() async {
    await _apply();
    if (!isRunning) return false;
    pairing.beginPairing();
    await _refreshAddresses();
    notifyListeners();
    return true;
  }

  void cancelPairing() => pairing.cancelPairing();

  Future<void> _apply() {
    final prev = _chain;
    return _chain = (prev == null ? _applyNow() : prev.then((_) => _applyNow())).catchError((_) {});
  }

  Future<void> _applyNow() async {
    await pairing.ensureLoaded();
    final want = pairing.enabled && _shellActive && _foreground && _gateOpen;
    final srv = _server ??= _makeServer();
    if (want && !srv.isRunning) {
      final first = pairing.lastPort;
      _portFailed = false;
      final ok = await (first >= firstPort && first <= lastPort ? _startFrom(first - firstPort) : srv.start());
      if (ok) {
        unawaited(pairing.rememberPort(srv.port));
        await _refreshAddresses();
        _poll ??= Timer.periodic(addressPoll, (_) => unawaited(_refreshAddresses()));
      } else {
        _portFailed = true;
      }
    } else if (!want) {
      _portFailed = false;
      if (srv.isRunning) await srv.stop();
      _poll?.cancel();
      _poll = null;
      pairing.cancelPairing(); // порт закрыт — окно сопряжения тоже
    }
    notifyListeners();
  }

  // Перебор портов с прошлого: сервер создаётся с нужным смещением заново (порт в QR всё равно берётся из ответа, телефон при смене перебирает диапазон).
  Future<bool> _startFrom(int offset) async {
    final old = _server;
    if (old != null && old.startOffset == offset) return old.start();
    await old?.dispose();
    await _knockSub?.cancel();
    final srv = _server = _makeServer(offset: offset);
    return srv.start();
  }

  PhoneLinkServer _makeServer({int offset = 0}) {
    final s = PhoneLinkServer(
      pairing: pairing,
      hostInfo: () => _info,
      clock: _clock,
      firstPort: firstPort,
      lastPort: lastPort,
      startOffset: offset,
      bindAddress: bindAddress,
    );
    s.register('scan', _onScan);
    _knockSub = s.knocks.listen((k) {
      lastKnock = k;
      notifyListeners();
    });
    return s;
  }

  Future<void> _refreshAddresses() async {
    final list = await _addresses();
    if (listEquals(list, _addrs)) return;
    _addrs = list; // сеть сменилась — QR перестраивается сам (экран слушает host)
    notifyListeners();
  }

  /// Другой аккаунт / выход: порт закрыт, ключи, телефоны, номера сканов и включение стёрты.
  Future<void> forgetAccount() async {
    _poll?.cancel();
    _poll = null;
    try {
      await _server?.stop();
    } catch (_) {}
    scanHandler = null;
    acceptedCount = 0;
    lastKnock = null;
    _inFlight.clear();
    _portFailed = false;
    await pairing.forgetAccount();
    notifyListeners();
  }

  // ------------------------------------------------------------------ операция scan

  static int? _readSeq(Object? v) {
    if (v is int) return v;
    if (v is double && v == v.truncateToDouble() && v.abs() < 9e15) return v.truncate();
    return null;
  }

  Future<PhoneLinkReply> _onScan(PhoneLinkCall call) async {
    final raw = call.body['code'];
    if (raw is! String) return const PhoneLinkReply.fail(PhoneLinkCodes.badRequest, 'Нет штрихкода.');
    final code = raw.trim();
    if (code.isEmpty || code.length > 128 || code.runes.any((c) => c < 0x20 || (c >= 0x7f && c <= 0x9f))) {
      return const PhoneLinkReply.fail(PhoneLinkCodes.badRequest, 'Неверный штрихкод.');
    }
    final seq = _readSeq(call.body['seq']);
    if (seq == null) return const PhoneLinkReply.fail(PhoneLinkCodes.badRequest, 'Нет номера скана (seq).');
    final echo = <String, Object>{'seq': seq};

    // Этот скан уже принят (телефон повторил из-за потерянного ответа) — второй раз товар не добавляется.
    if (pairing.isScanSeqKnown(call.phone, seq)) return PhoneLinkReply.success(PhoneLinkCodes.duplicate, null, echo);

    // Телефон прислал время скана: старый скан не должен попасть в чек следующего покупателя.
    final at = _readSeq(call.body['at']);
    if (at != null && at > 0) {
      final age = _clock().toUtc().difference(DateTime.fromMillisecondsSinceEpoch(at.clamp(0, 253402300799) * 1000, isUtc: true));
      if (age > maxScanAge) return PhoneLinkReply.fail(PhoneLinkCodes.stale, 'Скан устарел (старше 30 секунд) — отсканируйте ещё раз.', echo);
    }

    final flightKey = '${call.phone}|$seq';
    if (!_inFlight.add(flightKey)) return PhoneLinkReply.fail(PhoneLinkCodes.busy, 'Этот скан уже обрабатывается, повторите.', echo);
    try {
      final handler = scanHandler;
      if (!_gateOpen || !_shellActive || handler == null) {
        return PhoneLinkReply.fail(PhoneLinkCodes.tillInactive, 'Откройте экран продажи на терминале.', echo);
      }
      final ticket = PhoneScanTicket();
      PhoneScanResult r;
      try {
        r = await handler(code, ticket).timeout(lookupBudget);
      } on TimeoutException {
        ticket.cancelled = true; // поиск не уложился — телефону «не найден», в чек ничего не ставим
        return PhoneLinkReply.fail(PhoneLinkCodes.notFound, 'Товар не найден (нет связи с сервером).', echo);
      }
      switch (r.verdict) {
        case PhoneScanVerdict.notFound:
          return PhoneLinkReply.fail(PhoneLinkCodes.notFound, 'Товар не найден в каталоге.', echo);
        case PhoneScanVerdict.busy:
          return PhoneLinkReply.fail(PhoneLinkCodes.busy, 'Терминал занят (идёт оплата или открыто окно) — повторите.', echo);
        case PhoneScanVerdict.tillInactive:
          return PhoneLinkReply.fail(PhoneLinkCodes.tillInactive, 'Смена не открыта или экран продажи закрыт.', echo);
        case PhoneScanVerdict.added:
          pairing.rememberScanSeq(call.phone, seq);
          acceptedCount++;
          notifyListeners();
          final n = r.name;
          final p = r.price;
          return PhoneLinkReply.success(PhoneLinkCodes.added, null, {...echo, if (n != null && n.isNotEmpty) 'name': n, if (p != null && p.isNotEmpty) 'price': p});
      }
    } finally {
      _inFlight.remove(flightKey);
    }
  }

  @override
  void dispose() {
    _poll?.cancel();
    _knockSub?.cancel();
    unawaited(_server?.dispose());
    pairing.removeListener(_onPairing);
    super.dispose();
  }
}
