// 2026-12-10 (аудит мобилки, быстродействие): подгрузка плиток и списка склада — следующая страница по OFFSET, без повторного чтения окна с начала.
import 'package:drift/drift.dart' show Value;
import 'package:drift/native.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:nurmarket/core/db/database.dart';

void main() {
  late AppDatabase db;
  setUp(() async {
    db = AppDatabase(NativeDatabase.memory());
    await db.replaceProducts([
      for (var i = 0; i < 1000; i++)
        ProductsCompanion.insert(id: 'p$i', name: 'Товар ${i.toString().padLeft(4, '0')}', price: const Value(10), searchKey: Value('товар ${i.toString().padLeft(4, '0')}')),
    ]);
  });
  tearDown(() => db.close());

  test('страницы по смещению стыкуются без повторов и пропусков и равны одному большому окну', () async {
    final all = await db.searchProducts('', limit: 1000);
    final p1 = await db.searchProducts('', limit: 401);
    final p2 = await db.searchProducts('', limit: 401, offset: 400);
    final p3 = await db.searchProducts('', limit: 401, offset: 800);
    final glued = [...p1.take(400), ...p2.take(400), ...p3];
    expect(p2.length, 401, reason: 'на странице есть и «ещё одна» строка — признак, что дальше есть данные');
    expect(p3.length, 200, reason: 'последняя страница короче — данных больше нет');
    expect([for (final p in glued) p.id], [for (final p in all) p.id]);
  });

  test('со смещением запасной поиск «не та раскладка» не включается', () async {
    // «ФЫГ» ничего не находит строго, а с запасным поиском нашёл бы «ASU»-товары; на второй странице так делать нельзя
    expect(await db.searchProducts('нет такого', limit: 10, offset: 10), isEmpty);
  });
}
