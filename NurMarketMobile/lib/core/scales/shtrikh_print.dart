import 'dart:async';
import 'dart:collection';
import 'dart:io';
import 'dart:typed_data';

import 'cp1251.dart';
import 'scale_log.dart';
import 'scale_price_limits.dart';

/// 2026-12-13 (режим кассы для терминалов, «все марки весов»): весы ШТРИХ-ПРИНТ по сети (UDP) — прямой режим, без сервера NurCRM. Перенос БАЙТ В БАЙТ
/// ShtrikhPrintProtocol.cs, ShtrikhPrintModels.cs и нужной части ShtrikhPrintLanScaleService.cs кассы ПК (спецификация «Протокол обмена весов ШТРИХ-ПРИНТ»
/// v1.6). Эталоны — test/fixtures/scales_shtrikh_golden.json (сняты самим кодом кассы отдельной консолью).
///
/// Что переносится: опознание (FCh), состояние (11h), гудок (13h), максимум ПЛУ (D0h), выгрузка (56h быстрая загрузка, 55h блок до 6 записей, 57h одна запись),
/// чтение ПЛУ (58h) и ДВЕ отдельные «опасные» команды — [ShtrikhPrintService.setHotkey] (B1h) и [ShtrikhPrintService.clearPlu] (54h). Их выгрузка
/// [ShtrikhPrintService.uploadPlus] НЕ вызывает никогда: экран зовёт их только после явного подтверждения человека со списком того, что будет перезаписано/стёрто.
/// Не переносятся: очистка базы (18h), сброс итогов (19h), установка параметров 21h–2Ah, блокировка клавиатуры (09h), сообщения (52h), 2Fh, 74h–7Fh, 80h–9Ah,
/// D3h/D4h и команды со спецпаролем Штрих-М.
///
/// Пароль администратора («0030» по умолчанию) в журнал обмена и в тексты исключений НЕ попадает: байты пароля в кадрах журнала заменены на «**».
/// НА ЖИВЫХ ВЕСАХ НЕ ПРОВЕРЕНО (как и в кассе ПК кроме опознания/порта 1111 на весах владельца 22.09) — проверено на локальной «ловушке».

// ---------------------------------------------------------------------- модели

/// Разобранный ответ весов: код команды (эхо), код ошибки и данные (при ошибке данных нет).
class ShtrikhResponse {
  final int command;
  final int errorCode;
  final Uint8List payload;
  const ShtrikhResponse(this.command, this.errorCode, this.payload);

  bool get ok => errorCode == 0;

  /// 11h отдаёт состояние и при кодах 165 («сбой часов») и 168 («ошибка структуры базы»).
  bool get hasStatusPayload => errorCode == 0 || errorCode == 165 || errorCode == 168;
}

/// Запись товара (ПЛУ) расширенного формата — то, что уходит командами 55h/57h.
class ShtrikhPluRecord {
  /// Номер ПЛУ (ячейка), 1…размер таблицы весов.
  final int pluNumber;

  /// Код товара, 1…999999 (число, которое весы печатают в весовом штрихкоде).
  final int productCode;
  final String name1;
  final String name2;

  /// Цена в МДЕ (при двух знаках — в тыйынах), 0…[ShtrikhPrintProtocol.maxPriceMde].
  final int priceMde;
  final int shelfLifeDays;
  final int tareGrams;
  final int groupCodeOrPackedDate;
  final int messageNumber;
  final bool isPiece;
  final String rostestCode;
  final DateTime? saleDate;
  final int preferredLabelFormat;
  final int preferredBarcodeStructure;
  final int preferredBarcodePrefixType;
  final int imageMask;
  const ShtrikhPluRecord({
    required this.pluNumber,
    required this.productCode,
    this.name1 = '',
    this.name2 = '',
    required this.priceMde,
    this.shelfLifeDays = 0,
    this.tareGrams = 0,
    this.groupCodeOrPackedDate = 0,
    this.messageNumber = 0,
    this.isPiece = false,
    this.rostestCode = '',
    this.saleDate,
    this.preferredLabelFormat = 0,
    this.preferredBarcodeStructure = 0,
    this.preferredBarcodePrefixType = 0,
    this.imageMask = 0,
  });
}

/// Ответ FCh «Получить тип устройства» (пароля не требует): по нему проверяют, что по адресу весы ШТРИХ-ПРИНТ.
class ShtrikhDeviceInfo {
  final int deviceType;
  final int deviceSubType;
  final int protocolVersion;
  final int protocolSubVersion;
  final int model;
  final int language;
  final String name;
  const ShtrikhDeviceInfo({
    required this.deviceType,
    required this.deviceSubType,
    required this.protocolVersion,
    required this.protocolSubVersion,
    required this.model,
    required this.language,
    required this.name,
  });

  /// Тип 1 — «Весы» (0 — ККМ).
  bool get isScale => deviceType == 1;

  /// Модель: 0 — ШТРИХ-ПРИНТ, 1 — Штрих-ПАК110 (остальное — неизвестная).
  bool get modelKnown => model == 0 || model == 1;

  String get protocolText => '$protocolVersion.$protocolSubVersion';
}

/// Состояние весов — ответ 11h (72 байта данных).
class ShtrikhScaleStatus {
  final String softwareVersion;
  final int softwareVersionMajor;
  final int softwareVersionMinor;
  final int hardwareVariant;

  /// Размер таблицы товаров — наибольший номер ПЛУ.
  final int productTableSize;
  final int messageTableSize;
  final int messageLineCount;
  final int maxWeightKg;
  final int scaleNumber;
  final int mode;
  final int subMode;

  /// Знаков в цене на весах: 0 или 2 (от этого зависит, в чём считать цену — в сомах или в тыйынах).
  final int decimalPointDigits;
  final int printMode;
  final int printerState;
  final int weightDeviceState;
  final int weightGrams;
  final int tareGrams;
  final int priceMde;
  final int totalMde;
  final int selectedPlu;
  final bool selectedIsPiece;
  final int labelNumber;
  final int keyboardState;
  final DateTime? scaleClock;
  final int dateFormat;
  final int timeFormat;
  final bool packagingOn;
  final bool soundOn;
  final int autoPrintThresholdGrams;
  const ShtrikhScaleStatus({
    required this.softwareVersion,
    required this.softwareVersionMajor,
    required this.softwareVersionMinor,
    required this.hardwareVariant,
    required this.productTableSize,
    required this.messageTableSize,
    required this.messageLineCount,
    required this.maxWeightKg,
    required this.scaleNumber,
    required this.mode,
    required this.subMode,
    required this.decimalPointDigits,
    required this.printMode,
    required this.printerState,
    required this.weightDeviceState,
    required this.weightGrams,
    required this.tareGrams,
    required this.priceMde,
    required this.totalMde,
    required this.selectedPlu,
    required this.selectedIsPiece,
    required this.labelNumber,
    required this.keyboardState,
    required this.scaleClock,
    required this.dateFormat,
    required this.timeFormat,
    required this.packagingOn,
    required this.soundOn,
    required this.autoPrintThresholdGrams,
  });

  bool get keyboardLocked => (keyboardState & 0x08) != 0;
  bool get hasPaper => (printerState & 0x01) != 0;
  bool get printHeadOpen => (printerState & 0x08) != 0;
  bool get overloaded => (weightDeviceState & 0x40) != 0;

  /// Биты «Режима весов», при которых запись ПЛУ не проходит (ошибка 123): ввод пароля, меню, правка даты, цена ПЛУ, ввод номера ПЛУ, сумматор.
  /// Бит 0x4000 (быстрая загрузка) и неизвестные биты (например 0x0200 у весов владельца) выгрузке не мешают — как в кассе ПК.
  static const int _blockingModeMask = 0x0002 | 0x0020 | 0x0800 | 0x1000 | 0x2000 | 0x8000;
  static const int _blockingSubModeMask = 0x03;

  /// Весы свободны и принимают запись ПЛУ.
  bool get isIdle => (mode & _blockingModeMask) == 0 && (subMode & _blockingSubModeMask) == 0;

  /// Причины занятости КОДАМИ (тексты на 5 языках делает экран): subClearGoods, subClearTotals, subUrgent, password, sysMenu, fastLoad, totalAdd, dateEdit,
  /// pricePlu, pluInput; unknown — занято, но причина не определена. Весы свободны — пусто.
  List<String> get busyReasons {
    if (isIdle) return const [];
    final r = <String>[];
    if ((subMode & 0x01) != 0) r.add('subClearGoods');
    if ((subMode & 0x02) != 0) r.add('subClearTotals');
    if ((subMode & 0x04) != 0) r.add('subUrgent');
    if ((mode & 0x0800) != 0) r.add('password');
    if ((mode & 0x1000) != 0) r.add('sysMenu');
    if ((mode & 0x4000) != 0) r.add('fastLoad');
    if ((mode & 0x0002) != 0) r.add('totalAdd');
    if ((mode & 0x0020) != 0) r.add('dateEdit');
    if ((mode & 0x2000) != 0) r.add('pricePlu');
    if ((mode & 0x8000) != 0) r.add('pluInput');
    return r.isEmpty ? const ['unknown'] : r;
  }

  /// Сколько клавиш быстрого доступа у весов (Приложение 8 протокола); 0 — клавиш нет или исполнение неизвестно.
  int get hotkeyCount {
    final v45 = softwareVersionMajor > 4 || (softwareVersionMajor == 4 && softwareVersionMinor >= 5);
    switch (hardwareVariant) {
      case 0:
        return 90;
      case 1:
        return v45 ? 240 : 64;
      case 2:
        return v45 ? 90 : 80;
      case 3:
      case 4:
        return v45 ? 36 : 0;
      default:
        return 0;
    }
  }

  /// Название исполнения по Приложению 8 («ШТРИХ-ПРИНТ», «С», «М», «Ф», «ПВ»).
  String get hardwareVariantName => switch (hardwareVariant) {
    0 => 'ШТРИХ-ПРИНТ',
    1 => 'ШТРИХ-ПРИНТ С',
    2 => 'ШТРИХ-ПРИНТ М',
    3 => 'ШТРИХ-ПРИНТ Ф',
    4 => 'ШТРИХ-ПРИНТ ПВ',
    _ => 'исполнение $hardwareVariant',
  };

  /// 72 байта данных ответа 11h; меньше — null.
  static ShtrikhScaleStatus? parse(Uint8List p) {
    if (p.length < 72) return null;
    int le(int o, int w) => ShtrikhPrintProtocol.readLittleEndian(p, o, w);
    DateTime? clock() {
      final day = p[21], month = p[22], year = p[23], hour = p[24], minute = p[25], second = p[26];
      if (month < 1 || month > 12 || day < 1 || hour > 23 || minute > 59 || second > 59) return null;
      final d = DateTime(2000 + year, month, day, hour, minute, second);
      return d.month == month && d.day == day ? d : null; // 31 февраля и прочий мусор при сбое часов — как ArgumentOutOfRange в кассе
    }

    return ShtrikhScaleStatus(
      softwareVersion: '${String.fromCharCode(p[0])}.${String.fromCharCode(p[1])}',
      softwareVersionMajor: p[0] - 0x30,
      softwareVersionMinor: p[1] - 0x30,
      hardwareVariant: le(2, 2),
      productTableSize: le(7, 2),
      messageTableSize: le(9, 2),
      messageLineCount: p[11],
      maxWeightKg: p[12],
      scaleNumber: p[14],
      mode: le(17, 2),
      subMode: p[19],
      decimalPointDigits: p[30],
      printMode: p[33],
      printerState: p[36],
      weightDeviceState: p[37],
      weightGrams: ShtrikhPrintProtocol.readInt16(p, 38),
      tareGrams: ShtrikhPrintProtocol.readInt16(p, 40),
      priceMde: le(42, 4),
      totalMde: le(46, 4),
      selectedPlu: le(50, 2),
      selectedIsPiece: p[52] == 1,
      labelNumber: le(15, 2),
      keyboardState: p[20],
      scaleClock: clock(),
      dateFormat: p[27],
      timeFormat: p[28],
      packagingOn: p[31] == 1,
      soundOn: p[32] == 1,
      autoPrintThresholdGrams: le(34, 2),
    );
  }
}

/// Ошибка обмена с весами. [errorCode] — код ошибки весов из Приложения 5 (0 — не ответ весов, а связь/таймаут/отмена).
/// [kind]: timeout (нет ответа), busy (весы заняты другим хостом / в режиме, не принимающем запись), io (сокет), cancelled, scale (весы отказали),
/// password (122 «неверный пароль», 170 «исчерпан лимит попыток»), nak (весы ответили NAK). Текст — только для журнала; для экрана — по [kind] и [errorCode].
class ShtrikhException implements Exception {
  final String message;
  final int errorCode;
  final String kind;

  /// Для kind == busy при выгрузке: коды причин [ShtrikhScaleStatus.busyReasons].
  final List<String> busyReasons;
  const ShtrikhException(this.message, {this.errorCode = 0, this.kind = 'scale', this.busyReasons = const []});

  /// Пароль не подошёл или весы заблокировали доступ: дальше ничего не слать (каждая команда — ещё попытка).
  bool get isPassword => errorCode == 122 || errorCode == 170;

  @override
  String toString() => 'ShtrikhException($kind, код $errorCode): $message';
}

/// Итог выгрузки. «Принят» — только пулы ПЛУ в [acceptedPlu] (весы ответили без ошибки).
class ShtrikhUploadResult {
  /// Подтверждено весами записей.
  final int sent;

  /// Не подтверждено (включая отсеянные до отправки): всего записей − [sent] — как в кассе ПК.
  final int failed;

  /// Отказы по ПЛУ: [code] — код ошибки весов (0 — связь; 128/130/131 — не ушло из-за проверки перед отправкой, как коды весов).
  final List<({int pluNumber, int code, String text})> errors;

  /// Номера ПЛУ, подтверждённые весами.
  final Set<int> acceptedPlu;

  /// Остановлено из-за пароля (122/170) — дальше ничего не слали.
  final bool stoppedByPassword;

  /// Остановлено человеком.
  final bool cancelled;

  /// Остановлено из-за обрыва связи (остальные записи не слались).
  final bool linkLost;

  /// Режим быстрой загрузки (56h) не удалось выключить — весы лучше перезагрузить питанием.
  final bool fastLoadStuck;
  const ShtrikhUploadResult({
    required this.sent,
    required this.failed,
    required this.errors,
    required this.acceptedPlu,
    this.stoppedByPassword = false,
    this.cancelled = false,
    this.linkLost = false,
    this.fastLoadStuck = false,
  });

  bool get ok => failed == 0 && errors.isEmpty && !cancelled;
}

/// Итог «Проверить связь» (без исключений).
class ShtrikhCheckResult {
  /// Ответили именно весы Штрих-ПРИНТ (FCh — тип «весы», 11h прочитан).
  final bool ok;
  final ShtrikhDeviceInfo? info;
  final ShtrikhScaleStatus? status;

  /// Гудок (13h) прошёл (не условие успеха: звук может быть выключен параметром весов).
  final bool beeped;

  /// Ответило устройство, но это не весы (тип ≠ 1).
  final bool notScale;

  /// Причина неудачи: kind исключения ('timeout','io','busy','cancelled','scale','nak','password'); пусто — всё хорошо.
  final String errorKind;
  final int errorCode;
  const ShtrikhCheckResult({required this.ok, this.info, this.status, this.beeped = false, this.notScale = false, this.errorKind = '', this.errorCode = 0});
}

// ---------------------------------------------------------------------- кодек

class ShtrikhPrintProtocol {
  ShtrikhPrintProtocol._();

  static const int enq = 0x05;
  static const int stx = 0x02;
  static const int ste = 0x03;
  static const int ack = 0x06;
  static const int nak = 0x15;
  static const int busy = 0x0B;

  static const int cmdGetStatus = 0x11;
  static const int cmdBeep = 0x13;
  static const int cmdClearPlu = 0x54;
  static const int cmdWritePluBlockExtended = 0x55;
  static const int cmdFastLoad = 0x56;
  static const int cmdWritePluExtended = 0x57;
  static const int cmdReadPluExtended = 0x58;
  static const int cmdGetMaxPlu = 0xD0;
  static const int cmdSetHotkey = 0xB1;
  static const int cmdGetDeviceType = 0xFC;

  /// Номер UDP-порта в спецификации не указан — берётся из системного меню весов; 1111 подтверждён на весах владельца (22.09.2026).
  static const int defaultPort = 1111;
  static const String defaultPassword = '0030';

  static const int pluRecordLength = 82;
  static const int maxPlusPerBlock = 6;
  static const int nameFieldLength = 28;

  /// Цена в МДЕ по протоколу: 0…999999 (при 2 знаках — 9999,99 сом).
  static const int maxPriceMde = 999999;

  /// Кадр Ethernet: STX/STE, длина (код команды + параметры), код команды, параметры. [dynamicLength] — для 55h и 59h: в байт длины идёт FFh.
  static Uint8List buildFrame(int command, List<int> parameters, {bool sync = false, bool dynamicLength = false}) {
    final declared = 1 + parameters.length;
    if (!dynamicLength && declared > 0xFE) {
      throw ArgumentError('Команда ${command.toRadixString(16)}h: $declared байт не помещается в однобайтовое поле длины');
    }
    final frame = Uint8List(2 + declared);
    frame[0] = sync ? ste : stx;
    frame[1] = dynamicLength ? 0xFF : declared;
    frame[2] = command;
    frame.setRange(3, 3 + parameters.length, parameters);
    return frame;
  }

  /// Разбор ответного кадра; null — это не кадр (одиночный ACK/NAK/BUSY, обрезан). При ошибке весов данных нет — это норма.
  static ShtrikhResponse? tryParseFrame(Uint8List datagram) {
    if (datagram.length < 4) return null;
    if (datagram[0] != stx && datagram[0] != ste) return null;
    final declared = datagram[1];
    final command = datagram[2];
    final errorCode = datagram[3];
    final available = datagram.length - 2;
    final bodyLength = declared == 0xFF ? available : (declared < available ? declared : available);
    if (bodyLength < 2) return null;
    final payloadLength = bodyLength - 2;
    final payload = payloadLength > 0 ? Uint8List.fromList(datagram.sublist(4, 4 + payloadLength)) : Uint8List(0);
    return ShtrikhResponse(command, errorCode, payload);
  }

  /// Пароль администратора — ровно 4 цифры; пусто — «0000»; короче 4 — нули СЛЕВА («30» → «0030»); другие знаки — ArgumentError.
  static Uint8List encodePassword(String? password) {
    var text = (password ?? '').trim();
    if (text.isEmpty) text = '0000';
    if (text.length < 4) text = text.padLeft(4, '0');
    final bytes = Uint8List(4);
    for (var i = 0; i < 4; i++) {
      final ch = i < text.length ? text.codeUnitAt(i) : 0x30;
      if (ch < 0x30 || ch > 0x39) {
        throw ArgumentError('Пароль весов ШТРИХ-ПРИНТ — ровно 4 цифры');
      }
      bytes[i] = ch;
    }
    return bytes;
  }

  /// «Best fit» Windows-1251 в .NET (Encoding.GetEncoding(1251) без своей замены): латиница с диакритикой → основная буква (é → e, ü → u), часть знаков;
  /// остальное — «?». Касса ПК кодирует названия именно так (у Rongta/Dahua — наоборот, «?» без best-fit), поэтому таблица снята прямо с .NET: пары «юникод:байт».
  static final Map<int, int> _bestFit = () {
    final m = <int, int>{};
    for (final pair in _bestFitData.split(' ')) {
      final i = pair.indexOf(':');
      if (i < 0) continue;
      m[int.parse(pair.substring(0, i), radix: 16)] = int.parse(pair.substring(i + 1), radix: 16);
    }
    return m;
  }();

  static int _encodeUnit(int u) => cp1251Byte(u) ?? _bestFit[u] ?? 0x3F;

  /// Текст в кодовую таблицу весов: обрезка/добивка пробелами до [width] байт (как кассой ПК). Эмодзи (пара суррогатов) — два «?».
  static Uint8List encodeFixedText(String? text, int width) {
    final buffer = Uint8List(width)..fillRange(0, width, 0x20);
    if (text == null || text.isEmpty) return buffer;
    final units = text.codeUnits;
    final count = units.length < width ? units.length : width;
    for (var i = 0; i < count; i++) {
      buffer[i] = _encodeUnit(units[i]);
    }
    return buffer;
  }

  /// ASCII-поле фиксированной ширины (код РОСТЕСТ): знаки вне 0x20…0x7E — пробел.
  static Uint8List encodeAscii(String? text, int width) {
    final buffer = Uint8List(width)..fillRange(0, width, 0x20);
    if (text == null || text.isEmpty) return buffer;
    for (var i = 0; i < width && i < text.length; i++) {
      final ch = text.codeUnitAt(i);
      buffer[i] = ch >= 0x20 && ch <= 0x7E ? ch : 0x20;
    }
    return buffer;
  }

  static List<int>? _decodeTable;

  /// Байты ответа весов → текст (Windows-1251), хвост из нулей и пробелов отрезается.
  static String decodeText(List<int> bytes) {
    final table = _decodeTable ??= () {
      final t = List<int>.generate(256, (i) => i);
      for (var u = 0x80; u < 0x2200; u++) {
        final b = cp1251Byte(u);
        if (b != null && b >= 0x80) t[b] = u;
      }
      return t;
    }();
    final units = [for (final b in bytes) table[b]];
    var end = units.length;
    while (end > 0 && (units[end - 1] == 0 || units[end - 1] == 0x20)) {
      end--;
    }
    return String.fromCharCodes(units.sublist(0, end));
  }

  /// Little-endian запись целого в [width] байт; отрицательное — 0 (как в кассе).
  static void writeLittleEndian(Uint8List dst, int offset, int value, int width) {
    if (value < 0) value = 0;
    for (var i = 0; i < width; i++) {
      dst[offset + i] = (value >> (8 * i)) & 0xFF;
    }
  }

  static int readLittleEndian(List<int> src, int offset, int width) {
    var v = 0;
    for (var i = 0; i < width; i++) {
      v |= src[offset + i] << (8 * i);
    }
    return v;
  }

  /// Знаковое 16-битное (масса и тара).
  static int readInt16(List<int> src, int offset) {
    final v = src[offset] | (src[offset + 1] << 8);
    return v >= 0x8000 ? v - 0x10000 : v;
  }

  /// Дата «ДД ММ ГГ» (3 байта); null — 00.00.00.
  static void writeDate(Uint8List dst, int offset, DateTime? date) {
    if (date == null) {
      dst[offset] = 0;
      dst[offset + 1] = 0;
      dst[offset + 2] = 0;
      return;
    }
    dst[offset] = date.day;
    dst[offset + 1] = date.month;
    dst[offset + 2] = date.year % 100;
  }

  /// Цена в МДЕ: при 2 знаках (и больше) на весах — тыйыны (сом × 100), иначе сомы. Округление «от нуля», отрицательная — 0, без обрезки до предела
  /// (предел [maxPriceMde] проверяет вызывающий); число больше int32 насыщается (как в кассе).
  static int priceToMde(double priceSom, int decimalPointDigits) {
    final units = ScalePriceLimits.scaleDecimal(priceSom, decimalPointDigits >= 2 ? 2 : 0);
    if (units < 0) return 0;
    return units > 2147483647 ? 2147483647 : units;
  }

  /// Запись ПЛУ расширенного формата — 82 байта (общая часть 55h и 57h).
  static Uint8List encodePluRecord(ShtrikhPluRecord plu) {
    final b = Uint8List(pluRecordLength);
    var o = 0;
    writeLittleEndian(b, o, plu.pluNumber, 2);
    o += 2;
    writeLittleEndian(b, o, plu.productCode, 4);
    o += 4;
    b.setRange(o, o + nameFieldLength, encodeFixedText(plu.name1, nameFieldLength));
    o += nameFieldLength;
    b.setRange(o, o + nameFieldLength, encodeFixedText(plu.name2, nameFieldLength));
    o += nameFieldLength;
    writeLittleEndian(b, o, plu.priceMde, 3);
    o += 3;
    b[o++] = (plu.preferredLabelFormat & 0x0F) | ((plu.preferredBarcodeStructure & 0x0F) << 4);
    writeLittleEndian(b, o, plu.shelfLifeDays, 2);
    o += 2;
    writeLittleEndian(b, o, plu.tareGrams, 2);
    o += 2;
    writeLittleEndian(b, o, plu.groupCodeOrPackedDate, 2);
    o += 2;
    writeLittleEndian(b, o, plu.messageNumber, 2);
    o += 2;
    var flags = plu.imageMask & 0x0F;
    flags |= (plu.preferredBarcodePrefixType & 0x07) << 4;
    if (plu.isPiece) flags |= 0x80;
    b[o++] = flags;
    b.setRange(o, o + 4, encodeAscii(plu.rostestCode, 4));
    o += 4;
    writeDate(b, o, plu.saleDate);
    o += 3;
    assert(o == pluRecordLength);
    return b;
  }

  /// Ответ 58h (80 байт данных, без номера ПЛУ) → запись; null — короче 80.
  static ShtrikhPluRecord? decodePluRecord(int pluNumber, List<int> payload) {
    if (payload.length < pluRecordLength - 2) return null;
    var o = 0;
    final productCode = readLittleEndian(payload, o, 4);
    o += 4;
    final name1 = decodeText(payload.sublist(o, o + nameFieldLength));
    o += nameFieldLength;
    final name2 = decodeText(payload.sublist(o, o + nameFieldLength));
    o += nameFieldLength;
    final price = readLittleEndian(payload, o, 3);
    o += 3;
    final nibbles = payload[o++];
    final shelf = readLittleEndian(payload, o, 2);
    o += 2;
    final tare = readLittleEndian(payload, o, 2);
    o += 2;
    final group = readLittleEndian(payload, o, 2);
    o += 2;
    final message = readLittleEndian(payload, o, 2);
    o += 2;
    final flags = payload[o++];
    final rostest = decodeText(payload.sublist(o, o + 4));
    o += 4;
    final day = payload[o], month = payload[o + 1], year = payload[o + 2];
    DateTime? saleDate;
    if (day > 0 && day <= 31 && month > 0 && month <= 12) {
      final d = DateTime(2000 + year, month, day);
      saleDate = d.month == month && d.day == day ? d : null; // 31 февраля — мусор незаполненной записи
    }
    return ShtrikhPluRecord(
      pluNumber: pluNumber,
      productCode: productCode,
      name1: name1,
      name2: name2,
      priceMde: price,
      preferredLabelFormat: nibbles & 0x0F,
      preferredBarcodeStructure: (nibbles >> 4) & 0x0F,
      shelfLifeDays: shelf,
      tareGrams: tare,
      groupCodeOrPackedDate: group,
      messageNumber: message,
      imageMask: flags & 0x0F,
      preferredBarcodePrefixType: (flags >> 4) & 0x07,
      isPiece: (flags & 0x80) != 0,
      rostestCode: rostest,
      saleDate: saleDate,
    );
  }

  /// Хвост B1h без пароля: номер клавиши (1…255), код функции, значение (4 байта LE). Приложение 7: 0 — цена, 1 — ПЛУ, 2 — код товара.
  static Uint8List encodeHotkey(int keyNumber, int functionCode, int value) {
    if (keyNumber < 1 || keyNumber > 255) throw RangeError.range(keyNumber, 1, 255, 'keyNumber', 'Номер клавиши быстрого доступа — 1..255');
    final tail = Uint8List(6);
    tail[0] = keyNumber;
    tail[1] = functionCode;
    writeLittleEndian(tail, 2, value, 4);
    return tail;
  }

  /// Запись ПЛУ из данных каталога: название длиннее 28 байт переносится во вторую строку (по последнему пробелу), цена — по знакам, прочитанным с весов.
  static ShtrikhPluRecord createRecord({
    required int pluNumber,
    required int productCode,
    required String name,
    required double priceSom,
    required int decimalPointDigits,
    bool isPiece = false,
    int shelfLifeDays = 0,
    int tareGrams = 0,
    int messageNumber = 0,
  }) {
    var name1 = name;
    var name2 = '';
    if (name1.length > nameFieldLength) {
      final from = (nameFieldLength < name1.length - 1 ? nameFieldLength : name1.length - 1);
      var breakAt = name1.lastIndexOf(' ', from);
      if (breakAt <= 0) breakAt = nameFieldLength;
      name2 = name1.substring(breakAt).trim();
      name1 = name1.substring(0, breakAt).trim();
    }
    return ShtrikhPluRecord(
      pluNumber: pluNumber,
      productCode: productCode,
      name1: name1,
      name2: name2,
      priceMde: priceToMde(priceSom, decimalPointDigits),
      isPiece: isPiece,
      shelfLifeDays: shelfLifeDays,
      tareGrams: tareGrams,
      messageNumber: messageNumber,
    );
  }
}

// ---------------------------------------------------------------------- транспорт

/// Как открыть UDP-сокет (для тестов можно подменить).
typedef ShtrikhSocketBinder = Future<RawDatagramSocket> Function();

class ShtrikhPrintService {
  final InternetAddress _address;
  final int _port;
  final Uint8List _password;
  final Duration _timeout;
  final int _retries;
  final ShtrikhSocketBinder _binder;

  RawDatagramSocket? _socket;
  StreamSubscription<RawSocketEvent>? _sub;
  final Queue<Datagram> _inbox = Queue<Datagram>();
  Completer<void>? _wake;
  Future<void> _gate = Future<void>.value();
  bool _disposed = false;

  ShtrikhPrintService._(this._address, this._port, this._password, this._timeout, this._retries, this._binder);

  /// null — адрес пустой или не IPv4, порт вне 1…65535 или пароль не из цифр. Таймаут не меньше 300 мс (спецификация просит ≥1 с — по умолчанию 1500 мс),
  /// повторов 1…10 (по умолчанию 3) — как в кассе ПК.
  static ShtrikhPrintService? tryCreate(
    String? host, {
    int port = ShtrikhPrintProtocol.defaultPort,
    String? password = ShtrikhPrintProtocol.defaultPassword,
    Duration timeout = const Duration(milliseconds: 1500),
    int retries = 3,
    ShtrikhSocketBinder? binder,
  }) {
    final h = (host ?? '').trim();
    if (h.isEmpty || port < 1 || port > 65535) return null;
    final address = InternetAddress.tryParse(h);
    if (address == null || address.type != InternetAddressType.IPv4) return null;
    Uint8List pwd;
    try {
      pwd = ShtrikhPrintProtocol.encodePassword(password);
    } on ArgumentError {
      return null;
    }
    final t = timeout.inMilliseconds < 300 ? const Duration(milliseconds: 300) : timeout;
    final r = retries < 1 ? 1 : (retries > 10 ? 10 : retries);
    return ShtrikhPrintService._(address, port, pwd, t, r, binder ?? () => RawDatagramSocket.bind(InternetAddress.anyIPv4, 0));
  }

  String get host => _address.address;
  int get port => _port;

  void dispose() {
    _disposed = true;
    _sub?.cancel();
    _sub = null;
    _socket?.close();
    _socket = null;
  }

  Future<RawDatagramSocket> _ensureSocket() async {
    if (_disposed) throw const ShtrikhException('сервис закрыт', kind: 'io');
    final existing = _socket;
    if (existing != null) return existing;
    final s = await _binder();
    _socket = s;
    _sub = s.listen((event) {
      if (event == RawSocketEvent.read) _drain();
    });
    return s;
  }

  /// Забирает все накопившиеся датаграммы. Вызывается и по событию сокета, и опросом в [_receive]: на Windows событие «есть данные» при пачке пакетов
  /// подряд иногда не приходит повторно (ловушка тестов теряла 2-й…5-й пакет), поэтому полагаться только на событие нельзя.
  void _drain() {
    final s = _socket;
    if (s == null) return;
    Datagram? d;
    while ((d = s.receive()) != null) {
      _inbox.add(d!);
    }
    final w = _wake;
    if (w != null && !w.isCompleted && _inbox.isNotEmpty) w.complete();
  }

  /// Одна команда за раз (как SemaphoreSlim в кассе).
  Future<T> _exclusive<T>(Future<T> Function() body) {
    final previous = _gate;
    final done = Completer<void>();
    _gate = done.future;
    return previous.then((_) => body()).whenComplete(done.complete);
  }

  /// Ждёт датаграмму до [deadline]; null — время вышло. Отмена — исключение cancelled.
  Future<Datagram?> _receive(DateTime deadline, ScaleCancel? cancel) async {
    while (true) {
      if (cancel?.isCancelled ?? false) throw const ShtrikhException('остановлено', kind: 'cancelled');
      _drain();
      if (_inbox.isNotEmpty) return _inbox.removeFirst();
      final left = deadline.difference(DateTime.now());
      if (left <= Duration.zero) return null;
      final wake = _wake = Completer<void>();
      final slice = left > const Duration(milliseconds: 25) ? const Duration(milliseconds: 25) : left;
      await Future.any([wake.future, Future<void>.delayed(slice)]);
    }
  }

  String _hex(List<int> bytes, {bool maskPassword = false}) {
    final sb = StringBuffer();
    final limit = bytes.length > 64 ? 64 : bytes.length;
    for (var i = 0; i < limit; i++) {
      if (sb.isNotEmpty) sb.write(' ');
      // кадр: [STX, длина, команда, пароль×4, …] — байты пароля (индексы 3…6) в журнал не попадают
      if (maskPassword && i >= 3 && i <= 6) {
        sb.write('**');
      } else {
        sb.write(bytes[i].toRadixString(16).padLeft(2, '0').toUpperCase());
      }
    }
    if (bytes.length > limit) sb.write(' …(${bytes.length} байт)');
    return sb.toString();
  }

  void _log(String direction, String text) => ScaleExchangeLog.add(host, _port, direction, text);

  /// Команда → ответ именно на неё: ответы на прошлые команды (другое эхо) и пакеты с чужих адресов отбрасываются; NAK и BUSY — исключения;
  /// тишина — повтор до [_retries] раз. [withPassword] — в параметрах первые 4 байта пароль (в журнале маскируются).
  Future<ShtrikhResponse> _send(int command, List<int> parameters, {bool dynamicLength = false, bool withPassword = false, ScaleCancel? cancel}) {
    final frame = ShtrikhPrintProtocol.buildFrame(command, parameters, dynamicLength: dynamicLength);
    return _exclusive(() async {
      final socket = await _ensureSocket();
      ShtrikhException? last;
      for (var attempt = 1; attempt <= _retries; attempt++) {
        if (cancel?.isCancelled ?? false) throw const ShtrikhException('остановлено', kind: 'cancelled');
        try {
          _log(attempt == 1 ? 'TX' : 'TX(повтор $attempt)', _hex(frame, maskPassword: withPassword));
          // send вернул 0 — буфер отправки занят (бывает на Windows при пачке пакетов): подождать и повторить, а не считать пакет ушедшим
          var wrote = socket.send(frame, _address, _port);
          for (var k = 0; wrote == 0 && k < 5; k++) {
            await Future<void>.delayed(const Duration(milliseconds: 5));
            wrote = socket.send(frame, _address, _port);
          }
          if (wrote == 0) {
            last = const ShtrikhException('не удалось отправить пакет', kind: 'io');
            continue;
          }
        } on SocketException catch (e) {
          _log('ERR', e.message);
          last = const ShtrikhException('не удалось отправить пакет', kind: 'io');
          continue;
        }
        final deadline = DateTime.now().add(_timeout);
        var got = false;
        while (DateTime.now().isBefore(deadline)) {
          final d = await _receive(deadline, cancel);
          if (d == null) break;
          if (d.address.address != _address.address) continue; // не от наших весов
          final data = d.data;
          if (data.isEmpty) continue;
          _log('RX', _hex(data));
          if (data.length == 1) {
            if (data[0] == ShtrikhPrintProtocol.nak) {
              throw const ShtrikhException('весы ответили NAK', kind: 'nak');
            }
            continue; // ACK на ENQ и прочее — не ответ на команду
          }
          if (data[0] == ShtrikhPrintProtocol.busy) {
            throw const ShtrikhException('весы заняты другим хостом (BUSY)', kind: 'busy');
          }
          final response = ShtrikhPrintProtocol.tryParseFrame(data);
          if (response == null) continue;
          if (response.command != command) continue; // опоздавший ответ на прошлую команду
          got = true;
          return response;
        }
        if (!got) {
          _log('RX', '— тишина');
          last = ShtrikhException('нет ответа на ${command.toRadixString(16).toUpperCase()}h за ${_timeout.inMilliseconds} мс', kind: 'timeout');
        }
      }
      throw last ?? const ShtrikhException('нет связи', kind: 'timeout');
    });
  }

  Future<ShtrikhResponse> _sendChecked(int command, List<int> parameters, {bool dynamicLength = false, bool withPassword = false, ScaleCancel? cancel}) async {
    final r = await _send(command, parameters, dynamicLength: dynamicLength, withPassword: withPassword, cancel: cancel);
    if (!r.ok) {
      final pwd = r.errorCode == 122 || r.errorCode == 170;
      throw ShtrikhException('весы отклонили ${command.toRadixString(16).toUpperCase()}h, код ${r.errorCode}', errorCode: r.errorCode, kind: pwd ? 'password' : 'scale');
    }
    return r;
  }

  List<int> _withPassword([List<int> tail = const []]) => [..._password, ...tail];

  // ------------------------------------------------------------------ опознание и состояние

  /// ENQ — «весы вообще живы»: любой пакет от весов в ответ (NAK — весы ждут команду, ACK — готовят ответ).
  Future<bool> ping({ScaleCancel? cancel}) => _exclusive(() async {
    final socket = await _ensureSocket();
    try {
      _log('TX', '05');
      socket.send(const [ShtrikhPrintProtocol.enq], _address, _port);
    } on SocketException {
      return false;
    }
    final d = await _receive(DateTime.now().add(_timeout), cancel);
    return d != null && d.address.address == _address.address;
  });

  /// FCh «Получить тип устройства» — без пароля.
  Future<ShtrikhDeviceInfo> getDeviceInfo({ScaleCancel? cancel}) async {
    final r = await _sendChecked(ShtrikhPrintProtocol.cmdGetDeviceType, const [], cancel: cancel);
    final p = r.payload;
    if (p.length < 6) throw const ShtrikhException('короткий ответ на тип устройства', kind: 'scale');
    return ShtrikhDeviceInfo(
      deviceType: p[0],
      deviceSubType: p[1],
      protocolVersion: p[2],
      protocolSubVersion: p[3],
      model: p[4],
      language: p[5],
      name: p.length > 6 ? ShtrikhPrintProtocol.decodeText(p.sublist(6)) : '',
    );
  }

  /// 11h «Запрос состояния» — без пароля (коды 165 и 168 — состояние всё равно приходит).
  Future<ShtrikhScaleStatus> getStatus({ScaleCancel? cancel}) async {
    final r = await _send(ShtrikhPrintProtocol.cmdGetStatus, const [], cancel: cancel);
    if (!r.hasStatusPayload) throw ShtrikhException('весы не отдали состояние, код ${r.errorCode}', errorCode: r.errorCode, kind: 'scale');
    final s = ShtrikhScaleStatus.parse(r.payload);
    if (s == null) throw const ShtrikhException('неполный пакет состояния', kind: 'scale');
    if (r.errorCode == 165) _log('--', 'сбой часов весов (код 165)');
    if (r.errorCode == 168) _log('--', 'ошибка структуры базы весов (код 168)');
    return s;
  }

  /// D0h «Максимум ПЛУ» (с паролем).
  Future<int> getMaxPlu({ScaleCancel? cancel}) async {
    final r = await _sendChecked(ShtrikhPrintProtocol.cmdGetMaxPlu, _withPassword(), withPassword: true, cancel: cancel);
    return r.payload.length < 2 ? 0 : ShtrikhPrintProtocol.readLittleEndian(r.payload, 0, 2);
  }

  /// 13h «Гудок» — без пароля. Сама по себе НЕ вызывается: только по кнопке «Проверить связь» (звук слышно у весов — так видно, что отвечают те весы).
  Future<void> beep({ScaleCancel? cancel}) => _sendChecked(ShtrikhPrintProtocol.cmdBeep, const [], cancel: cancel);

  /// «Проверить связь»: FCh (это весы?) → 11h → гудок (по желанию). Только команды без пароля. Не бросает исключений.
  Future<ShtrikhCheckResult> testConnection({bool beep = true, ScaleCancel? cancel}) async {
    try {
      final info = await getDeviceInfo(cancel: cancel);
      if (!info.isScale) return ShtrikhCheckResult(ok: false, info: info, notScale: true);
      final status = await getStatus(cancel: cancel);
      var beeped = false;
      if (beep) {
        try {
          await this.beep(cancel: cancel);
          beeped = true;
        } on ShtrikhException catch (e) {
          if (e.kind == 'cancelled') rethrow;
          // гудок — не условие успеха: звук может быть выключен параметром весов
        }
      }
      return ShtrikhCheckResult(ok: true, info: info, status: status, beeped: beeped);
    } on ShtrikhException catch (e) {
      return ShtrikhCheckResult(ok: false, errorKind: e.kind, errorCode: e.errorCode);
    }
  }

  // ------------------------------------------------------------------ работа с ПЛУ

  Future<void> _setFastLoad(bool enabled, ScaleCancel? cancel) => _sendChecked(ShtrikhPrintProtocol.cmdFastLoad, _withPassword([enabled ? 1 : 0]), withPassword: true, cancel: cancel);

  Future<void> _writePlu(ShtrikhPluRecord plu, ScaleCancel? cancel) =>
      _sendChecked(ShtrikhPrintProtocol.cmdWritePluExtended, _withPassword(ShtrikhPrintProtocol.encodePluRecord(plu)), withPassword: true, cancel: cancel);

  Future<void> _writeBlock(List<ShtrikhPluRecord> plus, ScaleCancel? cancel) {
    final p = <int>[..._password, plus.length];
    for (final r in plus) {
      p.addAll(ShtrikhPrintProtocol.encodePluRecord(r));
    }
    return _sendChecked(ShtrikhPrintProtocol.cmdWritePluBlockExtended, p, dynamicLength: true, withPassword: true, cancel: cancel);
  }

  /// 58h «Получить ПЛУ»: null — ячейка пуста (140) или ПЛУ не найдено (156).
  Future<ShtrikhPluRecord?> readPlu(int pluNumber, {ScaleCancel? cancel}) async {
    final tail = Uint8List(2);
    ShtrikhPrintProtocol.writeLittleEndian(tail, 0, pluNumber, 2);
    final r = await _send(ShtrikhPrintProtocol.cmdReadPluExtended, _withPassword(tail), withPassword: true, cancel: cancel);
    if (r.errorCode == 140 || r.errorCode == 156) return null;
    if (!r.ok) {
      throw ShtrikhException('не удалось прочитать ПЛУ $pluNumber, код ${r.errorCode}', errorCode: r.errorCode, kind: r.errorCode == 122 || r.errorCode == 170 ? 'password' : 'scale');
    }
    return ShtrikhPrintProtocol.decodePluRecord(pluNumber, r.payload);
  }

  /// Выгрузка карточек на весы. Порядок как в кассе ПК: 11h (весы свободны? иначе исключение kind busy с [ShtrikhException.busyReasons], записи не уходят) →
  /// отсев записей вне таблицы весов / код вне 1…999999 / цена вне 0…999999 МДЕ (в ошибки с кодами 128/130/131) → 56h (быстрая загрузка) → блоки 55h по 6 →
  /// при 120/121 переход на одиночную запись 57h → блок, отвергнутый весами, пишется поштучно → в finally 56h выключается ВСЕГДА (даже после отмены).
  /// «Принят» — только запись, на которую весы ответили без ошибки ([ShtrikhUploadResult.acceptedPlu]; [onAccepted] — сразу по ответу).
  /// Пароль 122/170 — немедленный стоп (весы считают неудачные попытки и блокируют доступ), в том числе на 56h. Обрыв связи на записи — стоп без поштучного
  /// перебора (отличие от кассы ПК: на телефоне перебор мёртвой связи по одной записи — минуты ожидания); остальные не отправлены.
  /// Эта выгрузка НИКОГДА не шлёт 54h (очистка ячейки), B1h (клавиши), 18h (очистка базы).
  Future<ShtrikhUploadResult> uploadPlus(
    List<ShtrikhPluRecord> plus, {
    void Function(int pluNumber)? onAccepted,
    void Function(int done, int total)? onProgress,
    ScaleCancel? cancel,
  }) async {
    final errors = <({int pluNumber, int code, String text})>[];
    final accepted = <int>{};
    if (plus.isEmpty) return const ShtrikhUploadResult(sent: 0, failed: 0, errors: [], acceptedPlu: {});
    onProgress?.call(0, plus.length);
    final status = await getStatus(cancel: cancel);
    if (!status.isIdle) {
      throw ShtrikhException('весы заняты: ${status.busyReasons.join(', ')}', kind: 'busy', busyReasons: status.busyReasons);
    }
    final tableSize = status.productTableSize > 0 ? status.productTableSize : await getMaxPlu(cancel: cancel);

    final todo = <ShtrikhPluRecord>[];
    for (final p in plus) {
      if (p.pluNumber < 1 || (tableSize > 0 && p.pluNumber > tableSize)) {
        errors.add((pluNumber: p.pluNumber, code: 128, text: 'plu out of table 1..$tableSize'));
      } else if (p.productCode < 1 || p.productCode > 999999) {
        errors.add((pluNumber: p.pluNumber, code: 130, text: 'product code ${p.productCode} out of 1..999999'));
      } else if (p.priceMde < 0 || p.priceMde > ShtrikhPrintProtocol.maxPriceMde) {
        errors.add((pluNumber: p.pluNumber, code: 131, text: 'price ${p.priceMde} over ${ShtrikhPrintProtocol.maxPriceMde}'));
      } else {
        todo.add(p);
      }
    }
    ShtrikhUploadResult finish({bool password = false, bool cancelled = false, bool linkLost = false, bool stuck = false}) => ShtrikhUploadResult(
      sent: accepted.length,
      failed: plus.length - accepted.length,
      errors: errors,
      acceptedPlu: accepted,
      stoppedByPassword: password,
      cancelled: cancelled,
      linkLost: linkLost,
      fastLoadStuck: stuck,
    );
    if (todo.isEmpty) return finish();

    var fastLoadOn = false;
    var stuck = false;
    var password = false, cancelled = false, linkLost = false;
    void accept(ShtrikhPluRecord r) {
      accepted.add(r.pluNumber);
      onAccepted?.call(r.pluNumber);
    }

    void fail(ShtrikhPluRecord r, ShtrikhException e) => errors.add((pluNumber: r.pluNumber, code: e.errorCode, text: e.message));

    try {
      try {
        await _setFastLoad(true, cancel);
        fastLoadOn = true;
      } on ShtrikhException catch (e) {
        if (e.isPassword) {
          password = true;
          errors.add((pluNumber: 0, code: e.errorCode, text: e.message));
          return finish(password: true);
        }
        if (e.kind == 'cancelled') return finish(cancelled: true);
        _log('--', 'быстрая загрузка недоступна (${e.kind}), пишем обычным темпом');
      }

      var useBlocks = true;
      var i = 0;
      loop:
      while (i < todo.length) {
        if (cancel?.isCancelled ?? false) {
          cancelled = true;
          break;
        }
        try {
          if (useBlocks) {
            final take = todo.length - i < ShtrikhPrintProtocol.maxPlusPerBlock ? todo.length - i : ShtrikhPrintProtocol.maxPlusPerBlock;
            final block = todo.sublist(i, i + take);
            try {
              await _writeBlock(block, cancel);
              block.forEach(accept);
              i += take;
              onProgress?.call(accepted.length, todo.length);
              continue;
            } on ShtrikhException catch (e) {
              if (e.isPassword || e.kind == 'cancelled' || e.kind == 'timeout' || e.kind == 'io' || e.kind == 'busy' || e.kind == 'nak') rethrow;
              if (e.errorCode == 120 || e.errorCode == 121) {
                _log('--', 'весы не знают блочную запись 55h — одиночная 57h');
                useBlocks = false;
                continue;
              }
              _log('--', 'блок отвергнут (код ${e.errorCode}) — пишем поштучно');
              for (final r in block) {
                try {
                  await _writePlu(r, cancel);
                  accept(r);
                } on ShtrikhException catch (single) {
                  if (single.isPassword || single.kind == 'cancelled' || single.kind == 'timeout' || single.kind == 'io' || single.kind == 'busy' || single.kind == 'nak') rethrow;
                  fail(r, single);
                }
                onProgress?.call(accepted.length, todo.length);
              }
              i += take;
              continue;
            }
          }
          final r = todo[i];
          try {
            await _writePlu(r, cancel);
            accept(r);
          } on ShtrikhException catch (e) {
            if (e.isPassword || e.kind == 'cancelled' || e.kind == 'timeout' || e.kind == 'io' || e.kind == 'busy' || e.kind == 'nak') rethrow;
            fail(todo[i], e);
          }
          i++;
          onProgress?.call(accepted.length, todo.length);
        } on ShtrikhException catch (e) {
          if (e.isPassword) {
            password = true;
            errors.add((pluNumber: 0, code: e.errorCode, text: e.message));
          } else if (e.kind == 'cancelled') {
            cancelled = true;
          } else {
            linkLost = true;
            errors.add((pluNumber: 0, code: e.errorCode, text: '${e.kind}: ${e.message}'));
          }
          break loop;
        }
      }
    } finally {
      if (fastLoadOn) {
        try {
          await _setFastLoad(false, null); // без отмены: режим обязан быть снят, иначе расчёт веса на весах останется заблокированным
        } on ShtrikhException catch (e) {
          stuck = true;
          errors.add((pluNumber: 0, code: e.errorCode, text: 'fastload-off: ${e.kind}'));
          _log('ERR', 'НЕ удалось выключить быструю загрузку (56h): перезапустите весы питанием');
        }
      }
    }
    return finish(password: password, cancelled: cancelled, linkLost: linkLost, stuck: stuck);
  }

  /// B1h «Записать клавишу быстрого доступа»: [functionCode] 0 — цена, 1 — выбрать ПЛУ, 2 — выбрать по коду товара, 0xFF — нет. ПЕРЕЗАПИСЫВАЕТ то, что
  /// назначено на клавише. Вызывать ТОЛЬКО после явного подтверждения человека со списком «клавиша — что будет записано»; [uploadPlus] эту команду не шлёт.
  Future<void> setHotkey(int keyNumber, int functionCode, int value, {ScaleCancel? cancel}) =>
      _sendChecked(ShtrikhPrintProtocol.cmdSetHotkey, _withPassword(ShtrikhPrintProtocol.encodeHotkey(keyNumber, functionCode, value)), withPassword: true, cancel: cancel);

  /// 54h «Очистить ПЛУ» — освобождает ОДНУ ячейку (товар в ней пропадёт с весов). Вызывать ТОЛЬКО после явного подтверждения человека со списком
  /// ячеек; [uploadPlus] эту команду не шлёт.
  Future<void> clearPlu(int pluNumber, {ScaleCancel? cancel}) {
    final tail = Uint8List(2);
    ShtrikhPrintProtocol.writeLittleEndian(tail, 0, pluNumber, 2);
    return _sendChecked(ShtrikhPrintProtocol.cmdClearPlu, _withPassword(tail), withPassword: true, cancel: cancel);
  }
}

/// Таблица best-fit .NET Windows-1251 (юникод:байт, шестнадцатеричные), снята с кассы ПК консолью golden-shtrikh.
const String _bestFitData = '00C0:41 00C1:41 00C2:41 00C3:41 00C4:41 00C5:41 00C7:43 00C8:45 00C9:45 00CA:45 00CB:45 00CC:49 00CD:49 00CE:49 00CF:49 00D1:4E 00D2:4F 00D3:4F 00D4:4F 00D5:4F 00D6:4F 00D8:4F 00D9:55 00DA:55 00DB:55 00DC:55 00DD:59 00E0:61 00E1:61 00E2:61 00E3:61 00E4:61 00E5:61 00E7:63 00E8:65 00E9:65 00EA:65 00EB:65 00EC:69 00ED:69 00EE:69 00EF:69 00F1:6E 00F2:6F 00F3:6F 00F4:6F 00F5:6F 00F6:6F 00F8:6F 00F9:75 00FA:75 00FB:75 00FC:75 00FD:79 00FF:79 0100:41 0101:61 0102:41 0103:61 0104:41 0105:61 0106:43 0107:63 0108:43 0109:63 010A:43 010B:63 010C:43 010D:63 010E:44 010F:64 0110:44 0111:64 0112:45 0113:65 0114:45 0115:65 0116:45 0117:65 0118:45 0119:65 011A:45 011B:65 011C:47 011D:67 011E:47 011F:67 0120:47 0121:67 0122:47 0123:67 0124:48 0125:68 0126:48 0127:68 0128:49 0129:69 012A:49 012B:69 012C:49 012D:69 012E:49 012F:69 0130:49 0134:4A 0135:6A 0136:4B 0137:6B 0139:4C 013A:6C 013B:4C 013C:6C 013D:4C 013E:6C 0141:4C 0142:6C 0143:4E 0144:6E 0145:4E 0146:6E 0147:4E 0148:6E 014C:4F 014D:6F 014E:4F 014F:6F 0150:4F 0151:6F 0154:52 0155:72 0156:52 0157:72 0158:52 0159:72 015A:53 015B:73 015C:53 015D:73 015E:53 015F:73 0160:53 0161:73 0162:54 0163:74 0164:54 0165:74 0166:54 0167:74 0168:55 0169:75 016A:55 016B:75 016C:55 016D:75 016E:55 016F:75 0170:55 0171:75 0172:55 0173:75 0174:57 0175:77 0176:59 0177:79 0178:59 0179:5A 017A:7A 017B:5A 017C:7A 017D:5A 017E:7A 0180:62 0197:49 019A:6C 019F:4F 01A0:4F 01A1:6F 01AB:74 01AE:54 01AF:55 01B0:75 01CD:41 01CE:61 01CF:49 01D0:69 01D1:4F 01D2:6F 01D3:55 01D4:75 01D5:55 01D6:75 01D7:55 01D8:75 01D9:55 01DA:75 01DB:55 01DC:75 01DE:41 01DF:61 01E4:47 01E5:67 01E6:47 01E7:67 01E8:4B 01E9:6B 01EA:4F 01EB:6F 01EC:4F 01ED:6F 01F0:6A 203C:21 2190:3C 2191:5E 2192:3E 2193:76 2194:2D 2195:A6 21A8:A6 2219:95 221A:76 221F:4C 2302:A6 2500:2D 2502:A6 250C:2D 2510:AC 2514:4C 2518:2D 251C:2B 2524:2B 252C:54 2534:2B 253C:2B 2550:3D 2551:A6 2552:2D 2553:E3 2554:E3 2555:AC 2556:AC 2557:AC 2558:4C 2559:4C 255A:4C 255B:2D 255C:2D 255D:2D 255E:A6 255F:A6 2560:A6 2561:A6 2562:A6 2563:A6 2564:54 2565:54 2566:54 2567:A6 2568:A6 2569:A6 256A:2B 256B:2B 256C:2B 2580:2D 2584:2D 2588:2D 258C:A6 2590:A6 2591:2D 2592:2D 2593:2D 25A0:A6 25AC:2D 25B2:5E 25BA:3E 25BC:A1 25C4:3C 25CB:30 25D8:95 25D9:30 263A:4F 263B:4F 263C:30 2640:2B 2642:3E 2660:A6 2663:A6 2665:A6 2666:A6 266A:64 266B:64 FF01:21 FF02:22 FF03:23 FF04:24 FF05:25 FF06:26 FF07:27 FF08:28 FF09:29 FF0A:2A FF0B:2B FF0C:2C FF0D:2D FF0E:2E FF0F:2F FF10:30 FF11:31 FF12:32 FF13:33 FF14:34 FF15:35 FF16:36 FF17:37 FF18:38 FF19:39 FF1A:3A FF1B:3B FF1C:3C FF1D:3D FF1E:3E FF20:40 FF21:41 FF22:42 FF23:43 FF24:44 FF25:45 FF26:46 FF27:47 FF28:48 FF29:49 FF2A:4A FF2B:4B FF2C:4C FF2D:4D FF2E:4E FF2F:4F FF30:50 FF31:51 FF32:52 FF33:53 FF34:54 FF35:55 FF36:56 FF37:57 FF38:58 FF39:59 FF3A:5A FF3B:5B FF3C:5C FF3D:5D FF3E:5E FF3F:5F FF40:60 FF41:61 FF42:62 FF43:63 FF44:64 FF45:65 FF46:66 FF47:67 FF48:68 FF49:69 FF4A:6A FF4B:6B FF4C:6C FF4D:6D FF4E:6E FF4F:6F FF50:70 FF51:71 FF52:72 FF53:73 FF54:74 FF55:75 FF56:76 FF57:77 FF58:78 FF59:79 FF5A:7A FF5B:7B FF5C:7C FF5D:7D FF5E:7E';
