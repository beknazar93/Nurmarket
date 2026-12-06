// 2026-12-05 (просьба бэкенда): плашка «укажите номер телефона» (кому показывать, «Сделано», «Убрать», неверный номер, ошибки,
// пустой список, нет связи) и обязательный телефон нового сотрудника. Сервер NurCRM — только фейки.
import 'package:drift/native.dart';
import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:flutter_localizations/flutter_localizations.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_secure_storage/flutter_secure_storage.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:nurmarket/core/api/api_client.dart';
import 'package:nurmarket/core/api/session_store.dart';
import 'package:nurmarket/core/db/database.dart';
import 'package:nurmarket/core/providers.dart';
import 'package:nurmarket/core/theme/theme.dart';
import 'package:nurmarket/features/admin/admin_more.dart' show Employee;
import 'package:nurmarket/features/admin/staff_form.dart';
import 'package:nurmarket/features/home/home_screen.dart';
import 'package:nurmarket/features/home/phone_request.dart';
import 'package:nurmarket/features/simple/simple_more_screen.dart';
import 'package:nurmarket/features/simple/simple_totals_screen.dart';
import 'package:nurmarket/l10n/app_localizations.dart';

/// Подставной сервер: уведомления в памяти, PATCH профиля и DELETE с управляемыми ошибками.
class _Server extends ApiClient {
  _Server() : super(SessionStore());
  final notes = <Map<String, dynamic>>[];
  final log = <String>[];
  final queries = <Map<String, dynamic>?>[];
  Object? profileBody;
  ApiException? listError;
  ApiException? patchError;
  final deleteErrors = <String, ApiException>{};
  Map<String, dynamic> profile = {};

  void add(String id, {String type = 'phone_request', String title = 'Укажите номер телефона', String message = 'Нужен для связи с вами.', bool read = false}) =>
      notes.add({'id': id, 'type': type, 'title': title, 'message': message, 'is_read': read});

  int count(String prefix) => log.where((x) => x.startsWith(prefix)).length;

  /// Всё, что касается плашки (прочие запросы экранов не считаем).
  List<String> get calls => [for (final x in log) if (x.contains('notifications') || x.startsWith('PATCH')) x];

  @override
  Future<dynamic> get(String path, {Map<String, dynamic>? query, Duration? timeout}) async {
    log.add('GET $path');
    if (path == 'api/main/notifications/') {
      queries.add(query);
      if (listError != null) throw listError!;
      return {'count': notes.length, 'results': [for (final n in notes) {...n}]};
    }
    if (path == 'api/users/profile/') return profile;
    throw ApiException('Нет связи с сервером.');
  }

  @override
  Future<dynamic> post(String path, {Object? body, Map<String, String>? headers, Duration? timeout}) async {
    log.add('POST $path');
    if (path == 'api/users/employees/create/') {
      profileBody = body;
      return {'id': 55};
    }
    throw ApiException('Нет связи с сервером.');
  }

  @override
  Future<dynamic> patch(String path, {Object? body}) async {
    log.add('PATCH $path');
    profileBody = body;
    if (patchError != null) throw patchError!;
    return {};
  }

  @override
  Future<dynamic> delete(String path) async {
    log.add('DELETE $path');
    final id = path.split('/').where((p) => p.isNotEmpty).last;
    final e = deleteErrors[id];
    if (e != null) throw e;
    notes.removeWhere((n) => n['id'] == id);
    return null;
  }
}

class _Switch extends SessionController {
  _Switch(this.first);
  final Session first;
  @override
  Session? build() => first;
  void change(Session? s) => state = s;
}

const _owner = Session(email: 'o@x.kg', access: 'a', refresh: 'r', userId: 'own', userName: 'Бакыт О.', role: 'owner', roleCode: 'owner', isOwner: true, companyName: 'Нур', cashboxId: 'b', cashboxName: 'Касса 1', perms: []);
const _admin = Session(email: 'a@x.kg', access: 'a', refresh: 'r', userId: 'adm', userName: 'Админ', role: 'Администратор', roleCode: 'admin', cashboxId: 'b', perms: []);
const _cashier = Session(email: 'k@x.kg', access: 'a', refresh: 'r', userId: 'u1', userName: 'Айбек', role: 'Кассир', roleCode: 'salesperson', cashboxId: 'b', perms: [Session.sale]);

AppLocalizations _l(String lang) => lookupAppLocalizations(Locale(lang));

/// Смена «Итогов» без сервера (настоящая меняет провайдер прямо в initState экрана — как и в других тестах Простого режима).
class _NoShift extends ShiftController {
  @override
  Future<void> refresh() async {}
}

void main() {
  late AppDatabase db;
  late _Server srv;
  setUpAll(() async {
    final m = FontLoader('Montserrat');
    for (final w in ['Regular', 'Medium', 'SemiBold', 'Bold', 'ExtraBold']) {
      m.addFont(rootBundle.load('assets/fonts/Montserrat-$w.ttf'));
    }
    await m.load();
  });
  setUp(() {
    db = AppDatabase(NativeDatabase.memory());
    FlutterSecureStorage.setMockInitialValues({});
    srv = _Server();
  });
  tearDown(() async {
    ApiText.l = null;
    await db.close();
  });

  void phone(WidgetTester t, {double scale = 1.0, Size logical = const Size(360, 800)}) {
    t.view.physicalSize = logical * 2;
    t.view.devicePixelRatio = 2.0;
    t.platformDispatcher.textScaleFactorTestValue = scale;
    final prev = FlutterError.onError;
    // кыргызского нет в Material/Cupertino — Flutter только предупреждает (так же и в приложении)
    FlutterError.onError = (d) {
      if (d.exceptionAsString().contains('not supported by all of its localization delegates')) return;
      prev?.call(d);
    };
    addTearDown(() {
      FlutterError.onError = prev;
      t.view.resetPhysicalSize();
      t.view.resetDevicePixelRatio();
      t.platformDispatcher.clearTextScaleFactorTestValue();
    });
  }

  Widget app(Widget home, SessionController Function() session, {String lang = 'ru', bool dark = false}) => ProviderScope(
    overrides: [databaseProvider.overrideWithValue(db), pendingCountProvider.overrideWith((ref) => Stream.value(0)), apiProvider.overrideWithValue(srv), sessionProvider.overrideWith(session), shiftProvider.overrideWith(_NoShift.new)],
    child: MaterialApp(
      theme: buildTheme(dark: false),
      darkTheme: buildTheme(dark: true),
      themeMode: dark ? ThemeMode.dark : ThemeMode.light,
      locale: Locale(lang),
      supportedLocales: AppLocalizations.supportedLocales,
      localizationsDelegates: const [AppLocalizations.delegate, GlobalMaterialLocalizations.delegate, GlobalWidgetsLocalizations.delegate, GlobalCupertinoLocalizations.delegate],
      home: home,
    ),
  );

  Widget banner(Session s, {String lang = 'ru', bool dark = false}) =>
      app(const Scaffold(body: SingleChildScrollView(child: PhoneRequestBanner(margin: EdgeInsets.all(16)))), () => _Switch(s), lang: lang, dark: dark);

  Future<void> show(WidgetTester t, [Session s = _owner]) async {
    phone(t);
    await t.pumpWidget(banner(s));
    await t.pumpAndSettle();
  }

  Future<void> press(WidgetTester t, String key) async {
    await t.tap(find.byKey(Key(key)));
    await t.pumpAndSettle();
  }

  final plate = find.byKey(const Key('phoneRequest'));
  final field = find.byKey(const Key('phoneRequestField'));
  final error = find.byKey(const Key('phoneRequestError'));
  String errorText(WidgetTester t) => t.widget<Text>(error).data!;

  group('номер и роль', () {
    test('9–15 цифр, можно +, пробелы, скобки, дефисы; местный номер получает +996', () {
      expect(phoneForProfile('+996 (555) 12-34-56'), '+996555123456');
      expect(phoneForProfile('0555 123 456'), '+996555123456');
      expect(phoneForProfile('555123456'), '+996555123456');
      expect(phoneForProfile('996555123456'), '+996555123456');
      expect(phoneForProfile('00996555123456'), '+996555123456');
      expect(phoneForProfile('+7 900 123-45-67'), '+79001234567');
      for (final bad in ['', '   ', '12345678', '1234567890123456', '+996 555 12a 456', '555+123456', '+996']) {
        expect(phoneForProfile(bad), isNull, reason: bad);
      }
    });

    test('только role = owner или admin; подпись должности не обманывает; roleCode переживает перезапуск', () {
      expect(_owner.isOwnerOrAdminRole, isTrue);
      expect(_admin.isOwnerOrAdminRole, isTrue);
      expect(_cashier.isOwnerOrAdminRole, isFalse);
      expect(const Session(email: 'e', access: 'a', refresh: 'r', role: 'Администратор зала', roleCode: 'salesperson').isOwnerOrAdminRole, isFalse);
      expect(const Session(email: 'e', access: 'a', refresh: 'r', role: 'Старший администратор').isOwnerOrAdminRole, isFalse);
      expect(const Session(email: 'e', access: 'a', refresh: 'r', role: 'admin').isOwnerOrAdminRole, isTrue, reason: 'вход, сохранённый до обновления');
      expect(Session.fromJson(_admin.toJson()).roleCode, 'admin');
      expect(Session.fromJson(const {'email': 'e'}).roleCode, '');
    });

    test('профиль: roleCode берётся из role, а не из role_display', () async {
      srv.profile = {'id': 'adm', 'role': 'admin', 'role_display': 'Управляющий'};
      final c = ProviderContainer(overrides: [databaseProvider.overrideWithValue(db), apiProvider.overrideWithValue(srv), sessionProvider.overrideWith(() => _Switch(_cashier))]);
      addTearDown(c.dispose);
      c.read(sessionProvider);
      expect(await c.read(sessionProvider.notifier).refreshProfile(), isTrue);
      expect(c.read(sessionProvider)!.role, 'Управляющий');
      expect(c.read(sessionProvider)!.roleCode, 'admin');
      expect(c.read(sessionProvider)!.isOwnerOrAdminRole, isTrue);
    });
  });

  group('кому и когда показывается', () {
    testWidgets('владелец: title и message сервера, прочитанное тоже висит; запрос type=phone_request&limit=10', (t) async {
      srv.add('n1', read: true);
      await show(t);
      expect(plate, findsOneWidget);
      expect(find.text('Укажите номер телефона'), findsOneWidget);
      expect(find.text('Нужен для связи с вами.'), findsOneWidget);
      expect(find.text('Сделано'), findsOneWidget);
      expect(find.text('Убрать'), findsOneWidget);
      expect(srv.queries.single, {'type': 'phone_request', 'limit': 10});
      expect(t.takeException(), isNull);
    });

    testWidgets('администратор видит плашку', (t) async {
      srv.add('n1');
      await show(t, _admin);
      expect(plate, findsOneWidget);
    });

    testWidgets('кассир: плашки нет и сервер не спрашиваем', (t) async {
      srv.add('n1');
      await show(t, _cashier);
      expect(plate, findsNothing);
      expect(srv.log, isEmpty);
    });

    testWidgets('пустой список — ничего не показываем', (t) async {
      await show(t);
      expect(plate, findsNothing);
      expect(srv.calls, ['GET api/main/notifications/']);
    });

    testWidgets('сервер не учёл type и прислал другие уведомления — они не показываются и не удаляются', (t) async {
      srv.add('t1', type: 'tariff', title: 'Тариф');
      srv.add('n1');
      srv.add('s1', type: 'system', title: 'Новость');
      await show(t);
      expect(find.text('Тариф'), findsNothing);
      await press(t, 'phoneRequestRemove');
      expect(srv.calls.where((x) => x.startsWith('DELETE')), ['DELETE api/main/notifications/n1/']);
      expect(srv.notes.map((n) => n['id']), ['t1', 's1']);
    });

    testWidgets('нет связи — тихо: ни плашки, ни сообщения', (t) async {
      srv.add('n1');
      srv.listError = ApiException('Нет связи с сервером.');
      await show(t);
      expect(plate, findsNothing);
      expect(find.byType(SnackBar), findsNothing);
      expect(t.takeException(), isNull);
    });

    testWidgets('вернулись в приложение: без связи плашка остаётся, после «Убрать» на вебе — пропадает', (t) async {
      srv.add('n1');
      await show(t);
      Future<void> resume() async {
        for (final s in [AppLifecycleState.inactive, AppLifecycleState.hidden, AppLifecycleState.paused, AppLifecycleState.hidden, AppLifecycleState.inactive, AppLifecycleState.resumed]) {
          t.binding.handleAppLifecycleStateChanged(s);
        }
        await t.pumpAndSettle();
      }

      srv.listError = ApiException('Нет связи с сервером.');
      await resume();
      expect(plate, findsOneWidget);
      srv.listError = null;
      srv.notes.clear();
      await resume();
      expect(plate, findsNothing);
    });

    testWidgets('смена входа на кассира — плашка и набранный номер пропадают', (t) async {
      srv.add('n1');
      await show(t);
      await t.enterText(field, '0555');
      final c = ProviderScope.containerOf(t.element(find.byType(PhoneRequestBanner)));
      (c.read(sessionProvider.notifier) as _Switch).change(_cashier);
      await t.pumpAndSettle();
      expect(plate, findsNothing);
      (c.read(sessionProvider.notifier) as _Switch).change(_owner);
      await t.pumpAndSettle();
      expect(plate, findsOneWidget);
      expect(t.widget<TextField>(field).controller!.text, '');
    });
  });

  group('«Сделано»', () {
    testWidgets('неверный номер — подсказка у плашки, запросов нет', (t) async {
      srv.add('n1');
      await show(t);
      for (final bad in ['', '12345', '1234567890123456', 'abc555123456']) {
        await t.enterText(field, bad);
        await press(t, 'phoneRequestDone');
        expect(errorText(t), _l('ru').empPhoneBad, reason: bad);
      }
      expect(srv.calls, ['GET api/main/notifications/']);
      expect(plate, findsOneWidget);
    });

    testWidgets('верный номер: PATCH профиля, потом DELETE каждого уведомления; плашка уходит', (t) async {
      srv.add('n1');
      srv.add('n2');
      await show(t);
      await t.enterText(field, '0555 (12) 34-56');
      await press(t, 'phoneRequestDone');
      expect(srv.profileBody, {'phone_number': '+996555123456'});
      expect(srv.calls.skip(1), ['PATCH api/users/profile/', 'DELETE api/main/notifications/n1/', 'DELETE api/main/notifications/n2/']);
      expect(plate, findsNothing);
      expect(find.text(_l('ru').phoneReqSaved), findsOneWidget);
    });

    testWidgets('ошибка PATCH: плашка и номер остаются, понятный текст, DELETE нет; повтор проходит', (t) async {
      ApiText.l = _l('ru');
      srv.add('n1');
      await show(t);
      await t.enterText(field, '+996555123456');
      srv.patchError = ApiException('phone_number: bad', status: 400, payload: {'phone_number': ['Этот номер уже занят.']});
      await press(t, 'phoneRequestDone');
      expect(errorText(t), 'Номер не сохранён. Этот номер уже занят.');
      srv.patchError = ApiException('Нет связи с сервером.');
      await press(t, 'phoneRequestDone');
      expect(errorText(t), 'Номер не сохранён. Нет связи с сервером.');
      expect(plate, findsOneWidget);
      expect(t.widget<TextField>(field).controller!.text, '+996555123456');
      expect(srv.count('DELETE'), 0);
      srv.patchError = null;
      await press(t, 'phoneRequestDone');
      expect(plate, findsNothing);
      expect(srv.count('DELETE'), 1);
    });

    testWidgets('номер сохранён, а удалить не вышло: плашка остаётся и объясняет; «Убрать» потом убирает', (t) async {
      srv.add('n1');
      srv.add('n2');
      await show(t);
      srv.deleteErrors['n1'] = ApiException('Нет связи с сервером.');
      await t.enterText(field, '0555123456');
      await press(t, 'phoneRequestDone');
      expect(errorText(t), _l('ru').phoneReqSavedNotRemoved('Нет связи с сервером.'));
      expect(srv.count('DELETE'), 1, reason: 'без связи остальные не пробуем');
      srv.deleteErrors.clear();
      await press(t, 'phoneRequestRemove');
      expect(plate, findsNothing);
      expect(srv.notes, isEmpty);
    });

    testWidgets('двойное нажатие — один PATCH', (t) async {
      srv.add('n1');
      await show(t);
      await t.enterText(field, '0555123456');
      await t.tap(find.byKey(const Key('phoneRequestDone')));
      await t.tap(find.byKey(const Key('phoneRequestDone')), warnIfMissed: false);
      await t.pumpAndSettle();
      expect(srv.count('PATCH'), 1);
    });
  });

  group('«Убрать»', () {
    testWidgets('только DELETE (номер не отправляется), даже если поле заполнено', (t) async {
      srv.add('n1');
      srv.add('n2');
      await show(t);
      await t.enterText(field, '0555123456');
      await press(t, 'phoneRequestRemove');
      expect(srv.calls.skip(1), ['DELETE api/main/notifications/n1/', 'DELETE api/main/notifications/n2/']);
      expect(srv.count('PATCH'), 0);
      expect(plate, findsNothing);
    });

    testWidgets('404 — уже убрали на вебе: плашка уходит без ошибки', (t) async {
      srv.add('n1');
      await show(t);
      srv.deleteErrors['n1'] = ApiException('Not found.', status: 404);
      await press(t, 'phoneRequestRemove');
      expect(plate, findsNothing);
    });

    testWidgets('ошибка сервера: остаются только неудалённые и понятный текст', (t) async {
      srv.add('n1', title: 'Первое');
      srv.add('n2', title: 'Второе');
      await show(t);
      srv.deleteErrors['n2'] = ApiException('Ошибка сервера 500.', status: 500);
      await press(t, 'phoneRequestRemove');
      expect(find.text('Второе'), findsOneWidget);
      expect(errorText(t), _l('ru').phoneReqRemoveFailed('Ошибка сервера 500.'));
    });
  });

  group('экраны', () {
    testWidgets('главная: у владельца плашка есть, у кассира нет', (t) async {
      phone(t);
      srv.add('n1');
      await t.pumpWidget(app(const Scaffold(body: HomeScreen()), () => _Switch(_owner)));
      await t.pumpAndSettle();
      await t.scrollUntilVisible(plate, 200, scrollable: find.byType(Scrollable).first);
      expect(plate, findsOneWidget);
      expect(t.takeException(), isNull);
      await t.pumpWidget(const SizedBox());
      srv.log.clear();
      await t.pumpWidget(app(const Scaffold(body: HomeScreen()), () => _Switch(_cashier)));
      await t.pumpAndSettle();
      expect(plate, findsNothing);
      expect(srv.count('GET api/main/notifications/'), 0);
    });

    testWidgets('Простой режим: «Итоги» и «Ещё»', (t) async {
      phone(t);
      srv.add('n1');
      for (final screen in const <Widget>[SimpleTotalsScreen(), SimpleMoreScreen()]) {
        await t.pumpWidget(app(Scaffold(body: screen), () => _Switch(_owner)));
        await t.pumpAndSettle();
        expect(plate, findsOneWidget, reason: '${screen.runtimeType}');
        expect(t.takeException(), isNull);
        await t.pumpWidget(const SizedBox());
      }
    });

    for (final lang in ['ru', 'ky', 'uz', 'en', 'tr']) {
      testWidgets('вёрстка 360 dp, шрифт 1,3, $lang: с ошибкой без переполнения', (t) async {
        phone(t, scale: 1.3, logical: const Size(360, 640));
        srv.add('n1', message: 'Укажите номер телефона владельца, чтобы поддержка могла связаться с вами по срочным вопросам.');
        await t.pumpWidget(banner(_owner, lang: lang, dark: lang == 'ky'));
        await t.pumpAndSettle();
        srv.deleteErrors['n1'] = ApiException('Нет связи с сервером.');
        await t.enterText(field, '0555123456');
        await t.ensureVisible(find.byKey(const Key('phoneRequestDone')));
        await press(t, 'phoneRequestDone');
        expect(error, findsOneWidget);
        expect(find.text(_l(lang).phoneReqDone), findsOneWidget);
        expect(t.takeException(), isNull);
      });
    }
  });

  group('новый сотрудник: телефон обязателен', () {
    Future<void> openForm(WidgetTester t) async {
      phone(t);
      await t.pumpWidget(app(const StaffFormScreen(), () => _Switch(_owner)));
      await t.pumpAndSettle();
      await t.enterText(find.byKey(const Key('staffFirst')), 'Айгерим');
      await t.enterText(find.byKey(const Key('staffEmail')), 'a@shop.kg');
    }

    testWidgets('без номера — ошибка у поля, POST нет; с номером — phone_number в запросе', (t) async {
      await openForm(t);
      await t.tap(find.byKey(const Key('staffSave')));
      await t.pumpAndSettle();
      expect(find.text(_l('ru').empRequired), findsOneWidget);
      expect(srv.count('POST'), 0);
      await t.enterText(find.byKey(const Key('staffPhone')), '12');
      await t.tap(find.byKey(const Key('staffSave')));
      await t.pumpAndSettle();
      expect(find.text(_l('ru').empPhoneBad), findsWidgets);
      expect(srv.count('POST'), 0);
      await t.enterText(find.byKey(const Key('staffPhone')), '+996 (555) 123-456');
      await t.tap(find.byKey(const Key('staffSave')));
      await t.pumpAndSettle();
      expect(srv.count('POST api/users/employees/create/'), 1);
      expect((srv.profileBody as Map)['phone_number'], '+996555123456');
    });

    testWidgets('пустой телефон уехал за экран (прокрутили к правам) — всё равно не создаётся', (t) async {
      await openForm(t);
      FocusManager.instance.primaryFocus?.unfocus();
      await t.pumpAndSettle();
      await t.drag(find.byType(ListView), const Offset(0, -3000));
      await t.pumpAndSettle();
      expect(find.byKey(const Key('staffPhone')), findsNothing);
      await t.tap(find.byKey(const Key('staffSave')));
      await t.pumpAndSettle();
      expect(srv.count('POST'), 0);
      expect(find.text('${_l('ru').empPhone}: ${_l('ru').empRequired}'), findsOneWidget);
    });

    testWidgets('старого сотрудника без номера правка не блокирует', (t) async {
      phone(t);
      final old = Employee.fromJson(const {'id': '7', 'first_name': 'Нурлан', 'email': 'n@shop.kg', 'phone_number': null});
      await t.pumpWidget(app(StaffFormScreen(employee: old), () => _Switch(_owner)));
      await t.pumpAndSettle();
      await t.enterText(find.byKey(const Key('staffFirst')), 'Нурлан-бек');
      await t.tap(find.byKey(const Key('staffSave')));
      await t.pumpAndSettle();
      expect(srv.profileBody, {'first_name': 'Нурлан-бек'});
    });
  });
}
