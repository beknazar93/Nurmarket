import 'dart:async';

import 'package:flutter/material.dart';

import '../../core/link/pc_products.dart';
import '../../core/theme/tokens.dart';
import '../../core/util/ui.dart';
import '../../l10n/app_localizations.dart';

// 2026-12-13 («Нет интернета — товар сохранён на ПК»): плашка после сохранения нового товара через ПК и строка статуса операции.
// Сам обмен — lib/core/link/pc_products.dart (PcProductTracker).

/// Текст статуса операции на языке приложения.
String pcOpStateText(AppLocalizations l, PcProductOp op) => switch (op.state) {
  PcOpState.queued => l.pcStQueued,
  PcOpState.sent => l.pcStSent,
  PcOpState.failed => l.pcStFailed(op.error.isEmpty ? '—' : op.error),
  PcOpState.unknown => l.pcStUnknown,
};

IconData pcOpIcon(PcOpState s) => switch (s) {
  PcOpState.queued => Icons.schedule_send_rounded,
  PcOpState.sent => Icons.cloud_done_rounded,
  PcOpState.failed => Icons.error_outline_rounded,
  PcOpState.unknown => Icons.help_outline_rounded,
};

Color pcOpColor(Palette pal, PcOpState s) => switch (s) {
  PcOpState.queued => pal.warn,
  PcOpState.sent => pal.success,
  PcOpState.failed => pal.danger,
  PcOpState.unknown => pal.textSoft,
};

/// Плашка «товар сохранён на ПК»: что случилось, куда уйдёт товар и статус операции. Ждёт нажатия «Готово»; статус сам обновляется
/// через 3 и через 10 секунд (ПК с интернетом отправляет товар сразу), а кнопка «Проверить статус» спрашивает ПК по требованию.
Future<void> showPcSavedDialog(BuildContext context, {required PcProductOp op, bool photosSkipped = false, bool qtySkipped = false, PcProductTracker? tracker}) => showDialog<void>(
  context: context,
  barrierDismissible: false,
  builder: (_) => PcSavedDialog(opId: op.opId, first: op, photosSkipped: photosSkipped, qtySkipped: qtySkipped, tracker: tracker),
);

class PcSavedDialog extends StatefulWidget {
  final String opId;
  final PcProductOp first;
  final bool photosSkipped;

  /// 2026-12-13: в форме был указан начальный остаток — через ПК он не передан (оформить приходом).
  final bool qtySkipped;

  /// Только для тестов.
  final PcProductTracker? tracker;
  const PcSavedDialog({super.key, required this.opId, required this.first, this.photosSkipped = false, this.qtySkipped = false, this.tracker});
  @override
  State<PcSavedDialog> createState() => _PcSavedDialogState();
}

class _PcSavedDialogState extends State<PcSavedDialog> {
  late final PcProductTracker tracker = widget.tracker ?? PcProductTracker.instance;
  final _timers = <Timer>[];
  bool _checking = false;
  bool _noLink = false;

  @override
  void initState() {
    super.initState();
    for (final s in const [3, 10]) {
      _timers.add(Timer(Duration(seconds: s), () => unawaited(_check())));
    }
  }

  @override
  void dispose() {
    for (final t in _timers) {
      t.cancel();
    }
    super.dispose();
  }

  PcProductOp get _op => tracker.ops.where((o) => o.opId == widget.opId).firstOrNull ?? widget.first;

  Future<void> _check() async {
    if (!mounted || _checking || _op.isFinal) return;
    setState(() => _checking = true);
    final before = _op.checkedAt;
    try {
      await tracker.refresh();
    } catch (_) {}
    if (!mounted) return;
    setState(() {
      _checking = false;
      _noLink = _op.checkedAt == before && !_op.isFinal; // ответа ПК не было — статус прежний
    });
  }

  @override
  Widget build(BuildContext context) {
    final l = context.l;
    final pal = context.pal;
    return ListenableBuilder(
      listenable: tracker,
      builder: (context, _) {
        final op = _op;
        final pc = op.pcName.trim().isEmpty ? l.pcDefaultName : op.pcName.trim();
        return AlertDialog(
          icon: Icon(Icons.computer_rounded, color: pal.warn, size: 32),
          title: Text(l.pcSavedTitle),
          content: SingleChildScrollView(
            child: Column(
              mainAxisSize: MainAxisSize.min,
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Text(l.pcSavedBanner(pc), key: const Key('pcSavedBanner'), style: const TextStyle(fontSize: 15, height: 1.35)),
                const SizedBox(height: 6),
                Text(op.name, style: const TextStyle(fontWeight: FontWeight.w700)),
                const SizedBox(height: 10),
                Row(
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    Icon(pcOpIcon(op.state), color: pcOpColor(pal, op.state), size: 20),
                    const SizedBox(width: 8),
                    Expanded(
                      child: Text(pcOpStateText(l, op), key: const Key('pcSavedStatus'), style: TextStyle(color: pcOpColor(pal, op.state), fontWeight: FontWeight.w600)),
                    ),
                  ],
                ),
                if (_noLink) ...[
                  const SizedBox(height: 6),
                  Text(l.pcStNoLink, key: const Key('pcSavedNoLink'), style: TextStyle(fontSize: 12.5, color: pal.textSoft)),
                ],
                if (widget.photosSkipped) ...[
                  const SizedBox(height: 8),
                  Text(l.pcPhotosSkipped, style: TextStyle(fontSize: 12.5, color: pal.textSoft)),
                ],
                if (widget.qtySkipped) ...[
                  const SizedBox(height: 8),
                  Text(l.pcQtyHint, key: const Key('pcSavedQtySkipped'), style: TextStyle(fontSize: 12.5, color: pal.textSoft)),
                ],
              ],
            ),
          ),
          actions: [
            TextButton(onPressed: _checking || op.isFinal ? null : _check, child: Text(l.pcCheckStatus)),
            FilledButton(key: const Key('pcSavedDone'), onPressed: () => Navigator.of(context).pop(), child: Text(l.pcDone)),
          ],
        );
      },
    );
  }
}

/// Раздел «Товары через ПК» на экране «Связь с кассой»: операции и их статусы. Пустой список — ничего не рисует.
class PcOpsPanel extends StatelessWidget {
  final PcProductTracker tracker;
  const PcOpsPanel({super.key, required this.tracker});

  @override
  Widget build(BuildContext context) {
    final l = context.l;
    final pal = context.pal;
    return ListenableBuilder(
      listenable: tracker,
      builder: (context, _) {
        final ops = tracker.ops;
        if (ops.isEmpty) return const SizedBox.shrink();
        return Padding(
          padding: const EdgeInsets.only(top: 12),
          child: Panel(
            key: const Key('pcOpsPanel'),
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.stretch,
              children: [
                Text(l.pcSectionTitle, style: const TextStyle(fontWeight: FontWeight.w800, fontSize: 15)),
                const SizedBox(height: 2),
                Text(l.pcSectionHint, style: TextStyle(fontSize: 12.5, color: pal.textSoft)),
                const SizedBox(height: 8),
                for (final op in ops)
                  Padding(
                    padding: const EdgeInsets.symmetric(vertical: 4),
                    child: Row(
                      crossAxisAlignment: CrossAxisAlignment.start,
                      children: [
                        Icon(pcOpIcon(op.state), color: pcOpColor(pal, op.state), size: 20),
                        const SizedBox(width: 8),
                        Expanded(
                          child: Column(
                            crossAxisAlignment: CrossAxisAlignment.start,
                            children: [
                              Text(op.name, style: const TextStyle(fontWeight: FontWeight.w700)),
                              Text(pcOpStateText(l, op), style: TextStyle(fontSize: 12.5, color: pcOpColor(pal, op.state))),
                            ],
                          ),
                        ),
                        if (op.isFinal || op.state == PcOpState.failed)
                          IconButton(
                            tooltip: l.pcRemoveOp,
                            visualDensity: VisualDensity.compact,
                            onPressed: () => tracker.dismiss(op.opId),
                            icon: const Icon(Icons.close_rounded, size: 20),
                          ),
                      ],
                    ),
                  ),
              ],
            ),
          ),
        );
      },
    );
  }
}
