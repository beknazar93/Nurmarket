// 2026-12-05 (просьба бэкенда): плашка «укажите номер телефона». Сервер кладёт уведомление type=phone_request владельцу и
// администратору, у которых не указан номер. Плашка висит, пока человек сам не нажмёт «Сделано» или «Убрать» (is_read не
// учитываем — «прочитать все» её не убирает); на вебе уже нажали — список пуст и плашки нет. Не окно и не на экране продажи
// или сканера. Без связи — тихо.
import 'dart:async' show unawaited;

import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../core/api/api_client.dart';
import '../../core/api/session_store.dart';
import '../../core/providers.dart';
import '../../core/sync/outbox_meta.dart';
import '../../core/theme/tokens.dart';
import '../../core/util/ui.dart';
import '../../l10n/app_localizations.dart';
import '../admin/staff_form.dart' show isValidStaffPhone, normalizeStaffPhone;

class PhoneRequest {
  final String id;
  final String title;
  final String message;
  const PhoneRequest(this.id, this.title, this.message);
}

/// Номер для профиля: «+цифры»; местный «0555 123 456» и 9 цифр без кода — Кыргызстан (+996).
/// null — номер не годится (нужно 9–15 цифр; можно +, пробелы, скобки, дефисы).
String? phoneForProfile(String input) {
  if (input.trim().isEmpty || !isValidStaffPhone(input)) return null;
  final n = normalizeStaffPhone(input);
  if (n.startsWith('+')) return n;
  if (n.startsWith('00')) return '+${n.substring(2)}';
  if (n.startsWith('0')) return n.length == 10 ? '+996${n.substring(1)}' : n; // непонятный местный — решит сервер
  return n.length == 9 ? '+996$n' : '+$n';
}

class PhoneRequestRepository {
  final ApiClient api;
  PhoneRequestRepository(this.api);

  static const _path = 'api/main/notifications/';
  static const type = 'phone_request';

  /// Тип проверяется и на телефоне: в схеме сервера параметра type нет, а чужое уведомление удалять нельзя.
  Future<List<PhoneRequest>> list() async {
    final data = await api.get(_path, query: {'type': type, 'limit': 10});
    return [
      for (final m in asList(data))
        if (str(m, 'type') == type && (str(m, 'id') ?? '').isNotEmpty) PhoneRequest(str(m, 'id')!, str(m, 'title') ?? '', str(m, 'message') ?? ''),
    ];
  }

  Future<void> savePhone(String phone) async {
    await api.patch('api/users/profile/', body: {'phone_number': phone});
  }

  /// Удаляет уведомления; возвращает неудалённые и причину. 404 — уже убрали (например, на вебе).
  Future<(List<PhoneRequest>, Object?)> remove(List<PhoneRequest> items) async {
    final left = <PhoneRequest>[];
    Object? cause;
    for (var i = 0; i < items.length; i++) {
      try {
        await api.delete('$_path${items[i].id}/');
      } on ApiException catch (e) {
        if (e.status == 404) continue;
        cause = e;
        if (e.status == null) {
          left.addAll(items.sublist(i)); // нет связи — остальные не пробуем, чтобы кассир не ждал тайм-аут на каждом
          break;
        }
        left.add(items[i]);
      } catch (e) {
        cause = e;
        left.add(items[i]);
      }
    }
    return (left, cause);
  }
}

enum PhoneRequestError { invalid, save, remove, savedNotRemoved }

class PhoneRequestState {
  final List<PhoneRequest> items;
  final bool busy;
  final PhoneRequestError? error;
  final Object? cause;
  const PhoneRequestState({this.items = const [], this.busy = false, this.error, this.cause});
}

class PhoneRequestController extends Notifier<PhoneRequestState> {
  /// Набранный номер переживает переход на другую вкладку.
  String draft = '';
  String? _who;
  DateTime? _checkedAt;

  /// Номер действия: ответ списка, запрошенного до нажатия кнопки, не возвращает убранную плашку.
  int _gen = 0;

  static String? _whoOf(Session? s) => s == null || !s.isOwnerOrAdminRole ? null : OutboxMeta.ownerOf(s);

  @override
  PhoneRequestState build() {
    // кассирам не показываем; другой аккаунт или роль — всё с чистого листа
    _who = ref.watch(sessionProvider.select(_whoOf));
    _gen++;
    draft = '';
    _checkedAt = null;
    final r = ref;
    if (_who != null) {
      Future.microtask(() {
        if (r.mounted) unawaited(refresh());
      });
    }
    return const PhoneRequestState();
  }

  /// Спросить сервер (без [force] — не чаще раза в минуту). Ошибка и нет связи — молча, показанное остаётся.
  Future<void> refresh({bool force = false}) async {
    if (_who == null || state.busy) return;
    final now = DateTime.now();
    final last = _checkedAt;
    if (!force && last != null && now.difference(last) < const Duration(minutes: 1)) return;
    _checkedAt = now;
    final r = ref;
    final gen = _gen;
    try {
      final items = await PhoneRequestRepository(r.read(apiProvider)).list();
      if (!r.mounted || gen != _gen) return;
      if (items.isEmpty) draft = '';
      state = items.isEmpty ? const PhoneRequestState() : PhoneRequestState(items: items, error: state.error, cause: state.cause);
    } catch (_) {
      if (r.mounted && gen == _gen) _checkedAt = null; // в следующий раз спросим сразу
    }
  }

  /// «Сделано»: номер → PATCH профиля → DELETE всех уведомлений списка. true — номер сохранён.
  Future<bool> submit(String input) async {
    if (state.busy || state.items.isEmpty) return false;
    final phone = phoneForProfile(input);
    final items = state.items;
    if (phone == null) {
      state = PhoneRequestState(items: items, error: PhoneRequestError.invalid);
      return false;
    }
    final r = ref;
    _gen++;
    state = PhoneRequestState(items: items, busy: true);
    final repo = PhoneRequestRepository(r.read(apiProvider));
    try {
      await repo.savePhone(phone);
    } catch (e) {
      if (r.mounted) state = PhoneRequestState(items: items, error: PhoneRequestError.save, cause: e);
      return false;
    }
    if (!r.mounted) return false; // пока ждали, сменился аккаунт
    await _delete(r, repo, items, PhoneRequestError.savedNotRemoved);
    return true;
  }

  /// «Убрать»: только DELETE.
  Future<void> dismiss() async {
    if (state.busy || state.items.isEmpty) return;
    final r = ref;
    final items = state.items;
    _gen++;
    state = PhoneRequestState(items: items, busy: true);
    await _delete(r, PhoneRequestRepository(r.read(apiProvider)), items, PhoneRequestError.remove);
  }

  Future<void> _delete(Ref r, PhoneRequestRepository repo, List<PhoneRequest> items, PhoneRequestError onFail) async {
    final (left, cause) = await repo.remove(items);
    if (!r.mounted) return;
    _checkedAt = DateTime.now();
    if (left.isEmpty) draft = '';
    state = left.isEmpty ? const PhoneRequestState() : PhoneRequestState(items: left, error: onFail, cause: cause);
  }
}

final phoneRequestProvider = NotifierProvider<PhoneRequestController, PhoneRequestState>(PhoneRequestController.new);

/// Причина ошибки сервера человеческим языком (в том числе отказ по полю phone_number).
String _reason(AppLocalizations l, Object? e) {
  if (e is! ApiException) return l.apiNetworkError;
  final p = e.payload;
  final field = p is Map ? p['phone_number'] : null;
  if (field == null) return e.message;
  final text = field is List ? field.join(' ') : '$field';
  return ApiText.known(text) ?? text;
}

String phoneRequestErrorText(AppLocalizations l, PhoneRequestError error, Object? cause) => switch (error) {
  PhoneRequestError.invalid => l.empPhoneBad,
  PhoneRequestError.save => l.phoneReqSaveFailed(_reason(l, cause)),
  PhoneRequestError.remove => l.phoneReqRemoveFailed(_reason(l, cause)),
  PhoneRequestError.savedNotRemoved => l.phoneReqSavedNotRemoved(_reason(l, cause)),
};

/// Плашка в списке экрана (главная; в Простом режиме — «Итоги» и «Ещё»). Нет запроса сервера — места не занимает.
class PhoneRequestBanner extends ConsumerStatefulWidget {
  final EdgeInsetsGeometry margin;
  const PhoneRequestBanner({super.key, this.margin = EdgeInsets.zero});
  @override
  ConsumerState<PhoneRequestBanner> createState() => _PhoneRequestBannerState();
}

class _PhoneRequestBannerState extends ConsumerState<PhoneRequestBanner> {
  late final TextEditingController _phone;
  late final ApiClient _api;
  late final AppLifecycleListener _lifecycle;
  bool _wasOffline = false;

  @override
  void initState() {
    super.initState();
    // сразу, а не по первому обращению: плашка могла ни разу не показаться, а в dispose ref уже недоступен
    _phone = TextEditingController(text: ref.read(phoneRequestProvider.notifier).draft);
    _api = ref.read(apiProvider);
    // вернулись в приложение или появилась связь — спросить заново (на вебе могли уже нажать)
    _lifecycle = AppLifecycleListener(onResume: _recheck);
    _wasOffline = _api.link.value.offline;
    _api.link.addListener(_onLink);
    WidgetsBinding.instance.addPostFrameCallback((_) {
      if (mounted) unawaited(ref.read(phoneRequestProvider.notifier).refresh());
    });
  }

  void _recheck() => unawaited(ref.read(phoneRequestProvider.notifier).refresh(force: true));

  void _onLink() {
    final off = _api.link.value.offline;
    if (_wasOffline && !off) _recheck();
    _wasOffline = off;
  }

  @override
  void dispose() {
    _api.link.removeListener(_onLink);
    _lifecycle.dispose();
    _phone.dispose();
    super.dispose();
  }

  Future<void> _submit() async {
    final saved = await ref.read(phoneRequestProvider.notifier).submit(_phone.text);
    if (saved && mounted) toast(context, context.l.phoneReqSaved);
  }

  @override
  Widget build(BuildContext context) {
    ref.listen(phoneRequestProvider, (_, next) {
      if (next.items.isEmpty) _phone.clear();
    });
    final st = ref.watch(phoneRequestProvider);
    if (st.items.isEmpty) return const SizedBox.shrink();
    final l = context.l;
    final pal = context.pal;
    final first = st.items.first;
    return Padding(
      padding: widget.margin,
      child: Container(
        key: const Key('phoneRequest'),
        width: double.infinity,
        padding: const EdgeInsets.all(14),
        decoration: BoxDecoration(color: pal.warnSoft, borderRadius: BorderRadius.circular(16)),
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.stretch,
          children: [
            Row(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Icon(Icons.phone_iphone_rounded, size: 20, color: pal.warn),
                const SizedBox(width: 8),
                Expanded(
                  child: Column(
                    crossAxisAlignment: CrossAxisAlignment.start,
                    children: [
                      if (first.title.isNotEmpty) Text(first.title, style: const TextStyle(fontSize: 14.5, fontWeight: FontWeight.w800)),
                      if (first.message.isNotEmpty) Text(first.message, style: const TextStyle(fontSize: 13)),
                    ],
                  ),
                ),
              ],
            ),
            const SizedBox(height: 10),
            TextField(
              key: const Key('phoneRequestField'),
              controller: _phone,
              enabled: !st.busy,
              keyboardType: TextInputType.phone,
              textInputAction: TextInputAction.done,
              onChanged: (v) => ref.read(phoneRequestProvider.notifier).draft = v,
              onSubmitted: (_) => _submit(),
              decoration: InputDecoration(labelText: l.empPhone, hintText: '+996 555 123 456'),
            ),
            if (st.error != null)
              Padding(
                padding: const EdgeInsets.only(top: 8),
                child: Text(
                  phoneRequestErrorText(l, st.error!, st.cause),
                  key: const Key('phoneRequestError'),
                  style: TextStyle(fontSize: 12.5, fontWeight: FontWeight.w700, color: pal.danger),
                ),
              ),
            const SizedBox(height: 10),
            Row(
              children: [
                Expanded(
                  child: OutlinedButton(
                    key: const Key('phoneRequestRemove'),
                    style: OutlinedButton.styleFrom(minimumSize: const Size(0, 48)),
                    onPressed: st.busy ? null : () => ref.read(phoneRequestProvider.notifier).dismiss(),
                    child: Text(l.remove, textAlign: TextAlign.center),
                  ),
                ),
                const SizedBox(width: 8),
                Expanded(
                  child: FilledButton(
                    key: const Key('phoneRequestDone'),
                    style: FilledButton.styleFrom(minimumSize: const Size(0, 48)),
                    onPressed: st.busy ? null : _submit,
                    child: st.busy
                        ? const SizedBox(width: 20, height: 20, child: CircularProgressIndicator(strokeWidth: 2.5, color: T.navy))
                        : Text(l.phoneReqDone, textAlign: TextAlign.center),
                  ),
                ),
              ],
            ),
          ],
        ),
      ),
    );
  }
}
