import 'dart:async';

import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';

import '../../core/api/session_store.dart';
import '../../core/providers.dart';
import '../../core/theme/tokens.dart';
import '../../core/util/access.dart';
import '../../core/util/audit.dart';
import '../../core/util/ui.dart';
import '../payment/coupons.dart';
import '../payment/quick_pay_preset.dart';
import '../payment/sales_repository.dart' show PayMethod;
import '../sale/cart.dart';
import '../sale/sale_screen.dart' show allowReduceQty, askDiscount, clearCartAudited, removeCartLineAudited;
import '../simple/simple_sale_screen.dart' show ensureShift;
import '../marketplace/paid_tool_ui.dart';

/// 2026-12-13 (режим кассы, пакет А, ТЗ 4.1): правая колонка «чек» — строки, купон/скидка, итог крупно, «Оплатить N сом» (≥ 72 dp) и ряд быстрых кнопок
/// оплаты. Деньги не считаются здесь: оплата — тот же `PaymentScreen` (`context.push('/pay', extra: QuickPayPreset)`), итог — `effectiveCartProvider`.

/// Что видно в строке чека: сама строка и поля, которые правятся на месте — не изменились, строка не перестраивается.
(int, double, double, double, bool) _rowSig(CartLine l) => (identityHashCode(l), l.qty, l.price, l.discount, l.wholesale);

bool _payBusy = false;
Timer? _payBusyTimer;

/// Открыть оплату. [preset] null — обычный экран оплаты (способ выбирают там); иначе быстрая кнопка (смена открывается при необходимости).
/// Повторное нажатие в первые 800 мс не открывает второй экран оплаты.
Future<void> terminalPay(BuildContext context, WidgetRef ref, [QuickPayPreset? preset]) async {
  if (_payBusy) return;
  final cart = ref.read(cartProvider);
  if (cart.isEmpty || ref.read(cartProvider.notifier).frozen) return;
  _payBusy = true;
  var pushed = false;
  try {
    if (preset != null && (!await ensureShift(context, ref) || !context.mounted)) return;
    if (!context.mounted) return;
    pushed = true;
    unawaited(context.push('/pay', extra: preset));
    _payBusyTimer?.cancel();
    _payBusyTimer = Timer(const Duration(milliseconds: 800), () => _payBusy = false);
  } finally {
    if (!pushed) _payBusy = false;
  }
}

/// «Отложить»: чек уходит в отложенные на этом телефоне, касса свободна (как в обычной продаже).
Future<void> terminalHold(BuildContext context, WidgetRef ref) async {
  final l = context.l;
  if (ref.read(cartProvider).isEmpty || ref.read(cartProvider.notifier).frozen) return;
  if (!await ensureToolOpen(context, PaidTool.parkedReceipts)) return; // 2026-12-13: новый отложенный чек — модуль «Долги Pro», как на кассе
  if (!context.mounted) return;
  final note = TextEditingController();
  final ok = await showDialog<bool>(
    context: context,
    builder: (c) => AlertDialog(
      title: Text(l.holdCheck),
      content: TextField(controller: note, decoration: InputDecoration(hintText: l.holdNote)),
      actions: [
        TextButton(onPressed: () => Navigator.pop(c, false), child: Text(l.cancel)),
        FilledButton(style: FilledButton.styleFrom(minimumSize: const Size(96, 48)), onPressed: () => Navigator.pop(c, true), child: Text(l.holdCheck)),
      ],
    ),
  );
  final text = note.text.trim();
  note.dispose();
  if (ok != true || !context.mounted) return;
  await ref.read(opsRepoProvider).hold(ref.read(cartProvider), text);
  ref.read(cartProvider.notifier).clear();
  if (context.mounted) toast(context, l.holdCheck);
}

/// Скидка на весь чек (то же окно и право, что в обычной продаже).
Future<void> terminalOrderDiscount(BuildContext context, WidgetRef ref) async {
  final l = context.l;
  if (!checkAccess(context, ref, Session.discount)) return;
  final state = ref.read(cartProvider);
  final base = state.subtotal - state.lineDiscounts;
  final d = await askDiscount(context, title: l.orderDiscount, base: base, percent: state.orderDiscountPercent, sum: state.orderDiscountSum);
  if (d == null) return;
  ref.read(couponProvider.notifier).drop(); // ручная скидка на чек заменяет купон (сервер считает одну)
  ref.read(cartProvider.notifier).setOrderDiscount(percent: d.percent, sum: d.sum);
  Audit.log('discount', '${l.orderDiscount}: ${d.percent > 0 ? '${qtyText(d.percent)} %' : '${money(d.sum)} ${l.som}'}', amount: ref.read(cartProvider).orderDiscount);
}

class TerminalCheckPanel extends ConsumerWidget {
  const TerminalCheckPanel({super.key});

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final l = context.l;
    final p = context.pal;
    final cart = ref.watch(effectiveCartProvider);
    final coupon = ref.watch(couponProvider);
    final ctrl = ref.read(cartProvider.notifier);
    final wholesale = ctrl.wholesaleMode;

    Widget quick(Key key, IconData icon, String label, VoidCallback? onTap, {Color? color}) => Expanded(
      child: Material(
        color: p.panel,
        shape: RoundedRectangleBorder(borderRadius: BorderRadius.circular(T.radiusButton), side: BorderSide(color: p.border)),
        child: InkWell(
          key: key,
          customBorder: RoundedRectangleBorder(borderRadius: BorderRadius.circular(T.radiusButton)),
          onTap: onTap,
          child: ConstrainedBox(
            constraints: const BoxConstraints(minHeight: 52),
            child: Padding(
              padding: const EdgeInsets.symmetric(horizontal: 6, vertical: 4),
              child: Row(
                mainAxisAlignment: MainAxisAlignment.center,
                children: [
                  Icon(icon, size: 20, color: onTap == null ? p.textSoft.withValues(alpha: .5) : (color ?? p.text)),
                  const SizedBox(width: 6),
                  Flexible(
                    child: Text(
                      label,
                      maxLines: 2,
                      overflow: TextOverflow.ellipsis,
                      style: TextStyle(fontSize: 12.5, fontWeight: FontWeight.w700, height: 1.1, color: onTap == null ? p.textSoft.withValues(alpha: .6) : (color ?? p.text)),
                    ),
                  ),
                ],
              ),
            ),
          ),
        ),
      ),
    );

    final empty = cart.isEmpty;
    return Container(
      key: const Key('terminalCheckPanel'),
      color: p.window,
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          Padding(
            padding: const EdgeInsets.fromLTRB(12, 8, 4, 4),
            child: Row(
              children: [
                Expanded(
                  child: Wrap(
                    spacing: 8,
                    crossAxisAlignment: WrapCrossAlignment.center,
                    children: [
                      Text(l.inCheck, style: const TextStyle(fontWeight: FontWeight.w800, fontSize: 16)),
                      Text(l.positions(cart.count), style: TextStyle(color: p.textSoft, fontSize: 12.5)),
                    ],
                  ),
                ),
                // «Розница / Опт»: сжимается по ширине, а не вылезает (длинные подписи ky/uz, крупный шрифт)
                Flexible(
                  child: FittedBox(
                    fit: BoxFit.scaleDown,
                    child: SegmentedButton<bool>(
                      key: const Key('terminalWholesale'),
                      showSelectedIcon: false,
                      style: const ButtonStyle(minimumSize: WidgetStatePropertyAll(Size(0, 44)), tapTargetSize: MaterialTapTargetSize.padded),
                      segments: [
                        ButtonSegment(value: false, label: Text(l.retail)),
                        ButtonSegment(value: true, label: Text(l.wholesale)),
                      ],
                      selected: {wholesale},
                      onSelectionChanged: (v) {
                        ctrl.setWholesaleMode(v.first);
                        if (v.first) {
                          final any = cart.lines.any((x) => x.canWholesale);
                          toast(context, cart.lines.isEmpty || any ? l.wholesaleOn : l.wholesaleNone, error: !(cart.lines.isEmpty || any));
                        }
                      },
                    ),
                  ),
                ),
                PopupMenuButton<String>(
                  key: const Key('terminalCheckMenu'),
                  icon: const Icon(Icons.more_vert_rounded),
                  onSelected: (v) async {
                    switch (v) {
                      case 'discount':
                        await terminalOrderDiscount(context, ref);
                      case 'coupon':
                        final code = await askCouponCode(context);
                        if (code != null && code.trim().isNotEmpty && context.mounted) await applyCouponCode(context, ref, code);
                      case 'custom':
                        final price = await askNumber(context, title: l.extraService, hint: l.price);
                        if (price != null && price > 0) ctrl.addCustom(l.extraService, price, 1);
                      case 'held':
                        context.push('/held');
                    }
                  },
                  itemBuilder: (c) => [
                    PopupMenuItem(value: 'discount', child: Text(l.orderDiscount)),
                    PopupMenuItem(value: 'coupon', enabled: !empty, child: Text(l.couponMenu)),
                    PopupMenuItem(value: 'custom', child: Text(l.extraService)),
                    PopupMenuItem(value: 'held', child: Text(l.heldChecks)),
                  ],
                ),
              ],
            ),
          ),
          Expanded(
            child: empty
                ? Center(
                    child: Padding(
                      padding: const EdgeInsets.symmetric(horizontal: 24),
                      child: Column(
                        mainAxisSize: MainAxisSize.min,
                        children: [
                          Icon(Icons.shopping_cart_outlined, size: 36, color: p.textSoft),
                          const SizedBox(height: 6),
                          Text(l.cartEmptyHint, textAlign: TextAlign.center, style: TextStyle(color: p.textSoft, height: 1.35)),
                        ],
                      ),
                    ),
                  )
                : ListView.builder(
                    key: const Key('terminalCheckList'),
                    padding: const EdgeInsets.only(bottom: 4),
                    itemCount: cart.lines.length,
                    itemBuilder: (c, i) => TerminalCartRow(key: ValueKey(i), index: i),
                  ),
          ),
          if (coupon != null)
            Padding(
              padding: const EdgeInsets.fromLTRB(12, 0, 4, 0),
              child: Row(
                key: const Key('terminalCouponRow'),
                children: [
                  Icon(Icons.confirmation_number_outlined, size: 20, color: p.success),
                  const SizedBox(width: 8),
                  Expanded(child: Text(couponLineText(l, coupon, ref.read(cartProvider)), style: TextStyle(color: p.success, fontWeight: FontWeight.w700, fontSize: 13))),
                  IconButton(
                    tooltip: l.couponRemove,
                    constraints: const BoxConstraints(minWidth: 48, minHeight: 48),
                    onPressed: ctrl.frozen ? null : () => ref.read(couponProvider.notifier).drop(),
                    icon: const Icon(Icons.close_rounded),
                  ),
                ],
              ),
            )
          else if (cart.orderDiscount > 0)
            Padding(
              padding: const EdgeInsets.fromLTRB(12, 0, 12, 4),
              child: Row(
                children: [
                  Expanded(child: Text(l.orderDiscount, style: TextStyle(color: p.textSoft, fontSize: 13))),
                  Text('−${money(cart.orderDiscount)} ${l.som}', style: TextStyle(color: p.success, fontWeight: FontWeight.w700, fontSize: 13)),
                ],
              ),
            ),
          Container(
            padding: const EdgeInsets.fromLTRB(12, 8, 12, 10),
            decoration: BoxDecoration(
              color: p.panel,
              border: Border(top: BorderSide(color: p.border)),
            ),
            child: Column(
              mainAxisSize: MainAxisSize.min,
              crossAxisAlignment: CrossAxisAlignment.stretch,
              children: [
                // итог крупно (≥ 32 sp); при крупном шрифте и длинной сумме сжимается по ширине, а не переносится
                Row(
                  crossAxisAlignment: CrossAxisAlignment.baseline,
                  textBaseline: TextBaseline.alphabetic,
                  children: [
                    Text(context.t5('Итого', 'Жыйынтык', 'Jami', 'Total', 'Toplam'), style: TextStyle(fontSize: 14, fontWeight: FontWeight.w700, color: p.textSoft)),
                    const SizedBox(width: 12),
                    Expanded(
                      child: FittedBox(
                        fit: BoxFit.scaleDown,
                        alignment: Alignment.centerRight,
                        child: Text('${money(cart.total)} ${l.som}', key: const Key('terminalTotal'), style: TextStyle(fontSize: 34, fontWeight: FontWeight.w800, color: p.price)),
                      ),
                    ),
                  ],
                ),
                const SizedBox(height: 8),
                Row(
                  children: [
                    quick(
                      const Key('terminalQuickCash'),
                      Icons.payments_outlined,
                      context.t5('Наличные без сдачи', 'Тапшырмасыз накталай', 'Qaytimsiz naqd', 'Cash, no change', 'Para üstü yok, nakit'),
                      empty ? null : () => terminalPay(context, ref, const QuickPayPreset()),
                    ),
                    const SizedBox(width: 6),
                    quick(const Key('terminalQuickCard'), Icons.credit_card_rounded, context.t5('Безнал', 'Накталай эмес', 'Naqdsiz', 'Card', 'Kart'), empty ? null : () => terminalPay(context, ref, const QuickPayPreset(method: PayMethod.card, auto: false))),
                    const SizedBox(width: 6),
                    quick(
                      const Key('terminalQuickMixed'),
                      Icons.call_split_rounded,
                      context.t5('Смешанно', 'Аралаш', 'Aralash', 'Mixed', 'Karma'),
                      empty ? null : () => terminalPay(context, ref, const QuickPayPreset(method: PayMethod.mixed, auto: false)),
                    ),
                  ],
                ),
                const SizedBox(height: 6),
                Row(
                  children: [
                    quick(const Key('terminalQuickDebt'), Icons.person_outline_rounded, context.t5('В долг', 'Карызга', 'Qarzga', 'On credit', 'Veresiye'), empty ? null : () => terminalPay(context, ref, const QuickPayPreset(method: PayMethod.debt, auto: false))),
                    const SizedBox(width: 6),
                    quick(const Key('terminalQuickHold'), Icons.pause_circle_outline_rounded, context.t5('Отложить', 'Токтотуу', 'Kechiktirish', 'Hold', 'Beklet'), empty ? null : () => terminalHold(context, ref)),
                    const SizedBox(width: 6),
                    quick(const Key('terminalQuickClear'), Icons.delete_outline_rounded, l.clearCheck, empty ? null : () => clearCartAudited(context, ref), color: empty ? null : p.danger),
                  ],
                ),
                const SizedBox(height: 8),
                // «Оплатить» — главный акцент и единственная жёлтая кнопка экрана
                SizedBox(
                  height: 72,
                  child: FilledButton(
                    key: const Key('terminalPayBtn'),
                    style: FilledButton.styleFrom(minimumSize: const Size.fromHeight(72)),
                    onPressed: empty ? null : () => terminalPay(context, ref),
                    child: FittedBox(fit: BoxFit.scaleDown, child: Text(l.payAmount(money(cart.total)), style: const TextStyle(fontSize: 22, fontWeight: FontWeight.w800))),
                  ),
                ),
              ],
            ),
          ),
        ],
      ),
    );
  }
}

/// Строка чека режима кассы: название и цена, «−» количество «+», сумма, скидка строки, «×». Всё по правам обычной продажи
/// (уменьшение и удаление — [Session.deleteLine] и запись в «Удалено из чека», скидка — [Session.discount]).
class TerminalCartRow extends ConsumerWidget {
  final int index;
  const TerminalCartRow({super.key, required this.index});

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    // перестраивается только когда меняется ЕЁ состояние (как _CartRow в обычной продаже)
    final sig = ref.watch(cartProvider.select((c) => index < c.lines.length ? _rowSig(c.lines[index]) : null));
    if (sig == null) return const SizedBox.shrink();
    final line = ref.read(cartProvider).lines[index];
    final ctrl = ref.read(cartProvider.notifier);
    final p = context.pal;
    final l = context.l;

    Future<double?> variantCap() async {
      final id = line.variantId;
      if (id == null) return null;
      return (await ref.read(databaseProvider).variantById(id))?.quantity;
    }

    Future<void> remove() async {
      if (await removeCartLineAudited(context, ref, index)) ctrl.remove(index);
    }

    Future<void> editQty() async {
      final v = await askNumber(context, title: line.name, hint: line.fractionalQty ? line.unit : l.packQty, initial: line.qty, kind: line.isWeight ? NumKind.weight : NumKind.qty, sureAbove: line.isWeight && line.unit != l.kg ? 50000 : null);
      if (v == null) return;
      var q = line.enteredQty(v);
      if (q > 0) {
        final cap = await variantCap();
        if (cap != null && q > cap) {
          if (context.mounted) toast(context, l.variantNoMore(qtyText(cap)), error: true);
          q = cap.floorToDouble();
        }
      }
      if (q <= 0) {
        if (context.mounted) await remove();
      } else {
        if (!context.mounted || !await allowReduceQty(context, ref, index, q)) return;
        ctrl.setQty(index, q);
      }
    }

    Future<void> minusOne() async {
      if (line.qty <= 1) return remove();
      if (!context.mounted || !await allowReduceQty(context, ref, index, line.qty - 1)) return;
      ctrl.setQty(index, line.qty - 1);
    }

    Future<void> plusOne() async {
      final cap = await variantCap();
      if (cap != null && line.qty + 1 > cap) {
        if (context.mounted) toast(context, l.variantNoMore(qtyText(cap)), error: true);
        return;
      }
      ctrl.setQty(index, line.qty + 1);
    }

    Future<void> discount() async {
      if (line.hasPromo) {
        ScaffoldMessenger.of(context).showSnackBar(SnackBar(content: Text(l.promoNoManualDiscount)));
        return;
      }
      if (!checkAccess(context, ref, Session.discount)) return;
      final d = await askDiscount(context, title: l.lineDiscount, base: line.gross, sum: line.discount);
      if (d != null) {
        ctrl.setLineDiscount(index, d.percent > 0 ? roundMoney(line.gross * d.percent / 100) : d.sum);
        Audit.log('discount', '${l.lineDiscount}: ${line.name}', amount: line.discount);
      }
    }

    Widget btn(Key key, IconData icon, String? tip, VoidCallback onTap, {Color? color, bool filled = false}) => SizedBox(
      width: 44,
      height: 44,
      child: IconButton(
        key: key,
        tooltip: tip,
        padding: EdgeInsets.zero,
        style: filled ? IconButton.styleFrom(backgroundColor: p.action, foregroundColor: p.onAction) : null,
        color: color,
        onPressed: onTap,
        icon: Icon(icon, size: 22),
      ),
    );

    final unit = line.isWeight ? ' / ${line.unit}' : (line.isPiece ? ' / ${l.pkPcs}' : '');
    return Container(
      margin: const EdgeInsets.fromLTRB(8, 3, 8, 3),
      padding: const EdgeInsets.fromLTRB(10, 4, 2, 4),
      decoration: BoxDecoration(color: p.panel, borderRadius: BorderRadius.circular(T.radiusButton), border: Border.all(color: p.border)),
      child: Row(
        children: [
          Expanded(
            child: InkWell(
              onTap: discount,
              child: Padding(
                padding: const EdgeInsets.symmetric(vertical: 4),
                child: Column(
                  crossAxisAlignment: CrossAxisAlignment.start,
                  mainAxisSize: MainAxisSize.min,
                  children: [
                    Text(line.name, maxLines: 2, overflow: TextOverflow.ellipsis, style: const TextStyle(fontWeight: FontWeight.w700, fontSize: 13.5, height: 1.15)),
                    Text(
                      line.discount > 0 ? '${money(line.price)} ${l.som}$unit · −${money(line.discount)}' : '${money(line.price)} ${l.som}$unit',
                      maxLines: 1,
                      overflow: TextOverflow.ellipsis,
                      style: TextStyle(fontSize: 12, color: line.discount > 0 ? p.success : p.textSoft),
                    ),
                  ],
                ),
              ),
            ),
          ),
          btn(Key('terminalMinus$index'), Icons.remove, null, line.isWeight ? editQty : minusOne),
          InkWell(
            key: Key('terminalQty$index'),
            onTap: editQty,
            borderRadius: BorderRadius.circular(8),
            child: Container(
              width: 52,
              height: 44,
              alignment: Alignment.center,
              child: FittedBox(
                fit: BoxFit.scaleDown,
                child: Text('${qtyText(line.qty)}${line.isWeight ? ' ${line.unit}' : ''}', style: const TextStyle(fontWeight: FontWeight.w800, fontSize: 16)),
              ),
            ),
          ),
          btn(Key('terminalPlus$index'), Icons.add, null, () => line.isWeight ? editQty() : plusOne(), filled: true),
          SizedBox(
            width: 76,
            child: Padding(
              padding: const EdgeInsets.only(left: 4),
              child: FittedBox(
                fit: BoxFit.scaleDown,
                alignment: Alignment.centerRight,
                child: Text('${money(line.total)} ${l.som}', style: TextStyle(fontWeight: FontWeight.w800, fontSize: 14, color: p.price)),
              ),
            ),
          ),
          btn(Key('terminalDel$index'), Icons.close_rounded, l.deleteProduct, remove, color: p.danger),
        ],
      ),
    );
  }
}
