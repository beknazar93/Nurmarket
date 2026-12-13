import 'dart:async';
import 'dart:convert';
import 'dart:io';
import 'dart:typed_data';

import 'package:flutter_test/flutter_test.dart';
import 'package:nurmarket/core/scales/massak.dart';
import 'package:nurmarket/core/scales/scale_log.dart';

// 2026-12-13 (режим кассы для терминалов, пакет Г, все марки): весы Масса-К — БАЙТ В БАЙТ с кассой ПК (MassaKProtocol.cs). Эталоны
// test/fixtures/scales_massak_golden.json сняты самим кодом кассы (MassaKProtocol.cs + RongtaTransliterator.cs, отдельная консоль вне репозитория) на тех же
// входах. Обмен проверяется на «ловушке-весах» на localhost (127.0.0.1); настоящие весы в тестах не затрагиваются.

String hex(List<int> b) => b.map((x) => x.toRadixString(16).padLeft(2, '0')).join();
Uint8List fromHex(String h) {
  final s = h.replaceAll(' ', '');
  return Uint8List.fromList([for (var i = 0; i < s.length; i += 2) int.parse(s.substring(i, i + 2), radix: 16)]);
}

MassaKGoodsProblem problemOf(String name) => MassaKGoodsProblem.values.byName('${name[0].toLowerCase()}${name.substring(1)}');
MassaKParseState stateOf(String name) => MassaKParseState.values.byName('${name[0].toLowerCase()}${name.substring(1)}');

/// Весы-«ловушка»: принимает кадры, записывает команды, отвечает как велит [onFrame].
class FakeScale {
  final ServerSocket server;
  final List<int> commands = [];
  final List<List<int>> rawFrames = [];
  Socket? client;

  /// Ответ на кадр: список кадров ответа (пусто — тишина). [index] — порядковый номер кадра на этом соединении с 0.
  FutureOr<List<List<int>>> Function(MassaKFrame f, int index, Socket socket) onFrame = defaultReply;

  FakeScale._(this.server) {
    server.listen((s) {
      client = s;
      final buf = <int>[];
      var index = 0;
      s.listen((d) async {
        buf.addAll(d);
        while (true) {
          final p = MassaKProtocol.tryParse(buf);
          if (p.state == MassaKParseState.needMore) break;
          final used = p.consumed.clamp(0, buf.length);
          final raw = buf.sublist(0, used);
          buf.removeRange(0, used);
          final f = p.frame;
          if (f == null) continue;
          commands.add(f.command);
          rawFrames.add(raw);
          final replies = await onFrame(f, index++, s);
          for (final r in replies) {
            try {
              s.add(r);
              await s.flush();
            } catch (_) {}
          }
        }
      }, onError: (_) {}, onDone: () {});
    });
  }

  static Future<FakeScale> start() async => FakeScale._(await ServerSocket.bind(InternetAddress.loopbackIPv4, 0));
  int get port => server.port;
  Future<void> close() async {
    client?.destroy();
    await server.close();
  }

  static List<List<int>> defaultReply(MassaKFrame f, int index, Socket s) => switch (f.command) {
    0x90 => [MassaKProtocol.buildFrame(0x50, [0xFB, 0x00, 0x4E, 0x22])],
    0x80 => [MassaKProtocol.buildFrame(0x40, [0x10, 0, 0, 0])],
    0xA0 => [MassaKProtocol.buildFrame(0x10, [0xE8, 0x03, 0, 0, 1, 1])],
    0x91 => [MassaKProtocol.buildFrame(0x51)],
    0x82 => [MassaKProtocol.buildFrame(0x42, f.data.sublist(0, 5))],
    _ => [MassaKProtocol.buildFrame(0xF0)],
  };
}

MassaKScaleService service(FakeScale s, {int retries = 1}) =>
    MassaKScaleService.tryCreate('127.0.0.1', port: s.port, replyTimeout: const Duration(milliseconds: 300), retries: retries)!;

MassaKGoods goodsOf(int id, [String name = 'Сыр']) => MassaKGoods(id: id, code: '$id', price: 10, name: name);

void main() {
  final golden = (jsonDecode(File('test/fixtures/scales_massak_golden.json').readAsStringSync()) as Map).cast<String, dynamic>();
  List<Map<String, dynamic>> list(String k) => (golden[k] as List).cast<Map<String, dynamic>>();

  group('записи и кадры — как в кассе ПК', () {
    final records = list('records');
    test('эталонов достаточно', () => expect(records.length, greaterThan(15)));
    for (var i = 0; i < records.length; i++) {
      final g = records[i];
      test('товар ${g['id']} «${(g['name'] as String).length > 20 ? (g['name'] as String).substring(0, 20) : g['name']}» (латиница ${g['latin']}) #$i', () {
        final item = MassaKGoods(
          id: g['id'] as int,
          code: g['code'] as String,
          price: double.parse(g['price'] as String),
          piece: g['piece'] as bool,
          name: g['name'] as String,
          ingredients: g['ingredients'] as String,
          unit: g['unit'] as String,
          tareGrams: g['tare'] as int,
          barcodePrefix: g['prefix'] as int,
          shelfLifeMinutes: g['shelf'] as int,
        );
        final latin = g['latin'] as bool;
        final plu = g['plu'] as int;
        expect(hex(MassaKProtocol.buildGoodsRecord(item, latinText: latin)), g['record'], reason: 'запись товара');
        expect(hex(MassaKProtocol.buildPluRecord(item.id, plu, item.id, unit: item.piece ? item.unit : '')), g['pluRecord']);
        final (gf, pf) = MassaKProtocol.buildUpsertFrames(item, plu, latinText: latin);
        expect(hex(gf), g['goodsFrame']);
        expect(hex(pf), g['pluFrame']);
        expect(MassaKProtocol.validate(item), problemOf(g['problem'] as String));
        expect(MassaKProtocol.priceUnits(item.price), g['units']);
      });
    }
  });

  group('проверка товара — как в кассе ПК', () {
    for (final g in list('validate')) {
      test('id ${g['id']} код «${g['code']}» цена ${g['price']} имя «${g['name']}» префикс ${g['prefix']}', () {
        final item = MassaKGoods(id: g['id'] as int, code: g['code'] as String, price: double.parse(g['price'] as String), name: g['name'] as String, barcodePrefix: g['prefix'] as int);
        expect(MassaKProtocol.validate(item), problemOf(g['problem'] as String));
        expect(MassaKProtocol.priceUnits(item.price), g['units']);
      });
    }
  });

  group('тексты — как в кассе ПК', () {
    for (final t in list('texts')) {
      final text = t['text'] as String;
      test('«${text.length > 25 ? text.substring(0, 25) : text}»', () {
        if (text.length < 100) {
          expect(MassaKProtocol.cleanText(text, 50), t['clean50']);
          expect(MassaKProtocol.cleanText(text, 5), t['clean5']);
          expect(hex(MassaKProtocol.encodeText(text, latin: false)), t['cp1251']);
          expect(hex(MassaKProtocol.encodeText(text, latin: true)), t['latin']);
        } else {
          final cleaned = MassaKProtocol.cleanText(text, 250);
          expect(cleaned, t['clean50']);
          expect(hex(MassaKProtocol.encodeText(cleaned, latin: false)), t['cp1251']);
          expect(hex(MassaKProtocol.encodeText(cleaned, latin: true)), t['latin']);
        }
      });
    }
  });

  group('кадры и CRC — как в кассе ПК и в документе производителя', () {
    test('десять кадров из «Подключения к компьютеру»', () {
      final frames = list('frames');
      expect(frames.length, 10);
      for (final f in frames) {
        final bytes = fromHex(f['hex'] as String);
        final p = MassaKProtocol.tryParse(bytes);
        expect(p.state, MassaKParseState.ok, reason: f['hex'] as String);
        expect(p.consumed, bytes.length);
        expect(p.frame!.command, f['command']);
        expect(hex(p.frame!.data), f['data']);
        expect(hex(MassaKProtocol.buildFrame(p.frame!.command, p.frame!.data)), f['hex'], reason: 'сборка = эталон');
        expect(hex(MassaKProtocol.buildFrame(p.frame!.command, p.frame!.data)), f['rebuilt']);
        expect(MassaKProtocol.crc16(bytes.sublist(5, bytes.length - 2)), f['crc']);
      }
    });
    for (final b in list('broken')) {
      test('разбор «${b['hex']}»', () {
        final p = MassaKProtocol.tryParse(fromHex(b['hex'] as String));
        expect(p.state, stateOf(b['state'] as String));
        expect(p.consumed, b['consumed']);
        expect(p.frame?.command ?? -1, b['command']);
        expect(hex(p.frame?.data ?? const []), b['data']);
      });
    }
    for (final w in list('weights')) {
      test('масса ${w['data']}', () {
        final r = MassaKProtocol.parseWeight(MassaKFrame(MassaKProtocol.cmdAckWeight, fromHex(w['data'] as String)));
        expect(r?.kg, (w['kg'] as num?)?.toDouble());
        expect(r?.stable, w['stable']);
      });
    }
    test('команды чтения, режим обмена, DFILE', () {
      final o = (golden['other'] as Map).cast<String, String>();
      expect(hex(MassaKProtocol.buildGetDeviceId()), o['getDeviceId']);
      expect(hex(MassaKProtocol.buildGetStatus()), o['getStatus']);
      expect(hex(MassaKProtocol.buildGetWeight()), o['getWeight']);
      expect(hex(MassaKProtocol.buildSetWorkMode()), o['setWorkMode']);
      expect(hex(MassaKProtocol.buildDfile(101, 1, 1, [1, 2, 3])), o['dfile']);
      expect(hex(MassaKProtocol.buildDfile(105, 1, 1, const [])), o['dfileEmpty']);
      expect(hex(MassaKProtocol.buildFrame(0x42, [101, 1, 0, 1, 0])), o['frame0x42']);
      expect(() => MassaKProtocol.buildDfile(101, 1, 1, Uint8List(1025)), throwsArgumentError);
    });
    test('ответ принят только с тем же FileType', () {
      expect(MassaKProtocol.isDfileAck(MassaKFrame(0x42, Uint8List.fromList([101, 1, 0, 1, 0])), 101), isTrue);
      expect(MassaKProtocol.isDfileAck(MassaKFrame(0x42, Uint8List.fromList([105, 1, 0, 1, 0])), 101), isFalse);
      expect(MassaKProtocol.isDfileAck(MassaKFrame(0x43, Uint8List.fromList([101, 0, 0, 0, 0])), 101), isFalse);
    });
    test('слишком длинная запись (состав 1500 знаков) не помещается в одну часть — ошибка, а не обрезка', () {
      final g = MassaKGoods(id: 1, code: '1', price: 1, name: 'Сыр', ingredients: 'м' * 1500);
      expect(() => MassaKProtocol.buildUpsertFrames(g, 1), throwsArgumentError);
    });
  });

  group('безопасность: стирания нет', () {
    test('ни один кадр, который строит код, не имеет команды 0x81 (стирание файлов)', () {
      final frames = <Uint8List>[
        MassaKProtocol.buildGetDeviceId(),
        MassaKProtocol.buildGetStatus(),
        MassaKProtocol.buildGetWeight(),
        MassaKProtocol.buildSetWorkMode(),
        for (final g in list('records')) ...[
          MassaKProtocol.buildUpsertFrames(MassaKGoods(id: g['id'] as int, code: g['code'] as String, price: 1, name: 'x'), 1).$1,
          MassaKProtocol.buildUpsertFrames(MassaKGoods(id: g['id'] as int, code: g['code'] as String, price: 1, name: 'x'), 1).$2,
        ],
      ];
      for (final f in frames) {
        expect(f[5], isNot(0x81));
      }
    });
    test('файловые типы одиночных записей — 101 и 105 (целые файлы не грузятся)', () {
      final (g, p) = MassaKProtocol.buildUpsertFrames(goodsOf(7), 7);
      expect(MassaKProtocol.tryParse(g).frame!.data[0], 101);
      expect(MassaKProtocol.tryParse(p).frame!.data[0], 105);
    });
  });

  group('обмен на «ловушке-весах»', () {
    late FakeScale scale;
    setUp(() async {
      ScaleExchangeLog.clear();
      scale = await FakeScale.start();
    });
    tearDown(() async => scale.close());

    test('проверка связи читает серийный номер, состояние файлов и массу — и ничего не пишет', () async {
      final r = await service(scale).check();
      expect(r.ok, isTrue);
      expect(r.serial, 0x224E00FB);
      expect(r.fileMask, 0x10);
      expect(r.weightKg, 1.0);
      expect(r.weightStable, isTrue);
      expect(scale.commands, everyElement(anyOf(0x90, 0x80, 0xA0)));
      expect(scale.commands, isNot(contains(0x82)));
      expect(scale.commands, isNot(contains(0x81)));
      expect(scale.commands, isNot(contains(0x91)));
    });

    test('весы отвечают «неизвестная команда» на всё — результат nack', () async {
      scale.onFrame = (f, i, s) => [MassaKProtocol.buildFrame(0xF0)];
      final r = await service(scale).check();
      expect(r.error, MassaKError.nack);
      expect(scale.commands, everyElement(anyOf(0x90, 0x80, 0xA0)));
    });

    test('никто не слушает порт — connectFailed', () async {
      final probe = await ServerSocket.bind(InternetAddress.loopbackIPv4, 0);
      final port = probe.port;
      await probe.close();
      final r = await MassaKScaleService.tryCreate('127.0.0.1', port: port, replyTimeout: const Duration(milliseconds: 300), retries: 0)!.check();
      expect(r.error, MassaKError.connectFailed);
      final u = await MassaKScaleService.tryCreate('127.0.0.1', port: port, replyTimeout: const Duration(milliseconds: 300), retries: 0)!.upload([(goodsOf(1), 1)]);
      expect(u.error, MassaKError.connectFailed);
      expect(u.accepted, 0);
    });

    test('весы молчат — проверка связи: noReply', () async {
      scale.onFrame = (f, i, s) => const [];
      final r = await service(scale, retries: 1).check();
      expect(r.error, MassaKError.noReply);
    });

    test('адрес не IPv4 — сервиса нет', () {
      expect(MassaKScaleService.tryCreate('', port: 5001), isNull);
      expect(MassaKScaleService.tryCreate('abc', port: 5001), isNull);
      expect(MassaKScaleService.tryCreate('::1', port: 5001), isNull);
      expect(MassaKScaleService.tryCreate(' 192.168.0.5 ')!.host, '192.168.0.5');
    });

    test('загрузка: режим обмена, затем по две записи на товар; «принят» после ответа на обе', () async {
      final accepted = <int>[];
      final r = await service(scale).upload([(goodsOf(7), 7), (goodsOf(8, 'Колбаса'), 8)], onAccepted: accepted.add);
      expect(r.ok, isTrue);
      expect(r.accepted, 2);
      expect(r.total, 2);
      expect(accepted, [0, 1]);
      expect(scale.commands, [0x91, 0x82, 0x82, 0x82, 0x82]);
      expect(scale.commands, isNot(contains(0x81)));
      final types = [for (final raw in scale.rawFrames) MassaKProtocol.tryParse(raw).frame!].where((f) => f.command == 0x82).map((f) => f.data[0]).toList();
      expect(types, [101, 105, 101, 105]);
    });

    test('весы отказали на записи PLU — rejected, товар назван, «принят» не ставится', () async {
      scale.onFrame = (f, i, s) => f.command == 0x82 && f.data[0] == 105 ? [MassaKProtocol.buildFrame(0x43, [105, 0, 0, 0, 0])] : FakeScale.defaultReply(f, i, s);
      final accepted = <int>[];
      final r = await service(scale).upload([(goodsOf(7), 7)], onAccepted: accepted.add);
      expect(r.error, MassaKError.rejected);
      expect(r.failedId, 7);
      expect(r.accepted, 0);
      expect(accepted, isEmpty);
    });

    test('остановка на первом неподтверждённом: второй товар отказан — первый принят, третий не отправлялся', () async {
      scale.onFrame = (f, i, s) => f.command == 0x82 && f.data[0] == 101 && _idOf(f) == 8 ? [MassaKProtocol.buildFrame(0x43, [101, 0, 0, 0, 0])] : FakeScale.defaultReply(f, i, s);
      final accepted = <int>[];
      final r = await service(scale).upload([(goodsOf(7), 7), (goodsOf(8), 8), (goodsOf(9), 9)], onAccepted: accepted.add);
      expect(r.error, MassaKError.rejected);
      expect(r.accepted, 1);
      expect(r.failedId, 8);
      expect(accepted, [0]);
      expect(scale.commands.where((c) => c == 0x82).length, 3, reason: 'товар 7 (две записи) и товар 8 (одна), товар 9 не отправлялся');
    });

    test('обрыв соединения посреди загрузки: принятые остаются принятыми, остальные нет', () async {
      var goodsSeen = 0;
      scale.onFrame = (f, i, s) {
        if (f.command == 0x82 && f.data[0] == 101) {
          goodsSeen++;
          if (goodsSeen == 2) {
            s.destroy();
            return const [];
          }
        }
        return FakeScale.defaultReply(f, i, s);
      };
      final accepted = <int>[];
      final r = await service(scale).upload([(goodsOf(7), 7), (goodsOf(8), 8)], onAccepted: accepted.add);
      expect(r.ok, isFalse);
      expect(r.error, MassaKError.noReply);
      expect(r.accepted, 1);
      expect(accepted, [0]);
    });

    test('тишина на первой записи, ответ на повтор — товар принят', () async {
      var goodsSeen = 0;
      scale.onFrame = (f, i, s) {
        if (f.command == 0x82 && f.data[0] == 101 && goodsSeen++ == 0) return const [];
        return FakeScale.defaultReply(f, i, s);
      };
      final r = await service(scale, retries: 2).upload([(goodsOf(7), 7)]);
      expect(r.ok, isTrue);
      expect(r.accepted, 1);
      expect(scale.commands.where((c) => c == 0x82).length, 3, reason: 'товар отправлен дважды (повтор) + запись PLU');
      expect(ScaleExchangeLog.text(), contains('повтор'));
    });

    test('NACK на запись товара — повтор того же кадра; пока NACK, товар не принят', () async {
      scale.onFrame = (f, i, s) => f.command == 0x82 ? [MassaKProtocol.buildFrame(0xF0)] : FakeScale.defaultReply(f, i, s);
      final r = await service(scale, retries: 2).upload([(goodsOf(7), 7)]);
      expect(r.error, MassaKError.noReply);
      expect(r.accepted, 0);
      expect(scale.commands.where((c) => c == 0x82).length, 3);
    });

    test('NACK на режим обмена (весы серии SL) — загрузка идёт дальше', () async {
      scale.onFrame = (f, i, s) => f.command == 0x91 ? [MassaKProtocol.buildFrame(0xF0)] : FakeScale.defaultReply(f, i, s);
      final r = await service(scale).upload([(goodsOf(7), 7)]);
      expect(r.ok, isTrue);
    });

    test('отказ режима обмена (0x54) — загрузка не начинается', () async {
      scale.onFrame = (f, i, s) => f.command == 0x91 ? [MassaKProtocol.buildFrame(0x54)] : FakeScale.defaultReply(f, i, s);
      final r = await service(scale).upload([(goodsOf(7), 7)]);
      expect(r.error, MassaKError.rejected);
      expect(r.accepted, 0);
      expect(scale.commands, [0x91]);
    });

    test('ответ с неверной CRC игнорируется (как тишина) — повтор и верный ответ принимается', () async {
      var goodsSeen = 0;
      scale.onFrame = (f, i, s) {
        if (f.command == 0x82 && f.data[0] == 101 && goodsSeen++ == 0) {
          final bad = MassaKProtocol.buildFrame(0x42, f.data.sublist(0, 5));
          bad[bad.length - 1] ^= 0xFF;
          return [bad];
        }
        return FakeScale.defaultReply(f, i, s);
      };
      final r = await service(scale, retries: 2).upload([(goodsOf(7), 7)]);
      expect(r.ok, isTrue);
      expect(scale.commands.where((c) => c == 0x82).length, 3);
    });

    test('ответ на чужой FileType (не тот файл) — не «принят»', () async {
      scale.onFrame = (f, i, s) => f.command == 0x82 ? [MassaKProtocol.buildFrame(0x42, [105, 1, 0, 1, 0])] : FakeScale.defaultReply(f, i, s);
      final accepted = <int>[];
      final r = await service(scale).upload([(goodsOf(7), 7)], onAccepted: accepted.add);
      expect(r.error, MassaKError.rejected);
      expect(accepted, isEmpty);
    });

    test('«Остановить»: после первого товара отправка прекращается, остальные не уходят', () async {
      final cancel = ScaleCancel();
      final accepted = <int>[];
      final r = await service(scale).upload(
        [(goodsOf(7), 7), (goodsOf(8), 8), (goodsOf(9), 9)],
        cancel: cancel,
        onAccepted: (i) {
          accepted.add(i);
          cancel.cancel();
        },
      );
      expect(r.error, MassaKError.cancelled);
      expect(r.accepted, 1);
      expect(accepted, [0]);
      expect(scale.commands, [0x91, 0x82, 0x82]);
    });

    test('пустой список — ничего не отправляется и соединения нет', () async {
      final r = await service(scale).upload(const []);
      expect(r.ok, isTrue);
      expect(scale.commands, isEmpty);
    });

    test('за всё время обмена ни одной команды стирания 0x81', () async {
      await service(scale).check();
      await service(scale).upload([(goodsOf(7), 7)]);
      expect(scale.commands, isNot(contains(0x81)));
      for (final raw in scale.rawFrames) {
        expect(raw[5], isNot(0x81));
      }
    });
  });
}

/// ID товара из записи DFILE (первые 4 байта данных записи после 7 байт заголовка части).
int _idOf(MassaKFrame f) => f.data[7] | (f.data[8] << 8) | (f.data[9] << 16) | (f.data[10] << 24);
