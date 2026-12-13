/// 2026-10-20, владелец: «в мобилке исправь подключение к принтерам». Чек на термопринтер — команды ESC/POS
/// (Xprinter, GOOJPRT, Sunmi, HPRT и др.): 58 мм — 32 знака в строке, 80 мм — 48 (шрифт A).
/// Кириллица — однобайтовой таблицей CP866 (ESC t 17) или CP1251 (ESC t 46); без «FS .» многие китайские
/// принтеры печатают русские буквы иероглифами, поэтому он посылается сразу после ESC @.
/// Модуль без Flutter — проверяется юнит-тестами (test/escpos_test.dart).
library;

import 'dart:typed_data';

import '../../features/receipt/receipt.dart';
import '../util/ui.dart' show money, qtyText;
import 'label_barcode.dart';
import 'label_bitmap.dart' show MonoBitmap;
import 'receipt_style.dart';
import 'receipt_template.dart';

/// Кодировка кириллицы на принтере.
enum PrinterCodepage { cp866, cp1251 }

/// Номер таблицы для ESC t по умолчанию (Epson и большинство китайских принтеров).
int defaultCodeTable(PrinterCodepage c) => c == PrinterCodepage.cp866 ? 17 : 46;

/// Знаков в строке: 58 мм — 32, 80 мм — 48.
int lineWidth(int paperMm) => paperMm >= 80 ? 48 : 32;

// Буквы, которых нет ни в CP866, ни в CP1251: кыргызские, турецкие, узбекские, типографские знаки.
const _fallback = <String, String>{
  'Ң': 'Н', 'ң': 'н', 'Ө': 'О', 'ө': 'о', 'Ү': 'У', 'ү': 'у',
  'Ş': 'S', 'ş': 's', 'Ğ': 'G', 'ğ': 'g', 'İ': 'I', 'ı': 'i', 'Ç': 'C', 'ç': 'c', 'Ö': 'O', 'ö': 'o', 'Ü': 'U', 'ü': 'u',
  'ʻ': "'", 'ʼ': "'", '‘': "'", '’': "'", '“': '"', '”': '"', '×': 'x', '−': '-', '–': '-', '—': '-', '…': '...',
  ' ': ' ', ' ': ' ', '✓': 'v', '₽': 'р', 'Ә': 'А', 'ә': 'а', 'Қ': 'К', 'қ': 'к', 'Ғ': 'Г', 'ғ': 'г', 'Ҳ': 'Х', 'ҳ': 'х',
  'Ў': 'У', 'ў': 'у', 'Ұ': 'У', 'ұ': 'у', 'Һ': 'Х', 'һ': 'х',
};

/// Один символ в байт таблицы; null — символа в таблице нет.
int? _cp866(int r) {
  if (r < 0x80) return r;
  if (r >= 0x0410 && r <= 0x042F) return 0x80 + (r - 0x0410); // А–Я
  if (r >= 0x0430 && r <= 0x043F) return 0xA0 + (r - 0x0430); // а–п
  if (r >= 0x0440 && r <= 0x044F) return 0xE0 + (r - 0x0440); // р–я
  return switch (r) {
    0x0401 => 0xF0, // Ё
    0x0451 => 0xF1, // ё
    0x00B0 => 0xF8, // °
    0x00B7 => 0xFA, // ·
    0x2116 => 0xFC, // №
    _ => null,
  };
}

int? _cp1251(int r) {
  if (r < 0x80) return r;
  if (r >= 0x0410 && r <= 0x044F) return 0xC0 + (r - 0x0410); // А–я
  return switch (r) {
    0x0401 => 0xA8, // Ё
    0x0451 => 0xB8, // ё
    0x2116 => 0xB9, // №
    0x00B7 => 0xB7, // ·
    0x00B0 => 0xB0, // °
    0x00AB => 0xAB, // «
    0x00BB => 0xBB, // »
    _ => null,
  };
}

/// Строка → байты принтера. Неизвестный символ — «?», чтобы чек не ломался.
Uint8List encodeText(String s, PrinterCodepage cp) {
  final out = <int>[];
  for (final ch in s.runes) {
    var c = String.fromCharCode(ch);
    c = _fallback[c] ?? c;
    for (final r in c.runes) {
      out.add((cp == PrinterCodepage.cp866 ? _cp866(r) : _cp1251(r)) ?? 0x3F);
    }
  }
  return Uint8List.fromList(out);
}

/// Перенос по словам под ширину ленты; длинное слово режется.
List<String> wrapText(String text, int width) {
  final out = <String>[];
  for (final para in text.split('\n')) {
    var line = '';
    for (var w in para.split(RegExp(r'\s+')).where((w) => w.isNotEmpty)) {
      while (w.length > width) {
        if (line.isNotEmpty) {
          out.add(line);
          line = '';
        }
        out.add(w.substring(0, width));
        w = w.substring(width);
      }
      if (line.isEmpty) {
        line = w;
      } else if (line.length + 1 + w.length <= width) {
        line = '$line $w';
      } else {
        out.add(line);
        line = w;
      }
    }
    out.add(line);
  }
  return out;
}

/// Слева текст, справа сумма — ровно [width] знаков; не влезает — текст переносится, сумма на последней строке.
List<String> twoColumns(String left, String right, int width) {
  if (right.length >= width) return [...wrapText(left, width), right.substring(0, width)];
  final room = width - right.length - 1;
  final lines = wrapText(left, room < 1 ? 1 : room);
  final last = lines.removeLast();
  return [...lines, '$last${' ' * (width - last.length - right.length)}$right'];
}

String centerText(String s, int width) => s.length >= width ? s : '${' ' * ((width - s.length) ~/ 2)}$s';

/// Часть печатного чека: строка или QR (порядок частей — порядок блоков чека).
abstract interface class ReceiptPart {}

/// Строка чека с оформлением. 2026-12-13 (редактор чека): [right] — по правому краю, [tall] — двойная высота при обычной ширине (у ПК размер «Высокий»);
/// [big] — двойная ширина и высота.
class PrintLine implements ReceiptPart {
  final String text;
  final bool bold;
  final bool big;
  final bool center;
  final bool right;
  final bool tall;
  const PrintLine(this.text, {this.bold = false, this.big = false, this.center = false, this.right = false, this.tall = false});
}

/// QR под чеком как часть чека: подпись над ним и выравнивание блока «QR».
class ReceiptQrPart implements ReceiptPart {
  final String data;
  final String caption;
  final bool big;
  final bool bold;

  /// 0 — слева, 1 — по центру, 2 — справа.
  final int align;
  const ReceiptQrPart(this.data, this.caption, {this.big = false, this.bold = false, this.align = 1});
}

/// Команды ESC/POS.
class EscPos {
  final PrinterCodepage codepage;
  final int codeTable;
  final _b = BytesBuilder();
  EscPos(this.codepage, {int? codeTable}) : codeTable = codeTable ?? defaultCodeTable(codepage) {
    _b.add([0x1B, 0x40]); // ESC @ — сброс
    _b.add([0x1C, 0x2E]); // FS . — выключить китайский двухбайтовый режим (иначе кириллица — иероглифами)
    _b.add([0x1B, 0x74, this.codeTable]); // ESC t n — таблица символов
  }

  void line(PrintLine l) {
    _b.add([0x1B, 0x61, l.right ? 2 : (l.center ? 1 : 0)]); // ESC a — выравнивание
    _b.add([0x1B, 0x45, l.bold ? 1 : 0]); // ESC E — жирный
    _b.add([0x1D, 0x21, l.big ? 0x11 : (l.tall ? 0x01 : 0x00)]); // GS ! — двойная ширина и высота (или только высота)
    _b.add(encodeText(l.text, codepage));
    _b.add([0x0A]);
  }

  void text(String s, {bool bold = false, bool big = false, bool center = false}) => line(PrintLine(s, bold: bold, big: big, center: center));

  /// 2026-10-22 (мобилка, админ): П6 — импульс денежного ящика (ящик подключён к принтеру, разъём DK), как на ПК
  /// (EscPosCommands.WriteOpenCashDrawer + WriteRealtimeDrawerPulse): ESC p m 25 250 и следом DLE DC4 1 m 2 — второй
  /// выполняется сразу, даже пока принтер допечатывает чек. [pin]: 0 — контакт 2, 1 — контакт 5.
  void openDrawer({int pin = 0}) {
    final m = pin == 1 ? 1 : 0;
    _b.add([0x1B, 0x70, m, 25, 250]);
    _b.add([0x10, 0x14, 0x01, m, 2]);
  }

  /// 2026-10-22 (мобилка, админ): П6 — QR-код командой принтера GS ( k (модель 2, коррекция M), по центру.
  /// Принтеры без QR эти байты пропускают. Длинная строка (> 700 байт) не печатается — QR вышел бы нечитаемым.
  void qr(String data, {int size = 6, int align = 1}) {
    final d = data.codeUnits.where((c) => c < 0x80).toList();
    if (d.isEmpty || d.length > 700) return;
    final n = d.length + 3;
    _b.add([0x1B, 0x61, align.clamp(0, 2)]); // 2026-12-13: выравнивание блока «QR» (по умолчанию по центру, как раньше)
    _b.add([0x1D, 0x28, 0x6B, 0x04, 0x00, 0x31, 0x41, 0x32, 0x00]); // модель 2
    _b.add([0x1D, 0x28, 0x6B, 0x03, 0x00, 0x31, 0x43, size.clamp(1, 16)]); // размер точки
    _b.add([0x1D, 0x28, 0x6B, 0x03, 0x00, 0x31, 0x45, 0x31]); // коррекция M
    _b.add([0x1D, 0x28, 0x6B, n & 0xFF, n >> 8, 0x31, 0x50, 0x30, ...d]); // данные
    _b.add([0x1D, 0x28, 0x6B, 0x03, 0x00, 0x31, 0x51, 0x30]); // печать
    _b.add([0x0A, 0x1B, 0x61, 0]);
  }

  /// 2026-12-13 (печать штрихкодов): штрихкод командой принтера GS k — EAN-13 / EAN-8 (цифры; принтер сам считает контрольную цифру) или Code128 (набор B).
  /// [height] — высота в точках, [module] — ширина узкой полосы (2–4), цифры печатаются под штрихом. Данные не из ASCII или длиннее 40 знаков не печатаются.
  /// Принтер без этой команды её пропускает. Выравнивание — по центру.
  void barcode(String data, {required LabelBarcodeKind kind, int height = 80, int module = 2}) {
    final d = data.trim();
    if (d.isEmpty || d.length > 40 || d.codeUnits.any((c) => c < 0x20 || c > 0x7E)) return;
    final bytes = d.codeUnits;
    _b.add([0x1B, 0x61, 1]); // по центру
    _b.add([0x1D, 0x48, 0x02]); // GS H 2 — цифры под штрихом
    _b.add([0x1D, 0x66, 0x00]); // GS f 0 — шрифт цифр A
    _b.add([0x1D, 0x68, height.clamp(1, 255)]); // GS h n — высота
    _b.add([0x1D, 0x77, module.clamp(2, 6)]); // GS w n — ширина полосы
    switch (kind) {
      case LabelBarcodeKind.ean13:
        _b.add([0x1D, 0x6B, 0x43, 13, ...bytes.take(13)]); // GS k 67 n d1..dn
      case LabelBarcodeKind.ean8:
        _b.add([0x1D, 0x6B, 0x44, 8, ...bytes.take(8)]); // GS k 68 n d1..dn
      case LabelBarcodeKind.code128:
        // GS k 73 n {B d1..dn: набор B (ASCII 32–127); {B — два служебных знака в длине
        _b.add([0x1D, 0x6B, 0x49, bytes.length + 2, 0x7B, 0x42, ...bytes]);
    }
    _b.add([0x0A, 0x1B, 0x61, 0]);
  }

  /// 2026-12-13 (редактор этикеток): картинка растром GS v 0 (по центру ленты), полосами по 255 строк — чтобы не переполнить буфер принтера.
  void image(MonoBitmap m) {
    _b.add([0x1B, 0x61, 1]);
    final rb = m.rowBytes;
    for (var y0 = 0; y0 < m.height; y0 += 255) {
      final rows = (m.height - y0) < 255 ? m.height - y0 : 255;
      _b.add([0x1D, 0x76, 0x30, 0x00, rb & 0xFF, rb >> 8, rows & 0xFF, rows >> 8]);
      _b.add(m.bytes.sublist(y0 * rb, (y0 + rows) * rb));
    }
    _b.add([0x1B, 0x61, 0]);
  }

  /// Протяжка и отрезка (у принтера без ножа GS V просто игнорируется).
  void feedAndCut({int lines = 4}) {
    _b.add([0x1B, 0x61, 0, 0x1D, 0x21, 0, 0x1B, 0x45, 0]);
    _b.add([0x1B, 0x64, lines]); // ESC d n
    _b.add([0x1D, 0x56, 0x42, 0x00]); // GS V B 0 — частичная отрезка
  }

  Uint8List bytes() => _b.toBytes();
}

/// Чек строками под ширину ленты — то же содержание, что Receipt.toText (реквизиты по нормам КР).
/// 2026-12-13 («Вид чека»): [style] — что показывать и свой текст; null или [ReceiptStyle.standard] — прежние строки без изменений. Предпросмотр в редакторе
/// и печать берут строки отсюда, поэтому на экране то же, что на бумаге. QR сюда не входит — см. [receiptParts].
List<PrintLine> receiptLines(Receipt r, int width, {ReceiptStyle? style}) => receiptParts(r, width, style: style).whereType<PrintLine>().toList();

/// 2026-12-13 (редактор чека как на ПК): чек по блокам. Блоки идут в порядке шаблона ([ReceiptStyle.effectiveTemplate]); у каждого свои выравнивание, жирность, размер
/// (3 — двойной: строка вдвое короче, как «Крупный текст») и свой текст. Разделители «----» стоят перед «Названием чека», «Позициями», «Скидками/ИТОГО» и «Спасибо» —
/// как в чеке до редактора; при стандартном порядке чек печатается байт в байт как раньше. Позиции, ИТОГО (с округлением, оплатой и сдачей) и фискальные поля/«без связи»
/// выключить нельзя; у фискального чека названия, реквизиты и номер с датой печатаются всегда. [qr] — вставить QR проверки/электронного чека на месте блока «QR».
List<ReceiptPart> receiptParts(Receipt r, int width, {ReceiptStyle? style, bool qr = false}) {
  final st = (style ?? ReceiptStyle.standard).normalized();
  final tpl = st.effectiveTemplate;
  final fiscal = r.fiscal != null; // фискальный чек (есть ФД): реквизиты продавца, номер и дату скрыть нельзя
  final qrData = qr ? receiptQrData(r) : null;
  final out = <ReceiptPart>[];
  String? prev;
  for (final b in tpl.blocks) {
    final id = b.id;
    if (!ReceiptTemplate.pcIds.contains(id) && id != ReceiptTemplate.qr && !ReceiptTemplate.isCustomId(id)) continue; // незнакомый блок новее телефона — не печатаем
    if (id == ReceiptTemplate.warranty) continue; // в чеке телефона гарантии нет
    final forced = fiscal && (id == ReceiptTemplate.title || id == ReceiptTemplate.store || id == ReceiptTemplate.meta);
    if (!b.on && !forced) continue;
    final w = b.size >= 3 ? (width ~/ 2 < 12 ? 12 : width ~/ 2) : width;
    if (id == ReceiptTemplate.qr) {
      if (qrData != null) {
        out.add(ReceiptQrPart(qrData, r.fiscal?.checkUrl != null ? 'Проверка чека' : 'Электронный чек', big: b.size >= 3, bold: b.bold, align: switch (b.align) { 'left' => 0, 'right' => 2, _ => 1 }));
      }
      prev = id;
      continue;
    }
    final dashBefore = switch (id) {
      ReceiptTemplate.title || ReceiptTemplate.items || ReceiptTemplate.totals || ReceiptTemplate.footer => true,
      ReceiptTemplate.total => prev != ReceiptTemplate.totals,
      _ => false,
    };
    if (dashBefore) out.add(PrintLine('-' * w, big: b.size >= 3));
    for (final l in _blockLines(b, r, st, w, fiscal)) {
      out.addAll(_styled(l, b, w));
    }
    prev = id;
  }
  if (tpl.sameOrderAsDefault) return out;
  // порядок изменён: двойные «----» подряд сливаются, разделитель в самом начале и в самом конце не нужен
  bool rule(ReceiptPart p) => p is PrintLine && p.text.isNotEmpty && !p.text.contains(RegExp(r'[^-]'));
  final tidy = <ReceiptPart>[];
  for (final p in out) {
    if (rule(p) && (tidy.isEmpty || rule(tidy.last))) continue;
    tidy.add(p);
  }
  while (tidy.isNotEmpty && rule(tidy.last)) {
    tidy.removeLast();
  }
  return tidy;
}

/// Оформление строки блоком: выравнивание, жирность, размер; у двойного размера строка, что не влезла в половину ширины, переносится (столбцы ровно в ширину не трогаем).
Iterable<PrintLine> _styled(PrintLine l, ReceiptBlock b, int w) sync* {
  var center = l.center;
  var right = false;
  switch (b.align) {
    case 'left':
      center = false;
    case 'center':
      center = true;
    case 'right':
      center = false;
      right = true;
  }
  for (final part in b.size >= 3 && l.text.length > w ? wrapText(l.text, w) : [l.text]) {
    yield PrintLine(part, bold: l.bold || b.bold, big: b.size >= 3, tall: b.size == 2, center: center, right: right);
  }
}

/// Строки одного блока чека на ширину [w] знаков, как их сверстал бы построитель чека до оформления блоком.
List<PrintLine> _blockLines(ReceiptBlock b, Receipt r, ReceiptStyle st, int w, bool fiscal) {
  final out = <PrintLine>[];
  void wrap(String s, {bool bold = false, bool center = false}) => out.addAll(wrapText(s, w).map((x) => PrintLine(x, bold: bold, center: center)));
  void cols(String l, String v, {bool bold = false}) => out.addAll(twoColumns(l, v, w).map((x) => PrintLine(x, bold: bold)));
  switch (b.id) {
    case ReceiptTemplate.headerText:
    case ReceiptTemplate.footerText:
      if ((b.text ?? '').isNotEmpty) wrap(b.text!);
    case ReceiptTemplate.store:
      if (st.showShop || fiscal) wrap(r.shop, bold: true, center: true);
      if (r.inn.isNotEmpty) out.add(PrintLine('ИНН ${r.inn}', center: true));
      if (r.address.isNotEmpty && (st.showAddress || fiscal)) wrap(r.address, center: true);
      if (st.phone.isNotEmpty) wrap('Тел. ${st.phone}', center: true);
    case ReceiptTemplate.title:
      wrap(r.title, bold: true, center: true);
    case ReceiptTemplate.meta:
      if (st.showNumber || fiscal) out.add(PrintLine('Чек № ${r.numberText}${r.shift.isEmpty ? '' : ' · смена № ${r.shift}'}'));
      if (st.showDate || fiscal) out.add(PrintLine(r.dateText));
      if (r.cashier.isNotEmpty && st.showCashier) wrap('Кассир: ${r.cashier}');
      if (r.cashbox.isNotEmpty && st.showCashbox) wrap('Касса: ${r.cashbox}');
      // 2026-11-28 (П2): продавец, телефон покупателя — если сервер их прислал
      if (r.seller.isNotEmpty) wrap('Продавец: ${r.seller}');
      if (r.client.isNotEmpty && st.showClient) wrap('Покупатель: ${r.client}');
      if (r.clientPhone.isNotEmpty && st.showClient) wrap('Тел. покупателя: ${r.clientPhone}');
    case ReceiptTemplate.notes:
      if (r.note.isNotEmpty) wrap('Заметка: ${r.note}');
    case ReceiptTemplate.items:
      for (var i = 0; i < r.lines.length; i++) {
        final l = r.lines[i];
        wrap('${i + 1}. ${l.name}');
        if (l.article.isNotEmpty && st.showArticle) wrap('   ${l.articleText}');
        final qty = l.unit == 'кг' || l.unit == 'kg' ? l.qty.toStringAsFixed(3).replaceAll('.', ',') : qtyText(l.qty);
        cols('  $qty${l.unit.isEmpty ? '' : ' ${l.unit}'} x ${money(l.price)}', money(l.printedGross));
        if (l.discount > 0 && st.showDiscounts) cols('  скидка', '-${money(l.discount)}');
      }
    case ReceiptTemplate.totals:
      if (r.discount > 0 && st.showDiscounts) cols('Скидка', '-${money(r.discount)}');
    case ReceiptTemplate.total:
      if (r.weightRounding.abs() >= 0.005) cols('Округление', roundingSigned(r.weightRounding, ascii: true)); // 2026-11-05 (М4-14, М6-06)
      cols('ИТОГО', '${money(r.total)} сом', bold: true);
      // 2026-10-22 (мобилка, деньги): долг — внесено / долг / «Вернуть до».
      for (final (k, v) in r.paymentLines) {
        cols(k, v);
      }
      if (r.change > 0) cols('Сдача', money(r.change));
    case ReceiptTemplate.status:
      final f = r.fiscal;
      if (f != null) {
        out.add(PrintLine('-' * w));
        for (final t in f.taxes) {
          cols(t.name, money(t.amount));
        }
        if (f.regNumber.isNotEmpty) out.add(PrintLine('РН ККМ: ${f.regNumber}'));
        if (f.fiscalModule.isNotEmpty) out.add(PrintLine('ФМ: ${f.fiscalModule}'));
        wrap('ФД: ${f.fd}${f.fpd.isEmpty ? '' : '  ФПД: ${f.fpd}'}');
      }
      if (r.offline) wrap('Чек сохранён без связи — уйдёт на сервер сам');
    case ReceiptTemplate.footer:
      out.add(const PrintLine('Спасибо за покупку!', center: true));
    default:
      if (ReceiptTemplate.isLine(b.id)) {
        out.add(PrintLine('-' * w));
      } else if (ReceiptTemplate.isBlank(b.id)) {
        out.add(const PrintLine(''));
      } else if (ReceiptTemplate.isTextBlock(b.id) && (b.text ?? '').isNotEmpty) {
        wrap(b.text!);
      }
  }
  return out;
}

/// 2026-10-22 (мобилка, админ): П6 — что зашить в QR на бумаге: проверка фискального чека или электронный чек.
String? receiptQrData(Receipt r) {
  final u = (r.fiscal?.checkUrl ?? r.eReceiptUrl ?? '').trim();
  return u.isEmpty ? null : u;
}

/// Ящик открывается только при наличных (или смешанной) оплате продажи — как TryOpenCashDrawerAfterSale на ПК.
bool receiptNeedsDrawer(Receipt r) => !r.isReturn && (r.payment == 'cash' || r.payment == 'mixed');

/// Готовые байты чека для принтера. [qr] — QR проверки/электронного чека под чеком; [openDrawer] — импульс ящика
/// после отрезки (в том же задании, без сброса принтера — чек не обрывается).
/// 2026-12-13 («Вид чека»): [style] — вид чека и число копий ([ReceiptStyle.copies] — копии идут одним заданием, ящик открывается один раз, после последней).
Uint8List receiptToEscPos(
  Receipt r, {
  int paperMm = 58,
  PrinterCodepage codepage = PrinterCodepage.cp866,
  int? codeTable,
  bool qr = true,
  bool openDrawer = false,
  int drawerPin = 0,
  ReceiptStyle? style,
}) {
  final st = (style ?? ReceiptStyle.standard).normalized();
  final p = EscPos(codepage, codeTable: codeTable);
  // 2026-12-13: QR стоит там, где блок «QR» шаблона (по умолчанию — в самом конце, как раньше)
  final parts = receiptParts(r, lineWidth(paperMm), style: st, qr: qr);
  for (var copy = 0; copy < st.copies; copy++) {
    for (final part in parts) {
      if (part is PrintLine) {
        p.line(part);
      } else if (part is ReceiptQrPart) {
        p.line(PrintLine(part.caption, bold: part.bold, big: part.big, center: part.align == 1, right: part.align == 2));
        p.qr(part.data, size: paperMm >= 80 ? 7 : 5, align: part.align);
      }
    }
    p.feedAndCut();
  }
  if (openDrawer) p.openDrawer(pin: drawerPin);
  return p.bytes();
}

/// Только импульс ящика (кнопка проверки в настройках): со сбросом ESC @, как на ПК, — принтер без дела.
Uint8List drawerPulse({int pin = 0}) => (BytesBuilder()
      ..add([0x1B, 0x40])
      ..add([0x1B, 0x70, pin == 1 ? 1 : 0, 25, 250]))
    .toBytes();

/// Пробная страница: ширина ленты, кириллица и обе таблицы — по ней видно, что выбрать.
Uint8List testPage({int paperMm = 58, PrinterCodepage codepage = PrinterCodepage.cp866, int? codeTable, String title = 'NurCRM'}) {
  final w = lineWidth(paperMm);
  final p = EscPos(codepage, codeTable: codeTable)
    ..text(title, bold: true, big: true, center: true)
    ..text('Проверка печати', bold: true, center: true)
    ..text('-' * w)
    ..text('Лента $paperMm мм: $w знаков')
    ..text('1234567890' * (w ~/ 10) + '1234567890'.substring(0, w % 10))
    ..text('Таблица: ${codepage == PrinterCodepage.cp866 ? 'CP866' : 'CP1251'} (ESC t ${codeTable ?? defaultCodeTable(codepage)})')
    ..text('АБВГДЕЁЖЗИЙКЛМНОПРСТУФХЦЧШЩЪЫЬЭЮЯ')
    ..text('абвгдеёжзийклмнопрстуфхцчшщъыьэюя')
    ..text('№ 0123456789 · сом');
  for (final s in twoColumns('Картошка 0,500 кг x 40', '20', w)) {
    p.text(s);
  }
  p
    ..text('-' * w)
    ..text('Буквы видны — принтер настроен.', center: true)
    ..feedAndCut();
  return p.bytes();
}
