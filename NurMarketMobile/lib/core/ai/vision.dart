import 'dart:async';
import 'dart:convert';
import 'dart:io' show HttpClient;
import 'dart:typed_data';

import 'package:crypto/crypto.dart';
import 'package:dio/dio.dart';
import 'package:dio/io.dart';
import 'package:flutter/foundation.dart' show visibleForTesting;
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_secure_storage/flutter_secure_storage.dart';

import '../api/api_client.dart';
import '../catalog/catalog_matcher.dart';
import '../catalog/product_matcher.dart' show autoGap, autoScore;
import '../db/database.dart';
import '../providers.dart';
import 'ai_access.dart';
import 'ai_image.dart';
import 'assistant/ai_journal.dart';
import 'chat_toolkit.dart';
import 'cam_aliases.dart';
import 'gemini_keys.dart';
import 'scale_reading.dart';

/// 2026-11-20 (владелец: «Асу» и «Асу со вкусом клубники» — один товар, отличается только вкус): вариант товара в накладной —
/// вкус/цвет/размер, его штрихкод и сколько принято. Пустой [label] — «обычный» (без вкуса). Из них собирается одна карточка товара:
/// код первого варианта — основной, остальные — дополнительные штрихкоды с названием варианта.
class SeenVariant {
  final String label;
  final String barcode;
  final double qty;
  const SeenVariant({this.label = '', this.barcode = '', this.qty = 1});
}

/// Что увидела камера на снимке.
class SeenItem {
  final String name;
  final String brand;
  final String size;
  final String barcode;
  final int count;
  final double labelPrice;

  /// 2026-11-08: дробное количество из накладной («2,5 кг», «10,5 л»): `count` — целое для штучных (полка, чек), а накладная с литрами
  /// и килограммами раньше округлялась до целого. null — количество целое, берём [count].
  final double? qty;

  /// 2026-11-08: единица из накладной как написано («л», «кг», «шт»); пусто — не указана. Нужна только новому товару: у товара из базы единица — из карточки.
  final String unit;

  /// 2026-10-27: название по-русски, как назвал бы продавец (ИИ отвечает name_ru); пусто — ИИ его не дал.
  final String nameRu;

  /// 2026-11-20: накладная с группировкой вариантов: базовое название БЕЗ вкуса/цвета/размера и сам вариант (пусто — не указаны).
  final String base;
  final String variant;

  /// Несколько вариантов одного товара, собранных в одну позицию ([variants] ≥ 2); пусто — обычная строка.
  final List<SeenVariant> variants;
  const SeenItem({
    required this.name,
    this.brand = '',
    this.size = '',
    this.barcode = '',
    this.count = 1,
    this.labelPrice = 0,
    this.nameRu = '',
    this.qty,
    this.unit = '',
    this.base = '',
    this.variant = '',
    this.variants = const [],
  });

  /// Сколько принять: дробное из накладной или целое [count].
  double get amount => qty ?? count.toDouble();
  // 2026-11-20: бренд не повторяется, если название и так с него начинается («Асу» + «Асу» → «Асу»)
  String get title => [if (!name.toLowerCase().startsWith(brand.trim().toLowerCase()) || brand.trim().isEmpty) brand, name, size].where((x) => x.trim().isNotEmpty).join(' ');

  /// 2026-10-27: то же по-русски («Спрайт 1 л» вместо «Sprite 1 L») — второй вариант для сверки с каталогом.
  String get titleRu => nameRu.trim().isEmpty ? '' : [brand, nameRu, size].where((x) => x.trim().isNotEmpty).join(' ');
}

/// Увиденное + лучшие совпадения в каталоге (score 0..1; ≥ 0.99 — штрихкод совпал).
class SeenMatch {
  final SeenItem seen;
  final List<(Product, double)> candidates;
  const SeenMatch(this.seen, this.candidates);
  Product? get best => candidates.isNotEmpty && candidates.first.$2 >= 0.5 ? candidates.first.$1 : null;

  /// 2026-10-27: товар, выбранный БЕЗ вопроса: лучший ≥ 0,85 и отрыв от второго ≥ 0,15 (иначе выбирает человек). Остаток на
  /// складе уходит только такому товару — «похоже» ([best]) для денег не годится.
  Product? get picked {
    if (candidates.isEmpty || candidates.first.$2 < autoScore) return null;
    if (candidates.length > 1 && candidates.first.$2 - candidates[1].$2 < autoGap) return null;
    return candidates.first.$1;
  }
}

/// 2026-10-27: чем закончилась попытка ИИ — для понятного текста вместо общего «не ответил».
enum VisionIssue { quota, keyRejected, timeout }

/// 2026-11-20 (владелец: «очень долго думает при скане накладной»): этапы разбора снимка для окна ожидания — вместо вечной крутилки.
enum RecognizeStage { compress, read, match }

class VisionException implements Exception {
  final String message;
  final bool noKey;

  /// 2026-10-27: причина (лимит / Google отклонил ключ / долго не отвечает) и момент, когда можно пробовать снова.
  final VisionIssue? issue;
  final DateTime? until;
  const VisionException(this.message, {this.noKey = false, this.issue, this.until});

  /// Нужна кнопка «Настройка ИИ»: ключа нет, его отклонил Google или кончился лимит (поможет второй ключ).
  bool get showSettings => noKey || issue == VisionIssue.quota || issue == VisionIssue.keyRejected;
  @override
  String toString() => message;
}

/// 2026-10-27: что случилось с последней попыткой чата (код, модель, хвост ключа) — для журнала и экрана «Ключи Gemini».
class _ChatFail {
  /// Общий срок вышел — фоновая работа этого вопроса больше не шлёт запросов в Google (лимит общий с кассой и ботом).
  bool cancelled = false;

  /// 2026-10-27: короткий вопрос без сводки магазина — первой модели даём меньше времени.
  bool fast = false;

  /// 2026-11-26 (жалоба «ИИ тормозит»): показывать ответ по мере прихода (потоковый запрос Gemini). null — ответ ждётся целиком.
  void Function(String partial)? onPartial;

  /// 2026-11-27 (доступы советника ко всем разделам): инструменты чтения и навигации для этого вопроса (function calling Gemini).
  /// null — обычный чат без инструментов.
  ChatToolkit? toolkit;
  VisionIssue? issue;
  DateTime? until;
  String? model;
  Object? code;
  String? keyTail;
  String? detail;
}

/// 2026-10-26 (владелец: ИИ — не больше 2 сотрудникам магазина): у этого сотрудника нет права на ИИ. [message] уже на языке
/// интерфейса («ИИ доступен только 2 сотрудникам магазина: …. Обратитесь к владельцу»); наследует VisionException, поэтому
/// старые `on VisionException` показывают его как есть, а не «нет ключа». [names] — кому ИИ разрешён.
class AiAccessDenied extends VisionException {
  final List<String> names;
  const AiAccessDenied(super.message, {this.names = const []});
}

/// 13.10, доски Т9–Т10 «Умная камера» и вопрос владельца «умная камера при продаже в телефоне где?»: снимок → Gemini
/// (тот же ключ и те же модели, что у Нур Советника на кассе — TelegramAiChat: секрет TelegramAiKey из личных настроек
/// NurCRM api/users/app-settings/…; на телефоне его можно ввести и самому) → список товаров на снимке → совпадения
/// с каталогом телефона (штрихкод, затем слова названия). Ключ хранится в защищённом хранилище телефона.
class VisionService {
  final ApiClient api;
  final AppDatabase db;
  // 2026-10-22 (советник мобилки): [http] — для тестов на фейках (без сети).
  VisionService(this.api, this.db, {Dio? http}) : _ownHttp = http == null, _http = http ?? _newHttp();

  /// 2026-12-05 (скорость «по виду»): свободное соединение с Google живёт 20 с (у Dio по умолчанию 3 с) — соединение, открытое,
  /// пока кассир наводит камеру ([preconnect]), доживает до снимка, и сверка с эталонами идёт по нему же без нового TLS.
  static const keepAlive = Duration(seconds: 20);

  static Dio _newHttp() => Dio(BaseOptions(connectTimeout: const Duration(seconds: 15), receiveTimeout: const Duration(seconds: 60)))
    ..httpClientAdapter = IOHttpClientAdapter(createHttpClient: () => HttpClient()..idleTimeout = keepAlive);

  /// Свой Dio (не подменён тестом) — только тогда есть смысл заранее открывать соединение.
  final bool _ownHttp;
  DateTime _preconnectAt = DateTime(2000);

  /// 2026-12-05: открыть соединение с Google заранее (камера открыта, снимка ещё нет): имя, TCP и TLS на мобильной сети — это
  /// 0,3–1 с на первый запрос. Пустой HEAD без ключа и без данных: лимит запросов не тратится. Ошибки не важны.
  Future<void> preconnect() async {
    if (!_ownHttp || DateTime.now().difference(_preconnectAt) < const Duration(seconds: 15)) return;
    _preconnectAt = DateTime.now();
    try {
      await _http.head<dynamic>(
        'https://generativelanguage.googleapis.com/',
        options: Options(validateStatus: (_) => true, sendTimeout: const Duration(seconds: 5), receiveTimeout: const Duration(seconds: 5)),
      );
    } catch (_) {
      // нет связи — об этом скажет сам запрос
    }
  }

  /// 2026-12-05: пока открывается камера — перечитать (если пора) правило доступа и ключи и открыть соединение. Ничего не
  /// показывает и не бросает: то же самое проверит сам запрос к ИИ и дождётся этой же загрузки.
  void prepare() {
    preconnect().ignore();
    key().then((_) {}, onError: (_) {});
  }

  /// 2026-12-05: в памяти уже есть рабочий ключ этого пользователя и право на ИИ — камеру можно открывать сразу, а устаревшее
  /// (старше 5–10 минут) перечитать, пока кассир наводит ([prepare]). Раньше нажатие «по виду» ждало 1–3 запроса к серверу.
  bool get readyNow {
    if (_cachedFor != api.session?.userId || _list.isEmpty || _firstUsable() == null) return false;
    final policy = AiAccessRepository(api, db).remembered;
    return policy != null && AiAccess.canUse(api.session, policy);
  }

  static const _models = ['gemini-3.5-flash-lite', 'gemini-flash-lite-latest', 'gemini-3.1-flash-lite', 'gemini-flash-latest', 'gemini-3.5-flash'];
  static const _storage = FlutterSecureStorage();
  static const _keyName = 'ai.gemini';
  static String? _workingModel;
  final Dio _http;

  /// 2026-11-20: системный запрос для накладной. [group] — просить g (базовое название), v (вариант), m (бренд) у вариантов одного товара;
  /// [command] — «Своя команда ИИ» владельца (до 300 знаков), добавляется в конец. Без группировки запрос короче — ответ не длиннее прежнего.
  static String invoiceSystemText({required bool group, String command = ''}) {
    final cmd = command.replaceAll(RegExp(r'\s+'), ' ').trim();
    return 'Ты читаешь накладные поставщиков в Кыргызстане по фото. Отвечай ТОЛЬКО JSON-массивом объектов {"n","q","u","p","b"}: n — название товара как в накладной, без пересказа; q — количество числом (может быть дробным); u — единица (шт, кг, л, м) или пустая строка; p — цена за единицу числом или 0; b — штрихкод или артикул, если для него есть колонка, иначе пустая строка. Одна строка накладной — один объект, в порядке накладной. Итоги, шапку и пояснения не добавляй. Не выдумывай: строку не разобрать — пропусти её.'
        '${group ? ' Если строка — вариант одного и того же товара (вкус, цвет, размер, аромат), добавь g — базовое название товара БЕЗ вкуса, цвета и размера (одинаковое у всех вариантов, например «Асу») и v — вариант (например «клубника»; у обычного варианта v пустая строка); отдельный бренд, если он виден, — m. Для обычных товаров g, v и m не указывай.' : ''}'
        '${cmd.isEmpty ? '' : ' Указание владельца магазина (формат ответа не менять): «${cmd.length > 300 ? cmd.substring(0, 300) : cmd}».'}';
  }

  /// Системный запрос для товаров на фото. 2026-10-27: короткое name, name_ru — по-русски (каталог магазина в основном
  /// русский/смешанный), без описаний. 2026-12-05 (скорость «по виду»): в режиме «sale» не просим цену с ценника и единицу
  /// накладной — в продаже и поиске они не используются, а время ответа растёт с его длиной.
  static String photoSystemText(String mode) {
    final sale = mode == 'sale';
    return 'Ты распознаёшь товары магазина в Кыргызстане по фото. Отвечай ТОЛЬКО JSON-массивом объектов {"name","name_ru","brand","size","barcode","count"${sale ? '' : ',"label_price","unit"'}}. ${sale ? '' : 'unit — единица измерения из накладной (шт, кг, л, м), если указана, иначе пусто. '}name — как написано на упаковке, коротко (вид, вкус), без описаний и рекламных слов; brand — марка как на упаковке; size — объём или вес; name_ru — то же название по-русски, как назвал бы продавец. Не выдумывай: неуверен — пиши, что видно, barcode пустой.';
  }

  /// 2026-11-20: сроки чтения накладной: всего и первой попытки (для проверок меняются).
  @visibleForTesting
  static Duration invoiceTotal = const Duration(seconds: 30);
  @visibleForTesting
  static Duration invoiceFirstTry = const Duration(seconds: 20);

  /// 2026-11-20: окно «Узнаю товар…» слушает этапы разбора (сжатие → чтение ИИ → сопоставление) и может отменить запрос.
  /// Полями, а не параметрами [recognize]: у неё есть подменяющие фейки в тестах (как [fastChat]). Ставит и снимает [recognizeBytes].
  void Function(RecognizeStage stage)? onStage;
  CancelToken? cancelToken;

  /// 2026-11-20 (владелец: «объединять вкусы в один товар», «Своя команда ИИ»): накладная — просить у ИИ базовое название и вариант
  /// (вкус, цвет, размер) каждой строки; [aiCommand] — текст владельца, добавляется к запросу. Ставит [recognizeBytes], читается в
  /// начале [recognize] (как [cancelToken]).
  bool invoiceGroup = false;
  String aiCommand = '';

  /// 2026-10-29 (полная изоляция аккаунтов): секреты ИИ в защищённом хранилище телефона — вход другим аккаунтом их стирает.
  static const accountSecretKeys = [_keyName, _sharedKeyName, _badKeysName, _extraName, 'ai.groq', 'ai.openrouter'];

  /// 2026-10-29: вошёл другой аккаунт — всё запомненное в памяти (ключи, модель, правило ИИ, «не подошло») забывается.
  static void forgetAccount() {
    _loading = null;
    _workingModel = null;
    _thinkStep.clear();
    _list = const [];
    _cloudList = const [];
    GeminiKeyPool.reset();
    _cachedFor = null;
    _cachedAt = DateTime(2000);
    _noKeyUntil = DateTime(2000);
    _bad = null; // перечитать из хранилища телефона (как после перезапуска)
    _groq = null;
    _openRouter = null;
    _fallbackLoaded = false;
    lastChatError = null;
    lastChatModel = null;
    AiAccessRepository.resetForTest();
  }

  /// 2026-10-22 (советник мобилки): сброс запомненных модели и шагов «размышлений» — для тестов.
  @visibleForTesting
  static void resetForTest() => forgetAccount();

  /// 2026-10-27: прошло 10 минут — запомненный список ключей надо перечитать (для тестов; без выхода из программы).
  @visibleForTesting
  static void expireCacheForTest() {
    _cachedAt = DateTime(2000);
    _noKeyUntil = DateTime(2000);
  }

  // 2026-10-22 (советник мобилки, аудит С-1…С-4): где искать ключ и что уже известно.
  static const _sharedKeyName = 'ai.gemini.shared';
  static const _badKeysName = 'ai.gemini.bad';
  // 2026-10-27 (дополнительные ключи): остальные ключи списка (строка JSON, формат — gemini_keys.dart).
  static const _extraName = 'ai.gemini.extra';
  // Список ключей Gemini: основной первым. Это и есть «запомненное» на 10 минут (раньше — один _cached).
  static List<GeminiKeyEntry> _list = const [];
  // Что в последний раз ответило облако (нужно, чтобы при замене знать, какие облачные ключи заменены).
  static List<GeminiKeyEntry> _cloudList = const [];
  static DateTime _cachedAt = DateTime(2000);
  static DateTime _noKeyUntil = DateTime(2000);

  /// 2026-11-01 (аудит 10 из 10, М-09): ключей на телефоне нет, а облако не ответило — это «нет связи», а не «ключа ИИ нет».
  static bool _cloudOffline = false;
  bool get cloudUnreachable => _cloudOffline;
  static String? _cachedFor;
  static Set<String>? _bad;

  /// Отпечаток ключа (сам ключ в список «не подошёл» не пишется).
  static String _fp(String k) => sha256.convert(utf8.encode(k.trim())).toString().substring(0, 16);

  Future<Set<String>> _badKeys() async {
    if (_bad != null) return _bad!;
    try {
      final raw = await _storage.read(key: _badKeysName);
      final list = raw == null ? const [] : jsonDecode(raw);
      return _bad = {for (final x in list is List ? list : const []) x.toString()};
    } catch (_) {
      return _bad = <String>{};
    }
  }

  Future<void> _saveBad() async {
    try {
      final list = _bad!.toList();
      await _storage.write(key: _badKeysName, value: jsonEncode(list.length > 60 ? list.sublist(list.length - 60) : list));
    } catch (_) {
      // хранилище телефона недоступно — помним до перезапуска
    }
  }

  /// 2026-10-22 (аудит С-2): ключ не подошёл (Google ответил «API key not valid» и т. п.) — запоминаем его отпечаток и больше
  /// не берём, пока ключ в облаке не сменится (новый ключ — новый отпечаток) или ключ не вставят вручную заново.
  /// 2026-10-27: в этот же список попадают ключи, которые пользователь ЗАМЕНИЛ или убрал (см. [_retire]): иначе старый ключ из
  /// облака («облако первым») через 10 минут или после перезапуска возвращался и перекрывал замену.
  Future<void> markBadKey(String k) async {
    if (k.trim().isEmpty) return;
    (await _badKeys()).add(_fp(k));
    await _saveBad();
    _cachedAt = DateTime(2000);
    _noKeyUntil = DateTime(2000);
  }

  bool _isBad(String key) => _bad?.contains(_fp(key)) ?? false;

  Future<void> _unmarkBad(String k) async {
    if ((await _badKeys()).remove(_fp(k))) await _saveBad();
  }

  Future<String?> _read(String name) async {
    try {
      final v = await _storage.read(key: name);
      return v == null || v.trim().isEmpty ? null : v.trim();
    } catch (_) {
      return null; // хранилище телефона не читается (ключи Android сброшены) — как будто ключа нет, без падения
    }
  }

  /// 2026-10-22 (аудит С-3): личные настройки кассы и программы владельца — одновременно, срок 4 с. null — сервер не ответил
  /// (нет связи); пустая карта — ответил, но ключей нет.
  Future<Map<String, dynamic>?> cloudSecrets() async {
    var answered = false;
    Future<Map?> one(String app) async {
      try {
        final data = await api.get('api/users/app-settings/$app/', timeout: const Duration(seconds: 4)).timeout(const Duration(seconds: 4));
        answered = true;
        final secrets = data is Map && data['settings'] is Map ? (data['settings'] as Map)['secrets'] : null;
        return secrets is Map ? secrets : null;
      } on ApiException catch (e) {
        if (e.status != null) answered = true; // настроек этой программы нет — сервер ответил
        return null;
      } catch (_) {
        return null; // срок вышел или нет связи
      }
    }

    final both = await Future.wait([one('nurmarket-kassa'), one('nurmarket-owner')]);
    if (!answered) return null;
    final out = <String, dynamic>{};
    // С конца: при совпадении остаётся значение кассы. Скрытые значения («****») не берём — как SettingsCloudSync кассы.
    for (final m in both.reversed) {
      if (m == null) continue;
      m.forEach((k, v) {
        // 2026-10-27: список ключей (TelegramAiKeysExtra) сервер может отдать и объектом, а не строкой JSON
        final t = (v is Map || v is List ? jsonEncode(v) : v?.toString())?.trim() ?? '';
        if (t.isNotEmpty && !t.contains('*') && !t.contains('•')) out['$k'] = t;
      });
    }
    return out;
  }

  /// 2026-10-22: другой пользователь вошёл на этом телефоне — запомненное прежнего забываем.
  void _checkUser() {
    final who = api.session?.userId;
    if (who == _cachedFor) return;
    _cachedFor = who;
    _list = const [];
    _cloudList = const [];
    _cachedAt = DateTime(2000);
    _noKeyUntil = DateTime(2000);
    _groq = null;
    _openRouter = null;
    _fallbackLoaded = false;
  }

  String get _companyTag => '${api.session?.companyInn ?? ''}|${api.session?.companyName ?? ''}';

  /// 2026-10-26 (владелец: ИИ — не больше 2 сотрудникам): правило «кому разрешён ИИ» (общие настройки магазина + копия телефона).
  Future<AiAccessPolicy> accessPolicy({bool force = false}) => AiAccessRepository(api, db).load(force: force);

  /// 2026-10-26: ЕДИНАЯ проверка права на ИИ. Без права — [AiAccessDenied] с понятным текстом (на языке интерфейса). Её делают
  /// key(), fallbackKeys() и hasChatKey(), а через них — чат Советника, звонок, умная камера, накладная по фото, весы по виду,
  /// описание товара: отдельно проверять нигде не нужно (но экран может спросить заранее — звонок, до запроса микрофона).
  Future<void> requireAccess() async {
    final policy = await accessPolicy();
    if (AiAccess.canUse(api.session, policy)) return;
    throw AiAccessDenied(AiAccess.deniedText(ApiText.l, policy), names: [for (final u in policy.users ?? const <AiAccessUser>[]) u.name]);
  }

  /// Ключ Gemini для запросов к ИИ. Без права на ИИ — [AiAccessDenied] (см. [requireAccess]).
  Future<String?> key() async {
    await requireAccess();
    return _loadKey();
  }

  Future<String?> _loadKey() async {
    await _loadList();
    return _firstUsable();
  }

  /// Первый рабочий ключ списка (включённый, не заменённый, не «недействителен», со свободным лимитом хоть у одной модели).
  String? _firstUsable() => GeminiKeyPool.pickAny(_list, [..._models, _liveModel], retired: _isBad);

  /// Имя «модели» для отметок лимита звонка (Live считает квоту отдельно).
  static const _liveModel = 'live';

  /// 2026-12-05 (скорость «по виду»): чтение ключей, которое уже идёт, — [prepare] и сам снимок не шлют запросы дважды.
  static Future<void>? _loading;
  static String? _loadingFor;

  /// 2026-10-27: читает список ключей Gemini из облака и телефона и запоминает на 10 минут в [_list].
  Future<void> _loadList() {
    _checkUser();
    final now = DateTime.now();
    // 2026-10-22 (аудит С-4): запомненный список — 10 минут, потом перечитать (ключ сменили на ПК — телефон подхватит).
    if (_list.isNotEmpty && now.difference(_cachedAt) < const Duration(minutes: 10)) return Future.value();
    // 2026-10-22 (аудит С-3): «ключа нет» помним 5 минут — без повторных ожиданий при каждом открытии камеры.
    if (_list.isEmpty && now.isBefore(_noKeyUntil)) return Future.value();
    final running = _loading;
    if (running != null && _loadingFor == _cachedFor) return running;
    late final Future<void> f;
    f = _readList(now).whenComplete(() {
      if (identical(_loading, f)) _loading = null;
    });
    _loadingFor = _cachedFor;
    return _loading = f;
  }

  Future<void> _readList(DateTime now) async {
    final bad = await _badKeys();

    // 2026-10-22 (советник мобилки): порядок источников.
    // 1) Личные настройки NurCRM (как у кассы и программы владельца). Было: сначала ключ, когда-то вставленный на телефоне, и
    //    облако не читалось вовсе — владелец сменил ключ на ПК (сейчас в облаке ключ вида «AQ.…»), а телефон остался со старым.
    // 2) Вставленный на телефоне вручную.
    // 3) Ключ этого телефона от прежнего входа владельца или администратора той же компании (аудит С-1). Так же на ПК: ключ ИИ
    //    хранится в настройках компьютера (UserPreferences), и кассир на кассе пользуется ключом, который ввёл владелец.
    // 2026-10-27 (владелец: «смена ключа не работает»): ключи, которые пользователь заменил или убрал на телефоне, лежат в списке
    // `bad` (см. _retire) — старый ключ из облака («облако первым») больше не перекрывает замену. Новый ключ с ПК (другой отпечаток)
    // подхватывается как раньше. Основной ключ и дополнительные берутся из ОДНОГО источника — облако или телефон.
    final cloud = await cloudSecrets();
    if (cloud != null) {
      _takeFallbackKeys(cloud);
      _cloudList = GeminiKeys.parse(cloud['TelegramAiKey']?.toString(), cloud['TelegramAiKeysExtra']);
    }
    var list = <GeminiKeyEntry>[];
    final cloudMain = GeminiKeys.clean(cloud?['TelegramAiKey']);
    if (cloudMain.isNotEmpty && !bad.contains(_fp(cloudMain))) {
      list = _cloudList;
      try {
        final shared = '$_companyTag\n$cloudMain';
        if (await _read(_sharedKeyName) != shared) await _storage.write(key: _sharedKeyName, value: shared);
      } catch (_) {
        // не сохранился на телефоне — в этот раз ключ всё равно есть
      }
    }
    if (list.isEmpty) list = GeminiKeys.parse(await _read(_keyName), await _read(_extraName));
    if (list.isEmpty) {
      final shared = await _read(_sharedKeyName);
      final i = shared?.lastIndexOf('\n') ?? -1;
      if (shared != null && i >= 0 && shared.substring(0, i) == _companyTag) {
        final k = GeminiKeys.clean(shared.substring(i + 1));
        if (k.isNotEmpty && !bad.contains(_fp(k))) list = [GeminiKeyEntry(key: k)];
      }
    }
    // Нет связи — прежний список этого запуска лучше, чем ничего.
    if (list.isEmpty && cloud == null && _list.isNotEmpty) list = _list.where((e) => !bad.contains(_fp(e.key))).toList();
    _list = list;
    _cachedAt = now;
    // 2026-11-01 (М-09): «ключа нет» помним 5 минут только когда облако ответило; без связи спросим снова при следующем вопросе.
    _cloudOffline = list.isEmpty && cloud == null;
    if (list.isEmpty && !_cloudOffline) _noKeyUntil = now.add(const Duration(minutes: 5));
  }

  /// 2026-10-27: пользователь заменил или убрал ключ — старый больше не берём ни из облака, ни из «общего» ключа телефона.
  Future<void> _retire(Iterable<String> keys) async {
    final bad = await _badKeys();
    var changed = false;
    for (final k in keys) {
      if (k.trim().isNotEmpty && bad.add(_fp(k))) changed = true;
    }
    if (changed) await _saveBad();
  }

  /// 14.10, владелец: «в мобилке Нур Советник не работает». На кассе при отказе Gemini (кончился бесплатный лимит,
  /// модель перегружена) советник отвечает через Groq и OpenRouter (AiProviders) — на телефоне был только Gemini, и
  /// советник молчал. Запасные ключи — из тех же личных настроек NurCRM (secrets: GroqApiKey, OpenRouterApiKey).
  static String? _groq;
  static String? _openRouter;
  static bool _fallbackLoaded = false;

  static void _takeFallbackKeys(Map secrets) {
    String? v(String k) => secrets[k]?.toString().trim().isEmpty ?? true ? null : secrets[k].toString().trim();
    _groq ??= v('GroqApiKey');
    _openRouter ??= v('OpenRouterApiKey');
  }

  Future<void> _loadFallbackKeys() async {
    _checkUser();
    if (_fallbackLoaded) return;
    // 2026-10-22 (советник мобилки): облако — первым, как у ключа Gemini (см. key()); ключи телефона — запасные.
    // Облако уже прочитано в key() — второй раз не спрашиваем (аудит С-3: без лишних ожиданий при плохой связи).
    if (_groq == null && _openRouter == null && _cachedAt.year == 2000) {
      final cloud = await cloudSecrets();
      if (cloud != null) _takeFallbackKeys(cloud);
    }
    final g = await _read('ai.groq');
    final o = await _read('ai.openrouter');
    if (g != null) _groq ??= g;
    if (o != null) _openRouter ??= o;
    _fallbackLoaded = true;
  }

  /// 2026-10-22 (советник мобилки): запасные ключи (Groq, OpenRouter) — для проверки «есть ли хоть один ключ» (и тестов).
  Future<({String? groq, String? openRouter})> fallbackKeys() async {
    await requireAccess();
    await _loadFallbackKeys();
    return (groq: _groq, openRouter: _openRouter);
  }

  /// Запасной ответ: OpenAI-совместимый чат Groq (openai/gpt-oss-120b), затем OpenRouter (openrouter/free) — как AiProviders кассы.
  Future<String?> _fallbackChat(String system, List<({bool user, String text})> history, List<String> errors) async {
    final keys = await fallbackKeys();
    final messages = [
      {'role': 'system', 'content': system},
      for (final m in history) {'role': m.user ? 'user' : 'assistant', 'content': m.text},
    ];
    for (final (name, url, model, k) in [
      ('Groq', 'https://api.groq.com/openai/v1/chat/completions', 'openai/gpt-oss-120b', keys.groq),
      ('OpenRouter', 'https://openrouter.ai/api/v1/chat/completions', 'openrouter/free', keys.openRouter),
    ]) {
      if (k == null) continue;
      try {
        // 2026-10-22 (советник мобилки): ответ не JSON (страница ошибки) больше не роняет советника (было post<Map> → TypeError).
        final r = await _http.post<dynamic>(
          url,
          data: {'model': model, 'messages': messages, 'temperature': 0.4, 'max_tokens': 3000},
          options: Options(
            headers: {'Authorization': 'Bearer $k'},
            validateStatus: (_) => true,
            sendTimeout: const Duration(seconds: 20),
            receiveTimeout: const Duration(seconds: 40),
          ),
        );
        final data = r.data is Map ? (r.data as Map).cast<String, dynamic>() : const <String, dynamic>{};
        if ((r.statusCode ?? 0) >= 400) {
          final e = data['error'];
          errors.add('$name: ${(e is Map ? e['message']?.toString() : null) ?? 'HTTP ${r.statusCode}'}');
          continue;
        }
        final choices = data['choices'];
        final message = choices is List && choices.isNotEmpty ? (choices.first as Map)['message'] : null;
        final text = message is Map ? message['content']?.toString() : null;
        if (text != null && text.trim().isNotEmpty) return text.trim();
        errors.add('$name: пустой ответ');
      } on DioException catch (e) {
        errors.add('$name: ${e.message}');
      }
    }
    return null;
  }

  /// 14.10: для чата советника хватает любого ключа — Gemini, Groq или OpenRouter.
  Future<bool> hasChatKey() async {
    if (await key() != null) return true;
    final keys = await fallbackKeys();
    return keys.groq != null || keys.openRouter != null;
  }

  /// 14.10, «Настройка ИИ»: текущие ключи трёх поставщиков (null — нет). gemini — первый рабочий ключ списка.
  Future<({String? gemini, String? groq, String? openRouter})> allKeys() async {
    // 2026-10-26: «Настройку ИИ» открывают и владелец с администратором, которых нет в списке ИИ, — им ключи видны всегда.
    if (!AiAccess.canManage(api.session)) await requireAccess();
    final g = await _loadKey();
    await _loadFallbackKeys();
    return (gemini: g, groq: _groq, openRouter: _openRouter);
  }

  /// 2026-10-27: весь список ключей Gemini (основной первым) для экрана «Ключи Gemini». Право — как у [allKeys]. [refresh] —
  /// перечитать из облака и телефона, не ждать 10 минут.
  Future<List<GeminiKeyEntry>> geminiEntries({bool refresh = false}) async {
    if (!AiAccess.canManage(api.session)) await requireAccess();
    if (refresh) {
      _cachedAt = DateTime(2000);
      _noKeyUntil = DateTime(2000);
    }
    await _loadList();
    return List.of(_list);
  }

  /// Состояние ключа для экрана: рабочий / исчерпан до … / недействителен / выключен / не проверен.
  (GeminiKeyState, DateTime?) geminiStateOf(GeminiKeyEntry e) => GeminiKeyPool.stateOf(e, retired: _isBad(e.key));

  /// «Рабочих ключей: N из M».
  (int, int) geminiCounts(List<GeminiKeyEntry> list) => GeminiKeyPool.counts(list, retired: _isBad);

  /// Отправка секретов в облако (личные настройки NurCRM: касса и программа владельца). Отдельным методом — для тестов на фейках.
  /// Касса обязательна (ошибка — исключение), программы владельца у пользователя может не быть.
  @visibleForTesting
  Future<void> pushSecrets(Map<String, Object?> secrets) async {
    await api.patch('api/users/app-settings/nurmarket-kassa/', body: {'secrets': secrets});
    try {
      await api.patch('api/users/app-settings/nurmarket-owner/', body: {'secrets': secrets});
    } on ApiException {
      // программы владельца у пользователя может не быть — ключи уже на кассе и на телефоне
    }
  }

  /// Сохранить ключи: на телефоне и в личных настройках NurCRM (secrets — как SettingsCloudSync кассы), чтобы работали
  /// и на кассе, и в программе владельца. null — не менять, пустая строка — убрать ключ.
  /// 2026-10-27: gemini — это ОСНОВНОЙ ключ (первый в списке); остальные ключи списка не трогаются. Возвращает true, если
  /// облако приняло ключи; false — на телефоне сохранено и работает, а в облако не ушло (раньше здесь падало исключение уже
  /// ПОСЛЕ записи на телефон, а старый ключ из облака через 10 минут возвращался и перекрывал замену).
  Future<bool> saveAllKeys({String? gemini, String? groq, String? openRouter}) async {
    List<GeminiKeyEntry>? list;
    if (gemini != null) {
      await _loadList();
      final k = GeminiKeys.clean(gemini);
      final rest = _list.skip(1).toList();
      list = k.isEmpty ? rest : [GeminiKeyEntry(label: _list.isEmpty ? '' : _list.first.label, key: k), ...rest];
    }
    return _store(gemini: list, groq: groq, openRouter: openRouter);
  }

  /// 2026-10-27: сохранить весь список ключей Gemini (порядок, метки, «включён»). Пустые и повторы отбрасываются, не больше 10.
  /// Основной ключ уходит как раньше (TelegramAiKey), остальные — TelegramAiKeysExtra. true — облако приняло.
  Future<bool> saveGeminiKeys(List<GeminiKeyEntry> entries) async {
    await _loadList(); // чтобы знать, какие ключи заменены (их нельзя отдать обратно из облака)
    return _store(gemini: entries);
  }

  Future<bool> _store({List<GeminiKeyEntry>? gemini, String? groq, String? openRouter, bool toCloud = true}) async {
    Future<void> local(String name, String? v) async {
      if (v == null) return;
      try {
        if (v.trim().isEmpty) {
          await _storage.delete(key: name);
        } else {
          await _storage.write(key: name, value: v.trim());
        }
      } catch (_) {
        // хранилище телефона недоступно — работает до перезапуска (как saveKey)
      }
    }

    final secrets = <String, Object?>{};
    if (gemini != null) {
      final clean = GeminiKeys.normalize(gemini);
      final (main, extra) = GeminiKeys.encode(clean);
      // Всё, что было в списке или в облаке, а теперь нет, — заменено: старый ключ не вернётся из облака (см. _loadList).
      final keep = {for (final e in clean) e.key};
      final known = <String>{for (final e in [..._list, ..._cloudList]) e.key};
      final localMain = GeminiKeys.clean(await _read(_keyName));
      if (localMain.isNotEmpty) known.add(localMain);
      final shared = await _read(_sharedKeyName);
      if (shared != null) known.add(GeminiKeys.clean(shared.substring(shared.lastIndexOf('\n') + 1)));
      await _retire(known.where((k) => k.isNotEmpty && !keep.contains(k)));
      for (final e in clean) {
        if (_isBad(e.key) || !_list.any((x) => x.key == e.key)) {
          await _unmarkBad(e.key); // ключ вставили заново — он снова в работе
          GeminiKeyPool.clear(e.key);
        }
      }
      await local(_keyName, main ?? '');
      await local(_extraName, extra ?? '');
      _list = clean;
      secrets['TelegramAiKey'] = main;
      secrets['TelegramAiKeysExtra'] = extra;
    }
    await local('ai.groq', groq);
    await local('ai.openrouter', openRouter);
    _cachedAt = DateTime.now();
    _noKeyUntil = DateTime(2000);
    if (groq != null) {
      _groq = groq.trim().isEmpty ? null : groq.trim();
      secrets['GroqApiKey'] = _groq;
    }
    if (openRouter != null) {
      _openRouter = openRouter.trim().isEmpty ? null : openRouter.trim();
      secrets['OpenRouterApiKey'] = _openRouter;
    }
    if (secrets.isEmpty || !toCloud) return true;
    try {
      await pushSecrets(secrets);
      return true;
    } catch (_) {
      return false;
    }
  }

  /// Лёгкая проверка ключа Gemini: GET списка моделей (не тратит лимит генерации). Обновляет состояние ключа: рабочий снимает
  /// отметки «исчерпан» и «недействителен». error — текст для показа (сам ключ из него убран).
  Future<({GeminiKeyState state, DateTime? until, String? error})> checkGeminiKey(String key) async {
    final k = GeminiKeys.clean(key);
    String hide(String m) => k.isEmpty ? m : m.replaceAll(k, '***${GeminiKeys.tail(k)}');
    try {
      final r = await _http.get<dynamic>(
        'https://generativelanguage.googleapis.com/v1beta/models',
        queryParameters: {'pageSize': 1},
        options: Options(headers: {'x-goog-api-key': k}, validateStatus: (_) => true, sendTimeout: const Duration(seconds: 15), receiveTimeout: const Duration(seconds: 15)),
      );
      final status = r.statusCode ?? 0;
      if (status < 400) {
        GeminiKeyPool.clear(k);
        GeminiKeyPool.reportSuccess(k);
        await _unmarkBad(k);
        return (state: GeminiKeyState.working, until: null, error: null);
      }
      final body = r.data is Map || r.data is List ? jsonEncode(r.data) : '${r.data}';
      final e = r.data is Map ? (r.data as Map)['error'] : null;
      final message = hide((e is Map ? e['message']?.toString() : null) ?? 'HTTP $status');
      if (GeminiKeyPool.reportFailure(k, '*', status, body)) {
        final st = GeminiKeyPool.stateOf(GeminiKeyEntry(key: k));
        return (state: st.$1, until: st.$2, error: st.$1 == GeminiKeyState.invalid ? message : null);
      }
      return (state: GeminiKeyState.unchecked, until: null, error: message);
    } on DioException catch (e) {
      return (state: GeminiKeyState.unchecked, until: null, error: e.message ?? 'нет связи');
    } catch (_) {
      return (state: GeminiKeyState.unchecked, until: null, error: 'нет связи');
    }
  }

  /// Проверка ключа; null — работает, иначе текст ошибки. Gemini — лёгкий запрос списка моделей, остальные — короткий чат.
  Future<String?> testKey(String provider, String k) async {
    k = GeminiKeys.clean(k);
    try {
      if (provider == 'gemini') {
        final r = await checkGeminiKey(k);
        if (r.state == GeminiKeyState.working) return null;
        if (r.state == GeminiKeyState.exhausted) return 'исчерпан лимит запросов Google${r.until == null ? '' : ' до ${hm(r.until!)}'}';
        return r.error ?? 'ключ не подходит';
      }
      final (url, model) = provider == 'groq'
          ? ('https://api.groq.com/openai/v1/chat/completions', 'openai/gpt-oss-120b')
          : ('https://openrouter.ai/api/v1/chat/completions', 'openrouter/free');
      final r = await _http.post<dynamic>(
        url,
        data: {
          'model': model,
          'messages': [
            {'role': 'user', 'content': 'Ответь одним словом: ок'},
          ],
          'max_tokens': 20,
        },
        options: Options(headers: {'Authorization': 'Bearer $k'}, validateStatus: (_) => true),
      );
      if ((r.statusCode ?? 0) < 400) return null;
      final e = r.data is Map ? (r.data as Map)['error'] : null;
      return (e is Map ? e['message']?.toString() : null) ?? 'HTTP ${r.statusCode}';
    } on DioException catch (e) {
      return e.message ?? 'нет связи';
    }
  }

  /// Часы:минуты для «исчерпан до …».
  static String hm(DateTime t) => '${t.hour.toString().padLeft(2, '0')}:${t.minute.toString().padLeft(2, '0')}';

  /// Один ключ (диалог умной камеры «вставьте ключ»). Пустая строка — ключ не подошёл. Вставленный вручную ключ ставится
  /// ПЕРВЫМ и перекрывает прежний, в том числе облачный (раньше старый облачный ключ возвращался через 10 минут).
  Future<void> saveKey(String value) async {
    // 2026-10-22 (аудит С-2): saveKey('') зовут, когда ключ не подошёл (умная камера), — запоминаем его как «плохой»,
    // иначе key() тут же снова брал тот же ключ из облака. Вставленный вручную — снимаем отметку.
    final k = GeminiKeys.clean(value);
    if (k.isEmpty) {
      // не подошёл тот ключ, который Google только что отклонил (в списке он уже помечен «недействителен»), иначе — первый рабочий
      // 2026-10-27: только временная пометка на 30 минут (как у ротации ключей), а не «навсегда»: один отказ Google раньше выключал
      // общий облачный ключ на этом телефоне даже после перезапуска. Ключ не стирается.
      final rejected = [for (final e in _list) if (GeminiKeyPool.isInvalid(e.key)) e.key];
      final cur = rejected.isNotEmpty ? rejected : [?_firstUsable()];
      for (final x in cur) {
        GeminiKeyPool.markInvalid(x);
      }
      _noKeyUntil = DateTime(2000);
      return;
    }
    await _loadList();
    final rest = _list.skip(1).where((e) => e.key != k).toList();
    await _store(gemini: [GeminiKeyEntry(label: _list.isEmpty ? '' : _list.first.label, key: k), ...rest], toCloud: false);
  }

  /// mode: sale — что держит покупатель (обычно 1–3 товара); shelf — полка; invoice — накладная; labels — этикетки.
  /// 14.10, владелец: «при скане умной камерой для корзины сразу находит товар точно». Второй шаг после recognize:
  /// кадр + эталонные снимки товаров (3 снимка «справа, слева, сверху» с телефона или фото из NurCRM) — ИИ называет
  /// номера эталонов, которые есть на кадре, и сколько штук. Возвращает (номер эталона, штук).
  Future<List<(int, int)>> identify(Uint8List shot, List<(String name, List<Uint8List> pngs)> refs) async {
    final k = await key();
    if (k == null || refs.isEmpty) return const [];
    shot = await shrinkShot(shot); // 2026-10-30 (оптимизация, п. 5): ≤ 1280 px; 2026-12-05: тяжёлый кадр пересжимается, один раз на снимок
    final parts = <Map<String, dynamic>>[
      {
        'text':
            'Первое фото — товар(ы) на кассе. Дальше — эталонные снимки товаров магазина с номерами. Найди на первом фото товары, '
            'которые ТОЧНО совпадают с эталоном (упаковка, цвет, надписи, объём). Ответь ТОЛЬКО JSON-массивом [{"n": номер эталона, '
            '"count": сколько штук на первом фото}]. Нет точного совпадения — пустой массив [].',
      },
      {
        'inline_data': {'mime_type': 'image/jpeg', 'data': base64Encode(shot)},
      },
    ];
    for (var i = 0; i < refs.length; i++) {
      parts.add({'text': 'Эталон ${i + 1}: ${refs[i].$1}'});
      for (final img in refs[i].$2) {
        // 2026-10-22: эталоны теперь JPEG (снимок камеры), старые — PNG
        parts.add({
          'inline_data': {'mime_type': imageMime(img), 'data': base64Encode(img)},
        });
      }
    }
    try {
      final text = await _visionAsk(
        k,
        (thinking) => {
          'contents': [
            {'role': 'user', 'parts': parts},
          ],
          'generationConfig': {'temperature': 0.0, 'responseMimeType': 'application/json', 'maxOutputTokens': 512, 'thinkingConfig': ?thinking},
        },
        total: const Duration(seconds: 10),
      );
      var t = text.trim();
      final a = t.indexOf('['), b = t.lastIndexOf(']');
      if (a >= 0 && b > a) t = t.substring(a, b + 1);
      final out = <(int, int)>[];
      for (final e in jsonDecode(t) as List) {
        if (e is! Map) continue;
        final n = e['n'] is num ? (e['n'] as num).toInt() : int.tryParse('${e['n']}');
        final c = e['count'] is num ? (e['count'] as num).toInt() : int.tryParse('${e['count']}') ?? 1;
        if (n != null && n >= 1 && n <= refs.length) out.add((n - 1, c.clamp(1, 999)));
      }
      return out;
    } catch (_) {
      return const [];
    }
  }

  /// JPEG или PNG — по первым байтам.
  static String imageMime(Uint8List b) => b.length > 2 && b[0] == 0xFF && b[1] == 0xD8 ? 'image/jpeg' : 'image/png';

  /// 2026-10-27 (дополнительные ключи): ключ для запроса к [model] — «первый рабочий» из списка (включённый, не заменённый, не
  /// «недействителен», не «исчерпан» для этой модели). [k] — ключ, с которым пришёл вызывающий; если его нет в списке (подставлен
  /// снаружи, например в тестах), ротации нет и используется он. null — свободных ключей для модели нет.
  /// 2026-10-27: [skip] — пары «ключ\nмодель», которым Google ответил отказом без явной причины (403): в этом вопросе их не повторяем.
  String? _keyFor(String model, String k, {Set<String> skip = const {}}) {
    final list = _list;
    if (list.isEmpty || !list.any((e) => e.key == k)) return skip.contains('$k\n$model') ? null : k;
    return GeminiKeyPool.pick(model, list, retired: (key) => _isBad(key) || skip.contains('$key\n$model'));
  }

  /// Ответ Google с ошибкой: лимит (429/RESOURCE_EXHAUSTED/quota) — ключ «исчерпан до …» (минутный — retryDelay или 60 с, суточный —
  /// до 00:00 тихоокеанского времени); «API key not valid», 401, 403 — «недействителен» (снова пробуется через 30 минут).
  /// true — ключ помечен и есть другой: тот же запрос стоит повторить с ним (только чтение/генерация, побочных действий нет).
  bool _rotate(String used, String model, String k, int status, Object? data) {
    final body = data is Map || data is List ? jsonEncode(data) : '$data';
    if (!GeminiKeyPool.reportFailure(used, model, status, body)) return false;
    final next = _keyFor(model, k);
    return next != null && next != used;
  }

  /// Текст, когда для модели не осталось ключей: «исчерпан лимит у всех ключей (N), следующая попытка после HH:mm».
  String _noKeyText(String model) {
    final on = _list.where((e) => e.enabled).length;
    final next = GeminiKeyPool.nextFree(_list, model);
    final when = next == null ? '' : ', следующая попытка после ${hm(next)}';
    return on > 1 ? 'исчерпан бесплатный лимит у всех ключей Gemini ($on)$when' : 'исчерпан бесплатный лимит запросов Google$when';
  }

  /// 2026-10-27: ключи есть, но для модели свободных нет — лимит исчерпан или Google отклонил ключ (повтор через 30 минут).
  /// Записывает причину в [fail] (только если [first]: до этого ничего не случилось) и возвращает текст.
  String _noFreeKey(String model, _ChatFail fail, bool first) {
    DateTime? rejected;
    for (final e in _list.where((e) => e.enabled && !_isBad(e.key))) {
      final u = GeminiKeyPool.invalidUntil(e.key);
      if (u != null && (rejected == null || u.isBefore(rejected))) rejected = u;
    }
    final free = _list.any((e) => e.enabled && !_isBad(e.key) && !GeminiKeyPool.isInvalid(e.key));
    if (rejected != null && !free) {
      if (first) {
        fail.issue = VisionIssue.keyRejected;
        fail.until = rejected;
      }
      return 'Google отклонил ключ, повтор после ${hm(rejected)}';
    }
    if (first) {
      fail.issue = VisionIssue.quota;
      fail.until = GeminiKeyPool.nextFree(_list, model);
    }
    return _noKeyText(model);
  }

  /// 2026-10-27: ключи в списке есть, но все временно отклонены Google (30 минут) — ошибка «Google отклонил ключ, повтор после HH:mm»
  /// с кнопкой «Настройка ИИ»; ключей нет совсем — прежнее «Добавьте ключ ИИ…». Зовёт экран Советника, когда [hasChatKey] = false.
  VisionException noKeyFailure({bool note = true}) {
    DateTime? until;
    for (final e in _list.where((e) => e.enabled && !_isBad(e.key))) {
      final u = GeminiKeyPool.invalidUntil(e.key);
      if (u != null && (until == null || u.isBefore(until))) until = u;
    }
    if (until == null) return const VisionException('no key', noKey: true);
    final fail = _ChatFail()
      ..issue = VisionIssue.keyRejected
      ..until = until
      ..code = 'ключ';
    final e = VisionException('Google отклонил ключ, повтор после ${hm(until)}', issue: VisionIssue.keyRejected, until: until);
    if (note) _noteChatError(fail, e);
    return e;
  }

  /// Последняя ошибка чата Советника в этом запуске (для экрана «Ключи Gemini»; после перезапуска читается из журнала).
  static AiChatError? lastChatError;

  /// 2026-10-27: следующий вопрос чата короткий и без сводки магазина — первой модели даём меньше времени (12 с вместо 25).
  /// Флагом, а не параметром: у [chat] есть подменяющие её фейки в тестах. Сбрасывается самим [chat].
  bool fastChat = false;

  /// 2026-11-26 (жалоба «ИИ тормозит»): если задан — чат Советника просит у Gemini потоковый ответ (streamGenerateContent, SSE) и
  /// отдаёт набранный текст по мере прихода: первые слова видны через 1–1,5 с, а не после полного ответа (таблица — 6–10 с).
  /// Флагом по той же причине, что [fastChat]; сбрасывается самим [chat].
  void Function(String partial)? onChatPartial;

  /// 2026-11-27 (доступы советника ко всем разделам): инструменты чтения и навигации для следующего вопроса чата (function calling).
  /// С инструментами ответ приходит целиком (без потока) — их ставят, только когда вопрос про разделы и данные. Флагом, как [fastChat];
  /// сбрасывается самим [chat].
  ChatToolkit? chatToolkit;

  /// 2026-10-27: модель, ответившая на последний вопрос чата (для журнала замеров ai_perf).
  static String? lastChatModel;

  void _noteChatError(_ChatFail fail, VisionException e) {
    final n = AiChatError(
      at: GeminiKeyPool.clock(),
      code: '${fail.code ?? (e.issue == VisionIssue.timeout ? 'таймаут' : '—')}',
      model: fail.model ?? '',
      keyTail: fail.keyTail ?? '',
      text: (fail.detail ?? e.message).replaceAll(RegExp(r'\s+'), ' ').trim(),
    );
    lastChatError = n;
    unawaited(AiJournal.recordChatError(n));
  }

  /// 2026-10-27: звонок (Live) — ключ отказал ДО начала сеанса (лимит или «API key not valid»): помечаем его и отдаём следующий.
  /// null — других ключей нет (или причина не про ключ). Вызывается из LiveCall синхронно.
  String? rotateLiveKey(String failedKey, String reason) {
    if (_list.isEmpty || !_list.any((e) => e.key == failedKey)) return null;
    final r = reason.toLowerCase();
    // 2026-10-27: «недействителен» — только при явной причине от Google (как для обычных запросов), иначе звонок не выключает ключ
    if (GeminiKeyPool.isInvalidKeyText(reason)) {
      GeminiKeyPool.markInvalid(failedKey);
    } else if (['resource_exhausted', 'quota', 'exhausted', 'rate limit', 'rate_limit'].any(r.contains)) {
      GeminiKeyPool.markQuota(failedKey, _liveModel, reason);
    } else {
      return null;
    }
    final next = GeminiKeyPool.pick(_liveModel, _list, retired: _isBad);
    return next != null && next != failedKey ? next : null;
  }

  /// 2026-10-22 (умная камера, аудит У-14/У-15): один запрос умной камеры или весов к Gemini — как у советника: настройка
  /// «размышлений» по модели (без неё Gemini 3 тратил лимит ответа на размышления и отвечал пусто — это был переход к
  /// следующей модели, ещё одно ожидание), общий срок [total] на все модели (раньше: до 60 с на каждую из 5 моделей),
  /// понятные ошибки. Нет ответа — VisionException.
  /// 2026-11-20 (накладная 62 с): сроки Dio (connect/send/receive) считаются по фазам, а не на весь запрос, поэтому «25 с» не были
  /// пределом; теперь каждая попытка ограничена `.timeout` на всё сразу. [firstCap] — потолок первой попытки: зависшая модель не съедает
  /// весь срок, остаётся время на запасную. [cancelToken] — «Отмена» в окне ожидания обрывает запрос (раньше он дожидался ответа и
  /// тратил лимит Google).
  Future<String> _visionAsk(
    String k,
    Map<String, dynamic> Function(Map<String, dynamic>? thinking) body, {
    Duration total = const Duration(seconds: 12),
    Duration? firstCap,
    CancelToken? cancel,
  }) async {
    final models = [?_workingModel, ..._models.where((m) => m != _workingModel)];
    final started = Stopwatch()..start();
    String? lastError;
    for (var mi = 0; mi < models.length; mi++) {
      final model = models[mi];
      final left = total - started.elapsed;
      if (left < const Duration(seconds: 2)) {
        lastError ??= 'Google не ответил вовремя';
        break;
      }
      final step = _thinkStep[model] ?? (model.startsWith('gemini-3') ? 1 : 0);
      final used = _keyFor(model, k);
      if (used == null) {
        lastError ??= _noKeyText(model); // 2026-10-27: все ключи исчерпаны для этой модели — следующая модель
        continue;
      }
      final cap = mi == 0 && firstCap != null && firstCap < left ? firstCap : left;
      try {
        final r = await _http
            .post<dynamic>(
              'https://generativelanguage.googleapis.com/v1beta/models/$model:generateContent',
              data: body(switch (step) {
                0 => {'thinkingBudget': 0},
                1 => {'thinkingLevel': 'low'},
                _ => null,
              }),
              options: Options(headers: {'x-goog-api-key': used}, validateStatus: (_) => true, sendTimeout: cap, receiveTimeout: cap),
              cancelToken: cancel,
            )
            .timeout(cap + const Duration(seconds: 1));
        final status = r.statusCode ?? 0;
        final data = r.data is Map ? (r.data as Map).cast<String, dynamic>() : const <String, dynamic>{};
        if (status >= 400) {
          final message = (data['error'] is Map ? (data['error'] as Map)['message']?.toString() : null) ?? 'HTTP $status';
          if (_rotate(used, model, k, status, r.data)) {
            mi--; // 2026-10-27: ключ исчерпан или недействителен — тот же запрос со следующим ключом
            continue;
          }
          // 2026-10-27: «ключ не подошёл» — только при явной причине от Google (раньше любой 403 без слова model)
          if (GeminiKeyPool.isInvalidKey(status, r.data is Map || r.data is List ? jsonEncode(r.data) : '${r.data}')) {
            throw VisionException(message, noKey: true);
          }
          if (status == 400 && step < 2) {
            _thinkStep[model] = step + 1;
            mi--;
            continue;
          }
          if (_workingModel == model) _workingModel = null;
          lastError = switch (status) {
            404 => 'модель $model недоступна',
            429 => _noKeyText(model), // 2026-10-27: и при одном ключе — «следующая попытка после HH:mm», а не «через минуту»
            >= 500 => 'нейросеть Google сейчас перегружена — попробуйте через минуту',
            _ => 'ошибка Google $status: $message',
          };
          continue;
        }
        final text = _text(data);
        if (text != null) {
          _workingModel = model;
          GeminiKeyPool.reportSuccess(used);
          return text;
        }
        lastError = 'нейросеть вернула пустой ответ';
      } on TimeoutException {
        if (_workingModel == model) _workingModel = null;
        lastError = 'Google не ответил вовремя';
      } on DioException catch (e) {
        if (CancelToken.isCancel(e)) throw const VisionException('отменено'); // 2026-11-20: «Отмена» в окне ожидания
        if (_workingModel == model) _workingModel = null;
        lastError = switch (e.type) {
          DioExceptionType.connectionTimeout || DioExceptionType.sendTimeout || DioExceptionType.receiveTimeout => 'Google не ответил вовремя',
          DioExceptionType.connectionError => 'нет связи с интернетом',
          _ => e.message ?? 'нет связи с Google',
        };
        if (e.type == DioExceptionType.connectionError) break; // нет интернета — другие модели не помогут
      }
    }
    throw VisionException(lastError ?? 'ИИ недоступен');
  }

  /// 2026-10-20, владелец: «умной камерой сканирует вместе с показаниями весов». Один кадр: товар на весах и вес
  /// с табло (тем же ключом Gemini). [withProduct] = false — только вес (повторные кадры, пока вес устанавливается).
  /// [names] — весовые товары каталога: ИИ называет товар так же, как в магазине, и совпадение находится точнее.
  /// 2026-10-22 (аудит У-2): ИИ переписывает табло как есть (display) и единицу — вес считает телефон
  /// (раньше «15 g» без перевода превращались в 15 кг).
  Future<ScaleReading> readScale(Uint8List jpeg, {bool withProduct = true, List<String> names = const []}) async {
    final k = await key();
    if (k == null) throw const VisionException('no key', noKey: true);
    jpeg = await shrinkForAi(jpeg); // 2026-10-30 (оптимизация, п. 5)
    final task = StringBuffer()
      ..write('На фото — торговые весы магазина и товар на них. ')
      ..write(withProduct ? '1) Какой товар лежит на весах (как называют в магазине: «Картофель», «Лук репчатый», «Яблоки»). ' : '')
      ..write('${withProduct ? '2' : '1'}) Перепиши в display ТОЧНО то, что видно в окне ВЕСА (окно «МАССА»/«ВЕС»/«WEIGHT»), с точкой или запятой, ')
      ..write('и единицу этого окна в unit ("kg" или "g"). Не путай с окнами «ЦЕНА» и «СТОИМОСТЬ». На табло 0 или прочерки — display "0". ')
      ..write('Табло не видно или не читается — display null. Если видно окно СТОИМОСТЬ — перепиши его в total.');
    if (withProduct && names.isNotEmpty) task.write(' Если товар есть в этом списке — назови его точно так: ${names.take(60).join('; ')}.');
    final text = await _visionAsk(
      k,
      (thinking) => {
        'systemInstruction': {
          'parts': [
            {
              'text':
                  'Ты читаешь табло весов и узнаёшь товар по фото. Отвечай ТОЛЬКО JSON-объектом {"product": строка, "display": строка или null, "unit": "kg" или "g", "total": строка или null, "confidence": число 0..1}. Не выдумывай: не уверен — снижай confidence.',
            },
          ],
        },
        'contents': [
          {
            'role': 'user',
            'parts': [
              {'text': task.toString()},
              {
                'inline_data': {'mime_type': 'image/jpeg', 'data': base64Encode(jpeg)},
              },
            ],
          },
        ],
        'generationConfig': {'temperature': 0.0, 'responseMimeType': 'application/json', 'maxOutputTokens': 1024, 'thinkingConfig': ?thinking},
      },
    );
    return parseScaleJson(text);
  }

  Future<List<SeenItem>> recognize(Uint8List jpeg, {String mode = 'sale', String mime = 'image/jpeg'}) async {
    // 2026-11-20: поля читаем сразу, до первого await — повтор в окне ожидания ставит новые, а этот запрос должен отменяться своим
    final token = cancelToken;
    final stageCb = onStage;
    final group = invoiceGroup;
    final command = aiCommand;
    final k = await key();
    if (k == null) throw const VisionException('no key', noKey: true);
    final invoice = mode == 'invoice';
    // 2026-10-30 (оптимизация, п. 5): снимок для ИИ ≤ 1280 px (накладная — мелкий текст); PDF и чужой тип не трогаем
    // 2026-11-20 (накладная 62 с): накладная — 1600 px, качество 75, тяжёлый снимок пересжимается (было 2048 px без пересжатия)
    stageCb?.call(RecognizeStage.compress);
    if (mime == 'image/jpeg') {
      jpeg = invoice
          ? await shrinkForAi(jpeg, maxSide: invoiceMaxSide, quality: invoiceQuality, recompressAbove: invoiceRecompressAbove)
          : (mode == 'sale' ? await shrinkShot(jpeg) : await shrinkForAi(jpeg, maxSide: 1280));
    }
    stageCb?.call(RecognizeStage.read);
    if (token?.isCancelled ?? false) throw const VisionException('отменено');
    final task = switch (mode) {
      'invoice' =>
        'На фото (или в файле) — накладная поставщика. Перечисли строки товаров по порядку: название как в накладной, количество (q; может быть дробным — 2.5 кг, 10 л, пиши как в накладной), единица измерения (u: шт, кг, л, м… как в накладной, если указана), цена за единицу (p), штрихкод или артикул — если для него есть колонка (b).',
      'labels' => 'На фото — этикетки или ценники. Перечисли товары: название, штрихкод с этикетки, если читается, цена (label_price).',
      'shelf' =>
        'На фото — полка магазина. Перечисли все разные товары: бренд, название, объём/вес, сколько штук видно (count), штрихкод — только если он читается.',
      _ => 'На фото — товар(ы), которые покупатель кладёт на кассу. Перечисли каждый товар: бренд, название, объём/вес, сколько штук (count), штрихкод — только если он читается.',
    };
    final text = await _visionAsk(
      k,
      (thinking) => {
        'systemInstruction': {
          'parts': [
            {
              // 2026-11-20: накладная — короткие ключи и только нужные поля (n, q, u, p, b): ответ ~вдвое короче по токенам, а время ответа
              // ИИ почти целиком зависит от длины ответа (30 строк со всеми полями — 2–3 тыс. токенов)
              'text': invoice
                  ? invoiceSystemText(group: group, command: command)
                  : photoSystemText(mode),
            },
          ],
        },
        'contents': [
          {
            'role': 'user',
            'parts': [
              {'text': task},
              {
                'inline_data': {'mime_type': mime, 'data': base64Encode(jpeg)},
              },
            ],
          },
        ],
        // 2026-10-22: в продаже на снимке 1–3 товара — короткий ответ быстрее; накладная и полка — длиннее
        'generationConfig': {'temperature': 0.1, 'responseMimeType': 'application/json', 'maxOutputTokens': mode == 'sale' ? 1024 : (invoice ? 6144 : 4096), 'thinkingConfig': ?thinking},
      },
      // 2026-11-20: накладная — 30 с на всё, первая попытка не дольше 20 с (остаётся время на запасную модель); раньше 25 с по фазам
      total: mime == 'application/pdf' ? const Duration(seconds: 40) : (mode == 'sale' ? const Duration(seconds: 12) : (invoice ? invoiceTotal : const Duration(seconds: 25))),
      firstCap: invoice && mime != 'application/pdf' ? invoiceFirstTry : null,
      cancel: token,
    );
    return parseSeen(text);
  }

  /// 2026-11-28 (владелец: распознавание номера детали по фото — «оба»): запасной путь после распознавания на телефоне (ML Kit) —
  /// тот же запрос умной камеры к Gemini, но с задачей «найди каталожный / OEM номер детали и марку». Ответ — JSON
  /// {"numbers": [...], "brand", "name"}; номера телефон ещё раз фильтрует (PartOcr.candidates). Ошибки — VisionException, как у [recognize].
  Future<({List<String> numbers, String brand, String name})> readPartNumber(Uint8List jpeg) async {
    final k = await key();
    if (k == null) throw const VisionException('no key', noKey: true);
    jpeg = await shrinkForAi(jpeg, maxSide: 1600);
    final text = await _visionAsk(
      k,
      (thinking) => {
        'systemInstruction': {
          'parts': [
            {
              'text':
                  'Ты читаешь упаковку или саму автозапчасть по фото. Отвечай ТОЛЬКО JSON-объектом {"numbers": [строки], "brand": строка, "name": строка}. numbers — каталожные / OEM / артикульные номера детали ТОЧНО как напечатаны (латиница, цифры, дефисы), самый вероятный первым; не включай штрихкод EAN, даты (MFG, EXP), номер партии и телефон. brand — производитель детали (Bosch, Mann, Toyota…). name — что за деталь по-русски коротко («Фильтр масляный»). Не выдумывай: не видно — пустой список и пустые строки.',
            },
          ],
        },
        'contents': [
          {
            'role': 'user',
            'parts': [
              {'text': 'Найди каталожный / OEM номер детали и марку на этом фото.'},
              {
                'inline_data': {'mime_type': 'image/jpeg', 'data': base64Encode(jpeg)},
              },
            ],
          },
        ],
        'generationConfig': {'temperature': 0.0, 'responseMimeType': 'application/json', 'maxOutputTokens': 1024, 'thinkingConfig': ?thinking},
      },
      total: const Duration(seconds: 20),
    );
    return parsePartJson(text);
  }

  /// Ответ ИИ про номер детали → номера, марка, название. Мусор — пустой результат.
  static ({List<String> numbers, String brand, String name}) parsePartJson(String text) {
    try {
      var t = text.trim();
      final a = t.indexOf('{'), b = t.lastIndexOf('}');
      if (a >= 0 && b > a) t = t.substring(a, b + 1);
      final m = jsonDecode(t);
      if (m is! Map) return (numbers: const <String>[], brand: '', name: '');
      final raw = m['numbers'] ?? m['number'];
      final numbers = <String>[];
      if (raw is List) {
        for (final x in raw) {
          if ('$x'.trim().isNotEmpty) numbers.add('$x'.trim());
        }
      } else if (raw is String && raw.trim().isNotEmpty) {
        numbers.add(raw.trim());
      }
      return (numbers: numbers, brand: '${m['brand'] ?? ''}'.trim(), name: '${m['name'] ?? ''}'.trim());
    } catch (_) {
      return (numbers: const <String>[], brand: '', name: '');
    }
  }

  /// 13.10, владелец: «описание — вручную или из интернета». Короткое описание товара для сайта и бота: Gemini с поиском
  /// Google (как «Написать с Нур Советником» на кассе), по названию, штрихкоду и фото, если есть. Без поиска, если ключ его не умеет.
  Future<String> describe(String name, String barcode, {Uint8List? photo}) async {
    final k = await key();
    if (k == null) throw const VisionException('no key', noKey: true);
    if (photo != null) photo = await shrinkForAi(photo, maxSide: 1024); // 2026-10-30 (оптимизация, п. 5)
    Map<String, dynamic> body(bool search) => {
      'systemInstruction': {
        'parts': [
          {
            'text': 'Пиши описание товара для интернет-магазина в Кыргызстане: по-русски, 2–4 предложения, факты (состав, объём, назначение, хранение), без рекламных восклицаний и без цены. Не выдумывай — чего не знаешь, не пиши. Ответ — только текст описания.',
          },
        ],
      },
      'contents': [
        {
          'role': 'user',
          'parts': [
            {'text': 'Товар: $name${barcode.isEmpty ? '' : ', штрихкод $barcode'}.'},
            if (photo != null)
              {
                'inline_data': {'mime_type': 'image/jpeg', 'data': base64Encode(photo)},
              },
          ],
        },
      ],
      if (search)
        'tools': [
          {'google_search': <String, dynamic>{}},
        ],
      'generationConfig': {'temperature': 0.3, 'maxOutputTokens': 600},
    };
    String? lastError;
    for (final search in [true, false]) {
      final models = [?_workingModel, ..._models.where((m) => m != _workingModel)];
      for (var mi = 0; mi < models.length; mi++) {
        final model = models[mi];
        final used = _keyFor(model, k);
        if (used == null) {
          lastError ??= _noKeyText(model);
          continue;
        }
        try {
          final r = await _http.post<Map<String, dynamic>>(
            'https://generativelanguage.googleapis.com/v1beta/models/$model:generateContent',
            data: body(search),
            options: Options(headers: {'x-goog-api-key': used}, validateStatus: (_) => true),
          );
          final data = r.data ?? const {};
          if ((r.statusCode ?? 0) >= 400) {
            lastError = (data['error'] is Map ? (data['error'] as Map)['message']?.toString() : null) ?? 'HTTP ${r.statusCode}';
            if (_rotate(used, model, k, r.statusCode ?? 0, data)) {
              mi--; // 2026-10-27: следующий ключ списка
              continue;
            }
            if (r.statusCode == 400 && GeminiKeyPool.isInvalidKeyText(lastError)) throw VisionException(lastError, noKey: true);
            continue;
          }
          final text = _text(data);
          if (text != null) {
            GeminiKeyPool.reportSuccess(used);
            return text.trim();
          }
        } on DioException catch (e) {
          lastError = e.message;
        }
      }
    }
    throw VisionException(lastError ?? 'ИИ недоступен');
  }

  /// 13.10, Нур Советник на телефоне: разговор (вопросы и ответы по очереди) со сводкой магазина в системной части.
  /// 2026-10-27: [budget] — общий срок ответа (с ожиданием подключения и запасными ИИ): по его истечении — ошибка «ИИ долго не
  /// отвечает» (VisionIssue.timeout) с кнопкой «Повторить», а не бесконечный индикатор. Последняя ошибка пишется в журнал ИИ.
  Future<String> chat(String system, List<({bool user, String text})> history, {Duration budget = const Duration(seconds: 45)}) async {
    final fail = _ChatFail()
      ..fast = fastChat
      ..onPartial = onChatPartial
      ..toolkit = chatToolkit;
    fastChat = false;
    onChatPartial = null;
    chatToolkit = null;
    try {
      return await _chat(system, history, fail, budget).timeout(
        budget,
        onTimeout: () {
          fail.cancelled = true;
          fail.issue = VisionIssue.timeout;
          throw const VisionException('ИИ долго не отвечает…', issue: VisionIssue.timeout);
        },
      );
    } on VisionException catch (e) {
      if (e is! AiAccessDenied) _noteChatError(fail, e);
      rethrow;
    }
  }

  Future<String> _chat(String system, List<({bool user, String text})> history, _ChatFail fail, Duration budget) async {
    final k = await key();
    final errors = <String>[];
    if (k != null) {
      final text = await _geminiChat(k, system, history, errors, fail, budget);
      if (text != null) return text;
    }
    if (fail.cancelled) throw const VisionException('ИИ долго не отвечает…', issue: VisionIssue.timeout);
    // 2026-11-27: запасные ИИ функции не вызывают — им инструкция без обещания инструментов (иначе «открыла» без открытия)
    final fb = fail.toolkit?.fallbackSystem ?? '';
    final alt = await _fallbackChat(fb.isEmpty ? system : fb, history, errors);
    if (alt != null) return alt;
    if (errors.isEmpty) {
      final e = noKeyFailure(note: false);
      if (e.issue != null) fail.code = 'ключ';
      throw e;
    }
    throw VisionException(errors.join('\n'), issue: fail.issue, until: fail.until);
  }

  /// 2026-10-22 (советник мобилки): шаг «размышлений» по моделям, как ThinkingStep в TelegramAiChat кассы:
  /// 0 — thinkingBudget 0 (Gemini 2.x), 1 — thinkingLevel «low» (Gemini 3), 2 — без настройки.
  static final Map<String, int> _thinkStep = {};

  /// 2026-10-22 (советник мобилки): запрос как у советника на ПК (TelegramAiChat, проверен вживую 21.10). Было: лимит ответа
  /// 1500 токенов без настройки «размышлений» — модель тратила лимит на размышления, ответ обрывался или был пустым; ошибка
  /// модели (404) и пустой ответ не различались; страница ошибки вместо JSON роняла советника (TypeError мимо обработчика);
  /// подряд две реплики одной стороны и тексты ошибок уходили в историю. Теперь: maxOutputTokens 4096 + thinkingConfig,
  /// части «thought» пропускаются, у каждой попытки свой срок (первая 25 с, дальше 15 с, всего 50 с), 404/5xx/пусто —
  /// следующая модель, неподходящий ключ — сразу к запасным ИИ (Groq, OpenRouter). null — Gemini не ответил (причина в [errors]).
  Future<String?> _geminiChat(
    String k,
    String system,
    List<({bool user, String text})> history,
    List<String> errors,
    _ChatFail fail,
    Duration budget,
  ) async {
    final contents = <Map<String, dynamic>>[];
    for (final m in history.length > 30 ? history.sublist(history.length - 30) : history) {
      final role = m.user ? 'user' : 'model';
      if (m.text.trim().isEmpty) continue;
      if (contents.isEmpty && role != 'user') continue; // разговор начинается с вопроса
      if (contents.isNotEmpty && contents.last['role'] == role) {
        ((contents.last['parts'] as List).first as Map)['text'] = '${((contents.last['parts'] as List).first as Map)['text']}\n\n${m.text}';
        continue;
      }
      contents.add({
        'role': role,
        'parts': [
          {'text': m.text},
        ],
      });
    }
    if (contents.isEmpty) {
      errors.add('Gemini: нет вопроса');
      return null;
    }
    final tk = fail.toolkit; // 2026-11-27: инструменты чтения и навигации (function calling); null — обычный чат
    var toolRounds = 0;
    Map<String, dynamic> body(int step) => {
      'systemInstruction': {
        'parts': [
          {'text': system},
        ],
      },
      'contents': contents,
      // 2026-11-27: после лимита вызовов инструменты не объявляются — модель обязана ответить текстом
      if (tk != null && !tk.exhausted && tk.declarations.isNotEmpty) 'tools': [{'functionDeclarations': tk.declarations}],
      'generationConfig': {
        'temperature': 0.5,
        'maxOutputTokens': 4096,
        if (step == 0) 'thinkingConfig': {'thinkingBudget': 0},
        if (step == 1) 'thinkingConfig': {'thinkingLevel': 'low'},
      },
    };
    final models = [?_workingModel, ..._models.where((m) => m != _workingModel)];
    final started = Stopwatch()..start();
    String? lastError;
    final denied = <String>{}; // 2026-10-27: пары «ключ\nмодель» с отказом 403 без явной причины — в этом вопросе не повторяем
    for (var mi = 0; mi < models.length; mi++) {
      final model = models[mi];
      if (fail.cancelled) break;
      final left = budget - started.elapsed; // 2026-10-27: было 50 с на Gemini; теперь общий бюджет чата (45 с)
      if (left < const Duration(seconds: 5)) {
        lastError ??= 'Google не ответил вовремя';
        fail.issue ??= VisionIssue.timeout;
        break;
      }
      // 2026-10-27 (расследование «ИИ долго думает»): короткий вопрос без сводки (fast) — первая модель не дольше 12 с, потом запасная
      final limit = mi == 0 ? (fail.fast ? const Duration(seconds: 12) : const Duration(seconds: 25)) : const Duration(seconds: 15);
      final step = _thinkStep[model] ?? (model.startsWith('gemini-3') ? 1 : 0);
      final used = _keyFor(model, k, skip: denied);
      if (used == null) {
        lastError ??= _noFreeKey(model, fail, lastError == null); // 2026-10-27: свободных ключей для модели нет — следующая модель
        continue;
      }
      fail
        ..issue = null
        ..until = null
        ..model = model
        ..code = null
        ..keyTail = GeminiKeys.tail(used)
        ..detail = null;
      final cap = limit < left ? limit : left;
      try {
        // 2026-11-26: с onPartial — потоковый запрос (текст виден по мере прихода); ошибки до первого куска разбираются ниже так же
        // 2026-11-27: с инструментами ответ целиком (в потоке куски functionCall не собираются)
        final onPartial = tk != null ? null : fail.onPartial;
        final r = onPartial != null
            ? await _streamPost('https://generativelanguage.googleapis.com/v1beta/models/$model:streamGenerateContent', body(step), used, cap, onPartial)
            : await _http
                  .post<dynamic>(
                    'https://generativelanguage.googleapis.com/v1beta/models/$model:generateContent',
                    data: body(step),
                    options: Options(headers: {'x-goog-api-key': used}, validateStatus: (_) => true, sendTimeout: cap, receiveTimeout: cap),
                  )
                  // connectTimeout Dio (15 с) считается сверху — общий срок попытки держим сами
                  .timeout(cap + const Duration(seconds: 1));
        final status = r.statusCode ?? 0;
        final data = r.data is Map ? (r.data as Map).cast<String, dynamic>() : const <String, dynamic>{};
        if (status >= 400) {
          final message = (data['error'] is Map ? (data['error'] as Map)['message']?.toString() : null) ?? 'HTTP $status';
          fail
            ..code = status
            ..detail = message;
          if (_rotate(used, model, k, status, r.data)) {
            mi--; // 2026-10-27: ключ исчерпан или недействителен — тот же вопрос со следующим ключом списка
            continue;
          }
          // 2026-10-27: «ключ не подошёл» — только при явной причине от Google (401, API key not valid/expired, leaked, suspended…).
          // Раньше так считался любой 403 без слова model, и после одного отказа чат 30 минут писал «Добавьте ключ ИИ».
          if (GeminiKeyPool.isInvalidKey(status, r.data is Map || r.data is List ? jsonEncode(r.data) : '${r.data}')) {
            // 2026-10-22 (аудит С-2): этот ключ больше не берём, пока его не сменят. 2026-10-27: теперь на 30 минут (GeminiKeyPool),
            // а не навсегда — ротация пробует следующий ключ, а этот снова проверит позже.
            GeminiKeyPool.markInvalid(used);
            fail
              ..issue = VisionIssue.keyRejected
              ..until = GeminiKeyPool.invalidUntil(used);
            errors.add('Gemini: ключ Google не подходит — проверьте его в «Настройка ИИ» ($message)');
            return null;
          }
          // Модель не принимает настройку «размышлений» (400) — тот же запрос со следующим шагом (как на ПК).
          if (status == 400 && step < 2) {
            _thinkStep[model] = step + 1;
            mi--;
            continue;
          }
          if (_workingModel == model) _workingModel = null;
          if (status == 429) {
            fail
              ..issue = VisionIssue.quota
              ..until = GeminiKeyPool.blockedUntil(used, model);
          }
          if (status == 403) {
            // 2026-10-27: отказ без явной причины (не про ключ) — не помечаем ключ; пробуем другой ключ на этой модели, затем другую модель
            denied.add('$used\n$model');
            if (_keyFor(model, k, skip: denied) != null) {
              mi--;
              continue;
            }
          }
          lastError = switch (status) {
            404 => 'модель $model недоступна',
            429 => _noKeyText(model), // 2026-10-27: и при одном ключе — «следующая попытка после HH:mm», а не «через минуту»
            >= 500 => 'нейросеть Google сейчас перегружена — попробуйте через минуту',
            _ => 'ошибка Google $status: $message',
          };
          continue; // следующая модель
        }
        // 2026-11-27 (доступы советника ко всем разделам): модель просит инструменты — исполняем (не больше maxCalls, каждый ≤ 5 с,
        // параллельно) и возвращаем ответы той же модели; её ход уходит обратно как есть (в нём подпись размышлений Gemini 3).
        final asked = tk == null ? const <({String name, Map<String, dynamic> args})>[] : _functionCalls(data);
        if (asked.isNotEmpty) {
          if (toolRounds >= 5) {
            lastError = 'нейросеть не закончила вызовы инструментов';
            fail.detail = lastError;
            break;
          }
          toolRounds++;
          final cand = (data['candidates'] as List).first as Map;
          contents.add({'role': 'model', 'parts': ((cand['content'] as Map)['parts'] as List)});
          final answers = await Future.wait([for (final c in asked) tk!.execute(c.name, c.args)]);
          contents.add({
            'role': 'user',
            'parts': [
              for (var i = 0; i < asked.length; i++)
                {
                  'functionResponse': {'name': asked[i].name, 'response': answers[i]},
                },
            ],
          });
          mi--; // тот же вопрос той же моделью с ответами инструментов
          continue;
        }
        final text = _text(data);
        if (text != null) {
          _workingModel = model;
          lastChatModel = model; // 2026-10-27: для журнала замеров ai_perf (только имя модели, не ключ)
          GeminiKeyPool.reportSuccess(used);
          return text.trim();
        }
        final c = data['candidates'];
        final reason = c is List && c.isNotEmpty && c.first is Map ? (c.first as Map)['finishReason']?.toString() : null;
        final blocked = data['promptFeedback'] is Map ? (data['promptFeedback'] as Map)['blockReason']?.toString() : null;
        lastError = blocked != null || reason == 'SAFETY' || reason == 'PROHIBITED_CONTENT'
            ? 'Google отказался отвечать на этот вопрос (${blocked ?? reason})'
            : 'нейросеть вернула пустой ответ${reason == null ? '' : ' ($reason)'}';
        fail.detail = lastError;
      } on TimeoutException {
        if (_workingModel == model) _workingModel = null;
        lastError = 'Google не ответил вовремя';
        fail
          ..issue = VisionIssue.timeout
          ..detail = lastError;
      } on DioException catch (e) {
        if (_workingModel == model) _workingModel = null;
        lastError = switch (e.type) {
          DioExceptionType.connectionTimeout || DioExceptionType.sendTimeout || DioExceptionType.receiveTimeout => 'Google не ответил вовремя',
          DioExceptionType.connectionError => 'нет связи с Google',
          _ => e.message ?? 'нет связи с Google',
        };
        fail
          ..code = e.type.name
          ..detail = lastError;
        if (e.type == DioExceptionType.connectionTimeout || e.type == DioExceptionType.sendTimeout || e.type == DioExceptionType.receiveTimeout) {
          fail.issue = VisionIssue.timeout;
        }
        if (e.type == DioExceptionType.connectionError) break; // нет интернета — другие модели не помогут
      }
    }
    errors.add('Gemini: ${lastError ?? 'нет ответа'}');
    return null;
  }

  /// 2026-11-26: до первого куска потокового ответа ждём не дольше этого (обычно 1–2,5 с): зависшую модель меняем на следующую,
  /// а не ждём весь срок попытки (25 с).
  static Duration chatFirstChunk = const Duration(seconds: 10);

  /// 2026-11-26 (жалоба «ИИ тормозит»): потоковый запрос чата (Server-Sent Events, `?alt=sse`). Возвращает ответ в той же форме, что
  /// обычный `generateContent` (статус + карта), поэтому разбор ошибок, ротация ключей и смена модели в [_geminiChat] не меняются.
  /// Ошибка Google до первого куска — как раньше (статус 4xx/5xx и тело). Обрыв или срок посреди ответа — берём пришедший текст
  /// (с «…» в конце), а не выбрасываем его и не просим другую модель: человек уже читает.
  Future<Response<dynamic>> _streamPost(String url, Map<String, dynamic> body, String key, Duration cap, void Function(String) onPartial) async {
    final cancel = CancelToken();
    final text = StringBuffer();
    String? finish;
    String? blocked;
    Map<String, dynamic>? streamError;
    var timedOut = false;
    void stop(String why) {
      timedOut = true;
      cancel.cancel(why);
    }

    final firstTimer = Timer(cap < chatFirstChunk ? cap : chatFirstChunk, () => stop('first'));
    final totalTimer = Timer(cap, () => stop('total'));
    Response<dynamic> made(int status, Object? data) => Response<dynamic>(requestOptions: RequestOptions(path: url), statusCode: status, data: data);
    Response<dynamic> assembled() => made(200, {
      'candidates': [
        {
          'content': {
            'parts': text.isEmpty
                ? const <Map<String, dynamic>>[]
                : [
                    {'text': finish == null ? '$text\n\n…' : '$text'},
                  ],
          },
          'finishReason': ?finish,
        },
      ],
      if (blocked != null) 'promptFeedback': {'blockReason': blocked},
    });
    try {
      final r = await _http.post<ResponseBody>(
        '$url?alt=sse',
        data: body,
        cancelToken: cancel,
        options: Options(headers: {'x-goog-api-key': key}, responseType: ResponseType.stream, validateStatus: (_) => true, sendTimeout: cap, receiveTimeout: cap),
      );
      final status = r.statusCode ?? 0;
      final lines = r.data!.stream.cast<List<int>>().transform(utf8.decoder).transform(const LineSplitter());
      if (status >= 400) {
        final raw = await lines.join('\n');
        Object? parsed;
        try {
          parsed = jsonDecode(raw);
        } catch (_) {
          parsed = raw;
        }
        return made(status, parsed);
      }
      await for (final line in lines) {
        if (!line.startsWith('data:')) continue;
        Object? ev;
        try {
          ev = jsonDecode(line.substring(5).trim());
        } catch (_) {
          continue;
        }
        if (ev is! Map) continue;
        if (ev['error'] is Map) {
          streamError = (ev['error'] as Map).cast<String, dynamic>();
          break;
        }
        final pf = ev['promptFeedback'];
        if (pf is Map && pf['blockReason'] != null) blocked = '${pf['blockReason']}';
        final c = ev['candidates'];
        if (c is! List || c.isEmpty || c.first is! Map) continue;
        final cand = c.first as Map;
        if (cand['finishReason'] != null) finish = '${cand['finishReason']}';
        final content = cand['content'];
        final parts = content is Map ? content['parts'] : null;
        if (parts is! List) continue;
        // «размышления» модели (thought: true) не показываем — как в обычном ответе ([_text])
        final piece = parts.whereType<Map>().where((p) => p['thought'] != true).map((p) => p['text']?.toString() ?? '').join();
        if (piece.isEmpty) continue;
        if (text.isEmpty) firstTimer.cancel();
        text.write(piece);
        onPartial(text.toString());
      }
      if (streamError != null && text.isEmpty) {
        final code = streamError['code'];
        return made(code is int && code >= 400 ? code : 500, {'error': streamError});
      }
      return assembled();
    } catch (e) {
      if (text.isNotEmpty) return assembled(); // ответ оборвался, но часть текста уже на экране — оставляем её
      if (timedOut) throw TimeoutException('stream');
      rethrow;
    } finally {
      firstTimer.cancel();
      totalTimer.cancel();
    }
  }

  static String? _text(Map<String, dynamic> data) {
    final c = data['candidates'];
    if (c is! List || c.isEmpty || c.first is! Map) return null;
    final content = (c.first as Map)['content'];
    final parts = content is Map ? content['parts'] : null;
    if (parts is! List) return null;
    // 2026-10-22 (советник мобилки): «размышления» модели (thought: true) не показываем — как ReadText на ПК.
    final t = parts.whereType<Map>().where((p) => p['thought'] != true).map((p) => p['text']?.toString() ?? '').join();
    return t.trim().isEmpty ? null : t;
  }

  /// 2026-11-27: вызовы инструментов в ответе Gemini (parts[].functionCall {name, args}); пусто — обычный текстовый ответ.
  static List<({String name, Map<String, dynamic> args})> _functionCalls(Map<String, dynamic> data) {
    final c = data['candidates'];
    if (c is! List || c.isEmpty || c.first is! Map) return const [];
    final content = (c.first as Map)['content'];
    final parts = content is Map ? content['parts'] : null;
    if (parts is! List) return const [];
    return [
      for (final p in parts.whereType<Map>())
        if (p['functionCall'] is Map && (p['functionCall'] as Map)['name'] is String)
          (
            name: (p['functionCall'] as Map)['name'] as String,
            args: ((p['functionCall'] as Map)['args'] is Map) ? Map<String, dynamic>.from((p['functionCall'] as Map)['args'] as Map) : <String, dynamic>{},
          ),
    ];
  }

  /// 2026-11-27: для тестов — вызовы инструментов из ответа Gemini.
  @visibleForTesting
  static List<({String name, Map<String, dynamic> args})> functionCallsOf(Map<String, dynamic> data) => _functionCalls(data);

  /// 2026-10-22 (советник мобилки): текст ответа Gemini без «размышлений» — для тестов.
  @visibleForTesting
  static String? answerText(Map<String, dynamic> data) => _text(data);

  /// 2026-11-08: дробное количество ответа ИИ (число или строка «2,5»); целое или непонятное — null (тогда берётся целое `count`).
  static double? _fractionalQty(Object? raw) {
    final v = raw is num ? raw.toDouble() : double.tryParse('${raw ?? ''}'.trim().replaceAll(',', '.'));
    if (v == null || !v.isFinite || v <= 0 || v >= 99999 || (v - v.roundToDouble()).abs() < 1e-9) return null;
    return (v * 1000).round() / 1000;
  }

  static List<SeenItem> parseSeen(String text) {
    var t = text.trim();
    final start = t.indexOf('[');
    final end = t.lastIndexOf(']');
    if (start >= 0 && end > start) t = t.substring(start, end + 1);
    dynamic decoded;
    try {
      decoded = jsonDecode(t);
    } on FormatException {
      // 2026-11-20: ответ оборвался на лимите длины (длинная накладная) — берём все целиком пришедшие строки, а не «ошибка разбора»
      decoded = _salvage(t);
    }
    if (decoded is! List) return [];
    // 2026-11-20: накладная отвечает короткими ключами (n, q, u, p, b — см. [recognize]); длинные имена тоже понимаем
    Object? pick(Map e, String long, String short) => e[long] ?? e[short];
    return [
      for (final e in decoded)
        if (e is Map && (pick(e, 'name', 'n')?.toString().trim().isNotEmpty ?? false))
          SeenItem(
            name: pick(e, 'name', 'n').toString().trim(),
            nameRu: e['name_ru']?.toString().trim() ?? '',
            base: pick(e, 'base', 'g')?.toString().trim() ?? '',
            variant: pick(e, 'variant', 'v')?.toString().trim() ?? '',
            brand: pick(e, 'brand', 'm')?.toString().trim() ?? '',
            size: e['size']?.toString().trim() ?? '',
            barcode: (pick(e, 'barcode', 'b')?.toString() ?? '').replaceAll(RegExp(r'\D'), ''),
            count: (pick(e, 'count', 'q') is num ? (pick(e, 'count', 'q') as num).round() : int.tryParse('${pick(e, 'count', 'q')}') ?? 1).clamp(1, 999),
            // 2026-11-08: «2,5» кг / «10,5» л из накладной — дробное количество не округляется до целого (раньше 0,5 л → 1, 2,5 кг → 3)
            qty: _fractionalQty(pick(e, 'count', 'q')),
            unit: pick(e, 'unit', 'u')?.toString().trim() ?? '',
            labelPrice: pick(e, 'label_price', 'p') is num
                ? (pick(e, 'label_price', 'p') as num).toDouble()
                : double.tryParse('${pick(e, 'label_price', 'p')}'.replaceAll(',', '.')) ?? 0,
          ),
    ];
  }

  /// 2026-11-20: оборванный JSON-массив объектов → список из целиком пришедших объектов (обрезаем по последней «}» и закрываем «]»).
  static List<dynamic>? _salvage(String t) {
    final end = t.lastIndexOf('}');
    if (!t.startsWith('[') || end < 0) return null;
    try {
      final v = jsonDecode('${t.substring(0, end + 1)}]');
      return v is List ? v : null;
    } on FormatException {
      return null;
    }
  }

  // 2026-10-22 (умная камера, аудит У-5): «Coca-Cola» на упаковке и «Кока-Кола» в каталоге не имели общих слов, «Кока-Кола 1л»
  // и «Кока-Кола 2л» считались одним товаром (0,67 > 0,5). Теперь слова сравниваются в одной записи (латиница → кириллица,
  // ё → е), по основе (первые 4 буквы), а разный объём или вес — штраф.
  static const _lat = {
    'sh': 'ш', 'ch': 'ч', 'zh': 'ж', 'kh': 'х', 'ts': 'ц', 'ya': 'я', 'yu': 'ю', 'yo': 'е', //
    'a': 'а', 'b': 'б', 'c': 'к', 'd': 'д', 'e': 'е', 'f': 'ф', 'g': 'г', 'h': 'х', 'i': 'и', 'j': 'дж', 'k': 'к', 'l': 'л', 'm': 'м',
    'n': 'н', 'o': 'о', 'p': 'п', 'q': 'к', 'r': 'р', 's': 'с', 't': 'т', 'u': 'у', 'v': 'в', 'w': 'в', 'x': 'кс', 'y': 'й', 'z': 'з',
  };

  /// Одна запись слова: нижний регистр, ё → е, латиница → кириллица (по звучанию, грубо — для сравнения, не для показа).
  static String normWord(String s) {
    var t = s.toLowerCase().replaceAll('ё', 'е');
    if (!RegExp('[a-z]').hasMatch(t)) return t;
    final out = StringBuffer();
    var i = 0;
    while (i < t.length) {
      final two = i + 1 < t.length ? t.substring(i, i + 2) : '';
      if (_lat.containsKey(two) && two.length == 2) {
        out.write(_lat[two]);
        i += 2;
      } else {
        out.write(_lat[t[i]] ?? t[i]);
        i++;
      }
    }
    return out.toString();
  }

  static Set<String> _words(String s) =>
      s.toLowerCase().replaceAll(RegExp(r'[«»"().,/\\\-+]'), ' ').split(RegExp(r'\s+')).where((w) => w.length >= 2).map(normWord).toSet();

  static bool _sameWord(String a, String b) => a == b || (a.length >= 4 && b.length >= 4 && a.substring(0, 4) == b.substring(0, 4));

  static final _volume = RegExp(r'(\d+(?:[.,]\d+)?)\s*(мл|ml|л|l|литр\w*|кг|kg|гр|г|g|gr)(?![a-zа-я])', caseSensitive: false);

  /// Объём или вес из названия: (число в мл или г, «v» — объём / «m» — масса); null — не указан.
  static (double, String)? volumeOf(String s) {
    final m = _volume.firstMatch(s.toLowerCase());
    if (m == null) return null;
    final v = double.tryParse(m.group(1)!.replaceAll(',', '.'));
    if (v == null) return null;
    return switch (m.group(2)!) {
      'мл' || 'ml' => (v, 'v'),
      'кг' || 'kg' => (v * 1000, 'm'),
      'гр' || 'г' || 'g' || 'gr' => (v, 'm'),
      _ => (v * 1000, 'v'),
    };
  }

  /// Похожесть увиденного и названия товара 0..1.
  static double nameScore(String seen, String product) {
    final want = _words(seen), have = _words(product);
    if (want.isEmpty || have.isEmpty) return 0;
    final common = want.where((w) => have.any((h) => _sameWord(w, h))).length;
    var score = common / want.length * 0.6 + common / have.length * 0.4;
    final a = volumeOf(seen), b = volumeOf(product);
    if (a != null && b != null && a.$2 == b.$2 && (a.$1 - b.$1).abs() > a.$1 * 0.03) score = score.clamp(0, 0.4).toDouble();
    return score;
  }

  /// Контрольная цифра EAN-8, UPC-A, EAN-13 (ИИ мог «прочитать» штрихкод с ошибкой или выдумать его).
  static bool validEan(String c) {
    if (!RegExp(r'^(\d{8}|\d{12}|\d{13})$').hasMatch(c)) return false;
    var sum = 0;
    for (var i = 0; i < c.length - 1; i++) {
      final d = c.codeUnitAt(c.length - 2 - i) - 48;
      sum += i.isEven ? d * 3 : d;
    }
    return (10 - sum % 10) % 10 == c.codeUnitAt(c.length - 1) - 48;
  }

  /// Совпадения в каталоге: штрихкод (с верной контрольной цифрой) — 0,97; иначе похожесть названия по ВСЕМУ каталогу телефона.
  /// 2026-10-27 (владелец: «на фото существующий товар не находит»): вместо поиска `LIKE` по первым 5 буквам (40 штук по
  /// алфавиту), «1л» как слова и латиницы без кириллицы — общий матчер [CatalogMatcher]: объём отдельно, одна азбука, веса слов,
  /// алиасы обучения, топ-5. Названия на латинице и по-русски (name_ru) пробуются оба — берётся лучшая оценка товара.
  Future<List<SeenMatch>> match(List<SeenItem> items) async {
    try {
      await CamAliases.ensureLocal(db);
      // общие алиасы компании подтягиваются в фоне — первый кадр не ждёт сервер
      if (api.session != null) CamAliases.ensure(db, api).then((_) {}, onError: (_) {});
    } catch (_) {}
    // 2026-11-20: строки накладной сопоставляются одновременно (было по одной подряд: 30 строк × 2 запроса × запрос к базе); порядок сохранён
    return Future.wait([for (final s in items) _matchOne(s)]);
  }

  Future<SeenMatch> _matchOne(SeenItem s) async {
    final found = <String, (Product, double)>{};
    // 2026-10-22 (аудит У-6): штрихкод от ИИ — подсказка, не «точно»: проверяется цифра, ищется как скан
    if (validEan(s.barcode)) {
      final hit = await db.productByScan(s.barcode);
      if (hit != null) found[hit.product.id] = (hit.product, 0.97);
    }
    for (final q in {s.title, s.titleRu}) {
      if (q.trim().isEmpty) continue;
      // 2026-10-27 (ревью М-2): по фото без объёма в ответе ИИ товар с объёмом в названии — только вариант, не автовыбор
      for (final h in await CatalogMatcher.find(db, q, requireVolume: true)) {
        if (h.score > (found[h.product.id]?.$2 ?? 0)) found[h.product.id] = (h.product, h.score);
      }
    }
    final list = found.values.toList()..sort((a, b) => b.$2.compareTo(a.$2));
    return SeenMatch(s, list.take(5).toList());
  }
}

final visionProvider = Provider((ref) => VisionService(ref.watch(apiProvider), ref.watch(databaseProvider)));
