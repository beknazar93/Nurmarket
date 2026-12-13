import 'dart:typed_data';

import 'package:crypto/crypto.dart';
import 'package:drift/native.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:nurmarket/core/db/database.dart';
import 'package:nurmarket/core/print/escpos.dart';
import 'package:nurmarket/core/print/printer_service.dart';
import 'package:nurmarket/core/print/receipt_style.dart';
import 'package:nurmarket/core/print/sunmi_builtin.dart';
import 'package:nurmarket/features/receipt/receipt.dart';

// 2026-12-13 («Вид чека», редактор чека мобилки): стандартный вид — чек печатается байт в байт как до редактора; что скрывается и что нельзя скрыть;
// свой текст, крупный размер, копии; хранение; действие на встроенный Sunmi и ESC/POS; «подхватить с кассы ПК».

Receipt _full() => Receipt(
  shop: 'NBS Маркет',
  inn: '01234567891011',
  address: 'г. Бишкек, ул. Киевская 95',
  number: '1744',
  shift: '12',
  at: DateTime(2026, 10, 20, 9, 15),
  cashier: 'Нур Тест',
  cashbox: 'Касса 1',
  lines: const [
    ReceiptLine(name: 'Картошка', qty: 0.5, unit: 'кг', price: 40, total: 20),
    ReceiptLine(name: 'Макароны «Макфа» спагетти 450г очень длинное название товара', qty: 2, unit: 'шт', price: 85, discount: 10, total: 160, article: 'CZ-031'),
  ],
  discount: 10,
  total: 180,
  received: 200,
  change: 20,
  eReceiptUrl: 'https://x.kg/c/1',
  client: 'Айгерим',
  clientPhone: '+996555',
  seller: 'Бек',
  note: 'Доставка',
);

Receipt _offlineDebt() => Receipt(
  shop: 'Магазин',
  number: 'off-1',
  at: DateTime(2026, 11, 1, 10, 0),
  lines: const [ReceiptLine(name: 'Хлеб', qty: 1, unit: 'шт', price: 30, total: 30)],
  total: 30,
  payment: 'debt',
  received: 10,
  debtDue: DateTime(2026, 12, 1),
  offline: true,
  weightRounding: 0.01,
);

Receipt _fiscalMixed() => Receipt(
  shop: 'Магазин',
  number: '5',
  at: DateTime(2026, 11, 1, 10, 0),
  lines: const [ReceiptLine(name: 'Хлеб', qty: 1, unit: 'шт', price: 30, total: 30)],
  total: 30,
  payment: 'mixed',
  cashAmount: 10,
  cardAmount: 20,
  fiscal: const ReceiptFiscal(regNumber: '123', fiscalModule: 'FM1', fd: '777', fpd: '999', checkUrl: 'https://tax.kg/c?x=1', taxes: [ReceiptTax('НДС 12%', 3.2)]),
);

Receipt _fiscalRich() => Receipt(
  shop: 'Магазин',
  inn: '123',
  address: 'Бишкек',
  number: '5',
  shift: '3',
  at: DateTime(2026, 11, 1, 10, 0),
  cashier: 'Кассир',
  lines: const [ReceiptLine(name: 'Хлеб', qty: 1, unit: 'шт', price: 30, total: 30)],
  total: 30,
  payment: 'mixed',
  cashAmount: 10,
  cardAmount: 20,
  fiscal: const ReceiptFiscal(regNumber: '123', fiscalModule: 'FM1', fd: '777', fpd: '999', checkUrl: 'https://tax.kg/c?x=1', taxes: [ReceiptTax('НДС 12%', 3.2)]),
);

String _hash(Uint8List b) => sha256.convert(b).toString().substring(0, 16);
String _text(List<PrintLine> l) => l.map((x) => x.text).join('\n');
bool _count(List<int> hay, List<int> needle, int times) {
  var n = 0;
  for (var i = 0; i + needle.length <= hay.length; i++) {
    var ok = true;
    for (var j = 0; j < needle.length && ok; j++) {
      ok = hay[i + j] == needle[j];
    }
    if (ok) n++;
  }
  return n == times;
}

void main() {
  group('вид по умолчанию — чек байт в байт как до редактора', () {
    // эталонные хэши сняты с прежнего кода escpos.dart (до «Вида чека») на тех же чеках
    final golden = <(String, Receipt Function(), int, String)>[
      ('1744', _full, 58, '92c62809df4921a6'),
      ('1744', _full, 80, '9caf4aa31d9aabaa'),
      ('off-1', _offlineDebt, 58, '58dd8a0eaf808bb4'),
      ('off-1', _offlineDebt, 80, 'efc67c1bdcdf6f5d'),
      ('5', _fiscalMixed, 58, '92cce7fe19c8da9c'),
      ('5', _fiscalMixed, 80, '1bb1246e610c1ae7'),
    ];
    for (final (n, make, mm, h) in golden) {
      test('чек $n, лента $mm мм', () {
        expect(_hash(receiptToEscPos(make(), paperMm: mm, openDrawer: true)), h);
        expect(_hash(receiptToEscPos(make(), paperMm: mm, openDrawer: true, style: ReceiptStyle.standard)), h);
      });
    }

    test('строки чека те же при style: null и стандартном', () {
      for (final mm in [58, 80]) {
        final a = receiptLines(_full(), lineWidth(mm));
        final b = receiptLines(_full(), lineWidth(mm), style: const ReceiptStyle());
        expect([for (final l in a) '${l.text}|${l.bold}|${l.big}|${l.center}'], [for (final l in b) '${l.text}|${l.bold}|${l.big}|${l.center}']);
      }
    });
  });

  group('что скрывается', () {
    final base = _text(receiptLines(_full(), 32));
    test('каждый переключатель убирает только свою строку', () {
      String without(ReceiptStyle s) => _text(receiptLines(_full(), 32, style: s));
      expect(without(const ReceiptStyle(showShop: false)), isNot(contains('NBS Маркет')));
      expect(without(const ReceiptStyle(showAddress: false)), isNot(contains('Киевская')));
      expect(without(const ReceiptStyle(showCashier: false)), isNot(contains('Кассир:')));
      expect(without(const ReceiptStyle(showCashbox: false)), isNot(contains('Касса:')));
      expect(without(const ReceiptStyle(showNumber: false)), isNot(contains('Чек №')));
      expect(without(const ReceiptStyle(showDate: false)), isNot(contains('20.10.2026')));
      expect(without(const ReceiptStyle(showArticle: false)), isNot(contains('Арт.')));
      expect(without(const ReceiptStyle(showDiscounts: false)), isNot(contains('скидка')));
      expect(without(const ReceiptStyle(showDiscounts: false)), isNot(contains('Скидка')));
      final noClient = without(const ReceiptStyle(showClient: false));
      expect(noClient, isNot(contains('Покупатель')));
      expect(noClient, isNot(contains('Тел. покупателя')));
      // остальное на месте
      expect(without(const ReceiptStyle(showShop: false)), contains('Киевская'));
      expect(base, contains('Покупатель: Айгерим'));
    });

    test('НЕЛЬЗЯ скрыть: позиции, количество, цена, ИТОГО, оплата, сдача, фискальные поля, «без связи»', () {
      const hideAll = ReceiptStyle(showShop: false, showAddress: false, showCashier: false, showCashbox: false, showNumber: false, showDate: false, showArticle: false, showDiscounts: false, showClient: false);
      final t = _text(receiptLines(_full(), 32, style: hideAll));
      expect(t, contains('1. Картошка'));
      expect(t, contains('0,500 кг x 40'));
      expect(t, contains('2 шт x 85'));
      expect(t, contains('ИТОГО'));
      expect(t, contains('Наличными'));
      expect(t, contains('Сдача'));
      final f = _text(receiptLines(_fiscalRich(), 32, style: hideAll));
      expect(f, contains('ФД: 777 ФПД: 999'));
      expect(f, contains('РН ККМ: 123'));
      expect(f, contains('ФМ: FM1'));
      expect(f, contains('НДС 12%'));
      expect(f, contains('Смешанная'));
      expect(f, contains('Наличными'));
      expect(f, contains('Безналичными'));
      final o = _text(receiptLines(_offlineDebt(), 32, style: hideAll));
      expect(o, contains('Чек сохранён без связи'));
      expect(o, contains('Долг'));
    });

    test('у фискального чека название, адрес, номер и дата не скрываются', () {
      const hide = ReceiptStyle(showShop: false, showAddress: false, showNumber: false, showDate: false);
      final t = _text(receiptLines(_fiscalRich(), 32, style: hide));
      expect(t, contains('Магазин'));
      expect(t, contains('Бишкек'));
      expect(t, contains('Чек № 000005'));
      expect(t, contains('01.11.2026'));
    });
  });

  group('свой текст, размер, копии', () {
    test('текст сверху — первой строкой, снизу — после «Спасибо»; телефон — под адресом', () {
      final lines = receiptLines(_full(), 32, style: const ReceiptStyle(headerText: 'Добро пожаловать', footerText: 'Ждём вас снова\nТел. доставки 0555', phone: '+996 312 000 000'));
      expect(lines.first.text, 'Добро пожаловать');
      expect(lines.first.center, isTrue);
      final txt = lines.map((l) => l.text).toList();
      expect(txt.indexOf('Спасибо за покупку!') + 1, txt.indexOf('Ждём вас снова'));
      expect(txt.last, 'Тел. доставки 0555');
      final addr = txt.indexWhere((l) => l.contains('Киевская'));
      expect(txt[addr + 1], 'Тел. +996 312 000 000');
    });

    test('длинный текст режется по длине и числу строк', () {
      final s = ReceiptStyle(headerText: List.generate(10, (i) => 'строка $i').join('\n'), footerText: 'я' * 900, phone: '9' * 80, copies: 9).normalized();
      expect(s.headerText.split('\n').length, ReceiptStyle.maxTextLines);
      expect(s.footerText.length, ReceiptStyle.maxTextChars);
      expect(s.phone.length, ReceiptStyle.maxPhoneChars);
      expect(s.copies, ReceiptStyle.maxCopies);
    });

    test('крупный текст: все строки двойные, строка вдвое короче, ничего не длиннее ширины', () {
      for (final w in [32, 48]) {
        final lines = receiptLines(_full(), w, style: const ReceiptStyle(large: true));
        expect(lines.every((l) => l.big), isTrue);
        expect(lines.every((l) => l.text.length <= w ~/ 2), isTrue, reason: 'ширина $w');
        expect(_text(lines), contains('ИТОГО'));
      }
      final bytes = receiptToEscPos(_full(), style: const ReceiptStyle(large: true));
      expect(bytes.where((b) => b == 0x11).length, greaterThan(10), reason: 'двойной размер (GS ! 0x11) ставится на каждую строку');
    });

    test('копии: N отрезок в одном задании, ящик — один раз в конце', () {
      final one = receiptToEscPos(_full(), openDrawer: true);
      final three = receiptToEscPos(_full(), openDrawer: true, style: const ReceiptStyle(copies: 3));
      expect(_count(three, [0x1D, 0x56, 0x42, 0x00], 3), isTrue);
      expect(_count(three, [0x1B, 0x70, 0x00, 25, 250], 1), isTrue);
      expect(three.length, greaterThan(one.length * 2));
      // ящик — после последней отрезки
      final lastCut = List.generate(three.length - 3, (i) => i).lastWhere((i) => three[i] == 0x1D && three[i + 1] == 0x56 && three[i + 2] == 0x42);
      final drawer = List.generate(three.length - 4, (i) => i).firstWhere((i) => three[i] == 0x1B && three[i + 1] == 0x70);
      expect(drawer, greaterThan(lastCut));
    });
  });

  group('хранение', () {
    test('json: туда и обратно; пусто и мусор — стандартный', () {
      const s = ReceiptStyle(showAddress: false, phone: '+996', headerText: 'Привет', footerText: 'Пока', large: true, copies: 2);
      expect(ReceiptStyle.fromJson(s.toJsonString()), s);
      expect(ReceiptStyle.fromJson(null).isStandard, isTrue);
      expect(ReceiptStyle.fromJson('').isStandard, isTrue);
      expect(ReceiptStyle.fromJson('{{не json').isStandard, isTrue);
      expect(ReceiptStyle.fromJson('[1,2]').isStandard, isTrue);
      expect(ReceiptStyle.fromJson('{"large":true}').large, isTrue);
      expect(ReceiptStyle.fromJson('{"large":true}').showShop, isTrue);
    });

    test('isStandard: любое отличие — не стандартный', () {
      expect(const ReceiptStyle().isStandard, isTrue);
      expect(const ReceiptStyle(showShop: false).isStandard, isFalse);
      expect(const ReceiptStyle(copies: 2).isStandard, isFalse);
      expect(const ReceiptStyle(headerText: 'x').isStandard, isFalse);
      expect(const ReceiptStyle(headerText: '   ').isStandard, isTrue);
    });

    test('PrinterService: сохранить, прочитать, «вернуть как было» стирает запись', () async {
      final db = AppDatabase(NativeDatabase.memory());
      addTearDown(db.close);
      final s = PrinterService(db);
      expect((await s.loadStyle()).isStandard, isTrue);
      await s.saveStyle(const ReceiptStyle(copies: 2, phone: '+996'));
      expect((await s.loadStyle()).copies, 2);
      await s.saveStyle(ReceiptStyle.standard);
      expect(await db.getSetting('printer.receiptStyle'), '');
      expect((await s.loadStyle()).isStandard, isTrue);
      // без базы (тесты, выход) — стандартный
      expect((await PrinterService(null).loadStyle()).isStandard, isTrue);
    });
  });

  group('действует на все принтеры и на повтор печати', () {
    late AppDatabase db;
    setUp(() => db = AppDatabase(NativeDatabase.memory()));
    tearDown(() async {
      SunmiBuiltIn.resetForTests();
      await db.close();
    });

    test('сетевой принтер: сохранённый вид и копии идут в байты', () async {
      final s = PrinterService(db)..retryDelay = Duration.zero;
      final sent = <Uint8List>[];
      s.sendOverride = (c, b) async => sent.add(b);
      await s.saveStyle(const ReceiptStyle(headerText: 'ПРИВЕТ', copies: 2));
      const cfg = PrinterConfig(kind: PrinterKind.network, address: '10.0.0.5');
      await s.printReceipt(_full(), config: cfg);
      expect(sent, hasLength(1));
      expect(_count(sent.single, [0x1D, 0x56, 0x42, 0x00], 2), isTrue);
      expect(_count(sent.single, encodeText('ПРИВЕТ', PrinterCodepage.cp866), 2), isTrue, reason: 'свой текст сверху — в каждой копии');
      // повтор печати того же чека берёт тот же вид
      await s.printReceipt(_full(), config: cfg);
      expect(sent, hasLength(2));
      expect(sent[1], sent[0]);
    });

    test('без сохранённого вида — байты как раньше', () async {
      final s = PrinterService(db);
      final sent = <Uint8List>[];
      s.sendOverride = (c, b) async => sent.add(b);
      const cfg = PrinterConfig(kind: PrinterKind.network, address: '10.0.0.5');
      await s.printReceipt(_full(), config: cfg);
      expect(sent.single, receiptToEscPos(_full()));
    });

    test('встроенный Sunmi: строки по виду, копии подряд, ящик один раз — на последней', () async {
      SunmiBuiltIn.isSunmiOverride = () async => true;
      final calls = <(List<String>, bool)>[];
      SunmiBuiltIn.printOverride = (lines, {String? qr, bool drawer = false}) async => calls.add(([for (final l in lines) l.text], drawer));
      final s = PrinterService(db);
      await s.saveStyle(const ReceiptStyle(headerText: 'ПРИВЕТ', copies: 3, showAddress: false));
      const cfg = PrinterConfig(sunmi: true, drawer: true);
      await s.printReceipt(_full(), config: cfg, afterSale: true);
      expect(calls, hasLength(3));
      expect(calls.every((c) => c.$1.first == 'ПРИВЕТ'), isTrue);
      expect(calls.any((c) => c.$1.any((t) => t.contains('Киевская'))), isFalse);
      expect(calls.map((c) => c.$2), [false, false, true]);
    });

    test('Sunmi: сбой второй копии — «часть ушла», третья не печатается', () async {
      SunmiBuiltIn.isSunmiOverride = () async => true;
      var n = 0;
      SunmiBuiltIn.printOverride = (lines, {String? qr, bool drawer = false}) async {
        if (++n == 2) throw const PrinterException(PrinterProblem.io, 'x');
      };
      final s = PrinterService(db);
      await s.saveStyle(const ReceiptStyle(copies: 3));
      await expectLater(
        s.printReceipt(_full(), config: const PrinterConfig(sunmi: true)),
        throwsA(isA<PrinterException>().having((e) => e.sent, 'sent', isTrue)),
      );
      expect(n, 2);
    });

    test('образец «Проверить печать»: переданный вид главнее сохранённого', () async {
      final s = PrinterService(db);
      final sent = <Uint8List>[];
      s.sendOverride = (c, b) async => sent.add(b);
      await s.saveStyle(const ReceiptStyle(copies: 3));
      await s.printReceipt(_full(), config: const PrinterConfig(kind: PrinterKind.network, address: '10.0.0.5'), style: ReceiptStyle.standard);
      expect(_count(sent.single, [0x1D, 0x56, 0x42, 0x00], 1), isTrue);
    });
  });

  group('подхватить с кассы ПК', () {
    test('флаги общих настроек и свой текст шаблона', () {
      final st = ReceiptStyle.fromKassaSettings(const ReceiptStyle(copies: 2), {
        'ShowStoreName': false,
        'ShowAddress': 'false',
        'ShowReceiptNumber': true,
        'ShowDate': 'true',
        'ReceiptTemplateJson': '{"Version":1,"Blocks":[{"Id":"header_text","On":true,"Text":"Привет с кассы"},{"Id":"footer_text","On":true,"Text":"Приходите ещё"},{"Id":"items","On":false}]}',
      })!;
      expect(st.showShop, isFalse);
      expect(st.showAddress, isFalse);
      expect(st.showNumber, isTrue);
      expect(st.showDate, isTrue);
      expect(st.headerText, 'Привет с кассы');
      expect(st.footerText, 'Приходите ещё');
      expect(st.copies, 2, reason: 'то, чего нет в кассе, остаётся как у телефона');
    });

    test('блок «Позиции» и «Итого» выключен на ПК — на телефоне они всё равно печатаются', () {
      final st = ReceiptStyle.fromKassaSettings(ReceiptStyle.standard, {
        'ReceiptTemplateJson': '{"Blocks":[{"Id":"items","On":false},{"Id":"total","On":false},{"Id":"header_text","On":false,"Text":"скрыт"}]}',
      })!;
      expect(st.headerText, '');
      expect(_text(receiptLines(_full(), 32, style: st)), contains('ИТОГО'));
    });

    test('нет настроек или нет нужных ключей — null (вид не меняется)', () {
      expect(ReceiptStyle.fromKassaSettings(ReceiptStyle.standard, null), isNull);
      expect(ReceiptStyle.fromKassaSettings(ReceiptStyle.standard, {'Language': 'ru'}), isNull);
      expect(ReceiptStyle.fromKassaSettings(ReceiptStyle.standard, {'ReceiptTemplateJson': '{{'}), isNull);
    });
  });
}
