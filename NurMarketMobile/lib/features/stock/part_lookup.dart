import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../core/api/api_client.dart';
import '../../core/catalog/auto_part.dart';
import '../../core/catalog/part_memory.dart';
import '../../core/catalog/part_numbers.dart';
import '../../core/db/database.dart';
import '../../core/providers.dart';
import '../sale/catalog_repository.dart';

/// 2026-11-28: память деталей по номеру (справочник, прайсы поставщиков, свои находки) — PartMemory.
final partMemoryProvider = Provider((ref) => PartMemory(ref.watch(databaseProvider), ref.watch(apiProvider)));

// 2026-11-28 (владелец: «добавление товара по каталожным номерам: как при сканере сразу выходили название и марка»): поиск товара компании по номеру детали
// при создании карточки в сфере «Автозапчасти». Ищем только в каталоге КОМПАНИИ: телефон (артикул, OEM, кросс-номера из ключа поиска) и сервер
// (`products/list/?search=`: сервер ищет и по значениям атрибутов). Общего справочника запчастей по номеру в API телефона нет (global-barcode — только по штрихкоду) —
// вопрос Умару: нужен ли такой поиск.

/// Найденный товар компании с тем, что подставляется в новую карточку.
class PartMatch {
  final String id;
  final String name;
  final String brand;
  final String category;
  final String unit;
  final double quantity;
  final AutoPartData part;

  /// 2026-11-28 (память деталей): откуда находка — company (товар компании, [id] не пустой), catalog (справочник сервера), supplier (прайс поставщика),
  /// own (своя прошлая находка). У не-товаров [id] пустой: «Открыть / приход» нет, только «Подставить».
  final String source;
  final String supplier;

  /// Закупочная цена из прайса — показывать только при Session.canSeePurchase.
  final double? price;
  final String currency;
  const PartMatch({
    required this.id,
    required this.name,
    this.brand = '',
    this.category = '',
    this.unit = '',
    this.quantity = 0,
    this.part = const AutoPartData(),
    this.source = 'company',
    this.supplier = '',
    this.price,
    this.currency = '',
  });

  /// Товар компании (есть карточка).
  bool get isProduct => id.isNotEmpty;

  factory PartMatch.fromRef(PartRefHit h) =>
      PartMatch(id: '', name: h.name, brand: h.brand, source: h.source, supplier: h.supplier, price: h.price, currency: h.currency, part: AutoPartData(partNo: h.number));

  /// «Название · Марка» для плашки.
  String get info => brand.isEmpty ? name : '$name · $brand';

  static String brandOf(Map<String, dynamic> p) {
    final b = p['brand'];
    return (str(p, 'brand_name') ?? (b is Map ? b['name']?.toString() : (b is String ? b : null)) ?? '').trim();
  }

  factory PartMatch.fromServer(Map<String, dynamic> p) {
    final cat = p['category'];
    return PartMatch(
      id: str(p, 'id') ?? '',
      name: (str(p, 'name') ?? str(p, 'title') ?? '').trim(),
      brand: brandOf(p),
      category: (cat is Map ? cat['name']?.toString() : (str(p, 'category_name') ?? str(p, 'category'))) ?? '',
      unit: (str(p, 'unit') ?? '').trim(),
      quantity: num0(p, 'quantity'),
      part: AutoPartData.fromServer(p),
    );
  }
}

class PartLookup {
  /// Минимум знаков номера, с которого начинается поиск.
  static const minLength = 3;

  static bool matches(Map<String, dynamic> p, String n) {
    if (p['kind'] == 'service') return false;
    return PartNumbers.norm('${p['article'] ?? p['sku'] ?? ''}') == n || PartNumbers.fromProduct(p).contains(n);
  }

  /// Товары компании с этим номером (артикул, OEM или кросс-номер, как ввели или без пробелов и дефисов), сначала те, что в наличии. Нет связи — только телефон.
  /// Сервер сам не нормализует номера, поэтому при отличии записи от нормализованной идёт второй запрос с нормализованным номером.
  /// 2026-11-28: [memory] — память деталей (справочник, прайсы, свои находки): их строки идут после товаров компании, без повторов «название · марка».
  static Future<List<PartMatch>> find(AppDatabase db, ApiClient api, String raw, {Duration timeout = const Duration(seconds: 3), int max = 5, PartMemory? memory, int maxRefs = 5}) async {
    final n = PartNumbers.norm(raw);
    if (n.length < minLength) return const [];
    final found = <String, PartMatch>{};
    Future<void> ask(String query) async {
      final data = await api.get('api/main/products/list/', query: {'search': query, 'page': 1, 'page_size': 20}, timeout: timeout).timeout(timeout + const Duration(milliseconds: 500));
      for (final p in asList(data)) {
        if (!matches(p, n)) continue;
        final m = PartMatch.fromServer(p);
        if (m.id.isEmpty || m.name.isEmpty || found.containsKey(m.id)) continue;
        found[m.id] = m;
        final row = CatalogRepository.mapProduct(p);
        if (row != null) await db.upsertProduct(row); // карточка нужна телефону, если её откроют
      }
    }

    try {
      await ask(raw.trim());
      if (found.isEmpty && n != raw.trim()) await ask(n);
    } catch (_) {
      // нет связи / сервер не ответил — остаётся база телефона
    }
    final local = await db.productsByPartNumber(raw);
    for (final p in local) {
      if (found.containsKey(p.id)) continue;
      found[p.id] = PartMatch(id: p.id, name: p.name, category: p.category, unit: p.unit, quantity: p.quantity, part: AutoPartData(partNo: p.sku ?? ''));
    }
    final list = (found.values.toList()..sort((a, b) => b.quantity.compareTo(a.quantity))).take(max).toList();
    if (memory != null) {
      final seen = {for (final m in list) m.info.toLowerCase()};
      var refs = 0;
      for (final h in await memory.lookup(raw, timeout: timeout)) {
        // прайсы разных поставщиков на одну деталь — разные строки (цена своя); остальное без повторов «название · марка»
        final key = h.source == 'supplier' ? '${h.info}|${h.supplier}'.toLowerCase() : h.info.toLowerCase();
        if (refs >= maxRefs || !seen.add(key)) continue;
        list.add(PartMatch.fromRef(h));
        refs++;
      }
    }
    return list;
  }
}
