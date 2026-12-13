import 'package:flutter/services.dart';

/// 2026-12-13 (режим кассы, пакет А, ТЗ 4.2): клавиши подключённой клавиатуры — те же назначения, что у главного окна кассы ПК
/// (`PosHotkeyService.Definitions`, значения по умолчанию): Enter — оплата, Ctrl+Enter — оплата из любого поля, Num + / Num − — добавить / убавить
/// последнюю строку, Ctrl+F1 — очистить чек, Ctrl+D — скидка на чек, Ctrl+F — поиск, Esc — закрыть. Свои клавиши не придуманы.
/// F1–F4 в окне оплаты (наличные, безнал, смешанная, в долг) обрабатывает экран оплаты, а не эта продажа.
enum TerminalAction { pay, plusOne, minusOne, clearCart, discount, focusSearch, escape }

/// Результат нажатия: либо код со сканера-клавиатуры (≥ 4 знаков и Enter или Tab), либо действие кассы.
class TerminalKeyOutcome {
  final String? scan;
  final TerminalAction? action;
  const TerminalKeyOutcome.scan(String code) : scan = code, action = null;
  const TerminalKeyOutcome.act(TerminalAction a) : scan = null, action = a;
}

/// Разбор нажатий без привязки к виджетам (проверяется тестами). Сканер «печатает» код быстрее 80 мс между знаками и жмёт Enter;
/// одиночный Enter без такой «очереди» — оплата (как в кассе ПК: «не срабатывает, пока сканер дописывает штрихкод»).
class TerminalKeyDecoder {
  static const gap = Duration(milliseconds: 80);

  /// После последнего напечатанного знака Enter ещё это время считается частью скана, а не оплатой.
  static const payQuiet = Duration(milliseconds: 300);

  static final _codeChar = RegExp(r'[0-9A-Za-zА-Яа-я\-]');

  final StringBuffer _buf = StringBuffer();
  DateTime _lastKey = DateTime.fromMillisecondsSinceEpoch(0);
  DateTime _lastChar = DateTime.fromMillisecondsSinceEpoch(0);

  /// Подряд пришло ≥ 4 знаков быстрее 80 мс — рядом аппаратный сканер (после этого поле поиска не отбирает фокус).
  bool hardwareScannerSeen = false;
  int _burst = 0;
  DateTime _burstAt = DateTime.fromMillisecondsSinceEpoch(0);

  void reset() => _buf.clear();

  TerminalKeyOutcome? feed({required LogicalKeyboardKey key, String? character, bool ctrl = false, bool alt = false, bool inTextField = false, required DateTime now}) {
    final ch = character;
    if (ch != null && ch.length == 1 && !ctrl && !alt) {
      _burst = now.difference(_burstAt) < gap ? _burst + 1 : 1;
      _burstAt = now;
      if (_burst >= 4) hardwareScannerSeen = true;
    }
    final isEnter = key == LogicalKeyboardKey.enter || key == LogicalKeyboardKey.numpadEnter;
    if (ctrl && !alt) {
      if (isEnter) return const TerminalKeyOutcome.act(TerminalAction.pay);
      if (key == LogicalKeyboardKey.f1) return const TerminalKeyOutcome.act(TerminalAction.clearCart);
      if (key == LogicalKeyboardKey.keyD) return const TerminalKeyOutcome.act(TerminalAction.discount);
      if (key == LogicalKeyboardKey.keyF) return const TerminalKeyOutcome.act(TerminalAction.focusSearch);
      return null;
    }
    if (key == LogicalKeyboardKey.escape) return const TerminalKeyOutcome.act(TerminalAction.escape);
    // в поле ввода печатает человек (или сканер в поле): там свой Enter, остальные клавиши кассы не срабатывают
    if (inTextField) return null;
    if (now.difference(_lastKey) > gap) _buf.clear();
    _lastKey = now;
    // 2026-12-13: часть USB-сканеров после кода шлёт Tab вместо Enter. Tab завершает код, только если перед ним ≥ 4 знаков набрано «очередью»
    // сканера (знаки быстрее 80 мс — иначе буфер уже пуст); иначе Tab работает как обычно (переход по полям), его не трогаем.
    if (key == LogicalKeyboardKey.tab) {
      final code = _buf.toString();
      _buf.clear();
      if (code.length >= 4) return TerminalKeyOutcome.scan(code);
      return null;
    }
    if (isEnter) {
      final code = _buf.toString();
      _buf.clear();
      if (code.length >= 4) return TerminalKeyOutcome.scan(code);
      if (now.difference(_lastChar) < payQuiet) return null; // сканер ещё дописывает код
      return const TerminalKeyOutcome.act(TerminalAction.pay);
    }
    if (key == LogicalKeyboardKey.numpadAdd) return const TerminalKeyOutcome.act(TerminalAction.plusOne);
    if (key == LogicalKeyboardKey.numpadSubtract) return const TerminalKeyOutcome.act(TerminalAction.minusOne);
    if (ch != null && ch.length == 1 && _codeChar.hasMatch(ch)) {
      _buf.write(ch);
      _lastChar = now;
    }
    return null;
  }
}
