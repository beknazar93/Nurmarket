import 'package:flutter_test/flutter_test.dart';
import 'package:nurmarket/core/hw/camera_scan_rules.dart';

// 2026-12-13 («Скан sunmi не работает»): правила камеры-сканера — подтверждение двумя кадрами, один скан за показ товара, повтор после паузы 0,7 с.
void main() {
  final t0 = DateTime(2026, 12, 13, 10);
  DateTime at(int ms) => t0.add(Duration(milliseconds: ms));
  late CameraScanRules r;
  setUp(() => r = CameraScanRules());

  const ean = '4600682000013'; // EAN-13 с верной контрольной цифрой
  const ean13 = CamFormat.ean13;

  test('контрольная цифра: верный EAN-13, EAN-8, UPC-A; неверные и не цифры — нет', () {
    expect(CamFormat.checkDigitOk('4006381333931'), isTrue);
    expect(CamFormat.checkDigitOk('96385074'), isTrue);
    expect(CamFormat.checkDigitOk('036000291452'), isTrue);
    expect(CamFormat.checkDigitOk('4006381333932'), isFalse);
    expect(CamFormat.checkDigitOk('12345'), isFalse);
    expect(CamFormat.checkDigitOk('40063813339AB'), isFalse);
  });

  test('EAN-13 с верной цифрой: одного кадра хватает', () {
    expect(r.accept('4006381333931', ean13, at(0)), '4006381333931');
  });

  test('EAN-13 с неверной цифрой: один кадр не принимается, два подряд — принимаются', () {
    expect(r.accept('4006381333932', ean13, at(0)), isNull);
    expect(r.accept('4006381333932', ean13, at(150)), '4006381333932');
  });

  test('Code128 и QR: нужны два кадра подряд', () {
    expect(r.accept('ABC-123', CamFormat.code128, at(0)), isNull);
    expect(r.accept('ABC-123', CamFormat.code128, at(140)), 'ABC-123');
    expect(r.accept('NMC12345', CamFormat.qr, at(1000)), isNull);
    expect(r.accept('NMC12345', CamFormat.qr, at(1140)), 'NMC12345');
  });

  test('два чтения дальше 0,7 с друг от друга — не подтверждение', () {
    expect(r.accept('ABC-123', CamFormat.code128, at(0)), isNull);
    expect(r.accept('ABC-123', CamFormat.code128, at(900)), isNull); // как первый кадр нового показа
    expect(r.accept('ABC-123', CamFormat.code128, at(1040)), 'ABC-123');
  });

  test('случайное неверное чтение другого кода кадр между двумя верными не мешает и сам не принимается', () {
    expect(r.accept('ABC-123', CamFormat.code128, at(0)), isNull);
    expect(r.accept('ABC-12', CamFormat.code128, at(140)), isNull); // мусор
    expect(r.accept('ABC-123', CamFormat.code128, at(280)), 'ABC-123');
  });

  test('пока товар перед окном — один скан; сколько бы кадров ни пришло', () {
    expect(r.accept(ean, ean13, at(0)), ean);
    for (var ms = 140; ms <= 5000; ms += 140) {
      expect(r.accept(ean, ean13, at(ms)), isNull, reason: 'кадр $ms мс');
    }
  });

  test('код исчез не меньше 0,7 с — новый показ даёт новый скан; меньше 0,7 с — нет', () {
    expect(r.accept(ean, ean13, at(0)), ean);
    expect(r.accept(ean, ean13, at(140)), isNull);
    // пауза 0,6 с: товар не убирали
    expect(r.accept(ean, ean13, at(740)), isNull);
    // пауза ровно 0,7 с — убрали и поднесли снова
    expect(r.accept(ean, ean13, at(1440)), ean);
    expect(r.accept(ean, ean13, at(1580)), isNull);
  });

  test('два разных товара подряд: каждый принимается один раз, возврат к первому после паузы — снова', () {
    const a = '4006381333931';
    const b = '96385074';
    expect(r.accept(a, ean13, at(0)), a);
    expect(r.accept(b, CamFormat.ean8, at(150)), b);
    expect(r.accept(a, ean13, at(300)), isNull); // первый ещё перед окном (виден 300 мс назад)
    expect(r.accept(b, CamFormat.ean8, at(300)), isNull);
    expect(r.accept(a, ean13, at(1100)), a); // первый пропадал 0,8 с
  });

  test('пустой и слишком длинный код отбрасываются', () {
    expect(r.accept('  ', ean13, at(0)), isNull);
    expect(r.accept('1' * 129, CamFormat.code128, at(0)), isNull);
  });

  test('сброс забывает показанный товар', () {
    expect(r.accept(ean, ean13, at(0)), ean);
    r.reset();
    expect(r.accept(ean, ean13, at(100)), ean);
  });

  test('таблица не растёт без конца', () {
    for (var i = 0; i < 200; i++) {
      r.accept('CODE-$i', CamFormat.code39, at(i * 10000));
    }
    expect(r.accept('CODE-199', CamFormat.code39, at(199 * 10000 + 100)), 'CODE-199');
  });
}
