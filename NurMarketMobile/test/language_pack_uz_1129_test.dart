// 2026-11-29 (жалоба владельца: «почему не могу выбрать, активировать и установить узбекский язык?»): закрытый язык нажимается,
// окно «Языковой пакет не подключён» с «Проверить снова»; пакет включился — язык выбирается и применяется без перезапуска; разбор ответа сервера шире.
// Сервер не трогается: подставной API, база в памяти.
import 'package:drift/native.dart';
import 'package:flutter/material.dart';
import 'package:flutter_localizations/flutter_localizations.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:nurmarket/core/api/api_client.dart';
import 'package:nurmarket/core/api/session_store.dart';
import 'package:nurmarket/core/db/database.dart';
import 'package:nurmarket/core/language_pack.dart';
import 'package:nurmarket/core/providers.dart';
import 'package:nurmarket/core/theme/theme.dart';
import 'package:nurmarket/features/profile/language_picker.dart';
import 'package:nurmarket/l10n/app_localizations.dart';

class _Fixed extends SessionController {
  @override
  Session? build() => const Session(email: 'o@x.kg', access: 'a', refresh: 'r', userId: 'u1', isOwner: true, role: 'owner');
}

class _Api extends ApiClient {
  _Api() : super(SessionStore());
  dynamic answer = const <dynamic>[];
  bool offline = false;
  int calls = 0;
  @override
  Future<dynamic> get(String path, {Map<String, dynamic>? query, Duration? timeout}) async {
    calls++;
    if (offline) throw ApiException('нет связи');
    return path == 'api/users/company/addons/' ? answer : const <dynamic>[];
  }
}

void main() {
  late AppDatabase db;
  late _Api api;
  setUp(() {
    db = AppDatabase(NativeDatabase.memory());
    api = _Api();
    LanguagePackGate.debugSet(false);
  });
  tearDown(() async {
    LanguagePackGate.debugSet(false);
    await db.close();
  });

  group('разбор ответа addons (обратно совместимо)', () {
    final now = DateTime(2026, 11, 29);
    bool g(dynamic d) => LanguagePackGate.parseGranted(d, now: now);

    test('прежние формы', () {
      expect(g([{'code': 'language', 'active': true}]), isTrue);
      expect(g([{'code': 'kassa-language', 'active': 'true', 'until': '2026-12-31'}]), isTrue);
      expect(g([{'code': 'language', 'active': false}]), isFalse);
      expect(g([{'code': 'language', 'active': true, 'until': '2026-11-01'}]), isFalse, reason: 'срок прошёл');
      expect(g([{'code': 'language'}]), isFalse, reason: 'без признака активности — не включён');
    });

    test('новые формы: results/data/addons, 1/"1"/is_active/status, expires_at, регистр, словарь', () {
      expect(g({'results': [{'code': 'LANGUAGE', 'active': 1}]}), isTrue);
      expect(g({'data': [{'slug': 'Kassa-Language', 'is_active': '1'}]}), isTrue);
      expect(g({'addons': [{'addon': {'code': 'language'}, 'status': 'active', 'expires_at': '2027-01-01T00:00:00Z'}]}), isTrue);
      expect(g([{'code': 'language', 'active': 1, 'expires_at': '2026-10-01'}]), isFalse);
      expect(g({'language': true}), isTrue);
      expect(g({'language': {'active': true, 'until': '2026-12-01'}}), isTrue);
      expect(g({'language': false}), isFalse);
      expect(g([{'code': 'other', 'active': true}]), isFalse);
    });
  });

  Widget app(Widget home) => ProviderScope(
    overrides: [databaseProvider.overrideWithValue(db), apiProvider.overrideWithValue(api), sessionProvider.overrideWith(_Fixed.new)],
    child: MaterialApp(
      theme: buildTheme(dark: false),
      locale: const Locale('ru'),
      supportedLocales: AppLocalizations.supportedLocales,
      localizationsDelegates: const [AppLocalizations.delegate, GlobalMaterialLocalizations.delegate, GlobalWidgetsLocalizations.delegate, GlobalCupertinoLocalizations.delegate],
      home: Scaffold(body: home),
    ),
  );

  testWidgets('закрытый узбекский нажимается; «Проверить снова» без пакета — пояснение; с пакетом — uz выбран и применён без перезапуска', (t) async {
    String? picked = 'нет';
    await t.pumpWidget(app(Builder(builder: (c) => TextButton(onPressed: () async => picked = await showLanguagePicker(c, current: 'ru'), child: const Text('go')))));
    await t.tap(find.text('go'));
    await t.pumpAndSettle();
    expect(api.calls, 1, reason: 'при открытии пакет проверяется заново');
    expect(find.byIcon(Icons.lock_outline_rounded), findsNWidgets(3), reason: 'en, tr, uz закрыты');

    await t.tap(find.byKey(const Key('lang_uz')));
    await t.pumpAndSettle();
    expect(find.byKey(const Key('langPackDialog')), findsOneWidget);
    expect(find.textContaining('Маркетплейс'), findsOneWidget, reason: 'сказано, где подключить');

    await t.tap(find.byKey(const Key('langPackCheck')));
    await t.pumpAndSettle();
    expect(find.text('Пакет «Язык» пока не подключён у компании'), findsOneWidget);

    api.offline = true;
    await t.tap(find.byKey(const Key('langPackCheck')));
    await t.pumpAndSettle();
    expect(find.text('Не удалось проверить: нет связи с сервером'), findsOneWidget, reason: 'нет связи — тихо, без ошибки, понятный текст');

    api.offline = false;
    api.answer = {'results': [{'code': 'language', 'active': 1}]};
    await t.tap(find.byKey(const Key('langPackCheck')));
    await t.pumpAndSettle();
    expect(find.byKey(const Key('langPackDialog')), findsNothing);
    expect(picked, 'uz', reason: 'пакет включился — язык выбран сразу');

    final c = ProviderScope.containerOf(t.element(find.byType(Scaffold).first));
    await t.runAsync(() => c.read(prefsProvider.notifier).setLocale('uz'));
    expect(c.read(prefsProvider).locale.languageCode, 'uz', reason: 'применяется без перезапуска');
    expect(LanguagePackGate.effective('uz'), 'uz', reason: 'и для ИИ');
  });

  testWidgets('пакет подключили после входа — при открытии списка замка уже нет', (t) async {
    api.answer = [{'code': 'language', 'active': true}];
    String? picked;
    await t.pumpWidget(app(Builder(builder: (c) => TextButton(onPressed: () async => picked = await showLanguagePicker(c, current: 'ru'), child: const Text('go')))));
    await t.tap(find.text('go'));
    await t.pumpAndSettle();
    expect(find.byIcon(Icons.lock_outline_rounded), findsNothing);
    await t.tap(find.byKey(const Key('lang_uz')));
    await t.pumpAndSettle();
    expect(picked, 'uz');
  });

  testWidgets('«Закрыть» — язык не меняется', (t) async {
    String? picked = 'нет';
    await t.pumpWidget(app(Builder(builder: (c) => TextButton(onPressed: () async => picked = await showLanguagePicker(c, current: 'ru'), child: const Text('go')))));
    await t.tap(find.text('go'));
    await t.pumpAndSettle();
    await t.tap(find.byKey(const Key('lang_tr')));
    await t.pumpAndSettle();
    await t.tap(find.text('Закрыть'));
    await t.pumpAndSettle();
    expect(find.byKey(const Key('langPackDialog')), findsNothing);
    expect(find.byKey(const Key('lang_tr')), findsOneWidget, reason: 'список остаётся открытым');
    expect(picked, 'нет');
  });
}
