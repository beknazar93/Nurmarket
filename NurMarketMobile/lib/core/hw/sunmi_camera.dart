import 'dart:async';
import 'dart:io' show Platform;

import 'package:flutter/services.dart';
import 'package:flutter/widgets.dart';
import 'package:go_router/go_router.dart';

import '../db/database.dart';
import 'hw_scanner.dart';

/// 2026-12-13 («Скан sunmi не работает», T2 Mini): окно SCAN терминала — USB-камера, а не аппаратный сканер (рассылку кодов терминал не шлёт).
/// Kotlin (SunmiCameraScanner.kt) держит камеру как постоянный сканер и присылает прочитанные коды по каналу сканера; правила «два кадра / повтор
/// после паузы» — camera_scan_rules.dart, дальше код идёт в [HwScanner.codes] тем же путём, что рассылка. Здесь — настройки, состояние камеры,
/// учёт экранов-пользователей и запасной путь через штатный экран Sunmi.

/// Настройки (хранятся в базе телефона как остальные настройки устройства).
class SunmiCamSettings {
  const SunmiCamSettings({required this.enabled, this.mirror = false, this.rotation = 0, this.cameraId = -1});

  /// «Встроенный сканер Sunmi» включён.
  final bool enabled;

  /// Зеркало: переворачивает и картинку на экране проверки, и кадр для разбора.
  final bool mirror;

  /// Поворот картинки на экране проверки (0/90/180/270); на разбор кода не влияет — ML Kit читает код в любом положении.
  final int rotation;

  /// Номер камеры (Camera1); -1 — по умолчанию (первая).
  final int cameraId;

  SunmiCamSettings copyWith({bool? enabled, bool? mirror, int? rotation, int? cameraId}) => SunmiCamSettings(
    enabled: enabled ?? this.enabled,
    mirror: mirror ?? this.mirror,
    rotation: rotation ?? this.rotation,
    cameraId: cameraId ?? this.cameraId,
  );
}

/// Что сейчас с камерой (ответ Kotlin на «status»).
class SunmiCamStatus {
  const SunmiCamStatus({
    this.state = 'off',
    this.detail = '',
    this.permission = true,
    this.cameraId = -1,
    this.width = 0,
    this.height = 0,
    this.camFps = 0,
    this.decodeFps = 0,
    this.lastCode = '',
    this.lastFormat = 0,
    this.lastAgoMs = -1,
    this.reconnects = 0,
    this.way = 0,
    this.gotFrame = false,
    this.held = false,
  });

  /// off / opening / ok / noCamera / noPermission / busy / noFrames / error
  final String state;
  final String detail;
  final bool permission;
  final int cameraId;
  final int width;
  final int height;
  final double camFps;
  final double decodeFps;
  final String lastCode;
  final int lastFormat;
  final int lastAgoMs;
  final int reconnects;

  /// 2026-12-13: каким способом запущена камера (0–2) и пришёл ли хоть один кадр — для «Скопировать сведения».
  final int way;
  final bool gotFrame;
  final bool held;

  bool get ok => state == 'ok';

  /// Камера не работает и это стоит показать кассиру (не «выключено» и не «пауза»).
  bool get problem => const {'noCamera', 'noPermission', 'busy', 'error', 'noFrames'}.contains(state);

  factory SunmiCamStatus.fromMap(Map<dynamic, dynamic> m) {
    double d(Object? v) => v is num ? v.toDouble() : 0;
    int i(Object? v, [int def = 0]) => v is num ? v.toInt() : def;
    return SunmiCamStatus(
      state: (m['state'] ?? 'off').toString(),
      detail: (m['detail'] ?? '').toString(),
      permission: m['permission'] != false,
      cameraId: i(m['cameraId'], -1),
      width: i(m['width']),
      height: i(m['height']),
      camFps: d(m['camFps']),
      decodeFps: d(m['decodeFps']),
      lastCode: (m['lastCode'] ?? '').toString(),
      lastFormat: i(m['lastFormat']),
      lastAgoMs: i(m['lastAgoMs'], -1),
      reconnects: i(m['reconnects']),
      way: i(m['way']),
      gotFrame: m['gotFrame'] == true,
      held: m['held'] == true,
    );
  }
}

/// Сведения об аппарате и камерах (ответ «info»).
class SunmiCamInfo {
  const SunmiCamInfo({required this.manufacturer, required this.model, required this.sdk, required this.cameraFeature, required this.sunmiScanner, required this.cameras});
  final String manufacturer;
  final String model;
  final int sdk;
  final bool cameraFeature;

  /// Установлен штатный экран сканера Sunmi (com.sunmi.sunmiqrcodescanner).
  final bool sunmiScanner;
  final List<({int id, String facing})> cameras;

  bool get isSunmi => manufacturer.toLowerCase().contains('sunmi');

  /// 2026-12-13 (проверка на T2 Mini владельца): по умолчанию выключено — камера окна SCAN открывается, но кадров обычной программе не
  /// отдаёт ни одним из четырёх способов; штатный экран Sunmi (кнопка «Сканировать») работает. Включить можно в Профиле.
  bool get defaultOn => false;

  factory SunmiCamInfo.fromMap(Map<dynamic, dynamic> m) {
    final cams = <({int id, String facing})>[];
    final raw = m['cameras'];
    if (raw is List) {
      for (final c in raw) {
        if (c is Map) cams.add((id: (c['id'] as num?)?.toInt() ?? 0, facing: (c['facing'] ?? 'back').toString()));
      }
    }
    return SunmiCamInfo(
      manufacturer: (m['manufacturer'] ?? '').toString(),
      model: (m['model'] ?? '').toString(),
      sdk: (m['sdk'] as num?)?.toInt() ?? 0,
      cameraFeature: m['cameraFeature'] != false,
      sunmiScanner: m['sunmiScanner'] == true,
      cameras: cams,
    );
  }
}

class SunmiCam {
  SunmiCam._();

  static MethodChannel channel = const MethodChannel('kg.nurcrm.nurmarket/sunmicam');

  static const enabledKey = 'sunmicam.enabled';
  static const mirrorKey = 'sunmicam.mirror';
  static const rotationKey = 'sunmicam.rot';
  static const cameraKey = 'sunmicam.cam';

  /// Только для тестов: притвориться Android.
  @visibleForTesting
  static bool? isAndroidOverride;

  static bool get _android => isAndroidOverride ?? Platform.isAndroid;

  static SunmiCamInfo? _info;

  /// Сведения об аппарате; не Android или нет канала — null. Запоминается после первого ответа.
  static Future<SunmiCamInfo?> info({bool refresh = false}) async {
    if (!_android) return null;
    if (!refresh && _info != null) return _info;
    try {
      final m = await channel.invokeMethod<Map<dynamic, dynamic>>('info').timeout(const Duration(seconds: 3));
      if (m == null) return null;
      return _info = SunmiCamInfo.fromMap(m);
    } catch (_) {
      return null;
    }
  }

  /// Настройки, если это аппарат Sunmi (иначе null — функции нет). Не включено явно — решает [SunmiCamInfo.defaultOn].
  static Future<SunmiCamSettings?> load(AppDatabase db) async {
    final i = await info();
    if (i == null || !i.isSunmi) return null;
    final e = await db.getSetting(enabledKey);
    final mirror = await db.getSetting(mirrorKey);
    final rot = await db.getSetting(rotationKey);
    final cam = await db.getSetting(cameraKey);
    return SunmiCamSettings(
      enabled: e == null || e.isEmpty ? i.defaultOn : e == '1',
      mirror: mirror == '1',
      rotation: ((int.tryParse(rot ?? '') ?? 0) ~/ 90 % 4) * 90,
      cameraId: int.tryParse(cam ?? '') ?? -1,
    );
  }

  static Future<void> save(AppDatabase db, SunmiCamSettings s) async {
    await db.setSetting(enabledKey, s.enabled ? '1' : '0');
    await db.setSetting(mirrorKey, s.mirror ? '1' : '0');
    await db.setSetting(rotationKey, '${s.rotation}');
    await db.setSetting(cameraKey, '${s.cameraId}');
  }

  // ------------------------------------------------------------------ учёт пользователей камеры

  static final _users = <Object>{};
  static final _holders = <Object>{};
  static bool _forced = false;
  static SunmiCamSettings _running = const SunmiCamSettings(enabled: true);
  static bool _started = false;

  static Future<void> _call(String method, [Map<String, Object?>? args]) async {
    try {
      await channel.invokeMethod<Object?>(method, args);
    } catch (_) {
      // нет канала (старая сборка, не Android) — камера просто не работает, продажа от этого не страдает
    }
  }

  /// Пользователь камеры (экран продажи или экран проверки) подключился. Первый запускает камеру.
  static Future<void> addUser(Object user, SunmiCamSettings s) async {
    if (!_android) return;
    _users.add(user);
    final changed = !_started || s.mirror != _running.mirror || s.cameraId != _running.cameraId;
    _running = s;
    if (changed) {
      _started = true;
      await _call('start', {'cameraId': s.cameraId, 'mirror': s.mirror});
    }
    unawaited(_sendHold());
  }

  static Future<void> removeUser(Object user) async {
    _users.remove(user);
    _holders.remove(user);
    if (_users.isEmpty && _started) {
      _started = false;
      await _call('stop');
    } else {
      unawaited(_sendHold());
    }
  }

  /// Экран пользователя уступил камеру другому экрану (или вернул). Камера «в паузе», только если уступили ВСЕ пользователи
  /// и экран проверки не открыт.
  static void setHeld(Object user, bool held) {
    if (!_users.contains(user)) return;
    final changed = held ? _holders.add(user) : _holders.remove(user);
    if (changed) unawaited(_sendHold());
  }

  /// Экран проверки открыт: камере он нужен, что бы ни стояло под ним.
  static void setForced(bool on) {
    _forced = on;
    unawaited(_sendHold());
  }

  /// Камеру занял кто-то ещё внутри приложения (видеозвонок, фото товара, умная камера — через CameraGate): наша уступает, пока он не отпустит.
  static final _external = <Object>{};

  static Future<void> externalHold(Object who, bool on) {
    final changed = on ? _external.add(who) : _external.remove(who);
    return changed ? _sendHold() : Future<void>.value();
  }

  static bool get held => _external.isNotEmpty || (!_forced && _users.isNotEmpty && _holders.length >= _users.length);

  static Future<void> _sendHold() => _call('hold', {'on': held});

  // ------------------------------------------------------------------ состояние и действия

  static Future<SunmiCamStatus?> status() async {
    if (!_android) return null;
    try {
      final m = await channel.invokeMethod<Map<dynamic, dynamic>>('status').timeout(const Duration(seconds: 2));
      return m == null ? null : SunmiCamStatus.fromMap(m);
    } catch (_) {
      return null;
    }
  }

  static Future<int?> attachPreview() async {
    try {
      return (await channel.invokeMethod<num>('attachPreview'))?.toInt();
    } catch (_) {
      return null;
    }
  }

  static Future<void> detachPreview() => _call('detachPreview');

  static Future<void> requestPermission() => _call('requestPermission');

  static Future<void> openAppSettings() => _call('appSettings');

  /// Запасной путь: штатный экран сканера Sunmi. Прочитанные коды идут в [HwScanner] как обычные. Возвращает число прочитанных кодов
  /// (0 — ничего не прочитано или закрыли экран); ошибка — исключение с кодом (noSunmiScanner / busy).
  static Future<int> scanWithSunmiScreen() async {
    final r = await channel.invokeMethod<List<dynamic>>('scanActivity');
    var n = 0;
    for (final item in r ?? const []) {
      if (item is Map) {
        final v = (item['value'] ?? '').toString().trim();
        if (v.isNotEmpty) {
          HwScanner.feedBroadcast(v);
          n++;
        }
      }
    }
    return n;
  }

  /// Сведения для владельца: что прислать, если не заработало. Без секретов.
  static String report({SunmiCamInfo? info, SunmiCamStatus? status, SunmiCamSettings? settings, String lastAccepted = ''}) {
    final b = StringBuffer('NurCRM: сведения о сканере Sunmi\n');
    if (info != null) {
      b.writeln('Аппарат: ${info.manufacturer} ${info.model}, Android SDK ${info.sdk}');
      b.writeln('Камера в системе: ${info.cameraFeature ? 'да' : 'нет'}; штатный экран Sunmi (com.sunmi.sunmiqrcodescanner): ${info.sunmiScanner ? 'есть' : 'нет'}');
      b.writeln('Камеры: ${info.cameras.isEmpty ? 'нет' : info.cameras.map((c) => '№${c.id} ${c.facing}').join(', ')}');
    }
    if (settings != null) b.writeln('Настройки: включено=${settings.enabled}, зеркало=${settings.mirror}, поворот=${settings.rotation}, камера=${settings.cameraId}');
    if (status != null) {
      b.writeln('Состояние: ${status.state}${status.detail.isEmpty ? '' : ' (${status.detail})'}, разрешение камеры: ${status.permission ? 'выдано' : 'нет'}, пауза: ${status.held}');
      b.writeln('Открыта камера №${status.cameraId}, кадр ${status.width}×${status.height}, кадров в секунду ${status.camFps.toStringAsFixed(1)}, разборов ${status.decodeFps.toStringAsFixed(1)}, переподключений ${status.reconnects}');
      b.writeln('Способ запуска: ${status.way}, кадры приходят: ${status.gotFrame ? 'да' : 'нет'}');
      b.writeln('Последний код: ${status.lastCode.isEmpty ? '—' : status.lastCode} (${status.lastFormat == 0 ? '—' : _formatName(status.lastFormat)}), ${status.lastAgoMs < 0 ? 'не было' : '${(status.lastAgoMs / 1000).toStringAsFixed(1)} с назад'}');
    }
    if (lastAccepted.isNotEmpty) b.writeln('Последний принятый код: $lastAccepted');
    return b.toString();
  }

  static String _formatName(int f) => switch (f) {
    1 => 'Code128',
    2 => 'Code39',
    256 => 'QR',
    32 => 'EAN-13',
    64 => 'EAN-8',
    512 => 'UPC-A',
    1024 => 'UPC-E',
    _ => '#$f',
  };

  @visibleForTesting
  static void resetForTests() {
    _users.clear();
    _holders.clear();
    _external.clear();
    _forced = false;
    _started = false;
    _info = null;
    isAndroidOverride = null;
    channel = const MethodChannel('kg.nurcrm.nurmarket/sunmicam');
  }
}

/// Подключает экран продажи к камере-сканеру: запускает камеру (если это Sunmi и сканер включён), уступает её, пока поверх экрана продажи
/// открыт другой экран (маршрут не /sale: `/scan`, видеозвонок, фото товара, оплата), и возвращает обратно. Коды приходят в [HwScanner.codes];
/// [onCode] — для экрана, который ещё сам не подписан (обычная продажа). Нет Sunmi, нет настройки или канала — молча ничего.
class SunmiCamSession {
  SunmiCamSession({required this.db, this.onCode, this.path = '/sale'});

  final AppDatabase db;
  final void Function(String code)? onCode;

  /// Маршрут экрана продажи; на любом другом камера уступается.
  final String path;

  bool _attached = false;
  bool _disposed = false;
  StreamSubscription<String>? _sub;
  GoRouterDelegate? _delegate;

  /// Камера-сканер включена и подключена (после [attach]).
  bool get active => _attached;

  Future<void> attach(BuildContext context) async {
    if (_attached || _disposed) return;
    GoRouterDelegate? delegate;
    try {
      delegate = GoRouter.of(context).routerDelegate;
    } catch (_) {
      delegate = null; // тест без маршрутизатора — паузу по маршруту не отслеживаем
    }
    SunmiCamSettings? s;
    try {
      s = await SunmiCam.load(db);
    } catch (_) {
      s = null;
    }
    if (_disposed || s == null || !s.enabled) return;
    _attached = true;
    HwScanner.start();
    if (onCode != null) _sub = HwScanner.codes.listen(onCode!);
    _delegate = delegate;
    delegate?.addListener(_onRoute);
    _onRoute();
    await SunmiCam.addUser(this, s);
    _onRoute();
  }

  void _onRoute() {
    final d = _delegate;
    if (d == null) return;
    String loc;
    try {
      loc = d.currentConfiguration.uri.path;
    } catch (_) {
      return;
    }
    SunmiCam.setHeld(this, loc != path);
  }

  void dispose() {
    _disposed = true;
    _delegate?.removeListener(_onRoute);
    _delegate = null;
    _sub?.cancel();
    _sub = null;
    if (_attached) {
      _attached = false;
      unawaited(SunmiCam.removeUser(this));
    }
  }
}
