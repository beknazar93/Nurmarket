import 'dart:async';
import 'dart:convert';

import 'package:drift/drift.dart' show Value;
import 'package:flutter/foundation.dart' show ValueNotifier;

import '../../features/payment/sales_repository.dart';
import '../../features/sale/catalog_repository.dart';
import '../../features/stock/stock_repository.dart';
import '../api/api_client.dart';
import '../api/server_capabilities.dart';
import '../db/database.dart';
import '../util/audit.dart';
import 'outbox_handlers.dart';
import 'outbox_meta.dart';

/// Досылка очереди по порядку при связи и обновление каталога раз в 5 минут (ТЗ, раздел 8).
class SyncService {
  final AppDatabase db;
  final SalesRepository sales;
  final StockRepository stock;
  final CatalogRepository catalog;
  Timer? _timer;
  // 2026-10-29 (аудит мобилки, п. 4): очередь продаж, каталог и КП — раздельные циклы со своими замками. Раньше общий флаг:
  // пока каталог качался (на медленной сети — минуты), чеки не уходили, а «Закрыть смену» видела «есть неотправленные».
  Future<void>? _queueRun;
  bool _catalogRunning = false;
  bool _quotesRunning = false;
  DateTime _lastCatalog = DateTime.fromMillisecondsSinceEpoch(0);

  /// 2026-10-21: досылка КП и счетов, изменённых без связи, в общий список с программой владельца (quotes_store.dart).
  final Future<void> Function()? quotes;

  /// 2026-10-22 (мобилка, деньги, К-6): аккаунт текущего входа — отправляются только его записи.
  final String Function() owner;

  /// Последняя ошибка связи — для экрана «Синхронизация».
  String? lastError;

  /// 2026-10-22 (мобилка, деньги, К-5): сессия истекла (401) — очередь ждёт нового входа, записи остаются «ждут связи».
  bool authPaused = false;

  /// 2026-10-22 (мобилка, деньги): ответ сервера 5xx/409/… или сбой разбора ответа — столько попыток подряд, потом запись
  /// уходит в «Не принято» с причиной (повтор — кнопкой, тем же ключом), а очередь идёт дальше. Раньше постоянный 500
  /// останавливал всю очередь навсегда. Обрыв связи (нет ответа) попытки не тратит — очередь просто ждёт.
  static const maxServerAttempts = 3;

  /// 2026-11-05 (аудит №4, М6-05): сервер лежит (502/503/504/408/429 и 500) — продажи НЕ уходят в «Не принято»: ждут с
  /// нарастающей паузой 20 с → 40 с → 80 с … до 10 минут. Раньше 3 попытки (~1 минута) — и каждая продажа за 10-минутную
  /// выкладку сервера становилась «Не принято», а смену нельзя было закрыть. Шлюзовые коды и тайм-аут ждут до [serverDownMaxAge]
  /// с первой ошибки сервера по записи; «чистая» 500 (может быть ошибкой именно этого чека) — [maxServer500Attempts] попыток, потом «Не принято».
  static const serverDownMaxAge = Duration(hours: 24);
  static const maxServer500Attempts = 8;
  static const serverDownPauseMax = Duration(minutes: 10);

  /// Когда сервер перестал отвечать (null — отвечает). Для плашки «Сервер не отвечает с ЧЧ:ММ» на экране «Синхронизация».
  DateTime? serverDownSince;

  /// Сколько записей очереди ждёт из-за недоступного сервера (по последнему проходу).
  int serverDownWaiting = 0;
  int _serverDownStreak = 0;
  DateTime? _retryAt;

  /// 2026-11-05 (ревью волн 0–3, М-2/М-3): счёт ответов сервера 5xx по записи хранится в базе (таблица настроек, ключ `sync.srv.<id>`,
  /// значение `n500|первая ошибка|последняя ошибка`), а не в памяти: перезапуск приложения и каждый фоновый проход (новый SyncService)
  /// больше не обнуляют его, и один «плохой» чек не держит очередь сутками. «Сдаться по возрасту» считается от ПЕРВОЙ ошибки сервера
  /// по этой записи, а не от создания чека (чек, пролежавший офлайн больше суток, при первой же 502 не уходит в «Не принято»).
  /// Пауза между ошибками дольше [serverTallyGap] — счёт начинается заново.
  static const serverTallyGap = Duration(hours: 2);
  static String tallyKey(String id) => 'sync.srv.$id';

  /// 2026-11-06 (М7-06): чек уже один раз пересобран после 400 duplicate_line — второй раз не сводим.
  static String dupFixKey(String id) => 'sync.dupfix.$id';

  static ({int n500, DateTime first, DateTime last}) parseTally(String? value, DateTime now) {
    final parts = (value ?? '').split('|');
    if (parts.length == 3) {
      final n = int.tryParse(parts[0]);
      final first = DateTime.tryParse(parts[1]);
      final last = DateTime.tryParse(parts[2]);
      if (n != null && first != null && last != null && now.difference(last) <= serverTallyGap) {
        return (n500: n, first: first, last: last);
      }
    }
    return (n500: 0, first: now, last: now);
  }

  static String formatTally(int n500, DateTime first, DateTime last) => '$n500|${first.toIso8601String()}|${last.toIso8601String()}';

  Future<void> _clearTally(String id) async {
    try {
      await db.customStatement('DELETE FROM settings WHERE key = ?', [tallyKey(id)]);
    } catch (e) {
      Audit.log('error', 'sync: _clearTally: $e'); // 2026-12-11 (аудит раунда 4, О-1): раньше ошибка глоталась молча; поведение прежнее
      // счёт — вспомогательный; не вышло убрать — устареет сам (serverTallyGap)
    }
  }

  /// Пауза после [streak]-й подряд неудачи сервера: 20 с, 40 с, 80 с … не больше [serverDownPauseMax].
  static Duration serverDownPause(int streak) {
    final sec = 20 * (1 << (streak <= 1 ? 0 : (streak - 1).clamp(0, 10)));
    final d = Duration(seconds: sec);
    return d > serverDownPauseMax ? serverDownPauseMax : d;
  }

  // 2026-12-11 (аудит 11.12, блокер №2): чек из очереди, на который сервер ответил кодом `shift_closed` / `shift_not_found` («смена закрыта»), НЕ удаляется
  // и в «Не принято» не уходит (деньги взяты). Поле `shift` в теле больше не убирается вслепую (раньше так — и вчерашняя наличка могла попасть в сегодняшнюю
  // или в чужую смену, ящик не сходился). Как касса (RetryBackoff / ShiftRefusalBackoff): чек повторяется с исходной сменой с растущей паузой
  // 30 с → 1 → 2 → 5 → 10 минут (потолок), а не каждые 20 секунд; открыли другую смену — пауза снимается, и чек пробуется ещё раз.
  // Если и это не помогло — чек ждёт, пока кассир сам не решит «Отправить в текущую смену» ([releaseShiftWaiting], с предупреждением на экране).
  static const shiftWaitSteps = [Duration(seconds: 30), Duration(minutes: 1), Duration(minutes: 2), Duration(minutes: 5), Duration(minutes: 10)];

  /// Пауза после [failures]-го подряд отказа «смена закрыта».
  static Duration shiftWaitPause(int failures) => shiftWaitSteps[(failures <= 1 ? 0 : failures - 1).clamp(0, shiftWaitSteps.length - 1)];

  /// Пауза по каждому ждущему чеку отдельно (ключ — id записи очереди): число отказов подряд, когда пробовать снова и при какой открытой смене.
  final Map<String, ({int failures, DateTime until, String? ctx})> _rowWait = {};

  /// Сколько чеков сейчас ждут открытия смены (по последнему проходу) — для «Чеков», «Синхронизации» и закрытия смены. Слушается экранами.
  final ValueNotifier<int> shiftWaiting = ValueNotifier(0);
  int get shiftWaitingCount => shiftWaiting.value;

  /// 2026-12-11 (аудит раунда 4, У-1): чеки «в долг», которые сервер не принял в закрытую смену. Автоматически они не уходят никогда — их решает кассир
  /// ([releaseWaitingDebt] / [dropWaitingDebt]); при закрытии смены они НЕ считаются «ждущими отправки» (иначе новую смену нельзя было закрыть вообще).
  /// Входят и в [shiftWaiting] (общий счёт ждущих смену), и в этот отдельный счёт.
  final Set<String> _debtWait = {};
  final ValueNotifier<int> debtWaiting = ValueNotifier(0);
  int get debtWaitingCount => debtWaiting.value;

  /// id записей очереди — ждущих решения «в долг» (экран закрытия смены не считает их неотправленными).
  Set<String> get debtWaitingIds => Set.of(_debtWait);

  /// Сколько ждущих смену чеков — НЕ долговых (их можно отправить в текущую смену общим решением).
  int get plainWaitingCount => _rowWait.keys.where((k) => !_debtWait.contains(k)).length;

  /// Идёт ли пауза у чека [rowId] при открытой смене [ctx] (смену сменили/открыли — ждать не нужно, запись паузы снимается).
  bool rowShiftWaitActive(String rowId, String? ctx, DateTime now) {
    final w = _rowWait[rowId];
    if (w == null) return false;
    if (w.ctx != ctx) {
      _rowWait.remove(rowId);
      return false;
    }
    return now.isBefore(w.until);
  }

  /// 2026-12-19 (аудит 19.12, п. 2): то же ожидание смены для ВОЗВРАТОВ из очереди (отдельно от чеков: в счёт «ждущих чеков» и в «Отправить в текущую смену»
  /// не входят — у возврата смены в теле нет, он берёт открытую на момент досылки). Ключ — id записи; в памяти, после перезапуска первая попытка идёт сразу.
  final Map<String, ({int failures, DateTime until, String? ctx})> _returnWait = {};

  /// Идёт ли пауза у возврата [rowId] при открытой смене [ctx] (смену открыли/сменили — пауза снимается, возврат пробуется сразу).
  bool returnShiftWaitActive(String rowId, String? ctx, DateTime now) {
    final w = _returnWait[rowId];
    if (w == null) return false;
    if (w.ctx != ctx) {
      _returnWait.remove(rowId);
      return false;
    }
    return now.isBefore(w.until);
  }

  /// Сколько возвратов сейчас ждут открытия смены (для проверок и экрана).
  int get returnsWaitingCount => _returnWait.length;

  /// Записать очередной отказ «смена закрыта» по чеку; возвращает паузу до следующей попытки.
  Duration noteRowShiftRefusal(String rowId, String? ctx, DateTime now) {
    final failures = (_rowWait[rowId]?.failures ?? 0) + 1;
    final pause = shiftWaitPause(failures);
    _rowWait[rowId] = (failures: failures, until: now.add(pause), ctx: ctx);
    return pause;
  }

  /// Последняя известная открытая смена этого телефона (id из настроек `shift.id`, их пишет ShiftController) — признак «смену открыли».
  Future<String?> activeShiftId() async {
    try {
      final raw = await db.getSetting('shift.id');
      if (raw == null || !raw.startsWith('{')) return null;
      final m = jsonDecode(raw);
      return m is Map ? m['id'] as String? : null;
    } catch (e) {
      Audit.log('error', 'sync: activeShiftId: $e'); // 2026-12-11 (аудит раунда 4, О-1): раньше ошибка глоталась молча; поведение прежнее
      return null;
    }
  }

  /// В теле чека есть поле `shift`.
  static bool bodyHasShift(String rawBody) {
    try {
      final m = jsonDecode(rawBody);
      return m is Map && '${m['shift'] ?? ''}'.isNotEmpty;
    } catch (e) {
      Audit.log('error', 'sync: bodyHasShift: $e'); // 2026-12-11 (аудит раунда 4, О-1): раньше ошибка глоталась молча; поведение прежнее
      return false;
    }
  }

  static String? _shiftOf(String rawBody) {
    try {
      final m = jsonDecode(rawBody);
      final v = m is Map ? '${m['shift'] ?? ''}' : '';
      return v.isEmpty ? null : v;
    } catch (e) {
      Audit.log('error', 'sync: _shiftOf: $e'); // 2026-12-11 (аудит раунда 4, О-1): раньше ошибка глоталась молча; поведение прежнее
      return null;
    }
  }

  /// Чек «в долг» (в закрытую смену его не переносим никогда — как касса: долг и выручка легли бы не в ту смену).
  static bool isDebtBody(String rawBody) {
    try {
      final m = jsonDecode(rawBody);
      final p = m is Map ? m['payment'] : null;
      return p is Map && p['method'] == 'debt';
    } catch (e) {
      Audit.log('error', 'sync: isDebtBody: $e'); // 2026-12-11 (аудит раунда 4, О-1): раньше ошибка глоталась молча; поведение прежнее
      return false;
    }
  }

  /// 2026-12-11: пауза у ждущих чеков снимается, очередь идёт сразу (кассир перечитал смену или нажал «обновить») — чек пробуется с исходной сменой ещё раз.
  Future<void> retryShiftWaitingNow() async {
    _rowWait.clear();
    _returnWait.clear(); // 2026-12-19: и возвраты, ждущие смену
    shiftWaiting.value = 0;
    await runQueue();
  }

  /// 2026-12-11: только по явному «Отправить в текущую смену» (кассир видел предупреждение): у ждущих чеков убирается поле `shift`, и сервер
  /// отнесёт чек по времени продажи или к открытой смене. Чеки «в долг» остаются ждать (их решает человек). Возвращает (сколько отпущено, сколько осталось).
  /// Чек не удаляется; служебные поля очереди остаются.
  Future<({int released, int heldDebt})> releaseShiftWaiting() async {
    var released = 0, held = 0;
    await _settleQueue(); // 2026-12-11 (ревью денег, п. 5): идущий проход не должен вернуть старый текст чека
    for (final r in await db.pending()) {
      if (r.kind != 'sale' || !_rowWait.containsKey(r.id)) continue;
      if (isDebtBody(r.body)) {
        held++;
        _debtWait.add(r.id);
        continue;
      }
      try {
        final m = (jsonDecode(r.body) as Map).cast<String, dynamic>();
        if ('${m['shift'] ?? ''}'.isEmpty) continue;
        final was = m.remove('shift');
        await (db.update(db.outbox)..where((o) => o.id.equals(r.id))).write(OutboxCompanion(body: Value(jsonEncode(m))));
        _rowWait.remove(r.id);
        released++;
        Audit.log('sync', 'Чек ${r.id}: по решению кассира уходит без закрытой смены $was');
      } catch (e) {
        Audit.log('error', 'sync: retryShiftWaitingNow: $e'); // 2026-12-11 (аудит раунда 4, О-1): раньше ошибка глоталась молча; поведение прежнее
        // тело не разобралось — чек остаётся как был
      }
    }
    shiftWaiting.value = _rowWait.length;
    debtWaiting.value = _debtWait.length;
    await _persistWaiting();
    return (released: released, heldDebt: held);
  }

  /// 2026-12-11 (ревью денег, п. 1): запись очереди — бонус клиента, привязанный к чеку [after] (id записи с чеком).
  static String? bonusAfter(OutboxData row) {
    if (row.kind != 'bonus') return null;
    try {
      final m = jsonDecode(row.body);
      final a = m is Map ? '${m['after'] ?? ''}' : '';
      return a.isEmpty ? null : a;
    } catch (e) {
      Audit.log('error', 'sync: bonusAfter: $e'); // 2026-12-16 (аудит 16.12, п. 13): раньше молча; поведение прежнее
      return null;
    }
  }

  /// 2026-12-11 (ревью денег, п. 8): сколько внесено предоплатой (наличными или безналом) по ждущим долговым чекам — «Снять» её не вернёт.
  Future<double> waitingDebtPrepayment() async {
    var sum = 0.0;
    for (final r in await db.pending()) {
      if (r.kind != 'sale' || !_debtWait.contains(r.id)) continue;
      try {
        final m = jsonDecode(r.body);
        final p = m is Map ? m['payment'] : null;
        if (p is Map) sum += double.tryParse('${p['received'] ?? ''}') ?? 0;
      } catch (e) {
        // тело не разобралось — предоплата неизвестна
        Audit.log('error', 'sync: waitingDebtPrepayment: $e'); // 2026-12-16 (аудит 16.12, п. 13): раньше молча; поведение прежнее
      }
    }
    return sum;
  }

  /// 2026-12-11 (ревью денег, п. 6): списки ждущих хранятся в памяти, поэтому после перезапуска плашка и закрытие смены считали бы их «неотправленными» до
  /// прохода очереди. Список id пишется в настройки ([_persistWaiting]) и восстанавливается здесь — только для записей, которые ещё ждут и принадлежат этому входу.
  bool _restored = false;
  String _waitSaved = '';
  static const _waitKey = 'sync.waiting';

  Future<void> restoreWaiting() async {
    if (_restored) return;
    _restored = true;
    try {
      final raw = await db.getSetting(_waitKey);
      if (raw == null || raw.isEmpty) return;
      _waitSaved = raw;
      final m = (jsonDecode(raw) as Map).cast<String, dynamic>();
      final me = owner();
      final legacy = await db.getSetting(OutboxMeta.legacyOwnerSetting);
      final pend = {for (final r in await db.pending()) if (r.kind == 'sale' && OutboxMeta.belongsTo(r, me, legacyOwner: legacy)) r.id: r};
      for (final id in (m['debt'] as List? ?? const []).whereType<String>()) {
        if (pend.containsKey(id) && isDebtBody(pend[id]!.body)) _debtWait.add(id);
      }
      for (final id in (m['plain'] as List? ?? const []).whereType<String>()) {
        final r = pend[id];
        if (r != null && !isDebtBody(r.body)) _rowWait.putIfAbsent(id, () => (failures: 1, until: DateTime.now(), ctx: null));
      }
      for (final id in _debtWait) {
        _rowWait.putIfAbsent(id, () => (failures: 1, until: DateTime.now(), ctx: null));
      }
      shiftWaiting.value = _rowWait.length;
      debtWaiting.value = _debtWait.length;
    } catch (e) {
      Audit.log('error', 'sync: restoreWaiting: $e');
    }
  }

  Future<void> _persistWaiting() async {
    try {
      final json = jsonEncode({
        'debt': _debtWait.toList()..sort(),
        'plain': _rowWait.keys.where((k) => !_debtWait.contains(k)).toList()..sort(),
      });
      if (json == _waitSaved) return;
      await db.setSetting(_waitKey, json);
      _waitSaved = json;
    } catch (e) {
      Audit.log('error', 'sync: _persistWaiting: $e');
    }
  }

  /// Дождаться прохода очереди, который идёт сейчас: он мог прочитать старый текст чека (до нашего решения) и отправить его ещё раз со старой сменой.
  Future<void> _settleQueue() async {
    final busy = _queueRun;
    if (busy != null) await busy.catchError((_) {});
  }

  /// 2026-12-11 (аудит раунда 4, У-1): явное решение кассира «Отправить в текущую смену» для ждущих чеков «в долг» (после подтверждающего окна на экране).
  /// У них убирается поле `shift` — сервер отнесёт долг по времени продажи или к открытой смене. Ничего не уходит само. Возвращает, сколько отпущено.
  Future<int> releaseWaitingDebt() async {
    var n = 0;
    await _settleQueue();
    for (final r in await db.pending()) {
      if (r.kind != 'sale' || !_debtWait.contains(r.id)) continue;
      try {
        final m = (jsonDecode(r.body) as Map).cast<String, dynamic>();
        final was = m.remove('shift');
        await (db.update(db.outbox)..where((o) => o.id.equals(r.id))).write(OutboxCompanion(body: Value(jsonEncode(m))));
        _rowWait.remove(r.id);
        _debtWait.remove(r.id);
        n++;
        Audit.log('sync', 'Чек «в долг» ${r.id}: по решению кассира уходит без закрытой смены $was');
      } catch (e) {
        Audit.log('error', 'Чек «в долг» ${r.id}: не удалось отправить в текущую смену: $e');
      }
    }
    shiftWaiting.value = _rowWait.length;
    debtWaiting.value = _debtWait.length;
    await _persistWaiting();
    return n;
  }

  /// Явное решение кассира «Снять» (после предупреждения, что долг клиента не запишется): чек уходит из очереди (статус `dropped`, запись остаётся в истории),
  /// остаток товара на телефоне возвращается ([OutboxMeta.drop]). Возвращает, сколько снято.
  Future<int> dropWaitingDebt() async {
    var n = 0;
    await _settleQueue();
    final rows = await db.pending();
    for (final r in rows) {
      if (r.kind != 'sale' || !_debtWait.contains(r.id)) continue;
      try {
        await OutboxMeta.drop(db, r);
        // 2026-12-11 (ревью денег, п. 1): привязанный к чеку бонус клиента тоже снимается — по снятому чеку баллы не начисляются и не списываются
        for (final b in rows) {
          if (bonusAfter(b) == r.id) {
            await OutboxMeta.drop(db, b);
            Audit.log('sync', 'Бонус ${b.id} к снятому чеку «в долг» ${r.id}: снят вместе с ним');
          }
        }
        _rowWait.remove(r.id);
        _debtWait.remove(r.id);
        n++;
        Audit.log('sync', 'Чек «в долг» ${r.id}: снят по решению кассира, долг клиента не записан');
      } catch (e) {
        Audit.log('error', 'Чек «в долг» ${r.id}: не удалось снять: $e');
      }
    }
    shiftWaiting.value = _rowWait.length;
    debtWaiting.value = _debtWait.length;
    await _persistWaiting();
    return n;
  }

  /// Ответ сервера «лежу / перегружен»: запись остаётся ждать (а не «Не принято»).
  static bool isServerDown(ApiException e) => e.status != null && (e.status! >= 500 || e.status == 408 || e.status == 429);

  /// 2026-10-29 (аудит, п. 3): кто держит замок отправки очереди — 'app' (основной изолят) или 'bg' (фоновая задача WorkManager).
  final String lockOwner;

  /// 2026-10-30 (оптимизация, п. 14): есть ли неотправленная очередь этого входа — по этому ставится или снимается фоновая задача
  /// WorkManager (задаёт основной изолят; в самой фоновой задаче не нужен).
  final void Function(bool hasUnsent)? onUnsentChanged;

  /// 2026-11-06 (аудит №5, М7-08): повторный запрос признаков сервера, если шаг весов компании не получили (см. ServerCapabilities.stepUnknown).
  final Future<void> Function()? refreshCapabilities;

  SyncService({required this.db, required this.sales, required this.stock, required this.catalog, required this.owner, this.quotes, this.lockOwner = 'app', this.onUnsentChanged, this.refreshCapabilities});

  /// 2026-10-30 (оптимизация, п. 3, 14): есть ли что отправлять ЭТОМУ входу. Дёшево: без ждущих записей тела не читаются.
  Future<bool> hasOwnWork() async {
    if (!await db.hasPending()) return false;
    final me = owner();
    final legacy = await db.getSetting(OutboxMeta.legacyOwnerSetting);
    // 2026-11-01 (М-07): счёт в SQL, тела ждущих записей не читаются и не разбираются
    return await db.pendingCountFor(me, legacyOwner: legacy) > 0;
  }

  /// Приложение сворачивается или только что запустилось: поставить фоновую отправку, если очередь не пуста, иначе снять.
  Future<void> planBackground() async {
    final cb = onUnsentChanged;
    if (cb == null) return;
    try {
      cb(await hasOwnWork());
    } catch (e) {
      Audit.log('error', 'sync: planBackground: $e'); // 2026-12-11 (аудит раунда 4, О-1): раньше ошибка глоталась молча; поведение прежнее
      // фоновая задача — страховка, сбой не мешает
    }
  }

  bool _started = false;

  /// 2026-10-29 (срочно, «Скорость синхронизации»): после неудачного прохода (нет связи, ошибка сервера) таймер повторяет не чаще
  /// раза в минуту (было каждые 20 секунд — телефон будил радио впустую). Возврат в приложение и появление связи идут мимо этой паузы.
  DateTime? _failedAt;
  static const failedBackoff = Duration(seconds: 60);

  void _tick() {
    final f = _failedAt;
    if (f != null && DateTime.now().difference(f) < failedBackoff) return;
    final r = _retryAt; // 2026-11-05 (М6-05): пауза после ответа «сервер не работает» нарастает до 10 минут
    if (r != null && DateTime.now().isBefore(r)) return;
    runOnce();
  }

  void _arm() {
    _timer?.cancel();
    _timer = Timer.periodic(const Duration(seconds: 20), (_) => _tick());
  }

  void start() {
    authPaused = false;
    _started = true;
    _failedAt = null;
    _arm();
    unawaited(restoreWaiting()); // 2026-12-11: ждущие смену чеки — из базы, не ждём прохода очереди
    // 2026-10-30 (оптимизация, чистка очереди): старые отправленные записи (старше 30 дней, сверх 500 последних) удаляются
    unawaited(db.purgeOutbox().catchError((_) => 0));
    runOnce();
  }

  void stop() {
    _started = false;
    _timer?.cancel();
  }

  /// Приложение ушло в фон — опрос по таймеру на паузу (очередь в фоне уходит задачей WorkManager). Возврат: [resume].
  void pause() => _timer?.cancel();

  void resume() {
    if (_started) _arm();
  }

  /// Только очередь (чеки, приход, ревизия), без каталога. Если проход уже идёт — дожидается его и делает ещё один
  /// (чек мог встать в очередь уже после старта прохода). Закрытие смены ждёт именно это.
  Future<void> runQueue() async {
    await restoreWaiting();
    final busy = _queueRun;
    if (busy != null) {
      await busy.catchError((_) {});
      final next = _queueRun; // за время ожидания проход мог начать другой ожидающий
      if (next != null) return next.catchError((_) {});
    }
    final f = _lockedDrain();
    _queueRun = f;
    try {
      await f;
    } finally {
      if (identical(_queueRun, f)) _queueRun = null;
    }
  }

  Future<void> runOnce({bool force = false}) async {
    // Таймер: очередь уже идёт — не ждём и не копим проходы.
    if (_queueRun == null) await runQueue();
    if (ServerCapabilities.stepUnknown) {
      try {
        await refreshCapabilities?.call();
      } catch (e) {
        Audit.log('error', 'sync: runOnce: $e'); // 2026-12-11 (аудит раунда 4, О-1): раньше ошибка глоталась молча; поведение прежнее
        // шаг весов подождёт следующего прохода
      }
    }
    var failed = lastError != null && await db.hasPending(); // очередь не ушла (нет связи, ошибка сервера)
    if (!_quotesRunning) {
      _quotesRunning = true;
      try {
        await quotes?.call();
      } catch (e) {
        Audit.log('error', 'sync: runOnce: $e'); // 2026-12-11 (аудит раунда 4, О-1): раньше ошибка глоталась молча; поведение прежнее
        // КП подождут следующего раза — очередь чеков важнее
      } finally {
        _quotesRunning = false;
      }
    }
    // 2026-10-29 (аудит, п. 2): лента изменений дешёвая — спрашиваем раз в минуту; без ленты — полная загрузка раз в 5 минут, как раньше
    final every = catalog.feedActive ? const Duration(seconds: 60) : const Duration(minutes: 5);
    if (!_catalogRunning && !authPaused && (force || DateTime.now().difference(_lastCatalog) > every)) {
      _catalogRunning = true;
      try {
        await catalog.sync();
        _lastCatalog = DateTime.now();
        if (!failed) lastError = null; // связь есть, очередь пуста — старая ошибка не висит на экране «Синхронизация»
      } on ApiException catch (e) {
        lastError = e.message;
        failed = true;
      } catch (e) {
        lastError = '$e';
        failed = true;
      } finally {
        _catalogRunning = false;
      }
    }
    _failedAt = failed ? DateTime.now() : null;
  }

  /// Очередь уходит под общим замком (см. [AppDatabase.tryAcquireQueueLock]): основной изолят и фоновая задача не шлют одновременно.
  /// Замок занят другим — ждём до 20 секунд (закрытие смены ждёт именно это), потом пропускаем проход.
  Future<void> _lockedDrain() async {
    // 2026-10-30 (оптимизация, п. 3): очередь пуста — замок не берём и в базу не пишем (раньше каждые 20 секунд — две записи
    // в settings даже при пустой очереди: ~8 600 записей в сутки при открытом приложении). Замок нужен только при отправке.
    final has = await hasOwnWork();
    onUnsentChanged?.call(has);
    if (!has) return;
    var got = false;
    for (var i = 0; i < 20 && !got; i++) {
      got = await db.tryAcquireQueueLock(lockOwner);
      if (!got) await Future<void>.delayed(const Duration(seconds: 1));
    }
    if (!got) return;
    try {
      await _drainQueue();
    } finally {
      await db.releaseQueueLock(lockOwner);
    }
  }

  Future<void> _drainQueue() async {
    final me = owner();
    final legacy = await db.getSetting(OutboxMeta.legacyOwnerSetting);
    var downThisPass = false;
    var waiting = 0;
    final shiftCtx = await activeShiftId();
    final refusedShifts = <String>{}; // смены, на которые сервер уже ответил «закрыта» в этом проходе (остальные чеки с ними не шлём)
    final rows = await db.pending();
    _rowWait.removeWhere((id, _) => !rows.any((r) => r.id == id)); // чек ушёл или снят — пауза не нужна
    _returnWait.removeWhere((id, _) => !rows.any((r) => r.id == id));
    _debtWait.removeWhere((id) => !rows.any((r) => r.id == id));
    for (var row in rows) {
      // К-6: чек другого аккаунта (вход сменили) — не отправляем под этим токеном, ждёт входа своим логином.
      if (!OutboxMeta.belongsTo(row, me, legacyOwner: legacy)) continue;
      // 2026-12-11 (ревью денег, п. 5): текст чека — свежий из базы: кассир мог только что нажать «Отправить в текущую смену» (убрана смена), а проход держал старую копию
      if (row.kind == 'sale') {
        final fresh = await (db.select(db.outbox)..where((o) => o.id.equals(row.id))).getSingleOrNull();
        if (fresh == null || fresh.status != 'pending') continue;
        row = fresh;
      }
      // 2026-12-11 (блокер №2): чек, на который сервер уже ответил «смена закрыта», ждёт паузу (с исходной сменой в теле) или решения кассира
      if (row.kind == 'sale' && rowShiftWaitActive(row.id, shiftCtx, DateTime.now())) continue;
      // 2026-12-19 (аудит 19.12, п. 2): возврат, на который сервер ответил «смена закрыта», ждёт открытия смены (та же растущая пауза, что у чека)
      if (row.kind == 'return' && returnShiftWaitActive(row.id, shiftCtx, DateTime.now())) continue;
      if (row.kind == 'sale' && refusedShifts.isNotEmpty) {
        final sid = _shiftOf(row.body);
        if (sid != null && refusedShifts.contains(sid)) {
          noteRowShiftRefusal(row.id, shiftCtx, DateTime.now()); // у той же смены тот же ответ — без лишнего запроса
          if (isDebtBody(row.body)) _debtWait.add(row.id);
          continue;
        }
      }
      // 2026-11-02 (М2-07): замок очереди живёт 3 минуты — продлеваем перед каждой записью
      try {
        await db.renewQueueLock(lockOwner);
      } catch (e) {
        Audit.log('error', 'sync: _drainQueue: $e'); // 2026-12-11 (аудит раунда 4, О-1): раньше ошибка глоталась молча; поведение прежнее
        // продление — страховка
      }
      try {
        switch (row.kind) {
          case 'sale':
            final resp = await sales.replay(row);
            await db.markSent(row.id, serverId: str(resp, 'id'), serverNumber: str(resp, 'number'));
            SalesRepository.noteWarnings(resp, number: str(resp, 'number')); // 2026-11-05: below_cost / negative_stock досылки — в журнал
            _rowWait.remove(row.id); // 2026-12-11: чек ушёл — ожидание смены закончилось
          case 'bonus':
            await sales.replayBonus(row); // 2026-11-01 (М-05): бонусы клиента, не прошедшие сразу после продажи
          case 'receive':
            await stock.replayReceiving(row);
          case 'audit':
            await stock.replayAudit(row, fromQueue: true); // 2026-10-29: из очереди ревизия не проводится (см. replayAudit)
          case 'barcode':
            await stock.replayBarcodeBind(row); // 2026-11-20: штрихкод, привязанный к товару накладной умной камеры
          case 'return':
            await OutboxHandlers.requireReturns().replay(sales.api, db, row); // 2026-12-18 (аудит 18.12, волна 2): возврат, сохранённый без связи, — тем же ключом
            _returnWait.remove(row.id);
        }
        lastError = null;
        await _clearTally(row.id);
      } on ApiException catch (e) {
        lastError = e.message;
        if (e.status == 401) {
          // К-5: истёкшая сессия — не отказ по существу. Запись остаётся в очереди, досылка — после входа.
          await db.markAttempt(row.id, e.message, failed: false, count: false);
          authPaused = true;
          break;
        }
        if (e.status == null) {
          // нет связи — порядок не нарушаем, ждём (2026-11-06, М7-09: попытку не тратим)
          await db.markAttempt(row.id, e.message, failed: false, count: false);
          break;
        }
        // 2026-12-18 (ревью волны 2, п. 2): возврат без связи — деньги покупателю уже выданы. «Не принято» (и «Снять») — ТОЛЬКО когда сервер отказал по существу
        // (4xx). Исход неизвестен (5xx, 408, 429, 423/425, 409 без «ключ уже проведён») — запись ждёт и досылается тем же ключом сколько нужно: иначе «Снять» и
        // повторный возврат дали бы двойную выдачу. 409 idempotency_conflict — сервер уже провёл возврат с этим ключом: «отправлено», как у чека.
        if (row.kind == 'return') {
          if (e.status == 409 && SalesRepository.isKeyConflict(e.payload)) {
            await OutboxHandlers.requireReturns().alreadyDone(sales.api, db, row);
            lastError = null;
            continue;
          }
          // 2026-12-19 (аудит 19.12, п. 2): 400 shift_closed / shift_not_found на досылке возврата — деньги покупателю уже выданы, смены для записи нет.
          // Не «Не принято» (иначе «Снять» вернуло бы остаток чека, хотя деньги выданы): возврат остаётся в очереди, тем же ключом и телом, и уходит сам,
          // когда кассир откроет смену. Пауза растёт 30 с → 10 мин, как у чека; открыли смену — пауза снимается.
          if (e.isShiftClosedRefusal) {
            final failures = (_returnWait[row.id]?.failures ?? 0) + 1;
            final pause = shiftWaitPause(failures);
            _returnWait[row.id] = (failures: failures, until: DateTime.now().add(pause), ctx: shiftCtx);
            Audit.log('sync', 'Возврат ${row.id}: смена закрыта сервером (${e.code}) — возврат ждёт открытия смены, следующая попытка через ${pause.inSeconds} с или после открытия смены');
            await db.markAttempt(row.id, e.message, failed: false, count: false);
            continue;
          }
          if (isServerDown(e) || e.isTransient) {
            await db.markAttempt(row.id, e.message, failed: false, count: false);
            if (isServerDown(e)) {
              downThisPass = true;
              waiting = await db.pendingCountFor(me, legacyOwner: legacy);
              break;
            }
            continue;
          }
        }
        // 2026-12-11 (коды смены сервера, блокер №2): 400 `shift_closed` / `shift_not_found` на досылке чека — не «Не принято»: деньги взяты.
        // Тело чека НЕ меняется (смену не убираем): повтор с исходной сменой через растущую паузу, см. [releaseShiftWaiting].
        if (row.kind == 'sale' && e.isShiftClosedRefusal) {
          final sid = _shiftOf(row.body);
          if (sid != null) refusedShifts.add(sid);
          final pause = noteRowShiftRefusal(row.id, shiftCtx, DateTime.now());
          if (isDebtBody(row.body)) _debtWait.add(row.id); // 2026-12-11 (У-1): долг ждёт решения кассира, закрытие смены не блокирует
          Audit.log('sync', 'Чек ${row.id}: смена закрыта сервером (${e.code}) — чек ждёт, следующая попытка через ${pause.inSeconds} с или после открытия смены');
          await db.markAttempt(row.id, ApiText.saleShiftClosedWait, failed: false, count: false);
          lastError = ApiText.saleShiftClosedWait;
          continue;
        }
        // 2026-10-29 (аудит мобилки, п. 1): 409 idempotency_conflict на досылке — продажа с этим ключом у сервера УЖЕ есть:
        // «проведено, сверить», а не «Не принято» (иначе «Отправить снова» даст тот же 409, а «Снять» вернёт остаток зря).
        if (e.status == 409 && row.kind == 'sale' && SalesRepository.isKeyConflict(e.payload)) {
          await db.markSent(row.id);
          final note = ApiText.saleAlreadyPosted;
          await (db.update(db.outbox)..where((o) => o.id.equals(row.id))).write(OutboxCompanion(lastError: Value(note)));
          lastError = note;
          continue;
        }
        // 2026-11-01 (М-08): чек старше 7 суток — понятная причина сразу, без трёх повторов; в «Не принято» остаётся (деньги взяты, не снимать).
        // Провести его можно только с подтверждением владельца (accept_late + PIN) — это ждёт ответа Умара по pin/verify.
        if (e.status == 400 && row.kind == 'sale' && SalesRepository.isTooOld(e.payload)) {
          lastError = ApiText.saleTooOld;
          await db.markAttempt(row.id, ApiText.saleTooOld, failed: true);
          continue;
        }
        // 2026-11-05 (сервер ceba67c): 400 duplicate_line на досылке — тот же товар по разной цене/единице; причина понятным текстом, в «Не принято»
        if (e.status == 400 && row.kind == 'sale' && SalesRepository.isDuplicateLine(e.payload)) {
          // 2026-11-06 (аудит №5, М7-06): деньги за чек уже взяты — один раз сводим строки одного товара в одну (итог тот же) и досылаем;
          // продажи у сервера нет (отказ до записи). Не помогло или сводить нечего — «Не принято» с понятным текстом, как раньше.
          final fixed = await db.getSetting(dupFixKey(row.id)) == null ? SalesRepository.mergeDuplicateLines(row.body) : null;
          if (fixed != null) {
            await db.setSetting(dupFixKey(row.id), '1');
            await (db.update(db.outbox)..where((o) => o.id.equals(row.id))).write(OutboxCompanion(body: Value(fixed)));
            await db.markAttempt(row.id, ApiText.saleDuplicateLine, failed: false);
            continue;
          }
          lastError = ApiText.saleDuplicateLine;
          await db.markAttempt(row.id, ApiText.saleDuplicateLine, failed: true);
          continue;
        }
        if (isServerDown(e)) {
          // 2026-11-05 (М6-05): сервер недоступен — запись ждёт; в «Не принято» только «чистая» 500 после многих попыток
          // или запись старше суток. Порядок очереди не нарушаем.
          final now = DateTime.now();
          final tally = parseTally(await db.getSetting(tallyKey(row.id)), now);
          final n500 = tally.n500 + (e.status == 500 ? 1 : 0);
          final old = now.difference(tally.first) > serverDownMaxAge;
          final giveUp = old || (e.status == 500 && n500 >= maxServer500Attempts);
          await db.markAttempt(row.id, e.message, failed: giveUp, count: false); // 2026-11-06 (М7-09): простой сервера считает свой счёт (tally)
          if (giveUp) {
            await _clearTally(row.id);
            continue;
          }
          await db.setSetting(tallyKey(row.id), formatTally(n500, tally.first, now));
          downThisPass = true;
          waiting = await db.pendingCountFor(me, legacyOwner: legacy);
          break;
        }
        if (e.isTransient) {
          final giveUp = row.attempts + 1 >= maxServerAttempts;
          await db.markAttempt(row.id, e.message, failed: giveUp);
          if (giveUp) continue;
          break;
        }
        // Отказ по существу — в «Не принято» с причиной.
        await db.markAttempt(row.id, e.message, failed: true);
      } catch (e) {
        // 2026-10-22: любая другая ошибка (ответ не того вида и т. п.) больше не ломает очередь.
        lastError = '$e';
        if (row.kind == 'return') {
          // 2026-12-18 (ревью волны 2, п. 2): сбой разбора/базы после ответа сервера не доказывает, что возврат не проведён — в «Не принято» не уходит
          Audit.log('error', 'sync: возврат ${row.id}: $e');
          await db.markAttempt(row.id, '$e', failed: false, count: false);
          break;
        }
        final giveUp = row.attempts + 1 >= maxServerAttempts;
        await db.markAttempt(row.id, '$e', failed: giveUp);
        if (!giveUp) break;
      }
    }
    shiftWaiting.value = _rowWait.length;
    debtWaiting.value = _debtWait.length;
    await _persistWaiting();
    if (downThisPass) {
      _serverDownStreak++;
      serverDownSince ??= DateTime.now();
      serverDownWaiting = waiting;
      _retryAt = DateTime.now().add(serverDownPause(_serverDownStreak));
    } else {
      _serverDownStreak = 0;
      serverDownSince = null;
      serverDownWaiting = 0;
      _retryAt = null;
    }
  }
}
