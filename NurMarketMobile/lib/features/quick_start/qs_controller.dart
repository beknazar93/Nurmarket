import 'dart:async';

import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:uuid/uuid.dart';

import '../../core/db/database.dart';
import '../../core/providers.dart';
import '../../core/sync/outbox_meta.dart';
import '../../core/util/audit.dart';
import '../scan/barcode_lookup.dart' show barcodeVariants, normalizeCode;
import 'qs_models.dart';
import 'qs_repeat_gate.dart';
import 'qs_sender.dart';
import 'qs_store.dart';

/// 2026-12-18 («ИИ-склад», быстрый старт): состояние и действия сессии. Скан → строка пишется на телефон сразу (офлайн, без потерь,
/// у каждой строки свой ключ повтора), на сервер ничего не уходит. Окна вопросов («Добавить ещё?», «Вес», «Новый товар») даёт экран через [QsPrompts],
/// поэтому весь порядок (повтор за 3 с, весовой товар, черновик) проверяется тестами без экрана.

class QsState {
  final bool loaded;
  final QsSession? session;
  final List<QsLine> lines;
  final List<QsDraft> drafts;
  final String? zoneId;

  /// 2026-12-19 (аудит 19.12, п. 3): ключи строк, которые уже у сервера (или могли дойти до него) — такие строки с телефона не удаляются.
  final Set<String> sentKeys;
  const QsState({this.loaded = false, this.session, this.lines = const [], this.drafts = const [], this.zoneId, this.sentKeys = const {}});

  QsState copy({bool? loaded, QsSession? session, bool clearSession = false, List<QsLine>? lines, List<QsDraft>? drafts, String? zoneId, bool clearZone = false, Set<String>? sentKeys}) => QsState(
    loaded: loaded ?? this.loaded,
    session: clearSession ? null : (session ?? this.session),
    lines: lines ?? this.lines,
    drafts: drafts ?? this.drafts,
    zoneId: clearZone ? null : (zoneId ?? this.zoneId),
    sentKeys: sentKeys ?? this.sentKeys,
  );

  QsZone? get zone => session?.zone(zoneId);
  List<QsLine> linesOf(String zoneId) => [for (final l in lines) if (l.zoneId == zoneId) l];
  QsSummary get summary => QsSummary.of(lines, drafts);
}

/// Вопросы человеку во время скана (их показывает экран). null/false — человек отказался, скан не засчитывается.
abstract class QsPrompts {
  /// «Тот же товар в той же зоне только что отсканирован. Добавить ещё?»
  Future<bool> addMore(String name);

  /// Весовой товар без веса в штрихкоде: сколько весит. null — отмена.
  Future<double?> weight(String name, String unit);

  /// Товара нет в базе: человек вводит название и категорию (цены нет). null — отмена.
  Future<QsNewDraft?> newProduct(String barcode);
}

class QsNewDraft {
  final String name;
  final String category;
  final String unit;
  final double qty;
  final String? photoPath;
  const QsNewDraft({required this.name, this.category = '', this.unit = '', this.qty = 1, this.photoPath});
}

enum QsScanKind { added, declined, cancelled, noSession, noZone, zoneClosed, empty, failed }

class QsScanResult {
  final QsScanKind kind;
  final QsLine? line;

  /// Сколько штук этого товара теперь в зоне (для подсказки «Молоко · 3 в зоне»).
  final double zoneQty;
  final bool newDraft;
  const QsScanResult(this.kind, {this.line, this.zoneQty = 0, this.newDraft = false});
  bool get ok => kind == QsScanKind.added;
}

/// Часы сессии (в тестах подменяются: проверка «повтор за 3 с» без ожидания).
final quickStartClockProvider = Provider<DateTime Function()>((ref) => DateTime.now);

// 2026-12-18 (ответ сервера 18.12): настоящая отправка вместо заглушки; 2026-12-19: признак quick_start убран — раздел виден всем
final quickStartSenderProvider = Provider<QuickStartSender>((ref) => ApiQuickStartSender(ref.watch(apiProvider), ref.watch(databaseProvider)));

final quickStartProvider = NotifierProvider<QuickStartController, QsState>(QuickStartController.new);

class QuickStartController extends Notifier<QsState> {
  static const _uuid = Uuid();

  late final QsRepeatGate _gate = QsRepeatGate(clock: ref.read(quickStartClockProvider));
  Future<void> _chain = Future.value();

  AppDatabase get _db => ref.read(databaseProvider);
  QsStore get _store => QsStore(_db);
  String get _owner => OutboxMeta.ownerOf(ref.read(sessionProvider));
  String get _user => ref.read(sessionProvider)?.userName ?? '';

  /// Открывать и проводить — владелец и администратор (ТЗ раздел 4); сканировать — любой с правом склада (проверяет маршрут/экран).
  bool get isAdmin => ref.read(sessionProvider)?.isAdmin ?? false;

  @override
  QsState build() {
    ref.watch(sessionProvider.select(OutboxMeta.ownerOf)); // другой аккаунт — другая сессия
    Future.microtask(_load);
    return const QsState();
  }

  Future<void> _load() async {
    final owner = _owner;
    QsSession? s;
    var lines = <QsLine>[];
    var drafts = <QsDraft>[];
    var sent = <String>{};
    try {
      s = owner.isEmpty ? null : await _store.loadSession(owner);
      if (s != null) {
        lines = await _store.loadLines(s.id);
        drafts = await _store.loadDrafts(s.id);
        sent = await ref.read(quickStartSenderProvider).sentLineKeys(s.id);
      }
    } catch (e) {
      Audit.logThrottled('qs.load', 'быстрый старт: сессия не загружена: $e');
    }
    if (!ref.mounted) return;
    state = QsState(loaded: true, session: s, lines: lines, drafts: drafts, zoneId: _firstOpenZone(s), sentKeys: sent);
  }

  /// 2026-12-19 (аудит 19.12, п. 3): перечитать, какие строки уже ушли на сервер (после отправки и проведения).
  Future<void> refreshSent() async {
    final s = state.session;
    if (s == null) return;
    try {
      final sent = await ref.read(quickStartSenderProvider).sentLineKeys(s.id);
      if (ref.mounted && state.session?.id == s.id) state = state.copy(sentKeys: sent);
    } catch (e) {
      Audit.logThrottled('qs.sent', 'быстрый старт: отправленные строки не прочитаны: $e');
    }
  }

  static String? _firstOpenZone(QsSession? s) {
    if (s == null) return null;
    for (final z in s.zones) {
      if (!z.closed) return z.id;
    }
    return s.zones.isEmpty ? null : s.zones.first.id;
  }

  /// Открыть сессию (только администратор). [zoneNames] — «Зал», «Склад», «Холодильник» на языке экрана. Уже есть открытая — ничего не меняет.
  Future<bool> openSession(List<String> zoneNames) async {
    if (!isAdmin || state.session != null || _owner.isEmpty) return false;
    final s = QsSession(
      id: _uuid.v4(),
      owner: _owner,
      openedAt: DateTime.now(),
      openedBy: _user,
      zones: [for (final n in zoneNames) if (n.trim().isNotEmpty) QsZone(id: _uuid.v4(), name: n.trim())],
    );
    await _store.saveSession(s);
    _gate.reset();
    state = QsState(loaded: true, session: s, zoneId: _firstOpenZone(s));
    return true;
  }

  /// Убрать сессию с телефона (только администратор). На сервер ничего не уходит; несохранённые сканы пропадут.
  Future<void> discardSession() async {
    final s = state.session;
    if (s == null || !isAdmin) return;
    await _store.deleteSession(s);
    _gate.reset();
    state = QsState(loaded: true);
  }

  void selectZone(String id) {
    if (state.session?.zone(id) == null) return;
    _gate.reset();
    state = state.copy(zoneId: id);
  }

  /// Своя зона по названию. Одинаковое название (без учёта регистра) не создаётся, возвращает уже имеющуюся.
  Future<QsZone?> addZone(String name) async {
    final s = state.session;
    final n = name.trim();
    if (s == null || n.isEmpty) return null;
    for (final z in s.zones) {
      if (z.name.toLowerCase() == n.toLowerCase()) return z;
    }
    final z = QsZone(id: _uuid.v4(), name: n);
    final next = s.withZones([...s.zones, z]);
    await _store.saveSession(next);
    state = state.copy(session: next, zoneId: z.id);
    return z;
  }

  /// Закрыть зону: сотрудник закончил считать. Закрытую зону сканом не дополнить.
  Future<void> closeZone(String id) => _setClosed(id, true);

  /// Открыть закрытую зону снова — только администратор.
  Future<void> reopenZone(String id) async {
    if (!isAdmin) return;
    await _setClosed(id, false);
  }

  Future<void> _setClosed(String id, bool closed) async {
    final s = state.session;
    if (s == null || s.zone(id) == null) return;
    final next = s.withZones([for (final z in s.zones) z.id == id ? z.copyWith(closed: closed) : z]);
    await _store.saveSession(next);
    state = state.copy(session: next);
  }

  /// Убрать строку скана (ошибся). В закрытой зоне — только администратор; чужую строку тоже может убрать только администратор.
  /// 2026-12-19 (аудит 19.12, п. 3): строку, которая уже отправлена на сервер (или ушла и ответ потерялся), убрать нельзя — иначе телефон и акт на
  /// сервере разойдутся, а новая отправка прибавила бы остаток второй раз. Список отправленных читается заново, не из кэша экрана.
  Future<bool> removeLine(String key) async {
    final s = state.session;
    final l = state.lines.where((x) => x.key == key).firstOrNull;
    if (s == null || l == null) return false;
    if (!isAdmin && (s.zone(l.zoneId)?.closed == true || l.user != _user)) return false;
    final sent = await ref.read(quickStartSenderProvider).sentLineKeys(s.id);
    if (sent != state.sentKeys && ref.mounted) state = state.copy(sentKeys: sent);
    if (sent.contains(key)) return false;
    await _store.deleteLine(s.id, key);
    state = state.copy(lines: [for (final x in state.lines) if (x.key != key) x]);
    _gate.reset();
    return true;
  }

  /// Обработать один скан (камера, Bluetooth, ТСД, ручной ввод). Сканы идут строго по очереди: пока открыт вопрос, следующий ждёт.
  Future<QsScanResult> scan(String raw, QsPrompts prompts) {
    final run = _chain.then((_) => _scan(raw, prompts));
    _chain = run.then<void>((_) {}, onError: (Object e) => Audit.logThrottled('qs.scan', 'быстрый старт: скан не обработан: $e'));
    return run;
  }

  Future<QsScanResult> _scan(String raw, QsPrompts prompts) async {
    final code = normalizeCode(raw);
    if (code.isEmpty) return const QsScanResult(QsScanKind.empty);
    final s = state.session;
    if (s == null) return const QsScanResult(QsScanKind.noSession);
    final zone = state.zone;
    if (zone == null) return const QsScanResult(QsScanKind.noZone);
    if (zone.closed && !isAdmin) return const QsScanResult(QsScanKind.zoneClosed);
    try {
      final hit = await _db.productByScan(code);
      final product = hit?.product;
      final variants = barcodeVariants(code);
      final draft = product != null ? null : state.drafts.where((d) => variants.contains(d.barcode)).firstOrNull;
      final known = product != null || draft != null;
      final repeatKey = product?.id ?? draft?.id ?? code;
      final name = product?.name ?? draft?.name ?? code;

      // повтор того же скана в той же зоне за 3 с — вопрос; «нет» откладывает следующий вопрос ещё на 3 с
      if (known && _gate.isRepeat(zone.id, repeatKey)) {
        final more = await prompts.addMore(name);
        _gate.mark(zone.id, repeatKey);
        if (!more) return const QsScanResult(QsScanKind.declined);
      }

      var qty = 1.0;
      var unit = product?.unit ?? draft?.unit ?? '';
      String? productId = product?.id;
      String? draftId = draft?.id;
      var lineName = name;
      var newDraft = false;
      if (product != null) {
        final fromCode = hit?.qty;
        if (fromCode != null) {
          qty = fromCode; // весовая этикетка (вес внутри кода) или штрихкод упаковки
        } else if (product.isWeight) {
          final w = await prompts.weight(product.name, unit);
          if (w == null || w <= 0) return const QsScanResult(QsScanKind.cancelled);
          qty = w;
        }
      } else if (draft == null) {
        final nd = await prompts.newProduct(code);
        if (nd == null || nd.name.trim().isEmpty) return const QsScanResult(QsScanKind.cancelled);
        final d = QsDraft(id: _uuid.v4(), barcode: code, name: nd.name.trim(), category: nd.category.trim(), unit: nd.unit, photoPath: nd.photoPath, at: DateTime.now(), user: _user);
        await _store.saveDraft(s.id, d);
        state = state.copy(drafts: [...state.drafts, d]);
        draftId = d.id;
        lineName = d.name;
        unit = d.unit;
        qty = nd.qty > 0 ? nd.qty : 1;
        newDraft = true;
      }

      // зона или сессия могли смениться, пока висел вопрос
      final cur = state.session;
      final curZone = state.zone;
      if (cur == null || cur.id != s.id || curZone == null || curZone.id != zone.id || (curZone.closed && !isAdmin)) return const QsScanResult(QsScanKind.cancelled);

      final line = QsLine(key: _uuid.v4(), zoneId: zone.id, code: code, productId: productId, draftId: draftId, name: lineName, unit: unit, qty: qty, at: DateTime.now(), user: _user);
      await _store.saveLine(s.id, line);
      state = state.copy(lines: [...state.lines, line]);
      _gate.mark(zone.id, product?.id ?? draftId ?? code);
      final inZone = state.lines.where((l) => l.zoneId == zone.id && l.positionKey == line.positionKey).fold(0.0, (a, l) => a + l.qty);
      return QsScanResult(QsScanKind.added, line: line, zoneQty: inZone, newDraft: newDraft);
    } catch (e) {
      Audit.logThrottled('qs.scan2', 'быстрый старт: скан $code не записан: $e');
      return const QsScanResult(QsScanKind.failed);
    }
  }

  /// Что уйдёт на сервер, когда он подключится (строки с ключами повтора и черновики). null — сессии нет.
  /// [targetSession] (2026-12-19) — открытый черновик акта на сервере, куда добавить строки.
  QsPayload? payload({String? targetSession}) {
    final s = state.session;
    return s == null ? null : QsPayload(session: s, lines: state.lines, drafts: state.drafts, targetSession: targetSession);
  }
}
