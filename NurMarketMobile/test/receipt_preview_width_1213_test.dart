import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:nurmarket/core/print/escpos.dart';
import 'package:nurmarket/features/profile/receipt_style_screen.dart';

// 2026-12-13: правый край чека в предпросмотре не обрезается ни на 58, ни на 80 мм, в том числе при крупном шрифте и отступах темы.
void main() {
  for (final mm in [58, 80]) {
    testWidgets('предпросмотр $mm мм: строка во всю ширину помещается', (t) async {
      final line = '${'0' * (lineWidth(mm) - 3)}сом';
      await t.pumpWidget(MaterialApp(
        theme: ThemeData(textTheme: const TextTheme(bodyMedium: TextStyle(letterSpacing: 0.5))),
        home: MediaQuery(
          data: const MediaQueryData(textScaler: TextScaler.linear(1.3)),
          child: Scaffold(body: SizedBox(width: 300, child: ReceiptPaperPreview(lines: [PrintLine(line, bold: true)], paperMm: mm))),
        ),
      ));
      final box = t.renderObject<RenderBox>(find.text(line));
      final p = TextPainter(text: t.widget<RichText>(find.descendant(of: find.text(line), matching: find.byType(RichText))).text, textDirection: TextDirection.ltr)..layout();
      expect(p.width, lessThanOrEqualTo(box.size.width));
    });
  }
}
