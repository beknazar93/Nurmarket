import 'dart:async';
import 'dart:convert';
import 'dart:io';
import 'dart:typed_data';

import 'package:camera/camera.dart' show ResolutionPreset;
import 'package:dio/dio.dart' show CancelToken;
import 'package:file_picker/file_picker.dart';
import 'package:flutter/foundation.dart' show ValueListenable;
import 'package:flutter/material.dart';
import 'package:flutter/services.dart' show LengthLimitingTextInputFormatter;
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';
import 'package:image_picker/image_picker.dart';
import 'package:mobile_scanner/mobile_scanner.dart';
import 'package:path_provider/path_provider.dart';

import '../../core/ai/cam_aliases.dart';
import '../../core/ai/vision.dart';
import '../../core/catalog/catalog_matcher.dart';
import '../../core/invoice/invoice_parser.dart' show InvoiceParser;
import '../../core/api/api_client.dart';
import '../../core/db/database.dart';
import '../../core/providers.dart';
import '../../core/theme/tokens.dart';
import '../../core/util/ui.dart';
import '../../l10n/app_localizations.dart';
import '../admin/admin_receive.dart';
import '../admin/ai_access_ui.dart';
import '../admin/invoice_import.dart' show InvoiceFileArg;
import '../sale/sale_screen.dart';
import 'code_lookup.dart';
import 'live_shot.dart';
import '../../core/ai/product_refs.dart';
import '../../core/util/audit.dart';
import 'barcode_bind.dart';
import 'invoice_bind.dart';
import 'invoice_group.dart';
import '../../core/units.dart';
import '../stock/receive_units.dart';
import '../stock/unit_picker.dart';

part 'smart_camera_recognize.dart';
part 'smart_camera_match.dart';
part 'smart_camera_model.dart';
part 'smart_camera_cards.dart';

class SmartCameraScreen extends ConsumerStatefulWidget {
  /// Только для проверок без камеры: уже распознанные позиции и режим (2026-10-26, П0).
  @visibleForTesting
  final List<SeenMatch>? debugMatches;
  @visibleForTesting
  final String? debugMode;

  /// 2026-10-27: режим из маршрута (?mode=invoice — «Сфотографировать накладную» из «Загрузить накладную»).
  final String? initialMode;

  /// Только для проверок без системных окон выбора: фото «из галереи» и файл «из файла».
  @visibleForTesting
  final Future<List<CamPicked>> Function()? debugPickImages;
  @visibleForTesting
  final Future<CamPicked?> Function()? debugPickFile;
  const SmartCameraScreen({super.key, this.debugMatches, this.debugMode, this.initialMode, this.debugPickImages, this.debugPickFile});
  @override
  ConsumerState<SmartCameraScreen> createState() => _SmartCameraScreenState();
}

class _SmartCameraScreenState extends ConsumerState<SmartCameraScreen> with _CamCardsMixin {
  @override
  late String _mode = widget.debugMode ?? (const {'shelf', 'invoice', 'labels'}.contains(widget.initialMode) ? widget.initialMode! : 'shelf');
  @override
  late final List<_CamItem> _items = [for (final m in widget.debugMatches ?? const <SeenMatch>[]) _CamItem(m)];
  int _shots = 0;
  @override
  bool _busy = false;

  // 2026-11-20 (владелец: «объединять вкусы в один товар», «Своя команда ИИ»): настройки ИИ для накладной — по аккаунту (таблица
  // settings очищается при смене аккаунта); пары «не объединять» этого экрана
  static const _groupSetting = 'cam.invoice.group';
  static const _commandSetting = 'cam.invoice.command';
  InvoiceAiOptions _ai = const InvoiceAiOptions();
  @override
  final Set<String> _noMerge = {};

  @override
  void initState() {
    super.initState();
    // 2026-10-27: индекс сопоставления строится, пока кассир наводит камеру (на большом каталоге — доли секунды)
    unawaited(CatalogMatcher.warm(ref.read(databaseProvider)));
    unawaited(_loadAi());
  }

  Future<void> _loadAi() async {
    try {
      final db = ref.read(databaseProvider);
      final g = await db.getSetting(_groupSetting);
      final c = await db.getSetting(_commandSetting);
      if (mounted) setState(() => _ai = InvoiceAiOptions(group: g != '0', command: c ?? ''));
    } catch (_) {
      // настройки не прочитались — значения по умолчанию
    }
  }

  Future<void> _saveAi(InvoiceAiOptions o) async {
    setState(() => _ai = o);
    try {
      final db = ref.read(databaseProvider);
      await db.setSetting(_groupSetting, o.group ? '1' : '0');
      await db.setSetting(_commandSetting, o.command);
    } catch (_) {
      // не записалось — работает до закрытия экрана
    }
  }

  /// Окно «Команда ИИ для накладной»: переключатель «Объединять вкусы и варианты в один товар» и «Своя команда ИИ».
  Future<void> _aiSheet() async {
    final l = context.l;
    final ctrl = TextEditingController(text: _ai.command);
    await showModalBottomSheet<void>(
      context: context,
      isScrollControlled: true,
      showDragHandle: true,
      builder: (c) => StatefulBuilder(
        builder: (c, setSheet) => Padding(
          padding: EdgeInsets.fromLTRB(16, 0, 16, 16 + MediaQuery.viewInsetsOf(c).bottom),
          child: SingleChildScrollView(
            child: Column(
              mainAxisSize: MainAxisSize.min,
              crossAxisAlignment: CrossAxisAlignment.stretch,
              children: [
                Text(l.camAiSheetTitle, style: const TextStyle(fontSize: 18, fontWeight: FontWeight.w800)),
                const SizedBox(height: 8),
                SwitchListTile(
                  key: const Key('cam_group_switch'),
                  contentPadding: EdgeInsets.zero,
                  value: _ai.group,
                  title: Text(l.camGroupToggle),
                  onChanged: (v) {
                    unawaited(_saveAi(InvoiceAiOptions(group: v, command: ctrl.text)));
                    setSheet(() {});
                  },
                ),
                TextField(
                  key: const Key('cam_ai_command'),
                  controller: ctrl,
                  maxLines: 2,
                  inputFormatters: [LengthLimitingTextInputFormatter(300)], // счётчик «0/300» в узком окне не помещался рядом с подсказкой
                  onChanged: (v) => unawaited(_saveAi(InvoiceAiOptions(group: _ai.group, command: v))),
                  decoration: InputDecoration(labelText: l.camAiCommand, hintText: l.camAiCommandHint, helperText: l.camAiNote, helperMaxLines: 2),
                ),
                const SizedBox(height: 8),
                Wrap(
                  alignment: WrapAlignment.spaceBetween,
                  crossAxisAlignment: WrapCrossAlignment.center,
                  runSpacing: 8,
                  children: [
                    TextButton(
                      key: const Key('cam_ai_reset'),
                      style: TextButton.styleFrom(minimumSize: const Size(48, 48)),
                      onPressed: () {
                        ctrl.clear();
                        unawaited(_saveAi(const InvoiceAiOptions()));
                        setSheet(() {});
                      },
                      child: Text(l.camAiReset),
                    ),
                    FilledButton(style: FilledButton.styleFrom(minimumSize: const Size(48, 48)), onPressed: () => Navigator.pop(c), child: Text(l.done)),
                  ],
                ),
              ],
            ),
          ),
        ),
      ),
    );
    // ctrl не освобождаем сразу: поле ещё живо, пока окно уезжает (dispose здесь ронял анимацию закрытия)
  }

  /// Кнопка «Команда ИИ» в шапке (только накладная).
  List<Widget> _aiActions() {
    if (_mode != 'invoice') return const [];
    return [
      IconButton(
        key: const Key('cam_ai_opts'),
        tooltip: context.l.camAiCommand,
        style: IconButton.styleFrom(minimumSize: const Size(48, 48)),
        onPressed: _aiSheet,
        icon: Icon(Icons.tune_rounded, color: _ai.command.isNotEmpty || !_ai.group ? context.pal.action : null),
      ),
    ];
  }

  // 2026-10-26 (П0): защита от двойного нажатия (ставится синхронно, до первого await), всего проведено за эту загрузку
  // и итог последней попытки («проведено N из M…»), который остаётся на экране.
  bool _posting = false;
  int _postedTotal = 0;
  String? _summary;

  Future<void> _shoot() async {
    while (true) {
      RecognizeEscape? esc;
      final found = await photoAndRecognize(context, ref, _mode, onEscape: (e) => esc = e, ai: _mode == 'invoice' ? _ai : null);
      if (!mounted) return;
      // 2026-11-20: окно ожидания накладной через 20 с — «Сфотографировать ближе» (камера снова) и «Ввести вручную» (обычная приёмка)
      if (esc == RecognizeEscape.retake) continue;
      if (esc == RecognizeEscape.manual) {
        await context.push('/admin/receive');
        return;
      }
      if (found == null) return;
      _addMatches(found);
      return;
    }
  }

  // ------------------------------------------------------------------ штрихкод строки накладной (2026-11-20)

  /// Строке накладной нужен штрихкод: у товара каталога его нет, у нового нет ни своего (с верной контрольной цифрой), ни привязанного.
  /// У карточки-группы коды — у вариантов ([_needsVarCode]).
  @override
  bool _needsCode(_CamItem x) =>
      _mode == 'invoice' && !x.isGroup && rowNeedsCode(product: x.product, seenCodeValid: VisionService.validEan(x.seen.seen.barcode), boundCode: x.boundCode);

  bool _needsVarCode(_Var v) => _mode == 'invoice' && v.code.isEmpty;

  /// Все строки и варианты, которым нужен штрихкод (для «Привязать по очереди»).
  @override
  List<_Target> _needTargets() {
    final out = <_Target>[];
    for (final x in _items) {
      if (x.isGroup) {
        for (final v in x.vars) {
          if (_needsVarCode(v)) out.add((x: x, v: v));
        }
      } else if (_needsCode(x)) {
        out.add((x: x, v: null));
      }
    }
    return out;
  }

  @override
  String _variantName(_CamItem x, _Var v) => '${x.name.text.trim().isEmpty ? (x.product?.name ?? '') : x.name.text.trim()} · ${v.label.isEmpty ? context.l.camVariantPlain : v.label}';

  /// Название другой строки (или варианта) накладной, у которой уже этот код (привязанный сканером, прочитанный ИИ или записанный у её товара).
  String? _draftOwner(String code, _Target t) {
    final key = sameCodeKey(code);
    for (final o in _items) {
      if (o.isGroup) {
        for (final ov in o.vars) {
          if (identical(o, t.x) && identical(ov, t.v)) continue;
          if (ov.code.isNotEmpty && sameCodeKey(ov.code) == key) return _variantName(o, ov);
        }
        continue;
      }
      if (identical(o, t.x)) continue;
      final codes = [
        ?o.boundCode,
        if (o.product == null && VisionService.validEan(o.seen.seen.barcode)) o.seen.seen.barcode,
      ];
      if (codes.any((c) => sameCodeKey(c) == key)) return o.product?.name ?? o.name.text.trim();
    }
    return null;
  }

  /// Сканер штрихкода для [rows] по очереди (одна строка — по нажатию на неё, все без кода — по кнопке «Привязать по очереди»).
  @override
  Future<void> _bind(List<_Target> rows) async {
    if (rows.isEmpty || _busy) return;
    final l = context.l;
    var linked = 0;
    await CameraGate.idle(); // сканер включаем, только когда умная камера отпустила камеру
    if (!mounted) return;
    await BarcodeBindPage.openRows(
      context,
      rows: [for (final t in rows) t.v == null ? BindRow(t.x.product?.name ?? t.x.name.text.trim(), t.x.product?.id) : BindRow(_variantName(t.x, t.v!))],
      draftOwner: (code, i) => _draftOwner(code, rows[i]),
      onRowDone: (i, r) async {
        if (await _applyBind(rows[i], r)) linked++;
      },
    );
    if (!mounted) return;
    setState(() {});
    if (linked > 0) toast(context, l.camBindDone(linked));
  }

  /// Итог сканера по строке: код привязан или выбран товар каталога, у которого этот код уже есть.
  Future<bool> _applyBind(_Target t, BindResult r) async {
    final x = t.x;
    final owner = r.useOwner;
    if (t.v != null) {
      // вариант карточки-группы: код записывается при загрузке (основной или дополнительный с названием варианта); код уже у товара
      // каталога — группа становится этим товаром, если своего товара у неё ещё нет
      if (owner != null) {
        if (x.product == null && !camLineLocked(x.line) && mounted) setState(() => x.product = owner);
        return owner.id == x.product?.id;
      }
      final c = r.code;
      if (c == null || c.isEmpty) return false;
      if (mounted) setState(() => t.v!.boundCode = c);
      return true;
    }
    if (owner != null) {
      if (camLineLocked(x.line)) {
        if (mounted) toast(context, context.l.smartRowLocked, error: true);
        return false;
      }
      if (mounted) setState(() => x.product = owner);
      _learn(x, owner); // «это он» — как выбор варианта «Это «…»?»: в следующий раз название узнаётся сразу
      return true;
    }
    final code = r.code;
    if (code == null || code.isEmpty) return false;
    final p = x.product;
    if (p != null) {
      // существующий товар: код — в очередь (основным или дополнительным), товар на телефоне получает его сразу
      await ref.read(stockRepoProvider).queueBarcodeBind(p, code);
      final fresh = await ref.read(databaseProvider).productById(p.id);
      if (fresh != null) x.product = fresh;
    }
    if (mounted) setState(() => x.boundCode = code);
    return true;
  }

  /// Результат распознавания (снимок, фото из галереи, PDF) → позиции экрана; тот же товар — к количеству.
  void _addMatches(List<SeenMatch> found) {
    if (found.isEmpty) toast(context, context.l.recognizedNone, error: true);
    setState(() {
      _shots++;
      for (final m in found) {
        final same = m.picked == null ? null : _items.where((x) => x.product?.id == m.picked!.id).firstOrNull;
        if (same != null) {
          if (same.isGroup || m.seen.variants.isNotEmpty) {
            _absorb(same, m.seen); // 2026-11-20: вкусы того же товара с другой страницы накладной — в ту же карточку
          } else {
            same.qty += m.seen.amount;
          }
        } else {
          _items.add(_CamItem(m));
        }
      }
    });
  }

  /// 2026-10-27 (владелец: «в накладной добавь выбор из галереи»): одно или несколько фото накладной из галереи (страницы).
  /// 2026-10-27 (владелец: «не только из камеры, но и из галереи»): то же для «Полки» и «Этикеток» — фото из галереи
  /// идёт в тот же разбор, что и живой снимок текущего режима.
  Future<void> _fromGallery() async {
    if (_busy) return;
    final l = context.l;
    final pick = widget.debugPickImages ?? _pickImages;
    final mode = _mode; // режим на момент выбора: пока идёт разбор, вкладку могут переключить
    List<CamPicked> files;
    try {
      files = await pick();
    } catch (_) {
      if (mounted) toast(context, l.camFileReadFail, error: true);
      return;
    }
    if (files.isEmpty || !mounted) return;
    if (!await ensureAiKey(context, ref) || !mounted) return;
    for (var i = 0; i < files.length; i++) {
      final f = files[i];
      if (f.bytes.length > camMaxAiBytes) {
        toast(context, l.camFileTooBig, error: true);
        continue;
      }
      final found = await recognizeBytes(context, ref, f.bytes, mode, mime: f.mime, page: i + 1, pages: files.length, ai: mode == 'invoice' ? _ai : null);
      if (found == null || !mounted) return;
      _addMatches(found);
    }
  }

  /// «Из файла»: таблица (xlsx/csv/xml/txt/tsv) — в экран «Загрузить накладную»; PDF и фото — в ИИ.
  Future<void> _fromFile() async {
    if (_busy) return;
    final l = context.l;
    CamPicked? f;
    try {
      f = await (widget.debugPickFile ?? _pickFile)();
    } catch (_) {
      if (mounted) toast(context, l.camFileReadFail, error: true);
      return;
    }
    if (f == null || !mounted) return;
    if (f.tooBig) {
      toast(context, camFileRoute(f.name) == CamFileRoute.table ? l.invErrTooBig : l.camFileTooBig, error: true);
      return;
    }
    switch (camFileRoute(f.name)) {
      case CamFileRoute.table:
        if (!(ref.read(apiProvider).session?.canRoute('/admin/invoice') ?? false)) {
          toast(context, l.camFileNoProcure, error: true);
          return;
        }
        if (f.bytes.length > InvoiceParser.maxBytes) {
          toast(context, l.invErrTooBig, error: true);
          return;
        }
        await context.push('/admin/invoice', extra: InvoiceFileArg(f.bytes, f.name));
      case CamFileRoute.ai:
        if (f.bytes.length > camMaxAiBytes) {
          toast(context, l.camFileTooBig, error: true);
          return;
        }
        if (!await ensureAiKey(context, ref) || !mounted) return;
        final found = await recognizeBytes(context, ref, f.bytes, 'invoice', mime: camMimeOf(f.name), ai: _ai);
        if (found == null || !mounted) return;
        _addMatches(found);
      case CamFileRoute.oldExcel:
        toast(context, l.invErrXls, error: true);
      case CamFileRoute.unsupported:
        toast(context, l.camFileBadType, error: true);
    }
  }

  /// Кассир выбрал «Это «…»?» — запоминаем, как ИИ называл упаковку: в следующий раз товар узнаётся сразу (оценка 1,0).
  /// Алиас общий для компании, если хватает прав записи; иначе остаётся на этом телефоне ([CamAliases]).
  @override
  void _learn(_CamItem x, Product p) {
    // 2026-10-27 (ревью М-3): выбор другого варианта отменяет прежнее запоминание этой позиции
    if (x.learnedId != null && x.learnedId != p.id) _unlearn(x);
    final names = {x.seen.seen.title, x.seen.seen.titleRu}.where((t) => t.trim().length >= 3);
    final db = ref.read(databaseProvider);
    final api = ref.read(apiProvider);
    x.learnedId = p.id;
    x.learned = [for (final n in names) CamAliases.normalize(n)];
    for (final n in names) {
      CamAliases.add(db, api, p.id, n).then((_) {}, onError: (_) {});
    }
  }

  /// 2026-10-27 (ревью М-3): забыть названия, запомненные в этой позиции (отметка «удалено» уходит и на сервер).
  void _unlearn(_CamItem x) {
    final id = x.learnedId;
    if (id == null) return;
    final db = ref.read(databaseProvider);
    final api = ref.read(apiProvider);
    for (final n in x.learned) {
      CamAliases.remove(db, api, id, text: n).then((_) {}, onError: (_) {});
    }
    x.learnedId = null;
    x.learned = [];
  }

  /// 2026-10-27 (ревью М-3): «Не тот товар» — позиция возвращается к вариантам, а названия, по которым товар был выбран
  /// (запомненные ранее или сейчас), забываются: ошибка не закрепляется для всей компании.
  @override
  void _notThis(_CamItem x) {
    final p = x.product;
    if (p == null) return;
    if (camLineLocked(x.line)) {
      toast(context, context.l.smartRowLocked, error: true);
      return;
    }
    final db = ref.read(databaseProvider);
    final api = ref.read(apiProvider);
    for (final n in {x.seen.seen.title, x.seen.seen.titleRu, ...x.learned}) {
      if (n.trim().length < 3) continue;
      final norm = CamAliases.normalize(n);
      if ((CamAliases.current[p.id] ?? const <String>[]).contains(norm)) {
        CamAliases.remove(db, api, p.id, text: norm).then((_) {}, onError: (_) {});
      }
    }
    setState(() {
      x.rejected.add(p.id);
      x.product = null;
      x.learnedId = null;
      x.learned = [];
      x.boundCode = null; // код остался у отвергнутого товара (запись в очереди) — новому товару его не отдаём
    });
    toast(context, context.l.camNotThisDone);
  }

  /// Запомненные названия товара [p] — по одному можно удалить (правка запомненного).
  @override
  Widget _aliasChips(Product p) {
    final names = CamAliases.current[p.id] ?? const <String>[];
    if (names.isEmpty) return const SizedBox.shrink();
    final pal = context.pal;
    final db = ref.read(databaseProvider);
    final api = ref.read(apiProvider);
    return Padding(
      padding: const EdgeInsets.only(top: 6),
      child: Wrap(
        spacing: 6,
        runSpacing: 4,
        crossAxisAlignment: WrapCrossAlignment.center,
        children: [
          Text(context.l.camAliasesTitle, style: TextStyle(color: pal.textSoft, fontSize: 12)),
          for (final n in names)
            InputChip(
              key: ValueKey('alias_${p.id}_$n'),
              label: Text(n, style: const TextStyle(fontSize: 12)),
              onDeleted: () {
                CamAliases.remove(db, api, p.id, text: n).then((_) {}, onError: (_) {});
                setState(() {});
              },
              deleteButtonTooltipMessage: context.l.camAliasForget,
            ),
        ],
      ),
    );
  }

  static double _autoPrice(double cost) => cost <= 0 ? 0 : ((cost * 1.3 / 5).ceil() * 5).toDouble();

  /// 2026-10-26 (П0, Б1): строка прихода позиции — один объект до успеха ([camSyncLine]); раньше `_lines()` строил новые
  /// при каждом нажатии. Цена нового: введённая или «+30 %, до 5 сом».
  ReceiveLine _lineOf(_CamItem x) {
    final cost = parseNum(x.cost.text) ?? 0;
    // 2026-11-20 (владелец: «Асу» и «Асу клубника» — один товар): у группы код первого варианта с кодом — основной, остальные —
    // дополнительные штрихкоды с названием варианта (как «Доп. штрихкоды» карточки товара); в приход идёт сумма вариантов
    final coded = x.isGroup ? [for (final v in x.vars) if (v.code.isNotEmpty) v] : const <_Var>[];
    final mainCode = coded.isEmpty ? '' : coded.first.code;
    final alt = <Map<String, Object>>[];
    for (final v in coded.skip(1)) {
      if (sameCodeKey(v.code) != sameCodeKey(mainCode) && !alt.any((a) => sameCodeKey('${a['barcode']}') == sameCodeKey(v.code))) {
        alt.add(altBarcodeBody(v.code, name: v.label));
      }
    }
    final l = context.l;
    return x.line = camSyncLine(
      x.line,
      product: x.product,
      name: x.product?.name ?? x.name.text.trim(),
      // штрихкод от ИИ — только с верной контрольной цифрой (ИИ мог его выдумать); привязанный сканером — как есть
      barcode: x.product != null
          ? ''
          : x.isGroup
          ? mainCode
          : (x.boundCode ?? (VisionService.validEan(x.seen.seen.barcode) ? x.seen.seen.barcode : '')),
      qty: x.qty,
      cost: cost,
      price: parseNum(x.price.text) ?? _autoPrice(cost),
      unit: x.unit,
      alt: x.product != null ? const [] : alt,
      brand: x.seen.seen.brand, // 2026-11-21: create-manual сам создаёт бренд по brand_name
      note: x.isGroup ? [for (final v in x.vars) '${v.label.isEmpty ? l.camVariantPlain : v.label} ${qtyText(v.qty)}'].join(', ') : '',
    );
  }

  /// Коды вариантов существующего товара (новый вкус «Асу» → дополнительный штрихкод с названием варианта) — в очередь товара. Вызывается
  /// при загрузке и при переходе в приёмку; у нового товара коды едут в его создании ([_lineOf]).
  Future<void> _commitVariantCodes() async {
    final repo = ref.read(stockRepoProvider);
    for (final x in _items) {
      final p = x.product;
      if (p == null || !x.isGroup) continue;
      for (final v in x.vars) {
        if (v.code.isEmpty) continue;
        try {
          await repo.queueBarcodeBind(p, v.code, name: v.label);
        } catch (_) {
          // код не записался — приход всё равно проводится, код можно привязать позже
        }
      }
    }
  }

  /// Строки к проведению: позиции с количеством, у новых — название и цена продажи.
  List<(_CamItem, ReceiveLine)> _ready() => [
    for (final x in _items.where((x) => x.qty > 0))
      if (_lineOf(x) case final l when l.name.isNotEmpty && (!l.isNew || l.price > 0)) (x, l),
  ];

  Future<void> _upload() async {
    // двойное нажатие: флаг ставится до первого await (диалог полки, проверка связи, сам запрос)
    if (_posting || _busy) return;
    _posting = true;
    final l = context.l;
    var started = false;
    try {
      final pairs = _ready();
      if (pairs.isEmpty) return;
      // 2026-10-22 (аудит У-7): снимок полки — то, что уже стоит на полке, а не поставка: прибавлять к остатку только по
      // явному «Да» (иначе остаток удваивался)
      if (_mode == 'shelf' && await _askYes(context, l.shelfAddAsk) != true) return;
      if (!mounted) return;
      final repo = ref.read(adminReceiveRepoProvider);
      setState(() => _busy = true);
      started = true;
      // 2026-10-26 (П0): без связи не проводим ничего — список остаётся на экране как черновик
      if (!await camReachable(repo.api)) {
        if (mounted) {
          setState(() => _summary = l.smartNoLink);
          toast(context, l.smartNoLink, error: true);
        }
        return;
      }
      if (await camHasPendingReceipt(ref.read(databaseProvider))) {
        if (mounted) {
          setState(() => _summary = l.smartPendingReceipt);
          toast(context, l.smartPendingReceipt, error: true);
        }
        return;
      }
      await _commitVariantCodes();
      var errors = <String>[];
      String? fatal;
      try {
        errors = (await repo.post([for (final p in pairs) p.$2], null, false, l10n: l)).$2;
      } on ApiException catch (e) {
        fatal = e.message;
      } catch (e) {
        fatal = e.toString();
      }
      // синхронизация каталога не должна заслонять итог (раньше её ошибка прятала результат проведения)
      try {
        await ref.read(catalogRepoProvider).sync();
      } catch (_) {}
      if (!mounted) return;
      final doneNow = pairs.where((p) => p.$2.posted).length;
      // на сервере остаток один на товар — разбивку по вариантам сохраняем в журнале аудита телефона
      for (final p in pairs.where((p) => p.$2.posted && p.$2.note.isNotEmpty)) {
        unawaited(Audit.log('receive', 'Накладная, варианты: ${p.$2.name} — ${p.$2.note}'));
      }
      final left = pairs.length - doneNow;
      _postedTotal += doneNow;
      // причина отказа — к своей позиции (текст ошибки начинается с названия: «Название: причина»)
      final pool = [...errors];
      for (final (x, line) in pairs) {
        x.error = null;
        if (line.posted) continue;
        final i = pool.indexWhere((e) => e.startsWith('${line.name}: '));
        if (i >= 0) x.error = pool.removeAt(i).substring(line.name.length + 2);
      }
      final allDone = left == 0 && fatal == null;
      final total = _postedTotal + left;
      setState(() {
        _items.removeWhere((x) => x.line?.posted == true);
        _summary = allDone ? null : l.smartPartial(_postedTotal, total, left);
      });
      if (allDone) {
        toast(context, l.smartUploaded(_postedTotal));
        _postedTotal = 0;
        unawaited(Navigator.of(context).maybePop());
      } else {
        final why = [?fatal, ...errors].take(2).join('; ');
        toast(context, '${l.smartPartial(_postedTotal, total, left)}${why.isEmpty ? '' : '\n$why'}', error: true);
      }
    } finally {
      _posting = false;
      if (started && mounted) setState(() => _busy = false);
    }
  }

  /// «В приёмку с поставщиком»: те же объекты строк (приёмка с поставщиком отметит их проведёнными).
  Future<void> _toReceive() async {
    final l = context.l;
    await _commitVariantCodes();
    if (!mounted) return;
    final lines = [for (final x in _items.where((x) => x.qty > 0)) _lineOf(x)];
    // запись остатка без ответа (путь «на склад») могла дойти — приход поставщику прибавил бы второй раз
    if (lines.any((x) => x.pendingTarget != null)) {
      toast(context, l.smartPendingStock, error: true);
      return;
    }
    final done = await context.push<bool>('/admin/receive', extra: lines);
    if (!mounted) return;
    setState(() => _items.removeWhere((x) => x.line?.posted == true));
    if (done == true && mounted) Navigator.of(context).maybePop();
  }


  @override
  Widget build(BuildContext context) {
    final l = context.l;
    final pal = context.pal;
    final known = _items.where((x) => x.product != null).toList();
    final fresh = _items.where((x) => x.product == null).toList();
    final count = _items.where((x) => x.qty > 0).length;
    return Scaffold(
      appBar: ScreenTitle(l.smartCam, subtitle: _shots > 0 ? l.smartShots(_shots) : null, actions: [..._aiActions(), ..._bindActions()]),
      body: ListView(
        padding: const EdgeInsets.fromLTRB(16, 4, 16, 140),
        children: [
          _modeTabs(l),
          const SizedBox(height: 12),
          // большая «кнопка-видоискатель»: снимок системной камерой
          InkWell(
            onTap: _busy ? null : _shoot,
            borderRadius: BorderRadius.circular(22),
            child: Container(
              height: _items.isEmpty ? 220 : 120,
              decoration: BoxDecoration(
                color: T.navy,
                borderRadius: BorderRadius.circular(22),
                border: Border.all(color: T.accent.withValues(alpha: .6), width: 2),
              ),
              child: Stack(
                children: [
                  for (final (a, b) in [(Alignment.topLeft, 0.0), (Alignment.topRight, 1.0), (Alignment.bottomLeft, 2.0), (Alignment.bottomRight, 3.0)])
                    Align(
                      alignment: a,
                      child: Padding(
                        padding: const EdgeInsets.all(14),
                        child: Transform.rotate(
                          angle: b * 1.5708,
                          child: const Icon(Icons.crop_free_rounded, color: T.accent, size: 22),
                        ),
                      ),
                    ),
                  Center(
                    child: Column(
                      mainAxisSize: MainAxisSize.min,
                      children: [
                        Container(
                          width: 64,
                          height: 64,
                          decoration: const BoxDecoration(color: T.accent, shape: BoxShape.circle),
                          child: const Icon(Icons.photo_camera_rounded, color: T.navy, size: 32),
                        ),
                        const SizedBox(height: 8),
                        Text(
                          _items.isEmpty ? l.takePhoto : l.morePhoto,
                          style: const TextStyle(color: Colors.white, fontWeight: FontWeight.w800),
                        ),
                        if (_items.isEmpty)
                          Padding(
                            padding: const EdgeInsets.fromLTRB(24, 4, 24, 0),
                            child: Text(
                              l.smartHint,
                              textAlign: TextAlign.center,
                              style: const TextStyle(color: Color(0xFFC7D2DB), fontSize: 12),
                            ),
                          ),
                      ],
                    ),
                  ),
                ],
              ),
            ),
          ),
          // 2026-10-27 (владелец: «в накладной добавь выбор из галереи и из файла»; «не только из камеры, но и из галереи»):
          // «Из галереи» — во всех режимах (сразу под зоной снимка, в прокручиваемом списке), «Из файла» (PDF, Excel, CSV, XML) — только в накладной
          const SizedBox(height: 10),
          Row(
            children: [
              Expanded(
                child: OutlinedButton.icon(
                  key: const Key('cam_gallery'),
                  style: OutlinedButton.styleFrom(minimumSize: const Size.fromHeight(52)),
                  onPressed: _busy ? null : _fromGallery,
                  icon: const Icon(Icons.photo_library_outlined),
                  label: Text(l.camFromGallery, maxLines: 1, overflow: TextOverflow.ellipsis),
                ),
              ),
              if (_mode == 'invoice') ...[
                const SizedBox(width: 10),
                Expanded(
                  child: OutlinedButton.icon(
                    key: const Key('cam_file'),
                    style: OutlinedButton.styleFrom(minimumSize: const Size.fromHeight(52)),
                    onPressed: _busy ? null : _fromFile,
                    icon: const Icon(Icons.attach_file_rounded),
                    label: Text(l.camFromFile, maxLines: 1, overflow: TextOverflow.ellipsis),
                  ),
                ),
              ],
            ],
          ),
          if (_mode == 'invoice')
            Padding(
              padding: const EdgeInsets.only(top: 6),
              child: Text(l.camInvoiceSrcHint, style: TextStyle(color: pal.textSoft, fontSize: 12)),
            ),
          if (_summary != null)
            Padding(
              padding: const EdgeInsets.only(top: 12),
              child: Container(
                padding: const EdgeInsets.all(12),
                decoration: BoxDecoration(color: T.warn.withValues(alpha: .14), borderRadius: BorderRadius.circular(12), border: Border.all(color: T.warn)),
                child: Text(_summary!, style: const TextStyle(fontWeight: FontWeight.w700)),
              ),
            ),
          ..._conflictBanners(),
          _groupSummary(),
          if (known.isNotEmpty) ...[
            FieldLabel(l.seenInBase(known.length)),
            for (final x in known) Padding(padding: const EdgeInsets.only(bottom: 6), child: _knownCard(x)),
          ],
          if (fresh.isNotEmpty) ...[
            FieldLabel(l.seenNew(fresh.length)),
            Text(l.smartPriceRule, style: TextStyle(color: pal.textSoft, fontSize: 12)),
            const SizedBox(height: 4),
            for (final x in fresh) Padding(padding: const EdgeInsets.only(bottom: 6), child: _newCard(x)),
          ],
        ],
      ),
      bottomNavigationBar: _items.isEmpty
          ? null
          : SafeArea(
              child: Padding(
                padding: const EdgeInsets.fromLTRB(16, 8, 16, 12),
                child: Column(
                  mainAxisSize: MainAxisSize.min,
                  crossAxisAlignment: CrossAxisAlignment.stretch,
                  children: [
                    // 2026-10-26 (П0, Б2): накладная «прямо на склад» без поставщика — только с правом «Закупки»
                    if (_mode != 'invoice' || (ref.read(apiProvider).session?.canProcure ?? false)) ...[
                      FilledButton(
                        style: FilledButton.styleFrom(minimumSize: const Size.fromHeight(54)),
                        onPressed: _busy || count == 0 ? null : _upload,
                        child: _busy ? const SizedBox(width: 22, height: 22, child: CircularProgressIndicator(strokeWidth: 2.5)) : Text(l.smartUpload(count)),
                      ),
                      const SizedBox(height: 6),
                    ],
                    OutlinedButton(
                      onPressed: _busy ? null : _toReceive,
                      child: Text(l.smartToReceive),
                    ),
                  ],
                ),
              ),
            ),
    );
  }
}
