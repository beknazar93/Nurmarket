// 2026-12-13 (режим кассы для терминалов, пакет А): раскладка «каталог | чек» на 1336×751 dp (Sunmi T2 Mini), 1280×800, 1024×600 и 900×500 при 5 языках и крупном
// шрифте — без переполнения и налезания полей; переключатель режима (телефон — неактивен с подсказкой); выбор оболочки и мягкий возврат при сужении окна;
// разбор клавиш кассы; правило «экран годится».
import 'package:drift/drift.dart' show Value;
import 'package:drift/native.dart';
import 'package:flutter/material.dart';
import 'package:flutter/services.dart' show FontLoader, LogicalKeyboardKey, rootBundle;
import 'package:flutter_localizations/flutter_localizations.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:nurmarket/core/api/api_client.dart';
import 'package:nurmarket/core/api/session_store.dart';
import 'package:nurmarket/core/db/database.dart';
import 'package:nurmarket/core/providers.dart';
import 'package:nurmarket/core/theme/theme.dart';
import 'package:nurmarket/features/sale/cart.dart';
import 'package:nurmarket/features/shift/shift_repository.dart';
import 'package:nurmarket/features/simple/simple_shell.dart' show AdaptiveShell;
import 'package:nurmarket/features/terminal/terminal_hotkeys.dart';
import 'package:nurmarket/features/terminal/terminal_mode.dart';
import 'package:nurmarket/features/terminal/terminal_sale_screen.dart';
import 'package:nurmarket/features/terminal/terminal_shell.dart';
import 'package:nurmarket/l10n/app_localizations.dart';

class _Api extends ApiClient {
  _Api() : super(SessionStore());
  @override
  Future<dynamic> get(String path, {Map<String, dynamic>? query, Duration? timeout}) async {
    if (path == 'api/main/capabilities/') return <String, dynamic>{};
    throw ApiException('Нет связи с сервером.');
  }
}

Session _session({bool owner = true}) => Session(
  email: 'o@x.kg',
  access: 'a',
  refresh: 'r',
  userId: 'u',
  userName: 'Айгерим Токтогулова',
  role: owner ? 'owner' : 'cashier',
  isOwner: owner,
  companyName: 'Магазин «Нур» очень длинное название компании',
  cashboxId: 'b',
  cashboxName: 'Касса 1',
);

class _Owner extends SessionController {
  @override
  Session? build() => _session();
}

class _Cashier extends SessionController {
  @override
  Session? build() => _session(owner: false);
}

class _OpenShift extends ShiftController {
  @override
  ShiftState build() => const ShiftState(shift: ShiftInfo(id: 'sh1'));
}

class _ClosedShift extends ShiftController {
  @override
  ShiftState build() => const ShiftState();
}

class _TerminalOn extends TerminalModeController {
  @override
  bool build() => true;
}

Future<void> _fonts() async {
  final m = FontLoader('Montserrat');
  for (final w in ['Regular', 'Medium', 'SemiBold', 'Bold', 'ExtraBold']) {
    m.addFont(rootBundle.load('assets/fonts/Montserrat-$w.ttf'));
  }
  await m.load();
}

const _sizes = <String, Size>{'1336x751': Size(1336, 751), '1280x800': Size(1280, 800), '1024x600': Size(1024, 600), '900x500': Size(900, 500), '360x780': Size(360, 780), '780x360': Size(780, 360)};
const _langs = ['ru', 'ky', 'uz', 'en', 'tr'];

void main() {
  late AppDatabase db;
  setUpAll(() async {
    TestWidgetsFlutterBinding.ensureInitialized();
    await _fonts();
  });
  setUp(() async {
    db = AppDatabase(NativeDatabase.memory());
    await db.replaceProducts([
      for (var i = 0; i < 40; i++)
        ProductsCompanion.insert(
          id: 'p$i',
          name: 'Очень длинное название товара для проверки переноса строк №$i',
          price: const Value(1285),
          quantity: const Value(12),
          barcode: Value('48700011122${i.toString().padLeft(2, '0')}'),
          searchKey: Value('очень длинное название товара $i'),
        ),
    ]);
  });
  tearDown(() => db.close());

  Future<void> open(WidgetTester t, Widget home, Size size, double scale, String lang, {bool cart = true, bool owner = true, bool shiftOpen = true, bool terminalOn = true}) async {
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
    await t.pumpWidget(
      ProviderScope(
        overrides: [
          databaseProvider.overrideWithValue(db),
          apiProvider.overrideWithValue(_Api()),
          sessionProvider.overrideWith(owner ? _Owner.new : _Cashier.new),
          shiftProvider.overrideWith(shiftOpen ? _OpenShift.new : _ClosedShift.new),
          pendingCountProvider.overrideWith((ref) => Stream.value(3)),
          if (terminalOn) terminalModeProvider.overrideWith(_TerminalOn.new),
        ],
        child: MaterialApp(
          theme: buildTheme(dark: false),
          locale: Locale(lang),
          supportedLocales: AppLocalizations.supportedLocales,
          localizationsDelegates: const [AppLocalizations.delegate, GlobalMaterialLocalizations.delegate, GlobalWidgetsLocalizations.delegate, GlobalCupertinoLocalizations.delegate],
          home: home,
        ),
      ),
    );
    if (cart) {
      final c = ProviderScope.containerOf(t.element(find.byType(Scaffold).first));
      c.read(cartProvider.notifier).restore(
        Cart(lines: [
          CartLine(productId: 'p0', name: 'Очень длинное название товара для проверки переноса строк', price: 1285, qty: 2),
          CartLine(productId: 'p1', name: 'Второй товар', price: 85.5, qty: 12),
        ]),
      );
    }
    await t.pumpAndSettle();
    for (var k = 0; k < 4; k++) {
      await t.runAsync(() => Future<void>.delayed(const Duration(milliseconds: 20)));
      await t.pump(const Duration(milliseconds: 100));
    }
  }

  Future<void> close(WidgetTester t) async {
    await t.pumpWidget(const SizedBox());
    await t.pump(const Duration(seconds: 2));
  }

  Widget shell() => const TerminalShell(location: '/sale', child: TerminalSaleScreen());

  void noOverlap(WidgetTester t, List<Key> keys) {
    final rects = [for (final k in keys) t.getRect(find.byKey(k))];
    for (var i = 0; i < rects.length; i++) {
      for (var j = i + 1; j < rects.length; j++) {
        final inter = rects[i].intersect(rects[j]);
        expect(inter.width > 0.5 && inter.height > 0.5, isFalse, reason: '${keys[i]} налезает на ${keys[j]}: ${rects[i]} / ${rects[j]}');
      }
    }
  }

  group('Раскладка режима кассы: без переполнения и налезания', () {
    final combos = <(String, String, double)>[
      for (final lang in _langs) for (final scale in [1.0, 1.3, 1.5]) ('1336x751', lang, scale),
      for (final lang in ['ru', 'ky', 'uz']) ('1280x800', lang, 1.0),
      for (final lang in ['ru', 'ky']) for (final scale in [1.0, 1.3]) ('1024x600', lang, scale),
      ('900x500', 'ru', 1.0),
      ('900x500', 'ky', 1.3),
    ];
    for (final (size, lang, scale) in combos) {
      testWidgets('$size, $lang, шрифт ×$scale', (t) async {
        await open(t, shell(), _sizes[size]!, scale, lang);
        expect(t.takeException(), isNull);
        // каталог и чек рядом, чек 420–560 dp
        final w = t.getSize(find.byKey(const Key('terminalCheckColumn'))).width;
        expect(w, inInclusiveRange(420, 560));
        expect(find.textContaining('Очень длинное'), findsWidgets);
        // «Оплатить» ≥ 72 dp, итог ≥ 32 sp, оба видны на экране
        final pay = find.byKey(const Key('terminalPayBtn'));
        expect(t.getSize(pay).height, greaterThanOrEqualTo(72));
        expect(t.getRect(pay).bottom, lessThanOrEqualTo(_sizes[size]!.height + 0.5));
        expect(t.getRect(pay).right, lessThanOrEqualTo(_sizes[size]!.width + 0.5));
        final total = t.widget<Text>(find.byKey(const Key('terminalTotal')));
        expect(total.style!.fontSize, greaterThanOrEqualTo(32));
        // поля не налезают друг на друга
        noOverlap(t, const [Key('terminalTopBar'), Key('terminalCatalog'), Key('terminalCheckColumn')].where((k) => k != const Key('terminalTopBar')).toList());
        noOverlap(t, const [Key('terminalQuickCash'), Key('terminalQuickCard'), Key('terminalQuickMixed')]);
        noOverlap(t, const [Key('terminalQuickDebt'), Key('terminalQuickHold'), Key('terminalQuickClear')]);
        noOverlap(t, const [Key('terminalQuickCash'), Key('terminalQuickDebt'), Key('terminalPayBtn'), Key('terminalTotal')]);
        // экранная клавиатура не просится сама: фокуса в поле поиска нет
        expect(FocusManager.instance.primaryFocus?.context?.findAncestorStateOfType<EditableTextState>(), isNull);
        await close(t);
      });
    }

    testWidgets('смена закрыта: вместо плиток крупная кнопка «Открыть смену»', (t) async {
      await open(t, shell(), _sizes['1336x751']!, 1.0, 'ru', shiftOpen: false);
      expect(find.byKey(const Key('terminalOpenShift')), findsOneWidget);
      expect(find.byKey(const Key('terminalGrid')), findsNothing);
      expect(t.takeException(), isNull);
      await close(t);
    });

    testWidgets('пустой чек: «Оплатить» неактивна, быстрые кнопки тоже', (t) async {
      await open(t, shell(), _sizes['1336x751']!, 1.0, 'ru', cart: false);
      expect(t.widget<FilledButton>(find.byKey(const Key('terminalPayBtn'))).onPressed, isNull);
      expect(t.takeException(), isNull);
      await close(t);
    });

    testWidgets('фото на плитках по умолчанию выключены: плитка без картинки и ProductThumb', (t) async {
      await open(t, shell(), _sizes['1336x751']!, 1.0, 'ru', cart: false);
      expect(find.byType(TerminalTile), findsWidgets);
      expect(find.byType(ClipRRect).evaluate().where((e) => e.findAncestorWidgetOfExactType<TerminalTile>() != null), isEmpty);
      await close(t);
    });
  });

  group('Оболочка и переключатель', () {
    testWidgets('режим включён и экран годится: терминальная оболочка', (t) async {
      await open(t, const AdaptiveShell(location: '/sale', child: TerminalSaleScreen()), _sizes['1336x751']!, 1.0, 'ru');
      expect(find.byKey(const Key('terminalTopBar')), findsOneWidget);
      expect(find.byKey(const Key('terminalShift')), findsOneWidget);
      await close(t);
    });

    testWidgets('окно сузили: мягкий возврат к обычной оболочке, корзина на месте, короткая плашка', (t) async {
      await open(t, const AdaptiveShell(location: '/sale', child: Text('обычная продажа')), _sizes['1336x751']!, 1.0, 'ru');
      expect(find.byKey(const Key('terminalTopBar')), findsOneWidget);
      final c = ProviderScope.containerOf(t.element(find.byType(Scaffold).first));
      expect(c.read(cartProvider).lines.length, 2);
      t.view.physicalSize = _sizes['780x360']! * 2;
      t.view.display.size = _sizes['1336x751']! * 2; // дисплей тот же — сузилось только окно
      await t.pumpAndSettle();
      expect(find.byKey(const Key('terminalTopBar')), findsNothing);
      expect(find.text('Обычный вид: экран узкий'), findsOneWidget);
      expect(c.read(cartProvider).lines.length, 2, reason: 'корзина общая — не теряется');
      await close(t);
    });

    testWidgets('телефон: переключатель виден, но неактивен, с подсказкой', (t) async {
      await open(t, const Scaffold(body: TerminalModeTile()), _sizes['360x780']!, 1.0, 'ru', cart: false, terminalOn: false);
      expect(find.byKey(const Key('terminalModeHint')), findsOneWidget);
      expect(find.textContaining('9–10 дюймов'), findsOneWidget);
      expect(t.widget<Switch>(find.byKey(const Key('terminalModeSwitch'))).onChanged, isNull);
      await close(t);
    });

    testWidgets('терминал, владелец: переключатель активен; кассир — только смотрит', (t) async {
      await open(t, const Scaffold(body: TerminalModeTile()), _sizes['1336x751']!, 1.0, 'ru', cart: false, terminalOn: false);
      expect(t.widget<Switch>(find.byKey(const Key('terminalModeSwitch'))).onChanged, isNotNull);
      await close(t);
      await open(t, const Scaffold(body: TerminalModeTile()), _sizes['1336x751']!, 1.0, 'ru', cart: false, owner: false, terminalOn: false);
      expect(t.widget<Switch>(find.byKey(const Key('terminalModeSwitch'))).onChanged, isNull);
      expect(find.textContaining('владелец или администратор'), findsOneWidget);
      await close(t);
    });

    for (final lang in _langs) {
      testWidgets('переключатель: подписи на языке $lang без переполнения (телефон 360×780, шрифт ×1,5)', (t) async {
        await open(t, const Scaffold(body: TerminalModeTile()), _sizes['360x780']!, 1.5, lang, cart: false, terminalOn: false);
        expect(t.takeException(), isNull);
        await close(t);
      });
    }
  });

  group('Правило экрана', () {
    test('дисплей годится: короткая сторона ≥ 600 и длинная ≥ 900 dp', () {
      expect(TerminalScreenRule.displayFits(const Size(1336, 751)), isTrue);
      expect(TerminalScreenRule.displayFits(const Size(751, 1336)), isTrue);
      expect(TerminalScreenRule.displayFits(const Size(1024, 600)), isTrue);
      expect(TerminalScreenRule.displayFits(const Size(800, 1280)), isTrue);
      expect(TerminalScreenRule.displayFits(const Size(360, 780)), isFalse);
      expect(TerminalScreenRule.displayFits(const Size(600, 800)), isFalse);
      expect(TerminalScreenRule.displayFits(const Size(900, 599)), isFalse);
    });
    test('окно: альбом от 900 dp; узкое или портрет — обычная продажа', () {
      expect(TerminalScreenRule.windowFits(const Size(1336, 751)), isTrue);
      expect(TerminalScreenRule.windowFits(const Size(900, 500)), isTrue);
      expect(TerminalScreenRule.windowFits(const Size(899, 700)), isFalse);
      expect(TerminalScreenRule.windowFits(const Size(800, 1280)), isFalse);
      expect(TerminalScreenRule.windowFits(const Size(1000, 400)), isFalse);
    });
  });

  group('Клавиши кассы', () {
    DateTime t0 = DateTime(2026, 12, 13, 10);
    DateTime at(int ms) => t0.add(Duration(milliseconds: ms));
    test('код со сканера-клавиатуры: ≥ 4 знаков быстрее 80 мс и Enter → скан, не оплата', () {
      final d = TerminalKeyDecoder();
      var ms = 1000;
      for (final ch in '4870001112233'.split('')) {
        expect(d.feed(key: LogicalKeyboardKey.digit1, character: ch, now: at(ms)), isNull);
        ms += 10;
      }
      final r = d.feed(key: LogicalKeyboardKey.enter, now: at(ms + 10));
      expect(r?.scan, '4870001112233');
      expect(d.hardwareScannerSeen, isTrue);
    });
    test('одиночный Enter — оплата; Enter сразу после знака (сканер дописывает) — нет', () {
      final d = TerminalKeyDecoder();
      expect(d.feed(key: LogicalKeyboardKey.enter, now: at(1000))?.action, TerminalAction.pay);
      d.feed(key: LogicalKeyboardKey.digit1, character: '1', now: at(2000));
      expect(d.feed(key: LogicalKeyboardKey.enter, now: at(2050)), isNull);
    });
    test('в поле ввода Enter и цифры не трогаются; Ctrl+Enter — оплата из любого поля', () {
      final d = TerminalKeyDecoder();
      expect(d.feed(key: LogicalKeyboardKey.enter, inTextField: true, now: at(1000)), isNull);
      expect(d.feed(key: LogicalKeyboardKey.enter, ctrl: true, inTextField: true, now: at(2000))?.action, TerminalAction.pay);
    });
    test('Num +/−, Ctrl+F1, Ctrl+D, Ctrl+F, Esc — как в кассе ПК', () {
      final d = TerminalKeyDecoder();
      expect(d.feed(key: LogicalKeyboardKey.numpadAdd, now: at(1000))?.action, TerminalAction.plusOne);
      expect(d.feed(key: LogicalKeyboardKey.numpadSubtract, now: at(1500))?.action, TerminalAction.minusOne);
      expect(d.feed(key: LogicalKeyboardKey.f1, ctrl: true, now: at(2000))?.action, TerminalAction.clearCart);
      expect(d.feed(key: LogicalKeyboardKey.keyD, ctrl: true, now: at(2500))?.action, TerminalAction.discount);
      expect(d.feed(key: LogicalKeyboardKey.keyF, ctrl: true, now: at(3000))?.action, TerminalAction.focusSearch);
      expect(d.feed(key: LogicalKeyboardKey.escape, now: at(3500))?.action, TerminalAction.escape);
    });
  });
}
