import 'dart:async';

import 'package:flutter/material.dart';
import 'package:flutter/services.dart' show HardwareKeyboard, KeyDownEvent, KeyEvent;
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../core/hw/hw_scanner.dart';
import '../../core/providers.dart';
import '../../core/util/ui.dart';
import '../terminal/terminal_hotkeys.dart' show TerminalKeyDecoder;
import '../terminal/terminal_mode.dart' show terminalModeProvider;
import 'qs_controller.dart';
import 'qs_models.dart';
import 'qs_scan_flow.dart';
import 'qs_scan_page.dart';
import 'qs_summary_page.dart';
import 'qs_text.dart';

/// 2026-12-18 («ИИ-склад», этап 1: «Быстрый старт магазина», ТЗ 3.1–3.3): экран сессии. Зоны, скан камерой / Bluetooth / ТСД / вручную,
/// количество, повтор за 3 с, закрытие зоны, итог. Всё хранится на телефоне; на сервер НИЧЕГО не уходит (форма API не утверждена).
/// 2026-12-19: виден всем, у кого есть «Управление» (признака quick_start у сервера нет).
class QuickStartScreen extends ConsumerStatefulWidget {
  /// Условный адрес раздела: в роутер не добавлен (см. admin_screens.dart), используется для прав (`/stock/…` — право «Склад») и плитки «Управления».
  static const route = '/stock/quick-start';

  /// Подмена для проверок без камеры.
  final QsPhotoTaker photoTaker;
  const QuickStartScreen({super.key, this.photoTaker = qsTakePhoto});

  @override
  ConsumerState<QuickStartScreen> createState() => _QuickStartScreenState();
}

class _QuickStartScreenState extends ConsumerState<QuickStartScreen> {
  final _feedback = ValueNotifier<QsFeedback?>(null);
  final _hwKeys = TerminalKeyDecoder();
  StreamSubscription<String>? _hwSub;

  @override
  void initState() {
    super.initState();
    // сканер-клавиатура (Bluetooth/USB) работает везде; рассылка встроенного сканера ТСД — в режиме кассы-терминала (как в приёмке)
    HardwareKeyboard.instance.addHandler(_onHwKey);
    if (ref.read(terminalModeProvider)) {
      HwScanner.start();
      _hwSub = HwScanner.codes.listen(_onHwCode);
    }
  }

  @override
  void dispose() {
    HardwareKeyboard.instance.removeHandler(_onHwKey);
    _hwSub?.cancel();
    _feedback.dispose();
    super.dispose();
  }

  bool _onHwKey(KeyEvent e) {
    if (e is! KeyDownEvent || !mounted) return false;
    if (ModalRoute.of(context)?.isCurrent != true) return false; // поверх экрана окно или камера — клавиши им
    final focused = FocusManager.instance.primaryFocus?.context;
    final inField = focused != null && focused.findAncestorStateOfType<EditableTextState>() != null;
    final out = _hwKeys.feed(
      key: e.logicalKey,
      character: e.character,
      ctrl: HardwareKeyboard.instance.isControlPressed,
      alt: HardwareKeyboard.instance.isAltPressed,
      inTextField: inField,
      now: DateTime.now(),
    );
    final code = out?.scan;
    if (code == null) return false;
    if (HwScanner.acceptKeyboard(code)) _onHwCode(code);
    return true;
  }

  void _onHwCode(String raw) {
    if (!mounted || ModalRoute.of(context)?.isCurrent != true) return;
    unawaited(_scan(raw));
  }

  Future<void> _scan(String code) async {
    final f = await qsHandleScan(context, ref, code, photoTaker: widget.photoTaker);
    if (mounted && f.text.isNotEmpty) _feedback.value = f;
  }

  Future<void> _manual() async {
    final code = await showDialog<String>(context: context, builder: (c) => _TextPromptDialog(title: c.qsEnterCode, label: c.qsCode, fieldKey: const Key('qsManualField'), okKey: const Key('qsManualOk'), okText: c.qsAdd));
    if (code != null && code.trim().isNotEmpty && mounted) await _scan(code);
  }

  Future<void> _camera() async {
    await Navigator.of(context).push<void>(MaterialPageRoute(builder: (_) => QsScanPage(photoTaker: widget.photoTaker)));
  }

  Future<void> _addZone() async {
    final name = await _askText(context.qsZoneName);
    if (name == null || name.trim().isEmpty || !mounted) return;
    await ref.read(quickStartProvider.notifier).addZone(name);
  }

  Future<String?> _askText(String label) => showDialog<String>(
    context: context,
    builder: (c) => _TextPromptDialog(title: label, label: label, fieldKey: const Key('qsZoneField'), okKey: const Key('qsZoneOk'), okText: c.l.done, capitalize: true),
  );

  Future<void> _closeZone(QsZone z) async {
    if (!await confirmAsk(context, title: context.qsCloseZoneAsk(z.name), danger: false, ok: context.qsCloseZone) || !mounted) return;
    await ref.read(quickStartProvider.notifier).closeZone(z.id);
  }

  Future<void> _discard() async {
    if (!await confirmAsk(context, title: context.qsDiscard, message: context.qsDiscardAsk) || !mounted) return;
    await ref.read(quickStartProvider.notifier).discardSession();
  }

  @override
  Widget build(BuildContext context) {
    // 2026-12-19 (ответ Умара 19.12): признака quick_start сервер не отдаёт — «ИИ-склад» по нему больше не прячем (проверка убрана).
    final st = ref.watch(quickStartProvider);
    final ctl = ref.read(quickStartProvider.notifier);
    final admin = ref.watch(sessionProvider.select((s) => s?.isAdmin ?? false));
    return Scaffold(
      appBar: ScreenTitle(
        context.qsTitle,
        subtitle: context.qsSubtitle,
        actions: [
          if (st.session != null && admin)
            IconButton(key: const Key('qsDiscard'), constraints: const BoxConstraints(minWidth: 48, minHeight: 48), tooltip: context.qsDiscard, icon: const Icon(Icons.delete_outline_rounded), onPressed: _discard),
        ],
      ),
      body: !st.loaded
          ? const Center(child: CircularProgressIndicator())
          : st.session == null
          ? _NoSession(admin: admin, onOpen: () => ctl.openSession(context.qsDefaultZones))
          : _SessionBody(state: st, admin: admin, feedback: _feedback, onCamera: _camera, onManual: _manual, onAddZone: _addZone, onCloseZone: _closeZone),
    );
  }
}

class _NoSession extends StatelessWidget {
  final bool admin;
  final VoidCallback onOpen;
  const _NoSession({required this.admin, required this.onOpen});

  @override
  Widget build(BuildContext context) {
    return ListView(
      padding: const EdgeInsets.all(16),
      children: [
        Panel(
          child: Column(
            crossAxisAlignment: CrossAxisAlignment.start,
            children: [
              Icon(Icons.qr_code_scanner_rounded, size: 40, color: context.pal.action),
              const SizedBox(height: 10),
              Text(context.qsIntro, key: const Key('qsIntro')),
              const SizedBox(height: 16),
              if (admin)
                SizedBox(width: double.infinity, child: FilledButton(key: const Key('qsOpen'), style: FilledButton.styleFrom(minimumSize: const Size(0, 56)), onPressed: onOpen, child: Text(context.qsOpenSession)))
              else
                Text(context.qsOnlyAdmin, key: const Key('qsOnlyAdmin'), style: TextStyle(fontWeight: FontWeight.w700, color: context.pal.textSoft)),
            ],
          ),
        ),
      ],
    );
  }
}

class _SessionBody extends ConsumerWidget {
  final QsState state;
  final bool admin;
  final ValueNotifier<QsFeedback?> feedback;
  final VoidCallback onCamera, onManual, onAddZone;
  final void Function(QsZone) onCloseZone;
  const _SessionBody({required this.state, required this.admin, required this.feedback, required this.onCamera, required this.onManual, required this.onAddZone, required this.onCloseZone});

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final s = state.session!;
    final zone = state.zone;
    final sum = state.summary;
    final canScan = zone != null && (!zone.closed || admin);

    final left = <Widget>[
      _TotalsCard(session: s, sum: sum),
      const SizedBox(height: 12),
      Text(context.qsZones, style: const TextStyle(fontWeight: FontWeight.w800)),
      const SizedBox(height: 6),
      Wrap(
        spacing: 8,
        runSpacing: 8,
        children: [
          for (final z in s.zones)
            _ZoneChip(zone: z, selected: z.id == state.zoneId, count: sum.byZone[z.id]?.scans ?? 0, onTap: () => ref.read(quickStartProvider.notifier).selectZone(z.id)),
          OutlinedButton.icon(key: const Key('qsAddZone'), style: OutlinedButton.styleFrom(minimumSize: const Size(0, 48)), onPressed: onAddZone, icon: const Icon(Icons.add_rounded), label: Text(context.qsAddZone)),
        ],
      ),
      const SizedBox(height: 12),
      if (zone != null && zone.closed)
        Padding(
          padding: const EdgeInsets.only(bottom: 8),
          child: Text(context.qsZoneClosedNote, key: const Key('qsClosedNote'), style: TextStyle(color: context.pal.danger, fontWeight: FontWeight.w700)),
        ),
      SizedBox(
        width: double.infinity,
        child: FilledButton.icon(key: const Key('qsScanCam'), style: FilledButton.styleFrom(minimumSize: const Size(0, 64)), onPressed: canScan ? onCamera : null, icon: const Icon(Icons.photo_camera_rounded), label: Text(context.qsScanCamera, maxLines: 2, textAlign: TextAlign.center)),
      ),
      const SizedBox(height: 8),
      SizedBox(
        width: double.infinity,
        child: OutlinedButton.icon(key: const Key('qsManual'), style: OutlinedButton.styleFrom(minimumSize: const Size(0, 52)), onPressed: canScan ? onManual : null, icon: const Icon(Icons.keyboard_alt_outlined), label: Text(context.qsEnterCode)),
      ),
      const SizedBox(height: 8),
      Row(
        children: [
          if (zone != null && !zone.closed)
            Expanded(child: OutlinedButton(key: const Key('qsCloseZone'), style: OutlinedButton.styleFrom(minimumSize: const Size(0, 48)), onPressed: () => onCloseZone(zone), child: Text(context.qsCloseZone, maxLines: 2, textAlign: TextAlign.center))),
          if (zone != null && zone.closed && admin)
            Expanded(child: OutlinedButton(key: const Key('qsReopenZone'), style: OutlinedButton.styleFrom(minimumSize: const Size(0, 48)), onPressed: () => ref.read(quickStartProvider.notifier).reopenZone(zone.id), child: Text(context.qsReopenZone, maxLines: 2, textAlign: TextAlign.center))),
        ],
      ),
    ];

    final right = <Widget>[
      ValueListenableBuilder<QsFeedback?>(
        valueListenable: feedback,
        builder: (c, f, _) => f == null
            ? const SizedBox.shrink()
            : Padding(
                padding: const EdgeInsets.only(bottom: 12),
                child: Panel(
                  color: f.ok ? c.pal.accentSoft : null,
                  child: Text(f.text, key: const Key('qsFeedback'), style: TextStyle(fontWeight: FontWeight.w700, color: f.ok ? null : c.pal.danger)),
                ),
              ),
      ),
      Text(context.qsRecent, style: const TextStyle(fontWeight: FontWeight.w800)),
      const SizedBox(height: 6),
      ..._recent(context, ref),
      const SizedBox(height: 12),
      SizedBox(
        width: double.infinity,
        child: FilledButton.tonalIcon(
          key: const Key('qsSummary'),
          style: FilledButton.styleFrom(minimumSize: const Size(0, 56)),
          onPressed: () => Navigator.of(context).push<void>(MaterialPageRoute(builder: (_) => const QsSummaryPage())),
          icon: const Icon(Icons.fact_check_outlined),
          label: Text(context.qsSummary),
        ),
      ),
    ];

    return LayoutBuilder(
      builder: (context, box) {
        if (box.maxWidth >= 720) {
          // планшет / ТСД в альбомной: слева зоны и кнопки, справа последние сканы
          return Row(
            crossAxisAlignment: CrossAxisAlignment.start,
            children: [
              Expanded(child: ListView(padding: const EdgeInsets.all(16), children: left)),
              Expanded(child: ListView(padding: const EdgeInsets.fromLTRB(0, 16, 16, 16), children: right)),
            ],
          );
        }
        return ListView(padding: const EdgeInsets.all(16), children: [...left, const SizedBox(height: 16), ...right]);
      },
    );
  }

  List<Widget> _recent(BuildContext context, WidgetRef ref) {
    final zone = state.zone;
    if (zone == null) return const [];
    final lines = state.linesOf(zone.id).reversed.take(30).toList();
    if (lines.isEmpty) return [Text(context.qsZoneEmpty, style: TextStyle(color: context.pal.textSoft))];
    final me = ref.read(sessionProvider)?.userName ?? '';
    return [
      for (final l in lines)
        Padding(
          padding: const EdgeInsets.only(bottom: 6),
          child: Panel(
            padding: const EdgeInsets.fromLTRB(12, 4, 4, 4),
            child: Row(
              children: [
                Expanded(
                  child: Column(
                    crossAxisAlignment: CrossAxisAlignment.start,
                    children: [
                      Text(l.name, maxLines: 2, overflow: TextOverflow.ellipsis, style: const TextStyle(fontWeight: FontWeight.w700)),
                      Text(l.code, maxLines: 1, overflow: TextOverflow.ellipsis, style: TextStyle(fontSize: 11.5, color: context.pal.textSoft)),
                    ],
                  ),
                ),
                const SizedBox(width: 8),
                Text('+${qtyText(l.qty)}${l.unit.isEmpty ? '' : ' ${l.unit}'}', style: const TextStyle(fontWeight: FontWeight.w800)),
                if (state.sentKeys.contains(l.key))
                  // 2026-12-19 (аудит 19.12, п. 3): строка уже на сервере — убрать нельзя, вместо кнопки замок с пояснением
                  Tooltip(
                    message: context.qsLineSent,
                    child: Padding(padding: const EdgeInsets.all(12), child: Icon(Icons.lock_outline_rounded, key: Key('qsSent_${l.key}'), size: 22, color: context.pal.textSoft)),
                  )
                else if (admin || (!(zone.closed) && l.user == me))
                  IconButton(
                    key: Key('qsRemove_${l.key}'),
                    constraints: const BoxConstraints(minWidth: 48, minHeight: 48),
                    tooltip: context.qsRemove,
                    icon: const Icon(Icons.close_rounded),
                    onPressed: () => ref.read(quickStartProvider.notifier).removeLine(l.key),
                  )
                else
                  const SizedBox(width: 8),
              ],
            ),
          ),
        ),
    ];
  }
}

class _TotalsCard extends StatelessWidget {
  final QsSession session;
  final QsSummary sum;
  const _TotalsCard({required this.session, required this.sum});

  @override
  Widget build(BuildContext context) {
    final d = session.openedAt;
    final date = '${d.day.toString().padLeft(2, '0')}.${d.month.toString().padLeft(2, '0')}.${d.year}';
    Widget cell(String label, String value) => Expanded(
      child: Column(
        children: [
          Text(value, key: Key('qsTotal_$label'), style: const TextStyle(fontWeight: FontWeight.w800, fontSize: 20)),
          Text(label, maxLines: 2, textAlign: TextAlign.center, overflow: TextOverflow.ellipsis, style: TextStyle(fontSize: 11.5, color: context.pal.textSoft)),
        ],
      ),
    );
    return Panel(
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Text(context.qsOpenedBy(date, session.openedBy), maxLines: 2, overflow: TextOverflow.ellipsis, style: TextStyle(fontSize: 12.5, color: context.pal.textSoft)),
          const SizedBox(height: 8),
          Row(crossAxisAlignment: CrossAxisAlignment.start, children: [cell(context.qsPositions, '${sum.total.positions}'), cell(context.qsPieces, qtyText(sum.total.qty)), cell(context.qsDrafts, '${sum.drafts}')]),
        ],
      ),
    );
  }
}

class _ZoneChip extends StatelessWidget {
  final QsZone zone;
  final bool selected;
  final int count;
  final VoidCallback onTap;
  const _ZoneChip({required this.zone, required this.selected, required this.count, required this.onTap});

  @override
  Widget build(BuildContext context) {
    final pal = context.pal;
    return ConstrainedBox(
      constraints: const BoxConstraints(minHeight: 48, maxWidth: 220),
      child: Material(
        color: selected ? pal.accentSoft : pal.panel,
        shape: RoundedRectangleBorder(borderRadius: BorderRadius.circular(14), side: BorderSide(color: selected ? pal.action : pal.border, width: selected ? 2 : 1)),
        child: InkWell(
          key: Key('qsZone_${zone.id}'),
          borderRadius: BorderRadius.circular(14),
          onTap: onTap,
          child: Padding(
            padding: const EdgeInsets.symmetric(horizontal: 12, vertical: 8),
            child: Row(
              mainAxisSize: MainAxisSize.min,
              children: [
                if (zone.closed) ...[const Icon(Icons.lock_outline_rounded, size: 16), const SizedBox(width: 4)],
                Flexible(child: Text(zone.name, maxLines: 1, overflow: TextOverflow.ellipsis, style: const TextStyle(fontWeight: FontWeight.w800))),
                const SizedBox(width: 6),
                Text('$count', style: TextStyle(color: pal.textSoft, fontWeight: FontWeight.w700)),
              ],
            ),
          ),
        ),
      ),
    );
  }
}

/// Окно с одним текстовым полем. Поле держит своё состояние: контроллер убирается вместе с окном, а не сразу после закрытия (иначе анимация закрытия
/// обращается к уже убранному контроллеру).
class _TextPromptDialog extends StatefulWidget {
  final String title, label, okText;
  final Key fieldKey, okKey;
  final bool capitalize;
  const _TextPromptDialog({required this.title, required this.label, required this.okText, required this.fieldKey, required this.okKey, this.capitalize = false});

  @override
  State<_TextPromptDialog> createState() => _TextPromptDialogState();
}

class _TextPromptDialogState extends State<_TextPromptDialog> {
  final _ctrl = TextEditingController();

  @override
  void dispose() {
    _ctrl.dispose();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) {
    return AlertDialog(
      title: Text(widget.title, style: const TextStyle(fontWeight: FontWeight.w800, fontSize: 18)),
      content: TextField(
        key: widget.fieldKey,
        controller: _ctrl,
        autofocus: true,
        textCapitalization: widget.capitalize ? TextCapitalization.sentences : TextCapitalization.none,
        decoration: InputDecoration(labelText: widget.label),
        textInputAction: TextInputAction.done,
        onSubmitted: (v) => Navigator.pop(context, v),
      ),
      actions: [
        TextButton(style: TextButton.styleFrom(minimumSize: const Size(88, 48)), onPressed: () => Navigator.pop(context), child: Text(context.l.cancel)),
        FilledButton(key: widget.okKey, style: FilledButton.styleFrom(minimumSize: const Size(110, 48)), onPressed: () => Navigator.pop(context, _ctrl.text), child: Text(widget.okText)),
      ],
    );
  }
}
