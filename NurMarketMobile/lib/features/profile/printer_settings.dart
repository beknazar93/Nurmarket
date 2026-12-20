import 'dart:async';

import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../core/print/escpos.dart';
import '../../core/print/printer_service.dart';
import '../../core/print/sunmi_builtin.dart';
import '../../core/providers.dart';
import '../../core/util/ui.dart';
import '../../l10n/app_localizations.dart';
import '../payment/receipt_qr.dart';
import '../receipt/receipt.dart';
import '../stock/label_print_screen.dart';
import 'receipt_style_screen.dart';

/// 2026-10-20, владелец: «исправь подключение к принтерам». Понятный текст ошибки печати на языке кассира.
String printerProblemText(AppLocalizations l, PrinterException e) => switch (e.problem) {
  PrinterProblem.notConfigured => l.prnErrNotConfigured,
  PrinterProblem.btUnsupported => l.prnErrUnsupported,
  PrinterProblem.btOff => l.prnErrBtOff,
  PrinterProblem.noPermission => l.prnErrPermission,
  PrinterProblem.notFound => l.prnErrNotFound,
  PrinterProblem.bleOnly => l.prnErrBleOnly,
  PrinterProblem.timeout => l.prnErrTimeout,
  PrinterProblem.refused => l.prnErrRefused,
  PrinterProblem.usbDenied => l.prnErrUsbDenied,
  PrinterProblem.usbNotFound => l.prnErrUsbNotFound,
  PrinterProblem.io => l.prnErrIo(e.detail),
  // 2026-11-05 (М5-01): исход неизвестен — «проверьте, напечатался ли чек», повтора нет
  PrinterProblem.stalled => l.prnStalled,
};

/// Печать чека с любого экрана (после оплаты, «Чек», «Чеки»). [silentIfNone] — автопечать: принтера нет — молчим.
/// 2026-10-22 (мобилка, админ): П6 — [afterSale]: экран «Оплачено» — с импульсом денежного ящика (если включён).
Future<void> printReceiptUi(BuildContext context, Receipt r, {bool silentIfNone = false, bool afterSale = false}) async {
  final l = context.l;
  final service = ProviderScope.containerOf(context, listen: false).read(printerProvider);
  final c = await service.load();
  if (!c.ready) {
    if (!silentIfNone && context.mounted) toast(context, l.prnErrNotConfigured, error: true);
    return;
  }
  try {
    // 2026-11-26: у чека нет ссылки на красивую страницу — просим у сервера, чтобы QR на ленте вёл на неё (сбой — печать без QR)
    if (!context.mounted) return;
    final withLink = await receiptWithLink(context, r);
    await service.printReceipt(withLink, config: c, afterSale: afterSale);
    if (context.mounted) toast(context, l.prnSent);
  } on PrinterException catch (e) {
    if (context.mounted) toast(context, printerProblemText(l, e), error: true);
  }
}

/// Профиль → «Принтер чеков»: тип подключения, поиск, ширина ленты, кодировка, «Проверить печать».
class PrinterSettingsScreen extends ConsumerStatefulWidget {
  const PrinterSettingsScreen({super.key});
  @override
  ConsumerState<PrinterSettingsScreen> createState() => _PrinterSettingsScreenState();
}

class _PrinterSettingsScreenState extends ConsumerState<PrinterSettingsScreen> {
  PrinterConfig _c = const PrinterConfig();

  /// 2026-11-05 (М5-05): телефон — Sunmi с встроенным принтером; переключатель показывается только на нём.
  bool _sunmiDevice = false;
  bool _loaded = false;
  // 2026-12-19 (аудит 19.12, оптимизация): «идёт проверка» и текст-подсказка — ValueNotifier; перерисовываются только кнопки и плашка с текстом.
  final _busySel = ValueNotifier<bool>(false);
  set _busy(bool v) => _busySel.value = v;
  final _searchingSel = ValueNotifier<bool>(false);
  set _searching(bool v) => _searchingSel.value = v;
  List<PrinterDevice>? _found;
  final _noteSel = ValueNotifier<String?>(null);
  String? get _note => _noteSel.value;
  set _note(String? v) => _noteSel.value = v;
  final _ip = TextEditingController();
  final _port = TextEditingController(text: '9100');
  final _table = TextEditingController();

  PrinterService get _service => ref.read(printerProvider);

  @override
  void initState() {
    super.initState();
    SunmiBuiltIn.isSunmi().then((v) {
      if (mounted && v) setState(() => _sunmiDevice = true);
    }).catchError((_) {});
    // 2026-12-13 (режим кассы для терминалов, пакет В): на Sunmi без выбранного принтера встроенный включается сам (один раз)
    _service.autoSelectSunmi().then((auto) async => (auto, await _service.load())).then((r) {
      if (!mounted) return;
      final (auto, c) = r;
      setState(() {
        _c = c;
        _loaded = true;
        if (auto) {
          _note = context.t5(
            'Встроенный принтер Sunmi включён сам. Нажмите «Проверить печать».',
            'Sunmi ичине орнотулган принтер өзү күйгүзүлдү. «Басып чыгарууну текшерүү» баскычын басыңыз.',
            'Sunmi ichki printeri avtomatik yoqildi. «Chop etishni tekshirish» tugmasini bosing.',
            'The built-in Sunmi printer was turned on automatically. Press "Test print".',
            'Dahili Sunmi yazıcı otomatik açıldı. «Test baskısı» düğmesine basın.',
          );
        }
        if (c.kind == PrinterKind.network) _ip.text = c.address;
        _port.text = '${c.port}';
        _table.text = '${c.codeTable}';
      });
      if (c.kind == PrinterKind.bluetooth) unawaited(_showPaired());
    });
  }

  /// 2026-11-05 (М5-06): вкладка Bluetooth сразу показывает сопряжённые устройства — без «Поиска» и без разрешения на поиск (достаточно
  /// «Устройства поблизости»). Принтер один и ещё не выбран — выбирается сам. Окон не открывает: нет разрешения или Bluetooth выключен —
  /// всё остаётся как раньше (кнопка «Поиск»).
  Future<void> _showPaired() async {
    try {
      final st = await _service.btState();
      if (!st.supported || !st.enabled || !st.permission) return;
      final list = await _service.btDevices();
      if (!mounted || _c.kind != PrinterKind.bluetooth || list.isEmpty) return;
      setState(() => _found = list);
      final printers = list.where((d) => d.isPrinter && d.paired).toList();
      if (_c.address.isEmpty && printers.length == 1) _pick(printers.single);
    } catch (_) {
      // сопряжённых не показать — остаётся «Поиск»
    }
  }

  @override
  void dispose() {
    _busySel.dispose();
    _searchingSel.dispose();
    _noteSel.dispose();
    _ip.dispose();
    _port.dispose();
    _table.dispose();
    super.dispose();
  }

  PrinterConfig _current() {
    var c = _c;
    if (c.kind == PrinterKind.network) c = c.copyWith(address: _ip.text.trim(), port: int.tryParse(_port.text.trim()) ?? 9100);
    return c.copyWith(codeTable: int.tryParse(_table.text.trim()) ?? defaultCodeTable(c.codepage));
  }

  Future<void> _save() async {
    _c = _current();
    await _service.save(_c);
  }

  void _setKind(PrinterKind k) {
    setState(() {
      _c = _c.copyWith(kind: k, address: k == PrinterKind.network ? _ip.text.trim() : (k == _c.kind ? _c.address : ''), name: k == _c.kind ? _c.name : '');
      _found = null;
      _note = null;
    });
    _save();
    if (k == PrinterKind.bluetooth) unawaited(_showPaired()); // 2026-11-05 (М5-06)
  }

  /// Bluetooth: разрешение → включён ли → список сопряжённых и найденных рядом.
  Future<bool> _btReady({bool scan = false}) async {
    final l = context.l;
    var st = await _service.btState();
    if (!st.supported) throw const PrinterException(PrinterProblem.btUnsupported);
    if (!st.permission || scan) {
      final ok = await _service.requestBtPermission(scan: scan);
      if (!ok && !scan) throw const PrinterException(PrinterProblem.noPermission);
    }
    st = await _service.btState();
    if (!st.enabled) {
      await _service.enableBt();
      if (mounted) _note = l.prnErrBtOff;
      return false;
    }
    return true;
  }

  Future<void> _search() async {
    final l = context.l;
    setState(() {
      _searching = true;
      _note = null;
      _found = null;
    });
    try {
      // 2026-11-05 (М5-06): Android до 12 — «Местоположение» выключено: поиск ничего не найдёт, говорим об этом и открываем настройки
      if (_c.kind == PrinterKind.bluetooth && !await _service.locationOn()) {
        if (mounted) _note = l.prnLocationOff;
        await _service.openLocationSettings();
        return;
      }
      final list = switch (_c.kind) {
        PrinterKind.bluetooth => await _btReady(scan: true) ? await _service.btDevices(discover: true) : <PrinterDevice>[],
        PrinterKind.usb => await _service.usbDevices(),
        PrinterKind.network => await _service.scanNetwork(port: int.tryParse(_port.text.trim()) ?? 9100),
        PrinterKind.none => <PrinterDevice>[],
      };
      if (!mounted) return;
      setState(() {
        _found = list;
        if (list.isEmpty && _note == null) _note = l.prnNothingFound;
      });
    } on PrinterException catch (e) {
      if (mounted) _note = printerProblemText(l, e);
    } finally {
      if (mounted) _searching = false;
    }
  }

  void _pick(PrinterDevice d) {
    setState(() {
      _c = _c.copyWith(address: d.address, name: d.name);
      if (_c.kind == PrinterKind.network) _ip.text = d.address;
    });
    _save();
  }

  Future<void> _test() async {
    final l = context.l;
    await _save();
    if (!mounted) return;
    if (!_c.ready) {
      toast(context, l.prnErrNotConfigured, error: true);
      return;
    }
    _busy = true;
    try {
      if (_c.kind == PrinterKind.bluetooth && !_c.sunmi && !await _btReady()) return;
      await _service.printTest(_c, title: ref.read(sessionProvider)?.companyName ?? 'NurCRM');
      if (mounted) {
        _note = l.prnTestHint;
        toast(context, l.prnTestSent);
      }
    } on PrinterException catch (e) {
      if (mounted) _note = printerProblemText(l, e);
    } finally {
      if (mounted) _busy = false;
    }
  }

  Future<void> _testDrawer() async {
    final l = context.l;
    await _save();
    if (!mounted) return;
    _busy = true;
    try {
      if (_c.kind == PrinterKind.bluetooth && !_c.sunmi && !await _btReady()) return;
      await _service.openDrawerTest(_c);
      if (mounted) toast(context, l.prnDrawerSent);
    } on PrinterException catch (e) {
      if (mounted) _note = printerProblemText(l, e);
    } finally {
      if (mounted) _busy = false;
    }
  }

  @override
  Widget build(BuildContext context) {
    final l = context.l;
    final pal = context.pal;
    if (!_loaded) return Scaffold(appBar: ScreenTitle(l.receiptPrinter), body: const Center(child: CircularProgressIndicator()));
    return Scaffold(
      appBar: ScreenTitle(l.receiptPrinter, subtitle: _c.ready ? (_c.name.isEmpty ? _c.address : _c.name) : l.prnNotSet),
      body: ListView(
        padding: const EdgeInsets.fromLTRB(16, 4, 16, 120),
        children: [
          // 2026-12-13: «Вид чека» (редактор чека) и «Печать штрихкодов» — входы из настроек принтера
          Panel(
            padding: EdgeInsets.zero,
            child: Column(
              children: [
                ListTile(
                  key: const Key('prnOpenStyle'),
                  leading: const Icon(Icons.receipt_long_outlined),
                  title: Text(context.t5('Вид чека', 'Чектин көрүнүшү', 'Chek ko‘rinishi', 'Receipt layout', 'Fiş görünümü'), style: const TextStyle(fontWeight: FontWeight.w700)),
                  subtitle: Text(context.t5('Что показывать, свой текст, размер, копии', 'Эмнени көрсөтүү, өз тексти, өлчөмү, көчүрмөлөр', 'Nimani ko‘rsatish, o‘z matni, o‘lcham, nusxalar', 'What to show, your text, size, copies', 'Ne gösterilsin, kendi metniniz, boyut, kopya'), style: TextStyle(color: pal.textSoft, fontSize: 12)),
                  trailing: const Icon(Icons.chevron_right_rounded),
                  onTap: () => Navigator.of(context).push(MaterialPageRoute<void>(builder: (_) => const ReceiptStyleScreen())),
                ),
                const Divider(height: 1),
                ListTile(
                  key: const Key('prnOpenLabels'),
                  leading: const Icon(Icons.qr_code_2_rounded),
                  title: Text(context.t5('Печать штрихкодов', 'Штрих-код басуу', 'Shtrix-kod chop etish', 'Print barcodes', 'Barkod yazdır'), style: const TextStyle(fontWeight: FontWeight.w700)),
                  subtitle: Text(context.t5('Этикетки и штрихкоды товаров', 'Товарлардын этикеткалары жана штрих-коддору', 'Tovar yorliqlari va shtrix-kodlari', 'Product labels and barcodes', 'Ürün etiketleri ve barkodları'), style: TextStyle(color: pal.textSoft, fontSize: 12)),
                  trailing: const Icon(Icons.chevron_right_rounded),
                  onTap: () => LabelPrintScreen.open(context),
                ),
              ],
            ),
          ),
          const SizedBox(height: 8),
          FieldLabel(l.prnConnection),
          Wrap(
            spacing: 6,
            runSpacing: 6,
            children: [
              for (final (k, label) in [
                (PrinterKind.none, l.prnOff),
                (PrinterKind.bluetooth, 'Bluetooth'),
                (PrinterKind.network, l.prnNetwork),
                (PrinterKind.usb, l.prnUsb),
              ])
                ChoiceChip(label: Text(label), selected: _c.kind == k, onSelected: (_) => _setKind(k)),
            ],
          ),
          // 2026-11-05 (волна 0-D, М5-05): встроенный принтер Sunmi — одним переключателем, только на телефоне SUNMI; выключен по умолчанию
          if (_sunmiDevice)
            SwitchListTile(
              key: const Key('sunmiSwitch'),
              contentPadding: EdgeInsets.zero,
              title: Text(l.prnSunmi, style: const TextStyle(fontWeight: FontWeight.w700)),
              subtitle: Text(l.prnSunmiHint, style: TextStyle(color: pal.textSoft, fontSize: 12)),
              value: _c.sunmi,
              onChanged: (v) {
                setState(() => _c = _c.copyWith(sunmi: v));
                _save();
              },
            ),
          if (_c.kind == PrinterKind.network) ...[
            const SizedBox(height: 10),
            Row(
              children: [
                Expanded(
                  flex: 3,
                  child: TextField(
                    controller: _ip,
                    keyboardType: const TextInputType.numberWithOptions(decimal: true),
                    decoration: InputDecoration(labelText: l.prnIp, hintText: '192.168.1.100', isDense: true),
                    onChanged: (_) => _c = _current(),
                    onEditingComplete: _save,
                  ),
                ),
                const SizedBox(width: 8),
                Expanded(
                  child: TextField(
                    controller: _port,
                    keyboardType: TextInputType.number,
                    decoration: InputDecoration(labelText: l.prnPort, isDense: true),
                    onEditingComplete: _save,
                  ),
                ),
              ],
            ),
          ],
          if (_c.kind != PrinterKind.none) ...[
            const SizedBox(height: 10),
            Row(
              children: [
                Expanded(
                  child: ValueListenableBuilder<bool>(
                    valueListenable: _searchingSel,
                    builder: (context, searching, child) => OutlinedButton.icon(
                      onPressed: searching ? null : _search,
                      icon: searching ? const SizedBox(width: 18, height: 18, child: CircularProgressIndicator(strokeWidth: 2)) : const Icon(Icons.search_rounded),
                      label: Text(searching ? l.prnSearching : l.prnSearch),
                    ),
                  ),
                ),
                if (_c.kind == PrinterKind.bluetooth) ...[
                  const SizedBox(width: 8),
                  IconButton.outlined(
                    tooltip: l.prnBtSettings,
                    onPressed: () => _service.openBtSettings().catchError((_) {}),
                    icon: const Icon(Icons.settings_bluetooth_rounded),
                  ),
                ],
              ],
            ),
            if (_c.kind == PrinterKind.bluetooth)
              Padding(
                padding: const EdgeInsets.only(top: 6),
                child: Text(l.prnPairHint, style: TextStyle(color: pal.textSoft, fontSize: 12)),
              ),
            if (_c.kind == PrinterKind.usb)
              Padding(
                padding: const EdgeInsets.only(top: 6),
                child: Text(l.prnUsbHint, style: TextStyle(color: pal.textSoft, fontSize: 12)),
              ),
            if (_found != null)
              for (final d in _found!)
                ListTile(
                  contentPadding: EdgeInsets.zero,
                  leading: Icon(
                    _c.kind == PrinterKind.usb ? Icons.usb_rounded : (_c.kind == PrinterKind.network ? Icons.lan_outlined : Icons.bluetooth_rounded),
                    color: d.isPrinter ? null : pal.textSoft,
                  ),
                  title: Text(d.name, style: TextStyle(fontWeight: d.isPrinter ? FontWeight.w700 : FontWeight.w500)),
                  subtitle: Text([d.address, if (_c.kind == PrinterKind.bluetooth) d.paired ? l.prnPaired : l.prnNotPaired].join(' · ')),
                  trailing: d.address == _c.address ? const Icon(Icons.check_circle_rounded, color: Colors.green) : null,
                  onTap: () => _pick(d),
                ),
          ],
          ValueListenableBuilder<String?>(
            valueListenable: _noteSel,
            builder: (context, note, child) => note == null
                ? const SizedBox.shrink()
                : Padding(
                    padding: const EdgeInsets.only(top: 10),
                    child: Panel(child: Text(note, style: const TextStyle(fontWeight: FontWeight.w600))),
                  ),
          ),
          FieldLabel(l.prnPaper),
          Wrap(
            spacing: 6,
            children: [
              for (final mm in [58, 80])
                ChoiceChip(
                  label: Text(l.prnPaperMm(mm, lineWidth(mm))),
                  selected: _c.paperMm == mm,
                  onSelected: (_) {
                    setState(() => _c = _c.copyWith(paperMm: mm));
                    _save();
                  },
                ),
            ],
          ),
          FieldLabel(l.prnCodepage),
          Row(
            children: [
              for (final cp in PrinterCodepage.values)
                Padding(
                  padding: const EdgeInsets.only(right: 6),
                  child: ChoiceChip(
                    label: Text(cp == PrinterCodepage.cp866 ? 'CP866' : 'CP1251'),
                    selected: _c.codepage == cp,
                    onSelected: (_) {
                      setState(() {
                        _c = _c.copyWith(codepage: cp, codeTable: defaultCodeTable(cp));
                        _table.text = '${defaultCodeTable(cp)}';
                      });
                      _save();
                    },
                  ),
                ),
              const SizedBox(width: 6),
              SizedBox(
                width: 110,
                child: TextField(
                  controller: _table,
                  keyboardType: TextInputType.number,
                  decoration: InputDecoration(labelText: l.prnCodeTable, isDense: true),
                  onEditingComplete: _save,
                ),
              ),
            ],
          ),
          Padding(
            padding: const EdgeInsets.only(top: 6),
            child: Text(l.prnCodepageHint, style: TextStyle(color: pal.textSoft, fontSize: 12)),
          ),
          const SizedBox(height: 8),
          SwitchListTile(
            contentPadding: EdgeInsets.zero,
            title: Text(l.prnAuto, style: const TextStyle(fontWeight: FontWeight.w600)),
            value: _c.autoPrint,
            onChanged: (v) {
              setState(() => _c = _c.copyWith(autoPrint: v));
              _save();
            },
          ),
          // 2026-10-22 (мобилка, админ): П6 — QR на бумаге и денежный ящик через принтер (как на ПК).
          SwitchListTile(
            contentPadding: EdgeInsets.zero,
            title: Text(l.prnQr, style: const TextStyle(fontWeight: FontWeight.w600)),
            subtitle: Text(l.prnQrHint, style: TextStyle(color: pal.textSoft, fontSize: 12)),
            value: _c.qr,
            onChanged: (v) {
              setState(() => _c = _c.copyWith(qr: v));
              _save();
            },
          ),
          SwitchListTile(
            contentPadding: EdgeInsets.zero,
            title: Text(l.prnDrawer, style: const TextStyle(fontWeight: FontWeight.w600)),
            subtitle: Text(l.prnDrawerHint, style: TextStyle(color: pal.textSoft, fontSize: 12)),
            value: _c.drawer,
            onChanged: (v) {
              setState(() => _c = _c.copyWith(drawer: v));
              _save();
            },
          ),
          if (_c.drawer)
            Wrap(
              spacing: 6,
              runSpacing: 6,
              crossAxisAlignment: WrapCrossAlignment.center,
              children: [
                for (final pin in [0, 1])
                  ChoiceChip(
                    label: Text(l.prnDrawerPin(pin == 1 ? 5 : 2)),
                    selected: _c.drawerPin == pin,
                    onSelected: (_) {
                      setState(() => _c = _c.copyWith(drawerPin: pin));
                      _save();
                    },
                  ),
                ValueListenableBuilder<bool>(
                  valueListenable: _busySel,
                  builder: (context, busy, child) => OutlinedButton.icon(
                    onPressed: busy || !_c.ready ? null : _testDrawer,
                    icon: const Icon(Icons.point_of_sale_rounded),
                    label: Text(l.prnDrawerTest),
                  ),
                ),
              ],
            ),
        ],
      ),
      bottomNavigationBar: SafeArea(
        child: Padding(
          padding: const EdgeInsets.fromLTRB(16, 8, 16, 12),
          child: ValueListenableBuilder<bool>(
            valueListenable: _busySel,
            builder: (context, busy, child) => FilledButton.icon(
              style: FilledButton.styleFrom(minimumSize: const Size.fromHeight(54)),
              // 2026-12-13 (пакет В): встроенный Sunmi — «Проверить печать» доступна и без типа подключения (раньше кнопка была серой)
              onPressed: busy || (_c.kind == PrinterKind.none && !_c.sunmi) ? null : _test,
              icon: busy ? const SizedBox(width: 20, height: 20, child: CircularProgressIndicator(strokeWidth: 2.5)) : const Icon(Icons.print_rounded),
              label: Text(l.prnTest),
            ),
          ),
        ),
      ),
    );
  }
}
