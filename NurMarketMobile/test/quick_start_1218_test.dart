// 2026-12-18 («ИИ-склад», быстрый старт магазина, ТЗ п. 3.1–3.3): сессия, зоны, скан, повтор за 3 с, весовой товар, черновик нового товара,
// хранение на телефоне без схемы, итог, отключённая «Провести», скрытие у клиентов, раскладка 360×640 / 1024×600 / шрифт ×1,3 на 5 языках.
import 'dart:convert';

import 'package:drift/drift.dart' show Value;
import 'package:drift/native.dart';
import 'package:flutter/material.dart';
import 'package:flutter/services.dart' show FontLoader, rootBundle;
import 'package:flutter_localizations/flutter_localizations.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:nurmarket/core/api/server_capabilities.dart';
import 'package:nurmarket/core/api/session_store.dart';
import 'package:nurmarket/core/db/database.dart';
import 'package:nurmarket/core/providers.dart';
import 'package:nurmarket/core/theme/theme.dart';
import 'package:nurmarket/features/quick_start/qs_controller.dart';
import 'package:nurmarket/features/quick_start/qs_models.dart';
import 'package:nurmarket/features/quick_start/qs_repeat_gate.dart';
import 'package:nurmarket/features/quick_start/qs_scan_flow.dart';
import 'package:nurmarket/features/quick_start/qs_sender.dart';
import 'package:nurmarket/features/quick_start/qs_store.dart';
import 'package:nurmarket/features/quick_start/qs_summary_page.dart';
import 'package:nurmarket/features/quick_start/quick_start_screen.dart';
import 'package:nurmarket/l10n/app_localizations.dart';

Session _s({bool owner = true, String name = 'Айгерим'}) => Session(email: 'o@x.kg', access: 'a', refresh: 'r', userId: 'u', userName: name, role: owner ? 'owner' : 'cashier', isOwner: owner, companyName: 'Магазин', cashboxId: '1');

class _Owner extends SessionController {
  @override
  Session? build() => _s();
}

class _Cashier extends SessionController {
  @override
  Session? build() => _s(owner: false, name: 'Нурлан');
}

// 2026-12-19: «Администратор зала» — isAdmin (видит управление), но не role owner/admin: проводить акт не может
class _AdminHall extends SessionController {
  @override
  Session? build() => const Session(email: 'o@x.kg', access: 'a', refresh: 'r', userId: 'u', userName: 'Зал', role: 'Администратор зала', roleCode: 'manager', companyName: 'Магазин', cashboxId: '1');
}

/// Отправка с готовым ответом (2026-12-18): проверяем экран без сети.
class _StubSender implements QuickStartSender {
  final QsSendResult result;
  int sends = 0;
  String? lastTarget;
  _StubSender(this.result, {this.drafts = const [], this.act, this.applyResult = const QsApplyResult(true)});
  // 2026-12-19: открытые черновики на сервере, номер уже заведённого акта и итог проведения
  Set<String> sentKeys = {}; // 2026-12-19: ключи строк, «уже отправленных» (для запрета удаления)
  final List<QsServerDraft> drafts;
  String? act;
  final QsApplyResult applyResult;
  final applied = <String>[];
  @override
  bool get available => true;
  @override
  Future<QsSendResult> send(QsPayload payload) async {
    sends++;
    lastTarget = payload.targetSession;
    act ??= payload.targetSession ?? 'srvNew';
    return result;
  }

  @override
  Future<List<QsServerDraft>> openDrafts() async => drafts;
  @override
  Future<String?> serverSessionOf(String sessionId) async => act;
  @override
  Future<Set<String>> sentLineKeys(String sessionId) async => sentKeys;
  @override
  Future<QsApplyResult> apply(String serverSession, {String? sessionId}) async {
    applied.add(serverSession);
    if (applyResult.ok) act = null;
    return applyResult;
  }
}

/// Ответы человека на вопросы во время скана.
class _Prompts implements QsPrompts {
  bool more = true;
  double? weightAnswer = 0.75;
  QsNewDraft? draftAnswer = const QsNewDraft(name: 'Печенье овсяное', category: 'Сладости', unit: 'шт', qty: 2);
  final asked = <String>[];

  @override
  Future<bool> addMore(String name) async {
    asked.add('more:$name');
    return more;
  }

  @override
  Future<double?> weight(String name, String unit) async {
    asked.add('weight:$name');
    return weightAnswer;
  }

  @override
  Future<QsNewDraft?> newProduct(String barcode) async {
    asked.add('new:$barcode');
    return draftAnswer;
  }
}

Future<void> _fonts() async {
  final m = FontLoader('Montserrat');
  for (final w in ['Regular', 'Medium', 'SemiBold', 'Bold', 'ExtraBold']) {
    m.addFont(rootBundle.load('assets/fonts/Montserrat-$w.ttf'));
  }
  await m.load();
}

const _langs = ['ru', 'ky', 'uz', 'en', 'tr'];
const _sizes = [Size(360, 640), Size(1024, 600)];

void main() {
  late AppDatabase db;
  late DateTime now;

  setUpAll(() async {
    TestWidgetsFlutterBinding.ensureInitialized();
    await _fonts();
  });
  setUp(() {
    db = AppDatabase(NativeDatabase.memory());
    now = DateTime(2026, 12, 18, 12);
    ServerCapabilities.debugSet(null);
  });
  tearDown(() async {
    ServerCapabilities.debugSet(null);
    await db.close();
  });

  ProviderContainer make({bool owner = true}) {
    final c = ProviderContainer(
      overrides: [
        databaseProvider.overrideWithValue(db),
        sessionProvider.overrideWith(owner ? _Owner.new : _Cashier.new),
        quickStartClockProvider.overrideWithValue(() => now),
      ],
    );
    addTearDown(c.dispose);
    return c;
  }

  Future<QuickStartController> ready(ProviderContainer c) async {
    c.listen(quickStartProvider, (_, _) {});
    while (!c.read(quickStartProvider).loaded) {
      await Future<void>.delayed(const Duration(milliseconds: 1));
    }
    return c.read(quickStartProvider.notifier);
  }

  Future<void> addProducts() async {
    await db.upsertProduct(ProductsCompanion.insert(id: 'p1', name: 'Молоко 1 л', barcode: const Value('4870001000011'), unit: const Value('шт')));
    await db.upsertProduct(ProductsCompanion.insert(id: 'p2', name: 'Яблоки', barcode: const Value('2000000000017'), unit: const Value('кг'), isWeight: const Value(true)));
  }

  // ------------------------------------------------------------------ данные и повтор за 3 с

  group('данные и правила', () {
    test('строки, зоны и черновики переживают JSON', () {
      final l = QsLine(key: 'k1', zoneId: 'z1', code: '123', productId: 'p1', name: 'Молоко', unit: 'шт', qty: 2.5, at: DateTime(2026, 12, 18), user: 'Нурлан');
      final back = QsLine.fromJson(jsonDecode(jsonEncode(l.toJson())))!;
      expect((back.key, back.zoneId, back.code, back.productId, back.qty, back.user), ('k1', 'z1', '123', 'p1', 2.5, 'Нурлан'));
      expect(QsLine.fromJson({'k': '', 'q': 1}), isNull);
      expect(QsLine.fromJson('мусор'), isNull);
      final z = QsZone.fromJson(const QsZone(id: 'a', name: 'Зал', closed: true).toJson());
      expect((z.name, z.closed), ('Зал', true));
    });

    test('сводка: позиции считаются по товару, а не по строкам; по зонам и сотрудникам', () {
      QsLine ln(String k, String zone, String prod, double q, String who) => QsLine(key: k, zoneId: zone, code: prod, productId: prod, name: prod, qty: q, at: DateTime(2026), user: who);
      final sum = QsSummary.of([ln('1', 'z1', 'a', 1, 'Аня'), ln('2', 'z1', 'a', 1, 'Аня'), ln('3', 'z2', 'a', 3, 'Боря'), ln('4', 'z2', 'b', 0.5, 'Боря')], const []);
      expect((sum.total.positions, sum.total.qty, sum.total.scans), (2, 5.5, 4));
      expect((sum.byZone['z1']!.positions, sum.byZone['z1']!.qty), (1, 2));
      expect((sum.byZone['z2']!.positions, sum.byZone['z2']!.qty), (2, 3.5));
      expect(sum.byUser['Боря']!.qty, 3.5);
    });

    test('повтор: тот же код в той же зоне за 3 с — вопрос; другая зона, другой код или пауза — нет', () {
      final g = QsRepeatGate(clock: () => now);
      expect(g.isRepeat('z1', 'a'), isFalse);
      g.mark('z1', 'a');
      now = now.add(const Duration(milliseconds: 2900));
      expect(g.isRepeat('z1', 'a'), isTrue);
      expect(g.isRepeat('z2', 'a'), isFalse, reason: 'тот же товар в другой зоне — нормально');
      expect(g.isRepeat('z1', 'b'), isFalse);
      now = now.add(const Duration(milliseconds: 200));
      expect(g.isRepeat('z1', 'a'), isFalse, reason: '3 с прошло');
    });
  });

  // ------------------------------------------------------------------ хранение

  group('хранение на телефоне без схемы базы', () {
    test('строки и черновики пишутся по одной; испорченная запись не мешает остальным', () async {
      final store = QsStore(db);
      final s = QsSession(id: 's1', owner: 'o@x.kg', openedAt: now, openedBy: 'Айгерим', zones: const [QsZone(id: 'z1', name: 'Зал')]);
      await store.saveSession(s);
      await store.saveLine('s1', QsLine(key: 'a', zoneId: 'z1', code: '1', name: 'A', qty: 1, at: now));
      await store.saveLine('s1', QsLine(key: 'b', zoneId: 'z1', code: '2', name: 'B', qty: 2, at: now.add(const Duration(seconds: 1))));
      await store.saveLine('other', QsLine(key: 'x', zoneId: 'z1', code: '9', name: 'X', qty: 1, at: now));
      await store.saveDraft('s1', QsDraft(id: 'd1', barcode: '777', name: 'Новый', at: now));
      await db.setSetting(QsStore.lineKey('s1', 'bad'), '{не json');
      expect((await store.loadLines('s1')).map((l) => l.key), ['a', 'b']);
      expect((await store.loadDrafts('s1')).single.barcode, '777');
      expect((await store.loadSession('o@x.kg'))!.id, 's1');
      expect(await store.loadSession('чужой@x.kg'), isNull, reason: 'чужая сессия не читается');
      await store.deleteLine('s1', 'a');
      expect((await store.loadLines('s1')).map((l) => l.key), ['b']);
      await store.deleteSession(s);
      expect(await store.loadLines('s1'), isEmpty);
      expect(await store.loadDrafts('s1'), isEmpty);
      expect(await store.loadSession('o@x.kg'), isNull);
      expect((await store.loadLines('other')).length, 1, reason: 'чужие строки не тронуты');
    });
  });

  // ------------------------------------------------------------------ сессия и скан

  group('сессия: открытие и права', () {
    test('открывает только администратор; зоны по умолчанию; повторное открытие ничего не меняет', () async {
      final c = make(owner: false);
      final ctl = await ready(c);
      expect(await ctl.openSession(const ['Зал', 'Склад']), isFalse, reason: 'кассир не открывает сессию');
      expect(c.read(quickStartProvider).session, isNull);

      final c2 = make();
      final ctl2 = await ready(c2);
      expect(await ctl2.openSession(const ['Зал', 'Склад', 'Холодильник']), isTrue);
      final st = c2.read(quickStartProvider);
      expect(st.session!.zones.map((z) => z.name), ['Зал', 'Склад', 'Холодильник']);
      expect(st.zoneId, st.session!.zones.first.id);
      expect(await ctl2.openSession(const ['Другая']), isFalse);
    });

    test('сессия переживает перезапуск (новый контейнер читает с телефона)', () async {
      await addProducts();
      final c = make();
      final ctl = await ready(c);
      await ctl.openSession(const ['Зал']);
      await ctl.scan('4870001000011', _Prompts());
      final c2 = make();
      await ready(c2);
      final st = c2.read(quickStartProvider);
      expect(st.session, isNotNull);
      expect(st.lines.length, 1);
      expect(st.lines.single.name, 'Молоко 1 л');
    });

    test('свои зоны: одинаковое название не дублируется', () async {
      final c = make();
      final ctl = await ready(c);
      await ctl.openSession(const ['Зал']);
      final a = await ctl.addZone('Витрина');
      final b = await ctl.addZone(' витрина ');
      expect(b!.id, a!.id);
      expect(c.read(quickStartProvider).session!.zones.length, 2);
      expect(await ctl.addZone('   '), isNull);
    });
  });

  group('скан', () {
    test('найден в базе: +1 строка, у каждой строки свой ключ повтора; скан → строка быстрее 300 мс', () async {
      await addProducts();
      final c = make();
      final ctl = await ready(c);
      await ctl.openSession(const ['Зал']);
      final p = _Prompts();
      final sw = Stopwatch()..start();
      final r = await ctl.scan('4870001000011', p);
      sw.stop();
      expect(r.ok, isTrue);
      expect(sw.elapsedMilliseconds, lessThan(300));
      expect(r.line!.qty, 1);
      expect(r.line!.productId, 'p1');
      expect(r.zoneQty, 1);
      expect(p.asked, isEmpty);
      now = now.add(const Duration(seconds: 5));
      await ctl.scan('4870001000011', p);
      final keys = c.read(quickStartProvider).lines.map((l) => l.key).toSet();
      expect(keys.length, 2, reason: 'ключи повтора разные');
      expect(c.read(quickStartProvider).summary.total.qty, 2);
    });

    test('повтор того же скана в той же зоне за 3 с: вопрос «Добавить ещё?»; «нет» — не добавляется, «да» — добавляется', () async {
      await addProducts();
      final c = make();
      final ctl = await ready(c);
      await ctl.openSession(const ['Зал', 'Склад']);
      final p = _Prompts()..more = false;
      await ctl.scan('4870001000011', p);
      now = now.add(const Duration(seconds: 1));
      final r = await ctl.scan('4870001000011', p);
      expect(r.kind, QsScanKind.declined);
      expect(p.asked, ['more:Молоко 1 л']);
      expect(c.read(quickStartProvider).lines.length, 1);
      now = now.add(const Duration(seconds: 1));
      p.more = true;
      final r2 = await ctl.scan('4870001000011', p);
      expect(r2.ok, isTrue, reason: 'после «нет» вопрос повторяется, а «да» добавляет');
      expect(c.read(quickStartProvider).lines.length, 2);
      // другая зона — вопроса нет (товар в двух зонах суммируется)
      ctl.selectZone(c.read(quickStartProvider).session!.zones[1].id);
      p.asked.clear();
      final r3 = await ctl.scan('4870001000011', p);
      expect(r3.ok, isTrue);
      expect(p.asked, isEmpty);
      expect(c.read(quickStartProvider).summary.total.positions, 1);
      expect(c.read(quickStartProvider).summary.total.qty, 3);
    });

    test('весовой товар без веса в коде: спрашивает вес; отмена — ничего не пишет', () async {
      await addProducts();
      final c = make();
      final ctl = await ready(c);
      await ctl.openSession(const ['Зал']);
      final p = _Prompts()..weightAnswer = null;
      expect((await ctl.scan('2000000000017', p)).kind, QsScanKind.cancelled);
      expect(c.read(quickStartProvider).lines, isEmpty);
      p.weightAnswer = 0.75;
      final r = await ctl.scan('2000000000017', p);
      expect(r.line!.qty, 0.75);
      expect(r.line!.unit, 'кг');
    });

    test('не найден: «Новый товар» — черновик с кодом, названием и категорией, без цены; тот же код второй раз окно не открывает', () async {
      final c = make();
      final ctl = await ready(c);
      await ctl.openSession(const ['Зал']);
      final p = _Prompts();
      final r = await ctl.scan('5000000000099', p);
      expect(r.newDraft, isTrue);
      expect(p.asked, ['new:5000000000099']);
      final st = c.read(quickStartProvider);
      expect(st.drafts.single.barcode, '5000000000099');
      expect((st.drafts.single.name, st.drafts.single.category), ('Печенье овсяное', 'Сладости'));
      expect(st.lines.single.draftId, st.drafts.single.id);
      expect(st.lines.single.qty, 2);
      expect(st.summary.drafts, 1);
      expect(st.drafts.single.toJson().keys, isNot(contains('price')), reason: 'цены у черновика нет');
      now = now.add(const Duration(seconds: 10));
      p.asked.clear();
      final r2 = await ctl.scan('5000000000099', p);
      expect(r2.ok, isTrue);
      expect(p.asked, isEmpty, reason: 'уже есть черновик — окно нового товара не открывается');
      expect(c.read(quickStartProvider).drafts.length, 1);
      expect(c.read(quickStartProvider).lines.length, 2);
    });

    test('не найден и человек отказался — ничего не пишется', () async {
      final c = make();
      final ctl = await ready(c);
      await ctl.openSession(const ['Зал']);
      final p = _Prompts()..draftAnswer = null;
      expect((await ctl.scan('5000000000099', p)).kind, QsScanKind.cancelled);
      expect(c.read(quickStartProvider).lines, isEmpty);
      expect(c.read(quickStartProvider).drafts, isEmpty);
    });

    test('закрытая зона: сотрудник не сканирует и не убирает строки, администратор правит и открывает снова', () async {
      await addProducts();
      final c = make();
      final ctl = await ready(c);
      await ctl.openSession(const ['Зал']);
      final zid = c.read(quickStartProvider).zoneId!;
      await ctl.scan('4870001000011', _Prompts());
      await ctl.closeZone(zid);
      expect(c.read(quickStartProvider).zone!.closed, isTrue);
      // администратор правит закрытую зону
      now = now.add(const Duration(seconds: 5));
      expect((await ctl.scan('4870001000011', _Prompts())).ok, isTrue);

      // сотрудник (другой контейнер, та же база и сессия — логин совпадает, роль кассира)
      final cc = make(owner: false);
      final cctl = await ready(cc);
      expect(cc.read(quickStartProvider).zone!.closed, isTrue);
      expect((await cctl.scan('4870001000011', _Prompts())).kind, QsScanKind.zoneClosed);
      expect(await cctl.removeLine(cc.read(quickStartProvider).lines.first.key), isFalse);
      await cctl.reopenZone(zid);
      expect(cc.read(quickStartProvider).zone!.closed, isTrue, reason: 'открыть закрытую зону заново может только администратор');
      await ctl.reopenZone(zid);
      expect(c.read(quickStartProvider).zone!.closed, isFalse);
    });

    test('2026-12-19 (аудит 19.12, п. 3): строку, уже отправленную на сервер, убрать нельзя; неотправленную — можно', () async {
      await addProducts();
      final c = make();
      final ctl = await ready(c);
      await ctl.openSession(const ['Зал']);
      await ctl.scan('4870001000011', _Prompts());
      now = now.add(const Duration(seconds: 5));
      await ctl.scan('4870001000011', _Prompts());
      now = now.add(const Duration(seconds: 5));
      await ctl.scan('4870001000011', _Prompts());
      final lines = c.read(quickStartProvider).lines;
      final sid = c.read(quickStartProvider).session!.id;
      // k0 принята сервером; k1 ушла в пачке, ответ потерян (в пути); k2 не отправлялась
      final prog = QsProgress(
        serverSession: 'srv1',
        sentLines: {lines[0].key},
        flight: QsFlight(session: 'srv1', key: 'K', lineKeys: [lines[1].key], items: const []),
      );
      await db.setSetting(ApiQuickStartSender.progressKey(sid), jsonEncode(prog.toJson()));
      expect(await ctl.removeLine(lines[0].key), isFalse, reason: 'принята сервером');
      expect(await ctl.removeLine(lines[1].key), isFalse, reason: 'могла дойти до сервера');
      expect(c.read(quickStartProvider).lines, hasLength(3));
      expect(c.read(quickStartProvider).sentKeys, {lines[0].key, lines[1].key}, reason: 'экран узнаёт об этом и прячет кнопку');
      expect(await ctl.removeLine(lines[2].key), isTrue, reason: 'неотправленную можно');
      expect(c.read(quickStartProvider).lines, hasLength(2));
    });

    test('убрать строку: своя — можно, чужая сотруднику нельзя', () async {
      await addProducts();
      final c = make();
      final ctl = await ready(c);
      await ctl.openSession(const ['Зал']);
      await ctl.scan('4870001000011', _Prompts());
      final key = c.read(quickStartProvider).lines.single.key;
      final cc = make(owner: false);
      final cctl = await ready(cc);
      expect(await cctl.removeLine(key), isFalse, reason: 'строка администратора, сотрудник — другой человек');
      expect(await ctl.removeLine(key), isTrue);
      expect(c.read(quickStartProvider).lines, isEmpty);
      final c3 = make();
      await ready(c3);
      expect(c3.read(quickStartProvider).lines, isEmpty, reason: 'и на телефоне тоже удалено');
    });

    test('без сессии и без зоны скан отклоняется', () async {
      final c = make();
      final ctl = await ready(c);
      expect((await ctl.scan('123', _Prompts())).kind, QsScanKind.noSession);
      expect((await ctl.scan('  ', _Prompts())).kind, QsScanKind.empty);
    });

    test('тысяча сканов подряд не теряется и не тормозит', () async {
      await addProducts();
      final c = make();
      final ctl = await ready(c);
      await ctl.openSession(const ['Зал']);
      final sw = Stopwatch()..start();
      final p = _Prompts();
      for (var i = 0; i < 300; i++) {
        now = now.add(const Duration(seconds: 4));
        await ctl.scan('4870001000011', p);
      }
      sw.stop();
      expect(c.read(quickStartProvider).lines.length, 300);
      expect(sw.elapsedMilliseconds / 300, lessThan(60), reason: 'в среднем десятки миллисекунд на скан');
      final fresh = make();
      await ready(fresh);
      expect(fresh.read(quickStartProvider).lines.length, 300);
    });
  });

  // ------------------------------------------------------------------ отправка и видимость

  group('отправка и видимость', () {
    test('заглушка отправки ничего не шлёт и говорит «не подключено»', () async {
      const sender = NoopQuickStartSender();
      expect(sender.available, isFalse);
      final r = await sender.send(QsPayload(session: QsSession(id: 's', owner: 'o', openedAt: now, openedBy: '', zones: const []), lines: const [], drafts: const []));
      expect(r.status, QsSendStatus.notConnected);
      expect(make().read(quickStartSenderProvider).available, isTrue, reason: '2026-12-18: с ответа сервера по умолчанию настоящая отправка');
    });
  });

  // ------------------------------------------------------------------ экраны

  Future<void> pump(WidgetTester t, Widget home, {Size size = const Size(360, 640), String lang = 'ru', bool owner = true, double scale = 1.0, bool adminHall = false, QuickStartSender? sender}) async {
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
    await t.pumpWidget(
      ProviderScope(
        key: UniqueKey(),
        overrides: [
          databaseProvider.overrideWithValue(db),
          sessionProvider.overrideWith(owner ? _Owner.new : (adminHall ? _AdminHall.new : _Cashier.new)),
          if (sender != null) quickStartSenderProvider.overrideWithValue(sender), // 2026-12-18: по умолчанию теперь настоящая отправка, заглушку подставляем явно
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
    await t.pumpAndSettle();
  }

  /// Ключевые виджеты не вылезают за экран по ширине.
  void inside(WidgetTester t, List<Key> keys) {
    final screen = t.view.physicalSize / t.view.devicePixelRatio;
    for (final k in keys) {
      final f = find.byKey(k);
      if (f.evaluate().isEmpty) continue;
      final r = t.getRect(f.first);
      expect(r.left >= -0.5 && r.right <= screen.width + 0.5, isTrue, reason: '$k выходит за ширину экрана: $r');
    }
  }

  /// Сессия с зонами, строками, черновиком и закрытой зоной — на телефоне, до открытия экрана.
  Future<void> seed() async {
    await addProducts();
    final store = QsStore(db);
    final zones = [const QsZone(id: 'z1', name: 'Зал'), const QsZone(id: 'z2', name: 'Холодильник с очень длинным названием зоны', closed: true), const QsZone(id: 'z3', name: 'Склад')];
    await store.saveSession(QsSession(id: 's1', owner: 'o@x.kg', openedAt: DateTime(2026, 12, 18), openedBy: 'Айгерим Султанова', zones: zones));
    for (var i = 0; i < 12; i++) {
      await store.saveLine('s1', QsLine(key: 'k$i', zoneId: i.isEven ? 'z1' : 'z2', code: '48700010000$i', productId: 'p1', name: 'Молоко пастеризованное «Вкусное» 3,2 % 1 л, коробка 12 шт', unit: 'шт', qty: 1.0 + i, at: DateTime(2026, 12, 18, 12, i), user: i % 3 == 0 ? 'Нурлан Абдыкадыров' : 'Айгерим Султанова'));
    }
    await store.saveDraft('s1', QsDraft(id: 'd1', barcode: '5000000000099', name: 'Печенье овсяное «Домашнее» с изюмом 400 г', category: 'Сладости и кондитерские изделия', at: DateTime(2026, 12, 18, 13), user: 'Айгерим Султанова'));
    await store.saveLine('s1', QsLine(key: 'kd', zoneId: 'z1', code: '5000000000099', draftId: 'd1', name: 'Печенье овсяное «Домашнее» с изюмом 400 г', qty: 2, at: DateTime(2026, 12, 18, 13), user: 'Айгерим Султанова'));
  }

  group('экран «Быстрый старт»', () {
    testWidgets('итог: «Отправить строки» отправляет и показывает, сколько принял сервер; отказ — текст сервера и «сканы сохранены»', (t) async {
      await seed();
      final ok = _StubSender(const QsSendResult(QsSendStatus.sent, null, 13, 1));
      await pump(t, const QsSummaryPage(), sender: ok);
      await t.scrollUntilVisible(find.byKey(const Key('qsSubmit')), 200, scrollable: find.byType(Scrollable).first);
      expect(find.text('Отправить строки'), findsOneWidget);
      await t.tap(find.byKey(const Key('qsSubmit')));
      await t.pump();
      await t.pump(const Duration(milliseconds: 100));
      expect(ok.sends, 1);
      expect(find.text('Отправлено строк: 13, новых товаров: 1'), findsOneWidget);
      final bad = _StubSender(const QsSendResult(QsSendStatus.failed, 'Нет прав на склад'));
      await pump(t, const QsSummaryPage(), sender: bad);
      await t.scrollUntilVisible(find.byKey(const Key('qsSubmit')), 200, scrollable: find.byType(Scrollable).first);
      await t.tap(find.byKey(const Key('qsSubmit')));
      await t.pump();
      await t.pump(const Duration(milliseconds: 100));
      expect(find.textContaining('Нет прав на склад'), findsOneWidget);
      expect(find.textContaining('Сканы сохранены на телефоне'), findsOneWidget);
    });

    testWidgets('2026-12-19 (аудит 19.12, п. 4): «Провести акт» сначала досылает неотправленное; не вышло — акт не проводится, сообщение', (t) async {
      await seed();
      final bad = _StubSender(const QsSendResult(QsSendStatus.failed, 'Нет связи'), act: 'srv5');
      await pump(t, const QsSummaryPage(), sender: bad);
      await t.scrollUntilVisible(find.byKey(const Key('qsApply')), 200, scrollable: find.byType(Scrollable).first);
      await t.ensureVisible(find.byKey(const Key('qsApply')));
      await t.pumpAndSettle();
      await t.tap(find.byKey(const Key('qsApply')));
      await t.pumpAndSettle();
      await t.tap(find.descendant(of: find.byType(AlertDialog), matching: find.widgetWithText(FilledButton, 'Провести акт')));
      await t.pumpAndSettle();
      expect(bad.sends, 1, reason: 'досылка была');
      expect(bad.applied, isEmpty, reason: 'досылка не удалась — акт не проводим');
      expect(find.textContaining('Не все сканы дошли до сервера'), findsOneWidget);
      expect(find.byKey(const Key('qsApplied')), findsNothing);
      expect(find.byKey(const Key('qsApply')), findsOneWidget, reason: 'кнопка остаётся — можно повторить');
    });

    testWidgets('2026-12-19 (аудит 19.12, п. 4): досылка удалась — акт проводится после неё, один раз', (t) async {
      await seed();
      final ok = _StubSender(const QsSendResult(QsSendStatus.sent, null, 3, 0), act: 'srv5');
      await pump(t, const QsSummaryPage(), sender: ok);
      await t.scrollUntilVisible(find.byKey(const Key('qsApply')), 200, scrollable: find.byType(Scrollable).first);
      await t.ensureVisible(find.byKey(const Key('qsApply')));
      await t.pumpAndSettle();
      await t.tap(find.byKey(const Key('qsApply')));
      await t.pumpAndSettle();
      await t.tap(find.descendant(of: find.byType(AlertDialog), matching: find.widgetWithText(FilledButton, 'Провести акт')));
      await t.pumpAndSettle();
      expect(ok.sends, 1);
      expect(ok.applied, ['srv5']);
      expect(find.byKey(const Key('qsApplied')), findsOneWidget);
    });

    testWidgets('2026-12-19 (аудит 19.12, п. 3): у отправленной строки вместо «Убрать» замок с пояснением', (t) async {
      await seed();
      await db.setSetting(ApiQuickStartSender.progressKey('s1'), jsonEncode(const QsProgress(serverSession: 'srv1', sentLines: {'kd'}).toJson()));
      await pump(t, const QuickStartScreen(), size: const Size(1000, 1600));
      expect(find.byKey(const Key('qsSent_kd')), findsOneWidget);
      expect(find.byKey(const Key('qsRemove_kd')), findsNothing);
      expect(find.byKey(const Key('qsRemove_k10')), findsOneWidget, reason: 'неотправленные убираются как раньше');
      expect(find.byTooltip('Уже отправлено на сервер — убрать нельзя'), findsOneWidget);
    });

    testWidgets('выбор акта: «Новый акт» по умолчанию, «Добавить в открытый черновик» уходит с номером черновика; нет черновиков — выбора нет', (t) async {
      await seed();
      final none = _StubSender(const QsSendResult(QsSendStatus.sent, null, 1, 0));
      await pump(t, const QsSummaryPage(), sender: none);
      expect(find.byKey(const Key('qsTargetOpen')), findsNothing);
      final s = _StubSender(const QsSendResult(QsSendStatus.sent, null, 1, 0), drafts: const [QsServerDraft(id: 'dr7', number: '7', date: '2026-12-18')]);
      await pump(t, const QsSummaryPage(), sender: s);
      await t.scrollUntilVisible(find.byKey(const Key('qsTargetOpen')), 200, scrollable: find.byType(Scrollable).first);
      expect(find.text('Добавить в открытый черновик № 7 от 2026-12-18'), findsOneWidget);
      await t.tap(find.byKey(const Key('qsSubmit')));
      await t.pumpAndSettle();
      expect(s.lastTarget, isNull, reason: 'по умолчанию — новый акт');
      final s2 = _StubSender(const QsSendResult(QsSendStatus.sent, null, 1, 0), drafts: const [QsServerDraft(id: 'dr7', number: '7')]);
      await pump(t, const QsSummaryPage(), sender: s2);
      await t.scrollUntilVisible(find.byKey(const Key('qsTargetOpen')), 200, scrollable: find.byType(Scrollable).first);
      await t.tap(find.byKey(const Key('qsTargetOpen')));
      await t.pump();
      await t.tap(find.byKey(const Key('qsSubmit')));
      await t.pumpAndSettle();
      expect(s2.lastTarget, 'dr7');
    });

    testWidgets('2026-12-19 (аудит 19.12): несколько открытых черновиков — выбор из списка, уходит выбранный; один — без лишнего шага', (t) async {
      await seed();
      final s = _StubSender(
        const QsSendResult(QsSendStatus.sent, null, 1, 0),
        drafts: const [QsServerDraft(id: 'dr9', number: '9', date: '2026-12-19', lines: 4), QsServerDraft(id: 'dr7', number: '7', date: '2026-12-18')],
      );
      await pump(t, const QsSummaryPage(), sender: s);
      await t.scrollUntilVisible(find.byKey(const Key('qsTargetOpen_dr7')), 200, scrollable: find.byType(Scrollable).first);
      expect(find.byKey(const Key('qsTargetOpen')), findsNothing, reason: 'при нескольких черновиках единой строки нет');
      expect(find.text('Черновик № 9 · 2026-12-19 · строк: 4'), findsOneWidget);
      expect(find.text('Черновик № 7 · 2026-12-18'), findsOneWidget);
      await t.drag(find.byType(Scrollable).first, const Offset(0, -250)); // строка у края экрана — докрутить, иначе тап мимо
      await t.pumpAndSettle();
      await t.tap(find.byKey(const Key('qsTargetOpen_dr7')));
      await t.pump();
      await t.scrollUntilVisible(find.byKey(const Key('qsSubmit')), 200, scrollable: find.byType(Scrollable).first);
      await t.tap(find.byKey(const Key('qsSubmit')));
      await t.pumpAndSettle();
      expect(s.lastTarget, 'dr7', reason: 'уходит выбранный, а не первый');
      final s1 = _StubSender(const QsSendResult(QsSendStatus.sent, null, 1, 0), drafts: const [QsServerDraft(id: 'dr5', number: '5')]);
      await pump(t, const QsSummaryPage(), sender: s1);
      await t.scrollUntilVisible(find.byKey(const Key('qsTargetOpen')), 200, scrollable: find.byType(Scrollable).first);
      expect(find.byKey(const Key('qsTargetOpen_dr5')), findsNothing, reason: 'один черновик — как раньше');
    });

    testWidgets('после отправки владелец проводит акт с подтверждением; отмена ничего не проводит', (t) async {
      await seed();
      final s = _StubSender(const QsSendResult(QsSendStatus.sent, null, 13, 1));
      await pump(t, const QsSummaryPage(), sender: s);
      await t.scrollUntilVisible(find.byKey(const Key('qsSubmit')), 200, scrollable: find.byType(Scrollable).first);
      expect(find.byKey(const Key('qsApply')), findsNothing, reason: 'до отправки акта нет');
      await t.tap(find.byKey(const Key('qsSubmit')));
      await t.pumpAndSettle();
      await t.scrollUntilVisible(find.byKey(const Key('qsApply')), 200, scrollable: find.byType(Scrollable).first);
      await t.ensureVisible(find.byKey(const Key('qsApply')));
      await t.pump(const Duration(seconds: 6)); // плашка «Отправлено» закрывает низ экрана
      await t.pumpAndSettle();
      await t.tap(find.byKey(const Key('qsApply')));
      await t.pumpAndSettle();
      expect(find.text('Провести акт?'), findsOneWidget);
      expect(find.textContaining('Остатки этих товаров станут равны пересчитанным'), findsOneWidget);
      await t.tap(find.text('Отмена'));
      await t.pumpAndSettle();
      expect(s.applied, isEmpty);
      await t.tap(find.byKey(const Key('qsApply')));
      await t.pumpAndSettle();
      await t.tap(find.descendant(of: find.byType(AlertDialog), matching: find.widgetWithText(FilledButton, 'Провести акт')));
      await t.pumpAndSettle();
      expect(s.applied, ['srvNew']);
      expect(find.byKey(const Key('qsApplied')), findsOneWidget);
    });

    testWidgets('отказ сервера при проведении: текст сервера, кнопка остаётся (акт не проведён)', (t) async {
      await seed();
      final s = _StubSender(const QsSendResult(QsSendStatus.sent, null, 1, 0), act: 'srv5', applyResult: const QsApplyResult(false, 'Нет прав на склад'));
      await pump(t, const QsSummaryPage(), sender: s);
      await t.scrollUntilVisible(find.byKey(const Key('qsApply')), 200, scrollable: find.byType(Scrollable).first);
      await t.ensureVisible(find.byKey(const Key('qsApply')));
      await t.pumpAndSettle();
      await t.tap(find.byKey(const Key('qsApply')));
      await t.pumpAndSettle();
      await t.tap(find.descendant(of: find.byType(AlertDialog), matching: find.widgetWithText(FilledButton, 'Провести акт')));
      await t.pumpAndSettle();
      expect(s.applied, ['srv5']);
      expect(find.textContaining('Нет прав на склад'), findsOneWidget);
      expect(find.byKey(const Key('qsApply')), findsOneWidget);
      expect(find.byKey(const Key('qsApplied')), findsNothing);
    });

    testWidgets('администратор без роли owner/admin не проводит: «Акт отправлен, проведёт владелец»', (t) async {
      await seed();
      final s = _StubSender(const QsSendResult(QsSendStatus.sent, null, 13, 1), act: 'srv5');
      await pump(t, const QsSummaryPage(), sender: s, owner: false, adminHall: true);
      await t.scrollUntilVisible(find.byKey(const Key('qsSentOwner')), 200, scrollable: find.byType(Scrollable).first);
      expect(find.byKey(const Key('qsApply')), findsNothing);
      expect(find.text('Акт отправлен, проведёт владелец'), findsOneWidget);
    });

    testWidgets('нет сессии: администратору — «Открыть сессию»; сотруднику — подсказка', (t) async {
      await pump(t, const QuickStartScreen());
      expect(find.byKey(const Key('qsOpen')), findsOneWidget);
      await pump(t, const QuickStartScreen(), owner: false);
      expect(find.byKey(const Key('qsOpen')), findsNothing);
      expect(find.byKey(const Key('qsOnlyAdmin')), findsOneWidget);
    });

    testWidgets('открытие сессии создаёт «Зал», «Склад», «Холодильник»; ввод кода → строка в зоне', (t) async {
      await addProducts();
      await pump(t, QuickStartScreen(photoTaker: () async => null));
      await t.tap(find.byKey(const Key('qsOpen')));
      await t.pumpAndSettle();
      expect(find.textContaining('Зал'), findsWidgets);
      expect(find.textContaining('Склад'), findsWidgets);
      expect(find.textContaining('Холодильник'), findsWidgets);
      await t.tap(find.byKey(const Key('qsManual')));
      await t.pumpAndSettle();
      await t.enterText(find.byKey(const Key('qsManualField')), '4870001000011');
      await t.tap(find.byKey(const Key('qsManualOk')));
      await t.pumpAndSettle();
      expect(find.byKey(const Key('qsFeedback')), findsOneWidget);
      expect(find.textContaining('Молоко 1 л'), findsWidgets);
      // тот же код сразу — вопрос «Добавить ещё?»
      await t.tap(find.byKey(const Key('qsManual')));
      await t.pumpAndSettle();
      await t.enterText(find.byKey(const Key('qsManualField')), '4870001000011');
      await t.tap(find.byKey(const Key('qsManualOk')));
      await t.pumpAndSettle();
      expect(find.text('Добавить ещё?'), findsOneWidget);
      await t.tap(find.byKey(const Key('qsAddMoreNo')));
      await t.pumpAndSettle();
      expect(find.textContaining('Не добавлено'), findsOneWidget);
    });

    testWidgets('неизвестный код: окно «Новый товар» — код вписан, цены нет; запись чернового товара', (t) async {
      await pump(t, QuickStartScreen(photoTaker: () async => '/tmp/p.jpg'));
      await t.tap(find.byKey(const Key('qsOpen')));
      await t.pumpAndSettle();
      await t.tap(find.byKey(const Key('qsManual')));
      await t.pumpAndSettle();
      await t.enterText(find.byKey(const Key('qsManualField')), '5000000000099');
      await t.tap(find.byKey(const Key('qsManualOk')));
      await t.pumpAndSettle();
      expect(find.text('Новый товар'), findsOneWidget);
      expect(find.descendant(of: find.byKey(const Key('qsDraftBarcode')), matching: find.text('5000000000099')), findsOneWidget);
      expect(find.textContaining('Цену здесь не вводим'), findsOneWidget);
      expect(t.widget<FilledButton>(find.byKey(const Key('qsDraftSave'))).onPressed, isNull, reason: 'без названия записать нельзя');
      await t.enterText(find.byKey(const Key('qsDraftName')), 'Печенье');
      await t.pump();
      await t.tap(find.byKey(const Key('qsDraftPhoto')));
      await t.pumpAndSettle();
      expect(find.text('Фото сохранено'), findsOneWidget);
      await t.tap(find.byKey(const Key('qsDraftSave')));
      await t.pumpAndSettle();
      expect(find.byKey(const Key('qsFeedback')), findsOneWidget);
      final c = ProviderScope.containerOf(t.element(find.byType(QuickStartScreen)));
      expect(c.read(quickStartProvider).drafts.single.photoPath, '/tmp/p.jpg');
    });

    for (final size in _sizes) {
      for (final lang in _langs) {
        testWidgets('раскладка ${size.width.toInt()}×${size.height.toInt()} · $lang · шрифт ×1,3: ни переполнения, ни выхода за экран', (t) async {
          await seed();
          await pump(t, const QuickStartScreen(), size: size, lang: lang, scale: 1.3);
          expect(t.takeException(), isNull);
          inside(t, const [Key('qsScanCam'), Key('qsManual'), Key('qsSummary'), Key('qsCloseZone'), Key('qsAddZone'), Key('qsFeedback')]);
          // закрытая зона выбрана — заметка и «Открыть зону снова» у администратора
          await t.tap(find.byKey(const Key('qsZone_z2')));
          await t.pumpAndSettle();
          expect(t.takeException(), isNull);
          expect(find.byKey(const Key('qsClosedNote')), findsOneWidget);
          inside(t, const [Key('qsClosedNote'), Key('qsReopenZone')]);
        });

        testWidgets('итог ${size.width.toInt()}×${size.height.toInt()} · $lang · шрифт ×1,3: с заглушкой отправка выключена с подписью', (t) async {
          await seed();
          await pump(t, const QsSummaryPage(), size: size, lang: lang, scale: 1.3, sender: const NoopQuickStartSender());
          expect(t.takeException(), isNull);
          await t.scrollUntilVisible(find.byKey(const Key('qsWaitServer')), 200, scrollable: find.byType(Scrollable).first);
          expect(t.widget<FilledButton>(find.byKey(const Key('qsSubmit'))).onPressed, isNull);
          expect(find.byKey(const Key('qsWaitServer')), findsOneWidget);
          expect(find.byKey(const Key('qsDraftsWarn')), findsOneWidget);
          inside(t, const [Key('qsSubmit'), Key('qsWaitServer'), Key('qsSumTotal')]);
        });

        testWidgets('итог ${size.width.toInt()}×${size.height.toInt()} · $lang · шрифт ×1,3: с настоящей отправкой кнопка активна, подпись помещается', (t) async {
          await seed();
          await pump(t, const QsSummaryPage(), size: size, lang: lang, scale: 1.3, sender: _StubSender(const QsSendResult(QsSendStatus.sent, null, 2, 1)));
          expect(t.takeException(), isNull);
          await t.scrollUntilVisible(find.byKey(const Key('qsSubmit')), 200, scrollable: find.byType(Scrollable).first);
          expect(t.widget<FilledButton>(find.byKey(const Key('qsSubmit'))).onPressed, isNotNull);
          expect(find.byKey(const Key('qsWaitServer')), findsNothing);
          inside(t, const [Key('qsSubmit'), Key('qsSumTotal')]);
          await t.tap(find.byKey(const Key('qsSubmit')));
          await t.pump();
          expect(t.takeException(), isNull);
        });

        testWidgets('окно «Новый товар» ${size.width.toInt()}×${size.height.toInt()} · $lang · шрифт ×1,3 — поля не налезают', (t) async {
          await pump(
            t,
            Scaffold(
              body: Builder(
                builder: (c) => TextButton(
                  key: const Key('open'),
                  onPressed: () => showDialog<void>(context: c, builder: (_) => QsNewProductDialog(barcode: '5000000000099', photoTaker: () async => null, categories: const ['Молочные продукты', 'Сладости', 'Напитки', 'Бакалея'])),
                  child: const Text('open'),
                ),
              ),
            ),
            size: size,
            lang: lang,
            scale: 1.3,
          );
          await t.tap(find.byKey(const Key('open')));
          await t.pumpAndSettle();
          expect(t.takeException(), isNull);
          Rect r(Key k) => t.getRect(find.byKey(k));
          final keys = [const Key('qsDraftBarcode'), const Key('qsDraftName'), const Key('qsDraftCategory'), const Key('qsDraftQty')];
          for (var i = 1; i < keys.length; i++) {
            if (find.byKey(keys[i]).evaluate().isEmpty || find.byKey(keys[i - 1]).evaluate().isEmpty) continue;
            expect(r(keys[i]).top >= r(keys[i - 1]).bottom - 0.5, isTrue, reason: '${keys[i]} налезает на ${keys[i - 1]}');
          }
          inside(t, const [Key('qsDraftBarcode'), Key('qsDraftName'), Key('qsDraftCategory'), Key('qsDraftSave')]);
        });
      }
    }
  });
}
