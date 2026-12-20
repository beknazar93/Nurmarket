// 2026-12-19 (аудит 19.12, оптимизация): карточки позиций, количество, коды, объединение/разделение, вкладки режимов экрана «Умная камера».
// Вынесено из _SmartCameraScreenState без изменения кода: миксин в той же библиотеке (part of), поля и методы состояния заявлены ниже абстрактно.
part of 'smart_camera.dart';

mixin _CamCardsMixin on ConsumerState<SmartCameraScreen> {
  // ---- что берётся из _SmartCameraScreenState ----
  String get _mode;
  set _mode(String v);
  List<_CamItem> get _items;
  bool get _busy;
  Set<String> get _noMerge;
  Future<void> _bind(List<_Target> rows);
  bool _needsCode(_CamItem x);
  List<_Target> _needTargets();
  String _variantName(_CamItem x, _Var v);
  void _learn(_CamItem x, Product p);
  void _notThis(_CamItem x);
  Widget _aliasChips(Product p);
  // ---- перенесённые методы ----
  /// Подпись состояния строки: отказ сервера / нет ответа (повтор безопасен).
  Widget _rowStatus(_CamItem x) {
    final l = context.l;
    final st = camRowState(x.line, x.error);
    if (st != CamRowState.rejected && st != CamRowState.unknown) return const SizedBox.shrink();
    final text = st == CamRowState.rejected
        ? l.smartRowRejected(x.error!)
        : '${l.smartRowUnknown}${x.error == null ? '' : '\n${x.error}'}';
    return Padding(
      padding: const EdgeInsets.only(top: 6),
      child: Text(text, style: TextStyle(color: st == CamRowState.rejected ? context.pal.danger : context.pal.warn, fontSize: 12.5, fontWeight: FontWeight.w700)),
    );
  }

  void _syncQty(_CamItem x) => x.qty = x.vars.fold<double>(0, (a, v) => a + v.qty);

  Future<void> _editQty(_CamItem x, {_Var? variant}) async {
    final v = await askNumber(context, title: variant == null ? (x.product?.name ?? x.name.text) : _variantName(x, variant), initial: variant?.qty ?? x.qty, kind: NumKind.qty, suffix: x.unitCode);
    if (v == null || !mounted) return;
    // 2026-11-08: дробное число — только там, где единица это допускает (л, кг, м…); у «шт» — целое
    final bad = qtyErrorText(context.l, x.unitCode, v);
    if (bad != null) {
      if (context.mounted) toast(context, bad, error: true);
      return;
    }
    setState(() {
      if (variant != null) {
        variant.qty = v.clamp(0, 99999).toDouble();
        _syncQty(x);
      } else {
        x.qty = v.clamp(0, 99999).toDouble();
      }
    });
  }

  Widget _qtyRow(_CamItem x, {_Var? variant}) {
    final pal = context.pal;
    final cur = variant?.qty ?? x.qty;
    void change(double n) => setState(() {
      if (variant != null) {
        variant.qty = n.clamp(0, 99999).toDouble();
        _syncQty(x);
      } else {
        x.qty = n.clamp(0, 99999).toDouble();
      }
    });
    return Row(
      mainAxisSize: MainAxisSize.min,
      children: [
        IconButton.outlined(onPressed: () => change(cur - 1), icon: const Icon(Icons.remove)),
        InkWell(
          onTap: () => _editQty(x, variant: variant),
          borderRadius: BorderRadius.circular(10),
          child: Container(
            constraints: const BoxConstraints(minWidth: 56),
            height: 40,
            alignment: Alignment.center,
            padding: const EdgeInsets.symmetric(horizontal: 8),
            margin: const EdgeInsets.symmetric(horizontal: 4),
            decoration: BoxDecoration(color: pal.window, borderRadius: BorderRadius.circular(10)),
            // 2026-11-08: число с единицей («10 л»), а не голое «10» — иначе литры выглядят штуками
            child: Text(qtyWithUnit(cur, x.unitCode), style: const TextStyle(fontWeight: FontWeight.w800, fontSize: 16)),
          ),
        ),
        IconButton.filled(
          style: IconButton.styleFrom(backgroundColor: pal.action),
          onPressed: () => change(cur + 1),
          icon: Icon(Icons.add, color: pal.onAction),
        ),
      ],
    );
  }

  /// 2026-11-20: нет штрихкода — заметная кнопка «Отсканировать штрихкод»; привязан — «Штрихкод … ✓» (нажатие — сканировать заново).
  Widget _codeBlock(_CamItem x) {
    if (_mode != 'invoice') return const SizedBox.shrink();
    final l = context.l;
    final pal = context.pal;
    final bound = x.boundCode;
    if (bound != null) {
      return Padding(
        padding: const EdgeInsets.only(top: 6),
        child: InkWell(
          key: ValueKey('camCode_${x.hashCode}'),
          onTap: camLineLocked(x.line) ? null : () => _bind([(x: x, v: null)]),
          borderRadius: BorderRadius.circular(10),
          child: ConstrainedBox(
            constraints: const BoxConstraints(minHeight: 48),
            child: Row(
              children: [
                Icon(Icons.check_circle_rounded, color: pal.success, size: 20),
                const SizedBox(width: 8),
                Expanded(child: Text(l.camCodeBound(bound), style: TextStyle(color: pal.success, fontWeight: FontWeight.w700))),
              ],
            ),
          ),
        ),
      );
    }
    if (!_needsCode(x)) return const SizedBox.shrink();
    return Padding(
      padding: const EdgeInsets.only(top: 6),
      child: OutlinedButton.icon(
        key: ValueKey('camBind_${x.hashCode}'),
        style: OutlinedButton.styleFrom(minimumSize: const Size.fromHeight(48), alignment: Alignment.centerLeft, foregroundColor: pal.warn, side: BorderSide(color: pal.warn)),
        onPressed: camLineLocked(x.line) ? null : () => _bind([(x: x, v: null)]),
        icon: const Icon(Icons.qr_code_scanner_rounded, size: 20),
        label: Text('${l.camNoCode} · ${l.camBindBtn}', maxLines: 2, overflow: TextOverflow.ellipsis),
      ),
    );
  }

  /// «Привязать по очереди» — кнопка в шапке (список не сдвигает): значок сканера и число строк без штрихкода.
  List<Widget> _bindActions() {
    final need = _needTargets();
    if (need.isEmpty) return const [];
    final l = context.l;
    return [
      Padding(
        padding: const EdgeInsets.only(left: 4),
        child: Badge(
          label: Text('${need.length}', key: const Key('cam_bind_badge')),
          child: IconButton.filledTonal(
            key: const Key('cam_bind_queue'),
            tooltip: '${l.camBindQueueBanner(need.length)} · ${l.camBindQueueBtn}',
            style: IconButton.styleFrom(minimumSize: const Size(48, 48)),
            onPressed: _busy ? null : () => _bind(need),
            icon: const Icon(Icons.qr_code_scanner_rounded),
          ),
        ),
      ),
    ];
  }

  // ------------------------------------------------------------------ варианты одного товара (2026-11-20)

  /// Вариант строки-одиночки: свой вариант (если ИИ его назвал), код и количество.
  void _ensureVars(_CamItem x) {
    if (x.vars.isNotEmpty) return;
    x.vars = [
      _Var(label: x.seen.seen.variant, seenCode: VisionService.validEan(x.seen.seen.barcode) ? x.seen.seen.barcode : '', boundCode: x.boundCode, qty: x.qty),
    ];
  }

  String _fullName(_CamItem x) => (x.product?.name ?? x.name.text).trim();

  /// Тот же товар с другой страницы накладной: варианты по названию и коду складываются, новые добавляются.
  void _absorb(_CamItem x, SeenItem s) {
    _ensureVars(x);
    for (final v in variantsOf(s)) {
      final code = VisionService.validEan(v.barcode) ? v.barcode : '';
      final i = x.vars.indexWhere((o) => groupNorm(o.label) == groupNorm(v.label) && (o.code.isEmpty || code.isEmpty || sameCodeKey(o.code) == sameCodeKey(code)));
      if (i >= 0) {
        x.vars[i].qty += v.qty;
      } else {
        x.vars.add(_Var(label: v.label, seenCode: code, qty: v.qty));
      }
    }
    _syncQty(x);
  }

  /// «Объединить с…»: [b] становится вариантом (или набором вариантов) карточки [a]. Название — более короткое из двух, если оно
  /// входит в другое («Асу» ⊂ «Асу со вкусом клубники»); вкус пустого варианта — остаток названия.
  bool _mergeInto(_CamItem a, _CamItem b) {
    if (identical(a, b)) return false;
    if (camLineLocked(a.line) || camLineLocked(b.line)) {
      toast(context, context.l.smartRowLocked, error: true);
      return false;
    }
    final an = _fullName(a), bn = _fullName(b);
    final head = bn.isNotEmpty && bn.length < an.length && an.toLowerCase().contains(bn.toLowerCase()) ? bn : an;
    String labelFor(_Var v, String full) {
      if (v.label.isNotEmpty || full.toLowerCase() == head.toLowerCase()) return v.label;
      return full.toLowerCase().contains(head.toLowerCase()) ? full.replaceFirst(RegExp(RegExp.escape(head), caseSensitive: false), '').replaceAll(RegExp(r'\s+'), ' ').trim() : full;
    }

    _ensureVars(a);
    _ensureVars(b);
    for (final v in a.vars) {
      v.label = labelFor(v, an);
    }
    for (final v in b.vars) {
      v.label = labelFor(v, bn);
      final i = a.vars.indexWhere((o) => groupNorm(o.label) == groupNorm(v.label) && (o.code.isEmpty || v.code.isEmpty || sameCodeKey(o.code) == sameCodeKey(v.code)));
      if (i >= 0) {
        a.vars[i].qty += v.qty;
        if (a.vars[i].code.isEmpty) {
          a.vars[i].seenCode = v.seenCode;
          a.vars[i].boundCode = v.boundCode;
        }
      } else {
        a.vars.add(v);
      }
    }
    a.product ??= b.product;
    if (a.product == null) a.name.text = head;
    if (a.cost.text.trim().isEmpty) a.cost.text = b.cost.text;
    _items.remove(b);
    _syncQty(a);
    return true;
  }

  /// «Разъединить»: первый вариант остаётся в этой карточке, остальные становятся отдельными строками (сопоставляются с каталогом заново).
  Future<void> _split(_CamItem x) async {
    if (!x.isGroup) return;
    if (camLineLocked(x.line)) {
      toast(context, context.l.smartRowLocked, error: true);
      return;
    }
    final base = _fullName(x);
    final cost = parseNum(x.cost.text) ?? x.seen.seen.labelPrice;
    final rest = x.vars.skip(1).toList();
    final seen = [
      for (final v in rest)
        SeenItem(
          name: [base, v.label].where((e) => e.isNotEmpty).join(' '),
          base: base,
          variant: v.label,
          brand: x.seen.seen.brand,
          barcode: v.code,
          count: v.qty.round().clamp(1, 99999),
          qty: v.qty == v.qty.roundToDouble() ? null : v.qty,
          unit: x.seen.seen.unit,
          labelPrice: cost,
        ),
    ];
    final matches = await ref.read(visionProvider).match(seen);
    if (!mounted) return;
    setState(() {
      final first = x.vars.first;
      x.vars = [];
      x.qty = first.qty;
      x.boundCode = first.boundCode;
      if (x.product == null) x.name.text = [base, first.label].where((e) => e.isNotEmpty).join(' ');
      final at = _items.indexOf(x) + 1;
      for (var i = 0; i < matches.length; i++) {
        final it = _CamItem(matches[i])..boundCode = rest[i].boundCode;
        it.cost.text = x.cost.text;
        it.price.text = x.price.text;
        _items.insert(at + i, it);
      }
    });
    toast(context, context.l.camSplitDone);
  }

  Future<void> _pickMerge(_CamItem x) async {
    final others = [for (final o in _items) if (!identical(o, x)) o];
    if (others.isEmpty) return;
    final picked = await showDialog<_CamItem>(
      context: context,
      builder: (c) => SimpleDialog(
        title: Text(c.l.camMergePick),
        children: [
          for (final o in others)
            SimpleDialogOption(
              key: ValueKey('cam_merge_pick_${o.hashCode}'),
              onPressed: () => Navigator.pop(c, o),
              child: ConstrainedBox(constraints: const BoxConstraints(minHeight: 48), child: Align(alignment: Alignment.centerLeft, child: Text(_fullName(o), maxLines: 3, overflow: TextOverflow.ellipsis))),
            ),
        ],
      ),
    );
    if (picked == null || !mounted) return;
    if (_mergeInto(x, picked)) {
      setState(() {});
      toast(context, context.l.camMerged);
    }
  }

  /// Меню карточки (⋮): «Объединить с…» и «Разъединить» — ручная правка, если ИИ ошибся.
  Widget _cardMenu(_CamItem x) {
    if (_mode != 'invoice' || (_items.length < 2 && !x.isGroup)) return const SizedBox.shrink();
    final l = context.l;
    return PopupMenuButton<String>(
      key: ValueKey('cam_menu_${x.hashCode}'),
      tooltip: l.camMergeWith,
      onSelected: (v) => v == 'merge' ? _pickMerge(x) : unawaited(_split(x)),
      itemBuilder: (c) => [
        if (_items.length > 1) PopupMenuItem(value: 'merge', height: 48, child: Text(l.camMergeWith)),
        if (x.isGroup) PopupMenuItem(value: 'split', height: 48, child: Text(l.camSplit)),
      ],
    );
  }

  /// Карточка-группа: варианты (вкус, штрихкод, количество) и кнопки «Разъединить» / «Объединить с…».
  Widget _variantsBlock(_CamItem x) {
    final l = context.l;
    final pal = context.pal;
    return Column(
      crossAxisAlignment: CrossAxisAlignment.stretch,
      children: [
        Text(l.camVariantsTitle(x.vars.length), key: const Key('cam_variants_title'), style: TextStyle(color: pal.textSoft, fontSize: 12.5, fontWeight: FontWeight.w700)),
        for (final v in x.vars)
          Container(
            key: ValueKey('cam_var_${v.hashCode}'),
            margin: const EdgeInsets.only(top: 6),
            padding: const EdgeInsets.fromLTRB(10, 8, 10, 8),
            decoration: BoxDecoration(borderRadius: BorderRadius.circular(12), border: Border.all(color: pal.textSoft.withValues(alpha: .35))),
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.stretch,
              children: [
                Text(v.label.isEmpty ? l.camVariantPlain : v.label, style: const TextStyle(fontWeight: FontWeight.w800)),
                if (v.code.isNotEmpty)
                  InkWell(
                    onTap: v.boundCode != null && !camLineLocked(x.line) ? () => _bind([(x: x, v: v)]) : null,
                    borderRadius: BorderRadius.circular(8),
                    child: ConstrainedBox(
                      constraints: const BoxConstraints(minHeight: 32),
                      child: Align(alignment: Alignment.centerLeft, child: Text(l.camCodeBound(v.code), style: TextStyle(color: pal.success, fontWeight: FontWeight.w700))),
                    ),
                  )
                else if (_mode == 'invoice')
                  Padding(
                    padding: const EdgeInsets.only(top: 6),
                    child: OutlinedButton.icon(
                      key: ValueKey('camBind_${v.hashCode}'),
                      style: OutlinedButton.styleFrom(minimumSize: const Size.fromHeight(48), alignment: Alignment.centerLeft, foregroundColor: pal.warn, side: BorderSide(color: pal.warn)),
                      onPressed: camLineLocked(x.line) ? null : () => _bind([(x: x, v: v)]),
                      icon: const Icon(Icons.qr_code_scanner_rounded, size: 20),
                      label: Text('${l.camNoCode} · ${l.camBindBtn}', maxLines: 2, overflow: TextOverflow.ellipsis),
                    ),
                  ),
                const SizedBox(height: 4),
                Align(alignment: Alignment.centerLeft, child: _qtyRow(x, variant: v)),
              ],
            ),
          ),
        Align(
          alignment: Alignment.centerLeft,
          child: Wrap(
            spacing: 8,
            children: [
              TextButton.icon(
                key: ValueKey('cam_split_${x.hashCode}'),
                style: TextButton.styleFrom(minimumSize: const Size(48, 48)),
                onPressed: () => unawaited(_split(x)),
                icon: const Icon(Icons.call_split_rounded, size: 18),
                label: Text(l.camSplit),
              ),
              if (_items.length > 1)
                TextButton.icon(
                  key: ValueKey('cam_merge_${x.hashCode}'),
                  style: TextButton.styleFrom(minimumSize: const Size(48, 48)),
                  onPressed: () => _pickMerge(x),
                  icon: const Icon(Icons.merge_rounded, size: 18),
                  label: Text(l.camMergeWith),
                ),
            ],
          ),
        ),
      ],
    );
  }

  /// Вопрос «Объединить? Цены разные»: строки с одним базовым названием, но разной ценой сами не объединяются.
  List<Widget> _conflictBanners() {
    if (_mode != 'invoice') return const [];
    final l = context.l;
    final singles = [for (final x in _items) if (!x.isGroup) x];
    final conflicts = priceConflicts([for (final x in singles) x.seen.seen]);
    final out = <Widget>[];
    conflicts.forEach((key, seen) {
      if (_noMerge.contains(key)) return;
      final xs = [for (final x in singles) if (seen.any((s) => identical(s, x.seen.seen))) x];
      if (xs.length < 2) return;
      final prices = ({for (final s in seen) if (s.labelPrice > 0) s.labelPrice.toStringAsFixed(0)}).join(' / ');
      out.add(
        Padding(
          padding: const EdgeInsets.only(top: 12),
          child: Container(
            key: ValueKey('cam_conflict_$key'),
            padding: const EdgeInsets.all(12),
            decoration: BoxDecoration(color: T.warn.withValues(alpha: .14), borderRadius: BorderRadius.circular(12), border: Border.all(color: T.warn)),
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.stretch,
              children: [
                Text(l.camMergeAsk(seen.first.base.isNotEmpty ? seen.first.base : seen.first.name, prices), style: const TextStyle(fontWeight: FontWeight.w700)),
                const SizedBox(height: 6),
                Wrap(
                  spacing: 8,
                  children: [
                    FilledButton.tonal(
                      key: ValueKey('cam_conflict_yes_$key'),
                      style: FilledButton.styleFrom(minimumSize: const Size(48, 48)),
                      onPressed: () {
                        setState(() {
                          for (final o in xs.skip(1)) {
                            _mergeInto(xs.first, o);
                          }
                        });
                      },
                      child: Text(l.camMergeYes),
                    ),
                    TextButton(
                      key: ValueKey('cam_conflict_no_$key'),
                      style: TextButton.styleFrom(minimumSize: const Size(48, 48)),
                      onPressed: () => setState(() => _noMerge.add(key)),
                      child: Text(l.camMergeNo),
                    ),
                  ],
                ),
              ],
            ),
          ),
        ),
      );
    });
    return out;
  }

  /// «Товаров: N, вариантов (доп. кодов): M» — только когда есть объединённые варианты.
  Widget _groupSummary() {
    if (_mode != 'invoice') return const SizedBox.shrink();
    final extra = _items.where((x) => x.isGroup).fold<int>(0, (a, x) => a + x.vars.length - 1);
    if (extra == 0) return const SizedBox.shrink();
    return Padding(
      padding: const EdgeInsets.only(top: 12),
      child: Text(context.l.camGroupSummary(_items.length, extra), key: const Key('cam_group_summary'), style: TextStyle(color: context.pal.textSoft, fontWeight: FontWeight.w700)),
    );
  }

  Widget _knownCard(_CamItem x) {
    final pal = context.pal;
    final p = x.product!;
    return Panel(
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          // 2026-11-20: нажатие на товар без штрихкода сразу открывает сканер
          InkWell(
            onTap: _needsCode(x) && !camLineLocked(x.line) ? () => _bind([(x: x, v: null)]) : null,
            borderRadius: BorderRadius.circular(10),
            child: Row(
              children: [
                ProductThumb(name: p.name, url: p.imageUrl, size: 44),
                const SizedBox(width: 10),
                Expanded(
                  child: Column(
                    crossAxisAlignment: CrossAxisAlignment.start,
                    children: [
                      Text(
                        p.name,
                        maxLines: 2,
                        overflow: TextOverflow.ellipsis,
                        style: const TextStyle(fontWeight: FontWeight.w700),
                      ),
                      Text(
                        '${context.l.onStockLabel}: ${qtyText(p.quantity)} ${p.unit} · ${money(p.price)}',
                        style: TextStyle(color: pal.textSoft, fontSize: 12),
                      ),
                    ],
                  ),
                ),
                _cardMenu(x),
                IconButton(icon: const Icon(Icons.close_rounded), onPressed: () => setState(() => _items.remove(x))),
              ],
            ),
          ),
          _codeBlock(x),
          const SizedBox(height: 6),
          if (x.isGroup)
            _variantsBlock(x)
          else
            Row(
              children: [
                Text(
                  '+ ',
                  style: TextStyle(color: pal.textSoft, fontWeight: FontWeight.w800),
                ),
                _qtyRow(x),
              ],
            ),
          // 2026-11-08: сколько станет на складе — количество прибавляется к остатку в единице карточки: «3 + 10 = 13 л»
          if (x.qty > 0)
            Padding(
              padding: const EdgeInsets.only(top: 4),
              child: Text(receiveSumText(p.quantity, x.qty, p.unit), key: ValueKey('camSum_${p.id}'), style: TextStyle(color: pal.textSoft, fontSize: 12)),
            ),
          _rowStatus(x),
          // 2026-10-27 (ревью М-3): неверный выбор можно отменить, запомненные названия — посмотреть и удалить
          if (x.seen.candidates.isNotEmpty || x.learnedId != null)
            Align(
              alignment: Alignment.centerLeft,
              child: TextButton.icon(
                key: ValueKey('notThis_${p.id}'),
                style: TextButton.styleFrom(minimumSize: const Size(48, 48)),
                onPressed: () => _notThis(x),
                icon: const Icon(Icons.undo_rounded, size: 18),
                label: Text(context.l.camNotThis),
              ),
            ),
          _aliasChips(p),
        ],
      ),
    );
  }

  Widget _newCard(_CamItem x) {
    final l = context.l;
    final pal = context.pal;
    final cost = parseNum(x.cost.text) ?? 0;
    return Panel(
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          Row(
            children: [
              Container(
                padding: const EdgeInsets.symmetric(horizontal: 8, vertical: 3),
                decoration: BoxDecoration(color: T.accent, borderRadius: BorderRadius.circular(8)),
                child: Text(
                  l.newItemShort,
                  style: const TextStyle(color: T.navy, fontWeight: FontWeight.w800, fontSize: 11.5),
                ),
              ),
              if (x.seen.seen.barcode.isNotEmpty && !x.isGroup)
                Flexible(
                  child: Padding(
                    padding: const EdgeInsets.only(left: 8),
                    child: Text(x.seen.seen.barcode, maxLines: 1, overflow: TextOverflow.ellipsis, style: TextStyle(color: pal.textSoft, fontSize: 12)),
                  ),
                ),
              const Spacer(),
              _cardMenu(x),
              IconButton(icon: const Icon(Icons.close_rounded), onPressed: () => setState(() => _items.remove(x))),
            ],
          ),
          // 2026-10-27: похоже на товары из базы, но не уверенно — до 5 вариантов крупными кнопками, кассир выбирает сам;
          // выбор запоминается алиасом ([_learn]) — в следующий раз товар узнаётся сразу
          if (x.seen.candidates.any((c) => !x.rejected.contains(c.$1.id))) ...[
            Padding(
              padding: const EdgeInsets.only(bottom: 4),
              child: Text(l.camPickTitle, style: TextStyle(color: pal.textSoft, fontSize: 12.5, fontWeight: FontWeight.w700)),
            ),
            for (final (p, score) in x.seen.candidates.where((c) => !x.rejected.contains(c.$1.id)).take(5))
              Padding(
                padding: const EdgeInsets.only(bottom: 6),
                child: OutlinedButton(
                  key: ValueKey('cand_${p.id}'),
                  style: OutlinedButton.styleFrom(minimumSize: const Size.fromHeight(48), alignment: Alignment.centerLeft, padding: const EdgeInsets.symmetric(horizontal: 12, vertical: 8)),
                  onPressed: () {
                    // 2026-10-26 (П0): строка, уже ушедшая на сервер, товар не меняет (иначе остаток уйдёт не туда)
                    if (camLineLocked(x.line)) {
                      toast(context, l.smartRowLocked, error: true);
                      return;
                    }
                    setState(() => x.product = p);
                    _learn(x, p);
                    // штрихкод уже привязан к этой строке сканером — теперь он нужен выбранному товару
                    final bound = x.boundCode;
                    if (bound != null) unawaited(ref.read(stockRepoProvider).queueBarcodeBind(p, bound));
                  },
                  child: Row(
                    children: [
                      const Icon(Icons.inventory_2_outlined, size: 18),
                      const SizedBox(width: 8),
                      Expanded(child: Text(l.isItProduct(p.name), maxLines: 2, overflow: TextOverflow.ellipsis)),
                      const SizedBox(width: 6),
                      Text('${(score * 100).round()}%', style: TextStyle(color: pal.textSoft, fontSize: 12)),
                    ],
                  ),
                ),
              ),
          ],
          TextField(
            controller: x.name,
            readOnly: camLineLocked(x.line),
            decoration: InputDecoration(labelText: l.clientName, isDense: true),
          ),
          const SizedBox(height: 6),
          _codeBlock(x),
          Row(
            children: [
              Expanded(
                child: TextField(
                  controller: x.cost,
                  keyboardType: const TextInputType.numberWithOptions(decimal: true),
                  onChanged: (_) => setState(() {}),
                  decoration: InputDecoration(labelText: l.purchasePrice, isDense: true),
                ),
              ),
              const SizedBox(width: 8),
              Expanded(
                child: TextField(
                  controller: x.price,
                  keyboardType: const TextInputType.numberWithOptions(decimal: true),
                  decoration: InputDecoration(labelText: l.salePrice, hintText: cost > 0 ? money(_SmartCameraScreenState._autoPrice(cost)) : null, isDense: true),
                ),
              ),
            ],
          ),
          const SizedBox(height: 6),
          // 2026-11-08: единица нового товара (из накладной или «шт»): выбирает кассир; раньше новый товар из камеры всегда становился штучным
          if (!camLineLocked(x.line)) ...[
            UnitPicker(key: ValueKey('camUnit_${x.hashCode}'), value: x.unit, showHint: false, onChanged: (u) => setState(() {
              x.unit = u;
              if (qtyProblem(u, x.qty) != null) x.qty = x.qty.roundToDouble().clamp(1, 99999).toDouble(); // «шт» — только целое
            })),
            const SizedBox(height: 6),
          ],
          if (x.isGroup) _variantsBlock(x) else _qtyRow(x),
          _rowStatus(x),
        ],
      ),
    );
  }

  /// 2026-10-27 (владелец: подписи «Накладн/ая», «Этикетк/и» рвались посреди слова): три равные вкладки «значок над подписью»;
  /// подпись в одну строку и сама уменьшается под ширину ячейки (любой язык, шрифт 1,3), высота от 56 dp.
  Widget _modeTabs(AppLocalizations l) {
    final tabs = [
      ('shelf', Icons.shelves, l.smartShelf),
      ('invoice', Icons.receipt_long_rounded, l.smartInvoice),
      ('labels', Icons.sell_outlined, l.smartLabels),
    ];
    final cs = Theme.of(context).colorScheme;
    return IntrinsicHeight(
      child: Row(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          for (var i = 0; i < tabs.length; i++) ...[
            if (i > 0) const SizedBox(width: 6),
            Expanded(
              child: Semantics(
                button: true,
                selected: _mode == tabs[i].$1,
                child: Material(
                  color: _mode == tabs[i].$1 ? cs.secondaryContainer : Colors.transparent,
                  shape: RoundedRectangleBorder(borderRadius: BorderRadius.circular(14), side: BorderSide(color: cs.outline)),
                  clipBehavior: Clip.antiAlias,
                  child: InkWell(
                    key: Key('cam_mode_${tabs[i].$1}'),
                    onTap: () => setState(() => _mode = tabs[i].$1),
                    child: ConstrainedBox(
                      constraints: const BoxConstraints(minHeight: 56),
                      child: Padding(
                        padding: const EdgeInsets.symmetric(horizontal: 4, vertical: 6),
                        child: Column(
                          mainAxisSize: MainAxisSize.min,
                          mainAxisAlignment: MainAxisAlignment.center,
                          children: [
                            Icon(tabs[i].$2, size: 20, color: _mode == tabs[i].$1 ? cs.onSecondaryContainer : cs.onSurface),
                            const SizedBox(height: 2),
                            FittedBox(
                              fit: BoxFit.scaleDown,
                              child: Text(
                                tabs[i].$3,
                                maxLines: 1,
                                softWrap: false,
                                style: TextStyle(fontSize: 13, fontWeight: FontWeight.w700, color: _mode == tabs[i].$1 ? cs.onSecondaryContainer : cs.onSurface),
                              ),
                            ),
                          ],
                        ),
                      ),
                    ),
                  ),
                ),
              ),
            ),
          ],
        ],
      ),
    );
  }
}
