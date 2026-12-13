import 'dart:async';
import 'dart:convert';

import 'package:flutter/foundation.dart';

import '../db/database.dart';

/// 2026-12-13 (решение владельца 13.12): действующим клиентам платные инструменты остаются ещё 30 дней после первого запуска версии 1.18.30
/// (как `StartSchemeGrandfather` кассы ПК). «Действующий» — до обновления на телефоне был сохранённый вход или данные прежней версии
/// (`session.lastOwner`); новая установка срока не получает. Всё хранится в настройках приложения (таблица `settings`, схема не менялась) под ключом
/// [settingKey]; ключ входит в «не стирать при выходе» (AccountSwitch), поэтому выход и вход срок не продлевают, а вход ДРУГИМ аккаунтом льготы не даёт —
/// она привязана к входам, которые были до обновления ([_legacy]). Часы назад срок не продлевают: «сегодня» не раньше последней виденной даты.
class TariffGrace {
  TariffGrace._();

  static const settingKey = 'tariff.grace';

  /// Срок льготы: последний день включительно (на 29, 30 день — открыто; на 31 — закрыто).
  static const days = 30;

  /// Предупреждения владельцу: после обновления, за 7 дней и за 1 день.
  static const stageStart = 'start', stageWeek = 'd7', stageDay = 'd1';

  static String _from = '';
  static String _seen = '';
  static List<String> _legacy = [];
  static Map<String, List<String>> _notices = {};
  static bool _loaded = false;
  static AppDatabase? _db;
  static String _owner = '';

  /// Только для тестов: «сегодня» (в бою — системные часы).
  static DateTime Function()? nowOverride;

  /// Сообщает о смене состояния (вход/выход, новый день, показанное предупреждение).
  static final ValueNotifier<int> changes = ValueNotifier(0);

  static String _norm(String s) => s.trim().toLowerCase();

  static DateTime _today() {
    final n = (nowOverride?.call() ?? DateTime.now());
    return DateTime(n.year, n.month, n.day);
  }

  static String _fmt(DateTime d) => '${d.year.toString().padLeft(4, '0')}-${d.month.toString().padLeft(2, '0')}-${d.day.toString().padLeft(2, '0')}';

  static DateTime? _parse(String s) {
    final m = RegExp(r'^(\d{4})-(\d{2})-(\d{2})$').firstMatch(s);
    if (m == null) return null;
    return DateTime(int.parse(m[1]!), int.parse(m[2]!), int.parse(m[3]!));
  }

  /// Чей сейчас вход (логин в нижнем регистре; пусто — не вошли). Ставит main.dart после восстановления входа и app.dart при смене.
  static set owner(String v) {
    final n = _norm(v);
    if (n == _owner) return;
    _owner = n;
    changes.value++;
  }

  static String get owner => _owner;

  /// Читает сохранённое состояние; на первом запуске версии создаёт его. [signedInOwners] — входы, что были на телефоне ДО этого запуска
  /// (сохранённый вход и `session.lastOwner`): только они получат льготу. Ошибка базы — льготы нет (открывать нечего, закрывается только то, что закрыто схемой).
  static Future<void> bootstrap(AppDatabase db, {Iterable<String> signedInOwners = const []}) async {
    _db = db;
    try {
      final raw = await db.getSetting(settingKey);
      if (raw != null && raw.isNotEmpty) {
        final m = (jsonDecode(raw) as Map).cast<String, dynamic>();
        _from = '${m['from'] ?? ''}';
        _seen = '${m['seen'] ?? ''}';
        _legacy = [for (final e in (m['legacy'] as List? ?? const [])) _norm('$e')];
        _notices = {
          for (final e in (m['notices'] as Map? ?? const {}).entries) _norm('${e.key}'): [for (final s in (e.value as List? ?? const [])) '$s'],
        };
        _loaded = true;
        _touch();
        return;
      }
      // первый запуск версии: действующие — те, у кого был вход или данные до обновления
      final legacy = <String>{for (final o in signedInOwners) if (_norm(o).isNotEmpty) _norm(o)};
      _from = _fmt(_today());
      _seen = _from;
      _legacy = legacy.toList()..sort();
      _notices = {};
      _loaded = true;
      await _persist();
    } catch (_) {
      _loaded = false; // испорченное состояние: льготы нет, ничего не ломаем
    }
    changes.value++;
  }

  /// Только для тестов: задать состояние без базы.
  static void debugSet({String from = '', String seen = '', List<String> legacy = const [], Map<String, List<String>> notices = const {}, String owner = ''}) {
    _db = null;
    _from = from;
    _seen = seen.isEmpty ? from : seen;
    _legacy = [for (final o in legacy) _norm(o)];
    _notices = {for (final e in notices.entries) _norm(e.key): [...e.value]};
    _loaded = from.isNotEmpty;
    _owner = _norm(owner);
    changes.value++;
  }

  static void debugReset() => debugSet();

  static String? get debugSeen => _seen.isEmpty ? null : _seen;

  static Future<void> _persist() async {
    final db = _db;
    if (db == null) return;
    try {
      await db.setSetting(settingKey, jsonEncode({'v': 1, 'from': _from, 'seen': _seen, 'legacy': _legacy, 'notices': _notices}));
    } catch (_) {
      // не записалось — повторим при следующем изменении
    }
  }

  /// Подтянуть «последнюю виденную дату» (защита от перевода часов назад).
  static void _touch() {
    final t = _today();
    final seen = _parse(_seen);
    if (seen == null || t.isAfter(seen)) {
      _seen = _fmt(t);
      unawaited(_persist());
    }
  }

  /// «Сегодня» с поправкой «часы назад»: не раньше последней виденной даты.
  static DateTime _effectiveToday() {
    _touch();
    final seen = _parse(_seen);
    final t = _today();
    return seen != null && seen.isAfter(t) ? seen : t;
  }

  static bool get _isLegacyOwner => _loaded && _owner.isNotEmpty && _legacy.contains(_owner);

  /// Последний день льготы (включительно); null — льготы нет (новая установка, другой аккаунт, состояние не прочитано).
  static DateTime? get until {
    if (!_isLegacyOwner) return null;
    final f = _parse(_from);
    return f == null ? null : DateTime(f.year, f.month, f.day + days); // по календарю, не по 24 часа: переход на летнее время дату не сдвигает
  }

  /// Льгота действует сейчас.
  static bool get active {
    final u = until;
    return u != null && !_effectiveToday().isAfter(u);
  }

  /// Сколько дней осталось после сегодняшнего (0 — сегодня последний день); null — льготы нет или она закончилась.
  static int? get daysLeft {
    final u = until;
    if (u == null) return null;
    final t = _effectiveToday();
    final left = DateTime.utc(u.year, u.month, u.day).difference(DateTime.utc(t.year, t.month, t.day)).inDays;
    return left < 0 ? null : left;
  }

  /// Единая проверка льготы: на её срок открыты все платные инструменты (вызывается из `PaidTools.isOpen`).
  static bool opens(Object tool) => active;

  /// Какое предупреждение пора показать: start (после обновления), d7 (осталось не больше 7 дней), d1 (не больше 1 дня); null — нечего показывать
  /// или это уже показано. Что именно закрыто — решает вызывающий (если держится нечего — предупреждать не о чем).
  static String? noticeStageDue() {
    final left = daysLeft;
    if (left == null) return null;
    final stage = left <= 1 ? stageDay : (left <= 7 ? stageWeek : stageStart);
    return (_notices[_owner] ?? const <String>[]).contains(stage) ? null : stage;
  }

  static Future<void> markNoticeShown(String stage) async {
    if (!_isLegacyOwner) return;
    final list = _notices.putIfAbsent(_owner, () => []);
    if (list.contains(stage)) return;
    list.add(stage);
    changes.value++;
    await _persist();
  }
}
