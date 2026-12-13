// 2026-12-13: USB-сканер, который после кода шлёт Tab вместо Enter, тоже добавляет товар (TerminalKeyDecoder). Tab завершает код, только если перед ним
// ≥ 4 знаков набрано «очередью» сканера (быстрее 80 мс); иначе Tab работает как обычно (его никто не трогает).
import 'package:flutter/services.dart' show LogicalKeyboardKey;
import 'package:flutter_test/flutter_test.dart';
import 'package:nurmarket/features/terminal/terminal_hotkeys.dart';

void main() {
  final t0 = DateTime(2026, 12, 13, 10);
  DateTime at(int ms) => t0.add(Duration(milliseconds: ms));

  /// Набрать [code] со скоростью сканера (по 10 мс на знак), вернуть время последнего знака.
  int burst(TerminalKeyDecoder d, String code, {int start = 1000, int step = 10}) {
    var ms = start;
    for (final ch in code.split('')) {
      expect(d.feed(key: LogicalKeyboardKey.digit1, character: ch, now: at(ms)), isNull);
      ms += step;
    }
    return ms;
  }

  test('код, потом Tab — скан (как с Enter)', () {
    final d = TerminalKeyDecoder();
    final ms = burst(d, '4870001112233');
    final r = d.feed(key: LogicalKeyboardKey.tab, now: at(ms + 10));
    expect(r?.scan, '4870001112233');
    expect(r?.action, isNull);
  });

  test('после Tab буфер пуст: следующий Enter — оплата, а не повтор скана', () {
    final d = TerminalKeyDecoder();
    final ms = burst(d, '4870001112233');
    expect(d.feed(key: LogicalKeyboardKey.tab, now: at(ms + 10))?.scan, isNotNull);
    expect(d.feed(key: LogicalKeyboardKey.enter, now: at(ms + 900))?.action, TerminalAction.pay);
  });

  test('меньше 4 знаков перед Tab — Tab работает как обычно (null: событие не перехватывается)', () {
    final d = TerminalKeyDecoder();
    final ms = burst(d, '123');
    expect(d.feed(key: LogicalKeyboardKey.tab, now: at(ms + 10)), isNull);
    // и «короткий» код не остался в буфере: следующий Enter — оплата
    expect(d.feed(key: LogicalKeyboardKey.enter, now: at(ms + 900))?.action, TerminalAction.pay);
  });

  test('одиночный Tab без набора — как обычно', () {
    final d = TerminalKeyDecoder();
    expect(d.feed(key: LogicalKeyboardKey.tab, now: at(1000)), isNull);
  });

  test('знаки набраны медленно (человек, > 80 мс между знаками), потом Tab — не скан', () {
    final d = TerminalKeyDecoder();
    final ms = burst(d, '48700', step: 200);
    expect(d.feed(key: LogicalKeyboardKey.tab, now: at(ms + 10)), isNull);
  });

  test('Tab через паузу после очереди знаков (> 80 мс) — не скан: код не «дописывается» сканером', () {
    final d = TerminalKeyDecoder();
    final ms = burst(d, '4870001112233');
    expect(d.feed(key: LogicalKeyboardKey.tab, now: at(ms + 500)), isNull);
  });

  test('в поле ввода (поиск) Tab не перехватывается', () {
    final d = TerminalKeyDecoder();
    var ms = 1000;
    for (final ch in '4870001112233'.split('')) {
      d.feed(key: LogicalKeyboardKey.digit1, character: ch, inTextField: true, now: at(ms));
      ms += 10;
    }
    expect(d.feed(key: LogicalKeyboardKey.tab, inTextField: true, now: at(ms + 10)), isNull);
  });

  test('Enter по-прежнему работает: код + Enter — скан', () {
    final d = TerminalKeyDecoder();
    final ms = burst(d, '4870001112233');
    expect(d.feed(key: LogicalKeyboardKey.enter, now: at(ms + 10))?.scan, '4870001112233');
  });
}
