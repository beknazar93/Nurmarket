// 2026-12-13 (владелец: «в мобилке 2 экран не работает»): табло покупателя Sunmi T2 Mini (LCD 128×40) — состояния, раскладка и картинка.
// Раскладка и картинка проверяются настоящим шрифтом проекта (Montserrat): тестовый Ahem — квадраты и ничего не говорит о ширине букв.
import 'package:flutter/services.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:nurmarket/core/hw/customer_display_content.dart';
import 'package:nurmarket/core/hw/customer_display_render.dart';
import 'package:nurmarket/features/sale/cart.dart';

Future<void> _fonts() async {
  final m = FontLoader('Montserrat');
  for (final w in ['Regular', 'Bold']) {
    m.addFont(rootBundle.load('assets/fonts/Montserrat-$w.ttf'));
  }
  await m.load();
}

void main() {
  TestWidgetsFlutterBinding.ensureInitialized();
  setUpAll(() async {
    await _fonts();
    LcdRenderer.fontFamily = 'Montserrat';
  });
  tearDownAll(() => LcdRenderer.fontFamily = 'sans-serif-condensed');

  const ru = 'ru';
  final l = LcdLabels.of(ru);

  group('состояния', () {
    test('приветствие: название магазина и «Добро пожаловать»; без названия — NurCRM', () {
      final f = LcdContent.welcome(l, 'Нур Маркет');
      expect(f.top.left, 'Нур Маркет');
      expect(f.top.center, isTrue);
      expect(f.bottom.left, 'Добро пожаловать');
      expect(LcdContent.welcome(l, '  ').top.left, 'NurCRM');
      expect(LcdContent.welcome(l, null).top.left, 'NurCRM');
    });

    test('последний товар: название слева, сумма строки справа; ниже «Итого» с суммой чека', () {
      final f = LcdContent.item(l, name: 'Молоко 1 л', qty: 1, unit: 'шт', weighed: false, lineTotal: 95, total: 1250.5);
      expect(f.top.left, 'Молоко 1 л');
      expect(f.top.right, '95');
      expect(f.bottom.left, 'Итого:');
      expect(f.bottom.right, '1 250,5');
    });

    test('количество не 1 — «2× название»; весовой — «0,35 кг название»', () {
      final a = LcdContent.item(l, name: 'Хлеб', qty: 2, unit: 'шт', weighed: false, lineTotal: 60, total: 60);
      expect(a.top.left, '2× Хлеб');
      final w = LcdContent.item(l, name: 'Сыр', qty: 0.35, unit: 'кг', weighed: true, lineTotal: 210, total: 210);
      expect(w.top.left, '0,35 кг Сыр');
    });

    test('«К оплате»: сумма по центру с валютой', () {
      final f = LcdContent.toPay(l, 1250);
      expect(f.top.left, 'К оплате');
      expect(f.bottom.left, '1 250 сом');
      expect(f.bottom.center, isTrue);
    });

    test('после оплаты: со сдачей — «Сдача» и «Спасибо!»; без сдачи — «Спасибо!» и «Оплачено»', () {
      final a = LcdContent.paid(l, total: 1250, change: 50);
      expect(a.top.left, 'Сдача:');
      expect(a.top.right, '50');
      expect(a.bottom.left, 'Спасибо!');
      final b = LcdContent.paid(l, total: 1250, change: 0);
      expect(b.top.left, 'Спасибо!');
      expect(b.bottom.left, 'Оплачено:');
      expect(b.bottom.right, '1 250');
    });

    test('пустой чек', () {
      final f = LcdContent.emptyCheck(l, 'Нур');
      expect(f.top.left, 'Чек пуст');
      expect(f.bottom.left, 'Нур');
    });

    test('надписи на всех пяти языках, кыргызские буквы на месте', () {
      for (final lang in ['ru', 'ky', 'uz', 'en', 'tr']) {
        final x = LcdLabels.of(lang);
        for (final s in [x.welcome, x.total, x.toPay, x.thanks, x.change, x.paid, x.emptyCheck, x.test, x.som]) {
          expect(s.trim(), isNotEmpty, reason: lang);
        }
      }
      expect(LcdLabels.of('ky').welcome, contains('ң'));
      expect(LcdLabels.of('ky').toPay, contains('ө'));
      expect(LcdLabels.of('ky').toPay, contains('ү'));
      expect(LcdLabels.of('ky').test, contains('ү'));
    });

    test('название очищается от переводов строк и обрезается с «…»', () {
      expect(LcdContent.clean('  Молоко\n\t «Айран»  '), 'Молоко «Айран»');
      final long = LcdContent.clean('А' * 100);
      expect(long.length, LcdContent.maxChars);
      expect(long.endsWith('…'), isTrue);
    });
  });

  group('последний пробитый товар', () {
    CartLine line(String id, double qty, {double price = 10}) => CartLine(productId: id, name: 'Т$id', price: price, qty: qty);
    List<String> sigs(List<CartLine> ls) => [for (final x in ls) LcdContent.lineSignature(x)];

    test('новая строка — она; у прежней изменилось количество — она', () {
      final before = [line('a', 1), line('b', 1)];
      final b0 = sigs(before);
      expect(LcdContent.lastTouchedIndex(b0, [line('a', 1), line('b', 1), line('c', 1)]), 2);
      expect(LcdContent.lastTouchedIndex(b0, [line('a', 3), line('b', 1)]), 0);
    });

    test('ничего нового (удалили строку) — последняя строка; пустой чек — -1', () {
      final b0 = sigs([line('a', 1), line('b', 1)]);
      expect(LcdContent.lastTouchedIndex(b0, [line('a', 1)]), 0);
      expect(LcdContent.lastTouchedIndex(b0, []), -1);
    });
  });

  group('раскладка: ничего не обрезается без «…», шрифт уменьшается', () {
    // ширина как у моноширинного шрифта: 0,6 от размера на знак
    double m(String t, double size) => t.length * size * 0.6;

    test('короткое — самым крупным шрифтом', () {
      final r = LcdLayout.fit(const LcdRow('Молоко', '95'), 122, m);
      expect(r.size, LcdLayout.maxSize);
      expect(r.truncated, isFalse);
    });

    test('длиннее — шрифт уменьшается, текст цел', () {
      final r = LcdLayout.fit(const LcdRow('Молоко 3,2% 1 л', '95'), 122, m);
      expect(r.size, lessThan(LcdLayout.maxSize));
      expect(r.left, 'Молоко 3,2% 1 л');
      expect(r.truncated, isFalse);
    });

    test('очень длинное название — «…», сумма справа цела', () {
      final r = LcdLayout.fit(LcdRow(LcdContent.clean('Вода минеральная газированная Ала-Арча 1,5 литра'), '1 250,5'), 122, m);
      expect(r.truncated, isTrue);
      expect(r.left.endsWith('…'), isTrue);
      expect(r.right, '1 250,5');
      expect(m(r.left, r.size) + m(r.right, r.size) + LcdLayout.gap, lessThanOrEqualTo(122));
      expect(r.size, LcdLayout.minSize);
    });

    test('огромная сумма одна — не режется, пока помещается; не помещается — «…»', () {
      final ok = LcdLayout.fit(const LcdRow('Итого:', '12 345 678,9'), 122, m);
      expect(ok.right, '12 345 678,9');
      final big = LcdLayout.fit(LcdRow('Итого:', '9' * 40), 122, m);
      expect(big.left, isEmpty);
      expect(big.right.endsWith('…'), isTrue);
      expect(m(big.right, big.size), lessThanOrEqualTo(122));
    });
  });

  group('картинка 128×40', () {
    testWidgets('рисуется, чёрные точки есть, краёв стекла не касается — для каждого состояния и языка', (t) async {
      await t.runAsync(() async {
        for (final lang in ['ru', 'ky', 'uz', 'en', 'tr']) {
          final lb = LcdLabels.of(lang);
          final frames = <LcdFrame>[
            LcdContent.welcome(lb, 'Үй-бүлө «Ңөө» дүкөнү'),
            LcdContent.item(lb, name: 'Өтө узун аты бар товар: кант-шекер ак 50 кг', qty: 12.5, unit: 'кг', weighed: true, lineTotal: 1234567.89, total: 98765432.1),
            LcdContent.item(lb, name: 'Молоко', qty: 1, unit: 'шт', weighed: false, lineTotal: 95, total: 95),
            LcdContent.toPay(lb, 99999999.99),
            LcdContent.paid(lb, total: 1250, change: 8765.4),
            LcdContent.paid(lb, total: 1250, change: 0),
            LcdContent.emptyCheck(lb, 'Нур'),
            LcdContent.test(lb),
          ];
          for (final f in frames) {
            final bmp = await LcdRenderer.render(f);
            expect(bmp.width, 128);
            expect(bmp.height, 40);
            expect(bmp.blackCount, greaterThan(20), reason: '$lang $f');
            expect(bmp.touchesEdge(), isFalse, reason: '$lang $f: текст упёрся в край');
            final png = bmp.toPng();
            expect(png.sublist(0, 4), [0x89, 0x50, 0x4E, 0x47], reason: 'PNG');
          }
        }
      });
    });

    testWidgets('длинное название не вылезает за экран, а большая сумма видна целиком (после раскладки)', (t) async {
      final f = LcdContent.item(LcdLabels.of('ru'), name: 'Вода минеральная газированная Ала-Арча 1,5 литра в упаковке', qty: 1, unit: 'шт', weighed: false, lineTotal: 1250000.5, total: 98765432.1);
      final (top, bottom) = LcdRenderer.layoutOf(f);
      expect(LcdRenderer.measure(top.left, top.size) + LcdRenderer.measure(top.right, top.size) + LcdLayout.gap, lessThanOrEqualTo(128 - 2 * LcdRenderer.baseMargin));
      expect(top.right, '1 250 000,5'); // сумма не режется
      expect(bottom.right, '98 765 432,1');
      expect(bottom.truncated, isFalse);
      await t.runAsync(() async {
        final bmp = await LcdRenderer.render(f);
        expect(bmp.touchesEdge(), isFalse);
      });
    });

    testWidgets('верхний и нижний ряд рисуются в своих половинах', (t) async {
      await t.runAsync(() async {
        final bmp = await LcdRenderer.render(LcdContent.test(LcdLabels.of('ru')));
        var topBlack = 0, bottomBlack = 0;
        for (var y = 0; y < 40; y++) {
          for (var x = 0; x < 128; x++) {
            if (bmp.isBlack(x, y)) y < 20 ? topBlack++ : bottomBlack++;
          }
        }
        expect(topBlack, greaterThan(10));
        expect(bottomBlack, greaterThan(10));
      });
    });
  });
}
