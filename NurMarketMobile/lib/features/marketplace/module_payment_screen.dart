import 'dart:async';

import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:url_launcher/url_launcher.dart';
import 'package:uuid/uuid.dart';

import '../../core/api/api_client.dart';
import '../../core/api/server_capabilities.dart';
import '../../core/modules/func_modules.dart';
import '../../core/providers.dart';
import '../../core/sync/outbox_meta.dart';
import '../../core/theme/tokens.dart';
import '../../core/util/audit.dart';
import '../../core/util/ui.dart';
import '../../l10n/app_localizations.dart';
import 'billing.dart';
import 'marketplace_data.dart' show MpChange, MpChangeResult;
import 'marketplace_state.dart' show marketplaceProvider;
import 'marketplace_strings.dart' show Ms;
import 'module_payment.dart';
import 'subscription_screen.dart' show SubscriptionScreen, billingRepoProvider;

/// 2026-12-13: «Оплатить и подключить» платный модуль по QR ELQR. Порядок: расчёт сервера (сумма, строки, комиссия банка, «действует до», условия) →
/// QR → опрос статуса раз в 3 с → «Оплачено, модуль подключён». Механика счёта, QR и опроса — как у подписки (BillingRepository).
/// Без двойной оплаты: ключ повтора и номер счёта хранятся в настройках телефона (ModulePayStore); повторное нажатие, обрыв связи, закрытие экрана
/// и перезапуск используют тот же ключ, живой неоплаченный счёт при следующем открытии показывается снова. Закрытие экрана счёт НЕ отменяет.
class ModulePaymentScreen extends ConsumerStatefulWidget {
  final String moduleId;
  final String moduleName;

  /// Поле `pay` из ответа 402 (сумма, дни, текст) — запасное условие, если расчёт не принёс своего.
  final Object? pay;

  /// Для проверок: опрос статуса — чаще.
  final Duration pollEvery;
  const ModulePaymentScreen({super.key, required this.moduleId, required this.moduleName, this.pay, this.pollEvery = const Duration(seconds: 3)});

  @override
  ConsumerState<ModulePaymentScreen> createState() => _ModulePaymentScreenState();
}

enum _P { loading, quote, pay, paid, error }

class _ModulePaymentScreenState extends ConsumerState<ModulePaymentScreen> with WidgetsBindingObserver {
  _P _page = _P.loading;
  ModuleQuote? _quote;
  BillingInvoice? _invoice;
  ModulePayError _err = ModulePayError.other;
  String? _errText;
  String? _note;
  VoidCallback? _retry;
  bool _creating = false;
  bool _polling = false;
  Timer? _poll;
  Timer? _clock;
  Duration _left = Duration.zero;
  ModulePayAttempt? _attempt;
  DateTime? _paidUntil;
  late final BillingRepository _repo = ref.read(billingRepoProvider);
  late final ModulePayStore _store = ModulePayStore(ref.read(databaseProvider), OutboxMeta.ownerOf(ref.read(sessionProvider)));

  String get _id => widget.moduleId;
  String _lang() => Localizations.localeOf(context).languageCode;

  @override
  void initState() {
    super.initState();
    WidgetsBinding.instance.addObserver(this);
    WidgetsBinding.instance.addPostFrameCallback((_) => _start());
  }

  @override
  void dispose() {
    WidgetsBinding.instance.removeObserver(this);
    _stopTimers(); // счёт не отменяем: оплата не должна потеряться при закрытии экрана
    super.dispose();
  }

  @override
  void didChangeAppLifecycleState(AppLifecycleState state) {
    if (state == AppLifecycleState.resumed && _page == _P.pay) unawaited(_pollOnce()); // вернулись из банка — сразу проверяем
  }

  void _stopTimers() {
    _poll?.cancel();
    _clock?.cancel();
    _poll = null;
    _clock = null;
  }

  // ------------------------------------------------------------------ ход

  Future<void> _start() async {
    if (!mounted) return;
    setState(() => _page = _P.loading);
    final a = await _store.load(_id);
    if (!mounted) return;
    _attempt = a;
    if (a?.invoiceId != null) {
      await _resume(a!);
    } else {
      await _loadQuote();
    }
  }

  /// Есть сохранённый счёт: спрашиваем сервер, что с ним.
  Future<void> _resume(ModulePayAttempt a) async {
    try {
      final inv = await _repo.invoice(a.invoiceId!);
      if (!mounted) return;
      // чужой счёт (подписка или другой модуль) не показываем и не трогаем
      if ((inv.kind != null && !inv.isModules) || (inv.modules.isNotEmpty && !inv.modules.contains(_id))) {
        await _forget();
        await _loadQuote();
        return;
      }
      if (inv.status == BillingStatus.paid) {
        await _onPaid(inv);
        return;
      }
      if (inv.isFinal) {
        await _forget();
        if (!mounted) return;
        _note = ModulePayText.prevExpired(context);
        await _loadQuote();
        return;
      }
      // опрос может не вернуть QR — повтор создания с тем же ключом отдаёт тот же счёт вместе с QR
      if (inv.qrBytes == null && (inv.qrLink ?? '').isEmpty) {
        await _create();
        return;
      }
      _showInvoice(inv);
    } catch (e) {
      if (!mounted) return;
      if (e is ApiException && e.status == 404) {
        await _forget();
        await _loadQuote();
        return;
      }
      _fail(e, _start);
    }
  }

  Future<void> _loadQuote() async {
    if (!mounted) return;
    setState(() => _page = _P.loading);
    try {
      final q = await _repo.quoteModules([_id], lang: _lang());
      if (!mounted) return;
      setState(() {
        _quote = q;
        _page = _P.quote;
      });
    } catch (e) {
      if (!mounted) return;
      _fail(e, _loadQuote);
    }
  }

  Future<void> _create() async {
    if (_creating) return;
    setState(() {
      _creating = true;
      _page = _page == _P.quote ? _P.quote : _P.loading;
    });
    // Ключ запоминаем ДО запроса: обрыв связи или закрытие приложения → повтор пойдёт тем же ключом, счёт не задвоится.
    var a = _attempt ?? ModulePayAttempt(const Uuid().v4().replaceAll('-', ''));
    _attempt = a;
    await _store.save(_id, a);
    try {
      final inv = await _repo.createModulesInvoice([_id], a.key);
      a = ModulePayAttempt(a.key, inv.id.isEmpty ? null : inv.id);
      _attempt = a;
      await _store.save(_id, a);
      if (!mounted) return;
      _showInvoice(inv);
    } catch (e) {
      if (!mounted) return;
      if (isDefiniteAnswer(e)) await _forget(); // определённый отказ — следующая попытка новым ключом
      _fail(e, _quote != null ? _create : _loadQuote);
    } finally {
      _creating = false;
    }
  }

  Future<void> _forget() async {
    _attempt = null;
    await _store.clear(_id);
  }

  void _fail(Object e, VoidCallback retry) {
    final k = classifyModulePay(e);
    _stopTimers();
    if (k == ModulePayError.alreadyActive) unawaited(_refreshAll());
    setState(() {
      _err = k;
      _errText = k == ModulePayError.other && e is ApiException && e.message.trim().isNotEmpty ? e.message : null;
      _retry = retry;
      _page = _P.error;
    });
  }

  void _showInvoice(BillingInvoice inv) {
    _stopTimers();
    setState(() {
      _invoice = inv;
      _page = _P.pay;
    });
    _applyStatus(inv);
    if (!inv.isFinal && mounted) {
      _poll = Timer.periodic(widget.pollEvery, (_) => _pollOnce());
      _clock = Timer.periodic(const Duration(seconds: 1), (_) => _tick());
      _tick();
    }
  }

  void _applyStatus(BillingInvoice inv) {
    if (!mounted) return;
    if (inv.isFinal) _stopTimers();
    if (inv.status == BillingStatus.paid) {
      _onPaid(inv);
    } else if (inv.isFinal) {
      unawaited(_forget()); // истёк / отменён / ошибка банка — «Новый QR» пойдёт новым ключом
      setState(() => _invoice = inv);
    }
  }

  Future<void> _pollOnce() async {
    final cur = _invoice;
    if (_polling || cur == null || cur.isFinal || !mounted) return;
    _polling = true;
    try {
      final fresh = await _repo.invoice(cur.id);
      if (!mounted || (_invoice?.isFinal ?? false)) return; // пока ждали ответ, счёт уже закрыт (истёк, оплачен) — старый ответ не затирает
      final merged = _merge(cur, fresh);
      setState(() => _invoice = merged);
      _applyStatus(merged);
    } catch (e) {
      // связь пропала — следующий опрос через 3 секунды; счёт остаётся
      Audit.logThrottled('billing.poll', 'billing: ModulePaymentScreen._pollOnce: $e'); // 2026-12-16 (аудит 16.12, п. 13): раньше молча; опрос каждые 3 с — запись не чаще раза в минуту
    } finally {
      _polling = false;
    }
  }

  /// Опрос не обязан присылать QR, строки и условия — они остаются от создания счёта.
  BillingInvoice _merge(BillingInvoice old, BillingInvoice fresh) => BillingInvoice(
    id: fresh.id.isEmpty ? old.id : fresh.id,
    status: fresh.status,
    months: fresh.months > 0 ? fresh.months : old.months,
    amount: fresh.amount > 0 ? fresh.amount : old.amount,
    bankFee: fresh.bankFee ?? old.bankFee,
    lines: fresh.lines.isNotEmpty ? fresh.lines : old.lines,
    qrImage: fresh.qrImage ?? old.qrImage,
    qrLink: fresh.qrLink ?? old.qrLink,
    expiresAt: fresh.expiresAt ?? old.expiresAt,
    validUntil: fresh.validUntil ?? old.validUntil,
    error: fresh.error,
    kind: fresh.kind ?? old.kind,
    modules: fresh.modules.isNotEmpty ? fresh.modules : old.modules,
    notice: fresh.notice ?? old.notice,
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
      if (inv.status == BillingStatus.pending && DateTime.now().difference(exp) > const Duration(seconds: 10)) {
        _applyStatus(inv.copyWith(status: BillingStatus.expired));
      }
    }
  }

  Future<void> _onPaid(BillingInvoice inv) async {
    if (_page == _P.paid) return;
    _stopTimers();
    final api = ref.read(apiProvider);
    final db = ref.read(databaseProvider);
    final owner = OutboxMeta.ownerOf(ref.read(sessionProvider));
    final mp = ref.read(marketplaceProvider.notifier);
    _paidUntil = inv.validUntil ?? _quote?.until;
    setState(() {
      _invoice = inv;
      _page = _P.paid;
    });
    await _forget();
    // модуль включается сервером сам: перечитываем модули-функции и признаки без перезапуска
    await FuncModules.refresh(api, db, owner);
    unawaited(mp.load());
    unawaited(ServerCapabilities.refresh(api, db, owner).catchError((_) => false));
  }

  Future<void> _refreshAll() async {
    final api = ref.read(apiProvider);
    final db = ref.read(databaseProvider);
    final owner = OutboxMeta.ownerOf(ref.read(sessionProvider));
    final mp = ref.read(marketplaceProvider.notifier);
    await FuncModules.refresh(api, db, owner);
    unawaited(mp.load());
  }

  /// «Новый QR»: перед новым счётом проверяем старый — вдруг он уже оплачен (часы телефона могли спешить), иначе заплатят дважды.
  Future<void> _newQr() async {
    final old = _invoice;
    if (old != null && old.id.isNotEmpty) {
      try {
        final fresh = await _repo.invoice(old.id);
        if (!mounted) return;
        if (fresh.status == BillingStatus.paid) {
          await _onPaid(_merge(old, fresh));
          return;
        }
      } catch (e) {
        // не удалось проверить — продолжаем: сервер при создании сам не даст лишнего
        Audit.log('error', 'billing: ModulePaymentScreen._newQr: $e'); // 2026-12-16 (аудит 16.12, п. 13): раньше молча; поведение прежнее
      }
    }
    await _forget();
    setState(() => _invoice = null);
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

  void _close([ModulePayOutcome o = ModulePayOutcome.closed]) => Navigator.of(context).pop(o);

  // ------------------------------------------------------------------ вид

  String _day(DateTime d) => '${d.day.toString().padLeft(2, '0')}.${d.month.toString().padLeft(2, '0')}.${d.year}';
  String _sum(double v) => '${money(v)} ${context.l.som}';
  String _mmss(Duration d) => '${d.inMinutes.toString().padLeft(2, '0')}:${(d.inSeconds % 60).toString().padLeft(2, '0')}';

  @override
  Widget build(BuildContext context) {
    final l = context.l;
    final p = context.pal;
    return Scaffold(
      appBar: ScreenTitle(ModulePayText.title(context), subtitle: widget.moduleName),
      body: MaxWidthBody(
        child: ListView(
          key: const Key('modPayList'),
          padding: const EdgeInsets.fromLTRB(16, 4, 16, 28),
          children: switch (_page) {
            _P.loading => [const Padding(padding: EdgeInsets.only(top: 40), child: Center(child: CircularProgressIndicator()))],
            _P.quote => _quoteView(l, p),
            _P.pay => _payView(l, p),
            _P.paid => _paidView(l, p),
            _P.error => _errorView(l, p),
          },
        ),
      ),
    );
  }

  Widget _row(String title, String value, {bool bold = false}) => Padding(
    padding: const EdgeInsets.symmetric(vertical: 3),
    child: Row(
      crossAxisAlignment: CrossAxisAlignment.start,
      children: [
        Expanded(child: Text(title, style: TextStyle(fontSize: 14, height: 1.3, fontWeight: bold ? FontWeight.w800 : FontWeight.w400))),
        const SizedBox(width: 8),
        Text(value, style: TextStyle(fontSize: 14, fontWeight: bold ? FontWeight.w800 : FontWeight.w600)),
      ],
    ),
  );

  List<Widget> _quoteView(AppLocalizations l, Palette p) {
    final q = _quote!;
    final hint = ModulePayHint.parse(widget.pay, lang: _lang());
    final notice = (q.notice ?? '').isNotEmpty ? q.notice! : ((hint.text ?? '').isNotEmpty ? hint.text! : ModulePayText.noticeFallback(context));
    final until = q.until;
    return [
      if (_note != null) Padding(padding: const EdgeInsets.only(bottom: 10), child: Text(_note!, key: const Key('modPayNote'), style: TextStyle(color: p.warn, fontSize: 13.5, height: 1.35))),
      Text(widget.moduleName, key: const Key('modPayName'), style: const TextStyle(fontSize: 18, fontWeight: FontWeight.w800, height: 1.25)),
      const SizedBox(height: 10),
      if (q.lines.isEmpty) _row(widget.moduleName, _sum(q.subtotal)) else for (final line in q.lines) _row(line.title, _sum(line.amount)),
      _row(ModulePayText.bankFee(context), _sum(q.bankFee)),
      const Divider(height: 20),
      Text(l.subToPay(_sum(q.amount)), key: const Key('modPayAmount'), style: const TextStyle(fontSize: 18, fontWeight: FontWeight.w800)),
      if (until != null || q.days > 0)
        Padding(
          padding: const EdgeInsets.only(top: 6),
          child: Text(ModulePayText.validity(context, q.days, until == null ? null : _day(until)), key: const Key('modPayUntil'), style: TextStyle(fontSize: 13.5, height: 1.35, color: p.success, fontWeight: FontWeight.w700)),
        ),
      const SizedBox(height: 14),
      Container(
        key: const Key('modPayNotice'),
        padding: const EdgeInsets.all(12),
        decoration: BoxDecoration(color: p.accentSoft, borderRadius: BorderRadius.circular(12)),
        child: Text(notice, style: const TextStyle(fontSize: 13.5, height: 1.4)),
      ),
      const SizedBox(height: 16),
      FilledButton(
        key: const Key('modPayGo'),
        style: FilledButton.styleFrom(minimumSize: const Size.fromHeight(52)),
        onPressed: _creating ? null : _create,
        child: _creating ? const SizedBox(width: 22, height: 22, child: CircularProgressIndicator(strokeWidth: 2.5)) : Text(ModulePayText.payBtn(context, _sum(q.amount)), maxLines: 2, textAlign: TextAlign.center),
      ),
    ];
  }

  List<Widget> _payView(AppLocalizations l, Palette p) {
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
    final q = _quote;
    final lines = inv.lines;
    final notice = inv.notice ?? q?.notice;
    return [
      for (final line in lines) _row(line.title, _sum(line.amount)),
      if (lines.isNotEmpty) const Divider(height: 20),
      Text(l.subToPay(_sum(inv.amount)), key: const Key('modPayInvAmount'), style: const TextStyle(fontSize: 18, fontWeight: FontWeight.w800)),
      if (q?.until != null) Padding(padding: const EdgeInsets.only(top: 4), child: Text(ModulePayText.validity(context, q!.days, _day(q.until!)), style: TextStyle(fontSize: 13, color: p.success, fontWeight: FontWeight.w700))),
      if ((notice ?? '').isNotEmpty) Padding(padding: const EdgeInsets.only(top: 8), child: Text(notice!, style: TextStyle(fontSize: 12.5, height: 1.4, color: p.textSoft))),
      const SizedBox(height: 14),
      Center(
        child: Opacity(
          opacity: failed ? 0.3 : 1,
          child: Container(
            width: 232,
            height: 232,
            padding: const EdgeInsets.all(8),
            decoration: BoxDecoration(color: Colors.white, borderRadius: BorderRadius.circular(12), border: Border.all(color: p.border)),
            child: bytes == null ? Icon(Icons.qr_code_2_rounded, size: 120, color: p.textSoft) : Image.memory(bytes, key: const Key('modPayQr'), fit: BoxFit.contain, gaplessPlayback: true),
          ),
        ),
      ),
      const SizedBox(height: 12),
      Row(
        mainAxisAlignment: MainAxisAlignment.center,
        children: [
          if (inv.status == BillingStatus.processing) const Padding(padding: EdgeInsets.only(right: 8), child: SizedBox(width: 18, height: 18, child: CircularProgressIndicator(strokeWidth: 2.5))),
          Flexible(child: Text(status, key: const Key('modPayStatus'), textAlign: TextAlign.center, style: TextStyle(fontSize: 14.5, fontWeight: FontWeight.w700, color: failed ? p.danger : null))),
        ],
      ),
      if (!inv.isFinal && inv.expiresAt != null)
        Padding(
          padding: const EdgeInsets.only(top: 4),
          child: Text(l.subTimeLeft(_mmss(_left)), key: const Key('modPayTimer'), textAlign: TextAlign.center, style: TextStyle(fontSize: 13, color: _left < const Duration(minutes: 2) ? p.warn : p.textSoft)),
        ),
      const SizedBox(height: 14),
      if (failed)
        FilledButton(
          key: const Key('modPayNewQr'),
          style: FilledButton.styleFrom(minimumSize: const Size.fromHeight(48)),
          onPressed: _creating ? null : _newQr,
          child: Text(inv.status == BillingStatus.expired ? l.subNewQr : l.subTryAgain),
        )
      else ...[
        if ((inv.qrLink ?? '').isNotEmpty) ...[
          FilledButton(key: const Key('modPayOpenBank'), style: FilledButton.styleFrom(minimumSize: const Size.fromHeight(48)), onPressed: _openBank, child: Text(l.subOpenBank)),
          const SizedBox(height: 8),
          OutlinedButton(key: const Key('modPayCopyLink'), style: OutlinedButton.styleFrom(minimumSize: const Size.fromHeight(48)), onPressed: _copyLink, child: Text(l.subCopyLink)),
          const SizedBox(height: 8),
        ],
        Text(ModulePayText.canClose(context), key: const Key('modPayCanClose'), textAlign: TextAlign.center, style: TextStyle(fontSize: 12.5, height: 1.4, color: p.textSoft)),
      ],
    ];
  }

  List<Widget> _paidView(AppLocalizations l, Palette p) {
    final until = _paidUntil;
    return [
      const SizedBox(height: 24),
      Center(
        child: Container(
          key: const Key('modPayPaidCircle'),
          width: 96,
          height: 96,
          decoration: BoxDecoration(color: p.success, shape: BoxShape.circle),
          child: const Icon(Icons.check_rounded, color: Colors.white, size: 56),
        ),
      ),
      const SizedBox(height: 16),
      Text(ModulePayText.paid(context), key: const Key('modPayPaidTitle'), textAlign: TextAlign.center, style: const TextStyle(fontSize: 22, fontWeight: FontWeight.w800, height: 1.25)),
      if (until != null) Padding(padding: const EdgeInsets.only(top: 8), child: Text(ModulePayText.paidUntil(context, _day(until)), key: const Key('modPayPaidUntil'), textAlign: TextAlign.center, style: const TextStyle(fontSize: 15, fontWeight: FontWeight.w700))),
      const SizedBox(height: 24),
      FilledButton(key: const Key('modPayDone'), style: FilledButton.styleFrom(minimumSize: const Size.fromHeight(52)), onPressed: () => _close(ModulePayOutcome.paid), child: Text(l.subDone)),
    ];
  }

  List<Widget> _errorView(AppLocalizations l, Palette p) {
    final text = _errText ??
        switch (_err) {
          ModulePayError.noPayment => ModulePayText.noPayment(context),
          ModulePayError.alreadyActive => ModulePayText.alreadyActive(context),
          ModulePayError.subscriptionInactive => ModulePayText.subscriptionInactive(context),
          ModulePayError.unknownModule => Ms.describe(context, const MpChangeResult(MpChange.unknownModule)),
          ModulePayError.unavailable => l.srvErrBillingUnavailable,
          ModulePayError.noRights => ModulePayText.noRights(context),
          ModulePayError.tooMany => l.srvErrTooManyInvoices,
          ModulePayError.bankUnavailable => l.srvErrBankUnavailable,
          ModulePayError.noConnection => ModulePayText.noConnection(context),
          ModulePayError.other => ModulePayText.failed(context),
        };
    final retryable = switch (_err) {
      ModulePayError.noConnection || ModulePayError.bankUnavailable || ModulePayError.tooMany || ModulePayError.other || ModulePayError.subscriptionInactive => true,
      _ => false,
    };
    return [
      Text(text, key: const Key('modPayError'), style: TextStyle(fontSize: 14.5, height: 1.4, color: _err == ModulePayError.alreadyActive ? null : p.danger)),
      const SizedBox(height: 16),
      if (_err == ModulePayError.noPayment)
        FilledButton(key: const Key('modPayEnable'), style: FilledButton.styleFrom(minimumSize: const Size.fromHeight(52)), onPressed: () => _close(ModulePayOutcome.enableDirect), child: Text(Ms.enable(context))),
      if (_err == ModulePayError.alreadyActive)
        FilledButton(key: const Key('modPayAlreadyDone'), style: FilledButton.styleFrom(minimumSize: const Size.fromHeight(52)), onPressed: () => _close(ModulePayOutcome.alreadyActive), child: Text(l.subDone)),
      if (_err == ModulePayError.subscriptionInactive) ...[
        FilledButton(
          key: const Key('modPaySubscription'),
          style: FilledButton.styleFrom(minimumSize: const Size.fromHeight(52)),
          onPressed: () => Navigator.of(context).push(MaterialPageRoute<void>(builder: (_) => const SubscriptionScreen())),
          child: Text(ModulePayText.paySubscription(context), maxLines: 2, textAlign: TextAlign.center),
        ),
        const SizedBox(height: 8),
      ],
      if (retryable)
        OutlinedButton(key: const Key('modPayRetry'), style: OutlinedButton.styleFrom(minimumSize: const Size.fromHeight(52)), onPressed: _retry, child: Text(l.retry)),
      if (!retryable && _err != ModulePayError.noPayment && _err != ModulePayError.alreadyActive)
        TextButton(key: const Key('modPayCloseBtn'), onPressed: _close, child: Text(l.subDone)),
    ];
  }
}

/// Тексты оплаты модуля (5 языков: ru, ky, uz, en, tr).
class ModulePayText {
  static String title(BuildContext c) => c.t5('Оплата модуля', 'Модулду төлөө', "Modul to'lovi", 'Module payment', 'Modül ödemesi');
  static String bankFee(BuildContext c) => c.t5('Комиссия банка', 'Банктын комиссиясы', 'Bank komissiyasi', 'Bank fee', 'Banka komisyonu');
  static String validity(BuildContext c, int days, String? until) {
    final d = days > 0 ? c.t5('$days дн.', '$days күн', '$days kun', '$days days', '$days gün') : '';
    final u = until == null ? '' : c.t5('до $until', '$until чейин', '$until gacha', 'until $until', '$until tarihine kadar');
    final base = c.t5('Модуль действует', 'Модуль күчүндө', 'Modul amal qiladi', 'The module is valid', 'Modül geçerli');
    return [base, d, u].where((x) => x.isNotEmpty).join(' · ');
  }

  static String noticeFallback(BuildContext c) => c.t5(
    'Оплата не возвращается. Если отключить модуль раньше, он работает до конца оплаченного срока.',
    'Төлөм кайтарылбайт. Модулду эрте өчүрсөңүз, ал төлөнгөн мөөнөттүн аягына чейин иштейт.',
    "To'lov qaytarilmaydi. Modulni oldinroq o'chirsangiz, u to'langan muddat oxirigacha ishlaydi.",
    'The payment is not refunded. If you turn the module off earlier, it keeps working until the end of the paid period.',
    'Ödeme iade edilmez. Modülü daha erken kapatırsanız, ödenen sürenin sonuna kadar çalışır.',
  );
  static String payBtn(BuildContext c, String sum) => c.t5('Оплатить $sum и подключить', '$sum төлөп, туташтыруу', "$sum to'lab, ulash", 'Pay $sum and connect', '$sum öde ve bağla');
  static String canClose(BuildContext c) => c.t5(
    'Экран можно закрыть: счёт сохранён, статус проверится при следующем открытии.',
    'Экранды жабууга болот: эсеп сакталды, абал кийинки ачылганда текшерилет.',
    "Ekranni yopish mumkin: hisob saqlandi, holat keyingi ochilganda tekshiriladi.",
    'You can close this screen: the invoice is saved and its status is checked the next time you open it.',
    'Bu ekranı kapatabilirsiniz: fatura kaydedildi, durum bir sonraki açılışta kontrol edilir.',
  );
  static String paid(BuildContext c) => c.t5('Оплачено, модуль подключён', 'Төлөндү, модуль туташтырылды', "To'landi, modul ulandi", 'Paid, module connected', 'Ödendi, modül bağlandı');
  static String paidUntil(BuildContext c, String d) => c.t5('Действует до $d', '$d чейин күчүндө', '$d gacha amal qiladi', 'Valid until $d', '$d tarihine kadar geçerli');
  static String prevExpired(BuildContext c) => c.t5(
    'Прошлый счёт истёк или отменён. Ниже — новый расчёт.',
    'Мурунку эсептин мөөнөтү бүттү же жокко чыгарылды. Төмөндө — жаңы эсептөө.',
    "Oldingi hisob muddati tugagan yoki bekor qilingan. Quyida — yangi hisob-kitob.",
    'The previous invoice has expired or was cancelled. A new calculation is below.',
    'Önceki faturanın süresi doldu veya iptal edildi. Aşağıda yeni hesap var.',
  );
  static String noPayment(BuildContext c) => c.t5(
    'Этот модуль сейчас не требует оплаты — подключите его обычной кнопкой.',
    'Бул модуль азыр төлөмдү талап кылбайт — аны кадимки баскыч менен туташтырыңыз.',
    "Bu modul hozir to'lovni talab qilmaydi — uni oddiy tugma bilan ulang.",
    'This module does not need payment right now — connect it with the regular button.',
    'Bu modül şu anda ödeme gerektirmiyor — normal düğmeyle bağlayın.',
  );
  static String alreadyActive(BuildContext c) => c.t5('Модуль уже подключён. Список обновлён.', 'Модуль мурунтан эле туташтырылган. Тизме жаңыртылды.', "Modul allaqachon ulangan. Ro'yxat yangilandi.", 'The module is already connected. The list is refreshed.', 'Modül zaten bağlı. Liste yenilendi.');
  static String subscriptionInactive(BuildContext c) => c.t5(
    'Сначала оплатите подписку: платные модули подключаются только к действующей подписке.',
    'Адегенде жазылууну төлөңүз: акы төлөнүүчү модулдар иштеп турган жазылууга гана туташтырылат.',
    "Avval obunani to'lang: pullik modullar faqat amaldagi obunaga ulanadi.",
    'Pay the subscription first: paid modules connect only to an active subscription.',
    'Önce aboneliği ödeyin: ücretli modüller yalnızca etkin aboneliğe bağlanır.',
  );
  static String paySubscription(BuildContext c) => c.t5('Оплатить подписку', 'Жазылууну төлөө', "Obunani to'lash", 'Pay the subscription', 'Aboneliği öde');
  static String noRights(BuildContext c) => c.t5(
    'Модули оплачивает владелец или администратор компании.',
    'Модулдарды компаниянын ээси же администратору төлөйт.',
    "Modullar uchun kompaniya egasi yoki administrator to'laydi.",
    'Modules are paid for by the company owner or an administrator.',
    'Modüllerin ödemesini şirket sahibi veya yönetici yapar.',
  );
  static String noConnection(BuildContext c) => c.t5(
    'Нет связи с сервером. Если счёт уже создан, он не пропадёт — нажмите «Повторить».',
    'Сервер менен байланыш жок. Эсеп түзүлгөн болсо, ал жок болбойт — «Кайталоо» баскычын басыңыз.',
    "Server bilan aloqa yo'q. Hisob yaratilgan bo'lsa, u yo'qolmaydi — «Takrorlash» tugmasini bosing.",
    'No connection to the server. If the invoice was already created it is not lost — press “Retry”.',
    'Sunucuyla bağlantı yok. Fatura oluşturulduysa kaybolmaz — «Tekrar dene» düğmesine basın.',
  );
  static String failed(BuildContext c) => c.t5('Не удалось. Повторите позже.', 'Болбой калды. Кийинчерээк кайталаңыз.', "Bajarilmadi. Keyinroq urinib ko'ring.", 'It did not work. Try again later.', 'Olmadı. Daha sonra tekrar deneyin.');

  /// Предупреждение при отключении оплаченного модуля: деньги не возвращаются, модуль работает до конца оплаченного срока.
  static String disablePaid(BuildContext c) => c.t5(
    'Оплаченный срок не возвращается. Если отключить модуль сейчас, он будет работать до конца оплаченного срока.',
    'Төлөнгөн мөөнөт кайтарылбайт. Модулду азыр өчүрсөңүз, ал төлөнгөн мөөнөттүн аягына чейин иштейт.',
    "To'langan muddat qaytarilmaydi. Modulni hozir o'chirsangiz, u to'langan muddat oxirigacha ishlaydi.",
    'The paid period is not refunded. If you turn the module off now, it keeps working until the end of the paid period.',
    'Ödenen süre iade edilmez. Modülü şimdi kapatırsanız, ödenen sürenin sonuna kadar çalışır.',
  );
}

/// Предупреждение для окна «Выключить?» у оплаченного модуля (при включённой оплате по QR).
String modulePayDisableWarning(BuildContext c) => ModulePayText.disablePaid(c);
