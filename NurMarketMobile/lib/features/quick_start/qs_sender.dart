import 'dart:convert';

import 'package:uuid/uuid.dart';

import '../../core/api/api_client.dart';
import '../../core/db/database.dart';
import '../../core/util/audit.dart';
import 'qs_models.dart';

/// 2026-12-18 («ИИ-склад», быстрый старт, ТЗ п. 3.3 и раздел 6): слой отправки на сервер. До 18.12 стояла заглушка [NoopQuickStartSender];
/// после ответа сервера 18.12 работает [ApiQuickStartSender]: черновики товаров → `products/create-manual/` с `needs_review: true` (без цены),
/// строки скана → `inventory/sessions/<id>/lines/` пачками до 500 с `Idempotency-Key` на пачку. Экран и хранение сканов не менялись.

/// Что уходит на сервер: сессия, строки (у каждой свой ключ повтора) и черновики товаров. Сумм и цен здесь нет — их считает сервер.
class QsPayload {
  final QsSession session;
  final List<QsLine> lines;
  final List<QsDraft> drafts;

  /// 2026-12-19: номер уже открытого на сервере черновика акта, куда добавить строки (другой телефон начал раньше). null — заводить новый акт.
  /// Действует, только пока по этой сессии акт на сервере ещё не заведён (дальше строки идут в тот, что в прогрессе).
  final String? targetSession;
  const QsPayload({required this.session, required this.lines, required this.drafts, this.targetSession});
}

/// 2026-12-19 (ответ сервера 19.12): открытый на сервере акт-черновик из списка `inventory/sessions/` (новые сверху, у каждого status).
class QsServerDraft {
  final String id;
  final String number;
  final String date;
  final int? lines; // 2026-12-19: число строк в черновике, если сервер его отдаёт (иначе null — в списке не показываем)
  const QsServerDraft({required this.id, required this.number, this.date = '', this.lines});
}

/// 2026-12-19: итог проведения акта.
class QsApplyResult {
  final bool ok;
  final String? message;
  const QsApplyResult(this.ok, [this.message]);
}

enum QsSendStatus { sent, notConnected, failed }

class QsSendResult {
  final QsSendStatus status;
  final String? message;

  /// Сколько строк и новых товаров принял сервер за эту отправку (повтор тех же — не считается).
  final int sentLines;
  final int sentDrafts;
  const QsSendResult(this.status, [this.message, this.sentLines = 0, this.sentDrafts = 0]);
  static const notConnected = QsSendResult(QsSendStatus.notConnected);
}

abstract class QuickStartSender {
  /// Сервер готов принять сессию (форма API утверждена и реализация подключена). Кнопка отправки активна только при true.
  bool get available;

  /// Передать сессию. Повторная отправка тех же строк безопасна (ключи повтора).
  Future<QsSendResult> send(QsPayload payload);

  /// 2026-12-19: открытые (status = draft) акты на сервере, новые сверху; для выбора «Новый акт» / «Добавить в открытый черновик». Нет связи — пусто.
  Future<List<QsServerDraft>> openDrafts();

  /// 2026-12-19: номер акта на сервере, куда уже ушли строки этой сессии; null — акт ещё не заведён (или уже проведён).
  Future<String?> serverSessionOf(String sessionId);

  /// 2026-12-19: провести акт (apply). Сервер трогает только товары из строк акта.
  Future<QsApplyResult> apply(String serverSession, {String? sessionId});

  /// 2026-12-19 (аудит 19.12, п. 3): ключи строк, которые уже у сервера или могли дойти до него (пачка «в пути» после обрыва). Такие строки с телефона
  /// не удаляются: иначе сервер и телефон разойдутся, а вторая отправка прибавила бы остаток повторно.
  Future<Set<String>> sentLineKeys(String sessionId);
}

/// Заглушка: ничего не отправляет.
class NoopQuickStartSender implements QuickStartSender {
  const NoopQuickStartSender();

  @override
  bool get available => false;

  @override
  Future<QsSendResult> send(QsPayload payload) async => QsSendResult.notConnected;

  @override
  Future<List<QsServerDraft>> openDrafts() async => const [];

  @override
  Future<String?> serverSessionOf(String sessionId) async => null;

  @override
  Future<QsApplyResult> apply(String serverSession, {String? sessionId}) async => const QsApplyResult(false);

  @override
  Future<Set<String>> sentLineKeys(String sessionId) async => const {};
}

/// Что уже принял сервер по этой сессии (хранится на телефоне в настройках, схема базы не меняется): номер акта, товары, созданные из черновиков,
/// и ключи строк, которые уже ушли. По нему повторная отправка досылает только недостающее.
class QsProgress {
  final String? serverSession;
  final int generation;
  final Map<String, String> draftProducts;
  final Set<String> sentLines;

  /// 2026-12-19 (аудит 19.12, п. 1): запрос, который ушёл, а ответ мог потеряться. Пишется на телефон ДО запроса; при повторе сначала уходит ровно он
  /// (то же тело и тот же ключ), и только потом новые строки. Иначе новая пачка с другим составом получила бы другой ключ, а сервер уже принял старые
  /// строки — и прибавил бы их второй раз.
  final QsFlight? flight; // пачка строк в lines/
  final QsCreate? create; // создание акта с первой позицией
  const QsProgress({this.serverSession, this.generation = 0, this.draftProducts = const {}, this.sentLines = const {}, this.flight, this.create});

  /// [clearSession] стирает и номер акта, и «в пути» (они относятся к тому акту). [clearFlight] / [clearCreate] — снять после ответа сервера.
  QsProgress copy({
    String? serverSession,
    bool clearSession = false,
    int? generation,
    Map<String, String>? draftProducts,
    Set<String>? sentLines,
    QsFlight? flight,
    bool clearFlight = false,
    QsCreate? create,
    bool clearCreate = false,
  }) => QsProgress(
    serverSession: clearSession ? null : (serverSession ?? this.serverSession),
    generation: generation ?? this.generation,
    draftProducts: draftProducts ?? this.draftProducts,
    sentLines: sentLines ?? this.sentLines,
    flight: clearSession || clearFlight ? null : (flight ?? this.flight),
    create: clearSession || clearCreate ? null : (create ?? this.create),
  );

  /// Ключи строк, которые у сервера или могли до него дойти (принятые + «в пути»).
  Set<String> get knownLines => {...sentLines, ...?flight?.lineKeys, if (create != null) create!.firstKey};

  Map<String, dynamic> toJson() => {
    's': serverSession,
    'g': generation,
    'd': draftProducts,
    'l': sentLines.toList(),
    if (flight != null) 'f': flight!.toJson(),
    if (create != null) 'c': create!.toJson(),
  };
  static QsProgress fromJson(Object? raw) {
    if (raw is! Map) return const QsProgress();
    return QsProgress(
      serverSession: raw['s'] as String?,
      generation: (raw['g'] as num?)?.toInt() ?? 0,
      draftProducts: {for (final e in ((raw['d'] as Map?) ?? const {}).entries) '${e.key}': '${e.value}'},
      sentLines: {for (final k in (raw['l'] as List? ?? const [])) '$k'},
      flight: QsFlight.fromJson(raw['f']),
      create: QsCreate.fromJson(raw['c']),
    );
  }
}

/// 2026-12-19: пачка строк «в пути» — номер акта, ключ повтора, ключи строк и готовое тело запроса.
class QsFlight {
  final String session;
  final String key;
  final List<String> lineKeys;
  final List<Map<String, dynamic>> items;
  const QsFlight({required this.session, required this.key, required this.lineKeys, required this.items});

  Map<String, dynamic> toJson() => {'s': session, 'k': key, 'l': lineKeys, 'i': items};
  static QsFlight? fromJson(Object? raw) {
    if (raw is! Map || raw['k'] == null || raw['s'] == null) return null;
    return QsFlight(
      session: '${raw['s']}',
      key: '${raw['k']}',
      lineKeys: [for (final k in (raw['l'] as List? ?? const [])) '$k'],
      items: [for (final i in (raw['i'] as List? ?? const [])) if (i is Map) i.cast<String, dynamic>()],
    );
  }
}

/// 2026-12-19: создание акта «в пути» — ключ повтора, ключ первой строки и готовое тело (с первой позицией).
class QsCreate {
  final String key;
  final String firstKey;
  final Map<String, dynamic> body;
  const QsCreate({required this.key, required this.firstKey, required this.body});

  Map<String, dynamic> toJson() => {'k': key, 'f': firstKey, 'b': body};
  static QsCreate? fromJson(Object? raw) {
    if (raw is! Map || raw['k'] == null || raw['b'] is! Map) return null;
    return QsCreate(key: '${raw['k']}', firstKey: '${raw['f'] ?? ''}', body: (raw['b'] as Map).cast<String, dynamic>());
  }
}

/// Настоящая отправка. Порядок: акт-черновик с первой позицией (`inventory/sessions/`) → товары из черновиков (`needs_review`) → остальные строки пачками.
/// Каждый шаг сохраняется сразу: обрыв на середине не теряет и не удваивает уже принятое. Проведение (apply) — отдельным действием [apply] (2026-12-19).
class ApiQuickStartSender implements QuickStartSender {
  final ApiClient api;
  final AppDatabase db;
  ApiQuickStartSender(this.api, this.db);

  /// Предел сервера: строк за один запрос.
  static const batchSize = 500;
  static const _uuid = Uuid();
  static const _progressPrefix = 'qs.v1.sent.';

  Future<QsSendResult>? _inflight;

  @override
  bool get available => true;

  static String progressKey(String sessionId) => '$_progressPrefix$sessionId';

  /// Детерминированный ключ повтора: те же входные данные — тот же ключ (повтор после обрыва не удвоит строки).
  static String keyFor(String name) => _uuid.v5(Namespace.url.value, name);

  /// Ключ пачки — от ключей её строк: тот же набор строк уходит тем же ключом.
  static String batchKey(String sessionId, Iterable<String> lineKeys) => keyFor('qs-lines:$sessionId:${lineKeys.join(',')}');

  Future<QsProgress> loadProgress(String sessionId) async {
    final raw = await db.getSetting(progressKey(sessionId));
    if (raw == null || raw.isEmpty) return const QsProgress();
    try {
      return QsProgress.fromJson(jsonDecode(raw));
    } catch (e) {
      Audit.logThrottled('qs.progress', 'быстрый старт: прогресс отправки не прочитан: $e');
      return const QsProgress();
    }
  }

  Future<void> _save(String sessionId, QsProgress p) => db.setSetting(progressKey(sessionId), jsonEncode(p.toJson()));

  /// Две одновременные отправки не идут: вторая получает ответ первой.
  @override
  Future<QsSendResult> send(QsPayload payload) {
    final running = _inflight;
    if (running != null) return running;
    final f = _run(payload).whenComplete(() => _inflight = null);
    _inflight = f;
    return f;
  }

  static String _qty(double v) {
    final two = v.toStringAsFixed(2);
    return double.parse(two) == v ? two : v.toStringAsFixed(3);
  }

  /// Позиция акта: одинаковая для создания акта и для lines/.
  Map<String, Object?> _item(QsPayload p, QsLine l, String product) => {
    'product_id': product,
    'quantity_fact': _qty(l.qty),
    if (p.session.zone(l.zoneId) != null) 'zone': p.session.zone(l.zoneId)!.name,
    'counted_at': l.at.toUtc().toIso8601String(),
  };

  /// Текст без контекста (отправка идёт и в фоне): язык — по ApiText.l, иначе русский. Порядок как у `t5`: ru, ky, uz, en, tr.
  static String _t5(String ru, String ky, String uz, String en, String tr) => switch (ApiText.l?.localeName) {
    'ky' => ky,
    'uz' => uz,
    'en' => en,
    'tr' => tr,
    _ => ru,
  };

  /// 2026-12-19 (аудит 19.12, п. 1): после этой ошибки неизвестно, записал ли сервер запрос (обрыв, 5xx, «позже»). Запрос «в пути» остаётся на телефоне и
  /// уйдёт повтором как есть (то же тело, тот же ключ). Остальные 4xx — явный отказ, сервер ничего не записал: «в пути» снимается, строки уйдут заново.
  static bool _outcomeUnknown(ApiException e) => e.status == null || e.status! >= 500 || const {408, 423, 425, 429}.contains(e.status);

  /// Отправить пачку «в пути» ровно как сохранено (тело и ключ). Успех — строки в «принятых», «в пути» снято. Ошибка: акт уже проведён (409 inventory_not_draft) —
  /// сбрасывает номер акта (следующая отправка заведёт новый); явный отказ — снимает «в пути»; обрыв — оставляет.
  Future<QsProgress> _postFlight(String sid, QsProgress prog, QsFlight f) async {
    try {
      await api.post(
        'api/main/inventory/sessions/${f.session}/lines/',
        body: {'items': f.items},
        headers: {'Idempotency-Key': f.key},
        timeout: const Duration(seconds: 60),
      );
    } on ApiException catch (e) {
      // 409 inventory_not_draft: акт уже проведён или закрыт — к нему строки больше не принимаются; следующая отправка заведёт новый акт
      if (e.status == 409 && e.code == 'inventory_not_draft') {
        await _save(sid, prog.copy(clearSession: true, generation: prog.generation + 1));
      } else if (!_outcomeUnknown(e)) {
        await _save(sid, prog.copy(clearFlight: true));
      }
      rethrow;
    }
    final next = prog.copy(sentLines: {...prog.sentLines, ...f.lineKeys}, clearFlight: true);
    await _save(sid, next);
    return next;
  }

  Future<QsSendResult> _run(QsPayload p) async {
    final sid = p.session.id;
    var prog = await loadProgress(sid);
    var sentLines = 0;
    var sentDrafts = 0;
    try {
      // 0. 2026-12-19 (аудит 19.12, п. 1): пачка, ушедшая в прошлый раз без подтверждённого ответа, досылается ПЕРВОЙ и в точности как была (тело и ключ):
      // сервер узнает ключ и не прибавит строки второй раз, даже если кассир с тех пор досканировал товар и состав новой пачки другой.
      final inFlight = prog.flight;
      if (inFlight != null) {
        prog = await _postFlight(sid, prog, inFlight);
        sentLines += inFlight.lineKeys.length;
      }

      // строки, которых сервер ещё не принял; порядок фиксирован, чтобы пачки и их ключи при повторе совпали
      final pending = [for (final l in p.lines) if (!prog.sentLines.contains(l.key)) l]
        ..sort((a, b) {
          final c = a.at.compareTo(b.at);
          return c != 0 ? c : a.key.compareTo(b.key);
        });
      if (pending.isEmpty && prog.create == null) return QsSendResult(QsSendStatus.sent, null, sentLines, 0);

      // 1. акт-черновик. 2026-12-19 (ответ сервера 19.12): сервер не принимает акт с пустым items (400 «Укажите хотя бы одну позицию»), поэтому
      // акт заводится сразу с ПЕРВОЙ позицией, а остальные идут через lines/. Ключ от сессии и «поколения» (если акт уже проведён — следующая отправка
      // заведёт новый). Первая позиция в прогресс попадает вместе с номером акта и через lines/ второй раз не уходит (сервер складывает по товару).
      // 2026-12-19 (аудит 19.12, п. 1): тело создания (с первой позицией) пишется на телефон вместе с ключом ДО запроса ([QsProgress.create]); обрыв —
      // повтор шлёт сохранённое тело, а не пересобранное (первую строку могли убрать, и тот же ключ ушёл бы с другим телом).
      if (prog.serverSession == null) {
        final target = p.targetSession;
        if (prog.create == null && target != null && target.isNotEmpty) {
          // выбран открытый черновик другого телефона: акт заводить не нужно, все строки идут в него
          prog = prog.copy(serverSession: target);
          await _save(sid, prog);
        } else {
          var cr = prog.create;
          if (cr == null) {
            QsLine? first;
            for (final l in pending) {
              final known = (l.productId ?? '').isNotEmpty || prog.draftProducts.containsKey(l.draftId) || p.drafts.any((d) => d.id == l.draftId);
              if (known) {
                first = l;
                break;
              }
            }
            if (first == null) return QsSendResult(QsSendStatus.sent, null, sentLines, 0); // ни одна строка не привязана к товару — акт не заводим
            if ((first.productId ?? '').isEmpty && !prog.draftProducts.containsKey(first.draftId)) {
              final d = p.drafts.firstWhere((x) => x.id == first!.draftId);
              final id = await _createDraft(d);
              prog = prog.copy(draftProducts: {...prog.draftProducts, d.id: id});
              await _save(sid, prog);
              sentDrafts++;
            }
            final note = 'Быстрый старт · ${p.session.openedBy.isEmpty ? '' : '${p.session.openedBy} · '}${p.session.openedAt.toIso8601String().substring(0, 10)}';
            cr = QsCreate(
              key: keyFor('qs-session:$sid:${prog.generation}'),
              firstKey: first.key,
              body: {
                'note': note,
                'items': [_item(p, first, (first.productId ?? '').isNotEmpty ? first.productId! : prog.draftProducts[first.draftId]!)],
              },
            );
            prog = prog.copy(create: cr);
            await _save(sid, prog);
          }
          final Object? resp;
          try {
            resp = await api.post('api/main/inventory/sessions/', body: cr.body, headers: {'Idempotency-Key': cr.key});
          } on ApiException catch (e) {
            if (!_outcomeUnknown(e)) await _save(sid, prog.copy(clearCreate: true)); // явный отказ: акт не заведён — в следующий раз соберём заново
            rethrow;
          }
          final id = resp is Map ? resp['id']?.toString() : null;
          if (id == null || id.isEmpty) {
            throw ApiException(
              _t5(
                'Сервер не вернул номер акта ревизии.',
                'Сервер ревизия актынын номерин кайтарган жок.',
                'Server taftish aktining raqamini qaytarmadi.',
                'The server did not return the stocktake act number.',
                'Sunucu sayım belgesi numarasını döndürmedi.',
              ),
              status: 502,
            );
          }
          prog = prog.copy(serverSession: id, sentLines: {...prog.sentLines, cr.firstKey}, clearCreate: true);
          await _save(sid, prog);
          sentLines++;
        }
      }
      final rest = [for (final l in pending) if (!prog.sentLines.contains(l.key)) l];

      // 2. новые товары: только те черновики, на которые есть неотправленные строки
      final needDrafts = {for (final l in rest) ?l.draftId};
      for (final d in p.drafts) {
        if (!needDrafts.contains(d.id) || prog.draftProducts.containsKey(d.id)) continue;
        final id = await _createDraft(d);
        prog = prog.copy(draftProducts: {...prog.draftProducts, d.id: id});
        await _save(sid, prog);
        sentDrafts++;
      }

      // 3. строки пачками до 500; повтор пачки тем же ключом сервер узнаёт (replayed: true) и второй раз не суммирует.
      // 2026-12-19 (аудит 19.12, п. 1): пачка (строки, тело, ключ) пишется на телефон ДО запроса — см. [_postFlight] и шаг 0.
      for (var i = 0; i < rest.length; i += batchSize) {
        final chunk = rest.sublist(i, i + batchSize > rest.length ? rest.length : i + batchSize);
        final items = <Map<String, dynamic>>[];
        final sent = <String>[];
        for (final l in chunk) {
          final product = l.productId ?? prog.draftProducts[l.draftId];
          if (product == null || product.isEmpty) continue; // черновик не создан (удалён из сессии) — строку пропускаем
          items.add(_item(p, l, product));
          sent.add(l.key);
        }
        if (items.isEmpty) continue;
        final fl = QsFlight(session: prog.serverSession!, key: batchKey(sid, sent), lineKeys: sent, items: items);
        prog = prog.copy(flight: fl);
        await _save(sid, prog);
        prog = await _postFlight(sid, prog, fl);
        sentLines += sent.length;
      }
      return QsSendResult(QsSendStatus.sent, null, sentLines, sentDrafts);
    } on ApiException catch (e) {
      Audit.logThrottled('qs.send', 'быстрый старт: отправка прервана (${e.status}): ${e.message}');
      return QsSendResult(e.status == null ? QsSendStatus.notConnected : QsSendStatus.failed, e.message, sentLines, sentDrafts);
    } catch (e) {
      Audit.logThrottled('qs.send2', 'быстрый старт: отправка прервана: $e');
      return QsSendResult(QsSendStatus.failed, null, sentLines, sentDrafts);
    }
  }

  /// Новый товар «на проверку»: название, штрихкод, единица, категория; цены нет (её поставит владелец). Ключ повтора — от id черновика.
  /// Штрихкод уже есть у сервера (другой телефон завёл раньше) — берём тот товар.
  Future<String> _createDraft(QsDraft d) async {
    final kg = d.unit == 'кг';
    final body = <String, Object?>{
      'name': d.name.trim(),
      'unit': d.unit.isEmpty ? 'шт' : d.unit,
      'is_weight': kg,
      'quantity': 0,
      'kind': 'product',
      'needs_review': true,
      if (d.barcode.isNotEmpty) 'barcode': d.barcode,
      if (d.category.trim().isNotEmpty) 'category_name': d.category.trim(),
    };
    try {
      final r = await api.post('api/main/products/create-manual/', body: body, headers: {'Idempotency-Key': keyFor('qs-draft:${d.id}')});
      final m = r is Map ? r.cast<String, dynamic>() : <String, dynamic>{};
      final id = str(m, 'id') ?? (m['product'] is Map ? (m['product'] as Map)['id']?.toString() : null);
      if (id != null && id.isNotEmpty) return id;
      throw ApiException(
        // 2026-12-19 (аудит 19.12, п. 9): текст доходит до всплывающего сообщения — на 5 языках
        _t5(
          'Сервер не вернул номер товара.',
          'Сервер товардын номерин кайтарган жок.',
          'Server tovar raqamini qaytarmadi.',
          'The server did not return the product number.',
          'Sunucu ürün numarasını döndürmedi.',
        ),
        status: 502,
      );
    } on ApiException catch (e) {
      if ((e.status == 400 || e.status == 409) && d.barcode.isNotEmpty) {
        final found = await _findByBarcode(d.barcode);
        if (found != null) return found;
      }
      rethrow;
    }
  }

  /// 2026-12-19 (ответ сервера 19.12): точный поиск `GET products/barcode/<код>/` — видит и дополнительные штрихкоды; 404 — товара нет.
  Future<String?> _findByBarcode(String code) async {
    try {
      final data = await api.get('api/main/products/barcode/${Uri.encodeComponent(code)}/');
      if (data is Map) return str(data.cast<String, dynamic>(), 'id');
    } on ApiException {
      // 404 (нет такого) или сбой — не нашли, исходная ошибка пойдёт наверх
    }
    return null;
  }

  @override
  Future<List<QsServerDraft>> openDrafts() async {
    try {
      final data = await api.get('api/main/inventory/sessions/');
      final out = <QsServerDraft>[];
      for (final m in asList(data)) {
        if ((str(m, 'status') ?? '').toLowerCase() != 'draft') continue;
        final id = str(m, 'id');
        if (id == null || id.isEmpty) continue;
        final raw = str(m, 'created_at') ?? str(m, 'date') ?? '';
        // 2026-12-19 (аудит 19.12): число строк — из того поля, что сервер положил (если положил), для выбора из нескольких черновиков
        int? n;
        for (final k in const ['lines_count', 'items_count', 'positions_count']) {
          final v = m[k];
          if (v is num) {
            n = v.toInt();
            break;
          }
        }
        out.add(QsServerDraft(id: id, number: str(m, 'number') ?? id, date: raw.length >= 10 ? raw.substring(0, 10) : raw, lines: n));
      }
      return out;
    } on ApiException {
      return const [];
    }
  }

  @override
  Future<String?> serverSessionOf(String sessionId) async => (await loadProgress(sessionId)).serverSession;

  @override
  Future<Set<String>> sentLineKeys(String sessionId) async => (await loadProgress(sessionId)).knownLines;

  /// 2026-12-19: проведение акта (как у обычной ревизии: `apply/`, allow_negative: false). Ответ мог потеряться — смотрим статус акта.
  /// Проведённый акт закрыт: прогресс сбрасывает номер акта, следующая отправка заведёт новый (уже ушедшие строки повторно не шлются).
  @override
  Future<QsApplyResult> apply(String serverSession, {String? sessionId}) async {
    // 2026-12-19 (аудит 19.12, п. 1): пачка «в пути» без подтверждённого ответа — сначала дослать её (отправка), иначе после проведения она ушла бы в НОВЫЙ акт повторно
    if (sessionId != null && (await loadProgress(sessionId)).flight != null) {
      return QsApplyResult(
        false,
        _t5(
          'Часть строк ещё не подтверждена сервером. Нажмите «Отправить» и повторите проведение.',
          'Айрым саптарды сервер дагы тастыктай элек. «Жөнөтүү» баскычын басып, кайра өткөрүңүз.',
          'Ba\'zi qatorlar serverda hali tasdiqlanmagan. «Yuborish»ni bosing va qayta o\'tkazing.',
          'Some lines are not yet confirmed by the server. Press "Send" and post the act again.',
          'Bazı satırlar sunucuda henüz onaylanmadı. «Gönder»e basıp belgeyi tekrar işleyin.',
        ),
      );
    }
    try {
      await api.post('api/main/inventory/sessions/$serverSession/apply/', body: {'allow_negative': false}, timeout: const Duration(seconds: 60));
    } on ApiException catch (e) {
      if (!await _isApplied(serverSession)) return QsApplyResult(false, e.message);
    }
    if (sessionId != null) {
      final prog = await loadProgress(sessionId);
      if (prog.serverSession == serverSession) await _save(sessionId, prog.copy(clearSession: true, generation: prog.generation + 1));
    }
    return const QsApplyResult(true);
  }

  Future<bool> _isApplied(String id) async {
    try {
      final s = await api.get('api/main/inventory/sessions/$id/');
      if (s is! Map) return false;
      final st = '${s['status'] ?? ''}'.toLowerCase();
      return s['is_applied'] == true || s['applied_at'] != null || const {'applied', 'done', 'completed', 'closed', 'posted'}.contains(st);
    } catch (e) {
      Audit.logThrottled('qs.applied', 'быстрый старт: статус акта $id не прочитан: $e');
      return false;
    }
  }
}
