import 'dart:async';
import 'dart:io' show Platform;

import 'package:flutter/services.dart';

import '../util/beep.dart';
import 'camera_scan_rules.dart';

/// 2026-12-13 (режим кассы для терминалов, пакет В): встроенный сканер Android-терминала (Sunmi и др.) присылает код рассылкой
/// (`com.sunmi.scanner.ACTION_DATA_CODE_RECEIVED` и ещё 12 действий, как в кассе ПК) — её принимает ScannerReceiver.kt и отдаёт
/// сюда по EventChannel. Часть терминалов вместо рассылки «печатает» код как клавиатура; если включено и то и другое, один и тот же
/// код пришёл бы дважды. Поэтому [codes] уже без дублей, а клавиатурный обработчик спрашивает [acceptKeyboard].
///
/// Стык с пакетом А: `HwScanner.start()` при входе в режим кассы, `HwScanner.stop()` при выходе; код — из [codes] в ту же функцию
/// добавления товара, что и `_submitScan` в sale_screen.dart. Клавиатурный путь (sale_screen `_onKey`) перед `_submitScan(code)`
/// зовёт `if (!HwScanner.acceptKeyboard(code)) return;`.
class HwScanner {
  HwScanner._();

  static const _channel = EventChannel('kg.nurcrm.nurmarket/scanner');

  /// Один и тот же код из двух источников (рассылка и клавиатура) за это время считается одним сканом.
  static const dedupeWindow = Duration(milliseconds: 300);

  static final _out = StreamController<String>.broadcast();
  static StreamSubscription<dynamic>? _sub;

  /// Источник времени (в тестах подменяется).
  static DateTime Function() now = DateTime.now;

  /// Только для тестов: притвориться Android.
  static bool? isAndroidOverride;

  /// 2026-12-13 («Скан sunmi не работает»): правила камеры-сканера окна SCAN (два кадра, повтор после паузы).
  static CameraScanRules camRules = CameraScanRules();

  static String? _lastKeyboard;
  static DateTime _lastKeyboardAt = DateTime.fromMillisecondsSinceEpoch(0);
  static String? _lastBroadcast;
  static DateTime _lastBroadcastAt = DateTime.fromMillisecondsSinceEpoch(0);

  /// Коды встроенного сканера (рассылка Android), уже без дубля клавиатуры. Пока не вызван [start], пусто.
  static Stream<String> get codes => _out.stream;

  /// Приёмник включён.
  static bool get running => _sub != null;

  /// Включить приём рассылок сканера (вход в режим кассы). Повторный вызов ничего не меняет. Не Android или нет приёмника — молча ничего.
  static void start() {
    if (_sub != null || !(isAndroidOverride ?? Platform.isAndroid)) return;
    _sub = _channel.receiveBroadcastStream().listen(
      (event) {
        final code = event is Map ? event['code']?.toString() : event?.toString();
        if (code == null) return;
        // 2026-12-13: чтение камерой (raw) — каждый кадр с кодом; настоящий скан решают правила, дальше путь тот же, что у рассылки
        if (event is Map && event['raw'] == true) {
          feedCamera(code, (event['format'] as num?)?.toInt() ?? 0);
          return;
        }
        feedBroadcast(code);
      },
      onError: (_) {
        // нет приёмника или сбой регистрации — остаётся сканер-клавиатура
      },
    );
  }

  /// Выключить приём (выход из режима кассы): приёмник Android снимается.
  static void stop() {
    _sub?.cancel();
    _sub = null;
  }

  /// Код из рассылки. Если тот же код только что пришёл с клавиатуры (<= 300 мс), он уже в чеке — второй раз не отдаём.
  static void feedBroadcast(String raw) {
    final code = raw.trim();
    if (code.isEmpty) return;
    final t = now();
    if (_lastKeyboard == code && t.difference(_lastKeyboardAt) <= dedupeWindow) {
      _lastKeyboard = null;
      return;
    }
    _lastBroadcast = code;
    _lastBroadcastAt = t;
    if (!_out.isClosed) _out.add(code);
  }

  /// Чтение кода камерой-сканером (SunmiCameraScanner.kt): после правил [camRules] код идёт в тот же поток, что рассылка. true — код отдан.
  static bool feedCamera(String raw, int format, {bool beep = true}) {
    final code = camRules.accept(raw, format, now());
    if (code == null) return false;
    feedBroadcast(code);
    if (beep) Beep.ok();
    return true;
  }

  /// Код с клавиатуры сканера. true — добавлять в чек; false — тот же код только что пришёл рассылкой и уже добавлен.
  static bool acceptKeyboard(String raw) {
    final code = raw.trim();
    final t = now();
    if (_lastBroadcast == code && t.difference(_lastBroadcastAt) <= dedupeWindow) {
      _lastBroadcast = null;
      return false;
    }
    _lastKeyboard = code;
    _lastKeyboardAt = t;
    return true;
  }

  /// Только для тестов: забыть запомненные коды и вернуть часы.
  static void resetForTests() {
    stop();
    now = DateTime.now;
    isAndroidOverride = null;
    camRules = CameraScanRules();
    _lastKeyboard = null;
    _lastBroadcast = null;
    _lastKeyboardAt = DateTime.fromMillisecondsSinceEpoch(0);
    _lastBroadcastAt = DateTime.fromMillisecondsSinceEpoch(0);
  }
}
