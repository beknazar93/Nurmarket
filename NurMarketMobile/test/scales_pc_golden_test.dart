import 'dart:convert';
import 'dart:io';
import 'dart:typed_data';

import 'package:flutter_test/flutter_test.dart';
import 'package:nurmarket/core/scales/cp1251.dart';
import 'package:nurmarket/core/scales/dahua_tm.dart';
import 'package:nurmarket/core/scales/rongta_name_codec.dart';
import 'package:nurmarket/core/scales/rongta_udp.dart';
import 'package:nurmarket/core/scales/scale_price_limits.dart';

// 2026-12-13 (режим кассы для терминалов, пакет Г «Весы по сети»): протоколы весов — БАЙТ В БАЙТ с кассой ПК.
// Эталоны test/fixtures/scales_pc_golden.json сняты самим кодом кассы (RongtaNameCodec.cs, DahuaTmProtocol.cs, RongtaUdpProtocol.cs, ScalePriceLimits.cs
// собраны отдельной консолью и прогнаны на тех же входах); test/fixtures/rongta_udp_rls1000.json — пакеты программы RLS1000, пойманные локальной
// ловушкой (NurMarketKassa.Tests/Hardware/RongtaUdpFixtures.cs). На настоящие весы в тестах ничего не отправляется.
String hex(List<int> b) => b.map((x) => x.toRadixString(16).padLeft(2, '0')).join();
Uint8List fromHex(String h) => Uint8List.fromList([for (var i = 0; i < h.length; i += 2) int.parse(h.substring(i, i + 2), radix: 16)]);

void main() {
  final golden = (jsonDecode(File('test/fixtures/scales_pc_golden.json').readAsStringSync()) as List).cast<Map<String, dynamic>>();
  final rls = (jsonDecode(File('test/fixtures/rongta_udp_rls1000.json').readAsStringSync()) as Map).cast<String, String>();

  DahuaTmPlu pluOf(Map<String, dynamic> g) => DahuaTmPlu(
    pluNumber: g['plu'] as int,
    productCode: g['code'] as int,
    price: (g['price'] as num).toDouble(),
    weighMode: DahuaTmWeighMode.values[g['mode'] as int],
    shelfLifeDays: g['shelf'] as int,
    barcodePrefix: g['prefix'] as int,
    tareKg: (g['tare'] as num).toDouble(),
    labelNumber: g['label'] as int,
    name: g['name'] as String,
  );

  group('названия — как в кассе ПК', () {
    for (final g in golden.where((g) => g['kind'] == 'name')) {
      final name = g['name'] as String;
      test('«$name»', () {
        expect(hex(RongtaNameCodec.encodeBytes(name)), g['pairs'], reason: 'пары «!0V» Rongta');
        expect(RongtaNameCodec.encode(name), g['digits']);
        expect(hex(RongtaNameCodec.encodeCardBytes(name)), g['card'], reason: 'карточка UDP, Windows-1251');
        expect(DahuaTmProtocol.encodeName(name), g['dahua']);
        expect(hex(DahuaTmProtocol.nameBytes(name)), g['dahuaBytes']);
      });
    }
  });

  group('строки «!0V» и карточки — как в кассе ПК', () {
    final lines = golden.where((g) => g['kind'] == 'line').toList();
    test('эталонов достаточно', () => expect(lines.length, greaterThan(20)));
    for (final g in lines) {
      test('PLU ${g['plu']} «${g['name']}» знаков цены ${g['decimals']}', () {
        final p = pluOf(g);
        final d = g['decimals'] as int;
        expect(DahuaTmProtocol.validate(p, d), DahuaTmPluProblem.none);
        expect(DahuaTmProtocol.buildPluCommand(p, d), g['dahua']);
        expect(DahuaTmProtocol.buildPluCommand(p, d, codec: DahuaTmNameCodec.rongta), g['rongta']);
        expect(hex(RongtaUdpProtocol.buildRecord(RongtaUdpProtocol.fromDahua(p, d, 7))), g['record']);
      });
    }
    for (final g in golden.where((g) => g['kind'] == 'invalid')) {
      test('PLU ${g['plu']} при ${g['decimals']} знаках не проходит: ${g['problem']}', () {
        final src = golden.firstWhere((x) => x['kind'] == 'line' && x['plu'] == g['plu']);
        expect(g['problem'], 'PriceDoesNotFit');
        expect(DahuaTmProtocol.validate(pluOf(src), g['decimals'] as int), DahuaTmPluProblem.priceDoesNotFit);
      });
    }
  });

  group('цена в единицах весов — как decimal в кассе ПК', () {
    for (final g in golden.where((g) => g['kind'] == 'price')) {
      test('${g['text']}', () {
        final v = double.parse(g['text'] as String);
        expect(ScalePriceLimits.scaleDecimal(v, 0), g['d0']);
        expect(ScalePriceLimits.scaleDecimal(v, 1), g['d1']);
        expect(ScalePriceLimits.scaleDecimal(v, 2), g['d2']);
        expect(ScalePriceLimits.scaleDecimal(v, 3), g['d3']);
        expect(ScalePriceLimits.units(v, 2), g['u2']);
        expect(ScalePriceLimits.fits(v, ScalePriceLimits.dahuaMaxUnits, 2), g['fits2']);
      });
    }
  });

  test('пакеты «обновить PLU» и «подключиться» — как в кассе ПК', () {
    final pk = golden.firstWhere((g) => g['kind'] == 'packets');
    final plus = golden.where((g) => g['kind'] == 'line' && (g['decimals'] as int) == 2 && const [5, 4000, 11, 1, 2].contains(g['plu'])).map(pluOf).toList();
    // порядок как в генераторе кассы: PLU 5, 4000, 11, 1, 2
    final order = [5, 4000, 11, 1, 2];
    plus.sort((a, b) => order.indexOf(a.pluNumber).compareTo(order.indexOf(b.pluNumber)));
    final packets = RongtaUdpProtocol.buildUpdatePackets([for (final p in plus) RongtaUdpProtocol.fromDahua(p, 2, 7)]);
    expect(packets.length, pk['count']);
    expect([for (final p in packets) hex(p)], (pk['hex'] as List).cast<String>());
    for (final p in packets) {
      expect(RongtaUdpProtocol.checksumOk(p), isTrue);
    }
    final c = golden.firstWhere((g) => g['kind'] == 'connect');
    final ip = InternetAddress('192.168.1.87');
    expect(hex(RongtaUdpProtocol.buildConnect(ip, DateTime(2026, 12, 13, 14, 5, 9))), c['hex']);
    expect(hex(RongtaUdpProtocol.buildDisconnect(ip)), c['dis']);
  });

  group('пакеты RLS1000 (эталоны с диска весов Rongta)', () {
    final aaaa = Uint8List.fromList('AAAA'.codeUnits);
    RongtaUdpPlu base(int n, {int type = 2, int price = 12345, int unit = 4, int dept = 20, int shelf = 15, int code = -1, int lf = -1, int tare = 0, int packW = 0, int packType = 0, int packErr = 0, int m1 = 0, int m2 = 0, int rebate = 0, int account = 0, int nib = 0, Uint8List? name}) => RongtaUdpPlu(
      nameBytes: name ?? aaaa,
      lfCode: lf < 0 ? n : lf,
      code: code < 0 ? n : code,
      barcodeType: type,
      priceUnits: price,
      weightUnit: unit,
      department: dept,
      shelfLifeDays: shelf,
      tareGrams: tare,
      packWeightGrams: packW,
      packType: packType,
      packErrorPercent: packErr,
      message1: m1,
      message2: m2,
      rebate: rebate,
      account: account,
      unitHighNibble: nib,
    );

    test('все эталоны с верной суммой', () {
      for (final h in rls.values) {
        expect(RongtaUdpProtocol.checksumOk(fromHex(h)), isTrue);
      }
    });

    test('подключение и отключение 127.0.0.1 (BCD номера весов)', () {
      final ip = InternetAddress('127.0.0.1');
      expect(RongtaUdpProtocol.scaleId(ip), [0x33, 0x64, 0x70, 0x30]);
      expect(RongtaUdpProtocol.scaleId(InternetAddress('192.168.1.87')), [0x63, 0x58, 0x23, 0x32]); // весы владельца
      expect(hex(RongtaUdpProtocol.buildConnect(ip, DateTime(2026, 11, 13, 0, 35, 58))), rls['Connect_20261113_003558']);
      expect(hex(RongtaUdpProtocol.buildDisconnect(ip)), rls['Disconnect']);
    });

    test('типы штрихкода 07, 17, 02 — байт 42 карточки двоичный', () {
      final packets = RongtaUdpProtocol.buildUpdatePackets([base(1, type: 7), base(2, type: 17), base(3, type: 2, price: 99999)]);
      expect(packets.length, 1);
      expect(hex(packets[0]), rls['UpdateTypes07_17_02']);
      expect(packets[0][3 + 42], 7);
      expect(packets[0][3 + 64 + 42], 0x11);
      expect(packets[0][3 + 128 + 42], 2);
    });

    test('страница «скачать PLU» — та же раскладка карточки', () {
      final data = <int>[];
      for (final p in [
        base(1),
        base(2, type: 7),
        base(3, type: 17),
        base(4, name: Uint8List.fromList('BBBBCC'.codeUnits), code: 4444, dept: 21, price: 54321),
      ]) {
        data.addAll(RongtaUdpProtocol.buildRecord(p));
      }
      expect(hex(RongtaUdpProtocol.buildPacket(0x01, 0x0200, data)), rls['DownloadPage0200']);
    });

    test('позиции полей, первая серия (20 карточек в 5 пакетах)', () {
      final cards = [
        base(1), base(2), base(3, packType: 1), base(4), base(5, packErr: 3), //
        base(6, m1: 5), base(7, m2: 6), base(8), base(9, rebate: 2), base(10, account: 3),
        base(11, nib: 4), base(12), base(13), base(14, unit: 1), base(15),
        base(16, code: 1234567890), base(17, lf: 999999), base(18, shelf: 365), base(19, price: 99999999), base(20, dept: 99),
      ];
      final packets = RongtaUdpProtocol.buildUpdatePackets(cards);
      expect(packets.length, 5);
      for (var i = 0; i < 5; i++) {
        expect(hex(packets[i]), rls['UpdateVar1_$i'], reason: 'пакет $i');
      }
    });

    test('позиции полей, вторая серия (кроме кириллицы карточки 13)', () {
      final cards = [
        base(1), base(2), base(3, tare: 123000), base(4), base(5), //
        base(6, packW: 250000), base(7, packType: 2), base(8, packType: 1), base(9), base(10, nib: 15),
        base(11), base(12), base(13), base(14, name: Uint8List.fromList('1234567890123456789012345678901234567890'.codeUnits)), base(15, type: 99),
        base(16, unit: 2), base(17, unit: 3), base(18, unit: 5), base(19, unit: 6), base(20, unit: 7),
      ];
      final packets = RongtaUdpProtocol.buildUpdatePackets(cards);
      for (var p = 0; p < 5; p++) {
        final want = fromHex(rls['UpdateVar2_$p']!);
        for (var slot = 0; slot < 4; slot++) {
          final start = 3 + slot * 64;
          // карточка 13 — кириллица из TXP, RLS1000 испортила её своей кодовой страницей: сверяем только поля после имени
          final from = p * 4 + slot == 12 ? start + 36 : start;
          expect(packets[p].sublist(from, start + 64), want.sublist(from, start + 64), reason: 'пакет $p, слот $slot');
        }
      }
    });

    test('цена 0 и неверные пределы', () {
      expect(() => RongtaUdpProtocol.buildRecord(base(1, price: 100000000)), throwsRangeError);
      expect(() => RongtaUdpProtocol.buildRecord(base(1, lf: 1000000)), throwsRangeError);
    });
  });

  group('карточка из записи «!0V»', () {
    test('ячейка → LF, код → код, штучный → единица 9', () {
      final weighed = RongtaUdpProtocol.fromDahua(const DahuaTmPlu(pluNumber: 4000, productCode: 9999, price: 1000, name: 'ТЕСТ ШК 07', barcodePrefix: 20, shelfLifeDays: 3), 2, 7);
      expect(weighed.lfCode, 4000);
      expect(weighed.code, 9999);
      expect(weighed.priceUnits, 100000);
      expect(weighed.weightUnit, RongtaUdpProtocol.unitKg);
      expect(weighed.nameBytes, RongtaNameCodec.encodeCardBytes('ТЕСТ ШК 07'));
      final record = RongtaUdpProtocol.buildRecord(weighed);
      expect(record.sublist(36, 39), [0x00, 0x40, 0x00]); // LF 004000
      expect(record[41], 0x20);
      expect(record[42], 7);
      expect(record.sublist(43, 47), [0x00, 0x10, 0x00, 0x00]); // 1000,00 сом при 2 знаках
      expect(record.sublist(59, 64), [0x00, 0x00, 0x00, 0x99, 0x99]);
      final piece = RongtaUdpProtocol.fromDahua(const DahuaTmPlu(pluNumber: 5, productCode: 5, price: 10, weighMode: DahuaTmWeighMode.piece, name: 'x'), 2, 7);
      expect(piece.weightUnit, RongtaUdpProtocol.unitPiece);
    });

    test('длинное название режется по 36 байт', () {
      final plu = RongtaUdpProtocol.fromDahua(DahuaTmPlu(pluNumber: 1, productCode: 1, price: 1, name: 'Ш' * 40), 2, 7);
      final record = RongtaUdpProtocol.buildRecord(plu);
      expect(record.sublist(0, 36), plu.nameBytes.sublist(0, 36));
      expect(record[36], 0x00);
    });

    test('«Мясо Барана (мякоть)»: обычный Windows-1251, пробел 0x20, скобки 0x28/0x29 (этикетка владельца 13.11)', () {
      final bytes = RongtaNameCodec.encodeCardBytes('Мясо Барана (мякоть)');
      expect(bytes, cp1251Encode('Мясо Барана (мякоть)'));
      expect(bytes, isNot(contains(0xA1)));
      expect(bytes, isNot(contains(0xA3)));
      expect(RongtaNameCodec.encodeCardBytes('Курага сушёная я').last, cp1251Encode('Я')[0]);
      expect(RongtaNameCodec.encodeCardBytes('А' * 50).length, 36);
    });
  });

  test('эталон «PLU Demo» №1 из mscale.exe', () {
    const demo = DahuaTmPlu(pluNumber: 1, productCode: 228100, price: 11, shelfLifeDays: 8, barcodePrefix: 3, name: 'test1');
    expect(DahuaTmProtocol.buildPluCommand(demo, 0, nameTerminator: false).trimRight(), DahuaTmProtocol.exeDemoLine1);
    expect(DahuaTmProtocol.fixedPartLength, 73);
  });

  test('ответы весов: полный ответ, короткий, конец данных', () {
    expect(DahuaTmProtocol.findReplyEnd(ascii('0v0001A\r\n\x03')), 10);
    expect(DahuaTmProtocol.findReplyEnd(ascii('abc')), -1);
    expect(DahuaTmProtocol.classifyReply('ok123\r\n\x03'), DahuaTmReplyKind.ack);
    expect(DahuaTmProtocol.classifyReply('ok\r\n\x03'), DahuaTmReplyKind.tooShort);
    expect(DahuaTmProtocol.classifyReply('partial'), DahuaTmReplyKind.incomplete);
    expect(DahuaTmProtocol.classifyReply('0eacxx\r\n\x03'), DahuaTmReplyKind.ack);
    expect(DahuaTmProtocol.classifyReply('0e0001ac\r\n\x03'), DahuaTmReplyKind.endOfData);
  });

  test('чтение PLU — «!0U0001A»', () => expect(DahuaTmProtocol.buildReadPluCommand(1), '!0U0001A\r\n'));
}

List<int> ascii(String s) => s.codeUnits;
