import 'package:flutter/material.dart';
import 'package:flutter/services.dart';

import '../../core/catalog/auto_part.dart';
import '../../core/catalog/part_numbers.dart';
import '../../core/shop_mode.dart';
import '../../core/util/ui.dart';
import '../../l10n/app_localizations.dart';
import 'part_lookup.dart';

// 2026-11-28 (владелец: «все автозапчасти имеют номер детали»): блок «Автозапчасть» в создании и правке товара сферы «Автозапчасти».
// Поля: номер детали (не обязателен — решение владельца 28.11.2026; по нему деталь находят и продают), кросс-номера, состояние, ячейка, «подходит к» (марка и модель авто).
// Раскладка на сервере — AutoPartData (те же ключи, что у кассы). Для других сфер блок не показывается.

/// Поля блока «Автозапчасть» и их значения; один экземпляр на экран создания или правки.
class AutoPartFormController extends ChangeNotifier {
  final partNo = TextEditingController();
  final oem = TextEditingController();
  final cross = TextEditingController();
  final fits = TextEditingController();
  final location = TextEditingController();
  String _condition = '';
  String _partType = '';

  AutoPartFormController() {
    for (final c in [partNo, oem, cross, fits, location]) {
      c.addListener(notifyListeners);
    }
  }

  String get condition => _condition;

  set condition(String v) {
    if (v == _condition) return;
    _condition = v;
    notifyListeners();
  }

  /// Заполнить поля из данных товара (при открытии карточки).
  void load(AutoPartData d) {
    partNo.text = d.partNo;
    oem.text = d.oem.join(', ');
    cross.text = d.cross.join(', ');
    fits.text = d.fits.join('\n');
    location.text = d.location;
    _partType = d.partType;
    _condition = d.condition;
    notifyListeners();
  }

  /// Подставить найденное по номеру в новую карточку: OEM, кросс-номера и «подходит к» (название и бренд подставляет экран). Номер детали, состояние и ячейка остаются как введены.
  void fillFrom(AutoPartData d) {
    if (d.oem.isNotEmpty) oem.text = d.oem.join(', ');
    if (d.cross.isNotEmpty) cross.text = d.cross.join(', ');
    if (d.fits.isNotEmpty) fits.text = d.fits.join('\n');
    notifyListeners();
  }

  /// Подставить номер детали (код из сканера) — только если поле ещё пустое.
  void presetPartNo(String code) {
    if (partNo.text.trim().isEmpty) partNo.text = code.trim();
  }

  AutoPartData data() => AutoPartData(
    partNo: partNo.text.trim(),
    oem: PartNumbers.parseList(oem.text).take(AutoPartData.maxOem).toList(),
    cross: PartNumbers.parseList(cross.text).take(AutoPartData.maxCross).toList(),
    fits: AutoPartData.parseFits(fits.text),
    condition: _condition,
    partType: _partType,
    location: location.text.trim(),
  );

  @override
  void dispose() {
    for (final c in [partNo, oem, cross, fits, location]) {
      c.removeListener(notifyListeners);
      c.dispose();
    }
    super.dispose();
  }
}

/// 2026-11-28: подпись под находкой не из каталога компании: «Справочник деталей», «Прайс: поставщик · Закупка: 1 200 KGS», «Вы уже подставляли».
/// Цена — только при [showPrices]. Товар компании — пусто.
String partSourceText(AppLocalizations l, PartMatch m, {required bool showPrices}) {
  if (m.isProduct) return '';
  final price = showPrices && m.price != null ? l.apRefPrice('${money(m.price!)}${m.currency.isEmpty ? '' : ' ${m.currency}'}') : '';
  final src = switch (m.source) {
    'catalog' => l.apSrcCatalog,
    'supplier' => l.apSrcSupplier(m.supplier.isEmpty ? '—' : m.supplier),
    'own' => l.apSrcOwn,
    _ => '',
  };
  return [src, price].where((x) => x.isNotEmpty).join(' · ');
}

/// Сфера магазина — «Автозапчасти» (и она выбрана/пришла с сервера).
bool isAutopartsShop(ShopMode shop, bool chosen) => chosen && shop == ShopMode.autoparts;

/// Сам блок: рамка в цвете сферы, поля одно под другим.
class AutoPartForm extends StatelessWidget {
  final AutoPartFormController ctrl;

  /// После первого «Сохранить»: пустой номер детали подсвечивается.
  final bool showErrors;

  /// Найденные по номеру товары компании (пусто — плашки нет), идёт ли поиск, «Подставить» и «Открыть / приход» (только у создания карточки).
  final List<PartMatch> matches;
  final bool searching;
  final void Function(PartMatch)? onFill;
  final void Function(PartMatch)? onOpen;

  /// Enter в поле номера — искать сразу, не ждать паузы.
  final void Function(String)? onSubmitted;

  /// 2026-11-28: «Фото номера» (значок камеры в поле номера) — распознавание номера по снимку; null — значка нет.
  final VoidCallback? onPhoto;

  /// 2026-11-28: закупочная цена из прайса поставщика видна только при праве на закупку (Session.canSeePurchase).
  final bool showPrices;
  const AutoPartForm({
    super.key,
    required this.ctrl,
    this.showErrors = false,
    this.matches = const [],
    this.searching = false,
    this.onFill,
    this.onOpen,
    this.onSubmitted,
    this.onPhoto,
    this.showPrices = false,
  });

  @override
  Widget build(BuildContext context) {
    final l = context.l;
    final pal = context.pal;
    final mode = ShopMode.autoparts;
    return ListenableBuilder(
      listenable: ctrl,
      builder: (context, _) => Container(
        key: const Key('autoPartForm'),
        margin: const EdgeInsets.only(top: 8, bottom: 4),
        padding: const EdgeInsets.fromLTRB(12, 10, 12, 12),
        decoration: BoxDecoration(color: mode.accent.withValues(alpha: 0.07), borderRadius: BorderRadius.circular(14), border: Border.all(color: mode.accent.withValues(alpha: 0.4))),
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            Row(
              children: [
                Icon(mode.icon, size: 18, color: mode.accent),
                const SizedBox(width: 8),
                Expanded(child: Text(l.apTitle, style: const TextStyle(fontWeight: FontWeight.w800, fontSize: 14))),
              ],
            ),
            FieldLabel(l.apPartNo),
            TextField(
              key: const Key('autoPartNo'),
              controller: ctrl.partNo,
              textCapitalization: TextCapitalization.characters,
              inputFormatters: [LengthLimitingTextInputFormatter(AutoPartData.maxValue)],
              onSubmitted: onSubmitted,
              decoration: InputDecoration(
                hintText: l.apPartNoHint, // 2026-11-28: номер детали не обязателен — красной подсказки нет
                suffixIcon: onPhoto == null ? null : IconButton(key: const Key('autoPartPhoto'), tooltip: l.ocrPhotoNumber, icon: const Icon(Icons.photo_camera_outlined), onPressed: onPhoto),
              ),
            ),
            if (searching) Padding(padding: const EdgeInsets.only(top: 6), child: Text(l.apSearching, key: const Key('autoPartSearching'), style: TextStyle(fontSize: 12, color: pal.textSoft))),
            if (matches.isNotEmpty) ...[
              const SizedBox(height: 6),
              Container(
                key: const Key('autoPartFound'),
                padding: const EdgeInsets.fromLTRB(10, 8, 10, 8),
                decoration: BoxDecoration(color: pal.success.withValues(alpha: 0.10), borderRadius: BorderRadius.circular(12), border: Border.all(color: pal.success.withValues(alpha: 0.5))),
                child: Column(
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    if (matches.any((m) => m.isProduct)) Text(l.apExists, style: TextStyle(fontSize: 12, color: pal.textSoft)),
                    for (final (i, m) in matches.indexed)
                      Padding(
                        padding: const EdgeInsets.only(top: 6),
                        child: Column(
                          crossAxisAlignment: CrossAxisAlignment.start,
                          children: [
                            Text(l.apFound(m.info), style: TextStyle(fontWeight: FontWeight.w700, color: pal.success)),
                            // 2026-11-28: не товар компании — откуда находка (справочник, прайс поставщика, своя прошлая) и закупка из прайса (при праве)
                            if (!m.isProduct) Text(partSourceText(l, m, showPrices: showPrices), key: Key('autoPartSrc_$i'), style: TextStyle(fontSize: 12, color: pal.textSoft)),
                            Wrap(
                              spacing: 8,
                              children: [
                                if (onFill != null) OutlinedButton(key: Key(m.isProduct ? 'autoPartFill_${m.id}' : 'autoPartFillRef_$i'), onPressed: () => onFill!(m), child: Text(l.apFill)),
                                if (onOpen != null && m.isProduct) FilledButton.tonal(key: Key('autoPartOpen_${m.id}'), onPressed: () => onOpen!(m), child: Text(l.apOpen)),
                              ],
                            ),
                          ],
                        ),
                      ),
                  ],
                ),
              ),
            ],
            FieldLabel(l.apCond),
            Wrap(
              spacing: 8,
              runSpacing: 4,
              children: [
                for (final (code, label) in [('new', l.apCondNew), ('used', l.apCondUsed), ('refurb', l.apCondRefurb)])
                  ChoiceChip(
                    key: Key('autoPartCond_$code'),
                    label: Text(label),
                    selected: ctrl.condition == code,
                    // повторное нажатие снимает выбор: состояние необязательно
                    onSelected: (on) => ctrl.condition = on ? code : '',
                  ),
              ],
            ),
            FieldLabel(l.apCell),
            TextField(key: const Key('autoPartCell'), controller: ctrl.location, inputFormatters: [LengthLimitingTextInputFormatter(AutoPartData.maxLocation)]),
            FieldLabel(l.apFits),
            TextField(key: const Key('autoPartFits'), controller: ctrl.fits, minLines: 1, maxLines: 4, keyboardType: TextInputType.multiline, decoration: InputDecoration(hintText: l.apFitsHint)),
            FieldLabel(l.apOem),
            TextField(key: const Key('autoPartOem'), controller: ctrl.oem, minLines: 1, maxLines: 3, keyboardType: TextInputType.multiline),
            FieldLabel(l.apCross),
            TextField(key: const Key('autoPartCross'), controller: ctrl.cross, minLines: 1, maxLines: 4, keyboardType: TextInputType.multiline, decoration: InputDecoration(hintText: l.apCrossHint)),
            if (ctrl.cross.text.trim().isNotEmpty)
              Padding(
                padding: const EdgeInsets.only(top: 4),
                child: Text(PartNumbers.parseList(ctrl.cross.text).join(' · '), style: TextStyle(fontSize: 12, color: pal.textSoft)),
              ),
          ],
        ),
      ),
    );
  }
}
