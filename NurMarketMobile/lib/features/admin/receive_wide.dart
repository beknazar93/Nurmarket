import 'package:flutter/material.dart';

import '../../core/util/ui.dart';
import '../stock/receive_units.dart' show qtyWithUnit;
import 'admin_receive.dart' show ReceiveLine;
import 'ai_procurement_logic.dart' show priceRiseLabel, priceRisePercent;

/// 2026-12-13 (режим кассы для терминалов, закупки): широкая раскладка приёмки — таблица на всю ширину
/// (название, штрихкод, количество, закупка, наценка %, продажа, сумма). Включается от 900 dp ([kReceiveWideWidth]);
/// на телефоне остаётся прежний вид карточек. Проведение и деньги здесь не считаются: все правки идут в те же [ReceiveLine],
/// что и у карточек, а `AdminReceiveRepository.post` не менялся.
const double kReceiveWideWidth = 900;

/// Широкая раскладка включается на альбомном экране от 900 dp (терминал, планшет); узкий и портретный вид — карточки, как на телефоне.
bool isWideLayout(BuildContext context) {
  final s = MediaQuery.sizeOf(context);
  return s.width >= kReceiveWideWidth && s.width > s.height;
}

/// Наценка → цена продажи тем же правилом, что у `MarginFields` (закупка × (1 + %), до копеек).
double priceFromMarkup(double cost, double pct) => (cost * (1 + pct / 100) * 100).round() / 100;

/// Колонки таблицы: фиксированные справа, «Название» и «Штрихкод» делят остаток.
class ReceiveCols {
  static const double qty = 150, cost = 104, markup = 84, price = 104, sum = 108, act = 48;
  static const double fixed = qty + cost + markup + price + sum + act;
}

/// Заголовок таблицы.
class ReceiveWideHeader extends StatelessWidget {
  const ReceiveWideHeader({super.key});
  @override
  Widget build(BuildContext context) {
    final style = TextStyle(fontSize: 12, fontWeight: FontWeight.w800, color: context.pal.textSoft);
    Widget cell(String t, double w, {TextAlign align = TextAlign.start}) => SizedBox(width: w, child: Text(t, style: style, textAlign: align, maxLines: 1, overflow: TextOverflow.ellipsis));
    return Container(
      key: const Key('recvWideHeader'),
      height: 34,
      padding: const EdgeInsets.symmetric(horizontal: 12),
      decoration: BoxDecoration(color: context.pal.window, border: Border(bottom: BorderSide(color: context.pal.border))),
      child: Row(
        children: [
          Expanded(flex: 5, child: Text(context.t5('Название', 'Аталышы', 'Nomi', 'Name', 'Ad'), style: style, maxLines: 1, overflow: TextOverflow.ellipsis)),
          Expanded(flex: 3, child: Text(context.t5('Штрихкод', 'Штрихкод', 'Shtrixkod', 'Barcode', 'Barkod'), style: style, maxLines: 1, overflow: TextOverflow.ellipsis)),
          cell(context.t5('Кол-во', 'Саны', 'Soni', 'Qty', 'Adet'), ReceiveCols.qty, align: TextAlign.center),
          cell(context.t5('Закупка', 'Сатып алуу', 'Xarid', 'Cost', 'Alış'), ReceiveCols.cost),
          cell(context.t5('Наценка %', 'Үстөк %', 'Ustama %', 'Markup %', 'Kâr %'), ReceiveCols.markup),
          cell(context.t5('Продажа', 'Сатуу', 'Sotuv', 'Sale', 'Satış'), ReceiveCols.price),
          cell(context.t5('Сумма', 'Сумма', 'Summa', 'Sum', 'Tutar'), ReceiveCols.sum, align: TextAlign.end),
          const SizedBox(width: ReceiveCols.act),
        ],
      ),
    );
  }
}

/// Строка таблицы. Поля цен — контроллеры экрана (у каждой строки свои, как у карточек).
class ReceiveWideRow extends StatelessWidget {
  final ReceiveLine line;
  final TextEditingController cost, price, markup;
  final void Function(double) onCost, onPrice, onMarkup;
  final VoidCallback onQtyMinus, onQtyPlus, onQtyTap, onRemove;
  const ReceiveWideRow({
    super.key,
    required this.line,
    required this.cost,
    required this.price,
    required this.markup,
    required this.onCost,
    required this.onPrice,
    required this.onMarkup,
    required this.onQtyMinus,
    required this.onQtyPlus,
    required this.onQtyTap,
    required this.onRemove,
  });

  Widget _field(TextEditingController c, void Function(double) on, {Key? key, bool error = false}) => Padding(
    padding: const EdgeInsets.only(right: 6),
    child: TextField(
      key: key,
      controller: c,
      keyboardType: const TextInputType.numberWithOptions(decimal: true),
      textInputAction: TextInputAction.done,
      // после ввода поле отпускает фокус: иначе USB-сканер «печатал» бы штрихкод в поле цены
      onSubmitted: (_) => FocusManager.instance.primaryFocus?.unfocus(),
      onChanged: (v) => on(parseNum(v) ?? 0),
      decoration: InputDecoration(isDense: true, contentPadding: const EdgeInsets.symmetric(horizontal: 8, vertical: 11), errorText: error ? '' : null, errorStyle: const TextStyle(height: 0, fontSize: 0)),
    ),
  );

  @override
  Widget build(BuildContext context) {
    final pal = context.pal;
    final costUp = !line.isNew && line.oldCost > 0 && (line.cost - line.oldCost).abs() > 0.004;
    final rise = line.isNew ? null : priceRisePercent(line.oldCost, line.cost);
    final sub = line.isNew
        ? context.t5('Новый товар', 'Жаңы товар', 'Yangi tovar', 'New product', 'Yeni ürün')
        : costUp
        ? '${money(line.oldCost)} → ${money(line.cost)}${rise == null ? '' : ' · ${priceRiseLabel(context.t5, rise)}'}' // 2026-12-19 (ТЗ «ИИ-закупщик»): метка «подорожал» от 10 %
        : '${context.t5('На складе', 'Кампада', 'Omborda', 'In stock', 'Stokta')}: ${qtyText(line.before)} ${line.unit}';
    return Container(
      key: ValueKey('recvWideRow_${identityHashCode(line)}'),
      height: 64,
      padding: const EdgeInsets.symmetric(horizontal: 12),
      decoration: BoxDecoration(border: Border(bottom: BorderSide(color: pal.border))),
      child: Row(
        children: [
          Expanded(
            flex: 5,
            child: Padding(
              padding: const EdgeInsets.only(right: 8),
              child: Column(
                mainAxisAlignment: MainAxisAlignment.center,
                crossAxisAlignment: CrossAxisAlignment.start,
                children: [
                  Text(line.name, maxLines: 1, overflow: TextOverflow.ellipsis, style: const TextStyle(fontWeight: FontWeight.w700)),
                  Text(sub, maxLines: 1, overflow: TextOverflow.ellipsis, style: TextStyle(fontSize: 12, color: line.isNew || costUp ? pal.warn : pal.textSoft)),
                ],
              ),
            ),
          ),
          Expanded(
            flex: 3,
            child: Padding(
              padding: const EdgeInsets.only(right: 8),
              child: Text(line.barcode.isEmpty ? '—' : line.barcode, maxLines: 1, overflow: TextOverflow.ellipsis, style: TextStyle(fontSize: 13, color: pal.textSoft)),
            ),
          ),
          SizedBox(
            width: ReceiveCols.qty,
            child: Row(
              children: [
                IconButton(
                  key: const Key('recvWideMinus'),
                  visualDensity: VisualDensity.compact,
                  constraints: const BoxConstraints(minWidth: 40, minHeight: 48),
                  padding: EdgeInsets.zero,
                  onPressed: onQtyMinus,
                  icon: const Icon(Icons.remove_circle_outline_rounded),
                ),
                Expanded(
                  child: InkWell(
                    key: const Key('recvWideQty'),
                    onTap: onQtyTap,
                    borderRadius: BorderRadius.circular(8),
                    child: Container(
                      alignment: Alignment.center,
                      height: 40,
                      decoration: BoxDecoration(color: pal.window, borderRadius: BorderRadius.circular(8)),
                      child: Text(qtyWithUnit(line.qty, line.unit), maxLines: 1, overflow: TextOverflow.ellipsis, style: const TextStyle(fontWeight: FontWeight.w800, fontSize: 15)),
                    ),
                  ),
                ),
                IconButton(
                  key: const Key('recvWidePlus'),
                  visualDensity: VisualDensity.compact,
                  constraints: const BoxConstraints(minWidth: 40, minHeight: 48),
                  padding: EdgeInsets.zero,
                  onPressed: onQtyPlus,
                  icon: Icon(Icons.add_circle_rounded, color: pal.action),
                ),
              ],
            ),
          ),
          SizedBox(width: ReceiveCols.cost, child: _field(cost, onCost, key: const Key('recvWideCost'), error: line.cost <= 0)),
          SizedBox(width: ReceiveCols.markup, child: _field(markup, onMarkup, key: const Key('recvWideMarkup'))),
          SizedBox(width: ReceiveCols.price, child: _field(price, onPrice, key: const Key('recvWidePrice'))),
          SizedBox(
            width: ReceiveCols.sum,
            child: Text(
              money(line.qty * line.cost),
              key: const Key('recvWideSum'),
              textAlign: TextAlign.end,
              maxLines: 1,
              overflow: TextOverflow.ellipsis,
              style: TextStyle(fontWeight: FontWeight.w800, color: line.cost > 0 && line.price > 0 && line.price < line.cost ? pal.danger : null),
            ),
          ),
          SizedBox(
            width: ReceiveCols.act,
            child: IconButton(key: const Key('recvWideRemove'), tooltip: context.t5('Убрать', 'Алып салуу', 'Olib tashlash', 'Remove', 'Kaldır'), onPressed: onRemove, icon: const Icon(Icons.delete_outline_rounded)),
          ),
        ],
      ),
    );
  }
}
