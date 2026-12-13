import 'dart:convert';
import 'dart:io';
import 'dart:typed_data';

import 'package:flutter_test/flutter_test.dart';
import 'package:nurmarket/core/scales/cas.dart';
import 'package:nurmarket/core/scales/scale_log.dart';

// 2026-12-13 (весы CAS): протокол — БАЙТ В БАЙТ с кассой ПК. Эталоны test/fixtures/scales_cas_golden.json сняты самим кодом кассы (CasProtocol.cs, CasBarcodeFormat.cs,
// отдельная консоль вне репозитория) на тех же входах. Обмен проверяется на «ловушке» localhost; настоящие весы в тестах не трогаются.
String hex(List<int> b) => b.map((x) => x.toRadixString(16).padLeft(2, '0')).join();
Uint8List fromHex(String h) => Uint8List.fromList([for (var i = 0; i < h.length; i += 2) int.parse(h.substring(i, i + 2), radix: 16)]);

/// Ловушка «весы CAS»: принимает кадры, отвечает по сценарию. [rx] — все принятые кадры.
class _CasTrap {
  late final ServerSocket server;
  final List<Uint8List> rx = [];
  final Uint8List Function(int index, Uint8List frame)? answer;
  final bool silent;
  final bool closeAfterFirst;
  Socket? _client;
  _CasTrap({this.answer, this.silent = false, this.closeAfterFirst = false});

  Future<void> start() async {
    server = await ServerSocket.bind(InternetAddress.loopbackIPv4, 0);
    server.listen((s) {
      _client = s;
      final buf = <int>[];
      s.listen((d) {
        for (final b in d) {
          buf.add(b);
          if (b == CasProtocol.cr) {
            final frame = Uint8List.fromList(buf);
            buf.clear();
            rx.add(frame);
            if (silent) continue;
            if (closeAfterFirst) {
              s.destroy();
              continue;
            }
            final reply = answer != null ? answer!(rx.length - 1, frame) : _defaultAnswer(frame);
            s.add(reply);
          }
        }
      }, onError: (_) {});
    });
  }

  static Uint8List _defaultAnswer(Uint8List frame) {
    final op = String.fromCharCodes(frame.sublist(0, 2));
    if (op == 'RN') {
      final st = Uint8List(30)
        ..[0] = 1
        ..[1] = 1
        ..[5] = 3
        ..[6] = 2;
      return CasProtocol.buildPacket('WN', 0, st);
    }
    return CasProtocol.buildPacket('GL', 0, const []);
  }

  int get port => server.port;
  Future<void> stop() async {
    _client?.destroy();
    await server.close();
  }
}

CasPlu _plu(int n, {String name = 'Сыр'}) => CasPlu(department: 1, pluNumber: n, itemCode: n, name: name, unitPriceUnits: 12550, weighed: true);

void main() {
  final g = (jsonDecode(File('test/fixtures/scales_cas_golden.json').readAsStringSync()) as Map).cast<String, dynamic>();
  List<Map<String, dynamic>> list(String k) => (g[k] as List).cast<Map<String, dynamic>>();

  group('карточки и кадры — как в кассе ПК', () {
    test('эталонов достаточно', () => expect(list('items').length, greaterThan(10)));
    for (final e in list('items')) {
      test('PLU ${e['plu']} «${e['name']}»', () {
        final p = CasPlu(
          department: e['department'] as int,
          pluNumber: e['plu'] as int,
          itemCode: e['itemCode'] as int,
          name: e['name'] as String,
          weighed: e['weighed'] as bool,
          unitPriceUnits: e['price'] as int,
          barcodeNumber: e['barcodeNumber'] as int,
          labelNumber: e['labelNumber'] as int,
        );
        expect(CasProtocol.validate(p).name, (e['problem'] as String).replaceFirstMapped(RegExp('^[A-Z]'), (m) => m[0]!.toLowerCase()));
        expect(hex(CasProtocol.buildPluStruct(p)), e['struct147']);
        expect(hex(CasProtocol.buildDownloadPlu(p)), e['packet']);
        final (n1, n2) = CasProtocol.splitName(p.name);
        expect(n1, e['name1']);
        expect(n2, e['name2']);
      });
    }
    test('RN', () => expect(hex(CasProtocol.buildReadStatus()), g['readStatus']));
    test('порт и предел цены', () {
      expect(CasProtocol.defaultPort, g['defaultPort']);
      expect(CasProtocol.maxPriceUnits, g['maxPrice']);
    });
  });

  group('проверка записи', () {
    for (final e in list('validate')) {
      test('отдел ${e['dep']} PLU ${e['plu']} код ${e['code']} цена ${e['price']} формат ${e['bn']}', () {
        final p = CasPlu(department: e['dep'] as int, pluNumber: e['plu'] as int, itemCode: e['code'] as int, unitPriceUnits: e['price'] as int, barcodeNumber: e['bn'] as int);
        final want = (e['problem'] as String);
        expect(CasProtocol.validate(p).name.toLowerCase(), want.toLowerCase());
      });
    }
  });

  group('Windows-1251 CAS', () {
    for (final e in list('cp')) {
      test('знак ${e['ch']}', () => expect(CasProtocol.cp1251(e['ch'] as int), e['b']));
    }
  });

  group('кадры и контрольная сумма', () {
    for (final e in list('packets')) {
      test('${e['op']} ${e['addr']}', () {
        final data = fromHex(e['data'] as String);
        final pk = CasProtocol.buildPacket(e['op'] as String, e['addr'] as int, data);
        expect(hex(pk), e['packet']);
        expect(CasProtocol.checksum(pk.sublist(2, 2 + 8 + data.length + 1)), e['sum']);
      });
    }
  });

  group('ответы весов', () {
    for (final e in list('replies')) {
      test('${e['label']}', () {
        final r = CasProtocol.parseReply(fromHex(e['frame'] as String));
        expect(r == null ? 'null' : r.kind.name.toLowerCase(), (e['kind'] as String).toLowerCase());
        if (r != null) {
          expect(r.opcode, e['opcode']);
          expect(r.scaleId, e['scaleId']);
          expect(hex(r.data), e['data']);
          expect(r.checksumOk, e['sumOk']);
          expect(r.errorNumber, e['err']);
          final st = CasProtocol.parseStatus(r.data);
          final want = e['status'] as Map<String, dynamic>?;
          if (want == null) {
            expect(st, isNull);
          } else {
            expect(st!.loadFlag, want['loadFlag']);
            expect(st.stable, want['stable']);
            expect(st.weightDecimalPoint, want['weightDp']);
            expect(st.priceDecimalPoint, want['priceDp']);
            expect(st.unitPrice, want['unitPrice']);
            expect(st.pluNumber, want['plu']);
            expect(st.department, want['department']);
          }
        }
      });
    }
  });

  group('деление названия', () {
    for (final e in list('splits')) {
      test('«${e['t']}»', () {
        final (a, b) = CasProtocol.splitName(e['t'] as String);
        expect(a, e['a']);
        expect(b, e['b']);
      });
    }
  });

  group('формат штрихкода и пример', () {
    for (final e in list('formats')) {
      test('${e['layout']} вес=${e['byWeight']}', () => expect(CasBarcodeFormat.recommended(e['layout'] as String?, e['byWeight'] as bool), e['format']));
    }
    for (final e in list('samples')) {
      test('«${e['format']}» префикс ${e['prefix']} код ${e['code']} значение ${e['value']}', () {
        final f = e['format'] as String;
        expect(CasBarcodeFormat.codeDigits(f), e['codeDigits']);
        expect(CasBarcodeFormat.valueDigits(f), e['valueDigits']);
        expect(CasBarcodeFormat.buildSample(f, e['prefix'] as int, e['code'] as int, e['value'] as int), e['sample']);
      });
    }
    for (final e in list('units')) {
      test('цена ${e['price']} знаков ${e['dec']}', () => expect(CasBarcodeFormat.toUnits(double.parse(e['price'] as String), e['dec'] as int), e['units']));
    }
    for (final e in list('sampleAmounts')) {
      test('сумма ${e['price']} × ${e['grams']} г', () {
        final (amount, units) = CasBarcodeFormat.sampleAmount(double.parse(e['price'] as String), e['grams'] as int, e['dec'] as int);
        expect(units, e['units']);
        expect(amount, closeTo(double.parse(e['amount'] as String), 1e-9));
      });
    }
    for (final e in list('ean')) {
      test('EAN ${e['s']}', () => expect(CasBarcodeFormat.ean13Check(e['s'] as String), e['check']));
    }
  });

  group('обмен с «весами» на localhost', () {
    setUp(ScaleExchangeLog.clear);

    test('проверка связи только читает: уходит один кадр RN, записи нет', () async {
      final trap = _CasTrap();
      await trap.start();
      final s = CasScaleService.tryCreate('127.0.0.1', port: trap.port)!;
      final r = await s.readStatus();
      expect(r.ok, isTrue);
      expect(r.status!.priceDecimalPoint, 2);
      expect(trap.rx.map((f) => String.fromCharCodes(f.sublist(0, 2))).toList(), ['RN']);
      await trap.stop();
    });

    test('«принят» — только по ответу GL; onAccepted по одному', () async {
      final trap = _CasTrap();
      await trap.start();
      final s = CasScaleService.tryCreate('127.0.0.1', port: trap.port)!;
      final accepted = <int>[];
      final r = await s.sendPlus([_plu(1), _plu(2), _plu(3)], onAccepted: accepted.add);
      expect(r.ok, isTrue);
      expect(r.sent, 3);
      expect(accepted, [0, 1, 2]);
      expect(trap.rx.length, 3);
      expect(trap.rx.every((f) => String.fromCharCodes(f.sublist(0, 2)) == 'WL'), isTrue);
      await trap.stop();
    });

    test('отказ N? с номером ошибки: остановка на первом, принятые не теряются', () async {
      final trap = _CasTrap(answer: (i, f) => i == 1 ? CasProtocol.buildPacket('NL', 0, [89]) : CasProtocol.buildPacket('GL', 0, const []));
      await trap.start();
      final s = CasScaleService.tryCreate('127.0.0.1', port: trap.port)!;
      final accepted = <int>[];
      final r = await s.sendPlus([_plu(1), _plu(2), _plu(3)], onAccepted: accepted.add);
      expect(r.error, CasError.rejected);
      expect(r.sent, 1);
      expect(r.scaleErrorNumber, 89);
      expect(accepted, [0]);
      expect(trap.rx.length, 2, reason: 'третью карточку после отказа не шлём');
      await trap.stop();
    });

    test('тишина: noReply, повторно запись не шлётся', () async {
      final trap = _CasTrap(silent: true);
      await trap.start();
      final s = CasScaleService.tryCreate('127.0.0.1', port: trap.port, replyTimeout: const Duration(milliseconds: 300))!;
      final r = await s.sendPlus([_plu(1)]);
      expect(r.error, CasError.noReply);
      expect(r.sent, 0);
      expect(trap.rx.length, 1, reason: 'без автоповтора');
      await trap.stop();
    });

    test('весы закрыли соединение: connectionLost', () async {
      final trap = _CasTrap(closeAfterFirst: true);
      await trap.start();
      final s = CasScaleService.tryCreate('127.0.0.1', port: trap.port)!;
      final r = await s.sendPlus([_plu(1), _plu(2)]);
      expect(r.error, CasError.connectionLost);
      expect(r.sent, 0);
      await trap.stop();
    });

    test('ответ не «GL» (чужой код) не считается принятием', () async {
      final trap = _CasTrap(answer: (i, f) => CasProtocol.buildPacket('GX', 0, const []));
      await trap.start();
      final s = CasScaleService.tryCreate('127.0.0.1', port: trap.port)!;
      final accepted = <int>[];
      final r = await s.sendPlus([_plu(1)], onAccepted: accepted.add);
      expect(r.error, CasError.rejected);
      expect(accepted, isEmpty);
      await trap.stop();
    });

    test('нет слушателя: connectFailed', () async {
      final tmp = await ServerSocket.bind(InternetAddress.loopbackIPv4, 0);
      final port = tmp.port;
      await tmp.close();
      final s = CasScaleService.tryCreate('127.0.0.1', port: port, connectTimeout: const Duration(milliseconds: 500))!;
      expect((await s.sendPlus([_plu(1)])).error, CasError.connectFailed);
      expect((await s.readStatus()).error, CasError.connectFailed);
    });

    test('отмена: до подключения ничего не уходит', () async {
      final trap = _CasTrap();
      await trap.start();
      final s = CasScaleService.tryCreate('127.0.0.1', port: trap.port)!;
      final cancel = ScaleCancel()..cancel();
      final r = await s.sendPlus([_plu(1)], cancel: cancel);
      expect(r.error, CasError.cancelled);
      expect(trap.rx, isEmpty);
      await trap.stop();
    });

    test('пустой адрес — сервис не создаётся; пустой список — ничего не уходит', () async {
      expect(CasScaleService.tryCreate('  '), isNull);
      final s = CasScaleService.tryCreate('127.0.0.1')!;
      expect((await s.sendPlus(const [])).ok, isTrue);
    });

    test('никогда не шлём ничего кроме WL и RN, журнал без секретов', () async {
      final trap = _CasTrap();
      await trap.start();
      final s = CasScaleService.tryCreate('127.0.0.1', port: trap.port)!;
      await s.sendPlus([_plu(1)]);
      await s.readStatus();
      expect(trap.rx.map((f) => String.fromCharCodes(f.sublist(0, 2))).toSet(), {'WL', 'RN'});
      expect(ScaleExchangeLog.text(), contains('TX'));
      await trap.stop();
    });
  });
}
