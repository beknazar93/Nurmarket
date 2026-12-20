import 'dart:async';

import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:intl/intl.dart';

import '../../core/api/api_client.dart';
import '../../core/providers.dart';
import '../../core/util/ui.dart';
import '../marketplace/paid_tool_ui.dart';
import '../stock/product_batches.dart' show parseBatchDate;
import 'ai_procurement.dart' show AiProcurementLockLabel;
import 'admin_receive.dart' show adminReceiveRepoProvider;

/// 2026-12-13 (режим кассы для терминалов, «Закупки»): раздел «Закупки» — хаб с крупными кнопками (Принять товар, Накладная из файла,
/// Заказ поставщику, Журнал закупок) и сам журнал. Журнал на десктопе берётся с сервера (`PurchasesRegistryLoader` →
/// GET suppliers/receipts/ с page, limit, supplier_id, date_from, date_to), поэтому здесь тот же запрос — своих адресов не выдумано.
/// Закупка, долг и состав приходов — только тем, кому открыта закупочная цена (`Session.canSeePurchase`, как «Поступления и партии»).

/// Кнопка хаба: подпись, пояснение, значок, адрес. Видна, только если сессии открыт этот адрес ([Session.canRoute]).
class _HubItem {
  final String route;
  final IconData icon;
  final String title;
  final String sub;
  const _HubItem(this.route, this.icon, this.title, this.sub);
}

class PurchasesHubScreen extends ConsumerWidget {
  const PurchasesHubScreen({super.key});

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final s = ref.watch(sessionProvider);
    final items = <_HubItem>[
      _HubItem('/admin/receive', Icons.move_to_inbox_rounded, context.t5('Принять товар', 'Товарды кабыл алуу', 'Tovar qabul qilish', 'Receive goods', 'Mal kabul'), context.t5('Сканер, поставщик, цены продажи', 'Сканер, жеткирүүчү, сатуу баалары', 'Skaner, yetkazib beruvchi, sotuv narxlari', 'Scanner, supplier, sale prices', 'Tarayıcı, tedarikçi, satış fiyatları')),
      _HubItem('/admin/invoice', Icons.upload_file_rounded, context.t5('Накладная из файла', 'Файлдан накладная', 'Fayldan hisob-faktura', 'Invoice from a file', 'Dosyadan irsaliye'), context.t5('Excel, CSV или XML поставщика', 'Жеткирүүчүнүн Excel, CSV же XML', 'Yetkazib beruvchining Excel, CSV yoki XML', 'Supplier Excel, CSV or XML', 'Tedarikçinin Excel, CSV veya XML dosyası')),
      _HubItem('/admin/purchase', Icons.local_shipping_outlined, context.t5('Заказ поставщику', 'Жеткирүүчүгө заказ', 'Yetkazib beruvchiga buyurtma', 'Supplier order', 'Tedarikçi siparişi'), context.t5('Что заканчивается и сколько заказать', 'Эмне бүтүп баратат, канча заказ кылуу', 'Nima tugayapti va qancha buyurtma qilish', 'What is running out and how much to order', 'Neyin bittiği ve ne kadar sipariş edileceği')),
      _HubItem('/admin/quick-receipt', Icons.bolt_rounded, context.t5('Быстрая приёмка', 'Тез кабыл алуу', 'Tezkor qabul', 'Quick receiving', 'Hızlı mal kabul'), context.t5('Приход одной суммой, без товаров', 'Бир сумма менен кирүү, товарсыз', 'Bitta summadagi kirim, tovarsiz', 'A delivery as one amount, no goods', 'Ürünsüz tek tutarlık giriş')), // 2026-12-16 (аудит 16.12)
      _HubItem('/admin/min-order', Icons.low_priority_rounded, context.t5('Заказ по минимуму', 'Минимум боюнча заказ', 'Minimum bo‘yicha buyurtma', 'Order to minimum', 'Asgariye göre sipariş'), context.t5('Что ниже минимума и сколько заказать', 'Минимумдан эмне төмөн жана канча заказ кылуу', 'Nima minimumdan past va qancha buyurtma qilish', 'What is below the minimum and how much to order', 'Neyin asgarinin altında ve ne kadar sipariş edileceği')),
      _HubItem('/admin/ai-procurement', Icons.auto_awesome_rounded, context.t5('ИИ-закупщик', 'ЖИ-сатып алуучу', 'AI xaridchi', 'AI Buyer', 'YZ Satın Alma'), context.t5('Что и сколько заказать у каждого поставщика', 'Ар бир жеткирүүчүдөн эмнени жана канча заказ кылуу', 'Har bir yetkazib beruvchidan nima va qancha buyurtma qilish', 'What and how much to order from each supplier', 'Her tedarikçiden ne kadar sipariş edileceği')), // 2026-12-19 (ТЗ «ИИ-закупщик»): платный модуль ai_procurement
      _HubItem('/admin/purchases/journal', Icons.receipt_long_outlined, context.t5('Журнал закупок', 'Сатып алуу журналы', 'Xaridlar jurnali', 'Purchase journal', 'Alış günlüğü'), context.t5('Приходы по датам и поставщикам', 'Күн жана жеткирүүчү боюнча кирешелер', "Sana va yetkazib beruvchi bo'yicha kirimlar", 'Receipts by date and supplier', 'Tarihe ve tedarikçiye göre girişler')),
    ].where((i) => s == null || s.canRoute(i.route)).toList();
    return Scaffold(
      appBar: ScreenTitle(context.t5('Закупки', 'Сатып алуулар', 'Xaridlar', 'Purchases', 'Alışlar')),
      body: LayoutBuilder(
        builder: (c, box) {
          final cols = box.maxWidth >= 900 ? 4 : (box.maxWidth >= 560 ? 2 : 1);
          final tile = (box.maxWidth - 32 - (cols - 1) * 12) / cols;
          return SingleChildScrollView(
            padding: const EdgeInsets.fromLTRB(16, 8, 16, 16),
            child: Wrap(
              spacing: 12,
              runSpacing: 12,
              children: [
                for (final i in items)
                  SizedBox(
                    width: tile,
                    child: Panel(
                      key: Key('hub_${i.route}'),
                      onTap: () => openGated(context, i.route), // 2026-12-13: «Заказ поставщику» — модуль «Закупки», как на кассе
                      padding: const EdgeInsets.all(16),
                      child: ConstrainedBox(
                        constraints: const BoxConstraints(minHeight: 96),
                        child: Column(
                          crossAxisAlignment: CrossAxisAlignment.start,
                          mainAxisAlignment: MainAxisAlignment.center,
                          children: [
                            Icon(i.icon, size: 32, color: context.pal.action),
                            const SizedBox(height: 10),
                            i.route == '/admin/ai-procurement'
                                ? AiProcurementLockLabel(child: Text(i.title, style: const TextStyle(fontWeight: FontWeight.w800, fontSize: 17)))
                                : PaidLockLabel(route: i.route, child: Text(i.title, style: const TextStyle(fontWeight: FontWeight.w800, fontSize: 17))),
                            const SizedBox(height: 2),
                            Text(i.sub, style: TextStyle(color: context.pal.textSoft, fontSize: 12.5)),
                          ],
                        ),
                      ),
                    ),
                  ),
              ],
            ),
          );
        },
      ),
    );
  }
}

// ------------------------------------------------------------------------------------------------ журнал

/// Позиция прихода (из строки списка или карточки прихода).
class JournalLine {
  final String name, barcode, unit;
  final double qty, cost;
  const JournalLine({required this.name, this.barcode = '', this.unit = '', this.qty = 0, this.cost = 0});
  double get sum => qty * cost;
}

/// Приход от поставщика в журнале.
class JournalReceipt {
  final String id, number, supplierName, createdBy, paymentType, comment;
  final String supplierId;
  final DateTime? at;
  final double total, returned, debt;
  final int itemsCount;
  final List<JournalLine> lines;
  const JournalReceipt({
    required this.id,
    this.number = '',
    this.supplierId = '',
    this.supplierName = '',
    this.createdBy = '',
    this.paymentType = '',
    this.comment = '',
    this.at,
    this.total = 0,
    this.returned = 0,
    this.debt = 0,
    this.itemsCount = 0,
    this.lines = const [],
  });

  /// Разбор ответа suppliers/receipts/ (поля как у десктопа: `ParseReceipt`): number_display / number, total_amount, debt_amount,
  /// payment_type, items[] (product_name, qty, purchase_price, barcode, unit). Долг: поле сервера, а у прихода «в долг» без поля — вся сумма.
  factory JournalReceipt.fromJson(Map<String, dynamic> r) {
    final rawItems = r['items'] is List ? r['items'] as List : (r['lines'] is List ? r['lines'] as List : const []);
    final lines = [
      for (final it in rawItems)
        if (it is Map)
          JournalLine(
            name: str(it.cast<String, dynamic>(), 'product_name') ?? str(it.cast<String, dynamic>(), 'name') ?? '',
            barcode: str(it.cast<String, dynamic>(), 'barcode') ?? '',
            unit: str(it.cast<String, dynamic>(), 'unit') ?? '',
            qty: num0(it.cast<String, dynamic>(), 'qty'),
            cost: num0(it.cast<String, dynamic>(), 'purchase_price'),
          ),
    ];
    final total = num0(r, 'total_amount') > 0 ? num0(r, 'total_amount') : lines.fold<double>(0, (a, x) => a + x.sum);
    final type = (str(r, 'payment_type') ?? '').toLowerCase();
    final hasDebt = r['debt_amount'] != null;
    final debt = hasDebt ? num0(r, 'debt_amount') : (type == 'debt' ? total : 0.0);
    return JournalReceipt(
      id: str(r, 'id') ?? '',
      number: str(r, 'number_display') ?? str(r, 'number') ?? '',
      supplierId: str(r, 'supplier_id') ?? str(r, 'supplier') ?? '',
      supplierName: str(r, 'supplier_name') ?? '',
      createdBy: str(r, 'created_by_name') ?? '',
      paymentType: type,
      comment: str(r, 'comment') ?? '',
      at: parseBatchDate(str(r, 'created_at') ?? str(r, 'date')),
      total: total,
      returned: num0(r, 'returned_amount'),
      debt: debt < 0 ? 0 : debt,
      itemsCount: r['items_count'] is num ? (r['items_count'] as num).toInt() : lines.length,
      lines: lines,
    );
  }
}

/// Страница журнала.
class JournalPage {
  final List<JournalReceipt> items;
  final bool hasNext;
  final int count;

  /// Сумма по фильтру на сервере (meta.total_amount); null — сервер не прислал, показываем сумму загруженного.
  final double? total;
  const JournalPage(this.items, this.hasNext, this.count, this.total);
}

class PurchaseJournalRepository {
  final ApiClient api;
  PurchaseJournalRepository(this.api);
  static const pageSize = 50;
  static final _day = DateFormat('yyyy-MM-dd');

  Future<JournalPage> load({int page = 1, DateTime? from, DateTime? to, String? supplierId}) async {
    final data = await api.get(
      'api/main/suppliers/receipts/',
      query: {
        'page': page,
        'limit': pageSize,
        if (supplierId != null && supplierId.isNotEmpty) 'supplier_id': supplierId,
        if (from != null) 'date_from': _day.format(from),
        if (to != null) 'date_to': _day.format(to),
      },
    );
    final rows = asList(data);
    // как у десктопа: приход чужого поставщика (сервер фильтр не применил) отбрасывается на месте
    final items = [
      for (final r in rows)
        if (supplierId == null || supplierId.isEmpty || (JournalReceipt.fromJson(r).supplierId.isEmpty || JournalReceipt.fromJson(r).supplierId == supplierId)) JournalReceipt.fromJson(r),
    ];
    final meta = data is Map && data['meta'] is Map ? (data['meta'] as Map).cast<String, dynamic>() : null;
    return JournalPage(
      items,
      data is Map && data['next'] != null,
      data is Map && data['count'] is num ? (data['count'] as num).toInt() : items.length,
      meta != null && meta['total_amount'] != null ? num0(meta, 'total_amount') : null,
    );
  }

  /// Приход целиком (состав), если список строк не отдал.
  Future<JournalReceipt> detail(String id) async {
    final data = await api.get('api/main/suppliers/receipts/${Uri.encodeComponent(id)}/');
    if (data is Map) return JournalReceipt.fromJson(data.cast<String, dynamic>());
    throw ApiException(ApiText.networkError);
  }
}

final purchaseJournalRepoProvider = Provider((ref) => PurchaseJournalRepository(ref.watch(apiProvider)));

class PurchaseJournalScreen extends ConsumerStatefulWidget {
  const PurchaseJournalScreen({super.key});
  @override
  ConsumerState<PurchaseJournalScreen> createState() => _PurchaseJournalScreenState();
}

class _PurchaseJournalScreenState extends ConsumerState<PurchaseJournalScreen> {
  static final _fmt = DateFormat('dd.MM.yyyy HH:mm');
  final _items = <JournalReceipt>[];
  final _scroll = ScrollController();
  List<(String, String)> _suppliers = [];
  String? _supplierId;
  DateTimeRange? _range;
  int _page = 1;
  bool _hasNext = false;
  bool _loading = false;
  String? _error;
  double? _serverTotal;
  int _count = 0;

  /// Номер запроса: ответ на устаревший фильтр отбрасывается.
  int _seq = 0;

  @override
  void initState() {
    super.initState();
    _scroll.addListener(() {
      if (_scroll.hasClients && _scroll.position.pixels > _scroll.position.maxScrollExtent - 300 && _hasNext && !_loading) unawaited(_load(more: true));
    });
    ref.read(adminReceiveRepoProvider).suppliers().then((s) {
      if (mounted) setState(() => _suppliers = s);
    }).catchError((_) {});
    unawaited(_load());
  }

  @override
  void dispose() {
    _scroll.dispose();
    super.dispose();
  }

  Future<void> _load({bool more = false}) async {
    if (_loading && more) return;
    final seq = ++_seq;
    setState(() {
      _loading = true;
      _error = null;
      if (!more) {
        _items.clear();
        _page = 1;
      }
    });
    try {
      final p = await ref.read(purchaseJournalRepoProvider).load(page: _page, from: _range?.start, to: _range?.end, supplierId: _supplierId);
      if (!mounted || seq != _seq) return;
      setState(() {
        final seen = {for (final x in _items) x.id};
        _items.addAll(p.items.where((x) => x.id.isEmpty || seen.add(x.id)));
        _hasNext = p.hasNext && p.items.isNotEmpty;
        _page++;
        _count = p.count;
        _serverTotal = p.total;
      });
    } on ApiException catch (e) {
      if (mounted && seq == _seq) setState(() => _error = e.message);
    } finally {
      if (mounted && seq == _seq) setState(() => _loading = false);
    }
  }

  Future<void> _pickRange() async {
    final now = DateTime.now();
    final r = await showDateRangePicker(context: context, firstDate: DateTime(now.year - 5), lastDate: now, initialDateRange: _range);
    if (r == null || !mounted) return;
    setState(() => _range = r);
    await _load();
  }

  Future<void> _open(JournalReceipt r) async {
    var full = r;
    if (r.lines.isEmpty && r.itemsCount > 0) {
      try {
        full = await ref.read(purchaseJournalRepoProvider).detail(r.id);
      } on ApiException catch (e) {
        if (mounted) toast(context, e.message, error: true);
        return;
      }
    }
    if (!mounted) return;
    await showDialog<void>(
      context: context,
      builder: (c) => _ReceiptDialog(receipt: full, fmt: _fmt),
    );
  }

  String _payText(JournalReceipt r) {
    if (r.debt > 0.004) return context.t5('Долг ${money(r.debt)}', 'Карыз ${money(r.debt)}', 'Qarz ${money(r.debt)}', 'Debt ${money(r.debt)}', 'Borç ${money(r.debt)}');
    return context.t5('Оплачено', 'Төлөндү', "To'langan", 'Paid', 'Ödendi');
  }

  @override
  Widget build(BuildContext context) {
    final pal = context.pal;
    final wide = MediaQuery.sizeOf(context).width >= 900;
    final sum = _serverTotal ?? _items.fold<double>(0, (a, x) => a + x.total);
    final debt = _items.fold<double>(0, (a, x) => a + x.debt);
    final rangeText = _range == null
        ? context.t5('Все даты', 'Бардык күндөр', 'Barcha sanalar', 'All dates', 'Tüm tarihler')
        : '${DateFormat('dd.MM.yy').format(_range!.start)} – ${DateFormat('dd.MM.yy').format(_range!.end)}';
    return Scaffold(
      appBar: ScreenTitle(context.t5('Журнал закупок', 'Сатып алуу журналы', 'Xaridlar jurnali', 'Purchase journal', 'Alış günlüğü')),
      body: Column(
        children: [
          Padding(
            padding: const EdgeInsets.fromLTRB(16, 4, 16, 6),
            child: Wrap(
              spacing: 12,
              runSpacing: 8,
              crossAxisAlignment: WrapCrossAlignment.center,
              children: [
                SizedBox(
                  width: wide ? 320 : double.infinity,
                  child: DropdownButtonFormField<String?>(
                    key: ValueKey('jsup-${_suppliers.length}-$_supplierId'),
                    initialValue: _suppliers.any((s) => s.$1 == _supplierId) ? _supplierId : null,
                    isExpanded: true,
                    decoration: InputDecoration(labelText: context.l.supplierName, isDense: true),
                    items: [
                      DropdownMenuItem<String?>(value: null, child: Text(context.t5('Все поставщики', 'Бардык жеткирүүчүлөр', 'Barcha yetkazib beruvchilar', 'All suppliers', 'Tüm tedarikçiler'))),
                      for (final (id, name) in _suppliers) DropdownMenuItem<String?>(value: id, child: Text(name, overflow: TextOverflow.ellipsis)),
                    ],
                    onChanged: (v) {
                      setState(() => _supplierId = v);
                      unawaited(_load());
                    },
                  ),
                ),
                OutlinedButton.icon(key: const Key('journalRange'), style: OutlinedButton.styleFrom(minimumSize: const Size(64, 48)), onPressed: _pickRange, icon: const Icon(Icons.date_range_rounded), label: Text(rangeText)),
                if (_range != null)
                  TextButton(
                    key: const Key('journalRangeClear'),
                    style: TextButton.styleFrom(minimumSize: const Size(48, 48)),
                    onPressed: () {
                      setState(() => _range = null);
                      unawaited(_load());
                    },
                    child: Text(context.t5('Сбросить', 'Тазалоо', 'Tozalash', 'Clear', 'Temizle')),
                  ),
              ],
            ),
          ),
          if (wide)
            Container(
              height: 34,
              padding: const EdgeInsets.symmetric(horizontal: 16),
              decoration: BoxDecoration(color: pal.window, border: Border(bottom: BorderSide(color: pal.border))),
              child: Row(
                children: [
                  for (final (flex, t) in [
                    (3, context.t5('Дата', 'Күнү', 'Sana', 'Date', 'Tarih')),
                    (3, context.t5('Номер', 'Номери', 'Raqam', 'Number', 'Numara')),
                    (5, context.t5('Поставщик', 'Жеткирүүчү', 'Yetkazib beruvchi', 'Supplier', 'Tedarikçi')),
                    (2, context.t5('Позиций', 'Саптар', 'Qatorlar', 'Items', 'Kalem')),
                    (3, context.t5('Сумма', 'Сумма', 'Summa', 'Sum', 'Tutar')),
                    (3, context.t5('Оплата / долг', 'Төлөм / карыз', "To'lov / qarz", 'Payment / debt', 'Ödeme / borç')),
                  ])
                    Expanded(flex: flex, child: Text(t, style: TextStyle(fontSize: 12, fontWeight: FontWeight.w800, color: pal.textSoft))),
                ],
              ),
            ),
          Expanded(
            child: _error != null && _items.isEmpty
                ? Center(
                    child: Padding(
                      padding: const EdgeInsets.all(24),
                      child: Column(
                        mainAxisSize: MainAxisSize.min,
                        children: [
                          Text(_error!, key: const Key('journalError'), textAlign: TextAlign.center, style: TextStyle(color: pal.danger)),
                          const SizedBox(height: 12),
                          FilledButton(style: FilledButton.styleFrom(minimumSize: const Size(120, 48)), onPressed: _load, child: Text(context.t5('Повторить', 'Кайра', 'Qayta', 'Retry', 'Tekrar'))),
                        ],
                      ),
                    ),
                  )
                : _items.isEmpty && !_loading
                ? Center(child: Text(context.t5('Приходов нет', 'Кирешелер жок', "Kirimlar yo'q", 'No receipts', 'Giriş yok'), key: const Key('journalEmpty'), style: TextStyle(color: pal.textSoft)))
                : ListView.builder(
                    key: const Key('journalList'),
                    controller: _scroll,
                    padding: const EdgeInsets.fromLTRB(16, 4, 16, 8),
                    itemCount: _items.length + (_loading || _hasNext ? 1 : 0),
                    itemBuilder: (c, i) {
                      if (i >= _items.length) return Padding(padding: const EdgeInsets.all(12), child: Center(child: _loading ? const CircularProgressIndicator() : const SizedBox.shrink()));
                      final r = _items[i];
                      final date = r.at == null ? '—' : _fmt.format(r.at!);
                      final num = r.number.isEmpty ? '—' : r.number;
                      final sup = r.supplierName.isEmpty ? context.l.noSupplier : r.supplierName;
                      if (wide) {
                        return InkWell(
                          key: Key('journalRow_$i'),
                          onTap: () => _open(r),
                          child: Container(
                            height: 52,
                            decoration: BoxDecoration(border: Border(bottom: BorderSide(color: pal.border))),
                            child: Row(
                              children: [
                                Expanded(flex: 3, child: Text(date, maxLines: 1, overflow: TextOverflow.ellipsis)),
                                Expanded(flex: 3, child: Text(num, maxLines: 1, overflow: TextOverflow.ellipsis)),
                                Expanded(flex: 5, child: Text(sup, maxLines: 1, overflow: TextOverflow.ellipsis, style: const TextStyle(fontWeight: FontWeight.w700))),
                                Expanded(flex: 2, child: Text('${r.itemsCount}')),
                                Expanded(flex: 3, child: Text(money(r.total), style: const TextStyle(fontWeight: FontWeight.w800))),
                                Expanded(flex: 3, child: Text(_payText(r), maxLines: 1, overflow: TextOverflow.ellipsis, style: TextStyle(color: r.debt > 0.004 ? pal.warn : pal.success, fontWeight: FontWeight.w700))),
                              ],
                            ),
                          ),
                        );
                      }
                      return Padding(
                        padding: const EdgeInsets.only(bottom: 8),
                        child: Panel(
                          key: Key('journalRow_$i'),
                          onTap: () => _open(r),
                          padding: const EdgeInsets.fromLTRB(12, 10, 12, 10),
                          child: Row(
                            children: [
                              Expanded(
                                child: Column(
                                  crossAxisAlignment: CrossAxisAlignment.start,
                                  children: [
                                    Text(sup, style: const TextStyle(fontWeight: FontWeight.w700)),
                                    Text('$date · $num · ${r.itemsCount}', style: TextStyle(fontSize: 12, color: pal.textSoft)),
                                    Text(_payText(r), style: TextStyle(fontSize: 12, fontWeight: FontWeight.w700, color: r.debt > 0.004 ? pal.warn : pal.success)),
                                  ],
                                ),
                              ),
                              Text(money(r.total), style: const TextStyle(fontWeight: FontWeight.w800)),
                            ],
                          ),
                        ),
                      );
                    },
                  ),
          ),
          Container(
            key: const Key('journalFooter'),
            width: double.infinity,
            padding: const EdgeInsets.fromLTRB(16, 8, 16, 8),
            decoration: BoxDecoration(color: pal.panel, border: Border(top: BorderSide(color: pal.border))),
            child: SafeArea(
              top: false,
              child: Wrap(
                spacing: 16,
                runSpacing: 4,
                children: [
                  Text('${context.t5('Приходов', 'Кирешелер', 'Kirimlar', 'Receipts', 'Giriş')}: ${_count > _items.length ? '${_items.length} / $_count' : '${_items.length}'}', style: const TextStyle(fontWeight: FontWeight.w700)),
                  Text('${context.t5('Сумма', 'Сумма', 'Summa', 'Sum', 'Tutar')}: ${money(sum)}', key: const Key('journalSum'), style: const TextStyle(fontWeight: FontWeight.w800)),
                  Text('${context.t5('Долг (загруженное)', 'Карыз (жүктөлгөн)', 'Qarz (yuklangan)', 'Debt (loaded)', 'Borç (yüklenen)')}: ${money(debt)}', key: const Key('journalDebt'), style: TextStyle(fontWeight: FontWeight.w700, color: debt > 0.004 ? pal.warn : pal.textSoft)),
                ],
              ),
            ),
          ),
        ],
      ),
    );
  }
}

/// Состав прихода: позиции, закупка, сумма.
class _ReceiptDialog extends StatelessWidget {
  final JournalReceipt receipt;
  final DateFormat fmt;
  const _ReceiptDialog({required this.receipt, required this.fmt});

  @override
  Widget build(BuildContext context) {
    final r = receipt;
    final pal = context.pal;
    return AlertDialog(
      title: Text([if (r.number.isNotEmpty) r.number, if (r.at != null) fmt.format(r.at!)].join(' · ').isEmpty ? context.t5('Приход', 'Кирешe', 'Kirim', 'Receipt', 'Giriş') : [if (r.number.isNotEmpty) r.number, if (r.at != null) fmt.format(r.at!)].join(' · ')),
      content: SizedBox(
        width: 640,
        child: Column(
          mainAxisSize: MainAxisSize.min,
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            Text(r.supplierName.isEmpty ? context.l.noSupplier : r.supplierName, style: const TextStyle(fontWeight: FontWeight.w800)),
            if (r.createdBy.isNotEmpty) Text(r.createdBy, style: TextStyle(color: pal.textSoft, fontSize: 12.5)),
            if (r.comment.isNotEmpty) Text(r.comment, style: TextStyle(color: pal.textSoft, fontSize: 12.5)),
            const SizedBox(height: 8),
            Flexible(
              child: r.lines.isEmpty
                  ? Text(context.t5('Состав не пришёл с сервера', 'Курамы сервердин жообунда жок', 'Tarkib serverdan kelmadi', 'The server sent no lines', 'Sunucu satırları göndermedi'), style: TextStyle(color: pal.textSoft))
                  : ListView.builder(
                      key: const Key('receiptLines'),
                      shrinkWrap: true,
                      itemCount: r.lines.length,
                      itemBuilder: (c, i) {
                        final x = r.lines[i];
                        return ListTile(
                          dense: true,
                          contentPadding: EdgeInsets.zero,
                          title: Text(x.name, maxLines: 2, overflow: TextOverflow.ellipsis),
                          subtitle: Text('${qtyText(x.qty)} ${x.unit} × ${money(x.cost)}${x.barcode.isEmpty ? '' : ' · ${x.barcode}'}'),
                          trailing: Text(money(x.sum), style: const TextStyle(fontWeight: FontWeight.w800)),
                        );
                      },
                    ),
            ),
            const Divider(),
            Text('${context.t5('Итого', 'Жыйынтык', 'Jami', 'Total', 'Toplam')}: ${money(r.total)}', style: const TextStyle(fontWeight: FontWeight.w800)),
            if (r.debt > 0.004) Text('${context.t5('Долг', 'Карыз', 'Qarz', 'Debt', 'Borç')}: ${money(r.debt)}', style: TextStyle(color: pal.warn, fontWeight: FontWeight.w700)),
            if (r.returned > 0.004) Text('${context.t5('Возвращено поставщику', 'Жеткирүүчүгө кайтарылды', 'Yetkazib beruvchiga qaytarildi', 'Returned to supplier', 'Tedarikçiye iade')}: ${money(r.returned)}'),
          ],
        ),
      ),
      actions: [TextButton(style: TextButton.styleFrom(minimumSize: const Size(64, 48)), onPressed: () => Navigator.pop(context), child: Text(context.l.close))],
    );
  }
}
