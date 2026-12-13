import '../api/session_store.dart';
import '../mode/plan_info.dart';
import '../modules/func_modules.dart';

/// 2026-12-13 (просьба владельца «подключить телефон как сканер» к терминалу): правило тарифа — как `PhoneLinkHost.ScannerAllowed` кассы ПК
/// (`!PaidTools.IsLocked(PaidTool.PriceCheck)` → «Касса Плюс», модуль `kassa_plus`) и как `ScalesGate` мобилки:
///  • «Стандарт» (и любой неизвестный тариф, и когда плана нет) — телефон-сканер входит;
///  • «Старт», «Мини», «Своё» — модулем «Касса Плюс», цена ТОЛЬКО с сервера, «Подключить» ведёт в Маркетплейс;
///  • ЗАКРЫВАЕМ только при явном «сервер модуль предлагает (запись `kassa_plus` в списке есть), но он не подключён» (как в кассе: «список дополнений не
///    получен — не закрываем»); нет ответа сервера по модулям — ничего не закрываем.
/// Включают и подключают телефоны владелец и администратор (как «Подключить телефон» кассы ПК: право «настройки»); кассир только видит.
enum PhoneScannerAccess {
  /// Экран открыт.
  open,

  /// Кассиру подключение телефонов не открыто (владелец и администратор).
  noRole,

  /// Телефон-сканер на этом тарифе подключается модулем «Касса Плюс».
  needsModule,
}

class PhoneScannerGate {
  PhoneScannerGate._();

  static const moduleId = FuncModuleIds.kassaPlus;

  /// Тарифы, где платное подключается отдельно (на «Стандарте» и без плана — входит).
  static bool isPaidPlan(PlanInfo plan) => plan.code == 'start' || plan.code == 'mini' || plan.code == 'custom';

  /// Сервер предлагает модуль (список получен, запись `kassa_plus` в нём есть).
  static bool offered(FuncModulesSnapshot? modules) => modules?.item(moduleId) != null;

  static bool moduleOn(FuncModulesSnapshot? modules) => FuncModuleAccess.isOn(modules, moduleId);

  /// Нужна версия приложения новее (модуль включён, но `min_app_version` выше нашей) — какая; иначе null.
  static String? needsUpdate(FuncModulesSnapshot? modules) => FuncModuleAccess.needsUpdate(modules, moduleId);

  /// Цена модуля в месяц ТОЛЬКО с сервера; null — сервер не прислал (сумму не показываем и не выдумываем).
  static double? serverPrice(FuncModulesSnapshot? modules) => modules?.item(moduleId)?.price;

  /// Тариф открывает телефон-сканер (роль не учитывается): закрыто только при явном «предлагается, но не подключён».
  static bool tariffOpen(PlanInfo plan, FuncModulesSnapshot? modules) => !(isPaidPlan(plan) && offered(modules) && !moduleOn(modules));

  /// Войти на экран «Телефон как сканер».
  static PhoneScannerAccess access({required Session? session, required PlanInfo plan, required FuncModulesSnapshot? modules}) {
    if (session == null || !session.isAdmin) return PhoneScannerAccess.noRole;
    return tariffOpen(plan, modules) ? PhoneScannerAccess.open : PhoneScannerAccess.needsModule;
  }
}
