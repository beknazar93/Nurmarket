import 'dart:convert';
import 'dart:io';

import 'package:drift/native.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:nurmarket/core/db/database.dart';
import 'package:nurmarket/core/scales/cas.dart';
import 'package:nurmarket/core/scales/plu_planner.dart';
import 'package:nurmarket/core/scales/scale_auto_send.dart';
import 'package:nurmarket/core/scales/scale_erase.dart';
import 'package:nurmarket/core/scales/scale_secrets.dart';
import 'package:nurmarket/core/scales/scale_sender.dart';
import 'package:nurmarket/core/scales/scale_store.dart';

// 2026-12-13 (весы всех марок кассы ПК): профили новых марок, пароль отдельно от настроек, отправка CAS на «ловушку» localhost, правила стирания/клавиш и автоотправки.
// Протоколы байт в байт — scales_cas_test / scales_massak_test / scales_shtrikh_test. Настоящие весы не трогаются.
ScaleProduct prod(String id, String name, double price, int plu, {bool weighed = true}) => ScaleProduct(id: id, name: name, price: price, weighed: weighed, plu: plu);

void main() {
  group('профили', () {
    test('старый профиль Rongta/TM без новых полей читается с умолчаниями, марки не теряются', () {
      final r = ScaleProfile.fromJson({'id': 'a', 'name': 'Р', 'brand': 'rongta', 'ip': '1.2.3.4', 'port': 5001, 'pricePoint': 1, 'barcodeType': 7})!;
      expect((r.brand, r.pricePoint, r.barcodeType, r.autoSend, r.model), (ScaleBrand.rongta, 1, 7, false, ''));
      expect(r.hotkeys, isEmpty);
      expect(ScaleProfile.fromJson({'id': 'b', 'brand': 'tm', 'ip': '1.1.1.1', 'port': 4001})!.brand, ScaleBrand.tm);
      expect(ScaleProfile.fromJson({'id': 'c', 'brand': 'неизвестно', 'ip': '', 'port': 1})!.brand, ScaleBrand.rongta);
    });

    test('умолчания как в кассе ПК: порты, отдел CAS, модель', () {
      expect(ScaleBrand.cas.defaultPort, 20304);
      expect(ScaleBrand.massak.defaultPort, 5001);
      expect(ScaleBrand.shtrikh.defaultPort, 1111);
      final cas = ScaleProfile.fresh(id: 'x', name: 'CAS', brand: ScaleBrand.cas);
      expect((cas.model, cas.department, cas.pricePoint, cas.barcodePrefix, cas.autoSend), ('cl5000j', 1, 2, 20, false));
      expect(ScaleProfile.fresh(id: 'y', name: 'Ш', brand: ScaleBrand.shtrikh).password, '0030');
    });

    test('поля новых марок переживают сохранение; пароль Штрих-ПРИНТ — НЕ в настройках, а в защищённом хранилище', () async {
      final db = AppDatabase(NativeDatabase.memory());
      final secrets = MemoryScaleSecrets();
      final store = ScaleStore(db, secrets: secrets);
      final cas = ScaleProfile.fresh(id: 'c1', name: 'CAS', brand: ScaleBrand.cas, ip: '10.0.0.5').copyWith(department: 7, barcodeNumber: 3, labelNumber: 12, pricePoint: 1);
      final mk = ScaleProfile.fresh(id: 'm1', name: 'МК', brand: ScaleBrand.massak, ip: '10.0.0.6').copyWith(latinNames: true, verified: true, skipConfirm: true, shelfLifeDays: 5, autoSend: true);
      final sh = ScaleProfile.fresh(id: 's1', name: 'Ш', brand: ScaleBrand.shtrikh, ip: '10.0.0.7').copyWith(password: '1234', hotkeys: {'p': 5}, staleSlots: {9: 'Сыр'});
      await store.save('o', [cas, mk, sh]);
      final raw = (await db.getSetting(ScaleStore.key))!;
      expect(raw.contains('1234'), isFalse, reason: 'пароль не в JSON настроек');
      expect(await secrets.read('s1'), '1234');
      final back = await ScaleStore(db, secrets: secrets).load('o');
      expect((back[0].department, back[0].barcodeNumber, back[0].labelNumber, back[0].pricePoint), (7, 3, 12, 1));
      expect((back[1].latinNames, back[1].verified, back[1].skipConfirm, back[1].shelfLifeDays, back[1].autoSend), (true, true, true, 5, true));
      expect(back[2].password, '1234');
      expect(back[2].hotkeys, {'p': 5});
      expect(back[2].staleSlots, {9: 'Сыр'});
      await store.save('o', [cas]); // Штрих-ПРИНТ удалён — пароль забыт
      expect(await secrets.read('s1'), isNull);
      await db.close();
    });

    test('автоотправка: CAS никогда, Масса-К только после «проверено»', () {
      final cas = ScaleProfile.fresh(id: 'c', name: 'c', brand: ScaleBrand.cas);
      final mk = ScaleProfile.fresh(id: 'm', name: 'm', brand: ScaleBrand.massak);
      expect(cas.autoSendSupported, isFalse);
      expect(mk.autoSendSupported, isFalse);
      expect(mk.copyWith(verified: true).autoSendSupported, isTrue);
      expect(ScaleProfile.fresh(id: 's', name: 's', brand: ScaleBrand.shtrikh).autoSendSupported, isTrue);
    });
  });

  group('отправка CAS (ловушка localhost)', () {
    test('принят — только по ответу GL; модель без сети и штучная/нулевая цена не уходят', () async {
      final server = await ServerSocket.bind(InternetAddress.loopbackIPv4, 0);
      final frames = <String>[];
      server.listen((s) {
        final buf = <int>[];
        s.listen((d) {
          for (final b in d) {
            buf.add(b);
            if (b == 13) {
              frames.add(String.fromCharCodes(buf.sublist(0, 2)));
              buf.clear();
              s.add(CasProtocol.buildPacket('GL', 0, const []));
            }
          }
        }, onError: (_) {});
      });
      final p = ScaleProfile.fresh(id: 'c', name: 'c', brand: ScaleBrand.cas, ip: '127.0.0.1', port: server.port);
      final confirmed = <String>[];
      final r = await const ScaleSender().send(p, [prod('a', 'Сыр', 100, 5), prod('b', 'Ноль', 0, 6)], onConfirmed: (id, s) => confirmed.add(id));
      expect(confirmed, ['a']);
      expect(r.items['a']!.ok, isTrue);
      expect(r.items['b']!.state, ScaleItemState.skipped);
      expect(frames, ['WL']);
      final off = await const ScaleSender().send(p.copyWith(model: 'cl5500'), [prod('a', 'Сыр', 100, 5)]);
      expect(off.items['a']!.reason, ScaleItemReason.modelNoNetwork);
      expect(frames.length, 1, reason: 'по сети модель без сети не пишется');
      await server.close();
    });

    test('Масса-К: штучный не отправляется (до сети не доходит)', () async {
      final p = ScaleProfile.fresh(id: 'm', name: 'm', brand: ScaleBrand.massak, ip: '127.0.0.1');
      final r = await const ScaleSender().send(p, [prod('a', 'Яйцо', 10, 3, weighed: false)]);
      expect(r.items['a']!.reason, ScaleItemReason.pieceNotSupported);
    });
  });

  group('стирание и клавиши — только список и правила', () {
    test('разбор «5, 10-20; 33», перевёрнутый диапазон, ошибки', () {
      final out = <int>[];
      expect(ScaleErase.parseSlots('5, 10-12; 33 12-10', out), ScaleSlotListProblem.none);
      expect(out, [5, 10, 11, 12, 33]);
      expect(ScaleErase.parseSlots('', out), ScaleSlotListProblem.empty);
      expect(ScaleErase.parseSlots('a', out), ScaleSlotListProblem.badToken);
      expect(ScaleErase.parseSlots('4001', out), ScaleSlotListProblem.outOfRange);
    });

    test('защищённые ячейки не стираются, «все 1…4000» не предусмотрено, запись формата', () {
      final plan = ScaleErase.plan([5, 6, 7, 7, 0, 5000], {6});
      expect(plan.slots, [5, 7]);
      expect(plan.skippedProtected, [6]);
      expect(ScaleErase.formatSlots([1, 2, 3, 5, 7, 8]), '1–3, 5, 7, 8');
      expect(ScaleErase.canErase(ScaleBrand.cas), isFalse);
      expect(ScaleErase.canErase(ScaleBrand.massak), isFalse);
    });

    test('переехавший товар запоминает старую ячейку; запись в ячейку снимает «старую»', () {
      final moves = [const ScalePluMove('a', 5, 9)];
      final stale = ScaleErase.rememberStale({}, moves, {'a': const ScaleSentPlu(plu: 5, name: 'Сыр', sig: 's', at: 1)});
      expect(stale, {5: 'Сыр'});
      expect(ScaleErase.forget(stale, [5]), isEmpty);
    });

    test('клавиши: только товары, которые весы приняли; дубли клавиш — конфликт', () {
      final p = ScaleProfile.fresh(id: 's', name: 's', brand: ScaleBrand.shtrikh).copyWith(
        hotkeys: {'a': 1, 'b': 1, 'c': 2, 'd': 3},
        sent: {for (final id in ['a', 'b', 'c']) id: ScaleSentPlu(plu: id.codeUnitAt(0), name: id, sig: 's', at: 1)},
      );
      final plan = ScaleErase.planHotkeys(p, const {});
      expect(plan.conflicts, [1]);
      expect(plan.entries.map((e) => e.key), [2]);
    });
  });

  group('автоотправка', () {
    test('очередь: тишина 90 с, потолок 3 мин, повтор 2→5→15→30 минут', () {
      final q = ScaleAutoSendQueue();
      final t0 = DateTime(2026, 12, 13, 10);
      q.note(t0);
      expect(q.isDue(t0.add(const Duration(seconds: 60))), isFalse);
      expect(q.isDue(t0.add(const Duration(seconds: 90))), isTrue);
      q.note(t0.add(const Duration(seconds: 80)));
      expect(q.isDue(t0.add(const Duration(seconds: 150))), isFalse);
      expect(q.isDue(t0.add(const Duration(minutes: 3))), isTrue);
      q.failed(t0);
      expect(q.retryAt, t0.add(const Duration(minutes: 2)));
      expect(q.isDue(t0.add(const Duration(minutes: 1))), isFalse);
      for (var i = 0; i < 5; i++) {
        q.failed(t0);
      }
      expect(q.retryAt, t0.add(const Duration(minutes: 30)));
    });

    test('меняется цена → отправляется только изменённое; тот же набор повторно не ждёт; пароль — выключает', () async {
      var clock = DateTime(2026, 12, 13, 10);
      final p0 = ScaleProfile.fresh(id: 's', name: 's', brand: ScaleBrand.shtrikh, ip: '127.0.0.1').copyWith(autoSend: true);
      final a = prod('a', 'Сыр', 100, 5);
      final sig = ScalePluPlanner.signature(a, 5, 2);
      final profile = p0.copyWith(sent: {'a': ScaleSentPlu(plu: 5, name: 'Сыр', sig: sig, at: 1)});
      var products = [a, prod('b', 'Мясо', 300, 6)]; // b на весах не был
      final sentLists = <List<String>>[];
      var allowed = true;
      var outcome = const ScaleAutoSendOutcome(true, 1, '', false);
      final recorded = <(String, bool)>[];
      final svc = ScaleAutoSendService(
        now: () => clock,
        allowed: () => allowed,
        loadProfiles: () async => [profile],
        canSendTo: (_) => true,
        loadProducts: () async => products,
        send: (p, list) async {
          sentLists.add([for (final x in list) x.id]);
          return outcome;
        },
        record: (id, o, {required turnOff}) async => recorded.add((o.error, turnOff)),
      );
      expect(await svc.tick(), 0, reason: 'сразу не отправляет — склейка 90 с');
      clock = clock.add(const Duration(seconds: 100));
      allowed = false;
      expect(await svc.tick(), 0, reason: 'приложение не на переднем плане / нет прав — тишина');
      allowed = true;
      expect(await svc.tick(), 1);
      expect(sentLists, [['b']]);
      expect(await svc.tick(), 0, reason: 'тот же набор больше не ставится в очередь');
      products = [prod('a', 'Сыр', 120, 5), prod('b', 'Мясо', 300, 6)];
      outcome = const ScaleAutoSendOutcome(false, 0, 'password', false);
      clock = clock.add(const Duration(minutes: 4));
      expect(await svc.tick(), 0); // новый набор — снова склейка
      clock = clock.add(const Duration(minutes: 2));
      expect(await svc.tick(), 1);
      expect(recorded.last, ('password', true));
    });

    test('выключенная по умолчанию, штучные и товары без PLU/цены не кандидаты', () {
      expect(ScaleProfile.fresh(id: 's', name: 's', brand: ScaleBrand.tm).autoSend, isFalse);
      expect(ScaleAutoSendPolicy.shouldRun(ScaleProfile.fresh(id: 's', name: 's', brand: ScaleBrand.tm, ip: '1.1.1.1')), isFalse);
      expect(jsonEncode(ScaleProfile.fresh(id: 's', name: 's', brand: ScaleBrand.tm).toJson()).contains('autoSend'), isFalse);
    });
  });
}
