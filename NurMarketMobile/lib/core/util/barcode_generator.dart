import 'dart:async';
import 'dart:math';

import '../../features/scan/barcode_lookup.dart';
import '../api/api_client.dart';
import '../db/database.dart';
import 'audit.dart';

/// 2026-10-26 (требование владельца): свой штрихкод EAN-13 для нового товара — «Сгенерировать» рядом со сканом.
/// Те же правила, что BarcodeGenerator.cs кассы: первая цифра 1–9 и никогда 0 (ведущий ноль путают с UPC-A и теряют
/// при экспорте); первая цифра не 2 — любой EAN-13 на «2…» с верной контрольной цифрой телефон и касса читают как
/// весовую этикетку (parseWeightLabel / WeightBarcodeParser), и штучный товар продавался бы с неверным весом/ценой;
/// цифры — Random.secure(); контрольная цифра по EAN-13.
/// 2026-12-20 (жалоба клиентов «коды повторяют штрихкоды других товаров», как BarcodeGenerator.cs кассы): ещё — префикс 470
/// (GS1 Кыргызстана) не выдаётся; код занят, если товар найден по любой его записи (основной, доп., артикул, GTIN-14, UPC-A, размеры);
/// выданный код 30 минут в памяти не повторяется (два окна/вызова не получат один и тот же ещё не сохранённый код);
/// код проверяется точечным запросом к серверу (только чтение), а не только по базе телефона. barcodes/next мобилка не вызывает.
class BarcodeGenerator {
  BarcodeGenerator._();

  /// Первые цифры, которых генератор не использует: 0 (по просьбе владельца) и 2 (весовые префиксы 20–29).
  static const forbiddenFirstDigits = {0, 2};

  /// Сколько раз перегенерировать, пока код занят.
  static const maxAttempts = 10;

  /// 2026-12-20: «470» — префикс GS1 Кыргызстана; сгенерированный код с него не начинается (путают с настоящим товарным кодом).
  static const reservedPrefix = '470';

  /// Сколько помним выданные коды.
  static const issuedTtl = Duration(minutes: 30);

  /// Сколько ждём сервер при проверке кода и на сколько отключаем проверку после сбоя (офлайн не тормозит).
  static const serverTimeout = Duration(seconds: 4);
  static const serverDownFor = Duration(minutes: 2);

  /// Часы (подмена в тестах).
  static DateTime Function() clock = DateTime.now;

  static final Map<String, DateTime> _issued = {};
  static DateTime _serverDownUntil = DateTime.fromMillisecondsSinceEpoch(0);

  /// Только для тестов.
  static void resetForTests() {
    _issued.clear();
    _serverDownUntil = DateTime.fromMillisecondsSinceEpoch(0);
    clock = DateTime.now;
  }

  static Random _secure() {
    try {
      return Random.secure();
    } on UnsupportedError {
      return Random();
    }
  }

  /// Новый код без проверки уникальности.
  static String create([Random? random]) {
    final r = random ?? _secure();
    final firstDigits = [for (var d = 1; d <= 9; d++) if (!forbiddenFirstDigits.contains(d)) d];
    while (true) {
      final digits = <int>[firstDigits[r.nextInt(firstDigits.length)], for (var i = 1; i < 12; i++) r.nextInt(10)];
      if (digits.take(3).join() == reservedPrefix) continue; // 2026-12-20: 470… не выдаём
      return digits.join() + checkDigit(digits).toString();
    }
  }

  /// Контрольная цифра EAN-13 по первым 12 цифрам (веса 1/3).
  static int checkDigit(List<int> first12) {
    var sum = 0;
    for (var i = 0; i < 12; i++) {
      sum += first12[i] * (i.isEven ? 1 : 3);
    }
    return (10 - sum % 10) % 10;
  }

  /// Все записи одного кода, которые находит скан: как есть, UPC-A ↔ EAN-13, GTIN-14 (с нулём впереди) и обратно, UPC-E, раскладка.
  static List<String> forms(String code) {
    final v = barcodeVariants(code);
    final c = normalizeCode(code);
    if (RegExp(r'^\d{13}$').hasMatch(c) && !v.contains('0$c')) v.add('0$c'); // GTIN-14 для EAN-13
    return v;
  }

  /// Запомнить выданный код ([issuedTtl]).
  static void noteIssued(String? code) {
    final c = code?.trim();
    if (c == null || c.isEmpty) return;
    final now = clock();
    _issued[c] = now;
    if (_issued.length > 5000) _issued.removeWhere((_, at) => now.difference(at) > issuedTtl);
  }

  /// Код (в любой записи) выдан генератором в последние [issuedTtl].
  static bool issuedRecently(String code) {
    final now = clock();
    return forms(code).any((f) {
      final at = _issued[f];
      return at != null && now.difference(at) <= issuedTtl;
    });
  }

  /// Код нельзя выдавать, не заглядывая в базу: пустой, с 0/2 или 470, читается как весовая этикетка, выдан недавно.
  static bool isUnsafe(String code) {
    final c = normalizeCode(code);
    if (c.isEmpty || c.startsWith('0') || c.startsWith('2') || c.startsWith(reservedPrefix)) return true;
    if (parseWeightLabel(c, rules: ScaleRules.current) != null) return true;
    return issuedRecently(c);
  }

  /// Код занят: он у товара телефона по любой записи (штрихкод, доп. штрихкод, артикул, GTIN-14, UPC-A, штрихкод размера),
  /// среди [extra] (коды, уже введённые в открытом окне) или у товара на сервере. [exceptProductId] — свой товар не считается.
  static Future<bool> isBusy(AppDatabase db, ApiClient api, String code, {String? exceptProductId, Iterable<String> extra = const []}) async {
    final fs = forms(code);
    final inWindow = {for (final e in extra) e.trim()};
    if (fs.any(inWindow.contains)) return true;
    if ((await db.productsByBarcodes(fs)).values.any((p) => p.id != exceptProductId)) return true;
    for (final f in fs) {
      final v = await db.variantByBarcode(f);
      if (v != null && v.productId != exceptProductId) return true;
    }
    return busyOnServer(api, code, exceptProductId: exceptProductId);
  }

  /// Точечный запрос к серверу (только чтение, GET main/products/warehouse-barcode/<код>/): есть ли товар компании с таким кодом, в том числе
  /// архивный, чужого филиала или заведённый минуту назад на кассе. true — занят (или ответ «неоднозначный штрихкод»); 404 — свободен;
  /// сбой или таймаут [serverTimeout] — свободен, и [serverDownFor] сервер не спрашиваем (дубль поймает проверка при сохранении).
  static Future<bool> busyOnServer(ApiClient api, String code, {String? exceptProductId}) async {
    if (clock().isBefore(_serverDownUntil)) return false;
    try {
      final data = await api.get('api/main/products/warehouse-barcode/${Uri.encodeComponent(code.trim())}/', timeout: serverTimeout).timeout(serverTimeout);
      final answer = data is Map ? (data['product'] is Map ? data['product'] as Map : data) : null;
      if (answer == null || answer.isEmpty) return false;
      if (exceptProductId != null && '${answer['id']}' == exceptProductId) return false;
      return _answerHasCode(answer, forms(code));
    } on ApiException catch (e) {
      if (e.status == 404) return false;
      if (_isAmbiguous(e)) return true; // код уже у двух товаров — тем более занят
      _serverDownUntil = clock().add(serverDownFor);
      return false;
    } catch (_) {
      _serverDownUntil = clock().add(serverDownFor);
      return false;
    }
  }

  /// Как ServerAnswerHasCode кассы: в ответе есть этот код (основной или доп.), либо в нём вообще нет полей штрихкода — тогда считаем занятым.
  static bool _answerHasCode(Map answer, List<String> forms) {
    var any = false;
    bool match(Object? v) {
      final s = '${v ?? ''}'.trim();
      if (s.isEmpty) return false;
      any = true;
      return forms.contains(s);
    }

    if (match(answer['barcode'])) return true;
    final alt = answer['alternate_barcodes'] ?? answer['alt_barcodes'];
    if (alt is List) {
      for (final a in alt) {
        if (match(a is Map ? a['barcode'] : a)) return true;
      }
    }
    return !any;
  }

  /// Ответ сервера «неоднозначный штрихкод» (300/400/409/422 и в тексте/теле ambiguous, неоднозначн, multiple, несколько).
  static bool _isAmbiguous(ApiException e) {
    if (e.status != 300 && e.status != 400 && e.status != 409 && e.status != 422) return false;
    final text = '${e.message} ${e.payload ?? ''}'.toLowerCase();
    return text.contains('ambiguous') || text.contains('неоднознач') || text.contains('multiple') || text.contains('несколько');
  }

  /// Новый код, который [isTaken] считает свободным; не более [maxAttempts] попыток. Нет связи или проверка
  /// упала — код отдаётся как есть (повтор поймает проверка при сохранении). Код запоминается сразу, до проверки (2026-12-20):
  /// параллельный вызов не получит тот же, а выданный недавно код пропускается.
  static Future<String> createFree(Future<bool> Function(String code) isTaken, {Random? random, int attempts = maxAttempts}) async {
    final r = random ?? _secure();
    var code = create(r);
    for (var i = 0; i < attempts; i++) {
      if (!isUnsafe(code)) {
        noteIssued(code);
        try {
          if (!await isTaken(code)) return code;
        } catch (e) {
          // 2026-12-20: проверка упала — код отдаётся как есть (повтор поймает проверка при сохранении); ошибку — в журнал (храповик пустых перехватов)
          Audit.log('error', 'штрихкод: проверка занятости $code упала: $e');
          return code;
        }
      }
      code = create(r);
    }
    noteIssued(code);
    return code;
  }
}
