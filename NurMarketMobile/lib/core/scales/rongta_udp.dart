import 'dart:async';
import 'dart:collection';
import 'dart:io';
import 'dart:typed_data';

import 'dahua_tm.dart';
import 'rongta_name_codec.dart';
import 'scale_log.dart';
import 'scale_price_limits.dart';

/// 2026-12-13 (режим кассы для терминалов, пакет Г): «родной» сетевой протокол весов Rongta RLS — перенос из кассы ПК БАЙТ В БАЙТ
/// (`RongtaUdpProtocol.cs`, `RongtaUdpScaleService.cs`). Тот, которым программа RLS1000 V1.129 пишет товары; на весах владельца проверен 13.11.2026
/// (тип 07: этикетка 5,165 кг на 1074,32 сом напечатала 2000011051655, касса отсканировала верно). Формат не «улучшать».
///
/// • Связь — UDP, порт весов 5001. Пакет всегда 261 байт: команда (1) + параметр (2, младший байт первым) + данные (256) + сумма (2) —
///   сумма всех 259 байт до неё, младший байт первым. Ответ весов: первый байт 0x02 — принято, 0x55 — отказ.
/// • 0E/0001 — «подключиться»: номер весов (4 байта) + дата и время телефона (BCD гг мм дд чч мм сс). 0E/0002 — «отключиться».
///   Номер весов = IPv4 как число, последние 8 десятичных цифр в BCD, младшая пара первой (127.0.0.1 → 33 64 70 30).
/// • 0B/0000 — «обновить PLU»: до 4 карточек по 64 байта; весы ищут карточку по LF-коду.
/// Карточка: 0–35 имя · 36–38 LF (BCD) · 39 таблица скидок · 40 счёт · 41 отдел (BCD) · 42 ТИП ШТРИХКОДА (двоичный, 7 → 0x07) · 43–46 цена (BCD 8) ·
/// 47 единица (младшие 4 бита) · 48–49 срок годности (дни, младший первым) · 50 сообщение 1 · 51 сообщение 2 · 52–54 тара (BCD 6, граммы) ·
/// 55 тип упаковки (биты 6–7) + допуск % (биты 0–5) · 56–58 вес упаковки (BCD 6) · 59–63 код (BCD 10).
/// Шлёт ТОЛЬКО «подключиться», «обновить PLU» и «отключиться»: очистку памяти, этикетки, шрифты, системные параметры и горячие клавиши — никогда.

/// Одна карточка товара в «родном» формате весов Rongta RLS (64 байта).
class RongtaUdpPlu {
  final Uint8List nameBytes;

  /// LF-код (6 цифр) — по нему весы находят карточку.
  final int lfCode;

  /// Код товара (до 10 цифр) — его весы печатают в штрихкоде.
  final int code;

  /// Отдел (DD) — первые цифры штрихкода у типов 00–09.
  final int department;

  /// Тип штрихкода 0–99 (Appendix II руководства RLS1000).
  final int barcodeType;

  /// Цена в целых единицах весов (сом × 10^знаков), до 8 цифр.
  final int priceUnits;

  /// 4 — кг (весовой), 9 — шт.
  final int weightUnit;
  final int unitHighNibble;
  final int shelfLifeDays;
  final int message1, message2;
  final int tareGrams;
  final int packType;
  final int packErrorPercent;
  final int packWeightGrams;
  final int rebate;
  final int account;

  RongtaUdpPlu({
    Uint8List? nameBytes,
    this.lfCode = 0,
    this.code = 0,
    this.department = 0,
    this.barcodeType = 0,
    this.priceUnits = 0,
    this.weightUnit = RongtaUdpProtocol.unitKg,
    this.unitHighNibble = 0,
    this.shelfLifeDays = 0,
    this.message1 = 0,
    this.message2 = 0,
    this.tareGrams = 0,
    this.packType = 0,
    this.packErrorPercent = 0,
    this.packWeightGrams = 0,
    this.rebate = 0,
    this.account = 0,
  }) : nameBytes = nameBytes ?? Uint8List(0);
}

enum RongtaReplyKind { none, ack, nak, data }

class RongtaUdpProtocol {
  RongtaUdpProtocol._();

  static const defaultPort = 5001;
  static const packetLength = 261;
  static const dataLength = 256;
  static const recordLength = 64;
  static const recordsPerPacket = dataLength ~/ recordLength;
  static const nameLength = 36;

  static const cmdControl = 0x0E;
  static const cmdUpdatePlu = 0x0B;
  static const controlConnect = 0x0001;
  static const controlDisconnect = 0x0002;

  static const replyAck = 0x02;
  static const replyNak = 0x55;

  static const unitKg = 4;
  static const unitPiece = 9;

  static const maxPriceUnits = 99999999;

  /// Тип штрихкода, который касса пишет по умолчанию (проверено на RLS1000 владельца 13.11.2026): «DD IIIII WW.WWW C» — отдел, код 5 цифр, вес в граммах.
  static const recommendedBarcodeType = 7;

  /// Пакет 261 байт: команда, параметр (LE), данные (дополняются нулями), сумма (LE).
  static Uint8List buildPacket(int command, int parameter, List<int> data) {
    if (data.length > dataLength) throw ArgumentError('data > 256');
    final packet = Uint8List(packetLength);
    packet[0] = command;
    packet[1] = parameter & 0xFF;
    packet[2] = (parameter >> 8) & 0xFF;
    packet.setRange(3, 3 + data.length, data);
    var sum = 0;
    for (var i = 0; i < packetLength - 2; i++) {
      sum += packet[i];
    }
    packet[packetLength - 2] = sum & 0xFF;
    packet[packetLength - 1] = (sum >> 8) & 0xFF;
    return packet;
  }

  static bool checksumOk(List<int> packet) {
    if (packet.length != packetLength) return false;
    var sum = 0;
    for (var i = 0; i < packetLength - 2; i++) {
      sum += packet[i];
    }
    return packet[packetLength - 2] == (sum & 0xFF) && packet[packetLength - 1] == ((sum >> 8) & 0xFF);
  }

  /// Номер весов из IP (как RLS1000: число адреса, последние 8 цифр, BCD, младшая пара первой).
  static Uint8List scaleId(InternetAddress address) {
    if (address.type != InternetAddressType.IPv4) throw ArgumentError('IPv4 only');
    final b = address.rawAddress;
    final number = (b[0] << 24) | (b[1] << 16) | (b[2] << 8) | b[3];
    final digits = (number % 100000000).toString().padLeft(8, '0');
    return Uint8List.fromList([_bcdText(digits.substring(6, 8)), _bcdText(digits.substring(4, 6)), _bcdText(digits.substring(2, 4)), _bcdText(digits.substring(0, 2))]);
  }

  /// 0E/0001 «подключиться» — с датой и временем (так делает RLS1000 при каждом подключении).
  static Uint8List buildConnect(InternetAddress scale, DateTime now) {
    final data = Uint8List(10);
    data.setRange(0, 4, scaleId(scale));
    data[4] = _bcd(now.year % 100);
    data[5] = _bcd(now.month);
    data[6] = _bcd(now.day);
    data[7] = _bcd(now.hour);
    data[8] = _bcd(now.minute);
    data[9] = _bcd(now.second);
    return buildPacket(cmdControl, controlConnect, data);
  }

  /// 0E/0002 «отключиться».
  static Uint8List buildDisconnect(InternetAddress scale) => buildPacket(cmdControl, controlDisconnect, scaleId(scale));

  /// Карточка 64 байта (раскладка — в описании выше).
  static Uint8List buildRecord(RongtaUdpPlu plu) {
    if (plu.lfCode < 0 || plu.lfCode > 999999) throw RangeError('LF 0..999999');
    if (plu.code < 0 || plu.code > 9999999999) throw RangeError('Code 0..9999999999');
    if (plu.priceUnits < 0 || plu.priceUnits > maxPriceUnits) throw RangeError('Price 0..99999999');
    final r = Uint8List(recordLength);
    final name = plu.nameBytes.length > nameLength ? plu.nameBytes.sublist(0, nameLength) : plu.nameBytes;
    r.fillRange(0, nameLength, 0x20);
    r.setRange(0, name.length, name);
    _putBcd(r, 36, plu.lfCode, 6);
    r[39] = plu.rebate.clamp(0, 255);
    r[40] = plu.account.clamp(0, 255);
    _putBcd(r, 41, plu.department.clamp(0, 99), 2);
    r[42] = plu.barcodeType.clamp(0, 99);
    _putBcd(r, 43, plu.priceUnits, 8);
    r[47] = (plu.unitHighNibble.clamp(0, 15) << 4) | plu.weightUnit.clamp(0, 15);
    final shelf = plu.shelfLifeDays.clamp(0, 65535);
    r[48] = shelf & 0xFF;
    r[49] = shelf >> 8;
    r[50] = plu.message1.clamp(0, 255);
    r[51] = plu.message2.clamp(0, 255);
    _putBcd(r, 52, plu.tareGrams.clamp(0, 999999), 6);
    r[55] = (plu.packType.clamp(0, 3) << 6) | plu.packErrorPercent.clamp(0, 63);
    _putBcd(r, 56, plu.packWeightGrams.clamp(0, 999999), 6);
    _putBcd(r, 59, plu.code, 10);
    return r;
  }

  /// 0B/0000 «обновить PLU»: по 4 карточки в пакете (пустые места — нули, как у RLS1000).
  static List<Uint8List> buildUpdatePackets(Iterable<RongtaUdpPlu> plus) {
    final packets = <Uint8List>[];
    var data = Uint8List(dataLength);
    var slot = 0;
    for (final plu in plus) {
      data.setRange(slot * recordLength, (slot + 1) * recordLength, buildRecord(plu));
      if (++slot == recordsPerPacket) {
        packets.add(buildPacket(cmdUpdatePlu, 0, data));
        data = Uint8List(dataLength);
        slot = 0;
      }
    }
    if (slot > 0) packets.add(buildPacket(cmdUpdatePlu, 0, data));
    return packets;
  }

  /// Карточка из записи «!0V» кассы: LF = номер PLU (ячейка), Code = «код в ШК», отдел = префикс, цена — по «Price point» весов.
  /// 2026-11-13 (касса): в карточке имя — обычный Windows-1251 (пары «!0V» печатались мусором).
  static RongtaUdpPlu fromDahua(DahuaTmPlu plu, int priceDecimals, int barcodeType) => RongtaUdpPlu(
    nameBytes: RongtaNameCodec.encodeCardBytes(plu.name, nameLength),
    lfCode: plu.pluNumber,
    code: plu.productCode,
    department: plu.barcodePrefix,
    barcodeType: barcodeType,
    priceUnits: DahuaTmProtocol.scalePrice(plu.price, priceDecimals),
    weightUnit: plu.weighMode == DahuaTmWeighMode.piece ? unitPiece : unitKg,
    shelfLifeDays: plu.shelfLifeDays,
    tareGrams: ScalePriceLimits.scaleDecimal(plu.tareKg, 3), // кг → граммы, округление от нуля (как Math.Round(TareKg × 1000))
  );

  static RongtaReplyKind classify(List<int> reply) => reply.isEmpty
      ? RongtaReplyKind.none
      : reply[0] == replyAck
      ? RongtaReplyKind.ack
      : reply[0] == replyNak
      ? RongtaReplyKind.nak
      : RongtaReplyKind.data;

  /// Для журнала: «0e 01 00 33 … [00×246] f2 01» — длинные серии нулей сжаты.
  static String hex(List<int> bytes) {
    final parts = <String>[];
    var i = 0;
    while (i < bytes.length) {
      var j = i;
      while (j < bytes.length && bytes[j] == 0) {
        j++;
      }
      if (j - i >= 8) {
        parts.add('[00×${j - i}]');
        i = j;
        continue;
      }
      parts.add(bytes[i].toRadixString(16).padLeft(2, '0'));
      i++;
    }
    return parts.join(' ');
  }

  static int _bcd(int value) => (((value ~/ 10) % 10) << 4) | (value % 10);

  static int _bcdText(String two) => ((two.codeUnitAt(0) - 48) << 4) | (two.codeUnitAt(1) - 48);

  static void _putBcd(Uint8List target, int offset, int value, int digits) {
    var text = (value < 0 ? 0 : value).toString();
    text = text.length > digits ? text.substring(text.length - digits) : text.padLeft(digits, '0');
    for (var i = 0; i < digits ~/ 2; i++) {
      target[offset + i] = _bcdText(text.substring(i * 2, i * 2 + 2));
    }
  }
}

// ---------------------------------------------------------------------- транспорт

enum RongtaUdpError { none, badAddress, noReply, rejected, sendFailed, cancelled }

class RongtaUdpResult {
  final RongtaUdpError error;

  /// Пакетов «обновить PLU», которые весы подтвердили.
  final int packets;

  /// Карточек, подтверждённых весами (по четыре на пакет; последний пакет мог быть неполным).
  final int records;
  final String detail;
  const RongtaUdpResult(this.error, this.packets, this.records, this.detail);
  bool get ok => error == RongtaUdpError.none;
}

/// Принятые датаграммы (ждём ответ весов).
class _Udp {
  final RawDatagramSocket socket;
  final Queue<Datagram> queue = Queue<Datagram>();
  Completer<void>? _wake;

  _Udp(this.socket) {
    socket.listen(
      (event) {
        if (event == RawSocketEvent.read) {
          Datagram? d;
          while ((d = socket.receive()) != null) {
            queue.add(d!);
          }
          final w = _wake;
          if (w != null && !w.isCompleted) w.complete();
        }
      },
      onError: (Object _) {},
      cancelOnError: false,
    );
  }

  void drain() => queue.clear();

  /// Следующая датаграмма или null за [t] (тишина).
  Future<Datagram?> next(Duration t) async {
    if (queue.isEmpty) {
      final c = Completer<void>();
      _wake = c;
      try {
        await c.future.timeout(t);
      } on TimeoutException {
        return null;
      } finally {
        if (identical(_wake, c)) _wake = null;
      }
    }
    return queue.isEmpty ? null : queue.removeFirst();
  }

  void close() {
    try {
      socket.close();
    } catch (_) {}
  }
}

/// Транспорт «родного» протокола Rongta: UDP на порт 5001 весов, пакет → ответ (0x02 / 0x55), при тишине — повтор (как RLS1000: около секунды,
/// несколько повторов). Повтор безопасен: «обновить PLU» перезаписывает карточку по LF-коду.
class RongtaUdpScaleService {
  final InternetAddress address;
  final int port;
  final int replyTimeoutMs;
  final int retries;

  RongtaUdpScaleService(this.address, {int port = RongtaUdpProtocol.defaultPort, int replyTimeoutMs = 1500, int retries = 3})
    : port = port > 0 && port <= 65535 ? port : RongtaUdpProtocol.defaultPort,
      replyTimeoutMs = replyTimeoutMs < 200 ? 200 : replyTimeoutMs,
      retries = retries.clamp(0, 10);

  /// null — адрес не IPv4.
  static RongtaUdpScaleService? tryCreate(String? host, {int port = RongtaUdpProtocol.defaultPort}) {
    final a = InternetAddress.tryParse((host ?? '').trim());
    if (a == null || a.type != InternetAddressType.IPv4) return null;
    return RongtaUdpScaleService(a, port: port);
  }

  String get host => address.address;

  void _log(String dir, String text) => ScaleExchangeLog.add(host, port, dir, text);

  /// Подключиться и отключиться (как «Проверка порта» RLS1000): с пакетом подключения уходят дата и время телефона.
  Future<RongtaUdpResult> connectOnly(DateTime now, {ScaleCancel? cancel}) async {
    _Udp udp;
    try {
      udp = _Udp(await RawDatagramSocket.bind(InternetAddress.anyIPv4, 0));
    } catch (e) {
      _log('ERR', '$e');
      return const RongtaUdpResult(RongtaUdpError.sendFailed, 0, 0, 'bind');
    }
    try {
      final connect = await _exchange(udp, RongtaUdpProtocol.buildConnect(address, now), cancel);
      if (connect != RongtaUdpError.none) return RongtaUdpResult(connect, 0, 0, 'connect');
      final disconnect = await _exchange(udp, RongtaUdpProtocol.buildDisconnect(address), null);
      return RongtaUdpResult(disconnect, 2, 0, disconnect == RongtaUdpError.none ? '' : 'disconnect');
    } finally {
      udp.close();
    }
  }

  /// Подключиться → карточки командой «обновить PLU» (по 4 в пакете) → отключиться.
  /// [onPacket] — после каждого подтверждённого пакета: (пакетов подтверждено, пакетов всего).
  Future<RongtaUdpResult> updatePlus(List<RongtaUdpPlu> plus, DateTime now, {void Function(int done, int total)? onPacket, ScaleCancel? cancel}) async {
    if (plus.isEmpty) return const RongtaUdpResult(RongtaUdpError.none, 0, 0, '');
    final packets = RongtaUdpProtocol.buildUpdatePackets(plus);
    _Udp udp;
    try {
      udp = _Udp(await RawDatagramSocket.bind(InternetAddress.anyIPv4, 0));
    } catch (e) {
      _log('ERR', '$e');
      return const RongtaUdpResult(RongtaUdpError.sendFailed, 0, 0, 'bind');
    }
    try {
      var error = await _exchange(udp, RongtaUdpProtocol.buildConnect(address, now), cancel);
      if (error != RongtaUdpError.none) return RongtaUdpResult(error, 0, 0, 'connect');
      var sent = 0;
      for (final packet in packets) {
        error = await _exchange(udp, packet, cancel);
        if (error != RongtaUdpError.none) break;
        sent++;
        onPacket?.call(sent, packets.length);
      }
      // Отключаемся и после ошибки — весы не должны остаться «на связи с телефоном».
      final disconnect = await _exchange(udp, RongtaUdpProtocol.buildDisconnect(address), null);
      final records = sent * RongtaUdpProtocol.recordsPerPacket < plus.length ? sent * RongtaUdpProtocol.recordsPerPacket : plus.length;
      if (error == RongtaUdpError.none && disconnect != RongtaUdpError.none) return RongtaUdpResult(disconnect, sent, records, 'disconnect');
      return RongtaUdpResult(error, sent, records, error == RongtaUdpError.none ? '' : 'packet ${sent + 1}/${packets.length}');
    } finally {
      udp.close();
    }
  }

  /// Пакет → ответ. Тишина — повтор того же пакета; 0x55 — отказ весов.
  Future<RongtaUdpError> _exchange(_Udp udp, Uint8List packet, ScaleCancel? cancel) async {
    udp.drain(); // запоздалый ответ на прошлый пакет не должен сойти за подтверждение этого
    for (var attempt = 0; attempt <= retries; attempt++) {
      if (cancel?.isCancelled ?? false) return RongtaUdpError.cancelled;
      try {
        _log(attempt == 0 ? 'TX' : 'TX(повтор $attempt)', RongtaUdpProtocol.hex(packet));
        udp.socket.send(packet, address, port);
      } catch (e) {
        _log('ERR', '$e');
        return RongtaUdpError.sendFailed;
      }
      final watch = Stopwatch()..start();
      while (true) {
        final left = replyTimeoutMs - watch.elapsedMilliseconds;
        if (left <= 0) {
          _log('RX', '— тишина');
          break; // повтор
        }
        if (cancel?.isCancelled ?? false) return RongtaUdpError.cancelled;
        final slice = left > 250 ? 250 : left; // короткими кусками — чтобы «Остановить» срабатывало сразу
        final reply = await udp.next(Duration(milliseconds: slice));
        if (reply == null) continue;
        if (reply.address != address) continue; // чужой пакет
        _log('RX', RongtaUdpProtocol.hex(reply.data));
        switch (RongtaUdpProtocol.classify(reply.data)) {
          case RongtaReplyKind.ack:
            return RongtaUdpError.none;
          case RongtaReplyKind.nak:
            return RongtaUdpError.rejected;
          default:
            continue; // не подтверждение — ждём дальше
        }
      }
    }
    return RongtaUdpError.noReply;
  }
}
