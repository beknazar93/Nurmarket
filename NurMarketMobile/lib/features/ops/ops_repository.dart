import 'dart:convert';
import 'dart:math';

import 'package:drift/drift.dart' show Value;

import '../../core/api/api_client.dart';
import '../../core/db/database.dart';
import '../../core/sync/outbox_meta.dart';
import '../../core/util/audit.dart';
import '../sale/cart.dart';
import '../shift/shift_repository.dart' show ShiftRepository;
import 'return_ledger.dart';

/// 13.10, владелец: «все функции из старой кассы — и в мобилке». Операции кассы, которых не было на телефоне:
/// внесение и изъятие, долги клиентов и их оплата, возврат по чеку, отложенные чеки. Запросы — те же, что у кассы
/// (ShiftCashFlowSync, ClientDebtsApiService, SalesApiService.PosReturnSaleAsync).
class Debtor {
  final String clientId;
  final String name;
  final String phone;
  final double debt;
  final int salesCount;
  const Debtor(this.clientId, this.name, this.phone, this.debt, this.salesCount);
}

class OpsRepository {
  final ApiClient api;
  final AppDatabase db;
  OpsRepository(this.api, this.db);

  static String newKey() {
    final r = Random.secure();
    String hex(int n) => List.generate(n, (_) => r.nextInt(16).toRadixString(16)).join();
    return '${hex(8)}-${hex(4)}-4${hex(3)}-${(8 + r.nextInt(4)).toRadixString(16)}${hex(3)}-${hex(12)}';
  }

  /// 2026-10-22 (мобилка, деньги): ключ операции живёт до успеха — как PendingIdempotencyKey кассы. Раньше source_id и
  /// ключ возврата были новыми при каждом вызове: повтор после обрыва = двойное внесение или двойной возврат. Пока исход
  /// прошлой попытки с той же подписью (касса, сумма, причина…) неизвестен, повтор идёт тем же ключом; хранится в базе
  /// телефона 10 минут (как ReturnSaleDialog.PendingReturn кассы).
  static const _pendingPrefix = 'ops.pending.';
  static const _pendingLife = Duration(minutes: 10);

  /// 2026-11-05 (аудит №4, М6-04): раньше на тип операции была ОДНА ячейка — возврат по чеку №121 затирал ключ неизвестного
  /// возврата №120, и повтор №120 уходил с новым ключом (двойной возврат). Теперь в ячейке список до [_pendingMax] записей
  /// {sig, key, at}, ключ ищется по подписи. Возврат помнится 24 часа, остальные операции — 10 минут (повтор такого же
  /// внесения через сутки не должен «молча находить» старую запись).
  static const _pendingMax = 5;
  static Duration _lifeOf(String op) => op == 'return' ? const Duration(hours: 24) : _pendingLife;

  /// Последний [pendingKey] вернул прежний ключ (это повтор неудачной попытки).
  bool lastKeyReused = false;

  /// Записи ячейки операции [op]: свежие, новые первыми. Понимает и прежний формат (одна запись-Map).
  Future<List<Map<String, dynamic>>> _pendingEntries(String op) async {
    final raw = await db.getSetting('$_pendingPrefix$op');
    if (raw == null || raw.isEmpty) return [];
    try {
      final decoded = jsonDecode(raw);
      final list = decoded is List ? decoded : [decoded];
      final life = _lifeOf(op);
      final now = DateTime.now();
      return [
        for (final e in list)
          if (e is Map && e['key'] is String && e['sig'] is String)
            if ((DateTime.tryParse(e['at'] as String? ?? '')) case final at? when now.difference(at) < life) e.cast<String, dynamic>(),
      ];
    } catch (e) {
      Audit.log('error', 'ops_repository: _pendingEntries: $e'); // 2026-12-19 (аудит 19.12, оптимизация): раньше ошибка глоталась молча; поведение прежнее
      return [];
    }
  }

  Future<String> pendingKey(String op, String signature) async {
    final entries = await _pendingEntries(op);
    for (final e in entries) {
      if (e['sig'] == signature) {
        lastKeyReused = true;
        return e['key'] as String;
      }
    }
    lastKeyReused = false;
    final key = newKey();
    entries.insert(0, {'key': key, 'sig': signature, 'at': DateTime.now().toIso8601String()});
    if (entries.length > _pendingMax) entries.removeRange(_pendingMax, entries.length);
    await db.setSetting('$_pendingPrefix$op', jsonEncode(entries));
    return key;
  }

  /// Операция [signature] прошла (или сервер отказал по существу) — её ключ забыт, ключи других операций остаются.
  Future<void> forgetKey(String op, String signature) => _forgetIn(db, op, signature);

  /// 2026-12-18: то же без экземпляра (снятие возврата из очереди [releaseQueuedReturn] вызывается без api).
  static Future<void> _forgetIn(AppDatabase db, String op, String signature) async {
    final raw = await db.getSetting('$_pendingPrefix$op');
    if (raw == null || raw.isEmpty) return;
    List<Map<String, dynamic>> entries;
    try {
      final decoded = jsonDecode(raw);
      entries = [
        for (final e in (decoded is List ? decoded : [decoded]))
          if (e is Map && e['key'] is String && e['sig'] is String) e.cast<String, dynamic>(),
      ];
    } catch (e) {
      Audit.log('error', 'ops: _forgetIn: $e');
      entries = [];
    }
    entries.removeWhere((e) => e['sig'] == signature);
    await db.setSetting('$_pendingPrefix$op', entries.isEmpty ? '' : jsonEncode(entries));
  }

  /// Исход неизвестен (обрыв, тайм-аут, 5xx) — ключ оставить для повтора.
  static bool outcomeUnknown(Object e) => e is! ApiException || e.status == null || e.status == 408 || e.status == 429 || e.status! >= 500;

  Future<T> _withKey<T>(String op, String signature, Future<T> Function(String key) run) async {
    final key = await pendingKey(op, signature);
    try {
      final r = await run(key);
      await forgetKey(op, signature);
      return r;
    } catch (e) {
      if (!outcomeUnknown(e)) await forgetKey(op, signature);
      rethrow;
    }
  }

  /// Внесение (income, shift_drawer_inflow) или изъятие (expense, shift_drawer_outflow) — деньги ящика смены.
  /// source_id — ключ операции: перед повтором проверяем ?source_id= (как касса) — запись уже есть, второй раз не шлём.
  Future<void> cashFlow({required String shiftId, required String cashboxId, required bool withdrawal, required double amount, required String reason}) =>
      _withKey('cashflow', '$shiftId|$withdrawal|${amount.toStringAsFixed(2)}|$reason', (key) async {
        if (lastKeyReused && await _cashFlowExists(key)) return;
        await api.post(
          'api/construction/cashflows/',
          body: {
            'cashbox': cashboxId,
            'shift': shiftId,
            'type': withdrawal ? 'expense' : 'income',
            'name': '${withdrawal ? 'Изъятие' : 'Внесение'}${reason.isEmpty ? '' : ': $reason'}',
            'amount': amount.toStringAsFixed(2),
            'source_kind': withdrawal ? 'shift_drawer_outflow' : 'shift_drawer_inflow',
            'source_id': key,
            'payment_method': 'cash',
          },
        );
      });

  Future<bool> _cashFlowExists(String sourceId) async {
    try {
      final rows = asList(await api.get('api/construction/cashflows/', query: {'source_id': sourceId}));
      return rows.any((r) => str(r, 'source_id') == sourceId);
    } on ApiException catch (e) {
      if (e.status == null) rethrow; // нет связи — и запись не отправится
      return false;
    }
  }

  /// Журнал денег смены (Т25): GET api/construction/cashflows/?shift= — внесения и изъятия этой смены.
  Future<List<(DateTime? at, String name, double amount, bool outflow)>> shiftCashFlows(String shiftId) async {
    final data = {
      'results': await getAllPages(api, 'api/construction/cashflows/', query: {'shift': shiftId}, pageSize: 200, maxPages: 10),
    };
    final out = <(DateTime?, String, double, bool)>[];
    for (final m in asList(data)) {
      final kind = (str(m, 'source_kind') ?? '').toLowerCase();
      if (!kind.startsWith('shift_drawer')) continue; // только внесения/изъятия, без продаж
      final type = (str(m, 'type') ?? '').toLowerCase();
      out.add((
        DateTime.tryParse(str(m, 'created_at') ?? '')?.toLocal(),
        str(m, 'name') ?? '',
        num0(m, 'amount'),
        type == 'expense' || kind.endsWith('outflow'),
      ));
    }
    out.sort((a, b) => (b.$1 ?? DateTime(2000)).compareTo(a.$1 ?? DateTime(2000)));
    return out;
  }

  /// Должники: GET api/main/clients/debtors/ постранично.
  Future<List<Debtor>> debtors() async {
    final out = <Debtor>[];
    for (var page = 1; page <= 20; page++) {
      final data = await api.get('api/main/clients/debtors/', query: {'min_amount': '0', if (page > 1) 'page': '$page'});
      for (final row in asList(data)) {
        final id = str(row, 'client') ?? str(row, 'id');
        if (id == null) continue;
        out.add(
          Debtor(
            id,
            str(row, 'full_name') ?? str(row, 'client_name') ?? '',
            str(row, 'phone') ?? '',
            num0(row, 'debt_total'),
            num0(row, 'sales_count').round(),
          ),
        );
      }
      if (data is! Map || data['next'] is! String) break;
    }
    out.sort((a, b) => b.debt.compareTo(a.debt));
    return out;
  }

  /// 2026-10-26 (живой аудит, П5): последний загруженный список должников — показывается с «Повторить», когда связи нет.
  /// Хранится в настройках телефона (не в схеме базы); [owner] — чужой список другому аккаунту не показываем.
  static const _debtorsCacheKey = 'debtors.cache';

  Future<void> cacheDebtors(String owner, List<Debtor> rows) => db.setSetting(
    _debtorsCacheKey,
    jsonEncode({
      'owner': owner,
      'at': DateTime.now().toIso8601String(), // 2026-10-29 (аудит, п. 5): «список от ЧЧ:ММ»
      'rows': [
        for (final d in rows) {'id': d.clientId, 'n': d.name, 'p': d.phone, 'd': d.debt, 'c': d.salesCount},
      ],
    }),
  );

  /// Когда сохранён последний список должников этого аккаунта (null — не знаем).
  Future<DateTime?> debtorsCachedAt(String owner) async {
    try {
      final m = (jsonDecode(await db.getSetting(_debtorsCacheKey) ?? '') as Map).cast<String, dynamic>();
      if (m['owner'] != owner) return null;
      return DateTime.tryParse('${m['at'] ?? ''}');
    } catch (e) {
      Audit.log('error', 'ops_repository: debtorsCachedAt: $e'); // 2026-12-19 (аудит 19.12, оптимизация): раньше ошибка глоталась молча; поведение прежнее
      return null;
    }
  }

  Future<List<Debtor>?> cachedDebtors(String owner) async {
    final raw = await db.getSetting(_debtorsCacheKey);
    if (raw == null || raw.isEmpty) return null;
    try {
      final m = (jsonDecode(raw) as Map).cast<String, dynamic>();
      if (m['owner'] != owner) return null;
      return [
        for (final r in (m['rows'] as List).cast<Map<String, dynamic>>())
          Debtor(r['id'] as String, r['n'] as String? ?? '', r['p'] as String? ?? '', (r['d'] as num?)?.toDouble() ?? 0, (r['c'] as num?)?.toInt() ?? 0),
      ];
    } catch (e) {
      Audit.log('error', 'ops_repository: cachedDebtors: $e'); // 2026-12-19 (аудит 19.12, оптимизация): раньше ошибка глоталась молча; поведение прежнее
      return null;
    }
  }

  /// Оплата долга одной суммой: сервер гасит от старых долгов к новым; повтор с тем же ключом не проводит деньги дважды.
  /// 2026-10-22 (мобилка, деньги): ключ живёт до успеха (раньше — только пока открыт диалог: повтор после ошибки = новый).
  /// 2026-12-10 (П1, долги; ответ Умара 07.12 «всегда передавать cashbox или shift»): деньги оплаты долга без кассы падали в «Основную» —
  /// теперь кроме смены уходит и касса ([cashboxId], а нет её — касса входа). Сервер сам выбирает: cashbox → касса открытой смены.
  Future<Map<String, dynamic>> payDebt({required String clientId, required double amount, required String method, String? shiftId, String? cashboxId}) =>
      _withKey('paydebt', '$clientId|${amount.toStringAsFixed(2)}|$method', (key) async {
        final box = cashboxId ?? api.session?.cashboxId;
        final resp = await api.post(
          'api/main/clients/$clientId/pay-debt/',
          body: {
            'amount': amount.toStringAsFixed(2),
            'method': method,
            if (shiftId != null && !shiftId.startsWith('offline-')) 'shift': shiftId,
            if (box != null && box.isNotEmpty) 'cashbox': box,
          },
          headers: {'Idempotency-Key': key},
        );
        return resp is Map<String, dynamic> ? resp : <String, dynamic>{};
      });

  /// 2026-12-11 (владелец: смешанная оплата долга, как в кассе): две оплаты одним действием — сначала наличная часть, затем безналичная; каждая — отдельный
  /// запрос pay-debt со своим ключом повтора (как PayMixedAsync кассы). Первая не принята — вторая не уходит, исключение первой уходит наверх (ничего не оплачено).
  /// Принята первая, не принята вторая — [MixedDebtPartial]: деньги по наличной части уже у сервера, брать их повторно нельзя.
  Future<void> payDebtMixed({required String clientId, required double cash, required double nonCash, String? shiftId, String? cashboxId}) async {
    await payDebt(clientId: clientId, amount: cash, method: 'cash', shiftId: shiftId, cashboxId: cashboxId);
    try {
      await payDebt(clientId: clientId, amount: nonCash, method: 'transfer', shiftId: shiftId, cashboxId: cashboxId);
    } on ApiException catch (e) {
      // 2026-12-11 (ревью денег, п. 2): обрыв, тайм-аут, 5xx, 408 — исход безналичной части НЕИЗВЕСТЕН (сервер мог её принять, ответ потерялся); ясный отказ (4xx) — не принята
      final unknown = e.status == null || e.status! >= 500 || e.status == 408;
      throw MixedDebtPartial(cash, e, unknown: unknown);
    }
  }

  /// Возврат: весь чек (lines пусто) или строки {sale_item_id, quantity} — тот же запрос, что кнопка «Возврат» сайта.
  /// 2026-10-22 (мобилка, деньги): ключ повтора живёт до успеха (раньше новый при каждой попытке — двойной возврат).
  /// 2026-11-26 (проверка сфер, autoparts; как ReturnPinRetry кассы): сервер может ответить 403 pin_required («Подтверждать PIN» у компании) — тогда
  /// [askPin] (окно PIN → users/auth/pin/verify/ → токен) и повтор с X-Confirm-Token. Отмена PIN (null) — исходная ошибка. Второй раз PIN не спрашиваем.
  /// Отказ 403 ничего не проводит, поэтому повтор — запрос с тем же телом; ключ повтора после 4xx забывается, как у любого отказа.
  Future<Map<String, dynamic>> returnSale(String saleId, List<(String itemId, double qty)> lines, {Future<String?> Function()? askPin, String? shiftId}) async {
    try {
      final r = await _returnOnce(saleId, lines, shiftId: shiftId);
      await _notePin(false);
      return r;
    } on ApiException catch (e) {
      if (e.isPinRequired) await _notePin(true); // 2026-12-18 (ревью волны 2, п. 3): у компании возврат с PIN — без связи такой возврат в очередь не ставим
      if (!e.isPinRequired || askPin == null) rethrow;
      final token = await askPin();
      if (token == null || token.isEmpty) rethrow;
      return _returnOnce(saleId, lines, confirmToken: token, shiftId: shiftId);
    }
  }

  static String _retQty(double v) => v == v.roundToDouble() ? v.toInt().toString() : v.toStringAsFixed(3);

  /// 2026-12-18 (аудит 18.12, волна 2): подпись возврата (чек + строки с количеством) — по ней ищется ключ повтора и запись очереди.
  static String returnSig(String saleId, List<(String itemId, double qty)> lines) => '$saleId|${lines.map((l) => '${l.$1}:${_retQty(l.$2)}').join(',')}';

  /// Строки возврата для тела запроса (пусто — возврат всего чека).
  static List<Map<String, String>> _returnItems(List<(String itemId, double qty)> lines) => [
    for (final (id, v) in lines) {'sale_item_id': id, 'quantity': _retQty(v)},
  ];

  /// 2026-12-18 (ответ сервера 18.12): смену для возврата выбирает сервер — `shift_id` из тела, если она ОТКРЫТА и на той же кассе; иначе смена чека, если открыта; иначе
  /// открытая смена кассира; иначе деньги из ящика не идут. В закрытую смену — никогда. Передаём открытую смену кассира; `offline-…` (смена ещё не на сервере) не шлём.
  static String? _shiftField(String? id) => id == null || id.isEmpty || id.startsWith('offline-') ? null : id;

  Future<Map<String, dynamic>> _returnOnce(String saleId, List<(String itemId, double qty)> lines, {String? confirmToken, String? shiftId}) {
    final sig = returnSig(saleId, lines);
    return _returnWithFreshness(saleId, sig).then((_) => _withKey('return', sig, (key) async {
      final resp = await api.post(
        'api/main/pos/sales/$saleId/return/',
        body: {
          'idempotency_key': key,
          'cashbox_role': 'pos_main',
          'shift_id': ?_shiftField(shiftId), // 2026-12-18 (ответ сервера 18.12): открытая смена кассира
          if (lines.isNotEmpty) 'items': _returnItems(lines),
        },
        headers: confirmToken == null ? null : {'X-Confirm-Token': confirmToken},
      );
      return resp is Map<String, dynamic> ? resp : <String, dynamic>{};
    }));
  }

  // ------------------------------------------------------------------ 2026-12-18 (аудит 18.12, волна 2): возврат без связи

  static const _pinSetting = 'ops.returnNeedsPin';

  Future<void> _notePin(bool needs) async {
    try {
      await db.setSetting(_pinSetting, needs ? '1' : '');
    } catch (e) {
      Audit.log('error', 'ops: _notePin: $e');
    }
  }

  /// 2026-12-18 (ревью волны 2, п. 3): последний онлайн-возврат на этом телефоне требовал PIN («Подтверждать PIN» у компании). Досылка из очереди идёт
  /// без кассира и без X-Confirm-Token — сервер ответил бы 403 pin_required каждый раз, поэтому без связи такой возврат не сохраняется (деньги не выдавать).
  Future<bool> returnNeedsPin() async => await db.getSetting(_pinSetting) == '1';

  /// Возврат можно отложить в очередь: сервер не ответил вообще (нет связи, тайм-аут) или шлюз лежит (502/503/504). Обычная 500 и отказы 4xx — нет:
  /// это ответ сервера по существу этого возврата, он идёт кассиру как раньше.
  static bool returnQueueable(Object e) => e is ApiException && (e.status == null || e.status == 408 || e.status == 502 || e.status == 503 || e.status == 504);

  /// Возврат, уже лежащий в очереди (ждёт отправки или не принят) — по подписи [returnSig]. Второй такой же возврат с экрана не отправляется:
  /// деньги покупателю уже выданы по первому. null — такого нет.
  Future<OutboxData?> queuedReturnFor(String saleId, List<(String itemId, double qty)> lines) async {
    final sig = returnSig(saleId, lines);
    final rows = await (db.select(db.outbox)..where((o) => o.kind.equals('return'))..where((o) => o.status.isIn(const ['pending', 'failed']))).get();
    for (final r in rows) {
      try {
        if ((jsonDecode(r.body) as Map)['sig'] == sig) return r;
      } catch (e) {
        Audit.log('error', 'ops: queuedReturnFor: $e'); // тело записи повреждено — такая запись не считается
      }
    }
    return null;
  }

  /// 2026-12-18 (ревью волны 2, п. 5): в очереди есть ждущий или не принятый возврат по этому чеку (любой состав). Пока он не решён — новый возврат по чеку
  /// не оформляется: сервер ещё не подтвердил прошлый, остаток чека и строки неизвестны, второй возврат мог бы выдать деньги дважды.
  Future<OutboxData?> queuedReturnForSale(String saleId) async {
    final rows = await (db.select(db.outbox)..where((o) => o.kind.equals('return'))..where((o) => o.status.isIn(const ['pending', 'failed']))).get();
    for (final r in rows) {
      try {
        if ((jsonDecode(r.body) as Map)['sale'] == saleId) return r;
      } catch (e) {
        Audit.log('error', 'ops: queuedReturnForSale: $e');
      }
    }
    return null;
  }

  /// Сохранить возврат в очередь (kind 'return') — сервер не ответил. Ключ идемпотентности — тот же, что у онлайн-попытки с этой подписью
  /// (создан ДО первой отправки в [_withKey]): если первая попытка на самом деле дошла до сервера, досылка тем же ключом второй возврат не проведёт.
  /// Запись очереди — id `return-<ключ>`, повторный вызов не создаёт вторую. Возвращает id записи.
  Future<String> queueReturn(String saleId, List<(String itemId, double qty)> lines, {required String number, required double amount, String reason = '', String? shiftId}) async {
    final sig = returnSig(saleId, lines);
    final key = await pendingKey('return', sig);
    final id = 'return-$key';
    final exists = await (db.select(db.outbox)..where((o) => o.id.equals(id))).getSingleOrNull();
    if (exists != null) return id;
    final body = <String, dynamic>{
      'sale': saleId,
      'number': number,
      'sig': sig,
      'amount': amount,
      if (reason.isNotEmpty) 'reason': reason, // сервер причину не принимает (как касса) — в тело запроса не идёт, только для истории телефона
      'idempotency_key': key,
      'cashbox_role': 'pos_main',
      'shift_id': ?_shiftField(shiftId), // 2026-12-18 (ответ сервера 18.12): смена на момент постановки; при досылке заменяется открытой на тот момент
      if (lines.isNotEmpty) 'items': _returnItems(lines),
    };
    await db.enqueue(
      OutboxCompanion.insert(
        id: id,
        kind: 'return',
        body: jsonEncode(OutboxMeta.attach(body, owner: OutboxMeta.ownerOf(api.session), cashboxId: api.session?.cashboxId)),
        createdAt: DateTime.now(),
        total: Value(amount),
        summary: Value('№$number'),
      ),
    );
    return id;
  }

  /// 2026-12-18 (ответ сервера 18.12): открытая смена кассира на момент досылки (та же правка, что у продажи: только своя смена, кассир и касса из входа).
  /// null — смены нет или узнать не удалось (нет связи, ошибка): тогда `shift_id` не шлём, сервер выберет сам.
  Future<String?> _openShiftNow() async {
    final s = api.session;
    if (s == null) return null;
    try {
      final found = await ShiftRepository(api).findShift(s.cashboxId, cashierId: s.userId);
      return _shiftField(found.shift?.id);
    } catch (e) {
      Audit.log('error', 'ops: _openShiftNow: $e');
      return null;
    }
  }

  /// 2026-12-18 (ответ сервера 18.12): возврат без чека и возврат без открытой смены сервер отклоняет `shift_closed` — деньги из ящика выдавать не из чего.
  static String get shiftClosedText => _t5(
    'Смена не открыта — возврат с выдачей из кассы невозможен. Откройте смену и повторите.',
    'Смена ачык эмес — кассадан акча берүү менен кайтаруу мүмкүн эмес. Сменаны ачып, кайра аракет кылыңыз.',
    'Smena ochiq emas — kassadan pul berib qaytarish mumkin emas. Smenani oching va qayta urining.',
    'No open shift — a return paid out of the drawer is not possible. Open a shift and try again.',
    'Açık vardiya yok — kasadan ödemeli iade yapılamaz. Vardiyayı açıp tekrar deneyin.',
  );

  /// Досылка возврата из очереди (SyncService) тем же ключом и тем же телом, что у онлайн-возврата. Ответ сервера (в том числе повтор уже проведённого
  /// возврата) — запись «отправлено», ключ забывается; сумма документа сервера — в журнал возвратов чека. Исключение [ApiException] пробрасывается:
  /// очередь сама решит — ждать (нет связи, 5xx) или «Не принято» (4xx, возврат не проведён).
  Future<void> replayReturn(OutboxData row) async {
    final raw = OutboxMeta.strip((jsonDecode(row.body) as Map).cast<String, dynamic>());
    final saleId = '${raw['sale'] ?? ''}';
    final key = '${raw['idempotency_key'] ?? ''}';
    if (saleId.isEmpty || key.isEmpty) {
      throw ApiException(
        // 2026-12-19 (аудит 19.12, п. 9): текст доходит до кассира в «Не принято» — на 5 языках
        _t5(
          'Запись возврата повреждена.',
          'Кайтаруу жазуусу бузулган.',
          'Qaytarish yozuvi buzilgan.',
          'The return record is damaged.',
          'İade kaydı bozuk.',
        ),
        status: 400,
      );
    }
    final items = raw['items'];
    // 2026-12-18 (ответ сервера 18.12): смена в теле очереди могла закрыться, пока возврат ждал связи — берём смену, открытую НА МОМЕНТ ДОСЫЛКИ;
    // нет такой (или не удалось узнать) — shift_id не шлём, сервер сам возьмёт смену чека/кассира и в закрытую не запишет.
    final shiftId = await _openShiftNow();
    final Object? resp;
    try {
      resp = await api.post(
        'api/main/pos/sales/$saleId/return/',
        body: {
          'idempotency_key': key,
          'cashbox_role': raw['cashbox_role'] ?? 'pos_main',
          'shift_id': ?shiftId,
          if (items is List && items.isNotEmpty) 'items': items,
        },
        timeout: const Duration(seconds: 30),
      );
    } on ApiException catch (e) {
      // 403 pin_required: PIN без кассира не спросить — понятный текст в «Не принято» (возврат можно оформить заново на экране «Возврат»)
      if (e.isPinRequired) throw ApiException(ApiText.l?.pinRequiredText ?? e.message, status: e.status, payload: e.payload);
      // 2026-12-18 (ответ сервера 18.12): 400 shift_closed — открытой смены у кассира нет; понятный текст в «Не принято»
      if (e.isShiftClosedRefusal) throw ApiException(shiftClosedText, status: e.status, payload: e.payload);
      rethrow;
    }
    final rf = resp is Map && resp['refund'] is Map ? (resp['refund'] as Map).cast<String, dynamic>() : null;
    final serverAmount = rf == null ? null : (rf['amount'] != null ? num0(rf, 'amount') : (rf['total'] != null ? num0(rf, 'total') : null));
    final queued = (raw['amount'] as num?)?.toDouble();
    if (serverAmount != null && queued != null && serverAmount < queued - 0.009) {
      Audit.log('error', 'возврат из очереди ${raw['number']}: сервер записал ${serverAmount.toStringAsFixed(2)}, кассир выдал ${queued.toStringAsFixed(2)} — сверьте чек');
    }
    await ReturnLedger(db).settleQueued(saleId, key, serverAmount: serverAmount, serverDocId: rf == null ? null : str(rf, 'id'));
    await forgetKey('return', '${raw['sig'] ?? ''}');
    await db.markSent(row.id);
  }

  /// 2026-12-18 (ревью волны 2, п. 2): сервер ответил 409 idempotency_conflict — возврат с этим ключом у него уже есть. Запись «отправлено» с пометкой «сверьте»,
  /// ключ забывается; журнал чека остаётся как есть (деньги выданы один раз).
  Future<void> returnAlreadyDone(OutboxData row) async {
    final raw = (jsonDecode(row.body) as Map).cast<String, dynamic>();
    await forgetKey('return', '${raw['sig'] ?? ''}');
    await db.markSent(row.id);
    final note = _t5(
      'Сервер уже провёл этот возврат (ключ совпал) — сверьте его в разделе «Чеки».',
      'Сервер бул кайтарууну мурунтан эле өткөргөн (ачкыч дал келди) — «Чектер» бөлүмүнөн салыштырыңыз.',
      'Server bu qaytarishni allaqachon o\'tkazgan (kalit mos keldi) — «Cheklar» bo\'limida solishtiring.',
      'The server has already processed this return (same key) — check it in Receipts.',
      'Sunucu bu iadeyi zaten işledi (anahtar aynı) — Fişler bölümünden kontrol edin.',
    );
    await (db.update(db.outbox)..where((o) => o.id.equals(row.id))).write(OutboxCompanion(lastError: Value(note)));
  }

  /// Текст без контекста (очередь работает и в фоне): язык — по ApiText.l, иначе русский.
  static String _t5(String ru, String ky, String uz, String en, String tr) => switch (ApiText.l?.localeName) {
    'ky' => ky,
    'uz' => uz,
    'en' => en,
    'tr' => tr,
    _ => ru,
  };

  /// Кассир «снял» не принятый сервером возврат ([OutboxMeta.drop]): деньги по нему в журнале чека больше не считаются выданными, ключ повтора забыт —
  /// новая попытка пойдёт новым ключом. Деньги покупателю кассир уже выдал — предупреждение на экране «Синхронизация» (текст снятия).
  static Future<void> releaseQueuedReturn(AppDatabase db, OutboxData row) async {
    try {
      final raw = (jsonDecode(row.body) as Map).cast<String, dynamic>();
      await ReturnLedger(db).removeQueued('${raw['sale'] ?? ''}', '${raw['idempotency_key'] ?? ''}');
      await OpsRepository._forgetIn(db, 'return', '${raw['sig'] ?? ''}');
    } catch (e) {
      Audit.log('error', 'ops: releaseQueuedReturn: $e');
    }
  }

  /// 2026-11-05 (ревью волн 0–3, М-4): ключ возврата помнится 24 часа, но через сутки такой же законный возврат (вторая такая же
  /// штука) с тем же ключом сервер «повторил» бы ответом прошлого — кассир выдал бы деньги без записи на сервере. Если ключ старше
  /// [_pendingLife], сверяем с сервером. Нет документа или нет связи — прошлая попытка не прошла, повтор тем же ключом.
  /// 2026-11-06 (аудит №5, М7-05): есть документ возврата по этому чеку после создания ключа — НЕ решаем молча и НЕ шлём новый возврат
  /// (прошлая попытка могла пройти, а ответ потеряться — деньги ушли бы дважды): ключ забываем и бросаем [ReturnMaybeDone] —
  /// экран просит проверить возвраты по чеку и закрывается, после повторного открытия «можно вернуть» берётся свежее.
  Future<void> _returnWithFreshness(String saleId, String sig) async {
    final entries = await _pendingEntries('return');
    for (final e in entries) {
      if (e['sig'] != sig) continue;
      final at = DateTime.tryParse(e['at'] as String? ?? '');
      if (at == null || DateTime.now().difference(at) <= _pendingLife) return;
      final doc = await returnDocSince(saleId, at);
      if (doc != null) {
        await forgetKey('return', sig);
        throw ReturnMaybeDone(doc.at, doc.amount);
      }
      return;
    }
  }

  /// Есть ли у чека документ возврата, созданный не раньше [since] (минус запас 2 минуты). Нет связи — false.
  Future<bool> returnRecordedSince(String saleId, DateTime since) async => await returnDocSince(saleId, since) != null;

  /// Документ возврата по чеку, созданный не раньше [since]; null — нет или нет связи.
  /// 2026-11-06 (М7-16): [since] — время телефона, документ датирован часами сервера: переводим на часы сервера ([ServerClock.offset]).
  Future<({DateTime at, double amount})?> returnDocSince(String saleId, DateTime since) async {
    try {
      final rows = asList(await api.get('api/main/pos/returns/', query: {'sale': saleId}, timeout: const Duration(seconds: 8)));
      final from = since.toUtc().add(ServerClock.offset ?? Duration.zero).subtract(const Duration(minutes: 2));
      for (final r in rows) {
        if (str(r, 'sale') != saleId) continue;
        final at = DateTime.tryParse(str(r, 'created_at') ?? '');
        if (at != null && !at.toUtc().isBefore(from)) return (at: at.toLocal(), amount: num0(r, 'amount') > 0 ? num0(r, 'amount') : num0(r, 'total'));
      }
      return null;
    } catch (e) {
      Audit.log('error', 'ops_repository: returnDocSince: $e'); // 2026-12-19 (аудит 19.12, оптимизация): раньше ошибка глоталась молча; поведение прежнее
      return null;
    }
  }

  /// 2026-10-22 (мобилка, деньги): текущий остаток долга чека «в долг» с сервера (remaining_debt сделки, как
  /// ReturnSaleDialog кассы) — возврат не уменьшает долг, которого уже нет (клиент мог погасить). null — не получен.
  Future<double?> saleDebtLeft(Map<String, dynamic> sale) async {
    double? own;
    for (final k in ['debt_remaining', 'remaining_debt', 'debt_amount']) {
      if (sale[k] != null) {
        own = num0(sale, k);
        break;
      }
    }
    final dealId = str(sale, 'deal_id');
    final clientId = str(sale, 'client');
    // 2026-11-11 (сводка Умара): «sale:…» — долг по чеку, не сделка: карточку сделки не запрашиваем, остаток — из самого чека
    if (dealId == null || isCheckDebtId(dealId)) return own == null ? null : (own < 0 ? 0 : own);
    if (clientId == null) return null;
    try {
      final deal = await api.get('api/main/clients/$clientId/deals/$dealId/', timeout: const Duration(seconds: 8));
      if (deal is Map && deal['remaining_debt'] != null) {
        final v = num0(deal.cast<String, dynamic>(), 'remaining_debt');
        return v < 0 ? 0 : v;
      }
    } catch (e) {
      Audit.log('error', 'ops_repository: saleDebtLeft: $e'); // 2026-12-19 (аудит 19.12, оптимизация): раньше ошибка глоталась молча; поведение прежнее
      // остаток неизвестен — кассиру предупреждение
    }
    return null;
  }

  /// 2026-10-22 (мобилка, деньги): что записал сервер по последнему возврату чека — сумма документа (api/main/pos/returns/
  /// ?sale=) и выданные деньги (cashflows source_kind=pos_sale_return), как ServerReturnFiguresAsync кассы.
  Future<({double? doc, String? docId, double? cashOut})> serverReturnFigures(String saleId, Set<String> seenDocs) async {
    try {
      final rows = asList(await api.get('api/main/pos/returns/', query: {'sale': saleId}, timeout: const Duration(seconds: 8)));
      final mine = rows.where((r) => str(r, 'sale') == saleId && num0(r, 'amount') > 0 && !seenDocs.contains(str(r, 'id'))).toList()
        ..sort((a, b) => (str(b, 'created_at') ?? '').compareTo(str(a, 'created_at') ?? ''));
      if (mine.isEmpty) return (doc: null, docId: null, cashOut: null);
      final newest = mine.first;
      final at = DateTime.tryParse(str(newest, 'created_at') ?? '');
      double? cashOut;
      if (at != null) {
        final flows = asList(
          await api.get('api/construction/cashflows/', query: {'source_kind': 'pos_sale_return', 'source_id': saleId}, timeout: const Duration(seconds: 8)),
        );
        for (final f in flows) {
          final fAt = DateTime.tryParse(str(f, 'created_at') ?? '');
          if (str(f, 'source_id') != saleId || str(f, 'source_kind') != 'pos_sale_return' || fAt == null) continue;
          if (fAt.difference(at).inSeconds.abs() > 15) continue;
          cashOut = (cashOut ?? 0) + num0(f, 'amount');
        }
      }
      return (doc: num0(newest, 'amount'), docId: str(newest, 'id'), cashOut: cashOut);
    } catch (e) {
      Audit.log('error', 'ops_repository: serverReturnFigures: $e'); // 2026-12-19 (аудит 19.12, оптимизация): раньше ошибка глоталась молча; поведение прежнее
      return (doc: null, docId: null, cashOut: null);
    }
  }

  /// 2026-10-22 (мобилка, деньги): продажи смены — фильтр на сервере (?shift=) и страницы («Ещё»), а не первая страница
  /// продаж всей компании.
  Future<(List<Map<String, dynamic>>, bool)> shiftSales(String? shiftId, {int page = 1}) async {
    final data = await api.get('api/main/pos/sales/', query: {'page': page, if (shiftId != null && !shiftId.startsWith('offline-')) 'shift': shiftId});
    final rows = asList(data).where((m) => shiftId == null || str(m, 'shift') == null || str(m, 'shift') == shiftId).toList();
    final more = data is Map && data['next'] != null;
    return (rows, more);
  }

  // ------------------------------------------------------------------ отложенные чеки (на телефоне)

  static const _heldKey = 'held.carts';

  Future<List<HeldCart>> held() async {
    final raw = await db.getSetting(_heldKey);
    if (raw == null || raw.isEmpty) return [];
    try {
      return [for (final m in (jsonDecode(raw) as List).cast<Map<String, dynamic>>()) HeldCart.fromJson(m)];
    } catch (e) {
      Audit.log('error', 'ops_repository: held: $e'); // 2026-12-19 (аудит 19.12, оптимизация): раньше ошибка глоталась молча; поведение прежнее
      return [];
    }
  }

  Future<void> hold(Cart cart, String note) async {
    final list = await held();
    list.insert(0, HeldCart(id: newKey(), at: DateTime.now(), note: note, cart: cart));
    await db.setSetting(_heldKey, jsonEncode([for (final h in list) h.toJson()]));
  }

  Future<void> removeHeld(String id) async {
    final list = (await held())..removeWhere((h) => h.id == id);
    await db.setSetting(_heldKey, jsonEncode([for (final h in list) h.toJson()]));
  }
}

/// 2026-11-06 (аудит №5, М7-05): по чеку уже есть документ возврата, созданный после ключа прошлой (возможно, потерянной) попытки.
/// Новый возврат не отправлен: кассир проверяет возвраты по чеку.
class ReturnMaybeDone implements Exception {
  final DateTime at;
  final double amount;
  const ReturnMaybeDone(this.at, this.amount);
  @override
  String toString() => 'ReturnMaybeDone($at, $amount)';
}

class HeldCart {
  final String id;
  final DateTime at;
  final String note;
  final Cart cart;
  const HeldCart({required this.id, required this.at, required this.note, required this.cart});

  Map<String, dynamic> toJson() => {
    'id': id,
    'at': at.toIso8601String(),
    'note': note,
    'pct': cart.orderDiscountPercent,
    'sum': cart.orderDiscountSum,
    'lines': [
      for (final l in cart.lines)
        {
          'p': l.productId,
          'n': l.name,
          'pr': l.price,
          'q': l.qty,
          'w': l.isWeight,
          if (l.weightFlag != null) 'wf': l.weightFlag, // 2026-11-01
          'u': l.unit,
          'c': l.custom,
          'd': l.discount,
          'rp': l.retailPrice,
          'wp': l.wholesalePrice,
          'ws': l.wholesale,
          'v': l.variantId,
          // 2026-10-27 (М4): штука из упаковки — id упаковки, штук в упаковке, название (черновик чека и отложенные не теряют их)
          if (l.salePackageId != null) 'sp': l.salePackageId,
          if (l.perPack > 1) 'pp': l.perPack,
          if (l.packName != null) 'pn': l.packName,
          if (l.hasPromo)
            'pm': [
              for (final r in l.promo) {'position': r.position, 'min_amount': r.minAmount, 'discount_percent': r.percent, if (r.quantity != null) 'promo_quantity': r.quantity},
            ],
        },
    ],
  };

  static HeldCart fromJson(Map<String, dynamic> m) => HeldCart(
    id: m['id'] as String,
    at: DateTime.tryParse(m['at'] as String? ?? '') ?? DateTime.now(),
    note: m['note'] as String? ?? '',
    cart: Cart(
      orderDiscountPercent: (m['pct'] as num?)?.toDouble() ?? 0,
      orderDiscountSum: (m['sum'] as num?)?.toDouble() ?? 0,
      lines: [
        for (final l in (m['lines'] as List).cast<Map<String, dynamic>>())
          CartLine(
            productId: l['p'] as String,
            name: l['n'] as String,
            price: (l['pr'] as num).toDouble(),
            qty: (l['q'] as num).toDouble(),
            isWeight: l['w'] as bool? ?? false,
            weightFlag: l['wf'] as bool?,
            unit: l['u'] as String? ?? 'шт',
            custom: l['c'] as bool? ?? false,
            discount: (l['d'] as num?)?.toDouble() ?? 0,
            retailPrice: (l['rp'] as num?)?.toDouble(),
            wholesalePrice: (l['wp'] as num?)?.toDouble() ?? 0,
            wholesale: l['ws'] as bool? ?? false,
            variantId: l['v'] as String?,
            salePackageId: l['sp'] as String?,
            perPack: (l['pp'] as num?)?.toDouble() ?? 1,
            packName: l['pn'] as String?,
            promo: PromoRule.parse(l['pm']),
          ),
      ],
    ),
  );
}

/// Смешанная оплата долга: наличная часть принята сервером ([cashAccepted]), безналичная — нет ([cause]).
class MixedDebtPartial implements Exception {
  final double cashAccepted;
  final ApiException cause;
  /// true — безналичная часть могла пройти (обрыв связи, 5xx): не говорить «не принята»; повтор той же суммой идёт тем же ключом — безопасен.
  final bool unknown;
  const MixedDebtPartial(this.cashAccepted, this.cause, {this.unknown = false});
  @override
  String toString() => 'MixedDebtPartial($cashAccepted): ${cause.message}';
}
