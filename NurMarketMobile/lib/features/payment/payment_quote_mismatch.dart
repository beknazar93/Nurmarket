// 2026-12-19 (аудит 19.12, размер файла): окно «Итог отличается от сервера» (сверка pos/quote) — вынесено из payment_screen.dart без изменения логики.
import 'package:flutter/material.dart';

import '../../core/util/ui.dart';
import 'sales_repository.dart';

/// 2026-12-18 (аудит 18.12, волна 2): итог сервера (pos/quote) не равен итогу телефона больше чем на 0,01 — показываем оба и строки сервера (если он их
/// вернул). «Принять» — «к оплате» берётся с сервера для этого состава чека (экран остаётся, кассир сверяет сумму и нажимает «Оплатить» ещё раз,
/// как после смены цены); «Отмена» — чек не тронут, оплата не идёт.
/// 2026-12-18 (ревью волны 2, п. 8): текст расхождения — для окна кассира и для отказа по просьбе Нур Советника (там окна нет).
String quoteMismatchText(BuildContext context, PosQuoteResult q) {
  final l = context.l;
  final server = q.serverTotal ?? q.localTotal;
  final rows = [for (final x in q.lines.take(5)) '• ${x.name}: ${money(x.amount)}${x.discount > 0 ? ' (−${money(x.discount)})' : ''}'];
  if (q.lines.length > 5) rows.add('+${q.lines.length - 5}');
  return [
    context.t5(
      'Телефон посчитал ${money(q.localTotal)} ${l.som}, сервер — ${money(server)} ${l.som}: цены или акции изменились.',
      'Телефон ${money(q.localTotal)} ${l.som} эсептеди, сервер — ${money(server)} ${l.som}: баалар же акциялар өзгөрдү.',
      'Telefon ${money(q.localTotal)} ${l.som} hisobladi, server — ${money(server)} ${l.som}: narxlar yoki aksiyalar o\'zgargan.',
      'The phone calculated ${money(q.localTotal)} ${l.som}, the server — ${money(server)} ${l.som}: prices or promotions changed.',
      'Telefon ${money(q.localTotal)} ${l.som} hesapladı, sunucu — ${money(server)} ${l.som}: fiyatlar veya kampanyalar değişti.',
    ),
    ...rows,
  ].join('\n');
}


/// Окно сверки: «Принять сумму сервера» → true, «Отмена»/закрытие → false/null. Текст — [quoteMismatchText].
Future<bool?> showQuoteMismatchDialog(BuildContext context, {required String text, required double server}) {
  final l = context.l;
  return showDialog<bool>(
    context: context,
    builder: (c) => AlertDialog(
      title: Text(c.t5('Итог отличается от сервера', 'Жыйынтык сервер менен дал келбейт', 'Jami server bilan mos emas', 'Total differs from the server', 'Toplam sunucuyla farklı')),
      content: Text(text),
      actions: [
        TextButton(onPressed: () => Navigator.pop(c, false), child: Text(l.cancel)),
        FilledButton(
          key: const Key('quoteAccept'),
          onPressed: () => Navigator.pop(c, true),
          child: Text(c.t5('Принять ${money(server)}', '${money(server)} кабыл алуу', '${money(server)} ni qabul qilish', 'Accept ${money(server)}', '${money(server)} kabul et')),
        ),
      ],
    ),
  );
}
