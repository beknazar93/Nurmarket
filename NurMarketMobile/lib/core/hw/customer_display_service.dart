import 'dart:async';

import 'package:flutter/foundation.dart';
import 'package:sunmi_printer_plus/sunmi_printer_plus.dart';

import '../../features/sale/cart.dart';
import '../print/sunmi_builtin.dart';
import 'customer_display_content.dart';
import 'customer_display_render.dart';

/// 2026-12-13 (владелец: «в мобилке 2 экран не работает, добавь и это»): табло покупателя Sunmi T2 Mini. Проверено на аппарате: Android
/// видит один дисплей, поэтому второй экран — маленький LCD 128×40, которым управляет служба принтера Sunmi (не Presentation).
/// Образец логики — касса ПК (SunmiLcdService): состояния приветствие / последний товар + «Итого» / «К оплате» / «Сдача, спасибо» / пустой чек,
/// показ в фоне не чаще ~5 кадров в секунду (частые изменения склеиваются, последний кадр не теряется), сбой табло продаже не мешает.
///
/// Нативная часть плагина sunmi_printer_plus часть ошибок глотает и отвечает «ok», а до подключения службы бросает исключение —
/// поэтому «кадр ушёл» значит «служба приняла», а не «пиксели на стекле»; проверка глазами — кнопка «Тест» в «Профиле».

/// Что умеет маленький экран (в тестах подменяется).
abstract class LcdPort {
  /// Разбудить и подготовить экран (INIT, WAKE).
  Future<void> init();

  /// Показать картинку 128×40 (PNG).
  Future<void> show(Uint8List png);

  /// Очистить экран.
  Future<void> clear();
}

/// Порт на плагине sunmi_printer_plus (SunmiLcd). Любой сбой — исключение (его ловит служба табло).
class SunmiLcdPort implements LcdPort {
  const SunmiLcdPort();

  static void _check(Object? reply) {
    if (reply == null || reply == true) return;
    final s = '$reply'.trim().toLowerCase();
    if (s.isEmpty || s == 'ok') return;
    throw StateError('Sunmi LCD: $reply');
  }

  @override
  Future<void> init() async {
    _check(await SunmiLcd.configLCD(status: SunmiLCDStatus.INIT));
    _check(await SunmiLcd.configLCD(status: SunmiLCDStatus.WAKE));
  }

  @override
  Future<void> show(Uint8List png) async => _check(await SunmiLcd.sendImageLCD(image: png));

  @override
  Future<void> clear() async => _check(await SunmiLcd.configLCD(status: SunmiLCDStatus.CLEAR));
}

/// Ответ службы на последний показ.
enum LcdStatus { unknown, ok, failed }

class CustomerDisplayService extends ChangeNotifier {
  CustomerDisplayService({
    required this.port,
    Future<bool> Function()? isSunmi,
    Future<Uint8List> Function(LcdFrame frame)? render,
    this.loadSetting,
    this.saveSetting,
    this.minGap = const Duration(milliseconds: 200),
    this.paidHold = const Duration(seconds: 4),
    this.emptyHold = const Duration(seconds: 3),
    this.testHold = const Duration(seconds: 4),
    this.callTimeout = const Duration(seconds: 6),
    this.retryAfter = const Duration(seconds: 5),
  }) : _isSunmi = isSunmi ?? SunmiBuiltIn.isSunmi,
       _render = render ?? LcdRenderer.renderPng;

  final LcdPort port;
  final Future<bool> Function() _isSunmi;
  final Future<Uint8List> Function(LcdFrame frame) _render;
  /// Хранилище настройки «включено» ('1' / '0'); null — не хранится (тесты).
  final Future<String?> Function()? loadSetting;
  final Future<void> Function(String value)? saveSetting;

  /// Не чаще одного кадра за это время (~5 в секунду).
  final Duration minGap;

  /// Сколько держать «Сдача / Спасибо!» (или «Спасибо! / Оплачено»), потом — чек или приветствие.
  final Duration paidHold;

  /// Сколько держать «Чек пуст» после очистки чека без оплаты.
  final Duration emptyHold;

  /// Сколько держится кадр «Тест».
  final Duration testHold;

  /// Сколько ждать ответ службы принтера на одну команду.
  final Duration callTimeout;

  /// Через сколько повторить показ, если служба не ответила (до трёх попыток подряд).
  final Duration retryAfter;

  static const settingKey = 'customerDisplay.enabled';

  bool? _supported;
  bool _enabled = false;
  bool _signedIn = true;
  bool _hidden = false;
  bool _disposed = false;
  String _store = '';
  String _lang = 'ru';

  Cart _cart = const Cart();
  List<String> _sigs = const [];
  int _lastIdx = -1;

  Object? _payOwner;
  double _payTotal = 0;
  ({double total, double change})? _paid;
  Timer? _paidTimer;
  bool _emptyShown = false;
  Timer? _emptyTimer;
  LcdFrame? _testFrame;
  Timer? _testTimer;
  Completer<bool>? _testDone;

  LcdFrame? _pending;
  LcdFrame? _lastShown;
  bool _busy = false;
  bool _needInit = true;
  bool _everShown = false;
  int _failures = 0;
  Timer? _retryTimer;
  LcdStatus _status = LcdStatus.unknown;
  String _lastError = '';

  /// null — ещё выясняем; false — не Sunmi (настройки нет, ничего не делаем); true — аппарат Sunmi.
  bool? get supported => _supported;
  bool get enabled => _enabled;
  LcdStatus get status => _status;
  String get lastError => _lastError;

  /// Узнать, Sunmi ли это, и прочитать настройку «включено» (на Sunmi по умолчанию — да). Не бросает исключений.
  Future<void> start() async {
    var sunmi = false;
    try {
      sunmi = await _isSunmi();
    } catch (_) {}
    if (_disposed) return;
    _supported = sunmi;
    if (sunmi) {
      var on = true;
      try {
        final v = await loadSetting?.call();
        if (v == '0') on = false;
      } catch (_) {}
      _enabled = on;
    }
    _changed();
    _recompute();
  }

  // ------------------------------------------------------------------ вход: то, что видит кассир

  /// Название магазина, язык (код: ru, ky, uz, en, tr) и «вошли ли в аккаунт». Не вошли — экран очищается.
  void setContext({String? store, String? lang, bool? signedIn}) {
    var ch = false;
    if (store != null && store != _store) {
      _store = store;
      ch = true;
    }
    if (lang != null && lang != _lang) {
      _lang = lang;
      ch = true;
    }
    if (signedIn != null && signedIn != _signedIn) {
      _signedIn = signedIn;
      ch = true;
    }
    if (ch) _recompute();
  }

  /// Чек изменился. [cart] — чек так, как его видит кассир (с купоном/скидкой): итог на табло берётся из него же, заново не считается.
  void cartChanged(Cart cart) {
    if (_supported == false) return; // не Sunmi: на обычном телефоне чек не разбираем
    final wasEmpty = _cart.isEmpty;
    _lastIdx = LcdContent.lastTouchedIndex(_sigs, cart.lines);
    _sigs = [for (final l in cart.lines) LcdContent.lineSignature(l)];
    _cart = cart;
    if (!cart.isEmpty) {
      // начался новый чек — «Спасибо!» и «Чек пуст» уступают место товарам
      _paid = null;
      _paidTimer?.cancel();
      _emptyShown = false;
      _emptyTimer?.cancel();
    } else if (!wasEmpty && _payOwner == null && _paid == null) {
      // кассир очистил чек без оплаты — коротко «Чек пуст», потом приветствие (при оплате чек очищается сам — там своё состояние)
      _emptyShown = true;
      _emptyTimer?.cancel();
      _emptyTimer = Timer(emptyHold, () {
        _emptyShown = false;
        _recompute();
      });
    }
    _recompute();
  }

  /// Открыт экран оплаты: табло показывает «К оплате» и сумму, которую видит кассир (со скидкой, купоном, баллами). [owner] — экран оплаты.
  void payOpened(Object owner, double total) {
    if (identical(_payOwner, owner) && _payTotal == total) return;
    _payOwner = owner;
    _payTotal = total;
    _recompute();
  }

  /// Экран оплаты закрыт (оплатили, отказались). Закрывает только тот экран, что открывал.
  void payClosed(Object owner) {
    if (!identical(_payOwner, owner)) return;
    _payOwner = null;
    _recompute();
  }

  /// Оплата проведена: «Сдача / Спасибо!» на [paidHold], потом приветствие (или новый чек, если его уже начали).
  void paid({required double total, required double change}) {
    _paid = (total: total, change: change);
    _emptyShown = false;
    _emptyTimer?.cancel();
    _paidTimer?.cancel();
    _paidTimer = Timer(paidHold, () {
      _paid = null;
      _recompute();
    });
    _recompute();
  }

  /// Приложение свернули — на табло приветствие (без чека покупателя), вернулись — снова текущее состояние.
  void appHidden() {
    if (_hidden) return;
    _hidden = true;
    _recompute();
  }

  void appResumed() {
    if (!_hidden) return;
    _hidden = false;
    _lastShown = null; // служба могла перезапуститься за время, пока приложение было свёрнуто
    _needInit = true;
    _recompute();
  }

  // ------------------------------------------------------------------ настройка

  /// Включить/выключить табло. Выключили — экран очищается.
  Future<void> setEnabled(bool on) async {
    if (_supported != true) return;
    _enabled = on;
    _changed();
    _recompute();
    try {
      await saveSetting?.call(on ? '1' : '0');
    } catch (_) {}
  }

  /// Кнопка «Тест»: две строки «Тест экрана / Итого: 1 234,5» на [testHold], потом обычное содержимое. true — служба приняла кадр.
  Future<bool> test() {
    if (_supported != true || !_signedIn) return Future.value(false);
    _testTimer?.cancel();
    _testFrame = LcdContent.test(LcdLabels.of(_lang));
    final done = _testDone = Completer<bool>();
    _testTimer = Timer(testHold, () {
      _testFrame = null;
      _recompute();
    });
    _lastShown = null; // тест показывается всегда, даже если на экране уже то же самое
    _recompute();
    return done.future;
  }

  // ------------------------------------------------------------------ что показать

  LcdFrame _frame() {
    final l = LcdLabels.of(_lang);
    if (_testFrame != null) return _testFrame!;
    if (_hidden) return LcdContent.welcome(l, _store);
    final p = _paid;
    if (p != null) return LcdContent.paid(l, total: p.total, change: p.change);
    if (_payOwner != null) return LcdContent.toPay(l, _payTotal);
    if (!_cart.isEmpty) {
      final i = _lastIdx >= 0 && _lastIdx < _cart.lines.length ? _lastIdx : _cart.lines.length - 1;
      final line = _cart.lines[i];
      return LcdContent.item(l, name: line.name, qty: line.qty, unit: line.unit, weighed: line.isWeight, lineTotal: line.total, total: _cart.total);
    }
    if (_emptyShown) return LcdContent.emptyCheck(l, _store);
    return LcdContent.welcome(l, _store);
  }

  /// Текущий кадр (для проверок и настроек); выключено или не вошли — пустой кадр (экран очищается).
  LcdFrame get currentFrame => !_signedIn || (!_enabled && _testFrame == null) ? LcdFrame.blank : _frame();

  void _recompute() {
    if (_disposed || _supported != true) return;
    try {
      _submit(currentFrame);
    } catch (_) {
      // табло ни при каких обстоятельствах не мешает продаже
    }
  }

  // ------------------------------------------------------------------ показ в фоне

  void _submit(LcdFrame frame) {
    if (frame == LcdFrame.blank && !_everShown && _pending == null) return; // нечего очищать
    if (!_busy && frame == _lastShown) return;
    _pending = frame;
    if (!_busy) unawaited(_drain());
  }

  Future<void> _drain() async {
    _busy = true;
    try {
      while (!_disposed) {
        final frame = _pending;
        if (frame == null) break;
        _pending = null;
        if (frame == _lastShown) continue;
        final ok = await _send(frame);
        _lastShown = ok ? frame : null;
        if (frame == _testFrame) {
          final c = _testDone;
          _testDone = null;
          if (c != null && !c.isCompleted) c.complete(ok);
        }
        _afterSend(ok);
        // склейка: за паузу накопится только последний кадр; после неё он уйдёт, ничего не теряется
        await Future<void>.delayed(minGap);
      }
    } catch (_) {
      // сюда не должно попасть (_send ловит всё), но продаже табло мешать не может
    } finally {
      _busy = false;
      if (_pending != null && !_disposed) unawaited(_drain()); // кадр пришёл в момент выхода из цикла
    }
  }

  Future<bool> _send(LcdFrame frame) async {
    try {
      if (frame == LcdFrame.blank) {
        await port.clear().timeout(callTimeout);
        _needInit = true;
      } else {
        if (_needInit) {
          await port.init().timeout(callTimeout);
          _needInit = false;
        }
        final png = await _render(frame);
        await port.show(png).timeout(callTimeout);
        _everShown = true;
      }
      _lastError = '';
      _setStatus(LcdStatus.ok);
      return true;
    } catch (e) {
      _lastError = '$e';
      _needInit = true;
      _setStatus(LcdStatus.failed);
      return false;
    }
  }

  void _afterSend(bool ok) {
    _retryTimer?.cancel();
    if (ok) {
      _failures = 0;
      return;
    }
    // служба не ответила: два повтора (через 5 с), дальше ждём следующего изменения чека
    if (++_failures >= 3) return;
    _retryTimer = Timer(retryAfter, () {
      if (_disposed) return;
      _lastShown = null;
      _recompute();
    });
  }

  void _setStatus(LcdStatus s) {
    if (_status == s) return;
    _status = s;
    _changed();
  }

  void _changed() {
    if (_disposed) return;
    notifyListeners();
  }

  @override
  void dispose() {
    _disposed = true;
    _paidTimer?.cancel();
    _emptyTimer?.cancel();
    _testTimer?.cancel();
    _retryTimer?.cancel();
    final c = _testDone;
    if (c != null && !c.isCompleted) c.complete(false);
    super.dispose();
  }
}
