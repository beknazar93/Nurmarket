import '../api/session_store.dart';
import '../mode/plan_info.dart';
import '../modules/func_modules.dart';

/// 2026-12-13 (режим кассы для терминалов, пакет Г): правило тарифа для весов с отправкой PLU — как `ScalesGate` / `TariffGate.ScalesOneFreePlan`
/// кассы ПК и `labelPrintGate` мобилки (решение владельца 12.12 «Весы на Старте пусть будут, но только 1, а несколько — платно»):
///  • «Стандарт» (и любой неизвестный тариф, и когда плана нет) — весы входят;
///  • «Старт» — ОДНИ весы бесплатно; вторые и далее — модуль «Этикетки и весы» (`labels_scales`), цена ТОЛЬКО с сервера, кнопка «Подключить» ведёт в Маркетплейс;
///  • «Мини» и «Своё» — весы целиком модулем.
/// Нет ответа сервера по модулям (нет связи, старый сервер) — ничего не закрываем (как в кассе: «список дополнений не получен — не закрываем»), но
/// ДОБАВИТЬ вторые весы можно только при подтверждённом модуле. Уже настроенные весы не отнимаются. Роль — как в кассе: настраивать и отправлять
/// владелец и администратор. Взвешивание и чтение весовой этикетки при продаже этим правилом не закрываются — они бесплатны всегда.
enum ScalesAccess {
  /// Экран открыт.
  open,

  /// Кассиру настройка весов не открыта (владелец и администратор).
  noRole,

  /// Весы на этом тарифе подключаются модулем «Этикетки и весы».
  needsModule,
}

class ScalesGate {
  ScalesGate._();

  static const moduleId = FuncModuleIds.labelsScales;

  static bool isStart(PlanInfo plan) => plan.code == 'start';

  /// «Мини» / «Своё»: весы целиком платные (на «Старте» — одни бесплатно).
  static bool isPaidPlan(PlanInfo plan) => plan.code == 'mini' || plan.code == 'custom';

  /// Сервер предлагает модуль (список модулей получен, запись `labels_scales` в нём есть).
  static bool offered(FuncModulesSnapshot? modules) => modules?.item(moduleId) != null;

  static bool moduleOn(FuncModulesSnapshot? modules) => FuncModuleAccess.isOn(modules, moduleId);

  /// Нужна версия приложения новее (модуль включён, но `min_app_version` выше нашей) — какая; иначе null.
  static String? needsUpdate(FuncModulesSnapshot? modules) => FuncModuleAccess.needsUpdate(modules, moduleId);

  /// Цена модуля в месяц ТОЛЬКО с сервера (`monthly` или `price_start`); null — сервер не прислал (сумму не показываем и не выдумываем).
  static double? serverPrice(FuncModulesSnapshot? modules) => modules?.item(moduleId)?.price;

  /// Войти на экран «Весы».
  static ScalesAccess access({required Session? session, required PlanInfo plan, required FuncModulesSnapshot? modules}) {
    if (session == null || !session.isAdmin) return ScalesAccess.noRole;
    if (isPaidPlan(plan) && offered(modules) && !moduleOn(modules)) return ScalesAccess.needsModule;
    return ScalesAccess.open;
  }

  /// Несколько весов открыты: везде, кроме «Старта»; на «Старте» — модуль; список модулей не получен — не закрываем.
  static bool multiOpen(PlanInfo plan, FuncModulesSnapshot? modules) => !isStart(plan) || !offered(modules) || moduleOn(modules);

  /// Несколько весов ПОДТВЕРЖДЕНЫ (модуль включён) — только так можно добавить вторые весы на «Старте».
  static bool multiConfirmed(PlanInfo plan, FuncModulesSnapshot? modules) => !isStart(plan) || moduleOn(modules);

  /// Можно ли добавить ещё одни весы, если сейчас их [count]: первые — всегда, следующие на «Старте» — только с модулем.
  static bool canAdd(PlanInfo plan, FuncModulesSnapshot? modules, int count) => count < 1 || multiConfirmed(plan, modules);

  /// Можно ли отправлять товары на весы с этим номером в списке (с нуля): на «Старте» без модуля — только на первые.
  static bool canSendTo(PlanInfo plan, FuncModulesSnapshot? modules, int indexInList) => indexInList < 1 || multiOpen(plan, modules);
}
