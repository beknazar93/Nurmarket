import '../../features/scan/barcode_lookup.dart' show ScaleRules;
import 'cas.dart';
import 'dahua_tm.dart';
import 'massak.dart';
import 'plu_planner.dart';
import 'rongta_udp.dart';
import 'scale_log.dart';
import 'scale_price_limits.dart';
import 'scale_store.dart';
import 'shtrikh_print.dart';

/// 2026-12-13 (режим кассы для терминалов, пакет Г): отправка выбранных товаров на весы — порядок как в окне «Весы» кассы ПК (SendToTmAsync):
///  • TM-30F: строки «!0V» (TCP 4001) по одной с ожиданием ответа;
///  • Rongta: шаг 1 — те же строки «!0V» (имя парами; весы Rongta отвечают как TM-30F), шаг 2 — «родная» команда «обновить PLU» (UDP 5001) с ТИПОМ
///    штрихкода (по умолчанию 07) для ВЕСОВЫХ товаров (у штучных тип не трогаем — у них своя структура на самих весах).
/// «Отправлено» ставится ТОЛЬКО по подтверждению весов: ответ на строку «!0V» / пакет 0x02. Обрыв — остановка на первом неподтверждённом, остальные
/// «не отправлены»; повтор безопасен (карточка по номеру ячейки перезаписывается тем же содержимым), «продолжить» шлёт только неподтверждённые.
/// Ничего на весах не стирается: очистка ячеек, этикетки, горячие клавиши и системные параметры не отправляются никогда.
/// 2026-12-13 (весы всех марок кассы ПК): CAS — карточки PLU «WL» по одной с ответом «GL» (TCP 20304, на живых весах не проверено); Масса-К — две одиночные записи
/// (товар и PLU) на товар, «принят» после ответа на обе (TCP 5001, не проверено); Штрих-ПРИНТ — блоки 55h по 6 (UDP 1111, знаки цены читаются с самих весов) с быстрой
/// загрузкой 56h. Очистка ячеек и клавиши этой отправкой не пишутся никогда — их шлёт только отдельное действие после подтверждения человека (scale_erase.dart).

enum ScaleItemState {
  /// Ещё не дошли до товара (или остановлено до него).
  waiting,

  /// Идёт отправка.
  sending,

  /// Подтверждено весами целиком.
  ok,

  /// Часть записана: название и цена приняты (шаг 1), а тип штрихкода весы не подтвердили (Rongta) — повторить.
  partial,

  /// Весы не приняли / нет связи на этом товаре.
  failed,

  /// Товар не отправлялся: проверка перед отправкой не пропустила.
  skipped,
}

enum ScaleItemReason {
  none,
  noPlu,
  pluTooLong,
  duplicatePlu,
  priceZero,
  priceTooHigh,
  nameRejected,
  invalid,
  notReached,
  connectFailed,
  noReply,
  rejected,
  connectionLost,
  sendFailed,
  cancelled,
  typeNotWritten,

  /// Масса-К: штучный товар пока не отправляется (как в кассе ПК).
  pieceNotSupported,

  /// Штрих-ПРИНТ: весы заняты (меню или ввод) — записи не уходили.
  busy,

  /// Штрих-ПРИНТ: пароль не подошёл — отправка остановлена сразу (весы считают неудачные попытки).
  password,

  /// CAS: эта модель в кассе ПК получает только файл для CL-Works — по сети не отправляется.
  modelNoNetwork,

  /// Весы ответили кодом ошибки (в [ScaleItemResult.detail] — номер).
  scaleError,
}

class ScaleItemResult {
  final ScaleItemState state;
  final ScaleItemReason reason;
  final String detail;
  const ScaleItemResult(this.state, [this.reason = ScaleItemReason.none, this.detail = '']);
  bool get ok => state == ScaleItemState.ok;
  bool get needsResend => state == ScaleItemState.partial || state == ScaleItemState.failed || state == ScaleItemState.waiting;
}

class ScaleSendReport {
  /// id товара → итог.
  final Map<String, ScaleItemResult> items;

  /// Подтверждённые весами целиком: id → запись «что на весах» (вызывающий кладёт в профиль).
  final Map<String, ScaleSentPlu> confirmed;

  /// У кого сменился номер ячейки (старая ячейка осталась на весах — ничего не стирается).
  final List<ScalePluMove> moves;

  /// Общая причина остановки (нет связи с весами, отмена) — для строки итога; none — всё прошло или остановки не было.
  final ScaleItemReason stopReason;

  /// Rongta: шаг 2 (тип штрихкода) выполнялся и закончился так.
  final RongtaUdpError? udpError;
  const ScaleSendReport({required this.items, required this.confirmed, required this.moves, required this.stopReason, this.udpError});

  int get okCount => items.values.where((r) => r.ok).length;
  int get skippedCount => items.values.where((r) => r.state == ScaleItemState.skipped).length;
  int get failedCount => items.values.where((r) => r.state == ScaleItemState.failed || r.state == ScaleItemState.partial).length;
  int get waitingCount => items.values.where((r) => r.state == ScaleItemState.waiting).length;
  bool get allOk => items.isNotEmpty && items.values.every((r) => r.ok);
}

typedef ScaleProgress = void Function(int done, int total, Map<String, ScaleItemResult> items);

class ScaleSender {
  /// Для тестов и стенда: как создать сервис «!0V» (по умолчанию — IP и порт из профиля; у Rongta порт 4001).
  final DahuaTmScaleService? Function(ScaleProfile profile)? tmFactory;
  final RongtaUdpScaleService? Function(ScaleProfile profile)? udpFactory;
  final CasScaleService? Function(ScaleProfile profile)? casFactory;
  final MassaKScaleService? Function(ScaleProfile profile)? massaFactory;
  final ShtrikhPrintService? Function(ScaleProfile profile)? shtrikhFactory;
  const ScaleSender({this.tmFactory, this.udpFactory, this.casFactory, this.massaFactory, this.shtrikhFactory});

  DahuaTmScaleService? _tm(ScaleProfile p) {
    if (tmFactory != null) return tmFactory!(p);
    return p.brand == ScaleBrand.rongta
        ? DahuaTmScaleService.tryCreate(p.ip, port: DahuaTmProtocol.defaultPort, codec: DahuaTmNameCodec.rongta)
        : DahuaTmScaleService.tryCreate(p.ip, port: p.port, codec: DahuaTmNameCodec.dahua);
  }

  RongtaUdpScaleService? _udp(ScaleProfile p) => udpFactory != null ? udpFactory!(p) : RongtaUdpScaleService.tryCreate(p.ip, port: p.port);

  static ScaleItemReason _reasonOfKind(ScalePreflightKind k) => switch (k) {
    ScalePreflightKind.noPlu => ScaleItemReason.noPlu,
    ScalePreflightKind.pluTooLong => ScaleItemReason.pluTooLong,
    ScalePreflightKind.duplicatePlu => ScaleItemReason.duplicatePlu,
    ScalePreflightKind.priceZero => ScaleItemReason.priceZero,
    ScalePreflightKind.priceTooHigh => ScaleItemReason.priceTooHigh,
    ScalePreflightKind.nameRejected => ScaleItemReason.nameRejected,
    _ => ScaleItemReason.invalid,
  };

  static ScaleItemReason _reasonOfTm(DahuaTmError e) => switch (e) {
    DahuaTmError.connectFailed || DahuaTmError.badAddress => ScaleItemReason.connectFailed,
    DahuaTmError.noReply => ScaleItemReason.noReply,
    DahuaTmError.connectionLost => ScaleItemReason.connectionLost,
    DahuaTmError.sendFailed => ScaleItemReason.sendFailed,
    DahuaTmError.cancelled => ScaleItemReason.cancelled,
    DahuaTmError.none => ScaleItemReason.none,
  };

  static ScaleItemReason _reasonOfUdp(RongtaUdpError e) => switch (e) {
    RongtaUdpError.noReply => ScaleItemReason.noReply,
    RongtaUdpError.rejected => ScaleItemReason.rejected,
    RongtaUdpError.sendFailed => ScaleItemReason.sendFailed,
    RongtaUdpError.cancelled => ScaleItemReason.cancelled,
    RongtaUdpError.badAddress => ScaleItemReason.connectFailed,
    RongtaUdpError.none => ScaleItemReason.none,
  };

  /// Отправить [selected] на [profile]. [onProgress] — после каждого подтверждённого товара. Не бросает исключений: любой сбой попадает в итог по товарам.
  /// [onConfirmed] — сразу по подтверждению весов (экран сохраняет «что на весах» по ходу: обрыв приложения не теряет принятое).
  Future<ScaleSendReport> send(
    ScaleProfile profile,
    List<ScaleProduct> selected, {
    ScaleProgress? onProgress,
    void Function(String id, ScaleSentPlu sent)? onConfirmed,
    ScaleCancel? cancel,
    DateTime? now,
  }) async {
    switch (profile.brand) {
      case ScaleBrand.cas:
        return _sendCas(profile, selected, onProgress: onProgress, onConfirmed: onConfirmed, cancel: cancel, now: now);
      case ScaleBrand.massak:
        return _sendMassaK(profile, selected, onProgress: onProgress, onConfirmed: onConfirmed, cancel: cancel, now: now);
      case ScaleBrand.shtrikh:
        return _sendShtrikh(profile, selected, onProgress: onProgress, onConfirmed: onConfirmed, cancel: cancel, now: now);
      case ScaleBrand.rongta:
      case ScaleBrand.tm:
        break;
    }
    final rongta = profile.brand == ScaleBrand.rongta;
    final items = <String, ScaleItemResult>{for (final p in selected) p.id: const ScaleItemResult(ScaleItemState.waiting)};
    final confirmed = <String, ScaleSentPlu>{};
    final stamp = (now ?? DateTime.now()).millisecondsSinceEpoch;
    ScaleItemReason stop = ScaleItemReason.none;
    RongtaUdpError? udpError;

    void confirm(String id, ScaleProduct p) {
      final sent = _sent(p, profile, stamp);
      confirmed[id] = sent;
      onConfirmed?.call(id, sent);
    }

    ScaleSendReport finish() {
      final moves = ScalePluPlanner.planMoves(profile.sent, {for (final e in confirmed.entries) e.key: e.value.plu});
      return ScaleSendReport(items: items, confirmed: confirmed, moves: moves, stopReason: stop, udpError: udpError);
    }

    // 1. Проверка перед отправкой: товар с ошибкой не уходит, остальные идут (номера закреплены за товарами, сдвига ячеек нет).
    final issues = ScalePreflight.check(selected, priceDecimals: profile.pricePoint, rongta: rongta);
    final listLevel = issues.where((i) => i.productId == null && i.severity == ScalePreflightSeverity.error);
    if (listLevel.isNotEmpty) {
      for (final p in selected) {
        items[p.id] = const ScaleItemResult(ScaleItemState.skipped, ScaleItemReason.invalid);
      }
      return finish();
    }
    final blocked = <String, ScalePreflightIssue>{};
    for (final i in issues) {
      if (i.blocks && !blocked.containsKey(i.productId)) blocked[i.productId!] = i;
    }
    final records = <DahuaTmPlu>[];
    final ids = <String>[];
    final byId = {for (final p in selected) p.id: p};
    for (final p in selected) {
      final issue = blocked[p.id];
      if (issue != null) {
        items[p.id] = ScaleItemResult(ScaleItemState.skipped, _reasonOfKind(issue.kind), issue.detail);
        continue;
      }
      final plu = DahuaTmPlu(
        pluNumber: p.plu!,
        productCode: p.plu!, // код в штрихкоде = номер PLU (как в кассе ПК: «Код в ШК» пуст — код идёт за номером ячейки)
        price: p.price,
        weighMode: p.weighed ? DahuaTmWeighMode.weighed : DahuaTmWeighMode.piece,
        shelfLifeDays: profile.shelfLifeDays.clamp(0, 999),
        barcodePrefix: profile.barcodePrefix.clamp(0, 99),
        name: p.name,
      );
      final problem = DahuaTmProtocol.validate(plu, profile.pricePoint);
      if (problem != DahuaTmPluProblem.none) {
        items[p.id] = ScaleItemResult(ScaleItemState.skipped, problem == DahuaTmPluProblem.priceDoesNotFit ? ScaleItemReason.priceTooHigh : ScaleItemReason.invalid, problem.name);
        continue;
      }
      records.add(plu);
      ids.add(p.id);
    }
    if (records.isEmpty) return finish();

    // 2. Шаг 1: «!0V» по одной строке.
    final tm = _tm(profile);
    if (tm == null) {
      for (final id in ids) {
        items[id] = const ScaleItemResult(ScaleItemState.failed, ScaleItemReason.connectFailed);
      }
      stop = ScaleItemReason.connectFailed;
      return finish();
    }
    for (final id in ids) {
      items[id] = const ScaleItemResult(ScaleItemState.sending);
    }
    onProgress?.call(0, records.length, items);
    DahuaTmUploadResult up;
    try {
      up = await tm.uploadPlus(
        records,
        profile.pricePoint,
        cancel: cancel,
        onProgress: (done, total, plu) {
          // у Rongta весовой товар считается готовым только после шага 2 (тип штрихкода); штучный и всё у TM-30F — сразу
          final id = ids[done - 1];
          if (!rongta || !byId[id]!.weighed) {
            items[id] = const ScaleItemResult(ScaleItemState.ok);
            confirm(id, byId[id]!);
          } else {
            items[id] = const ScaleItemResult(ScaleItemState.sending, ScaleItemReason.typeNotWritten);
          }
          onProgress?.call(done, total, items);
        },
      );
    } catch (e) {
      ScaleExchangeLog.add(profile.ip, profile.port, 'ERR', '$e');
      for (final id in ids) {
        if (items[id]!.state == ScaleItemState.sending && !rongta) items[id] = const ScaleItemResult(ScaleItemState.failed, ScaleItemReason.sendFailed);
      }
      stop = ScaleItemReason.sendFailed;
      return finish();
    }
    if (up.error != DahuaTmError.none) stop = _reasonOfTm(up.error);
    for (var i = up.confirmed; i < ids.length; i++) {
      // на котором остановились — «не принят», остальные — «не дошли»
      items[ids[i]] = i == up.confirmed && up.error != DahuaTmError.none && up.error != DahuaTmError.cancelled
          ? ScaleItemResult(ScaleItemState.failed, _reasonOfTm(up.error), up.detail)
          : ScaleItemResult(ScaleItemState.waiting, up.error == DahuaTmError.cancelled ? ScaleItemReason.cancelled : ScaleItemReason.notReached);
    }

    // 3. Rongta, шаг 2: тип штрихкода в карточки подтверждённых ВЕСОВЫХ товаров (UDP 5001).
    if (rongta) {
      final cardIds = <String>[];
      final cards = <RongtaUdpPlu>[];
      for (var i = 0; i < up.confirmed; i++) {
        if (records[i].weighMode != DahuaTmWeighMode.weighed) continue;
        cardIds.add(ids[i]);
        cards.add(RongtaUdpProtocol.fromDahua(records[i], profile.pricePoint, profile.barcodeType));
      }
      if (cards.isNotEmpty) {
        final udp = _udp(profile);
        RongtaUdpResult? res;
        if (udp != null) {
          try {
            res = await udp.updatePlus(
              cards,
              now ?? DateTime.now(),
              cancel: cancel,
              onPacket: (donePackets, totalPackets) {
                final upto = (donePackets * RongtaUdpProtocol.recordsPerPacket).clamp(0, cards.length);
                for (var k = 0; k < upto; k++) {
                  final id = cardIds[k];
                  if (!items[id]!.ok) {
                    items[id] = const ScaleItemResult(ScaleItemState.ok);
                    confirm(id, byId[id]!);
                  }
                }
                onProgress?.call(items.values.where((r) => r.ok).length, records.length, items);
              },
            );
          } catch (e) {
            ScaleExchangeLog.add(profile.ip, profile.port, 'ERR', '$e');
          }
        }
        udpError = res?.error ?? RongtaUdpError.sendFailed;
        // подтверждены — первые res.records карточек; остальные — «название и цена записаны, тип штрихкода нет»
        final okCards = res?.records ?? 0;
        for (var k = 0; k < cardIds.length; k++) {
          final id = cardIds[k];
          if (k < okCards) {
            if (!items[id]!.ok) {
              items[id] = const ScaleItemResult(ScaleItemState.ok);
              confirm(id, byId[id]!);
            }
          } else {
            items[id] = ScaleItemResult(ScaleItemState.partial, ScaleItemReason.typeNotWritten, res == null ? '' : _reasonOfUdp(res.error).name);
          }
        }
        if (udpError != RongtaUdpError.none && stop == ScaleItemReason.none) stop = _reasonOfUdp(udpError);
      }
    }
    return finish();
  }

  ScaleSentPlu _sent(ScaleProduct p, ScaleProfile profile, int stamp, {int? decimals}) =>
      ScaleSentPlu(plu: p.plu!, name: p.name, sig: ScalePluPlanner.signature(p, p.plu!, decimals ?? profile.pricePoint), at: stamp);

  // ------------------------------------------------------------------ общее для CAS, Масса-К и Штрих-ПРИНТ

  /// Замечания проверки перед отправкой для экрана (до нажатия «Отправить») — те же правила по маркам, что при самой отправке.
  static List<ScalePreflightIssue> issuesFor(ScaleProfile profile, List<ScaleProduct> selected) {
    switch (profile.brand) {
      case ScaleBrand.cas:
        return ScalePreflight.check(selected, maxPlu: maxCodeByLayout(), priceDecimals: profile.pricePoint, maxProducts: 0, maxUnits: CasProtocol.maxPriceUnits);
      case ScaleBrand.massak:
        return ScalePreflight.check(selected, maxPlu: maxCodeByLayout(), priceDecimals: 2, maxProducts: 0, maxUnits: MassaKProtocol.maxPriceUnits);
      case ScaleBrand.shtrikh:
        return ScalePreflight.check(selected, maxPlu: 999999, priceDecimals: 2, maxProducts: 0, maxUnits: ShtrikhPrintProtocol.maxPriceMde);
      case ScaleBrand.rongta:
      case ScaleBrand.tm:
        return ScalePreflight.check(selected, priceDecimals: profile.pricePoint, rongta: profile.brand == ScaleBrand.rongta);
    }
  }

  /// Раскладка этикеток компании: «code» — код в штрихкоде 6 цифр, иначе (plu / не задана) — 5 цифр; PLU = код в штрихкоде (как в кассе ПК).
  static int maxCodeByLayout([ScaleRules? rules]) => (rules ?? ScaleRules.current).layout == 'code' ? 999999 : 99999;

  /// Проверка перед отправкой (как ScalePreflight кассы ПК): товар с ошибкой не уходит, остальные идут. Возвращает: отчёт «всё пропущено» (если ошибка уровня
  /// списка) либо null и [blocked] по товарам.
  ({Map<String, ScaleItemResult> items, List<ScaleProduct> usable, bool listError}) _preflight(
    List<ScaleProduct> selected, {
    required int maxPlu,
    required int priceDecimals,
    required int maxUnits,
    int maxProducts = 0,
    Set<String> skipPiece = const {},
  }) {
    final items = <String, ScaleItemResult>{for (final p in selected) p.id: const ScaleItemResult(ScaleItemState.waiting)};
    final issues = ScalePreflight.check(selected, maxPlu: maxPlu, priceDecimals: priceDecimals, maxProducts: maxProducts, maxUnits: maxUnits);
    if (issues.any((i) => i.productId == null && i.severity == ScalePreflightSeverity.error)) {
      for (final p in selected) {
        items[p.id] = const ScaleItemResult(ScaleItemState.skipped, ScaleItemReason.invalid);
      }
      return (items: items, usable: const [], listError: true);
    }
    final blocked = <String, ScalePreflightIssue>{};
    for (final i in issues) {
      if (i.blocks && !blocked.containsKey(i.productId)) blocked[i.productId!] = i;
    }
    final usable = <ScaleProduct>[];
    for (final p in selected) {
      final issue = blocked[p.id];
      if (issue != null) {
        items[p.id] = ScaleItemResult(ScaleItemState.skipped, _reasonOfKind(issue.kind), issue.detail);
      } else if (skipPiece.contains(p.id)) {
        items[p.id] = const ScaleItemResult(ScaleItemState.skipped, ScaleItemReason.pieceNotSupported);
      } else {
        usable.add(p);
      }
    }
    return (items: items, usable: usable, listError: false);
  }

  ScaleSendReport _report(Map<String, ScaleItemResult> items, Map<String, ScaleSentPlu> confirmed, ScaleProfile profile, ScaleItemReason stop) => ScaleSendReport(
    items: items,
    confirmed: confirmed,
    moves: ScalePluPlanner.planMoves(profile.sent, {for (final e in confirmed.entries) e.key: e.value.plu}),
    stopReason: stop,
  );

  /// Не принятые весами после остановки: на котором остановились — «не принят» с причиной [why], остальные — «не дошли».
  void _markRest(Map<String, ScaleItemResult> items, List<String> ids, int accepted, ScaleItemReason why, {String detail = '', bool cancelled = false}) {
    for (var i = accepted; i < ids.length; i++) {
      items[ids[i]] = i == accepted && !cancelled && why != ScaleItemReason.none
          ? ScaleItemResult(ScaleItemState.failed, why, detail)
          : ScaleItemResult(ScaleItemState.waiting, cancelled ? ScaleItemReason.cancelled : ScaleItemReason.notReached);
    }
  }

  // ------------------------------------------------------------------ CAS

  static ScaleItemReason _reasonOfCas(CasError e) => switch (e) {
    CasError.badAddress || CasError.connectFailed => ScaleItemReason.connectFailed,
    CasError.noReply => ScaleItemReason.noReply,
    CasError.rejected => ScaleItemReason.rejected,
    CasError.connectionLost => ScaleItemReason.connectionLost,
    CasError.sendFailed => ScaleItemReason.sendFailed,
    CasError.cancelled => ScaleItemReason.cancelled,
    CasError.none => ScaleItemReason.none,
  };

  Future<ScaleSendReport> _sendCas(ScaleProfile profile, List<ScaleProduct> selected, {ScaleProgress? onProgress, void Function(String, ScaleSentPlu)? onConfirmed, ScaleCancel? cancel, DateTime? now}) async {
    final confirmed = <String, ScaleSentPlu>{};
    final stamp = (now ?? DateTime.now()).millisecondsSinceEpoch;
    if (!profile.networkModel) {
      // CL5500/CL5200/CL7200/LP-1.6: в кассе ПК только файл для CL-Works, по сети карточки не пишутся
      return _report({for (final p in selected) p.id: const ScaleItemResult(ScaleItemState.skipped, ScaleItemReason.modelNoNetwork)}, confirmed, profile, ScaleItemReason.modelNoNetwork);
    }
    final pre = _preflight(selected, maxPlu: maxCodeByLayout(), priceDecimals: profile.pricePoint, maxUnits: CasProtocol.maxPriceUnits);
    final items = pre.items;
    if (pre.usable.isEmpty) return _report(items, confirmed, profile, ScaleItemReason.none);
    final records = <CasPlu>[];
    final ids = <String>[];
    final byId = {for (final p in selected) p.id: p};
    for (final p in pre.usable) {
      final plu = CasPlu(
        department: profile.department,
        pluNumber: p.plu!,
        itemCode: p.plu!, // код в штрихкоде = номер PLU (как в кассе ПК: «Код в ШК» пуст)
        name: p.name,
        weighed: p.weighed,
        unitPriceUnits: CasBarcodeFormat.toUnits(p.price, profile.pricePoint),
        barcodeNumber: profile.barcodeNumber,
        labelNumber: profile.labelNumber,
      );
      final problem = CasProtocol.validate(plu);
      if (problem != CasPluProblem.none) {
        items[p.id] = ScaleItemResult(ScaleItemState.skipped, problem == CasPluProblem.priceDoesNotFit ? ScaleItemReason.priceTooHigh : ScaleItemReason.invalid, problem.name);
        continue;
      }
      records.add(plu);
      ids.add(p.id);
    }
    if (records.isEmpty) return _report(items, confirmed, profile, ScaleItemReason.none);
    final svc = casFactory != null ? casFactory!(profile) : CasScaleService.tryCreate(profile.ip, port: profile.port);
    if (svc == null) {
      for (final id in ids) {
        items[id] = const ScaleItemResult(ScaleItemState.failed, ScaleItemReason.connectFailed);
      }
      return _report(items, confirmed, profile, ScaleItemReason.connectFailed);
    }
    for (final id in ids) {
      items[id] = const ScaleItemResult(ScaleItemState.sending);
    }
    onProgress?.call(0, records.length, items);
    var accepted = 0;
    CasResult res;
    try {
      res = await svc.sendPlus(
        records,
        cancel: cancel,
        onAccepted: (i) {
          final id = ids[i];
          items[id] = const ScaleItemResult(ScaleItemState.ok);
          final s = _sent(byId[id]!, profile, stamp);
          confirmed[id] = s;
          onConfirmed?.call(id, s);
          accepted = i + 1;
          onProgress?.call(accepted, records.length, items);
        },
      );
    } catch (e) {
      ScaleExchangeLog.add(profile.ip, profile.port, 'ERR', '$e');
      res = CasResult(CasError.sendFailed, accepted, 0, '');
    }
    final stop = _reasonOfCas(res.error);
    _markRest(items, ids, accepted, stop, detail: res.scaleErrorNumber > 0 ? '${res.scaleErrorNumber}' : '', cancelled: res.error == CasError.cancelled);
    return _report(items, confirmed, profile, stop);
  }

  // ------------------------------------------------------------------ Масса-К

  static ScaleItemReason _reasonOfMassaK(MassaKError e) => switch (e) {
    MassaKError.badAddress || MassaKError.connectFailed => ScaleItemReason.connectFailed,
    MassaKError.noReply => ScaleItemReason.noReply,
    MassaKError.nack || MassaKError.rejected => ScaleItemReason.rejected,
    MassaKError.sendFailed => ScaleItemReason.sendFailed,
    MassaKError.cancelled => ScaleItemReason.cancelled,
    MassaKError.none => ScaleItemReason.none,
  };

  Future<ScaleSendReport> _sendMassaK(ScaleProfile profile, List<ScaleProduct> selected, {ScaleProgress? onProgress, void Function(String, ScaleSentPlu)? onConfirmed, ScaleCancel? cancel, DateTime? now}) async {
    final confirmed = <String, ScaleSentPlu>{};
    final stamp = (now ?? DateTime.now()).millisecondsSinceEpoch;
    // цена Масса-К — всегда в тыйынах (2 знака), поле до 99 999 999 (999 999,99 сом); штучные товары в кассе ПК пока не отправляются
    final pre = _preflight(
      selected,
      maxPlu: maxCodeByLayout(),
      priceDecimals: 2,
      maxUnits: MassaKProtocol.maxPriceUnits,
      skipPiece: {for (final p in selected) if (!p.weighed) p.id},
    );
    final items = pre.items;
    if (pre.usable.isEmpty) return _report(items, confirmed, profile, ScaleItemReason.none);
    final goods = <(MassaKGoods, int)>[];
    final ids = <String>[];
    final byId = {for (final p in selected) p.id: p};
    for (final p in pre.usable) {
      final g = MassaKGoods(
        id: p.plu!,
        code: '${p.plu}',
        price: p.price,
        piece: false,
        name: p.name,
        barcodePrefix: profile.barcodePrefix.clamp(0, 99),
        shelfLifeMinutes: profile.shelfLifeDays.clamp(0, 999) * 1440,
      );
      final problem = MassaKProtocol.validate(g);
      if (problem != MassaKGoodsProblem.none) {
        items[p.id] = ScaleItemResult(ScaleItemState.skipped, problem == MassaKGoodsProblem.badPrice ? ScaleItemReason.priceTooHigh : ScaleItemReason.invalid, problem.name);
        continue;
      }
      goods.add((g, p.plu!));
      ids.add(p.id);
    }
    if (goods.isEmpty) return _report(items, confirmed, profile, ScaleItemReason.none);
    final svc = massaFactory != null ? massaFactory!(profile) : MassaKScaleService.tryCreate(profile.ip, port: profile.port);
    if (svc == null) {
      for (final id in ids) {
        items[id] = const ScaleItemResult(ScaleItemState.failed, ScaleItemReason.connectFailed);
      }
      return _report(items, confirmed, profile, ScaleItemReason.connectFailed);
    }
    for (final id in ids) {
      items[id] = const ScaleItemResult(ScaleItemState.sending);
    }
    onProgress?.call(0, goods.length, items);
    var accepted = 0;
    MassaKUploadResult res;
    try {
      res = await svc.upload(
        goods,
        latinText: profile.latinNames,
        cancel: cancel,
        onAccepted: (i) {
          final id = ids[i];
          items[id] = const ScaleItemResult(ScaleItemState.ok);
          final s = _sent(byId[id]!, profile, stamp, decimals: 2);
          confirmed[id] = s;
          onConfirmed?.call(id, s);
          accepted = i + 1;
          onProgress?.call(accepted, goods.length, items);
        },
      );
    } catch (e) {
      ScaleExchangeLog.add(profile.ip, profile.port, 'ERR', '$e');
      res = MassaKUploadResult(MassaKError.sendFailed, goods.length, accepted, 0, '');
    }
    final stop = _reasonOfMassaK(res.error);
    _markRest(items, ids, accepted, stop, cancelled: res.error == MassaKError.cancelled);
    return _report(items, confirmed, profile, stop);
  }

  // ------------------------------------------------------------------ Штрих-ПРИНТ

  Future<ScaleSendReport> _sendShtrikh(ScaleProfile profile, List<ScaleProduct> selected, {ScaleProgress? onProgress, void Function(String, ScaleSentPlu)? onConfirmed, ScaleCancel? cancel, DateTime? now}) async {
    final confirmed = <String, ScaleSentPlu>{};
    final stamp = (now ?? DateTime.now()).millisecondsSinceEpoch;
    // номер ПЛУ и цену по таблице и знакам весов проверяет сама выгрузка (знаки цены читаются С ВЕСОВ, как в кассе ПК); здесь — общая проверка списка
    final pre = _preflight(selected, maxPlu: 999999, priceDecimals: 2, maxUnits: ShtrikhPrintProtocol.maxPriceMde);
    final items = pre.items;
    if (pre.usable.isEmpty) return _report(items, confirmed, profile, ScaleItemReason.none);
    final svc = shtrikhFactory != null ? shtrikhFactory!(profile) : ShtrikhPrintService.tryCreate(profile.ip, port: profile.port, password: profile.password ?? ShtrikhPrintProtocol.defaultPassword);
    final usableIds = [for (final p in pre.usable) p.id];
    if (svc == null) {
      for (final id in usableIds) {
        items[id] = const ScaleItemResult(ScaleItemState.failed, ScaleItemReason.connectFailed);
      }
      return _report(items, confirmed, profile, ScaleItemReason.connectFailed);
    }
    for (final id in usableIds) {
      items[id] = const ScaleItemResult(ScaleItemState.sending);
    }
    onProgress?.call(0, usableIds.length, items);
    ScaleItemReason stop = ScaleItemReason.none;
    try {
      // знаки цены — с самих весов; если весы настроены на 0 знаков, а прислать тыйыны — цены уехали бы в 100 раз
      final status = await svc.getStatus(cancel: cancel);
      final digits = status.decimalPointDigits >= 2 ? 2 : 0;
      final records = <ShtrikhPluRecord>[];
      final byPlu = <int, ScaleProduct>{};
      for (final p in pre.usable) {
        if (!ScalePriceLimits.fits(p.price, ShtrikhPrintProtocol.maxPriceMde, digits)) {
          items[p.id] = ScaleItemResult(ScaleItemState.skipped, ScaleItemReason.priceTooHigh, ScalePriceLimits.formatMax(ShtrikhPrintProtocol.maxPriceMde, digits));
          continue;
        }
        records.add(ShtrikhPrintProtocol.createRecord(pluNumber: p.plu!, productCode: p.plu!, name: p.name, priceSom: p.price, decimalPointDigits: status.decimalPointDigits, isPiece: !p.weighed));
        byPlu[p.plu!] = p;
      }
      if (records.isEmpty) return _report(items, confirmed, profile, ScaleItemReason.none);
      final res = await svc.uploadPlus(
        records,
        cancel: cancel,
        onAccepted: (plu) {
          final p = byPlu[plu];
          if (p == null) return;
          items[p.id] = const ScaleItemResult(ScaleItemState.ok);
          final s = _sent(p, profile, stamp, decimals: digits);
          confirmed[p.id] = s;
          onConfirmed?.call(p.id, s);
          onProgress?.call(confirmed.length, records.length, items);
        },
      );
      for (final r in records) {
        final p = byPlu[r.pluNumber]!;
        if (items[p.id]!.ok) continue;
        final err = res.errors.where((e) => e.pluNumber == r.pluNumber).firstOrNull;
        if (err != null) {
          items[p.id] = ScaleItemResult(ScaleItemState.failed, _reasonOfShtrikhCode(err.code), '${err.code}');
        } else {
          items[p.id] = ScaleItemResult(ScaleItemState.waiting, res.cancelled ? ScaleItemReason.cancelled : ScaleItemReason.notReached);
        }
      }
      if (res.stoppedByPassword) {
        stop = ScaleItemReason.password;
      } else if (res.linkLost) {
        stop = ScaleItemReason.connectionLost;
      } else if (res.cancelled) {
        stop = ScaleItemReason.cancelled;
      } else if (res.fastLoadStuck) {
        stop = ScaleItemReason.sendFailed;
      }
    } on ShtrikhException catch (e) {
      ScaleExchangeLog.add(profile.ip, profile.port, 'ERR', e.kind == 'password' ? 'пароль весов не подошёл' : e.message);
      stop = switch (e.kind) {
        'busy' => ScaleItemReason.busy,
        'password' => ScaleItemReason.password,
        'cancelled' => ScaleItemReason.cancelled,
        'timeout' || 'nak' => ScaleItemReason.noReply,
        'io' => ScaleItemReason.connectFailed,
        _ => e.isPassword ? ScaleItemReason.password : ScaleItemReason.scaleError,
      };
      for (final id in usableIds) {
        if (items[id]!.state == ScaleItemState.sending || items[id]!.state == ScaleItemState.waiting) {
          items[id] = stop == ScaleItemReason.cancelled
              ? const ScaleItemResult(ScaleItemState.waiting, ScaleItemReason.cancelled)
              : ScaleItemResult(ScaleItemState.failed, stop, e.errorCode > 0 ? '${e.errorCode}' : (e.busyReasons.isEmpty ? '' : e.busyReasons.join(',')));
        }
      }
    } catch (e) {
      ScaleExchangeLog.add(profile.ip, profile.port, 'ERR', '$e');
      stop = ScaleItemReason.sendFailed;
      for (final id in usableIds) {
        if (items[id]!.state == ScaleItemState.sending) items[id] = const ScaleItemResult(ScaleItemState.failed, ScaleItemReason.sendFailed);
      }
    } finally {
      svc.dispose();
    }
    return _report(items, confirmed, profile, stop);
  }

  static ScaleItemReason _reasonOfShtrikhCode(int code) => switch (code) {
    122 || 170 => ScaleItemReason.password,
    123 => ScaleItemReason.busy,
    128 => ScaleItemReason.pluTooLong,
    130 => ScaleItemReason.invalid,
    131 => ScaleItemReason.priceTooHigh,
    0 => ScaleItemReason.connectionLost,
    _ => ScaleItemReason.scaleError,
  };
}
