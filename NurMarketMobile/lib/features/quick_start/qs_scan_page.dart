import 'dart:async';

import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:mobile_scanner/mobile_scanner.dart';

import '../../core/util/ui.dart';
import '../scan/barcode_lookup.dart' show normalizeCode;
import '../scan/shot_flow.dart' show ScanRepeat;
import 'qs_controller.dart';
import 'qs_scan_flow.dart';
import 'qs_text.dart';

/// 2026-12-18 («ИИ-склад», быстрый старт, ТЗ п. 3.2): камера держится включённой, каждый код — отдельный скан в выбранную зону (без возврата на экран
/// между товарами). Кадры в отдельные сканы превращает [ScanRepeat] (товар «ушёл из кадра и вернулся» — новый скан), а повтор в той же зоне за 3 с
/// ловит сессия вопросом «Добавить ещё?». Закрыть — «Готово» или «Назад»; всё уже записано на телефон.
class QsScanPage extends ConsumerStatefulWidget {
  final QsPhotoTaker photoTaker;
  const QsScanPage({super.key, this.photoTaker = qsTakePhoto});

  @override
  ConsumerState<QsScanPage> createState() => _QsScanPageState();
}

class _QsScanPageState extends ConsumerState<QsScanPage> with WidgetsBindingObserver {
  final _camera = MobileScannerController(
    formats: const [BarcodeFormat.ean13, BarcodeFormat.ean8, BarcodeFormat.code128, BarcodeFormat.upcA, BarcodeFormat.upcE, BarcodeFormat.itf14, BarcodeFormat.qrCode],
    detectionSpeed: DetectionSpeed.normal,
    returnImage: false,
    autoZoom: true,
  );
  final _repeat = ScanRepeat(receiving: true); // тот же код — снова только после «ушёл из кадра и вернулся»
  final _feedback = ValueNotifier<QsFeedback?>(null);
  final _torch = ValueNotifier<bool>(false);
  bool _busy = false;

  @override
  void initState() {
    super.initState();
    WidgetsBinding.instance.addObserver(this);
  }

  @override
  void dispose() {
    WidgetsBinding.instance.removeObserver(this);
    _camera.dispose();
    _feedback.dispose();
    _torch.dispose();
    super.dispose();
  }

  /// После сворачивания приложения Android отбирает камеру — выключаем и включаем заново (как на экране сканера).
  @override
  void didChangeAppLifecycleState(AppLifecycleState state) {
    if (!_camera.value.hasCameraPermission) return;
    switch (state) {
      case AppLifecycleState.resumed:
        _camera.start();
      case AppLifecycleState.inactive:
      case AppLifecycleState.paused:
        _camera.stop();
      default:
        break;
    }
  }

  /// Код ближе всех к центру кадра: соседний товар на полке не считывается.
  static String? _nearestCode(BarcodeCapture capture) {
    String? best;
    var bestD = double.infinity;
    final w = capture.size.width, h = capture.size.height;
    for (final b in capture.barcodes) {
      final code = normalizeCode(b.rawValue);
      if (code.isEmpty) continue;
      var d = 0.0;
      if (b.corners.isNotEmpty && w > 0 && h > 0) {
        final cx = b.corners.map((o) => o.dx).reduce((a, c) => a + c) / b.corners.length / w - .5;
        final cy = b.corners.map((o) => o.dy).reduce((a, c) => a + c) / b.corners.length / h - .5;
        d = cx * cx + cy * cy;
      }
      if (d < bestD) {
        bestD = d;
        best = code;
      }
    }
    return best;
  }

  Future<void> _onDetect(BarcodeCapture capture) async {
    final code = _nearestCode(capture);
    if (code == null) return;
    final now = DateTime.now();
    if (_busy) {
      _repeat.seen(code, now); // пока идёт запись или окно вопроса, код в кадре — «ушёл из кадра» считаем от конца
      return;
    }
    if (!_repeat.isNew(code, now)) return;
    _busy = true;
    try {
      final f = await qsHandleScan(context, ref, code, photoTaker: widget.photoTaker);
      if (mounted && f.text.isNotEmpty) _feedback.value = f;
    } finally {
      _busy = false;
      _repeat.seen(code, DateTime.now());
    }
  }

  @override
  Widget build(BuildContext context) {
    final st = ref.watch(quickStartProvider);
    final zone = st.zone;
    final count = zone == null ? 0 : st.linesOf(zone.id).length;
    return Scaffold(
      backgroundColor: Colors.black,
      appBar: AppBar(
        backgroundColor: Colors.black,
        foregroundColor: Colors.white,
        title: Text(zone?.name ?? context.qsTitle, maxLines: 1, overflow: TextOverflow.ellipsis),
        actions: [
          ValueListenableBuilder<bool>(
            valueListenable: _torch,
            builder: (c, on, _) => IconButton(
              key: const Key('qsTorch'),
              iconSize: 28,
              constraints: const BoxConstraints(minWidth: 48, minHeight: 48),
              tooltip: c.l.torchToggle,
              icon: Icon(on ? Icons.flash_on_rounded : Icons.flash_off_rounded),
              onPressed: () async {
                await _camera.toggleTorch();
                _torch.value = !on;
              },
            ),
          ),
        ],
      ),
      body: Stack(
        children: [
          Positioned.fill(child: MobileScanner(controller: _camera, onDetect: _onDetect)),
          Positioned(
            left: 12,
            right: 12,
            bottom: 12,
            child: SafeArea(
              child: Column(
                mainAxisSize: MainAxisSize.min,
                children: [
                  ValueListenableBuilder<QsFeedback?>(
                    valueListenable: _feedback,
                    builder: (c, f, _) => Container(
                      key: const Key('qsCamFeedback'),
                      width: double.infinity,
                      padding: const EdgeInsets.all(12),
                      decoration: BoxDecoration(color: Colors.black.withValues(alpha: .72), borderRadius: BorderRadius.circular(14)),
                      child: Text(
                        f?.text ?? c.qsScanHint,
                        maxLines: 3,
                        overflow: TextOverflow.ellipsis,
                        style: TextStyle(color: f == null || f.ok ? Colors.white : Colors.red.shade200, fontWeight: FontWeight.w700, fontSize: 15),
                      ),
                    ),
                  ),
                  const SizedBox(height: 8),
                  Row(
                    children: [
                      Expanded(
                        child: Text(context.qsScanned(count), style: const TextStyle(color: Colors.white, fontWeight: FontWeight.w800)),
                      ),
                      FilledButton(key: const Key('qsCamDone'), style: FilledButton.styleFrom(minimumSize: const Size(140, 56)), onPressed: () => Navigator.of(context).pop(), child: Text(context.l.done)),
                    ],
                  ),
                ],
              ),
            ),
          ),
        ],
      ),
    );
  }
}
