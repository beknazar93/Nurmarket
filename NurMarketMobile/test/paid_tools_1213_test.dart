// 2026-12-13 (тарифы в мобилке как в кассе): платные инструменты — матрица «инструмент × тариф × модуль», льгота 30 дней действующим клиентам
// (29/30/31 день, часы назад, выход-вход, другой аккаунт, новая установка), предупреждения владельцу, прямые переходы через роутер,
// окно «подключается отдельно» (владелец / кассир), раскладка 360×780 и 1336×751 на 5 языках, ревизия с черновиком.
import 'package:drift/native.dart';
import 'package:flutter/material.dart';
import 'package:flutter/services.dart' show FontLoader, rootBundle;
import 'package:flutter_localizations/flutter_localizations.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:go_router/go_router.dart';
import 'package:nurmarket/app.dart' show buildRouter;
import 'package:nurmarket/core/api/server_capabilities.dart';
import 'package:nurmarket/core/api/session_store.dart';
import 'package:nurmarket/core/db/database.dart';
import 'package:nurmarket/core/mode/plan_info.dart';
import 'package:nurmarket/core/modules/func_modules.dart';
import 'package:nurmarket/core/modules/tariff_grace.dart';
import 'package:nurmarket/core/providers.dart';
import 'package:nurmarket/core/sync/account_switch.dart';
import 'package:nurmarket/core/theme/theme.dart';
import 'package:nurmarket/features/marketplace/paid_tool_ui.dart';
import 'package:nurmarket/features/stock/stock_screens.dart' show AuditScreen;
import 'package:nurmarket/l10n/app_localizations.dart';

Session _session({bool owner = true}) => Session(
  email: 'o@x.kg',
  access: 'a',
  refresh: 'r',
  userId: 'u',
  userName: 'Айгерим',
  role: owner ? 'owner' : 'cashier',
  isOwner: owner,
  companyName: 'Магазин',
  cashboxId: '1',
  cashboxName: 'Касса',
);

class _Owner extends SessionController {
  @override
  Session? build() => _session();
}

class _Cashier extends SessionController {
  @override
  Session? build() => _session(owner: false);
}

PlanInfo _plan(String code) => code.isEmpty ? PlanInfo.none : PlanInfo(code: code, present: true);

/// Модули сервера: [off] — предлагаются, но не подключены; [on] — подключены (куплены).
FuncModulesSnapshot _snap({Iterable<String> off = const [], Iterable<String> on = const [], double? monthly = 120}) => FuncModulesSnapshot.parse({
  'plan': 'start',
  'items': [
    for (final id in off) {'id': id, 'enabled': false, 'monthly': monthly},
    for (final id in on) {'id': id, 'enabled': true, 'source': 'purchased', 'monthly': monthly},
  ],
})!;

Future<void> _fonts() async {
  final m = FontLoader('Montserrat');
  for (final w in ['Regular', 'Medium', 'SemiBold', 'Bold', 'ExtraBold']) {
    m.addFont(rootBundle.load('assets/fonts/Montserrat-$w.ttf'));
  }
  await m.load();
}

const _langs = ['ru', 'ky', 'uz', 'en', 'tr'];
const _sizes = [Size(360, 780), Size(1336, 751)];

void main() {
  late AppDatabase db;

  setUpAll(() async {
    TestWidgetsFlutterBinding.ensureInitialized();
    await _fonts();
  });
  setUp(() {
    db = AppDatabase(NativeDatabase.memory());
    TariffGrace.debugReset();
    TariffGrace.nowOverride = null;
    FuncModules.debugSet(null);
    ServerCapabilities.debugSet(null);
  });
  tearDown(() async {
    TariffGrace.debugReset();
    TariffGrace.nowOverride = null;
    FuncModules.debugSet(null);
    ServerCapabilities.debugSet(null);
    await db.close();
  });

  // ------------------------------------------------------------------ матрица правил

  group('матрица: инструмент × тариф × модуль', () {
    const plans = {'start': true, 'mini': true, 'custom': true, 'standard': false, '': false, 'новый-тариф': false};
    for (final tool in PaidTool.values) {
      for (final e in plans.entries) {
        final id = PaidTools.moduleOf(tool);
        test('${tool.name} · тариф «${e.key.isEmpty ? 'нет плана' : e.key}»', () {
          final plan = _plan(e.key);
          // сервер модуль НЕ прислал (нет ответа / старый сервер) — открыто на любом тарифе
          expect(PaidTools.isLocked(tool, plan: plan, modules: null), isFalse, reason: 'нет данных — не закрываем');
          // список есть, а записи этого модуля в нём нет — тоже открыто
          expect(PaidTools.isLocked(tool, plan: plan, modules: _snap(off: ['ai_nur'])), isFalse, reason: 'модуль не прислан — не закрываем'); // 2026-12-19: был online_store — теперь его закрывает «Заказы с сайта»; ai_nur платных инструментов не открывает
          // модуль предлагается, но не подключён — закрыто только на платных тарифах (отложенные чеки — только на «Старте», как на кассе)
          final closes = e.value && !(tool == PaidTool.parkedReceipts && e.key != 'start');
          expect(PaidTools.isLocked(tool, plan: plan, modules: _snap(off: [id])), closes, reason: 'есть модуль, не подключён');
          // подключён — открыто везде
          expect(PaidTools.isLocked(tool, plan: plan, modules: _snap(on: [id])), isFalse, reason: 'модуль подключён');
        });
      }
    }

    test('соответствие модулям — как PaidTools.ModuleOf кассы', () {
      expect(PaidTools.moduleOf(PaidTool.whRevision), 'stock_pro');
      expect(PaidTools.moduleOf(PaidTool.whBulkImport), 'stock_pro');
      expect(PaidTools.moduleOf(PaidTool.whAnalytics), 'stock_pro');
      expect(PaidTools.moduleOf(PaidTool.whExpiry), 'stock_pro');
      expect(PaidTools.moduleOf(PaidTool.priceCheck), 'kassa_plus');
      expect(PaidTools.moduleOf(PaidTool.parkedReceipts), 'debts_pro');
      expect(PaidTools.moduleOf(PaidTool.menuRestock), 'purchasing');
      expect(PaidTools.moduleOf(PaidTool.menuAbc), 'analytics_pro');
      expect(PaidTools.moduleOf(PaidTool.menuSalary), 'staff_pay');
      expect(PaidTools.moduleOf(PaidTool.employees), 'staff_access');
    });

    test('«Аналитика склада» открывается и модулем «Аналитика Pro»', () {
      final s = _snap(off: ['stock_pro'], on: ['analytics_pro']);
      expect(PaidTools.isLocked(PaidTool.whAnalytics, plan: _plan('start'), modules: s), isFalse);
      expect(PaidTools.isLocked(PaidTool.whRevision, plan: _plan('start'), modules: s), isTrue);
    });

    test('«Старт»: «по старым условиям» и «бесплатно с сервера» не считаются подключением, на «Стандарте» — считаются', () {
      for (final extra in [
        {'source': 'legacy'},
        {'source': 'default'},
        {'source': 'default', 'free_on_plan': true},
      ]) {
        final s = FuncModulesSnapshot.parse({
          'items': [
            {'id': 'stock_pro', 'enabled': true, ...extra},
          ],
        })!;
        expect(PaidTools.isLocked(PaidTool.whRevision, plan: _plan('start'), modules: s), isTrue, reason: '$extra на «Старте»');
        expect(PaidTools.isLocked(PaidTool.whRevision, plan: _plan('standard'), modules: s), isFalse, reason: '$extra на «Стандарте»');
      }
    });

    test('срок модуля вышел или приложение старше min_app_version — не подключён', () {
      final old = FuncModulesSnapshot.parse({
        'items': [
          {'id': 'stock_pro', 'enabled': true, 'source': 'purchased', 'until': '2020-01-01'},
        ],
      })!;
      expect(PaidTools.isLocked(PaidTool.whRevision, plan: _plan('start'), modules: old), isTrue);
      final newer = FuncModulesSnapshot.parse({
        'items': [
          {'id': 'stock_pro', 'enabled': true, 'source': 'purchased', 'min_app_version': '99.0.0'},
        ],
      })!;
      expect(PaidTools.isLocked(PaidTool.whRevision, plan: _plan('start'), modules: newer), isTrue);
    });

    test('бесплатное на кассе остаётся бесплатным: таблица адресов', () {
      for (final free in ['/sale', '/pay', '/paid', '/checks', '/close-shift', '/cash', '/debts', '/held', '/stock', '/stock?filter=low', '/stock?filter=weight', '/stock/receive', '/admin/receive', '/admin/invoice', '/admin/product', '/admin/new-product', '/admin/summary', '/admin/purchases', '/admin/purchases/journal', '/scan', '/scan?mode=look', '/admin/shifts', '/scales', '/phone-scanner']) {
        expect(PaidTools.toolForRoute(free), isNull, reason: free);
      }
      expect(PaidTools.toolForRoute('/stock/audit'), PaidTool.whRevision);
      expect(PaidTools.toolForRoute('/stock/import'), PaidTool.whBulkImport);
      expect(PaidTools.toolForRoute('/admin/stock-analytics'), PaidTool.whAnalytics);
      expect(PaidTools.toolForRoute('/stock?filter=expiry'), PaidTool.whExpiry);
      expect(PaidTools.toolForRoute('/scan?mode=price'), PaidTool.priceCheck);
      expect(PaidTools.toolForRoute('/admin/abc'), PaidTool.menuAbc);
      expect(PaidTools.toolForRoute('/admin/salary?period=2026-12'), PaidTool.menuSalary);
      expect(PaidTools.toolForRoute('/admin/purchase'), PaidTool.menuRestock);
    });

    test('весы, телефон-сканер и этикетки — свои правила, список инструментов их не трогает', () {
      for (final t in PaidTool.values) {
        expect(PaidTools.moduleOf(t) == 'labels_scales', isFalse);
      }
      expect(PaidTools.toolForRoute('/scales'), isNull);
      expect(PaidTools.toolForRoute('/phone-scanner'), isNull);
    });
  });

  // ------------------------------------------------------------------ льгота 30 дней

  group('льгота 30 дней', () {
    final start = _plan('start');
    final off = _snap(off: ['stock_pro', 'kassa_plus', 'debts_pro', 'purchasing', 'analytics_pro', 'staff_pay', 'staff_access', 'online_store']); // 2026-12-19: online_store — «Заказы с сайта»

    bool open(PaidTool t) => PaidTools.isOpen(t, plan: start, modules: off);

    Future<void> launch({required List<String> before, required String login, DateTime? at}) async {
      var now = at ?? DateTime(2026, 12, 13, 10);
      TariffGrace.nowOverride = () => now;
      await TariffGrace.bootstrap(db, signedInOwners: before);
      TariffGrace.owner = login;
    }

    test('действующий клиент: всё открыто 30 дней, последний день включительно (29, 30 — открыто, 31 — закрыто)', () async {
      var now = DateTime(2026, 12, 13, 10);
      TariffGrace.nowOverride = () => now;
      await TariffGrace.bootstrap(db, signedInOwners: ['O@X.kg']);
      TariffGrace.owner = 'o@x.kg';
      for (final t in PaidTool.values) {
        expect(open(t), isTrue, reason: 'день 0: ${t.name}');
      }
      expect(TariffGrace.daysLeft, 30);
      now = DateTime(2027, 1, 11, 23, 59); // 29-й день
      expect(open(PaidTool.whRevision), isTrue);
      expect(TariffGrace.daysLeft, 1);
      now = DateTime(2027, 1, 12, 9); // 30-й день — последний
      expect(open(PaidTool.menuAbc), isTrue);
      expect(TariffGrace.daysLeft, 0);
      now = DateTime(2027, 1, 13, 0, 1); // 31-й день
      for (final t in PaidTool.values) {
        expect(open(t), isFalse, reason: 'день 31: ${t.name}');
      }
      expect(TariffGrace.active, isFalse);
      expect(TariffGrace.daysLeft, isNull);
    });

    test('после льготы без подключения закрыто, с подключённым модулем — открыто', () async {
      await launch(before: ['o@x.kg'], login: 'o@x.kg');
      TariffGrace.nowOverride = () => DateTime(2027, 2, 1);
      expect(open(PaidTool.whRevision), isFalse);
      expect(PaidTools.isOpen(PaidTool.whRevision, plan: start, modules: _snap(on: ['stock_pro'])), isTrue);
    });

    test('новая установка: срока нет', () async {
      await launch(before: const [], login: 'new@x.kg');
      expect(TariffGrace.active, isFalse);
      expect(TariffGrace.until, isNull);
      expect(open(PaidTool.whRevision), isFalse);
      // следующий запуск (вход уже есть) состояние не пересчитывает — срок так и не появляется
      await TariffGrace.bootstrap(db, signedInOwners: ['new@x.kg']);
      TariffGrace.owner = 'new@x.kg';
      expect(TariffGrace.active, isFalse);
    });

    test('часы назад срок не продлевают', () async {
      var now = DateTime(2026, 12, 13);
      TariffGrace.nowOverride = () => now;
      await TariffGrace.bootstrap(db, signedInOwners: ['o@x.kg']);
      TariffGrace.owner = 'o@x.kg';
      now = DateTime(2027, 1, 2); // прошло 20 дней
      expect(TariffGrace.daysLeft, 10);
      now = DateTime(2026, 12, 14); // часы назад
      expect(TariffGrace.daysLeft, 10, reason: 'дата не раньше последней виденной');
      now = DateTime(2027, 1, 14);
      expect(TariffGrace.active, isFalse);
      now = DateTime(2026, 12, 20); // и после конца срока перевод назад не возвращает льготу
      expect(TariffGrace.active, isFalse);
      expect(open(PaidTool.whRevision), isFalse);
    });

    test('часы назад сохраняются между запусками (последняя дата в настройках)', () async {
      var now = DateTime(2026, 12, 13);
      TariffGrace.nowOverride = () => now;
      await TariffGrace.bootstrap(db, signedInOwners: ['o@x.kg']);
      TariffGrace.owner = 'o@x.kg';
      now = DateTime(2027, 1, 20);
      expect(TariffGrace.active, isFalse); // _touch записал дату
      await Future<void>.delayed(const Duration(milliseconds: 50));
      TariffGrace.debugReset();
      now = DateTime(2026, 12, 15); // «перезапуск» с часами назад
      await TariffGrace.bootstrap(db);
      TariffGrace.owner = 'o@x.kg';
      expect(TariffGrace.active, isFalse);
    });

    test('выход и вход срок не продлевают; запуск после перезапуска не меняет дату начала', () async {
      var now = DateTime(2026, 12, 13);
      TariffGrace.nowOverride = () => now;
      await TariffGrace.bootstrap(db, signedInOwners: ['o@x.kg']);
      TariffGrace.owner = 'o@x.kg';
      now = DateTime(2027, 1, 1);
      final until = TariffGrace.until;
      // выход: настройки аккаунта стираются, запись льготы остаётся
      TariffGrace.owner = '';
      expect(TariffGrace.active, isFalse);
      await AccountSwitch.wipeAll(db, deleteSecret: (_) async {});
      expect(await db.getSetting(TariffGrace.settingKey), isNotNull, reason: 'запись переживает выход');
      // перезапуск приложения и тот же вход
      TariffGrace.debugReset();
      await TariffGrace.bootstrap(db, signedInOwners: ['o@x.kg']);
      TariffGrace.owner = 'O@x.kg';
      expect(TariffGrace.until, until, reason: 'срок тот же');
      expect(TariffGrace.daysLeft, 11);
    });

    test('другой аккаунт, вошедший после обновления, льготы не получает', () async {
      await launch(before: ['o@x.kg'], login: 'o@x.kg');
      expect(TariffGrace.active, isTrue);
      TariffGrace.owner = 'cashier@x.kg';
      expect(TariffGrace.active, isFalse);
      expect(open(PaidTool.whRevision), isFalse);
      TariffGrace.owner = 'o@x.kg';
      expect(TariffGrace.active, isTrue);
    });

    test('вход, который был до обновления (прошлый владелец данных), тоже действующий', () async {
      await launch(before: ['', 'old@x.kg'], login: 'old@x.kg');
      expect(TariffGrace.active, isTrue);
    });

    test('«Стандарт» и неизвестный тариф: ничего не закрыто и без льготы', () async {
      TariffGrace.debugReset();
      for (final p in ['standard', '', 'zzz']) {
        expect(PaidTools.isLocked(PaidTool.whRevision, plan: _plan(p), modules: off), isFalse, reason: p);
      }
    });

    test('предупреждения: после обновления → за 7 дней → за 1 день; каждое один раз, у каждого аккаунта своё', () async {
      var now = DateTime(2026, 12, 13);
      TariffGrace.nowOverride = () => now;
      await TariffGrace.bootstrap(db, signedInOwners: ['o@x.kg']);
      TariffGrace.owner = 'o@x.kg';
      expect(TariffGrace.noticeStageDue(), 'start');
      await TariffGrace.markNoticeShown('start');
      expect(TariffGrace.noticeStageDue(), isNull);
      now = DateTime(2027, 1, 5); // осталось 7
      expect(TariffGrace.daysLeft, 7);
      expect(TariffGrace.noticeStageDue(), 'd7');
      await TariffGrace.markNoticeShown('d7');
      expect(TariffGrace.noticeStageDue(), isNull);
      now = DateTime(2027, 1, 11); // осталось 1
      expect(TariffGrace.noticeStageDue(), 'd1');
      await TariffGrace.markNoticeShown('d1');
      expect(TariffGrace.noticeStageDue(), isNull);
      now = DateTime(2027, 1, 13);
      expect(TariffGrace.noticeStageDue(), isNull, reason: 'срок вышел — предупреждать не о чем');
      // записано в настройки
      expect(await db.getSetting(TariffGrace.settingKey), contains('d7'));
    });

    test('graceKept: что держится только льготой; вне льготы — пусто', () async {
      await launch(before: ['o@x.kg'], login: 'o@x.kg');
      expect(PaidTools.graceKept(plan: start, modules: off), containsAll([PaidTool.whRevision, PaidTool.menuAbc, PaidTool.parkedReceipts]));
      expect(PaidTools.graceKept(plan: start, modules: _snap(on: ['stock_pro'])), isNot(contains(PaidTool.whRevision)));
      expect(PaidTools.graceKept(plan: _plan('standard'), modules: off), isEmpty);
      TariffGrace.nowOverride = () => DateTime(2027, 3, 1);
      expect(PaidTools.graceKept(plan: start, modules: off), isEmpty);
    });
  });

  // ------------------------------------------------------------------ прямые переходы через роутер

  group('прямые переходы (роутер)', () {
    Future<String> resolve(WidgetTester t, ProviderContainer c, String loc) async {
      final router = buildRouter(c.read, signedIn: true);
      addTearDown(router.dispose);
      late BuildContext ctx;
      await t.pumpWidget(Builder(builder: (b) {
        ctx = b;
        return const SizedBox();
      }));
      final m = await router.routeInformationParser.parseRouteInformationWithDependencies(RouteInformation(uri: Uri.parse(loc)), ctx);
      await t.pump(const Duration(seconds: 5)); // отложенные таймеры провайдеров
      return m.uri.toString();
    }

    ProviderContainer container() {
      return ProviderContainer(overrides: [databaseProvider.overrideWithValue(db), sessionProvider.overrideWith(_Owner.new)]); // закрывается в самом тесте: таймер настроек не должен жить после теста
    }

    const locked = {
      '/admin/abc': 'menuAbc',
      '/admin/salary': 'menuSalary',
      '/admin/purchase': 'menuRestock',
      '/stock/import': 'whBulkImport',
      '/admin/stock-analytics': 'whAnalytics',
      '/stock?filter=expiry': 'whExpiry',
      '/scan?mode=price': 'priceCheck',
    };

    testWidgets('«Старт», модули не подключены: закрытые адреса ведут на экран «подключается отдельно»', (t) async {
      ServerCapabilities.debugSet(null, plan: _plan('start'));
      FuncModules.debugSet(_snap(off: ['stock_pro', 'kassa_plus', 'purchasing', 'analytics_pro', 'staff_pay']));
      final c = container();
      for (final e in locked.entries) {
        expect(await resolve(t, c, e.key), '/tool-locked?tool=${e.value}', reason: e.key);
      }
      c.dispose();
    });

    testWidgets('продажа, оплата, смена, отложенные (список), приёмка, ревизия-черновик — никогда не закрываются', (t) async {
      ServerCapabilities.debugSet(null, plan: _plan('start'));
      FuncModules.debugSet(_snap(off: ['stock_pro', 'kassa_plus', 'debts_pro', 'purchasing', 'analytics_pro', 'staff_pay']));
      final c = container();
      for (final free in ['/sale', '/close-shift', '/cash', '/held', '/stock?filter=low', '/stock/receive', '/admin/receive', '/stock/audit', '/scan']) {
        expect(await resolve(t, c, free), free, reason: free);
      }
      c.dispose();
    });

    testWidgets('«Стандарт» и «нет данных»: ничего не закрыто', (t) async {
      final c = container();
      ServerCapabilities.debugSet(null, plan: _plan('standard'));
      FuncModules.debugSet(_snap(off: ['stock_pro', 'analytics_pro']));
      expect(await resolve(t, c, '/admin/abc'), '/admin/abc');
      ServerCapabilities.debugSet(null, plan: _plan('start'));
      FuncModules.debugSet(null);
      for (final e in locked.keys) {
        expect(await resolve(t, c, e), e, reason: 'нет ответа сервера по модулям: $e');
      }
      c.dispose();
    });

    testWidgets('подключённый модуль и льгота открывают адрес', (t) async {
      ServerCapabilities.debugSet(null, plan: _plan('start'));
      final c = container();
      FuncModules.debugSet(_snap(on: ['analytics_pro']));
      expect(await resolve(t, c, '/admin/abc'), '/admin/abc');
      FuncModules.debugSet(_snap(off: ['analytics_pro']));
      expect(await resolve(t, c, '/admin/abc'), '/tool-locked?tool=menuAbc');
      TariffGrace.nowOverride = () => DateTime(2026, 12, 13);
      await TariffGrace.bootstrap(db, signedInOwners: ['o@x.kg']);
      TariffGrace.owner = 'o@x.kg';
      expect(await resolve(t, c, '/admin/abc'), '/admin/abc', reason: 'льгота');
      TariffGrace.nowOverride = () => DateTime(2027, 1, 13);
      expect(await resolve(t, c, '/admin/abc'), '/tool-locked?tool=menuAbc', reason: 'льгота кончилась');
      c.dispose();
    });

    testWidgets('смена аккаунта: у другого входа льготы нет, прямая ссылка закрыта', (t) async {
      ServerCapabilities.debugSet(null, plan: _plan('start'));
      FuncModules.debugSet(_snap(off: ['analytics_pro']));
      TariffGrace.nowOverride = () => DateTime(2026, 12, 13);
      await TariffGrace.bootstrap(db, signedInOwners: ['o@x.kg']);
      final c = container();
      TariffGrace.owner = 'o@x.kg';
      expect(await resolve(t, c, '/admin/abc'), '/admin/abc');
      TariffGrace.owner = 'other@x.kg';
      expect(await resolve(t, c, '/admin/abc'), '/tool-locked?tool=menuAbc');
      c.dispose();
    });
  });

  // ------------------------------------------------------------------ окно и экран

  group('окно «подключается отдельно»', () {
    Future<void> pump(WidgetTester t, Widget home, {bool owner = true, String lang = 'ru', Size size = const Size(360, 780), double scale = 1.0}) async {
      t.view.physicalSize = size * 2;
      t.view.devicePixelRatio = 2.0;
      t.view.display.size = size * 2;
      t.view.display.devicePixelRatio = 2.0;
      t.platformDispatcher.textScaleFactorTestValue = scale;
      addTearDown(() {
        t.view.resetPhysicalSize();
        t.view.resetDevicePixelRatio();
        t.view.display.reset();
        t.platformDispatcher.clearTextScaleFactorTestValue();
      });
      final router = GoRouter(
        routes: [
          GoRoute(path: '/', builder: (_, _) => home),
          GoRoute(path: '/admin/marketplace', builder: (_, s) => Scaffold(body: Text('marketplace:${s.uri.queryParameters['module']}'))),
        ],
      );
      addTearDown(router.dispose);
      await t.pumpWidget(
        ProviderScope(
          key: UniqueKey(),
          overrides: [databaseProvider.overrideWithValue(db), sessionProvider.overrideWith(owner ? _Owner.new : _Cashier.new)],
          child: MaterialApp.router(
            theme: buildTheme(dark: false),
            locale: Locale(lang),
            supportedLocales: AppLocalizations.supportedLocales,
            localizationsDelegates: const [AppLocalizations.delegate, GlobalMaterialLocalizations.delegate, GlobalWidgetsLocalizations.delegate, GlobalCupertinoLocalizations.delegate],
            routerConfig: router,
          ),
        ),
      );
      await t.pump();
    }

    Widget opener(PaidTool tool) => Builder(builder: (c) => Scaffold(body: Center(child: FilledButton(key: const Key('open'), onPressed: () => showToolLockedDialog(c, tool), child: const Text('open')))));

    testWidgets('владелец: «Подключить» ведёт на страницу модуля, цена только с сервера', (t) async {
      FuncModules.debugSet(_snap(off: ['analytics_pro'], monthly: 250));
      await pump(t, opener(PaidTool.menuAbc));
      await t.tap(find.byKey(const Key('open')));
      await t.pumpAndSettle();
      expect(find.byKey(const Key('toolLockedDialog')), findsOneWidget);
      expect(find.textContaining('250'), findsOneWidget);
      await t.tap(find.byKey(const Key('toolLockedConnect')));
      await t.pumpAndSettle();
      expect(find.text('marketplace:analytics_pro'), findsOneWidget);
    });

    testWidgets('сервер цену не прислал — сумму не показываем', (t) async {
      FuncModules.debugSet(_snap(off: ['analytics_pro'], monthly: null));
      await pump(t, opener(PaidTool.menuAbc));
      await t.tap(find.byKey(const Key('open')));
      await t.pumpAndSettle();
      expect(find.textContaining('сом'), findsNothing);
      expect(find.textContaining('Маркетплейс'), findsWidgets);
    });

    testWidgets('кассир: «Обратитесь к владельцу», кнопки «Подключить» нет', (t) async {
      FuncModules.debugSet(_snap(off: ['analytics_pro']));
      await pump(t, opener(PaidTool.menuAbc), owner: false);
      await t.tap(find.byKey(const Key('open')));
      await t.pumpAndSettle();
      expect(find.byKey(const Key('toolLockedDialog')), findsOneWidget);
      expect(find.textContaining('Обратитесь к владельцу'), findsOneWidget);
      expect(find.byKey(const Key('toolLockedConnect')), findsNothing);
    });

    testWidgets('модуля нет в списке сервера — «Подключить» открывает общий Маркетплейс', (t) async {
      FuncModules.debugSet(_snap(off: ['analytics_pro']));
      await pump(t, opener(PaidTool.employees));
      await t.tap(find.byKey(const Key('open')));
      await t.pumpAndSettle();
      await t.tap(find.byKey(const Key('toolLockedConnect')));
      await t.pumpAndSettle();
      expect(find.text('marketplace:null'), findsOneWidget);
    });

    for (final size in _sizes) {
      for (final lang in _langs) {
        testWidgets('экран и окно для каждого инструмента: ${size.width.toInt()}×${size.height.toInt()}, $lang, крупный шрифт — без переполнения', (t) async {
          FuncModules.debugSet(_snap(off: ['stock_pro', 'kassa_plus', 'debts_pro', 'purchasing', 'analytics_pro', 'staff_pay'], monthly: 1234.5));
          for (final owner in [true, false]) {
            for (final tool in PaidTool.values) {
              await pump(t, ToolLockedScreen(tool: tool), owner: owner, lang: lang, size: size, scale: 1.3);
              expect(find.byKey(const Key('toolLockedPanel')), findsOneWidget);
              expect(find.byKey(const Key('toolLockedScreenConnect')), owner ? findsOneWidget : findsNothing);
              expect(t.takeException(), isNull, reason: '${tool.name} $lang owner=$owner');
            }
          }
          await pump(t, opener(PaidTool.employees), lang: lang, size: size, scale: 1.3);
          await t.tap(find.byKey(const Key('open')));
          await t.pumpAndSettle();
          expect(t.takeException(), isNull, reason: 'окно $lang');
        });
      }
    }

    testWidgets('названия всех инструментов есть на 5 языках и различаются', (t) async {
      final seen = <String>{};
      for (final lang in _langs) {
        late BuildContext ctx;
        await pump(t, Builder(builder: (b) {
          ctx = b;
          return const SizedBox();
        }), lang: lang);
        for (final tool in PaidTool.values) {
          final n = paidToolName(ctx, tool);
          expect(n.trim(), isNotEmpty);
          seen.add('$lang:${tool.name}:$n');
        }
      }
      expect(seen.length, _langs.length * PaidTool.values.length);
    });
  });

  // ------------------------------------------------------------------ предупреждение владельцу

  group('предупреждение о конце льготы', () {
    Future<void> pump(WidgetTester t, {bool owner = true, String lang = 'ru', Size size = const Size(360, 780)}) async {
      t.view.physicalSize = size * 2;
      t.view.devicePixelRatio = 2.0;
      t.view.display.size = size * 2;
      t.view.display.devicePixelRatio = 2.0;
      addTearDown(() {
        t.view.resetPhysicalSize();
        t.view.resetDevicePixelRatio();
        t.view.display.reset();
      });
      final router = GoRouter(
        routes: [
          GoRoute(path: '/', builder: (_, _) => const Scaffold(body: Column(children: [PaidGraceNotice(), Text('главная')]))),
          GoRoute(path: '/admin/marketplace', builder: (_, s) => const Scaffold(body: Text('marketplace'))),
        ],
      );
      addTearDown(router.dispose);
      await t.pumpWidget(
        ProviderScope(
          key: UniqueKey(),
          overrides: [databaseProvider.overrideWithValue(db), sessionProvider.overrideWith(owner ? _Owner.new : _Cashier.new)],
          child: MaterialApp.router(
            theme: buildTheme(dark: false),
            locale: Locale(lang),
            supportedLocales: AppLocalizations.supportedLocales,
            localizationsDelegates: const [AppLocalizations.delegate, GlobalMaterialLocalizations.delegate, GlobalWidgetsLocalizations.delegate, GlobalCupertinoLocalizations.delegate],
            routerConfig: router,
          ),
        ),
      );
      await t.pump();
    }

    Future<void> legacyStart(DateTime now) async {
      ServerCapabilities.debugSet(null, plan: _plan('start'));
      FuncModules.debugSet(_snap(off: ['stock_pro', 'analytics_pro']));
      TariffGrace.nowOverride = () => now;
      await TariffGrace.bootstrap(db, signedInOwners: ['o@x.kg']);
      TariffGrace.owner = 'o@x.kg';
    }

    testWidgets('владелец после обновления: что именно и до какой даты, кнопка в Маркетплейс; показывается один раз', (t) async {
      await legacyStart(DateTime(2026, 12, 13));
      await pump(t);
      expect(find.byKey(const Key('graceNotice')), findsOneWidget);
      expect(find.textContaining('12.01.2027'), findsOneWidget);
      expect(find.textContaining('Ревизия'), findsOneWidget);
      expect(find.textContaining('ABC-анализ'), findsOneWidget);
      expect(find.textContaining('Зарплата'), findsNothing, reason: 'модуль «Персонал» сервер не прислал — он не закрыт, о нём не предупреждаем');
      await t.tap(find.byKey(const Key('graceNoticeMarket')));
      await t.pumpAndSettle();
      expect(find.text('marketplace'), findsOneWidget);
      expect(TariffGrace.noticeStageDue(), isNull);
      await pump(t);
      expect(find.byKey(const Key('graceNotice')), findsNothing, reason: 'эта стадия уже показана');
    });

    testWidgets('кассиру не показывается и «не съедается»', (t) async {
      await legacyStart(DateTime(2026, 12, 13));
      await pump(t, owner: false);
      expect(find.byKey(const Key('graceNotice')), findsNothing);
      expect(TariffGrace.noticeStageDue(), 'start');
    });

    testWidgets('«Закрыть» гасит карточку; за 7 дней и за 1 день — снова', (t) async {
      await legacyStart(DateTime(2026, 12, 13));
      await pump(t);
      await t.tap(find.byKey(const Key('graceNoticeClose')));
      await t.pumpAndSettle();
      expect(find.byKey(const Key('graceNotice')), findsNothing);
      TariffGrace.nowOverride = () => DateTime(2027, 1, 6);
      TariffGrace.owner = 'o@x.kg';
      await pump(t);
      expect(find.byKey(const Key('graceNotice')), findsOneWidget);
      expect(find.textContaining('дней: 6'), findsOneWidget);
      await t.tap(find.byKey(const Key('graceNoticeClose')));
      await t.pumpAndSettle();
      TariffGrace.nowOverride = () => DateTime(2027, 1, 12);
      await pump(t);
      expect(find.byKey(const Key('graceNotice')), findsOneWidget);
      expect(find.textContaining('дней: 0'), findsOneWidget);
    });

    testWidgets('«Стандарт» или нечего предупреждать — карточки нет', (t) async {
      await legacyStart(DateTime(2026, 12, 13));
      ServerCapabilities.debugSet(null, plan: _plan('standard'));
      await pump(t);
      expect(find.byKey(const Key('graceNotice')), findsNothing);
    });

    for (final size in _sizes) {
      for (final lang in _langs) {
        testWidgets('раскладка ${size.width.toInt()}×${size.height.toInt()}, $lang — без переполнения', (t) async {
          await legacyStart(DateTime(2026, 12, 13));
          FuncModules.debugSet(_snap(off: ['stock_pro', 'kassa_plus', 'debts_pro', 'purchasing', 'analytics_pro', 'staff_pay']));
          await pump(t, lang: lang, size: size);
          expect(find.byKey(const Key('graceNotice')), findsOneWidget);
          expect(t.takeException(), isNull);
        });
      }
    }
  });

  // ------------------------------------------------------------------ ревизия: черновик

  group('«Ревизия» закрыта', () {
    Future<void> pumpAudit(WidgetTester t) async {
      t.view.physicalSize = const Size(720, 1560);
      t.view.devicePixelRatio = 2.0;
      t.view.display.size = const Size(720, 1560);
      t.view.display.devicePixelRatio = 2.0;
      addTearDown(() {
        t.view.resetPhysicalSize();
        t.view.resetDevicePixelRatio();
        t.view.display.reset();
      });
      await t.pumpWidget(
        ProviderScope(
          overrides: [databaseProvider.overrideWithValue(db), sessionProvider.overrideWith(_Owner.new)],
          child: MaterialApp(
            theme: buildTheme(dark: false),
            locale: const Locale('ru'),
            supportedLocales: AppLocalizations.supportedLocales,
            localizationsDelegates: const [AppLocalizations.delegate, GlobalMaterialLocalizations.delegate, GlobalWidgetsLocalizations.delegate, GlobalCupertinoLocalizations.delegate],
            home: const AuditScreen(),
          ),
        ),
      );
      for (var k = 0; k < 4; k++) {
        await t.runAsync(() => Future<void>.delayed(const Duration(milliseconds: 30)));
        await t.pump(const Duration(milliseconds: 100));
      }
    }

    setUp(() {
      ServerCapabilities.debugSet(null, plan: _plan('start'));
      FuncModules.debugSet(_snap(off: ['stock_pro']));
    });

    testWidgets('без черновика: «подключается отдельно», начать нельзя', (t) async {
      await pumpAudit(t);
      expect(find.byKey(const Key('toolLockedPanel')), findsOneWidget);
    });

    testWidgets('с незаконченным пересчётом: завершить можно, новый начать нельзя', (t) async {
      await t.runAsync(() => db.setSetting('audit.draft', '{"category":null,"counted":{"p1":5.0}}'));
      await pumpAudit(t);
      expect(find.byKey(const Key('toolLockedPanel')), findsNothing);
      expect(find.textContaining('Продолжить'), findsOneWidget);
      expect(find.text('Весь склад'), findsNothing);
    });

    testWidgets('подключён модуль — как раньше', (t) async {
      FuncModules.debugSet(_snap(on: ['stock_pro']));
      await pumpAudit(t);
      expect(find.byKey(const Key('toolLockedPanel')), findsNothing);
      expect(find.text('Весь склад'), findsOneWidget);
    });

    test('auditDraftExists: пустой и испорченный черновик — нет', () async {
      expect(await auditDraftExists(db), isFalse);
      await db.setSetting('audit.draft', '{"category":null,"counted":{}}');
      expect(await auditDraftExists(db), isFalse);
      await db.setSetting('audit.draft', 'не json');
      expect(await auditDraftExists(db), isFalse);
      await db.setSetting('audit.draft', '{"category":"x","counted":{"a":1.0}}');
      expect(await auditDraftExists(db), isTrue);
    });
  });
}
