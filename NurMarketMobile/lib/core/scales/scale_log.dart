import 'dart:collection';

import 'package:flutter/foundation.dart' show debugPrint;

/// 2026-12-13 (режим кассы для терминалов, пакет Г): журнал обмена с весами — в памяти (последние 300 строк), как rongta-udp-exchange.log и
/// tm30f-exchange.log на ПК. Если на настоящих весах что-то пойдёт не так, по нему видно, что отправили и что ответили весы.
/// Секретов в обмене нет (пароля у этих марок нет); на диск не пишется, при перезапуске приложения пропадает.
class ScaleExchangeLog {
  ScaleExchangeLog._();

  static const _max = 300;
  static final Queue<String> _lines = Queue<String>();

  static List<String> get lines => List.unmodifiable(_lines);

  static String text() => _lines.join('\n');

  static void clear() => _lines.clear();

  /// «12:03:44.120 192.168.1.87:5001 TX …»
  static void add(String host, int port, String direction, String text) {
    final t = DateTime.now();
    String two(int v) => v.toString().padLeft(2, '0');
    final stamp = '${two(t.hour)}:${two(t.minute)}:${two(t.second)}.${t.millisecond.toString().padLeft(3, '0')}';
    final line = '$stamp $host:$port $direction $text';
    _lines.addLast(line);
    while (_lines.length > _max) {
      _lines.removeFirst();
    }
    debugPrint('scales: $line');
  }
}

/// Остановка отправки кнопкой «Остановить»: сервисы проверяют флаг между строками и пакетами.
class ScaleCancel {
  bool _cancelled = false;
  bool get isCancelled => _cancelled;
  void cancel() => _cancelled = true;
}
