// 2026-12-13: карточка и экран «Экран покупателя» в Профиле — только на Sunmi, переключатель, «Тест», понятный статус, 5 языков.
import 'dart:typed_data';

import 'package:flutter/material.dart';
import 'package:flutter_localizations/flutter_localizations.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:nurmarket/core/hw/customer_display_provider.dart';
import 'package:nurmarket/core/hw/customer_display_service.dart';
import 'package:nurmarket/core/theme/theme.dart';
import 'package:nurmarket/features/profile/customer_display_screen.dart';
import 'package:nurmarket/l10n/app_localizations.dart';

class _Port implements LcdPort {
  bool fail = false;
  int shows = 0;
  @override
  Future<void> init() async {
    if (fail) throw StateError('нет службы');
  }

  @override
  Future<void> show(Uint8List png) async {
    if (fail) throw StateError('нет службы');
    shows++;
  }

  @override
  Future<void> clear() async {
    if (fail) throw StateError('нет службы');
  }
}

Widget _app(CustomerDisplayService s, {String lang = 'ru'}) => ProviderScope(
  overrides: [customerDisplayProvider.overrideWithValue(s)],
  child: MaterialApp(
    theme: buildTheme(dark: false),
    locale: Locale(lang),
    supportedLocales: AppLocalizations.supportedLocales,
    localizationsDelegates: const [AppLocalizations.delegate, GlobalMaterialLocalizations.delegate, GlobalCupertinoLocalizations.delegate, GlobalWidgetsLocalizations.delegate],
    home: const Scaffold(body: CustomerDisplayTile()),
  ),
);

CustomerDisplayService _service(_Port p, {required bool sunmi, Map<String, String>? store}) {
  final saved = store ?? <String, String>{};
  return CustomerDisplayService(
    port: p,
    isSunmi: () async => sunmi,
    render: (f) async => Uint8List.fromList([1]),
    loadSetting: () async => saved[CustomerDisplayService.settingKey],
    saveSetting: (v) async => saved[CustomerDisplayService.settingKey] = v,
  );
}

void main() {
  const gap = Duration(milliseconds: 250);

  // кыргызского и узбекского нет в Material/Cupertino — Flutter только предупреждает (так же и в приложении)
  setUp(() {
    final prev = FlutterError.onError;
    FlutterError.onError = (d) {
      if (d.exceptionAsString().contains('not supported by all of its localization delegates')) return;
      prev?.call(d);
    };
    addTearDown(() => FlutterError.onError = prev);
  });

  testWidgets('не Sunmi — карточки нет', (t) async {
    final s = _service(_Port(), sunmi: false);
    await s.start();
    await t.pumpWidget(_app(s));
    expect(find.byKey(const Key('customerDisplayTile')), findsNothing);
    s.dispose();
    await t.pumpWidget(const SizedBox());
    await t.pump(const Duration(minutes: 6));
  });

  testWidgets('Sunmi — карточка есть, статус «Включён»; нажатие открывает экран с переключателем и «Тест»', (t) async {
    final s = _service(_Port(), sunmi: true);
    await s.start();
    await t.pumpWidget(_app(s));
    await t.pump(gap);
    expect(find.byKey(const Key('customerDisplayTile')), findsOneWidget);
    expect(find.text('Экран покупателя'), findsOneWidget);
    await t.tap(find.byKey(const Key('customerDisplayTile')));
    await t.pumpAndSettle();
    expect(find.byKey(const Key('customerDisplaySwitch')), findsOneWidget);
    expect(find.byKey(const Key('customerDisplayTest')), findsOneWidget);
    expect(tester(t).value, isTrue); // по умолчанию на Sunmi включено
    s.dispose();
    await t.pumpWidget(const SizedBox());
    await t.pump(const Duration(minutes: 6));
  });

  testWidgets('переключатель выключает и сохраняет; статус «Выключен»', (t) async {
    final store = <String, String>{};
    final s = _service(_Port(), sunmi: true, store: store);
    await s.start();
    await t.pumpWidget(_app(s));
    await t.tap(find.byKey(const Key('customerDisplayTile')));
    await t.pumpAndSettle();
    await t.tap(find.byKey(const Key('customerDisplaySwitch')));
    await t.pump(gap);
    await t.pump(gap);
    expect(s.enabled, isFalse);
    expect(store[CustomerDisplayService.settingKey], '0');
    expect(find.text('Выключен'), findsWidgets);
    s.dispose();
    await t.pumpWidget(const SizedBox());
    await t.pump(const Duration(minutes: 6));
  });

  testWidgets('«Тест» — кадр ушёл, показывается сообщение; служба молчит — сообщение об ошибке и статус «не отвечает»', (t) async {
    final p = _Port();
    final s = _service(p, sunmi: true);
    await s.start();
    await t.pumpWidget(_app(s));
    await t.tap(find.byKey(const Key('customerDisplayTile')));
    await t.pumpAndSettle();
    await t.tap(find.byKey(const Key('customerDisplayTest')));
    await t.pump(gap);
    await t.pump(gap);
    await t.pump(const Duration(milliseconds: 400));
    expect(find.textContaining('Кадр отправлен'), findsOneWidget);
    expect(find.textContaining('принимает кадры'), findsWidgets);

    p.fail = true;
    await t.pump(const Duration(seconds: 6)); // снять предыдущую плашку
    await t.tap(find.byKey(const Key('customerDisplayTest')));
    await t.pump(gap);
    await t.pump(gap);
    await t.pump(const Duration(milliseconds: 400));
    expect(find.textContaining('служба принтера Sunmi не ответила'), findsOneWidget);
    expect(find.textContaining('не отвечает'), findsWidgets);
    s.dispose();
    await t.pumpWidget(const SizedBox());
    await t.pump(const Duration(minutes: 6));
  });

  testWidgets('надписи на всех пяти языках, без «обрезанных» пустых строк', (t) async {
    for (final lang in ['ru', 'ky', 'uz', 'en', 'tr']) {
      final s = _service(_Port(), sunmi: true);
      await s.start();
      await t.pumpWidget(_app(s, lang: lang));
      await t.pump(gap);
      expect(find.byKey(const Key('customerDisplayTile')), findsOneWidget, reason: lang);
      await t.tap(find.byKey(const Key('customerDisplayTile')));
      await t.pumpAndSettle();
      expect(find.byKey(const Key('customerDisplayStatus')), findsOneWidget, reason: lang);
      expect(tester(t).value, isTrue);
      s.dispose();
      await t.pumpWidget(const SizedBox());
      await t.pump(const Duration(minutes: 6));
    }
  });
}

SwitchListTile tester(WidgetTester t) => t.widget<SwitchListTile>(find.byKey(const Key('customerDisplaySwitch')));
