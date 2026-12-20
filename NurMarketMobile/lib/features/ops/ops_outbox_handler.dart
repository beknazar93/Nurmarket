import '../../core/api/api_client.dart';
import '../../core/db/database.dart';
import '../../core/sync/outbox_handlers.dart';
import 'ops_repository.dart';

/// 2026-12-19 (аудит 19.12, слои): модуль «Операции» отдаёт ядру очереди ([SyncService], [OutboxMeta]) обработку возвратов через реестр
/// [OutboxHandlers], а не наоборот. Все три метода — те же вызовы [OpsRepository], что раньше стояли прямо в ядре.
class OpsReturnOutboxHandler implements ReturnOutboxHandler {
  const OpsReturnOutboxHandler();

  @override
  Future<void> replay(ApiClient api, AppDatabase db, OutboxData row) => OpsRepository(api, db).replayReturn(row);

  @override
  Future<void> alreadyDone(ApiClient api, AppDatabase db, OutboxData row) => OpsRepository(api, db).returnAlreadyDone(row);

  @override
  Future<void> release(AppDatabase db, OutboxData row) => OpsRepository.releaseQueuedReturn(db, row);
}

/// Регистрация обработчиков модуля при старте: `main()`, фоновая отправка (отдельный изолят) и `test/flutter_test_config.dart`. Повторный вызов безопасен.
void registerOpsOutboxHandlers() {
  OutboxHandlers.returns = const OpsReturnOutboxHandler();
}
