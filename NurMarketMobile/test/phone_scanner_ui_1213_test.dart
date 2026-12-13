// 2026-12-13 («Телефон как сканер» на терминале): экран — роль и тариф, включение, QR и обратный отсчёт, выбор адреса, список телефонов и «Отключить»,
// «код устарел», текст без ключа; раскладка 1336×751, 1024×600 и 360×780 на 5 языках и крупном шрифте — без переполнения и налезания полей.
// Сеть — настоящий сокет на localhost (через runAsync), порты не рабочие.
import 'dart:io';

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
import 'package:nurmarket/core/link/kassa_link.dart';
import 'package:nurmarket/core/link/phone_link_server.dart' show PhoneLinkHostInfo;
import 'package:nurmarket/core/link/phone_scanner_host.dart';
import 'package:nurmarket/core/mode/mode_provider.dart';
import 'package:nurmarket/core/mode/plan_info.dart';
import 'package:nurmarket/core/modules/func_modules.dart';
import 'package:nurmarket/core/providers.dart';
import 'package:nurmarket/core/theme/theme.dart';
import 'package:nurmarket/features/terminal/phone_scanner_screen.dart';
import 'package:nurmarket/l10n/app_localizations.dart';
import 'package:qr_flutter/qr_flutter.dart';

class _Api extends ApiClient {
  _Api() : super(SessionStore());
  @override
  Future<dynamic> get(String path, {Map<String, dynamic>? query, Duration? timeout}) async => throw ApiException('Нет связи с сервером.', status: 500);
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

Future<void> _fonts() async {
  final m = FontLoader('Montserrat');
  for (final w in ['Regular', 'Medium', 'SemiBold', 'Bold', 'ExtraBold']) {
    m.addFont(rootBundle.load('assets/fonts/Montserrat-$w.ttf'));
  }
  await m.load();
}

const _langs = ['ru', 'ky', 'uz', 'en', 'tr'];
const _wifi = PhoneAddress('wlan0', '192.168.1.50', PhoneAddressKind.wifi);
const _lan = PhoneAddress('eth0', '10.0.0.7', PhoneAddressKind.lan);

FuncModulesSnapshot _mods({required bool enabled, double? monthly = 150}) => FuncModulesSnapshot.parse({
  'plan': 'start',
  'items': [
    {'id': 'kassa_plus', 'enabled': enabled, 'monthly': monthly},
  ],
})!;

void main() {
  late AppDatabase db;
  late PhoneScannerHost host;
  var nowAt = DateTime.now();
  var addrs = <PhoneAddress>[_wifi];

  setUpAll(() async {
    TestWidgetsFlutterBinding.ensureInitialized();
    await _fonts();
  });
  setUp(() {
    db = AppDatabase(NativeDatabase.memory());
    nowAt = DateTime.now();
    addrs = [_wifi];
    host = PhoneScannerHost(
      store: MemoryKassaLinkStore(),
      clock: () => nowAt,
      addresses: () async => addrs,
      firstPort: 47870,
      lastPort: 47879,
      bindAddress: InternetAddress.loopbackIPv4,
      addressPoll: const Duration(hours: 1),
    );
    FuncModules.debugSet(null);
  });
  tearDown(() async {
    FuncModules.debugSet(null);
    await db.close();
  });

  Future<void> settle(WidgetTester t) async {
    await t.pump();
    for (var k = 0; k < 3; k++) {
      await t.runAsync(() => Future<void>.delayed(const Duration(milliseconds: 25)));
      await t.pump(const Duration(milliseconds: 100));
    }
  }

  Future<void> open(
    WidgetTester t, {
    String plan = 'standard',
    bool owner = true,
    Size size = const Size(1336, 751),
    double scale = 1.0,
    String lang = 'ru',
    FuncModulesSnapshot? modules,
  }) async {
    t.view.physicalSize = size * 2;
    t.view.devicePixelRatio = 2.0;
    t.view.display.size = size * 2;
    t.view.display.devicePixelRatio = 2.0;
    t.platformDispatcher.textScaleFactorTestValue = scale;
    addTearDown(() async {
      t.view.resetPhysicalSize();
      t.view.resetDevicePixelRatio();
      t.view.display.reset();
      t.platformDispatcher.clearTextScaleFactorTestValue();
      await t.runAsync(() async {
        await host.forgetAccount();
        host.dispose();
      });
    });
    FuncModules.debugSet(modules);
    // чтение сохранённого — в настоящем времени: будущее, созданное в «фальшивом» времени теста, не завершается внутри runAsync
    await t.runAsync(() => host.pairing.ensureLoaded());
    final router = GoRouter(
      initialLocation: '/phone-scanner',
      routes: [
        GoRoute(path: '/phone-scanner', builder: (_, _) => PhoneScannerScreen(host: host)),
        GoRoute(path: '/admin/marketplace', builder: (_, s) => Scaffold(body: Text('marketplace:${s.uri.queryParameters['module']}'))),
      ],
    );
    await t.pumpWidget(
      ProviderScope(
        overrides: [
          databaseProvider.overrideWithValue(db),
          apiProvider.overrideWithValue(_Api()),
          sessionProvider.overrideWith(owner ? _Owner.new : _Cashier.new),
          planInfoProvider.overrideWith(() => _Plan(plan)),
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

  /// Включить приём (режим кассы на экране, передний план, тариф открыт).
  Future<void> turnOn(WidgetTester t) async {
    await t.runAsync(() async {
      host.configure(shellActive: true, foreground: true, gateOpen: true, info: const PhoneLinkHostInfo(kassa: 'Магазин', company8: 'a1b2c3d4', shiftOpen: true));
      await host.setEnabled(true);
    });
    await settle(t);
  }

  Future<void> showQr(WidgetTester t) async {
    await t.runAsync(() => host.beginPairing());
    await settle(t);
  }

  /// Подключить телефон по настоящему окну сопряжения.
  Future<void> pairPhone(WidgetTester t, String id, String name) async {
    await t.runAsync(() async {
      if (!host.pairing.hasPending) host.pairing.beginPairing();
      await host.pairing.completePairing(id, name);
    });
    await settle(t);
  }

  void noOverlap(WidgetTester t, List<Key> keys) {
    final rects = [for (final k in keys) t.getRect(find.byKey(k))];
    for (var i = 0; i < rects.length; i++) {
      for (var j = i + 1; j < rects.length; j++) {
        final inter = rects[i].intersect(rects[j]);
        expect(inter.width > 0.5 && inter.height > 0.5, isFalse, reason: '${keys[i]} налезает на ${keys[j]}: ${rects[i]} / ${rects[j]}');
      }
    }
  }

  group('роль и тариф', () {
    testWidgets('кассиру подключение телефонов не открыто', (t) async {
      await open(t, owner: false);
      expect(find.textContaining('владелец и администратор'), findsOneWidget);
      expect(find.byKey(const Key('phoneScannerSwitch')), findsNothing);
    });

    testWidgets('«Старт»: модуль «Касса Плюс» не подключён — замок, цена с сервера, «Подключить» ведёт в Маркетплейс', (t) async {
      await open(t, plan: 'start', modules: _mods(enabled: false, monthly: 150));
      expect(find.byKey(const Key('phoneScannerLocked')), findsOneWidget);
      expect(find.textContaining('150'), findsOneWidget);
      expect(find.byKey(const Key('phoneScannerSwitch')), findsNothing);
      await t.tap(find.byKey(const Key('phoneScannerConnect')));
      await settle(t);
      expect(find.text('marketplace:kassa_plus'), findsOneWidget);
    });

    testWidgets('«Старт»: сервер цену не прислал — суммы нет, сказано «покажет Маркетплейс»', (t) async {
      await open(t, plan: 'start', modules: _mods(enabled: false, monthly: null));
      expect(find.textContaining('Маркетплейс'), findsWidgets);
      expect(find.textContaining('сом в месяц'), findsNothing);
    });

    testWidgets('«Старт» с подключённым модулем и «Стандарт» — экран открыт; нет ответа по модулям — тоже', (t) async {
      await open(t, plan: 'start', modules: _mods(enabled: true));
      expect(find.byKey(const Key('phoneScannerSwitch')), findsOneWidget);
    });

    testWidgets('нет ответа сервера по модулям на «Старте» — не закрываем', (t) async {
      await open(t, plan: 'start');
      expect(find.byKey(const Key('phoneScannerSwitch')), findsOneWidget);
      expect(find.byKey(const Key('phoneScannerLocked')), findsNothing);
    });
  });

  group('экран', () {
    testWidgets('по умолчанию выключено: «Показать QR» недоступен, телефонов нет, подсказка про одну сеть', (t) async {
      await open(t);
      expect(t.widget<Switch>(find.byKey(const Key('phoneScannerSwitch'))).value, isFalse);
      expect(t.widget<Text>(find.byKey(const Key('phoneScannerStateText'))).data, 'Выключено');
      expect(t.widget<FilledButton>(find.byKey(const Key('phoneScannerShowQr'))).onPressed, isNull);
      expect(find.byKey(const Key('phoneScannerEmpty')), findsOneWidget);
      expect(find.textContaining('в одной сети'), findsOneWidget);
    });

    testWidgets('включили в кассе без режима кассы на экране — «Ждёт», порт закрыт', (t) async {
      await open(t);
      await t.runAsync(() => host.setEnabled(true));
      await settle(t);
      expect(host.isRunning, isFalse);
      expect(t.widget<Text>(find.byKey(const Key('phoneScannerStateText'))).data, contains('Ждёт'));
    });

    testWidgets('переключатель включает приём: порт и адрес на экране; QR с обратным отсчётом; ключ текстом не показан', (t) async {
      await open(t);
      await t.tap(find.byKey(const Key('phoneScannerSwitch')));
      await settle(t); // цепочка включения начата в «фальшивом» времени теста — дать ей закончиться до настоящих сокетов
      expect(host.enabled, isTrue);
      // условия работы сообщает оболочка режима кассы
      await turnOn(t);
      expect(host.isRunning, isTrue);
      expect(t.widget<Text>(find.byKey(const Key('phoneScannerStateText'))).data, contains('Работает · порт ${host.port}'));
      expect(find.byKey(const Key('phoneScannerAddr')), findsOneWidget);
      expect(find.textContaining('192.168.1.50'), findsOneWidget);
      await t.tap(find.byKey(const Key('phoneScannerShowQr')));
      await settle(t);
      expect(find.byKey(const Key('phoneScannerQr')), findsOneWidget);
      expect(find.byType(QrImageView), findsOneWidget);
      final qr = host.qrData!;
      expect(qr, startsWith('nurmarket-link:v1?d='));
      expect(qr, contains('h=192.168.1.50'));
      final key = Uri.splitQueryString(qr.split('?')[1])['k']!;
      expect(find.textContaining(key), findsNothing, reason: 'ключ нигде не выведен текстом');
      expect(find.textContaining('Код действует ещё'), findsOneWidget);
    });

    testWidgets('два интерфейса (Wi-Fi и LAN): выбор адреса меняет QR', (t) async {
      addrs = [_wifi, _lan];
      await open(t);
      await turnOn(t);
      await showQr(t);
      expect(find.byKey(const Key('phoneScannerAddr_192.168.1.50')), findsOneWidget);
      await t.tap(find.byKey(const Key('phoneScannerAddr_10.0.0.7')));
      await settle(t);
      expect(host.qrData!, contains('h=10.0.0.7'));
    });

    testWidgets('нет сети — подсказка, QR не строится', (t) async {
      addrs = [];
      await open(t);
      await turnOn(t);
      await showQr(t);
      expect(find.byKey(const Key('phoneScannerNoNet')), findsOneWidget);
      expect(find.byKey(const Key('phoneScannerQr')), findsNothing);
    });

    testWidgets('телефон подключился: «подключён», окно закрыто, он в списке; «Отключить» — подтверждение и список пуст', (t) async {
      await open(t);
      await turnOn(t);
      await showQr(t);
      await pairPhone(t, 'ph-0000000000000001', 'Айбек');
      expect(find.byKey(const Key('phoneScannerQr')), findsNothing);
      expect(find.byKey(const Key('phoneScannerPaired')), findsOneWidget);
      expect(find.text('Айбек'), findsOneWidget);
      await t.tap(find.byKey(const Key('phoneScannerRevoke_0')));
      await settle(t);
      expect(find.text('Отключить телефон?'), findsOneWidget);
      await t.tap(find.widgetWithText(FilledButton, 'Отключить'));
      await settle(t);
      expect(find.text('Айбек'), findsNothing);
      expect(find.byKey(const Key('phoneScannerEmpty')), findsOneWidget);
      expect(host.pairing.standing('ph-0000000000000001').$1, isNot(equals(host.pairing.standing('нет-такого-телефона').$1)), reason: 'отключённый запомнен как revoked');
    });

    testWidgets('окно сопряжения истекло (5 минут) — «Код устарел», QR убран', (t) async {
      await open(t);
      await turnOn(t);
      await showQr(t);
      nowAt = nowAt.add(const Duration(minutes: 6));
      await t.pump(const Duration(seconds: 2));
      await settle(t);
      expect(find.byKey(const Key('phoneScannerQr')), findsNothing);
      expect(find.byKey(const Key('phoneScannerExpired')), findsOneWidget);
    });

    testWidgets('уход с экрана закрывает окно сопряжения', (t) async {
      await open(t);
      await turnOn(t);
      await showQr(t);
      expect(host.pairing.hasPending, isTrue);
      await t.pumpWidget(const SizedBox());
      await t.pump(const Duration(milliseconds: 50));
      expect(host.pairing.hasPending, isFalse);
    });

    testWidgets('«Отключить все» при нескольких телефонах', (t) async {
      await open(t);
      await turnOn(t);
      await pairPhone(t, 'ph-0000000000000001', 'Первый');
      await pairPhone(t, 'ph-0000000000000002', 'Второй');
      expect(find.byKey(const Key('phoneScannerRevokeAll')), findsOneWidget);
      await t.tap(find.byKey(const Key('phoneScannerRevokeAll')));
      await settle(t);
      await t.tap(find.widgetWithText(FilledButton, 'Отключить все'));
      await settle(t);
      expect(host.pairing.phones, isEmpty);
    });
  });

  group('раскладка: без переполнения и налезания', () {
    final sizes = <String, Size>{'1336x751': const Size(1336, 751), '1024x600': const Size(1024, 600), '360x780': const Size(360, 780), '780x360': const Size(780, 360)};
    final combos = <(String, String, double)>[
      for (final lang in _langs) for (final scale in [1.0, 1.3, 1.6]) ('1336x751', lang, scale),
      for (final lang in _langs) for (final scale in [1.0, 1.3, 1.6]) ('360x780', lang, scale),
      for (final lang in ['ru', 'ky']) ('1024x600', lang, 1.3),
      ('780x360', 'ru', 1.0),
      ('780x360', 'ky', 1.3),
    ];
    for (final (size, lang, scale) in combos) {
      testWidgets('$size, $lang, шрифт ×$scale: QR, два интерфейса, длинные имена телефонов', (t) async {
        addrs = [_wifi, _lan];
        await open(t, size: sizes[size]!, scale: scale, lang: lang);
        await turnOn(t);
        await pairPhone(t, 'ph-0000000000000001', 'Телефон кассира Айгерим Токтогулова с очень длинным названием модели');
        await pairPhone(t, 'ph-0000000000000002', 'Второй');
        await showQr(t);
        expect(t.takeException(), isNull);
        final wide = sizes[size]!.width >= 900;
        final sw = t.getRect(find.byKey(const Key('phoneScannerSwitch')));
        expect(sw.right, lessThanOrEqualTo(sizes[size]!.width + 0.5));
        expect(sw.height, greaterThanOrEqualTo(40));
        final keys = wide ? const [Key('phoneScannerLeft'), Key('phoneScannerRight')] : const [Key('phoneScannerState'), Key('phoneScannerPhones'), Key('phoneScannerPair')];
        if (wide) {
          noOverlap(t, keys);
          // всё главное видно без прокрутки: QR целиком на экране
          final qr = t.getRect(find.byKey(const Key('phoneScannerQr')));
          expect(qr.bottom, lessThanOrEqualTo(sizes[size]!.height + 0.5), reason: 'QR не помещается: $qr');
          expect(qr.right, lessThanOrEqualTo(sizes[size]!.width + 0.5));
        } else {
          await t.scrollUntilVisible(find.byKey(const Key('phoneScannerQr')), 200, scrollable: find.descendant(of: find.byKey(const Key('phoneScannerList')), matching: find.byType(Scrollable)).first);
          expect(t.takeException(), isNull);
        }
      });
    }
  });
}
