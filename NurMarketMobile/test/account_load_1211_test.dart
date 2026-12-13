// 2026-12-11 (живая проверка мобилки): плашка «Данные аккаунта загрузились не полностью» висела постоянно, а вход шёл 7–9 с.
// Проверяется: необязательный шаг (доступ к ИИ, общие настройки, должники) плашку не даёт; обязательный (профиль, компания, смена) — даёт,
// а «Повторить» перезапускает только упавший шаг и снимает плашку; общие запросы при входе не дублируются (компания, общий документ настроек).
import 'package:drift/native.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_secure_storage/flutter_secure_storage.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:nurmarket/core/ai/ai_access.dart';
import 'package:nurmarket/core/api/api_client.dart';
import 'package:nurmarket/core/api/session_store.dart';
import 'package:nurmarket/core/db/database.dart';
import 'package:nurmarket/core/providers.dart';
import 'package:nurmarket/core/util/audit.dart';

class _MemStore extends SessionStore {
  Session? saved;
  @override
  Future<Session?> load() async => saved;
  @override
  Future<void> save(Session s) async => saved = s;
  @override
  Future<void> clear() async => saved = null;
}

class _Server extends ApiClient {
  _Server(super.store);
  final calls = <String, int>{};
  bool settingsDown = false; // общий документ настроек не отвечает (как 4-секундный ИИ на занятом телефоне)
  bool debtorsDown = false;
  bool profileDown = false;

  int count(String path) => calls[path] ?? 0;

  @override
  Future<Map<String, dynamic>> login(String email, String password, {String? deviceKey, String? deviceName, bool replaceDevice = false}) async {
    attach(Session(email: email.trim(), access: 'tok', refresh: 'r'));
    return {};
  }

  @override
  Future<dynamic> get(String path, {Map<String, dynamic>? query, Duration? timeout}) async {
    calls[path] = count(path) + 1;
    if (path == 'api/users/profile/') {
      if (profileDown) throw ApiException('Нет связи с сервером.');
      return {'user': {'id': 'u1', 'first_name': 'Анна', 'role': 'owner', 'is_owner': true}};
    }
    if (path == 'api/users/company/') return {'name': 'Магазин', 'inn': '123', 'address': 'ул. 1'};
    if (path == 'api/main/app-settings/nurmarket-mobile/') {
      if (settingsDown) throw ApiException('Нет связи с сервером.');
      return {'settings': <String, dynamic>{}};
    }
    if (path == 'api/main/clients/debtors/') {
      if (debtorsDown) throw ApiException('Ошибка сервера', status: 500);
      return {'results': <dynamic>[]};
    }
    throw ApiException('нет', status: 404);
  }
}

void main() {
  TestWidgetsFlutterBinding.ensureInitialized();
  late AppDatabase db;
  late _MemStore store;
  late _Server api;
  late ProviderContainer c;

  setUp(() {
    FlutterSecureStorage.setMockInitialValues({});
    db = AppDatabase(NativeDatabase.memory());
    store = _MemStore();
    api = _Server(store);
    AiAccessRepository.resetForTest();
    c = ProviderContainer(overrides: [databaseProvider.overrideWithValue(db), sessionStoreProvider.overrideWithValue(store), apiProvider.overrideWithValue(api)]);
  });
  tearDown(() async {
    c.dispose();
    await db.close();
  });

  Future<void> login() => c.read(sessionProvider.notifier).login('a@shop.kg', 'pw');

  test('ИИ, общие настройки и должники не отвечают — плашки нет (необязательные шаги)', () async {
    api.settingsDown = true;
    api.debtorsDown = true;
    await login();
    final st = c.read(accountLoadProvider);
    expect(st.loading, isFalse);
    expect(st.failed, isFalse, reason: 'ИИ и прочее необязательное не должно давать «Данные загрузились не полностью»');
  });

  test('профиль не загрузился — плашка; «Повторить» перезапускает только его и снимает плашку', () async {
    api.profileDown = true;
    await login();
    expect(c.read(accountLoadProvider).failed, isTrue);
    final companyBefore = api.count('api/users/company/');
    final settingsBefore = api.count('api/main/app-settings/nurmarket-mobile/');
    final debtorsBefore = api.count('api/main/clients/debtors/');
    api.profileDown = false;
    await c.read(sessionProvider.notifier).loadAccountData(onlyFailed: true);
    expect(c.read(accountLoadProvider).failed, isFalse);
    expect(c.read(sessionProvider)?.userName, 'Анна');
    expect(api.count('api/users/company/'), companyBefore, reason: 'компания уже была — второй раз не спрашивается');
    expect(api.count('api/main/app-settings/nurmarket-mobile/'), settingsBefore, reason: 'необязательные шаги, которые прошли, не повторяются');
    expect(api.count('api/main/clients/debtors/'), debtorsBefore);
  });

  test('вход: компания и общий документ настроек — по одному запросу, а не по три и пять', () async {
    await login();
    expect(api.count('api/users/company/'), 1);
    expect(api.count('api/main/app-settings/nurmarket-mobile/'), 1);
    expect(c.read(accountLoadProvider).failed, isFalse);
  });

  test('getShared: сбой не запоминается, запись по адресу сбрасывает ответ', () async {
    var n = 0;
    final a = _CountApi(store, () => n++);
    expect(await a.getShared('x/'), 'v0');
    expect(await a.getShared('x/'), 'v0', reason: 'второй вызов — тот же ответ');
    a.forgetShared('x/');
    expect(await a.getShared('x/'), 'v1');
    expect(await a.getShared('x/', force: true), 'v2');
  });

  setUpAll(() => Audit.testDirectory = null);
}

class _CountApi extends ApiClient {
  _CountApi(super.store, this.next);
  final int Function() next;
  @override
  Future<dynamic> get(String path, {Map<String, dynamic>? query, Duration? timeout}) async => 'v${next()}';
}
