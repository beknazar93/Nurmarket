import 'package:drift/drift.dart';

import '../api/api_client.dart';
import '../db/database.dart';
import 'part_numbers.dart';

// 2026-11-28 (владелец: «локальная память прайсов/деталей автозапчастей — да»): что известно о номере детали помимо товаров компании —
// справочник деталей сервера (GET api/main/products/part-catalog/?number=), прайсы поставщиков (GET api/main/supplier-prices/search/?number=)
// и свои находки (название и марка, которые подставляли из карточек). Оба метода сервера заданы Умару вопросом 28.11 21:43, ответа нет:
// 404/405 — метода нет (до перезапуска не спрашиваем), 403 — нет права, пусто/сбой связи — тихо остаётся память телефона, пользователю ошибок нет.
// Память — таблица part_refs: срок [ttl], не больше [maxRows] строк; повторный вопрос серверу по тому же номеру — не чаще [refresh].

/// Что известно о детали по номеру (не товар компании).
class PartRefHit {
  /// catalog — справочник сервера, supplier — прайс поставщика, own — своя находка.
  final String source;
  final String number;
  final String name;
  final String brand;
  final String supplier;

  /// Закупочная цена из прайса; показывать только при Session.canSeePurchase.
  final double? price;
  final String currency;
  const PartRefHit({required this.source, this.number = '', this.name = '', this.brand = '', this.supplier = '', this.price, this.currency = ''});

  String get info => brand.isEmpty ? name : '$name · $brand';

  String get refKey => '${name.trim().toLowerCase()}|${brand.trim().toLowerCase()}|${supplier.trim().toLowerCase()}';
}

class PartMemory {
  static const ttl = Duration(days: 30);
  static const refresh = Duration(hours: 24);
  static const maxRows = 3000;
  static const asked = 'asked';

  /// Сервер ответил 404/405 — метода нет; до перезапуска не спрашиваем.
  static bool serverLacksCatalog = false;
  static bool serverLacksPrices = false;

  static void resetForTest() {
    serverLacksCatalog = false;
    serverLacksPrices = false;
  }

  final AppDatabase db;
  final ApiClient? api;
  final DateTime Function() _now;
  PartMemory(this.db, [this.api, DateTime Function()? now]) : _now = now ?? DateTime.now;

  int get _nowMs => _now().millisecondsSinceEpoch;

  /// Свежие записи о номере (не старше [ttl]), без отметки «спрашивали». Своё — первым, потом справочник, потом прайсы.
  Future<List<PartRefHit>> cached(String raw) async {
    final n = PartNumbers.norm(raw);
    if (n.length < 3) return const [];
    final since = _nowMs - ttl.inMilliseconds;
    final rows = await (db.select(db.partRefs)..where((r) => r.number.equals(n) & r.savedAt.isBiggerOrEqualValue(since) & r.source.equals(asked).not())).get();
    const rank = {'own': 0, 'catalog': 1, 'supplier': 2};
    rows.sort((a, b) {
      final x = (rank[a.source] ?? 9).compareTo(rank[b.source] ?? 9);
      return x != 0 ? x : b.savedAt.compareTo(a.savedAt);
    });
    return [
      for (final r in rows) PartRefHit(source: r.source, number: r.display.isEmpty ? r.number : r.display, name: r.name, brand: r.brand, supplier: r.supplier, price: r.price, currency: r.currency),
    ];
  }

  /// Записать находки по номеру (одинаковые — обновляются).
  Future<void> save(String raw, Iterable<PartRefHit> hits) async {
    final n = PartNumbers.norm(raw);
    if (n.length < 3) return;
    final now = _nowMs;
    await db.batch((b) {
      for (final h in hits) {
        if (h.name.trim().isEmpty && h.source != asked) continue;
        b.insert(
          db.partRefs,
          PartRefsCompanion.insert(
            number: n,
            source: h.source,
            refKey: h.refKey,
            name: Value(h.name.trim()),
            brand: Value(h.brand.trim()),
            supplier: Value(h.supplier.trim()),
            price: Value(h.price),
            currency: Value(h.currency.trim()),
            display: Value((h.number.isEmpty ? raw : h.number).trim()),
            savedAt: now,
          ),
          mode: InsertMode.insertOrReplace,
        );
      }
    });
  }

  /// Своя находка: пользователь подставил название и марку к этому номеру (из карточки товара или справочника).
  Future<void> remember(String raw, {required String name, String brand = ''}) =>
      name.trim().isEmpty ? Future.value() : save(raw, [PartRefHit(source: 'own', number: raw.trim(), name: name, brand: brand)]);

  /// Когда сервер последний раз спрашивали об этом номере (null — не спрашивали или давно).
  Future<DateTime?> askedAt(String raw) async {
    final n = PartNumbers.norm(raw);
    final r = await (db.select(db.partRefs)..where((x) => x.number.equals(n) & x.source.equals(asked))).getSingleOrNull();
    return r == null ? null : DateTime.fromMillisecondsSinceEpoch(r.savedAt);
  }

  /// Память + сервер. Спрашивали меньше [refresh] назад или сервера нет — только память (мгновенно и без связи).
  /// Ответ сервера записывается в память; сбой — тихо, остаётся память.
  Future<List<PartRefHit>> lookup(String raw, {Duration timeout = const Duration(seconds: 3)}) async {
    final n = PartNumbers.norm(raw);
    if (n.length < 3) return const [];
    final a = api;
    final last = await askedAt(raw);
    final fresh = last != null && _now().difference(last) < refresh;
    if (a != null && !fresh && !(serverLacksCatalog && serverLacksPrices)) {
      final found = <PartRefHit>[];
      var answered = false;
      if (!serverLacksCatalog) {
        final r = await _ask(a, 'api/main/products/part-catalog/', raw, n, 'catalog', timeout);
        if (r != null) {
          answered = true;
          found.addAll(r);
        }
      }
      if (!serverLacksPrices) {
        final r = await _ask(a, 'api/main/supplier-prices/search/', raw, n, 'supplier', timeout);
        if (r != null) {
          answered = true;
          found.addAll(r);
        }
      }
      if (answered) await save(raw, [...found, PartRefHit(source: asked, number: raw.trim())]);
    }
    await prune();
    return cached(raw);
  }

  /// null — сервер не ответил (нет метода, нет права, нет связи); список (может быть пустым) — ответил.
  Future<List<PartRefHit>?> _ask(ApiClient a, String path, String raw, String n, String source, Duration timeout) async {
    try {
      final data = await a.get(path, query: {'number': raw.trim()}, timeout: timeout).timeout(timeout + const Duration(milliseconds: 500));
      return parse(data, n, source);
    } on ApiException catch (e) {
      if (e.status == 404 || e.status == 405) {
        if (source == 'catalog') {
          serverLacksCatalog = true;
        } else {
          serverLacksPrices = true;
        }
      }
      return null;
    } catch (_) {
      return null; // тайм-аут, нет связи, неожиданный ответ
    }
  }

  static String _text(Map<String, dynamic> m, List<String> keys) {
    for (final k in keys) {
      final v = m[k];
      if (v is Map) {
        final s = (v['name'] ?? v['full_name'] ?? v['title'])?.toString().trim() ?? '';
        if (s.isNotEmpty) return s;
      } else if (v != null && '$v'.trim().isNotEmpty) {
        return '$v'.trim();
      }
    }
    return '';
  }

  /// Строки ответа сервера (список или {results: [...]}) → находки. Строка с номером, не совпадающим с искомым (сервер мог проигнорировать
  /// параметр), отбрасывается; кросс-номера строки (`cross`, `oem`, `numbers`) тоже считаются совпадением.
  static List<PartRefHit> parse(Object? data, String n, String source) {
    final out = <PartRefHit>[];
    for (final m in asList(data)) {
      final number = _text(m, const ['number', 'part_number', 'article', 'oem', 'code']);
      if (number.isNotEmpty && PartNumbers.norm(number) != n) {
        final others = <String>[];
        for (final k in const ['cross', 'cross_numbers', 'oem_numbers', 'numbers']) {
          final v = m[k];
          if (v is List) others.addAll(v.map((e) => '$e'));
          if (v is String) others.addAll(PartNumbers.parseList(v));
        }
        if (!others.any((x) => PartNumbers.norm(x) == n)) continue;
      }
      final name = _text(m, const ['name', 'title', 'product_name', 'description']);
      if (name.isEmpty) continue;
      final priceRaw = m['price'] ?? m['purchase_price'] ?? m['cost'];
      final price = priceRaw is num ? priceRaw.toDouble() : double.tryParse('${priceRaw ?? ''}'.replaceAll(',', '.'));
      out.add(
        PartRefHit(
          source: source,
          number: number,
          name: name,
          brand: _text(m, const ['brand', 'brand_name', 'manufacturer', 'maker']),
          supplier: source == 'supplier' ? _text(m, const ['supplier_name', 'supplier']) : '',
          price: source == 'supplier' && price != null && price > 0 ? price : null,
          currency: source == 'supplier' ? _text(m, const ['currency']) : '',
        ),
      );
      if (out.length >= 20) break;
    }
    return out;
  }

  /// Старше [ttl] — удалить; больше [maxRows] — удалить самые старые.
  Future<void> prune() async {
    final since = _nowMs - ttl.inMilliseconds;
    await (db.delete(db.partRefs)..where((r) => r.savedAt.isSmallerThanValue(since))).go();
    final count = (await (db.selectOnly(db.partRefs)..addColumns([db.partRefs.number.count()])).getSingle()).read(db.partRefs.number.count()) ?? 0;
    if (count > maxRows) {
      await db.customStatement(
        'DELETE FROM part_refs WHERE rowid IN (SELECT rowid FROM part_refs ORDER BY saved_at ASC LIMIT ?)',
        [count - maxRows],
      );
    }
  }

  /// Очистить всю память деталей.
  Future<void> clear() => db.delete(db.partRefs).go();
}
