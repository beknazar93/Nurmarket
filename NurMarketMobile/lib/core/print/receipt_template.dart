/// 2026-12-13 (просьба владельца: «редактора как в десктопе нету — чека и штрихкода»): шаблон печатного чека — те же блоки, что в «Редакторе чека» кассы ПК
/// (ReceiptTemplate.cs, 1.18.1): упорядоченный список блоков с «Печатать», выравниванием, жирностью, размером (1 — обычный, 2 — высокий, 3 — двойной) и своим текстом.
/// Формат JSON — как в ПК (`{"Version":1,"Blocks":[{"Id","On","Align","Bold","Size","Text"}]}`, ключ общих настроек магазина `ReceiptTemplateJson`), чтобы шаблон
/// кассы читался в телефоне, а шаблон телефона — на кассе. Чего ПК не знает, сохраняется как есть: незнакомые поля и блоки не теряются при чтении и записи.
/// Только телефон: блок «qr» (QR под чеком вместо переключателя) и свои блоки «x_text_N» (текст), «x_line_N» (разделитель), «x_blank_N» (пустая строка);
/// касса ПК такие блоки при чтении отбрасывает — на ней ничего не ломается.
/// Модуль без Flutter — проверяется юнит-тестами (test/receipt_template_1213_test.dart).
library;

import 'dart:convert';

/// Один блок чека.
class ReceiptBlock {
  final String id;
  final bool on;

  /// auto — как сверстал построитель чека; left / center / right.
  final String align;
  final bool bold;

  /// 1 — обычный, 2 — высокий (×2 по высоте), 3 — двойной (×2 по ширине и высоте: в строку влезает вдвое меньше знаков).
  final int size;

  /// Свой текст (блоки «Текст шапки», «Текст подвала» и свои текстовые).
  final String? text;

  /// Поля, которых телефон не знает (их пишет касса новее): сохраняются как есть.
  final Map<String, Object?> extra;

  const ReceiptBlock(this.id, {this.on = true, this.align = 'auto', this.bold = false, this.size = 1, this.text, this.extra = const {}});

  ReceiptBlock copyWith({bool? on, String? align, bool? bold, int? size, Object? text = _keep}) => ReceiptBlock(
    id,
    on: on ?? this.on,
    align: align ?? this.align,
    bold: bold ?? this.bold,
    size: size ?? this.size,
    text: identical(text, _keep) ? this.text : text as String?,
    extra: extra,
  );

  static const _keep = Object();

  /// Блок со своим текстом (ПК: шапка и подвал; телефон: ещё и свои текстовые блоки).
  bool get hasText => ReceiptTemplate.isTextBlock(id);

  /// Все поля как у блока по умолчанию (ничего не менялось).
  bool get isPlain => align == 'auto' && !bold && size == 1 && (text ?? '').trim().isEmpty && extra.isEmpty;

  Map<String, Object?> toJson() => {
    ...extra,
    'Id': id,
    'On': on,
    'Align': align,
    'Bold': bold,
    'Size': size,
    'Text': (text ?? '').trim().isEmpty ? null : text,
  };

  @override
  bool operator ==(Object other) => other is ReceiptBlock && jsonEncode(toJson()) == jsonEncode(other.toJson());

  @override
  int get hashCode => jsonEncode(toJson()).hashCode;
}

/// Шаблон чека: упорядоченный список блоков.
class ReceiptTemplate {
  final int version;
  final List<ReceiptBlock> blocks;
  final Map<String, Object?> extra;

  const ReceiptTemplate({this.version = 1, this.blocks = const [], this.extra = const {}});

  // Блоки кассы ПК.
  static const title = 'title', headerText = 'header_text', store = 'store', meta = 'meta', notes = 'notes', items = 'items';
  static const totals = 'totals', total = 'total', status = 'status', warranty = 'warranty', footer = 'footer', footerText = 'footer_text';

  /// Только телефон: QR под чеком (раньше — только переключатель «QR под чеком»).
  static const qr = 'qr';

  /// Порядок «как до редактора» (чек печатается байт в байт как раньше). У ПК порядок другой (название чека — первым), поэтому «как до редактора» — свой.
  static const defaultOrder = [headerText, store, title, meta, notes, items, totals, total, status, warranty, footer, footerText, qr];

  /// Блоки, которые знает касса ПК (при записи для всех касс уходят только они).
  static const pcIds = {title, headerText, store, meta, notes, items, totals, total, status, warranty, footer, footerText};

  static bool isTextBlock(String id) => id == headerText || id == footerText || id.startsWith('x_text');
  static bool isCustomId(String id) => id.startsWith('x_');
  static bool isLine(String id) => id.startsWith('x_line');
  static bool isBlank(String id) => id.startsWith('x_blank');

  /// Нельзя выключить: позиции (название, количество, цена), ИТОГО с оплатой и сдачей, фискальные поля и пометка «без связи». У ПК их выключить можно — телефон строже.
  static bool canTurnOff(String id) => id != items && id != total && id != status;

  /// Блок, который в чеке телефона ничего не печатает (данных нет): в списке редактора не показывается, но место в порядке и поля сохраняются.
  static bool isHidden(String id) => id == warranty;

  static const maxTextLines = 6;
  static const maxTextChars = 400;
  static const maxJsonBytes = 16 * 1024;
  static const maxCustomBlocks = 12;

  static ReceiptTemplate defaults() => ReceiptTemplate(blocks: [for (final id in defaultOrder) ReceiptBlock(id, on: !isTextBlock(id))]);

  ReceiptBlock? block(String id) {
    for (final b in blocks) {
      if (b.id == id) return b;
    }
    return null;
  }

  /// Блок есть и включён (нет блока — как включённый стандартный: так печатал бы шаблон без него после дополнения).
  bool isOn(String id) => block(id)?.on ?? !isTextBlock(id);

  /// Текст блока, если он включён; иначе пусто.
  String textOf(String id) {
    final b = block(id);
    return b == null || !b.on ? '' : (b.text ?? '');
  }

  ReceiptTemplate copyWith({List<ReceiptBlock>? blocks}) => ReceiptTemplate(version: version, blocks: blocks ?? this.blocks, extra: extra);

  ReceiptTemplate withBlock(String id, ReceiptBlock Function(ReceiptBlock b) f) =>
      copyWith(blocks: [for (final b in blocks) b.id == id ? f(b) : b]);

  /// Свой текст блока: включает блок, когда текст не пустой (как ПК: «набрал текст — блок включился»), и выключает, когда текст стёрт.
  ReceiptTemplate withText(String id, String text) {
    final t = _limit(text, maxTextLines, maxTextChars);
    final has = t.trim().isNotEmpty;
    // у телефона свой текст шапки и подвала всегда стоял по центру — новый текст тоже по центру, пока владелец не выберет иначе
    return withBlock(id, (b) => b.copyWith(text: has ? t : null, on: has, align: has && b.align == 'auto' ? 'center' : b.align));
  }

  /// Все блоки одного размера (быстрый переключатель «Крупный чек»).
  ReceiptTemplate withAllSize(int size) => copyWith(blocks: [for (final b in blocks) b.copyWith(size: size)]);

  /// Все блоки двойного размера (прежний «Крупный текст»).
  bool get isLarge => blocks.isNotEmpty && blocks.every((b) => b.size == 3);

  /// Порядок и включённость как у стандартного, остальное неважно (по этому правилу печатаются все линии-разделители как раньше).
  bool get sameOrderAsDefault {
    final d = defaults();
    if (blocks.length != d.blocks.length) return false;
    for (var i = 0; i < d.blocks.length; i++) {
      if (blocks[i].id != d.blocks[i].id || blocks[i].on != d.blocks[i].on) return false;
    }
    return true;
  }

  /// Шаблон равен стандартному — чек печатается как раньше.
  bool get isDefault {
    if (!sameOrderAsDefault || extra.isNotEmpty) return false;
    return blocks.every((b) => b.isPlain);
  }

  /// Приведение к допустимому виду: незнакомые блоки остаются (но не печатаются), недостающие известные добавляются в конец, значения — в границы, тексты — по длине.
  ReceiptTemplate normalized() {
    final seen = <String>{};
    final out = <ReceiptBlock>[];
    for (final b in blocks) {
      if (b.id.isEmpty || !seen.add(b.id)) continue;
      final known = pcIds.contains(b.id) || b.id == qr || isCustomId(b.id);
      final align = const {'left', 'center', 'right'}.contains(b.align) ? b.align : 'auto';
      var on = b.on;
      if (!canTurnOff(b.id)) on = true;
      out.add(
        ReceiptBlock(
          b.id,
          on: on,
          align: align,
          bold: b.bold,
          size: b.size.clamp(1, 3),
          text: known && isTextBlock(b.id) ? _nullIfBlank(_limit(b.text ?? '', maxTextLines, maxTextChars)) : b.text,
          extra: b.extra,
        ),
      );
    }
    for (final id in defaultOrder) {
      if (!seen.contains(id)) out.add(ReceiptBlock(id, on: !isTextBlock(id)));
    }
    // своих блоков не больше предела (лишние с конца отбрасываются)
    var custom = 0;
    final cut = [
      for (final b in out)
        if (!isCustomId(b.id) || ++custom <= maxCustomBlocks) b,
    ];
    return ReceiptTemplate(version: version, blocks: cut, extra: extra);
  }

  static String? _nullIfBlank(String s) => s.trim().isEmpty ? null : s;

  static String _limit(String s, int lines, int chars) {
    final t = s.replaceAll('\r', '').split('\n').map((l) => l.trimRight()).take(lines).join('\n').trim();
    return t.length > chars ? t.substring(0, chars) : t;
  }

  // ── JSON (формат кассы ПК) ──

  Map<String, Object?> toJson() => {...extra, 'Version': version, 'Blocks': [for (final b in blocks) b.toJson()]};

  String toJsonString() => jsonEncode(toJson());

  /// Только то, что знает касса ПК: 12 её блоков (свои блоки телефона отбрасываются), порядок сохраняется.
  ReceiptTemplate get pcOnly => ReceiptTemplate(version: version, blocks: [for (final b in blocks) if (pcIds.contains(b.id) || !(b.id == qr || isCustomId(b.id))) b], extra: extra);

  /// Как касса: `ReceiptTemplate.TryParse`. Пусто, не JSON или больше 16 КБ — null. [fill] — добавить недостающие блоки и привести значения.
  static ReceiptTemplate? tryParse(Object? raw, {bool fill = true}) {
    try {
      Object? m = raw;
      if (m is String) {
        if (m.trim().isEmpty || utf8.encode(m).length > maxJsonBytes) return null;
        m = jsonDecode(m);
      }
      if (m is! Map) return null;
      final list = m['Blocks'];
      if (list is! List) return null;
      final blocks = <ReceiptBlock>[];
      for (final e in list) {
        if (e is! Map) continue;
        final id = e['Id'];
        if (id is! String) continue;
        final extra = <String, Object?>{};
        e.forEach((k, v) {
          if (!const {'Id', 'On', 'Align', 'Bold', 'Size', 'Text'}.contains(k)) extra['$k'] = v;
        });
        blocks.add(
          ReceiptBlock(
            id,
            on: e['On'] != false,
            align: e['Align'] is String ? e['Align'] as String : 'auto',
            bold: e['Bold'] == true,
            size: (e['Size'] as num?)?.toInt() ?? 1,
            text: e['Text'] is String ? e['Text'] as String : null,
            extra: extra,
          ),
        );
      }
      final extra = <String, Object?>{};
      m.forEach((k, v) {
        if (k != 'Version' && k != 'Blocks') extra['$k'] = v;
      });
      final t = ReceiptTemplate(version: (m['Version'] as num?)?.toInt() ?? 1, blocks: blocks, extra: extra);
      return fill ? t.normalized() : t;
    } catch (_) {
      return null;
    }
  }

  /// Шаблон из прежнего «Вида чека» телефона (до редактора блоков): свой текст сверху и снизу — по центру, «Крупный текст» — все блоки двойного размера.
  /// Чек по такому шаблону печатается так же, как печатал прежний вид.
  static ReceiptTemplate fromLegacy({String headerText = '', String footerText = '', bool large = false}) {
    var t = defaults();
    if (headerText.trim().isNotEmpty) t = t.withBlock(ReceiptTemplate.headerText, (b) => b.copyWith(on: true, text: headerText, align: 'center'));
    if (footerText.trim().isNotEmpty) t = t.withBlock(ReceiptTemplate.footerText, (b) => b.copyWith(on: true, text: footerText, align: 'center'));
    if (large) t = t.withAllSize(3);
    return t.normalized();
  }

  @override
  bool operator ==(Object other) => other is ReceiptTemplate && other.toJsonString() == toJsonString();

  @override
  int get hashCode => toJsonString().hashCode;
}
