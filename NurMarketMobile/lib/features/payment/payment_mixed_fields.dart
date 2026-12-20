// 2026-12-19 (аудит 19.12, оптимизация и размер файла): поле «Безналом» смешанной оплаты и подсказка про сумму — вынесено из payment_screen.dart
// (было ~40 строк внутри build на 1900-строчном экране). Логика прежняя: ввод в «Безналом» через [onChanged] пересчитывает «Наличными».
import 'package:flutter/material.dart';
import 'package:flutter/services.dart' show TextInputFormatter;

import '../../core/theme/tokens.dart';
import '../../core/util/ui.dart';
import 'sales_repository.dart';

class MixedCardPartFields extends StatelessWidget {
  /// Поле «Безналом» (парное с «Наличными» на экране оплаты).
  final TextEditingController controller;

  /// «К оплате» и введённые наличные — по ним считается, сходится ли сумма.
  final double total;
  final double received;

  /// Ввод в «Безналом»: экран пересчитывает «Наличными» = итог − безнал.
  final VoidCallback onChanged;
  const MixedCardPartFields({super.key, required this.controller, required this.total, required this.received, required this.onChanged});

  @override
  Widget build(BuildContext context) {
    final l = context.l;
    final pal = context.pal;
    return Column(
      crossAxisAlignment: CrossAxisAlignment.stretch,
      children: [
        const SizedBox(height: 12),
        FieldLabel(context.t5('Безналом', 'Накталайсыз', 'Naqdsiz', 'Cashless', 'Nakitsiz')),
        TextField(
          key: const Key('mixedCardPart'),
          controller: controller,
          keyboardType: const TextInputType.numberWithOptions(decimal: true),
          inputFormatters: [TextInputFormatter.withFunction((old, nw) => RegExp(r'^\d{0,10}([.,]\d{0,3})?$').hasMatch(nw.text) ? nw : old)],
          textInputAction: TextInputAction.done,
          onChanged: (_) => onChanged(),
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
    );
  }
}
