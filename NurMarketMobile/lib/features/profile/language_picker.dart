import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../core/language_pack.dart';
import '../../core/providers.dart';
import '../../core/sync/outbox_meta.dart';
import '../../core/util/ui.dart';

// 2026-11-29 (жалоба владельца: «почему не могу выбрать, активировать и установить узбекский язык?»): выбор языка в профиле.
// (1) При открытии пакет «Язык» спрашивается у сервера заново (SessionController.refreshLanguagePack: GET api/users/company/addons/, 6 с, ошибка — тихо)
// и список перерисовывается — пакет, подключённый после входа, виден сразу. (2) Закрытый язык (en/tr/uz без пакета) нажимается: окно «Языковой
// пакет не подключён» — где подключить и «Проверить снова»; пакет включился — язык выбирается сразу и применяется без перезапуска.

/// Языки интерфейса в порядке списка.
const languageNames = {'ru': 'Русский', 'ky': 'Кыргызча', 'en': 'English', 'tr': 'Türkçe', 'uz': "O'zbekcha"};

/// Лист выбора языка; возвращает выбранный и доступный код или null.
Future<String?> showLanguagePicker(BuildContext context, {required String current}) =>
    showModalBottomSheet<String>(context: context, builder: (_) => LanguagePickerSheet(current: current));

class LanguagePickerSheet extends ConsumerStatefulWidget {
  final String current;
  const LanguagePickerSheet({super.key, required this.current});
  @override
  ConsumerState<LanguagePickerSheet> createState() => _LanguagePickerSheetState();
}

class _LanguagePickerSheetState extends ConsumerState<LanguagePickerSheet> {
  bool _checking = true;

  @override
  void initState() {
    super.initState();
    _refresh();
  }

  Future<void> _refresh() async {
    try {
      await ref.read(sessionProvider.notifier).refreshLanguagePack();
    } catch (_) {
      // тихо: остаётся последнее известное состояние пакета
    }
    if (mounted) setState(() => _checking = false);
  }

  Future<void> _locked(String code) async {
    final ok = await showDialog<bool>(context: context, builder: (_) => LanguagePackDialog(code: code));
    if (ok == true && mounted && LanguagePackGate.isAvailable(code)) Navigator.pop(context, code);
    if (mounted) setState(() {});
  }

  @override
  Widget build(BuildContext context) => SafeArea(
    child: Column(
      mainAxisSize: MainAxisSize.min,
      children: [
        if (_checking) const LinearProgressIndicator(key: Key('langChecking'), minHeight: 2),
        for (final e in languageNames.entries)
          ListTile(
            key: Key('lang_${e.key}'),
            title: Text(e.value),
            subtitle: LanguagePackGate.isAvailable(e.key) ? null : Text(context.l.lpTitle),
            trailing: !LanguagePackGate.isAvailable(e.key)
                ? const Icon(Icons.lock_outline_rounded)
                : (e.key == widget.current ? const Icon(Icons.check_rounded) : null),
            onTap: () => LanguagePackGate.isAvailable(e.key) ? Navigator.pop(context, e.key) : _locked(e.key),
          ),
      ],
    ),
  );
}

/// Окно «Языковой пакет не подключён»: где подключить, «Проверить снова» (true — пакет включился) и «Закрыть».
class LanguagePackDialog extends ConsumerStatefulWidget {
  final String code;
  const LanguagePackDialog({super.key, required this.code});
  @override
  ConsumerState<LanguagePackDialog> createState() => _LanguagePackDialogState();
}

class _LanguagePackDialogState extends ConsumerState<LanguagePackDialog> {
  bool _busy = false;
  String? _note;

  Future<void> _check() async {
    setState(() {
      _busy = true;
      _note = null;
    });
    final s = ref.read(sessionProvider);
    bool? fresh;
    if (s != null) {
      try {
        fresh = await LanguagePackGate.refresh(ref.read(apiProvider), ref.read(databaseProvider), OutboxMeta.ownerOf(s));
      } catch (_) {
        fresh = null;
      }
    }
    if (!mounted) return;
    if (LanguagePackGate.isAvailable(widget.code)) {
      Navigator.pop(context, true);
      return;
    }
    setState(() {
      _busy = false;
      _note = fresh == null ? context.l.lpNoServer : context.l.lpStillOff;
    });
  }

  @override
  Widget build(BuildContext context) {
    final l = context.l;
    return AlertDialog(
      key: const Key('langPackDialog'),
      title: Text(l.lpTitle),
      content: Column(
        mainAxisSize: MainAxisSize.min,
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Text(l.lpBody),
          if (_note != null) Padding(padding: const EdgeInsets.only(top: 10), child: Text(_note!, key: const Key('langPackNote'), style: TextStyle(color: context.pal.warn, fontWeight: FontWeight.w600))),
        ],
      ),
      actions: [
        TextButton(onPressed: _busy ? null : () => Navigator.pop(context, false), child: Text(l.close)),
        FilledButton(
          key: const Key('langPackCheck'),
          style: FilledButton.styleFrom(minimumSize: const Size(0, 44)),
          onPressed: _busy ? null : _check,
          child: _busy ? const SizedBox(width: 18, height: 18, child: CircularProgressIndicator(strokeWidth: 2)) : Text(l.lpCheck),
        ),
      ],
    );
  }
}
