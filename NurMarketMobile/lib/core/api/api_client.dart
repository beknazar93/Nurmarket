import 'dart:async';
import 'dart:io' show HttpClient, HttpDate;
import 'dart:math';

import 'package:dio/dio.dart';
import 'package:dio/io.dart' show IOHttpClientAdapter;
import 'package:flutter/foundation.dart';

import '../../l10n/app_localizations.dart';
import '../mode/plan_limit_event.dart';
import '../util/audit.dart';
import 'server_codes.dart';
import 'session_store.dart';

/// 2026-10-26 (живой аудит, П4): тексты ошибок сети — на языке приложения. У ApiClient нет контекста, поэтому язык берётся
/// из [l] (его выставляет MaterialApp.builder в app.dart); пока он не задан (тесты, самый ранний запуск) — по-русски.
class ApiText {
  static AppLocalizations? l;
  static String get noToken => l?.apiNoToken ?? 'Сервер не вернул токен.';
  static String get sessionExpired => l?.apiSessionExpired ?? 'Сессия истекла — войдите снова.';
  static String get timeout => l?.apiTimeout ?? 'Сервер не ответил вовремя.';
  static String get noConnection => l?.apiNoConnection ?? 'Нет связи с сервером.';
  static String serverError(int code) => l?.apiServerError('$code') ?? 'Ошибка сервера $code.';
  static String get networkError => l?.apiNetworkError ?? 'Ошибка сети.';
  // 2026-10-29 (аудит мобилки, мелкое): страница входа Wi-Fi вместо ответа сервера; ответ не того вида
  static String get wifiPortal => l?.apiWifiPortal ?? 'Откройте страницу входа Wi-Fi (магазинная сеть просит войти) и повторите.';
  static String get badResponse => l?.apiBadResponse ?? 'Сервер ответил непонятно. Повторите позже.';
  // 2026-10-29 (аудит мобилки, пп. 1, 6)
  static String get saleAlreadyPosted => l?.apiSaleAlreadyPosted ?? 'Сервер уже провёл этот чек (ключ совпал) — сверьте его в разделе «Чеки».';
  // 2026-11-01 (аудит 10 из 10, М-08): офлайн-чек старше 7 суток — сервер отвечает offline_too_old
  static String get saleTooOld =>
      l?.apiSaleTooOld ?? 'Чек старше 7 суток: сервер не принимает его без подтверждения владельца. Не снимайте чек, сообщите владельцу.';
  // 2026-12-10 (коды смены сервера, П0): чек из очереди, чья смена закрыта сервером, ждёт смены, а не уходит в «Не принято»
  static String get saleShiftClosedWait =>
      l?.apiSaleShiftClosedWait ?? 'Смена закрыта сервером — чек дождётся смены и уйдёт сам. Деньги и чек не потеряны.';
  // 2026-11-05 (сервер ceba67c): 400 duplicate_line — тот же товар в чеке по разной цене или в другой единице
  static String get saleDuplicateLine =>
      l?.apiSaleDuplicateLine ?? 'Один товар в чеке с разной ценой или единицей: сервер не может объединить строки. Оставьте одну цену или уберите лишнюю строку.';
  // 2026-11-13 (аудит UX мобилки, п. 2): стандартные ответы сервера по-английски («This field is required.») и голые коды — человеческим языком
  static String get forbidden => l?.apiForbidden ?? 'Недостаточно прав для этого действия. Обратитесь к владельцу.';
  static String get notFound => l?.apiNotFound ?? 'Не найдено — возможно, запись уже удалена. Обновите список.';
  static String get throttled => l?.apiThrottled ?? 'Слишком много запросов. Подождите минуту и повторите.';
  static String get fieldRequired => l?.apiFieldRequired ?? 'Заполните обязательное поле.';
  static String get numberInvalid => l?.apiNumberInvalid ?? 'Введите число.';
  static String get alreadyExists => l?.apiAlreadyExists ?? 'Такая запись уже есть.';

  /// Стандартная английская фраза сервера (Django REST) → текст на языке приложения; незнакомая фраза возвращается как есть (null — нечего менять).
  static String? known(String raw) {
    final t = raw.trim().toLowerCase();
    if (t.isEmpty) return null;
    if (t.contains('permission to perform this action') || t == 'forbidden') return forbidden;
    if (t == 'not found.' || t == 'not found') return notFound;
    if (t.startsWith('request was throttled')) return throttled;
    if (t == 'this field is required.' || t.contains('may not be blank') || t.contains('may not be null') || t.contains('field is required')) return fieldRequired;
    if (t.contains('a valid number is required') || t.contains('a valid integer is required') || t.contains('valid decimal')) return numberInvalid;
    if (t.contains('already exists')) return alreadyExists;
    return null;
  }

  /// Текст ошибки по ответу сервера [data] и коду [code]; null — ответ не разобран, нужен общий текст.
  static String? friendly(dynamic data, int? code) {
    // 2026-12-11 (аудит 11.12, удобство): известный код отказа сервера (price_below_cost, receipt_duplicate …) — текст на языке приложения из общего словаря
    final srvCode = ServerCodes.find(data);
    final lo = l;
    if (srvCode != null && lo != null) {
      final t = ServerCodes.text(lo, srvCode);
      if (t != null) return t;
    }
    if (data is Map) {
      for (final key in ['detail', 'error', 'message', 'non_field_errors']) {
        final v = data[key];
        final s = v is String ? v : (v is List && v.isNotEmpty ? v.join(' ') : '');
        if (s.isNotEmpty) return known(s) ?? s;
      }
      final parts = <String>[];
      data.forEach((k, v) {
        final s = v is List ? v.join(' ') : '$v';
        final k2 = v is List && v.isNotEmpty ? known('${v.first}') : known(s);
        parts.add(k2 ?? '$k: $s');
      });
      if (parts.isNotEmpty) return parts.take(3).join('; ');
    }
    if (code == 403) return forbidden;
    if (code == 404) return notFound;
    if (code == 429) return throttled;
    return null;
  }

  static String get auditStale => l?.apiAuditStale ?? 'Ревизия не проведена вовремя — остатки могли измениться. Пересчитайте заново (акт остался черновиком).';
}

/// Ошибка сервера с понятным текстом для кассира.
class ApiException implements Exception {
  final int? status;
  final String message;
  final dynamic payload;
  ApiException(this.message, {this.status, this.payload});

  /// Сбой связи или сервера: запрос мог дойти — повтор только тем же ключом (как PosCheckoutService.Quick кассы).
  /// 2026-11-26: код ошибки из тела ответа (`code`, иначе `error`), строчными; null — тела или кода нет (device_key_required, device_slot_taken, pin_required …).
  String? get code {
    final p = payload;
    if (p is! Map) return null;
    for (final k in const ['code', 'error']) {
      final v = p[k];
      if (v is String && v.trim().isNotEmpty) return v.trim().toLowerCase();
    }
    return null;
  }

  /// 2026-11-26: вход — место устройства занято другим телефоном (409 device_slot_taken): спрашиваем «Выйти там и войти здесь?».
  bool get isDeviceSlotTaken => status == 409 && code == 'device_slot_taken';

  /// 2026-11-26: тариф «Мини» — сервер ждёт device_key при входе (400 device_key_required).
  bool get isDeviceKeyRequired => status == 400 && code == 'device_key_required';

  /// 2026-11-26: действие нужно подтвердить PIN владельца/админа (403 pin_required, у компании включено «Подтверждать PIN»).
  bool get isPinRequired => status == 403 && code == 'pin_required';

  /// 2026-12-10 (ответ Умара, коды смены в бою): 400 `shift_already_closed` — закрытие уже закрытой смены. В `data` — `closed_at` и
  /// `close_reason` (`auto_midnight` — закрыл сервер в полночь, пусто — закрыли вручную).
  bool get isShiftAlreadyClosed => status == 400 && code == 'shift_already_closed';

  /// 2026-12-10: у смены нет открытой — `shift_closed` (продажа/оплата в закрытую смену), `shift_not_found` (смены с таким id нет),
  /// а также `shift_not_open` / `no_open_shift`. Опора — только на `code`, не на текст ответа.
  bool get isShiftClosedRefusal => (status == 400 || status == 404 || status == 409) && const {'shift_closed', 'shift_not_found', 'shift_not_open', 'no_open_shift'}.contains(code);

  /// 2026-12-10: когда и почему сервер закрыл смену (`data.closed_at`, `data.close_reason`); null — тело ответа этого не несёт.
  ({DateTime? closedAt, String reason})? get shiftCloseInfo {
    final p = payload;
    if (p is! Map) return null;
    final d = p['data'];
    if (d is! Map) return null;
    final at = DateTime.tryParse('${d['closed_at'] ?? ''}')?.toLocal();
    final reason = '${d['close_reason'] ?? ''}'.trim().toLowerCase();
    if (at == null && reason.isEmpty) return null;
    return (closedAt: at, reason: reason);
  }

  /// 2026-12-10 (скидочные купоны на сервере): код отказа по купону (`coupon_used`, `coupon_expired` …) в ответе 4xx; null — отказ не про купон.
  /// Ошибка поля `promo_code` без кода тоже про купон — `coupon_rejected`.
  String? get couponReason {
    final c = code;
    if (c != null && c.startsWith('coupon_')) return c;
    final p = payload;
    if (p is Map && p['promo_code'] != null) return 'coupon_rejected';
    return null;
  }

  bool get isTransient => status == null || status == 408 || status == 409 || status == 423 || status == 425 || status == 429 || (status! >= 500);

  @override
  String toString() => message;
}

/// 2026-11-05 (аудит №4, М6-07): часы сервера по заголовку `Date` его ответов. Если время на телефоне сбилось (села батарея, дата
/// 01.01.2025), онлайн-продажа с `sold_at` телефона получала 400 «старше 7 суток» — кассир не мог продать. [offset] = сервер − телефон;
/// при расхождении больше [tolerance] время продажи берётся по часам сервера ([fix]), а на экране — плашка «Время на телефоне неверное».
class ServerClock {
  static const tolerance = Duration(minutes: 5);

  /// сервер − телефон; null — ещё не измерялось.
  static Duration? offset;

  /// Расхождение больше допуска — для плашки (слушается экранами).
  static final ValueNotifier<bool> wrong = ValueNotifier(false);

  /// Запомнить время сервера из заголовка `Date` ответа (формат HTTP-date, секундная точность — для 5 минут достаточно).
  static bool _badDateLogged = false;

  /// 2026-12-19 (как `SubscriptionTerm.NoteServerTime` кассы): самое позднее серверное время (UTC) из заголовка `Date` УСПЕШНЫХ ответов.
  /// Нужен сроку подписки: «сейчас» не меньше этого значения — перевод часов телефона назад срок не продлевает. Хранение на телефоне — в `SubscriptionEnd`.
  static DateTime? lastServerUtc;

  /// 2026-12-19: поднять нижнюю границу «серверного времени» (например, значением, сохранённым на телефоне); назад не опускается.
  static void raiseFloor(DateTime serverUtc) {
    final t = serverUtc.toUtc();
    if (lastServerUtc == null || t.isAfter(lastServerUtc!)) lastServerUtc = t;
  }

  /// [floor] — учитывать эту отметку как нижнюю границу времени (false — ответ с ошибкой: часы проверяем, границу не двигаем).
  static void note(String? dateHeader, {DateTime? phoneNow, bool floor = true}) {
    if (dateHeader == null || dateHeader.isEmpty) return;
    try {
      final server = HttpDate.parse(dateHeader);
      if (floor) raiseFloor(server);
      offset = server.difference((phoneNow ?? DateTime.now()).toUtc());
      final bad = offset!.abs() > tolerance;
      if (wrong.value != bad) wrong.value = bad;
    } catch (e) {
      // непонятный заголовок — часы не трогаем
      // 2026-12-11 (аудит раунда 4, О-1): в журнал — один раз за запуск (заголовок приходит с каждым ответом)
      if (!_badDateLogged) {
        _badDateLogged = true;
        Audit.log('error', 'api: ServerClock.note: заголовок Date не разобран ($dateHeader): $e');
      }
    }
  }

  /// Время для продажи: часы телефона, а при заметном расхождении — исправленные на [offset] (локальное время телефона).
  static DateTime fix(DateTime phone) {
    final o = offset;
    if (o == null || o.abs() <= tolerance) return phone;
    return phone.add(o);
  }

  /// Для тестов.
  static void reset() {
    offset = null;
    lastServerUtc = null;
    wrong.value = false;
  }
}

/// 2026-10-29 (аудит мобилки, п. 5): состояние связи для плашки «Нет связи · данные от ЧЧ:ММ». [offline] — последний запрос
/// не дошёл до сервера (обрыв, тайм-аут, страница входа Wi-Fi); любой ответ сервера, кроме 5xx, считается «связь есть».
/// [lastOk] — когда сервер отвечал в последний раз.
class LinkStatus {
  final bool offline;
  final DateTime? lastOk;
  const LinkStatus({this.offline = false, this.lastOk});
}

/// Клиент NurCRM (ТЗ, раздел 1: dio): JWT и его обновление, повтор при 429 с паузой, журнал без токенов.
class ApiClient {
  // 2026-11-05 (E2E-тесты): адрес можно подменить при сборке — `--dart-define=NURMARKET_API_URL=http://127.0.0.1:порт` (поддельный сервер
  // в integration_test). Без define — боевой адрес, поведение сборки не меняется.
  static const defaultBaseUrl = String.fromEnvironment('NURMARKET_API_URL', defaultValue: 'https://app.nurcrm.kg');

  /// 2026-11-05 (сервер ceba67c): метка клиента `X-NurMarket-Client: mobile/<версия>` во всех запросах — сервер ставит чекам свой `source`.
  /// Версию выставляют main.dart и фоновая задача (AppBuild.version).
  static String clientTag = 'mobile/0';

  /// 2026-11-26: сколько клиент держит простаивающее соединение с сервером (см. конструктор).
  static const connectionIdleTimeout = Duration(seconds: 65);

  /// Только для проверок: адаптер, через который идут запросы.
  @visibleForTesting
  HttpClientAdapter get adapterForTest => _dio.httpClientAdapter;

  final Dio _dio;
  final SessionStore _store;
  Session? _session;
  Future<bool>? _refreshing;

  /// Сессия истекла и не обновилась — приложение показывает вход.
  final _expired = StreamController<void>.broadcast();
  Stream<void> get onExpired => _expired.stream;

  /// 2026-10-29 (срочно, ETag ленты): условный запрос. Вызывающий ставит [ifNoneMatch] прямо перед `get` — запрос уходит с
  /// If-None-Match, и значение сразу забывается (только для этого запроса). Cloudflare приписывает ETag префикс `W/`, а сервер
  /// с `W/` не сравнивает, поэтому префикс снимается. Ответ 304 — [notModified]; ETag ответа остаётся в [lastEtag].
  String? ifNoneMatch;
  String? lastEtag;
  static const notModified = _NotModified();
  static String stripWeak(String etag) => etag.startsWith('W/') ? etag.substring(2) : etag;

  /// Состояние связи (обновляется каждым запросом); экраны и SyncService слушают его.
  final ValueNotifier<LinkStatus> link = ValueNotifier(const LinkStatus());

  void _linkOk() {
    final cur = link.value;
    final now = DateTime.now();
    // чаще раза в 20 секунд время не обновляем — слушатели не перестраиваются на каждый запрос
    if (cur.offline || cur.lastOk == null || now.difference(cur.lastOk!) > const Duration(seconds: 20)) link.value = LinkStatus(lastOk: now);
  }

  void _linkDown() {
    if (!link.value.offline) link.value = LinkStatus(offline: true, lastOk: link.value.lastOk);
  }

  /// 2026-10-29 (аудит, п. 3): фоновая отправка очереди (WorkManager) могла обновить токены в защищённом хранилище, пока
  /// приложение было закрыто или свёрнуто, — при возврате берём свежие (тот же аккаунт), иначе старый refresh-токен не подойдёт.
  Future<void> reloadTokens() async {
    final cur = _session;
    if (cur == null) return;
    final stored = await _store.load();
    if (stored != null && stored.email == cur.email && (stored.access != cur.access || stored.refresh != cur.refresh)) {
      _session = cur.copyWith(access: stored.access, refresh: stored.refresh);
    }
  }

  ApiClient(this._store, {String baseUrl = defaultBaseUrl})
    : _dio = Dio(
        BaseOptions(
          // Со слешем в конце: иначе dio склеивает «app.nurcrm.kg» + «api/…» в «app.nurcrm.kgapi/…» (найдено на телефоне 13.10).
          baseUrl: baseUrl.endsWith('/') ? baseUrl : '$baseUrl/',
          connectTimeout: const Duration(seconds: 10),
          receiveTimeout: const Duration(seconds: 30),
          contentType: 'application/json',
          responseType: ResponseType.json,
        ),
      ) {
    // 2026-11-26 (быстродействие): dio по умолчанию закрывает простаивающее соединение через 3 секунды (io_adapter: idleTimeout = 3 с), поэтому каждый такт
    // синхронизации (лента раз в минуту, очередь чеков, профиль) заново проходил TCP+TLS-рукопожатие (≈170–180 мс до первого байта, замер 29.10) и грел радио.
    // Сервер за Cloudflare держит соединение дольше 70 с (замер 29.10), поэтому клиент закрывает его сам через 65 с простоя — раньше сервера, обрывов «соединение закрыто» не будет.
    _dio.httpClientAdapter = IOHttpClientAdapter(createHttpClient: () => HttpClient()..idleTimeout = connectionIdleTimeout);
    _dio.interceptors.add(
      InterceptorsWrapper(
        onRequest: (o, h) {
          final token = _session?.access;
          if (token != null && token.isNotEmpty && !o.path.contains('auth/login') && !o.path.contains('auth/refresh')) {
            o.headers['Authorization'] = 'Bearer $token';
          }
          o.headers['X-NurMarket-Client'] = clientTag;
          if (kDebugMode) debugPrint('API → ${o.method} ${o.path}');
          h.next(o);
        },
      ),
    );
  }

  Session? get session => _session;

  void attach(Session? s) {
    if (s?.email != _session?.email) _shared.clear(); // 2026-12-11: общие ответы прошлого входа не переходят к новому (смена кассы/токенов — тот же вход, кэш остаётся)
    _session = s;
  }

  // ------------------------------------------------------------------ вход

  /// POST api/users/auth/login/ {email, password} → {access, refresh, …}.
  /// 2026-11-26 (слоты устройств, как у кассы: LoginRequest): с [deviceKey] уходят client_type=mobile, device_key и device_name — тариф «Мини»
  /// без device_key отвечает 400 device_key_required; [replaceDevice] — после согласия «Выйти там и войти здесь» (409 device_slot_taken).
  Future<Map<String, dynamic>> login(String email, String password, {String? deviceKey, String? deviceName, bool replaceDevice = false}) async {
    final data = await _send(
      'POST',
      'api/users/auth/login/',
      body: {
        'email': email.trim(),
        'password': password,
        if (deviceKey != null && deviceKey.isNotEmpty) ...{'client_type': 'mobile', 'device_key': deviceKey, if (deviceName != null && deviceName.isNotEmpty) 'device_name': deviceName},
        if (replaceDevice) 'replace_device': true,
      },
      auth: false,
    );
    // 2026-10-29 (аудит, мелкое): ответ не JSON-объект — понятная ошибка, а не TypeError без сообщения
    if (data is! Map<String, dynamic>) throw ApiException(ApiText.badResponse);
    final map = data;
    final access = map['access'] as String? ?? '';
    final refresh = map['refresh'] as String? ?? '';
    if (access.isEmpty) throw ApiException(ApiText.noToken);
    _session = Session(email: email.trim(), access: access, refresh: refresh);
    _shared.clear();
    return map;
  }

  Future<bool> _refresh() {
    return _refreshing ??= () async {
      try {
        final s = _session;
        if (s == null || s.refresh.isEmpty) return false;
        final resp = await _dio.post('api/users/auth/refresh/', data: {'refresh': s.refresh});
        final map = resp.data as Map<String, dynamic>;
        final access = map['access'] as String?;
        if (access == null || access.isEmpty) return false;
        _session = s.copyWith(access: access, refresh: map['refresh'] as String? ?? s.refresh);
        await _store.save(_session!);
        return true;
      } on DioException catch (e) {
        // Сбой сервера — не «сессия истекла»: сохранённый вход не стираем (как NurMarketApiClient кассы, 2026-09-29).
        final code = e.response?.statusCode;
        if (code == null || code >= 500 || code == 408 || code == 429) throw ApiException(_describe(e), status: code);
        return false;
      } finally {
        _refreshing = null;
      }
    }();
  }

  // ------------------------------------------------------------------ запросы

  Future<dynamic> get(String path, {Map<String, dynamic>? query, Duration? timeout}) => _send('GET', path, query: query, timeout: timeout);

  /// 2026-12-11 (живая проверка: вход 7–9 с — «users/company» ×3, «app-settings/nurmarket-mobile» ×5 подряд): общий GET без параметров.
  /// Запрос, который уже идёт или завершился не раньше [ttl] назад, не повторяется — все ждут один и тот же ответ (разбирать его нужно
  /// только на чтение). Сбой не запоминается. [force] — спросить сервер заново. Кэш сбрасывается при смене входа и записью (PATCH/POST/…)
  /// по тому же адресу; после записи не через ApiClient (подмена в тестах) — [forgetShared].
  Future<dynamic> getShared(String path, {Duration ttl = const Duration(seconds: 15), Duration? timeout, bool force = false}) {
    final key = '${_session?.email ?? ''}|$path';
    final cur = _shared[key];
    final now = DateTime.now();
    if (!force && cur != null && now.difference(cur.at) < ttl) return cur.future;
    final f = get(path, timeout: timeout);
    final e = (future: f, at: now);
    _shared[key] = e;
    f.then<void>((_) {}, onError: (_) {
      if (identical(_shared[key], e)) _shared.remove(key); // сбой не запоминаем
    });
    return f;
  }

  final Map<String, ({Future<dynamic> future, DateTime at})> _shared = {};

  /// Забыть общий ответ по адресу [path] (null — все).
  void forgetShared([String? path]) {
    if (path == null) {
      _shared.clear();
    } else {
      _shared.removeWhere((k, _) => k.endsWith('|$path'));
    }
  }

  Future<dynamic> post(String path, {Object? body, Map<String, String>? headers, Duration? timeout}) =>
      _send('POST', path, body: body, headers: headers, timeout: timeout);

  Future<dynamic> patch(String path, {Object? body}) => _send('PATCH', path, body: body);

  Future<dynamic> delete(String path) => _send('DELETE', path);

  /// 2026-11-27 (Маркетплейс мобилки): любой метод с заголовками (PUT модулей компании и DELETE пакета — с If-Match, как в кассе); `put`/`delete` с заголовками
  /// отдельно не заводим, чтобы не менять подписи, которые переопределяют тестовые фейки.
  Future<dynamic> send(String method, String path, {Object? body, Map<String, String>? headers, Duration? timeout}) =>
      _send(method, path, body: body, headers: headers, timeout: timeout);

  Future<dynamic> _send(
    String method,
    String path, {
    Object? body,
    Map<String, dynamic>? query,
    Map<String, String>? headers,
    Duration? timeout,
    bool auth = true,
  }) async {
    var refreshed = false;
    if (method != 'GET') forgetShared(path); // 2026-12-11: запись по адресу — общий ответ устарел
    final cond = ifNoneMatch;
    ifNoneMatch = null;
    final sendHeaders = cond == null || cond.isEmpty ? headers : {...?headers, 'If-None-Match': stripWeak(cond)};
    for (var attempt = 1; ; attempt++) {
      try {
        final resp = await _dio.request(
          path,
          data: body,
          queryParameters: query,
          options: Options(
            method: method,
            headers: sendHeaders,
            receiveTimeout: timeout,
            sendTimeout: timeout,
            validateStatus: cond == null ? null : (c) => c != null && ((c >= 200 && c < 300) || c == 304),
          ),
        );
        if (cond != null) {
          lastEtag = resp.headers.value('etag');
          if (resp.statusCode == 304) {
            _linkOk();
            return notModified;
          }
        }
        // 2026-10-29 (аудит, мелкое): страница входа Wi-Fi (HTML вместо JSON) — запрос до сервера не дошёл: «нет связи» с
        // понятной подсказкой, а не TypeError (`as Map`) в экране. status null — запись в очереди ждёт, повтор тем же ключом.
        final answer = resp.data;
        if (answer is String && _looksLikeHtml(answer, resp.headers.value('content-type'))) {
          _linkDown();
          throw ApiException(ApiText.wifiPortal);
        }
        _linkOk();
        ServerClock.note(resp.headers.value('date')); // 2026-11-05 (М6-07)
        return answer;
      } on DioException catch (e) {
        final code = e.response?.statusCode;
        if (code != null) ServerClock.note(e.response?.headers.value('date'), floor: false); // 2026-12-19: границу срока подписки двигают только успешные ответы
        // 5xx — сервер болен, но связь есть: «нет связи» не пишем; без ответа вовсе — связи нет
        if (code == null) {
          _linkDown();
        } else if (code < 500) {
          _linkOk();
        }
        if (kDebugMode) debugPrint('API ✗ $method $path → ${code ?? e.type.name}: ${e.error ?? e.message}');
        if (auth && code == 401 && !refreshed) {
          refreshed = true;
          if (await _refresh()) continue;
          _expired.add(null);
          throw ApiException(ApiText.sessionExpired, status: 401);
        }
        // 429 — сервер просит подождать: пауза (Retry-After или нарастающая) и повтор, не больше трёх раз.
        if (code == 429 && attempt < 3) {
          final retryAfter = int.tryParse(e.response?.headers.value('retry-after') ?? '');
          await Future.delayed(Duration(milliseconds: retryAfter != null ? retryAfter * 1000 : 600 * attempt + Random().nextInt(300)));
          continue;
        }
        // 2026-11-20 (тариф «Мини»): 403/409 plan_limit, plan_client_not_allowed — приложение покажет «Доступно на тарифе «Старт»»
        PlanLimitEvents.report(code, e.response?.data);
        throw ApiException(_describe(e), status: code, payload: e.response?.data);
      }
    }
  }

  static bool _looksLikeHtml(String body, String? contentType) {
    final head = body.trimLeft();
    if (!head.startsWith('<')) return false; // текст чека и т. п. — не страница
    if (contentType != null && contentType.toLowerCase().contains('text/html')) return true;
    final lower = head.substring(0, head.length < 64 ? head.length : 64).toLowerCase();
    return lower.startsWith('<!doctype html') || lower.startsWith('<html');
  }

  static String _describe(DioException e) {
    // 2026-11-13 (аудит UX мобилки, п. 2): разбор — в ApiText.friendly (английские фразы сервера по-человечески, 403/404/429 без тела)
    final said = ApiText.friendly(e.response?.data, e.response?.statusCode);
    if (said != null) return said;
    switch (e.type) {
      case DioExceptionType.connectionTimeout:
      case DioExceptionType.receiveTimeout:
      case DioExceptionType.sendTimeout:
        return ApiText.timeout;
      case DioExceptionType.connectionError:
        return ApiText.noConnection;
      default:
        return e.response?.statusCode != null ? ApiText.serverError(e.response!.statusCode!) : (e.message ?? ApiText.networkError);
    }
  }
}

/// Список из ответа: либо массив, либо {results: [...]}.
/// 13.10, владелец: «мобилка не видит все данные» — клиенты, смены, заказы брались только с первой страницы ответа.
/// Все страницы подряд (пока есть next), не больше [maxPages].
Future<List<Map<String, dynamic>>> getAllPages(ApiClient api, String path, {Map<String, dynamic>? query, int pageSize = 200, int maxPages = 30}) async {
  final out = <Map<String, dynamic>>[];
  for (var page = 1; page <= maxPages; page++) {
    final data = await api.get(path, query: {...?query, 'page': page, 'page_size': pageSize});
    final items = asList(data);
    out.addAll(items);
    final hasNext = data is Map ? data['next'] != null : items.length >= pageSize;
    if (items.isEmpty || !hasNext) break;
  }
  return out;
}

List<Map<String, dynamic>> asList(dynamic data) {
  final raw = data is Map ? (data['results'] ?? data['items'] ?? data['data']) : data;
  if (raw is List) return raw.whereType<Map>().map((e) => e.cast<String, dynamic>()).toList();
  return const [];
}

String? str(Map<String, dynamic>? m, String key) {
  final v = m?[key];
  if (v == null) return null;
  if (v is String) return v.isEmpty ? null : v;
  if (v is num || v is bool) return v.toString();
  if (v is Map) return (v['id'] ?? v['name'])?.toString();
  return null;
}

/// 2026-11-11 (сводка Умара): GET clients/{id}/deals/ добавляет в конец ВИРТУАЛЬНЫЕ строки старых долговых чеков —
/// id «sale:`uuid чека`», is_check_debt: true, без рассрочек и платежей. Это не сделка: в адреса сделок (detail / pay / PATCH) не отправлять.
bool isCheckDebtRow(Map<String, dynamic>? deal) {
  if (deal == null) return false;
  final flag = deal['is_check_debt'];
  if (flag == true || (flag is String && flag.toLowerCase() == 'true')) return true;
  return isCheckDebtId(str(deal, 'id'));
}

/// id вида «sale:…» — виртуальная строка долга по чеку, не id сделки.
bool isCheckDebtId(String? id) => (id ?? '').trim().toLowerCase().startsWith('sale:');

double num0(Map<String, dynamic>? m, String key) {
  final v = m?[key];
  if (v is num) return v.toDouble();
  if (v is String) return double.tryParse(v.replaceAll(',', '.')) ?? 0;
  return 0;
}

/// 2026-11-05 (аудит №3, М4-13): закупочная цена для сервера — до 4 знаков, как в кассе 1.17.73 (закупка 0,1234 не должна становиться 0,12),
/// но не меньше 2 («80.00», «0.1234»): лишние нули справа после второго знака отбрасываются.
String purchaseText(double v) {
  var t = v.toStringAsFixed(4);
  while (t.endsWith('0') && t.length - t.indexOf('.') > 3) {
    t = t.substring(0, t.length - 1);
  }
  return t;
}

/// Ответ 304 на условный запрос (см. [ApiClient.ifNoneMatch]).
class _NotModified {
  const _NotModified();
}
