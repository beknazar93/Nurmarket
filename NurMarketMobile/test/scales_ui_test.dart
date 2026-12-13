// 2026-12-13 (режим кассы для терминалов, пакет Г «Весы по сети»): экраны «Весы» — список, добавление, поиск в сети, проверка связи, правило тарифа (цена только
// с сервера, «Подключить»), роль; экран отправки — фильтр, «Добавить все», проверка перед отправкой, результат ПО КАЖДОМУ товару, «Повторить неотправленные»;
// раскладка 1336×751, 1024×600, 360×780 на 5 языках и крупном шрифте — без переполнения. Сеть — заглушки: на настоящие весы ничего не уходит.
import 'package:drift/drift.dart' show Value;
import 'package:drift/native.dart';
import 'package:flutter/material.dart';
import 'package:flutter/services.dart' show FontLoader, rootBundle;
import 'package:flutter_localizations/flutter_localizations.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:go_router/go_router.dart';
import 'package:nurmarket/core/api/api_client.dart';
import 'package:nurmarket/core/api/session_store.dart';
import 'package:nurmarket/core/db/database.dart';
import 'package:nurmarket/core/mode/mode_provider.dart';
import 'package:nurmarket/core/mode/plan_info.dart';
import 'package:nurmarket/core/modules/func_modules.dart';
import 'package:nurmarket/core/providers.dart';
import 'package:nurmarket/core/scales/dahua_tm.dart';
import 'package:nurmarket/core/scales/plu_planner.dart';
import 'package:nurmarket/core/scales/scale_check.dart';
import 'package:nurmarket/core/scales/scale_log.dart';
import 'package:nurmarket/core/scales/scale_net_scan.dart';
import 'package:nurmarket/core/scales/scale_sender.dart';
import 'package:nurmarket/core/scales/scale_store.dart';
import 'package:nurmarket/core/theme/theme.dart';
import 'package:nurmarket/features/scales/scale_edit_screen.dart';
import 'package:nurmarket/features/scales/scales_screen.dart';
import 'package:nurmarket/features/scales/scales_send_screen.dart';
import 'package:nurmarket/l10n/app_localizations.dart';

class _Api extends ApiClient {
  final List<(String, Object?)> patches = [];
  bool pluTaken = false;
  _Api() : super(SessionStore());
  @override
  Future<dynamic> get(String path, {Map<String, dynamic>? query, Duration? timeout}) async => throw ApiException('Нет связи с сервером.', status: 500);
  @override
  Future<dynamic> patch(String path, {Object? body}) async {
    patches.add((path, body));
    return <String, dynamic>{};
  }
}

Session _session({bool owner = true}) => Session(email: 'o@x.kg', access: 'a', refresh: 'r', userId: 'u', userName: 'Айгерим', role: owner ? 'owner' : 'cashier', isOwner: owner, companyName: 'Магазин', cashboxId: 'b');

class _Owner extends SessionController {
  @override
  Session? build() => _session();
}

class _Cashier extends SessionController {
  @override
  Session? build() => _session(owner: false);
}

class _Plan extends PlanInfoController {
  final String code;
  _Plan(this.code);
  @override
  PlanInfo build() => code.isEmpty ? PlanInfo.none : PlanInfo(code: code, present: true);
}

/// Заглушка отправки: вместо сети — заранее заданный итог; в onConfirmed/onProgress ходит так же, как настоящая.
class _FakeSender extends ScaleSender {
  final List<List<String>> calls = [];
  final Map<String, ScaleItemResult> Function(List<ScaleProduct> list, int call) plan;
  _FakeSender(this.plan);

  @override
  Future<ScaleSendReport> send(ScaleProfile profile, List<ScaleProduct> selected, {ScaleProgress? onProgress, void Function(String id, ScaleSentPlu sent)? onConfirmed, ScaleCancel? cancel, DateTime? now}) async {
    calls.add([for (final p in selected) p.id]);
    final items = plan(selected, calls.length);
    final confirmed = <String, ScaleSentPlu>{};
    for (final p in selected) {
      if (items[p.id]?.ok ?? false) {
        final s = ScaleSentPlu(plu: p.plu!, name: p.name, sig: ScalePluPlanner.signature(p, p.plu!, profile.pricePoint), at: 1);
        confirmed[p.id] = s;
        onConfirmed?.call(p.id, s);
      }
    }
    onProgress?.call(confirmed.length, selected.length, items);
    final failed = items.values.any((r) => r.state == ScaleItemState.failed);
    return ScaleSendReport(items: items, confirmed: confirmed, moves: const [], stopReason: failed ? ScaleItemReason.noReply : ScaleItemReason.none);
  }
}

class _FakeChecker extends ScaleChecker {
  final bool ok;
  const _FakeChecker(this.ok);
  @override
  Future<ScaleCheck> check(ScaleProfile profile, {ScaleCancel? cancel, DateTime? now}) async => ScaleCheck(
    tm: DahuaTmCheckResult(connected: ok, replied: ok, connectMs: 12, error: ok ? DahuaTmError.none : DahuaTmError.connectFailed),
  );
}

Future<void> _fonts() async {
  final m = FontLoader('Montserrat');
  for (final w in ['Regular', 'Medium', 'SemiBold', 'Bold', 'ExtraBold']) {
    m.addFont(rootBundle.load('assets/fonts/Montserrat-$w.ttf'));
  }
  await m.load();
}

const _langs = ['ru', 'ky', 'uz', 'en', 'tr'];

FuncModulesSnapshot _mods({required bool enabled, double? monthly = 300}) => FuncModulesSnapshot.parse({
  'plan': 'start',
  'items': [
    {'id': 'labels_scales', 'enabled': enabled, 'monthly': monthly},
  ],
})!;

void main() {
  late AppDatabase db;
  late _Api api;

  setUpAll(() async {
    TestWidgetsFlutterBinding.ensureInitialized();
    await _fonts();
  });
  setUp(() async {
    db = AppDatabase(NativeDatabase.memory());
    api = _Api();
    FuncModules.debugSet(null);
    await db.replaceProducts([
      for (var i = 1; i <= 6; i++)
        ProductsCompanion.insert(id: 'w$i', name: 'Весовой товар с длинным названием для проверки переноса строки №$i', price: Value(100.0 * i), plu: Value('$i'), isWeight: const Value(true), searchKey: Value('весовой $i')),
      ProductsCompanion.insert(id: 'wn', name: 'Весовой без PLU', price: const Value(250), isWeight: const Value(true), searchKey: const Value('весовой без plu')),
      ProductsCompanion.insert(id: 'p1', name: 'Штучный конфеты', price: const Value(49.9), plu: const Value('21'), searchKey: const Value('штучный конфеты')),
    ]);
  });
  tearDown(() async {
    FuncModules.debugSet(null);
    await db.close();
  });

  Future<void> settle(WidgetTester t) async {
    await t.pump();
    for (var k = 0; k < 4; k++) {
      await t.runAsync(() => Future<void>.delayed(const Duration(milliseconds: 25)));
      await t.pump(const Duration(milliseconds: 100));
    }
  }

  Future<void> open(
    WidgetTester t, {
    Widget? home,
    String plan = 'standard',
    bool owner = true,
    Size size = const Size(412, 900),
    double scale = 1.0,
    String lang = 'ru',
    ScaleServices services = const ScaleServices(),
    FuncModulesSnapshot? modules,
    List<ScaleProfile> profiles = const [],
  }) async {
    t.view.physicalSize = size * 2;
    t.view.devicePixelRatio = 2.0;
    t.view.display.size = size * 2;
    t.view.display.devicePixelRatio = 2.0;
    t.platformDispatcher.textScaleFactorTestValue = scale;
    final prev = FlutterError.onError;
    FlutterError.onError = (d) {
      if (d.exceptionAsString().contains('not supported by all of its localization delegates')) return;
      prev?.call(d);
    };
    addTearDown(() {
      FlutterError.onError = prev;
      t.view.resetPhysicalSize();
      t.view.resetDevicePixelRatio();
      t.view.display.reset();
      t.platformDispatcher.clearTextScaleFactorTestValue();
    });
    FuncModules.debugSet(modules);
    if (profiles.isNotEmpty) await ScaleStore(db).save('o@x.kg', profiles);
    final router = GoRouter(
      initialLocation: '/scales',
      routes: [
        GoRoute(path: '/scales', builder: (_, _) => home ?? const ScalesScreen()),
        GoRoute(path: '/admin/marketplace', builder: (_, s) => Scaffold(body: Text('marketplace:${s.uri.queryParameters['module']}'))),
      ],
    );
    await t.pumpWidget(
      ProviderScope(
        overrides: [
          databaseProvider.overrideWithValue(db),
          apiProvider.overrideWithValue(api),
          sessionProvider.overrideWith(owner ? _Owner.new : _Cashier.new),
          planInfoProvider.overrideWith(() => _Plan(plan)),
          scaleServicesProvider.overrideWithValue(services),
        ],
        child: MaterialApp.router(
          theme: buildTheme(dark: false),
          locale: Locale(lang),
          supportedLocales: AppLocalizations.supportedLocales,
          localizationsDelegates: const [AppLocalizations.delegate, GlobalMaterialLocalizations.delegate, GlobalWidgetsLocalizations.delegate, GlobalCupertinoLocalizations.delegate],
          routerConfig: router,
        ),
      ),
    );
    await settle(t);
  }

  ScaleProfile prof(String id, {ScaleBrand brand = ScaleBrand.rongta, String ip = '192.168.1.87', Map<String, ScaleSentPlu> sent = const {}}) =>
      ScaleProfile(id: id, name: 'Весы $id', brand: brand, ip: ip, port: brand.defaultPort, sent: sent);

  group('экран «Весы»', () {
    testWidgets('кассиру настройка не открыта', (t) async {
      await open(t, owner: false);
      expect(find.textContaining('владельцу и администратору'), findsOneWidget);
      expect(find.byKey(const Key('scalesAdd')), findsNothing);
    });

    testWidgets('владелец: пусто → «Добавить» по IP → карточка → сохраняется в настройках', (t) async {
      await open(t);
      expect(find.textContaining('Весов пока нет'), findsOneWidget);
      await t.tap(find.byKey(const Key('scalesAdd')));
      await settle(t);
      await t.enterText(find.byKey(const Key('scaleIp')), '192.168.1.87');
      await t.tap(find.byKey(const Key('scaleEditSave')));
      await settle(t);
      expect(find.textContaining('192.168.1.87:5001'), findsOneWidget);
      final saved = await ScaleStore(db).load('o@x.kg');
      expect(saved.single.ip, '192.168.1.87');
      expect(saved.single.brand, ScaleBrand.rongta);
      expect(saved.single.barcodeType, 7);
    });

    testWidgets('неверный IP — понятная подсказка, окно не закрывается', (t) async {
      await open(t);
      await t.tap(find.byKey(const Key('scalesAdd')));
      await settle(t);
      await t.enterText(find.byKey(const Key('scaleIp')), '192.168.1');
      await t.tap(find.byKey(const Key('scaleEditSave')));
      await settle(t);
      expect(find.byKey(const Key('scaleEditError')), findsOneWidget);
      expect(await ScaleStore(db).load('o@x.kg'), isEmpty);
    });

    testWidgets('поиск в сети: найденные весы — «Добавить», уже добавленные помечены', (t) async {
      final svc = ScaleServices(
        scan: ({onProgress, cancel}) async {
          onProgress?.call(254, 254);
          return const [FoundScale('192.168.1.87', tcp4001: true, tcp5001: true), FoundScale('192.168.1.90', tcp4001: true, tcp5001: false)];
        },
      );
      await open(t, services: svc, profiles: [prof('a', ip: '192.168.1.87')]);
      await t.tap(find.byKey(const Key('scalesFind')));
      await settle(t);
      expect(find.byKey(const Key('scalesFound')), findsOneWidget);
      expect(find.text('уже в списке'), findsOneWidget);
      expect(find.textContaining('TM-30F или Rongta'), findsOneWidget);
    });

    testWidgets('поиск ничего не нашёл — подсказка, что проверить', (t) async {
      await open(t, services: ScaleServices(scan: ({onProgress, cancel}) async => const []));
      await t.tap(find.byKey(const Key('scalesFind')));
      await settle(t);
      expect(find.textContaining('весы не найдены'), findsOneWidget);
    });

    testWidgets('проверка связи: результат по шагам и отметка на карточке', (t) async {
      await open(t, services: const ScaleServices(checker: _FakeChecker(false)), profiles: [prof('a')]);
      await t.tap(find.byKey(const Key('scaleCheck_a')));
      await settle(t);
      expect(find.textContaining('нет подключения'), findsWidgets);
      expect(find.textContaining('связи нет'), findsOneWidget);
      expect((await ScaleStore(db).load('o@x.kg')).single.checkOk, isFalse);

      await open(t, services: const ScaleServices(checker: _FakeChecker(true)), profiles: [prof('a')]);
      await t.tap(find.byKey(const Key('scaleCheck_a')));
      await settle(t);
      expect(find.textContaining('весы ответили'), findsWidgets);
      expect(find.textContaining('связь есть'), findsOneWidget);
    });

    testWidgets('«Убрать из списка» спрашивает и говорит, что на весах ничего не стирается', (t) async {
      await open(t, profiles: [prof('a')]);
      await t.tap(find.byKey(const Key('scaleMenu_a')));
      await settle(t);
      await t.tap(find.text('Убрать из списка'));
      await settle(t);
      expect(find.textContaining('ничего не стирается'), findsOneWidget);
      await t.tap(find.text('Убрать').last);
      await settle(t);
      expect(await ScaleStore(db).load('o@x.kg'), isEmpty);
    });
  });

  group('тариф на экране', () {
    testWidgets('«Старт»: одни весы бесплатно, вторые — окно с ценой С СЕРВЕРА и «Подключить» → Маркетплейс', (t) async {
      await open(t, plan: 'start', modules: _mods(enabled: false, monthly: 300), profiles: [prof('a')]);
      expect(find.byKey(const Key('scalesStartNotice')), findsOneWidget);
      expect(find.textContaining('Цена с сервера: 300 сом'), findsOneWidget);
      await t.tap(find.byKey(const Key('scalesAdd')));
      await settle(t);
      expect(find.textContaining('Вторые и следующие весы'), findsOneWidget);
      expect(find.descendant(of: find.byType(AlertDialog), matching: find.textContaining('Цена с сервера: 300 сом в месяц')), findsOneWidget);
      await t.tap(find.byKey(const Key('scalesConnect')));
      await settle(t);
      expect(find.text('marketplace:labels_scales'), findsOneWidget);
    });

    testWidgets('«Старт», сервер цену не прислал — суммы нет, написано «покажет Маркетплейс»', (t) async {
      await open(t, plan: 'start', modules: _mods(enabled: false, monthly: null), profiles: [prof('a')]);
      expect(find.textContaining('Цену покажет Маркетплейс'), findsOneWidget);
      expect(find.textContaining('сом в месяц'), findsNothing);
    });

    testWidgets('«Старт» с включённым модулем: вторые весы добавляются без окна', (t) async {
      await open(t, plan: 'start', modules: _mods(enabled: true), profiles: [prof('a')]);
      expect(find.byKey(const Key('scalesStartNotice')), findsNothing);
      await t.tap(find.byKey(const Key('scalesAdd')));
      await settle(t);
      expect(find.byKey(const Key('scaleEditSave')), findsOneWidget);
    });

    testWidgets('«Старт»: на вторые весы товары не уходят без модуля — окно вместо экрана отправки', (t) async {
      await open(t, plan: 'start', modules: _mods(enabled: false), profiles: [prof('a'), prof('b', ip: '192.168.1.88')]);
      await t.tap(find.byKey(const Key('scaleSend_b')));
      await settle(t);
      expect(find.textContaining('Для вторых и следующих весов подключите модуль'), findsOneWidget);
      expect(find.byKey(const Key('scalesProducts')), findsNothing);
    });

    testWidgets('«Мини»: весы целиком модулем — замок, цена с сервера, «Подключить»', (t) async {
      await open(t, plan: 'mini', modules: _mods(enabled: false, monthly: 250));
      expect(find.byKey(const Key('scalesLocked')), findsOneWidget);
      expect(find.textContaining('250 сом в месяц'), findsOneWidget);
      await t.tap(find.byKey(const Key('scalesConnect')));
      await settle(t);
      expect(find.text('marketplace:labels_scales'), findsOneWidget);
    });
  });

  group('отправка товаров', () {
    Future<void> openSend(WidgetTester t, ScaleServices svc, {Map<String, ScaleSentPlu> sent = const {}, Size size = const Size(412, 900), double scale = 1.0, String lang = 'ru'}) =>
        open(t, home: const ScalesSendScreen(profileId: 'a'), services: svc, profiles: [prof('a', sent: sent)], size: size, scale: scale, lang: lang);

    ScaleServices okAll() => ScaleServices(
      sender: _FakeSender((list, call) => {for (final p in list) p.id: const ScaleItemResult(ScaleItemState.ok)}),
    );

    testWidgets('по умолчанию показаны весовые; «Штучные» и «Все» переключают; поиск по названию и по PLU', (t) async {
      await openSend(t, okAll());
      expect(find.textContaining('Весовой товар с длинным названием'), findsWidgets);
      expect(find.text('Штучный конфеты'), findsNothing);
      await t.tap(find.byKey(const Key('scalesKind_piece')));
      await settle(t);
      expect(find.text('Штучный конфеты'), findsOneWidget);
      await t.tap(find.byKey(const Key('scalesKind_all')));
      await settle(t);
      await t.enterText(find.byKey(const Key('scalesSearch')), '21');
      await settle(t);
      expect(find.text('Штучный конфеты'), findsOneWidget);
      expect(find.textContaining('Весовой товар с длинным'), findsNothing);
    });

    testWidgets('«Добавить все» отмечает показанные; без PLU — в проверке перед отправкой, «Присвоить PLU» пишет номер в карточку', (t) async {
      await openSend(t, okAll());
      await t.tap(find.byKey(const Key('scalesAddAll')));
      await settle(t);
      expect(find.textContaining('отмечено 7'), findsOneWidget);
      expect(find.byKey(const Key('scalesIssues')), findsOneWidget);
      expect(find.textContaining('не уйдут 1'), findsOneWidget);
      expect(find.byKey(const Key('scalesAssignPlu')), findsOneWidget);
      await t.tap(find.byKey(const Key('scalesAssignPlu')));
      await settle(t);
      await t.tap(find.text('Присвоить').last);
      await settle(t);
      // занято 1–6 и 21 → первый свободный 7
      expect(api.patches.single.$1, 'api/main/products/wn/');
      expect((api.patches.single.$2 as Map)['plu'], 7);
      expect((await db.productById('wn'))!.plu, '7');
      expect(find.byKey(const Key('scalesAssignPlu')), findsNothing);
      expect(find.textContaining('не уйдут'), findsNothing);
    });

    testWidgets('отправка: итог «принято 7 из 7», у каждого товара — «принят весами», «на весах» запоминается', (t) async {
      final svc = okAll();
      await openSend(t, svc);
      await t.tap(find.byKey(const Key('scalesKind_all')));
      await settle(t);
      await t.tap(find.byKey(const Key('scalesAddAll')));
      await settle(t);
      await t.tap(find.byKey(const Key('scalesAssignPlu')));
      await settle(t);
      await t.tap(find.text('Присвоить').last);
      await settle(t);
      await t.tap(find.byKey(const Key('scalesSend')));
      await settle(t);
      expect(find.textContaining('Принято весами: 8 из 8'), findsOneWidget);
      expect(find.text('принят весами'), findsWidgets);
      final saved = (await ScaleStore(db).load('o@x.kg')).single;
      expect(saved.sent.length, 8);
      expect(saved.sent['w3']!.plu, 3);
    });

    testWidgets('обрыв: часть «принята», часть «не принята» — итог честный, «Повторить неотправленные» шлёт только их', (t) async {
      final fake = _FakeSender((list, call) {
        if (call == 1) {
          return {
            for (var i = 0; i < list.length; i++)
              list[i].id: i < 2
                  ? const ScaleItemResult(ScaleItemState.ok)
                  : i == 2
                  ? const ScaleItemResult(ScaleItemState.failed, ScaleItemReason.noReply)
                  : const ScaleItemResult(ScaleItemState.waiting, ScaleItemReason.notReached),
          };
        }
        return {for (final p in list) p.id: const ScaleItemResult(ScaleItemState.ok)};
      });
      await openSend(t, ScaleServices(sender: fake));
      await t.tap(find.byKey(const Key('scalesAddAll')));
      await settle(t); // 6 весовых + «без PLU»
      await t.tap(find.byKey(const Key('scaleCheck_wn'))); // без PLU не отправляем: снимаем отметку
      await settle(t);
      await t.tap(find.byKey(const Key('scalesSend')));
      await settle(t);
      expect(find.textContaining('Принято весами: 2 из 6'), findsOneWidget);
      expect(find.textContaining('не принято: 1'), findsOneWidget);
      expect(find.textContaining('не дошли: 3'), findsOneWidget);
      expect(find.textContaining('весы не ответили'), findsWidgets);
      expect((await ScaleStore(db).load('o@x.kg')).single.sent.length, 2, reason: 'сохранено только принятое весами');
      expect(find.byKey(const Key('scalesRetry')), findsOneWidget);
      expect(find.textContaining('Повторить неотправленные (4)'), findsOneWidget);

      await t.tap(find.byKey(const Key('scalesRetry')));
      await settle(t);
      expect(fake.calls.last, ['w3', 'w4', 'w5', 'w6'], reason: 'принятые первыми двумя повторно не шлются');
      expect(find.textContaining('Принято весами: 4 из 4'), findsOneWidget);
      expect((await ScaleStore(db).load('o@x.kg')).single.sent.length, 6);
    });

    testWidgets('фильтр «Не на весах» прячет принятые без изменений и показывает изменённые', (t) async {
      final onScale = <String, ScaleSentPlu>{
        'w1': ScaleSentPlu(plu: 1, name: 'х', sig: ScalePluPlanner.signature(const ScaleProduct(id: 'w1', name: 'Весовой товар с длинным названием для проверки переноса строки №1', price: 100, weighed: true, plu: 1), 1, 2), at: 1),
        'w2': const ScaleSentPlu(plu: 2, name: 'х', sig: 'устарел', at: 1),
      };
      await openSend(t, okAll(), sent: onScale);
      expect(find.text('на весах'), findsOneWidget);
      expect(find.text('изменён после отправки'), findsOneWidget);
      await t.tap(find.byKey(const Key('scalesNotOn')));
      await settle(t);
      expect(find.text('на весах'), findsNothing);
      expect(find.text('изменён после отправки'), findsOneWidget);
    });

    testWidgets('«Отправить» без отметок недоступна', (t) async {
      await openSend(t, okAll());
      expect(t.widget<FilledButton>(find.byKey(const Key('scalesSend'))).onPressed, isNull);
    });
  });

  group('раскладка: без переполнения и налезания', () {
    final sizes = <String, Size>{'1336x751': const Size(1336, 751), '1024x600': const Size(1024, 600), '360x780': const Size(360, 780), '780x360': const Size(780, 360)};
    for (final lang in _langs) {
      for (final e in sizes.entries) {
        for (final scale in [1.0, 1.3]) {
          testWidgets('список весов ${e.key}, $lang, шрифт ×$scale', (t) async {
            await open(t, size: e.value, scale: scale, lang: lang, profiles: [prof('a'), prof('b', brand: ScaleBrand.tm, ip: '192.168.100.200')], plan: 'standard');
            expect(t.takeException(), isNull);
            await t.dragUntilVisible(find.byKey(const Key('scalesAdd')), find.byType(ListView).first, const Offset(0, -120));
            await t.tap(find.byKey(const Key('scalesAdd')));
            await settle(t);
            expect(t.takeException(), isNull, reason: 'окно «весы»');
          });
          testWidgets('отправка ${e.key}, $lang, шрифт ×$scale', (t) async {
            await open(
              t,
              home: const ScalesSendScreen(profileId: 'a'),
              size: e.value,
              scale: scale,
              lang: lang,
              profiles: [prof('a')],
              services: ScaleServices(sender: _FakeSender((list, call) => {for (final p in list) p.id: const ScaleItemResult(ScaleItemState.failed, ScaleItemReason.connectFailed)})),
            );
            await t.tap(find.byKey(const Key('scalesAddAll')));
            await settle(t);
            expect(t.takeException(), isNull);
            if (e.key == '1336x751' || e.key == '1024x600') {
              final send = find.byKey(const Key('scalesSend'));
              expect(t.getRect(send).bottom, lessThanOrEqualTo(e.value.height + 0.5));
              expect(t.getRect(send).right, lessThanOrEqualTo(e.value.width + 0.5));
            }
          });
                }
      }
    }
  });

  // 2026-12-13 (весы всех марок кассы ПК): окно настроек каждой марки — терминал 1336×751 и телефон 360 dp, все языки, шрифт ×1,3: без переполнения, кнопка «Сохранить» на экране.
  group('настройки весов каждой марки: без переполнения', () {
    for (final brand in ScaleBrand.values) {
      for (final lang in _langs) {
        for (final size in [const Size(1336, 751), const Size(360, 640)]) {
          testWidgets('${brand.name} ${size.width.toInt()}x${size.height.toInt()}, $lang, шрифт ×1.3', (t) async {
            await open(t, home: ScaleEditScreen(profile: ScaleProfile.fresh(id: 'n', name: 'Весы', brand: brand, ip: '192.168.1.5'), isNew: true), size: size, scale: 1.3, lang: lang);
            expect(t.takeException(), isNull);
            await t.dragUntilVisible(find.byKey(const Key('scaleAutoSend')).evaluate().isNotEmpty ? find.byKey(const Key('scaleAutoSend')) : find.byKey(const Key('scaleIp')), find.byType(ListView).first, const Offset(0, -120));
            await settle(t);
            expect(t.takeException(), isNull);
            final save = find.byKey(const Key('scaleEditSave'));
            expect(t.getRect(save).bottom, lessThanOrEqualTo(size.height + 0.5));
            expect(t.getRect(save).right, lessThanOrEqualTo(size.width + 0.5));
          });
        }
      }
    }
  });
}
