import 'dart:typed_data';

import 'package:image/image.dart' as img;

import '../db/database.dart';
import 'label_bitmap.dart';
import 'label_paint.dart';
import 'label_render.dart' show LabelItem;
import 'label_scene.dart';
import 'label_template.dart';

/// 2026-12-13 (редактор этикеток как на ПК): «Мои шаблоны» на этом устройстве и печать этикетки по шаблону. Список хранится в настройках телефона (`label.designs`,
/// формат — как `LabelDesignsJson` кассы ПК), выбранный для печати — `label.design.sel` (пусто — прежний вид этикетки без шаблона). Печать идёт картинкой
/// на любой принтер: этикеточный (TSPL BITMAP), чековый (ESC/POS растр) и встроенный Sunmi (PNG) — вид везде тот, что в редакторе.
class LabelDesignsStore {
  final AppDatabase? db;
  LabelDesignsStore(this.db);

  static const _key = 'label.designs';
  static const _selKey = 'label.design.sel';

  Future<List<LabelDesign>> load() async {
    try {
      return LabelDesignList.parse(await db?.getSetting(_key));
    } catch (_) {
      return [];
    }
  }

  Future<void> save(List<LabelDesign> list) async => await db?.setSetting(_key, list.isEmpty ? '' : LabelDesignList.encode(list));

  Future<String> selectedName() async {
    try {
      return (await db?.getSetting(_selKey)) ?? '';
    } catch (_) {
      return '';
    }
  }

  Future<void> select(String name) async => await db?.setSetting(_selKey, name);

  /// Выбранный для печати шаблон; нет такого — null (печать прежним видом).
  Future<LabelDesign?> selected() async {
    final n = await selectedName();
    if (n.isEmpty) return null;
    if (n.startsWith(labelPresetPrefix)) {
      final id = n.substring(labelPresetPrefix.length);
      for (final p in labelPresets) {
        if (p.id == id) return LabelDesign(p.names.first, p.build());
      }
      return null;
    }
    for (final d in await load()) {
      if (d.name == n) return d;
    }
    return null;
  }
}

/// 2026-12-16: выбор готового шаблона для печати хранится как «preset:id» (см. [labelPresets]).
const labelPresetPrefix = 'preset:';

/// 2026-12-16 (как «Сколько на товар» в вебе): по одной, по остатку, вручную.
enum LabelQtyMode { one, stock, manual }

/// Данные товара для шаблона.
LabelData labelDataOf(LabelItem it, {String pluWord = 'PLU'}) {
  final v = it.price;
  final s = v == v.roundToDouble() ? v.toInt().toString() : v.toStringAsFixed(2).replaceAll('.', ',');
  return LabelData(
    name: it.name,
    code: it.code,
    priceText: v > 0 ? (it.currency.isEmpty ? s : '$s ${it.currency}') : '',
    sku: it.article,
    unit: it.unit,
    store: it.store,
    plu: it.plu,
    pluWord: pluWord,
  );
}

/// Шаблон, уменьшенный в [k] раз вместе с размерами элементов и шрифтов (этикетка шире ленты чекового принтера: штрихкод пересчитывается целыми точками, а не сжимается).
LabelTemplate scaleTemplate(LabelTemplate t, double k) {
  if ((k - 1).abs() < 0.001) return t;
  LabelBox sc(LabelBox b) => b.copyWith(x: b.x * k, y: b.y * k, w: b.w * k, h: b.h * k, fontSizePx: b.fontSizePx == null ? null : b.fontSizePx! * k);
  return t.copy(
    widthMm: t.widthMm * k,
    heightMm: t.heightMm * k,
    fontSizePx: t.fontSizePx * k,
    boxes: {for (final key in labelBuiltInKeys) key: sc(t.box(key))},
    extras: [for (final e in t.extras) e.copyWith(box: sc(e.box))],
    barcodeDigitsFontPx: t.barcodeDigitsFontPx * k,
    pluBandFontPx: t.pluBandFontPx * k,
    frameThicknessMm: t.frameThicknessMm * k,
    frameInsetMm: t.frameInsetMm * k,
    frameRadiusMm: t.frameRadiusMm * k,
  );
}

/// Точек в строке ленты: 58 мм — 384, 80 мм — 576.
int paperDots(int paperMm) => paperMm >= 80 ? 576 : 384;

/// Картинка этикетки по шаблону. [maxDots] — предел ширины (лента чекового принтера): шире — шаблон уменьшается целиком.
Future<MonoBitmap> renderDesign(LabelItem it, LabelTemplate t, {int? maxDots, String pluWord = 'PLU'}) async {
  var tpl = t;
  if (maxDots != null && (t.widthMm * sceneDotsPerMm).floor() > maxDots) tpl = scaleTemplate(t, maxDots / (t.widthMm * sceneDotsPerMm));
  return renderSceneMono(buildLabelScene(labelDataOf(it, pluWord: pluWord), tpl));
}

/// Нужен ли штрихкод товару: у шаблона включён блок штрихкода, и код можно напечатать.
bool designNeedsCode(LabelTemplate t) => t.box('barcode').enabled;

bool designCodeOk(LabelItem it, LabelTemplate t) => planBarcode(it.code, t.barcodeFormat).kind != PlanKind.none && it.code.trim().isNotEmpty;

/// Чёрно-белая картинка → PNG (встроенный принтер Sunmi принимает картинку).
Uint8List monoToPng(MonoBitmap m) {
  final im = img.Image(width: m.width, height: m.height);
  img.fill(im, color: img.ColorRgb8(255, 255, 255));
  for (var y = 0; y < m.height; y++) {
    for (var x = 0; x < m.width; x++) {
      if (m.isBlack(x, y)) im.setPixelRgb(x, y, 0, 0, 0);
    }
  }
  return Uint8List.fromList(img.encodePng(im));
}
