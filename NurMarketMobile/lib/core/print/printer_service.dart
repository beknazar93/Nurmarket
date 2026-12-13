import 'dart:async';
import 'dart:convert';
import 'dart:io';

import 'package:flutter/foundation.dart' show visibleForTesting;
import 'package:flutter/services.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../features/receipt/receipt.dart';
import '../db/database.dart';
import '../providers.dart';
import 'escpos.dart';
import 'receipt_style.dart';
import 'sunmi_builtin.dart';

/// 2026-10-20, владелец: «в мобилке андроид флаттер исправь подключение к принтерам!». До этого печати на телефоне
/// не было вовсе (в профиле стояло «Bluetooth — в следующем обновлении»), поэтому ни один принтер не подключался.
/// Теперь три пути без новых пакетов: Bluetooth (классический SPP, UUID 00001101-…) и USB-OTG — свой код Android
/// (MainActivity.kt, канал kg.nurcrm.nurmarket/printer), сеть (Wi-Fi/LAN, порт 9100) — сокет Dart.
enum PrinterKind { none, bluetooth, network, usb }

class PrinterConfig {
  final PrinterKind kind;

  /// Bluetooth — MAC; сеть — IP или имя; USB — имя устройства Android (/dev/bus/usb/…).
  final String address;
  final String name;
  final int port;
  final int paperMm;
  final PrinterCodepage codepage;
  final int codeTable;
  final bool autoPrint;

  /// 2026-10-22 (мобилка, админ): П6 — денежный ящик через принтер, контакт (0 — 2, 1 — 5), QR на бумаге.
  final bool drawer;
  final int drawerPin;
  final bool qr;

  /// 2026-11-05 (волна 0-D, М5-05): печать на встроенный принтер Sunmi (пакет sunmi_printer_plus). Работает только на телефоне
  /// с Build.MANUFACTURER == SUNMI; выключено по умолчанию. Тип подключения тогда не нужен.
  final bool sunmi;

  const PrinterConfig({
    this.kind = PrinterKind.none,
    this.address = '',
    this.name = '',
    this.port = 9100,
    this.paperMm = 58,
    this.codepage = PrinterCodepage.cp866,
    this.codeTable = 17,
    this.autoPrint = false,
    this.drawer = false,
    this.drawerPin = 0,
    this.qr = true,
    this.sunmi = false,
  });

  bool get ready => (sunmi && !SunmiBuiltIn.knownNotSunmi) || (kind != PrinterKind.none && address.trim().isNotEmpty);

  PrinterConfig copyWith({
    PrinterKind? kind,
    String? address,
    String? name,
    int? port,
    int? paperMm,
    PrinterCodepage? codepage,
    int? codeTable,
    bool? autoPrint,
    bool? drawer,
    int? drawerPin,
    bool? qr,
    bool? sunmi,
  }) => PrinterConfig(
    kind: kind ?? this.kind,
    address: address ?? this.address,
    name: name ?? this.name,
    port: port ?? this.port,
    paperMm: paperMm ?? this.paperMm,
    codepage: codepage ?? this.codepage,
    codeTable: codeTable ?? this.codeTable,
    autoPrint: autoPrint ?? this.autoPrint,
    drawer: drawer ?? this.drawer,
    drawerPin: drawerPin ?? this.drawerPin,
    qr: qr ?? this.qr,
    sunmi: sunmi ?? this.sunmi,
  );

  Map<String, Object?> toJson() => {
    'kind': kind.name,
    'address': address,
    'name': name,
    'port': port,
    'paper': paperMm,
    'codepage': codepage.name,
    'table': codeTable,
    'auto': autoPrint,
    'drawer': drawer,
    'pin': drawerPin,
    'qr': qr,
    'sunmi': sunmi,
  };

  static PrinterConfig fromJson(String? raw) {
    if (raw == null || raw.isEmpty) return const PrinterConfig();
    try {
      final m = jsonDecode(raw) as Map;
      final cp = PrinterCodepage.values.where((c) => c.name == m['codepage']).firstOrNull ?? PrinterCodepage.cp866;
      return PrinterConfig(
        kind: PrinterKind.values.where((k) => k.name == m['kind']).firstOrNull ?? PrinterKind.none,
        address: m['address']?.toString() ?? '',
        name: m['name']?.toString() ?? '',
        port: (m['port'] as num?)?.toInt() ?? 9100,
        paperMm: (m['paper'] as num?)?.toInt() == 80 ? 80 : 58,
        codepage: cp,
        codeTable: (m['table'] as num?)?.toInt() ?? defaultCodeTable(cp),
        autoPrint: m['auto'] == true,
        drawer: m['drawer'] == true,
        drawerPin: (m['pin'] as num?)?.toInt() == 1 ? 1 : 0,
        qr: m['qr'] != false,
        sunmi: m['sunmi'] == true,
      );
    } catch (_) {
      return const PrinterConfig();
    }
  }
}

/// Найденное устройство: Bluetooth (сопряжённое или найденное поиском), USB или адрес в сети.
class PrinterDevice {
  final String address;
  final String name;
  final bool paired;
  final bool isPrinter;
  const PrinterDevice(this.address, this.name, {this.paired = false, this.isPrinter = true});
}

/// Причина, по которой не напечаталось, — экран показывает понятный текст на языке кассира.
enum PrinterProblem {
  notConfigured,
  btUnsupported,
  btOff,
  noPermission,
  notFound,
  bleOnly,
  timeout,
  refused,
  usbDenied,
  usbNotFound,
  io,

  /// 2026-11-05 (мобилка, М5-01): принтер перестал отвечать посреди печати — чек мог выйти. Исход неизвестен: повторять нельзя
  /// (второй чек), кассиру — «проверьте, напечатался ли чек».
  stalled,
}

class PrinterException implements Exception {
  final PrinterProblem problem;
  final String detail;

  /// 2026-10-22 (мобилка, админ): П6 — часть байтов уже ушла на принтер: повтор напечатал бы чек второй раз.
  final bool sent;
  const PrinterException(this.problem, [this.detail = '', this.sent = false]);
  @override
  String toString() => '$problem $detail';
}

class PrinterService {
  final AppDatabase? db;
  PrinterService(this.db);

  /// 2026-10-22 (мобилка, админ): П6 — отправка на принтер (для тестов — фейк). По умолчанию — настоящий принтер.
  Future<void> Function(PrinterConfig c, Uint8List bytes)? sendOverride;

  // 2026-10-22 (мобилка, админ): П6 — задания идут на принтер по одному (два подключения Bluetooth сразу рвут оба);
  // тот же чек, пока печатается, второй раз не ставится; ящик по одному чеку открывается один раз.
  Future<void> _queue = Future.value();
  final _inflight = <String, Future<void>>{};
  final _drawerDone = <String>{};

  static String _receiptKey(Receipt r) => '${r.number}|${r.at.millisecondsSinceEpoch}|${r.total}';

  Future<void> _enqueue(Future<void> Function() job) {
    final r = _queue.then((_) => job());
    _queue = r.then((_) {}, onError: (_) {});
    return r;
  }

  /// 2026-12-13: задание в общую очередь принтера (чек, этикетки, ящик идут по одному) — для печати этикеток встроенным Sunmi (label_print.dart).
  Future<void> runQueued(Future<void> Function() job) => _enqueue(job);

  static const _channel = MethodChannel('kg.nurcrm.nurmarket/printer');
  static const _key = 'printer.config';

  /// 2026-12-13 («Вид чека»): настройка вида печатного чека на этом устройстве.
  static const _styleKey = 'printer.receiptStyle';

  static const _autoSunmiKey = 'printer.sunmiAuto';
  static const _sunmiPaperKey = 'printer.sunmiPaper';

  Future<PrinterConfig> _loadRaw() async => PrinterConfig.fromJson(await db?.getSetting(_key));

  /// 2026-12-13 (режим кассы для терминалов, пакет В): на Sunmi встроенный принтер выбирается сам — один раз, если принтер не выбран
  /// (никакого: ни встроенного, ни Bluetooth/сети/USB). Заодно включается «Печатать чек сразу». Выбор владельца потом не трогаем:
  /// метка [_autoSunmiKey] ставится при первом автовключении, выключил — не включится снова. Не Sunmi — ничего не делает.
  /// true — только что включили.
  Future<bool> autoSelectSunmi() async {
    final d = db;
    if (d == null || SunmiBuiltIn.knownNotSunmi) return false;
    try {
      final c = await _loadRaw();
      if (c.ready || c.kind != PrinterKind.none || c.sunmi) return false;
      if (await d.getSetting(_autoSunmiKey) == '1') return false;
      if (!await SunmiBuiltIn.isSunmi()) return false;
      await d.setSetting(_autoSunmiKey, '1');
      await save(c.copyWith(sunmi: true, autoPrint: true));
      return true;
    } catch (_) {
      return false; // база недоступна — принтер остаётся как был
    }
  }

  /// 2026-12-13 (владелец, T2 Mini): ширина ленты встроенного Sunmi берётся у принтера — один раз. Раньше стояли 58 мм, и на ленте 80
  /// чек занимал две трети. Потом ширину меняет только человек в настройках (метка [_sunmiPaperKey]).
  Future<void> _fixSunmiPaper() async {
    final d = db;
    if (d == null) return;
    try {
      final c = await _loadRaw();
      if (!await _useSunmi(c) || await d.getSetting(_sunmiPaperKey) == '1') return;
      final mm = await SunmiBuiltIn.paperMm();
      if (mm == null) return; // принтер не ответил — спросим при следующей печати
      await d.setSetting(_sunmiPaperKey, '1');
      if (mm != c.paperMm) await save(c.copyWith(paperMm: mm));
    } catch (_) {}
  }

  Future<PrinterConfig> load() async {
    await autoSelectSunmi();
    await _fixSunmiPaper();
    return _loadRaw();
  }

  Future<void> save(PrinterConfig c) async => await db?.setSetting(_key, jsonEncode(c.toJson()));

  /// 2026-12-13 («Вид чека»): вид печатного чека; нет базы, пусто или испорчено — стандартный (чек как до редактора).
  Future<ReceiptStyle> loadStyle() async {
    try {
      return ReceiptStyle.fromJson(await db?.getSetting(_styleKey));
    } catch (_) {
      return ReceiptStyle.standard;
    }
  }

  /// Стандартный вид хранится пустой строкой — так «Вернуть как было» не оставляет следов.
  Future<void> saveStyle(ReceiptStyle s) async => await db?.setSetting(_styleKey, s.isStandard ? '' : s.toJsonString());

  static PrinterException _fromPlatform(PlatformException e) {
    final p = PrinterProblem.values.where((x) => x.name == e.code).firstOrNull ?? PrinterProblem.io;
    // 2026-10-22 (мобилка, админ): П6 — MainActivity.kt кладёт в details «sent», если байты начали уходить.
    return PrinterException(p, e.message ?? '', e.details == 'sent');
  }

  /// [stalledOnTimeout] — для печати: нет ответа в срок не значит «не напечатано» (задание могло дойти до принтера),
  /// поэтому вместо «не отвечает» с повтором — [PrinterProblem.stalled] с sent = true, и повтора нет.
  Future<T> _call<T>(String method, [Map<String, Object?>? args, Duration timeout = const Duration(seconds: 25), bool stalledOnTimeout = false]) async {
    if (!Platform.isAndroid) throw const PrinterException(PrinterProblem.btUnsupported);
    try {
      final r = await _channel.invokeMethod<T>(method, args).timeout(timeout);
      return r as T;
    } on PlatformException catch (e) {
      throw _fromPlatform(e);
    } on MissingPluginException {
      throw const PrinterException(PrinterProblem.btUnsupported);
    } on TimeoutException {
      // 2026-11-05 (М5-01): раньше после 25 с ставился повтор в ту же очередь, а Kotlin ещё подключался и печатал первый чек
      if (stalledOnTimeout) throw const PrinterException(PrinterProblem.stalled, '', true);
      throw const PrinterException(PrinterProblem.timeout);
    }
  }

  /// 2026-11-05 (М5-01): срок ожидания ответа Android на печать по Bluetooth — заведомо больше срока самого Android
  /// (подключение до 15 с + запись + хвост), чтобы «нет ответа» означало настоящий зависший канал, а не медленное подключение.
  @visibleForTesting
  static Duration btTimeout(int bytes) => Duration(seconds: 45 + bytes ~/ 2000);

  int _jobSeq = 0;

  /// Bluetooth: включён ли и есть ли разрешение (Android 12+ — «Устройства поблизости»).
  Future<({bool supported, bool enabled, bool permission})> btState() async {
    final m = await _call<Map>('btState');
    return (supported: m['supported'] == true, enabled: m['enabled'] == true, permission: m['permission'] == true);
  }

  /// Запросить разрешение Bluetooth (окно Android); true — дали.
  Future<bool> requestBtPermission({bool scan = false}) async => await _call<bool>('btRequestPermission', {'scan': scan}, const Duration(minutes: 2)) == true;

  /// 2026-12-13: перед печатью по Bluetooth — разрешение и включение. Нет разрешения / выключен — [PrinterException] с понятной причиной (после запроса включения —
  /// «Bluetooth выключен»: кассир нажмёт печать ещё раз). Общее для «Вида чека» и печати этикеток.
  Future<void> ensureBluetooth() async {
    final st = await btState();
    if (!st.supported) throw const PrinterException(PrinterProblem.btUnsupported);
    if (!st.permission && !await requestBtPermission()) throw const PrinterException(PrinterProblem.noPermission);
    if (!(await btState()).enabled) {
      await enableBt();
      throw const PrinterException(PrinterProblem.btOff);
    }
  }

  /// Окно Android «Включить Bluetooth?».
  Future<void> enableBt() => _call<Object?>('btEnable');

  /// Настройки Bluetooth телефона — сопряжение принтера (PIN обычно 0000 или 1234).
  Future<void> openBtSettings() => _call<Object?>('btSettings');

  /// 2026-11-05 (М5-06): включено ли «Местоположение» — до Android 12 без него поиск новых Bluetooth-устройств ничего не находит.
  Future<bool> locationOn() async => await _call<bool>('btLocationOn') != false;

  /// Настройки «Местоположение» телефона.
  Future<void> openLocationSettings() => _call<Object?>('locationSettings');

  /// Сопряжённые устройства и (если [discover]) найденные поиском за ~8 с. Принтеры — первыми.
  Future<List<PrinterDevice>> btDevices({bool discover = false}) async {
    final list = await _call<List>('btDevices', {'discover': discover}, const Duration(seconds: 30));
    final out = [
      for (final e in list.whereType<Map>())
        PrinterDevice(
          e['address']?.toString() ?? '',
          (e['name']?.toString() ?? '').isEmpty ? (e['address']?.toString() ?? '') : e['name'].toString(),
          paired: e['paired'] == true,
          isPrinter: e['printer'] == true,
        ),
    ];
    out.sort((a, b) => (b.isPrinter ? 2 : 0) + (b.paired ? 1 : 0) - (a.isPrinter ? 2 : 0) - (a.paired ? 1 : 0));
    return out;
  }

  /// USB-устройства, подключённые через OTG; принтеры (класс 7 или с выходом bulk) — первыми.
  Future<List<PrinterDevice>> usbDevices() async {
    final list = await _call<List>('usbDevices');
    final out = [
      for (final e in list.whereType<Map>())
        PrinterDevice(e['device']?.toString() ?? '', e['name']?.toString() ?? '', isPrinter: e['printer'] == true),
    ];
    out.sort((a, b) => (b.isPrinter ? 1 : 0) - (a.isPrinter ? 1 : 0));
    return out;
  }

  /// Поиск сетевых принтеров: порт 9100 во всей подсети телефона (/24), по 48 адресов сразу, ~0,4 с на адрес.
  Future<List<PrinterDevice>> scanNetwork({int port = 9100}) async {
    final prefixes = <String>{};
    for (final ni in await NetworkInterface.list(type: InternetAddressType.IPv4)) {
      for (final a in ni.addresses) {
        final p = a.address.split('.');
        if (p.length == 4 && !a.isLoopback) prefixes.add('${p[0]}.${p[1]}.${p[2]}');
      }
    }
    final found = <PrinterDevice>[];
    for (final prefix in prefixes) {
      final hosts = [for (var i = 1; i < 255; i++) '$prefix.$i'];
      for (var i = 0; i < hosts.length; i += 48) {
        await Future.wait(
          hosts.skip(i).take(48).map((h) async {
            try {
              final s = await Socket.connect(h, port, timeout: const Duration(milliseconds: 400));
              s.destroy();
              found.add(PrinterDevice(h, '$h:$port'));
            } catch (_) {
              // нет принтера по этому адресу
            }
          }),
        );
      }
    }
    return found;
  }

  /// Отправить байты на принтер; при обрыве — ещё одна попытка через секунду (принтер мог «спать»).
  /// 2026-10-22 (мобилка, админ): П6 — повтор только если ни один байт не ушёл: обрыв посреди чека раньше давал
  /// второй (целый) чек и второй импульс ящика.
  Future<void> send(PrinterConfig c, Uint8List bytes) => _enqueue(() => _send(c, bytes));

  Future<void> _send(PrinterConfig c, Uint8List bytes) async {
    if (!c.ready) throw const PrinterException(PrinterProblem.notConfigured);
    PrinterException? last;
    for (var attempt = 0; attempt < 2; attempt++) {
      try {
        await (sendOverride ?? _sendOnce)(c, bytes);
        return;
      } on PrinterException catch (e) {
        last = e;
        // настройка или разрешение — повтор не поможет; байты ушли (или исход неизвестен) — повтор напечатает второй чек
        if (e.sent ||
            const {PrinterProblem.btOff, PrinterProblem.noPermission, PrinterProblem.btUnsupported, PrinterProblem.bleOnly, PrinterProblem.usbDenied, PrinterProblem.notConfigured, PrinterProblem.stalled}
                .contains(e.problem)) {
          rethrow;
        }
        await Future<void>.delayed(retryDelay);
      }
    }
    throw last!;
  }

  /// 2026-12-13 (пакет В): срок подключения к сетевому принтеру (ТЗ «режим кассы»: ≤ 3 с).
  static const netConnectTimeout = Duration(seconds: 3);

  /// Пауза перед повтором (в тестах — ноль).
  Duration retryDelay = const Duration(seconds: 1);

  Future<void> _sendOnce(PrinterConfig c, Uint8List bytes) async {
    switch (c.kind) {
      case PrinterKind.network:
        Socket? s;
        // 2026-10-22 (мобилка, админ): П6 — после подключения байты считаются ушедшими (повтор не нужен).
        var connected = false;
        try {
          // 2026-12-13 (режим кассы для терминалов, пакет В): подключение к сетевому принтеру — не дольше 3 с (было 5), дальше «не отвечает»
          s = await Socket.connect(c.address.trim(), c.port, timeout: netConnectTimeout);
          connected = true;
          s.add(bytes);
          await s.flush().timeout(const Duration(seconds: 10));
          await s.close().timeout(const Duration(seconds: 5));
        } on TimeoutException {
          throw PrinterException(PrinterProblem.timeout, '', connected);
        } on SocketException catch (e) {
          final code = e.osError?.errorCode ?? 0;
          // 111 / 10061 — порт закрыт; иначе (нет маршрута, тайм-аут) — принтер не отвечает
          throw PrinterException(code == 111 || code == 10061 ? PrinterProblem.refused : PrinterProblem.timeout, e.message, connected);
        } finally {
          s?.destroy();
        }
      case PrinterKind.bluetooth:
        // 2026-11-05 (М5-01): задание с номером — по таймауту Dart говорит Android «не начинай», а сам не повторяет
        final job = ++_jobSeq;
        try {
          await _call<Object?>('btPrint', {'address': c.address, 'data': bytes, 'job': job}, btTimeout(bytes.length), true);
        } on PrinterException catch (e) {
          if (e.problem == PrinterProblem.stalled) unawaited(_call<Object?>('btCancel', {'job': job}).then<Object?>((_) => null, onError: (_) => null));
          rethrow;
        }
      case PrinterKind.usb:
        await _call<Object?>('usbPrint', {'device': c.address, 'data': bytes}, const Duration(minutes: 1), true);
      case PrinterKind.none:
        throw const PrinterException(PrinterProblem.notConfigured);
    }
  }

  /// [afterSale] — печать сразу после продажи: при включённом ящике и наличной оплате в том же задании импульс ящика
  /// (один раз на чек). 2026-10-22 (мобилка, админ): П6 — двойное нажатие «Печать», пока чек печатается, не даёт второй чек.
  /// 2026-12-13 («Вид чека»): [style] — вид чека (не задан — сохранённый на устройстве); копии ([ReceiptStyle.copies]) идут подряд, ящик — один раз, после последней;
  /// сбой на второй и следующей копии помечается «часть ушла» ([PrinterException.sent]) — первая копия уже вышла, повтор не нужен.
  Future<void> printReceipt(Receipt r, {PrinterConfig? config, bool afterSale = false, ReceiptStyle? style}) {
    final key = _receiptKey(r);
    final running = _inflight[key];
    if (running != null) return running;
    final f = () async {
      final c = config ?? await load();
      final st = (style ?? await loadStyle()).normalized();
      final drawer = afterSale && c.drawer && receiptNeedsDrawer(r) && !_drawerDone.contains(key);
      // 2026-11-05 (волна 0-D, М5-05): встроенный принтер Sunmi — текстом средствами Sunmi (все буквы); только на SUNMI и по настройке
      if (await _useSunmi(c)) {
        // 2026-12-13 (редактор чека): QR стоит там, где блок «QR» шаблона — после стольких-то строк
        final parts = receiptParts(r, lineWidth(c.paperMm), style: st, qr: c.qr);
        final lines = parts.whereType<PrintLine>().toList();
        final qrAt = parts.indexWhere((p) => p is ReceiptQrPart);
        final qrData = qrAt < 0 ? null : (parts[qrAt] as ReceiptQrPart).data;
        final qrAfter = qrAt < 0 ? null : parts.take(qrAt).whereType<PrintLine>().length;
        for (var copy = 0; copy < st.copies; copy++) {
          final last = copy == st.copies - 1;
          try {
            await _enqueue(() => SunmiBuiltIn.printLines(lines, qr: qrData, drawer: drawer && last, cut: c.paperMm >= 80, qrAfter: qrAfter));
          } on PrinterException catch (e) {
            if (copy > 0) throw PrinterException(e.problem, e.detail, true);
            rethrow;
          }
        }
        if (drawer) _drawerDone.add(key);
        return;
      }
      try {
        await send(c, receiptToEscPos(r, paperMm: c.paperMm, codepage: c.codepage, codeTable: c.codeTable, qr: c.qr, openDrawer: drawer, drawerPin: c.drawerPin, style: st));
      } on PrinterException catch (e) {
        // 2026-11-05 (аудит №4, М6-28): часть байтов (с импульсом ящика) уже ушла или принтер завис — «Повторить печать» не должна открывать ящик второй раз
        if (drawer && (e.sent || e.problem == PrinterProblem.stalled)) _drawerDone.add(key);
        rethrow;
      }
      if (drawer) _drawerDone.add(key);
    }();
    _inflight[key] = f;
    return f.whenComplete(() => _inflight.remove(key));
  }

  /// 2026-10-22 (мобилка, админ): П6 — ящик после продажи без печати чека (автопечать выключена).
  Future<void> drawerAfterSale(Receipt r, PrinterConfig c) async {
    final key = _receiptKey(r);
    if (!c.ready || !c.drawer || !receiptNeedsDrawer(r) || _drawerDone.contains(key)) return;
    _drawerDone.add(key);
    if (await _useSunmi(c)) return _enqueue(SunmiBuiltIn.openDrawer);
    await send(c, drawerPulse(pin: c.drawerPin));
  }

  /// 2026-12-13: документ строками (отчёты смены, внесение/изъятие). Встроенный Sunmi байты ESC/POS не принимает — ему те же строки.
  Future<void> printDoc(PrinterConfig c, List<PrintLine> Function(int width) lines, Uint8List Function() escPos) async {
    if (await _useSunmi(c)) return _enqueue(() => SunmiBuiltIn.printLines(lines(lineWidth(c.paperMm)), cut: c.paperMm >= 80));
    return send(c, escPos());
  }

  /// Идти ли печатью через встроенный принтер Sunmi: настройка включена И телефон — Sunmi.
  Future<bool> _useSunmi(PrinterConfig c) async => c.sunmi && await SunmiBuiltIn.isSunmi();

  /// Кнопка «Открыть ящик» в настройках.
  Future<void> openDrawerTest(PrinterConfig c) async {
    if (await _useSunmi(c)) return _enqueue(SunmiBuiltIn.openDrawer);
    return send(c, drawerPulse(pin: c.drawerPin));
  }

  Future<void> printTest(PrinterConfig c, {String title = 'NurCRM'}) async {
    if (await _useSunmi(c)) {
      // 2026-11-05 (М5-05): проверка всех букв, включая кыргызские и турецкие
      // 2026-12-13: линейка во всю ширину — сразу видно, та ли лента выбрана; в конце отрезка, как у чека
      final w = lineWidth(c.paperMm);
      return _enqueue(
        () => SunmiBuiltIn.printLines([
          PrintLine(title, bold: true, center: true),
          PrintLine('${c.paperMm} мм: $w знаков', center: true),
          PrintLine(List.generate(w, (i) => '${(i + 1) % 10}').join()),
          const PrintLine('ң ө ү ş ğ ё Ж'),
          const PrintLine('NurCRM · Sunmi', center: true),
        ], cut: c.paperMm >= 80),
      );
    }
    return send(c, testPage(paperMm: c.paperMm, codepage: c.codepage, codeTable: c.codeTable, title: title));
  }
}

final printerProvider = Provider((ref) => PrinterService(ref.watch(databaseProvider)));
