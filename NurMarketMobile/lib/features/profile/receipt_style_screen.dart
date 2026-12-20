import 'dart:async';
import 'dart:math' as math;

import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:qr_flutter/qr_flutter.dart';

import '../../core/api/session_store.dart';
import '../../core/print/escpos.dart';
import '../../core/print/kassa_settings.dart';
import '../../core/print/printer_service.dart';
import '../../core/print/receipt_style.dart';
import '../../core/print/receipt_template.dart';
import '../../core/providers.dart';
import '../../core/util/ui.dart';
import '../receipt/receipt.dart';
import 'printer_settings.dart' show printerProblemText;

/// 2026-12-13 (просьба владельца: «редактор чека тоже добавь в мобилку»): Профиль → «Принтер чеков» → «Вид чека». Что показывать на ленте, свой текст сверху
/// и снизу, размер текста, число копий; живой предпросмотр для 58 и 80 мм — теми же строками ([receiptLines]), что уходят на печать;
/// «Проверить печать» (образец чека на настоящий принтер) и «Вернуть как было». Вид хранится на устройстве; «Подхватить с кассы ПК» берёт из общих
/// настроек магазина то, что можно (название, адрес, номер, дата, свой текст шапки и подвала).
/// Кто правит: владелец, администратор и сотрудник с доступом к «Настройкам».
bool canEditReceiptStyle(Session? s) => s != null && (s.isOwner || s.isAdmin || s.can(Session.viewSettings));

/// Образец чека для предпросмотра и «Проверить печать»: ваши название, адрес, ИНН и кассир, товары придуманы (в кассе ПК то же).
Receipt sampleReceipt(Session? s) => Receipt(
  shop: (s?.companyName ?? '').trim().isEmpty ? 'NurCRM' : s!.companyName.trim(),
  inn: s?.companyInn ?? '',
  address: s?.companyAddress ?? '',
  number: '1',
  shift: '1',
  at: DateTime.now(),
  cashier: s?.userName ?? '',
  cashbox: s?.cashboxName ?? '',
  client: 'Айгерим',
  clientPhone: '+996 555 123 456',
  lines: const [
    ReceiptLine(name: 'Картошка', qty: 0.5, unit: 'кг', price: 40, total: 20),
    ReceiptLine(name: 'Макароны «Макфа» спагетти 450 г', qty: 2, unit: 'шт', price: 85, discount: 10, total: 160, article: 'CZ-031'),
  ],
  discount: 10,
  total: 180,
  received: 200,
  change: 20,
  eReceiptUrl: 'https://app.nurcrm.kg/c/sample',
);

/// Лента на экране: строки [lines] как их напечатает принтер (бумага [paperMm]); крупные строки вдвое крупнее. Не выходит за экран: лента сужается целиком.
class ReceiptPaperPreview extends StatelessWidget {
  final List<PrintLine> lines;
  final int paperMm;
  final String? qrData;
  final String? qrCaption;

  /// 2026-12-13: после какой по счёту строки стоит QR (null — в конце); qrAlign: 0 — слева, 1 — по центру, 2 — справа.
  final int? qrAfter;
  final int qrAlign;
  const ReceiptPaperPreview({super.key, required this.lines, required this.paperMm, this.qrData, this.qrCaption, this.qrAfter, this.qrAlign = 1});

  Widget _qr(TextStyle base) => Column(
    crossAxisAlignment: CrossAxisAlignment.stretch,
    children: [
      const SizedBox(height: 8),
      if (qrCaption != null) Text(qrCaption!, textAlign: qrAlign == 0 ? TextAlign.left : (qrAlign == 2 ? TextAlign.right : TextAlign.center), style: base),
      const SizedBox(height: 4),
      Align(
        alignment: qrAlign == 0 ? Alignment.centerLeft : (qrAlign == 2 ? Alignment.centerRight : Alignment.center),
        child: QrImageView(key: const Key('receiptPreviewQr'), data: qrData!, size: paperMm >= 80 ? 130 : 100, backgroundColor: Colors.white),
      ),
    ],
  );

  Widget _line(PrintLine l, TextStyle base, double fs) {
    final t = Text(
      l.text.isEmpty ? ' ' : l.text,
      maxLines: 1,
      softWrap: false,
      overflow: TextOverflow.clip,
      textAlign: l.right ? TextAlign.right : (l.center ? TextAlign.center : TextAlign.left),
      style: base.copyWith(fontWeight: l.bold ? FontWeight.w800 : FontWeight.w500, fontSize: l.big ? fs * 2 : fs),
    );
    if (!l.tall) return t;
    // «высокий» размер: та же ширина, вдвое выше
    return SizedBox(height: fs * 1.25 * 2, child: Transform(transform: Matrix4.diagonal3Values(1, 2, 1), alignment: Alignment.topLeft, child: t));
  }

  @override
  Widget build(BuildContext context) {
    final cols = lineWidth(paperMm);
    const fs = 12.0;
    // 2026-12-13 (T2 Mini): ширина знака измеряется, а не задана числом, межбуквенный отступ темы и масштаб шрифта не действуют — иначе
    // на ленте 80 мм у строк пропадал правый край («180 сс» вместо «180 сом»)
    const base = TextStyle(fontFamily: 'monospace', fontSize: fs, height: 1.25, letterSpacing: 0, color: Colors.black, fontWeight: FontWeight.w500);
    double measure(FontWeight w) {
      final tp = TextPainter(text: TextSpan(text: '0' * cols, style: base.copyWith(fontWeight: w)), textDirection: TextDirection.ltr, maxLines: 1)..layout();
      final r = tp.width;
      tp.dispose();
      return r;
    }

    final width = math.max(measure(FontWeight.w500), measure(FontWeight.w800)).ceilToDouble() + 2 + 24;
    return MediaQuery.withNoTextScaling(
      child: FittedBox(
      fit: BoxFit.scaleDown,
      alignment: Alignment.topCenter,
      child: Container(
        key: Key('receiptPaper$paperMm'),
        width: width,
        padding: const EdgeInsets.fromLTRB(12, 12, 12, 16),
        decoration: BoxDecoration(color: Colors.white, borderRadius: BorderRadius.circular(4), border: Border.all(color: const Color(0xFFD0D0D0))),
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.stretch,
          children: [
            if (qrData != null && qrAfter == 0) _qr(base),
            for (var i = 0; i < lines.length; i++) ...[
              _line(lines[i], base, fs),
              if (qrData != null && qrAfter == i + 1) _qr(base),
            ],
            if (qrData != null && (qrAfter == null || qrAfter! > lines.length)) _qr(base),
          ],
        ),
      ),
    ),
    );
  }
}

class ReceiptStyleScreen extends ConsumerStatefulWidget {
  const ReceiptStyleScreen({super.key});
  @override
  ConsumerState<ReceiptStyleScreen> createState() => _ReceiptStyleScreenState();
}

class _ReceiptStyleScreenState extends ConsumerState<ReceiptStyleScreen> {
  ReceiptStyle _saved = ReceiptStyle.standard;
  ReceiptStyle _draft = ReceiptStyle.standard;
  PrinterConfig _cfg = const PrinterConfig();
  bool _loaded = false;
  // 2026-12-19 (аудит 19.12, оптимизация): «идёт операция» — ValueNotifier; блокируются только кнопки, предпросмотр чека не перерисовывается.
  final _busySel = ValueNotifier<bool>(false);
  int _previewMm = 58;
  final _phone = TextEditingController();
  final _header = TextEditingController();
  final _footer = TextEditingController();

  PrinterService get _service => ref.read(printerProvider);

  @override
  void initState() {
    super.initState();
    () async {
      final st = await _service.loadStyle();
      final c = await _service.load();
      if (!mounted) return;
      setState(() {
        _saved = st;
        _draft = st;
        _cfg = c;
        _previewMm = c.paperMm;
        _phone.text = st.phone;
        _header.text = st.headerText;
        _footer.text = st.footerText;
        _loaded = true;
      });
      unawaited(_readServer());
    }();
  }

  @override
  void dispose() {
    _busySel.dispose();
    _phone.dispose();
    _header.dispose();
    _footer.dispose();
    for (final c in _custom.values) {
      c.dispose();
    }
    super.dispose();
  }

  bool get _dirty => _draft != _saved;

  // 2026-12-13 (редактор блоков): отмена и «вернуть» правок черновика
  final _undo = <ReceiptStyle>[];
  final _redo = <ReceiptStyle>[];
  String _sel = ReceiptTemplate.items;
  String? _serverRaw; // что лежало на сервере, когда телефон читал в последний раз (для проверки «не изменилось»)
  bool _serverRead = false;

  void _set(ReceiptStyle s) {
    if (s == _draft) return;
    setState(() {
      _undo.add(_draft);
      if (_undo.length > 60) _undo.removeAt(0);
      _redo.clear();
      _draft = s;
    });
  }

  void _step(List<ReceiptStyle> from, List<ReceiptStyle> to) {
    if (from.isEmpty) return;
    to.add(_draft);
    final s = from.removeLast();
    _syncFields(s);
    setState(() => _draft = s);
  }

  ReceiptTemplate get _tpl => _draft.effectiveTemplate;

  void _editTpl(ReceiptTemplate Function(ReceiptTemplate t) f) => _set(_draft.withTemplate(f(_tpl)));

  Future<void> _save() async {
    final st = _draft.normalized();
    await _service.saveStyle(st);
    if (!mounted) return;
    setState(() {
      _saved = st;
      _draft = st;
    });
    toast(context, context.t5('Вид чека сохранён', 'Чектин көрүнүшү сакталды', 'Chek ko‘rinishi saqlandi', 'Receipt layout saved', 'Fiş görünümü kaydedildi'));
  }

  void _syncFields(ReceiptStyle s) {
    _phone.text = s.phone;
    _header.text = s.headerText;
    _footer.text = s.footerText;
    for (final e in _custom.entries) {
      e.value.text = s.effectiveTemplate.block(e.key)?.text ?? '';
    }
  }

  /// Прочитать шаблон чека кассы ПК (для проверки «не изменился», когда владелец сохраняет для всех касс).
  Future<void> _readServer() async {
    final settings = await KassaSettings.fetch(ref.read(apiProvider));
    if (!mounted || settings == null) return;
    _serverRaw = KassaSettingsWrite.stringOf(settings, 'ReceiptTemplateJson');
    _serverRead = true;
  }

  /// «Сохранить для всех касс»: шаблон (только блоки, которые знает касса ПК) уходит в общие настройки магазина; перед записью сервер читается ещё раз —
  /// изменился с момента чтения — не пишем. Только владелец и администратор, с подтверждением.
  Future<void> _pushAll() async {
    final ok = await confirmAsk(
      context,
      title: context.t5('Сохранить для всех касс?', 'Бардык кассалар үчүн сактообу?', 'Barcha kassalar uchun saqlansinmi?', 'Save for all tills?', 'Tüm kasalar için kaydedilsin mi?'),
      message: context.t5(
        'Порядок и вид блоков чека станут общими для кассы ПК и других устройств магазина.',
        'Чек блокторунун тартиби жана көрүнүшү ПК кассасы жана дүкөндүн башка түзмөктөрү үчүн жалпы болот.',
        'Chek bloklari tartibi va ko‘rinishi PC kassa va do‘konning boshqa qurilmalari uchun umumiy bo‘ladi.',
        'The order and look of receipt blocks will become shared for the PC till and the other devices of the store.',
        'Fiş bloklarının sırası ve görünümü PC kasa ve mağazanın diğer cihazları için ortak olur.',
      ),
      ok: context.t5('Сохранить', 'Сактоо', 'Saqlash', 'Save', 'Kaydet'),
      danger: false,
    );
    if (!ok || !mounted) return;
    _busySel.value = true;
    try {
      if (!_serverRead) {
        await _readServer();
        if (!_serverRead) {
          if (mounted) toast(context, context.t5('Нет связи с сервером', 'Сервер менен байланыш жок', 'Server bilan aloqa yo‘q', 'No connection to the server', 'Sunucu bağlantısı yok'), error: true);
          return;
        }
      }
      final tpl = _tpl.normalized().pcOnly;
      final json = tpl.toJsonString();
      final r = await KassaSettingsWrite.pushIfUnchanged(ref.read(apiProvider), 'ReceiptTemplateJson', json, expected: _serverRaw);
      if (!mounted) return;
      switch (r) {
        case KassaPushResult.ok:
          _serverRaw = json;
          toast(context, context.t5('Сохранено для всех касс', 'Бардык кассалар үчүн сакталды', 'Barcha kassalar uchun saqlandi', 'Saved for all tills', 'Tüm kasalar için kaydedildi'));
        case KassaPushResult.changed:
          _serverRead = false;
          toast(context, context.t5('Шаблон на кассе ПК изменился — нажмите «Подхватить с кассы ПК», посмотрите и повторите', 'ПК кассасындагы шаблон өзгөрдү — «ПК кассасынан алуу» баскычын басып, карап кайра аракет кылыңыз', 'PC kassadagi shablon o‘zgargan — «Kassadan olish» ni bosing, ko‘rib qayta urinib ko‘ring', 'The PC template has changed — press "Take from the PC till", review and retry', 'PC kasadaki şablon değişti — «PC kasadan al» düğmesine basın, inceleyip tekrar deneyin'), error: true);
        case KassaPushResult.forbidden:
          toast(context, context.t5('Нет прав менять общие настройки', 'Жалпы жөндөөлөрдү өзгөртүүгө укук жок', 'Umumiy sozlamalarni o‘zgartirish huquqi yo‘q', 'No right to change shared settings', 'Ortak ayarları değiştirme yetkisi yok'), error: true);
        case KassaPushResult.offline:
        case KassaPushResult.failed:
          toast(context, context.t5('Не удалось сохранить на сервере', 'Серверге сактоо мүмкүн болгон жок', 'Serverga saqlab bo‘lmadi', 'Could not save on the server', 'Sunucuya kaydedilemedi'), error: true);
      }
    } finally {
      if (mounted) _busySel.value = false;
    }
  }

  Future<void> _reset() async {
    final ok = await confirmAsk(
      context,
      title: context.t5('Вернуть как было?', 'Мурункудай кылабызбы?', 'Avvalgidek qaytaramizmi?', 'Restore the original layout?', 'İlk haline getirilsin mi?'),
      message: context.t5(
        'Чек снова будет печататься как раньше: все строки, без своего текста, обычный размер, одна копия.',
        'Чек мурункудай басылат: бардык саптар, өз тексти жок, кадимки өлчөм, бир көчүрмө.',
        'Chek avvalgidek chop etiladi: barcha qatorlar, o‘z matnisiz, oddiy o‘lcham, bitta nusxa.',
        'The receipt will print as before: all lines, no custom text, normal size, one copy.',
        'Fiş eskisi gibi yazdırılır: tüm satırlar, özel metin yok, normal boyut, tek kopya.',
      ),
      ok: context.t5('Вернуть', 'Кайтаруу', 'Qaytarish', 'Restore', 'Geri al'),
      danger: false,
    );
    if (!ok || !mounted) return;
    _syncFields(ReceiptStyle.standard);
    await _service.saveStyle(ReceiptStyle.standard);
    if (!mounted) return;
    setState(() {
      _saved = ReceiptStyle.standard;
      _draft = ReceiptStyle.standard;
    });
    toast(context, context.t5('Чек печатается как раньше', 'Чек мурункудай басылат', 'Chek avvalgidek chop etiladi', 'The receipt prints as before', 'Fiş eskisi gibi yazdırılır'));
  }

  Future<void> _fromKassa() async {
    _busySel.value = true;
    try {
      final settings = await KassaSettings.fetch(ref.read(apiProvider));
      if (settings != null) {
        _serverRaw = KassaSettingsWrite.stringOf(settings, 'ReceiptTemplateJson');
        _serverRead = true;
      }
      final next = ReceiptStyle.fromKassaSettings(_draft, settings);
      if (!mounted) return;
      if (next == null) {
        toast(
          context,
          context.t5(
            'Настроек чека кассы ПК на сервере нет или нет связи',
            'Сервердеги ПК кассасынын чек жөндөөлөрү жок же байланыш жок',
            'Serverda kassa chek sozlamalari yo‘q yoki aloqa yo‘q',
            'No PC receipt settings on the server, or no connection',
            'Sunucuda PC kasa fiş ayarı yok ya da bağlantı yok',
          ),
          error: true,
        );
        return;
      }
      _syncFields(next);
      _set(next);
      toast(
        context,
        context.t5(
          'Взято с кассы ПК. Проверьте и нажмите «Сохранить».',
          'ПК кассасынан алынды. Текшерип «Сактоо» баскычын басыңыз.',
          'Kassadan olindi. Tekshirib «Saqlash» ni bosing.',
          'Taken from the PC till. Check it and press "Save".',
          'PC kasadan alındı. Kontrol edip «Kaydet»e basın.',
        ),
      );
    } finally {
      if (mounted) _busySel.value = false;
    }
  }

  Future<void> _test() async {
    final l = context.l;
    if (!_cfg.ready) {
      toast(context, l.prnErrNotConfigured, error: true);
      return;
    }
    _busySel.value = true;
    try {
      if (_cfg.kind == PrinterKind.bluetooth && !_cfg.sunmi) await _service.ensureBluetooth();
      final r = sampleReceipt(ref.read(sessionProvider));
      // номер и время образца — каждый раз новые: повторное нажатие не считается «тем же чеком» (двойная печать одного чека блокируется)
      await _service.printReceipt(
        Receipt(
          shop: r.shop,
          inn: r.inn,
          address: r.address,
          number: 'ТЕСТ',
          shift: r.shift,
          at: DateTime.now(),
          cashier: r.cashier,
          cashbox: r.cashbox,
          client: r.client,
          clientPhone: r.clientPhone,
          lines: r.lines,
          discount: r.discount,
          total: r.total,
          received: r.received,
          change: r.change,
          eReceiptUrl: r.eReceiptUrl,
        ),
        config: _cfg,
        style: _draft,
      );
      if (mounted) toast(context, l.prnTestSent);
    } on PrinterException catch (e) {
      if (mounted) toast(context, printerProblemText(l, e), error: true);
    } finally {
      if (mounted) _busySel.value = false;
    }
  }

  Future<void> _setQr(bool v) async {
    setState(() => _cfg = _cfg.copyWith(qr: v));
    await _service.save(_cfg);
  }

  @override
  Widget build(BuildContext context) {
    final title = context.t5('Вид чека', 'Чектин көрүнүшү', 'Chek ko‘rinishi', 'Receipt layout', 'Fiş görünümü');
    if (!_loaded) return Scaffold(appBar: ScreenTitle(title), body: const Center(child: CircularProgressIndicator()));
    final session = ref.watch(sessionProvider);
    final can = canEditReceiptStyle(session);
    final wide = MediaQuery.sizeOf(context).width >= 900;
    final settings = _settingsList(can, session);
    final preview = _previewPanel(session);
    return Scaffold(
      appBar: ScreenTitle(title, subtitle: _dirty ? context.t5('Не сохранено', 'Сакталган жок', 'Saqlanmagan', 'Not saved', 'Kaydedilmedi') : null),
      body: wide
          ? Row(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Expanded(flex: 5, child: ListView(padding: const EdgeInsets.fromLTRB(16, 4, 8, 24), children: settings)),
                Expanded(flex: 4, child: ListView(padding: const EdgeInsets.fromLTRB(8, 4, 16, 24), children: [preview])),
              ],
            )
          : ListView(padding: const EdgeInsets.fromLTRB(16, 4, 16, 24), children: [preview, const SizedBox(height: 12), ...settings]),
      bottomNavigationBar: SafeArea(
        child: Padding(
          padding: const EdgeInsets.fromLTRB(16, 8, 16, 12),
          child: Row(
            children: [
              Expanded(
                child: ValueListenableBuilder<bool>(
                  valueListenable: _busySel,
                  builder: (context, busy, child) => OutlinedButton(
                    key: const Key('rsTest'),
                    style: OutlinedButton.styleFrom(minimumSize: const Size.fromHeight(52)),
                    onPressed: busy ? null : _test,
                    child: FittedBox(fit: BoxFit.scaleDown, child: Text(context.l.prnTest, maxLines: 1)),
                  ),
                ),
              ),
              if (can) ...[
                const SizedBox(width: 10),
                Expanded(
                  child: ValueListenableBuilder<bool>(
                    valueListenable: _busySel,
                    builder: (context, busy, child) => FilledButton(
                      key: const Key('rsSave'),
                      style: FilledButton.styleFrom(minimumSize: const Size.fromHeight(52)),
                      onPressed: busy || !_dirty ? null : _save,
                      child: FittedBox(fit: BoxFit.scaleDown, child: Text(context.t5('Сохранить', 'Сактоо', 'Saqlash', 'Save', 'Kaydet'), maxLines: 1)),
                    ),
                  ),
                ),
              ],
            ],
          ),
        ),
      ),
    );
  }

  // ── 2026-12-13: редактор блоков чека (как «Редактор чека» кассы ПК) ──

  String _blockName(String id) {
    String t(String ru, String ky, String uz, String en, String tr) => context.t5(ru, ky, uz, en, tr);
    if (ReceiptTemplate.isLine(id)) return t('Разделитель', 'Бөлгүч', 'Ajratgich', 'Separator', 'Ayırıcı');
    if (ReceiptTemplate.isBlank(id)) return t('Пустая строка', 'Бош сап', 'Bo‘sh qator', 'Empty line', 'Boş satır');
    if (id.startsWith('x_text')) return t('Свой текст', 'Өз тексти', 'O‘z matni', 'Own text', 'Kendi metin');
    return switch (id) {
      ReceiptTemplate.title => t('Название чека', 'Чектин аталышы', 'Chek nomi', 'Receipt title', 'Fiş başlığı'),
      ReceiptTemplate.headerText => t('Текст сверху', 'Үстүндөгү текст', 'Yuqoridagi matn', 'Text at the top', 'Üstteki metin'),
      ReceiptTemplate.store => t('Магазин: название, адрес, телефон', 'Дүкөн: аталышы, дареги, телефону', 'Do‘kon: nom, manzil, telefon', 'Store: name, address, phone', 'Mağaza: ad, adres, telefon'),
      ReceiptTemplate.meta => t('Номер, дата, кассир, покупатель', 'Номери, күнү, кассир, сатып алуучу', 'Raqam, sana, kassir, xaridor', 'Number, date, cashier, customer', 'Numara, tarih, kasiyer, müşteri'),
      ReceiptTemplate.notes => t('Заметка', 'Эскертүү', 'Eslatma', 'Note', 'Not'),
      ReceiptTemplate.items => t('Позиции', 'Позициялар', 'Pozitsiyalar', 'Items', 'Ürünler'),
      ReceiptTemplate.totals => t('Скидка', 'Арзандатуу', 'Chegirma', 'Discount', 'İndirim'),
      ReceiptTemplate.total => t('ИТОГО, оплата, сдача', 'ЖАЛПЫ, төлөм, кайтарым', 'JAMI, to‘lov, qaytim', 'TOTAL, payment, change', 'TOPLAM, ödeme, para üstü'),
      ReceiptTemplate.status => t('Фискальные поля и «без связи»', 'Фискалдык талаалар жана «байланышсыз»', 'Fiskal maydonlar va «aloqasiz»', 'Fiscal fields and "offline"', 'Mali alanlar ve «bağlantısız»'),
      ReceiptTemplate.footer => t('«Спасибо за покупку!»', '«Сатып алганыңыз үчүн рахмат!»', '«Xaridingiz uchun rahmat!»', '"Thank you for your purchase!"', '«Alışverişiniz için teşekkürler!»'),
      ReceiptTemplate.footerText => t('Текст снизу', 'Астындагы текст', 'Pastdagi matn', 'Text at the bottom', 'Alttaki metin'),
      ReceiptTemplate.qr => t('QR под чеком', 'Чектин астындагы QR', 'Chek ostidagi QR', 'QR under the receipt', 'Fişin altında QR'),
      _ => id,
    };
  }

  List<ReceiptBlock> get _visibleBlocks => [for (final b in _tpl.blocks) if (!ReceiptTemplate.isHidden(b.id) && (ReceiptTemplate.pcIds.contains(b.id) || b.id == ReceiptTemplate.qr || ReceiptTemplate.isCustomId(b.id))) b];

  /// Переставить блок [id] на место блока [beforeId] (null — в конец).
  void _moveBlock(String id, String? beforeId) => _editTpl((t) {
    final list = [...t.blocks];
    final b = list.firstWhere((x) => x.id == id);
    list.removeWhere((x) => x.id == id);
    final at = beforeId == null ? list.length : list.indexWhere((x) => x.id == beforeId);
    list.insert(at < 0 ? list.length : at, b);
    return t.copyWith(blocks: list);
  });

  void _step1(String id, int d) {
    final v = _visibleBlocks;
    final i = v.indexWhere((b) => b.id == id);
    final j = i + d;
    if (i < 0 || j < 0 || j >= v.length) return;
    // вверх — перед соседом; вниз — перед тем, что идёт за соседом
    _moveBlock(id, d < 0 ? v[j].id : (j + 1 < v.length ? v[j + 1].id : null));
  }

  void _addBlock(String prefix) {
    final t = _tpl;
    if (t.blocks.where((b) => ReceiptTemplate.isCustomId(b.id)).length >= ReceiptTemplate.maxCustomBlocks) return;
    var n = 1;
    while (t.block('${prefix}_$n') != null) {
      n++;
    }
    final id = '${prefix}_$n';
    // новый блок ставится перед «Спасибо» (внизу чека, выше подвала)
    final list = [...t.blocks];
    final at = list.indexWhere((b) => b.id == ReceiptTemplate.footer);
    list.insert(at < 0 ? list.length : at, ReceiptBlock(id, align: prefix == 'x_text' ? 'center' : 'auto'));
    setState(() => _sel = id);
    _set(_draft.withTemplate(t.copyWith(blocks: list)));
  }

  Widget _blocksPanel(bool can) {
    String t(String ru, String ky, String uz, String en, String tr) => context.t5(ru, ky, uz, en, tr);
    final vis = _visibleBlocks;
    final sel = _tpl.block(_sel);
    final canOn = can;
    return Column(
      crossAxisAlignment: CrossAxisAlignment.stretch,
      children: [
        FieldLabel(t('Блоки чека', 'Чектин блоктору', 'Chek bloklari', 'Receipt blocks', 'Fiş blokları')),
        Panel(
          padding: const EdgeInsets.fromLTRB(8, 4, 8, 8),
          child: Column(
            crossAxisAlignment: CrossAxisAlignment.stretch,
            children: [
              Wrap(
                spacing: 4,
                runSpacing: 4,
                crossAxisAlignment: WrapCrossAlignment.center,
                children: [
                  IconButton(key: const Key('rsUndo'), tooltip: t('Отменить', 'Артка кайтаруу', 'Bekor qilish', 'Undo', 'Geri al'), onPressed: can && _undo.isNotEmpty ? () => _step(_undo, _redo) : null, icon: const Icon(Icons.undo_rounded)),
                  IconButton(key: const Key('rsRedo'), tooltip: t('Вернуть', 'Кайтаруу', 'Qaytarish', 'Redo', 'Yinele'), onPressed: can && _redo.isNotEmpty ? () => _step(_redo, _undo) : null, icon: const Icon(Icons.redo_rounded)),
                  Text(t('Тяните ≡ или стрелки — порядок на ленте', '≡ же жебелерди басыңыз — тартип', '≡ yoki strelkalar — tartib', 'Drag ≡ or use arrows to reorder', '≡ veya oklarla sıralayın'), style: TextStyle(color: context.pal.textSoft, fontSize: 12)),
                ],
              ),
              ReorderableListView(
                key: const Key('rsBlocks'),
                shrinkWrap: true,
                physics: const NeverScrollableScrollPhysics(),
                buildDefaultDragHandles: false,
                onReorderItem: can
                    ? (o, n) {
                        if (o == n) return;
                        // место после удаления: перед блоком, который сейчас стоит на позиции n (после сдвига)
                        final rest = [for (final b in vis) if (b.id != vis[o].id) b];
                        _moveBlock(vis[o].id, n >= rest.length ? null : rest[n].id);
                      }
                    : (_, _) {},
                children: [
                  for (var i = 0; i < vis.length; i++)
                    Container(
                      key: ValueKey(vis[i].id),
                      margin: const EdgeInsets.only(top: 4),
                      decoration: BoxDecoration(
                        color: vis[i].id == _sel ? Theme.of(context).colorScheme.primary.withValues(alpha: 0.10) : null,
                        border: Border.all(color: vis[i].id == _sel ? Theme.of(context).colorScheme.primary : context.pal.textSoft.withValues(alpha: 0.3)),
                        borderRadius: BorderRadius.circular(10),
                      ),
                      child: Row(
                        children: [
                          if (can) ReorderableDragStartListener(index: i, child: Padding(padding: const EdgeInsets.symmetric(horizontal: 8, vertical: 12), child: Icon(Icons.drag_handle_rounded, key: Key('rsDrag_${vis[i].id}')))),
                          Switch(
                            key: Key('rsOn_${vis[i].id}'),
                            value: vis[i].on,
                            onChanged: canOn && ReceiptTemplate.canTurnOff(vis[i].id) ? (v) => _editTpl((tp) => tp.withBlock(vis[i].id, (b) => b.copyWith(on: v))) : null,
                          ),
                          Expanded(
                            child: InkWell(
                              key: Key('rsBlock_${vis[i].id}'),
                              onTap: () => setState(() => _sel = vis[i].id),
                              child: Padding(padding: const EdgeInsets.symmetric(vertical: 10), child: Text(_blockName(vis[i].id), maxLines: 2, overflow: TextOverflow.ellipsis, style: const TextStyle(fontWeight: FontWeight.w600, fontSize: 13))),
                            ),
                          ),
                          if (can) ...[
                            IconButton(key: Key('rsUp_${vis[i].id}'), visualDensity: VisualDensity.compact, onPressed: i > 0 ? () => _step1(vis[i].id, -1) : null, icon: const Icon(Icons.arrow_upward_rounded, size: 20)),
                            IconButton(key: Key('rsDown_${vis[i].id}'), visualDensity: VisualDensity.compact, onPressed: i < vis.length - 1 ? () => _step1(vis[i].id, 1) : null, icon: const Icon(Icons.arrow_downward_rounded, size: 20)),
                          ],
                        ],
                      ),
                    ),
                ],
              ),
              if (can)
                Padding(
                  padding: const EdgeInsets.only(top: 8),
                  child: Wrap(
                    spacing: 6,
                    runSpacing: 6,
                    children: [
                      OutlinedButton.icon(key: const Key('rsAddText'), onPressed: () => _addBlock('x_text'), icon: const Icon(Icons.text_fields_rounded, size: 18), label: Text(t('Текст', 'Текст', 'Matn', 'Text', 'Metin'))),
                      OutlinedButton.icon(key: const Key('rsAddLine'), onPressed: () => _addBlock('x_line'), icon: const Icon(Icons.horizontal_rule_rounded, size: 18), label: Text(t('Разделитель', 'Бөлгүч', 'Ajratgich', 'Separator', 'Ayırıcı'))),
                      OutlinedButton.icon(key: const Key('rsAddBlank'), onPressed: () => _addBlock('x_blank'), icon: const Icon(Icons.space_bar_rounded, size: 18), label: Text(t('Пустая строка', 'Бош сап', 'Bo‘sh qator', 'Empty line', 'Boş satır'))),
                    ],
                  ),
                ),
              if (sel != null && !ReceiptTemplate.isHidden(sel.id)) _blockProps(sel, can),
            ],
          ),
        ),
        Padding(
          padding: const EdgeInsets.only(top: 6),
          child: Text(
            t(
              'Позиции, ИТОГО с оплатой и сдачей, фискальные поля и «без связи» выключить нельзя — их можно только переставить.',
              'Позициялар, төлөм жана кайтарымы бар ЖАЛПЫ, фискалдык талаалар жана «байланышсыз» өчүрүлбөйт — тартибин гана өзгөртсө болот.',
              'Pozitsiyalar, to‘lov va qaytimli JAMI, fiskal maydonlar va «aloqasiz» o‘chirilmaydi — faqat o‘rni almashtiriladi.',
              'Items, TOTAL with payment and change, fiscal fields and "offline" cannot be turned off — only reordered.',
              'Ürünler, ödeme ve para üstlü TOPLAM, mali alanlar ve «bağlantısız» kapatılamaz — yalnızca sırası değişir.',
            ),
            style: TextStyle(color: context.pal.textSoft, fontSize: 12),
          ),
        ),
      ],
    );
  }

  Widget _blockProps(ReceiptBlock b, bool can) {
    String t(String ru, String ky, String uz, String en, String tr) => context.t5(ru, ky, uz, en, tr);
    void upd(ReceiptBlock Function(ReceiptBlock x) f) => _editTpl((tp) => tp.withBlock(b.id, f));
    final isLine = ReceiptTemplate.isLine(b.id) || ReceiptTemplate.isBlank(b.id);
    final aligns = [
      ('auto', t('Как в чеке', 'Чектегидей', 'Chekdagidek', 'As in receipt', 'Fişteki gibi')),
      ('left', t('Слева', 'Солго', 'Chapga', 'Left', 'Sola')),
      ('center', t('По центру', 'Ортого', 'Markazga', 'Center', 'Ortaya')),
      ('right', t('Справа', 'Оңго', 'O‘ngga', 'Right', 'Sağa')),
    ];
    return Padding(
      padding: const EdgeInsets.only(top: 10),
      child: Column(
        key: const Key('rsProps'),
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Text(_blockName(b.id), style: const TextStyle(fontWeight: FontWeight.w800)),
          if (!isLine) ...[
            const SizedBox(height: 6),
            Wrap(spacing: 6, runSpacing: 6, children: [for (final (k, label) in aligns) ChoiceChip(key: Key('rsAlign_$k'), label: Text(label), selected: b.align == k, onSelected: can ? (_) => upd((x) => x.copyWith(align: k)) : null)]),
            Wrap(
              spacing: 6,
              runSpacing: 6,
              children: [
                for (final (s, label) in [(1, t('Обычный', 'Кадимки', 'Oddiy', 'Normal', 'Normal')), (2, t('Высокий', 'Бийик', 'Baland', 'Tall', 'Yüksek')), (3, t('Крупный', 'Чоң', 'Katta', 'Large', 'Büyük'))])
                  ChoiceChip(key: Key('rsBlockSize$s'), label: Text(label), selected: b.size == s, onSelected: can ? (_) => upd((x) => x.copyWith(size: s)) : null),
                FilterChip(key: const Key('rsBold'), label: Text(t('Жирный', 'Калың', 'Qalin', 'Bold', 'Kalın')), selected: b.bold, onSelected: can ? (v) => upd((x) => x.copyWith(bold: v)) : null),
              ],
            ),
          ],
          if (ReceiptTemplate.isTextBlock(b.id) && b.id != ReceiptTemplate.headerText && b.id != ReceiptTemplate.footerText)
            Padding(
              padding: const EdgeInsets.only(top: 8),
              child: TextField(
                key: Key('rsText_${b.id}'),
                controller: _customCtl(b),
                enabled: can,
                minLines: 1,
                maxLines: 3,
                decoration: InputDecoration(labelText: t('Текст (до 6 строк)', 'Текст (6 сапка чейин)', 'Matn (6 qatorgacha)', 'Text (up to 6 lines)', 'Metin (en çok 6 satır)')),
                onChanged: (v) => upd((x) => x.copyWith(text: v.trim().isEmpty ? null : v, on: v.trim().isNotEmpty || x.on)),
              ),
            ),
          if (can && ReceiptTemplate.isCustomId(b.id))
            Align(
              alignment: Alignment.centerLeft,
              child: TextButton.icon(
                key: Key('rsDelete_${b.id}'),
                onPressed: () {
                  _custom.remove(b.id)?.dispose();
                  _editTpl((tp) => tp.copyWith(blocks: [for (final x in tp.blocks) if (x.id != b.id) x]));
                  setState(() => _sel = ReceiptTemplate.items);
                },
                icon: const Icon(Icons.delete_outline_rounded, size: 18),
                label: Text(t('Убрать блок', 'Блокту алып салуу', 'Blokni olib tashlash', 'Remove block', 'Bloğu kaldır')),
              ),
            ),
        ],
      ),
    );
  }

  final _custom = <String, TextEditingController>{};
  TextEditingController _customCtl(ReceiptBlock b) => _custom.putIfAbsent(b.id, () => TextEditingController(text: b.text ?? ''));

  Widget _previewPanel(Session? session) {
    final sample = sampleReceipt(session);
    final parts = receiptParts(sample, lineWidth(_previewMm), style: _draft, qr: _cfg.qr);
    final lines = parts.whereType<PrintLine>().toList();
    final qrAt = parts.indexWhere((p) => p is ReceiptQrPart);
    final qrPart = qrAt < 0 ? null : parts[qrAt] as ReceiptQrPart;
    final qr = qrPart?.data;
    final qrAfter = qrAt < 0 ? null : parts.take(qrAt).whereType<PrintLine>().length;
    return Panel(
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          Wrap(
            spacing: 6,
            runSpacing: 6,
            crossAxisAlignment: WrapCrossAlignment.center,
            children: [
              Text(context.t5('Так напечатает принтер', 'Принтер ушундай басат', 'Printer shunday chop etadi', 'How the printer will print it', 'Yazıcı böyle basar'), style: const TextStyle(fontWeight: FontWeight.w700)),
              for (final mm in [58, 80])
                ChoiceChip(key: Key('rsPaper$mm'), label: Text('$mm мм'), selected: _previewMm == mm, onSelected: (_) => setState(() => _previewMm = mm)),
            ],
          ),
          const SizedBox(height: 10),
          ReceiptPaperPreview(
            lines: lines,
            paperMm: _previewMm,
            qrData: qr,
            qrCaption: qrPart?.caption,
            qrAfter: qrAfter,
            qrAlign: qrPart?.align ?? 1,
          ),
          const SizedBox(height: 8),
          Text(
            context.t5(
              'Образец: название, адрес, ИНН и кассир — ваши, товары придуманы.',
              'Үлгү: аталышы, дареги, ИНН жана кассир — сиздики, товарлар ойдон чыгарылган.',
              'Namuna: nom, manzil, STIR va kassir — sizniki, tovarlar o‘ylab topilgan.',
              'Sample: name, address, TIN and cashier are yours, the items are made up.',
              'Örnek: ad, adres, vergi no ve kasiyer sizin, ürünler uydurma.',
            ),
            style: TextStyle(color: context.pal.textSoft, fontSize: 12),
          ),
        ],
      ),
    );
  }

  Widget _sw(String key, String label, bool value, ValueChanged<bool> onChanged, {String? hint, bool enabled = true}) => SwitchListTile(
    key: Key(key),
    contentPadding: EdgeInsets.zero,
    dense: true,
    title: Text(label, style: const TextStyle(fontWeight: FontWeight.w600)),
    subtitle: hint == null ? null : Text(hint, style: TextStyle(color: context.pal.textSoft, fontSize: 12)),
    value: value,
    onChanged: enabled ? onChanged : null,
  );

  List<Widget> _settingsList(bool can, Session? session) {
    final d = _draft;
    String t(String ru, String ky, String uz, String en, String tr) => context.t5(ru, ky, uz, en, tr);
    return [
      if (!can)
        Padding(
          padding: const EdgeInsets.only(bottom: 10),
          child: Panel(
            child: Text(
              t('Вид чека меняет владелец или администратор. Здесь можно только посмотреть и проверить печать.', 'Чектин көрүнүшүн ээси же администратор өзгөртөт. Бул жерде көрүп, басып текшерсе болот.', 'Chek ko‘rinishini egasi yoki administrator o‘zgartiradi. Bu yerda faqat ko‘rish va chop etishni tekshirish mumkin.', 'The owner or an administrator changes the receipt layout. Here you can only look and test the print.', 'Fiş görünümünü sahip veya yönetici değiştirir. Burada yalnızca bakılır ve baskı denenir.'),
              style: const TextStyle(fontWeight: FontWeight.w600),
            ),
          ),
        ),
      _blocksPanel(can),
      FieldLabel(t('Что показывать', 'Эмнени көрсөтүү', 'Nimani ko‘rsatish', 'What to show', 'Ne gösterilsin')),
      Panel(
        padding: const EdgeInsets.symmetric(horizontal: 14, vertical: 4),
        child: Column(
          children: [
            _sw('rsShop', t('Название магазина', 'Дүкөндүн аталышы', 'Do‘kon nomi', 'Store name', 'Mağaza adı'), d.showShop, (v) => _set(_draft.copyWith(showShop: v)), enabled: can),
            _sw('rsAddress', t('Адрес', 'Дарек', 'Manzil', 'Address', 'Adres'), d.showAddress, (v) => _set(_draft.copyWith(showAddress: v)), enabled: can),
            _sw('rsCashier', t('Кассир', 'Кассир', 'Kassir', 'Cashier', 'Kasiyer'), d.showCashier, (v) => _set(_draft.copyWith(showCashier: v)), enabled: can),
            _sw('rsCashbox', t('Касса', 'Касса', 'Kassa', 'Till', 'Kasa'), d.showCashbox, (v) => _set(_draft.copyWith(showCashbox: v)), enabled: can),
            _sw('rsNumber', t('Номер чека и смена', 'Чектин номери жана смена', 'Chek raqami va smena', 'Receipt number and shift', 'Fiş numarası ve vardiya'), d.showNumber, (v) => _set(_draft.copyWith(showNumber: v)), enabled: can),
            _sw('rsDate', t('Дата и время', 'Күнү жана убактысы', 'Sana va vaqt', 'Date and time', 'Tarih ve saat'), d.showDate, (v) => _set(_draft.copyWith(showDate: v)), enabled: can),
            _sw('rsArticle', t('Артикул позиций', 'Позициялардын артикули', 'Pozitsiyalar artikuli', 'Item article', 'Ürün kodu'), d.showArticle, (v) => _set(_draft.copyWith(showArticle: v)), enabled: can),
            _sw('rsDiscounts', t('Скидки', 'Арзандатуулар', 'Chegirmalar', 'Discounts', 'İndirimler'), d.showDiscounts, (v) => _set(_draft.copyWith(showDiscounts: v)), enabled: can),
            _sw('rsClient', t('Покупатель (имя и телефон)', 'Сатып алуучу (аты жана телефону)', 'Xaridor (ismi va telefoni)', 'Customer (name and phone)', 'Müşteri (ad ve telefon)'), d.showClient, (v) => _set(_draft.copyWith(showClient: v)), enabled: can),
            _sw(
              'rsQr',
              t('QR под чеком', 'Чектин астындагы QR', 'Chek ostidagi QR', 'QR under the receipt', 'Fişin altında QR'),
              _cfg.qr,
              _setQr,
              hint: t('Тот же переключатель, что в «Принтер чеков».', '«Чек принтериндеги» ошол эле өчүргүч.', '«Chek printeri»dagi bilan bir xil.', 'The same switch as in "Receipt printer".', '«Fiş yazıcısı»ndaki ile aynı anahtar.'),
              enabled: can,
            ),
          ],
        ),
      ),
      Padding(
        padding: const EdgeInsets.only(top: 6, bottom: 4),
        child: Text(
          t(
            'Нельзя скрыть: позиции, количество, цену, ИТОГО, способ оплаты, сдачу, фискальные реквизиты (ФД, ФПД) и пометку «без связи». У фискального чека название, адрес, номер и дата тоже печатаются всегда.',
            'Жашырууга болбойт: позициялар, саны, баасы, ЖАЛПЫ, төлөм ыкмасы, кайтарым, фискалдык реквизиттер (ФД, ФПД) жана «байланышсыз» белгиси. Фискалдык чекте аталышы, дареги, номери жана күнү да ар дайым басылат.',
            'Yashirib bo‘lmaydi: pozitsiyalar, miqdor, narx, JAMI, to‘lov usuli, qaytim, fiskal rekvizitlar (FD, FPD) va «aloqasiz» belgisi. Fiskal chekda nom, manzil, raqam va sana ham doim chop etiladi.',
            'Cannot be hidden: items, quantity, price, TOTAL, payment method, change, fiscal fields (FD, FPD) and the "offline" note. On a fiscal receipt the name, address, number and date are always printed too.',
            'Gizlenemez: ürünler, miktar, fiyat, TOPLAM, ödeme yöntemi, para üstü, mali alanlar (FD, FPD) ve «bağlantısız» notu. Mali fişte ad, adres, numara ve tarih de her zaman basılır.',
          ),
          style: TextStyle(color: context.pal.textSoft, fontSize: 12),
        ),
      ),
      FieldLabel(t('Свой текст', 'Өз тексти', 'O‘z matni', 'Your text', 'Kendi metniniz')),
      TextField(
        key: const Key('rsPhone'),
        controller: _phone,
        enabled: can,
        keyboardType: TextInputType.phone,
        maxLength: ReceiptStyle.maxPhoneChars,
        decoration: InputDecoration(labelText: t('Телефон магазина (под адресом)', 'Дүкөндүн телефону (дареги астында)', 'Do‘kon telefoni (manzil ostida)', 'Store phone (under the address)', 'Mağaza telefonu (adresin altında)'), counterText: ''),
        onChanged: (v) => _set(_draft.copyWith(phone: v)),
      ),
      const SizedBox(height: 10),
      TextField(
        key: const Key('rsHeader'),
        controller: _header,
        enabled: can,
        minLines: 1,
        maxLines: 3,
        decoration: InputDecoration(labelText: t('Текст сверху', 'Үстүндөгү текст', 'Yuqoridagi matn', 'Text at the top', 'Üstteki metin')),
        onChanged: (v) => _set(_draft.copyWith(headerText: v)),
      ),
      const SizedBox(height: 10),
      TextField(
        key: const Key('rsFooter'),
        controller: _footer,
        enabled: can,
        minLines: 1,
        maxLines: 3,
        decoration: InputDecoration(labelText: t('Текст снизу', 'Астындагы текст', 'Pastdagi matn', 'Text at the bottom', 'Alttaki metin')),
        onChanged: (v) => _set(_draft.copyWith(footerText: v)),
      ),
      FieldLabel(t('Размер текста', 'Тексттин өлчөмү', 'Matn o‘lchami', 'Text size', 'Metin boyutu')),
      Wrap(
        spacing: 6,
        runSpacing: 6,
        children: [
          ChoiceChip(key: const Key('rsSizeNormal'), label: Text(t('Обычный', 'Кадимки', 'Oddiy', 'Normal', 'Normal')), selected: !d.large, onSelected: can ? (_) => _set(_draft.copyWith(large: false)) : null),
          ChoiceChip(key: const Key('rsSizeLarge'), label: Text(t('Крупный (вдвое)', 'Чоң (эки эсе)', 'Katta (ikki baravar)', 'Large (double)', 'Büyük (iki kat)')), selected: d.large, onSelected: can ? (_) => _set(_draft.copyWith(large: true)) : null),
        ],
      ),
      FieldLabel(t('Копий чека', 'Чектин көчүрмөлөрү', 'Chek nusxalari', 'Receipt copies', 'Fiş kopyası')),
      Wrap(
        spacing: 6,
        children: [
          for (var n = 1; n <= ReceiptStyle.maxCopies; n++) ChoiceChip(key: Key('rsCopies$n'), label: Text('$n'), selected: d.copies == n, onSelected: can ? (_) => _set(_draft.copyWith(copies: n)) : null),
        ],
      ),
      Padding(
        padding: const EdgeInsets.only(top: 4),
        child: Text(
          t(
            'Действует на встроенный принтер Sunmi, Bluetooth, сеть, USB и повтор печати.',
            'Sunmi ичиндеги принтерге, Bluetooth, тармакка, USB жана кайра басууга иштейт.',
            'Sunmi ichki printeri, Bluetooth, tarmoq, USB va qayta chop etishga ta’sir qiladi.',
            'Applies to the built-in Sunmi printer, Bluetooth, network, USB and reprints.',
            'Dahili Sunmi yazıcı, Bluetooth, ağ, USB ve yeniden baskıda geçerlidir.',
          ),
          style: TextStyle(color: context.pal.textSoft, fontSize: 12),
        ),
      ),
      const SizedBox(height: 14),
      if (can)
        Wrap(
          spacing: 8,
          runSpacing: 8,
          children: [
            ValueListenableBuilder<bool>(
              valueListenable: _busySel,
              builder: (context, busy, child) => OutlinedButton.icon(
                key: const Key('rsFromKassa'),
                onPressed: busy ? null : _fromKassa,
                icon: const Icon(Icons.desktop_windows_outlined, size: 18),
                label: Text(t('Подхватить с кассы ПК', 'ПК кассасынан алуу', 'Kassadan olish', 'Take from the PC till', 'PC kasadan al')),
              ),
            ),
            if (session != null && (session.isOwner || session.isAdmin))
              ValueListenableBuilder<bool>(
                valueListenable: _busySel,
                builder: (context, busy, child) => OutlinedButton.icon(
                  key: const Key('rsPushAll'),
                  onPressed: busy ? null : _pushAll,
                  icon: const Icon(Icons.cloud_upload_outlined, size: 18),
                  label: Text(t('Сохранить для всех касс', 'Бардык кассалар үчүн сактоо', 'Barcha kassalar uchun saqlash', 'Save for all tills', 'Tüm kasalar için kaydet')),
                ),
              ),
            ValueListenableBuilder<bool>(
              valueListenable: _busySel,
              builder: (context, busy, child) => TextButton.icon(
                key: const Key('rsReset'),
                onPressed: busy || (_saved.isStandard && _draft.isStandard) ? null : _reset,
                icon: const Icon(Icons.restore_rounded, size: 18),
                label: Text(t('Вернуть как было', 'Мурункудай кылуу', 'Avvalgidek qilish', 'Restore the original', 'Eski haline getir')),
              ),
            ),
          ],
        ),
    ];
  }
}
