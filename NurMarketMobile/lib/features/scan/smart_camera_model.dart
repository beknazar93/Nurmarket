// 2026-12-19 (аудит 19.12, оптимизация): состояние строк загрузки, выбор файлов, модель карточки (_Var, _CamItem). Вынесено из smart_camera.dart без изменения кода (part of — общая область имён).
part of 'smart_camera.dart';

/// Т9–Т10: снимки полки, накладной или этикеток → проверка: «есть в базе» (+ к остатку) и «новые» (название, закупка, цена)
/// → «Загрузить на склад» сразу или «В приёмку с поставщиком» (ПР2–ПР6). 13.10, владелец: «дизайн умной камеры продумай»,
/// «количество не вводится» — у каждой строки −/+ и ввод числа, у новых — поля названия, закупки и цены.
/// 2026-10-26 (П0, ошибка денег Б1): состояние строки загрузки. Раньше строки прихода строились заново при каждом
/// нажатии «Загрузить» — флаги «проведена / создание без ответа / PATCH остатка без ответа» жили в выброшенных объектах,
/// и повтор после частичной ошибки второй раз прибавлял остаток проведённым строкам и создавал товар второй раз.
enum CamRowState { pending, posted, rejected, unknown }

/// Строка уже ушла на сервер так, что менять товар/название нельзя: проведена, создание или запись остатка без ответа,
/// новый товар уже создан. Такую строку сохраняем тем же объектом до успеха.
bool camLineLocked(ReceiveLine? l) =>
    l != null && (l.posted || l.createUnknown || l.pendingTarget != null || (l.isNew && l.productId.isNotEmpty));

CamRowState camRowState(ReceiveLine? l, String? error) {
  if (l == null) return CamRowState.pending;
  if (l.posted) return CamRowState.posted;
  if (l.createUnknown || l.pendingTarget != null) return CamRowState.unknown;
  return error != null ? CamRowState.rejected : CamRowState.pending;
}

/// Стабильная строка прихода позиции: один объект на задачу, создаётся ДО отправки и живёт до успеха. Перед проведением
/// обновляются только количество, закупка и (у нового) цена. Новая строка создаётся лишь пока старая не «заперта»
/// ([camLineLocked]) и не подходит по товару/названию/штрихкоду (кассир выбрал «Это «…»?» или поправил название).
ReceiveLine camSyncLine(
  ReceiveLine? old, {
  required Product? product,
  required String name,
  required String barcode,
  required double qty,
  required double cost,
  required double price,
  String unit = 'шт', // 2026-11-08: единица НОВОГО товара (у товара из базы — из его карточки)
  List<Map<String, Object>> alt = const [], // 2026-11-20: варианты нового товара — дополнительные штрихкоды с названием варианта
  String note = '',
  String brand = '',
}) {
  final sameAlt = old != null && jsonEncode(old.altBarcodes) == jsonEncode(alt);
  final fits = old != null && (product != null ? !old.isNew && old.productId == product.id : old.isNew && old.name == name && old.barcode == barcode && old.unit == unit && sameAlt);
  if (old != null && (fits || camLineLocked(old))) {
    old.qty = qty;
    old.cost = cost;
    if (old.isNew) old.price = price;
    return old;
  }
  return product != null
      ? ReceiveLine(
          productId: product.id,
          name: product.name,
          barcode: product.barcode ?? '',
          unit: product.unit,
          before: product.quantity,
          oldPrice: product.price,
          price: product.price,
          qty: qty,
          cost: cost,
        )
      : ReceiveLine(productId: '', name: name, barcode: barcode, unit: unit, qty: qty, cost: cost, price: price, isNew: true, weight: unitOf(unit)?.weight ?? false, altBarcodes: alt, note: note, brand: brand);
}

/// Связь с сервером есть: лёгкий запрос. Без связи ничего не проводим — список остаётся черновиком на экране.
/// Только «нет ответа вообще» (status == null) считаем отсутствием связи; ответ сервера с ошибкой — это связь.
Future<bool> camReachable(ApiClient api) async {
  try {
    await api.get('api/main/products/list/', query: {'page': 1, 'page_size': 1}, timeout: const Duration(seconds: 4));
    return true;
  } on ApiException catch (e) {
    return e.status != null;
  } catch (_) {
    return false;
  }
}

/// Приход поставщику с неизвестным исходом ещё хранит ключ повтора (24 ч). Пока он есть, «Загрузить на склад» без
/// поставщика тем же составом мог бы прибавить остаток второй раз — сначала повторить тот приход.
Future<bool> camHasPendingReceipt(AppDatabase db) async {
  try {
    final raw = await db.getSetting(AdminReceiveRepository.pendingReceiptKeySetting);
    if (raw == null || raw.isEmpty) return false;
    final at = DateTime.tryParse(((jsonDecode(raw) as Map)['at'] as String?) ?? '');
    return at != null && DateTime.now().difference(at) < const Duration(hours: 24);
  } catch (_) {
    return false;
  }
}

/// 2026-10-27: выбранный файл или фото накладной (байты, имя, тип для ИИ).
class CamPicked {
  final Uint8List bytes;
  final String name;
  final String mime;

  /// Файл слишком большой, чтобы читать его в память: байтов нет.
  final bool tooBig;
  const CamPicked(this.bytes, this.name, {this.mime = 'image/jpeg', this.tooBig = false});
}

/// Куда идёт выбранный файл накладной по расширению: таблицы читает «Загрузить накладную», PDF и фото — ИИ.
enum CamFileRoute { table, ai, oldExcel, unsupported }

/// Файл больше — в ИИ не отправляем (до base64: в Gemini уходит +33 %).
const camMaxAiBytes = 8 * 1024 * 1024;

String _ext(String name) {
  final i = name.lastIndexOf('.');
  return i < 0 ? '' : name.substring(i + 1).toLowerCase().trim();
}

/// Маршрут по расширению: xlsx/csv/xml/txt/tsv — таблица; pdf/jpg/jpeg/png/webp — ИИ; xls — «сохраните как .xlsx».
CamFileRoute camFileRoute(String name) => switch (_ext(name)) {
  'xlsx' || 'csv' || 'xml' || 'txt' || 'tsv' => CamFileRoute.table,
  'pdf' || 'jpg' || 'jpeg' || 'png' || 'webp' => CamFileRoute.ai,
  'xls' => CamFileRoute.oldExcel,
  _ => CamFileRoute.unsupported,
};

/// Тип файла для ИИ: PDF — application/pdf, остальное — картинка.
String camMimeOf(String name) => switch (_ext(name)) {
  'pdf' => 'application/pdf',
  'png' => 'image/png',
  'webp' => 'image/webp',
  _ => 'image/jpeg',
};

/// «Из галереи»: системный выбор фото (Android 13+ — Photo Picker, разрешений не нужно); несколько страниц накладной.
Future<List<CamPicked>> _pickImages() async {
  final shots = await ImagePicker().pickMultiImage(maxWidth: 2400, imageQuality: 85);
  return [for (final x in shots) CamPicked(await x.readAsBytes(), x.name, mime: camMimeOf(x.name))];
}

/// «Из файла»: системный выбор файла (SAF, разрешений не нужно).
Future<CamPicked?> _pickFile() async {
  final files = await FilePicker.pickFiles(type: FileType.custom, allowedExtensions: ['xlsx', 'csv', 'xml', 'txt', 'tsv', 'pdf', 'jpg', 'jpeg', 'png', 'webp']);
  final f = files.firstOrNull;
  if (f == null) return null;
  final len = await f.length();
  // таблицы читаются до InvoiceParser.maxBytes, для ИИ — до camMaxAiBytes; больше любого предела — не читаем в память
  if (len != null && len > InvoiceParser.maxBytes) return CamPicked(Uint8List(0), f.name, tooBig: true);
  return CamPicked(Uint8List.fromList(await f.readAsBytes()), f.name, mime: camMimeOf(f.name));
}

/// 2026-11-20 (владелец: «Асу» и «Асу клубника» — один товар): вариант товара внутри карточки-группы — вкус/цвет, штрихкод, количество.
class _Var {
  String label;
  // штрихкод от ИИ (только с верной контрольной цифрой) и привязанный сканером
  String seenCode;
  String? boundCode;
  double qty;
  _Var({required this.label, this.seenCode = '', this.boundCode, required this.qty});
  String get code => boundCode ?? seenCode;
}

typedef _Target = ({_CamItem x, _Var? v});

class _CamItem {
  final SeenMatch seen;
  // 2026-11-20: варианты одного товара (≥ 2 — карточка-группа): основной код — первого варианта, остальные — дополнительные
  List<_Var> vars = [];
  bool get isGroup => vars.length >= 2;
  Product? product;
  double qty;
  // 2026-10-26 (П0): стабильная строка прихода этой позиции и причина последнего отказа сервера
  ReceiveLine? line;
  String? error;
  final TextEditingController name;
  final TextEditingController cost;
  final TextEditingController price;
  // 2026-10-27 (ревью М-3): что запомнено при выборе варианта в этой позиции (чтобы «Не тот товар» это отменило) и
  // товары, которые кассир отверг («не тот») — в вариантах их больше нет
  String? learnedId;
  List<String> learned = [];
  final Set<String> rejected = {};
  // 2026-11-20 (владелец: «у товара в накладной нет штрихкода — сканировать и привязать»): штрихкод, привязанный к строке сканером.
  // Новый товар создаётся с ним (см. [_lineOf]); у существующего он уже записан в очередь ([StockRepository.queueBarcodeBind]).
  String? boundCode;
  // 2026-11-08: единица НОВОГО товара (из накладной или выбор кассира; по умолчанию «шт»); у товара из базы — единица его карточки
  String unit;
  String get unitCode => product != null ? unitOrPcs(product!.unit) : unitOrPcs(unit);
  // 2026-10-27: товар берётся сам, только если лучший ≥ 0,85 и отрыв от второго ≥ 0,15 ([SeenMatch.picked]); иначе — карточка
  // «Похоже на» с вариантами (раньше порог 0,75: всё слабее уходило в «Новые» и выглядело как «товар не найден»)
  _CamItem(this.seen)
    : product = seen.picked,
      qty = seen.seen.amount, // 2026-11-08: дробное количество из накладной (2,5 кг, 10 л) не округляется
      unit = normalizeUnit(seen.seen.unit),
      name =TextEditingController(text: seen.seen.title),
      cost = TextEditingController(text: seen.seen.labelPrice > 0 ? seen.seen.labelPrice.toStringAsFixed(0) : ''),
      price = TextEditingController() {
    if (seen.seen.variants.length >= 2) {
      vars = [
        for (final v in seen.seen.variants) _Var(label: v.label, seenCode: VisionService.validEan(v.barcode) ? v.barcode : '', qty: v.qty),
      ];
      qty = vars.fold<double>(0, (a, v) => a + v.qty);
    }
  }
}
