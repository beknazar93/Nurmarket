import 'dart:async';
import 'dart:convert';
import 'dart:io';
import 'dart:typed_data';

import 'cp1251.dart';
import 'rongta_name_codec.dart';
import 'scale_log.dart';
import 'scale_price_limits.dart';

/// 2026-12-13 (режим кассы для терминалов, пакет Г «Весы по сети»): протокол весов Dahua TM-30F («!0V», TCP 4001) — перенос из кассы ПК
/// БАЙТ В БАЙТ (`DahuaTmProtocol.cs`, `DahuaTmScaleService.cs`). Он же — «первый шаг» для Rongta: те же весы на порту 4001 отвечают как TM-30F,
/// только имя пишется парами (см. [RongtaNameCodec]). Протокол восстановлен по программе «Русский масштаб V1.3» (datatransters.dll), на весах владельца
/// проверен (TM-30F и Rongta RLS1000, 13.11.2026). Формат не «улучшать».
///
/// Строка: `!0V pppp A ccccccc $$$$$$ t i1 i2 i3 sss ff dd 0000000000000 ttttt ll (13×"00") B имя1 000 C прим.A 000 D прим.B 000 E \r\n`
/// Ответ считается полным, когда в принятом есть «\r\n\x03» или «\r\r\n»; ждём 2500 мс, при тишине повторяем ту же строку (до 4 повторов).
/// Шлёт ТОЛЬКО строки PLU («!0V») и безопасное чтение («!0U»): очистку памяти, этикетки, горячие клавиши и системные параметры — никогда.

/// Тип товара на весах (поле mweigh_mode): 0 — взвешивание, 1 — поштучный, 2 — фиксированный вес.
enum DahuaTmWeighMode { weighed, piece, fixedWeight }

/// Одна запись PLU для весов Dahua TM (команда «!0V»).
class DahuaTmPlu {
  /// Номер PLU (ячейки) на весах, 1…4000.
  final int pluNumber;

  /// «Код товара» (mcode, до 7 цифр) — печатается в весовом штрихкоде.
  final int productCode;

  /// Цена за кг (или за штуку у штучного) в сомах.
  final double price;
  final DahuaTmWeighMode weighMode;

  /// Срок годности в днях (0…999).
  final int shelfLifeDays;

  /// «Префикс штрихкода» (madv5, 2 цифры) — отдел.
  final int barcodePrefix;

  /// madv4 (2 цифры): у Rongta тип штрихкода карточки этим полем НЕ меняется (проверено 13.11) — касса всегда пишет 0.
  final int cardBarcodeType;
  final double tareKg;
  final int labelNumber;
  final String name;
  final String noteA;
  final String noteB;
  final int specialInfo1, specialInfo2, specialInfo3;

  /// madv4 и madv6…madv18 (стенд/эталоны EXE); null — касса их не заполняет.
  final List<int>? reservedAdv;

  const DahuaTmPlu({
    required this.pluNumber,
    required this.productCode,
    required this.price,
    this.weighMode = DahuaTmWeighMode.weighed,
    this.shelfLifeDays = 0,
    this.barcodePrefix = 20,
    this.cardBarcodeType = 0,
    this.tareKg = 0,
    this.labelNumber = 0,
    this.name = '',
    this.noteA = '',
    this.noteB = '',
    this.specialInfo1 = 0,
    this.specialInfo2 = 0,
    this.specialInfo3 = 0,
    this.reservedAdv,
  });
}

/// Как записывать имя в «!0V»: Dahua — по 3 цифры на байт CP1251 (TM-30F); Rongta — парами по 4 цифры.
enum DahuaTmNameCodec { dahua, rongta }

/// Почему запись PLU не может уйти на весы.
enum DahuaTmPluProblem { none, badPluNumber, badProductCode, priceDoesNotFit, badShelfLife, badBarcodePrefix, tareDoesNotFit, badLabelNumber, badSpecialInfo }

enum DahuaTmReplyKind { incomplete, tooShort, ack, endOfData }

class DahuaTmProtocol {
  DahuaTmProtocol._();

  static const defaultPort = 4001;
  static const defaultReplyTimeoutMs = 2500;
  static const defaultRetries = 4;
  static const maxPluNumber = 4000;
  static const maxNameChars = 43;
  static const lineEnd = '\r\n';

  /// Эталон «PLU Demo» №1 из mscale.exe (для самопроверки): PLU 1, код 228100, цена 11, срок 8, префикс 3, имя «test1», 0 знаков, без «000» в имени.
  static const exeDemoLine1 = '!0V0001A0228100000011000000000803000000000000000000000000000000000000000000000000B116101115116049CDE';

  static const List<(String, int)> _fixedFields = [
    ('mcode', 7), ('mprice', 6), ('mweigh_mode', 1), ('madv1', 2), ('madv2', 2), ('madv3', 2), ('mshelflife', 3),
    ('madv5', 2), // «Префикс штрихкода»
    ('madv4', 2), ('m13code', 13), ('mtare', 5), ('mlab_no', 2),
    ('madv6', 2), ('madv7', 2), ('madv8', 2), ('madv9', 2), ('madv10', 2), ('madv11', 2), ('madv12', 2),
    ('madv13', 2), ('madv14', 2), ('madv15', 2), ('madv16', 2), ('madv17', 2), ('madv18', 2),
  ];

  /// Длина цифровой части между «A» и «B» (73).
  static int get fixedPartLength => _fixedFields.fold(0, (a, f) => a + f.$2);

  /// Проверка записи до отправки.
  static DahuaTmPluProblem validate(DahuaTmPlu plu, int priceDecimals) {
    if (plu.pluNumber < 1 || plu.pluNumber > maxPluNumber) return DahuaTmPluProblem.badPluNumber;
    if (plu.productCode < 0 || plu.productCode > 9999999) return DahuaTmPluProblem.badProductCode;
    if (plu.price < 0 || !ScalePriceLimits.fits(plu.price, ScalePriceLimits.dahuaMaxUnits, priceDecimals.clamp(0, 3))) return DahuaTmPluProblem.priceDoesNotFit;
    if (plu.shelfLifeDays < 0 || plu.shelfLifeDays > 999) return DahuaTmPluProblem.badShelfLife;
    if (plu.barcodePrefix < 0 || plu.barcodePrefix > 99) return DahuaTmPluProblem.badBarcodePrefix;
    if (plu.tareKg < 0 || ScalePriceLimits.scaleDecimal(plu.tareKg, 3) > 99999) return DahuaTmPluProblem.tareDoesNotFit;
    if (plu.labelNumber < 0 || plu.labelNumber > 15) return DahuaTmPluProblem.badLabelNumber;
    if (plu.specialInfo1 < 0 || plu.specialInfo1 > 99 || plu.specialInfo2 < 0 || plu.specialInfo2 > 99 || plu.specialInfo3 < 0 || plu.specialInfo3 > 99 ||
        plu.cardBarcodeType < 0 || plu.cardBarcodeType > 99) {
      return DahuaTmPluProblem.badSpecialInfo;
    }
    return DahuaTmPluProblem.none;
  }

  /// Цена в целых единицах весов: сом × 10^priceDecimals (+0,5 и отбросить дробь, как у mscale).
  static int scalePrice(double price, int priceDecimals) => ScalePriceLimits.scaleDecimal(price, priceDecimals.clamp(0, 3));

  /// Число → ровно [length] цифр: слева нули, лишние старшие отбрасываются (как Right() у mscale).
  static String digits(int value, int length) {
    final text = (value < 0 ? 0 : value).toString();
    return text.length >= length ? text.substring(text.length - length) : text.padLeft(length, '0');
  }

  /// Строка «!0V…» с «\r\n» на конце. ArgumentError, если запись не проходит [validate] — вызывающий проверяет заранее.
  static String buildPluCommand(DahuaTmPlu plu, int priceDecimals, {bool nameTerminator = true, DahuaTmNameCodec codec = DahuaTmNameCodec.dahua}) {
    final problem = validate(plu, priceDecimals);
    if (problem != DahuaTmPluProblem.none) throw ArgumentError('PLU ${plu.pluNumber}: ${problem.name}');
    final values = <String, int>{
      'mcode': plu.productCode,
      'mprice': scalePrice(plu.price, priceDecimals),
      'mweigh_mode': plu.weighMode.index,
      'mshelflife': plu.shelfLifeDays,
      'madv5': plu.barcodePrefix,
      'mtare': ScalePriceLimits.scaleDecimal(plu.tareKg, 3),
      'mlab_no': plu.labelNumber,
      'madv1': plu.specialInfo1,
      'madv2': plu.specialInfo2,
      'madv3': plu.specialInfo3,
      'madv4': plu.cardBarcodeType,
    };
    final reserved = plu.reservedAdv;
    if (reserved != null) {
      const names = ['madv4', 'madv6', 'madv7', 'madv8', 'madv9', 'madv10', 'madv11', 'madv12', 'madv13', 'madv14', 'madv15', 'madv16', 'madv17', 'madv18'];
      for (var i = 0; i < names.length && i < reserved.length; i++) {
        values[names[i]] = reserved[i].clamp(0, 99);
      }
    }
    final sb = StringBuffer('!0V');
    sb
      ..write(digits(plu.pluNumber, 4))
      ..write('A');
    for (final f in _fixedFields) {
      sb.write(digits(values[f.$1] ?? 0, f.$2));
    }
    sb.write('B');
    if (codec == DahuaTmNameCodec.rongta) {
      sb
        ..write(RongtaNameCodec.encode(plu.name))
        ..write('C')
        ..write(RongtaNameCodec.encode(plu.noteA))
        ..write('D')
        ..write(RongtaNameCodec.encode(plu.noteB))
        ..write('E');
    } else {
      sb
        ..write(encodeName(plu.name, nameTerminator))
        ..write('C')
        ..write(encodeName(plu.noteA, nameTerminator))
        ..write('D')
        ..write(encodeName(plu.noteB, nameTerminator))
        ..write('E');
    }
    sb.write(lineEnd);
    return sb.toString();
  }

  /// Чтение PLU по номеру — «!0U%04dA\r\n» (весы ничего не меняют): так проверяется связь.
  static String buildReadPluCommand(int pluNumber) => '!0U${digits(pluNumber, 4)}A$lineEnd';

  /// Имя для весов Dahua: замена букв, CP1251, не больше [maxNameChars] байт.
  static Uint8List nameBytes(String? name) {
    final text = RongtaNameCodec.replaceUnsupportedLetters((name ?? '').trim());
    final bytes = cp1251Encode(text);
    return bytes.length > maxNameChars ? Uint8List.sublistView(bytes, 0, maxNameChars) : bytes;
  }

  /// Каждый байт CP1251 — три десятичные цифры; в конце «000», если [terminator].
  static String encodeName(String? name, [bool terminator = true]) {
    final sb = StringBuffer();
    for (final b in nameBytes(name)) {
      sb.write(b.toString().padLeft(3, '0'));
    }
    if (terminator) sb.write('000');
    return sb.toString();
  }

  // ------------------------------------------------------------------ ответы весов

  /// Ищет в принятом конец ответа. Возвращает длину ответа вместе с маркером или -1.
  static int findReplyEnd(List<int> received) {
    for (var i = 0; i + 2 < received.length; i++) {
      if (received[i] == 0x0D && received[i + 1] == 0x0A && received[i + 2] == 0x03) return i + 3;
      if (received[i] == 0x0D && received[i + 1] == 0x0D && received[i + 2] == 0x0A) return i + 3;
    }
    return -1;
  }

  /// Разбор полного ответа так же, как datatransters.dll (0x1000c630).
  static DahuaTmReplyKind classifyReply(String reply) {
    if (!reply.contains('\r\n\u0003') && !reply.contains('\r\r\n')) return DahuaTmReplyKind.incomplete;
    var end = reply.length;
    while (end > 0 && reply.codeUnitAt(end - 1) < 0x20) {
      end--;
    }
    final trimmed = reply.substring(0, end);
    if (trimmed.length < 5) return DahuaTmReplyKind.tooShort;
    final second = trimmed[1];
    if ((second == 'e' || second == 'j') && trimmed.indexOf('ac') == 6) return DahuaTmReplyKind.endOfData;
    return DahuaTmReplyKind.ack;
  }

  /// Для журнала: управляющие байты видно как \r \n \x03.
  static String visible(String text) {
    final sb = StringBuffer();
    for (final unit in text.codeUnits) {
      if (unit == 0x0D) {
        sb.write(r'\r');
      } else if (unit == 0x0A) {
        sb.write(r'\n');
      } else if (unit < 0x20 || unit == 0x7F) {
        sb.write('\\x${unit.toRadixString(16).padLeft(2, '0')}');
      } else {
        sb.writeCharCode(unit);
      }
    }
    return sb.toString();
  }
}

// ---------------------------------------------------------------------- транспорт

enum DahuaTmError { none, badAddress, connectFailed, noReply, connectionLost, sendFailed, cancelled }

class DahuaTmCheckResult {
  final bool connected;
  final bool replied;
  final String replyText;
  final int connectMs;
  final DahuaTmError error;
  final String detail;
  const DahuaTmCheckResult({required this.connected, required this.replied, this.replyText = '', this.connectMs = 0, this.error = DahuaTmError.none, this.detail = ''});

  bool get ok => connected && replied && error == DahuaTmError.none;
}

/// Итог выгрузки. Строки идут по порядку и останавливаются на первой неудаче, поэтому подтверждённые — это первые [confirmed] строк.
class DahuaTmUploadResult {
  final int total;

  /// Сколько первых строк весы подтвердили (полный ответ или ответ без маркера конца).
  int confirmed = 0;

  /// Из них — ответ был без маркера конца (модель ответа неточна; смотрите журнал).
  int unframedReplies = 0;
  int retries = 0;
  DahuaTmError error = DahuaTmError.none;

  /// PLU, на котором остановились (0 — нет).
  int failedPlu = 0;
  String detail = '';
  DahuaTmUploadResult(this.total);

  bool get ok => error == DahuaTmError.none && confirmed >= total;
}

/// Подключение для обмена: TCP + накопленные байты ответа.
class _Conn {
  final Socket socket;
  final List<int> pending = [];
  bool closed = false;
  Completer<void>? _wake;

  _Conn(this.socket) {
    socket.listen(
      (data) {
        pending.addAll(data);
        _poke();
      },
      onError: (Object _) {
        closed = true;
        _poke();
      },
      onDone: () {
        closed = true;
        _poke();
      },
      cancelOnError: true,
    );
  }

  void _poke() {
    final w = _wake;
    if (w != null && !w.isCompleted) w.complete();
  }

  /// true — что-то пришло или соединение закрылось; false — тишина за [t].
  Future<bool> waitChange(Duration t) async {
    if (closed) return true;
    final c = Completer<void>();
    _wake = c;
    try {
      await c.future.timeout(t);
      return true;
    } on TimeoutException {
      return false;
    } finally {
      if (identical(_wake, c)) _wake = null;
    }
  }

  void dispose() {
    try {
      socket.destroy();
    } catch (_) {}
  }
}

enum _ReadOutcome { reply, unframed, timeout, closed }

/// Драйвер весов Dahua TM по сети (порт 4001): строка → ответ → следующая строка, ожидание 2500 мс и 4 повтора, как у их DLL.
class DahuaTmScaleService {
  final String host;
  final int port;
  final int replyTimeoutMs;
  final int retries;
  final int connectTimeoutMs;
  final DahuaTmNameCodec nameCodec;

  /// Для тестов: как открыть TCP (по умолчанию — Socket.connect).
  final Future<Socket> Function(String host, int port, Duration timeout)? connector;

  /// Пауза между попытками подключения (в тестах 0).
  final Duration connectPause;

  DahuaTmScaleService(
    this.host, {
    this.port = DahuaTmProtocol.defaultPort,
    this.replyTimeoutMs = DahuaTmProtocol.defaultReplyTimeoutMs,
    int retries = DahuaTmProtocol.defaultRetries,
    int connectTimeoutMs = 3000,
    this.nameCodec = DahuaTmNameCodec.dahua,
    this.connector,
    this.connectPause = const Duration(milliseconds: 700),
  }) : retries = retries.clamp(0, 10),
       connectTimeoutMs = connectTimeoutMs < 500 ? 500 : connectTimeoutMs;

  /// null — адрес не IP.
  static DahuaTmScaleService? tryCreate(String? host, {int port = DahuaTmProtocol.defaultPort, DahuaTmNameCodec codec = DahuaTmNameCodec.dahua}) {
    final h = (host ?? '').trim();
    if (InternetAddress.tryParse(h) == null) return null;
    return DahuaTmScaleService(h, port: port > 0 && port <= 65535 ? port : DahuaTmProtocol.defaultPort, nameCodec: codec);
  }

  void _log(String dir, String text) => ScaleExchangeLog.add(host, port, dir, text);

  /// 2026-09-30 (касса): весы Rongta на Wi-Fi после простоя отвечают не с первого раза — три попытки подключения с паузой 0,7 с.
  static const _connectAttempts = 3;

  Future<(_Conn?, int, String)> _connect(ScaleCancel? cancel) async {
    final watch = Stopwatch()..start();
    var detail = '';
    for (var attempt = 1; attempt <= _connectAttempts; attempt++) {
      if (cancel?.isCancelled ?? false) return (null, watch.elapsedMilliseconds, 'cancelled');
      final (c, d) = await _connectOnce();
      if (c != null) return (c, watch.elapsedMilliseconds, '');
      detail = d;
      if (attempt < _connectAttempts && connectPause > Duration.zero) await Future<void>.delayed(connectPause);
    }
    return (null, watch.elapsedMilliseconds, detail);
  }

  Future<(_Conn?, String)> _connectOnce() async {
    final watch = Stopwatch()..start();
    try {
      final timeout = Duration(milliseconds: connectTimeoutMs);
      final socket = await (connector ?? _defaultConnect)(host, port, timeout);
      socket.setOption(SocketOption.tcpNoDelay, true);
      _log('--', 'подключено за ${watch.elapsedMilliseconds} мс');
      return (_Conn(socket), '');
    } on TimeoutException {
      _log('--', 'нет подключения за $connectTimeoutMs мс');
      return (null, 'timeout $connectTimeoutMs ms');
    } on SocketException catch (e) {
      _log('--', 'нет подключения: ${e.osError?.message ?? e.message}');
      return (null, e.osError?.message ?? e.message);
    } catch (e) {
      _log('--', 'нет подключения: $e');
      return (null, '$e');
    }
  }

  static Future<Socket> _defaultConnect(String host, int port, Duration timeout) => Socket.connect(host, port, timeout: timeout);

  /// Ждёт один полный ответ (правила — [DahuaTmProtocol.classifyReply]). Короткие (< 5 знаков) пропускает, как их DLL. Байты без маркера конца
  /// к таймауту (или 400 мс тишины после перевода строки) — «unframed».
  Future<(_ReadOutcome, DahuaTmReplyKind)> _readReply(_Conn c, int timeoutMs, ScaleCancel? cancel) async {
    final watch = Stopwatch()..start();
    final quiet = Stopwatch()..start();
    var seen = c.pending.length;
    while (true) {
      final end = DahuaTmProtocol.findReplyEnd(c.pending);
      if (end > 0) {
        final bytes = c.pending.sublist(0, end);
        c.pending.removeRange(0, end);
        seen = c.pending.length;
        final text = latin1.decode(bytes, allowInvalid: true);
        _log('<<', DahuaTmProtocol.visible(text));
        final kind = DahuaTmProtocol.classifyReply(text);
        if (kind == DahuaTmReplyKind.tooShort) continue;
        return (_ReadOutcome.reply, kind);
      }
      if (cancel?.isCancelled ?? false) return (_ReadOutcome.timeout, DahuaTmReplyKind.incomplete);
      final left = timeoutMs - watch.elapsedMilliseconds;
      if (left <= 0) {
        if (c.pending.isNotEmpty) {
          _log('<<', '${DahuaTmProtocol.visible(latin1.decode(c.pending, allowInvalid: true))}   [без маркера конца ответа]');
          c.pending.clear();
          return (_ReadOutcome.unframed, DahuaTmReplyKind.incomplete);
        }
        return (_ReadOutcome.timeout, DahuaTmReplyKind.incomplete);
      }
      // Пришла строка с переводом строки, но без маркера их DLL: ждём ещё 400 мс тишины и принимаем её, чтобы при неточной модели ответа
      // не стоять по 2,5 с на каждой строке.
      final endsWithNewLine = c.pending.isNotEmpty && c.pending.last == 0x0A;
      var wait = endsWithNewLine ? (400 - quiet.elapsedMilliseconds) : left;
      if (wait > left) wait = left;
      if (wait <= 0) {
        _log('<<', '${DahuaTmProtocol.visible(latin1.decode(c.pending, allowInvalid: true))}   [без маркера конца ответа]');
        c.pending.clear();
        return (_ReadOutcome.unframed, DahuaTmReplyKind.incomplete);
      }
      if (wait > 250) wait = 250; // короткими кусками — чтобы «Остановить» срабатывало сразу
      final changed = await c.waitChange(Duration(milliseconds: wait));
      if (changed && c.pending.length == seen && c.closed) {
        return (_ReadOutcome.closed, DahuaTmReplyKind.incomplete);
      }
      if (c.pending.length != seen) {
        seen = c.pending.length;
        quiet
          ..reset()
          ..start();
      }
    }
  }

  Future<bool> _write(_Conn c, String text) async {
    try {
      c.socket.add(ascii.encode(text.replaceAll(RegExp(r'[^\x00-\x7F]'), '?')));
      await c.socket.flush();
      _log('>>', DahuaTmProtocol.visible(text));
      return true;
    } catch (e) {
      _log('--', 'ошибка записи: $e');
      return false;
    }
  }

  // ------------------------------------------------------------------ проверка связи

  /// TCP-подключение + чтение PLU №1 («!0U0001A») — только чтение, весы ничего не меняют.
  Future<DahuaTmCheckResult> testConnection({ScaleCancel? cancel}) async {
    _log('--', 'проверка связи');
    final (conn, ms, detail) = await _connect(cancel);
    if (conn == null) return DahuaTmCheckResult(connected: false, replied: false, connectMs: ms, error: DahuaTmError.connectFailed, detail: detail);
    try {
      if (!await _write(conn, DahuaTmProtocol.buildReadPluCommand(1))) {
        return DahuaTmCheckResult(connected: true, replied: false, connectMs: ms, error: DahuaTmError.sendFailed);
      }
      final (outcome, _) = await _readReply(conn, replyTimeoutMs, cancel);
      return switch (outcome) {
        _ReadOutcome.reply => DahuaTmCheckResult(connected: true, replied: true, connectMs: ms),
        _ReadOutcome.unframed => DahuaTmCheckResult(connected: true, replied: true, connectMs: ms, detail: 'unframed'),
        _ReadOutcome.closed => DahuaTmCheckResult(connected: true, replied: false, connectMs: ms, error: DahuaTmError.connectionLost),
        _ReadOutcome.timeout => DahuaTmCheckResult(connected: true, replied: false, connectMs: ms, error: DahuaTmError.noReply),
      };
    } finally {
      conn.dispose();
    }
  }

  // ------------------------------------------------------------------ выгрузка PLU

  /// Отправляет записи PLU по одной строке с ожиданием ответа. Записи должны пройти [DahuaTmProtocol.validate] (иначе ArgumentError до подключения).
  /// [onProgress] — после каждой подтверждённой строки: (сколько подтверждено, всего, PLU строки).
  Future<DahuaTmUploadResult> uploadPlus(
    List<DahuaTmPlu> plus,
    int priceDecimals, {
    void Function(int done, int total, int plu)? onProgress,
    ScaleCancel? cancel,
  }) async {
    final lines = [for (final p in plus) DahuaTmProtocol.buildPluCommand(p, priceDecimals, codec: nameCodec)];
    final result = DahuaTmUploadResult(lines.length);
    if (lines.isEmpty) return result;
    _log('--', 'выгрузка PLU: ${lines.length} шт., знаков цены $priceDecimals');
    final first = await _connect(cancel);
    _Conn? connection = first.$1;
    if (connection == null) {
      result.error = (cancel?.isCancelled ?? false) ? DahuaTmError.cancelled : DahuaTmError.connectFailed;
      result.detail = first.$3;
      return result;
    }
    try {
      var reconnected = false;
      for (var i = 0; i < lines.length; i++) {
        if (cancel?.isCancelled ?? false) {
          result.error = DahuaTmError.cancelled;
          _log('--', 'отменено');
          break;
        }
        var done = false;
        DahuaTmError? failure;
        for (var attempt = 0; attempt <= retries && !done && failure == null; attempt++) {
          if (cancel?.isCancelled ?? false) {
            failure = DahuaTmError.cancelled;
            break;
          }
          if (attempt > 0) result.retries++;
          if (!await _write(connection!, lines[i])) {
            // Соединение оборвалось — один раз переподключаемся (строка PLU идемпотентна).
            if (reconnected) {
              failure = DahuaTmError.sendFailed;
              break;
            }
            reconnected = true;
            connection.dispose();
            final (again, _, _) = await _connect(cancel);
            if (again == null) {
              connection = null;
              failure = DahuaTmError.connectionLost;
              break;
            }
            connection = again;
            continue;
          }
          final (outcome, _) = await _readReply(connection, replyTimeoutMs, cancel);
          switch (outcome) {
            case _ReadOutcome.reply:
              done = true;
            case _ReadOutcome.unframed:
              result.unframedReplies++;
              done = true;
            case _ReadOutcome.closed:
              if (reconnected) {
                failure = DahuaTmError.connectionLost;
                break;
              }
              reconnected = true;
              connection.dispose();
              final (again, _, _) = await _connect(cancel);
              if (again == null) {
                connection = null;
                failure = DahuaTmError.connectionLost;
                break;
              }
              connection = again;
            case _ReadOutcome.timeout:
              _log('--', 'нет ответа за $replyTimeoutMs мс (попытка ${attempt + 1})');
          }
        }
        if (!done) {
          result.error = failure ?? ((cancel?.isCancelled ?? false) ? DahuaTmError.cancelled : DahuaTmError.noReply);
          result.failedPlu = plus[i].pluNumber;
          break;
        }
        result.confirmed = i + 1;
        onProgress?.call(i + 1, lines.length, plus[i].pluNumber);
        if (connection == null) break;
      }
    } finally {
      connection?.dispose();
    }
    _log('--', 'итог: подтверждено ${result.confirmed} из ${result.total}, без маркера ${result.unframedReplies}, повторов ${result.retries}, ошибка ${result.error.name}');
    return result;
  }
}
