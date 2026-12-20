import 'dart:async';
import 'dart:convert';

import '../../core/shop_mode.dart';
import 'package:dio/dio.dart' show DioMediaType, FormData, MultipartFile;
import 'package:flutter/material.dart';
import 'package:flutter/services.dart' show HardwareKeyboard, KeyEvent, KeyDownEvent;
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';
import 'package:mobile_scanner/mobile_scanner.dart';
import 'package:uuid/uuid.dart';

import '../../core/ai/assistant/ai_handles.dart';
import '../../core/ai/assistant/tool_registry.dart' show ToolStatus;
import '../../core/api/api_client.dart';
import '../../core/catalog/auto_part.dart';
import '../../core/catalog/part_numbers.dart';
import '../../core/sync/supplier_cache.dart';
import '../../core/catalog/global_products.dart';
import '../../core/db/database.dart';
import '../../core/hw/hw_scanner.dart';
import '../../core/invoice/invoice_match.dart' show InvoiceGuard;
import '../../core/providers.dart';
import '../../core/util/price_limits.dart';
import '../../core/util/product_picker.dart';
import '../../core/util/ui.dart';
import '../../core/util/audit.dart';
import '../../l10n/app_localizations.dart';
import '../scan/barcode_lookup.dart';
import '../scan/code_lookup.dart';
import '../scan/repeat_scan_dialog.dart';
import '../scan/repeat_scan_guard.dart';
import '../stock/auto_part_form.dart' show partSourceText;
import '../stock/part_lookup.dart';
import '../stock/part_photo.dart';
import '../stock/product_edit_repository.dart' show isWeightUnit;
import '../stock/receive_units.dart';
import '../stock/unit_picker.dart';
import '../terminal/terminal_hotkeys.dart' show TerminalKeyDecoder;
import '../terminal/terminal_mode.dart' show terminalModeProvider;
import 'ai_procurement_logic.dart' show priceRiseLabel, priceRisePercent;
import 'receive_wide.dart';
import '../../core/units.dart';

/// Строка приёмки администратора: количество, закупка и продажа.
class ReceiveLine {
  String productId;
  final String name;
  final String barcode;
  final String unit;
  final double before;
  final double oldCost;
  final double oldPrice;
  double qty;
  double cost;
  double price;
  final bool isNew;

  /// 13.10: категория нового товара (массовая загрузка).
  final String category;

  /// 2026-10-29: бренд нового товара (из справочника NurCRM при массовой загрузке); пусто — не отправляется.
  final String brand;

  /// 2026-10-29: новый товар весовой (кг/г) — создаётся с is_weight и PLU, как «Новый товар». По умолчанию false: накладные
  /// и обычная приёмка работают как раньше.
  final bool weight;

  /// 2026-11-20 (накладная умной камеры: «Асу» и «Асу клубника» — один товар): дополнительные штрихкоды нового товара — варианты
  /// (вкус, цвет): {barcode, name = вариант, quantity = 0}, как у карточки «Новый товар»; [note] — разбивка прихода по вариантам
  /// («клубника 5, лимон 3») для журнала: на сервере остаток один на товар.
  final List<Map<String, Object>> altBarcodes;
  final String note;

  /// 2026-11-28 (сфера «Автозапчасти», подсказка по номеру в приёмке): номер детали новой строки — новый товар создаётся с article / attributes
  /// (AutoPartData.createFields), как из «Нового товара». Пусто — тело создания прежнее.
  final AutoPartData part;

  // 2026-10-22 (мобилка, админ, П8/П12): исход прошлой попытки — как PendingStockPatch и проверка «товар уже создан»
  // кассы (PurchaseReceivingService, BulkImportWindow). Строка живёт до успеха, повтор не задваивает.
  /// Создание товара осталось без ответа (обрыв, 5xx) — перед повтором ищем товар на сервере.
  bool createUnknown = false;

  /// PATCH остатка без ответа: остаток до прибавки и записанный остаток.
  double? pendingPre;
  double? pendingTarget;

  /// Строка проведена (остаток записан сервером).
  bool posted = false;
  ReceiveLine({
    required this.productId,
    required this.name,
    this.barcode = '',
    this.unit = 'шт',
    this.before = 0,
    this.oldCost = 0,
    this.oldPrice = 0,
    this.qty = 1,
    this.cost = 0,
    this.price = 0,
    this.isNew = false,
    this.category = '',
    this.brand = '',
    this.weight = false,
    this.altBarcodes = const [],
    this.note = '',
    this.part = const AutoPartData(),
  });
  double get markup => cost > 0 ? (price - cost) / cost * 100 : 0;

  /// 2026-11-06 (жалоба «Орук маркет»: цена «закупка + 20 %» ставилась молча): цену существующего товара отправляем на сервер
  /// и в базу телефона, только если её изменили в этом приходе и она задана. Пустую (0) цену и прежнюю не трогаем.
  bool get priceChanged => !isNew && price > 0 && (price - oldPrice).abs() > 0.004;
}

/// 2026-10-27: строки и поставщик из «Загрузить накладную» — передаются в обычный экран прихода (проведение — прежним путём).
/// [onPosted] вызывается, когда приход проведён целиком (накладная записывается как «загружена»).
class ReceiveHandoff {
  final List<ReceiveLine> lines;
  final String? supplierId;

  /// 2026-10-27 (ревью Ск-5): название поставщика накладной (для вопроса, если в приходе выбран другой) и ключи защиты от
  /// повторной накладной (проверяются ещё раз перед проведением, Ск-2).
  final String supplierName;
  final List<String> invoiceKeys;
  final VoidCallback? onPosted;
  const ReceiveHandoff(this.lines, {this.supplierId, this.supplierName = '', this.invoiceKeys = const [], this.onPosted});
}

/// 2026-11-21: примечание к приходу — «Асу: клубника 5, лимон 3; …» по строкам с вариантами, не длиннее 1500 знаков (сервер берёт 2000).
String receiptComment(Iterable<ReceiveLine> lines) {
  final t = [for (final l in lines) if (l.note.isNotEmpty) '${l.name}: ${l.note}'].join('; ');
  return t.length > 1500 ? t.substring(0, 1500) : t;
}

/// Количество — до 3 знаков (граммы).
double roundQty(double v) => (v * 1000).round() / 1000;

/// 2026-11-06 (жалоба «Орук маркет»): цену продажи голосом молча не ставим (раньше: не ниже закупки + 20 %, товару без цены
/// 30 → 36). Названа ([named] > 0) — берём её; не названа — прежняя цена товара остаётся как есть; у товара нет цены и её
/// не назвали — null (ассистент переспрашивает «Какая цена продажи?»).
double? aiReceivePrice(double? named, double oldPrice) => named != null && named > 0 ? named : (oldPrice > 0 ? oldPrice : null);

/// 13.10, макеты ПР2, ПР4–ПР6: приёмка на телефоне администратора — тем же путём, что касса (PurchaseReceivingService):
/// с поставщиком — документ прихода POST api/main/suppliers/{id}/receipt/ (остаток прибавляет сервер), изменённая цена
/// продажи — PATCH товара; без поставщика — остаток, закупка и цена прямо в товар (свежий остаток с сервера + принятое).
class AdminReceiveRepository {
  final ApiClient api;
  final AppDatabase db;

  /// 2026-10-27: справочник готовых наименований NurCRM (встроенная копия + сервер по штрихкоду); null — старый путь, только сервер.
  final GlobalProducts? catalog;
  AdminReceiveRepository(this.api, this.db, [this.catalog]);

  // 2026-11-28 (жалоба владельца: «если интернет пропал, поставщики не грузятся»): без связи — сохранённая копия (SupplierCache)
  Future<List<(String id, String name)>> suppliers() async {
    final data = await SupplierCache.fetch(api, db);
    return [
      for (final m in asList(data))
        if ((str(m, 'id') ?? '').isNotEmpty) (str(m, 'id')!, str(m, 'full_name') ?? str(m, 'name') ?? str(m, 'llc') ?? str(m, 'phone') ?? ''),
    ];
  }

  /// 14.10: поставщики с телефоном — для «Заказа поставщику» (отправка в WhatsApp).
  Future<List<(String id, String name, String phone)>> supplierContacts() async {
    final data = await SupplierCache.fetch(api, db); // 2026-11-28: без связи — сохранённая копия
    return [
      for (final m in asList(data))
        if ((str(m, 'id') ?? '').isNotEmpty)
          (str(m, 'id')!, str(m, 'full_name') ?? str(m, 'name') ?? str(m, 'llc') ?? str(m, 'phone') ?? '', str(m, 'phone') ?? ''),
    ];
  }

  /// 14.10: товары, которые приходовали от этого поставщика (приходы suppliers/receipts/ — с сайта и с касс), как
  /// LoadSupplierProductsAsync кассы: поставщик — по id, у старых приходов без id — по названию.
  Future<Set<String>> supplierProductIds(String? supplierId, String supplierName) async {
    final ids = <String>{};
    final name = supplierName.trim().toLowerCase();
    for (var page = 1; page <= 5; page++) {
      final data = await api.get('api/main/suppliers/receipts/', query: {'page': page, 'limit': 100});
      for (final r in asList(data)) {
        final sid = str(r, 'supplier') ?? str(r, 'supplier_id');
        final sname = (str(r, 'supplier_name') ?? '').trim().toLowerCase();
        final ours = (sid != null && sid == supplierId) || (sid == null || supplierId == null) && sname.isNotEmpty && sname == name;
        final items = r['items'];
        if (!ours || items is! List) continue;
        for (final it in items) {
          if (it is Map) {
            final pid = str(it.cast<String, dynamic>(), 'product_id') ?? str(it.cast<String, dynamic>(), 'product');
            if (pid != null) ids.add(pid);
          }
        }
      }
      if (data is! Map || data['next'] == null) break;
    }
    return ids;
  }

  /// Название из общей базы NurCRM по штрихкоду (как «новый товар» на кассе); null — не нашли.
  Future<String?> globalName(String barcode) async {
    if (catalog != null) return (await catalog!.find(barcode))?.name;
    try {
      final data = await api.get('api/main/products/global-barcode/${Uri.encodeComponent(barcode)}/');
      if (data is Map) {
        final m = (data['product'] is Map ? data['product'] as Map : data).cast<String, dynamic>();
        return str(m, 'name');
      }
    } on ApiException {
      // нет в общей базе
    }
    return null;
  }

  /// 13.10, макет Н4: из общей базы NurCRM — название, категория, бренд (как карточка товара кассы); null — не нашли.
  Future<({String name, String? category, String? brand})?> globalInfo(String barcode) async {
    // 2026-10-27: сначала встроенный справочник (работает без связи), потом сервер — это делает GlobalProducts.find
    final g = await catalog?.find(barcode);
    if (g != null) return (name: g.name, category: g.category.isEmpty ? null : g.category, brand: g.brand.isEmpty ? null : g.brand);
    if (catalog != null) return null;
    try {
      final data = await api.get('api/main/products/global-barcode/${Uri.encodeComponent(barcode)}/');
      if (data is Map) {
        final m = (data['product'] is Map ? data['product'] as Map : data).cast<String, dynamic>();
        final name = str(m, 'name');
        if (name == null) return null;
        String? text(String k) => m[k] is Map ? str((m[k] as Map).cast<String, dynamic>(), 'name') : str(m, k);
        return (name: name, category: text('category'), brand: text('brand'));
      }
    } on ApiException {
      // нет в общей базе
    }
    return null;
  }

  /// kind — product | service (13.10, макет Н8: услуга без остатка); category — название категории.
  ///
  /// 13.10, владелец: «создание нового товара — поставщик, оптовая и розничная цена, доп. штрихкоды, фото».
  /// wholesale — оптовая цена; altBarcodes — доп. штрихкоды как у кассы (BuildAlternateBarcodes): {barcode, name, quantity}
  /// — штрихкод упаковки: скан добавляет quantity штук.
  Future<String> createProduct(
    ReceiveLine l, {
    String kind = 'product',
    String? category,
    String? brand,
    double? wholesale,
    List<Map<String, Object>>? altBarcodes,
    String? description,
    bool isWeight = false,
    int? plu,
    List<Map<String, Object?>>? packages,
    Map<String, Object?>? extra,
  }) async {
    final body = <String, Object?>{
      'name': l.name.trim(),
      'unit': l.unit,
      // 2026-10-22 (мобилка, админ, П10): «кг» — весовой товар с PLU (как BuildProductBody кассы); раньше всегда штучный
      'is_weight': isWeight,
      if (isWeight && plu != null) 'plu': plu,
      'quantity': 0,
      'kind': kind,
      if (category != null && category.trim().isNotEmpty) 'category_name': category.trim(),
      if (brand != null && brand.trim().isNotEmpty) 'brand_name': brand.trim(),
      if (wholesale != null && wholesale > 0) 'wholesale_price': wholesale.toStringAsFixed(2),
      if (altBarcodes != null && altBarcodes.isNotEmpty) 'alternate_barcodes': altBarcodes,
      if (description != null && description.trim().isNotEmpty) 'description': description.trim(),
      // 2026-10-27 (М4): поштучная продажа из упаковки — packages_input, как BuildProductBody кассы
      if (packages != null && packages.isNotEmpty) 'packages_input': packages,
      'barcode': l.barcode.isEmpty ? null : l.barcode,
      'purchase_price': purchaseText(l.cost), // 2026-11-05 (аудит №3, М4-13): до 4 знаков
      'price': l.price.toStringAsFixed(2),
      'stock': false,
      'promotion_rules_input': <Object>[],
      // 2026-11-28 (сфера «Автозапчасти»): article, attributes, storage_location — только когда блок «Автозапчасть» заполнен; у остальных тело не меняется
      ...?extra,
    };
    ApiException? last;
    for (final path in ['api/main/products/create-manual/', 'api/main/products/list/', 'api/main/products/']) {
      try {
        final r = await api.post(path, body: body);
        final m = r is Map ? r.cast<String, dynamic>() : <String, dynamic>{};
        final id = str(m, 'id') ?? (m['product'] is Map ? (m['product'] as Map)['id']?.toString() : null);
        if (id != null && id.isNotEmpty) return id;
      } on ApiException catch (e) {
        if (e.status != 404 && e.status != 405) rethrow;
        last = e;
      }
    }
    throw last ?? ApiException('Товар не создан');
  }

  /// 2026-10-22 (мобилка, админ, П10): PLU нового весового товара — как ProductEditDialog кассы и сайт: число весовых
  /// товаров + 1 (без связи — по базе телефона), занятые в каталоге номера пропускаются (иначе сервер отвечает 400
  /// «Этот PLU уже используется»).
  /// Вписанный PLU или следующий свободный.
  Future<int> nextPluOr(String typed) async {
    final n = int.tryParse(typed.trim());
    return n != null && n > 0 ? n : nextPlu();
  }

  Future<int> nextPlu() async {
    var count = -1;
    try {
      final data = await api.get('api/main/products/list/', query: {'is_weight': 'true', 'page': 1, 'page_size': 1});
      if (data is Map && data['count'] is num) count = (data['count'] as num).toInt();
    } on ApiException {
      // нет связи — по базе телефона
    }
    if (count < 0) {
      final r = await db.customSelect('SELECT COUNT(*) AS c FROM products WHERE is_weight = 1', readsFrom: {db.products}).getSingle();
      count = r.read<int>('c');
    }
    final used = {
      for (final r in await db.customSelect("SELECT plu FROM products WHERE plu IS NOT NULL AND plu <> ''", readsFrom: {db.products}).get())
        int.tryParse((r.data['plu'] ?? '').toString().trim()) ?? 0,
    };
    var n = count + 1;
    while (used.contains(n)) {
      n++;
    }
    return n;
  }

  /// Фото в карточку товара — POST products/{id}/images/ (поле image, is_primary), как UploadProductImageAsync кассы.
  Future<void> uploadImage(String productId, List<int> bytes, {bool primary = false}) async {
    FormData form() => FormData.fromMap({
      'image': MultipartFile.fromBytes(bytes, filename: 'photo.jpg', contentType: DioMediaType('image', 'jpeg')),
      'is_primary': primary ? 'true' : 'false',
    });
    try {
      await api.post('api/main/products/$productId/images/', body: form(), timeout: const Duration(seconds: 60));
    } on ApiException catch (e) {
      // после обновления входа тело запроса нельзя отправить второй раз — собираем заново
      if (e.status == 401) {
        await api.post('api/main/products/$productId/images/', body: form(), timeout: const Duration(seconds: 60));
      } else {
        rethrow;
      }
    }
  }

  /// 2026-10-22 (мобилка, админ): ответ потерялся (обрыв, тайм-аут, 5xx, 408, 429) — операция могла пройти. Как
  /// PendingIdempotencyKey.IsOutcomeUnknown кассы.
  static bool outcomeUnknown(Object e) => e is! ApiException || e.status == null || e.status == 408 || e.status == 429 || e.status! >= 500;

  /// 2026-10-22 (мобилка, админ, П8): ключ повтора прихода от поставщика — как _pendingReceiptKey кассы. Пока исход
  /// прошлой попытки с тем же составом неизвестен, повтор идёт ТЕМ ЖЕ ключом (сервер, знающий поле, не проведёт приход
  /// второй раз). Хранится в базе телефона 24 часа — переживает закрытие экрана.
  static const pendingReceiptKeySetting = 'receive.pendingKey';

  /// 2026-11-05 (аудит №3, М4-05): pendingPre/pendingTarget хранились только в памяти строки — после тайм-аута и закрытия экрана тот же приход
  /// с нового экрана прибавлялся второй раз. Теперь метка (остаток до, записываемый, время) лежит в настройках телефона по товару и
  /// действует сутки; очищается, когда прибавка подтверждена или отвергнута.
  static String _pendingKey(String productId) => 'receive.stockPatch.$productId';

  Future<void> _loadPending(ReceiveLine l) async {
    if (l.pendingTarget != null && l.pendingPre != null) return;
    try {
      final raw = await db.getSetting(_pendingKey(l.productId));
      if (raw == null || raw.isEmpty) return;
      final m = (jsonDecode(raw) as Map).cast<String, dynamic>();
      final at = DateTime.tryParse('${m['at']}');
      if (at == null || DateTime.now().difference(at) > const Duration(hours: 24)) return;
      l.pendingPre = (m['pre'] as num).toDouble();
      l.pendingTarget = (m['target'] as num).toDouble();
    } catch (_) {
      // испорченная метка — как будто её нет
    }
  }

  Future<void> _savePending(ReceiveLine l) async {
    try {
      final has = l.pendingPre != null && l.pendingTarget != null;
      await db.setSetting(
        _pendingKey(l.productId),
        has ? jsonEncode({'pre': l.pendingPre, 'target': l.pendingTarget, 'at': DateTime.now().toIso8601String()}) : '',
      );
    } catch (_) {
      // база недоступна — работаем как раньше, по метке в памяти
    }
  }

  static String receiptSignature(String supplierId, bool paidNow, List<ReceiveLine> ready) =>
      '$supplierId|$paidNow|${(ready.map((l) => '${l.productId}:${l.qty.toStringAsFixed(3)}:${l.cost.toStringAsFixed(2)}').toList()..sort()).join(';')}';

  Future<String> receiptKey(String signature) async {
    try {
      final raw = await db.getSetting(pendingReceiptKeySetting);
      if (raw != null && raw.isNotEmpty) {
        final m = (jsonDecode(raw) as Map).cast<String, dynamic>();
        final at = DateTime.tryParse(m['at'] as String? ?? '');
        if (m['sig'] == signature && m['key'] is String && at != null && DateTime.now().difference(at) < const Duration(hours: 24)) {
          return m['key'] as String;
        }
      }
    } catch (_) {
      // испорченная запись — новый ключ
    }
    final key = const Uuid().v4();
    await db.setSetting(pendingReceiptKeySetting, jsonEncode({'key': key, 'sig': signature, 'at': DateTime.now().toIso8601String()}));
    return key;
  }

  /// 2026-10-22 (мобилка, админ, П8/П10/П12): товар, созданный прошлой попыткой без ответа, — ищем на сервере по
  /// штрихкоду, без штрихкода — по точному названию. null — не нашли (или нет связи).
  Future<String?> findCreated(String name, String barcode) async {
    final code = barcode.trim();
    final title = name.trim().toLowerCase();
    try {
      final data = await api.get('api/main/products/list/', query: {'search': code.isNotEmpty ? code : name.trim(), 'page': 1, 'page_size': 20});
      for (final p in asList(data)) {
        final id = str(p, 'id');
        if (id == null || id.isEmpty) continue;
        if (code.isNotEmpty ? (str(p, 'barcode') ?? '').trim() == code : (str(p, 'name') ?? '').trim().toLowerCase() == title) return id;
      }
    } on ApiException {
      // нет связи — не знаем
    }
    return null;
  }

  /// Провести приход. Возвращает (принято строк, ошибки). У проведённых строк — [ReceiveLine.posted].
  /// 2026-10-22 (мобилка, админ, П12): [setStock] — «Задать остаток» (как массовая загрузка кассы: остаток заменяется),
  /// иначе количество прибавляется. Только без поставщика.
  Future<(int, List<String>)> post(List<ReceiveLine> lines, String? supplierId, bool paidNow, {bool setStock = false, AppLocalizations? l10n}) async {
    final errors = <String>[];
    for (final l in lines.where((l) => l.productId.isEmpty)) {
      // 2026-10-22 (мобилка, админ): прошлое создание без ответа — товар мог появиться; второй не создаём
      if (l.createUnknown) {
        final found = await findCreated(l.name, l.barcode);
        if (found != null) {
          l.productId = found;
          l.createUnknown = false;
          continue;
        }
      }
      try {
        // 2026-10-29: весовой товар массовой загрузки/приёмки — с is_weight и PLU (раньше «кг» создавалось штучным)
        l.productId = await createProduct(
          l,
          category: l.category,
          brand: l.brand,
          isWeight: l.weight,
          plu: l.weight ? await nextPlu() : null,
          altBarcodes: l.altBarcodes,
          extra: l.part.isEmpty ? null : l.part.createFields(), // 2026-11-28: деталь из подсказки по номеру — с номером детали
        );
        l.createUnknown = false;
      } on ApiException catch (e) {
        if (outcomeUnknown(e)) l.createUnknown = true;
        errors.add('${l.name}: ${e.message}');
      }
    }
    final ready = lines.where((l) => l.productId.isNotEmpty && l.qty > 0 && !l.posted).toList();
    if (ready.isEmpty) return (0, errors);
    var posted = 0;
    // 14.10, проверка логики: остаток и цена на телефоне — только у проведённых строк (раньше и у тех, что сервер не принял).
    final done = <ReceiveLine>[];
    if (supplierId != null) {
      final key = await receiptKey(receiptSignature(supplierId, paidNow, ready));
      try {
        await api.post(
          'api/main/suppliers/$supplierId/receipt/',
          body: {
            'items': [
              for (final l in ready) {'product': l.productId, 'qty': l.qty, 'purchase_price': l.cost},
            ],
            'payment_type': paidNow ? 'cash' : 'debt',
            if (paidNow) 'cashbox_role': 'expense_variable',
            'idempotency_key': key,
            // 2026-11-21 (Умар): comment сохраняется (до 2000 знаков) — сюда разбивка прихода по вкусам/вариантам
            if (receiptComment(ready).isNotEmpty) 'comment': receiptComment(ready),
          },
        );
      } on ApiException catch (e) {
        // отказ по существу — следующая попытка будет новым приходом; без ответа — ключ остаётся для повтора
        if (!outcomeUnknown(e)) await db.setSetting(pendingReceiptKeySetting, '');
        rethrow;
      }
      await db.setSetting(pendingReceiptKeySetting, '');
      posted = ready.length;
      done.addAll(ready);
      for (final l in ready.where((l) => l.priceChanged)) {
        try {
          await api.patch('api/main/products/${l.productId}/', body: {'price': l.price.toStringAsFixed(2)});
        } on ApiException catch (e) {
          errors.add('${l.name}: ${e.message}');
        }
      }
    } else {
      for (final l in ready) {
        try {
          final current = ((await api.get('api/main/products/${l.productId}/')) as Map).cast<String, dynamic>();
          final stock = num0(current, 'quantity');
          // 2026-10-22 (мобилка, админ, П8/П12): как PendingStockPatch кассы — прошлый PATCH остатка мог дойти без ответа.
          // Остаток уже равен записанному — повторно не прибавляем; изменился иначе — не понять, прибавилось ли: не трогаем.
          var pre = stock;
          if (!setStock) await _loadPending(l); // 2026-11-05 (М4-05): метка начатой прибавки живёт и после закрытия экрана
          if (!setStock && l.pendingTarget != null && l.pendingPre != null) {
            if ((stock - l.pendingTarget!).abs() < 0.0005) {
              pre = l.pendingPre!;
            } else if ((stock - l.pendingPre!).abs() >= 0.0005) {
              errors.add(l10n?.pAStockUnclear(l.name, qtyText(stock), qtyText(l.pendingPre!)) ?? '${l.name}: ?');
              continue;
            }
          }
          final target = setStock ? roundQty(l.qty) : roundQty(pre + l.qty);
          // 2026-11-06: цену шлём, только если её изменили в этом приходе (раньше уходила всегда — затирала цену и «молча» ставила 0)
          final body = <String, Object>{'purchase_price': purchaseText(l.cost), if (l.priceChanged) 'price': l.price.toStringAsFixed(2)};
          if ((stock - target).abs() >= 0.0005) {
            body['quantity'] = target;
            if (!setStock) {
              l.pendingPre = pre;
              l.pendingTarget = target;
              await _savePending(l);
            }
          }
          try {
            await api.patch('api/main/products/${l.productId}/', body: body);
          } on ApiException catch (e) {
            // отказ по существу — остаток не записан: помнить нечего (или только прошлую дошедшую прибавку)
            if (!outcomeUnknown(e) && body.containsKey('quantity') && !setStock) {
              if ((stock - pre).abs() < 0.0005) {
                l.pendingPre = l.pendingTarget = null;
                await _savePending(l);
              } else {
                l.pendingPre = pre;
                l.pendingTarget = stock;
                await _savePending(l);
              }
            }
            rethrow;
          }
          l.pendingPre = l.pendingTarget = null;
          await _savePending(l);
          // 2026-10-26 (П0, Б1): остаток записан — отметка сразу, а не в конце: если следующая строка оборвёт проведение
          // неожиданной ошибкой, повтор не прибавит этой строке остаток второй раз
          l.posted = true;
          posted++;
          done.add(l);
        } on ApiException catch (e) {
          errors.add('${l.name}: ${e.message}');
        }
      }
    }
    for (final l in done) {
      l.posted = true;
      if (supplierId == null && setStock) {
        await db.setStock(l.productId, roundQty(l.qty));
      } else {
        await db.adjustStock(l.productId, l.qty);
      }
      if (l.priceChanged) await db.customStatement('UPDATE products SET price = ? WHERE id = ?', [l.price, l.productId]);
    }
    return (posted, errors);
  }
}

final adminReceiveRepoProvider = Provider((ref) => AdminReceiveRepository(ref.watch(apiProvider), ref.watch(databaseProvider), ref.watch(globalProductsProvider)));

class AdminReceiveScreen extends ConsumerStatefulWidget {
  /// 13.10, Т10: строки из умной камеры (полка, накладная, этикетки) — приёмка открывается уже заполненной.
  final List<ReceiveLine>? initialLines;

  /// 2026-10-27: поставщик и отметка «проведено» из «Загрузить накладную» ([ReceiveHandoff]).
  final String? initialSupplierId;
  final VoidCallback? onPosted;

  /// 2026-10-27 (ревью Ск-2): ключи накладной, с которой открыт приход (см. [ReceiveHandoff.invoiceKeys]).
  final List<String> initialInvoiceKeys;
  const AdminReceiveScreen({super.key, this.initialLines, this.initialSupplierId, this.onPosted, this.initialInvoiceKeys = const []});
  @override
  ConsumerState<AdminReceiveScreen> createState() => _AdminReceiveScreenState();
}

class _AdminReceiveScreenState extends ConsumerState<AdminReceiveScreen> {
  late final List<ReceiveLine> _lines = [...?widget.initialLines];
  // 2026-12-19 (аудит 19.12, оптимизация): поставщики, выбранный поставщик, «оплачено сразу», камера и занятость — ValueNotifier:
  // переключение перерисовывает только свой кусочек (выпадающий список, переключатель, камеру, кнопки), а не весь экран с таблицей строк.
  final _suppliersSel = ValueNotifier<List<(String, String)>>([]);
  List<(String, String)> get _suppliers => _suppliersSel.value;
  set _suppliers(List<(String, String)> v) => _suppliersSel.value = v;
  late final _supplierIdSel = ValueNotifier<String?>(widget.initialSupplierId);
  String? get _supplierId => _supplierIdSel.value;
  set _supplierId(String? v) => _supplierIdSel.value = v;

  /// 2026-10-27: что вызвать, когда приход проведён целиком (накладные, добавленные в этот приход).
  late final List<VoidCallback> _postedHooks = [?widget.onPosted];

  /// 2026-10-27 (ревью Ск-2/Ск-5): ключи накладных этого прихода, ещё не отмеченных проведёнными; поставщик накладной(ых)
  /// в приходе (null — «без поставщика»); есть ли в приходе накладная вообще.
  late final List<String> _invoiceKeys = [...widget.initialInvoiceKeys];
  late bool _hasInvoice = widget.onPosted != null || widget.initialInvoiceKeys.isNotEmpty;
  late String? _invoiceSupplier = widget.initialSupplierId;
  final _paidNowSel = ValueNotifier<bool>(false);
  bool get _paidNow => _paidNowSel.value;
  set _paidNow(bool v) => _paidNowSel.value = v;
  final _scanningSel = ValueNotifier<bool>(false);
  bool get _scanning => _scanningSel.value;
  final _busySel = ValueNotifier<bool>(false);
  bool get _busy => _busySel.value;
  final _search = TextEditingController();
  MobileScannerController? _camera;

  // 2026-11-28 (владелец: «подсказка по номеру в приёмке — да»): сфера «Автозапчасти» — поле «Номер детали» (ввод, скан, фото) и плашка
  // «Найдено: название · марка» (PartLookup + память деталей), как в «Новом товаре»
  final _partNo = TextEditingController();
  Timer? _partTimer;
  List<PartMatch> _partFound = const [];
  bool _partSearching = false;
  String _partQueried = '';
  /// 2026-11-07 (владелец: «если товар смотрит долго, то подряд добавляет»): тот же код считан повторно — камера на паузу и «Сколько штук?».
  final _guard = RepeatScanGuard();

  // 2026-10-22 (мобилка, админ, П8, К-9): поля цен — свои контроллеры у каждой строки. Раньше TextFormField(initialValue)
  // без ключа: новая строка вставлялась наверх, а поле оставалось от прежней — у товара Б показывалась закупка товара А.
  final _costCtl = <ReceiveLine, TextEditingController>{};
  final _priceCtl = <ReceiveLine, TextEditingController>{};

  /// 2026-12-13 (режим кассы для терминалов): поле «Наценка %» широкой таблицы — свой контроллер у строки; цена остаётся главной (наценка считается от неё).
  final _markCtl = <ReceiveLine, TextEditingController>{};

  /// 2026-12-13: сканер терминала (рассылка Sunmi и сканер-клавиатура USB). Код добавляет товар или +1; неизвестный — «Новый товар».
  StreamSubscription<String>? _hwSub;
  final _hwKeys = TerminalKeyDecoder();
  final _hwQueue = <String>[];
  bool _hwDraining = false;

  /// 2026-10-22 (мобилка, админ, П8): скан обрабатывается по одному — пока ищется товар или открыто окно нового товара,
  /// следующие коды не берём (раньше окна открывались одно поверх другого и строки дублировались).
  bool _scanBusy = false;

  /// 2026-10-22 (мобилка, админ, П8): «Провести» нажато — второе нажатие не проводит приход второй раз.
  final _postingSel = ValueNotifier<bool>(false);
  bool get _posting => _postingSel.value;

  static String _numText(double v) => v == 0 ? '' : qtyText(v).replaceAll(RegExp('[ \u00A0\u202F]'), '');

  // 2026-10-26 (голос-управление, В3б): «ручка» для Нур Советника — собирает строки приёмки (поставщик, количество, закупка,
  // цена по правилу ПК) и нажимает ТУ ЖЕ `_post` без диалога «Провести?» (просьба в звонке = одобрение). Ключ повтора
  // прихода (receiptKey по составу) и проведение — репозитория, не менялись. Итог докладывает `_aiSink`.
  final _aiSink = OutcomeSink();
  late final AiScreenHandles _aiHandles = ref.read(aiHandlesProvider);
  late final AiHandle _aiHandle = AiHandle(fill: _aiFill, run: () => _aiSink.run(() => _post(ask: false)));

  /// Заменяет строки экрана строками просьбы (повтор той же просьбы даёт тот же состав — и тот же ключ прихода).
  Future<HandleOutcome?> _aiFill(Map<String, dynamic> a) async {
    final repo = ref.read(adminReceiveRepoProvider);
    final db = ref.read(databaseProvider);
    final api = ref.read(apiProvider);
    final raw = a['lines'];
    if (raw is! List || raw.isEmpty) return HandleOutcome.clarifyKey('needLines');
    String? supplierId;
    final supplierName = '${a['supplier'] ?? ''}'.trim();
    if (supplierName.isNotEmpty) {
      var list = _suppliers;
      if (list.isEmpty) {
        try {
          list = await repo.suppliers();
        } on ApiException catch (e) {
          return HandleOutcome.error(e.message);
        }
      }
      final hits = aiMatchByName(list, supplierName, (x) => x.$2);
      if (hits.isEmpty) return HandleOutcome.notFoundKey('h.supplierNone', {'name': supplierName});
      if (hits.length > 1) return HandleOutcome(ToolStatus.ambiguous, askKey: 'h.supplierMany', askParams: {'list': hits.take(5).map((x) => x.$2).join('; ')});
      supplierId = hits.first.$1;
      if (_suppliers.isEmpty && mounted) _suppliers = list;
    }
    final lines = <ReceiveLine>[];
    for (final m in raw) {
      if (m is! Map) continue;
      final query = '${m['query'] ?? m['name'] ?? ''}'.trim();
      final code = '${m['barcode'] ?? ''}'.trim();
      final qty = m['qty'] is num ? (m['qty'] as num).toDouble() : parseNum('${m['qty'] ?? ''}');
      if (qty == null || qty <= 0) return HandleOutcome.clarifyKey('needQty');
      Product? p;
      if (code.isNotEmpty) {
        p = (await CodeLookup.find(db, api, code, allowWeightLabel: false)).product;
      } else if (query.isNotEmpty) {
        final rows = await db.searchProducts(query, limit: 20);
        final hits = aiMatchByName(rows, query, (x) => x.name);
        final pool = hits.isEmpty ? rows : hits;
        if (pool.length > 1) return HandleOutcome(ToolStatus.ambiguous, askKey: 'h.productMany', askParams: {'list': pool.take(5).map((x) => x.name).join('; ')});
        p = pool.firstOrNull;
      } else {
        return HandleOutcome.clarifyKey('needProduct');
      }
      if (p == null) return HandleOutcome.notFoundKey('productNone');
      final same = lines.where((x) => x.productId == p!.id).firstOrNull;
      if (same != null) {
        same.qty += qty;
        continue;
      }
      var oldCost = 0.0;
      try {
        oldCost = num0(((await api.get('api/main/products/${p.id}/')) as Map).cast<String, dynamic>(), 'purchase_price');
      } on ApiException {
        // без связи — закупку должны назвать
      }
      final cost = m['cost'] is num ? (m['cost'] as num).toDouble() : (parseNum('${m['cost'] ?? ''}') ?? oldCost);
      if (cost <= 0) return HandleOutcome.clarifyKey('h.costNeeded', {'name': p.name});
      // 2026-11-06: цену молча не ставим. Не названа и у товара есть цена — остаётся прежней; нет цены нигде — переспрашиваем.
      // price: 0 в просьбе = «оставить без цены» (цену товара не трогаем, запрос цены не уходит).
      final named = m['price'] is num ? (m['price'] as num).toDouble() : parseNum('${m['price'] ?? ''}');
      final price = aiReceivePrice(named, p.price) ?? (named == 0 ? 0.0 : null);
      if (price == null) return HandleOutcome.clarifyKey('h.priceNeeded', {'name': p.name});
      lines.add(
        ReceiveLine(
          productId: p.id,
          name: p.name,
          barcode: p.barcode ?? '',
          unit: p.unit,
          before: p.quantity,
          oldCost: oldCost,
          oldPrice: p.price,
          cost: cost,
          price: price,
          qty: qty,
        ),
      );
    }
    if (lines.isEmpty) return HandleOutcome.clarifyKey('needLines');
    if (!mounted) return HandleOutcome.errorKey('h.screenNotReady');
    setState(() {
      for (final x in [..._lines]) {
        _removeLine(x);
      }
      _lines.addAll(lines);
      _supplierId = supplierId;
      _paidNow = '${a['pay'] ?? ''}' == 'cash';
    });
    return null;
  }

  TextEditingController _ctl(Map<ReceiveLine, TextEditingController> m, ReceiveLine line, double v) =>
      m.putIfAbsent(line, () => TextEditingController(text: _numText(v)));

  void _removeLine(ReceiveLine line) {
    _lines.remove(line);
    _costCtl.remove(line)?.dispose();
    _priceCtl.remove(line)?.dispose();
    _markCtl.remove(line)?.dispose();
  }

  @override
  void initState() {
    super.initState();
    _aiHandles.register('receive', _aiHandle);
    _partNo.addListener(_onPartChanged);
    // 2026-12-13 (режим кассы для терминалов): сканер-клавиатура работает везде; рассылка встроенного сканера — только в режиме кассы
    HardwareKeyboard.instance.addHandler(_onHwKey);
    if (ref.read(terminalModeProvider)) {
      HwScanner.start(); // повторный вызов ничего не меняет; выключает приёмник экран продажи, не этот
      _hwSub = HwScanner.codes.listen(_onHwCode);
    }
    ref
        .read(adminReceiveRepoProvider)
        .suppliers()
        .then((s) {
          if (mounted) _suppliers = s;
        })
        .catchError((_) {});
  }

  @override
  void dispose() {
    _aiHandles.unregister('receive', _aiHandle);
    HardwareKeyboard.instance.removeHandler(_onHwKey);
    _hwSub?.cancel();
    _camera?.dispose();
    _partTimer?.cancel();
    _partNo.removeListener(_onPartChanged);
    _partNo.dispose();
    _suppliersSel.dispose();
    _supplierIdSel.dispose();
    _paidNowSel.dispose();
    _scanningSel.dispose();
    _busySel.dispose();
    _postingSel.dispose();
    for (final c in [..._costCtl.values, ..._priceCtl.values, ..._markCtl.values]) {
      c.dispose();
    }
    super.dispose();
  }

  double get _total => _lines.fold(0, (s, l) => s + l.qty * l.cost);

  bool get _autoparts {
    final prefs = ref.read(prefsProvider);
    return prefs.shopChosen && prefs.shop == ShopMode.autoparts;
  }

  /// 2026-11-28: номер детали меняется — пауза 700 мс и поиск; короткий номер плашку убирает.
  void _onPartChanged() {
    _partTimer?.cancel();
    if (!mounted) return;
    final raw = _partNo.text.trim();
    if (PartNumbers.norm(raw).length < PartLookup.minLength) {
      if (_partFound.isNotEmpty || _partSearching || _partQueried.isNotEmpty) {
        setState(() {
          _partFound = const [];
          _partSearching = false;
          _partQueried = '';
        });
      }
      return;
    }
    if (raw == _partQueried) return;
    _partTimer = Timer(const Duration(milliseconds: 700), () => _searchPart(raw));
  }

  Future<void> _searchPart(String raw) async {
    final text = raw.trim();
    if (!mounted || PartNumbers.norm(text).length < PartLookup.minLength) return;
    _partTimer?.cancel();
    setState(() {
      _partQueried = text;
      _partSearching = true;
    });
    final found = await PartLookup.find(ref.read(databaseProvider), ref.read(apiProvider), text, memory: ref.read(partMemoryProvider));
    if (!mounted || _partNo.text.trim() != text) return; // номер уже другой — ответ устарел
    setState(() {
      _partFound = found;
      _partSearching = false;
    });
  }

  void _clearPart() {
    _partTimer?.cancel();
    _partNo.clear();
    setState(() {
      _partFound = const [];
      _partSearching = false;
      _partQueried = '';
    });
  }

  /// Товар компании с этим номером — строкой в приход.
  Future<void> _partAdd(PartMatch m) async {
    final p = await ref.read(databaseProvider).productById(m.id);
    if (p == null || !mounted) return;
    await _addProduct(p);
    _clearPart();
  }

  /// «Подставить» / «Новая деталь»: новая строка прихода с названием, маркой и номером детали (товар создастся при проведении).
  Future<void> _partNew([PartMatch? m]) async {
    final no = _partNo.text.trim();
    final part = (m?.part ?? const AutoPartData()).copyWith(partNo: no);
    final before = _lines.length;
    await _newProduct('', presetName: m?.name ?? '', brand: m?.brand ?? '', part: part);
    if (!mounted || _lines.length == before) return;
    final added = _lines.first;
    // своя находка — этот номер в следующий раз подскажет название и марку и без связи
    unawaited(ref.read(partMemoryProvider).remember(no, name: added.name, brand: added.brand).catchError((_) {}));
    _clearPart();
  }

  /// «Фото номера»: снимок → номер в поле → поиск.
  Future<void> _partFromPhoto() async {
    final r = await readPartFromPhoto(context, ref);
    if (r == null || !mounted) return;
    _partNo.text = r.number;
    await _searchPart(r.number);
  }

  /// [qty] — штрихкод упаковки: сколько штук (2026-10-22, П8: раньше всегда 1).
  Future<void> _addProduct(Product p, {double qty = 1}) async {
    final existing = _lines.where((l) => l.productId == p.id).firstOrNull;
    if (existing != null) {
      setState(() => existing.qty += qty);
      return;
    }
    var cost = 0.0;
    try {
      cost = num0(((await ref.read(apiProvider).get('api/main/products/${p.id}/')) as Map).cast<String, dynamic>(), 'purchase_price');
    } on ApiException {
      // без связи — закупку впишет администратор
    }
    if (!mounted) return;
    // 2026-10-22 (мобилка, админ, П8): пока ждали закупку, строку могли добавить ещё раз — не дублируем
    final again = _lines.where((l) => l.productId == p.id).firstOrNull;
    if (again != null) {
      setState(() => again.qty += qty);
      return;
    }
    setState(
      () => _lines.insert(
        0,
        ReceiveLine(
          productId: p.id,
          name: p.name,
          barcode: p.barcode ?? '',
          unit: p.unit,
          before: p.quantity,
          oldCost: cost,
          oldPrice: p.price,
          cost: cost,
          price: p.price,
          qty: qty,
        ),
      ),
    );
  }

  /// 2026-12-13 (режим кассы для терминалов): сканер-клавиатура USB «печатает» код быстрее 80 мс между знаками и завершает его Enter/Tab.
  /// Вне поля ввода такой код добавляет товар (или +1 к строке); в поле поиска его принимает Enter самого поля ([_searchAdd]).
  bool _onHwKey(KeyEvent e) {
    if (e is! KeyDownEvent || !mounted) return false;
    // поверх приёмки окно (новый товар, количество, накладная) — клавиши ему
    if (ModalRoute.of(context)?.isCurrent != true) return false;
    final focused = FocusManager.instance.primaryFocus?.context;
    final inField = focused != null && focused.findAncestorStateOfType<EditableTextState>() != null;
    final out = _hwKeys.feed(
      key: e.logicalKey,
      character: e.character,
      ctrl: HardwareKeyboard.instance.isControlPressed,
      alt: HardwareKeyboard.instance.isAltPressed,
      inTextField: inField,
      now: DateTime.now(),
    );
    final code = out?.scan;
    if (code == null) return false; // действия кассы (оплата и др.) в приёмке не нужны
    if (HwScanner.acceptKeyboard(code)) _onHwCode(code);
    return true;
  }

  /// Код сканера терминала: по одному, по очереди. Каждый скан — отдельное событие (в отличие от камеры повтор кода — это ещё одна штука,
  /// окно «Сколько штук?» не нужно). Пока открыто окно (новый товар, накладная), коды не копятся.
  void _onHwCode(String raw) {
    final code = raw.trim();
    if (code.isEmpty || !mounted || ModalRoute.of(context)?.isCurrent != true) return;
    if (_hwQueue.length < 20) _hwQueue.add(code);
    if (!_hwDraining) unawaited(_drainHw());
  }

  Future<void> _drainHw() async {
    _hwDraining = true;
    try {
      while (_hwQueue.isNotEmpty && mounted) {
        while (_scanBusy && mounted) {
          await Future<void>.delayed(const Duration(milliseconds: 40)); // камера или прошлый скан ещё разбирается
        }
        if (!mounted || _hwQueue.isEmpty) break;
        final code = _hwQueue.removeAt(0);
        _scanBusy = true;
        try {
          await _handleCode(code);
        } finally {
          _scanBusy = false;
        }
      }
    } finally {
      _hwDraining = false;
    }
  }

  /// 2026-12-13: наценка строки для поля широкой таблицы («33,3»); пусто, пока нет закупки или цены.
  String _markText(ReceiveLine x) => x.cost > 0 && x.price > 0 ? _numText((x.markup * 10).round() / 10) : '';

  void _syncMarkup(ReceiveLine x) {
    final c = _markCtl[x];
    final t = _markText(x);
    if (c != null && c.text != t) c.text = t;
  }

  Future<void> _onCode(String code) async {
    if (_scanBusy) return;
    // 2026-11-07: прежнее «тот же код не чаще раза в 1,5 с» добавляло ту же пачку каждые 1,5 с, пока она в кадре. Теперь повтор —
    // остановить камеру и спросить количество (RepeatScanGuard); кадры только что принятой пачки игнорируются.
    final v = _guard.check(code);
    if (v == ScanVerdict.same) return;
    _scanBusy = true;
    try {
      if (v == ScanVerdict.repeat) {
        await _askRepeat(code);
        return;
      }
      _guard.counted(code);
      await _handleCode(code);
    } finally {
      _scanBusy = false;
      if (_guard.code == code && !_guard.locked) _guard.counted(code); // «сразу после добавления» — от конца разбора
    }
  }

  /// 2026-11-07: повторный скан того же кода. Товар (или новая строка с этим штрихкодом) найден — камера на паузу, окно «Уже в приёмке:
  /// N. Сколько добавить?»; «Добавить» прибавляет к строке, «Отмена» ничего не меняет. Не найден — обычный разбор кода.
  Future<void> _askRepeat(String code) async {
    final db = ref.read(databaseProvider);
    final hit = await CodeLookup.find(db, ref.read(apiProvider), code, allowWeightLabel: false);
    if (!mounted) return;
    final clean = normalizeCode(code);
    final p = hit.product;
    final fresh = p == null ? _lines.where((x) => x.isNew && x.barcode == clean).firstOrNull : null;
    if (p == null && fresh == null) {
      _guard.counted(code);
      await _handleCode(code);
      return;
    }
    await _camera?.stop();
    try {
      if (!mounted) return;
      final name = p?.name ?? fresh!.name;
      final unit = p?.unit ?? fresh!.unit;
      final have = p == null ? fresh!.qty : _lines.where((x) => x.productId == p.id).fold<double>(0, (s, x) => s + x.qty);
      final per = (p == null ? null : hit.qty) ?? 1;
      final n = await askRepeatQty(
        context,
        name: name,
        message: repeatQtyMessage(context, RepeatQtyKind.receive, have: have, unit: unit),
        unit: unit,
        initial: per,
        fractional: unitIsFractional(unit), // 2026-11-08: литры, метры тоже дробные (раньше только кг и г)
      );
      if (n == null || n <= 0 || !mounted) return;
      if (p != null) {
        await _addProduct(p, qty: n);
      } else {
        setState(() => fresh!.qty += n);
      }
    } finally {
      _guard.dialogClosed(code);
      if (mounted && _scanning) await _camera?.start();
    }
  }

  /// 2026-10-22 (мобилка, админ, П8): товар по коду как у кассы — все написания кода, штрихкод упаковки (×N), сервер
  /// (товар, заведённый на ПК минуту назад, не создаётся вторым); этикетка весов в приёмку не берётся (вес одной покупки).
  Future<void> _handleCode(String code) async {
    final l = context.l;
    final db = ref.read(databaseProvider);
    final hit = await CodeLookup.find(db, ref.read(apiProvider), code, allowWeightLabel: false);
    if (!mounted) return;
    if (hit.product != null) {
      await _addProduct(hit.product!, qty: hit.qty ?? 1);
      return;
    }
    final clean = normalizeCode(code);
    final same = _lines.where((x) => x.isNew && x.barcode == clean).firstOrNull;
    if (same != null) {
      setState(() => same.qty += 1);
      return;
    }
    if (parseWeightLabel(clean, clothing: (await db.getSetting('shop.clothing')) == '1') != null) {
      if (mounted) toast(context, l.pAWeightLabel, error: true);
      return;
    }
    if (hit.unavailable) {
      if (mounted) toast(context, l.pANoServerCheck, error: true);
      return;
    }
    // окно нового товара — камера стоит, пока оно открыто
    await _camera?.stop();
    try {
      // 2026-11-28 (сфера «Автозапчасти»): код не похож на штрихкод — это номер детали (CZ-031): в поле «Номер детали» и сразу поиск —
      // плашка «Найдено: название · марка» (товар компании — «В приход», справочник/прайс/своё — «Подставить», ничего — «Новая деталь»)
      if (await db.isAutoparts() && !AutoPartData.isBarcodeShaped(clean)) {
        if (!mounted) return;
        _partNo.text = code.trim();
        await _searchPart(code.trim());
        return;
      }
      await _newProduct(clean);
    } finally {
      if (mounted && _scanning) await _camera?.start();
    }
  }

  /// ПР4: новый товар прямо из приёмки — название из общей базы по штрихкоду, закупка, продажа +30 %.
  /// 2026-11-28: [part] — новая деталь из подсказки по номеру (штрихкода нет, [code] пустой): название и марка подставлены, строка создаст товар с номером детали.
  Future<void> _newProduct(String code, {String presetName = '', String brand = '', AutoPartData part = const AutoPartData()}) async {
    final l = context.l;
    final found = presetName.isNotEmpty || code.isEmpty ? null : await ref.read(adminReceiveRepoProvider).globalName(code);
    if (!mounted) return;
    final name = TextEditingController(text: presetName.isNotEmpty ? presetName : (found ?? ''));
    final cost = TextEditingController();
    final price = TextEditingController();
    final qty = TextEditingController(text: '1');
    var unit = 'шт';
    final ok = await showModalBottomSheet<bool>(
      context: context,
      isScrollControlled: true,
      builder: (c) => StatefulBuilder(
        builder: (c, set) => Padding(
          padding: EdgeInsets.fromLTRB(20, 20, 20, MediaQuery.viewInsetsOf(c).bottom + 20),
          child: SingleChildScrollView(
            child: Column(
              mainAxisSize: MainAxisSize.min,
              crossAxisAlignment: CrossAxisAlignment.stretch,
              children: [
                Text(l.newProduct, style: const TextStyle(fontWeight: FontWeight.w800, fontSize: 18)),
                Text(part.partNo.isNotEmpty ? l.recvPartNumberLine([part.partNo, brand].where((x) => x.isNotEmpty).join(' · ')) : l.barcodeNotInStock(code), style: TextStyle(color: c.pal.textSoft, fontSize: 12.5)),
                if (found != null) ...[
                  Text(
                    l.foundInBase,
                    style: TextStyle(color: context.pal.success, fontSize: 12.5, fontWeight: FontWeight.w700),
                  ),
                  // 2026-10-27: откуда подставлено — встроенный справочник NurCRM (работает и без связи)
                  Text(l.globalSource, style: TextStyle(color: c.pal.textSoft, fontSize: 12)),
                ],
                const SizedBox(height: 10),
                TextField(
                  controller: name,
                  decoration: InputDecoration(labelText: l.clientName),
                ),
                const SizedBox(height: 8),
                Row(
                  children: [
                    Expanded(
                      child: TextField(
                        controller: cost,
                        keyboardType: const TextInputType.numberWithOptions(decimal: true),
                        decoration: InputDecoration(labelText: l.purchasePrice),
                      ),
                    ),
                    const SizedBox(width: 8),
                    Expanded(
                      child: TextField(
                        controller: price,
                        keyboardType: const TextInputType.numberWithOptions(decimal: true),
                        decoration: InputDecoration(labelText: l.salePrice),
                      ),
                    ),
                    const SizedBox(width: 8),
                    SizedBox(
                      width: 70,
                      child: TextField(
                        controller: qty,
                        keyboardType: const TextInputType.numberWithOptions(decimal: true),
                        decoration: const InputDecoration(labelText: '×'),
                      ),
                    ),
                  ],
                ),
                const SizedBox(height: 8),
                // 13.10: наценка процентом и суммой.
                MarginFields(cost: cost, price: price),
                const SizedBox(height: 8),
                // 2026-10-29: единицы — общий каталог (шт, кг, г, л, мл, м, упак, пара, компл + своя)
                UnitPicker(value: unit, onChanged: (u) => set(() => unit = u)),
                const SizedBox(height: 12),
                FilledButton(
                  style: FilledButton.styleFrom(minimumSize: const Size.fromHeight(52)),
                  onPressed: () {
                    // 2026-10-29: «шт» — целое количество, «кг/л/м» — можно 0,5
                    final qErr = qtyErrorText(l, unit, parseNum(qty.text) ?? 1);
                    if (qErr != null) {
                      toast(c, qErr, error: true);
                      return;
                    }
                    // 2026-11-11 (ответ Умара): цена выше предела сервера — не добавляем, понятный текст
                    final limit = PriceLimits.problem(c, sale: parseNum(price.text), purchase: parseNum(cost.text));
                    if (limit != null) {
                      toast(c, limit, error: true);
                      return;
                    }
                    Navigator.pop(c, name.text.trim().isNotEmpty && (parseNum(cost.text) ?? 0) > 0);
                  },
                  child: Text(l.createAndAdd),
                ),
              ],
            ),
          ),
        ),
      ),
    );
    if (ok != true) return;
    final c0 = parseNum(cost.text) ?? 0;
    setState(
      () => _lines.insert(
        0,
        ReceiveLine(
          productId: '',
          name: name.text.trim(),
          barcode: code,
          unit: unit,
          cost: c0,
          price: parseNum(price.text) ?? ((c0 * 1.3 / 5).ceil() * 5).toDouble(),
          qty: parseNum(qty.text) ?? 1,
          isNew: true,
          weight: isWeightUnit(unit),
          brand: brand,
          part: part,
        ),
      ),
    );
  }

  /// ПР5: цены продажи по правилу — +30 % к закупке, округление до 5 сом (только где закупка изменилась или цены нет).
  /// 13.10, макет ПР5 «Цены продажи»: правило (+N % к закупке), округление, к изменённым или ко всем строкам;
  /// видно, у кого изменилась закупка и какая наценка выйдет. Цены уходят на сервер при проведении прихода.
  int _rulePct = 30;
  int _roundTo = 5;

  bool _costChanged(ReceiveLine x) => x.isNew || (x.cost - x.oldCost).abs() > 0.004 || x.price <= 0;

  double _rounded(double cost) =>
      _roundTo <= 1 ? (cost * (1 + _rulePct / 100) * 100).roundToDouble() / 100 : ((cost * (1 + _rulePct / 100) / _roundTo).ceil() * _roundTo).toDouble();

  Future<void> _applyRule() async {
    final l = context.l;
    var all = false;
    final changed = _lines.where((x) => x.cost > 0 && _costChanged(x)).length;
    final fresh = _lines.where((x) => x.isNew).length;
    final ok = await showModalBottomSheet<bool>(
      context: context,
      isScrollControlled: true,
      builder: (c) => StatefulBuilder(
        builder: (c, set) {
          final targets = _lines.where((x) => x.cost > 0 && (all || _costChanged(x))).toList();
          return SafeArea(
            child: Padding(
              padding: const EdgeInsets.fromLTRB(16, 12, 16, 16),
              child: Column(
                mainAxisSize: MainAxisSize.min,
                crossAxisAlignment: CrossAxisAlignment.stretch,
                children: [
                  Text(l.pricesTitle, style: const TextStyle(fontSize: 18, fontWeight: FontWeight.w800)),
                  Text(l.pricesSub(changed, fresh), style: TextStyle(color: c.pal.textSoft)),
                  FieldLabel(l.ruleLabel),
                  Wrap(
                    spacing: 6,
                    children: [
                      for (final p in [20, 25, 30, 40, 50])
                        ChoiceChip(label: Text('+$p %'), selected: _rulePct == p, onSelected: (_) => set(() => _rulePct = p)),
                    ],
                  ),
                  FieldLabel(l.roundTo),
                  Wrap(
                    spacing: 6,
                    children: [
                      for (final r in [1, 5, 10])
                        ChoiceChip(label: Text(r == 1 ? '0,01' : '$r'), selected: _roundTo == r, onSelected: (_) => set(() => _roundTo = r)),
                    ],
                  ),
                  CheckboxListTile(contentPadding: EdgeInsets.zero, value: all, onChanged: (v) => set(() => all = v ?? false), title: Text(l.applyToAll)),
                  ConstrainedBox(
                    constraints: const BoxConstraints(maxHeight: 280),
                    child: ListView(
                      shrinkWrap: true,
                      children: [
                        for (final x in targets)
                          ListTile(
                            dense: true,
                            contentPadding: EdgeInsets.zero,
                            title: Text(x.name),
                            subtitle: Text(x.isNew ? l.newItemShort : l.costWas(money(x.oldCost), money(x.cost))),
                            trailing: Text('${money(x.price)} → ${money(_rounded(x.cost))}', style: const TextStyle(fontWeight: FontWeight.w800)),
                          ),
                      ],
                    ),
                  ),
                  const SizedBox(height: 8),
                  FilledButton(
                    style: FilledButton.styleFrom(minimumSize: const Size.fromHeight(50)),
                    onPressed: targets.isEmpty ? null : () => Navigator.pop(c, true),
                    child: Text(l.applyPrices),
                  ),
                ],
              ),
            ),
          );
        },
      ),
    );
    if (ok != true || !mounted) return;
    setState(() {
      for (final x in _lines) {
        if (x.cost > 0 && (all || _costChanged(x))) {
          x.price = _rounded(x.cost);
          // 2026-10-22 (мобилка, админ, П8): поле показывает новую цену (раньше оставалась прежняя цифра)
          _priceCtl[x]?.text = _numText(x.price);
          _syncMarkup(x);
        }
      }
    });
  }

  Future<void> _post({bool ask = true}) async {
    if (_posting) return;
    _postingSel.value = true;
    try {
      await _postOnce(ask: ask);
    } finally {
      if (mounted) _postingSel.value = false;
    }
  }

  Future<void> _postOnce({bool ask = true}) async {
    final l = context.l;
    // 2026-11-11 (ответ Умара): цена продажи > 9 999 999,999 или закупка > 9 999 999 999,9999 (в том числе из накладной/ИИ) — не проводим, понятный текст.
    for (final x in _lines) {
      final limit = PriceLimits.problem(context, sale: x.price, purchase: x.cost);
      if (limit != null) {
        final text = '${x.name}: $limit';
        toast(context, text, error: true);
        if (!ask) _aiSink.report(HandleOutcome.error(text));
        return;
      }
    }
    // 13.10, макет ПР6: итог перед проведением — позиции, штуки, новые товары, изменённые цены, сумма закупки.
    final qty = _lines.fold(0.0, (s, x) => s + x.qty);
    final priceChanges = _lines.where((x) => x.priceChanged).length;
    // 2026-10-26 (голос-управление, В3б): от ИИ диалога «Провести?» нет — просьба в звонке и есть одобрение
    final confirm = !ask
        ? true
        : await showDialog<bool>(
            context: context,
            builder: (c) => AlertDialog(
              title: Text(l.postReceipt),
              content: Text(l.postSummary(_lines.length, qtyText(qty), _lines.where((x) => x.isNew).length, priceChanges, money(_total))),
              actions: [
                TextButton(onPressed: () => Navigator.pop(c, false), child: Text(l.cancel)),
                FilledButton(onPressed: () => Navigator.pop(c, true), child: Text(l.postReceipt)),
              ],
            ),
          );
    if (confirm != true || !mounted) return;
    // 2026-10-27 (ревью Ск-2): накладную могли провести с другого входа (касса, другой телефон, прошлый приход) уже после того,
    // как её добавили — перед проведением проверяем ещё раз. От ИИ (без диалога) такой приход не проводится.
    if (_invoiceKeys.isNotEmpty && await InvoiceGuard.isPosted(ref.read(databaseProvider), _invoiceKeys)) {
      if (!mounted) return;
      if (!ask) {
        toast(context, l.invDupPostedNow, error: true);
        _aiSink.report(HandleOutcome.error(l.invDupPostedNow));
        return;
      }
      final again = await showDialog<bool>(
        context: context,
        builder: (c) => AlertDialog(
          title: Text(l.postReceipt),
          content: Text(l.invDupPostedNow),
          actions: [
            TextButton(onPressed: () => Navigator.pop(c, false), child: Text(l.cancel)),
            FilledButton(onPressed: () => Navigator.pop(c, true), child: Text(l.invDupAnyway)),
          ],
        ),
      );
      if (again != true || !mounted) return;
    }
    _busySel.value = true;
    try {
      final total = _total;
      final (n, errors) = await ref.read(adminReceiveRepoProvider).post(_lines, _supplierId, _paidNow, l10n: l);
      Audit.log('receive', '${l.receiptPosted(n)}${errors.isEmpty ? '' : ' · ${errors.length} !'}', amount: total);
      // 2026-10-26 (голос-управление, В3б): итог для ручки — целиком проведено / частично / ничего (строки с ошибкой остаются на экране)
      _aiSink.report(
        errors.isEmpty && n > 0
            ? HandleOutcome.ok({'total': total, 'lines': n, 'qty': qty, 'doc': ''})
            : (errors.isEmpty
                  ? HandleOutcome.clarifyKey('needLines')
                  : (n > 0
                        ? HandleOutcome.errorKey('h.recvPartial', {'what': errors.take(3).join('; ')})
                        : HandleOutcome.error(errors.take(3).join('; ')))),
      );
      if (!mounted) return;
      // 2026-10-22 (мобилка, админ, П8): проведённые строки уходят из списка, непринятые остаются — их можно поправить и
      // провести снова (раньше экран закрывался, и строки с ошибкой пропадали).
      setState(() {
        for (final x in _lines.where((x) => x.posted).toList()) {
          _removeLine(x);
        }
      });
      final left = _lines.length;
      toast(
        context,
        errors.isEmpty && left == 0
            ? l.receiptPosted(n)
            : '${l.receiptPosted(n)} ${errors.isEmpty ? '' : l.partlyFailed(errors.take(3).join('; '))}${left > 0 ? ' ${l.pALinesLeft(left)}' : ''}',
        error: errors.isNotEmpty || left > 0,
      );
      // 2026-10-27 (ревью Ск-2): накладная отмечается «загружена» уже при ПЕРВОМ проведённом пункте (не только при полном
      // проведении), иначе после частичного проведения её можно было загрузить второй раз
      if (n > 0 && _postedHooks.isNotEmpty) {
        final hooks = [..._postedHooks];
        _postedHooks.clear();
        _invoiceKeys.clear();
        for (final h in hooks) {
          h();
        }
      }
      // 13.10, владелец: «после приёмки остаётся на этом экране» — приход проведён целиком: закрываем
      if (n > 0 && left == 0) {
        Navigator.of(context).pop(true);
      }
    } on ApiException catch (e) {
      if (mounted) toast(context, e.message, error: true);
      // ответ не дошёл — приход мог пройти; повтор пойдёт тем же ключом (receiptKey по составу) и второй раз не проведётся
      _aiSink.report(AdminReceiveRepository.outcomeUnknown(e) ? const HandleOutcome(ToolStatus.error, unknown: true) : HandleOutcome.error(e.message));
    } finally {
      if (mounted) _busySel.value = false;
    }
  }

  /// 2026-10-27: «Загрузить накладную» — файл поставщика разбирается на своём экране, сюда возвращаются готовые строки.
  /// Строка того же товара прибавляет количество; поставщик подставляется, если он ещё не выбран и приход пуст.
  Future<void> _importInvoice() async {
    final l = context.l;
    final h = await context.push<ReceiveHandoff>('/admin/invoice', extra: true);
    if (h == null || !mounted) return;
    // 2026-10-27 (ревью Ск-5): два поставщика в одном документе прихода — это перепутанный долг. Если в приходе уже есть накладная
    // другого поставщика (или «без поставщика»), эту не добавляем: сначала провести прежнюю.
    if (_hasInvoice && _invoiceSupplier != h.supplierId) {
      InvoiceGuard.unmarkPending(h.invoiceKeys);
      toast(context, l.invSupOtherDoc, error: true);
      return;
    }
    // 2026-10-27 (ревью Ск-5): поставщик прихода берётся из ЯВНОГО выбора. Раньше при выбранном «A» и накладной «B» (или без
    // поставщика) приход и долг молча уходили на «A». Теперь спрашиваем.
    var chosen = _supplierId;
    if (_supplierId == null) {
      chosen = h.supplierId;
    } else if (h.supplierId != _supplierId) {
      String nameOf(String? id) => _suppliers.where((s) => s.$1 == id).map((s) => s.$2).firstOrNull ?? '';
      final keepName = nameOf(_supplierId);
      final docName = h.supplierId == null ? l.noSupplier : (h.supplierName.isNotEmpty ? h.supplierName : nameOf(h.supplierId));
      final pickDoc = await showDialog<bool>(
        context: context,
        barrierDismissible: false,
        builder: (c) => AlertDialog(
          title: Text(l.invSupConflictTitle),
          content: Text(l.invSupConflictBody(docName, keepName)),
          actions: [
            TextButton(onPressed: () => Navigator.pop(c, false), child: Text(l.invSupConflictKeep(keepName))),
            FilledButton(onPressed: () => Navigator.pop(c, true), child: Text(l.invSupConflictDoc(docName))),
          ],
        ),
      );
      if (!mounted) return;
      chosen = pickDoc == false ? _supplierId : h.supplierId;
    }
    var recalced = 0;
    setState(() {
      final fresh = <ReceiveLine>[];
      for (final x in h.lines) {
        final same = _lines.where((o) => !o.posted && (x.productId.isNotEmpty ? o.productId == x.productId : o.isNew && o.name == x.name && o.barcode == x.barcode)).firstOrNull;
        if (same != null) {
          // 2026-10-27 (ревью Ск-6): закупка уже введённых штук не затирается ценой накладной — при разной цене берётся
          // средневзвешенная (10 × 50 + 5 × 60 = 15 × 53,33, а не 15 × 60), и это видно в поле закупки и в сообщении
          final q0 = same.qty, c0 = same.cost;
          same.qty += x.qty;
          if ((c0 - x.cost).abs() > 0.004 && same.qty > 0) {
            same.cost = ((q0 * c0 + x.qty * x.cost) / same.qty * 100).round() / 100;
            recalced++;
          }
          _costCtl[same]?.text = _numText(same.cost);
        } else {
          fresh.add(x);
        }
      }
      _lines.insertAll(0, fresh);
      if (h.onPosted != null) _postedHooks.add(h.onPosted!);
      _invoiceKeys.addAll(h.invoiceKeys);
      _hasInvoice = true;
      _invoiceSupplier = h.supplierId;
      _supplierId = chosen;
    });
    if (recalced > 0) toast(context, l.recvCostAvg(recalced));
  }

  /// Ввод количества строки (нажатие на число): общий для карточек телефона и широкой таблицы.
  Future<void> _askQty(ReceiveLine line) async {
    final v = await askNumber(context, title: line.name, initial: line.qty, kind: NumKind.qty, suffix: line.unit);
    if (v == null || v <= 0 || !mounted) return;
    // 2026-11-08: дробное число — только там, где единица это допускает (л, кг, м…); у «шт» — целое
    final bad = qtyErrorText(context.l, line.unit, v);
    if (bad != null) {
      toast(context, bad, error: true);
      return;
    }
    setState(() => line.qty = v);
  }

  Future<void> _searchAdd() async {
    final q = _search.text.trim();
    // 14.10: пустой поиск или несколько совпадений — общий выбор товара с фильтрами (остаток, категория).
    final rows = q.isEmpty ? <Product>[] : await ref.read(databaseProvider).searchProducts(q, limit: 20);
    if (!mounted) return;
    if (rows.length == 1) {
      await _addProduct(rows.first);
      _search.clear();
      return;
    }
    // 2026-12-13 (терминал): сканер напечатал в поле штрихкод, а в базе телефона такого товара нет — тот же разбор, что у скана
    // (сервер, справочник, «Новый товар»), а не пустой выбор товара
    if (rows.isEmpty && RegExp(r'^\d{6,}$').hasMatch(q.replaceAll(' ', ''))) {
      _search.clear();
      _onHwCode(q.replaceAll(' ', ''));
      return;
    }
    final p = await pickProduct(context, noServices: true, initialQuery: q);
    if (p != null) {
      await _addProduct(p);
      _search.clear();
    }
  }

  // 13.10, владелец: подписи обрезались («Заку…», «Цена…») — поля делят строку поровну, подпись видна целиком.
  Widget _numBox(String label, TextEditingController controller, void Function(double) onChanged) => Expanded(
    child: TextField(
      controller: controller,
      keyboardType: const TextInputType.numberWithOptions(decimal: true),
      decoration: InputDecoration(labelText: label, isDense: true),
      onChanged: (v) => setState(() => onChanged(parseNum(v) ?? 0)),
    ),
  );

  /// 2026-12-19: камера приёмки показывается/прячется по [_scanningSel] без перерисовки всего экрана.
  Widget _cameraSlot() => ValueListenableBuilder<bool>(
    valueListenable: _scanningSel,
    builder: (context, scanning, child) => scanning ? _cameraBox() : const SizedBox.shrink(),
  );

  /// 2026-12-13: камера приёмки (телефон и широкая раскладка).
  Widget _cameraBox() => SizedBox(
    height: 180,
    child: Padding(
      padding: const EdgeInsets.symmetric(horizontal: 16),
      child: ClipRRect(
        borderRadius: BorderRadius.circular(16),
        child: MobileScanner(
          controller: _camera ??= MobileScannerController(formats: const [BarcodeFormat.ean13, BarcodeFormat.ean8, BarcodeFormat.code128, BarcodeFormat.upcA, BarcodeFormat.upcE, BarcodeFormat.itf14, BarcodeFormat.qrCode], detectionSpeed: DetectionSpeed.normal),
          onDetect: (cap) {
            final v = cap.barcodes.firstOrNull?.rawValue;
            if (v != null && v.isNotEmpty) _onCode(v);
          },
        ),
      ),
    ),
  );

  /// 2026-11-28 (сфера «Автозапчасти»): номер детали — ввод, скан, фото; плашка «Найдено: название · марка» (телефон и широкая раскладка).
  Widget _partBlock(AppLocalizations l) =>
    Padding(
      padding: const EdgeInsets.fromLTRB(16, 0, 16, 6),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          TextField(
            key: const Key('recvPartNo'),
            controller: _partNo,
            textCapitalization: TextCapitalization.characters,
            onSubmitted: _searchPart,
            decoration: InputDecoration(
              hintText: l.apPartNoHint,
              labelText: l.apPartNo,
              isDense: true,
              prefixIcon: const Icon(Icons.tag_rounded),
              suffixIcon: IconButton(key: const Key('recvPartPhoto'), tooltip: l.ocrPhotoNumber, icon: const Icon(Icons.photo_camera_outlined), onPressed: _partFromPhoto),
            ),
          ),
          ReceivePartPlaque(
            matches: _partFound,
            searching: _partSearching,
            searched: _partQueried.isNotEmpty && _partQueried == _partNo.text.trim(),
            showPrices: ref.watch(sessionProvider.select((s) => s?.canSeePurchase ?? false)),
            onAdd: _partAdd,
            onFill: _partNew,
            onNew: () => _partNew(),
          ),
        ],
      ),
    );

  /// 2026-12-13 (режим кассы для терминалов): широкая раскладка приёмки (≥ 900 dp). Сверху в одну строку — поставщик, поиск/скан и накладная,
  /// ниже таблица на всю ширину (ленивый список), внизу всегда видны итоги, способ оплаты и «Провести». Те же поля и тот же [_post].
  Widget _wideBody(AppLocalizations l) {
    final qty = _lines.fold(0.0, (s, x) => s + x.qty);
    return Column(
      children: [
        Padding(
          padding: const EdgeInsets.fromLTRB(16, 4, 16, 6),
          child: Row(
            children: [
              Expanded(
                flex: 4,
                child: ListenableBuilder(
                  listenable: Listenable.merge([_suppliersSel, _supplierIdSel]),
                  builder: (context, child) => DropdownButtonFormField<String?>(
                    key: ValueKey('sup-${_suppliers.length}-$_supplierId'),
                    initialValue: _suppliers.any((s) => s.$1 == _supplierId) ? _supplierId : null,
                    isExpanded: true,
                    decoration: InputDecoration(labelText: l.supplierName, isDense: true),
                    items: [
                      DropdownMenuItem<String?>(value: null, child: Text(l.noSupplier)),
                      for (final (id, name) in _suppliers) DropdownMenuItem<String?>(value: id, child: Text(name, overflow: TextOverflow.ellipsis)),
                    ],
                    onChanged: (v) => _supplierId = v,
                  ),
                ),
              ),
              const SizedBox(width: 12),
              Expanded(
                flex: 5,
                child: TextField(
                  key: const Key('recvWideSearch'),
                  controller: _search,
                  decoration: InputDecoration(hintText: l.nameOrBarcode, prefixIcon: const Icon(Icons.search_rounded), isDense: true),
                  onSubmitted: (_) => _searchAdd(),
                ),
              ),
              const SizedBox(width: 8),
              ValueListenableBuilder<bool>(
                valueListenable: _scanningSel,
                builder: (context, scanning, child) => IconButton.filled(
                  key: const Key('recvWideCamera'),
                  onPressed: () => _scanningSel.value = !scanning,
                  icon: Icon(scanning ? Icons.videocam_off_rounded : Icons.qr_code_scanner_rounded),
                  tooltip: l.scanProduct,
                ),
              ),
              const SizedBox(width: 4),
              ListenableBuilder(
                listenable: Listenable.merge([_busySel, _postingSel]),
                builder: (context, child) => TextButton.icon(onPressed: _busy || _posting ? null : _importInvoice, icon: const Icon(Icons.upload_file_rounded), label: Text(l.invTitle)),
              ),
            ],
          ),
        ),
        const SuppliersCachedBar(),
        _cameraSlot(),
        _ModeReceiveBanner(mode: ref.watch(prefsProvider).shop, chosen: ref.watch(prefsProvider).shopShown),
        if (_autoparts) _partBlock(l),
        const ReceiveWideHeader(),
        Expanded(
          child: _lines.isEmpty
              ? Center(
                  child: Padding(
                    padding: const EdgeInsets.all(24),
                    child: Text(
                      key: const Key('recvWideEmpty'),
                      context.t5(
                        'Отсканируйте товар или найдите его по названию — строки появятся здесь',
                        'Товарды сканерлеңиз же аты боюнча издеңиз — саптар ушул жерде чыгат',
                        "Tovarni skanerlang yoki nomi bo'yicha qidiring — qatorlar shu yerda paydo bo'ladi",
                        'Scan a product or search by name — rows will appear here',
                        'Ürünü tarayın veya adıyla arayın — satırlar burada görünür',
                      ),
                      textAlign: TextAlign.center,
                      style: TextStyle(color: context.pal.textSoft),
                    ),
                  ),
                )
              : ListView.builder(
                  key: const Key('recvWideList'),
                  itemExtent: 64,
                  itemCount: _lines.length,
                  itemBuilder: (c, i) => _wideRow(_lines[i]),
                ),
        ),
        Container(
          key: const Key('recvWideFooter'),
          padding: const EdgeInsets.fromLTRB(16, 8, 16, 8),
          decoration: BoxDecoration(color: context.pal.panel, border: Border(top: BorderSide(color: context.pal.border))),
          child: SafeArea(
            top: false,
            child: Row(
              children: [
                Expanded(
                  child: ListenableBuilder(
                    listenable: Listenable.merge([_supplierIdSel, _paidNowSel]),
                    builder: (context, child) => Wrap(
                      spacing: 12,
                      runSpacing: 4,
                      crossAxisAlignment: WrapCrossAlignment.center,
                      children: [
                        TextButton.icon(onPressed: _lines.isEmpty ? null : _applyRule, icon: const Icon(Icons.auto_fix_high_rounded), label: Text(l.pricesTitle)),
                        if (_supplierId != null)
                          SegmentedButton<bool>(
                            segments: [ButtonSegment(value: false, label: Text(l.onCredit)), ButtonSegment(value: true, label: Text(l.payNowCash))],
                            selected: {_paidNow},
                            onSelectionChanged: (s) => _paidNow = s.first,
                          ),
                        Text(
                          '${_lines.length} ${context.t5('поз.', 'саптар', 'qator', 'items', 'kalem')} · ${qtyText(qty)} ${context.t5('шт', 'дана', 'dona', 'pcs', 'adet')}',
                          key: const Key('recvWideTotals'),
                          style: const TextStyle(fontWeight: FontWeight.w700),
                        ),
                      ],
                    ),
                  ),
                ),
                const SizedBox(width: 12),
                ListenableBuilder(
                  listenable: Listenable.merge([_busySel, _postingSel]),
                  builder: (context, child) => FilledButton(
                    key: const Key('recvWidePost'),
                    style: FilledButton.styleFrom(minimumSize: const Size(260, 56)),
                    onPressed: _lines.isEmpty || _busy || _posting ? null : _post,
                    child: Text('${l.postReceipt} · ${l.purchaseSum(money(_total))}', maxLines: 1, overflow: TextOverflow.ellipsis),
                  ),
                ),
              ],
            ),
          ),
        ),
      ],
    );
  }

  Widget _wideRow(ReceiveLine line) => ReceiveWideRow(
    key: ObjectKey(line),
    line: line,
    cost: _ctl(_costCtl, line, line.cost),
    price: _ctl(_priceCtl, line, line.price),
    markup: _markCtl.putIfAbsent(line, () => TextEditingController(text: _markText(line))),
    onCost: (v) => setState(() {
      line.cost = v;
      _syncMarkup(line);
    }),
    onPrice: (v) => setState(() {
      line.price = v;
      _syncMarkup(line);
    }),
    onMarkup: (pct) {
      // наценка вписана — цена продажи по тому же правилу, что у «Нового товара» (закупка × (1 + %), до копеек); без закупки считать не от чего
      if (line.cost <= 0 || (_markCtl[line]?.text.trim().isEmpty ?? true)) return;
      setState(() {
        line.price = priceFromMarkup(line.cost, pct);
        _priceCtl[line]?.text = _numText(line.price);
      });
    },
    onQtyMinus: () => setState(() => line.qty > 1 ? line.qty -= 1 : _removeLine(line)),
    onQtyPlus: () => setState(() => line.qty += 1),
    onQtyTap: () => _askQty(line),
    onRemove: () => setState(() => _removeLine(line)),
  );

  @override
  Widget build(BuildContext context) {
    final l = context.l;
    // 14.10, владелец: случайное «назад» с непроведённой приёмкой — спросить.
    return LeaveGuard(
      ask: () => _lines.isNotEmpty && !_busy,
      child: Scaffold(
        appBar: ScreenTitle(l.receiveWithPrices, subtitle: l.receiveWithPricesSub),
        // 2026-12-13 (режим кассы для терминалов): от 900 dp — таблица на всю ширину; на телефоне прежние карточки
        body: isWideLayout(context) ? _wideBody(l) : Column(
          children: [
            Padding(
              padding: const EdgeInsets.fromLTRB(16, 4, 16, 6),
              child: ListenableBuilder(
                listenable: Listenable.merge([_suppliersSel, _supplierIdSel]),
                builder: (context, child) => DropdownButtonFormField<String?>(
                  // 2026-10-27: поставщик может прийти из накладной ещё до загрузки списка — значение берётся, когда он в списке
                  key: ValueKey('sup-${_suppliers.length}-$_supplierId'),
                  initialValue: _suppliers.any((s) => s.$1 == _supplierId) ? _supplierId : null,
                  isExpanded: true,
                  decoration: InputDecoration(labelText: l.supplierName),
                  items: [
                    DropdownMenuItem<String?>(value: null, child: Text(l.noSupplier)),
                    for (final (id, name) in _suppliers)
                      DropdownMenuItem<String?>(
                        value: id,
                        child: Text(name, overflow: TextOverflow.ellipsis),
                      ),
                  ],
                  onChanged: (v) => _supplierId = v,
                ),
              ),
            ),
            // 2026-11-28: поставщики из сохранённой копии — связи нет
            const SuppliersCachedBar(),
            // 2026-10-27: электронная накладная поставщика (Excel / CSV / XML) → строки прихода
            Align(
              alignment: AlignmentDirectional.centerStart,
              child: Padding(
                padding: const EdgeInsets.symmetric(horizontal: 8),
                child: ListenableBuilder(
                  listenable: Listenable.merge([_busySel, _postingSel]),
                  builder: (context, child) => TextButton.icon(
                    onPressed: _busy || _posting ? null : _importInvoice,
                    icon: const Icon(Icons.upload_file_rounded),
                    label: Text(l.invTitle),
                  ),
                ),
              ),
            ),
            _cameraSlot(),
            // 2026-10-31 (режим магазина): подсказка приёмки под режим — размеры / срок годности / единицы
            _ModeReceiveBanner(mode: ref.watch(prefsProvider).shop, chosen: ref.watch(prefsProvider).shopShown),
            Padding(
              padding: const EdgeInsets.fromLTRB(16, 6, 16, 6),
              child: Row(
                children: [
                  Expanded(
                    child: TextField(
                      controller: _search,
                      decoration: InputDecoration(hintText: l.nameOrBarcode, prefixIcon: const Icon(Icons.search_rounded), isDense: true),
                      onSubmitted: (_) => _searchAdd(),
                    ),
                  ),
                  const SizedBox(width: 8),
                  ValueListenableBuilder<bool>(
                    valueListenable: _scanningSel,
                    builder: (context, scanning, child) => IconButton.filled(
                      onPressed: () => _scanningSel.value = !scanning,
                      icon: Icon(scanning ? Icons.videocam_off_rounded : Icons.qr_code_scanner_rounded),
                      tooltip: l.scanProduct,
                    ),
                  ),
                ],
              ),
            ),
            // 2026-11-28 (сфера «Автозапчасти»): номер детали — ввод, скан, фото; плашка «Найдено: название · марка»
            if (_autoparts) _partBlock(l),
            Expanded(
              child: ListView.separated(
                padding: const EdgeInsets.fromLTRB(16, 4, 16, 8),
                itemCount: _lines.length,
                separatorBuilder: (_, _) => const SizedBox(height: 8),
                itemBuilder: (c, i) {
                  final line = _lines[i];
                  final costUp = !line.isNew && line.oldCost > 0 && (line.cost - line.oldCost).abs() > 0.004;
                  final rise = line.isNew ? null : priceRisePercent(line.oldCost, line.cost); // 2026-12-19 (ТЗ «ИИ-закупщик»): подорожал на 10 % и больше к прошлой закупке
                  return Panel(
                    // 2026-10-22 (мобилка, админ, П8): строка узнаётся по себе, а не по месту в списке
                    key: ObjectKey(line),
                    padding: const EdgeInsets.fromLTRB(12, 10, 8, 10),
                    child: Column(
                      crossAxisAlignment: CrossAxisAlignment.stretch,
                      children: [
                        Row(
                          children: [
                            Expanded(
                              child: Column(
                                crossAxisAlignment: CrossAxisAlignment.start,
                                children: [
                                  Text(line.name, style: const TextStyle(fontWeight: FontWeight.w700)),
                                  Text(
                                    line.isNew
                                        ? l.newProduct
                                        : costUp
                                        ? '${l.purchasePrice} ${money(line.oldCost)} → ${money(line.cost)}'
                                        // 2026-11-08: «На складе: 3 л → 3 + 10 = 13 л» — единица из карточки, количество прибавляется к остатку
                                        : '${l.onStockLabel}: ${qtyText(line.before)} ${line.unit}${line.qty > 0 ? ' → ${receiveSumText(line.before, line.qty, line.unit)}' : ''}',
                                    style: TextStyle(fontSize: 12, color: line.isNew || costUp ? context.pal.warn : c.pal.textSoft),
                                  ),
                                  if (rise != null)
                                    Padding(
                                      padding: const EdgeInsets.only(top: 2),
                                      child: Row(
                                        key: Key('recvRise_${identityHashCode(line)}'),
                                        children: [
                                          Icon(Icons.trending_up_rounded, size: 14, color: context.pal.warn),
                                          const SizedBox(width: 4),
                                          Flexible(child: Text(priceRiseLabel(context.t5, rise), maxLines: 2, overflow: TextOverflow.ellipsis, style: TextStyle(fontSize: 12, fontWeight: FontWeight.w700, color: context.pal.warn))),
                                        ],
                                      ),
                                    ),
                                  // 2026-10-31 (одежда): у товара есть размеры и цвета — пометка и остаток по размерам (из базы телефона)
                                  if (!line.isNew) _VariantsNote(productId: line.productId),
                                ],
                              ),
                            ),
                            IconButton(
                              onPressed: () => setState(() => line.qty > 1 ? line.qty -= 1 : _removeLine(line)),
                              icon: const Icon(Icons.remove_circle_outline_rounded),
                            ),
                            // 13.10, владелец: «количество не вводится» — нажатие на число: ввод количества
                            InkWell(
                              onTap: () => _askQty(line),
                              borderRadius: BorderRadius.circular(8),
                              child: Container(
                                constraints: const BoxConstraints(minWidth: 48),
                                padding: const EdgeInsets.symmetric(horizontal: 8, vertical: 6),
                                decoration: BoxDecoration(color: context.pal.window, borderRadius: BorderRadius.circular(8)),
                                child: Text(
                                  qtyWithUnit(line.qty, line.unit), // 2026-11-08: «10 л», а не голое «10»
                                  textAlign: TextAlign.center,
                                  style: const TextStyle(fontWeight: FontWeight.w800, fontSize: 16),
                                ),
                              ),
                            ),
                            IconButton(
                              onPressed: () => setState(() => line.qty += 1),
                              icon: Icon(Icons.add_circle_rounded, color: context.pal.action),
                            ),
                          ],
                        ),
                        Row(
                          children: [
                            _numBox(l.purchasePrice, _ctl(_costCtl, line, line.cost), (v) => line.cost = v),
                            const SizedBox(width: 8),
                            _numBox(l.sellingPrice, _ctl(_priceCtl, line, line.price), (v) => line.price = v),
                            const SizedBox(width: 8),
                            if (line.cost > 0)
                              Text(
                                '${line.markup >= 0 ? '+' : ''}${line.markup.toStringAsFixed(0)} %',
                                style: TextStyle(fontWeight: FontWeight.w800, color: line.price < line.cost ? context.pal.danger : context.pal.success),
                              ),
                          ],
                        ),
                      ],
                    ),
                  );
                },
              ),
            ),
            SafeArea(
              top: false,
              child: Padding(
                padding: const EdgeInsets.fromLTRB(16, 4, 16, 12),
                child: Column(
                  crossAxisAlignment: CrossAxisAlignment.stretch,
                  children: [
                    TextButton.icon(onPressed: _lines.isEmpty ? null : _applyRule, icon: const Icon(Icons.auto_fix_high_rounded), label: Text(l.pricesTitle)),
                    ListenableBuilder(
                      listenable: Listenable.merge([_supplierIdSel, _paidNowSel]),
                      builder: (context, child) => _supplierId == null
                          ? const SizedBox.shrink()
                          : SegmentedButton<bool>(
                              segments: [
                                ButtonSegment(value: false, label: Text(l.onCredit)),
                                ButtonSegment(value: true, label: Text(l.payNowCash)),
                              ],
                              selected: {_paidNow},
                              onSelectionChanged: (s) => _paidNow = s.first,
                            ),
                    ),
                    const SizedBox(height: 8),
                    ListenableBuilder(
                      listenable: Listenable.merge([_busySel, _postingSel]),
                      builder: (context, child) => FilledButton(
                        style: FilledButton.styleFrom(minimumSize: const Size.fromHeight(56)),
                        onPressed: _lines.isEmpty || _busy || _posting ? null : _post,
                        child: Text('${l.postReceipt} · ${l.purchaseSum(money(_total))}'),
                      ),
                    ),
                  ],
                ),
              ),
            ),
          ],
        ),
      ),
    );
  }
}


/// 2026-10-31 (одежда): под названием товара в приёмке — «5 размеров/цветов · по размерам: 24». Только если размеры товара
/// уже известны телефону (их подтягивает продажа и режим «Одежда»); приход по каждому размеру вносится на кассе или на сайте.
class _VariantsNote extends ConsumerStatefulWidget {
  final String productId;
  const _VariantsNote({required this.productId});
  @override
  ConsumerState<_VariantsNote> createState() => _VariantsNoteState();
}

class _VariantsNoteState extends ConsumerState<_VariantsNote> {
  late final Future<Map<String, ({int count, double qty})>> _f = ref.read(databaseProvider).variantSummary([widget.productId]);

  @override
  Widget build(BuildContext context) => FutureBuilder<Map<String, ({int count, double qty})>>(
    future: _f,
    builder: (c, snap) {
      final v = snap.data?[widget.productId];
      if (v == null) return const SizedBox.shrink();
      final l = c.l;
      return Text(
        '${l.variantsTile(v.count)} · ${qtyText(v.qty)} ${l.pkPcs}',
        key: Key('recvVariants_${widget.productId}'),
        style: TextStyle(fontSize: 12, fontWeight: FontWeight.w700, color: c.pal.price),
      );
    },
  );
}


/// 2026-10-31 (режим магазина): строка-подсказка над приёмкой: одежда — размеры, продукты — срок годности и вес, хозтовары — единицы.
class _ModeReceiveBanner extends StatelessWidget {
  final ShopMode mode;
  final bool chosen;
  const _ModeReceiveBanner({required this.mode, required this.chosen});
  @override
  Widget build(BuildContext context) {
    if (!chosen || mode == ShopMode.services) return const SizedBox.shrink();
    final l = context.l;
    final text = switch (mode) {
      ShopMode.clothing => l.recvModeClothing,
      ShopMode.grocery => l.recvModeGrocery,
      ShopMode.bazaar => l.recvModeBazaar,
      ShopMode.autoparts => l.recvModeAutoparts,
      _ => l.recvModeHardware,
    };
    return Container(
      key: const Key('recvModeBanner'),
      margin: const EdgeInsets.fromLTRB(16, 6, 16, 0),
      padding: const EdgeInsets.fromLTRB(10, 8, 10, 8),
      decoration: BoxDecoration(color: mode.accent.withValues(alpha: 0.09), borderRadius: BorderRadius.circular(12), border: Border.all(color: mode.accent.withValues(alpha: 0.45))),
      child: Row(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Icon(mode.icon, size: 18, color: mode.accent),
          const SizedBox(width: 8),
          Expanded(child: Text(text, style: const TextStyle(fontSize: 12.5))),
        ],
      ),
    );
  }
}
/// 2026-11-28 (подсказка по номеру в приёмке): плашка под полем «Номер детали». Товар компании — «В приход»; справочник, прайс поставщика,
/// своя прошлая находка — «Подставить» (новая строка с названием, маркой и номером); поиск прошёл и ничего нет — «Новая деталь».
class ReceivePartPlaque extends StatelessWidget {
  final List<PartMatch> matches;
  final bool searching;
  final bool searched;
  final bool showPrices;
  final void Function(PartMatch) onAdd;
  final void Function(PartMatch) onFill;
  final VoidCallback onNew;
  const ReceivePartPlaque({
    super.key,
    required this.matches,
    required this.searching,
    required this.searched,
    required this.showPrices,
    required this.onAdd,
    required this.onFill,
    required this.onNew,
  });

  @override
  Widget build(BuildContext context) {
    final l = context.l;
    final pal = context.pal;
    if (searching) return Padding(padding: const EdgeInsets.only(top: 6), child: Text(l.apSearching, key: const Key('recvPartSearching'), style: TextStyle(fontSize: 12, color: pal.textSoft)));
    if (!searched) return const SizedBox.shrink();
    final tone = matches.isEmpty ? pal.warn : pal.success;
    return Container(
      key: const Key('recvPartPlaque'),
      margin: const EdgeInsets.only(top: 6),
      padding: const EdgeInsets.fromLTRB(10, 8, 10, 8),
      decoration: BoxDecoration(color: tone.withValues(alpha: 0.10), borderRadius: BorderRadius.circular(12), border: Border.all(color: tone.withValues(alpha: 0.5))),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          if (matches.isEmpty) Text(l.recvPartNothing, style: TextStyle(color: pal.warn, fontWeight: FontWeight.w700)),
          for (final (i, m) in matches.indexed)
            Padding(
              padding: const EdgeInsets.only(bottom: 4),
              child: Row(
                children: [
                  Expanded(
                    child: Column(
                      crossAxisAlignment: CrossAxisAlignment.start,
                      children: [
                        Text(l.apFound(m.info), key: Key('recvPartFound_$i'), style: TextStyle(fontWeight: FontWeight.w700, color: pal.success)),
                        if (!m.isProduct) Text(partSourceText(l, m, showPrices: showPrices), key: Key('recvPartSrc_$i'), style: TextStyle(fontSize: 12, color: pal.textSoft)),
                      ],
                    ),
                  ),
                  const SizedBox(width: 8),
                  // кнопка в строке: у темы ширина кнопок «во всю строку» — здесь своя, по тексту
                  m.isProduct
                      ? FilledButton.tonal(key: Key('recvPartAdd_$i'), style: FilledButton.styleFrom(minimumSize: const Size(0, 44)), onPressed: () => onAdd(m), child: Text(l.recvPartAdd))
                      : OutlinedButton(key: Key('recvPartFill_$i'), style: OutlinedButton.styleFrom(minimumSize: const Size(0, 44)), onPressed: () => onFill(m), child: Text(l.apFill)),
                ],
              ),
            ),
          Align(
            alignment: AlignmentDirectional.centerStart,
            child: TextButton.icon(key: const Key('recvPartNew'), onPressed: onNew, icon: const Icon(Icons.add_rounded), label: Text(l.recvPartNew)),
          ),
        ],
      ),
    );
  }
}

/// 2026-11-28 (жалоба владельца: «если интернет пропал, поставщики не грузятся»): плашка «Данные из сохранённой копии (нет связи)», пока список
/// поставщиков взят из копии телефона (SupplierCache.stale).
class SuppliersCachedBar extends StatelessWidget {
  const SuppliersCachedBar({super.key});
  @override
  Widget build(BuildContext context) => ValueListenableBuilder<bool>(
    valueListenable: SupplierCache.stale,
    builder: (context, stale, _) => !stale
        ? const SizedBox.shrink()
        : Padding(
            key: const Key('suppliersCachedBar'),
            padding: const EdgeInsets.fromLTRB(16, 0, 16, 4),
            child: Row(
              children: [
                Icon(Icons.cloud_off_rounded, size: 16, color: context.pal.warn),
                const SizedBox(width: 6),
                Expanded(child: Text(context.l.suppliersCached, style: TextStyle(fontSize: 12, color: context.pal.warn, fontWeight: FontWeight.w600))),
              ],
            ),
          ),
  );
}
