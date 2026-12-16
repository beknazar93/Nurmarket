// 2026-12-16 (аудит 16.12, дыры 12–13): отчёты о падениях и суточная сводка уходят на сервер как у кассы. Без сети: фейковая отправка, своя папка, свои часы.
import 'dart:async';
import 'dart:io';

import 'package:flutter_test/flutter_test.dart';
import 'package:nurmarket/core/api/api_client.dart';
import 'package:nurmarket/core/util/audit.dart';
import 'package:nurmarket/core/util/error_reporter.dart';

void main() {
  late Directory dir;
  late DateTime clock;
  late List<Map<String, Object?>> sent;
  Object? failWith;
  bool signedIn = true;
  late List<void Function()> ticks;
  late List<Duration> periods;

  ErrorReporter make() => ErrorReporter(
    send: (body) async {
      if (failWith != null) throw failWith!;
      sent.add(body);
    },
    canSend: () => signedIn,
    version: '1.18.32',
    os: 'android 14',
    now: () => clock,
    directory: () async => dir,
    timerFactory: (every, tick) {
      periods.add(every);
      ticks.add(tick);
      return Timer(const Duration(days: 365), () {});
    },
  );

  List<Map<String, Object?>> reports() => [for (final b in sent) ...(b['reports'] as List).cast<Map<String, Object?>>()];

  setUp(() async {
    dir = await Directory.systemTemp.createTemp('err_rep_');
    clock = DateTime(2026, 12, 16, 10);
    sent = [];
    failWith = null;
    signedIn = true;
    ticks = [];
    periods = [];
    Audit.testDirectory = dir;
    Audit.resetForTests();
  });

  tearDown(() async {
    Audit.errorObserver = null;
    ErrorReporter.instance = null;
    Audit.testDirectory = null;
    try {
      await dir.delete(recursive: true);
    } catch (_) {}
  });

  test('падение: уровень critical, формат как у кассы, не уходит раньше конца окна 10 минут', () async {
    final r = make();
    await r.reportCritical('crash', StateError('Нет товара 12345678'), StackTrace.fromString('#0 foo (package:nurmarket/a.dart:10:5)\n#1 bar (package:nurmarket/b.dart:20:1)'));
    await r.flush();
    expect(sent, isEmpty, reason: 'отчёт ждёт: за 10 минут такие же свернутся в один');
    clock = clock.add(const Duration(minutes: 10));
    await r.flush();
    final one = reports().single;
    expect(one['level'], 'critical');
    expect(one['category'], 'crash');
    expect(one['app'], 'mobile');
    expect(one['version'], '1.18.32');
    expect(one['os'], 'android 14');
    expect(one['count'], 1);
    expect(one['client_report_id'], isNotEmpty);
    expect(one['fingerprint'], hasLength(40));
    expect(one['message'].toString(), isNot(contains('12345678')), reason: 'длинные числа в тексте обезличиваются');
    expect(one['stack'], contains('foo'));
    expect(r.queued, 0, reason: 'после успешной отправки очередь пуста');
  });

  test('дедупликация: одинаковые падения за 10 минут — один отчёт со счётчиком', () async {
    final r = make();
    for (var i = 0; i < 5; i++) {
      await r.reportCritical('crash', StateError('Сбой чека №${1000 + i}'), StackTrace.fromString('#0 foo (package:nurmarket/a.dart:${10 + i}:5)'));
      clock = clock.add(const Duration(minutes: 1));
    }
    expect(r.queued, 1);
    clock = clock.add(const Duration(minutes: 10));
    await r.flush();
    expect(reports().single['count'], 5);
    // другая ошибка — отдельный отчёт
    await r.reportCritical('crash', ArgumentError('другое'), null);
    expect(r.queued, 1);
  });

  test('очередь переживает перезапуск и не растёт выше 50', () async {
    final r = make();
    for (var i = 0; i < 60; i++) {
      await r.reportCritical('crash', StateError('ошибка вида ${String.fromCharCode(97 + i % 26)}${'x' * (i ~/ 26)}'), null);
    }
    expect(r.queued, 50);
    await r.settled();
    final again = make();
    await again.flush(); // загрузка из файла; окно ещё не прошло — не уходит
    expect(again.queued, 50);
    clock = clock.add(const Duration(minutes: 11));
    await again.flush();
    expect(reports(), hasLength(50));
    expect(again.queued, 0);
  });

  test('без связи и без входа копится, потом уходит', () async {
    final r = make();
    await r.reportCritical('crash', StateError('a'), null);
    clock = clock.add(const Duration(minutes: 11));
    failWith = ApiException('Нет связи с сервером.');
    await r.flush();
    expect(r.queued, 1);
    failWith = null;
    signedIn = false;
    await r.flush();
    expect(sent, isEmpty);
    expect(r.queued, 1);
    signedIn = true;
    await r.flush();
    expect(reports(), hasLength(1));
    expect(r.queued, 0);
  });

  test('404 от сервера — до перезапуска не спрашиваем; 400 — пачка отбрасывается, очередь не застревает', () async {
    final r = make();
    await r.reportCritical('crash', StateError('a'), null);
    clock = clock.add(const Duration(minutes: 11));
    failWith = ApiException('нет', status: 404);
    await r.flush();
    failWith = null;
    await r.flush();
    expect(sent, isEmpty, reason: '404: больше не пробуем');

    final r2 = make();
    failWith = ApiException('плохой формат', status: 400);
    await r2.flush();
    expect(r2.queued, 0, reason: '400: пачка отброшена');
  });

  test('суточная сводка: только категории и числа, раз в 24 часа, обнуляется после отправки', () async {
    final r = make();
    await r.flush(); // начало отсчёта суток
    r.noteMinor('sync: _drainQueue: Нет связи 996555123456 сумма 15000.50');
    r.noteMinor('sync: runOnce: что-то');
    r.noteMinor('Чек «в долг» abc: не удалось снять: плохо');
    r.noteMinor('Фон: сбой отправки очереди');
    await r.settled();
    expect(r.counts, {'sync': 3, 'payment': 1});
    clock = clock.add(const Duration(hours: 23));
    await r.flush();
    expect(sent, isEmpty, reason: 'суток ещё нет');
    clock = clock.add(const Duration(hours: 1));
    await r.flush();
    final s = reports().single;
    expect(s['level'], 'info');
    expect(s['category'], 'summary');
    expect(s['count'], 4);
    expect(s['counts'], {'sync': 3, 'payment': 1});
    final text = s['message'].toString();
    expect(text, contains('sync ×3'));
    expect(text, contains('payment ×1'));
    expect(text, isNot(contains('996555123456')));
    expect(text, isNot(contains('15000')));
    expect(r.counts, isEmpty, reason: 'после успешной отправки счётчики обнулены');
    // следующая сводка — снова через сутки
    r.noteMinor('sync: ещё');
    await r.settled();
    clock = clock.add(const Duration(hours: 12));
    await r.flush();
    expect(sent, hasLength(1));
  });

  test('сводка не обнуляется, если отправка не удалась, и повторяется тем же ключом', () async {
    final r = make();
    await r.flush();
    r.noteMinor('sync: a');
    await r.settled();
    clock = clock.add(const Duration(hours: 25));
    failWith = ApiException('Ошибка сервера 500.', status: 500);
    await r.flush();
    expect(r.counts, {'sync': 1});
    failWith = null;
    await r.flush();
    expect(reports().single['category'], 'summary');
    // тот же client_report_id при повторной отправке той же сводки
    final r2 = make();
    await r2.flush();
    r2.noteMinor('sync: b');
    await r2.settled();
    clock = clock.add(const Duration(hours: 25));
    final ids = <String>[];
    var n = 0;
    final r3 = ErrorReporter(
      send: (body) async {
        ids.add(((body['reports'] as List).first as Map)['client_report_id'] as String);
        if (n++ == 0) throw ApiException('x', status: 503);
      },
      canSend: () => true,
      now: () => clock,
      directory: () async => dir,
    );
    await r3.flush();
    await r3.flush();
    expect(ids, hasLength(2));
    expect(ids[0], ids[1], reason: 'повтор той же сводки идёт тем же ключом — сервер не задвоит');
  });

  test('интервал отправки 5 минут; start подписывает журнал, таймер шлёт сводку', () async {
    final r = make();
    r.start();
    expect(periods, [const Duration(minutes: 5)]);
    expect(Audit.errorObserver, isNotNull);
    // обычная ошибка журнала считается, падение (countAsMinor: false) — нет
    Audit.log('error', 'sync: что-то пошло не так');
    Audit.log('error', 'падение', countAsMinor: false);
    Audit.log('sale', 'продажа');
    await Future<void>.delayed(const Duration(milliseconds: 50));
    await r.settled();
    expect(r.counts, {'sync': 1});
    clock = clock.add(const Duration(hours: 25));
    ticks.single(); // сработал таймер
    await Future<void>.delayed(const Duration(milliseconds: 100));
    expect(reports().single['category'], 'summary');
    r.stop();
  });

  test('падения до start() запоминаются; сетевые сбои — не падения, а счётчик', () async {
    ErrorReporter.crash(StateError('рано'), null);
    ErrorReporter.crash(const SocketException('нет сети'), null);
    final r = make();
    r.start();
    await Future<void>.delayed(const Duration(milliseconds: 100));
    await r.settled();
    expect(r.queued, 1, reason: 'StateError — падение, SocketException — нет');
    ErrorReporter.crash(const SocketException('нет сети'), null);
    await Future<void>.delayed(const Duration(milliseconds: 50));
    await r.settled();
    expect(r.counts['offline'], 1);
    r.stop();
  });

  test('очистка текста: токены, почта, телефоны, длинные числа', () {
    final t = ErrorReporter.clean('Bearer abc.def eyJhbGciOi.eyJzdWIi.sig a@b.kg +996 555 12 34 56 сумма 15000.50 чек 7');
    expect(t, isNot(contains('abc.def')));
    expect(t, isNot(contains('eyJ')));
    expect(t, isNot(contains('a@b.kg')));
    expect(t, isNot(contains('555')));
    expect(t, isNot(contains('15000')));
    expect(t, contains('чек 7'));
  });

  test('категории как у кассы', () {
    expect(ErrorReporter.categoryOf('оплата: очистка чека: x'), 'payment');
    expect(ErrorReporter.categoryOf('billing: qrBytes'), 'payment');
    expect(ErrorReporter.categoryOf('sync: runOnce'), 'sync');
    expect(ErrorReporter.categoryOf('Фон: сбой отправки'), 'sync');
    expect(ErrorReporter.categoryOf('providers: ShiftController._cached'), 'shift');
    expect(ErrorReporter.categoryOf('providers: SessionController.refreshProfile'), 'other');
  });
}
