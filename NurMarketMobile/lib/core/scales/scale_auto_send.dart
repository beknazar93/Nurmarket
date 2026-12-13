import 'plu_planner.dart';
import 'scale_log.dart';
import 'scale_sender.dart';
import 'scale_store.dart';

// 2026-12-13 (весы всех марок кассы ПК, «автоотправка при изменении цен»): перенос правил ScaleAutoSend.cs кассы ПК (отпечаток товара, склейка изменений, повтор, кому можно
// включать, координатор) на телефон. Отличия от кассы ПК — из-за телефона и ради безопасности:
//  • работает ТОЛЬКО пока приложение открыто (на переднем плане), у владельца и администратора; в фоне и при закрытом приложении ничего не отправляется;
//  • по умолчанию ВЫКЛЮЧЕНА у каждых весов; включает человек в настройках этих весов;
//  • отправляет ТОЛЬКО карточки товаров (тот же ScaleSender, что кнопка «Отправить»): никакого стирания ячеек, клавиш и системных параметров;
//  • повторяет только то, что весы НЕ подтвердили; «Принят» — по ответу весов; пароль весов не подошёл — автоотправка у этих весов выключается (весы считают неудачные попытки);
//  • CAS не включается никогда, Масса-К — только после «проверено на весах» (как в кассе ПК).

/// Остановка автоотправки на время ручной работы с весами (экран отправки открыт или идёт отправка): не мешаем человеку, как окно «Весы» кассы ПК.
class ScaleSendLock {
  ScaleSendLock._();
  static int _holders = 0;
  static bool get busy => _holders > 0;
  static void acquire() => _holders++;
  static void release() {
    if (_holders > 0) _holders--;
  }
}

class ScaleAutoSendSignature {
  ScaleAutoSendSignature._();

  /// Что именно на весах зависит от товара — «изменился ли товар с прошлой отправки» (название, цена в единицах весов, весовой/штучный, PLU). Остаток и закупочная цена
  /// в отпечаток не входят: на весах их нет. Это тот же отпечаток, что хранится в «что на весах» ([ScaleSentPlu.sig]).
  static String of(ScaleProduct p, int plu, int priceDecimals) => ScalePluPlanner.signature(p, plu, priceDecimals);

  /// Какие товары надо отправить: новые (на весах не были) и с другим отпечатком; id в порядке списка. [decimalsList] — какие знаки цены считать «теми же»
  /// (у Штрих-ПРИНТ знаки читаются с весов: 2 или 0 — совпадение с любым из них не считается изменением).
  static List<ScaleProduct> changed(Iterable<ScaleProduct> candidates, Map<String, ScaleSentPlu> sent, List<int> decimalsList) {
    final result = <ScaleProduct>[];
    for (final p in candidates) {
      final plu = p.plu;
      if (plu == null || plu < 1) continue;
      final was = sent[p.id];
      if (was == null || !decimalsList.any((d) => was.sig == of(p, plu, d))) result.add(p);
    }
    return result;
  }
}

/// Склейка изменений и повтор: «что-то изменилось» помечает очередь грязной; отправка — когда с последнего изменения прошло [quiet] (по умолчанию 90 с), но не позже
/// [maxWait] с первого (3 мин). После неудачи (весы выключены, нет связи) — следующая попытка через 2, 5, 15, 30 минут (потолок), без окон-ошибок.
class ScaleAutoSendQueue {
  final Duration quiet;
  final Duration maxWait;
  ScaleAutoSendQueue({this.quiet = const Duration(seconds: 90), this.maxWait = const Duration(minutes: 3)});

  /// Что именно ждёт отправки (ключ «id=отпечаток»): тот же набор повторно тишину не сдвигает.
  String? notedKey;

  /// Набор изменений, который уже отправляли (остались только товары с ошибками — нет PLU, цена 0): тот же набор снова не ставится в очередь.
  String? doneKey;
  static const backoff = [Duration(minutes: 2), Duration(minutes: 5), Duration(minutes: 15), Duration(minutes: 30)];

  DateTime? _first, _last, _retryAt;
  int _failures = 0;

  bool get dirty => _first != null;
  int get failures => _failures;
  DateTime? get retryAt => _retryAt;

  void note(DateTime now) {
    _first ??= now;
    _last = now;
  }

  bool isDue(DateTime now) {
    final first = _first, last = _last;
    if (first == null || last == null) return false;
    if (_retryAt != null && now.isBefore(_retryAt!)) return false;
    return now.difference(last) >= quiet || now.difference(first) >= maxWait;
  }

  void succeeded() {
    _first = _last = _retryAt = null;
    _failures = 0;
    notedKey = null;
  }

  /// Отправка не удалась: очередь остаётся грязной, следующая попытка позже.
  void failed(DateTime now) {
    _failures++;
    _retryAt = now.add(backoff[(_failures - 1).clamp(0, backoff.length - 1)]);
  }
}

class ScaleAutoSendPolicy {
  ScaleAutoSendPolicy._();

  /// Можно ли включать выключатель у этих весов (как ScaleAutoSendPolicy кассы ПК).
  static bool supported(ScaleProfile p) => p.autoSendSupported;

  /// Работает ли автоотправка у этих весов: включена, марка поддерживает, весы «подготовлены» (что-то уже отправлено — номера PLU закреплены), модель отправляется по сети.
  static bool shouldRun(ScaleProfile p) => p.autoSend && p.autoSendSupported && p.networkModel && p.hasAddress && p.sent.isNotEmpty;
}

class ScaleAutoSendOutcome {
  final bool ok;
  final int sent;
  final String error;
  final bool retry;
  const ScaleAutoSendOutcome(this.ok, this.sent, this.error, this.retry);
}

/// Координатор: раз в тик решает, пора ли, считает изменённые товары и отправляет их. Всё внешнее (профили, каталог, права, часы, сеть) — делегатами: тесты без сети и без Flutter.
class ScaleAutoSendService {
  final DateTime Function() now;

  /// Можно ли сейчас работать вообще: приложение на переднем плане, вход выполнен, владелец/администратор, весы открыты тарифом.
  final bool Function() allowed;

  /// Профили этого аккаунта по порядку списка и, по нему, можно ли отправлять на эти весы (на «Старте» без модуля — только на первые).
  final Future<List<ScaleProfile>> Function() loadProfiles;
  final bool Function(int indexInList) canSendTo;
  final Future<List<ScaleProduct>> Function() loadProducts;

  /// Отправка одним профилем (ScaleSender.send) и сохранение итога.
  final Future<ScaleAutoSendOutcome> Function(ScaleProfile profile, List<ScaleProduct> products) send;

  /// Записать итог последней автоотправки в профиль (время, число, текст ошибки) и, при необходимости, выключить её.
  final Future<void> Function(String profileId, ScaleAutoSendOutcome outcome, {required bool turnOff}) record;

  ScaleAutoSendService({required this.now, required this.allowed, required this.loadProfiles, required this.canSendTo, required this.loadProducts, required this.send, required this.record});

  final Map<String, ScaleAutoSendQueue> _queues = {};
  bool _running = false;

  ScaleAutoSendQueue queueOf(String id) => _queues.putIfAbsent(id, () => ScaleAutoSendQueue());

  static List<int> _decimalsFor(ScaleProfile p) => switch (p.brand) {
    ScaleBrand.shtrikh => const [2, 0],
    ScaleBrand.massak => const [2],
    _ => [p.pricePoint],
  };

  /// Кандидаты автоотправки: весовые товары с PLU и ценой (штучные и товары с ошибками данных не трогаем — как их отсеивает проверка перед отправкой); у Масса-К штучные и так не уходят.
  static List<ScaleProduct> _candidates(List<ScaleProduct> all) => [for (final p in all) if (p.weighed && (p.plu ?? 0) > 0 && p.price > 0) p];

  /// Ключ набора «товары, отличающиеся от записанного на весах»; null — отличий нет.
  String? _changeKey(List<ScaleProduct> changed, ScaleProfile p) {
    if (changed.isEmpty) return null;
    final parts = [for (final c in changed) '${c.id}=${ScaleAutoSendSignature.of(c, c.plu!, _decimalsFor(p).first)}']..sort();
    return parts.join('\n');
  }

  /// Раз в ~20 секунд. Возвращает число запущенных отправок (для тестов).
  Future<int> tick() async {
    if (_running || !allowed() || ScaleSendLock.busy) return 0;
    _running = true;
    try {
      final profiles = await loadProfiles();
      if (profiles.isEmpty || !profiles.any(ScaleAutoSendPolicy.shouldRun)) return 0;
      final candidates = _candidates(await loadProducts());
      var started = 0;
      for (var i = 0; i < profiles.length; i++) {
        final p = profiles[i];
        if (!ScaleAutoSendPolicy.shouldRun(p) || !canSendTo(i)) continue;
        final t = now();
        final queue = queueOf(p.id);
        final changed = ScaleAutoSendSignature.changed(candidates, p.sent, _decimalsFor(p));
        final key = _changeKey(changed, p);
        if (key != null && key != queue.doneKey && !(queue.dirty && key == queue.notedKey)) {
          queue.notedKey = key;
          queue.note(t);
        }
        if (!queue.isDue(t)) continue;
        if (changed.isEmpty) {
          queue.succeeded(); // менялось не то, что есть на весах (остаток, закупочная цена)
          queue.doneKey = null;
          continue;
        }
        started++;
        ScaleExchangeLog.add(p.ip, p.port, '--', 'автоотправка: изменено товаров ${changed.length}, отправляю');
        ScaleAutoSendOutcome result;
        try {
          result = await send(p, changed);
        } catch (e) {
          result = ScaleAutoSendOutcome(false, 0, '$e', true);
        }
        final passwordStop = result.error == 'password';
        await record(p.id, result, turnOff: passwordStop);
        if (result.ok || !result.retry) {
          queue.succeeded();
          // что осталось отличающимся после отправки (товары с ошибками данных) — тем же набором очередь больше не ставим
          queue.doneKey = key;
        } else {
          queue.failed(now());
        }
      }
      return started;
    } finally {
      _running = false;
    }
  }
}

/// Итог ScaleSendReport для автоотправки: «Ок» — весы не остановили отправку; повторять стоит только при проблемах связи (не при ошибках данных и не при неверном пароле).
ScaleAutoSendOutcome autoSendOutcomeOf(ScaleSendReport r) {
  final stop = r.stopReason;
  if (stop == ScaleItemReason.password) return ScaleAutoSendOutcome(false, r.okCount, 'password', false);
  const retryable = {ScaleItemReason.connectFailed, ScaleItemReason.noReply, ScaleItemReason.connectionLost, ScaleItemReason.sendFailed, ScaleItemReason.busy, ScaleItemReason.rejected};
  if (stop != ScaleItemReason.none && stop != ScaleItemReason.cancelled) return ScaleAutoSendOutcome(false, r.okCount, stop.name, retryable.contains(stop));
  return ScaleAutoSendOutcome(true, r.okCount, '', false);
}
