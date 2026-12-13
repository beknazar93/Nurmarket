import 'dart:async';
import 'dart:io';
import 'dart:typed_data';

import 'scale_log.dart';
import 'scale_price_limits.dart';

// 2026-12-13 (весы всех марок кассы ПК, «CAS»): порт CasProtocol.cs, CasBarcodeFormat.cs и CasScaleService.cs кассы ПК БАЙТ В БАЙТ (эталоны — test/fixtures/scales_cas_golden.json,
// сняты самим кодом кассы). Протокол — «CL5000J Communication Protocol» (CAS, 2007), как в кассе ПК: на живых весах CAS НЕ ПРОВЕРЕН. Пишутся ТОЛЬКО карточки PLU
// («WL», по одной) и читается состояние («RN»). Стирание PLU/памяти, форматы штрихкода/этикеток, отделы на весах — никогда.

/// Что не так в записи PLU весов CAS.
enum CasPluProblem { none, badPluNumber, badItemCode, badDepartment, priceDoesNotFit, badBarcodeNumber }

/// Одна карточка PLU для CAS CL5000J/CL3000 (структура 147 байт).
class CasPlu {
  /// Отдел 1…99.
  final int department;

  /// Номер PLU 1…999999.
  final int pluNumber;

  /// Код товара в штрихкоде, 0…999999.
  final int itemCode;
  final String name;
  final bool weighed;

  /// Цена в наименьших единицах весов (при двух знаках 125,50 → 12550).
  final int unitPriceUnits;

  /// Номер формата штрихкода на весах (0 — как настроено на весах).
  final int barcodeNumber;

  /// Номер формата этикетки на весах (0 — по умолчанию).
  final int labelNumber;
  const CasPlu({this.department = 1, required this.pluNumber, this.itemCode = 0, this.name = '', this.weighed = true, this.unitPriceUnits = 0, this.barcodeNumber = 0, this.labelNumber = 0});
}

enum CasReplyKind { unknown, good, noGood, status }

class CasReply {
  final CasReplyKind kind;
  final String opcode;
  final int scaleId;
  final Uint8List data;
  final bool checksumOk;
  const CasReply(this.kind, this.opcode, this.scaleId, this.data, this.checksumOk);

  /// Для «N?»: последний байт данных — номер ошибки (89 — память PLU заполнена, 98 — PLU нет, 97 — неверная структура, 84 — ошибка кадра/суммы и др.).
  int get errorNumber => kind == CasReplyKind.noGood && data.isNotEmpty ? data.last : 0;
}

/// Состояние весов (30 байт ответа «WN»).
class CasScaleStatus {
  final int loadFlag;
  final bool stable;
  final int weightDecimalPoint;
  final int priceDecimalPoint;
  final int unitPrice;
  final int pluNumber;
  final int department;
  const CasScaleStatus(this.loadFlag, this.stable, this.weightDecimalPoint, this.priceDecimalPoint, this.unitPrice, this.pluNumber, this.department);
}

class CasProtocol {
  CasProtocol._();

  static const defaultPort = 20304;
  static const pluStructSize = 147;
  static const maxPluNumber = 999999;

  /// Цена в меню весов: «от 0 до 999999» в наименьших единицах (при двух знаках — 9999,99).
  static const maxPriceUnits = 999999;
  static const nameLength = 40;
  static const cr = 0x0D;

  /// Кадр: opcode — две буквы («WL», «RN»), address — «Scale ID» (от ПК — 0).
  static Uint8List buildPacket(String opcode, int address, List<int> data) {
    if (opcode.length != 2) throw ArgumentError('opcode — две буквы');
    if (data.length > 512) throw ArgumentError('данные кадра — не более 512 байт');
    final buf = <int>[opcode.codeUnitAt(0), opcode.codeUnitAt(1)];
    buf.addAll([address & 0xFF, (address >> 8) & 0xFF, (address >> 16) & 0xFF, (address >> 24) & 0xFF]);
    buf.add(0x2C); // ','
    buf.addAll([data.length & 0xFF, (data.length >> 8) & 0xFF]);
    buf.add(0x3A); // ':'
    buf.addAll(data);
    buf.add(0x3A);
    buf.add(checksum(buf.sublist(2)));
    buf.add(cr);
    return Uint8List.fromList(buf);
  }

  /// Сумма байтов по модулю 256 (от Address до второго ':').
  static int checksum(List<int> bytes) {
    var sum = 0;
    for (final b in bytes) {
      sum = (sum + b) & 0xFF;
    }
    return sum;
  }

  static Uint8List buildDownloadPlu(CasPlu plu) => buildPacket('WL', 0, buildPluStruct(plu));

  /// Чтение состояния («RN»): без данных, ничего не меняет — для «Проверить связь».
  static Uint8List buildReadStatus() => buildPacket('RN', 0, const []);

  static CasPluProblem validate(CasPlu plu) {
    if (plu.pluNumber < 1 || plu.pluNumber > maxPluNumber) return CasPluProblem.badPluNumber;
    if (plu.itemCode < 0 || plu.itemCode > 999999) return CasPluProblem.badItemCode;
    if (plu.department < 1 || plu.department > 99) return CasPluProblem.badDepartment;
    if (plu.barcodeNumber < 0 || plu.barcodeNumber > 99) return CasPluProblem.badBarcodeNumber;
    if (plu.unitPriceUnits < 0 || plu.unitPriceUnits > maxPriceUnits) return CasPluProblem.priceDoesNotFit;
    return CasPluProblem.none;
  }

  /// 147 байт структуры PLU (little-endian, смещения по документу). Остальные поля — 0.
  static Uint8List buildPluStruct(CasPlu plu) {
    final d = Uint8List(pluStructSize);
    _putU16(d, 0, plu.department);
    _putU32(d, 2, plu.pluNumber);
    d[6] = plu.weighed ? 1 : 3; // 1 — по весу, 3 — по количеству (в документе значения не расписаны — как в кассе ПК, НЕ ПРОВЕРЕНО)
    final (n1, n2) = splitName(plu.name);
    _putText(d, 7, nameLength, n1);
    _putText(d, 47, nameLength, n2);
    _putU16(d, 94, plu.labelNumber);
    _putU32(d, 105, plu.itemCode);
    _putU32(d, 113, plu.unitPriceUnits);
    _putU16(d, 126, plu.barcodeNumber);
    return d;
  }

  /// Разбирает один кадр (до CR включительно). null — это не кадр CAS.
  static CasReply? parseReply(List<int> frame) {
    if (frame.length < 13 || frame.last != cr || frame[6] != 0x2C || frame[9] != 0x3A) return null;
    final length = frame[7] | (frame[8] << 8);
    if (frame.length != 10 + length + 3 || frame[10 + length] != 0x3A) return null;
    final sumOk = checksum(frame.sublist(2, 2 + 8 + length + 1)) == frame[10 + length + 1];
    final kind = switch (frame[0]) {
      0x47 => CasReplyKind.good, // 'G'
      0x4E => CasReplyKind.noGood, // 'N'
      0x57 when frame[1] == 0x4E => CasReplyKind.status, // 'WN'
      _ => CasReplyKind.unknown,
    };
    final scaleId = frame[2] | (frame[3] << 8) | (frame[4] << 16) | (frame[5] << 24);
    return CasReply(kind, String.fromCharCodes([frame[0], frame[1]]), scaleId, Uint8List.fromList(frame.sublist(10, 10 + length)), sumOk);
  }

  static CasScaleStatus? parseStatus(List<int> data) {
    if (data.length < 30) return null;
    int u32(int o) => data[o] | (data[o + 1] << 8) | (data[o + 2] << 16) | (data[o + 3] << 24);
    return CasScaleStatus(data[0], data[1] == 1, data[5], data[6], u32(16), u32(24), data[28] | (data[29] << 8));
  }

  /// Делит название на две строки по 39 байт (слова не рвём, если есть пробел).
  static (String, String) splitName(String? name) {
    final text = _normalize(name);
    if (text.length <= nameLength - 1) return (text, '');
    var cut = text.lastIndexOf(' ', nameLength - 1);
    if (cut < nameLength ~/ 2) cut = nameLength - 1;
    final first = _trimEnd(text.substring(0, cut));
    var second = _trimStart(text.substring(cut));
    if (second.length > nameLength - 1) second = _trimEnd(second.substring(0, nameLength - 1));
    return (first, second);
  }

  static String _trimEnd(String s) => s.replaceFirst(RegExp(r'\s+$'), '');
  static String _trimStart(String s) => s.replaceFirst(RegExp(r'^\s+'), '');

  static const _map = {
    'ү': 'у', 'Ү': 'У', 'ө': 'о', 'Ө': 'О', 'ң': 'н', 'Ң': 'Н', 'ў': 'у', 'Ў': 'У', 'қ': 'к', 'Қ': 'К', 'ғ': 'г', 'Ғ': 'Г', 'ҳ': 'х', 'Ҳ': 'Х', //
    'ұ': 'у', 'Ұ': 'У', 'һ': 'х', 'Һ': 'Х', 'і': 'и', 'І': 'И', 'ә': 'а', 'Ә': 'А',
  };

  static String _normalize(String? name) {
    if (name == null || name.trim().isEmpty) return '';
    final sb = StringBuffer();
    for (final ch in name.trim().split('')) {
      sb.write(_map[ch] ?? ch);
    }
    return sb.toString();
  }

  /// Символ → байт cp1251 (ASCII как есть, А–я, Ё/ё и несколько знаков; остальное — «?») — как CasProtocol.Cp1251 кассы ПК.
  static int cp1251(int ch) {
    if (ch < 0x80) return ch < 0x20 ? 0x20 : ch;
    if (ch >= 0x410 && ch <= 0x44F) return ch - 0x410 + 0xC0;
    return switch (ch) {
      0x401 => 0xA8, // Ё
      0x451 => 0xB8, // ё
      0x2116 => 0xB9, // №
      0xAB => 0xAB,
      0xBB => 0xBB,
      0x2013 => 0x96,
      0x2014 => 0x97,
      0xB0 => 0xB0,
      _ => 0x3F,
    };
  }

  static void _putText(Uint8List d, int offset, int size, String text) {
    final units = text.codeUnits;
    final n = units.length < size - 1 ? units.length : size - 1; // последний байт — 0 (C-строка)
    for (var i = 0; i < n; i++) {
      d[offset + i] = cp1251(units[i]);
    }
  }

  static void _putU16(Uint8List d, int o, int v) {
    d[o] = v & 0xFF;
    d[o + 1] = (v >> 8) & 0xFF;
  }

  static void _putU32(Uint8List d, int o, int v) {
    d[o] = v & 0xFF;
    d[o + 1] = (v >> 8) & 0xFF;
    d[o + 2] = (v >> 16) & 0xFF;
    d[o + 3] = (v >> 24) & 0xFF;
  }

  static String hex(List<int> bytes) => bytes.map((b) => b.toRadixString(16).padLeft(2, '0').toUpperCase()).join(' ');
}

/// Формат штрихкода этикетки CAS (задаётся НА ВЕСАХ строкой D/I/W/P/C) и пример — как CasBarcodeFormat.cs: касса формат на весы не пишет, а показывает, что задать.
class CasBarcodeFormat {
  CasBarcodeFormat._();

  /// «по весу» — W, «по сумме» — P; раскладка «code» (6+4) или «plu» (5+5).
  static String recommended(String? layout, bool byWeight) {
    final isCode = (layout ?? '').toLowerCase() == 'code';
    final value = byWeight ? 'W' : 'P';
    return isCode ? 'DDIIIIII${value * 4}C' : 'DDIIIII${value * 5}C';
  }

  /// Цена в наименьших единицах весов (125,50 при 2 знаках → 12550), округление «от нуля».
  static int toUnits(double price, int decimals) => ScalePriceLimits.scaleDecimal(price, decimals.clamp(0, 3));

  /// Сумма и её значение в наименьших единицах для примера этикетки: цена за кг × масса в граммах (десятичная арифметика, как decimal кассы ПК).
  static (double amount, int units) sampleAmount(double pricePerKg, int grams, int decimals) {
    final d = decimals.clamp(0, 3);
    if (pricePerKg.isNaN || pricePerKg.isInfinite || pricePerKg.abs() >= 1e12) return (0, 0);
    final neg = pricePerKg < 0;
    final scaled = BigInt.parse(pricePerKg.abs().toStringAsFixed(9).replaceAll('.', '')); // цена × 10^9
    // сумма × 10^(9+d) = цена×10^9 × граммы × 10^d / 1000; округление к ближайшему «от нуля»
    final num = scaled * BigInt.from(grams) * BigInt.from(10).pow(d);
    final den = BigInt.from(1000) * BigInt.from(10).pow(9);
    var units = (num * BigInt.two + den) ~/ (den * BigInt.two);
    if (neg) units = -units;
    final u = units.toInt();
    return (u / BigInt.from(10).pow(d).toInt(), u);
  }

  static int codeDigits(String format) => 'I'.allMatches(format).length;
  static int valueDigits(String format) => 'W'.allMatches(format).length + 'P'.allMatches(format).length;

  /// Контрольная цифра EAN-13 по первым 12 цифрам.
  static String ean13Check(String first12) {
    var sum = 0;
    for (var i = 0; i < 12; i++) {
      sum += (first12.codeUnitAt(i) - 0x30) * (i % 2 == 0 ? 1 : 3);
    }
    return String.fromCharCode(0x30 + (10 - sum % 10) % 10);
  }

  /// Пример штрихкода: префикс + код + значение + контрольная. null — код или значение не помещаются в поля формата.
  static String? buildSample(String format, int prefix, int code, int value) {
    final codeD = codeDigits(format);
    final valueD = valueDigits(format);
    if (format.length != 13 || codeD == 0 || valueD == 0 || prefix < 0 || prefix > 99 || code < 0 || value < 0) return null;
    if (code >= _pow10(codeD) || value >= _pow10(valueD)) return null;
    final body = prefix.toString().padLeft(2, '0') + code.toString().padLeft(codeD, '0') + value.toString().padLeft(valueD, '0');
    return body.length == 12 ? body + ean13Check(body) : null;
  }

  static int _pow10(int digits) {
    var v = 1;
    for (var i = 0; i < digits; i++) {
      v *= 10;
    }
    return v;
  }
}

// ---------------------------------------------------------------------- транспорт

enum CasError { none, badAddress, connectFailed, noReply, rejected, connectionLost, sendFailed, cancelled }

class CasResult {
  final CasError error;
  final int sent;
  final int scaleErrorNumber;
  final String detail;
  const CasResult(this.error, this.sent, this.scaleErrorNumber, this.detail);
  bool get ok => error == CasError.none;
}

class CasStatusResult {
  final CasError error;
  final CasScaleStatus? status;
  final String detail;
  const CasStatusResult(this.error, this.status, this.detail);
  bool get ok => error == CasError.none;
}

class _CasLink {
  final Socket socket;
  final List<int> buffer = [];
  bool closed = false;
  Completer<void>? _wake;
  late final StreamSubscription<Uint8List> _sub;

  _CasLink(this.socket) {
    _sub = socket.listen(
      (d) {
        buffer.addAll(d);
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

  Future<void> wait(Duration slice) async {
    final w = _wake = Completer<void>();
    await Future.any([w.future, Future<void>.delayed(slice)]);
    _wake = null;
  }

  Future<void> close() async {
    try {
      await _sub.cancel();
    } catch (_) {}
    socket.destroy();
  }
}

/// Транспорт CAS: TCP (порт 20304), кадр → ответ «G…» (принято) / «N…» (отказ, последний байт данных — номер ошибки). Шлёт ТОЛЬКО «записать PLU» (WL) по одной карточке
/// и «прочитать состояние» (RN). Весь обмен — в журнал ScaleExchangeLog (hex). Повторно запись автоматически НЕ шлёт (как в кассе ПК).
class CasScaleService {
  final String host;
  final int port;
  final Duration replyTimeout;
  final Duration connectTimeout;

  /// Для тестов: как открыть TCP.
  final Future<Socket> Function(String host, int port, Duration timeout)? connector;

  CasScaleService(this.host, {int port = CasProtocol.defaultPort, Duration replyTimeout = const Duration(milliseconds: 3000), Duration connectTimeout = const Duration(milliseconds: 3000), this.connector})
    : port = port > 0 && port <= 65535 ? port : CasProtocol.defaultPort,
      replyTimeout = replyTimeout < const Duration(milliseconds: 300) ? const Duration(milliseconds: 300) : replyTimeout,
      connectTimeout = connectTimeout < const Duration(milliseconds: 300) ? const Duration(milliseconds: 300) : connectTimeout;

  /// null — пустой адрес.
  static CasScaleService? tryCreate(String? host, {int port = CasProtocol.defaultPort, Duration replyTimeout = const Duration(milliseconds: 3000), Duration connectTimeout = const Duration(milliseconds: 3000), Future<Socket> Function(String, int, Duration)? connector}) {
    final h = (host ?? '').trim();
    return h.isEmpty ? null : CasScaleService(h, port: port, replyTimeout: replyTimeout, connectTimeout: connectTimeout, connector: connector);
  }

  void _log(String dir, String text) => ScaleExchangeLog.add(host, port, dir, text);

  Future<(_CasLink?, CasError)> _connect(ScaleCancel? cancel) async {
    if (cancel?.isCancelled ?? false) return (null, CasError.cancelled);
    try {
      _log('--', 'подключение');
      final socket = await (connector ?? _defaultConnect)(host, port, connectTimeout);
      socket.setOption(SocketOption.tcpNoDelay, true);
      return (_CasLink(socket), CasError.none);
    } on TimeoutException {
      _log('ERR', 'тайм-аут подключения');
      return (null, CasError.connectFailed);
    } on SocketException catch (e) {
      _log('ERR', e.osError?.message ?? e.message);
      return (null, CasError.connectFailed);
    } catch (e) {
      _log('ERR', '$e');
      return (null, CasError.connectFailed);
    }
  }

  static Future<Socket> _defaultConnect(String host, int port, Duration timeout) => Socket.connect(host, port, timeout: timeout);

  /// «Проверить связь»: подключиться и прочитать состояние весов (RN). Ничего не записывает.
  Future<CasStatusResult> readStatus({ScaleCancel? cancel}) async {
    final (link, error) = await _connect(cancel);
    if (link == null) return CasStatusResult(error, null, 'connect');
    try {
      final (reply, err) = await _exchange(link, CasProtocol.buildReadStatus(), cancel);
      if (err != CasError.none) return CasStatusResult(err, null, 'status');
      if (reply == null || reply.kind != CasReplyKind.status) return CasStatusResult(CasError.rejected, null, reply?.opcode ?? '');
      // Некоторые весы (CL3000) отвечают нулями — связь всё равно есть.
      return CasStatusResult(CasError.none, CasProtocol.parseStatus(reply.data), '');
    } finally {
      await link.close();
    }
  }

  /// Записывает карточки по одной (WL), ждёт «G» на каждую. Останавливается на первой ошибке. [onAccepted] — индекс карточки СРАЗУ после ответа весов «принято».
  Future<CasResult> sendPlus(List<CasPlu> plus, {void Function(int index)? onAccepted, ScaleCancel? cancel}) async {
    if (plus.isEmpty) return const CasResult(CasError.none, 0, 0, '');
    final (link, error) = await _connect(cancel);
    if (link == null) return CasResult(error, 0, 0, 'connect');
    try {
      var sent = 0;
      for (final plu in plus) {
        final (reply, err) = await _exchange(link, CasProtocol.buildDownloadPlu(plu), cancel);
        if (err != CasError.none) return CasResult(err, sent, 0, 'PLU ${plu.pluNumber}');
        if (reply == null || reply.kind == CasReplyKind.unknown || (reply.kind == CasReplyKind.good && reply.opcode != 'GL')) {
          return CasResult(CasError.rejected, sent, 0, 'PLU ${plu.pluNumber}: ${reply?.opcode}');
        }
        if (reply.kind == CasReplyKind.noGood) return CasResult(CasError.rejected, sent, reply.errorNumber, 'PLU ${plu.pluNumber}');
        onAccepted?.call(sent);
        sent++;
      }
      return CasResult(CasError.none, sent, 0, '');
    } finally {
      await link.close();
    }
  }

  /// Кадр → ответ (до CR). Тишина дольше таймаута — noReply (повторять запись автоматически не будем).
  Future<(CasReply?, CasError)> _exchange(_CasLink link, Uint8List packet, ScaleCancel? cancel) async {
    if (cancel?.isCancelled ?? false) return (null, CasError.cancelled);
    try {
      _log('TX', CasProtocol.hex(packet));
      link.buffer.clear();
      link.socket.add(packet);
      await link.socket.flush();
    } catch (e) {
      _log('ERR', '$e');
      return (null, CasError.sendFailed);
    }
    final deadline = DateTime.now().add(replyTimeout);
    var scanned = 0;
    while (true) {
      // как в кассе ПК: читаем побайтно, на каждом CR пробуем разобрать накопленное
      for (; scanned < link.buffer.length; scanned++) {
        if (link.buffer[scanned] == CasProtocol.cr) {
          final reply = CasProtocol.parseReply(link.buffer.sublist(0, scanned + 1));
          if (reply != null) {
            _log('RX', CasProtocol.hex(link.buffer.sublist(0, scanned + 1)));
            if (!reply.checksumOk) _log('WARN', 'контрольная сумма ответа не сошлась');
            return (reply, CasError.none);
          }
        }
        if (scanned + 1 >= 1024) return (null, CasError.noReply);
      }
      if (cancel?.isCancelled ?? false) return (null, CasError.cancelled);
      if (link.closed) {
        _log('RX', '— весы закрыли соединение');
        return (null, CasError.connectionLost);
      }
      final left = deadline.difference(DateTime.now());
      if (left <= Duration.zero) {
        _log('RX', link.buffer.isEmpty ? '— тишина' : '— обрыв ответа: ${CasProtocol.hex(link.buffer)}');
        return (null, CasError.noReply);
      }
      await link.wait(left < const Duration(milliseconds: 200) ? left : const Duration(milliseconds: 200));
    }
  }
}
