import 'dart:async';
import 'dart:io';
import 'dart:typed_data';

import 'cp1251.dart';
import 'rongta_name_codec.dart' show RongtaTransliterator;
import 'scale_log.dart';
import 'scale_price_limits.dart';

/// 2026-12-13 (режим кассы для терминалов, пакет Г «Весы по сети», все марки): весы АО «МАССА-К» (серии R и SL) — перенос MassaKProtocol.cs и
/// MassaKScaleService.cs кассы ПК БАЙТ В БАЙТ. Протокол открытый (massa.ru → «Протоколы обмена»), кадр: F8 55 CE | длина тела (2, младший первым) |
/// команда | данные | CRC16 (2, младший первым). TCP-порт по умолчанию 5001.
/// НА НАСТОЯЩИХ ВЕСАХ НЕ ПРОВЕРЕНО (так же, как в кассе ПК): порядок байт чисел внутри записей файлов, биты BitMask, дополнение строк пробелами и кодировка
/// названия (Windows-1251) — догадки по таблицам протокола. Проверено только эталонами кассы ПК и «ловушкой-весами» на localhost.
/// Что уходит на весы: SET_WORK_MODE (0x91) и ОДИНОЧНЫЕ записи DFILE+100 (товар и PLU). Читается: серийный номер (0x90), состояние файлов (0x80), масса
/// (0xA0). Команды стирания файлов (RESET_FILES) и загрузка файлов целиком в этом коде не существуют намеренно: справочник весов не стирается никогда.

/// Одна запись товара для весов Масса-К серий R и SL (файл товаров, FileType 1).
class MassaKGoods {
  /// ID товара на весах, 1…99999999 (уникальный). Берётся номер PLU: повторная отправка того же товара ИЗМЕНЯЕТ запись, а не добавляет новую.
  final int id;

  /// Код товара (текст до 15 знаков, ASCII). Здесь = PLU цифрами.
  final String code;

  /// Цена за кг (или за штуку) в сомах; на весах — в тыйынах, 0…99999999.
  final double price;

  /// true — штучный (GoodsTypeID = 1), false — весовой (0).
  final bool piece;
  final String name;

  /// Состав (до 1500 знаков), пусто — не печатается.
  final String ingredients;

  /// Единица измерения, до 5 знаков (у штучных), пусто — не записывается.
  final String unit;

  /// Тара, г (0 — не записывается).
  final int tareGrams;

  /// Префикс штрихкода 0…99 (BarcodePrefix), 0 — не записывается (тогда его даёт шаблон этикетки весов).
  final int barcodePrefix;

  /// Срок годности в МИНУТАХ (ShelfLife), 0 — не записывается.
  final int shelfLifeMinutes;

  const MassaKGoods({
    required this.id,
    required this.code,
    required this.price,
    this.piece = false,
    required this.name,
    this.ingredients = '',
    this.unit = '',
    this.tareGrams = 0,
    this.barcodePrefix = 0,
    this.shelfLifeMinutes = 0,
  });
}

enum MassaKGoodsProblem { none, badId, badCode, badPrice, emptyName, badPrefix }

enum MassaKParseState { ok, needMore, badHeader, badCrc }

/// Один кадр обмена: команда и данные (без заголовка, длины и CRC).
class MassaKFrame {
  final int command;
  final Uint8List data;
  const MassaKFrame(this.command, this.data);
}

/// Результат разбора первого кадра в буфере: [consumed] — сколько байт отбросить (для needMore — 0).
class MassaKParse {
  final MassaKParseState state;
  final MassaKFrame? frame;
  final int consumed;
  const MassaKParse(this.state, this.frame, this.consumed);
}

class MassaKProtocol {
  MassaKProtocol._();

  /// TCP-порт по умолчанию («Подключение к компьютеру», п. 3.3).
  static const defaultPort = 5001;

  /// Файл передаётся частями не более 1024 байт.
  static const maxPartBytes = 1024;

  static const header0 = 0xF8;
  static const header1 = 0x55;
  static const header2 = 0xCE;

  // Команды ПК → весы и ответы (R: п. 3.x; SL: п. 4.x). Команды стирания файлов (0x81) здесь нет НАМЕРЕННО: она не отправляется никогда.
  static const cmdGetStatus = 0x80;
  static const cmdFileStatus = 0x40;
  static const cmdDfile = 0x82;
  static const cmdAckDfile = 0x42;
  static const cmdBadDfile = 0x43;
  static const cmdBadDfileSize = 0x44;
  static const cmdGetDeviceId = 0x90;
  static const cmdAckDeviceId = 0x50;
  static const cmdSetWorkMode = 0x91;
  static const cmdAckWorkMode = 0x51;
  static const cmdNackWorkMode = 0x54;
  static const cmdGetWeight = 0xA0;
  static const cmdAckWeight = 0x10;
  static const cmdNack = 0xF0;

  /// Режим работы в SET_WORK_MODE — «константа» 0x04.
  static const workModeExchange = 0x04;

  static const fileGoods = 1;
  static const filePlu = 5;

  /// «Для дозагрузки одной записи … FileType + 100» (п. 4.1 протокола).
  static const singleRecordOffset = 100;

  static const maxGoodsId = 99999999;
  static const maxPriceUnits = 99999999;
  static const maxCodeLength = 15;
  static const maxNameLength = 250;
  static const maxIngredientsLength = 1500;

  // ------------------------------------------------------------------ кадр и CRC

  /// CRC из приложения к протоколу (начальное значение 0, по байтам «команда + данные»).
  static int crc16(List<int> data) {
    var crc = 0;
    for (final b in data) {
      var accumulator = 0;
      var temp = (crc >> 8) << 8;
      for (var bits = 0; bits < 8; bits++) {
        accumulator = ((temp ^ accumulator) & 0x8000) != 0 ? (((accumulator << 1) & 0xFFFF) ^ 0x1021) : ((accumulator << 1) & 0xFFFF);
        temp = (temp << 1) & 0xFFFF;
      }
      crc = (accumulator ^ ((crc << 8) & 0xFFFF) ^ b) & 0xFFFF;
    }
    return crc;
  }

  static Uint8List buildFrame(int command, [List<int> data = const []]) {
    final body = Uint8List(1 + data.length)..[0] = command;
    body.setRange(1, body.length, data);
    final frame = Uint8List(3 + 2 + body.length + 2);
    frame[0] = header0;
    frame[1] = header1;
    frame[2] = header2;
    frame[3] = body.length & 0xFF;
    frame[4] = (body.length >> 8) & 0xFF;
    frame.setRange(5, 5 + body.length, body);
    final crc = crc16(body);
    frame[5 + body.length] = crc & 0xFF;
    frame[6 + body.length] = (crc >> 8) & 0xFF;
    return frame;
  }

  /// Разбирает первый кадр в буфере. needMore — кадр ещё не пришёл целиком; badHeader — в начале не заголовок (consumed — сколько байт отбросить до
  /// следующего возможного заголовка); badCrc — кадр целый, но CRC не сошёлся (consumed — его длина).
  static MassaKParse tryParse(List<int> buffer) {
    if (buffer.length < 3) return const MassaKParse(MassaKParseState.needMore, null, 0);
    if (buffer[0] != header0 || buffer[1] != header1 || buffer[2] != header2) {
      final next = buffer.indexOf(header0, 1);
      return MassaKParse(MassaKParseState.badHeader, null, next < 0 ? buffer.length : next);
    }
    if (buffer.length < 5) return const MassaKParse(MassaKParseState.needMore, null, 0);
    final len = buffer[3] | (buffer[4] << 8);
    if (len < 1 || len > 4096) return const MassaKParse(MassaKParseState.badHeader, null, 3);
    final total = 5 + len + 2;
    if (buffer.length < total) return const MassaKParse(MassaKParseState.needMore, null, 0);
    final body = buffer.sublist(5, 5 + len);
    final crc = buffer[5 + len] | (buffer[6 + len] << 8);
    if (crc != crc16(body)) return MassaKParse(MassaKParseState.badCrc, null, total);
    return MassaKParse(MassaKParseState.ok, MassaKFrame(body[0], Uint8List.fromList(body.sublist(1))), total);
  }

  /// «F8 55 CE …» — для журнала.
  static String hex(List<int> bytes) => bytes.map((b) => b.toRadixString(16).toUpperCase().padLeft(2, '0')).join(' ');

  // ------------------------------------------------------------------ команды «только чтение» и режим обмена

  static Uint8List buildGetDeviceId() => buildFrame(cmdGetDeviceId);

  /// Серийный номер из ответа 0x50 (4 байта, младший первым); null — это не ответ на запрос номера.
  static int? parseDeviceId(MassaKFrame f) => f.command == cmdAckDeviceId && f.data.length == 4 ? _u32(f.data, 0) : null;

  static Uint8List buildGetStatus() => buildFrame(cmdGetStatus);

  /// Маска файлов из ответа 0x40: бит = 1 — файла нет или он с ошибкой.
  static int? parseFileStatus(MassaKFrame f) => f.command == cmdFileStatus && f.data.length == 4 ? _u32(f.data, 0) : null;

  static Uint8List buildGetWeight() => buildFrame(cmdGetWeight);

  /// Масса из ответа 0x10: кг (цена деления учитывается), признак стабильности; null — это не ответ о массе.
  static ({double kg, bool stable})? parseWeight(MassaKFrame f) {
    if (f.command != cmdAckWeight || f.data.length != 6) return null;
    final raw = ByteData.sublistView(f.data).getInt32(0, Endian.little);
    final division = f.data[4];
    // 0 — 100 мг, 1 — 1 г, 2 — 10 г, 3 — 100 г, 4 — 1 кг
    final grams = switch (division) {
      0 => raw * 0.1,
      1 => raw.toDouble(),
      2 => raw * 10.0,
      3 => raw * 100.0,
      4 => raw * 1000.0,
      _ => raw.toDouble(),
    };
    return (kg: grams / 1000.0, stable: f.data[5] == 1);
  }

  /// SET_WORK_MODE (0x91, режим 0x04) — им начинается обмен файлами.
  static Uint8List buildSetWorkMode() => buildFrame(cmdSetWorkMode, const [workModeExchange]);

  // ------------------------------------------------------------------ записи файлов

  /// Цена в тыйынах с округлением «от нуля» (как decimal в кассе ПК).
  static int priceUnits(double price) => ScalePriceLimits.scaleDecimal(price, 2);

  static MassaKGoodsProblem validate(MassaKGoods g) {
    if (g.id < 1 || g.id > maxGoodsId) return MassaKGoodsProblem.badId;
    if (g.code.trim().isEmpty || g.code.length > maxCodeLength || g.code.codeUnits.any((ch) => ch < 0x20 || ch > 0x7E)) return MassaKGoodsProblem.badCode;
    if (g.price < 0 || priceUnits(g.price) > maxPriceUnits) return MassaKGoodsProblem.badPrice;
    if (g.name.trim().isEmpty) return MassaKGoodsProblem.emptyName;
    if (g.barcodePrefix < 0 || g.barcodePrefix > 99) return MassaKGoodsProblem.badPrefix;
    return MassaKGoodsProblem.none;
  }

  /// Строка ASCII фиксированной длины, добитая пробелами; знак вне ASCII — «?» (как Encoding.ASCII).
  static Uint8List _fixedAscii(String text, int length) {
    final bytes = Uint8List(length)..fillRange(0, length, 0x20);
    var i = 0;
    for (final r in text.runes) {
      if (i >= length) break;
      bytes[i++] = r < 0x80 ? r : 0x3F;
    }
    return bytes;
  }

  /// Текстовое поле записи: 2 байта длины строки + строка. Пустое — 00 00.
  static void _writeText(List<int> into, List<int> text) {
    into.add(text.length & 0xFF);
    into.add((text.length >> 8) & 0xFF);
    into.addAll(text);
  }

  static void _writeU32(List<int> into, int value) {
    into.add(value & 0xFF);
    into.add((value >> 8) & 0xFF);
    into.add((value >> 16) & 0xFF);
    into.add((value >> 24) & 0xFF);
  }

  static int _u32(List<int> d, int o) => d[o] | (d[o + 1] << 8) | (d[o + 2] << 16) | (d[o + 3] << 24);

  /// Название на весах: «|» — перенос строки, «^NN» в начале строки — номер шрифта: из названий товаров их убираем.
  static String cleanText(String? text, int maxLength) {
    final t = (text ?? '').replaceAll('|', '/').replaceAll('^', ' ').replaceAll('\r', ' ').replaceAll('\n', ' ').trim();
    if (t.length <= maxLength) return t;
    return t.substring(0, maxLength).trimRight();
  }

  /// Кириллица кыргызского/казахского алфавита, которой нет в Windows-1251, заменяется похожими буквами.
  static const _kyrgyz = {
    'ү': 'у', 'Ү': 'У', 'ө': 'о', 'Ө': 'О', 'ң': 'н', 'Ң': 'Н', //
    'ғ': 'г', 'Ғ': 'Г', 'қ': 'к', 'Қ': 'К', 'ұ': 'у', 'Ұ': 'У', 'ҳ': 'х', 'Ҳ': 'Х',
  };

  /// Кодировка текста записи: Windows-1251 либо латиница ([latin]: транслит и только знаки 0x20…0x7E).
  static Uint8List encodeText(String text, {required bool latin}) {
    if (latin) {
      final t = RongtaTransliterator.transliterate(text);
      return Uint8List.fromList([for (final u in t.codeUnits) if (u >= 0x20 && u <= 0x7E) u]);
    }
    final mapped = StringBuffer();
    for (final ch in text.split('')) {
      mapped.write(_kyrgyz[ch] ?? ch);
    }
    return cp1251Encode(mapped.toString());
  }

  /// Запись файла товаров: ID(4) Length(2) DigLength(1) BitMask(4) + заполненные числовые поля по порядку + Name + Ingredients.
  static Uint8List buildGoodsRecord(MassaKGoods g, {bool latinText = false}) {
    var mask = 0;
    final code = _fixedAscii(g.code, maxCodeLength);
    mask |= 0x0F; // №5 Code, биты 0–3
    final numbers = <int>[...code];
    if (g.unit.isNotEmpty) {
      mask |= 1 << 4;
      numbers.addAll(_fixedAscii(g.unit, 5));
    }
    final price = priceUnits(g.price);
    if (price > 0) {
      mask |= 1 << 5;
      _writeU32(numbers, price);
    }
    if (g.tareGrams > 0) {
      mask |= 1 << 6;
      _writeU32(numbers, g.tareGrams);
    }
    // бит 7 (UnitWeight) не пишем: масса одной штуки неизвестна
    if (g.piece) {
      mask |= 1 << 8;
      numbers.add(1);
    }
    if (g.shelfLifeMinutes > 0) {
      mask |= 1 << 13;
      _writeU32(numbers, g.shelfLifeMinutes);
    }
    if (g.barcodePrefix > 0) {
      mask |= 1 << 15;
      numbers.add(g.barcodePrefix & 0xFF);
    }
    final dig = <int>[];
    _writeU32(dig, mask);
    dig.addAll(numbers);

    final name = encodeText(cleanText(g.name, maxNameLength), latin: latinText);
    final ingredients = encodeText(cleanText(g.ingredients, maxIngredientsLength), latin: latinText);
    final tail = <int>[];
    _writeText(tail, name);
    _writeText(tail, ingredients);

    final length = 1 + dig.length + tail.length;
    final record = <int>[];
    _writeU32(record, g.id);
    record.add(length & 0xFF);
    record.add((length >> 8) & 0xFF);
    record.add(dig.length & 0xFF);
    record.addAll(dig);
    record.addAll(tail);
    return Uint8List.fromList(record);
  }

  /// Запись файла PLU/штрихкодов: ID(4) Length(2) Code(6: PLU весового товара или штрихкод) GoodsID(4) Unit(5) ConversionFactor(4, 1000 = «1:1»).
  static Uint8List buildPluRecord(int id, int pluOrBarcode, int goodsId, {String unit = '', int conversionFactor = 1000}) {
    final record = <int>[];
    _writeU32(record, id);
    const length = 6 + 4 + 5 + 4;
    record.add(length);
    record.add(0);
    for (var i = 0; i < 6; i++) {
      record.add((pluOrBarcode >> (8 * i)) & 0xFF);
    }
    _writeU32(record, goodsId);
    record.addAll(_fixedAscii(unit, 5));
    _writeU32(record, conversionFactor);
    return Uint8List.fromList(record);
  }

  /// DFILE (0x82): FileType(1) Nums(2) CurNum(2) DataLen(2) Data. Для одиночной записи FileType уже с +100.
  static Uint8List buildDfile(int fileType, int nums, int curNum, List<int> data) {
    if (data.length > maxPartBytes) throw ArgumentError('Часть файла — не более 1024 байт.');
    final payload = <int>[
      fileType & 0xFF,
      nums & 0xFF,
      (nums >> 8) & 0xFF,
      curNum & 0xFF,
      (curNum >> 8) & 0xFF,
      data.length & 0xFF,
      (data.length >> 8) & 0xFF,
      ...data,
    ];
    return buildFrame(cmdDfile, payload);
  }

  /// Два кадра на один товар: запись в файл товаров (101) и в файл PLU/штрихкодов (105). Без стирания, только одиночные записи.
  static (Uint8List goods, Uint8List plu) buildUpsertFrames(MassaKGoods g, int plu, {bool latinText = false}) {
    final goods = buildDfile(fileGoods + singleRecordOffset, 1, 1, buildGoodsRecord(g, latinText: latinText));
    final pluRecord = buildDfile(filePlu + singleRecordOffset, 1, 1, buildPluRecord(g.id, plu, g.id, unit: g.piece ? g.unit : ''));
    return (goods, pluRecord);
  }

  /// Ответ на DFILE: принят (0x42), FileType в ответе совпал с отправленным.
  static bool isDfileAck(MassaKFrame f, int fileType) => f.command == cmdAckDfile && f.data.length == 5 && f.data[0] == fileType;
}

// ---------------------------------------------------------------------- транспорт

enum MassaKError { none, badAddress, connectFailed, noReply, nack, rejected, sendFailed, cancelled }

/// Итог проверки связи (только чтение): серийный номер, маска файлов, масса на платформе.
class MassaKCheckResult {
  final MassaKError error;
  final int? serial;
  final int? fileMask;
  final double? weightKg;
  final bool? weightStable;
  final String detail;
  const MassaKCheckResult(this.error, this.serial, this.fileMask, this.weightKg, this.weightStable, this.detail);
  bool get ok => error == MassaKError.none;
}

/// Итог загрузки: сколько товаров принято весами целиком (обе записи — товар и PLU).
class MassaKUploadResult {
  final MassaKError error;
  final int total;
  final int accepted;
  final int failedId;
  final String detail;
  const MassaKUploadResult(this.error, this.total, this.accepted, this.failedId, this.detail);
  bool get ok => error == MassaKError.none;
}

enum _Read { frame, silence, closed, cancelled }

/// Соединение с буфером входящих байт (Socket — поток, ответы собираем в кадры сами).
class _Link {
  final Socket socket;
  final List<int> buffer = [];
  bool closed = false;
  Completer<void>? _wake;
  late final StreamSubscription<Uint8List> _sub;

  _Link(this.socket) {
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

  /// Ждёт новых байт не дольше [slice].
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

/// Транспорт обмена с весами Масса-К серий R/SL: TCP, порт 5001 по умолчанию, запрос → ответ; при тишине и при NACK — повтор того же кадра (до
/// [retries] раз). Шлёт только: GET_DEVICE_ID, GET_STATUS, GET_WEIGHT (проверка связи — чтение), SET_WORK_MODE и одиночные DFILE+100 (загрузка).
class MassaKScaleService {
  final String host;
  final int port;
  final Duration replyTimeout;
  final int retries;

  /// Для тестов: как открыть TCP (по умолчанию — Socket.connect).
  final Future<Socket> Function(String host, int port, Duration timeout)? connector;

  MassaKScaleService(this.host, {int port = MassaKProtocol.defaultPort, Duration replyTimeout = const Duration(milliseconds: 3000), int retries = 4, this.connector})
    : port = port > 0 && port <= 65535 ? port : MassaKProtocol.defaultPort,
      replyTimeout = replyTimeout < const Duration(milliseconds: 200) ? const Duration(milliseconds: 200) : replyTimeout,
      retries = retries.clamp(0, 10);

  /// null — адрес не IPv4.
  static MassaKScaleService? tryCreate(
    String? host, {
    int port = MassaKProtocol.defaultPort,
    Duration replyTimeout = const Duration(milliseconds: 3000),
    int retries = 4,
    Future<Socket> Function(String host, int port, Duration timeout)? connector,
  }) {
    final h = (host ?? '').trim();
    final a = InternetAddress.tryParse(h);
    if (a == null || a.type != InternetAddressType.IPv4) return null;
    return MassaKScaleService(h, port: port, replyTimeout: replyTimeout, retries: retries, connector: connector);
  }

  void _log(String dir, String text) => ScaleExchangeLog.add(host, port, dir, text);

  Future<(_Link?, MassaKError)> _connect(ScaleCancel? cancel) async {
    if (cancel?.isCancelled ?? false) return (null, MassaKError.cancelled);
    try {
      _log('--', 'подключение');
      final socket = await (connector ?? _defaultConnect)(host, port, replyTimeout);
      socket.setOption(SocketOption.tcpNoDelay, true);
      return (_Link(socket), MassaKError.none);
    } on TimeoutException {
      _log('ERR', 'таймаут подключения');
      return (null, cancel?.isCancelled ?? false ? MassaKError.cancelled : MassaKError.connectFailed);
    } on SocketException catch (e) {
      _log('ERR', e.osError?.message ?? e.message);
      return (null, MassaKError.connectFailed);
    } catch (e) {
      _log('ERR', '$e');
      return (null, MassaKError.connectFailed);
    }
  }

  static Future<Socket> _defaultConnect(String host, int port, Duration timeout) => Socket.connect(host, port, timeout: timeout);

  /// Проверка связи ТОЛЬКО ЧТЕНИЕМ: серийный номер (0x90), состояние файлов (0x80), масса (0xA0). Ничего не записывает.
  Future<MassaKCheckResult> check({ScaleCancel? cancel}) async {
    final (link, connected) = await _connect(cancel);
    if (link == null) return MassaKCheckResult(connected, null, null, null, null, 'connect');
    try {
      int? serial, mask;
      double? kg;
      bool? stable;
      var answered = false;
      var nacks = 0;

      final (e1, f1) = await _exchange(link, MassaKProtocol.buildGetDeviceId(), cancel, allowNack: true, retries: 1);
      if (e1 == MassaKError.cancelled || e1 == MassaKError.sendFailed || e1 == MassaKError.noReply) {
        return MassaKCheckResult(e1, null, null, null, null, 'device id');
      }
      if (f1 != null) {
        answered = true;
        serial = MassaKProtocol.parseDeviceId(f1);
        if (f1.command == MassaKProtocol.cmdNack) nacks++;
      }
      final (e2, f2) = await _exchange(link, MassaKProtocol.buildGetStatus(), cancel, allowNack: true, retries: 1);
      if (f2 != null) {
        answered = true;
        mask = MassaKProtocol.parseFileStatus(f2);
        if (f2.command == MassaKProtocol.cmdNack) nacks++;
      } else if (e2 == MassaKError.cancelled || e2 == MassaKError.sendFailed) {
        return MassaKCheckResult(e2, serial, null, null, null, 'status');
      }
      final (_, f3) = await _exchange(link, MassaKProtocol.buildGetWeight(), cancel, allowNack: true, retries: 1);
      if (f3 != null) {
        answered = true;
        final w = MassaKProtocol.parseWeight(f3);
        if (w != null) {
          kg = w.kg;
          stable = w.stable;
        }
      }
      if (!answered) return const MassaKCheckResult(MassaKError.noReply, null, null, null, null, 'no reply');
      // Ответили, но все три команды «неизвестная команда» — это не весы Масса-К серии R/SL (или другая серия)
      if (serial == null && mask == null && kg == null && nacks > 0) return const MassaKCheckResult(MassaKError.nack, null, null, null, null, 'nack');
      return MassaKCheckResult(MassaKError.none, serial, mask, kg, stable, '');
    } finally {
      await link.close();
    }
  }

  /// Загрузка товаров: SET_WORK_MODE → для каждого товара запись в файл товаров (101) и файл PLU (105). «Принят» ([onAccepted], индекс товара в списке) —
  /// только когда весы ответили подтверждением на ОБЕ записи. При первой неудаче загрузка останавливается; остальные не отправляются.
  Future<MassaKUploadResult> upload(
    List<(MassaKGoods goods, int plu)> items, {
    bool latinText = false,
    void Function(int index)? onAccepted,
    ScaleCancel? cancel,
  }) async {
    if (items.isEmpty) return const MassaKUploadResult(MassaKError.none, 0, 0, 0, '');
    final (link, connected) = await _connect(cancel);
    if (link == null) return MassaKUploadResult(connected, items.length, 0, 0, 'connect');
    try {
      // Режим обмена. Весы без этой команды (SL) ответят NACK «неизвестная команда» — продолжаем; отказ именно режима (0x54) — стоп.
      final (modeError, modeFrame) = await _exchange(link, MassaKProtocol.buildSetWorkMode(), cancel, allowNack: true);
      if (modeError != MassaKError.none) return MassaKUploadResult(modeError, items.length, 0, 0, 'work mode');
      if (modeFrame != null && modeFrame.command == MassaKProtocol.cmdNackWorkMode) {
        return MassaKUploadResult(MassaKError.rejected, items.length, 0, 0, 'work mode refused');
      }
      var accepted = 0;
      for (var i = 0; i < items.length; i++) {
        final (goods, plu) = items[i];
        final (goodsFrame, pluFrame) = MassaKProtocol.buildUpsertFrames(goods, plu, latinText: latinText);
        final (e1, r1) = await _exchange(link, goodsFrame, cancel, allowNack: false);
        if (e1 != MassaKError.none) return MassaKUploadResult(e1, items.length, accepted, goods.id, 'goods');
        if (!MassaKProtocol.isDfileAck(r1!, MassaKProtocol.fileGoods + MassaKProtocol.singleRecordOffset)) {
          return MassaKUploadResult(MassaKError.rejected, items.length, accepted, goods.id, 'goods reply ${r1.command.toRadixString(16).toUpperCase().padLeft(2, '0')}');
        }
        final (e2, r2) = await _exchange(link, pluFrame, cancel, allowNack: false);
        if (e2 != MassaKError.none) return MassaKUploadResult(e2, items.length, accepted, goods.id, 'plu');
        if (!MassaKProtocol.isDfileAck(r2!, MassaKProtocol.filePlu + MassaKProtocol.singleRecordOffset)) {
          return MassaKUploadResult(MassaKError.rejected, items.length, accepted, goods.id, 'plu reply ${r2.command.toRadixString(16).toUpperCase().padLeft(2, '0')}');
        }
        accepted++;
        onAccepted?.call(i);
      }
      return MassaKUploadResult(MassaKError.none, items.length, accepted, 0, '');
    } finally {
      await link.close();
    }
  }

  /// Кадр → ответ. Тишина и (если не [allowNack]) NACK — повтор того же кадра; кадр с неверной CRC игнорируется.
  /// [allowNack]: NACK возвращается как ответ (проверка связи и режим обмена) без повторов.
  Future<(MassaKError, MassaKFrame?)> _exchange(_Link link, Uint8List frame, ScaleCancel? cancel, {required bool allowNack, int? retries}) async {
    final maxRetries = retries ?? this.retries;
    for (var attempt = 0; attempt <= maxRetries; attempt++) {
      if (cancel?.isCancelled ?? false) return (MassaKError.cancelled, null);
      try {
        _log(attempt == 0 ? 'TX' : 'TX(повтор $attempt)', MassaKProtocol.hex(frame));
        link.socket.add(frame);
        await link.socket.flush();
      } catch (e) {
        _log('ERR', '$e');
        return (MassaKError.sendFailed, null);
      }
      final (state, reply) = await _readFrame(link, cancel);
      switch (state) {
        case _Read.cancelled:
          return (MassaKError.cancelled, null);
        case _Read.frame when reply!.command == MassaKProtocol.cmdNack && !allowNack:
          continue; // «ошибка CRC принятого кадра или неизвестная команда» — повтор
        case _Read.frame:
          return (MassaKError.none, reply);
        case _Read.closed:
          _log('RX', '— соединение закрыто весами');
          return (MassaKError.noReply, null);
        case _Read.silence:
          continue; // тишина — повтор
      }
    }
    return (MassaKError.noReply, null);
  }

  Future<(_Read, MassaKFrame?)> _readFrame(_Link link, ScaleCancel? cancel) async {
    final deadline = DateTime.now().add(replyTimeout);
    // что пришло до запроса (опоздавший ответ на прошлый кадр), как и в кассе ПК, разбирается как ответ
    while (true) {
      while (link.buffer.isNotEmpty) {
        final p = MassaKProtocol.tryParse(link.buffer);
        if (p.state == MassaKParseState.needMore) break;
        _log('RX', MassaKProtocol.hex(link.buffer.sublist(0, p.consumed.clamp(0, link.buffer.length))));
        link.buffer.removeRange(0, p.consumed.clamp(0, link.buffer.length));
        if (p.state == MassaKParseState.ok) {
          link.buffer.clear(); // остаток после кадра отбрасываем (как буфер одного чтения в кассе ПК)
          return (_Read.frame, p.frame);
        }
        // badHeader / badCrc — отбрасываем и ждём дальше; при тишине это превратится в повтор
      }
      if (cancel?.isCancelled ?? false) return (_Read.cancelled, null);
      if (link.closed) return (_Read.closed, null);
      final left = deadline.difference(DateTime.now());
      if (left <= Duration.zero) {
        _log('RX', '— тишина');
        return (_Read.silence, null);
      }
      await link.wait(left < const Duration(milliseconds: 50) ? left : const Duration(milliseconds: 50));
    }
  }
}
