import 'dart:convert';

import 'package:flutter/foundation.dart' show ValueNotifier;

import '../api/api_client.dart';
import '../db/database.dart';
import '../util/audit.dart';

/// 2026-12-19 (аудит тарифов 19.12, п. 1): срок подписки компании — `end_date` из `GET api/users/company/` (как `BillingAccess` и `CompanyInfoService` кассы).
/// Мобилка раньше это поле не читала: владелец не видел, когда кончается подписка. Здесь только данные: дата, дни до конца и ступень напоминания
/// (7 / 3 / 1 дн., как `BillingAccess.ReminderStep` кассы); показывает их плашка `SubscriptionBanner`. Продажу срок не блокирует никогда.
/// Срок подписки: [active] — действует, [grace] — окончилась, идут 3 льготных дня (работа с предупреждением), [expired] — льгота вышла.
enum SubscriptionPhase { active, grace, expired }

class SubscriptionEnd {
  SubscriptionEnd._();

  static const _cacheKey = 'subscription.end';
  static const _staleAfter = Duration(hours: 6);

  /// (аккаунт, последний день подписки). Нет даты / нет ответа — null. Аккаунт нужен, чтобы дата прошлого входа не показывалась новому.
  static final ValueNotifier<(String, DateTime)?> state = ValueNotifier(null);

  /// Ступень, которую владелец закрыл крестиком в этом запуске (повторно не навязываем; на следующий запуск — снова).
  static final ValueNotifier<int?> hiddenStep = ValueNotifier(null);

  static String? _checkedOwner;
  static DateTime? _checkedAt;

  /// 2026-12-19 (как `SubscriptionTerm` кассы): часовой пояс Бишкека (UTC+6, без летнего времени) и льгота после окончания подписки.
  static const bishkek = Duration(hours: 6);
  static const graceDays = 3;

  /// Момент окончания подписки (UTC) из поля `end_date`. Дата без времени («2026-12-25») действует ДО КОНЦА этого дня по Бишкеку включительно;
  /// со временем — как есть. Пусто и непонятное — null.
  static DateTime? parse(Object? raw) {
    final t = '${raw ?? ''}'.trim();
    if (t.isEmpty) return null;
    final m = RegExp(r'^(\d{4})-(\d{2})-(\d{2})$').firstMatch(t);
    if (m != null) {
      final midnight = DateTime.utc(int.parse(m[1]!), int.parse(m[2]!), int.parse(m[3]!)); // 00:00 этого дня по Бишкеку, считая его UTC
      return midnight.add(const Duration(days: 1)).subtract(bishkek).subtract(const Duration(milliseconds: 1));
    }
    return DateTime.tryParse(t)?.toUtc();
  }

  /// Календарный день момента [t] по Бишкеку (полночь UTC условного дня — только для сравнения дней).
  static DateTime _day(DateTime t) {
    final b = t.toUtc().add(bishkek);
    return DateTime.utc(b.year, b.month, b.day);
  }

  /// Дней до конца по календарю Бишкека: сегодня — 0, вчера — −1 (дата без времени — до конца дня включительно).
  static int daysLeft(DateTime end, DateTime now) => _day(end).difference(_day(now)).inDays;

  /// Ступень напоминания, как `BillingAccess.ReminderStep` кассы: 7 (7–4 дня), 3 (3–2), 1 (завтра и сегодня), 0 — рано, −1 — просрочена.
  static int reminderStep(int days) => days < 0 ? -1 : (days <= 1 ? 1 : (days <= 3 ? 3 : (days <= 7 ? 7 : 0)));

  /// «ДД.ММ.ГГГГ» (день окончания по Бишкеку).
  static String format(DateTime end) {
    final d = _day(end);
    return '${d.day.toString().padLeft(2, '0')}.${d.month.toString().padLeft(2, '0')}.${d.year}';
  }

  /// «ДД.ММ» для текста льготы.
  static String formatShort(DateTime end) {
    final d = _day(end);
    return '${d.day.toString().padLeft(2, '0')}.${d.month.toString().padLeft(2, '0')}';
  }

  /// Сколько дней льготы осталось, считая сегодняшний (в последний день — 1); 0 — льгота кончилась. Как `SubscriptionTerm.GraceDaysLeft`.
  static int graceDaysLeft(DateTime end, DateTime now) {
    final left = _day(end).add(const Duration(days: graceDays)).difference(_day(now)).inDays + 1;
    return left < 0 ? 0 : left;
  }

  /// Где мы по сроку: действует / льгота (3 дня после окончания, до конца 3-го дня по Бишкеку) / вышла. Как `SubscriptionTerm.Compute`.
  static SubscriptionPhase phase(DateTime end, DateTime now) {
    if (now.toUtc().isBefore(end)) return SubscriptionPhase.active;
    return graceDaysLeft(end, now) > 0 ? SubscriptionPhase.grace : SubscriptionPhase.expired;
  }

  /// 2026-12-19 (как `SubscriptionTerm.Now` кассы): «сейчас» для срока подписки — часы телефона, но НЕ меньше последнего серверного времени
  /// (заголовок `Date` успешных ответов, `ServerClock.lastServerUtc`, хранится на телефоне): перевод часов назад срок не продлевает.
  /// Блокировок это не добавляет — мобилка после конца подписки остаётся рабочей (решение владельца), меняется только то, что показывает плашка.
  static DateTime now({DateTime? phoneNow}) {
    final phone = (phoneNow ?? DateTime.now()).toUtc();
    final server = ServerClock.lastServerUtc;
    return server != null && server.isAfter(phone) ? server : phone;
  }

  static const _serverTimeKey = 'subscription.server_time';
  static DateTime? _savedServerTime;

  /// Прочитать с телефона последнее серверное время (один раз за запуск) и при необходимости записать новое, если оно дальше сохранённого.
  static Future<void> _syncServerTime(AppDatabase db) async {
    try {
      if (_savedServerTime == null) {
        final raw = await db.getSetting(_serverTimeKey);
        final t = raw == null || raw.isEmpty ? null : DateTime.tryParse(raw)?.toUtc();
        if (t != null) {
          _savedServerTime = t;
          ServerClock.raiseFloor(t);
        }
      }
      final current = ServerClock.lastServerUtc;
      if (current != null && (_savedServerTime == null || current.isAfter(_savedServerTime!))) {
        _savedServerTime = current;
        await db.setSetting(_serverTimeKey, current.toIso8601String());
      }
    } catch (e) {
      Audit.logThrottled('billing.servertime', 'billing: SubscriptionEnd.serverTime: $e');
    }
  }

  /// Дата подписки аккаунта [owner]; чужая или неизвестная — null.
  static DateTime? endFor(String owner) {
    final v = state.value;
    return v != null && v.$1 == owner ? v.$2 : null;
  }

  /// Принять ответ `users/company/` (поле `end_date`). Возвращает дату.
  static DateTime? apply(String owner, Object? company) {
    final end = company is Map ? parse(company['end_date']) : null;
    state.value = end == null ? null : (owner, end);
    return end;
  }

  /// Подготовить дату аккаунта: сначала последняя известная (из памяти телефона), потом — с сервера не чаще раза в 6 часов ([force] — сразу).
  /// Нет связи — тихо: остаётся последняя известная дата.
  static Future<void> ensure(ApiClient api, AppDatabase db, String owner, {bool force = false}) async {
    if (owner.isEmpty) return;
    await _syncServerTime(db); // 2026-12-19: нижняя граница «сейчас» — до того, как плашка пересчитает срок
    final switched = state.value?.$1 != owner;
    if (switched) {
      hiddenStep.value = null;
      try {
        final raw = await db.getSetting(_cacheKey);
        if (raw != null && raw.isNotEmpty) {
          final m = (jsonDecode(raw) as Map).cast<String, dynamic>();
          final end = m['owner'] == owner ? parse(m['end']) : null;
          state.value = end == null ? null : (owner, end);
        } else {
          state.value = null;
        }
      } catch (e) {
        Audit.log('error', 'billing: SubscriptionEnd.cache: $e');
      }
    }
    final at = _checkedAt;
    if (!force && _checkedOwner == owner && at != null && DateTime.now().difference(at) < _staleAfter) return;
    try {
      final company = await api.getShared('api/users/company/', timeout: const Duration(seconds: 8), force: force || switched); // другой аккаунт — ответ прошлого не годится
      final end = apply(owner, company);
      _checkedOwner = owner;
      _checkedAt = DateTime.now();
      await db.setSetting(_cacheKey, end == null ? '' : jsonEncode({'owner': owner, 'end': end.toUtc().toIso8601String()}));
      await _syncServerTime(db); // ответ users/company/ принёс свежее серверное время — запомнить на телефоне
    } catch (e) {
      _checkedAt = null; // в следующий раз спросим сразу
      Audit.logThrottled('billing.end', 'billing: SubscriptionEnd.ensure: $e'); // без связи спрашивают при каждом открытии главной — пишем не чаще раза в минуту
    }
  }

  /// Только для тестов.
  static void debugReset() {
    state.value = null;
    hiddenStep.value = null;
    _checkedOwner = null;
    _checkedAt = null;
    _savedServerTime = null;
  }
}
