import 'dart:async';
import 'dart:convert';
import 'dart:io';

import 'package:crypto/crypto.dart';
import 'package:path_provider/path_provider.dart';
import 'package:uuid/uuid.dart';

import '../api/api_client.dart';
import 'audit.dart';

/// 2026-12-16 (аудит 16.12, дыры 12–13): падения на телефоне нигде, кроме местного журнала, не видны — владелец узнавал о них
/// со слов клиента. Теперь, как у кассы (`ErrorReportService`), на `POST api/support/error-reports/` уходят:
///  - падения приложения (FlutterError.onError, PlatformDispatcher.onError) — уровень `critical`; одинаковые за 10 минут
///    сворачиваются в один отчёт со счётчиком (по отпечатку: категория + текст без чисел + 3 верхних кадра стека);
///  - раз в 24 часа одна сводка уровня `info`: сколько обычных ошибок какой категории — без текста, только числа.
/// Очередь лежит в файле (переживает перезапуск, не больше [maxQueue]), отправка при запуске и раз в 5 минут. Без входа
/// и без связи отчёты копятся. В тексте нет токенов, почты и телефонов (см. [clean]). Отчёт не должен ломать приложение:
/// любая ошибка здесь глотается.
class ErrorReporter {
  static const maxQueue = 50;
  static const batchSize = 50;
  static const collapseWindow = Duration(minutes: 10);
  static const flushEvery = Duration(minutes: 5);
  static const summaryEvery = Duration(hours: 24);
  static const path = 'api/support/error-reports/';

  /// Действующий отчётчик (ставит [start]). До запуска падения копятся в [_early].
  static ErrorReporter? instance;
  static final List<_Early> _early = [];

  /// Отправка пачки на сервер (в приложении — через ApiClient с X-NurMarket-Client).
  final Future<dynamic> Function(Map<String, Object?> body) send;

  /// Можно ли сейчас отправлять (есть вход) — без входа запрос дал бы 401 и «сессия истекла».
  final bool Function() canSend;
  final String version;
  final String os;
  final DateTime Function() now;
  final Future<Directory> Function() directory;
  final Timer Function(Duration every, void Function() tick) timerFactory;

  ErrorReporter({
    required this.send,
    required this.canSend,
    this.version = '',
    this.os = '',
    DateTime Function()? now,
    Future<Directory> Function()? directory,
    Timer Function(Duration every, void Function() tick)? timerFactory,
  }) : now = now ?? DateTime.now,
       directory = directory ?? getApplicationDocumentsDirectory,
       timerFactory = timerFactory ?? ((every, tick) => Timer.periodic(every, (_) => tick()));

  final List<_Report> _queue = [];
  final Map<String, int> _counts = {};
  final List<String> _recent = [];
  DateTime? _since;
  String? _summaryId;
  bool _unsupported = false;
  bool _sending = false;
  Future<void>? _loading;
  Timer? _timer;

  // ---------- запуск ----------

  /// Подписаться на обычные ошибки журнала, запустить отправку раз в 5 минут и сразу попробовать отправить накопленное.
  void start() {
    if (_timer != null) return;
    instance = this;
    Audit.errorObserver = noteMinor;
    _timer = timerFactory(flushEvery, () => unawaited(flush()));
    final early = List<_Early>.of(_early);
    _early.clear();
    unawaited(() async {
      for (final e in early) {
        await reportCritical(e.category, e.error, e.stack);
      }
      await flush();
    }());
  }

  void stop() {
    _timer?.cancel();
    _timer = null;
    if (Audit.errorObserver == noteMinor) Audit.errorObserver = null;
    if (instance == this) instance = null;
  }

  /// Падение приложения: из main.dart. До [start] запоминается, после — уходит в очередь.
  static void crash(Object error, StackTrace? stack) {
    try {
      if (isNoise(error)) {
        instance?.noteMinor('offline: ${error.runtimeType}');
        return;
      }
      final inst = instance;
      if (inst == null) {
        if (_early.length < 20) _early.add(_Early('crash', error, stack));
        return;
      }
      unawaited(inst.reportCritical('crash', error, stack));
    } catch (_) {
      // отчёт не должен ломать приложение
    }
  }

  /// «android 14 …» не длиннее 80 знаков.
  static String osDescription() {
    final s = '${Platform.operatingSystem} ${Platform.operatingSystemVersion}';
    return s.length <= 80 ? s : s.substring(0, 80);
  }

  /// Сбои связи — не падения: в сводку, а не критическим отчётом.
  static bool isNoise(Object error) {
    if (error is SocketException || error is HttpException || error is TimeoutException || error is HandshakeException) return true;
    if (error is ApiException) return error.status == null || error.status == 408 || error.status == 429;
    final t = error.runtimeType.toString();
    return t == 'DioException' || t == 'ClientException' || t == 'WebSocketException';
  }

  // ---------- что копится ----------

  /// Критический отчёт (падение, сбой оплаты): в очередь на отправку; такой же за 10 минут — счётчик count++.
  Future<void> reportCritical(String category, Object error, StackTrace? stack) async {
    try {
      await _ensureLoaded();
      final text = clean('$error');
      final frames = stack?.toString().split('\n').where((l) => l.trim().isNotEmpty).take(12).join('\n');
      final fp = fingerprint(category, text, frames);
      final t = now();
      final same = _queue.where((r) => r.fingerprint == fp && t.difference(r.firstAt) < collapseWindow).lastOrNull;
      if (same != null) {
        same.count++;
        same.lastAt = t;
      } else {
        _queue.add(_Report(
          id: const Uuid().v4(),
          level: 'critical',
          category: category,
          fingerprint: fp,
          message: text,
          stack: frames == null ? null : clean(frames, max: 4000),
          context: List.of(_recent),
          firstAt: t,
          lastAt: t,
        ));
        while (_queue.length > maxQueue) {
          _queue.removeAt(0);
        }
      }
      await _save();
    } catch (_) {
      // отчёт не должен ломать приложение
    }
  }

  /// Обычная ошибка из журнала (`Audit.log('error', …)`): только счётчик по категории; текст не хранится, в контекст падений
  /// попадает короткая очищенная строка.
  void noteMinor(String text) {
    unawaited(() async {
      try {
        await _ensureLoaded();
        final cat = categoryOf(text);
        _counts[cat] = (_counts[cat] ?? 0) + 1;
        _recent.add(clean(text, max: 160));
        while (_recent.length > 20) {
          _recent.removeAt(0);
        }
        await _save();
      } catch (_) {
        // отчёт не должен ломать приложение
      }
    }());
  }

  // ---------- отправка ----------

  /// Отправить накопленное: созревшие критические отчёты и, если прошли сутки, сводку. Нет входа/связи — остаётся в файле.
  Future<void> flush() async {
    if (_unsupported || _sending || !canSend()) return;
    _sending = true;
    try {
      await _ensureLoaded();
      while (true) {
        final t = now();
        // Отчёт, который ещё может свернуться с новыми такими же, ждёт конца окна 10 минут.
        final due = _queue.where((r) => t.difference(r.firstAt) >= collapseWindow).take(batchSize).toList();
        final sum = _summaryIfDue(t);
        if (due.isEmpty && sum == null) {
          if (_since != null && _counts.isEmpty && t.difference(_since!) >= summaryEvery) {
            _since = t; // за сутки обычных ошибок не было — слать нечего, отсчёт заново
            await _save();
          }
          break;
        }
        final reports = [
          for (final r in due) r.toApi(version, os),
          if (sum != null) sum.toApi(version, os, counts: sum.counts),
        ];
        try {
          await send({'reports': reports});
        } on ApiException catch (e) {
          if (e.status == 404) {
            _unsupported = true; // у сервера нет адреса — до перезапуска не спрашиваем
            return;
          }
          if (e.status == 400 || e.status == 422) {
            // сервер отверг формат — иначе очередь застрянет навсегда
            _dropSent(due, sum);
            await _save();
            unawaited(Audit.log('sync', 'Отчёты об ошибках: сервер не принял пачку (${e.status}), отброшена'));
            continue;
          }
          return; // 401, 5xx, нет связи — позже
        }
        _dropSent(due, sum);
        await _save();
      }
    } catch (_) {
      // нет связи и т. п. — отправим в следующий раз
    } finally {
      _sending = false;
    }
  }

  void _dropSent(List<_Report> due, _Summary? sum) {
    final ids = due.map((r) => r.id).toSet();
    _queue.removeWhere((r) => ids.contains(r.id));
    if (sum != null) {
      // обнуляем только то, что ушло: пока шла отправка, могли прибавиться новые
      sum.counts.forEach((k, v) {
        final left = (_counts[k] ?? 0) - v;
        if (left > 0) {
          _counts[k] = left;
        } else {
          _counts.remove(k);
        }
      });
      _since = now();
      _summaryId = null;
    }
  }

  _Summary? _summaryIfDue(DateTime t) {
    final since = _since ??= t;
    if (_counts.isEmpty || t.difference(since) < summaryEvery) return null;
    return _Summary(_summaryId ??= const Uuid().v4(), Map.of(_counts), since, t);
  }

  // ---------- файл ----------

  Future<File> _file() async => File('${(await directory()).path}/error-reports.json');

  Future<void> _ensureLoaded() => _loading ??= _load();

  Future<void> _load() async {
    try {
      await _loadFile();
    } finally {
      _since ??= now(); // отсчёт суток начинается с первого запуска
    }
  }

  Future<void> _loadFile() async {
    try {
      final f = await _file();
      if (!await f.exists()) return;
      final m = jsonDecode(await f.readAsString());
      if (m is! Map) return;
      for (final r in (m['queue'] as List? ?? const [])) {
        if (r is Map<String, dynamic>) _queue.add(_Report.fromJson(r));
      }
      final c = m['counts'];
      if (c is Map) c.forEach((k, v) => _counts['$k'] = (v as num).toInt());
      _since = DateTime.tryParse('${m['since'] ?? ''}');
      final sid = '${m['summary_id'] ?? ''}';
      _summaryId = sid.isEmpty ? null : sid;
    } catch (_) {
      // испорченный файл — начинаем заново
      _queue.clear();
      _counts.clear();
    }
  }

  Future<void> _saving = Future.value();
  bool _saveAgain = false;
  bool _saveRunning = false;

  /// Запись в файл строго по очереди; пока идёт запись, новые изменения склеиваются в одну следующую.
  Future<void> _save() {
    if (_saveRunning) {
      _saveAgain = true;
      return _saving;
    }
    _saveRunning = true;
    return _saving = () async {
      try {
        do {
          _saveAgain = false;
          final f = await _file();
          final tmp = File('${f.path}.tmp');
          await tmp.writeAsString(
            jsonEncode({
              'queue': [for (final r in _queue) r.toJson()],
              'counts': _counts,
              if (_since != null) 'since': _since!.toIso8601String(),
              if (_summaryId != null) 'summary_id': _summaryId,
            }),
            flush: true,
          );
          await tmp.rename(f.path);
        } while (_saveAgain);
      } catch (_) {
        // не сохранилось — отправим из памяти
      } finally {
        _saveRunning = false;
      }
    }();
  }

  /// Только для проверок: дождаться записи в файл.
  Future<void> settled() async {
    await _ensureLoaded();
    await _saving;
  }

  /// Только для проверок.
  int get queued => _queue.length;
  Map<String, int> get counts => Map.unmodifiable(_counts);
  List<Map<String, dynamic>> get queuedJson => [for (final r in _queue) r.toJson()];

  // ---------- без персональных данных ----------

  /// Категория обычной ошибки по началу текста журнала («sync: …», «оплата: …»): набор как у кассы.
  static String categoryOf(String text) {
    final head = text.toLowerCase();
    final h = head.length > 40 ? head.substring(0, 40) : head;
    if (h.contains('pay') || h.contains('оплат') || h.contains('бонус') || h.contains('billing') || h.contains('купон') || h.contains('чек')) return 'payment';
    if (h.contains('shift') || h.contains('смен')) return 'shift';
    if (h.contains('print') || h.contains('печат')) return 'print';
    if (h.contains('scale') || h.contains('весы')) return 'scales';
    if (h.contains('offline')) return 'offline';
    if (h.contains('sync') || h.contains('фон') || h.contains('workmanager')) return 'sync';
    if (h.contains('login') || h.contains('auth')) return 'login';
    if (h.contains('update')) return 'update';
    return 'other';
  }

  /// Убрать из текста токены, почту, телефоны и длинные числа (суммы, номера); обрезать.
  static String clean(String s, {int max = 1000}) {
    var t = s
        .replaceAll(RegExp(r'eyJ[\w-]+\.[\w-]+\.[\w-]+'), '<token>')
        .replaceAll(RegExp(r'Bearer\s+\S+', caseSensitive: false), 'Bearer <token>')
        .replaceAll(RegExp(r'[\w.+-]+@[\w-]+(\.[\w-]+)+'), '<email>')
        .replaceAll(RegExp(r'\+?\d[\d\s\-()]{6,}\d'), '<num>')
        .replaceAll(RegExp(r'\d{4,}([.,]\d+)?'), '#');
    if (t.length > max) t = '${t.substring(0, max)}…';
    return t;
  }

  /// sha1: категория + текст без чисел и номеров + 3 верхних кадра стека без номеров строк (как у кассы).
  static String fingerprint(String category, String text, String? stack) {
    final norm = text.replaceAll(RegExp(r'[0-9a-fA-F]{8}-[0-9a-fA-F-]{27,}|[0-9a-fA-F]{24,}|\d+([.,]\d+)?'), '#');
    final frames = stack == null ? '' : stack.split('\n').take(3).map((f) => f.trim().replaceAll(RegExp(r':\d+(:\d+)?'), '')).join('|');
    return sha1.convert(utf8.encode('$category\n$norm\n$frames')).toString();
  }
}

class _Early {
  final String category;
  final Object error;
  final StackTrace? stack;
  _Early(this.category, this.error, this.stack);
}

class _Report {
  final String id;
  final String level;
  final String category;
  final String fingerprint;
  final String message;
  final String? stack;
  final List<String> context;
  final DateTime firstAt;
  DateTime lastAt;
  int count;

  _Report({
    required this.id,
    required this.level,
    required this.category,
    required this.fingerprint,
    required this.message,
    this.stack,
    this.context = const [],
    required this.firstAt,
    required this.lastAt,
    this.count = 1,
  });

  Map<String, dynamic> toJson() => {
    'id': id,
    'level': level,
    'category': category,
    'fingerprint': fingerprint,
    'message': message,
    'stack': ?stack,
    'context': context,
    'count': count,
    'first_at': firstAt.toIso8601String(),
    'last_at': lastAt.toIso8601String(),
  };

  factory _Report.fromJson(Map<String, dynamic> m) => _Report(
    id: '${m['id']}',
    level: '${m['level'] ?? 'critical'}',
    category: '${m['category'] ?? 'other'}',
    fingerprint: '${m['fingerprint'] ?? ''}',
    message: '${m['message'] ?? ''}',
    stack: m['stack'] as String?,
    context: [for (final c in (m['context'] as List? ?? const [])) '$c'],
    firstAt: DateTime.tryParse('${m['first_at']}') ?? DateTime.now(),
    lastAt: DateTime.tryParse('${m['last_at']}') ?? DateTime.now(),
    count: (m['count'] as num?)?.toInt() ?? 1,
  );

  Map<String, Object?> toApi(String version, String os, {Map<String, int>? counts}) => {
    'client_report_id': id,
    'app': 'mobile',
    'version': version,
    'os': os,
    'level': level,
    'category': category,
    'fingerprint': fingerprint,
    'message': message,
    'stack': stack,
    'context': context,
    'count': count,
    'first_at': firstAt.toIso8601String(),
    'last_at': lastAt.toIso8601String(),
    'counts': ?counts,
  };
}

/// Суточная сводка: тот же вид отчёта, уровень info, категория `summary`, в тексте только «категория ×число».
class _Summary extends _Report {
  final Map<String, int> counts;

  _Summary(String id, this.counts, DateTime since, DateTime to)
    : super(
        id: id,
        level: 'info',
        category: 'summary',
        fingerprint: ErrorReporter.fingerprint('summary', 'daily', null),
        message: 'Сводка за 24 ч: ${(counts.entries.toList()..sort((a, b) => b.value.compareTo(a.value))).map((e) => '${e.key} ×${e.value}').join(', ')}',
        firstAt: since,
        lastAt: to,
        count: counts.values.fold(0, (a, b) => a + b),
      );
}
