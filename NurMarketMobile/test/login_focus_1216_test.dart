// 2026-12-16 (аудит 16.12): после ошибки входа курсор возвращается в поле пароля (раньше фокус терялся — нужно было нажимать на поле).
import 'package:drift/native.dart';
import 'package:flutter/material.dart';
import 'package:flutter_localizations/flutter_localizations.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:go_router/go_router.dart';
import 'package:nurmarket/core/api/api_client.dart';
import 'package:nurmarket/core/api/session_store.dart';
import 'package:nurmarket/core/db/database.dart';
import 'package:nurmarket/core/providers.dart';
import 'package:nurmarket/core/theme/theme.dart';
import 'package:nurmarket/features/auth/login_screen.dart';
import 'package:nurmarket/l10n/app_localizations.dart';

class _MemStore extends SessionStore {
  @override
  Future<Session?> load() async => null;
  @override
  Future<void> save(Session s) async {}
  @override
  Future<void> clear() async {}
}

class _WrongPasswordApi extends ApiClient {
  _WrongPasswordApi(super.store);
  @override
  Future<Map<String, dynamic>> login(String email, String password, {String? deviceKey, String? deviceName, bool replaceDevice = false}) async =>
      throw ApiException('Неверно', status: 401);
  @override
  Future<dynamic> get(String path, {Map<String, dynamic>? query, Duration? timeout}) async => throw ApiException('нет', status: 404);
}

void main() {
  TestWidgetsFlutterBinding.ensureInitialized();
  final ru = lookupAppLocalizations(const Locale('ru'));

  testWidgets('неверный пароль: сообщение и курсор снова в поле пароля', (t) async {
    final db = AppDatabase(NativeDatabase.memory());
    addTearDown(db.close);
    final store = _MemStore();
    final router = GoRouter(routes: [GoRoute(path: '/', builder: (_, _) => const LoginScreen())]);
    addTearDown(router.dispose);
    await t.pumpWidget(
      ProviderScope(
        overrides: [databaseProvider.overrideWithValue(db), sessionStoreProvider.overrideWithValue(store), apiProvider.overrideWithValue(_WrongPasswordApi(store))],
        child: MaterialApp.router(
          routerConfig: router,
          theme: buildTheme(dark: false),
          locale: const Locale('ru'),
          supportedLocales: AppLocalizations.supportedLocales,
          localizationsDelegates: const [AppLocalizations.delegate, GlobalMaterialLocalizations.delegate, GlobalWidgetsLocalizations.delegate, GlobalCupertinoLocalizations.delegate],
        ),
      ),
    );
    await t.pump();
    await t.enterText(find.byKey(const Key('loginEmail')), 'a@b.kg');
    await t.enterText(find.byKey(const Key('loginPassword')), 'badpass');
    await t.pump();
    await t.tap(find.widgetWithText(FilledButton, ru.signIn));
    await t.runAsync(() => Future<void>.delayed(const Duration(milliseconds: 200)));
    await t.pumpAndSettle();
    expect(find.text(ru.loginWrong), findsOneWidget);
    expect(t.widget<TextField>(find.byKey(const Key('loginPassword'))).focusNode!.hasFocus, isTrue);
    final ctl = t.widget<TextField>(find.byKey(const Key('loginPassword'))).controller!;
    expect(ctl.selection.start, 0);
    expect(ctl.selection.end, 'badpass'.length, reason: 'введённое выделено — можно сразу печатать заново');
  });
}
