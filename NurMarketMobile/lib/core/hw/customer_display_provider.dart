import 'dart:async';

import 'package:flutter/widgets.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../features/payment/coupons.dart' show effectiveCartProvider;
import '../modules/paid_tools.dart';
import '../providers.dart';
import 'customer_display_service.dart';

/// 2026-12-13: табло покупателя Sunmi. Подписка на уже существующие провайдеры: чек (с купоном — ровно то, что видит кассир), вход в аккаунт,
/// язык, сворачивание приложения. Работает и в обычной продаже, и в режиме кассы для терминалов — оба меняют один и тот же [cartProvider].
/// Не Sunmi — служба сразу выясняет это и больше ничего не делает. Запускается чтением провайдера (одна строка в app.dart).
final customerDisplayProvider = Provider<CustomerDisplayService>((ref) {
  final service = CustomerDisplayService(
    port: const SunmiLcdPort(),
    loadSetting: () async => ref.read(databaseProvider).getSetting(CustomerDisplayService.settingKey),
    saveSetting: (v) async => ref.read(databaseProvider).setSetting(CustomerDisplayService.settingKey, v),
  );

  // 2026-12-19 (аудит тарифов 19.12, п. 2; как PaidTool.CustomerDisplay кассы): модуль «Касса Плюс» не подключён — табло пустое (как без входа);
  // сохранённая настройка не меняется и возвращается после подключения. Состояние замка меняется вместе с тарифом, модулями и льготой.
  bool shown() => ref.read(sessionProvider) != null && PaidTools.isOpen(PaidTool.customerDisplay);
  ref.listen(sessionProvider, (prev, next) {
    service.setContext(store: next?.companyName ?? '', signedIn: next != null && PaidTools.isOpen(PaidTool.customerDisplay));
  }, fireImmediately: true);
  void onPaidChanged() => service.setContext(signedIn: shown());
  PaidTools.changes.addListener(onPaidChanged);
  ref.onDispose(() => PaidTools.changes.removeListener(onPaidChanged));
  ref.listen(prefsProvider.select((p) => p.locale.languageCode), (prev, next) => service.setContext(lang: next), fireImmediately: true);
  ref.listen(effectiveCartProvider, (prev, next) => service.cartChanged(next), fireImmediately: true);

  AppLifecycleListener? lifecycle;
  try {
    lifecycle = AppLifecycleListener(onHide: service.appHidden, onShow: service.appResumed);
  } catch (_) {
    // нет привязки к движку (тест без WidgetsBinding) — сворачивание просто не отслеживается
  }
  ref.onDispose(() {
    lifecycle?.dispose();
    service.dispose();
  });

  unawaited(service.start());
  return service;
});

/// Служба табло или null, если её нельзя получить (тест без базы и сессии): продаже и оплате табло не должно мешать ни при каких условиях.
CustomerDisplayService? customerDisplayOf(WidgetRef ref) {
  try {
    return ref.read(customerDisplayProvider);
  } catch (_) {
    return null;
  }
}

/// То же из места без [WidgetRef] (экран «Оплачено» — обычный StatefulWidget).
CustomerDisplayService? customerDisplayOfContext(BuildContext context) {
  try {
    return ProviderScope.containerOf(context, listen: false).read(customerDisplayProvider);
  } catch (_) {
    return null;
  }
}
