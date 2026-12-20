// 2026-12-19 (аудит тарифов 19.12, п. 1): срок подписки в мобилке — чтение end_date, ступени напоминания 7/3/1 (как BillingAccess.ReminderStep кассы),
// плашка «Подписка до …» на главной и в «Управлении» (только владелец и администратор), пункт меню «Оплата тарифа», 5 языков, 360 dp и планшет.
import 'package:drift/native.dart';
import 'package:flutter/material.dart';
import 'package:flutter/services.dart' show FontLoader, rootBundle;
import 'package:flutter_localizations/flutter_localizations.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:nurmarket/core/api/api_client.dart';
import 'package:nurmarket/core/api/session_store.dart';
import 'package:nurmarket/core/db/database.dart';
import 'package:nurmarket/core/mode/plan_info.dart';
import 'package:nurmarket/core/modules/subscription_end.dart';
import 'package:nurmarket/core/providers.dart';
import 'package:nurmarket/core/sync/outbox_meta.dart';
import 'package:nurmarket/core/theme/theme.dart';
import 'package:nurmarket/features/marketplace/subscription_banner.dart';
import 'package:nurmarket/features/marketplace/subscription_screen.dart';
import 'package:nurmarket/l10n/app_localizations.dart';

/// Подставной сервер: `users/company/` отдаёт заданную дату; всё остальное — «нет связи» (экран оплаты показывает ошибку).
class _Server extends ApiClient {
  _Server() : super(SessionStore());
  Object? endDate;
  bool offline = false;
  int companyCalls = 0;

  @override
  Future<dynamic> get(String path, {Map<String, dynamic>? query, Duration? timeout}) async {
    if (path == 'api/users/company/') {
      companyCalls++;
      if (offline) throw ApiException('Нет связи с сервером.');
      return {'name': 'Нур', 'end_date': endDate};
    }
    throw ApiException('Нет связи с сервером.');
  }
}

class _As extends SessionController {
  _As(this.s);
  final Session s;
  @override
  Session? build() => s;
}

const _owner = Session(email: 'o@x.kg', access: 'a', refresh: 'r', userId: 'own', userName: 'Бакыт', role: 'owner', roleCode: 'owner', isOwner: true, companyName: 'Нур', cashboxId: 'b', perms: []);
const _admin = Session(email: 'a@x.kg', access: 'a', refresh: 'r', userId: 'adm', userName: 'Админ', role: 'Администратор', roleCode: 'admin', cashboxId: 'b', perms: []);
const _cashier = Session(email: 'k@x.kg', access: 'a', refresh: 'r', userId: 'u1', userName: 'Айбек', role: 'Кассир', roleCode: 'salesperson', cashboxId: 'b', perms: [Session.sale]);

/// «ГГГГ-ММ-ДД» для даты через [days] дней от сегодняшнего дня по Бишкеку (срок считается по Бишкеку, а не по поясу телефона).
String _in(int days) {
  final b = DateTime.now().toUtc().add(const Duration(hours: 6));
  final d = DateTime.utc(b.year, b.month, b.day + days);
  return '${d.year.toString().padLeft(4, '0')}-${d.month.toString().padLeft(2, '0')}-${d.day.toString().padLeft(2, '0')}';
}

void main() {
  late AppDatabase db;
  late _Server srv;

  setUpAll(() async {
    TestWidgetsFlutterBinding.ensureInitialized();
    final m = FontLoader('Montserrat');
    for (final w in ['Regular', 'Medium', 'SemiBold', 'Bold', 'ExtraBold']) {
      m.addFont(rootBundle.load('assets/fonts/Montserrat-$w.ttf'));
    }
    await m.load();
  });
  setUp(() {
    db = AppDatabase(NativeDatabase.memory());
    srv = _Server();
    SubscriptionEnd.debugReset();
  });
  tearDown(() async {
    SubscriptionEnd.debugReset();
    await db.close();
  });

  group('дата и ступени', () {
    test('end_date без времени — до конца этого дня по Бишкеку (UTC+6) включительно; со временем — как есть; мусор — null', () {
      expect(SubscriptionEnd.parse('2026-12-25'), DateTime.utc(2026, 12, 25, 17, 59, 59, 999), reason: '23:59:59.999 по Бишкеку');
      expect(SubscriptionEnd.parse(' 2026-12-25 '), DateTime.utc(2026, 12, 25, 17, 59, 59, 999));
      expect(SubscriptionEnd.parse('2026-12-25T18:30:00+06:00'), DateTime.utc(2026, 12, 25, 12, 30));
      expect(SubscriptionEnd.parse(null), isNull);
      expect(SubscriptionEnd.parse(''), isNull);
      expect(SubscriptionEnd.parse('скоро'), isNull);
      expect(SubscriptionEnd.format(SubscriptionEnd.parse('2026-01-05')!), '05.01.2026');
      expect(SubscriptionEnd.formatShort(SubscriptionEnd.parse('2026-01-05')!), '05.01');
    });

    test('день окончания не зависит от пояса телефона: 23:30 по Бишкеку — ещё последний день (0 дней, ступень 1)', () {
      final end = SubscriptionEnd.parse('2026-12-19')!;
      final now = DateTime.utc(2026, 12, 19, 17, 30); // 23:30 в Бишкеке
      expect(SubscriptionEnd.daysLeft(end, now), 0);
      expect(SubscriptionEnd.reminderStep(0), 1);
      expect(SubscriptionEnd.phase(end, now), SubscriptionPhase.active);
      expect(SubscriptionEnd.daysLeft(end, DateTime.utc(2026, 12, 18, 18, 0, 1)), 0, reason: '00:00:01 19.12 по Бишкеку');
      expect(SubscriptionEnd.daysLeft(DateTime(2027, 1, 2).toUtc(), DateTime.utc(2026, 12, 19, 6)), 14, reason: 'через конец года');
    });

    test('льгота 3 дня: до конца 3-го дня по Бишкеку, потом вышла', () {
      final end = SubscriptionEnd.parse('2026-12-19')!;
      // 00:00 20.12 по Бишкеку — льгота, 3 дня; 22.12 — последний, 1 день; 00:00 23.12 — вышла
      expect(SubscriptionEnd.phase(end, DateTime.utc(2026, 12, 19, 18, 0)), SubscriptionPhase.grace);
      expect(SubscriptionEnd.graceDaysLeft(end, DateTime.utc(2026, 12, 19, 18, 0)), 3);
      expect(SubscriptionEnd.graceDaysLeft(end, DateTime.utc(2026, 12, 21, 3)), 2);
      expect(SubscriptionEnd.graceDaysLeft(end, DateTime.utc(2026, 12, 22, 17, 59)), 1);
      expect(SubscriptionEnd.phase(end, DateTime.utc(2026, 12, 22, 17, 59)), SubscriptionPhase.grace);
      expect(SubscriptionEnd.phase(end, DateTime.utc(2026, 12, 22, 18, 0)), SubscriptionPhase.expired);
      expect(SubscriptionEnd.graceDaysLeft(end, DateTime.utc(2026, 12, 22, 18, 0)), 0);
      expect(SubscriptionEnd.phase(end, DateTime.utc(2026, 12, 19, 17, 59)), SubscriptionPhase.active);
    });

    test('ступени 7/3/1 — как BillingAccess.ReminderStep кассы (BillingApiTests.ReminderSteps_7_3_1_AndExpired)', () {
      const want = {30: 0, 8: 0, 7: 7, 4: 7, 3: 3, 2: 3, 1: 1, 0: 1, -1: -1};
      for (final e in want.entries) {
        expect(SubscriptionEnd.reminderStep(e.key), e.value, reason: 'дней до конца: ${e.key}');
      }
    });

    test('apply: ответ компании → дата аккаунта; нет поля — даты нет; чужой аккаунт не видит чужую дату', () {
      expect(SubscriptionEnd.apply('o@x.kg', {'end_date': '2026-12-25'}), SubscriptionEnd.parse('2026-12-25'));
      expect(SubscriptionEnd.endFor('o@x.kg'), SubscriptionEnd.parse('2026-12-25'));
      expect(SubscriptionEnd.endFor('k@x.kg'), isNull);
      expect(SubscriptionEnd.apply('o@x.kg', {'name': 'Нур'}), isNull);
      expect(SubscriptionEnd.endFor('o@x.kg'), isNull);
      expect(SubscriptionEnd.apply('o@x.kg', 'не словарь'), isNull);
    });
  });

  group('«сейчас» не меньше серверного времени', () {
    setUp(ServerClock.reset);
    tearDown(ServerClock.reset);

    test('часы телефона назад — срок не продлевается: берётся последнее серверное время из Date успешного ответа', () {
      final phoneBack = DateTime.utc(2026, 12, 10, 12);
      expect(SubscriptionEnd.now(phoneNow: phoneBack), phoneBack, reason: 'серверного времени ещё нет — часы телефона');
      ServerClock.note('Sat, 19 Dec 2026 10:00:00 GMT', phoneNow: DateTime.utc(2026, 12, 19, 10));
      expect(SubscriptionEnd.now(phoneNow: phoneBack), DateTime.utc(2026, 12, 19, 10));
      final end = SubscriptionEnd.parse('2026-12-17')!;
      expect(SubscriptionEnd.phase(end, SubscriptionEnd.now(phoneNow: phoneBack)), SubscriptionPhase.grace, reason: 'по часам телефона было бы «действует»');
      // телефон впереди сервера — берём телефон (граница только снизу)
      expect(SubscriptionEnd.now(phoneNow: DateTime.utc(2026, 12, 20)), DateTime.utc(2026, 12, 20));
      // граница не откатывается назад
      ServerClock.note('Mon, 01 Dec 2026 10:00:00 GMT', phoneNow: DateTime.utc(2026, 12, 1, 10));
      expect(ServerClock.lastServerUtc, DateTime.utc(2026, 12, 19, 10));
    });

    test('ответ с ошибкой границу не двигает; граница хранится на телефоне и поднимается после перезапуска', () async {
      ServerClock.note('Sat, 19 Dec 2026 10:00:00 GMT', phoneNow: DateTime.utc(2026, 12, 19, 10), floor: false);
      expect(ServerClock.lastServerUtc, isNull);

      ServerClock.note('Sat, 19 Dec 2026 10:00:00 GMT', phoneNow: DateTime.utc(2026, 12, 19, 10));
      srv.endDate = _in(10);
      await SubscriptionEnd.ensure(srv, db, 'o@x.kg', force: true);
      // перезапуск: память пуста, часы телефона ушли назад
      ServerClock.reset();
      SubscriptionEnd.debugReset();
      srv.offline = true;
      await SubscriptionEnd.ensure(srv, db, 'o@x.kg');
      expect(ServerClock.lastServerUtc, DateTime.utc(2026, 12, 19, 10), reason: 'прочитано с телефона');
      expect(SubscriptionEnd.now(phoneNow: DateTime.utc(2026, 1, 1)), DateTime.utc(2026, 12, 19, 10));
    });
  });

  group('чтение с сервера и память телефона', () {
    test('ensure: берёт end_date, сохраняет, при обрыве связи остаётся последняя известная дата', () async {
      srv.endDate = _in(10);
      await SubscriptionEnd.ensure(srv, db, 'o@x.kg', force: true);
      expect(SubscriptionEnd.endFor('o@x.kg'), SubscriptionEnd.parse(_in(10)));
      expect(srv.companyCalls, 1);
      // не чаще раза в 6 часов
      await SubscriptionEnd.ensure(srv, db, 'o@x.kg');
      expect(srv.companyCalls, 1);
      // новый запуск: память пуста, сервера нет — дата берётся из памяти телефона
      SubscriptionEnd.debugReset();
      srv.offline = true;
      await SubscriptionEnd.ensure(srv, db, 'o@x.kg');
      expect(SubscriptionEnd.endFor('o@x.kg'), SubscriptionEnd.parse(_in(10)), reason: 'офлайн — последняя известная дата');
      // другой аккаунт чужой даты не получает
      await SubscriptionEnd.ensure(srv, db, 'k@x.kg');
      expect(SubscriptionEnd.endFor('k@x.kg'), isNull);
    });

    test('сервер перестал присылать дату — строка пропадает и из памяти', () async {
      srv.endDate = _in(5);
      await SubscriptionEnd.ensure(srv, db, 'o@x.kg', force: true);
      srv.endDate = null;
      await SubscriptionEnd.ensure(srv, db, 'o@x.kg', force: true);
      expect(SubscriptionEnd.endFor('o@x.kg'), isNull);
      SubscriptionEnd.debugReset();
      srv.offline = true;
      await SubscriptionEnd.ensure(srv, db, 'o@x.kg');
      expect(SubscriptionEnd.endFor('o@x.kg'), isNull);
    });
  });

  group('плашка', () {
    void phone(WidgetTester t, {Size logical = const Size(360, 780), double scale = 1.0}) {
      t.view.physicalSize = logical * 2;
      t.view.devicePixelRatio = 2.0;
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
        t.platformDispatcher.clearTextScaleFactorTestValue();
      });
    }

    Future<void> show(WidgetTester t, Session s, String? end, {String lang = 'ru', Size logical = const Size(360, 780), double scale = 1.0}) async {
      phone(t, logical: logical, scale: scale);
      srv.endDate = end;
      if (end != null) SubscriptionEnd.apply(OutboxMeta.ownerOf(s), {'end_date': end});
      await t.pumpWidget(
        ProviderScope(
          overrides: [databaseProvider.overrideWithValue(db), apiProvider.overrideWithValue(srv), sessionProvider.overrideWith(() => _As(s))],
          child: MaterialApp(
            theme: buildTheme(dark: false),
            locale: Locale(lang),
            supportedLocales: AppLocalizations.supportedLocales,
            localizationsDelegates: const [AppLocalizations.delegate, GlobalMaterialLocalizations.delegate, GlobalWidgetsLocalizations.delegate, GlobalCupertinoLocalizations.delegate],
            home: const Scaffold(body: SingleChildScrollView(child: SubscriptionBanner(margin: EdgeInsets.all(16)))),
          ),
        ),
      );
      await t.pumpAndSettle();
    }

    final card = find.byKey(const Key('subBanner'));
    final line = find.byKey(const Key('subBannerLine'));

    testWidgets('больше 7 дней — только тонкая строка «Подписка до ДД.ММ.ГГГГ»', (t) async {
      final end = _in(20);
      await show(t, _owner, end);
      expect(card, findsNothing);
      expect(line, findsOneWidget);
      expect(find.text('Подписка до ${SubscriptionEnd.format(SubscriptionEnd.parse(end)!)}'), findsOneWidget);
    });

    testWidgets('7 / 3 / 1 день и сегодня — карточка с напоминанием и кнопкой «Оплатить»', (t) async {
      for (final (days, text) in [(7, 'через 7 дн.'), (3, 'через 3 дн.'), (1, 'завтра'), (0, 'сегодня')]) {
        SubscriptionEnd.debugReset();
        await show(t, _owner, _in(days));
        expect(card, findsOneWidget, reason: 'дней: $days');
        expect(find.textContaining(text), findsOneWidget, reason: 'дней: $days');
        expect(find.byKey(const Key('subBannerPay')), findsOneWidget);
      }
    });

    testWidgets('льгота после окончания — «Подписка закончилась … оплатите, осталось N дн.», без крестика', (t) async {
      for (final (back, left) in [(1, 3), (2, 2), (3, 1)]) {
        SubscriptionEnd.debugReset();
        final end = _in(-back);
        await show(t, _owner, end);
        expect(card, findsOneWidget, reason: 'дней назад: $back');
        final d = SubscriptionEnd.formatShort(SubscriptionEnd.parse(end)!);
        expect(find.text('Подписка закончилась $d — оплатите, осталось $left дн.'), findsOneWidget, reason: 'дней назад: $back');
        expect(find.byKey(const Key('subBannerClose')), findsNothing);
      }
    });

    testWidgets('льгота вышла — карточка «Подписка истекла» без крестика', (t) async {
      await show(t, _owner, _in(-4));
      expect(card, findsOneWidget);
      expect(find.text('Подписка истекла'), findsOneWidget);
      expect(find.byKey(const Key('subBannerClose')), findsNothing);
      expect(find.byKey(const Key('subBannerPay')), findsOneWidget);
    });

    testWidgets('крестик убирает карточку до следующего запуска, строка с датой остаётся', (t) async {
      await show(t, _admin, _in(3));
      expect(card, findsOneWidget);
      await t.tap(find.byKey(const Key('subBannerClose')));
      await t.pumpAndSettle();
      expect(card, findsNothing);
      expect(line, findsOneWidget);
    });

    testWidgets('кнопка «Оплатить» и строка открывают экран оплаты', (t) async {
      await show(t, _owner, _in(1));
      await t.tap(find.byKey(const Key('subBannerPay')));
      await t.pumpAndSettle();
      expect(find.byType(SubscriptionScreen), findsOneWidget);
    });

    testWidgets('кассиру — ничего, и сервер о сроке не спрашивается', (t) async {
      await show(t, _cashier, _in(1));
      expect(card, findsNothing);
      expect(line, findsNothing);
      expect(srv.companyCalls, 0);
    });

    testWidgets('нет даты в ответе сервера — плашки нет', (t) async {
      await show(t, _owner, null);
      expect(card, findsNothing);
      expect(line, findsNothing);
    });

    for (final lang in ['ru', 'ky', 'uz', 'en', 'tr']) {
      for (final size in const [Size(360, 780), Size(1336, 751)]) {
        testWidgets('5 языков, без налезания: $lang · ${size.width.toInt()} dp, крупный шрифт', (t) async {
          for (final days in [20, 3, -1, -4]) {
            SubscriptionEnd.debugReset();
            await show(t, _owner, _in(days), lang: lang, logical: size, scale: 1.4);
            expect(t.takeException(), isNull, reason: '$lang · $days дн.');
            final box = t.getRect(days == 20 ? line : card);
            expect(box.left, greaterThanOrEqualTo(0));
            expect(box.right, lessThanOrEqualTo(size.width + 0.5), reason: 'вылезает за экран: $lang · ${size.width}');
            // кнопка и текст внутри карточки не налезают друг на друга
            if (days != 20) {
              final pay = t.getRect(find.byKey(const Key('subBannerPay')));
              final txt = t.getRect(find.byKey(const Key('subBannerText')));
              expect(txt.bottom, lessThanOrEqualTo(pay.top), reason: 'текст налезает на кнопку: $lang · $days');
            }
          }
        });
      }
    }
  });

  group('предел работы без связи', () {
    test('из тарифа сервера (offline_max_days в plan или в plan.limits), иначе 60 часов', () {
      Duration lim(Object? plan) => PlanInfo.parse({'plan': plan}).offlineMax;
      expect(lim({'code': 'start'}), const Duration(hours: 60));
      expect(lim({'code': 'start', 'offline_max_days': 7}), const Duration(days: 7));
      expect(lim({'code': 'mini', 'limits': {'offline_max_days': 3}}), const Duration(days: 3));
      expect(lim({'code': 'start', 'offline_max_days': '5'}), const Duration(days: 5));
      for (final bad in [0, -2, 400, 'много', null]) {
        expect(lim({'code': 'start', 'offline_max_days': bad}), const Duration(hours: 60), reason: '$bad');
      }
      expect(PlanInfo.none.offlineMax, const Duration(hours: 60));
    });

    test('предел переживает кэш плана', () {
      final plan = PlanInfo.parse({'plan': {'code': 'start', 'offline_max_days': 4}});
      expect(PlanInfo.parse({'plan': plan.toJson()}).offlineMax, const Duration(days: 4));
    });
  });
}
