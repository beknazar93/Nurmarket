import 'dart:convert';

import 'package:flutter_secure_storage/flutter_secure_storage.dart';

import '../util/audit.dart';

/// Сессия кассира: токены и выбранная касса — в защищённом хранилище (ТЗ, раздел 1: flutter_secure_storage).
class Session {
  final String email;
  final String access;
  final String refresh;
  final String userId;
  final String userName;
  final String role;

  /// 2026-12-05 (плашка «укажите номер телефона»): роль сервера как есть (owner, admin, …). В [role] лежит подпись для экрана
  /// (role_display), по ней роль точно не определить. '' — сервер роли не прислал или вход сохранён до обновления.
  final String roleCode;
  final String companyName;

  /// 13.10: реквизиты продавца для чека (ИНН, адрес) — из api/users/company/.
  final String companyInn;
  final String companyAddress;
  final bool isOwner;
  final String? cashboxId;
  final String? cashboxName;

  /// 13.10, владелец: «доступы в мобилке работают?» — доступы сотрудника с сервера (флаги can_view_* профиля, как у кассы
  /// PermissionService). null — профиль ещё не загружался (вход до 13.10): тогда по-старому, по роли.
  final List<String>? perms;

  const Session({
    required this.email,
    required this.access,
    required this.refresh,
    this.userId = '',
    this.userName = '',
    this.role = '',
    this.roleCode = '',
    this.companyName = '',
    this.companyInn = '',
    this.companyAddress = '',
    this.isOwner = false,
    this.cashboxId,
    this.cashboxName,
    this.perms,
  });

  static const viewProducts = 'can_view_products';
  static const viewAnalytics = 'can_view_analytics';
  static const viewClients = 'can_view_clients';
  static const viewOrders = 'can_view_orders';
  static const viewShifts = 'can_view_shifts';
  static const viewSettings = 'can_view_settings';
  static const discount = 'can_view_market_discount';
  static const deleteLine = 'can_view_market_delete_cart_item';
  static const employeeReturn = 'can_view_market_employee_return';
  // 2026-10-22 (мобилка, админ, П9): отдельные права, как PosPermissions кассы. «Продажа» на сайте — can_view_sale
  // (can_view_cashier — «Интерфейс кассира»); цена, закупки и поставщики — свои флаги, а не общий «Склад».
  static const sale = 'can_view_sale';
  static const cashier = 'can_view_cashier';
  static const editPrice = 'can_view_market_edit_price';
  static const procurement = 'can_view_market_procurement';
  static const supplier = 'can_view_market_supplier';
  // 2026-10-26 (голос-управление, В7): зарплата и задачи сотрудникам — флаги сервера (EmployeeUpdate: can_view_salary,
  // can_edit_salary, can_view_employees). Выплата и схема оплаты — только с editSalary; смотреть начисления — viewSalary.
  static const viewSalaryFlag = 'can_view_salary';
  static const editSalaryFlag = 'can_edit_salary';
  static const viewEmployees = 'can_view_employees';
  // 2026-10-28 (сотрудники): правка карточки сотрудника (EmployeeUpdate схемы) и допуск к работе на кассе (Б-16, пока не у всех серверов).
  static const editEmployees = 'can_edit_employees';
  static const usePos = 'can_use_pos';

  /// Разделы, которые сайт владельцу открывает всегда (PosPermissions.OwnerSections кассы).
  // 2026-10-26 (голос-управление, В7): и зарплата с сотрудниками — владельцу открыты всегда.
  static const _ownerSections = {viewProducts, viewAnalytics, viewClients, viewOrders, viewSalaryFlag, editSalaryFlag, viewEmployees};

  /// Право как у кассы: флаг с сервера; владельцу — его разделы; продажи/долги — всем. Роль сама прав не даёт.
  bool can(String p) {
    if (p == 'can_view_sales') return true;
    final list = perms;
    if (list == null) {
      // профиль с доступами ещё не загружен — как было до 13.10: администратор всё, кассир — продажа и склад
      const cashier = {viewProducts, discount, deleteLine, employeeReturn};
      return isAdmin || cashier.contains(p);
    }
    if (list.contains(p)) return true;
    return _ownerSections.contains(p) && (isOwner || role.toLowerCase() == 'owner');
  }

  /// 2026-10-22 (мобилка, админ, П9): менять цену продажи и закупки. Владелец и администратор — всегда (карточка
  /// товара программы владельца на ПК право цены не проверяет), сотрудник — только с флагом «Изменение цены».
  bool get canEditPrices => isAdmin || can(editPrice);

  /// 2026-10-30 (ревизия в деньгах, как RevisionShowPurchase кассы): закупка и суммы потерь по ревизии — владельцу и администратору
  /// (и тому, кому открыты «Настройки»); кассиру закупка не показывается.
  bool get canSeePurchase => isAdmin || can(viewSettings);

  /// 2026-10-22 (мобилка, админ, П9): закупочные цены, приёмка с ценами и заказ поставщику. Флаги закупок и поставщиков
  /// сервер ставит по тарифу (комментарий PermissionService кассы), поэтому владельца и администратора не запираем,
  /// а сотруднику нужен «Закупки» или «Поставщики» — раньше хватало одного «Склада».
  bool get canProcure => isAdmin || can(procurement) || can(supplier);

  /// 2026-10-26 (голос-управление, В7): смотреть начисления зарплаты (экран «Зарплата», табель с суммами, голосом «сколько должен»).
  bool get viewSalary => isOwner || can(viewSalaryFlag);

  /// 2026-10-26 (голос-управление, В7): выплачивать зарплату и менять схему оплаты (деньги — только с этим правом).
  bool get editSalary => isOwner || can(editSalaryFlag);

  /// 2026-10-26 (голос-управление, В7): ставить задачи сотрудникам и видеть чужие (администратор или «Сотрудники»).
  bool get manageTasks => isAdmin || can(viewEmployees);

  /// 2026-10-28 (сотрудники): менять личные данные, создавать и увольнять сотрудников — администратор или флаг «Правка сотрудников».
  /// Права доступа (can_view_*) по-прежнему правит тот, кому открыты «Настройки» (как было).
  bool get canEditStaff => isAdmin || can(editEmployees);

  /// Разделы, которым кроме [routePermission] нужны закупки (см. [canProcure]).
  static const _procureRoutes = {'/admin/receive', '/admin/purchase', '/admin/invoice', '/admin/purchases', '/admin/quick-receipt', '/admin/min-order', '/admin/ai-procurement'}; // 2026-12-19: «ИИ-закупщик» — закупки, как «Заказ по минимуму»

  /// Какой доступ нужен для раздела (как разделы десктопа: AdminWindow, меню кассы). null — открыт всем.
  static String? routePermission(String loc) {
    if (loc == '/stock' || loc.startsWith('/stock/')) return viewProducts;
    switch (loc) {
      case '/admin/product':
      case '/admin/receive':
      case '/admin/invoice': // 2026-10-27: загрузка накладной — те же права, что у «Приход»
      case '/admin/smartcam':
      case '/admin/new-product':
      case '/admin/purchase':
      case '/admin/purchases': // 2026-12-13: хаб «Закупки» — те же права, что у приёмки
      case '/admin/quick-receipt': // 2026-12-16 (аудит 16.12): «Быстрая приёмка» и «Заказ по минимуму» — как приёмка кассы: «Склад» + закупки
      case '/admin/min-order':
      case '/admin/ai-procurement': // 2026-12-19 (ТЗ «ИИ-закупщик»): «Склад» + закупки, как «Заказ по минимуму»
        return viewProducts;
      case '/admin/shifts':
        return viewShifts;
      case '/admin/orders':
      case '/admin/pick':
        return viewOrders;
      case '/admin/clients':
      case '/admin/quotes':
      case '/rentals':
      case '/rentals/new':
        return viewClients;
      case '/admin/deletions':
      case '/admin/audit':
      case '/admin/advisor':
      case '/admin/summary':
      case '/admin/abc':
      case '/admin/stock-analytics': // 2026-11-27: «Аналитика склада» — раздел аналитики (владелец и администратор)
        return viewAnalytics;
      case '/admin/staff':
      case '/admin/payqr':
      case '/admin/esf':
      case '/admin/debt-access':
        return viewSettings;
      // 2026-10-26 (голос-управление, В7): зарплата — can_view_salary; «Задачи» (/admin/tasks) проверяет canRoute через
      // manageTasks, «Мои задачи» (/tasks/my) открыты всем.
      case '/admin/salary':
        return viewSalaryFlag;
    }
    return null;
  }

  /// «Управление» на главной: администратор/владелец или сотрудник, которому открыт хоть один раздел управления.
  bool get showAdmin => isAdmin || const [viewAnalytics, viewOrders, viewShifts, viewSettings, viewSalaryFlag].any(can) || manageTasks;

  bool canRoute(String loc) {
    // 2026-10-22 (мобилка, админ, П9): уведомления — раздел управления (заказы, долги, остатки), раньше открывался всем.
    if (loc == '/admin' || loc == '/admin/notifications') return showAdmin;
    if (loc == '/admin/tasks') return manageTasks; // 2026-10-26 (голос-управление, В7)
    // 2026-12-13: журнал закупок показывает закупочные цены и долги — закупки и право видеть закупку
    if (loc == '/admin/purchases/journal') return canProcure && canSeePurchase && can(viewProducts);
    // 2026-11-27 (Маркетплейс мобилки): функции и тарифы меняют владелец и администратор (как в кассе); кассиру и сотруднику раздел закрыт
    // 2026-12-19: пункт меню «Оплата тарифа» (условный адрес, экран открывается напрямую) — тоже только владелец и администратор
    if (loc == '/admin/marketplace' || loc == '/admin/subscription') return isAdmin;
    // 2026-10-28 (сотрудники): список сотрудников сервер отдаёт по can_view_employees (Б-16), а права правят с «Настройками».
    if (loc == '/admin/staff') return isAdmin || can(viewSettings) || can(viewEmployees);
    final p = routePermission(loc);
    if (p != null && !can(p)) return false;
    return !_procureRoutes.contains(loc) || canProcure;
  }

  /// Администратор и владелец видят управление; кассир — только продажу и склад (ТЗ, раздел 5).
  bool get isAdmin {
    final r = role.toLowerCase();
    return isOwner || r.contains('owner') || r.contains('admin') || r.contains('владел') || r.contains('админ');
  }

  /// 2026-12-05 (плашка «укажите номер телефона», просьба бэкенда): только role = owner или admin — свои названия должностей
  /// вроде «Администратор зала» сюда не попадают (в отличие от [isAdmin]).
  bool get isOwnerOrAdminRole {
    final r = (roleCode.isNotEmpty ? roleCode : role).toLowerCase();
    return isOwner || r == 'owner' || r == 'admin';
  }

  Session copyWith({
    String? access,
    String? refresh,
    String? userId,
    String? userName,
    String? role,
    String? roleCode,
    String? companyName,
    String? companyInn,
    String? companyAddress,
    bool? isOwner,
    String? cashboxId,
    String? cashboxName,
    List<String>? perms,
  }) => Session(
    email: email,
    access: access ?? this.access,
    refresh: refresh ?? this.refresh,
    userId: userId ?? this.userId,
    userName: userName ?? this.userName,
    role: role ?? this.role,
    roleCode: roleCode ?? this.roleCode,
    companyName: companyName ?? this.companyName,
    companyInn: companyInn ?? this.companyInn,
    companyAddress: companyAddress ?? this.companyAddress,
    isOwner: isOwner ?? this.isOwner,
    cashboxId: cashboxId ?? this.cashboxId,
    cashboxName: cashboxName ?? this.cashboxName,
    perms: perms ?? this.perms,
  );

  Map<String, dynamic> toJson() => {
    'email': email,
    'access': access,
    'refresh': refresh,
    'userId': userId,
    'userName': userName,
    'role': role,
    'roleCode': roleCode,
    'companyName': companyName,
    'companyInn': companyInn,
    'companyAddress': companyAddress,
    'isOwner': isOwner,
    'cashboxId': cashboxId,
    'cashboxName': cashboxName,
    'perms': perms,
  };

  static Session fromJson(Map<String, dynamic> j) => Session(
    email: j['email'] as String? ?? '',
    access: j['access'] as String? ?? '',
    refresh: j['refresh'] as String? ?? '',
    userId: j['userId'] as String? ?? '',
    userName: j['userName'] as String? ?? '',
    role: j['role'] as String? ?? '',
    roleCode: j['roleCode'] as String? ?? '',
    companyName: j['companyName'] as String? ?? '',
    companyInn: j['companyInn'] as String? ?? '',
    companyAddress: j['companyAddress'] as String? ?? '',
    isOwner: j['isOwner'] as bool? ?? false,
    cashboxId: j['cashboxId'] as String?,
    cashboxName: j['cashboxName'] as String?,
    perms: (j['perms'] as List?)?.map((e) => e.toString()).toList(),
  );

  /// Флаги can_* = true и списки permissions из ответа профиля (как ExtractPermissionNames кассы).
  static List<String> extractPerms(Object? payload) {
    final out = <String>{};
    void visit(Object? e, int depth) {
      if (depth > 5) return;
      if (e is List) {
        for (final it in e) {
          if (it is String && it.isNotEmpty) {
            out.add(it);
          } else {
            visit(it, depth + 1);
          }
        }
        return;
      }
      if (e is! Map) return;
      for (final entry in e.entries) {
        final k = entry.key.toString();
        if (k.startsWith('can_') && entry.value == true) {
          out.add(k);
          continue;
        }
        if (const {'permissions', 'user_permissions', 'access_rights', 'rights', 'user', 'profile', 'data', 'cashier'}.contains(k)) {
          visit(entry.value, depth + 1);
        }
      }
    }

    visit(payload, 0);
    return out.toList();
  }
}

class SessionStore {
  static const _key = 'nurmarket.session';
  static const _storage = FlutterSecureStorage();

  Future<Session?> load() async {
    try {
      final raw = await _storage.read(key: _key);
      if (raw == null || raw.isEmpty) return null;
      return Session.fromJson(jsonDecode(raw) as Map<String, dynamic>);
    } catch (e) {
      Audit.logThrottled('session.load', 'вход: сохранённая сессия не прочитана: $e'); // 2026-12-18 (аудит 18.12): раньше молча — человека просто выкидывало на экран входа
      return null;
    }
  }

  Future<void> save(Session s) => _storage.write(key: _key, value: jsonEncode(s.toJson()));

  Future<void> clear() => _storage.delete(key: _key);
}
