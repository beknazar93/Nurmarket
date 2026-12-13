import 'dart:convert';

import 'package:flutter/foundation.dart' show ValueNotifier;

import '../api/api_client.dart';
import '../db/database.dart';
import '../tester/tester_mode.dart' show AppBuild;

/// 2026-12-10 (П1 аудита 10.12, просьба бэкенда): модули-функции компании — `GET api/users/func-modules/` (как FuncModules / FuncModuleAccess кассы).
/// Доступ к функции = (старое правило как раньше) ИЛИ (соответствующий модуль включён). Модуль только ДОБАВЛЯЕТ доступ — у кого функция открыта
/// по старому правилу, она остаётся открытой; нет ответа сервера (старый сервер, нет связи) — модуль ничего не открывает, всё как раньше.
/// Модуль, которому нужна версия приложения новее нашей (`min_app_version`), не открывает ничего: экран пишет «Обновите приложение до X».

/// Коды 11 модулей-функций сервера (не путать с модулями сфер).
class FuncModuleIds {
  FuncModuleIds._();
  static const stockPro = 'stock_pro', purchasing = 'purchasing', branches = 'branches', labelsScales = 'labels_scales', analyticsPro = 'analytics_pro';
  static const clientsLoyalty = 'clients_loyalty', debtsPro = 'debts_pro', staffPay = 'staff_pay', aiNur = 'ai_nur', onlineStore = 'online_store', kassaPlus = 'kassa_plus';
  static const all = [stockPro, purchasing, branches, labelsScales, analyticsPro, clientsLoyalty, debtsPro, staffPay, aiNur, onlineStore, kassaPlus];
}

class FuncModuleItem {
  final String id;
  final bool enabled;

  /// default / added / purchased / trial / legacy / removed … как прислал сервер, строчными.
  final String source;
  final DateTime? until;
  final String? minAppVersion;
  final double? monthly;
  final double? priceStart;
  final bool freeOnPlan;
  final Map<String, String> names;
  const FuncModuleItem({
    required this.id,
    this.enabled = false,
    this.source = '',
    this.until,
    this.minAppVersion,
    this.monthly,
    this.priceStart,
    this.freeOnPlan = false,
    this.names = const {},
  });

  /// Цена в месяц: `monthly`, а если он 0 или пуст — `price_start`. null — сервер цену не прислал.
  double? get price => (monthly ?? 0) > 0 ? monthly : ((priceStart ?? 0) > 0 ? priceStart : null);

  /// Версия приложения не ниже `min_app_version` (поля нет или оно непонятно — подходит).
  bool meetsMinVersion([String? app]) => versionAtLeast(app ?? AppBuild.version, minAppVersion);
}

/// Версия [have] не ниже [need] (по числам через точку). Пустая или непонятная [need] — true.
bool versionAtLeast(String have, String? need) {
  final n = (need ?? '').trim();
  if (n.isEmpty) return true;
  List<int>? parse(String v) {
    final parts = v.trim().split(RegExp(r'[+\-]')).first.split('.');
    final out = <int>[];
    for (final p in parts) {
      final x = int.tryParse(p);
      if (x == null) return null;
      out.add(x);
    }
    return out.isEmpty ? null : out;
  }

  final a = parse(have);
  final b = parse(n);
  if (a == null || b == null) return true;
  for (var i = 0; i < 4; i++) {
    final x = i < a.length ? a[i] : 0;
    final y = i < b.length ? b[i] : 0;
    if (x != y) return x > y;
  }
  return true;
}

class FuncModulesSnapshot {
  final String plan;
  final List<FuncModuleItem> items;
  const FuncModulesSnapshot({this.plan = '', this.items = const []});

  FuncModuleItem? item(String id) {
    for (final i in items) {
      if (i.id.toLowerCase() == id.toLowerCase()) return i;
    }
    return null;
  }

  /// null — это не ответ модулей-функций (нет items[]).
  static FuncModulesSnapshot? parse(Object? root) {
    if (root is! Map) return null;
    var r = root;
    if (r['items'] is! List && r['data'] is Map) r = r['data'] as Map;
    final raw = r['items'];
    if (raw is! List) return null;
    String? s(Object? v) {
      final t = v is String ? v : (v is num ? '$v' : null);
      return t == null || t.trim().isEmpty ? null : t.trim();
    }

    double? n(Object? v) => v is num ? v.toDouble() : double.tryParse((s(v) ?? '').replaceAll(',', '.'));
    final out = <FuncModuleItem>[];
    for (final e in raw) {
      if (e is! Map) continue;
      final id = s(e['id']) ?? s(e['code']);
      if (id == null || out.any((x) => x.id.toLowerCase() == id.toLowerCase())) continue;
      final names = <String, String>{};
      final nm = e['name'] ?? e['names'];
      if (nm is String && nm.trim().isNotEmpty) names['ru'] = nm.trim();
      if (nm is Map) {
        for (final x in nm.entries) {
          if (x.value is String && (x.value as String).trim().isNotEmpty) names['${x.key}'] = (x.value as String).trim();
        }
      }
      out.add(
        FuncModuleItem(
          id: id,
          enabled: e['enabled'] == true,
          source: (s(e['source']) ?? '').toLowerCase(),
          until: DateTime.tryParse(s(e['until']) ?? ''),
          minAppVersion: s(e['min_app_version']),
          monthly: n(e['monthly']),
          priceStart: n(e['price_start']),
          freeOnPlan: e['free_on_plan'] == true,
          names: names,
        ),
      );
    }
    return FuncModulesSnapshot(plan: s(r['plan']) ?? '', items: out);
  }
}

/// Таблица «модуль-функция → какие коды функций компании (company.features) он открывает» — как FuncModuleAccess.Map кассы.
/// Модули без записи (stock_pro, branches, kassa_plus) по старым кодам не закрывались: их действие — только права сотрудника.
class FuncModuleAccess {
  FuncModuleAccess._();

  static const Map<String, List<String>> opens = {
    FuncModuleIds.purchasing: ['restock'],
    FuncModuleIds.labelsScales: ['scales'],
    FuncModuleIds.analyticsPro: ['sales_analytics', 'analytics_export', 'shift_analytics'],
    FuncModuleIds.clientsLoyalty: ['clients'],
    FuncModuleIds.debtsPro: ['debts'],
    FuncModuleIds.staffPay: ['salary'],
    FuncModuleIds.aiNur: ['ai'],
    FuncModuleIds.onlineStore: ['telegram_bot'],
  };

  /// Модуль включён: сервер прислал enabled, срок не вышел (`until`), версия приложения не ниже `min_app_version`.
  /// Нет ответа сервера по модулям — false (модуль ничего не открывает).
  static bool isOn(FuncModulesSnapshot? snap, String moduleId, {String? app, DateTime? today}) {
    final it = snap?.item(moduleId);
    if (it == null || !it.enabled) return false;
    if (!it.meetsMinVersion(app)) return false;
    final until = it.until;
    final now = today ?? DateTime.now();
    if (until != null && DateTime(until.toLocal().year, until.toLocal().month, until.toLocal().day).isBefore(DateTime(now.year, now.month, now.day))) return false;
    return true;
  }

  /// Модуль включён, но версия приложения ниже `min_app_version` — нужно обновить приложение. Возвращает нужную версию, иначе null.
  static String? needsUpdate(FuncModulesSnapshot? snap, String moduleId, {String? app}) {
    final it = snap?.item(moduleId);
    if (it == null || it.minAppVersion == null || it.meetsMinVersion(app)) return null;
    return it.minAppVersion;
  }

  /// Функция компании (код как в `company.features`) открыта каким-то включённым модулем. Правило везде одно:
  /// «старое правило ИЛИ модуль» — вызывающий сам складывает результат со старым правилом, ничего не отнимая.
  static bool opensFeature(FuncModulesSnapshot? snap, String featureCode, {String? app, DateTime? today}) {
    for (final e in opens.entries) {
      if (e.value.contains(featureCode) && isOn(snap, e.key, app: app, today: today)) return true;
    }
    return false;
  }
}

/// Последний ответ `users/func-modules/` текущего аккаунта (память + кэш в настройках телефона). Сбой запроса прошлый ответ не стирает.
class FuncModules {
  FuncModules._();

  static const _cacheKey = 'func.modules';
  static FuncModulesSnapshot? _snap;
  static String? _owner;
  static DateTime? _at;

  /// 2026-12-13: сообщает экранам с замками (PaidTools), что список модулей изменился (кэш прочитан, ответ сервера, выход).
  static final ValueNotifier<int> changes = ValueNotifier(0);

  /// Текущий ответ (только для аккаунта, который его получил).
  static FuncModulesSnapshot? get snapshot => _snap;

  static Future<void> loadCached(AppDatabase db, String owner) async {
    try {
      final raw = await db.getSetting(_cacheKey);
      if (raw == null || raw.isEmpty) return;
      final m = (jsonDecode(raw) as Map).cast<String, dynamic>();
      if (m['owner'] != owner) return;
      final s = FuncModulesSnapshot.parse(m['data']);
      if (s != null) {
        _snap = s;
        _owner = owner;
        changes.value++;
      }
    } catch (_) {
      // кэш — удобство
    }
  }

  static Future<bool> refreshIfStale(ApiClient api, AppDatabase db, String owner, {Duration maxAge = const Duration(hours: 6)}) async {
    final at = _at;
    if (at != null && _owner == owner && DateTime.now().difference(at) < maxAge) return true;
    return refresh(api, db, owner);
  }

  /// Спросить сервер. true — ответ получен. 404/405/501 (старый сервер) — модулей нет, прошлый ответ сбрасывается. Другой сбой — прошлый ответ остаётся.
  static Future<bool> refresh(ApiClient api, AppDatabase db, String owner) async {
    try {
      final data = await api.get('api/users/func-modules/', timeout: const Duration(seconds: 15));
      final s = FuncModulesSnapshot.parse(data);
      if (s == null) return false;
      _snap = s;
      _owner = owner;
      _at = DateTime.now();
      changes.value++;
      try {
        await db.setSetting(_cacheKey, jsonEncode({'owner': owner, 'at': DateTime.now().toIso8601String(), 'data': data}));
      } catch (_) {}
      return true;
    } on ApiException catch (e) {
      if (e.status == 404 || e.status == 405 || e.status == 501) {
        _snap = null;
        _at = DateTime.now();
        changes.value++;
      }
      return false;
    } catch (_) {
      return false;
    }
  }

  /// Выход / смена аккаунта.
  static void reset() {
    _snap = null;
    _owner = null;
    _at = null;
    changes.value++;
  }

  /// Только для тестов.
  static void debugSet(FuncModulesSnapshot? s, {String owner = 'test'}) {
    _snap = s;
    _owner = s == null ? null : owner;
    _at = null;
    changes.value++;
  }
}
