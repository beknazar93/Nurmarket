import 'dart:async';
import 'dart:io';

import 'package:flutter/material.dart';
import 'package:flutter/services.dart' show HapticFeedback;
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:image_picker/image_picker.dart';
import 'package:path_provider/path_provider.dart';
import 'package:uuid/uuid.dart';

import '../../core/providers.dart';
import '../../core/util/audit.dart';
import '../../core/util/beep.dart';
import '../../core/util/ui.dart';
import 'qs_controller.dart';
import 'qs_text.dart';

/// 2026-12-18 («ИИ-склад», быстрый старт): путь одного скана от экрана до записи и окна вопросов. Камера, Bluetooth-сканер, встроенный сканер ТСД
/// и ручной ввод приходят сюда одним путём ([qsHandleScan]).

/// Итог скана для подсказки на экране: [text] и успех ли это (зелёная/красная плашка).
class QsFeedback {
  final String text;
  final bool ok;
  const QsFeedback(this.text, {this.ok = true});
}

/// Сделать фото упаковки и вернуть путь к сохранённому файлу (null — отказались). Подменяется в тестах.
typedef QsPhotoTaker = Future<String?> Function();

/// Фото упаковки: снимок с камеры телефона копируется в папку данных приложения (временную папку система чистит). Само распознавание
/// по фото НЕ делается — снимок лежит для будущего ИИ (ждём ответа сервера, ТЗ п. 4).
Future<String?> qsTakePhoto() async {
  try {
    final shot = await ImagePicker().pickImage(source: ImageSource.camera, maxWidth: 1280, maxHeight: 1280, imageQuality: 75);
    if (shot == null) return null;
    final dir = Directory('${(await getApplicationDocumentsDirectory()).path}${Platform.pathSeparator}quick_start');
    if (!await dir.exists()) await dir.create(recursive: true);
    final dest = '${dir.path}${Platform.pathSeparator}${const Uuid().v4()}.jpg';
    await File(shot.path).copy(dest);
    return dest;
  } catch (e) {
    Audit.logThrottled('qs.photo', 'быстрый старт: фото упаковки не сохранено: $e');
    return null;
  }
}

/// Вопросы человеку окнами поверх экрана.
class QsDialogPrompts implements QsPrompts {
  final BuildContext context;
  final QsPhotoTaker photoTaker;
  final Future<List<String>> Function()? categoriesLoader;
  const QsDialogPrompts(this.context, {this.photoTaker = qsTakePhoto, this.categoriesLoader});

  @override
  Future<bool> addMore(String name) async {
    if (!context.mounted) return false;
    final v = await showDialog<bool>(
      context: context,
      builder: (c) => AlertDialog(
        title: Text(c.qsAddMoreTitle, style: const TextStyle(fontWeight: FontWeight.w800, fontSize: 18)),
        content: Column(
          mainAxisSize: MainAxisSize.min,
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            Text(name, maxLines: 3, overflow: TextOverflow.ellipsis, style: const TextStyle(fontWeight: FontWeight.w700)),
            const SizedBox(height: 6),
            Text(c.qsAddMoreText),
          ],
        ),
        actions: [
          TextButton(key: const Key('qsAddMoreNo'), style: TextButton.styleFrom(minimumSize: const Size(88, 48)), onPressed: () => Navigator.pop(c, false), child: Text(c.qsNo)),
          FilledButton(key: const Key('qsAddMoreYes'), style: FilledButton.styleFrom(minimumSize: const Size(110, 48)), onPressed: () => Navigator.pop(c, true), child: Text(c.qsAdd)),
        ],
      ),
    );
    return v == true;
  }

  @override
  Future<double?> weight(String name, String unit) async {
    if (!context.mounted) return null;
    return askNumber(context, title: name, label: context.qsWeight, suffix: unit.isEmpty ? 'кг' : unit, kind: NumKind.weight, ok: context.qsAdd);
  }

  @override
  Future<QsNewDraft?> newProduct(String barcode) async {
    final cats = await categoriesLoader?.call() ?? const <String>[]; // категории читаем только когда окно действительно нужно (не на каждый скан)
    if (!context.mounted) return null;
    return showDialog<QsNewDraft>(
      context: context,
      barrierDismissible: false,
      builder: (c) => QsNewProductDialog(barcode: barcode, photoTaker: photoTaker, categories: cats),
    );
  }
}

/// «Новый товар»: штрихкод уже вписан, название и категорию вводит человек, ЦЕНЫ нет. Фото упаковки — по желанию.
class QsNewProductDialog extends StatefulWidget {
  final String barcode;
  final QsPhotoTaker photoTaker;
  final List<String> categories;
  const QsNewProductDialog({super.key, required this.barcode, required this.photoTaker, this.categories = const []});

  @override
  State<QsNewProductDialog> createState() => _QsNewProductDialogState();
}

class _QsNewProductDialogState extends State<QsNewProductDialog> {
  final _name = TextEditingController();
  final _category = TextEditingController();
  final _qty = TextEditingController(text: '1');
  final _unit = ValueNotifier<String>('шт');
  final _photo = ValueNotifier<String?>(null);
  bool _closed = false;

  @override
  void dispose() {
    _name.dispose();
    _category.dispose();
    _qty.dispose();
    _unit.dispose();
    _photo.dispose();
    super.dispose();
  }

  double? get _qtyValue {
    final v = parseNum(_qty.text);
    return v == null || v <= 0 ? null : v;
  }

  bool get _ok => _name.text.trim().length >= 2 && _qtyValue != null;

  void _save() {
    if (_closed || !_ok) return;
    _closed = true;
    final kg = _unit.value == 'кг';
    final q = _qtyValue!;
    Navigator.pop(context, QsNewDraft(name: _name.text.trim(), category: _category.text.trim(), unit: _unit.value, qty: kg ? q : q.roundToDouble().clamp(1, double.infinity), photoPath: _photo.value));
  }

  @override
  Widget build(BuildContext context) {
    final pal = context.pal;
    return AlertDialog(
      title: Text(context.qsNewProduct, style: const TextStyle(fontWeight: FontWeight.w800, fontSize: 18)),
      content: SizedBox(
        width: 360,
        child: SingleChildScrollView(
          child: Column(
            mainAxisSize: MainAxisSize.min,
            crossAxisAlignment: CrossAxisAlignment.start,
            children: [
              Text(context.qsNotInBase, style: TextStyle(fontSize: 12.5, color: pal.textSoft)),
              const SizedBox(height: 10),
              InputDecorator(
                key: const Key('qsDraftBarcode'),
                decoration: InputDecoration(labelText: context.qsCode),
                child: Text(widget.barcode, maxLines: 1, overflow: TextOverflow.ellipsis, style: const TextStyle(fontWeight: FontWeight.w700)),
              ),
              const SizedBox(height: 10),
              TextField(key: const Key('qsDraftName'), controller: _name, autofocus: true, textCapitalization: TextCapitalization.sentences, textInputAction: TextInputAction.next, decoration: InputDecoration(labelText: context.qsName)),
              const SizedBox(height: 10),
              TextField(key: const Key('qsDraftCategory'), controller: _category, textInputAction: TextInputAction.next, decoration: InputDecoration(labelText: context.qsCategory)),
              if (widget.categories.isNotEmpty) ...[
                const SizedBox(height: 6),
                Wrap(
                  spacing: 6,
                  runSpacing: 0,
                  children: [for (final c in widget.categories.take(6)) ActionChip(label: Text(c, maxLines: 1, overflow: TextOverflow.ellipsis), onPressed: () => _category.text = c)],
                ),
              ],
              const SizedBox(height: 10),
              Row(
                crossAxisAlignment: CrossAxisAlignment.start,
                children: [
                  Expanded(
                    child: TextField(key: const Key('qsDraftQty'), controller: _qty, keyboardType: const TextInputType.numberWithOptions(decimal: true), inputFormatters: [numberLimit(NumKind.qty)], decoration: InputDecoration(labelText: context.qsQty)),
                  ),
                  const SizedBox(width: 10),
                  Expanded(
                    child: ValueListenableBuilder<String>(
                      valueListenable: _unit,
                      builder: (c, u, _) => InputDecorator(
                        decoration: InputDecoration(labelText: c.qsUnit),
                        child: Wrap(
                          spacing: 6,
                          children: [
                            ChoiceChip(key: const Key('qsDraftUnitPcs'), label: Text(c.qsUnitPcs), selected: u == 'шт', onSelected: (_) => _unit.value = 'шт'),
                            ChoiceChip(key: const Key('qsDraftUnitKg'), label: Text(c.qsUnitKg), selected: u == 'кг', onSelected: (_) => _unit.value = 'кг'),
                          ],
                        ),
                      ),
                    ),
                  ),
                ],
              ),
              const SizedBox(height: 10),
              ValueListenableBuilder<String?>(
                valueListenable: _photo,
                builder: (c, p, _) => OutlinedButton.icon(
                  key: const Key('qsDraftPhoto'),
                  style: OutlinedButton.styleFrom(minimumSize: const Size(0, 48)),
                  onPressed: () async {
                    final path = await widget.photoTaker();
                    if (path != null) _photo.value = path;
                  },
                  icon: Icon(p == null ? Icons.photo_camera_outlined : Icons.check_circle_outline_rounded),
                  label: Text(p == null ? c.qsPhoto : c.qsPhotoSaved, maxLines: 2, overflow: TextOverflow.ellipsis),
                ),
              ),
              const SizedBox(height: 8),
              Text(context.qsPriceNote, style: TextStyle(fontSize: 12, color: pal.textSoft)),
            ],
          ),
        ),
      ),
      actions: [
        TextButton(key: const Key('qsDraftCancel'), style: TextButton.styleFrom(minimumSize: const Size(88, 48)), onPressed: () => Navigator.pop(context), child: Text(context.l.cancel)),
        ListenableBuilder(
          listenable: Listenable.merge([_name, _qty]),
          builder: (c, _) => FilledButton(key: const Key('qsDraftSave'), style: FilledButton.styleFrom(minimumSize: const Size(110, 48)), onPressed: _ok ? _save : null, child: Text(c.qsSave)),
        ),
      ],
    );
  }
}

/// Один скан от экрана: запись в сессию, звук и вибрация, подпись для плашки. Вызывать из экрана (не из фона): окна открываются на [context].
Future<QsFeedback> qsHandleScan(BuildContext context, WidgetRef ref, String code, {QsPhotoTaker photoTaker = qsTakePhoto}) async {
  final db = ref.read(databaseProvider);
  final r = await ref.read(quickStartProvider.notifier).scan(code, QsDialogPrompts(context, photoTaker: photoTaker, categoriesLoader: db.categories));
  if (!context.mounted) return const QsFeedback('', ok: false);
  switch (r.kind) {
    case QsScanKind.added:
      HapticFeedback.mediumImpact();
      Beep.ok();
      final l = r.line!;
      final u = l.unit.isEmpty ? '' : ' ${l.unit}';
      final head = r.newDraft ? context.qsDraftSaved : '${l.name} · +${qtyText(l.qty)}$u';
      return QsFeedback('$head · ${context.qsInZone(qtyText(r.zoneQty))}');
    case QsScanKind.declined:
      return QsFeedback(context.qsDeclined, ok: false);
    case QsScanKind.cancelled:
    case QsScanKind.empty:
      return const QsFeedback('', ok: false);
    case QsScanKind.noSession:
      Beep.error();
      return QsFeedback(context.qsNoSession, ok: false);
    case QsScanKind.noZone:
      Beep.error();
      return QsFeedback(context.qsNoZone, ok: false);
    case QsScanKind.zoneClosed:
      Beep.error();
      return QsFeedback(context.qsZoneClosed, ok: false);
    case QsScanKind.failed:
      Beep.error();
      return QsFeedback(context.qsFailed, ok: false);
  }
}
