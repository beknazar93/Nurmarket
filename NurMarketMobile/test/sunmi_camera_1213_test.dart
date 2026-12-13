import 'package:flutter/services.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:nurmarket/core/hw/hw_scanner.dart';
import 'package:nurmarket/core/hw/sunmi_camera.dart';

// 2026-12-13 («Скан sunmi не работает»): путь «кадр камеры → правила → общий поток HwScanner», пауза камеры при чужом экране, сведения для владельца.
void main() {
  TestWidgetsFlutterBinding.ensureInitialized();
  late DateTime clock;
  final calls = <MethodCall>[];

  setUp(() {
    HwScanner.resetForTests();
    SunmiCam.resetForTests();
    calls.clear();
    clock = DateTime(2026, 12, 13, 10);
    HwScanner.now = () => clock;
    SunmiCam.isAndroidOverride = true;
    TestDefaultBinaryMessengerBinding.instance.defaultBinaryMessenger.setMockMethodCallHandler(SunmiCam.channel, (c) async {
      calls.add(c);
      if (c.method == 'info') {
        return {'manufacturer': 'SUNMI', 'model': 'T2mini', 'sdk': 25, 'cameraFeature': true, 'sunmiScanner': true, 'permission': true, 'cameras': [{'id': 0, 'facing': 'back', 'orientation': 0}]};
      }
      return null;
    });
  });
  tearDown(() {
    TestDefaultBinaryMessengerBinding.instance.defaultBinaryMessenger.setMockMethodCallHandler(SunmiCam.channel, null);
    HwScanner.resetForTests();
    SunmiCam.resetForTests();
  });

  test('чтения камеры идут через правила в общий поток кодов, повторы кадров не дублируют скан', () async {
    final got = <String>[];
    final sub = HwScanner.codes.listen(got.add);
    expect(HwScanner.feedCamera('4006381333931', 32, beep: false), isTrue);
    clock = clock.add(const Duration(milliseconds: 140));
    expect(HwScanner.feedCamera('4006381333931', 32, beep: false), isFalse);
    clock = clock.add(const Duration(milliseconds: 800));
    expect(HwScanner.feedCamera('4006381333931', 32, beep: false), isTrue); // убрали и поднесли снова
    await Future<void>.delayed(Duration.zero);
    expect(got, ['4006381333931', '4006381333931']);
    await sub.cancel();
  });

  test('сведения об аппарате: T2 Sunmi — по умолчанию выключено, число камер', () async {
    final i = await SunmiCam.info();
    expect(i, isNotNull);
    expect(i!.isSunmi, isTrue);
    expect(i.defaultOn, isFalse);
    expect(i.sunmiScanner, isTrue);
    expect(i.cameras.single.id, 0);
  });

  test('не Android — сведений нет', () async {
    SunmiCam.isAndroidOverride = false;
    expect(await SunmiCam.info(), isNull);
  });

  test('камера в паузе, только если уступили все экраны и проверка не открыта', () async {
    final a = Object();
    final b = Object();
    await SunmiCam.addUser(a, const SunmiCamSettings(enabled: true));
    await SunmiCam.addUser(b, const SunmiCamSettings(enabled: true));
    expect(calls.where((c) => c.method == 'start').length, 1, reason: 'второй экран камеру заново не запускает');
    SunmiCam.setHeld(a, true);
    expect(SunmiCam.held, isFalse);
    SunmiCam.setHeld(b, true);
    expect(SunmiCam.held, isTrue);
    SunmiCam.setForced(true);
    expect(SunmiCam.held, isFalse);
    SunmiCam.setForced(false);
    expect(SunmiCam.held, isTrue);
    await SunmiCam.removeUser(a);
    expect(calls.where((c) => c.method == 'stop'), isEmpty);
    await SunmiCam.removeUser(b);
    expect(calls.last.method, 'stop');
  });

  test('смена камеры или зеркала перезапускает камеру, прежние настройки — нет', () async {
    final a = Object();
    await SunmiCam.addUser(a, const SunmiCamSettings(enabled: true));
    await SunmiCam.addUser(a, const SunmiCamSettings(enabled: true));
    expect(calls.where((c) => c.method == 'start').length, 1);
    await SunmiCam.addUser(a, const SunmiCamSettings(enabled: true, mirror: true));
    expect(calls.where((c) => c.method == 'start').length, 2);
    expect(calls.where((c) => c.method == 'start').last.arguments, {'cameraId': -1, 'mirror': true});
    await SunmiCam.removeUser(a);
  });

  test('состояние камеры разбирается из ответа Kotlin', () {
    final st = SunmiCamStatus.fromMap({'state': 'noCamera', 'permission': true, 'camFps': 14.5, 'decodeFps': 6.9, 'lastCode': '4600', 'lastFormat': 32, 'lastAgoMs': 1200, 'reconnects': 3, 'held': false});
    expect(st.problem, isTrue);
    expect(st.ok, isFalse);
    expect(st.camFps, 14.5);
    expect(st.reconnects, 3);
    expect(const SunmiCamStatus(state: 'off').problem, isFalse);
    expect(const SunmiCamStatus(state: 'ok').problem, isFalse);
  });

  test('«Скопировать сведения»: модель, камеры, состояние и последний код без лишнего', () {
    final text = SunmiCam.report(
      info: const SunmiCamInfo(manufacturer: 'SUNMI', model: 'T2mini', sdk: 25, cameraFeature: true, sunmiScanner: true, cameras: [(id: 0, facing: 'back')]),
      status: const SunmiCamStatus(state: 'ok', cameraId: 0, width: 640, height: 480, camFps: 14.9, decodeFps: 6.8, lastCode: '4600682000013', lastFormat: 32, lastAgoMs: 2500, reconnects: 1),
      settings: const SunmiCamSettings(enabled: true),
      lastAccepted: '4600682000013',
    );
    expect(text, contains('SUNMI T2mini'));
    expect(text, contains('SDK 25'));
    expect(text, contains('№0 back'));
    expect(text, contains('640×480'));
    expect(text, contains('EAN-13'));
    expect(text, contains('Последний принятый код: 4600682000013'));
  });

  test('штатный экран Sunmi: прочитанные значения уходят в тот же поток кодов', () async {
    TestDefaultBinaryMessengerBinding.instance.defaultBinaryMessenger.setMockMethodCallHandler(SunmiCam.channel, (c) async {
      if (c.method == 'scanActivity') {
        return [
          {'type': 'EAN13', 'value': '4600682000013'},
          {'type': 'QR', 'value': '  '},
        ];
      }
      return null;
    });
    final got = <String>[];
    final sub = HwScanner.codes.listen(got.add);
    expect(await SunmiCam.scanWithSunmiScreen(), 1);
    await Future<void>.delayed(Duration.zero);
    expect(got, ['4600682000013']);
    await sub.cancel();
  });
}
