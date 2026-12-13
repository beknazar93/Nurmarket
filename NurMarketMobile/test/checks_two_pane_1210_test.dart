// 2026-12-10 (аудит мобилки, адаптивность): «Чеки» на планшете (≥ 840 dp) — две колонки «список | карточка чека»; на телефоне — как раньше (список, карточка отдельным экраном).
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
import 'package:nurmarket/features/checks/checks_screen.dart';
import 'package:nurmarket/l10n/app_localizations.dart';

class _Api extends ApiClient {
  _Api() : super(SessionStore());
  @override
  Future<dynamic> get(String path, {Map<String, dynamic>? query, Duration? timeout}) async {
    if (path.startsWith('api/main/pos/sales/s')) {
      return {'id': 's1', 'number': 5, 'total': '430.00', 'payment_method': 'cash', 'items': <dynamic>[]};
    }
    if (path.contains('sales')) {
      return {
        'results': [
          {'id': 's1', 'number': 5, 'total': '430.00', 'payment_method': 'cash', 'first_item_name': 'Кофе'},
          {'id': 's2', 'number': 6, 'total': '85.00', 'payment_method': 'cash', 'first_item_name': 'Вода'},
        ],
      };
    }
    throw ApiException('Нет связи с сервером.');
  }
}

class _Fixed extends SessionController {
  @override
  Session? build() => const Session(email: 'k@x.kg', access: 'a', refresh: 'r', userId: 'k1', userName: 'Кассир', cashboxId: 'b', cashboxName: 'Касса 1');
}

void main() {
  late AppDatabase db;
  setUp(() => db = AppDatabase(NativeDatabase.memory()));
  tearDown(() => db.close());

  Future<void> open(WidgetTester t, Size size) async {
    t.view.physicalSize = size * 2;
    t.view.devicePixelRatio = 2.0;
    final prev = FlutterError.onError;
    FlutterError.onError = (d) {
      if (d.exceptionAsString().contains('not supported by all of its localization delegates')) return;
      prev?.call(d);
    };
    addTearDown(() {
      FlutterError.onError = prev;
      t.view.resetPhysicalSize();
      t.view.resetDevicePixelRatio();
    });
    await t.pumpWidget(
      ProviderScope(
        overrides: [databaseProvider.overrideWithValue(db), apiProvider.overrideWithValue(_Api()), sessionProvider.overrideWith(_Fixed.new)],
        child: MaterialApp(
          theme: buildTheme(dark: false),
          locale: const Locale('ru'),
          supportedLocales: AppLocalizations.supportedLocales,
          localizationsDelegates: const [AppLocalizations.delegate, GlobalMaterialLocalizations.delegate, GlobalWidgetsLocalizations.delegate, GlobalCupertinoLocalizations.delegate],
          home: const Scaffold(body: ChecksScreen()),
        ),
      ),
    );
    for (var k = 0; k < 6; k++) {
      await t.runAsync(() => Future<void>.delayed(const Duration(milliseconds: 20)));
      await t.pump(const Duration(milliseconds: 100));
    }
  }

  Future<void> close(WidgetTester t) async {
    await t.pumpWidget(const SizedBox());
    await t.pump(const Duration(seconds: 2));
  }

  testWidgets('планшет 1280×800: справа подсказка «выберите чек»; нажатие по чеку открывает карточку справа, без отдельного экрана и кнопки «назад»', (t) async {
    await open(t, const Size(1280, 800));
    final l = lookupAppLocalizations(const Locale('ru'));
    expect(find.text('Чек №000005'), findsOneWidget);
    expect(find.text(l.checkPickOne), findsOneWidget);
    expect(find.byType(CheckDetailScreen), findsNothing);
    await t.tap(find.text('Чек №000005'));
    for (var k = 0; k < 4; k++) {
      await t.runAsync(() => Future<void>.delayed(const Duration(milliseconds: 20)));
      await t.pump(const Duration(milliseconds: 100));
    }
    expect(find.byType(CheckDetailScreen), findsOneWidget, reason: 'карточка чека — в правой колонке');
    expect(find.text(l.checkPickOne), findsNothing);
    expect(find.byType(BackButton), findsNothing);
    expect(find.text('Чек №000006'), findsOneWidget, reason: 'список слева остался');
    await t.tap(find.text('Чек №000006'));
    for (var k = 0; k < 4; k++) {
      await t.runAsync(() => Future<void>.delayed(const Duration(milliseconds: 20)));
      await t.pump(const Duration(milliseconds: 100));
    }
    expect(t.widget<CheckDetailScreen>(find.byType(CheckDetailScreen)).row.number, '6', reason: 'другой чек заменил карточку');
    await close(t);
  });

  testWidgets('телефон 360×780: одна колонка, подсказки справа нет', (t) async {
    await open(t, const Size(360, 780));
    final l = lookupAppLocalizations(const Locale('ru'));
    expect(find.text('Чек №000005'), findsOneWidget);
    expect(find.text(l.checkPickOne), findsNothing);
    expect(find.byType(CheckDetailScreen), findsNothing);
    await close(t);
  });
}
