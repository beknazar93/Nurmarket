import 'dart:io';

import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:image_picker/image_picker.dart';

import '../../core/ai/vision.dart';
import '../../core/catalog/part_ocr.dart';
import '../../core/util/ui.dart';

// 2026-11-28 (владелец: распознавание номера детали по фото — «оба»): «Фото номера» в сканере, в поле номера детали «Нового товара» и в приёмке.
// Снимок камерой → ML Kit на телефоне (латиница, без интернета) → список кандидатов (PartOcr) → выбор нажатием. Ничего не нашлось или
// кандидаты не те — «Распознать точнее (ИИ)»: тот же снимок уходит в Gemini (VisionService.readPartNumber), ИИ называет номера и марку.
// Отказ в доступе к камере, нет интернета для ИИ, пустой результат — понятный текст на 5 языках. Живьём на телефоне не проверено.

/// Распознаватель текста; в тестах подменяется.
final partTextReaderProvider = Provider<PartTextReader>((ref) {
  final r = MlKitPartTextReader();
  ref.onDispose(r.close);
  return r;
});

/// Запасной путь через ИИ (по пути к снимку); в тестах подменяется.
final partAiReaderProvider = Provider<Future<({List<String> numbers, String brand, String name})> Function(String imagePath)>(
  (ref) => (path) async => ref.read(visionProvider).readPartNumber(await File(path).readAsBytes()),
);

/// Выбранный номер; [brand] и [name] — если их назвал ИИ.
class PartPhotoResult {
  final String number;
  final String brand;
  final String name;
  const PartPhotoResult(this.number, {this.brand = '', this.name = ''});
}

/// Камера → распознавание → выбор номера. null — отмена, нет доступа к камере (сообщение показано) или ничего не выбрано.
Future<PartPhotoResult?> readPartFromPhoto(BuildContext context, WidgetRef ref) async {
  final l = context.l;
  XFile? shot;
  try {
    shot = await ImagePicker().pickImage(source: ImageSource.camera, maxWidth: 2000, maxHeight: 2000, imageQuality: 90);
  } on PlatformException catch (e) {
    if (context.mounted) toast(context, isCameraDenied(e) ? l.ocrCameraDenied : l.ocrFailed(e.message ?? e.code), error: true);
    return null;
  }
  if (shot == null || !context.mounted) return null;
  return showPartPhotoSheet(context, shot.path);
}

/// Отказ в доступе к камере (image_picker: camera_access_denied, на iOS — access_denied / restricted).
bool isCameraDenied(PlatformException e) {
  final c = '${e.code} ${e.message ?? ''}'.toLowerCase();
  return c.contains('denied') || c.contains('restricted') || c.contains('permission');
}

/// Нет связи с интернетом (текст VisionException при connectionError).
bool isOfflineAiError(Object e) => e is VisionException && e.message.contains('нет связи');

/// Лист выбора номера по уже снятому фото [imagePath].
Future<PartPhotoResult?> showPartPhotoSheet(BuildContext context, String imagePath) => showModalBottomSheet<PartPhotoResult>(
  context: context,
  isScrollControlled: true,
  builder: (_) => PartPhotoSheet(imagePath: imagePath),
);

class PartPhotoSheet extends ConsumerStatefulWidget {
  final String imagePath;
  const PartPhotoSheet({super.key, required this.imagePath});
  @override
  ConsumerState<PartPhotoSheet> createState() => _PartPhotoSheetState();
}

class _PartPhotoSheetState extends ConsumerState<PartPhotoSheet> {
  bool _busy = true;
  bool _ai = false; // идёт или был запрос к ИИ
  List<PartCandidate> _list = const [];
  String _brand = '';
  String _name = '';
  String? _error;

  @override
  void initState() {
    super.initState();
    _readLocal();
  }

  Future<void> _readLocal() async {
    try {
      final text = await ref.read(partTextReaderProvider).read(widget.imagePath);
      if (!mounted) return;
      setState(() {
        _list = PartOcr.candidates(text);
        _busy = false;
      });
    } catch (e) {
      // ML Kit не смог (нет модели, битый файл) — остаётся ИИ
      if (mounted) {
        setState(() {
          _busy = false;
          _error = context.l.ocrFailed('$e');
        });
      }
    }
  }

  Future<void> _readAi() async {
    setState(() {
      _busy = true;
      _ai = true;
      _error = null;
    });
    try {
      final r = await ref.read(partAiReaderProvider)(widget.imagePath);
      if (!mounted) return;
      final ai = PartOcr.fromList(r.numbers);
      setState(() {
        _list = [...ai, ..._list.where((c) => !ai.any((a) => a.norm == c.norm))];
        _brand = r.brand;
        _name = r.name;
        _busy = false;
      });
    } catch (e) {
      if (!mounted) return;
      setState(() {
        _busy = false;
        _error = isOfflineAiError(e) ? context.l.ocrOffline : context.l.ocrFailed('$e');
      });
    }
  }

  @override
  Widget build(BuildContext context) {
    final l = context.l;
    final pal = context.pal;
    final info = [_name, _brand].where((x) => x.isNotEmpty).join(' · ');
    return SafeArea(
      child: Padding(
        padding: const EdgeInsets.fromLTRB(20, 16, 20, 16),
        child: Column(
          mainAxisSize: MainAxisSize.min,
          crossAxisAlignment: CrossAxisAlignment.stretch,
          children: [
            Text(l.ocrPickTitle, style: const TextStyle(fontWeight: FontWeight.w800, fontSize: 18)),
            const SizedBox(height: 10),
            if (_busy)
              Padding(
                padding: const EdgeInsets.symmetric(vertical: 16),
                child: Row(children: [const SizedBox(width: 22, height: 22, child: CircularProgressIndicator(strokeWidth: 2.5)), const SizedBox(width: 12), Expanded(child: Text(_ai ? l.ocrAiReading : l.ocrReading))]),
              ),
            if (!_busy && _list.isEmpty && _error == null) Text(l.ocrNone, key: const Key('ocrNone'), style: TextStyle(color: pal.textSoft)),
            if (_error != null) Text(_error!, key: const Key('ocrError'), style: TextStyle(color: pal.danger)),
            if (info.isNotEmpty) Padding(padding: const EdgeInsets.only(bottom: 6), child: Text(l.ocrAiInfo(info), key: const Key('ocrAiInfo'), style: TextStyle(color: pal.success, fontWeight: FontWeight.w700))),
            if (!_busy)
              ConstrainedBox(
                constraints: BoxConstraints(maxHeight: MediaQuery.sizeOf(context).height * .45),
                child: ListView(
                  shrinkWrap: true,
                  children: [
                    for (final c in _list)
                      ListTile(
                        key: Key('ocrCand_${c.norm}'),
                        contentPadding: EdgeInsets.zero,
                        leading: const Icon(Icons.tag_rounded),
                        title: Text(c.text, style: const TextStyle(fontWeight: FontWeight.w800, fontSize: 17, letterSpacing: .5)),
                        subtitle: c.norm != c.text ? Text(c.norm, style: TextStyle(color: pal.textSoft, fontSize: 12)) : null,
                        onTap: () => Navigator.pop(context, PartPhotoResult(c.text, brand: _brand, name: _name)),
                      ),
                  ],
                ),
              ),
            const SizedBox(height: 8),
            if (!_busy && (!_ai || _error != null))
              OutlinedButton.icon(key: const Key('ocrMore'), onPressed: _readAi, icon: const Icon(Icons.auto_awesome_rounded), label: Text(l.ocrMore)),
            TextButton(onPressed: () => Navigator.pop(context), child: Text(l.cancel)),
          ],
        ),
      ),
    );
  }
}
