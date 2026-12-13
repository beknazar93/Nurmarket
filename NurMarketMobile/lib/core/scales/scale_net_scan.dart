import 'dart:async';
import 'dart:io';

import 'cas.dart';
import 'massak.dart';
import 'scale_log.dart';
import 'scale_store.dart';
import 'shtrikh_print.dart';

/// 2026-12-13 (режим кассы для терминалов, пакет Г): «Найти весы в сети» — как ScaleNetworkScanner кассы ПК (там 5001 и 4001 проверяются по TCP), но без
/// ping и ARP (на телефоне их нет): перебор подсети телефона (/24) по TCP — порт 4001 («!0V» Dahua TM-30F и Rongta) и 5001 (Rongta). Ничего не
/// записывает ни в какие устройства: только «подключиться и сразу закрыть». Догадка о марке — подсказка, не доказательство: выбор марки подтверждает человек.
/// 2026-12-13 (весы всех марок кассы ПК): добавлены порты новых марок — TCP 20304 (CAS, «подключиться и закрыть»), Штрих-ПРИНТ (UDP 1111: ТОЛЬКО команда чтения «тип устройства»
/// FCh, без пароля, ничего не меняет) и Масса-К (на открытом 5001 — одна команда чтения «серийный номер» 0x90; ответ кадром Масса-К отличает её от Rongta).
enum ScaleGuess { unknown, rongta, tm, cas, massak, shtrikh }

class FoundScale {
  final String ip;
  final bool tcp4001;
  final bool tcp5001;
  final bool tcp20304;

  /// Штрих-ПРИНТ ответил на «тип устройства» (UDP 1111) / Масса-К ответила кадром на «серийный номер» (TCP 5001).
  final bool shtrikh;
  final bool massak;
  const FoundScale(this.ip, {required this.tcp4001, required this.tcp5001, this.tcp20304 = false, this.shtrikh = false, this.massak = false});

  /// Штрих-ПРИНТ или Масса-К ответили по своему протоколу — это точнее порта; 20304 — CAS; 5001 открыт — Rongta (порт связи RLS1000); только 4001 — «!0V»: TM-30F или Rongta
  /// (марку уточняет человек, по умолчанию — TM-30F).
  ScaleGuess get guess => shtrikh
      ? ScaleGuess.shtrikh
      : massak
      ? ScaleGuess.massak
      : tcp20304
      ? ScaleGuess.cas
      : tcp5001
      ? ScaleGuess.rongta
      : (tcp4001 ? ScaleGuess.tm : ScaleGuess.unknown);

  ScaleBrand get brandGuess => switch (guess) {
    ScaleGuess.tm => ScaleBrand.tm,
    ScaleGuess.cas => ScaleBrand.cas,
    ScaleGuess.massak => ScaleBrand.massak,
    ScaleGuess.shtrikh => ScaleBrand.shtrikh,
    _ => ScaleBrand.rongta,
  };

  /// Порт марки по умолчанию для кнопки «Добавить».
  int get portGuess => brandGuess.defaultPort;
}

typedef ScaleProbe = Future<bool> Function(String host, int port, Duration timeout);

class ScaleNetScan {
  ScaleNetScan._();

  static const ports = [4001, 5001, CasProtocol.defaultPort];
  static const parallelism = 48;
  static const timeout = Duration(milliseconds: 700);

  /// Подсети телефона: «192.168.1» для каждого IPv4-адреса (не loopback), как поиск сетевых принтеров.
  static Future<Set<String>> localPrefixes() async {
    final prefixes = <String>{};
    try {
      for (final ni in await NetworkInterface.list(type: InternetAddressType.IPv4)) {
        for (final a in ni.addresses) {
          final p = a.address.split('.');
          if (p.length == 4 && !a.isLoopback) prefixes.add('${p[0]}.${p[1]}.${p[2]}');
        }
      }
    } catch (_) {
      // сеть недоступна — подсетей нет
    }
    return prefixes;
  }

  /// Собственные адреса телефона (их не проверяем).
  static Future<Set<String>> ownAddresses() async {
    final own = <String>{};
    try {
      for (final ni in await NetworkInterface.list(type: InternetAddressType.IPv4)) {
        for (final a in ni.addresses) {
          own.add(a.address);
        }
      }
    } catch (_) {}
    return own;
  }

  static Future<bool> defaultProbe(String host, int port, Duration t) async {
    try {
      final s = await Socket.connect(host, port, timeout: t);
      s.destroy();
      return true;
    } catch (_) {
      return false;
    }
  }

  /// Масса-К: на открытом TCP-порту — одна команда ЧТЕНИЯ «серийный номер» (0x90); true, если пришёл кадр Масса-К (ответ или NACK). Записей и стирания нет.
  static Future<bool> massaProbe(String host, int port, Duration t) async {
    Socket? socket;
    try {
      socket = await Socket.connect(host, port, timeout: t);
      socket.add(MassaKProtocol.buildGetDeviceId());
      await socket.flush();
      final buf = <int>[];
      final done = Completer<bool>();
      final sub = socket.listen(
        (d) {
          buf.addAll(d);
          final r = MassaKProtocol.tryParse(buf);
          if (r.state == MassaKParseState.ok && !done.isCompleted) done.complete(true);
        },
        onError: (Object _) {
          if (!done.isCompleted) done.complete(false);
        },
        onDone: () {
          if (!done.isCompleted) done.complete(false);
        },
        cancelOnError: true,
      );
      final ok = await done.future.timeout(t, onTimeout: () => false);
      await sub.cancel();
      return ok;
    } catch (_) {
      return false;
    } finally {
      socket?.destroy();
    }
  }

  /// Штрих-ПРИНТ: «тип устройства» (FCh, без пароля, только чтение) по UDP; true — это весы.
  static Future<bool> shtrikhProbe(String host, int port, Duration t) async {
    final svc = ShtrikhPrintService.tryCreate(host, port: port, timeout: t, retries: 1);
    if (svc == null) return false;
    try {
      final info = await svc.getDeviceInfo();
      return info.isScale;
    } catch (_) {
      return false;
    } finally {
      svc.dispose();
    }
  }

  /// Перебор адресов [hosts] (по умолчанию — все 1…254 каждой подсети телефона). Возвращает только те, где открыт хотя бы один из портов, по адресу.
  static Future<List<FoundScale>> scan({
    Iterable<String>? hosts,
    ScaleProbe probe = defaultProbe,
    Set<String> exclude = const {},
    void Function(int done, int total)? onProgress,
    ScaleCancel? cancel,
    ScaleProbe? massa,
    ScaleProbe? shtrikh,
  }) async {
    // свои пробы нужны, только если проверка портов настоящая: при подмене [probe] (тесты) в сеть мы не ходим
    final massaProbeFn = massa ?? (identical(probe, defaultProbe) ? massaProbe : null);
    final shtrikhProbeFn = shtrikh ?? (identical(probe, defaultProbe) ? shtrikhProbe : null);
    final list = <String>[];
    if (hosts != null) {
      list.addAll(hosts.where((h) => !exclude.contains(h)));
    } else {
      final own = await ownAddresses();
      for (final prefix in await localPrefixes()) {
        for (var i = 1; i < 255; i++) {
          final h = '$prefix.$i';
          if (!own.contains(h) && !exclude.contains(h)) list.add(h);
        }
      }
    }
    ScaleExchangeLog.add('сеть', 0, '--', 'поиск весов: ${list.length} адресов, TCP ${ports.join(', ')}, UDP ${ShtrikhPrintProtocol.defaultPort}');
    final found = <FoundScale>[];
    var done = 0;
    onProgress?.call(0, list.length);
    for (var i = 0; i < list.length; i += parallelism) {
      if (cancel?.isCancelled ?? false) break;
      final chunk = list.skip(i).take(parallelism).toList();
      await Future.wait(
        chunk.map((h) async {
          final results = await Future.wait(ports.map((p) => probe(h, p, timeout)));
          final udp = shtrikhProbeFn == null ? false : await shtrikhProbeFn(h, ShtrikhPrintProtocol.defaultPort, const Duration(milliseconds: 600));
          final mk = massaProbeFn != null && results[1] ? await massaProbeFn(h, MassaKProtocol.defaultPort, timeout * 2) : false;
          if (results.any((r) => r) || udp) found.add(FoundScale(h, tcp4001: results[0], tcp5001: results[1], tcp20304: results[2], shtrikh: udp, massak: mk));
        }),
      );
      done += chunk.length;
      onProgress?.call(done, list.length);
    }
    found.sort((a, b) => _num(a.ip).compareTo(_num(b.ip)));
    ScaleExchangeLog.add('сеть', 0, '--', 'найдено устройств: ${found.length}');
    return found;
  }

  static int _num(String ip) {
    final p = ip.split('.').map((e) => int.tryParse(e) ?? 0).toList();
    return p.length == 4 ? (p[0] << 24) | (p[1] << 16) | (p[2] << 8) | p[3] : 0;
  }
}
