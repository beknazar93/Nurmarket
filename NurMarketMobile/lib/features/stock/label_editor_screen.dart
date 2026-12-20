import 'dart:async';
import 'dart:ui' as ui;

import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../core/print/kassa_settings.dart';
import '../../core/print/label_designs.dart';
import '../../core/print/label_paint.dart';
import '../../core/print/label_print.dart';
import '../../core/print/label_render.dart' show LabelItem, monoToRgba;
import '../../core/print/label_scene.dart';
import '../../core/print/label_template.dart';
import '../../core/print/printer_service.dart';
import '../../core/providers.dart';
import '../../core/util/ui.dart';
import '../profile/printer_settings.dart' show printerProblemText;

/// 2026-12-13 (просьба владельца: «редактора как в десктопе нет — чека и штрихкода»): редактор этикеток и ценников, как «Редактор ценников» кассы ПК.
/// «Мои шаблоны» — создать, переименовать, скопировать, удалить (с вопросом); готовые шаблоны кассы; «Взять с кассы ПК» — шаблоны магазина с сервера.
/// Редактор: холст в масштабе этикетки, элементы перетаскиваются пальцем, размер за правый нижний угол, стрелки (с привязкой к сетке), шрифт, жирность, выравнивание,
/// поворот, свои элементы (текст, старая цена, скидка, бренд, дата, ячейка, линия, QR витрины, PLU), рамка, вид штрихкода, отмена и «вернуть», образец печати.
/// Не перенесено с ПК: логотип-картинка (путь файла на компьютере; на телефоне такой элемент сохраняется, но не рисуется), лист A4 с сеткой этикеток.
class LabelEditorListScreen extends ConsumerStatefulWidget {
  const LabelEditorListScreen({super.key});

  static Future<void> open(BuildContext context) => Navigator.of(context).push(MaterialPageRoute<void>(builder: (_) => const LabelEditorListScreen()));

  @override
  ConsumerState<LabelEditorListScreen> createState() => _ListState();
}

String _tx(BuildContext c, String ru, String ky, String uz, String en, String tr) => c.t5(ru, ky, uz, en, tr);

class _ListState extends ConsumerState<LabelEditorListScreen> {
  List<LabelDesign> _list = [];
  String _selected = '';
  bool _loaded = false;
  // 2026-12-19 (аудит 19.12, оптимизация): «идёт операция» — ValueNotifier, блокируется только своя кнопка
  final _busySel = ValueNotifier<bool>(false);

  @override
  void dispose() {
    _busySel.dispose();
    super.dispose();
  }

  LabelDesignsStore get _store => LabelDesignsStore(ref.read(databaseProvider));

  @override
  void initState() {
    super.initState();
    unawaited(_load());
  }

  Future<void> _load() async {
    final l = await _store.load();
    final s = await _store.selectedName();
    if (mounted) {
      setState(() {
        _list = l;
        _selected = s;
        _loaded = true;
      });
    }
  }

  Future<void> _save(List<LabelDesign> l) async {
    await _store.save(l);
    if (mounted) setState(() => _list = l);
  }

  Future<String?> _askName(String title, String initial) async {
    final c = TextEditingController(text: initial);
    final r = await showDialog<String>(
      context: context,
      builder: (ctx) => AlertDialog(
        title: Text(title),
        content: TextField(key: const Key('ledName'), controller: c, autofocus: true, maxLength: LabelDesignList.maxNameChars, decoration: InputDecoration(labelText: _tx(ctx, 'Название шаблона', 'Шаблондун аталышы', 'Shablon nomi', 'Template name', 'Şablon adı'))),
        actions: [
          TextButton(onPressed: () => Navigator.pop(ctx), child: Text(ctx.l.cancel)),
          FilledButton(key: const Key('ledNameOk'), onPressed: () => Navigator.pop(ctx, c.text.trim()), child: const Text('OK')),
        ],
      ),
    );
    c.dispose();
    return r == null || r.isEmpty ? null : r;
  }

  Future<void> _add(String name, LabelTemplate t) async {
    if (_list.length >= LabelDesignList.maxCount) {
      toast(context, _tx(context, 'Шаблонов уже ${LabelDesignList.maxCount} — удалите ненужные', 'Шаблон ${LabelDesignList.maxCount} болду — кереги жоктор өчүрүңүз', 'Shablonlar ${LabelDesignList.maxCount} ta — keraksizini o‘chiring', 'Already ${LabelDesignList.maxCount} templates — delete unused ones', '${LabelDesignList.maxCount} şablon dolu — gereksizleri silin'), error: true);
      return;
    }
    final n = LabelDesignList.nameFree(_list, name) ? name : LabelDesignList.copyName(_list, name, _tx(context, 'копия', 'көчүрмө', 'nusxa', 'copy', 'kopya'));
    await _save([..._list, LabelDesign(n, t)]);
    if (mounted) await _edit(n);
  }

  Future<void> _edit(String name) async {
    final d = _list.firstWhere((x) => x.name == name);
    final res = await Navigator.of(context).push<LabelDesign>(MaterialPageRoute(builder: (_) => LabelDesignEditor(design: d, others: [for (final x in _list) x.name])));
    if (res != null) {
      await _save([for (final x in _list) x.name == name ? res : x]);
      if (_selected == name && res.name != name) {
        await _store.select(res.name);
        _selected = res.name;
      }
    }
  }

  Future<void> _rename(LabelDesign d) async {
    final n = await _askName(_tx(context, 'Переименовать', 'Атын өзгөртүү', 'Nomini o‘zgartirish', 'Rename', 'Yeniden adlandır'), d.name);
    if (n == null || !mounted) return;
    if (!LabelDesignList.nameFree(_list, n, except: d.name)) {
      toast(context, _tx(context, 'Такое имя уже есть', 'Мындай ат бар', 'Bunday nom bor', 'That name is taken', 'Bu ad var'), error: true);
      return;
    }
    await _save([for (final x in _list) x.name == d.name ? x.copyWith(name: n) : x]);
    if (_selected == d.name) {
      await _store.select(n);
      _selected = n;
    }
  }

  Future<void> _delete(LabelDesign d) async {
    final ok = await confirmAsk(
      context,
      title: _tx(context, 'Удалить шаблон «${d.name}»?', '«${d.name}» шаблонун өчүрөбүзбү?', '«${d.name}» shabloni o‘chirilsinmi?', 'Delete template "${d.name}"?', '«${d.name}» şablonu silinsin mi?'),
      message: _tx(context, 'Шаблон пропадёт с этого телефона.', 'Шаблон бул телефондон жок болот.', 'Shablon shu telefondan yo‘qoladi.', 'The template disappears from this phone.', 'Şablon bu telefondan silinir.'),
      ok: _tx(context, 'Удалить', 'Өчүрүү', 'O‘chirish', 'Delete', 'Sil'),
    );
    if (!ok || !mounted) return;
    await _save([for (final x in _list) if (x.name != d.name) x]);
    if (_selected == d.name) {
      await _store.select('');
      _selected = '';
    }
  }

  Future<void> _fromKassa() async {
    _busySel.value = true;
    try {
      final s = await KassaSettings.fetch(ref.read(apiProvider));
      final server = LabelDesignList.parse(KassaSettingsWrite.stringOf(s, 'LabelDesignsJson'));
      if (!mounted) return;
      if (server.isEmpty) {
        toast(context, _tx(context, 'Шаблонов кассы ПК на сервере нет или нет связи', 'Серверде ПК кассасынын шаблондору жок же байланыш жок', 'Serverda PC kassa shablonlari yo‘q yoki aloqa yo‘q', 'No PC till templates on the server, or no connection', 'Sunucuda PC kasa şablonu yok ya da bağlantı yok'), error: true);
        return;
      }
      var list = [..._list];
      var added = 0;
      for (final d in server) {
        if (list.length >= LabelDesignList.maxCount) break;
        final n = LabelDesignList.nameFree(list, d.name) ? d.name : LabelDesignList.copyName(list, d.name, _tx(context, 'касса', 'касса', 'kassa', 'till', 'kasa'));
        list = [...list, d.copyWith(name: n)];
        added++;
      }
      await _save(list);
      if (mounted) toast(context, _tx(context, 'Взято шаблонов: $added', 'Алынды: $added', 'Olindi: $added', 'Templates taken: $added', 'Alınan şablon: $added'));
    } finally {
      if (mounted) _busySel.value = false;
    }
  }

  @override
  Widget build(BuildContext context) {
    final title = _tx(context, 'Шаблоны этикеток', 'Этикетка шаблондору', 'Yorliq shablonlari', 'Label templates', 'Etiket şablonları');
    if (!_loaded) return Scaffold(appBar: ScreenTitle(title), body: const Center(child: CircularProgressIndicator()));
    final pal = context.pal;
    return Scaffold(
      appBar: ScreenTitle(title),
      body: ListView(
        padding: const EdgeInsets.fromLTRB(16, 4, 16, 24),
        children: [
          FieldLabel(_tx(context, 'Мои шаблоны', 'Менин шаблондорум', 'Mening shablonlarim', 'My templates', 'Şablonlarım')),
          if (_list.isEmpty) Panel(child: Text(_tx(context, 'Пока пусто. Создайте шаблон или возьмите готовый ниже.', 'Азырынча бош. Шаблон түзүңүз же төмөндөн даяр шаблонду алыңыз.', 'Hozircha bo‘sh. Shablon yarating yoki pastdan tayyorini oling.', 'Empty for now. Create a template or take a ready one below.', 'Henüz boş. Şablon oluşturun veya aşağıdan hazır olanı alın.'), style: TextStyle(color: pal.textSoft))),
          for (var i = 0; i < _list.length; i++)
            Padding(
              padding: const EdgeInsets.only(bottom: 8),
              child: Panel(
                key: Key('ledItem$i'),
                padding: const EdgeInsets.fromLTRB(12, 8, 4, 8),
                child: Row(
                  children: [
                    Expanded(
                      child: InkWell(
                        onTap: () => _edit(_list[i].name),
                        child: Column(
                          crossAxisAlignment: CrossAxisAlignment.start,
                          children: [
                            Text(_list[i].name, maxLines: 2, overflow: TextOverflow.ellipsis, style: const TextStyle(fontWeight: FontWeight.w700)),
                            Text('${_fmt(_list[i].template.widthMm)}×${_fmt(_list[i].template.heightMm)} ${_tx(context, 'мм', 'мм', 'mm', 'mm', 'mm')}${_selected == _list[i].name ? ' · ${_tx(context, 'для печати', 'басуу үчүн', 'chop etish uchun', 'for printing', 'baskı için')}' : ''}', style: TextStyle(color: pal.textSoft, fontSize: 12)),
                          ],
                        ),
                      ),
                    ),
                    PopupMenuButton<String>(
                      key: Key('ledMenu$i'),
                      onSelected: (v) async {
                        final d = _list[i];
                        switch (v) {
                          case 'edit':
                            await _edit(d.name);
                          case 'use':
                            await _store.select(_selected == d.name ? '' : d.name);
                            await _load();
                          case 'rename':
                            await _rename(d);
                          case 'copy':
                            await _add(LabelDesignList.copyName(_list, d.name, _tx(context, 'копия', 'көчүрмө', 'nusxa', 'copy', 'kopya')), d.template);
                          case 'delete':
                            await _delete(d);
                        }
                      },
                      itemBuilder: (_) => [
                        PopupMenuItem(value: 'edit', child: Text(_tx(context, 'Открыть', 'Ачуу', 'Ochish', 'Open', 'Aç'))),
                        PopupMenuItem(value: 'use', child: Text(_selected == _list[i].name ? _tx(context, 'Не использовать для печати', 'Басууда колдонбоо', 'Chop etishda ishlatmaslik', 'Do not use for printing', 'Baskıda kullanma') : _tx(context, 'Печатать по нему', 'Ушуну менен басуу', 'Shu bilan chop etish', 'Print with it', 'Bununla yazdır'))),
                        PopupMenuItem(value: 'rename', child: Text(_tx(context, 'Переименовать', 'Атын өзгөртүү', 'Nomini o‘zgartirish', 'Rename', 'Yeniden adlandır'))),
                        PopupMenuItem(value: 'copy', child: Text(_tx(context, 'Копировать', 'Көчүрүү', 'Nusxalash', 'Copy', 'Kopyala'))),
                        PopupMenuItem(value: 'delete', child: Text(_tx(context, 'Удалить', 'Өчүрүү', 'O‘chirish', 'Delete', 'Sil'))),
                      ],
                    ),
                  ],
                ),
              ),
            ),
          const SizedBox(height: 6),
          Wrap(
            spacing: 8,
            runSpacing: 8,
            children: [
              FilledButton.icon(key: const Key('ledNew'), onPressed: () async {
                final n = await _askName(_tx(context, 'Новый шаблон', 'Жаңы шаблон', 'Yangi shablon', 'New template', 'Yeni şablon'), '');
                if (n != null) await _add(n, LabelTemplate.standard());
              }, icon: const Icon(Icons.add_rounded), label: Text(_tx(context, 'Новый шаблон', 'Жаңы шаблон', 'Yangi shablon', 'New template', 'Yeni şablon'))),
              ValueListenableBuilder<bool>(valueListenable: _busySel, builder: (context, busy, child) => OutlinedButton.icon(key: const Key('ledFromKassa'), onPressed: busy ? null : _fromKassa, icon: const Icon(Icons.desktop_windows_outlined, size: 18), label: Text(_tx(context, 'Взять с кассы ПК', 'ПК кассасынан алуу', 'Kassadan olish', 'Take from the PC till', 'PC kasadan al')))),
            ],
          ),
          FieldLabel(_tx(context, 'Готовые шаблоны кассы', 'Кассанын даяр шаблондору', 'Kassaning tayyor shablonlari', 'Ready templates of the till', 'Kasanın hazır şablonları')),
          for (final p in labelPresets)
            ListTile(
              key: Key('ledPreset_${p.id}'),
              contentPadding: EdgeInsets.zero,
              dense: true,
              title: Text(_tx(context, p.names[0], p.names[1], p.names[2], p.names[3], p.names[4]), maxLines: 2, overflow: TextOverflow.ellipsis),
              trailing: const Icon(Icons.add_circle_outline_rounded),
              onTap: () => _add(_tx(context, p.names[0], p.names[1], p.names[2], p.names[3], p.names[4]), p.build()),
            ),
        ],
      ),
    );
  }
}

String _fmt(double v) => v == v.roundToDouble() ? '${v.toInt()}' : v.toStringAsFixed(1);

/// Редактор одного шаблона. Возвращает изменённый [LabelDesign] (кнопка «Сохранить»).
class LabelDesignEditor extends ConsumerStatefulWidget {
  final LabelDesign design;
  final List<String> others;
  const LabelDesignEditor({super.key, required this.design, this.others = const []});
  @override
  ConsumerState<LabelDesignEditor> createState() => _EditorState();
}

class _EditorState extends ConsumerState<LabelDesignEditor> {
  late LabelTemplate _t = widget.design.template;
  late final LabelTemplate _saved = widget.design.template;
  final _undo = <LabelTemplate>[];
  final _redo = <LabelTemplate>[];
  String _sel = 'name';
  double _grid = 0.5;
  bool _raster = false;
  final _busySel = ValueNotifier<bool>(false); // 2026-12-19: ValueNotifier — блокируются только кнопки «Печать образца», «Сохранить», «Для всех касс»
  String? _serverRaw;
  bool _serverRead = false;
  LabelBox? _dragStart;
  ui.Image? _rasterImg;

  bool get _dirty => _t != _saved;

  @override
  void initState() {
    super.initState();
    unawaited(_readServer());
  }

  @override
  void dispose() {
    _busySel.dispose();
    _rasterImg?.dispose();
    super.dispose();
  }

  Future<void> _readServer() async {
    final s = await KassaSettings.fetch(ref.read(apiProvider));
    if (!mounted || s == null) return;
    _serverRaw = KassaSettingsWrite.stringOf(s, 'LabelDesignsJson');
    _serverRead = true;
  }

  void _set(LabelTemplate t) {
    if (t == _t) return;
    setState(() {
      _undo.add(_t);
      if (_undo.length > 80) _undo.removeAt(0);
      _redo.clear();
      _t = t;
    });
    if (_raster) unawaited(_renderRaster());
  }

  void _step(List<LabelTemplate> from, List<LabelTemplate> to) {
    if (from.isEmpty) return;
    to.add(_t);
    setState(() => _t = from.removeLast());
  }

  Future<void> _renderRaster() async {
    final bmp = await renderSceneMono(buildLabelScene(LabelData.sample, _t));
    final c = Completer<ui.Image>();
    ui.decodeImageFromPixels(monoToRgba(bmp), bmp.width, bmp.height, ui.PixelFormat.rgba8888, c.complete);
    final img = await c.future;
    if (!mounted) {
      img.dispose();
      return;
    }
    setState(() {
      _rasterImg?.dispose();
      _rasterImg = img;
    });
  }

  LabelBox get _box => _t.boxOf(_sel) ?? _t.box('name');

  void _setBox(LabelBox Function(LabelBox b) f) => _set(_t.withBoxOf(_sel, f(_box)));

  String _name(String key) {
    String t(String ru, String ky, String uz, String en, String tr) => _tx(context, ru, ky, uz, en, tr);
    switch (key) {
      case 'barcode':
        return t('Штрихкод', 'Штрих-код', 'Shtrix-kod', 'Barcode', 'Barkod');
      case 'name':
        return t('Название', 'Аталышы', 'Nomi', 'Name', 'Ad');
      case 'price':
        return t('Цена', 'Баасы', 'Narx', 'Price', 'Fiyat');
      case 'sku':
        return t('Артикул', 'Артикул', 'Artikul', 'Article', 'Ürün kodu');
      case 'unit':
        return t('Единица', 'Бирдик', 'Birlik', 'Unit', 'Birim');
      case 'store':
        return t('Магазин', 'Дүкөн', 'Do‘kon', 'Store', 'Mağaza');
      case 'variant':
        return t('Размер и цвет', 'Өлчөм жана түс', 'O‘lcham va rang', 'Size and colour', 'Beden ve renk');
    }
    final e = _t.extraOf(key);
    return e == null ? key : _kindName(e.kind);
  }

  String _kindName(LabelExtraKind k) {
    String t(String ru, String ky, String uz, String en, String tr) => _tx(context, ru, ky, uz, en, tr);
    return switch (k) {
      LabelExtraKind.freeText => t('Свой текст', 'Өз тексти', 'O‘z matni', 'Own text', 'Kendi metin'),
      LabelExtraKind.oldPrice => t('Старая цена', 'Эски баа', 'Eski narx', 'Old price', 'Eski fiyat'),
      LabelExtraKind.discount => t('Скидка', 'Арзандатуу', 'Chegirma', 'Discount', 'İndirim'),
      LabelExtraKind.brand => t('Бренд', 'Бренд', 'Brend', 'Brand', 'Marka'),
      LabelExtraKind.date => t('Дата печати', 'Басуу күнү', 'Chop etish sanasi', 'Print date', 'Baskı tarihi'),
      LabelExtraKind.cell => t('Ячейка', 'Уяча', 'Katak', 'Cell', 'Hücre'),
      LabelExtraKind.line => t('Линия', 'Сызык', 'Chiziq', 'Line', 'Çizgi'),
      LabelExtraKind.logo => t('Картинка', 'Сүрөт', 'Rasm', 'Picture', 'Resim'),
      LabelExtraKind.shopQr => t('QR витрины', 'Витрина QR', 'Vitrina QR', 'Shop QR', 'Mağaza QR'),
      LabelExtraKind.plu => 'PLU',
    };
  }

  void _addExtra(LabelExtraKind k) {
    final e = LabelMath.newExtra(k, _t);
    setState(() => _sel = e.id);
    _set(_t.copy(extras: [..._t.extras, e]));
  }

  void _nudge(double dx, double dy) => _setBox((b) => LabelMath.nudge(b, _t, dx, dy, _grid));

  Future<void> _print() async {
    final l = context.l;
    final svc = ref.read(labelPrintServiceProvider);
    final printers = ref.read(printerProvider);
    _busySel.value = true;
    try {
      final cfg = await svc.loadConfig();
      final rp = await printers.load();
      final useTspl = cfg.target == LabelTarget.tspl;
      if (useTspl ? !cfg.tsplReady : !rp.ready) {
        if (mounted) toast(context, l.prnErrNotConfigured, error: true);
        return;
      }
      if (useTspl ? cfg.kind == PrinterKind.bluetooth : (rp.kind == PrinterKind.bluetooth && !rp.sunmi)) await svc.ensureBluetooth();
      final rep = await svc.print(
        [const LabelItem(name: 'Капсула First Fresh 1шт*18', code: '4604049095476', price: 285, article: 'FF-018', currency: 'сом', unit: 'шт', store: 'Мой магазин', plu: 12)],
        cfg: cfg,
        receiptPrinter: rp,
        design: LabelDesign(widget.design.name, _t),
      );
      if (!mounted) return;
      if (rep.ok) {
        toast(context, _tx(context, 'Образец отправлен на принтер', 'Үлгү принтерге жөнөтүлдү', 'Namuna printerga yuborildi', 'Sample sent to the printer', 'Örnek yazıcıya gönderildi'));
      } else if (rep.error != null) {
        toast(context, printerProblemText(l, rep.error!), error: true);
      }
    } on PrinterException catch (e) {
      if (mounted) toast(context, printerProblemText(l, e), error: true);
    } finally {
      if (mounted) _busySel.value = false;
    }
  }

  Future<void> _pushAll() async {
    final ok = await confirmAsk(
      context,
      title: _tx(context, 'Сохранить для всех касс?', 'Бардык кассалар үчүн сактообу?', 'Barcha kassalar uchun saqlansinmi?', 'Save for all tills?', 'Tüm kasalar için kaydedilsin mi?'),
      message: _tx(context, 'Шаблон «${widget.design.name}» появится в «Моих шаблонах» кассы ПК. Остальные шаблоны кассы не меняются.', '«${widget.design.name}» шаблону ПК кассасынын «Менин шаблондорум» бөлүмүндө пайда болот. Калган шаблондор өзгөрбөйт.', '«${widget.design.name}» shabloni PC kassaning «Mening shablonlarim» bo‘limida paydo bo‘ladi. Qolganlari o‘zgarmaydi.', 'The template "${widget.design.name}" appears in "My templates" of the PC till. Other templates stay.', '«${widget.design.name}» şablonu PC kasanın «Şablonlarım» bölümünde görünür. Diğerleri değişmez.'),
      ok: _tx(context, 'Сохранить', 'Сактоо', 'Saqlash', 'Save', 'Kaydet'),
      danger: false,
    );
    if (!ok || !mounted) return;
    _busySel.value = true;
    try {
      if (!_serverRead) await _readServer();
      if (!_serverRead) {
        if (mounted) toast(context, _tx(context, 'Нет связи с сервером', 'Сервер менен байланыш жок', 'Server bilan aloqa yo‘q', 'No connection to the server', 'Sunucu bağlantısı yok'), error: true);
        return;
      }
      final server = LabelDesignList.parse(_serverRaw);
      final mine = LabelDesign(widget.design.name, _t, defaultCopies: widget.design.defaultCopies, copiesMode: widget.design.copiesMode, extra: widget.design.extra);
      final i = server.indexWhere((d) => d.name.toLowerCase() == mine.name.toLowerCase());
      final merged = i >= 0 ? [for (var k = 0; k < server.length; k++) k == i ? mine : server[k]] : [...server, mine];
      if (!mounted) return;
      if (merged.length > LabelDesignList.maxCount) {
        toast(context, _tx(context, 'На кассе уже ${LabelDesignList.maxCount} шаблонов', 'Кассада ${LabelDesignList.maxCount} шаблон бар', 'Kassada ${LabelDesignList.maxCount} ta shablon bor', 'The till already has ${LabelDesignList.maxCount} templates', 'Kasada ${LabelDesignList.maxCount} şablon var'), error: true);
        return;
      }
      final json = LabelDesignList.encode(merged);
      final r = await KassaSettingsWrite.pushIfUnchanged(ref.read(apiProvider), 'LabelDesignsJson', json, expected: _serverRaw);
      if (!mounted) return;
      switch (r) {
        case KassaPushResult.ok:
          _serverRaw = json;
          toast(context, _tx(context, 'Сохранено для всех касс', 'Бардык кассалар үчүн сакталды', 'Barcha kassalar uchun saqlandi', 'Saved for all tills', 'Tüm kasalar için kaydedildi'));
        case KassaPushResult.changed:
          _serverRead = false;
          unawaited(_readServer());
          toast(context, _tx(context, 'Шаблоны на кассе ПК изменились — повторите', 'ПК кассасындагы шаблондор өзгөрдү — кайра аракет кылыңыз', 'PC kassadagi shablonlar o‘zgargan — qayta urinib ko‘ring', 'Templates on the PC till changed — retry', 'PC kasadaki şablonlar değişti — tekrar deneyin'), error: true);
        case KassaPushResult.forbidden:
          toast(context, _tx(context, 'Нет прав менять общие настройки', 'Жалпы жөндөөлөрдү өзгөртүүгө укук жок', 'Umumiy sozlamalarni o‘zgartirish huquqi yo‘q', 'No right to change shared settings', 'Ortak ayarları değiştirme yetkisi yok'), error: true);
        case KassaPushResult.offline:
        case KassaPushResult.failed:
          toast(context, _tx(context, 'Не удалось сохранить на сервере', 'Серверге сактоо мүмкүн болгон жок', 'Serverga saqlab bo‘lmadi', 'Could not save on the server', 'Sunucuya kaydedilemedi'), error: true);
      }
    } finally {
      if (mounted) _busySel.value = false;
    }
  }

  String _warningText(LabelWarning w) => switch (w.kind) {
    LabelWarningKind.codeNotAscii => _tx(context, 'В коде «${w.code}» есть символы, которых нет в штрихкоде, — штрихкод не напечатается', '«${w.code}» кодунда штрих-коддо жок белгилер бар — штрих-код басылбайт', '«${w.code}» kodida shtrix-kodda yo‘q belgilar bor — chop etilmaydi', 'Code "${w.code}" has characters a barcode cannot hold — it will not print', '«${w.code}» kodunda barkodda olmayan karakterler var — basılmaz'),
    LabelWarningKind.codeLeadingZero => _tx(context, 'EAN-13 с нулём в начале сканеры читают как 12 цифр — напечатан Code 128', 'Нөл менен башталган EAN-13 сканерде 12 цифра болуп окулат — Code 128 басылды', 'Nol bilan boshlanuvchi EAN-13 12 raqam o‘qiladi — Code 128 chop etildi', 'An EAN-13 with a leading zero is read as 12 digits — printed as Code 128', 'Sıfırla başlayan EAN-13 12 rakam okunur — Code 128 basıldı'),
    LabelWarningKind.codeNotEan13 => _tx(context, 'Код не EAN-13 — напечатан Code 128', 'Код EAN-13 эмес — Code 128 басылды', 'Kod EAN-13 emas — Code 128 chop etildi', 'The code is not EAN-13 — printed as Code 128', 'Kod EAN-13 değil — Code 128 basıldı'),
    LabelWarningKind.codeBadCheck => _tx(context, 'Неверная контрольная цифра EAN — напечатан Code 128', 'EAN текшерүү цифрасы туура эмес — Code 128 басылды', 'EAN nazorat raqami noto‘g‘ri — Code 128 chop etildi', 'Wrong EAN check digit — printed as Code 128', 'EAN kontrol basamağı yanlış — Code 128 basıldı'),
    LabelWarningKind.barcodeTooSmall => _tx(context, 'Штрихкод не помещается в свой блок — расширьте блок', 'Штрих-код блокко батпайт — блокту кеңейтиңиз', 'Shtrix-kod blokka sig‘mayapti — blokni kengaytiring', 'The barcode does not fit its block — widen the block', 'Barkod bloğa sığmıyor — bloğu genişletin'),
    LabelWarningKind.barcodeThin => _tx(context, 'Штрихкод мелкий (полосы тоньше 2 точек) — сканер может не прочитать, расширьте блок', 'Штрих-код майда (сызыктар 2 чекиттен ичке) — сканер окубай калышы мүмкүн, блокту кеңейтиңиз', 'Shtrix-kod mayda (chiziqlar 2 nuqtadan ingichka) — skaner o‘qimasligi mumkin, blokni kengaytiring', 'The barcode is small (bars thinner than 2 dots) — the scanner may fail, widen the block', 'Barkod küçük (çizgiler 2 noktadan ince) — tarayıcı okumayabilir, bloğu genişletin'),
    LabelWarningKind.qrTooSmall => _tx(context, 'QR не помещается в блок — увеличьте блок', 'QR блокко батпайт — блокту чоңойтуңуз', 'QR blokka sig‘mayapti — blokni kattalashtiring', 'The QR does not fit — enlarge the block', 'QR bloğa sığmıyor — bloğu büyütün'),
  };

  @override
  Widget build(BuildContext context) {
    final scene = buildLabelScene(LabelData.sample, _t);
    final wide = MediaQuery.sizeOf(context).width >= 900;
    final session = ref.watch(sessionProvider);
    final canPush = session != null && (session.isOwner || session.isAdmin);
    final canvas = _canvasPanel(scene);
    final props = _propsPanel(scene, canPush);
    return PopScope(
      canPop: !_dirty,
      onPopInvokedWithResult: (did, _) async {
        if (did) return;
        final nav = Navigator.of(context);
        final leave = await confirmAsk(context, title: _tx(context, 'Выйти без сохранения?', 'Сактабай чыгабызбы?', 'Saqlamasdan chiqilsinmi?', 'Leave without saving?', 'Kaydetmeden çıkılsın mı?'), ok: _tx(context, 'Выйти', 'Чыгуу', 'Chiqish', 'Leave', 'Çık'));
        if (leave) nav.pop();
      },
      child: Scaffold(
        appBar: ScreenTitle(widget.design.name, subtitle: _dirty ? _tx(context, 'Не сохранено', 'Сакталган жок', 'Saqlanmagan', 'Not saved', 'Kaydedilmedi') : null),
        body: wide
            ? Row(
                crossAxisAlignment: CrossAxisAlignment.start,
                children: [
                  Expanded(flex: 5, child: ListView(padding: const EdgeInsets.fromLTRB(16, 4, 8, 24), children: canvas)),
                  Expanded(flex: 5, child: ListView(padding: const EdgeInsets.fromLTRB(8, 4, 16, 24), children: props)),
                ],
              )
            : ListView(padding: const EdgeInsets.fromLTRB(16, 4, 16, 24), children: [...canvas, const SizedBox(height: 8), ...props]),
        bottomNavigationBar: SafeArea(
          child: Padding(
            padding: const EdgeInsets.fromLTRB(16, 8, 16, 12),
            child: Row(
              children: [
                Expanded(child: ValueListenableBuilder<bool>(valueListenable: _busySel, builder: (context, busy, child) => OutlinedButton(key: const Key('leTest'), style: OutlinedButton.styleFrom(minimumSize: const Size.fromHeight(52)), onPressed: busy ? null : _print, child: FittedBox(fit: BoxFit.scaleDown, child: Text(_tx(context, 'Печать образца', 'Үлгүнү басуу', 'Namunani chop etish', 'Print sample', 'Örnek yazdır'), maxLines: 1))))),
                const SizedBox(width: 10),
                Expanded(child: ValueListenableBuilder<bool>(valueListenable: _busySel, builder: (context, busy, child) => FilledButton(key: const Key('leSave'), style: FilledButton.styleFrom(minimumSize: const Size.fromHeight(52)), onPressed: busy ? null : () => Navigator.of(context).pop(LabelDesign(widget.design.name, _t, defaultCopies: widget.design.defaultCopies, copiesMode: widget.design.copiesMode, extra: widget.design.extra)), child: FittedBox(fit: BoxFit.scaleDown, child: Text(_tx(context, 'Сохранить', 'Сактоо', 'Saqlash', 'Save', 'Kaydet'), maxLines: 1))))),
              ],
            ),
          ),
        ),
      ),
    );
  }

  // ── холст ──

  List<Widget> _canvasPanel(LabelScene scene) {
    return [
      Panel(
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.stretch,
          children: [
            Wrap(
              spacing: 4,
              runSpacing: 4,
              crossAxisAlignment: WrapCrossAlignment.center,
              children: [
                IconButton(key: const Key('leUndo'), tooltip: _tx(context, 'Отменить', 'Артка кайтаруу', 'Bekor qilish', 'Undo', 'Geri al'), onPressed: _undo.isEmpty ? null : () => _step(_undo, _redo), icon: const Icon(Icons.undo_rounded)),
                IconButton(key: const Key('leRedo'), tooltip: _tx(context, 'Вернуть', 'Кайтаруу', 'Qaytarish', 'Redo', 'Yinele'), onPressed: _redo.isEmpty ? null : () => _step(_redo, _undo), icon: const Icon(Icons.redo_rounded)),
                FilterChip(
                  key: const Key('leRaster'),
                  label: Text(_tx(context, 'Как на ленте', 'Лентадагыдай', 'Lentadagidek', 'As on tape', 'Bantta olduğu gibi')),
                  selected: _raster,
                  onSelected: (v) {
                    setState(() => _raster = v);
                    if (v) unawaited(_renderRaster());
                  },
                ),
              ],
            ),
            const SizedBox(height: 8),
            LayoutBuilder(
              builder: (ctx, c) {
                final maxW = c.maxWidth;
                final k = maxW / _t.widthMm; // пикселей на мм
                final h = _t.heightMm * k;
                return SizedBox(
                  key: const Key('leCanvas'),
                  width: maxW,
                  height: h,
                  child: Stack(
                    clipBehavior: Clip.none,
                    children: [
                      Positioned.fill(
                        child: DecoratedBox(
                          decoration: BoxDecoration(color: Colors.white, border: Border.all(color: const Color(0xFFBDBDBD))),
                          child: _raster && _rasterImg != null ? RawImage(image: _rasterImg, fit: BoxFit.fill, filterQuality: FilterQuality.none) : CustomPaint(painter: LabelScenePainter(scene)),
                        ),
                      ),
                      if (_grid > 0 && !_raster) Positioned.fill(child: IgnorePointer(child: CustomPaint(painter: _GridPainter(_t.widthMm, _t.heightMm, _grid)))),
                      for (final key in [...labelBuiltInKeys, for (final e in _t.extras) e.id])
                        if ((_t.boxOf(key)?.enabled ?? false) && !_raster) _handle(key, k),
                    ],
                  ),
                );
              },
            ),
            const SizedBox(height: 6),
            for (final w in scene.warnings) Padding(padding: const EdgeInsets.only(top: 2), child: Text(_warningText(w), style: TextStyle(color: context.pal.danger, fontSize: 12, fontWeight: FontWeight.w600))),
          ],
        ),
      ),
    ];
  }

  Widget _handle(String key, double k) {
    final b = _t.boxOf(key)!;
    final sel = key == _sel;
    final scheme = Theme.of(context).colorScheme;
    return Positioned(
      left: b.x * k,
      top: b.y * k,
      width: b.w * k,
      height: b.h * k,
      child: GestureDetector(
        key: Key('leEl_$key'),
        behavior: HitTestBehavior.translucent,
        onTapDown: (_) => setState(() => _sel = key),
        onPanStart: (_) {
          setState(() => _sel = key);
          _dragStart = _t.boxOf(key);
          _undo.add(_t);
          _redo.clear();
        },
        onPanUpdate: (d) {
          final s = _dragStart;
          if (s == null) return;
          // перемещение считается от начала касания (d — общий сдвиг считаем накоплением по положению)
          final cur = _t.boxOf(key)!;
          setState(() => _t = _t.withBoxOf(key, LabelMath.move(cur, _t, cur.x, cur.y, d.delta.dx / k, d.delta.dy / k, 0)));
        },
        onPanEnd: (_) {
          // привязка к сетке — когда палец отпущен
          if (_grid > 0) setState(() => _t = _t.withBoxOf(key, LabelMath.move(_t.boxOf(key)!, _t, _t.boxOf(key)!.x, _t.boxOf(key)!.y, 0, 0, _grid)));
          _dragStart = null;
        },
        child: Stack(
          clipBehavior: Clip.none,
          children: [
            Positioned.fill(child: DecoratedBox(decoration: BoxDecoration(border: Border.all(color: sel ? scheme.primary : scheme.primary.withValues(alpha: 0.25), width: sel ? 1.5 : 0.8)))),
            if (sel)
              Positioned(
                right: 0,
                bottom: 0,
                width: 28,
                height: 28,
                child: GestureDetector(
                  key: const Key('leResize'),
                  behavior: HitTestBehavior.opaque,
                  onPanStart: (_) {
                    _undo.add(_t);
                    _redo.clear();
                  },
                  onPanUpdate: (d) {
                    final cur = _t.boxOf(key)!;
                    setState(() => _t = _t.withBoxOf(key, LabelMath.resize(cur, _t, cur.w, cur.h, d.delta.dx / k, d.delta.dy / k, 0)));
                  },
                  onPanEnd: (_) {
                    final cur = _t.boxOf(key)!;
                    if (_grid > 0) setState(() => _t = _t.withBoxOf(key, LabelMath.resize(cur, _t, cur.w, cur.h, 0, 0, _grid)));
                  },
                  child: Center(child: Container(width: 14, height: 14, decoration: BoxDecoration(color: scheme.primary, shape: BoxShape.circle, border: Border.all(color: Colors.white, width: 2)))),
                ),
              ),
          ],
        ),
      ),
    );
  }

  // ── свойства ──

  Widget _num(String key, String label, double value, ValueChanged<double> on, {double min = 0, double max = 1000}) {
    return SizedBox(
      width: 92,
      child: TextFormField(
        key: ValueKey('$key|${_fmt2(value)}'),
        initialValue: _fmt2(value),
        keyboardType: const TextInputType.numberWithOptions(decimal: true),
        decoration: InputDecoration(labelText: label, isDense: true),
        onFieldSubmitted: (s) {
          final v = double.tryParse(s.replaceAll(',', '.'));
          if (v != null) on(v.clamp(min, max).toDouble());
        },
        onChanged: (s) {
          final v = double.tryParse(s.replaceAll(',', '.'));
          if (v != null && v >= min && v <= max) on(v);
        },
      ),
    );
  }

  String _fmt2(double v) => v == v.roundToDouble() ? '${v.toInt()}' : v.toStringAsFixed(2).replaceFirst(RegExp(r'0+$'), '');

  List<Widget> _propsPanel(LabelScene scene, bool canPush) {
    String t(String ru, String ky, String uz, String en, String tr) => _tx(context, ru, ky, uz, en, tr);
    final b = _box;
    final builtIn = labelBuiltInKeys.contains(_sel);
    final extra = _t.extraOf(_sel);
    final isText = _sel != 'barcode' && extra?.kind != LabelExtraKind.line && extra?.kind != LabelExtraKind.logo && extra?.kind != LabelExtraKind.shopQr;
    return [
      FieldLabel(t('Что на этикетке', 'Этикеткада эмне бар', 'Yorliqda nima bor', 'What is on the label', 'Etikette ne var')),
      Wrap(
        spacing: 6,
        runSpacing: 6,
        children: [
          for (final key in [...labelBuiltInKeys, for (final e in _t.extras) e.id])
            ChoiceChip(key: Key('leSel_$key'), label: Text(_name(key) + ((_t.boxOf(key)?.enabled ?? true) ? '' : ' ○')), selected: _sel == key, onSelected: (_) => setState(() => _sel = key)),
          PopupMenuButton<LabelExtraKind>(
            key: const Key('leAdd'),
            onSelected: _addExtra,
            itemBuilder: (_) => [for (final k in LabelExtraKind.values) PopupMenuItem(value: k, child: Text(_kindName(k)))],
            child: Chip(avatar: const Icon(Icons.add_rounded, size: 18), label: Text(t('Добавить', 'Кошуу', 'Qo‘shish', 'Add', 'Ekle'))),
          ),
        ],
      ),
      FieldLabel(_name(_sel)),
      Panel(
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            if (builtIn) SwitchListTile(key: const Key('leEnabled'), contentPadding: EdgeInsets.zero, dense: true, title: Text(t('Показывать', 'Көрсөтүү', 'Ko‘rsatish', 'Show', 'Göster')), value: b.enabled, onChanged: (v) => _setBox((x) => x.copyWith(enabled: v))),
            Wrap(
              spacing: 8,
              runSpacing: 8,
              children: [
                _num('x', 'X, ${t('мм', 'мм', 'mm', 'mm', 'mm')}', b.x, (v) => _setBox((x) => LabelMath.clampInside(x.copyWith(x: v), _t))),
                _num('y', 'Y, ${t('мм', 'мм', 'mm', 'mm', 'mm')}', b.y, (v) => _setBox((x) => LabelMath.clampInside(x.copyWith(y: v), _t))),
                _num('w', t('Ширина', 'Туурасы', 'Eni', 'Width', 'Genişlik'), b.w, (v) => _setBox((x) => LabelMath.clampInside(x.copyWith(w: v), _t)), min: LabelMath.minElementMm),
                _num('h', t('Высота', 'Бийиктиги', 'Balandligi', 'Height', 'Yükseklik'), b.h, (v) => _setBox((x) => LabelMath.clampInside(x.copyWith(h: v), _t)), min: LabelMath.minElementMm),
              ],
            ),
            const SizedBox(height: 8),
            Wrap(
              spacing: 4,
              runSpacing: 4,
              crossAxisAlignment: WrapCrossAlignment.center,
              children: [
                Text(t('Точно:', 'Так:', 'Aniq:', 'Fine:', 'Hassas:'), style: const TextStyle(fontWeight: FontWeight.w600)),
                IconButton.outlined(key: const Key('leLeft'), onPressed: () => _nudge(-(_grid > 0 ? _grid : 0.5), 0), icon: const Icon(Icons.arrow_back_rounded)),
                IconButton.outlined(key: const Key('leRight'), onPressed: () => _nudge(_grid > 0 ? _grid : 0.5, 0), icon: const Icon(Icons.arrow_forward_rounded)),
                IconButton.outlined(key: const Key('leUp'), onPressed: () => _nudge(0, -(_grid > 0 ? _grid : 0.5)), icon: const Icon(Icons.arrow_upward_rounded)),
                IconButton.outlined(key: const Key('leDown'), onPressed: () => _nudge(0, _grid > 0 ? _grid : 0.5), icon: const Icon(Icons.arrow_downward_rounded)),
                IconButton.outlined(key: const Key('leCenterH'), tooltip: t('По центру', 'Ортого', 'Markazga', 'Center', 'Ortaga'), onPressed: () => _setBox((x) => LabelMath.alignTo(x, _t, 'centerH')), icon: const Icon(Icons.align_horizontal_center_rounded)),
              ],
            ),
            if (isText) ...[
              const SizedBox(height: 8),
              Wrap(
                spacing: 8,
                runSpacing: 8,
                crossAxisAlignment: WrapCrossAlignment.center,
                children: [
                  _num('fs', t('Шрифт, px (0 — авто)', 'Шрифт, px (0 — авто)', 'Shrift, px (0 — avto)', 'Font, px (0 — auto)', 'Yazı, px (0 — oto)'), b.fontSizePx ?? _t.fontSizePx, (v) => _setBox((x) => x.copyWith(fontSizePx: v)), max: 200),
                  FilterChip(key: const Key('leBold'), label: Text(t('Жирный', 'Калың', 'Qalin', 'Bold', 'Kalın')), selected: b.bold ?? (_sel == 'price' || _sel == 'variant'), onSelected: (v) => _setBox((x) => x.copyWith(bold: v))),
                  FilterChip(key: const Key('leItalic'), label: Text(t('Курсив', 'Курсив', 'Kursiv', 'Italic', 'İtalik')), selected: b.italic == true, onSelected: (v) => _setBox((x) => x.copyWith(italic: v))),
                ],
              ),
              Wrap(
                spacing: 6,
                children: [
                  for (final (a, label) in [(0, t('Слева', 'Солго', 'Chapga', 'Left', 'Sola')), (1, t('Центр', 'Орто', 'Markaz', 'Center', 'Orta')), (2, t('Справа', 'Оңго', 'O‘ngga', 'Right', 'Sağa'))])
                    ChoiceChip(key: Key('leAlign$a'), label: Text(label), selected: (b.align ?? 1) == a, onSelected: (_) => _setBox((x) => x.copyWith(align: a))),
                ],
              ),
              Wrap(
                spacing: 6,
                children: [
                  for (final r in [0, 90, 180, 270]) ChoiceChip(key: Key('leRot$r'), label: Text('$r°'), selected: b.rotation == r, onSelected: (_) => _setBox((x) => x.copyWith(rotation: r))),
                ],
              ),
              Wrap(
                spacing: 6,
                children: [
                  for (final (f, label) in [('Arial', 'Sans'), ('Times New Roman', 'Serif'), ('Consolas', 'Mono')])
                    ChoiceChip(key: Key('leFont_$f'), label: Text(label), selected: (b.fontFamily ?? _t.fontFamily) == f, onSelected: (_) => _setBox((x) => x.copyWith(fontFamily: f))),
                ],
              ),
            ],
            if (extra != null && (extra.kind == LabelExtraKind.freeText || extra.kind == LabelExtraKind.date))
              Padding(
                padding: const EdgeInsets.only(top: 8),
                child: TextFormField(
                  key: Key('leText_${extra.id}'),
                  initialValue: extra.text ?? '',
                  decoration: InputDecoration(labelText: extra.kind == LabelExtraKind.date ? t('Формат даты (дд.ММ.гггг)', 'Күн форматы (дд.ММ.жжжж)', 'Sana formati (dd.MM.yyyy)', 'Date format (dd.MM.yyyy)', 'Tarih biçimi (dd.MM.yyyy)') : t('Текст', 'Текст', 'Matn', 'Text', 'Metin')),
                  onChanged: (v) => _set(_t.copy(extras: [for (final e in _t.extras) e.id == extra.id ? e.copyWith(text: v) : e])),
                ),
              ),
            if (extra != null)
              Wrap(
                spacing: 8,
                children: [
                  TextButton.icon(key: const Key('leDup'), onPressed: () {
                    final d = LabelMath.duplicate(extra, _t);
                    setState(() => _sel = d.id);
                    _set(_t.copy(extras: [..._t.extras, d]));
                  }, icon: const Icon(Icons.copy_rounded, size: 18), label: Text(t('Дублировать', 'Көчүрүү', 'Nusxalash', 'Duplicate', 'Çoğalt'))),
                  TextButton.icon(key: const Key('leDelEl'), onPressed: () {
                    final id = extra.id;
                    setState(() => _sel = 'name');
                    _set(_t.copy(extras: [for (final e in _t.extras) if (e.id != id) e]));
                  }, icon: const Icon(Icons.delete_outline_rounded, size: 18), label: Text(t('Убрать', 'Алып салуу', 'Olib tashlash', 'Remove', 'Kaldır'))),
                ],
              ),
          ],
        ),
      ),
      FieldLabel(t('Этикетка', 'Этикетка', 'Yorliq', 'Label', 'Etiket')),
      Panel(
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            Wrap(
              spacing: 6,
              runSpacing: 6,
              children: [
                for (final (w, h) in LabelMath.sizes) ChoiceChip(key: Key('leSize${_fmt(w)}x${_fmt(h)}'), label: Text('${_fmt(w)}×${_fmt(h)}'), selected: _t.widthMm == w && _t.heightMm == h, onSelected: (_) => _resizeLabel(w, h)),
              ],
            ),
            const SizedBox(height: 8),
            Wrap(
              spacing: 8,
              runSpacing: 8,
              children: [
                _num('lw', t('Ширина, мм', 'Туурасы, мм', 'Eni, mm', 'Width, mm', 'Genişlik, mm'), _t.widthMm, (v) => _resizeLabel(LabelMath.clampSize(v), _t.heightMm), min: LabelMath.minSizeMm, max: LabelMath.maxSizeMm),
                _num('lh', t('Высота, мм', 'Бийиктиги, мм', 'Balandligi, mm', 'Height, mm', 'Yükseklik, mm'), _t.heightMm, (v) => _resizeLabel(_t.widthMm, LabelMath.clampSize(v)), min: LabelMath.minSizeMm, max: LabelMath.maxSizeMm),
              ],
            ),
            const SizedBox(height: 8),
            Text(t('Привязка к сетке, мм', 'Тор боюнча тууралоо, мм', 'To‘rga bog‘lash, mm', 'Snap to grid, mm', 'Izgaraya hizala, mm'), style: const TextStyle(fontWeight: FontWeight.w600)),
            Wrap(spacing: 6, children: [for (final g in LabelMath.gridSteps) ChoiceChip(key: Key('leGrid$g'), label: Text(g == 0 ? t('нет', 'жок', 'yo‘q', 'off', 'yok') : '$g'), selected: _grid == g, onSelected: (_) => setState(() => _grid = g))]),
            const SizedBox(height: 8),
            Text(t('Штрихкод', 'Штрих-код', 'Shtrix-kod', 'Barcode', 'Barkod'), style: const TextStyle(fontWeight: FontWeight.w600)),
            Wrap(
              spacing: 6,
              children: [
                for (final (f, label) in [(LabelBarcodeFormat.auto, t('Авто', 'Авто', 'Avto', 'Auto', 'Oto')), (LabelBarcodeFormat.ean13, 'EAN-13'), (LabelBarcodeFormat.code128, 'Code 128'), (LabelBarcodeFormat.qr, 'QR')])
                  ChoiceChip(key: Key('leBc${f.index}'), label: Text(label), selected: _t.barcodeFormat == f, onSelected: (_) => _set(_t.copy(barcodeFormat: f))),
              ],
            ),
            SwitchListTile(key: const Key('leDigits'), contentPadding: EdgeInsets.zero, dense: true, title: Text(t('Цифры под штрихкодом', 'Штрих-коддун астындагы цифралар', 'Shtrix-kod ostidagi raqamlar', 'Digits under the barcode', 'Barkod altındaki rakamlar')), value: _t.barcodeShowDigits, onChanged: (v) => _set(_t.copy(barcodeShowDigits: v))),
            SwitchListTile(key: const Key('leFrame'), contentPadding: EdgeInsets.zero, dense: true, title: Text(t('Рамка', 'Алкак', 'Ramka', 'Frame', 'Çerçeve')), value: _t.frame, onChanged: (v) => _set(_t.copy(frame: v))),
            SwitchListTile(key: const Key('leDecimals'), contentPadding: EdgeInsets.zero, dense: true, title: Text(t('Цена без копеек (.00)', 'Баа тыйынсыз (.00)', 'Narx tiyinsiz (.00)', 'Price without cents (.00)', 'Fiyat kuruşsuz (.00)')), value: _t.priceHideDecimals, onChanged: (v) => _set(_t.copy(priceHideDecimals: v))),
            Wrap(
              spacing: 8,
              runSpacing: 8,
              crossAxisAlignment: WrapCrossAlignment.center,
              children: [
                SizedBox(width: 110, child: TextFormField(key: const Key('leCurrency'), initialValue: _t.priceCurrencyText, decoration: InputDecoration(labelText: t('Валюта', 'Валюта', 'Valyuta', 'Currency', 'Para birimi'), isDense: true), onChanged: (v) => _set(_t.copy(priceCurrencyText: v)))),
                for (final (f, label) in [('Arial', 'Sans'), ('Times New Roman', 'Serif'), ('Consolas', 'Mono')]) ChoiceChip(key: Key('leTFont_$f'), label: Text(label), selected: _t.fontFamily == f, onSelected: (_) => _set(_t.copy(fontFamily: f))),
              ],
            ),
          ],
        ),
      ),
      if (canPush)
        Padding(
          padding: const EdgeInsets.only(top: 10),
          child: Align(
            alignment: Alignment.centerLeft,
            child: ValueListenableBuilder<bool>(valueListenable: _busySel, builder: (context, busy, child) => OutlinedButton.icon(key: const Key('lePushAll'), onPressed: busy ? null : _pushAll, icon: const Icon(Icons.cloud_upload_outlined, size: 18), label: Text(t('Сохранить для всех касс', 'Бардык кассалар үчүн сактоо', 'Barcha kassalar uchun saqlash', 'Save for all tills', 'Tüm kasalar için kaydet')))),
          ),
        ),
    ];
  }

  /// Новый размер этикетки: элементы пересчитываются пропорционально и остаются внутри.
  void _resizeLabel(double w, double h) {
    final kx = w / _t.widthMm, ky = h / _t.heightMm;
    LabelBox sc(LabelBox b) => b.copyWith(x: b.x * kx, y: b.y * ky, w: b.w * kx, h: b.h * ky);
    var n = _t.copy(widthMm: w, heightMm: h, boxes: {for (final k in labelBuiltInKeys) k: sc(_t.box(k))}, extras: [for (final e in _t.extras) e.copyWith(box: sc(e.box))]);
    n = n.copy(boxes: {for (final k in labelBuiltInKeys) k: LabelMath.clampInside(n.box(k), n)}, extras: [for (final e in n.extras) e.copyWith(box: LabelMath.clampInside(e.box, n))]);
    _set(n);
  }
}

class _GridPainter extends CustomPainter {
  final double wMm, hMm, step;
  _GridPainter(this.wMm, this.hMm, this.step);

  @override
  void paint(Canvas canvas, Size size) {
    final k = size.width / wMm;
    if (step * k < 6) return;
    final p = Paint()..color = const Color(0x14000000)..strokeWidth = 0.5;
    for (var x = step; x < wMm; x += step) {
      canvas.drawLine(Offset(x * k, 0), Offset(x * k, size.height), p);
    }
    for (var y = step; y < hMm; y += step) {
      canvas.drawLine(Offset(0, y * k), Offset(size.width, y * k), p);
    }
  }

  @override
  bool shouldRepaint(_GridPainter o) => o.step != step || o.wMm != wMm || o.hMm != hMm;
}
