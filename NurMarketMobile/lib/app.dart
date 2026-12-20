import 'dart:async' show StreamSubscription, unawaited;

import 'features/stock/sizes_screen.dart';
import 'package:flutter/material.dart';
import 'package:flutter/services.dart' show SystemUiOverlayStyle;
import 'package:flutter_localizations/flutter_localizations.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';

import 'core/api/api_client.dart' show ApiClient, ApiText;
import 'core/api/session_store.dart';
import 'core/modules/tariff_grace.dart';
import 'core/sync/background_sync.dart';
import 'features/marketplace/paid_tool_ui.dart';
import 'core/sync/outbox_meta.dart' show OutboxMeta;
import 'core/util/access.dart';
import 'core/util/ui.dart' show statusBarStyle;
import 'core/providers.dart';
import 'core/hw/customer_display_provider.dart';
import 'core/theme/theme.dart';
import 'features/admin/admin_more.dart';
import 'features/payment/payment_qr.dart';
import 'features/payment/debt_access.dart';
import 'features/admin/advisor.dart';
import 'features/admin/ai_access_ui.dart';
import 'features/admin/analytics.dart';
import 'features/admin/stock_analytics.dart';
import 'features/admin/admin_receive.dart';
import 'features/admin/purchases_hub.dart';
import 'features/admin/quick_receipt.dart'; // 2026-12-16 (аудит 16.12)
import 'features/admin/ai_procurement.dart';
import 'features/admin/min_order.dart';
import 'features/admin/invoice_import.dart';
import 'features/admin/admin_repository.dart';
import 'features/admin/admin_screens.dart';
import 'features/admin/new_item.dart';
import 'features/admin/quotes.dart';
import 'features/auth/login_screen.dart';
import 'features/checks/checks_screen.dart';
import 'features/home/home_screen.dart';
import 'features/home/search_screen.dart';
import 'core/api/server_capabilities.dart';
import 'core/modules/func_modules.dart';
import 'core/mode/mode_provider.dart';
import 'core/mode/plan_limit.dart';
import 'features/marketplace/marketplace_screen.dart';
import 'features/simple/simple_routes.dart';
import 'features/simple/simple_shell.dart';
import 'features/ops/ops_screens.dart';
import 'features/payment/payment_screen.dart';
import 'features/payment/quick_pay_preset.dart';
import 'features/profile/profile_screen.dart';
import 'features/rentals/rentals.dart';
import 'features/scales/scale_auto_send_runner.dart';
import 'features/scales/scales_screen.dart';
import 'features/terminal/phone_scanner_screen.dart';
import 'features/sale/sale_screen.dart';
import 'features/scan/scan_screen.dart';
import 'features/scan/smart_camera.dart';
import 'features/shift/close_shift_screen.dart';
import 'features/stock/bulk_import.dart';
import 'features/stock/stock_screens.dart';
import 'l10n/app_localizations.dart';
import 'core/util/audit.dart';
import 'features/admin/audit_screen.dart';
import 'core/ai/assistant/read_tools.dart' show Reader;
import 'features/assistant/ai_log_screen.dart';
import 'features/assistant/assistant_settings.dart';
import 'features/assistant/call_controller.dart';
import 'features/assistant/call_overlay.dart';
import 'features/staff/salary_screen.dart';
import 'features/staff/tasks_screen.dart';
import 'features/tester/tester_screen.dart';

/// Маршруты (ТЗ, раздел 3: go_router — переходы и по ссылкам из пуш-уведомлений).
/// Этап 1 — экраны кассира; экраны администратора (Т8–Т14, Т20–Т26) — этап 2.
GoRouter buildRouter(Reader read, {required bool signedIn, Listenable? refresh}) => GoRouter(
  initialLocation: signedIn ? '/home' : '/login',
  observers: [AuditNavObserver()],
  // 2026-10-22 (мобилка, админ, П9): права и касса сессии поменялись (доступы загрузились, владелец снял право, сессия
  // истекла) — redirect проверяется заново сразу, а не при следующем переходе.
  refreshListenable: refresh,
  redirect: (context, state) {
    final s = read(sessionProvider);
    final loc = state.matchedLocation;
    // 2026-10-27: «Режим тестировщика» открывается и до входа (5 нажатий на логотип на экране входа)
    if (s == null && loc != '/login' && loc != '/tester') return '/login';
    if (s != null && s.cashboxId == null && loc != '/cashbox' && loc != '/login') return '/cashbox';
    // 13.10, владелец: «доступы в мобилке работают?» — раздел, закрытый сотруднику на сайте, не открывается и по ссылке.
    if (s != null && !s.canRoute(loc)) return '/denied';
    // 2026-11-20 (тариф «Мини», E1): в Простом режиме раздел «обычного» вида закрыт (и наоборот — вкладки Простого режима в обычном виде);
    // продажу это не касается. Корзина и очередь остаются.
    if (s != null) {
      final mode = read(modeProfileProvider);
      if (mode.hidesRoute(loc)) return mode.homeRoute;
      // 2026-12-13 (тарифы в мобилке как в кассе): платный инструмент, не подключённый отдельно, не открывается и по прямой ссылке (голосовой помощник, поиск,
      // уведомления, закладки). «Ревизия» решает сам экран — он видит незаконченный черновик пересчёта. Продажа и оплата сюда не входят никогда.
      final tool = PaidTools.toolForUri(state.uri);
      if (tool != null && tool != PaidTool.whRevision && PaidTools.isLocked(tool)) return ToolLockedScreen.location(tool);
    }
    return null;
  },
  routes: [
    GoRoute(path: '/login', builder: (_, _) => const LoginScreen()),
    GoRoute(path: '/cashbox', builder: (_, _) => const CashboxScreen()),
    GoRoute(path: '/denied', builder: (_, _) => const AccessDeniedScreen()),
    GoRoute(path: ToolLockedScreen.path, builder: (_, s) => ToolLockedScreen(tool: ToolLockedScreen.toolOf(s.uri))), // 2026-12-13: «подключается отдельно»
    ShellRoute(
      builder: (c, state, child) => AdaptiveShell(location: state.matchedLocation, child: child),
      routes: [
        GoRoute(path: '/home', builder: (_, _) => const HomeScreen()),
        GoRoute(
          path: '/sale',
          builder: (_, _) => const SaleEntry(classic: SafeArea(bottom: false, child: SaleScreen())),
        ),
        // 2026-11-20 (тариф «Мини»): вкладки Простого режима
        ...simpleShellRoutes(),
        GoRoute(path: '/checks', builder: (_, _) => const ChecksScreen()),
        GoRoute(
          path: '/stock',
          builder: (_, s) => StockScreen(filter: s.uri.queryParameters['filter']),
        ),
      ],
    ),
    GoRoute(
      path: '/scan',
      builder: (_, s) => ScanScreen(initial: s.uri.queryParameters['mode'] == 'price' ? ScanMode.price : null),
    ),
    GoRoute(path: '/sizes', builder: (_, _) => const SizesScreen()), // 2026-10-31: режим «Одежда» — остатки по размерам
    GoRoute(path: '/pay', builder: (_, s) => PaymentScreen(preset: s.extra is QuickPayPreset ? s.extra as QuickPayPreset : null)),
    GoRoute(
      path: '/paid',
      // 2026-10-22 (мобилка, админ, П9): без extra (восстановление после выгрузки) — экран «данные не сохранились».
      builder: (_, s) => withExtra<PaidInfo>(s.extra, (v) => PaidScreen(info: v)),
    ),
    GoRoute(
      path: '/checks/detail',
      builder: (_, s) => withExtra<CheckRow>(s.extra, (v) => CheckDetailScreen(row: v)),
    ),
    GoRoute(path: '/stock/receive', builder: (_, _) => const ReceiveScreen()),
    GoRoute(path: '/stock/audit', builder: (_, _) => const AuditScreen()),
    // 13.10, владелец: массовая загрузка товаров на складе (Excel, CSV, вставка).
    GoRoute(path: '/stock/import', builder: (_, _) => const BulkImportScreen()),
    GoRoute(path: '/close-shift', builder: (_, _) => const CloseShiftScreen()),
    GoRoute(path: '/profile', builder: (_, _) => const ProfileScreen()),
    GoRoute(path: '/sync', builder: (_, _) => const SyncScreen()),
    GoRoute(path: '/phone-scanner', builder: (_, _) => const PhoneScannerScreen()), // 2026-12-13: «Телефон как сканер» (терминал принимает коды с телефонов по Wi-Fi/LAN, PhoneLink v1)
    GoRoute(path: '/scales', builder: (_, _) => const ScalesScreen()), // 2026-12-13: весы по сети (пакет Г режима кассы для терминалов): список, проверка связи, отправка PLU
    // 2026-10-27, владелец: «Режим тестировщика» — список функций версии с отметками «проверено / проблема» (5 нажатий на логотип)
    GoRoute(path: '/tester', builder: (_, _) => const TesterScreen()),
    // 2026-10-26 (голос-управление, В5): режим помощника и журнал действий ИИ (открыты всем по роли, права — в самих экранах).
    GoRoute(path: '/ai/settings', builder: (_, _) => const AssistantSettingsScreen()),
    GoRoute(path: '/ai/log', builder: (_, _) => const AiLogScreen()),
    // 13.10: функции старой кассы на телефоне — внесение/изъятие, долги, отложенные чеки.
    GoRoute(path: '/cash', builder: (_, _) => const CashOpScreen()),
    GoRoute(path: '/debts', builder: (_, _) => const DebtsScreen()),
    GoRoute(path: '/held', builder: (_, _) => const HeldScreen()),
    // 13.10, этап 2 — администратор на телефоне (макеты Т8, Т11–Т14, Т21–Т22, Т26, СЗ5, Л5, У3).
    GoRoute(path: '/search', builder: (_, _) => const SearchScreen()),
    // 13.10, макет С8: прокат на телефоне.
    GoRoute(path: '/rentals', builder: (_, _) => const RentalsScreen()),
    GoRoute(path: '/rentals/new', builder: (_, _) => const NewRentalScreen()),
    GoRoute(path: '/admin', builder: (_, _) => const AdminScreen()),
    GoRoute(path: '/admin/product', builder: (_, _) => const ProductPriceScreen()),
    GoRoute(path: '/admin/shifts', builder: (_, _) => const ShiftsScreen()),
    GoRoute(path: '/admin/orders', builder: (_, _) => const OrdersScreen()),
    GoRoute(
      path: '/admin/pick',
      builder: (_, s) => withExtra<SiteOrder>(s.extra, (v) => PickScreen(order: v)),
    ),
    GoRoute(path: '/admin/clients', builder: (_, _) => const ClientsScreen()),
    GoRoute(path: '/admin/purchase', builder: (_, _) => const SupplierOrderScreen()),
    // 2026-12-16 (аудит 16.12): «Быстрая приёмка» (приход одной суммой) и «Заказ по минимуму» — модуль «Закупки»
    GoRoute(path: '/admin/quick-receipt', builder: (_, _) => const QuickReceiptScreen()),
    GoRoute(path: '/admin/min-order', builder: (_, _) => const MinOrderScreen()),
    // 2026-12-19 (ТЗ «ИИ-закупщик», этап 1): модуль Маркетплейса ai_procurement; без подключения экран сам показывает «Подключается отдельно»
    GoRoute(path: '/admin/ai-procurement', builder: (_, _) => const AiProcurementScreen()),
    // 2026-12-13 (режим кассы для терминалов): раздел «Закупки» — хаб и журнал приходов
    GoRoute(path: '/admin/purchases', builder: (_, _) => const PurchasesHubScreen()),
    GoRoute(path: '/admin/purchases/journal', builder: (_, _) => const PurchaseJournalScreen()),
    GoRoute(path: '/admin/deletions', builder: (_, _) => const DeletionsScreen()),
    GoRoute(
      path: '/admin/receive',
      builder: (_, s) => s.extra is ReceiveHandoff
          ? AdminReceiveScreen(
              initialLines: (s.extra as ReceiveHandoff).lines,
              initialSupplierId: (s.extra as ReceiveHandoff).supplierId,
              onPosted: (s.extra as ReceiveHandoff).onPosted,
              initialInvoiceKeys: (s.extra as ReceiveHandoff).invoiceKeys,
            )
          : AdminReceiveScreen(initialLines: s.extra is List<ReceiveLine> ? s.extra as List<ReceiveLine> : null),
    ),
    // 2026-10-27: «Загрузить накладную» — электронная накладная поставщика (Excel / CSV / XML) → строки прихода
    GoRoute(path: '/admin/invoice', builder: (_, s) => InvoiceImportScreen(forReceive: s.extra == true, initialFile: s.extra is InvoiceFileArg ? s.extra as InvoiceFileArg : null)),
    // 13.10, доски Т9–Т10: умная камера — снимок полки, накладной, этикеток → приёмка.
    // 2026-10-27: ?mode=invoice — «Сфотографировать накладную» открывает режим «Накладная», а не «Полка»
    GoRoute(path: '/admin/smartcam', builder: (_, s) => SmartCameraScreen(initialMode: s.uri.queryParameters['mode'])),
    GoRoute(path: '/admin/staff', builder: (_, _) => const StaffScreen()),
    // 14.10, владелец: QR для оплаты, как на десктопе.
    GoRoute(path: '/admin/payqr', builder: (_, _) => const PayQrSettingsScreen()),
    GoRoute(path: '/admin/debt-access', builder: (_, _) => const DebtAccessScreen()),
    // 14.10, владелец: журнал аудита.
    GoRoute(path: '/admin/audit', builder: (_, _) => const AuditLogScreen()),
    // 2026-10-26 (голос-управление, В7): задачи сотрудникам, мои задачи, зарплата.
    GoRoute(path: '/admin/tasks', builder: (_, _) => const TasksScreen()),
    GoRoute(path: '/tasks/my', builder: (_, _) => const MyTasksScreen()),
    GoRoute(path: '/admin/salary', builder: (_, s) => SalaryScreen(period: s.uri.queryParameters['period'])),
    GoRoute(path: '/admin/notifications', builder: (_, _) => const NotificationsScreen()),
    // 13.10, владелец: «коммерческое предложение и ЭСФ в мобилку добавь».
    GoRoute(path: '/admin/quotes', builder: (_, _) => const QuotesScreen()),
    // 13.10, владелец: Нур Советник, сводка, ABC-анализ с диаграммой Парето.
    GoRoute(path: '/admin/advisor', builder: (_, _) => const AiAccessGate(child: AdvisorScreen())),
    GoRoute(path: '/admin/summary', builder: (_, _) => const SummaryScreen()),
    GoRoute(path: '/admin/abc', builder: (_, _) => const AbcScreen()),
    GoRoute(path: '/admin/stock-analytics', builder: (_, _) => const StockAnalyticsScreen()), // 2026-11-27: «Аналитика склада»
    GoRoute(path: '/admin/esf', builder: (_, _) => const EsfScreen()),
    // 2026-11-27 (просьба владельца «И в мобилку тоже Маркетплейс добавь!»): Маркетплейс функций и тарифов — владельцу и администратору
    GoRoute(path: '/admin/marketplace', builder: (_, s) => MarketplaceScreen(openModule: s.uri.queryParameters['module'])),
    // 13.10, макеты Н3, Н7, Н8: новая позиция — товар, одежда, услуга (?kind=clothes|service).
    GoRoute(
      path: '/admin/new-product',
      builder: (_, s) => NewItemScreen(kind: s.uri.queryParameters['kind'] ?? 'product', barcode: s.uri.queryParameters['barcode']),
    ),
  ],
);

/// 2026-10-26 (голос-управление, В4): роутер приложения живёт в провайдере (раньше — приватное поле State в app.dart): к нему
/// обращается звонок с Нур Советником (`push` разделов, «назад», открытие чека), пока его экран свёрнут в плашку.
/// Перепроверка доступа (`refreshListenable`) — только когда меняется то, от чего зависит redirect (вход/выход, касса, роль, доступы).
final appRouterProvider = Provider<GoRouter>((ref) {
  final refresh = ValueNotifier<int>(0);
  String routeKey(Session? s) => s == null ? '' : '${s.cashboxId}|${s.role}|${s.isOwner}|${s.perms?.join(',')}';
  // 2026-10-22 (мобилка, админ, П9): refreshListenable роутера — только когда меняется то, от чего зависит redirect
  // (вход/выход, касса, роль, доступы), а не при каждом обновлении токена.
  ref.listen<Session?>(sessionProvider, (prev, next) {
    if (routeKey(prev) != routeKey(next)) refresh.value++;
  });
  // 2026-11-20 (тариф «Мини»): тариф или переключатель «Простой режим» поменялись — маршруты проверяются заново без перелогина
  ref.listen<bool>(modeProfileProvider.select((m) => m.simple), (prev, next) {
    if (prev != next) refresh.value++;
  });
  // вход сохранён (его читает main до runApp) — сразу на главную, иначе на вход
  final router = buildRouter(ref.read, signedIn: ref.read(sessionProvider) != null, refresh: refresh);
  ref.onDispose(() {
    router.dispose();
    refresh.dispose();
  });
  return router;
});

class NurMarketApp extends ConsumerStatefulWidget {
  final bool signedIn;
  const NurMarketApp({super.key, required this.signedIn});
  @override
  ConsumerState<NurMarketApp> createState() => _NurMarketAppState();
}

class _NurMarketAppState extends ConsumerState<NurMarketApp> {
  late final GoRouter _router = ref.read(appRouterProvider);

  /// 2026-10-29 (аудит мобилки, п. 3): вернулись в приложение — очередь продаж уходит сразу, а не по таймеру через ≤ 20 с.
  late final AppLifecycleListener _lifecycle = AppLifecycleListener(onResume: _onResume, onHide: _onHide);

  /// Приложение скрыто — опрос по таймеру на паузу (срочно, «Скорость синхронизации»).
  void _onHide() {
    ref.read(syncProvider).pause();
    unawaited(ref.read(syncProvider).planBackground()); // 2026-10-30 (оптимизация, п. 14): сворачиваемся — есть неотправленное, значит фоновая задача нужна
    unawaited(ref.read(cartProvider.notifier).flush()); // 2026-11-01 (М-22): черновик чека — на диск до сворачивания
    unawaited(Audit.syncToDisk()); // 2026-10-30 (оптимизация, п. 8): журнал действий — на диск (fsync) при сворачивании
  }
  late final ApiClient _api = ref.read(apiProvider);
  bool _wasOffline = false;

  Future<void> _onResume() async {
    if (ref.read(sessionProvider) == null) return;
    // фоновая задача могла обновить токены, пока приложение было закрыто или свёрнуто
    await ref.read(apiProvider).reloadTokens();
    ref.read(syncProvider).resume();
    unawaited(ref.read(syncProvider).runOnce());
    // 2026-11-20 (тариф «Мини»): план и признаки обновляются при возврате в приложение (не чаще раза в 6 часов)
    final s = ref.read(sessionProvider);
    if (s != null) unawaited(ServerCapabilities.refreshIfStale(ref.read(apiProvider), ref.read(databaseProvider), OutboxMeta.ownerOf(s)));
    // 2026-12-10 (коды смены сервера, П0): сервер мог закрыть смену, пока приложение было свёрнуто (полночь, 24 часа) — перечитываем смену
    // при возврате (не чаще раза в 5 минут), чтобы продажа не упиралась в отказ закрытой смены
    unawaited(ref.read(shiftProvider.notifier).refreshIfStale().catchError((_) {}));
    // 2026-12-10 (П1): модули-функции компании (users/func-modules/) — не чаще раза в 6 часов
    if (s != null) unawaited(FuncModules.refreshIfStale(ref.read(apiProvider), ref.read(databaseProvider), OutboxMeta.ownerOf(s)));
    // 2026-11-26 («при смене сферы сфера не меняется»): владелец мог сменить сферу магазина — при возврате в приложение (не чаще раза в 5 минут)
    unawaited(ref.read(prefsProvider.notifier).syncShopFromServer(force: false));
  }

  /// Связь появилась (первый ответ сервера после обрыва) — очередь уходит сразу, не дожидаясь таймера.
  void _onLink() {
    final off = _api.link.value.offline;
    if (_wasOffline && !off && ref.read(sessionProvider) != null) unawaited(ref.read(syncProvider).runOnce());
    _wasOffline = off;
  }

  StreamSubscription<PlanLimitEvent>? _planLimitSub;

  @override
  void dispose() {
    _planLimitSub?.cancel();
    _lifecycle.dispose();
    _api.link.removeListener(_onLink);
    super.dispose();
  }

  @override
  void initState() {
    super.initState();
    _api.link.addListener(_onLink);
    // 2026-10-26 (голос-управление, В4): звонок ИИ ходит по разделам через этот же роутер.
    ref.read(callControllerProvider).attachRouter(_router);
    customerDisplayOf(ref); // 2026-12-13: табло покупателя Sunmi (на другом аппарате само ничего не делает)
    // 2026-11-20 (тариф «Мини»): сервер ответил plan_limit / plan_client_not_allowed — окно «Доступно на тарифе «Старт»»; план обновляется
    _planLimitSub = PlanLimitEvents.stream.listen((e) {
      final ctx = _router.routerDelegate.navigatorKey.currentContext;
      if (ctx != null && ctx.mounted) unawaited(showPlanLimitDialog(ctx, e));
      final s = ref.read(sessionProvider);
      if (s != null) unawaited(ServerCapabilities.refresh(ref.read(apiProvider), ref.read(databaseProvider), OutboxMeta.ownerOf(s)));
    });
    // Сессия истекла и не обновилась — на вход. 2026-10-22 (мобилка, деньги, К-5): без logout — набранный чек и очередь
    // остаются до входа тем же логином (раньше чек стирался, а очередь уходила в «не принято»).
    ref.read(apiProvider).onExpired.listen((_) async {
      if (ref.read(sessionProvider) == null) return;
      await ref.read(sessionProvider.notifier).expire();
      _router.go('/login');
    });
    if (widget.signedIn) {
      ref.read(syncProvider).start();
      ref.read(scaleAutoSendProvider); // 2026-12-13: автоотправка цен на весы работает с запуска, а не только на экране «Весы» (у весов по умолчанию выключена)
      unawaited(ref.read(syncProvider).planBackground()); // 2026-10-30 (оптимизация, п. 14): фоновая отправка — разовой задачей, если очередь не пуста
      // 2026-11-26: запуск с сохранённым входом — сфера магазина с сервера (раньше читалась только при вводе пароля)
      unawaited(ref.read(prefsProvider.notifier).syncShopFromServer());
    }
  }

  @override
  Widget build(BuildContext context) {
    final prefs = ref.watch(prefsProvider);
    ref.listen(sessionProvider, (prev, next) {
      // 14.10: журнал аудита — кто работает; вход и выход.
      Audit.currentUser = next?.userName ?? '';
      Audit.currentOwner = OutboxMeta.ownerOf(next); // 2026-11-05 (М6-03): записи журнала привязаны к аккаунту
      TariffGrace.owner = OutboxMeta.ownerOf(next); // 2026-12-13: льгота по тарифам — у того, кто входил до обновления
      if (prev == null && next != null) Audit.log('login', 'Вход · ${next.email}');
      // 2026-10-29: запись «Выход» не пишем — выход стирает журнал, следов аккаунта на телефоне не остаётся
      if (prev == null && next != null) {
        ref.read(syncProvider).start();
        ref.read(scaleAutoSendProvider); // 2026-12-13: автоотправка цен на весы работает с запуска, а не только на экране «Весы» (у весов по умолчанию выключена)
        unawaited(BackgroundSync.rebind().then((_) => ref.read(syncProvider).planBackground())); // 2026-10-29 (смена аккаунта): задача очереди — заново под новый вход
      }
      if (next == null) {
        ref.read(syncProvider).stop();
        unawaited(BackgroundSync.cancel());
      }
      // 2026-10-26 (голос-управление, В4): вышли из учётной записи или сменили кассу — звонок с ИИ завершается
      if (prev != null && (next == null || next.cashboxId != prev.cashboxId || next.userId != prev.userId)) {
        ref.read(callControllerProvider).endCall();
      }
    });
    return MaterialApp.router(
      title: 'NurCRM',
      debugShowCheckedModeBanner: false,
      theme: buildTheme(dark: false),
      darkTheme: buildTheme(dark: true),
      themeMode: prefs.themeMode,
      locale: prefs.locale,
      supportedLocales: AppLocalizations.supportedLocales,
      localizationsDelegates: const [
        AppLocalizations.delegate,
        GlobalMaterialLocalizations.delegate,
        GlobalWidgetsLocalizations.delegate,
        GlobalCupertinoLocalizations.delegate,
      ],
      routerConfig: _router,
      // 14.10, владелец: «кнопки многие вниз уходят». Android 15 рисует приложение под полосой жестов, а экраны и нижние
      // окна отступ снизу не делали — нижние кнопки уходили под неё. Один отступ на всё приложение (экраны, окна снизу,
      // диалоги); клавиатуру это не трогает (она — viewInsets, не padding).
      // 2026-10-26 (живой аудит, П1): значки строки состояния — светлые в тёмной теме и тёмные в светлой (раньше время
      // и сеть не было видно); экран с тёмной шапкой в светлой теме оборачивается в LightStatusBar.
      builder: (context, child) {
        // 2026-10-26 (живой аудит, П4): язык для текстов ошибок сети (ApiClient без контекста)
        ApiText.l = AppLocalizations.of(context);
        // 2026-10-26 (голос-управление, В4): звонок с Нур Советником поверх любого раздела — мини-плашка, строка итога,
        // панель таблицы (call_overlay.dart); сам раздел остаётся тем же деревом.
        return AssistantOverlay(
          navigatorKey: _router.routerDelegate.navigatorKey,
          child: AnnotatedRegion<SystemUiOverlayStyle>(
            value: statusBarStyle(dark: Theme.of(context).brightness == Brightness.dark),
            child: ColoredBox(
              color: Theme.of(context).scaffoldBackgroundColor,
              child: SafeArea(top: false, left: false, right: false, child: child ?? const SizedBox.shrink()),
            ),
          ),
        );
      },
    );
  }
}

/// 14.10: журнал аудита — какой экран открыли (адрес экрана).
class AuditNavObserver extends NavigatorObserver {
  @override
  void didPush(Route<dynamic> route, Route<dynamic>? previousRoute) {
    final name = route.settings.name;
    if (name != null && name.startsWith('/')) Audit.log('open', name);
  }
}
