import 'dart:async';
import 'dart:convert';

import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';

import '../../core/api/api_client.dart';
import '../../core/api/confirm_pin.dart';
import '../../core/api/session_store.dart' show Session;
import '../../core/providers.dart';
import '../../core/util/access.dart' show checkAccess;
import '../../core/sync/outbox_meta.dart';
import '../../core/theme/tokens.dart';
import '../../core/ui/infographic/chart_logic.dart' show percentText;
import '../../core/ui/infographic/infographic_data.dart' show concentration, topShares;
import '../../core/ui/infographic/infographics.dart';
import '../../core/util/ui.dart';
import '../admin/admin_repository.dart' show DeletionRow;
import '../admin/admin_screens.dart' show adminRepoProvider;
import '../sale/cart.dart' show roundMoney;
import 'debt_whatsapp.dart';
import 'ops_docs.dart';
import 'ops_repository.dart';
import 'return_ledger.dart';
import 'tape_doc.dart';
import '../../core/util/audit.dart';
import '../../l10n/app_localizations.dart' show AppLocalizations;
import '../../core/ai/assistant/ai_handles.dart';
import '../../core/ai/assistant/screen_registry.dart' show productNameMatchesQuery;
import '../../core/ai/assistant/tool_registry.dart' show ToolStatus;

/// 13.10: «Внесение / изъятие» — деньги в ящик смены и из него, как в кассе (construction/cashflows/).
class CashOpScreen extends ConsumerStatefulWidget {
  const CashOpScreen({super.key});
  @override
  ConsumerState<CashOpScreen> createState() => _CashOpScreenState();
}

class _CashOpScreenState extends ConsumerState<CashOpScreen> {
  bool _withdrawal = false;
  final _amount = TextEditingController();
  final _reason = TextEditingController();
  bool _busy = false;
  List<(DateTime?, String, double, bool)>? _journal;

  @override
  void initState() {
    super.initState();
    _loadJournal();
  }

  @override
  void dispose() {
    _amount.dispose(); // 2026-12-18 (аудит): утечка контроллеров экрана «Внесение/изъятие»
    _reason.dispose();
    super.dispose();
  }

  /// 13.10, макет Т25: внесения и изъятия этой смены — под формой.
  Future<void> _loadJournal() async {
    final shift = ref.read(shiftProvider).shift;
    if (shift == null) return;
    try {
      final rows = await ref.read(opsRepoProvider).shiftCashFlows(shift.id);
      if (mounted) setState(() => _journal = rows);
    } on ApiException {
      // без связи — журнал не показываем
    }
  }

  Future<void> _submit() async {
    final l = context.l;
    final amount = parseNum(_amount.text);
    final shift = ref.read(shiftProvider).shift;
    if (amount == null || amount <= 0) return;
    if (shift == null || shift.cashboxId == null) {
      toast(context, l.openShiftFirst, error: true);
      return;
    }
    // 2026-10-22 (мобилка, деньги): изъятие не больше, чем должно быть в ящике (по данным сервера).
    if (_withdrawal && shift.expectedCash > 0 && amount > shift.expectedCash + 0.004) {
      toast(context, l.cashOutTooMuch(money(shift.expectedCash)), error: true);
      return;
    }
    if (_busy) return;
    setState(() => _busy = true);
    try {
      // 2026-10-22: ключ (source_id) живёт до успеха — повтор после обрыва не внесёт деньги дважды.
      await ref
          .read(opsRepoProvider)
          .cashFlow(shiftId: shift.id, cashboxId: shift.cashboxId!, withdrawal: _withdrawal, amount: amount, reason: _reason.text.trim());
      await ref.read(shiftProvider.notifier).refresh();
      if (!mounted) return;
      Audit.log(
        'cash',
        '${_withdrawal ? l.cashOut : l.cashIn}${_reason.text.trim().isEmpty ? '' : ' · ${_reason.text.trim()}'}',
        amount: _withdrawal ? -amount : amount,
      );
      toast(context, '${l.cashOpDone}: ${_withdrawal ? '−' : '+'}${money(amount)} ${l.som}');
      // 2026-10-26 (живой аудит, П5): каждый денежный шаг оставляет документ — ордер внесения/изъятия с печатью и PDF.
      final doc = cashOrderDoc(
        l,
        ref.read(sessionProvider),
        withdrawal: _withdrawal,
        amount: amount,
        reason: _reason.text.trim(),
        drawerAfter: ref.read(shiftProvider).shift?.expectedCash,
      );
      await Navigator.of(context).push(MaterialPageRoute<void>(builder: (_) => TapeDocScreen(doc: doc, title: doc.title)));
      if (mounted) context.pop();
    } on ApiException catch (e) {
      if (mounted) toast(context, e.message, error: true);
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  @override
  Widget build(BuildContext context) {
    final l = context.l;
    final shift = ref.watch(shiftProvider).shift;
    return Scaffold(
      appBar: ScreenTitle(l.cashInOut, subtitle: shift == null ? l.shiftClosed : '${l.shouldBeInDrawer}: ${money(shift.expectedCash)} ${l.som}'),
      body: ListView(
        padding: const EdgeInsets.all(16),
        children: [
          SegmentedButton<bool>(
            segments: [
              ButtonSegment(value: false, label: Text(l.cashIn)),
              ButtonSegment(value: true, label: Text(l.cashOut)),
            ],
            selected: {_withdrawal},
            onSelectionChanged: (s) => setState(() => _withdrawal = s.first),
          ),
          const SizedBox(height: 16),
          FieldLabel(l.amount),
          TextField(
            controller: _amount,
            keyboardType: const TextInputType.numberWithOptions(decimal: true),
            inputFormatters: [numberLimit(NumKind.money)], // 2026-11-05 (М6-16): штрихкод в поле суммы не принимается целиком
            style: const TextStyle(fontSize: 24, fontWeight: FontWeight.w800),
            autofocus: true,
          ),
          const SizedBox(height: 16),
          FieldLabel(l.reason),
          Wrap(
            spacing: 6,
            children: [
              for (final r in [l.reasonChange, l.reasonCollection, l.reasonExpense, l.reasonOther])
                ActionChip(label: Text(r), onPressed: () => setState(() => _reason.text = r)),
            ],
          ),
          const SizedBox(height: 8),
          TextField(controller: _reason),
          const SizedBox(height: 24),
          FilledButton(onPressed: _busy ? null : _submit, child: Text(_withdrawal ? l.cashOut : l.cashIn)),
          if (_journal != null) ...[
            const SizedBox(height: 20),
            FieldLabel(l.cashJournal),
            if (_journal!.isEmpty) Text(l.noCashOps, style: TextStyle(color: context.pal.textSoft)),
            for (final (at, name, amount, outflow) in _journal!)
              Padding(
                padding: const EdgeInsets.symmetric(vertical: 6),
                child: Row(
                  children: [
                    Expanded(
                      child: Text(name, style: const TextStyle(fontWeight: FontWeight.w600)),
                    ),
                    if (at != null) Text('${TimeOfDay.fromDateTime(at).format(context)}  ', style: TextStyle(color: context.pal.textSoft, fontSize: 12)),
                    Text(
                      '${outflow ? '−' : '+'}${money(amount)} ${l.som}',
                      style: TextStyle(fontWeight: FontWeight.w800, color: outflow ? context.pal.danger : context.pal.success),
                    ),
                  ],
                ),
              ),
          ],
        ],
      ),
    );
  }
}

/// 13.10: «Долги клиентов» — список должников и «Принять оплату долга» (clients/{id}/pay-debt/, ключ повтора).
class DebtsScreen extends ConsumerStatefulWidget {
  const DebtsScreen({super.key});
  @override
  ConsumerState<DebtsScreen> createState() => _DebtsScreenState();
}

class _DebtsScreenState extends ConsumerState<DebtsScreen> {
  List<Debtor>? _rows;
  String? _error;
  final _q = TextEditingController();

  /// 2026-10-26 (живой аудит, П5): список взят из памяти телефона (нет связи) — рядом «Повторить».
  bool _stale = false;

  /// 2026-10-29 (аудит, п. 5): когда список должников в последний раз пришёл с сервера (или был сохранён).
  DateTime? _loadedAt;

  @override
  void initState() {
    super.initState();
    _load();
  }

  @override
  void dispose() {
    _q.dispose(); // 2026-12-18 (аудит): утечка контроллера поиска должников
    super.dispose();
  }

  Future<void> _load() async {
    final repo = ref.read(opsRepoProvider);
    final owner = OutboxMeta.ownerOf(ref.read(sessionProvider));
    try {
      final rows = await repo.debtors();
      if (mounted) {
        setState(() {
          _rows = rows;
          _error = null;
          _stale = false;
          _loadedAt = DateTime.now();
        });
      }
      await repo.cacheDebtors(owner, rows);
    } on ApiException catch (e) {
      final saved = _rows ?? await repo.cachedDebtors(owner);
      final savedAt = _loadedAt ?? await repo.debtorsCachedAt(owner);
      if (mounted) {
        setState(() {
          _error = e.message;
          _loadedAt = savedAt;
          if (saved != null) {
            _rows = saved;
            _stale = true;
          }
        });
      }
    }
  }

  /// 2026-10-22 (мобилка, деньги): оплата долга идёт — второе нажатие не начинает вторую оплату.
  bool _paying = false;

  Future<void> _pay(Debtor d) async {
    if (_paying) return;
    final l = context.l;
    final amount = TextEditingController(text: d.debt.toStringAsFixed(d.debt == d.debt.roundToDouble() ? 0 : 2));
    var method = 'cash';
    final nonCash = TextEditingController(); // 2026-12-11: «Смешанная» — сколько из общей суммы безналом
    final ok = await showDialog<bool>(
      context: context,
      builder: (c) => StatefulBuilder(
        builder: (c, set) {
          // 2026-10-22 (мобилка, деньги): переплата не обрезается молча — к зачёту долг, остальное — сдача (наличными).
          final got = parseNum(amount.text) ?? 0;
          final toDebt = got > d.debt ? d.debt : got;
          final change = method == 'cash' && got > d.debt ? roundMoney(got - d.debt) : 0.0;
          final mixed = method == 'mixed';
          final split = mixed ? debtMixedSplit(got, parseNum(nonCash.text) ?? 0, d.debt) : null;
          return AlertDialog(
            title: Text(d.name),
            content: Column(
              mainAxisSize: MainAxisSize.min,
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Text('${l.debt}: ${money(d.debt)} ${l.som}', style: const TextStyle(fontWeight: FontWeight.w700)),
                const SizedBox(height: 12),
                TextField(
                  controller: amount,
                  keyboardType: const TextInputType.numberWithOptions(decimal: true),
                  inputFormatters: [numberLimit(NumKind.money)], // 2026-11-05 (М6-16)
                  decoration: InputDecoration(labelText: method == 'cash' ? l.received : l.amount),
                  onChanged: (_) => set(() {}),
                ),
                if (mixed) ...[
                  const SizedBox(height: 12),
                  TextField(
                    key: const Key('debtMixedNonCash'),
                    controller: nonCash,
                    keyboardType: const TextInputType.numberWithOptions(decimal: true),
                    inputFormatters: [numberLimit(NumKind.money)],
                    decoration: InputDecoration(labelText: l.payDebtMixedNonCash),
                    onChanged: (_) => set(() {}),
                  ),
                ],
                const SizedBox(height: 12),
                SegmentedButton<String>(
                  segments: [
                    ButtonSegment(value: 'cash', label: Text(l.cash)),
                    ButtonSegment(value: 'transfer', label: Text(l.card)),
                    ButtonSegment(value: 'mixed', label: Text(l.mixed)), // 2026-12-11: «Наличные + безнал» одной оплатой, как в кассе
                  ],
                  selected: {method},
                  onSelectionChanged: (s) => set(() => method = s.first),
                ),
                // 2026-12-11 (ревью денег, п. 4): красная ошибка — только когда безнал уже вводили; до этого поле просто пустое
                if (mixed && got > 0 && (split != null || nonCash.text.trim().isNotEmpty))
                  Padding(
                    padding: const EdgeInsets.only(top: 10),
                    child: split != null
                        ? Text(l.payDebtMixedSplit(money(split.cash), money(split.non)), key: const Key('debtMixedSplit'), style: const TextStyle(fontWeight: FontWeight.w700))
                        : Text(l.payDebtMixedBad, key: const Key('debtMixedBad'), style: TextStyle(color: context.pal.danger, fontSize: 12.5)),
                  ),
                if (got > 0 && !mixed) ...[
                  const SizedBox(height: 10),
                  Text(l.payDebtToDebt(money(toDebt)), style: const TextStyle(fontWeight: FontWeight.w700)),
                  if (change > 0)
                    Text(
                      '${l.change}: ${money(change)} ${l.som}',
                      style: TextStyle(fontWeight: FontWeight.w800, color: context.pal.success, fontSize: 16),
                    ),
                  if (method != 'cash' && got > d.debt + 0.004) Text(l.payDebtOverCard, style: TextStyle(color: context.pal.danger, fontSize: 12.5)),
                ],
              ],
            ),
            actions: [
              TextButton(onPressed: () => Navigator.pop(c, false), child: Text(l.cancel)),
              FilledButton(
                key: const Key('debtPayConfirm'),
                onPressed: mixed ? (split == null ? null : () => Navigator.pop(c, true)) : (method != 'cash' && got > d.debt + 0.004 ? null : () => Navigator.pop(c, true)),
                child: Text(l.payDebt),
              ),
            ],
          );
        },
      ),
    );
    final got = parseNum(amount.text);
    if (ok != true || got == null || got <= 0 || !mounted) return;
    final mixedSplit = method == 'mixed' ? debtMixedSplit(got, parseNum(nonCash.text) ?? 0, d.debt) : null;
    if (method == 'mixed' && mixedSplit == null) return; // кнопка в окне и так закрыта; страховка
    final sum = got > d.debt ? d.debt : got;
    // 2026-12-11 (ревью денег, п. 4, как DuplicatePaymentWarning кассы): такая же оплата этого клиента была меньше 5 минут назад — спросить ещё раз
    final warn = await _recentSamePayment(d, sum);
    if (warn != null) {
      if (!mounted || !await confirmAsk(context, title: d.name, message: warn, ok: l.payDebt, danger: false)) return;
    }
    if (!mounted) return;
    final change = method == 'cash' && got > d.debt ? roundMoney(got - d.debt) : 0.0;
    setState(() => _paying = true);
    try {
      // Ключ повтора — в репозитории, живёт до успеха: повтор после обрыва не проведёт деньги дважды.
      if (mixedSplit != null) {
        await ref.read(opsRepoProvider).payDebtMixed(
          clientId: d.clientId,
          cash: mixedSplit.cash,
          nonCash: mixedSplit.non,
          shiftId: ref.read(shiftProvider).shift?.id,
          cashboxId: ref.read(shiftProvider).shift?.cashboxId,
        );
      } else {
        await ref.read(opsRepoProvider).payDebt(
          clientId: d.clientId,
          amount: sum,
          method: method,
          shiftId: ref.read(shiftProvider).shift?.id,
          cashboxId: ref.read(shiftProvider).shift?.cashboxId,
        );
      }
      Audit.log('cash', '${l.payDebtDone} · ${d.name}', amount: sum);
      unawaited(_rememberPayment(d, sum));
      ref.read(shiftProvider.notifier).refresh();
      if (!mounted) return;
      toast(
        context,
        mixedSplit != null
            ? l.payDebtMixedDone(l.payDebtMixedSplit(money(mixedSplit.cash), money(mixedSplit.non)))
            : '${l.payDebtDone}: ${money(sum)} ${l.som}${change > 0 ? ' · ${l.change}: ${money(change)} ${l.som}' : ''}',
      );
      // 2026-10-26 (живой аудит, П5): после оплаты долга — квитанция «Принято N, остаток M» с печатью, PDF и отправкой.
      await _showReceipt(d, accepted: sum, method: method, change: change, cashPart: mixedSplit?.cash, nonCashPart: mixedSplit?.non);
      if (!mounted) return;
      setState(() => _rows = null);
      await _load();
    } on MixedDebtPartial catch (e) {
      // наличная часть уже принята сервером — деньги повторно не брать; список обновляется, остаток видно сразу
      Audit.log('cash', '${l.payDebtDone} (наличная часть; безнал ${e.unknown ? 'исход неизвестен' : 'не принят'}) · ${d.name}', amount: e.cashAccepted);
      unawaited(_rememberPayment(d, e.cashAccepted));
      ref.read(shiftProvider.notifier).refresh();
      if (mounted) {
        // 2026-12-11 (ревью денег, п. 2): обрыв/5xx — «исход неизвестен, сверьте остаток», а не «не принята»; ясный отказ — как раньше
        final non = mixedSplit?.non ?? 0;
        toast(
          context,
          e.unknown ? l.payDebtMixedUnknown(money(e.cashAccepted), money(non)) : '${l.payDebtMixedPartial(money(e.cashAccepted))} ${e.cause.message}',
          error: true,
        );
        // 2026-12-11 (п. 3): на принятую наличную часть — квитанция, как у обычной оплаты долга наличными
        await _showReceipt(d, accepted: e.cashAccepted, method: 'cash');
        if (!mounted) return;
        setState(() => _rows = null);
        await _load();
      }
    } on ApiException catch (e) {
      if (mounted) toast(context, e.message, error: true);
    } finally {
      if (mounted) setState(() => _paying = false);
    }
  }

  /// Квитанция об оплате долга: «Принято N, остаток M» с печатью, PDF и отправкой.
  Future<void> _showReceipt(Debtor d, {required double accepted, required String method, double change = 0, double? cashPart, double? nonCashPart}) async {
    final l = context.l;
    final left = debtLeftAfter(d.debt, accepted);
    final doc = debtReceiptDoc(
      l,
      ref.read(sessionProvider),
      clientName: d.name,
      phone: d.phone,
      debtBefore: d.debt,
      accepted: accepted,
      method: method,
      change: change,
      cashPart: cashPart,
      nonCashPart: nonCashPart,
    );
    await Navigator.of(context).push(
      MaterialPageRoute<void>(
        builder: (_) => TapeDocScreen(
          doc: doc,
          title: l.debtReceiptTitle,
          subtitle: d.name,
          banner: _AcceptedBanner(l.debtReceiptAcceptedLine('${money(accepted)} ${l.som}', '${money(left)} ${l.som}')),
        ),
      ),
    );
  }

  static const _recentKey = 'debt.recentPay';

  /// 2026-12-11 (ревью денег, п. 4): последняя принятая оплата долга — клиент, сумма, время (настройка телефона, как журнал повторов кассы).
  Future<void> _rememberPayment(Debtor d, double sum) async {
    try {
      await ref.read(databaseProvider).setSetting(_recentKey, jsonEncode({'c': d.clientId, 's': sum, 'at': DateTime.now().toIso8601String()}));
    } catch (e) {
      Audit.log('error', 'ops: _rememberPayment: $e');
    }
  }

  /// Текст предупреждения, если такая же оплата этого клиента принята меньше 5 минут назад; null — повтора нет.
  Future<String?> _recentSamePayment(Debtor d, double sum) async {
    try {
      final raw = await ref.read(databaseProvider).getSetting(_recentKey);
      if (raw == null || raw.isEmpty) return null;
      final m = (jsonDecode(raw) as Map).cast<String, dynamic>();
      final at = DateTime.tryParse('${m['at']}');
      if (m['c'] != d.clientId || at == null || ((m['s'] as num?)?.toDouble() ?? -1) != sum) return null;
      if (DateTime.now().difference(at) > const Duration(minutes: 5)) return null;
      if (!mounted) return null;
      return context.l.payDebtSameRecent(money(sum), '${at.hour.toString().padLeft(2, '0')}:${at.minute.toString().padLeft(2, '0')}');
    } catch (e) {
      Audit.log('error', 'ops: _recentSamePayment: $e');
      return null;
    }
  }

  @override
  Widget build(BuildContext context) {
    final l = context.l;
    final pal = context.pal;
    final q = _q.text.trim().toLowerCase();
    final rows = (_rows ?? []).where((d) => q.isEmpty || d.name.toLowerCase().contains(q) || d.phone.contains(q)).toList();
    final total = (_rows ?? []).fold<double>(0, (s, d) => s + d.debt);
    return Scaffold(
      appBar: ScreenTitle(l.debts, subtitle: _rows == null ? null : '${l.debtorsTotal}: ${money(total)} ${l.som}'),
      body: MaxWidthBody(child: _rows == null && _error != null
          ? _RetryBox(
              message: '${l.debtsLoadFailed}: $_error',
              onRetry: () {
                setState(() => _error = null);
                _load();
              },
            )
          : _rows == null
          ? const Center(child: CircularProgressIndicator())
          : RefreshIndicator(
              onRefresh: _load,
              child: ListView(
                padding: const EdgeInsets.fromLTRB(16, 4, 16, 16),
                children: [
                  if (_paying) const LinearProgressIndicator(),
                  if (_stale)
                    Padding(
                      padding: const EdgeInsets.only(bottom: 8),
                      child: _RetryBox(message: _loadedAt == null ? l.listCachedNote : l.listCachedAt(TimeOfDay.fromDateTime(_loadedAt!).format(context)), onRetry: _load, compact: true),
                    ),
                  TextField(
                    controller: _q,
                    onChanged: (_) => setState(() {}),
                    decoration: InputDecoration(prefixIcon: const Icon(Icons.search), hintText: l.clientSearch),
                  ),
                  // 2026-10-29 (инфографика, спека Fable): концентрация долга вместо «давности» — сервер не присылает даты долгов.
                  if (q.isEmpty && (_rows ?? []).length > 1) ...[
                    const SizedBox(height: 12),
                    _DebtConcentration(_rows!),
                  ],
                  const SizedBox(height: 8),
                  if (rows.isEmpty)
                    EmptyState(icon: Icons.handshake_outlined, text: l.noDebts), // 2026-11-13 (аудит UX мобилки, п. 5)
                  for (final d in rows)
                    Padding(
                      padding: const EdgeInsets.only(bottom: 6),
                      child: Panel(
                        padding: const EdgeInsets.symmetric(horizontal: 12, vertical: 10),
                        child: InkWell(
                          onTap: () => _pay(d),
                          child: Row(
                            children: [
                              Expanded(
                                child: Column(
                                  crossAxisAlignment: CrossAxisAlignment.start,
                                  children: [
                                    Text(d.name, style: const TextStyle(fontWeight: FontWeight.w700)),
                                    Text(
                                      [d.phone, l.checksCount(d.salesCount)].where((x) => x.isNotEmpty).join(' · '),
                                      style: TextStyle(fontSize: 12, color: pal.textSoft),
                                    ),
                                  ],
                                ),
                              ),
                              Text(
                                '${money(d.debt)} ${l.som}',
                                style: TextStyle(fontWeight: FontWeight.w800, color: context.pal.danger),
                              ),
                              // 2026-11-08 (владелец: «вернуть кнопку WA»): напоминание о долге в WhatsApp, чат открывается по нажатию.
                              const SizedBox(width: 8),
                              DebtWhatsAppButton(phone: d.phone, name: d.name, amount: d.debt, shop: ref.read(sessionProvider)?.companyName ?? ''),
                            ],
                          ),
                        ),
                      ),
                    ),
                ],
              ),
            )),
    );
  }
}

/// 13.10: «Отложенные чеки» — хранятся на телефоне; вернуть в чек или удалить.
class HeldScreen extends ConsumerStatefulWidget {
  const HeldScreen({super.key});
  @override
  ConsumerState<HeldScreen> createState() => _HeldScreenState();
}

class _HeldScreenState extends ConsumerState<HeldScreen> {
  List<HeldCart>? _rows;

  @override
  void initState() {
    super.initState();
    _load();
  }

  Future<void> _load() async {
    final rows = await ref.read(opsRepoProvider).held();
    if (mounted) setState(() => _rows = rows);
  }

  Future<void> _restore(HeldCart h) async {
    final l = context.l;
    if (!ref.read(cartProvider).isEmpty) {
      toast(context, l.checkBusy, error: true);
      return;
    }
    // 2026-11-05 (М4-01): идёт оплата — чек не подменяем и отложенный не удаляем
    if (!ref.read(cartProvider.notifier).restore(h.cart)) {
      toast(context, l.checkBusy, error: true);
      return;
    }
    await ref.read(opsRepoProvider).removeHeld(h.id);
    if (mounted) context.go('/sale');
  }

  @override
  Widget build(BuildContext context) {
    final l = context.l;
    final pal = context.pal;
    return Scaffold(
      appBar: ScreenTitle(l.heldChecks),
      body: _rows == null
          ? const Center(child: CircularProgressIndicator())
          : _rows!.isEmpty
          ? EmptyState(icon: Icons.pause_circle_outline_rounded, text: l.heldEmpty) // 2026-11-13 (аудит UX мобилки, п. 5)
          : ListView(
              padding: const EdgeInsets.all(16),
              children: [
                for (final h in _rows!)
                  Padding(
                    padding: const EdgeInsets.only(bottom: 8),
                    child: Panel(
                      padding: const EdgeInsets.all(12),
                      child: Column(
                        crossAxisAlignment: CrossAxisAlignment.start,
                        children: [
                          Row(
                            children: [
                              Expanded(
                                child: Text(
                                  h.note.isEmpty ? '${l.check} · ${TimeOfDay.fromDateTime(h.at).format(context)}' : h.note,
                                  style: const TextStyle(fontWeight: FontWeight.w800),
                                ),
                              ),
                              Text('${money(h.cart.total)} ${l.som}', style: const TextStyle(fontWeight: FontWeight.w800)),
                            ],
                          ),
                          const SizedBox(height: 4),
                          Text(
                            h.cart.lines.map((x) => x.name).take(4).join(', '),
                            maxLines: 2,
                            overflow: TextOverflow.ellipsis,
                            style: TextStyle(fontSize: 12, color: pal.textSoft),
                          ),
                          const SizedBox(height: 8),
                          Row(
                            children: [
                              Expanded(
                                child: FilledButton(onPressed: () => _restore(h), child: Text(l.restoreCheck)),
                              ),
                              const SizedBox(width: 8),
                              OutlinedButton(
                                style: OutlinedButton.styleFrom(foregroundColor: pal.danger, minimumSize: const Size(64, 48)),
                                onPressed: () async {
                                  // 2026-11-05 (аудит №4, М6-23): право «удаление из чека» и вопрос — раньше удалял любой одним касанием
                                  if (!checkAccess(context, ref, Session.deleteLine)) return;
                                  if (!await confirmAsk(context, title: l.heldDeleteAsk(money(h.cart.total)), ok: l.delete)) return;
                                  if (!context.mounted) return;
                                  // 2026-10-26 (живой аудит, П5): удаление отложенного чека — в журнал удалений, как строки чека.
                                  final who = ref.read(sessionProvider)?.userName ?? '';
                                  final name = '${l.heldChecks}: ${h.note.isEmpty ? TimeOfDay.fromDateTime(h.at).format(context) : h.note}';
                                  final qty = h.cart.lines.fold<double>(0, (a, x) => a + x.qty);
                                  await ref.read(adminRepoProvider).logDeletion(DeletionRow(DateTime.now(), name, qty, h.cart.total, l.delete, who));
                                  Audit.log('delete', '$name · ${money(h.cart.total)} ${l.som}', amount: h.cart.total);
                                  await ref.read(opsRepoProvider).removeHeld(h.id);
                                  await _load();
                                },
                                child: Text(l.delete),
                              ),
                            ],
                          ),
                        ],
                      ),
                    ),
                  ),
              ],
            ),
    );
  }
}

/// 13.10: «Возврат по чеку» — весь чек или выбранные строки; деньги — покупателю из ящика (сервер учтёт в смене).
/// 2026-10-22 (мобилка, деньги, К-3): сумма — как окно возврата кассы (ReturnSaleDialog + SaleReturnLedger): доля
/// скидки на чек, уже возвращённое (и по строкам, и по сумме), потолок = оплачено; продажа «в долг» уменьшает долг,
/// а не выдаётся наличными; сумма сервера меньше расчёта — берём серверную. Ключ повтора живёт до успеха.
class ReturnScreen extends ConsumerStatefulWidget {
  final String saleId;
  final String number;
  final Map<String, dynamic> sale;
  const ReturnScreen({super.key, required this.saleId, required this.number, required this.sale});
  @override
  ConsumerState<ReturnScreen> createState() => _ReturnScreenState();
}

class _ReturnScreenState extends ConsumerState<ReturnScreen> {
  late final List<SaleLineInfo> _lines;
  late final List<double> _pick;
  LedgerEntry? _ledger;
  Future<double?>? _debtLeft;
  bool _busy = false;
  bool _ready = false;

  /// 2026-10-26 (живой аудит, П5): причина возврата (необязательно). Сервер её в возврате не принимает (как и у кассы ПК:
  /// тело — только ключ и касса), поэтому она пишется в журнал телефона и в документ возврата.
  final _reason = TextEditingController();

  // 2026-10-26 (голос-управление, В3б): «ручка» для Нур Советника — выбирает строки и нажимает ТУ ЖЕ `_submit` без диалога
  // «Вернуть?» (просьба в звонке = одобрение). Сумма, журнал возвратов и ключ операции — прежние. Итог — через `_aiSink`.
  final _aiSink = OutcomeSink();
  late final AiScreenHandles _aiHandles = ref.read(aiHandlesProvider);
  late final AiHandle _aiHandle = AiHandle(fill: _aiFill, run: _aiRun);
  final _aiReady = Completer<void>();
  bool _aiWhole = true;

  /// Сумма, которую сервер уже вернул (задаётся сразу после `returnSale`): если экран упадёт позже, деньги всё равно возвращены.
  double? _aiPosted;

  @override
  void dispose() {
    _aiHandles.unregister('return', _aiHandle);
    _reason.dispose();
    super.dispose();
  }

  Future<HandleOutcome?> _aiFill(Map<String, dynamic> a) async {
    try {
      await _aiReady.future.timeout(const Duration(seconds: 8));
    } on TimeoutException {
      return HandleOutcome.errorKey('h.screenNotReady');
    }
    if (!mounted) return HandleOutcome.errorKey('h.screenNotReady');
    final lines = a['lines'];
    final whole = a['whole'] == true || lines is! List || lines.isEmpty;
    final picks = List<double>.filled(_lines.length, 0);
    if (!whole) {
      for (final raw in lines) {
        if (raw is! Map) continue;
        final query = '${raw['query'] ?? ''}'.trim();
        final hits = [
          for (var i = 0; i < _lines.length; i++)
            if (productNameMatchesQuery(_lines[i].name, query)) i,
        ];
        if (hits.isEmpty) return HandleOutcome.notFoundKey('h.lineNone', {'name': query});
        var i = hits.first;
        if (hits.length > 1) {
          final exact = aiMatchByName(hits, query, (h) => _lines[h].name);
          if (exact.length != 1) {
            return HandleOutcome(ToolStatus.ambiguous, askKey: 'h.lineMany', askParams: {'list': hits.take(5).map((h) => _lines[h].name).join('; ')});
          }
          i = exact.first;
        }
        final want = raw['qty'] is num ? (raw['qty'] as num).toDouble() : parseNum('${raw['qty'] ?? ''}');
        final qty = want ?? _lines[i].refundable;
        if (qty <= 0) return HandleOutcome.clarifyKey('h.retNoPick');
        if (picks[i] + qty > _lines[i].refundable + 1e-6) {
          return HandleOutcome.clarifyKey('h.retQty', {'name': _lines[i].name, 'maxQty': _lines[i].refundable - picks[i]});
        }
        picks[i] += qty;
      }
      if (picks.every((p) => p <= 0)) return HandleOutcome.clarifyKey('h.retNoPick');
    }
    final reason = '${a['reason'] ?? ''}'.trim();
    setState(() {
      _aiWhole = whole;
      for (var i = 0; i < _pick.length; i++) {
        _pick[i] = picks[i];
      }
      if (reason.isNotEmpty) _reason.text = reason;
    });
    return null;
  }

  Future<HandleOutcome> _aiRun() => _aiSink.run(
    () => _submit(whole: _aiWhole, ask: false),
    afterEnd: () => _aiPosted == null ? null : HandleOutcome.ok({'amount': _aiPosted}),
  );

  String? get _method => str(widget.sale, 'payment_method');
  ReturnLedger get _journal => ReturnLedger(ref.read(databaseProvider));

  @override
  void initState() {
    super.initState();
    _lines = saleLines(widget.sale);
    _pick = List.filled(_lines.length, 0);
    _aiHandles.register('return', _aiHandle);
    WidgetsBinding.instance.addPostFrameCallback((_) => _prepare());
  }

  Future<void> _prepare() async {
    LedgerEntry? led;
    try {
      led = await _journal.rememberFromSale(widget.saleId, widget.sale);
    } catch (_) {
      led = null;
    }
    // Остаток долга — заранее, до возврата (как StartServerDebtLeftLookup кассы).
    final isDebt = (led != null && led.debt > 0.005) || (_method ?? '').toLowerCase() == 'debt';
    if (isDebt) _debtLeft = ref.read(opsRepoProvider).saleDebtLeft(widget.sale);
    if (!mounted) return;
    setState(() {
      _ledger = led;
      _ready = true;
    });
    if (!_aiReady.isCompleted) _aiReady.complete();
  }

  List<(int, double)> _picked({required bool whole}) => [
    for (var i = 0; i < _lines.length; i++)
      if (whole ? _lines[i].refundable > 0 : _pick[i] > 0) (i, whole ? _lines[i].refundable : _pick[i]),
  ];

  double _amount(List<(int, double)> picks) => refundTotal(_ledger, _lines, picks);

  String _splitText(BuildContext context, double amount, RefundSplit split) {
    final l = context.l;
    final b = StringBuffer(l.returnAmount(money(amount)));
    final parts = <String>[
      if (split.cash > 0.005) l.returnInCash(money(split.cash)),
      if (split.nonCash > 0.005) l.returnToCard(money(split.nonCash)),
    ];
    final give = !split.splitKnown ? '${money(split.money)} ${l.som}' : (parts.isEmpty ? '${money(0)} ${l.som}' : parts.join(' · '));
    b.write('\n${l.returnGive(give)}');
    if (split.debtReduced > 0.005) b.write('\n${split.debtUnknown ? l.returnDebtUnknown(money(split.debtReduced)) : l.returnDebtReduced(money(split.debtReduced))}');
    if (split.nonCash > 0.005 && split.splitKnown) b.write('\n${l.returnViaBank}');
    return b.toString();
  }

  Future<void> _submit({required bool whole, bool ask = true}) async {
    if (_busy) return;
    setState(() => _busy = true);
    try {
      await _submitCore(whole: whole, ask: ask);
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  Future<void> _submitCore({required bool whole, bool ask = true}) async {
    final l = context.l;
    // 2026-11-02 (аудит №2, М3-06): то, что нужно после ответа сервера, берём до первого await — после закрытия экрана ref недоступен
    final ops = ref.read(opsRepoProvider);
    final shiftNotifier = ref.read(shiftProvider.notifier);
    final openShiftId = ref.read(shiftProvider).shift?.id; // 2026-12-18 (ответ сервера 18.12): возврат пишется в открытую смену кассира
    final api = ref.read(apiProvider);
    final session = ref.read(sessionProvider);
    final journal = _journal; // 2026-12-18 (ревью волны 2, п. 6): журнал и причина — до первого await (после закрытия экрана ref и поле недоступны)
    final reasonText = _reason.text.trim();
    final picks = _picked(whole: whole);
    if (picks.isEmpty) {
      if (whole) toast(context, l.returnNothingLeft, error: true);
      _aiSink.report(whole ? HandleOutcome.errorKey('h.retNothing') : HandleOutcome.clarifyKey('h.retNoPick'));
      return;
    }
    final amount = _amount(picks);
    final led = _ledger;
    if (led != null && led.total > 0 && led.remaining <= 0.004) {
      toast(context, l.returnNothingLeft, error: true);
      _aiSink.report(HandleOutcome.errorKey('h.retNothing'));
      return;
    }
    // 2026-12-18 (ревью волны 2, п. 5): по этому чеку уже есть возврат без связи, который ждёт отправки или не принят, — новый возврат по чеку не оформляем
    // (любой состав): сервер ещё не подтвердил прошлый, остаток чека неизвестен, деньги могли бы уйти дважды
    if (await ops.queuedReturnForSale(widget.saleId) != null) {
      if (!mounted) return;
      final msg = context.t5(
        'По этому чеку уже есть возврат, который ждёт отправки (или не принят). Новый возврат по чеку — после отправки: смотрите «Синхронизация». Деньги второй раз не выдавайте.',
        'Бул чек боюнча жөнөтүүнү күтүп жаткан (же кабыл алынбаган) кайтаруу бар. Жаңы кайтаруу — жөнөтүлгөндөн кийин: «Синхрондоштурууну» караңыз. Акчаны экинчи жолу бербеңиз.',
        'Bu chek bo\'yicha yuborilishini kutayotgan (yoki qabul qilinmagan) qaytarish bor. Yangi qaytarish — yuborilgandan keyin: «Sinxronlash» bo\'limiga qarang. Pulni ikkinchi marta bermang.',
        'This receipt already has a return waiting to be sent (or not accepted). A new return on it is possible after it is sent: see Sync. Do not pay the money out twice.',
        'Bu fişte gönderilmeyi bekleyen (veya kabul edilmeyen) bir iade var. Yeni iade, gönderildikten sonra: Eşitleme bölümüne bakın. Parayı iki kez vermeyin.',
      );
      toast(context, msg, error: true);
      _aiSink.report(HandleOutcome.error(msg));
      return;
    }
    final debtLeft = await _debtLeft;
    if (!mounted) return;
    final preview = computeRefundSplit(led, _method, amount, serverDebtLeft: debtLeft);
    // 2026-10-26 (голос-управление, В3б): от ИИ диалога «Вернуть?» нет — просьба в звонке и есть одобрение
    final ok = !ask
        ? true
        : await showDialog<bool>(
            context: context,
            builder: (c) => AlertDialog(
              title: Text('${l.returnTitle} №${widget.number}'),
              content: Text(_splitText(context, amount, preview)),
              actions: [
                TextButton(onPressed: () => Navigator.pop(c, false), child: Text(l.cancel)),
                FilledButton(onPressed: () => Navigator.pop(c, true), child: Text(whole ? l.returnAll : l.returnSelected)),
              ],
            ),
          );
    if (ok != true || !mounted) return;
    // Весь чек без прошлых возвратов — как раньше одним запросом; иначе строками (остатки строк).
    final untouched = _lines.every((x) => x.refundable >= x.qty - 1e-6);
    final send = whole && untouched ? const <(String, double)>[] : [for (final (i, q) in picks) (_lines[i].id, q)];
    final Map<String, dynamic> resp;
    try {
      // 2026-11-26 (проверка сфер, autoparts): «Подтверждать PIN» у компании — сервер отвечает 403 pin_required; PIN владельца/админа → повтор с X-Confirm-Token
      resp = await ops.returnSale(widget.saleId, send, askPin: () async => mounted ? ConfirmPin.ask(context, api) : null, shiftId: openShiftId);
      _aiPosted = amount;
    } on ReturnMaybeDone catch (d) {
      // 2026-11-06 (аудит №5, М7-05): по чеку уже есть возврат после прошлой попытки — новый НЕ отправлен, просим проверить возвраты
      final hm = '${d.at.hour.toString().padLeft(2, '0')}:${d.at.minute.toString().padLeft(2, '0')}';
      _aiSink.report(const HandleOutcome(ToolStatus.error, unknown: true));
      if (!mounted) return;
      await showDialog<void>(
        context: context,
        barrierDismissible: false,
        builder: (c) => AlertDialog(
          title: Text(c.l.returnMaybeDoneTitle),
          content: Text(c.l.returnMaybeDoneBody(hm, money(d.amount))),
          actions: [FilledButton(onPressed: () => Navigator.pop(c), child: Text(c.l.done))],
        ),
      );
      if (mounted) context.pop(false);
      return;
    } on ApiException catch (e) {
      // 2026-12-18 (аудит 18.12, волна 2): сервер не ответил — возврат сохраняется в очередь и уйдёт сам (тот же ключ идемпотентности)
      if (OpsRepository.returnQueueable(e)) {
        // 2026-12-18 (ревью волны 2, п. 3): у компании возврат с PIN — досылка из очереди без PIN всегда отказывает, без связи такой возврат не сохраняем
        if (await ops.returnNeedsPin()) {
          if (!mounted) {
            _aiSink.report(const HandleOutcome(ToolStatus.error, unknown: true));
            return;
          }
          final msg = context.t5(
            'Без связи возврат не оформить: у компании он подтверждается PIN. Дождитесь связи и повторите — деньги покупателю не выдавайте.',
            'Байланышсыз кайтарууну өткөрүү мүмкүн эмес: компанияда ал PIN менен ырасталат. Байланышты күтүп, кайра аракет кылыңыз — акчаны бербеңиз.',
            'Aloqasiz qaytarishni rasmiylashtirib bo\'lmaydi: kompaniyada u PIN bilan tasdiqlanadi. Aloqani kutib, qayta urining — pulni bermang.',
            'A return cannot be made without a connection: the company confirms returns with a PIN. Wait for the connection and try again — do not pay the money out.',
            'Bağlantı olmadan iade yapılamaz: şirkette iade PIN ile onaylanır. Bağlantıyı bekleyip tekrar deneyin — parayı vermeyin.',
          );
          toast(context, msg, error: true);
          _aiSink.report(HandleOutcome(ToolStatus.error, ask: msg, unknown: true));
          return;
        }
        await _saveOffline(ops, journal, l, reasonText, send, amount, preview, led, whole: whole, dialog: ask, shiftId: openShiftId);
        return;
      }
      if (mounted) toast(context, e.isPinRequired ? l.pinRequiredText : (e.isShiftClosedRefusal ? OpsRepository.shiftClosedText : e.message), error: true); // 2026-12-18 (ответ сервера 18.12): shift_closed — понятный текст
      // ответ не дошёл — возврат мог пройти; повтор пойдёт тем же ключом (OpsRepository._withKey) и второй раз не проведётся
      _aiSink.report(OpsRepository.outcomeUnknown(e) ? const HandleOutcome(ToolStatus.error, unknown: true) : HandleOutcome.error(e.message));
      return;
    }
    // Что записал сервер: меньше расчёта — берём его (денег ушло меньше); выдано по движениям денег — его цифра.
    final seen = {for (final r in led?.refunds ?? const <LedgerRefund>[]) ?r.serverDocId};
    // 2026-11-02 (аудит №2, М2-11; ответ Умара): выдачу наличных и сумму документа берём из ответа возврата (`refund.cash`, не
    // `debt_adjustment.reduced_by`); поиск по движениям денег в окне ±15 с — только если ответ их не дал.
    final rf = resp['refund'] is Map ? (resp['refund'] as Map).cast<String, dynamic>() : null;
    final respCash = rf != null && rf['cash'] != null ? num0(rf, 'cash') : null;
    final respDoc = rf == null ? null : (rf['amount'] != null ? num0(rf, 'amount') : (rf['total'] != null ? num0(rf, 'total') : null));
    var figures = (doc: respDoc, docId: rf == null ? null : str(rf, 'id'), cashOut: respCash);
    if (respCash == null) {
      final f = await ops.serverReturnFigures(widget.saleId, seen);
      figures = (doc: respDoc ?? f.doc, docId: figures.docId ?? f.docId, cashOut: f.cashOut);
    }
    var finalAmount = amount;
    if (figures.doc != null && figures.doc! < amount - 0.009) finalAmount = roundMoney(figures.doc!);
    final split = computeRefundSplit(led, _method, finalAmount, cashOut: figures.cashOut, serverDebtLeft: debtLeft);
    if (led != null) {
      await _journal.addRefund(
        widget.saleId,
        LedgerRefund(
          at: DateTime.now(),
          amount: finalAmount,
          cash: split.cash,
          nonCash: split.nonCash,
          debtReduced: split.debtReduced,
          serverAmount: figures.doc,
          serverDocId: figures.docId,
        ),
      );
    }
    final reason = _reason.text.trim();
    Audit.log(
      'return',
      '${l.auditReturn} №${widget.number} · ${whole ? l.returnAll : l.returnSelected}${reason.isEmpty ? '' : ' · $reason'}',
      amount: -split.money,
    );
    shiftNotifier.refresh();
    _aiSink.report(HandleOutcome.ok({'amount': finalAmount}));
    if (!mounted) return;
    // 2026-10-26 (живой аудит, П5): каждый денежный шаг оставляет документ — документ возврата с печатью, PDF и отправкой.
    final doc = returnDoc(
      l,
      session,
      number: widget.number,
      items: [for (final (i, q) in picks) (_lines[i].name, q)],
      splitLines: _splitText(context, finalAmount, split).split('\n'),
      reason: reason,
    );
    await Navigator.of(context).push(MaterialPageRoute<void>(builder: (_) => TapeDocScreen(doc: doc, title: l.returnDone, subtitle: '${l.check} №${widget.number}')));
    if (mounted) context.pop(true);
  }

  /// 2026-12-18 (аудит 18.12, волна 2): сервер не ответил — возврат кладётся в очередь (kind 'return') с тем же ключом идемпотентности, что у онлайн-попытки,
  /// и уходит сам при связи (SyncService). Деньги покупателю кассир выдаёт по подсказке на экране; журнал возвратов чека сразу учитывает сумму,
  /// чтобы тот же чек не вернули сверх оплаченного. 4xx при досылке — запись «Не принято» на экране «Синхронизация».
  /// 2026-12-18 (ревью волны 2, пп. 6–7): всё нужное ([journal], [l], [reason]) передано снаружи, до первого await, — экран мог закрыться, а возврат
  /// всё равно ставится в очередь, не теряется молча. Сначала журнал чека (ключ известен заранее), потом очередь: не записалась очередь — журнал откатывается,
  /// и «в очереди, но деньги не выданы» не бывает.
  Future<void> _saveOffline(
    OpsRepository ops,
    ReturnLedger journal,
    AppLocalizations l,
    String reason,
    List<(String, double)> send,
    double amount,
    RefundSplit preview,
    LedgerEntry? led, {
    required bool whole,
    required bool dialog,
    String? shiftId,
  }) async {
    final saleId = widget.saleId;
    final number = widget.number;
    final key = await ops.pendingKey('return', OpsRepository.returnSig(saleId, send));
    var ledgered = false;
    try {
      if (led != null) {
        await journal.addRefund(saleId, LedgerRefund(at: DateTime.now(), amount: amount, cash: preview.cash, nonCash: preview.nonCash, debtReduced: preview.debtReduced, queueKey: key));
        ledgered = true;
      }
      await ops.queueReturn(saleId, send, number: number, amount: amount, reason: reason, shiftId: shiftId);
    } catch (e) {
      // возврат НЕ сохранён (ошибка базы): кассир видит это и деньги не выдаёт; запись журнала чека, если успела появиться, снимается
      Audit.log('error', 'возврат без связи не сохранён: $e');
      if (ledgered) await journal.removeQueued(saleId, key);
      if (mounted) toast(context, e is ApiException ? e.message : '$e', error: true);
      _aiSink.report(const HandleOutcome(ToolStatus.error, unknown: true));
      return;
    }
    Audit.log('return', '${l.auditReturn} №$number · ${whole ? l.returnAll : l.returnSelected}${reason.isEmpty ? '' : ' · $reason'} · offline', amount: -preview.money);
    _aiSink.report(HandleOutcome.ok({'amount': amount, 'queued': true}));
    if (!mounted) return;
    // по просьбе в звонке (Нур Советник, `ask` = false) диалога нет — ответ уже в итоге ручки, экран просто закрывается
    if (dialog) {
      await showDialog<void>(
      context: context,
      barrierDismissible: false,
      builder: (c) => AlertDialog(
        title: Text(
          c.t5(
            'Возврат сохранён, отправится при связи',
            'Кайтаруу сакталды, байланыш болгондо жөнөтүлөт',
            'Qaytarish saqlandi, aloqa paydo bo\'lganda yuboriladi',
            'Return saved, it will be sent when the connection is back',
            'İade kaydedildi, bağlantı gelince gönderilecek',
          ),
        ),
        content: Text(
          '${c.t5(
            'Нет связи с сервером. Возврат уйдёт сам — следите в разделе «Синхронизация».',
            'Серверге байланыш жок. Кайтаруу өзү жөнөтүлөт — «Синхрондоштуруу» бөлүмүн көзөмөлдөңүз.',
            'Server bilan aloqa yo\'q. Qaytarish o\'zi yuboriladi — «Sinxronlash» bo\'limini kuzating.',
            'No connection to the server. The return will go out by itself — follow it in the Sync section.',
            'Sunucuya bağlantı yok. İade kendiliğinden gönderilir — Eşitleme bölümünden izleyin.',
          )}\n\n${_splitText(c, amount, preview)}',
        ),
        actions: [FilledButton(onPressed: () => Navigator.pop(c), child: Text(c.l.done))],
      ),
      );
    }
    if (mounted) context.pop(true);
  }

  @override
  Widget build(BuildContext context) {
    final l = context.l;
    final pal = context.pal;
    final picks = _picked(whole: false);
    final sum = _ready ? _amount(picks) : 0.0;
    final led = _ledger;
    return Scaffold(
      appBar: ScreenTitle(l.returnTitle, subtitle: '${l.check} №${widget.number}'),
      body: !_ready
          ? const Center(child: CircularProgressIndicator())
          : ListView(
              padding: EdgeInsets.fromLTRB(16, 16, 16, 24 + MediaQuery.paddingOf(context).bottom),
              children: [
                if (led != null && led.total > 0)
                  Padding(
                    padding: const EdgeInsets.only(bottom: 10),
                    child: Text(l.returnPaidInfo(money(led.total), money(led.refunded)), style: TextStyle(color: pal.textSoft, fontSize: 12.5)),
                  ),
                // 2026-11-01 (ответ Умара): итог чека после возвратов — net_total сервера (чек после возврата сам не меняется)
                if (widget.sale['net_total'] != null && num0(widget.sale, 'refunded_total') > 0)
                  Padding(
                    padding: const EdgeInsets.only(bottom: 10),
                    child: Text(l.returnNetTotal(money(num0(widget.sale, 'net_total'))), style: TextStyle(color: pal.textSoft, fontSize: 12.5)),
                  ),
                for (var i = 0; i < _lines.length; i++)
                  Padding(
                    padding: const EdgeInsets.only(bottom: 6),
                    child: Panel(
                      padding: const EdgeInsets.symmetric(horizontal: 12, vertical: 8),
                      child: Row(
                        children: [
                          Expanded(
                            child: Column(
                              crossAxisAlignment: CrossAxisAlignment.start,
                              children: [
                                Text(_lines[i].name, style: const TextStyle(fontWeight: FontWeight.w700)),
                                Text(
                                  '${qtyText(_lines[i].qty)} × ${money(_lines[i].price)} = ${money(_lines[i].total)}',
                                  style: TextStyle(fontSize: 12, color: pal.textSoft),
                                ),
                                if (_lines[i].refundable < _lines[i].qty - 1e-6)
                                  Text(
                                    l.returnedQty(qtyText(_lines[i].qty - _lines[i].refundable)),
                                    style: TextStyle(fontSize: 12, color: context.pal.warn, fontWeight: FontWeight.w700),
                                  ),
                              ],
                            ),
                          ),
                          IconButton.outlined(
                            onPressed: _pick[i] <= 0 ? null : () => setState(() => _pick[i] = (_pick[i] - 1).clamp(0, _lines[i].refundable).toDouble()),
                            icon: const Icon(Icons.remove),
                          ),
                          SizedBox(
                            width: 40,
                            child: Text(
                              qtyText(_pick[i]),
                              textAlign: TextAlign.center,
                              style: const TextStyle(fontWeight: FontWeight.w800),
                            ),
                          ),
                          IconButton.filled(
                            style: IconButton.styleFrom(backgroundColor: context.pal.action),
                            onPressed: _pick[i] >= _lines[i].refundable - 1e-6
                                ? null
                                : () => setState(() {
                                    // весовая строка — остаток целиком, штучная — по одной
                                    final left = _lines[i].refundable - _pick[i];
                                    _pick[i] = (_pick[i] + (left < 1 ? left : 1)).clamp(0, _lines[i].refundable).toDouble();
                                  }),
                            icon: Icon(Icons.add, color: context.pal.onAction),
                          ),
                        ],
                      ),
                    ),
                  ),
                const SizedBox(height: 8),
                FieldLabel(l.returnReasonTitle),
                Wrap(
                  spacing: 6,
                  children: [
                    for (final r in [l.returnReasonDefect, l.returnReasonNotFit, l.returnReasonCashier])
                      ChoiceChip(label: Text(r), selected: _reason.text == r, onSelected: (_) => setState(() => _reason.text = r)),
                  ],
                ),
                const SizedBox(height: 6),
                TextField(controller: _reason, onChanged: (_) => setState(() {})),
                const SizedBox(height: 12),
                Text('${l.returnToCustomer}: ${money(sum)} ${l.som}', style: const TextStyle(fontSize: 18, fontWeight: FontWeight.w800)),
                // 2026-11-29 (сервер сам возвращает списанные и снимает начисленные баллы при возврате): подсказка по bonus_return_preview продажи, если сервер его прислал
                if (bonusReturnPreview(widget.sale, sum) case final b?) ...[
                  if (b.back > 0) Text(l.retBonusBack(qtyText(b.back)), key: const Key('retBonusBack'), style: TextStyle(color: pal.success, fontWeight: FontWeight.w700)),
                  if (b.revert > 0) Text(l.retBonusRevert(qtyText(b.revert)), key: const Key('retBonusRevert'), style: TextStyle(color: pal.textSoft, fontSize: 12.5)),
                ],
                const SizedBox(height: 12),
                FilledButton(onPressed: _busy || sum <= 0 ? null : () => _submit(whole: false), child: Text(l.returnSelected)),
                const SizedBox(height: 8),
                OutlinedButton(key: const Key('returnAllBtn'), onPressed: _busy || _lines.every((x) => x.refundable <= 0) ? null : () => _submit(whole: true), child: Text(l.returnAll)), // 2026-11-05 (E2E)
              ],
            ),
    );
  }
}

/// 2026-10-26 (живой аудит, П5): ошибка загрузки с «Повторить». [compact] — полоса над списком, когда показан последний
/// сохранённый список; иначе — по центру экрана вместо списка.
class _RetryBox extends StatelessWidget {
  final String message;
  final VoidCallback onRetry;
  final bool compact;
  const _RetryBox({required this.message, required this.onRetry, this.compact = false});

  @override
  Widget build(BuildContext context) {
    final l = context.l;
    final pal = context.pal;
    final retry = OutlinedButton.icon(
      style: OutlinedButton.styleFrom(minimumSize: const Size(0, 48)),
      onPressed: onRetry,
      icon: const Icon(Icons.refresh_rounded),
      label: Text(l.retry),
    );
    if (compact) {
      return Container(
        padding: const EdgeInsets.fromLTRB(12, 8, 8, 8),
        decoration: BoxDecoration(color: pal.warnSoft, borderRadius: BorderRadius.circular(12)),
        child: Row(
          children: [
            Icon(Icons.wifi_off_rounded, color: pal.warn, size: 18),
            const SizedBox(width: 8),
            Expanded(child: Text(message, style: TextStyle(color: pal.warn, fontSize: 12.5))),
            TextButton(onPressed: onRetry, child: Text(l.retry)),
          ],
        ),
      );
    }
    return Center(
      child: Padding(
        padding: const EdgeInsets.all(24),
        child: Column(
          mainAxisSize: MainAxisSize.min,
          children: [
            Text(message, textAlign: TextAlign.center, style: TextStyle(color: pal.danger)),
            const SizedBox(height: 12),
            retry,
          ],
        ),
      ),
    );
  }
}

/// Крупная строка «Принято N, остаток M» над квитанцией.
class _AcceptedBanner extends StatelessWidget {
  final String text;
  const _AcceptedBanner(this.text);

  @override
  Widget build(BuildContext context) {
    final pal = context.pal;
    return Container(
      padding: const EdgeInsets.all(16),
      decoration: BoxDecoration(color: pal.successSoft, borderRadius: BorderRadius.circular(14)),
      child: Row(
        children: [
          Icon(Icons.check_circle_rounded, color: pal.success),
          const SizedBox(width: 10),
          Expanded(child: Text(text, style: TextStyle(color: pal.success, fontWeight: FontWeight.w800, fontSize: 16))),
        ],
      ),
    );
  }
}

/// 2026-10-29 (инфографика, спека Fable): «Кто должен больше всех» — доля трёх крупнейших в общем долге, полоса и топ-5.
class _DebtConcentration extends StatelessWidget {
  final List<Debtor> rows;
  const _DebtConcentration(this.rows);
  @override
  Widget build(BuildContext context) {
    final l = context.l;
    final pal = context.pal;
    final total = rows.fold<double>(0, (a, d) => a + d.debt);
    final share = concentration([for (final d in rows) d.debt]);
    final top = topShares([for (final d in rows) (d.name.isEmpty ? d.phone : d.name, d.debt)], n: 5);
    final colors = ChartColors.assign([for (final r in top) r.key]);
    if (top.isEmpty) return const SizedBox.shrink();
    return InfoCard(
      title: l.infDebtConcTitle,
      subtitle: l.som,
      how: l.infHowDebts,
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          Text(l.infDebtConcLine(percentText(share, 1).replaceAll(' %', '')), style: const TextStyle(fontSize: 13, fontWeight: FontWeight.w600)),
          const SizedBox(height: 8),
          Semantics(
            container: true,
            label: '${l.infDebtConcLine(percentText(share, 1).replaceAll(' %', ''))}; ${l.debtorsTotal}: ${money(total)} ${l.som}',
            child: InfoProgressBar(value: share, max: 1, color: pal.danger),
          ),
          const SizedBox(height: 10),
          TopBars(rows: [for (var i = 0; i < top.length; i++) TopBarRow(top[i].key, top[i].value, colors[i])], unit: l.som),
          const SizedBox(height: 8),
          InfoNote(l.infDebtAgeNote),
        ],
      ),
    );
  }
}

/// 2026-11-29 (сервер считает баллы при возврате сам; GET pos/sales/{id}/ → bonus_return_preview: bonus_return_left, bonus_revert_left,
/// bonus_return_per_som, bonus_revert_per_som): сколько баллов примерно вернётся клиенту (списанные при покупке) и сколько начисленных снимется
/// при возврате на [sum] сом. Телефон баллы сам не возвращает и не снимает. Поля нет или всё по нулям — null (подсказки нет).
({double back, double revert})? bonusReturnPreview(Map<String, dynamic>? sale, double sum) {
  final p = sale?['bonus_return_preview'];
  if (p is! Map || sum <= 0) return null;
  final m = p.cast<String, dynamic>();
  double part(String perKey, String leftKey) {
    final v = num0(m, perKey) * sum;
    final left = num0(m, leftKey);
    final r = v > left ? left : v;
    return r <= 0 ? 0 : (r * 100).roundToDouble() / 100;
  }

  final back = part('bonus_return_per_som', 'bonus_return_left');
  final revert = part('bonus_revert_per_som', 'bonus_revert_left');
  return back <= 0 && revert <= 0 ? null : (back: back, revert: revert);
}

/// 2026-12-11 (смешанная оплата долга, как PayMixedAsync кассы): общая сумма [total] = наличные + безнал. Безнал — больше 0 и меньше общей суммы,
/// общая сумма — не больше долга. Части считаются до копеек: наличные = общая − безнал. null — ввод неверный.
({double cash, double non})? debtMixedSplit(double total, double nonCash, double debt) {
  final t = (total * 100).round();
  final n = (nonCash * 100).round();
  if (t <= 0 || n <= 0 || n >= t) return null;
  if (t > (debt * 100).round()) return null;
  return (cash: (t - n) / 100, non: n / 100);
}
