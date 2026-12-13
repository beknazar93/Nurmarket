// 2026-12-13 («Скан sunmi не работает»): строка «Встроенный сканер Sunmi» в Профиле и экран проверки — только на Sunmi, статус, камеры, «Скопировать сведения».
import 'package:drift/drift.dart' show driftRuntimeOptions;
import 'package:drift/native.dart';
import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:flutter_localizations/flutter_localizations.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:nurmarket/core/db/database.dart';
import 'package:nurmarket/core/hw/hw_scanner.dart';
import 'package:nurmarket/core/hw/sunmi_camera.dart';
import 'package:nurmarket/core/providers.dart';
import 'package:nurmarket/core/theme/theme.dart';
import 'package:nurmarket/features/profile/sunmi_scanner_screen.dart';
import 'package:nurmarket/l10n/app_localizations.dart';

Widget _app(AppDatabase db, Widget home, {String lang = 'ru'}) => ProviderScope(
  overrides: [databaseProvider.overrideWithValue(db)],
  child: MaterialApp(
    theme: buildTheme(dark: false),
    locale: Locale(lang),
    supportedLocales: AppLocalizations.supportedLocales,
    localizationsDelegates: const [AppLocalizations.delegate, GlobalMaterialLocalizations.delegate, GlobalCupertinoLocalizations.delegate, GlobalWidgetsLocalizations.delegate],
    home: home,
  ),
);

void main() {
  TestWidgetsFlutterBinding.ensureInitialized();
  late AppDatabase db;
  final calls = <String>[];
  String? clip;
  var sunmi = true;

  setUp(() {
    driftRuntimeOptions.dontWarnAboutMultipleDatabases = true;
    db = AppDatabase(NativeDatabase.memory());
    SunmiCam.resetForTests();
    HwScanner.resetForTests();
    SunmiCam.isAndroidOverride = true;
    calls.clear();
    clip = null;
    sunmi = true;
    final m = TestDefaultBinaryMessengerBinding.instance.defaultBinaryMessenger;
    m.setMockMethodCallHandler(SunmiCam.channel, (c) async {
      calls.add(c.method);
      switch (c.method) {
        case 'info':
          return {
            'manufacturer': sunmi ? 'SUNMI' : 'samsung',
            'model': sunmi ? 'T2mini' : 'SM-A',
            'sdk': 25,
            'cameraFeature': true,
            'sunmiScanner': true,
            'permission': true,
            'cameras': [
              {'id': 0, 'facing': 'back', 'orientation': 0},
              {'id': 1, 'facing': 'front', 'orientation': 0},
            ],
          };
        case 'status':
          return {'state': 'noCamera', 'permission': true, 'camFps': 0.0, 'decodeFps': 0.0, 'lastCode': '4600682000013', 'lastFormat': 32, 'lastAgoMs': 3000, 'reconnects': 2};
        case 'attachPreview':
          return 7;
      }
      return null;
    });
    m.setMockMethodCallHandler(SystemChannels.platform, (c) async {
      if (c.method == 'Clipboard.setData') clip = (c.arguments as Map)['text'] as String?;
      return null;
    });
  });
  tearDown(() async {
    TestDefaultBinaryMessengerBinding.instance.defaultBinaryMessenger.setMockMethodCallHandler(SunmiCam.channel, null);
    TestDefaultBinaryMessengerBinding.instance.defaultBinaryMessenger.setMockMethodCallHandler(SystemChannels.platform, null);
    SunmiCam.resetForTests();
    HwScanner.resetForTests();
    await db.close();
  });

  Future<void> settle(WidgetTester t) async {
    for (var i = 0; i < 4; i++) {
      await t.runAsync(() => Future<void>.delayed(const Duration(milliseconds: 60)));
      await t.pump(const Duration(milliseconds: 50));
    }
  }

  testWidgets('не Sunmi: строки в Профиле нет', (t) async {
    sunmi = false;
    await t.pumpWidget(_app(db, const Scaffold(body: SunmiScannerTile())));
    await settle(t);
    expect(find.byKey(const Key('sunmiScannerTile')), findsNothing);
  });

  testWidgets('T2 Mini: строка есть, по умолчанию «Выключен»', (t) async {
    await t.pumpWidget(_app(db, const Scaffold(body: SunmiScannerTile())));
    await settle(t);
    expect(find.byKey(const Key('sunmiScannerTile')), findsOneWidget);
    expect(find.text('Встроенный сканер Sunmi'), findsOneWidget);
    expect(find.text('Выключен'), findsOneWidget);
  });

  testWidgets('экран проверки: камеры, статус, последний код, «Скопировать сведения», подсказка про кабель; на 5 языках без ошибок', (t) async {
    t.view.physicalSize = const Size(1336, 751);
    t.view.devicePixelRatio = 1;
    addTearDown(t.view.reset);
    for (final lang in ['ru', 'ky', 'uz', 'en', 'tr']) {
      await t.pumpWidget(const SizedBox()); // экран заново, прокрутка с начала
      await settle(t);
      await t.pumpWidget(_app(db, const SunmiScannerScreen(), lang: lang));
      await settle(t);
      expect(t.takeException(), isNull, reason: lang);
      expect(find.byKey(const Key('sunmiCam0')), findsOneWidget, reason: lang);
      expect(find.byKey(const Key('sunmiCam1')), findsOneWidget, reason: lang);
      expect(find.byKey(const Key('sunmiScannerSwitch')), findsOneWidget, reason: lang);
      expect(find.textContaining('4600682000013'), findsWidgets, reason: lang);
      await t.scrollUntilVisible(find.textContaining('T2 Mini'), 300, scrollable: find.byType(Scrollable).first);
      expect(find.textContaining('T2 Mini'), findsOneWidget, reason: lang);
    }
    // затем возвращаемся на русский и жмём «Скопировать сведения»
    await t.pumpWidget(_app(db, const SunmiScannerScreen()));
    await settle(t);
    expect(find.text('Камера не найдена'), findsWidgets);
    await t.ensureVisible(find.byKey(const Key('sunmiCopy')));
    await t.tap(find.byKey(const Key('sunmiCopy')));
    await t.pump();
    expect(clip, isNotNull);
    expect(clip, contains('T2mini'));
    expect(clip, contains('noCamera'));
    expect(clip, contains('4600682000013'));
    // уходим с экрана — камера отпускается
    await t.pumpWidget(const SizedBox());
    await settle(t);
    expect(calls, containsAll(['start', 'attachPreview', 'detachPreview', 'stop']));
  });

  testWidgets('выбор второй камеры сохраняется и перезапускает камеру', (t) async {
    t.view.physicalSize = const Size(1336, 751);
    t.view.devicePixelRatio = 1;
    addTearDown(t.view.reset);
    await t.pumpWidget(_app(db, const SunmiScannerScreen()));
    await settle(t);
    await t.ensureVisible(find.byKey(const Key('sunmiCam1')));
    await t.tap(find.byKey(const Key('sunmiCam1')));
    await settle(t);
    expect(calls.where((c) => c == 'start').length, 2);
    final saved = await t.runAsync(() => db.getSetting(SunmiCam.cameraKey));
    expect(saved, '1');
    await t.pumpWidget(const SizedBox());
    await settle(t);
  });
}
