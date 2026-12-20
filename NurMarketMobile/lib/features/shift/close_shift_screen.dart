import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';

import '../../core/ai/assistant/ai_handles.dart';
import '../../core/ai/assistant/tool_registry.dart' show ToolStatus;
import '../../core/api/api_client.dart';
import '../../core/providers.dart';
import '../../core/sync/outbox_meta.dart';
import '../../core/sync/sync_service.dart' show SyncService;
import '../../core/theme/tokens.dart';
import '../../core/util/ui.dart';
import '../ops/ops_repository.dart' show OpsRepository;
import '../ops/tape_doc.dart';
import '../sale/sale_screen.dart' show clearCartAudited;
import '../home/home_screen.dart' show openShiftFlow;
import 'shift_doc.dart';
import 'shift_infographic.dart';
import 'shift_repository.dart';
import 'shift_waiting.dart';

/// Закрыть смену (Т18): итоги смены, «должно быть в кассе», пересчёт наличных.
/// Неотправленные чеки сначала уходят на сервер — иначе их не будет в отчёте смены.
/// 2026-10-26 (живой аудит, П6): разбивка как у ПК — продажи нал/безнал/долг, возвраты, оплата долгов и предоплата, внесения и
/// изъятия, «Должно быть в кассе» со сверкой с сервером; X-отчёт и Z-итог — отдельные экраны-«ленты» с печатью и PDF.
class CloseShiftScreen extends ConsumerStatefulWidget {
  const CloseShiftScreen({super.key});
  @override
  ConsumerState<CloseShiftScreen> createState() => _CloseShiftScreenState();
}

class _CloseShiftScreenState extends ConsumerState<CloseShiftScreen> {
  final _cash = TextEditingController();
  bool _busy = false;

  /// 2026-10-26 (П6): разбивка смены — продажи, возвраты, оплата долгов, внесения/изъятия (см. [ShiftBreakdown]).
  ShiftBreakdown? _bd;
  bool _bdLoading = false;

  // 2026-10-26 (голос-управление, В3б): «ручка» для Нур Советника — вписывает насчитанные наличные и нажимает ТУ ЖЕ `_close`
  // (сначала уходят чеки из очереди, потом закрытие) без диалога «Закрыть смену?» — просьба в звонке и есть одобрение.
  final _aiSink = OutcomeSink();
  late final AiScreenHandles _aiHandles = ref.read(aiHandlesProvider);
  late final AiHandle _aiHandle = AiHandle(fill: _aiFill, run: () => _aiSink.run(() => _close(ask: false)));

  Future<HandleOutcome?> _aiFill(Map<String, dynamic> a) async {
    if (ref.read(shiftProvider).shift == null) return HandleOutcome.errorKey('noShift');
    final counted = a['counted_cash'] is num ? (a['counted_cash'] as num).toDouble() : parseNum('${a['counted_cash'] ?? ''}');
    // сумма обязательна: без пересчёта наличных смену не закрываем (вопрос голосом, а не молчаливый ноль)
    if (counted == null || counted < 0) return HandleOutcome.clarifyKey('needCounted');
    if (!mounted) return HandleOutcome.errorKey('h.screenNotReady');
    setState(() => _cash.text = counted.toStringAsFixed(counted.truncateToDouble() == counted ? 0 : 2));
    return null;
  }

  @override
  void initState() {
    super.initState();
    _aiHandles.register('close_shift', _aiHandle);
    WidgetsBinding.instance.addPostFrameCallback((_) => _reload());
  }

  @override
  void dispose() {
    _aiHandles.unregister('close_shift', _aiHandle);
    _cash.dispose();
    super.dispose();
  }

  Future<ShiftBreakdown?> _reload() async {
    await ref.read(shiftProvider.notifier).refresh();
    final shift = ref.read(shiftProvider).shift;
    if (shift == null || !mounted) return null;
    setState(() => _bdLoading = true);
    try {
      final bd = await ref.read(shiftRepoProvider).breakdown(shift);
      if (mounted) setState(() => _bd = bd);
      return bd;
    } finally {
      if (mounted) setState(() => _bdLoading = false);
    }
  }

  /// 2026-10-22 (мобилка, деньги): неотправленное и не принятое ЭТОГО аккаунта — прямо из базы, а не по счётчику,
  /// который мог устареть (закрытие смены по старому числу пропускало только что вставшие в очередь чеки).
  Future<(int pending, int failed)> _queueCounts() async {
    final db = ref.read(databaseProvider);
    final me = OutboxMeta.ownerOf(ref.read(sessionProvider));
    final legacy = await db.getSetting(OutboxMeta.legacyOwnerSetting);
    final rows = await (db.select(db.outbox)..where((o) => o.status.isIn(const ['pending', 'failed']))).get();
    // 2026-12-11 (аудит раунда 4, У-1): продажи «в долг», которые сервер не принял в закрытую смену, ждут решения кассира и закрытие смены НЕ блокируют
    // (раньше новую смену нельзя было закрыть никогда); они остаются в плашке «ждут решения» ([ShiftWaitingBar])
    final sync = ref.read(syncProvider);
    await sync.restoreWaiting(); // 2026-12-11 (ревью денег, п. 6): после перезапуска списки ждущих — из базы, а не пустые до прохода очереди
    final debts = sync.debtWaitingIds;
    // 2026-12-11 (ревью денег, п. 1): бонус клиента, привязанный к ждущему долговому чеку, тоже не считается неотправленным (уйдёт после чека или снимется вместе с ним)
    final mine = rows.where((r) => OutboxMeta.belongsTo(r, me, legacyOwner: legacy) && !(r.status == 'pending' && (debts.contains(r.id) || debts.contains(SyncService.bonusAfter(r)))));
    return (mine.where((r) => r.status == 'pending').length, mine.where((r) => r.status == 'failed' && (r.kind == 'sale' || r.kind == 'return')).length); // 2026-12-18 (ревью волны 2): не принятый сервером возврат без связи — тоже блокирует закрытие смены (деньги покупателю выданы)
  }

  /// 2026-12-11 (блокер №1): чеки ждут смену. Смена перечитывается с сервера; закрыта сервером — окно «Смена закрыта сервером» с кнопкой «Открыть смену»
  /// (после открытия — предложение отправить чеки в неё); открыта — пауза у ждущих чеков снимается (ещё одна попытка), остаток — предложение «Отправить в текущую смену».
  Future<void> _resolveShiftWaiting() async {
    final l = context.l;
    final sync = ref.read(syncProvider);
    await ref.read(shiftProvider.notifier).refresh();
    if (!mounted) return;
    final st = ref.read(shiftProvider);
    if (st.cached) return; // связи с сервером нет — смену не проверить, остаётся обычное «чеки ждут отправки»
    if (st.shift == null) {
      final n = sync.plainWaitingCount;
      final open = await showDialog<bool>(
        context: context,
        builder: (c) => AlertDialog(
          title: Text(l.shiftClosedByServerTitle),
          content: Text(l.closeShiftWaitClosedBody(n)),
          actions: [
            TextButton(onPressed: () => Navigator.pop(c, false), child: Text(l.cancel)),
            FilledButton(key: const Key('closeShiftOpenNewDialog'), onPressed: () => Navigator.pop(c, true), child: Text(l.openShift)),
          ],
        ),
      );
      if (open != true || !mounted) return;
      await openShiftFlow(context, ref);
      if (!mounted || !ref.read(shiftProvider).isOpen) return;
    }
    await sync.retryShiftWaitingNow();
    if (!mounted || sync.plainWaitingCount == 0) return;
    await offerShiftWaitingRelease(context, ref);
  }

  /// 2026-11-05 (аудит №4, М6-24, паритет с кассой KindShiftClose): в чеке остались позиции — смена закрывается только после выбора:
  /// отложить чек или очистить (каждая строка — в «Удалено из чека»). Иначе утром следующий кассир видел чужой чек.
  /// 2026-11-05 (ревью волн 0–3, М-6): вопрос задаётся сразу, а сам чек отложить/очистить — только после последнего подтверждения
  /// «Закрыть смену?» ([_applyOpenCart]); иначе «Отмена» во втором окне оставляла смену открытой, а чек уже стёртым.
  /// Возвращает: '' — чек пуст, 'clear' / 'hold' — выбор кассира, null — отмена (смена не закрывается).
  Future<String?> _askOpenCart() async {
    final cart = ref.read(cartProvider);
    if (cart.isEmpty) return '';
    final l = context.l;
    if (ref.read(cartProvider.notifier).frozen) {
      toast(context, l.payInProgressScan, error: true);
      return null;
    }
    final choice = await showDialog<String>(
      context: context,
      builder: (c) => AlertDialog(
        title: Text(l.closeShiftCartAsk(cart.lines.length)),
        content: Text('${money(cart.total)} ${l.som}'),
        actions: [
          TextButton(onPressed: () => Navigator.pop(c), child: Text(l.cancel)),
          TextButton(onPressed: () => Navigator.pop(c, 'clear'), child: Text(l.clearCheck, style: TextStyle(color: c.pal.danger))),
          FilledButton(onPressed: () => Navigator.pop(c, 'hold'), child: Text(l.holdCheck)),
        ],
      ),
    );
    if (choice == null || !mounted) return null;
    return choice;
  }

  /// Выполнить выбор из [_askOpenCart] (после подтверждения закрытия). true — можно закрывать смену.
  Future<bool> _applyOpenCart(String choice) async {
    if (choice.isEmpty) return true;
    if (ref.read(cartProvider).isEmpty) return true; // за время вопросов чек уже опустел
    if (choice == 'hold') {
      await ref.read(opsRepoProvider).hold(ref.read(cartProvider), context.l.closeShift);
      ref.read(cartProvider.notifier).clear();
      return true;
    }
    return clearCartAudited(context, ref);
  }

  Future<void> _close({bool ask = true}) async {
    final l = context.l;
    if (_busy) return;
    setState(() => _busy = true);
    try {
      // 2026-10-29 (аудит мобилки, п. 4): только очередь чеков, без каталога — и ждём уже идущий проход, а не выходим из него.
      await ref.read(syncProvider).runQueue();
      var (pending, failed) = await _queueCounts();
      // 2026-12-11 (аудит 11.12, блокер №1): чеки ждут смену, потому что сервер её уже закрыл (полночь, 24 часа) — раньше «закрыть смену» упиралось
      // в «чеки ждут отправки» без выхода. Теперь смена перечитывается: закрыта сервером — «Открыть смену»; открыта — предложение отправить чеки в неё.
      if (pending > 0 && ref.read(syncProvider).plainWaitingCount > 0) {
        await _resolveShiftWaiting();
        if (!mounted) return;
        (pending, failed) = await _queueCounts();
        if (ref.read(shiftProvider).shift == null) {
          _aiSink.report(HandleOutcome.error(l.shiftClosedByServerTitle));
          return; // смены больше нет — закрывать нечего
        }
      }
      if (pending > 0) {
        final waiting = ref.read(syncProvider).plainWaitingCount;
        final text = waiting > 0 ? l.shiftWaitBar(waiting) : l.closeShiftPending(pending);
        if (mounted) toast(context, text, error: true);
        _aiSink.report(HandleOutcome.error(text));
        return;
      }
      if (failed > 0) {
        // Не принятые сервером чеки не попадут в отчёт смены — сначала разобрать их.
        if (mounted) toast(context, l.closeShiftFailed(failed), error: true);
        _aiSink.report(HandleOutcome.error(l.closeShiftFailed(failed)));
        return;
      }
      if (!mounted) return;
      final cartChoice = await _askOpenCart();
      if (cartChoice == null || !mounted) return;
      // 2026-10-26 (П6): свежие итоги прямо перед закрытием — по ним же строится Z-итог (после закрытия смены их уже не взять).
      final bd = await _reload() ?? _bd;
      if (!mounted) return;
      final shift = ref.read(shiftProvider).shift;
      final counted = parseNum(_cash.text);
      final ok = !ask
          ? true
          : await showDialog<bool>(
              context: context,
              builder: (c) => AlertDialog(
                title: Text(l.closeShiftAsk),
                content: Text(
                  [
                    '${l.revenue}: ${money(shift?.salesTotal ?? 0)} ${l.som}',
                    '${l.shouldBeInDrawer}: ${money(bd?.serverExpected ?? shift?.expectedCash ?? 0)} ${l.som}',
                    if (counted != null) '${l.countedCash}: ${money(counted)} ${l.som}',
                    l.closeShiftAskSub,
                  ].join('\n'),
                ),
                actions: [
                  TextButton(onPressed: () => Navigator.pop(c, false), child: Text(l.cancel)),
                  FilledButton(onPressed: () => Navigator.pop(c, true), child: Text(l.closeShift)),
                ],
              ),
            );
      if (ok != true) return;
      if (!mounted || !await _applyOpenCart(cartChoice)) return;
      final res = await ref.read(shiftProvider.notifier).close(counted);
      _aiSink.report(HandleOutcome.ok({'counted': counted ?? 0.0, if (res.closedByServer) 'closed_by_server': true}));
      if (!mounted) return;
      // 2026-12-10 (коды смены сервера, П0): сервер уже закрыл смену сам — это не ошибка, а понятное сообщение со временем
      toast(context, res.closedByServer ? _serverClosedText(context, res) : l.shiftClosedOk);
      // Z-итог — документ закрытой смены с печатью (смена уже закрыта: «Назад» и «Готово» ведут на главную).
      // 2026-10-26 (приёмка 1.18.6, Б-1): раньше документ подменял этот экран через pushReplacement, а «Готово» вызывало
      // c.go('/home') — go_router уже считал адрес «/home» и ничего не менял, а PopScope(canPop: false) глушил «Назад»:
      // кассир оставался заперт. Теперь документ открывается ПОВЕРХ этого экрана, «Готово» и «Назад» просто закрывают его
      // (явный pop), а после закрытия мы сами уходим на «Главную» — этот экран остаётся под документом и убирается вместе с ним.
      if (shift != null && bd != null) {
        final doc = shiftTapeDoc(l, ref.read(sessionProvider), shift, bd, z: true, counted: counted, closedAt: res.closedAt ?? DateTime.now());
        final router = GoRouter.of(context);
        await Navigator.of(context).push(
          MaterialPageRoute<void>(
            builder: (c) => TapeDocScreen(doc: doc, title: l.zReport, subtitle: l.shiftClosed, lockBack: true, banner: ShiftInfographic(bd), onDone: () => Navigator.of(c).pop()),
          ),
        );
        router.go('/home');
        return;
      }
      context.go('/home');
    } on ApiException catch (e) {
      if (mounted) toast(context, e.message, error: true);
      // ответ на закрытие не дошёл — смена могла закрыться: ИИ не говорит «закрыла», а просит проверить
      _aiSink.report(OpsRepository.outcomeUnknown(e) ? const HandleOutcome(ToolStatus.error, unknown: true) : HandleOutcome.error(e.message));
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  /// 2026-12-10: «Смена уже закрыта сервером в 00:00» — для автозакрытия и для смены, закрытой где-то ещё (с временем, если сервер его прислал).
  String _serverClosedText(BuildContext context, ShiftCloseResult r) {
    final l = context.l;
    final t = r.closedAt == null ? null : TimeOfDay.fromDateTime(r.closedAt!).format(context);
    if (r.auto) return l.shiftAlreadyClosedAuto(t ?? '00:00');
    return t == null ? l.shiftAlreadyClosed : l.shiftAlreadyClosedAt(t);
  }

  /// X-отчёт — итоги смены без закрытия (свежие с сервера), как на кассе ПК; отдельный экран-«лента» с печатью и PDF.
  Future<void> _xReport() async {
    final l = context.l;
    final bd = await _reload() ?? _bd;
    if (!mounted) return;
    final s = ref.read(shiftProvider).shift;
    if (s == null || bd == null) return;
    final (pending, failed) = await _queueCounts();
    if (!mounted) return;
    final doc = shiftTapeDoc(l, ref.read(sessionProvider), s, bd, pending: pending, failed: failed);
    await Navigator.of(context).push(
      MaterialPageRoute<void>(
        builder: (_) => TapeDocScreen(
          doc: doc,
          title: l.xReport,
          subtitle: s.openedAt == null ? null : l.sinceChecks(TimeOfDay.fromDateTime(s.openedAt!).format(context), s.salesCount),
        ),
      ),
    );
  }

  @override
  Widget build(BuildContext context) {
    final l = context.l;
    final pal = context.pal;
    final shift = ref.watch(shiftProvider).shift;
    final opened = shift?.openedAt;
    final kb = MediaQuery.viewInsetsOf(context).bottom > 0;
    // Пока разбивка не пришла — прежние итоги из самой смены (без выдуманных строк).
    final bd = _bd ?? (shift == null ? null : ShiftBreakdown.build(shift: shift, partial: false));
    final expected = bd?.serverExpected ?? shift?.expectedCash ?? 0;
    final closeButton = FilledButton(
      onPressed: _busy || shift == null ? null : _close,
      child: _busy ? SizedBox(width: 22, height: 22, child: CircularProgressIndicator(strokeWidth: 2.5, color: T.navy)) : Text(l.closeShift),
    );
    return Scaffold(
      appBar: ScreenTitle(
        l.closeShift,
        subtitle: opened == null ? null : l.sinceChecks(TimeOfDay.fromDateTime(opened).format(context), shift?.salesCount ?? 0),
      ),
      body: MaxWidthBody(
        child: ListView(
        keyboardDismissBehavior: ScrollViewKeyboardDismissBehavior.onDrag,
        padding: const EdgeInsets.fromLTRB(16, 4, 16, 24),
        children: [
          if (_bdLoading) const Padding(padding: EdgeInsets.only(bottom: 8), child: LinearProgressIndicator()),
          // 2026-12-11 (блокер №1): сервер уже закрыл смену — кнопка «Открыть смену» прямо здесь; ждущие чеки показываются счётчиком
          if (shift == null && !ref.watch(shiftProvider).loading) ...[
            Panel(
              key: const Key('closeShiftServerClosed'),
              padding: const EdgeInsets.all(16),
              child: Column(
                crossAxisAlignment: CrossAxisAlignment.start,
                children: [
                  Text(l.shiftClosedByServerTitle, style: const TextStyle(fontWeight: FontWeight.w800, fontSize: 15)),
                  const SizedBox(height: 6),
                  Text(l.closeShiftNoShiftBody, style: TextStyle(color: pal.textSoft, fontSize: 13)),
                  const SizedBox(height: 10),
                  FilledButton(key: const Key('closeShiftOpenNew'), onPressed: _busy ? null : () => openShiftFlow(context, ref), child: Text(l.openShift)),
                ],
              ),
            ),
            const SizedBox(height: 12),
          ],
          const ShiftWaitingBar(margin: EdgeInsets.only(bottom: 12)),
          // 2026-10-26 (приёмка 1.18.6, С-3н): поле «Пересчитано в кассе» было ниже сгиба (на 411×731 dp его не видно без прокрутки,
          // а закреплённая кнопка закрывала смену без пересчёта) — теперь оно стоит первым, итоги смены ниже.
          Container(
            padding: const EdgeInsets.all(16),
            decoration: BoxDecoration(
              color: pal.heroBg,
              borderRadius: BorderRadius.circular(18),
              border: Border.all(color: pal.heroBorder),
            ),
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Row(
                  children: [
                    Expanded(
                      child: Text(l.shouldBeInDrawer, style: const TextStyle(color: Color(0xFFC7D2DB), fontSize: 13)),
                    ),
                    Text('${money(expected)} ${l.som}', style: const TextStyle(color: T.accent, fontWeight: FontWeight.w800)),
                  ],
                ),
                const SizedBox(height: 10),
                Text(
                  l.recountCash.toUpperCase(),
                  style: const TextStyle(color: Colors.white, fontWeight: FontWeight.w700, letterSpacing: .3),
                ),
                const SizedBox(height: 10),
                TextField(
                  controller: _cash,
                  keyboardType: const TextInputType.numberWithOptions(decimal: true),
                  textInputAction: TextInputAction.done,
                  // Поле прокручивается над клавиатурой вместе с подсказкой и кнопкой под ним.
                  scrollPadding: const EdgeInsets.fromLTRB(20, 20, 20, 220),
                  // 2026-12-11 (живая проверка): в тёмной теме поле пересчёта оставалось белым — теперь цвет темы (светлая тема — как было)
                  style: TextStyle(fontSize: 22, fontWeight: FontWeight.w800, color: pal.dark ? pal.text : T.text),
                  decoration: InputDecoration(hintText: l.howMuchInDrawer, fillColor: pal.dark ? pal.window : Colors.white),
                  onChanged: (_) => setState(() {}),
                ),
                const SizedBox(height: 8),
                if (parseNum(_cash.text) case final v? when shift != null && (v - expected).abs() > 0.004)
                  Text(l.cashDiff(money(v - expected)), style: const TextStyle(color: T.accent, fontSize: 12.5, fontWeight: FontWeight.w700))
                else
                  Text(l.cashDiffHint, style: const TextStyle(color: Color(0xFFC7D2DB), fontSize: 12)),
              ],
            ),
          ),
          const SizedBox(height: 12),
          // 2026-10-29 (инфографика, спека Fable): «Чем платили» и «Деньги в ящике» — с цветом и знаками; ниже — лента как была (с пометками).
          if (bd != null) ...[
            ShiftInfographic(bd),
            const SizedBox(height: 12),
            Panel(padding: const EdgeInsets.all(16), child: TapeItemsList(shiftSalesItems(l, bd))),
            const SizedBox(height: 8),
            Panel(padding: const EdgeInsets.all(16), child: TapeItemsList(shiftCashItems(l, bd))),
          ],
          const SizedBox(height: 8),
          OutlinedButton.icon(
            onPressed: _busy || shift == null ? null : _xReport,
            icon: const Icon(Icons.receipt_long_outlined),
            label: Text(l.xReport),
          ),
          // С клавиатурой кнопка внизу экрана не видна — она идёт в самом списке, под полем пересчёта.
          if (kb) ...[const SizedBox(height: 12), closeButton],
        ],
      ),
      ),
      bottomNavigationBar: kb
          ? null
          : SafeArea(
              child: MaxWidthBody(
                shrinkHeight: true,
                child: Padding(padding: const EdgeInsets.fromLTRB(16, 6, 16, 12), child: closeButton),
              ),
            ),
    );
  }
}
