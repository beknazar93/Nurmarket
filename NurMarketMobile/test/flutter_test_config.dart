// 2026-12-19 (аудит 19.12, слои): досылка возвратов из очереди подключается регистрацией обработчика модуля «Операции» (в приложении — в main(),
// в фоне — в BackgroundSync.run). Тесты строят SyncService напрямую, минуя main(), поэтому регистрируем здесь, один раз на каждый тестовый файл.
import 'dart:async';

import 'package:nurmarket/features/ops/ops_outbox_handler.dart';

Future<void> testExecutable(FutureOr<void> Function() testMain) async {
  registerOpsOutboxHandlers();
  await testMain();
}
