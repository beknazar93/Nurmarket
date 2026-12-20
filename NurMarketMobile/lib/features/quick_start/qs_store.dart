import 'dart:convert';

import 'package:drift/drift.dart' show StringExpressionOperators;

import '../../core/db/database.dart';
import '../../core/util/audit.dart';
import 'qs_models.dart';
import 'qs_sender.dart' show ApiQuickStartSender;

/// 2026-12-18 («ИИ-склад», быстрый старт): хранение сессии на телефоне БЕЗ изменения схемы базы — в таблице настроек (ключ → JSON), как кэш
/// поставщиков (`suppliers.cache.v1`) и черновик ревизии. Каждая строка скана — своя запись `qs.v1.line.<сессия>.<ключ>`: запись одной строки
/// занимает миллисекунды и не переписывает весь список (тысячи сканов не тормозят), сбой на одной строке не портит остальные.
/// Выход и смена аккаунта стирают настройки (AccountSwitch.wipeAll) — сессия привязана к логину [QsSession.owner], чужая не читается.
class QsStore {
  final AppDatabase db;
  const QsStore(this.db);

  static const _meta = 'qs.v1.session.';
  static const _linePrefix = 'qs.v1.line.';
  static const _draftPrefix = 'qs.v1.draft.';

  static String metaKey(String owner) => '$_meta$owner';
  static String lineKey(String sessionId, String key) => '$_linePrefix$sessionId.$key';
  static String draftKey(String sessionId, String id) => '$_draftPrefix$sessionId.$id';

  Future<QsSession?> loadSession(String owner) async {
    final raw = await db.getSetting(metaKey(owner));
    if (raw == null || raw.isEmpty) return null;
    try {
      final s = QsSession.fromJson(jsonDecode(raw));
      return s != null && s.owner == owner ? s : null;
    } catch (e) {
      Audit.logThrottled('qs.session', 'быстрый старт: сессия не прочитана: $e');
      return null;
    }
  }

  Future<void> saveSession(QsSession s) => db.setSetting(metaKey(s.owner), jsonEncode(s.toJson()));

  Future<List<QsLine>> loadLines(String sessionId) async {
    final out = <QsLine>[];
    for (final raw in await _values('$_linePrefix$sessionId.')) {
      final l = _decode(raw, QsLine.fromJson, 'строка');
      if (l != null) out.add(l);
    }
    out.sort((a, b) => a.at.compareTo(b.at));
    return out;
  }

  Future<void> saveLine(String sessionId, QsLine l) => db.setSetting(lineKey(sessionId, l.key), jsonEncode(l.toJson()));

  Future<void> deleteLine(String sessionId, String key) => _delete(lineKey(sessionId, key));

  Future<List<QsDraft>> loadDrafts(String sessionId) async {
    final out = <QsDraft>[];
    for (final raw in await _values('$_draftPrefix$sessionId.')) {
      final d = _decode(raw, QsDraft.fromJson, 'черновик');
      if (d != null) out.add(d);
    }
    out.sort((a, b) => a.at.compareTo(b.at));
    return out;
  }

  Future<void> saveDraft(String sessionId, QsDraft d) => db.setSetting(draftKey(sessionId, d.id), jsonEncode(d.toJson()));

  /// Убрать сессию с телефона целиком (строки, черновики, зоны). Сервер ничего не получает.
  Future<void> deleteSession(QsSession s) async {
    await db.transaction(() async {
      await (db.delete(db.settings)..where((t) => t.key.like('$_linePrefix${s.id}.%'))).go();
      await (db.delete(db.settings)..where((t) => t.key.like('$_draftPrefix${s.id}.%'))).go();
      await (db.delete(db.settings)..where((t) => t.key.equals(metaKey(s.owner)))).go();
      await (db.delete(db.settings)..where((t) => t.key.equals(ApiQuickStartSender.progressKey(s.id)))).go(); // 2026-12-18: что сервер уже принял по этой сессии
    });
  }

  Future<List<String>> _values(String prefix) async {
    final rows = await (db.select(db.settings)..where((t) => t.key.like('$prefix%'))).get();
    return [for (final r in rows) r.value];
  }

  Future<void> _delete(String key) => (db.delete(db.settings)..where((t) => t.key.equals(key))).go();

  T? _decode<T>(String raw, T? Function(Object?) parse, String what) {
    try {
      return parse(jsonDecode(raw));
    } catch (e) {
      Audit.logThrottled('qs.$what', 'быстрый старт: $what не прочитана(н): $e'); // испорченную запись пропускаем, остальные живы
      return null;
    }
  }
}
