// 2026-12-11 (владелец разрешил изменить схему базы): быстрый поиск товаров FTS5 в локальной базе мобилки.
// Проверяется: те же результаты, что у прежнего LIKE; префиксы слов; запасной LIKE для середины слова; триггеры (вставка, правка ключа, удаление, замена);
// миграция «старая база (версия 11) → новая (12)» без потери данных; откат на LIKE, если FTS5 нет; замер на 15 000 товаров (было/стало).
import 'dart:io';

import 'package:drift/drift.dart' show Value, driftRuntimeOptions;
import 'package:drift/native.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:nurmarket/core/catalog/search_match.dart';
import 'package:nurmarket/core/db/database.dart';

const _words = ['Кола', 'Колбаса', 'Молоко', 'Сок', 'Хлеб', 'Вода', 'Чай', 'Кофе', 'Сыр', 'Масло', 'Яблоко', 'Груша', 'Пиво', 'Шоколад', 'Печенье', 'Мука'];
const _brands = ['Нур', 'Алтын', 'Бишкек', 'Ала-Тоо', 'Fresh', 'Coca', 'Pepsi', 'Liby'];

ProductsCompanion _p(int i, {String? name}) {
  final n = name ?? '${_words[i % _words.length]} ${_brands[(i ~/ 3) % _brands.length]} ${(i % 7) + 1}л №$i';
  final sku = 'A${i.toString().padLeft(5, '0')}';
  final bc = '4870${i.toString().padLeft(9, '0')}';
  return ProductsCompanion.insert(
    id: 'p$i',
    name: n,
    price: const Value(10),
    quantity: const Value(5),
    sku: Value(sku),
    barcode: Value(bc),
    searchKey: Value(SearchMatch.key([n, sku, bc, '', ''])),
  );
}

Future<void> _fill(AppDatabase db, int n) => db.replaceProducts([for (var i = 0; i < n; i++) _p(i)]);

Future<List<String>> _ids(AppDatabase db, String q, {int limit = 400}) async => [for (final p in await db.searchProducts(q, limit: limit)) p.id];

void main() {
  driftRuntimeOptions.dontWarnAboutMultipleDatabases = true; // тест миграции открывает вторую базу на том же файле после закрытия первой
  late AppDatabase db;
  setUp(() => db = AppDatabase(NativeDatabase.memory()));
  tearDown(() => db.close());

  Future<void> open() async => db.customSelect('SELECT 1').get(); // beforeOpen (ensureFts) отрабатывает на первом запросе

  test('FTS5 поднимается на новой базе, индекс заполняется триггерами', () async {
    await open();
    expect(db.ftsReady, isTrue);
    await _fill(db, 300);
    final c = (await db.customSelect('SELECT count(*) AS c FROM products_fts_docsize').getSingle()).read<int>('c');
    expect(c, 300);
  });

  test('результаты РОВНО те же, что у прежнего LIKE: список, порядок, счётчик — включая середину слова и слова короче 3 знаков', () async {
    await open();
    await _fill(db, 2000);
    final queries = ['кола', 'кол', 'ко', 'мол', 'колбаса нур', 'вода 3л', 'a00042', '4870000000123', 'fresh', 'печенье алтын 2', 'ала-тоо', 'ола', 'лока', 'xyz', 'сок 5л №1', 'л №1', 'ёлка', 'нур  кола'];
    for (final q in queries) {
      db.ftsReady = true;
      final fast = await _ids(db, q);
      final fastCount = await db.countProducts(q);
      db.ftsReady = false;
      final slow = await _ids(db, q);
      final slowCount = await db.countProducts(q);
      expect(fast, slow, reason: 'запрос «$q»');
      expect(fastCount, slowCount, reason: 'счётчик «$q»');
    }
    db.ftsReady = true;
    expect(await _ids(db, 'ола'), isNotEmpty, reason: 'середина слова: «ола» находит «Кола»');
  });

  test('триггеры: вставка, правка ключа, удаление и замена строки не оставляют в индексе лишнего', () async {
    await open();
    await db.replaceProducts([_p(1, name: 'Квас хлебный'), _p(2, name: 'Лимонад')]);
    expect(await _ids(db, 'квас'), ['p1']);
    // правка ключа
    await (db.update(db.products)..where((t) => t.id.equals('p1'))).write(ProductsCompanion(searchKey: Value(SearchMatch.key(['Компот', '', '', '', '']))));
    expect(await _ids(db, 'квас'), isEmpty);
    expect(await _ids(db, 'компот'), ['p1']);
    // замена строки (INSERT OR REPLACE — как при применении ленты изменений)
    await db.applyCatalogChanges(inserts: [_p(1, name: 'Сироп')]);
    expect(await _ids(db, 'компот'), isEmpty);
    expect(await _ids(db, 'сироп'), ['p1']);
    // удаление
    await db.applyCatalogChanges(deletedIds: ['p2']);
    expect(await _ids(db, 'лимонад'), isEmpty);
    final c = (await db.customSelect('SELECT count(*) AS c FROM products_fts_docsize').getSingle()).read<int>('c');
    expect(c, await db.productCount());
  });

  test('миграция: старая база (версия 11, без FTS) открывается новой — товары на месте, индекс построен, поиск работает', () async {
    final dir = await Directory.systemTemp.createTemp('fts1211');
    addTearDown(() => dir.delete(recursive: true));
    final file = File('${dir.path}/old.db');
    var old = AppDatabase(NativeDatabase(file));
    await old.customSelect('SELECT 1').get();
    await _fill(old, 500);
    // «старая» база: без FTS и триггеров, user_version = 11
    await old.customStatement('DROP TRIGGER products_fts_ai');
    await old.customStatement('DROP TRIGGER products_fts_ad');
    await old.customStatement('DROP TRIGGER products_fts_au');
    await old.customStatement('DROP TABLE products_fts');
    await old.customStatement('PRAGMA user_version = 11');
    // и товар, добавленный уже без индекса
    await old.into(old.products).insert(_p(9999, name: 'Старый товар без индекса'));
    await old.close();

    final fresh = AppDatabase(NativeDatabase(file));
    addTearDown(fresh.close);
    await fresh.customSelect('SELECT 1').get();
    expect(fresh.ftsReady, isTrue);
    expect(await fresh.productCount(), 501, reason: 'товары не потеряны');
    final version = (await fresh.customSelect('PRAGMA user_version').getSingle()).read<int>('user_version');
    expect(version, 12);
    expect(await _ids(fresh, 'старый товар'), ['p9999']);
    expect((await _ids(fresh, 'кола')).isNotEmpty, isTrue);
    final c = (await fresh.customSelect('SELECT count(*) AS c FROM products_fts_docsize').getSingle()).read<int>('c');
    expect(c, 501);
  });

  test('нет FTS5 (ftsReady = false): поиск работает как раньше, через LIKE', () async {
    await open();
    await _fill(db, 200);
    db.ftsReady = false;
    expect((await _ids(db, 'кол')).isNotEmpty, isTrue);
    expect((await _ids(db, 'ола')).isNotEmpty, isTrue);
    expect(await db.countProducts('кол'), greaterThan(0));
  });

  test('замер на 15 000 товаров: было (LIKE) / стало (FTS5)', () async {
    await open();
    await _fill(db, 15000);
    final queries = ['кол', 'молоко нур', 'a01234', 'шоколад 3л', 'пеп', 'вода bishkek'];
    Future<int> run(bool fts) async {
      db.ftsReady = fts;
      final sw = Stopwatch()..start();
      for (var r = 0; r < 5; r++) {
        for (final q in queries) {
          await db.searchProducts(q, limit: 400);
          await db.countProducts(q);
        }
      }
      return sw.elapsedMilliseconds;
    }

    await run(true); // прогрев
    final like = await run(false);
    final fts = await run(true);
    // ignore: avoid_print
    print('ЗАМЕР поиск 15 000 товаров (${queries.length} запросов × 5, список + счётчик): LIKE $like мс, FTS5 $fts мс');
    expect(fts, lessThan(like * 2 + 50), reason: 'FTS не должен быть заметно медленнее LIKE');
    db.ftsReady = true;
  });
}
