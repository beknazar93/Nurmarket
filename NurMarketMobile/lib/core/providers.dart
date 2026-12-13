import 'dart:async';
import 'dart:convert';

import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../features/admin/quotes_store.dart';
import '../features/ops/ops_repository.dart';
import '../features/payment/sales_repository.dart';
import '../features/sale/cart.dart';
import '../features/sale/catalog_repository.dart';
import '../features/sale/variant_service.dart';
import '../features/shift/shift_repository.dart';
import '../features/stock/product_packages.dart' show PiecePack;
import '../features/stock/stock_repository.dart';
import 'api/api_client.dart';
import 'api/checkout_device.dart';
import 'api/server_capabilities.dart';
import 'modules/func_modules.dart';
import 'api/session_store.dart';
import 'db/database.dart';
import 'ai/ai_language.dart';
import 'language_pack.dart';
import 'shop_mode.dart';
import 'ai/ai_access.dart';
import 'ai/vision.dart';
import 'sync/account_reset.dart';
import 'sync/background_sync.dart';
import 'sync/account_switch.dart';
import 'sync/outbox_meta.dart';
import 'sync/sync_service.dart';
import 'util/audit.dart';
import '../features/payment/debt_access.dart';
import '../features/payment/payment_qr.dart';
import '../features/scan/code_lookup.dart';
import '../core/ai/cam_aliases.dart';

final databaseProvider = Provider<AppDatabase>((ref) => throw UnimplementedError('задаётся в main'));
final sessionStoreProvider = Provider<SessionStore>((ref) => SessionStore());
final apiProvider = Provider<ApiClient>((ref) => ApiClient(ref.watch(sessionStoreProvider)));

final catalogRepoProvider = Provider((ref) => CatalogRepository(ref.watch(apiProvider), ref.watch(databaseProvider)));

/// 2026-10-31 (одежда): варианты товара (размер/цвет) на телефоне.
final variantServiceProvider = Provider((ref) => VariantService(ref.watch(apiProvider), ref.watch(databaseProvider)));
final shiftRepoProvider = Provider((ref) => ShiftRepository(ref.watch(apiProvider)));
final salesRepoProvider = Provider((ref) => SalesRepository(ref.watch(apiProvider), ref.watch(databaseProvider)));
final stockRepoProvider = Provider((ref) => StockRepository(ref.watch(apiProvider), ref.watch(databaseProvider)));
final opsRepoProvider = Provider((ref) => OpsRepository(ref.watch(apiProvider), ref.watch(databaseProvider)));
final syncProvider = Provider((ref) {
  // 2026-12-11 (живая проверка: опрос ленты каталога слишком частый): сервис пересоздаётся, когда сбрасываются репозитории аккаунта
  // (resetAccountProviders); прежний должен остановить свой таймер, иначе тикают два сервиса и каждый опрашивает ленту
  final svc = SyncService(
    db: ref.watch(databaseProvider),
    sales: ref.watch(salesRepoProvider),
    stock: ref.watch(stockRepoProvider),
    catalog: ref.watch(catalogRepoProvider),
    // 2026-10-22 (мобилка, деньги, К-6): очередь отправляет только записи аккаунта текущего входа.
    owner: () => OutboxMeta.ownerOf(ref.read(apiProvider).session),
    // 2026-10-21: КП и счета без связи уходят в общий список фоном (только если есть неотправленные).
    quotes: () => ref.read(quotesStoreProvider).sync(onlyIfDirty: true),
    // 2026-10-30 (оптимизация, п. 14): фоновая отправка (Android) — разовая задача только пока есть неотправленное
    onUnsentChanged: (has) => has ? BackgroundSync.schedule() : BackgroundSync.cancel(),
    // 2026-11-06 (аудит №5, М7-08): шаг весов компании не получили — просим признаки ещё раз на следующем проходе
    refreshCapabilities: () async {
      final api = ref.read(apiProvider);
      if (api.session != null) await ServerCapabilities.refresh(api, ref.read(databaseProvider), OutboxMeta.ownerOf(api.session));
    },
  );
  ref.onDispose(svc.stop);
  return svc;
});

/// 2026-10-29 (полная изоляция аккаунтов): считаются только неотправленные записи ВХОДА (аккаунта), а не всего телефона —
/// записи другого аккаунта (если остались после истёкшего входа) под этим входом не показываются и не отправляются.
final pendingCountProvider = StreamProvider<int>((ref) {
  final db = ref.watch(databaseProvider);
  final me = OutboxMeta.ownerOf(ref.watch(sessionProvider));
  // 2026-10-30 (оптимизация, п. 1): раньше — вся таблица очереди (с телами чеков) на каждую её запись; теперь только ждущие
  // записи (индекс по статусу), а изменения без смены числа дальше не идут (distinct).
  // 2026-11-01 (аудит 10 из 10, М-07): счёт делает SQL (JSON1), тела чеков в основной изолят не переносятся и не разбираются.
  return (() async* {
    final legacy = await db.getSetting(OutboxMeta.legacyOwnerSetting);
    yield* db.watchPendingCountFor(me, legacyOwner: legacy);
  })().distinct();
});

// ------------------------------------------------------------------ загрузка данных аккаунта

/// 2026-10-29 (полная изоляция аккаунтов, уточнение владельца): после входа с сервера подтягиваются данные ЭТОГО аккаунта —
/// профиль и права, компания, доступ к ИИ и его ключи, правила компании, должники, смена. Пока идёт — «Загружаем данные
/// аккаунта…» (экран входа и главная), не вышло — понятная ошибка с «Повторить».
class AccountLoadState {
  final bool loading;
  final int done;
  final int total;

  /// Хоть один шаг не загрузился (нет связи, ошибка сервера) — на главной плашка «Повторить».
  final bool failed;
  const AccountLoadState({this.loading = false, this.done = 0, this.total = 0, this.failed = false});
}

class AccountLoadController extends Notifier<AccountLoadState> {
  @override
  AccountLoadState build() => const AccountLoadState();
  void set(AccountLoadState s) => state = s;
}

final accountLoadProvider = NotifierProvider<AccountLoadController, AccountLoadState>(AccountLoadController.new);

// ------------------------------------------------------------------ сессия

class SessionController extends Notifier<Session?> {
  @override
  Session? build() => null;

  ApiClient get _api => ref.read(apiProvider);
  SessionStore get _store => ref.read(sessionStoreProvider);

  Future<bool> restore() async {
    final s = await _store.load();
    if (s == null) return false;
    _api.attach(s);
    state = s;
    // 2026-10-22 (мобилка, деньги, К-6): записи очереди без владельца (до обновления) — этого, сохранённого входа.
    await _claimLegacyQueue(s);
    unawaited(ref.read(cartProvider.notifier).restoreDraft()); // 2026-10-26 (П3, В-1): незавершённый чек после запуска
    // Реквизиты для чека у входов до 13.10 не сохранены — подтягиваем в фоне, вход не ждёт.
    if (s.companyInn.isEmpty && s.companyAddress.isEmpty) unawaited(_refreshCompany());
    // 13.10: доступы сотрудника — при каждом запуске (владелец мог их поменять на сайте), вход не ждёт.
    unawaited(refreshProfile());
    unawaited(refreshLanguagePack()); // 2026-11-05: пакет «Язык» — обновить с сервера; потеряли пакет — платный язык сбросится на русский
    // 2026-11-05 (сервер ceba67c): признаки сервера — сначала последний известный список этого аккаунта (офлайн-старт считает чек по тем же правилам),
    // потом свежий с сервера в фоне (список отдаётся только после входа)
    // 2026-12-11 (холодный старт): два чтения кэша из базы — одновременно, а не одно за другим (запуск ждёт их до первого кадра)
    await Future.wait([
      ServerCapabilities.loadCached(ref.read(databaseProvider), OutboxMeta.ownerOf(s)),
      FuncModules.loadCached(ref.read(databaseProvider), OutboxMeta.ownerOf(s)),
    ]);
    unawaited(ServerCapabilities.refresh(_api, ref.read(databaseProvider), OutboxMeta.ownerOf(s)));
    return true;
  }

  /// 2026-11-05 (языковой пакет): спросить сервер о пакете «Язык»; изменился — пересчитать язык (потеря пакета → русский).
  Future<void> refreshLanguagePack() async {
    final s = state;
    if (s == null) return;
    final before = LanguagePackGate.granted;
    final now = await LanguagePackGate.refresh(_api, ref.read(databaseProvider), OutboxMeta.ownerOf(s));
    if (now != null && now != before) await ref.read(prefsProvider.notifier).load();
  }

  /// 2026-10-28 (сотрудники): «Имя Фамилия» из профиля; пусто — null (прежнее имя остаётся).
  static String? _nameOf(Map<String, dynamic> u) {
    final n = [str(u, 'first_name'), str(u, 'last_name')].whereType<String>().join(' ').trim();
    return n.isNotEmpty ? n : str(u, 'full_name');
  }

  /// Роль и доступы (can_view_*) из api/users/profile/. Без связи — остаются прежние.
  /// true — профиль получен с сервера (2026-10-29: нужен шагу «Загружаем данные аккаунта»).
  Future<bool> refreshProfile() async {
    try {
      final profile = await _api.get('api/users/profile/');
      final cur = state;
      if (cur == null || profile is! Map) return false;
      final user = (profile['user'] is Map ? profile['user'] : profile) as Map;
      final u = user.cast<String, dynamic>();
      CheckoutDevice.branch = CheckoutDevice.branchOf(profile.cast<String, dynamic>(), u); // 2026-11-05: филиал сотрудника — в тело чека (checkout_branch)
      final s = cur.copyWith(
        // 2026-10-27: номер пользователя подгружается, если при входе профиль не загрузился (нужен для списка «Доступ к ИИ»)
        userId: cur.userId.isEmpty ? (str(u, 'id') ?? '') : cur.userId,
        // 2026-10-28 (сотрудники): имя в шапке/чеках обновляется, если владелец поменял его на сайте или в карточке сотрудника
        userName: _nameOf(u) ?? cur.userName,
        role: str(u, 'role_display') ?? str(u, 'role') ?? cur.role,
        roleCode: str(u, 'role') ?? '', // 2026-12-05: плашка «укажите номер телефона» — только role = owner или admin
        isOwner: u['is_owner'] == true || str(u, 'role') == 'owner',
        perms: Session.extractPerms(profile),
      );
      // 2026-10-30 (оптимизация, п. 9): профиль не изменился — ни записи в защищённое хранилище (Keystore, 30–150 мс), ни нового
      // Session (он перестраивал ~20 наблюдателей в первые кадры каждого запуска)
      if (_sameProfile(cur, s)) return true;
      await _store.save(s);
      state = s;
      return true;
    } catch (e) {
      Audit.log('error', 'providers: SessionController.refreshProfile: $e'); // 2026-12-11 (аудит раунда 4, О-1): раньше молча; поведение прежнее
      return false; // без связи — в следующий запуск
    }
  }

  static bool _sameProfile(Session a, Session b) {
    if (a.userId != b.userId || a.userName != b.userName || a.role != b.role || a.roleCode != b.roleCode || a.isOwner != b.isOwner) return false;
    final x = a.perms, y = b.perms;
    if (x == null || y == null) return x == y;
    return x.length == y.length && Set.of(x).containsAll(y);
  }

  Future<bool> _refreshCompany() async {
    try {
      final company = (await _api.getShared('api/users/company/')) as Map<String, dynamic>;
      final cur = state;
      if (cur == null) return false;
      final s = cur.copyWith(
        companyName: str(company, 'name') ?? cur.companyName,
        companyInn: str(company, 'inn') ?? '',
        companyAddress: str(company, 'address') ?? '',
      );
      await _store.save(s);
      state = s;
      return true;
    } catch (e) {
      Audit.log('error', 'providers: SessionController._refreshCompany: $e'); // 2026-12-11 (аудит раунда 4, О-1): раньше молча; поведение прежнее
      return false; // без связи — в следующий запуск
    }
  }

  /// Вход: токены → профиль (имя, роль) → компания. Тот же логин, что на кассе и в вебе.
  /// 2026-11-26 (слоты устройств): вход всегда с device_key установки (тот же, что в чеке) — на тарифе «Мини» без него сервер отвечает 400;
  /// [replaceDevice] — кассир согласился отключить другой телефон (409 device_slot_taken).
  Future<void> login(String email, String password, {bool replaceDevice = false}) async {
    await _api.login(email, password, deviceKey: await CheckoutDevice.key(ref.read(databaseProvider)), deviceName: CheckoutDevice.deviceName, replaceDevice: replaceDevice);
    var s = _api.session!;
    _profileLoaded = false;
    _companyLoaded = false;
    String? serverLang; // 2026-10-29: язык интерфейса аккаунта с сервера — для первого входа
    // 2026-12-11 (живая проверка: вход 7–9 с): профиль и компания друг от друга не зависят (нужен только токен) — идут одновременно,
    // а не друг за другом; компания — общий запрос (ApiClient.getShared), её же потом читают «Режим магазина» и признаки сервера.
    Future<Map<String, dynamic>?> fetchMap(Future<dynamic> f) async {
      try {
        return (await f) as Map<String, dynamic>;
      } on ApiException {
        return null; // не загрузилось — входим без этих данных (профиль: логин вместо имени; компания: не критично)
      }
    }

    final got = await Future.wait([fetchMap(_api.get('api/users/profile/')), fetchMap(_api.getShared('api/users/company/'))]);
    final profile = got[0];
    final company = got[1];
    if (profile != null) {
      final user = (profile['user'] is Map ? profile['user'] : profile) as Map;
      final u = user.cast<String, dynamic>();
      CheckoutDevice.branch = CheckoutDevice.branchOf(profile, u); // 2026-11-05: филиал сотрудника — в тело чека (checkout_branch)
      final name = [str(u, 'first_name'), str(u, 'last_name')].whereType<String>().join(' ').trim();
      s = s.copyWith(
        userId: str(u, 'id') ?? '',
        userName: name.isNotEmpty ? name : (str(u, 'full_name') ?? s.email),
        role: str(u, 'role_display') ?? str(u, 'role') ?? '',
        roleCode: str(u, 'role') ?? '', // 2026-12-05: плашка «укажите номер телефона» — только role = owner или admin
        isOwner: u['is_owner'] == true || str(u, 'role') == 'owner',
        perms: Session.extractPerms(profile),
      );
      _profileLoaded = true;
      final lang = (str(u, 'language') ?? str(u, 'lang') ?? '').trim().toLowerCase();
      if (const {'ru', 'ky', 'en', 'tr', 'uz'}.contains(lang)) serverLang = lang; // 2026-11-05: платный язык без пакета отсеивается ниже
    }
    if (company != null) {
      s = s.copyWith(companyName: str(company, 'name') ?? '', companyInn: str(company, 'inn') ?? '', companyAddress: str(company, 'address') ?? '');
      _companyLoaded = true;
    }
    _api.attach(s);
    await _store.save(s);
    final db = ref.read(databaseProvider);
    final owner = OutboxMeta.ownerOf(s);
    // 2026-10-22 (мобилка, деньги): вошли другим аккаунтом — чек и смена прошлого входа не переходят к новому
    // (после истечения сессии тем же логином набранный чек остаётся).
    final last = await db.getSetting(_lastOwnerKey);
    // 2026-10-29 (срочно): другой аккаунт — товары, остатки и настройки каталога прошлого аккаунта стираются, репозиторий каталога
    // пересоздаётся (курсор ленты, замок загрузки), фоновая задача очереди перепривязывается к новому входу (app.dart).
    // 2026-10-29 («ничего не должно остаться»): на телефоне остались данные другого аккаунта (выход не делали) — стираются целиком.
    var wiped = false;
    if (await AccountSwitch.prepare(db, owner)) {
      wiped = true;
      resetAccountProviders(ref);
    }
    // 2026-11-05 (языковой пакет): состояние пакета «Язык» этого аккаунта — до выбора языка. Нет пакета — только ru и ky.
    await LanguagePackGate.loadCached(db, owner);
    // 2026-11-05 (сервер ceba67c): признаки сервера этого аккаунта (смена аккаунта — список прошлого сбрасывается); сбой не мешает входу и не запоминается
    await ServerCapabilities.loadCached(db, owner);
    await FuncModules.loadCached(db, owner); // 2026-12-10: модули-функции (последний ответ этого аккаунта)
    // 2026-12-11: языковой пакет и признаки сервера — независимые запросы, идут одновременно (оба не бросают ошибок наружу)
    await Future.wait([LanguagePackGate.refresh(_api, db, owner), ServerCapabilities.refresh(_api, db, owner, sharedCompany: true)]);
    unawaited(FuncModules.refresh(_api, db, owner)); // 2026-12-10: модули-функции — фоном, вход не ждёт
    // язык интерфейса нового аккаунта — с сервера (если прислал и пользователь сам не выбирал на экране входа)
    // 2026-11-05: платный язык из профиля сервера без пакета не включаем
    if (serverLang != null && LanguagePackGate.isAvailable(serverLang) && (await db.getSetting('ui.lang') ?? '').isEmpty) {
      await db.setSetting('ui.lang', serverLang);
    }
    if (wiped || serverLang != null || !LanguagePackGate.isAvailable(ref.read(prefsProvider).locale.languageCode)) {
      await ref.read(prefsProvider.notifier).load();
    }
    if (last != null && last.isNotEmpty && last != owner) {
      ref.read(cartProvider.notifier).clear(force: true); // 2026-11-05 (М4-01): смена аккаунта чистит чек всегда
      ref.read(shiftProvider.notifier).reset();
    }
    await db.setSetting(_lastOwnerKey, owner);
    await _claimLegacyQueue(s);
    state = s;
    unawaited(ref.read(cartProvider.notifier).restoreDraft()); // 2026-10-26 (П3, В-1): вошли после истечения сессии — чек на месте
    await loadAccountData();
  }

  bool _profileLoaded = false;
  bool _companyLoaded = false;

  /// 2026-10-29 (полная изоляция аккаунтов, уточнение владельца): подтянуть с сервера данные ЭТОГО аккаунта. Каждый шаг ограничен по
  /// времени, сбой одного не мешает остальным. Каталог и клиенты грузятся фоном (SyncService.start при входе) — здесь только то, без чего
  /// экраны покажут чужое или пустое. Вызывается при входе и по «Повторить» на главной.
  /// 2026-12-11 (живая проверка 11.12: плашка «Данные аккаунта загрузились не полностью» висела постоянно, «Повторить» не помогало, после перезапуска её нет):
  /// 1) ПРИЧИНА — шаг «смена» читал `ref.read(sessionProvider)` внутри самого SessionController; в debug/profile-сборке riverpod бросает
  ///    «A provider cannot depend on itself», шаг падал на каждом входе и каждом «Повторить» (после перезапуска загрузка не запускается — плашки нет);
  /// 2) ИИ, общие настройки и должники — необязательные шаги (сбой пишется в журнал, плашки нет, перечитаются при первом обращении);
  /// 3) «Повторить» гонял все шесть шагов заново — теперь повторяются только упавшие;
  /// 4) шаги шли строго по очереди (7–9 с на входе) — после профиля и компании остальные идут одновременно.
  /// [onlyFailed] — повторить только шаги, упавшие в прошлый раз (если упавших нет — все).
  Future<void> loadAccountData({bool onlyFailed = false}) {
    final running = _accountLoad;
    if (running != null) return running;
    final f = _loadAccountData(onlyFailed: onlyFailed).whenComplete(() => _accountLoad = null);
    return _accountLoad = f;
  }

  Future<void>? _accountLoad;

  /// Имена шагов, которые не загрузились в последний раз (необязательные тоже — «Повторить» перезапустит и их).
  final Set<String> _failedSteps = {};

  Future<void> _loadAccountData({required bool onlyFailed}) async {
    final load = ref.read(accountLoadProvider.notifier);
    final api = ref.read(apiProvider);
    final db = ref.read(databaseProvider);
    // (имя, обязательный ли, действие). true — загружено. Обязательные: профиль, компания, смена — без них экраны покажут чужое или пустое.
    final all = <(String, bool, Future<bool> Function())>[
      ('profile', true, () async => _profileLoaded || await refreshProfile()),
      ('company', true, () async => _companyLoaded || await _refreshCompany()),
      ('ai', false, () async {
        // доступ к ИИ (кому разрешён, лимит) и ключи ИИ своего аккаунта
        await ref.read(aiAccessRepoProvider).load(force: onlyFailed); // при входе — общий запрос уже идёт; по «Повторить» — спросить заново
        final ok = AiAccessRepository.lastLoadFromServer;
        try {
          await ref.read(visionProvider).key().timeout(const Duration(seconds: 8));
        } catch (_) {
          // нет права на ИИ, ключа нет или он не успел — это тоже загруженный ответ
        }
        return ok;
      }),
      ('settings', false, () async {
        // настройки компании: правила весов, долги, QR оплаты, названия камеры
        await ScaleRulesLoader.ensure(db, api);
        await CamAliases.ensure(db, api, force: true);
        await ref.read(debtAccessRepoProvider).load();
        await ref.read(payQrRepoProvider).load();
        // 2026-10-31: режим магазина компании (market_sphere) — не критично, без связи остаётся прежний
        unawaited(ref.read(prefsProvider.notifier).syncShopFromServer(shared: true)); // при входе — компания уже спрошена, общий ответ
        return true;
      }),
      ('debtors', false, () async {
        await ref.read(opsRepoProvider).debtors();
        return true;
      }),
      ('shift', true, () async {
        // 2026-12-11: ТОЧНАЯ ПРИЧИНА плашки — здесь было `ref.read(sessionProvider)` ВНУТРИ самого SessionController: в debug/profile-сборке riverpod
        // бросает «A provider cannot depend on itself», шаг падал на любом входе и при каждом «Повторить» (в release утверждения выключены — не видно)
        if (state?.cashboxId == null) return true; // касса ещё не выбрана — смену прочитает главная
        await ref.read(shiftProvider.notifier).refresh();
        return ref.read(shiftProvider).error == null;
      }),
    ];
    final steps = onlyFailed && _failedSteps.isNotEmpty ? [for (final x in all) if (_failedSteps.contains(x.$1)) x] : all;
    _failedSteps.clear();
    var failedRequired = false;
    var done = 0;
    load.set(AccountLoadState(loading: true, total: steps.length));
    Future<void> run((String, bool, Future<bool> Function()) step) async {
      var ok = true;
      Object? why;
      try {
        ok = await step.$3().timeout(const Duration(seconds: 20));
      } catch (e) {
        // нет прав на раздел (403) — не сбой загрузки; обрыв связи и ошибка сервера — сбой, на главной «Повторить»
        if (e is! ApiException || e.status == null || e.status! >= 500) {
          ok = false;
          why = e;
        }
      }
      if (state == null) return; // вышли во время загрузки
      if (!ok) {
        _failedSteps.add(step.$1);
        if (step.$2) failedRequired = true;
        unawaited(Audit.log('sync', 'Данные аккаунта: шаг «${step.$1}» не загрузился${why == null ? '' : ': $why'}'));
      }
      done++;
      load.set(AccountLoadState(loading: true, done: done, total: steps.length, failed: failedRequired));
    }

    // профиль и компания — первыми и по очереди (оба переписывают вход); остальное друг от друга не зависит — одновременно
    final first = [for (final x in steps) if (x.$1 == 'profile' || x.$1 == 'company') x];
    for (final x in first) {
      await run(x);
    }
    await Future.wait([for (final x in steps) if (x.$1 != 'profile' && x.$1 != 'company') run(x)]);
    if (state == null) return;
    load.set(AccountLoadState(done: steps.length, total: steps.length, failed: failedRequired));
  }

  static const _lastOwnerKey = AccountSwitch.lastOwnerKey;

  /// Записи очереди до 22.10 без владельца — аккаунта, который первым вошёл после обновления (до него там был он же).
  Future<void> _claimLegacyQueue(Session s) async {
    final db = ref.read(databaseProvider);
    final cur = await db.getSetting(OutboxMeta.legacyOwnerSetting);
    if (cur == null || cur.isEmpty) await db.setSetting(OutboxMeta.legacyOwnerSetting, OutboxMeta.ownerOf(s));
    if ((await db.getSetting(_lastOwnerKey) ?? '').isEmpty) await db.setSetting(_lastOwnerKey, OutboxMeta.ownerOf(s));
  }

  Future<void> chooseCashbox(Cashbox box) async {
    final s = state!.copyWith(cashboxId: box.id, cashboxName: box.name);
    _api.attach(s);
    await _store.save(s);
    state = s;
  }

  /// 2026-10-29 («Ничего не должно остаться от старого аккаунта!!»): выход стирает с телефона ВСЁ — очередь, настройки, товары,
  /// ключи, журналы, файлы. Вызывать только после окна «Есть неотправленные продажи» (logout_guard.dart): к этому моменту очередь
  /// отправлена, выгружена в файл или удаление подтверждено словом.
  Future<void> logout() async {
    ref.read(syncProvider).stop();
    await _store.clear();
    _api.attach(null);
    ref.read(cartProvider.notifier).clear(force: true); // 2026-11-05 (М4-01): выход чистит чек всегда
    await ref.read(cartProvider.notifier).flush();
    await LanguagePackGate.reset(ref.read(databaseProvider)); // 2026-11-05: пакет «Язык» прошлого аккаунта не действует
    FuncModules.reset(); // 2026-12-10: модули-функции прошлого аккаунта не действуют
    await ServerCapabilities.reset(ref.read(databaseProvider)); // 2026-11-05: признаки сервера и филиал прошлого аккаунта не действуют
    CheckoutDevice.branch = '';
    ref.read(shiftProvider.notifier).reset();
    ref.read(accountLoadProvider.notifier).set(const AccountLoadState());
    state = null;
    await AccountSwitch.wipeAll(ref.read(databaseProvider));
    resetAccountProviders(ref);
    await ref.read(prefsProvider.notifier).load(); // тема и язык — по умолчанию
  }

  /// 2026-10-22 (мобилка, деньги, К-5): сессия истекла (refresh-токен не обновился) — на вход, но набранный чек
  /// остаётся (после входа тем же логином он на месте), очередь ждёт входа и не уходит в «не принято».
  Future<void> expire() async {
    await _store.clear();
    _api.attach(null);
    ref.read(shiftProvider.notifier).reset();
    state = null;
  }
}

final sessionProvider = NotifierProvider<SessionController, Session?>(SessionController.new);

// ------------------------------------------------------------------ смена

class ShiftState {
  final ShiftInfo? shift;
  final bool loading;
  final String? error;

  /// 2026-10-22 (мобилка, деньги, К-1): на этой кассе открыта смена другого кассира — своей нет, откройте свою.
  final bool foreignShift;

  /// Смена взята из памяти телефона (нет связи) — итоги не обновлены.
  final bool cached;

  /// 2026-10-29 (аудит мобилки, п. 5): когда итоги смены в последний раз пришли с сервера. null — итогов нет вовсе (смена
  /// только из памяти телефона после перезапуска без связи): главная показывает «—», а не «0 сом · 0 чеков».
  final DateTime? fetchedAt;
  const ShiftState({this.shift, this.loading = false, this.error, this.foreignShift = false, this.cached = false, this.fetchedAt});
  bool get isOpen => shift != null;
}

class ShiftController extends Notifier<ShiftState> {
  @override
  ShiftState build() => const ShiftState();

  void reset() => state = const ShiftState();

  /// 2026-10-22 (мобилка, деньги, К-4): последняя известная смена — с аккаунтом и кассой. Раньше `shift.id` не стирался
  /// при закрытии, и без связи закрытая смена «оживала»: продажи шли в очередь с закрытой сменой, сервер отвечал 400.
  static const cacheKey = 'shift.id';

  String _owner() => OutboxMeta.ownerOf(ref.read(sessionProvider));

  Future<void> _remember(ShiftInfo shift) => ref
      .read(databaseProvider)
      .setSetting(cacheKey, jsonEncode({'id': shift.id, 'owner': _owner(), 'cashbox': shift.cashboxId ?? ref.read(sessionProvider)?.cashboxId}));

  Future<void> _forget() => ref.read(databaseProvider).setSetting(cacheKey, '');

  /// Смена из памяти — только этого аккаунта и этой кассы (старый формат «просто id» не берём: чья она, неизвестно).
  Future<String?> _cached() async {
    final raw = await ref.read(databaseProvider).getSetting(cacheKey);
    if (raw == null || raw.isEmpty || !raw.startsWith('{')) return null;
    try {
      final m = (jsonDecode(raw) as Map).cast<String, dynamic>();
      final box = ref.read(sessionProvider)?.cashboxId;
      if (m['owner'] != _owner() || (box != null && m['cashbox'] != null && m['cashbox'] != box)) return null;
      return m['id'] as String?;
    } catch (e) {
      Audit.log('error', 'providers: ShiftController._cached: $e'); // 2026-12-11 (аудит раунда 4, О-1): раньше молча; поведение прежнее
      return null;
    }
  }

  Future<void> refresh() async {
    final s = ref.read(sessionProvider);
    if (s == null) return;
    state = ShiftState(shift: state.shift, loading: true, foreignShift: state.foreignShift, cached: state.cached, fetchedAt: state.fetchedAt);
    try {
      final found = await ref.read(shiftRepoProvider).findShift(s.cashboxId, cashierId: s.userId);
      var shift = found.shift;
      // Своя смена на другой кассе — переходим на её кассу (как FindCashierShiftOnOtherCashbox кассы).
      if (shift != null && found.movedCashbox && shift.cashboxId != null) {
        await ref.read(sessionProvider.notifier).chooseCashbox(Cashbox(shift.cashboxId!, shift.cashboxName ?? s.cashboxName ?? ''));
      }
      state = ShiftState(shift: shift, foreignShift: shift == null && found.foreignOnThisCashbox, fetchedAt: DateTime.now());
      if (shift != null) {
        await _remember(shift);
      } else {
        await _forget();
      }
    } on ApiException catch (e) {
      // Без связи — работаем по последней известной СВОЕЙ смене (продажи уйдут в очередь с ней и временем продажи).
      final cached = state.shift == null ? await _cached() : null;
      state = ShiftState(
        shift: state.shift ?? (cached != null ? ShiftInfo(id: cached, cashboxId: s.cashboxId) : null),
        error: e.message,
        foreignShift: state.foreignShift,
        cached: true,
        fetchedAt: state.fetchedAt,
      );
    }
  }

  Future<void> open(double openingCash) async {
    final s = ref.read(sessionProvider)!;
    final ShiftInfo shift;
    try {
      shift = await ref.read(shiftRepoProvider).open(s.cashboxId!, openingCash);
    } on ApiException catch (e) {
      // 2026-12-11 (БЛ-6): `shift_already_open` — смена уже открыта (другим телефоном, повтором): перечитываем её, а не показываем ошибку
      if (e.code != 'shift_already_open') rethrow;
      await refresh();
      if (state.shift != null) return;
      rethrow;
    }
    state = ShiftState(shift: shift);
    Audit.log('shift', 'Смена открыта', amount: openingCash);
    await _remember(shift);
    await refresh();
  }

  /// 2026-12-10 (коды смены сервера, П0): перечитать смену, если её давно не проверяли (или ни разу). [maxAge] — «давно».
  /// Возврат в приложение и оплата зовут это, чтобы телефон не считал открытой смену, которую сервер уже закрыл (полночь, 24 часа).
  Future<void> refreshIfStale({Duration maxAge = const Duration(minutes: 5)}) async {
    if (state.loading) return;
    final at = state.fetchedAt;
    if (at != null && DateTime.now().difference(at) < maxAge) return;
    await refresh();
  }

  /// 2026-12-10 (П0): сервер прямо сказал «смена закрыта» (`shift_closed` / `shift_not_found` на оплате), а перечитать её не удалось —
  /// телефон больше не считает её открытой: состояние и память сбрасываются, на экранах появляется «Открыть смену».
  Future<void> markClosedByServer() async {
    await _forget();
    state = const ShiftState();
  }

  /// 2026-12-10 (коды смены сервера, П0): закрыть смену. Сервер уже закрыл её сам (400 `shift_already_closed`, `shift_closed`…) —
  /// это не ошибка: смена считается закрытой, состояние сбрасывается, результат несёт время и причину («Смена уже закрыта сервером в 00:00»).
  /// Ответ без кода (старый сервер) — сверка со списком открытых смен: нашей смены там нет = закрыта.
  Future<ShiftCloseResult> close(double? closingCash) async {
    final id = state.shift?.id;
    if (id == null) return const ShiftCloseResult();
    final repo = ref.read(shiftRepoProvider);
    try {
      await repo.close(id, closingCash);
    } on ApiException catch (e) {
      final byCode = e.isShiftAlreadyClosed || e.isShiftClosedRefusal;
      final noCode = e.code == null && (e.status == 400 || e.status == 404);
      if (!byCode && !(noCode && await repo.isNotOpen(id))) rethrow;
      final info = e.shiftCloseInfo;
      Audit.log('shift', 'Смена уже закрыта сервером${info?.reason.isNotEmpty == true ? ' (${info!.reason})' : ''}');
      await _forget();
      state = const ShiftState();
      return ShiftCloseResult(closedByServer: true, closedAt: info?.closedAt, reason: info?.reason ?? '');
    }
    Audit.log('shift', 'Смена закрыта', amount: closingCash);
    await _forget();
    state = const ShiftState();
    return const ShiftCloseResult();
  }
}

final shiftProvider = NotifierProvider<ShiftController, ShiftState>(ShiftController.new);

// ------------------------------------------------------------------ чек

class CartController extends Notifier<Cart> {
  @override
  Cart build() {
    // 2026-10-26 (живой аудит, П3, В-1): чек пишется в настройки телефона при каждом изменении — переживает перезапуск
    // приложения (Android выгружает его в фоне). Схема базы не меняется: обычная запись `cart.draft`.
    // 2026-11-02 (финальная приёмка, В-3): Riverpod вызывает listenSelf и при ПЕРВОМ построении (previous == null) — это не изменение чека.
    // Без пропуска запуск приложения писал пустой черновик и метку `cart.clearedAt`, и после падения между оплатой и очисткой ключ
    // проведённой продажи считался «зомби»: повторная оплата шла с новым ключом → вторая продажа. Метка ставится только при реальной очистке.
    listenSelf((prev, next) {
      if (prev == null) return;
      _persist(next);
    });
    ref.onDispose(() => _debounce?.cancel());
    return const Cart();
  }

  /// Незавершённый чек: {owner, ws, cart}. Привязан к аккаунту (как очередь, OutboxMeta.ownerOf); пустой чек = '' (стёрт).
  static const draftKey = 'cart.draft';
  Future<void> _writing = Future.value();

  /// 2026-10-29: дождаться записи черновика (выход стирает базу — отложенная запись не должна её воскресить).
  /// 2026-11-01 (аудит 10 из 10, М-22): сначала записывается отложенное состояние чека (см. [_persist]).
  Future<void> flush() {
    final t = _debounce;
    if (t != null && t.isActive) {
      t.cancel();
      _writeDraft(state);
    }
    return _writing;
  }

  /// 2026-11-01 (М-22): чек пишется в базу не на каждое нажатие, а через 300 мс после последнего изменения (длинный чек и
  /// частые «+» давали десятки записей в секунду). Пустой чек (очистка после оплаты) и [flush] при сворачивании — сразу.
  Timer? _debounce;
  static const _debounceFor = Duration(milliseconds: 300);

  void _persist(Cart cart) {
    _debounce?.cancel();
    if (cart.isEmpty) {
      _writeDraft(cart);
      return;
    }
    _debounce = Timer(_debounceFor, () => _writeDraft(state));
  }

  void _writeDraft(Cart cart) {
    try {
      final owner = OutboxMeta.ownerOf(ref.read(sessionProvider));
      if (!cart.isEmpty && owner.isEmpty) return; // сессии нет (истекла) — старый черновик не трогаем
      final value = cart.isEmpty
          ? ''
          : jsonEncode({'owner': owner, 'ws': wholesaleMode, 'cart': HeldCart(id: 'draft', at: DateTime.now(), note: '', cart: cart).toJson()});
      final db = ref.read(databaseProvider);
      // 2026-11-01 (М2-04): метка очистки чека — по ней отличают «зомби-ключ» проведённой продажи (SalesRepository._isZombie).
      // 2026-11-02 (аудит №2, М3-04): пустой черновик и метка пишутся ОДНОЙ транзакцией (падение между ними не оставляет пустой черновик без
      // метки), а метка — счётчик `cart.clearedSeq` (+1 при каждой очистке), а не время: перевод часов телефона на неё не влияет.
      // `cart.clearedAt` (время) остаётся для журнала.
      final clearedAt = cart.isEmpty ? DateTime.now().toIso8601String() : null;
      // записи идут по очереди, чтобы старое состояние не затёрло новое
      _writing = _writing.then((_) async {
        if (clearedAt == null) {
          await db.setSetting(draftKey, value);
          return;
        }
        await db.transaction(() async {
          await db.setSetting(draftKey, value);
          final seq = int.tryParse(await db.getSetting('cart.clearedSeq') ?? '') ?? 0;
          await db.setSetting('cart.clearedSeq', '${seq + 1}');
          await db.setSetting('cart.clearedAt', clearedAt);
        });
      }).catchError((_) {});
    } catch (e) {
      Audit.log('error', 'providers: CartController._writeDraft: $e'); // 2026-12-11 (аудит раунда 4, О-1): раньше молча; поведение прежнее
      // базы нет (например, в тесте без неё) — чек просто остаётся в памяти
    }
  }

  /// Вернуть незавершённый чек после запуска или входа: только своего аккаунта и только в пустой чек.
  Future<void> restoreDraft() async {
    try {
      final raw = await ref.read(databaseProvider).getSetting(draftKey);
      if (raw == null || raw.isEmpty) return;
      final m = (jsonDecode(raw) as Map).cast<String, dynamic>();
      if (m['owner'] != OutboxMeta.ownerOf(ref.read(sessionProvider))) return;
      if (!state.isEmpty) return;
      final held = HeldCart.fromJson((m['cart'] as Map).cast<String, dynamic>());
      if (held.cart.isEmpty) return;
      wholesaleMode = m['ws'] == true;
      state = held.cart;
    } catch (e) {
      Audit.log('error', 'providers: CartController.restoreDraft: $e'); // 2026-12-11 (аудит раунда 4, О-1): раньше молча; поведение прежнее
      // испорченный черновик — игнорируем, продавать это не мешает
    }
  }

  /// 13.10, «продажа оптом и в розницу»: в режиме «Опт» товар с оптовой ценой сразу идёт по опту.
  bool wholesaleMode = false;

  /// 2026-11-02 (аудит №2, М3-01): пока идёт оплата, состав чека заморожен — сканер или чужая команда не добавят товар в оплачиваемый чек
  /// (иначе итог, сдача, бонусы и журнал возвратов считались бы по изменённым строкам). Ставит экран оплаты; очистка после оплаты и
  /// обновление цен по ответу сервера работают всегда.
  bool frozen = false;

  bool get _autopartsShop {
    final prefs = ref.read(prefsProvider);
    return prefs.shopChosen && prefs.shop == ShopMode.autoparts;
  }

  /// [piece] — штука из упаковки (2026-10-27, М4): цена строки — цена штуки, в чек уходит sale_package_id; опт у штуки не действует.
  /// [packName] — название упаковки товара с поштучной опцией (подпись строки).
  void add(Product p, {double qty = 1, String? variantId, String? variantLabel, double? variantPrice, PiecePack? piece, String? packName}) {
    if (frozen) return;
    final line = CartLine(
      productId: p.id,
      // 2026-10-31 (одежда): «Футболка · M · Красный» — размер и цвет в названии строки (чек, очередь, история)
      name: variantLabel == null || variantLabel.isEmpty ? p.name : '${p.name} · $variantLabel',
      price: piece?.piecePrice ?? variantPrice ?? p.price,
      qty: qty,
      isWeight: p.isWeight,
      weightFlag: p.isWeightFlag,
      unit: piece == null ? p.unit : 'шт',
      wholesalePrice: variantId == null && piece == null ? p.wholesalePrice : 0,
      variantId: variantId,
      salePackageId: piece?.id,
      perPack: piece?.qty ?? 1,
      packName: packName,
      // 2026-11-28 (сфера «Автозапчасти»): номер детали (артикул) — в строке чека и на бумаге; в других сферах пусто, чек не меняется
      article: _autopartsShop && !p.isService ? (p.sku ?? '').trim() : '',
      promo: PromoRule.parse(p.promoRules),
    );
    if (wholesaleMode) line.setWholesale(true);
    state = state.add(line);
    Audit.log('cart', '${line.name} × ${qty == qty.roundToDouble() ? qty.toInt() : qty}', amount: roundMoney(line.price * qty));
  }

  /// Строка ↔ опт.
  void toggleWholesale(int i) {
    if (frozen) return;
    final lines = [...state.lines];
    lines[i].setWholesale(!lines[i].wholesale);
    state = state.copyWith(lines: lines);
  }

  /// «Опт на весь чек» / «Розница»: все строки с оптовой ценой — по опту или обратно; новые строки — так же.
  void setWholesaleMode(bool on) {
    if (frozen) return;
    wholesaleMode = on;
    final lines = [...state.lines];
    for (final l in lines) {
      if (l.canWholesale) l.setWholesale(on);
    }
    state = state.copyWith(lines: lines);
  }

  /// 2026-10-29 (аудит мобилки, п. 8): цены строк по ответу сервера («Цена изменилась: A → B») — розница и опт обновляются,
  /// цена строки берётся по её типу; скидка строки не больше новой суммы.
  void applyPriceChanges(List<PriceChange> changes) {
    if (changes.isEmpty) return;
    final lines = [...state.lines];
    for (final l in lines) {
      if (l.custom || l.salePackageId != null) continue;
      // 2026-10-31 (одежда): у строки размера цена своя — меняется только по изменению именно этого размера (или без указания размера)
      if (l.variantId != null) {
        for (final c in changes) {
          if (c.productId != l.productId || (c.variantId != null && c.variantId != l.variantId)) continue;
          l.retailPrice = c.newPrice;
          l.price = c.newPrice;
          l.clampDiscount();
        }
        continue;
      }
      for (final c in changes) {
        if (c.productId != l.productId || c.variantId != null) continue;
        if (c.retail != null) l.retailPrice = c.retail!;
        if (c.wholesale != null && c.wholesale! > 0) l.wholesalePrice = c.wholesale!;
        if (c.retail == null && c.wholesale == null) {
          if (l.wholesale) {
            l.wholesalePrice = c.newPrice;
          } else {
            l.retailPrice = c.newPrice;
          }
        }
        l.price = l.wholesale && l.wholesalePrice > 0 ? l.wholesalePrice : l.retailPrice;
        l.clampDiscount();
      }
    }
    state = state.copyWith(lines: lines);
  }

  void addCustom(String name, double price, double qty) {
    if (frozen) return;
    state = state.add(CartLine(productId: 'custom-${DateTime.now().microsecondsSinceEpoch}', name: name, price: price, qty: qty, custom: true));
  }

  void setQty(int i, double q) {
    if (frozen) return;
    state = state.setQty(i, q);
  }

  void remove(int i) {
    if (frozen) return;
    state = state.remove(i);
  }

  void setLineDiscount(int i, double sum) {
    if (frozen) return;
    final lines = [...state.lines];
    lines[i].discount = sum.clamp(0, lines[i].gross).toDouble();
    state = state.copyWith(lines: lines);
  }

  void setOrderDiscount({double percent = 0, double sum = 0}) {
    if (frozen) return;
    state = Cart(lines: state.lines, orderDiscountPercent: percent, orderDiscountSum: percent > 0 ? 0 : sum);
  }

  /// 2026-11-05 (аудит №3, М4-01): во время оплаты чек очистить нельзя (команда ИИ «очисти/отложи» иначе уносила оплачиваемые строки,
  /// а проданный чек потом возвращали из «Отложенных» и платили второй раз). Очистка самой оплатой, выход и смена аккаунта — [force].
  void clear({bool force = false}) {
    if (frozen && !force) return;
    if (state.lines.isNotEmpty) Audit.log('cart', 'Чек очищен (${state.lines.length})');
    wholesaleMode = false;
    state = const Cart();
  }

  /// Вернуть отложенный чек (13.10).
  /// 2026-11-05 (М4-01): во время оплаты подмена чека запрещена — false, чек не тронут (отложенный чек остаётся в «Отложенных»).
  bool restore(Cart cart) {
    if (frozen) return false;
    state = cart;
    return true;
  }
}

final cartProvider = NotifierProvider<CartController, Cart>(CartController.new);

// ------------------------------------------------------------------ язык и тема

class Prefs {
  final Locale locale;
  final bool dark;

  /// 13.10, макет ТМ3: «Как в системе» — тема телефона (светлая/тёмная по настройке Android).
  final bool system;

  /// 14.10, владелец: «смена темы по времени» — тёмная с [darkFrom] до [darkTo] (минуты от полуночи), как «авто» кассы.
  final bool auto;
  final int darkFrom;
  final int darkTo;

  /// 2026-10-31: режим магазина (сфера, как «Сфера магазина» кассы). Не выбирали — «Продукты» ([shopChosen] = false).
  final ShopMode shop;
  final bool shopChosen;

  /// 2026-12-13 (замечание владельца: «в вебе и в кассе вид магазина стоит, а мобилка не видит»): сервер ответил «Продукты». Это и выбор
  /// владельца, и значение новой компании, поэтому поведение продажи не меняем ([shopChosen]), но показываем вид магазина, а не «Не выбран».
  final bool shopServerGrocery;
  bool get shopShown => shopChosen || shopServerGrocery;

  /// 13.10, макет С5: магазин одежды — при продаже выбор размера и цвета (как MarketSpheres.IsClothing кассы).
  /// 2026-10-31: теперь это режим магазина «Одежда».
  bool get clothing => shop == ShopMode.clothing;
  const Prefs({
    this.locale = const Locale('ru'),
    this.dark = false,
    this.system = false,
    this.auto = false,
    this.darkFrom = 19 * 60,
    this.darkTo = 7 * 60,
    this.shop = ShopMode.grocery,
    this.shopChosen = false,
    this.shopServerGrocery = false,
  });

  Prefs copyWith({Locale? locale, bool? dark, bool? system, bool? auto, int? darkFrom, int? darkTo, ShopMode? shop, bool? shopChosen, bool? shopServerGrocery}) => Prefs(
    locale: locale ?? this.locale,
    dark: dark ?? this.dark,
    system: system ?? this.system,
    auto: auto ?? this.auto,
    darkFrom: darkFrom ?? this.darkFrom,
    darkTo: darkTo ?? this.darkTo,
    shop: shop ?? this.shop,
    shopChosen: shopChosen ?? this.shopChosen,
    shopServerGrocery: shopServerGrocery ?? this.shopServerGrocery,
  );

  String get mode => auto ? 'auto' : (system ? 'system' : (dark ? 'dark' : 'light'));

  /// Сейчас тёмное время (интервал может переходить через полночь: 19:00–07:00).
  bool get darkNow => darkAt(DateTime.now());

  bool darkAt(DateTime now) {
    final m = now.hour * 60 + now.minute;
    return darkFrom <= darkTo ? (m >= darkFrom && m < darkTo) : (m >= darkFrom || m < darkTo);
  }

  ThemeMode get themeMode => auto ? (darkNow ? ThemeMode.dark : ThemeMode.light) : (system ? ThemeMode.system : (dark ? ThemeMode.dark : ThemeMode.light));
}

class PrefsController extends Notifier<Prefs> {
  Timer? _timer;
  bool? _lastDark;

  @override
  Prefs build() {
    // Режим «По времени»: раз в минуту проверяем, не пора ли сменить тему (новый объект — MaterialApp перестроится).
    _timer ??= Timer.periodic(const Duration(minutes: 1), (_) {
      if (!state.auto) return;
      final d = state.darkNow;
      if (d != _lastDark) {
        _lastDark = d;
        state = state.copyWith();
      }
    });
    ref.onDispose(() => _timer?.cancel());
    return const Prefs();
  }

  static int _minutes(String? value, int fallback) {
    final p = value?.split(':');
    if (p == null || p.length != 2) return fallback;
    final h = int.tryParse(p[0]), m = int.tryParse(p[1]);
    return h == null || m == null ? fallback : (h * 60 + m).clamp(0, 24 * 60 - 1);
  }

  static String hhmm(int minutes) => '${(minutes ~/ 60).toString().padLeft(2, '0')}:${(minutes % 60).toString().padLeft(2, '0')}';

  Future<void> load() async {
    final db = ref.read(databaseProvider);
    final dark = await db.getSetting('ui.dark');
    final shop = await ShopModeSync.read(db);
    _shopSyncAt = null; // 2026-11-26: настройки перечитаны (вход/выход/смена аккаунта) — сфера с сервера спрашивается заново
    // 2026-11-05 (языковой пакет, как EnforceOnStartup кассы): сохранённый en/tr/uz без пакета «Язык» сбрасывается на русский.
    await LanguagePackGate.loadCached(db, null);
    await AiLanguage.load(db); // 2026-11-05: сохранённый язык ИИ (если пользователь командой выбрал другой, чем интерфейс)
    var lang = await db.getSetting('ui.lang') ?? 'ru';
    final allowed = LanguagePackGate.effective(lang);
    if (allowed != lang) {
      lang = allowed;
      await db.setSetting('ui.lang', lang);
    }
    state = Prefs(
      locale: Locale(lang),
      dark: dark == '1',
      system: dark == 'system',
      auto: dark == 'auto',
      darkFrom: _minutes(await db.getSetting('ui.darkFrom'), 19 * 60),
      darkTo: _minutes(await db.getSetting('ui.darkTo'), 7 * 60),
      shop: shop ?? ShopMode.grocery,
      shopChosen: shop != null,
      shopServerGrocery: await db.getSetting(ShopModeSync.serverSeenKey) == ShopMode.grocery.code,
    );
    _lastDark = state.darkNow;
  }

  Future<void> setLocale(String code) async {
    // 2026-11-05: платный язык без пакета «Язык» не включается ни из экрана, ни голосом ИИ, ни из профиля сервера
    if (!LanguagePackGate.isAvailable(code)) return;
    await ref.read(databaseProvider).setSetting('ui.lang', code);
    state = state.copyWith(locale: Locale(code));
  }

  Future<void> setDark(bool v) async {
    await ref.read(databaseProvider).setSetting('ui.dark', v ? '1' : '0');
    state = state.copyWith(dark: v, system: false, auto: false);
  }

  /// 2026-10-31: режим магазина выбран (в профиле) или пришёл с сервера. [toServer] — записать и на сервер (владелец; у остальных
  /// сервер ответит отказом — режим остаётся только на этом телефоне). Возвращает true, если сервер принял (или не спрашивали).
  Future<bool> setShop(ShopMode m, {bool toServer = false}) async {
    final db = ref.read(databaseProvider);
    await ShopModeSync.write(db, m);
    state = state.copyWith(shop: m, shopChosen: true);
    return true; // 2026-11-22: на сервер сферу мобилка не пишет (её выбирает владелец в кассе/CRM); [toServer] оставлен для совместимости
  }

  /// Прочитать сферу компании с сервера и применить (правила — ShopModeSync.applyServer). true — режим сменился.
  /// 2026-11-26 («при смене сферы сфера не меняется»): вызывается при входе, запуске с сохранённым входом, по «потянуть для обновления» на главной и при
  /// возврате в приложение; на возврате [force] = false — не чаще раза в [shopSyncEvery]. Режим применяется сразу (Prefs → экраны перестраиваются).
  /// Ответ прошлого аккаунта (вышли или вошли другим, пока шёл запрос) выбрасывается — сфера не переходит между аккаунтами.
  Future<bool> syncShopFromServer({bool force = true, bool shared = false}) async {
    final s0 = ref.read(sessionProvider);
    if (s0 == null) return false;
    final owner = OutboxMeta.ownerOf(s0);
    if (_shopSyncingOwner == owner) return false; // тот же аккаунт уже спрашивает сервер
    if (!force && _shopSyncAt != null && DateTime.now().difference(_shopSyncAt!) < shopSyncEvery) return false;
    _shopSyncingOwner = owner;
    try {
      final r = await ShopModeSync.fetchServer(ref.read(apiProvider), shared: shared);
      final s1 = ref.read(sessionProvider);
      if (r == null || s1 == null || OutboxMeta.ownerOf(s1) != owner) return false;
      _shopSyncAt = DateTime.now();
      final m = await ShopModeSync.applyServer(ref.read(databaseProvider), base: r.base, detail: r.detail);
      if (!ref.mounted) return false; // 2026-12-13: пока читали сервер и базу, настройки могли закрыть (выход, перезапуск)
      final grocery = r.base == ShopModeSync.groceryNoSettings || ShopModeX.fromServer(r.base, r.detail) == ShopMode.grocery; // 2026-12-13: «Продукты» с сервера — показать на главной
      if (m == null) {
        if (grocery != state.shopServerGrocery) state = state.copyWith(shopServerGrocery: grocery);
        return false;
      }
      state = state.copyWith(shop: m, shopChosen: true, shopServerGrocery: grocery);
      return true;
    } finally {
      if (_shopSyncingOwner == owner) _shopSyncingOwner = null;
    }
  }

  /// Как часто можно перечитывать сферу при возврате в приложение.
  static const shopSyncEvery = Duration(minutes: 5);
  DateTime? _shopSyncAt;
  String? _shopSyncingOwner;

  /// light / dark / system / auto.
  Future<void> setMode(String mode) async {
    await ref.read(databaseProvider).setSetting('ui.dark', switch (mode) {
      'dark' => '1',
      'system' => 'system',
      'auto' => 'auto',
      _ => '0',
    });
    state = state.copyWith(dark: mode == 'dark', system: mode == 'system', auto: mode == 'auto');
    _lastDark = state.darkNow;
  }

  /// Часы тёмной темы для режима «По времени».
  Future<void> setDarkHours({int? from, int? to}) async {
    final db = ref.read(databaseProvider);
    if (from != null) await db.setSetting('ui.darkFrom', hhmm(from));
    if (to != null) await db.setSetting('ui.darkTo', hhmm(to));
    state = state.copyWith(darkFrom: from, darkTo: to);
    _lastDark = state.darkNow;
  }
}

final prefsProvider = NotifierProvider<PrefsController, Prefs>(PrefsController.new);
