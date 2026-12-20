/// 2026-12-18 («ИИ-склад», ТЗ п. 3.1): защита от двойного счёта. Один товар в двух зонах — нормально (суммируется), а тот же скан в ТОЙ ЖЕ зоне
/// в течение [window] (3 с) — вероятный дубль: приложение спрашивает «Добавить ещё?». Чистая логика без экрана (проверяется тестами).
/// Кадры камеры в отдельные сканы превращает [ScanRepeat]; здесь — только вопрос «спрашивать ли».
class QsRepeatGate {
  final Duration window;
  final DateTime Function() _clock;
  String? _zone;
  String? _code;
  DateTime _at = DateTime.fromMillisecondsSinceEpoch(0);

  QsRepeatGate({this.window = const Duration(seconds: 3), DateTime Function()? clock}) : _clock = clock ?? DateTime.now;

  /// Тот же код в той же зоне меньше чем [window] назад.
  bool isRepeat(String zoneId, String code) => _zone == zoneId && _code == code && _clock().difference(_at) < window;

  /// Скан засчитан (или на вопрос ответили «нет» — тогда повторный вопрос по тому же товару откладывается на ещё [window]).
  void mark(String zoneId, String code) {
    _zone = zoneId;
    _code = code;
    _at = _clock();
  }

  void reset() {
    _zone = null;
    _code = null;
  }
}
