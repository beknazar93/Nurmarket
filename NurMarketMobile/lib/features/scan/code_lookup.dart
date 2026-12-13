import 'dart:async';
import 'dart:convert';

import 'package:flutter/foundation.dart' show visibleForTesting;

import '../../core/api/api_client.dart';
import '../../core/catalog/part_numbers.dart';
import '../../core/db/database.dart';
import '../sale/catalog_repository.dart';
import '../sale/variant_service.dart';
import 'barcode_lookup.dart';

/// 2026-10-22 (аудит С-4, П7): поиск товара по коду как на ПК (ProductCodeLookup.FindAsync): сначала телефон, потом
/// сервер. Раньше незнакомый код сразу шёл в «Добавить товар?» — товар, заведённый на ПК 1–4 минуты назад (каталог
/// телефона обновляется раз в 5 минут), создавался вторым экземпляром.
class CodeLookup {
  /// Ответ сервера ждём не дольше 2 с — как касса.
  static const serverTimeout = Duration(seconds: 2);

  /// product — найден (qty — вес или штуки этикетки); unavailable — сервер не ответил, «не найден» говорить рано.
  static Future<({Product? product, double? qty, bool unavailable})> find(
    AppDatabase db,
    ApiClient api,
    String raw, {
    bool allowWeightLabel = true,
    bool allowPartNumber = true,
  }) async {
    final local = await db.productByScan(raw, allowWeightLabel: allowWeightLabel, allowPartNumber: allowPartNumber);
    if (local != null) return (product: local.product, qty: local.qty, unavailable: false);
    // 2026-11-05 (М5-12): код устроен как весовая этикетка (13 цифр на «2», верная контрольная цифра), а товара среди весовых нет —
    // на сервере её штрихкода не найдётся (этикетка каждый раз с новым весом), ждать 2 с незачем. Сканер скажет «PLU не найден».
    if (allowWeightLabel && await isScaleLabel(db, raw)) return (product: null, qty: null, unavailable: false);
    return findOnServer(db, api, raw, allowPartNumber: allowPartNumber);
  }

  /// 2026-11-05 (М5-12): это весовая этикетка по правилам компании (в «Одежде» — только с явно записанным префиксом).
  static Future<bool> isScaleLabel(AppDatabase db, String raw) async =>
      parseWeightLabel(normalizeCode(raw), clothing: (await db.getSetting('shop.clothing')) == '1') != null;

  /// 2026-10-30 (владелец: «даже если есть товар, приёмка пишет "неизвестный штрихкод"»): коды, которых сервер только что не знал, —
  /// запоминаем на [missTtl], чтобы пачка сканов одного и того же кода не била сервер запросами. Товар, найденный сервером, кладётся
  /// в базу телефона, поэтому «найден» отдельно не кэшируется. [fresh] (после «Завести товар», «Привязать», «Проверить снова»)
  /// кэш обходит. Между запросами к серверу — пауза не меньше [minGap], сканер при этом не ждёт (поиск идёт после закрытия сканера).
  static const missTtl = Duration(seconds: 20);
  static Duration minGap = const Duration(milliseconds: 250);
  static final Map<String, DateTime> _missed = {};
  static DateTime _lastCall = DateTime.fromMillisecondsSinceEpoch(0);

  @visibleForTesting
  static void clearCache({Duration gap = const Duration(milliseconds: 250)}) {
    minGap = gap;
    _missed.clear();
    _lastCall = DateTime.fromMillisecondsSinceEpoch(0);
  }

  /// 2026-10-30: код для сравнения — только цифры без ведущих нулей («0048745000» и «48745000» — один код); не цифровой — как есть.
  static String canonicalCode(String s) {
    final t = normalizeCode(s);
    if (t.isEmpty || !RegExp(r'^\d+$').hasMatch(t)) return t.toLowerCase();
    return t.replaceFirst(RegExp(r'^0+'), '');
  }

  static Future<({Product? product, double? qty, bool unavailable})> findOnServer(
    AppDatabase db,
    ApiClient api,
    String raw, {
    Duration timeout = serverTimeout,
    bool fresh = false,
    bool allowPartNumber = true,
  }) async {
    final code = normalizeCode(raw);
    if (code.length < 3) return (product: null, qty: null, unavailable: false);
    final missAt = _missed[code];
    if (!fresh && missAt != null && DateTime.now().difference(missAt) < missTtl) return (product: null, qty: null, unavailable: false);
    final forms = barcodeVariants(code).toSet();
    // 2026-10-30: сравнение терпимое к ведущим нулям (EAN-8/UPC-E/GTIN-14 записаны в карточке с нулями или без)
    final canon = {for (final f in forms) canonicalCode(f)}..remove('');
    final wait = minGap - DateTime.now().difference(_lastCall);
    if (wait > Duration.zero) await Future<void>.delayed(wait);
    _lastCall = DateTime.now();
    try {
      final data = await api
          .get('api/main/products/list/', query: {'search': code, 'page': 1, 'page_size': 20}, timeout: timeout)
          .timeout(timeout + const Duration(milliseconds: 500));
      for (final p in asList(data)) {
        final alt = p['alternate_barcodes'] ?? p['alt_barcodes'] ?? p['barcodes'];
        final codes = <String>{
          '${p['barcode'] ?? ''}'.trim(),
          if (alt is List)
            for (final a in alt) (a is Map ? '${a['barcode'] ?? ''}' : '$a').trim(),
        };
        if (!codes.any((c) => forms.contains(c) || canon.contains(canonicalCode(c)))) continue;
        final row = CatalogRepository.mapProduct(p);
        if (row == null) continue;
        await db.upsertProduct(row);
        final saved = await db.productById(row.id.value);
        if (saved != null) {
          _missed.remove(code);
          final hit = await db.productByScan(code, allowWeightLabel: false);
          return (product: saved, qty: hit?.product.id == saved.id ? hit?.qty : null, unavailable: false);
        }
      }
      // 2026-11-28 (владелец: «у всех автозапчастей есть номер детали»): сфера «Автозапчасти» — код, не найденный как штрихкод, ищется как номер детали
      // (артикул, OEM, кросс-номер); сервер номера не нормализует, поэтому второй запрос — с номером без пробелов и дефисов.
      if (allowPartNumber && await db.isAutoparts()) {
        final byPart = await _partOnServer(db, api, code, asList(data), timeout);
        if (byPart != null) {
          _missed.remove(code);
          return (product: byPart, qty: null, unavailable: false);
        }
      }
      // 2026-10-31 (одежда): штрихкод РАЗМЕРА сервер в списке товаров не ищет (search → 0), но products/barcode/{код}/ отдаёт
      // товар и поле variant. Спрашиваем, только если в магазине уже есть размеры или включён режим «Одежда».
      if (await db.hasAnyVariants() || (await db.getSetting('shop.clothing')) == '1') {
        final vr = await VariantService(api, db).variantFromServer(code, timeout: timeout);
        final found = vr.variant == null ? null : await db.productById(vr.variant!.productId);
        if (found != null) {
          _missed.remove(code);
          return (product: found, qty: null, unavailable: false);
        }
      }
      _missed[code] = DateTime.now();
      return (product: null, qty: null, unavailable: false);
    } catch (_) {
      // нет связи, сервер не ответил за 2 с или ответил ошибкой
      return (product: null, qty: null, unavailable: true);
    }
  }
}

/// 2026-11-28: товар с номером детали [code] среди ответа сервера [first] (запрос `search=code`), а если там нет и запись номера отличается
/// от нормализованной (CZ-031 ↔ CZ031) — среди ответа второго запроса. Совпадение только точное, в нормализованном виде. Нашли — в базу телефона и вернули.
Future<Product?> _partOnServer(AppDatabase db, ApiClient api, String code, List<Map<String, dynamic>> first, Duration timeout) async {
  final n = PartNumbers.norm(code);
  if (n.length < 3) return null;
  Map<String, dynamic>? pick(List<Map<String, dynamic>> list) {
    final hits = list.where((p) {
      if (p['kind'] == 'service') return false;
      final article = '${p['article'] ?? p['sku'] ?? ''}';
      return PartNumbers.norm(article) == n || PartNumbers.fromProduct(p).contains(n);
    }).toList();
    if (hits.isEmpty) return null;
    hits.sort((a, b) => num0(b, 'quantity').compareTo(num0(a, 'quantity')));
    return hits.first;
  }

  var hit = pick(first);
  if (hit == null && n != code.trim()) {
    final data = await api.get('api/main/products/list/', query: {'search': n, 'page': 1, 'page_size': 20}, timeout: timeout).timeout(timeout + const Duration(milliseconds: 500));
    hit = pick(asList(data));
  }
  if (hit == null) return null;
  final row = CatalogRepository.mapProduct(hit);
  if (row == null) return null;
  await db.upsertProduct(row);
  return db.productById(row.id.value);
}

/// 2026-10-22 (аудит П7): правила весовых этикеток — из настроек компании NurCRM и общей настройки телефонов
/// компании; копия на телефоне (scale.rules), чтобы этикетки читались и без связи.
class ScaleRulesLoader {
  static const _cacheKey = 'scale.rules';
  static const sharedPath = 'api/main/app-settings/nurmarket-mobile/';
  static const sharedKey = 'ScaleLabelPrefixes';
  static DateTime _loadedAt = DateTime(2000);
  static bool _cacheRead = false;

  /// 2026-10-29 (полная изоляция аккаунтов): правила весовых этикеток прошлого магазина забываются, у нового читаются заново.
  static void forgetAccount() {
    _loadedAt = DateTime(2000);
    _cacheRead = false;
    ScaleRules.current = const ScaleRules();
  }

  /// Копия с телефона (быстро), потом сервер — не чаще раза в 10 минут.
  static Future<void> ensure(AppDatabase db, ApiClient api) async {
    if (!_cacheRead) {
      _cacheRead = true;
      final cached = await db.getSetting(_cacheKey);
      if (cached != null && cached.isNotEmpty) ScaleRules.current = ScaleRules.fromJson(cached);
    }
    if (DateTime.now().difference(_loadedAt) < const Duration(minutes: 10)) return;
    _loadedAt = DateTime.now();
    var rules = ScaleRules.current;
    try {
      var company = await api.get('api/users/settings/company/', timeout: const Duration(seconds: 6));
      if (company is Map && company['data'] is Map) company = company['data'];
      if (company is Map) {
        String? str(String k) => company[k] is String && (company[k] as String).trim().isNotEmpty ? (company[k] as String).trim().toLowerCase() : null;
        rules = rules.copyWith(layout: str('scale_barcode_layout'), mode: str('scale_barcode_mode'), amountUnit: str('scale_barcode_amount_unit'));
      }
    } catch (_) {
      // нет связи — остаются прежние правила
    }
    try {
      final shared = await api.getShared(sharedPath, timeout: const Duration(seconds: 8)).timeout(const Duration(seconds: 6)); // 2026-12-11: общий запрос при входе
      final settings = shared is Map && shared['settings'] is Map ? shared['settings'] as Map : null;
      final pref = settings?[sharedKey];
      if (pref is Map) {
        rules = rules.copyWith(amountPrefixes: ScaleRules.parsePrefixes(pref['amount']), weightPrefixes: ScaleRules.parsePrefixes(pref['weight']));
      }
    } catch (_) {}
    ScaleRules.current = rules;
    await db.setSetting(_cacheKey, jsonEncode(rules.toJson()));
  }

  /// Записать префиксы для всех телефонов компании (окно «Этикетки весов» сканера).
  static Future<void> savePrefixes(AppDatabase db, ApiClient api, Set<String> amount, Set<String> weight) async {
    api.forgetShared(sharedPath); // 2026-12-11
    await api.patch(sharedPath, body: {
      sharedKey: {'amount': amount.toList()..sort(), 'weight': weight.toList()..sort()},
    });
    ScaleRules.current = ScaleRules.current.copyWith(amountPrefixes: amount, weightPrefixes: weight);
    await db.setSetting(_cacheKey, jsonEncode(ScaleRules.current.toJson()));
  }
}
