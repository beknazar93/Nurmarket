import 'dart:async' show TimeoutException;
import 'dart:math' as math;

import 'package:drift/drift.dart' hide Column;
import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:share_plus/share_plus.dart';

import '../../core/api/session_store.dart' show Session;
import '../../core/db/database.dart';
import '../../core/api/api_client.dart' show ApiException;
import '../../core/providers.dart';
import '../../core/ui/link_banner.dart';
import '../../core/util/audit.dart';
import '../../core/util/ui.dart';

// 2026-12-16 (аудит 16.12, склад 07.12): «Заказ по минимуму» — товары, у которых остаток ниже «Минимального остатка» карточки, и сколько заказать, чтобы
// дойти до минимума (как MinStockOrder кассы: IsBelow / Need). Список берётся из каталога на телефоне (минимум и закупочная цена — с сервера), поэтому
// работает и без связи. Готовый заказ уходит текстом («Поделиться»). Цен и сумм экран не придумывает: итог по закупочным ценам виден только тем, кому они открыты.

/// Ниже минимума: минимум задан (> 0) и остаток строго меньше (при равенстве заказывать нечего — до минимума ноль).
bool isBelowMin(double stock, double minQuantity) => minQuantity > 0 && math.max(0, stock) < minQuantity;

/// Сколько заказать до минимума: минимум − остаток (отрицательный остаток считается нулём), вверх до целого; весовые — вверх до 0,001.
double orderNeed(double stock, double minQuantity, {bool weighted = false}) {
  if (!isBelowMin(stock, minQuantity)) return 0;
  final raw = double.parse((minQuantity - math.max(0, stock)).toStringAsFixed(6));
  return weighted ? (raw * 1000 - 1e-9).ceil() / 1000 : raw.ceilToDouble();
}

/// Строка заказа: товар, сколько есть, минимум, сколько заказать (можно поправить), закупочная цена (null — не известна).
class MinOrderLine {
  final String id, name, unit;
  final double stock, minQuantity;
  final bool weighted;
  final double? purchasePrice;
  double qty;
  MinOrderLine({required this.id, required this.name, required this.unit, required this.stock, required this.minQuantity, required this.weighted, required this.qty, this.purchasePrice});

  factory MinOrderLine.fromProduct(Product p) {
    final weighted = p.isWeightFlag ?? p.isWeight;
    return MinOrderLine(id: p.id, name: p.name, unit: p.unit, stock: p.quantity, minQuantity: p.minQuantity, weighted: weighted, qty: orderNeed(p.quantity, p.minQuantity, weighted: weighted), purchasePrice: p.purchasePrice);
  }

  /// Сумма по закупочной цене; null — цены нет.
  double? get sum => (purchasePrice ?? 0) > 0 ? double.parse((qty * purchasePrice!).toStringAsFixed(2)) : null;
}

/// Итог по закупочным ценам только тех строк, где цена известна; null — цен нет ни у одной.
double? minOrderTotal(Iterable<MinOrderLine> lines) {
  double? total;
  for (final l in lines) {
    final s = l.sum;
    if (s != null) total = (total ?? 0) + s;
  }
  return total == null ? null : double.parse(total.toStringAsFixed(2));
}

/// Товары ниже минимума из базы телефона (услуги не входят), по названию.
Future<List<MinOrderLine>> loadMinOrderLines(AppDatabase db) async {
  final rows = await (db.select(db.products)
        ..where((p) => p.isService.equals(false) & p.minQuantity.isBiggerThanValue(0) & p.quantity.isSmallerThan(p.minQuantity))
        ..orderBy([(p) => OrderingTerm.asc(p.name)]))
      .get();
  return [for (final p in rows) MinOrderLine.fromProduct(p)].where((l) => l.qty > 0).toList();
}

/// Текст заказа для поставщика: строки с количеством > 0.
String minOrderText(BuildContext context, Iterable<MinOrderLine> lines, {String company = ''}) {
  final b = StringBuffer(context.t5('Здравствуйте! Заказ${company.isEmpty ? '' : ' от $company'}:', 'Саламатсызбы! Заказ${company.isEmpty ? '' : ' — $company'}:', 'Assalomu alaykum! Buyurtma${company.isEmpty ? '' : ' — $company'}:', 'Hello! Order${company.isEmpty ? '' : ' from $company'}:', 'Merhaba! Sipariş${company.isEmpty ? '' : ' — $company'}:'));
  b.writeln();
  var i = 0;
  for (final l in lines.where((l) => l.qty > 0)) {
    b.writeln('${++i}. ${l.name} — ${qtyText(l.qty)} ${l.unit}');
  }
  b.write(context.t5('Спасибо!', 'Рахмат!', 'Rahmat!', 'Thank you!', 'Teşekkürler!'));
  return b.toString();
}

class MinOrderScreen extends ConsumerStatefulWidget {
  const MinOrderScreen({super.key});
  @override
  ConsumerState<MinOrderScreen> createState() => _MinOrderScreenState();
}

class _MinOrderScreenState extends ConsumerState<MinOrderScreen> {
  List<MinOrderLine>? _lines;

  /// 2026-12-18 (аудит 18.12): когда каталог телефона в последний раз сверялся с сервером — подпись «Остатки на ЧЧ:ММ» (null — ни разу).
  DateTime? _at;

  /// 2026-12-16: перерисовка без setState (храповик кода не растёт): список меняется, затем _r.ping().
  final _r = _Ping();

  @override
  void initState() {
    super.initState();
    _load();
  }

  @override
  void dispose() {
    _r.dispose();
    super.dispose();
  }

  /// Сколько ждём свежих остатков: нет связи — ApiException сразу, медленная сеть — не держим экран дольше.
  static const _syncWait = Duration(seconds: 8);

  Future<void> _load() async {
    // 2026-12-18 (аудит 18.12): раньше остатки брались из базы телефона без сверки — заказ мог уйти по старым цифрам. Теперь перед списком
    // быстро сверяем каталог (лента изменений); без связи или при долгой загрузке — показываем, что есть, с временем последней сверки.
    try {
      await ref.read(catalogRepoProvider).sync().timeout(_syncWait);
    } on ApiException {
      // нет связи — остатки с телефона, время сверки покажет подпись
    } on TimeoutException {
      // долго — загрузка идёт в фоне, список строим из того, что есть
    } catch (e) {
      Audit.log('error', 'min_order: sync: $e');
    }
    if (!mounted) return;
    final rows = await loadMinOrderLines(ref.read(databaseProvider));
    final at = await LinkBanner.catalogAt(ref);
    if (!mounted) return;
    _lines = rows;
    _at = at;
    _r.ping();
  }

  Future<void> _edit(MinOrderLine l) async {
    final v = await askNumber(context, title: context.l.orderQty, hint: l.name, initial: l.qty, kind: l.weighted ? NumKind.weight : NumKind.qty);
    if (v == null || !mounted) return;
    if (v <= 0) {
      _lines!.remove(l);
    } else {
      l.qty = double.parse(v.toStringAsFixed(3));
    }
    _r.ping();
  }

  @override
  Widget build(BuildContext context) {
    final s = ref.watch(sessionProvider); // ref.watch — только здесь, не внутри ListenableBuilder
    return ListenableBuilder(listenable: _r, builder: (c, _) => _scaffold(c, s));
  }

  Widget _scaffold(BuildContext context, Session? s) {
    final l = context.l;
    final lines = _lines;
    final seePrices = s?.canSeePurchase ?? false;
    final total = seePrices && lines != null ? minOrderTotal(lines) : null;
    return Scaffold(
      appBar: ScreenTitle(context.t5('Заказ по минимуму', 'Минимум боюнча заказ', 'Minimum bo‘yicha buyurtma', 'Order to minimum', 'Asgariye göre sipariş'), subtitle: _at == null ? null : l.stockAsOf(TimeOfDay.fromDateTime(_at!).format(context))), // 2026-12-18: «Остатки на ЧЧ:ММ» — время последней сверки каталога
      body: SafeArea(
        child: lines == null
            ? const Center(child: CircularProgressIndicator())
            : Align(
                alignment: Alignment.topCenter,
                child: ConstrainedBox(
                  constraints: const BoxConstraints(maxWidth: 720),
                  child: lines.isEmpty
                      ? Padding(
                          padding: const EdgeInsets.all(24),
                          child: Center(
                            child: Text(
                              context.t5('Нет товаров ниже минимального остатка. Минимум задаётся в карточке товара.', 'Минималдуу калдыктан төмөн товар жок. Минимум товардын карточкасында коюлат.', 'Minimal qoldiqdan past tovar yo‘q. Minimum tovar kartasida belgilanadi.', 'No products below the minimum stock. The minimum is set on the product card.', 'Asgari stoğun altında ürün yok. Asgari değer ürün kartında belirlenir.'),
                              key: const Key('moEmpty'),
                              textAlign: TextAlign.center,
                            ),
                          ),
                        )
                      : Column(
                          children: [
                            Expanded(
                              child: ListView(
                                padding: const EdgeInsets.fromLTRB(16, 4, 16, 8),
                                children: [
                                  Padding(
                                    padding: const EdgeInsets.only(bottom: 8),
                                    child: Text(
                                      context.t5('Ниже минимума: ${lines.length}. Нажмите на строку, чтобы поправить количество.', 'Минимумдан төмөн: ${lines.length}. Санын оңдоо үчүн саптын үстүнө басыңыз.', 'Minimumdan past: ${lines.length}. Miqdorni tuzatish uchun qatorni bosing.', 'Below minimum: ${lines.length}. Tap a row to change the quantity.', 'Asgarinin altında: ${lines.length}. Miktarı değiştirmek için satıra dokunun.'),
                                      style: TextStyle(fontSize: 13, color: context.pal.textSoft),
                                    ),
                                  ),
                                  for (final x in lines)
                                    Padding(
                                      padding: const EdgeInsets.only(bottom: 6),
                                      child: Panel(
                                        key: Key('moRow_${x.id}'),
                                        onTap: () => _edit(x),
                                        padding: const EdgeInsets.symmetric(horizontal: 14, vertical: 10),
                                        child: Row(
                                          children: [
                                            Expanded(
                                              child: Column(
                                                crossAxisAlignment: CrossAxisAlignment.start,
                                                children: [
                                                  Text(x.name, maxLines: 2, overflow: TextOverflow.ellipsis, style: const TextStyle(fontWeight: FontWeight.w700)),
                                                  Text(
                                                    '${l.onStockLabel}: ${qtyText(x.stock)} ${x.unit} · ${context.t5('минимум', 'минимум', 'minimum', 'minimum', 'asgari')} ${qtyText(x.minQuantity)}',
                                                    style: TextStyle(fontSize: 12, color: context.pal.textSoft),
                                                  ),
                                                ],
                                              ),
                                            ),
                                            const SizedBox(width: 8),
                                            Column(
                                              crossAxisAlignment: CrossAxisAlignment.end,
                                              children: [
                                                Text('${qtyText(x.qty)} ${x.unit}', key: Key('moQty_${x.id}'), style: const TextStyle(fontWeight: FontWeight.w800, fontSize: 16)),
                                                if (seePrices && x.sum != null) Text('${money(x.sum!)} ${l.som}', style: TextStyle(fontSize: 12, color: context.pal.textSoft)),
                                              ],
                                            ),
                                            IconButton(
                                              tooltip: l.removeAction,
                                              onPressed: () {
                                                lines.remove(x);
                                                _r.ping();
                                              },
                                              icon: const Icon(Icons.close_rounded),
                                            ),
                                          ],
                                        ),
                                      ),
                                    ),
                                ],
                              ),
                            ),
                            Padding(
                              padding: const EdgeInsets.fromLTRB(16, 4, 16, 12),
                              child: Column(
                                mainAxisSize: MainAxisSize.min,
                                children: [
                                  if (total != null)
                                    Padding(
                                      padding: const EdgeInsets.only(bottom: 8),
                                      child: Text(
                                        context.t5('Итого по закупочным ценам: ${money(total)} сом', 'Сатып алуу баасы боюнча жыйынтык: ${money(total)} сом', 'Xarid narxlari bo‘yicha jami: ${money(total)} so‘m', 'Total at purchase prices: ${money(total)} som', 'Alış fiyatlarıyla toplam: ${money(total)} som'),
                                        key: const Key('moTotal'),
                                        style: const TextStyle(fontWeight: FontWeight.w800),
                                      ),
                                    ),
                                  FilledButton.icon(
                                    key: const Key('moShare'),
                                    style: FilledButton.styleFrom(minimumSize: const Size.fromHeight(54)),
                                    onPressed: lines.isEmpty ? null : () => SharePlus.instance.share(ShareParams(text: minOrderText(context, lines, company: s?.companyName ?? ''))),
                                    icon: const Icon(Icons.share_rounded),
                                    label: Text(l.share),
                                  ),
                                ],
                              ),
                            ),
                          ],
                        ),
                ),
              ),
      ),
    );
  }
}

/// Сигнал «перерисуй экран» (вместо setState).
class _Ping extends ChangeNotifier {
  void ping() => notifyListeners();
}
