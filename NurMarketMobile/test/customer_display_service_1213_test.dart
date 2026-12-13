// 2026-12-13 (владелец: «в мобилке 2 экран не работает»): служба табло покупателя Sunmi — состояния по чеку и оплате, ограничение частоты
// с доставкой последнего кадра, сбой не мешает продаже, не Sunmi — ничего не делает, настройка «включено».
import 'dart:typed_data';

import 'package:flutter_test/flutter_test.dart';
import 'package:nurmarket/core/hw/customer_display_content.dart';
import 'package:nurmarket/core/hw/customer_display_service.dart';
import 'package:nurmarket/features/sale/cart.dart';

class _FakePort implements LcdPort {
  final events = <String>[]; // init / clear / show:<текст кадра>
  final shown = <LcdFrame>[];
  bool fail = false;
  bool hang = false;
  Object error = StateError('служба не отвечает');
  LcdFrame? _next;

  @override
  Future<void> init() async {
    if (hang) await Future<void>.delayed(const Duration(minutes: 5));
    if (fail) throw error;
    events.add('init');
  }

  @override
  Future<void> show(Uint8List png) async {
    if (fail) throw error;
    shown.add(_next!);
    events.add('show');
  }

  @override
  Future<void> clear() async {
    if (fail) throw error;
    events.add('clear');
  }

  int get shows => events.where((e) => e == 'show').length;
}

CartLine _line(String id, String name, double price, {double qty = 1}) => CartLine(productId: id, name: name, price: price, qty: qty);

({CustomerDisplayService s, _FakePort port, Map<String, String> store}) _make({bool sunmi = true, Map<String, String>? store}) {
  final port = _FakePort();
  final saved = store ?? <String, String>{};
  late CustomerDisplayService service;
  service = CustomerDisplayService(
    port: port,
    isSunmi: () async => sunmi,
    // картинку не рисуем (она проверена отдельно): передаём кадр «в обход» PNG — фейковый порт запоминает последний отрисованный кадр
    render: (f) async {
      port._next = f;
      return Uint8List.fromList([1, 2, 3]);
    },
    loadSetting: () async => saved[CustomerDisplayService.settingKey],
    saveSetting: (v) async => saved[CustomerDisplayService.settingKey] = v,
  );
  return (s: service, port: port, store: saved);
}

/// Конец теста: служба закрыта, оставшиеся таймеры (пауза между кадрами, зависший порт) отработаны — иначе тест ругается на «висящие» таймеры.
Future<void> _end(WidgetTester t, CustomerDisplayService s) async {
  s.dispose();
  await t.pump(const Duration(minutes: 6));
}

void main() {
  const gap = Duration(milliseconds: 250);

  group('не Sunmi', () {
    testWidgets('ничего не делает: ни экрана, ни вызовов; «Тест» — false', (t) async {
      final m = _make(sunmi: false);
      await m.s.start();
      m.s.setContext(store: 'Нур');
      m.s.cartChanged(Cart(lines: [_line('a', 'Молоко', 95)]));
      m.s.payOpened(Object(), 95);
      m.s.paid(total: 95, change: 5);
      await t.pump(const Duration(seconds: 2));
      expect(m.s.supported, isFalse);
      expect(m.port.events, isEmpty);
      expect(await m.s.test(), isFalse);
      await m.s.setEnabled(true);
      expect(m.port.events, isEmpty);
      await _end(t, m.s);
    });
  });

  group('на Sunmi', () {
    testWidgets('при старте — приветствие с названием магазина; настройка по умолчанию включена', (t) async {
      final m = _make();
      m.s.setContext(store: 'Нур Маркет', lang: 'ru');
      await m.s.start();
      await t.pump(gap);
      expect(m.s.supported, isTrue);
      expect(m.s.enabled, isTrue);
      expect(m.port.events.take(2), ['init', 'show']);
      expect(m.port.shown.single.top.left, 'Нур Маркет');
      expect(m.port.shown.single.bottom.left, 'Добро пожаловать');
      expect(m.s.status, LcdStatus.ok);
      await t.pump(gap);
      await _end(t, m.s);
    });

    testWidgets('товар в чеке: последний товар и «Итого» — сумма чека со скидкой, как у кассира', (t) async {
      final m = _make();
      await m.s.start();
      await t.pump(gap);
      // чек на 200 со скидкой 10 % на чек: итог кассира — 180
      final cart = Cart(lines: [_line('a', 'Хлеб', 50), _line('b', 'Молоко 1 л', 75, qty: 2)], orderDiscountPercent: 10);
      expect(cart.total, 180);
      m.s.cartChanged(cart);
      await t.pump(gap);
      final f = m.port.shown.last;
      expect(f.top.left, '2× Молоко 1 л');
      expect(f.top.right, '150');
      expect(f.bottom.left, 'Итого:');
      expect(f.bottom.right, '180');
      await _end(t, m.s);
    });

    testWidgets('оплата: «К оплате» на сумму экрана оплаты; закрыли — вернулись к чеку; чужой экран не закрывает', (t) async {
      final m = _make();
      await m.s.start();
      await t.pump(gap);
      m.s.cartChanged(Cart(lines: [_line('a', 'Хлеб', 50)]));
      await t.pump(gap);
      final pay = Object();
      m.s.payOpened(pay, 45.5); // экран оплаты: со скидкой баллами
      await t.pump(gap);
      expect(m.port.shown.last.top.left, 'К оплате');
      expect(m.port.shown.last.bottom.left, '45,5 сом');
      m.s.payClosed(Object()); // не тот экран
      await t.pump(gap);
      expect(m.port.shown.last.top.left, 'К оплате');
      m.s.payClosed(pay);
      await t.pump(gap);
      expect(m.port.shown.last.top.left, 'Хлеб');
      await _end(t, m.s);
    });

    testWidgets('оплачено: «Сдача / Спасибо!», через паузу — приветствие; чек очистился во время оплаты — «Чек пуст» не мигает', (t) async {
      final m = _make();
      await m.s.start();
      m.s.setContext(store: 'Нур');
      await t.pump(gap);
      m.s.cartChanged(Cart(lines: [_line('a', 'Хлеб', 50)]));
      final pay = Object();
      m.s.payOpened(pay, 50);
      await t.pump(gap);
      m.s.cartChanged(const Cart()); // оплата сама очищает чек
      await t.pump(gap);
      expect(m.port.shown.last.top.left, 'К оплате'); // «Чек пуст» не показывали
      m.s.paid(total: 50, change: 50);
      await t.pump(gap);
      expect(m.port.shown.last.top.left, 'Сдача:');
      expect(m.port.shown.last.top.right, '50');
      expect(m.port.shown.last.bottom.left, 'Спасибо!');
      m.s.payClosed(pay); // экран оплаты закрылся после «Оплачено» — состояние не сбивает
      await t.pump(gap);
      expect(m.port.shown.last.top.left, 'Сдача:');
      await t.pump(const Duration(seconds: 5));
      expect(m.port.shown.last.top.left, 'Нур');
      expect(m.port.shown.last.bottom.left, 'Добро пожаловать');
      expect(m.port.shown.any((f) => f.top.left == 'Чек пуст'), isFalse);
      await _end(t, m.s);
    });

    testWidgets('новый чек во время «Спасибо!» — сразу товары', (t) async {
      final m = _make();
      await m.s.start();
      await t.pump(gap);
      m.s.paid(total: 50, change: 0);
      await t.pump(gap);
      expect(m.port.shown.last.top.left, 'Спасибо!');
      m.s.cartChanged(Cart(lines: [_line('z', 'Чай', 30)]));
      await t.pump(gap);
      expect(m.port.shown.last.top.left, 'Чай');
      await t.pump(const Duration(seconds: 6));
      expect(m.port.shown.last.top.left, 'Чай'); // таймер «Спасибо!» не вернул приветствие поверх чека
      await _end(t, m.s);
    });

    testWidgets('чек очистили без оплаты — «Чек пуст», потом приветствие', (t) async {
      final m = _make();
      await m.s.start();
      m.s.setContext(store: 'Нур');
      await t.pump(gap);
      m.s.cartChanged(Cart(lines: [_line('a', 'Хлеб', 50)]));
      await t.pump(gap);
      m.s.cartChanged(const Cart());
      await t.pump(gap);
      expect(m.port.shown.last.top.left, 'Чек пуст');
      await t.pump(const Duration(seconds: 4));
      expect(m.port.shown.last.top.left, 'Нур');
      await _end(t, m.s);
    });

    testWidgets('язык берётся из контекста; смена языка перерисовывает', (t) async {
      final m = _make();
      await m.s.start();
      m.s.setContext(store: 'Нур', lang: 'ky');
      await t.pump(gap);
      expect(m.port.shown.last.bottom.left, 'Кош келиңиз');
      m.s.setContext(lang: 'en');
      await t.pump(gap);
      expect(m.port.shown.last.bottom.left, 'Welcome');
      await _end(t, m.s);
    });

    testWidgets('свернули приложение — приветствие (без чека покупателя); вернулись — чек', (t) async {
      final m = _make();
      await m.s.start();
      m.s.setContext(store: 'Нур');
      m.s.cartChanged(Cart(lines: [_line('a', 'Хлеб', 50)]));
      await t.pump(gap);
      expect(m.port.shown.last.top.left, 'Хлеб');
      m.s.appHidden();
      await t.pump(gap);
      expect(m.port.shown.last.top.left, 'Нур');
      m.s.appResumed();
      await t.pump(gap);
      expect(m.port.shown.last.top.left, 'Хлеб');
      await _end(t, m.s);
    });

    testWidgets('вышли из аккаунта — экран очищается; вошли — снова приветствие', (t) async {
      final m = _make();
      await m.s.start();
      await t.pump(gap);
      m.s.setContext(signedIn: false);
      await t.pump(gap);
      expect(m.port.events.last, 'clear');
      m.s.setContext(signedIn: true, store: 'Нур');
      await t.pump(gap);
      expect(m.port.shown.last.top.left, 'Нур');
      await _end(t, m.s);
    });

    testWidgets('выключили — экран очищается и настройка сохраняется; при следующем запуске остаётся выключенным', (t) async {
      final m = _make();
      await m.s.start();
      await t.pump(gap);
      await m.s.setEnabled(false);
      await t.pump(gap);
      expect(m.port.events.last, 'clear');
      expect(m.store[CustomerDisplayService.settingKey], '0');
      final shows = m.port.shows;
      m.s.cartChanged(Cart(lines: [_line('a', 'Хлеб', 50)]));
      await t.pump(gap);
      expect(m.port.shows, shows); // выключено — ничего не рисуем
      await _end(t, m.s);

      final again = _make(store: m.store);
      await again.s.start();
      await t.pump(gap);
      expect(again.s.enabled, isFalse);
      expect(again.port.events, isEmpty);
      await again.s.setEnabled(true);
      await t.pump(gap);
      expect(again.port.shows, 1);
      expect(again.store[CustomerDisplayService.settingKey], '1');
      await _end(t, again.s);
    });

    testWidgets('«Тест»: два ряда «Тест экрана / Итого», через паузу — обычное содержимое; работает и при выключенном табло', (t) async {
      final m = _make();
      await m.s.start();
      m.s.setContext(store: 'Нур');
      await t.pump(gap);
      await m.s.setEnabled(false);
      await t.pump(gap);
      final result = m.s.test();
      await t.pump(gap);
      expect(await result, isTrue);
      expect(m.port.shown.last.top.left, 'Тест экрана');
      expect(m.port.shown.last.bottom.right, '1 234,5');
      await t.pump(const Duration(seconds: 5));
      expect(m.port.events.last, 'clear'); // выключено — после теста экран снова пуст
      await _end(t, m.s);
    });
  });

  group('частота и последний кадр', () {
    testWidgets('сто изменений подряд: кадров немного, последний — точно доставлен', (t) async {
      final m = _make();
      await m.s.start();
      await t.pump(gap);
      final base = m.port.shows;
      final lines = <CartLine>[];
      for (var i = 0; i < 100; i++) {
        lines.add(_line('p$i', 'Товар $i', 10.0 + i));
        m.s.cartChanged(Cart(lines: List.of(lines)));
        await t.pump(const Duration(milliseconds: 5)); // 100 изменений за ~0,5 с
      }
      await t.pump(gap * 2);
      final sent = m.port.shows - base;
      expect(sent, lessThanOrEqualTo(4), reason: 'не чаще ~5 кадров/с: за полсекунды — единицы'); // 0,5 с → не больше 3–4
      expect(m.port.shown.last.top.left, 'Товар 99');
      await _end(t, m.s);
    });

    testWidgets('за одну секунду постоянных изменений — не больше 6 кадров', (t) async {
      final m = _make();
      await m.s.start();
      await t.pump(gap);
      final base = m.port.shows;
      var i = 0;
      for (var ms = 0; ms < 1000; ms += 10) {
        m.s.cartChanged(Cart(lines: [_line('p${i++}', 'Товар $i', 10)]));
        await t.pump(const Duration(milliseconds: 10));
      }
      final sent = m.port.shows - base;
      expect(sent, lessThanOrEqualTo(6));
      expect(sent, greaterThan(2));
      await t.pump(gap * 2);
      expect(m.port.shown.last.top.left, 'Товар $i');
      await _end(t, m.s);
    });

    testWidgets('одинаковый кадр повторно не отправляется', (t) async {
      final m = _make();
      await m.s.start();
      await t.pump(gap);
      final shows = m.port.shows;
      m.s.setContext(store: ''); // ничего не изменилось
      m.s.appResumed();
      m.s.payClosed(Object());
      await t.pump(gap);
      expect(m.port.shows, shows);
      await _end(t, m.s);
    });
  });

  group('сбой табло не мешает продаже', () {
    testWidgets('порт бросает исключение: наружу ничего не вылетает, статус «не отвечает», потом само восстанавливается', (t) async {
      final m = _make();
      m.port.fail = true;
      await m.s.start(); // не бросает
      m.s.cartChanged(Cart(lines: [_line('a', 'Хлеб', 50)]));
      m.s.payOpened(Object(), 50);
      m.s.paid(total: 50, change: 0);
      await t.pump(gap);
      expect(m.s.status, LcdStatus.failed);
      expect(m.s.lastError, contains('служба не отвечает'));
      m.port.fail = false;
      await t.pump(const Duration(seconds: 6)); // повтор через 5 с
      expect(m.s.status, LcdStatus.ok);
      expect(m.port.shows, greaterThan(0));
      await _end(t, m.s);
    });

    testWidgets('служба зависла — через таймаут сдаёмся, остальное работает', (t) async {
      final m = _make();
      m.port.hang = true;
      await m.s.start();
      await t.pump(const Duration(seconds: 7));
      expect(m.s.status, LcdStatus.failed);
      m.port.hang = false;
      m.s.cartChanged(Cart(lines: [_line('a', 'Хлеб', 50)]));
      await t.pump(const Duration(seconds: 7));
      expect(m.s.status, LcdStatus.ok);
      expect(m.port.shown.last.top.left, 'Хлеб');
      await _end(t, m.s);
    });

    testWidgets('сбой отрисовки картинки — тоже тихо', (t) async {
      final port = _FakePort();
      final s = CustomerDisplayService(port: port, isSunmi: () async => true, render: (f) async => throw StateError('нет шрифта'));
      await s.start();
      s.cartChanged(Cart(lines: [_line('a', 'Хлеб', 50)]));
      await t.pump(gap);
      expect(s.status, LcdStatus.failed);
      await _end(t, s);
    });

    testWidgets('«Тест» при сбое — false', (t) async {
      final m = _make();
      await m.s.start();
      await t.pump(gap);
      m.port.fail = true;
      final r = m.s.test();
      await t.pump(gap);
      expect(await r, isFalse);
      await _end(t, m.s);
    });

    testWidgets('не удалось узнать производителя — как не Sunmi, без исключения', (t) async {
      final s = CustomerDisplayService(port: _FakePort(), isSunmi: () async => throw StateError('канал'));
      await s.start();
      expect(s.supported, isFalse);
      await _end(t, s);
    });
  });
}
