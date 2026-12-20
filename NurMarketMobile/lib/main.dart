import 'package:flutter/foundation.dart';
import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import 'app.dart';
import 'core/api/api_client.dart';
import 'core/catalog/global_products.dart';
import 'core/db/database.dart';
import 'core/providers.dart';
import 'core/mode/mode_provider.dart';
import 'features/ops/ops_outbox_handler.dart' show registerOpsOutboxHandlers;
import 'features/terminal/terminal_mode.dart';
import 'core/modules/tariff_grace.dart';
import 'core/sync/account_switch.dart';
import 'core/sync/outbox_meta.dart';
import 'core/tester/tester_mode.dart' show AppBuild;
import 'core/util/audit.dart';
import 'core/util/error_reporter.dart';
import 'core/util/numeric_focus.dart';
import 'core/util/photo_cache.dart';

/// NurMarket на телефоне (Flutter). ТЗ: docs/ТЗ для мобильного приложения (Flutter).md.
Future<void> main() async {
  WidgetsFlutterBinding.ensureInitialized();
  NumericFocus.install(); // 2026-11-26: «0» в числовом поле выделяется при фокусе, пустое поле → «0»
  // 2026-10-29 (аудит мобилки, п. 3.9): падения нигде не собирались — владелец о них не знал. Теперь ошибка Flutter и
  // необработанная ошибка Dart пишутся в журнал приложения («Журнал действий», вид «Сбой»); приложение продолжает работать.
  final defaultOnError = FlutterError.onError;
  FlutterError.onError = (details) {
    Audit.log('error', _short('${details.exceptionAsString()} · ${details.stack?.toString().split('\n').take(3).join(' | ') ?? ''}'), countAsMinor: false);
    if (!details.silent) ErrorReporter.crash(details.exception, details.stack); // 2026-12-16 (аудит 16.12, дыра 12): падение уходит и на сервер
    defaultOnError?.call(details);
  };
  PlatformDispatcher.instance.onError = (error, stack) {
    Audit.log('error', _short('$error · ${stack.toString().split('\n').take(3).join(' | ')}'), countAsMinor: false);
    ErrorReporter.crash(error, stack);
    return true;
  };
  // 2026-10-30 (оптимизация): кэш декодированных картинок в памяти 60 МБ вместо 100 МБ по умолчанию — на телефонах с 2–3 ГБ ОЗУ
  PaintingBinding.instance.imageCache.maximumSizeBytes = 60 << 20;
  ApiClient.clientTag = 'mobile/${AppBuild.version}'; // 2026-11-05: метка клиента для сервера (source чека)
  registerOpsOutboxHandlers(); // 2026-12-19 (аудит 19.12, слои): модуль «Операции» сам подключает досылку возвратов к очереди (core больше не импортирует features/ops)
  final db = AppDatabase();
  final container = ProviderContainer(overrides: [databaseProvider.overrideWithValue(db)]);
  // Язык и вход читаются параллельно — заставка висит меньше (13.10, «открытие очень долгое»).
  // 2026-12-11 (холодный старт): «Простой режим» (одна настройка из базы) читается в том же пакете, а не отдельным шагом после — раньше три чтения шли друг за другом
  // 2026-11-20 (тариф «Мини»): переключатель «Простой режим» читается до первого кадра — оболочка не мигает
  final (_, signedIn, _, _) = await (
    container.read(prefsProvider.notifier).load(),
    container.read(sessionProvider.notifier).restore(),
    container.read(simpleModeProvider.notifier).load(),
    container.read(terminalModeProvider.notifier).load(), // 2026-12-13: «Режим кассы как на компьютере» — настройка устройства, читается до первого кадра
  ).wait;
  // 2026-11-05 (ревью волн 0–3, М-1): вход восстановлен до runApp, а ref.listen в app.dart срабатывает только на изменение —
  // владелец и имя для журнала ставим здесь, иначе после перезапуска записи «delete» шли без владельца, а журнал показывал чужие.
  final restored = container.read(sessionProvider);
  Audit.currentUser = restored?.userName ?? '';
  Audit.currentOwner = OutboxMeta.ownerOf(restored);
  // 2026-12-13: льгота 30 дней по тарифам — действующим считается вход, что был на телефоне до этого запуска (сохранённый вход или прошлый владелец данных)
  await TariffGrace.bootstrap(db, signedInOwners: [OutboxMeta.ownerOf(restored), (await db.getSetting(AccountSwitch.lastOwnerKey)) ?? '']);
  TariffGrace.owner = OutboxMeta.ownerOf(restored);
  // 2026-12-16 (аудит 16.12, дыры 12–13): отчёты о падениях и суточная сводка уходят на сервер поддержки (как у кассы); вход уже восстановлен
  final api = container.read(apiProvider);
  ErrorReporter(
    send: (body) => api.post(ErrorReporter.path, body: body),
    canSend: () => api.session != null,
    version: AppBuild.version,
    os: ErrorReporter.osDescription(),
  ).start();
  runApp(
    UncontrolledProviderScope(
      container: container,
      child: NurMarketApp(signedIn: signedIn),
    ),
  );
  // 2026-12-10 (аудит, быстродействие): несрочное — после первого кадра, чтобы не делить время запуска с чтением диска.
  // 2026-10-27: справочник готовых наименований NurCRM открывается заранее, в фоне (первый запуск копирует его из assets)
  // 2026-10-30 (оптимизация, п. 12): дисковый кэш фото не больше 200 МБ — лишнее удаляется в фоне (не чаще раза в 6 часов)
  WidgetsBinding.instance.addPostFrameCallback((_) {
    container.read(globalProductsProvider).warmUp();
    PhotoCache.trim();
  });
}

/// Запись о сбое в журнале — не длиннее 400 знаков (стек обрезается).
String _short(String s) => s.length <= 400 ? s : '${s.substring(0, 400)}…';
