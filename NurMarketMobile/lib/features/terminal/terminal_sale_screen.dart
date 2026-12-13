import 'dart:async';

import 'package:camera/camera.dart' show availableCameras;
import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';

import '../../core/util/route_top.dart';
import '../../core/db/database.dart';
import '../../core/hw/hw_scanner.dart';
import '../../core/hw/sunmi_camera.dart';
import '../../core/hw/sunmi_scan_button.dart';
import '../../core/link/phone_scanner_host.dart';
import '../../core/providers.dart';
import '../../core/theme/tokens.dart';
import '../../core/util/ui.dart';
import '../home/home_screen.dart' show openShiftFlow;
import '../payment/coupons.dart';
import '../scan/barcode_lookup.dart' show ScaleRules, parseWeightLabel;
import '../scan/code_lookup.dart';
import '../scan/scale_label_flow.dart';
import '../sale/cart.dart';
import '../sale/catalog_repository.dart' show CatalogProgress;
import '../sale/sale_screen.dart' show addProduct, allowReduceQty, clearCartAudited, removeCartLineAudited;
import 'terminal_check_panel.dart';
import 'terminal_hotkeys.dart';
import 'terminal_mode.dart';

/// 2026-12-13 (режим кассы для терминалов, пакет А; ТЗ 4.1–4.2): экран продажи «как на компьютере». Слева (≈ 60 %) поиск, вкладки категорий и
/// «Избранное», сетка плиток (ленивая, окнами по 400, фото по настройке — по умолчанию без фото); справа (420–560 dp) чек с «Оплатить».
/// Коды берутся из трёх источников в одну функцию [_submitScan]: рассылка встроенного сканера ([HwScanner.codes]), сканер-клавиатура и камера.
/// Экранная клавиатура не выезжает, пока кассир сам не коснулся поля поиска (автофокуса нет, после действий фокус из пустого поля снимается).
class TerminalSaleScreen extends ConsumerStatefulWidget {
  const TerminalSaleScreen({super.key});
  @override
  ConsumerState<TerminalSaleScreen> createState() => _TerminalSaleScreenState();
}

class _TerminalSaleScreenState extends ConsumerState<TerminalSaleScreen> {
  static const _page = 400;
  final _search = TextEditingController();
  final _focus = FocusNode();
  final _scroll = ScrollController();
  final _decoder = TerminalKeyDecoder();
  final _labels = ScaleLabelMemory();
  String? _category; // null — всё, '' — избранное
  List<Product> _products = [];
  List<String> _categories = [];
  bool _hasMore = false;
  bool _moreBusy = false;
  bool _hasCamera = false;
  bool _scanBusy = false;
  int _seq = 0;
  Timer? _debounce;
  StreamSubscription<String>? _hwSub;
  late final SunmiCamSession _sunmiCam; // 2026-12-13: камера-сканер Sunmi
  ValueNotifier<CatalogProgress>? _progress;
  bool _wasRunning = false;
  DateTime _reloadAt = DateTime.fromMillisecondsSinceEpoch(0);

  @override
  void initState() {
    super.initState();
    _reload(refreshMeta: true);
    _progress = ref.read(catalogRepoProvider).progress..addListener(_onProgress);
    _wasRunning = _progress!.value.running;
    _scroll.addListener(_onScrollMore);
    HardwareKeyboard.instance.addHandler(_onKey);
    // приёмник рассылки встроенного сканера работает, пока открыт режим кассы (снимается в dispose)
    HwScanner.start();
    _hwSub = HwScanner.codes.listen((c) {
      if (mounted && routeOnTop(context)) _submitScan(c); // 2026-12-13: скан в приёмке и других экранах не попадает в чек
    });
    unawaited(ScaleRulesLoader.ensure(ref.read(databaseProvider), ref.read(apiProvider)).catchError((_) {}));
    unawaited(_checkCamera());
    // 2026-12-13 («Скан sunmi не работает»): на терминале Sunmi камера окна SCAN читает коды сама; коды приходят в _hwSub выше
    _sunmiCam = SunmiCamSession(db: ref.read(databaseProvider));
    WidgetsBinding.instance.addPostFrameCallback((_) {
      if (mounted) unawaited(_sunmiCam.attach(context));
    });
    PhoneScannerHost.instance.scanHandler = _phoneScan; // 2026-12-13: «Телефон как сканер» — скан с телефона идёт тем же путём (пока открыт экран продажи)
  }

  @override
  void dispose() {
    _debounce?.cancel();
    if (PhoneScannerHost.instance.scanHandler == _phoneScan) PhoneScannerHost.instance.scanHandler = null;
    _hwSub?.cancel();
    _sunmiCam.dispose();
    HwScanner.stop();
    _progress?.removeListener(_onProgress);
    HardwareKeyboard.instance.removeHandler(_onKey);
    _scroll.dispose();
    _search.dispose();
    _focus.dispose();
    super.dispose();
  }

  /// У терминала камеры может не быть — кнопка скрыта.
  Future<void> _checkCamera() async {
    try {
      final has = (await availableCameras()).isNotEmpty;
      if (mounted && has) setState(() => _hasCamera = true);
    } catch (_) {
      // камер нет или плагин недоступен — кнопки нет
    }
  }

  /// Каталог догружается: сетка перечитывается не чаще раза в 3 секунды, по окончании — сразу (с категориями).
  void _onProgress() {
    final st = _progress!.value;
    final finished = _wasRunning && !st.running;
    _wasRunning = st.running;
    if (!mounted) return;
    final now = DateTime.now();
    if (finished) {
      _reloadAt = now;
      _reload(keepWindow: true, refreshMeta: true);
    } else if (st.running && now.difference(_reloadAt) > const Duration(seconds: 3)) {
      _reloadAt = now;
      _reload(keepWindow: true);
    }
  }

  int _limit = _page;

  Future<void> _reload({bool keepWindow = false, bool refreshMeta = false}) async {
    final seq = ++_seq;
    if (!keepWindow) _limit = _page;
    final db = ref.read(databaseProvider);
    final cats = refreshMeta || _categories.isEmpty ? await db.categories() : null;
    final list = await db.searchProducts(_search.text, category: _category == '' ? null : _category, favorites: _category == '', limit: _limit + 1);
    final shown = list.length > _limit ? list.sublist(0, _limit) : list;
    if (!mounted || seq != _seq) return; // пришёл более новый запрос
    setState(() {
      if (cats != null) _categories = cats;
      _hasMore = list.length > _limit;
      _products = shown;
    });
  }

  void _onScrollMore() {
    if (!_hasMore || _moreBusy || !_scroll.hasClients) return;
    if (_scroll.position.extentAfter < 900) {
      _moreBusy = true;
      _loadMore().whenComplete(() => _moreBusy = false);
    }
  }

  /// Следующая страница плиток (`LIMIT … OFFSET …`), как в обычной продаже.
  Future<void> _loadMore() async {
    final seq = _seq;
    final base = _products;
    final list = await ref.read(databaseProvider).searchProducts(_search.text, category: _category == '' ? null : _category, favorites: _category == '', limit: _page + 1, offset: base.length);
    final fresh = list.length > _page ? list.sublist(0, _page) : list;
    if (!mounted || seq != _seq || !identical(base, _products)) return;
    setState(() {
      _limit = base.length + fresh.length;
      _hasMore = list.length > _page;
      _products = [...base, ...fresh];
    });
  }

  /// Клавиатура не остаётся после действия, если кассир ничего не печатал.
  void _dropFocus() {
    if (_focus.hasFocus && _search.text.isEmpty) _focus.unfocus();
  }

  void _hideNotice() {
    if (mounted) ScaffoldMessenger.maybeOf(context)?.hideCurrentSnackBar();
  }

  bool _onKey(KeyEvent e) {
    if (e is! KeyDownEvent) return false;
    // поверх продажи экран оплаты или окно — клавиши им, а не продаже
    if (!mounted || !routeOnTop(context)) return false;
    final focused = FocusManager.instance.primaryFocus?.context;
    final inField = focused != null && focused.findAncestorStateOfType<EditableTextState>() != null;
    final out = _decoder.feed(
      key: e.logicalKey,
      character: e.character,
      ctrl: HardwareKeyboard.instance.isControlPressed,
      alt: HardwareKeyboard.instance.isAltPressed,
      inTextField: inField,
      now: DateTime.now(),
    );
    if (out == null) return false;
    final code = out.scan;
    if (code != null) {
      if (HwScanner.acceptKeyboard(code)) _submitScan(code);
      return true;
    }
    return _act(out.action!);
  }

  bool _act(TerminalAction a) {
    final cart = ref.read(cartProvider);
    final ctrl = ref.read(cartProvider.notifier);
    switch (a) {
      case TerminalAction.pay:
        if (cart.isEmpty) return false;
        terminalPay(context, ref);
        return true;
      case TerminalAction.plusOne:
        if (cart.isEmpty || ctrl.frozen) return false;
        final i = cart.lines.length - 1;
        final ln = cart.lines[i];
        if (ln.isWeight || ln.variantId != null) return false; // вес и размеры правятся в самой строке
        ctrl.setQty(i, ln.qty + 1);
        return true;
      case TerminalAction.minusOne:
        if (cart.isEmpty || ctrl.frozen) return false;
        _minusLast();
        return true;
      case TerminalAction.clearCart:
        unawaited(clearCartAudited(context, ref));
        return true;
      case TerminalAction.discount:
        terminalOrderDiscount(context, ref);
        return true;
      case TerminalAction.focusSearch:
        _focus.requestFocus();
        return true;
      case TerminalAction.escape:
        if (_focus.hasFocus) {
          _search.clear();
          _focus.unfocus();
          _reload();
          return true;
        }
        return false;
    }
  }

  Future<void> _minusLast() async {
    final cart = ref.read(cartProvider);
    final i = cart.lines.length - 1;
    if (i < 0) return;
    final ln = cart.lines[i];
    if (ln.isWeight || ln.qty <= 1) {
      if (await removeCartLineAudited(context, ref, i)) ref.read(cartProvider.notifier).remove(i);
      return;
    }
    if (!mounted || !await allowReduceQty(context, ref, i, ln.qty - 1)) return;
    ref.read(cartProvider.notifier).setQty(i, ln.qty - 1);
  }


  Future<void> _scaleLabelMiss(String code) async {
    final piece = (await ref.read(databaseProvider).weightLabelHits(code, includePiece: true)).firstOrNull;
    if (!mounted) return;
    final ({Product product, double? qty})? chosen;
    if (piece != null) {
      chosen = await confirmPieceProduct(context, piece.product) ? (product: piece.product, qty: null) : null;
    } else {
      chosen = await offerUnknownPlu(context, ref, code);
    }
    if (chosen != null && mounted) await addProduct(context, ref, chosen.product, qty: chosen.qty, code: code);
  }

  /// 2026-12-13 («Телефон как сканер»): код с телефона (PhoneLink, сервер — core/link/phone_scanner_host.dart). Тот же путь, что у сканера: после быстрой
  /// проверки каталога товар ставит [_submitScan] (окно выбора размера/веса — на терминале, телефон ждать его не обязан — как «added» кассы ПК).
  /// Телефон ничего не меняет в цене, не удаляет строки и не оплачивает: код купона и бейджа он не передаёт (не товар → «не найден»).
  /// Занято (открыто окно/оплата/идёт другой скан) — телефон повторит тем же seq; смена закрыта — «окно не готово»; повтор и дубли гасит сервер по seq.
  Future<PhoneScanResult> _phoneScan(String raw, PhoneScanTicket ticket) async {
    final q = raw.trim();
    if (!mounted || q.isEmpty) return const PhoneScanResult(PhoneScanVerdict.tillInactive);
    bool blocked() => !routeOnTop(context) || _scanBusy || ref.read(cartProvider.notifier).frozen;
    if (blocked()) return const PhoneScanResult(PhoneScanVerdict.busy);
    final shift = ref.read(shiftProvider);
    if (shift.loading && !shift.isOpen) return const PhoneScanResult(PhoneScanVerdict.busy);
    if (!shift.isOpen) return const PhoneScanResult(PhoneScanVerdict.tillInactive);
    if (looksLikeCoupon(q)) return const PhoneScanResult(PhoneScanVerdict.notFound);
    final hit = await CodeLookup.find(ref.read(databaseProvider), ref.read(apiProvider), q);
    if (ticket.cancelled || !mounted) return const PhoneScanResult(PhoneScanVerdict.notFound); // телефону уже ответили «не найден» — в чек не ставим
    final p = hit.product;
    if (p == null) {
      // весовая этикетка без товара — окно «не найден / выбрать» на терминале, телефону — «не найден»
      return const PhoneScanResult(PhoneScanVerdict.notFound);
    }
    if (blocked()) return const PhoneScanResult(PhoneScanVerdict.busy); // пока искали, кассир открыл окно
    unawaited(_submitScan(q));
    final price = p.price;
    return PhoneScanResult.added(name: p.name, price: price == price.roundToDouble() ? price.toStringAsFixed(0) : price.toStringAsFixed(2));
  }

  /// Единая точка добавления по коду (рассылка сканера, клавиатура, камера, Enter в поиске): купон, весовая этикетка, штрихкод, PLU — как в обычной продаже.
  Future<void> _submitScan(String raw) async {
    final q = raw.trim();
    if (q.isEmpty || _scanBusy) return;
    if (ref.read(cartProvider.notifier).frozen) {
      if (mounted) toast(context, context.l.payInProgressScan, error: true);
      return;
    }
    if (looksLikeCoupon(q)) {
      _search.clear();
      _hideNotice();
      await applyCouponCode(context, ref, q);
      return;
    }
    _scanBusy = true;
    _hideNotice();
    final hadFocus = _focus.hasFocus;
    final isCode = RegExp(r'^\d{6,}$').hasMatch(q.replaceAll(' ', ''));
    try {
      final l = context.l;
      final hit = await CodeLookup.find(ref.read(databaseProvider), ref.read(apiProvider), q);
      if (!mounted) return;
      var p = hit.product;
      var qty = hit.qty;
      if (p == null && !hit.unavailable && await CodeLookup.isScaleLabel(ref.read(databaseProvider), q)) {
        await _afterScan(hadFocus);
        if (!mounted) return;
        await _scaleLabelMiss(q);
        return;
      }
      if (p != null) {
        final label = parseWeightLabel(q);
        if (qty != null && label != null && ScaleRules.current.layout.isEmpty && label.candidates.length > 1) {
          final hits = await ref.read(databaseProvider).weightLabelHits(q);
          if (!mounted) return;
          if (hits.length > 1 && hits.any((h) => h.product.id == p!.id)) {
            final pick = await pickLabelReading(context, hits);
            if (pick == null || !mounted) return;
            p = pick.product;
            qty = pick.qty;
          }
        }
        _labels.syncWithCart(cartEmpty: ref.read(cartProvider).isEmpty, lines: ref.read(cartProvider).lines);
        if (!mounted) return;
        final isLabel = qty != null && label != null && AppDatabase.isWeighed(p);
        if (isLabel && _labels.contains(q) && !await confirmLabelAgain(context)) {
          await _afterScan(hadFocus);
          return;
        }
        if (!mounted) return;
        final before = ref.read(cartProvider).quantity;
        await addProduct(context, ref, p, qty: qty, code: q);
        if (isLabel && mounted && ref.read(cartProvider).quantity != before) _labels.add(q, line: ref.read(cartProvider).lines.isEmpty ? null : ref.read(cartProvider).lines.last);
        if (!mounted) return;
        if (ref.read(cartProvider).quantity != before) {
          HapticFeedback.selectionClick();
          toastAbove(context, l.addedToCheckName(p.name), bottom: 8);
        }
        await _afterScan(hadFocus);
        return;
      }
      if (isCode) {
        await _afterScan(hadFocus);
        if (!mounted) return;
        toast(context, hit.unavailable ? l.notFoundOffline(q) : l.barcodeNotFound(q), error: true);
      }
    } finally {
      _scanBusy = false;
    }
  }

  /// Поле поиска пустое; фокус возвращается только если кассир сам печатал в нём.
  Future<void> _afterScan(bool refocus) async {
    if (_search.text.isNotEmpty) {
      _search.clear();
      await _reload();
    }
    if (refocus && mounted) {
      _focus.requestFocus();
    } else {
      _dropFocus();
    }
  }

  @override
  Widget build(BuildContext context) {
    final l = context.l;
    final p = context.pal;
    final photos = ref.watch(terminalPhotosProvider);
    final shift = ref.watch(shiftProvider);
    final shiftClosed = !shift.isOpen && !shift.loading;
    // чек очищен (оплачен, отложен) — поиск прошлого покупателя не остаётся, остатки на плитках берутся заново
    ref.listen<Cart>(cartProvider, (prev, next) {
      if (prev != null && !prev.isEmpty && next.isEmpty) {
        if (_search.text.isNotEmpty) _search.clear();
        _dropFocus();
        _reload(keepWindow: true, refreshMeta: true);
      }
    });
    final textScale = MediaQuery.textScalerOf(context).scale(10) / 10;
    return LayoutBuilder(
      builder: (context, box) {
        final rightW = (box.maxWidth * 0.4).clamp(420.0, 560.0);
        final tileH = (photos ? 156.0 : 104.0) * textScale.clamp(1.0, 1.6);
        return Row(
          crossAxisAlignment: CrossAxisAlignment.stretch,
          children: [
            Expanded(
              key: const Key('terminalCatalog'),
              child: Column(
                children: [
                  Padding(
                    padding: const EdgeInsets.fromLTRB(12, 8, 12, 4),
                    child: Row(
                      children: [
                        Expanded(
                          child: TextField(
                            key: const Key('terminalSearch'),
                            controller: _search,
                            focusNode: _focus,
                            autofocus: false, // клавиатура не выезжает, пока кассир сам не коснулся поля
                            textInputAction: TextInputAction.search,
                            onSubmitted: _submitScan,
                            onChanged: (_) {
                              _hideNotice();
                              _debounce?.cancel();
                              _debounce = Timer(const Duration(milliseconds: 250), _reload);
                            },
                            decoration: InputDecoration(
                              hintText: context.t5('Товар / штрихкод', 'Товар / штрихкод', 'Nom / shtrix-kod', 'Item / barcode', 'Ürün / barkod'),
                              hintMaxLines: 1,
                              hintStyle: TextStyle(color: p.textSoft, fontWeight: FontWeight.w400, fontSize: 14),
                              prefixIcon: const Icon(Icons.search_rounded),
                              suffixIcon: ValueListenableBuilder<TextEditingValue>(
                                valueListenable: _search,
                                builder: (c, v, _) => v.text.isEmpty
                                    ? const SizedBox.shrink()
                                    : IconButton(
                                        tooltip: MaterialLocalizations.of(c).clearButtonTooltip,
                                        icon: const Icon(Icons.close_rounded),
                                        onPressed: () {
                                          _search.clear();
                                          _reload();
                                        },
                                      ),
                              ),
                            ),
                          ),
                        ),
                        if (_hasCamera) ...[
                          const SizedBox(width: 8),
                          Material(
                            color: p.heroBg,
                            shape: RoundedRectangleBorder(borderRadius: BorderRadius.circular(12), side: BorderSide(color: p.heroBorder)),
                            child: InkWell(
                              key: const Key('terminalCamera'),
                              borderRadius: BorderRadius.circular(12),
                              onTap: () => context.push('/scan?mode=sale'),
                              child: const SizedBox(width: 48, height: 48, child: Icon(Icons.qr_code_scanner_rounded, color: T.accent)),
                            ),
                          ),
                        ],
                        const SunmiScanButton(), // 2026-12-13: запасной путь «Сканировать» через экран Sunmi (только на Sunmi)
                      ],
                    ),
                  ),
                  if (shiftClosed)
                    Expanded(
                      child: Center(
                        child: Padding(
                          padding: const EdgeInsets.all(24),
                          child: Column(
                            mainAxisSize: MainAxisSize.min,
                            children: [
                              Icon(Icons.lock_clock_rounded, size: 40, color: p.warn),
                              const SizedBox(height: 8),
                              Text(l.shiftClosed, textAlign: TextAlign.center, style: TextStyle(color: p.warn, fontWeight: FontWeight.w700, fontSize: 16)),
                              const SizedBox(height: 16),
                              SizedBox(
                                width: 320,
                                height: 72,
                                child: FilledButton(
                                  key: const Key('terminalOpenShift'),
                                  style: FilledButton.styleFrom(minimumSize: const Size(320, 72)),
                                  onPressed: () => openShiftFlow(context, ref),
                                  child: FittedBox(fit: BoxFit.scaleDown, child: Text(l.openShift, style: const TextStyle(fontSize: 20, fontWeight: FontWeight.w800))),
                                ),
                              ),
                            ],
                          ),
                        ),
                      ),
                    )
                  else ...[
                    SizedBox(
                      height: 52,
                      child: ListView(
                        key: const Key('terminalTabs'),
                        scrollDirection: Axis.horizontal,
                        padding: const EdgeInsets.fromLTRB(12, 2, 12, 2),
                        children: [
                          for (final (value, label) in [(null, l.all), ('', l.favorites), ..._categories.map((c) => (c, c))])
                            Padding(
                              padding: const EdgeInsets.only(right: 6),
                              child: ChoiceChip(
                                label: Text(label),
                                // единственный жёлтый на экране — «Оплатить»: выбранная вкладка тёмная (цвет действия темы)
                                selectedColor: p.action,
                                showCheckmark: false,
                                selected: _category == value,
                                labelStyle: TextStyle(color: _category == value ? p.onAction : p.text, fontWeight: FontWeight.w600, fontSize: 13),
                                onSelected: (_) {
                                  setState(() => _category = value);
                                  _dropFocus();
                                  _reload();
                                },
                              ),
                            ),
                        ],
                      ),
                    ),
                    Expanded(
                      child: _products.isEmpty
                          ? Center(
                              child: Padding(
                                padding: const EdgeInsets.all(24),
                                child: Text(
                                  _search.text.isEmpty && (_progress?.value.running ?? false) ? l.catalogLoadingNoTotal(_progress!.value.loaded) : l.nothingFound,
                                  key: const Key('terminalEmpty'),
                                  textAlign: TextAlign.center,
                                  style: TextStyle(color: p.textSoft),
                                ),
                              ),
                            )
                          : GridView.builder(
                              key: const Key('terminalGrid'),
                              controller: _scroll,
                              padding: const EdgeInsets.fromLTRB(12, 6, 12, 8),
                              gridDelegate: SliverGridDelegateWithMaxCrossAxisExtent(maxCrossAxisExtent: 220, mainAxisSpacing: 8, crossAxisSpacing: 8, mainAxisExtent: tileH),
                              itemCount: _products.length,
                              itemBuilder: (c, i) => TerminalTile(
                                _products[i],
                                photo: photos,
                                onTap: () {
                                  _hideNotice();
                                  _dropFocus();
                                  addProduct(context, ref, _products[i]);
                                },
                              ),
                            ),
                    ),
                  ],
                ],
              ),
            ),
            VerticalDivider(width: 1, color: p.border),
            SizedBox(key: const Key('terminalCheckColumn'), width: rightW, child: const TerminalCheckPanel()),
          ],
        );
      },
    );
  }
}

/// Плитка товара: название (2 строки), цена крупно, остаток мелко; «×N», если товар уже в чеке. Без анимаций; фото — по настройке.
class TerminalTile extends ConsumerWidget {
  final Product product;
  final bool photo;
  final VoidCallback onTap;
  const TerminalTile(this.product, {super.key, required this.photo, required this.onTap});

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final p = context.pal;
    final l = context.l;
    final inCart = ref.watch(cartProvider.select((c) {
      var s = 0.0;
      for (final ln in c.lines) {
        if (!ln.custom && ln.productId == product.id) s += ln.qty;
      }
      return s;
    }));
    final stock = product.isService ? null : (product.quantity <= 0 ? l.stockNone : '${qtyText(product.quantity)} ${product.unit}');
    return Semantics(
      button: true,
      label: '${product.name}, ${money(product.price)} ${l.som}',
      excludeSemantics: true,
      child: Material(
        color: p.panel,
        shape: RoundedRectangleBorder(borderRadius: BorderRadius.circular(T.radiusCard), side: BorderSide(color: inCart > 0 ? p.action : p.border, width: inCart > 0 ? 2 : 1)),
        clipBehavior: Clip.antiAlias,
        child: InkWell(
          onTap: onTap,
          child: Padding(
            padding: const EdgeInsets.all(8),
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.stretch,
              children: [
                if (photo) Expanded(child: ProductThumb(name: product.name, url: product.imageUrl, fontSize: 18)),
                if (photo) const SizedBox(height: 4),
                Flexible(
                  child: Row(
                    crossAxisAlignment: CrossAxisAlignment.start,
                    children: [
                      Expanded(
                        child: Text(product.name, maxLines: 2, overflow: TextOverflow.ellipsis, style: const TextStyle(fontSize: 14, fontWeight: FontWeight.w600, height: 1.15)),
                      ),
                      if (inCart > 0)
                        Container(
                          margin: const EdgeInsets.only(left: 4),
                          padding: const EdgeInsets.symmetric(horizontal: 6, vertical: 1),
                          decoration: BoxDecoration(color: p.action, borderRadius: BorderRadius.circular(10)),
                          child: Text('×${qtyText(inCart)}', style: TextStyle(color: p.onAction, fontWeight: FontWeight.w800, fontSize: 11.5)),
                        ),
                    ],
                  ),
                ),
                const SizedBox(height: 2),
                FittedBox(
                  fit: BoxFit.scaleDown,
                  alignment: Alignment.centerLeft,
                  child: Text('${money(product.price)} ${l.som}', style: TextStyle(fontSize: 17, fontWeight: FontWeight.w800, color: p.price)),
                ),
                if (stock != null)
                  Text(stock, maxLines: 1, overflow: TextOverflow.ellipsis, style: TextStyle(fontSize: 12, color: p.textSoft.withValues(alpha: product.quantity <= 0 ? .7 : 1))),
              ],
            ),
          ),
        ),
      ),
    );
  }
}
