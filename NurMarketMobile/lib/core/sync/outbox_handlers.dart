import '../api/api_client.dart';
import '../db/database.dart';

/// 2026-12-19 (аудит 19.12, оптимизация и слои): обработчик записей очереди вида `return` (возврат без связи).
/// Раньше `core/sync` напрямую импортировал `features/ops` (core → features). Теперь ядро знает только этот интерфейс, а модуль «Операции»
/// сам регистрирует свою реализацию при старте ([OutboxHandlers.returns], см. `registerOpsOutboxHandlers` в features/ops).
/// Поведение досылки не менялось: те же вызовы, что были у `OpsRepository`.
abstract interface class ReturnOutboxHandler {
  /// Досылка возврата из очереди тем же ключом и телом, что у онлайн-возврата; [ApiException] пробрасывается — очередь решает сама.
  Future<void> replay(ApiClient api, AppDatabase db, OutboxData row);

  /// Сервер ответил 409 idempotency_conflict: возврат с этим ключом у него уже есть — запись «отправлено» с пометкой «сверьте».
  Future<void> alreadyDone(ApiClient api, AppDatabase db, OutboxData row);

  /// Кассир «снял» не принятый сервером возврат: он больше не занимает остаток чека в журнале возвратов, ключ повтора забыт.
  Future<void> release(AppDatabase db, OutboxData row);
}

/// Реестр обработчиков очереди по виду записи. Заполняется при старте приложения, фоновой задачи и тестов.
class OutboxHandlers {
  OutboxHandlers._();

  /// Обработчик записей `return`. null — модуль «Операции» не зарегистрирован (досылка возврата невозможна, см. [requireReturns]).
  static ReturnOutboxHandler? returns;

  /// Обработчик для досылки: не зарегистрирован — ошибка (запись остаётся в очереди и досылается после регистрации, деньги не теряются).
  static ReturnOutboxHandler requireReturns() =>
      returns ?? (throw StateError('Обработчик возвратов очереди не зарегистрирован (registerOpsOutboxHandlers).'));
}
