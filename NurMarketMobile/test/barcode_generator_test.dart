import 'dart:math';

import 'package:drift/drift.dart' show Value, driftRuntimeOptions;
import 'package:drift/native.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:nurmarket/core/api/api_client.dart';
import 'package:nurmarket/core/api/session_store.dart';
import 'package:nurmarket/core/db/database.dart';
import 'package:nurmarket/core/util/barcode_generator.dart';
import 'package:nurmarket/features/scan/barcode_lookup.dart';

// 2026-10-26 (требование владельца): генератор своего штрихкода — EAN-13, не с 0, не весовой, без повторов. Только фейки, без сети.
class _Api extends ApiClient {
  _Api(this.h) : super(SessionStore());
  final Future<dynamic> Function(String path) h;
  final paths = <String>[];
  @override
  Future<dynamic> get(String path, {Map<String, dynamic>? query, Duration? timeout}) {
    paths.add(path);
    return h(path);
  }
}

Future<dynamic> _free(String path) async => throw ApiException('not found', status: 404);

void main() {
  setUp(BarcodeGenerator.resetForTests);
  test('1000 кодов: 13 цифр, не с 0 и не с 2, контрольная верна, на весовую этикетку не похожи', () {
    final r = Random(42);
    final seen = <String>{};
    for (var i = 0; i < 1000; i++) {
      final c = BarcodeGenerator.create(r);
      expect(c.length, 13, reason: c);
      expect(RegExp(r'^\d{13}$').hasMatch(c), isTrue, reason: c);
      expect(c[0], isNot('0'), reason: c);
      expect(c[0], isNot('2'), reason: c);
      expect(validEan13(c), isTrue, reason: c);
      expect(parseWeightLabel(c, rules: const ScaleRules()), isNull, reason: c);
      // и при любых префиксах «вес/сумма» компании: весовой разбор требует первую цифру 2
      expect(parseWeightLabel(c, rules: const ScaleRules(weightPrefixes: {'20', '21', '29'}, amountPrefixes: {'22', '25'})), isNull, reason: c);
      seen.add(c);
    }
    expect(seen.length, greaterThan(995));
  });

  test('системный Random.secure тоже даёт верные коды', () {
    for (var i = 0; i < 200; i++) {
      final c = BarcodeGenerator.create();
      expect(c[0], isNot('0'));
      expect(c[0], isNot('2'));
      expect(validEan13(c), isTrue);
    }
  });

  test('первые цифры — все допустимые 1,3..9, запрещённых нет', () {
    final r = Random(7);
    final firsts = {for (var i = 0; i < 2000; i++) BarcodeGenerator.create(r)[0]};
    expect(firsts, {'1', '3', '4', '5', '6', '7', '8', '9'});
  });

  test('1000 кодов с занятыми: повторов с занятыми нет', () async {
    final r = Random(1);
    final taken = <String>{for (var i = 0; i < 300; i++) BarcodeGenerator.create(r)};
    final made = <String>{};
    for (var i = 0; i < 1000; i++) {
      final c = await BarcodeGenerator.createFree((code) async => taken.contains(code) || made.contains(code), random: r);
      expect(taken.contains(c), isFalse, reason: c);
      expect(made.add(c), isTrue, reason: c);
      expect(c[0], isNot('0'));
      expect(validEan13(c), isTrue);
    }
  });

  test('код занят — генерируется заново, не больше 10 проверок', () async {
    var calls = 0;
    final c = await BarcodeGenerator.createFree((code) async {
      calls++;
      return true; // всё занято
    }, random: Random(3));
    expect(calls, BarcodeGenerator.maxAttempts);
    expect(validEan13(c), isTrue);
  });

  test('первый код занят, второй свободен — отдан второй', () async {
    final r = Random(5);
    final first = BarcodeGenerator.create(Random(5));
    final c = await BarcodeGenerator.createFree((code) async => code == first, random: r);
    expect(c, isNot(first));
  });

  test('нет связи (проверка упала) — код отдаётся без проверки', () async {
    final c = await BarcodeGenerator.createFree((code) async => throw Exception('нет связи'), random: Random(9));
    expect(c.length, 13);
    expect(validEan13(c), isTrue);
  });

  // 2026-12-20 (жалоба «коды повторяют штрихкоды других товаров»): те же правила, что у кассы.
  test('5000 кодов: все разные, 13 цифр, контрольная верна, без 0/2/470, не весовые', () async {
    final r = Random(2026);
    final seen = <String>{};
    for (var i = 0; i < 5000; i++) {
      final c = await BarcodeGenerator.createFree((_) async => false, random: r);
      expect(c.length, 13, reason: c);
      expect(validEan13(c), isTrue, reason: c);
      expect(c[0], isNot('0'), reason: c);
      expect(c[0], isNot('2'), reason: c);
      expect(c.startsWith('470'), isFalse, reason: c);
      expect(parseWeightLabel(c, rules: ScaleRules.current), isNull, reason: c);
      expect(seen.add(c), isTrue, reason: 'повтор $c');
    }
  });

  test('префикс 470 не выдаётся даже при подмене случайных чисел', () {
    // Random, который первым делом даёт «4,7,0…», затем обычные цифры: create() обязан отбросить 470… и взять следующий.
    final r = _Scripted([2 /* индекс первой цифры 4 в [1,3,4,..] */, 7, 0]);
    final c = BarcodeGenerator.create(r);
    expect(c.startsWith('470'), isFalse, reason: c);
    expect(validEan13(c), isTrue);
  });

  test('выданный код 30 минут не повторяется, потом можно', () async {
    var now = DateTime(2026, 12, 20, 10);
    BarcodeGenerator.clock = () => now;
    final a = await BarcodeGenerator.createFree((_) async => false, random: Random(77));
    final b = await BarcodeGenerator.createFree((_) async => false, random: Random(77)); // тот же поток случайных чисел
    expect(b, isNot(a));
    now = now.add(const Duration(minutes: 31));
    final c = await BarcodeGenerator.createFree((_) async => false, random: Random(77));
    expect(c, a);
  });

  test('два вызова одновременно — разные коды, даже при одинаковых случайных числах', () async {
    final both = await Future.wait([
      BarcodeGenerator.createFree((_) async => false, random: Random(5)),
      BarcodeGenerator.createFree((_) async => false, random: Random(5)),
    ]);
    expect(both[0], isNot(both[1]));
  });

  group('занятость кода (isBusy)', () {
    late AppDatabase db;
    setUp(() {
      driftRuntimeOptions.dontWarnAboutMultipleDatabases = true;
      db = AppDatabase(NativeDatabase.memory());
    });
    tearDown(() => db.close());

    test('GTIN-14 «0»+EAN-13 у товара — код занят', () async {
      await db.upsertProduct(ProductsCompanion.insert(id: 'g', name: 'Чай', barcode: const Value('04601234567893')));
      expect(await BarcodeGenerator.isBusy(db, _Api(_free), '4601234567893'), isTrue);
      expect(await BarcodeGenerator.isBusy(db, _Api(_free), '4601234567893', exceptProductId: 'g'), isFalse);
    });

    test('UPC-A у товара — EAN-13 с нулём занят', () async {
      await db.upsertProduct(ProductsCompanion.insert(id: 'u', name: 'Сок', barcode: const Value('036000291452')));
      expect(await BarcodeGenerator.isBusy(db, _Api(_free), '0036000291452'), isTrue);
    });

    test('доп. штрихкод и артикул — тоже занят; чужой код — свободен', () async {
      await db.upsertProduct(ProductsCompanion.insert(id: 'a', name: 'Мыло', altBarcodes: const Value('5901234123457|12'), sku: const Value('4006381333931')));
      expect(await BarcodeGenerator.isBusy(db, _Api(_free), '5901234123457'), isTrue);
      expect(await BarcodeGenerator.isBusy(db, _Api(_free), '4006381333931'), isTrue);
      expect(await BarcodeGenerator.isBusy(db, _Api(_free), '4006381333948'), isFalse);
    });

    test('сервер называет код занятым (товара нет на телефоне) — createFree берёт другой', () async {
      final first = BarcodeGenerator.create(Random(11));
      final api = _Api((path) async {
        if (path.contains('/warehouse-barcode/$first/')) return {'product': {'id': 'x', 'barcode': first}};
        throw ApiException('not found', status: 404);
      });
      final c = await BarcodeGenerator.createFree((code) => BarcodeGenerator.isBusy(db, api, code), random: Random(11));
      expect(c, isNot(first));
      expect(api.paths.first, 'api/main/products/warehouse-barcode/$first/');
      expect(api.paths.length, 2); // занятый и свободный
    });

    test('«неоднозначный штрихкод» — занят; ответ с чужим кодом — свободен', () async {
      final amb = _Api((_) async => throw ApiException('ambiguous barcode', status: 409));
      expect(await BarcodeGenerator.busyOnServer(amb, '4601234567893'), isTrue);
      final other = _Api((_) async => {'product': {'id': 'x', 'barcode': '9999999999994'}});
      expect(await BarcodeGenerator.busyOnServer(other, '4601234567893'), isFalse);
    });

    test('сбой сервера — код свободен, две минуты сервер не спрашиваем', () async {
      var now = DateTime(2026, 12, 20, 10);
      BarcodeGenerator.clock = () => now;
      final api = _Api((_) async => throw ApiException('boom', status: 500));
      expect(await BarcodeGenerator.busyOnServer(api, '4601234567893'), isFalse);
      expect(await BarcodeGenerator.busyOnServer(api, '4601234567893'), isFalse);
      expect(api.paths.length, 1);
      now = now.add(const Duration(minutes: 3));
      await BarcodeGenerator.busyOnServer(api, '4601234567893');
      expect(api.paths.length, 2);
    });
  });
}

/// Случайные числа по сценарию, потом — обычные.
class _Scripted implements Random {
  _Scripted(this._script);
  final List<int> _script;
  final _rest = Random(1);
  @override
  int nextInt(int max) => _script.isNotEmpty ? _script.removeAt(0) % max : _rest.nextInt(max);
  @override
  bool nextBool() => _rest.nextBool();
  @override
  double nextDouble() => _rest.nextDouble();
}
