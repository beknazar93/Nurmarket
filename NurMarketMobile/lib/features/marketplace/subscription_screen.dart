import 'dart:async';

import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:url_launcher/url_launcher.dart';
import 'package:uuid/uuid.dart';

import '../../core/api/api_client.dart';
import '../../core/providers.dart';
import '../../core/theme/tokens.dart';
import '../../core/util/audit.dart';
import '../../l10n/app_localizations.dart';
import '../../core/util/ui.dart';
import 'billing.dart';
import 'marketplace_state.dart' show marketplaceProvider;

/// 2026-12-11 (аудит 11.12, функциональность): оплата подписки на 1 / 3 / 6 / 12 месяцев счётом ELQR — как окно «Подписка» кассы
/// (SubscriptionWindow): тариф и срок с готовыми ценами сервера (скидки за срок и месяцы в подарок), комиссия банка сверху, счёт с Idempotency-Key
/// по паре «тариф + срок», QR и опрос статуса раз в 3 секунды, экран «Оплачено». Платит владелец или администратор. Своих цен и скидок нет.
final billingRepoProvider = Provider((ref) => BillingRepository(ref.watch(apiProvider)));

class SubscriptionScreen extends ConsumerStatefulWidget {
  /// Для проверок: опрос статуса — чаще и без ожидания.
  final Duration pollEvery;
  final Duration paidHold;
  const SubscriptionScreen({super.key, this.pollEvery = const Duration(seconds: 3), this.paidHold = const Duration(seconds: 2)});
  @override
  ConsumerState<SubscriptionScreen> createState() => _SubscriptionScreenState();
}

enum _Page { loading, choose, pay, paid, notConnected, failed }

class _SubscriptionScreenState extends ConsumerState<SubscriptionScreen> {
  _Page _page = _Page.loading;
  BillingConfig? _config;
  String? _planCode;
  int _months = 1;
  BillingInvoice? _invoice;
  String? _error;
  bool _creating = false;
  bool _polling = false;
  DateTime? _validUntil;
  Timer? _poll;
  Timer? _clock;
  Duration _left = Duration.zero;
  final _attempt = BillingAttemptKey(() => const Uuid().v4().replaceAll('-', ''));
  late final BillingRepository _repo = ref.read(billingRepoProvider);

  @override
  void initState() {
    super.initState();
    WidgetsBinding.instance.addPostFrameCallback((_) => _loadConfig());
  }

  @override
  void dispose() {
    _stopTimers();
    // Неоплаченный счёт без ответа банка закрываем на сервере (как касса при закрытии окна); ошибки не важны.
    final inv = _invoice;
    if (inv != null && inv.status == BillingStatus.pending && inv.id.isNotEmpty) {
      unawaited(_repo.cancel(inv.id).then<void>((_) {}).catchError((_) {}));
    }
    super.dispose();
  }

  void _stopTimers() {
    _poll?.cancel();
    _clock?.cancel();
    _poll = null;
    _clock = null;
  }

  String _lang() => Localizations.localeOf(context).languageCode;

  Future<void> _loadConfig() async {
    setState(() {
      _page = _Page.loading;
      _error = null;
    });
    try {
      final cfg = await _repo.config(lang: _lang());
      if (!mounted) return;
      if (!cfg.available || cfg.plans.isEmpty) {
        setState(() {
          _config = cfg;
          _page = _Page.notConnected;
        });
        return;
      }
      final cur = cfg.currentPlan;
      _planCode = cfg.plan(_planCode) != null ? _planCode : (cur != null && cfg.plan(cur) != null ? cur : cfg.plans.first.code);
      final terms = cfg.termsFor(_planCode);
      if (!terms.contains(_months)) _months = terms.first;
      setState(() {
        _config = cfg;
        _validUntil = cfg.validUntil ?? _validUntil;
        _page = _Page.choose;
      });
    } catch (e) {
      if (!mounted) return;
      if (e is ApiException && classifyBilling(e) == BillingError.unavailable) {
        setState(() => _page = _Page.notConnected);
        return;
      }
      setState(() {
        _error = _errText(e);
        _page = _Page.failed;
      });
    }
  }

  String _errText(Object e) {
    final l = context.l;
    return switch (classifyBilling(e)) {
      BillingError.unavailable => l.srvErrBillingUnavailable,
      BillingError.invalidTerm => l.srvErrBillingInvalid,
      BillingError.planUnknown => l.srvErrPlanUnknown,
      BillingError.tooMany => l.srvErrTooManyInvoices,
      BillingError.bankUnavailable => l.srvErrBankUnavailable,
      BillingError.invoiceFinal => l.srvErrInvoiceFinal,
      BillingError.noRights => l.subNoRights,
      BillingError.other => e is ApiException && e.status != null ? e.message : l.apiNoConnection,
    };
  }

  Future<void> _create() async {
    if (_creating || _page != _Page.choose) return;
    setState(() {
      _creating = true;
      _error = null;
    });
    // Один ключ на пару «тариф + срок»: повторное нажатие или повтор после обрыва связи — тот же ключ, счёт не задваивается.
    final key = _attempt.forPair(_planCode, _months);
    try {
      final inv = await _repo.createInvoice(_months, _planCode, key);
      _attempt.reset();
      if (!mounted) return;
      _showInvoice(inv);
    } catch (e) {
      if (!mounted) return;
      final definite = e is ApiException && e.status != null && e.status! < 500;
      if (definite || classifyBilling(e) == BillingError.bankUnavailable) _attempt.reset(); // определённый ответ — следующая попытка новым счётом
      if (e is ApiException && classifyBilling(e) == BillingError.unavailable) {
        setState(() => _page = _Page.notConnected);
        return;
      }
      var text = _errText(e);
      final retryable = e is! ApiException || e.status == null || (e.status! >= 500 && classifyBilling(e) != BillingError.bankUnavailable);
      if (retryable) text += '\n${context.l.subRetryHint}';
      setState(() => _error = text);
    } finally {
      if (mounted) setState(() => _creating = false);
    }
  }

  void _showInvoice(BillingInvoice inv) {
    setState(() {
      _invoice = inv;
      _page = _Page.pay;
    });
    _applyStatus(inv);
    if (!inv.isFinal) {
      _poll = Timer.periodic(widget.pollEvery, (_) => _pollOnce());
      _clock = Timer.periodic(const Duration(seconds: 1), (_) => _tick());
      _tick();
    }
  }

  Future<void> _pollOnce() async {
    final cur = _invoice;
    if (_polling || cur == null || cur.isFinal || !mounted) return;
    _polling = true;
    try {
      final fresh = await _repo.invoice(cur.id);
      if (!mounted) return;
      // QR и ссылка банка остаются от создания счёта, из опроса берутся статус и сроки
      final merged = fresh.copyWith(qrImage: cur.qrImage, qrLink: cur.qrLink);
      setState(() => _invoice = _keepLines(cur, merged));
      _applyStatus(_invoice!);
    } catch (e) {
      // связь пропала — следующий опрос через 3 секунды; счёт остаётся
      Audit.logThrottled('billing.poll', 'billing: SubscriptionScreen._pollOnce: $e'); // 2026-12-16 (аудит 16.12, п. 13): раньше молча; опрос каждые 3 с — запись не чаще раза в минуту
    } finally {
      _polling = false;
    }
  }

  /// Опрос может не прислать строки счёта — тогда остаются строки, полученные при создании.
  BillingInvoice _keepLines(BillingInvoice old, BillingInvoice fresh) => fresh.lines.isNotEmpty && fresh.amount > 0
      ? fresh
      : BillingInvoice(
          id: fresh.id.isEmpty ? old.id : fresh.id,
          status: fresh.status,
          months: fresh.months > 0 ? fresh.months : old.months,
          extendMonths: fresh.extendMonths ?? old.extendMonths,
          amount: fresh.amount > 0 ? fresh.amount : old.amount,
          bankFee: fresh.bankFee ?? old.bankFee,
          lines: fresh.lines.isNotEmpty ? fresh.lines : old.lines,
          qrImage: old.qrImage,
          qrLink: old.qrLink,
          expiresAt: fresh.expiresAt ?? old.expiresAt,
          validUntil: fresh.validUntil ?? old.validUntil,
          error: fresh.error,
        );

  void _tick() {
    final inv = _invoice;
    if (inv == null || inv.isFinal) return;
    final exp = inv.expiresAt;
    if (exp == null) return;
    var left = exp.difference(DateTime.now());
    if (left < Duration.zero) left = Duration.zero;
    if (mounted) setState(() => _left = left);
    if (exp.isBefore(DateTime.now())) {
      unawaited(_pollOnce());
      // сервер ещё не закрыл счёт, а срок давно вышел и оплаты нет — считаем счёт просроченным здесь
      if (inv.status == BillingStatus.pending && DateTime.now().difference(exp) > const Duration(seconds: 10)) {
        _applyStatus(inv.copyWith(status: BillingStatus.expired));
      }
    }
  }

  void _applyStatus(BillingInvoice inv) {
    if (!mounted) return;
    if (inv.isFinal) _stopTimers();
    if (inv.status == BillingStatus.paid) {
      _onPaid(inv);
    } else if (inv.isFinal) {
      setState(() => _invoice = inv);
    }
  }

  Future<void> _onPaid(BillingInvoice inv) async {
    if (_page == _Page.paid) return;
    _stopTimers();
    _validUntil = inv.validUntil ?? _validUntil;
    setState(() {
      _invoice = inv;
      _page = _Page.paid;
    });
    // дата «до» — из ответа счёта; нет её — перечитываем billing/config/
    if (inv.validUntil == null) {
      try {
        final cfg = await _repo.config(lang: _lang());
        if (mounted) setState(() => _validUntil = cfg.validUntil ?? _validUntil);
      } catch (e) {
        // дата подтянется при следующем открытии экрана
        Audit.log('error', 'billing: SubscriptionScreen.validUntil: $e'); // 2026-12-16 (аудит 16.12, п. 13): раньше молча; поведение прежнее
      }
    }
    unawaited(ref.read(marketplaceProvider.notifier).load()); // тариф и модули компании могли измениться
  }

  Future<void> _cancelInvoice() async {
    final inv = _invoice;
    if (inv == null) return;
    _stopTimers();
    try {
      await _repo.cancel(inv.id);
    } catch (e) {
      // счёт уже оплачен или обрабатывается — экран покажет результат опросом ниже
      Audit.log('error', 'billing: SubscriptionScreen.cancel: $e'); // 2026-12-16 (аудит 16.12, п. 13): раньше молча; поведение прежнее
    }
    if (!mounted) return;
    setState(() {
      _invoice = null;
      _page = _Page.choose;
    });
  }

  Future<void> _newQr() async {
    setState(() {
      _invoice = null;
      _page = _Page.choose;
    });
    await _create();
  }

  Future<void> _openBank() async {
    final u = Uri.tryParse(_invoice?.qrLink ?? '');
    if (u != null && (u.scheme == 'https' || u.scheme == 'http')) await launchUrl(u, mode: LaunchMode.externalApplication);
  }

  Future<void> _copyLink() async {
    final link = _invoice?.qrLink;
    if (link == null || link.isEmpty) return;
    await Clipboard.setData(ClipboardData(text: link));
    if (mounted) toast(context, context.l.subLinkCopied);
  }

  // ------------------------------------------------------------------ вид

  String _day(DateTime d) => '${d.day.toString().padLeft(2, '0')}.${d.month.toString().padLeft(2, '0')}.${d.year}';
  String _sum(double v) => '${money(v)} ${context.l.som}';
  String _mmss(Duration d) => '${d.inMinutes.toString().padLeft(2, '0')}:${(d.inSeconds % 60).toString().padLeft(2, '0')}';

  @override
  Widget build(BuildContext context) {
    final l = context.l;
    final p = context.pal;
    final until = _validUntil;
    return Scaffold(
      appBar: ScreenTitle(l.subTitle, subtitle: until == null ? null : l.subValidUntil(_day(until))),
      body: MaxWidthBody(
        child: ListView(
          key: const Key('subscriptionList'),
          padding: const EdgeInsets.fromLTRB(16, 4, 16, 28),
          children: [
            if (_error != null && _page != _Page.choose)
              Padding(padding: const EdgeInsets.only(bottom: 10), child: Text(_error!, style: TextStyle(color: p.danger, fontSize: 13.5, height: 1.35))),
            ...switch (_page) {
              _Page.loading => [const Padding(padding: EdgeInsets.only(top: 40), child: Center(child: CircularProgressIndicator()))],
              _Page.notConnected => [_note(l.srvErrBillingUnavailable)],
              _Page.failed => [
                _note(_error ?? l.apiNoConnection),
                const SizedBox(height: 12),
                OutlinedButton(onPressed: _loadConfig, child: Text(l.retry)),
              ],
              _Page.choose => _choose(l, p),
              _Page.pay => _pay(l, p),
              _Page.paid => _paidView(l, p),
            },
          ],
        ),
      ),
    );
  }

  Widget _note(String text) => Padding(padding: const EdgeInsets.only(top: 12), child: Text(text, style: TextStyle(fontSize: 14.5, height: 1.4, color: context.pal.textSoft)));

  List<Widget> _choose(AppLocalizations l, Palette p) {
    final cfg = _config!;
    final terms = cfg.termsFor(_planCode);
    final price = cfg.termPrice(_planCode, _months);
    final plans = cfg.plans.where((x) => x.code != 'custom').toList();
    return [
      if (plans.length > 1) ...[
        Text(l.subPlan, style: const TextStyle(fontWeight: FontWeight.w800, fontSize: 14)),
        const SizedBox(height: 8),
        Wrap(
          spacing: 8,
          runSpacing: 8,
          children: [
            for (final pl in plans)
              ChoiceChip(
                key: Key('subPlan_${pl.code}'),
                label: Text(pl.name ?? pl.code),
                selected: pl.code == _planCode,
                onSelected: (_) => setState(() {
                  _planCode = pl.code;
                  final t = cfg.termsFor(pl.code);
                  if (!t.contains(_months)) _months = t.first;
                  _error = null;
                }),
              ),
          ],
        ),
        const SizedBox(height: 16),
      ],
      Text(l.subTerm, style: const TextStyle(fontWeight: FontWeight.w800, fontSize: 14)),
      const SizedBox(height: 8),
      for (final m in terms) _termTile(l, p, cfg, m),
      const SizedBox(height: 12),
      if (price != null)
        Text(l.subFeeNote(_sum(price), _sum(cfg.bankFee), _sum(price + cfg.bankFee)), key: const Key('subFeeNote'), style: TextStyle(fontSize: 12.5, height: 1.4, color: p.textSoft))
      else
        Text(l.subFeeNoteShort(_sum(cfg.bankFee)), style: TextStyle(fontSize: 12.5, height: 1.4, color: p.textSoft)),
      if (_error != null) Padding(padding: const EdgeInsets.only(top: 10), child: Text(_error!, key: const Key('subError'), style: TextStyle(color: p.danger, fontSize: 13.5, height: 1.35))),
      const SizedBox(height: 14),
      FilledButton(
        key: const Key('subPay'),
        style: FilledButton.styleFrom(minimumSize: const Size.fromHeight(52)),
        onPressed: _creating || price == null && _months != 1 ? null : _create,
        child: _creating ? const SizedBox(width: 22, height: 22, child: CircularProgressIndicator(strokeWidth: 2.5)) : Text(l.subPayElqr),
      ),
    ];
  }

  Widget _termTile(AppLocalizations l, Palette p, BillingConfig cfg, int m) {
    final sel = m == _months;
    final price = cfg.termPrice(_planCode, m);
    final disc = cfg.discountPercent(m);
    final gift = cfg.giftFor(m);
    final badges = [
      if (disc > 0) l.subDiscountBadge(disc.toStringAsFixed(disc == disc.roundToDouble() ? 0 : 1)),
      if (gift > 0) l.subGiftBadge(gift),
    ];
    return Padding(
      padding: const EdgeInsets.only(bottom: 8),
      child: Material(
        color: sel ? p.successSoft : Colors.transparent,
        shape: RoundedRectangleBorder(borderRadius: BorderRadius.circular(14), side: BorderSide(color: sel ? p.success : p.border, width: sel ? 1.6 : 1)),
        child: InkWell(
          key: Key('subTerm_$m'),
          borderRadius: BorderRadius.circular(14),
          onTap: () => setState(() {
            _months = m;
            _error = null;
          }),
          child: Padding(
            padding: const EdgeInsets.symmetric(horizontal: 14, vertical: 12),
            child: Row(
              children: [
                Icon(sel ? Icons.radio_button_checked_rounded : Icons.radio_button_off_rounded, color: sel ? p.success : p.textSoft),
                const SizedBox(width: 10),
                Expanded(
                  child: Column(
                    crossAxisAlignment: CrossAxisAlignment.start,
                    children: [
                      Text(l.subMonths(m), style: const TextStyle(fontWeight: FontWeight.w800, fontSize: 15)),
                      if (badges.isNotEmpty) Text(badges.join(' · '), style: TextStyle(fontSize: 12.5, color: p.success, fontWeight: FontWeight.w700)),
                    ],
                  ),
                ),
                const SizedBox(width: 8),
                if (price != null) Text(_sum(price), style: TextStyle(fontWeight: FontWeight.w800, fontSize: 15, color: p.price)),
              ],
            ),
          ),
        ),
      ),
    );
  }

  List<Widget> _pay(AppLocalizations l, Palette p) {
    final inv = _invoice!;
    final bytes = inv.qrBytes;
    final failed = inv.status == BillingStatus.expired || inv.status == BillingStatus.cancelled || inv.status == BillingStatus.error;
    final String status = switch (inv.status) {
      BillingStatus.processing => l.subProcessing,
      BillingStatus.expired => l.subExpired,
      BillingStatus.cancelled => l.subCancelled,
      BillingStatus.error => l.subFailed + (inv.error == null ? '' : ': ${inv.error}'),
      _ => l.subWaiting,
    };
    final ext = inv.extendMonths;
    return [
      for (final line in inv.lines)
        Padding(
          padding: const EdgeInsets.symmetric(vertical: 3),
          child: Row(
            crossAxisAlignment: CrossAxisAlignment.start,
            children: [
              Expanded(child: Text(line.title, style: const TextStyle(fontSize: 14, height: 1.3))),
              const SizedBox(width: 8),
              Text(_sum(line.amount), style: const TextStyle(fontSize: 14, fontWeight: FontWeight.w600)),
            ],
          ),
        ),
      const Divider(height: 20),
      Text(l.subToPay(_sum(inv.amount)), key: const Key('subAmount'), style: const TextStyle(fontSize: 18, fontWeight: FontWeight.w800)),
      if (ext != null && ext > inv.months && inv.months > 0)
        Padding(
          padding: const EdgeInsets.only(top: 4),
          child: Text(l.subExtend(ext, inv.months, ext - inv.months), key: const Key('subExtend'), style: TextStyle(fontSize: 13, color: p.success, fontWeight: FontWeight.w700)),
        ),
      const SizedBox(height: 14),
      Center(
        child: Opacity(
          opacity: failed ? 0.3 : 1,
          child: Container(
            width: 232,
            height: 232,
            padding: const EdgeInsets.all(8),
            decoration: BoxDecoration(color: Colors.white, borderRadius: BorderRadius.circular(12), border: Border.all(color: p.border)),
            child: bytes == null ? Icon(Icons.qr_code_2_rounded, size: 120, color: p.textSoft) : Image.memory(bytes, key: const Key('subQr'), fit: BoxFit.contain, gaplessPlayback: true),
          ),
        ),
      ),
      const SizedBox(height: 12),
      Row(
        mainAxisAlignment: MainAxisAlignment.center,
        children: [
          if (inv.status == BillingStatus.processing) const Padding(padding: EdgeInsets.only(right: 8), child: SizedBox(width: 18, height: 18, child: CircularProgressIndicator(strokeWidth: 2.5))),
          Flexible(child: Text(status, key: const Key('subStatus'), textAlign: TextAlign.center, style: TextStyle(fontSize: 14.5, fontWeight: FontWeight.w700, color: failed ? p.danger : null))),
        ],
      ),
      if (!inv.isFinal && inv.expiresAt != null)
        Padding(
          padding: const EdgeInsets.only(top: 4),
          child: Text(l.subTimeLeft(_mmss(_left)), key: const Key('subTimer'), textAlign: TextAlign.center, style: TextStyle(fontSize: 13, color: _left < const Duration(minutes: 2) ? p.warn : p.textSoft)),
        ),
      const SizedBox(height: 14),
      if (failed) ...[
        Text(l.subNewQrHint, textAlign: TextAlign.center, style: TextStyle(fontSize: 12.5, color: p.textSoft)),
        const SizedBox(height: 8),
        FilledButton(
          key: const Key('subNewQr'),
          style: FilledButton.styleFrom(minimumSize: const Size.fromHeight(48)),
          onPressed: _creating ? null : _newQr,
          child: Text(inv.status == BillingStatus.expired ? l.subNewQr : l.subTryAgain),
        ),
      ] else ...[
        if ((inv.qrLink ?? '').isNotEmpty) ...[
          FilledButton(key: const Key('subOpenBank'), style: FilledButton.styleFrom(minimumSize: const Size.fromHeight(48)), onPressed: _openBank, child: Text(l.subOpenBank)),
          const SizedBox(height: 8),
          OutlinedButton(key: const Key('subCopyLink'), style: OutlinedButton.styleFrom(minimumSize: const Size.fromHeight(48)), onPressed: _copyLink, child: Text(l.subCopyLink)),
          const SizedBox(height: 8),
        ],
        if (inv.status == BillingStatus.pending)
          TextButton(key: const Key('subCancel'), onPressed: _cancelInvoice, child: Text(l.subCancelInvoice)),
      ],
    ];
  }

  List<Widget> _paidView(AppLocalizations l, Palette p) {
    final until = _validUntil;
    return [
      const SizedBox(height: 24),
      Center(
        child: TweenAnimationBuilder<double>(
          tween: Tween(begin: 0.6, end: 1),
          duration: const Duration(milliseconds: 350),
          curve: Curves.easeOutBack,
          builder: (c, v, child) => Transform.scale(scale: v, child: child),
          child: Container(
            key: const Key('subPaidCircle'),
            width: 96,
            height: 96,
            decoration: BoxDecoration(color: p.success, shape: BoxShape.circle),
            child: const Icon(Icons.check_rounded, color: Colors.white, size: 56),
          ),
        ),
      ),
      const SizedBox(height: 16),
      Text(l.subPaid, key: const Key('subPaidTitle'), textAlign: TextAlign.center, style: const TextStyle(fontSize: 22, fontWeight: FontWeight.w800)),
      if (until != null)
        Padding(padding: const EdgeInsets.only(top: 8), child: Text(l.subPaidUntil(_day(until)), key: const Key('subPaidUntil'), textAlign: TextAlign.center, style: const TextStyle(fontSize: 15, fontWeight: FontWeight.w700))),
      Padding(padding: const EdgeInsets.only(top: 6), child: Text(l.subReceipt, textAlign: TextAlign.center, style: TextStyle(fontSize: 13, color: p.textSoft))),
      const SizedBox(height: 24),
      FilledButton(key: const Key('subDone'), style: FilledButton.styleFrom(minimumSize: const Size.fromHeight(52)), onPressed: () => Navigator.of(context).maybePop(), child: Text(l.subDone)),
    ];
  }
}
