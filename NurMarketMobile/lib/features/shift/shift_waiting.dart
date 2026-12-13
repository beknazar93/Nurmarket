import 'dart:async' show unawaited;

import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../core/providers.dart';
import '../../core/util/ui.dart';
import '../home/home_screen.dart' show openShiftFlow;

// 2026-12-11 (аудит 11.12, блокеры №1–№2): чеки из очереди, на которые сервер ответил «смена закрыта», ждут смену. Здесь — общие
// окна и плашка: «Смена закрыта сервером» + «Открыть смену», счётчик ждущих чеков и явное решение кассира «Отправить в текущую смену».

/// Кассир подтверждает: ждущие чеки уходят в текущую смену (поле `shift` у них убирается, сервер отнесёт чек по времени продажи или к открытой
/// смене). Чеки «в долг» остаются ждать. true — после отправки ждущих чеков не осталось.
Future<bool> offerShiftWaitingRelease(BuildContext context, WidgetRef ref) async {
  final sync = ref.read(syncProvider);
  final n = sync.plainWaitingCount; // 2026-12-11 (У-1): чеки «в долг» решаются отдельно ([offerDebtDecision])
  if (n <= 0) return true;
  final l = context.l;
  final go = await showDialog<bool>(
    context: context,
    builder: (c) => AlertDialog(
      title: Text(l.shiftWaitReleaseTitle),
      content: Text(l.shiftWaitReleaseBody(n)),
      actions: [
        TextButton(key: const Key('shiftWaitReleaseCancel'), onPressed: () => Navigator.pop(c, false), child: Text(l.cancel)),
        FilledButton(key: const Key('shiftWaitReleaseOk'), onPressed: () => Navigator.pop(c, true), child: Text(l.shiftWaitReleaseOk)),
      ],
    ),
  );
  if (go != true) return false;
  final r = await sync.releaseShiftWaiting();
  await sync.runQueue();
  if (context.mounted && r.heldDebt > 0) toast(context, l.shiftWaitDebtHeld(r.heldDebt), error: true);
  return sync.plainWaitingCount == 0;
}

/// 2026-12-11 (аудит раунда 4, У-1): продажи «в долг», которые сервер не принял в закрытую смену. Автоматически не уходят. Кассир сам выбирает:
/// «Отправить в текущую смену» (после подтверждения) или «Снять» (с предупреждением, что долг клиента не запишется). true — после решения ждущих долгов нет.
Future<bool> offerDebtDecision(BuildContext context, WidgetRef ref) async {
  final sync = ref.read(syncProvider);
  final n = sync.debtWaitingCount;
  if (n <= 0) return true;
  final l = context.l;
  final pick = await showDialog<String>(
    context: context,
    builder: (c) => AlertDialog(
      title: Text(l.shiftWaitDebtTitle),
      content: Text(l.shiftWaitDebtBody(n)),
      actions: [
        TextButton(key: const Key('debtWaitCancel'), onPressed: () => Navigator.pop(c), child: Text(l.cancel)),
        TextButton(key: const Key('debtWaitDrop'), onPressed: () => Navigator.pop(c, 'drop'), child: Text(l.shiftWaitDebtDrop, style: TextStyle(color: c.pal.danger))),
        FilledButton(key: const Key('debtWaitSend'), onPressed: () => Navigator.pop(c, 'send'), child: Text(l.shiftWaitDebtSend)),
      ],
    ),
  );
  if (pick == null || !context.mounted) return false;
  if (pick == 'drop') {
    // «Снять» — необратимо, и долг клиента не запишется: второе, отдельное подтверждение. Предоплата, если была, остаётся в ящике — сказано прямо.
    final prepay = await sync.waitingDebtPrepayment();
    if (!context.mounted) return false;
    final sure = await showDialog<bool>(
      context: context,
      builder: (c) => AlertDialog(
        content: Text([l.shiftWaitDebtDropAsk(n), if (prepay > 0.004) l.shiftWaitDebtDropPrepay(money(prepay))].join('\n\n')),
        actions: [
          TextButton(key: const Key('debtWaitDropCancel'), onPressed: () => Navigator.pop(c, false), child: Text(l.cancel)),
          FilledButton(
            key: const Key('debtWaitDropOk'),
            style: FilledButton.styleFrom(backgroundColor: c.pal.danger, foregroundColor: Colors.white, minimumSize: const Size(110, 48)),
            onPressed: () => Navigator.pop(c, true),
            child: Text(l.shiftWaitDebtDropOk),
          ),
        ],
      ),
    );
    if (sure != true) return false;
    await sync.dropWaitingDebt();
  } else {
    // 2026-12-11 (ревью денег, п. 7): как у обычных чеков — долг уходит в ОТКРЫТУЮ смену, поэтому сначала смена должна быть открыта
    if (!ref.read(shiftProvider).isOpen) {
      await openShiftFlow(context, ref);
      if (!context.mounted) return false;
      if (!ref.read(shiftProvider).isOpen) {
        toast(context, l.shiftWaitDebtNeedShift, error: true);
        return false;
      }
    }
    // 2026-12-11 (ревью денег, п. 5): пока идёт отправка — окно «Отправляется…» (закрыть нельзя), потом результат
    final nav = Navigator.of(context, rootNavigator: true);
    unawaited(
      showDialog<void>(
        context: context,
        barrierDismissible: false,
        builder: (c) => PopScope(
          canPop: false,
          child: AlertDialog(
            key: const Key('debtWaitSending'),
            content: Row(
              children: [
                const SizedBox(width: 24, height: 24, child: CircularProgressIndicator(strokeWidth: 2.5)),
                const SizedBox(width: 16),
                Expanded(child: Text(l.shiftWaitDebtSending)),
              ],
            ),
          ),
        ),
      ),
    );
    try {
      await sync.releaseWaitingDebt();
      await sync.runQueue();
    } finally {
      if (nav.canPop()) nav.pop();
    }
    if (context.mounted) {
      toast(context, sync.debtWaitingCount == 0 ? l.shiftWaitDebtSendDone : l.shiftWaitDebtSendStill(sync.debtWaitingCount), error: sync.debtWaitingCount > 0);
    }
  }
  return sync.debtWaitingCount == 0;
}

/// Плашка «N чеков ждут смену» (по счётчику очереди) с кнопкой действия. Нет ждущих чеков — ничего не рисует.
class ShiftWaitingBar extends ConsumerWidget {
  final EdgeInsetsGeometry margin;
  const ShiftWaitingBar({super.key, this.margin = const EdgeInsets.fromLTRB(16, 10, 16, 0)});

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final sync = ref.watch(syncProvider);
    // 2026-12-11 (У-1): общий счёт ждущих смену чеков и отдельный счёт «в долг» — обычные чеки и долги решаются разными кнопками
    return ListenableBuilder(
      listenable: Listenable.merge([sync.shiftWaiting, sync.debtWaiting]),
      builder: (context, _) {
        final total = sync.shiftWaiting.value;
        final debts = sync.debtWaiting.value;
        final n = sync.plainWaitingCount;
        if (total <= 0 && debts <= 0) return const SizedBox.shrink();
        final open = ref.watch(shiftProvider).isOpen;
        return Column(
          mainAxisSize: MainAxisSize.min,
          children: [
            if (n > 0) _plainBar(context, ref, n, open),
            if (debts > 0) _debtBar(context, ref, debts),
          ],
        );
      },
    );
  }

  Widget _debtBar(BuildContext context, WidgetRef ref, int n) {
    final l = context.l;
    final pal = context.pal;
    return Padding(
      key: const Key('shiftWaitingDebtBar'),
      padding: margin,
      child: Container(
        width: double.infinity,
        padding: const EdgeInsets.all(12),
        decoration: BoxDecoration(color: pal.warnSoft, borderRadius: BorderRadius.circular(12)),
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            Row(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Icon(Icons.account_balance_wallet_outlined, color: pal.warn, size: 18),
                const SizedBox(width: 8),
                Expanded(child: Text(l.shiftWaitDebtBar(n), style: TextStyle(color: pal.warn, fontSize: 12.5, fontWeight: FontWeight.w700))),
              ],
            ),
            const SizedBox(height: 6),
            Align(
              alignment: Alignment.centerLeft,
              child: TextButton(key: const Key('shiftWaitingDebtAction'), onPressed: () => offerDebtDecision(context, ref), child: Text(l.shiftWaitDebtDecide)),
            ),
          ],
        ),
      ),
    );
  }

  Widget _plainBar(BuildContext context, WidgetRef ref, int n, bool open) {
    final l = context.l;
    final pal = context.pal;
    return Padding(
      key: const Key('shiftWaitingBar'),
      padding: margin,
      child: Container(
        width: double.infinity,
        padding: const EdgeInsets.all(12),
        decoration: BoxDecoration(color: pal.warnSoft, borderRadius: BorderRadius.circular(12)),
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            Row(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Icon(Icons.hourglass_bottom_rounded, color: pal.warn, size: 18),
                const SizedBox(width: 8),
                Expanded(
                  child: Text(l.shiftWaitBar(n), style: TextStyle(color: pal.warn, fontSize: 12.5, fontWeight: FontWeight.w700)),
                ),
              ],
            ),
            const SizedBox(height: 6),
            Align(
              alignment: Alignment.centerLeft,
              child: TextButton(
                key: const Key('shiftWaitingAction'),
                onPressed: () async {
                  if (!open) {
                    await openShiftFlow(context, ref);
                    if (!context.mounted || !ref.read(shiftProvider).isOpen) return;
                  }
                  await offerShiftWaitingRelease(context, ref);
                },
                child: Text(open ? l.shiftWaitReleaseOk : l.openShift),
              ),
            ),
          ],
        ),
      ),
    );
  }
}
