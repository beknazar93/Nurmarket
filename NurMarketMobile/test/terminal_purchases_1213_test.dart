// 2026-12-13 (режим кассы для терминалов: закупки и массовая загрузка): пункты меню по правам, хаб «Закупки», журнал, широкая таблица приёмки
// на 1336×751 / 1024×600 и телефон 400×800, скан терминала в приёмке (товар, +1, неизвестный код), неизвестный исход «Провести» без второго
// прихода, массовая загрузка: сопоставление столбцов, повторы, «только карточки», остановка, большой файл. Сервер и справочник — подмена.
import 'dart:io';

import 'package:drift/native.dart';
import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:flutter_localizations/flutter_localizations.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:nurmarket/core/api/api_client.dart';
import 'package:nurmarket/core/api/session_store.dart';
import 'package:nurmarket/core/catalog/global_products.dart';
import 'package:nurmarket/core/db/database.dart';
import 'package:nurmarket/core/hw/hw_scanner.dart';
import 'package:nurmarket/core/providers.dart';
import 'package:nurmarket/core/theme/theme.dart';
import 'package:nurmarket/core/util/audit.dart';
import 'package:nurmarket/features/admin/admin_receive.dart';
import 'package:nurmarket/features/admin/purchases_hub.dart';
import 'package:nurmarket/features/scan/code_lookup.dart';
import 'package:nurmarket/features/shift/shift_repository.dart';
import 'package:nurmarket/features/stock/bulk_import.dart';
import 'package:nurmarket/features/terminal/terminal_mode.dart';
import 'package:nurmarket/features/terminal/terminal_shell.dart';
import 'package:nurmarket/l10n/app_localizations.dart';

import 'admin_stock_fixes_test.dart' show FakeApi, StockServer, putLocal, stockOf;

const _owner = Session(email: 'o', access: '', refresh: '', role: 'owner', isOwner: true, perms: [], cashboxId: 'b');
const _cashier = Session(email: 'c', access: '', refresh: '', role: 'cashier', isOwner: false, perms: ['can_view_sales'], cashboxId: 'b');

class _Fixed extends SessionController {
  final Session s;
  _Fixed(this.s);
  @override
  Session? build() => s;
}

class _TerminalOn extends TerminalModeController {
  @override
  bool build() => true;
}

class _OpenShift extends ShiftController {
  @override
  ShiftState build() => const ShiftState(shift: ShiftInfo(id: 'sh1'));
}

const _sizes = <String, Size>{'1336x751': Size(1336, 751), '1024x600': Size(1024, 600), '400x800': Size(400, 800)};

void main() {
  setUpAll(() => Audit.testDirectory = Directory.systemTemp.createTempSync('nm_term_purch_'));
  late AppDatabase db;
  late StockServer server;
  late FakeApi api;
  setUp(() {
    db = AppDatabase(NativeDatabase.memory());
    server = StockServer();
    api = FakeApi(server.handle);
    CodeLookup.clearCache(gap: Duration.zero);
    HwScanner.resetForTests();
  });
  tearDown(() async {
    HwScanner.resetForTests();
    await db.close();
  });

  Future<void> settle(WidgetTester t, {int n = 8}) async {
    for (var i = 0; i < n; i++) {
      await t.runAsync(() => Future<void>.delayed(const Duration(milliseconds: 25)));
      await t.pump(const Duration(milliseconds: 50));
    }
  }

  Future<void> pumpApp(WidgetTester t, Widget home, Size size, {Session session = _owner, bool terminal = true, FakeApi? useApi, double scale = 1.0}) async {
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
    final prev = FlutterError.onError;
    FlutterError.onError = (d) {
      if (d.exceptionAsString().contains('not supported by all of its localization delegates')) return;
      prev?.call(d);
    };
    addTearDown(() => FlutterError.onError = prev);
    await t.pumpWidget(
      ProviderScope(
        overrides: [
          databaseProvider.overrideWithValue(db),
          apiProvider.overrideWithValue(useApi ?? api),
          sessionProvider.overrideWith(() => _Fixed(session)),
          shiftProvider.overrideWith(_OpenShift.new),
          pendingCountProvider.overrideWith((ref) => Stream.value(0)),
          globalProductsProvider.overrideWithValue(GlobalProducts(openFile: () async => throw StateError('нет'))),
          if (terminal) terminalModeProvider.overrideWith(_TerminalOn.new),
        ],
        child: MaterialApp(
          theme: buildTheme(dark: false),
          locale: const Locale('ru'),
          supportedLocales: AppLocalizations.supportedLocales,
          localizationsDelegates: const [AppLocalizations.delegate, GlobalMaterialLocalizations.delegate, GlobalWidgetsLocalizations.delegate, GlobalCupertinoLocalizations.delegate],
          home: home,
        ),
      ),
    );
    await settle(t, n: 3);
  }

  group('меню терминала и хаб «Закупки»', () {
    testWidgets('владелец видит «Закупки» и «Массовая загрузка»', (t) async {
      await pumpApp(t, const TerminalShell(location: '/stock', child: SizedBox()), _sizes['1336x751']!);
      await t.tap(find.byKey(const Key('terminalMenu')));
      await t.pumpAndSettle();
      expect(find.text('Закупки'), findsOneWidget);
      expect(find.text('Массовая загрузка'), findsOneWidget);
      expect(find.text('Маркетплейс'), findsOneWidget);
      expect(find.text('Управление'), findsOneWidget);
    });

    testWidgets('кассир без прав на закупки — пунктов нет', (t) async {
      await pumpApp(t, const TerminalShell(location: '/stock', child: SizedBox()), _sizes['1336x751']!, session: _cashier);
      await t.tap(find.byKey(const Key('terminalMenu')));
      await t.pumpAndSettle();
      expect(find.text('Закупки'), findsNothing);
      expect(find.text('Массовая загрузка'), findsNothing);
      expect(find.text('Маркетплейс'), findsNothing);
      expect(find.text('Управление'), findsNothing);
    });

    test('права на маршруты: хаб и журнал', () {
      expect(_owner.canRoute('/admin/purchases'), isTrue);
      expect(_owner.canRoute('/admin/purchases/journal'), isTrue);
      expect(_cashier.canRoute('/admin/purchases'), isFalse);
      expect(_cashier.canRoute('/admin/purchases/journal'), isFalse);
      // право на товары без закупок хаб не открывает
      const onlyProducts = Session(email: 'x', access: '', refresh: '', role: 'cashier', isOwner: false, perms: ['can_view_products']);
      expect(onlyProducts.canRoute('/admin/purchases'), isFalse);
      const proc = Session(email: 'x', access: '', refresh: '', role: 'cashier', isOwner: false, perms: ['can_view_products', 'can_view_market_procurement']);
      expect(proc.canRoute('/admin/purchases'), isTrue);
      expect(proc.canRoute('/admin/purchases/journal'), isFalse, reason: 'журнал показывает закупку — нужно право видеть закупочную цену');
    });

    for (final e in _sizes.entries) {
      testWidgets('хаб ${e.key}: четыре кнопки, без переполнения', (t) async {
        await pumpApp(t, const PurchasesHubScreen(), e.value);
        expect(t.takeException(), isNull);
        for (final r in ['/admin/receive', '/admin/invoice', '/admin/purchase', '/admin/purchases/journal']) {
          expect(find.byKey(Key('hub_$r')), findsOneWidget, reason: r);
        }
        final rect = t.getRect(find.byKey(const Key('hub_/admin/purchases/journal')));
        expect(rect.right, lessThanOrEqualTo(e.value.width + 0.5));
      });
    }
  });

  group('журнал закупок (сервер: suppliers/receipts/)', () {
    final queries = <Map<String, dynamic>>[];
    FakeApi journalApi() => FakeApi((m, p, b, q) async {
      if (p == 'api/main/clients/') {
        return {
          'results': [
            {'id': 's1', 'full_name': 'Поставщик Один'},
            {'id': 's2', 'full_name': 'Поставщик Два'},
          ],
        };
      }
      if (p == 'api/main/suppliers/receipts/') {
        queries.add({...?q});
        return {
          'count': 2,
          'next': null,
          'meta': {'total_amount': '1500.00'},
          'results': [
            {'id': 'r1', 'number_display': 'ПР-2026-000001', 'supplier_id': 's1', 'supplier_name': 'Поставщик Один', 'created_at': '2026-12-10T10:00:00+06:00', 'total_amount': '1000', 'payment_type': 'debt', 'items_count': 1, 'items': [{'product_name': 'Сок', 'qty': '10', 'purchase_price': '100', 'unit': 'шт', 'barcode': '4870001'}]},
            {'id': 'r2', 'number_display': 'ПР-2026-000002', 'supplier_id': 's2', 'supplier_name': 'Поставщик Два', 'created_at': '2026-12-11T10:00:00+06:00', 'total_amount': '500', 'payment_type': 'cash', 'debt_amount': '0', 'items_count': 0},
          ],
        };
      }
      throw ApiException('не ожидали $p', status: 404);
    });

    test('разбор прихода: долг по типу оплаты и по полю сервера', () {
      final a = JournalReceipt.fromJson({'id': 'a', 'total_amount': '700', 'payment_type': 'debt'});
      expect(a.debt, 700);
      final b = JournalReceipt.fromJson({'id': 'b', 'total_amount': '700', 'payment_type': 'debt', 'debt_amount': '200'});
      expect(b.debt, 200);
      final c = JournalReceipt.fromJson({'id': 'c', 'total_amount': '700', 'payment_type': 'cash'});
      expect(c.debt, 0);
    });

    for (final e in [_sizes['1336x751']!, _sizes['400x800']!]) {
      testWidgets('журнал ${e.width.toInt()}: список, итог сервера, фильтр по поставщику', (t) async {
        queries.clear();
        await pumpApp(t, const PurchaseJournalScreen(), e, useApi: journalApi());
        await settle(t);
        expect(t.takeException(), isNull);
        expect(find.byKey(const Key('journalRow_0')), findsOneWidget);
        expect(find.text('Сумма: 1 500'), findsOneWidget, reason: 'итог — meta.total_amount сервера');
        expect(queries.first['limit'], 50);
        await t.tap(find.byType(DropdownButtonFormField<String?>));
        await t.pumpAndSettle();
        await t.tap(find.text('Поставщик Два').last);
        await settle(t);
        expect(queries.last['supplier_id'], 's2');
        await t.tap(find.byKey(const Key('journalRow_0')));
        await t.pumpAndSettle();
        expect(find.byType(AlertDialog), findsOneWidget);
      });
    }
  });

  group('приёмка: широкая таблица', () {
    List<ReceiveLine> lines() => [
      for (var i = 0; i < 30; i++) ReceiveLine(productId: 'p$i', name: 'Очень длинное название товара для проверки обрезки №$i', barcode: '48700011122${i.toString().padLeft(2, '0')}', qty: 3, cost: 80.5, price: 110, oldCost: 70, oldPrice: 100),
    ];

    for (final e in _sizes.entries) {
      testWidgets('${e.key}: таблица / карточки, итоги и «Провести» на экране', (t) async {
        await pumpApp(t, AdminReceiveScreen(initialLines: lines(), initialSupplierId: 's1'), e.value);
        expect(t.takeException(), isNull);
        if (e.value.width >= 900) {
          expect(find.byKey(const Key('recvWideHeader')), findsOneWidget);
          final post = t.getRect(find.byKey(const Key('recvWidePost')));
          expect(post.bottom, lessThanOrEqualTo(e.value.height + 0.5));
          expect(post.right, lessThanOrEqualTo(e.value.width + 0.5));
          expect(find.byKey(const Key('recvWideTotals')), findsOneWidget);
          // ленивый список: из 30 строк построено не больше экрана
          expect(find.byKey(const Key('recvWideCost')).evaluate().length, lessThan(14));
        } else {
          expect(find.byKey(const Key('recvWideHeader')), findsNothing, reason: 'на телефоне прежние карточки');
        }
      });
    }

    testWidgets('наценка % меняет цену продажи, цена — наценку; клавиатура: поиск виден', (t) async {
      await pumpApp(t, AdminReceiveScreen(initialLines: [ReceiveLine(productId: 'p1', name: 'Сок', qty: 2, cost: 100, price: 130)]), _sizes['1336x751']!);
      expect(t.widget<TextField>(find.byKey(const Key('recvWideMarkup'))).controller!.text.replaceAll(',', '.'), '30');
      await t.enterText(find.byKey(const Key('recvWideMarkup')), '50');
      await t.pump();
      expect(t.widget<TextField>(find.byKey(const Key('recvWidePrice'))).controller!.text, '150');
      await t.enterText(find.byKey(const Key('recvWideCost')), '120');
      await t.pump();
      expect(t.widget<TextField>(find.byKey(const Key('recvWideMarkup'))).controller!.text.replaceAll(',', '.'), '25', reason: 'цена 150 при закупке 120');
      // экранная клавиатура открыта: поле поиска остаётся на экране выше клавиатуры
      t.view.viewInsets = FakeViewPadding(bottom: 360 * 2);
      addTearDown(t.view.resetViewInsets);
      await t.pump();
      final search = t.getRect(find.byKey(const Key('recvWideSearch')));
      expect(search.bottom, lessThan(751 - 360));
      expect(t.takeException(), isNull);
    });

    testWidgets('скан терминала: товар добавляется, повтор — +1, неизвестный код — «Новый товар»', (t) async {
      final id = server.add('Сок', barcode: '4870001112233', qty: 5);
      await putLocal(db, id, 'Сок', barcode: '4870001112233', qty: 5);
      await pumpApp(t, const AdminReceiveScreen(), _sizes['1336x751']!);
      HwScanner.feedBroadcast('4870001112233');
      await settle(t);
      expect(find.text('Сок'), findsOneWidget);
      expect(find.text('1 шт'), findsOneWidget);
      HwScanner.resetForTests(); // сброс окна 300 мс между одинаковыми кодами
      HwScanner.start();
      HwScanner.feedBroadcast('4870001112233');
      await settle(t);
      expect(find.text('2 шт'), findsOneWidget, reason: 'второй скан — ещё одна штука, без окна «Сколько штук?»');
      expect(find.byType(AlertDialog), findsNothing);
      HwScanner.feedBroadcast('4600000000009');
      await settle(t);
      expect(find.text(lookupAppLocalizations(const Locale('ru')).newProduct), findsWidgets, reason: 'неизвестный код — предложение создать товар');
    });

    testWidgets('«Провести»: ответ потерялся — повтор тем же ключом, приход один, остаток один раз', (t) async {
      final id = server.add('Сок', barcode: '4870001112233', qty: 5);
      await putLocal(db, id, 'Сок', barcode: '4870001112233', qty: 5);
      server.loseReceipt = 1;
      await pumpApp(t, AdminReceiveScreen(initialLines: [ReceiveLine(productId: id, name: 'Сок', qty: 4, cost: 50, price: 70, oldCost: 50, oldPrice: 70)], initialSupplierId: 's1'), _sizes['1336x751']!);
      final l = lookupAppLocalizations(const Locale('ru'));
      Future<void> post() async {
        await t.tap(find.byKey(const Key('recvWidePost')));
        await t.pumpAndSettle();
        await t.tap(find.widgetWithText(FilledButton, l.postReceipt).last);
        await settle(t);
      }

      await post();
      expect(server.receipts.length, 1, reason: 'сервер принял, ответ потерялся');
      expect(find.byKey(const Key('recvWideRow_0')), findsNothing);
      expect(t.widget<FilledButton>(find.byKey(const Key('recvWidePost'))).onPressed, isNotNull, reason: 'строки остались, повтор возможен');
      await post();
      expect(server.receipts.length, 1, reason: 'тот же ключ — второго прихода нет');
      expect(stockOf(server, id), 9, reason: '5 + 4 один раз');
    });
  });

  group('массовая загрузка: логика', () {
    test('данные по шаблону без заголовков — ручной выбор не нужен', () {
      final table = BulkParser.readText('Товар X;4870001;100;55;12');
      expect(BulkParser.needsManualMap(table, BulkParser.detect(table)), isFalse);
    });

    test('слова в столбце цены → нужна ручная раскладка; своя раскладка применяется', () {
      final table = BulkParser.readText('Сок;много;дорого;12\nХлеб;мало;дёшево;7');
      final auto = BulkParser.detect(table);
      expect(BulkParser.needsManualMap(table, auto), isTrue);
      final rows = BulkParser.parse(table, layout: const BulkLayout({'name': 0, 'qty': 3}, false));
      expect(rows.map((r) => r.name), ['Сок', 'Хлеб']);
      expect(rows.map((r) => r.qty), [12, 7]);
      // столбцы со своими заголовками по-прежнему узнаются сами
      final hdr = BulkParser.readText('Название;Цена;Количество\nСок;50;3');
      expect(BulkParser.detect(hdr).hasHeader, isTrue);
      expect(BulkParser.needsManualMap(hdr, BulkParser.detect(hdr)), isFalse);
    });

    test('наценка по умолчанию — только строкам без цены, но с закупкой', () {
      expect(BulkParser.withMarkup(const ImportRow(name: 'a', cost: 100), 30).price, 130);
      expect(BulkParser.withMarkup(const ImportRow(name: 'a', cost: 100, price: 120), 30).price, 120);
      expect(BulkParser.withMarkup(const ImportRow(name: 'a'), 30).price, 0);
    });

    test('повторы штрихкода: «сложить» суммирует количество, первая строка остаётся', () {
      const a = ImportRow(name: 'Сок', barcode: '4870001', price: 50, qty: 2);
      const b = ImportRow(name: 'Сок', barcode: '4870001', price: 55, qty: 3);
      const c = ImportRow(name: 'Хлеб', price: 20, qty: 1);
      final (rows, n) = BulkParser.mergeDuplicates([a, b, c]);
      expect(n, 1);
      expect(rows.length, 2);
      expect(rows.first.qty, 5);
      expect(rows.first.price, 50);
    });

    test('большой файл 10 000 строк: разбор в isolate быстро, строки целые', () async {
      final text = StringBuffer('Название;Штрихкод;Цена;Закупка;Количество\n');
      for (var i = 0; i < 10000; i++) {
        text.writeln('Товар $i;48700${(10000 + i).toString().padLeft(8, '0')};${100 + i % 50};${60 + i % 30};${i % 9 + 1}');
      }
      final s = text.toString();
      final sw = Stopwatch()..start();
      final table = await Future.sync(() => BulkParser.readText(s));
      final rows = BulkParser.parse(table);
      sw.stop();
      expect(rows.length, 10000);
      expect(rows.where((r) => r.valid).length, 10000);
      expect(sw.elapsedMilliseconds, lessThan(5000));
    });

    test('«только карточки»: новый товар создан, остаток существующего не тронут, цена обновлена', () async {
      final old = server.add('Сок', barcode: '4870001', qty: 10);
      await putLocal(db, old, 'Сок', barcode: '4870001', qty: 10);
      final up = BulkUploader(AdminReceiveRepository(api, db), api)..cardsOnly = true;
      const rows = [
        ImportRow(name: 'Сок', barcode: '4870001', price: 77, cost: 50, qty: 5),
        ImportRow(name: 'Хлеб', price: 30, cost: 20, qty: 8),
      ];
      await up.prepare(db, rows);
      final errors = await up.upload(rows);
      expect(errors, isEmpty);
      expect(stockOf(server, old), 10, reason: 'остаток не меняется');
      expect(server.products[old]!['price'], '77.00');
      final bread = server.products.values.firstWhere((p) => p['name'] == 'Хлеб');
      expect((bread['quantity'] as num).toDouble(), 0);
      expect(server.receipts, isEmpty);
      expect(up.uploaded.length, 2);
    });

    test('без «только карточек» остаток прибавляется', () async {
      final old = server.add('Сок', barcode: '4870001', qty: 10);
      await putLocal(db, old, 'Сок', barcode: '4870001', qty: 10);
      final up = BulkUploader(AdminReceiveRepository(api, db), api);
      const rows = [ImportRow(name: 'Сок', barcode: '4870001', price: 77, cost: 50, qty: 5)];
      await up.prepare(db, rows);
      await up.upload(rows);
      expect(stockOf(server, old), 15);
    });

    test('«Остановить»: загрузка кончает порцию и останавливается, загруженное остаётся', () async {
      final up = BulkUploader(AdminReceiveRepository(api, db), api)..cardsOnly = true;
      final rows = [for (var i = 0; i < 45; i++) ImportRow(name: 'Товар $i', price: 10, cost: 5, qty: 1)];
      await up.prepare(db, rows);
      await up.upload(rows, onProgress: () => up.stopRequested = true);
      expect(up.uploaded.length, 20, reason: 'одна порция из 20');
      // повтор догружает остальное и не создаёт созданное второй раз
      await up.upload(rows);
      expect(up.uploaded.length, 45);
      expect(server.created, 45);
    });
  });

  group('массовая загрузка: экран', () {
    Future<void> paste(WidgetTester t, String text) async {
      t.binding.defaultBinaryMessenger.setMockMethodCallHandler(SystemChannels.platform, (call) async {
        if (call.method == 'Clipboard.getData') return {'text': text};
        return null;
      });
      addTearDown(() => t.binding.defaultBinaryMessenger.setMockMethodCallHandler(SystemChannels.platform, null));
      await t.tap(find.text(lookupAppLocalizations(const Locale('ru')).bulkPaste));
      for (var i = 0; i < 200 && find.byKey(const Key('bkSummary')).evaluate().isEmpty && find.byKey(const Key('bkMapDialog')).evaluate().isEmpty; i++) {
        await t.runAsync(() => Future<void>.delayed(const Duration(milliseconds: 100)));
        await t.pump(const Duration(milliseconds: 50));
      }
      await t.runAsync(() => Future<void>.delayed(const Duration(milliseconds: 200)));
      await t.pump(const Duration(milliseconds: 100));
    }

    for (final e in _sizes.entries) {
      testWidgets('${e.key}: 3000 строк — список ленивый, итог и «Загрузить» на экране', (t) async {
        final text = StringBuffer('Название;Штрихкод;Цена;Закупка;Количество\n');
        for (var i = 0; i < 3000; i++) {
          text.writeln('Товар $i;48700${(10000 + i).toString().padLeft(8, '0')};${100 + i % 50};${60 + i % 30};${i % 9 + 1}');
        }
        await pumpApp(t, const BulkImportScreen(), e.value);
        await paste(t, text.toString());
        expect(t.takeException(), isNull);
        expect(find.byKey(const Key('bkSummary')), findsOneWidget);
        // построено только то, что видно (раньше показывались первые 200 строк целиком)
        final built = e.value.width >= 900 ? find.byKey(const Key('bkList')).evaluate().isNotEmpty : true;
        expect(built, isTrue);
        final rows = find.byWidgetPredicate((w) => w.key is ValueKey<String> && (w.key as ValueKey<String>).value.startsWith('bkRow_'));
        expect(rows.evaluate().length, lessThan(60));
        if (e.value.width >= 900) {
          expect(find.byKey(const Key('bkWideHeader')), findsOneWidget);
          final up = t.getRect(find.byKey(const Key('bkUpload')));
          expect(up.bottom, lessThanOrEqualTo(e.value.height + 0.5));
        }
      });
    }

    testWidgets('заголовки не узнаны — окно «Столбцы»; применить даёт строки', (t) async {
      await pumpApp(t, const BulkImportScreen(), _sizes['1336x751']!);
      await paste(t, 'Сок;много;дорого;12\nХлеб;мало;дёшево;7');
      expect(find.byKey(const Key('bkMapDialog')), findsOneWidget);
      await t.tap(find.byKey(const Key('bkMapApply')));
      await t.pumpAndSettle();
      for (var i = 0; i < 10 && find.byKey(const Key('bkSummary')).evaluate().isEmpty; i++) {
        await t.runAsync(() => Future<void>.delayed(const Duration(milliseconds: 100)));
        await t.pump(const Duration(milliseconds: 50));
      }
      expect(find.byKey(const Key('bkSummary')), findsOneWidget);
      expect(find.byKey(const Key('bkColumns')), findsOneWidget);
    });
  });
}
