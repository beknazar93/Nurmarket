import 'dart:convert';
import 'dart:io';
import 'dart:typed_data';

import 'package:flutter_test/flutter_test.dart';
import 'package:nurmarket/core/scales/scale_log.dart';
import 'package:nurmarket/core/scales/shtrikh_print.dart';

// 2026-12-13 («все марки весов»): Штрих-ПРИНТ по сети — протокол БАЙТ В БАЙТ с кассой ПК. Эталоны test/fixtures/scales_shtrikh_golden.json сняты самим
// кодом кассы (ShtrikhPrintProtocol.cs, ShtrikhPrintModels.cs) отдельной консолью. Обмен проверен на локальной «ловушке» (UDP на 127.0.0.1, отвечает как весы);
// на настоящие весы в тестах ничего не отправляется.
String hex(List<int> b) => b.map((x) => x.toRadixString(16).padLeft(2, '0')).join();
Uint8List fromHex(String h) => Uint8List.fromList([for (var i = 0; i < h.length; i += 2) int.parse(h.substring(i, i + 2), radix: 16)]);

const _busyText = {
  'subClearGoods': 'идёт очистка базы товаров',
  'subClearTotals': 'идёт очистка итогов учёта',
  'subUrgent': 'показывается срочное сообщение',
  'password': 'идёт ввод пароля',
  'sysMenu': 'открыто системное меню',
  'fastLoad': 'включён режим быстрой загрузки',
  'totalAdd': 'идёт добавление в сумматор',
  'dateEdit': 'редактируется дата или время',
  'pricePlu': 'идёт запись цены ПЛУ',
  'pluInput': 'идёт ввод номера ПЛУ или кода товара',
};

// ---------------------------------------------------------------------- ловушка «весов»

/// Ответ весов: [02, длина, команда, код ошибки, данные…]; длина = команда + ошибка + данные.
Uint8List reply(int cmd, {int err = 0, List<int> data = const []}) => Uint8List.fromList([0x02, 2 + data.length, cmd, err, ...data]);

class _Trap {
  late RawDatagramSocket socket;
  final List<Uint8List> frames = [];

  /// Для каждой полученной команды — список датаграмм в ответ (пусто — тишина).
  List<Uint8List> Function(int cmd, Uint8List frame, int nth) onFrame;
  final Map<int, int> _count = {};
  _Trap(this.onFrame);

  int get port => socket.port;

  /// Коды всех полученных команд (ENQ — 0x05).
  List<int> get cmds => [for (final f in frames) f.length == 1 ? f[0] : f[2]];

  Future<void> start() async {
    socket = await RawDatagramSocket.bind(InternetAddress.loopbackIPv4, 0);
    socket.listen((e) async {
      if (e != RawSocketEvent.read) return;
      Datagram? d;
      while ((d = socket.receive()) != null) {
        final dg = d!;
        final frame = Uint8List.fromList(dg.data);
        frames.add(frame);
        final cmd = frame.length == 1 ? frame[0] : frame[2];
        final nth = _count[cmd] = (_count[cmd] ?? 0) + 1;
        for (final r in onFrame(cmd, frame, nth)) {
          // send может вернуть 0 (буфер занят) — пакет тогда НЕ ушёл; ждём и шлём снова
          while (socket.send(r, dg.address, dg.port) == 0) {
            await Future<void>.delayed(const Duration(milliseconds: 2));
          }
        }
      }
    });
  }

  void stop() => socket.close();
}

/// Пакет состояния 11h из эталона кассы (режим 0x0200 — весы свободны) / занято (меню 0x1000).
Uint8List statusPayload({int mode = 0x0200, int sub = 0, int table = 4000, int decimals = 2}) {
  final p = Uint8List(72);
  p[0] = 0x34;
  p[1] = 0x35;
  p[2] = 1;
  p[7] = table & 0xFF;
  p[8] = table >> 8;
  p[17] = mode & 0xFF;
  p[18] = mode >> 8;
  p[19] = sub;
  p[30] = decimals;
  return p;
}

/// «Умные весы» по умолчанию: всё принимают без ошибок.
List<Uint8List> Function(int, Uint8List, int) scale({Map<int, List<Uint8List> Function(Uint8List frame, int nth)> over = const {}, Uint8List? status}) {
  return (cmd, frame, nth) {
    final o = over[cmd];
    if (o != null) return o(frame, nth);
    switch (cmd) {
      case 0xFC:
        return [reply(0xFC, data: [1, 1, 1, 6, 0, 0, ...'Test'.codeUnits])];
      case 0x11:
        return [reply(0x11, data: status ?? statusPayload())];
      case 0x05:
        return [Uint8List.fromList([0x15])];
      default:
        return [reply(cmd)];
    }
  };
}

ShtrikhPluRecord rec(int plu, {String name = 'Яблоко', int price = 12550, int code = 0}) => ShtrikhPluRecord(pluNumber: plu, productCode: code == 0 ? plu : code, name1: name, priceMde: price);

void main() {
  final golden = (jsonDecode(File('test/fixtures/scales_shtrikh_golden.json').readAsStringSync()) as List).cast<Map<String, dynamic>>();
  Iterable<Map<String, dynamic>> of(String kind) => golden.where((g) => g['kind'] == kind);

  group('кодек — как в кассе ПК', () {
    test('эталонов достаточно', () => expect(golden.length, greaterThan(100)));

    for (final g in of('frame')) {
      test('кадр ${g['cmd']} sync=${g['sync']} dyn=${g['dyn']}', () {
        expect(hex(ShtrikhPrintProtocol.buildFrame(g['cmd'] as int, fromHex(g['params'] as String), sync: g['sync'] as bool, dynamicLength: g['dyn'] as bool)), g['hex']);
      });
    }
    test('кадр длиннее 254 байт без dynamic — ошибка, ровно 254 — можно', () {
      expect(of('frameTooLong').single['threw'], true);
      expect(() => ShtrikhPrintProtocol.buildFrame(0x57, Uint8List(254)), throwsArgumentError);
      final g = of('frame253').single;
      final f = ShtrikhPrintProtocol.buildFrame(0x57, Uint8List(253));
      expect(f.length, g['len']);
      expect(f[1], g['declared']);
    });

    for (final g in of('parse')) {
      test('разбор ответа ${g['hex']}', () {
        final r = ShtrikhPrintProtocol.tryParseFrame(fromHex(g['hex'] as String));
        expect(r != null, g['ok']);
        if (r != null) {
          expect(r.command, g['cmd']);
          expect(r.errorCode, g['err']);
          expect(hex(r.payload), g['payload']);
        }
      });
    }
    for (final g in of('hasPayload')) {
      test('11h с кодом ${g['err']}: данные ${g['v']}', () => expect(ShtrikhResponse(0x11, g['err'] as int, Uint8List(0)).hasStatusPayload, g['v']));
    }

    for (final g in of('password')) {
      test('пароль «${g['in']}»', () => expect(hex(ShtrikhPrintProtocol.encodePassword(g['in'] as String?)), g['hex']));
    }
    for (final g in of('passwordBad')) {
      test('пароль «${g['in']}» не из цифр — ошибка', () {
        expect(g['threw'], true);
        expect(() => ShtrikhPrintProtocol.encodePassword(g['in'] as String), throwsArgumentError);
      });
    }

    for (final g in of('fixed')) {
      test('текст «${g['text']}»', () {
        final t = g['text'] as String?;
        expect(hex(ShtrikhPrintProtocol.encodeFixedText(t, 28)), g['w28']);
        if (t != null) {
          expect(hex(ShtrikhPrintProtocol.encodeFixedText(t, 10)), g['w10']);
        }
        expect(hex(ShtrikhPrintProtocol.encodeAscii(t, 4)), g['ascii4']);
      });
    }
    for (final g in of('decode')) {
      test('чтение текста ${g['hex']}', () => expect(ShtrikhPrintProtocol.decodeText(fromHex(g['hex'] as String)), g['text']));
    }

    for (final g in of('record')) {
      ShtrikhPluRecord from(Map<String, dynamic> g) => ShtrikhPluRecord(
        pluNumber: g['plu'] as int,
        productCode: g['code'] as int,
        name1: g['n1'] as String,
        name2: g['n2'] as String,
        priceMde: g['price'] as int,
        shelfLifeDays: g['shelf'] as int,
        tareGrams: g['tare'] as int,
        groupCodeOrPackedDate: g['group'] as int,
        messageNumber: g['msg'] as int,
        isPiece: g['piece'] as bool,
        rostestCode: g['rostest'] as String,
        saleDate: g['saleDate'] == null ? null : DateTime.parse(g['saleDate'] as String),
        preferredLabelFormat: g['fmt'] as int,
        preferredBarcodeStructure: g['struct'] as int,
        preferredBarcodePrefixType: g['ptype'] as int,
        imageMask: g['img'] as int,
      );
      test('запись ПЛУ «${g['name']}» — 82 байта как в кассе', () {
        final b = ShtrikhPrintProtocol.encodePluRecord(from(g));
        expect(b.length, 82);
        expect(hex(b), g['hex']);
        final d = g['dec'] as Map<String, dynamic>;
        final back = ShtrikhPrintProtocol.decodePluRecord(g['plu'] as int, b.sublist(2))!;
        expect(back.productCode, d['code']);
        expect(back.name1, d['n1']);
        expect(back.name2, d['n2']);
        expect(back.priceMde, d['price']);
        expect(back.preferredLabelFormat, d['fmt']);
        expect(back.preferredBarcodeStructure, d['struct']);
        expect(back.shelfLifeDays, d['shelf']);
        expect(back.tareGrams, d['tare']);
        expect(back.groupCodeOrPackedDate, d['group']);
        expect(back.messageNumber, d['msg']);
        expect(back.imageMask, d['img']);
        expect(back.preferredBarcodePrefixType, d['ptype']);
        expect(back.isPiece, d['piece']);
        expect(back.rostestCode, d['rostest']);
        expect(back.saleDate == null ? null : '${back.saleDate!.year}-${back.saleDate!.month.toString().padLeft(2, '0')}-${back.saleDate!.day.toString().padLeft(2, '0')}', d['saleDate']);
      });
    }
    test('разбор записи: 31 февраля — даты нет; короче 80 байт — null', () {
      final g = of('decodeBadDate').single;
      expect(ShtrikhPrintProtocol.decodePluRecord(1, fromHex(g['hex'] as String).sublist(2))!.saleDate, isNull);
      expect(g['saleNull'], true);
      expect(ShtrikhPrintProtocol.decodePluRecord(1, Uint8List(79)), isNull);
    });

    for (final g in of('price')) {
      test('цена ${g['text']} в МДЕ', () {
        final v = double.parse(g['text'] as String);
        expect(ShtrikhPrintProtocol.priceToMde(v, 0), g['d0']);
        expect(ShtrikhPrintProtocol.priceToMde(v, 1), g['d1']);
        expect(ShtrikhPrintProtocol.priceToMde(v, 2), g['d2']);
        expect(ShtrikhPrintProtocol.priceToMde(v, 3), g['d3']);
      });
    }

    for (final g in of('date')) {
      test('дата ${g['text']}', () {
        final b = Uint8List(3)..[0] = 9;
        final t = g['text'] as String?;
        ShtrikhPrintProtocol.writeDate(b, 0, t == null ? null : DateTime.parse(t));
        expect(hex(b), g['hex']);
      });
    }

    for (final g in of('hotkey')) {
      test('клавиша ${g['key']} функция ${g['fn']} значение ${g['value']}', () => expect(hex(ShtrikhPrintProtocol.encodeHotkey(g['key'] as int, g['fn'] as int, g['value'] as int)), g['hex']));
    }
    for (final g in of('hotkeyBad')) {
      test('клавиша ${g['key']} вне 1..255 — ошибка', () => expect(() => ShtrikhPrintProtocol.encodeHotkey(g['key'] as int, 0, 1), throwsRangeError));
    }

    test('знаковое 16 бит и 32 бит', () {
      final g = of('int16').single;
      expect(ShtrikhPrintProtocol.readInt16([0xff, 0xff], 0), g['v']);
      expect(ShtrikhPrintProtocol.readLittleEndian([0xff, 0xff, 0xff, 0xff], 0, 4), g['le']);
    });

    for (final g in of('split')) {
      test('название «${g['name']}» делится на две строки как в кассе', () {
        final r = ShtrikhPrintProtocol.createRecord(pluNumber: 1, productCode: 1, name: g['name'] as String, priceSom: 1, decimalPointDigits: 2);
        expect(r.name1, g['n1']);
        expect(r.name2, g['n2']);
      });
    }

    var n = 0;
    for (final g in of('status')) {
      final no = ++n;
      test('состояние 11h №$no: ${g['version']} режим ${g['mode']}', () {
        final s = ShtrikhScaleStatus.parse(fromHex(g['hex'] as String))!;
        expect(s.softwareVersion, g['version']);
        expect(s.hardwareVariant, g['variant']);
        expect(s.productTableSize, g['table']);
        expect(s.messageTableSize, g['msgTable']);
        expect(s.messageLineCount, g['msgLines']);
        expect(s.maxWeightKg, g['maxKg']);
        expect(s.scaleNumber, g['scaleNo']);
        expect(s.mode, g['mode']);
        expect(s.subMode, g['sub']);
        expect(s.decimalPointDigits, g['decimals']);
        expect(s.printMode, g['printMode']);
        expect(s.printerState, g['printer']);
        expect(s.weightDeviceState, g['wdev']);
        expect(s.weightGrams, g['weight']);
        expect(s.tareGrams, g['tare']);
        expect(s.priceMde, g['price']);
        expect(s.totalMde, g['total']);
        expect(s.selectedPlu, g['sel']);
        expect(s.selectedIsPiece, g['selPiece']);
        expect(s.softwareVersionMajor, g['major']);
        expect(s.softwareVersionMinor, g['minor']);
        expect(s.labelNumber, g['label']);
        expect(s.keyboardState, g['kb']);
        final c = s.scaleClock;
        expect(c?.toIso8601String().substring(0, 19), g['clock']);
        expect(s.dateFormat, g['dateFormat']);
        expect(s.timeFormat, g['timeFormat']);
        expect(s.packagingOn, g['pack']);
        expect(s.soundOn, g['sound']);
        expect(s.autoPrintThresholdGrams, g['auto']);
        expect(s.isIdle, g['idle']);
        expect(s.hotkeyCount, g['hotkeys']);
        expect(s.keyboardLocked, g['kbLocked']);
        expect(s.hasPaper, g['hasPaper']);
        expect(s.printHeadOpen, g['headOpen']);
        expect(s.overloaded, g['overloaded']);
        expect(s.isIdle ? 'весы свободны' : s.busyReasons.map((c) => _busyText[c]).join(', '), g['busy']);
      });
    }
    test('состояние короче 72 байт — null', () {
      expect(of('statusShort').single['null'], true);
      expect(ShtrikhScaleStatus.parse(Uint8List(71)), isNull);
    });
  });

  group('создание сервиса', () {
    test('плохой адрес, порт или пароль — null', () {
      expect(ShtrikhPrintService.tryCreate(''), isNull);
      expect(ShtrikhPrintService.tryCreate(null), isNull);
      expect(ShtrikhPrintService.tryCreate('abc'), isNull);
      expect(ShtrikhPrintService.tryCreate('192.168.1'), isNull);
      expect(ShtrikhPrintService.tryCreate('192.168.0.202', port: 0), isNull);
      expect(ShtrikhPrintService.tryCreate('192.168.0.202', port: 70000), isNull);
      expect(ShtrikhPrintService.tryCreate('192.168.0.202', password: 'abcd'), isNull);
      expect(ShtrikhPrintService.tryCreate('192.168.0.202'), isNotNull);
    });
  });

  group('обмен с «весами» на localhost', () {
    const pwd = '7391';
    final pwdHex = hex(pwd.codeUnits); // 37333931
    late _Trap trap;

    ShtrikhPrintService svc({int retries = 1, String? password = pwd}) =>
        ShtrikhPrintService.tryCreate('127.0.0.1', port: trap.port, password: password, timeout: const Duration(milliseconds: 300), retries: retries)!;

    setUp(() => ScaleExchangeLog.clear());

    Future<_Trap> start(List<Uint8List> Function(int, Uint8List, int) f) async {
      trap = _Trap(f);
      await trap.start();
      return trap;
    }

    tearDown(() => trap.stop());

    test('«Проверить связь»: FC → 11 → 13, без пароля в кадрах', () async {
      await start(scale());
      final s = svc();
      final r = await s.testConnection();
      s.dispose();
      expect(r.ok, true);
      expect(r.info!.isScale, true);
      expect(r.info!.name, 'Test');
      expect(r.status!.productTableSize, 4000);
      expect(r.beeped, true);
      expect(trap.cmds, [0xFC, 0x11, 0x13]);
      for (final f in trap.frames) {
        expect(f.length, 3, reason: 'команды без пароля — кадр из трёх байт');
      }
    });

    test('«Проверить связь»: отвечает не весы (тип 0)', () async {
      await start(scale(over: {0xFC: (f, n) => [reply(0xFC, data: [0, 0, 1, 6, 0, 0])]}));
      final s = svc();
      final r = await s.testConnection();
      s.dispose();
      expect(r.ok, false);
      expect(r.notScale, true);
      expect(trap.cmds, [0xFC]);
    });

    test('«Проверить связь»: тишина — timeout, без исключения', () async {
      await start((c, f, n) => []);
      final s = svc();
      final r = await s.testConnection();
      s.dispose();
      expect(r.ok, false);
      expect(r.errorKind, 'timeout');
    });

    test('повтор при тишине: первая попытка без ответа, вторая — ответ', () async {
      await start((cmd, f, nth) => cmd == 0x11 && nth == 1 ? [] : scale()(cmd, f, nth));
      final s = svc(retries: 3);
      final st = await s.getStatus();
      s.dispose();
      expect(st.productTableSize, 4000);
      expect(trap.cmds.where((c) => c == 0x11).length, 2);
    });

    test('чужие и устаревшие ответы (другое эхо) отбрасываются', () async {
      await start((cmd, f, nth) {
        if (cmd == 0x11) return [reply(0x13), reply(0xFC, data: [1, 1, 1, 6, 0, 0]), Uint8List.fromList([0x06]), Uint8List.fromList([1, 2, 3]), reply(0x11, data: statusPayload(table: 1234))];
        return scale()(cmd, f, nth);
      });
      final s = svc();
      final st = await s.getStatus();
      s.dispose();
      expect(st.productTableSize, 1234);
    });

    test('NAK — исключение nak; BUSY — исключение busy', () async {
      await start((cmd, f, nth) => cmd == 0x11 ? [Uint8List.fromList([0x15])] : [Uint8List.fromList([0x0B, 0x01])]);
      final s = svc();
      await expectLater(s.getStatus(), throwsA(isA<ShtrikhException>().having((e) => e.kind, 'kind', 'nak')));
      await expectLater(s.getDeviceInfo(), throwsA(isA<ShtrikhException>().having((e) => e.kind, 'kind', 'busy')));
      s.dispose();
    });

    test('ENQ: ответ — true, тишина — false', () async {
      await start(scale());
      var s = svc();
      expect(await s.ping(), true);
      expect(trap.cmds, [0x05]);
      s.dispose();
      trap.stop();
      await start((c, f, n) => []);
      s = svc();
      expect(await s.ping(), false);
      s.dispose();
    });

    test('выгрузка: 8 записей = блок 6 + блок 2, «принят» по ответу, в журнале пароля нет', () async {
      await start(scale());
      final s = svc();
      final accepted = <int>[];
      final progress = <int>[];
      final plus = [for (var i = 1; i <= 8; i++) rec(i, name: 'Товар $i', price: 100 * i)];
      final r = await s.uploadPlus(plus, onAccepted: accepted.add, onProgress: (d, t) => progress.add(d));
      s.dispose();
      expect(r.ok, true);
      expect(r.sent, 8);
      expect(r.failed, 0);
      expect(r.acceptedPlu, {1, 2, 3, 4, 5, 6, 7, 8});
      expect(accepted, [1, 2, 3, 4, 5, 6, 7, 8]);
      expect(progress.last, 8);
      expect(trap.cmds, [0x11, 0x56, 0x55, 0x55, 0x56], reason: 'только 11h, 56h, 55h — ничего стирающего');
      // кадр блока: FF вместо длины, пароль, число записей, 6×82 байт
      final block = trap.frames[2];
      expect(block[1], 0xFF);
      expect(hex(block.sublist(3, 7)), pwdHex);
      expect(block[7], 6);
      expect(block.length, 3 + 4 + 1 + 6 * 82);
      expect(trap.frames[3][7], 2);
      expect(trap.frames[1][7], 1, reason: '56h включить');
      expect(trap.frames[4][7], 0, reason: '56h выключить');
      // пароль не в журнале
      final log = ScaleExchangeLog.text();
      expect(log, isNot(contains('37 33 39 31')));
      expect(log, isNot(contains(pwd)));
      expect(log, contains('**'));
      expect(log, contains('TX'));
    });

    test('весы заняты (меню 0x1000): записи не уходят, 56h не включается', () async {
      await start(scale(status: statusPayload(mode: 0x1000)));
      final s = svc();
      await expectLater(
        s.uploadPlus([rec(1)]),
        throwsA(isA<ShtrikhException>().having((e) => e.kind, 'kind', 'busy').having((e) => e.busyReasons, 'reasons', ['sysMenu'])),
      );
      s.dispose();
      expect(trap.cmds, [0x11]);
    });

    test('режим 0x0200 (неизвестный бит) выгрузке не мешает', () async {
      await start(scale(status: statusPayload(mode: 0x0200)));
      final s = svc();
      final r = await s.uploadPlus([rec(1)]);
      s.dispose();
      expect(r.sent, 1);
    });

    test('весы отвечают 123 на запись: ничего не принято, 56h всё равно выключен', () async {
      await start(scale(over: {0x55: (f, n) => [reply(0x55, err: 123)], 0x57: (f, n) => [reply(0x57, err: 123)]}));
      final s = svc();
      final r = await s.uploadPlus([rec(1), rec(2)]);
      s.dispose();
      expect(r.sent, 0);
      expect(r.failed, 2);
      expect(r.acceptedPlu, isEmpty);
      expect(r.errors.map((e) => e.code), [123, 123]);
      expect(trap.cmds, [0x11, 0x56, 0x55, 0x57, 0x57, 0x56]);
    });

    test('120 на блок 55h — дальше одиночная запись 57h', () async {
      await start(scale(over: {0x55: (f, n) => [reply(0x55, err: 120)]}));
      final s = svc();
      final r = await s.uploadPlus([for (var i = 1; i <= 8; i++) rec(i)]);
      s.dispose();
      expect(r.sent, 8);
      expect(trap.cmds, [0x11, 0x56, 0x55, 0x57, 0x57, 0x57, 0x57, 0x57, 0x57, 0x57, 0x57, 0x56]);
      expect(trap.frames[3].length, 3 + 4 + 82, reason: '57h: пароль и одна запись');
    });

    test('128 на одну запись блока: блок разобран поштучно, остальные приняты', () async {
      await start(scale(over: {
        0x55: (f, n) => [reply(0x55, err: 128)],
        0x57: (f, n) => [reply(0x57, err: f[7] == 2 ? 128 : 0)], // PLU №2 весы отвергают
      }));
      final s = svc();
      final r = await s.uploadPlus([rec(1), rec(2), rec(3)]);
      s.dispose();
      expect(r.acceptedPlu, {1, 3});
      expect(r.sent, 2);
      expect(r.failed, 1);
      expect(r.errors.single.pluNumber, 2);
      expect(r.errors.single.code, 128);
      expect(r.ok, false);
    });

    test('пароль неверный (122) на блоке: сразу стоп, поштучного перебора нет, 56h выключен', () async {
      await start(scale(over: {0x55: (f, n) => [reply(0x55, err: 122)]}));
      final s = svc();
      final r = await s.uploadPlus([rec(1), rec(2), rec(3)]);
      s.dispose();
      expect(r.stoppedByPassword, true);
      expect(r.sent, 0);
      expect(trap.cmds, [0x11, 0x56, 0x55, 0x56]);
      expect(r.errors.first.code, 122);
    });

    test('пароль неверный уже на 56h: дальше ничего не шлём', () async {
      await start(scale(over: {0x56: (f, n) => [reply(0x56, err: 122)]}));
      final s = svc();
      final r = await s.uploadPlus([rec(1)]);
      s.dispose();
      expect(r.stoppedByPassword, true);
      expect(trap.cmds, [0x11, 0x56]);
    });

    test('170 (лимит попыток) — тоже пароль', () async {
      await start(scale(over: {0x55: (f, n) => [reply(0x55, err: 170)]}));
      final s = svc();
      final r = await s.uploadPlus([rec(1)]);
      s.dispose();
      expect(r.stoppedByPassword, true);
    });

    test('пароль не попадает в текст исключения и журнал при отказе 122', () async {
      await start(scale(over: {0xD0: (f, n) => [reply(0xD0, err: 122)]}));
      final s = svc();
      try {
        await s.getMaxPlu();
        fail('ждали исключение');
      } on ShtrikhException catch (e) {
        expect(e.isPassword, true);
        expect(e.kind, 'password');
        expect(e.errorCode, 122);
        expect('$e', isNot(contains(pwd)));
        expect(e.message, isNot(contains(pwd)));
      }
      s.dispose();
      expect(ScaleExchangeLog.text(), isNot(contains('37 33 39 31')));
      expect(hex(trap.frames.single.sublist(3, 7)), pwdHex, reason: 'пароль на весы всё же ушёл');
    });

    test('отмена после первого блока: стоп, 56h выключается в finally', () async {
      await start(scale());
      final s = svc();
      final cancel = ScaleCancel();
      var n = 0;
      final r = await s.uploadPlus([for (var i = 1; i <= 8; i++) rec(i)], cancel: cancel, onAccepted: (_) {
        if (++n == 6) cancel.cancel();
      });
      s.dispose();
      expect(r.cancelled, true);
      expect(r.sent, 6);
      expect(r.ok, false);
      expect(trap.cmds, [0x11, 0x56, 0x55, 0x56]);
    });

    test('обрыв связи на блоке: стоп без перебора, остальные не отправлены, 56h выключен', () async {
      await start(scale(over: {0x55: (f, n) => []}));
      final s = svc();
      final r = await s.uploadPlus([for (var i = 1; i <= 8; i++) rec(i)]);
      s.dispose();
      expect(r.linkLost, true);
      expect(r.sent, 0);
      expect(r.failed, 8);
      expect(trap.cmds, [0x11, 0x56, 0x55, 0x56]);
    });

    test('56h не выключился — fastLoadStuck', () async {
      await start(scale(over: {0x56: (f, n) => f[7] == 0 ? [] : [reply(0x56)]}));
      final s = svc();
      final r = await s.uploadPlus([rec(1)]);
      s.dispose();
      expect(r.sent, 1);
      expect(r.fastLoadStuck, true);
    });

    test('проверка перед отправкой: ПЛУ вне таблицы, код и цена вне предела не уходят', () async {
      await start(scale(status: statusPayload(table: 100)));
      final s = svc();
      final r = await s.uploadPlus([rec(1), rec(101), rec(5, code: 1000000), rec(6, price: 1000000), rec(0)]);
      s.dispose();
      expect(r.acceptedPlu, {1});
      expect(r.errors.map((e) => e.code).toList()..sort(), [128, 128, 130, 131]);
      expect(r.failed, 4);
      final block = trap.frames[2];
      expect(block[7], 1, reason: 'в блоке одна запись');
    });

    test('«принят» только по ответу без ошибки: 57h с кодом 131 — не принят', () async {
      await start(scale(over: {0x55: (f, n) => [reply(0x55, err: 131)], 0x57: (f, n) => [reply(0x57, err: 131)]}));
      final s = svc();
      final r = await s.uploadPlus([rec(1)]);
      s.dispose();
      expect(r.acceptedPlu, isEmpty);
      expect(r.sent, 0);
    });

    test('обычная выгрузка шлёт только 11h, 56h, 55h/57h — никогда 54h, B1h, 18h, 19h, 09h', () async {
      await start(scale(over: {0x55: (f, n) => nthOrErr(n)}));
      final s = svc();
      await s.uploadPlus([for (var i = 1; i <= 14; i++) rec(i)]);
      s.dispose();
      final sent = trap.cmds.toSet();
      expect(sent.difference({0x11, 0x56, 0x55, 0x57, 0xD0}), isEmpty);
      for (final bad in [0x54, 0xB1, 0x18, 0x19, 0x09, 0x52, 0x2F]) {
        expect(sent.contains(bad), false, reason: 'команда ${bad.toRadixString(16)}h не должна уходить');
      }
    });

    test('чтение ПЛУ: пустая ячейка (140) — null, занятая — запись', () async {
      final stored = ShtrikhPrintProtocol.encodePluRecord(rec(7, name: 'Сыр', price: 5000));
      await start(scale(over: {0x58: (f, n) => n == 1 ? [reply(0x58, err: 140)] : [reply(0x58, data: stored.sublist(2))]}));
      final s = svc();
      expect(await s.readPlu(7), isNull);
      final back = (await s.readPlu(7))!;
      s.dispose();
      expect(back.name1, 'Сыр');
      expect(back.priceMde, 5000);
    });

    test('B1h: клавиша 12 → «выбрать ПЛУ 5» — точный кадр, пароль в журнале замаскирован', () async {
      await start(scale());
      final s = svc();
      await s.setHotkey(12, 1, 5);
      s.dispose();
      expect(hex(trap.frames.single), '020bb1${pwdHex}0c0105000000');
      expect(ScaleExchangeLog.text(), isNot(contains('37 33 39 31')));
    });

    test('54h: очистка ячейки 300 — точный кадр', () async {
      await start(scale());
      final s = svc();
      await s.clearPlu(300);
      s.dispose();
      expect(hex(trap.frames.single), '0207' '54' '${pwdHex}2c01');
    });

    test('54h/B1h: отказ весов — исключение с кодом, принятым не считается', () async {
      await start(scale(over: {0x54: (f, n) => [reply(0x54, err: 156)], 0xB1: (f, n) => [reply(0xB1, err: 124)]}));
      final s = svc();
      await expectLater(s.clearPlu(5), throwsA(isA<ShtrikhException>().having((e) => e.errorCode, 'code', 156)));
      await expectLater(s.setHotkey(1, 1, 1), throwsA(isA<ShtrikhException>().having((e) => e.errorCode, 'code', 124)));
      s.dispose();
    });

    test('две команды сразу идут по очереди (одна за раз)', () async {
      await start(scale());
      final s = svc();
      final r = await Future.wait([s.getStatus(), s.getDeviceInfo(), s.getStatus()]);
      s.dispose();
      expect(r.length, 3);
      expect(trap.cmds, [0x11, 0xFC, 0x11]);
    });
  });
}

List<Uint8List> nthOrErr(int n) => n == 1 ? [reply(0x55, err: 121)] : [reply(0x55)];
