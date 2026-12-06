// 2026-12-05 (владелец: «в телефоне увеличь скорость узнавания товара по виду!!»). Что проверяется: штрихкод со снимка и ИИ идут
// одновременно (товар по коду по-прежнему важнее ответа ИИ), список «по виду» отдаётся после первого ответа ИИ, а сверка с
// эталонами дописывается; при уверенном ответе второго запроса нет; ключ и правило доступа читаются один раз, даже если их
// просят одновременно; в продаже у ИИ не просят цену и единицу; тяжёлый снимок пересжимается без уменьшения.
// Замеры печатаются (ЗАМЕР …) — на ПК, не на телефоне; сроки ИИ в проверках путей подставные.
import 'dart:async';
import 'dart:convert';
import 'dart:io';
import 'dart:math';
import 'dart:typed_data';

import 'package:dio/dio.dart';
import 'package:drift/drift.dart' show Value;
import 'package:drift/native.dart';
import 'package:flutter/material.dart';
import 'package:flutter_localizations/flutter_localizations.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_secure_storage/flutter_secure_storage.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:image/image.dart' as img;
import 'package:nurmarket/core/ai/ai_access.dart';
import 'package:nurmarket/core/ai/ai_image.dart';
import 'package:nurmarket/core/ai/cam_aliases.dart';
import 'package:nurmarket/core/ai/product_refs.dart';
import 'package:nurmarket/core/ai/vision.dart';
import 'package:nurmarket/core/api/session_store.dart';
import 'package:nurmarket/core/catalog/catalog_matcher.dart';
import 'package:nurmarket/core/db/database.dart';
import 'package:nurmarket/core/providers.dart';
import 'package:nurmarket/core/theme/theme.dart';
import 'package:nurmarket/features/scan/code_lookup.dart';
import 'package:nurmarket/features/scan/smart_camera.dart';
import 'package:nurmarket/features/stock/stock_screens.dart';
import 'package:nurmarket/l10n/app_localizations.dart';

import 'admin_stock_fixes_test.dart' show FakeApi;

/// ИИ с подставными сроками: [read] — ответ о снимке, [check] — сверка с эталонами.
class _Vision extends VisionService {
  _Vision(super.api, super.db, {this.seen = const [], this.read = const Duration(seconds: 1), this.check = const Duration(seconds: 2), this.fail = false});
  final List<SeenItem> seen;
  final Duration read;
  final Duration check;
  final bool fail;
  int reads = 0;
  int checks = 0;
  CancelToken? used;

  @override
  Future<String?> key() async => 'k';

  @override
  Future<List<SeenItem>> recognize(Uint8List jpeg, {String mode = 'sale', String mime = 'image/jpeg'}) async {
    reads++;
    final t = used = cancelToken;
    final c = Completer<void>();
    final timer = Timer(read, () {
      if (!c.isCompleted) c.complete();
    });
    t?.whenCancel.then((_) {
      timer.cancel();
      if (!c.isCompleted) c.completeError(const VisionException('отменено'));
    });
    await c.future;
    if (fail) throw const VisionException('нейросеть вернула пустой ответ');
    return seen;
  }

  @override
  Future<List<(int, int)>> identify(Uint8List shot, List<(String name, List<Uint8List> pngs)> refs) async {
    checks++;
    await Future<void>.delayed(check);
    return const [(0, 1)];
  }
}

/// ИИ настоящий (ключ и правило доступа), облако — подставное и медленное.
class _Keys extends VisionService {
  _Keys(super.api, super.db);
  int cloud = 0;
  @override
  Future<Map<String, dynamic>?> cloudSecrets() async {
    cloud++;
    await Future<void>.delayed(const Duration(milliseconds: 30));
    return {'TelegramAiKey': 'AIza-test-1205'};
  }
}

class _Counting implements HttpClientAdapter {
  int calls = 0;
  @override
  Future<ResponseBody> fetch(RequestOptions options, Stream<Uint8List>? requestStream, Future<void>? cancelFuture) async {
    calls++;
    return ResponseBody.fromString('{}', 200);
  }

  @override
  void close({bool force = false}) {}
}

Uint8List _photo(int w, int h, {int quality = 95, int noise = 20}) {
  final rnd = Random(7);
  final im = img.Image(width: w, height: h);
  for (var y = 0; y < h; y++) {
    for (var x = 0; x < w; x++) {
      final line = (y ~/ 18).isEven && x % 7 < 3 ? -70 : 0;
      final v = (170 + 40 * sin(x / 90) + 15 * cos(y / 60) + rnd.nextInt(noise * 2 + 1) - noise + line).clamp(0, 255).toInt();
      im.setPixelRgb(x, y, v, (v - 8).clamp(0, 255), (v - 16).clamp(0, 255));
    }
  }
  return Uint8List.fromList(img.encodeJpg(im, quality: quality));
}

final _shot = Uint8List.fromList(const [0xFF, 0xD8, 0xFF, 0xD9]);

void main() {
  late AppDatabase db;
  late FakeApi api;
  final calls = <String>[];
  final reader = shotBarcodeReader;

  setUp(() {
    db = AppDatabase(NativeDatabase.memory());
    FlutterSecureStorage.setMockInitialValues({});
    VisionService.resetForTest();
    CamAliases.resetForTest();
    CodeLookup.clearCache(gap: Duration.zero);
    CatalogMatcher.buildInline = true;
    calls.clear();
    api = FakeApi((m, p, body, query) async {
      calls.add('$m $p');
      return p.contains('products/list') ? <String, dynamic>{'results': <dynamic>[]} : <String, dynamic>{};
    });
  });
  tearDown(() async {
    shotBarcodeReader = reader;
    CatalogMatcher.buildInline = false;
    ProductRefs.testDirectory = null;
    VisionService.resetForTest();
    await db.close();
  });

  Future<void> put(String id, String name, {String code = '', String? image}) => db.upsertProduct(
    ProductsCompanion.insert(id: id, name: name, barcode: Value(code.isEmpty ? null : code), quantity: const Value(5), imageUrl: Value(image), searchKey: Value('${name.toLowerCase()} $code')),
  );

  /// Разбор снимка на экране; время — по часам теста. Возвращает (список, через сколько мс).
  Future<({List<SeenMatch>? matches, int ms})> run(WidgetTester t, _Vision v, {void Function(Future<List<SeenMatch>>)? onRefine}) async {
    late BuildContext context;
    late WidgetRef ref;
    await t.pumpWidget(
      ProviderScope(
        overrides: [databaseProvider.overrideWithValue(db), apiProvider.overrideWithValue(api), visionProvider.overrideWithValue(v)],
        child: MaterialApp(
          theme: buildTheme(dark: false),
          locale: const Locale('ru'),
          supportedLocales: AppLocalizations.supportedLocales,
          localizationsDelegates: const [AppLocalizations.delegate, GlobalMaterialLocalizations.delegate, GlobalWidgetsLocalizations.delegate, GlobalCupertinoLocalizations.delegate],
          home: Scaffold(
            body: Consumer(
              builder: (c, r, _) {
                context = c;
                ref = r;
                return const SizedBox();
              },
            ),
          ),
        ),
      ),
    );
    List<SeenMatch>? got;
    var finished = false;
    Object? error;
    recognizeBytes(context, ref, _shot, 'sale', onRefine: onRefine).then(
      (m) {
        got = m;
        finished = true;
      },
      onError: (Object e) {
        error = e;
        finished = true;
      },
    );
    var ms = 0;
    while (!finished && ms < 30000) {
      await t.pump(const Duration(milliseconds: 50));
      ms += 50;
    }
    expect(error, isNull);
    expect(finished, isTrue);
    return (matches: got, ms: ms);
  }

  Future<void> settle(WidgetTester t) async {
    await t.pump(const Duration(seconds: 10));
    await t.pumpAndSettle();
  }

  group('штрихкод со снимка и ИИ — одновременно', () {
    testWidgets('код читается быстро и товар есть — запроса к ИИ нет, как и раньше', (t) async {
      await put('p1', 'Вода Бишкек 1 л', code: '4700000000011');
      shotBarcodeReader = (_) async => '4700000000011';
      final v = _Vision(api, db);
      final r = await run(t, v);
      expect(r.matches!.single.candidates.single.$1.id, 'p1');
      expect(v.reads, 0);
      await settle(t);
    });

    testWidgets('кода на снимке нет, читается 1,5 с: ИИ не ждёт (было бы 2,5 с)', (t) async {
      await put('p1', 'Вода Бишкек 1 л');
      shotBarcodeReader = (_) => Future.delayed(const Duration(milliseconds: 1500), () => null);
      final v = _Vision(api, db, seen: const [SeenItem(name: 'Вода Бишкек', size: '1 л')]);
      final r = await run(t, v);
      expect(r.matches!.single.candidates.first.$1.id, 'p1');
      // ignore: avoid_print
      print('ЗАМЕР путь «код 1,5 с + ИИ 1 с» (сроки подставные): было 2500 мс, стало ${r.ms} мс');
      expect(r.ms, lessThan(2000));
      await settle(t);
    });

    testWidgets('код прочитан позже форы — товар по коду, запрос к ИИ обрывается', (t) async {
      await put('p1', 'Вода Бишкек 1 л', code: '4700000000011');
      shotBarcodeReader = (_) => Future.delayed(const Duration(milliseconds: 900), () => '4700000000011');
      final v = _Vision(api, db, read: const Duration(seconds: 5));
      final r = await run(t, v);
      expect(r.matches!.single.candidates.single.$1.id, 'p1');
      expect(v.reads, 1);
      expect(v.used!.isCancelled, isTrue);
      expect(r.ms, lessThan(1500));
      expect(v.cancelToken, isNull, reason: 'чужой «стоп» не остаётся на сервисе');
      await settle(t);
    });

    testWidgets('ИИ ответил раньше, чем прочитан код, — всё равно товар по коду', (t) async {
      await put('p1', 'Вода Бишкек 1 л', code: '4700000000011');
      await put('p2', 'Молоко Ала-Тоо');
      shotBarcodeReader = (_) => Future.delayed(const Duration(milliseconds: 2000), () => '4700000000011');
      final v = _Vision(api, db, seen: const [SeenItem(name: 'Молоко Ала-Тоо')]);
      Future<List<SeenMatch>>? refined;
      final r = await run(t, v, onRefine: (f) => refined = f);
      expect(r.matches!.single.candidates.single.$1.id, 'p1');
      expect(refined, isNull);
      await settle(t);
    });

    testWidgets('ИИ не ответил, а код прочитан позже — товар по коду, без ошибки', (t) async {
      await put('p1', 'Вода Бишкек 1 л', code: '4700000000011');
      shotBarcodeReader = (_) => Future.delayed(const Duration(milliseconds: 2000), () => '4700000000011');
      final v = _Vision(api, db, fail: true);
      final r = await run(t, v);
      expect(r.matches!.single.candidates.single.$1.id, 'p1');
      await settle(t);
    });
  });

  group('сверка с эталонами', () {
    testWidgets('ответ ИИ уверенный и обученных нет — фото NurCRM не качаются, второго запроса нет', (t) async {
      await put('p1', 'Вода Бишкек 1 л', image: 'https://example.invalid/p1.jpg');
      shotBarcodeReader = (_) async => null;
      final v = _Vision(api, db, seen: const [SeenItem(name: 'Вода Бишкек', size: '1 л')]);
      final r = await run(t, v);
      expect(r.matches!.single.picked?.id, 'p1');
      expect(v.checks, 0);
      expect(calls.where((c) => c.contains('products/p1')), isEmpty);
      await settle(t);
    });

    testWidgets('есть обученный товар: список — сразу после ответа ИИ, «точное» дописывается', (t) async {
      await put('p1', 'Вода Бишкек 1 л');
      await put('p2', 'Вода Бишкек 0,5 л');
      final dir = await t.runAsync(() => Directory.systemTemp.createTemp('refs1205'));
      addTearDown(() => dir!.deleteSync(recursive: true));
      ProductRefs.testDirectory = dir;
      await t.runAsync(() async {
        await ProductRefs.save(db, 'p2', [_shot]);
        RefCache.forget('p2');
        await RefCache.local(db, 'p2');
      });
      shotBarcodeReader = (_) async => null;
      final v = _Vision(api, db, seen: const [SeenItem(name: 'Вода Бишкек', size: '1 л')], check: const Duration(seconds: 4));
      Future<List<SeenMatch>>? refined;
      final r = await run(t, v, onRefine: (f) => refined = f);
      expect(r.matches!.first.candidates.first.$1.id, 'p1');
      expect(refined, isNotNull);
      // ignore: avoid_print
      print('ЗАМЕР путь «ИИ 1 с + сверка 4 с» (сроки подставные), первый список: было 5000 мс, стало ${r.ms} мс');
      expect(r.ms, lessThan(1600));
      List<SeenMatch>? last;
      refined!.then((m) => last = m);
      // эталон прочитан с диска в настоящем времени — даём настоящему циклу провернуться между шагами часов теста
      for (var i = 0; i < 100 && last == null; i++) {
        await t.runAsync(() => Future<void>.delayed(const Duration(milliseconds: 5)));
        await t.pump(const Duration(milliseconds: 100));
      }
      expect(v.checks, 1);
      expect(last!.first.candidates.first.$1.id, 'p2');
      expect(last!.first.seen.name, startsWith('✓'));
      RefCache.forget('p2');
      await settle(t);
    });
  });

  testWidgets('склад, поиск по фото: список сразу, «сверяю…» и уточнённый список — в том же окне', (t) async {
    await put('p1', 'Вода Бишкек 1 л');
    await put('p2', 'Молоко Ала-Тоо');
    final p1 = (await db.productById('p1'))!, p2 = (await db.productById('p2'))!;
    final later = Completer<List<SeenMatch>>();
    await t.pumpWidget(
      ProviderScope(
        overrides: [databaseProvider.overrideWithValue(db), apiProvider.overrideWithValue(api)],
        child: MaterialApp(
          theme: buildTheme(dark: false),
          locale: const Locale('ru'),
          supportedLocales: AppLocalizations.supportedLocales,
          localizationsDelegates: const [AppLocalizations.delegate, GlobalMaterialLocalizations.delegate, GlobalWidgetsLocalizations.delegate, GlobalCupertinoLocalizations.delegate],
          home: Scaffold(
            body: StockScreen(
              debugPhotoSearch: () async => [
                SeenMatch(const SeenItem(name: 'Вода'), [(p1, 0.7)]),
              ],
              debugPhotoRefine: later.future,
            ),
          ),
        ),
      ),
    );
    await t.pumpAndSettle();
    await t.tap(find.byKey(const Key('stockPhotoBtn')));
    await t.pump(const Duration(seconds: 1));
    expect(find.byKey(const ValueKey('photoHit-p1')), findsOneWidget);
    expect(find.byKey(const Key('photoChecking')), findsOneWidget);
    expect(find.byKey(const ValueKey('photoHit-p2')), findsNothing);
    later.complete([
      SeenMatch(const SeenItem(name: '✓ Молоко'), [(p2, 1.0)]),
      SeenMatch(const SeenItem(name: 'Вода'), [(p1, 0.7)]),
    ]);
    await t.pumpAndSettle();
    expect(find.byKey(const Key('photoChecking')), findsNothing);
    expect(t.getTopLeft(find.byKey(const ValueKey('photoHit-p2'))).dy, lessThan(t.getTopLeft(find.byKey(const ValueKey('photoHit-p1'))).dy));
  });

  group('ключ и соединение', () {
    test('ключ и правило доступа просят одновременно — один запрос; после этого камера открывается без ожидания', () async {
      api.attach(const Session(email: 'a@b.kg', access: 'a', refresh: 'r', userId: 'u1', role: 'owner', isOwner: true));
      final v = _Keys(api, db);
      expect(v.readyNow, isFalse);
      final keys = await Future.wait([v.key(), v.key(), v.key()]);
      expect(keys.toSet(), {'AIza-test-1205'});
      expect(v.cloud, 1);
      expect(calls.where((c) => c.contains(AiAccessRepository.path)).length, 1);
      expect(v.readyNow, isTrue);
      // список ключей устарел — камеру всё равно открываем сразу, а перечитываем рядом
      VisionService.expireCacheForTest();
      expect(v.readyNow, isTrue);
      await v.key();
      expect(v.cloud, 2);
      VisionService.resetForTest();
      expect(v.readyNow, isFalse);
    });

    test('с подставным HTTP заранее соединение не открывается', () async {
      final adapter = _Counting();
      await VisionService(api, db, http: Dio()..httpClientAdapter = adapter).preconnect();
      expect(adapter.calls, 0);
    });

    test('в продаже у ИИ не просят цену и единицу; на полке и этикетках — как раньше', () {
      final sale = VisionService.photoSystemText('sale');
      expect(sale, isNot(contains('label_price')));
      expect(sale, isNot(contains('unit')));
      expect(sale, contains('{"name","name_ru","brand","size","barcode","count"}'));
      for (final mode in ['shelf', 'labels']) {
        expect(VisionService.photoSystemText(mode), contains('"count","label_price","unit"}'));
      }
      String answer(bool full) => jsonEncode([
        {'name': 'Fanta Orange', 'name_ru': 'Фанта апельсин', 'brand': 'Fanta', 'size': '1 л', 'barcode': '', 'count': 1, if (full) 'label_price': 0, if (full) 'unit': ''},
      ]);
      // ignore: avoid_print
      print('ЗАМЕР ответ ИИ на один товар «по виду»: было ${answer(true).length} знаков, стало ${answer(false).length}; запрос: было ${VisionService.photoSystemText('shelf').length}, стало ${sale.length}');
    });
  });

  test('снимок «по виду»: тяжёлый пересжимается без уменьшения, лёгкий уходит как есть, один раз на снимок', () async {
    final light = _photo(1280, 720, quality: 90, noise: 6);
    final heavy = _photo(1280, 720, quality: 97, noise: 34);
    expect(light.length, lessThan(shotRecompressAbove));
    expect(heavy.length, greaterThan(shotRecompressAbove));
    expect(identical(await shrinkShot(light), light), isTrue);
    final sw = Stopwatch()..start();
    final first = shrinkShot(heavy);
    expect(identical(shrinkShot(heavy), first), isTrue);
    final out = await first;
    sw.stop();
    expect(jpegSize(out), (1280, 720));
    expect(out.length, lessThan(heavy.length * 0.8));
    // ignore: avoid_print
    print('ЗАМЕР тяжёлый снимок 1280×720: было ${heavy.length ~/ 1024} КБ (base64 ${base64Encode(heavy).length ~/ 1024} КБ), '
        'стало ${out.length ~/ 1024} КБ (base64 ${base64Encode(out).length ~/ 1024} КБ), пересжатие ${sw.elapsedMilliseconds} мс (в изоляте)');
  });

  test('каталог 15 000 товаров: индекс строится заранее, сверка 3 товаров кадра', () async {
    CatalogMatcher.buildInline = false;
    const kinds = ['Вода', 'Сок', 'Молоко', 'Чай', 'Печенье', 'Шоколад', 'Кофе', 'Йогурт', 'Колбаса', 'Сыр', 'Масло', 'Макароны', 'Конфеты', 'Чипсы', 'Напиток'];
    const tastes = ['клубника', 'апельсин', 'яблоко', 'классический', 'лимон', 'персик', 'ваниль', 'шоколадный', 'сливочный', 'острый'];
    const sizes = ['0,5 л', '1 л', '2 л', '100 г', '250 г', '900 мл', '450 г', ''];
    String brand(int i) => '${const ['Ала', 'Бай', 'Нур', 'Тян', 'Ак', 'Жаз', 'Эл', 'Кут'][i % 8]}${const ['тоо', 'суу', 'бек', 'шань', 'жол', 'тал', 'дан', 'мырза'][(i ~/ 8) % 8]}${(i ~/ 64) % 40}';
    await db.productCount();
    await db.replaceProducts([
      for (var i = 0; i < 15000; i++)
        ProductsCompanion.insert(id: 'p$i', name: '${kinds[i % 15]} ${brand(i)} ${tastes[(i ~/ 15) % 10]} ${sizes[(i ~/ 7) % 8]}', searchKey: const Value('')),
    ]);
    final vision = VisionService(api, db);
    const items = [
      SeenItem(name: 'Сок апельсин', nameRu: 'Сок апельсиновый', brand: 'Нурбек3', size: '1 л'),
      SeenItem(name: 'Milk', nameRu: 'Молоко сливочный', brand: 'Алатоо0', size: '1 л'),
      SeenItem(name: 'Печенье ваниль', brand: 'Тянжол5', size: '250 г'),
    ];
    final build = Stopwatch()..start();
    await CatalogMatcher.warm(db);
    build.stop();
    final cold = Stopwatch()..start();
    final first = await vision.match(items);
    cold.stop();
    final warm = Stopwatch()..start();
    for (var i = 0; i < 5; i++) {
      await vision.match(items);
    }
    warm.stop();
    expect(first.length, 3);
    expect(first.first.candidates, isNotEmpty);
    // ignore: avoid_print
    print('ЗАМЕР каталог 15 000: построение индекса ${build.elapsedMilliseconds} мс (раньше — после ответа ИИ, теперь — пока открыта камера), '
        'сверка 3 товаров: первая ${cold.elapsedMilliseconds} мс, далее ${(warm.elapsedMilliseconds / 5).round()} мс');
  }, timeout: const Timeout(Duration(minutes: 3)));
}
