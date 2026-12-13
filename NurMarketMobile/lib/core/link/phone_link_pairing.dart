import 'dart:async';
import 'dart:convert';
import 'dart:math';

import 'package:flutter/foundation.dart';

import 'kassa_link.dart';

// 2026-12-13 (просьба владельца «добавь возможность подключить телефон как сканер»): сопряжение телефонов с ТЕРМИНАЛОМ — мобилка в режиме кассы
// сама становится принимающей стороной PhoneLink v1 (в кассе ПК то же самое делает PhoneLinkPairing.cs). Правила как у кассы ПК:
//  • «Подключить телефон» создаёт НОВЫЙ случайный ключ (32 байта из Random.secure), он действует 5 минут и подходит только для первого hello;
//  • первый hello с верной подписью этим ключом привязывает ключ к id телефона (одноразово), дальше у телефона свой постоянный ключ;
//  • «Отключить» стирает ключ, телефон дальше получает `revoked`, пока его не подключат заново;
//  • смена аккаунта / выход стирают всё (ключи в защищённом хранилище, список телефонов, номера сканов).
// Ключи лежат только в защищённом хранилище (flutter_secure_storage через [KassaLinkStore], как ключ кассы у клиента), в журнал и на экран
// текстом не выводятся — только внутри QR сопряжения.

/// Как терминал относится к телефону с таким id.
enum PhoneStanding { unknown, paired, revoked }

/// Телефон из списка (ключа здесь нет).
class PhoneLinkPhone {
  final String id;
  final String name;
  final DateTime pairedAt;
  final DateTime? lastSeen;
  const PhoneLinkPhone({required this.id, required this.name, required this.pairedAt, this.lastSeen});
}

class _Rec {
  final String id;
  String name;
  DateTime pairedAt;
  DateTime? lastSeen;
  bool revoked;
  String? key; // base64url, 32 байта; у отключённого — null

  _Rec({required this.id, required this.name, required this.pairedAt, this.lastSeen, this.revoked = false, this.key});

  Map<String, dynamic> toJson() => {'id': id, 'n': name, 'p': pairedAt.millisecondsSinceEpoch, 'l': lastSeen?.millisecondsSinceEpoch, 'r': revoked, 'k': key};

  static _Rec? fromJson(Object? o) {
    if (o is! Map) return null;
    final id = o['id'];
    final p = o['p'];
    if (id is! String || id.isEmpty || p is! int) return null;
    final l = o['l'];
    return _Rec(
      id: id,
      name: (o['n'] as String?) ?? '',
      pairedAt: DateTime.fromMillisecondsSinceEpoch(p),
      lastSeen: l is int ? DateTime.fromMillisecondsSinceEpoch(l) : null,
      revoked: o['r'] == true,
      key: o['k'] is String ? o['k'] as String : null,
    );
  }
}

class PhoneLinkPairing extends ChangeNotifier {
  static const _kPhones = 'termlink.phones';
  static const _kSeqs = 'termlink.seqs';
  static const _kEnabled = 'termlink.enabled';
  static const _kDevice = 'termlink.device';
  static const _kPort = 'termlink.port';

  /// Все ключи защищённого хранилища терминала (для стирания при смене аккаунта: [AccountSwitch.secretKeys]).
  static const storageKeys = [_kPhones, _kSeqs, _kEnabled, _kDevice, _kPort];

  /// Окно сопряжения живёт 5 минут (как PairingLifetime кассы ПК).
  static const pairingLifetime = Duration(minutes: 5);

  /// Сколько последних seq сканов помнится на каждый телефон (как ScanSeqKeep кассы ПК).
  static const seqKeep = 200;

  /// Телефонов в списке не больше: терминал не склад ключей.
  static const maxPhones = 20;

  static const _lastSeenSaveEvery = Duration(seconds: 30);

  final KassaLinkStore _store;
  final DateTime Function() _clock;
  final Random _random;

  PhoneLinkPairing({KassaLinkStore? store, DateTime Function()? clock, Random? random})
    : _store = store ?? const SecureKassaLinkStore(),
      _clock = clock ?? DateTime.now,
      _random = random ?? Random.secure();

  final Map<String, _Rec> _phones = {};
  final Map<String, List<int>> _seqs = {};
  bool _enabled = false;
  String _deviceId = '';
  int _lastPort = 0;
  Future<void>? _loading;
  Future<void>? _writes; // не Future.value(): см. комментарий у PhoneScannerHost._chain
  DateTime _lastSavedAt = DateTime.fromMillisecondsSinceEpoch(0);

  // ожидающее сопряжение — только в памяти
  String? _pendingKey;
  DateTime _pendingUntil = DateTime.fromMillisecondsSinceEpoch(0);

  /// Прочитано ли сохранённое.
  bool get loaded => _loaded;
  bool _loaded = false;

  Future<void> ensureLoaded() => _loading ??= _load();

  Future<void> _load() async {
    try {
      final raw = await _store.read(_kPhones);
      if (raw != null && raw.isNotEmpty) {
        final list = jsonDecode(raw);
        if (list is List) {
          for (final e in list) {
            final r = _Rec.fromJson(e);
            if (r != null) _phones[r.id] = r;
          }
        }
      }
    } catch (_) {
      _phones.clear(); // повреждено — телефоны подключаются заново
    }
    try {
      final raw = await _store.read(_kSeqs);
      if (raw != null && raw.isNotEmpty) {
        final m = jsonDecode(raw);
        if (m is Map) {
          for (final e in m.entries) {
            if (e.value is List) _seqs['${e.key}'] = [for (final x in e.value as List) if (x is int) x];
          }
        }
      }
    } catch (_) {
      _seqs.clear();
    }
    _enabled = (await _store.read(_kEnabled)) == '1';
    _lastPort = int.tryParse(await _store.read(_kPort) ?? '') ?? 0;
    var dev = await _store.read(_kDevice);
    if (dev == null || dev.length < 12) {
      dev = KassaProtocol.b64u(List<int>.generate(16, (_) => _random.nextInt(256)));
      await _store.write(_kDevice, dev);
    }
    _deviceId = dev;
    _loaded = true;
    notifyListeners();
  }

  // ------------------------------------------------------------------ запись (по очереди, чтобы не перегнать друг друга)

  Future<void> _write(String key, String value) {
    final prev = _writes;
    return _writes = prev == null ? _store.write(key, value) : prev.then((_) => _store.write(key, value));
  }

  Future<void> _savePhones() {
    _lastSavedAt = _clock();
    return _write(_kPhones, jsonEncode([for (final r in _phones.values) r.toJson()]));
  }

  Future<void> _saveSeqs() => _write(_kSeqs, jsonEncode(_seqs));

  // ------------------------------------------------------------------ включение и устройство

  /// Принимать запросы с телефонов (по умолчанию выключено).
  bool get enabled => _enabled;

  Future<void> setEnabled(bool on) async {
    await ensureLoaded();
    if (_enabled == on) return;
    _enabled = on;
    if (!on) _pendingKey = null; // выключили приём — окно сопряжения тоже закрыто
    notifyListeners();
    await _write(_kEnabled, on ? '1' : '0');
  }

  /// Постоянный номер этого терминала в QR (первые [qrDeviceIdChars] знаков).
  static const qrDeviceIdChars = 12;
  String get deviceId => _deviceId.length > qrDeviceIdChars ? _deviceId.substring(0, qrDeviceIdChars) : _deviceId;

  /// Порт, который терминал занимал в прошлый раз (0 — не было): перебор начинается с него, чтобы адрес в QR реже менялся.
  int get lastPort => _lastPort;

  Future<void> rememberPort(int port) async {
    if (port == _lastPort) return;
    _lastPort = port;
    await _write(_kPort, '$port');
  }

  // ------------------------------------------------------------------ сопряжение

  /// Новое окно сопряжения: свежий случайный ключ на 5 минут; прежнее окно отменяется. Возвращает ключ (base64url) — только для QR.
  String beginPairing() {
    final bytes = Uint8List.fromList(List<int>.generate(32, (_) => _random.nextInt(256)));
    _pendingKey = KassaProtocol.b64u(bytes);
    _pendingUntil = _clock().add(pairingLifetime);
    notifyListeners();
    return _pendingKey!;
  }

  void cancelPairing() {
    if (_pendingKey == null) return;
    _pendingKey = null;
    notifyListeners();
  }

  /// Ключ окна сопряжения для QR; null — окна нет или оно истекло.
  String? get pendingKeyForQr => hasPending ? _pendingKey : null;

  /// Окно сопряжения открыто и не истекло.
  bool get hasPending => _pendingKey != null && !_clock().isAfter(_pendingUntil);

  /// Когда окно закончится (имеет смысл, пока [hasPending]).
  DateTime get pendingUntil => _pendingUntil;

  /// Окно было и истекло (экран пишет «код устарел»).
  bool get pendingExpired => _pendingKey != null && _clock().isAfter(_pendingUntil);

  /// Ключ окна сопряжения для проверки подписи первого hello; null — окна нет или оно истекло.
  Uint8List? pendingKeyBytes() {
    final k = _pendingKey;
    if (k == null) return null;
    if (_clock().isAfter(_pendingUntil)) {
      _pendingKey = null;
      notifyListeners();
      return null;
    }
    try {
      return KassaProtocol.fromB64u(k);
    } catch (_) {
      return null;
    }
  }

  static String _clean(String? name) {
    final text = String.fromCharCodes((name ?? '').runes.where((c) => !(c < 0x20 || (c >= 0x7f && c <= 0x9f)))).trim();
    return text.length > 64 ? text.substring(0, 64) : text;
  }

  /// Последний подключившийся телефон — экран пишет «Телефон «…» подключён».
  String? lastPairedName;
  DateTime? lastPairedAt;

  /// Привязать ключ окна сопряжения к телефону. Одноразово: после успеха окно закрывается. false — окна уже нет (истекло, использовано
  /// другим телефоном) либо в списке слишком много телефонов.
  Future<bool> completePairing(String phoneId, String name) async {
    await ensureLoaded();
    final key = _pendingKey;
    if (key == null || _clock().isAfter(_pendingUntil)) {
      _pendingKey = null;
      return false;
    }
    if (!_phones.containsKey(phoneId) && _phones.values.where((r) => !r.revoked).length >= maxPhones) return false;
    final now = _clock();
    final rec = _phones[phoneId];
    if (rec == null) {
      _phones[phoneId] = _Rec(id: phoneId, name: _clean(name), pairedAt: now, lastSeen: now, key: key);
    } else {
      rec
        ..name = _clean(name)
        ..pairedAt = now
        ..lastSeen = now
        ..revoked = false
        ..key = key;
    }
    _pendingKey = null; // одноразово: тот же ключ другому телефону уже не подойдёт
    lastPairedName = _phones[phoneId]!.name;
    lastPairedAt = now;
    notifyListeners();
    await _savePhones();
    return true;
  }

  // ------------------------------------------------------------------ проверка телефона при запросах

  /// Как относимся к телефону; [key] — его постоянный ключ (только для [PhoneStanding.paired]).
  (PhoneStanding, Uint8List?) standing(String phoneId) {
    final r = _phones[phoneId];
    if (r == null) return (PhoneStanding.unknown, null);
    if (r.revoked) return (PhoneStanding.revoked, null);
    final k = r.key;
    if (k == null) return (PhoneStanding.unknown, null); // запись есть, ключа нет — как незнакомый
    try {
      return (PhoneStanding.paired, KassaProtocol.fromB64u(k));
    } catch (_) {
      return (PhoneStanding.unknown, null);
    }
  }

  String nameOf(String phoneId) => _phones[phoneId]?.name ?? '';

  /// Телефон на связи (и, если пришло, новое имя). Запись на диск — не чаще раза в 30 секунд.
  void touch(String phoneId, {String? newName}) {
    final r = _phones[phoneId];
    if (r == null || r.revoked) return;
    final now = _clock();
    r.lastSeen = now;
    final clean = _clean(newName);
    if (clean.isNotEmpty && clean != r.name) {
      r.name = clean;
      notifyListeners();
      unawaited(_savePhones());
    } else if (now.difference(_lastSavedAt) > _lastSeenSaveEvery) {
      unawaited(_savePhones());
    }
  }

  /// Этот скан (seq) телефона уже принят — в том числе до перезапуска приложения.
  bool isScanSeqKnown(String phoneId, int seq) => _seqs[phoneId]?.contains(seq) == true;

  /// Запомнить принятый скан (seq). false — такой seq уже был (повтор).
  bool rememberScanSeq(String phoneId, int seq) {
    if (!_phones.containsKey(phoneId)) return true; // отключён во время запроса — запоминать некуда
    final list = _seqs.putIfAbsent(phoneId, () => []);
    if (list.contains(seq)) return false;
    list.add(seq);
    while (list.length > seqKeep) {
      list.removeAt(0);
    }
    unawaited(_saveSeqs());
    return true;
  }

  /// «Отключить телефон»: ключ стирается, дальше телефон получает `revoked`, пока его не подключат заново.
  Future<bool> revoke(String phoneId) async {
    await ensureLoaded();
    final r = _phones[phoneId];
    if (r == null || r.revoked) return false;
    r
      ..revoked = true
      ..key = null;
    _seqs.remove(phoneId);
    notifyListeners();
    await _savePhones();
    await _saveSeqs();
    return true;
  }

  /// Отключить все телефоны сразу.
  Future<void> revokeAll() async {
    await ensureLoaded();
    for (final r in _phones.values) {
      r
        ..revoked = true
        ..key = null;
    }
    _seqs.clear();
    _pendingKey = null;
    notifyListeners();
    await _savePhones();
    await _saveSeqs();
  }

  /// Подключённые (не отключённые) телефоны, новые сверху.
  List<PhoneLinkPhone> get phones {
    final list = [for (final r in _phones.values) if (!r.revoked) PhoneLinkPhone(id: r.id, name: r.name, pairedAt: r.pairedAt, lastSeen: r.lastSeen)];
    list.sort((a, b) => (b.lastSeen ?? b.pairedAt).compareTo(a.lastSeen ?? a.pairedAt));
    return list;
  }

  /// Другой аккаунт / выход: всё забыто (ключи, телефоны, номера сканов, включение, окно сопряжения).
  Future<void> forgetAccount() async {
    _phones.clear();
    _seqs.clear();
    _enabled = false;
    _pendingKey = null;
    _deviceId = '';
    _lastPort = 0;
    lastPairedName = null;
    lastPairedAt = null;
    _loading = null;
    _loaded = false;
    try {
      await _writes?.timeout(const Duration(seconds: 3)); // зависшая запись в хранилище не должна держать выход из аккаунта
    } catch (_) {}
    for (final k in storageKeys) {
      await _store.delete(k);
    }
    notifyListeners();
  }
}
