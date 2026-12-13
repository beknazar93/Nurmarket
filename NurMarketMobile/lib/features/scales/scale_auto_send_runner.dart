import 'dart:async';

import 'package:drift/drift.dart' show OrderingTerm;
import 'package:flutter/widgets.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../core/mode/mode_provider.dart';
import '../../core/modules/func_modules.dart';
import '../../core/providers.dart';
import '../../core/scales/plu_planner.dart';
import '../../core/scales/scale_auto_send.dart';
import '../../core/scales/scale_erase.dart';
import '../../core/scales/scale_log.dart';
import '../../core/scales/scale_store.dart';
import '../../core/scales/scales_gate.dart';
import '../../core/sync/outbox_meta.dart';
import 'scales_screen.dart' show scaleServicesProvider, scaleStoreProvider;

// 2026-12-13 (весы всех марок кассы ПК, «автоотправка при изменении цен»): запуск ScaleAutoSendService в приложении. Раз в 20 секунд, ТОЛЬКО пока приложение на переднем плане, у владельца и
// администратора, на тарифе/модуле, где весы открыты (ScalesGate — на «Старте» без модуля только первые весы, как в кассе ПК). Выключена по умолчанию у каждых весов. Запускается чтением
// `ref.read(scaleAutoSendProvider)` (экран «Главная» и экран «Весы»); останавливается при выходе из аккаунта.

final scaleAutoSendProvider = Provider<ScaleAutoSendRunner>((ref) {
  final runner = ScaleAutoSendRunner(ref);
  ref.onDispose(runner.dispose);
  runner.start();
  return runner;
});

class ScaleAutoSendRunner with WidgetsBindingObserver {
  final Ref _ref;
  Timer? _timer;
  AppLifecycleState? _state;
  late final ScaleAutoSendService service = ScaleAutoSendService(
    now: DateTime.now,
    allowed: _allowed,
    loadProfiles: () => _ref.read(scaleStoreProvider).load(_owner),
    canSendTo: (i) => ScalesGate.canSendTo(_ref.read(planInfoProvider), FuncModules.snapshot, i),
    loadProducts: _loadProducts,
    send: _send,
    record: _record,
  );

  ScaleAutoSendRunner(this._ref);

  String get _owner => OutboxMeta.ownerOf(_ref.read(sessionProvider));

  void start() {
    WidgetsBinding.instance.addObserver(this);
    _timer ??= Timer.periodic(const Duration(seconds: 20), (_) => unawaited(service.tick().catchError((Object e) {
      ScaleExchangeLog.add('автоотправка', 0, 'ERR', '$e');
      return 0;
    })));
  }

  void dispose() {
    _timer?.cancel();
    _timer = null;
    WidgetsBinding.instance.removeObserver(this);
  }

  @override
  void didChangeAppLifecycleState(AppLifecycleState state) => _state = state;

  bool _allowed() {
    final state = _state ?? WidgetsBinding.instance.lifecycleState;
    if (state != null && state != AppLifecycleState.resumed) return false; // в фоне ничего не отправляем
    final session = _ref.read(sessionProvider);
    if (session == null) return false;
    return ScalesGate.access(session: session, plan: _ref.read(planInfoProvider), modules: FuncModules.snapshot) == ScalesAccess.open;
  }

  Future<List<ScaleProduct>> _loadProducts() async {
    final db = _ref.read(databaseProvider);
    final rows = await (db.select(db.products)
          ..where((p) => p.isService.equals(false))
          ..orderBy([(p) => OrderingTerm.asc(p.name)]))
        .get();
    return [for (final r in rows) ScaleProduct(id: r.id, name: r.name, price: r.price, weighed: r.isWeight, plu: int.tryParse((r.plu ?? '').trim()))];
  }

  Future<ScaleAutoSendOutcome> _send(ScaleProfile profile, List<ScaleProduct> products) async {
    final confirmed = <String, ScaleSentPlu>{};
    final report = await _ref.read(scaleServicesProvider).sender.send(profile, products, onConfirmed: (id, s) => confirmed[id] = s);
    // принятое весами сохраняем сразу; ячейки ничего не стираются — старые только запоминаются (стереть можно отдельным действием с подтверждением)
    final store = _ref.read(scaleStoreProvider);
    final profiles = await store.load(_owner);
    final i = profiles.indexWhere((p) => p.id == profile.id);
    if (i >= 0) {
      final cur = profiles[i];
      profiles[i] = cur.copyWith(
        sent: {...cur.sent, ...report.confirmed},
        staleSlots: ScaleErase.canErase(cur.brand) ? ScaleErase.rememberStale(ScaleErase.forget(cur.staleSlots, report.confirmed.values.map((e) => e.plu)), report.moves, cur.sent) : cur.staleSlots,
      );
      await store.save(_owner, profiles);
    }
    return autoSendOutcomeOf(report);
  }

  Future<void> _record(String profileId, ScaleAutoSendOutcome outcome, {required bool turnOff}) async {
    final store = _ref.read(scaleStoreProvider);
    final profiles = await store.load(_owner);
    final i = profiles.indexWhere((p) => p.id == profileId);
    if (i < 0) return;
    profiles[i] = profiles[i].copyWith(
      autoSend: turnOff ? false : profiles[i].autoSend,
      autoSendAt: DateTime.now().millisecondsSinceEpoch,
      autoSendCount: outcome.sent,
      autoSendError: outcome.ok ? '' : (outcome.error.isEmpty ? 'error' : outcome.error),
    );
    await store.save(_owner, profiles);
  }
}
