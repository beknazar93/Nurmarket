import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../core/providers.dart';
import '../../core/util/ui.dart';
import 'qs_controller.dart';
import 'qs_models.dart';
import 'qs_sender.dart';
import 'qs_text.dart';

/// 2026-12-18 («ИИ-склад», быстрый старт, ТЗ п. 3.3): итог сессии — по зонам, по сотрудникам, всего, новые товары-черновики («без цены»).
/// Кнопка «Отправить строки» (с 18.12 — настоящая отправка через [QuickStartSender], см. ApiQuickStartSender); с заглушкой ([NoopQuickStartSender]) она выключена
/// с подписью «Ждём подключения сервера». 2026-12-19 (ответ сервера 19.12): перед отправкой — выбор «Новый акт» / «Добавить в открытый черновик»;
/// после отправки «Провести акт» (только владелец/админ, с подтверждением), остальным — «Акт отправлен, проведёт владелец».
/// Суммы и себестоимость считает сервер; здесь только штуки.
class QsSummaryPage extends ConsumerStatefulWidget {
  const QsSummaryPage({super.key});

  @override
  ConsumerState<QsSummaryPage> createState() => _QsSummaryPageState();
}

/// Что известно про акт на сервере (2026-12-19). Держится в [ValueNotifier], не в setState.
class _ActState {
  final List<QsServerDraft> drafts; // открытые черновики на сервере
  final bool useDraft; // выбран «Добавить в открытый черновик»
  final String? draftId; // 2026-12-19 (аудит 19.12): какой из открытых черновиков выбран (по умолчанию первый)
  final String? act; // номер акта на сервере, куда уже ушли строки этой сессии
  final bool applied;
  final bool busy;
  const _ActState({this.drafts = const [], this.useDraft = false, this.draftId, this.act, this.applied = false, this.busy = false});

  /// Выбранный черновик; выбранного нет в списке (список обновился) — первый.
  QsServerDraft? get picked => drafts.isEmpty ? null : drafts.firstWhere((d) => d.id == draftId, orElse: () => drafts.first);

  _ActState copy({List<QsServerDraft>? drafts, bool? useDraft, String? draftId, String? act, bool clearAct = false, bool? applied, bool? busy}) => _ActState(
    drafts: drafts ?? this.drafts,
    useDraft: useDraft ?? this.useDraft,
    draftId: draftId ?? this.draftId,
    act: clearAct ? null : (act ?? this.act),
    applied: applied ?? this.applied,
    busy: busy ?? this.busy,
  );
}

class _QsSummaryPageState extends ConsumerState<QsSummaryPage> {
  final _a = ValueNotifier(const _ActState());

  @override
  void dispose() {
    _a.dispose();
    super.dispose();
  }

  /// Открытые черновики и уже заведённый акт: без связи список пуст — остаётся «Новый акт».
  Future<void> _load(String sessionId) async {
    final sender = ref.read(quickStartSenderProvider);
    final act = await sender.serverSessionOf(sessionId);
    final drafts = act == null ? await sender.openDrafts() : const <QsServerDraft>[];
    if (!mounted) return;
    _a.value = _a.value.copy(act: act, clearAct: act == null, drafts: drafts, useDraft: drafts.isEmpty ? false : null);
  }

  @override
  void initState() {
    super.initState();
    // сессия подгружается с телефона не сразу: как только она есть — узнаём акт и открытые черновики
    ref.listenManual(quickStartProvider.select((x) => x.session?.id), (_, id) {
      if (id != null) _load(id);
    }, fireImmediately: true);
  }

  @override
  Widget build(BuildContext context) => ValueListenableBuilder<_ActState>(valueListenable: _a, builder: (context, a, _) => _page(context, a));

  Widget _page(BuildContext context, _ActState a) {
    final st = ref.watch(quickStartProvider);
    final sender = ref.watch(quickStartSenderProvider);
    final admin = ref.watch(sessionProvider.select((s) => s?.isAdmin ?? false));
    final canApply = ref.watch(sessionProvider.select((s) => s?.isOwnerOrAdminRole ?? false));
    final sum = st.summary;
    final s = st.session;

    Widget row(String name, QsTotals t, {Key? key}) => Padding(
      key: key,
      padding: const EdgeInsets.symmetric(vertical: 6),
      child: Row(
        children: [
          Expanded(child: Text(name, maxLines: 2, overflow: TextOverflow.ellipsis, style: const TextStyle(fontWeight: FontWeight.w700))),
          const SizedBox(width: 8),
          Flexible(
            flex: 0,
            child: Text('${t.positions} · ${qtyText(t.qty)}', textAlign: TextAlign.end, maxLines: 1, overflow: TextOverflow.ellipsis, style: const TextStyle(fontWeight: FontWeight.w800)),
          ),
        ],
      ),
    );

    Widget head(String t) => Padding(padding: const EdgeInsets.fromLTRB(0, 14, 0, 4), child: Text(t, style: const TextStyle(fontWeight: FontWeight.w800, fontSize: 15)));

    final canSend = sender.available && admin && st.lines.isNotEmpty;
    return Scaffold(
      appBar: ScreenTitle(context.qsSummary, subtitle: context.qsTitle),
      body: s == null
          ? Center(child: Text(context.qsNoSession))
          : ListView(
              padding: const EdgeInsets.all(16),
              children: [
                Panel(
                  child: Column(
                    crossAxisAlignment: CrossAxisAlignment.start,
                    children: [
                      row(context.qsTotal, sum.total, key: const Key('qsSumTotal')),
                      Text('${context.qsPositions} · ${context.qsPieces}', style: TextStyle(fontSize: 11.5, color: context.pal.textSoft)),
                    ],
                  ),
                ),
                head(context.qsByZone),
                Panel(
                  child: Column(
                    children: [
                      for (final z in s.zones) row(z.closed ? '${z.name} · ${context.qsZoneClosed}' : z.name, sum.byZone[z.id] ?? const QsTotals(), key: Key('qsSumZone_${z.id}')),
                    ],
                  ),
                ),
                if (sum.byUser.isNotEmpty) ...[
                  head(context.qsByUser),
                  Panel(
                    child: Column(
                      children: [
                        for (final e in sum.byUser.entries) row(e.key.isEmpty ? context.qsNoName : e.key, e.value, key: Key('qsSumUser_${e.key}')),
                      ],
                    ),
                  ),
                ],
                if (st.drafts.isNotEmpty) ...[
                  head(context.qsNewItems),
                  Text(context.qsDraftsWarn, key: const Key('qsDraftsWarn'), style: TextStyle(fontSize: 12.5, color: context.pal.textSoft)),
                  const SizedBox(height: 6),
                  for (final d in st.drafts)
                    Padding(
                      padding: const EdgeInsets.only(bottom: 6),
                      child: Panel(
                        padding: const EdgeInsets.all(12),
                        child: Row(
                          crossAxisAlignment: CrossAxisAlignment.start,
                          children: [
                            Expanded(
                              child: Column(
                                crossAxisAlignment: CrossAxisAlignment.start,
                                children: [
                                  Text(d.name, maxLines: 2, overflow: TextOverflow.ellipsis, style: const TextStyle(fontWeight: FontWeight.w700)),
                                  Text([d.barcode, if (d.category.isNotEmpty) d.category].join(' · '), maxLines: 2, overflow: TextOverflow.ellipsis, style: TextStyle(fontSize: 11.5, color: context.pal.textSoft)),
                                ],
                              ),
                            ),
                            const SizedBox(width: 8),
                            Text(context.qsNoPrice, style: TextStyle(fontSize: 12, fontWeight: FontWeight.w700, color: context.pal.danger)),
                          ],
                        ),
                      ),
                    ),
                ],
                if (a.drafts.isNotEmpty && a.act == null) ...[
                  head(context.qsTarget),
                  Panel(
                    padding: const EdgeInsets.symmetric(vertical: 4),
                    child: Column(
                      children: [
                        _choice(const Key('qsTargetNew'), context.qsTargetNew, !a.useDraft, () => _a.value = a.copy(useDraft: false)),
                        if (a.drafts.length == 1)
                          _choice(const Key('qsTargetOpen'), context.qsTargetOpen(a.drafts.first.number, a.drafts.first.date), a.useDraft, () => _a.value = a.copy(useDraft: true))
                        else ...[
                          // 2026-12-19 (аудит 19.12): открытых черновиков несколько — каждый отдельной строкой (дата, номер, число строк), выбранный по умолчанию первый
                          Padding(padding: const EdgeInsets.fromLTRB(12, 6, 12, 2), child: Text(context.qsTargetPickHint, style: TextStyle(fontSize: 12, color: context.pal.textSoft))),
                          for (final d in a.drafts)
                            _choice(Key('qsTargetOpen_${d.id}'), context.qsTargetPick(d.number, d.date, d.lines), a.useDraft && a.picked?.id == d.id, () => _a.value = a.copy(useDraft: true, draftId: d.id)),
                        ],
                      ],
                    ),
                  ),
                ],
                const SizedBox(height: 20),
                SizedBox(
                  width: double.infinity,
                  child: FilledButton(key: const Key('qsSubmit'), style: FilledButton.styleFrom(minimumSize: const Size(0, 56)), onPressed: canSend && !a.busy ? () => _send(context) : null, child: Text(context.qsSubmit)),
                ),
                if (a.act != null)
                  Padding(
                    padding: const EdgeInsets.only(top: 12),
                    child: Column(
                      crossAxisAlignment: CrossAxisAlignment.stretch,
                      children: [
                        Text(context.qsSentToAct(a.act!), key: const Key('qsSentAct'), textAlign: TextAlign.center, style: TextStyle(fontSize: 12.5, color: context.pal.textSoft)),
                        const SizedBox(height: 8),
                        if (canApply)
                          OutlinedButton(key: const Key('qsApply'), style: OutlinedButton.styleFrom(minimumSize: const Size(0, 52)), onPressed: a.busy ? null : () => _apply(context, sum.total.positions), child: Text(context.qsApply))
                        else
                          Text(context.qsSentOwner, key: const Key('qsSentOwner'), textAlign: TextAlign.center, style: const TextStyle(fontWeight: FontWeight.w700)),
                      ],
                    ),
                  ),
                if (a.applied && a.act == null)
                  Padding(
                    padding: const EdgeInsets.only(top: 12),
                    child: Text(context.qsApplied, key: const Key('qsApplied'), textAlign: TextAlign.center, style: const TextStyle(fontWeight: FontWeight.w800)),
                  ),
                if (!sender.available)
                  Padding(
                    padding: const EdgeInsets.only(top: 8),
                    child: Text(context.qsWaitServer, key: const Key('qsWaitServer'), textAlign: TextAlign.center, style: TextStyle(fontWeight: FontWeight.w700, color: context.pal.textSoft)),
                  ),
              ],
            ),
    );
  }

  Widget _choice(Key key, String text, bool selected, VoidCallback onTap) => InkWell(
    key: key,
    onTap: onTap,
    child: Padding(
      padding: const EdgeInsets.symmetric(horizontal: 12, vertical: 10),
      child: Row(
        children: [
          Icon(selected ? Icons.radio_button_checked : Icons.radio_button_unchecked, size: 22, color: selected ? Theme.of(context).colorScheme.primary : context.pal.textSoft),
          const SizedBox(width: 10),
          Expanded(child: Text(text, maxLines: 3, overflow: TextOverflow.ellipsis, style: TextStyle(fontWeight: selected ? FontWeight.w800 : FontWeight.w600))),
        ],
      ),
    ),
  );

  /// Отправка: сервер принимает строки и товары на проверку; без связи сканы остаются на телефоне, повтор безопасен (ключи повтора).
  Future<void> _send(BuildContext context) async {
    final a = _a.value;
    final target = a.useDraft && a.drafts.isNotEmpty && a.act == null ? a.picked?.id : null;
    final p = ref.read(quickStartProvider.notifier).payload(targetSession: target);
    if (p == null) return;
    _a.value = _a.value.copy(busy: true);
    final QsSendResult r;
    try {
      r = await ref.read(quickStartSenderProvider).send(p);
    } finally {
      if (mounted) _a.value = _a.value.copy(busy: false);
    }
    if (!context.mounted) return;
    // 2026-12-18 (ответ сервера 18.12): итог отправки — сколько принял сервер; не отправилось — текст сервера (если есть) + «сканы сохранены на телефоне»
    if (r.status == QsSendStatus.sent) {
      toast(context, r.sentLines == 0 && r.sentDrafts == 0 ? context.qsAllSent : context.qsSentN(r.sentLines, r.sentDrafts));
      _a.value = _a.value.copy(applied: false);
      await _load(p.session.id);
      await ref.read(quickStartProvider.notifier).refreshSent(); // 2026-12-19: отправленные строки больше не удаляются
    } else {
      toast(context, r.message == null || r.message!.isEmpty ? context.qsSubmitFailed : '${r.message}\n${context.qsSubmitFailed}', error: true);
      await ref.read(quickStartProvider.notifier).refreshSent(); // 2026-12-19: часть строк могла уйти до обрыва
    }
  }

  /// 2026-12-19: проведение акта — после подтверждения; сервер меняет остатки только по товарам из строк акта.
  Future<void> _apply(BuildContext context, int positions) async {
    final act = _a.value.act;
    final sid = ref.read(quickStartProvider).session?.id;
    if (act == null || sid == null) return;
    if (!await confirmAsk(context, title: context.qsApplyAsk, message: context.qsApplyWarn(positions), ok: context.qsApply, danger: false)) return;
    if (!context.mounted) return;
    _a.value = _a.value.copy(busy: true);
    final QsApplyResult r;
    try {
      // 2026-12-19 (аудит 19.12, п. 4): сначала дослать всё, что ещё не ушло (сканы после последней отправки, пачка «в пути»). Не вышло — акт не проводим:
      // иначе проведённый акт не содержал бы части пересчёта, а остатки изменились бы по неполным данным.
      final p = ref.read(quickStartProvider.notifier).payload();
      var act2 = act;
      if (p != null) {
        final f = await ref.read(quickStartSenderProvider).send(p);
        if (f.status != QsSendStatus.sent) {
          if (mounted) _a.value = _a.value.copy(busy: false);
          await ref.read(quickStartProvider.notifier).refreshSent();
          if (!context.mounted) return;
          final why = f.message == null || f.message!.isEmpty ? '' : '${f.message}\n';
          toast(context, '$why${context.qsApplyFlushFailed}', error: true);
          return;
        }
        // акт мог смениться при досылке (409: прежний уже проведён) — проводим тот, куда ушли строки, иначе не проводим вовсе
        act2 = await ref.read(quickStartSenderProvider).serverSessionOf(sid) ?? '';
        if (act2.isEmpty) {
          await _load(sid);
          if (mounted) _a.value = _a.value.copy(busy: false);
          if (!context.mounted) return;
          toast(context, context.qsApplyFlushFailed, error: true);
          return;
        }
      }
      r = await ref.read(quickStartSenderProvider).apply(act2, sessionId: sid);
    } finally {
      if (mounted) _a.value = _a.value.copy(busy: false);
    }
    await ref.read(quickStartProvider.notifier).refreshSent();
    if (!context.mounted) return;
    if (r.ok) {
      _a.value = _a.value.copy(applied: true, clearAct: true);
      toast(context, context.qsApplied);
    } else {
      toast(context, r.message == null || r.message!.isEmpty ? context.qsApplyFailed : '${r.message}\n${context.qsApplyFailed}', error: true);
    }
  }
}
