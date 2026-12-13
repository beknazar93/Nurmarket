import 'package:flutter/services.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:nurmarket/core/hw/hw_scanner.dart';

// 2026-12-13 (режим кассы для терминалов, пакет В): поток кодов встроенного сканера и защита от двойного кода рассылка/клавиатура.
void main() {
  TestWidgetsFlutterBinding.ensureInitialized();
  late DateTime clock;

  setUp(() {
    HwScanner.resetForTests();
    clock = DateTime(2026, 12, 13, 10);
    HwScanner.now = () => clock;
  });
  tearDown(HwScanner.resetForTests);

  test('код рассылки попадает в поток', () async {
    final got = <String>[];
    final sub = HwScanner.codes.listen(got.add);
    HwScanner.feedBroadcast(' 4600001234567 ');
    HwScanner.feedBroadcast('   ');
    await Future<void>.delayed(Duration.zero);
    expect(got, ['4600001234567']);
    await sub.cancel();
  });

  test('рассылка, затем тот же код с клавиатуры за 300 мс — клавиатурный не принимается', () {
    HwScanner.feedBroadcast('4600001234567');
    clock = clock.add(const Duration(milliseconds: 120));
    expect(HwScanner.acceptKeyboard('4600001234567'), isFalse);
    // следующий скан того же товара — настоящий второй: принимается
    clock = clock.add(const Duration(milliseconds: 50));
    expect(HwScanner.acceptKeyboard('4600001234567'), isTrue);
  });

  test('клавиатура, затем та же рассылка за 300 мс — рассылка в поток не идёт', () async {
    final got = <String>[];
    final sub = HwScanner.codes.listen(got.add);
    expect(HwScanner.acceptKeyboard('4600001234567'), isTrue);
    clock = clock.add(const Duration(milliseconds: 200));
    HwScanner.feedBroadcast('4600001234567');
    await Future<void>.delayed(Duration.zero);
    expect(got, isEmpty);
    await sub.cancel();
  });

  test('тот же код позже 300 мс — новый скан, дубля нет', () async {
    final got = <String>[];
    final sub = HwScanner.codes.listen(got.add);
    HwScanner.feedBroadcast('111222');
    clock = clock.add(const Duration(milliseconds: 301));
    expect(HwScanner.acceptKeyboard('111222'), isTrue);
    clock = clock.add(const Duration(milliseconds: 301));
    HwScanner.feedBroadcast('111222');
    await Future<void>.delayed(Duration.zero);
    expect(got, ['111222', '111222']);
    await sub.cancel();
  });

  test('другой код с клавиатуры сразу после рассылки принимается', () {
    HwScanner.feedBroadcast('111222');
    expect(HwScanner.acceptKeyboard('333444'), isTrue);
  });

  test('две рассылки подряд одного кода — оба скана (покупатель взял два одинаковых товара)', () async {
    final got = <String>[];
    final sub = HwScanner.codes.listen(got.add);
    HwScanner.feedBroadcast('111222');
    clock = clock.add(const Duration(milliseconds: 100));
    HwScanner.feedBroadcast('111222');
    await Future<void>.delayed(Duration.zero);
    expect(got, ['111222', '111222']);
    await sub.cancel();
  });

  test('start подписывается на EventChannel, stop снимает; события Map и String доходят', () async {
    HwScanner.isAndroidOverride = true;
    var listening = 0;
    var cancelled = 0;
    const name = 'kg.nurcrm.nurmarket/scanner';
    final messenger = TestDefaultBinaryMessengerBinding.instance.defaultBinaryMessenger;
    messenger.setMockMethodCallHandler(const MethodChannel(name), (call) async {
      if (call.method == 'listen') listening++;
      if (call.method == 'cancel') cancelled++;
      return null;
    });
    addTearDown(() => messenger.setMockMethodCallHandler(const MethodChannel(name), null));

    HwScanner.start();
    HwScanner.start(); // повтор не создаёт вторую подписку
    await Future<void>.delayed(Duration.zero);
    expect(listening, 1);
    expect(HwScanner.running, isTrue);

    final got = <String>[];
    final sub = HwScanner.codes.listen(got.add);
    const codec = StandardMethodCodec();
    Future<void> emit(Object? v) async => messenger.handlePlatformMessage(name, codec.encodeSuccessEnvelope(v), (_) {});
    await emit({'code': 'AAA111', 'brand': 'Sunmi'});
    await emit('BBB222');
    await Future<void>.delayed(Duration.zero);
    expect(got, ['AAA111', 'BBB222']);

    HwScanner.stop();
    await Future<void>.delayed(Duration.zero);
    expect(cancelled, 1);
    expect(HwScanner.running, isFalse);
    await sub.cancel();
  });

  test('не Android: start ничего не включает', () {
    HwScanner.isAndroidOverride = false;
    HwScanner.start();
    expect(HwScanner.running, isFalse);
  });
}
