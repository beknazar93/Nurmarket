import 'cas.dart';
import 'dahua_tm.dart';
import 'massak.dart';
import 'rongta_udp.dart';
import 'scale_log.dart';
import 'scale_store.dart';
import 'shtrikh_print.dart';

/// 2026-12-13 (режим кассы для терминалов, пакет Г): «Проверить связь» с весами. Ничего не записывает в товары и не стирает:
///  • TM-30F — TCP 4001 и чтение PLU №1 («!0U0001A»): весы ничего не меняют;
///  • Rongta — те же два шага, что у отправки: TCP 4001 с чтением PLU №1 («!0V» отвечает как TM-30F) и «подключиться / отключиться» по UDP 5001
///    (как «Проверка порта» RLS1000; с пакетом подключения уходят дата и время телефона — как у кассы ПК).
///  • CAS — TCP 20304 и команда «RN» (чтение состояния): весы ничего не меняют (знаки цены сверяются с настройкой);
///  • Масса-К — TCP 5001 и команды чтения: серийный номер, состояние файлов, масса;
///  • Штрих-ПРИНТ — UDP 1111: «тип устройства» и «состояние» (без пароля) и звуковой сигнал (как «Проверить весы» кассы ПК; пароль в проверке не участвует).
class ScaleCheck {
  /// TCP 4001 (TM-30F: порт профиля). null — у CAS, Масса-К и Штрих-ПРИНТ этого шага нет.
  final DahuaTmCheckResult? tm;

  /// Rongta: UDP 5001. null — у остальных этого шага нет.
  final RongtaUdpResult? udp;

  /// CAS / Масса-К / Штрих-ПРИНТ — итог проверки своей марки.
  final CasStatusResult? cas;
  final MassaKCheckResult? massak;
  final ShtrikhCheckResult? shtrikh;
  const ScaleCheck({this.tm, this.udp, this.cas, this.massak, this.shtrikh});

  bool get tmOk => tm?.ok ?? false;
  bool? get udpOk => udp?.ok;

  /// Всё нужное для отправки отвечает.
  bool get ok {
    if (cas != null) return cas!.ok;
    if (massak != null) return massak!.ok;
    if (shtrikh != null) return shtrikh!.ok;
    return tmOk && (udp == null || udp!.ok);
  }

  /// Что-то отвечает, а что-то нет (для текста «связь частичная»).
  bool get partial => tm != null && !ok && (tmOk || (udp?.ok ?? false));
}

class ScaleChecker {
  final DahuaTmScaleService? Function(ScaleProfile profile)? tmFactory;
  final RongtaUdpScaleService? Function(ScaleProfile profile)? udpFactory;
  final CasScaleService? Function(ScaleProfile profile)? casFactory;
  final MassaKScaleService? Function(ScaleProfile profile)? massaFactory;
  final ShtrikhPrintService? Function(ScaleProfile profile)? shtrikhFactory;
  const ScaleChecker({this.tmFactory, this.udpFactory, this.casFactory, this.massaFactory, this.shtrikhFactory});

  Future<ScaleCheck> check(ScaleProfile profile, {ScaleCancel? cancel, DateTime? now}) async {
    switch (profile.brand) {
      case ScaleBrand.cas:
        final svc = casFactory != null ? casFactory!(profile) : CasScaleService.tryCreate(profile.ip, port: profile.port);
        final r = svc == null ? const CasStatusResult(CasError.badAddress, null, 'address') : await svc.readStatus(cancel: cancel);
        ScaleExchangeLog.add(profile.ip, profile.port, '--', 'проверка связи CAS: ${r.ok ? 'да' : r.error.name}');
        return ScaleCheck(cas: r);
      case ScaleBrand.massak:
        final svc = massaFactory != null ? massaFactory!(profile) : MassaKScaleService.tryCreate(profile.ip, port: profile.port);
        final r = svc == null ? const MassaKCheckResult(MassaKError.badAddress, null, null, null, null, 'address') : await svc.check(cancel: cancel);
        ScaleExchangeLog.add(profile.ip, profile.port, '--', 'проверка связи Масса-К: ${r.ok ? 'да' : r.error.name}');
        return ScaleCheck(massak: r);
      case ScaleBrand.shtrikh:
        final svc = shtrikhFactory != null ? shtrikhFactory!(profile) : ShtrikhPrintService.tryCreate(profile.ip, port: profile.port, password: profile.password ?? ShtrikhPrintProtocol.defaultPassword);
        if (svc == null) return const ScaleCheck(shtrikh: ShtrikhCheckResult(ok: false, errorKind: 'address'));
        try {
          final r = await svc.testConnection(beep: true, cancel: cancel);
          ScaleExchangeLog.add(profile.ip, profile.port, '--', 'проверка связи Штрих-ПРИНТ: ${r.ok ? 'да' : r.errorKind}');
          return ScaleCheck(shtrikh: r);
        } finally {
          svc.dispose();
        }
      case ScaleBrand.rongta:
      case ScaleBrand.tm:
        break;
    }
    final rongta = profile.brand == ScaleBrand.rongta;
    final tmService =
        tmFactory?.call(profile) ??
        DahuaTmScaleService.tryCreate(
          profile.ip,
          port: rongta ? DahuaTmProtocol.defaultPort : profile.port,
          codec: rongta ? DahuaTmNameCodec.rongta : DahuaTmNameCodec.dahua,
        );
    final tm = tmService == null
        ? const DahuaTmCheckResult(connected: false, replied: false, error: DahuaTmError.badAddress)
        : await tmService.testConnection(cancel: cancel);
    RongtaUdpResult? udp;
    if (rongta) {
      final udpService = udpFactory?.call(profile) ?? RongtaUdpScaleService.tryCreate(profile.ip, port: profile.port);
      udp = udpService == null ? const RongtaUdpResult(RongtaUdpError.badAddress, 0, 0, '') : await udpService.connectOnly(now ?? DateTime.now(), cancel: cancel);
    }
    ScaleExchangeLog.add(profile.ip, profile.port, '--', 'проверка связи: TCP ${tm.ok ? 'да' : 'нет'}${udp == null ? '' : ', UDP ${udp.ok ? 'да' : 'нет'}'}');
    return ScaleCheck(tm: tm, udp: udp);
  }
}
