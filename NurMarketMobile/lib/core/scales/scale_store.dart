import 'dart:convert';

import '../db/database.dart';
import 'cas.dart';
import 'dahua_tm.dart';
import 'massak.dart';
import 'plu_planner.dart';
import 'rongta_udp.dart';
import 'scale_secrets.dart';
import 'shtrikh_print.dart';

/// 2026-12-13 (режим кассы для терминалов, пакет Г): весы этого телефона/терминала — список профилей в настройках приложения (`scales.profiles`,
/// схема базы не меняется; привязан к аккаунту: чужой аккаунт чужих весов не видит). Как label-scales.json кассы ПК, но без PLU-таблицы: номер ячейки
/// — PLU товара на сервере (общий с кассой ПК), в профиле только то, что УЖЕ подтверждено весами («что на весах»), чтобы повтор после обрыва шёл с места.

/// 2026-12-13 (весы всех марок кассы ПК): к Rongta и TM-30F добавлены CAS (CL5000J/CL3000 по сети), Масса-К (серии R/SL) и Штрих-ПРИНТ (прямой режим по сети).
/// Сохранённые раньше профили Rongta/TM-30F читаются как прежде: новых полей у них нет — берутся значения по умолчанию (как в кассе ПК).
enum ScaleBrand { rongta, tm, cas, massak, shtrikh }

extension ScaleBrandX on ScaleBrand {
  int get defaultPort => switch (this) {
    ScaleBrand.rongta => RongtaUdpProtocol.defaultPort,
    ScaleBrand.tm => DahuaTmProtocol.defaultPort,
    ScaleBrand.cas => CasProtocol.defaultPort,
    ScaleBrand.massak => MassaKProtocol.defaultPort,
    ScaleBrand.shtrikh => ShtrikhPrintProtocol.defaultPort,
  };
  String get code => switch (this) {
    ScaleBrand.rongta => 'rongta',
    ScaleBrand.tm => 'tm',
    ScaleBrand.cas => 'cas',
    ScaleBrand.massak => 'massak',
    ScaleBrand.shtrikh => 'shtrikh',
  };
  static ScaleBrand parse(Object? v) => switch ('$v') {
    'tm' => ScaleBrand.tm,
    'cas' => ScaleBrand.cas,
    'massak' => ScaleBrand.massak,
    'shtrikh' => ScaleBrand.shtrikh,
    _ => ScaleBrand.rongta,
  };

  /// Протокол марки по UDP (Rongta — карточки на 5001, Штрих-ПРИНТ — всё на UDP); у остальных — TCP.
  bool get udpPort => this == ScaleBrand.rongta || this == ScaleBrand.shtrikh;

  /// Марки, не проверенные на настоящих весах (в кассе ПК CAS и Масса-К помечены так же; Штрих-ПРИНТ проверен только опознанием и портом 1111 на весах владельца 22.09).
  bool get unverified => this == ScaleBrand.cas || this == ScaleBrand.massak;
}

/// Модели CAS как в кассе ПК (CasScaleSettings): по сети — CL5000J и CL3000; остальные в кассе ПК получают только файл для программы CL-Works (на телефоне отправки нет).
const casModels = ['cl5000j', 'cl3000', 'cl5500', 'cl5200', 'cl7200', 'lp16'];
bool casIsNetworkModel(String? model) => model == 'cl5000j' || model == 'cl3000';

class ScaleProfile {
  final String id;
  final String name;
  final ScaleBrand brand;
  final String ip;

  /// Rongta: UDP-порт карточек (5001); TM-30F: TCP-порт «!0V» (4001); CAS: TCP 20304; Масса-К: TCP 5001; Штрих-ПРИНТ: UDP 1111 (порт из системного меню весов).
  /// (Первый шаг Rongta — «!0V» на TCP 4001 — порт не настраивается, как в кассе.)
  final int port;

  /// Знаки цены на весах («Price point», по умолчанию 2): 12,50 сом при 2 знаках → 1250 в поле цены. У Штрих-ПРИНТ знаки читаются С САМИХ ВЕСОВ (как в кассе ПК),
  /// у Масса-К цена всегда в тыйынах (2 знака) — это поле для них не используется.
  final int pricePoint;

  /// Срок годности для всех товаров (дни, 0 — не печатать), «префикс штрихкода» (отдел, 2 цифры; 20 по умолчанию) — как в настройках весов кассы.
  final int shelfLifeDays;
  final int barcodePrefix;

  /// Rongta: тип штрихкода карточки (по умолчанию 07, проверено 13.11.2026).
  final int barcodeType;

  /// CAS: модель (casModels); у остальных марок пусто. Модели без сети (CL5500…) — в кассе ПК только файл для CL-Works.
  final String model;

  /// CAS: «Отдел на весах» 1…99 (по умолчанию 1: весы ищут товар в ТЕКУЩЕМ отделе, а префикс штрихкода — отдельная настройка).
  final int department;

  /// CAS: номер формата штрихкода на весах (0 — как настроено на весах, 0…99) и номер формата этикетки (0 — по умолчанию, 0…999).
  final int barcodeNumber;
  final int labelNumber;

  /// Масса-К: название латиницей (если на этикетке вместо букв мусор), «проверено на весах» (владелец подтвердил, что этикетка вышла верно) и «больше не спрашивать».
  final bool latinNames;
  final bool verified;
  final bool skipConfirm;

  /// Автоотправка изменённых товаров (по умолчанию ВЫКЛЮЧЕНА; работает только пока приложение открыто, у владельца и администратора) и итог последней.
  final bool autoSend;
  final int? autoSendAt;
  final int autoSendCount;
  final String autoSendError;

  /// Штрих-ПРИНТ: клавиши быстрого доступа: id товара → номер клавиши. Пишутся на весы ТОЛЬКО отдельной кнопкой после подтверждения со списком.
  final Map<String, int> hotkeys;

  /// «Старые» ячейки (товар переехал на другой PLU, а старая ячейка осталась на весах): номер → название. Стираются ТОЛЬКО по подтверждению со списком.
  final Map<int, String> staleSlots;

  /// Пароль администратора Штрих-ПРИНТ (4 цифры). В настройках приложения НЕ хранится (ScaleSecrets — защищённое хранилище) и в журнал не пишется.
  final String? password;

  /// Что подтверждено весами: id товара → запись.
  final Map<String, ScaleSentPlu> sent;

  /// Последняя проверка связи: миллисекунды с 1970 и результат (null — не проверяли).
  final int? checkedAt;
  final bool? checkOk;

  const ScaleProfile({
    required this.id,
    required this.name,
    required this.brand,
    required this.ip,
    required this.port,
    this.pricePoint = 2,
    this.shelfLifeDays = 0,
    this.barcodePrefix = 20,
    this.barcodeType = RongtaUdpProtocol.recommendedBarcodeType,
    this.model = '',
    this.department = 1,
    this.barcodeNumber = 0,
    this.labelNumber = 0,
    this.latinNames = false,
    this.verified = false,
    this.skipConfirm = false,
    this.autoSend = false,
    this.autoSendAt,
    this.autoSendCount = 0,
    this.autoSendError = '',
    this.hotkeys = const {},
    this.staleSlots = const {},
    this.password,
    this.sent = const {},
    this.checkedAt,
    this.checkOk,
  });

  /// Профиль новой марки с настройками по умолчанию, как в кассе ПК.
  factory ScaleProfile.fresh({required String id, required String name, required ScaleBrand brand, String ip = '', int? port}) => ScaleProfile(
    id: id,
    name: name,
    brand: brand,
    ip: ip,
    port: port ?? brand.defaultPort,
    model: brand == ScaleBrand.cas ? 'cl5000j' : '',
    password: brand == ScaleBrand.shtrikh ? ShtrikhPrintProtocol.defaultPassword : null,
  );

  ScaleProfile copyWith({
    String? name,
    ScaleBrand? brand,
    String? ip,
    int? port,
    int? pricePoint,
    int? shelfLifeDays,
    int? barcodePrefix,
    int? barcodeType,
    String? model,
    int? department,
    int? barcodeNumber,
    int? labelNumber,
    bool? latinNames,
    bool? verified,
    bool? skipConfirm,
    bool? autoSend,
    int? autoSendAt,
    int? autoSendCount,
    String? autoSendError,
    Map<String, int>? hotkeys,
    Map<int, String>? staleSlots,
    String? password,
    bool clearPassword = false,
    Map<String, ScaleSentPlu>? sent,
    int? checkedAt,
    bool? checkOk,
  }) => ScaleProfile(
    id: id,
    name: name ?? this.name,
    brand: brand ?? this.brand,
    ip: ip ?? this.ip,
    port: port ?? this.port,
    pricePoint: pricePoint ?? this.pricePoint,
    shelfLifeDays: shelfLifeDays ?? this.shelfLifeDays,
    barcodePrefix: barcodePrefix ?? this.barcodePrefix,
    barcodeType: barcodeType ?? this.barcodeType,
    model: model ?? this.model,
    department: department ?? this.department,
    barcodeNumber: barcodeNumber ?? this.barcodeNumber,
    labelNumber: labelNumber ?? this.labelNumber,
    latinNames: latinNames ?? this.latinNames,
    verified: verified ?? this.verified,
    skipConfirm: skipConfirm ?? this.skipConfirm,
    autoSend: autoSend ?? this.autoSend,
    autoSendAt: autoSendAt ?? this.autoSendAt,
    autoSendCount: autoSendCount ?? this.autoSendCount,
    autoSendError: autoSendError ?? this.autoSendError,
    hotkeys: hotkeys ?? this.hotkeys,
    staleSlots: staleSlots ?? this.staleSlots,
    password: clearPassword ? null : (password ?? this.password),
    sent: sent ?? this.sent,
    checkedAt: checkedAt ?? this.checkedAt,
    checkOk: checkOk ?? this.checkOk,
  );

  /// В настройки приложения (JSON) пароль НЕ попадает никогда.
  Map<String, dynamic> toJson() => {
    'id': id,
    'name': name,
    'brand': brand.code,
    'ip': ip,
    'port': port,
    'pricePoint': pricePoint,
    'shelfLifeDays': shelfLifeDays,
    'barcodePrefix': barcodePrefix,
    'barcodeType': barcodeType,
    if (model.isNotEmpty) 'model': model,
    if (brand == ScaleBrand.cas) ...{'department': department, 'barcodeNumber': barcodeNumber, 'labelNumber': labelNumber},
    if (brand == ScaleBrand.massak) ...{'latinNames': latinNames, 'verified': verified, 'skipConfirm': skipConfirm},
    if (autoSend) 'autoSend': true,
    if (autoSendAt != null) 'autoSendAt': autoSendAt,
    if (autoSendCount != 0) 'autoSendCount': autoSendCount,
    if (autoSendError.isNotEmpty) 'autoSendError': autoSendError,
    if (hotkeys.isNotEmpty) 'hotkeys': hotkeys,
    if (staleSlots.isNotEmpty) 'staleSlots': {for (final e in staleSlots.entries) '${e.key}': e.value},
    'sent': {for (final e in sent.entries) e.key: e.value.toJson()},
    if (checkedAt != null) 'checkedAt': checkedAt,
    if (checkOk != null) 'checkOk': checkOk,
  };

  static ScaleProfile? fromJson(Object? raw) {
    if (raw is! Map) return null;
    final id = '${raw['id'] ?? ''}';
    if (id.isEmpty) return null;
    int n(String k, int def, int lo, int hi) {
      final v = raw[k];
      final x = v is num ? v.toInt() : int.tryParse('${v ?? ''}');
      return x == null || x < lo || x > hi ? def : x;
    }

    final brand = ScaleBrandX.parse(raw['brand']);
    final sent = <String, ScaleSentPlu>{};
    final rawSent = raw['sent'];
    if (rawSent is Map) {
      rawSent.forEach((k, v) {
        final s = ScaleSentPlu.fromJson(v);
        if (s != null) sent['$k'] = s;
      });
    }
    final hotkeys = <String, int>{};
    final rawKeys = raw['hotkeys'];
    if (rawKeys is Map) {
      rawKeys.forEach((k, v) {
        final x = v is num ? v.toInt() : int.tryParse('$v');
        if (x != null && x >= 1 && x <= 255) hotkeys['$k'] = x;
      });
    }
    final stale = <int, String>{};
    final rawStale = raw['staleSlots'];
    if (rawStale is Map) {
      rawStale.forEach((k, v) {
        final x = int.tryParse('$k');
        if (x != null && x >= 1 && x <= 999999) stale[x] = '$v';
      });
    }
    final model = '${raw['model'] ?? ''}';
    return ScaleProfile(
      id: id,
      name: '${raw['name'] ?? ''}',
      brand: brand,
      ip: '${raw['ip'] ?? ''}',
      port: n('port', brand.defaultPort, 1, 65535),
      pricePoint: n('pricePoint', 2, 0, 3),
      shelfLifeDays: n('shelfLifeDays', 0, 0, 999),
      barcodePrefix: n('barcodePrefix', 20, 0, 99),
      barcodeType: n('barcodeType', RongtaUdpProtocol.recommendedBarcodeType, 0, 99),
      model: brand == ScaleBrand.cas ? (casModels.contains(model) ? model : 'cl5000j') : '',
      department: n('department', 1, 1, 99),
      barcodeNumber: n('barcodeNumber', 0, 0, 99),
      labelNumber: n('labelNumber', 0, 0, 999),
      latinNames: raw['latinNames'] == true,
      verified: raw['verified'] == true,
      skipConfirm: raw['skipConfirm'] == true && raw['verified'] == true, // как в кассе ПК: «не спрашивать» действует только при «проверено на весах»
      autoSend: raw['autoSend'] == true,
      autoSendAt: raw['autoSendAt'] is num ? (raw['autoSendAt'] as num).toInt() : null,
      autoSendCount: n('autoSendCount', 0, 0, 1 << 30),
      autoSendError: '${raw['autoSendError'] ?? ''}',
      hotkeys: hotkeys,
      staleSlots: stale,
      sent: sent,
      checkedAt: raw['checkedAt'] is num ? (raw['checkedAt'] as num).toInt() : null,
      checkOk: raw['checkOk'] is bool ? raw['checkOk'] as bool : null,
    );
  }

  /// Хватает ли данных, чтобы подключаться (IP — IPv4).
  bool get hasAddress => RegExp(r'^\d{1,3}(\.\d{1,3}){3}$').hasMatch(ip.trim());

  /// Модель CAS отправляется по сети (CL5000J, CL3000); у остальных марок — всегда да.
  bool get networkModel => brand != ScaleBrand.cas || casIsNetworkModel(model);

  /// Автоотправку можно включить: как в кассе ПК (ScaleAutoSendPolicy) — Rongta, TM-30F и Штрих-ПРИНТ напрямую по сети; Масса-К только после «проверено на весах»; CAS — нет.
  bool get autoSendSupported => switch (brand) {
    ScaleBrand.rongta || ScaleBrand.tm || ScaleBrand.shtrikh => true,
    ScaleBrand.massak => verified,
    ScaleBrand.cas => false,
  };
}

/// Хранилище профилей весов в настройках телефона. Привязано к аккаунту [owner] (OutboxMeta.ownerOf): профили другого аккаунта не читаются.
/// Пароли весов — в [ScaleSecrets] (защищённое хранилище), не в JSON настроек.
class ScaleStore {
  final AppDatabase db;
  final ScaleSecrets secrets;
  static const key = 'scales.profiles';
  ScaleStore(this.db, {ScaleSecrets? secrets}) : secrets = secrets ?? MemoryScaleSecrets();

  Future<List<ScaleProfile>> load(String owner) async {
    try {
      final raw = await db.getSetting(key);
      if (raw == null || raw.isEmpty) return [];
      final m = jsonDecode(raw);
      if (m is! Map || m['owner'] != owner || m['scales'] is! List) return [];
      final list = [
        for (final e in m['scales'] as List)
          ?ScaleProfile.fromJson(e),
      ];
      // пароль только Штрих-ПРИНТ; нет сохранённого — по умолчанию «0030», как в кассе ПК
      return [
        for (final p in list)
          if (p.brand == ScaleBrand.shtrikh) p.copyWith(password: await secrets.read(p.id) ?? ShtrikhPrintProtocol.defaultPassword) else p,
      ];
    } catch (_) {
      return []; // испорченная запись — как будто весов нет (настройки весов не стоят потери данных продаж)
    }
  }

  Future<void> save(String owner, List<ScaleProfile> scales) async {
    // пароли — в защищённое хранилище; профили, которых больше нет (удалены или чужой аккаунт), забывают свой пароль
    final keep = {for (final s in scales) s.id};
    try {
      final raw = await db.getSetting(key);
      if (raw != null && raw.isNotEmpty) {
        final m = jsonDecode(raw);
        if (m is Map && m['scales'] is List) {
          for (final e in m['scales'] as List) {
            final id = e is Map ? '${e['id'] ?? ''}' : '';
            if (id.isNotEmpty && !keep.contains(id)) await secrets.delete(id);
          }
        }
      }
    } catch (_) {}
    for (final s in scales) {
      if (s.brand == ScaleBrand.shtrikh && s.password != null) await secrets.write(s.id, s.password);
    }
    await db.setSetting(key, jsonEncode({'v': 2, 'owner': owner, 'scales': [for (final s in scales) s.toJson()]}));
  }

  /// Новый идентификатор профиля.
  static String newId() => DateTime.now().microsecondsSinceEpoch.toRadixString(36);
}
