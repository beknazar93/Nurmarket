// 2026-12-13 (пакет Б): экран оплаты, способ «Смешанная» — парные поля «Наличные» / «Безналом», подсказка, кнопка «Оплатить» только при обеих частях > 0.
import 'package:drift/native.dart';
import 'package:flutter/material.dart';
import 'package:flutter_localizations/flutter_localizations.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:nurmarket/core/api/api_client.dart';
import 'package:nurmarket/core/api/session_store.dart';
import 'package:nurmarket/core/db/database.dart';
import 'package:nurmarket/core/providers.dart';
import 'package:nurmarket/core/theme/theme.dart';
import 'package:nurmarket/features/payment/payment_screen.dart';
import 'package:nurmarket/features/sale/cart.dart';
import 'package:nurmarket/features/shift/shift_repository.dart';
import 'package:nurmarket/l10n/app_localizations.dart';

class _Api extends ApiClient {
  _Api() : super(SessionStore());
  @override
  Future<dynamic> get(String path, {Map<String, dynamic>? query, Duration? timeout}) async => throw ApiException('Нет связи с сервером.');
}

class _Fixed extends SessionController {
  @override
  Session? build() => const Session(email: 'a@x.kg', access: 'a', refresh: 'r', userId: 'u', role: 'owner', isOwner: true, companyName: 'Нур', cashboxId: 'b', cashboxName: 'Касса 1');
}

class _OpenShift extends ShiftController {
  @override
  ShiftState build() => const ShiftState(shift: ShiftInfo(id: 'sh1'));
}

void main() {
  late AppDatabase db;
  setUp(() => db = AppDatabase(NativeDatabase.memory()));
  tearDown(() => db.close());

  Future<void> open(WidgetTester t, {String lang = 'ru', double scale = 1.0}) async {
    t.view.physicalSize = const Size(720, 1280);
    t.view.devicePixelRatio = 2.0;
    t.platformDispatcher.textScaleFactorTestValue = scale;
    addTearDown(() {
      t.view.resetPhysicalSize();
      t.view.resetDevicePixelRatio();
      t.platformDispatcher.clearTextScaleFactorTestValue();
    });
    await t.pumpWidget(
      ProviderScope(
        overrides: [
          databaseProvider.overrideWithValue(db),
          apiProvider.overrideWithValue(_Api()),
          sessionProvider.overrideWith(_Fixed.new),
          shiftProvider.overrideWith(_OpenShift.new),
        ],
        child: MaterialApp(
          theme: buildTheme(dark: false),
          locale: Locale(lang),
          supportedLocales: AppLocalizations.supportedLocales,
          localizationsDelegates: const [AppLocalizations.delegate, GlobalMaterialLocalizations.delegate, GlobalWidgetsLocalizations.delegate, GlobalCupertinoLocalizations.delegate],
          home: const PaymentScreen(),
        ),
      ),
    );
    ProviderScope.containerOf(t.element(find.byType(Scaffold).first)).read(cartProvider.notifier).restore(Cart(lines: [CartLine(productId: 'p', name: 'Кофе', price: 430)]));
    await t.pumpAndSettle();
  }

  bool payEnabled(WidgetTester t) => t.widget<FilledButton>(find.byKey(const Key('doPayBtn'))).onPressed != null;
  String cardText(WidgetTester t) => t.widget<TextField>(find.byKey(const Key('mixedCardPart'))).controller!.text;

  for (final lang in ['ru', 'ky', 'uz', 'en', 'tr']) {
    testWidgets('смешанная: наличные 100 → безнал 330, кнопка включается — $lang', (t) async {
      await open(t, lang: lang, scale: 1.3);
      expect(t.takeException(), isNull);
      // 4 способа в ряд, подписи не обрезаны многоточием в тесте на размере 360 dp
      await t.tap(find.byIcon(Icons.call_split_rounded));
      await t.pumpAndSettle();
      await t.drag(find.byType(ListView).first, const Offset(0, -400)); // ниже сгиба строки строятся лениво
      await t.pumpAndSettle();
      expect(find.byKey(const Key('mixedCardPart')), findsOneWidget);
      expect(payEnabled(t), isFalse, reason: 'части ещё не введены');
      await t.enterText(find.byType(TextField).first, '100');
      await t.pumpAndSettle();
      expect(cardText(t), '330');
      expect(payEnabled(t), isTrue);
      // ввод безнала пересчитывает наличные
      await t.enterText(find.byKey(const Key('mixedCardPart')), '30.5');
      await t.pumpAndSettle();
      expect(t.widget<TextField>(find.byType(TextField).first).controller!.text, '399.50');
      expect(payEnabled(t), isTrue);
      expect(t.takeException(), isNull);
    });
  }

  testWidgets('смешанная: наличные = итог или больше итога — безнал пуст, оплатить нельзя', (t) async {
    await open(t);
    await t.tap(find.byIcon(Icons.call_split_rounded));
    await t.pumpAndSettle();
    await t.enterText(find.byType(TextField).first, '430');
    await t.pumpAndSettle();
    expect(payEnabled(t), isFalse, reason: 'нет безналичной части — это обычные наличные');
    await t.enterText(find.byType(TextField).first, '500');
    await t.pumpAndSettle();
    expect(cardText(t), '');
    expect(payEnabled(t), isFalse);
    // вернулись на «Наличные»: поля очищены, оплата «ровно» доступна
    await t.tap(find.byIcon(Icons.payments_outlined));
    await t.pumpAndSettle();
    expect(find.byKey(const Key('mixedCardPart')), findsNothing);
    expect(payEnabled(t), isTrue);
  });
}
