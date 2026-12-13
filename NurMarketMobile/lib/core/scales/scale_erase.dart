import 'dahua_tm.dart';
import 'plu_planner.dart';
import 'scale_log.dart';
import 'scale_store.dart';
import 'shtrikh_print.dart';

// 2026-12-13 (весы всех марок кассы ПК): действия, которые ИЗМЕНЯЮТ или СТИРАЮТ то, что уже есть на весах, — отдельно от обычной отправки (ScaleSender их не вызывает никогда):
//  • «Стереть старые ячейки» — Rongta (пустая карточка «!0V», как RongtaSlotEraser кассы ПК) и Штрих-ПРИНТ (54h «Очистить ПЛУ», как ClearOldShtrikhSlotsAsync кассы ПК);
//  • «Записать клавиши» — Штрих-ПРИНТ (B1h «Выбрать товар по номеру ПЛУ», как кнопки весов в окне «Весы» кассы ПК).
// Экран вызывает их ТОЛЬКО после отдельного подтверждения человека со СПИСКОМ того, что будет стёрто или перезаписано. «Все ячейки 1…4000», очистка базы весов (18h),
// сброс файлов (Масса-К RESET_FILES) и любые другие команды стирания на телефоне не предусмотрены вовсе — как и «стирание всего» не отправляется без отдельного окна в кассе ПК.

/// Почему список номеров не разобрался.
enum ScaleSlotListProblem { none, empty, badToken, outOfRange }

class ScaleErasePlan {
  /// Что будет стёрто — по возрастанию, без повторов.
  final List<int> slots;

  /// Что пропущено как защищённое (в этой ячейке сейчас лежит товар каталога) — не трогаем никогда.
  final List<int> skippedProtected;
  const ScaleErasePlan(this.slots, this.skippedProtected);
}

class ScaleEraseResult {
  /// Подтверждены весами (ответ получен).
  final List<int> erased;

  /// На какой ячейке остановились (0 — нет) и почему.
  final int failedSlot;
  final String error;
  const ScaleEraseResult(this.erased, {this.failedSlot = 0, this.error = ''});
  bool get ok => error.isEmpty;
}

class ScaleHotkeyEntry {
  final int key;
  final int plu;
  final String productId;
  final String name;
  const ScaleHotkeyEntry(this.key, this.plu, this.productId, this.name);
}

class ScaleHotkeyResult {
  final List<int> written;
  final int failedKey;
  final String error;
  const ScaleHotkeyResult(this.written, {this.failedKey = 0, this.error = ''});
  bool get ok => error.isEmpty;
}

/// Код функции клавиши «Выбрать товар по номеру ПЛУ» (Приложение 7 протокола; байты сверены с драйвером Штрих-М, как в кассе ПК).
const hotkeyFunctionPlu = 1;

class ScaleErase {
  const ScaleErase({this.tmFactory, this.shtrikhFactory});

  /// Для тестов и стенда: как создать сервисы (по умолчанию — из профиля).
  final DahuaTmScaleService? Function(ScaleProfile profile)? tmFactory;
  final ShtrikhPrintService? Function(ScaleProfile profile)? shtrikhFactory;

  /// Ячейки Rongta — 1…4000 (как DahuaTmProtocol.maxPluNumber).
  static const rongtaMaxSlot = DahuaTmProtocol.maxPluNumber;

  /// Эти марки умеют «стереть ячейку» (в кассе ПК: Rongta — пустой карточкой, Штрих-ПРИНТ — командой 54h).
  static bool canErase(ScaleBrand b) => b == ScaleBrand.rongta || b == ScaleBrand.shtrikh;

  /// Разбор «5, 10-20; 33»: номера и диапазоны через запятую, точку с запятой или пробел (тире — любое). Перевёрнутый диапазон («20-10») понимается как 10-20.
  static ScaleSlotListProblem parseSlots(String? text, List<int> out, {int max = rongtaMaxSlot}) {
    out.clear();
    final tokens = (text ?? '').split(RegExp(r'[,; \t\r\n]+')).where((t) => t.isNotEmpty).toList();
    if (tokens.isEmpty) return ScaleSlotListProblem.empty;
    final set = <int>{};
    int? num(String t) => RegExp(r'^\d+$').hasMatch(t) ? int.tryParse(t) : null;
    for (final raw in tokens) {
      final token = raw.replaceAll('–', '-').replaceAll('—', '-').replaceAll('‑', '-');
      final dash = token.indexOf('-');
      if (dash < 0) {
        final one = num(token);
        if (one == null) return ScaleSlotListProblem.badToken;
        if (one < 1 || one > max) return ScaleSlotListProblem.outOfRange;
        set.add(one);
        continue;
      }
      if (dash == 0 || dash == token.length - 1 || token.indexOf('-', dash + 1) >= 0) return ScaleSlotListProblem.badToken;
      var from = num(token.substring(0, dash));
      var to = num(token.substring(dash + 1));
      if (from == null || to == null) return ScaleSlotListProblem.badToken;
      if (from > to) {
        final t = from;
        from = to;
        to = t;
      }
      if (from < 1 || to > max) return ScaleSlotListProblem.outOfRange;
      for (var n = from; n <= to; n++) {
        set.add(n);
      }
    }
    out.addAll(set.toList()..sort());
    return ScaleSlotListProblem.none;
  }

  /// Что стереть: запрошенные номера в пределах 1…max без повторов, кроме защищённых (их не трогаем никогда).
  static ScaleErasePlan plan(Iterable<int> requested, Set<int> protectedSlots, {int max = rongtaMaxSlot}) {
    final slots = <int>{};
    final skipped = <int>{};
    for (final s in requested) {
      if (s < 1 || s > max) continue;
      (protectedSlots.contains(s) ? skipped : slots).add(s);
    }
    return ScaleErasePlan(slots.toList()..sort(), skipped.toList()..sort());
  }

  /// Номера сжато: «1–5, 7, 10–12»; не больше [maxItems] групп, дальше «…».
  static String formatSlots(List<int> slots, {int maxItems = 40}) {
    final parts = <String>[];
    var i = 0;
    while (i < slots.length) {
      var j = i;
      while (j + 1 < slots.length && slots[j + 1] == slots[j] + 1) {
        j++;
      }
      parts.add(j > i + 1 ? '${slots[i]}–${slots[j]}' : (j == i + 1 ? '${slots[i]}, ${slots[j]}' : '${slots[i]}'));
      i = j + 1;
    }
    return parts.length <= maxItems ? parts.join(', ') : '${parts.take(maxItems).join(', ')}, …';
  }

  /// После отправки: старые ячейки «переехавших» товаров запоминаются (номер → название, как записано), чтобы предложить стереть их отдельным действием.
  static Map<int, String> rememberStale(Map<int, String> stale, List<ScalePluMove> moves, Map<String, ScaleSentPlu> lastSent) {
    final out = {...stale};
    for (final m in moves) {
      if (m.from < 1) continue;
      out[m.from] = lastSent[m.productId]?.name ?? '';
    }
    return out;
  }

  /// В ячейку записали товар (или её стёрли) — она больше не «старая».
  static Map<int, String> forget(Map<int, String> stale, Iterable<int> slots) {
    final out = {...stale};
    for (final s in slots) {
      out.remove(s);
    }
    return out;
  }

  /// Пустая карточка для ячейки Rongta: ни названия, ни кода, ни цены (как RongtaSlotEraser.BlankRecord кассы ПК).
  static DahuaTmPlu blankRecord(int slot) => DahuaTmPlu(pluNumber: slot, productCode: 0, price: 0, weighMode: DahuaTmWeighMode.weighed, shelfLifeDays: 0, barcodePrefix: 0, name: '');

  /// Строка «!0V» пустой карточки — то, чем ячейка Rongta стирается (имя парами Rongta, как у обычных записей).
  static String blankCommand(int slot, int priceDecimals) => DahuaTmProtocol.buildPluCommand(blankRecord(slot), priceDecimals, codec: DahuaTmNameCodec.rongta);

  /// Rongta: стереть [slots] пустыми карточками. Останавливается на первой неподтверждённой; подтверждённые возвращаются в [ScaleEraseResult.erased].
  Future<ScaleEraseResult> eraseRongta(ScaleProfile profile, List<int> slots, {ScaleCancel? cancel}) async {
    if (profile.brand != ScaleBrand.rongta || slots.isEmpty) return const ScaleEraseResult([]);
    final svc = tmFactory != null ? tmFactory!(profile) : DahuaTmScaleService.tryCreate(profile.ip, port: DahuaTmProtocol.defaultPort, codec: DahuaTmNameCodec.rongta);
    if (svc == null) return const ScaleEraseResult([], error: 'connect');
    ScaleExchangeLog.add(profile.ip, profile.port, '--', 'стирание ячеек Rongta (подтверждено человеком): ${formatSlots(slots, maxItems: 12)}');
    try {
      final r = await svc.uploadPlus([for (final s in slots) blankRecord(s)], profile.pricePoint, cancel: cancel);
      final erased = slots.take(r.confirmed).toList();
      if (r.ok) return ScaleEraseResult(erased);
      return ScaleEraseResult(erased, failedSlot: r.confirmed < slots.length ? slots[r.confirmed] : 0, error: r.error.name);
    } catch (e) {
      ScaleExchangeLog.add(profile.ip, profile.port, 'ERR', '$e');
      return const ScaleEraseResult([], error: 'sendFailed');
    }
  }

  /// Штрих-ПРИНТ: 54h «Очистить ПЛУ» по одной ячейке (товар в ней пропадёт с весов). Останавливается на первом отказе; пароль не подошёл — сразу.
  Future<ScaleEraseResult> eraseShtrikh(ScaleProfile profile, List<int> slots, {ScaleCancel? cancel}) async {
    if (profile.brand != ScaleBrand.shtrikh || slots.isEmpty) return const ScaleEraseResult([]);
    final svc = shtrikhFactory != null ? shtrikhFactory!(profile) : ShtrikhPrintService.tryCreate(profile.ip, port: profile.port, password: profile.password ?? ShtrikhPrintProtocol.defaultPassword);
    if (svc == null) return const ScaleEraseResult([], error: 'connect');
    ScaleExchangeLog.add(profile.ip, profile.port, '--', 'очистка ячеек Штрих-ПРИНТ (подтверждено человеком): ${formatSlots(slots, maxItems: 12)}');
    final erased = <int>[];
    try {
      for (final s in slots) {
        if (cancel?.isCancelled ?? false) return ScaleEraseResult(erased, failedSlot: s, error: 'cancelled');
        try {
          await svc.clearPlu(s, cancel: cancel);
          erased.add(s);
        } on ShtrikhException catch (e) {
          // 156 «ПЛУ не найдено» / 140 «Пустое ПЛУ»: ячейка уже пуста — это не ошибка
          if (e.errorCode == 156 || e.errorCode == 140) {
            erased.add(s);
            continue;
          }
          return ScaleEraseResult(erased, failedSlot: s, error: e.isPassword ? 'password' : (e.errorCode > 0 ? 'code${e.errorCode}' : e.kind));
        }
      }
      return ScaleEraseResult(erased);
    } finally {
      svc.dispose();
    }
  }

  /// План клавиш: товары с назначенной клавишей, которые весы УЖЕ приняли (в «что на весах» есть PLU). Дубли клавиш в [conflicts] — такие не пишем.
  static ({List<ScaleHotkeyEntry> entries, List<int> conflicts}) planHotkeys(ScaleProfile profile, Map<String, String> namesById) {
    final byKey = <int, List<ScaleHotkeyEntry>>{};
    profile.hotkeys.forEach((id, key) {
      final sent = profile.sent[id];
      if (sent == null || sent.plu < 1) return;
      byKey.putIfAbsent(key, () => []).add(ScaleHotkeyEntry(key, sent.plu, id, namesById[id] ?? sent.name));
    });
    final conflicts = [for (final e in byKey.entries) if (e.value.length > 1) e.key]..sort();
    final entries = [for (final e in byKey.entries) if (e.value.length == 1) e.value.first]..sort((a, b) => a.key.compareTo(b.key));
    return (entries: entries, conflicts: conflicts);
  }

  /// Штрих-ПРИНТ: записать клавиши (B1h «Выбрать товар по номеру ПЛУ») — ПЕРЕЗАПИСЫВАЕТ то, что сейчас назначено на клавише. Клавиша выше числа клавиш этих весов не пишется.
  Future<ScaleHotkeyResult> writeHotkeys(ScaleProfile profile, List<ScaleHotkeyEntry> entries, {ScaleCancel? cancel}) async {
    if (profile.brand != ScaleBrand.shtrikh || entries.isEmpty) return const ScaleHotkeyResult([]);
    final svc = shtrikhFactory != null ? shtrikhFactory!(profile) : ShtrikhPrintService.tryCreate(profile.ip, port: profile.port, password: profile.password ?? ShtrikhPrintProtocol.defaultPassword);
    if (svc == null) return const ScaleHotkeyResult([], error: 'connect');
    ScaleExchangeLog.add(profile.ip, profile.port, '--', 'запись клавиш Штрих-ПРИНТ (подтверждено человеком): ${entries.map((e) => '${e.key}→PLU ${e.plu}').join(', ')}');
    final written = <int>[];
    try {
      final status = await svc.getStatus(cancel: cancel);
      final limit = status.hotkeyCount > 0 ? status.hotkeyCount.clamp(1, 255) : 255;
      for (final e in entries) {
        if (cancel?.isCancelled ?? false) return ScaleHotkeyResult(written, failedKey: e.key, error: 'cancelled');
        if (e.key > limit) return ScaleHotkeyResult(written, failedKey: e.key, error: 'keyLimit$limit');
        try {
          await svc.setHotkey(e.key, hotkeyFunctionPlu, e.plu, cancel: cancel);
          written.add(e.key);
        } on ShtrikhException catch (ex) {
          return ScaleHotkeyResult(written, failedKey: e.key, error: ex.isPassword ? 'password' : (ex.errorCode > 0 ? 'code${ex.errorCode}' : ex.kind));
        }
      }
      return ScaleHotkeyResult(written);
    } on ShtrikhException catch (ex) {
      return ScaleHotkeyResult(written, error: ex.isPassword ? 'password' : (ex.errorCode > 0 ? 'code${ex.errorCode}' : ex.kind));
    } finally {
      svc.dispose();
    }
  }
}
