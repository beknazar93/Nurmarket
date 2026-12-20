import 'dart:async';
import 'dart:convert';

import 'package:drift/drift.dart' hide Column;
import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';

import '../../core/ai/vision.dart' show SeenMatch;
import '../../core/ui/link_banner.dart';
import '../../core/api/api_client.dart';
import '../../core/catalog/global_products.dart';
import '../../core/db/database.dart';
import '../../l10n/app_localizations.dart';
import '../../core/providers.dart';
import '../../core/theme/tokens.dart';
import '../../core/util/product_picker.dart';
import '../../core/ui/infographic/infographic_data.dart' show StockHealth;
import '../../core/ui/infographic/infographics.dart' show SplitBar;
import '../../core/util/ui.dart';
import '../admin/admin_screens.dart';
import '../scan/code_lookup.dart';
import '../scan/live_shot.dart' show CameraGate;
import '../scan/scan_screen.dart';
import 'stock_scan_page.dart';
import 'audit_money.dart';
import 'auto_part_form.dart' show isAutopartsShop;
import 'product_edit.dart';
import 'product_edit_repository.dart';
import 'product_batches.dart';
import 'product_packages.dart';
import 'receive_lookup.dart';
import 'receive_units.dart';
import 'unit_picker.dart' show qtyErrorText;
import '../../core/units.dart';
import 'stock_repository.dart';
import '../marketplace/paid_tool_ui.dart';
import '../scan/smart_camera.dart';

/// Склад кассира (Т7): остатки, «Приёмка сканером», «Ревизия». Цены и новые товары меняет администратор.
class StockScreen extends ConsumerStatefulWidget {
  final String? filter;

  /// 2026-11-26: подмена камеры в проверках — код, который «считал» сканер (null — закрыли без скана), и «ответ ИИ» по фото.
  @visibleForTesting
  final Future<String?> Function()? debugScan;
  @visibleForTesting
  final Future<List<SeenMatch>?> Function()? debugPhotoSearch;

  /// 2026-12-05: и его уточнение после сверки с эталонами.
  @visibleForTesting
  final Future<List<SeenMatch>>? debugPhotoRefine;
  const StockScreen({super.key, this.filter, this.debugScan, this.debugPhotoSearch, this.debugPhotoRefine});
  @override
  ConsumerState<StockScreen> createState() => _StockScreenState();
}

class _StockScreenState extends ConsumerState<StockScreen> {
  final _q = TextEditingController();
  late String _filter = widget.filter ?? 'all';
  // 14.10, владелец: «фильтр везде, где есть товары» — к остатку добавлены категории.
  String? _category;
  List<Product> _list = [];
  Map<String, PiecePack> _packs = {}; // 2026-10-27 (М4): остаток товара с упаковкой — «12 пачек + 5 шт»
  Timer? _debounce;
  // 2026-10-29 (инфографика, спека Fable): сколько товаров «нет / заканчивается / хватает» — по всему складу (без поиска и категории).
  StockHealth? _health;

  /// 2026-10-30 (оптимизация, п. 13): список берётся окном ([_page] товаров, дальше при прокрутке) — фильтр остатка и поиск в SQL.
  /// Раньше на каждую букву читалось до 20 000 товаров. Номер запроса отсекает устаревшие ответы.
  static const _page = 400;
  int _limit = _page;
  bool _hasMore = false;
  bool _moreBusy = false;
  int _seq = 0;
  int _total = 0; // 2026-10-31: сколько товаров подходит под поиск и фильтр во всей базе телефона (не длина окна)
  bool _refreshing = false;

  /// 2026-12-16 (аудит 16.12, адаптивность): на планшете (≥ 840 dp) у пользователя с правом «Склад» карточка товара открывается справа от списка
  /// (колонка «список | карточка»), а не отдельным экраном; на телефоне — как раньше.
  Product? _selected;
  final _editHandle = EmbeddedEditHandle();

  bool _twoPane(BuildContext context) => MediaQuery.sizeOf(context).width >= 840 && (ref.read(sessionProvider)?.canRoute('/admin/product') ?? false);

  /// Выбор товара в правой колонке; в открытой карточке есть несохранённые правки — сначала спрашиваем (как при выходе с экрана).
  Future<void> _selectProduct(Product p) async {
    if (_selected?.id == p.id) return;
    if (_editHandle.isDirty?.call() == true) {
      final l = context.l;
      final leave = await showDialog<bool>(
        context: context,
        builder: (c) => AlertDialog(
          title: Text(l.leaveAsk),
          content: Text(l.leaveAskSub),
          actions: [
            TextButton(onPressed: () => Navigator.pop(c, false), child: Text(l.leaveNo)),
            FilledButton(onPressed: () => Navigator.pop(c, true), child: Text(l.leaveYes)),
          ],
        ),
      );
      if (leave != true || !mounted) return;
    }
    setState(() => _selected = p);
  }

  @override
  void initState() {
    super.initState();
    _load();
    CameraGate.warmUp().ignore(); // 2026-12-05: список камер — заранее, «поиск по фото» открывает камеру без паузы
  }

  /// 2026-10-31: «Обновить каталог» — полная пересинхронизация с сервера (прерванная загрузка продолжается с места обрыва).
  Future<void> _refreshCatalog() async {
    if (_refreshing) return;
    setState(() => _refreshing = true);
    final l = context.l;
    try {
      await ref.read(catalogRepoProvider).sync(full: true);
      final n = await ref.read(databaseProvider).productCount();
      if (mounted) toast(context, l.catalogRefreshed(n));
    } on ApiException catch (e) {
      if (mounted) toast(context, e.message, error: true);
    }
    if (mounted) setState(() => _refreshing = false);
    if (mounted) await _load();
  }

  @override
  void dispose() {
    _debounce?.cancel();
    super.dispose();
  }

  double _pull = 0;
  bool _lowOpen = false;

  /// Дотянули ниже конца списка (Android — overscroll, iPhone — отскок) больше чем на 70 точек — окно «Заканчивается».
  bool _onScroll(ScrollNotification n) {
    // 2026-10-30 (оптимизация, п. 13): дошли почти до конца — окно растёт на страницу
    if (_hasMore && !_moreBusy && n.metrics.axis == Axis.vertical && n.metrics.extentAfter < 900) {
      _moreBusy = true;
      _limit += _page;
      _load(more: true).whenComplete(() => _moreBusy = false);
    }
    if (n is OverscrollNotification && n.overscroll > 0 && n.dragDetails != null && n.metrics.extentAfter == 0) {
      _pull += n.overscroll;
    } else if (n is ScrollUpdateNotification && n.dragDetails != null && n.metrics.pixels > n.metrics.maxScrollExtent) {
      _pull = n.metrics.pixels - n.metrics.maxScrollExtent;
    } else if (n is ScrollEndNotification) {
      _pull = 0;
    }
    if (_pull > 70 && !_lowOpen) {
      _pull = 0;
      _openLowStock();
    }
    return false;
  }

  Future<void> _openLowStock() async {
    _lowOpen = true;
    HapticFeedback.mediumImpact();
    final l = context.l;
    final all = (await ref.read(databaseProvider).searchProducts('', limit: 20000, extra: (p) => p.isService.equals(false) & lowStockSql(p))).where((p) => !p.isService && isLowStock(p.quantity, p.minQuantity)).toList() // 2026-10-30 (оптимизация, п. 13): из базы только заканчивающиеся // 2026-10-22 (мобилка, админ, П11): порог как на ПК
      ..sort((a, b) => a.quantity.compareTo(b.quantity));
    if (!mounted) return;
    final s = ref.read(sessionProvider);
    await showModalBottomSheet<void>(
      context: context,
      isScrollControlled: true,
      showDragHandle: true,
      builder: (c) => DraggableScrollableSheet(
        expand: false,
        initialChildSize: .6,
        maxChildSize: .92,
        // 2026-11-05 (М5-33): список строится лениво (раньше ListView(children: [for …]) собирал все строки с фото сразу — на складе
        // в тысячи товаров окно открывалось секундами). Первый элемент — заголовок, дальше товары (или «пусто»), в конце — заказ поставщику.
        builder: (c, scroll) {
          final showOrder = all.isNotEmpty && s != null && s.canRoute('/admin/purchase');
          final body = all.isEmpty ? 1 : all.length;
          return ListView.builder(
            controller: scroll,
            padding: const EdgeInsets.fromLTRB(16, 0, 16, 24),
            itemCount: 1 + body + (showOrder ? 1 : 0),
            itemBuilder: (c2, i) {
              if (i == 0) {
                return Padding(
                  padding: const EdgeInsets.only(bottom: 8),
                  child: Text(l.lowStockTitle(all.length), style: const TextStyle(fontSize: 18, fontWeight: FontWeight.w800)),
                );
              }
              if (i <= body) {
                if (all.isEmpty) {
                  return Padding(
                    padding: const EdgeInsets.all(24),
                    child: Text(l.lowStockEmpty, textAlign: TextAlign.center),
                  );
                }
                final p = all[i - 1];
                return ListTile(
                  contentPadding: EdgeInsets.zero,
                  leading: ProductThumb(name: p.name, url: p.imageUrl, size: 40),
                  title: Text(p.name, maxLines: 2, overflow: TextOverflow.ellipsis),
                  trailing: Text(
                    '${qtyText(p.quantity)} ${p.unit}',
                    style: TextStyle(fontWeight: FontWeight.w800, color: p.quantity <= 0 ? context.pal.danger : context.pal.warn),
                  ),
                );
              }
              return Padding(
                padding: const EdgeInsets.only(top: 8),
                child: FilledButton.icon(
                  onPressed: () {
                    Navigator.pop(c);
                    openGated(context, '/admin/purchase'); // 2026-12-13: «Заказ поставщику» — модуль «Закупки», как на кассе
                  },
                  icon: const Icon(Icons.local_shipping_outlined),
                  label: PaidLockLabel(route: '/admin/purchase', child: Text(l.supplierOrder)),
                ),
              );
            },
          );
        },
      ),
    );
    _lowOpen = false;
  }

  Future<void> _productActions(Product p) async {
    final l = context.l;
    final s = ref.read(sessionProvider);
    final canEdit = s != null && s.canRoute('/admin/new-product');
    final action = await showModalBottomSheet<String>(
      context: context,
      builder: (c) => SafeArea(
        child: Column(
          mainAxisSize: MainAxisSize.min,
          children: [
            ListTile(
              leading: ProductThumb(name: p.name, url: p.imageUrl, size: 44),
              title: Text(p.name, style: const TextStyle(fontWeight: FontWeight.w800)),
              subtitle: Text('${_stockText(p)} · ${money(p.price)} ${l.som}${p.barcode == null ? '' : ' · ${p.barcode}'}'),
            ),
            // 2026-10-22 (мобилка, админ): «Цена» → полная карточка товара (product_edit.dart).
            if (s != null && s.canRoute('/admin/product'))
              ListTile(leading: const Icon(Icons.edit_outlined), title: Text(l.peEdit), onTap: () => Navigator.pop(c, 'price')),
            // 2026-10-30 (1.18.12): поступления и партии товара — как в программе на ПК.
            ListTile(leading: const Icon(Icons.history_rounded), title: Text(l.pbTitle), onTap: () => Navigator.pop(c, 'batches')),
            // 14.10, владелец: обучение умной камеры на товаре (3 фото + штрихкод).
            if (canEdit) ListTile(leading: const Icon(Icons.center_focus_strong_rounded), title: Text(l.teachCamera), onTap: () => Navigator.pop(c, 'teach')),
            if (canEdit)
              ListTile(
                leading: Icon(Icons.delete_outline_rounded, color: context.pal.danger),
                title: Text(l.deleteProduct, style: TextStyle(color: context.pal.danger)),
                onTap: () => Navigator.pop(c, 'delete'),
              ),
          ],
        ),
      ),
    );
    if (!mounted) return;
    if (action == 'price') {
      await openProductEditor(context, ref, p);
      await _load(keepWindow: true);
    } else if (action == 'batches') {
      await openProductBatches(context, p);
    } else if (action == 'teach') {
      await teachExistingProduct(context, ref, p);
    } else if (action == 'delete' && await confirmDeleteProduct(context, ref, p)) {
      await _load(keepWindow: true);
    }
  }

  /// 2026-10-30 (оптимизация, п. 13): «нет / заканчивается / хватает» по всему складу — тремя COUNT(*) в SQL, а не по 20 000
  /// прочитанным товарам. Те же пороги, что StockHealth.of (услуги не считаются).
  Future<StockHealth> _healthSql(AppDatabase db) async {
    Future<int> count(Expression<bool> where) async {
      final c = db.products.id.count();
      final q = db.selectOnly(db.products)
        ..addColumns([c])
        ..where(db.products.isService.equals(false) & where);
      return (await q.getSingle()).read(c) ?? 0;
    }

    final p = db.products;
    final out = await count(p.quantity.isSmallerOrEqualValue(0));
    final low = await count(p.quantity.isBiggerThanValue(0) & lowStockSql(p));
    final all = await count(const Constant(true));
    return StockHealth(out, low, all - out - low);
  }

  /// [keepWindow] — окно не сбрасывается (после правки товара); [more] — подгрузка следующей страницы (итоги и упаковки не перечитываются).
  Future<void> _load({bool keepWindow = false, bool more = false}) async {
    final seq = ++_seq;
    if (!keepWindow && !more) _limit = _page;
    final db = ref.read(databaseProvider);
    // фильтр остатка — в SQL (услуги в складе не показываются); порог «заканчивается» — как на ПК, с минимумом товара (lowStockSql)
    final filter = _filter;
    Expression<bool> extra($ProductsTable p) {
      Expression<bool> e = p.isService.equals(false);
      if (filter == 'low') e = e & p.quantity.isBiggerThanValue(0) & lowStockSql(p); // 2026-10-22 (мобилка, админ, П11)
      if (filter == 'out') e = e & p.quantity.isSmallerOrEqualValue(0);
      if (filter == 'in') e = e & p.quantity.isBiggerThanValue(0);
      // 2026-10-31 (режимы магазина): фильтры плиток главной — размеры (одежда), весовые и срок годности (продукты), единицы (хозтовары)
      if (filter == 'sizes') e = e & productHasVariants();
      if (filter == 'weight') e = e & p.isWeight.equals(true);
      if (filter == 'units') e = e & p.isWeight.equals(false) & p.unit.isNotIn(const ['шт', 'шт.', 'pcs', 'Шт', 'ШТ', 'шт ', '']);
      // 2026-11-27 («Аналитика склада»): плитки аналитики открывают склад с этим фильтром — ровно то же условие, что считает аналитика (stock_analytics.dart)
      if (filter == 'zero') e = e & p.quantity.equals(0);
      if (filter == 'minus') e = e & p.quantity.isSmallerThanValue(0);
      if (filter == 'noprice') e = e & p.price.isSmallerOrEqualValue(0);
      if (filter == 'nocode') e = e & (p.barcode.isNull() | p.barcode.equals('')) & p.altBarcodes.equals('') & (p.plu.isNull() | p.plu.equals(''));
      if (filter == 'expiry') {
        final until = DateTime.now().add(const Duration(days: 14));
        String two(int x) => x.toString().padLeft(2, '0');
        e = e & p.expiresOn.isNotNull() & p.expiresOn.isSmallerOrEqualValue('${until.year}-${two(until.month)}-${two(until.day)}');
      }
      return e;
    }

    // 2026-12-10 (аудит, быстродействие): подгрузка — только следующая страница (OFFSET) и дописывание, а не перечитывание всего окна
    final base = _list;
    final list = more
        ? await db.searchProducts(_q.text, category: _category, limit: _page + 1, offset: base.length, extra: extra)
        : await db.searchProducts(_q.text, category: _category, limit: _limit + 1, extra: extra);
    // 2026-12-10 (аудит, быстродействие): весь результат уместился в окно — счётчик равен длине списка, второй проход по таблице (COUNT) не нужен
    final total = more ? _total : (list.length <= _limit ? list.length : await db.countProducts(_q.text, category: _category, extra: extra));
    final health = _q.text.trim().isEmpty && _category == null && !more ? await _healthSql(db) : null;
    final packs = more ? null : await PackageStore.read(db);
    if (!mounted || seq != _seq) return; // пришёл более новый запрос — этот ответ устарел
    if (more && !identical(base, _list)) return; // список успели заменить — страница устарела
    setState(() {
      if (more) {
        _hasMore = list.length > _page;
        _list = [...base, ...(_hasMore ? list.sublist(0, _page) : list)];
      } else {
        _hasMore = list.length > _limit;
        _list = _hasMore ? list.sublist(0, _limit) : list;
      }
      _total = total;
      if (health != null) _health = health;
      if (packs != null) _packs = packs;
    });
  }

  /// 2026-11-28: «Арт. CZ-031 · » перед ценой — только в сфере «Автозапчасти» и если у товара есть артикул.
  String _partPrefix(Product p, AppLocalizations l) {
    final prefs = ref.read(prefsProvider);
    final sku = (p.sku ?? '').trim();
    return isAutopartsShop(prefs.shop, prefs.shopChosen) && sku.isNotEmpty ? '${l.apPartLine(sku)} · ' : '';
  }

  /// 2026-10-27 (М4): остаток товара: с поштучной упаковкой — «12 пачек + 5 шт», без неё — «245 шт» как раньше.
  String _stockText(Product p) {
    final pk = _packs[p.id];
    return pk == null
        ? '${qtyText(p.quantity)} ${p.unit}'
        : stockWithPack(qtyText, p.quantity, pk, packWord: context.l.pkPackShort, pcs: context.l.pkPcs);
  }

  /// Нажатие на товар: с правом «Склад» — карточка товара, иначе — действия с ним (как раньше, вынесено из строки списка).
  Future<void> _openProduct(Product p) async {
    final s = ref.read(sessionProvider);
    if (s != null && s.canRoute('/admin/product')) {
      if (_twoPane(context)) {
        await _selectProduct(p);
        return;
      }
      await openProductEditor(context, ref, p);
      await _load(keepWindow: true);
    } else {
      await _productActions(p);
    }
  }

  /// 2026-11-26: найденный сканером или по фото товар — в строку поиска (по названию) без фильтров остатка и категории,
  /// чтобы его не спрятал «Заканчивается». Название товара не нашлось в списке (редкий случай) — ищем по коду.
  Future<void> _showFound(Product p, {String? code}) async {
    _debounce?.cancel();
    setState(() {
      _filter = 'all';
      _category = null;
      _q.text = p.name;
    });
    await _load();
    if (!mounted) return;
    if (code != null && !_list.any((x) => x.id == p.id)) {
      _q.text = code;
      await _load();
    }
  }

  /// 2026-11-26: «Сканер штрихкода» — камера читает один код, дальше как в продаже ([CodeLookup]: телефон, потом сервер;
  /// штрихкод упаковки и размера, весовая этикетка). Не нашли — код остаётся в поиске и сказано, нашёл ли сервер (связи нет — отдельный текст).
  Future<void> _scan() async {
    final raw = await (widget.debugScan?.call() ?? StockScanPage.open(context));
    final code = raw?.trim() ?? '';
    if (code.isEmpty || !mounted) return;
    final hit = await CodeLookup.find(ref.read(databaseProvider), ref.read(apiProvider), code);
    if (!mounted) return;
    final l = context.l;
    final p = hit.product;
    if (p != null) {
      await _showFound(p, code: code);
      if (mounted) toast(context, l.stockScanFound(code, p.name));
      return;
    }
    _debounce?.cancel();
    setState(() => _q.text = code);
    await _load();
    if (mounted) toast(context, hit.unavailable ? l.notFoundOffline(code) : l.barcodeNotFound(code), error: true);
  }

  /// 2026-11-26: «Поиск по фото» («по виду») — снимок и распознавание уже существующей «Умной камерой» (режим «Продажа»:
  /// штрихкод со снимка, ИИ, сверка с обученными товарами). Результат — список подходящих товаров склада с остатком и ценой, без закупки.
  /// Ключа ИИ нет / нет права на ИИ — подсказку показывает [photoAndRecognize]; связи нет — сообщение до съёмки.
  Future<void> _photoSearch() async {
    final l = context.l;
    final List<SeenMatch>? matches;
    Future<List<SeenMatch>>? refined; // 2026-12-05: список — сразу после ответа ИИ, сверка с эталонами дописывается в открытое окно
    if (widget.debugPhotoSearch != null) {
      matches = await widget.debugPhotoSearch!();
      refined = widget.debugPhotoRefine;
    } else {
      if (ref.read(apiProvider).link.value.offline) {
        toast(context, l.stockPhotoOffline, error: true);
        return;
      }
      matches = await photoAndRecognize(context, ref, 'sale', onRefine: (f) => refined = f);
    }
    if (matches == null || !mounted) return;
    var found = _photoFound(matches);
    if (found.isEmpty && refined != null) {
      // показывать нечего — дожидаемся сверки с эталонами
      found = _photoFound(await refined!);
      refined = null;
      if (!mounted) return;
    }
    if (found.isEmpty) {
      toast(context, l.stockPhotoNone, error: true);
      return;
    }
    final picked = await showModalBottomSheet<Product>(
      context: context,
      isScrollControlled: true,
      showDragHandle: true,
      builder: (c) => _PhotoResults(found, refined: refined?.then(_photoFound), stockText: _stockText),
    );
    if (picked != null && mounted) await _showFound(picked);
  }

  /// Подходящие товары снимка: без услуг и повторов, лучшие первыми, не больше 10.
  List<Product> _photoFound(List<SeenMatch> matches) {
    final best = <String, (Product, double)>{};
    for (final m in matches) {
      for (final (p, score) in m.candidates) {
        if (p.isService) continue;
        if (score > (best[p.id]?.$2 ?? 0)) best[p.id] = (p, score);
      }
    }
    return (best.values.toList()..sort((a, b) => b.$2.compareTo(a.$2))).take(10).map((e) => e.$1).toList();
  }

  @override
  Widget build(BuildContext context) {
    final l = context.l;
    final pal = context.pal;
    // 2026-10-26 (живой аудит, П7, В-3): плавающая «Новый товар» убрана — она перекрывала строки списка (касание по
    // товару открывало создание), а плитка «Новый товар» уже есть над поиском.
    // 2026-12-10 (аудит, адаптивность): на низком экране или при крупном шрифте (320×640 при ×1,5 — «высота / шрифт» < 560) шапка с плитками,
    // поиском и фильтрами съедала всю высоту, и список товаров не помещался. Тогда шапка едет первой строкой самого списка и прокручивается с ним.
    // 2026-12-11 (живая проверка): шапка (плитки действий, фильтры, полоса остатков) теперь ВСЕГДА едет первой строкой списка и прокручивается
    // с ним — в портрете она занимала ~60 % экрана, в альбоме — весь экран. Закреплены только поиск и плашка «Остатки на ЧЧ:ММ».
    // В альбоме (высота < 500) плитки действий — одним рядом, заголовок «Склад» убран (вкладка видна в боковой панели).
    final land = isLandscapeCompact(context);
    final pinned = <Widget>[
        const LinkBanner(catalog: true, margin: EdgeInsets.fromLTRB(16, 0, 16, 8)), // 2026-10-29 (аудит, п. 5): «Остатки на ЧЧ:ММ»
        Padding(
          padding: EdgeInsets.fromLTRB(16, land ? 4 : 0, 16, 6),
          // 2026-11-26 (владелец: «на складе поиск сканером и по виду»): рядом с поиском по названию — сканер штрихкода и поиск по фото
          child: Row(
            children: [
              Expanded(
                child: TextField(
                  controller: _q,
                  onChanged: (_) {
                    _debounce?.cancel();
                    _debounce = Timer(const Duration(milliseconds: 300), _load);
                  },
                  decoration: InputDecoration(hintText: l.findProduct, prefixIcon: const Icon(Icons.search_rounded)),
                ),
              ),
              const SizedBox(width: 4),
              IconButton(
                key: const Key('stockScanBtn'),
                tooltip: l.stockScanBtn,
                constraints: const BoxConstraints(minWidth: 48, minHeight: 48),
                icon: const Icon(Icons.qr_code_scanner_rounded, color: T.accent),
                onPressed: _scan,
              ),
              IconButton(
                key: const Key('stockPhotoBtn'),
                tooltip: l.stockPhotoBtn,
                constraints: const BoxConstraints(minWidth: 48, minHeight: 48),
                icon: const Icon(Icons.image_search_rounded, color: T.accent),
                onPressed: _photoSearch,
              ),
            ],
          ),
        ),
    ];
    final header = <Widget>[
        if (land)
          Padding(
            padding: const EdgeInsets.fromLTRB(16, 0, 16, 0),
            child: Row(
              children: [
                Expanded(child: _StockAction(icon: Icons.add_rounded, text: l.receiveByScanner, accent: true, onTap: () => context.push('/stock/receive'))),
                const SizedBox(width: 6),
                Expanded(child: _StockAction(icon: Icons.fact_check_outlined, text: l.audit, lockRoute: '/stock/audit', onTap: () => openGated(context, '/stock/audit'))),
                const SizedBox(width: 6),
                Expanded(child: _StockAction(icon: Icons.add_box_outlined, text: l.newProduct, onTap: () => context.push('/admin/new-product'))),
                const SizedBox(width: 6),
                Expanded(child: _StockAction(icon: Icons.upload_file_rounded, text: l.bulkImport, lockRoute: '/stock/import', onTap: () => openGated(context, '/stock/import'))),
                const SizedBox(width: 6),
                Expanded(child: _StockAction(icon: Icons.photo_camera_rounded, text: l.smartCam, onTap: () => context.push('/admin/smartcam'))),
              ],
            ),
          )
        else ...[
        Padding(
          padding: const EdgeInsets.symmetric(horizontal: 16),
          child: Row(
            children: [
              Expanded(
                child: Panel(
                  color: T.accent,
                  onTap: () => context.push('/stock/receive'),
                  child: Row(
                    children: [
                      Icon(Icons.add_rounded, color: context.pal.action),
                      const SizedBox(width: 8),
                      Expanded(
                        child: Text(
                          l.receiveByScanner,
                          style: const TextStyle(fontWeight: FontWeight.w800, color: T.navy),
                        ),
                      ),
                    ],
                  ),
                ),
              ),
              const SizedBox(width: 10),
              Expanded(
                child: Panel(
                  onTap: () => openGated(context, '/stock/audit'), // 2026-12-13: «Ревизия» — отдельный модуль, как на кассе
                  child: Row(
                    children: [
                      const Icon(Icons.fact_check_outlined),
                      const SizedBox(width: 8),
                      Expanded(
                        child: PaidLockLabel(route: '/stock/audit', child: Text(l.audit, style: const TextStyle(fontWeight: FontWeight.w800))),
                      ),
                    ],
                  ),
                ),
              ),
            ],
          ),
        ),
        // 13.10, владелец: «на складе нет создания товара и массовой загрузки товара» (и умная камера — Т9).
        Padding(
          padding: const EdgeInsets.fromLTRB(16, 10, 16, 0),
          child: Row(
            children: [
              Expanded(
                child: _StockAction(icon: Icons.add_box_outlined, text: l.newProduct, onTap: () => context.push('/admin/new-product')),
              ),
              const SizedBox(width: 6),
              Expanded(
                child: _StockAction(icon: Icons.upload_file_rounded, text: l.bulkImport, lockRoute: '/stock/import', onTap: () => openGated(context, '/stock/import')),
              ),
              const SizedBox(width: 6),
              Expanded(
                child: _StockAction(icon: Icons.photo_camera_rounded, text: l.smartCam, onTap: () => context.push('/admin/smartcam')),
              ),
            ],
          ),
        ),
        ],
        if (const {'sizes', 'weight', 'units', 'expiry', 'zero', 'minus', 'noprice', 'nocode'}.contains(_filter))
          Padding(
            padding: const EdgeInsets.fromLTRB(16, 0, 16, 6),
            child: Align(
              alignment: Alignment.centerLeft,
              child: InputChip(
                key: const Key('stockModeFilter'),
                avatar: const Icon(Icons.filter_alt_rounded, size: 18),
                label: Text(switch (_filter) {
                  'sizes' => l.stockFilterSizes,
                  'weight' => l.stockFilterWeight,
                  'units' => l.stockFilterUnits,
                  'zero' => l.saZero,
                  'minus' => l.saMinus,
                  'noprice' => l.saNoPrice,
                  'nocode' => l.saNoCode,
                  _ => l.stockFilterExpiry,
                }),
                deleteButtonTooltipMessage: l.stockFilterClear,
                onDeleted: () {
                  setState(() => _filter = 'all');
                  _load();
                },
              ),
            ),
          ),
        ProductFilterBar(
          padding: const EdgeInsets.symmetric(horizontal: 16),
          stock: switch (_filter) {
            'low' => StockFilter.low,
            'out' => StockFilter.out,
            'in' => StockFilter.inStock,
            _ => StockFilter.all,
          },
          category: _category,
          onChanged: (st, c) {
            setState(() {
              _filter = switch (st) {
                StockFilter.low => 'low',
                StockFilter.out => 'out',
                StockFilter.inStock => 'in',
                StockFilter.all => 'all',
              };
              _category = c;
            });
            _load();
          },
        ),
        if (_health != null && _health!.total > 0)
          Padding(
            padding: const EdgeInsets.fromLTRB(16, 8, 16, 4),
            child: _StockHealthStrip(
              _health!,
              onTap: () {
                setState(() => _filter = _health!.runningOut > 0 ? 'low' : 'all');
                _load();
              },
            ),
          ),
    ];
    final twoPane = _twoPane(context);
    final listPane = Column(
      children: [
        if (!land) ScreenTitle(l.tabStock, back: false),
        ...pinned,
        Expanded(
          child: RefreshIndicator(
            onRefresh: () async {
              try {
                await ref.read(catalogRepoProvider).sync();
              } on ApiException catch (e) {
                if (context.mounted) toast(context, e.message, error: true);
              }
              await _load(keepWindow: true);
            },
            // 13.10, владелец: «долистать до низа и ещё потянуть вверх — плавно открывается окно с низким остатком».
            child: NotificationListener<ScrollNotification>(
              onNotification: _onScroll,
              child: ListView.separated(
                physics: const AlwaysScrollableScrollPhysics(),
                padding: const EdgeInsets.fromLTRB(0, 4, 0, 16), // у шапки свои отступы 16 — боковые отступы строк ниже
                itemCount: _list.length + 3,
                separatorBuilder: (_, _) => const SizedBox(height: 6),
                itemBuilder: (c, i) {
                  if (i == 0) return Column(children: header);
                  i -= 1;
                  Widget pad(Widget w) => Padding(padding: const EdgeInsets.symmetric(horizontal: 16), child: w);
                  // 2026-10-31: первая строка списка — «Показано N из M» / «Товаров: M» (M — по базе телефона, не по окну) и «Обновить каталог»;
                  // она прокручивается вместе со списком и не отнимает высоту у экрана
                  if (i == 0) {
                    return pad(Wrap(
                      alignment: WrapAlignment.spaceBetween,
                      crossAxisAlignment: WrapCrossAlignment.center,
                      children: [
                        Text(
                          _list.length < _total ? l.stockCountShown(_list.length, _total) : l.stockCountAll(_total),
                          style: TextStyle(fontSize: 12.5, color: pal.textSoft, fontWeight: FontWeight.w600),
                        ),
                        TextButton.icon(
                          onPressed: _refreshing ? null : _refreshCatalog,
                          icon: _refreshing ? const SizedBox(width: 14, height: 14, child: CircularProgressIndicator(strokeWidth: 2)) : const Icon(Icons.refresh_rounded, size: 18),
                          label: Text(l.catalogRefresh),
                        ),
                      ],
                    ));
                  }
                  i -= 1;
                  if (i == _list.length) {
                    return pad(Padding(
                      padding: const EdgeInsets.all(12),
                      child: Column(
                        children: [
                          Text(l.pricesByAdmin, style: TextStyle(fontSize: 12, color: pal.textSoft)),
                          const SizedBox(height: 10),
                          Text(
                            l.lowStockPull,
                            style: TextStyle(fontSize: 12.5, fontWeight: FontWeight.w700, color: pal.textSoft),
                          ),
                          const SizedBox(height: 40),
                        ],
                      ),
                    ));
                  }
                  final p = _list[i];
                  final color = p.quantity <= 0 ? T.danger : (isLowStock(p.quantity, p.minQuantity) ? T.warn : null);
                  return pad(Panel(
                    color: twoPane && _selected?.id == p.id ? T.accent.withValues(alpha: .25) : null, // 2026-12-16: выбранный товар в двух колонках
                    // 13.10, владелец: «кнопку удалить товар добавь» — нажатие на товар: действия с ним
                    // 2026-10-22 (мобилка, админ): владелец — «нельзя редактировать товары на складе». С правом «Склад» —
                    // сразу карточка товара (правка, остаток документом, обучение камеры и удаление — в её меню).
                    onTap: () => _openProduct(p),
                    padding: const EdgeInsets.symmetric(horizontal: 12, vertical: 10),
                    child: Row(
                      children: [
                        ProductThumb(name: p.name, url: p.imageUrl, size: 40),
                        const SizedBox(width: 10),
                        Expanded(
                          child: Column(
                            crossAxisAlignment: CrossAxisAlignment.start,
                            children: [
                              Text(
                                p.name,
                                maxLines: 2,
                                overflow: TextOverflow.ellipsis,
                                style: const TextStyle(fontWeight: FontWeight.w600),
                              ),
                              // 2026-11-28 (сфера «Автозапчасти»): номер детали (артикул) в строке товара
                              Text(
                                '${_partPrefix(p, l)}${money(p.price)} ${l.som}',
                                style: TextStyle(fontSize: 12, color: pal.textSoft),
                              ),
                            ],
                          ),
                        ),
                        Text(
                          _stockText(p),
                          style: TextStyle(fontWeight: FontWeight.w800, color: color),
                        ),
                        // 2026-10-30 (1.18.12): «Поступления и партии» — кнопка в строке (нажатие на строку у администратора открывает карточку)
                        SizedBox(
                          width: 40,
                          height: 40,
                          child: IconButton(
                            key: ValueKey('batches-${p.id}'),
                            padding: EdgeInsets.zero,
                            tooltip: l.pbTitle,
                            icon: Icon(Icons.history_rounded, size: 22, color: pal.textSoft),
                            onPressed: () => openProductBatches(context, p),
                          ),
                        ),
                      ],
                    ),
                  ));
                },
              ),
            ),
          ),
        ),
      ],
    );
    if (!twoPane) return MaxWidthBody(child: listPane);
    // две колонки «список | карточка товара»: карточка — тот же экран, что на телефоне, без кнопки «назад»; после удаления колонка очищается
    return Row(
      children: [
        SizedBox(width: 400, child: listPane),
        VerticalDivider(width: 1, color: pal.border),
        Expanded(
          child: _selected == null
              ? EmptyState(
                  icon: Icons.inventory_2_outlined,
                  text: context.t5('Выберите товар в списке слева', 'Сол жактагы тизмеден товарды тандаңыз', 'Chapdagi ro\'yxatdan tovarni tanlang', 'Pick a product from the list on the left', 'Soldaki listeden bir ürün seçin'),
                )
              : ProductEditScreen(
                  key: ValueKey(_selected!.id),
                  product: _selected!,
                  embedded: true,
                  handle: _editHandle,
                  onSaved: () => _load(keepWindow: true),
                  onClosed: () {
                    setState(() => _selected = null);
                    _load(keepWindow: true);
                  },
                ),
        ),
      ],
    );
  }
}

// ======================================================================== приёмка

/// 2026-10-26 (живой аудит, П7, С-14): что дал один скан в приёмке и ревизии — товар и сколько штук прибавить.
/// Штрихкод упаковки (доп. штрихкод с количеством, new_item.dart «В упаковке») прибавляет всю упаковку, обычный — 1.
/// Этикетка весов — не товар поставки (allowWeightLabel: false), как в самом сканере.
Future<({Product product, double qty})?> receiveScanHit(AppDatabase db, String code) async {
  final hit = await db.productByScan(code, allowWeightLabel: false);
  if (hit == null) return null;
  return (product: hit.product, qty: hit.qty ?? 1);
}

/// Приёмка сканером (Т16): каждый скан — +1 штука (штрихкод упаковки — вся упаковка); неизвестный штрихкод — администратору; без цен.
class ReceiveScreen extends ConsumerStatefulWidget {
  /// Только для проверок без камеры: коды, которые «отсканировал» кассир.
  @visibleForTesting
  final Future<List<String>?> Function()? debugScan;
  const ReceiveScreen({super.key, this.debugScan});
  @override
  ConsumerState<ReceiveScreen> createState() => _ReceiveScreenState();
}

class _ReceiveScreenState extends ConsumerState<ReceiveScreen> {
  final List<StockLine> _lines = [];
  final List<String> _unknown = [];
  // 2026-10-27: сколько раз отсканирован неизвестный код (раньше повтор не считался), что про него нашлось, какой код ищем сейчас
  final Map<String, double> _unknownQty = {};
  final Map<String, ReceiveFind> _finds = {};
  final Set<String> _searching = {};
  bool _busy = false;

  static const _draftKey = 'receive.draft';

  GlobalProducts? get _globals {
    try {
      return ref.read(globalProductsProvider);
    } catch (_) {
      return null;
    }
  }

  /// Завести, привязать или исправить штрихкод — только с правом на товары (как «Новый товар»).
  bool get _canEdit => ref.read(sessionProvider)?.canRoute('/admin/new-product') ?? false;

  @override
  void initState() {
    super.initState();
    _restore();
  }

  /// «Отложить» — черновик остаётся на телефоне до следующего открытия.
  Future<void> _restore() async {
    final raw = await ref.read(databaseProvider).getSetting(_draftKey);
    if (raw == null || raw.isEmpty) return;
    final j = jsonDecode(raw) as Map<String, dynamic>;
    setState(() {
      for (final m in (j['lines'] as List).cast<Map>()) {
        _lines.add(
          StockLine(
            productId: m['productId'] as String,
            name: m['name'] as String,
            before: (m['before'] as num).toDouble(),
            qty: (m['qty'] as num).toDouble(),
            unit: unitOrPcs(m['unit'] as String?), // 2026-11-08: единица из карточки переживает «Отложить»
          ),
        );
      }
      _unknown.addAll((j['unknown'] as List).cast<String>());
      final q = j['unknownQty'];
      if (q is Map) {
        for (final e in q.entries) {
          _unknownQty['${e.key}'] = (e.value as num).toDouble();
        }
      }
    });
    // что про неизвестные коды нашлось (без сети: локальный справочник и телефон)
    for (final code in List.of(_unknown)) {
      unawaited(_recheck(code, network: false));
    }
  }

  Future<void> _saveDraft() => ref
      .read(databaseProvider)
      .setSetting(
        _draftKey,
        jsonEncode({
          'lines': _lines.map((l) => {'productId': l.productId, 'name': l.name, 'before': l.before, 'qty': l.qty, 'unit': l.unit}).toList(),
          'unknown': _unknown,
          'unknownQty': _unknownQty,
        }),
      );

  Future<void> _scan() async {
    final codes = await (widget.debugScan?.call() ??
        Navigator.of(context).push<List<String>>(MaterialPageRoute(builder: (_) => const ScanScreen(initial: ScanMode.receive, returnCodes: true))));
    if (codes == null) return;
    final db = ref.read(databaseProvider);
    for (final code in codes) {
      // 2026-10-26: сначала телефон (и UPC-A <-> EAN-13, и упаковка) — быстро. Неизвестное — сервер и справочник NurCRM.
      final hit = await receiveScanHit(db, code);
      if (hit != null) {
        _addLine(hit.product, hit.qty);
        continue;
      }
      // повторный скан неизвестного кода считается (раньше терялся)
      if (_unknown.contains(code)) {
        _unknownQty[code] = (_unknownQty[code] ?? 1) + 1;
        continue;
      }
      _unknown.add(code);
      _unknownQty[code] = 1;
      if (mounted) setState(() {});
      await _recheck(code);
    }
    if (mounted) setState(() {});
    await _saveDraft();
  }

  void _addLine(Product p, double qty) {
    final i = _lines.indexWhere((l) => l.productId == p.id);
    if (i >= 0) {
      _lines[i].qty += qty;
    } else {
      _lines.insert(0, StockLine(productId: p.id, name: p.name, before: p.quantity, qty: qty, unit: unitOrPcs(p.unit))); // 2026-11-08: единица из карточки (л, кг, м…)
    }
  }

  /// Найти неизвестный код: сервер -> справочник NurCRM. Товар нашёлся — в строки приёмки с накопленным количеством.
  Future<void> _recheck(String code, {bool network = true, bool fresh = false}) async {
    if (_searching.contains(code)) return;
    if (mounted) setState(() => _searching.add(code));
    try {
      final f = await resolveReceiveCode(ref.read(databaseProvider), ref.read(apiProvider), _globals, code, network: network, fresh: fresh);
      if (!mounted) return;
      if (f.kind == ReceiveKind.found) {
        _unknown.remove(code);
        _addLine(f.product!, (_unknownQty.remove(code) ?? 1) * f.qty);
        _finds.remove(code);
      } else {
        _finds[code] = f;
      }
    } finally {
      if (mounted) setState(() => _searching.remove(code));
    }
    await _saveDraft();
  }

  Future<void> _addNew(String code) async {
    if (!_canEdit) {
      toast(context, context.l.recvNoRight, error: true);
      return;
    }
    await context.push('/admin/new-product?barcode=${Uri.encodeComponent(code)}'); // 2026-11-28: номер детали бывает с пробелом, «/» и «#»
    if (mounted) await _recheck(code, fresh: true);
  }

  /// «Привязать штрихкод» (доп. код к похожему товару) и «Исправить» (основной код карточки) — через карточку товара.
  Future<void> _bind(String code, Product p, {required bool fix}) async {
    final l = context.l;
    if (!_canEdit) {
      toast(context, l.recvNoRight, error: true);
      return;
    }
    try {
      final repo = ref.read(productEditRepoProvider);
      final local = await ref.read(databaseProvider).productById(p.id) ?? p;
      final before = ProductDraft.fromServer(await repo.load(p.id), local);
      final after = fix ? before.copyWith(barcode: code) : before.copyWith(alt: [...before.alt, code]);
      await repo.save(p.id, before, after, canPrices: false);
      if (!mounted) return;
      toast(context, fix ? l.recvFixed : l.recvBound(p.name));
      await _recheck(code, network: false, fresh: true);
    } on ApiException catch (e) {
      if (mounted) toast(context, e.message, error: true);
    }
  }

  Future<void> _post() async {
    final l = context.l;
    if (_busy) return; // 2026-10-22 (мобилка, деньги, К-7): двойное нажатие — одна приёмка
    setState(() => _busy = true);
    try {
      final sent = await ref.read(stockRepoProvider).postReceiving(_lines.where((x) => x.qty > 0).toList());
      await ref.read(databaseProvider).setSetting(_draftKey, '');
      if (!mounted) return;
      toast(context, sent ? l.receivedOk : l.receivedQueued);
      Navigator.pop(context);
    } on ApiException catch (e) {
      // 2026-10-22: приход уже в очереди («Синхронизация», с причиной) — черновик не оставляем, иначе повторное
      // «Провести» прибавило бы остаток ещё раз.
      await ref.read(databaseProvider).setSetting(_draftKey, '');
      if (!mounted) return;
      toast(context, l.receiveNotAccepted(e.message), error: true);
      Navigator.pop(context);
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  /// Карточка кода, которого нет в каталоге: что нашлось в справочнике NurCRM и что с этим можно сделать.
  Widget _unknownCard(String code) {
    final l = context.l;
    final f = _finds[code];
    final qty = _unknownQty[code] ?? 1;
    final searching = _searching.contains(code);
    final canEdit = _canEdit;
    final lines = <Widget>[];
    final buttons = <Widget>[];
    Widget head(String t) => Text(t, style: TextStyle(color: context.pal.warn, fontWeight: FontWeight.w800));
    Widget small(String t) => Text(t, style: TextStyle(color: context.pal.warn, fontSize: 12));
    Widget button(String label, VoidCallback onTap, {Key? key}) => FilledButton.tonal(
      key: key,
      style: FilledButton.styleFrom(minimumSize: const Size(0, 48)),
      onPressed: searching ? null : onTap,
      child: Text(label),
    );
    switch (f?.kind) {
      case ReceiveKind.typo:
        lines.add(head(l.recvTypo(f!.product!.name, f.product!.barcode ?? '', code)));
        if (canEdit) buttons.add(button(l.recvFixCode, () => _bind(code, f.product!, fix: true), key: ValueKey('fix_$code')));
      case ReceiveKind.similar:
        lines.add(head(l.recvFoundGlobal(f!.global!.name)));
        lines.add(small(l.recvLooksLike(f.product!.name)));
        if (canEdit) {
          buttons.add(button(l.recvBindCode, () => _bind(code, f.product!, fix: false), key: ValueKey('bind_$code')));
          buttons.add(button(l.recvAddProduct, () => _addNew(code), key: ValueKey('add_$code')));
        }
      case ReceiveKind.global:
        lines.add(head(l.recvFoundGlobal(f!.global!.name)));
        if (canEdit) buttons.add(button(l.recvAddProduct, () => _addNew(code), key: ValueKey('add_$code')));
      case ReceiveKind.offline:
        // 2026-10-30: сервер не ответил — это не «неизвестный код»; проверить снова
        lines.add(head(l.recvOffline));
        if (!searching) {
          lines.add(small(l.recvOfflineHint(code)));
          buttons.add(button(l.recvRetry, () => _recheck(code, fresh: true), key: ValueKey('retry_$code')));
        }
      default:
        lines.add(head(l.unknownBarcode));
        if (!searching) {
          lines.add(small(l.unknownBarcodeHint(code)));
          if (canEdit) buttons.add(button(l.recvAddProduct, () => _addNew(code), key: ValueKey('add_$code')));
        }
    }
    if (searching) lines.add(small(l.recvSearching(code)));
    if (!canEdit && f != null && f.kind != ReceiveKind.none) lines.add(small(l.recvNoRight));
    return Container(
      key: ValueKey('unknown_$code'),
      margin: const EdgeInsets.only(top: 8),
      padding: const EdgeInsets.all(12),
      decoration: BoxDecoration(color: context.pal.warnSoft, borderRadius: BorderRadius.circular(12)),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Row(
            crossAxisAlignment: CrossAxisAlignment.start,
            children: [
              Expanded(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: lines)),
              if (qty > 1) Padding(padding: const EdgeInsets.only(left: 8), child: head('×${qtyText(qty)}')),
              IconButton(
                key: ValueKey('drop_$code'),
                constraints: const BoxConstraints(minWidth: 48, minHeight: 48), // 2026-11-13 (аудит UX мобилки, п. 3): было compact = 40 dp
                icon: const Icon(Icons.close_rounded, size: 20),
                onPressed: () {
                  setState(() {
                    _unknown.remove(code);
                    _unknownQty.remove(code);
                    _finds.remove(code);
                  });
                  _saveDraft();
                },
              ),
            ],
          ),
          if (searching) const Padding(padding: EdgeInsets.only(top: 6), child: LinearProgressIndicator()),
          if (buttons.isNotEmpty) Padding(padding: const EdgeInsets.only(top: 8), child: Wrap(spacing: 8, runSpacing: 8, children: buttons)),
        ],
      ),
    );
  }

  @override
  Widget build(BuildContext context) {
    final l = context.l;
    final pal = context.pal;
    final pieces = _lines.fold<double>(0, (s, x) => s + x.qty);
    // 2026-11-08: все строки — штуки: прежние подписи «N шт»; есть литры, кг, метры — итог по единицам («10 л · 5 шт»)
    final allPcs = receiveAllPieces(_lines.map((x) => x.unit));
    final totals = receiveTotalsText([for (final x in _lines) (unit: x.unit, qty: x.qty)]);
    return Scaffold(
      appBar: ScreenTitle(l.receiving, subtitle: l.receiveNoSupplier),
      body: ListView(
        padding: const EdgeInsets.fromLTRB(16, 4, 16, 16),
        children: [
          InkWell(
            onTap: _scan,
            borderRadius: BorderRadius.circular(18),
            child: Container(
              padding: const EdgeInsets.symmetric(vertical: 22),
              decoration: BoxDecoration(
                border: Border.all(color: pal.text, width: 1.6),
                borderRadius: BorderRadius.circular(18),
              ),
              child: Column(
                children: [
                  const Icon(Icons.qr_code_scanner_rounded, size: 32),
                  const SizedBox(height: 8),
                  Text(l.scanProduct, style: const TextStyle(fontWeight: FontWeight.w800, fontSize: 15)),
                  Text(l.eachScanPlusOne, style: TextStyle(fontSize: 12, color: pal.textSoft)),
                ],
              ),
            ),
          ),
          const SizedBox(height: 14),
          Row(
            children: [
              Text(l.accepted, style: const TextStyle(fontWeight: FontWeight.w800)),
              const SizedBox(width: 8),
              // 2026-10-27: на 360 dp с шрифтом 1,3 (ky/uz) подпись не помещалась в строку
              Expanded(child: Text(allPcs ? l.goodsPieces(_lines.length, qtyText(pieces)) : '${_lines.length} · $totals', textAlign: TextAlign.end, style: TextStyle(fontSize: 12.5, color: pal.textSoft))),
            ],
          ),
          const SizedBox(height: 6),
          for (var i = 0; i < _lines.length; i++)
            Padding(
              padding: const EdgeInsets.symmetric(vertical: 6),
              child: Row(
                children: [
                  Expanded(
                    child: Column(
                      crossAxisAlignment: CrossAxisAlignment.start,
                      children: [
                        Text(_lines[i].name, style: const TextStyle(fontWeight: FontWeight.w700)),
                        // 2026-11-08: «было 3 л → станет 3 + 10 = 13 л» — единица из карточки, количество прибавляется к остатку
                        Text(
                          _lines[i].qty > 0 ? '${l.wasPieces(qtyWithUnit(_lines[i].before, _lines[i].unit))} → ${receiveSumText(_lines[i].before, _lines[i].qty, _lines[i].unit)}' : l.wasPieces(qtyWithUnit(_lines[i].before, _lines[i].unit)),
                          style: TextStyle(fontSize: 12, color: pal.textSoft),
                        ),
                      ],
                    ),
                  ),
                  IconButton.outlined(
                    onPressed: () {
                      setState(() {
                        _lines[i].qty -= 1;
                        if (_lines[i].qty <= 0) _lines.removeAt(i);
                      });
                      _saveDraft();
                    },
                    icon: const Icon(Icons.remove, size: 18),
                  ),
                  InkWell(
                    onTap: () async {
                      final line = _lines[i];
                      final v = await askNumber(context, title: line.name, initial: line.qty, kind: NumKind.qty, suffix: line.unit);
                      if (v != null && v >= 0) {
                        // 2026-11-08: дробное число — только в единицах, где оно возможно (л, кг, м…); у «шт» — целое
                        final bad = qtyErrorText(l, line.unit, v);
                        if (bad != null) {
                          if (context.mounted) toast(context, bad, error: true);
                          return;
                        }
                        setState(() => line.qty = v);
                        _saveDraft();
                      }
                    },
                    child: SizedBox(
                      width: 72,
                      child: FittedBox(
                        fit: BoxFit.scaleDown,
                        child: Text(
                          qtyWithUnit(_lines[i].qty, _lines[i].unit), // 2026-11-08: число с единицей («10 л»), а не голое «10»
                          textAlign: TextAlign.center,
                          style: const TextStyle(fontWeight: FontWeight.w800, fontSize: 16),
                        ),
                      ),
                    ),
                  ),
                  IconButton.filled(
                    style: IconButton.styleFrom(backgroundColor: context.pal.action),
                    onPressed: () {
                      setState(() => _lines[i].qty += 1);
                      _saveDraft();
                    },
                    icon: Icon(Icons.add, size: 18, color: context.pal.onAction),
                  ),
                ],
              ),
            ),
          for (final code in _unknown) _unknownCard(code),
        ],
      ),
      bottomNavigationBar: SafeArea(
        child: Padding(
          padding: const EdgeInsets.fromLTRB(16, 6, 16, 12),
          child: Row(
            children: [
              // 2026-10-27: на 360 dp с шрифтом 1,3 (ky/uz) обе кнопки не помещались в строку — «Отложить» сжимается
              Flexible(
                child: OutlinedButton(
                  style: OutlinedButton.styleFrom(minimumSize: const Size(100, T.ctaHeight)),
                  onPressed: () async {
                    await _saveDraft();
                    if (context.mounted) Navigator.pop(context);
                  },
                  child: Text(l.postpone, maxLines: 1, overflow: TextOverflow.ellipsis),
                ),
              ),
              const SizedBox(width: 10),
              Expanded(
                flex: 2,
                child: FilledButton(onPressed: _busy || _lines.isEmpty ? null : _post, child: Text(allPcs ? l.postPieces(qtyText(pieces)) : '${l.postReceipt} · $totals', textAlign: TextAlign.center)),
              ),
            ],
          ),
        ),
      ),
    );
  }
}

// ======================================================================== ревизия

/// Ревизия (Т17): пересчёт по категории или всего склада; расхождения подсвечены; уходит администратору.
class AuditScreen extends ConsumerStatefulWidget {
  const AuditScreen({super.key});
  @override
  ConsumerState<AuditScreen> createState() => _AuditScreenState();
}

class _AuditScreenState extends ConsumerState<AuditScreen> {
  String? _category;
  bool _started = false;
  List<Product> _products = [];
  final Map<String, double> _counted = {};
  final Map<String, TextEditingController> _ctrls = {};
  String _filter = 'all';
  List<String> _categories = [];
  bool _busy = false;
  bool _done = false;
  final _q = TextEditingController();

  // 2026-12-11 (аудит 11.12, оптимизация): ревизия «Весь склад» больше не читает весь каталог в память (было searchProducts(limit: 1000000)) —
  // товары подгружаются страницами по [_pageSize] при прокрутке (LIMIT/OFFSET, как «Продажа» и «Склад»); всего — счётом из базы. Посчитанные
  // товары (в том числе из черновика и по скану) держатся в [_known], чтобы разница и суммы считались без чтения остальных.
  static const _pageSize = 200;
  final Map<String, Product> _known = {};
  int _total = 0;
  int _offset = 0;
  bool _more = false;
  bool _loadingMore = false;
  int _loadGen = 0;
  Timer? _queryTimer;
  final _scroll = ScrollController();

  static Expression<bool> _notService($ProductsTable p) => p.isService.equals(false);

  /// 2026-10-22 (мобилка, деньги): черновик пересчёта — на телефоне до проведения (закрыли экран, позвонили — не пропадёт).
  static const _draftKey = 'audit.draft';
  Map<String, dynamic>? _draft;
  bool _draftLoaded = false; // 2026-12-13: черновик прочитан (закрытая «Ревизия» без черновика показывает «подключается отдельно»)
  Timer? _saveTimer;

  @override
  void initState() {
    super.initState();
    final db = ref.read(databaseProvider);
    db.categories().then((c) => mounted ? setState(() => _categories = c) : null);
    db
        .getSetting(_draftKey)
        .then((raw) {
          if (raw == null || raw.isEmpty || !mounted) return;
          try {
            final m = (jsonDecode(raw) as Map).cast<String, dynamic>();
            if ((m['counted'] as Map?)?.isNotEmpty ?? false) setState(() => _draft = m);
          } catch (_) {
            // испорченный черновик — без него
          }
        })
        .whenComplete(() {
          if (mounted) setState(() => _draftLoaded = true);
        });
  }

  @override
  void dispose() {
    _saveTimer?.cancel();
    _queryTimer?.cancel();
    _scroll.dispose();
    for (final c in _ctrls.values) {
      c.dispose();
    }
    _q.dispose();
    super.dispose();
  }

  void _saveDraftSoon() {
    _saveTimer?.cancel();
    _saveTimer = Timer(const Duration(milliseconds: 600), () {
      ref.read(databaseProvider).setSetting(_draftKey, _counted.isEmpty ? '' : jsonEncode({'category': _category, 'counted': _counted}));
    });
  }

  Future<void> _start(String? category, {Map<String, double>? counted}) async {
    final db = ref.read(databaseProvider);
    _category = category;
    _total = await db.countProducts('', category: category, extra: _notService);
    // посчитанные товары из черновика — сразу в память (их может не быть в первой странице)
    if (counted != null && counted.isNotEmpty) _known.addAll(await db.productsByIds(counted.keys));
    _products = [];
    _offset = 0;
    await _loadPage();
    if (!mounted) return;
    setState(() {
      _started = true;
      if (counted != null) {
        _counted.addAll(counted);
        for (final id in counted.keys) {
          final v = counted[id];
          if (v != null && _known[id] != null) _ctrlFor(_known[id]!).text = qtyText(v);
        }
      }
    });
  }

  /// Следующая страница списка по текущему поиску и фильтру. Фильтр «Не проверены» пропускает уже посчитанные, пока не наберётся хоть сколько-то строк.
  Future<void> _loadPage() async {
    final gen = _loadGen;
    final db = ref.read(databaseProvider);
    final query = _q.text.trim();
    final fresh = <Product>[];
    var more = true;
    var guard = 0;
    while (more && fresh.length < 30 && guard++ < 50) {
      final rows = await db.searchProducts(query, category: _category, limit: _pageSize, offset: _offset, extra: _notService);
      if (gen != _loadGen || !mounted) return; // поиск или фильтр сменились, пока читали
      _offset += rows.length;
      more = rows.length == _pageSize;
      for (final p in rows) {
        _known[p.id] = p;
        if (_filter == 'unchecked' && _counted.containsKey(p.id)) continue;
        fresh.add(p);
      }
      if (_filter != 'unchecked') break; // обычная страница — одним чтением
    }
    if (!mounted) return;
    setState(() {
      _products.addAll(fresh);
      _more = more;
    });
  }

  /// Поиск или фильтр сменились — список читается заново с начала.
  Future<void> _reloadList() async {
    _loadGen++;
    _offset = 0;
    setState(() {
      _products = [];
      _more = false;
    });
    if (_filter == 'diff') return; // «Расхождения» — только посчитанные, они уже в памяти
    await _loadPage();
  }

  void _onQuery() {
    _queryTimer?.cancel();
    _queryTimer = Timer(const Duration(milliseconds: 250), _reloadList);
    setState(() {});
  }

  void _onScroll() {
    if (!_more || _loadingMore || !_scroll.hasClients) return;
    if (_scroll.position.extentAfter > 800) return;
    _loadingMore = true;
    _loadPage().whenComplete(() => _loadingMore = false);
  }

  Future<void> _scan() async {
    final codes = await Navigator.of(context)
        .push<List<String>>(MaterialPageRoute(builder: (_) => const ScanScreen(initial: ScanMode.receive, returnCodes: true)));
    if (codes == null) return;
    for (final code in codes) {
      final hit = await receiveScanHit(ref.read(databaseProvider), code); // 13.10: и UPC-A ↔ EAN-13; 2026-10-26: и упаковка
      final p = hit?.product;
      if (p == null) continue;
      _known[p.id] = p;
      if (!_products.any((x) => x.id == p.id)) _products.insert(0, p);
      _counted[p.id] = (_counted[p.id] ?? 0) + hit!.qty;
      _ctrlFor(p).text = qtyText(_counted[p.id]!);
    }
    setState(() {});
    _saveDraftSoon();
  }

  TextEditingController _ctrlFor(Product p) => _ctrls.putIfAbsent(p.id, () => TextEditingController(text: _counted[p.id] == null ? null : qtyText(_counted[p.id]!)));

  /// 2026-10-30 (ревизия в деньгах): закупка и суммы — только владельцу, администратору и тому, кому открыты «Настройки».
  bool get _money => ref.read(sessionProvider)?.canSeePurchase ?? false;

  /// Посчитанные позиции с ценами — для денежных итогов и окна завершения.
  List<AuditLine> _auditLines() => [
    for (final e in _counted.entries)
      if (_known[e.key] != null) AuditLine.of(_known[e.key]!, e.value),
  ];

  /// 2026-10-22 (мобилка, деньги, К-10): «Провести ревизию» — акт и проведение, как на ПК (остатки = пересчитанным).
  Future<void> _send() async {
    final l = context.l;
    if (_busy) return;
    final diffs = _counted.entries.where((e) => _known[e.key] != null && (e.value - _known[e.key]!.quantity).abs() > 0.0001).length;
    final ok = await showDialog<bool>(
      context: context,
      builder: (c) => AlertDialog(
        title: Text(l.auditApply),
        // 2026-10-30: владельцу/администратору в окне ещё и деньги по расхождению (недостача, излишек, чистый результат, топ-10)
        content: _money
            ? SingleChildScrollView(
                child: Column(
                  mainAxisSize: MainAxisSize.min,
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [Text(l.auditApplyAsk(_counted.length, diffs)), const SizedBox(height: 10), AuditFinishDetails(lines: _auditLines())],
                ),
              )
            : Text(l.auditApplyAsk(_counted.length, diffs)),
        actions: [
          TextButton(onPressed: () => Navigator.pop(c, false), child: Text(l.cancel)),
          FilledButton(onPressed: () => Navigator.pop(c, true), child: Text(l.auditApply)),
        ],
      ),
    );
    if (ok != true || !mounted) return;
    setState(() => _busy = true);
    try {
      final note = '${l.audit} · ${_category ?? l.allStock} · ${ref.read(sessionProvider)?.userName ?? ''}';
      final applied = await ref.read(stockRepoProvider).applyAudit(note, Map.of(_counted));
      _saveTimer?.cancel();
      await ref.read(databaseProvider).setSetting(_draftKey, '');
      _done = true;
      if (!mounted) return;
      toast(context, applied ? l.auditApplied : l.auditApplyQueued);
      Navigator.pop(context);
    } on ApiException catch (e) {
      // Акт не создан: пересчёт и черновик остаются — «Провести» ещё раз, когда будет связь.
      if (mounted) toast(context, e.status == null ? l.auditOnlineOnly : e.message, error: true);
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  /// 2026-10-30: строка карточки — «Закупка: 120 · Сумма разницы: −600 сом» (минус красным, плюс зелёным); закупки нет — «Закупки нет»
  /// и сумма по цене продажи с «*».
  Widget _moneyLine(Product p, double? counted) {
    final l = context.l;
    final pal = context.pal;
    final line = AuditLine.of(p, counted ?? p.quantity);
    final amount = counted == null || !line.hasDiff ? null : auditAmountText(line, l.som);
    return Text.rich(
      key: ValueKey('rev-money-${p.id}'),
      TextSpan(
        style: TextStyle(fontSize: 11.5, color: pal.textSoft),
        children: [
          TextSpan(text: line.hasPurchase ? l.revCostLine(money(line.purchase!)) : l.revNoCost),
          if (amount != null) ...[
            const TextSpan(text: ' · '),
            TextSpan(
              text: l.revDiffAmount(amount),
              style: TextStyle(fontWeight: FontWeight.w700, color: line.diff < 0 ? pal.danger : pal.success),
            ),
          ],
        ],
      ),
    );
  }

  @override
  Widget build(BuildContext context) {
    final l = context.l;
    final pal = context.pal;
    // 2026-12-13: «Ревизия» — отдельный модуль, как на кассе. Закрыта: новый пересчёт не начать, но незаконченный черновик можно завершить
    final revisionLocked = !_started && PaidTools.isLocked(PaidTool.whRevision);
    if (revisionLocked && _draftLoaded && _draft == null) return const ToolLockedScreen(tool: PaidTool.whRevision);
    if (!_started) {
      return Scaffold(
        appBar: ScreenTitle(l.audit, subtitle: l.chooseWhatToCount),
        body: ListView(
          padding: const EdgeInsets.all(16),
          children: [
            if (_draft case final d?)
              Padding(
                padding: const EdgeInsets.only(bottom: 8),
                child: Panel(
                  onTap: () => _start(
                    d['category'] as String?,
                    counted: {for (final e in (d['counted'] as Map).entries) e.key.toString(): (e.value as num).toDouble()},
                  ),
                  child: Text(
                    l.auditContinue((d['counted'] as Map).length),
                    style: TextStyle(fontWeight: FontWeight.w800, color: context.pal.success),
                  ),
                ),
              ),
            if (!revisionLocked)
              Panel(
                onTap: () => _start(null),
                child: Text(l.allStock, style: const TextStyle(fontWeight: FontWeight.w700)),
              ),
            const SizedBox(height: 8),
            for (final c in revisionLocked ? const <String>[] : _categories)
              Padding(
                padding: const EdgeInsets.only(bottom: 8),
                child: Panel(
                  onTap: () => _start(c),
                  child: Text(c, style: const TextStyle(fontWeight: FontWeight.w600)),
                ),
              ),
          ],
        ),
      );
    }
    final showMoney = ref.watch(sessionProvider.select((s) => s?.canSeePurchase ?? false)); // 2026-10-30
    final canApplyAudit = ref.watch(sessionProvider.select((s) => s?.isOwnerOrAdminRole ?? false)); // 2026-12-19: apply на сервере роль не проверяет
    final q = _q.text.trim().toLowerCase();
    // 2026-12-11: «Расхождения» — из посчитанных (они все в памяти); остальные списки — подгруженные страницы (поиск и фильтр «Не проверены» уже учтены в чтении)
    final shown = _filter == 'diff'
        ? (_counted.entries
              .map((e) => _known[e.key])
              .whereType<Product>()
              .where((p) => (_counted[p.id]! - p.quantity).abs() > 0.0001)
              .where((p) => q.isEmpty || p.searchKey.contains(q) || (p.barcode ?? '').contains(q))
              .toList()
            ..sort((a, b) => a.name.compareTo(b.name)))
        : (_filter == 'unchecked' ? _products.where((p) => _counted[p.id] == null).toList() : _products);
    // 2026-10-22: выход с непроведённым пересчётом — с вопросом (черновик и так сохранён).
    return LeaveGuard(ask: () => _counted.isNotEmpty && !_done, child: Scaffold(
      appBar: ScreenTitle(
        '${l.audit} · ${_category ?? l.allStock}',
        subtitle: l.checkedOf(_counted.length, _total),
        actions: [
          IconButton.filled(
            tooltip: l.a11yScanner, // 2026-10-26 (живой аудит, П7): подпись для TalkBack
            style: IconButton.styleFrom(backgroundColor: context.pal.heroBg, side: BorderSide(color: context.pal.heroBorder)), // 2026-12-11: тёмная тема — не T.navy (= фон окна)
            onPressed: _scan,
            icon: const Icon(Icons.qr_code_scanner_rounded, color: T.accent),
          ),
        ],
      ),
      body: Column(
        children: [
          Padding(
            padding: const EdgeInsets.symmetric(horizontal: 16),
            child: LinearProgressIndicator(
              value: _total <= 0 ? 0 : (_counted.length / _total).clamp(0.0, 1.0),
              minHeight: 6,
              borderRadius: BorderRadius.circular(3),
              color: T.accent,
              backgroundColor: pal.border,
            ),
          ),
          SizedBox(
            height: 56, // 2026-10-26 (живой аудит, П7): 48 dp обрезали чипы (поиск 48 + отступ 8)
            child: ListView(
              scrollDirection: Axis.horizontal,
              padding: const EdgeInsets.fromLTRB(16, 8, 16, 0),
              children: [
                SizedBox(
                  width: 170,
                  child: TextField(
                    controller: _q,
                    onChanged: (_) => _onQuery(),
                    decoration: InputDecoration(
                      isDense: true,
                      prefixIcon: const Icon(Icons.search_rounded, size: 18),
                      hintText: l.searchProduct,
                    ),
                  ),
                ),
                const SizedBox(width: 6),
                for (final (v, label) in [('all', l.all), ('unchecked', l.notChecked), ('diff', l.differences)])
                  Padding(
                    padding: const EdgeInsets.only(right: 6),
                    child: ChoiceChip(
                      label: Text(label),
                      selected: _filter == v,
                      labelStyle: TextStyle(color: _filter == v ? pal.onAction : pal.text, fontWeight: FontWeight.w600), // 2026-11-05 (М6-11)
                      onSelected: (_) {
                        setState(() => _filter = v);
                        _reloadList();
                      },
                    ),
                  ),
              ],
            ),
          ),
          Expanded(
            child: NotificationListener<ScrollNotification>(
             onNotification: (_) {
              _onScroll();
              return false;
             },
             child: ListView.builder(
              controller: _scroll,
              padding: const EdgeInsets.fromLTRB(16, 4, 16, 16),
              itemCount: shown.length,
              itemBuilder: (c, i) {
                final p = shown[i];
                final counted = _counted[p.id];
                final diff = counted == null ? null : counted - p.quantity;
                final color = diff == null ? pal.border : (diff.abs() < 0.0001 ? T.success : T.danger);
                return Container(
                  margin: const EdgeInsets.only(bottom: 8),
                  padding: const EdgeInsets.all(12),
                  decoration: BoxDecoration(
                    color: diff != null && diff.abs() >= 0.0001 ? T.dangerSoft.withValues(alpha: pal.dark ? .15 : 1) : pal.panel,
                    border: Border.all(color: color),
                    borderRadius: BorderRadius.circular(12),
                  ),
                  child: Row(
                    children: [
                      Expanded(
                        child: Column(
                          crossAxisAlignment: CrossAxisAlignment.start,
                          children: [
                            Text(p.name, style: const TextStyle(fontWeight: FontWeight.w600)),
                            Text(
                              diff == null
                                  ? l.byProgram(qtyText(p.quantity), p.unit)
                                  : diff.abs() < 0.0001
                                  ? l.matches
                                  : (diff < 0 ? l.shortBy(qtyText(-diff)) : l.extraBy(qtyText(diff))),
                              style: TextStyle(fontSize: 12, fontWeight: FontWeight.w700, color: diff == null ? pal.textSoft : color),
                            ),
                            if (showMoney) _moneyLine(p, counted),
                          ],
                        ),
                      ),
                      SizedBox(
                        width: 90,
                        child: TextField(
                          controller: _ctrlFor(p),
                          keyboardType: const TextInputType.numberWithOptions(decimal: true),
                          inputFormatters: [numberLimit(NumKind.qty)], // 2026-11-05 (М6-16)
                          textAlign: TextAlign.center,
                          decoration: const InputDecoration(hintText: '?'),
                          onChanged: (s) {
                            setState(() {
                              final v = parseNum(s);
                              if (v == null) {
                                _counted.remove(p.id);
                              } else {
                                _counted[p.id] = v;
                              }
                            });
                            _saveDraftSoon();
                          },
                        ),
                      ),
                    ],
                  ),
                );
              },
            ),
            ),
          ),
        ],
      ),
      bottomNavigationBar: SafeArea(
        child: Padding(
          padding: const EdgeInsets.fromLTRB(16, 4, 16, 12),
          child: Column(
            mainAxisSize: MainAxisSize.min,
            children: [
              // 2026-10-30: итоги в деньгах (недостача / излишек / чистый результат) — владельцу и администратору
              if (showMoney && _counted.isNotEmpty) ...[
                // на низком экране итоги прокручиваются, а не съедают весь список
                ConstrainedBox(
                  constraints: BoxConstraints(maxHeight: MediaQuery.textScalerOf(context).scale(90)),
                  child: SingleChildScrollView(child: AuditMoneyLines(totals: AuditTotals.of(_auditLines()), fontSize: 12)),
                ),
                const SizedBox(height: 4),
              ],
              // 2026-12-19 (ответ Умара 19.12): сервер inventory/sessions/<id>/apply/ роль не проверяет — «Провести ревизию» только владельцу и администратору;
              // остальные считают, подсчёт сохраняется в черновик, проводит владелец/администратор.
              if (canApplyAudit) ...[
                Text(l.auditApplyHint, style: TextStyle(fontSize: 12, color: pal.textSoft)),
                const SizedBox(height: 8),
                FilledButton(
                  onPressed: _busy || _counted.isEmpty ? null : _send,
                  child: _busy ? const SizedBox(width: 22, height: 22, child: CircularProgressIndicator(strokeWidth: 2.5)) : Text(l.auditApply),
                ),
              ] else
                Text(
                  key: const Key('auditApplyOwnerOnly'),
                  context.t5(
                    'Провести ревизию может владелец или администратор. Ваш подсчёт сохранён в черновике.',
                    'Ревизияны ээси же администратор өткөрөт. Сиздин саноо долбоорго сакталды.',
                    "Inventarizatsiyani egasi yoki administrator o'tkazadi. Sanash qoralamada saqlandi.",
                    'The stock count is posted by the owner or an administrator. Your count is saved as a draft.',
                    'Sayımı sahip veya yönetici işler. Sayımınız taslakta saklandı.',
                  ),
                  style: TextStyle(fontSize: 12.5, fontWeight: FontWeight.w700, color: pal.textSoft),
                ),
            ],
          ),
        ),
      ),
    ));
  }
}

/// Кнопка действия склада: значок и подпись в две строки.
/// 2026-11-26: окно «Похожие товары на складе» после поиска по фото: название, остаток, цена; нажатие выбирает товар.
/// Закупочной цены здесь нет — только то, что и так видно в списке склада.
class _PhotoResults extends StatefulWidget {
  final List<Product> items;

  /// 2026-12-05: окончательный список после сверки с эталонами; null — [items] уже окончательный.
  final Future<List<Product>>? refined;
  final String Function(Product p) stockText;
  const _PhotoResults(this.items, {this.refined, required this.stockText});

  @override
  State<_PhotoResults> createState() => _PhotoResultsState();
}

class _PhotoResultsState extends State<_PhotoResults> {
  late List<Product> items = widget.items;
  late bool _checking = widget.refined != null;

  @override
  void initState() {
    super.initState();
    widget.refined?.then((list) {
      if (!mounted) return;
      setState(() {
        if (list.isNotEmpty) items = list;
        _checking = false;
      });
    }, onError: (_) {
      if (mounted) setState(() => _checking = false);
    });
  }

  @override
  Widget build(BuildContext context) {
    final l = context.l;
    final pal = context.pal;
    return SafeArea(
      child: ConstrainedBox(
        constraints: BoxConstraints(maxHeight: MediaQuery.sizeOf(context).height * 0.7),
        child: Column(
          mainAxisSize: MainAxisSize.min,
          crossAxisAlignment: CrossAxisAlignment.stretch,
          children: [
            Padding(
              padding: const EdgeInsets.fromLTRB(16, 0, 16, 4),
              child: Text(l.stockPhotoTitle, style: const TextStyle(fontSize: 18, fontWeight: FontWeight.w800)),
            ),
            Padding(
              padding: const EdgeInsets.fromLTRB(16, 0, 16, 8),
              child: Text(l.stockPhotoHint, style: TextStyle(fontSize: 12.5, color: pal.textSoft)),
            ),
            if (_checking)
              Padding(
                key: const Key('photoChecking'),
                padding: const EdgeInsets.fromLTRB(16, 0, 16, 8),
                child: Row(
                  children: [
                    const SizedBox(width: 14, height: 14, child: CircularProgressIndicator(strokeWidth: 2)),
                    const SizedBox(width: 8),
                    Expanded(child: Text(l.scanChecking, style: TextStyle(color: pal.textSoft, fontSize: 12))),
                  ],
                ),
              ),
            Flexible(
              child: ListView.builder(
                shrinkWrap: true,
                itemCount: items.length,
                itemBuilder: (c, i) {
                  final p = items[i];
                  final color = p.quantity <= 0 ? T.danger : (isLowStock(p.quantity, p.minQuantity) ? T.warn : null);
                  return InkWell(
                    key: ValueKey('photoHit-${p.id}'),
                    onTap: () => Navigator.pop(context, p),
                    child: ConstrainedBox(
                      constraints: const BoxConstraints(minHeight: 56),
                      child: Padding(
                        padding: const EdgeInsets.symmetric(horizontal: 16, vertical: 8),
                        child: Row(
                          children: [
                            ProductThumb(name: p.name, url: p.imageUrl, size: 40),
                            const SizedBox(width: 10),
                            Expanded(
                              child: Text(p.name, maxLines: 2, overflow: TextOverflow.ellipsis, style: const TextStyle(fontWeight: FontWeight.w600)),
                            ),
                            const SizedBox(width: 8),
                            Column(
                              crossAxisAlignment: CrossAxisAlignment.end,
                              children: [
                                Text(widget.stockText(p), style: TextStyle(fontWeight: FontWeight.w800, color: color)),
                                Text('${money(p.price)} ${l.som}', style: TextStyle(fontSize: 12, color: pal.textSoft)),
                              ],
                            ),
                          ],
                        ),
                      ),
                    ),
                  );
                },
              ),
            ),
          ],
        ),
      ),
    );
  }
}

class _StockAction extends StatelessWidget {
  final IconData icon;
  final String text;
  final VoidCallback onTap;
  final bool accent; // 2026-12-11: «Приёмка сканером» в компактном ряду альбомного вида — жёлтая плитка
  final String? lockRoute; // 2026-12-13: платный раздел — у подписи замок, пока он закрыт
  const _StockAction({required this.icon, required this.text, required this.onTap, this.accent = false, this.lockRoute});
  @override
  Widget build(BuildContext context) => Panel(
    color: accent ? T.accent : null,
    onTap: onTap,
    padding: const EdgeInsets.symmetric(horizontal: 6, vertical: 10),
    child: Column(
      children: [
        Icon(icon, color: context.pal.action),
        const SizedBox(height: 4),
        lockRoute == null
            ? _label()
            : PaidLockLabel(route: lockRoute!, child: _label()),
      ],
    ),
  );

  Widget _label() => Text(
    text,
    maxLines: 2,
    textAlign: TextAlign.center,
    style: TextStyle(fontSize: 11.5, fontWeight: FontWeight.w700, height: 1.15, color: accent ? T.navy : null),
  );
}

/// 2026-10-29 (инфографика, спека Fable): остатки одной полосой — нет / заканчивается / хватает; касание открывает «Заканчивается».
class _StockHealthStrip extends StatelessWidget {
  final StockHealth h;
  final VoidCallback onTap;
  const _StockHealthStrip(this.h, {required this.onTap});

  @override
  Widget build(BuildContext context) {
    final l = context.l;
    final pal = context.pal;
    final t = h.total.toDouble();
    final colors = [pal.danger, T.chartColors[9], pal.success];
    final names = [l.infStockOut, l.infStockLow, l.infStockOk];
    final counts = [h.out, h.low, h.ok];
    return Semantics(
      container: true,
      button: true,
      label: '${l.infStockTitle}: ${[for (var i = 0; i < 3; i++) '${names[i]} ${counts[i]}'].join(', ')}',
      child: ExcludeSemantics(
        child: Panel(
          padding: const EdgeInsets.symmetric(horizontal: 14, vertical: 10),
          onTap: onTap,
          child: Column(
            crossAxisAlignment: CrossAxisAlignment.stretch,
            children: [
              SplitBar(fractions: [h.out / t, h.low / t, h.ok / t], colors: colors),
              const SizedBox(height: 8),
              Wrap(
                spacing: 14,
                runSpacing: 2,
                children: [
                  for (var i = 0; i < 3; i++)
                    Row(
                      mainAxisSize: MainAxisSize.min,
                      children: [
                        Container(width: 10, height: 10, decoration: BoxDecoration(color: colors[i], borderRadius: BorderRadius.circular(3))),
                        const SizedBox(width: 6),
                        Text('${names[i]} ${counts[i]}', style: TextStyle(fontSize: 12, fontWeight: FontWeight.w600, color: pal.textSoft)),
                      ],
                    ),
                ],
              ),
            ],
          ),
        ),
      ),
    );
  }
}
