import 'dart:convert';

import '../api/api_client.dart';

/// 2026-12-13 («Вид чека» и печать штрихкодов): общие настройки магазина, которые касса ПК хранит на сервере (SettingsCloudSync →
/// `api/main/app-settings/nurmarket-kassa/`). Телефон их ЧИТАЕТ (как режим магазина в shop_mode.dart) и сам ничего туда не пишет; исключение — отдельная кнопка «Сохранить для всех касс» редакторов чека и этикеток ([KassaSettingsWrite]):
/// ключи кассы живут по правилам кассы, чужой PATCH мог бы испортить вид чека ПК.
class KassaSettings {
  KassaSettings._();

  static const path = 'api/main/app-settings/nurmarket-kassa/';

  /// Поле `settings` ответа; null — нет связи, нет доступа или ответ непонятен.
  static Future<Map<String, dynamic>?> fetch(ApiClient api, {Duration timeout = const Duration(seconds: 8)}) async {
    try {
      final data = await api.get(path, timeout: timeout);
      if (data is Map && data['settings'] is Map) return (data['settings'] as Map).cast<String, dynamic>();
      if (data is Map && data.containsKey('settings') && data['settings'] == null) return <String, dynamic>{};
    } catch (_) {
      // нет связи — как будто настроек нет
    }
    return null;
  }

  /// Ключи покупки «Редактор этикеток», «Редактор ценников», «Массовая печать ценников»: любой включён — печать этикеток на «Старте» открыта
  /// (как PaidTools.IsOpen(LabelPrinter) кассы).
  static bool labelKeysUnlocked(Map<dynamic, dynamic>? settings) {
    if (settings == null) return false;
    bool on(Object? v) => v == true || (v is String && v.trim().toLowerCase() == 'true');
    return on(settings['LabelEditorUnlocked']) || on(settings['PriceTagEditorUnlocked']) || on(settings['BulkPriceTagUnlocked']);
  }
}

/// Итог записи общей настройки на сервер ([KassaSettingsWrite.pushIfUnchanged]).
enum KassaPushResult { ok, offline, changed, forbidden, failed }

/// 2026-12-13 (редактор чека и этикеток): запись ОДНОЙ общей настройки магазина «для всех касс» — по отдельной кнопке владельца или администратора, не сама собой.
/// Как у кассы ПК (SettingsCloudSync.PatchAsync): PATCH `api/main/app-settings/nurmarket-kassa/` с телом `{ключ: значение}` — сервер сливает верхний уровень,
/// null удаляет ключ; значение шаблона — строка JSON (так хранит касса). Перед записью ключ читается ещё раз: если он изменился с момента, когда телефон его читал
/// (кто-то правил шаблон на кассе), запись не делается — [KassaPushResult.changed].
class KassaSettingsWrite {
  KassaSettingsWrite._();

  /// Значение ключа как строка JSON: строка остаётся строкой, объект и список кодируются; нет значения — null.
  static String? stringOf(Map<dynamic, dynamic>? settings, String key) {
    final v = settings?[key];
    if (v == null) return null;
    if (v is String) return v.trim().isEmpty ? null : v;
    try {
      return jsonEncode(v);
    } catch (_) {
      return null;
    }
  }

  /// Одно и то же значение (пробелы и порядок записи не важны, пока JSON тот же).
  static bool same(String? a, String? b) {
    if ((a ?? '').trim().isEmpty && (b ?? '').trim().isEmpty) return true;
    if (a == null || b == null) return false;
    if (a == b) return true;
    try {
      return jsonEncode(jsonDecode(a)) == jsonEncode(jsonDecode(b));
    } catch (_) {
      return false;
    }
  }

  /// Записать [value] (null — удалить ключ) в [key], если на сервере сейчас то же, что телефон читал ([expected]).
  static Future<KassaPushResult> pushIfUnchanged(ApiClient api, String key, String? value, {required String? expected}) async {
    final now = await KassaSettings.fetch(api, timeout: const Duration(seconds: 10));
    if (now == null) return KassaPushResult.offline;
    if (!same(stringOf(now, key), expected)) return KassaPushResult.changed;
    try {
      await api.patch(KassaSettings.path, body: {key: value});
      return KassaPushResult.ok;
    } on ApiException catch (e) {
      return e.status == 403 ? KassaPushResult.forbidden : KassaPushResult.failed;
    } catch (_) {
      return KassaPushResult.failed;
    }
  }
}
