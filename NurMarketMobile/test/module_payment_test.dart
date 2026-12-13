// 2026-12-13: оплата платного модуля Маркетплейса по QR ELQR (billing/invoices kind=modules): расчёт, счёт, статус, 402 с pay и без,
// 409, один ключ при повторе и обрыве, закрытие и возврат, кассир, запасной путь, раскладка, 5 языков. Настоящий сервер не вызывается.
import 'dart:async';
import 'dart:convert';
import 'dart:io';

import 'package:drift/native.dart';
import 'package:flutter/material.dart';
import 'package:flutter/services.dart' show FontLoader, rootBundle;
import 'package:flutter_localizations/flutter_localizations.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:nurmarket/core/api/api_client.dart';
import 'package:nurmarket/core/api/server_capabilities.dart';
import 'package:nurmarket/core/api/session_store.dart';
import 'package:nurmarket/core/db/database.dart';
import 'package:nurmarket/core/modules/func_modules.dart';
import 'package:nurmarket/core/providers.dart';
import 'package:nurmarket/core/theme/theme.dart';
import 'package:nurmarket/features/marketplace/billing.dart';
import 'package:nurmarket/features/marketplace/marketplace_content.dart';
import 'package:nurmarket/features/marketplace/marketplace_data.dart';
import 'package:nurmarket/features/marketplace/marketplace_module_screen.dart';
import 'package:nurmarket/features/marketplace/marketplace_strings.dart';
import 'package:nurmarket/features/marketplace/module_payment.dart';
import 'package:nurmarket/features/marketplace/module_payment_screen.dart';
import 'package:nurmarket/features/marketplace/subscription_screen.dart';
import 'package:nurmarket/l10n/app_localizations.dart';

typedef _H = Future<dynamic> Function(String method, String path, Object? body, Map<String, String>? headers);

class _Api extends ApiClient {
  _Api(this.h) : super(SessionStore());
  final _H h;
  final calls = <String>[];
  final posts = <Map<String, dynamic>>[]; // тела POST billing/invoices/ (без preview) + заголовок
  @override
  Future<dynamic> get(String path, {Map<String, dynamic>? query, Duration? timeout}) {
    calls.add('GET $path');
    return h('GET', path, null, null);
  }

  @override
  Future<dynamic> post(String path, {Object? body, Map<String, String>? headers, Duration? timeout}) {
    calls.add('POST $path');
    if (path == 'api/users/billing/invoices/' && body is Map && body['preview'] != true) posts.add({'body': body, 'key': headers?['Idempotency-Key']});
    return h('POST', path, body, headers);
  }

  @override
  Future<dynamic> send(String method, String path, {Object? body, Map<String, String>? headers, Duration? timeout}) {
    calls.add('$method $path');
    return h(method, path, body, headers);
  }
}

const _png = 'iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==';

/// Банк и сервер NurCRM в памяти: расчёт, счета с идемпотентностью, статус, модули компании.
class _Srv {
  String module = 'estimate';
  bool billingAvailable = true;
  bool onGet = false; // GET счёта присылает QR
  String status = 'pending';
  String? previewError; // код 409 на расчёт
  String? createError; // код 409 на создание
  int created = 0;
  bool dropResponse = false; // следующий ответ на создание теряется (счёт создан, ответ не дошёл)
  bool previewDown = false;
  Completer<void>? holdCreate;
  DateTime expires = DateTime.now().add(const Duration(minutes: 20));
  String kind = 'modules';
  bool moduleOn = false;
  bool payRequired = true;
  Object? payBody = {'amount': '83.00', 'days': 16, 'text': 'Оплата за 16 дней'};
  final byKey = <String, String>{};
  final ids = <String, Map<String, dynamic>>{};
  final putBodies = <Object?>[];
  final overrides = <String, Map<String, dynamic>>{};

  Map<String, dynamic> inv(String id, {bool qr = true}) => {
    'invoice_id': id,
    'status': status,
    'kind': kind,
    'modules': [module],
    'amount': '83.00',
    'bank_fee': '30.00',
    'lines': [
      {'title': 'Модуль «Смета», 16 дн.', 'amount': '53.00'},
      {'title': 'Комиссия банка', 'amount': '30.00'},
    ],
    'expires_at': expires.toIso8601String(),
    'valid_until': '2026-12-29',
    'notice': 'Деньги не возвращаются.',
    if (qr) 'qr_image': _png,
    if (qr) 'qr_link': 'https://bank/pay/$id',
  };

  Future<dynamic> handle(String m, String p, Object? b, Map<String, String>? h) async {
    if (p == 'api/users/billing/config/') return {'available': billingAvailable, 'plans': [], 'mode': 'live'};
    if (p == 'api/users/billing/invoices/' && m == 'POST') {
      final body = (b as Map).cast<String, dynamic>();
      if (body['preview'] == true) {
        if (previewDown) throw ApiException('Нет связи с сервером.');
        if (previewError != null) throw ApiException('x', status: 409, payload: {'code': previewError});
        return {
          'days': 16,
          'until': '2026-12-29',
          'subtotal': '53.00',
          'bank_fee': '30.00',
          'amount': '83.00',
          'lines': [
            {'title': 'Модуль «Смета», 16 дн.', 'amount': '53.00'},
          ],
          'notice': 'Деньги за модуль не возвращаются. Сумма считается сервером.',
        };
      }
      final key = h?['Idempotency-Key'];
      if (key == null) throw ApiException('Idempotency-Key', status: 400, payload: {'code': 'invalid'});
      if (createError != null) throw ApiException('x', status: 409, payload: {'code': createError});
      if (holdCreate != null) await holdCreate!.future;
      var id = byKey[key];
      if (id == null) {
        id = 'inv${++created}';
        byKey[key] = id;
        ids[id] = inv(id);
      }
      if (dropResponse) {
        dropResponse = false;
        throw ApiException('Нет связи с сервером.');
      }
      return inv(id);
    }
    final g = RegExp(r'^api/users/billing/invoices/([^/]+)/$').firstMatch(p);
    if (g != null && m == 'GET') {
      final id = g.group(1)!;
      if (!ids.containsKey(id)) throw ApiException('Не найдено', status: 404);
      return {...inv(id, qr: onGet), ...?overrides[id]};
    }
    if (p == 'api/users/company/modules/' && m == 'PUT') {
      putBodies.add(b);
      if (payRequired) throw ApiException('Нужна оплата', status: 402, payload: {'code': 'payment_required', 'pay': payBody});
      moduleOn = true;
      return _company();
    }
    if (p == 'api/users/company/modules/' && m == 'GET') return _company();
    if (p == 'api/users/func-modules/') {
      return {
        'items': [
          {'id': 'coupons', 'enabled': moduleOn, 'source': moduleOn ? 'purchased' : 'off'},
        ],
      };
    }
    if (p.startsWith('api/public/modules')) return jsonDecode(_modulesJson);
    if (p.startsWith('api/public/tariffs')) return jsonDecode(_tariffsJson);
    if (p == 'api/main/capabilities/') return {'features': ['billing_elqr']};
    throw ApiException('Не найдено', status: 404);
  }

  Map<String, dynamic> _company() => {
    'profile': 'grocery',
    'version': 'v1',
    'modules': ['scales_labels', if (moduleOn) module],
    'items': [
      {'id': 'scales_labels', 'enabled': true, 'source': 'default'},
      {'id': module, 'enabled': moduleOn, 'source': moduleOn ? 'added' : 'off'},
    ],
  };
}

final _modulesJson = File('test/fixtures/marketplace_public_modules.json').readAsStringSync();
final _tariffsJson = File('test/fixtures/marketplace_public_tariffs.json').readAsStringSync();

class _Fixed extends SessionController {
  final Session s;
  _Fixed(this.s);
  @override
  Session? build() => s;
}

const _owner = Session(email: 'o@x.kg', access: 'a', refresh: 'r', userId: 'o1', userName: 'Бакыт', role: 'owner', isOwner: true, companyName: 'Нур', cashboxId: 'b');
const _cashier = Session(email: 'k@x.kg', access: 'a', refresh: 'r', userId: 'u1', userName: 'Айбек', role: 'cashier', companyName: 'Нур', cashboxId: 'b', perms: []);

AppLocalizations _lx(String lang) => lookupAppLocalizations(Locale(lang));

Future<void> _fonts() async {
  final m = FontLoader('Montserrat');
  for (final w in ['Regular', 'Medium', 'SemiBold', 'Bold', 'ExtraBold']) {
    m.addFont(rootBundle.load('assets/fonts/Montserrat-$w.ttf'));
  }
  await m.load();
}

/// Ответы базы и фейка приходят вне часов теста — даём им время и прокручиваем кадры.
Future<void> _pumpFor(WidgetTester t, {int n = 10, int ms = 100}) async {
  for (var i = 0; i < n; i++) {
    await t.runAsync(() => Future<void>.delayed(const Duration(milliseconds: 15)));
    await t.pump(Duration(milliseconds: ms));
  }
}

void main() {
  late AppDatabase db;
  late _Srv srv;
  late _Api api;

  setUpAll(() async {
    TestWidgetsFlutterBinding.ensureInitialized();
    await _fonts();
    MarketplaceContent.setForTests(MarketplaceContent.fromJson((jsonDecode(File('assets/marketplace/content.json').readAsStringSync()) as Map).cast<String, dynamic>()));
  });
  setUp(() {
    db = AppDatabase(NativeDatabase.memory());
    srv = _Srv();
    api = _Api(srv.handle);
    ServerCapabilities.debugSet(const ['billing_elqr']);
    FuncModules.reset();
  });
  tearDown(() async {
    ServerCapabilities.debugSet(null);
    await db.close();
  });

  Widget app(Widget home, {Session s = _owner, String lang = 'ru', ApiClient? client}) => ProviderScope(
    overrides: [
      databaseProvider.overrideWithValue(db),
      pendingCountProvider.overrideWith((ref) => Stream.value(0)),
      apiProvider.overrideWithValue(client ?? api),
      sessionProvider.overrideWith(() => _Fixed(s)),
    ],
    child: MaterialApp(
      theme: buildTheme(dark: false),
      locale: Locale(lang),
      supportedLocales: AppLocalizations.supportedLocales,
      localizationsDelegates: const [AppLocalizations.delegate, GlobalMaterialLocalizations.delegate, GlobalWidgetsLocalizations.delegate, GlobalCupertinoLocalizations.delegate],
      home: home,
    ),
  );

  Widget screen({String lang = 'ru', Object? pay}) => app(ModulePaymentScreen(moduleId: 'estimate', moduleName: 'Смета', pay: pay, pollEvery: const Duration(milliseconds: 200)), lang: lang);
  void phone(WidgetTester t, {Size size = const Size(360, 780), double scale = 1.0}) {
    t.view.physicalSize = size * 2;
    t.view.devicePixelRatio = 2;
    t.platformDispatcher.textScaleFactorTestValue = scale;
    addTearDown(() {
      t.view.reset();
      t.platformDispatcher.clearTextScaleFactorTestValue();
    });
  }

  Future<void> close(WidgetTester t) async {
    await t.pumpWidget(const SizedBox());
    await t.pump(const Duration(seconds: 1));
  }

  Future<ModulePayAttempt?> stored(WidgetTester t) async => t.runAsync<ModulePayAttempt?>(() => ModulePayStore(db, 'o@x.kg').load('estimate'));
  Future<void> remember(WidgetTester t, ModulePayAttempt a) async => t.runAsync(() => ModulePayStore(db, 'o@x.kg').save('estimate', a));

  // ------------------------------------------------------------------ разбор ответов
  group('разбор ответов и ошибок', () {
    test('расчёт: дни, срок, строки, комиссия, сумма и условия; условия бывают и по языкам', () {
      final q = ModuleQuote.parse({
        'days': 16,
        'until': '2026-12-29',
        'subtotal': '53.00',
        'bank_fee': '30.00',
        'amount': '83.00',
        'lines': [
          {'title': 'Смета', 'amount': '53.00'},
          {'name': {'ru': 'Налог', 'en': 'Tax'}, 'amount': 0},
          {'amount': 5},
        ],
        'notice': {'ru': 'Не возвращаются', 'ky': 'Кайтарылбайт'},
      }, lang: 'ky');
      expect(q.days, 16);
      expect(q.until, DateTime(2026, 12, 29));
      expect((q.subtotal, q.bankFee, q.amount), (53.0, 30.0, 83.0));
      expect(q.lines.map((x) => x.title), ['Смета', 'Налог'], reason: 'строка без названия пропускается, язык — запасной русский');
      expect(q.notice, 'Кайтарылбайт');
      final empty = ModuleQuote.parse(null);
      expect((empty.amount, empty.days, empty.notice), (0.0, 0, null));
    });

    test('подсказка pay из 402: разные имена полей, строка, пусто', () {
      expect(ModulePayHint.parse({'amount': '83.00', 'days': 16, 'text': 'Т'}).amount, 83);
      final b = ModulePayHint.parse({'sum': 50, 'period_days': '30', 'notice': {'ru': 'Р', 'ky': 'К'}}, lang: 'ky');
      expect((b.amount, b.days, b.text), (50.0, 30, 'К'));
      expect(ModulePayHint.parse('Нужна оплата').text, 'Нужна оплата');
      expect(ModulePayHint.parse(null).isEmpty, isTrue);
      expect(ModulePayHint.parse(<String, dynamic>{}).isEmpty, isTrue);
      expect(ModulePayHint.parse(42).isEmpty, isTrue);
    });

    test('все 409 и общие ошибки классифицируются', () {
      ApiException e(int s, String c) => ApiException('x', status: s, payload: {'code': c});
      expect(classifyModulePay(e(409, 'module_no_payment')), ModulePayError.noPayment);
      expect(classifyModulePay(e(409, 'module_already_active')), ModulePayError.alreadyActive);
      expect(classifyModulePay(e(409, 'subscription_inactive')), ModulePayError.subscriptionInactive);
      expect(classifyModulePay(e(409, 'module_unknown')), ModulePayError.unknownModule);
      expect(classifyModulePay(e(409, 'billing_unavailable')), ModulePayError.unavailable);
      expect(classifyModulePay(e(429, 'too_many_invoices')), ModulePayError.tooMany);
      expect(classifyModulePay(e(502, 'bank_unavailable')), ModulePayError.bankUnavailable);
      expect(classifyModulePay(ApiException('x', status: 403)), ModulePayError.noRights);
      expect(classifyModulePay(ApiException('Нет связи')), ModulePayError.noConnection);
      expect(classifyModulePay(ApiException('x', status: 500)), ModulePayError.noConnection);
      expect(classifyModulePay(ApiException('x', status: 400)), ModulePayError.other);
      expect(isDefiniteAnswer(e(409, 'module_unknown')), isTrue);
      expect(isDefiniteAnswer(ApiException('Нет связи')), isFalse, reason: 'обрыв связи — ключ остаётся');
      expect(isDefiniteAnswer(ApiException('x', status: 500)), isFalse);
    });

    test('счёт модуля отличается от счёта подписки по kind', () {
      final m = BillingInvoice.parse({'invoice_id': 'i1', 'status': 'pending', 'kind': 'modules', 'modules': ['estimate'], 'notice': 'N'});
      expect(m.isModules, isTrue);
      expect(m.modules, ['estimate']);
      expect(m.notice, 'N');
      expect(BillingInvoice.parse({'invoice_id': 'i2', 'status': 'pending', 'kind': 'subscription'}).isModules, isFalse);
      expect(BillingInvoice.parse({'invoice_id': 'i3', 'status': 'pending', 'months': 1}).isModules, isFalse);
      expect(m.copyWith(status: BillingStatus.paid).modules, ['estimate'], reason: 'copyWith не теряет вид и модули');
    });

    test('память попытки: ключ и счёт сохраняются по аккаунту и модулю, clear стирает', () async {
      final a = ModulePayStore(db, 'o@x.kg');
      expect(await a.load('estimate'), isNull);
      await a.save('estimate', const ModulePayAttempt('k1'));
      expect((await a.load('estimate'))!.key, 'k1');
      expect((await a.load('estimate'))!.invoiceId, isNull);
      await a.save('estimate', const ModulePayAttempt('k1', 'inv9'));
      expect((await a.load('estimate'))!.invoiceId, 'inv9');
      expect(await ModulePayStore(db, 'x@y.kg').load('estimate'), isNull, reason: 'чужой аккаунт');
      expect(await a.load('rental'), isNull, reason: 'другой модуль');
      await a.clear('estimate');
      expect(await a.load('estimate'), isNull);
    });

    test('402 payment_required даёт paymentRequired с pay; без pay — pay пуст; обычная ошибка остаётся failed', () async {
      for (final body in [
        {'code': 'payment_required', 'pay': {'amount': '83.00'}},
        {'code': 'payment_required'},
        {'error': 'payment_required'},
      ]) {
        final a = _Api((m, p, b, h) async => throw ApiException('Нужна оплата', status: 402, payload: body));
        final r = await MarketplaceRepository(a, db, 'o').change('estimate', enable: true, company: null);
        expect(r.status, MpChange.paymentRequired);
        expect(r.detail, 'Нужна оплата');
        expect(r.pay, body['pay']);
      }
      final f = _Api((m, p, b, h) async => throw ApiException('Ошибка', status: 400, payload: {'code': 'x'}));
      expect((await MarketplaceRepository(f, db, 'o').change('estimate', enable: true, company: null)).status, MpChange.failed);
      final off = _Api((m, p, b, h) async => throw ApiException('Нужна оплата', status: 402, payload: {'code': 'payment_required'}));
      expect((await MarketplaceRepository(off, db, 'o').change('estimate', enable: false, company: null)).status, isNot(MpChange.paymentRequired), reason: 'отключение платёж не просит');
    });

    test('canPayModules: нужны признак billing_elqr, владелец/админ и billing/config available; любой сбой — false', () async {
      final repo = BillingRepository(api);
      expect(await canPayModules(_owner, repo), isTrue);
      expect(await canPayModules(_cashier, repo), isFalse, reason: 'кассир');
      expect(await canPayModules(null, repo), isFalse);
      srv.billingAvailable = false;
      expect(await canPayModules(_owner, repo), isFalse, reason: 'банк не подключён');
      srv.billingAvailable = true;
      ServerCapabilities.debugSet(const <String>[]);
      expect(await canPayModules(_owner, repo), isFalse, reason: 'старый сервер без признака');
      ServerCapabilities.debugSet(const ['billing_elqr']);
      expect(await canPayModules(_owner, BillingRepository(_Api((m, p, b, h) async => throw ApiException('Нет связи')))), isFalse);
    });
  });

  // ------------------------------------------------------------------ экран оплаты
  group('экран оплаты модуля', () {
    testWidgets('расчёт с условиями ДО оплаты → QR → опрос → «Оплачено, модуль подключён», FuncModules обновлён без перезапуска', (t) async {
      phone(t, size: const Size(400, 1000));
      await t.pumpWidget(screen());
      await _pumpFor(t);
      expect(api.posts, isEmpty, reason: 'до нажатия счёт не создаётся');
      expect(find.byKey(const Key('modPayName')), findsOneWidget);
      expect(find.textContaining('Модуль «Смета», 16 дн.'), findsOneWidget);
      expect(find.text('Комиссия банка'), findsOneWidget);
      expect(find.textContaining('83'), findsWidgets);
      expect(find.byKey(const Key('modPayUntil')), findsOneWidget);
      expect(find.textContaining('29.12.2026'), findsWidgets);
      expect(find.byKey(const Key('modPayNotice')), findsOneWidget);
      expect(find.textContaining('Деньги за модуль не возвращаются'), findsOneWidget, reason: 'условия сервера показаны до оплаты');
      expect(srv.moduleOn, isFalse);
      await t.tap(find.byKey(const Key('modPayGo')));
      await _pumpFor(t, n: 3);
      expect(api.posts.length, 1);
      expect(api.posts.first['body'], {'kind': 'modules', 'modules': ['estimate']});
      expect(api.posts.first['key'], isNotEmpty);
      expect(find.byKey(const Key('modPayQr')), findsOneWidget);
      expect(find.byKey(const Key('modPayOpenBank')), findsOneWidget, reason: 'то же, что у подписки: ссылка банка');
      expect(find.byKey(const Key('modPayCopyLink')), findsOneWidget);
      expect(find.byKey(const Key('modPayCanClose')), findsOneWidget);
      expect((await stored(t))!.invoiceId, 'inv1');
      srv
        ..status = 'paid'
        ..moduleOn = true;
      await _pumpFor(t, n: 5);
      expect(find.byKey(const Key('modPayPaidTitle')), findsOneWidget);
      expect(find.text('Оплачено, модуль подключён'), findsOneWidget);
      expect(find.byKey(const Key('modPayPaidUntil')), findsOneWidget);
      expect(await stored(t), isNull, reason: 'оплачено — попытка закрыта');
      expect(FuncModules.snapshot?.item('coupons')?.enabled, isTrue, reason: 'модули-функции перечитаны без перезапуска');
      expect(api.calls, contains('GET api/users/func-modules/'));
      await close(t);
    });

    testWidgets('повторное нажатие, обрыв связи и повтор — один ключ и один счёт', (t) async {
      phone(t, size: const Size(400, 1000));
      srv.holdCreate = Completer<void>();
      await t.pumpWidget(screen());
      await _pumpFor(t);
      await t.tap(find.byKey(const Key('modPayGo')));
      await t.pump();
      await t.tap(find.byKey(const Key('modPayGo')), warnIfMissed: false); // второе нажатие, пока первое в пути
      await t.pump();
      srv.dropResponse = true; // счёт на сервере создан, ответ потерян
      srv.holdCreate!.complete();
      await _pumpFor(t, n: 4);
      expect(api.posts.length, 1, reason: 'второе нажатие не создало второй запрос');
      expect(find.byKey(const Key('modPayError')), findsOneWidget);
      expect(find.text(ModulePayText.noConnection(t.element(find.byKey(const Key('modPayError'))))), findsOneWidget);
      final key = api.posts.first['key'];
      expect((await stored(t))!.key, key, reason: 'ключ записан в память до запроса');
      srv.holdCreate = null;
      await t.tap(find.byKey(const Key('modPayRetry')));
      await _pumpFor(t, n: 4);
      expect(api.posts.length, 2);
      expect(api.posts.last['key'], key, reason: 'повтор после обрыва идёт тем же ключом');
      expect(srv.created, 1, reason: 'счёт не задвоился');
      expect(find.byKey(const Key('modPayQr')), findsOneWidget);
      await close(t);
    });

    testWidgets('закрытие экрана не теряет оплату: при следующем открытии живой счёт показан снова тем же ключом, без нового счёта', (t) async {
      phone(t, size: const Size(400, 1000));
      await t.pumpWidget(screen());
      await _pumpFor(t);
      await t.tap(find.byKey(const Key('modPayGo')));
      await _pumpFor(t, n: 3);
      final key = api.posts.first['key'];
      await close(t);
      expect(srv.created, 1);
      expect((await stored(t))!.invoiceId, 'inv1', reason: 'закрытие не отменило и не забыло счёт');
      expect(api.calls.where((c) => c.contains('/cancel/')), isEmpty);
      // GET счёта без QR — экран просит тот же счёт повтором с тем же ключом
      await t.pumpWidget(screen());
      await _pumpFor(t, n: 4);
      expect(find.byKey(const Key('modPayQr')), findsOneWidget);
      expect(find.byKey(const Key('modPayGo')), findsNothing, reason: 'расчёт заново не просят — счёт жив');
      expect(srv.created, 1);
      expect(api.posts.last['key'], key);
      await close(t);
    });

    testWidgets('оплатили в банке, пока экран был закрыт: при открытии сразу «Оплачено», память очищена', (t) async {
      phone(t, size: const Size(400, 1000));
      await t.pumpWidget(screen());
      await _pumpFor(t);
      await t.tap(find.byKey(const Key('modPayGo')));
      await _pumpFor(t, n: 3);
      await close(t);
      srv
        ..status = 'paid'
        ..moduleOn = true;
      await t.pumpWidget(screen());
      await _pumpFor(t, n: 4);
      expect(find.byKey(const Key('modPayPaidTitle')), findsOneWidget);
      expect(api.posts.length, 1, reason: 'второй счёт не создавался');
      expect(await stored(t), isNull);
      await close(t);
    });

    testWidgets('возврат в приложение (resumed) проверяет статус сразу, не дожидаясь таймера', (t) async {
      phone(t, size: const Size(400, 1000));
      await t.pumpWidget(app(ModulePaymentScreen(moduleId: 'estimate', moduleName: 'Смета', pollEvery: const Duration(minutes: 5))));
      await _pumpFor(t);
      await t.tap(find.byKey(const Key('modPayGo')));
      await _pumpFor(t, n: 3);
      expect(find.byKey(const Key('modPayPaidTitle')), findsNothing);
      srv.status = 'paid';
      t.binding.handleAppLifecycleStateChanged(AppLifecycleState.resumed);
      await _pumpFor(t, n: 3);
      expect(find.byKey(const Key('modPayPaidTitle')), findsOneWidget);
      await close(t);
    });

    testWidgets('счёт истёк: новый QR — новый ключ и новый счёт; старый перед этим проверяется (вдруг оплачен)', (t) async {
      phone(t, size: const Size(400, 1000));
      await t.pumpWidget(screen());
      await _pumpFor(t);
      await t.tap(find.byKey(const Key('modPayGo')));
      await _pumpFor(t, n: 3);
      final k1 = api.posts.first['key'];
      srv.status = 'expired';
      await _pumpFor(t, n: 4);
      expect(find.byKey(const Key('modPayNewQr')), findsOneWidget);
      expect(await stored(t), isNull, reason: 'истёкший счёт забыт — следующая попытка новым ключом');
      srv.status = 'pending';
      final before = api.calls.length;
      await t.tap(find.byKey(const Key('modPayNewQr')));
      await _pumpFor(t, n: 4);
      expect(api.calls.skip(before).any((c) => c == 'GET api/users/billing/invoices/inv1/'), isTrue, reason: 'старый счёт проверен перед новым');
      expect(api.posts.length, 2);
      expect(api.posts.last['key'], isNot(k1));
      expect(srv.created, 2);
      expect(find.byKey(const Key('modPayQr')), findsOneWidget);
      await close(t);
    });

    testWidgets('«Новый QR»: если старый счёт на самом деле оплачен — новый не создаётся', (t) async {
      phone(t, size: const Size(400, 1000));
      srv.expires = DateTime.now().subtract(const Duration(minutes: 1)); // по часам телефона срок вышел, сервер ещё не знает
      await t.pumpWidget(screen());
      await _pumpFor(t);
      await t.tap(find.byKey(const Key('modPayGo')));
      await _pumpFor(t, n: 3);
      srv.status = 'pending';
      await t.pump(const Duration(seconds: 12));
      await _pumpFor(t, n: 2);
      expect(find.byKey(const Key('modPayNewQr')), findsOneWidget, reason: 'сервер молчит >10 с после срока — экран считает счёт истёкшим');
      srv
        ..status = 'paid'
        ..moduleOn = true;
      await t.tap(find.byKey(const Key('modPayNewQr')));
      await _pumpFor(t, n: 4);
      expect(find.byKey(const Key('modPayPaidTitle')), findsOneWidget);
      expect(srv.created, 1, reason: 'второго счёта нет — двойной оплаты не будет');
      await close(t);
    });

    testWidgets('в памяти счёт подписки или чужого модуля: не показывается и не трогается, экран идёт на новый расчёт', (t) async {
      phone(t, size: const Size(400, 1000));
      srv.ids['subinv'] = srv.inv('subinv');
      srv.overrides['subinv'] = {'kind': 'subscription', 'modules': <String>[]};
      await remember(t, const ModulePayAttempt('kold', 'subinv'));
      await t.pumpWidget(screen());
      await _pumpFor(t, n: 4);
      expect(find.byKey(const Key('modPayGo')), findsOneWidget);
      expect(find.byKey(const Key('modPayQr')), findsNothing);
      expect(await stored(t), isNull);
      expect(api.calls.where((c) => c.contains('/cancel/')), isEmpty);
      await close(t);
    });

    testWidgets('сохранённый счёт истёк или исчез на сервере: показано «прошлый счёт истёк», расчёт заново', (t) async {
      phone(t, size: const Size(400, 1000));
      srv.ids['old'] = srv.inv('old');
      srv.status = 'expired';
      await remember(t, const ModulePayAttempt('k', 'old'));
      await t.pumpWidget(screen());
      await _pumpFor(t, n: 4);
      expect(find.byKey(const Key('modPayNote')), findsOneWidget);
      expect(find.byKey(const Key('modPayGo')), findsOneWidget);
      await close(t);
      await remember(t, const ModulePayAttempt('k2', 'ghost'));
      await t.pumpWidget(screen());
      await _pumpFor(t, n: 4);
      expect(find.byKey(const Key('modPayGo')), findsOneWidget, reason: '404 — счёта нет, начинаем заново');
      expect(await stored(t), isNull);
      await close(t);
    });

    testWidgets('нет связи при расчёте: понятный текст и «Повторить»', (t) async {
      phone(t, size: const Size(400, 1000));
      srv.previewDown = true;
      await t.pumpWidget(screen());
      await _pumpFor(t);
      expect(find.byKey(const Key('modPayError')), findsOneWidget);
      expect(find.byKey(const Key('modPayGo')), findsNothing);
      srv.previewDown = false;
      await t.tap(find.byKey(const Key('modPayRetry')));
      await _pumpFor(t, n: 3);
      expect(find.byKey(const Key('modPayGo')), findsOneWidget);
      await close(t);
    });

    for (final code in ['module_no_payment', 'module_already_active', 'subscription_inactive', 'module_unknown']) {
      testWidgets('409 $code при расчёте — своё сообщение и своя кнопка', (t) async {
        phone(t, size: const Size(400, 1000));
        srv.previewError = code;
        await t.pumpWidget(screen());
        await _pumpFor(t);
        expect(find.byKey(const Key('modPayError')), findsOneWidget);
        expect(find.byKey(const Key('modPayGo')), findsNothing, reason: 'платить нельзя');
        final ctx = t.element(find.byKey(const Key('modPayError')));
        switch (code) {
          case 'module_no_payment':
            expect(find.text(ModulePayText.noPayment(ctx)), findsOneWidget);
            expect(find.byKey(const Key('modPayEnable')), findsOneWidget);
          case 'module_already_active':
            expect(find.text(ModulePayText.alreadyActive(ctx)), findsOneWidget);
            expect(find.byKey(const Key('modPayAlreadyDone')), findsOneWidget);
            await _pumpFor(t, n: 2);
            expect(api.calls, contains('GET api/users/func-modules/'), reason: 'список обновлён');
          case 'subscription_inactive':
            expect(find.text(ModulePayText.subscriptionInactive(ctx)), findsOneWidget);
            expect(find.byKey(const Key('modPaySubscription')), findsOneWidget);
            expect(find.byKey(const Key('modPayRetry')), findsOneWidget);
          default:
            expect(find.byKey(const Key('modPayRetry')), findsNothing);
            expect(find.byKey(const Key('modPayCloseBtn')), findsOneWidget);
        }
        await close(t);
      });
    }

    testWidgets('409 при создании счёта забывает ключ: следующая попытка пойдёт новым', (t) async {
      phone(t, size: const Size(400, 1000));
      await t.pumpWidget(screen());
      await _pumpFor(t);
      srv.createError = 'subscription_inactive';
      await t.tap(find.byKey(const Key('modPayGo')));
      await _pumpFor(t, n: 3);
      expect(find.byKey(const Key('modPaySubscription')), findsOneWidget);
      expect(await stored(t), isNull);
      await close(t);
    });

    testWidgets('2 экрана: «Оплатить подписку» открывает экран подписки, а не счёт модуля', (t) async {
      phone(t, size: const Size(400, 1000));
      srv.previewError = 'subscription_inactive';
      await t.pumpWidget(screen());
      await _pumpFor(t);
      await t.tap(find.byKey(const Key('modPaySubscription')));
      await _pumpFor(t, n: 3);
      expect(find.byType(SubscriptionScreen), findsOneWidget);
      expect(api.posts, isEmpty);
      await close(t);
    });

    testWidgets('условия из 402 (pay.text) показываются, если расчёт своих не прислал', (t) async {
      phone(t, size: const Size(400, 1000));
      final a = _Api((m, p, b, h) async {
        final r = await srv.handle(m, p, b, h);
        if (b is Map && b['preview'] == true) return {...(r as Map), 'notice': null};
        return r;
      });
      await t.pumpWidget(app(ModulePaymentScreen(moduleId: 'estimate', moduleName: 'Смета', pay: srv.payBody, pollEvery: const Duration(milliseconds: 200)), client: a));
      await _pumpFor(t);
      expect(find.text('Оплата за 16 дней'), findsOneWidget);
      await close(t);
    });

    testWidgets('нет условий ни в расчёте, ни в pay — показан запасной текст про невозврат', (t) async {
      phone(t, size: const Size(400, 1000));
      final a = _Api((m, p, b, h) async {
        final r = await srv.handle(m, p, b, h);
        if (b is Map && b['preview'] == true) return {...(r as Map), 'notice': null};
        return r;
      });
      await t.pumpWidget(app(ModulePaymentScreen(moduleId: 'estimate', moduleName: 'Смета', pollEvery: const Duration(milliseconds: 200)), client: a));
      await _pumpFor(t);
      expect(find.text(ModulePayText.noticeFallback(t.element(find.byKey(const Key('modPayNotice'))))), findsOneWidget);
      await close(t);
    });
  });

  // ------------------------------------------------------------------ вход из страницы модуля
  group('страница модуля: «Включить» → 402', () {
    Future<void> openModule(WidgetTester t, {Session s = _owner}) async {
      phone(t, size: const Size(400, 1400));
      await t.pumpWidget(app(const MpModuleScreen(id: 'estimate'), s: s));
      await _pumpFor(t, n: 4);
    }

    Future<void> tapEnable(WidgetTester t) async {
      await t.tap(find.widgetWithText(FilledButton, Ms.enable(t.element(find.byType(MpModuleScreen)))));
      await _pumpFor(t, n: 2);
      await t.tap(find.descendant(of: find.byType(AlertDialog), matching: find.byType(FilledButton)));
      await _pumpFor(t, n: 5);
    }

    testWidgets('владелец, признак есть, банк подключён: открывается экран оплаты, после оплаты — «включено»', (t) async {
      await openModule(t);
      await tapEnable(t);
      expect(srv.putBodies.length, 1);
      expect(find.byType(ModulePaymentScreen), findsOneWidget);
      expect(find.byKey(const Key('modPayGo')), findsOneWidget);
      await t.tap(find.byKey(const Key('modPayGo')));
      await _pumpFor(t, n: 3);
      srv
        ..status = 'paid'
        ..moduleOn = true;
      t.binding.handleAppLifecycleStateChanged(AppLifecycleState.resumed); // опрос по таймеру раз в 3 с — проверяем возвратом в приложение
      await _pumpFor(t, n: 4);
      await t.tap(find.byKey(const Key('modPayDone')));
      await _pumpFor(t, n: 10);
      expect(find.byType(ModulePaymentScreen), findsNothing);
      expect(find.text(Ms.doneOn(t.element(find.byType(MpModuleScreen)), 'Смета')), findsOneWidget);
      await t.pumpWidget(const SizedBox());
      await t.pump(const Duration(seconds: 1));
    });

    testWidgets('нет признака billing_elqr (старый сервер): прежнее поведение — текст сервера, экран оплаты не открывается', (t) async {
      ServerCapabilities.debugSet(const <String>[]);
      await openModule(t);
      await tapEnable(t);
      expect(find.byType(ModulePaymentScreen), findsNothing);
      expect(find.text('Нужна оплата'), findsOneWidget);
      expect(api.calls.where((c) => c.contains('billing')), isEmpty, reason: 'банк не спрашивали');
      await t.pumpWidget(const SizedBox());
      await t.pump(const Duration(seconds: 1));
    });

    testWidgets('billing/config available=false: прежнее поведение', (t) async {
      srv.billingAvailable = false;
      await openModule(t);
      await tapEnable(t);
      expect(find.byType(ModulePaymentScreen), findsNothing);
      expect(find.text('Нужна оплата'), findsOneWidget);
      await t.pumpWidget(const SizedBox());
      await t.pump(const Duration(seconds: 1));
    });

    testWidgets('кассир (не владелец и не администратор): оплата не предлагается', (t) async {
      await openModule(t, s: _cashier);
      await tapEnable(t);
      expect(find.byType(ModulePaymentScreen), findsNothing);
      expect(api.calls.where((c) => c.contains('billing')), isEmpty);
      await t.pumpWidget(const SizedBox());
      await t.pump(const Duration(seconds: 1));
    });

    testWidgets('409 module_no_payment → «Подключить» подключает обычным запросом', (t) async {
      srv.previewError = 'module_no_payment';
      await openModule(t);
      await tapEnable(t);
      srv.payRequired = false;
      await t.tap(find.byKey(const Key('modPayEnable')));
      await _pumpFor(t, n: 5);
      expect(srv.putBodies.length, 2, reason: 'второй обычный PUT');
      expect(find.byType(ModulePaymentScreen), findsNothing);
      expect(srv.moduleOn, isTrue);
      await t.pumpWidget(const SizedBox());
      await t.pump(const Duration(seconds: 1));
    });

    testWidgets('отключение оплаченного модуля: предупреждение про невозврат и срок (с признаком); без признака — прежний текст', (t) async {
      srv
        ..moduleOn = true
        ..payRequired = false;
      Future<void> askDisable() async {
        await t.tap(find.widgetWithText(OutlinedButton, Ms.disable(t.element(find.byType(MpModuleScreen)))));
        await _pumpFor(t, n: 2);
      }

      await openModule(t);
      await askDisable();
      final ctx = t.element(find.byType(AlertDialog));
      expect(find.textContaining(ModulePayText.disablePaid(ctx)), findsOneWidget);
      await t.tap(find.text(_lx('ru').cancel));
      await _pumpFor(t, n: 2);
      ServerCapabilities.debugSet(const <String>[]);
      await askDisable();
      expect(find.textContaining(ModulePayText.disablePaid(t.element(find.byType(AlertDialog)))), findsNothing);
      await t.pumpWidget(const SizedBox());
      await t.pump(const Duration(seconds: 1));
    });
  });

  // ------------------------------------------------------------------ раскладка и языки
  group('раскладка и 5 языков', () {
    for (final size in const [Size(360, 780), Size(1336, 751)]) {
      for (final lang in ['ru', 'ky', 'uz', 'en', 'tr']) {
        testWidgets('${size.width.toInt()}x${size.height.toInt()} $lang: расчёт и QR без переполнения и обрезки', (t) async {
          phone(t, size: size, scale: 1.3);
          await t.pumpWidget(screen(lang: lang));
          await _pumpFor(t);
          expect(t.takeException(), isNull);
          expect(find.byKey(const Key('modPayGo')), findsOneWidget);
          await t.ensureVisible(find.byKey(const Key('modPayGo')));
          await t.tap(find.byKey(const Key('modPayGo')));
          await _pumpFor(t, n: 3);
          expect(t.takeException(), isNull);
          expect(find.byKey(const Key('modPayQr')), findsOneWidget);
          srv.status = 'paid';
          await _pumpFor(t, n: 4);
          expect(t.takeException(), isNull);
          expect(find.byKey(const Key('modPayPaidTitle')), findsOneWidget);
          await close(t);
        });
      }
    }

    testWidgets('все надписи оплаты модуля есть на 5 языках и различаются по языкам', (t) async {
      final seen = <String, Set<String>>{};
      for (final lang in ['ru', 'ky', 'uz', 'en', 'tr']) {
        late BuildContext ctx;
        await t.pumpWidget(
          MaterialApp(
            locale: Locale(lang),
            supportedLocales: AppLocalizations.supportedLocales,
            localizationsDelegates: const [AppLocalizations.delegate, GlobalMaterialLocalizations.delegate, GlobalWidgetsLocalizations.delegate, GlobalCupertinoLocalizations.delegate],
            home: Builder(
              builder: (c) {
                ctx = c;
                return const SizedBox();
              },
            ),
          ),
        );
        final texts = <String>[
          ModulePayText.title(ctx),
          ModulePayText.bankFee(ctx),
          ModulePayText.validity(ctx, 16, '29.12.2026'),
          ModulePayText.noticeFallback(ctx),
          ModulePayText.payBtn(ctx, '83 сом'),
          ModulePayText.canClose(ctx),
          ModulePayText.paid(ctx),
          ModulePayText.paidUntil(ctx, '29.12.2026'),
          ModulePayText.prevExpired(ctx),
          ModulePayText.noPayment(ctx),
          ModulePayText.alreadyActive(ctx),
          ModulePayText.subscriptionInactive(ctx),
          ModulePayText.paySubscription(ctx),
          ModulePayText.noRights(ctx),
          ModulePayText.noConnection(ctx),
          ModulePayText.failed(ctx),
          ModulePayText.disablePaid(ctx),
        ];
        for (var i = 0; i < texts.length; i++) {
          expect(texts[i].trim(), isNotEmpty, reason: '$lang #$i');
          (seen['$i'] ??= {}).add(texts[i]);
        }
      }
      for (final e in seen.entries) {
        expect(e.value.length, greaterThanOrEqualTo(4), reason: 'надпись ${e.key} не переведена на все языки');
      }
    });

    test('новые пункты заметок выпуска есть на 5 языках', () {
      final s = File('release-notes-mobile-1.18.30.md').readAsStringSync();
      expect(RegExp('ELQR').allMatches(s).length, greaterThanOrEqualTo(5));
      for (final h in ['### Русский', '### Кыргызча', '### English', '### Türkçe', "### O'zbekcha"]) {
        expect(s, contains(h));
      }
    });
  });
}
