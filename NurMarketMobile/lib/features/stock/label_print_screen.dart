import 'dart:async';
import 'dart:ui' as ui;

import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../core/db/database.dart';
import '../../core/modules/func_modules.dart';
import '../../core/print/kassa_settings.dart';
import '../../core/print/label_barcode.dart';
import '../../core/print/label_designs.dart';
import '../../core/print/label_print.dart';
import '../../core/print/label_template.dart';
import 'label_editor_screen.dart';
import '../../core/print/label_render.dart';
import '../../core/print/printer_service.dart';
import '../../core/api/server_capabilities.dart';
import '../../core/providers.dart';
import '../../core/util/ui.dart';
import '../profile/printer_settings.dart' show PrinterSettingsScreen, printerProblemText;
import 'stock_scan_page.dart';

/// 2026-12-13 (просьба владельца: «печать штрихкодов в мобилку»): «Печать штрихкодов» — из карточки товара и списком: поиск, скан, выбор нескольких товаров,
/// число копий каждого; что печатать (название, цена, штрихкод, артикул); размер этикетки; принтер — чековый (в том числе встроенный Sunmi) или принтер этикеток
/// (TSPL по сети, Bluetooth, USB). Печать можно остановить; сбой посреди печати не повторяет уже вышедшие этикетки — остаток остаётся в списке.
class LabelPrintScreen extends ConsumerStatefulWidget {
  final List<LabelItem> initial;
  const LabelPrintScreen({super.key, this.initial = const []});

  /// Открыть экран с уже выбранным товаром (кнопка в карточке товара).
  static Future<void> open(BuildContext context, {List<LabelItem> initial = const []}) =>
      Navigator.of(context).push(MaterialPageRoute<void>(builder: (_) => LabelPrintScreen(initial: initial)));

  @override
  ConsumerState<LabelPrintScreen> createState() => _LabelPrintScreenState();
}

class _LabelPrintScreenState extends ConsumerState<LabelPrintScreen> {
  LabelPrintConfig _cfg = const LabelPrintConfig();
  List<LabelDesign> _designs = [];
  String _designName = ''; // 2026-12-13: шаблон из редактора; пусто — прежний вид этикетки
  PrinterConfig _receiptPrinter = const PrinterConfig();
  late List<LabelItem> _items = [...widget.initial];
  LabelGate? _gate;
  bool _loaded = false;
  bool _printing = false;
  int _sent = 0;
  int _total = 0;
  LabelCancel? _cancel;
  String? _note;
  Timer? _debounce;
  List<Product> _found = [];
  List<PrinterDevice>? _devices;
  bool _searchingPrinter = false;
  bool _customSize = false;
  // 2026-12-16 (как в вебе «Сколько на товар»): по одной / по остатку / вручную (+ и − у товара)
  LabelQtyMode _qty = LabelQtyMode.manual;
  final Map<String, LabelDesign> _presetCache = {};
  final _sx = TextEditingController();
  final _sy = TextEditingController();
  final _query = TextEditingController();
  final _ip = TextEditingController();
  final _port = TextEditingController(text: '9100');
  final _w = TextEditingController();
  final _h = TextEditingController();

  LabelPrintService get _service => ref.read(labelPrintServiceProvider);
  PrinterService get _printers => ref.read(printerProvider);

  @override
  void initState() {
    super.initState();
    unawaited(_init());
  }

  Future<void> _init() async {
    final cfg = await _service.loadConfig();
    final rp = await _printers.load();
    final store = LabelDesignsStore(ref.read(databaseProvider));
    final designs = await store.load();
    final sel = await store.selectedName();
    final session = ref.read(sessionProvider);
    var gate = labelPrintGate(session: session, plan: ServerCapabilities.plan, modules: FuncModules.snapshot);
    if (gate == LabelGate.needsModule) {
      // ключи покупки лежат в общих настройках кассы ПК — без них «Старт» с ключом остался бы закрытым
      final keys = KassaSettings.labelKeysUnlocked(await KassaSettings.fetch(ref.read(apiProvider)));
      gate = labelPrintGate(session: session, plan: ServerCapabilities.plan, modules: FuncModules.snapshot, keysUnlocked: keys);
    }
    if (!mounted) return;
    setState(() {
      // принтер этикеток выбран, а чековый нет — печатаем на этикеточном
      _cfg = cfg.target == LabelTarget.receipt && !rp.ready && cfg.tsplReady ? cfg.copyWith(target: LabelTarget.tspl) : cfg;
      _receiptPrinter = rp;
      _designs = designs;
      _designName = designs.any((d) => d.name == sel) || _presetOf(sel) != null ? sel : '';
      _gate = gate;
      // нет принтера этикеток, а чековый выбран — печатаем на нём; нет ни одного — оставляем «чековый» (подскажет, куда идти)
      if (_cfg.target == LabelTarget.tspl) {
        _ip.text = _cfg.kind == PrinterKind.network ? _cfg.address : '';
        _port.text = '${_cfg.port}';
      }
      _sx.text = '${cfg.shiftX}';
      _sy.text = '${cfg.shiftY}';
      _w.text = _fmt(cfg.spec.widthMm);
      _h.text = _fmt(cfg.spec.heightMm);
      _customSize = !LabelSpec.presets.any((p) => p.widthMm == cfg.spec.widthMm && p.heightMm == cfg.spec.heightMm);
      _loaded = true;
    });
  }

  @override
  void dispose() {
    _debounce?.cancel();
    _query.dispose();
    _ip.dispose();
    _port.dispose();
    _w.dispose();
    _h.dispose();
    _sx.dispose();
    _sy.dispose();
    super.dispose();
  }

  static String _fmt(double v) => v == v.roundToDouble() ? '${v.toInt()}' : '$v';

  void _setCfg(LabelPrintConfig c) {
    setState(() => _cfg = c);
    unawaited(_service.saveConfig(c));
  }

  // ── товары ──

  LabelItem _itemOf(Product p) => LabelItem(name: p.name, code: pickLabelCode(p.barcode, p.altBarcodes), price: p.price, article: (p.sku ?? '').trim(), currency: context.l.som, unit: p.unit, plu: int.tryParse((p.plu ?? '').trim()) ?? 0, store: (ref.read(sessionProvider)?.companyName ?? '').trim(), stock: p.quantity, weight: p.isWeight);

  void _onQuery(String q) {
    _debounce?.cancel();
    if (q.trim().isEmpty) {
      setState(() => _found = []);
      return;
    }
    _debounce = Timer(const Duration(milliseconds: 250), () async {
      final rows = await ref.read(databaseProvider).searchProducts(q.trim(), limit: 20);
      if (mounted && _query.text.trim() == q.trim()) setState(() => _found = rows.where((p) => !p.isService).toList());
    });
  }

  bool _has(Product p) => _items.any((i) => i.name == p.name && i.code == _itemOf(p).code);

  void _add(Product p) {
    if (_has(p)) return;
    setState(() => _items = [..._items, _withMode(_itemOf(p))]);
  }

  /// 2026-12-16 (как «Выбрать все в списке» в вебе): все найденные товары разом.
  void _addAll() {
    final add = [for (final p in _found) if (!_has(p)) _withMode(_itemOf(p))];
    if (add.isEmpty) return;
    setState(() => _items = [..._items, ...add]);
  }

  LabelItem _withMode(LabelItem it) => switch (_qty) {
    LabelQtyMode.one => it.withCopies(1),
    LabelQtyMode.stock => it.withCopies(it.stockCopies),
    LabelQtyMode.manual => it,
  };

  void _setQty(LabelQtyMode m) => setState(() {
    _qty = m;
    if (m != LabelQtyMode.manual) _items = [for (final it in _items) _withMode(it)];
  });

  Future<void> _scan() async {
    final code = await StockScanPage.open(context);
    if (code == null || !mounted) return;
    final rows = await ref.read(databaseProvider).searchProducts(code, limit: 5);
    if (!mounted) return;
    final exact = rows.where((p) => p.barcode == code || p.altBarcodes.split('\n').any((a) => a.split('|').first.trim() == code)).toList();
    final hit = exact.isNotEmpty ? exact.first : (rows.length == 1 ? rows.first : null);
    if (hit == null) {
      toast(context, context.t5('Товар с кодом $code не найден', '$code кодлуу товар табылган жок', '$code kodli tovar topilmadi', 'No product with code $code', '$code kodlu ürün bulunamadı'), error: true);
      return;
    }
    _add(hit);
    toast(context, hit.name);
  }

  void _copies(int i, int d) => setState(() {
    _qty = LabelQtyMode.manual; // 2026-12-16: + и − — это «Вручную»
    _items = [for (var k = 0; k < _items.length; k++) k == i ? _items[k].withCopies(_items[k].copies + d) : _items[k]];
  });

  // ── принтер этикеток ──

  Future<void> _findPrinters() async {
    final l = context.l;
    setState(() {
      _searchingPrinter = true;
      _devices = null;
      _note = null;
    });
    try {
      final list = switch (_cfg.kind) {
        PrinterKind.bluetooth => await (() async {
          await _printers.ensureBluetooth();
          return _printers.btDevices();
        })(),
        PrinterKind.usb => await _printers.usbDevices(),
        PrinterKind.network => await _printers.scanNetwork(port: int.tryParse(_port.text.trim()) ?? 9100),
        PrinterKind.none => <PrinterDevice>[],
      };
      if (!mounted) return;
      setState(() {
        _devices = list;
        if (list.isEmpty) _note = l.prnNothingFound;
      });
    } on PrinterException catch (e) {
      if (mounted) setState(() => _note = printerProblemText(l, e));
    } finally {
      if (mounted) setState(() => _searchingPrinter = false);
    }
  }

  LabelPrintConfig _withNetwork() => _cfg.kind == PrinterKind.network ? _cfg.copyWith(address: _ip.text.trim(), port: int.tryParse(_port.text.trim()) ?? 9100) : _cfg;

  void _applySize() {
    final w = double.tryParse(_w.text.trim().replaceAll(',', '.'));
    final h = double.tryParse(_h.text.trim().replaceAll(',', '.'));
    if (w == null || h == null || w < 20 || w > 110 || h < 15 || h > 200) return;
    _setCfg(_cfg.copyWith(spec: LabelSpec(w, h, gapMm: _cfg.spec.gapMm)));
  }

  void _applyShift() {
    final x = int.tryParse(_sx.text.trim());
    final y = int.tryParse(_sy.text.trim());
    if (x == null || y == null || x < 0 || y < 0 || x > labelMaxShift || y > labelMaxShift) return;
    _setCfg(_cfg.copyWith(shiftX: x, shiftY: y));
  }

  // ── печать ──

  LabelDesign? get _design {
    for (final d in _designs) {
      if (d.name == _designName) return d;
    }
    return _presetOf(_designName);
  }

  /// 2026-12-16: готовый шаблон выбирается сразу для печати, как в вебе (выбор хранится как «preset:id»); шаблон строится один раз — предпросмотр не мигает.
  LabelDesign? _presetOf(String sel) {
    if (!sel.startsWith(labelPresetPrefix)) return null;
    final id = sel.substring(labelPresetPrefix.length);
    for (final p in labelPresets) {
      if (p.id == id) return _presetCache[id] ??= LabelDesign(p.names.first, p.build());
    }
    return null;
  }

  Future<void> _pickDesign(String name) async {
    setState(() => _designName = name);
    await LabelDesignsStore(ref.read(databaseProvider)).select(name);
  }

  Future<void> _openEditor() async {
    await LabelEditorListScreen.open(context);
    if (!mounted) return;
    final store = LabelDesignsStore(ref.read(databaseProvider));
    final l = await store.load();
    final s = await store.selectedName();
    if (mounted) {
      setState(() {
        _designs = l;
        _designName = l.any((d) => d.name == s) || _presetOf(s) != null ? s : '';
      });
    }
  }

  int get _totalLabels => _items.where((i) => !_cfg.content.barcode || i.hasCode).fold(0, (a, b) => a + b.copies);

  Future<void> _print() async {
    final l = context.l;
    final cfg = _withNetwork();
    if (cfg != _cfg) _setCfg(cfg);
    if (_items.isEmpty) return;
    if (!_cfg.content.any) {
      toast(context, context.t5('Выберите, что печатать', 'Эмнени басууну тандаңыз', 'Nimani chop etishni tanlang', 'Choose what to print', 'Neyin basılacağını seçin'), error: true);
      return;
    }
    final printable = _items.where((i) => !cfg.content.barcode || i.hasCode).toList();
    if (printable.isEmpty) {
      toast(context, _noCodeText(), error: true);
      return;
    }
    final ready = cfg.target == LabelTarget.tspl ? cfg.tsplReady : _receiptPrinter.ready;
    if (!ready) {
      toast(context, cfg.target == LabelTarget.tspl ? context.t5('Выберите принтер этикеток', 'Этикетка принтерин тандаңыз', 'Yorliq printerini tanlang', 'Choose the label printer', 'Etiket yazıcısını seçin') : l.prnErrNotConfigured, error: true);
      return;
    }
    final total = printable.fold<int>(0, (a, b) => a + b.copies);
    if (total >= labelWarnTotal) {
      final ok = await confirmAsk(
        context,
        title: context.t5('Напечатать $total этикеток?', '$total этикетка басылсынбы?', '$total ta yorliq chop etilsinmi?', 'Print $total labels?', '$total etiket basılsın mı?'),
        message: context.t5(
          'Это много: уйдёт много ленты. Печать можно остановить кнопкой «Отмена».',
          'Бул көп: лента көп кетет. Басууну «Жокко чыгаруу» баскычы менен токтотсо болот.',
          'Bu ko‘p: lenta ko‘p ketadi. Chop etishni «Bekor qilish» tugmasi bilan to‘xtatish mumkin.',
          'That is a lot of tape. You can stop with the "Cancel" button.',
          'Bu çok bant harcar. «İptal» düğmesiyle durdurabilirsiniz.',
        ),
        ok: context.t5('Печатать', 'Басуу', 'Chop etish', 'Print', 'Yazdır'),
        danger: false,
      );
      if (!ok || !mounted) return;
    }
    setState(() {
      _printing = true;
      _sent = 0;
      _total = total;
      _note = null;
      _cancel = LabelCancel();
    });
    LabelPrintReport? rep;
    try {
      final needBt = cfg.target == LabelTarget.tspl ? cfg.kind == PrinterKind.bluetooth : (_receiptPrinter.kind == PrinterKind.bluetooth && !_receiptPrinter.sunmi);
      if (needBt) await _service.ensureBluetooth();
      rep = await _service.print(
        _items,
        cfg: cfg,
        receiptPrinter: _receiptPrinter,
        design: _design,
        cancel: _cancel,
        onProgress: (s, t) {
          if (mounted) setState(() => _sent = s);
        },
      );
    } on PrinterException catch (e) {
      if (mounted) setState(() => _note = printerProblemText(l, e));
    } finally {
      if (mounted) setState(() => _printing = false);
    }
    if (rep == null || !mounted) return;
    final r = rep;
    setState(() {
      if (r.ok) {
        _note = context.t5('Напечатано этикеток: ${r.sent}', 'Басылган этикеткалар: ${r.sent}', 'Chop etilgan yorliqlar: ${r.sent}', 'Labels printed: ${r.sent}', 'Basılan etiket: ${r.sent}');
        if (r.noCode.isNotEmpty) _note = '$_note\n${_noCodeText(r.noCode.length)}';
      } else {
        // уже вышедшее из списка убираем: повтор печатает только остаток
        _items = [...r.remaining, ...r.noCode];
        final head = r.cancelled
            ? context.t5('Остановлено. Напечатано ${r.sent} из ${r.total}.', 'Токтотулду. Басылган ${r.sent}/${r.total}.', 'To‘xtatildi. Chop etildi ${r.sent}/${r.total}.', 'Stopped. Printed ${r.sent} of ${r.total}.', 'Durduruldu. Basılan ${r.sent}/${r.total}.')
            : context.t5('Печать прервана. Напечатано ${r.sent} из ${r.total}.', 'Басуу үзүлдү. Басылган ${r.sent}/${r.total}.', 'Chop etish uzildi. Chop etildi ${r.sent}/${r.total}.', 'Printing stopped. Printed ${r.sent} of ${r.total}.', 'Baskı kesildi. Basılan ${r.sent}/${r.total}.');
        final why = r.error == null ? '' : '\n${printerProblemText(l, r.error!)}';
        final tail = r.uncertain
            ? '\n${context.t5('Принтер перестал отвечать: последние этикетки могли выйти. Проверьте ленту — в списке остались ещё не напечатанные.', 'Принтер жооп бербей калды: акыркы этикеткалар чыгып кетиши мүмкүн. Лентаны текшериңиз — тизмеде басылбаганы калды.', 'Printer javob bermay qoldi: oxirgi yorliqlar chiqqan bo‘lishi mumkin. Lentani tekshiring — ro‘yxatda chop etilmaganlari qoldi.', 'The printer stopped responding: the last labels may have come out. Check the tape — the unprinted ones stay in the list.', 'Yazıcı yanıt vermedi: son etiketler çıkmış olabilir. Bandı kontrol edin — basılmayanlar listede kaldı.')}'
            : '';
        _note = '$head$why$tail';
      }
    });
  }

  String _noCodeText([int? n]) => context.t5(
    n == null ? 'У выбранных товаров нет штрихкода. Задайте его в карточке товара (там есть «Сгенерировать»).' : 'Без штрихкода не напечатано: $n. Задайте код в карточке товара.',
    n == null ? 'Тандалган товарларда штрих-код жок. Аны товардын карточкасында коюңуз («Түзүү» баскычы бар).' : 'Штрих-коду жокторо басылган жок: $n. Кодду товардын карточкасында коюңуз.',
    n == null ? 'Tanlangan tovarlarda shtrix-kod yo‘q. Uni tovar kartochkasida kiriting («Yaratish» tugmasi bor).' : 'Shtrix-kodsiz chop etilmadi: $n. Kodni tovar kartochkasida kiriting.',
    n == null ? 'The selected products have no barcode. Set one in the product card (there is a "Generate" button).' : 'Not printed without a barcode: $n. Set a code in the product card.',
    n == null ? 'Seçilen ürünlerin barkodu yok. Ürün kartında girin («Oluştur» düğmesi var).' : 'Barkodsuz basılmadı: $n. Kodu ürün kartında girin.',
  );

  @override
  Widget build(BuildContext context) {
    final title = context.t5('Печать штрихкодов', 'Штрих-код басуу', 'Shtrix-kod chop etish', 'Print barcodes', 'Barkod yazdır');
    if (!_loaded) return Scaffold(appBar: ScreenTitle(title), body: const Center(child: CircularProgressIndicator()));
    if (_gate == LabelGate.noRole) {
      return Scaffold(
        appBar: ScreenTitle(title),
        body: Padding(
          padding: const EdgeInsets.all(16),
          child: Text(context.t5('Печать штрихкодов открыта тем, у кого есть доступ к товарам.', 'Штрих-код басуу товарларга жеткиси барларга ачык.', 'Shtrix-kod chop etish tovarlarga ruxsati borlarga ochiq.', 'Barcode printing is for staff with access to products.', 'Barkod yazdırma ürünlere erişimi olanlar içindir.')),
        ),
      );
    }
    if (_gate == LabelGate.needsModule) {
      return Scaffold(
        appBar: ScreenTitle(title),
        body: Padding(
          padding: const EdgeInsets.all(16),
          child: Panel(
            child: Text(
              context.t5(
                'Печать этикеток на тарифе «Старт» входит в модуль «Этикетки и весы». Подключите его в Маркетплейсе (цену показывает сервер) — владелец или администратор.',
                '«Старт» тарифинде этикетка басуу «Этикеткалар жана тараза» модулуна кирет. Аны Маркетплейстен кошуңуз (баасын сервер көрсөтөт) — ээси же администратор.',
                '«Start» tarifida yorliq chop etish «Yorliqlar va tarozi» modulida. Uni Marketpleysda ulang (narxni server ko‘rsatadi) — egasi yoki administrator.',
                'On the "Start" plan label printing is part of the "Labels and scales" module. Connect it in the Marketplace (the server shows the price) — owner or administrator.',
                '«Başlangıç» tarifesinde etiket yazdırma «Etiket ve tartı» modülündedir. Marketplace\'ten bağlayın (fiyatı sunucu gösterir) — sahip veya yönetici.',
              ),
              style: const TextStyle(fontWeight: FontWeight.w600),
            ),
          ),
        ),
      );
    }
    final wide = MediaQuery.sizeOf(context).width >= 900;
    final left = _itemsPanel();
    final right = _settingsPanel();
    return Scaffold(
      appBar: ScreenTitle(title),
      body: wide
          ? Row(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Expanded(flex: 5, child: ListView(padding: const EdgeInsets.fromLTRB(16, 4, 8, 24), children: left)),
                Expanded(flex: 4, child: ListView(padding: const EdgeInsets.fromLTRB(8, 4, 16, 24), children: right)),
              ],
            )
          : ListView(padding: const EdgeInsets.fromLTRB(16, 4, 16, 24), children: [...left, const SizedBox(height: 8), ...right]),
      bottomNavigationBar: SafeArea(
        child: Padding(
          padding: const EdgeInsets.fromLTRB(16, 8, 16, 12),
          child: _printing
              ? Row(
                  children: [
                    Expanded(child: Text('$_sent / $_total', key: const Key('lpProgress'), style: const TextStyle(fontWeight: FontWeight.w800, fontSize: 16))),
                    OutlinedButton(key: const Key('lpCancel'), style: OutlinedButton.styleFrom(minimumSize: const Size(120, 52)), onPressed: () => _cancel?.cancel(), child: Text(context.l.cancel)),
                  ],
                )
              : FilledButton.icon(
                  key: const Key('lpPrint'),
                  style: FilledButton.styleFrom(minimumSize: const Size.fromHeight(54)),
                  onPressed: _items.isEmpty ? null : _print,
                  icon: const Icon(Icons.print_rounded),
                  label: FittedBox(
                    fit: BoxFit.scaleDown,
                    child: Text(context.t5('Напечатать ($_totalLabels)', 'Басуу ($_totalLabels)', 'Chop etish ($_totalLabels)', 'Print ($_totalLabels)', 'Yazdır ($_totalLabels)'), maxLines: 1),
                  ),
                ),
        ),
      ),
    );
  }

  List<Widget> _itemsPanel() {
    final pal = context.pal;
    String t(String ru, String ky, String uz, String en, String tr) => context.t5(ru, ky, uz, en, tr);
    return [
      Row(
        children: [
          Expanded(
            child: TextField(
              key: const Key('lpSearch'),
              controller: _query,
              decoration: InputDecoration(
                hintText: t('Название, код, артикул', 'Аталышы, код, артикул', 'Nomi, kod, artikul', 'Name, code, article', 'Ad, kod, ürün kodu'),
                prefixIcon: const Icon(Icons.search_rounded),
                isDense: true,
              ),
              onChanged: _onQuery,
            ),
          ),
          const SizedBox(width: 8),
          IconButton.outlined(key: const Key('lpScan'), tooltip: t('Сканировать', 'Сканерлөө', 'Skanerlash', 'Scan', 'Tara'), onPressed: _scan, icon: const Icon(Icons.qr_code_scanner_rounded)),
        ],
      ),
      for (final p in _found)
        ListTile(
          key: Key('lpFound_${p.id}'),
          contentPadding: EdgeInsets.zero,
          dense: true,
          title: Text(p.name, maxLines: 2, overflow: TextOverflow.ellipsis),
          subtitle: Text(pickLabelCode(p.barcode, p.altBarcodes).isEmpty ? t('нет штрихкода', 'штрих-коду жок', 'shtrix-kod yo‘q', 'no barcode', 'barkod yok') : pickLabelCode(p.barcode, p.altBarcodes), style: TextStyle(color: pal.textSoft)),
          trailing: _has(p) ? const Icon(Icons.check_circle_rounded, color: Colors.green) : const Icon(Icons.add_circle_outline_rounded),
          onTap: () => _add(p),
        ),
      if (_found.length > 1)
        Align(
          alignment: Alignment.centerLeft,
          child: TextButton.icon(
            key: const Key('lpAddAll'),
            onPressed: _addAll,
            icon: const Icon(Icons.playlist_add_rounded),
            label: Text(t('Добавить все найденные (${_found.length})', 'Табылгандардын баарын кошуу (${_found.length})', 'Topilganlarning hammasini qo‘shish (${_found.length})', 'Add all found (${_found.length})', 'Bulunanların hepsini ekle (${_found.length})')),
          ),
        ),
      FieldLabel(t('К печати', 'Басууга', 'Chop etishga', 'To print', 'Yazdırılacak') + (_items.isEmpty ? '' : ' (${_items.length})')),
      Wrap(
        spacing: 6,
        runSpacing: 6,
        children: [
          for (final (m, label) in [
            (LabelQtyMode.one, t('По одной', 'Бирден', 'Bittadan', 'One each', 'Birer')),
            (LabelQtyMode.stock, t('По остатку', 'Калдык боюнча', 'Qoldiq bo‘yicha', 'By stock', 'Stoka göre')),
            (LabelQtyMode.manual, t('Вручную', 'Кол менен', 'Qo‘lda', 'Manually', 'Elle')),
          ])
            ChoiceChip(key: Key('lpQty${m.name}'), label: Text(label), selected: _qty == m, onSelected: (_) => _setQty(m)),
        ],
      ),
      const SizedBox(height: 6),
      if (_items.isEmpty)
        Panel(child: Text(t('Найдите товар или отсканируйте штрихкод — он появится здесь.', 'Товарды издеңиз же штрих-кодду сканерлеңиз — ал бул жерде чыгат.', 'Tovarni qidiring yoki shtrix-kodni skanerlang — u shu yerda chiqadi.', 'Find a product or scan a barcode — it will appear here.', 'Ürün arayın veya barkod okutun — burada görünür.'), style: TextStyle(color: pal.textSoft))),
      for (var i = 0; i < _items.length; i++) _itemRow(i),
      if (_note != null)
        Padding(
          padding: const EdgeInsets.only(top: 10),
          child: Panel(child: Text(_note!, key: const Key('lpNote'), style: const TextStyle(fontWeight: FontWeight.w600))),
        ),
    ];
  }

  Widget _itemRow(int i) {
    final it = _items[i];
    final pal = context.pal;
    final noCode = _cfg.content.barcode && !it.hasCode;
    return Padding(
      padding: const EdgeInsets.only(bottom: 8),
      child: Panel(
        key: Key('lpItem$i'),
        padding: const EdgeInsets.fromLTRB(12, 8, 6, 8),
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            Row(
              children: [
                Expanded(child: Text(it.name, maxLines: 2, overflow: TextOverflow.ellipsis, style: const TextStyle(fontWeight: FontWeight.w700))),
                IconButton(
                  key: Key('lpRemove$i'),
                  tooltip: context.l.cancel,
                  visualDensity: VisualDensity.compact,
                  icon: const Icon(Icons.close_rounded),
                  onPressed: () => setState(() => _items = [..._items]..removeAt(i)),
                ),
              ],
            ),
            Row(
              children: [
                Expanded(
                  child: Text(
                    noCode ? context.t5('нет штрихкода — не напечатается', 'штрих-коду жок — басылбайт', 'shtrix-kod yo‘q — chop etilmaydi', 'no barcode — will not print', 'barkod yok — basılmaz') : it.code,
                    maxLines: 2,
                    overflow: TextOverflow.ellipsis,
                    style: TextStyle(color: noCode ? pal.danger : pal.textSoft, fontSize: 12, fontWeight: noCode ? FontWeight.w700 : FontWeight.w500),
                  ),
                ),
                IconButton(key: Key('lpMinus$i'), visualDensity: VisualDensity.compact, icon: const Icon(Icons.remove_circle_outline_rounded), onPressed: it.copies > 1 ? () => _copies(i, -1) : null),
                SizedBox(width: 30, child: Text('${it.copies}', key: Key('lpCopies$i'), textAlign: TextAlign.center, style: const TextStyle(fontWeight: FontWeight.w800, fontSize: 16))),
                IconButton(key: Key('lpPlus$i'), visualDensity: VisualDensity.compact, icon: const Icon(Icons.add_circle_outline_rounded), onPressed: it.copies < labelMaxCopies ? () => _copies(i, 1) : null),
              ],
            ),
          ],
        ),
      ),
    );
  }

  List<Widget> _settingsPanel() {
    final c = _cfg.content;
    String t(String ru, String ky, String uz, String en, String tr) => context.t5(ru, ky, uz, en, tr);
    final pal = context.pal;
    Widget chip(String key, String label, bool v, LabelContent next) => FilterChip(key: Key(key), label: Text(label), selected: v, onSelected: (_) => _setCfg(_cfg.copyWith(content: next)));
    return [
      FieldLabel(t('Что печатать', 'Эмнени басуу', 'Nimani chop etish', 'What to print', 'Ne yazdırılsın')),
      Wrap(
        spacing: 6,
        runSpacing: 6,
        children: [
          chip('lpName', t('Название', 'Аталышы', 'Nomi', 'Name', 'Ad'), c.name, c.copyWith(name: !c.name)),
          chip('lpPrice', t('Цена', 'Баасы', 'Narx', 'Price', 'Fiyat'), c.price, c.copyWith(price: !c.price)),
          chip('lpCode', t('Штрихкод', 'Штрих-код', 'Shtrix-kod', 'Barcode', 'Barkod'), c.barcode, c.copyWith(barcode: !c.barcode)),
          chip('lpArticle', t('Артикул', 'Артикул', 'Artikul', 'Article', 'Ürün kodu'), c.article, c.copyWith(article: !c.article)),
        ],
      ),
      FieldLabel(t('Шаблон этикетки', 'Этикетка шаблону', 'Yorliq shabloni', 'Label template', 'Etiket şablonu')),
      Wrap(
        spacing: 6,
        runSpacing: 6,
        children: [
          ChoiceChip(key: const Key('lpDesignNone'), label: Text(t('Как раньше', 'Мурункудай', 'Avvalgidek', 'As before', 'Eskisi gibi')), selected: _design == null, onSelected: (_) => _pickDesign('')),
          for (var i = 0; i < _designs.length; i++) ChoiceChip(key: Key('lpDesign$i'), label: Text(_designs[i].name), selected: _designName == _designs[i].name, onSelected: (_) => _pickDesign(_designs[i].name)),
          for (final p in labelPresets)
            ChoiceChip(
              key: Key('lpPreset_${p.id}'),
              label: Text(t(p.names[0], p.names[1], p.names[2], p.names[3], p.names[4])),
              selected: _designName == '$labelPresetPrefix${p.id}',
              onSelected: (_) => _pickDesign('$labelPresetPrefix${p.id}'),
            ),
          ActionChip(key: const Key('lpOpenEditor'), avatar: const Icon(Icons.edit_outlined, size: 18), label: Text(t('Редактор шаблонов', 'Шаблон редактору', 'Shablon muharriri', 'Template editor', 'Şablon düzenleyici')), onPressed: _openEditor),
        ],
      ),
      FieldLabel(t('Принтер', 'Принтер', 'Printer', 'Printer', 'Yazıcı')),
      Wrap(
        spacing: 6,
        runSpacing: 6,
        children: [
          ChoiceChip(key: const Key('lpTargetReceipt'), label: Text(t('Чековый принтер', 'Чек принтери', 'Chek printeri', 'Receipt printer', 'Fiş yazıcısı')), selected: _cfg.target == LabelTarget.receipt, onSelected: (_) => _setCfg(_cfg.copyWith(target: LabelTarget.receipt))),
          ChoiceChip(key: const Key('lpTargetTspl'), label: Text(t('Принтер этикеток', 'Этикетка принтери', 'Yorliq printeri', 'Label printer', 'Etiket yazıcısı')), selected: _cfg.target == LabelTarget.tspl, onSelected: (_) => _setCfg(_cfg.copyWith(target: LabelTarget.tspl))),
        ],
      ),
      const SizedBox(height: 8),
      if (_cfg.target == LabelTarget.receipt) _receiptTarget() else _tsplTarget(),
      if (_cfg.target == LabelTarget.tspl) ...[
        FieldLabel(t('Размер этикетки, мм', 'Этикетка өлчөмү, мм', 'Yorliq o‘lchami, mm', 'Label size, mm', 'Etiket boyutu, mm')),
        Wrap(
          spacing: 6,
          runSpacing: 6,
          children: [
            for (final s in LabelSpec.presets)
              ChoiceChip(
                key: Key('lpSize${s.text}'),
                label: Text(s.text),
                selected: !_customSize && _cfg.spec.widthMm == s.widthMm && _cfg.spec.heightMm == s.heightMm,
                onSelected: (_) {
                  setState(() => _customSize = false);
                  _w.text = _fmt(s.widthMm);
                  _h.text = _fmt(s.heightMm);
                  _setCfg(_cfg.copyWith(spec: LabelSpec(s.widthMm, s.heightMm, gapMm: _cfg.spec.gapMm)));
                },
              ),
            ChoiceChip(key: const Key('lpSizeCustom'), label: Text(t('Другой', 'Башка', 'Boshqa', 'Other', 'Diğer')), selected: _customSize, onSelected: (_) => setState(() => _customSize = true)),
          ],
        ),
        if (_customSize)
          Padding(
            padding: const EdgeInsets.only(top: 8),
            child: Row(
              children: [
                Expanded(child: TextField(key: const Key('lpW'), controller: _w, keyboardType: const TextInputType.numberWithOptions(decimal: true), decoration: InputDecoration(labelText: t('Ширина', 'Туурасы', 'Eni', 'Width', 'Genişlik'), isDense: true), onChanged: (_) => _applySize())),
                const Padding(padding: EdgeInsets.symmetric(horizontal: 8), child: Text('×')),
                Expanded(child: TextField(key: const Key('lpH'), controller: _h, keyboardType: const TextInputType.numberWithOptions(decimal: true), decoration: InputDecoration(labelText: t('Высота', 'Бийиктиги', 'Balandligi', 'Height', 'Yükseklik'), isDense: true), onChanged: (_) => _applySize())),
              ],
            ),
          ),
      ],
      if (_cfg.target == LabelTarget.tspl)
        ExpansionTile(
          key: const Key('lpPrinterSettings'),
          tilePadding: EdgeInsets.zero,
          title: Text(t('Настройки принтера', 'Принтердин жөндөөлөрү', 'Printer sozlamalari', 'Printer settings', 'Yazıcı ayarları'), style: const TextStyle(fontWeight: FontWeight.w700)),
          childrenPadding: const EdgeInsets.only(bottom: 8),
          children: [
            Row(
              children: [
                Expanded(child: TextField(key: const Key('lpShiftX'), controller: _sx, keyboardType: TextInputType.number, decoration: InputDecoration(labelText: t('Сдвиг вправо, точек', 'Оңго жылдыруу, чекит', 'O‘ngga surish, nuqta', 'Shift right, dots', 'Sağa kaydırma, nokta'), isDense: true), onChanged: (_) => _applyShift())),
                const SizedBox(width: 8),
                Expanded(child: TextField(key: const Key('lpShiftY'), controller: _sy, keyboardType: TextInputType.number, decoration: InputDecoration(labelText: t('Сдвиг вниз, точек', 'Төмөн жылдыруу, чекит', 'Pastga surish, nuqta', 'Shift down, dots', 'Aşağı kaydırma, nokta'), isDense: true), onChanged: (_) => _applyShift())),
              ],
            ),
            Padding(
              padding: const EdgeInsets.only(top: 6),
              child: Text(
                t(
                  'Если печать съезжает с этикетки: 8 точек = 1 мм, от 0 до $labelMaxShift.',
                  'Басуу этикеткадан жылып кетсе: 8 чекит = 1 мм, 0дөн $labelMaxShift чейин.',
                  'Chop etish yorliqdan siljisa: 8 nuqta = 1 mm, 0 dan $labelMaxShift gacha.',
                  'If the print drifts off the label: 8 dots = 1 mm, from 0 to $labelMaxShift.',
                  'Baskı etiketten kayarsa: 8 nokta = 1 mm, 0 ile $labelMaxShift arası.',
                ),
                style: TextStyle(color: pal.textSoft, fontSize: 12),
              ),
            ),
          ],
        ),
      if (_items.isNotEmpty && (_cfg.target == LabelTarget.tspl || _design != null)) ...[
        FieldLabel(t('Предпросмотр', 'Алдын ала көрүү', 'Oldindan ko‘rish', 'Preview', 'Önizleme')),
        LabelPreview(item: _items.first, spec: _design == null ? _cfg.spec : LabelSpec(_design!.template.widthMm, _design!.template.heightMm), content: _cfg.content, template: _design?.template),
      ],
      Padding(
        padding: const EdgeInsets.only(top: 8),
        child: Text(
          t(
            'Штрихкод: EAN-13 или EAN-8, если контрольная цифра верна, иначе Code128. Свой штрихкод товару задают в карточке товара.',
            'Штрих-код: контролдук цифра туура болсо EAN-13 же EAN-8, болбосо Code128. Товарга штрих-кодду анын карточкасында коёт.',
            'Shtrix-kod: nazorat raqami to‘g‘ri bo‘lsa EAN-13 yoki EAN-8, aks holda Code128. Tovarga shtrix-kod kartochkada kiritiladi.',
            'Barcode: EAN-13 or EAN-8 when the check digit is valid, otherwise Code128. A product gets its barcode in the product card.',
            'Barkod: kontrol rakamı doğruysa EAN-13 veya EAN-8, değilse Code128. Ürüne barkod ürün kartında verilir.',
          ),
          style: TextStyle(color: pal.textSoft, fontSize: 12),
        ),
      ),
    ];
  }

  Widget _receiptTarget() {
    final rp = _receiptPrinter;
    final pal = context.pal;
    String t(String ru, String ky, String uz, String en, String tr) => context.t5(ru, ky, uz, en, tr);
    return Panel(
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Text(
            rp.ready
                ? (rp.sunmi ? t('Встроенный принтер Sunmi', 'Sunmi ичине орнотулган принтер', 'Sunmi ichki printeri', 'Built-in Sunmi printer', 'Dahili Sunmi yazıcı') : (rp.name.isEmpty ? rp.address : rp.name))
                : t('Принтер чеков не выбран', 'Чек принтери тандалган жок', 'Chek printeri tanlanmagan', 'No receipt printer selected', 'Fiş yazıcısı seçilmedi'),
            style: const TextStyle(fontWeight: FontWeight.w700),
          ),
          const SizedBox(height: 4),
          Text(
            t(
              'Этикетка печатается как короткий чек: название и цена текстом, штрихкод командой принтера.',
              'Этикетка кыска чек сыяктуу басылат: аталышы менен баасы текст, штрих-код принтердин буйругу менен.',
              'Yorliq qisqa chek kabi chop etiladi: nom va narx matn, shtrix-kod printer buyrug‘i bilan.',
              'The label prints like a short receipt: name and price as text, the barcode with a printer command.',
              'Etiket kısa fiş gibi basılır: ad ve fiyat metin, barkod yazıcı komutuyla.',
            ),
            style: TextStyle(color: pal.textSoft, fontSize: 12),
          ),
          const SizedBox(height: 6),
          TextButton(
            key: const Key('lpOpenPrinter'),
            onPressed: () async {
              await Navigator.of(context).push(MaterialPageRoute<void>(builder: (_) => const PrinterSettingsScreen()));
              final c = await _printers.load();
              if (mounted) setState(() => _receiptPrinter = c);
            },
            child: Text(t('Настроить принтер чеков', 'Чек принтерин жөндөө', 'Chek printerini sozlash', 'Set up the receipt printer', 'Fiş yazıcısını ayarla')),
          ),
        ],
      ),
    );
  }

  Widget _tsplTarget() {
    final l = context.l;
    final pal = context.pal;
    String t(String ru, String ky, String uz, String en, String tr) => context.t5(ru, ky, uz, en, tr);
    return Panel(
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Wrap(
            spacing: 6,
            runSpacing: 6,
            children: [
              for (final (k, label) in [(PrinterKind.bluetooth, 'Bluetooth'), (PrinterKind.network, l.prnNetwork), (PrinterKind.usb, l.prnUsb)])
                ChoiceChip(
                  key: Key('lpKind${k.name}'),
                  label: Text(label),
                  selected: _cfg.kind == k,
                  onSelected: (_) {
                    _setCfg(_cfg.copyWith(kind: k, address: k == PrinterKind.network ? _ip.text.trim() : '', name: ''));
                    setState(() => _devices = null);
                  },
                ),
            ],
          ),
          if (_cfg.kind == PrinterKind.network) ...[
            const SizedBox(height: 8),
            Row(
              children: [
                Expanded(flex: 3, child: TextField(key: const Key('lpIp'), controller: _ip, keyboardType: const TextInputType.numberWithOptions(decimal: true), decoration: InputDecoration(labelText: l.prnIp, hintText: '192.168.1.100', isDense: true), onChanged: (_) => _setCfg(_withNetwork()))),
                const SizedBox(width: 8),
                Expanded(child: TextField(key: const Key('lpPort'), controller: _port, keyboardType: TextInputType.number, decoration: InputDecoration(labelText: l.prnPort, isDense: true), onChanged: (_) => _setCfg(_withNetwork()))),
              ],
            ),
          ],
          if (_cfg.kind != PrinterKind.none) ...[
            const SizedBox(height: 8),
            OutlinedButton.icon(
              key: const Key('lpFind'),
              onPressed: _searchingPrinter ? null : _findPrinters,
              icon: _searchingPrinter ? const SizedBox(width: 18, height: 18, child: CircularProgressIndicator(strokeWidth: 2)) : const Icon(Icons.search_rounded),
              label: Text(_searchingPrinter ? l.prnSearching : l.prnSearch),
            ),
            if (_cfg.kind == PrinterKind.bluetooth)
              Padding(padding: const EdgeInsets.only(top: 6), child: Text(l.prnPairHint, style: TextStyle(color: pal.textSoft, fontSize: 12))),
            if (_devices != null)
              for (final d in _devices!)
                ListTile(
                  contentPadding: EdgeInsets.zero,
                  dense: true,
                  leading: Icon(_cfg.kind == PrinterKind.usb ? Icons.usb_rounded : (_cfg.kind == PrinterKind.network ? Icons.lan_outlined : Icons.bluetooth_rounded), color: d.isPrinter ? null : pal.textSoft),
                  title: Text(d.name, maxLines: 1, overflow: TextOverflow.ellipsis, style: TextStyle(fontWeight: d.isPrinter ? FontWeight.w700 : FontWeight.w500)),
                  subtitle: Text(d.address, maxLines: 1, overflow: TextOverflow.ellipsis),
                  trailing: d.address == _cfg.address ? const Icon(Icons.check_circle_rounded, color: Colors.green) : null,
                  onTap: () {
                    if (_cfg.kind == PrinterKind.network) _ip.text = d.address;
                    _setCfg(_cfg.copyWith(address: d.address, name: d.name));
                  },
                ),
          ],
          if (_cfg.tsplReady)
            Padding(padding: const EdgeInsets.only(top: 6), child: Text('${t('Выбран', 'Тандалды', 'Tanlandi', 'Selected', 'Seçili')}: ${_cfg.name.isEmpty ? _cfg.address : _cfg.name}', style: const TextStyle(fontWeight: FontWeight.w700))),
        ],
      ),
    );
  }
}

/// Предпросмотр этикетки: та же картинка, что уходит на принтер этикеток (чёрно-белая, 203 dpi).
class LabelPreview extends StatefulWidget {
  final LabelItem item;
  final LabelSpec spec;
  final LabelContent content;

  /// 2026-12-13: шаблон из редактора — предпросмотр рисуется по нему той же картинкой, что уходит на принтер.
  final LabelTemplate? template;
  const LabelPreview({super.key, required this.item, required this.spec, required this.content, this.template});
  @override
  State<LabelPreview> createState() => _LabelPreviewState();
}

class _LabelPreviewState extends State<LabelPreview> {
  ui.Image? _img;
  int _gen = 0;

  @override
  void initState() {
    super.initState();
    _render();
  }

  @override
  void didUpdateWidget(LabelPreview old) {
    super.didUpdateWidget(old);
    if (old.template != widget.template || old.item != widget.item || old.spec != widget.spec || old.content.name != widget.content.name || old.content.price != widget.content.price || old.content.barcode != widget.content.barcode || old.content.article != widget.content.article) _render();
  }

  Future<void> _render() async {
    final gen = ++_gen;
    try {
      final bmp = widget.template != null ? await renderDesign(widget.item, widget.template!) : await renderLabelBitmap(widget.item, widget.spec, widget.content);
      final completer = Completer<ui.Image>();
      ui.decodeImageFromPixels(monoToRgba(bmp), bmp.width, bmp.height, ui.PixelFormat.rgba8888, completer.complete);
      final img = await completer.future;
      if (!mounted || gen != _gen) {
        img.dispose();
        return;
      }
      setState(() {
        _img?.dispose();
        _img = img;
      });
    } catch (_) {
      // предпросмотр — удобство: не получился, печать от этого не зависит
    }
  }

  @override
  void dispose() {
    _img?.dispose();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) {
    final img = _img;
    final ratio = widget.spec.widthMm / widget.spec.heightMm;
    return Align(
      alignment: Alignment.centerLeft,
      child: ConstrainedBox(
        constraints: const BoxConstraints(maxWidth: 320),
        child: AspectRatio(
          aspectRatio: ratio,
          child: DecoratedBox(
            key: const Key('lpPreview'),
            decoration: BoxDecoration(color: Colors.white, border: Border.all(color: const Color(0xFFBDBDBD))),
            child: img == null ? const SizedBox() : RawImage(image: img, fit: BoxFit.contain, filterQuality: FilterQuality.none),
          ),
        ),
      ),
    );
  }
}
