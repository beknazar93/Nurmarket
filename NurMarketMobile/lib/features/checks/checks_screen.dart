import 'dart:async';

import '../shift/shift_waiting.dart';
import 'package:mobile_scanner/mobile_scanner.dart';

import '../payment/receipt_pdf.dart';
import 'check_lookup.dart';

import '../sale/variant_service.dart';
import 'dart:convert';

import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';
import 'package:share_plus/share_plus.dart';

import '../../core/util/access.dart';
import '../../core/api/session_store.dart';
import '../../core/api/api_client.dart';
import '../../core/db/database.dart';
import '../../core/providers.dart';
import '../../core/shop_mode.dart';
import '../../core/sync/outbox_meta.dart';
import '../../core/theme/tokens.dart';
import '../../core/util/ui.dart';
import '../payment/receipt_qr.dart';
import '../admin/admin_more.dart';
import '../ops/ops_screens.dart';
import '../receipt/receipt.dart';
import '../receipt/receipt_view.dart';
import '../profile/printer_settings.dart';

/// Строка чека для списка: с сервера или из очереди телефона.
class CheckRow {
  final String id;
  final String number;
  final double total;
  final DateTime? at;
  final String payment;
  final String summary;
  final String status;
  final bool pending;
  final OutboxData? local;
  const CheckRow({
    required this.id,
    required this.number,
    required this.total,
    this.at,
    this.payment = '',
    this.summary = '',
    this.status = '',
    this.pending = false,
    this.local,
  });

  static CheckRow fromServer(Map<String, dynamic> m) => CheckRow(
    id: str(m, 'id') ?? '',
    number: str(m, 'number') ?? str(m, 'receipt_number') ?? '',
    total: num0(m, 'total'),
    at: DateTime.tryParse(str(m, 'created_at') ?? '')?.toLocal(),
    payment: str(m, 'payment_method') ?? '',
    summary: str(m, 'first_item_name') ?? '',
    status: str(m, 'status') ?? '',
  );
}

String paymentLabel(BuildContext context, String m) => switch (m) {
  'cash' => context.l.cash,
  // 2026-11-29 (владелец: «в безнал входит оплата по QR и переводом — не разделяй»): card и qr с других устройств — тот же безнал
  'transfer' || 'card' || 'qr' => context.l.card,
  'debt' => context.l.debt,
  'mixed' => context.l.mixed,
  _ => m,
};

/// Мои чеки (Т5): «Эта смена» и «Не отправленные».
class ChecksScreen extends ConsumerStatefulWidget {
  const ChecksScreen({super.key});
  @override
  ConsumerState<ChecksScreen> createState() => _ChecksScreenState();
}

class _ChecksScreenState extends ConsumerState<ChecksScreen> {
  bool _unsent = false;
  final _q = TextEditingController();
  List<CheckRow> _server = [];
  bool _loading = false;
  String? _error;

  /// 2026-10-22 (мобилка, деньги): продажи смены — фильтр на сервере и «Ещё» (раньше только 1-я страница всей компании).
  int _page = 1;
  bool _hasMore = false;
  String? _legacyOwner;

  /// 2026-11-28 (П1): номер чека, которого нет среди загруженных, — поиск на сервере (?number=) с паузой 600 мс, как в кассе.
  CheckRow? _serverHit;
  int? _numberAsked;
  bool _numberSearching = false;
  bool _numberOffline = false;
  Timer? _numberTimer;

  /// 2026-12-10 (аудит, адаптивность): на планшете (≥ 840 dp) чек открывается справа от списка, а не отдельным экраном.
  CheckRow? _selected;

  @override
  void dispose() {
    _numberTimer?.cancel();
    _q.dispose();
    super.dispose();
  }

  void _onQuery() {
    setState(() {});
    _numberTimer?.cancel();
    final n = CheckLookup.parseNumber(_q.text);
    if (n == null || _unsent) {
      if (_serverHit != null || _numberAsked != null) {
        setState(() {
          _serverHit = null;
          _numberAsked = null;
          _numberSearching = false;
          _numberOffline = false;
        });
      }
      return;
    }
    // уже есть среди загруженных чеков смены — сервер не спрашиваем
    if (_server.any((r) => int.tryParse(r.number) == n)) return;
    _numberTimer = Timer(const Duration(milliseconds: 600), () => _findNumber(n));
  }

  Future<void> _findNumber(int n) async {
    if (!mounted) return;
    setState(() {
      _numberAsked = n;
      _numberSearching = true;
      _numberOffline = false;
      _serverHit = null;
    });
    CheckRow? hit;
    var offline = false;
    try {
      hit = await CheckLookup.byNumber(ref.read(apiProvider), n);
    } catch (_) {
      offline = true; // нет связи / сервер не ответил — остаются загруженные чеки
    }
    if (!mounted || CheckLookup.parseNumber(_q.text) != n) return;
    setState(() {
      _serverHit = hit;
      _numberSearching = false;
      _numberOffline = offline;
    });
  }

  /// «Сканировать QR чека»: ссылка на красивый чек или номер → карточка чека.
  Future<void> _scanQr() async {
    final l = context.l;
    final raw = await Navigator.of(context).push<String>(MaterialPageRoute(builder: (_) => const ReceiptQrScanPage()));
    if (raw == null || !mounted) return;
    final qr = CheckLookup.parseQr(raw);
    if (qr == null) {
      toast(context, l.checkQrUnknown, error: true);
      return;
    }
    if (qr.number != null) {
      _q.text = '${qr.number}';
      _onQuery();
      final local = _server.where((r) => int.tryParse(r.number) == qr.number).firstOrNull;
      if (local != null) {
        await context.push('/checks/detail', extra: local);
        return;
      }
    }
    await openCheckByQr(context, ref, qr);
  }

  /// 2026-10-30 (оптимизация, п. 2): поток очереди создаётся один раз. Раньше — прямо в build(): на каждую букву поиска он
  /// пересоздавался и заново читал всю таблицу очереди. Отправленные и снятые отсекаются в SQL, строк не больше 200.
  late final Stream<List<OutboxData>> _outbox;

  bool _foreign(CheckRow r) =>
      r.local != null && !OutboxMeta.belongsTo(r.local!, OutboxMeta.ownerOf(ref.read(sessionProvider)), legacyOwner: _legacyOwner);

  @override
  void initState() {
    super.initState();
    _outbox = ref.read(databaseProvider).watchOutbox(kind: 'sale', hideSent: true, hideDropped: true, limit: 200);
    ref.read(databaseProvider).getSetting(OutboxMeta.legacyOwnerSetting).then((v) => mounted ? setState(() => _legacyOwner = v) : null);
    _load();
  }

  Future<void> _load({bool more = false}) async {
    setState(() {
      _loading = true;
      _error = null;
    });
    try {
      final shiftId = ref.read(shiftProvider).shift?.id;
      final page = more ? _page + 1 : 1;
      final (rows, hasMore) = await ref.read(opsRepoProvider).shiftSales(shiftId, page: page);
      final mapped = rows.map(CheckRow.fromServer).toList();
      _server = more ? [..._server, ...mapped.where((r) => !_server.any((x) => x.id == r.id))] : mapped;
      _page = page;
      _hasMore = hasMore;
    } on ApiException catch (e) {
      _error = e.message;
    } finally {
      if (mounted) setState(() => _loading = false);
    }
  }

  @override
  Widget build(BuildContext context) {
    final l = context.l;
    final pal = context.pal;
    return StreamBuilder<List<OutboxData>>(
      stream: _outbox,
      builder: (c, snap) {
        // 2026-10-29 (полная изоляция аккаунтов): чужие неотправленные продажи под этим входом не показываются (плашка на главной)
        final me = OutboxMeta.ownerOf(ref.read(sessionProvider));
        final local = (snap.data ?? [])
            .where((o) => o.status != 'sent' && o.status != OutboxMeta.dropped && OutboxMeta.belongsTo(o, me, legacyOwner: _legacyOwner))
            .toList();
        final rows = _unsent
            ? local
                  .map(
                    (o) =>
                        CheckRow(id: o.id, number: '', total: o.total, at: o.createdAt, payment: o.paymentMethod, summary: o.summary, pending: true, local: o),
                  )
                  .toList()
            : _server;
        final q = _q.text.trim().toLowerCase();
        final filtered = q.isEmpty ? rows : rows.where((r) => r.number.contains(q) || r.summary.toLowerCase().contains(q)).toList();
        // 2026-11-28 (П1): чек, найденный на сервере по номеру, — первым (если его ещё нет в списке)
        final hit = _serverHit;
        final shown = !_unsent && hit != null && !filtered.any((r) => r.id == hit.id) ? [hit, ...filtered] : filtered;
        final wide = MediaQuery.sizeOf(context).width >= 840;
        final listPane = Column(
          children: [
            ScreenTitle(l.myChecks, back: false),
            Padding(
              padding: const EdgeInsets.symmetric(horizontal: 16),
              child: SegmentedButton<bool>(
                showSelectedIcon: false,
                segments: [
                  ButtonSegment(value: false, label: Text(l.thisShift)),
                  ButtonSegment(value: true, label: Text(l.unsentN(local.length))),
                ],
                selected: {_unsent},
                onSelectionChanged: (s) => setState(() => _unsent = s.first),
              ),
            ),
            // 2026-11-05 (аудит №4, М6-05): сервер не отвечает — продажи ждут и уходят сами с нарастающей паузой (в «Не принято» не попадают)
            if (_unsent && ref.read(syncProvider).serverDownSince != null)
              Padding(
                key: const Key('serverDownBar'),
                padding: const EdgeInsets.fromLTRB(16, 10, 16, 0),
                child: Container(
                  width: double.infinity,
                  padding: const EdgeInsets.all(12),
                  decoration: BoxDecoration(color: pal.warnSoft, borderRadius: BorderRadius.circular(12)),
                  child: Row(
                    children: [
                      Icon(Icons.cloud_off_rounded, color: pal.warn, size: 18),
                      const SizedBox(width: 8),
                      Expanded(
                        child: Text(
                          l.syncServerDown(TimeOfDay.fromDateTime(ref.read(syncProvider).serverDownSince!).format(context), ref.read(syncProvider).serverDownWaiting),
                          style: TextStyle(color: pal.warn, fontSize: 12.5, fontWeight: FontWeight.w700),
                        ),
                      ),
                    ],
                  ),
                ),
              ),
            // 2026-12-11 (аудит 11.12): чеки, которые ждут смену (сервер её закрыл), — счётчик и кнопка «Отправить в текущую смену»
            if (_unsent) const ShiftWaitingBar(),
            Padding(
              padding: const EdgeInsets.fromLTRB(16, 10, 16, 6),
              child: TextField(
                key: const Key('checkSearchField'),
                controller: _q,
                onChanged: (_) => _onQuery(),
                decoration: InputDecoration(
                  hintText: l.checkNumberHint,
                  prefixIcon: const Icon(Icons.search_rounded),
                  // 2026-11-28 (П1): QR чека (ссылка на красивый чек или номер) → карточка чека
                  suffixIcon: IconButton(key: const Key('checkScanQr'), tooltip: l.checkScanQr, icon: const Icon(Icons.qr_code_scanner_rounded), onPressed: _scanQr),
                ),
              ),
            ),
            if (!_unsent && _numberAsked != null && (_numberSearching || _numberOffline || _serverHit == null))
              Padding(
                key: const Key('checkNumberState'),
                padding: const EdgeInsets.fromLTRB(16, 0, 16, 4),
                child: Text(
                  _numberSearching
                      ? l.checkSearchingNumber('$_numberAsked')
                      : (_numberOffline ? l.checkOfflineNumber('$_numberAsked') : l.checkNotFoundNumber('$_numberAsked')),
                  style: TextStyle(fontSize: 12.5, color: _numberOffline ? pal.warn : pal.textSoft),
                ),
              ),
            if (_loading && !_unsent) const LinearProgressIndicator(),
            // 2026-10-26 (живой аудит, П5): ошибка с «Повторить»; последний загруженный список остаётся на экране.
            if (_error != null && !_unsent)
              Padding(
                padding: const EdgeInsets.fromLTRB(16, 4, 8, 4),
                child: Row(
                  children: [
                    Icon(Icons.wifi_off_rounded, color: pal.danger, size: 18),
                    const SizedBox(width: 8),
                    Expanded(
                      child: Text(
                        _server.isEmpty ? '${l.checksLoadFailed}: $_error' : l.listCachedNote,
                        style: TextStyle(color: pal.danger, fontSize: 12.5),
                      ),
                    ),
                    TextButton(onPressed: _loading ? null : _load, child: Text(l.retry)),
                  ],
                ),
              ),
            Expanded(
              child: RefreshIndicator(
                onRefresh: _load,
                child: shown.isEmpty
                    ? ListView(
                        children: [
                          // 2026-11-13 (аудит UX мобилки, п. 5): значок вместо голого серого текста
                          SizedBox(height: 320, child: EmptyState(icon: Icons.receipt_long_outlined, text: l.noChecks)),
                        ],
                      )
                    : ListView.separated(
                        padding: const EdgeInsets.fromLTRB(16, 6, 16, 16),
                        itemCount: shown.length + (!_unsent && _hasMore ? 1 : 0),
                        separatorBuilder: (_, _) => const SizedBox(height: 8),
                        itemBuilder: (c, i) => i < shown.length
                            ? _CheckTile(
                                shown[i],
                                foreign: _foreign(shown[i]),
                                fromServer: identical(shown[i], _serverHit),
                                selected: wide && _selected?.id == shown[i].id,
                                onOpen: wide ? () => setState(() => _selected = shown[i]) : null,
                              )
                            : OutlinedButton(onPressed: _loading ? null : () => _load(more: true), child: Text(l.loadMore)),
                      ),
              ),
            ),
          ],
        );
        if (!wide) return listPane;
        // две колонки «список | карточка чека»: карточка — тот же экран, что на телефоне, без кнопки «назад» (после возврата / снятия чека — закрывается сама)
        return Row(
          children: [
            SizedBox(width: 400, child: listPane),
            VerticalDivider(width: 1, color: pal.border),
            Expanded(
              child: _selected == null
                  ? EmptyState(icon: Icons.receipt_long_outlined, text: l.checkPickOne)
                  : CheckDetailScreen(key: ValueKey(_selected!.id), row: _selected!, onClose: () => setState(() => _selected = null)),
            ),
          ],
        );
      },
    );
  }
}

class _CheckTile extends StatelessWidget {
  final CheckRow r;

  /// 2026-10-22 (мобилка, деньги, К-6): чек другого аккаунта — не отправляется под этим входом.
  final bool foreign;

  /// 2026-11-28 (П1): чек найден на сервере по номеру (не из загруженной смены).
  final bool fromServer;

  /// 2026-12-10: на планшете чек открывается в правой колонке ([onOpen]), выбранный подсвечен.
  final bool selected;
  final VoidCallback? onOpen;
  const _CheckTile(this.r, {this.foreign = false, this.fromServer = false, this.selected = false, this.onOpen});
  @override
  Widget build(BuildContext context) {
    final l = context.l;
    final pal = context.pal;
    final time = r.at == null ? '' : TimeOfDay.fromDateTime(r.at!).format(context);
    final returned = checkFullyReturned(r.status);
    final partly = checkPartlyReturned(r.status);
    return Panel(
      onTap: onOpen ?? () => context.push('/checks/detail', extra: r),
      color: selected ? T.accent.withValues(alpha: .25) : null,
      child: Row(
        children: [
          Expanded(
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Text(r.pending ? l.checkNotSent : '${l.check} №${checkNoText(r.number)}', style: const TextStyle(fontWeight: FontWeight.w800, fontSize: 15)),
                if (r.summary.isNotEmpty) Text(r.summary, maxLines: 1, overflow: TextOverflow.ellipsis, style: const TextStyle(fontSize: 13)),
                Text('$time · ${paymentLabel(context, r.payment)}', style: TextStyle(fontSize: 12, color: pal.textSoft)),
                if (fromServer) Text(l.checkFoundServer, key: const Key('checkFoundServer'), style: TextStyle(fontSize: 11.5, color: pal.success, fontWeight: FontWeight.w700)),
              ],
            ),
          ),
          Column(
            crossAxisAlignment: CrossAxisAlignment.end,
            children: [
              Text('${money(r.total)} ${l.som}', style: const TextStyle(fontWeight: FontWeight.w800, fontSize: 15)),
              if (r.pending)
                Text(
                  foreign ? l.otherAccount : (r.local?.lastError != null && r.local!.status == 'failed' ? l.notAccepted : l.waitsForNetwork),
                  style: TextStyle(fontSize: 11.5, color: r.local?.status == 'failed' ? context.pal.danger : context.pal.warn, fontWeight: FontWeight.w700),
                )
              else if (returned)
                Text(
                  l.returned,
                  style: TextStyle(fontSize: 11.5, color: context.pal.danger, fontWeight: FontWeight.w700),
                )
              else if (partly)
                Text(
                  l.returnedPartly,
                  style: TextStyle(fontSize: 11.5, color: context.pal.warn, fontWeight: FontWeight.w700),
                ),
            ],
          ),
        ],
      ),
    );
  }
}

/// 2026-11-01 (контрольный аудит, М2-03): чек возвращён ЦЕЛИКОМ или отменён. Статус `partially_returned` (частичный возврат) сюда не входит:
/// остаток вернуть можно — экран возврата сам считает, сколько осталось по каждой строке (`returnable_qty`).
bool checkFullyReturned(String status, [Map<String, dynamic>? sale]) {
  final s = status.toLowerCase();
  if (s == 'canceled' || s == 'cancelled') return true;
  if (sale != null && '${sale['return_status'] ?? ''}'.toLowerCase() == 'full') return true;
  return s.contains('return') && !s.contains('partial');
}

/// Чек возвращён частично (статус `partially_returned` / `partial`).
bool checkPartlyReturned(String status) {
  final s = status.toLowerCase();
  return s.contains('partial');
}

/// Карточка чека (Т6): состав, итог, отправить покупателю; возврат — с разрешения администратора.
class CheckDetailScreen extends ConsumerStatefulWidget {
  final CheckRow row;

  /// 2026-12-10: карточка в правой колонке планшета — «назад» нет, а где раньше экран закрывался (`pop`), вызывается [onClose].
  final VoidCallback? onClose;
  const CheckDetailScreen({super.key, required this.row, this.onClose});
  @override
  ConsumerState<CheckDetailScreen> createState() => _CheckDetailScreenState();
}

class _CheckDetailScreenState extends ConsumerState<CheckDetailScreen> {
  Map<String, dynamic>? _sale;
  String? _error;

  @override
  void initState() {
    super.initState();
    if (!widget.row.pending) _load();
  }

  /// Закрыть карточку: отдельный экран — `pop`, правая колонка планшета — [CheckDetailScreen.onClose].
  void _close() => widget.onClose != null ? widget.onClose!() : Navigator.of(context).pop();

  Future<void> _load() async {
    try {
      final s = await ref.read(salesRepoProvider).sale(widget.row.id);
      if (mounted) setState(() => _sale = s);
    } on ApiException catch (e) {
      if (mounted) setState(() => _error = e.message);
    }
  }

  /// Строки чека: с сервера (items / lines / cart.items) или из тела запроса в очереди.
  List<(String, double, double, double)> _lines() {
    if (widget.row.pending) {
      return [
        for (final m in (jsonDecode(widget.row.local!.display) as List).cast<List>())
          (m[0].toString(), (m[1] as num).toDouble(), (m[2] as num).toDouble(), (m[3] as num).toDouble()),
      ];
    }
    final s = _sale;
    if (s == null) return const [];
    dynamic items = s['items'] ?? s['lines'];
    if (items == null && s['cart'] is Map) items = (s['cart'] as Map)['items'];
    return [
      for (final m in asList(items))
        (
          saleItemName(m),
          num0(m, 'quantity') > 0 ? num0(m, 'quantity') : num0(m, 'qty'),
          num0(m, 'unit_price') > 0 ? num0(m, 'unit_price') : num0(m, 'price'),
          num0(m, 'total') > 0 ? num0(m, 'total') : num0(m, 'line_total'),
        ),
    ];
  }

  /// Чек для ленты, PDF и QR: с сервера — полный (смена, кассир, фискальные реквизиты), без связи — из сохранённых строк.
  Receipt? _receipt() {
    final r = widget.row;
    final session = ref.read(sessionProvider);
    if (r.pending) {
      return Receipt(
        shop: (session?.companyName.isNotEmpty ?? false) ? session!.companyName : 'NurCRM',
        inn: session?.companyInn ?? '',
        address: session?.companyAddress ?? '',
        at: r.at ?? DateTime.now(),
        cashier: session?.userName ?? '',
        lines: [for (final (name, qty, price, total) in _lines()) ReceiptLine(name: name, qty: qty, price: price, total: total)],
        total: r.total,
        payment: r.payment,
        offline: true,
      );
    }
    final sale = _sale;
    if (sale == null) return null;
    final prefs = ref.read(prefsProvider);
    // 2026-11-28 (сфера «Автозапчасти»): номер детали в строках чека, если сервер прислал его в строке продажи
    return Receipt.fromSale(session: session, sale: sale, number: r.number, total: r.total, at: r.at, payment: r.payment, status: r.status, articles: prefs.shopChosen && prefs.shop == ShopMode.autoparts);
  }

  /// 2026-11-26: «Отправить чек» — ссылка на красивую страницу и «Ваш чек №…» (WhatsApp, Telegram); без ссылки (чек без связи) — прежний текст чека.
  Future<void> _shareReceiptText() async {
    final base = _receipt();
    if (base == null) return;
    final r = await receiptWithLink(context, base);
    if (!mounted) return;
    final url = r.eReceiptUrl;
    await SharePlus.instance.share(ShareParams(text: url == null ? r.toText() : shareReceiptMessage(context.l, r, url), subject: r.fileName));
  }

  @override
  Widget build(BuildContext context) {
    final l = context.l;
    final pal = context.pal;
    final r = widget.row;
    final s = ref.watch(sessionProvider);
    final at = r.at == null
        ? ''
        : '${r.at!.day.toString().padLeft(2, '0')}.${r.at!.month.toString().padLeft(2, '0')} ${TimeOfDay.fromDateTime(r.at!).format(context)}';
    return Scaffold(
      appBar: ScreenTitle(
        r.pending ? l.checkNotSent : '${l.check} №${checkNoText(r.number)}',
        back: widget.onClose == null,
        subtitle: [at, s?.userName].whereType<String>().where((e) => e.isNotEmpty).join(' · '),
      ),
      body: ListView(
        // 2026-10-26 (живой аудит, П5): кнопки действий — в прокрутке с отступом снизу не меньше 24 dp (и над жестовой полосой).
        padding: EdgeInsets.fromLTRB(16, 4, 16, 24 + MediaQuery.paddingOf(context).bottom),
        children: [
          if (r.pending)
            Container(
              margin: const EdgeInsets.only(bottom: 10),
              padding: const EdgeInsets.all(12),
              decoration: BoxDecoration(color: context.pal.warnSoft, borderRadius: BorderRadius.circular(12)),
              child: Row(
                children: [
                  Icon(Icons.wifi_off_rounded, color: context.pal.warn, size: 18),
                  const SizedBox(width: 8),
                  Expanded(
                    child: Text(r.local?.lastError ?? l.offlineCheckHint, style: TextStyle(color: context.pal.warn, fontSize: 12.5)),
                  ),
                ],
              ),
            ),
          // 13.10, владелец: «отображение чека сделай красивым» — бумажная лента (ReceiptView).
          if (_sale == null && !r.pending && _error == null)
            const Padding(
              padding: EdgeInsets.all(24),
              child: Center(child: CircularProgressIndicator()),
            ),
          if (_error != null)
            Padding(
              padding: const EdgeInsets.all(8),
              child: Row(
                children: [
                  Expanded(child: Text(_error!, style: TextStyle(color: pal.danger))),
                  TextButton(
                    onPressed: () {
                      setState(() => _error = null);
                      _load();
                    },
                    child: Text(l.retry),
                  ),
                ],
              ),
            ),
          if (_receipt() case final receipt?) ReceiptView(receipt: receipt),
          const SizedBox(height: 14),
          FieldLabel(l.sendToCustomer),
          OutlinedButton.icon(
            style: OutlinedButton.styleFrom(minimumSize: const Size.fromHeight(50)),
            onPressed: _receipt() == null
                ? null
                : () => ReceiptQrScreen.show(context, receipt: _receipt()!, title: r.pending ? l.checkNotSent : '${l.check} №${checkNoText(r.number)}'),
            icon: const Icon(Icons.qr_code_2_rounded),
            label: Text(l.showQr),
          ),
          const SizedBox(height: 8),
          // 2026-10-20: печать на принтер чеков.
          OutlinedButton.icon(
            onPressed: _receipt() == null ? null : () => printReceiptUi(context, _receipt()!),
            icon: const Icon(Icons.print_outlined),
            label: Text(l.prnPrint),
          ),
          const SizedBox(height: 8),
          // 13.10, макет Д5: по чеку — товарный чек, накладная или счёт PDF (A4).
          OutlinedButton.icon(
            onPressed: _receipt() == null ? null : () => chooseDocPdf(context, _receipt()!),
            icon: const Icon(Icons.description_outlined),
            label: Text(l.documentPdf),
          ),
          const SizedBox(height: 8),
          // 13.10, владелец: чек клиенту — PDF-файлом; текстом — запасной вариант.
          Row(
            children: [
              Expanded(
                child: OutlinedButton.icon(
                  onPressed: _receipt() == null ? null : () async => shareReceiptPdf(await receiptWithLink(context, _receipt()!)),
                  icon: const Icon(Icons.picture_as_pdf_outlined),
                  label: const Text('PDF'),
                ),
              ),
              const SizedBox(width: 8),
              Expanded(
                child: OutlinedButton.icon(
                  onPressed: _receipt() == null ? null : _shareReceiptText,
                  icon: const Icon(Icons.chat_outlined),
                  label: Text(l.sendReceipt),
                ),
              ),
            ],
          ),
          // 13.10: возврат по чеку прямо с телефона (как в кассе): весь чек или выбранные строки.
          if (!r.pending && _sale != null && !checkFullyReturned(r.status, _sale)) ...[
            const SizedBox(height: 8),
            OutlinedButton.icon(
              key: const Key('checkReturnBtn'), // 2026-11-05 (E2E)
              style: OutlinedButton.styleFrom(minimumSize: const Size.fromHeight(48), foregroundColor: context.pal.danger),
              onPressed: () async {
                if (!checkAccess(context, ref, Session.employeeReturn)) return;
                final done = await Navigator.of(context).push<bool>(
                  MaterialPageRoute(
                    builder: (_) => ReturnScreen(saleId: r.id, number: r.number, sale: _sale!),
                  ),
                );
                if (done == true && context.mounted) _close();
              },
              icon: const Icon(Icons.undo_rounded),
              label: Text(l.returnTitle),
            ),
          ],
          if (r.pending && r.local?.status == 'failed') ...[
            const SizedBox(height: 10),
            FilledButton(
              onPressed: () async {
                await ref.read(databaseProvider).retryFailed(r.id);
                await ref.read(syncProvider).runOnce();
                if (context.mounted) _close();
              },
              child: Text(l.sendAgain),
            ),
            // 2026-10-22 (мобилка, деньги): отклонённый сервером чек можно снять — он не уйдёт и не держит закрытие смены.
            const SizedBox(height: 8),
            OutlinedButton(
              style: OutlinedButton.styleFrom(foregroundColor: context.pal.danger),
              onPressed: () async {
                final ok = await showDialog<bool>(
                  context: context,
                  builder: (c) => AlertDialog(
                    content: Text(l.dropRowAsk),
                    actions: [
                      TextButton(onPressed: () => Navigator.pop(c, false), child: Text(l.cancel)),
                      FilledButton(onPressed: () => Navigator.pop(c, true), child: Text(l.dropRow)),
                    ],
                  ),
                );
                if (ok != true) return;
                await OutboxMeta.drop(ref.read(databaseProvider), r.local!);
                if (context.mounted) _close();
              },
              child: Text(l.dropRow),
            ),
          ],
          const SizedBox(height: 14),
          Container(
            padding: const EdgeInsets.all(14),
            decoration: BoxDecoration(
              border: Border.all(color: pal.border),
              borderRadius: BorderRadius.circular(12),
            ),
            child: Row(
              mainAxisAlignment: MainAxisAlignment.center,
              children: [
                Icon(Icons.lock_outline_rounded, size: 16, color: pal.textSoft),
                const SizedBox(width: 6),
                Text(l.returnByAdmin, style: TextStyle(color: pal.textSoft, fontSize: 12.5)),
              ],
            ),
          ),
        ],
      ),
    );
  }
}
/// 2026-11-28 (П1): QR чека → продажа на сервере → карточка чека. Не нашлась — «введите номер с бумаги»; нет связи — сообщение.
Future<void> openCheckByQr(BuildContext context, WidgetRef ref, ReceiptQr qr) async {
  final l = context.l;
  CheckRow? row;
  try {
    row = await CheckLookup.byQr(ref.read(apiProvider), qr);
  } catch (_) {
    if (context.mounted) toast(context, qr.number != null ? l.checkOfflineNumber('${qr.number}') : l.checkQrNotFound, error: true);
    return;
  }
  if (!context.mounted) return;
  if (row == null) {
    toast(context, qr.number != null ? l.checkNotFoundNumber('${qr.number}') : l.checkQrNotFound, error: true);
    return;
  }
  await context.push('/checks/detail', extra: row);
}

/// 2026-11-28 (П1): камера только для QR чека — возвращает первое прочитанное значение.
class ReceiptQrScanPage extends StatefulWidget {
  const ReceiptQrScanPage({super.key});
  @override
  State<ReceiptQrScanPage> createState() => _ReceiptQrScanPageState();
}

class _ReceiptQrScanPageState extends State<ReceiptQrScanPage> {
  final _camera = MobileScannerController(formats: const [BarcodeFormat.qrCode, BarcodeFormat.code128], detectionSpeed: DetectionSpeed.normal);
  bool _done = false;

  @override
  void dispose() {
    _camera.dispose();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) {
    final l = context.l;
    return Scaffold(
      appBar: ScreenTitle(l.checkScanQr),
      backgroundColor: Colors.black,
      body: MobileScanner(
        controller: _camera,
        onDetect: (cap) {
          final v = cap.barcodes.firstOrNull?.rawValue;
          if (_done || v == null || v.isEmpty) return;
          _done = true;
          Navigator.pop(context, v);
        },
        errorBuilder: (c, e) => Center(
          child: Padding(
            padding: const EdgeInsets.all(24),
            child: Text(l.cameraUnavailable, textAlign: TextAlign.center, style: const TextStyle(color: Colors.white70)),
          ),
        ),
      ),
    );
  }
}
