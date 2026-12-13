import 'dart:io';
import 'dart:typed_data';

import 'package:drift/native.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:nurmarket/core/db/database.dart';
import 'package:nurmarket/core/print/escpos.dart';
import 'package:nurmarket/core/print/printer_service.dart';
import 'package:nurmarket/core/print/sunmi_builtin.dart';

// 2026-12-13 (режим кассы для терминалов, пакет В): встроенный Sunmi выбирается сам один раз; сетевой принтер — быстрый отказ.
void main() {
  late AppDatabase db;
  setUp(() => db = AppDatabase(NativeDatabase.memory()));
  tearDown(() async {
    SunmiBuiltIn.resetForTests();
    await db.close();
  });

  group('автовыбор встроенного принтера', () {
    test('Sunmi, принтер не выбран — включается встроенный и «Печатать чек сразу»', () async {
      SunmiBuiltIn.isSunmiOverride = () async => true;
      final s = PrinterService(db);
      expect(await s.autoSelectSunmi(), isTrue);
      final c = await s.load();
      expect(c.sunmi, isTrue);
      expect(c.autoPrint, isTrue);
      expect(c.ready, isTrue);
    });

    test('load() сам включает встроенный (экран «Оплачено» читает load)', () async {
      SunmiBuiltIn.isSunmiOverride = () async => true;
      final c = await PrinterService(db).load();
      expect(c.sunmi, isTrue);
    });

    test('не Sunmi — ничего не меняется', () async {
      SunmiBuiltIn.isSunmiOverride = () async => false;
      final s = PrinterService(db);
      expect(await s.autoSelectSunmi(), isFalse);
      expect((await s.load()).ready, isFalse);
    });

    test('выбран другой принтер — встроенный не трогает', () async {
      SunmiBuiltIn.isSunmiOverride = () async => true;
      final s = PrinterService(db);
      await s.save(const PrinterConfig(kind: PrinterKind.network, address: '192.168.0.9'));
      expect(await s.autoSelectSunmi(), isFalse);
      final c = await s.load();
      expect(c.sunmi, isFalse);
      expect(c.kind, PrinterKind.network);
    });

    test('владелец выключил встроенный — второй раз не включается', () async {
      SunmiBuiltIn.isSunmiOverride = () async => true;
      final s = PrinterService(db);
      expect(await s.autoSelectSunmi(), isTrue);
      await s.save((await s.load()).copyWith(sunmi: false));
      expect(await s.autoSelectSunmi(), isFalse);
      expect((await s.load()).sunmi, isFalse);
    });

    test('без базы (тесты) — false, без ошибок', () async {
      SunmiBuiltIn.isSunmiOverride = () async => true;
      expect(await PrinterService(null).autoSelectSunmi(), isFalse);
    });
  });

  group('лента 80 мм и отрезка', () {
    test('ответ принтера о ширине', () {
      expect(SunmiBuiltIn.parsePaper('80mm'), 80);
      expect(SunmiBuiltIn.parsePaper('58'), 58);
      expect(SunmiBuiltIn.parsePaper('580'), isNull);
      expect(SunmiBuiltIn.parsePaper(null), isNull);
    });

    test('уже сохранённые 58 мм исправляются на 80 один раз, выбор человека потом не трогаем', () async {
      SunmiBuiltIn.isSunmiOverride = () async => true;
      SunmiBuiltIn.paperOverride = () async => 80;
      final s = PrinterService(db);
      await s.save(const PrinterConfig(sunmi: true, paperMm: 58));
      expect((await s.load()).paperMm, 80);
      await s.save((await s.load()).copyWith(paperMm: 58));
      expect((await s.load()).paperMm, 58);
    });

    test('принтер не ответил — спросим ещё раз', () async {
      SunmiBuiltIn.isSunmiOverride = () async => true;
      SunmiBuiltIn.paperOverride = () async => null;
      final s = PrinterService(db);
      expect((await s.load()).paperMm, 58);
      SunmiBuiltIn.paperOverride = () async => 80;
      expect((await s.load()).paperMm, 80);
    });

    test('80 мм — 48 знаков и отрезка, 58 мм — без отрезки; сбой резака не ошибка печати', () async {
      SunmiBuiltIn.isSunmiOverride = () async => true;
      var cuts = 0;
      var widest = 0;
      SunmiBuiltIn.cutOverride = () async {
        cuts++;
        throw StateError('cutter');
      };
      SunmiBuiltIn.printOverride = (lines, {qr, drawer = false}) async => widest = lines.map((l) => l.text.length).reduce((a, b) => a > b ? a : b);
      final s = PrinterService(db);
      await s.printTest(const PrinterConfig(sunmi: true, paperMm: 80));
      expect((cuts, widest), (1, 48));
      await s.printTest(const PrinterConfig(sunmi: true, paperMm: 58));
      expect((cuts, widest), (1, 32));
    });

    test('отчёт смены идёт на встроенный Sunmi строками, а не байтами', () async {
      SunmiBuiltIn.isSunmiOverride = () async => true;
      SunmiBuiltIn.cutOverride = () async {};
      var got = 0;
      SunmiBuiltIn.printOverride = (lines, {qr, drawer = false}) async => got = lines.length;
      await PrinterService(db).printDoc(const PrinterConfig(sunmi: true, paperMm: 80), (w) => [PrintLine('Z' * w)], () => fail('байты не нужны'));
      expect(got, 1);
    });
  });

  group('сеть IP:9100', () {
    test('срок подключения не больше 3 с', () {
      expect(PrinterService.netConnectTimeout, lessThanOrEqualTo(const Duration(seconds: 3)));
    });

    test('чек уходит на принтер по сокету, тест-страница тоже', () async {
      final server = await ServerSocket.bind(InternetAddress.loopbackIPv4, 0);
      addTearDown(server.close);
      final received = <int>[];
      server.listen((c) => c.listen(received.addAll));
      final cfg = PrinterConfig(kind: PrinterKind.network, address: '127.0.0.1', port: server.port);
      await PrinterService(db).printTest(cfg);
      await Future<void>.delayed(const Duration(milliseconds: 100));
      expect(received, isNotEmpty);
    });

    test('порт закрыт — понятная причина «отказ», а не зависание', () async {
      final server = await ServerSocket.bind(InternetAddress.loopbackIPv4, 0);
      final port = server.port;
      await server.close();
      final s = PrinterService(db)..retryDelay = Duration.zero;
      final cfg = PrinterConfig(kind: PrinterKind.network, address: '127.0.0.1', port: port);
      await expectLater(
        s.send(cfg, Uint8List(3)),
        throwsA(isA<PrinterException>().having((e) => e.problem, 'problem', anyOf(PrinterProblem.refused, PrinterProblem.timeout))),
      );
    });
  });
}
