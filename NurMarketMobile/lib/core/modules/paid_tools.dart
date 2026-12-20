import 'package:flutter/foundation.dart';

import '../api/server_capabilities.dart';
import '../mode/plan_info.dart';
import 'func_modules.dart';
import 'tariff_grace.dart';

/// 2026-12-13 (решение владельца 13.12: «в мобилке те же правила тарифов, что в кассе»): платные инструменты телефона на «Старте», «Мини», «Своё».
/// Это ОДНА схема «инструмент → какой модуль его открывает» — как `PaidTools.ModuleOf` / `IsOpenByScheme` кассы ПК (PaidTools.cs). «Стандарт», неизвестный
/// тариф, нет плана, нет ответа сервера по модулям — всё открыто. Закрыто ТОЛЬКО когда сервер ПРИСЛАЛ модуль и он не подключён. Цены — только с сервера
/// (страница модуля в Маркетплейсе). Продажа, оплата, смена, X/Z-отчёт, внесение/изъятие, списание, товары, приёмка, простая накладная — бесплатны всегда
/// (их здесь нет). Правила весов, телефона-сканера и этикеток живут в своих файлах (ScalesGate, PhoneScannerGate, labelPrintGate) и не меняются.
enum PaidTool {
  /// Склад → «Ревизия» (`/stock/audit`). Незаконченный черновик пересчёта можно завершить.
  whRevision,

  /// Склад → «Массовая загрузка» (`/stock/import`).
  whBulkImport,

  /// «Аналитика склада» (`/admin/stock-analytics`). Открывает и «Аналитика Pro» (как на кассе ПК).
  whAnalytics,

  /// «Срок годности»: плитка на главной и фильтр склада `/stock?filter=expiry`.
  whExpiry,

  /// «Проверка цены»: режим «Цена» сканера (`/scan?mode=price`) и плитка на главной — модуль «Касса Плюс».
  priceCheck,

  /// «Отложить чек» (новый отложенный чек) — модуль «Долги Pro». Уже отложенные чеки остаются доступны всегда.
  parkedReceipts,

  /// «Заказ поставщику» / пополнение (`/admin/purchase`) — модуль «Закупки».
  menuRestock,

  /// 2026-12-16 (аудит 16.12): «Быстрая приёмка» (`/admin/quick-receipt`) — приход одной суммой, модуль «Закупки» (как QuickReceipt кассы).
  menuQuickReceipt,

  /// 2026-12-16 (аудит 16.12): «Заказ по минимуму» (`/admin/min-order`) — товары ниже минимального остатка, модуль «Закупки» (как «Ниже минимума» кассы).
  menuMinOrder,

  /// «ABC-анализ» (`/admin/abc`) — модуль «Аналитика Pro».
  menuAbc,

  /// «Зарплата» и табель (`/admin/salary`) — модуль «Персонал и зарплата».
  menuSalary,

  /// «Сотрудники и доступы»: права, роли, коды существующих сотрудников. Добавить сотрудника (до [PaidTools.staffFree] всего) — бесплатно.
  employees,

  /// 2026-12-19 (аудит тарифов 19.12, п. 2; как `MenuShowcase` кассы): «Заказы с сайта» (`/admin/orders`) — модуль «Онлайн-магазин».
  menuShowcase,

  /// 2026-12-19 (аудит тарифов 19.12, п. 2; как `CustomerDisplay` кассы): «Экран покупателя» Sunmi — модуль «Касса Плюс». Сохранённая настройка не меняется,
  /// пока закрыто — табло просто пустое.
  customerDisplay,
}

class PaidTools {
  PaidTools._();

  /// Код модуля «Сотрудники и доступы»: сервер его пока не присылает (как `StaffAccessModule` кассы). Пришлёт — замок включится сам.
  static const staffAccessModule = 'staff_access';

  /// Сколько сотрудников (вместе с владельцем) можно добавить без модуля — как `StartStaffLimit.Max` кассы.
  static const staffFree = 3;

  /// Модуль, который открывает инструмент (как `PaidTools.ModuleOf` кассы ПК).
  static String moduleOf(PaidTool t) => switch (t) {
    PaidTool.priceCheck || PaidTool.customerDisplay => FuncModuleIds.kassaPlus, // 2026-12-19: экран покупателя — тот же модуль, что у проверки цены (как в кассе)
    PaidTool.menuShowcase => FuncModuleIds.onlineStore, // 2026-12-19: «Заказы с сайта» — «Онлайн-магазин» (как OnlineStore в PaidTools.ModuleOf кассы)
    PaidTool.employees => staffAccessModule,
    PaidTool.menuRestock || PaidTool.menuQuickReceipt || PaidTool.menuMinOrder => FuncModuleIds.purchasing,
    PaidTool.menuAbc => FuncModuleIds.analyticsPro,
    PaidTool.menuSalary => FuncModuleIds.staffPay,
    PaidTool.parkedReceipts => FuncModuleIds.debtsPro,
    _ => FuncModuleIds.stockPro,
  };

  /// Тарифы, где платное открыто только купленное («Старт», «Мини», «Своё»). «Стандарт», неизвестный код и «плана нет» — всё открыто.
  static bool paidPlan(PlanInfo plan) => plan.code == 'start' || plan.code == 'mini' || plan.code == 'custom';

  /// Сервер прислал модуль этого инструмента (список модулей получен, запись есть).
  static bool offered(PaidTool t, [FuncModulesSnapshot? modules]) => (modules ?? FuncModules.snapshot)?.item(moduleOf(t)) != null;

  /// Модуль включён так, как это принимает касса: на «Старте» льгота «по старым условиям» (`legacy`) и «бесплатно с сервера» (free_on_plan, source default)
  /// не считаются подключением (StartPlanPolicy кассы); срок `until` и `min_app_version` — как везде.
  static bool moduleOn(PlanInfo plan, FuncModulesSnapshot? modules, String id) {
    if (!FuncModuleAccess.isOn(modules, id)) return false;
    if (plan.code != 'start') return true;
    final it = modules!.item(id)!;
    final serverFree = it.source != 'added' && it.source != 'purchased' && it.source != 'trial' && (it.freeOnPlan || it.source == 'default');
    return it.source != 'legacy' && !serverFree;
  }

  /// Открыт ли инструмент по схеме тарифов (без льготы 30 дней) — как `PaidTools.IsOpenByScheme` кассы.
  static bool isOpenByScheme(PaidTool t, {PlanInfo? plan, FuncModulesSnapshot? modules}) {
    final p = plan ?? ServerCapabilities.plan;
    final m = modules ?? FuncModules.snapshot;
    if (!paidPlan(p) || !offered(t, m)) return true; // нет тарифа / «Стандарт» / сервер модуль не прислал — не закрываем
    // «Отложенные чеки»: на кассе закрыты только на самом «Старте» (на «Мини» и «Своё» — нет)
    if (t == PaidTool.parkedReceipts && p.code != 'start') return true;
    if (moduleOn(p, m, moduleOf(t))) return true;
    // «Аналитика склада» открывается и модулем «Аналитика Pro» (как WhAnalytics кассы)
    return t == PaidTool.whAnalytics && moduleOn(p, m, FuncModuleIds.analyticsPro);
  }

  /// Открыт ли инструмент сейчас: схема тарифов ИЛИ 30-дневная льгота действующему аккаунту ([TariffGrace]).
  static bool isOpen(PaidTool t, {PlanInfo? plan, FuncModulesSnapshot? modules}) => isOpenByScheme(t, plan: plan, modules: modules) || TariffGrace.opens(t);

  static bool isLocked(PaidTool t, {PlanInfo? plan, FuncModulesSnapshot? modules}) => !isOpen(t, plan: plan, modules: modules);

  /// Что закрыто схемой и остаётся только благодаря льготе (для предупреждения владельцу); вне льготы — пусто.
  static List<PaidTool> graceKept({PlanInfo? plan, FuncModulesSnapshot? modules}) =>
      TariffGrace.active ? [for (final t in PaidTool.values) if (!isOpenByScheme(t, plan: plan, modules: modules)) t] : const [];

  /// Какой инструмент закрывает этот адрес (`/stock/audit`, `/stock?filter=expiry`, `/scan?mode=price` …); null — адрес бесплатный.
  /// Прямые переходы (голосовой помощник, поиск, уведомления, ссылки) проверяются роутером по этой же таблице.
  static PaidTool? toolForUri(Uri uri) {
    switch (uri.path) {
      case '/stock/audit':
        return PaidTool.whRevision;
      case '/stock/import':
        return PaidTool.whBulkImport;
      case '/admin/stock-analytics':
        return PaidTool.whAnalytics;
      case '/admin/abc':
        return PaidTool.menuAbc;
      case '/admin/salary':
        return PaidTool.menuSalary;
      case '/admin/orders':
        return PaidTool.menuShowcase; // 2026-12-19: «Заказы с сайта»
      case '/admin/purchase':
        return PaidTool.menuRestock;
      case '/admin/quick-receipt':
        return PaidTool.menuQuickReceipt;
      case '/admin/min-order':
        return PaidTool.menuMinOrder;
      case '/stock':
        return uri.queryParameters['filter'] == 'expiry' ? PaidTool.whExpiry : null;
      case '/scan':
        return uri.queryParameters['mode'] == 'price' ? PaidTool.priceCheck : null;
    }
    return null;
  }

  static PaidTool? toolForRoute(String route) => toolForUri(Uri.parse(route));

  /// Адрес закрыт сейчас. Ревизия с незаконченным черновиком пересчёта не закрывается (решает экран — он видит черновик).
  static bool routeLocked(String route) {
    final t = toolForRoute(route);
    return t != null && isLocked(t);
  }

  /// Сообщает экранам, что состояние замков могло измениться (тариф, модули, льгота): подписаться и перерисоваться.
  static Listenable get changes => Listenable.merge([ServerCapabilities.planNotifier, FuncModules.changes, TariffGrace.changes]);
}
