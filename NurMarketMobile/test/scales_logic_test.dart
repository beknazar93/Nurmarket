import 'dart:async';
import 'dart:io';
import 'dart:typed_data';

import 'package:drift/native.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:nurmarket/core/api/session_store.dart';
import 'package:nurmarket/core/db/database.dart';
import 'package:nurmarket/core/mode/plan_info.dart';
import 'package:nurmarket/core/modules/func_modules.dart';
import 'package:nurmarket/core/scales/dahua_tm.dart';
import 'package:nurmarket/core/scales/plu_planner.dart';
import 'package:nurmarket/core/scales/rongta_udp.dart';
import 'package:nurmarket/core/scales/scale_check.dart';
import 'package:nurmarket/core/scales/scale_label_check.dart';
import 'package:nurmarket/core/scales/scale_log.dart';
import 'package:nurmarket/core/scales/scale_net_scan.dart';
import 'package:nurmarket/core/scales/scale_price_limits.dart';
import 'package:nurmarket/core/scales/scale_sender.dart';
import 'package:nurmarket/core/scales/scale_store.dart';
import 'package:nurmarket/core/scales/scales_gate.dart';
import 'package:nurmarket/features/scan/barcode_lookup.dart';

// 2026-12-13 (режим кассы для терминалов, пакет Г «Весы по сети»): правила PLU, проверка перед отправкой, правило тарифа, поиск в сети, отправка и проверка
// связи на ЗАГЛУШКАХ (TCP и UDP на localhost). На настоящие весы в этих тестах ничего не уходит.

/// Заглушка TM-30F / Rongta на порту «!0V»: на каждую строку отвечает полным ответом; можно замолчать после N строк или закрыть соединение.
class FakeTmScale {
  late final ServerSocket server;
  final List<String> lines = [];
  int answerFirst;
  bool closeAfterAnswers;
  FakeTmScale({this.answerFirst = 1 << 30, this.closeAfterAnswers = false});

  static Future<FakeTmScale> start({int answerFirst = 1 << 30, bool closeAfterAnswers = false}) async {
    final f = FakeTmScale(answerFirst: answerFirst, closeAfterAnswers: closeAfterAnswers);
    f.server = await ServerSocket.bind(InternetAddress.loopbackIPv4, 0);
    f.server.listen((s) {
      final buf = StringBuffer();
      s.listen((data) {
        buf.write(String.fromCharCodes(data));
        final text = buf.toString();
        final parts = text.split('\r\n');
        buf
          ..clear()
          ..write(parts.last);
        for (final line in parts.take(parts.length - 1)) {
          f.lines.add('$line\r\n');
          if (f.lines.length <= f.answerFirst) {
            s.add('ok${line.length > 8 ? line.substring(0, 8) : line}\r\n\x03'.codeUnits);
            if (f.closeAfterAnswers && f.lines.length == f.answerFirst) {
              Timer(const Duration(milliseconds: 30), s.destroy);
            }
          }
        }
      }, onError: (Object _) {});
    });
    return f;
  }

  int get port => server.port;
  Future<void> stop() => server.close();
}

/// Заглушка UDP 5001: отвечает 0x02 (или 0x55 / молчит) по очереди.
class FakeRongtaUdp {
  late final RawDatagramSocket socket;
  final List<Uint8List> received = [];
  final List<int?> replies; // null — молчать
  int _i = 0;
  FakeRongtaUdp(this.replies);

  static Future<FakeRongtaUdp> start(List<int?> replies) async {
    final f = FakeRongtaUdp(replies);
    f.socket = await RawDatagramSocket.bind(InternetAddress.loopbackIPv4, 0);
    f.socket.listen((e) {
      if (e == RawSocketEvent.read) {
        Datagram? d;
        while ((d = f.socket.receive()) != null) {
          f.received.add(Uint8List.fromList(d!.data));
          final r = f._i < f.replies.length ? f.replies[f._i] : 0x02;
          f._i++;
          if (r != null) f.socket.send([r], d.address, d.port);
        }
      }
    });
    return f;
  }

  int get port => socket.port;
  void stop() => socket.close();
}

ScaleProduct prod(String id, String name, double price, {bool weighed = true, int? plu}) => ScaleProduct(id: id, name: name, price: price, weighed: weighed, plu: plu);

ScaleProfile profile(ScaleBrand brand, int port, {Map<String, ScaleSentPlu> sent = const {}}) =>
    ScaleProfile(id: 'p1', name: 'Весы 1', brand: brand, ip: '127.0.0.1', port: port, sent: sent);

DahuaTmScaleService tmService(int port, DahuaTmNameCodec codec) => DahuaTmScaleService('127.0.0.1', port: port, replyTimeoutMs: 500, retries: 1, nameCodec: codec, connectPause: Duration.zero);

void main() {
  group('номера PLU (ScalePluPlanner)', () {
    test('новому товару — наименьший свободный номер, занятые не трогаются', () {
      final r = ScalePluPlanner.assignMissing(['a', 'b', 'c'], {1, 2, 4});
      expect(r, {'a': 3, 'b': 5, 'c': 6});
    });

    test('места в таблице нет — товар остаётся без номера', () {
      final r = ScalePluPlanner.assignMissing(['a', 'b', 'c'], {1, 2}, max: 4);
      expect(r, {'a': 3, 'b': 4});
    });

    test('сменился номер ячейки — товар «переехал», старая ячейка не стирается', () {
      final last = {'a': const ScaleSentPlu(plu: 5, name: 'Яблоки', sig: 's', at: 1), 'b': const ScaleSentPlu(plu: 7, name: 'Груши', sig: 's', at: 1)};
      final moves = ScalePluPlanner.planMoves(last, {'a': 9, 'b': 7, 'c': 11});
      expect(moves.length, 1);
      expect((moves.first.productId, moves.first.from, moves.first.to), ('a', 5, 9));
    });

    test('отпечаток меняется от названия, цены, единицы и PLU', () {
      final base = prod('a', 'Яблоки', 120.5, plu: 5);
      final sig = ScalePluPlanner.signature(base, 5, 2);
      expect(ScalePluPlanner.signature(base, 5, 2), sig);
      expect(ScalePluPlanner.signature(prod('a', 'Яблоки красные', 120.5, plu: 5), 5, 2), isNot(sig));
      expect(ScalePluPlanner.signature(prod('a', 'Яблоки', 121, plu: 5), 5, 2), isNot(sig));
      expect(ScalePluPlanner.signature(prod('a', 'Яблоки', 120.5, weighed: false, plu: 5), 5, 2), isNot(sig));
      expect(ScalePluPlanner.signature(base, 6, 2), isNot(sig));
    });
  });

  group('проверка перед отправкой (ScalePreflight)', () {
    List<ScalePreflightKind> kinds(List<ScalePreflightIssue> l) => [for (final i in l) i.kind];

    test('нет PLU, PLU больше таблицы, цена 0, цена выше поля, один PLU у двух', () {
      final issues = ScalePreflight.check([
        prod('a', 'Без PLU', 10),
        prod('b', 'Большой PLU', 10, plu: 4001),
        prod('c', 'Бесплатный', 0, plu: 3),
        prod('d', 'Дорогой', 12500, plu: 4),
        prod('e', 'Первый', 50, plu: 9),
        prod('f', 'Второй', 60, plu: 9),
      ]);
      expect(kinds(issues), containsAll([ScalePreflightKind.noPlu, ScalePreflightKind.pluTooLong, ScalePreflightKind.priceZero, ScalePreflightKind.priceTooHigh, ScalePreflightKind.duplicatePlu]));
      expect(issues.where((i) => i.kind == ScalePreflightKind.duplicatePlu).length, 2);
      expect(issues.where((i) => i.productId == 'd').single.detail, contains('9'));
      expect(issues.every((i) => i.blocks), isTrue);
    });

    test('цена 9999,99 при двух знаках помещается, 10000 — нет; при нуле знаков 12500 помещается', () {
      expect(ScalePreflight.check([prod('a', 'А', 9999.99, plu: 1)]), isEmpty);
      expect(kinds(ScalePreflight.check([prod('a', 'А', 10000, plu: 1)])), [ScalePreflightKind.priceTooHigh]);
      expect(ScalePreflight.check([prod('a', 'А', 12500, plu: 1)], priceDecimals: 0), isEmpty);
    });

    test('кыргызская буква — предупреждение, не ошибка', () {
      final i = ScalePreflight.check([prod('a', 'Өрүк', 100, plu: 1)]);
      expect(kinds(i), [ScalePreflightKind.nameChars]);
      expect(i.single.blocks, isFalse);
      expect(ScalePreflight.hasUnprintable('Яблоки 1 кг?'), isFalse);
    });

    test('Rongta: штучный с «» в названии уйдёт ПУСТЫМ по «!0V» — не отправляется; весовой пишется карточкой UDP', () {
      final piece = ScalePreflight.check([prod('a', 'Сыр «Российский»', 100, weighed: false, plu: 1)], rongta: true);
      expect(kinds(piece), [ScalePreflightKind.nameRejected]);
      expect(piece.single.blocks, isTrue);
      expect(ScalePreflight.check([prod('a', 'Сыр «Российский»', 100, plu: 1)], rongta: true), isEmpty);
      expect(ScalePreflight.check([prod('a', 'Сыр «Российский»', 100, weighed: false, plu: 1)]), isEmpty); // у TM-30F имя байтами CP1251 — «» есть
    });

    test('больше таблицы весов — замечание ко всему списку', () {
      final rows = [for (var i = 0; i < 5; i++) prod('$i', 'Т$i', 10, plu: i + 1)];
      final i = ScalePreflight.check(rows, maxProducts: 4);
      expect(i.single.kind, ScalePreflightKind.overLimit);
      expect(i.single.productId, isNull);
      expect(i.single.blocks, isFalse);
    });
  });

  group('предел цены и перевод в единицы весов', () {
    test('9999,99 — потолок при двух знаках; ошибка двоичной дроби не съедает копейку', () {
      expect(ScalePriceLimits.formatMax(ScalePriceLimits.dahuaMaxUnits, 2), '9 999,99');
      expect(ScalePriceLimits.fits(9999.99, ScalePriceLimits.dahuaMaxUnits, 2), isTrue);
      expect(ScalePriceLimits.fits(10000, ScalePriceLimits.dahuaMaxUnits, 2), isFalse);
      expect(ScalePriceLimits.scaleDecimal(1.005, 2), 101); // double 1.00499999… — как decimal 1,005 в кассе
      expect(ScalePriceLimits.scaleDecimal(0.125, 2), 13);
      expect(ScalePriceLimits.scaleDecimal(-1.5, 0), -1);
    });
  });

  group('тариф и роль (ScalesGate)', () {
    FuncModulesSnapshot mods({bool enabled = false, double? monthly = 300, String? minApp}) => FuncModulesSnapshot.parse({
      'plan': 'start',
      'items': [
        {'id': 'labels_scales', 'enabled': enabled, 'monthly': monthly, 'min_app_version': minApp},
      ],
    })!;
    const start = PlanInfo(code: 'start', present: true);
    const standard = PlanInfo(code: 'standard', present: true);
    const mini = PlanInfo(code: 'mini', present: true);
    final owner = Session(email: 'o@x', access: 'a', refresh: '', userId: 'u', userName: 'В', role: 'owner', isOwner: true);
    final cashier = Session(email: 'c@x', access: 'a', refresh: '', userId: 'u2', userName: 'К', role: 'cashier');

    test('«Стандарт» и нет плана: весы входят, несколько весов без ограничений', () {
      for (final plan in [standard, PlanInfo.none]) {
        expect(ScalesGate.access(session: owner, plan: plan, modules: mods()), ScalesAccess.open);
        expect(ScalesGate.canAdd(plan, mods(), 5), isTrue);
        expect(ScalesGate.canSendTo(plan, mods(), 3), isTrue);
      }
    });

    test('«Старт»: одни весы бесплатно; вторые и далее — модуль', () {
      expect(ScalesGate.access(session: owner, plan: start, modules: mods()), ScalesAccess.open);
      expect(ScalesGate.canAdd(start, mods(), 0), isTrue);
      expect(ScalesGate.canAdd(start, mods(), 1), isFalse, reason: 'вторые весы без модуля');
      expect(ScalesGate.canSendTo(start, mods(), 0), isTrue);
      expect(ScalesGate.canSendTo(start, mods(), 1), isFalse);
      // модуль включён — открыто
      expect(ScalesGate.canAdd(start, mods(enabled: true), 1), isTrue);
      expect(ScalesGate.canSendTo(start, mods(enabled: true), 4), isTrue);
    });

    test('«Старт», список модулей не получен — ничего не закрываем, но ДОБАВИТЬ вторые весы нельзя (как в кассе ПК)', () {
      expect(ScalesGate.canSendTo(start, null, 1), isTrue, reason: 'уже настроенное не отнимается');
      expect(ScalesGate.canAdd(start, null, 1), isFalse);
      expect(ScalesGate.canAdd(start, null, 0), isTrue);
    });

    test('«Мини»/«Своё»: весы целиком — модулем; нет предложения сервера — не закрываем', () {
      expect(ScalesGate.access(session: owner, plan: mini, modules: mods()), ScalesAccess.needsModule);
      expect(ScalesGate.access(session: owner, plan: mini, modules: mods(enabled: true)), ScalesAccess.open);
      expect(ScalesGate.access(session: owner, plan: mini, modules: null), ScalesAccess.open);
    });

    test('роль: кассиру настройка не открыта', () {
      expect(ScalesGate.access(session: cashier, plan: standard, modules: null), ScalesAccess.noRole);
      expect(ScalesGate.access(session: null, plan: standard, modules: null), ScalesAccess.noRole);
    });

    test('цена — ТОЛЬКО с сервера: нет цены — null, а не выдуманная сумма', () {
      expect(ScalesGate.serverPrice(mods(monthly: 300)), 300);
      expect(ScalesGate.serverPrice(mods(monthly: null)), isNull);
      expect(ScalesGate.serverPrice(null), isNull);
    });

    test('модуль требует версию приложения новее — об этом сообщаем', () {
      expect(ScalesGate.needsUpdate(mods(enabled: true, minApp: '99.0.0')), '99.0.0');
      expect(ScalesGate.needsUpdate(mods(enabled: true)), isNull);
    });
  });

  group('этикетка весов и продажа (ScaleLabelCheck)', () {
    test('тип 07: 5,165 кг, код 11 → 2000011051655 (этикетка с весов владельца 13.11), продажа читает вес и код', () {
      final sample = ScaleLabelCheck.type07Sample(department: 20, code: 11, grams: 5165);
      expect(sample, '2000011051655');
      final label = parseWeightLabel(sample, rules: const ScaleRules())!;
      expect(label.isAmount, isFalse);
      final c = label.candidates.firstWhere((x) => x.code.length == 5);
      expect(int.parse(c.code), 11);
      expect(c.value, closeTo(5.165, 1e-9));
    });

    test('сумма больше 1000 сом не мешает: в штрихкоде вес, предела суммы у типа 07 нет', () {
      final sample = ScaleLabelCheck.type07Sample(department: 20, code: 5, grams: 1900);
      expect(parseWeightLabel(sample, rules: const ScaleRules())!.isAmount, isFalse);
    });

    test('правила компании: префикс 20 как «сумма» или раскладка «код 6 цифр» — предупреждение', () {
      expect(ScaleLabelCheck.problem(department: 20, plu: 11, rules: const ScaleRules()), isNull);
      expect(ScaleLabelCheck.problem(department: 20, plu: 11, rules: const ScaleRules(amountPrefixes: {'20'})), 'amount');
      expect(ScaleLabelCheck.problem(department: 20, plu: 11, rules: const ScaleRules(layout: 'code')), 'layout');
      expect(ScaleLabelCheck.problem(department: 20, plu: 123456), 'code');
    });
  });

  group('хранилище весов', () {
    late AppDatabase db;
    setUp(() => db = AppDatabase(NativeDatabase.memory()));
    tearDown(() => db.close());

    test('профили и «что на весах» переживают перезапуск; чужой аккаунт чужих весов не видит', () async {
      final store = ScaleStore(db);
      final p = profile(ScaleBrand.rongta, 5001, sent: {'a': const ScaleSentPlu(plu: 5, name: 'Яблоки', sig: 'x', at: 10)}).copyWith(pricePoint: 1, shelfLifeDays: 7, checkedAt: 99, checkOk: true);
      await store.save('o@x', [p]);
      final back = (await store.load('o@x')).single;
      expect(back.name, 'Весы 1');
      expect(back.brand, ScaleBrand.rongta);
      expect(back.ip, '127.0.0.1');
      expect(back.pricePoint, 1);
      expect(back.shelfLifeDays, 7);
      expect(back.barcodeType, 7);
      expect(back.sent['a']!.plu, 5);
      expect(back.checkOk, isTrue);
      expect(await store.load('другой@x'), isEmpty);
    });

    test('испорченная запись — пусто, без падения', () async {
      await db.setSetting(ScaleStore.key, '{не json');
      expect(await ScaleStore(db).load('o@x'), isEmpty);
    });
  });

  group('поиск весов в сети', () {
    test('перебор адресов: открытый 5001 — Rongta, только 4001 — TM-30F/Rongta, закрытые не попадают', () async {
      final hosts = ['10.0.0.1', '10.0.0.2', '10.0.0.3', '10.0.0.4'];
      final open = {'10.0.0.2:5001', '10.0.0.2:4001', '10.0.0.4:4001'};
      final seen = <int>[];
      final found = await ScaleNetScan.scan(
        hosts: hosts,
        probe: (h, p, t) async => open.contains('$h:$p'),
        onProgress: (d, t) => seen.add(d),
      );
      expect(found.map((f) => f.ip), ['10.0.0.2', '10.0.0.4']);
      expect(found[0].guess, ScaleGuess.rongta);
      expect(found[0].brandGuess, ScaleBrand.rongta);
      expect(found[1].guess, ScaleGuess.tm);
      expect(found[1].brandGuess, ScaleBrand.tm);
      expect(seen.last, 4);
    });

    test('остановка — перебор прекращается', () async {
      final cancel = ScaleCancel();
      var probes = 0;
      final hosts = [for (var i = 1; i <= 200; i++) '10.0.0.$i'];
      await ScaleNetScan.scan(
        hosts: hosts,
        cancel: cancel,
        probe: (h, p, t) async {
          probes++;
          cancel.cancel();
          return false;
        },
      );
      expect(probes, lessThan(hosts.length * 2));
    });

    test('свои адреса и исключённые не проверяются', () async {
      final asked = <String>{};
      await ScaleNetScan.scan(hosts: ['10.0.0.1', '10.0.0.2'], exclude: {'10.0.0.1'}, probe: (h, p, t) async {
        asked.add(h);
        return false;
      });
      expect(asked, {'10.0.0.2'});
    });

    test('настоящая проверка порта: слушающий localhost — открыт, свободный порт — закрыт', () async {
      final s = await ServerSocket.bind(InternetAddress.loopbackIPv4, 0);
      expect(await ScaleNetScan.defaultProbe('127.0.0.1', s.port, const Duration(milliseconds: 500)), isTrue);
      final port = s.port;
      await s.close();
      expect(await ScaleNetScan.defaultProbe('127.0.0.1', port, const Duration(milliseconds: 500)), isFalse);
    });
  });

  group('сервисы по сети (заглушки на localhost)', () {
    setUp(ScaleExchangeLog.clear);

    test('TM-30F: строки «!0V» уходят по одной, весы подтверждают каждую; журнал обмена ведётся', () async {
      final fake = await FakeTmScale.start();
      addTearDown(fake.stop);
      final plus = [
        const DahuaTmPlu(pluNumber: 1, productCode: 1, price: 100, name: 'Яблоки'),
        const DahuaTmPlu(pluNumber: 2, productCode: 2, price: 49.9, name: 'Груши', weighMode: DahuaTmWeighMode.piece),
      ];
      final seen = <int>[];
      final r = await tmService(fake.port, DahuaTmNameCodec.dahua).uploadPlus(plus, 2, onProgress: (d, t, p) => seen.add(p));
      expect(r.ok, isTrue);
      expect(r.confirmed, 2);
      expect(seen, [1, 2]);
      expect(fake.lines, [for (final p in plus) DahuaTmProtocol.buildPluCommand(p, 2)]);
      expect(ScaleExchangeLog.text(), contains('!0V0001A'));
    });

    test('тишина после второй строки — остановка с понятной ошибкой, подтверждены только две', () async {
      final fake = await FakeTmScale.start(answerFirst: 2);
      addTearDown(fake.stop);
      final plus = [for (var i = 1; i <= 4; i++) DahuaTmPlu(pluNumber: i, productCode: i, price: 10.0 * i, name: 'Т$i')];
      final r = await tmService(fake.port, DahuaTmNameCodec.dahua).uploadPlus(plus, 2);
      expect(r.ok, isFalse);
      expect(r.confirmed, 2);
      expect(r.error, DahuaTmError.noReply);
      expect(r.failedPlu, 3);
    });

    test('нет весов по адресу — «нет подключения», ничего не подтверждено', () async {
      final s = await ServerSocket.bind(InternetAddress.loopbackIPv4, 0);
      final port = s.port;
      await s.close();
      final r = await tmService(port, DahuaTmNameCodec.dahua).uploadPlus([const DahuaTmPlu(pluNumber: 1, productCode: 1, price: 10, name: 'А')], 2);
      expect(r.error, DahuaTmError.connectFailed);
      expect(r.confirmed, 0);
    });

    test('проверка связи TM-30F: читает PLU №1 («!0U0001A»), ничего не пишет', () async {
      final fake = await FakeTmScale.start();
      addTearDown(fake.stop);
      final r = await tmService(fake.port, DahuaTmNameCodec.dahua).testConnection();
      expect(r.ok, isTrue);
      expect(fake.lines, ['!0U0001A\r\n']);
      final silent = await FakeTmScale.start(answerFirst: 0);
      addTearDown(silent.stop);
      final r2 = await tmService(silent.port, DahuaTmNameCodec.dahua).testConnection();
      expect(r2.connected, isTrue);
      expect(r2.replied, isFalse);
      expect(r2.error, DahuaTmError.noReply);
    });

    test('Rongta UDP: «подключиться» → карточки по 4 → «отключиться»; отказ 0x55 останавливает, «отключиться» всё равно уходит', () async {
      final fake = await FakeRongtaUdp.start([0x02, 0x02, 0x02, 0x02, 0x02, 0x55, 0x02]);
      addTearDown(fake.stop);
      final cards = [for (var n = 1; n <= 5; n++) RongtaUdpPlu(nameBytes: Uint8List.fromList('AAAA'.codeUnits), lfCode: n, code: n, barcodeType: 7, priceUnits: 12345, department: 20)];
      final service = RongtaUdpScaleService(InternetAddress.loopbackIPv4, port: fake.port, replyTimeoutMs: 500, retries: 1);
      final ok = await service.updatePlus(cards, DateTime(2026, 11, 13, 1, 2, 3));
      expect(ok.ok, isTrue);
      expect(ok.packets, 2);
      expect(ok.records, 5);
      expect(fake.received.length, 4);
      expect(fake.received[0].sublist(0, 3), [0x0E, 0x01, 0x00]);
      expect(fake.received[1][0], 0x0B);
      expect(fake.received[2][0], 0x0B);
      expect(fake.received[3].sublist(0, 3), [0x0E, 0x02, 0x00]);
      expect(fake.received.every(RongtaUdpProtocol.checksumOk), isTrue);
      fake.received.clear();
      final rejected = await service.updatePlus(cards, DateTime.now());
      expect(rejected.error, RongtaUdpError.rejected);
      expect(rejected.records, 0);
      expect(fake.received.length, 3);
      expect(fake.received[2].sublist(0, 3), [0x0E, 0x02, 0x00]);
    });

    test('Rongta UDP: весов нет — «не ответили»', () async {
      final probe = await RawDatagramSocket.bind(InternetAddress.loopbackIPv4, 0);
      final port = probe.port;
      probe.close();
      final service = RongtaUdpScaleService(InternetAddress.loopbackIPv4, port: port, replyTimeoutMs: 200, retries: 1);
      expect((await service.connectOnly(DateTime.now())).error, RongtaUdpError.noReply);
    });

    test('«Остановить» срабатывает до ответа весов', () async {
      final fake = await FakeTmScale.start(answerFirst: 0);
      addTearDown(fake.stop);
      final cancel = ScaleCancel();
      Timer(const Duration(milliseconds: 120), cancel.cancel);
      final r = await DahuaTmScaleService('127.0.0.1', port: fake.port, replyTimeoutMs: 5000, retries: 3, connectPause: Duration.zero).uploadPlus(
        [const DahuaTmPlu(pluNumber: 1, productCode: 1, price: 10, name: 'А')],
        2,
        cancel: cancel,
      );
      expect(r.error, DahuaTmError.cancelled);
      expect(r.confirmed, 0);
    });
  });

  group('отправка товаров на весы (ScaleSender)', () {
    setUp(ScaleExchangeLog.clear);

    ScaleSender senderFor(FakeTmScale? tm, FakeRongtaUdp? udp, ScaleBrand brand) => ScaleSender(
      tmFactory: (p) => tmService(tm!.port, brand == ScaleBrand.rongta ? DahuaTmNameCodec.rongta : DahuaTmNameCodec.dahua),
      udpFactory: (p) => udp == null ? null : RongtaUdpScaleService(InternetAddress.loopbackIPv4, port: udp.port, replyTimeoutMs: 400, retries: 1),
    );

    test('TM-30F: все приняты — «принят весами» по каждому, «что на весах» запоминается', () async {
      final tm = await FakeTmScale.start();
      addTearDown(tm.stop);
      final items = [prod('a', 'Яблоки', 120, plu: 1), prod('b', 'Груши', 200.5, plu: 2), prod('c', 'Конфеты', 49.9, weighed: false, plu: 3)];
      final confirmedLive = <String>[];
      final r = await senderFor(tm, null, ScaleBrand.tm).send(profile(ScaleBrand.tm, tm.port), items, onConfirmed: (id, s) => confirmedLive.add(id));
      expect(r.allOk, isTrue);
      expect(r.okCount, 3);
      expect(r.confirmed.keys, {'a', 'b', 'c'});
      expect(confirmedLive, ['a', 'b', 'c']);
      expect(r.confirmed['b']!.plu, 2);
      // вид строки — как у кассы ПК (код в штрихкоде = номер PLU, префикс 20, срок 0)
      expect(tm.lines.first, DahuaTmProtocol.buildPluCommand(const DahuaTmPlu(pluNumber: 1, productCode: 1, price: 120, name: 'Яблоки'), 2));
    });

    test('обрыв на третьем: первые два «приняты», третий «не принят», четвёртый «не дошёл»; повтор шлёт только их', () async {
      final tm = await FakeTmScale.start(answerFirst: 2);
      addTearDown(tm.stop);
      final items = [for (var i = 1; i <= 4; i++) prod('p$i', 'Т$i', 10.0 * i, plu: i)];
      final first = await senderFor(tm, null, ScaleBrand.tm).send(profile(ScaleBrand.tm, tm.port), items);
      expect(first.allOk, isFalse);
      expect(first.items['p1']!.state, ScaleItemState.ok);
      expect(first.items['p2']!.state, ScaleItemState.ok);
      expect(first.items['p3']!.state, ScaleItemState.failed);
      expect(first.items['p3']!.reason, ScaleItemReason.noReply);
      expect(first.items['p4']!.state, ScaleItemState.waiting);
      expect(first.items['p4']!.reason, ScaleItemReason.notReached);
      expect(first.confirmed.keys, {'p1', 'p2'}, reason: 'неподтверждённое не записывается как «на весах»');
      expect(first.stopReason, ScaleItemReason.noReply);

      final again = await FakeTmScale.start();
      addTearDown(again.stop);
      final retry = [for (final p in items) if (first.items[p.id]!.needsResend) p];
      expect(retry.map((p) => p.id), ['p3', 'p4']);
      final second = await senderFor(again, null, ScaleBrand.tm).send(profile(ScaleBrand.tm, again.port), retry);
      expect(second.allOk, isTrue);
      expect(again.lines.length, 2, reason: 'продолжили с места: первые два заново не шлём');
    });

    test('ошибка данных не мешает остальным: нет PLU, цена 0, цена выше поля, дубль PLU — «не отправлен», остальные уходят', () async {
      final tm = await FakeTmScale.start();
      addTearDown(tm.stop);
      final items = [
        prod('ok', 'Хороший', 100, plu: 10),
        prod('nop', 'Без PLU', 100),
        prod('zero', 'Бесплатный', 0, plu: 11),
        prod('big', 'Дорогой', 50000, plu: 12),
        prod('d1', 'Дубль 1', 10, plu: 13),
        prod('d2', 'Дубль 2', 10, plu: 13),
      ];
      final r = await senderFor(tm, null, ScaleBrand.tm).send(profile(ScaleBrand.tm, tm.port), items);
      expect(r.items['ok']!.ok, isTrue);
      expect(r.items['nop']!.reason, ScaleItemReason.noPlu);
      expect(r.items['zero']!.reason, ScaleItemReason.priceZero);
      expect(r.items['big']!.reason, ScaleItemReason.priceTooHigh);
      expect(r.items['d1']!.reason, ScaleItemReason.duplicatePlu);
      expect(r.items['d2']!.state, ScaleItemState.skipped);
      expect(r.skippedCount, 5);
      expect(tm.lines.length, 1, reason: 'на весы ушёл только один товар');
    });

    test('Rongta: шаг 1 «!0V» (имена парами) и шаг 2 UDP с типом 07 только для весовых; штучные тип не получают', () async {
      final tm = await FakeTmScale.start();
      final udp = await FakeRongtaUdp.start([]);
      addTearDown(tm.stop);
      addTearDown(udp.stop);
      final items = [prod('w1', 'Мясо Барана (мякоть)', 1074.32, plu: 11), prod('w2', 'Курага', 800, plu: 12), prod('pc', 'Конфеты', 49.9, weighed: false, plu: 13)];
      final r = await senderFor(tm, udp, ScaleBrand.rongta).send(profile(ScaleBrand.rongta, udp.port), items, now: DateTime(2026, 12, 13, 10, 0, 0));
      expect(r.allOk, isTrue);
      expect(tm.lines.length, 3);
      expect(tm.lines[0], DahuaTmProtocol.buildPluCommand(const DahuaTmPlu(pluNumber: 11, productCode: 11, price: 1074.32, name: 'Мясо Барана (мякоть)'), 2, codec: DahuaTmNameCodec.rongta));
      // UDP: подключиться, один пакет с двумя карточками (весовые), отключиться
      expect(udp.received.length, 3);
      expect(udp.received[0].sublist(0, 3), [0x0E, 0x01, 0x00]);
      final upd = udp.received[1];
      expect(upd[0], 0x0B);
      expect(upd[3 + 42], 7, reason: 'тип 07 в карточке первого товара');
      expect(upd[3 + 64 + 42], 7);
      expect(upd[3 + 128 + 42], 0, reason: 'третьей карточки нет — штучный тип не получает');
      expect(upd.sublist(3 + 43, 3 + 47), [0x00, 0x10, 0x74, 0x32], reason: '1074,32 сом');
      expect(udp.received[2].sublist(0, 3), [0x0E, 0x02, 0x00]);
    });

    test('Rongta: весы не ответили по UDP — весовые «записаны частично» (название и цена есть, тип нет), штучные приняты; «что на весах» без весовых', () async {
      final tm = await FakeTmScale.start();
      final udp = await FakeRongtaUdp.start([null, null, null, null, null, null, null, null]);
      addTearDown(tm.stop);
      addTearDown(udp.stop);
      final items = [prod('w1', 'Мясо', 800, plu: 11), prod('pc', 'Конфеты', 49.9, weighed: false, plu: 13)];
      final r = await senderFor(tm, udp, ScaleBrand.rongta).send(profile(ScaleBrand.rongta, udp.port), items);
      expect(r.allOk, isFalse);
      expect(r.items['w1']!.state, ScaleItemState.partial);
      expect(r.items['w1']!.reason, ScaleItemReason.typeNotWritten);
      expect(r.items['pc']!.ok, isTrue);
      expect(r.confirmed.keys, {'pc'});
      expect(r.udpError, RongtaUdpError.noReply);
      expect(r.items['w1']!.needsResend, isTrue);
    });

    test('Rongta: весы отказали (0x55) — тоже «записан частично», повтор безопасен', () async {
      final tm = await FakeTmScale.start();
      final udp = await FakeRongtaUdp.start([0x02, 0x55, 0x02]);
      addTearDown(tm.stop);
      addTearDown(udp.stop);
      final r = await senderFor(tm, udp, ScaleBrand.rongta).send(profile(ScaleBrand.rongta, udp.port), [prod('w1', 'Мясо', 800, plu: 11)]);
      expect(r.items['w1']!.state, ScaleItemState.partial);
      expect(r.udpError, RongtaUdpError.rejected);
    });

    test('сменился PLU товара — запоминается «переезд», старая ячейка не стирается (команд стирания в протоколе нет)', () async {
      final tm = await FakeTmScale.start();
      addTearDown(tm.stop);
      final before = {'a': const ScaleSentPlu(plu: 5, name: 'Яблоки', sig: 's', at: 1)};
      final r = await senderFor(tm, null, ScaleBrand.tm).send(profile(ScaleBrand.tm, tm.port, sent: before), [prod('a', 'Яблоки', 100, plu: 9)]);
      expect(r.moves.single.from, 5);
      expect(r.moves.single.to, 9);
      // на весы ушла одна строка «!0V» с PLU 9; ни одной «пустой карточки» для ячейки 5
      expect(tm.lines.single.startsWith('!0V0009A'), isTrue);
    });

    test('весы не ответили вовсе (адрес не тот) — все «не принят», ничего не записано как «на весах»', () async {
      final closed = await ServerSocket.bind(InternetAddress.loopbackIPv4, 0);
      final port = closed.port;
      await closed.close();
      final sender = ScaleSender(tmFactory: (p) => tmService(port, DahuaTmNameCodec.dahua));
      final r = await sender.send(profile(ScaleBrand.tm, port), [prod('a', 'Яблоки', 100, plu: 1), prod('b', 'Груши', 100, plu: 2)]);
      expect(r.allOk, isFalse);
      expect(r.confirmed, isEmpty);
      expect(r.items['a']!.state, ScaleItemState.failed);
      expect(r.items['a']!.reason, ScaleItemReason.connectFailed);
      expect(r.stopReason, ScaleItemReason.connectFailed);
    });

    test('«Остановить» посреди отправки: принятое остаётся принятым, остальное «ждёт»', () async {
      final tm = await FakeTmScale.start(answerFirst: 1);
      addTearDown(tm.stop);
      final cancel = ScaleCancel();
      Timer(const Duration(milliseconds: 250), cancel.cancel);
      final items = [prod('a', 'А', 10, plu: 1), prod('b', 'Б', 10, plu: 2), prod('c', 'В', 10, plu: 3)];
      final sender = ScaleSender(tmFactory: (p) => DahuaTmScaleService('127.0.0.1', port: tm.port, replyTimeoutMs: 5000, retries: 3, connectPause: Duration.zero));
      final r = await sender.send(profile(ScaleBrand.tm, tm.port), items, cancel: cancel);
      expect(r.items['a']!.ok, isTrue);
      expect(r.items['b']!.state, ScaleItemState.waiting);
      expect(r.items['b']!.reason, ScaleItemReason.cancelled);
      expect(r.confirmed.keys, {'a'});
    });
  });

  group('проверка связи (ScaleChecker)', () {
    test('Rongta: TCP «!0U» и UDP «подключиться/отключиться» — по строке на шаг; TM-30F — только TCP', () async {
      final tm = await FakeTmScale.start();
      final udp = await FakeRongtaUdp.start([]);
      addTearDown(tm.stop);
      addTearDown(udp.stop);
      final checker = ScaleChecker(
        tmFactory: (p) => tmService(tm.port, DahuaTmNameCodec.rongta),
        udpFactory: (p) => RongtaUdpScaleService(InternetAddress.loopbackIPv4, port: udp.port, replyTimeoutMs: 300, retries: 0),
      );
      final r = await checker.check(profile(ScaleBrand.rongta, udp.port), now: DateTime(2026, 12, 13, 10));
      expect(r.ok, isTrue);
      expect(r.udp, isNotNull);
      expect(udp.received.map((d) => d[1]), [0x01, 0x02]);
      expect(tm.lines, ['!0U0001A\r\n']);

      final tm2 = await FakeTmScale.start();
      addTearDown(tm2.stop);
      final r2 = await ScaleChecker(tmFactory: (p) => tmService(tm2.port, DahuaTmNameCodec.dahua)).check(profile(ScaleBrand.tm, tm2.port));
      expect(r2.ok, isTrue);
      expect(r2.udp, isNull);
    });

    test('Rongta: TCP отвечает, UDP молчит — «связь частичная»', () async {
      final tm = await FakeTmScale.start();
      final udp = await FakeRongtaUdp.start([null, null, null]);
      addTearDown(tm.stop);
      addTearDown(udp.stop);
      final checker = ScaleChecker(
        tmFactory: (p) => tmService(tm.port, DahuaTmNameCodec.rongta),
        udpFactory: (p) => RongtaUdpScaleService(InternetAddress.loopbackIPv4, port: udp.port, replyTimeoutMs: 200, retries: 0),
      );
      final r = await checker.check(profile(ScaleBrand.rongta, udp.port));
      expect(r.ok, isFalse);
      expect(r.partial, isTrue);
      expect(r.tmOk, isTrue);
      expect(r.udpOk, isFalse);
    });
  });
}
