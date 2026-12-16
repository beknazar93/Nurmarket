import 'dart:async';

import 'quick_pay_preset.dart';
import 'receipt_pdf.dart';

import 'package:flutter/material.dart';
import 'package:flutter/services.dart' show TextInputFormatter;
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';

import '../../core/api/api_client.dart';
import '../../core/providers.dart';
import '../../core/theme/tokens.dart';
import '../../core/util/ui.dart';
import 'payment_qr.dart';
import '../sale/cart.dart';
import '../receipt/receipt.dart';
import '../receipt/receipt_view.dart';
import 'loyalty.dart';
import 'coupons.dart';
import '../home/home_screen.dart' show openShiftFlow;
import 'receipt_qr.dart';
import 'sales_repository.dart';
import '../../core/util/audit.dart';
import 'debt_access.dart';
import '../../core/print/printer_service.dart';
import '../profile/printer_settings.dart';
import '../ops/return_ledger.dart';
import '../../core/ai/assistant/ai_handles.dart';
import '../../core/hw/customer_display_provider.dart';
import '../../core/hw/customer_display_service.dart';
import '../../core/ai/assistant/tool_registry.dart' show ToolStatus;

enum ReceiptTo { whatsapp, qr, none }

/// Оплата (Т4): наличные, карта, в долг; получено, сдача; чек покупателю.
class PaymentScreen extends ConsumerStatefulWidget {
  /// 2026-11-20 (Простой режим): способ, сумма, клиент и срок долга уже выбраны; [QuickPayPreset.auto] — провести сразу.
  final QuickPayPreset? preset;
  const PaymentScreen({super.key, this.preset});
  @override
  ConsumerState<PaymentScreen> createState() => _PaymentScreenState();
}

class _PaymentScreenState extends ConsumerState<PaymentScreen> {
  PayMethod _method = PayMethod.cash;
  final _received = TextEditingController();

  /// 2026-12-13 (пакет Б): «Безналом» смешанной оплаты — второе поле; всегда парой с [_received] («Наличными»): итог = наличные + безнал.
  final _cardPart = TextEditingController();
  // 2026-12-16 (аудит 16.12, оптимизация): выбор «Чек покупателю» и срок долга — ValueNotifier: касание чипа перерисовывает только сами чипы, а не весь экран оплаты.
  final _receiptSel = ValueNotifier<ReceiptTo>(ReceiptTo.none);
  ReceiptTo get _receipt => _receiptSel.value;
  Client? _client;
  bool _busy = false;

  /// 2026-12-11 (живая проверка): во время «Проводим оплату…» оплата очищает корзину, и шапка показывала «0 позиций, 0 сом». Пока идёт оплата,
  /// шапка и итог берут снимок оплачиваемого чека, сделанный в момент нажатия.
  Cart? _paySnapshot;

  /// 2026-12-10 (П1, долги): предоплата по долгу внесена безналом (карта/перевод), а не наличными — `prepayment_method` в чеке.
  bool _prepayCashless = false;

  /// 2026-12-10 (П0): смену не перечитывали дольше этого — перед оплатой перечитываем (сервер мог закрыть её в полночь).
  static const _shiftStaleBeforePay = Duration(minutes: 10);

  /// 2026-11-20 (Простой режим): оплата проводится сама при открытии — до её конца вместо формы крутится «Проводим оплату…».
  bool _autoRun = false;

  /// 2026-11-01 (приёмка, Н-2): подписи неоконченных попыток оплаты (могли пройти) — для плашки «Прошлый чек мог пройти».
  List<String> _sentSigs = const [];

  /// 13.10: бонусы клиента — баланс, сколько списать, процент начисления магазина.
  double? _bonusBalance;
  bool _bonusEnabled = false;
  double _bonusPercent = 0;
  final _redeem = TextEditingController();

  /// 18.10: «Доступ к долгу» (правила владельца) — подсказка под «В долг» и проверка при оплате.
  List<DebtRule>? _debtRules;
  String _debtHint = '';

  /// 2026-10-22 (мобилка, деньги): срок долга «Вернуть до» — как окно оплаты кассы (по умолчанию 30 дней, как сервер).
  final _debtDueSel = ValueNotifier<DateTime>(DateUtils.dateOnly(DateTime.now()).add(const Duration(days: 30)));
  DateTime get _debtDue => _debtDueSel.value;
  set _debtDue(DateTime v) => _debtDueSel.value = v;

  // 2026-10-26 (голос-управление, В3б): «ручка» для Нур Советника в звонке — заполняет поля экрана и нажимает ТУ ЖЕ `_pay`
  // (доступ к долгу, очередь, ключ операции, журнал возвратов — всё как при нажатии кнопки), итог докладывает `_aiSink`.
  final _aiSink = OutcomeSink();

  /// 2026-12-13: табло покупателя Sunmi (null — не Sunmi или служба недоступна). Берётся в initState: в dispose ref уже нельзя.
  CustomerDisplayService? _display;
  late final AiScreenHandles _aiHandles = ref.read(aiHandlesProvider);
  late final AiHandle _aiHandle = AiHandle(fill: _aiFill, run: () => _aiSink.run(_pay));

  @override
  void dispose() {
    _receiptSel.dispose();
    _debtDueSel.dispose();
    _aiHandles.unregister('pay', _aiHandle);
    _display?.payClosed(this); // 2026-12-13: табло покупателя вернулось к чеку или приветствию
    super.dispose();
  }

  /// Кнопка «Провести оплату» доступна: те же условия, что у кнопки (раньше выражение стояло в build).
  bool _canPayWith(Cart cart, double received) =>
      !_busy &&
      !cart.isEmpty &&
      switch (_method) {
        PayMethod.cash => _received.text.isEmpty || received + 0.004 >= cart.total,
        PayMethod.card => true,
        PayMethod.debt => _client != null && received <= cart.total,
        PayMethod.mixed => MixedSplit.fromCash(cart.total, received).valid, // 2026-12-13: обе части > 0, сумма = итог
      };

  /// 2026-12-13 (пакет Б): ввели одну часть смешанной — вторая = итог − она, до тыйына (целые тыйыны, без double). Часть больше итога — вторая пуста.
  void _syncMixed(Cart cart, {required bool fromCash}) {
    final src = fromCash ? _received : _cardPart;
    final dst = fromCash ? _cardPart : _received;
    final v = parseNum(src.text);
    final total = MixedSplit.centsOf(cart.total);
    final c = v == null ? null : MixedSplit.centsOf(v);
    dst.text = c == null || c > total ? '' : MixedSplit.fieldOf(total - c);
  }

  /// Заполнить экран из просьбы: способ, клиент, сколько дали, срок долга. Клиент, выбранный на экране, остаётся.
  Future<HandleOutcome?> _aiFill(Map<String, dynamic> a) async {
    final base = ref.read(cartProvider);
    if (base.isEmpty) return HandleOutcome.clarifyKey('emptyForPay');
    final method = switch ('${a['method'] ?? 'cash'}') {
      'card' || 'qr' || 'transfer' => PayMethod.card,
      'debt' => PayMethod.debt,
      _ => PayMethod.cash,
    };
    final name = '${a['client'] ?? ''}'.trim();
    if (name.isNotEmpty && (_client == null || aiMatchByName([_client!], name, (c) => c.name).isEmpty)) {
      final List<Client> found;
      try {
        found = await ref.read(salesRepoProvider).clients(name);
      } on ApiException catch (e) {
        return HandleOutcome.error(e.message);
      }
      final digits = name.replaceAll(RegExp(r'\D'), '');
      final hits = digits.length >= 4
          ? found.where((c) => c.phone.replaceAll(RegExp(r'\D'), '').contains(digits)).toList()
          : aiMatchByName(found, name, (c) => c.name);
      if (hits.isEmpty) return HandleOutcome.notFoundKey('clientNone');
      if (hits.length > 1) {
        return HandleOutcome(ToolStatus.ambiguous, askKey: 'h.clientMany', askParams: {'list': hits.take(5).map((c) => c.display).join('; ')});
      }
      if (!mounted) return HandleOutcome.errorKey('h.screenNotReady');
      setState(() {
        _client = hits.first;
        _bonusBalance = null;
        _redeem.clear();
      });
      await _loadBonus();
    }
    DateTime? due;
    final dueText = '${a['due_date'] ?? ''}'.trim();
    if (method == PayMethod.debt && dueText.isNotEmpty) {
      due = DateTime.tryParse(dueText);
      if (due == null || !DateUtils.dateOnly(due).isAfter(DateUtils.dateOnly(DateTime.now()))) return HandleOutcome.clarifyKey('h.dueBad');
    }
    final given = a['cash_given'] is num ? (a['cash_given'] as num).toDouble() : parseNum('${a['cash_given'] ?? ''}');
    if (!mounted) return HandleOutcome.errorKey('h.screenNotReady');
    // 2026-11-01 (приёмка, Н-11): голосом — тоже не больше 10 цифр до запятой (поле при программном вводе фильтр не применяет)
    if (given != null && given >= 1e10) return HandleOutcome(ToolStatus.denied, ask: context.l.payReceivedHuge(money(change(given, base.total))));
    setState(() {
      _method = method;
      if (due != null) _debtDue = DateUtils.dateOnly(due);
      // без суммы: наличные — «ровно», в долг — ничего не внесено сейчас, карта — поле скрыто
      _received.text = method == PayMethod.card || given == null ? '' : given.toStringAsFixed(given.truncateToDouble() == given ? 0 : 2);
    });
    final cart = _payCart(base);
    final received = parseNum(_received.text) ?? 0;
    if (method == PayMethod.debt && _client == null) return HandleOutcome.clarifyKey('needDebtClient');
    if (method == PayMethod.cash && _received.text.isNotEmpty && received + 0.004 < cart.total) {
      return HandleOutcome.clarifyKey('h.payShort', {'given': received, 'total': cart.total, 'short': cart.total - received});
    }
    if (!_canPayWith(cart, received)) return HandleOutcome.clarifyKey('h.payNotReady');
    return null;
  }

  @override
  void initState() {
    super.initState();
    _display = customerDisplayOf(ref);
    _aiHandles.register('pay', _aiHandle);
    final preset = widget.preset;
    if (preset != null) {
      // 2026-11-20 (Простой режим): способ и сумма заданы заранее
      _method = preset.method;
      _client = preset.client;
      if (preset.debtDue != null) _debtDue = DateUtils.dateOnly(preset.debtDue!);
      final r = preset.received;
      if (r != null && preset.method != PayMethod.card) _received.text = r.toStringAsFixed(r.truncateToDouble() == r ? 0 : 2);
      // 2026-12-13 (пакет Б): смешанная — received это наличная часть; безнал = итог − она (поле заполняется, когда чек уже известен — в build)
      if (preset.method == PayMethod.mixed && r != null) _syncMixed(_payCart(ref.read(cartProvider)), fromCash: true);
      // смешанная без наличной части провести сама не может — экран остаётся открытым для ввода частей
      if (preset.auto && !(preset.method == PayMethod.mixed && r == null)) {
        _autoRun = true;
        WidgetsBinding.instance.addPostFrameCallback((_) async {
          if (!mounted) return;
          await _pay();
          // оплата не прошла (цена изменилась, нет смены, ошибка) — экран остаётся с обычной формой и сообщением
          if (mounted) setState(() => _autoRun = false);
        });
      }
    }
    ref.read(salesRepoProvider).liveSentSignatures().then((v) {
      if (mounted) setState(() => _sentSigs = v);
    });
    WidgetsBinding.instance.addPostFrameCallback((_) async {
      final repo = ref.read(debtAccessRepoProvider);
      final rules = await repo.load();
      if (!mounted) return;
      final hint = await repo.hint(context.l, ref.read(sessionProvider), rules);
      if (!mounted) return;
      setState(() {
        _debtRules = rules;
        _debtHint = hint;
      });
    });
  }

  double _redeemSum(Cart cart) {
    if (_client == null || !_bonusEnabled) return 0;
    if (ref.read(couponProvider) != null) return 0; // 2026-12-10: с купоном сервер отбрасывает любую скидку на чек — баллы не списываем
    final want = parseNum(_redeem.text) ?? 0;
    final balance = _bonusBalance ?? 0;
    final max = balance < cart.total ? balance : cart.total;
    final v = want.clamp(0, max).toDouble();
    return (v * 100).floorToDouble() / 100;
  }

  double _maxRedeem(Cart cart) {
    final balance = _bonusBalance ?? 0;
    return balance < cart.total ? balance : cart.total;
  }

  /// Чек к оплате: бонусы — как скидка суммой на чек вместе с обычной скидкой (сервер принимает одну сумму, как у кассы).
  Cart _payCart(Cart cart) {
    // 2026-12-10 (купон): ожидаемая скидка купона заменяет ручную скидку на чек; баллы вместе с купоном не списываются
    final coupon = ref.read(couponProvider);
    if (coupon != null) return coupon.applyTo(cart);
    final r = _redeemSum(cart);
    if (r <= 0) return cart;
    return Cart(lines: cart.lines, orderDiscountSum: cart.orderDiscount + r);
  }

  Future<void> _loadBonus() async {
    final c = _client;
    if (c == null) return;
    final loyalty = ref.read(loyaltyRepoProvider);
    final (enabled, percent) = await loyalty.settings();
    double? balance;
    try {
      balance = await loyalty.balance(c.id);
    } on ApiException {
      balance = null;
    }
    if (!mounted || _client?.id != c.id) return;
    setState(() {
      _bonusEnabled = enabled; // 2026-11-02 (М2-06): начисление работает и без связи (баланс нужен только для списания)
      _bonusPercent = percent;
      _bonusBalance = balance;
    });
  }

  @override
  Widget build(BuildContext context) {
    final l = context.l;
    final baseCart = ref.watch(cartProvider);
    final coupon = ref.watch(couponProvider);
    final cart = _busy && _paySnapshot != null ? _paySnapshot! : _payCart(baseCart);
    final redeem = _redeemSum(baseCart);
    final total = cart.total;
    if (!cart.isEmpty) _display?.payOpened(this, total); // 2026-12-13: табло покупателя — «К оплате» ровно на ту сумму, что видит кассир (со скидкой)
    final pal = context.pal;
    // 2026-10-26 (живой аудит, П4, В-8): в альбомной ориентации (высота < 500 dp) закреплённая кнопка съедала полэкрана —
    // тогда «Провести оплату» стоит в конце прокручиваемого экрана, а не внизу
    final compact = MediaQuery.sizeOf(context).height < 500;
    // 2026-11-01 (Н-2): есть неоконченная попытка оплаты с другим составом (способ, клиент, строки) — повтор пойдёт под новым ключом
    // 2026-12-16 (аудит 16.12, оптимизация): зависит от поля «Получено», поэтому считается в функции под ValueListenableBuilder поля,
    // а не при каждой перерисовке всего экрана; ввод суммы перестраивает только сумму/сдачу/кнопку (раньше — весь экран через setState)
    final shiftId = ref.watch(shiftProvider).shift?.id ?? '';
    bool prevMayPassNow() {
      if (_sentSigs.isEmpty) return false;
      final payReceived = _method == PayMethod.card ? null : (parseNum(_received.text) ?? (_method == PayMethod.cash ? cart.total : null));
      final body = SalesRepository.buildBody(
        cart: cart,
        shiftId: shiftId,
        method: _method,
        received: payReceived,
        clientId: _client?.id,
        promoCode: coupon?.code,
        prepayCashless: _method == PayMethod.debt && _prepayCashless,
      );
      return !_sentSigs.contains(SalesRepository.signatureOf(body, _method));
    }
    final payButton = ValueListenableBuilder<TextEditingValue>(
      valueListenable: _received,
      builder: (context, value, child) => FilledButton(
      key: const Key('doPayBtn'), // 2026-11-05 (E2E)
      onPressed: _canPayWith(cart, parseNum(_received.text) ?? 0) ? _pay : null,
      // 2026-11-05 (аудит №4, М6-15): индикатор цвета текста (navy на тёмной неактивной кнопке не виден) + подпись «Проводим оплату…»
      child: _busy
          ? Row(
              mainAxisSize: MainAxisSize.min,
              children: [
                SizedBox(width: 22, height: 22, child: CircularProgressIndicator(strokeWidth: 2.5, color: pal.text)),
                const SizedBox(width: 10),
                Flexible(child: Text(l.payWaiting, overflow: TextOverflow.ellipsis)),
              ],
            )
          : Text(l.doPay),
      ),
    );
    if (_autoRun) {
      return PopScope(
        canPop: false,
        child: Scaffold(
          body: SafeArea(
            child: Center(
              child: Column(
                mainAxisSize: MainAxisSize.min,
                children: [
                  const CircularProgressIndicator(),
                  const SizedBox(height: 16),
                  Text(l.payWaiting, key: const Key('quickPayWaiting'), style: const TextStyle(fontSize: 18, fontWeight: FontWeight.w700)),
                  const SizedBox(height: 6),
                  Text('${money(total)} ${l.som}', style: TextStyle(fontSize: 28, fontWeight: FontWeight.w800, color: pal.price)),
                ],
              ),
            ),
          ),
        ),
      );
    }
    final scaffold = Scaffold(
      appBar: ScreenTitle(l.payment),
      // 2026-11-05 (аудит №4, М6-17): на планшете форма оплаты не растягивается на 1200 dp — не шире 560 dp по центру
      body: Align(
        alignment: Alignment.topCenter,
        child: ConstrainedBox(
          constraints: const BoxConstraints(maxWidth: 560),
          child: ListView(
        padding: const EdgeInsets.fromLTRB(16, 4, 16, 16),
        children: [
          if (_sentSigs.isNotEmpty)
            ValueListenableBuilder<TextEditingValue>(
              valueListenable: _received,
              builder: (context, value, child) => prevMayPassNow()
                  ? Container(
                      margin: const EdgeInsets.only(bottom: 12),
                      padding: const EdgeInsets.all(12),
                      decoration: BoxDecoration(color: pal.warnSoft, borderRadius: BorderRadius.circular(12)),
                      child: Text(l.prevSaleMayPass, key: const ValueKey('prev-sale-may-pass'), style: TextStyle(color: pal.warn, fontWeight: FontWeight.w700, fontSize: 13)),
                    )
                  : const SizedBox.shrink(),
            ),
          Container(
            padding: EdgeInsets.symmetric(vertical: compact ? 10 : 20),
            // 2026-10-26 (живой аудит, П1/П4, С-7): итог оплаты в тёмной теме — светлее фона и с рамкой, а не сливается с ним
            decoration: BoxDecoration(color: pal.heroBg, borderRadius: BorderRadius.circular(18), border: Border.all(color: pal.heroBorder)),
            child: Column(
              children: [
                Text(l.toPayPositions(cart.count), style: const TextStyle(color: Color(0xFFC7D2DB), fontSize: 12.5)),
                const SizedBox(height: 4),
                Text(
                  '${money(total)} ${l.som}',
                  style: const TextStyle(color: T.accent, fontSize: 34, fontWeight: FontWeight.w800),
                ),
              ],
            ),
          ),
          // 2026-12-10 (П1, купоны): купон чека — строка «Купон …XA: −N сом», скидку считает сервер (итог уточнится после оплаты)
          if (coupon != null)
            Container(
              key: const Key('payCouponRow'),
              margin: const EdgeInsets.only(top: 10),
              padding: const EdgeInsets.fromLTRB(12, 4, 4, 4),
              decoration: BoxDecoration(color: pal.successSoft, borderRadius: BorderRadius.circular(12)),
              child: Row(
                children: [
                  Icon(Icons.confirmation_number_outlined, size: 20, color: pal.success),
                  const SizedBox(width: 8),
                  Expanded(
                    child: Column(
                      crossAxisAlignment: CrossAxisAlignment.start,
                      children: [
                        Text(couponLineText(l, coupon, baseCart), style: TextStyle(color: pal.success, fontWeight: FontWeight.w700, fontSize: 13.5)),
                        Text(l.couponHint, style: TextStyle(color: pal.textSoft, fontSize: 11.5)),
                      ],
                    ),
                  ),
                  IconButton(
                    tooltip: l.couponRemove,
                    constraints: const BoxConstraints(minWidth: 48, minHeight: 48),
                    onPressed: _busy ? null : () => ref.read(couponProvider.notifier).drop(),
                    icon: const Icon(Icons.close_rounded),
                  ),
                ],
              ),
            ),
          const SizedBox(height: 16),
          FieldLabel(l.payMethod),
          Row(
            children: [
              for (final (m, icon, label) in [
                (PayMethod.cash, Icons.payments_outlined, l.cash),
                (PayMethod.card, Icons.credit_card_rounded, l.card),
                (PayMethod.debt, Icons.person_outline_rounded, l.debt),
                (PayMethod.mixed, Icons.call_split_rounded, l.mixed), // 2026-12-13 (пакет Б)
              ])
                Expanded(
                  child: Padding(
                    padding: const EdgeInsets.only(right: 6),
                    child: _Choice(icon: icon, label: label, selected: _method == m, onTap: () => setState(() {
                      // 2026-12-13 (пакет Б): «получено» наличных и «наличная часть» смешанной — разные суммы, при переходе поля очищаются
                      if ((m == PayMethod.mixed) != (_method == PayMethod.mixed)) {
                        _received.clear();
                        _cardPart.clear();
                      }
                      _method = m;
                    })),
                  ),
                ),
            ],
          ),
          if (_method == PayMethod.debt && _debtHint.isNotEmpty)
            Padding(
              padding: const EdgeInsets.only(top: 8),
              child: Text(_debtHint, style: TextStyle(fontSize: 12.5, color: pal.warn, fontWeight: FontWeight.w600)),
            ),
          // 13.10, владелец: клиент — при любой оплате (бонусы, история); для «в долг» обязателен.
          const SizedBox(height: 14),
          FieldLabel(_method == PayMethod.debt ? l.client : l.clientOptional),
          Panel(
            onTap: _pickClient,
            child: Row(
              children: [
                const Icon(Icons.person_search_outlined),
                const SizedBox(width: 10),
                Expanded(
                  child: Column(
                    crossAxisAlignment: CrossAxisAlignment.start,
                    children: [
                      Text(
                        _client?.display ?? l.chooseClient,
                        style: TextStyle(fontWeight: FontWeight.w600, color: _client == null ? pal.textSoft : null),
                      ),
                      // 2026-10-26 (живой аудит, П4, С-4): у клиента виден его текущий долг
                      if (_client != null && _client!.debt > 0)
                        Text(
                          l.clientDebtLine(money(_client!.debt)),
                          style: TextStyle(fontSize: 12.5, color: pal.danger, fontWeight: FontWeight.w700),
                        ),
                      if (_client != null && _bonusBalance != null)
                        Text(
                          '${l.bonusBalance}: ${money(_bonusBalance!)}',
                          style: TextStyle(fontSize: 12.5, color: pal.success, fontWeight: FontWeight.w700),
                        ),
                    ],
                  ),
                ),
                if (_client != null)
                  IconButton(
                    tooltip: l.removeClient,
                    onPressed: () => setState(() {
                      _client = null;
                      _bonusBalance = null;
                      _redeem.clear();
                    }),
                    icon: const Icon(Icons.close_rounded),
                  )
                else
                  const Icon(Icons.chevron_right_rounded),
              ],
            ),
          ),
          // 2026-10-22 (мобилка, деньги): срок долга «Вернуть до» — печатается в чеке и записывается в сделку долга.
          if (_method == PayMethod.debt) ...[
            const SizedBox(height: 10),
            FieldLabel(l.debtDueLabel),
            ValueListenableBuilder<DateTime>(
              valueListenable: _debtDueSel,
              builder: (context, due, child) => Wrap(
              spacing: 6,
              runSpacing: 6,
              children: [
                for (final days in const [7, 14, 30])
                  ChoiceChip(
                    label: Text(l.debtDueDays(days)),
                    selected: due == DateUtils.dateOnly(DateTime.now()).add(Duration(days: days)),
                    onSelected: (_) => _debtDue = DateUtils.dateOnly(DateTime.now()).add(Duration(days: days)),
                  ),
                ActionChip(
                  avatar: const Icon(Icons.event_outlined, size: 18),
                  label: Text(
                    '${due.day.toString().padLeft(2, '0')}.${due.month.toString().padLeft(2, '0')}.${due.year}',
                  ),
                  onPressed: () async {
                    final today = DateUtils.dateOnly(DateTime.now());
                    final d = await showDatePicker(
                      context: context,
                      initialDate: _debtDue,
                      firstDate: today.add(const Duration(days: 1)),
                      lastDate: today.add(const Duration(days: 730)),
                    );
                    if (d != null && mounted) _debtDue = DateUtils.dateOnly(d);
                  },
                ),
              ],
            ),
            ),
          ],
          // Бонусы: списать часть или максимум (не больше баланса и не больше чека), предпросмотр начисления.
          if (_client != null && _bonusEnabled && (_bonusBalance ?? 0) > 0 && coupon != null)
            Padding(padding: const EdgeInsets.only(top: 10), child: Text(l.couponNoBonus, style: TextStyle(color: pal.textSoft, fontSize: 12.5))),
          if (_client != null && _bonusEnabled && (_bonusBalance ?? 0) > 0 && coupon == null) ...[
            const SizedBox(height: 10),
            FieldLabel(l.bonusRedeem),
            TextField(
              controller: _redeem,
              keyboardType: const TextInputType.numberWithOptions(decimal: true),
              onChanged: (_) => setState(() {}),
              decoration: InputDecoration(hintText: '0', suffixText: l.som),
            ),
            const SizedBox(height: 6),
            Wrap(
              spacing: 6,
              children: [
                ActionChip(label: Text(l.bonusNone), onPressed: () => setState(() => _redeem.clear())),
                ActionChip(
                  label: Text(l.bonusAll(money(_maxRedeem(baseCart)))),
                  onPressed: () => setState(() => _redeem.text = _maxRedeem(baseCart).toStringAsFixed(2)),
                ),
              ],
            ),
            if (redeem > 0)
              Text(
                l.bonusPaid(money(redeem)),
                style: TextStyle(color: pal.success, fontWeight: FontWeight.w700),
              ),
          ],
          if (_client != null && _bonusEnabled && _bonusPercent > 0)
            Padding(
              padding: const EdgeInsets.only(top: 6),
              child: Text(l.bonusEarn(money((total * _bonusPercent / 100 * 100).roundToDouble() / 100)), style: TextStyle(color: pal.textSoft, fontSize: 12.5)),
            ),
          // 14.10, владелец: оплата переводом — QR банка с суммой чека (2–5 банков на выбор, какие назначил владелец).
          if (_method == PayMethod.card) PayQrPanel(amount: total),
          if (_method != PayMethod.card)
            // 2026-12-16 (аудит 16.12, оптимизация): поля «Получено/Безналом», сдача и подсказки живут под слушателем поля «Получено» —
            // набор суммы перерисовывает только этот блок и кнопку «Провести оплату», а не весь экран
            ValueListenableBuilder<TextEditingValue>(
              valueListenable: _received,
              builder: (context, value, child) {
            final received = parseNum(_received.text) ?? 0;
            return Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
            const SizedBox(height: 14),
            FieldLabel(_method == PayMethod.debt ? l.receivedNowDebt : (_method == PayMethod.mixed ? l.cash : l.received)),
            TextField(
              controller: _received,
              keyboardType: const TextInputType.numberWithOptions(decimal: true),
              // 2026-11-01 (аудит 10 из 10, М-10): не больше 10 цифр до запятой и 3 после — штрихкод, отсканированный в поле,
              // и лишние нули не уходят на сервер (он отклоняет «Получено» длиннее 12 цифр, чек потом «Не принят», деньги взяты)
              inputFormatters: [TextInputFormatter.withFunction((old, nw) => RegExp(r'^\d{0,10}([.,]\d{0,3})?$').hasMatch(nw.text) ? nw : old)],
              // 2026-11-05 (М6-14): «Готово» на клавиатуре — провести оплату, если сумма достаточна (кнопка раньше пряталась под клавиатурой)
              textInputAction: TextInputAction.done,
              onSubmitted: (_) {
                if (!_busy && _canPayWith(_payCart(ref.read(cartProvider)), parseNum(_received.text) ?? 0)) _pay();
              },
              onChanged: (_) {
                if (_method == PayMethod.mixed) _syncMixed(cart, fromCash: true); // 2026-12-13 (пакет Б): безнал = итог − наличные
              },
              style: const TextStyle(fontSize: 24, fontWeight: FontWeight.w800),
              decoration: InputDecoration(
                hintText: _method == PayMethod.debt || _method == PayMethod.mixed ? '0' : money(total),
                enabledBorder: OutlineInputBorder(
                  borderRadius: BorderRadius.circular(14),
                  borderSide: BorderSide(color: pal.dark ? T.accent : T.navy, width: 2),
                ),
              ),
            ),
            // 2026-12-13 (пакет Б): смешанная — второе поле «Безналом» (парное: ввод любого пересчитывает другое) и подсказка про сумму
            if (_method == PayMethod.mixed) ...[
              const SizedBox(height: 12),
              FieldLabel(context.t5('Безналом', 'Накталайсыз', 'Naqdsiz', 'Cashless', 'Nakitsiz')),
              TextField(
                key: const Key('mixedCardPart'),
                controller: _cardPart,
                keyboardType: const TextInputType.numberWithOptions(decimal: true),
                inputFormatters: [TextInputFormatter.withFunction((old, nw) => RegExp(r'^\d{0,10}([.,]\d{0,3})?$').hasMatch(nw.text) ? nw : old)],
                textInputAction: TextInputAction.done,
                onChanged: (_) => _syncMixed(cart, fromCash: false),
                style: const TextStyle(fontSize: 24, fontWeight: FontWeight.w800),
                decoration: InputDecoration(
                  hintText: '0',
                  enabledBorder: OutlineInputBorder(
                    borderRadius: BorderRadius.circular(14),
                    borderSide: BorderSide(color: pal.dark ? T.accent : T.navy, width: 2),
                  ),
                ),
              ),
              Padding(
                padding: const EdgeInsets.only(top: 8),
                child: Text(
                  MixedSplit.fromCash(total, received).valid
                      ? context.t5('Сумма сходится: ${money(total)} ${l.som}', 'Сумма туура келет: ${money(total)} ${l.som}', 'Summa mos: ${money(total)} ${l.som}', 'Amounts match: ${money(total)} ${l.som}', 'Tutar uyuşuyor: ${money(total)} ${l.som}')
                      : context.t5(
                          'Введите наличные — остаток пойдёт на безнал. Обе части должны быть больше нуля.',
                          'Накталайды киргизиңиз — калганы накталайсыз болот. Эки бөлүк тең нөлдөн чоң болушу керек.',
                          'Naqdni kiriting — qolgani naqdsizga o\'tadi. Ikkala qism ham noldan katta bo\'lishi kerak.',
                          'Enter the cash — the rest goes to cashless. Both parts must be above zero.',
                          'Nakiti girin — kalanı nakitsize gider. İki parça da sıfırdan büyük olmalı.',
                        ),
                  key: const ValueKey('mixed-hint'),
                  style: TextStyle(fontSize: 13, fontWeight: FontWeight.w700, color: MixedSplit.fromCash(total, received).valid ? pal.success : pal.warn),
                ),
              ),
            ],
            // 2026-12-13: QR банка — только на безналичную часть смешанной; стоит под полями, иначе при вводе сдвигал их вниз
            if (_method == PayMethod.mixed && MixedSplit.fromCash(total, received).valid) PayQrPanel(amount: MixedSplit.fromCash(total, received).card),
            // 2026-10-26 (живой аудит, П4, С-4): в долг — сразу видно, сколько останется должен клиент после внесённого
            if (_method == PayMethod.debt)
              Padding(
                padding: const EdgeInsets.only(top: 8),
                child: Text(
                  l.payDebtLeft('${money(roundMoney((total - received).clamp(0, double.infinity).toDouble()))} ${l.som}'),
                  key: const ValueKey('debt-left'),
                  style: TextStyle(fontSize: 15, fontWeight: FontWeight.w800, color: pal.warn),
                ),
              ),
            // 2026-12-10 (П1, долги): предоплату по долгу можно внести безналом — иначе сервер запишет её в наличные смены
            if (_method == PayMethod.debt && received > 0) ...[
              const SizedBox(height: 10),
              FieldLabel(l.debtPrepayHow),
              SegmentedButton<bool>(
                key: const Key('debtPrepayMethod'),
                showSelectedIcon: false,
                style: SegmentedButton.styleFrom(minimumSize: const Size(0, 48)),
                segments: [
                  ButtonSegment(value: false, label: Text(l.cash)),
                  ButtonSegment(value: true, label: Text(l.card)),
                ],
                selected: {_prepayCashless},
                onSelectionChanged: (s) => setState(() => _prepayCashless = s.first),
              ),
            ],
            if (_method == PayMethod.cash) ...[
              const SizedBox(height: 8),
              Wrap(
                spacing: 6,
                runSpacing: 6,
                children: [
                  for (final v in cashSuggestions(total))
                    ActionChip(
                      label: Text(v == total ? l.exact : money(v)),
                      onPressed: () => _received.text = v.toStringAsFixed(v.truncateToDouble() == v ? 0 : 2),
                    ),
                ],
              ),
              const SizedBox(height: 14),
              Row(
                children: [
                  Text(l.change, style: const TextStyle(fontWeight: FontWeight.w700, fontSize: 15)),
                  // 2026-12-16: блок «Получено» строится целиком (а не лениво строками ListView) — строка сдачи при шрифте 1,3× на 360 dp (tr) вылезала на 7 px;
                  // сумма теперь сжимается по ширине, а не вылезает
                  const SizedBox(width: 8),
                  Expanded(
                    child: FittedBox(
                      fit: BoxFit.scaleDown,
                      alignment: Alignment.centerRight,
                      child: Text(
                        '${money(change(received, total))} ${l.som}',
                        // 2026-10-26 (живой аудит, П1/П4): «0 сом» сдачи не зелёный (не «успех»); цвета — из палитры темы
                        style: TextStyle(fontSize: 24, fontWeight: FontWeight.w800, color: change(received, total) > 0 ? pal.success : pal.textSoft),
                      ),
                    ),
                  ),
                ],
              ),
              if (_received.text.isNotEmpty && received + 0.004 < total)
                Text(l.notEnough(money(total - received)), style: TextStyle(color: pal.danger, fontSize: 12.5)),
            ],
            ]);
              },
            ),
          const SizedBox(height: 16),
          FieldLabel(l.receiptToCustomer),
          ValueListenableBuilder<ReceiptTo>(
            valueListenable: _receiptSel,
            builder: (context, sel, child) => Wrap(
              spacing: 6,
              children: [
                for (final (r, label) in [(ReceiptTo.whatsapp, 'PDF · WhatsApp'), (ReceiptTo.qr, l.receiptQr), (ReceiptTo.none, l.notNeeded)])
                  ChoiceChip(
                    label: Text(label),
                    selected: sel == r,
                    labelStyle: TextStyle(color: sel == r ? pal.onAction : pal.text, fontWeight: FontWeight.w600), // 2026-11-05 (М6-11)
                    onSelected: (_) => _receiptSel.value = r,
                  ),
              ],
            ),
          ),
          if (compact) ...[
            const SizedBox(height: 16),
            payButton,
            SizedBox(height: MediaQuery.paddingOf(context).bottom),
          ],
        ],
      ),
        ),
      ),
      bottomNavigationBar: compact
          ? null
          : SafeArea(
              child: Center(
                heightFactor: 1,
                child: ConstrainedBox(
                  constraints: const BoxConstraints(maxWidth: 560),
                  child: Padding(
                    // 2026-11-05 (М6-14): нижняя панель Scaffold лежит по низу экрана и пряталась под клавиатурой — поднимаем на её высоту
                    padding: EdgeInsets.fromLTRB(16, 6, 16, 12 + MediaQuery.viewInsetsOf(context).bottom),
                    child: payButton,
                  ),
                ),
              ),
            ),
    );
    // 2026-11-01 (аудит 10 из 10, М-03): пока идёт оплата, «Назад» не закрывает экран — иначе чек следующего покупателя
    // стирался, остаток списывался по чужим строкам, а «Оплачено» и сдача терялись.
    return PopScope(canPop: !_busy, child: scaffold);
  }

  Future<void> _pickClient() async {
    final c = await showModalBottomSheet<Client>(context: context, isScrollControlled: true, useSafeArea: true, builder: (_) => const _ClientPicker());
    if (c != null) {
      setState(() {
        _client = c;
        _bonusBalance = null;
        _redeem.clear();
      });
      await _loadBonus();
      await _recheckCouponForClient(c);
    }
  }

  /// 2026-12-11 (аудит 11.12): клиент выбран после купона — купон проверяется с этим клиентом (именной купон другого клиента снимается сразу, а не при оплате).
  Future<void> _recheckCouponForClient(Client c) async {
    final coupon = ref.read(couponProvider);
    if (coupon == null || ref.read(apiProvider).link.value.offline) return;
    final l = context.l;
    try {
      final r = await ref.read(couponRepoProvider).check(coupon.code, clientId: c.id);
      if (!mounted || _client?.id != c.id) return;
      if (!r.ok) {
        ref.read(couponProvider.notifier).drop();
        toast(context, '${l.couponRemove}: ${couponMessage(l, r.reason, detail: r.detail)}', error: true);
      }
    } on ApiException {
      // нет связи — купон проверится при оплате, как раньше
    }
  }

  Future<void> _pay() async {
    // 2026-10-22 (мобилка, деньги, К-2): занятость — сразу, до первой паузы (проверка «Доступа к долгу» ждёт базу):
    // второе нажатие раньше успевало начать вторую оплату.
    if (_busy) return;
    _paySnapshot = _payCart(ref.read(cartProvider)); // 2026-12-11: снимок для шапки на время оплаты (корзина очистится сама)
    setState(() => _busy = true);
    // 2026-11-02 (аудит №2, М3-01): пока идёт оплата, состав чека заморожен (сканер и команды ИИ ничего не добавят в оплачиваемый чек)
    final cartNotifier = ref.read(cartProvider.notifier);
    cartNotifier.frozen = true;
    try {
      await _payCore();
    } finally {
      cartNotifier.frozen = false;
      _paySnapshot = null;
      if (mounted) setState(() => _busy = false);
    }
  }

  /// 2026-10-29 (аудит мобилки, п. 8): «Цена изменилась: A → B» — цены строк чека обновлены по серверу, продажа не проведена;
  /// кассир видит новую сумму и нажимает «Оплатить» ещё раз.
  Future<void> _showPriceChanged(List<PriceChange> changes) async {
    final l = context.l;
    ref.read(cartProvider.notifier).applyPriceChanges(changes);
    final lines = [for (final c in changes.take(5)) l.priceChangedLine(c.name, money(c.oldPrice), money(c.newPrice))];
    if (changes.length > 5) lines.add('+${changes.length - 5}');
    final text = [...lines, l.priceChangedNote].join('\n');
    _aiSink.report(HandleOutcome.error('${l.priceChangedTitle}: ${lines.join('; ')}'));
    if (!mounted) return;
    await showDialog<void>(
      context: context,
      builder: (c) => AlertDialog(
        title: Text(l.priceChangedTitle),
        content: Text(text),
        actions: [FilledButton(onPressed: () => Navigator.pop(c), child: Text(l.done))],
      ),
    );
  }

  /// 2026-12-10 (коды смены сервера, П0): оплата отклонена кодом `shift_closed` / `shift_not_found`. Перечитываем смену с сервера: нашлась другая
  /// открытая — «смена обновлена, оплатите ещё раз»; открытой нет — телефон больше не считает смену открытой и предлагает «Открыть смену». Чек остаётся.
  Future<void> _shiftClosedOnPay(ShiftController n, String oldId) async {
    final l = context.l;
    try {
      await n.refresh();
    } catch (e) {
      Audit.log('error', 'pay: _shiftClosedOnPay: $e'); // 2026-12-11 (аудит раунда 4, О-1): раньше ошибка глоталась молча; поведение прежнее
      // связи нет — ниже всё равно считаем смену закрытой: сервер сказал это явно
    }
    if (!mounted) return;
    final now = ref.read(shiftProvider).shift;
    if (now != null && now.id != oldId) {
      toast(context, l.shiftClosedPayRefreshed, error: true);
      return;
    }
    await n.markClosedByServer();
    if (!mounted) return;
    final open = await showDialog<bool>(
      context: context,
      builder: (c) => AlertDialog(
        title: Text(l.shiftClosedByServerTitle),
        content: Text(l.shiftClosedByServerBody),
        actions: [
          TextButton(onPressed: () => Navigator.pop(c, false), child: Text(l.cancel)),
          FilledButton(key: const Key('payOpenShift'), onPressed: () => Navigator.pop(c, true), child: Text(l.openShift)),
        ],
      ),
    );
    if (open == true && mounted) await openShiftFlow(context, ref);
  }

  Future<void> _payCore() async {
    final l = context.l;
    final messenger = ScaffoldMessenger.maybeOf(context);
    final baseCart = ref.read(cartProvider);
    final cartNotifier = ref.read(cartProvider.notifier); // 2026-11-01 (приёмка, Н-1/Н-4): до первого await — после закрытия экрана ref недоступен
    // 2026-11-02 (аудит №2, М3-06): остальное, что нужно после оплаты, тоже берём до первого await — после закрытия экрана ref недоступен
    final db = ref.read(databaseProvider);
    final debtAccess = ref.read(debtAccessRepoProvider);
    final shiftNotifier = ref.read(shiftProvider.notifier);
    final session = ref.read(sessionProvider);
    final redeem = _redeemSum(baseCart);
    final cart = _payCart(baseCart);
    final coupon = ref.read(couponProvider);
    final couponNotifier = ref.read(couponProvider.notifier);
    final apiClient = ref.read(apiProvider);
    // 2026-12-10 (коды смены сервера, П0): смену давно не перечитывали — сервер мог закрыть её в полночь или по таймауту. Перечитываем до оплаты
    // (не дольше 4 секунд; без связи — не ждём). Закрытая смена не даст сделать оплату вслепую.
    final st = ref.read(shiftProvider);
    if (st.shift != null && st.fetchedAt != null && !apiClient.link.value.offline && DateTime.now().difference(st.fetchedAt!) > _shiftStaleBeforePay) {
      try {
        await shiftNotifier.refresh().timeout(const Duration(seconds: 4));
      } catch (e) {
        Audit.log('error', 'pay: _payCore: $e'); // 2026-12-11 (аудит раунда 4, О-1): раньше ошибка глоталась молча; поведение прежнее
        // не успели — платим по смене, которая у нас есть; сервер ответит кодом, если она закрыта
      }
      if (!mounted) return;
    }
    final shift = ref.read(shiftProvider).shift;
    if (shift == null) {
      toast(context, l.openShiftFirst, error: true);
      _aiSink.report(HandleOutcome.errorKey('noShift'));
      return;
    }
    // 2026-11-06 (аудит №5, М7-06): один товар по двум ценам — сервер ответит 400 duplicate_line (онлайн), а офлайн-чек ушёл бы в «Не принято»
    final conflict = cart.priceConflictName;
    if (conflict != null) {
      final msg = l.payDuplicatePrice(conflict);
      toast(context, msg, error: true);
      _aiSink.report(HandleOutcome.error(msg));
      return;
    }
    final method = _method;
    final client = _client;
    final received = parseNum(_received.text);
    final prepayCashless = method == PayMethod.debt && _prepayCashless;
    // 2026-12-13 (пакет Б): смешанная — обе части больше нуля и вместе дают итог (сдачи нет); иначе не проводим, чек цел
    final mixed = method == PayMethod.mixed ? MixedSplit.fromCash(cart.total, received ?? 0) : null;
    if (mixed != null && !mixed.valid) {
      final msg = context.t5(
        'Смешанная оплата: обе части (наличные и безнал) должны быть больше нуля и вместе дать сумму чека.',
        'Аралаш төлөм: эки бөлүк (накталай жана накталайсыз) нөлдөн чоң болуп, чектин суммасын түзүшү керек.',
        'Aralash to\'lov: ikkala qism (naqd va naqdsiz) noldan katta bo\'lib, chek summasini berishi kerak.',
        'Mixed payment: both parts (cash and cashless) must be above zero and add up to the receipt total.',
        'Karma ödeme: iki parça (nakit ve nakitsiz) sıfırdan büyük olmalı ve fiş tutarını vermeli.',
      );
      toast(context, msg, error: true);
      _aiSink.report(HandleOutcome.error(msg));
      return;
    }
    // 2026-12-10 (купоны): купон проверяет только сервер — без связи его снимаем ДО оплаты, чек остаётся (продажа без купона или повтор позже)
    if (coupon != null) {
      final problem = apiClient.link.value.offline
          ? l.couponNoLink
          : (coupon.minReceipt != null && AppliedCoupon.baseTotal(baseCart) + 0.004 < coupon.minReceipt! ? couponMessage(l, 'coupon_min_receipt') : null);
      if (problem != null) {
        couponNotifier.drop();
        final msg = '${l.couponPayRefused} $problem';
        toast(context, msg, error: true);
        _aiSink.report(HandleOutcome.error(msg));
        return;
      }
    }
    final debtDue = method == PayMethod.debt ? _debtDue : null;
    // 2026-11-01 (М-10): «Получено» больше итога в 20 раз — переспросить сдачу (лишние нули или чужой штрихкод в поле).
    if (method == PayMethod.cash && received != null && received >= 1000 && received > cart.total * 20) {
      final sure = await showDialog<bool>(
        context: context,
        builder: (c) => AlertDialog(
          content: Text(l.payReceivedHuge(money(change(received, cart.total)))),
          actions: [
            TextButton(onPressed: () => Navigator.pop(c, false), child: Text(l.cancel)),
            FilledButton(onPressed: () => Navigator.pop(c, true), child: Text(l.doPay)),
          ],
        ),
      );
      if (sure != true) {
        _aiSink.report(HandleOutcome(ToolStatus.denied, ask: l.payReceivedHuge(money(change(received, cart.total)))));
        return;
      }
    }
    // 18.10: «Доступ к долгу» — запрет или лимит на сумму, которая уходит в долг (итог минус внесённое сейчас).
    final debtAmount = method == PayMethod.debt ? roundMoney(cart.total - (received ?? 0)) : 0.0;
    if (method == PayMethod.debt) {
      final repo = ref.read(debtAccessRepoProvider);
      final problem = await repo.check(l, ref.read(sessionProvider), _debtRules ?? await repo.load(), debtAmount);
      if (problem != null) {
        if (mounted) toast(context, problem, error: true);
        _aiSink.report(HandleOutcome(ToolStatus.denied, ask: problem));
        return;
      }
    }
    final sales = ref.read(salesRepoProvider);
    final payReceived = method == PayMethod.card ? null : (mixed?.cash ?? received ?? (method == PayMethod.cash ? cart.total : null));
    // 2026-10-29 (аудит мобилки, п. 8): перед оплатой сверяем цены чека с сервером, как касса («Цена изменилась: 205 → 195»).
    // Если прошлая попытка ЭТОГО чека без ответа (ключ жив) — не сверяем: повтор должен уйти тем же телом (п. 9).
    if (!await sales.hasLiveAttempt(cart: cart, shiftId: shift.id, method: method, received: payReceived, client: client, promoCode: coupon?.code, prepayCashless: prepayCashless)) {
      final check = await sales.checkPrices(baseCart);
      if (check.changes.isNotEmpty) {
        await _showPriceChanged(check.changes);
        return;
      }
      // Без связи сверить не с чем — продаём по цене телефона, но кассир предупреждён.
      if (check.offline && mounted) {
        toast(context, l.priceMaybeStale);
      } else if (check.unchecked > 0 && mounted) {
        toast(context, l.pricesPartlyUnchecked(check.unchecked)); // 2026-11-01 (М-11): часть цен не сверена
      }
    }
    final CheckoutResult result;
    try {
      result = await sales.checkout(
        cart: cart,
        shiftId: shift.id,
        method: method,
        received: payReceived,
        client: client,
        // Бонусы без сервера не списать — такая продажа только при связи (в очередь не встаёт).
        requireOnline: redeem > 0,
        deferForget: true, // 2026-11-01 (М-04): ключ стираем ниже, после очистки черновика
        promoCode: coupon?.code,
        prepayCashless: prepayCashless,
      );
    } on PriceChangedException catch (e) {
      // Сервер отказал: цена устарела, продажа НЕ проведена. Цены строк — из ответа сервера, нет их — запрашиваем карточки.
      final changes = e.changes.isNotEmpty ? e.changes : (await sales.checkPrices(baseCart)).changes;
      await _showPriceChanged(changes);
      return;
    } on CheckoutUnknownException {
      // Сервер не ответил — продажа могла пройти. Ключ сохранён: повтор той же оплаты второй раз не проведётся.
      if (mounted) toast(context, l.payOutcomeUnknown, error: true);
      _aiSink.report(const HandleOutcome(ToolStatus.error, unknown: true));
      return;
    } on CouponRejectedException catch (e) {
      // 2026-12-10 (купоны): сервер отказал по купону (использован на другой кассе, истёк, чужой клиент) — продажа не проведена, купон снимается, чек цел
      couponNotifier.drop();
      final msg = '${l.couponPayRefused} ${couponMessage(l, e.reason, detail: e.message)}';
      if (mounted) toast(context, msg, error: true);
      _aiSink.report(HandleOutcome.error(msg));
      return;
    } on ApiException catch (e) {
      // 2026-12-10 (коды смены сервера, П0): сервер закрыл смену — перечитываем её, чек не теряем, кассиру — «Открыть смену»
      if (e.isShiftClosedRefusal) {
        _aiSink.report(HandleOutcome.error(l.shiftClosedByServerBody));
        await _shiftClosedOnPay(shiftNotifier, shift.id);
        return;
      }
      if (mounted) toast(context, e.message, error: true);
      _aiSink.report(HandleOutcome.error(e.message));
      return;
    } catch (e) {
      if (mounted) toast(context, l.payOutcomeUnknown, error: true);
      _aiSink.report(const HandleOutcome(ToolStatus.error, unknown: true));
      return;
    }
    // Чек уже проведён (или в очереди) — корзину очищаем в любом случае, даже если экран успели закрыть;
    // дальше ошибки (бонусы, срок долга, журнал) не прячут экран «Оплачено».
    // 2026-11-01 (М-03): очищаем только тот же чек, что оплачен (не успели начать следующий); ключ забываем после записи
    // пустого черновика (М-04).
    final saleId = result.response == null ? null : str(result.response, 'id');
    final couponNote = couponNoteFrom(l, result.response); // 2026-12-10: «Купон …XA: −N сом · осталось …» из order_discounts ответа
    // 2026-11-01 (приёмка, Н-6): бонусы записываются в очередь на диск ДО стирания ключа продажи и до отправки — падение приложения
    // дальше не оставит выданную скидку без списания бонусов. Отправка — ниже, после «Оплачено»-подготовки.
    final bonusKeys = <String>[];
    final earnedBonus = client != null && _bonusEnabled && _bonusPercent > 0 ? (cart.total * _bonusPercent / 100 * 100).roundToDouble() / 100 : 0.0;
    if (client != null && _bonusEnabled) {
      for (final (delta, reason) in [(-redeem, 'redeem'), (earnedBonus, 'earn')]) {
        if (delta == 0) continue;
        // 2026-11-02 (М2-06): офлайн-продажа (чек в очереди) — начисление встаёт в очередь и уйдёт ПОСЛЕ чека, с id продажи; списание без связи
        // невозможно (продажа с бонусами только онлайн)
        if (result.queued && reason == 'redeem') continue;
        try {
          bonusKeys.add(
            await sales.queueBonus(clientId: client.id, delta: delta, reason: reason, saleId: saleId, keyRef: saleId ?? result.key, afterSale: result.queued ? result.key : null),
          );
        } catch (e) {
          // бонус не записался в очередь (ошибка базы) — след в журнале действий
          unawaited(Audit.log('error', 'Бонус ${delta.toStringAsFixed(2)} ($reason) не записан в очередь: $e'));
        }
      }
    }
    // 2026-11-01 (М2-05): если очистить чек не удалось (экран закрыт, ошибка), ключ НЕ стираем — иначе оплаченный чек остался бы без ключа
    // и следующая оплата дала бы вторую продажу; ключ уже помечен «проведено» (done) и достанется только тому же чеку после сбоя.
    var cleared = true;
    try {
      if (identical(ref.read(cartProvider), baseCart)) {
        cartNotifier.clear(force: true); // 2026-11-05 (М4-01): сама оплата чистит чек, пока он заморожен
        await cartNotifier.flush();
      } else {
        cleared = false; // 2026-11-02 (М3-01): чек изменился во время оплаты — ключ НЕ стираем (иначе оплата того же состава пройдёт второй раз)
      }
    } catch (e) {
      cleared = false;
      Audit.log('error', 'оплата: очистка чека: $e'); // 2026-11-05 (аудит №4, Р-1): сбой на денежном пути виден в журнале
    }
    if (cleared) {
      // 2026-11-01 (Н-1): стирание ключа — без ref; если не выполнится, ключ помечен done и после очистки чека считается «зомби» (М2-04)
      try {
        await sales.forgetPendingKey();
      } catch (e) {
        // не стёрся — помечен done, следующему такому же чеку не достанется
        Audit.log('error', 'оплата: ключ повтора не стёрт: $e'); // 2026-11-05 (Р-1)
      }
    }
    // 2026-10-29 (аудит мобилки, п. 1): сервер уже имел продажу с этим ключом — «проведено, сверьте», а не ошибка.
    if (result.reconcile && mounted) toast(context, ApiText.saleAlreadyPosted);
    try {
      // 14.10: журнал аудита.
      Audit.log(
        'sale',
        '${l.auditSale} ${result.number ?? ''} · ${method.api}${client == null ? '' : ' · ${client.display}'}${result.queued ? ' · offline' : ''}',
        amount: cart.total,
      );
      // 2026-10-22 (мобилка, деньги, К-3): как заплатили — для расчёта будущего возврата (доля скидки на чек, долг).
      if (saleId != null) {
        final prepaid = method == PayMethod.debt ? (received ?? 0) : cart.total;
        await ReturnLedger(db).rememberPayment(
          saleId: saleId,
          total: result.total,
          method: method.api,
          // 2026-12-13 (пакет Б): смешанная — обе части как приняты, для будущего возврата (наличные и безнал отдельно)
          paidCash: mixed != null ? mixed.cash : (method == PayMethod.card ? 0 : (prepaid < result.total ? prepaid : result.total)),
          paidNonCash: mixed != null ? mixed.card : (method == PayMethod.card ? result.total : 0),
          linesTotal: roundMoney(cart.subtotal - cart.lineDiscounts),
        );
      }
      // 13.10: бонусы клиента на сервере — сначала списание, потом начисление, с id продажи (как у кассы).
      // 2026-10-22: только у проведённой продажи (в очереди нет id продажи — начисление не к чему привязать).
      if (bonusKeys.isNotEmpty && !result.queued) {
        // 2026-11-01 (М-05): с ключом идемпотентности; записи уже в очереди (см. выше) — сбой связи оставляет их там, уйдут сами.
        // Начисление не зависит от списания: ошибка первого не отменяет второе.
        var queuedLeft = false;
        for (final key in bonusKeys) {
          try {
            if (!await sales.sendQueuedBonus(key)) queuedLeft = true;
          } on ApiException catch (e) {
            if (mounted) toast(context, e.message, error: true);
          }
        }
        if (queuedLeft && mounted) toast(context, l.bonusQueued);
      }
      if (method == PayMethod.debt) {
        await debtAccess.recordSale(session?.userId ?? '', debtAmount);
        // 2026-10-22 (мобилка, деньги): срок «Вернуть до» — в сделку долга (фоном, оплату не держит).
        if (client != null && saleId != null && debtDue != null && debtAmount > 0) {
          final sales = ref.read(salesRepoProvider);
          final warn = l.debtDueNotSaved;
          unawaited(
            sales.setDebtDue(clientId: client.id, saleId: saleId, due: debtDue).then((ok) {
              if (!ok) messenger?.showSnackBar(SnackBar(content: Text(warn)));
            }),
          );
        }
      }
    } catch (e) {
      // продажа проведена — второстепенное не мешает показать «Оплачено»
      Audit.log('error', 'оплата: после продажи (бонусы, журнал): $e'); // 2026-11-05 (Р-1)
    }
    shiftNotifier.refresh();
    // 2026-11-05 (М4-14): итог чека и сдача — из ответа сервера (result.total), а не из корзины: если правила сервера разошлись с
    // телефоном, покупатель получает сдачу с той суммы, что записал сервер. В очереди/«проведено, сверьте» суммы сервера нет — корзина.
    final paidTotal = result.queued || result.reconcile || result.total <= 0 ? cart.total : result.total;
    if ((paidTotal - cart.total).abs() > 0.009) {
      Audit.log('sale', 'Итог сервера ${money(paidTotal)} не совпал с корзиной телефона ${money(cart.total)} — чек и сдача по серверу');
    }
    // 2026-10-26 (голос-управление, В3б): чек проведён (или в очереди) — докладываем итог ручке ДО перехода на «Оплачено»
    _aiSink.report(
      HandleOutcome.ok({
        'total': result.total,
        'change': method == PayMethod.cash ? change(received ?? paidTotal, paidTotal) : 0.0,
        'number': result.number ?? '',
        'sale_id': saleId ?? '',
        'queued': result.queued,
      }),
    );
    if (!mounted) return;
    final receipt = Receipt.fromCart(
      session: session,
      cart: cart,
      number: result.number,
      payment: method.api,
      received: method == PayMethod.card ? null : (mixed != null ? mixed.cash : (method == PayMethod.cash ? (received ?? paidTotal) : (received ?? 0))),
      cashAmount: mixed?.cash,
      cardAmount: mixed?.card,
      client: client?.display ?? '',
      response: result.response,
      offline: result.queued,
      debtDue: debtDue,
      serverTotal: result.queued || result.reconcile ? null : paidTotal,
    );
    final sharePdf = _receipt == ReceiptTo.whatsapp;
    // 2026-10-22: сначала «Оплачено», потом PDF — ошибка отправки PDF больше не прячет сдачу.
    context.pushReplacement(
      '/paid',
      extra: PaidInfo(
        result,
        method == PayMethod.cash ? change(received ?? paidTotal, paidTotal) : 0,
        receipt,
        showQr: _receipt == ReceiptTo.qr,
        // 2026-11-05 (аудит №4, М6-08): сервер насчитал больше, чем получено наличными, — сколько доплатить
        shortfall: method == PayMethod.cash && received != null && received + 0.004 < paidTotal ? roundMoney(paidTotal - received) : 0,
        simple: widget.preset != null,
        couponNote: couponNote,
      ),
    );
    // 13.10, владелец: чек клиенту — PDF-файлом (WhatsApp, Telegram…), а не текстом.
    if (sharePdf) unawaited(shareReceiptPdf(receipt).catchError((_) {}));
  }
}

class PaidInfo {
  final CheckoutResult result;
  final double change;
  final Receipt receipt;

  /// Кассир выбрал «QR-код» — экран чека сразу показывает QR покупателю.
  final bool showQr;

  /// 2026-11-05 (М6-08): наличных получено меньше итога сервера — столько надо добрать (0 — всё сходится).
  final double shortfall;

  /// 2026-11-20 (Простой режим): оплата из Простого режима — сдача показывается очень крупно.
  final bool simple;

  /// 2026-12-10 (купоны): строка про купон из ответа сервера (маска, скидка, сколько применений осталось); null — купона не было.
  final String? couponNote;
  const PaidInfo(this.result, this.change, this.receipt, {this.showQr = false, this.shortfall = 0, this.simple = false, this.couponNote});
}

/// Чек проведён (или сохранён без связи — уйдёт на сервер сам).
class PaidScreen extends StatefulWidget {
  final PaidInfo info;
  const PaidScreen({super.key, required this.info});
  @override
  State<PaidScreen> createState() => _PaidScreenState();
}

class _PaidScreenState extends State<PaidScreen> {
  PaidInfo get info => widget.info;

  @override
  void initState() {
    super.initState();
    if (info.showQr) WidgetsBinding.instance.addPostFrameCallback((_) => _showQr());
    // 2026-10-20: печать чека сразу после оплаты, если включено в «Принтер чеков».
    WidgetsBinding.instance.addPostFrameCallback((_) => _autoPrint());
    // 2026-12-13: табло покупателя Sunmi — «Сдача» и «Спасибо!» (сумма и сдача те же, что на этом экране)
    WidgetsBinding.instance.addPostFrameCallback((_) {
      if (mounted) customerDisplayOfContext(context)?.paid(total: info.result.total > 0 ? info.result.total : info.receipt.total, change: info.change);
    });
  }

  Future<void> _autoPrint() async {
    final service = ProviderScope.containerOf(context, listen: false).read(printerProvider);
    final c = await service.load();
    if (!c.ready || !mounted) return;
    // 2026-10-22 (мобилка, админ): П6 — после продажи за наличные ящик открывается (с чеком или без автопечати).
    if (c.autoPrint) {
      await _print(service, c);
    } else {
      try {
        await service.drawerAfterSale(info.receipt, c);
      } catch (e) {
        Audit.log('error', 'pay: _autoPrint: $e'); // 2026-12-11 (аудит раунда 4, О-1): раньше ошибка глоталась молча; поведение прежнее
        // ящик не открылся — продажа уже проведена
      }
    }
  }

  /// 2026-11-05 (М5-07): неудачная автопечать не пропадает вместе со всплывающим сообщением — на экране «Оплачено» остаётся красная
  /// плашка «Чек не напечатан» с причиной и кнопкой «Повторить печать», пока кассир не закроет экран.
  String? _printError;
  bool _printing = false;

  Future<void> _print(PrinterService service, PrinterConfig c) async {
    if (_printing) return;
    _printing = true;
    try {
      // 2026-11-26: ссылка на красивый чек — из ответа checkout; нет её — запрос share-link (до 6 с, без связи печатаем без QR)
      final r = await receiptWithLink(context, info.receipt);
      await service.printReceipt(r, config: c, afterSale: true);
      if (!mounted) return;
      if (_printError != null) setState(() => _printError = null);
      toast(context, context.l.prnSent);
    } on PrinterException catch (e) {
      if (mounted) setState(() => _printError = printerProblemText(context.l, e));
    } finally {
      _printing = false;
    }
  }

  Future<void> _printAgain() async {
    final service = ProviderScope.containerOf(context, listen: false).read(printerProvider);
    final c = await service.load();
    if (!mounted) return;
    if (!c.ready) {
      toast(context, context.l.prnErrNotConfigured, error: true);
      return;
    }
    await _print(service, c);
  }

  // 2026-10-26 (живой аудит, П4, Н-3): номер чека везде как на кассе — с нулями («№001601»), а не «№1601» в одном месте
  // и «№001601» в другом
  String get _checkTitle => '${context.l.check} №${info.receipt.numberText}';

  void _showQr() => ReceiptQrScreen.show(
    context,
    receipt: info.receipt,
    title: '$_checkTitle · ${money(info.result.total)} ${context.l.som}',
  );

  @override
  Widget build(BuildContext context) {
    final l = context.l;
    final pal = context.pal;
    final queued = info.result.queued;
    // 2026-10-26 (живой аудит, П4, В-8): экран «Оплачено» прокручивается — в альбомной ориентации кнопки не уходят за край
    return Scaffold(
      body: SafeArea(
        child: CustomScrollView(
          slivers: [
            SliverFillRemaining(
              hasScrollBody: false,
              child: Padding(
                // 2026-12-13 (T2 Mini): на широком экране кнопки не тянутся во всю ширину
                padding: EdgeInsets.symmetric(vertical: 20, horizontal: ((MediaQuery.sizeOf(context).width - 640) / 2).clamp(20, double.infinity)),
                child: Column(
                  children: [
                    const Spacer(),
                    TweenAnimationBuilder<double>(
                      tween: Tween(begin: 0, end: 1),
                      duration: const Duration(milliseconds: 700),
                      curve: Curves.elasticOut,
                      builder: (c, t, child) => Transform.scale(scale: t, child: child),
                      child: CircleAvatar(
                        radius: 44,
                        backgroundColor: queued ? pal.warnSoft : pal.successSoft,
                        child: Icon(queued ? Icons.cloud_upload_outlined : Icons.check_rounded, size: 48, color: queued ? pal.warn : pal.success),
                      ),
                    ),
                    const SizedBox(height: 18),
                    Text(
                      queued ? l.savedOffline : l.paidOk,
                      textAlign: TextAlign.center,
                      style: const TextStyle(fontSize: 22, fontWeight: FontWeight.w800),
                    ),
                    const SizedBox(height: 6),
                    Text(
                      queued ? l.savedOfflineHint : '$_checkTitle · ${money(info.result.total)} ${l.som}',
                      textAlign: TextAlign.center,
                      style: TextStyle(color: pal.textSoft),
                    ),
                    if (info.couponNote != null) ...[
                      const SizedBox(height: 8),
                      Text(info.couponNote!, key: const Key('paidCoupon'), textAlign: TextAlign.center, style: TextStyle(color: pal.success, fontWeight: FontWeight.w700)),
                    ],
                    if (info.change > 0) ...[
                      const SizedBox(height: 18),
                      Text(
                        '${l.change}: ${money(info.change)} ${l.som}',
                        key: const Key('paidChange'),
                        textAlign: TextAlign.center,
                        // 2026-11-20 (Простой режим, М8): сдача 44 px — видно на солнце и одной рукой
                        style: TextStyle(fontSize: info.simple ? 44 : 26, fontWeight: FontWeight.w800, color: pal.success),
                      ),
                    ],
                    if (info.shortfall > 0) ...[
                      const SizedBox(height: 14),
                      Container(
                        key: const Key('payShortfall'),
                        padding: const EdgeInsets.all(12),
                        decoration: BoxDecoration(color: pal.dangerSoft, borderRadius: BorderRadius.circular(12)),
                        child: Row(
                          children: [
                            Icon(Icons.error_outline_rounded, color: pal.danger),
                            const SizedBox(width: 8),
                            Expanded(
                              child: Text(
                                l.payShortfall(money(info.result.total), money(info.shortfall)),
                                style: TextStyle(color: pal.danger, fontWeight: FontWeight.w800, fontSize: 13.5),
                              ),
                            ),
                          ],
                        ),
                      ),
                    ],
                    // 2026-11-05 (сервер ceba67c): сервер склеил одинаковые строки — тихая подсказка (чек и сумма верны)
                    if (info.result.linesMerged) ...[
                      const SizedBox(height: 10),
                      Text(l.payLinesMerged, key: const Key('linesMerged'), style: TextStyle(color: pal.textSoft, fontSize: 12.5), textAlign: TextAlign.center),
                    ],
                    // 2026-10-27 (ревью М-6): остаток после продажи штуки из упаковки не сошёлся с сервером — жёлтая плашка
                    if (info.result.stockWarnings.isNotEmpty) ...[
                      const SizedBox(height: 14),
                      Container(
                        key: const Key('packStockWarn'),
                        padding: const EdgeInsets.all(12),
                        decoration: BoxDecoration(color: pal.warnSoft, borderRadius: BorderRadius.circular(12)),
                        child: Row(
                          crossAxisAlignment: CrossAxisAlignment.start,
                          children: [
                            Icon(Icons.warning_amber_rounded, color: pal.warn),
                            const SizedBox(width: 8),
                            Expanded(
                              child: Text(
                                l.pieceStockMismatch(info.result.stockWarnings.map((w) => '${w.name} (${qtyText(w.expected)} → ${qtyText(w.actual)})').join('; ')),
                                style: TextStyle(color: pal.warn, fontWeight: FontWeight.w700, fontSize: 13),
                              ),
                            ),
                          ],
                        ),
                      ),
                    ],
                    if (_printError != null) ...[
                      const SizedBox(height: 14),
                      Container(
                        key: const Key('receiptNotPrinted'),
                        padding: const EdgeInsets.all(12),
                        decoration: BoxDecoration(color: pal.dangerSoft, borderRadius: BorderRadius.circular(12)),
                        child: Row(
                          crossAxisAlignment: CrossAxisAlignment.start,
                          children: [
                            Icon(Icons.print_disabled_outlined, color: pal.danger),
                            const SizedBox(width: 8),
                            Expanded(
                              child: Column(
                                crossAxisAlignment: CrossAxisAlignment.start,
                                children: [
                                  Text(l.prnNotPrinted, style: TextStyle(color: pal.danger, fontWeight: FontWeight.w800)),
                                  Text(_printError!, style: TextStyle(color: pal.danger, fontSize: 12.5)),
                                  const SizedBox(height: 6),
                                  OutlinedButton(onPressed: _printAgain, child: Text(l.prnPrintAgain)),
                                ],
                              ),
                            ),
                          ],
                        ),
                      ),
                    ],
                    const Spacer(),
                    const SizedBox(height: 16),
                    // 13.10: чек целиком — как бумажная лента (ReceiptScreen).
                    OutlinedButton.icon(
                      style: OutlinedButton.styleFrom(minimumSize: const Size.fromHeight(50)),
                      onPressed: () => ReceiptScreen.show(context, info.receipt),
                      icon: const Icon(Icons.receipt_long_outlined),
                      label: Text(l.showReceipt, maxLines: 1, overflow: TextOverflow.ellipsis),
                    ),
                    const SizedBox(height: 10),
                    // 2026-10-20: печать на принтер чеков (Bluetooth / сеть / USB); 2026-10-26: «Печать», «QR», «PDF» — короткие подписи
                    ReceiptActionBar(receipt: info.receipt, qrTitle: '$_checkTitle · ${money(info.result.total)} ${l.som}', afterSale: true),
                    const SizedBox(height: 10),
                    FilledButton(key: const Key('newCheckBtn'), onPressed: () => context.go('/sale'), child: Text(l.newCheck)), // 2026-11-05 (E2E)
                  ],
                ),
              ),
            ),
          ],
        ),
      ),
    );
  }
}

class _Choice extends StatelessWidget {
  final IconData icon;
  final String label;
  final bool selected;
  final VoidCallback onTap;
  const _Choice({required this.icon, required this.label, required this.selected, required this.onTap});
  @override
  Widget build(BuildContext context) => Material(
    // 14.10, обход мобилки: в тёмной теме выбранный способ (тёмно-синий на тёмном) почти не отличался — жёлтая рамка.
    color: selected ? (context.pal.dark ? context.pal.accentSoft : T.navy) : context.pal.panel,
    shape: RoundedRectangleBorder(
      borderRadius: BorderRadius.circular(12),
      side: BorderSide(color: selected ? (context.pal.dark ? T.accent : T.navy) : context.pal.border, width: selected ? 2 : 1),
    ),
    child: InkWell(
      borderRadius: BorderRadius.circular(12),
      onTap: onTap,
      child: Padding(
        padding: const EdgeInsets.symmetric(vertical: 12),
        child: Column(
          children: [
            Icon(icon, color: selected ? T.accent : null),
            const SizedBox(height: 4),
            Text(
              label,
              maxLines: 1, // 2026-12-13 (пакет Б): четыре способа в ряд — подпись не переносится
              overflow: TextOverflow.ellipsis,
              style: TextStyle(fontWeight: FontWeight.w700, fontSize: 12.5, color: selected ? Colors.white : null),
            ),
          ],
        ),
      ),
    ),
  );
}

/// Выбор клиента для продажи в долг: поиск по имени и телефону, новый клиент.
class _ClientPicker extends ConsumerStatefulWidget {
  /// 2026-10-21: для КП и счёта — в «Новом клиенте» ещё компания и ИНН.
  final bool requisites;
  const _ClientPicker({this.requisites = false});
  @override
  ConsumerState<_ClientPicker> createState() => _ClientPickerState();
}

class _ClientPickerState extends ConsumerState<_ClientPicker> {
  final _q = TextEditingController();
  List<Client> _list = [];
  bool _loading = false;
  String? _error;

  /// 2026-10-26 (живой аудит, П4, С-4): долги клиентов (clientId → сумма) — в списке видно, кто уже должен.
  /// Только для продажи; в КП и счетах долги не нужны. Не загрузились (нет связи/прав) — список без долгов.
  Map<String, double> _debts = const {};

  @override
  void initState() {
    super.initState();
    _search();
    if (!widget.requisites) _loadDebts();
  }

  Future<void> _loadDebts() async {
    try {
      final rows = await ref.read(opsRepoProvider).debtors();
      if (mounted) setState(() => _debts = {for (final d in rows) d.clientId: d.debt});
    } catch (e) {
      Audit.log('error', 'pay: _loadDebts: $e'); // 2026-12-11 (аудит раунда 4, О-1): раньше ошибка глоталась молча; поведение прежнее
      // долги не показываем
    }
  }

  Future<void> _search() async {
    setState(() => _loading = true);
    try {
      final r = await ref.read(salesRepoProvider).clients(_q.text);
      if (mounted) setState(() => _list = r);
    } on ApiException catch (e) {
      if (mounted) setState(() => _error = e.message);
    } finally {
      if (mounted) setState(() => _loading = false);
    }
  }

  Future<void> _create() async {
    // 2026-10-21: общее окно «Новый клиент» (см. createClientDialog) — то же для продажи в долг и для КП.
    final c = await createClientDialog(context, initial: _q.text, requisites: widget.requisites);
    if (c != null && mounted) Navigator.pop(context, c);
  }

  @override
  Widget build(BuildContext context) {
    final l = context.l;
    final pal = context.pal;
    final media = MediaQuery.of(context);
    // высота: три четверти экрана, но не выше свободного места над клавиатурой и под строкой состояния
    final maxH = media.size.height - media.padding.top - media.viewInsets.bottom - 8;
    final height = maxH < media.size.height * .75 ? maxH : media.size.height * .75;
    return Padding(
      padding: EdgeInsets.only(bottom: media.viewInsets.bottom),
      child: SizedBox(
        height: height,
        child: Column(
          children: [
            // 2026-10-26 (живой аудит, П4, С-4): заголовок «Клиент» и «Закрыть» — окно можно закрыть, не выбирая
            Padding(
              padding: const EdgeInsets.fromLTRB(16, 4, 8, 0),
              child: Row(
                children: [
                  Expanded(child: Text(l.client, style: const TextStyle(fontWeight: FontWeight.w800, fontSize: 18))),
                  TextButton(
                    style: TextButton.styleFrom(minimumSize: const Size(64, 48), foregroundColor: pal.text),
                    onPressed: () => Navigator.pop(context),
                    child: Text(l.closeBtn),
                  ),
                ],
              ),
            ),
            Padding(
              padding: const EdgeInsets.fromLTRB(16, 4, 16, 8),
              child: Row(
                children: [
                  Expanded(
                    child: TextField(
                      controller: _q,
                      autofocus: true,
                      onSubmitted: (_) => _search(),
                      decoration: InputDecoration(hintText: l.clientSearch, prefixIcon: const Icon(Icons.search_rounded)),
                    ),
                  ),
                  const SizedBox(width: 8),
                  IconButton.filled(
                    tooltip: l.newClient,
                    style: IconButton.styleFrom(backgroundColor: context.pal.heroBg, side: BorderSide(color: context.pal.heroBorder), fixedSize: const Size(48, 48)), // 2026-12-11: тёмная тема — не T.navy (= фон окна)
                    onPressed: _create,
                    icon: const Icon(Icons.person_add_alt_1, color: T.accent),
                  ),
                ],
              ),
            ),
            if (_loading) const LinearProgressIndicator(),
            if (_error != null)
              Padding(
                padding: const EdgeInsets.all(12),
                child: Text(_error!, style: TextStyle(color: pal.danger)),
              ),
            // 2026-10-21, владелец: «КП — создание нового контакта» — кнопка «+» без подписи была незаметна. Если клиента нет
            // в списке — строка «Новый клиент «…»» прямо в результатах поиска.
            if (!_loading && _list.isEmpty)
              ListTile(
                leading: const Icon(Icons.person_add_alt_1),
                title: Text(_q.text.trim().isEmpty ? l.newClient : '${l.newClient} «${_q.text.trim()}»', style: const TextStyle(fontWeight: FontWeight.w700)),
                subtitle: Text(l.nothingFound),
                onTap: _create,
              ),
            Expanded(
              child: ListView.builder(
                itemCount: _list.length,
                itemBuilder: (c, i) {
                  final cl = _list[i];
                  final debt = _debts[cl.id] ?? 0;
                  final info = [cl.phone, cl.company, if (cl.inn.isNotEmpty) '${l.innLabel} ${cl.inn}'].where((x) => x.isNotEmpty).join(' · ');
                  return ListTile(
                    title: Text(cl.name, style: const TextStyle(fontWeight: FontWeight.w600)),
                    subtitle: info.isEmpty && debt <= 0
                        ? null
                        : Column(
                            crossAxisAlignment: CrossAxisAlignment.start,
                            children: [
                              if (info.isNotEmpty) Text(info),
                              if (debt > 0) Text(l.clientDebtLine(money(debt)), style: TextStyle(color: pal.danger, fontWeight: FontWeight.w700)),
                            ],
                          ),
                    onTap: () => Navigator.pop(context, debt > 0 ? cl.withDebt(debt) : cl),
                  );
                },
              ),
            ),
          ],
        ),
      ),
    );
  }
}

/// 13.10: выбор клиента из NurCRM — тот же список, что при оплате (для КП и счетов).
Future<Client?> pickClient(BuildContext context, {bool requisites = false}) =>
    showModalBottomSheet<Client>(context: context, isScrollControlled: true, useSafeArea: true, builder: (_) => _ClientPicker(requisites: requisites));

/// 2026-10-21, владелец: «КП — создание нового контакта». Окно «Новый клиент»: имя, телефон, для КП/счёта — компания и ИНН.
/// Сохраняет в NurCRM (POST api/main/clients/) и возвращает клиента — экран выбирает его сразу. Клиент с тем же телефоном
/// уже есть — берём его, без дубля. Нет связи: при [requisites] клиент возвращается без id (записан только в документ),
/// иначе — ошибка и null. Повторное нажатие «Сохранить», пока идёт запрос, ничего не делает.
Future<Client?> createClientDialog(BuildContext context, {String initial = '', bool requisites = false}) =>
    showDialog<Client>(context: context, builder: (_) => _NewClientDialog(initial: initial, requisites: requisites));

String _digits(String s) => s.replaceAll(RegExp(r'\D'), '');

/// Тот же ли телефон: последние 9 цифр («0700 123 456» = «+996 700 123 456»).
bool samePhone(String a, String b) {
  final x = _digits(a), y = _digits(b);
  if (x.length < 6 || y.length < 6) return false;
  String tail(String s) => s.length > 9 ? s.substring(s.length - 9) : s;
  return tail(x) == tail(y);
}

class _NewClientDialog extends ConsumerStatefulWidget {
  final String initial;
  final bool requisites;
  const _NewClientDialog({this.initial = '', this.requisites = false});
  @override
  ConsumerState<_NewClientDialog> createState() => _NewClientDialogState();
}

class _NewClientDialogState extends ConsumerState<_NewClientDialog> {
  // В строку поиска часто вводят телефон — тогда он идёт в поле «Телефон», иначе в «Имя».
  late final bool _initialIsPhone = RegExp(r'^[\d\s+()-]{6,}$').hasMatch(widget.initial.trim());
  late final _name = TextEditingController(text: _initialIsPhone ? '' : widget.initial.trim());
  late final _phone = TextEditingController(text: _initialIsPhone ? widget.initial.trim() : '');
  final _company = TextEditingController();
  final _inn = TextEditingController();
  bool _busy = false;
  String? _error;

  Future<void> _save() async {
    if (_busy) return;
    final l = context.l;
    final name = _name.text.trim().isNotEmpty ? _name.text.trim() : _company.text.trim();
    if (name.isEmpty) {
      setState(() => _error = l.clientNameRequired);
      return;
    }
    setState(() {
      _busy = true;
      _error = null;
    });
    final repo = ref.read(salesRepoProvider);
    final phone = _phone.text.trim();
    try {
      final digits = _digits(phone);
      if (digits.length >= 6) {
        // Поиск по последним 9 цифрам: в NurCRM номер мог быть записан как «0555…» или «+996 555…».
        final tail = digits.length > 9 ? digits.substring(digits.length - 9) : digits;
        final same = (await repo.clients(tail)).where((c) => samePhone(c.phone, phone)).firstOrNull;
        if (same != null) {
          if (mounted) {
            toast(context, l.clientExists);
            Navigator.pop(context, same);
          }
          return;
        }
      }
      final c = await repo.createClient(name, phone, company: _company.text, inn: _inn.text);
      if (mounted) {
        toast(context, l.clientSaved);
        Navigator.pop(context, c);
      }
    } on ApiException catch (e) {
      if (!mounted) return;
      if (widget.requisites) {
        toast(context, l.clientLocalOnly, error: true);
        Navigator.pop(context, Client('', name, phone, company: _company.text.trim(), inn: _inn.text.trim()));
      } else {
        setState(() {
          _busy = false;
          _error = e.message;
        });
      }
    }
  }

  @override
  Widget build(BuildContext context) {
    final innBad = _inn.text.trim().isNotEmpty && !RegExp(r'^\d{10,14}$').hasMatch(_inn.text.trim());
    // Правило редизайна 4: жёлтый текст на светлом не читается — «Отмена» и подпись поля тёмные (только в этом окне).
    final pal = context.pal;
    final theme = Theme.of(context);
    return Theme(
      data: theme.copyWith(
        textButtonTheme: TextButtonThemeData(style: TextButton.styleFrom(foregroundColor: pal.text)),
        inputDecorationTheme: theme.inputDecorationTheme.copyWith(floatingLabelStyle: TextStyle(color: pal.textSoft, fontWeight: FontWeight.w600)),
      ),
      child: _dialog(context, innBad),
    );
  }

  Widget _dialog(BuildContext context, bool innBad) {
    final l = context.l;
    return AlertDialog(
      title: Text(l.newClient),
      scrollable: true,
      content: Column(
        mainAxisSize: MainAxisSize.min,
        children: [
          TextField(
            controller: _name,
            autofocus: true,
            textCapitalization: TextCapitalization.words,
            textInputAction: TextInputAction.next,
            decoration: InputDecoration(labelText: l.clientName),
          ),
          const SizedBox(height: 8),
          TextField(
            controller: _phone,
            keyboardType: TextInputType.phone,
            textInputAction: widget.requisites ? TextInputAction.next : TextInputAction.done,
            onSubmitted: widget.requisites ? null : (_) => _save(),
            decoration: InputDecoration(labelText: l.phone, hintText: '0700 123 456'),
          ),
          if (widget.requisites) ...[
            const SizedBox(height: 8),
            TextField(
              controller: _company,
              textInputAction: TextInputAction.next,
              decoration: InputDecoration(labelText: l.companyLabel),
            ),
            const SizedBox(height: 8),
            TextField(
              controller: _inn,
              keyboardType: TextInputType.number,
              textInputAction: TextInputAction.done,
              onChanged: (_) => setState(() {}),
              onSubmitted: (_) => _save(),
              decoration: InputDecoration(labelText: l.innLabel, helperText: innBad ? l.innDigits : null),
            ),
          ],
          if (_error != null)
            Padding(
              padding: const EdgeInsets.only(top: 8),
              child: Text(_error!, style: TextStyle(color: context.pal.danger)),
            ),
        ],
      ),
      actions: [
        TextButton(onPressed: _busy ? null : () => Navigator.pop(context), child: Text(l.cancel)),
        FilledButton(
          style: FilledButton.styleFrom(minimumSize: const Size(110, 44)),
          onPressed: _busy ? null : _save,
          child: _busy ? const SizedBox(width: 18, height: 18, child: CircularProgressIndicator(strokeWidth: 2)) : Text(l.save),
        ),
      ],
    );
  }
}
