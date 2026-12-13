import 'package:flutter/material.dart';
import 'package:flutter/services.dart' show FilteringTextInputFormatter, LengthLimitingTextInputFormatter;

import '../../core/scales/scale_store.dart';
import '../../core/scales/shtrikh_print.dart';
import '../../core/util/ui.dart';
import 'scales_texts.dart';

// 2026-12-13 (весы всех марок кассы ПК): окно настроек ОДНИХ весов — полный набор полей кассы ПК для выбранной марки, те же значения по умолчанию и проверки, что в окнах
// «Настройки весов …» кассы ПК (Rongta, TM-30F, CAS, Масса-К, Штрих-ПРИНТ). Страница на весь экран (не диалог): на телефоне 360 dp и крупном шрифте поля идут в один столбец и не
// налезают друг на друга. Пароль весов — в защищённом хранилище (ScaleSecrets), на экране скрыт.
// Таблица «касса ПК → телефон» — в отчёте исполнителя; чего на телефоне нет — там же с причинами.

class ScaleEditScreen extends StatefulWidget {
  final ScaleProfile profile;
  final bool isNew;
  const ScaleEditScreen({super.key, required this.profile, required this.isNew});
  @override
  State<ScaleEditScreen> createState() => _ScaleEditScreenState();
}

class _ScaleEditScreenState extends State<ScaleEditScreen> {
  late final _name = TextEditingController(text: widget.profile.name);
  late final _ip = TextEditingController(text: widget.profile.ip);
  late final _port = TextEditingController(text: '${widget.profile.port}');
  late final _shelf = TextEditingController(text: '${widget.profile.shelfLifeDays}');
  late final _prefix = TextEditingController(text: widget.profile.barcodePrefix.toString().padLeft(2, '0'));
  late final _type = TextEditingController(text: widget.profile.barcodeType.toString().padLeft(2, '0'));
  late final _department = TextEditingController(text: '${widget.profile.department}');
  late final _barcodeNumber = TextEditingController(text: '${widget.profile.barcodeNumber}');
  late final _labelNumber = TextEditingController(text: '${widget.profile.labelNumber}');
  late final _password = TextEditingController(text: widget.profile.password ?? '');
  late ScaleBrand _brand = widget.profile.brand;
  late String _model = widget.profile.model.isEmpty ? 'cl5000j' : widget.profile.model;
  late int _pricePoint = widget.profile.pricePoint;
  late bool _latin = widget.profile.latinNames;
  late bool _verified = widget.profile.verified;
  late bool _skipConfirm = widget.profile.skipConfirm;
  late bool _autoSend = widget.profile.autoSend;
  bool _showPassword = false;
  String? _error;

  @override
  void dispose() {
    for (final c in [_name, _ip, _port, _shelf, _prefix, _type, _department, _barcodeNumber, _labelNumber, _password]) {
      c.dispose();
    }
    super.dispose();
  }

  void _setBrand(ScaleBrand b) {
    if (b == _brand) return;
    // порт по умолчанию меняется вместе с маркой, если его не меняли руками; префикс CAS/Масса-К — в диапазон 20…29 как в окнах кассы ПК
    if (_port.text == '${_brand.defaultPort}') _port.text = '${b.defaultPort}';
    if ((b == ScaleBrand.cas || b == ScaleBrand.massak) && !RegExp(r'^2\d$').hasMatch(_prefix.text.trim())) _prefix.text = '20';
    if (b == ScaleBrand.shtrikh && _password.text.isEmpty) _password.text = ShtrikhPrintProtocol.defaultPassword;
    setState(() {
      _brand = b;
      _error = null;
      if (!_autoSendAllowed(b)) _autoSend = false;
    });
  }

  bool _autoSendAllowed(ScaleBrand b) => switch (b) {
    ScaleBrand.cas => false,
    ScaleBrand.massak => _verified,
    _ => true,
  };

  InputDecoration _dec(String label, {String? helper}) => InputDecoration(labelText: label, helperText: helper, helperMaxLines: 4, isDense: true);

  Widget _num(Key key, TextEditingController c, String label, {String? helper, int maxLen = 3}) => Padding(
    padding: const EdgeInsets.only(top: 12),
    child: TextField(key: key, controller: c, keyboardType: TextInputType.number, inputFormatters: [FilteringTextInputFormatter.digitsOnly, LengthLimitingTextInputFormatter(maxLen)], decoration: _dec(label, helper: helper)),
  );

  void _fail(String text) => setState(() => _error = text);

  void _save() {
    final ip = _ip.text.trim();
    final ipOk = RegExp(r'^\d{1,3}(\.\d{1,3}){3}$').hasMatch(ip) && ip.split('.').every((p) => int.parse(p) <= 255);
    final port = int.tryParse(_port.text.trim());
    if (!ipOk) {
      _fail(context.t5('IP — четыре числа через точку, например 192.168.1.87.', 'IP — чекит аркылуу төрт сан, мисалы 192.168.1.87.', 'IP — nuqta bilan to‘rtta son, masalan 192.168.1.87.', 'The IP is four numbers with dots, for example 192.168.1.87.', 'IP — noktalarla dört sayı, örneğin 192.168.1.87.'));
      return;
    }
    if (port == null || port < 1 || port > 65535) {
      _fail(context.t5('Порт — число от 1 до 65535.', 'Порт — 1ден 65535ке чейинки сан.', 'Port — 1 dan 65535 gacha son.', 'The port is a number from 1 to 65535.', 'Port — 1 ile 65535 arasında sayı.'));
      return;
    }
    final shelf = int.tryParse(_shelf.text.trim()) ?? 0;
    final prefix = int.tryParse(_prefix.text.trim());
    final type = int.tryParse(_type.text.trim());
    final department = int.tryParse(_department.text.trim());
    final barcodeNumber = int.tryParse(_barcodeNumber.text.trim()) ?? 0;
    final labelNumber = int.tryParse(_labelNumber.text.trim()) ?? 0;
    final usesShelf = _brand != ScaleBrand.cas && _brand != ScaleBrand.shtrikh;
    if (usesShelf && (shelf < 0 || shelf > 999)) {
      _fail(context.t5('Срок годности — от 0 до 999 дней.', 'Жарактуулук мөөнөтү — 0дөн 999 күнгө чейин.', 'Yaroqlilik muddati — 0 dan 999 kungacha.', 'Shelf life is 0 to 999 days.', 'Raf ömrü 0 ile 999 gün arasında.'));
      return;
    }
    final prefixRange20 = _brand == ScaleBrand.cas || _brand == ScaleBrand.massak;
    final usesPrefix = _brand != ScaleBrand.shtrikh;
    if (usesPrefix && (prefix == null || prefix < (prefixRange20 ? 20 : 0) || prefix > (prefixRange20 ? 29 : 99))) {
      _fail(prefixRange20
          ? context.t5('Префикс штрихкода — от 20 до 29 (20 — вес, 25 — сумма).', 'Штрих-код префикси — 20дан 29го чейин (20 — салмак, 25 — сумма).', 'Shtrix-kod prefiksi — 20 dan 29 gacha (20 — vazn, 25 — summa).', 'The barcode prefix is 20 to 29 (20 — weight, 25 — amount).', 'Barkod öneki 20–29 arası (20 — ağırlık, 25 — tutar).')
          : context.t5('Префикс штрихкода — две цифры (по умолчанию 20).', 'Штрих-код префикси — эки сан (демейки 20).', 'Shtrix-kod prefiksi — ikki raqam (odatda 20).', 'The barcode prefix is two digits (20 by default).', 'Barkod öneki iki hane (varsayılan 20).'));
      return;
    }
    if (_brand == ScaleBrand.rongta && (type == null || type < 0 || type > 99)) {
      _fail(context.t5('Тип штрихкода — число от 0 до 99 (рекомендуется 07).', 'Штрих-код түрү — 0дөн 99го чейинки сан (07 сунушталат).', 'Shtrix-kod turi — 0 dan 99 gacha son (07 tavsiya etiladi).', 'The barcode type is a number 0–99 (07 recommended).', 'Barkod türü 0–99 arası sayı (07 önerilir).'));
      return;
    }
    if (_brand == ScaleBrand.cas) {
      if (department == null || department < 1 || department > 99) {
        _fail(context.t5('«Отдел на весах» — от 1 до 99.', '«Таразадагы бөлүм» — 1ден 99го чейин.', '«Tarozidagi bo‘lim» — 1 dan 99 gacha.', 'The “Department on the scale” must be 1 to 99.', '«Tartıdaki bölüm» 1 ile 99 arasında olmalı.'));
        return;
      }
      if (barcodeNumber > 99) {
        _fail(context.t5('Номер формата штрихкода — от 0 до 99 (0 — как настроено на весах).', 'Штрих-код форматынын номери — 0дөн 99го чейин (0 — таразадагыдай).', 'Shtrix-kod format raqami — 0 dan 99 gacha (0 — tarozidagidek).', 'The barcode format number is 0 to 99 (0 — as set on the scale).', 'Barkod biçim numarası 0–99 (0 — tartıdaki gibi).'));
        return;
      }
      if (labelNumber > 999) {
        _fail(context.t5('Номер формата этикетки — от 0 до 999 (0 — по умолчанию весов).', 'Этикетка форматынын номери — 0дөн 999го чейин (0 — таразадагыдай).', 'Yorliq format raqami — 0 dan 999 gacha (0 — tarozi bo‘yicha).', 'The label format number is 0 to 999 (0 — scale default).', 'Etiket biçim numarası 0–999 (0 — tartı varsayılanı).'));
        return;
      }
    }
    String? password = widget.profile.password;
    if (_brand == ScaleBrand.shtrikh) {
      final pw = _password.text.trim();
      if (!RegExp(r'^\d{1,4}$').hasMatch(pw)) {
        _fail(context.t5('Пароль весов — до 4 цифр (заводской 0030).', 'Таразанын сырсөзү — 4 санга чейин (заводдук 0030).', 'Tarozi paroli — 4 tagacha raqam (zavod: 0030).', 'The scale password is up to 4 digits (factory 0030).', 'Tartı parolu en fazla 4 hane (fabrika 0030).'));
        return;
      }
      password = pw.padLeft(4, '0'); // как драйвер Штрих-М: короткий пароль — с нулями слева
    }
    final name = _name.text.trim();
    final verified = _brand == ScaleBrand.massak && _verified;
    Navigator.pop(
      context,
      widget.profile.copyWith(
        name: name.isEmpty ? widget.profile.name : name,
        brand: _brand,
        ip: ip,
        port: port,
        pricePoint: _pricePoint,
        shelfLifeDays: usesShelf ? shelf : 0,
        barcodePrefix: usesPrefix ? prefix : widget.profile.barcodePrefix,
        barcodeType: type ?? widget.profile.barcodeType,
        model: _brand == ScaleBrand.cas ? _model : '',
        department: department ?? 1,
        barcodeNumber: barcodeNumber,
        labelNumber: labelNumber,
        latinNames: _brand == ScaleBrand.massak && _latin,
        verified: verified,
        skipConfirm: verified && _skipConfirm,
        autoSend: _autoSendAllowed(_brand) && _autoSend,
        password: password,
        clearPassword: _brand != ScaleBrand.shtrikh,
      ),
    );
  }

  String _modelTitle(String m) => switch (m) {
    'cl3000' => 'CAS CL3000',
    'cl5500' => 'CAS CL5500',
    'cl5200' => 'CAS CL5200',
    'cl7200' => 'CAS CL7200',
    'lp16' => 'CAS LP-1.6',
    _ => 'CAS CL5000J',
  };

  Widget _note(String text, {Color? color}) => Padding(
    padding: const EdgeInsets.only(top: 10),
    child: Text(text, style: TextStyle(color: color ?? context.pal.textSoft, fontSize: 13, height: 1.3)),
  );

  List<Widget> _brandFields() {
    switch (_brand) {
      case ScaleBrand.rongta:
        return [
          _pricePointField(),
          _num(const Key('scaleShelf'), _shelf, context.t5('Срок годности, дней (0 — не задан)', 'Жарактуулук мөөнөтү, күн (0 — коюлган эмес)', 'Yaroqlilik muddati, kun (0 — yo‘q)', 'Shelf life, days (0 — not set)', 'Raf ömrü, gün (0 — yok)')),
          _num(const Key('scalePrefix'), _prefix, context.t5('Отдел / префикс штрихкода (DD)', 'Бөлүм / штрих-код префикси (DD)', 'Bo‘lim / shtrix-kod prefiksi (DD)', 'Department / barcode prefix (DD)', 'Bölüm / barkod öneki (DD)'), maxLen: 2),
          _num(
            const Key('scaleType'),
            _type,
            context.t5('Тип штрихкода на весах', 'Таразадагы штрих-код түрү', 'Tarozidagi shtrix-kod turi', 'Barcode type on the scale', 'Tartıdaki barkod türü'),
            helper: context.t5('07 — по весу, без предела суммы (проверено на весах).', '07 — салмак боюнча, сумма чеги жок (таразада текшерилген).', '07 — vazn bo‘yicha, summa chegarasiz (tarozida tekshirilgan).', '07 — by weight, no amount limit (checked on a scale).', '07 — ağırlığa göre, tutar sınırı yok (tartıda denendi).'),
            maxLen: 2,
          ),
        ];
      case ScaleBrand.tm:
        return [
          _pricePointField(),
          _num(const Key('scaleShelf'), _shelf, context.t5('Срок годности, дней (0 — нет)', 'Жарактуулук мөөнөтү, күн (0 — жок)', 'Yaroqlilik muddati, kun (0 — yo‘q)', 'Shelf life, days (0 — none)', 'Raf ömrü, gün (0 — yok)')),
          _num(const Key('scalePrefix'), _prefix, context.t5('Префикс штрихкода (F)', 'Штрих-код префикси (F)', 'Shtrix-kod prefiksi (F)', 'Barcode prefix (F)', 'Barkod öneki (F)'), maxLen: 2),
        ];
      case ScaleBrand.cas:
        return [
          Padding(
            padding: const EdgeInsets.only(top: 12),
            child: DropdownButtonFormField<String>(
              key: const Key('scaleModel'),
              initialValue: _model,
              isExpanded: true,
              decoration: _dec(context.t5('Модель весов', 'Таразанын модели', 'Tarozi modeli', 'Scale model', 'Tartı modeli')),
              items: [for (final m in casModels) DropdownMenuItem(value: m, child: Text(_modelTitle(m), overflow: TextOverflow.ellipsis))],
              onChanged: (m) => setState(() => _model = m ?? 'cl5000j'),
            ),
          ),
          if (!casIsNetworkModel(_model))
            _note(
              context.t5(
                'Эта модель в кассе ПК получает товары только файлом для CL-Works (Файл → Импорт → CSV). С телефона по сети отправка недоступна — настройки сохранятся.',
                'Бул модель ПК кассасында товарларды CL-Works файлы аркылуу гана алат (Файл → Импорт → CSV). Телефондон тармак аркылуу жөнөтүү жок — жөндөөлөр сакталат.',
                'Bu model kompyuter kassasida tovarlarni faqat CL-Works fayli bilan oladi (Fayl → Import → CSV). Telefondan tarmoq orqali yuborib bo‘lmaydi — sozlamalar saqlanadi.',
                'In the PC till this model gets goods only as a CL-Works file (File → Import → CSV). Sending over the network from the phone is not available — the settings are kept.',
                'PC kasada bu model ürünleri yalnızca CL-Works dosyasıyla alır (Dosya → İçe aktar → CSV). Telefondan ağ üzerinden gönderim yok — ayarlar saklanır.',
              ),
              color: context.pal.warn,
            ),
          _pricePointField(),
          _num(
            const Key('scaleDepartment'),
            _department,
            context.t5('Отдел на весах (1–99)', 'Таразадагы бөлүм (1–99)', 'Tarozidagi bo‘lim (1–99)', 'Department on the scale (1–99)', 'Tartıdaki bölüm (1–99)'),
            helper: context.t5('Весы ищут товар в ТЕКУЩЕМ отделе (по умолчанию 1): на весах должен быть выбран этот же отдел.', 'Тараза товарды УЧУРДАГЫ бөлүмдөн издейт (демейки 1): таразада ушул эле бөлүм тандалышы керек.', 'Tarozi tovarni JORIY bo‘limdan qidiradi (odatda 1): tarozida shu bo‘lim tanlangan bo‘lishi kerak.', 'The scale looks for a product in its CURRENT department (1 by default): the same department must be selected on the scale.', 'Tartı ürünü GEÇERLİ bölümde arar (varsayılan 1): tartıda aynı bölüm seçili olmalı.'),
            maxLen: 2,
          ),
          _num(const Key('scalePrefix'), _prefix, context.t5('Префикс штрихкода (20–29)', 'Штрих-код префикси (20–29)', 'Shtrix-kod prefiksi (20–29)', 'Barcode prefix (20–29)', 'Barkod öneki (20–29)'), helper: context.t5('20 — вес, 25 — сумма (режим «авто» кассы).', '20 — салмак, 25 — сумма (кассанын «авто» режими).', '20 — vazn, 25 — summa (kassaning «avto» rejimi).', '20 — weight, 25 — amount (the till “auto” mode).', '20 — ağırlık, 25 — tutar (kasanın «otomatik» modu).'), maxLen: 2),
          _num(const Key('scaleBarcodeNumber'), _barcodeNumber, context.t5('Номер формата штрихкода (0 — как на весах)', 'Штрих-код форматынын номери (0 — таразадагыдай)', 'Shtrix-kod format raqami (0 — tarozidagidek)', 'Barcode format number (0 — as on the scale)', 'Barkod biçim numarası (0 — tartıdaki gibi)')),
          _num(const Key('scaleLabelNumber'), _labelNumber, context.t5('Номер формата этикетки (0 — по умолчанию)', 'Этикетка форматынын номери (0 — демейки)', 'Yorliq format raqami (0 — odatdagi)', 'Label format number (0 — default)', 'Etiket biçim numarası (0 — varsayılan)')),
          _note(context.t5('Формат штрихкода задаётся на самих весах строкой D/I/W/P/C; рекомендуемый: DDIIIIIWWWWWC (по весу) или DDIIIIIPPPPPC (по сумме).', 'Штрих-код форматы таразанын өзүндө D/I/W/P/C сабы менен коюлат; сунушталат: DDIIIIIWWWWWC (салмак боюнча) же DDIIIIIPPPPPC (сумма боюнча).', 'Shtrix-kod formati tarozining o‘zida D/I/W/P/C qatori bilan belgilanadi; tavsiya: DDIIIIIWWWWWC (vazn bo‘yicha) yoki DDIIIIIPPPPPC (summa bo‘yicha).', 'The barcode format is set on the scale itself as a D/I/W/P/C string; recommended: DDIIIIIWWWWWC (by weight) or DDIIIIIPPPPPC (by amount).', 'Barkod biçimi tartının kendisinde D/I/W/P/C dizisiyle ayarlanır; önerilen: DDIIIIIWWWWWC (ağırlığa göre) veya DDIIIIIPPPPPC (tutara göre).')),
        ];
      case ScaleBrand.massak:
        return [
          _num(const Key('scalePrefix'), _prefix, context.t5('Префикс штрихкода (20–29)', 'Штрих-код префикси (20–29)', 'Shtrix-kod prefiksi (20–29)', 'Barcode prefix (20–29)', 'Barkod öneki (20–29)'), helper: context.t5('Пишется в карточку товара; шаблон этикетки весов ставит его в начало штрихкода.', 'Товар карточкасына жазылат; таразанын этикетка шаблону аны штрих-коддун башына коёт.', 'Tovar kartochkasiga yoziladi; tarozi yorlig‘i shabloni uni shtrix-kod boshiga qo‘yadi.', 'Written into the product card; the scale label template puts it at the start of the barcode.', 'Ürün kartına yazılır; tartı etiket şablonu onu barkodun başına koyar.'), maxLen: 2),
          _num(const Key('scaleShelf'), _shelf, context.t5('Срок годности, дней (0 — не задан)', 'Жарактуулук мөөнөтү, күн (0 — коюлган эмес)', 'Yaroqlilik muddati, kun (0 — yo‘q)', 'Shelf life, days (0 — not set)', 'Raf ömrü, gün (0 — yok)'), helper: context.t5('Одинаковый для всех товаров; на весах хранится в минутах.', 'Бардык товарлар үчүн бирдей; тараза минутада сактайт.', 'Barcha tovarlar uchun bir xil; tarozida daqiqalarda saqlanadi.', 'The same for all products; stored on the scale in minutes.', 'Tüm ürünler için aynı; tartıda dakika olarak saklanır.')),
          CheckboxListTile(
            key: const Key('scaleLatin'),
            contentPadding: EdgeInsets.zero,
            controlAffinity: ListTileControlAffinity.leading,
            value: _latin,
            onChanged: (v) => setState(() => _latin = v ?? false),
            title: Text(context.t5('Название латиницей (если на этикетке вместо букв мусор)', 'Аталышы латын тамгасы менен (этикеткада тамгалардын ордуна белгисиз белгилер болсо)', 'Nomi lotin harflarida (yorliqda harflar o‘rniga axlat bo‘lsa)', 'Name in Latin letters (if the label prints garbage instead of letters)', 'Ad Latin harflerle (etikette harf yerine çöp çıkıyorsa)'), style: const TextStyle(fontSize: 14)),
            subtitle: Text(context.t5('По умолчанию — кириллица (Windows-1251); ү, ө, ң заменяются на у, о, н.', 'Демейки — кириллица (Windows-1251); ү, ө, ң — у, о, н менен алмашат.', 'Odatda — kirill (Windows-1251); ү, ө, ң — у, о, н ga almashadi.', 'Default is Cyrillic (Windows-1251); ү, ө, ң are replaced by у, о, н.', 'Varsayılan Kiril (Windows-1251); ү, ө, ң → у, о, н.'), style: const TextStyle(fontSize: 12.5)),
          ),
          CheckboxListTile(
            key: const Key('scaleVerified'),
            contentPadding: EdgeInsets.zero,
            controlAffinity: ListTileControlAffinity.leading,
            value: _verified,
            onChanged: (v) => setState(() {
              _verified = v ?? false;
              if (!_verified) {
                _skipConfirm = false;
                _autoSend = false;
              }
            }),
            title: Text(context.t5('Проверено на весах: этикетка вышла верно', 'Таразада текшерилди: этикетка туура чыкты', 'Tarozida tekshirildi: yorliq to‘g‘ri chiqdi', 'Verified on the scale: the label came out right', 'Tartıda doğrulandı: etiket doğru çıktı'), style: const TextStyle(fontSize: 14)),
          ),
          CheckboxListTile(
            key: const Key('scaleSkipConfirm'),
            contentPadding: EdgeInsets.zero,
            controlAffinity: ListTileControlAffinity.leading,
            value: _verified && _skipConfirm,
            onChanged: _verified ? (v) => setState(() => _skipConfirm = v ?? false) : null,
            title: Text(context.t5('Больше не спрашивать подтверждение перед отправкой', 'Жөнөтүүдөн мурун ырастоону кайра сураба', 'Yuborishdan oldin tasdiqni boshqa so‘ramang', 'Do not ask for confirmation before sending again', 'Göndermeden önce onayı bir daha sorma'), style: const TextStyle(fontSize: 14)),
          ),
          _note(context.t5('Масса-К: штучные товары пока не отправляются; цена — в тыйынах (знаки цены не настраиваются).', 'Масса-К: даана товарлар азырынча жөнөтүлбөйт; баа — тыйында (баанын белгилери жөндөлбөйт).', 'Massa-K: dona tovarlar hozircha yuborilmaydi; narx tiyinda (narx xonalari sozlanmaydi).', 'Massa-K: piece products are not sent yet; the price is in tyiyn (price decimals are not configurable).', 'Massa-K: adetli ürünler henüz gönderilmiyor; fiyat tıyın cinsinden (fiyat hanesi ayarlanmaz).')),
        ];
      case ScaleBrand.shtrikh:
        return [
          Padding(
            padding: const EdgeInsets.only(top: 12),
            child: TextField(
              key: const Key('scalePassword'),
              controller: _password,
              obscureText: !_showPassword,
              enableSuggestions: false,
              autocorrect: false,
              keyboardType: TextInputType.number,
              inputFormatters: [FilteringTextInputFormatter.digitsOnly, LengthLimitingTextInputFormatter(4)],
              decoration: InputDecoration(
                labelText: context.t5('Пароль администратора весов', 'Таразанын администратор сырсөзү', 'Tarozi administrator paroli', 'Scale administrator password', 'Tartı yönetici parolu'),
                helperText: context.t5('4 цифры, заводской 0030. Хранится в защищённом хранилище телефона. Неверный пароль считается весами — после нескольких попыток доступ блокируется.', '4 сан, заводдук 0030. Телефондун корголгон сактагычында сакталат. Туура эмес сырсөздү тараза эсептейт — бир нече аракеттен кийин жеткиликтүүлүк бөгөттөлөт.', '4 raqam, zavod 0030. Telefonning himoyalangan xotirasida saqlanadi. Noto‘g‘ri parolni tarozi sanaydi — bir necha urinishdan keyin kirish bloklanadi.', '4 digits, factory 0030. Kept in the phone secure storage. The scale counts wrong passwords — after a few tries access is blocked.', '4 hane, fabrika 0030. Telefonun güvenli deposunda saklanır. Tartı yanlış parolaları sayar — birkaç denemeden sonra erişim engellenir.'),
                helperMaxLines: 5,
                isDense: true,
                suffixIcon: IconButton(icon: Icon(_showPassword ? Icons.visibility_off_outlined : Icons.visibility_outlined), onPressed: () => setState(() => _showPassword = !_showPassword)),
              ),
            ),
          ),
          _note(context.t5(
            'Знаки цены и размер таблицы товаров читаются с самих весов при каждой отправке (как в кассе ПК). Порт UDP — из системного меню весов (обычно 1111). Клавиши и очистка старых ячеек — на экране отправки, только после подтверждения.',
            'Баанын белгилери жана товарлар таблицасынын өлчөмү ар бир жөнөтүүдө таразанын өзүнөн окулат (ПК кассасындагыдай). UDP порту — таразанын тутум менюсунан (адатта 1111). Баскычтар жана эски уячаларды тазалоо — жөнөтүү экранында, ырастоодон кийин гана.',
            'Narx xonalari va tovarlar jadvali hajmi har yuborishda tarozining o‘zidan o‘qiladi (kompyuter kassasidagidek). UDP port — tarozining tizim menyusidan (odatda 1111). Tugmalar va eski kataklarni tozalash — yuborish ekranida, faqat tasdiqdan keyin.',
            'The price decimals and the goods table size are read from the scale itself on every send (as in the PC till). The UDP port is from the scale system menu (usually 1111). Keys and clearing old slots are on the send screen, only after confirmation.',
            'Fiyat hanesi ve ürün tablosu boyutu her gönderimde tartının kendisinden okunur (PC kasadaki gibi). UDP portu tartının sistem menüsünden (genelde 1111). Tuşlar ve eski hücreleri temizleme — gönderim ekranında, yalnızca onaydan sonra.',
          )),
        ];
    }
  }

  Widget _pricePointField() => Padding(
    padding: const EdgeInsets.only(top: 12),
    child: DropdownButtonFormField<int>(
      key: const Key('scalePricePoint'),
      initialValue: _pricePoint,
      isExpanded: true,
      decoration: _dec(
        context.t5('Знаков цены на весах (Price point)', 'Таразадагы баанын белгилери (Price point)', 'Tarozidagi narx xonalari (Price point)', 'Price decimals on the scale (Price point)', 'Tartıdaki fiyat hanesi (Price point)'),
        helper: context.t5('Как на самих весах; обычно 2 (12,50 сом).', 'Таразанын өзүндөгүдөй; адатта 2 (12,50 сом).', 'Tarozining o‘zidagidek; odatda 2 (12,50 so‘m).', 'As on the scale itself; usually 2 (12.50 som).', 'Tartının kendisindeki gibi; genelde 2 (12,50 som).'),
      ),
      items: [for (final v in [0, 1, 2, 3]) DropdownMenuItem(value: v, child: Text('$v'))],
      onChanged: (v) => setState(() => _pricePoint = v ?? 2),
    ),
  );

  Widget _autoSendBlock() {
    if (_brand == ScaleBrand.cas) {
      return _note(context.t5('Автоотправка для CAS не включается (как в кассе ПК: протокол не проверен на весах).', 'CAS үчүн автожөнөтүү күйгүзүлбөйт (ПК кассасындагыдай: протокол таразада текшерилген эмес).', 'CAS uchun avtoyuborish yoqilmaydi (kompyuter kassasidagidek: protokol tarozida tekshirilmagan).', 'Auto-send is not enabled for CAS (as in the PC till: the protocol is not verified on a scale).', 'CAS için otomatik gönderim açılmaz (PC kasadaki gibi: protokol tartıda doğrulanmadı).'));
    }
    final allowed = _autoSendAllowed(_brand);
    return Column(
      crossAxisAlignment: CrossAxisAlignment.start,
      children: [
        SwitchListTile(
          key: const Key('scaleAutoSend'),
          contentPadding: EdgeInsets.zero,
          value: allowed && _autoSend,
          onChanged: allowed ? (v) => setState(() => _autoSend = v) : null,
          title: Text(context.t5('Отправлять изменения на весы автоматически', 'Өзгөрүүлөрдү таразага автоматтык түрдө жөнөтүү', 'O‘zgarishlarni taroziga avtomatik yuborish', 'Send changes to the scale automatically', 'Değişiklikleri tartıya otomatik gönder'), style: const TextStyle(fontSize: 14.5, fontWeight: FontWeight.w600)),
          subtitle: Text(
            allowed
                ? context.t5('Только пока приложение открыто, у владельца и администратора. Уходят только изменённые товары (цена, название, PLU); ничего не стирается. По умолчанию выключено.', 'Колдонмо ачык турганда гана, ээси жана администратор үчүн. Өзгөргөн товарлар гана кетет (баа, аталышы, PLU); эч нерсе өчүрүлбөйт. Демейки — өчүк.', 'Faqat ilova ochiq bo‘lganda, egasi va administrator uchun. Faqat o‘zgargan tovarlar ketadi (narx, nom, PLU); hech narsa o‘chirilmaydi. Odatda o‘chiq.', 'Only while the app is open, for the owner and administrator. Only changed products go (price, name, PLU); nothing is erased. Off by default.', 'Yalnızca uygulama açıkken, sahip ve yönetici için. Sadece değişen ürünler gider (fiyat, ad, PLU); hiçbir şey silinmez. Varsayılan kapalı.')
                : context.t5('Для Масса-К включается после «Проверено на весах» (как в кассе ПК).', 'Масса-К үчүн «Таразада текшерилди» белгиленгенден кийин күйөт (ПК кассасындагыдай).', 'Massa-K uchun «Tarozida tekshirildi» belgilangandan keyin yoqiladi (kompyuter kassasidagidek).', 'For Massa-K it turns on after “Verified on the scale” (as in the PC till).', 'Massa-K için «Tartıda doğrulandı» işaretlendikten sonra açılır (PC kasadaki gibi).'),
            style: const TextStyle(fontSize: 12.5, height: 1.3),
          ),
        ),
      ],
    );
  }

  @override
  Widget build(BuildContext context) {
    final udp = _brand.udpPort;
    return Scaffold(
      appBar: ScreenTitle(widget.isNew ? context.t5('Новые весы', 'Жаңы тараза', 'Yangi tarozi', 'New scale', 'Yeni tartı') : context.t5('Настройки весов', 'Тараза жөндөөлөрү', 'Tarozi sozlamalari', 'Scale settings', 'Tartı ayarları')),
      bottomNavigationBar: SafeArea(
        child: Padding(
          padding: const EdgeInsets.fromLTRB(16, 8, 16, 10),
          child: Row(
            children: [
              Expanded(child: OutlinedButton(style: OutlinedButton.styleFrom(minimumSize: const Size(0, 48)), onPressed: () => Navigator.pop(context), child: Text(context.l.cancel, maxLines: 1, overflow: TextOverflow.ellipsis))),
              const SizedBox(width: 10),
              Expanded(child: FilledButton(key: const Key('scaleEditSave'), style: FilledButton.styleFrom(minimumSize: const Size(0, 48)), onPressed: _save, child: Text(context.l.save, maxLines: 1, overflow: TextOverflow.ellipsis))),
            ],
          ),
        ),
      ),
      body: SafeArea(
        top: false,
        child: MaxWidthBody(
          maxWidth: 640,
          child: ListView(
            padding: const EdgeInsets.fromLTRB(16, 4, 16, 16),
            children: [
              TextField(key: const Key('scaleName'), controller: _name, decoration: _dec(context.t5('Название', 'Аталышы', 'Nomi', 'Name', 'Ad'))),
              const SizedBox(height: 12),
              DropdownButtonFormField<ScaleBrand>(
                key: const Key('scaleBrand'),
                initialValue: _brand,
                isExpanded: true,
                decoration: _dec(context.t5('Марка', 'Маркасы', 'Markasi', 'Brand', 'Marka')),
                items: [for (final b in ScaleBrand.values) DropdownMenuItem(value: b, child: Text(scaleBrandName(context, b), overflow: TextOverflow.ellipsis))],
                onChanged: (b) => b == null ? null : _setBrand(b),
              ),
              if (scaleVerifyNote(context, _brand).isNotEmpty) _note(scaleVerifyNote(context, _brand), color: _brand.unverified ? context.pal.warn : null),
              const SizedBox(height: 12),
              Row(
                crossAxisAlignment: CrossAxisAlignment.start,
                children: [
                  Expanded(
                    flex: 3,
                    child: TextField(key: const Key('scaleIp'), controller: _ip, keyboardType: TextInputType.number, inputFormatters: [FilteringTextInputFormatter.allow(RegExp(r'[0-9.]'))], decoration: _dec('IP')),
                  ),
                  const SizedBox(width: 10),
                  Expanded(
                    flex: 2,
                    child: TextField(key: const Key('scalePort'), controller: _port, keyboardType: TextInputType.number, inputFormatters: [FilteringTextInputFormatter.digitsOnly, LengthLimitingTextInputFormatter(5)], decoration: _dec(udp ? 'UDP' : 'TCP')),
                  ),
                ],
              ),
              ..._brandFields(),
              const SizedBox(height: 14),
              const Divider(height: 1),
              const SizedBox(height: 6),
              _autoSendBlock(),
              if (_error != null) ...[
                const SizedBox(height: 10),
                Text(_error!, key: const Key('scaleEditError'), style: TextStyle(color: context.pal.danger, fontSize: 13)),
              ],
            ],
          ),
        ),
      ),
    );
  }
}
