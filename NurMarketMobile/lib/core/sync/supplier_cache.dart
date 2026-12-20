import 'dart:convert';

import 'package:flutter/foundation.dart';

import '../api/api_client.dart';
import '../db/database.dart';
import '../util/audit.dart';
import 'outbox_meta.dart';

// 2026-11-28 (жалоба владельца: «если интернет пропал, поставщики не грузятся»): список поставщиков (`GET api/main/clients/?type=suppliers`)
// после каждой удачной загрузки сохраняется в базе телефона (таблица настроек, ключ [key], как кэш партий `batches.cache.v1`), с владельцем —
// логином аккаунта. Нет связи / сервер не ответил / тайм-аут — список берётся из этой копии сразу, экраны показывают плашку «Данные из
// сохранённой копии (нет связи)» ([stale]). Чужая копия (другой аккаунт) не читается; выход и смена аккаунта стирают настройки (AccountSwitch.wipeAll).
// Схема базы не меняется.
class SupplierCache {
  static const key = 'suppliers.cache.v1';

  /// Последний список поставщиков взят из сохранённой копии (связи не было). Сбрасывается удачной загрузкой.
  static final stale = ValueNotifier<bool>(false);

  static const _fields = ['id', 'full_name', 'name', 'llc', 'phone', 'inn', 'type'];

  /// Сбой связи или сервера (а не «нет права» / ошибка запроса): можно показать сохранённую копию.
  static bool isNetworkError(Object e) => e is! ApiException || e.status == null || e.status == 408 || e.status == 429 || e.status! >= 500;

  static Future<void> save(AppDatabase db, String owner, List<Map<String, dynamic>> rows) async {
    final slim = [
      for (final m in rows) {for (final f in _fields) if (m[f] != null && m[f] is! Map && m[f] is! List) f: m[f]},
    ];
    await db.setSetting(key, jsonEncode({'owner': owner, 'at': DateTime.now().toIso8601String(), 'rows': slim}));
  }

  /// Копия этого аккаунта; null — нет копии или она чужая/битая.
  static Future<List<Map<String, dynamic>>?> read(AppDatabase db, String owner) async {
    try {
      final raw = await db.getSetting(key);
      if (raw == null || raw.isEmpty) return null;
      final m = jsonDecode(raw);
      if (m is! Map || '${m['owner'] ?? ''}' != owner) return null;
      final rows = m['rows'];
      if (rows is! List) return null;
      return [for (final r in rows) if (r is Map) r.cast<String, dynamic>()];
    } catch (e) {
      Audit.logThrottled('suppliers.cacheRead', 'поставщики: копия не прочитана: $e'); // 2026-12-18 (аудит 18.12): раньше молча
      return null;
    }
  }

  /// Строки поставщиков: с сервера (и в копию) или, при сбое связи, из копии. Копии нет — ошибка как была.
  static Future<List<Map<String, dynamic>>> fetch(ApiClient api, AppDatabase db, {Duration timeout = const Duration(seconds: 8)}) async {
    final owner = OutboxMeta.ownerOf(api.session);
    try {
      final data = await api.get('api/main/clients/', query: {'type': 'suppliers', 'page_size': 500}, timeout: timeout);
      final rows = asList(data);
      try {
        await save(db, owner, rows);
      } catch (e) {
        Audit.logThrottled('suppliers.cacheSave', 'поставщики: копия не записана: $e'); // 2026-12-18 (аудит 18.12)
        // база занята — копия обновится в следующий раз
      }
      stale.value = false;
      return rows;
    } catch (e) {
      if (!isNetworkError(e)) rethrow;
      final cached = await read(db, owner);
      if (cached == null) rethrow;
      stale.value = true;
      return cached;
    }
  }
}
